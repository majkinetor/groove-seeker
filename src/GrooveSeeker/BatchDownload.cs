using System.Text.Json;

internal static class BatchDownload
{
    public static async Task<int> RunAsync(string manifestPath, string outputDirectory, bool compareFingerprints = true)
    {
        try
        {
            using var json = JsonDocument.Parse(await File.ReadAllTextAsync(manifestPath));
            var results = json.RootElement.GetProperty("results");
            var output = Path.GetFullPath(outputDirectory);
            if (!Directory.Exists(output)) throw new DirectoryNotFoundException("Output directory must already exist.");
            var report = new List<object>();
            using var client = await SoulseekSearch.ConnectAsync();
            int number = 0;
            foreach (var result in results.EnumerateArray())
            {
                number++;
                var recording = result.GetProperty("recording");
                string artist = Text(recording, "artist") ?? "Unknown artist", title = Text(recording, "title") ?? "Unknown title";
                bool review = recording.TryGetProperty("needsReview", out var flag) && flag.ValueKind == JsonValueKind.True;
                var referencePath = Text(recording, "path");
                if (review) { Add(report, new { number, artist, title, referencePath, status = "needs-review", path = (string?)null, reason = "Input interpretation requires review." }); continue; }
                if (Text(result, "status") != "searched") { Add(report, new { number, artist, title, referencePath, status = "not-searched", path = (string?)null, reason = Text(result, "reason") ?? "Input was not searched." }); continue; }
                var eligible = result.GetProperty("candidates").EnumerateArray().Where(c => c.TryGetProperty("matchScore", out var score) && score.ValueKind == JsonValueKind.Number && score.GetDouble() >= 0.8).ToArray();
                var choices = eligible.Where(IsLossless).OrderByDescending(c => c.GetProperty("matchScore").GetDouble()).Take(3).Concat(eligible.Where(IsHighBitrateMp3).OrderByDescending(c => c.GetProperty("matchScore").GetDouble()).Take(2)).ToArray();
                if (choices.Length == 0) { Add(report, new { number, artist, title, referencePath, status = "not-found", path = (string?)null, reason = "No advertised lossless or 320 kbps MP3 candidate met the name and duration threshold." }); continue; }
                string? saved = null, error = null, selectedPeer = null, selectedRemotePath = null;
                double? fingerprintSimilarity = null;
                var reviewFiles = new List<object>();
                foreach (var choice in choices)
                {
                    string remote = Text(choice, "path") ?? "", peer = Text(choice, "user") ?? "";
                    string ext = Path.GetExtension(remote).ToLowerInvariant();
                    if (!new[] { ".flac", ".wav", ".aiff", ".ape", ".wv", ".alac", ".mp3" }.Contains(ext)) continue;
                    string name = $"{number:D4} - {Safe(artist)} - {Safe(title)}{ext}";
                    string destination = Path.Combine(output, name);
                    if (File.Exists(destination)) { error = "Destination already exists; not overwritten."; break; }
                    try
                    {
                        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                        Console.Error.WriteLine($"Downloading {number}: {artist} - {title} from {peer}...");
                        await SoulseekDownload.TransferAsync(client, peer, remote, choice.GetProperty("size").GetInt64(), destination, timeout.Token);
                        saved = destination; selectedPeer = peer; selectedRemotePath = remote; error = null; fingerprintSimilarity = null;
                        if (compareFingerprints && !string.IsNullOrWhiteSpace(referencePath))
                        {
                            try
                            {
                                var evidence = await FingerprintComparison.CompareAsync(referencePath, destination);
                                fingerprintSimilarity = evidence.FingerprintBitSimilarity;
                                if (fingerprintSimilarity < 0.55)
                                {
                                    var reviewDirectory = Path.Combine(output, "needs-review");
                                    Directory.CreateDirectory(reviewDirectory);
                                    var reviewPath = Path.Combine(reviewDirectory, $"{Guid.NewGuid():N} - {name}");
                                    File.Move(destination, reviewPath, overwrite: false);
                                    reviewFiles.Add(new { path = reviewPath, peer, remotePath = remote, fingerprintSimilarity });
                                    saved = null; selectedPeer = null; selectedRemotePath = null;
                                    error = "Low experimental fingerprint similarity; candidate retained for review and another peer tried.";
                                    continue;
                                }
                            }
                            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception)
                            { error = $"Fingerprint check unavailable: {e.Message}"; }
                        }
                        break;
                    }
                    catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException or Soulseek.SoulseekClientException or InvalidOperationException) { error = e.Message; }
                }
                Add(report, new { number, artist, title, referencePath, status = saved is null ? "failed" : "downloaded-unverified", path = saved, peer = selectedPeer, remotePath = selectedRemotePath, fingerprintSimilarity, reviewFiles, reason = saved is null ? error ?? "No usable candidate." : error ?? "Candidate requires recording and quality review." });
            }
            Console.WriteLine(JsonSerializer.Serialize(new { results = report }, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException or Soulseek.SoulseekClientException)
        { Console.Error.WriteLine($"Batch download failed: {e.Message}"); return 1; }
    }
    private static void Add(List<object> report, object item)
    {
        report.Add(item);
        Console.Error.WriteLine("GROOVE_RESULT:" + JsonSerializer.Serialize(item, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
    }
    private static string? Text(JsonElement item, string key) => item.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static bool IsLossless(JsonElement item) => item.TryGetProperty("advertisedLossless", out var value) && value.ValueKind == JsonValueKind.True;
    private static bool IsHighBitrateMp3(JsonElement item) => string.Equals(Path.GetExtension(Text(item, "path")), ".mp3", StringComparison.OrdinalIgnoreCase) && item.TryGetProperty("bitrateKbps", out var bitrate) && bitrate.ValueKind == JsonValueKind.Number && bitrate.GetInt32() >= 320;
    internal static string Safe(string name)
    {
        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        var clean = new string(name.Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        if (clean.Length > 70) clean = clean[..70].TrimEnd('.');
        return string.IsNullOrEmpty(clean) ? "Unknown" : clean;
    }
}
