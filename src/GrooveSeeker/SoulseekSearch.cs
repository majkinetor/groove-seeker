using Soulseek;
using System.Text.Json;

internal static class SoulseekSearch
{
    public static async Task<int> RunAsync(string query, RecordingReference? reference = null)
    {
        try
        {
            using var client = await ConnectAsync();
            var ranked = await SearchAsync(client, query, reference);
            Console.WriteLine(JsonSerializer.Serialize(new { query, reference, candidates = ranked }, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"Soulseek search failed: {e.Message}");
            return 1;
        }
    }

    internal static string NormalizeAsciiQuery(string query)
    {
        var b = new System.Text.StringBuilder(query.Length);
        foreach (var c in query.Normalize(System.Text.NormalizationForm.FormD))
        {
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark) continue;
            if (c is '\'' or '\u2018' or '\u2019' or '`') continue;
            b.Append(char.IsLetterOrDigit(c) ? c : ' ');
        }
        return System.Text.RegularExpressions.Regex.Replace(b.ToString(), @"\s+", " ").Trim();
    }

    public static async Task<SearchCandidate[]> SearchAsync(SoulseekClient client, string query, RecordingReference? reference)
    {
        var byKey = new System.Collections.Concurrent.ConcurrentDictionary<string, SearchCandidate>(StringComparer.OrdinalIgnoreCase);
        async Task RunQuery(string q)
        {
            await client.SearchAsync(new SearchQuery(q), response =>
            {
                foreach (var file in response.Files)
                {
                    if (!FileTraversal.IsAudioFile(file.Filename)) continue;
                    var evaluated = CandidateRanker.Evaluate(reference, response.Username, file, response.HasFreeUploadSlot, response.QueueLength);
                    byKey.TryAdd($"{response.Username}\0{file.Filename}", evaluated);
                }
            });
        }
        await RunQuery(query);
        string ascii = NormalizeAsciiQuery(query);
        if (!string.IsNullOrWhiteSpace(ascii) && !string.Equals(ascii, query.Trim(), StringComparison.OrdinalIgnoreCase))
            await RunQuery(ascii);
        var preferred = byKey.Values.ToArray();
        bool enough320 = preferred.Where(c => c.MatchScore >= .8 && c.BitrateKbps >= 320 && string.Equals(System.IO.Path.GetExtension(c.Path), ".mp3", StringComparison.OrdinalIgnoreCase)).Select(c=>c.User).Distinct().Take(3).Count() >= 3;
        if(enough320) preferred=preferred.Where(c=>!string.Equals(System.IO.Path.GetExtension(c.Path),".mp3",StringComparison.OrdinalIgnoreCase)||c.BitrateKbps is null or >=320).ToArray();
        return preferred.OrderByDescending(c => c.MatchScore).ThenByDescending(c => c.AdvertisedLossless).ThenByDescending(c => c.BitrateKbps).ThenByDescending(c => c.FreeSlot).ThenBy(c => c.QueueLength).ThenBy(c => c.Path, StringComparer.Ordinal).ToArray();
    }

    public static async Task<SoulseekClient> ConnectAsync()
    {
        var username = Environment.GetEnvironmentVariable("GROOVE_SOULSEEK_USER");
        var password = Environment.GetEnvironmentVariable("GROOVE_SOULSEEK_PASSWORD");
        if (string.IsNullOrWhiteSpace(username) && string.IsNullOrEmpty(password) && OperatingSystem.IsWindows())
        {
            try { var account = AccountStore.LoadOrCreate(); username = account.Username; password = account.Password; }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or System.Security.Cryptography.CryptographicException) { throw new InvalidOperationException($"Cannot access account: {e.Message}", e); }
        }
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
        {
            throw new InvalidOperationException("Set both GROOVE_SOULSEEK_USER and GROOVE_SOULSEEK_PASSWORD, or use the Windows default account.");
        }
        var client = new SoulseekClient(8953127);
        try
        {
            // Distinct from the identifiers documented by Soulseek.NET and Nicotine+.
            await client.ConnectAsync(username, password);
            return client;
        }
        catch (Exception e)
        {
            client.Dispose();
            throw new InvalidOperationException($"Could not connect to Soulseek: {e.Message}", e);
        }
    }
}
