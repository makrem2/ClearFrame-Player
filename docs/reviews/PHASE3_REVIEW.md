# Phase 3 Review — AI Inference Layer
Implemented: model manifest with license allowlist + SHA-256 verification
before native load, ONNX Runtime CPU provider (bounded threads, typed load
failure), video classifier adapter with explicit preprocessing, per-category
evaluation harness, lexicon dialogue baseline (explicitly not AI).
Tests 51 -> 61. No model weights exist; no accuracy is claimed.
Found and fixed in review:
- Manifest verified weight license but not dataset license/provenance.
  Both now mandatory and allowlisted.
- Package verifier could follow a symlinked model file outside the package.
  Resolved path must stay under the package root.
- Per-frame input array allocation (~1.7 MB at High Accuracy) -> ArrayPool.
- ONNX provider silently used the first input/output of multi-input models.
  Single-input enforced; output shape validated against manifest.
- Evaluation reported precision 1.0 for a model predicting nothing.
  Now 0.0 when labels exist.
Deferred: GPU execution providers (capability detection + parity tests),
ASR model, trained weights (blocked on labeling policy + lawful dataset),
quantization variants, model download/update channel.
