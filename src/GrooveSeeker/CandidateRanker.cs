using System.Globalization;
using System.Text;

internal record RecordingReference(string Artist, string Title, double DurationSeconds);
internal record SearchCandidate(string User, string Path, long Size, int? DurationSeconds, int? BitrateKbps, int? SampleRate, int? BitDepth, bool FreeSlot, int QueueLength, bool AdvertisedLossless, double? MatchScore, string[] Evidence);

internal static class CandidateRanker
{
    public static SearchCandidate Evaluate(RecordingReference? reference, string user, Soulseek.File file, bool freeSlot, int queueLength)
    {
        var name = file.Filename.Split('\\', '/').Last();
        var extension = System.IO.Path.GetExtension(name);
        var lossless = new[] { ".flac", ".wav", ".aiff", ".ape", ".wv", ".alac" }.Contains(extension, StringComparer.OrdinalIgnoreCase);
        double? score = null;
        var evidence = new List<string>();
        if (reference is not null)
        {
            var candidateTokens = Tokens(System.IO.Path.GetFileNameWithoutExtension(name));
            var artist = Coverage(Tokens(reference.Artist), candidateTokens);
            var title = Coverage(Tokens(reference.Title), candidateTokens);
            var duration = file.Length.HasValue && reference.DurationSeconds > 0 ? Math.Abs(file.Length.Value - reference.DurationSeconds) : (double?)null;
            // Metadata similarity is only a search heuristic, never proof of identity.
            score = Math.Round(0.4 * artist + 0.4 * title + (duration is null ? 0 : duration <= 3 ? 0.2 : duration <= 10 ? 0.1 : 0), 3);
            var expectedTokens = Tokens(reference.Artist + " " + reference.Title);
            var versionMarkers = new[] { "live", "remix", "instrumental", "karaoke", "cover", "demo", "acoustic", "edit" };
            var unexpected = versionMarkers.Where(token => candidateTokens.Contains(token) && !expectedTokens.Contains(token)).ToArray();
            if (unexpected.Length > 0)
            {
                score = Math.Max(0, score.Value - 0.35);
                evidence.Add("Unexpected version markers: " + string.Join(", ", unexpected));
            }
            evidence.Add($"Artist filename tokens: {artist:P0}");
            evidence.Add($"Title filename tokens: {title:P0}");
            evidence.Add(duration is null ? "Duration unavailable" : $"Duration difference: {duration:0.0}s");
        }
        evidence.Add(lossless ? "Lossless container advertised; source quality unverified" : "Lossless container not advertised");
        return new(user, file.Filename, file.Size, file.Length, file.BitRate, file.SampleRate, file.BitDepth, freeSlot, queueLength, lossless, score, evidence.ToArray());
    }
    private static HashSet<string> Tokens(string value)
    {
        var b = new StringBuilder();
        foreach (var c in value.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            b.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');
        }
        return b.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(token => token == "remastered" ? "remaster" : token).ToHashSet(StringComparer.Ordinal);
    }
    private static double Coverage(HashSet<string> expected, HashSet<string> actual) => expected.Count == 0 ? 0 : (double)expected.Count(actual.Contains) / expected.Count;
}
