using System.Text.Json;

internal static class MonochromeBatch
{
    public static async Task<int> SearchAsync(string provider, string input, string limitText)
    {
        try
        {
            var baseUri = HifiProvider.ProviderUri(provider);
            if (!int.TryParse(limitText, out var limit) || limit < 1) throw new ArgumentException("Limit must be positive.");
            var recordings = BatchSearch.Parse(await File.ReadAllTextAsync(input));
            var results = new List<object>();
            using var http = MonochromeProvider.Client();
            foreach (var recording in recordings.Take(limit))
            {
                if (string.IsNullOrWhiteSpace(recording.Artist) || string.IsNullOrWhiteSpace(recording.Title))
                { results.Add(new { recording, status = "skipped", reason = "Artist and title are required.", candidates = Array.Empty<MonochromeCandidate>() }); Console.Error.WriteLine("GROOVE_RESULT:" + JsonSerializer.Serialize(results[^1], new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })); continue; }
                try
                {
                    Console.Error.WriteLine($"Searching Monochrome: {recording.Artist} - {recording.Title}");
                    var reference = new RecordingReference(recording.Artist, recording.Title, recording.DurationSeconds ?? 0);
                    var found = await MonochromeProvider.SearchCoreAsync(http, baseUri, reference, null);
                    var isrcs = recording.Isrcs.Select(x => x.Replace("-", "")).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var candidates = found.candidates.Select(c => c with { isrcMatch = c.isrc is not null && isrcs.Contains(c.isrc.Replace("-", "")) }).OrderByDescending(c => c.isrcMatch).ThenByDescending(c => c.matchScore).ToArray();
                    results.Add(new { recording, status = "searched", reason = (string?)null, candidates });
                }
                catch (Exception e) when (e is InvalidDataException or ArgumentException or InvalidOperationException or HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException)
                { results.Add(new { recording, status = "failed", reason = e.Message, candidates = Array.Empty<MonochromeCandidate>() }); }
                Console.Error.WriteLine("GROOVE_RESULT:" + JsonSerializer.Serialize(results[^1], new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
                await Task.Delay(TimeSpan.FromSeconds(1));
            }
            Console.WriteLine(JsonSerializer.Serialize(new { source = "monochrome-batch", provider = baseUri.ToString(), inputCount = recordings.Count, results }, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
            return 0;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or JsonException or KeyNotFoundException)
        { Console.Error.WriteLine($"Monochrome batch search failed: {e.Message}"); return 1; }
    }
}
