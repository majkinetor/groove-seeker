using System.Text.Json;

internal static class HifiBatchDownload
{
    public static async Task<int> RunAsync(string inputPath, string outputDirectory)
    {
        try
        {
            using var document = JsonDocument.Parse(await File.ReadAllTextAsync(inputPath));
            var root = document.RootElement;
            var provider = HifiProvider.ProviderUri(root.GetProperty("provider").GetString() ?? "");
            var results = root.GetProperty("results");
            var output = Path.GetFullPath(outputDirectory);
            if (!Directory.Exists(output)) throw new DirectoryNotFoundException("Output directory must exist.");
            var report = new List<object>(); int number = 0;
            foreach (var item in results.EnumerateArray())
            {
                number++;
                var recording = item.GetProperty("recording");
                string artist = Text(recording, "artist") ?? "Unknown artist", title = Text(recording, "title") ?? "Unknown title";
                string? referencePath = Text(recording, "path");
                if (recording.TryGetProperty("needsReview", out var flag) && flag.ValueKind == JsonValueKind.True)
                { report.Add(new { number, artist, title, referencePath, status = "needs-review", path = (string?)null, reason = "Input needs review." }); continue; }
                var selected = new List<JsonElement>(); var seen = new HashSet<long>();
                var inputIsrcs = recording.TryGetProperty("isrcs", out var identifiers) && identifiers.ValueKind == JsonValueKind.Array ? identifiers.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!.Replace("-", "")).ToHashSet(StringComparer.OrdinalIgnoreCase) : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var search in item.GetProperty("searches").EnumerateArray())
                    foreach (var candidate in search.GetProperty("candidates").EnumerateArray())
                        if (Text(candidate, "isrc") is { } candidateIsrc && inputIsrcs.Contains(candidateIsrc) && string.Equals(candidateIsrc, Text(search, "queryIsrc"), StringComparison.OrdinalIgnoreCase) && candidate.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out var value) && value > 0 && seen.Add(value)) selected.Add(candidate.Clone());
                if (selected.Count == 0) { report.Add(new { number, artist, title, referencePath, status = "not-found", path = (string?)null, reason = "No exact ISRC match was returned." }); continue; }
                string name = $"{number:D4} - {BatchDownload.Safe(artist)} - {BatchDownload.Safe(title)}.flac";
                string destination = Path.Combine(output, name);
                if (File.Exists(destination)) { report.Add(new { number, artist, title, referencePath, status = "exists", path = destination, reason = "Destination already exists; not overwritten." }); continue; }
                string? saved = null, error = null; double? similarity = null; long? chosen = null;
                var reviewFiles = new List<object>();
                foreach (var candidate in selected.Take(3))
                {
                    try
                    {
                        long id = candidate.GetProperty("id").GetInt64();
                        Console.Error.WriteLine($"Resolving {number}: {artist} - {title}...");
                        var resolution = await HifiProvider.ResolveCoreAsync(provider, candidate);
                        await HifiDownload.TransferAsync(resolution, destination);
                        saved = destination; chosen = id; error = null; similarity = null;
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
                                    reviewFiles.Add(new { path = reviewPath, id, similarity }); saved = null; chosen = null;
                                    error = "Low experimental fingerprint similarity; file retained for review."; continue;
                                }
                            }
                            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception)
                            { error = $"Fingerprint check unavailable: {e.Message}"; }
                        }
                        break;
                    }
                    catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or FormatException)
                    { error = e.Message; }
                }
                report.Add(new { number, artist, title, referencePath, status = saved is null ? "failed" : "downloaded-unverified", path = saved, provider = provider.ToString(), candidateId = chosen, fingerprintSimilarity = similarity, reviewFiles, reason = saved is null ? error ?? "No candidate could be downloaded." : error ?? "Candidate requires quality and recording review." });
            }
            Console.WriteLine(JsonSerializer.Serialize(new { results = report }, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or JsonException or KeyNotFoundException)
        { Console.Error.WriteLine($"HiFi batch download failed: {e.Message}"); return 1; }
    }
    private static string? Text(JsonElement element, string key) => element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
