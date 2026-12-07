internal static class FileTraversal
{
    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase) { ".mp3", ".flac", ".ogg", ".oga", ".opus", ".wav", ".aif", ".aiff", ".m4a", ".m4b", ".aac", ".wma", ".ape", ".wv", ".alac" };
    public static bool IsAudioFile(string? path) => !string.IsNullOrWhiteSpace(path) && AudioExtensions.Contains(Path.GetExtension(path));
    public static IEnumerable<string> AudioFiles(string root, Action<string, string> onError, HashSet<string>? allowedExtensions = null)
    {
        var activeExts = allowedExtensions is { Count: > 0 } ? allowedExtensions : AudioExtensions;
        if (File.Exists(root))
        {
            if (activeExts.Contains(Path.GetExtension(root))) yield return root;
            yield break;
        }
        var pending = new Stack<string>();
        pending.Push(root);
        var options = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint };
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            string[] files = [], directories = [];
            try { files = Directory.EnumerateFiles(directory, "*", options).Where(p => activeExts.Contains(Path.GetExtension(p)) && !Path.GetFileName(p).StartsWith(".groove-prepared-", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase).ToArray(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { onError(directory, e.Message); }
            try { directories = Directory.EnumerateDirectories(directory, "*", options).OrderDescending(StringComparer.OrdinalIgnoreCase).ToArray(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { onError(directory, e.Message); }
            foreach (var child in directories) if (!string.Equals(Path.GetFileName(child), ".groove-backups", StringComparison.OrdinalIgnoreCase)) pending.Push(child);
            foreach (var file in files) yield return file;
        }
    }
}
