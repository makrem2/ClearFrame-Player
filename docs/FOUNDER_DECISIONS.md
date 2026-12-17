# Founder Decisions — prepared 2026-12-16, awaiting owner
Each has a recommendation so approval is one word. Until decided, the
implemented default stands.

1. Override scope: one occurrence (implemented) vs once per session (docs).
   Recommendation: one occurrence. A session-wide bypass silently unprotects
   the rest of the film, which contradicts the product promise.
2. SDK license: GPL-3.0 (app) encumbers every SDK integrator.
   Recommendation: app GPL-3.0-or-later; Domain/Application/SDK libraries
   LGPL-3.0-or-later so other players can embed the engine. Needs counsel
   check before first public release.
3. Persistence: raw SQLite implemented (ADR-0002).
   Recommendation: confirm raw SQLite; revisit only if schema grows.
4. Playback engine: libmpv lead, LibVLC fallback (ADR-0001).
   Recommendation: decide only after the Windows protocol runs on real
   hardware; do not decide on paper.
5. Filtering policy + labeling thresholds: missing document, blocks dataset
   and model work. Recommendation: owner approves category definitions and
   borderline examples before any dataset is collected.
6. Code signing: paid certificate vs free OSS signing (audit C-12).
   Recommendation: defer until first public installer; unsigned dev builds
   are fine for contributors.

# What remains, ranked by product value
A. Model path (biggest blocker): research licensed pretrained models/datasets
   per category (license incl. commercial use, CPU cost, ONNX export),
   shortlist with evidence; then labeling policy; then evaluation on held-out
   data. No model = no protection, regardless of app polish.
B. Windows validation pack: scripts + checklist the owner runs on Windows
   (both engines: seek accuracy, black overlay, CPU/RAM, packaging), results
   feed ADR-0001. I prepare it; only the owner can execute it.
C. Product completeness: seek bar, track menus, review dialog, library view,
   scan progress wiring Desktop<->SDK, settings persistence.
D. Release path: GitHub repo + CI actually running, native binary inventory,
   installer build, signing decision, trademark check.
