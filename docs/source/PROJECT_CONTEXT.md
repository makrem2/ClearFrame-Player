# Project Context — ClearFrame (working name)

**Document status:** Approved product direction; implementation choices marked as provisional require experiments.  
**Last updated:** 2026-12-16  
**Owner:** Project founder (GitHub organization slug and maintainer identity not yet assigned).

## 1. Executive summary

ClearFrame is an open-source, local-first video player and reusable content-filtering ecosystem. It is intended to help users choose which categories of content to skip or conceal while watching local media. The project consists of:

1. A cross-platform desktop player, beginning with Windows.
2. A reusable filtering engine exposed as a .NET SDK.
3. A CLI for scanning media and exporting timelines.
4. A versioned, language-neutral JSON timeline contract.

The application analyzes video frames/sequences, audio, and text subtitles locally. It creates a timeline of detected events. The player applies the user's filter profile during playback without modifying the source file.

## 2. Product vision

Make user-controlled content filtering available as a free, open-source, privacy-respecting capability for local video libraries, while also making the detection engine reusable by other developers.

The product is for everyone, with particular attention to family viewing. It is not positioned as a religious product, a parental-surveillance product, or a substitute for a parent's judgment.

## 3. Working name and identity

- Working name: **ClearFrame**.
- Name status: provisional only.
- Trademark, domain, repository namespace, package namespace, and broader brand clearance: not completed.
- Avoid purchasing or publishing permanent branded assets until clearance is complete.
- Repository organization: public GitHub Organization; name to be selected later.

## 4. Product shape

### 4.1 Desktop Player

A local media player with playback controls, subtitle/audio track selection, local library, filter profiles, scan status, event review, and playback history.

### 4.2 Filtering Engine

A UI-independent engine responsible for media inspection, modality analysis, event classification, timeline generation, policy evaluation, and model/provider orchestration.

### 4.3 SDK

A .NET SDK for applications that want to invoke scans, inspect events, apply filtering policies, or consume timelines without embedding the ClearFrame desktop UI.

### 4.4 CLI

A command-line tool for scanning a file, reviewing metadata, validating a timeline, and exporting versioned JSON. The CLI must use the same engine and policy components as the desktop app.

### 4.5 Timeline interchange format

A versioned JSON contract with integer media timestamps, asset identity, analysis provenance, event categories, confidence, review state, and evidence modalities. It must not contain extracted explicit frames or subtitle/audio content by default.

## 5. Approved product decisions

| ID | Decision | Status |
|---|---|---|
| P-01 | Player and reusable filtering engine are both core products | Accepted |
| P-02 | Audience is everyone, with family use emphasized | Accepted |
| P-03 | Categories: Nudity, Sex, Kissing, Suggestive | Accepted |
| P-04 | Add separate Sexual Dialogue filter | Accepted |
| P-05 | Skip, Black Screen + Mute, and Blur are product modes | Accepted; staged delivery |
| P-06 | Confirmed events are handled automatically; uncertain events require review | Accepted |
| P-07 | Initial scan then background analysis with safe-frontier protection | Accepted |
| P-08 | All AI media analysis is local; no cloud analysis | Accepted |
| P-09 | Lightweight installer and full offline package | Accepted |
| P-10 | CPU operation is mandatory; GPU acceleration is optional | Accepted |
| P-11 | Analyze video, audio, and text subtitles | Accepted; model quality is a release gate |
| P-12 | Local library and direct open-file workflows | Accepted |
| P-13 | User can review and correct analysis | Accepted |
| P-14 | Project code license: GPL-3.0-or-later | Accepted; per-component compatibility review required |
| P-15 | Localization architecture supports multiple languages; initial UI/audio languages include English, Arabic, French | Accepted |
| P-16 | Donations and sponsorships may fund project work | Accepted |
| P-17 | Community contributions accepted; founder retains final merge authority | Accepted |
| P-18 | Windows 11 primary; Windows 10 22H2 best-effort | Accepted |
| P-19 | Avalonia + C# | Accepted direction |
| P-20 | Benchmark LibVLCSharp and libmpv before final engine choice | Accepted |
| P-21 | Allow one-time manual override of the analysis frontier after warning | Accepted |
| P-22 | Initial pre-analysis window is five minutes, then background scan | Accepted; actual coverage gate is defined by quality mode |
| P-23 | Subtitle OCR is future work; text-based tracks are in MVP | Accepted |
| P-24 | SDK is .NET first; other language bindings may follow | Accepted |
| P-25 | DCO sign-off for contributions | Accepted |
| P-26 | Telemetry off by default; diagnostics only by explicit opt-in | Accepted |

## 6. Initial technical direction

- UI: Avalonia UI.
- Language: C#.
- Runtime: .NET 10 LTS initially, unless the proof of concept identifies a dependency blocker. .NET 10 is listed by Microsoft as LTS and supported through November 2028. See [Microsoft .NET support](https://learn.microsoft.com/dotnet/core/releases-and-support).
- Media engine: unselected. Compare LibVLCSharp and libmpv using the evaluation matrix.
- Media probing/extraction: FFmpeg/FFprobe, with exact binary builds and configuration audited before redistribution.
- AI runtime: ONNX Runtime with an `IInferenceProvider` abstraction. CPU is the guaranteed baseline; GPU providers are optional and capability-detected.
- AI research/training: Python and PyTorch. Python must not be a required end-user dependency.
- Persistence: SQLite.
- Tests: xUnit for .NET plus Python/model evaluation tooling.
- CI: GitHub Actions.

## 7. Supported platforms strategy

### Initial target

- Windows 11 24H2 x64: primary target.
- Windows 11 22H2 x64: compatibility target where practical.
- Windows 10 22H2 x64: best-effort compatibility, not equal support commitment.
- ARM64: investigate after x64 Windows MVP.

Avalonia's current platform matrix distinguishes fully supported and best-effort tiers. Its published matrix lists Windows 11 24H2 x64/ARM64 as Tier 1, Windows 11 22H2 and Windows 10 22H2 x64 as Tier 2. This is an upstream framework support statement, not a guarantee for ClearFrame. Check the current [Avalonia supported platforms](https://docs.avaloniaui.net/docs/supported-platforms) before every release.

### Future targets

- Linux and macOS after the Windows v1 architecture and player engine are stable.
- Android is a future feasibility study. Do not assume that desktop media-engine packaging, AI performance, or native UI constraints transfer directly to Android.

## 8. Filtering categories

- **Nudity:** nudity or partial nudity as defined in `FILTERING_POLICY.md`.
- **Sex:** sexual activity and sexually intimate scenes.
- **Kissing:** kissing on the lips; ordinary cheek kisses are not included by default.
- **Suggestive:** clearly sexualized or sexually suggestive visual context, not ordinary affection, beachwear, or neutral dancing by default.
- **Sexual Dialogue:** explicit sexual dialogue and clearly sexual innuendo. Ordinary romance and emotional dialogue are not included.

Users control each category independently. No model score should be presented as certainty.

## 9. Playback policy

- Initial pre-analysis target: first five minutes, with scan depth governed by Fast/Balanced/High Accuracy settings.
- Playback begins only when the configured pre-analysis coverage has completed.
- Analysis continues ahead of the playhead.
- The **Safe Playback Frontier** is the end of the contiguous media interval that has satisfied the selected analysis coverage policy.
- Playback must pause at the frontier if the analyzer has not advanced far enough.
- A user may override the frontier once for the current playback session after a clear warning. The override must not be confused with an analyzed/clean result.
- A low-confidence event requires user review. Proposed safe default: pause/hold at the event boundary until the user chooses Skip, Allow, or Defer. This precise UX should be validated in usability testing.

## 10. Scope boundaries

### MVP

- Windows x64 desktop app.
- Open local file and local library.
- Core playback and track controls.
- Pre-scan + background analysis + Safe Playback Frontier.
- Video, audio, and text subtitle evidence pipeline, subject to per-modality model release gates.
- Five filtering categories.
- Skip mode.
- Event review/edit/allow/skip.
- SQLite persistence and cache invalidation.
- CLI and stable initial JSON timeline schema.
- CPU inference; optional GPU provider where supported and tested.
- Lightweight installer and offline package, if dependency/model license checks pass.

### Later releases

- Black Screen + Mute.
- Blur mode.
- OCR for image-based subtitles (e.g. bitmap subtitle formats) after privacy, accuracy, and performance evaluation.
- Linux and macOS desktop builds.
- Additional audio languages.
- Additional SDK bindings.
- Android feasibility study.

## 11. Non-goals

- Streaming-service integration (Netflix, Prime Video, etc.) in the current roadmap.
- Cloud-based media analysis.
- Editing, re-encoding, or permanently censoring the original video file.
- Downloading movies or subtitles from unauthorized sources.
- Guaranteeing 100% detection or claiming a film is universally “clean.”
- Collecting explicit media frames or user media to improve models without separate lawful, informed, opt-in processes.

## 12. Key principles

1. Local-first privacy.
2. User control over categories and thresholds.
3. Conservative behavior around unknown or unreviewed content.
4. No modification of original media.
5. Engine/UI separation.
6. Versioned and language-neutral timeline contract.
7. Reproducible model evaluation and transparent limitations.
8. License provenance for code, native binaries, weights, and datasets.
9. Windows first, cross-platform by design but validated per platform.
10. No unsupported claims about accuracy, supported codecs, or device performance.

## 13. Open decisions for implementation discovery

These are intentionally not guessed in the specification:

- Winning playback engine after proof of concept.
- Final model architecture and exact model weights.
- Dataset selection and licensing provenance.
- Per-category quality thresholds and boundary tolerance.
- Exact CPU/GPU provider matrix and model quantization variants.
- Exact codec/container compatibility matrix after native-binary tests.
- Asset fingerprint algorithm and cache invalidation details.
- Opt-in telemetry transport/provider, if any.
- Organization/repository slug and final brand clearance.
