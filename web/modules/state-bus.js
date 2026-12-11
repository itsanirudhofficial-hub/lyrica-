(() => {
  const el = (id) => document.getElementById(id);
  const listeners = new Map();
  const modules = new Map();

  const state = {
    track: { HasTrack: false, IsPlaying: false, PositionSec: 0, DurationSec: 0 },
    lyrics: { Status: "idle", Lines: [], OffsetMs: 0 },
    overlay: { Visible: true, ClickThrough: false, FontSize: 20, Opacity: 0.88, ShowNextLine: true },
    modules: { EdgeLighting: true, KineticClock: true, AutoMix: true },
    autoMix: { Enabled: true, Style: "dj_bend", FadeSeconds: 5.0, TrimSilence: true, TempoBend: true },
    autoMixStatus: { phase: "idle", nextTitle: "", nextArtist: "", nextArtworkUrl: "", progress: 0, remainingSec: 0 },
    activeLineIndex: -1
  };

  let anchorPosSec = 0;
  let anchorPerfMs = performance.now();
  let lastArtUrl = "";

  const meterTarget = { l: 0, r: 0, e: 0, b: 0 };
  const meterSmooth = { l: 0, r: 0, e: 0, b: 0 };
  let lastMeterAt = 0;

  function on(eventName, fn) {
    if (!listeners.has(eventName)) listeners.set(eventName, []);
    listeners.get(eventName).push(fn);
  }

  function emit(eventName, data) {
    const list = listeners.get(eventName);
    if (!list) return;
    for (const fn of list) {
      try { fn(data); } catch (err) { console.warn("[YtmApp]", eventName, err); }
    }
  }

  function registerModule(name, mod) {
    modules.set(name, mod);
    try {
      if (mod && typeof mod.init === "function") mod.init(YtmApp);
    } catch (err) {
      console.warn(`[YtmApp] Module "${name}" failed init:`, err);
    }
  }

  function getLivePosSec() {
    const t = state.track;
    if (!t || !t.HasTrack) return 0;
    let p = anchorPosSec;
    const rate = (t.PlaybackRate && t.PlaybackRate > 0.25 && t.PlaybackRate < 4.0) ? t.PlaybackRate : 1.0;
    if (t.IsPlaying) p += ((performance.now() - anchorPerfMs) / 1000.0) * rate;
    if (t.DurationSec > 0 && p > t.DurationSec) p = t.DurationSec;
    return Math.max(0, p);
  }

  function sanitizeArtworkUrl(url) {
    if (typeof url !== "string") return "";
    const trimmed = url.trim();
    if (/^https?:\/\//i.test(trimmed) || /^data:image\//i.test(trimmed)) {
      return trimmed;
    }
    return "";
  }

  function applySnapshot(snap) {
    if (!snap) return;
    Object.assign(state, snap);
    anchorPosSec = snap.track ? (snap.track.PositionSec || 0) : 0;
    anchorPerfMs = performance.now();

    const t = state.track || {};
    const safeArt = sanitizeArtworkUrl(t.ArtworkUrl || "");
    if (state.track) state.track.ArtworkUrl = safeArt;
    if (safeArt !== lastArtUrl) {
      lastArtUrl = safeArt;
      emit("artworkChanged", lastArtUrl);
    }
    emit("snapshot", state);
  }

  function connectEvents() {
    const es = new EventSource("/api/events");
    es.addEventListener("state", (ev) => {
      try { applySnapshot(JSON.parse(ev.data)); } catch {}
    });
    es.addEventListener("meter", (ev) => {
      try {
        const m = JSON.parse(ev.data);
        meterTarget.l = m.l || 0;
        meterTarget.r = m.r || 0;
        meterTarget.e = m.e || 0;
        meterTarget.b = Math.max(meterTarget.b * 0.6, m.b || 0);
        lastMeterAt = performance.now();
      } catch {}
    });
    es.onerror = () => {
      es.close();
      setTimeout(connectEvents, 1500);
    };
  }

  async function fetchInitial() {
    try {
      const r = await fetch("/api/state");
      if (r.ok) applySnapshot(await r.json());
    } catch {}
  }

  async function sendControl(action, value = 0) {
    try {
      await fetch("/api/control", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ action, value })
      });
    } catch {}
  }

  async function seekBy(deltaSec) {
    const t = state.track;
    if (!t || !t.HasTrack) return;
    const dur = t.DurationSec || 0;
    let target = Math.max(0, getLivePosSec() + deltaSec);
    if (dur > 0) target = Math.min(dur, target);
    anchorPosSec = target;
    anchorPerfMs = performance.now();
    await sendControl("seek", target);
  }

  async function adjustOffset(offsetMs, relative) {
    try {
      const r = await fetch("/api/lyrics/offset", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ offsetMs, relative })
      });
      if (r.ok) {
        const d = await r.json();
        if (state.lyrics) state.lyrics.OffsetMs = d.offsetMs;
        emit("offsetChanged", d.offsetMs);
      }
    } catch {}
  }

  async function snapFirstLine() {
    try {
      const r = await fetch("/api/lyrics/snap", { method: "POST" });
      if (r.ok) {
        const d = await r.json();
        if (state.lyrics) state.lyrics.OffsetMs = d.offsetMs;
        emit("offsetChanged", d.offsetMs);
      }
    } catch {}
  }

  function findActiveLine(lines, posMs) {
    let lo = 0, hi = lines.length - 1, best = -1;
    while (lo <= hi) {
      const mid = (lo + hi) >> 1;
      if (lines[mid].TimeMs <= posMs) {
        best = mid;
        lo = mid + 1;
      } else {
        hi = mid - 1;
      }
    }
    return best;
  }

  function buildLineWordTimings(line) {
    if (line.Words && line.Words.length > 0) {
      return line.Words
        .map((w) => ({ text: w.Text.trim(), timeMs: w.TimeMs }))
        .filter((w) => w.text.length > 0);
    }
    const rawTokens = (line.Text || "").trim().split(/\s+/).filter(Boolean);
    if (rawTokens.length === 0) return [];
    const startMs = line.TimeMs;
    const rawSpan = Math.max(600, (line.EndTimeMs || startMs + 3000) - startMs);
    const activeSpan = Math.min(rawSpan * 0.88, Math.max(950, Math.min(5400, rawTokens.length * 420)));
    const weights = rawTokens.map((t) => {
      const base = Math.max(1.5, Math.min(8, t.replace(/[^\w]/g, "").length || 2));
      const pause = /[,;?!.]$/.test(t) ? 1.8 : 0;
      return base + pause;
    });
    const totalW = weights.reduce((a, b) => a + b, 0) || 1;
    let acc = 0;
    return rawTokens.map((text, idx) => {
      const timeMs = startMs + (acc / totalW) * activeSpan;
      acc += weights[idx];
      return { text, timeMs };
    });
  }

  function setDefaultPalette() {
    document.documentElement.style.setProperty("--c1", "#fa243c");
    document.documentElement.style.setProperty("--c2", "#4f46e5");
    document.documentElement.style.setProperty("--c3", "#0ea5e9");
  }

  function extractAmbientPalette(img, isAlbumKinetic) {
    try {
      const canvas = el("paletteCanvas");
      const ctx = canvas.getContext("2d");
      ctx.drawImage(img, 0, 0, 32, 32);
      const data = ctx.getImageData(0, 0, 32, 32).data;
      const buckets = [];
      for (let i = 0; i < data.length; i += 16) {
        const r = data[i], g = data[i + 1], b = data[i + 2];
        const max = Math.max(r, g, b), min = Math.min(r, g, b);
        const sat = max === 0 ? 0 : (max - min) / max;
        const lum = (r + g + b) / 3;
        if (lum > 28 && lum < 235) {
          buckets.push({ r, g, b, score: sat * 2 + (lum > 70 && lum < 190 ? 1 : 0.2) });
        }
      }
      buckets.sort((a, b) => b.score - a.score);
      if (buckets.length >= 3) {
        const c1 = buckets[0];
        const c2 = buckets[Math.floor(buckets.length * 0.35)] || buckets[1];
        const c3 = buckets[Math.floor(buckets.length * 0.7)] || buckets[2];
        document.documentElement.style.setProperty("--c1", `rgb(${c1.r},${c1.g},${c1.b})`);
        document.documentElement.style.setProperty("--c2", `rgb(${c2.r},${c2.g},${c2.b})`);
        document.documentElement.style.setProperty("--c3", `rgb(${c3.r},${c3.g},${c3.b})`);
        if (isAlbumKinetic) {
          const ks = el("kineticStage");
          const bright = `rgb(${Math.min(255, c1.r + 45)},${Math.min(255, c1.g + 45)},${Math.min(255, c1.b + 45)})`;
          ks.style.setProperty("--k-primary", bright);
          ks.style.setProperty("--k-glow", `rgb(${c1.r},${c1.g},${c1.b})`);
          ks.style.setProperty("--k-heart", `rgb(${c1.r},${c1.g},${c1.b})`);
          ks.style.setProperty("--k-soft", `rgba(${c1.r},${c1.g},${c1.b},0.48)`);
          ks.style.setProperty("--k-soft-far", `rgba(${c1.r},${c1.g},${c1.b},0.16)`);
          ks.style.setProperty("--k-pill-bg", `linear-gradient(135deg, rgb(${c1.r},${c1.g},${c1.b}), rgb(${c2.r},${c2.g},${c2.b}))`);
          ks.style.setProperty("--k-pill-text", "#0a0a0c");
          ks.style.setProperty("--k-on-primary", "#0a0a0c");
        }
      }
    } catch {
      setDefaultPalette();
    }
  }

  function formatTime(sec) {
    if (!isFinite(sec) || sec < 0) return "0:00";
    const s = Math.floor(sec);
    const m = Math.floor(s / 60);
    const rem = s % 60;
    return m + ":" + (rem < 10 ? "0" : "") + rem;
  }

  function escapeHtml(str) {
    return String(str)
      .replace(/&/g, "&amp;")
      .replace(/</g, "&lt;")
      .replace(/>/g, "&gt;")
      .replace(/"/g, "&quot;");
  }

  const isLiteGpu = (() => {
    try {
      if (new URLSearchParams(location.search).get("lite") === "1") return true;
      if (navigator.deviceMemory && navigator.deviceMemory <= 4) return true;
      if (navigator.hardwareConcurrency && navigator.hardwareConcurrency <= 4) return true;
    } catch {}
    return false;
  })();

  let lastTickRenderAt = 0;

  function tickLoop() {
    if (document.hidden) {
      setTimeout(() => requestAnimationFrame(tickLoop), 420);
      return;
    }

    const now = performance.now();
    const isPlaying = !!(state.track && state.track.HasTrack && state.track.IsPlaying);
    const minInterval = isPlaying ? (isLiteGpu ? 33 : 0) : 160;
    if (minInterval > 0 && now - lastTickRenderAt < minInterval) {
      setTimeout(() => requestAnimationFrame(tickLoop), Math.max(8, minInterval - (now - lastTickRenderAt)));
      return;
    }
    lastTickRenderAt = now;

    if (now - lastMeterAt > 260) {
      meterTarget.l *= 0.85;
      meterTarget.r *= 0.85;
      meterTarget.e *= 0.85;
      meterTarget.b *= 0.8;
    }
    const atk = 0.48;
    const rel = 0.16;
    meterSmooth.l += (meterTarget.l - meterSmooth.l) * (meterTarget.l > meterSmooth.l ? atk : rel);
    meterSmooth.r += (meterTarget.r - meterSmooth.r) * (meterTarget.r > meterSmooth.r ? atk : rel);
    meterSmooth.e += (meterTarget.e - meterSmooth.e) * (meterTarget.e > meterSmooth.e ? atk : rel);
    meterSmooth.b += (meterTarget.b - meterSmooth.b) * (meterTarget.b > meterSmooth.b ? 0.58 : 0.22);

    emit("frame", {
      posSec: getLivePosSec(),
      durSec: (state.track && state.track.DurationSec) || 0,
      meter: meterSmooth
    });
    requestAnimationFrame(tickLoop);
  }

  const YtmApp = {
    el,
    state,
    isLiteGpu,
    meterTarget,
    meterSmooth,
    on,
    emit,
    registerModule,
    getLivePosSec,
    sendControl,
    seekBy,
    adjustOffset,
    snapFirstLine,
    findActiveLine,
    buildLineWordTimings,
    setDefaultPalette,
    extractAmbientPalette,
    formatTime,
    escapeHtml,
    boostBeat(v = 0.55) { meterTarget.b = Math.max(meterTarget.b, v); },
    start() {
      if (isLiteGpu && document.body) document.body.classList.add("lite-gpu");
      fetchInitial();
      connectEvents();
      requestAnimationFrame(tickLoop);
    }
  };

  window.YtmApp = YtmApp;
})();
