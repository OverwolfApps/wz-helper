using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Drawing;
using System.Text;
using System.Runtime.InteropServices;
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
        private Timer _hangTimer;
        private int _hangTicks;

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

            if (_cfg.AutoKillOnHang)
            {
                _hangTimer = new Timer(_ => CheckHang(), null, 2000, 2000);
            }

            // Auto-launch runs in the background so it never delays the monitors started after this one.
            // It waits a few seconds and re-checks, so a game that is still starting isn't launched twice.
            if (_cfg.AutoLaunchGame)
            {
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    Thread.Sleep(5000);
                    if (!_started || _proc.IsRunning) return;
                    _bus.Log("[launcher] Game is not running on startup. Triggering auto-launch...");
                    LaunchGame();
                });
            }
        }

        // Restart guard: at most MaxRestarts relaunches within RestartWindow, so a game that crashes on
        // start isn't relaunched forever.
        private const int MaxRestarts = 3;
        private static readonly TimeSpan RestartWindow = TimeSpan.FromMinutes(10);
        private readonly System.Collections.Generic.Queue<DateTime> _restarts = new System.Collections.Generic.Queue<DateTime>();
        private volatile bool _killedForHang;

        private bool AllowRestart()
        {
            lock (_restarts)
            {
                var now = DateTime.UtcNow;
                while (_restarts.Count > 0 && now - _restarts.Peek() > RestartWindow) _restarts.Dequeue();
                if (_restarts.Count >= MaxRestarts) return false;
                _restarts.Enqueue(now);
                return true;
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
            _hangTimer?.Dispose();
            _hangTimer = null;
        }

        public void Dispose() => Stop();

        private void OnEvent(HelperEvent evt)
        {
            if (evt.Name == EventNames.GameProcessStopped)
            {
                if (evt.Data.TryGetValue("exitCodes", out var val) && val is int[] exitCodes)
                {
                    // -1 means the exit code couldn't be read (or we killed it); a hang-kill always counts.
                    bool crashed = _killedForHang;
                    _killedForHang = false;
                    foreach (int code in exitCodes)
                    {
                        if (code != 0 && code != -1)
                        {
                            crashed = true;
                            _bus.Log($"[launcher] Detected abnormal exit code in process stopped event: {code}");
                            break;
                        }
                    }

                    if (crashed && _cfg.AutoRestartOnCrash)
                    {
                        if (!AllowRestart())
                        {
                            _bus.Log($"[launcher] Not relaunching: already restarted {MaxRestarts} times in {RestartWindow.TotalMinutes:0} minutes.");
                            return;
                        }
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

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool SetCursorPos(int X, int Y);

        [DllImport("user32.dll")]
        private static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, int dwExtraInfo);

        private const uint MOUSEEVENTF_LEFTDOWN = 0x02;
        private const uint MOUSEEVENTF_LEFTUP = 0x04;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X; public int Y; }

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(POINT p);

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags); // 2 = GA_ROOT

        /// <summary>Grabs the area once and returns the screen position of the first pixel in Battle.net's
        /// active-Play blue (0,116,224 ± tolerance), sampled on a 5 px grid. Null if none.</summary>
        private static Point? FindPlayBlue(int left, int top, int width, int height)
        {
            using (var bmp = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(bmp))
                    g.CopyFromScreen(left, top, 0, 0, new Size(width, height));
                var data = bmp.LockBits(new Rectangle(0, 0, width, height),
                    System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                try
                {
                    var row = new byte[data.Stride];
                    for (int y = 0; y < height; y += 5)
                    {
                        Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, data.Stride);
                        for (int x = 0; x < width; x += 5)
                        {
                            byte b = row[x * 4], g = row[x * 4 + 1], r = row[x * 4 + 2];
                            if (r <= 15 && g >= 105 && g <= 135 && b >= 210 && b <= 240)
                                return new Point(left + x, top + y);
                        }
                    }
                }
                finally { bmp.UnlockBits(data); }
            }
            return null;
        }

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern bool IsHungAppWindow(IntPtr hWnd);

        private IntPtr FindBattleNetWindow()
        {
            IntPtr foundHwnd = IntPtr.Zero;
            var processes = Process.GetProcessesByName("Battle.net");
            if (processes.Length == 0)
            {
                _bus.Log("[launcher] FindBattleNetWindow: No processes named Battle.net found.");
                return IntPtr.Zero;
            }

            var pids = new System.Collections.Generic.HashSet<uint>();
            foreach (var p in processes)
            {
                pids.Add((uint)p.Id);
            }

            int totalWindows = 0;
            int matchingPidWindows = 0;

            EnumWindows((hwnd, lp) =>
            {
                totalWindows++;
                GetWindowThreadProcessId(hwnd, out uint pid);
                if (pids.Contains(pid))
                {
                    matchingPidWindows++;
                    var classSb = new StringBuilder(256);
                    GetClassName(hwnd, classSb, classSb.Capacity);
                    var className = classSb.ToString();

                    var titleSb = new StringBuilder(512);
                    GetWindowText(hwnd, titleSb, titleSb.Capacity);
                    var title = titleSb.ToString();



                    if (className == "Chrome_WidgetWin_0" || className == "Chrome_WidgetWin_1")
                    {
                        if (GetWindowRect(hwnd, out var rect))
                        {
                            int w = rect.Right - rect.Left;
                            int h = rect.Bottom - rect.Top;
                            if (w >= 300 && h >= 300)
                            {
                                foundHwnd = hwnd;
                                return false; // Stop enumeration
                            }
                        }
                    }
                }
                return true; // Continue
            }, IntPtr.Zero);

            _bus.Log($"[launcher] FindBattleNetWindow done. Total evaluated: {totalWindows}, Matching PID: {matchingPidWindows}");
            return foundHwnd;
        }

        private void CheckHang()
        {
            try
            {
                var pids = _proc.CurrentPids();
                if (pids == null || pids.Count == 0)
                {
                    _hangTicks = 0;
                    return;
                }

                // Find game window
                IntPtr gameHwnd = IntPtr.Zero;
                EnumWindows((hwnd, lp) =>
                {
                    GetWindowThreadProcessId(hwnd, out uint pid);
                    if (pids.Contains((int)pid))
                    {
                        if (GetWindowRect(hwnd, out var rect))
                        {
                            int w = rect.Right - rect.Left;
                            int h = rect.Bottom - rect.Top;
                            if (w >= 300 && h >= 300)
                            {
                                gameHwnd = hwnd;
                                return false; // Stop enumeration
                            }
                        }
                    }
                    return true;
                }, IntPtr.Zero);

                if (gameHwnd != IntPtr.Zero)
                {
                    bool isHung = IsHungAppWindow(gameHwnd);
                    if (isHung)
                    {
                        _hangTicks++;
                        var limit = Math.Max(5, _cfg.HangKillSeconds / 2); // checked every 2 s
                        if (_hangTicks % 5 == 1) _bus.Log($"[launcher] Game window {gameHwnd.ToInt64():X} is unresponsive. Hang count: {_hangTicks}/{limit}");
                        if (_hangTicks >= limit)
                        {
                            _bus.Log($"[launcher] Game window hung for {limit * 2} seconds. Killing the hung process{(_cfg.AutoRestartOnCrash ? " and restarting it" : "")}...");
                            _killedForHang = true;
                            foreach (int pid in pids)
                            {
                                try
                                {
                                    using (var p = Process.GetProcessById(pid))
                                    {
                                        p.Kill();
                                    }
                                }
                                catch { }
                            }
                            _hangTicks = 0;
                        }
                    }
                    else
                    {
                        _hangTicks = 0;
                    }
                }
                else
                {
                    _hangTicks = 0;
                }
            }
            catch (Exception ex)
            {
                _bus.Log($"[launcher] Hang check failed: {ex.Message}");
            }
        }

        private void ClickAt(int x, int y)
        {
            SetCursorPos(x, y);
            Thread.Sleep(50);
            mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, 0);
            Thread.Sleep(50);
            mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, 0);
        }

        private void LaunchGame()
        {
            try
            {
                _bus.Log("[launcher] Starting Battle.net via deep link...");
                Process.Start(new ProcessStartInfo
                {
                    FileName = "battlenet://game/auks",
                    UseShellExecute = true
                });

                // Wait up to 30 seconds for the window to appear and the Play button to become active
                var end = DateTime.UtcNow + TimeSpan.FromSeconds(30);
                while (DateTime.UtcNow < end)
                {
                    IntPtr hwnd = FindBattleNetWindow();
                    // _bus.Log($"[launcher] FindBattleNetWindow returned HWND: {hwnd.ToInt64():X}");
                    if (hwnd != IntPtr.Zero)
                    {
                        if (GetWindowRect(hwnd, out var rect))
                        {
                            int w = rect.Right - rect.Left;
                            int h = rect.Bottom - rect.Top;
                            // _bus.Log($"[launcher] Window rect: L={rect.Left}, T={rect.Top}, R={rect.Right}, B={rect.Bottom} (Width={w}, Height={h})");
                            if (w >= 300 && h >= 300)
                            {
                                // Scan a grid of pixels inside the Play button (avoiding the gear button on the right)
                                int scanWidth = 200;
                                int scanHeight = 100;
                                int startX = 30;
                                int startY = h - 140;

                                // The screen pixels only belong to Battle.net while it is in front; bring
                                // it forward first and skip this round if that didn't work.
                                SetForegroundWindow(hwnd);
                                Thread.Sleep(200);
                                if (GetForegroundWindow() != hwnd) { Thread.Sleep(1000); continue; }

                                var found = FindPlayBlue(rect.Left + startX, rect.Top + startY, scanWidth, scanHeight);
                                if (found.HasValue)
                                {
                                    // Offset by +135 horizontally to click the middle of the button, not its left edge.
                                    int clickX = found.Value.X + 135;
                                    int clickY = found.Value.Y;
                                    if (WindowFromPoint(new POINT { X = clickX, Y = clickY }) is var under && GetAncestor(under, 2) != hwnd && under != hwnd)
                                    {
                                        _bus.Log("[launcher] Play button is covered by another window; not clicking.");
                                    }
                                    else
                                    {
                                        _bus.Log($"[launcher] Found active blue Play button; clicking at {clickX}, {clickY}.");
                                        ClickAt(clickX, clickY);
                                        return;
                                    }
                                }
                            }
                        }
                    }
                    Thread.Sleep(1000);
                }
                _bus.Log("[launcher] Timeout waiting for active Play button in Battle.net.");
            }
            catch (Exception ex)
            {
                _bus.Log($"[launcher] Launch failed: {ex.Message}");
            }
        }
    }
}
