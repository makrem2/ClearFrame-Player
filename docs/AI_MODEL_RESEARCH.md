# AI Model / Dataset Research — 2026-12-16
Requirement: official models must permit local use + redistribution incl.
commercial use, with dataset provenance. A model-card license tag alone is
not proof: base-model and dataset licenses travel with the weights.

## Visual frame classification (Nudity / Sex / Suggestive)
| Candidate | License evidence | Fit | Verdict |
|---|---|---|---|
| NotSoSafety nano/small (SigLIP2/ConvNeXt, ONNX, Apache-2.0) | Weights Apache-2.0; 28 labels incl. sexual/act, sexual/suggestive; nano 10.2MB fp16, ~15ms CPU claimed | Best category fit; explicit+suggestive in one model | EVALUATE FIRST. Risks: preview (Dec 2026), training data includes unlicensed drawn art and OpenRAIL synthetic — fails our strict dataset gate until publisher clarifies |
| Freepik nsfw_image_detector (EVA-02 448px, MIT) | MIT weights; neutral/low/medium/high severity; 100k synthetically labeled images | Severity maps to suggestive->explicit gradient | EVALUATE. Risks: synthetic-label quality, dataset license unstated, 448px ViT heavy for CPU at 1-2fps |
| Falconsai nsfw_image_detection (ViT-B 224, Apache-2.0) | Apache-2.0 card, no LICENSE file; ~80k proprietary undisclosed dataset; binary normal/nsfw | Simple, popular | BASELINE ONLY. Binary output cannot separate nudity/sex/suggestive; provenance opaque |
| AdamCodd vit-base-nsfw-detector (ViT-B 384, Apache-2.0) | Apache-2.0 card; ~25k undisclosed images; binary SFW/NSFW; ONNX available | Baseline | BASELINE ONLY, same limits |
| NSFWJS (MobileNetV2, MIT, 2.6MB) | MIT code+weights; classes Drawing/Hentai/Neutral/Porn/Sexy; trained on scraped data (nsfw_data_scraper) | Tiny, fast, Sexy~suggestive, Porn~sex | EVALUATE as Fast-quality tier. Dataset provenance is scraped web content — legal risk remains |
| Yahoo open_nsfw (ResNet50-1by2, BSD-2) | BSD-2 weights, 2016, pornographic-only scope, ONNX conversions exist | Old but clean license | FALLBACK baseline; accuracy dated |
| deepghs anime_rating (MIT) | MIT; safe/r15/r18 for illustration | Anime/drawing coverage photo models miss | ADD as second opinion for animated content |

## Nudity localization (boxes for Blur mode)
- NudeNet 320n/640m: AGPL-3.0 weights (YOLOv8 base). Usable only if the whole
  combined work ships under AGPL-3.0 — conflicts with the LGPL SDK plan.
  Decision needed before adoption; do not bundle by default.
- EraX-NSFW: card claims Apache-2.0 but it is YOLO11-based; Ultralytics
  states AGPL covers models produced by its training code. Treat the Apache
  claim as invalid until EraX proves a commercial Ultralytics license.
  Same trap applies to every YOLO-derived detector.

## Kissing
No licensed off-the-shelf model found. Options:
1. Zero-shot SigLIP2 (Apache-2.0 backbone) prompt scoring + temporal
   smoothing, evaluated on owner-labeled clips. No training data risk.
2. Train temporal classifier: Kinetics annotations are CC BY 4.0 but the
   videos are YouTube content under upstream terms — training-use legality
   needs counsel; redistribution of clips is out.
Research detectors (Hollywood kissing F1 0.95) have no usable weights/license.

## Sexual dialogue (subtitles + audio, ar/en/fr)
- ASR: Whisper weights MIT; whisper.cpp MIT, CPU-viable (small = 466MiB,
  ~852MB RAM). Arabic works (MSA strongest; Maghrebi dialect undocumented —
  must measure on Tunisian speech). large-v3 better for Arabic, heavier.
- Text scoring: fine-tune XLM-RoBERTa-base (MIT, ar/en/fr) or
  Multilingual-MiniLM (MIT) on owner-labeled subtitle lines. Off-the-shelf
  toxicity classifiers are the wrong label (toxicity != sexual dialogue).
- Until then the lexicon baseline remains a pipeline test, not detection.

## Datasets for training our own
Most public NSFW datasets are CC-BY-NC, research-only, or scraped without
rights — all fail the commercial gate. Lawful paths: synthetic generation
with permissive generators, licensed stock, owner-collected/labeled clips
with documented consent/rights, and label-only releases (e.g. NotSoSafety
annotations Apache-2.0, images not redistributed).

## Recommended next step: candidate bake-off
1. Owner approves filtering-policy category definitions (blocks labeling).
2. Build a held-out evaluation set from lawful sources only (owner-labeled).
3. Run NotSoSafety nano/small, Freepik, NSFWJS, Falconsai through the
   existing evaluation harness; measure per-category precision/recall/F1,
   false skips, CPU ms/frame on reference hardware.
4. Pick winner(s); request dataset-license clarification from publisher;
   counsel check before bundling weights in a release.
