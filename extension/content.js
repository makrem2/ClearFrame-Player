// ClearFrame content script: find videos, sample frames, blur + skip bad scenes.
// Status badge always visible (never silent): ON / OFF + reason.
(() => {
  const DEFAULTS = { enabled: true, nudity: true, sex: true, kissing: true, suggestive: true, dialogue: true };
  let cfg = { ...DEFAULTS };
  chrome.storage.sync.get(DEFAULTS, v => { cfg = v; });
  chrome.storage.onChanged.addListener(() => chrome.storage.sync.get(DEFAULTS, v => { cfg = v; }));

  const badge = document.createElement('div');
  badge.style.cssText = 'position:fixed;left:10px;bottom:10px;z-index:2147483647;background:rgba(10,12,20,.92);color:#ffb020;font:12px system-ui;padding:6px 10px;border-radius:8px;pointer-events:none';
  badge.textContent = 'ClearFrame: starting…';
  const attach = () => { if (document.body && !badge.isConnected && (window === window.top || document.querySelector('video'))) document.body.appendChild(badge); };
  attach(); setInterval(attach, 2000);
  const say = t => { badge.textContent = 'ClearFrame: ' + t; };

  const canvas = document.createElement('canvas');
  canvas.width = canvas.height = 256;
  const ctx = canvas.getContext('2d', { willReadFrequently: true });
  let busy = false, hits = 0, skipUntil = 0, blurredVideo = null, actedKissTime = null;
  const pageId = Math.random().toString(36).slice(2);
  // Identify the video element, not its src: MSE/HLS players can change
  // currentSrc mid-playback, which would orphan every kiss result.
  const videoIds = new WeakMap(); let nextVideoId = 1;
  const sourceId = video => {
    if (!videoIds.has(video)) videoIds.set(video, nextVideoId++);
    return pageId + '|' + videoIds.get(video);
  };

  const EXPLICIT = ['fuck','bitch','pussy','cock','dick','whore','slut','sexe','putain','salope','nique','bite','chatte'];
  function dialogueHit(video) {
    if (!cfg.dialogue) return false;
    for (const track of video.textTracks || []) {
      for (const cue of track.activeCues || []) {
        const text = (cue.text || '').toLowerCase();
        if (EXPLICIT.some(w => new RegExp('\\b' + w).test(text))) return true;
      }
    }
    return false;
  }

  function blur(video) {
    if (!video.dataset.cfBlurred) {
      video.dataset.cfWasMuted = video.muted ? '1' : '';
      video.dataset.cfPrevFilter = video.style.filter || '';
    }
    video.style.filter = 'blur(40px)';
    video.muted = true;
    video.dataset.cfBlurred = '1';
    blurredVideo = video;
  }
  function restore(video) {
    if (!video || !video.dataset.cfBlurred) return;
    video.style.filter = video.dataset.cfPrevFilter || '';
    video.muted = video.dataset.cfWasMuted === '1';
    delete video.dataset.cfBlurred;
    delete video.dataset.cfWasMuted;
    delete video.dataset.cfPrevFilter;
    if (blurredVideo === video) blurredVideo = null;
  }
  function act(video, reason) {
    blur(video);
    // Only seek in a finite (VOD) timeline; a live/unknown duration has
    // nowhere safe to jump to, so blur+mute holds and tick re-checks.
    if (isFinite(video.duration) && video.duration > 0) {
      const target = Math.min(video.duration, video.currentTime + 15);
      if (target > video.currentTime + 1) video.currentTime = target;
    }
    // No blind window: keep blur+mute, re-analyse almost immediately;
    // blur lifts only when a later frame scores clean (see tick).
    skipUntil = Date.now() + 600;
    say('skipped ' + reason + ' scene');
  }

  async function tick() {
    if (busy) return;
    const videos = [...document.querySelectorAll('video')]
      .filter(v => v.videoWidth > 0 && !v.paused && !v.ended);
    if (!cfg.enabled) { restore(blurredVideo); say('OFF (disabled in popup)'); return; }
    if (!videos.length) {
      // A paused blurred scene stays blurred (it was flagged), but say so
      // instead of pretending to wait; a vanished video is restored.
      if (blurredVideo && blurredVideo.isConnected && blurredVideo.paused) {
        say('ON — blurred scene held (video paused)');
      } else {
        restore(blurredVideo);
        say('ON — waiting for a playing video');
      }
      return;
    }
    const video = videos.sort((a, b) => b.videoWidth * b.videoHeight - a.videoWidth * a.videoHeight)[0];
    if (blurredVideo && blurredVideo !== video) restore(blurredVideo);
    if (Date.now() < skipUntil) return;
    if (dialogueHit(video)) { act(video, 'explicit dialogue'); return; }
    busy = true;
    try {
      ctx.drawImage(video, 0, 0, 256, 256);
      const data = ctx.getImageData(0, 0, 256, 256).data; // throws if CORS/DRM protected
      let bin = '';
      for (let i = 0; i < data.length; i += 8192) bin += String.fromCharCode.apply(null, data.subarray(i, i + 8192));
      const res = await chrome.runtime.sendMessage({ type: 'cf-frame', rgb64: btoa(bin), wantKiss: cfg.kissing, frameTime: video.currentTime, sourceId: sourceId(video) });
      if (res && res.busy) return; // inference still running, next tick retries
      if (!res || res.error) { restore(video); say('OFF — ' + (res ? res.error : 'no model response')); return; }
      if (!isFinite(res.explicit) || !isFinite(res.suggestive)) { restore(video); say('OFF — model returned invalid scores'); return; }
      // Realtime protection: blur on FIRST suspicious frame (no waiting for
      // confirmation while scene plays), skip when confirmed/strong.
      const explicitBad = (cfg.nudity || cfg.sex) && res.explicit >= 0.20;
      const suggestiveBad = cfg.suggestive && res.suggestive >= 0.35;
      // Kiss score arrives in the background (~seconds); it is only valid
      // for the video time it was measured at, and acted on once, so a
      // stale result cannot blur/skip a later clean scene repeatedly.
      // Window is 12s, not 6s: on a slower CPU the background kiss result
      // can legitimately arrive >6s after its frame, and a 6s window
      // would discard every result so kissing would never act at all.
      // Source-bound so a result from another tab/video cannot act here.
      const kissFresh = res.kissTime !== null && res.kissTime !== undefined
        && res.kissSource === sourceId(video)
        && video.currentTime >= res.kissTime - 1 && video.currentTime <= res.kissTime + 12;
      const kissBad = cfg.kissing && kissFresh && res.kiss !== null && res.kiss >= 0.02
        && actedKissTime !== res.kissTime;
      const kissProxyBad = cfg.kissing && res.kissError && res.suggestive >= 0.10;
      const bad = explicitBad || suggestiveBad || kissBad || kissProxyBad;
      const strong = ((cfg.nudity || cfg.sex) && res.explicit >= 0.30)
        || (cfg.suggestive && res.suggestive >= 0.45)
        || kissBad;
      if (bad) blur(video);
      hits = bad ? hits + 1 : 0;
      if (bad && (strong || hits >= 2)) {
        hits = 0;
        if (kissBad) actedKissTime = res.kissTime;
        act(video, kissBad ? 'kissing' : explicitBad ? 'explicit' : 'suggestive');
      } else if (!bad) {
        restore(video);
        // Kiss badge must not lie: -1 is the detector's 'no match'
        // sentinel (show 'kiss clean', not -1.000), and a score from
        // another video or long ago is 'checking', not a live score.
        const kissLabel = !cfg.kissing ? ''
          : res.kissError ? ', kiss OFF: ' + res.kissError + ' (proxy on)'
          : res.kiss === null || res.kiss === undefined ? ', kiss loading\u2026'
          : !kissFresh ? ', kiss checking\u2026'
          : res.kiss <= -0.5 ? ', kiss clean'
          : ', kiss ' + res.kiss.toFixed(3);
        say('ON — filtering (explicit ' + res.explicit.toFixed(2) + ', suggestive ' + res.suggestive.toFixed(2)
          + kissLabel + ')');
      } else {
        say('ON — blurred suspicious scene, verifying…');
      }
    } catch (e) {
      restore(blurredVideo);
      say('OFF — this site protects video frames (DRM/CORS), cannot analyse');
    } finally { busy = false; }
  }
  setInterval(tick, 350);
})();
