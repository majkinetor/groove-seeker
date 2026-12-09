# Quality comparison implementation

Implemented 6 December 2026. This document describes working behavior; the research plan contains additional future work.

## Use

Open a saved session. For a failed download run, choose **Recover downloaded files**: completed files are recovered from its acquisition reports without downloading again. Expand a recording and choose **Quality & listen**, select candidates, and start analysis. **Comparisons** reopens saved reports.

When Fingerprint or Spectrum is selected in the pipeline, downloads now queue the full quality comparison automatically. Analysis runs on the server with two workers, persists after each lane, survives browser closure, and resumes queued/running jobs after server restart. Cancel interrupts FFmpeg and retains completed measurements; Resume revalidates their source hashes. The original search/download orchestration remains browser-owned.

## Measurements

- Full-file native-channel float PCM decode with errors treated as failures, file SHA-256 and exact native decoded-audio identity.
- FFmpeg integrated LUFS, true peak and loudness range, native sample peak/RMS/crest, per-channel DC/RMS and stereo correlation.
- Waveform envelope at 50 Hz and timestamped near-full-scale runs, impulse residuals, dense impulse regions, silence, channel gaps and abrupt-boundary warnings.
- Per-channel full-track spectrogram (common 0–24 kHz, 0 to -100 dBFS display). Native-rate 8192-sample spectral windows sampled throughout the file estimate high-frequency cutoff prevalence and possible narrow 50/60 Hz energy.
- Vinyl crackle rate: mono 4th-order 6 kHz high-pass, 1 ms frame peaks, ticks above 8× the 41-frame median, counted per minute. Shown as none (<40/min), light (<80), clear (<150) or heavy, with per-second crackle events; the auto-score penalizes rates of 40/min and above. Calibrated on a small set of filed vinyl samples (clean copies 4–15/min, vinyl 56–285/min).
- Quietest-envelope percentile is reported as a quiet-region observation, not true noise floor or SNR.
- Whole-track Chromaprint bit similarity, segment scores and reference coverage, replacing the old 120-second cap.
- Three content anchors refine a coarse envelope offset using normalized waveform correlation at 2 kHz. Linear offset/rate fitting reports confidence, residual, drift and missing reference coverage. Shared-music loudness is measured over the common aligned interval when at least ten seconds are available.

Detector outputs are evidence for review. Impulses may be percussion; narrow tones may be music; starts/ends may be album segues. Spectral warnings cannot establish that FLAC came from MP3, or that an MP3 was re-encoded from a lower bitrate. Neither silence boundaries nor fingerprint disagreement establish a remix label.

## Listening

The player uses a shared Web Audio clock for scheduled candidate starts, offset/rate correction, click-smoothed switching and fixed gain matching with at least 1 dB calculated true-peak headroom. Matching uses shared music when measured, otherwise whole-file gated loudness. Original-level playback is available. The waveform seeks, issue buttons create context loops, and timing nudges and listening notes are saved. Keys 1–4 switch copies; Space toggles playback outside input fields.

Previews are 48 kHz/16-bit stereo WAV; source measurements use native format. This is a comparison preview, not bit-perfect high-resolution audition. Four copies load per listening group, with a 400 MB encoded-preview memory guard; larger comparison sets can switch groups. Actual fine alignment depends on the material. Low-confidence maps are not automatically applied to playback; manual timing is available.

## Sample filing and removed copies

Middle-click a copy (circle wedge or list row) to file it as a **vinyl**, **hum** or **other** sample. The file is copied to `<root>/samples/<label>/`, with `index.json` mapping source path to copy; choosing the label again removes the copy. Any existing audio file can be filed, including the library original, which is only read. These samples are the calibration set for the crackle detector and a future hum detector.

Copies whose files were deleted after analysis (for example by trimming non-winners) are marked **removed** in the list and dimmed with **DEL** in the circle. Their measurements remain, but they cannot be played from source again or filed as samples.

## Replacement

Review mode changes the library only through **Use this copy — backup & replace**. Optional automatic mode is off by default. It accepts only a recognized lossy local original and a distinct advertised lossless file satisfying conservative channel/rate, alignment, full-track fingerprint/coverage, duration, loudness, peak, artifact and spectral rules, including measured bandwidth extension over a persistent cutoff in the original. A container change alone does not qualify. Uncertain cases remain unchanged. The decision is rule-qualified, not proof of lossless provenance or universal superior sound.

Replacement rechecks file hashes, prepares a candidate copy beside the original, optionally copies TagLib-supported descriptive metadata/artwork, clears stale ReplayGain, verifies decoded audio, creates and verifies a byte-exact backup, writes a recovery journal and installs the new extension. Conflicting recording MBIDs prevent metadata-preserving replacement. Unrelated destination files are never overwritten. Undo verifies backup and installed hashes before restoring exact original bytes; changed files cause refusal. Unsupported tags remain recoverable in the original backup, but are not guaranteed to transfer across formats. Backups are in `.groove-backups` beside the original.

## Storage and APIs

Comparison manifests, lane reports, previews and spectral images live under the root folder in `sessions/<session>/quality/<comparison-id>`, next to that session's `downloads` and `winners`. Preview endpoints accept comparison/lane identifiers, require the existing app token, and serve only generated preview assets. Input paths must be registered in the saved session. Reports include algorithm and FFmpeg version information.

`QualityWeb` owns persistent comparison jobs and API routes; `QualityAnalysis`, `QualitySpectrum`, `AudioAlignmentAnalyzer`, `QualityPolicy`, and `AudioReplacement` contain analysis, policy and transaction logic. `Web/quality.js` provides the comparison dialog. Session and comparison logs include per-lane errors and progress.

## Validation and limits

The automated checks cover delayed/gain-scaled alignment and 100 ppm drift, unrelated audio rejection, known 6 dB loudness difference, clipping/channel-gap markers, automatic-policy acceptance and rejection, metadata transfer, changed-candidate refusal, and byte-identical Undo. A separate 130-second fixture verified full fingerprint coverage. Live HTTP tests and browser interactions verified saved report reopening, two-second alignment, shared-clock A/B switching, preview serving, replacement and Undo on generated fixtures only.

The initial implementation does not include piecewise structural time maps, a calibrated remix classifier, ABX statistics, automatic near-equivalence grouping for gain/dither variants, preview quota cleanup, or a corpus-calibrated defect/provenance classifier. Acquisition currently counts exact decoded-audio differences; listening/measurement can reveal subtler duplicates. Alignment searches ±30 seconds before fine refinement; complicated edits or larger offsets need manual review. Reports cap event display at 2,000. Analysis accepts up to eight channels/four hours per file; listening memory limits are tighter. Cross-platform code is implemented, but this release has been exercised on Windows only.
