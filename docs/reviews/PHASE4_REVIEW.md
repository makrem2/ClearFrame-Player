# Phase 4 Review — Desktop + Playback Adapters
Implemented: libmpv and LibVLC adapters behind IPlaybackEngine (conservative
capabilities, typed native-missing failures), Avalonia 12 MVVM desktop shell
(profile toggles, frontier banner, override warning flow, review queue,
en/fr/ar strings with RTL), headless-testable Presentation layer.
Tests 61 -> 70. GUI/native playback NOT run (no display/libmpv/Windows).
Found and fixed in review:
- LibVLC track list was read before media parsing (always empty). Now
  populated on ParsedChanged.
- libmpv track-list parsing threw on missing JSON fields. Defensive reads.
- All-categories-off profile reached pipeline validation as an exception.
  View model exposes ProfileValid for the UI to block scanning.
- File-open click handler could crash on unexpected exceptions. Guarded.
- Namespace collisions (ClearFrame.Media/Application vs LibVLC/Avalonia)
  resolved with aliases; Presentation kept Avalonia-free for testability.
Deferred: mpv render-context wiring into the OpenGL surface, black/blur
proof, seek bar/track menus/review dialog visuals, Arabic string review by
a native speaker, Windows run of any of this.
