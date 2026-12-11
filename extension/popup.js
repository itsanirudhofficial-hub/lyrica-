let currentVisible = true;

function refresh() {
  chrome.runtime.sendMessage({ type: "POPUP_STATUS" }, (resp) => {
    const dot = document.getElementById("dot");
    const txt = document.getElementById("statusText");
    if (!resp || !resp.connected) {
      dot.className = "dot err";
      txt.textContent = "Desktop app not running. Launch YtmLyrics.exe (launch.bat).";
      return;
    }

    dot.className = "dot ok";
    const s = resp.state;
    if (s && s.overlay) {
      currentVisible = !!s.overlay.Visible;
      document.getElementById("btnToggleOverlay").textContent =
        currentVisible ? "Hide Mini Overlay" : "Show Mini Overlay";
    }
    if (s && s.track && s.track.HasTrack) {
      txt.textContent = `Synced (${s.track.SyncSource === "extension" ? "Extension" : "Windows Media"}): ${s.track.Title} — ${s.track.Artist}`;
    } else {
      txt.textContent = "Connected. Play a song on music.youtube.com.";
    }
  });
}

document.getElementById("btnOpenApp").addEventListener("click", () => {
  chrome.runtime.sendMessage({ type: "OPEN_APP" });
});

document.getElementById("btnToggleOverlay").addEventListener("click", () => {
  chrome.runtime.sendMessage({ type: "TOGGLE_OVERLAY", visible: !currentVisible }, () => {
    refresh();
  });
});

refresh();
