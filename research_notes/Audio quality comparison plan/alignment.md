# Recording alignment and version detection

## What does the present implementation establish?

### Takeaway
The current fingerprint comparison is a useful preliminary near-duplicate check, but cannot establish full-track identity, playback alignment, edit completeness, or source quality. Upgrade it before letting a high percentage imply a verified replacement.

### Cited Findings
- Local audit: `src/GrooveSeeker/FingerprintComparison.cs` invokes fpcalc with `-raw -json -length 120`: only the opening 120 seconds contribute. It searches a constant offset of -120 through +120 fingerprint frames, accepts overlap >=80% of the shorter fingerprint, and averages Hamming similarity across all overlapping 32-bit words. It has no segment timeline, whole-file coverage, drift, channel, or edit analysis. Duration is returned separately and does not expand fingerprint coverage. Source: local file `C:/ai/Groove-Seeker/src/GrooveSeeker/FingerprintComparison.cs`.
- Chromaprint explicitly targets near-identical audio and trades precision/robustness for compact searchable fingerprints. It is not a general-purpose audio fingerprint solution. [Chromaprint repository](https://github.com/acoustid/chromaprint)
- fpcalc is a supported JSON-producing interface usable from any language; native library accepts decoded PCM, with Windows, macOS and Linux distributions listed. [AcoustID](https://acoustid.org/chromaprint)

### Inferences
- A near-100% score over the opening two minutes can coexist with a missing bridge, different ending, corruption, or another mix later. Current UI must state analyzed range, matching overlap and unexplored duration.
- Keep `fingerprint similarity`, `matching content coverage`, `alignment confidence`, `version relation`, and `technical quality` as distinct fields. Never label fingerprint percentage as probability of identity or quality.
- Existing .NET plus FFmpeg/fpcalc foundation is adequate; no online metadata account is needed for local comparisons.

### Gaps
- No calibrated similarity threshold or false-positive/negative corpus exists in this code; the current download rejection threshold must not be reused as scientific proof.

## How should tracks be aligned?

### Takeaway
Use coarse content matching followed by fine waveform alignment and several checkpoints across the track. Silence lengths help explain an offset but do not determine it reliably. Rigid alignment is high feasibility; variable speed and edits need an explicit content map.

### Cited Findings
- Cross-correlation measures similarity over relative displacements; FFT implementations provide an efficient option. [SciPy correlate reference](https://docs.scipy.org/doc/scipy/reference/generated/scipy.signal.correlate.html)
- DTW aligns feature sequences under ordering/continuity constraints, with ordinary full-matrix cost O(NM). [AudioLabs DTW reference and implementation](https://www.audiolabs-erlangen.de/resources/MIR/FMP/C3/C3S2_DTWbasic.html)
- Subsequence DTW can find a matching part of a longer sequence without forcing matching file starts and ends. [AudioLabs subsequence DTW](https://www.audiolabs-erlangen.de/resources/MIR/FMP/C7/C7S2_SubsequenceDTW.html)
- Chroma features with DTW can align performances with different, variable tempos. [librosa music synchronization example](https://librosa.org/doc/1.0.0/auto_tutorials/03-advanced/plot_music_sync.html)
- FFmpeg silencedetect reports time intervals below a chosen level and duration; thresholds are configurable, including per-channel evaluation. [FFmpeg filters](https://ffmpeg.org/ffmpeg-filters.html#silencedetect)

### Inferences
Proposed implementation, not claimed existing capability:
1. Decode once to analysis PCM; retain original sample rate/channels for integrity and fine timing. Make a 11.025 or 16 kHz mono proxy for coarse features, also preserve channel signals so polarity cancellation does not defeat analysis.
2. Measure leading/trailing digital silence and low-level regions at multiple thresholds. Display these measurements; do not physically trim files or assume quiet introductions are silence to discard.
3. Compute whole-track chunked fingerprints, with timestamped windows (initial proposal 10-second windows / 5-second hop). Match distinctive windows across files, rather than only the opening. Aggregate offset votes and retain competing hypotheses for repetitive dance music. Whole-file low-resolution features are cheap relative to audio download and prevent late edits being missed.
4. Select at least three sufficiently energetic, non-repetitive anchors near beginning/middle/end. Refine offset via normalized cross-correlation of band-limited PCM around each coarse match; test both polarities, per channel and possible channel swap. Do not use one silent or repeated beat as the sole anchor.
5. Fit `candidateTime = offset + rate * referenceTime` robustly across anchors. Report offset, drift in milliseconds over full duration (and optional ppm), anchor count, residual timing error, confidence and valid overlap. Reject ambiguous matches instead of forcing sync.
6. Constant offset: play all tracks on one clock with respective offsets. Stable sample-rate/master-speed drift: default native-speed audition with explicit warning and resync at loop boundaries. Optional drift-compensated listening must be visibly labelled because resampling changes the sound being judged. Exact difference/null analysis requires tighter alignment than casual audition.
7. If anchor offsets change abruptly or disappear, run band-constrained subsequence DTW on chroma plus onset features to map matching blocks and unmatched intervals. Do not use unconstrained DTW as proof of same recording: it can align different performances of a shared tune.
8. Store a piecewise map with confidence per segment; refuse automatic switching in gaps. Manual offset adjustment controls (+/-1 ms, +/-10 ms, coarse seconds), reset and stored overrides should remain available.

Proposed acceptance gates:
- Known copies with added 0.1/1/5/30 seconds of silence, gain changes, polarity inversion, MP3/AAC/Opus encoder delays, and 44.1/48kHz conversion: establish correct offset and overlapping content, with target <=1 ms error on clean same-master fixtures. This is a target to measure, not a promised accuracy for remasters.
- Eight-minute clean same-master test: <=2 ms residual at beginning/middle/end after rigid sync; injected drift must be reported rather than hidden.
- Repetitive/ambient/silent/very short fixtures: confidence must decline; no forced “aligned” verdict.
- Missing 15-second section midway: content map marks gap; does not stretch remaining audio to conceal deletion.
- Interactive switch starts same musical instant; show unavailable sections rather than playing wrong material.

### Gaps
- Actual runtime and reliable thresholds require a local benchmark on Global Groovers and controlled fixtures. Do not promise a fixed seconds-per-track figure.
- DTW is feasible in .NET, but a Python/librosa spike is useful only as a validation oracle; shipping Python is not required. A native .NET feature/DTW implementation needs independent test vectors and licensing review for any copied code.

## How can version, truncation, and spectral differences be explained?

### Takeaway
Produce an evidence-backed relationship classification, not an automatic “remix detector” based on endings. Separate same recording/different mastering, structural edit, partial extract, and different or uncertain performance; use manual review where acoustic evidence cannot identify provenance.

### Cited Findings
- MusicBrainz distinguishes performances, mixes, and edits; removing or repeating sections creates edits, while a fade added without removing a section is not itself an edit under its convention. [MusicBrainz recording style](https://musicbrainz.org/doc/Style/Recording)
- DTW/subsequence matching establishes temporal feature correspondence, not provenance or mix identity. [AudioLabs subsequence matching](https://www.audiolabs-erlangen.de/resources/MIR/FMP/C7/C7S2_SubsequenceDTW.html)

### Inferences
Proposed classifications and evidence:
- **Same audio data**: decoded PCM equality/hash at identical decoded format. Preserve channel count, sample rate and sample count in this claim; do not resample first then call source bit-identical.
- **Same recording, likely different encoding/mastering**: broad temporal match, consistent structure and timing, with changed gain/EQ/dynamics/noise. A spectral difference alone does not distinguish remaster from transcoding.
- **Likely edit/extended version**: high-similarity blocks but inserted/removed/repeated sections. Display precise intervals, e.g. “B lacks A 03:14–03:30”; confidence conditioned on alignment.
- **Likely truncated/extracted**: candidate ends while matched reference continues, substantial active content absent, especially abrupt non-fading boundary. One file alone gives only an abrupt-boundary warning; intentional hard endings, DJ segues and album gapless transitions remain valid explanations.
- **Different mix/version or performance**: weak near-duplicate match despite metadata agreement, or meaningful structure/instrumentation discrepancy. Prefer this broad label to confidently naming “remix”; use authoritative version metadata as corroboration.
- **Uncertain**: insufficient matching audio, unalignable quiet material, or conflicting evidence. No automatic replacement.

Boundary checks: inspect first/last 5–10 seconds, short-time level trajectory, last-sample discontinuity versus neighborhood, fade envelope, silence, and comparison with matching neighboring intervals of reference. Distinguish missing music from extra silence. Show onset/outro loops and let user hear the claim. Album context optionally explains tracks taken from continuous mixes.

Pairwise spectrum: compare exactly the same aligned, active windows; show shared frequency scale and fixed shared color range, individual and difference spectrograms, plus median spectral difference by band over time. Separate level-normalized comparison from original level. Averaging whole files with different intros is misleading.

Residual/null: only enable after trusted same-content alignment, gain and polarity accounting. Report residual RMS and listen to difference at conservative gain; expose original and corrected transforms. Residual energy can be codec loss, EQ, compression, timing error or noise; lower residual is similarity to reference, not inherently higher quality. A damaged reference must not penalize a cleaner candidate simply for differing.

Suggested phase order: whole-track segmented fingerprints and boundary coverage first (high feasibility); rigid fine alignment with editable offsets second (high); drift detection and per-segment comparison third (medium); structure mapping/version hints fourth (medium/research); universal reliable remix identification is not a defensible deliverable.

Validation corpus should include controlled mutations of source files (added silence, gain/EQ, codecs, lowpass, inserted/deleted/repeated sections, cuts/fades, drift, polarity/channel swaps) plus independently labelled real same-master/remaster/radio-edit/remix/live examples. Split evaluation by original recording, not random derived files, to prevent train/test leakage. Report false automatic acceptances separately from manual-review warnings. Evaluate clean hard endings and intentional vinyl crackle as negative examples.

### Gaps
- No universal numeric remix threshold or source-quality score is supported by the reviewed sources. Thresholds must be empirical, transparent and versioned.
- Content alignment alone cannot infer the artist's intended ending or prove that an edition is unauthorized, wrong or inferior.
