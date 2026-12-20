// Local inference: NotSoSafety nano (explicit/suggestive) + SigLIP2 kissing
// detector (same model/prompts/thresholds as desktop). All local.
ort.env.logLevel = 'error'; // silence harmless CPU-vendor warning in chrome://extensions
ort.env.wasm.wasmPaths = chrome.runtime.getURL('lib/');
ort.env.wasm.numThreads = Math.min(4, navigator.hardwareConcurrency || 1);
let sessionPromise = null, kissPromise = null;
function session() {
  if (!sessionPromise) {
    sessionPromise = ort.InferenceSession.create(
      chrome.runtime.getURL('models/notsosafety-nano.onnx'),
      { executionProviders: ['wasm'] })
      .catch(e => { sessionPromise = null; throw e; });
  }
  return sessionPromise;
}
function kissSession() {
  if (!kissPromise) {
    kissPromise = (async () => {
      const prompts = await (await fetch(chrome.runtime.getURL('models/kissing-prompts.json'))).json();
      const s = await ort.InferenceSession.create(
        chrome.runtime.getURL('models/siglip2-vision-q4.onnx'),
        { executionProviders: ['wasm'] });
      return { s, prompts };
    })().catch(e => { kissPromise = null; throw e; });
  }
  return kissPromise;
}
async function kissMargin(input) {
  const { s, prompts } = await kissSession();
  const out = await s.run({ pixel_values: new ort.Tensor('float32', input, [1, 3, 256, 256]) });
  const pooled = out.pooler_output.data;
  let norm = 0; for (let i = 0; i < 768; i++) norm += pooled[i] * pooled[i];
  norm = Math.sqrt(norm);
  if (!norm || !isFinite(norm)) return -1;
  const cos = p => { let d = 0; for (let i = 0; i < 768; i++) d += pooled[i] / norm * p[i]; return d; };
  const positive = Math.max(...prompts.positive.map(cos));
  const negative = Math.max(...prompts.negative.map(cos));
  return positive >= 0.08 ? positive - negative : -1;
}
let inferBusy = false;
// SigLIP2 in WASM takes ~3s/frame on a modest CPU (measured 2026-12-20),
// NotSoSafety ~0.2s. Awaiting the kiss score before answering delayed the
// explicit blur/skip by seconds -- the scene showed meanwhile. So the kiss
// detector runs in the background on the latest frame and its last result
// (with the video time it belongs to) rides along with the fast response.
let kissBusy = false, lastKiss = null, lastKissTime = null, lastKissSource = null, kissError = null, kissErrorAt = 0;
function startKiss(input, frameTime, sourceId) {
  if (kissBusy) return;
  if (kissError && Date.now() - kissErrorAt < 30000) return; // missing model: retry rarely, not per frame
  kissBusy = true;
  kissMargin(input.slice())
    .then(v => { lastKiss = v; lastKissTime = frameTime; lastKissSource = sourceId; kissError = null; })
    .catch(() => { kissError = 'kissing model missing (copy siglip2-vision-q4.onnx)'; kissErrorAt = Date.now(); })
    .finally(() => { kissBusy = false; });
}
chrome.runtime.onMessage.addListener((msg, sender, sendResponse) => {
  if (msg.type !== 'cf-infer') return;
  if (inferBusy) { sendResponse({ busy: true }); return; }
  inferBusy = true;
  (async () => {
    try {
      const s = await session();
      const rgb = Uint8ClampedArray.from(atob(msg.rgb64), ch => ch.charCodeAt(0));
      const n = 256 * 256, input = new Float32Array(3 * n);
      for (let i = 0; i < n; i++)
        for (let c = 0; c < 3; c++)
          input[c * n + i] = rgb[i * 4 + c] / 127.5 - 1;
      const feeds = {};
      feeds[s.inputNames[0]] = new ort.Tensor('float32', input, [1, 3, 256, 256]);
      const out = await s.run(feeds);
      const scores = Array.from(out[s.outputNames[0]].data);
      if (msg.wantKiss) startKiss(input, msg.frameTime, msg.sourceId);
      sendResponse({ explicit: scores[0], suggestive: scores[2],
        kiss: lastKiss, kissTime: lastKissTime, kissSource: lastKissSource, kissError,
        kissPending: kissBusy && lastKiss === null });
    } catch (e) {
      sendResponse({ error: 'model: ' + String(e && e.message || e) });
    } finally { inferBusy = false; }
  })();
  return true;
});
