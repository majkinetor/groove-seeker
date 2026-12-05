# Audio metrics and defect detection

## What measurements can reliably improve candidate review?

### Takeaway
Use separate identity, completeness, integrity, mastering and artifact assessments, never a single objective quality percentage. Implement full-file baseline checks first, and timestamped experimental artifact findings second; every finding needs its measured evidence, confidence, analyzed coverage and an audition action.

### Cited Findings
- Current code is a limited preview: SpectrumAnalysis.cs decodes only the first 60 seconds, downmixes to mono and resamples to 44.1 kHz, uses nonoverlapping 4096-sample Hann windows, aggregates seven unequal-width frequency bands, and flags adjacent band drops >=12 dB above14kHz. It cannot see later defects, channel differences or native ultrasonic bandwidth. Unequal band widths also confound energy comparison. [Local source](C:/ai/Groove-Seeker/src/GrooveSeeker/SpectrumAnalysis.cs)
- Existing fingerprint comparison is only first120 seconds, searches +/-120 fingerprint frames, requires80% overlap, and returns raw bit similarity, not a calibrated probability. [Local source](C:/ai/Groove-Seeker/src/GrooveSeeker/FingerprintComparison.cs)
- ITU BS.1770 defines programme loudness and true-peak measurement; the recommendation acknowledges subjective-loudness estimation uncertainty and points to BS.2217 compliance material. [ITU BS.1770-5](https://www.itu.int/rec/R-REC-BS.1770-5-202311-I/en)
- FFmpeg ebur128 exposes integrated, momentary400ms, short-term3s, LRA and optional true peaks; astats exposes per-channel peaks/RMS/DC/flatness/bit-use statistics; silencedetect, spectrum visualization and correlation filters exist. These are practical external-process building blocks, subject to installed-build capability checking. [FFmpeg filters](https://ffmpeg.org/ffmpeg-filters.html#ebur128)
- FLAC test mode checks bitstream errors and decoded-audio MD5 against the stored signature. Passing verifies encoded-stream integrity, not provenance of the PCM fed to the encoder. [FLAC command line](https://www.xiph.org/flac/documentation_tools_flac.html)

### Inferences
Proposed baseline implementation (design choices, not universal standards):
1. Probe actual codec/container/sample rate/channels/bits, encoder tags and duration; compare header duration with decoded sample count. Record file SHA256 and canonical decoded PCM hash to deduplicate lossless copies. Missing checksum is unknown, not failure.
2. Full decode with captured decoder errors; optional flac -t for FLAC. Record whether stream completed. Separate unreadable/corrupt from merely unusual sound.
3. Analyze original channel layout and native rate. Downsample only separate identity/alignment features. Do not use mono for defects or sample-rate provenance; inverted channels could cancel.
4. Full-file loudness: LUFS-I, LRA, peak sample/dBFS, true peak/dBTP, short-term loudness timeline, peak-to-loudness ratio and crest-factor distribution. Show candidate minus original on common aligned material, plus whole-file values. Louder, larger LRA or higher bitrate is not automatically better.
5. Audition constant-gain loudness matching over aligned shared content by default. Never dynamic-normalize/compress comparisons. Choose a common gain target low enough that all measured true peaks retain headroom; e.g.1dB target headroom is playback policy, not a quality test. Let user toggle original level.
6. Show clipping candidates as count, duration and timestamps of near-full-scale plateaus/repeated extrema plus true-peak overload. Single near0dB samples do not establish audible damage. Lowered-gain clipped masters still need plateau/morphology analysis. Analog saturation and deliberate distortion remain uncertain.
7. Detect silence boundaries independently per channel; show leading/trailing padding, active duration and internal gaps. Detect abrupt start/end using boundary energy + discontinuity, and strengthen only when an aligned reference contains missing content. Gapless album transitions and intentional hard edits must be allowed exceptions.
8. Channel tests: mono/duplicated channels, silent channel, L/R level imbalance, phase correlation, polarity inversion and channel swap relative to another version, DC offset. Report differences, not automatic defects: mono releases and polarity differences can be legitimate.
9. Dither-aware bit-use report: exact zero lower bits can show padding16->24, but dither or DSP defeats this; report '16-bit-aligned samples in24-bit container', not 'fake24-bit'. A spectral cutoff alone cannot prove sample-rate upsampling either.

### Gaps
No benchmark on user's library or current machine yet. Do not promise seconds-per-track or diagnostic accuracy. Do not use EBU broadcast loudness target as music quality threshold.

## How feasible are clicks, crackle, noise and truncation detection?

### Takeaway
Timestamped suspicion detection is feasible. Reliable universal automatic rejection is not: musical percussion, vinyl aesthetics, deliberate distortion and silence create false positives. Candidate-to-candidate comparison supplies stronger evidence than isolated analysis.

### Cited Findings
- Essentia ClickDetector uses LPC inverse filtering, matched-filter enhancement and robust residual-noise thresholds, returning click start/end locations; its defaults512-frame/256-hop and30dB threshold are configurable, not guaranteed suitable for this library. [ClickDetector](https://essentia.upf.edu/reference/std_ClickDetector.html)
- Essentia provides timestamped gaps and hum detectors. [GapsDetector](https://essentia.upf.edu/reference/std_GapsDetector.html), [HumDetector](https://essentia.upf.edu/reference/std_HumDetector.html)
- StartStopCut detects sound close to file boundaries, and documents encoder padding as a source of misdetection. This is boundary evidence, not a remix classifier. [StartStopCut](https://essentia.upf.edu/reference/std_StartStopCut.html)
- Essentia licensing page identifies AGPLv3/commercial licensing and separately licensed models. Do not silently add it to this GPL project; use as an evaluation reference, investigate deployment/license obligations before adopting native components, and prefer existing FFmpeg plus original C# DSP implementation initially. [Licensing](https://essentia.upf.edu/licensing_information.html)

### Inferences
Concrete artifact pipeline (experimental parameters must be calibrated):
- Clicks/pops: residual-based LPC detector per channel; group neighboring impulses into events; measure event width, strength relative local energy and cross-channel coincidence. Begin with documented detector-sized windows, then tune on annotated material. Reject no track purely on click count.
- Crackle: clusters/density of low-level impulse events per10s window; show events/minute and worst region. Compare aligned candidates: event present only in B is more suspicious than a transient shared by all versions. Do not call a snare a defect merely because its spectrum is broadband.
- Gaps/dropouts: near-zero runs inside otherwise active material; propose initial5-500ms scan range and local RMS contrast, but include longer missing sections separately. Look for discontinuity edges, one-channel-only dropout and repeated/frozen PCM blocks. Silence threshold should be adjustable with noise floor/context.
- Hum: persistent50/60Hz components and harmonic comb relative neighboring spectrum, measured over time. Bass notes alone are insufficient; narrow stability and quiet-region persistence strengthen evidence.
- Hiss/noise floor: estimate on identified quiet passages, report which passages; label unreliable when music is continuous. Distinguish noise-floor observations from actual SNR: without clean reference, true SNR is unknown. Gain-match before comparing noise.
- Start/end: compare first/last few seconds; detect missing attack/fade only after alignment and shared-region coverage; show 'candidate missing last8.2s of reference', not 'remix'. Album-context mode exempts expected seamless joins from defect penalties.
- Every issue record: detector/version/settings, channel, start/end in original sample coordinates and aligned timeline, severity, confidence band, evidence values, source coverage and 2-second pre/post audition loop. User can mark intentional/false positive, stored per file hash, not overwritten by rerun.
- Run inexpensive decode/loudness/gap/channel checks on all downloaded shortlist files; run impulse/noise/spectral comparisons on shortlist and on demand. One decode can feed streaming analyzers, bounded CPU workers independent of network search concurrency. Do not reread large audio every UI refresh.

### Gaps
No representative crackle ground truth is available yet. A broad commercial defect detector is not a dependency decision; Essentia is a researched reference, not an approved new runtime. Need dedicated licensed or user-owned vinyl/electronic/acoustic samples plus human annotation.

## How should spectrum, transcode verdicts and validation work?

### Takeaway
Replace coarse bars with a native-rate, per-channel time-frequency spectrogram and comparative evidence. Use 'suspected lossy history', 'consistent with padding/upsampling', or 'inconclusive'; exact former MP3 bitrate generally cannot be established from a decoded file.

### Cited Findings
- Lossy-compression forensics exists as a research area, beyond simple cutoff heuristics. The ICASSP paper identified here is a research lead only because full text retrieval failed; do not claim its accuracy or adopt a model without reading/reproducing it. [Codec independent lossy audio compression detection](https://dihana.cps.unizar.es/proceedings/ICASSP/2017/pdfs/0000726.pdf)
- FLAC preserves its input PCM exactly; this does not restore earlier losses. [FLAC features](https://www.xiph.org/flac/features.html)
- The current application already labels spectral warnings experimental, explicitly mentioning mastering, bandwidth and recording conditions as alternative causes. [Current spectrum source](C:/ai/Groove-Seeker/src/GrooveSeeker/SpectrumAnalysis.cs)

### Inferences
Concrete spectrum design:
- STFT native sample rate, e.g.4096 or8192 Hann window with75% overlap for overview; zoom switches time/frequency resolution explicitly. Render tiled spectrograms with shared frequency axis and dB color scale across candidates, linear/log-frequency toggle, optional difference map after time/gain alignment.
- Compute power spectral density perHz or equal-width/log-normalized bands rather than comparing raw unequal-band energies. Estimate persistent cutoff slope, fraction of active windows supporting it, high-frequency occupancy and spectral holes, excluding silence. Preserve channel-specific measurements.
- Analyze whole-file low-resolution coverage, then high-resolution selected regions. Current60s preview must be visibly labeled partial and never a clean full-file verdict.
- A14kHz cutoff in FLAC can support a warning but can also be vintage recording/mastering. A20kHz cutoff does not prove320kbps MP3, and noise/spectral reconstruction can conceal lossy history. A high-bitrate MP3 can be descended from low-bitrate audio; current declared bitrate does not establish its history.
- Stronger comparison: if FLAC aligns very closely to the user's existing MP3 and shares its spectral limitations/artifact pattern, say 'no demonstrated improvement over reference' or 'possible shared lossy source', not definite re-encode. Distinguish common master from common encode.
- Ranking policy: hard block only unreadable/truncated-invalid payload; route identity mismatch/missing sections to review. Within same-version candidates display multidimensional comparisons: fidelity/provenance confidence, detected damage, mastering differences, completeness. Do not reward loudness, treble, bitrate or file size mechanically.
- Additional useful feature: exact decoded duplicate grouping avoids downloading/analyzing cosmetically different files; compare album continuity, channel layout and cue/track boundary context. Preserve original and candidate; no automatic audio repair.

Validation proposal:
1. Build immutable user-owned/cleared clean fixture corpus, stratified electronic/percussive/acoustic/vocal/vinyl/old bandwidth-limited/gapless/mono/high-rate material.
2. Generate labeled copies with silence offsets, gain changes, resampling,16-to24-bit padding, dither, channel swap/inversion, clipping, DC,50/60Hz hum, hiss, isolated clicks, crackle bursts,5/20/100/500ms gaps, hard trims and fades.
3. Encode known sources MP3/AAC/Vorbis/Opus at several bitrates; transcode low MP3->high MP3 and->FLAC; include genuine low-passed lossless and intentional percussion as negative controls. Keep all derivatives of a source in same train/test partition.
4. Check loudness against ITU/EBU test material and known gain deltas, decoder integrity with corrupt/truncated files, event timing against injected coordinates. Report per-defect precision/recall and false positives/hour, not one aggregate accuracy. For lossy-history detection report false accusation rate on authentic band-limited masters and abstain rate.
5. Blind-listen and manually label real flagged segments; review worst disagreements. Tune separately for archival-vinyl tolerance and clean digital-source expectations; user-selected profiles affect warnings, never change measured facts.
6. Acceptance gates: no source writes; deterministic rerun for same tool versions; cancellation/resume and per-file cache; all findings link to audible intervals; short/mono/silent/unusual-rate files return meaningful unknowns; no unconditional 'genuine lossless' certificate.

### Gaps
Need real-world validation before confidence probabilities, automatic rejection thresholds, or runtime claims. The current simple heuristic is insufficient for trustworthy exact bitrate/source-origin classification. ML and perceptual reference metrics can be later research, not first-release dependencies or absolute music-quality scores.
