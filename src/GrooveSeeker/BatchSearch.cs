using System.Text.Json;

internal record InputRecording(string? Path, string? Artist, string? Title, double? DurationSeconds, string? Album, int? Year, string[] Isrcs, string? MusicBrainzRecordingId, string? SourceUrl = null, string? OriginalTitle = null, bool NeedsReview = false, JsonElement? SourceMetadata = null);
internal static class BatchSearch
{
    public static async Task<int> RunAsync(string path, string limitText, string? checkpointPath = null)
    {
        try
        {
            if (!int.TryParse(limitText, out int limit) || limit < 1) throw new ArgumentException("Limit must be a positive integer.");
            var input = await System.IO.File.ReadAllTextAsync(path);
            var recordings = Parse(input);
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(input)));
            var results = new List<object>();
            bool checkpointOwned = false;
            if (checkpointPath is not null && File.Exists(checkpointPath))
            {
                using var checkpoint = JsonDocument.Parse(await File.ReadAllTextAsync(checkpointPath));
                var root = checkpoint.RootElement;
                if (!root.TryGetProperty("schema", out var schema) || schema.GetInt32() != 1 || !root.TryGetProperty("inputHash", out var existingHash) || existingHash.GetString() != hash) throw new InvalidDataException("Checkpoint does not match this input; use a different checkpoint path.");
                results.AddRange(root.GetProperty("results").EnumerateArray().Select(x => (object)x.Clone()));
                if (results.Count > recordings.Count) throw new InvalidDataException("Checkpoint has more results than the input.");
                checkpointOwned = true;
            }
            if (results.Count >= Math.Min(limit, recordings.Count))
            {
                Console.WriteLine(JsonSerializer.Serialize(new { inputCount = recordings.Count, processed = results.Count, results }, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
                return 0;
            }
            var pending = recordings.Skip(results.Count).Take(Math.Max(0, limit - results.Count)).ToArray();
            var client = pending.Any(r => !string.IsNullOrWhiteSpace(r.Artist) && !string.IsNullOrWhiteSpace(r.Title)) ? await SoulseekSearch.ConnectAsync() : null;
            int firstIndex = results.Count;
            var completed = new object?[pending.Length];
            using var saveGate = new SemaphoreSlim(1, 1);
            try
            {
            await Parallel.ForEachAsync(Enumerable.Range(0, pending.Length), new ParallelOptions { MaxDegreeOfParallelism = 2 }, async (index, cancellation) =>
            {
                var recording = pending[index];
                object item;
                object? preview = null;
                if (string.IsNullOrWhiteSpace(recording.Artist) || string.IsNullOrWhiteSpace(recording.Title))
                    item = new { recording, status = "skipped", reason = "Soulseek search requires artist and title; ISRC-only lookup is not supported by this source.", candidates = Array.Empty<SearchCandidate>() };
                else
                {
                    string query = $"{recording.Artist} {recording.Title}";
                    Console.Error.WriteLine($"Searching {firstIndex + index + 1}: {query}");
                    try
                    {
                        var reference = new RecordingReference(recording.Artist, recording.Title, recording.DurationSeconds ?? 0);
                        var candidates = await SoulseekSearch.SearchAsync(client!, query, reference);
                        item = new { recording, status = "searched", reason = (string?)null, candidates };
                        preview = new { recording, status = "searched", reason = (string?)null, candidates = candidates.Take(100).ToArray(), totalCandidates = candidates.Length, previewOnly = candidates.Length > 100 };
                    }
                    catch (Exception e) when (e is Soulseek.SoulseekClientException or TimeoutException or InvalidOperationException or SynchronizationLockException)
                    { item = new { recording, status = "failed", reason = e.Message, candidates = Array.Empty<SearchCandidate>() }; }
                }
                await saveGate.WaitAsync(cancellation);
                try
                {
                    completed[index] = item;
                    Console.Error.WriteLine("GROOVE_RESULT:" + JsonSerializer.Serialize(new { index = firstIndex + index, item = preview ?? item }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
                    while (results.Count - firstIndex < completed.Length && completed[results.Count - firstIndex] is { } next) results.Add(next);
                    if (checkpointPath is not null) { await SaveCheckpoint(checkpointPath, hash, results, checkpointOwned); checkpointOwned = true; }
                }
                finally { saveGate.Release(); }
            });
            }
            catch (Exception e) { Console.Error.WriteLine($"Batch search worker error: {e}"); throw; }
            finally
            {
                try { client?.Dispose(); }
                catch (SynchronizationLockException e) { Console.Error.WriteLine($"Soulseek shutdown warning: {e.Message}"); }
            }
            Console.WriteLine(JsonSerializer.Serialize(new { inputCount = recordings.Count, processed = results.Count, results }, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
            return 0;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        { Console.Error.WriteLine($"Batch search failed: {e.Message}"); return 1; }
    }

    private static async Task SaveCheckpoint(string path, string hash, List<object> results, bool overwrite)
    {
        string fullPath = Path.GetFullPath(path);
        string temp = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool created = false;
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                await JsonSerializer.SerializeAsync(stream, new { schema = 1, inputHash = hash, results }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
            }
            File.Move(temp, fullPath, overwrite: overwrite);
            created = false;
        }
        finally { if (created && File.Exists(temp)) File.Delete(temp); }
    }
    public static List<InputRecording> Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var array = document.RootElement.ValueKind == JsonValueKind.Array ? document.RootElement : document.RootElement.GetProperty("recordings");
        if (array.ValueKind != JsonValueKind.Array) throw new JsonException("Expected a recordings array.");
        var result = new List<InputRecording>();
        foreach (var item in array.EnumerateArray())
        {
            string? GetString(string key) => item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            string? artist = GetString("artist");
            if (artist is null && item.TryGetProperty("artists", out var artists) && artists.ValueKind == JsonValueKind.Array) artist = artists.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()).FirstOrDefault();
            double? duration = item.TryGetProperty("durationSeconds", out var d) && d.ValueKind == JsonValueKind.Number && d.TryGetDouble(out var seconds) ? seconds : null;
            int? year = item.TryGetProperty("year", out var y) && y.ValueKind == JsonValueKind.Number && y.TryGetInt32(out var n) ? n : null;
            var isrcs = new List<string>();
            if (GetString("isrc") is { } isrc) isrcs.Add(isrc);
            if (item.TryGetProperty("isrcs", out var ids) && ids.ValueKind == JsonValueKind.Array) isrcs.AddRange(ids.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!));
            bool needsReview = item.TryGetProperty("needsReview", out var review) && review.ValueKind == JsonValueKind.True;
            result.Add(new(GetString("path"), artist, GetString("title"), duration, GetString("album"), year, isrcs.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), GetString("musicBrainzRecordingId"), GetString("sourceUrl"), GetString("originalTitle"), needsReview, item.Clone()));
        }
        return result;
    }
}
