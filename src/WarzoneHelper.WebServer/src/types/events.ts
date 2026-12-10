// Auto-generated type mappings for C# GameHelper.Core Events

export interface BaseHelperEvent<TName extends string, TData> {
    name: TName;
    source: string;
    timestamp: string;
    data: TData;
}

export interface EndpointData {
    ip: string;
    port: number;
    protocol: string;
    isGameServer: boolean;
    inMatch: boolean;
    pingMs: number | null;
    distanceKm: number | null;
    isLikelyVPN: boolean;
    vpnReason: string | null;
    bytes: number;
    bytesSent: number;
    bytesRecv: number;
    bytesPerSec: number;
    peakBytesPerSec: number;
    secondsTracked: number;
    countryIso?: string;
    countryName?: string;
    city?: string;
    latitude?: number;
    longitude?: number;
    asn?: number;
    asnOrg?: string;
}

export interface PlayerData {
    id: string;
    name: string;
    key: string;
    level: number | null;
    rank: string | null;
    platform: string | null;
    input: string | null;
    activisionId: string | null;
    team: string;
    status: string;
    banned: boolean;
    firstSeen: string;
    lastSeen: string;
    sources: string[];
}

export type AppEvent =
    // CoreEvents
    | BaseHelperEvent<'HELPER_STARTED', { version: string; game: string; events: Record<string, unknown>[]; eventsHash: string; eventCount: number }>
    | BaseHelperEvent<'HELPER_STOPPED', Record<string, never>>
    | BaseHelperEvent<'HELPER_ERROR', { message: string }>
    | BaseHelperEvent<'MATCH_STATE_CHANGED', { inMatch: boolean; phase: string }>
    | BaseHelperEvent<'QUEUE_STATE_CHANGED', { isSearching: boolean; statusText: string; gameMode: string; mapName: string }>
    | BaseHelperEvent<'LOG_FILE_ADDED', { path: string }>
    | BaseHelperEvent<'LOG_FILE_REMOVED', { path: string }>
    | BaseHelperEvent<'LOG_LINE_ADDED', { path: string; line: string } & Record<string, string>>
    | BaseHelperEvent<'GAME_SERVER_CONNECTED', EndpointData>
    | BaseHelperEvent<'GAME_SERVER_DISCONNECTED', EndpointData>
    | BaseHelperEvent<'SERVICE_CONNECTED', EndpointData>
    | BaseHelperEvent<'SERVICE_DNS_RESOLVED', { ip: string; port: number; hostname: string }>
    | BaseHelperEvent<'SERVICE_DISCONNECTED', EndpointData>
    | BaseHelperEvent<'GAME_PROCESS_STARTED', { pids: number[]; exe: string; commandLine: string; sizeBytes: number; modifiedUtc: string; fileVersion: string; productVersion: string; productName: string; fileDescription: string; company: string; since?: number }>
    | BaseHelperEvent<'GAME_PROCESS_STOPPED', { pids: number[]; exitCodes: number[] | null }>
    | BaseHelperEvent<'STATUS_RESPONSE', { body: string }>
    | BaseHelperEvent<'MATCH_STARTED', { raw: string; gepName: string }>
    | BaseHelperEvent<'MATCH_ENDED', { raw: string; gepName: string }>
    | BaseHelperEvent<'SCENE_CHANGED', { raw: string; gepName: string }>
    | BaseHelperEvent<'MODE_CHANGED', { raw: string; gepName: string }>
    | BaseHelperEvent<'GAME_LAUNCHED', { raw: string; gepName: string; since?: number }>
    | BaseHelperEvent<'GAME_TERMINATED', { raw: string; gepName: string }>
    | BaseHelperEvent<'GEP_INFO', { raw: string; gepName: string }>

    // WarzoneEvents
    | BaseHelperEvent<'GAME_STATUS_CHANGED', { change: string; ok: boolean; activeIssues: number; gameTitle: string; platform: string; status: unknown; previous: string }>
    | BaseHelperEvent<'PLAYER_DEAD', Record<string, never>>
    | BaseHelperEvent<'DEPLOYED', Record<string, never>>
    | BaseHelperEvent<'LOBBY_ID_CHANGED', { lobbyId: string; previous: string }>
    | BaseHelperEvent<'CHAT_MESSAGE', { channel: string; name: string; text: string }>
    | BaseHelperEvent<'PARTY_LIST_CHANGED', { members: unknown[]; count: number; selfIndex: number }>
    | BaseHelperEvent<'MATCH_LIST_CHANGED', { members: unknown[]; count: number; selfIndex: number }>
    | BaseHelperEvent<'SPECTATING_PLAYER', { name: string; id: string }>
    | BaseHelperEvent<'PERF_STATS', { fps: number; latencyMs: number; gameLatencyMs: number; packetLossPct: number; gpuTemp: number; vramPct: number; clock: string }>
    //#region PartyCode (disabled: party codes no longer exist in the game; uncomment to re-enable)
    // | BaseHelperEvent<'PARTY_CODE_CHANGED', { code: string }>
    //#endregion
    | BaseHelperEvent<'GAME_VERSION_CHANGED', { raw: string; version: string; config: string; changelist: string; patch: string; epoch: string; platform: string; hash: string; previous: string }>
    | BaseHelperEvent<'PLAYER_INSPECTED', { activisionId: string; level: number; rank: string; platform: string; input: string }>
    | BaseHelperEvent<'KILLFEED_ENTRY', { killer?: string; victim?: string; player?: string; event?: string }>
    | BaseHelperEvent<'PLAYER_JOINED', PlayerData>
    | BaseHelperEvent<'PLAYER_CHANGED', PlayerData>
    | BaseHelperEvent<'PLAYER_LEFT', PlayerData>;
