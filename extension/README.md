# ClearFrame Chrome Extension (MVP)

Developed by [Makrem Jebali](https://makremjebali.com/).

Skips nudity, sexual content, kissing (SigLIP2 detector, suggestive proxy only if its model file is missing) and
explicit subtitle dialogue in web videos. All analysis runs locally in the
browser (ONNX Runtime Web + NotSoSafety nano, Apache-2.0); no frames leave
the machine. A status badge on the page always shows ON/OFF and why.

Limits (honest): sites that protect frames (Netflix/Disney+/Prime DRM,
YouTube cross-origin) cannot be analysed; the badge says so instead of
pretending. No scan-ahead like the desktop player: reaction is ~0.5-1s,
blur first, then skip +15s. The kissing detector runs in the
background (it is slower than the explicit model), so its score can lag
a few seconds; the badge shows it, "kiss clean", "kiss checking", or "kiss OFF" + reason.

## Install (developer mode)
Both model files are already included in `models/` in this zip.
See INSTALL.txt for the 2-minute steps: chrome://extensions ->
Developer mode ON -> Load unpacked -> select this folder.
