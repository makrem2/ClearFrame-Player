# ClearFrame Player

Developed by [Makrem Jebali](https://makremjebali.com/).

![ClearFrame Player](screenshot.png)


Open-source, local-first video player and reusable content-filtering engine.
Watch local files while automatically skipping content categories you choose
(Nudity, Sex, Kissing, Suggestive, Sexual Dialogue). All analysis runs
locally; the original file is never modified. License: GPL-3.0-or-later.

**Status: v0.1.0 MVP.** One-window Windows player (menus, fullscreen
auto-hide, loading screen with scan progress), Safe Playback Frontier
(playback and scrubbing never enter unscanned territory), scan cache,
drag-and-drop, resume position, and local skipping for nudity, sexual
content, kissing, suggestive content and sexual dialogue (subtitle text,
Arabic/French/English). Model weights are not in this repo; the Windows
installer bundles them (see `THIRD_PARTY_NOTICES.md`). Accuracy is tuned
on real-movie tests and not yet measured on a labelled benchmark — see
`docs/MVP_FINAL.md` for known limits. Roadmap: `docs/ROADMAP.md`.

## Download

Windows users: download **ClearFrame-Setup-0.1.0.exe** from the
[Releases](../../releases) page and run it. No .NET SDK or extra installs
needed.The installer is unsigned, so Windows SmartScreen may warn — choose "More info" then "Run anyway".

Developed by [Makrem Jebali](https://makremjebali.com/).

## Build & test (Windows / Linux / macOS, .NET 10 SDK)

```powershell
dotnet build ClearFrame.slnx
dotnet run --project tests/ClearFrame.UnitTests
dotnet run --project src/ClearFrame.Cli -- probe tests/fixtures/synthetic-12s.mp4
dotnet run --project src/ClearFrame.Cli -- bench
```

Spikes (GUI; need native LibVLC / libmpv respectively to actually play):
`spikes/ClearFrame.Spike.LibVlcAvalonia`, `spikes/ClearFrame.Spike.LibMpvAvalonia`.

## Layout

`Domain` (no dependencies) · `Media.Abstractions` (playback port) ·
`Analysis` (subtitles, pipeline, fusion) · `Application` (coordinator,
scan orchestrator) · `Infrastructure` (SQLite, FFmpeg, fingerprint) ·
`AI` (ONNX, manifest gate, evaluation) · `Media.LibMpv` / `Media.LibVlc`
(adapters) · `Presentation` (view models) · `Desktop` (Avalonia) ·
`Sdk` · `Cli` · `tests/` · `spikes/` · `docs/`
