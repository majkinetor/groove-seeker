using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

internal static class PlaylistImport
{
    public static async Task<int> RunAsync(string service, string input)
    {
        try
        {
            string id = PlaylistId(service, input);
            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 8_000_000 };
            bool publicEmbed = service == "spotify" && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GROOVE_SPOTIFY_TOKEN"));
            bool publicYoutube = service == "youtube" && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GROOVE_YOUTUBE_API_KEY"));
            var recordings = publicEmbed ? await SpotifyPublicEmbed(http, id) : publicYoutube ? await YouTubePublic(id) : service == "spotify" ? await Spotify(http, id) : await YouTube(http, id);
            string? warning = publicEmbed ? "The public Spotify embed does not expose a reliable total or all playlist metadata. Results may be incomplete and have no ISRCs; check the playlist length." : publicYoutube ? "YouTube metadata is interpreted heuristically. Unavailable items may be missing; check the playlist length and review entries." : null;
            Console.WriteLine(JsonSerializer.Serialize(new { recordings, complete = publicEmbed || publicYoutube ? (bool?)null : true, warning }, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
            return 0;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or RegexMatchTimeoutException or System.ComponentModel.Win32Exception)
        { Console.Error.WriteLine($"Playlist import failed: {e.Message}"); return 1; }
    }
    internal static async Task<List<InputRecording>> YouTubePublic(string id)
    {
        var start = new System.Diagnostics.ProcessStartInfo(Environment.GetEnvironmentVariable("GROOVE_YTDLP") ?? "yt-dlp") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "--ignore-config", "--no-cache-dir", "--flat-playlist", "--dump-single-json", "--skip-download", "--no-warnings", "https://www.youtube.com/playlist?list=" + id }) start.ArgumentList.Add(arg);
        using var process = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("Could not start yt-dlp.");
        var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); throw new InvalidOperationException("YouTube playlist metadata lookup timed out."); }
        var output = await stdout; var error = await stderr;
        if (process.ExitCode != 0) throw new InvalidOperationException($"yt-dlp metadata lookup failed: {error.Trim()}");
        using var json = JsonDocument.Parse(output);
        if (!json.RootElement.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array) throw new InvalidOperationException("yt-dlp did not return playlist entries.");
        var records = new List<InputRecording>();
        foreach (var entry in entries.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object) { records.Add(new(null, null, null, null, null, null, [], null, $"https://www.youtube.com/playlist?list={id}", null, true)); continue; }
            var original = Text(entry, "title"); var explicitArtist = Text(entry, "artist"); var track = Text(entry, "track");
            var parts = original?.Split(" - ", 2, StringSplitOptions.TrimEntries);
            var artist = explicitArtist ?? (parts?.Length == 2 ? parts[0] : null);
            var title = track ?? (parts?.Length == 2 ? parts[1] : original);
            double? duration = entry.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetDouble() : null;
            var videoId = Text(entry, "id");
            var source = videoId is not null && Regex.IsMatch(videoId, "^[A-Za-z0-9_-]{11}$") ? $"https://www.youtube.com/watch?v={videoId}" : $"https://www.youtube.com/playlist?list={id}";
            var metadata = JsonSerializer.SerializeToElement(new { id = videoId, title = original, uploader = Text(entry, "uploader"), artist = explicitArtist, track, duration });
            records.Add(new(null, artist, title, duration, null, null, [], null, source, original, true, metadata));
        }
        return records;
    }
    internal static async Task<List<InputRecording>> SpotifyPublicEmbed(HttpClient http, string id)
    {
        http.DefaultRequestHeaders.UserAgent.ParseAdd("GrooveSeeker/0.1 (+https://github.com/majkinetor/Groove-Seeker)");
        using var response = await http.GetAsync($"https://open.spotify.com/embed/playlist/{id}");
        response.EnsureSuccessStatusCode();
        string html = await response.Content.ReadAsStringAsync();
        if (html.Length > 8_000_000) throw new InvalidOperationException("Spotify embed is unexpectedly large.");
        var script = Regex.Match(html, "<script\\s+id=\"__NEXT_DATA__\"[^>]*>(.*?)</script>", RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        if (!script.Success) throw new InvalidOperationException("Spotify did not return readable public playlist data.");
        using var json = JsonDocument.Parse(script.Groups[1].Value);
        var entity = json.RootElement.GetProperty("props").GetProperty("pageProps").GetProperty("state").GetProperty("data").GetProperty("entity");
        var items = entity.GetProperty("trackList");
        var recordings = new List<InputRecording>();
        foreach (var item in items.EnumerateArray())
        {
            var artist = Text(item, "subtitle"); var title = Text(item, "title");
            var uri = Text(item, "uri"); var parts = uri?.Split(':');
            string sourceUrl = parts is { Length: 3 } && parts[0] == "spotify" && parts[1] == "track" && Regex.IsMatch(parts[2], "^[A-Za-z0-9]{22}$") ? $"https://open.spotify.com/track/{parts[2]}" : $"https://open.spotify.com/playlist/{id}";
            double? duration = item.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetDouble() / 1000 : null;
            var meta = JsonSerializer.SerializeToElement(new { uri, title, subtitle = artist, duration, entityType = Text(item, "entityType") });
            recordings.Add(new(null, artist, title, duration, null, null, [], null, sourceUrl, title, Text(item, "entityType") != "track" || string.IsNullOrWhiteSpace(artist), meta));
        }
        return recordings;
    }
    internal static string PlaylistId(string service, string input)
    {
        string id = input;
        if (Uri.TryCreate(input, UriKind.Absolute, out var url))
        {
            if (service == "spotify" && url.Host.Equals("open.spotify.com", StringComparison.OrdinalIgnoreCase))
            {
                var segments = url.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
                var position = Array.IndexOf(segments, "playlist");
                if (position < 0 || position + 1 >= segments.Length) throw new ArgumentException("Expected a Spotify playlist URL.");
                id = segments[position + 1];
            }
            else if (service == "youtube" && (url.Host.Equals("youtube.com", StringComparison.OrdinalIgnoreCase) || url.Host.Equals("www.youtube.com", StringComparison.OrdinalIgnoreCase) || url.Host.Equals("music.youtube.com", StringComparison.OrdinalIgnoreCase)))
            {
                id = url.Query.TrimStart('?').Split('&').Select(p => p.Split('=', 2)).Where(p => p.Length == 2 && p[0] == "list").Select(p => Uri.UnescapeDataString(p[1])).FirstOrDefault() ?? throw new ArgumentException("URL must contain a playlist list parameter.");
            }
            else throw new ArgumentException("Unsupported playlist URL host.");
        }
        string pattern = service == "spotify" ? "^[A-Za-z0-9]{22}$" : "^[A-Za-z0-9_-]{10,128}$";
        if (!Regex.IsMatch(id, pattern)) throw new ArgumentException("Invalid playlist ID.");
        return id;
    }
    internal static async Task<List<InputRecording>> Spotify(HttpClient http, string id)
    {
        var token = Environment.GetEnvironmentVariable("GROOVE_SPOTIFY_TOKEN");
        if (string.IsNullOrWhiteSpace(token)) throw new InvalidOperationException("Set GROOVE_SPOTIFY_TOKEN to an authorized Spotify access token with playlist access.");
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var records = new List<InputRecording>();
        for (int offset = 0; ; offset += 50)
        {
            using var response = await http.GetAsync($"https://api.spotify.com/v1/playlists/{id}/items?limit=50&offset={offset}");
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var entries = json.RootElement.GetProperty("items");
            foreach (var entry in entries.EnumerateArray())
            {
                if (!entry.TryGetProperty("item", out var item) || item.ValueKind != JsonValueKind.Object) { records.Add(new(null,null,null,null,null,null,[],null,$"https://open.spotify.com/playlist/{id}",null,true)); continue; }
                records.Add(ConvertSpotify(item, $"https://open.spotify.com/playlist/{id}"));
            }
            Console.Error.WriteLine($"Imported {records.Count} Spotify items...");
            if (entries.GetArrayLength() == 0 || !json.RootElement.TryGetProperty("next", out var next) || next.ValueKind == JsonValueKind.Null) break;
        }
        return records;
    }
    internal static async Task<List<InputRecording>> YouTube(HttpClient http, string id)
    {
        var key = Environment.GetEnvironmentVariable("GROOVE_YOUTUBE_API_KEY");
        if (string.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("Set GROOVE_YOUTUBE_API_KEY to a YouTube Data API key.");
        http.DefaultRequestHeaders.Add("X-Goog-Api-Key", key);
        var records = new List<InputRecording>(); string? token = null;
        do
        {
            var suffix = token is null ? "" : "&pageToken=" + Uri.EscapeDataString(token);
            using var response = await http.GetAsync($"https://www.googleapis.com/youtube/v3/playlistItems?part=snippet&maxResults=50&playlistId={Uri.EscapeDataString(id)}{suffix}");
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            foreach (var entry in json.RootElement.GetProperty("items").EnumerateArray())
            {
                var snippet = entry.GetProperty("snippet");
                var original = Text(snippet, "title");
                var videoId = snippet.TryGetProperty("resourceId", out var resource) && resource.ValueKind == JsonValueKind.Object ? Text(resource, "videoId") : null;
                var parts = original?.Split(" - ", 2, StringSplitOptions.TrimEntries);
                var artist = parts?.Length == 2 ? parts[0] : null;
                var title = parts?.Length == 2 ? parts[1] : original;
                records.Add(new(null, artist, title, null, null, null, [], null, videoId is null ? $"https://www.youtube.com/playlist?list={id}" : $"https://www.youtube.com/watch?v={Uri.EscapeDataString(videoId)}", original, true, snippet.Clone()));
            }
            Console.Error.WriteLine($"Imported {records.Count} YouTube items...");
            token = Text(json.RootElement, "nextPageToken");
        } while (!string.IsNullOrEmpty(token));
        return records;
    }
    internal static InputRecording ConvertSpotify(JsonElement item, string? fallbackUrl)
    {
        var kind = Text(item, "type");
        var artist = item.TryGetProperty("artists", out var artists) && artists.ValueKind == JsonValueKind.Array ? string.Join(", ", artists.EnumerateArray().Select(a => Text(a, "name")).Where(s => !string.IsNullOrEmpty(s))) : null;
        var album = item.TryGetProperty("album", out var a) && a.ValueKind == JsonValueKind.Object ? a : default;
        string? releaseDate = album.ValueKind == JsonValueKind.Object ? Text(album, "release_date") : null;
        int? year = releaseDate?.Length >= 4 && int.TryParse(releaseDate[..4], out var yr) ? yr : null;
        double? duration = item.TryGetProperty("duration_ms", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetDouble() / 1000 : null;
        string? isrc = item.TryGetProperty("external_ids", out var ext) && ext.ValueKind == JsonValueKind.Object ? Text(ext, "isrc") : null;
        string? trackId = Text(item, "id");
        return new(null, artist, Text(item, "name"), duration, album.ValueKind == JsonValueKind.Object ? Text(album, "name") : null, year, isrc is null ? [] : [isrc], null, trackId is null ? fallbackUrl : $"https://open.spotify.com/track/{trackId}", null, kind != "track" || string.IsNullOrWhiteSpace(artist), item.Clone());
    }
    private static string? Text(JsonElement element, string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
