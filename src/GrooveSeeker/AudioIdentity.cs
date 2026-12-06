using System.Diagnostics;
using System.Security.Cryptography;

internal static class AudioIdentity
{
    // Native sample rate/channel count; no trimming, normalization or resampling.
    public static async Task<string> CalculateAsync(string path)
    {
        using var tags = TagLib.File.Create(path);
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("GROOVE_FFMPEG") ?? "ffmpeg")
        { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "-v", "error", "-xerror", "-i", Path.GetFullPath(path), "-map", "0:a:0", "-vn", "-c:a", "pcm_f64le", "-f", "f64le", "pipe:1" }) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start ffmpeg.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(QualityAnalysis.Cancellation.Value); timeout.CancelAfter(TimeSpan.FromMinutes(20));
        var errors = process.StandardError.ReadToEndAsync();
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[128 * 1024]; long length = 0; int count;
            while ((count = await process.StandardOutput.BaseStream.ReadAsync(buffer, timeout.Token)) > 0)
            { hash.AppendData(buffer, 0, count); length += count; }
            await process.WaitForExitAsync(timeout.Token);
            if (process.ExitCode != 0 || length == 0) throw new InvalidDataException("Audio decode failed: " + await errors);
            return $"pcm-f64le-v1:{tags.Properties.AudioSampleRate}:{tags.Properties.AudioChannels}:{length}:{Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant()}";
        }
        finally { if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); } }
    }
}
