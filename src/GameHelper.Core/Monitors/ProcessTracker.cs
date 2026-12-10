using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using GameHelper.Core.Config;
using GameHelper.Core.Events;

namespace GameHelper.Core.Monitors
{
    /// <summary>
    /// Polls for the game process by name, exposing its current PIDs and raising
    /// GAME_PROCESS_STARTED / GAME_PROCESS_STOPPED. Other monitors query CurrentPids().
    /// </summary>
    public sealed class ProcessTracker : IMonitor
    {
        private readonly HelperConfig _cfg;
        private readonly EventBus _bus;
        private readonly HashSet<string> _names;
        private readonly Dictionary<int, Process> _trackedProcesses = new Dictionary<int, Process>();
        private Timer _timer;
        private volatile HashSet<int> _pids = new HashSet<int>();
        private bool _wasRunning;

        public string Name => "process";
        public event Action<bool> RunningChanged;

        public ProcessTracker(HelperConfig cfg, EventBus bus)
        {
            _cfg = cfg;
            _bus = bus;
            _names = new HashSet<string>(
                (cfg.GameProcessNames ?? new string[0])
                    .Select(n => n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n.Substring(0, n.Length - 4) : n),
                StringComparer.OrdinalIgnoreCase);
        }

        public ISet<int> CurrentPids() => _pids;
        public bool IsRunning => _pids.Count > 0;

        public void Start()
        {
            // Fill the PID set synchronously so monitors started after this one see the real state.
            // Only the cheap name lookup runs here; events (with the slow WMI/module info) come from Poll.
            var initial = new HashSet<int>();
            foreach (var name in _names)
                foreach (var p in Process.GetProcessesByName(name)) { initial.Add(p.Id); p.Dispose(); }
            _pids = initial;
            _timer = new Timer(_ => Poll(), null, 0, 2000);
        }

        private int _polling;

        private void Poll()
        {
            // The WMI lookup can outlast the 2 s period; never run two polls at once.
            if (Interlocked.Exchange(ref _polling, 1) != 0) return;
            try { PollCore(); }
            finally { Interlocked.Exchange(ref _polling, 0); }
        }

        private void PollCore()
        {
            try
            {
                var found = new HashSet<int>();
                string exePath = null; int firstPid = 0;
                foreach (var name in _names)
                {
                    foreach (var p in Process.GetProcessesByName(name))
                    {
                        int pid = p.Id;
                        found.Add(pid);
                        if (!_trackedProcesses.ContainsKey(pid))
                        {
                            _trackedProcesses[pid] = p;
                        }
                        else
                        {
                            p.Dispose();
                        }
                        // Capture the exe path + pid of the first match (for version/size/cmdline on start).
                        if (exePath == null) { try { exePath = _trackedProcesses[pid].MainModule?.FileName; firstPid = pid; } catch { /* access denied */ } }
                    }
                }
                _pids = found;

                bool running = found.Count > 0;
                if (running != _wasRunning)
                {
                    _wasRunning = running;
                    if (running)
                    {
                        CoreEvents.GameProcessStarted.Emit(_bus, e =>
                        {
                            e.With("pids", found.ToArray());
                            AddExeInfo(e, exePath);
                            var cmd = GetCommandLine(firstPid);
                            if (!string.IsNullOrEmpty(cmd)) e.With("commandLine", cmd);
                        });
                    }
                    else
                    {
                        var stoppedPids = new List<int>();
                        var exitCodes = new List<int>();
                        var currentTracked = new List<int>(_trackedProcesses.Keys);
                        foreach (int pid in currentTracked)
                        {
                            var p = _trackedProcesses[pid];
                            _trackedProcesses.Remove(pid);
                            int exitCode = -1;
                            try
                            {
                                if (p.HasExited) exitCode = p.ExitCode;
                            }
                            catch { }
                            stoppedPids.Add(pid);
                            exitCodes.Add(exitCode);
                            p.Dispose();
                        }
                        CoreEvents.GameProcessStopped.Emit(_bus, e => e
                            .With("pids", stoppedPids.ToArray())
                            .With("exitCodes", exitCodes.ToArray()));
                    }
                    try { RunningChanged?.Invoke(running); } catch { }
                }
            }
            catch (Exception ex) { _bus.Log($"[process] poll error: {ex.Message}"); }
        }

        /// <summary>Attach exe path + version/size/mtime (the size and modified-time change on every
        /// game patch, so consumers can detect updates even when FileVersion is generic).</summary>
        private static void AddExeInfo(HelperEvent e, string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            e.With("exe", path);
            try
            {
                var fi = new FileInfo(path);
                if (fi.Exists)
                    e.With("sizeBytes", fi.Length).With("modifiedUtc", fi.LastWriteTimeUtc.ToString("o"));
                var vi = FileVersionInfo.GetVersionInfo(path);
                e.With("fileVersion", vi.FileVersion)
                 .With("productVersion", vi.ProductVersion)
                 .With("productName", vi.ProductName)
                 .With("fileDescription", vi.FileDescription)
                 .With("company", vi.CompanyName);
            }
            catch { /* version info unavailable */ }
        }

        /// <summary>Read a process's full command line via WMI (works because the agent runs elevated;
        /// the game's command line often carries uid/session args). Null if unavailable.</summary>
        private static string GetCommandLine(int pid)
        {
            if (pid <= 0) return null;
            try
            {
                using (var searcher = new System.Management.ManagementObjectSearcher(
                    $"SELECT CommandLine FROM Win32_Process WHERE ProcessId = {pid}"))
                using (var results = searcher.Get())
                    foreach (System.Management.ManagementObject mo in results)
                        return mo["CommandLine"]?.ToString();
            }
            catch { /* WMI unavailable / access denied */ }
            return null;
        }

        public void Stop() 
        { 
            _timer?.Dispose(); 
            _timer = null; 
            foreach (var p in _trackedProcesses.Values)
            {
                try { p.Dispose(); } catch { }
            }
            _trackedProcesses.Clear();
        }
        public void Dispose() => Stop();
    }
}
