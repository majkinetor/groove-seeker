using System.Text.Json;

internal static class HifiDownload
{
    private const long MaximumBytes = 2L * 1024 * 1024 * 1024;
    public static async Task<int> RunAsync(string manifestPath, string outputPath)
    {
        try
        {
            using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(manifestPath));
            var destination = Path.GetFullPath(outputPath);
            await TransferAsync(manifest.RootElement, destination);
            Console.WriteLine(JsonSerializer.Serialize(new { output = destination, source = "hifi-api", status = "downloaded-unverified" }, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException)
        { Console.Error.WriteLine($"HiFi download failed: {e.Message}"); return 1; }
    }
    internal static async Task TransferAsync(JsonElement root, string destination)
    {
        string? temp = null; bool created = false;
        try
        {
            if (root.GetProperty("source").GetString() != "hifi-api") throw new InvalidDataException("Expected a HiFi resolution result.");
            var urls = root.GetProperty("resolution").GetProperty("urls");
            var value = urls.EnumerateArray().Select(u => u.GetString()).FirstOrDefault(u => u is not null && HifiProvider.MediaUriAllowed(u));
            if (value is null) throw new InvalidDataException("No allowed media URL found.");
            if (File.Exists(destination)) throw new IOException("Destination already exists.");
            var parent = Path.GetDirectoryName(destination)!;
            if (!Directory.Exists(parent)) throw new DirectoryNotFoundException("Output directory not found.");
            temp = Path.Combine(parent, ".groove-hifi-" + Guid.NewGuid().ToString("N") + ".partial");
            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromMinutes(5) };
            var uri = new Uri(value);
            for (int redirects = 0; ; redirects++)
            {
                if (!HifiProvider.MediaUriAllowed(uri.ToString())) throw new InvalidDataException("Media redirect is outside allowed Tidal HTTPS domains.");
                using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead);
                if ((int)response.StatusCode is >= 300 and < 400)
                {
                    if (redirects >= 5 || response.Headers.Location is null) throw new InvalidDataException("Too many redirects or no redirect location.");
                    uri = new Uri(uri, response.Headers.Location); continue;
                }
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength > MaximumBytes) throw new InvalidDataException("File exceeds download limit.");
                await using var source = await response.Content.ReadAsStreamAsync();
                await using (var target = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true; long count = 0; int read; var buffer = new byte[81920];
                    while ((read = await source.ReadAsync(buffer)) > 0) { count += read; if (count > MaximumBytes) throw new InvalidDataException("File exceeds download limit."); await target.WriteAsync(buffer.AsMemory(0, read)); }
                }
                await using (var downloaded = File.OpenRead(temp))
                {
                    byte[] signature = new byte[4];
                    if (await downloaded.ReadAsync(signature) != 4 || !signature.SequenceEqual("fLaC"u8.ToArray())) throw new InvalidDataException("The response is not a FLAC file.");
                }
                File.Move(temp, destination, overwrite: false); temp = null;
                return;
            }
        }
        finally { if (created && temp is not null && File.Exists(temp)) try { File.Delete(temp); } catch (IOException) { Console.Error.WriteLine($"Could not remove partial download: {temp}"); } }
    }
}
