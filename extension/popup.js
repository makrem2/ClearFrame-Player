const KEYS = ['enabled','nudity','sex','kissing','suggestive','dialogue'];
chrome.storage.sync.get(Object.fromEntries(KEYS.map(k => [k, true])), v => {
  for (const k of KEYS) {
    const el = document.getElementById(k);
    el.checked = v[k];
    el.onchange = () => chrome.storage.sync.set({ [k]: el.checked });
  }
});
