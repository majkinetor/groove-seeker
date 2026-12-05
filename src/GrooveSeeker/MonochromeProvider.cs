using System.Text.Json;
using System.Text.RegularExpressions;

internal record MonochromeCandidate(string id, string? artist, string? title, string? isrc, bool isrcMatch, double? durationSeconds, double? matchScore, bool playable, string downloadUrl);
internal record MonochromeResult(string source, string provider, RecordingReference reference, string? queryIsrc, List<MonochromeCandidate> candidates);
internal static class MonochromeProvider
{
    public static async Task<int> SearchAsync(string provider, string artist, string title, string? isrc)
    {
        try
        {
            var baseUri = HifiProvider.ProviderUri(provider);
            using var http = Client();
            var result = await SearchCoreAsync(http, baseUri, new RecordingReference(artist, title, 0), isrc);
            Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
            return 0;
        }
        catch (Exception e) when (e is InvalidDataException or ArgumentException or InvalidOperationException or HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException)
        { Console.Error.WriteLine($"Monochrome search failed: {e.Message}"); return 1; }
    }
    internal static async Task<MonochromeResult> SearchCoreAsync(HttpClient http, Uri baseUri, RecordingReference reference, string? isrc)
    {
        string query = reference.Artist + " " + reference.Title;
        using var response = await http.GetAsync(new Uri(baseUri, "search/tracks?q=" + Uri.EscapeDataString(query)));
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var candidates = ParseSearch(document.RootElement, baseUri, reference, isrc);
        return new("monochrome", baseUri.ToString(), reference, isrc, candidates);
    }
    internal static List<MonochromeCandidate> ParseSearch(JsonElement root, Uri provider, RecordingReference reference, string? isrc)
    {
        var output = new List<MonochromeCandidate>();
        var tracks = root.GetProperty("tracks");
        foreach (var track in tracks.EnumerateArray())
        {
            string? Text(string name) => track.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            string? id = Text("id");
            if (id is null || !Regex.IsMatch(id, "^[0-9]{1,24}$")) continue;
            var title = Text("title");
            string? artist = track.TryGetProperty("artistNames", out var names) && names.ValueKind == JsonValueKind.Array ? string.Join(", ", names.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString())) : null;
            double? duration = track.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetDouble() / 1000 : null;
            string? foundIsrc = Text("isrc");
            bool exact = !string.IsNullOrWhiteSpace(isrc) && string.Equals(foundIsrc?.Replace("-", ""), isrc.Replace("-", ""), StringComparison.OrdinalIgnoreCase);
            bool playable = track.TryGetProperty("playable", out var p) && p.ValueKind == JsonValueKind.True;
            var attrs = duration is > 0 and < int.MaxValue ? new[] { new Soulseek.FileAttribute(Soulseek.FileAttributeType.Length, (int)duration.Value) } : [];
            var name = ((artist ?? "") + " - " + (title ?? "")).Replace('/', ' ').Replace('\\', ' ');
            var file = new Soulseek.File(1, name + ".flac", 0, "flac", attrs);
            var rating = CandidateRanker.Evaluate(reference, "Monochrome", file, true, 0);
            output.Add(new(id, artist, title, foundIsrc, exact, duration, rating.MatchScore, playable, new Uri(provider, "track/" + id).ToString()));
        }
        return output.OrderByDescending(x => x.isrcMatch).ThenByDescending(x => x.matchScore).ToList();
    }
    internal static HttpClient Client() => new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 8_000_000 };
}
