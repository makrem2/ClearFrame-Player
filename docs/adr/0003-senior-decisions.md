# ADR-0003 — Senior decisions taken 2026-12-16 (owner may overrule)
Owner instruction: take technical decisions without asking. Recorded here.
1. Frontier override: ONE occurrence (not per-session). Safety promise wins.
2. Persistence: raw SQLite confirmed (ADR-0002 stands).
3. SDK libraries: LGPL-3.0-or-later target, app GPL-3.0-or-later; counsel
   check before first public release. No AGPL model (NudeNet/EraX) bundled
   by default — it would force AGPL on the whole combined work.
4. Visual model path: bake-off NotSoSafety/Freepik/NSFWJS/Falconsai on a
   lawful held-out set; no weights bundled until license+dataset gates pass.
5. Kissing: zero-shot SigLIP2 prompt scoring + temporal smoothing, measured.
6. Dialogue: whisper.cpp (MIT) + text classifier; lexicon is not detection.
7. Playback engine: still evidence-gated on Windows protocol (ADR-0001).
