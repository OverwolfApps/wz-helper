using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using GameHelper.Core.Events;

namespace GameHelper.Core.Monitors
{
    public sealed class WindowWatcher : IMonitor
    {
        public string Name => "window_watcher";

        private readonly EventBus _bus;
        private readonly List<WindowRule> _rules = new List<WindowRule>();
        private readonly object _lock = new object();
        
        private Thread _thread;
        private uint _threadId;
        private IntPtr _hook;
        private WinEventDelegate _procDelegate; // Must keep a reference to prevent garbage collection

        private const uint EVENT_OBJECT_SHOW = 0x8002;
        private const uint WINEVENT_OUTOFCONTEXT = 0;
        private const int OBJID_WINDOW = 0;
        private const uint WM_QUIT = 0x0012;

        public WindowWatcher(EventBus bus)
        {
            _bus = bus;
        }

        public void AddRule(WindowRule rule)
        {
            if (rule == null) return;
            lock (_lock)
            {
                _rules.Add(rule);
            }
        }

        public void Start()
        {
            lock (_lock)
            {
                if (_thread != null) return;
                _procDelegate = WinEventProc;
                _thread = new Thread(Loop)
                {
                    IsBackground = true,
                    Name = "WindowWatcherThread"
                };
                _thread.SetApartmentState(ApartmentState.STA);
                _thread.Start();
            }
        }

        public void Stop()
        {
            Thread t;
            uint tid;
            lock (_lock)
            {
                t = _thread;
                tid = _threadId;
                _thread = null;
                _threadId = 0;
            }

            if (t == null) return;

            if (tid != 0)
            {
                PostThreadMessage(tid, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            }

            if (!t.Join(2000))
            {
                try { t.Abort(); } catch { }
            }
        }

        public void Dispose() => Stop();

        private void Loop()
        {
            _threadId = GetCurrentThreadId();

            _hook = SetWinEventHook(
                EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW,
                IntPtr.Zero,
                _procDelegate,
                0, 0,
                WINEVENT_OUTOFCONTEXT
            );

            if (_hook == IntPtr.Zero)
            {
                _bus?.Log("[window_watcher] Failed to register WinEventHook");
                return;
            }

            _bus?.Log("[window_watcher] WinEventHook registered successfully");

            MSG msg;
            while (GetMessage(out msg, IntPtr.Zero, 0, 0))
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }

            UnhookWinEvent(_hook);
            _hook = IntPtr.Zero;
            _bus?.Log("[window_watcher] WinEventHook unregistered");
        }

        private void WinEventProc(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
        {
            if (idObject != OBJID_WINDOW) return;

            string title = GetWindowTitle(hwnd);
            string className = GetWindowClassName(hwnd);

            List<WindowRule> rulesCopy;
            lock (_lock)
            {
                rulesCopy = new List<WindowRule>(_rules);
            }

            foreach (var rule in rulesCopy)
            {
                try
                {
                    if (rule.Match(hwnd, title, className))
                    {
                        _bus?.Log($"[window_watcher] Matched window '{title}' (class: {className}). Executing action.");
                        rule.Action(hwnd);
                    }
                }
                catch (Exception ex)
                {
                    _bus?.Log($"[window_watcher] Error executing rule on '{title}': {ex.Message}");
                }
            }
        }

        // --- P/Invokes & Win32 Helpers ---

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X; public int Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public POINT pt;
        }

        private delegate void WinEventDelegate(
            IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
            int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWinEventHook(
            uint eventMin, uint eventMax, IntPtr hmodWinEventProc,
            WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

        [DllImport("user32.dll")]
        private static extern bool GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        [DllImport("user32.dll")]
        private static extern bool TranslateMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        private static extern IntPtr DispatchMessage(ref MSG lpMsg);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostThreadMessage(uint idThread, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        public static extern IntPtr GetDlgItem(IntPtr hDlg, int nIDDlgItem);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        public static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        public static extern IntPtr SendMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        public delegate bool EnumChildProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool EnumChildWindows(IntPtr hwndParent, EnumChildProc lpEnumFunc, IntPtr lParam);

        public static string GetWindowTitle(IntPtr hwnd)
        {
            var sb = new StringBuilder(512);
            if (GetWindowText(hwnd, sb, sb.Capacity) > 0)
            {
                return sb.ToString();
            }
            return string.Empty;
        }

        public static string GetWindowClassName(IntPtr hwnd)
        {
            var sb = new StringBuilder(256);
            if (GetClassName(hwnd, sb, sb.Capacity) > 0)
            {
                return sb.ToString();
            }
            return string.Empty;
        }

        [DllImport("user32.dll")]
        public static extern int GetDlgCtrlID(IntPtr hwnd);

        public static void ClickButton(IntPtr parentHwnd, int controlId, Action<string> log = null)
        {
            IntPtr btn = GetDlgItem(parentHwnd, controlId);
            if (btn != IntPtr.Zero)
            {
                log?.Invoke($"[window_watcher] Found button by ID {controlId} (HWND: {btn.ToInt64():X}). Clicking it.");
                ClickHwnd(parentHwnd, btn, controlId);
                return;
            }

            log?.Invoke($"[window_watcher] Button ID {controlId} not found directly. Scanning child windows...");

            IntPtr foundBtn = IntPtr.Zero;
            int foundId = 0;
            EnumChildWindows(parentHwnd, (childHwnd, lParam) =>
            {
                string text = GetWindowTitle(childHwnd);
                string cls = GetWindowClassName(childHwnd);
                int id = GetDlgCtrlID(childHwnd);
                log?.Invoke($"[window_watcher] Child control: HWND={childHwnd.ToInt64():X}, Class={cls}, ID={id}, Text='{text}'");

                if ((cls.IndexOf("button", StringComparison.OrdinalIgnoreCase) >= 0 || text.IndexOf("No", StringComparison.OrdinalIgnoreCase) >= 0)
                    && text.IndexOf("No", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    foundBtn = childHwnd;
                    foundId = id;
                }
                return true;
            }, IntPtr.Zero);

            if (foundBtn != IntPtr.Zero)
            {
                log?.Invoke($"[window_watcher] Found matching button by text: HWND={foundBtn.ToInt64():X}, ID={foundId}. Clicking it.");
                ClickHwnd(parentHwnd, foundBtn, foundId);
            }
            else
            {
                log?.Invoke($"[window_watcher] No matching button found in child window scan.");
            }
        }

        private static void ClickHwnd(IntPtr parentHwnd, IntPtr btnHwnd, int controlId)
        {
            const uint BM_CLICK = 0x00F5;
            const uint WM_COMMAND = 0x0111;
            SendMessage(btnHwnd, BM_CLICK, IntPtr.Zero, IntPtr.Zero);
            PostMessage(parentHwnd, WM_COMMAND, (IntPtr)controlId, btnHwnd);
        }
    }

    public sealed class WindowRule
    {
        public Func<IntPtr, string, string, bool> Match { get; }
        public Action<IntPtr> Action { get; }

        public WindowRule(Func<IntPtr, string, string, bool> match, Action<IntPtr> action)
        {
            Match = match;
            Action = action;
        }
    }
}
