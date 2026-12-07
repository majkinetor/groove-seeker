using System.Text.Json;

internal static class SoulseekDownload
{
    public static async Task<int> RunAsync(string manifestPath, string indexText, string outputPath, string? recordingIndexText = null)
    {
        try
        {
            using var manifest = JsonDocument.Parse(await System.IO.File.ReadAllTextAsync(manifestPath));
            var result = manifest.RootElement;
            if (recordingIndexText is not null)
            {
                var results = result.GetProperty("results");
                if (!int.TryParse(recordingIndexText, out int recordingIndex) || recordingIndex < 1 || recordingIndex > results.GetArrayLength()) throw new ArgumentException("Recording number is out of range.");
                result = results[recordingIndex - 1];
            }
            var candidates = result.GetProperty("candidates");
            if (!int.TryParse(indexText, out int index) || index < 1 || index > candidates.GetArrayLength()) throw new ArgumentException("Candidate number must be between 1 and the number of candidates.");
            var chosen = candidates[index - 1];
            var user = chosen.GetProperty("user").GetString() ?? throw new InvalidDataException("Candidate has no user.");
            var remotePath = chosen.GetProperty("path").GetString() ?? throw new InvalidDataException("Candidate has no remote path.");
            var size = chosen.GetProperty("size").GetInt64();
            var destination = Path.GetFullPath(outputPath);
            if (System.IO.File.Exists(destination)) throw new IOException("Destination already exists.");
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            using var client = await SoulseekSearch.ConnectAsync();
            Console.Error.WriteLine($"Downloading candidate {index} from {user}...");
            await TransferAsync(client, user, remotePath, size, destination, timeout.Token);
            Console.WriteLine(JsonSerializer.Serialize(new { output = destination, user, remotePath, size }, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException or OperationCanceledException or TimeoutException or Soulseek.SoulseekClientException)
        {
            Console.Error.WriteLine($"Download failed: {e.Message}");
            return 1;
        }
    }

    public static async Task TransferAsync(Soulseek.SoulseekClient client, string user, string remotePath, long size, string destination, CancellationToken cancellationToken, Action<string>? onProgress = null, TimeSpan? startTimeout = null)
    {
        var parent = Path.GetDirectoryName(destination)!;
        if (!Directory.Exists(parent)) throw new DirectoryNotFoundException("Destination directory does not exist.");
        if (System.IO.File.Exists(destination)) throw new IOException("Destination already exists.");
        string? temporary = Path.Combine(parent, ".groove-seeker-" + Guid.NewGuid().ToString("N") + ".partial");
        bool temporaryCreated = false;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        long lastReportMs = -1000;
        int transferStarted = 0;
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (startTimeout is { } st) linkedCts.CancelAfter(st);
        void MarkStarted()
        {
            if (Interlocked.Exchange(ref transferStarted, 1) == 0 && startTimeout.HasValue)
            {
                try { linkedCts.CancelAfter(Timeout.InfiniteTimeSpan); } catch (ObjectDisposedException) { }
            }
        }
        var options = new Soulseek.TransferOptions(
            stateChanged: e =>
            {
                if (e.Transfer.State.HasFlag(Soulseek.TransferStates.InProgress)) MarkStarted();
                if (onProgress is null) return;
                if (e.Transfer.State.HasFlag(Soulseek.TransferStates.Queued)) onProgress("Queued...");
                else if (e.Transfer.State.HasFlag(Soulseek.TransferStates.Initializing)) onProgress("Connecting...");
            },
            progressUpdated: e =>
            {
                if (e.Transfer.BytesTransferred > 0) MarkStarted();
                if (onProgress is null) return;
                long now = watch.ElapsedMilliseconds;
                if (now - lastReportMs < 800 && e.Transfer.PercentComplete < 100) return;
                lastReportMs = now;
                double mbDone = e.Transfer.BytesTransferred / 1048576.0;
                double mbTotal = Math.Max(e.Transfer.Size, 1) / 1048576.0;
                double spd = e.Transfer.AverageSpeed;
                string rate = spd >= 1048576
                    ? string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:F1} MB/s", spd / 1048576.0)
                    : string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:F0} KB/s", spd / 1024.0);
                onProgress(string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:F0}% | {1:F1}/{2:F1} MB | {3}", e.Transfer.PercentComplete, mbDone, mbTotal, rate));
            });
        try
        {
            await client.DownloadAsync(user, remotePath, () =>
            {
                MarkStarted();
                Stream stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                temporaryCreated = true;
                return Task.FromResult(stream);
            }, size: size, options: options, cancellationToken: linkedCts.Token);
            System.IO.File.Move(temporary, destination, overwrite: false);
            temporary = null;
        }
        catch (OperationCanceledException) when (startTimeout is { } st2 && transferStarted == 0 && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"Timed out waiting in queue ({(int)st2.TotalSeconds}s).");
        }
        finally
        {
            if (temporaryCreated && temporary is not null && System.IO.File.Exists(temporary))
            {
                try { System.IO.File.Delete(temporary); } catch (IOException) { Console.Error.WriteLine($"Could not remove partial download: {temporary}"); }
            }
        }
    }
}
