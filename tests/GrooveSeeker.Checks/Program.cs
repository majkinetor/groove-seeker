using System.Text.Json;

static void Check(bool value, string message) { if (!value) throw new Exception(message); }
var input = BatchSearch.Parse("""{"recordings":[{"artist":"X","title":"Y","durationSeconds":null,"year":null,"isrc":"AB1234500001","isrcs":["ab1234500001"],"needsReview":true},{"artists":["A","B"],"title":"C"}]}""");
Check(input.Count == 2 && input[0].Isrcs.Length == 1 && input[0].NeedsReview && input[0].DurationSeconds is null && input[1].Artist == "A", "Input parsing failed.");
Check(input[0].SourceMetadata?.GetProperty("isrc").GetString() == "AB1234500001", "Original metadata was not retained.");
try { await QualityChecks.Run(); } catch(Exception e) { Console.Error.WriteLine(e); Environment.ExitCode=1; return; }
var reference = new RecordingReference("José Artist", "Test Song", 180);
var matching = new Soulseek.File(1, "music\\Jose Artist - Test Song.flac", 123, "flac", Array.Empty<Soulseek.FileAttribute>());
var other = new Soulseek.File(1, "music\\Other - Different.mp3", 123, "mp3", Array.Empty<Soulseek.FileAttribute>());
var good = CandidateRanker.Evaluate(reference, "peer", matching, true, 0);
var bad = CandidateRanker.Evaluate(reference, "peer", other, true, 0);
Check(good.MatchScore > bad.MatchScore && good.AdvertisedLossless && !bad.AdvertisedLossless && good.MatchScore < 1, "Ranking or missing-duration handling failed.");
var remix = new Soulseek.File(1, "music\\Jose Artist - Test Song Remix.flac", 123, "flac", Array.Empty<Soulseek.FileAttribute>());
Check(CandidateRanker.Evaluate(reference, "peer", remix, true, 0).MatchScore < good.MatchScore, "Unexpected version marker was not penalized.");
var root = Path.Combine(Path.GetTempPath(), "groove-check-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    var source = Path.Combine(root, "source"); Directory.CreateDirectory(source);
    File.WriteAllText(Path.Combine(source, "one.txt"), "content");
    var identical = Path.Combine(root, "identical.txt"); File.WriteAllText(identical, "content");
    var different = Path.Combine(root, "different.txt"); File.WriteAllText(different, "contents");
    var identity = await FileIdentity.Sha256Async(Path.Combine(source, "one.txt"));
    Check(identity == await FileIdentity.Sha256Async(identical), "Identical file bytes produced different identities.");
    Check(identity != await FileIdentity.Sha256Async(different), "Different file bytes produced the same identity.");
    var zip = Path.Combine(root, "out.zip");
    Check(ArchiveOutput.Run(source, zip) == 0 && File.Exists(zip), "Archive creation failed.");
    var before = File.ReadAllBytes(zip);
    Check(ArchiveOutput.Run(source, zip) != 0 && before.SequenceEqual(File.ReadAllBytes(zip)), "Archive overwrote existing file.");
    Check(ArchiveOutput.Run(source, Path.Combine(source, "inside.zip")) != 0, "Archive allowed destination inside source.");
    var manifest = Path.Combine(root, "manifest.json"); File.WriteAllText(manifest, "{}");
    var bundle = Path.Combine(root, "bundle.zip");
    Check(ArchiveOutput.Run(source, bundle, manifest) == 0, "Archive with manifest failed.");
    using var archive = System.IO.Compression.ZipFile.OpenRead(bundle);
    Check(archive.GetEntry("groove-seeker-manifest.json") is not null && archive.GetEntry("one.txt") is not null, "Archive is missing expected entries.");
    var inputA = Path.Combine(root, "a.json"); var inputB = Path.Combine(root, "b.json");
    File.WriteAllText(inputA, """[{"artist":"A","title":"T","isrcs":["USABC1200001"],"custom":"kept"}]""");
    File.WriteAllText(inputB, """[{"artist":"A","title":"T","isrcs":["USABC1200001"],"album":"Album"}]""");
    using var capture = new StringWriter(); var previous = Console.Out;
    try { Console.SetOut(capture); Check(await MergeInputs.RunAsync([inputA, inputB], true) == 0, "Input merge failed."); }
    finally { Console.SetOut(previous); }
    using var merged = JsonDocument.Parse(capture.ToString());
    var records = merged.RootElement.GetProperty("recordings");
    Check(records.GetArrayLength() == 1 && records[0].GetProperty("album").GetString() == "Album" && records[0].GetProperty("sourceMetadata").GetArrayLength() == 2, "Deduplication lost metadata.");
}
finally { Directory.Delete(root, true); }
Console.WriteLine("All checks passed.");

Check(PlaylistImport.PlaylistId("spotify", "https://open.spotify.com/playlist/3cEYpjA9oz9GiPac4AsH4n?si=x") == "3cEYpjA9oz9GiPac4AsH4n", "Spotify URL parsing failed.");
var oldSpotify = Environment.GetEnvironmentVariable("GROOVE_SPOTIFY_TOKEN");
var oldYouTube = Environment.GetEnvironmentVariable("GROOVE_YOUTUBE_API_KEY");
try
{
    Environment.SetEnvironmentVariable("GROOVE_SPOTIFY_TOKEN", "test-token");
    Environment.SetEnvironmentVariable("GROOVE_YOUTUBE_API_KEY", "test-key");
    using var spotify = new HttpClient(new FakePlaylistHandler());
    var tracks = await PlaylistImport.Spotify(spotify, "3cEYpjA9oz9GiPac4AsH4n");
    Check(tracks.Count == 2 && tracks[0].Artist == "First Artist" && tracks[0].Isrcs.Single() == "USABC1200001" && tracks[1].NeedsReview, "Spotify page parsing failed.");
    using var youtube = new HttpClient(new FakePlaylistHandler());
    var videos = await PlaylistImport.YouTube(youtube, "PL1234567890");
    Check(videos.Count == 1 && videos[0].Artist == "Artist" && videos[0].Title == "Song" && videos[0].NeedsReview && videos[0].OriginalTitle == "Artist - Song", "YouTube page parsing failed.");
}
finally
{
    Environment.SetEnvironmentVariable("GROOVE_SPOTIFY_TOKEN", oldSpotify);
    Environment.SetEnvironmentVariable("GROOVE_YOUTUBE_API_KEY", oldYouTube);
}
Console.WriteLine("Playlist parser checks passed.");

using (var jamendo = JsonDocument.Parse("""{"results":[{"id":"1","artist_name":"A","name":"B","audiodownload_allowed":true,"audiodownload":"https://audio.jamendo.com/download/a"},{"id":"2","audiodownload_allowed":false,"audiodownload":"https://audio.jamendo.com/private"},{"id":"3","audiodownload_allowed":true,"audiodownload":"https://jamendo.com.example.org/trick"}]}"""))
{
    var parsed = JsonSerializer.SerializeToElement(JamendoSearch.Parse(jamendo.RootElement));
    Check(parsed[0].GetProperty("allowed").GetBoolean() && !parsed[1].GetProperty("allowed").GetBoolean() && !parsed[2].GetProperty("allowed").GetBoolean(), "Jamendo permission or domain validation failed.");
}
Console.WriteLine("Jamendo checks passed.");
using (var hifi = JsonDocument.Parse("""{"data":{"items":[{"id":42,"title":"Track","artist":{"name":"Artist"},"isrc":"USABC1200001","duration":120,"audioQuality":"LOSSLESS"}]}}"""))
{
    var candidates = JsonSerializer.SerializeToElement(HifiProvider.ParseSearch(hifi.RootElement, "USABC1200001"));
    Check(candidates[0].GetProperty("isrcMatch").GetBoolean(), "HiFi ISRC matching failed.");
    Check(!HifiProvider.MediaUriAllowed("https://tidal.com.example.org/file.flac") && HifiProvider.MediaUriAllowed("https://sp.audio.tidal.com/file.flac"), "HiFi media host validation failed.");
    var payload = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("""{"mimeType":"audio/flac","encryptionType":"NONE","urls":["https://sp.audio.tidal.com/file.flac"]}"""));
    using var response = JsonDocument.Parse(JsonSerializer.Serialize(new { data = new { assetPresentation = "FULL", manifestMimeType = "application/vnd.tidal.bts", manifest = payload, bitDepth = 16, sampleRate = 44100 } }));
    var resolved = JsonSerializer.SerializeToElement(HifiProvider.ParseManifest(response.RootElement));
    Check(resolved.GetProperty("format").GetString() == "flac" && resolved.GetProperty("urls").GetArrayLength() == 1, "HiFi stream resolution failed.");
}
Console.WriteLine("HiFi provider checks passed.");
using (var mono = JsonDocument.Parse("""{"tracks":[{"id":"123","title":"Track","artistNames":["Artist"],"isrc":"USABC1200001","duration":120000,"playable":true},{"id":"../bad","title":"Bad","playable":true}]}"""))
{
    var candidates = MonochromeProvider.ParseSearch(mono.RootElement, new Uri("https://provider.example/"), new RecordingReference("Artist", "Track", 120), "US-ABC-12-00001");
    Check(candidates.Count == 1 && candidates[0].isrcMatch && candidates[0].playable && candidates[0].durationSeconds == 120, "Monochrome parsing or ID validation failed.");
}
Console.WriteLine("Monochrome provider checks passed.");
var providerDirectory = Path.Combine(Path.GetTempPath(), "groove-provider-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(providerDirectory);
try
{
    using var provider = new FakeHifiServer();
    using var capture = new StringWriter(); var previous = Console.Out;
    try
    {
        Console.SetOut(capture);
        Check(await HifiProvider.SearchAsync(provider.BaseUrl, "USABC1200001") == 0, "HiFi HTTP search failed.");
        var searchPath = Path.Combine(providerDirectory, "search.json"); File.WriteAllText(searchPath, capture.ToString()); capture.GetStringBuilder().Clear();
        Check(await HifiProvider.ResolveAsync(searchPath, "1") == 0, "HiFi HTTP resolution failed.");
        using var resolved = JsonDocument.Parse(capture.ToString());
        Check(resolved.RootElement.GetProperty("resolution").GetProperty("format").GetString() == "flac", "Resolved format incorrect.");
    }
    finally { Console.SetOut(previous); }
    await provider.Completion;
    using var secondProvider = new FakeHifiServer();
    var batchInput = Path.Combine(providerDirectory, "input.json");
    File.WriteAllText(batchInput, """{"recordings":[{"artist":"Artist","title":"Track","isrcs":["USABC1200001"]}]}""");
    using var batchCapture = new StringWriter(); var previousOut = Console.Out;
    try
    {
        Console.SetOut(batchCapture);
        Check(await HifiBatch.RunAsync(secondProvider.BaseUrl, batchInput, "1") == 0, "HiFi batch search failed.");
        var batchPath = Path.Combine(providerDirectory, "batch.json"); File.WriteAllText(batchPath, batchCapture.ToString()); batchCapture.GetStringBuilder().Clear();
        Check(await HifiProvider.ResolveAsync(batchPath, "1", "1", "1") == 0, "HiFi batch resolution failed.");
    }
    finally { Console.SetOut(previousOut); }
    await secondProvider.Completion;
}
finally { Directory.Delete(providerDirectory, true); }
Console.WriteLine("HiFi HTTP checks passed.");

internal sealed class FakeHifiServer : IDisposable
{
    private readonly System.Net.Sockets.TcpListener listener = new(System.Net.IPAddress.Loopback, 0);
    public string BaseUrl { get; }
    public Task Completion { get; }
    public FakeHifiServer()
    {
        listener.Start(); int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        BaseUrl = $"http://127.0.0.1:{port}/";
        Completion = Serve();
    }
    private async Task Serve()
    {
        for (int i = 0; i < 2; i++)
        {
            using var client = await listener.AcceptTcpClientAsync();
            await using var stream = client.GetStream();
            using var reader = new StreamReader(stream, System.Text.Encoding.ASCII, leaveOpen: true);
            string request = await reader.ReadLineAsync() ?? "";
            string? header;
            while (!string.IsNullOrEmpty(header = await reader.ReadLineAsync())) { }
            var payload = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("""{"mimeType":"audio/flac","encryptionType":"NONE","urls":["https://sp.audio.tidal.com/file.flac"]}"""));
            string json = request.StartsWith("GET /search/", StringComparison.Ordinal)
                ? """{"data":{"totalNumberOfItems":1,"items":[{"id":42,"title":"Track","artist":{"name":"Artist"},"isrc":"USABC1200001","duration":120,"audioQuality":"LOSSLESS"}]}}"""
                : JsonSerializer.Serialize(new { data = new { assetPresentation = "FULL", manifestMimeType = "application/vnd.tidal.bts", manifest = payload, bitDepth = 16, sampleRate = 44100 } });
            var bytes = System.Text.Encoding.UTF8.GetBytes(json);
            var responseHeader = System.Text.Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(responseHeader); await stream.WriteAsync(bytes);
        }
    }
    public void Dispose() => listener.Stop();
}
internal sealed class FakePlaylistHandler : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string json = request.RequestUri!.Host == "api.spotify.com"
            ? request.RequestUri.Query.Contains("offset=0")
                ? """{"items":[{"item":{"type":"track","id":"abc","name":"Song","artists":[{"name":"First Artist"}],"album":{"name":"Album","release_date":"2001-01-01"},"duration_ms":123000,"external_ids":{"isrc":"USABC1200001"}}}],"next":"more"}"""
                : """{"items":[{"item":null}],"next":null}"""
            : """{"items":[{"snippet":{"title":"Artist - Song","resourceId":{"videoId":"video123"}}}]}""";
        return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(json) });
    }
}
