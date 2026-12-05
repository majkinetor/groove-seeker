using System.Text.Json;

internal static class JamendoSearch
{
    public static async Task<int> RunAsync(string artist, string title)
    {
        try
        {
            var key = Environment.GetEnvironmentVariable("GROOVE_JAMENDO_CLIENT_ID");
            if (string.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("Set GROOVE_JAMENDO_CLIENT_ID to a Jamendo API client ID.");
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 8_000_000 };
            string url = "https://api.jamendo.com/v3.0/tracks/?format=json&limit=50&type=single%20albumtrack&audiodlformat=flac&include=licenses&client_id=" + Uri.EscapeDataString(key) + "&artist_name=" + Uri.EscapeDataString(artist) + "&namesearch=" + Uri.EscapeDataString(title);
            using var response = await http.GetAsync(url);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var header = json.RootElement.GetProperty("headers");
            if (header.GetProperty("status").GetString() != "success") throw new InvalidOperationException("Jamendo returned an API error.");
            var candidates = Parse(json.RootElement);
            Console.WriteLine(JsonSerializer.Serialize(new { source = "Jamendo", artist, title, candidates }, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or KeyNotFoundException)
        { Console.Error.WriteLine($"Jamendo search failed: {e.Message}"); return 1; }
    }
    internal static List<object> Parse(JsonElement root)
    {
        var output = new List<object>();
        foreach (var track in root.GetProperty("results").EnumerateArray())
        {
            string? Get(string key) => track.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            bool allowed = track.TryGetProperty("audiodownload_allowed", out var allow) && allow.ValueKind == JsonValueKind.True;
            var download = allowed ? Get("audiodownload") : null;
            if (!Uri.TryCreate(download, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !(uri.Host.Equals("jamendo.com", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".jamendo.com", StringComparison.OrdinalIgnoreCase))) download = null;
            output.Add(new { id = Get("id"), artist = Get("artist_name"), title = Get("name"), album = Get("album_name"), durationSeconds = track.TryGetProperty("duration", out var duration) && duration.ValueKind == JsonValueKind.Number ? duration.GetDouble() : (double?)null, license = Get("license_ccurl"), allowed = allowed && download is not null, downloadUrl = download, formatRequested = "flac" });
        }
        return output;
    }
}
