# Groove Seeker

Groove Seeker downloads better copies of the recordings you own, or that you can provide metadata for. The input is a list of tracks (music folder, Spotify/YT playlist, MusicBrainz collection, pasted text list). It then searches for candidates via Soulseek, downloads them to a separate folder, and lets you compare them by measurement and by ear. With the help of synchronised listening of all candidates at once (hovering a candidate with the mouse activates its audio) you select a winner manually or automatically based on quality measurements. Finally, originals can be replaced by winners, or winners can be collected into a destination folder.

<img width="3597" height="1830" alt="image" src="https://github.com/user-attachments/assets/917694a4-28b4-458f-9cbd-efb854505306" />

<img width="3639" height="1830" alt="image" src="https://github.com/user-attachments/assets/c2ef4495-84da-488e-8d98-f3838774bf69" />

- [Sessions](#sessions): import a folder or playlist, then search and download.
- [Quality and listening](#quality-and-listening): measure copies side by side and switch between them while playing.
- [Replacement](#replacement): swap in a better copy, with a backup and Undo.
- [Samples](#samples): file vinyl, hum and other examples.
- [Command line](docs/cli.md): every step as a command.

## Install

Download the zip for your system from [Releases](https://github.com/majkinetor/groove-seeker/releases), unpack it, and install:

| Tool                                         | Needed for                           |
| -------------------------------------------- | ------------------------------------ |
| [`ffmpeg`](https://ffmpeg.org/download.html) | analysis, quality, listening         |
| [`fpcalc`](https://acoustid.org/chromaprint) | fingerprint comparison               |
| [`yt-dlp`](https://github.com/yt-dlp/yt-dlp) | YouTube playlists without an API key |

Each must be on `PATH`, or set in its environment variable (see [Settings](#settings)).

Run `GrooveSeeker serve` and open `http://127.0.0.1:54832/`. Ctrl+C stops it. Only one instance runs at a time.

To run from source instead, install the .NET 10 SDK and run `dotnet run --project src/GrooveSeeker -- serve`.

## Sessions

A session holds one input and its pipeline runs. Choose a music folder, a Spotify or YouTube playlist, a MusicBrainz collection or recording, or a **Text list** pasted one per line as `Artist - "Title"`, then pick the steps: import, search, download, fingerprint and spectrum. **Sessions** reopens earlier ones, to run what was missed again or continue an interrupted search.

Downloads go to `sessions/<session>/downloads` in the root folder; your music folder is only read. Each recording keeps a set number of distinct copies; files with exactly the same decoded audio as one already kept, or as the original, don't count.

> [!WARNING]
> Depending on the number of deduplicated candidates you set and the number of tracks, a session can use a lot of disk space. With 5 candidates and 500 tracks, it typically goes over 100 GB! Delete sessions when you no longer need them, or at least trim their folders with the built-in trim feature.

> [!NOTE]
> Soulseek searches by artist and title. Recordings with only an ISRC need a lookup or a manual correction first. A lossless extension is a claim by the peer, not verified.

## Quality and listening

Click the candidate comparison icon to open the Quality window, where you can do synchronised listening, see measurement details and pick a winner. Analysis runs on the server and continues if you close the browser.

| Measurement | Shows                                               |
| ----------- | --------------------------------------------------- |
| Loudness    | LUFS, true peak, loudness range                     |
| Waveform    | clipping, clicks, silence, channel gaps             |
| Spectrum    | spectrogram, lossy-style high-frequency cutoff, hum |
| Crackle     | vinyl surface noise: none, light, clear or heavy    |
| Fingerprint | whole-track similarity to the original              |
| Alignment   | offset and speed difference to the original         |

The player keeps all copies in time and at matched loudness. Keys 1–4, or hovering the mouse over a candidate's letter, waveform or spectrogram, switch copies in real time while playing, Space plays and pauses, and issue buttons loop the spot they found. Copies deleted after analysis are marked **removed**.

1. Select **winner** by double-clicking its letter in the circle.
2. Remove a copy from the circle with the right-click action; it goes on standby, so you can restore it later.
3. Right-click the graph or progress bar to mark the start and end of a loop.
4. Double-click the graph to maximize it.

See [behavior and limits](docs/architecture/quality-workflow.md).

### Samples

Middle-click a candidate letter to file it as a **vinyl**, **hum** or **other** sample in `samples/<label>` in the root folder. Choosing the label again removes it. The feature collects audio for later analysis that can influence the quality measurement algorithms. It is not automatic: the point is to build a collection of defects that AI can later analyze, so algorithm parameters can be tuned for a better overall experience and fewer useless or false-positive metrics.

## Replacement

**Use this copy — backup & replace** puts a copy in place of the original. Do this for the entire track list with a single Replace/Collect action. Tags and artwork can be carried over, a verified backup goes to the session's `backups` folder, and **Undo** restores the exact original.

## Settings

**Options** in the interface:

| Setting                                     | What it does                             |
| ------------------------------------------- | ---------------------------------------- |
| Music folder shortcut                       | Folder offered first when choosing input |
| Root folder                                 | Where sessions and samples are stored    |
| Preserve original tags & artwork by default | Carry tags over during replacement       |

Environment variables:

| Variable                    | What it does                                                      |
| --------------------------- | ----------------------------------------------------------------- |
| `GROOVE_ROOT`               | Root folder; default `Downloads/GrooveSeeker` in your home folder |
| `GROOVE_WEB_BIND`           | IPv4 address to listen on; default `127.0.0.1`                    |
| `GROOVE_FFMPEG`             | Path to `ffmpeg`                                                  |
| `GROOVE_FPCALC`             | Path to `fpcalc`                                                  |
| `GROOVE_YTDLP`              | Path to `yt-dlp`                                                  |
| `GROOVE_SOULSEEK_USER`      | Soulseek user name (optional)                                     |
| `GROOVE_SOULSEEK_PASSWORD`  | Soulseek password                                                 |
| `GROOVE_SEEKER_CONFIG_DIR`  | Where the generated Soulseek account is kept (Windows)            |
| `GROOVE_SPOTIFY_TOKEN`      | Spotify user token, for the official API and ISRCs                |
| `GROOVE_YOUTUBE_API_KEY`    | YouTube API key, instead of `yt-dlp`                              |
| `GROOVE_ACOUSTID_CLIENT_ID` | AcoustID client, for `lookup-acoustid`                            |

## Notes

### Accounts and privacy

On Windows, the first Soulseek search creates a per-user account with Windows-encrypted credentials under local application data. A successful first login registers the account. Set both `GROOVE_SOULSEEK_USER` and `GROOVE_SOULSEEK_PASSWORD` to use your own account; these override the default. On Linux and macOS, provide an account via those environment variables for now. `GROOVE_SEEKER_CONFIG_DIR` changes the Windows account location. Do not put passwords in command arguments.

Soulseek sees searches and connections. The prototype does not share files, but [Soulseek's rules](https://www.slsknet.org/news/node/681) restrict automated or incomplete clients. The client identifier is provisional. Do not use the application for extensive automated searches without resolving that limitation.

Groove Seeker is licensed under GPL-3.0-only. It uses Soulseek.NET 10.0.2, copyright JP Dillingham; its source license includes additional terms reproduced in [LICENSE](LICENSE) and [SOULSEEK-LICENSE.txt](SOULSEEK-LICENSE.txt). Spotify and YouTube integrations are subject to their API terms and availability.

### Limits

Tested on Windows; other platforms are built and checked in CI only. Spotify without a token reads at most 100 public entries and no ISRCs. Private YouTube playlists and private MusicBrainz collections are not supported. Live Spotify, YouTube API and AcoustID credentials are untested.

[Development documentation](docs/README.md)
