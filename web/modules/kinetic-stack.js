(() => {
  let currentPlan = null;
  let renderedSig = "";

  function buildKineticBeatGroups(app, wordTimings, lineIndex) {
    const groups = [];
    const maxPerBeat = wordTimings.length <= 5 ? wordTimings.length : 4;
    for (let i = 0; i < wordTimings.length; i += maxPerBeat) {
      const slice = wordTimings.slice(i, i + maxPerBeat);
      const startMs = slice[0].timeMs;
      groups.push({
        sig: `${lineIndex}:${i}`,
        startMs,
        rows: layoutWordsIntoRows(slice, lineIndex + i)
      });
    }
    return groups;
  }

  function layoutWordsIntoRows(words, seed) {
    const rows = [];
    let i = 0;
    while (i < words.length) {
      const remaining = words.length - i;
      let take = 1;
      if (remaining === 2 && words[i].text.length <= 4 && words[i + 1].text.length <= 6 && seed % 2 === 0) {
        take = 2;
      } else if (remaining >= 3 && words[i].text.length <= 4 && words[i + 1].text.length <= 4 && rows.length === 0) {
        take = 2;
      }
      rows.push(words.slice(i, i + take));
      i += take;
    }

    const totalRows = rows.length;
    return rows.map((rowWords, rIdx) => {
      const isLastRow = rIdx === totalRows - 1;
      return rowWords.map((w, wIdx) => {
        const clean = w.text.replace(/[^\w]/g, "").toLowerCase();
        const isLastWord = isLastRow && wIdx === rowWords.length - 1;
        const isEmotional = /love|heart|feel|feeling|miss|you|cry|night|dream|baby|forever|never|always|\?|!/.test(w.text.toLowerCase());
        const isTinyPunch = clean.length === 1 || (clean.length <= 2 && !isLastWord && rIdx > 0);

        let sizeClass = "k-size-md";
        if (isTinyPunch) sizeClass = "k-size-xl";
        else if (isLastWord && w.text.length <= 10) sizeClass = "k-size-lg";
        else if (rIdx === 0 && totalRows >= 3) sizeClass = "k-size-sm";
        else if (w.text.length >= 11) sizeClass = "k-size-sm";

        const isHeroPill = isLastWord && (isEmotional || (seed + rIdx) % 3 !== 1) && w.text.length <= 14;
        const isItalic = !isHeroPill && (
          /^(baby|yeah|oh|ooh|ah|with|from|like|just|all)/i.test(clean) ||
          (rIdx === 0 && wIdx === 0 && (seed + rIdx) % 3 === 1)
        );
        const isGhost = !isHeroPill && !isItalic && !isLastWord && rIdx === 0 && (seed % 6 === 0) && w.text.length >= 4;

        let emojiAccent = "";
        if (/love|heart|feel|feeling/.test(clean)) emojiAccent = "♥";
        else if (/baby|girl|boy|miss/.test(clean) && isLastWord) emojiAccent = "✨";
        else if (/night|moon|star|dream/.test(clean) && isLastWord) emojiAccent = "✦";
        else if (/fire|burn|hot/.test(clean) && isLastWord) emojiAccent = "🔥";
        else if (/cry|rain|tear/.test(clean) && isLastWord) emojiAccent = "💧";
        else if (isHeroPill && /\?$/.test(w.text)) emojiAccent = "♥";

        const tilt = !isHeroPill && (seed + rIdx + wIdx) % 4 === 1 ? "k-tilt-l" :
                     !isHeroPill && (seed + rIdx + wIdx) % 4 === 3 ? "k-tilt-r" : "";

        return { text: w.text, timeMs: w.timeMs, sizeClass, isHeroPill, isItalic, isGhost, emojiAccent, tilt };
      });
    });
  }

  function mountKineticBeat(canvas, beat) {
    canvas.querySelectorAll(":scope > :not(.kinetic-phrase)").forEach((el) => el.remove());
    const oldPhrases = canvas.querySelectorAll(".kinetic-phrase");
    oldPhrases.forEach((old) => {
      old.classList.add("is-ghost-exit");
      setTimeout(() => { if (old.parentNode) old.remove(); }, 420);
    });

    const phrase = document.createElement("div");
    phrase.className = "kinetic-phrase";

    beat.rows.forEach((row) => {
      const rowDiv = document.createElement("div");
      rowDiv.className = "k-row";
      row.forEach((w) => {
        const span = document.createElement("span");
        span.className = [
          "k-word",
          w.sizeClass,
          w.isHeroPill ? "k-pill-hero" : "",
          w.isItalic ? "k-italic" : "",
          w.isGhost ? "k-ghost" : "",
          w.tilt
        ].filter(Boolean).join(" ");
        span.dataset.timeMs = String(Math.round(w.timeMs));

        if (w.emojiAccent) {
          const icon = document.createElement("span");
          icon.className = w.emojiAccent === "♥" ? "k-heart" : "k-emoji-accent";
          icon.textContent = w.emojiAccent;
          if (w.emojiAccent === "♥") {
            icon.style.opacity = "0";
            icon.style.transition = "opacity 0.22s ease";
          }
          rowDiv.appendChild(icon);
        }

        span.textContent = w.text;
        rowDiv.appendChild(span);
      });
      phrase.appendChild(rowDiv);
    });

    canvas.appendChild(phrase);
  }

  window.YtmApp.KineticStackRenderer = {
    reset() {
      renderedSig = "";
      currentPlan = null;
    },
    render(app, lyricsDoc, activeIdx, posMs, canvas) {
      const line = lyricsDoc.Lines[activeIdx];
      const lineSig = `${lyricsDoc.TrackKey}:${activeIdx}`;
      if (!currentPlan || currentPlan.lineSig !== lineSig) {
        const timings = app.buildLineWordTimings(line);
        currentPlan = { lineSig, beats: buildKineticBeatGroups(app, timings, activeIdx) };
      }

      const beats = currentPlan.beats;
      let activeBeat = beats[0];
      for (let b = 0; b < beats.length; b++) {
        if (posMs >= beats[b].startMs) activeBeat = beats[b];
      }

      const beatSig = `${lineSig}:${activeBeat.sig}`;
      if (renderedSig !== beatSig) {
        renderedSig = beatSig;
        mountKineticBeat(canvas, activeBeat);
      }

      const wordEls = canvas.querySelectorAll(".kinetic-phrase:not(.is-ghost-exit) .k-word");
      wordEls.forEach((wEl) => {
        const wt = Number(wEl.dataset.timeMs || 0);
        if (posMs >= wt - 35 && !wEl.classList.contains("is-visible")) {
          wEl.classList.add("is-visible");
          const prev = wEl.previousElementSibling;
          if (prev && (prev.classList.contains("k-heart") || prev.classList.contains("k-emoji-accent"))) {
            prev.classList.add("is-visible");
            prev.style.opacity = "1";
          }
          app.boostBeat(0.55);
        }
      });
    }
  };
})();
