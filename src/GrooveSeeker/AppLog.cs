using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

internal static class AppLog
{
    private static readonly object Sync = new();
    private static string _directoryPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GrooveSeeker", "logs");

    public static void SetDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        lock (Sync) _directoryPath = Path.GetFullPath(path);
    }

    public static void Write(string message)
    {
        try
        {
            lock (Sync)
            {
                Directory.CreateDirectory(_directoryPath);
                string file = Path.Combine(_directoryPath, $"server-{DateTime.Now:yyyy-MM-dd}.log");
                string safe = message.Replace('\r', ' ').Replace('\n', ' ');
                safe = Regex.Replace(safe, @"(?i)\bBearer\s+[^\s,;]+", "Bearer [redacted]");
                safe = Regex.Replace(safe, @"(?i)\b(password|token|api[_-]?key|secret|signature|credential)\s*[=:]\s*[^\s&,;]+", "$1=[redacted]");
                safe = Regex.Replace(safe, @"(https?://[^\s?]+)\?[^\s]+", "$1?[redacted]");
                File.AppendAllText(file, $"{DateTimeOffset.Now:O} {safe}{Environment.NewLine}", new UTF8Encoding(false));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { Console.Error.WriteLine($"Could not write application log: {e.Message}"); }
    }

    public static void Progress(string job, string line)
    {
        if (!line.StartsWith("GROOVE_RESULT:", StringComparison.Ordinal))
        {
            Write($"job={job} progress={Trim(line)}");
            return;
        }
        try
        {
            using var json = JsonDocument.Parse(line[14..]);
            var root = json.RootElement;
            string index = root.TryGetProperty("index", out var number) ? number.ToString() : "?";
            var item = root.TryGetProperty("item", out var nested) ? nested : root;
            string status = item.TryGetProperty("status", out var state) ? state.ToString() : "imported";
            string reason = item.TryGetProperty("reason", out var why) ? why.ToString() : "";
            int candidates = item.TryGetProperty("totalCandidates", out var total) && total.TryGetInt32(out var count) ? count : item.TryGetProperty("candidates", out var c) && c.ValueKind == JsonValueKind.Array ? c.GetArrayLength() : 0;
            Write($"job={job} item={index} status={Trim(status)} candidates={candidates} reason={Trim(reason)}");
        }
        catch (JsonException) { Write($"job={job} event=invalid-progress-json bytes={line.Length}"); }
    }

    private static string Trim(string value) => value.Length <= 2000 ? value : value[..2000] + "…";
}
