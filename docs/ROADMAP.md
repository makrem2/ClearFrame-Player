# ClearFrame Roadmap (working proposal — ROADMAP.md was not in the provided package)

- Phase 0: PoC, domain core, playback spikes. DONE + reviewed.
- Phase 1: Persistence (SQLite), asset fingerprint, scan orchestrator with
  checkpoints/resume/cancel, SDK facade. Then senior code review.
- Phase 2: Media analysis pipeline (FFmpeg frame/audio/subtitle extraction,
  sampling plans, evidence fusion, event building) wired to checkpoints.
  Then review.
- Phase 3: AI inference layer (ONNX Runtime CPU provider, model manifest +
  license/hash gate, classifier ports, evaluation harness). No model weights
  until licensing + labeling policy exist. Then review.
- Phase 4: Desktop app (Avalonia MVVM, localization en/fr/ar) + playback
  backend adapters (libmpv lead, LibVLC fallback) behind IPlaybackEngine.
  Then review.
- Phase 5: Release engineering (CI, SBOM/license inventory, installer
  scripts, privacy audit, user docs). Then final whole-system review.

Not achievable in this environment and never claimed: Windows GUI/native
playback validation, trained AI models or accuracy, signed installer,
store submission. Those remain gated on Windows hardware, lawful datasets,
labeling policy, and founder decisions (SDK license, override scope).
