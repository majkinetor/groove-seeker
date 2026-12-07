using System.Text;
using System.Text.Json;

try { Console.OutputEncoding = new UTF8Encoding(false); } catch (IOException) { }
try { return await ExecuteAsync(args); }
catch (Exception e)
{
    Console.Error.WriteLine($"Groove Seeker failed: {e}");
    return 1;
}

static async Task<int> ExecuteAsync(string[] args)
{
if (args.Length is 4 or 5 && args[0] == "search-monochrome") return await MonochromeProvider.SearchAsync(args[1], args[2], args[3], args.Length == 5 ? args[4] : null);
if (args.Length == 4 && args[0] == "download-monochrome") return await MonochromeDownload.RunAsync(args[1], args[2], args[3]);
if (args.Length == 4 && args[0] == "search-monochrome-batch") return await MonochromeBatch.SearchAsync(args[1], args[2], args[3]);
if (args.Length == 3 && args[0] == "fetch-monochrome-batch") return await MonochromeBatchDownload.RunAsync(args[1], args[2]);
if (args.Length == 3 && args[0] == "enrich-deezer") return await DeezerEnrichment.RunAsync(args[1], args[2]);
if (args.Length == 3 && args[0] == "search-hifi") return await HifiProvider.SearchAsync(args[1], args[2]);
if (args.Length == 4 && args[0] == "search-hifi-batch") return await HifiBatch.RunAsync(args[1], args[2], args[3]);
if (args.Length == 3 && args[0] == "resolve-hifi") return await HifiProvider.ResolveAsync(args[1], args[2]);
if (args.Length == 5 && args[0] == "resolve-hifi-batch") return await HifiProvider.ResolveAsync(args[1], args[4], args[2], args[3]);
if (args.Length == 3 && args[0] == "download-hifi") return await HifiDownload.RunAsync(args[1], args[2]);
if (args.Length == 3 && args[0] == "fetch-hifi-batch") return await HifiBatchDownload.RunAsync(args[1], args[2]);

if (args.Length == 0 || (args.Length == 1 && args[0] == "serve"))
    return await LocalWeb.RunAsync();

if (args.Length == 1 && args[0] is "--help" or "-h" or "help")
{
    Console.WriteLine("""
        Groove Seeker — use 'serve' for the local browser interface.
        Input: scan, import-mb, import-isrc, import-spotify-isrc, import-spotify,
               import-youtube, enrich-deezer, merge, merge-dedupe, review, lookup-links
        Search: search, search-file, search-batch, search-jamendo, search-hifi, search-hifi-batch, search-monochrome, search-monochrome-batch
        Download: download, download-batch, fetch-batch, download-jamendo, resolve-hifi, resolve-hifi-batch, download-hifi, fetch-hifi-batch, download-monochrome, fetch-monochrome-batch
        Verify: compare, spectrum, verify-batch, lookup-acoustid
        Export: archive
        See README.md for arguments, prerequisites and experimental limitations.
        """);
    return 0;
}

if (args.Length >= 3 && (args[0] == "merge" || args[0] == "merge-dedupe"))
    return await MergeInputs.RunAsync(args[1..], args[0] == "merge-dedupe");

if ((args.Length == 3 || args.Length == 5) && args[0] == "review")
    return await ApproveInput.RunAsync(args[1], args[2], args.Length == 5 ? args[3] : null, args.Length == 5 ? args[4] : null);

if (args.Length is 2 or 3 && args[0] == "lookup-acoustid")
    return await AcoustIdLookup.RunAsync(args[1], args.Length == 3 ? args[2] : null);

if (args.Length >= 2 && args[0] == "import-spotify-isrc")
    return await SpotifyIsrc.RunAsync(args[1..]);

if (args.Length == 4 && args[0] == "download-jamendo")
    return await JamendoDownload.RunAsync(args[1], args[2], args[3]);

if (args.Length == 3 && args[0] == "search-jamendo")
    return await JamendoSearch.RunAsync(args[1], args[2]);

if (args.Length == 2 && args[0] == "lookup-links")
    return await MusicBrainzImport.LookupLinksAsync(args[1]);

if (args.Length is 2 or 3 && args[0] == "verify-batch")
    return await BatchVerification.RunAsync(args[1], args.Length == 3 ? args[2] : "both");

if (args.Length is >= 3 and <= 5 && args[0] == "fetch-batch")
{
    var options = args.Skip(3).ToArray();
    var count = options.FirstOrDefault(x => x != "no-fingerprint");
    return await BatchDownload.RunAsync(args[1], args[2], !options.Contains("no-fingerprint"), count is null ? 3 : int.Parse(count));
}
if (args.Length == 2 && args[0] == "audio-identity")
{
    Console.WriteLine(JsonSerializer.Serialize(new { path = args[1], audioIdentity = await AudioIdentity.CalculateAsync(args[1]) }));
    return 0;
}

if (args.Length == 3 && args[0] == "archive")
    return ArchiveOutput.Run(args[1], args[2]);

if (args.Length == 4 && args[0] == "archive")
    return ArchiveOutput.Run(args[1], args[2], args[3]);

if (args.Length >= 2 && args[0] == "import-isrc")
    return await MusicBrainzImport.ImportIsrcAsync(args[1..]);

if (args.Length == 2 && (args[0] == "import-spotify" || args[0] == "import-youtube"))
    return await PlaylistImport.RunAsync(args[0][7..], args[1]);

if (args.Length >= 2 && args[0] == "import-mb")
    return await MusicBrainzImport.RunAsync(args[1..]);

if (args.Length == 5 && args[0] == "download-batch")
    return await SoulseekDownload.RunAsync(args[1], args[3], args[4], args[2]);

if (args.Length == 3 && args[0] == "search-batch")
    return await BatchSearch.RunAsync(args[1], args[2]);

if (args.Length == 4 && args[0] == "search-batch")
    return await BatchSearch.RunAsync(args[1], args[2], args[3]);
if (args.Length is >= 5 and <= 7 && args[0] == "search-fetch-batch")
{
    bool noFingerprint = args.Skip(5).Any(a => a == "no-fingerprint");
    int target = args.Skip(5).FirstOrDefault(a => a != "no-fingerprint" && !a.StartsWith("skip=")) is { } tText && int.TryParse(tText, out int tVal) ? tVal : 3;
    return await BatchSearch.RunAndFetchAsync(args[1], args[2], args[3], args[4], compareFingerprints: !noFingerprint, target: target, skipTracks: args.Skip(5).FirstOrDefault(a => a.StartsWith("skip=")) is { } sk ? sk[5..].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToHashSet() : null);
}

if (args.Length == 2 && args[0] == "spectrum")
    return await SpectrumAnalysis.RunAsync(args[1]);

if (args.Length == 3 && args[0] == "compare")
    return await FingerprintComparison.RunAsync(args[1], args[2]);

if (args.Length == 4 && args[0] == "download")
    return await SoulseekDownload.RunAsync(args[1], args[2], args[3]);

if (args.Length == 2 && args[0] == "search")
    return await SoulseekSearch.RunAsync(args[1]);

if (args.Length == 2 && args[0] == "search-file")
{
    try
    {
        using var file = TagLib.File.Create(args[1]);
        if (string.IsNullOrWhiteSpace(file.Tag.FirstPerformer) || string.IsNullOrWhiteSpace(file.Tag.Title))
        {
            Console.Error.WriteLine("The file needs artist and title tags for a Soulseek search.");
            return 2;
        }
        return await SoulseekSearch.RunAsync($"{file.Tag.FirstPerformer} {file.Tag.Title}", new RecordingReference(file.Tag.FirstPerformer, file.Tag.Title, file.Properties.Duration.TotalSeconds));
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or TagLib.CorruptFileException or TagLib.UnsupportedFormatException)
    {
        Console.Error.WriteLine($"Cannot read audio file: {e.Message}");
        return 1;
    }
}

if (args.Length is < 2 or > 3 || args[0] != "scan")
{
    Console.Error.WriteLine("Invalid command or arguments. Run GrooveSeeker --help for available commands.");
    return 2;
}
string root = Path.GetFullPath(args[1]);
if (!Directory.Exists(root) && !File.Exists(root)) { Console.Error.WriteLine($"Folder or file not found: {root}"); return 1; }
HashSet<string>? allowedExtensions = null;
if (args.Length == 3 && !string.IsNullOrWhiteSpace(args[2]))
{
    var parsed = args[2].Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries)
        .Select(e => e.Trim().TrimStart('*'))
        .Where(e => e.Length > 0)
        .Select(e => e.StartsWith('.') ? e : "." + e)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);
    if (parsed.Count > 0) allowedExtensions = parsed;
}
var recordings = new List<object>();
var errors = new List<object>();
try
{
    foreach (string path in FileTraversal.AudioFiles(root, (path, message) => errors.Add(new { path, error = message }), allowedExtensions))
    {
        try
        {
            using var file = TagLib.File.Create(path);
            recordings.Add(new { path, title = file.Tag.Title, artists = file.Tag.Performers, album = file.Tag.Album, albumArtists = file.Tag.AlbumArtists, year = file.Tag.Year == 0 ? (uint?)null : file.Tag.Year, track = file.Tag.Track == 0 ? (uint?)null : file.Tag.Track, durationSeconds = file.Properties.Duration.TotalSeconds, bitrateKbps = file.Properties.AudioBitrate, sizeBytes = new FileInfo(path).Length, format = Path.GetExtension(path).TrimStart('.').ToUpperInvariant(), musicBrainzRecordingId = file.Tag.MusicBrainzTrackId, musicBrainzArtistId = file.Tag.MusicBrainzArtistId, isrc = file.Tag.ISRC });
            Console.Error.WriteLine("GROOVE_RESULT:" + JsonSerializer.Serialize(recordings[^1]));
            if (recordings.Count % 25 == 0) Console.Error.WriteLine($"Scanned {recordings.Count} audio files...");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or TagLib.CorruptFileException or TagLib.UnsupportedFormatException)
        { errors.Add(new { path, error = e.Message }); }
    }
}
catch (Exception e) when (e is IOException or UnauthorizedAccessException) { errors.Add(new { path = root, error = e.Message }); }
Console.WriteLine(JsonSerializer.Serialize(new { root, recordings, errors }, new JsonSerializerOptions { WriteIndented = true }));
return errors.Count == 0 ? 0 : 1;
}
