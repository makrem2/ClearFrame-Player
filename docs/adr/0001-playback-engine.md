# ADR-0001: Playback engine — libmpv lead, LibVLCSharp fallback (PROPOSED)

Status: **Proposed** (2026-12-16). Not Accepted until the Windows decision
protocol in `docs/PLAYBACK_ENGINE_EVALUATION.md` is executed and recorded.

Context: P-20 requires benchmarking LibVLCSharp and libmpv before choosing.
Phase 0 compile-verified both routes on .NET 10 / Linux and inspected the
actual NuGet packages. LibVLCSharp.Avalonia 3.10.2 pins Avalonia 11.3.x;
libmpv has no official .NET/Avalonia binding or official Windows libmpv
package, but its render API fits overlay/blur and allows Avalonia 12.

Decision (provisional): spike libmpv first on Windows; keep the
`IPlaybackEngine` port so LibVLCSharp remains a drop-in fallback. Domain,
filtering, frontier and timeline code must not depend on either backend.

Consequences: we budget for native libmpv build/packaging ownership and a
per-file license audit; if the Windows protocol fails, we accept the
Avalonia 11.3 pin with LibVLCSharp for MVP and revisit at Avalonia 12 support.
