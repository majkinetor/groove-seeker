using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

internal static class HifiProvider
{
    internal record Result(string source, string provider, string queryIsrc, List<object> candidates, bool truncated);
    public static async Task<int> SearchAsync(string provider, string code)
    {
        try
        {
            var baseUri = ProviderUri(provider);
            using var http = Client();
            var result = await SearchCoreAsync(http, baseUri, code);
            Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        catch (Exception e) when (e is InvalidDataException or ArgumentException or InvalidOperationException or HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException)
        { Console.Error.WriteLine($"HiFi provider search failed: {e.Message}"); return 1; }
    }
    internal static async Task<Result> SearchCoreAsync(HttpClient http, Uri baseUri, string code)
    {
            var isrc = code.Replace("-", "").ToUpperInvariant();
            if (!Regex.IsMatch(isrc, "^[A-Z]{2}[A-Z0-9]{3}[0-9]{7}$")) throw new ArgumentException("Invalid ISRC.");
            var candidates = new List<object>(); bool truncated = false;
            for (int offset = 0; ; offset += 50)
            {
                using var response = await http.GetAsync(new Uri(baseUri, $"search/?i={Uri.EscapeDataString(isrc)}&limit=50&offset={offset}"));
                response.EnsureSuccessStatusCode();
                using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                var page = ParseSearch(document.RootElement, isrc);
                candidates.AddRange(page);
                var data = document.RootElement.GetProperty("data");
                var total = data.TryGetProperty("totalNumberOfItems", out var totalValue) && totalValue.ValueKind == JsonValueKind.Number ? totalValue.GetInt32() : (int?)null;
                if (page.Count == 0 || (total.HasValue ? offset + page.Count >= total.Value : page.Count < 50)) break;
                if (offset >= 950) { truncated = true; break; }
            }
            return new("hifi-api", baseUri.ToString(), isrc, candidates, truncated);
    }
    internal static List<object> ParseSearch(JsonElement root, string isrc)
    {
        var result = new List<object>();
        var data = root.GetProperty("data");
        if (!data.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) throw new InvalidDataException("Provider did not return a track list.");
        foreach (var track in items.EnumerateArray())
        {
            string? Text(JsonElement node, string name) => node.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            string? artist = track.TryGetProperty("artist", out var a) && a.ValueKind == JsonValueKind.Object ? Text(a, "name") : null;
            var id = track.TryGetProperty("id", out var number) && number.ValueKind == JsonValueKind.Number && number.TryGetInt64(out long n) ? n : 0;
            var found = Text(track, "isrc");
            result.Add(new { id, artist, title = Text(track, "title"), isrc = found, isrcMatch = string.Equals(found, isrc, StringComparison.OrdinalIgnoreCase), durationSeconds = track.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetDouble() : (double?)null, advertisedQuality = Text(track, "audioQuality") });
        }
        return result;
    }
    public static async Task<int> ResolveAsync(string input, string indexText, string? recordingIndexText = null, string? searchIndexText = null)
    {
        try
        {
            using var search = JsonDocument.Parse(await File.ReadAllTextAsync(input));
            var root = search.RootElement;
            if (recordingIndexText is not null && searchIndexText is not null)
            {
                var entries = root.GetProperty("results");
                if (!int.TryParse(recordingIndexText, out var recordingIndex) || recordingIndex < 1 || recordingIndex > entries.GetArrayLength()) throw new ArgumentException("Recording number is out of range.");
                var searches = entries[recordingIndex - 1].GetProperty("searches");
                if (!int.TryParse(searchIndexText, out var searchIndex) || searchIndex < 1 || searchIndex > searches.GetArrayLength()) throw new ArgumentException("ISRC search number is out of range.");
                root = searches[searchIndex - 1];
            }
            if (root.GetProperty("source").GetString() != "hifi-api") throw new InvalidDataException("Expected HiFi search results.");
            var provider = ProviderUri(root.GetProperty("provider").GetString() ?? "");
            var candidates = root.GetProperty("candidates");
            if (!int.TryParse(indexText, out var index) || index < 1 || index > candidates.GetArrayLength()) throw new ArgumentException("Candidate number is out of range.");
            var selected = candidates[index - 1];
            var result = await ResolveCoreAsync(provider, selected);
            Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or FormatException)
        { Console.Error.WriteLine($"HiFi provider resolution failed: {e.Message}"); return 1; }
    }
    internal static async Task<JsonElement> ResolveCoreAsync(Uri provider, JsonElement selected)
    {
        long id = selected.GetProperty("id").GetInt64();
        if (id <= 0) throw new InvalidDataException("Invalid track ID.");
        using var http = Client();
        using var response = await http.GetAsync(new Uri(provider, $"track/?id={id}&quality=LOSSLESS"));
        response.EnsureSuccessStatusCode();
        using var result = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var resolved = ParseManifest(result.RootElement);
        return JsonSerializer.SerializeToElement(new { source = "hifi-api", provider = provider.ToString(), candidate = selected.Clone(), resolution = resolved, note = "The provider reports a lossless stream. Verify recording identity and audio quality after download; URLs may expire." });
    }
    internal static object ParseManifest(JsonElement root)
    {
        var data = root.GetProperty("data");
        if (!data.TryGetProperty("assetPresentation", out var presentation) || presentation.ValueKind != JsonValueKind.String || presentation.GetString() != "FULL") throw new InvalidDataException("Provider did not identify the stream as a full track.");
        if (data.GetProperty("manifestMimeType").GetString() != "application/vnd.tidal.bts") throw new InvalidDataException("Provider returned a segmented or unsupported manifest; this version supports direct, unencrypted FLAC only.");
        var encoded = data.GetProperty("manifest").GetString() ?? throw new InvalidDataException("Manifest missing.");
        using var manifest = JsonDocument.Parse(Convert.FromBase64String(encoded));
        if (manifest.RootElement.GetProperty("encryptionType").GetString() != "NONE" || manifest.RootElement.GetProperty("mimeType").GetString() != "audio/flac") throw new InvalidDataException("Provider did not return an unencrypted FLAC stream.");
        var urls = manifest.RootElement.GetProperty("urls").EnumerateArray().Select(v => v.GetString()).Where(v => v is not null).ToArray();
        if (urls.Length == 0 || urls.Any(v => !MediaUriAllowed(v!))) throw new InvalidDataException("Provider returned an unexpected media URL.");
        return new { format = "flac", urls, bitDepth = data.TryGetProperty("bitDepth", out var bits) && bits.ValueKind == JsonValueKind.Number ? bits.GetInt32() : (int?)null, sampleRate = data.TryGetProperty("sampleRate", out var rate) && rate.ValueKind == JsonValueKind.Number ? rate.GetInt32() : (int?)null };
    }
    internal static bool MediaUriAllowed(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo) && (uri.Host.Equals("tidal.com", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".tidal.com", StringComparison.OrdinalIgnoreCase));
    internal static Uri ProviderUri(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) || !(uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))) throw new ArgumentException("Provider must be an HTTPS URL, or a local HTTP URL for a self-hosted instance.");
        return new Uri(uri.ToString().TrimEnd('/') + "/");
    }
    internal static HttpClient Client() => new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 8_000_000 };
}
