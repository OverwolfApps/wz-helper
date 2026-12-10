import { exec } from 'node:child_process';
import { createServer } from 'node:http';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { promisify } from 'node:util';
import Database from 'better-sqlite3';
import cors from 'cors';
import express from 'express';
import { WebSocket, WebSocketServer } from 'ws';
import dns from 'dns/promises';
import { AppEvent } from './src/types/events.js';
const execAsync = promisify(exec);

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);

const PORT = Number(process.env.PORT || 3000);
const AGENT_WS_URL = 'ws://127.0.0.1:17999/';

// Database Initialization
const db = new Database('matches.db');
db.pragma('journal_mode = WAL');

db.exec(`
CREATE TABLE IF NOT EXISTS matches (
    id TEXT PRIMARY KEY,
    start_time DATETIME,
    end_time DATETIME,
    game_mode TEXT,
    map_name TEXT
);
CREATE TABLE IF NOT EXISTS chat (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    match_id TEXT,
    channel TEXT,
    text TEXT,
    timestamp DATETIME
);
CREATE TABLE IF NOT EXISTS killfeed (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    match_id TEXT,
    text TEXT,
    timestamp DATETIME
);
CREATE TABLE IF NOT EXISTS logs (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    match_id TEXT,
    type TEXT,
    payload TEXT,
    timestamp DATETIME
);
`);

let currentMatchId: string | null = null;
let lastLobbyId: string | null = null;

const app = express();
app.use(cors());
app.use(express.static(path.join(__dirname, 'dist')));

export interface AppState {
    queue: {
        isSearching: boolean;
        statusText: string;
        gameMode: string;
        mapName: string;
    };
    match: {
        phase: string;
        lobbyId: string;
    };
    telemetry: {
        fps: number | null;
        latencyMs: number | null;
        packetLossPct: number | null;
        gpuTemp: number | null;
    };
    party: {
        code: string;
    };
    spectating: {
        name: string;
        id: string;
    };
    services: Record<
        string,
        {
            ip: string;
            port: number;
            host: string;
            countryCode: string;
            connectedAt: number;
            [key: string]: any;
        }
    >;
    process: {
        isRunning: boolean;
        pids: number[];
        commandLine: string;
        since: number | null;
    };
    gameServer: {
        isConnected: boolean;
        ip: string;
        host: string;
        city: string;
        countryCode: string;
        latitude: number | null;
        longitude: number | null;
        connectedAt: number | null;
        [key: string]: any;
    };
}

const globalState: AppState = {
    queue: {
        isSearching: false,
        statusText: 'Idle',
        gameMode: '-',
        mapName: '-',
    },
    match: { phase: '-', lobbyId: '-' },
    telemetry: {
        fps: null,
        latencyMs: null,
        packetLossPct: null,
        gpuTemp: null,
    },
    party: { code: '-' },
    partyMembers: [],
    chat: [],
    killfeed: [],
    spectating: { name: '-', id: '' },
    services: {},
    process: { isRunning: false, pids: [], commandLine: '-', since: null },
    gameServer: {
        isConnected: false,
        ip: '-',
        host: '-',
        city: '-',
        countryCode: '-',
        latitude: null,
        longitude: null,
        connectedAt: null,
    },
};

app.get('/api/state', (req, res) => {
    res.json(globalState);
});

// Prepared statements
const insertChat = db.prepare(
    'INSERT INTO chat (match_id, channel, text, timestamp) VALUES (?, ?, ?, ?)',
);
const insertKillfeed = db.prepare(
    'INSERT INTO killfeed (match_id, text, timestamp) VALUES (?, ?, ?)',
);
const insertLog = db.prepare(
    'INSERT INTO logs (match_id, type, payload, timestamp) VALUES (?, ?, ?, ?)',
);
const insertMatch = db.prepare(
    'INSERT INTO matches (id, start_time, game_mode, map_name) VALUES (?, ?, ?, ?)',
);
const updateMatchIdStmt = db.prepare('UPDATE matches SET id = ? WHERE id = ?');
const updateChatMatchIdStmt = db.prepare('UPDATE chat SET match_id = ? WHERE match_id = ?');
const updateKillfeedMatchIdStmt = db.prepare('UPDATE killfeed SET match_id = ? WHERE match_id = ?');
const updateLogsMatchIdStmt = db.prepare('UPDATE logs SET match_id = ? WHERE match_id = ?');

const endMatchStmt = db.prepare('UPDATE matches SET end_time = ? WHERE id = ?');

app.get('/api/chat', (req, res) => {
    const matchId = currentMatchId || 'lobby';
    res.json(
        db
            .prepare(
                'SELECT * FROM chat WHERE match_id = ? ORDER BY timestamp ASC',
            )
            .all(matchId),
    );
});

app.get('/api/killfeed', (req, res) => {
    const matchId = currentMatchId || 'lobby';
    res.json(
        db
            .prepare(
                'SELECT * FROM killfeed WHERE match_id = ? ORDER BY timestamp ASC',
            )
            .all(matchId),
    );
});

app.get('/api/logs', (req, res) => {
    const matchId = currentMatchId || 'lobby';
    res.json(
        db
            .prepare(
                'SELECT * FROM logs WHERE match_id = ? ORDER BY timestamp ASC',
            )
            .all(matchId),
    );
});

app.get('/api/matches', (req, res) => {
    res.json(
        db.prepare('SELECT * FROM matches ORDER BY start_time DESC').all(),
    );
});

app.get('/api/matches/:id', (req, res) => {
    const id = req.params.id;
    const matchInfo = db
        .prepare('SELECT * FROM matches WHERE id = ?')
        .get(id) as Record<string, unknown>;
    if (!matchInfo) return res.status(404).json({ error: 'Not found' });

    const chat = db
        .prepare('SELECT * FROM chat WHERE match_id = ? ORDER BY timestamp ASC')
        .all(id);
    const killfeed = db
        .prepare(
            'SELECT * FROM killfeed WHERE match_id = ? ORDER BY timestamp ASC',
        )
        .all(id);
    const logs = db
        .prepare('SELECT * FROM logs WHERE match_id = ? ORDER BY timestamp ASC')
        .all(id) as Record<string, unknown>[];

    let totalPing = 0;
    let pingSamples = 0;
    let totalFps = 0;
    let fpsSamples = 0;
    let totalLoss = 0;
    let lossSamples = 0;
    let totalGpu = 0;
    let gpuSamples = 0;

    for (const log of logs) {
        if (log.type === 'PERF_STATS') {
            try {
                const payload = JSON.parse(log.payload as string);
                if (payload.gameLatencyMs !== undefined) {
                    totalPing += payload.gameLatencyMs;
                    pingSamples++;
                }
                if (payload.fps !== undefined) {
                    totalFps += payload.fps;
                    fpsSamples++;
                }
                if (payload.packetLossPct !== undefined) {
                    totalLoss += payload.packetLossPct;
                    lossSamples++;
                }
                if (payload.gpuTemp !== undefined) {
                    totalGpu += payload.gpuTemp;
                    gpuSamples++;
                }
            } catch {}
        }
    }

    matchInfo.average_ping =
        pingSamples > 0 ? Math.round(totalPing / pingSamples) : 0;
    matchInfo.average_fps =
        fpsSamples > 0 ? Math.round(totalFps / fpsSamples) : 0;
    matchInfo.average_loss =
        lossSamples > 0 ? Math.round(totalLoss / lossSamples) : 0;
    matchInfo.average_gpu =
        gpuSamples > 0 ? Math.round(totalGpu / gpuSamples) : 0;
    res.json({ match: matchInfo, chat, killfeed, logs });
});

const server = createServer(app);
const wss = new WebSocketServer({ server });



function resetMatchState() {
    currentMatchId = null;
    globalState.match.lobbyId = '-';
}

function startMatch(lobbyId: string) {
    if (!currentMatchId && lobbyId && lobbyId !== '-' && lobbyId !== lastLobbyId) {
        currentMatchId = lobbyId;
        lastLobbyId = currentMatchId;
        insertMatch.run(
            currentMatchId,
            new Date().toISOString(),
            globalState.queue.gameMode,
            globalState.queue.mapName,
        );
    }
}

wss.on('connection', (ws) => {
    console.log('[WebServer] Web client connected');
    ws.on('close', () => console.log('[WebServer] Web client disconnected'));
});

let agentSocket: WebSocket | null = null;
let reconnectTimer: NodeJS.Timeout | undefined;

function connectToAgent() {
    clearTimeout(reconnectTimer);
    try {
        console.log(`[WebServer] Connecting to Agent at ${AGENT_WS_URL}...`);
        agentSocket = new WebSocket(AGENT_WS_URL);

        agentSocket?.on('open', () => {
            console.log('[WebServer] Connected to Agent!');
            agentSocket?.send(JSON.stringify({ type: 'hello' }));
        });

        agentSocket?.on('message', async (data) => {
            const msgStr = data.toString();
            let broadcastStr = msgStr;

            try {
                const evt = JSON.parse(msgStr);
                const name = evt.name;
                const d = evt.data || evt;
                const now = new Date().toISOString();

                // Track match lifecycle
                function endMatch() {
                    if (currentMatchId) {
                        endMatchStmt.run(now, currentMatchId);
                        currentMatchId = null;
                    }
                }

                // Add to system logs
                insertLog.run(
                    currentMatchId || 'lobby',
                    name,
                    JSON.stringify(d),
                    now,
                );

                // Reducer
                switch (name) {
                    case 'QUEUE_STATE_CHANGED':
                        globalState.queue.isSearching = !!d.isSearching;
                        if (d.statusText)
                            globalState.queue.statusText = d.statusText;
                        if (d.gameMode) globalState.queue.gameMode = d.gameMode;
                        if (d.mapName) globalState.queue.mapName = d.mapName;
                        if (globalState.queue.isSearching) endMatch();
                        break;
                    case 'GAME_LAUNCHED':
                    case 'GAME_PROCESS_STARTED': {
                        let pids: number[] = d.pids || [];
                        let cmd = d.commandLine || null;

                        if (d.raw) {
                            try {
                                const rawObj = JSON.parse(d.raw);
                                if (rawObj.processId) pids = [rawObj.processId];
                                if (rawObj.commandLine)
                                    cmd = rawObj.commandLine;
                            } catch (e) {}
                        }

                        if (pids.length > 0) globalState.process.pids = pids;
                        if (cmd) globalState.process.commandLine = cmd;

                        // pids come from client-supplied JSON; only plain integers may reach the shell.
                        pids = pids.filter((p) => Number.isInteger(p) && p > 0);
                        if (!globalState.process.isRunning) {
                            if (pids.length > 0) {
                                try {
                                    const { stdout } = await execAsync(
                                        `powershell -NoProfile -Command "(Get-Process -Id ${pids[0]}).StartTime.ToUniversalTime().ToString('o')"`,
                                    );
                                    const parsed = new Date(
                                        stdout.trim(),
                                    ).getTime();
                                    globalState.process.since = Number.isNaN(
                                        parsed,
                                    )
                                        ? Date.now()
                                        : parsed;
                                } catch {
                                    globalState.process.since = Date.now();
                                }
                            } else {
                                globalState.process.since = Date.now();
                            }
                        }
                        globalState.process.isRunning = true;
                        evt.data.since = globalState.process.since;
                        broadcastStr = JSON.stringify(evt);
                        break;
                    }
                    case 'GAME_TERMINATED':
                    case 'GAME_PROCESS_STOPPED':
                        if (globalState.process.isRunning) {
                            endMatch();
                        }
                        globalState.process.isRunning = false;
                        break;
                    case 'MATCH_STATE_CHANGED':
                        if (evt.data.phase) globalState.match.phase = evt.data.phase;

                        if (globalState.match.phase === 'started') {
                            startMatch(globalState.match.lobbyId);
                        } else {
                            endMatch();
                        }
                        break;
                    case 'LOBBY_ID_CHANGED':
                        if (evt.data.lobbyId) {
                            globalState.match.lobbyId = evt.data.lobbyId;
                            if (globalState.match.phase === 'started') {
                                startMatch(globalState.match.lobbyId);
                            }
                        }
                        break;
                    case 'PERF_STATS':
                        if (d.fps !== undefined)
                            globalState.telemetry.fps = d.fps;
                        if (d.gameLatencyMs !== undefined)
                            globalState.telemetry.latencyMs = d.gameLatencyMs;
                        if (d.packetLossPct !== undefined)
                            globalState.telemetry.packetLossPct =
                                d.packetLossPct;
                        if (d.gpuTemp !== undefined)
                            globalState.telemetry.gpuTemp = d.gpuTemp;
                        break;
                    //#region PartyCode (disabled: party codes no longer exist in the game; uncomment to re-enable)
                    // case 'PARTY_CODE_CHANGED':
                    //     if (d.code) globalState.party.code = d.code;
                    //     break;
                    //#endregion
                    case 'SPECTATING_PLAYER':
                        if (d.name) {
                            globalState.spectating.name = d.name;
                            globalState.spectating.id = d.id || '';
                        }
                        break;
                    case 'CHAT_MESSAGE':
                        insertChat.run(
                            currentMatchId || 'lobby',
                            d.channel || 'ALL',
                            d.text,
                            now,
                        );
                        break;
                    case 'KILLFEED_ENTRY':
                        insertKillfeed.run(
                            currentMatchId || 'lobby',
                            d.text,
                            now,
                        );
                        break;
                    case 'SERVICE_CONNECTED':
                        globalState.services[`${d.ip}:${d.port}`] = {
                            ...d,
                            ip: d.ip,
                            port: d.port,
                            host: d.host || d.ip,
                            countryCode: d.countryIso || d.countryCode || '??',
                            connectedAt: Date.now(),
                        };
                        dns.reverse(d.ip).then(hostnames => {
                            if (hostnames && hostnames.length > 0) {
                                const dnsEvt = {
                                    name: 'SERVICE_DNS_RESOLVED',
                                    data: { ip: d.ip, port: d.port, hostname: hostnames[0] }
                                };
                                const dnsStr = JSON.stringify(dnsEvt);
                                wss.clients.forEach(client => {
                                    if (client.readyState === 1) client.send(dnsStr);
                                });
                            }
                        }).catch(() => {});
                        break;
                    case 'SERVICE_DISCONNECTED':
                        delete globalState.services[`${d.ip}:${d.port}`];
                        break;
                    case 'GAME_SERVER_CONNECTED':
                        globalState.gameServer = {
                            ...d,
                            isConnected: true,
                            ip: d.ip || '-',
                            host: d.host || d.ip || '-',
                            city: d.city || '-',
                            countryCode: d.countryIso || d.countryCode || '-',
                            latitude: d.latitude !== undefined ? d.latitude : null,
                            longitude: d.longitude !== undefined ? d.longitude : null,
                            asnOrg: d.asnOrg || null,
                            connectedAt: Date.now()
                        };
                        break;
                    case 'GAME_SERVER_DISCONNECTED':
                        globalState.gameServer.isConnected = false;
                        globalState.gameServer.connectedAt = null;
                        break;
                }
            } catch {}

            // Broadcast to all connected web clients
            for (const client of wss.clients) {
                if (client.readyState === WebSocket.OPEN) {
                    client.send(broadcastStr);
                }
            }
        });

        agentSocket?.on('close', () => {
            console.log('[WebServer] Agent connection closed.');
            agentSocket = null;
            scheduleReconnect();
        });

        agentSocket?.on('error', (err) => {
            console.log('[WebServer] Agent connection error:', err.message);
            agentSocket?.close();
        });
    } catch (e) {
        scheduleReconnect();
    }
}

function scheduleReconnect() {
    clearTimeout(reconnectTimer);
    reconnectTimer = setTimeout(connectToAgent, 3000);
}

// Initial connect
connectToAgent();

wss.on('connection', (ws) => {
    console.log('[WebServer] Web client connected');

    // No need to send history on connect anymore. The client fetches /api/state on load.

    ws.on('close', () => {
        console.log('[WebServer] Web client disconnected');
    });
});

// HTML5 History Fallback
app.get(/^(.*)$/, (req, res) => {
    res.sendFile(path.join(__dirname, 'dist', 'index.html'));
});

// Local only: /api/state carries the game command line (session arguments). Set HOST to expose it.
const HOST = process.env.HOST || '127.0.0.1';
server.listen(PORT, HOST, () => {
    console.log(`[WebServer] Listening on http://${HOST}:${PORT}`);
});
