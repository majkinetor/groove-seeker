using System.Text.Json;
using System.Text.RegularExpressions;

/// Imports a pasted list of lines such as: Artist - "Title"
internal static class TextImport
{
    public static int Run(string path)
    {
        if (!File.Exists(path)) { Console.Error.WriteLine($"Text list not found: {path}"); return 1; }
        var recordings = Parse(File.ReadAllText(path));
        if (recordings.Count == 0) { Console.Error.WriteLine("No recordings found. Use one 'Artist - \"Title\"' per line."); return 1; }
        Console.WriteLine(JsonSerializer.Serialize(new { recordings, complete = true, warning = (string?)null }, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        return 0;
    }

    internal static List<InputRecording> Parse(string text)
    {
        var list = new List<InputRecording>();
        foreach (var raw in text.Split('\n'))
        {
            var line = Regex.Replace(raw.Trim(), @"^(\d+[.)]\s*|[-*•]\s+)", "").Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var m = Regex.Match(line, @"^(?<a>.+?)\s+[-–—]\s+(?<t>.+)$");
            string? artist = m.Success ? m.Groups["a"].Value.Trim() : null;
            string title = (m.Success ? m.Groups["t"].Value : line).Trim().Trim('"', '“', '”', '\'', '‘', '’').Trim();
            if (title.Length == 0) continue;
            list.Add(new(null, artist, title, null, null, null, [], null, null, raw.Trim(), artist is null));
        }
        return list;
    }
}
