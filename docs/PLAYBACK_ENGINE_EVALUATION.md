# Playback Engine Evaluation — Phase 0 (2026-12-16)

## Evidence levels (read this first)

- **VERIFIED here** (Linux x64 headless VM, .NET SDK 10.0.405): both spikes
  *compile* against net10.0; package versions/dependencies below were read
  from the actual NuGet packages; ffprobe probing and domain logic run.
- **NOT RUN**: any GUI playback, on any OS. No Windows machine, no display,
  no native libvlc/libmpv in this VM. Seek accuracy, subtitle rendering,
  overlay compositing, memory and CPU during playback are **unmeasured**.
  Anyone claiming numbers for those from this phase would be inventing them.
- The final engine is therefore **not selected**. This document gives a
  provisional lead and the exact Windows test protocol that decides it.

## Measured / inspected facts

| Fact | LibVLCSharp route | libmpv route |
|---|---|---|
| Avalonia integration | Official `LibVLCSharp.Avalonia` 3.10.2 (VideoView) | No official binding; community bindings exist but were not audited/adopted |
| Avalonia version forced | **11.3.x** — 3.10.2 nuspec depends on Avalonia 11.3.13, targets net8.0/netstandard2.0 (usable from net10, but pins the UI framework a major version behind) | Avalonia **12.2.2** compiles with our own P/Invoke + `OpenGlControlBase` host (spike in this repo) |
| Native Windows binaries | `VideoLAN.LibVLC.Windows` NuGet (3.0.24 current) — turnkey packaging | mpv publishes no official standalone libmpv package; community builds must be audited/pinned or built ourselves |
| License (wrapper) | LGPL-2.1-or-later (nuspec) | Our P/Invoke code is ours (GPL-3.0-or-later with the app); client-API headers are ISC |
| License (native) | LibVLC LGPL-2.1-or-later, but the Windows plugin set must be audited file-by-file (some plugins wrap GPL components) before redistribution | libmpv is GPL-2.0-or-later by default; LGPL-2.1-or-later only in `-Dgpl=false` builds, and bundled FFmpeg flags matter equally. Since ClearFrame is GPL-3.0-or-later, a GPL libmpv is *compatible*, but the exact build's terms + corresponding-source duties must be recorded |
| Rendering model | Native child surface (VideoView); Avalonia overlay compositing over it ("airspace") is the key unknown for Black Screen and UI overlays | Render API draws into a host OpenGL framebuffer → overlays composite natively; blur via mpv video filters is plausible but unproven here |
| Frame access for blur | Memory callbacks exist but cost the hardware path | Render API gives the composited picture, not raw planes; filter-based blur avoids frame readback |
| Seek / tracks / subtitles | Mature API (spike lists audio/subtitle tracks, seeks) | Mature property/command API; exact-seek and track selection are first-class |
| Ownership cost | Low: maintained by VideoLAN; risk = Avalonia 11 pin + plugin audit | High: we own P/Invoke, render loop, native builds, updates |

## Provisional recommendation (not a final selection)

**Lead with libmpv for the Windows spike, keep LibVLCSharp as the fallback.**
Reasoning: the two features that differentiate ClearFrame — reliable
black/blur concealment and UI compositing over video — map naturally onto
mpv's render API + video filters, and it does not pin Avalonia to 11.3.
The price is native-binary ownership, which is real and must be budgeted.
If the Windows spike shows render-API integration or native packaging is
fragile, LibVLCSharp is the lower-risk MVP engine and Skip-only mode does
not need blur. This reverses the "popular = suitable" default deliberately,
and it is reversible until the protocol below passes.

## Windows decision protocol (must pass before ADR-0001 is Accepted)

Run both spikes on Windows 11 x64 with the synthetic fixture plus a lawful
test matrix (MP4/MKV/AVI/MOV/WEBM; VFR clip; multi-audio; embedded
SRT/ASS + external SRT; 2 h file). Record, per engine:
1. Cold start to first frame; seek error (requested vs actual position, ms)
   over 50 seeks incl. into/across filtered intervals; no skip loops.
2. Subtitle/audio track switching correctness and sync after skip.
3. Black overlay actually covering video (screenshot evidence); blur
   feasibility + GPU/CPU cost; mute latency.
4. CPU %, RAM, dropped frames at 1080p/4K, hardware decode on/off.
5. Packaging: installer size, native file inventory + license per file,
   clean-VM install, offline run.
6. Failure modes: corrupt file, missing codec, device removal, sleep/resume.

Gate: an engine that fails 1–3 or cannot be redistributed with a clean
license inventory is out, regardless of popularity or benchmarks.
