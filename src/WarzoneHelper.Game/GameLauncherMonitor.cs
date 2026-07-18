using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using GameHelper.Core.Events;
using GameHelper.Core.Monitors;

namespace WarzoneHelper.Game
{
    public sealed class GameLauncherMonitor : IMonitor
    {
        public string Name => "game_launcher";

        private readonly WarzoneConfig _cfg;
        private readonly EventBus _bus;
        private readonly ProcessTracker _proc;
        private readonly object _lock = new object();
        private bool _started;

        public GameLauncherMonitor(WarzoneConfig cfg, EventBus bus, ProcessTracker proc)
        {
            _cfg = cfg;
            _bus = bus;
            _proc = proc;
        }

        public void Start()
        {
            lock (_lock)
            {
                if (_started) return;
                _started = true;
            }

            _bus.OnEvent += OnEvent;

            // Check if game is running on startup. If not, auto-launch.
            if (!_proc.IsRunning)
            {
                if (_cfg.AutoLaunchGame)
                {
                    _bus.Log("[launcher] Game is not running on startup. Triggering auto-launch...");
                    LaunchGame();
                }
            }
        }

        public void Stop()
        {
            lock (_lock)
            {
                if (!_started) return;
                _started = false;
            }
            _bus.OnEvent -= OnEvent;
        }

        public void Dispose() => Stop();

        private void OnEvent(HelperEvent evt)
        {
            if (evt.Name == EventNames.GameProcessStopped)
            {
                if (evt.Data.TryGetValue("exitCodes", out var val) && val is int[] exitCodes)
                {
                    bool crashed = false;
                    foreach (int code in exitCodes)
                    {
                        if (code != 0)
                        {
                            crashed = true;
                            _bus.Log($"[launcher] Detected abnormal exit code in process stopped event: {code}");
                            break;
                        }
                    }

                    if (crashed && _cfg.AutoRestartOnCrash)
                    {
                        _bus.Log("[launcher] Auto-restart is enabled. Relaunching in 1 second...");
                        ThreadPool.QueueUserWorkItem(_ =>
                        {
                            Thread.Sleep(1000);
                            
                            // Only relaunch if the game isn't already running
                            if (!_proc.IsRunning)
                            {
                                _bus.Log("[launcher] Relaunching game now...");
                                LaunchGame();
                            }
                        });
                    }
                }
            }
        }

        private void LaunchGame()
        {
            try
            {
                string bootstrapper = Path.Combine(_cfg.GameInstallPath, "_retail_", "bootstrapper.exe");
                if (File.Exists(bootstrapper))
                {
                    _bus.Log($"[launcher] Starting bootstrapper: {bootstrapper}");
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = bootstrapper,
                        WorkingDirectory = Path.GetDirectoryName(bootstrapper),
                        UseShellExecute = true
                    });
                }
                else
                {
                    _bus.Log($"[launcher] Error: Bootstrapper not found at '{bootstrapper}'");
                }
            }
            catch (Exception ex)
            {
                _bus.Log($"[launcher] Launch failed: {ex.Message}");
            }
        }
    }
}
