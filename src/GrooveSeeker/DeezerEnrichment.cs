using System.Text.Json;
using System.Text.RegularExpressions;

internal static class DeezerEnrichment
{
    public static async Task<int> RunAsync(string inputPath, string limitText)
    {
        try
        {
            if (!int.TryParse(limitText, out var limit) || limit < 1) throw new ArgumentException("Limit must be positive.");
            var input = BatchSearch.Parse(await File.ReadAllTextAsync(inputPath));
            var output = new List<InputRecording>(); var details = new List<object>();
            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 8_000_000 };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("GrooveSeeker/0.1 (+https://github.com/majkinetor/Groove-Seeker)");
            int index = 0;
            foreach (var record in input)
            {
                index++;
                if (index > limit || record.Isrcs.Length > 0 || string.IsNullOrWhiteSpace(record.Artist) || string.IsNullOrWhiteSpace(record.Title)) { output.Add(record); continue; }
                try
                {
                    Console.Error.WriteLine($"Checking Deezer {index}: {record.Artist} - {record.Title}");
                    var baseTitle = Regex.Replace(record.Title, @"\s*[\(\[].*$", "").Trim();
                    var primaryArtist = record.Artist.Split(',', 2, StringSplitOptions.TrimEntries)[0];
                    var query = primaryArtist + " " + (baseTitle.Length > 0 ? baseTitle : record.Title);
                    using var search = await Get(http, "https://api.deezer.com/search/track?q=" + Uri.EscapeDataString(query) + "&limit=25");
                    if (!search.RootElement.TryGetProperty("data", out var tracks) || tracks.ValueKind != JsonValueKind.Array) throw new InvalidDataException("Deezer did not return search results.");
                    var reference = new RecordingReference(record.Artist, record.Title, record.DurationSeconds ?? 0);
                    var primaryReference = new RecordingReference(primaryArtist, record.Title, record.DurationSeconds ?? 0);
                    var candidates = new List<(long id, string artist, string title, int duration, double score, bool primaryOnly)>();
                    foreach (var track in tracks.EnumerateArray())
                    {
                        if (!track.TryGetProperty("id", out var id) || !id.TryGetInt64(out var trackId) || trackId <= 0) continue;
                        string? title = Text(track, "title");
                        string? artist = track.TryGetProperty("artist", out var a) && a.ValueKind == JsonValueKind.Object ? Text(a, "name") : null;
                        int duration = track.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number && d.TryGetInt32(out var seconds) ? seconds : 0;
                        if (string.IsNullOrWhiteSpace(artist) || string.IsNullOrWhiteSpace(title)) continue;
                        var attributes = duration > 0 ? new[] { new Soulseek.FileAttribute(Soulseek.FileAttributeType.Length, duration) } : [];
                        var candidateName = (artist + " - " + title).Replace('/', ' ').Replace('\\', ' ');
                        var file = new Soulseek.File(1, candidateName + ".flac", 0, "flac", attributes);
                        var fullScore = CandidateRanker.Evaluate(reference, "Deezer", file, true, 0).MatchScore ?? 0;
                        var primaryScore = CandidateRanker.Evaluate(primaryReference, "Deezer", file, true, 0).MatchScore ?? 0;
                        candidates.Add((trackId, artist, title, duration, Math.Max(fullScore, primaryScore), primaryScore > fullScore));
                    }
                    var ordered = candidates.OrderByDescending(c => c.score).ToArray();
                    if (ordered.Length == 0 || ordered[0].score < 0.8)
                    { output.Add(record); details.Add(new { index, status = "unmatched", reason = "No sufficiently similar Deezer metadata." }); continue; }
                    var best = ordered[0];
                    await Task.Delay(1000);
                    using var metadata = await Get(http, $"https://api.deezer.com/track/{best.id}");
                    var isrc = Text(metadata.RootElement, "isrc");
                    if (string.IsNullOrWhiteSpace(isrc)) { output.Add(record); details.Add(new { index, status = "no-isrc", deezerId = best.id }); continue; }
                    var close = ordered.Skip(1).Where(candidate => candidate.score >= best.score - 0.05 && candidate.id != best.id).ToArray();
                    bool ambiguous = best.score < 0.9 || best.primaryOnly || record.DurationSeconds is null || close.Length > 3;
                    foreach (var alternative in close.Take(3))
                    {
                        try
                        {
                            await Task.Delay(1000);
                            using var alternativeMetadata = await Get(http, $"https://api.deezer.com/track/{alternative.id}");
                            if (!string.Equals(Text(alternativeMetadata.RootElement, "isrc"), isrc, StringComparison.OrdinalIgnoreCase)) ambiguous = true;
                        }
                        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
                        { ambiguous = true; }
                    }
                    var provenance = JsonSerializer.SerializeToElement(new { original = record.SourceMetadata, deezer = new { id = best.id, best.artist, best.title, best.duration, best.score, isrc, ambiguous } });
                    output.Add(record with { Isrcs = [isrc], NeedsReview = record.NeedsReview || ambiguous, SourceMetadata = provenance });
                    details.Add(new { index, status = ambiguous ? "needs-review" : "enriched", isrc, deezerId = best.id, score = best.score });
                }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or InvalidDataException or InvalidOperationException or KeyNotFoundException)
                { output.Add(record); details.Add(new { index, status = "failed", reason = e.Message }); }
                finally { await Task.Delay(1000); }
            }
            Console.WriteLine(JsonSerializer.Serialize(new { recordings = output, enrichment = details }, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
            return 0;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException or KeyNotFoundException)
        { Console.Error.WriteLine($"Deezer enrichment failed: {e.Message}"); return 1; }
    }
    private static async Task<JsonDocument> Get(HttpClient http, string url)
    {
        using var response = await http.GetAsync(url);
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }
    private static string? Text(JsonElement element, string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
