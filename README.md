# Groove Seeker

[Development documentation](docs/README.md)

Groove Seeker is an early cross-platform .NET 10 application for finding candidate copies of recordings. It can read a music folder without changing it, import recording metadata, search Soulseek, download candidates to a separate folder, and report fingerprint and spectrum evidence. **The matching and quality checks are experimental. Review results before treating a file as a replacement.**

See the [audio quality comparison plan](docs/reports/Audio%20quality%20comparison%20plan.md) for proposed whole-track checks, synchronized listening and reversible replacement. The accepted acquisition design targets **N distinct audio candidates**, continuing past duplicates until that target or a separate effort budget is reached. Tags, artwork, peers and containers do not by themselves make audio distinct; equivalent copies of the original do not advance N. This is planned behavior, not the current batch downloader behavior described below.

For continuing development, read the [implementation handoff](docs/reports/HANDOFF.md) and explore the [interactive session mockup](docs/reports/session-walkthrough.html). Its editable source is included under docs/reports/mockups/.

## Requirements and startup

- .NET 10 SDK (or .NET and ASP.NET Core 10 runtimes for a published build).
- `ffmpeg` on `PATH` for spectrum analysis; set `GROOVE_FFMPEG` to an executable path if needed.
- [Chromaprint `fpcalc`](https://acoustid.org/chromaprint) on `PATH` for fingerprint comparison; alternatively set `GROOVE_FPCALC` to its executable path.
- `yt-dlp` on `PATH` for public YouTube playlist metadata without an API key; alternatively set `GROOVE_YTDLP` to its executable path.

Start the local browser interface:

```sh
dotnet run --project src/GrooveSeeker -- serve
```

Open the printed `http://127.0.0.1:54832/` URL on the same computer. The server binds to loopback, uses a fresh per-launch request token, and stops with Ctrl+C. The fixed port lets the same browser retain its local run history across restarts; only one instance can use it at a time. Paths entered in the UI should be absolute. It runs one operation at a time. Enter an optional output JSON path to save results; this creates a new file and refuses to overwrite an existing one. Keep output and checkpoints outside the source music folder.

The interface groups an input and its pipeline runs into a session stored on the machine running Groove Seeker under the user's local application data. Choose a folder, Spotify or YouTube playlist, or MusicBrainz input; import and search are enabled by default, while download and audio verification are optional. Sessions retain completed step results and can be reopened, run again, or used to download the most recent search again. Recent input paths and pipeline choices are remembered in the browser. Older browser-only runs remain under Advanced operations. The main workflow searches all imported recordings using up to two concurrent Soulseek searches; results still appear in input order when the step finishes. Downloaded tracks go to a session folder under the configured download root. The results page displays compact recordings, expandable candidates, fingerprint comparisons, spectral bands, and per-recording activity where available. A session JSON snapshot is saved automatically alongside its downloads. Searches write checkpoints so an interrupted search can be resumed from its session. A temporary copy is created when a result is passed to another operation and removed when the server stops normally. Progress messages appear while commands run, and scans and supported batch searches and downloads display completed items as they arrive. Other operations may report only their current activity until they finish.

## Typical workflow

The same operations are available from the UI or CLI. Run commands from the repository root; examples below use the built DLL after `dotnet build src/GrooveSeeker`.

1. Scan an audio folder, or import metadata. The scan reads tags, ISRCs, recording IDs, duration and bitrate from common formats including MP3, FLAC, Ogg and WAV, and does not modify source files:

   ```sh
   dotnet src/GrooveSeeker/bin/Debug/net10.0/GrooveSeeker.dll scan /music/folder > inventory.json
   dotnet src/GrooveSeeker/bin/Debug/net10.0/GrooveSeeker.dll import-mb https://musicbrainz.org/collection/COLLECTION-ID > inventory.json
   dotnet src/GrooveSeeker/bin/Debug/net10.0/GrooveSeeker.dll import-mb RECORDING-MBID > inventory.json
   dotnet src/GrooveSeeker/bin/Debug/net10.0/GrooveSeeker.dll import-isrc ISRC > inventory.json
   dotnet src/GrooveSeeker/bin/Debug/net10.0/GrooveSeeker.dll import-spotify-isrc ISRC > inventory.json
   dotnet src/GrooveSeeker/bin/Debug/net10.0/GrooveSeeker.dll lookup-links RECORDING-MBID
   ```

   MusicBrainz is contacted only for its explicit commands. Its external links are relationships, not necessarily full-download URLs. Multiple recordings for an ISRC are retained for review. Private MusicBrainz collections are not supported yet.

2. Search the inventory and save results. The number is the maximum count of entries to process; the optional checkpoint is updated as each entry finishes. To resume, rerun with the same input and checkpoint and a higher limit. Changing the input requires a new checkpoint.

   ```sh
   dotnet src/GrooveSeeker/bin/Debug/net10.0/GrooveSeeker.dll search-batch inventory.json 10 checkpoint.json > batch-results.json
   ```

   For a single item, save results with `search "artist title" > single-results.json` or `search-file /path/to/original.mp3 > single-results.json`. Soulseek searches by name; ISRC-only entries are reported as skipped unless you first look them up or provide artist and title. Ranking uses filename tokens and duration, penalizes some version markers, and treats a lossless extension as an unverified claim.

3. Review and download. For one single-search result, select its **1-based** number:

   ```sh
   dotnet src/GrooveSeeker/bin/Debug/net10.0/GrooveSeeker.dll download single-results.json 1 /separate/output/candidate.flac
   ```

   For batch results, `download-batch batch-results.json RECORDING-NUMBER CANDIDATE-NUMBER OUTPUT-FILE` selects one candidate. `fetch-batch batch-results.json EXISTING-OUTPUT-DIRECTORY [N] [no-fingerprint]` acquires up to N candidates (default 3, range 1–20), trying at most 5 × N source offers per recording. It prefers advertised lossless formats, then 320 kbps MP3, meeting the name/duration threshold. Each download is decoded completely to native-rate/channel float64 PCM for an exact audio hash. Copies with identical decoded samples, including copies of the original, do not advance the target. Tags and artwork do not affect this identity. Gain changes, leading silence and different encodings still count separately in this first version: near-equivalence grouping is unfinished.

   If enabled and an original is available, the existing experimental fingerprint check rejects very low similarity. All acquired candidates remain **unverified**; no automatic replacement is performed. Each accepted candidate appears separately in results and can be verified. Duplicate/rejected files are retained, and an acquisition JSON report is saved after each attempt in the output folder. This report preserves evidence but does not yet implement automatic download resume. Existing destinations are not overwritten. The web pipeline exposes and remembers the candidate target.

   `audio-identity AUDIO-FILE` prints the exact decoded-audio identity for diagnostics. It requires FFmpeg and does not alter the input.

4. Check audio and export:

   ```sh
   dotnet src/GrooveSeeker/bin/Debug/net10.0/GrooveSeeker.dll compare /music/original.mp3 /separate/output/candidate.flac
   dotnet src/GrooveSeeker/bin/Debug/net10.0/GrooveSeeker.dll spectrum /separate/output/candidate.flac
   dotnet src/GrooveSeeker/bin/Debug/net10.0/GrooveSeeker.dll lookup-acoustid /separate/output/candidate.flac RECORDING-MBID
   dotnet src/GrooveSeeker/bin/Debug/net10.0/GrooveSeeker.dll verify-batch download-report.json > verification.json
   dotnet src/GrooveSeeker/bin/Debug/net10.0/GrooveSeeker.dll archive /separate/output /separate/output.zip
   ```

   Fingerprint similarity is an uncalibrated bit-similarity measure, not a probability of identity; the spectrum warning is a heuristic, not proof of a transcode or of lossless origin. AcoustID lookup requires `GROOVE_ACOUSTID_CLIENT_ID` and sends the calculated fingerprint and duration to AcoustID; it has not yet been tested with a live key. The archive must be outside the source directory and cannot overwrite an existing file.

## Input JSON

Input is an array or an object containing `recordings`. Every field is optional; search needs artist and title for Soulseek. Original metadata is retained in the batch results.

```json
{"recordings": [{"artist": "Example Artist", "title": "Example Track", "durationSeconds": 245, "album": "Example Album", "year": 2001, "isrcs": ["USABC1200001"], "musicBrainzRecordingId": null}]}
```

Folder scan output can be used directly. Spotify and YouTube playlist import commands are `import-spotify PLAYLIST-URL` and `import-youtube PLAYLIST-URL`. Public Spotify playlists work without a token through the public embed, but it provides at most 100 entries and lacks ISRCs; completeness cannot be verified. For the official Spotify API instead, set `GROOVE_SPOTIFY_TOKEN` to an authorized user access token. Public YouTube playlists use the installed `yt-dlp` for metadata only if no API key is supplied; alternatively set `GROOVE_YOUTUBE_API_KEY` to use the API. Private YouTube playlists are not supported. The authenticated API adapters have not yet been tested with live credentials. YouTube title splitting is uncertain and entries are marked for review. Imported metadata contains links to its source. The application does not download audio from Spotify or YouTube.

Use `review INPUT-JSON RECORDING-NUMBER ARTIST TITLE > reviewed.json` to correct and approve a flagged recording, preserving the original input file and metadata. `import-spotify-isrc` resolves an ISRC without MusicBrainz when an authorized Spotify token is available; results without a confirmed ISRC remain flagged for review.

`enrich-deezer INPUT-JSON LIMIT > enriched.json` searches public Deezer metadata for recordings without ISRCs. It compares names and duration, retrieves a likely ISRC, preserves provenance, and flags close or uncertain matches for review. This is a heuristic cross-service match, not a guaranteed identity; Deezer receives the queried artist and title. It was tested on a small sample of the supplied public Spotify playlist.

For Jamendo, set `GROOVE_JAMENDO_CLIENT_ID` and use `search-jamendo ARTIST TITLE`, saving the result JSON. `download-jamendo RESULTS-JSON CANDIDATE-NUMBER OUTPUT-FILE` checks the current Jamendo download permission again before requesting the file. The API is asked for FLAC, but the returned file and recording match still need verification. Jamendo search and download have only been tested with simulated API responses, not live credentials.

An explicitly chosen [HiFi API](https://github.com/binimum/hifi-api) instance can be used with `search-hifi PROVIDER-BASE-URL ISRC > hifi-search.json`, then `resolve-hifi hifi-search.json CANDIDATE-NUMBER > hifi-link.json`, and finally `download-hifi hifi-link.json OUTPUT-FILE`. No provider is configured by default. The provider receives the ISRC and your IP address; use a provider you trust. This integration has fixture tests but has not been tested with a live instance. It currently handles only direct unencrypted full-track FLAC manifests from Tidal HTTPS hosts at the lossless quality tier; segmented, encrypted and high-resolution DASH manifests are not supported. Returned links may expire. Follow the provider's terms and use content you are allowed to download.

A configurable Monochrome-compatible provider can be searched with `search-monochrome PROVIDER-BASE-URL ARTIST TITLE [ISRC] > results.json`, and a selected result downloaded with `download-monochrome results.json CANDIDATE-NUMBER OUTPUT-FILE`. For an inventory, use `search-monochrome-batch PROVIDER-BASE-URL inventory.json LIMIT > results.json` followed by `fetch-monochrome-batch results.json EXISTING-OUTPUT-DIRECTORY > report.json`. Batch downloads require an exact ISRC match and skip inputs marked for review. The UI suggests a public provider, which receives search terms and your IP address. Public searches returned matches in a small live test, but a live transfer was interrupted by a provider HTTP 403; end-to-end availability is not established. Files are marked unverified and require the same identity and audio checks as other downloads.

## Accounts and privacy

On Windows, the first Soulseek search creates a per-user account with Windows-encrypted credentials under local application data. A successful first login registers the account. Set both `GROOVE_SOULSEEK_USER` and `GROOVE_SOULSEEK_PASSWORD` to use your own account; these override the default. On Linux and macOS, provide an account via those environment variables for now. `GROOVE_SEEKER_CONFIG_DIR` changes the Windows account location. Do not put passwords in command arguments.

Soulseek sees searches and connections. The prototype does not share files, but [Soulseek's rules](https://www.slsknet.org/news/node/681) restrict automated or incomplete clients. The client identifier is provisional. Do not use the application for extensive automated searches without resolving that limitation.

Groove Seeker is licensed under GPL-3.0-only. It uses Soulseek.NET 10.0.2, copyright JP Dillingham; its source license includes additional terms reproduced in [LICENSE](LICENSE) and [SOULSEEK-LICENSE.txt](SOULSEEK-LICENSE.txt). The NuGet package is unlisted, so its availability and the dependency's distribution requirements still need review before release. Spotify and YouTube integrations are subject to their API terms and availability.

## Checks

```sh
dotnet run --project tests/GrooveSeeker.Checks
```

CI is configured for Windows, macOS and Linux; only Windows has been tested locally so far. The authenticated playlist integrations need live credentials and further verification. Automatic fingerprint decisions, calibrated spectral classification, reliable end-to-end third-party downloads, and a complete Soulseek client remain unfinished.

### Quality comparison and listening

Open a saved session, expand a downloaded track and choose **Quality & listen**. **Comparisons** reopens reports. Interrupted batches can use **Recover downloaded files**. Analysis includes full-file loudness/peaks, waveform and spectrograms, experimental defect warnings, full-track fingerprints and timing alignment. The player switches aligned copies, matches loudness, loops issues and saves timing notes. Optional replacement keeps a verified backup and supports Undo; automatic replacement is opt-in and retains uncertain originals. See [behavior, validation and limits](docs/architecture/quality-workflow.md).
