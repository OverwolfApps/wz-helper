import { Link, useLocation } from 'wouter';

export default function Sidebar({ connected }: { connected: boolean }) {
    const [location] = useLocation();

    return (
        <nav className="sidebar">
            <div className="logo">
                <span className="neon-text-cyan">War</span><span className="neon-text-magenta">zone</span>
            </div>
            <ul className="nav-links">
                <li className={location === '/dashboard' || location === '/' ? 'active' : ''}>
                    <Link href="/dashboard"><i className="fas fa-home"></i> Dashboard</Link>
                </li>
                <li className={location === '/logs' ? 'active' : ''}>
                    <Link href="/logs"><i className="fas fa-terminal"></i> Live Logs</Link>
                </li>
                <li className={location === '/history' ? 'active' : ''}>
                    <Link href="/history"><i className="fas fa-history"></i> Match History</Link>
                </li>
            </ul>
            <div className="connection-status">
                <div className={`indicator ${connected ? 'connected' : 'disconnected'}`}></div>
                <span>{connected ? 'Connected' : 'Disconnected'}</span>
            </div>
        </nav>
    );
}
