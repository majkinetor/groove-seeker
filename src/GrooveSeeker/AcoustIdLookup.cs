using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

internal static class AcoustIdLookup
{
    public static async Task<int> RunAsync(string audioPath, string? expectedMbid)
    {
        try
        {
            var key = Environment.GetEnvironmentVariable("GROOVE_ACOUSTID_CLIENT_ID");
            if (string.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("Set GROOVE_ACOUSTID_CLIENT_ID to an AcoustID application key.");
            if (expectedMbid is not null && !Guid.TryParse(expectedMbid, out _)) throw new ArgumentException("Expected recording MBID is invalid.");
            var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("GROOVE_FPCALC") ?? "fpcalc") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var arg in new[] { "-json", "-length", "120", Path.GetFullPath(audioPath) }) start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start fpcalc.");
            var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            var output = await stdout; var error = await stderr;
            if (process.ExitCode != 0) throw new InvalidOperationException($"fpcalc failed: {error.Trim()}");
            using var fingerprint = JsonDocument.Parse(output);
            var value = fingerprint.RootElement.GetProperty("fingerprint").GetString() ?? throw new InvalidDataException("Fingerprint is missing.");
            var duration = (int)Math.Round(fingerprint.RootElement.GetProperty("duration").GetDouble());
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            using var body = new FormUrlEncodedContent(new Dictionary<string, string> { ["client"] = key, ["duration"] = duration.ToString(CultureInfo.InvariantCulture), ["fingerprint"] = value, ["meta"] = "recordings" });
            using var response = await http.PostAsync("https://api.acoustid.org/v2/lookup", body);
            response.EnsureSuccessStatusCode();
            using var result = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            if (result.RootElement.GetProperty("status").GetString() != "ok") throw new InvalidOperationException("AcoustID returned an error.");
            var matches = result.RootElement.TryGetProperty("results", out var entries) && entries.ValueKind == JsonValueKind.Array ? entries.Clone() : JsonSerializer.SerializeToElement(Array.Empty<object>());
            bool? expectedFound = expectedMbid is null ? null : matches.EnumerateArray().Any(entry => entry.TryGetProperty("recordings", out var recs) && recs.ValueKind == JsonValueKind.Array && recs.EnumerateArray().Any(r => r.TryGetProperty("id", out var id) && string.Equals(id.GetString(), expectedMbid, StringComparison.OrdinalIgnoreCase)));
            Console.WriteLine(JsonSerializer.Serialize(new { audioPath, expectedMbid, expectedFound, results = matches, note = "AcoustID matches are evidence, not proof; absent results may reflect database coverage." }, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception or JsonException or HttpRequestException or TaskCanceledException or ArgumentException or KeyNotFoundException)
        { Console.Error.WriteLine($"AcoustID lookup failed: {e.Message}"); return 1; }
    }
}
