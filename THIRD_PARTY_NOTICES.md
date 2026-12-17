# Third-Party Notices (inventory — not a compliance claim)

The Windows installer bundles libmpv, FFmpeg/ffprobe and two model files
beside the executable; none of those binaries or weights are in this
repository. Their rows below say so explicitly.

| Component | Version used/inspected | License | Notes |
|---|---|---|---|
| .NET runtime/SDK | 10.0.405 SDK | MIT | LTS to 14 Nov 2028 |
| Avalonia | 11.3.23 (LibVLC spike), 12.2.2 (libmpv spike) | MIT | Version split is a spike finding, see evaluation doc |
| LibVLCSharp / LibVLCSharp.Avalonia | 3.10.2 | LGPL-2.1-or-later | Native LibVLC not bundled in this repo |
| VideoLAN.LibVLC.Windows | 3.0.24 (inspected, not bundled) | LGPL-2.1-or-later (package) | Plugin-by-plugin audit required before redistribution |
| libmpv | shinchiro mpv-winbuild-cmake `mpv-dev-x86_64` build, fetched by `scripts/get-libmpv.ps1`, bundled in the installer only | GPL (that build) | Playback engine embedded in the Desktop app |
| FFmpeg/FFprobe | Gyan build installed via winget, copied beside the exe by `scripts/build-installer.ps1`, bundled in the installer only | GPL build (check `ffmpeg -L` on the exact binaries shipped) | Frame/subtitle extraction; record the exact version and build flags for each release |
| NotSoSafety vision nano | ONNX weights fetched by `scripts/get-model.ps1`, bundled in the installer only | Apache-2.0 (weights) | Nudity/sexual/suggestive detection. Training-data provenance clarification requested from the publisher on 17 Dec 2026; reply pending |
| SigLIP2 base patch16-256 | Quantized ONNX vision tower fetched by `scripts/get-kissing-model.ps1`, bundled in the installer only | Apache-2.0 | Zero-shot kissing detection; text prompts precomputed in `models/kissing-prompts.json` |
| xUnit v3 | 4.0.4 | Apache-2.0 | Tests only |
| Microsoft.Data.Sqlite | 10.0.16 | MIT | Persistence (bundles SQLite, public domain) |
| Microsoft.ML.OnnxRuntime | 1.32.0 | MIT | AI inference (CPU) |
| LibVLCSharp | 3.10.2 | LGPL-2.1-or-later | Playback fallback adapter |
| Avalonia / Avalonia.Desktop | 12.2.2 | MIT | Desktop UI |
| Tmds.DBus.Protocol | 0.95.2 | MIT | Pinned in LibVLC spike to override a vulnerable transitive 0.90.3 (GHSA-xrw6-gwf8-vvr9) |

Dependency vulnerability audit 2026-12-16: `dotnet list ClearFrame.slnx package --vulnerable --include-transitive` — no vulnerable packages in any project.

No model weights, datasets, or media are included in this repository; the
installer bundles the model and native binaries listed above. The synthetic
test clip is generated with FFmpeg lavfi test sources. Full GPL compliance
is **not** claimed until every distributed component and build
configuration is audited.
