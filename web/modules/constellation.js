(() => {
  let constellationPlan = null;
  let renderedSig = "";
  let camState = { x: 0, y: 0, z: 1.05 };

  function seededRand(seed) {
    let s = (seed * 9301 + 49297) % 233280;
    return () => {
      s = (s * 9301 + 49297) % 233280;
      return s / 233280;
    };
  }

  function buildConstellationCluster(app, lyricsDoc, activeIdx) {
    const lines = lyricsDoc.Lines;
    let startIdx = activeIdx;
    let combined = [];

    if (activeIdx > 0) {
      const prev = lines[activeIdx - 1];
      const prevWords = prev && prev.Text ? app.buildLineWordTimings(prev) : [];
      const curWords = app.buildLineWordTimings(lines[activeIdx]);
      if (
        prevWords.length > 0 &&
        prevWords.length <= 5 &&
        curWords.length <= 5 &&
        prevWords.length + curWords.length <= 10 &&
        lines[activeIdx].TimeMs - prev.TimeMs < 4600 &&
        activeIdx % 2 === 1
      ) {
        startIdx = activeIdx - 1;
        combined = prevWords.concat(curWords);
      }
    }

    if (combined.length === 0) {
      const curWords = app.buildLineWordTimings(lines[activeIdx]);
      const next = activeIdx + 1 < lines.length ? lines[activeIdx + 1] : null;
      const nextWords = next && next.Text ? app.buildLineWordTimings(next) : [];
      if (
        curWords.length <= 5 &&
        nextWords.length > 0 &&
        nextWords.length <= 5 &&
        curWords.length + nextWords.length <= 10 &&
        next.TimeMs - lines[activeIdx].TimeMs < 4600 &&
        activeIdx % 2 === 0
      ) {
        combined = curWords.concat(nextWords);
      } else {
        combined = curWords;
      }
    }

    if (startIdx > 0 && combined.length > 0 && combined.length <= 9) {
      const prevLine = lines[startIdx - 1];
      if (prevLine && prevLine.Text && prevLine.Text.trim()) {
        const prevTokens = app.buildLineWordTimings(prevLine);
        if (prevTokens.length > 0) {
          const bridgeWord = prevTokens[prevTokens.length - 1];
          combined = [{ text: bridgeWord.text, timeMs: combined[0].timeMs - 10, isBridge: true }].concat(combined);
        }
      }
    }

    if (combined.length > 10) {
      const chunkSize = 8;
      const chunks = [];
      for (let i = 0; i < combined.length; i += chunkSize) {
        const slice = combined.slice(i, i + chunkSize);
        chunks.push({
          sig: `c:${lyricsDoc.TrackKey}:${startIdx}:${i}`,
          startMs: slice[0].timeMs,
          nodes: layoutConstellationNodes(slice, startIdx * 31 + i)
        });
      }
      return chunks;
    }

    return [{
      sig: `c:${lyricsDoc.TrackKey}:${startIdx}`,
      startMs: combined[0] ? combined[0].timeMs : 0,
      nodes: layoutConstellationNodes(combined, startIdx * 37 + combined.length)
    }];
  }

  function layoutConstellationNodes(words, seed) {
    const rand = seededRand(seed + 17);
    const n = words.length;
    if (n === 0) return [];
    const points = [];
    for (let i = 0; i < n; i++) {
      const t = n === 1 ? 0.5 : i / (n - 1);
      let x = 10 + t * 80 + (rand() - 0.5) * 9;
      if (n >= 7 && i >= Math.floor(n * 0.6) && i < n - 1 && rand() > 0.48) x -= 11;
      x = Math.max(8, Math.min(92, x));

      const wave = i % 2 === 0 ? 58 + rand() * 22 : 20 + rand() * 24;
      const y = Math.max(17, Math.min(83, wave + (rand() - 0.5) * 10));
      const labelPos = y < 34 ? "pos-bottom" : y > 68 ? "pos-top" : (i % 2 === 0 ? "pos-top" : "pos-bottom");
      points.push({ text: words[i].text, timeMs: words[i].timeMs, isBridge: !!words[i].isBridge, x, y, labelPos });
    }
    return points;
  }

  function mountConstellation(app, canvas, cluster) {
    canvas.querySelectorAll(":scope > :not(.constellation-wrap)").forEach((el) => el.remove());
    const oldWraps = canvas.querySelectorAll(".constellation-wrap");
    oldWraps.forEach((old) => {
      old.classList.add("is-exiting");
      setTimeout(() => { if (old.parentNode) old.remove(); }, 370);
    });

    const wrap = document.createElement("div");
    wrap.className = "constellation-wrap";

    const cam = document.createElement("div");
    cam.className = "constellation-camera";
    cam.style.transform = `translate(${camState.x.toFixed(2)}%, ${camState.y.toFixed(2)}%) scale(${camState.z.toFixed(3)})`;

    const svgNS = "http://www.w3.org/2000/svg";
    const svg = document.createElementNS(svgNS, "svg");
    svg.setAttribute("class", "c-svg");
    svg.setAttribute("viewBox", "0 0 1000 500");
    svg.setAttribute("preserveAspectRatio", "none");

    const dustRand = seededRand(cluster.nodes.length * 13 + 7);
    for (let d = 0; d < 16; d++) {
      const c = document.createElementNS(svgNS, "circle");
      c.setAttribute("class", "c-dust");
      c.setAttribute("cx", String(Math.round(40 + dustRand() * 920)));
      c.setAttribute("cy", String(Math.round(30 + dustRand() * 440)));
      c.setAttribute("r", (0.8 + dustRand() * 1.1).toFixed(1));
      c.style.animationDelay = (dustRand() * 3).toFixed(2) + "s";
      svg.appendChild(c);
    }

    const nodes = cluster.nodes;
    for (let i = 0; i < nodes.length - 1; i++) {
      const a = nodes[i], b = nodes[i + 1];
      const x1 = a.x * 10, y1 = a.y * 5;
      const x2 = b.x * 10, y2 = b.y * 5;
      const len = Math.hypot(x2 - x1, y2 - y1);

      const line = document.createElementNS(svgNS, "line");
      line.setAttribute("class", "c-edge");
      line.setAttribute("x1", x1.toFixed(1));
      line.setAttribute("y1", y1.toFixed(1));
      line.setAttribute("x2", x2.toFixed(1));
      line.setAttribute("y2", y2.toFixed(1));
      line.style.strokeDasharray = String(len.toFixed(1));
      line.style.strokeDashoffset = String(len.toFixed(1));
      line.dataset.len = String(len.toFixed(1));
      svg.appendChild(line);
    }
    cam.appendChild(svg);

    nodes.forEach((n) => {
      const nodeDiv = document.createElement("div");
      nodeDiv.className = "c-node-group" + (n.isBridge ? " is-reached" : "");
      nodeDiv.style.left = n.x.toFixed(2) + "%";
      nodeDiv.style.top = n.y.toFixed(2) + "%";
      nodeDiv.innerHTML = `
        <div class="c-star-wrap">
          <svg class="c-star" viewBox="0 0 24 24">
            <path d="M12 0 Q12 12 24 12 Q12 12 12 24 Q12 12 0 12 Q12 12 12 0 Z"/>
          </svg>
        </div>
        <span class="c-label ${n.labelPos}">${app.escapeHtml(n.text)}</span>`;
      cam.appendChild(nodeDiv);
    });

    wrap.appendChild(cam);
    canvas.appendChild(wrap);
  }

  window.YtmApp.ConstellationRenderer = {
    reset() {
      renderedSig = "";
      constellationPlan = null;
      camState = { x: 0, y: 0, z: 1.05 };
    },
    render(app, lyricsDoc, activeIdx, posMs, canvas) {
      const lineSig = `${lyricsDoc.TrackKey}:${activeIdx}`;
      if (!constellationPlan || constellationPlan.lineSig !== lineSig) {
        constellationPlan = { lineSig, clusters: buildConstellationCluster(app, lyricsDoc, activeIdx) };
      }

      const clusters = constellationPlan.clusters;
      let activeCluster = clusters[0];
      for (let i = 0; i < clusters.length; i++) {
        if (posMs >= clusters[i].startMs - 40) activeCluster = clusters[i];
      }

      if (renderedSig !== activeCluster.sig) {
        renderedSig = activeCluster.sig;
        mountConstellation(app, canvas, activeCluster);
      }

      const activeWrap = canvas.querySelector(".constellation-wrap:not(.is-exiting)");
      if (!activeWrap) return;

      const nodes = activeCluster.nodes;
      let currentIdx = -1;
      for (let i = 0; i < nodes.length; i++) {
        if (posMs >= nodes[i].timeMs - 35) currentIdx = i;
      }

      const nodeEls = activeWrap.querySelectorAll(".c-node-group");
      const edgeEls = activeWrap.querySelectorAll(".c-edge");

      nodeEls.forEach((elNode, idx) => {
        const reached = idx <= currentIdx || nodes[idx].isBridge;
        const isCur = idx === currentIdx && !nodes[idx].isBridge;
        const wasCur = elNode.classList.contains("is-current");
        elNode.classList.toggle("is-reached", reached);
        elNode.classList.toggle("is-current", isCur);
        if (isCur && !wasCur) app.boostBeat(0.55);
      });

      edgeEls.forEach((edge, idx) => {
        const srcNode = nodes[idx];
        const dstNode = nodes[idx + 1];
        const len = Number(edge.dataset.len || 100);
        let progress = 0;
        if (posMs >= dstNode.timeMs - 35) progress = 1;
        else if (posMs > srcNode.timeMs) {
          const span = Math.max(80, (dstNode.timeMs - 35) - srcNode.timeMs);
          progress = Math.max(0, Math.min(1, (posMs - srcNode.timeMs) / span));
        }
        const isActiveBeam = progress > 0 && progress < 1;
        const isJustArrived = idx + 1 === currentIdx;
        edge.classList.toggle("is-drawn", progress > 0);
        edge.classList.toggle("is-active-edge", isActiveBeam || isJustArrived);
        edge.style.strokeDashoffset = (len * (1 - progress)).toFixed(1);
      });

      const cam = activeWrap.querySelector(".constellation-camera");
      if (cam && nodes.length > 0) {
        const focusIdx = currentIdx >= 0 ? currentIdx : 0;
        const focus = nodes[focusIdx];
        const targetX = (50 - focus.x) * 0.22;
        const targetY = (50 - focus.y) * 0.14;
        const targetZ = currentIdx >= 0 ? 1.12 : 1.04;
        camState.x += (targetX - camState.x) * 0.08;
        camState.y += (targetY - camState.y) * 0.08;
        camState.z += (targetZ - camState.z) * 0.06;
        cam.style.transform = `translate(${camState.x.toFixed(2)}%, ${camState.y.toFixed(2)}%) scale(${camState.z.toFixed(3)})`;
      }
    }
  };
})();
