using System.Text.Json;

internal static class MergeInputs
{
    public static async Task<int> RunAsync(string[] paths, bool deduplicate)
    {
        try
        {
            var all = new List<InputRecording>();
            foreach (var path in paths) all.AddRange(BatchSearch.Parse(await File.ReadAllTextAsync(path)));
            var merged = new List<InputRecording>();
            foreach (var input in all)
            {
                if (!deduplicate) { merged.Add(input); continue; }
                var current = input;
                // Repeat so overlapping identifier sets are merged transitively.
                for (int i = 0; i < merged.Count;)
                {
                    if (!SameIdentity(merged[i], current)) { i++; continue; }
                    current = Combine(merged[i], current);
                    merged.RemoveAt(i);
                    i = 0;
                }
                merged.Add(current);
            }
            Console.WriteLine(JsonSerializer.Serialize(new { recordings = merged, inputCount = all.Count, deduplicated = deduplicate }, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
            return 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException)
        { Console.Error.WriteLine($"Input merge failed: {e.Message}"); return 1; }
    }
    private static bool SameIdentity(InputRecording a, InputRecording b) =>
        (!string.IsNullOrWhiteSpace(a.MusicBrainzRecordingId) && string.Equals(a.MusicBrainzRecordingId, b.MusicBrainzRecordingId, StringComparison.OrdinalIgnoreCase)) ||
        a.Isrcs.Intersect(b.Isrcs, StringComparer.OrdinalIgnoreCase).Any();
    private static InputRecording Combine(InputRecording a, InputRecording b)
    {
        bool conflict = Different(a.Artist, b.Artist) || Different(a.Title, b.Title) || Different(a.MusicBrainzRecordingId, b.MusicBrainzRecordingId);
        // Keep every source record, including fields outside the normalized model.
        var metadata = JsonSerializer.SerializeToElement(new[] { a, b }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        return new(a.Path ?? b.Path, a.Artist ?? b.Artist, a.Title ?? b.Title, a.DurationSeconds ?? b.DurationSeconds, a.Album ?? b.Album, a.Year ?? b.Year, a.Isrcs.Concat(b.Isrcs).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), a.MusicBrainzRecordingId ?? b.MusicBrainzRecordingId, a.SourceUrl ?? b.SourceUrl, a.OriginalTitle ?? b.OriginalTitle, a.NeedsReview || b.NeedsReview || conflict, metadata);
    }
    private static bool Different(string? a, string? b) => !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) && !string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
