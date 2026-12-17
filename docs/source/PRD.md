# Product Requirements Document (PRD)

**Product:** ClearFrame (working name)  
**Status:** Approved direction; requirements to be validated through prototypes and testing.  
**Primary release:** Windows desktop MVP.

## 1. Problem statement

People watching local films and series may want to avoid selected visual or dialogue content without manually searching for scene lists, editing the source file, or uploading private media to an online service. Existing approaches may require title-specific filter metadata or external services. ClearFrame aims to analyze local media and create a user-configurable timeline that a player can apply during playback.

## 2. Product goals

- Make local media filtering accessible to non-technical users.
- Detect configured categories from video, audio, and text subtitles.
- Avoid skipping ordinary scenes due to simplistic visual or keyword matching.
- Give users review and correction controls.
- Keep all media analysis local.
- Expose the core engine through a .NET SDK, CLI, and versioned JSON.
- Build an accessible open-source project that contributors can extend.

## 3. Personas

### 3.1 Individual viewer

Wants to control categories independently and watch local media without manually handling timestamps.

### 3.2 Family organizer

Wants a predictable Family Profile, conservative handling of uncertain scenes, and clear review controls. ClearFrame is a user-controlled media aid, not a substitute for supervision or parental judgment.

### 3.3 Developer/integrator

Wants a reusable SDK/CLI and stable timeline format without depending on the ClearFrame UI.

### 3.4 Open-source contributor

Wants clear issues, tests, architecture boundaries, model evaluation methods, and contribution rules.

## 4. MVP scope

### In scope

1. Windows 11 x64 primary target; Windows 10 22H2 best-effort compatibility.
2. Avalonia desktop app using C#/.NET.
3. Local file open and local folder/library workflow.
4. Media metadata reading and track discovery.
5. Playback: play, pause, seek, volume, position, duration, audio-track selection, text-subtitle selection.
6. Text subtitle extraction/parsing for supported text formats, external and embedded where supported by the selected media engine.
7. Five independent filtering categories: Nudity, Sex, Kissing, Suggestive, Sexual Dialogue.
8. Local video analysis, audio speech analysis, and subtitle text analysis, with every modality gated by model evaluation and supported-language evidence.
9. Scan progress, cancellation, recovery/resume, and scan-result persistence.
10. Five-minute initial pre-analysis window, then background scan ahead of playback.
11. Safe Playback Frontier and one-time manual override warning.
12. Skip as the first active filtering mode.
13. Review/edit/allow/skip workflow for uncertain events.
14. Filter profiles: first-run setup, Family Profile, Custom Profile.
15. Fast / Balanced / High Accuracy scan quality modes.
16. Local SQLite data store.
17. CLI and versioned JSON timeline contract.
18. CPU inference baseline and optional compatible GPU acceleration.
19. Lightweight installer and full offline package, only after legal and integration checks.

### Explicitly later

- Black Screen + Mute mode.
- Blur mode.
- OCR for image-based subtitles.
- Linux/macOS desktop releases.
- Android feasibility study.
- Additional languages beyond English, Arabic, and French.
- Additional SDK bindings beyond .NET.

## 5. Functional requirements

### FR-001 — Open local media

The user can open an individual local media file through a file picker or drag-and-drop. The application must not upload or copy the source file into its application data directory by default.

**Acceptance:** supported test files open; unsupported files produce a useful diagnostic without crashing; source file hash/size and modification time remain unchanged.

### FR-002 — Local media library

The user can add/remove watched folders and see indexed local media. The user can also bypass the library and open a single file directly.

**Acceptance:** removing an item from the library does not delete the source media; missing/moved files are clearly indicated; library scanning can be cancelled.

### FR-003 — Media metadata

Extract duration, streams, codecs, resolution, frame rate/time base where available, audio streams, and subtitle streams.

**Acceptance:** metadata is stored with the scan job; unsupported/unknown fields are tolerated; variable-frame-rate media is not assumed to have a constant frame rate.

### FR-004 — Filter profile

The first-run flow offers Family Profile and Custom Profile. Family Profile enables all five content categories by default. Each category can subsequently be enabled/disabled independently.

**Acceptance:** profile changes are explicit and persisted; profile state is visible before playback; per-title overrides are supported only if their interaction with global profiles is clear.

### FR-005 — Video analysis

The engine samples frames/sequences and produces candidate events for Nudity, Sex, Kissing, and Suggestive.

**Acceptance:** outputs contain category, interval, confidence, model/version provenance, and review status; tests cover negative examples such as ordinary hugs, cheek kisses, beachwear, medical contexts, and non-sexual dance.

### FR-006 — Audio analysis

The engine may extract audio and run local speech recognition/classification for Sexual Dialogue. It must not send audio to cloud APIs.

**Acceptance:** model/language support is explicit; transcript text is not persisted by default; a single word or isolated phrase does not automatically cause a full-scene skip; audio-analysis limitations are visible.

### FR-007 — Subtitle analysis

The engine parses supported text-based embedded/external subtitle tracks and aligns lines to media timestamps.

**Acceptance:** track selection, encoding, timing, language metadata, and unsupported format behavior are tested; subtitle OCR is not required for MVP.

### FR-008 — Multimodal fusion

The engine combines evidence from video, audio, and subtitles without assuming that a dialogue phrase alone proves a visual event.

**Acceptance:** each event stores evidence modality labels and a fusion/model version; the fusion layer can be tested independently; evidence content is not included in exported timeline by default.

### FR-009 — Scan workflow

The user can start, cancel, and resume analysis. The first five minutes are analyzed to the selected mode's minimum coverage criteria before playback starts; analysis continues in the background.

**Acceptance:** progress is meaningful; cancelled/failed scans recover from checkpoints; scan status distinguishes queued, scanning, partially covered, complete, failed, and needs review.

### FR-010 — Safe Playback Frontier

The player must not automatically advance beyond the contiguous region that has met the selected scan coverage policy. On reaching the frontier, it pauses and explains that analysis is still running.

**Acceptance:** no unanalysed interval is silently treated as safe; one-time manual override requires an explicit warning and is recorded only in local session state; the override does not change scan status.

### FR-011 — Uncertain detections

High-confidence events meeting validated policy thresholds are automatically handled. Low-confidence events require review.

**Acceptance:** user can Skip, Allow, or Defer an uncertain event; default proposed behavior is to hold playback at its start until resolved; corrections persist locally and can be re-evaluated when model versions change.

### FR-012 — Skip playback mode

When a filtered event is reached, the player seeks to the end boundary plus configured post-event padding, respecting seek/keyframe behavior.

**Acceptance:** no repeated skip loops; short adjacent events are handled; user can undo/rewind; playback position is synchronized with audio and subtitles within test tolerance.

### FR-013 — Future filtering modes

The architecture must allow Black Screen + Mute and Blur without binding the policy engine to one media backend.

**Acceptance:** interface contracts are documented; actual modes are not advertised as available until implemented and tested.

### FR-014 — Timeline export/import

CLI and SDK can export/import a versioned JSON timeline linked to an asset identity and analysis provenance.

**Acceptance:** schema validation is automated; unsupported major versions are rejected clearly; minor compatible extensions are handled according to schema policy.

### FR-015 — Privacy and telemetry

All media processing is local. Telemetry is disabled by default. Any future diagnostic opt-in is explicit and must exclude media content, frames, subtitles, transcripts, file names, and file paths.

**Acceptance:** automated network tests confirm no media upload; telemetry is not initialized before opt-in; privacy documentation lists all network destinations.

### FR-016 — Package distribution

Provide a lightweight Windows installer and a full offline package with the application, approved native dependencies, and approved CPU model package(s). GPU acceleration may be a separate optional package.

**Acceptance:** offline package can install and analyze without downloading runtime models; all distributed binaries and model files have verified checksums and license notices.

## 6. Non-functional requirements

### Privacy

Media and content-derived data stay on device. No cloud inference. Logs must redact paths and avoid transcript/frame content.

### Reliability

Long scans must support cancellation and recoverable checkpoints. A failed model load must degrade gracefully or disable the affected analysis modality; it must not silently label content as safe.

### Performance

Fast/Balanced/High Accuracy modes expose the speed/coverage trade-off. Exact throughput targets must be established by benchmarks on declared reference devices before release. GPU must remain optional.

### Accuracy and transparency

Per-category precision, recall, F1, false-skip rate, missed-event rate, and boundary error must be reported on a held-out, lawfully sourced test set. No “100% accurate” or universal “clean movie” claims.

### Accessibility/localization

All UI strings must be localizable. Initial UI languages: English, Arabic (RTL), French. Controls need keyboard access, readable contrast, and screen-reader labels where supported.

### Maintainability

The player, filtering engine, inference providers, media backend, and persistence must be separated behind interfaces.

### Portability

Core filtering and timeline logic must not depend on Avalonia or Windows-only APIs. Windows is first; Linux/macOS are subsequent targets after parity testing.

## 7. UX requirements

- First-run wizard explains local processing and asks the user to choose Family or Custom profile.
- Scan UI shows modality progress separately: video, audio, subtitles.
- Results view lists timestamps, category, confidence band, and review state without explicit thumbnails by default.
- Any preview of detected content is blurred by default and is locally processed.
- During playback, a clear indicator shows when filtering is active, paused, or operating under a one-time frontier override.
- Provide a simple “undo last skip” or rewind affordance.

## 8. Initial release acceptance gates

A Windows MVP is not ready merely because it plays a file. It must pass:

1. Engine-selection proof of concept and native dependency audit.
2. Offline installation and CPU-only analysis tests.
3. Playback/seek/subtitle/audio sync tests across the declared format matrix.
4. Safe frontier and uncertain-event review tests.
5. Per-category model evaluation report with dataset provenance and limitations.
6. License review for every bundled library, binary, model, and dataset.
7. Privacy/network inspection.
8. Crash recovery and long-file tests.
9. Accessibility and localization smoke tests for English, Arabic RTL, and French.
10. Reproducible GitHub Actions build and signed/checksummed release artifacts (signing approach to be chosen).

## 9. Success metrics

- Successful installation and launch rate on declared supported Windows versions.
- Percentage of scans completed/resumed without data loss.
- Per-category detection metrics and false-skip rate on held-out tests.
- Median analysis throughput on declared CPU/GPU reference hardware.
- Number of unsupported or incorrectly handled subtitle/audio tracks.
- Number of user corrections per category (an internal product-quality signal, never uploaded by default).
- Contributor participation and issue resolution, without compromising privacy or quality.

## 10. Out of scope / future discovery

Streaming platforms, Android implementation, cloud inference, OCR subtitles, post-censored video export, and other platform SDKs are out of MVP scope.
