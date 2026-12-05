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

    public static async Task<SearchCandidate[]> SearchAsync(SoulseekClient client, string query, RecordingReference? reference)
    {
        var candidates = new System.Collections.Concurrent.ConcurrentBag<SearchCandidate>();
        await client.SearchAsync(new SearchQuery(query), response =>
        {
            foreach (var file in response.Files)
                candidates.Add(CandidateRanker.Evaluate(reference, response.Username, file, response.HasFreeUploadSlot, response.QueueLength));
        });
        return candidates.OrderByDescending(c => c.MatchScore).ThenByDescending(c => c.AdvertisedLossless).ThenByDescending(c => c.FreeSlot).ThenBy(c => c.QueueLength).ThenBy(c => c.Path, StringComparer.Ordinal).ToArray();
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
