using System.Net;
using System.Text.Json;

internal static class MusicBrainzImport
{
    public static async Task<int> LookupLinksAsync(string input)
    {
        try
        {
            var id = ParseId(input);
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("GrooveSeeker/0.1 (https://github.com/majkinetor/Groove-Seeker)");
            using var doc = await Get(http, $"https://musicbrainz.org/ws/2/recording/{id}?inc=artist-credits%2Bisrcs%2Burl-rels&fmt=json");
            var item = doc.RootElement;
            var links = new List<object>();
            if (item.TryGetProperty("relations", out var relations) && relations.ValueKind == JsonValueKind.Array)
                foreach (var relation in relations.EnumerateArray())
                    if (relation.TryGetProperty("url", out var url) && url.TryGetProperty("resource", out var resource) && resource.ValueKind == JsonValueKind.String)
                        links.Add(new { type = relation.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String ? type.GetString() : null, url = resource.GetString() });
            Console.WriteLine(JsonSerializer.Serialize(new { recording = Convert(item), links }, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
            return 0;
        }
        catch (Exception e) when (e is IOException or HttpRequestException or TaskCanceledException or JsonException or ArgumentException or InvalidOperationException)
        { Console.Error.WriteLine($"Link lookup failed: {e.Message}"); return 1; }
    }

    public static async Task<int> ImportIsrcAsync(string[] inputs)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("GrooveSeeker/0.1 (https://github.com/majkinetor/Groove-Seeker)");
            var records = new List<InputRecording>();
            var unmatched = new List<string>();
            foreach (var input in inputs)
            {
                string isrc = input.Replace("-", "").ToUpperInvariant();
                if (!System.Text.RegularExpressions.Regex.IsMatch(isrc, "^[A-Z]{2}[A-Z0-9]{3}[0-9]{7}$")) throw new ArgumentException($"Invalid ISRC: {input}");
                JsonDocument doc;
                try { doc = await Get(http, $"https://musicbrainz.org/ws/2/isrc/{isrc}?inc=artist-credits%2Bisrcs&fmt=json"); }
                catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound) { unmatched.Add(isrc); continue; }
                using (doc)
                {
                var entries = doc.RootElement.GetProperty("recordings");
                if (entries.GetArrayLength() == 0) unmatched.Add(isrc);
                foreach (var item in entries.EnumerateArray())
                {
                    var record = Convert(item);
                    records.Add(record with { Isrcs = record.Isrcs.Append(isrc).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), NeedsReview = entries.GetArrayLength() > 1 });
                }
                }
            }
            Console.WriteLine(JsonSerializer.Serialize(new { recordings = records, unmatched }, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
            return 0;
        }
        catch (Exception e) when (e is IOException or HttpRequestException or TaskCanceledException or JsonException or ArgumentException or InvalidOperationException)
        { Console.Error.WriteLine($"ISRC lookup failed: {e.Message}"); return 1; }
    }

    public static async Task<int> RunAsync(string[] inputs)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("GrooveSeeker/0.1 (https://github.com/majkinetor/Groove-Seeker)");
            var records = new List<InputRecording>();
            foreach (var input in inputs)
            {
                if (Uri.TryCreate(input, UriKind.Absolute, out var uri) && uri.Host.Equals("musicbrainz.org", StringComparison.OrdinalIgnoreCase) && uri.AbsolutePath.StartsWith("/collection/", StringComparison.OrdinalIgnoreCase))
                {
                    var id = ParseId(uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Last());
                    for (int offset = 0; ; offset += 100)
                    {
                        using var page = await Get(http, $"https://musicbrainz.org/ws/2/recording?collection={id}&inc=artist-credits%2Bisrcs&limit=100&offset={offset}&fmt=json");
                        var root = page.RootElement;
                        var list = root.GetProperty("recordings");
                        foreach (var item in list.EnumerateArray()) records.Add(Convert(item));
                        Console.Error.WriteLine($"Imported {records.Count} recordings...");
                        int total = root.GetProperty("recording-count").GetInt32();
                        if (list.GetArrayLength() == 0 || offset + list.GetArrayLength() >= total) break;
                    }
                }
                else
                {
                    string idText = Uri.TryCreate(input, UriKind.Absolute, out var recordingUri) && recordingUri.Host.Equals("musicbrainz.org", StringComparison.OrdinalIgnoreCase) && recordingUri.AbsolutePath.StartsWith("/recording/", StringComparison.OrdinalIgnoreCase) ? recordingUri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Last() : input;
                    var id = ParseId(idText);
                    using var item = await Get(http, $"https://musicbrainz.org/ws/2/recording/{id}?inc=artist-credits%2Bisrcs&fmt=json");
                    records.Add(Convert(item.RootElement));
                }
            }
            Console.WriteLine(JsonSerializer.Serialize(new { recordings = records }, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
            return 0;
        }
        catch (Exception e) when (e is IOException or HttpRequestException or TaskCanceledException or JsonException or ArgumentException or InvalidOperationException)
        { Console.Error.WriteLine($"MusicBrainz import failed: {e.Message}"); return 1; }
    }
    private static string ParseId(string value) => Guid.TryParse(value, out var id) ? id.ToString() : throw new ArgumentException($"Invalid MusicBrainz ID: {value}");
    private static async Task<JsonDocument> Get(HttpClient http, string url)
    {
        for (int attempt = 0; ; attempt++)
        {
            await Task.Delay(1100);
            using var response = await http.GetAsync(url);
            if ((response.StatusCode == HttpStatusCode.ServiceUnavailable || (int)response.StatusCode == 429) && attempt < 3)
            {
                var requested = response.Headers.RetryAfter?.Delta ?? (response.Headers.RetryAfter?.Date is { } retryDate ? retryDate - DateTimeOffset.UtcNow : TimeSpan.FromSeconds(2 << attempt));
                await Task.Delay(requested > TimeSpan.Zero ? requested : TimeSpan.FromSeconds(1));
                continue;
            }
            response.EnsureSuccessStatusCode();
            return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        }
    }
    private static InputRecording Convert(JsonElement item)
    {
        string? Text(JsonElement element, string name) => element.TryGetProperty(name, out var x) && x.ValueKind == JsonValueKind.String ? x.GetString() : null;
        string? artist = null;
        if (item.TryGetProperty("artist-credit", out var credit) && credit.ValueKind == JsonValueKind.Array)
            artist = string.Concat(credit.EnumerateArray().Select(c => (Text(c, "name") ?? (c.TryGetProperty("artist", out var a) ? Text(a, "name") : null)) + (Text(c, "joinphrase") ?? "")));
        var isrcs = item.TryGetProperty("isrcs", out var ids) && ids.ValueKind == JsonValueKind.Array ? ids.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.String).Select(i => i.GetString()!).ToArray() : Array.Empty<string>();
        double? duration = item.TryGetProperty("length", out var length) && length.ValueKind == JsonValueKind.Number && length.TryGetDouble(out var ms) ? ms / 1000 : null;
        var id = Text(item, "id");
        return new(null, artist, Text(item, "title"), duration, null, null, isrcs, id, id is null ? null : $"https://musicbrainz.org/recording/{id}", null, false, item.Clone());
    }
}
