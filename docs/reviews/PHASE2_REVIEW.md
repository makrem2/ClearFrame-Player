# Phase 2 Review — Analysis Pipeline
Implemented: sampling plans per quality, FFmpeg frame/audio/subtitle
extractors (real runs on synthetic clip), classifier ports, per-category
fusion thresholds, video/audio/subtitle analyzers behind IModalityAnalyzer.
Tests 45 -> 51.
Critical/High found and fixed:
- FFmpeg failure yielded zero frames and the window was marked Complete
  (false-clean). Extractors now check exit code and throw; analyzers reject
  zero-frame/zero-segment windows. Corrupt-file regression test.
- showinfo timestamp channel dropped timestamps under pressure (DropOldest),
  silently misaligning frames. Replaced with fps-filter resampling:
  deterministic presentation timestamps, VFR-safe by construction.
- Frames were squashed to square, distorting classifier input. Now
  aspect-preserving scale + pad.
- Subtitle analyzer re-extracted the whole track for every 60s window
  (O(windows x track)). Cached per asset fingerprint.
Deferred: events spanning window boundaries are split at boundaries (fusion
is per-window); audio dialogue granularity is the 5s segment; subtitle
analyzer uses first text track only (track/language selection is Phase 4 UI).
