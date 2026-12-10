import { useEffect, useState } from 'react';

export default function LiveLogs() {
    const [logs, setLogs] = useState<{type: string, payload: unknown, time: string}[]>([]);

    useEffect(() => {
        const fetchLogs = async () => {
            try {
                const res = await fetch('/api/logs');
                if (res.ok) {
                    const data = await res.json() as { type: string, payload: string, timestamp: string }[];
                    setLogs(data.map((l) => ({
                        type: l.type,
                        payload: JSON.parse(l.payload) as unknown,
                        time: new Date(l.timestamp).toLocaleTimeString()
                    })));
                }
            } catch (e) {
                console.error(e);
            }
        };
        fetchLogs();
        // Since WebSocket doesn't pass through React Context to this standalone component yet,
        // we're just rendering static fetched logs for the TSX skeleton.
    }, []);

    return (
        <section id="logs" className="view active-view">
            <header>
                <h1>System Logs</h1>
                <button className="btn-glass" onClick={() => setLogs([])}>Clear</button>
            </header>
            <div className="glass-panel terminal-panel">
                <div className="terminal scrollbar">
                    {logs.map((log, i) => (
                        <div key={i} className="log-line">
                            <span className="log-time">[{log.time}]</span>{' '}
                            <span className="log-type">{log.type}</span>{' '}
                            <span>{typeof log.payload === 'object' ? JSON.stringify(log.payload) : String(log.payload)}</span>
                        </div>
                    ))}
                </div>
            </div>
        </section>
    );
}
