using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using GameHelper.Core.Events;
using GameHelper.Core.Monitors;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;

namespace WarzoneHelper.Game
{
    /// <summary>
    /// Listens for a configurable hotkey (default F11) via a low-level keyboard hook and fires
    /// a hardcoded Xbox 360 controller marco through ViGEmBus:
    ///   START → DPAD UP → A → DPAD UP → wait 2 s → A
    /// If ViGEmBus is not installed the monitor logs a warning and does nothing.
    /// </summary>
    public sealed class ControllerMarcoMonitor : IMonitor
    {
        public string Name => "controller_marco";

        private readonly EventBus _bus;
        private readonly int _hotkey;           // virtual-key code (default 0x7A = F11)
        private readonly string _fallbackExe;   // launched when ViGEmBus is unavailable

        private ViGEmClient _viGEm;
        private IntPtr _hookHandle = IntPtr.Zero;
        private NativeMethods.LowLevelKeyboardProc _hookProc; // keep delegate alive

        private bool _running;
        private bool _marcoRunning;
        private readonly object _lock = new object();

        // ---- P/Invoke -------------------------------------------------------
        private static class NativeMethods
        {
            public delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

            [DllImport("user32.dll", SetLastError = true)]
            public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn,
                IntPtr hMod, uint dwThreadId);

            [DllImport("user32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool UnhookWindowsHookEx(IntPtr hhk);

            [DllImport("user32.dll")]
            public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

            [DllImport("kernel32.dll")]
            public static extern IntPtr GetModuleHandle(string lpModuleName);

            [StructLayout(LayoutKind.Sequential)]
            public struct KBDLLHOOKSTRUCT
            {
                public uint vkCode;
                public uint scanCode;
                public uint flags;
                public uint time;
                public IntPtr dwExtraInfo;
            }

            public const int WH_KEYBOARD_LL = 13;
            public const int WM_KEYDOWN = 0x0100;
        }
        // ---------------------------------------------------------------------

        public ControllerMarcoMonitor(EventBus bus, int hotkeyVk = 0x7A /* F11 */, string fallbackExe = null)
        {
            _bus = bus;
            _hotkey = hotkeyVk;
            _fallbackExe = fallbackExe;

            try
            {
                _viGEm = new ViGEmClient();
                _bus.Log("[marco] ViGEmBus ready.");
            }
            catch (Exception ex)
            {
                _bus.Log($"[marco] ViGEmBus unavailable — will launch fallback app on hotkey. ({ex.Message})");
                _viGEm = null;
            }
        }

        public void Start()
        {
            lock (_lock)
            {
                if (_running) return;
                _running = true;
            }

            _hookProc = HookCallback;
            using (var cur = System.Diagnostics.Process.GetCurrentProcess())
            using (var mod = cur.MainModule)
                _hookHandle = NativeMethods.SetWindowsHookEx(
                    NativeMethods.WH_KEYBOARD_LL,
                    _hookProc,
                    NativeMethods.GetModuleHandle(mod.ModuleName),
                    0);

            if (_hookHandle == IntPtr.Zero)
                _bus.Log("[marco] Failed to install keyboard hook.");
            else
                _bus.Log($"[marco] Listening for hotkey vk=0x{_hotkey:X2} (F11).");
        }

        public void Stop()
        {
            lock (_lock)
            {
                if (!_running) return;
                _running = false;
            }

            if (_hookHandle != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_hookHandle);
                _hookHandle = IntPtr.Zero;
            }
        }

        public void Dispose()
        {
            Stop();
            _viGEm?.Dispose();
            _viGEm = null;
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && wParam == (IntPtr)NativeMethods.WM_KEYDOWN)
            {
                var kb = Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);
                if ((int)kb.vkCode == _hotkey)
                    TriggerMarco();
            }
            return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        private void TriggerMarco()
        {
            lock (_lock)
            {
                if (_marcoRunning) return;

                // ViGEm unavailable — try launching the fallback executable instead.
                if (_viGEm == null)
                {
                    if (!string.IsNullOrWhiteSpace(_fallbackExe) && System.IO.File.Exists(_fallbackExe))
                    {
                        _bus.Log($"[marco] Launching fallback: {_fallbackExe}");
                        try { System.Diagnostics.Process.Start(_fallbackExe); }
                        catch (Exception ex) { _bus.Log($"[marco] Fallback launch failed: {ex.Message}"); }
                    }
                    return;
                }

                _marcoRunning = true;
            }

            Task.Run(async () =>
            {
                IXbox360Controller pad = null;
                try
                {
                    _bus.Log("[marco] Running controller marco...");
                    pad = _viGEm.CreateXbox360Controller();
                    pad.Connect();
                    await Task.Delay(80);   // let the driver settle

                    await Press(pad, Xbox360Button.Start);
                    await Press(pad, Xbox360Button.Up);
                    await Press(pad, Xbox360Button.A);
                    await Press(pad, Xbox360Button.Up);
                    await Task.Delay(2000);
                    await Press(pad, Xbox360Button.A);

                    _bus.Log("[marco] Controller marco complete.");
                }
                catch (Exception ex)
                {
                    _bus.Log($"[marco] Marco error: {ex.Message}");
                }
                finally
                {
                    try { pad?.Disconnect(); } catch { }
                    lock (_lock) { _marcoRunning = false; }
                }
            });
        }

        private static async Task Press(IXbox360Controller pad, Xbox360Button btn,
            int holdMs = 80, int gapMs = 60)
        {
            pad.SetButtonState(btn, true);
            await Task.Delay(holdMs);
            pad.SetButtonState(btn, false);
            await Task.Delay(gapMs);
        }
    }
}
