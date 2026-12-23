using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using GameHelper.Core.Config;
using GameHelper.Core.Events;
using GameHelper.Core.Screen;

using GameHelper.Core;
using GameHelper.Core.Monitors;
using GameHelper.Core.Util;
using GameHelper.Core.Text;
namespace WarzoneHelper.Game
{
    public enum WarzoneGameState
    {
        UNKNOWN,
        LOADING_GAME,
        MAIN_MENU,
        LOBBY_SELECTING_MODE,
        LOBBY,
        LOBBY_SEARCHING,
        LOBBY_TRYING_TO_JOIN,
        LOBBY_CONNECTING,
        LOBBY_LOOKING_FOR_PLAYERS,
        LOBBY_CONNECTED,
        LOBBY_LOADING_LEVEL,
        LOBBY_COUNTDOWN,
        LOBBY_MATCH_STARTED,
        LOADING_MAP,
        INGAME_PREPARING_START,
        INGAME_MATCH_START,
        INGAME_MATCH_ACTION,
        INGAME_MATCH_END,
        POST_MATCH_SUMMARY
    }
    /// <summary>
    /// Drives the CV pipeline on a fixed interval: capture a frame, analyze it, diff against
    /// prior state, and emit DEPLOYED / HEALTH_CHANGED / PLAYER_DEAD / LOBBY_ID_CHANGED.
    /// These are our own events and run regardless of whether Overwolf GEP fires.
    /// </summary>
    public sealed class ScreenMonitor : IMonitor
    {
        private readonly HelperConfig _cfg;
        private readonly EventBus _bus;
        private readonly ProcessTracker _proc;
        private readonly IFrameSource _source;
        private readonly WarzoneScreenAnalyzer _analyzer;
        private readonly MatchState _match;
        private Timer _timer;
        private int _busy;
        private bool? _wasCapturing;

        // Prior state for change detection
        private bool _lastDead;
        private bool _lastDeploy;
        private WarzoneGameState _lastGameState = WarzoneGameState.UNKNOWN;
        private WarzoneGameState _pendingState = WarzoneGameState.UNKNOWN;
        private int _pendingCount;
        private bool _deployedThisMatch;
        private const int GameStateConfirmFrames = 3; // ~1.5 s at the 500 ms screen poll

        // Debounce transient banner flicker
        private string _endBannerCandidate;
        private int _endBannerStreak;
        private static readonly TimeSpan ResultAfterMatchWindow = TimeSpan.FromMinutes(3);
        private const int ResultConfirmFrames = 3;
        private const int ResultRecheckMs = 100;
        private DateTime _lastInMatchUtc = DateTime.MinValue;
        private bool _wasInMatch;
        private bool _resultFiredThisMatch;
        private DateTime _resultFiredUtc = DateTime.MinValue;
        /// <summary>A reported result re-arms after this long even if no lobby gap was seen.</summary>
        private static readonly TimeSpan ResultRearmAfter = TimeSpan.FromMinutes(3);
        /// <summary>A false→true match edge re-arms only when the last result is at least this old.</summary>
        private static readonly TimeSpan ResultEdgeRearmMin = TimeSpan.FromSeconds(60);
        private const int BannerClearFramesToRearm = 5;
        private int _bannerClearFrames;
        private bool _resultRejectLogged;
        private bool _lobbyUiVisible;
        private int _lobbyUiStreak;
        private const int LobbyUiConfirmFrames = 3;
        private int _deadStreak;
        private int _deployStreak;

        // Rolling window of recently emitted chat lines to avoid re-firing scrolling text.
        private readonly RecentKeySet _recentChat = new RecentKeySet(40);
        // Chat lingers on screen for seconds while OCR garbage flickers frame-to-frame, so require a
        // message on 6 frames within an 8s window (gap-tolerant) before emitting.
        private readonly WindowedVote _chatVotes = new WindowedVote(6, TimeSpan.FromSeconds(8));
        private readonly WindowedVote _feedVotes = new WindowedVote(6, TimeSpan.FromSeconds(8));
        // Lobby id / party-set jitter between frames: only accept a value that reads identically for
        // several consecutive frames before emitting a change.
        private readonly StableValue<string> _lobby = new StableValue<string>(3);
        private readonly StableValue<string> _party = new StableValue<string>(2);
        private string _lastSpectateKey;
        private DateTime _lastPerfEmit = DateTime.MinValue;
        #region PartyCode (disabled; uncomment to re-enable)
        // private string _lastPartyCode;
        #endregion
        private string _lastInspectId;
        private string _lastGameVersion;

        public string Name => "screen";
        public IFrameSource Source => _source;

        public ScreenMonitor(HelperConfig cfg, EventBus bus, ProcessTracker proc,
            IFrameSource source, WarzoneScreenAnalyzer analyzer, MatchState match)
        {
            _cfg = cfg; _bus = bus; _proc = proc; _source = source; _analyzer = analyzer; _match = match;
        }

        public void Start()
        {
            _timer = new Timer(_ => Tick(), null, 1500, Math.Max(200, _cfg.ScreenPollMs));
        }

        private void Tick()
        {
            if (Interlocked.Exchange(ref _busy, 1) == 1) return; // skip if previous frame still processing
            try
            {
                if (!_proc.IsRunning) { SetCapturing(false); Reset(); return; }
                using (var frame = _source.Capture())
                {
                    // Null frame = game not topmost/visible. Analyze (and OCR) only when we have a
                    // real game frame, so we never read the desktop or other apps.
                    if (frame?.Bitmap == null) { SetCapturing(false); return; }
                    SetCapturing(true);
                    bool inMatch = _match != null && _match.InMatch;
                    var s = _analyzer.Analyze(frame.Bitmap, inMatch, frame.ExcludedRects);
                    Evaluate(s, inMatch);
                }
                ConfirmEndBannerFast(inMatchNow: _match != null && _match.InMatch);
            }
            catch (Exception ex) { _bus.Log($"[screen] {ex.Message}"); }
            finally { Interlocked.Exchange(ref _busy, 0); }
        }

        /// <summary>
        /// Emits MATCH_WON / MATCH_LOST from the end-of-match banner, guarded so a stray read can't fire it.
        /// The caller already guarantees the game process runs and the frame is the game's own window.
        /// On top of that a result only counts when ALL of these hold:
        ///  1. a match was actually played: we were in a match within the last
        ///     <see cref="ResultAfterMatchWindow"/> (the banner shows at the very end of a match);
        ///  2. no result was emitted for this match yet (re-armed when the next match starts);
        ///  3. the same banner text was read on <see cref="ResultConfirmFrames"/> consecutive frames;
        ///  4. no lobby UI (mode/map labels) is visible on the same frame.
        /// Rejections are logged once per showing, so a missed result can be diagnosed from the log.
        /// </summary>
        /// <summary>
        /// The regular poll runs once a second, so waiting for 3 confirming polls would take ~3 s.
        /// Once a banner candidate is seen, re-capture right away at a short interval and read only
        /// the banner (cheap compared with a full analysis), so the result is confirmed within a few
        /// hundred ms of the first sighting.
        /// </summary>
        private void ConfirmEndBannerFast(bool inMatchNow)
        {
            for (int i = 0; i < ResultConfirmFrames + 2; i++)
            {
                if (_endBannerCandidate == null || _endBannerStreak >= ResultConfirmFrames) return;
                Thread.Sleep(ResultRecheckMs);
                using (var frame = _source.Capture())
                {
                    if (frame?.Bitmap == null) return;
                    var banner = _analyzer.AnalyzeEndBanner(frame.Bitmap, frame.ExcludedRects);
                    // Lobby labels aren't re-read here; the last full analysis already checked them.
                    EvaluateMatchResult(new ScreenState { EndBanner = banner }, inMatchNow);
                }
            }
        }

        private void EvaluateMatchResult(ScreenState s, bool inMatch)
        {
            var now = DateTime.UtcNow;
            if (s.EndBanner == null) _bannerClearFrames++; else _bannerClearFrames = 0;
            if (inMatch)
            {
                if (!_wasInMatch)
                {
                    // A new match started: re-arm. Server switches at match end can flip the state
                    // back to "in match" while the banner is still up, so only re-arm once the banner
                    // has cleared and the last result is not just seconds old.
                    if (_bannerClearFrames >= BannerClearFramesToRearm && now - _resultFiredUtc > ResultEdgeRearmMin)
                        _resultFiredThisMatch = false;
                    _deployedThisMatch = false;
                }
                _lastInMatchUtc = now;
            }
            // The network match state can stay "in match" across back-to-back matches (same server,
            // no lobby gap), so the re-arm above never happens. No match is shorter than this, and a
            // banner stays up for seconds, so re-arming after it can't report one banner twice.
            if (_resultFiredThisMatch && now - _resultFiredUtc > ResultRearmAfter && _bannerClearFrames >= BannerClearFramesToRearm)
                _resultFiredThisMatch = false;
            _wasInMatch = inMatch;

            // 3. consecutive-frame confirmation
            if (s.EndBanner != null && s.EndBanner == _endBannerCandidate) _endBannerStreak++;
            else { _endBannerCandidate = s.EndBanner; _endBannerStreak = s.EndBanner != null ? 1 : 0; }
            if (s.EndBanner == null) { _resultRejectLogged = false; return; }
            if (_endBannerStreak < ResultConfirmFrames) return;

            string reject = null;
            if (_lastInMatchUtc == DateTime.MinValue || now - _lastInMatchUtc > ResultAfterMatchWindow)
                reject = "no match played recently";                                    // 1
            else if (_resultFiredThisMatch)
                reject = "result already reported for this match";                     // 2
            else if (_lobbyUiVisible)
                reject = "lobby UI visible";                                            // 4

            if (reject != null)
            {
                // Not logged right after our own result: that is the same banner still on screen.
                bool sameBanner = _resultFiredThisMatch && now - _resultFiredUtc < TimeSpan.FromSeconds(30);
                if (!_resultRejectLogged && !sameBanner)
                    _bus.Log($"[screen] Ignored '{s.EndBanner}' banner: {reject}.");
                _resultRejectLogged = true;
                return;
            }

            _resultFiredThisMatch = true;
            _resultFiredUtc = now;
            if (s.EndBanner == "victory") WarzoneEvents.MatchWon.Emit(_bus);
            else WarzoneEvents.MatchLost.Emit(_bus);
        }

        private void Evaluate(ScreenState s, bool inMatch)
        {
            // --- Game State Classification ---
            var state = WarzoneGameState.UNKNOWN;

            string searchTop = s.LobbySearchTop ?? "";
            string searchBottom = s.LobbySearchBottom ?? "";
            string gameMode = s.LobbyGameMode ?? "";
            string mapName = s.LobbyMapName ?? "";
            string specText = s.SpectatingText ?? "";

            if (inMatch)
            {
                bool isPrematch = false;
                if (!string.IsNullOrEmpty(s.DeployBannerText))
                {
                    string dbText = s.DeployBannerText.ToLowerInvariant();
                    if (dbText.Contains("deploy") || dbText.Contains("begin") || dbText.Contains("will") || dbText.Contains("in:"))
                    {
                        isPrematch = true;
                    }
                }

                if (isPrematch)
                {
                    state = WarzoneGameState.INGAME_PREPARING_START;
                }
                else if (s.DeployBannerVisible == true || specText.IndexOf("ENTERING", StringComparison.OrdinalIgnoreCase) >= 0 || specText.IndexOf("WARZONE", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    state = WarzoneGameState.INGAME_MATCH_START;
                }
                else
                {
                    state = WarzoneGameState.INGAME_MATCH_ACTION;
                }
            }
            else
            {
                if (s.IsDark == true && string.IsNullOrEmpty(s.LobbyId) && string.IsNullOrEmpty(searchTop) && string.IsNullOrEmpty(searchBottom))
                {
                    state = WarzoneGameState.LOADING_GAME;
                }
                else
                {
                    string search = (searchTop + " " + searchBottom).ToUpperInvariant();
                bool hasParty = s.PartyLines != null && s.PartyLines.Any(l => {
                    var clean = OcrFields.PlayerName.Parse(l);
                    if (clean == null || clean.Length < 4) return false;
                    if (clean.Contains(" ") && clean.Length < 8) return false;
                    char first = clean[0];
                    if (!char.IsLetter(first) && first != '[') return false;
                    return true;
                });

                bool hasMenuChrome = s.PartyLines != null && s.PartyLines.Any(l => {
                    var lower = l.ToLowerInvariant();
                    return lower.Contains("invite") || lower.Contains("party") || lower.Contains("online") || lower.Contains("friends");
                });

                if (string.IsNullOrEmpty(s.GameVersion) && 
                    string.IsNullOrEmpty(searchTop) && 
                    string.IsNullOrEmpty(searchBottom) && 
                    string.IsNullOrEmpty(gameMode) && 
                    string.IsNullOrEmpty(mapName) && 
                    string.IsNullOrEmpty(s.LobbyId) &&
                    !hasParty)
                {
                    state = WarzoneGameState.LOADING_GAME;
                }
                else if (string.IsNullOrEmpty(searchTop) && 
                          string.IsNullOrEmpty(searchBottom) && 
                          string.IsNullOrEmpty(gameMode) && 
                          string.IsNullOrEmpty(s.LobbyId) &&
                          !hasParty && !hasMenuChrome)
                {
                    state = WarzoneGameState.MAIN_MENU;
                }
                else if (!string.IsNullOrEmpty(s.LobbyId) && 
                          !hasParty && !hasMenuChrome &&
                          string.IsNullOrEmpty(searchTop) &&
                          string.IsNullOrEmpty(searchBottom))
                {
                    state = WarzoneGameState.LOADING_MAP;
                }
                else
                {
                    if (search.Contains("MATCH STARTED"))
                    {
                        state = WarzoneGameState.LOBBY_MATCH_STARTED;
                    }
                    else if (search.Contains("LOADING LEVEL") || search.Contains("WAITING"))
                    {
                        state = WarzoneGameState.LOBBY_LOADING_LEVEL;
                    }
                    else if (search.Contains("CONNECTED"))
                    {
                        state = WarzoneGameState.LOBBY_CONNECTED;
                    }
                    else if (search.Contains("LOOKING"))
                    {
                        state = WarzoneGameState.LOBBY_LOOKING_FOR_PLAYERS;
                    }
                    else if (search.Contains("CONNECTING"))
                    {
                        state = WarzoneGameState.LOBBY_CONNECTING;
                    }
                    else if (search.Contains("TRYING") || search.Contains("JOIN"))
                    {
                        state = WarzoneGameState.LOBBY_TRYING_TO_JOIN;
                    }
                    else if (search.Contains("SEARCHING"))
                    {
                        state = WarzoneGameState.LOBBY_SEARCHING;
                    }
                    else if (search.Contains("BEGINNING") || System.Text.RegularExpressions.Regex.IsMatch(search, @"\b[1-9]\b"))
                    {
                        state = WarzoneGameState.LOBBY_COUNTDOWN;
                    }
                    else if (s.PartyLines != null && s.PartyLines.Length > 0 && s.PartyLines.Any(l => l.Contains("SEARCHING FOR PLAYERS")))
                    {
                        state = WarzoneGameState.LOBBY_SEARCHING;
                    }
                    else if (s.PartyLines != null && s.PartyLines.Length > 0 && s.PartyLines.Any(l => l.Contains("PLAYERS") && !l.Contains("MORE")))
                    {
                        state = WarzoneGameState.LOBBY_CONNECTING;
                    }
                    else
                    {
                        if (mapName.IndexOf("WARZI", StringComparison.OrdinalIgnoreCase) >= 0 || 
                            gameMode.IndexOf("PLAY", StringComparison.OrdinalIgnoreCase) >= 0 || 
                            (hasMenuChrome && string.IsNullOrEmpty(gameMode)))
                        {
                            state = WarzoneGameState.LOBBY_SELECTING_MODE;
                        }
                        else
                        {
                            state = WarzoneGameState.LOBBY;
                        }
                    }
                }
            }
        }

            // The classification is a per-frame guess (one bright frame = "match start"); only report
            // a new state once it has been seen on GameStateConfirmFrames ticks in a row.
            if (state == _lastGameState) { _pendingState = state; _pendingCount = 0; }
            else if (state != _pendingState) { _pendingState = state; _pendingCount = 1; }
            else _pendingCount++;

            if (state != _lastGameState && _pendingCount >= GameStateConfirmFrames)
            {
                var prev = _lastGameState;
                _lastGameState = state;
                WarzoneEvents.GameStateChanged.Emit(_bus, e => e
                    .With("state", state.ToString())
                    .With("previous", prev.ToString()));
            }
            // Health disabled — the bar-fill estimate is unreliable and unused.
            // if (inMatch && s.HealthFraction.HasValue)
            // {
            //     double h = Math.Round(s.HealthFraction.Value, 2);
            //     if (!_lastHealth.HasValue || Math.Abs(h - _lastHealth.Value) >= 0.08)
            //     {
            //         var prev = _lastHealth;
            //         _lastHealth = h;
            //         WarzoneEvents.HealthChanged.Emit(_bus, e => e
            //             .With("health", h).With("previous", prev));
            //     }
            // }

            // Death (red banner; require 2 consecutive frames to fire, reset when it clears). In-match only.
            if (inMatch && s.DeathBannerVisible == true) _deadStreak++; else _deadStreak = 0;
            bool dead = _deadStreak >= 2;
            if (dead && !_lastDead)
                WarzoneEvents.PlayerDead.Emit(_bus);
            _lastDead = dead;

            // Lobby labels come only from the full analysis; the fast banner re-checks reuse this.
            // Single-frame OCR noise in those regions must not block a result: require the labels on
            // several consecutive full analyses.
            bool lobbyNow = !string.IsNullOrEmpty(s.LobbyGameMode) || !string.IsNullOrEmpty(s.LobbyMapName);
            _lobbyUiStreak = lobbyNow ? _lobbyUiStreak + 1 : 0;
            _lobbyUiVisible = _lobbyUiStreak >= LobbyUiConfirmFrames;
            EvaluateMatchResult(s, inMatch);

            // Deploy prompt
            if (s.DeployBannerVisible == true) _deployStreak++; else _deployStreak = 0;
            bool deploy = _deployStreak >= 2;
            // The brightness test also fires on bright scenery; report the deploy once per match.
            if (deploy && !_lastDeploy && !_deployedThisMatch)
            {
                _deployedThisMatch = true;
                WarzoneEvents.Deployed.Emit(_bus);
            }
            _lastDeploy = deploy;

            // Lobby ID — OCR flips a digit between frames (e.g. 59.. vs 55..), so only accept a value
            // that reads identically for several consecutive frames before emitting a change.
            if (!string.IsNullOrEmpty(s.LobbyId))
            {
                var prev = _lobby.HasValue ? _lobby.Value : null;
                if (_lobby.Observe(s.LobbyId))
                    WarzoneEvents.LobbyIdChanged.Emit(_bus, e => e
                        .With("lobbyId", s.LobbyId).With("previous", prev));
            }

            // Chat: parse OCR lines into "[CHANNEL] name" + body messages, emit each once.
            if (s.ChatLines != null && s.ChatLines.Length > 0)
            {
                var now = DateTime.UtcNow;
                foreach (var msg in ChatParser.Parse(s.ChatLines))
                {
                    if (_recentChat.Contains(msg.Key)) continue;   // already emitted this message
                    if (!_chatVotes.Cast(msg.Key, now)) continue;  // not confident yet
                    _recentChat.Add(msg.Key);
                    #region OCR dump — confident chat messages
                    GameHelper.Core.Screen.OcrDump.Dump("chat", $"[{msg.Channel}] {msg.Name}: {msg.Text}");
                    #endregion
                    WarzoneEvents.ChatMessage.Emit(_bus, e2 => e2
                        .With("channel", msg.Channel).With("name", msg.Name).With("text", msg.Text));
                }
                _chatVotes.Prune(now);
            }

            // Party list (lobby): parse OCR lines into structured members, then emit only when the
            // set is STABLE across consecutive frames (OCR jitters frame-to-frame) and has changed.
            if (s.PartyLines != null && s.PartyLines.Length > 0)
            {
                var members = PartyParser.Parse(s.PartyLines);
                #region OCR dump — validated player names
                foreach (var m in members) GameHelper.Core.Screen.OcrDump.Dump("names", m.Name);
                #endregion
                // Include the section in the stable key so a member moving PARTY<->ONLINE re-emits.
                var key = string.Join("|", members.Select(m => (m.Group ?? "") + ":" + m.Key));

                if (key.Length > 0 && _party.Observe(key))
                {
                    var payload = members.Select(m => new Dictionary<string, object> {
                        { "name", m.Name }, { "level", m.Level }, { "group", m.Group } }).ToArray();
                    // A large top-right list is the full match/lobby roster, not your party.
                    var def = s.PartyIsMatchList ? WarzoneEvents.MatchListChanged : WarzoneEvents.PartyListChanged;
                    // Self position: topmost in the lobby party panel, bottommost in the in-game squad.
                    int selfIndex = s.PartyIsMatchList ? -1 : (inMatch ? payload.Length - 1 : 0);
                    def.Emit(_bus, e => e
                        .With("members", payload).With("count", payload.Length).With("selfIndex", selfIndex));
                }
            }

            #region PartyCode (disabled: party codes no longer exist in the game; uncomment to re-enable)
            // // Party code (cached; persists until it changes, not per match).
            // if (!string.IsNullOrEmpty(s.PartyCode) && s.PartyCode != _lastPartyCode)
            // {
            //     _lastPartyCode = s.PartyCode;
            //     WarzoneEvents.PartyCodeChanged.Emit(_bus, e => e.With("code", s.PartyCode));
            // }
            #endregion

            // Build/version watermark (confidence-gated): a change in ANY part means the game updated.
            if (!string.IsNullOrEmpty(s.GameVersion) && s.GameVersion != _lastGameVersion)
            {
                var prev = _lastGameVersion;
                _lastGameVersion = s.GameVersion;
                var parsed = GameVersionParser.Parse(s.GameVersion);   // raw + version/config/changelist/epoch/platform/hash
                WarzoneEvents.GameVersionChanged.Emit(_bus, e =>
                {
                    foreach (var kv in parsed) e.With(kv.Key, kv.Value);
                    e.With("previous", prev);
                });
            }

            // Inspect-player: emit when a new player's details are read.
            if (s.Inspect != null && s.Inspect.TryGetValue("activisionId", out var aid) && aid != null
                && aid.ToString() != _lastInspectId)
            {
                _lastInspectId = aid.ToString();
                WarzoneEvents.PlayerInspected.Emit(_bus, e =>
                { foreach (var kv in s.Inspect) e.With(kv.Key, kv.Value); });
            }

            // Perf overlay: throttle to ~1/3s since FPS/clock churn every frame.
            if (s.Perf != null && (DateTime.UtcNow - _lastPerfEmit).TotalSeconds >= 3)
            {
                _lastPerfEmit = DateTime.UtcNow;
                WarzoneEvents.PerfStats.Emit(_bus, e =>
                {
                    foreach (var kv in s.Perf) e.With(kv.Key, kv.Value);
                });
            }

            // Killfeed + event log: emit each new entry once (feed lines persist across frames).
            if (s.FeedLines != null && s.FeedLines.Length > 0)
            {
                var now = DateTime.UtcNow;
                foreach (var item in FeedParser.Parse(s.FeedLines))
                {
                    if (_recentChat.Contains(item.Key)) continue;
                    if (!_feedVotes.Cast(item.Key, now)) continue;
                    _recentChat.Add(item.Key);
                    #region OCR dump — parsed killfeed entries
                    GameHelper.Core.Screen.OcrDump.Dump("feed", item.Type == "kill"
                        ? $"{item.Killer} > {item.Victim}" : $"{item.Player} {item.Event}");
                    #endregion
                    if (item.Type == "kill")
                        WarzoneEvents.KillfeedEntry.Emit(_bus, e => e
                            .With("killer", item.Killer).With("victim", item.Victim));
                    else
                        WarzoneEvents.KillfeedEntry.Emit(_bus, e => e
                            .With("player", item.Player).With("event", item.Event));
                }
                _feedVotes.Prune(now);
            }

            // Spectating (when dead): emit on change of spectated player.
            if (!string.IsNullOrEmpty(s.SpectatingName))
            {
                var specKey = TextOps.Norm(s.SpectatingName) + s.SpectatingId;
                if (specKey != _lastSpectateKey)
                {
                    _lastSpectateKey = specKey;
                    WarzoneEvents.SpectatingPlayer.Emit(_bus, e => e
                        .With("name", s.SpectatingName).With("id", s.SpectatingId));
                }
            }

            // Queue status: if top or bottom queue status is populated, emit QUEUE_STATE_CHANGED
            bool isSearching = !string.IsNullOrEmpty(s.LobbySearchTop) || !string.IsNullOrEmpty(s.LobbySearchBottom);
            string queueText = s.LobbySearchTop ?? s.LobbySearchBottom;
            string qKey = $"{isSearching}:{queueText}";
            if (qKey != _lastQueueKey)
            {
                _lastQueueKey = qKey;
                CoreEvents.QueueStateChanged.Emit(_bus, e => e
                    .With("isSearching", isSearching)
                    .With("statusText", queueText)
                    .With("gameMode", s.LobbyGameMode)
                    .With("mapName", s.LobbyMapName));
            }
        }

        private string _lastQueueKey;



        private void SetCapturing(bool active)
        {
            if (_wasCapturing == active) return;
            _wasCapturing = active;
            _bus.Log(active
                ? "[screen] game is foreground — CV active"
                : "[screen] game not foreground — CV idle (no capture/OCR)");
        }

        private void Reset()
        {
            _lastDead = false; _lastDeploy = false;
            _deadStreak = _deployStreak = 0;
            _chatVotes.Clear();
            // _lobby (StableValue) intentionally kept across matches until a new id stabilizes.
        }

        public void Stop() { _timer?.Dispose(); _timer = null; }
        public void Dispose() { Stop(); _source?.Dispose(); }
    }
}
