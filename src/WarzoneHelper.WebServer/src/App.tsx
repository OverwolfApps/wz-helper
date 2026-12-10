import { useAgentState } from './hooks/useAgentState';
import { Route, Switch } from 'wouter';
import Sidebar from './components/Sidebar';
import Dashboard from './views/Dashboard';
import LiveLogs from './views/LiveLogs';
import MatchHistory from './views/MatchHistory';
import MatchDetails from './views/MatchDetails';
import { useEffect, useState } from 'react';

function useWindowScale() {
    const [dims, setDims] = useState({ scale: 1, w: 1600, h: 900 });

    useEffect(() => {
        const calculateScale = () => {
            const targetWidth = 1600;
            const targetHeight = 900;
            const widthScale = window.innerWidth / targetWidth;
            const heightScale = window.innerHeight / targetHeight;
            const scale = Math.min(widthScale, heightScale);
            
            setDims({
                scale,
                w: window.innerWidth / scale,
                h: window.innerHeight / scale
            });
        };
        
        calculateScale();
        window.addEventListener('resize', calculateScale);
        return () => window.removeEventListener('resize', calculateScale);
    }, []);
    return dims;
}

export default function App() {
    const { state, connected } = useAgentState();
    const { scale, w, h } = useWindowScale();

    if (!state) {
        return (
            <div style={{ display: 'flex', height: '100vh', justifyContent: 'center', alignItems: 'center' }}>
                <h1 className="neon-text-cyan">Loading Agent State...</h1>
            </div>
        );
    }

    return (
        <div style={{ position: 'fixed', top: 0, left: 0, width: '100%', height: '100%', overflow: 'hidden', backgroundColor: 'var(--bg-dark)' }}>
            <div style={{ 
                position: 'absolute',
                left: '0',
                top: 0,
                width: `${w}px`, 
                height: `${h}px`, 
                transform: `scale(${scale})`, 
                transformOrigin: 'top left'
            }}>
                <div className="app-layout" style={{ height: '100%' }}>
                    <Sidebar connected={connected} />
                    <main className="main-content">
                        <Switch>
                            <Route path="/dashboard"><Dashboard state={state} /></Route>
                            <Route path="/logs"><LiveLogs /></Route>
                            <Route path="/history/:lobbyId">{(params) => <MatchDetails lobbyId={params.lobbyId!} />}</Route>
                            <Route path="/history"><MatchHistory /></Route>
                            <Route path="/"> <Dashboard state={state} /> </Route>
                        </Switch>
                    </main>
                </div>
            </div>
        </div>
    );
}
