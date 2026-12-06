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

    public static async Task TransferAsync(Soulseek.SoulseekClient client, string user, string remotePath, long size, string destination, CancellationToken cancellationToken)
    {
        var parent = Path.GetDirectoryName(destination)!;
        if (!Directory.Exists(parent)) throw new DirectoryNotFoundException("Destination directory does not exist.");
        if (System.IO.File.Exists(destination)) throw new IOException("Destination already exists.");
        string? temporary = Path.Combine(parent, ".groove-seeker-" + Guid.NewGuid().ToString("N") + ".partial");
        bool temporaryCreated = false;
        try
        {
            await client.DownloadAsync(user, remotePath, () =>
            {
                Stream stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                temporaryCreated = true;
                return Task.FromResult(stream);
            }, size: size, cancellationToken: cancellationToken);
            System.IO.File.Move(temporary, destination, overwrite: false);
            temporary = null;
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
