using System.Text.Json;

internal static class HifiBatch
{
    public static async Task<int> RunAsync(string provider, string inputPath, string limitText)
    {
        try
        {
            var baseUri = HifiProvider.ProviderUri(provider);
            if (!int.TryParse(limitText, out var limit) || limit < 1) throw new ArgumentException("Limit must be positive.");
            var recordings = BatchSearch.Parse(await File.ReadAllTextAsync(inputPath));
            var results = new List<object>();
            using var http = HifiProvider.Client();
            foreach (var recording in recordings.Take(limit))
            {
                var searches = new List<HifiProvider.Result>(); var errors = new List<object>();
                foreach (var code in recording.Isrcs)
                {
                    try
                    {
                        Console.Error.WriteLine($"Searching provider for ISRC {code}...");
                        searches.Add(await HifiProvider.SearchCoreAsync(http, baseUri, code));
                    }
                    catch (Exception e) when (e is InvalidDataException or ArgumentException or InvalidOperationException or HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException)
                    { errors.Add(new { isrc = code, error = e.Message }); }
                    await Task.Delay(TimeSpan.FromSeconds(1));
                }
                results.Add(new { recording, searches, errors, status = recording.Isrcs.Length == 0 ? "no-isrc" : errors.Count > 0 ? "partial" : "searched" });
            }
            Console.WriteLine(JsonSerializer.Serialize(new { provider = baseUri.ToString(), inputCount = recordings.Count, results }, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
            return 0;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or JsonException or KeyNotFoundException)
        { Console.Error.WriteLine($"HiFi batch search failed: {e.Message}"); return 1; }
    }
}
