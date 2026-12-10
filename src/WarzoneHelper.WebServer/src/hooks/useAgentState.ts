import { useState, useEffect, useCallback } from 'react';
import { AppEvent } from '../types/events';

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
    partyMembers: Array<{ name: string; level: number; group: string }>;
    chat: Array<{ channel: string; name: string; text: string }>;
    killfeed: Array<{ killer?: string; victim?: string; player?: string; event?: string }>;
    spectating: {
        name: string;
        id: string;
    };
    services: Record<
        string,
        {
            ip: string;
            port: number;
            countryCode: string;
            connectedAt: number;
            distanceKm?: number;
            hostname?: string;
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
        asnOrg: string | null;
        connectedAt: number | null;
        [key: string]: any;
    };
}

export function useAgentState() {
    const [state, setState] = useState<AppState | null>(null);
    const [connected, setConnected] = useState(false);

    const fetchState = useCallback(async () => {
        try {
            const res = await fetch('/api/state');
            if (res.ok) {
                const data = await res.json();
                setState(data);
            }
        } catch (e) {
            console.error('Failed to fetch initial state', e);
        }
    }, []);

    useEffect(() => {
        fetchState();

        const protocol = window.location.protocol === 'https:' ? 'wss:' : 'ws:';
        let ws: WebSocket | null = null;
        let reconnectTimer: NodeJS.Timeout;

        const connect = () => {
            ws = new WebSocket(`${protocol}//${window.location.host}`);
            
            ws.onopen = () => {
                setConnected(true);
            };

            ws.onclose = () => {
                setConnected(false);
                reconnectTimer = setTimeout(connect, 3000);
            };

            ws.onerror = () => {
                ws?.close();
            };

            ws.onmessage = (event) => {
                try {
                    const evt = JSON.parse(event.data) as AppEvent;
                    
                    setState(prev => {
                        if (!prev) return prev;
                        const next = { ...prev };

                        switch (evt.name) {
                            case 'QUEUE_STATE_CHANGED':
                                next.queue = { ...next.queue, ...evt.data };
                                break;
                            case 'MATCH_STATE_CHANGED':
                                if (evt.data.phase) next.match.phase = evt.data.phase;
                                break;
                            case 'LOBBY_ID_CHANGED':
                                if (evt.data.lobbyId) next.match.lobbyId = evt.data.lobbyId;
                                break;
                            case 'PERF_STATS':
                                if (evt.data.fps !== undefined) next.telemetry.fps = evt.data.fps;
                                if (evt.data.gameLatencyMs !== undefined) next.telemetry.latencyMs = evt.data.gameLatencyMs;
                                if (evt.data.packetLossPct !== undefined) next.telemetry.packetLossPct = evt.data.packetLossPct;
                                if (evt.data.gpuTemp !== undefined) next.telemetry.gpuTemp = evt.data.gpuTemp;
                                break;
                            //#region PartyCode (disabled: party codes no longer exist in the game; uncomment to re-enable)
                            // case 'PARTY_CODE_CHANGED':
                            //     if (evt.data.code) next.party.code = evt.data.code;
                            //     break;
                            //#endregion
                            case 'SPECTATING_PLAYER':
                                if (evt.data.name) {
                                    next.spectating.name = evt.data.name;
                                    next.spectating.id = evt.data.id;
                                }
                                break;
                            case 'GAME_LAUNCHED':
                            case 'GAME_PROCESS_STARTED': {
                                next.process.isRunning = true;
                                if (evt.data.since) next.process.since = evt.data.since;
                                break;
                            }
                            case 'GAME_TERMINATED':
                            case 'GAME_PROCESS_STOPPED':
                                next.process.isRunning = false;
                                break;
                            case 'SERVICE_CONNECTED':
                                next.services = {
                                    ...next.services,
                                    [`${evt.data.ip}:${evt.data.port}`]: {
                                        ...evt.data,
                                        ip: evt.data.ip,
                                        port: evt.data.port,
                                        countryCode: evt.data.countryIso || '??',
                                        connectedAt: Date.now(),
                                        distanceKm: evt.data.distanceKm !== null ? evt.data.distanceKm : undefined
                                    }
                                };
                                break;
                            case 'SERVICE_DISCONNECTED':
                                if (next.services[`${evt.data.ip}:${evt.data.port}`]) {
                                    next.services[`${evt.data.ip}:${evt.data.port}`].isDisconnecting = true;
                                }
                                break;
                            case 'SERVICE_DNS_RESOLVED': {
                                const key = `${evt.data.ip}:${evt.data.port}`;
                                if (next.services[key]) {
                                    next.services[key].hostname = evt.data.hostname;
                                }
                                break;
                            }
                            case 'GAME_SERVER_CONNECTED':
                                next.gameServer = {
                                    ...evt.data,
                                    isConnected: true,
                                    ip: evt.data.ip || '-',
                                    host: evt.data.ip || '-',
                                    city: evt.data.city || '-',
                                    countryCode: evt.data.countryIso || '-',
                                    latitude: evt.data.latitude ?? null,
                                    longitude: evt.data.longitude ?? null,
                                    asnOrg: evt.data.asnOrg || null,
                                    connectedAt: Date.now()
                                };
                                break;
                            case 'GAME_SERVER_DISCONNECTED':
                                next.gameServer = {
                                    ...next.gameServer,
                                    isConnected: false,
                                    connectedAt: null
                                };
                                break;
                            case 'PARTY_LIST_CHANGED':
                            case 'MATCH_LIST_CHANGED':
                                if (evt.data.members) next.partyMembers = evt.data.members;
                                break;
                            case 'CHAT_MESSAGE':
                                next.chat = [...next.chat, { channel: evt.data.channel, name: evt.data.name, text: evt.data.text }].slice(-50);
                                break;
                            case 'KILLFEED_ENTRY':
                                next.killfeed = [...next.killfeed, { killer: evt.data.killer, victim: evt.data.victim, player: evt.data.player, event: evt.data.event }].slice(-50);
                                break;
                        }
                        return next;
                    });

                    if (evt.type === 'SERVICE_DISCONNECTED') {
                        setTimeout(() => {
                            setAgentState(prev => {
                                const nextState = { ...prev };
                                const newServices = { ...nextState.services };
                                delete newServices[`${evt.data.ip}:${evt.data.port}`];
                                nextState.services = newServices;
                                return nextState;
                            });
                        }, 3000);
                    }
                } catch (e) {}
            };
        };

        connect();

        return () => {
            clearTimeout(reconnectTimer);
            ws?.close();
        };
    }, [fetchState]);

    return { state, connected };
}
