using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

internal static class SpotifyIsrc
{
    public static async Task<int> RunAsync(string[] codes)
    {
        try
        {
            var token = Environment.GetEnvironmentVariable("GROOVE_SPOTIFY_TOKEN");
            if (string.IsNullOrWhiteSpace(token)) throw new InvalidOperationException("Set GROOVE_SPOTIFY_TOKEN to an authorized user access token.");
            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var recordings = new List<InputRecording>(); var unmatched = new List<string>();
            foreach (var code in codes)
            {
                var isrc = code.Replace("-", "").ToUpperInvariant();
                if (!Regex.IsMatch(isrc, "^[A-Z]{2}[A-Z0-9]{3}[0-9]{7}$")) throw new ArgumentException($"Invalid ISRC: {code}");
                int found = 0;
                for (int offset = 0; offset <= 1000; offset += 10)
                {
                    using var response = await http.GetAsync($"https://api.spotify.com/v1/search?type=track&limit=10&offset={offset}&q={Uri.EscapeDataString("isrc:" + isrc)}");
                    response.EnsureSuccessStatusCode();
                    using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                    var page = json.RootElement.GetProperty("tracks");
                    var items = page.GetProperty("items");
                    foreach (var item in items.EnumerateArray())
                    {
                        var record = PlaylistImport.ConvertSpotify(item, null);
                        bool exact = record.Isrcs.Any(value => string.Equals(value, isrc, StringComparison.OrdinalIgnoreCase));
                        recordings.Add(record with { NeedsReview = record.NeedsReview || !exact });
                        found++;
                    }
                    if (items.GetArrayLength() == 0 || !page.TryGetProperty("next", out var next) || next.ValueKind == JsonValueKind.Null) break;
                    if (offset == 1000) Console.Error.WriteLine($"Spotify result limit reached for {isrc}.");
                }
                if (found == 0) unmatched.Add(isrc);
            }
            Console.WriteLine(JsonSerializer.Serialize(new { recordings, unmatched }, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
            return 0;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or ArgumentException or KeyNotFoundException)
        { Console.Error.WriteLine($"Spotify ISRC lookup failed: {e.Message}"); return 1; }
    }
}
