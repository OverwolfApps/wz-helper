// Game Helper — background controller (WebSocket client).
//
// The app no longer loads the native DLL. Instead the elevated background agent
// (GameHelper.Console.exe, run as an admin scheduled task) hosts a WebSocket server and does
// all the privileged work — including the ETW UDP game-server detection that Overwolf itself can't
// do unelevated. This window just connects, fans events out to the UI windows, and relays GEP
// hints back to the agent.

const WS_URL = 'ws://127.0.0.1:17999/';
const EVENT_BUFFER_MAX = 500;
const RECONNECT_MS = 3000;

const GEP_QUEUE_MAX = 100;
const FRAME_INTERVAL_MS = 800;   // how often we push a game frame to the agent for OCR

const state = {
  ws: null,
  connected: false,
  events: [],
  latest: new Map(),   // name -> most-recent entry; never evicted, so rare state (party code,
                       // server, match state) survives the ring's FIFO churn for late-opening windows
  reconnectTimer: null,
  gepQueue: [],   // GEP hints captured while the socket is down, flushed on connect
  frameTimer: null,
  frameBusy: false,
  centralSettings: null,
};
window.wzh = state; // UI windows read recent events via overwolf.windows.getMainWindow()

function connect() {
  clearTimeout(state.reconnectTimer);
  try {
    const ws = new WebSocket(WS_URL);
    state.ws = ws;

    ws.onopen = () => {
      state.connected = true;
      console.log('[wzh] connected to agent', WS_URL);
      ws.send(JSON.stringify({ type: 'hello' })); // request backlog
      flushGepQueue();
      broadcast('agent-status', { connected: true });
    };

    ws.onmessage = (msg) => {
      let evt;
      try { evt = JSON.parse(msg.data); } catch { return; }
      onHelperEvent(evt.name, evt);
    };

    ws.onclose = () => {
      state.connected = false;
      broadcast('agent-status', { connected: false });
      scheduleReconnect();
    };
    ws.onerror = () => { try { ws.close(); } catch {} };
  } catch (e) {
    scheduleReconnect();
  }
}

function scheduleReconnect() {
  clearTimeout(state.reconnectTimer);
  state.reconnectTimer = setTimeout(connect, RECONNECT_MS);
}

function onHelperEvent(name, data) {
  const entry = { name, data: data.data || data, at: Date.now() };
  state.events.push(entry);
  if (state.events.length > EVENT_BUFFER_MAX) state.events.shift();
  state.latest.set(name, entry);   // keep the last of every type regardless of ring churn
  broadcast('helper-event', entry);
  maybeForwardNotification(name, entry.data);
}

// --- Optional: forward curated events to the shared "Notifications" Overwolf app -----------------
// When enabled (log window toggle → localStorage), a small curated set of events is POSTed to the
// Notifications app's local HTTP endpoint as on-screen toasts. Everything still flows to our own
// windows regardless; this is purely an extra sink. Off by default.
const NOTIFY_LS_ENABLED = 'wzh_notify_enabled', NOTIFY_LS_PORT = 'wzh_notify_port';

function maybeForwardNotification(name, d) {
  try {
    let p = parseInt(localStorage.getItem(NOTIFY_LS_PORT), 10);
    if (p === 61234) {
      p = 60234;
      localStorage.setItem(NOTIFY_LS_PORT, '60234');
    }
    const s = state.centralSettings || {
      notifyPort: p || 60234
    };
    const n = notificationFor(name, d);
    if (!n) return;
    fetch(`http://localhost:${s.notifyPort}/notify`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ 
        app: 'Game Helper', 
        icon: chrome.runtime.getURL('img/icon_256.png'),
        ...n 
      }),
    }).catch(() => {});   // Notifications app not running → silently skip
  } catch {}
}

// Map a Game Helper event to a notification, or null to skip. Curated to the genuinely
// notification-worthy, low-frequency events (no per-frame CV / perf spam).
function notificationFor(name, d) {
  if (!d) return null;
  switch (name) {
    case 'GAME_SERVER_CONNECTED':
      if (!d.isLikelyVPN) return null;   // only warn on suspicious (VPN/proxied) game servers
      return { type: 'warning', title: 'VPN/proxied game server',
        message: [d.city || d.ip, d.pingMs >= 0 ? `${d.pingMs}ms` : '', d.asnOrg].filter(Boolean).join(' · ') };
    case 'MATCH_STATE_CHANGED':
      if (d.phase === 'started') return { type: 'success', title: 'Match started', message: '' };
      if (d.phase === 'ended')   return { type: 'info', title: 'Match ended', message: '' };
      return null;
    //#region PartyCode (disabled: party codes no longer exist in the game; uncomment to re-enable)
    // case 'PARTY_CODE_CHANGED':
    //   return d.code ? { type: 'info', title: 'Party code', message: d.code } : null;
    //#endregion
    case 'GAME_STATUS_CHANGED':
      if (d.change === 'summary' && d.ok === false)
        return { type: 'warning', title: 'Call of Duty status', message: `${d.activeIssues} active issue${d.activeIssues === 1 ? '' : 's'}` };
      if (d.change === 'issue_started')
        return { type: 'warning', title: d.gameTitle || 'CoD status', message: 'Outage reported' };
      return null;
    case 'GAME_VERSION_CHANGED':
      return d.previous ? { type: 'info', title: 'Game updated', message: d.version || d.raw || '' } : null;
    default:
      return null;
  }
}

// Backfill for late-opening windows: the recent ring (for history/roster deltas) plus the last of
// every event type that the ring may have already evicted, chronologically ordered. A rare event
// (e.g. PARTY_CODE_CHANGED) is thus always replayed even if thousands of chatty events buried it.
function backfill() {
  const seen = new Set(state.events);
  const extra = [...state.latest.values()].filter(e => !seen.has(e));
  return extra.concat(state.events).sort((a, b) => a.at - b.at);
}
state.backfill = backfill;

function broadcast(id, content) {
  for (const win of ['log', 'hud', 'in_game', 'players']) {
    overwolf.windows.sendMessage(win, id, content, () => {});
  }
}

// --- GEP hints relayed to the agent over the same socket -----------------------------------
// The Overwolf app is the only side that can observe GEP, so it ingests those events and forwards
// them into the agent's stream (which then logs and re-broadcasts them) — giving both sides access.
// Hints captured while the socket is down are queued and flushed on reconnect.
function sendGep(name, data) {
  const frame = JSON.stringify({ type: 'gep', name, data });
  if (state.connected && state.ws && state.ws.readyState === WebSocket.OPEN) {
    try { state.ws.send(frame); return; } catch (e) { /* fall through to queue */ }
  }
  state.gepQueue.push({ frame, at: Date.now() });
  if (state.gepQueue.length > GEP_QUEUE_MAX) state.gepQueue.shift();
}

// Hints older than this are dropped on reconnect: a stale "kill" would otherwise trigger a sound
// cue long after the fact (e.g. after the agent restarted).
const GEP_QUEUE_MAX_AGE_MS = 10000;

function flushGepQueue() {
  const cutoff = Date.now() - GEP_QUEUE_MAX_AGE_MS;
  while (state.gepQueue.length && state.ws && state.ws.readyState === WebSocket.OPEN) {
    const item = state.gepQueue.shift();
    if (item.at < cutoff) continue;
    try { state.ws.send(item.frame); }
    catch (e) { state.gepQueue.unshift(item); break; }
  }
}

// Ask the agent to replay buffered events we may have missed. max = a number (last N) or 'all'
// (default). Replayed events arrive on the normal onmessage path, so they render like live ones.
// UI windows call this via overwolf.windows.getMainWindow().wzh.requestEvents(N).
function requestEvents(max) {
  if (!state.ws || state.ws.readyState !== WebSocket.OPEN) return false;
  try { state.ws.send(JSON.stringify({ type: 'list_events', max: (max == null ? 'all' : max) })); return true; }
  catch (e) { return false; }
}
state.requestEvents = requestEvents;

function wireGep() {
  try {
    registerCodGep((gepName, gepData) => sendGep(gepName, gepData));
  } catch (e) { console.warn('[wzh] gep register failed', e); }
}

// --- Game-only frame capture -> agent -----------------------------------------------------
// Overwolf's screenshot API captures the GAME surface, NOT our overlay windows, so the agent
// OCRs the game only (no feedback loop from our own overlays). GDI on the agent would grab them.
function startFramePush() {
  if (state.frameTimer) return;
  state.frameTimer = setInterval(captureAndPush, FRAME_INTERVAL_MS);
}

function captureAndPush() {
  if (!state.connected || !state.ws || state.frameBusy) return;
  state.frameBusy = true;
  try {
    overwolf.media.getScreenshotUrl({ roundAwayFromZero: false }, (res) => {
      if (!res || res.status !== 'success' || !res.url) {
        state.frameFails = (state.frameFails || 0) + 1;
        if (state.frameFails === 1) console.warn('[wzh][frame] getScreenshotUrl failed: ' + JSON.stringify(res));
        // DX12/Vulkan games don't support in-memory screenshots — the agent uses GDI instead. Stop trying.
        if (state.frameFails >= 3 && state.frameTimer) {
          clearInterval(state.frameTimer); state.frameTimer = null;
          console.warn('[wzh][frame] disabling frame push (agent uses GDI capture for this game).');
        }
        state.frameBusy = false; return;
      }
      const img = new Image();
      img.onload = () => {
        try {
          const canvas = document.createElement('canvas');
          canvas.width = img.naturalWidth; canvas.height = img.naturalHeight;
          canvas.getContext('2d').drawImage(img, 0, 0);
          let dataUrl;
          try { dataUrl = canvas.toDataURL('image/jpeg', 0.7); }
          catch (e) { console.error('[wzh][frame] toDataURL failed (canvas tainted?): ' + e.message); state.frameBusy = false; return; }
          if (state.connected && state.ws && state.ws.readyState === WebSocket.OPEN) {
            state.ws.send(JSON.stringify({ type: 'frame', data: dataUrl }));
            if (!state.frameLogged) { state.frameLogged = true; console.log(`[wzh][frame] first frame sent ${img.naturalWidth}x${img.naturalHeight}, ${dataUrl.length} chars`); }
          }
        } catch (e) { console.error('[wzh][frame] draw failed: ' + e.message); }
        state.frameBusy = false;
      };
      img.onerror = () => { console.error('[wzh][frame] image load failed for ' + res.url); state.frameBusy = false; };
      img.src = res.url;
    });
  } catch (e) { console.error('[wzh][frame] getScreenshotUrl threw: ' + e.message); state.frameBusy = false; }
}

function main() {
  connectToSettingsManager();
  connect();
  wireGep();
  startFramePush();
  for (const w of ['log', 'hud', 'players']) {
    overwolf.windows.obtainDeclaredWindow(w, (r) => {
      if (r.status === 'success') overwolf.windows.restore(r.window.id, () => {});
    });
  }
}

const WZH_SCHEMA = [
  {
    key: "wzh_opacity",
    label: "HUD Opacity",
    description: "Adjust opacity/alpha level of the Game Helper overlays.",
    type: "slider",
    category: "HUD",
    min: 20,
    max: 100,
    step: 5,
    unit: "%",
    default: 90
  },
  {
    key: "wzh_notify_port",
    label: "Notifications Service Port",
    description: "Port where the shared Notifications server is listening.",
    type: "number",
    category: "Alerts",
    default: 60234
  },
  //#region PartyCode (disabled: party codes no longer exist in the game; uncomment to re-enable)
  // {
  //   key: "wzh_partycode",
  //   label: "Squad Party Code",
  //   description: "Your active Warzone lobby/party code.",
  //   type: "text",
  //   category: "Gameplay",
  //   default: ""
  // },
  //#endregion
  {
    key: "autoLaunch",
    label: "Start with Overwolf",
    description: "Automatically start this app when the Overwolf client starts.",
    type: "checkbox",
    category: "Lifecycle",
    default: true
  },
  {
    key: "closeOnGameExit",
    label: "Close on Game Exit",
    description: "Shut down this app automatically when Call of Duty: Warzone is closed.",
    type: "checkbox",
    category: "Lifecycle",
    default: false
  }
];

function connectToSettingsManager() {
  const appName = 'Warzone Helper';
  let smWs = null;
  const _connect = () => {
    try {
      smWs = new WebSocket('ws://127.0.0.1:60236');
      smWs.onopen = () => {
        console.log('[wz-helper] Connected to Settings Manager WebSocket.');
        smWs.send(JSON.stringify({ event: 'register', app: appName, icon: 'img/icon_256.png', settings: WZH_SCHEMA }));
      };
      smWs.onmessage = (event) => {
        try {
          const data = JSON.parse(event.data);
          if (data && data.event === 'settings-changed' && data.app === appName) {
            console.log('[wz-helper] WS Settings update received:', JSON.stringify(data.values));
            applySettingsUpdate(data.values);
          }
        } catch (e) {
          console.error('[wz-helper] Error parsing WS message:', e);
        }
      };
      smWs.onclose = () => {
        console.warn('[wz-helper] Settings Manager WS disconnected. Reconnecting in 5s...');
        setTimeout(_connect, 5000);
      };
      smWs.onerror = () => {
        if (smWs) smWs.close();
      };
    } catch (err) {
      console.error('[wz-helper] failed to connect to Settings Manager WS:', err);
      setTimeout(_connect, 5000);
    }
  };
  _connect();
}

function applySettingsUpdate(vals) {
  if (!vals) return;
  const oldOpacity = state.centralSettings ? state.centralSettings.wzh_opacity : 90;
  const newOpacity = parseInt(vals.wzh_opacity, 10) || 90;

  //#region PartyCode (disabled; uncomment to re-enable, plus the wzh_partycode line and block below)
  // const oldCode = state.centralSettings ? state.centralSettings.wzh_partycode : "";
  // const newCode = vals.wzh_partycode || "";
  //#endregion

  state.centralSettings = {
    wzh_opacity: newOpacity,
    notifyPort: parseInt(vals.wzh_notify_port || vals.notifyPort, 10) || 60234,
    // wzh_partycode: newCode,   // PartyCode (disabled)
    autoLaunch: vals.autoLaunch !== false,
    closeOnGameExit: vals.closeOnGameExit === true
  };

  // If opacity changed, tell all windows
  if (newOpacity !== oldOpacity) {
    localStorage.setItem('wzh_opacity', String(newOpacity));
    for (const w of ['log', 'hud', 'players']) {
      overwolf.windows.sendMessage(w, 'set-opacity', { v: newOpacity }, () => {});
    }
  }

  //#region PartyCode (disabled; uncomment to re-enable)
  // // If party code changed, tell hud
  // if (newCode !== oldCode) {
  //   localStorage.setItem('wzh_partycode', newCode);
  //   overwolf.windows.sendMessage('hud', 'set-partycode', { v: newCode }, () => {});
  // }
  //#endregion
}

overwolf.windows.onMessageReceived.addListener((msg) => {
  if (msg.id === 'shutdown-app') {
    console.log('[wz-helper] Received shutdown command from Settings Manager.');
    window.close();
  } else if (msg.id === 'set-autostart') {
    console.log('[wz-helper] Received set-autostart command from Settings Manager:', msg.content.enabled);
    overwolf.settings.setExtensionSettings({ auto_launch_with_overwolf: msg.content.enabled !== false }, () => {});
  }
});

main();
