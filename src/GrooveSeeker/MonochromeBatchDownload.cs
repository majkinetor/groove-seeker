using System.Text.Json;

internal static class MonochromeBatchDownload
{
    public static async Task<int> RunAsync(string input, string outputDirectory)
    {
        try
        {
            using var json = JsonDocument.Parse(await File.ReadAllTextAsync(input));
            var root = json.RootElement;
            if (root.GetProperty("source").GetString() != "monochrome-batch") throw new InvalidDataException("Expected Monochrome batch results.");
            var provider = HifiProvider.ProviderUri(root.GetProperty("provider").GetString() ?? "");
            var output = Path.GetFullPath(outputDirectory);
            if (!Directory.Exists(output)) throw new DirectoryNotFoundException("Output directory must exist.");
            var report = new List<object>(); int number = 0;
            foreach (var item in root.GetProperty("results").EnumerateArray())
            {
                number++;
                var recording = item.GetProperty("recording");
                string artist = Text(recording, "artist") ?? "Unknown artist", title = Text(recording, "title") ?? "Unknown title";
                string? referencePath = Text(recording, "path");
                if (recording.TryGetProperty("needsReview", out var review) && review.ValueKind == JsonValueKind.True)
                { Add(report, new { number, artist, title, referencePath, status = "needs-review", path = (string?)null, reason = "Input needs review." }); continue; }
                var isrcs = recording.TryGetProperty("isrcs", out var ids) && ids.ValueKind == JsonValueKind.Array ? ids.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!.Replace("-", "")).ToHashSet(StringComparer.OrdinalIgnoreCase) : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var candidates = item.GetProperty("candidates").EnumerateArray().Where(c => Text(c, "isrc") is { } code && isrcs.Contains(code.Replace("-", "")) && c.TryGetProperty("playable", out var p) && p.ValueKind == JsonValueKind.True).Take(3).ToArray();
                if (candidates.Length == 0) { Add(report, new { number, artist, title, referencePath, status = "not-found", path = (string?)null, reason = "No playable exact ISRC match." }); continue; }
                string name = $"{number:D4} - {BatchDownload.Safe(artist)} - {BatchDownload.Safe(title)}.flac";
                string destination = Path.Combine(output, name);
                if (File.Exists(destination)) { Add(report, new { number, artist, title, referencePath, status = "exists", path = destination, reason = "Destination already exists; not overwritten." }); continue; }
                string? saved = null, error = null, selected = null; double? similarity = null; var reviewFiles = new List<object>();
                foreach (var candidate in candidates)
                {
                    try
                    {
                        string id = Text(candidate, "id") ?? "";
                        Console.Error.WriteLine($"Downloading {number}: {artist} - {title}...");
                        await MonochromeDownload.TransferAsync(provider, id, destination);
                        saved = destination; selected = id; error = null; similarity = null;
                        if (!string.IsNullOrWhiteSpace(referencePath))
                        {
                            try
                            {
                                var evidence = await FingerprintComparison.CompareAsync(referencePath, destination);
                                similarity = evidence.FingerprintBitSimilarity;
                                if (similarity < 0.55)
                                {
                                    var reviewDir = Path.Combine(output, "needs-review"); Directory.CreateDirectory(reviewDir);
                                    var reviewPath = Path.Combine(reviewDir, $"{Guid.NewGuid():N} - {name}");
                                    File.Move(destination, reviewPath, overwrite: false);
                                    reviewFiles.Add(new { path = reviewPath, id, similarity }); saved = null; selected = null;
                                    error = "Low experimental fingerprint similarity; file retained for review."; continue;
                                }
                            }
                            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception)
                            { error = $"Fingerprint check unavailable: {e.Message}"; }
                        }
                        break;
                    }
                    catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException)
                    { error = e.Message; }
                }
                Add(report, new { number, artist, title, referencePath, status = saved is null ? "failed" : "downloaded-unverified", path = saved, provider = provider.ToString(), candidateId = selected, fingerprintSimilarity = similarity, reviewFiles, reason = saved is null ? error ?? "No candidate could be downloaded." : error ?? "Candidate requires quality and recording review." });
            }
            Console.WriteLine(JsonSerializer.Serialize(new { results = report }, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or JsonException or KeyNotFoundException)
        { Console.Error.WriteLine($"Monochrome batch download failed: {e.Message}"); return 1; }
    }
    private static void Add(List<object> report, object item)
    {
        report.Add(item);
        Console.Error.WriteLine("GROOVE_RESULT:" + JsonSerializer.Serialize(item, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
    }
    private static string? Text(JsonElement element, string key) => element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
