using System.Diagnostics;
using System.Numerics;
using System.Text.Json;

internal static class SpectrumAnalysis
{
    private const int SampleRate = 44100, Window = 4096, MaxSeconds = 60;
    public static async Task<int> RunAsync(string path)
    {
        try
        {
            using var audio = TagLib.File.Create(path);
            int originalRate = audio.Properties.AudioSampleRate;
            var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("GROOVE_FFMPEG") ?? "ffmpeg") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var arg in new[] { "-v", "error", "-i", Path.GetFullPath(path), "-t", MaxSeconds.ToString(), "-vn", "-ac", "1", "-ar", SampleRate.ToString(), "-f", "f32le", "pipe:1" }) start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start ffmpeg.");
            var errors = process.StandardError.ReadToEndAsync();
            var buffer = new byte[Window * 4];
            double[] power = new double[Window / 2 + 1];
            int frames = 0;
            while (true)
            {
                int read = 0;
                while (read < buffer.Length) { int n = await process.StandardOutput.BaseStream.ReadAsync(buffer.AsMemory(read)); if (n == 0) break; read += n; }
                if (read < buffer.Length) break;
                var fft = new Complex[Window];
                for (int i = 0; i < Window; i++)
                {
                    float sample = BitConverter.ToSingle(buffer, i * 4);
                    fft[i] = sample * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (Window - 1)));
                }
                Transform(fft);
                for (int i = 0; i < power.Length; i++) power[i] += fft[i].Magnitude * fft[i].Magnitude;
                frames++;
            }
            await process.WaitForExitAsync();
            var errorText = await errors;
            if (process.ExitCode != 0) throw new InvalidOperationException($"ffmpeg failed: {errorText.Trim()}");
            if (frames == 0) throw new InvalidDataException("Audio is too short to analyze.");
            var bands = new[] { (0, 5000), (5000, 10000), (10000, 14000), (14000, 16000), (16000, 18000), (18000, 20000), (20000, 22050) };
            double total = power.Sum();
            if (total <= 1e-20) throw new InvalidDataException("No audible signal detected.");
            var results = bands.Select(b => new { fromHz = b.Item1, toHz = b.Item2, energyDbRelativeToTotal = Math.Round(10 * Math.Log10(Math.Max(1e-20, power.Where((_, i) => i * SampleRate / (double)Window >= b.Item1 && i * SampleRate / (double)Window < b.Item2).Sum()) / total), 1) }).ToArray();
            var discontinuities = results.Zip(results.Skip(1), (lower, upper) => new { boundaryHz = upper.fromHz, dropDb = Math.Round(lower.energyDbRelativeToTotal - upper.energyDbRelativeToTotal, 1), lowerDb = lower.energyDbRelativeToTotal, upperDb = upper.energyDbRelativeToTotal }).Where(x => x.boundaryHz >= 14000 && x.boundaryHz < originalRate / 2 && x.dropDb >= 12 && x.lowerDb > -65 && x.upperDb < -25).ToArray();
            Console.WriteLine(JsonSerializer.Serialize(new { path, originalSampleRate = originalRate, analyzedSeconds = Math.Round(frames * Window / (double)SampleRate, 2), bands = results, possibleLowpass = discontinuities, note = "Experimental spectral warnings are not proof of lossy transcoding; mastering, source bandwidth and recording conditions can produce similar patterns. No warning does not prove lossless origin." }, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception or TagLib.CorruptFileException or TagLib.UnsupportedFormatException)
        { Console.Error.WriteLine($"Spectrum analysis failed: {e.Message}"); return 1; }
    }
    internal static void Transform(Complex[] a)
    {
        int n = a.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) (a[i], a[j]) = (a[j], a[i]);
        }
        for (int len = 2; len <= n; len <<= 1)
        {
            var step = Complex.FromPolarCoordinates(1, -2 * Math.PI / len);
            for (int i = 0; i < n; i += len)
            {
                var factor = Complex.One;
                for (int j = 0; j < len / 2; j++)
                {
                    var even = a[i + j]; var odd = a[i + j + len / 2] * factor;
                    a[i + j] = even + odd; a[i + j + len / 2] = even - odd; factor *= step;
                }
            }
        }
    }
}
