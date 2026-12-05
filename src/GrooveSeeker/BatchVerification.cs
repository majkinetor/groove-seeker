using System.Diagnostics;
using System.Reflection;
using System.Text.Json;

internal static class BatchVerification
{
    public static async Task<int> RunAsync(string reportPath, string mode = "both")
    {
        try
        {
            if (mode is not ("both" or "spectrum" or "fingerprint")) throw new ArgumentException("Verification mode must be both, spectrum, or fingerprint.");
            using var report = JsonDocument.Parse(await File.ReadAllTextAsync(reportPath));
            var output = new List<object>();
            foreach (var item in report.RootElement.GetProperty("results").EnumerateArray())
            {
                var status = Text(item, "status");
                string? path = Text(item, "path"), reference = Text(item, "referencePath");
                if (status != "downloaded-unverified" || string.IsNullOrWhiteSpace(path))
                { output.Add(new { input = item.Clone(), spectrum = (JsonElement?)null, fingerprint = (JsonElement?)null, errors = Array.Empty<string>() }); continue; }
                Console.Error.WriteLine($"Checking {path}...");
                var errors = new List<string>();
                JsonElement? spectrum = mode is "both" or "spectrum" ? await Invoke(new[] { "spectrum", path }, errors) : null;
                JsonElement? fingerprint = null;
                if (mode is "both" or "fingerprint")
                {
                    if (!string.IsNullOrWhiteSpace(reference)) fingerprint = await Invoke(new[] { "compare", reference, path }, errors);
                    else errors.Add("No original audio was supplied for fingerprint comparison.");
                }
                output.Add(new { input = item.Clone(), spectrum, fingerprint, errors });
            }
            Console.WriteLine(JsonSerializer.Serialize(new { results = output }, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException)
        { Console.Error.WriteLine($"Batch verification failed: {e.Message}"); return 1; }
    }
    private static async Task<JsonElement?> Invoke(string[] args, List<string> errors)
    {
        try
        {
            var start = ChildProcess.Create();
            foreach (var arg in args) start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start verification.");
            var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            var stdout = await output; var stderr = await error;
            if (process.ExitCode != 0) { errors.Add(stderr.Trim()); return null; }
            using var json = JsonDocument.Parse(stdout);
            return json.RootElement.Clone();
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or JsonException)
        { errors.Add(e.Message); return null; }
    }
    private static string? Text(JsonElement item, string key) => item.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
