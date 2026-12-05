using System.Text.Json;
using System.Text.RegularExpressions;

internal static class MonochromeDownload
{
    private const long MaximumBytes = 2L * 1024 * 1024 * 1024;
    public static async Task<int> RunAsync(string input, string indexText, string output)
    {
        try
        {
            using var json = JsonDocument.Parse(await File.ReadAllTextAsync(input));
            var root = json.RootElement;
            if (root.GetProperty("source").GetString() != "monochrome") throw new InvalidDataException("Expected Monochrome search results.");
            var provider = HifiProvider.ProviderUri(root.GetProperty("provider").GetString() ?? "");
            var candidates = root.GetProperty("candidates");
            if (!int.TryParse(indexText, out int index) || index < 1 || index > candidates.GetArrayLength()) throw new ArgumentException("Candidate number is out of range.");
            var candidate = candidates[index - 1];
            if (!candidate.GetProperty("playable").GetBoolean()) throw new InvalidDataException("The provider did not mark this candidate playable.");
            string id = candidate.GetProperty("id").GetString() ?? "";
            var destination = Path.GetFullPath(output);
            await TransferAsync(provider, id, destination);
            Console.WriteLine(JsonSerializer.Serialize(new { output = destination, source = "monochrome", candidate = candidate.Clone(), status = "downloaded-unverified" }, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException)
        { Console.Error.WriteLine($"Monochrome download failed: {e.Message}"); return 1; }
    }
    internal static async Task TransferAsync(Uri provider, string id, string destination)
    {
        if (!Regex.IsMatch(id, "^[0-9]{1,24}$")) throw new InvalidDataException("Invalid track ID.");
        if (File.Exists(destination)) throw new IOException("Destination already exists.");
        string parent = Path.GetDirectoryName(destination)!;
        if (!Directory.Exists(parent)) throw new DirectoryNotFoundException("Destination directory not found.");
        string? temp = Path.Combine(parent, ".groove-mono-" + Guid.NewGuid().ToString("N") + ".partial"); bool created = false;
        try
        {
            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromMinutes(5) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("GrooveSeeker/0.1 (+https://github.com/majkinetor/Groove-Seeker)");
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            var uri = new Uri(provider, "track/" + id);
            const int chunkSize = 1024 * 1024;
            long offset = 0; long? total = null;
            System.Net.Http.Headers.EntityTagHeaderValue? validator = null;
            await using (var target = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                while (total is null || offset < total)
                {
                    Console.Error.WriteLine(total is null ? "Requesting the first audio chunk..." : $"Downloaded {offset} of {total} bytes...");
                    using var chunkTimeout = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
                    chunkTimeout.CancelAfter(TimeSpan.FromSeconds(30));
                    using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                    request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(offset, Math.Min(offset + chunkSize - 1, MaximumBytes - 1));
                    if (validator is not null) request.Headers.IfRange = new System.Net.Http.Headers.RangeConditionHeaderValue(validator);
                    using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, chunkTimeout.Token);
                    if (response.StatusCode != System.Net.HttpStatusCode.PartialContent) throw new InvalidDataException($"Provider did not honor a verified byte-range request (HTTP {(int)response.StatusCode}).");
                    var range = response.Content.Headers.ContentRange;
                    if (range?.From != offset || range.To is null || range.Length is null || range.To < offset || range.Length > MaximumBytes || range.To >= range.Length) throw new InvalidDataException("Invalid byte-range response.");
                    if (validator is null)
                    {
                        validator = response.Headers.ETag;
                        if (validator is null || validator.IsWeak) throw new InvalidDataException("Provider did not supply a strong file validator; refusing to combine ranges.");
                        total = range.Length;
                    }
                    else if (response.Headers.ETag is null || !response.Headers.ETag.Equals(validator) || total != range.Length) throw new InvalidDataException("Provider file changed during download.");
                    long expected = range.To.Value - offset + 1, written = 0;
                    await using var source = await response.Content.ReadAsStreamAsync(chunkTimeout.Token);
                    var buffer = new byte[81920]; int read;
                    while ((read = await source.ReadAsync(buffer, chunkTimeout.Token)) > 0)
                    {
                        written += read;
                        if (written > expected) throw new InvalidDataException("Range response exceeded its declared size.");
                        await target.WriteAsync(buffer.AsMemory(0, read), chunkTimeout.Token);
                    }
                    if (written != expected) throw new InvalidDataException("Range response ended before its declared size.");
                    offset += written;
                }
            }
            await using (var downloaded = File.OpenRead(temp))
            {
                byte[] signature = new byte[4];
                if (await downloaded.ReadAsync(signature, timeout.Token) != 4 || !signature.SequenceEqual("fLaC"u8.ToArray())) throw new InvalidDataException("Provider response is not a FLAC file.");
            }
            File.Move(temp, destination, overwrite: false); temp = null;
        }
        finally { if (created && temp is not null && File.Exists(temp)) try { File.Delete(temp); } catch (IOException) { Console.Error.WriteLine($"Could not remove partial download: {temp}"); } }
    }
}
