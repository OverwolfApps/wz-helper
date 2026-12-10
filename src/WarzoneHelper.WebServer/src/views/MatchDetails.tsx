import { useEffect, useState } from 'react';
import { Link } from 'wouter';

export interface MatchDetailsData {
    match: {
        id: string;
        start_time: string;
        end_time: string | null;
        game_mode: string;
        map_name: string;
        average_fps: number | null;
        average_ping: number | null;
        average_loss: number | null;
        average_gpu: number | null;
    };
    chat: { id: number; channel: string; text: string; timestamp: string }[];
    killfeed: { id: number; text: string; timestamp: string }[];
    logs: { id: number; type: string; payload: string; timestamp: string }[];
}

export default function MatchDetails({ lobbyId }: { lobbyId: string }) {
    const [data, setData] = useState<MatchDetailsData | null>(null);
    const [loading, setLoading] = useState(true);

    useEffect(() => {
        const fetchDetails = async () => {
            setLoading(true);
            try {
                const res = await fetch(`/api/matches/${lobbyId}`);
                if (res.ok) {
                    const json = await res.json();
                    setData(json);
                }
            } catch (e) {
                console.error('Failed to fetch match details', e);
            } finally {
                setLoading(false);
            }
        };
        fetchDetails();
    }, [lobbyId]);

    return (
        <section id="match-details" className="view active-view">
            <header className="view-header" style={{ display: 'flex', alignItems: 'center', gap: '20px' }}>
                <Link href="/history">
                    <button className="btn-glass"><i className="fas fa-arrow-left"></i> Back to History</button>
                </Link>
                <h2>Match Details: {lobbyId}</h2>
            </header>

            {loading || !data ? (
                <div style={{ padding: '2rem', textAlign: 'center', color: 'var(--text-secondary)' }}>Loading match telemetry and logs...</div>
            ) : (
                <>
                    <div className="card glass-panel" style={{ marginBottom: '20px', display: 'flex', gap: '30px', padding: '1.5rem', borderRadius: '12px' }}>
                        <div className="stat-item">
                            <span className="stat-label">Start Time</span>
                            <span className="stat-value">{new Date(data.match.start_time).toLocaleString()}</span>
                        </div>
                        <div className="stat-item">
                            <span className="stat-label">Map & Mode</span>
                            <span className="stat-value">{data.match.map_name} - {data.match.game_mode}</span>
                        </div>
                        <div className="stat-item">
                            <span className="stat-label">Avg FPS</span>
                            <span className="stat-value neon-text-cyan">{data.match.average_fps ? Math.round(data.match.average_fps) : '-'}</span>
                        </div>
                        <div className="stat-item">
                            <span className="stat-label">Avg Ping</span>
                            <span className="stat-value neon-text-cyan">{data.match.average_ping ? `${Math.round(data.match.average_ping)} ms` : '-'}</span>
                        </div>
                        <div className="stat-item">
                            <span className="stat-label">Avg Loss</span>
                            <span className="stat-value neon-text-cyan">{data.match.average_loss ? `${data.match.average_loss}%` : '-'}</span>
                        </div>
                        <div className="stat-item">
                            <span className="stat-label">Avg GPU Temp</span>
                            <span className="stat-value neon-text-cyan">{data.match.average_gpu ? `${Math.round(data.match.average_gpu)}°C` : '-'}</span>
                        </div>
                    </div>

                    <div className="modal-body" style={{ display: 'grid', gridTemplateColumns: '1fr 1fr 1fr', gap: '20px' }}>
                        <div className="modal-col glass-panel" style={{ padding: '1rem' }}>
                            <h3 style={{ marginBottom: '1rem', color: 'var(--text-secondary)', fontSize: '0.9rem', textTransform: 'uppercase', letterSpacing: '1px' }}>Live Chat</h3>
                            <div className="feed-container scrollbar" style={{ height: '500px' }}>
                                {data.chat.length === 0 ? <div className="feed-placeholder">No chat messages logged.</div> : null}
                                {data.chat.map((msg, i: number) => (
                                    <div key={i} className="feed-entry" style={{ marginBottom: '0.5rem', fontSize: '0.85rem' }}>
                                        <span style={{ color: 'var(--text-secondary)' }}>[{msg.channel || 'ALL'}]</span> {msg.text}
                                    </div>
                                ))}
                            </div>
                        </div>
                        <div className="modal-col glass-panel" style={{ padding: '1rem' }}>
                            <h3 style={{ marginBottom: '1rem', color: 'var(--text-secondary)', fontSize: '0.9rem', textTransform: 'uppercase', letterSpacing: '1px' }}>Killfeed</h3>
                            <div className="feed-container scrollbar" style={{ height: '500px' }}>
                                {data.killfeed.length === 0 ? <div className="feed-placeholder">No killfeed events logged.</div> : null}
                                {data.killfeed.map((msg, i: number) => (
                                    <div key={i} className="feed-entry" style={{ marginBottom: '0.5rem', fontSize: '0.85rem' }}>
                                        {msg.text}
                                    </div>
                                ))}
                            </div>
                        </div>
                        <div className="modal-col glass-panel" style={{ padding: '1rem' }}>
                            <h3 style={{ marginBottom: '1rem', color: 'var(--text-secondary)', fontSize: '0.9rem', textTransform: 'uppercase', letterSpacing: '1px' }}>System Logs</h3>
                            <div className="feed-container scrollbar" style={{ height: '500px' }}>
                                {data.logs.length === 0 ? <div className="feed-placeholder">No system events logged.</div> : null}
                                {data.logs.map((log, i: number) => {
                                    let payloadStr = '';
                                    try {
                                        const parsed = JSON.parse(log.payload) as unknown;
                                        payloadStr = typeof parsed === 'object' ? JSON.stringify(parsed) : String(parsed);
                                    } catch {
                                        payloadStr = String(log.payload);
                                    }
                                    return (
                                        <div key={i} className="feed-entry" style={{ marginBottom: '0.5rem', fontSize: '0.8rem', fontFamily: 'var(--font-mono)' }}>
                                            <span style={{ color: 'var(--text-secondary)' }}>[{new Date(log.timestamp).toLocaleTimeString()}]</span>{' '}
                                            <span style={{ color: 'var(--neon-cyan)' }}>{log.type}</span>{' '}
                                            <span>{payloadStr}</span>
                                        </div>
                                    );
                                })}
                            </div>
                        </div>
                    </div>
                </>
            )}
        </section>
    );
}
