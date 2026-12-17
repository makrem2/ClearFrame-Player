# Senior Code Review — Phase 0 code (2026-12-16)

Scope: all Phase 0 source (Domain, Media.Abstractions, Analysis, Application,
CLI, both spikes, tests). Findings are actual defects in this code, verified
by reading + regression tests, not hypotheticals. Status: **Fixed** (with
regression test unless noted) or **Deferred** (with reason).

## Critical (fixed)
1. **Failed seek silently disabled all later filtering.** Coordinator set
   `_seekInFlightTo` before `SeekAsync`; on exception it stayed set and every
   later position was ignored as a "stale echo" while playback continued.
   Fixed: clear in-flight state on failure, rethrow. Regression test.
2. **Frontier override was a seek-anywhere pass.** Granting an override at
   5:00 authorized playing at 50:00. Fixed: a >10 s forward jump past the
   frontier resets the override (normal crossing still works). Regression test.
3. **ffprobe stderr deadlock.** CLI redirected stderr but never read it; a
   chatty/corrupt file filling the pipe buffer would hang the probe forever.
   Fixed by moving inspection to `ClearFrame.Infrastructure.FfprobeMediaInspector`:
   concurrent stdout/stderr drain, `--` before path (option-injection),
   cancellation kills the child, robust JSON parsing.
4. **Timeline validator crashed on untrusted JSON.** Wrong-typed fields
   (`fingerprint: 42`, `events: [42]`) threw instead of returning errors, and
   forbidden-field checks were case-sensitive (`"Transcript"` bypassed).
   Fixed; regression tests.

## High (fixed)
5. `ActionTaken` raised inside the coordinator semaphore: a handler calling
   back into the coordinator deadlocked. Now raised after release. Test.
6. Undo-skip was instantly re-skipped (and broke entirely once the seek
   landed, because it depended on in-flight state). Now one-time suppression
   of that interval only; frontier/review still apply. Test.
7. Frontier computation was O(segments^2) with LINQ allocations per cursor
   step. Replaced with merged-interval intersection, O(n log n). The blocker
   message also named the modality missing at the *start* point, not the
   stall point. Both fixed; tests incl. 1,800-segment exactness.
8. Every position tick re-merged/re-sorted all events and rescanned for
   review events. Coordinator now caches merged intervals + review
   candidates per immutable events snapshot; hot-path `Decide` overload.
9. CLI surfaced stack traces for missing/corrupt files and unsupported
   subtitle formats. Now one actionable line, exit 1.
10. libmpv spike `Command()` called native code with a null handle when
    libmpv was missing (process crash). Guarded; dispose is idempotent.
11. LibVLC spike crashed on missing native LibVLC, disposed `Media` right
    after assigning it to the player (native race), could seek to a negative
    time, and could NRE listing tracks. All guarded; Media kept alive.
12. Playback port could not express track listing or backend errors, so the
    spikes bypassed it — the exact leak ports exist to prevent. Added
    `Tracks` and `PlaybackFailed` to `IPlaybackEngine`.
13. Subtitle files assumed UTF-8; legacy Arabic/French encodings produced
    replacement characters. Added `SubtitleTextDecoder` (BOM/UTF-16/strict
    UTF-8/Latin-1 fallback) and ASS duplicate-`Format`-field crash fix.
14. Domain validation was decorative: `DetectedEvent.Validate()` was never
    called, negative padding shrank intervals, `FromSeconds(NaN)` produced
    garbage. All enforced in the planner/timestamp. Tests.
15. Override gate was not thread-safe (granted on UI thread, read on backend
    threads). Locked.

## Medium (deferred, with reason)
- No Desktop/SDK/persistence/scan-orchestrator yet: Phase 0 scope, but the
  architecture is unproven where it matters most (native surface, SQLite
  checkpoints, model pipeline). Do not mistake clean Domain code for a
  validated product architecture.
- Spikes do native init on the UI thread and have no MVVM: acceptable for
  probes, must not be copied into the Desktop app.
- libmpv render-API wiring does not exist yet; black/blur are unproven for
  both engines. Windows protocol remains the gate.
- Subtitle parser materializes all cues + text in memory. Fine for typical
  tracks; a streaming parser is needed before scanning many tracks.
- Timeline validator allows unknown fields (minor-version extensibility)
  while the schema proposal says `additionalProperties: false`. Resolve in
  the schema decision; privacy-wise, unknown fields must never carry content.
- If analysis never catches up, one override still lets the user watch the
  remainder unanalysed. That is the documented one-occurrence semantics;
  whether it needs a time bound is a product decision (audit C-01), not
  something to invent in code.
- Coordinator cache requires immutable event snapshots; documented on the
  class. A future session object should own this instead of parameters.
- No structured logging yet; CLI/inspector deliberately avoid logging paths
  or ffprobe stderr (may contain paths).

## Low
- No SPDX headers in source files (LICENSE + notices exist).
- `MediaTimestamp - TimeSpan` clamps at zero silently; documented behavior,
  callers currently rely on it for pre-padding.
- CA1001 suppressed in spikes (Window owns disposables, disposed on Closed).

## Architecture / SOLID assessment
Domain has no outward dependencies; ports/adapters are real (fake-engine
tests prove it); SkipPlanner/Frontier are pure and testable; coordinator has
one job. Weak spots: validation bolted onto records rather than enforced by
construction; static planner classes will need to become instances if
per-profile policy grows; CLI host previously contained infrastructure logic
(now extracted). No pattern is present for decoration; equally, Repository/
EF, pipeline, and MVVM are absent because their phases have not started.

## Verification (actual commands, this VM)
- `dotnet build ClearFrame.slnx` — succeeded, 0 warnings, 0 errors.
- `dotnet run --project tests/ClearFrame.UnitTests` — 37 passed, 0 failed
  (was 21; +16 review regression tests).
- `dotnet list ClearFrame.slnx package --vulnerable --include-transitive`
  — no vulnerable packages in any project.
- CLI probe/subtitles/bench re-run on synthetic fixtures; missing-file probe
  exits 1 with one error line.
- Not run: GUI/native playback, Windows, concurrency stress, fuzzing.
