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
