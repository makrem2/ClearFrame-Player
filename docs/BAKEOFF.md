# Candidate bake-off — how to run
1. Get candidate ONNX files (see docs/AI_MODEL_RESEARCH.md). Do not commit
   weights to git. Place under models/ and copy
   models/bakeoff.candidates.example.json to models/bakeoff.candidates.json,
   fixing paths. VERIFY each model's native label order against its model
   card first — wrong order silently produces garbage metrics.
2. Build a lawful held-out set: frames you have rights to use (your own
   recordings, licensed stock, synthetic), labeled per the filtering policy.
   Extract frames: ffmpeg -i clip.mp4 -vf fps=1 frames/%05d.png
   Then dataset/labels.csv, one line per frame:
     frames/00001.png,
     frames/00002.png,Nudity;Sex
     frames/00003.png,Suggestive
   Empty category list = clean frame. Include hard negatives (swimwear,
   medical, art, hugging) or precision numbers will flatter every model.
3. Run: clearframe bakeoff models/bakeoff.candidates.json dataset/
   Writes bakeoff-report.md/.json: best-F1 threshold per category,
   precision/recall/F1, FP (false skips) / FN (missed), mean+p95 ms/frame,
   plus the full threshold sweep in JSON.
4. Winning the bake-off does NOT approve a model. License + dataset
   provenance gates (AI_MODEL_RESEARCH.md) and counsel check still apply
   before bundling any weights in a release.
