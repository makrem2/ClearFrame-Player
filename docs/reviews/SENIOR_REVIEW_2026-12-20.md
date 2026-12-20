# Senior Engineering Code Review - 2026-12-20

Scope: desktop player, core libraries, Chrome extension, licensing/scripts.
Baseline: build 0 warnings, 83/83 tests. After fixes: 0 warnings, 87/87
(4 new regression tests in tests/ClearFrame.UnitTests/Review20261220Tests.cs).

## Critical - fixed
1. Desktop frontier auto-resume deadlock: resume was evaluated only on
   position events, which stop while paused. Resume now also evaluated in
   scan-progress callback. (Program.cs)
2. Scan failure bricked playback (frontier pause forever) and corrupt cache
   bricked a movie permanently. Now: scan failure plays unfiltered with loud
   status; cache write is atomic (tmp+move); corrupt cache is deleted and
   rescanned; cache-hit intervals publish before progress releases playback.
3. Skip-seek landed beyond scanned frontier. Now clamped to FrontierLimit.
4. Evaluation harness inflated TP (matched-prediction mutation before label
   check) corrupting accuracy evidence. Fixed + regression test.
5. Extension blind window: 4s unanalysed/unblurred after every skip. Now
   blur+mute held until a frame scores clean; re-analysis after 600ms.
6. GPL corresponding-source gap: SOURCE_OFFER.md added and shipped by
   build-installer.ps1. Exact bundled FFmpeg/libmpv versions still to record
   at release time (owner machine builds the installer).

## High - fixed
- Opening a second file: generation guard + scan cancellation; stale
  intervals cleared; previous scan cannot overwrite current movie state.
- ONNX sessions constructed on UI thread: scanner now built via Task.Run.
- Frontier override was a seek-anywhere pass: bounded to granted+120s.
- Fusion silently dropped categories with missing/NaN thresholds
  (false-clean): now throws. Regression tests added.
- FFmpeg protocol injection via crafted path: -protocol_whitelist file on
  all extractor invocations.
- Disabled category could confirm skips via `strong` (desktop + extension):
  strong now computed only from enabled categories.
- NaN model scores silently treated clean: desktop throws (fail-open loud),
  extension reports OFF invalid scores.
- Extension: minimum_chrome_version 116; ORT MIT licence file added.

## Medium/Low - fixed
- Category checkboxes now sync with persisted state and save on change.
- Fullscreen exit no longer resurrects hidden banner.
- SigLIP2 session leak on prompt-parse failure: disposed in catch.

## Verified, not fixed this round (recorded, owner may schedule)
- libmpv/LibVLC dispose/concurrency hardening (native handle races) - needs
  Windows testing; desktop uses libmpv embedded path tested by owner.
- SqliteScanStore dispose/resurrect, scan-job stuck Scanning on store
  failure, coordinator dispose race.
- Unpinned download scripts (get-libmpv/model latest, no SHA-256 check);
  installer bundles PATH FFmpeg and does not clean publish dir.
- Extension: only largest video filtered; single inference slot across
  tabs; dialogue lexicon inert on custom subtitle renderers; <all_urls>
  footprint; frame transport cost on low-end machines.
- Architecture: Analysis->Application layering inversion, SDK leaks object
  graph, fat IScanStore, SetVideoVisibility LSP violation. Real but not
  user-facing; refactor only with a feature that needs it.
- Performance: per-frame Merge O(n^2 log n) + UI posts in desktop scanner;
  786KB float[] per frame. Works at 1fps; optimize before raising fps.

## Commands run
dotnet build ClearFrame.slnx        -> 0 warnings, 0 errors
dotnet run --project tests/ClearFrame.UnitTests -> 87/87 passed
node --check extension/content.js extension/offscreen.js -> OK
