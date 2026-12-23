using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using GameHelper.Core.Config;
using GameHelper.Core.Events;
using GameHelper.Core.Monitors;
using GameHelper.Core.Native;

namespace WarzoneHelper.Game
{
    /// <summary>
    /// Plays a sound through Voicemeeter when one of the configured events arrives on the bus
    /// (<see cref="WarzoneConfig.SoundCues"/>: event name → sound file; an empty file disables that cue).
    /// Sequence: mute the configured bus, hold the push-to-talk key while the Voicemeeter recorder loads
    /// and starts the sound, release the key, wait for the sound to finish, unmute the bus.
    /// Detection is separate: whatever recognises a win/defeat/death/kill only has to publish the event.
    /// </summary>
    public sealed class SoundCueMonitor : IMonitor
    {
        /// <summary>Published when a match was won (screen detection).</summary>
        public const string MatchWonEvent = "MATCH_WON";
        /// <summary>Published when a match was lost (screen detection).</summary>
        public const string MatchLostEvent = "MATCH_LOST";
        /// <summary>Screen-detected death (red "killed by" banner).</summary>
        public const string DeathEvent = EventNames.PlayerDead;
        /// <summary>Overwolf GEP kill event, forwarded verbatim by HelperCore.ReportGepEvent.</summary>
        public const string KillEvent = "kill";
        /// <summary>Published when the toggle hotkey switches the cues; data "state" = "on"/"off".</summary>
        public const string ToggledEvent = "SOUND_CUES_TOGGLED";

        public string Name => "sound_cues";

        private readonly WarzoneConfig _cfg;
        private readonly EventBus _bus;
        private readonly ProcessTracker _proc;
        private readonly ConfigWatcher _configWatcher;
        private int _playing; // 1 while a cue plays; cues arriving meanwhile are skipped, not queued
        private bool _started;
        private volatile bool _enabled = true;
        private Timer _hotkeyTimer;
        private bool _hotkeyWasDown;

        /// <summary>Whether cues currently play; flipped by the toggle hotkey.</summary>
        public bool Enabled => _enabled;

        public SoundCueMonitor(WarzoneConfig cfg, EventBus bus, ProcessTracker proc, ConfigWatcher configWatcher)
        {
            _cfg = cfg;
            _bus = bus;
            _proc = proc;
            _configWatcher = configWatcher;
        }

        public void Start()
        {
            if (_started) return;
            _started = true;
            _bus.OnEvent += OnEvent;
            // Polled rather than RegisterHotKey: needs no message loop and still sees the key while a
            // fullscreen game has focus, without swallowing it from the game. Always running (and a
            // no-op while SoundToggleKey is 0), so a live reload can switch the hotkey on.
            _hotkeyTimer = new Timer(_ => PollHotkey(), null, 50, 50);
            if (_configWatcher != null) _configWatcher.Changed += OnConfigChanged;
        }

        /// <summary>Applies the sound settings of a reloaded settings file; everything else still
        /// needs a restart.</summary>
        private void OnConfigChanged(HelperConfig changed)
        {
            if (!(changed is WarzoneConfig fresh)) return;
            _cfg.SoundCues = fresh.SoundCues;
            _cfg.SoundMuteBus = fresh.SoundMuteBus;
            _cfg.SoundMuteParam = fresh.SoundMuteParam;
            _cfg.SoundPlaybackParams = fresh.SoundPlaybackParams;
            _cfg.SoundHoldKey = fresh.SoundHoldKey;
            _cfg.SoundKeyLeadMs = fresh.SoundKeyLeadMs;
            _cfg.SoundKeyHoldMs = fresh.SoundKeyHoldMs;
            _cfg.SoundFallbackDurationMs = fresh.SoundFallbackDurationMs;
            _cfg.VoicemeeterRemoteDll = fresh.VoicemeeterRemoteDll;
            _cfg.SoundToggleKey = fresh.SoundToggleKey;
            var on = 0;
            int files = 0;
            if (fresh.SoundCues != null)
                foreach (var kv in fresh.SoundCues)
                    if (kv.Value != null && kv.Value.Length > 0) { on++; files += kv.Value.Length; }
            _bus.Log($"[sound] Reloaded sound settings from settings.jsonc ({on} cue(s), {files} sound file(s)).");
        }

        public void Stop()
        {
            if (!_started) return;
            _started = false;
            _bus.OnEvent -= OnEvent;
            if (_configWatcher != null) _configWatcher.Changed -= OnConfigChanged;
            _hotkeyTimer?.Dispose();
            _hotkeyTimer = null;
        }

        /// <summary>Whether the game's window has keyboard focus, so the hotkey is meant for us
        /// and not typed into another app.</summary>
        private bool GameIsForeground()
        {
            if (_proc == null) return false;
            int pid = NativeMethods.ForegroundProcessId();
            return pid != 0 && _proc.CurrentPids().Contains(pid);
        }

        private void PollHotkey()
        {
            int key = _cfg.SoundToggleKey;
            if (key <= 0) { _hotkeyWasDown = false; return; }
            var down = (NativeMethods.GetAsyncKeyState(key) & 0x8000) != 0;
            if (down && !_hotkeyWasDown && GameIsForeground())
            {
                SetEnabled(!_enabled, "hotkey");
                // Audible confirmation, since the game is usually fullscreen: high = on, low = off.
                var on = _enabled;
                ThreadPool.QueueUserWorkItem(_ => Console.Beep(on ? 1200 : 500, 120));
            }
            _hotkeyWasDown = down;
        }

        /// <summary>Switches the cues on or off (hotkey, tray menu) and publishes <see cref="ToggledEvent"/>.</summary>
        public void SetEnabled(bool enabled, string source)
        {
            if (_enabled == enabled) return;
            _enabled = enabled;
            _bus.Log($"[sound] Sound cues {(enabled ? "enabled" : "disabled")} ({source}).");
            var state = enabled ? "on" : "off";
            _bus.Publish(ToggledEvent, source, e => e.Data["state"] = state);
        }

        public void Dispose() => Stop();

        private void OnEvent(HelperEvent evt)
        {
            if (!_enabled) return;
            var sound = SoundFor(evt.Name);
            if (sound == null) return;
            if (Interlocked.CompareExchange(ref _playing, 1, 0) != 0) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { Play(evt.Name, sound); }
                catch (Exception ex) { _bus.Log($"[sound] {evt.Name} failed: {ex.Message}"); }
                finally { Interlocked.Exchange(ref _playing, 0); }
            });
        }

        private readonly Random _random = new Random();
        private readonly Dictionary<string, string> _lastPicked = new Dictionary<string, string>();

        /// <summary>A random one of the event's existing sound files (not the same as last time when there
        /// are several), or null when that cue is disabled or none of its files exist.</summary>
        private string SoundFor(string eventName)
        {
            if (eventName == null || _cfg.SoundCues == null) return null;
            if (!_cfg.SoundCues.TryGetValue(eventName, out var files) || files == null) return null;
            var existing = new List<string>();
            foreach (var f in files)
            {
                if (string.IsNullOrWhiteSpace(f)) continue;
                var path = Environment.ExpandEnvironmentVariables(f.Trim());
                if (File.Exists(path)) existing.Add(path);
                else _bus.Log($"[sound] {eventName}: file not found, skipped: {path}");
            }
            if (existing.Count == 0) return null;
            lock (_lastPicked)
            {
                _lastPicked.TryGetValue(eventName, out var last);
                if (existing.Count > 1 && last != null) existing.Remove(last);
                var pick = existing[_random.Next(existing.Count)];
                _lastPicked[eventName] = pick;
                return pick;
            }
        }

        /// <summary>Runs the whole sequence for one cue. Public so it can be triggered by hand for testing.</summary>
        public void Play(string cue, string sound)
        {
            if (!File.Exists(sound)) { _bus.Log($"[sound] {cue}: file not found: {sound}"); return; }

            // The mic is cut while the sound plays by switching one strip parameter: "Mute" (set to 1)
            // mutes it everywhere; a bus routing such as "B1" (set to 0) only stops it reaching that bus.
            var param = $"{_cfg.SoundMuteBus}.{(string.IsNullOrWhiteSpace(_cfg.SoundMuteParam) ? "Mute" : _cfg.SoundMuteParam.Trim())}";
            bool isMute = param.EndsWith(".Mute", StringComparison.OrdinalIgnoreCase);
            int cut = isMute ? 1 : 0, restore = 1 - cut;
            using (var vm = Voicemeeter.Connect(_cfg.VoicemeeterRemoteDll))
            {
                // Remember the state first, so a mic you cut yourself stays cut afterwards.
                var before = vm.Get(param);
                bool alreadyCut = isMute ? before >= 0.5f : before < 0.5f;
                var set = new StringBuilder();
                var undo = new StringBuilder();
                if (!alreadyCut) { set.Append($"{param}={cut};"); undo.Append($"{param}={restore};"); }
                // Extra playback routing (e.g. recorder to B1, not B2); only what differs is changed.
                if (_cfg.SoundPlaybackParams != null)
                    foreach (var kv in _cfg.SoundPlaybackParams)
                    {
                        var name = kv.Key?.Trim();
                        if (string.IsNullOrEmpty(name)) continue;
                        var old = vm.Get(name);
                        if (Math.Abs(old - kv.Value) < 0.001f) continue;
                        set.Append(FormattableString.Invariant($"{name}={kv.Value};"));
                        undo.Append(FormattableString.Invariant($"{name}={old};"));
                    }
                if (set.Length > 0) { vm.Run(set.ToString()); Voicemeeter.PendingRestore = undo.ToString(); }
                try
                {
                    // The key (push-to-talk) is pressed SoundKeyLeadMs before the sound starts and
                    // released SoundKeyHoldMs after it ends.
                    var key = _cfg.SoundHoldKey;
                    Keyboard.Down(key);
                    try
                    {
                        Thread.Sleep(_cfg.SoundKeyLeadMs);
                        vm.Run($"Recorder.load=\"{sound}\";Recorder.play=1;");
                        var ms = SoundDuration.Milliseconds(sound);
                        _bus.Log($"[sound] {cue}: playing {Path.GetFileName(sound)} ({ms} ms).");
                        Thread.Sleep((ms > 0 ? ms : _cfg.SoundFallbackDurationMs) + _cfg.SoundKeyHoldMs);
                    }
                    finally { Keyboard.Up(key); }
                }
                finally
                {
                    if (undo.Length > 0) { vm.Run(undo.ToString()); Voicemeeter.PendingRestore = null; }
                }
            }
        }

        /// <summary>Minimal Voicemeeter Remote API wrapper (VoicemeeterRemote64.dll).</summary>
        private sealed class Voicemeeter : IDisposable
        {
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            private static extern IntPtr LoadLibrary(string path);

            [DllImport("VoicemeeterRemote64.dll", EntryPoint = "VBVMR_Login")]
            private static extern int Login();

            [DllImport("VoicemeeterRemote64.dll", EntryPoint = "VBVMR_Logout")]
            private static extern int Logout();

            [DllImport("VoicemeeterRemote64.dll", EntryPoint = "VBVMR_IsParametersDirty")]
            private static extern int IsParametersDirty();

            [DllImport("VoicemeeterRemote64.dll", EntryPoint = "VBVMR_SetParametersW", CharSet = CharSet.Unicode)]
            private static extern int SetParametersW(string script);

            [DllImport("VoicemeeterRemote64.dll", EntryPoint = "VBVMR_GetParameterFloat", CharSet = CharSet.Ansi)]
            private static extern int GetParameterFloat(string name, out float value);

            private static bool _loaded;

            /// <summary>Script that undoes the mic cut of a cue still playing; run on exit if the
            /// helper closes mid-cue.</summary>
            public static volatile string PendingRestore;

            public float Get(string name)
            {
                IsParametersDirty();
                var rc = GetParameterFloat(name, out var v);
                if (rc != 0) throw new InvalidOperationException($"Voicemeeter can't read {name} ({rc}).");
                return v;
            }

            public static Voicemeeter Connect(string dllPath)
            {
                if (!_loaded)
                {
                    AppDomain.CurrentDomain.ProcessExit += (s, e) =>
                    {
                        var script = PendingRestore;
                        if (script == null) return;
                        try { using (var vm = Connect(dllPath)) vm.Run(script); } catch { }
                    };
                    // Load from the install folder first so the DllImports above bind to it.
                    if (LoadLibrary(Environment.ExpandEnvironmentVariables(dllPath)) == IntPtr.Zero)
                        throw new InvalidOperationException($"Cannot load {dllPath} (error {Marshal.GetLastWin32Error()}).");
                    _loaded = true;
                }
                var rc = Login();
                if (rc < 0) throw new InvalidOperationException($"Voicemeeter login failed ({rc}).");
                if (rc == 1) { Logout(); throw new InvalidOperationException("Voicemeeter is not running."); }
                IsParametersDirty(); // first call syncs the parameter cache
                return new Voicemeeter();
            }

            /// <summary>Runs a Voicemeeter script. The wide-char variant keeps non-ASCII file names (emoji) intact.</summary>
            public void Run(string script)
            {
                var rc = SetParametersW(script);
                if (rc != 0) throw new InvalidOperationException($"Voicemeeter rejected \"{script}\" ({rc}).");
            }

            /// <summary>Voicemeeter applies scripts asynchronously; logging out right after the last
            /// one can drop it (the unmute was lost this way). Give it time to land first.</summary>
            public void Dispose()
            {
                Thread.Sleep(150);
                for (int i = 0; i < 20 && IsParametersDirty() > 0; i++) Thread.Sleep(25);
                Logout();
            }
        }

        /// <summary>Holds/releases a key system-wide, with its scan code so games and push-to-talk hooks see it.</summary>
        private static class Keyboard
        {
            private const uint KEYEVENTF_KEYUP = NativeMethods.KEYEVENTF_KEYUP;
            private static char? _held;

            static Keyboard()
            {
                // If the helper exits while the key is held, release it so it never stays stuck.
                AppDomain.CurrentDomain.ProcessExit += (s, e) => { var k = _held; if (k.HasValue) Up(k.Value); };
            }

            public static void Down(char key) { _held = key; Send(key, 0); }

            /// <summary>Sends key-up, then repeats it until Windows reports the key as released
            /// (up to ~1 s). A second key-up is always sent, because a game can miss a single one.</summary>
            public static void Up(char key)
            {
                var vk = char.ToUpperInvariant(key);
                Send(key, KEYEVENTF_KEYUP);
                for (var i = 0; i < 20; i++)
                {
                    Thread.Sleep(50);
                    var stillDown = (NativeMethods.GetAsyncKeyState(vk) & 0x8000) != 0;
                    if (!stillDown && i >= 1) break;
                    Send(key, KEYEVENTF_KEYUP);
                }
                _held = null;
            }

            private static void Send(char key, uint flags)
            {
                var vk = (byte)char.ToUpperInvariant(key); // A-Z and 0-9 map 1:1 to virtual-key codes
                var scan = (byte)NativeMethods.MapVirtualKey(vk, 0);
                NativeMethods.SendKey(vk, scan, flags);
            }
        }

        /// <summary>Reads an audio file's length with NAudio (mp3, wav, aiff; other formats through
        /// Media Foundation). 0 when it can't be read; the caller then uses the fallback wait.</summary>
        private static class SoundDuration
        {
            public static int Milliseconds(string file)
            {
                try
                {
                    using (var reader = new NAudio.Wave.AudioFileReader(file))
                        return (int)reader.TotalTime.TotalMilliseconds;
                }
                catch
                {
                    try
                    {
                        using (var reader = new NAudio.Wave.MediaFoundationReader(file))
                            return (int)reader.TotalTime.TotalMilliseconds;
                    }
                    catch { return 0; }
                }
            }
        }
    }
}
