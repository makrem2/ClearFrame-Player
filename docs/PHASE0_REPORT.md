# Phase 0 Report (2026-12-16)

## Inspected
PROJECT_CONTEXT.md, PRD.md, SAD.md (the only documents provided; 8 named
documents were missing — see PHASE0_DOCUMENTATION_AUDIT.md). Workspace had no
ClearFrame repository, no .NET SDK, no libvlc/libmpv; FFmpeg/ffprobe 8.1.2
(GPL build) present on Linux x64 headless. .NET SDK 10.0.405 was installed
locally for verification (not part of the deliverable).

## Implemented
- `ClearFrame.Domain`: integer-microsecond timestamps, categories, filter
  profiles, Safe Playback Frontier (provisional != safe; failed modality
  blocks and is named), one-occurrence override gate, skip planning with
  interval merging/padding/clamping, review-hold (incl. Defer), timeline
  validator (rejects content fields and unsupported major versions).
- `ClearFrame.Media.Abstractions`: `IPlaybackEngine` port with capability
  flags (blur/black are capabilities, not promises).
- `ClearFrame.Analysis`: SRT/VTT/ASS/SSA parsers; image-based formats
  rejected explicitly. Cue text is in-memory only.
- `ClearFrame.Application`: PlaybackCoordinator (serialized position
  handling, seek de-duplication against stale position echoes, undo-skip).
- `ClearFrame.Cli`: `probe` (ffprobe, argument list, no shell),
  `validate-timeline`, `subtitles`, `bench`.
- Spikes: LibVLCSharp.Avalonia 3.10.2 on Avalonia 11.3.23 (VideoView,
  track listing, seek, black-overlay probe); libmpv hand-written P/Invoke
  on Avalonia 12.2.2 with OpenGL host placeholder (render-API wiring is the
  next Windows step, not claimed done).
- Docs: documentation audit (12 contradictions/ambiguities with
  recommendations), playback evaluation + Windows decision protocol,
  ADR-0001 (Proposed), timeline schema proposal, third-party inventory,
  README/CONTRIBUTING/SECURITY/PRIVACY/CODE_OF_CONDUCT, GPL-3.0 LICENSE,
  GitHub Actions CI (Windows+Ubuntu; not yet run — no remote).

## Patterns used and why
Ports & adapters (playback/media), strategy-ready filtering modes,
MVVM-ready UI separation (spikes are code-only probes), pipeline-ready
analysis boundary. No repository/EF layer yet: persistence design choice
(C-06) is deliberately left to an ADR instead of being baked in.

## Verified here (actual runs)
- `dotnet build ClearFrame.slnx`: succeeded, 0 warnings, 0 errors
  (nullable + recommended analyzers, warnings as errors).
- Unit tests: **21 passed, 0 failed** (xUnit v3, Microsoft Testing
  Platform runner; classic vstest testhost could not connect in this VM).
- CLI probe on generated synthetic clip: 12.000 s, h264 320x180 24 fps,
  2 AAC tracks (eng/fra). Timeline sample validates. SRT sample: 2 cues.
- Domain micro-benchmarks on this VM only: merge 2,000 events 1.36 ms;
  frontier compute 0.01 ms; parse 10,000 SRT cues 34.46 ms. These are NOT
  playback or AI benchmarks.

## NOT run / not claimed
GUI playback on any OS; Windows anything; native libvlc/libmpv playback,
seek accuracy, subtitle rendering, overlay/blur, CPU/RAM during playback;
AI models (none exist); SQLite/EF persistence; installer; CI on GitHub;
license compliance of any redistributed native binary.

## Provisional recommendation
Lead the Windows spike with libmpv (render API fits black/blur + overlays,
no Avalonia 11.3 pin), LibVLCSharp as fallback. Final selection only after
the Windows protocol in PLAYBACK_ENGINE_EVALUATION.md. See ADR-0001.

## Next steps (in order)
1. Founder decisions: C-01 override scope, C-07 SDK license, C-06 EF vs raw
   SQLite; provide the 8 missing documents (esp. Filtering Policy).
2. Windows spike protocol for both engines; accept/reject ADR-0001.
3. Persistence + scan orchestrator skeleton with checkpoints.
4. Model/dataset strategy and evaluation protocol (no weights before
   license + labeling policy exist).
