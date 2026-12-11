(() => {
  let lastRenderedLyricsSig = "";
  let lastActiveIndex = -2;
  let userScrolledUntil = 0;
  let lineElements = [];

  function scrollLineToCenter(app, node) {
    const scroller = app.el("lyricsScroll");
    const targetTop = node.offsetTop - scroller.clientHeight * 0.36 + node.clientHeight * 0.5;
    scroller.scrollTo({ top: Math.max(0, targetTop), behavior: "smooth" });
  }

  function renderTrackMeta(app) {
    const t = app.state.track || {};
    const badge = app.el("syncBadge");
    const syncLabel = app.el("syncLabel");

    badge.classList.remove("is-ext", "is-gsmtc");
    if (!t.HasTrack) {
      syncLabel.textContent = t.ExtensionConnected ? "Built-in · Ready" : "Waiting for Media";
    } else if (t.SyncSource === "builtin") {
      badge.classList.add("is-ext");
      syncLabel.textContent = "Built-in · Live";
    } else if (t.SyncSource === "extension") {
      badge.classList.add("is-ext");
      syncLabel.textContent = "Extension · Live";
    } else {
      badge.classList.add("is-gsmtc");
      syncLabel.textContent = (t.SourceApp || "Windows Media") + " · Synced";
    }

    app.el("trackTitle").textContent = t.HasTrack ? t.Title : "Nothing Playing";
    app.el("trackArtist").textContent = t.HasTrack ? t.Artist : "Play a song on YouTube Music";
    app.el("trackAlbum").textContent = t.HasTrack && t.Album ? t.Album : "";
    app.el("artworkWrap").classList.toggle("is-playing", !!(t.HasTrack && t.IsPlaying));
    app.el("iconPlay").style.display = t.HasTrack && t.IsPlaying ? "none" : "block";
    app.el("iconPause").style.display = t.HasTrack && t.IsPlaying ? "block" : "none";

    const offSec = ((app.state.lyrics && app.state.lyrics.OffsetMs) || 0) / 1000;
    app.el("offsetVal").textContent = (offSec >= 0 ? "+" : "") + offSec.toFixed(1) + "s";
  }

  function renderOverlayControls(app) {
    const o = app.state.overlay || {};
    app.el("btnOverlayToggle").classList.toggle("is-active", !!o.Visible);
    app.el("overlayBtnText").textContent = o.Visible ? "Overlay On" : "Overlay Off";
    app.el("chkOverlayVisible").checked = !!o.Visible;
    app.el("chkOverlayLock").checked = !!o.ClickThrough;
    app.el("chkOverlayNext").checked = o.ShowNextLine !== false;
    app.el("rngFontSize").value = o.FontSize || 20;
    app.el("lblFontSize").textContent = (o.FontSize || 20) + "px";
    const pct = Math.round((o.Opacity || 0.88) * 100);
    app.el("rngOpacity").value = pct;
    app.el("lblOpacity").textContent = pct + "%";
  }

  function renderLyricsIfChanged(app) {
    const l = app.state.lyrics || { Status: "idle", Lines: [] };
    const sig = [
      l.TrackKey || "",
      l.Status || "",
      l.LrcLibId || 0,
      l.Lines ? l.Lines.length : 0,
      (l.PlainLyrics || "").length
    ].join("|");
    if (sig === lastRenderedLyricsSig) return;
    lastRenderedLyricsSig = sig;
    lastActiveIndex = -2;
    lineElements = [];

    const container = app.el("lyricsInner");
    const footer = app.el("lyricsFooterMeta");
    container.innerHTML = "";
    footer.textContent = "";

    if (!app.state.track.HasTrack || l.Status === "idle") {
      container.innerHTML = `
        <div class="lyrics-empty">
          <div class="empty-note">♪</div>
          <h2>Ready to Sync</h2>
          <p>Start playing any song on <strong>YouTube Music</strong> inside the player.</p>
        </div>`;
      return;
    }

    if (l.Status === "loading") {
      container.innerHTML = `
        <div class="lyrics-empty">
          <div class="empty-note">⏳</div>
          <h2>Finding Synced Lyrics…</h2>
          <p>${app.escapeHtml(app.state.track.Title)} — ${app.escapeHtml(app.state.track.Artist)}</p>
        </div>`;
      return;
    }

    if (l.Status === "instrumental") {
      container.innerHTML = `
        <div class="lyrics-empty">
          <div class="empty-note">🎹</div>
          <h2>Instrumental Track</h2>
          <p>Sit back and enjoy the music.</p>
        </div>`;
      footer.textContent = "Source: LRCLIB (Instrumental)";
      return;
    }

    if (l.Status === "synced" && l.Lines && l.Lines.length > 0) {
      l.Lines.forEach((line, idx) => {
        const div = document.createElement("div");
        const isEmpty = !line.Text || !line.Text.trim();
        div.className = "lyric-line" + (isEmpty ? " is-interlude" : "");
        div.dataset.index = String(idx);

        if (isEmpty) {
          div.textContent = "• • •";
        } else if (line.Words && line.Words.length > 0) {
          line.Words.forEach((w) => {
            const span = document.createElement("span");
            span.className = "lyric-word";
            span.dataset.timeMs = String(w.TimeMs);
            span.textContent = w.Text;
            div.appendChild(span);
          });
        } else {
          div.textContent = line.Text;
        }

        div.addEventListener("click", () => {
          const targetSec = Math.max(0, (line.TimeMs - (l.OffsetMs || 0)) / 1000.0);
          userScrolledUntil = 0;
          app.el("btnResumeSync").style.display = "none";
          app.sendControl("seek", targetSec);
        });

        container.appendChild(div);
        lineElements.push(div);
      });
      footer.textContent = `Synced lyrics via ${l.Source || "LRCLIB"} · Click any line to seek`;
      return;
    }

    if (l.Status === "plain" && l.PlainLyrics) {
      const pre = document.createElement("div");
      pre.className = "plain-lyrics";
      pre.textContent = l.PlainLyrics;
      container.appendChild(pre);
      footer.textContent = "Unsynced lyrics · Click 'Change Lyrics' to search timed versions";
      return;
    }

    container.innerHTML = `
      <div class="lyrics-empty">
        <div class="empty-note">🔍</div>
        <h2>No Lyrics Found</h2>
        <p>Couldn't auto-match synced lyrics for this video/track.</p>
        <button class="pill-btn" onclick="document.getElementById('btnSearchLyrics').click()">Search Manually</button>
      </div>`;
  }

  window.YtmApp.registerModule("classicLyrics", {
    init(app) {
      app.on("artworkChanged", (artUrl) => {
        const img = app.el("artworkImg");
        const ph = app.el("artworkPlaceholder");
        if (artUrl) {
          img.onload = () => {
            img.style.display = "block";
            ph.style.display = "none";
            app.emit("artworkLoaded", img);
          };
          img.onerror = () => {
            img.style.display = "none";
            ph.style.display = "grid";
          };
          img.src = artUrl;
        } else {
          img.style.display = "none";
          ph.style.display = "grid";
          app.setDefaultPalette();
        }
      });

      app.on("snapshot", () => {
        renderTrackMeta(app);
        renderOverlayControls(app);
        renderLyricsIfChanged(app);
      });

      app.on("offsetChanged", () => renderTrackMeta(app));

      app.on("frame", ({ posSec, durSec }) => {
        app.el("timeCurrent").textContent = app.formatTime(posSec);
        app.el("timeTotal").textContent = durSec > 0 ? app.formatTime(durSec) : "--:--";
        const pct = durSec > 0 ? Math.max(0, Math.min(100, (posSec / durSec) * 100)) : 0;
        app.el("progressFill").style.width = pct + "%";
        app.el("progressKnob").style.left = pct + "%";

        const l = app.state.lyrics;
        if (l && l.Status === "synced" && l.Lines && l.Lines.length > 0) {
          const posMs = posSec * 1000.0 + (l.OffsetMs || 0) + 140.0;
          const activeIdx = app.findActiveLine(l.Lines, posMs);
          if (activeIdx !== lastActiveIndex) {
            lastActiveIndex = activeIdx;
            for (let i = 0; i < lineElements.length; i++) {
              const node = lineElements[i];
              node.classList.toggle("is-active", i === activeIdx);
              node.classList.toggle("is-past", i < activeIdx);
              node.classList.toggle("is-near", Math.abs(i - activeIdx) === 1);
            }
            if (activeIdx >= 0 && lineElements[activeIdx] && performance.now() > userScrolledUntil) {
              scrollLineToCenter(app, lineElements[activeIdx]);
            }
          }
          if (activeIdx >= 0 && lineElements[activeIdx]) {
            const words = lineElements[activeIdx].querySelectorAll(".lyric-word");
            if (words.length > 0) {
              words.forEach((w) => w.classList.toggle("is-sung", posMs >= Number(w.dataset.timeMs || 0)));
            }
          }
        }
      });

      // Scroll pause
      app.el("lyricsScroll").addEventListener("wheel", () => {
        userScrolledUntil = performance.now() + 5000;
        app.el("btnResumeSync").style.display = "block";
      }, { passive: true });
      app.el("lyricsScroll").addEventListener("touchmove", () => {
        userScrolledUntil = performance.now() + 5000;
        app.el("btnResumeSync").style.display = "block";
      }, { passive: true });
      app.el("btnResumeSync").addEventListener("click", () => {
        userScrolledUntil = 0;
        app.el("btnResumeSync").style.display = "none";
        if (lastActiveIndex >= 0 && lineElements[lastActiveIndex]) {
          scrollLineToCenter(app, lineElements[lastActiveIndex]);
        }
      });

      // Transport & Seek
      app.el("btnPlayPause").addEventListener("click", () => app.sendControl("toggle"));
      app.el("btnPrev").addEventListener("click", () => app.sendControl("prev"));
      app.el("btnNext").addEventListener("click", () => app.sendControl("next"));
      app.el("btnBack10").addEventListener("click", () => app.seekBy(-10));
      app.el("btnFwd10").addEventListener("click", () => app.seekBy(10));
      app.el("progressBar").addEventListener("click", (ev) => {
        const dur = app.state.track.DurationSec || 0;
        if (dur <= 0) return;
        const rect = app.el("progressBar").getBoundingClientRect();
        const ratio = Math.max(0, Math.min(1, (ev.clientX - rect.left) / rect.width));
        app.sendControl("seek", ratio * dur);
      });

      // Offset
      app.el("btnOffsetMinus").addEventListener("click", () => app.adjustOffset(-100, true));
      app.el("btnOffsetPlus").addEventListener("click", () => app.adjustOffset(100, true));
      app.el("btnSnapLine1").addEventListener("click", () => app.snapFirstLine());
      app.el("btnOffsetReset").addEventListener("click", () => app.adjustOffset(0, false));

      // Overlay settings
      async function updateOverlay(patch) {
        try {
          const r = await fetch("/api/overlay", {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify(patch)
          });
          if (r.ok) {
            const d = await r.json();
            app.state.overlay = d.overlay;
            renderOverlayControls(app);
          }
        } catch {}
      }
      app.updateOverlay = updateOverlay;

      app.el("btnOverlayToggle").addEventListener("click", () => updateOverlay({ visible: !(app.state.overlay && app.state.overlay.Visible) }));
      app.el("btnOverlaySettings").addEventListener("click", () => { app.el("overlayModal").style.display = "grid"; });
      app.el("chkOverlayVisible").addEventListener("change", (e) => updateOverlay({ visible: e.target.checked }));
      app.el("chkOverlayLock").addEventListener("change", (e) => updateOverlay({ clickThrough: e.target.checked }));
      app.el("chkOverlayNext").addEventListener("change", (e) => updateOverlay({ showNextLine: e.target.checked }));
      app.el("rngFontSize").addEventListener("input", (e) => { app.el("lblFontSize").textContent = e.target.value + "px"; });
      app.el("rngFontSize").addEventListener("change", (e) => updateOverlay({ fontSize: Number(e.target.value) }));
      app.el("rngOpacity").addEventListener("input", (e) => { app.el("lblOpacity").textContent = e.target.value + "%"; });
      app.el("rngOpacity").addEventListener("change", (e) => updateOverlay({ opacity: Number(e.target.value) / 100 }));
      app.el("btnResetOverlayPos").addEventListener("click", () => updateOverlay({ resetPosition: true, visible: true }));

      // Search & Swap Lyrics modal
      async function runLyricsSearch(query) {
        const list = app.el("searchResults");
        if (!query) return;
        list.innerHTML = `<div class="search-item-sub">Searching LRCLIB…</div>`;
        try {
          const r = await fetch("/api/lyrics/search?q=" + encodeURIComponent(query));
          const data = await r.json();
          const results = data.results || [];
          list.innerHTML = "";
          if (results.length === 0) {
            list.innerHTML = `<div class="search-item-sub">No matching tracks found on LRCLIB.</div>`;
            return;
          }
          results.forEach((c) => {
            const btn = document.createElement("button");
            btn.className = "search-item";
            const trackDur = app.state.track && app.state.track.DurationSec ? app.state.track.DurationSec : 0;
            const durDiff = trackDur > 10 && c.duration > 10 ? Math.abs(trackDur - c.duration) : -1;
            const durNote = durDiff >= 0 ? (durDiff <= 3 ? " · Exact length" : ` · ${Math.round(durDiff)}s diff`) : "";
            const badge = c.hasSynced ? `<span class="badge-synced">Synced</span>` : `<span class="badge-plain">Plain</span>`;
            btn.innerHTML = `
              <div>
                <div class="search-item-title">${app.escapeHtml(c.trackName || "")}</div>
                <div class="search-item-sub">${app.escapeHtml(c.artistName || "")} · ${app.formatTime(c.duration || 0)}${durNote}</div>
              </div>
              ${badge}`;
            btn.addEventListener("click", async () => {
              await fetch("/api/lyrics/select", {
                method: "POST",
                headers: { "Content-Type": "application/json" },
                body: JSON.stringify({ lrcLibId: c.id, title: c.trackName, artist: c.artistName })
              });
              app.el("searchModal").style.display = "none";
            });
            list.appendChild(btn);
          });
        } catch {
          list.innerHTML = `<div class="search-item-sub">Search failed. Check internet connection.</div>`;
        }
      }

      app.el("btnSearchLyrics").addEventListener("click", () => {
        const q = app.state.track.HasTrack ? `${app.state.track.Artist} ${app.state.track.Title}` : "";
        app.el("searchInput").value = q.trim();
        app.el("searchModal").style.display = "grid";
        if (q.trim()) runLyricsSearch(q.trim());
      });
      app.el("searchForm").addEventListener("submit", (e) => {
        e.preventDefault();
        runLyricsSearch(app.el("searchInput").value.trim());
      });
      app.el("btnApplyCustomLrc").addEventListener("click", async () => {
        const raw = app.el("customLrcInput").value.trim();
        if (!raw) return;
        await fetch("/api/lyrics/select", {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ lrcLibId: 0, customLrc: raw, title: app.state.track.Title, artist: app.state.track.Artist })
        });
        app.el("searchModal").style.display = "none";
      });

      app.el("btnExtensionHelp").addEventListener("click", () => { app.el("extModal").style.display = "grid"; });
      app.el("btnFocusMode").addEventListener("click", () => app.el("appShell").classList.toggle("focus-mode"));

      document.querySelectorAll("[data-close]").forEach((btn) => {
        btn.addEventListener("click", () => { app.el(btn.dataset.close).style.display = "none"; });
      });
      document.querySelectorAll(".modal-backdrop").forEach((bd) => {
        bd.addEventListener("click", (e) => { if (e.target === bd) bd.style.display = "none"; });
      });
    }
  });
})();
