// ClearFrame extension service worker: owns the offscreen inference document.
let creating = null;
async function ensureOffscreen() {
  const has = await chrome.offscreen.hasDocument().catch(() => false);
  if (has) return;
  if (!creating) {
    creating = chrome.offscreen.createDocument({
      url: 'offscreen.html',
      reasons: ['WORKERS'],
      justification: 'Run the local video-filtering model (ONNX Runtime Web).'
    }).finally(() => { creating = null; });
  }
  await creating;
}
chrome.runtime.onMessage.addListener((msg, sender, sendResponse) => {
  if (msg.type === 'cf-frame') {
    ensureOffscreen()
      .then(() => chrome.runtime.sendMessage({ type: 'cf-infer', rgb64: msg.rgb64, wantKiss: msg.wantKiss, frameTime: msg.frameTime, sourceId: msg.sourceId })
        .catch(() => new Promise(r => setTimeout(r, 400))
          .then(() => chrome.runtime.sendMessage({ type: 'cf-infer', rgb64: msg.rgb64, wantKiss: msg.wantKiss, frameTime: msg.frameTime, sourceId: msg.sourceId }))))
      .then(sendResponse)
      .catch(e => sendResponse({ error: String(e && e.message || e) }));
    return true;
  }
});
