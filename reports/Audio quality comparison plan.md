# Build trustworthy audio quality comparisons

Groove Seeker can support a much stronger quality workflow: full-track measurements, synchronized candidate listening, timestamped defect warnings, and an explicit comparison of recording identity and completeness. **The useful first deliverable is a reliable evidence report plus synchronized A/B/C listening.** Automatic judgments about crackle, lossy history and remixes should follow calibration, with an “inconclusive” outcome available throughout. A FLAC label, high bitrate, loud master or high fingerprint score must not automatically win. The proposed workflow keeps four independent conclusions: **recording/version match, completeness, technical condition, and listener preference**. Everything below is a proposed implementation plan, researched on 5 December 2026; this work does not implement features or change source audio.

## Replace preview checks with full-track evidence

The present checks are too limited for the proposed decisions. [SpectrumAnalysis.cs](/C:/ai/Groove-Seeker/src/GrooveSeeker/SpectrumAnalysis.cs) examines the first 60 seconds after mono downmix and conversion to 44.1 kHz, then compares seven unequal-width frequency bands. That cannot describe later damage, individual channels or native high-rate content. [FingerprintComparison.cs](/C:/ai/Groove-Seeker/src/GrooveSeeker/FingerprintComparison.cs) examines the first 120 seconds, tries fixed offsets within ±120 fingerprint frames, and averages bit similarity. A near-perfect opening can coexist with a missing final chorus. The new report must state analyzed coverage and distinguish **not analyzed**, **failed**, **inconclusive**, and **no issue detected**.

The analysis pipeline should run in the following order. Import and search remain separate from this pipeline; analysis starts when a local reference or downloaded candidate exists.

| Step | Concrete operation | Saved result and decision |
|---|---|---|
| 1. Register | Probe actual codec, sample rate, channels, sample format, duration, size and tags; hash the file | Immutable file identity; metadata discrepancies; duplicate grouping |
| 2. Decode and inspect | Decode the entire file; capture errors and actual sample count; preserve native channels/rate for measurements | Integrity result, analyzed coverage, waveform envelope, boundary/silence map |
| 3. Measure | Loudness, peaks, dynamics indicators, channel properties, gaps and clipping candidates | Full-file values plus timestamped events and timelines |
| 4. Establish relationship | Whole-track fingerprints and matching coverage; check beginning, middle and end | Same/different/uncertain recording; matched and unmatched sections |
| 5. Align | Coarse content anchors followed by fine waveform correlation | Offset, drift, confidence and reference-to-candidate time map |
| 6. Compare | Measurements over corresponding music; shared-scale spectrograms; localized artifact comparison | Differences with evidence, rather than a single quality score |
| 7. Audition and decide | Gain-matched A/B/C playback, issue loops, optional original-level playback | Preferred candidate, reasons, annotations and unresolved warnings |

Decode once and feed compatible streaming analyzers where practical. Keep native-rate measurement separate from downsampled features used for identity. A successful FLAC integrity test checks the encoded stream and its stored decoded-audio checksum when present; it does **not** establish that the input originally came from a lossless source. ([FLAC tools](https://www.xiph.org/flac/documentation_tools_flac.html))

### Loudness and dynamics should explain the difference

Measure integrated loudness in LUFS, true peak in dBTP, sample peak in dBFS, loudness range, short-term loudness over time, and a crest-factor distribution. Programme loudness and true-peak measurement have a standard basis in ITU BS.1770; they are much more defensible than an invented quality percentage. ([ITU BS.1770-5](https://www.itu.int/rec/R-REC-BS.1770-5-202311-I/en))

Show both whole-file results and **candidate-minus-reference differences on aligned shared music**. A longer quiet introduction must not distort the comparison of otherwise identical masters. For example, report “B is 3.2 LU louder on the matched passage; its peaks have 2.1 dB less headroom” and display the timeline. These are illustrative outputs, not measurements of the current library. Larger loudness range is not always preferable; a quieter master is not automatically cleaner.

For listening, apply one fixed gain per candidate, derived from the shared passage. Reduce the common target enough to leave headroom for every selected candidate; an initial 1 dB headroom policy is reasonable. Do not compress, dynamically normalize or limit the comparison. Keep an obvious **Matched level / Original level** toggle and show the applied gains in details. FFmpeg already supplies practical loudness, sample-statistics, silence and spectrum building blocks, subject to checking the installed build. ([FFmpeg filters](https://ffmpeg.org/ffmpeg-filters.html#ebur128))

### Damage detection needs timestamps and context

Each detector should produce an event containing its source-time interval, channel, measurements, severity, confidence, algorithm version and analyzed coverage. Clicking an event opens a loop with approximately two seconds of context on each side. “Intentional” and “False positive” annotations must survive reruns.

| Check | Proposed method | Interpretation and limitation |
|---|---|---|
| Clipping | Near-full-scale plateaus/repeated extrema, local waveform shape, sample and true peaks | Show counts and locations. A peak near zero alone is not proof of audible clipping; gain-reduced clipped audio and deliberate distortion complicate detection. |
| Clicks/pops | Per-channel prediction-residual detector, robust local threshold, event grouping | Report short impulses relative to nearby energy. Percussion is a major false positive; comparison with other aligned candidates helps. |
| Crackle | Density and clustering of small impulse events in short regions | Show events per minute and worst passages. Shared vinyl texture or intentional production effects should not automatically reject a track. |
| Dropouts/gaps | Near-zero runs, local level contrast, discontinuity edges, channel-specific failures; repeated-block checks | Start experiments with 5–500 ms gaps, also detect longer missing sections. Musical rests remain legitimate. |
| Hum | Stable narrow 50/60 Hz components with harmonic pattern and quiet-passage persistence | Bass notes are not hum merely because they occupy those frequencies. |
| Hiss/noise | Estimate levels in identified quiet regions, compare at matched gain | Identify the measured passages. Without a clean reference, do not label the estimate “true SNR.” Continuous music can make it inconclusive. |
| Channel anomalies | Silent/duplicated channel, imbalance, correlation, relative swap/polarity, DC offset | Present facts and differences. Mono, wide stereo and polarity differences can be intentional. |
| Abrupt boundaries | First/last 5–10 seconds: level envelope, discontinuity, fade and aligned-reference coverage | Stronger evidence is missing matched music, not simply sound near the boundary. Album segues need context. |

Click, gap and hum detectors are feasible, but universal automatic rejection is not. Essentia documents relevant prediction-based click detection and timestamped gap/hum methods; these are useful evaluation references. Its licensing and deployment requirements need review before adopting it as a dependency, so the initial stack should remain existing FFmpeg plus tested C# analysis components. ([ClickDetector](https://essentia.upf.edu/reference/std_ClickDetector.html), [GapsDetector](https://essentia.upf.edu/reference/std_GapsDetector.html), [HumDetector](https://essentia.upf.edu/reference/std_HumDetector.html), [licensing](https://essentia.upf.edu/licensing_information.html))

Additional inexpensive checks include exact decoded-PCM duplicate grouping, header-versus-decoded duration, unexpected channel layout, and lower-bit padding. “16-bit-aligned samples in a 24-bit container” is an observation; dither or processing prevents a universal original-bit-depth verdict. Preserve album/cue context so continuous mixes are not mislabeled damaged.

## Align the music before judging versions

Leading silence is only one source of timing difference. Encoder delay, a trimmed intro, sample-rate conversion and a slightly different master speed can all matter. Trimming each file to its first non-silent sample is insufficient: quiet introductions and repeated dance-music sections make that unreliable.

The proposed alignment implementation has six stages:

1. Generate timestamped full-track identity features. Start evaluation with 10-second windows and a 5-second hop; calibrate these values rather than treating them as standards.
2. Match distinctive windows and collect offset hypotheses. Retain ambiguity where repeated phrases produce multiple plausible matches.
3. Select energetic, distinctive anchors near the beginning, middle and end. Refine them with normalized waveform cross-correlation; inspect channels and polarity where needed.
4. Fit `candidateTime = offset + rate × referenceTime`. Save anchor count, fit residuals, valid overlap, offset and accumulated drift.
5. When offsets jump or sections disappear, attempt a constrained structural map of matching blocks. Record unmatched intervals explicitly.
6. Allow manual offset nudges of 1, 10 and 100 ms plus coarse adjustment, with reset and a saved override. Low-confidence alignment must remain visibly uncertain.

Chromaprint is intended for near-identical audio, so retain it as a coarse identity component rather than a precise playback clock or a universal remix classifier. Cross-correlation provides the fine displacement comparison. ([Chromaprint](https://github.com/acoustid/chromaprint), [cross-correlation reference](https://docs.scipy.org/doc/scipy/reference/generated/scipy.signal.correlate.html))

For edits, constrained subsequence dynamic time warping can identify corresponding regions without forcing identical beginnings and endings. It remains correspondence evidence: an overly permissive alignment can match different performances of the same tune. Use it only after simpler matching, and expose its uncertainty. ([AudioLabs subsequence matching](https://www.audiolabs-erlangen.de/resources/MIR/FMP/C7/C7S2_SubsequenceDTW.html))

The relationship labels should be concrete:

| Label | Evidence required | Action |
|---|---|---|
| Identical decoded audio | Exact PCM equality at the same decoded format, channels and sample count | Group copies; do not claim source-file identity after resampling |
| Same recording, encoding/mastering differs | Broad temporal coverage and consistent structure, with sonic differences | Compare condition and audition |
| Probable edit/extended version | Matching blocks with omitted, added or repeated material | Display intervals and ask for listener preference |
| Probable truncation/extract | Matched music continues in the reference but is absent in the candidate | Warn with an intro/outro audition loop |
| Different mix/version/performance | Significant acoustic or structural disagreement despite metadata | Exclude from automatic same-version preference |
| Inconclusive | Too little distinctive audio or conflicting matches | Keep for review; never call verified |

**Abrupt starts or endings should not be called remix detection.** Report “B lacks A’s final 8.2 seconds of matched audio” when supported, and “abrupt ending; intent unknown” otherwise. MusicBrainz itself distinguishes recording mixes and structural edits; a fade alone is not equivalent to a different edit under its conventions. ([MusicBrainz recording style](https://musicbrainz.org/doc/Style/Recording))

## Make spectrum and listening comparisons usable

Replace the coarse frequency bars with a per-channel time-frequency spectrogram. Proposed overview settings are native-rate STFT with a 4096/8192-sample Hann window and overlapping frames; zoom should explicitly trade temporal against frequency resolution. Use the same frequency axis and dB colour scale across candidates. Compute normalized spectral density or comparable bands rather than comparing raw energy from unequal-width bands.

Analyze the entire file at overview resolution, then refine selected regions. Display persistent cutoff estimates, their prevalence across active windows, spectral holes and channel differences. Provide a gain-aligned difference view only for corresponding music. These are engineering proposals requiring validation, not already calibrated detectors.

The verdict vocabulary should be **suspected lossy history**, **bandwidth limitation detected**, **possible padding/upsampling**, **no demonstrated improvement**, or **inconclusive**. A 14 kHz cutoff can reflect lossy encoding, a historical recording or mastering. A high-bitrate MP3 can have a lower-bitrate ancestor, but exact former bitrate is generally not recoverable from this evidence. FLAC preserves its input; it cannot restore losses already present. ([FLAC features](https://www.xiph.org/flac/features.html))

A candidate that matches the original MP3 closely and shares its spectral limitations deserves “no demonstrated improvement” rather than a definitive re-encode accusation. Conversely, extra treble can be noise, not recovered detail. Optional residual listening should come later: timing/gain/polarity errors produce large residuals, and a low residual means similarity to the reference, whose quality may itself be poor.

### One comparison workspace, not several independent players

Select the original and two candidates using a compact **Compare** action. A/B/C labels remain stable within the session. The workspace contains one musical timeline, linked waveform/spectrogram lanes, a small metrics table, issue markers and one player. Collapsed rows show a compact example such as `Same version · Complete · −2.8 LU · 2 warnings`; full identifiers remain in hover/details.

Keep **seeking** separate from the **candidate selector**. Moving a segmented A/B/C slider switches the audible candidate at the same musical instant; keys 1/2/3 and touch targets do the same. Optional pointer-hover selection works only within that control, after the user enables it and starts playback. Include loop selection, repeat-last-five-seconds, previous/next issue, intro/outro and quiet-passage bookmarks. Save position, loop, candidate selection, zoom and manual alignment; table updates must not remount the player.

Schedule all selected buffers against one Web Audio clock and switch gains. Begin with a short, approximately 10 ms complementary ramp to avoid switching clicks; validate the transition. Exclusive listening is the default. Continuous blending of imperfectly aligned copies introduces comb filtering, so any blend mode must be separate. Web Audio buffer sources support scheduled playback, and gain changes need smoothing. ([AudioBufferSourceNode](https://developer.mozilla.org/en-US/docs/Web/API/AudioBufferSourceNode), [scheduled start](https://developer.mozilla.org/en-US/docs/Web/API/AudioBufferSourceNode/start), [GainNode](https://developer.mozilla.org/en-US/docs/Web/API/GainNode))

Start with **20–30 second PCM comparison windows**. Three 30-second stereo float32 buffers at 48 kHz occupy about 33 MiB before copies/transport, versus about 659 MiB for three ten-minute tracks. Decode complete preview objects on the server and cache a bounded number; do not feed arbitrary compressed fragments into browser decoding. ([decodeAudioData](https://developer.mozilla.org/en-US/docs/Web/API/BaseAudioContext/decodeAudioData))

This initial approach can target the existing plain-HTTP LAN interface. AudioWorklet requires a secure context, so do not base the first player on it or impose HTTPS just for short-window comparison. Validate shared-clock buffer playback directly in Firefox and Chromium on the remote LAN address. ([AudioWorklet](https://developer.mozilla.org/en-US/docs/Web/API/AudioWorklet), [secure contexts](https://developer.mozilla.org/en-US/docs/Web/Security/Defenses/Secure_Contexts))

For drifted masters, align short loops around their centre and show the drift. Do not silently change pitch or speed. Optional corrected playback must be labeled processed. At unmatched sections, display “No corresponding audio” and disable that lane rather than stretching or repeating material. Browser/OS playback is useful for comparison but is not a bit-perfect playback certification. Keyboard, focus, value announcements and touch accessibility are required for the slider. ([W3C slider pattern](https://www.w3.org/WAI/ARIA/apg/patterns/slider/))

## Acquire N distinct audio candidates

**Accepted design update, 5 December 2026:** N means distinct, eligible audio alternatives for each input track, not downloaded files, peers, containers or tag sets. The default target is **3 distinct audio candidates**. The original is a separate reference and does not count toward N. A download equivalent to the original is recorded as “Same as original — no demonstrated improvement” and does not advance the target. This behavior is planned, not implemented by the current batch downloader.

Keep separate identities for a source offer (peer/provider and remote file), a downloaded asset (file/audio hashes, tags and provenance), and an audio candidate group (equivalent audio represented once in comparisons). Many offers and assets may belong to one group. Recording identity and quality equivalence are separate: matching fingerprints can establish the same recording family without establishing the same master, encoding or defects.

| Relationship | Grouping and target behavior |
|---|---|
| Identical file bytes | Exact duplicate; reuse existing asset and retain source record |
| Identical decoded audio with different artwork, tags or container | One audio group; retain metadata alternatives |
| Equivalent audio after accounting for padding, leading silence or constant gain | Normally one group; record transformation and confidence |
| Different lossy encodings of the same recording | Same recording family; separate quality candidates when encoding differences are material or unresolved |
| Different EQ, compression, clipping, restoration or localized damage | Separate quality candidates when differences are material; retain defect evidence |
| Different remix, edit or performance | Keep as version alternative; exclude from requested-version target by default |
| Corrupt, truncated or otherwise ineligible audio | Record rejection; do not advance eligible-candidate count |
| Uncertain equivalence or identity | Provisional group; refine analysis before counting toward a completed target |

Exact decoded-audio hashing uses a documented, versioned PCM representation including sample rate, channel layout and sample count, excluding metadata. Do not silently resample, downmix or normalize away differences for this exact check. Record decoder versions. Cross-format numeric differences that defeat exact hashing go through near-equivalence analysis.

Near-equivalence uses coarse identity features, alignment, gain estimation, shared-content coverage and localized residual/spectral comparison. Chromaprint alone is insufficient. Selected passages can triage comparisons, but cannot establish whole-track equivalence: full-track coverage must exclude missing sections and localized defects. A single click, damaged channel or missing ending must not disappear inside a high average similarity. Conversely, tiny numeric differences, low-level dither or decode rounding should not automatically inflate N. Tolerances require calibration, not arbitrary universal perceptual thresholds.

Use a representative plus validated membership evidence for each group. Chains of weak pairwise matches must not collapse materially different endpoints into one group. Preserve user overrides to split/merge groups, algorithm versions and decision reasons.

### Download, classify, then continue

1. Register the original, if present, and calculate its audio identity and baseline analysis.
2. Rank offers by recording/version evidence and availability. Filename, size, duration and format help diversify the queue but do not prove duplication.
3. Download to staging; validate transfer integrity and decode success.
4. Compare file and decoded-audio hashes with known assets, including the original.
5. Align near-matches and compare their audio. Join an existing group, create a distinct group, or retain a provisional result for further analysis.
6. Check identity, completeness and basic eligibility. Only a distinct eligible group advances N. Eligibility is not yet evidence of improvement over the original.
7. Continue until N groups exist or a stopping condition is met. Overlap acquisition and analysis across tracks; an unavailable peer must not stall the session.

Reserve in-flight attempts against the effort budget and serialize group/count updates per track. Classify transfers already completing when N is reached, but schedule no more. Persist the queue, attempted offers, group membership, provisional analyses and budget usage so pause/restart does not reset the budget or repeat completed downloads.

### Separate target and effort budget

Expose **Distinct audio candidates: N** on the main screen. Keep **Acquisition budget** under advanced options:

- Initial default to validate: at most **5 × N completed downloads per track**, including duplicates and rejected versions.
- Failed transfers have a separate finite retry/attempt budget. Retries and transferred bytes remain visible.
- Optional elapsed-time and transferred-byte ceilings stop further acquisition independently of N; production defaults need benchmarking.
- Stop on target reached, source exhaustion, effort budget reached or explicit cancellation. Record the reason. Provider failure must not be mislabeled as source exhaustion.

These settings do not limit how many input tracks are searched. If the target cannot be reached, finish with the candidates available: “2 distinct candidates found; target 3 not reached — download budget exhausted.” Automatic mode can evaluate those candidates under the saved replacement rules; it must not force a winner or weaken quality/identity requirements. **Explore more sources** explicitly extends the budget and resumes without redownloading known assets.

Before downloading, skip an offer as conclusively identical only when trustworthy, current identity evidence exists. Name, size or duration alone can deprioritize an offer but cannot prove its audio is a duplicate.

### UI, persistence and validation

Show separate progress counts: **2 / 3 distinct · 11 downloaded · 7 duplicates · 2 wrong versions** (illustrative). Show provisional analyses and transfer failures separately when present. Expanded candidates show “Also available from 7 other sources,” with metadata/artwork alternatives and per-source logs. The comparison player selects audio groups, not duplicate peers; the original remains explicit.

Persist versioned audio candidate groups and acquisition state alongside analysis and alignment results. Store representative assets, decoded-audio hashes, source alternatives, membership evidence, attempts, budgets and stopping reasons. Redundant downloads may be removed from managed session storage only after equivalence is established, useful metadata is saved and no retention/undo dependency exists. Never remove source-library originals as acquisition cleanup. Retain uncertain assets for review.

Acceptance cases:

- Five differently tagged/illustrated files with identical audio create one group and trigger continued acquisition.
- Equivalent containers, padding and constant-gain variants do not inflate N.
- Material encoding/mastering differences, clicks, channel defects and missing sections remain distinguishable.
- Original-equivalent, wrong-version and corrupt downloads do not satisfy the eligible target.
- Concurrency, restart and retries preserve group membership and budget accounting.
- Unavailable sources and exhausted budgets yield explicit partial outcomes rather than fake success or indefinite searching.
- Users can inspect grouping evidence, split uncertain groups and continue acquisition without losing previous decisions.

## Deliver in stages with measurable acceptance gates

The backend should own durable jobs before expanded analysis depends on it. Current orchestration in [pipeline.js](/C:/ai/Groove-Seeker/src/GrooveSeeker/Web/pipeline.js) sequences stages in the browser; [BatchVerification.cs](/C:/ai/Groove-Seeker/src/GrooveSeeker/BatchVerification.cs) verifies sequentially and returns a final aggregate. Introduce persisted jobs with item-level progress, cancellation, restart recovery and resumable checkpoints. Closing a browser must not stop analysis.

Store versioned `AnalysisResult`, `PairwiseAlignment` and `ComparisonSet` artifacts. Each result records file hash, native format, tool/algorithm versions, settings, coverage, metrics and events. Cache by content plus relevant settings, not filename. Save reports, alignment, user choices and visual artifacts under the session directory; keep disposable PCM previews separately under a quota. Serve previews by registered session/candidate IDs rather than arbitrary filesystem paths. Audio stays local; analysis must not contact a service unless an explicit optional lookup needs it.

Start with two configurable CPU analysis workers, separate from network concurrency, then profile mapped-drive I/O, memory and throughput. Analyze the reference and acquired candidates incrementally; target three distinct eligible audio groups using the acquisition loop above. This is **not a search limit**. The initial player shows the original plus two selected groups, expandable to four lanes for the default target. Corrupt, duplicate or wrong/incomplete candidates trigger continued acquisition within budget. Spectral suspicion or different mastering should trigger review, not endless downloads.

The subsequent session design extends this quality plan to reversible replacement: Automatic mode applies qualifying improvements under saved rules; Review first waits before applying changes. Recheck the original hash, verify a backup, prepare and validate candidate metadata, install and verify the new file, then retire the original path with a recoverable journal. Preserve descriptive tags/artwork when requested, recalculate technical properties and ReplayGain, and retain unsupported metadata in a sidecar. Conflicting recording identifiers require review. Inputs without explicitly linked local originals save winners to a collection. These operations remain proposed; analysis itself never changes originals.

| Phase | Deliverable | Acceptance gate | Rough effort* |
|---|---|---|---|
| 1 | Durable jobs, report schema, full-file baseline measurements and cache | Reload/restart retains completed work; source hashes unchanged; failed/unknown never shown as pass | 3–6 working days |
| 2 | Full-track identity coverage, rigid alignment and A/B/C short-window player | Controlled same-master fixtures target ≤1 ms offset error; shared seek/loop; no player reset or unrequested playback; LAN browser test | 4–7 days |
| 2a | Distinct-audio acquisition loop, grouping, budgets and source alternatives | Duplicates and original-equivalent copies do not advance N; restart/concurrency preserve counts and budgets; partial outcomes are explicit | Additional scope; estimate after near-equivalence benchmark |
| 3 | Linked spectrum/waveforms, metrics, issue loops and saved preference | Every finding has evidence/coverage; graphs and player select the same passage; measurements checked against references | 4–8 days |
| 4 | Drift/structural maps and calibrated click/crackle/gap/hum/transcode warnings | Labeled test results report false positives and missed defects; unknown material can produce inconclusive | 1–3 additional weeks, highest uncertainty |
| 5 | Optional blind ABX, advanced residual listening, long continuous audition | Predefined listening protocol where statistical claims are made; bounded memory and no lane desynchronization | 3–7+ days depending on scope |

*Planning ranges for one developer familiar with this repository and the existing FFmpeg/fpcalc setup, excluding provider work. They are not commitments or measured throughput; work overlaps and calibration can expand scope. The first useful release is phases 1–2, not a claim to universal best-master detection.*

Validation must combine controlled fixtures and real, read-only examples. Generate known copies with added silence, gain/EQ changes, resampling, channel swaps/inversions, clipping, hum, hiss, clicks, crackle, gaps, trims, fades, drift and inserted/deleted sections. Encode known sources at several lossy bitrates, including low-to-high MP3 and MP3-to-FLAC. Include authentic bandwidth-limited lossless music, percussion, intentional distortion and gapless albums as negative controls. Keep derivatives of each source in the same evaluation partition. Check loudness against reference material and known gain changes; measure alignment error, event timing, per-defect precision/recall and false positives per hour. Separately measure false automatic acceptance of wrong or incomplete recordings. Use selected Global Groovers material for practical audition without modifying originals.

Default decisions need not block implementation: stereo first; matched-level playback on; target three distinct audio candidates; three visible comparison slots initially; offset-only native-speed audition; all uncertain detectors advisory; analysis never changes originals. Reversible replacement is a separate, explicitly enabled session stage needing recovery tests and its own delivery estimate. Later add multichannel-aware comparison, album continuity checks and blind ABX. A recommendation should explain **why** it prefers a candidate and can legitimately conclude **“no clear improvement—listen before choosing.”** The highest-value outcome is making the evidence fast to hear and inspect, while preserving the distinction between measurable damage and a listener’s preferred master.
