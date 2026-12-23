using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text.RegularExpressions;
using GameHelper.Core.Config;
using Region = GameHelper.Core.Screen.Region; // not System.Drawing.Region

using GameHelper.Core.Screen;
namespace WarzoneHelper.Game
{
    /// <summary>Result of analysing a single frame. Nulls mean "not determined this frame".</summary>
    public sealed class ScreenState
    {
        // public double? HealthFraction;   // health disabled (unreliable, unused)
        public bool? DeathBannerVisible;
        public bool? DeployBannerVisible;
        public string DeployBannerText;
        public string LobbyId;
        public string[] ChatLines;    // OCR'd in-game chat lines (in-match only)
        public string[] PartyLines;   // OCR'd player-list lines (party or match/lobby list)
        public bool PartyIsMatchList; // true when the player list is the large match/lobby list
        public string SpectatingName; // player currently being spectated (id stripped)
        public string SpectatingId;   // the #NNNN suffix, if read
        #region PartyCode (disabled: party codes no longer exist in the game; uncomment to re-enable)
        // public string PartyCode;      // cached party/invite code (persists until it changes)
        #endregion
        public string GameVersion;    // on-screen build/version watermark (confidence-gated)
        public Dictionary<string, object> Inspect; // inspect-player panel details (activisionId, ...)
        public System.Collections.Generic.Dictionary<string, object> Perf; // top overlay telemetry
        public string[] FeedLines;    // killfeed + event-log lines (in-match)
        public string LobbySearchTop;
        public string LobbySearchBottom;
        public string LobbyGameMode;
        public string LobbyMapName;
        public string SpectatingText;
        public bool? IsDark;
        public string EndBanner;      // "victory" / "defeat" when the end-of-match banner shows
    }

    /// <summary>
    /// Heuristic CV over configured HUD regions. Color/fill sampling is resolution-independent
    /// (regions are normalized); lobby ID uses OCR. Thresholds are deliberately conservative and
    /// tunable against the frames in wz-helper/.references/Screenshots.
    /// </summary>
    public sealed class WarzoneScreenAnalyzer
    {
        private readonly ScreenRegions _regions;
        private readonly IOcrEngine _ocr;
        private readonly bool _grayByValue;
        // "SPECTATING: Kazu_15#4138899" — capture name and the #id suffix.
        private static readonly Regex SpectateRegex = new Regex(
            @"([A-Za-z0-9_\-\[\] ]{3,})#(\d{3,})", RegexOptions.Compiled);
        // Below this crop size Tesseract/leptonica prints "Image too small to scale!!" to stderr.
        private const int MinOcrPx = 8;

        public WarzoneScreenAnalyzer(ScreenRegions regions, IOcrEngine ocr, bool grayscaleByValue = true)
        {
            _regions = regions ?? new ScreenRegions();
            _ocr = ocr ?? new NullOcrEngine();
            _grayByValue = grayscaleByValue;
        }

        private IList<Rectangle> _excluded;

        // Per-field confidence gates (rolling-window vote before a value is set).
        private readonly FieldTracker _lobbyId = new FieldTracker(OcrFields.LobbyId);
        private readonly FieldTracker _spectateName = new FieldTracker(OcrFields.PlayerName);
        private readonly FieldTracker _spectateId = new FieldTracker(OcrFields.SpectateId);
        #region PartyCode (disabled; uncomment to re-enable)
        // private readonly FieldTracker _partyCode = new FieldTracker(OcrFields.PartyCode);
        #endregion
        private readonly FieldTracker _gameVersion = new FieldTracker(OcrFields.GameVersion);
        // Transient texts: they clear again ~3 s (6 reads) after leaving the screen, so "searching" and
        // "deploying" don't stay stuck.
        private readonly FieldTracker _lobbySearchTop = new FieldTracker(Transient(OcrFields.QueueStatus));
        private readonly FieldTracker _lobbySearchBottom = new FieldTracker(Transient(OcrFields.QueueStatus));
        private readonly FieldTracker _deployBannerText = new FieldTracker(new OcrField { Name = "deployBannerText", MinLength = 4, MaxLength = 50, Clean = str => str.Trim(), ExpireAfterMisses = 6 });

        private static OcrField Transient(OcrField f)
        {
            var copy = f.Clone();
            copy.ExpireAfterMisses = 6;
            return copy;
        }

        public ScreenState Analyze(Bitmap frame, bool inMatch, IList<Rectangle> excluded = null)
        {
            _excluded = excluded;
            var s = new ScreenState();
            if (frame == null) return s;

            // Deploy is a match-START signal, so it must run even out of match. Health and the death
            // banner only make sense during an actual match — don't sample them otherwise (avoids
            // false reds from menus and wasted work).
            s.DeployBannerVisible = DetectBrightBanner(frame, _regions.DeployBanner, minRatio: 0.25);
            if (inMatch)
            {
                // Health disabled (unreliable, unused): s.HealthFraction = EstimateHealth(frame, _regions.Health);
                s.DeathBannerVisible = DetectReddishBanner(frame, _regions.DeathBanner, minRatio: 0.10);
            }

            // Skip all OCR for undersized frames (e.g. loading), which otherwise trip Tesseract's
            // "Image too small to scale" errors and produce garbage.
            if (_ocr.Available && frame.Width >= 320 && frame.Height >= 240)
            {
                // Top telemetry overlay (FPS / LATENCY / GAME LATENCY / ...). Shown in lobby and match.
                var perfText = ReadRegion(frame, _regions.TopBar, OcrFields.PerfStripWhitelist, singleLine: true);
                var perf = PerfParser.Parse(perfText);
                if (perf.Count > 0) s.Perf = perf;

                var lobbyText = ReadRegion(frame, _regions.LobbyId, OcrFields.LobbyId.Whitelist, singleLine: true);
                _lobbyId.Observe(lobbyText);       // confidence-gated (validated inside)
                s.LobbyId = _lobbyId.Value;
                #region OCR dump — only successful (validated) reads
                OcrDump.Dump("lobbyid", OcrFields.LobbyId.Parse(lobbyText));
                #endregion

                // Build/version watermark (shown in menus and in-match). Confidence-gated so it only
                // surfaces once it's been read consistently — then a change means the game updated.
                var versionText = ReadRegion(frame, _regions.Version, OcrFields.GameVersion.Whitelist, singleLine: true);
                _gameVersion.Observe(versionText);
                s.GameVersion = _gameVersion.Value;
                #region OCR dump
                OcrDump.Dump("version", OcrFields.GameVersion.Parse(versionText));
                #endregion

                if (inMatch)
                {
                    // Chat overlay (upper-right) -> grouped into messages by ChatParser.
                    s.ChatLines = ScreenOps.SplitLines(ReadRegion(frame, _regions.Chat, null, singleLine: false));
                    // In a match the player list is the bottom-left squad panel.
                    s.PartyLines = ScreenOps.SplitLines(ReadRegion(frame, _regions.InGameSquad, null, singleLine: false));
                    // Killfeed + event log (left-middle) — names of enemies and disconnects.
                    s.FeedLines = ScreenOps.SplitLines(ReadRegion(frame, _regions.Feed, null, singleLine: false));
                    // Spectating panel (bottom-center) when dead.
                    var spec = ReadRegion(frame, _regions.Spectating, null, singleLine: false);
                    s.SpectatingText = spec;
                    var sm = spec != null ? SpectateRegex.Match(spec) : Match.Empty;
                    if (sm.Success) { _spectateName.Observe(sm.Groups[1].Value); _spectateId.Observe(spec); }
                    s.SpectatingName = _spectateName.Value;
                    s.SpectatingId = _spectateId.Value;
                    var deployRaw = ReadRegion(frame, _regions.DeployBanner, null, singleLine: true);
                    _deployBannerText.Observe(deployRaw);
                    s.DeployBannerText = _deployBannerText.Value;
                    // Lobby-only texts aren't read in a match; drop them so they don't carry over.
                    _lobbySearchTop.Reset();
                    _lobbySearchBottom.Reset();
                }
                else
                {
                    _deployBannerText.Reset();
                    // Lobby: top-right panel. Many members => the full match/lobby list, not your party.
                    s.PartyLines = ScreenOps.SplitLines(ReadRegion(frame, _regions.Party, null, singleLine: false));
                    s.PartyIsMatchList = (s.PartyLines?.Length ?? 0) > 8;
                    #region PartyCode (disabled: party codes no longer exist in the game; uncomment to re-enable)
                    // // Party/invite code (party-code menu). Confidence-gated; persists once set.
                    // // Party/invite code: the center-region OCR is unreliable (reads noise / codes that
                    // // don't match), so we DON'T emit from it — the ClipboardPartyCodeMonitor is the
                    // // authoritative source. We still read + dump it so the region can be tuned later.
                    // // The read only feeds the dump, so it is skipped while dumping is off.
                    // if (OcrDump.Enabled)
                    // {
                    //     var partyCodeRaw = ReadRegion(frame, _regions.PartyCode, OcrFields.PartyCode.Whitelist, singleLine: true);
                    //     // _partyCode.Observe(partyCodeRaw);   // disabled: clipboard is the source
                    //     OcrDump.Dump("partycode", OcrFields.PartyCode.Parse(partyCodeRaw));
                    // }
                    #endregion
                    // Inspect-player detail panel (rich per-player data; only parses on that screen).
                    s.Inspect = InspectParser.Parse(ReadRegion(frame, _regions.Inspect, null, singleLine: false));

                    var searchTopRaw = ReadRegion(frame, _regions.LobbySearchTop, OcrFields.QueueStatus.Whitelist, singleLine: true);
                    _lobbySearchTop.Observe(searchTopRaw);
                    s.LobbySearchTop = _lobbySearchTop.Value;

                    var searchBottomRaw = ReadRegion(frame, _regions.LobbySearchBottom, OcrFields.QueueStatus.Whitelist, singleLine: true);
                    _lobbySearchBottom.Observe(searchBottomRaw);
                    s.LobbySearchBottom = _lobbySearchBottom.Value;

                    // Game Mode:
                    var gameModeRaw = ReadRegion(frame, _regions.LobbyGameMode, null, singleLine: true);
                    s.LobbyGameMode = OcrFields.GameMode.Parse(gameModeRaw);

                    // Map Name:
                    var mapNameRaw = ReadRegion(frame, _regions.LobbyMapName, null, singleLine: true);
                    s.LobbyMapName = OcrFields.MapName.Parse(mapNameRaw);
                }
                #region PartyCode (disabled; uncomment to re-enable)
                // s.PartyCode = _partyCode.Value;   // cached value (never cleared per match)
                #endregion

                // End-of-match banner. Read in and out of match: the match state may already have
                // flipped to "lobby" when the banner appears.
                s.EndBanner = ParseEndBanner(ReadEndBanner(frame));
            }
            s.IsDark = IsMostlyBlack(frame);
            return s;
        }

        private const string EndBannerWhitelist = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789 ";

        // "10TH PLACE", "2ND PLACE", ... (spaces already removed). Digits may be misread as I/L/O.
        private static readonly Regex PlacementRegex = new Regex(
            @"^(?<n>[0-9ILO]{1,2})(?:ST|ND|RD|TH)?(?<place>[A-Z]{4,6})$", RegexOptions.Compiled);

        /// <summary>Placement number from a "{n}TH PLACE" banner (letters+digits, no spaces), or null.</summary>
        internal static int? ParsePlacement(string text)
        {
            var m = PlacementRegex.Match(text);
            if (!m.Success || FuzzySharp.Fuzz.Ratio(m.Groups["place"].Value, "PLACE") < 80) return null;
            var digits = m.Groups["n"].Value.Replace('I', '1').Replace('L', '1').Replace('O', '0');
            // Real placements are 1..99; anything else is a misread.
            return int.TryParse(digits, out var n) && n >= 1 && n <= 99 ? n : (int?)null;
        }

        /// <summary>
        /// OCR of the end-of-match banner. Its letters are ~400px tall, thin and widely spaced over a
        /// bright teal background, which the generic ReadRegion path (upscale + max-channel gray) can't
        /// read. Instead: downscale to ~100px text, and keep only near-white pixels (min channel high,
        /// which teal fails) as black-on-white for Tesseract.
        /// </summary>
        /// <summary>Only the end-of-match banner ("victory"/"defeat"/null): the fast confirmation path.</summary>
        public string AnalyzeEndBanner(Bitmap frame, IList<Rectangle> excluded = null)
        {
            if (frame == null || !_ocr.Available) return null;
            _excluded = excluded;
            return ParseEndBanner(ReadEndBanner(frame));
        }

        private string ReadEndBanner(Bitmap frame)
        {
            var rect = ToRect(frame, _regions.EndBanner);
            if (rect.Width < MinOcrPx || rect.Height < MinOcrPx) return null;
            if (_excluded != null)
                foreach (var ex in _excluded)
                    if (ex.IntersectsWith(rect)) return null;

            double k = Math.Min(1.0, 160.0 / rect.Height);
            int w = Math.Max(1, (int)(rect.Width * k)), h = Math.Max(1, (int)(rect.Height * k));
            using (var small = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
            {
                using (var g = Graphics.FromImage(small))
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                    g.DrawImage(frame, new Rectangle(0, 0, w, h), rect, GraphicsUnit.Pixel);
                }
                int white = ThresholdWhiteToBlackText(small);
                // Banner letters cover a few % of the box; skip OCR when nothing white is there.
                double ratio = (double)white / (w * h);
                if (ratio < 0.02 || ratio > 0.40) return null;
                return _ocr.Read(small, EndBannerWhitelist, singleLine: true);
            }
        }

        /// <summary>"victory"/"defeat" if the banner text matches (letters only, widely spaced in-game,
        /// so spaces are dropped; one OCR slip tolerated), else null.</summary>
        internal static string ParseEndBanner(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var text = new string(raw.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
            // "{n}TH PLACE": 1st place is a win, any other placement a loss.
            var place = ParsePlacement(text);
            if (place.HasValue) return place.Value == 1 ? "victory" : "defeat";
            var letters = new string(text.Where(char.IsLetter).ToArray());
            if (letters.Length < 5 || letters.Length > 15) return null;
            // A loss reads "ENEMY VICTORY", so check it before plain "VICTORY": that must never
            // count as a win. Any "ENEMY" fragment next to VICTORY-ish text is treated as a loss.
            if (FuzzySharp.Fuzz.Ratio(letters, "ENEMYVICTORY") >= 85) return "defeat";
            if (letters.Length > 9) return letters.Contains("ENEM") || letters.Contains("NEMY") ? "defeat" : null;
            if (FuzzySharp.Fuzz.Ratio(letters, "VICTORY") >= 85) return "victory";
            // 6 letters: one wrong letter scores 83, so 80 tolerates one slip (VICTORY's 85 does too).
            if (FuzzySharp.Fuzz.Ratio(letters, "DEFEAT") >= 80) return "defeat";
            return null;
        }

        /// <summary>
        /// Turns a 24bpp bitmap into black text on white: pixels whose every channel is above 190
        /// become black, all others white. Returns the number of text pixels.
        /// </summary>
        private static int ThresholdWhiteToBlackText(Bitmap bmp)
        {
            var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
            var data = bmp.LockBits(rect, System.Drawing.Imaging.ImageLockMode.ReadWrite,
                System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            try
            {
                int stride = data.Stride, row = bmp.Width * 3, white = 0;
                var buf = new byte[stride * bmp.Height];
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0, buf, 0, buf.Length);
                for (int y = 0; y < bmp.Height; y++)
                    for (int i = y * stride, end = i + row; i < end; i += 3)
                    {
                        bool text = Math.Min(buf[i], Math.Min(buf[i + 1], buf[i + 2])) > 190;
                        if (text) white++;
                        buf[i] = buf[i + 1] = buf[i + 2] = text ? (byte)0 : (byte)255;
                    }
                System.Runtime.InteropServices.Marshal.Copy(buf, 0, data.Scan0, buf.Length);
                return white;
            }
            finally { bmp.UnlockBits(data); }
        }

        private static bool IsMostlyBlack(Bitmap bmp)
        {
            if (bmp == null) return false;
            // Samples a ~15x15 grid; at least 1 px apart so tiny frames can't loop forever.
            int stepY = Math.Max(1, bmp.Height / 15), stepX = Math.Max(1, bmp.Width / 15);
            if (bmp.Width <= 10 || bmp.Height <= 10) return false;
            int darkPixels = 0;
            int totalSamples = 0;
            using (var px = new PixelReader(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height)))
                for (int y = 10; y < bmp.Height; y += stepY)
                {
                    for (int x = 10; x < bmp.Width; x += stepX)
                    {
                        var c = px.Get(x, y);
                        double brightness = 0.299 * c.R + 0.587 * c.G + 0.114 * c.B;
                        if (brightness < 12) darkPixels++;
                        totalSamples++;
                    }
                }
            double ratio = (double)darkPixels / totalSamples;
            return ratio > 0.70;
        }

        /// <summary>Pixel rectangle of one of the configured regions within the frame.</summary>
        private Rectangle ToRect(Bitmap b, Region r) =>
            r.ToRect(b.Width, b.Height, _regions.UsesSafeArea(r));

        /// <summary>Crop + OCR a region. Skips tiny crops, and upscales short ones (thin HUD strips
        /// like the perf overlay / lobby id) since Tesseract reads small text poorly.</summary>
        private string ReadRegion(Bitmap frame, Region region, string whitelist, bool singleLine)
        {
            var rect = ToRect(frame, region);
            if (rect.Width < MinOcrPx || rect.Height < MinOcrPx) return null;
            // Skip regions our own overlay windows are covering, so we never OCR ourselves.
            if (_excluded != null)
                foreach (var ex in _excluded)
                    if (ex.IntersectsWith(rect)) return null;

            // Same pixels as last time => same OCR text (Tesseract is deterministic), so reuse it.
            // Menus and lobby screens sit still for many ticks.
            var pixels = ScreenOps.CopyPixels(frame, rect);
            var key = Tuple.Create(region, whitelist, singleLine);
            if (_lastReads.TryGetValue(key, out var last) && last.Rect == rect && PixelsEqual(last.Pixels, pixels))
                return last.Text;

            string text = OcrCrop(frame, rect, whitelist, singleLine);
            _lastReads[key] = new LastRead { Rect = rect, Pixels = pixels, Text = text };
            return text;
        }

        private sealed class LastRead
        {
            public Rectangle Rect;
            public byte[] Pixels;
            public string Text;
        }

        private readonly Dictionary<Tuple<Region, string, bool>, LastRead> _lastReads =
            new Dictionary<Tuple<Region, string, bool>, LastRead>();

        private static bool PixelsEqual(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (a[i] != b[i]) return false;
            return true;
        }

        private string OcrCrop(Bitmap frame, Rectangle rect, string whitelist, bool singleLine)
        {
            Bitmap crop = frame.Clone(rect, frame.PixelFormat);
            try
            {
                // Aim for ~48px tall text for OCR; upscale thin strips (perf overlay / lobby id).
                int scale = ScreenOps.TargetScale(rect.Height);
                if (scale > 1) { var big = ScreenOps.Upscale(crop, scale); crop.Dispose(); crop = big; }
                if (_grayByValue)
                {
                    var gray = ScreenOps.MaxChannelGray(crop);
                    crop.Dispose(); crop = gray;
                }
                return _ocr.Read(crop, whitelist, singleLine);
            }
            finally { crop.Dispose(); }
        }

        // HUD CV heuristics — thin Warzone wrappers over the generic ScreenOps pixel samplers; only
        // the region + pixel predicate/threshold are game-specific.

        // Health disabled (unreliable, unused):
        // private static double EstimateHealth(Bitmap b, Region region) =>
        //     ScreenOps.RowRatio(b, ToRect(b, region), c => ScreenOps.Luminance(c) > 90);

        /// <summary>Detects a predominantly red banner (death / damage indicator).</summary>
        private bool DetectReddishBanner(Bitmap b, Region region, double minRatio) =>
            ScreenOps.PixelRatio(b, ToRect(b, region),
                c => c.R > 110 && c.R > c.G * 1.6 && c.R > c.B * 1.6, step: 2) >= minRatio;

        /// <summary>Detects a bright/high-contrast prompt banner (deploy / parachute prompt).</summary>
        private bool DetectBrightBanner(Bitmap b, Region region, double minRatio) =>
            ScreenOps.PixelRatio(b, ToRect(b, region), c => ScreenOps.Luminance(c) > 190, step: 3) >= minRatio;
    }
}
