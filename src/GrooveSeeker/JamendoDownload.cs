using System.Net;
using System.Text.Json;

internal static class JamendoDownload
{
    private const long MaximumBytes = 2L * 1024 * 1024 * 1024;
    public static async Task<int> RunAsync(string manifestPath, string indexText, string outputPath)
    {
        string? temp = null; bool created = false;
        try
        {
            using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(manifestPath));
            if (!manifest.RootElement.TryGetProperty("source", out var source) || source.GetString() != "Jamendo") throw new InvalidDataException("Expected a Jamendo search result.");
            var candidates = manifest.RootElement.GetProperty("candidates");
            if (!int.TryParse(indexText, out int index) || index < 1 || index > candidates.GetArrayLength()) throw new ArgumentException("Candidate number is out of range.");
            var candidate = candidates[index - 1];
            if (!candidate.GetProperty("allowed").GetBoolean()) throw new InvalidOperationException("This candidate is not marked as downloadable.");
            string id = candidate.GetProperty("id").GetString() ?? throw new InvalidDataException("Track ID missing.");
            if (!long.TryParse(id, out var trackId) || trackId <= 0) throw new InvalidDataException("Invalid track ID.");
            string key = Environment.GetEnvironmentVariable("GROOVE_JAMENDO_CLIENT_ID") ?? throw new InvalidOperationException("Set GROOVE_JAMENDO_CLIENT_ID.");
            using var lookup = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            using var detailsResponse = await lookup.GetAsync($"https://api.jamendo.com/v3.0/tracks/?format=json&audiodlformat=flac&id={trackId}&client_id={Uri.EscapeDataString(key)}");
            detailsResponse.EnsureSuccessStatusCode();
            using var details = JsonDocument.Parse(await detailsResponse.Content.ReadAsStringAsync());
            var tracks = details.RootElement.GetProperty("results");
            if (tracks.GetArrayLength() != 1 || !tracks[0].TryGetProperty("audiodownload_allowed", out var currentAllowed) || currentAllowed.ValueKind != JsonValueKind.True) throw new InvalidOperationException("Jamendo no longer marks this track as downloadable.");
            var url = new Uri(tracks[0].GetProperty("audiodownload").GetString() ?? throw new InvalidDataException("Download URL missing."));
            var destination = Path.GetFullPath(outputPath);
            if (File.Exists(destination)) throw new IOException("Destination already exists.");
            string parent = Path.GetDirectoryName(destination)!;
            if (!Directory.Exists(parent)) throw new DirectoryNotFoundException("Output directory not found.");
            temp = Path.Combine(parent, ".groove-jamendo-" + Guid.NewGuid().ToString("N") + ".partial");
            using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(5) };
            for (int redirects = 0; ; redirects++)
            {
                if (!Allowed(url)) throw new InvalidOperationException("Download URL is outside Jamendo's HTTPS domains.");
                using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
                if ((int)response.StatusCode is >= 300 and < 400)
                {
                    if (redirects >= 5 || response.Headers.Location is null) throw new InvalidOperationException("Too many redirects or missing redirect location.");
                    url = new Uri(url, response.Headers.Location);
                    continue;
                }
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength > MaximumBytes) throw new InvalidDataException("File exceeds the download limit.");
                await using var sourceStream = await response.Content.ReadAsStreamAsync();
                await using (var target = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    var buffer = new byte[81920]; long size = 0; int read;
                    while ((read = await sourceStream.ReadAsync(buffer)) > 0)
                    {
                        size += read;
                        if (size > MaximumBytes) throw new InvalidDataException("File exceeds the download limit.");
                        await target.WriteAsync(buffer.AsMemory(0, read));
                    }
                }
                await using (var downloaded = File.OpenRead(temp))
                {
                    var signature = new byte[4];
                    if (await downloaded.ReadAsync(signature) != 4 || !signature.SequenceEqual("fLaC"u8.ToArray())) throw new InvalidDataException("The response is not a FLAC file; it was not saved as a completed download.");
                }
                File.Move(temp, destination, overwrite: false); temp = null;
                Console.WriteLine(JsonSerializer.Serialize(new { output = destination, source = "Jamendo", candidate = index, note = "Download succeeded; verify file format and recording match." }, new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException or HttpRequestException or TaskCanceledException or KeyNotFoundException or FormatException)
        { Console.Error.WriteLine($"Jamendo download failed: {e.Message}"); return 1; }
        finally
        {
            if (created && temp is not null && File.Exists(temp))
                try { File.Delete(temp); } catch (IOException) { Console.Error.WriteLine($"Could not remove partial download: {temp}"); }
        }
    }
    private static bool Allowed(Uri uri) => uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && (uri.Host.Equals("jamendo.com", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".jamendo.com", StringComparison.OrdinalIgnoreCase));
}
