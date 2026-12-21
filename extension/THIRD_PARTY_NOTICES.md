# Third-Party Notices — ClearFrame Chrome Extension 0.2.3

This zip bundles the components below. ClearFrame itself is licensed
under GPL-3.0-or-later; see LICENSE in this folder.

| Component | Version | License | Notes |
|---|---|---|---|
| ONNX Runtime Web (`lib/`) | 1.23.0 | MIT | License text in `lib/ORT-LICENSE.txt` |
| NotSoSafety vision nano (`models/notsosafety-nano.onnx`) | nano | Apache-2.0 | Nudity/sexual/suggestive detection. Redistribution permission confirmed in writing by the publisher (NotSoCompany) on 21 Dec 2026. License text in `APACHE-2.0.txt` |
| SigLIP2 base patch16-256, quantized vision tower (`models/siglip2-vision-q4.onnx`) | q4 ONNX | Apache-2.0 | Zero-shot kissing detection; text prompts precomputed in `models/kissing-prompts.json`. License text in `APACHE-2.0.txt` |

All analysis runs locally in the browser; no video frames leave the machine.
