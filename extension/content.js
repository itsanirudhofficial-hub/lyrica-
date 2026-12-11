(() => {
  let boundVideo = null;
  let lastPushMs = 0;

  function getVideo() {
    const v = document.querySelector("video.html5-main-video") || document.querySelector("video");
    if (v && v !== boundVideo) {
      boundVideo = v;
      ["play", "pause", "seeked", "loadedmetadata", "durationchange", "timeupdate"].forEach((ev) => {
        v.addEventListener(ev, () => pushState(ev !== "timeupdate"), { passive: true });
      });
    }
    return v;
  }

  function extractMetadata() {
    let title = "";
    let artist = "";
    let album = "";
    let artworkUrl = "";

    const bar = document.querySelector("ytmusic-player-bar");
    if (bar) {
      const tEl = bar.querySelector(".title.ytmusic-player-bar");
      if (tEl && tEl.textContent) title = tEl.textContent.trim();
      const byEl = bar.querySelector(".byline.ytmusic-player-bar");
      if (byEl && byEl.textContent) {
        const parts = byEl.textContent.split(/[\u2022•]/).map((s) => s.trim()).filter(Boolean);
        if (parts.length > 0) artist = parts[0];
        if (parts.length > 1 && !/^\d/.test(parts[1]) && !/views|plays/i.test(parts[1])) album = parts[1];
      }
      const img = bar.querySelector("img.image.ytmusic-player-bar");
      if (img && img.src) artworkUrl = img.src;
    }

    if (navigator.mediaSession && navigator.mediaSession.metadata) {
      const m = navigator.mediaSession.metadata;
      if (!title && m.title) title = m.title.trim();
      if (!artist && m.artist) artist = m.artist.trim();
      if (!album && m.album) album = m.album.trim();
      if (m.artwork && m.artwork.length > 0) {
        const sorted = [...m.artwork].sort((a, b) => {
          const aw = parseInt((a.sizes || "0").split("x")[0], 10) || 0;
          const bw = parseInt((b.sizes || "0").split("x")[0], 10) || 0;
          return bw - aw;
        });
        if (sorted[0].src) artworkUrl = sorted[0].src;
      }
    }

    // Upgrade Googleusercontent thumbnail size for crisp full-screen background
    if (artworkUrl && artworkUrl.includes("googleusercontent.com")) {
      artworkUrl = artworkUrl.replace(/=w\d+-h\d+[^&]*/i, "=w544-h544-l90-rj");
    }

    let videoId = "";
    try {
      const url = new URL(location.href);
      videoId = url.searchParams.get("v") || "";
    } catch {}

    return { title, artist, album, artworkUrl, videoId };
  }

  function buildPayload() {
    const v = getVideo();
    const meta = extractMetadata();
    const hasTrack = !!(meta.title && v && v.readyState >= 1 && !isNaN(v.duration) && v.duration > 0);
    return {
      hasTrack,
      isPlaying: hasTrack ? !v.paused : false,
      title: meta.title,
      artist: meta.artist,
      album: meta.album,
      artworkUrl: meta.artworkUrl,
      videoId: meta.videoId,
      positionSec: hasTrack && isFinite(v.currentTime) ? v.currentTime : 0,
      durationSec: hasTrack && isFinite(v.duration) ? v.duration : 0,
      clientTimestampMs: Date.now()
    };
  }

  function pushState(force = false) {
    const now = performance.now();
    const v = getVideo();
    if (v && v.seeking) return;
    const payload = buildPayload();
    const minInterval = payload.isPlaying ? 240 : 950;
    if (!force && now - lastPushMs < minInterval) return;
    lastPushMs = now;

    try {
      chrome.runtime.sendMessage({ type: "YTM_STATE", payload }, (resp) => {
        if (chrome.runtime.lastError) return;
        if (resp && Array.isArray(resp.commands) && resp.commands.length > 0) {
          executeCommands(resp.commands);
        }
      });
    } catch {}
  }

  function executeCommands(commands) {
    const v = getVideo();
    const bar = document.querySelector("ytmusic-player-bar");
    for (const cmd of commands) {
      if (!cmd || !cmd.action) continue;
      const act = cmd.action.toLowerCase();
      if (act === "seek" && v) {
        v.currentTime = Math.max(0, Number(cmd.value) || 0);
        pushState(true);
      } else if (act === "play" && v) {
        v.play().catch(() => {});
      } else if (act === "pause" && v) {
        v.pause();
      } else if (act === "toggle") {
        const btn = bar && bar.querySelector("#play-pause-button, .play-pause-button");
        if (btn) btn.click();
        else if (v) {
          if (v.paused) v.play().catch(() => {});
          else v.pause();
        }
      } else if (act === "next") {
        const btn = bar && bar.querySelector(".next-button");
        if (btn) btn.click();
      } else if (act === "prev") {
        const btn = bar && bar.querySelector(".previous-button");
        if (btn) btn.click();
      }
    }
  }

  chrome.runtime.onMessage.addListener((msg) => {
    if (msg && msg.type === "YTM_COMMANDS" && Array.isArray(msg.commands)) {
      executeCommands(msg.commands);
    }
  });

  setInterval(() => pushState(false), 250);
  pushState(true);
})();
