using System;
using System.Collections.Generic;
using System.Threading;
using GameHelper.Core.Events;
using static GameHelper.Core.Native.NativeMethods;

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
        private ManualResetEventSlim _loopReady;
        private IntPtr _hook;
        private WinEventDelegate _procDelegate; // Must keep a reference to prevent garbage collection

        private const uint EVENT_OBJECT_SHOW = 0x8002;
        private const uint WINEVENT_OUTOFCONTEXT = 0;
        private const int OBJID_WINDOW = 0;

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
                _loopReady = new ManualResetEventSlim(false);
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
            ManualResetEventSlim ready;
            lock (_lock)
            {
                t = _thread;
                ready = _loopReady;
                _thread = null;
                _loopReady = null;
            }

            if (t == null) return;

            // The thread publishes its id before entering the message loop; WM_QUIT ends the loop.
            // It is a background thread, so if it doesn't end in time it can't keep the process alive.
            if (ready.Wait(2000) && _threadId != 0)
                PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            if (!t.Join(2000))
                _bus?.Log("[window_watcher] Message loop did not stop within 2 s; leaving it to process exit.");
            ready.Dispose();
        }

        public void Dispose() => Stop();

        private void Loop()
        {
            var ready = _loopReady;
            try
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
                    _threadId = 0;
                    return;
                }

                _bus?.Log("[window_watcher] WinEventHook registered successfully");
            }
            finally { ready?.Set(); }

            // > 0: a message; 0: WM_QUIT; -1: error (stop rather than spin).
            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }

            UnhookWinEvent(_hook);
            _hook = IntPtr.Zero;
            _threadId = 0;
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

        public static string GetWindowTitle(IntPtr hwnd) => WindowTitle(hwnd);

        public static string GetWindowClassName(IntPtr hwnd) => WindowClassName(hwnd);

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
