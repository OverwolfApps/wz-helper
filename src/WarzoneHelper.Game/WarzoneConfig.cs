using GameHelper.Core.Config;

namespace WarzoneHelper.Game
{
    /// <summary>
    /// Warzone-specific configuration: fills in the generic <see cref="HelperConfig"/> hooks with
    /// Call of Duty defaults and adds the Warzone-only fields (screen regions, self name, player
    /// cache). Serialized as the whole per-game settings file, so every generic knob is tunable
    /// per game too.
    /// </summary>
    public sealed class WarzoneConfig : HelperConfig
    {
        public WarzoneConfig()
        {
            // Process
            GameProcessNames = new[] { "cod", "cod.exe" };

            // Log / cache directories
            WatchPaths = new[]
            {
                @"%USERPROFILE%\Documents\Call of Duty",
                @"%LOCALAPPDATA%\Activision",
                @"%PROGRAMDATA%\Battle.net\Logs"
            };

            // CoD PC game UDP ports
            GameUdpPorts = new[] { 3074, 3075, 3076, 3077, 3078, 3079, 3478, 4379, 4380 };
            GameUdpPortRangeStart = new[] { 27000 };
            GameUdpPortRangeEnd = new[] { 27031 };
            // :44998 is the dominant Warzone match-server port across the event logs — treat a peer
            // there with real traffic as the game server immediately (ephemeral-port servers are
            // still caught by throughput).
            GameServerPorts = new[] { 44998 };

            // Warzone connects to TWO servers on :44998 per match (back-to-back): a lower-throughput
            // lobby/session server then the actual gameplay server (~15-37 KB/s). We still ANNOUNCE
            // both (>=Traffic B/s) so nothing vanishes from the logs, but only the high-throughput one
            // (>=Min B/s) is classified as the game server that flips the in-match state — the lower
            // one shows as a SERVICE. Tune the split if a real match ever fails to register.
            GameServerTrafficBytesPerSec = 3000;  // announce floor (below this = ignored idle UDP)
            GameServerMinBytesPerSec = 7500;      // game-server vs service split (>= this = game server).
                                                  // Lowered so the real match server is caught every
                                                  // match; lower ones still show as SERVICE. The set-
                                                  // based match state absorbs the lobby+game double.

            // Activision status API + CoD title filter
            StatusApiUrl = "https://prod-psapi.infra-ext.activision.com/open/api/apexrest/oshp/landingpage";
            StatusGameTitles = new[] { "warzone", "black ops", "modern warfare", "call of duty" };
        }

        /// <summary>Your own player name (letters compared loosely) so the roster marks you as self.</summary>
        public string PlayerSelfName { get; set; } = "";
        /// <summary>Persistent multi-session player cache (minified JSON).</summary>
        public string PlayerCacheFile { get; set; } = "%APPDATA%\\GameHelper\\warzone\\players.json";
        /// <summary>Name-similarity (0..1) at/above which a new read is linked to an existing cached
        /// player instead of creating a new one (kills OCR-variant duplicates / made-up players).</summary>
        public double PlayerFuzzyThreshold { get; set; } = 0.84;
        /// <summary>Debug: append unique raw OCR reads (party codes, lobby ids, version watermarks,
        /// chat/feed/inspect, ...) to txt files under %APPDATA%\GameHelper\warzone\dumps so we can
        /// find patterns for strings we don't fully parse yet. Off in normal use.</summary>
        public bool DebugDumpOcr { get; set; } = false;
        /// <summary>When true, newly-confirmed player names are validated online against Activision's
        /// checkUsername endpoint (in the background); a name it explicitly rejects is dropped.
        /// NOTE: that endpoint is behind Akamai bot management and returns 403 to automated requests
        /// (the cookie needs a real browser JS challenge), so this is effectively a no-op today —
        /// it fails to "unknown" and never false-rejects. Left as opt-in plumbing in case a valid
        /// session cookie can be supplied later (e.g. from the Overwolf webview). Off by default.</summary>
        public bool VerifyUsernamesOnline { get; set; } = false;
        /// <summary>Screen regions (normalized 0..1) for the analyzer. See <see cref="ScreenRegions"/>.</summary>
        public ScreenRegions Regions { get; set; } = new ScreenRegions();

        // --- Game Launcher Settings ---
        public string GameInstallPath { get; set; } = @"G:\Games\Battle.net\Call of Duty";
        public bool AutoLaunchGame { get; set; } = true;
        public bool AutoRestartOnCrash { get; set; } = true;
        /// <summary>Kill the game when its window stops responding for HangKillSeconds. Off by default:
        /// long loads can look like a hang.</summary>
        public bool AutoKillOnHang { get; set; } = false;
        public int HangKillSeconds { get; set; } = 60;

        // --- Sound cues through Voicemeeter (see SoundCueMonitor) ---
        /// <summary>Event name → sound file, or a list of files of which a random one plays each time.
        /// An empty or missing entry disables that cue.</summary>
        [Newtonsoft.Json.JsonProperty(ItemConverterType = typeof(StringOrListConverter))]
        public System.Collections.Generic.Dictionary<string, string[]> SoundCues { get; set; } =
            new System.Collections.Generic.Dictionary<string, string[]>
            {
                { SoundCueMonitor.MatchWonEvent, new string[0] },
                { SoundCueMonitor.MatchLostEvent, new string[0] },
                { SoundCueMonitor.DeathEvent, new string[0] },
                { SoundCueMonitor.KillEvent, new string[0] },
            };
        /// <summary>Voicemeeter strip/bus muted while a sound plays (Strip[0] = first input, Bus[0] = A1 output).</summary>
        public string SoundMuteBus { get; set; } = "Strip[0]";
        /// <summary>What is switched on <see cref="SoundMuteBus"/> while a sound plays: "Mute" mutes it
        /// (set to 1), a bus name such as "B1" stops it routing to that bus (set to 0). Restored after.</summary>
        public string SoundMuteParam { get; set; } = "B1";
        /// <summary>Extra Voicemeeter parameters set while a sound plays and put back afterwards, e.g.
        /// route the recorder to B1 and not to B2. Only values that differ are changed and restored.</summary>
        [Newtonsoft.Json.JsonProperty(ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace)]
        public System.Collections.Generic.Dictionary<string, float> SoundPlaybackParams { get; set; } =
            new System.Collections.Generic.Dictionary<string, float> { ["Recorder.B1"] = 1, ["Recorder.B2"] = 0 };
        /// <summary>Key held while the recorder starts (push-to-talk).</summary>
        public char SoundHoldKey { get; set; } = 'Y';
        /// <summary>Time the key is held before the sound starts, in ms.</summary>
        public int SoundKeyLeadMs { get; set; } = 500;
        /// <summary>Extra time the key stays held after the sound has finished, in ms.</summary>
        public int SoundKeyHoldMs { get; set; } = 500;
        /// <summary>Virtual-key code that toggles all sound cues on/off (0x7B = F12, 0 = no hotkey).</summary>
        public int SoundToggleKey { get; set; } = 0x7B;
        /// <summary>Wait used when a sound's length can't be read, in ms.</summary>
        public int SoundFallbackDurationMs { get; set; } = 10000;
        public string VoicemeeterRemoteDll { get; set; } = @"C:\Program Files (x86)\VB\Voicemeeter\VoicemeeterRemote64.dll";

        // --- Orbolay overlay notifications (see OrbolayNotifier) ---
        /// <summary>Event name → notification text ({field} = event data field). Empty or missing = no notification.</summary>
        public System.Collections.Generic.Dictionary<string, string> OrbolayNotifications { get; set; } =
            new System.Collections.Generic.Dictionary<string, string>
            {
                { SoundCueMonitor.MatchWonEvent, "Victory!" },
                { SoundCueMonitor.MatchLostEvent, "Defeat" },
                { SoundCueMonitor.DeathEvent, "" },
                { SoundCueMonitor.KillEvent, "" },
                { SoundCueMonitor.ToggledEvent, "Sound cues {state}" },
            };
        public string OrbolayTitle { get; set; } = "Warzone Helper";
        /// <summary>Icon URL shown with the notification ("" = none).</summary>
        public string OrbolayIcon { get; set; } = "";
        /// <summary>Orbolay's websocket port (its config.json "port").</summary>
        public int OrbolayPort { get; set; } = 6888;
    }

    /// <summary>
    /// A screen region anchored to an edge/corner so it stays correct across aspect ratios.
    /// Anchor is any combination of top/bottom/left/right (or "center"); X/Y are the offset (as
    /// fractions of the frame) FROM the anchored edge(s) — from center when an axis isn't anchored —
    /// and W/H are the size fractions. Deserializable from JSONC.
    /// </summary>
    public sealed class Region
    {
        public string Anchor { get; set; } = "topleft";
        public double X { get; set; }
        public double Y { get; set; }
        public double W { get; set; }
        public double H { get; set; }
        public Region() { }
        public Region(string anchor, double x, double y, double w, double h)
        { Anchor = anchor; X = x; Y = y; W = w; H = h; }

        private const double SafeAspect = 16.0 / 9.0;

        /// <summary>
        /// The area the fractions refer to: the whole frame, or (<paramref name="safeArea"/>) the centred
        /// 16:9 part of it, which is where the game keeps its HUD on wider or taller screens.
        /// </summary>
        private static System.Drawing.Rectangle Area(int frameWidth, int frameHeight, bool safeArea)
        {
            int w = frameWidth, h = frameHeight, x = 0, y = 0;
            if (safeArea)
            {
                double aspect = (double)frameWidth / frameHeight;
                if (aspect > SafeAspect) { w = (int)(frameHeight * SafeAspect); x = (frameWidth - w) / 2; }
                else if (aspect < SafeAspect) { h = (int)(frameWidth / SafeAspect); y = (frameHeight - h) / 2; }
            }
            return new System.Drawing.Rectangle(x, y, w, h);
        }

        /// <summary>
        /// Pixel rectangle of this region in a frame of the given size. The one place this is computed:
        /// the analyzer crops with it and the region editors draw with it (tools/region-editor.html
        /// carries a line-by-line port), so a box in an editor is exactly what gets read.
        /// </summary>
        public System.Drawing.Rectangle ToRect(int frameWidth, int frameHeight, bool safeArea)
        {
            var area = Area(frameWidth, frameHeight, safeArea);
            int w = (int)(W * area.Width);
            int h = (int)(H * area.Height);
            var a = (Anchor ?? "topleft").ToLowerInvariant();

            int x;
            if (a.Contains("right")) x = frameWidth - area.X - (int)(X * area.Width) - w;
            else if (a.Contains("left")) x = area.X + (int)(X * area.Width);
            else x = area.X + (area.Width - w) / 2 + (int)(X * area.Width);

            int y;
            if (a.Contains("bottom")) y = frameHeight - area.Y - (int)(Y * area.Height) - h;
            else if (a.Contains("top")) y = area.Y + (int)(Y * area.Height);
            else y = area.Y + (area.Height - h) / 2 + (int)(Y * area.Height);

            x = Clamp(x, 0, frameWidth - 1); y = Clamp(y, 0, frameHeight - 1);
            w = Clamp(w, 1, frameWidth - x); h = Clamp(h, 1, frameHeight - y);
            return new System.Drawing.Rectangle(x, y, w, h);
        }

        /// <summary>Inverse of <see cref="ToRect"/>: sets X/Y/W/H (rounded to 4 decimals) from a pixel
        /// rectangle, keeping the anchor.</summary>
        public void SetFromRect(double x, double y, double width, double height, int frameWidth, int frameHeight, bool safeArea)
        {
            var area = Area(frameWidth, frameHeight, safeArea);
            double aw = area.Width, ah = area.Height;
            var a = (Anchor ?? "topleft").ToLowerInvariant();
            W = Fraction(width, area.Width);
            H = Fraction(height, area.Height);
            // The pixel size ToRect will compute from the stored fractions, with its integer maths,
            // so the anchored offset puts the box back where it was drawn.
            int w = (int)(W * area.Width), h = (int)(H * area.Height);
            if (a.Contains("right")) X = Fraction(frameWidth - area.X - x - w, area.Width);
            else if (a.Contains("left")) X = Fraction(x - area.X, area.Width);
            else X = Fraction(x - area.X - (area.Width - w) / 2, area.Width);
            if (a.Contains("bottom")) Y = Fraction(frameHeight - area.Y - y - h, area.Height);
            else if (a.Contains("top")) Y = Fraction(y - area.Y, area.Height);
            else Y = Fraction(y - area.Y - (area.Height - h) / 2, area.Height);
        }

        /// <summary>
        /// <paramref name="pixels"/> / <paramref name="size"/> with 4 decimals, nudged by 0.0001 when
        /// rounding would make ToRect's (int)(fraction * size) land on a neighbouring pixel.
        /// tools/region-editor.html carries the same function.
        /// </summary>
        internal static double Fraction(double pixels, int size)
        {
            int target = (int)System.Math.Round(pixels, System.MidpointRounding.AwayFromZero);
            double f = Round(pixels / size);
            for (int i = 0; i < 3; i++)
            {
                int got = (int)(f * size);
                if (got < target) f = Round(f + 0.0001);
                else if (got > target) f = Round(f - 0.0001);
                else break;
            }
            return f;
        }

        private static int Clamp(int v, int lo, int hi) => v < lo ? lo : (v > hi ? hi : v);
        private static double Round(double v) => System.Math.Round(v, 4, System.MidpointRounding.AwayFromZero);
    }

    // Defaults measured from 3440x1440 (21:9) reference frames in .references/Screenshots and
    // expressed with edge anchors so they hold on other aspect ratios (16:9, 16:10, ...).
    public sealed class ScreenRegions
    {
        // Deploy countdown ("Deployment will begin in: NN"), upper-center.
        public Region DeployBanner { get; set; } = new Region("top", 0.0, 0.08, 0.16, 0.18);
        // Death / "You were killed by" banner, upper-center.
        public Region DeathBanner { get; set; } = new Region("top", 0.0, 0.10, 0.40, 0.14);
        // Health/armor bar (shown when damaged), low-center.
        public Region Health { get; set; } = new Region("bottom", 0.0, 0.08, 0.16, 0.02);
        // Lobby/session ID (~19 digits), very bottom-left corner (in-match).
        public Region LobbyId { get; set; } = new Region("bottomleft", 0.0, 0.004, 0.11, 0.024);
        // Build/version watermark ("12.11.27503415[...]") — bottom-RIGHT corner; tune with the region editor.
        public Region Version { get; set; } = new Region("bottomright", 0.0, 0.006, 0.26, 0.02);
        // In-game chat: upper-right stack of "[CHANNEL] name / message" lines.
        public Region Chat { get; set; } = new Region("topright", 0.0, 0.14, 0.23, 0.28);
        // Lobby player panel, top-right (small = your PARTY, large = full MATCH/lobby list).
        public Region Party { get; set; } = new Region("topright", 0.13, 0.12, 0.21, 0.36);
        // In-match squad panel, bottom-left (teammates + cash).
        public Region InGameSquad { get; set; } = new Region("bottomleft", 0.0, 0.025, 0.13, 0.285);
        // "SPECTATING: name#id" panel, bottom-center (when dead/spectating).
        public Region Spectating { get; set; } = new Region("bottom", 0.0, 0.17, 0.26, 0.10);
        // Perf/telemetry overlay strip along the very top (FPS / LATENCY / GAME LATENCY / etc.).
        public Region TopBar { get; set; } = new Region("topleft", 0.06, 0.0, 0.70, 0.032);
        // Killfeed + event log, left-middle ("<killer> [icon] <victim>" and "<player> Disconnected").
        public Region Feed { get; set; } = new Region("left", 0.0, 0.015, 0.18, 0.17);
        #region PartyCode (disabled: party codes no longer exist in the game; uncomment to re-enable)
        // // "YOUR PARTY CODE" value (big centered code, e.g. 6V4DK) on the party-code menu. Tight box
        // // over just the code — tune with the region editor (use the OCR dump to confirm it reads it).
        // public Region PartyCode { get; set; } = new Region("center", 0.0, -0.10, 0.14, 0.06);
        #endregion
        // Inspect-player detail panel (right side): name#id, platform, level, rank, input.
        public Region Inspect { get; set; } = new Region("topright", 0.02, 0.10, 0.32, 0.76);
        // Lobby top-center search/queue status.
        public Region LobbySearchTop { get; set; } = new Region("top", 0.0, 0.0, 0.35, 0.035);
        // Lobby bottom-left search/queue status box.
        public Region LobbySearchBottom { get; set; } = new Region("bottomleft", 0.04, 0.15, 0.16, 0.06);
        // Lobby game mode label (bottom-left).
        public Region LobbyGameMode { get; set; } = new Region("bottomleft", 0.04, 0.30, 0.16, 0.04);
        // Lobby map name label (bottom-left).
        public Region LobbyMapName { get; set; } = new Region("bottomleft", 0.04, 0.24, 0.16, 0.06);
        // End-of-match result banner (huge "VICTORY" / "DEFEAT"), center. Measured from 3440x1439
        // victory screens: text spans x 0.19-0.81, y 0.38-0.67.
        public Region EndBanner { get; set; } = new Region("center", 0.0, 0.025, 0.66, 0.32);

        /// <summary>Names of the regions measured against the whole frame. All others are measured
        /// against the centred 16:9 safe area (see <see cref="Region.ToRect"/>).
        /// tools/region-editor.html carries the same list.</summary>
        public static readonly string[] FullFrameRegions =
            { nameof(TopBar), nameof(Version), nameof(LobbyId), nameof(EndBanner) };

        /// <summary>Whether the named region is measured against the 16:9 safe area.</summary>
        public static bool UsesSafeArea(string regionName) =>
            System.Array.IndexOf(FullFrameRegions, regionName) < 0;

        /// <summary>Whether <paramref name="region"/> (one of this object's regions) is measured
        /// against the 16:9 safe area.</summary>
        public bool UsesSafeArea(Region region) =>
            region != TopBar && region != Version && region != LobbyId && region != EndBanner;
    }
}
