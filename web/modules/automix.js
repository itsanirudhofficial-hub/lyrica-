(() => {
  async function postAutoMix(patch) {
    try {
      const r = await fetch("/api/automix", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(patch)
      });
      if (r.ok) return await r.json();
    } catch {}
    return null;
  }

  async function postModules(patch) {
    try {
      const r = await fetch("/api/modules", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(patch)
      });
      if (r.ok) return await r.json();
    } catch {}
    return null;
  }

  async function triggerMixNow() {
    try {
      await fetch("/api/automix/mixnow", { method: "POST" });
    } catch {}
  }

  function renderAutoMixUI(app) {
    const am = app.state.autoMix || {};
    const st = app.state.autoMixStatus || {};
    const mods = app.state.modules || {};
    const moduleEnabled = mods.AutoMix !== false;
    const isOn = !!(moduleEnabled && am.Enabled);

    // Popover controls
    const btnToggle = app.el("kBtnAutoMixToggle");
    if (btnToggle) {
      btnToggle.textContent = isOn ? "AutoMix: ON" : "AutoMix: OFF";
      btnToggle.classList.toggle("is-on", isOn);
    }

    const btnTrim = app.el("kBtnAutoMixTrim");
    if (btnTrim) btnTrim.classList.toggle("is-on", !!am.TrimSilence);

    const rngFade = app.el("kRngAutoMixFade");
    const lblFade = app.el("kLblAutoMixFade");
    if (rngFade && lblFade) {
      const sec = Number(am.FadeSeconds || 5.0);
      rngFade.value = String(sec);
      lblFade.textContent = sec.toFixed(1) + "s";
    }

    document.querySelectorAll("[data-am-style]").forEach((btn) => {
      btn.classList.toggle("is-on", btn.dataset.amStyle === (am.Style || "dj_bend"));
    });

    // Classic header AutoMix pill
    const classicPill = app.el("btnClassicAutoMix");
    if (classicPill) {
      classicPill.classList.toggle("is-active", isOn);
      app.el("classicAutoMixText").textContent = isOn ? "AutoMix On" : "AutoMix Off";
    }

    // Module switches in Customize popover
    const mEdge = app.el("kModEdgeLighting");
    if (mEdge) mEdge.classList.toggle("is-on", mods.EdgeLighting !== false);
    const mClock = app.el("kModClock");
    if (mClock) mClock.classList.toggle("is-on", mods.KineticClock !== false);
    const mAutoMix = app.el("kModAutoMix");
    if (mAutoMix) mAutoMix.classList.toggle("is-on", mods.AutoMix !== false);
    const mLite = app.el("kModLiteMode");
    const liteOn = !!(mods.LiteMode || app.isLiteGpu);
    if (mLite) mLite.classList.toggle("is-on", !!mods.LiteMode);
    if (document.body) document.body.classList.toggle("lite-gpu", liteOn);

    // Dock live AutoMix banner
    const banner = app.el("automixBanner");
    const bannerText = app.el("automixBannerText");
    const bannerBar = app.el("automixBannerFill");
    if (!banner) return;

    if (!isOn || !app.state.track || !app.state.track.HasTrack) {
      banner.style.display = "none";
      return;
    }

    const phase = st.phase || "idle";
    if (phase === "fading_out" || phase === "fading_in") {
      banner.style.display = "flex";
      banner.classList.add("is-mixing");
      const targetName = st.nextTitle ? `${st.nextTitle}` : "Next Track";
      bannerText.textContent = phase === "fading_out"
        ? `AutoMix · Mixing into ${targetName}`
        : `AutoMix · Blending in`;
      bannerBar.style.width = Math.round(Math.max(0, Math.min(1, st.progress || 0)) * 100) + "%";
    } else if (phase === "armed") {
      banner.style.display = "flex";
      banner.classList.remove("is-mixing");
      const rem = Math.max(0, Math.round(st.remainingSec || 0));
      bannerText.textContent = st.nextTitle
        ? `AutoMix · Up next: ${st.nextTitle} (${rem}s)`
        : `AutoMix · Ready (${rem}s)`;
      bannerBar.style.width = "0%";
    } else {
      banner.style.display = "none";
    }
  }

  window.YtmApp.registerModule("autoMix", {
    init(app) {
      app.on("snapshot", () => renderAutoMixUI(app));

      const btnToggle = app.el("kBtnAutoMixToggle");
      if (btnToggle) {
        btnToggle.addEventListener("click", () => {
          const cur = !(app.state.autoMix && app.state.autoMix.Enabled === false);
          postAutoMix({ enabled: !cur });
        });
      }

      const classicBtn = app.el("btnClassicAutoMix");
      if (classicBtn) {
        classicBtn.addEventListener("click", () => {
          const cur = !(app.state.autoMix && app.state.autoMix.Enabled === false);
          postAutoMix({ enabled: !cur });
        });
      }

      const btnMixNow = app.el("kBtnMixNow");
      if (btnMixNow) btnMixNow.addEventListener("click", triggerMixNow);

      const btnBannerMix = app.el("automixMixNowChip");
      if (btnBannerMix) btnBannerMix.addEventListener("click", triggerMixNow);

      const btnTrim = app.el("kBtnAutoMixTrim");
      if (btnTrim) {
        btnTrim.addEventListener("click", () => {
          const cur = !!(app.state.autoMix && app.state.autoMix.TrimSilence);
          postAutoMix({ trimSilence: !cur });
        });
      }

      const rngFade = app.el("kRngAutoMixFade");
      const lblFade = app.el("kLblAutoMixFade");
      if (rngFade) {
        rngFade.addEventListener("input", () => {
          if (lblFade) lblFade.textContent = Number(rngFade.value).toFixed(1) + "s";
        });
        rngFade.addEventListener("change", () => {
          postAutoMix({ fadeSeconds: Number(rngFade.value) });
        });
      }

      document.querySelectorAll("[data-am-style]").forEach((btn) => {
        btn.addEventListener("click", () => {
          const style = btn.dataset.amStyle;
          postAutoMix({ style, tempoBend: style === "dj_bend" });
        });
      });

      // Feature Module isolation toggles
      const mEdge = app.el("kModEdgeLighting");
      if (mEdge) {
        mEdge.addEventListener("click", () => {
          const cur = !(app.state.modules && app.state.modules.EdgeLighting === false);
          postModules({ edgeLighting: !cur });
        });
      }
      const mClock = app.el("kModClock");
      if (mClock) {
        mClock.addEventListener("click", () => {
          const cur = !(app.state.modules && app.state.modules.KineticClock === false);
          postModules({ kineticClock: !cur });
        });
      }
      const mAutoMix = app.el("kModAutoMix");
      if (mAutoMix) {
        mAutoMix.addEventListener("click", () => {
          const cur = !(app.state.modules && app.state.modules.AutoMix === false);
          postModules({ autoMix: !cur });
        });
      }
      const mLite = app.el("kModLiteMode");
      if (mLite) {
        mLite.addEventListener("click", () => {
          const cur = !!(app.state.modules && app.state.modules.LiteMode);
          postModules({ liteMode: !cur });
        });
      }
    }
  });
})();
