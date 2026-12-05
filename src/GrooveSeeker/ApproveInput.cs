using System.Text.Json;
using System.Text.Json.Nodes;

internal static class ApproveInput
{
    public static async Task<int> RunAsync(string inputPath, string indexText, string? artist = null, string? title = null)
    {
        try
        {
            var root = JsonNode.Parse(await File.ReadAllTextAsync(inputPath)) ?? throw new JsonException("Input is empty.");
            var recordings = root is JsonArray array ? array : root["recordings"] as JsonArray ?? throw new JsonException("Expected a recordings array.");
            if (!int.TryParse(indexText, out var index) || index < 1 || index > recordings.Count) throw new ArgumentException("Recording number is out of range.");
            var item = recordings[index - 1] as JsonObject ?? throw new JsonException("Recording must be an object.");
            if (artist is not null) item["artist"] = artist.Trim();
            if (title is not null) item["title"] = title.Trim();
            if (item["artist"]?.GetValue<string>() is not { Length: > 0 } || item["title"]?.GetValue<string>() is not { Length: > 0 }) throw new InvalidDataException("Add or correct the artist and title before approving this entry.");
            item["needsReview"] = false;
            Console.WriteLine(root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException)
        { Console.Error.WriteLine($"Review failed: {e.Message}"); return 1; }
    }
}
