# Changelog
## 0.1.0 — unreleased (development)
- Phase 0: domain core, frontier, skip planner, subtitle parsers, CLI, playback spikes.
- Phase 1: SQLite persistence, fingerprint, resumable scan orchestrator, SDK facade.
- Phase 2: FFmpeg extraction pipeline, fusion, modality analyzers.
- Phase 3: ONNX Runtime provider, model manifest/license/hash gate, evaluation harness.
- Phase 4: libmpv/LibVLC adapters, Avalonia MVVM desktop shell (en/fr/ar).
- Phase 5: CI hardening, privacy audit, installer/publish scripts.
- Not included: trained models, Windows-validated playback, signed installer.

## Unreleased additions (2026-12-16, second round)
- Candidate bake-off harness + example config; NotSoSafety nano smoke-tested
  locally on synthetic clean frames (0 false positives at 0.1, ~55 ms/frame
  mean on the dev VM; weights not bundled, license/dataset gate still open).
- Cross-window event merging; subtitle track selection by language (ar/en/fr).
- Whisper.cpp ASR adapter + transcribing dialogue classifier (typed failure
  when binary/model missing; transcript never persisted).
- Desktop seek slider + time display.
- Filtering policy draft, Windows validation pack, ADR-0003 senior decisions.
