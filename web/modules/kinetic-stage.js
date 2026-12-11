(() => {
  let kineticActive = new URLSearchParams(location.search).get("mode") === "kinetic";
  let kineticStyle = localStorage.getItem("ytm_k_style") || "stack";
  let kineticTheme = localStorage.getItem("ytm_k_theme_v2") || "glass";
  if (kineticTheme === "violet") kineticTheme = "orchid";
  let kineticShowClock = localStorage.getItem("ytm_k_clock") !== "0";
  let kineticClock24h = localStorage.getItem("ytm_k_clock24") === "1";
  let kineticShowNotch = localStorage.getItem("ytm_k_notch") !== "0";
  let kineticStaticSig = "";
  let idleTimer = null;
  let hostFullscreen = false;

  function renderStatic(app, sig, big, sub) {
    if (kineticStaticSig === sig + "|" + sub) return;
    kineticStaticSig = sig + "|" + sub;
    if (app.KineticStackRenderer) app.KineticStackRenderer.reset();
    if (app.ConstellationRenderer) app.ConstellationRenderer.reset();
    app.el("kineticCanvas").innerHTML = `
      <div class="kinetic-idle">
        <div class="kinetic-idle-word">${app.escapeHtml(big)}</div>
        <div class="kinetic-idle-sub">${app.escapeHtml(sub)}</div>
      </div>`;
  }

  function renderInterlude(app, sig) {
    if (kineticStaticSig === sig) return;
    kineticStaticSig = sig;
    if (app.KineticStackRenderer) app.KineticStackRenderer.reset();
    if (app.ConstellationRenderer) app.ConstellationRenderer.reset();
    app.el("kineticCanvas").innerHTML = `
      <div class="k-interlude-dots">
        <span></span><span></span><span></span>
      </div>`;
  }

  function updateClock(app) {
    const now = new Date();
    const hour24 = now.getHours();
    const periodWord = hour24 < 5 ? "NIGHT" : hour24 < 12 ? "MORNING" : hour24 < 17 ? "AFTERNOON" : hour24 < 21 ? "EVENING" : "NIGHT";
    const greetingEl = app.el("kineticGreeting");
    if (greetingEl) greetingEl.innerHTML = `<span>GOOD</span><span>${periodWord}</span>`;

    const days = ["SUN", "MON", "TUE", "WED", "THU", "FRI", "SAT"];
    const months = ["JANUARY", "FEBRUARY", "MARCH", "APRIL", "MAY", "JUNE", "JULY", "AUGUST", "SEPTEMBER", "OCTOBER", "NOVEMBER", "DECEMBER"];
    if (app.el("kineticWeekday")) app.el("kineticWeekday").textContent = days[now.getDay()];
    app.el("kineticDate").textContent = `${now.getDate()} ${months[now.getMonth()]} ${now.getFullYear()}`;

    const m = String(now.getMinutes()).padStart(2, "0");
    if (kineticClock24h) {
      app.el("kineticTime").textContent = `${String(hour24).padStart(2, "0")}:${m}`;
    } else {
      const ampm = hour24 >= 12 ? "PM" : "AM";
      app.el("kineticTime").textContent = `${String(hour24 % 12 || 12).padStart(2, "0")}:${m} ${ampm}`;
    }
  }

  function applyPreferences(app) {
    const stage = app.el("kineticStage");
    const modClockOn = !(app.state.modules && app.state.modules.KineticClock === false);
    stage.dataset.theme = kineticTheme;
    stage.dataset.style = kineticStyle;
    stage.classList.toggle("no-clock", !(kineticShowClock && modClockOn));
    stage.classList.toggle("no-notch", !kineticShowNotch);

    app.el("kBtnClock").classList.toggle("is-on", kineticShowClock);
    app.el("kBtnClockFmt").textContent = kineticClock24h ? "24h" : "12h";
    app.el("kBtnClockFmt").classList.toggle("is-on", kineticShowClock);
    app.el("kBtnNotch").classList.toggle("is-on", kineticShowNotch);
    app.el("kBtnStyle").textContent = kineticStyle === "constellation" ? "Style: Constellation ✦" : "Style: Stack";
    app.el("kBtnStyle").classList.add("is-on");

    document.querySelectorAll(".theme-dot").forEach((d) => {
      d.classList.toggle("is-active", d.dataset.ktheme === kineticTheme);
    });

    if (kineticTheme === "album") {
      const img = app.el("artworkImg");
      if (img && img.complete && img.naturalWidth > 0) app.extractAmbientPalette(img, true);
    } else {
      ["--k-primary", "--k-glow", "--k-heart", "--k-soft", "--k-soft-far", "--k-pill-bg", "--k-pill-text", "--k-on-primary"].forEach((p) => {
        stage.style.removeProperty(p);
      });
    }
  }

  function setKineticMode(app, enabled) {
    kineticActive = !!enabled;
    const stage = app.el("kineticStage");
    stage.classList.toggle("is-open", kineticActive);
    app.el("btnKineticMode").classList.toggle("is-active", kineticActive);
    kineticStaticSig = "";
    if (app.KineticStackRenderer) app.KineticStackRenderer.reset();
    if (app.ConstellationRenderer) app.ConstellationRenderer.reset();
    if (kineticActive) {
      applyPreferences(app);
      updateClock(app);
      bumpIdle(app);
    }
  }

  function bumpIdle(app) {
    const stage = app.el("kineticStage");
    stage.classList.remove("is-idle-cursor");
    clearTimeout(idleTimer);
    if (kineticActive) {
      idleTimer = setTimeout(() => stage.classList.add("is-idle-cursor"), 2400);
    }
  }

  function togglePopover(app, force) {
    const pop = app.el("kSettingsPopover");
    if (!pop) return;
    const open = typeof force === "boolean" ? force : pop.style.display === "none";
    pop.style.display = open ? "flex" : "none";
    app.el("kBtnCustomize").setAttribute("aria-expanded", String(open));
  }

  async function setHostFullscreen(app, target) {
    if (window.chrome && window.chrome.webview) {
      try {
        const body = typeof target === "boolean" ? JSON.stringify({ fullscreen: target }) : "{}";
        const r = await fetch("/api/app/fullscreen", {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body
        });
        if (r.ok) {
          const d = await r.json();
          window.__syncFullscreenUi(!!d.fullscreen);
        }
      } catch {}
      return;
    }
    if (target === false) {
      if (document.fullscreenElement) document.exitFullscreen().catch(() => {});
    } else if (!document.fullscreenElement) {
      document.documentElement.requestFullscreen().catch(() => {});
    } else {
      document.exitFullscreen().catch(() => {});
    }
  }

  window.YtmApp.registerModule("kineticStage", {
    init(app) {
      window.__syncFullscreenUi = function (fs) {
        hostFullscreen = !!fs;
        const btn = app.el("kBtnFullscreen");
        if (btn) {
          btn.textContent = hostFullscreen ? "Exit Fullscreen" : "Fullscreen";
          btn.classList.toggle("is-on", hostFullscreen);
        }
      };

      app.on("artworkLoaded", (img) => app.extractAmbientPalette(img, kineticTheme === "album"));

      app.on("artworkChanged", (artUrl) => {
        const kArt = app.el("kineticArt");
        const kArtFb = app.el("kDockArtFallback");
        if (artUrl) {
          kArt.onload = () => { kArt.style.display = "block"; if (kArtFb) kArtFb.style.display = "none"; };
          kArt.onerror = () => { kArt.style.display = "none"; if (kArtFb) kArtFb.style.display = "block"; };
          kArt.src = artUrl;
        } else {
          kArt.style.display = "none";
          if (kArtFb) kArtFb.style.display = "block";
        }
      });

      let isDraggingVol = false;

      const renderVolUi = (vol, muted) => {
        const eff = muted ? 0 : Math.max(0, Math.min(1, Number(vol)));
        const pct = Math.round(eff * 100);
        if (app.el("kDockVolFill")) app.el("kDockVolFill").style.width = pct + "%";
        if (app.el("kDockVolThumb")) app.el("kDockVolThumb").style.left = pct + "%";
        if (app.el("kDockVolSlider")) app.el("kDockVolSlider").setAttribute("aria-valuenow", String(pct));
        if (app.el("kIconVolOn")) app.el("kIconVolOn").style.display = eff <= 0.005 ? "none" : "block";
        if (app.el("kIconVolMuted")) app.el("kIconVolMuted").style.display = eff <= 0.005 ? "block" : "none";
      };

      const syncDockMeta = () => {
        const t = app.state.track || {};
        app.el("kIconPlay").style.display = t.HasTrack && t.IsPlaying ? "none" : "block";
        app.el("kIconPause").style.display = t.HasTrack && t.IsPlaying ? "block" : "none";
        app.el("kineticSongTitle").textContent = t.HasTrack ? t.Title : "Nothing Playing";
        app.el("kineticSongArtist").textContent = t.HasTrack ? t.Artist : "YouTube Music";
        const offSec = ((app.state.lyrics && app.state.lyrics.OffsetMs) || 0) / 1000;
        const offStr = (offSec >= 0 ? "+" : "") + offSec.toFixed(1) + "s";
        if (app.el("kOffsetVal")) app.el("kOffsetVal").textContent = offStr;
        if (!isDraggingVol) {
          const v = typeof t.Volume === "number" ? t.Volume : 1.0;
          renderVolUi(v, !!t.IsMuted);
        }
        if (kineticActive) applyPreferences(app);
      };

      app.on("snapshot", syncDockMeta);
      app.on("offsetChanged", syncDockMeta);

      let isScrubbing = false;
      let scrubPreviewSec = 0;

      app.on("frame", ({ posSec, durSec }) => {
        const displaySec = isScrubbing ? scrubPreviewSec : posSec;
        const curStr = app.formatTime(displaySec);
        const totStr = durSec > 0 ? app.formatTime(durSec) : "--:--";
        if (app.el("kDockCur")) app.el("kDockCur").textContent = curStr;
        if (app.el("kDockDur")) app.el("kDockDur").textContent = totStr;

        const pct = durSec > 0 ? Math.max(0, Math.min(100, (displaySec / durSec) * 100)) : 0;
        if (app.el("kDockSliderFill")) app.el("kDockSliderFill").style.width = pct.toFixed(2) + "%";
        if (app.el("kDockSliderThumb")) app.el("kDockSliderThumb").style.left = pct.toFixed(2) + "%";

        if (!kineticActive) return;

        const t = app.state.track;
        const l = app.state.lyrics;
        const canvas = app.el("kineticCanvas");
        if (!t || !t.HasTrack) return renderStatic(app, "idle", "READY", "Play any song on YouTube Music");
        if (!l || l.Status === "loading") return renderStatic(app, "loading", "SYNCING", `${t.Title} — ${t.Artist}`);
        if (l.Status === "instrumental") return renderStatic(app, "inst", "INSTRUMENTAL", t.Title);
        if (l.Status !== "synced" || !l.Lines || l.Lines.length === 0) {
          return renderStatic(app, "none", l && l.Status === "plain" ? "UNSYNCED LYRICS" : "NO LYRICS", `${t.Title} — ${t.Artist}`);
        }

        const posMs = posSec * 1000.0 + (l.OffsetMs || 0) + 140.0;
        const activeIdx = app.findActiveLine(l.Lines, posMs);
        if (activeIdx < 0) return renderInterlude(app, `${l.TrackKey}:intro`);

        const line = l.Lines[activeIdx];
        if (!line.Text || !line.Text.trim()) return renderInterlude(app, `${l.TrackKey}:gap:${activeIdx}`);

        kineticStaticSig = "";
        if (kineticStyle === "constellation" && app.ConstellationRenderer) {
          app.ConstellationRenderer.render(app, l, activeIdx, posMs, canvas);
        } else if (app.KineticStackRenderer) {
          app.KineticStackRenderer.render(app, l, activeIdx, posMs, canvas);
        }
      });

      // Controls
      app.el("btnKineticMode").addEventListener("click", () => setKineticMode(app, !kineticActive));
      app.el("kBtnExitKinetic").addEventListener("click", () => {
        setHostFullscreen(app, false);
        setKineticMode(app, false);
      });
      app.el("kBtnBack10").addEventListener("click", () => app.seekBy(-10));
      app.el("kBtnPrev").addEventListener("click", () => app.sendControl("prev"));
      app.el("kBtnPlayPause").addEventListener("click", () => app.sendControl("toggle"));
      app.el("kBtnNext").addEventListener("click", () => app.sendControl("next"));
      app.el("kBtnFwd10").addEventListener("click", () => app.seekBy(10));

      // Scrubbable Dock Music Slider (click & drag)
      const sliderEl = app.el("kDockSlider");
      if (sliderEl) {
        const calcRatio = (clientX) => {
          const rect = sliderEl.getBoundingClientRect();
          return Math.max(0, Math.min(1, (clientX - rect.left) / Math.max(1, rect.width)));
        };
        const applyPreview = (clientX) => {
          const dur = (app.state.track && app.state.track.DurationSec) || 0;
          if (dur <= 0) return;
          const r = calcRatio(clientX);
          scrubPreviewSec = r * dur;
        };

        sliderEl.addEventListener("pointerdown", (e) => {
          const dur = (app.state.track && app.state.track.DurationSec) || 0;
          if (dur <= 0) return;
          isScrubbing = true;
          sliderEl.classList.add("is-dragging");
          sliderEl.setPointerCapture(e.pointerId);
          applyPreview(e.clientX);
        });
        sliderEl.addEventListener("pointermove", (e) => {
          if (isScrubbing) applyPreview(e.clientX);
        });
        const finishScrub = (e) => {
          if (!isScrubbing) return;
          applyPreview(e.clientX);
          isScrubbing = false;
          sliderEl.classList.remove("is-dragging");
          app.sendControl("seek", scrubPreviewSec);
        };
        sliderEl.addEventListener("pointerup", finishScrub);
        sliderEl.addEventListener("pointercancel", () => {
          isScrubbing = false;
          sliderEl.classList.remove("is-dragging");
        });
      }

      // Dock Volume Controller (click, drag, mouse-wheel, and mute toggle)
      const volSlider = app.el("kDockVolSlider");
      const volWrap = app.el("kDockVolumeWrap");
      const btnMute = app.el("kBtnMute");
      let lastVolSentAt = 0;

      if (btnMute) {
        btnMute.addEventListener("click", () => {
          const t = app.state.track || {};
          const nextMuted = !t.IsMuted;
          const v = typeof t.Volume === "number" ? t.Volume : 1.0;
          renderVolUi(nextMuted ? 0 : (v > 0.01 ? v : 0.5), nextMuted);
          app.sendControl("mute_toggle", 0);
        });
      }

      if (volSlider) {
        const calcVol = (clientX) => {
          const rect = volSlider.getBoundingClientRect();
          return Math.max(0, Math.min(1, (clientX - rect.left) / Math.max(1, rect.width)));
        };
        const applyVol = (clientX, forceSend) => {
          const v = calcVol(clientX);
          renderVolUi(v, v <= 0.005);
          const now = performance.now();
          if (forceSend || now - lastVolSentAt >= 55) {
            lastVolSentAt = now;
            app.sendControl("volume", v);
          }
        };

        volSlider.addEventListener("pointerdown", (e) => {
          isDraggingVol = true;
          volSlider.classList.add("is-dragging");
          volSlider.setPointerCapture(e.pointerId);
          applyVol(e.clientX, true);
        });
        volSlider.addEventListener("pointermove", (e) => {
          if (isDraggingVol) applyVol(e.clientX, false);
        });
        const finishVol = (e) => {
          if (!isDraggingVol) return;
          applyVol(e.clientX, true);
          isDraggingVol = false;
          volSlider.classList.remove("is-dragging");
        };
        volSlider.addEventListener("pointerup", finishVol);
        volSlider.addEventListener("pointercancel", () => {
          isDraggingVol = false;
          volSlider.classList.remove("is-dragging");
        });
      }

      if (volWrap) {
        volWrap.addEventListener("wheel", (e) => {
          e.preventDefault();
          const t = app.state.track || {};
          const cur = t.IsMuted ? 0 : (typeof t.Volume === "number" ? t.Volume : 1.0);
          const next = Math.max(0, Math.min(1, cur + (e.deltaY < 0 ? 0.05 : -0.05)));
          renderVolUi(next, next <= 0.005);
          app.sendControl("volume", next);
        }, { passive: false });
      }

      app.el("kBtnOffsetMinus").addEventListener("click", () => app.adjustOffset(-200, true));
      app.el("kBtnOffsetPlus").addEventListener("click", () => app.adjustOffset(200, true));
      app.el("kBtnSnap1").addEventListener("click", () => app.snapFirstLine());
      app.el("kBtnSwap").addEventListener("click", () => {
        togglePopover(app, false);
        app.el("btnSearchLyrics").click();
      });

      const toggleStyle = () => {
        kineticStyle = kineticStyle === "constellation" ? "stack" : "constellation";
        localStorage.setItem("ytm_k_style", kineticStyle);
        kineticStaticSig = "";
        if (app.KineticStackRenderer) app.KineticStackRenderer.reset();
        if (app.ConstellationRenderer) app.ConstellationRenderer.reset();
        applyPreferences(app);
      };

      app.el("kBtnStyle").addEventListener("click", toggleStyle);
      app.el("kBtnClock").addEventListener("click", () => {
        kineticShowClock = !kineticShowClock;
        localStorage.setItem("ytm_k_clock", kineticShowClock ? "1" : "0");
        applyPreferences(app);
      });
      app.el("kBtnClockFmt").addEventListener("click", () => {
        kineticClock24h = !kineticClock24h;
        localStorage.setItem("ytm_k_clock24", kineticClock24h ? "1" : "0");
        applyPreferences(app);
        updateClock(app);
      });
      app.el("kBtnNotch").addEventListener("click", () => {
        kineticShowNotch = !kineticShowNotch;
        localStorage.setItem("ytm_k_notch", kineticShowNotch ? "1" : "0");
        applyPreferences(app);
      });
      app.el("kBtnFullscreen").addEventListener("click", () => setHostFullscreen(app, undefined));

      document.querySelectorAll(".theme-dot").forEach((dot) => {
        dot.addEventListener("click", () => {
          kineticTheme = dot.dataset.ktheme || "glass";
          localStorage.setItem("ytm_k_theme_v2", kineticTheme);
          applyPreferences(app);
        });
      });

      app.el("kineticStage").addEventListener("mousemove", () => bumpIdle(app), { passive: true });
      app.el("kineticStage").addEventListener("mousedown", (e) => {
        bumpIdle(app);
        const pop = app.el("kSettingsPopover");
        if (pop && pop.style.display !== "none" && !e.target.closest("#kSettingsPopover") && !e.target.closest("#kBtnCustomize")) {
          togglePopover(app, false);
        }
      }, { passive: true });
      app.el("kineticStage").addEventListener("dblclick", (e) => {
        if (!e.target.closest(".lyrica-footer")) setHostFullscreen(app, undefined);
      });

      app.el("kBtnCustomize").addEventListener("click", () => togglePopover(app));
      app.el("kClosePopover").addEventListener("click", () => togglePopover(app, false));

      window.addEventListener("keydown", (e) => {
        if (e.target && (e.target.tagName === "INPUT" || e.target.tagName === "TEXTAREA")) return;
        if (e.code === "Space") { e.preventDefault(); app.sendControl("toggle"); }
        else if (e.code === "ArrowLeft") { e.preventDefault(); app.seekBy(e.shiftKey ? -10 : -5); }
        else if (e.code === "ArrowRight") { e.preventDefault(); app.seekBy(e.shiftKey ? 10 : 5); }
        else if (e.key === "j" || e.key === "J") { e.preventDefault(); app.seekBy(-10); }
        else if (e.key === "l" || e.key === "L") { e.preventDefault(); app.seekBy(10); }
        else if (e.code === "ArrowUp") { e.preventDefault(); app.adjustOffset(100, true); }
        else if (e.code === "ArrowDown") { e.preventDefault(); app.adjustOffset(-100, true); }
        else if (e.key === "k" || e.key === "K") { setKineticMode(app, !kineticActive); }
        else if (e.key === "s" || e.key === "S") { app.snapFirstLine(); }
        else if ((e.key === "m" || e.key === "M") && kineticActive) { toggleStyle(); }
        else if (e.key === "f" || e.key === "F") {
          if (kineticActive) setHostFullscreen(app, undefined);
          else app.el("appShell").classList.toggle("focus-mode");
        }
        else if (e.key === "o" || e.key === "O") {
          if (app.updateOverlay) app.updateOverlay({ visible: !(app.state.overlay && app.state.overlay.Visible) });
        }
        else if (e.key === "Escape") {
          const pop = app.el("kSettingsPopover");
          if (pop && pop.style.display !== "none") togglePopover(app, false);
          else if (hostFullscreen || document.fullscreenElement) setHostFullscreen(app, false);
          else if (kineticActive) setKineticMode(app, false);
        }
      });

      setInterval(() => updateClock(app), 5000);
      if (kineticActive) setKineticMode(app, true);
    }
  });
})();
