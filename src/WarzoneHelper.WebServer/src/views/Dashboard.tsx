import { useEffect, useState } from 'react';
import { AppState } from '../hooks/useAgentState';
import ServiceModal, { ServiceDetails } from '../components/ServiceModal';

export default function Dashboard({ state }: { state: AppState }) {
    const [uptime, setUptime] = useState('-');
    const [selectedService, setSelectedService] = useState<ServiceDetails | null>(null);

    useEffect(() => {
        if (!state.process.since) {
            setUptime('-');
            return;
        }
        
        const interval = setInterval(() => {
            const elapsed = Date.now() - state.process.since!;
            const totalSec = Math.floor(elapsed / 1000);
            const h = Math.floor(totalSec / 3600);
            const m = Math.floor((totalSec % 3600) / 60);
            const s = totalSec % 60;
            const hmStr = h > 0 ? `${h}h ${m}m ${s}s` : `${m}m ${s}s`;
            setUptime(`Since ${hmStr}`);
        }, 1000);

        return () => clearInterval(interval);
    }, [state.process.since]);

    return (
        <section id="dashboard" className="view active-view">
            <header>
                <h1>Live Dashboard</h1>
            </header>

            <div className="dashboard-grid">
                
                {/* Match Stats Panel */}
                <div className="glass-panel stat-panel span-2">
                    <h2>Match Status</h2>
                    <div className="stat-grid">
                        <div className="stat-item">
                            <span className="stat-label">Queue</span>
                            <span className={`stat-value ${state.match.phase === 'started' ? 'neon-text-cyan' : (state.queue.isSearching ? 'neon-text-magenta' : '')}`}>
                                {state.match.phase === 'started' ? 'In Match' : (state.queue.isSearching ? state.queue.statusText || 'Searching...' : 'Idle')}
                            </span>
                        </div>
                        <div className="stat-item">
                            <span className="stat-label">Game Mode</span>
                            <span className="stat-value">{state.queue.gameMode}</span>
                        </div>
                        <div className="stat-item">
                            <span className="stat-label">Map</span>
                            <span className="stat-value">{state.queue.mapName}</span>
                        </div>
                        <div className="stat-item">
                            <span className="stat-label">Lobby ID</span>
                            <span className="stat-value">{state.match.lobbyId}</span>
                        </div>
                    </div>
                </div>

                {/* Telemetry Panel */}
                <div className="glass-panel stat-panel">
                    <h2>Telemetry</h2>
                    <div className="telemetry-list">
                        <div className="tel-row"><span>FPS</span><strong>{state.telemetry.fps ?? '-'}</strong></div>
                        <div className="tel-row"><span>Latency</span><strong>{state.telemetry.latencyMs !== null ? `${state.telemetry.latencyMs} ms` : '- ms'}</strong></div>
                        <div className="tel-row"><span>Packet Loss</span><strong>{state.telemetry.packetLossPct !== null ? `${state.telemetry.packetLossPct} %` : '- %'}</strong></div>
                        <div className="tel-row"><span>GPU Temp</span><strong>{state.telemetry.gpuTemp !== null ? `${state.telemetry.gpuTemp} °C` : '- °C'}</strong></div>
                    </div>
                </div>

                {/* Party / Social Panel */}
                <div className="glass-panel stat-panel">
                    <h2>Party & Social</h2>
                    <div className="stat-item">
                        <span className="stat-label">Party Code</span>
                        <span className="stat-value neon-text-cyan">{state.party.code}</span>
                    </div>
                    <div className="stat-item mt-3">
                        <span className="stat-label">Spectating</span>
                        <span className="stat-value">{state.spectating.name !== '-' ? `${state.spectating.name}#${state.spectating.id}` : '-'}</span>
                    </div>
                    
                    {state.partyMembers && state.partyMembers.length > 0 && (
                        <div className="mt-3">
                            <span className="stat-label">Roster ({state.partyMembers.length})</span>
                            <ul style={{ listStyle: 'none', padding: 0, margin: '5px 0 0 0', fontSize: '0.9em' }}>
                                {state.partyMembers.map((m, i) => (
                                    <li key={i} style={{ display: 'flex', justifyContent: 'space-between', borderBottom: '1px solid rgba(255,255,255,0.05)', padding: '4px 0' }}>
                                        <span>{m.group ? `[${m.group}] ` : ''}{m.name}</span>
                                        <span style={{ opacity: 0.5 }}>{m.level > 0 ? `Lvl ${m.level}` : ''}</span>
                                    </li>
                                ))}
                            </ul>
                        </div>
                    )}
                </div>

                {/* Process Status Panel */}
                <div className="glass-panel stat-panel span-2">
                    <h2>Process Status</h2>
                    <div className="stat-grid">
                        <div className="stat-item">
                            <span className="stat-label">Status</span>
                            <span className={`stat-value ${state.process.isRunning ? 'neon-text-cyan' : 'neon-text-magenta'}`}>
                                {state.process.isRunning ? 'Running' : 'Stopped'}
                            </span>
                        </div>
                        <div className="stat-item">
                            <span className="stat-label">Since</span>
                            <span className="stat-value tooltip-container">
                                {state.process.since ? new Date(state.process.since).toLocaleString('en-US', { hour12: false }) : '-'}
                                {state.process.since && <span className="tooltip-text">{uptime}</span>}
                            </span>
                        </div>
                        <div className="stat-item">
                            <span className="stat-label">PIDs</span>
                            <span className="stat-value">{state.process.pids.length > 0 ? state.process.pids.join(', ') : '-'}</span>
                        </div>
                        <div className="stat-item">
                            <span className="stat-label">Command Line</span>
                            <span className="stat-value" style={{ fontSize: '0.8em', wordBreak: 'break-all', opacity: 0.7 }}>
                                {state.process.commandLine}
                            </span>
                        </div>
                    </div>
                </div>

                {/* Live Chat Panel */}
                <div className="glass-panel list-panel span-2">
                    <h2>Live Match Chat</h2>
                    <div className="feed-container scrollbar">
                        {!state.chat || state.chat.length === 0 ? <div className="feed-placeholder">No messages yet...</div> : 
                            state.chat.map((msg, i) => (
                                <div key={i} style={{ padding: '8px', borderBottom: '1px solid rgba(255,255,255,0.05)', fontSize: '0.9em' }}>
                                    <strong style={{ color: 'var(--neon-cyan)', marginRight: '8px' }}>[{msg.channel}]</strong>
                                    <span style={{ fontWeight: 'bold', marginRight: '8px' }}>{msg.name}:</span>
                                    <span style={{ opacity: 0.9 }}>{msg.text}</span>
                                </div>
                            ))
                        }
                    </div>
                </div>

                {/* Killfeed Panel */}
                <div className="glass-panel list-panel span-2">
                    <h2>Killfeed / Event Log</h2>
                    <div className="feed-container scrollbar">
                        {!state.killfeed || state.killfeed.length === 0 ? <div className="feed-placeholder">No events yet...</div> : 
                            state.killfeed.map((kf, i) => (
                                <div key={i} style={{ padding: '8px', borderBottom: '1px solid rgba(255,255,255,0.05)', fontSize: '0.9em' }}>
                                    {kf.killer ? (
                                        <><strong style={{ color: '#ff4444' }}>{kf.killer}</strong> <span style={{ opacity: 0.5, margin: '0 8px' }}>🔪</span> <strong>{kf.victim}</strong></>
                                    ) : (
                                        <><strong>{kf.player}</strong> <span style={{ opacity: 0.7, marginLeft: '8px' }}>{kf.event}</span></>
                                    )}
                                </div>
                            ))
                        }
                    </div>
                </div>

                {/* Connected Services */}
                <div className="glass-panel list-panel span-2">
                    <h2><span className="neon-text-magenta">{Object.keys(state.services).length}</span> Connected Services</h2>
                    <ul className="services-list" style={{ listStyle: 'none', padding: 0, marginTop: '10px' }}>
                        {Object.values(state.services).map((srv, i) => {
                            let text = srv.hostname ? `${srv.hostname}:${srv.port}` : `${srv.ip}:${srv.port}`;
                            
                            if (srv.port === 443) {
                                text = srv.hostname ? `https://${srv.hostname}` : `https://${srv.ip}:${srv.port}`;
                            } else if (srv.port === 80) {
                                text = srv.hostname ? `http://${srv.hostname}` : `http://${srv.ip}:${srv.port}`;
                            }

                            return (
                                <li key={i} onClick={() => setSelectedService({ ...srv, type: 'Connected Service' })} className={`service-item ${srv.isDisconnecting ? 'fade-out' : 'fade-in'}`} style={{ display: 'flex', justifyContent: 'space-between', padding: '10px', borderBottom: '1px solid rgba(255,255,255,0.05)', background: 'rgba(0,0,0,0.2)', cursor: 'pointer' }}>
                                    <div style={{ display: 'flex', alignItems: 'center', gap: '10px' }}>
                                        <div style={{ width: '8px', height: '8px', borderRadius: '50%', background: 'var(--neon-magenta)', boxShadow: '0 0 5px var(--neon-magenta)' }}></div>
                                        <span className="service-link" style={{ fontFamily: 'var(--font-mono)', fontSize: '0.9em', fontWeight: 600 }}>
                                            {text}
                                        </span>
                                    </div>
                                    <div style={{ display: 'flex', alignItems: 'center', gap: '15px' }}>
                                        <span style={{ opacity: 0.6, fontSize: '0.8em' }}>{new Date(srv.connectedAt).toLocaleTimeString()}</span>
                                        <span className="tooltip-container" style={{ fontSize: '1.2em' }}>
                                            {srv.countryCode ? <img src={`https://flagcdn.com/24x18/${srv.countryCode.toLowerCase()}.png`} width="24" height="18" alt={srv.countryCode} /> : <i className="far fa-flag"></i>}
                                            {srv.distanceKm !== undefined && <span className="tooltip-text">{srv.distanceKm}km away</span>}
                                        </span>
                                    </div>
                                </li>
                            );
                        })}
                    </ul>
                </div>

                {/* Game Server Map Panel */}
                <div className="glass-panel span-2">
                    <h2>Game Server</h2>
                    <div style={{ display: 'flex', gap: '20px', marginBottom: '15px', fontFamily: 'monospace', cursor: 'pointer' }} onClick={() => {
                        if (state.gameServer.ip && state.gameServer.ip !== '-') {
                            setSelectedService({
                                ...state.gameServer,
                                type: 'Game Server',
                                host: state.gameServer.host !== '-' ? state.gameServer.host : undefined,
                                city: state.gameServer.city !== '-' ? state.gameServer.city : undefined,
                                countryCode: state.gameServer.countryCode !== '-' ? state.gameServer.countryCode : undefined,
                            });
                        }
                    }}>
                        <span className={state.gameServer.isConnected ? 'neon-text-cyan' : 'neon-text-magenta'}>
                            {state.gameServer.isConnected ? 'Connected' : 'Disconnected'}
                        </span>
                        <span style={{ opacity: 0.7 }}>{state.gameServer.ip}</span>
                        <span style={{ opacity: 0.7 }}>{state.gameServer.city || '-'}, {state.gameServer.countryCode || '-'}</span>
                        {state.gameServer.asnOrg && <span style={{ opacity: 0.7, color: 'var(--neon-cyan)' }}>{state.gameServer.asnOrg}</span>}
                    </div>
                    <div className="map-container" style={{ position: 'relative', width: '100%', maxWidth: '800px', aspectRatio: '2/1', margin: '0 auto', background: "url('https://upload.wikimedia.org/wikipedia/commons/8/80/World_map_-_low_resolution.svg') no-repeat center center", backgroundSize: 'cover', borderRadius: '8px', overflow: 'hidden', opacity: 0.6, filter: 'invert(0.8) sepia(1) hue-rotate(180deg) saturate(3) brightness(0.6)' }}>
                        {state.gameServer.isConnected && state.gameServer.latitude !== null && state.gameServer.longitude !== null && (
                            <div className="map-pin" style={{
                                display: 'block', position: 'absolute', width: '10px', height: '10px', background: '#ff3333', borderRadius: '50%',
                                left: `${((state.gameServer.longitude + 180) / 360) * 100}%`,
                                top: `${((-state.gameServer.latitude + 90) / 180) * 100}%`,
                                transform: 'translate(-50%, -50%)', boxShadow: '0 0 10px #ff3333, 0 0 20px #ff3333', zIndex: 10
                            }}></div>
                        )}
                    </div>
                </div>

            </div>
            
            <ServiceModal service={selectedService} onClose={() => setSelectedService(null)} />
        </section>
    );
}
