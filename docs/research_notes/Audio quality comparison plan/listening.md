# Interactive candidate listening and architecture

## How should A/B/C listening work?

### Takeaway
Use one comparison workspace, one musical timeline and one Web Audio clock. Preload short aligned PCM excerpts for A/B/C, keep them running together, and change only which candidate is audible. This is feasible in the existing browser UI without needing a desktop rewrite.

### Cited Findings
- AudioBufferSourceNode plays in-memory audio with accurate scheduling; it is a one-shot node whose underlying buffer can be reused. Streaming with comparable timing precision generally needs a different implementation such as AudioWorklet. [MDN AudioBufferSourceNode](https://developer.mozilla.org/en-US/docs/Web/API/AudioBufferSourceNode)
- Its start(when, offset, duration) schedules against the shared AudioContext clock and selects a position within each buffer. [MDN start](https://developer.mozilla.org/en-US/docs/Web/API/AudioBufferSourceNode/start)
- GainNode multiplies audio amplitude; abrupt gain changes can themselves create clicks, so gains should be automated with smooth transitions. [MDN GainNode](https://developer.mozilla.org/en-US/docs/Web/API/GainNode)
- Audio playback initiated without user activation is subject to autoplay restrictions. [MDN Autoplay](https://developer.mozilla.org/en-US/docs/Web/Media/Guides/Autoplay)
- The accessible slider pattern requires keyboard arrows/Home/End and meaningful value text; W3C explicitly calls for touch-assistive-technology testing. [W3C slider pattern](https://www.w3.org/WAI/ARIA/apg/patterns/slider/)

### Inferences
Proposed interaction specification (design decisions, not claims of existing implementation):
1. Add candidate checkboxes and a compact Compare action. Select original plus two candidates by default, expandable to four lanes. A/B/C are stable session-local labels; the source path/provider/codec are available in details.
2. A single comparison drawer displays common-time waveforms, event markers, playback controls, candidate selector and a small measurement table. No duplicate player per row.
3. Keep the timeline seek slider separate from the candidate selector. The candidate selector is a segmented A/B/C rail: moving its thumb selects one candidate immediately during playback; clicking/tapping labels and keyboard shortcuts 1/2/3 do the same. A visible active label and accessible name must change together. Optional pointer-hover switching works only inside this control, after explicit enablement and user-started playback. Hover must never start playback.
4. Default mode is exclusive comparison: only one candidate audible, except a very short smooth transition (start with 10 ms, validate 5–20 ms). Do not offer continuous blending as the default: overlapping imperfectly aligned recordings can produce comb filtering and misleading tonal differences. Linear complementary ramps avoid the gain bump that equal-power ramps can produce for highly correlated copies. Keep an advanced blend mode clearly distinct if added later.
5. Add loop region, previous/next issue, repeat last 5 seconds, and quick intro/outro/transient/quiet-passage bookmarks. Clicking a click/dropout marker selects a loop around it, not just the exact instant.
6. Gain-match by default, with a clear toggle to hear original levels. Use a fixed gain per candidate estimated on the same aligned musical interval, never automatic gain control or a limiter during comparison. Lower the common target until every selected candidate has safe headroom; show applied dB offsets in details. Whole-track loudness is poor matching input if one candidate contains a longer intro or different edit. The quality agent supplies measurement method.
7. Preserve selection, zoom, loop, position, candidate labels and user alignment adjustments in the session. Streaming result updates must patch data without replacing the mounted player or collapsing its row.
8. Optional blind mode hides provenance and randomizes A/B labels. Later ABX lets users compare A and B, identify randomized X and save trials. Do not interpret one correct trial or repeated optional stopping as evidence of audibility; it is a listening aid unless a predefined statistical protocol is implemented.

### Gaps
- No perceptual or device latency claim can be made before testing actual Firefox/Chrome/Edge on the user's LAN. Proposed acceptance target: switching responds within 50 ms after pointer/key input when buffers are ready, without switching-generated clicks on identical-signal fixtures. Device output latency affects all lanes equally but must not be represented as sample-perfect hardware output.
- Multichannel comparison needs explicit channel mapping; stereo is the first scope. Do not silently downmix for a high-confidence judgment.

## How can it stay synchronized and work on plain HTTP LAN?

### Takeaway
Use bounded, on-demand PCM excerpt buffers first. This avoids both whole-track memory costs and dependence on AudioWorklet, which is not available on ordinary HTTP LAN origins. Continuous long-form precise streaming is a later enhancement, not a prerequisite for useful comparison.

### Cited Findings
- AudioWorklet requires secure contexts. [MDN AudioWorklet](https://developer.mozilla.org/en-US/docs/Web/API/AudioWorklet)
- HTTPS and loopback can qualify as secure contexts; remote plain HTTP is not equivalent to localhost. [MDN Secure Contexts](https://developer.mozilla.org/en-US/docs/Web/Security/Defenses/Secure_Contexts)
- AudioBuffer holds planar float32 PCM and is intended for relatively short snippets. [MDN AudioBuffer](https://developer.mozilla.org/en-US/docs/Web/API/AudioBuffer)
- decodeAudioData accepts complete audio file data, not arbitrary file fragments, and resamples to the AudioContext sample rate. [MDN decodeAudioData](https://developer.mozilla.org/en-US/docs/Web/API/BaseAudioContext/decodeAudioData)

### Inferences
Implementation proposal:
- Backend decodes a requested interval via FFmpeg to finite PCM data or a complete short WAV object. Do not pass arbitrary HTTP byte ranges from FLAC/MP3 to decodeAudioData. An alternative is explicitly specified float32 channel PCM that frontend copies into AudioBuffer; validate framing, sample count, channel layout and endianness.
- Request a 20–30 second comparison window initially. Three 30-second stereo float32 buffers at 48 kHz use 34,560,000 bytes, approximately 33 MiB before transport/copies. Three complete 10-minute tracks use approximately 659 MiB. Calculation: candidates × seconds × sample rate × channels × 4. Use an LRU cache and a hard memory budget; load next windows ahead but never decode an entire collection into browser memory.
- Each selected candidate has a source-time map: sourceTime = offset + rate × referenceTime for constant drift; later piecewise matched intervals for edits. Alignment module supplies anchors, confidence and overlap range. Schedule all source nodes at the same future AudioContext time, with source offsets derived from this map.
- Initial listening uses offset alignment only. For a drifted copy, show warning and keep short loops aligned at their center; do not silently apply playbackRate because it changes tempo/pitch and affects judgments. Optional drift-corrected preview is clearly marked as processed, with original-speed mode. More complex time stretching is separately tested and not mandatory for v1.
- In unmatched sections or after one candidate ends, show 'No corresponding audio' and disable that lane at that reference time. Never loop, stretch or silently pad a missing chorus to pretend it matches. A track with different structure should be compared within matched sections and labeled a different version.
- Support user nudge controls of ±1, ±10 and ±100 ms and coarse seconds, saved as an override alongside the automatic estimate. Provide reset and a confidence indicator. Do not mutate originals.
- For longer audition, prefetch bounded windows and schedule adjacent buffers against the audio clock. If underrun occurs, stop all lanes together and show buffering; never let one lane silently lag. Exact gapless scheduling under background-tab throttling requires a browser spike. Short loop mode remains the reliable fallback.
- Core AudioBuffer/GainNode approach must be tested on http://10.0.0.201:54832 directly; no password or TLS requirement is introduced merely to obtain initial comparison. An optional future HTTPS setup unlocks AudioWorklet streaming but should not be represented as necessary for v1.
- Browser listening may pass through browser and OS sample-rate conversion/mixing. It is a practical matched comparison, not a bit-perfect playback certification. Objective analysis must run on server-decoded originals independently of preview processing.
- Serve media by session/candidate IDs resolved against registered artifacts; never add arbitrary local-file URLs. Enforce existing origin/token approach on fetch requests. Preview cache is session-owned, quota-limited and disposable; it cannot overwrite source audio.

### Gaps
- Plain-LAN browser compatibility and continuous-window scheduling need a real spike; do not promise AudioWorklet features on HTTP.
- No fixed runtime estimate for alignment/excerpts before profiling NAS/mapped-drive I/O and representative long tracks.

## What architecture and delivery phases make this practical?

### Takeaway
Durable server-owned analysis and small per-candidate artifacts should precede a large UI expansion. The current application has useful process/FFmpeg/session infrastructure but its verification and pipeline orchestration are too coarse for robust multi-candidate comparison.

### Cited Findings
- Local inspection: Web/pipeline.js executeStep posts a long-running /api/run request and polls progress; startPipeline/resumeSearch sequence stages in browser JavaScript and save completed stage values. LocalWeb.cs has a single operation SemaphoreSlim. [Pipeline source](C:/ai/Groove-Seeker/src/GrooveSeeker/Web/pipeline.js), [API source](C:/ai/Groove-Seeker/src/GrooveSeeker/LocalWeb.cs)
- Local inspection: BatchVerification.RunAsync walks results sequentially, only handles downloaded-unverified records, invokes spectrum and compare subprocesses and emits the full result at the end. [Verification source](C:/ai/Groove-Seeker/src/GrooveSeeker/BatchVerification.cs)
- Local inspection: the application targets net10.0 using Microsoft.NET.Sdk.Web and embeds plain JS/CSS assets; no browser playback engine exists in the inspected architecture. [Project file](C:/ai/Groove-Seeker/src/GrooveSeeker/GrooveSeeker.csproj)

### Inferences
Proposed backend/data contract:
- ComparisonSet: reference ID, candidate IDs, immutable source hashes, schema version, pipeline profile/settings, selected preferred candidate and user's notes.
- AnalysisResult per candidate: codec/container facts, native sample rate/channels, metrics with units, time-localized events with severity/confidence/reason, algorithm/tool versions, settings and status including unavailable/failed/not-run.
- PairwiseAlignment per reference/candidate: anchors, offset/drift, confidence, matched/unmatched intervals, manual override. Separate raw measurements from judgments.
- Jobs: persisted queued/running/completed/failed/cancelled states, item-level checkpoints and structured events. POST returns 202+job ID; browser subscribes to events or polls cursor. Closing/reloading the tab must not stop work. Restart marks interrupted jobs resumable; do not pretend in-flight work completed.
- Bound CPU-heavy analysis separately from searches/downloads. Initial cap: two audio analysis workers, configurable after measured throughput; process a file sequentially through a shared decoded stream where practical. Cache analysis by full content hash + tool version + settings, not filename alone. Retain native-rate measurements; downsampled features must be labeled.
- Auto-save JSON report, alignment maps, waveform/spectrogram tiles, event lists and user decisions in session folder. Cache PCM previews separately with quota/eviction. Keep report reproducible after temporary previews disappear.
- Candidate escalation: analyze original plus first credible candidate, retain a small configurable comparison shortlist (e.g. three, not thousands). If first candidate is wrong/incomplete/corrupt, try next automatically. If only spectral suspicion or different mastering, retain it and seek another within configured budget; do not present the heuristic as proof or download endlessly.
- Recommendation is a transparent rule set, not one magic quality score: recording/version match and completeness first, decode integrity next, measured damage risks next, then lossless provenance evidence and user preferences. Higher bitrate/sample rate, louder master and more treble alone do not win. Allow 'no clear improvement' or 'needs listening'. User preference remains separate from technical evidence.

Suggested delivery sequence and effort ranges (engineering estimates, not promises; one experienced developer familiar with this repo, existing FFmpeg/fpcalc, no provider work included):
1. Infrastructure + baseline profile: 3–6 working days. Durable per-file jobs, versioned report schema, restart/resume, cache, structured logs; independent unit/fixture tests. Acceptance: tab reload and server restart preserve completed measurements; changes invalidate only relevant cache; source SHA unchanged.
2. Offset-aligned A/B/C spike and player: 4–7 days. Short PCM preview endpoints, common clock, gain matching, selector/seek/loop, keyboard/touch, mapping and manual nudge. Acceptance: seeded silence/offset fixtures align within 1 ms for identical-content stereo tests; all lanes seek/loop together; no unrequested playback; no player reset on progress updates; works on remote HTTP Firefox and Chromium. Threshold applies to controlled fixtures, not every master.
3. Evidence workspace + quality profile: 4–8 days, assuming baseline signal analysis functions ready. Linked waveform/spectrogram/issue markers, compact scorecard, uncertainty, audible issue excerpts, recommended candidate reasons and saved choice. Acceptance: same interval selected across graphs/player; unknown not shown as pass; suspect events jump to relevant passage; no misleading claim from absent analysis.
4. Structural matching/drift and defect calibration: research-heavy 1–3 additional weeks, potentially overlapping other analysis work. Evaluate precision/recall on annotated real music plus seeded alterations; keep detectors experimental until enough evidence. This is where estimates are least certain.
5. Optional blind ABX, continuous precise streaming, advanced residual listening and native-player handoff: 3–7+ days depending on scope, after fundamentals prove reliable. Do not delay the useful initial short-window comparison for these.
These estimates should not be summed with other researchers' module estimates without removing overlap. A working baseline quality report + short synchronized comparison is a realistic first milestone; a trustworthy broad 'best version' classifier is a longer validation effort.

### Gaps
- No benchmark has been run; report computational cost qualitatively until representative library fixtures and target machine are profiled.
- The plan does not implement features. No application files or active processes were changed during research.
