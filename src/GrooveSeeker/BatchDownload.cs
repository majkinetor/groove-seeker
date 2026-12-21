using System.Collections.Concurrent;
using System.Text.Json;

internal static class BatchDownload
{
    public static async Task<int> RunAsync(string manifestPath, string outputDirectory, bool compareFingerprints = true, int target = 3)
    {
        try
        {
            if (target < 1 || target > 20) throw new ArgumentException("Distinct candidate target must be between 1 and 20.");
            using var json = JsonDocument.Parse(await File.ReadAllTextAsync(manifestPath));
            var results = json.RootElement.GetProperty("results");
            var output = Path.GetFullPath(outputDirectory);
            if (!Directory.Exists(output)) throw new DirectoryNotFoundException("Output directory must already exist.");
            var report = new List<object>();
            var acquisition = new List<object>();
            var reportSync = new object();
            var stderrSync = new object();
            using var saveLock = new SemaphoreSlim(1, 1);
            var peerLocks = new ConcurrentDictionary<string, SemaphoreSlim>(StringComparer.OrdinalIgnoreCase);
            var reportPath = Path.Combine(output, $"acquisition-{Guid.NewGuid():N}.json");
            void LogErr(string line) { lock (stderrSync) Console.Error.WriteLine(line); }
            void AddReport(object entry)
            {
                lock (reportSync) report.Add(entry);
                lock (stderrSync) Console.Error.WriteLine("GROOVE_RESULT:" + JsonSerializer.Serialize(entry));
            }
            void AddAcquisition(object entry)
            {
                lock (reportSync) acquisition.Add(entry);
                lock (stderrSync) Console.Error.WriteLine("GROOVE_ATTEMPT:" + JsonSerializer.Serialize(entry, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
            }
            async Task SaveAsync()
            {
                await saveLock.WaitAsync();
                try
                {
                    object[] reportSnap, acqSnap;
                    lock (reportSync) { reportSnap = report.ToArray(); acqSnap = acquisition.ToArray(); }
                    var temporary = reportPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(new { results = reportSnap, acquisition = acqSnap, distinctTarget = target, identityMode = "exact-decoded-audio", reportPath }, new JsonSerializerOptions { WriteIndented = true }));
                    File.Move(temporary, reportPath, overwrite: true);
                }
                finally { saveLock.Release(); }
            }
            using var client = await SoulseekSearch.ConnectAsync();
            var items = results.EnumerateArray().Select((result, idx) => (number: idx + 1, result)).ToArray();
            using var trackWorkers = new SemaphoreSlim(4, 4);
            using var globalSlots = new SemaphoreSlim(4, 4);
            await Task.WhenAll(items.Select(async pair =>
            {
                var result = pair.result;
                int number = result.TryGetProperty("trackNumber", out var tn) && tn.ValueKind == JsonValueKind.Number ? tn.GetInt32() : pair.number;
                await trackWorkers.WaitAsync();
                try
                {
                    await DownloadTrackAsync(client, result, number, output, compareFingerprints, target, globalSlots, peerLocks, AddReport, AddAcquisition, SaveAsync, LogErr);
                }
                finally { trackWorkers.Release(); }
            }));
            await SaveAsync();
            Console.WriteLine(JsonSerializer.Serialize(new { results = report, acquisition, distinctTarget = target, identityMode = "exact-decoded-audio", reportPath }, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException or Soulseek.SoulseekClientException)
        { Console.Error.WriteLine($"Batch download failed: {e.Message}"); return 1; }
    }

    internal static async Task DownloadTrackAsync(
        Soulseek.SoulseekClient? client,
        JsonElement result,
        int number,
        string output,
        bool compareFingerprints,
        int target,
        SemaphoreSlim globalSlots,
        ConcurrentDictionary<string, SemaphoreSlim> peerLocks,
        Action<object> addReport,
        Action<object> addAcquisition,
        Func<Task> saveAsync,
        Action<string> logErr)
    {
        var recording = result.GetProperty("recording");
        string artist = Text(recording, "artist") ?? "Unknown artist", title = Text(recording, "title") ?? "Unknown title";
        string trackLabel = string.Join(" — ", new[] { artist, title }.Where(s => !string.IsNullOrWhiteSpace(s)));
        bool review = recording.TryGetProperty("needsReview", out var flag) && flag.ValueKind == JsonValueKind.True;
        var referencePath = Text(recording, "path");
        if (review) { addReport(new { number, artist, title, referencePath, status = "needs-review", path = (string?)null, reason = "Input interpretation requires review." }); await saveAsync(); return; }
        if (Text(result, "status") != "searched") { addReport(new { number, artist, title, referencePath, status = "not-searched", path = (string?)null, reason = Text(result, "reason") ?? "Input was not searched." }); await saveAsync(); return; }
        double refSeconds = recording.TryGetProperty("durationSeconds", out var rd) && rd.ValueKind == JsonValueKind.Number ? rd.GetDouble() : 0;
        bool PlausibleLength(JsonElement c)
        {
            if (refSeconds <= 0) return true;
            if (c.TryGetProperty("durationSeconds", out var cd) && cd.ValueKind == JsonValueKind.Number && Math.Abs(cd.GetDouble() - refSeconds) > 10) return false;
            // 320 kbps MP3 is 40 kB/s; lossless is larger. Anything far below that cannot hold the whole track (snippets, previews, truncated files).
            return !(c.TryGetProperty("size", out var sz) && sz.ValueKind == JsonValueKind.Number && sz.GetInt64() > 0 && sz.GetInt64() < refSeconds * 40000 * 0.8);
        }
        var eligible = result.GetProperty("candidates").EnumerateArray().Where(c => c.TryGetProperty("matchScore", out var score) && score.ValueKind == JsonValueKind.Number && score.GetDouble() >= 0.8 && PlausibleLength(c)).ToArray();
        // Candidates the owner picked by hand skip the name, length and format filters, and each one is fetched.
        bool manual = result.TryGetProperty("manual", out var mf) && mf.ValueKind == JsonValueKind.True;
        if (manual) { eligible = result.GetProperty("candidates").EnumerateArray().ToArray(); target = eligible.Length; }
        var choices = manual ? eligible : eligible.Where(IsLossless).OrderByDescending(c => c.GetProperty("matchScore").GetDouble()).Concat(eligible.Where(IsHighBitrateMp3).OrderByDescending(c => c.GetProperty("matchScore").GetDouble())).Take(target * 5).ToArray();
        if (choices.Length == 0) { addReport(new { number, artist, title, referencePath, status = "not-found", path = (string?)null, reason = "No advertised lossless or 320 kbps MP3 candidate met the name and duration threshold." }); await saveAsync(); return; }
        double expectSeconds=refSeconds>0?refSeconds:(!string.IsNullOrWhiteSpace(referencePath)?AudioSeconds(referencePath):0);
        var trackSync = new object();
        var reviewFiles = new List<object>();
        var identities = new HashSet<string>();
        if (!string.IsNullOrWhiteSpace(referencePath))
        {
            try { identities.Add(await AudioIdentity.CalculateAsync(referencePath)); }
            catch (Exception e) { logErr($"Original audio identity unavailable: {e.Message}"); }
        }
        int acquired = 0, attempted = 0, duplicates = 0, inFlight = 0;
        string? lastError = null;
        var existingPeers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (result.TryGetProperty("existingPaths", out var existingArr) && existingArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var ep in existingArr.EnumerateArray())
            {
                string? existingFile = ep.ValueKind == JsonValueKind.String ? ep.GetString() : null;
                if (string.IsNullOrWhiteSpace(existingFile) || !File.Exists(existingFile)) continue;
                try { if(identities.Add(await AudioIdentity.CalculateAsync(existingFile))) acquired++; }
                catch (Exception e) { logErr($"Existing candidate identity unavailable: {e.Message}"); }
            }
        }
        if (result.TryGetProperty("existingPeers", out var peersArr) && peersArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var p in peersArr.EnumerateArray())
                if (p.ValueKind == JsonValueKind.String && p.GetString() is { Length: > 0 } key) existingPeers.Add(key);
        }
        if (acquired >= target) return;
        var allowedExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".flac", ".wav", ".aiff", ".ape", ".wv", ".alac", ".mp3" };
        var queue = new Queue<(string remote, string peer, long size, string ext)>();
        foreach (var choice in choices)
        {
            string remote = Text(choice, "path") ?? "", peer = Text(choice, "user") ?? "";
            string ext = Path.GetExtension(remote).ToLowerInvariant();
            if ((!manual && !allowedExts.Contains(ext)) || existingPeers.Contains($"{peer}|{remote}")) continue;
            queue.Enqueue((remote, peer, choice.GetProperty("size").GetInt64(), ext));
        }
        var activeTasks = new List<Task>();
        while (true)
        {
            int need;
            lock (trackSync) need = target - acquired - inFlight;
            if (need <= 0 || queue.Count == 0)
            {
                if (activeTasks.Count == 0) break;
                var finished = await Task.WhenAny(activeTasks);
                activeTasks.Remove(finished);
                await finished;
                continue;
            }
            bool gotSlot = globalSlots.Wait(0);
            if (!gotSlot)
            {
                if (activeTasks.Count == 0)
                {
                    await globalSlots.WaitAsync();
                    gotSlot = true;
                }
                else
                {
                    var finished = await Task.WhenAny(activeTasks);
                    activeTasks.Remove(finished);
                    await finished;
                    continue;
                }
            }
            var cand = queue.Dequeue();
            int attemptNum, slotDisplay;
            lock (trackSync) { attempted++; attemptNum = attempted; inFlight++; slotDisplay = Math.Min(target, acquired + inFlight); }
            activeTasks.Add(Task.Run(async () =>
            {
                bool slotHeld = true;
                                var peerGate = peerLocks.GetOrAdd(cand.peer, _ => new SemaphoreSlim(1, 1));
                bool peerHeld = false;
                string? error = null;
                string outcome="failed";string? savedPath=null;
                var started=DateTimeOffset.UtcNow;
                try
                {
                    string name = $"{number:D4} - {Safe(artist)} - {Safe(title)} - candidate-{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(cand.peer + "|" + cand.remote)))[..12].ToLowerInvariant()}{cand.ext}";
                    string destination = Path.Combine(output, name);
                    bool reuse = File.Exists(destination) && new FileInfo(destination).Length > 0;
                    using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                    await peerGate.WaitAsync(timeout.Token);
                    peerHeld = true;
                    addAcquisition(new {number,referencePath,artist,title,attempt=attemptNum,remote=cand.remote,peer=cand.peer,outcome="downloading",started});
                    await saveAsync();
                    logErr($"Downloading {number}: {trackLabel} from {cand.peer}...");
                    if (reuse) logErr($"Track {number}: reusing earlier download from {cand.peer}.");
                    else await SoulseekDownload.TransferAsync(client ?? throw new InvalidOperationException("Soulseek is disabled."), cand.peer, cand.remote, cand.size, destination, timeout.Token, msg => logErr($"Downloading {number} ({trackLabel}): [{slotDisplay}/{target}] {msg} ({cand.peer})"), startTimeout: TimeSpan.FromSeconds(20));
                    peerGate.Release(); peerHeld = false;
                    globalSlots.Release(); slotHeld = false;
                    string? fileSha256 = null;
                    double? fingerprintSimilarity = null;
                    try { fileSha256 = await FileIdentity.Sha256Async(destination); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { logErr($"File identity unavailable: {e.Message}"); }
                    string audioIdentity;
                    try { audioIdentity = await AudioIdentity.CalculateAsync(destination); }
                    catch (Exception e) { error = "Audio identity failed: " + e.Message; lock (trackSync) reviewFiles.Add(new { path = destination, reason = error }); return; }
                    double gotSeconds=AudioSeconds(destination);
                    if(expectSeconds>0&&gotSeconds>0&&gotSeconds<expectSeconds-10){outcome="short";error=$"Too short: {gotSeconds:F0} s vs {expectSeconds:F0} s (snippet or truncated).";logErr($"Track {number}: {error}");try{File.Delete(destination);}catch{}return;}
                    bool isDup;
                    lock (trackSync) isDup = identities.Contains(audioIdentity);
                    if (isDup)
                    {
                        outcome="duplicate";
                        int acqSnap, attSnap, dupSnap;
                        lock (trackSync)
                        {
                            duplicates++;
                            reviewFiles.Add(new { path = destination, reason = "Exact decoded-audio duplicate of original or acquired candidate", audioIdentity });
                            acqSnap = acquired; attSnap = attempted; dupSnap = duplicates;
                        }
                        logErr($"Track {number}: duplicate audio; {acqSnap}/{target} distinct, {attSnap} attempted, {dupSnap} duplicates.");
                        return;
                    }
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
                                error = "Low experimental fingerprint similarity; candidate retained for review and another peer tried.";
                                lock (trackSync) reviewFiles.Add(new { path = reviewPath, peer = cand.peer, remotePath = cand.remote, fingerprintSimilarity });
                                return;
                            }
                        }
                        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception)
                        { error = $"Fingerprint check unavailable: {e.Message}"; }
                    }
                    int candNumber, attFinal, dupFinal;
                    bool accepted = false;
                    lock (trackSync)
                    {
                        if (!identities.Contains(audioIdentity))
                        {
                            identities.Add(audioIdentity);
                            acquired++;
                            accepted = true;
                        }
                        else duplicates++;
                        candNumber = acquired; attFinal = attempted; dupFinal = duplicates;
                    }
                    if (accepted)
                    {
                        outcome="downloaded";savedPath=destination;
                        addReport(new { number, artist, title, referencePath, status = "downloaded-unverified", path = destination, peer = cand.peer, remotePath = cand.remote, fileSha256, audioIdentity, fingerprintSimilarity, candidateNumber = candNumber, distinctTarget = target, attempts = attFinal, duplicates = dupFinal, reason = "Exact audio identity is distinct; near-equivalence and quality require review." });
                    }
                    else outcome="duplicate";
                }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException or TimeoutException or Soulseek.SoulseekClientException or InvalidOperationException or HttpRequestException or JsonException or KeyNotFoundException or ArgumentException or FormatException)
                {
                    error = $"{e.GetType().Name}: {e.Message}";
                    logErr($"Downloading {number}: attempt {attemptNum} from {cand.peer} failed: {error}. Trying remaining candidates.");
                }
                finally
                {
                    if (peerHeld) peerGate.Release();
                    if (slotHeld) globalSlots.Release();
                    object[] rfSnap;
                    int acqNow, dupNow;
                    lock (trackSync)
                    {
                        inFlight--;
                        if (error is not null) lastError = error;
                        rfSnap = reviewFiles.ToArray();
                        acqNow = acquired; dupNow = duplicates;
                    }
                    addAcquisition(new { number, referencePath, artist, title, attempt = attemptNum, remote = cand.remote, peer = cand.peer, outcome, path=savedPath, started, completed=DateTimeOffset.UtcNow, distinct = acqNow, duplicates = dupNow, target, reviewFiles = rfSnap, error });
                    await saveAsync();
                }
            }));
        }
        if (activeTasks.Count > 0) await Task.WhenAll(activeTasks);
        logErr($"Track {number}: {acquired}/{target} distinct decoded-audio candidates; {attempted} attempts; {duplicates} duplicates. " + (acquired >= target ? "Target reached." : "Available attempt budget exhausted."));
        if (acquired == 0) { addReport(new { number, artist, title, referencePath, status = "no-distinct-candidate", path = (string?)null, reviewFiles = reviewFiles.ToArray(), attempts = attempted, duplicates, reason = lastError ?? "No distinct candidate acquired." }); await saveAsync(); }
    }
    private static string? Text(JsonElement item, string key) => item.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static double AudioSeconds(string path){try{using var f=TagLib.File.Create(path);return f.Properties.Duration.TotalSeconds;}catch{return 0;}}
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
