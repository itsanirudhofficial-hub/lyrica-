(() => {
  let edgePhase = 0;
  let lastEdgeTime = performance.now();

  function drawMovingEdgeBorder(app, meter) {
    const edgeWrap = app.el("kineticEdgeGlow");
    const enabled = !(app.state.modules && app.state.modules.EdgeLighting === false);
    if (edgeWrap) edgeWrap.style.display = enabled ? "block" : "none";
    if (!enabled) return;

    const stage = app.el("kineticStage");
    if (!stage || !stage.classList.contains("is-open")) return;

    const canvas = app.el("edgeGlowCanvas");
    if (!canvas) return;
    const now = performance.now();
    const dt = Math.min(0.05, Math.max(0.001, (now - lastEdgeTime) / 1000));
    lastEdgeTime = now;

    const w = window.innerWidth;
    const h = window.innerHeight;
    if (w < 40 || h < 40) return;

    const lite = !!app.isLiteGpu;
    const dpr = lite ? 1 : Math.min(1.5, window.devicePixelRatio || 1);
    const pw = Math.round(w * dpr);
    const ph = Math.round(h * dpr);
    if (canvas.width !== pw || canvas.height !== ph) {
      canvas.width = pw;
      canvas.height = ph;
    }

    const ctx = canvas.getContext("2d");
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    ctx.clearRect(0, 0, w, h);

    const cs = getComputedStyle(stage);
    const glowColor = (cs.getPropertyValue("--k-glow") || "#38BDF8").trim();
    const primaryColor = (cs.getPropertyValue("--k-primary") || "#F5F6FA").trim();

    const e = meter.e;
    const b = meter.b;
    const isPlaying = !!(app.state.track && app.state.track.HasTrack && app.state.track.IsPlaying);

    const speed = (isPlaying ? 0.14 : 0.04) + e * 0.52 + b * 0.95;
    edgePhase = (edgePhase + dt * speed) % 1;

    const pad = 5;
    const bw = w - pad * 2;
    const bh = h - pad * 2;
    const r = 20;
    const perimeter = 2 * ((bw - 2 * r) + (bh - 2 * r)) + 2 * Math.PI * r;

    function traceRoundedRect() {
      ctx.beginPath();
      ctx.moveTo(pad + r, pad);
      ctx.lineTo(pad + bw - r, pad);
      ctx.arcTo(pad + bw, pad, pad + bw, pad + r, r);
      ctx.lineTo(pad + bw, pad + bh - r);
      ctx.arcTo(pad + bw, pad + bh, pad + bw - r, pad + bh, r);
      ctx.lineTo(pad + r, pad + bh);
      ctx.arcTo(pad, pad + bh, pad, pad + bh - r, r);
      ctx.lineTo(pad, pad + r);
      ctx.arcTo(pad, pad, pad + r, pad, r);
      ctx.closePath();
    }

    ctx.save();
    ctx.lineCap = "round";
    ctx.lineJoin = "round";

    // 1. Subtle breathing perimeter trace
    traceRoundedRect();
    ctx.setLineDash([]);
    ctx.strokeStyle = glowColor;
    ctx.globalAlpha = 0.14 + e * 0.24 + b * 0.24;
    ctx.lineWidth = 1.2 + e * 1.4 + b * 1.6;
    if (!lite) {
      ctx.shadowColor = glowColor;
      ctx.shadowBlur = 10 + e * 16 + b * 24;
    } else {
      ctx.shadowBlur = 0;
    }
    ctx.stroke();

    // 2. Main orbiting glowing light ribbon
    const beam1Len = Math.max(40, perimeter * (0.12 + e * 0.15 + b * 0.12));
    traceRoundedRect();
    ctx.setLineDash([beam1Len, perimeter - beam1Len]);
    ctx.lineDashOffset = -(edgePhase * perimeter);
    ctx.strokeStyle = glowColor;
    ctx.globalAlpha = 0.65 + e * 0.25 + b * 0.35;
    ctx.lineWidth = 2.4 + e * 2.2 + b * 3.8;
    ctx.shadowColor = glowColor;
    ctx.shadowBlur = lite ? (4 + b * 8) : (18 + e * 22 + b * 34);
    ctx.stroke();

    if (!lite) {
      // 3. Opposite-phase primary highlight comet
      const beam2Len = Math.max(30, perimeter * (0.08 + e * 0.11 + b * 0.10));
      traceRoundedRect();
      ctx.setLineDash([beam2Len, perimeter - beam2Len]);
      ctx.lineDashOffset = -(((edgePhase + 0.5) % 1) * perimeter);
      ctx.strokeStyle = primaryColor;
      ctx.globalAlpha = 0.45 + e * 0.30 + b * 0.35;
      ctx.lineWidth = 2.0 + e * 1.6 + b * 3.0;
      ctx.shadowColor = glowColor;
      ctx.shadowBlur = 16 + e * 18 + b * 28;
      ctx.stroke();

      // 4. Fast beat spark
      const sparkLen = Math.max(18, perimeter * (0.035 + b * 0.06));
      traceRoundedRect();
      ctx.setLineDash([sparkLen, perimeter - sparkLen]);
      ctx.lineDashOffset = -(((edgePhase * 1.65 + 0.25) % 1) * perimeter);
      ctx.strokeStyle = "#FFFFFF";
      ctx.globalAlpha = 0.18 + b * 0.72;
      ctx.lineWidth = 1.8 + b * 2.8;
      ctx.shadowColor = glowColor;
      ctx.shadowBlur = 14 + b * 30;
      ctx.stroke();
    }

    ctx.restore();
  }

  window.YtmApp.registerModule("edgeLighting", {
    init(app) {
      app.on("frame", ({ meter }) => {
        const rootStyle = document.documentElement.style;
        const enabled = !(app.state.modules && app.state.modules.EdgeLighting === false);
        rootStyle.setProperty("--audio-e", enabled ? meter.e.toFixed(3) : "0");
        rootStyle.setProperty("--audio-b", enabled ? meter.b.toFixed(3) : "0");
        rootStyle.setProperty("--audio-l", enabled ? meter.l.toFixed(3) : "0");
        rootStyle.setProperty("--audio-r", enabled ? meter.r.toFixed(3) : "0");
        drawMovingEdgeBorder(app, meter);
      });
    }
  });
})();
