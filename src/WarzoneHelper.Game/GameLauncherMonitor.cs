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
                    bool crashed = false;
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
        private static extern IntPtr GetDC(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern uint GetPixel(IntPtr hdc, int x, int y);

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
                        _bus.Log($"[launcher] Game window {gameHwnd.ToInt64():X} is unresponsive. Hang count: {_hangTicks}/5");
                        if (_hangTicks >= 5)
                        {
                            _bus.Log("[launcher] Game window hung for 10 seconds. Auto-killing hung process to force restart...");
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

                                int foundRelativeX = -1;
                                int foundRelativeY = -1;

                                IntPtr hdc = GetDC(IntPtr.Zero);
                                try
                                {
                                    // Log a sample color in the middle of the scanned area
                                    // int checkX = rect.Left + startX + 100;
                                    // int checkY = rect.Top + startY + 50;
                                    // uint samplePixel = GetPixel(hdc, checkX, checkY);
                                    // byte sr = (byte)(samplePixel & 0x000000FF);
                                    // byte sg = (byte)((samplePixel & 0x0000FF00) >> 8);
                                    // byte sb = (byte)((samplePixel & 0x00FF0000) >> 16);
                                    // _bus.Log($"[launcher] Sample pixel at screen coordinate ({checkX}, {checkY}): R={sr}, G={sg}, B={sb}");

                                    for (int x = 0; x < scanWidth; x += 5)
                                    {
                                        for (int y = 0; y < scanHeight; y += 5)
                                        {
                                            int absX = rect.Left + startX + x;
                                            int absY = rect.Top + startY + y;
                                            uint pixel = GetPixel(hdc, absX, absY);
                                            byte r = (byte)(pixel & 0x000000FF);
                                            byte g = (byte)((pixel & 0x0000FF00) >> 8);
                                            byte b = (byte)((pixel & 0x00FF0000) >> 16);

                                            // Check for bright active blue color (0, 116, 224) with tolerance
                                            if (r >= 0 && r <= 15 && g >= 105 && g <= 135 && b >= 210 && b <= 240)
                                            {
                                                foundRelativeX = startX + x;
                                                foundRelativeY = startY + y;
                                                break;
                                            }
                                        }
                                        if (foundRelativeX != -1) break;
                                    }
                                }
                                finally
                                {
                                    ReleaseDC(IntPtr.Zero, hdc);
                                }

                                if (foundRelativeX != -1)
                                {
                                    // Convert relative coordinates to absolute screen coordinates for the click
                                    // Offset by +135 horizontally to click in the middle of the button instead of the left edge
                                    int clickX = rect.Left + foundRelativeX + 135;
                                    int clickY = rect.Top + foundRelativeY;

                                    _bus.Log($"[launcher] Found active blue Play button at relative {foundRelativeX}, {foundRelativeY} (clicking center screen: {clickX}, {clickY}). Activating window and clicking.");
                                    SetForegroundWindow(hwnd);
                                    Thread.Sleep(200); // Wait for activation
                                    ClickAt(clickX, clickY);
                                    return;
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
