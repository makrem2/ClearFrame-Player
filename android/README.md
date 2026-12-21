# ClearFrame Android (phone, Android Box, Android TV)

One APK for all three. Hide ONLY nudity, sex and kissing; keep everything else.
All analysis local (ONNX Runtime Android, NNAPI when available, CPU fallback).
Open a local video file or play a stream URL inside ClearFrame; scenes are
hidden + muted, then skipped (+30s repeat for long scenes, kiss jump anchored
to measured kiss time). Status badge always shows ON/OFF + scores.
Cannot filter inside Netflix/YouTube/other apps (DRM/platform limit).

Build: GitHub Actions workflow `Android APK` produces `app-debug.apk` artifact.
Models are fetched in CI, not committed. Developed by Makrem Jebali.
