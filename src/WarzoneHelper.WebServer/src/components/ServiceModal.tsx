import React from 'react';

export interface ServiceDetails {
    ip: string;
    port?: number;
    host?: string;
    countryCode?: string;
    city?: string;
    asnOrg?: string | null;
    distanceKm?: number;
    connectedAt?: number | null;
    type: 'Game Server' | 'Connected Service';
}

interface ServiceModalProps {
    service: ServiceDetails | null;
    onClose: () => void;
}

export default function ServiceModal({ service, onClose }: ServiceModalProps) {
    if (!service) return null;

    let scheme = 'TCP';
    if (service.port === 443) scheme = 'HTTPS';
    else if (service.port === 80) scheme = 'HTTP';
    else if (service.port) scheme = `Port ${service.port}`;

    let url = `http://${service.ip}`;
    if (service.port === 443) url = service.host ? `https://${service.host}` : `https://${service.ip}`;
    else if (service.port === 80) url = service.host ? `http://${service.host}` : `http://${service.ip}`;
    else if (service.port) url = `http://${service.ip}:${service.port}`;

    const handleCopy = () => {
        navigator.clipboard.writeText(service.ip);
    };

    const excludeKeys = ['ip', 'port', 'host', 'countryCode', 'city', 'asnOrg', 'distanceKm', 'connectedAt', 'type', 'isConnected', 'latitude', 'longitude', 'countryIso', 'name'];
    const extraKeys = Object.keys(service).filter(k => {
        if (excludeKeys.includes(k)) return false;
        const v = service[k];
        if (v === null || v === undefined || v === '' || v === '-' || v === 0 || v === -1) return false;
        return true;
    });

    return (
        <div className="modal-overlay" onClick={onClose}>
            <div className="modal-content glass-panel" onClick={(e) => e.stopPropagation()}>
                <header className="modal-header" style={{ display: 'flex', justifyContent: 'space-between', borderBottom: '1px solid rgba(255,255,255,0.1)', paddingBottom: '10px', marginBottom: '15px' }}>
                    <h2 style={{ margin: 0 }}>{service.type}</h2>
                    <button onClick={onClose} style={{ background: 'transparent', border: 'none', color: 'white', fontSize: '1.5em', cursor: 'pointer' }}>&times;</button>
                </header>

                <div className="modal-body">
                    <div style={{ textAlign: 'center', marginBottom: '20px' }}>
                        <h1 className="neon-text-cyan" style={{ margin: '0 0 5px 0', fontSize: '2em' }}>
                            {service.ip}
                            {service.port && <span style={{ color: 'rgba(255,255,255,0.4)', fontSize: '0.6em', fontWeight: 'normal', textShadow: 'none' }}>:{service.port}</span>}
                        </h1>
                    </div>

                    <div className="stat-grid" style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fill, minmax(160px, 1fr))', gap: '15px', padding: '15px', background: 'rgba(0,0,0,0.2)', borderRadius: '8px' }}>
                        <div className="stat-item">
                            <span className="stat-label">Hostname</span>
                            <span className="stat-value">{service.host || '-'}</span>
                        </div>
                        <div className="stat-item">
                            <span className="stat-label">Scheme</span>
                            <span className="stat-value">{scheme}</span>
                        </div>
                        <div className="stat-item">
                            <span className="stat-label">Location</span>
                            <span className="stat-value">
                                {service.city ? `${service.city}, ` : ''}{service.countryCode || '-'}
                                {service.distanceKm !== undefined ? ` (${service.distanceKm}km away)` : ''}
                            </span>
                        </div>
                        <div className="stat-item">
                            <span className="stat-label">ASN</span>
                            <span className="stat-value">{service.asnOrg || '-'}</span>
                        </div>
                        {service.connectedAt && (
                            <div className="stat-item">
                                <span className="stat-label">Connected At</span>
                                <span className="stat-value">{new Date(service.connectedAt).toLocaleTimeString()}</span>
                            </div>
                        )}
                        {extraKeys.map(k => (
                            <div className="stat-item" key={k}>
                                <span className="stat-label" style={{ textTransform: 'capitalize' }}>{k.replace(/([A-Z])/g, ' $1').trim()}</span>
                                <span className="stat-value">
                                    {typeof service[k] === 'boolean' ? (
                                        service[k] ? <i className="fas fa-check-circle" style={{ color: 'var(--neon-cyan)', fontSize: '1.2em' }}></i> : <i className="fas fa-times-circle" style={{ color: 'rgba(255,255,255,0.2)', fontSize: '1.2em' }}></i>
                                    ) : String(service[k])}
                                </span>
                            </div>
                        ))}
                    </div>

                    <div style={{ display: 'flex', gap: '10px', marginTop: '20px', justifyContent: 'center' }}>
                        <button onClick={handleCopy} style={{ padding: '8px 15px', background: 'rgba(255,255,255,0.1)', border: '1px solid rgba(255,255,255,0.2)', color: 'white', borderRadius: '4px', cursor: 'pointer' }}>
                            <i className="far fa-copy"></i> Copy IP
                        </button>
                        <a href={`http://ip-api.com/${service.ip}`} target="_blank" rel="noreferrer" style={{ padding: '8px 15px', background: 'rgba(255,255,255,0.1)', border: '1px solid rgba(255,255,255,0.2)', color: 'white', borderRadius: '4px', textDecoration: 'none' }}>
                            <i className="fas fa-info-circle"></i> IP Info
                        </a>
                        <a href={url} target="_blank" rel="noreferrer" style={{ padding: '8px 15px', background: 'rgba(255,255,255,0.1)', border: '1px solid rgba(255,255,255,0.2)', color: 'white', borderRadius: '4px', textDecoration: 'none' }}>
                            <i className="fas fa-external-link-alt"></i> Open URL
                        </a>
                    </div>
                </div>
            </div>
        </div>
    );
}
