import { useState, useEffect } from 'react';
import { useLocation } from 'wouter';

export interface MatchHistoryRow {
    id: string;
    start_time: string;
    end_time: string | null;
    game_mode: string;
    map_name: string;
}

export default function MatchHistory() {
    const [history, setHistory] = useState<MatchHistoryRow[]>([]);
    const [loading, setLoading] = useState(true);
    const [, setLocation] = useLocation();

    const fetchHistory = async () => {
        setLoading(true);
        try {
            const res = await fetch('/api/matches');
            if (res.ok) {
                const data = await res.json();
                setHistory(data);
            }
        } catch (e) {
            console.error('Failed to fetch history', e);
        } finally {
            setLoading(false);
        }
    };

    useEffect(() => {
        fetchHistory();
    }, []);

    return (
        <section id="history" className="view active-view">
            <header className="view-header">
                <h2>Match History</h2>
                <button className="btn-glass" onClick={fetchHistory}>
                    <i className="fas fa-sync-alt"></i> Refresh
                </button>
            </header>
            <div className="card history-card">
                <table className="history-table">
                    <thead>
                        <tr>
                            <th>Start Time</th>
                            <th>Game Mode</th>
                            <th>Map</th>
                            <th>Duration</th>
                            <th>Lobby ID</th>
                        </tr>
                    </thead>
                    <tbody>
                        {loading ? (
                            <tr>
                                <td colSpan={5} style={{ textAlign: 'center', padding: '3rem', color: 'var(--text-secondary)' }}>
                                    Loading match history...
                                </td>
                            </tr>
                        ) : history.length === 0 ? (
                            <tr>
                                <td colSpan={5} style={{ textAlign: 'center', padding: '3rem', color: 'var(--text-secondary)' }}>
                                    <i className="fas fa-inbox" style={{ fontSize: '2.5rem', marginBottom: '1rem', display: 'block', opacity: 0.5 }}></i>
                                    No match history available yet. Play a game to see it here!
                                </td>
                            </tr>
                        ) : (
                            history.map(m => {
                                let duration = '-';
                                if (m.start_time && m.end_time) {
                                    const s = new Date(m.start_time).getTime();
                                    const e = new Date(m.end_time).getTime();
                                    const mins = Math.floor((e - s) / 60000);
                                    duration = `${mins} min`;
                                }

                                return (
                                    <tr key={m.id} style={{ cursor: 'pointer' }} onClick={() => setLocation(`/history/${m.id}`)}>
                                        <td>{new Date(m.start_time).toLocaleString()}</td>
                                        <td>{m.game_mode}</td>
                                        <td>{m.map_name}</td>
                                        <td>{duration}</td>
                                        <td>{m.id}</td>
                                    </tr>
                                );
                            })
                        )}
                    </tbody>
                </table>
            </div>
        </section>
    );
}
