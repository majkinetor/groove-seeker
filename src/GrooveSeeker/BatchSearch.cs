using System.Collections.Concurrent;
using System.Text.Json;

internal record InputRecording(string? Path, string? Artist, string? Title, double? DurationSeconds, string? Album, int? Year, string[] Isrcs, string? MusicBrainzRecordingId, string? SourceUrl = null, string? OriginalTitle = null, bool NeedsReview = false, JsonElement? SourceMetadata = null);
internal static class BatchSearch
{
    public static async Task<int> RunAndFetchAsync(string path, string limitText, string checkpointPath, string outputDirectory, bool compareFingerprints = true, int target = 3, HashSet<int>? skipTracks = null)
    {
        try
        {
            if (!int.TryParse(limitText, out int limit) || limit < 1) throw new ArgumentException("Limit must be a positive integer.");
            if (target < 1 || target > 20) throw new ArgumentException("Distinct candidate target must be between 1 and 20.");
            var output = Path.GetFullPath(outputDirectory);
            if (!Directory.Exists(output)) throw new DirectoryNotFoundException("Output directory must already exist.");
            var input = await File.ReadAllTextAsync(path);
            var recordings = Parse(input);
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(input)));
            var searchResults = new List<object>();
            bool checkpointOwned = false;
            if (File.Exists(checkpointPath))
            {
                using var checkpoint = JsonDocument.Parse(await File.ReadAllTextAsync(checkpointPath));
                var root = checkpoint.RootElement;
                if (!root.TryGetProperty("schema", out var schema) || schema.GetInt32() != 1 || !root.TryGetProperty("inputHash", out var existingHash) || existingHash.GetString() != hash) throw new InvalidDataException("Checkpoint does not match this input; use a different checkpoint path.");
                searchResults.AddRange(root.GetProperty("results").EnumerateArray().Select(x => (object)x.Clone()));
                if (searchResults.Count > recordings.Count) throw new InvalidDataException("Checkpoint has more results than the input.");
                checkpointOwned = true;
            }
            var report = new List<object>();
            var acquisition = new List<object>();
            var reportSync = new object();
            var stderrSync = new object();
            using var saveAcqLock = new SemaphoreSlim(1, 1);
            using var saveCpLock = new SemaphoreSlim(1, 1);
            using var trackWorkers = new SemaphoreSlim(4, 4);
            using var globalSlots = new SemaphoreSlim(4, 4);
            var peerLocks = new ConcurrentDictionary<string, SemaphoreSlim>(StringComparer.OrdinalIgnoreCase);
            var reportPath = Path.Combine(output, $"acquisition-{Guid.NewGuid():N}.json");
            var camel = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
            void LogErr(string line) { lock (stderrSync) Console.Error.WriteLine(line); }
            void AddReport(object entry)
            {
                lock (reportSync) report.Add(entry);
                lock (stderrSync) Console.Error.WriteLine("GROOVE_RESULT:" + JsonSerializer.Serialize(entry, camel));
            }
            void AddAcquisition(object entry)
            {
                lock (reportSync) acquisition.Add(entry);
                lock (stderrSync) Console.Error.WriteLine("GROOVE_ATTEMPT:" + JsonSerializer.Serialize(entry, camel));
            }
            async Task SaveAcqAsync()
            {
                await saveAcqLock.WaitAsync();
                try
                {
                    object[] reportSnap, acqSnap;
                    lock (reportSync) { reportSnap = report.ToArray(); acqSnap = acquisition.ToArray(); }
                    var temporary = reportPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(new { results = reportSnap, acquisition = acqSnap, distinctTarget = target, identityMode = "exact-decoded-audio", reportPath }, new JsonSerializerOptions { WriteIndented = true }));
                    File.Move(temporary, reportPath, overwrite: true);
                }
                finally { saveAcqLock.Release(); }
            }
            var pending = recordings.Skip(searchResults.Count).Take(Math.Max(0, limit - searchResults.Count)).ToArray();
            var client = await SoulseekSearch.ConnectAsync();
            var downloadTasks = new List<Task>();
            var dlTasksSync = new object();
            void EnqueueDownload(object searchItem, int trackNumber)
            {
                if (skipTracks?.Contains(trackNumber) == true) return;
                using var raw = JsonSerializer.SerializeToDocument(searchItem, camel);
                var fields=raw.RootElement.EnumerateObject().ToDictionary(p=>p.Name,p=>(object)p.Value.Clone());
                if(raw.RootElement.TryGetProperty("recording",out var rec)&&rec.TryGetProperty("sourceMetadata",out var meta)&&meta.ValueKind==JsonValueKind.Object)
                {
                    foreach(string key in new[]{"existingPaths","existingPeers"})if(meta.TryGetProperty(key,out var v))fields[key]=v.Clone();
                    if(meta.TryGetProperty("trackNumber",out var number)&&number.TryGetInt32(out int originalNumber)&&originalNumber>0)trackNumber=originalNumber;
                }
                var doc=JsonSerializer.SerializeToDocument(fields,camel);
                var task = Task.Run(async () =>
                {
                    await trackWorkers.WaitAsync();
                    try
                    {
                        await BatchDownload.DownloadTrackAsync(client, doc.RootElement, trackNumber, output, compareFingerprints, target, globalSlots, peerLocks, AddReport, AddAcquisition, SaveAcqAsync, LogErr);
                    }
                    finally { trackWorkers.Release(); doc.Dispose(); }
                });
                lock (dlTasksSync) downloadTasks.Add(task);
            }
            try
            {
                for (int i = 0; i < searchResults.Count; i++)
                {
                    LogErr(RestoredResultLine(i, searchResults[i]));
                    EnqueueDownload(searchResults[i], i + 1);
                }
                int firstIndex = searchResults.Count;
                var completed = new object?[pending.Length];
                await Parallel.ForEachAsync(Enumerable.Range(0, pending.Length), new ParallelOptions { MaxDegreeOfParallelism = 2 }, async (index, cancellation) =>
                {
                    var recording = pending[index];
                    object item;
                    object? preview = null;
                    int trackNumber = firstIndex + index + 1;
                    bool named = Queries(recording).Length > 0;
                    if (!named)
                        item = new { recording, status = "skipped", reason = "Search requires artist and title.", candidates = Array.Empty<SearchCandidate>() };
                    else
                    {
                        string query = string.Join(" | ", Queries(recording));
                        LogErr($"Searching {trackNumber}: {query}");
                        try
                        {
                            var reference = new RecordingReference(recording.Artist ?? "", recording.Title ?? "", recording.DurationSeconds ?? 0, CustomPhrases(recording));
                            var slskTask = SearchAllAsync(client, Queries(recording), reference);
                            var candidates = (await slskTask).OrderByDescending(c => c.MatchScore ?? 0).ToArray();
                            item = new { recording, status = "searched", reason = (string?)null, candidates };
                            preview = new { recording, status = "searched", reason = (string?)null, candidates = candidates.Take(100).ToArray(), totalCandidates = candidates.Length, previewOnly = candidates.Length > 100 };
                        }
                        catch (Exception e) when (e is Soulseek.SoulseekClientException or TimeoutException or InvalidOperationException or SynchronizationLockException)
                        { item = new { recording, status = "failed", reason = e.Message, candidates = Array.Empty<SearchCandidate>() }; }
                    }
                    await saveCpLock.WaitAsync(cancellation);
                    try
                    {
                        completed[index] = item;
                        LogErr("GROOVE_RESULT:" + JsonSerializer.Serialize(new { index = firstIndex + index, item = preview ?? item }, camel));
                        while (searchResults.Count - firstIndex < completed.Length && completed[searchResults.Count - firstIndex] is { } next) searchResults.Add(next);
                        await SaveCheckpoint(checkpointPath, hash, searchResults, checkpointOwned);
                        checkpointOwned = true;
                    }
                    finally { saveCpLock.Release(); }
                    EnqueueDownload(item, trackNumber);
                });
                Task[] allDownloads;
                lock (dlTasksSync) allDownloads = downloadTasks.ToArray();
                await Task.WhenAll(allDownloads);
                await SaveAcqAsync();
            }
            finally
            {
                try { client?.Dispose(); }
                catch (SynchronizationLockException e) { LogErr($"Soulseek shutdown warning: {e.Message}"); }
            }
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                search = new { inputCount = recordings.Count, processed = searchResults.Count, results = searchResults },
                download = new { results = report, acquisition, distinctTarget = target, identityMode = "exact-decoded-audio", reportPath }
            }, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
            return 0;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or JsonException or InvalidOperationException or FormatException or Soulseek.SoulseekClientException)
        { Console.Error.WriteLine($"Search & download failed: {e.Message}"); return 1; }
    }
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
            for (int i = 0; i < results.Count; i++) Console.Error.WriteLine(RestoredResultLine(i, results[i]));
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
                if (Queries(recording).Length == 0)
                    item = new { recording, status = "skipped", reason = "Soulseek search requires artist and title; ISRC-only lookup is not supported by this source.", candidates = Array.Empty<SearchCandidate>() };
                else
                {
                    string query = string.Join(" | ", Queries(recording));
                    Console.Error.WriteLine($"Searching {firstIndex + index + 1}: {query}");
                    try
                    {
                        var reference = new RecordingReference(recording.Artist ?? "", recording.Title ?? "", recording.DurationSeconds ?? 0, CustomPhrases(recording));
                        var candidates = (await SearchAllAsync(client!, Queries(recording), reference)).OrderByDescending(c => c.MatchScore ?? 0).ToArray();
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

    private static string RestoredResultLine(int index, object restored)
    {
        if (restored is JsonElement el && el.TryGetProperty("candidates", out var cands) && cands.ValueKind == JsonValueKind.Array && cands.GetArrayLength() > 100)
        {
            var f = el.EnumerateObject().ToDictionary(p => p.Name, p => (object)p.Value);
            f["candidates"] = cands.EnumerateArray().Take(100).ToArray(); f["totalCandidates"] = cands.GetArrayLength(); f["previewOnly"] = true;
            restored = f;
        }
        return "GROOVE_RESULT:" + JsonSerializer.Serialize(new { index, item = restored }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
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
    // Search phrases: custom "searchPhrases" from the input when given, otherwise "Artist Title".
    internal static string[] Queries(InputRecording r)
    {
        if (r.SourceMetadata is { ValueKind: JsonValueKind.Object } m && m.TryGetProperty("searchPhrases", out var p) && p.ValueKind == JsonValueKind.Array)
        {
            var custom = p.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (custom.Length > 0) return custom;
        }
        return string.IsNullOrWhiteSpace(r.Artist) || string.IsNullOrWhiteSpace(r.Title) ? [] : [$"{r.Artist} {r.Title}".Trim()];
    }
    static string[]? CustomPhrases(InputRecording r)
    {
        var q = Queries(r);
        return q.Length == 1 && q[0] == $"{r.Artist} {r.Title}".Trim() ? null : q;
    }
    // Runs every phrase and merges the candidates, keeping one entry per user and path.
    static async Task<SearchCandidate[]> SearchAllAsync(Soulseek.SoulseekClient client, string[] queries, RecordingReference reference)
    {
        if (queries.Length == 1) return await SoulseekSearch.SearchAsync(client, queries[0], reference);
        var merged = new Dictionary<(string, string), SearchCandidate>();
        Exception? last = null;
        int ok = 0;
        foreach (var q in queries)
        {
            try { foreach (var c in await SoulseekSearch.SearchAsync(client, q, reference)) merged.TryAdd((c.User, c.Path), c); ok++; }
            catch (Exception e) when (e is Soulseek.SoulseekClientException or TimeoutException) { last = e; }
        }
        if (ok == 0 && last is not null) throw last;
        return merged.Values.ToArray();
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
