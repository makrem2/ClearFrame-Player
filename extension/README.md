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
1. Put both model files in `extension/models/`:
   `notsosafety-nano.onnx` and `siglip2-vision-q4.onnx`
   (copy from the desktop project `models/local/`, or run
   `scripts/get-model.ps1` and `scripts/get-kissing-model.ps1`).
2. Chrome -> `chrome://extensions` -> enable Developer mode ->
   Load unpacked -> select this `extension` folder.
3. Open a site with a normal HTML5 video and play it. Badge bottom-left
   must say "ClearFrame: ON - filtering (...)".
