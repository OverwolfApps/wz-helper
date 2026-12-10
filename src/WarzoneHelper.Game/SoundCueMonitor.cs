using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using GameHelper.Core.Events;
using GameHelper.Core.Monitors;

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
        private int _playing; // 1 while a cue plays; cues arriving meanwhile are skipped, not queued
        private bool _started;
        private volatile bool _enabled = true;
        private Timer _hotkeyTimer;
        private bool _hotkeyWasDown;

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vk);

        /// <summary>Whether cues currently play; flipped by the toggle hotkey.</summary>
        public bool Enabled => _enabled;

        public SoundCueMonitor(WarzoneConfig cfg, EventBus bus)
        {
            _cfg = cfg;
            _bus = bus;
        }

        public void Start()
        {
            if (_started) return;
            _started = true;
            _bus.OnEvent += OnEvent;
            // Polled rather than RegisterHotKey: needs no message loop and still sees the key while a
            // fullscreen game has focus, without swallowing it from the game.
            if (_cfg.SoundToggleKey > 0)
                _hotkeyTimer = new Timer(_ => PollHotkey(), null, 50, 50);
            StartConfigWatch();
        }

        #region Live reload of the sound settings
        // settings.jsonc is otherwise only read at startup. The sound settings are re-read whenever the
        // file is saved. A save that doesn't parse (half-typed JSON, editor mid-write) is logged and
        // ignored: the current settings stay active until a save that parses.
        private FileSystemWatcher _watcher;
        private Timer _reloadDebounce;
        private string _configPath;

        private void StartConfigWatch()
        {
            try
            {
                _configPath = GameHelper.Core.Config.HelperConfig.DefaultConfigPath("warzone");
                var dir = Path.GetDirectoryName(_configPath);
                if (!Directory.Exists(dir)) return;
                _reloadDebounce = new Timer(_ => ReloadSoundSettings(), null, Timeout.Infinite, Timeout.Infinite);
                _watcher = new FileSystemWatcher(dir, Path.GetFileName(_configPath))
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                };
                // Editors save in several steps (truncate+write, or temp file + rename): wait until
                // the file has been quiet for 500 ms before reading it.
                FileSystemEventHandler onChange = (s, e) => _reloadDebounce?.Change(500, Timeout.Infinite);
                _watcher.Changed += onChange;
                _watcher.Created += onChange;
                _watcher.Renamed += (s, e) => _reloadDebounce?.Change(500, Timeout.Infinite);
                _watcher.EnableRaisingEvents = true;
            }
            catch (Exception ex) { _bus.Log($"[sound] Live reload unavailable: {ex.Message}"); }
        }

        private void StopConfigWatch()
        {
            _watcher?.Dispose(); _watcher = null;
            _reloadDebounce?.Dispose(); _reloadDebounce = null;
        }

        private void ReloadSoundSettings()
        {
            WarzoneConfig fresh;
            try
            {
                string text = null;
                for (int i = 0; i < 5 && text == null; i++) // the editor may still hold the file
                {
                    try { text = File.ReadAllText(_configPath); }
                    catch (IOException) { Thread.Sleep(200); }
                }
                if (string.IsNullOrWhiteSpace(text)) { _bus.Log("[sound] settings.jsonc is empty; keeping current sound settings."); return; }
                fresh = (WarzoneConfig)GameHelper.Core.Config.HelperConfig.Parse(text, typeof(WarzoneConfig));
                if (fresh == null) throw new InvalidDataException("no settings object");
            }
            catch (Exception ex)
            {
                _bus.Log($"[sound] settings.jsonc not reloaded ({ex.Message}). Keeping current sound settings until it is fixed.");
                return;
            }

            // Only the sound settings are hot-swapped; everything else still needs a restart.
            _cfg.SoundCues = fresh.SoundCues;
            _cfg.SoundMuteBus = fresh.SoundMuteBus;
            _cfg.SoundHoldKey = fresh.SoundHoldKey;
            _cfg.SoundKeyLeadMs = fresh.SoundKeyLeadMs;
            _cfg.SoundKeyHoldMs = fresh.SoundKeyHoldMs;
            _cfg.SoundFallbackDurationMs = fresh.SoundFallbackDurationMs;
            _cfg.VoicemeeterRemoteDll = fresh.VoicemeeterRemoteDll;
            _cfg.SoundToggleKey = fresh.SoundToggleKey;
            _cfg.OrbolayNotifications = fresh.OrbolayNotifications;
            _cfg.OrbolayTitle = fresh.OrbolayTitle;
            _cfg.OrbolayIcon = fresh.OrbolayIcon;
            _cfg.OrbolayPort = fresh.OrbolayPort;
            var on = 0;
            if (fresh.SoundCues != null) foreach (var kv in fresh.SoundCues) if (!string.IsNullOrWhiteSpace(kv.Value)) on++;
            _bus.Log($"[sound] Reloaded sound settings from settings.jsonc ({on} cue(s) with a sound).");
        }
        #endregion

        public void Stop()
        {
            if (!_started) return;
            _started = false;
            _bus.OnEvent -= OnEvent;
            _hotkeyTimer?.Dispose();
            _hotkeyTimer = null;
            StopConfigWatch();
        }

        private void PollHotkey()
        {
            var down = (GetAsyncKeyState(_cfg.SoundToggleKey) & 0x8000) != 0;
            if (down && !_hotkeyWasDown)
            {
                _enabled = !_enabled;
                _bus.Log($"[sound] Sound cues {(_enabled ? "enabled" : "disabled")} (hotkey).");
                // Audible confirmation, since the game is usually fullscreen: high = on, low = off.
                ThreadPool.QueueUserWorkItem(_ => Console.Beep(_enabled ? 1200 : 500, 120));
                var state = _enabled ? "on" : "off";
                _bus.Publish(ToggledEvent, "hotkey", e => e.Data["state"] = state);
            }
            _hotkeyWasDown = down;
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

        /// <summary>The configured sound for an event, or null when that cue is disabled.</summary>
        private string SoundFor(string eventName)
        {
            if (eventName == null || _cfg.SoundCues == null) return null;
            if (!_cfg.SoundCues.TryGetValue(eventName, out var file) || string.IsNullOrWhiteSpace(file)) return null;
            return Environment.ExpandEnvironmentVariables(file.Trim());
        }

        /// <summary>Runs the whole sequence for one cue. Public so it can be triggered by hand for testing.</summary>
        public void Play(string cue, string sound)
        {
            if (!File.Exists(sound)) { _bus.Log($"[sound] {cue}: file not found: {sound}"); return; }

            var bus = _cfg.SoundMuteBus;
            using (var vm = Voicemeeter.Connect(_cfg.VoicemeeterRemoteDll))
            {
                // Remember whether it was already muted, so a mic you muted yourself stays muted.
                var wasMuted = vm.Get($"{bus}.Mute") >= 0.5f;
                if (!wasMuted) { vm.Run($"{bus}.Mute=1;"); Voicemeeter.PendingUnmute = bus; }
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
                    if (!wasMuted) { vm.Run($"{bus}.Mute=0;"); Voicemeeter.PendingUnmute = null; }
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

            /// <summary>Strip/bus this helper muted and hasn't unmuted yet; unmuted on exit if the
            /// helper closes mid-cue.</summary>
            public static volatile string PendingUnmute;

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
                        var b = PendingUnmute;
                        if (b == null) return;
                        try { using (var vm = Connect(dllPath)) vm.Run($"{b}.Mute=0;"); } catch { }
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
            [DllImport("user32.dll")]
            private static extern uint MapVirtualKey(uint code, uint mapType);

            [DllImport("user32.dll")]
            private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

            [DllImport("user32.dll")]
            private static extern short GetAsyncKeyState(int vk);

            private const uint KEYEVENTF_KEYUP = 0x0002;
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
                    var stillDown = (GetAsyncKeyState(vk) & 0x8000) != 0;
                    if (!stillDown && i >= 1) break;
                    Send(key, KEYEVENTF_KEYUP);
                }
                _held = null;
            }

            private static void Send(char key, uint flags)
            {
                var vk = (byte)char.ToUpperInvariant(key); // A-Z and 0-9 map 1:1 to virtual-key codes
                var scan = (byte)MapVirtualKey(vk, 0);
                keybd_event(vk, scan, flags, UIntPtr.Zero);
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
