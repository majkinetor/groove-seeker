using System.Diagnostics;
using System.Numerics;
using System.Text.Json;

internal static class FingerprintComparison
{
    private record Fingerprint(double Duration, uint[] Values);
    internal record Evidence(string First, string Second, double FirstDurationSeconds, double SecondDurationSeconds, double FingerprintBitSimilarity, int OffsetFrames, int ComparedFrames, string Note) { public double[] SegmentSimilarities {get;init;} = []; public double ReferenceCoverage {get;init;} }
    public static async Task<int> RunAsync(string first, string second)
    {
        try
        {
            var evidence = await CompareAsync(first, second);
            Console.WriteLine(JsonSerializer.Serialize(evidence, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
            return 0;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { Console.Error.WriteLine($"Fingerprint comparison failed: {e.Message}"); return 1; }
    }
    public static async Task<Evidence> CompareAsync(string first, string second)
    {
            var left = await Calculate(first);
            var right = await Calculate(second);
            int minLength = Math.Min(left.Values.Length, right.Values.Length);
            if (minLength < 50) throw new InvalidDataException("Audio is too short for a useful comparison.");
            double best = -1; int bestOffset = 0, bestOverlap = 0;
            int required = (int)Math.Ceiling(minLength * 0.8);
            for (int offset = -120; offset <= 120; offset++)
            {
                int startLeft = Math.Max(0, -offset), startRight = Math.Max(0, offset);
                int overlap = Math.Min(left.Values.Length - startLeft, right.Values.Length - startRight);
                if (overlap < required) continue;
                long differentBits = 0;
                for (int i = 0; i < overlap; i++) differentBits += BitOperations.PopCount(left.Values[startLeft + i] ^ right.Values[startRight + i]);
                var similarity = 1.0 - differentBits / (32.0 * overlap);
                if (similarity > best) { best = similarity; bestOffset = offset; bestOverlap = overlap; }
            }
            var segments = new List<double>();
            int leftStart=Math.Max(0,-bestOffset),rightStart=Math.Max(0,bestOffset);
            for(int start=0;start<bestOverlap;start+=80) { int count=Math.Min(80,bestOverlap-start);long bits=0;for(int i=0;i<count;i++)bits+=BitOperations.PopCount(left.Values[leftStart+start+i]^right.Values[rightStart+start+i]);segments.Add(1-bits/(32.0*count)); }
            return new Evidence(first, second, left.Duration, right.Duration, Math.Round(best, 4), bestOffset, bestOverlap, "Full-track raw Chromaprint bit similarity; not a probability or proof of source quality. Low segment scores may indicate edits, different mixes, or timing drift.") {SegmentSimilarities=segments.ToArray(),ReferenceCoverage=bestOverlap/(double)left.Values.Length};
    }
    private static async Task<Fingerprint> Calculate(string path)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("GROOVE_FPCALC") ?? "fpcalc") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in new[] { "-raw", "-json", "-length", "0", Path.GetFullPath(path) }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start fpcalc.");
        var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(QualityAnalysis.Cancellation.Value); timeout.CancelAfter(TimeSpan.FromMinutes(30));
        try { await process.WaitForExitAsync(timeout.Token); } finally { if(!process.HasExited){process.Kill(true);await process.WaitForExitAsync();} }
        var output = await stdout; var error = await stderr;
        if (process.ExitCode != 0) throw new InvalidOperationException($"fpcalc failed: {error.Trim()}");
        using var json = JsonDocument.Parse(output);
        return new(json.RootElement.GetProperty("duration").GetDouble(), json.RootElement.GetProperty("fingerprint").EnumerateArray().Select(v => v.GetUInt32()).ToArray());
    }
}
