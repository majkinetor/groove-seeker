# Command line

Every step of the browser workflow is also a command. `GrooveSeeker` below is the release executable; from source, use `dotnet run --project src/GrooveSeeker --`.

1. Scan an audio folder, or import metadata. The scan reads tags, ISRCs, recording IDs, duration and bitrate from common formats including MP3, FLAC, Ogg and WAV, and does not modify source files:

   ```sh
   GrooveSeeker scan /music/folder > inventory.json
   GrooveSeeker import-mb https://musicbrainz.org/collection/COLLECTION-ID > inventory.json
   GrooveSeeker import-mb RECORDING-MBID > inventory.json
   GrooveSeeker import-isrc ISRC > inventory.json
   GrooveSeeker import-spotify-isrc ISRC > inventory.json
   GrooveSeeker lookup-links RECORDING-MBID
   ```

   MusicBrainz is contacted only for its explicit commands. Its external links are relationships, not necessarily full-download URLs. Multiple recordings for an ISRC are retained for review. Private MusicBrainz collections are not supported yet.

2. Search the inventory and save results. The number is the maximum count of entries to process; the optional checkpoint is updated as each entry finishes. To resume, rerun with the same input and checkpoint and a higher limit. Changing the input requires a new checkpoint.

   ```sh
   GrooveSeeker search-batch inventory.json 10 checkpoint.json > batch-results.json
   ```

   For a single item, save results with `search "artist title" > single-results.json` or `search-file /path/to/original.mp3 > single-results.json`. Soulseek searches by name; ISRC-only entries are reported as skipped unless you first look them up or provide artist and title. Ranking uses filename tokens and duration, penalizes some version markers, and treats a lossless extension as an unverified claim.

3. Review and download. For one single-search result, select its **1-based** number:

   ```sh
   GrooveSeeker download single-results.json 1 /separate/output/candidate.flac
   ```

   For batch results, `download-batch batch-results.json RECORDING-NUMBER CANDIDATE-NUMBER OUTPUT-FILE` selects one candidate. `fetch-batch batch-results.json EXISTING-OUTPUT-DIRECTORY [N] [no-fingerprint]` acquires up to N candidates (default 3, range 1–20), trying at most 5 × N source offers per recording. It prefers advertised lossless formats, then 320 kbps MP3, meeting the name/duration threshold. Each download is decoded completely to native-rate/channel float64 PCM for an exact audio hash. Copies with identical decoded samples, including copies of the original, do not advance the target. Tags and artwork do not affect this identity. Gain changes, leading silence and different encodings still count separately in this first version: near-equivalence grouping is unfinished.

   If enabled and an original is available, the existing experimental fingerprint check rejects very low similarity. All acquired candidates remain **unverified**; no automatic replacement is performed. Each accepted candidate appears separately in results and can be verified. Duplicate/rejected files are retained, and an acquisition JSON report is saved after each attempt in the output folder. This report preserves evidence but does not yet implement automatic download resume. Existing destinations are not overwritten. The web pipeline exposes and remembers the candidate target.

   `audio-identity AUDIO-FILE` prints the exact decoded-audio identity for diagnostics. It requires FFmpeg and does not alter the input.

4. Check audio and export:

   ```sh
   GrooveSeeker compare /music/original.mp3 /separate/output/candidate.flac
   GrooveSeeker spectrum /separate/output/candidate.flac
   GrooveSeeker lookup-acoustid /separate/output/candidate.flac RECORDING-MBID
   GrooveSeeker verify-batch download-report.json > verification.json
   GrooveSeeker archive /separate/output /separate/output.zip
   ```

   Fingerprint similarity is an uncalibrated bit-similarity measure, not a probability of identity; the spectrum warning is a heuristic, not proof of a transcode or of lossless origin. AcoustID lookup requires `GROOVE_ACOUSTID_CLIENT_ID` and sends the calculated fingerprint and duration to AcoustID; it has not yet been tested with a live key. The archive must be outside the source directory and cannot overwrite an existing file.

## Input JSON

Input is an array or an object containing `recordings`. Every field is optional; search needs artist and title for Soulseek. Original metadata is retained in the batch results.

```json
{"recordings": [{"artist": "Example Artist", "title": "Example Track", "durationSeconds": 245, "album": "Example Album", "year": 2001, "isrcs": ["USABC1200001"], "musicBrainzRecordingId": null}]}
```

Folder scan output can be used directly. Spotify and YouTube playlist import commands are `import-spotify PLAYLIST-URL` and `import-youtube PLAYLIST-URL`. `import-text FILE` reads one `Artist - "Title"` per line (quotes optional; lines without ` - ` become title-only entries marked for review). Public Spotify playlists work without a token through the public embed, but it provides at most 100 entries and lacks ISRCs; completeness cannot be verified. For the official Spotify API instead, set `GROOVE_SPOTIFY_TOKEN` to an authorized user access token. Public YouTube playlists use the installed `yt-dlp` for metadata only if no API key is supplied; alternatively set `GROOVE_YOUTUBE_API_KEY` to use the API. Private YouTube playlists are not supported. The authenticated API adapters have not yet been tested with live credentials. YouTube title splitting is uncertain and entries are marked for review. Imported metadata contains links to its source. The application does not download audio from Spotify or YouTube.

Use `review INPUT-JSON RECORDING-NUMBER ARTIST TITLE > reviewed.json` to correct and approve a flagged recording, preserving the original input file and metadata. `import-spotify-isrc` resolves an ISRC without MusicBrainz when an authorized Spotify token is available; results without a confirmed ISRC remain flagged for review.
