using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using GameHelper.Core.Config;
using GameHelper.Core.Events;
using GameHelper.Core.Geo;
using GameHelper.Core.Net;

namespace GameHelper.Core.Monitors
{
    /// <summary>
    /// Polls the game process's sockets and classifies them:
    ///  - Sustained UDP peers on the configured game ports => GAME_SERVER_CONNECTED/DISCONNECTED
    ///  - TCP peers (backend, CDN, cloud, ...)              => SERVICE_CONNECTED/DISCONNECTED
    /// Game-server candidates are confirmed only after they persist for several polls, and
    /// enriched with local MaxMind geo + an ICMP ping. UDP remotes come from the ETW source
    /// (the connection table cannot supply them).
    /// </summary>
    public sealed class NetworkMonitor : IMonitor
    {
        private readonly HelperConfig _cfg;
        private readonly EventBus _bus;
        private readonly GeoIpResolver _geo;
        private readonly ProcessTracker _proc;
        private readonly IUdpPeerSource _udp;
        private readonly HomeLocator _home;
        private readonly MatchState _match;

        // ETW aggregates UDP peers over a rolling ~6s window; use that to turn window bytes into a rate.
        private const double UdpWindowSeconds = 6.0;

        private Timer _timer;

        private sealed class Tracked
        {
            public string Ip;
            public int Port;
            public string Proto;
            public int SeenPolls;
            public int MissedPolls;
            public bool Announced;
            public bool IsGameServer;
            public long BytesSent;         // cumulative (ETW counters accumulate for the peer's life)
            public long BytesRecv;
            // Windowed rate, derived from the byte deltas between polls (a real B/s, unlike total/window),
            // plus its running peak — used for classification so a peer that ramps up is caught.
            public long LastTotal;
            public DateTime LastPollUtc;
            public double RateBps;
            public double PeakRateBps;
            public readonly DateTime FirstSeenUtc = DateTime.UtcNow;
        }

        private readonly Dictionary<string, Tracked> _tracked = new Dictionary<string, Tracked>();

        public string Name => "network";

        public NetworkMonitor(HelperConfig cfg, EventBus bus, GeoIpResolver geo,
            ProcessTracker proc, IUdpPeerSource udp, HomeLocator home, MatchState match)
        {
            _cfg = cfg; _bus = bus; _geo = geo; _proc = proc; _udp = udp; _home = home; _match = match;
        }

        public void Start()
        {
            _udp?.Start(() => _proc.CurrentPids(), _bus.Log);
            _timer = new Timer(_ => Poll(), null, 1000, Math.Max(250, _cfg.NetworkPollMs));
        }

        private bool IsGamePort(int port)
        {
            if (_cfg.GameUdpPorts != null && _cfg.GameUdpPorts.Contains(port)) return true;
            var starts = _cfg.GameUdpPortRangeStart ?? new int[0];
            var ends = _cfg.GameUdpPortRangeEnd ?? new int[0];
            for (int i = 0; i < Math.Min(starts.Length, ends.Length); i++)
                if (port >= starts[i] && port <= ends[i]) return true;
            return false;
        }

        private int _polling;

        private void Poll()
        {
            // Announce pings synchronously (up to PingTimeoutMs each), so a poll can outlast the period.
            // _tracked is a plain Dictionary: skip a tick rather than run two polls at once.
            if (Interlocked.Exchange(ref _polling, 1) != 0) return;
            try { PollCore(); }
            finally { Interlocked.Exchange(ref _polling, 0); }
        }

        private void PollCore()
        {
            try
            {
                var pids = _proc.CurrentPids();
                if (pids == null || pids.Count == 0) { SweepAll(); UpdateMatchSignal(); return; }

                var current = new HashSet<string>();

                // --- UDP peers (potential game servers) ---
                foreach (var peer in _udp?.Snapshot() ?? Array.Empty<UdpPeer>())
                {
                    if (string.IsNullOrEmpty(peer.RemoteAddress)) continue;
                    // Every UDP peer of the game is a candidate; Touch's real windowed-rate gates
                    // decide whether to announce it (>= Traffic) and whether it's a game server vs a
                    // service (>= Min), and it re-classifies as the rate ramps.
                    var key = $"UDP:{peer.RemoteAddress}:{peer.RemotePort}";
                    current.Add(key);
                    Touch(key, peer.RemoteAddress, peer.RemotePort, "UDP", isGameCandidate: true,
                        sent: peer.BytesSent, recv: peer.BytesRecv);
                }

                // --- TCP peers (backend services) ---
                foreach (var c in ConnectionTable.GetConnections(pids))
                {
                    if (c.Protocol != ConnProtocol.Tcp) continue;
                    if (string.IsNullOrEmpty(c.RemoteAddress) || c.RemoteAddress == "0.0.0.0") continue;
                    if (c.RemotePort == 0) continue;
                    if (c.State != "ESTABLISHED") continue;
                    var key = $"TCP:{c.RemoteAddress}:{c.RemotePort}";
                    current.Add(key);
                    Touch(key, c.RemoteAddress, c.RemotePort, "TCP", isGameCandidate: false, sent: 0, recv: 0);
                }

                Sweep(current);
                UpdateMatchSignal();
            }
            catch (Exception ex) { _bus.Log($"[network] poll error: {ex.Message}"); }
        }

        // Derive match phase from the LIVE per-poll throughput (not the one-shot CONNECTED event,
        // which fires before the gameplay server ramps): inMatch = any announced game server is
        // at/above Min throughput (the gameplay server) OR at least MatchMinGameServers game servers
        // are connected (opt-in per profile; 0 disables it).
        private void UpdateMatchSignal()
        {
            if (_match == null) return;
            int total = 0, gameplay = 0;
            foreach (var t in _tracked.Values)
            {
                if (!t.Announced || !t.IsGameServer) continue;
                total++;
                if (_cfg.GameServerMinBytesPerSec <= 0 || t.PeakRateBps >= _cfg.GameServerMinBytesPerSec) gameplay++;
            }
            int minServers = _cfg.MatchMinGameServers;
            _match.Update(total, gameplay >= 1 || (minServers > 0 && total >= minServers));
        }

        private void Touch(string key, string ip, int port, string proto, bool isGameCandidate, long sent, long recv)
        {
            if (!_tracked.TryGetValue(key, out var t))
            {
                t = new Tracked { Ip = ip, Port = port, Proto = proto, IsGameServer = isGameCandidate };
                _tracked[key] = t;
            }
            t.MissedPolls = 0;
            t.SeenPolls++;
            t.BytesSent = sent;
            t.BytesRecv = recv;

            // Real windowed rate = byte delta since last poll / elapsed (the ETW counters are
            // cumulative, so total/window would just grow forever). Track the running peak too.
            long total = sent + recv;
            var now = DateTime.UtcNow;
            if (t.LastPollUtc != default(DateTime))
            {
                double dt = (now - t.LastPollUtc).TotalSeconds;
                if (dt >= 0.5) t.RateBps = Math.Max(0, (total - t.LastTotal)) / dt;
            }
            t.LastTotal = total; t.LastPollUtc = now;
            if (t.RateBps > t.PeakRateBps) t.PeakRateBps = t.RateBps;

            // Game server if throughput crossed the split OR it's on a known game-server port (fast path).
            bool portHint = _cfg.GameServerPorts != null && Array.IndexOf(_cfg.GameServerPorts, port) >= 0;
            bool isGame = portHint || _cfg.GameServerMinBytesPerSec <= 0 || t.PeakRateBps >= _cfg.GameServerMinBytesPerSec;

            if (t.Announced)
            {
                // Promote a service to a game server once it qualifies (rate ramped, or we now know
                // it's on a game-server port).
                if (proto == "UDP" && !t.IsGameServer && isGame)
                {
                    t.IsGameServer = true;
                    Announce(t, connected: true);   // re-announce as GAME_SERVER_CONNECTED
                }
                return;
            }

            if (proto == "UDP" && isGameCandidate)
            {
                // Announce a candidate that PERSISTS and either carries real traffic (>= Traffic) or is
                // on a known game-server port AND carries ANY traffic at all. A port-listed peer
                // counts below the Traffic threshold so a low-traffic pre-game/lobby server still
                // registers as a game server (needed for the MatchMinGameServers rule) — but it must
                // move real packets (peak > 0). Some games hold a pool of relays on that port that
                // persist for seconds at exactly 0 kb/s (handshake only); those must NOT count or
                // they inflate the server count and fake a match. Peers classified
                // game (isGame) flip in-match; lower non-port ones still log as a SERVICE. matchOk lets
                // a profile require in-match first.
                bool persisted = t.SeenPolls >= _cfg.GameServerConfirmPolls;
                bool announceOk = _cfg.GameServerTrafficBytesPerSec <= 0 ||
                                  t.PeakRateBps >= _cfg.GameServerTrafficBytesPerSec ||
                                  (portHint && t.PeakRateBps > 0);
                bool matchOk = !_cfg.GameServerRequireInMatch || (_match != null && _match.InMatch);

                if (persisted && announceOk && matchOk)
                {
                    t.IsGameServer = isGame;
                    Announce(t, connected: true);
                }
            }
            else if (proto == "TCP")
            {
                Announce(t, connected: true);
            }
        }

        private void Announce(Tracked t, bool connected)
        {
            t.Announced = connected;
            var geo = _geo?.Resolve(t.Ip);
            long ping = -1;
            if (connected && _cfg.ResolvePing && (t.IsGameServer || t.Proto == "UDP"))
                ping = Pinger.PingMs(t.Ip, _cfg.PingTimeoutMs);

            var def = connected
                ? (t.IsGameServer ? CoreEvents.GameServerConnected : CoreEvents.ServiceConnected)
                : (t.IsGameServer ? CoreEvents.GameServerDisconnected : CoreEvents.ServiceDisconnected);

            // Distance from home + VPN/proxy heuristic (only meaningful for game servers).
            double? distanceKm = null;
            if (geo?.Latitude != null && geo.Longitude != null && _home != null && _home.Known)
                distanceKm = Math.Round(HomeLocator.DistanceKm(
                    _home.Latitude.Value, _home.Longitude.Value, geo.Latitude.Value, geo.Longitude.Value), 0);

            bool highPing = ping >= 0 && ping >= _cfg.VpnPingThresholdMs;
            bool tooFar = distanceKm.HasValue && distanceKm.Value >= _cfg.VpnDistanceKmThreshold;
            bool isLikelyVpn = t.IsGameServer && (highPing || tooFar);

            long totalBytes = t.BytesSent + t.BytesRecv;
            def.Emit(_bus, evt =>
            {
                evt.With("ip", t.Ip)
                    .With("port", t.Port)
                    .With("protocol", t.Proto)
                    .With("isGameServer", t.IsGameServer)
                    .With("inMatch", _match != null && _match.InMatch)
                    .With("pingMs", ping)
                    .With("distanceKm", distanceKm)
                    .With("isLikelyVPN", isLikelyVpn)
                    .With("vpnReason", isLikelyVpn ? (highPing && tooFar ? "ping+distance" : highPing ? "ping" : "distance") : null)
                    .With("bytes", totalBytes)
                    .With("bytesSent", t.BytesSent)
                    .With("bytesRecv", t.BytesRecv)
                    .With("bytesPerSec", (long)t.RateBps)
                    .With("peakBytesPerSec", (long)t.PeakRateBps)
                    .With("secondsTracked", Math.Round((DateTime.UtcNow - t.FirstSeenUtc).TotalSeconds, 1));
                if (geo != null)
                    foreach (var kv in geo.ToDict()) evt.With(kv.Key, kv.Value);
            });
        }

        private void Sweep(HashSet<string> current)
        {
            var drop = new List<string>();
            foreach (var kv in _tracked)
            {
                if (current.Contains(kv.Key)) continue;
                kv.Value.MissedPolls++;
                if (kv.Value.MissedPolls >= _cfg.GameServerDropPolls)
                {
                    if (kv.Value.Announced) Announce(kv.Value, connected: false);
                    drop.Add(kv.Key);
                }
            }
            foreach (var k in drop) _tracked.Remove(k);
        }

        private void SweepAll()
        {
            foreach (var kv in _tracked.ToList())
                if (kv.Value.Announced) Announce(kv.Value, connected: false);
            _tracked.Clear();
        }

        public void Stop() { _timer?.Dispose(); _timer = null; _udp?.Dispose(); }
        public void Dispose() => Stop();
    }
}
