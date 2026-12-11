const BASE_URL = "http://127.0.0.1:41937";
let lastBridgeOk = false;

async function postJson(path, body) {
  const resp = await fetch(BASE_URL + path, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(body || {})
  });
  if (!resp.ok) throw new Error("HTTP " + resp.status);
  return await resp.json();
}

chrome.runtime.onMessage.addListener((msg, sender, sendResponse) => {
  if (!msg || !msg.type) return;

  if (msg.type === "YTM_STATE") {
    postJson("/api/ext/state", msg.payload)
      .then((data) => {
        lastBridgeOk = true;
        sendResponse({ ok: true, commands: (data && data.commands) || [] });
      })
      .catch(() => {
        lastBridgeOk = false;
        sendResponse({ ok: false, commands: [] });
      });
    return true;
  }

  if (msg.type === "POPUP_STATUS") {
    fetch(BASE_URL + "/api/state")
      .then((r) => r.json())
      .then((data) => sendResponse({ connected: true, state: data }))
      .catch(() => sendResponse({ connected: false, state: null }));
    return true;
  }

  if (msg.type === "OPEN_APP") {
    postJson("/api/app/open", {})
      .then(() => sendResponse({ ok: true }))
      .catch(() => sendResponse({ ok: false }));
    return true;
  }

  if (msg.type === "TOGGLE_OVERLAY") {
    postJson("/api/overlay", { visible: msg.visible })
      .then((d) => sendResponse({ ok: true, overlay: d.overlay }))
      .catch(() => sendResponse({ ok: false }));
    return true;
  }
});
