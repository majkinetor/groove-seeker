# Groove Seeker implementation handoff

Updated 5 December 2026. This file records accepted product decisions and implementation gaps so another agent can continue from the repository without chat history.

## Start here

- Read the root README for implemented commands, prerequisites and limitations.
- Read [Audio quality comparison plan](Audio%20quality%20comparison%20plan.md) for algorithms, feasibility, acceptance criteria and the distinct-audio acquisition design.
- Open [interactive session walkthrough](session-walkthrough.html) directly in a browser, or serve this directory locally. It is a standalone design prototype with illustrative measurements; it does not download, play audio or modify library files.
- Edit [mockup source](mockups/session-walkthrough.fragment.html) rather than the generated wrapper. The standalone page embeds this fragment in an iframe. Keep both synchronized when changing the design. The fragment uses optional host state/design helpers; core interactions work without them.
- Research notes and primary-source links are in ../research_notes/Audio quality comparison plan/.

The mock predates the accepted distinct-candidate update: its “Candidates / track” label and transfer counts need updating to “Distinct audio candidates,” grouped source alternatives and separate downloaded/duplicate counters. The written plan takes precedence over the mock when they differ.

## Accepted end-to-end behavior

A session contains one input and all its imports, searches, assets, quality reports, decisions, replacements and history. Inputs include local audio folders/files, recording metadata/JSON, MusicBrainz collections/IDs, Spotify and YouTube playlists. MusicBrainz must be optional. Support common audio formats, including Ogg, rather than only MP3.

Search → acquire N distinct audio candidates per track → full-track quality checks → choose → apply. Stages overlap across tracks. Automatic mode finishes unattended: apply demonstrated improvements that satisfy saved identity/completeness/quality rules; leave uncertain or unimproved tracks unchanged. Review first performs acquisition/analysis automatically but waits before applying. Playlist/ID-only input saves winners to a collection unless local originals are explicitly linked.

N defaults to three distinct eligible audio alternatives, excluding the original and downloads equivalent to it. Tags, artwork, containers and peers do not create new audio alternatives. Use exact decoded-audio hashes and calibrated aligned near-equivalence checks, preserving meaningful encoding, mastering and localized defect differences. Continue acquisition through duplicates, failed or wrong-version candidates within a separate bounded effort budget. Proposed initial cap: 5 × N completed downloads per track, plus finite failed-transfer retries. All input tracks remain searchable. Persist groups, provenance, attempts, budgets and stopping reasons. See the quality plan for precise rules and tests.

Replacement is a planned first-class, reversible stage. Recheck original identity, verify backup, prepare and validate candidate metadata, install and reopen/verify the winner, then retire the original path using a recoverable journal. Keep basename and correct format extension. Never overwrite an unrelated destination. Undo restores the original and retains the candidate. Backups require explicit cleanup. Preserve descriptive tags/artwork when requested; recalculate technical properties and ReplayGain; retain unsupported fields in a sidecar and flag conflicting recording identifiers.

## Interface decisions

- Minimal flat UI, compact track rows and nested compact candidate/source lists.
- One persistent list; expanded rows and playback state survive incoming updates.
- Remember choices, paths and recent inputs. New sessions start clean; old sessions remain accessible.
- Mostly one-line options, collapsed advanced settings, filter icons that expand into edit controls, tiny scrollbars.
- Continuous progress and per-item activity/logs. Completed work, failures and partial results remain visible.
- Session JSON automatically saved with session files; no permanent Open/Save JSON toolbar.
- Show MBID/artist IDs as markers; full identifiers appear on hover/details.
- Shared-clock, aligned, gain-matched candidate listening with separate seek and candidate sliders; timestamped issue loops and linked spectrum/waveform views.
- Four separate conclusions: recording/version, completeness, technical condition and listener preference. No invented universal quality percentage.

## Current implementation and gaps

Implementation update: exact decoded-audio acquisition is now available in fetch-batch with a configurable target (default 3), bounded source attempts, original/duplicate hash exclusion, per-candidate results, and an acquisition report saved after each attempt. Web pipeline controls remember and pass the target. AudioIdentity decodes full native-rate/channel float64 PCM; FileIdentity hashes original bytes. WAV/FLAC metadata-independent equality was tested using generated fixtures. Near-equivalence (gain/silence/encoding differences), durable automatic resume and the larger analysis/replacement workflow remain unfinished. Historical descriptions below of the old first-success downloader are superseded by this update.

The .NET 10 app has CLI operations and an embedded browser UI, persistent sessions, search checkpoints, parallel Soulseek searches, download and experimental fingerprint/spectrum checks. Main pipeline search uses Soulseek. The HiFi/Monochrome, Jamendo and Deezer adapters were removed in December 2026; Soulseek is the only source. See the [Flacora providers note](../research_notes/Flacora%20providers/) for other options.

The current downloader selects the first accepted transfer rather than acquiring N distinct groups. Current fingerprint analysis covers only the first 120 seconds; spectrum covers the first 60 seconds after mono/44.1k conversion. Loudness, robust defects, whole-track structural mapping, synchronized playback and reversible replacement remain planned. Browser code currently sequences pipeline stages; durable server-owned jobs must precede reliable browser-independent execution.

Useful source entry points: Program.cs, LocalWeb.cs, BatchSearch.cs, BatchDownload.cs, BatchVerification.cs, FingerprintComparison.cs, SpectrumAnalysis.cs, QualityWeb.cs, QualityAnalysis.cs and Web/{app.js,pipeline.js,quality.js,app.css,index.html} under src/GrooveSeeker/.

## Local environment and operational notes

- Repository: C:\ai\Groove-Seeker. Git remote: https://github.com/majkinetor/groove-seeker.git.
- User music is read-only during development. Explicitly protected example: M:\audio\various artists\Global Groovers. Replacement implementation does not authorize a live bulk replacement of that collection.
- Requested music shortcut: M:\albums. Previously this path was absent while M:\audio\albums existed; preserve the user's configured value unless they change it.
- Download root: S:\downloads\groove-seeker.
- Local settings, encrypted account, sessions and daily verbose logs live under %LOCALAPPDATA%\GrooveSeeker. These runtime files are not required in Git and may contain private information. Diagnose reported failures through backend logs as well as screenshots.
- Previously running app: http://10.0.0.201:54832/, explicit LAN IPv4 with no user password. Verify current processes/state; historical PIDs are not reliable. Mapped drives may require running in the normal user session.
- Never restart an app server while it has an active child operation. Build into a new directory, inspect current process command lines/children, and restart only when idle. A previous restart interrupted a long search.
- Auto-review previously rejected unauthenticated 0.0.0.0 binding; specific LAN IPv4 binding was the accepted alternative. It also rejected anonymous Spotify session-token extraction and a broad local-JSON-reading web command. Do not reintroduce these through workarounds.
- Public Spotify embed supports metadata without developer credentials but has limited coverage and no ISRCs. Authorized official API tokens are an optional path. Never extract/reuse anonymous session credentials.
- User accepts GPL-3.0 and configurable third-party providers. Preserve Soulseek.NET license/additional terms and avoid committing credentials.

## Verification and Git

Run dotnet run --no-restore --project tests/GrooveSeeker.Checks and node --check on Web/app.js and Web/pipeline.js as appropriate. Latest checks passed; NuGet vulnerability lookup could not reach its service. CI is configured on Windows, macOS and Linux; do not infer all platforms passed from local Windows checks.

For every Git subprocess, including helpers/children, set GIT_EDITOR=true, GIT_SEQUENCE_EDITOR=true and GIT_MERGE_AUTOEDIT=no. Supply commit messages explicitly. Do not change the user's normal Git editor preferences.

Excluded local directories contain generated builds, downloaded tools/audio, scraped pages, test runs, private inventories and credentials. No additional implementation scripts were found there during this handoff audit. Reproduce tests from committed code; do not publish private runtime files merely to reproduce an old session. The editable mock source was copied out of the chat-specific visualization directory so future agents do not depend on that directory or a temporary preview server.

## 6 December 2026: working quality comparison

See [implementation and limitations](../architecture/quality-workflow.md). New server-owned comparison jobs, full-file measurements, alignment, synchronized listening, rule-based opt-in replacement, backup/Undo, and acquisition-report recovery are implemented. Tests use generated fixtures; no library originals were replaced. The Soulseek timeout escaping the per-candidate handler is fixed and failures now log peer/attempt context. Sessions are behind a header popup. Inspect Git status before continuing. Live reports for the recovered Global Sampler Vol. 002 session contain six candidates across three tracks; these were analyzed with replacement disabled. The service build is `.experimental/quality-v3` on `10.0.0.201:54832`.

## 9 December 2026: samples and crackle

Session data (downloads, winners, quality reports) lives under the root folder in `sessions/<session>/`. Copies can be filed as vinyl/hum/other samples under `<root>/samples`, quality analysis reports a vinyl crackle rate (analysis version 11), and deleted copies are marked removed. The Sessions panel no longer has a New button. See [quality workflow](../architecture/quality-workflow.md). Hum detection is pending more filed hum samples.
