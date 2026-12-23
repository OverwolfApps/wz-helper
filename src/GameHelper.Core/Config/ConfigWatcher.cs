using System;
using System.IO;
using System.Threading;
using GameHelper.Core.Events;
using GameHelper.Core.Monitors;

namespace GameHelper.Core.Config
{
    /// <summary>
    /// Watches the settings file and raises <see cref="Changed"/> with a freshly parsed config after
    /// each save, so monitors can apply the settings they support live (everything else still needs a
    /// restart). A save that doesn't parse (half-typed JSON, editor mid-write) is logged and ignored:
    /// the current settings stay active until a save that parses.
    /// </summary>
    public sealed class ConfigWatcher : IMonitor
    {
        private const int QuietMs = 500;

        private readonly string _path;
        private readonly Type _configType;
        private readonly EventBus _bus;
        private FileSystemWatcher _watcher;
        private Timer _debounce;

        /// <summary>Raised on a worker thread with the new settings. Handlers copy what they
        /// support onto the live config.</summary>
        public event Action<HelperConfig> Changed;

        public string Name => "config_watch";
        public string Path => _path;

        public ConfigWatcher(string path, Type configType, EventBus bus)
        {
            _path = path; _configType = configType; _bus = bus;
        }

        public void Start()
        {
            var dir = System.IO.Path.GetDirectoryName(_path);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            {
                _bus.Log($"[config] Live reload unavailable: {dir} does not exist.");
                return;
            }
            _debounce = new Timer(_ => Reload(), null, Timeout.Infinite, Timeout.Infinite);
            _watcher = new FileSystemWatcher(dir, System.IO.Path.GetFileName(_path))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
            };
            // Editors save in several steps (truncate+write, or temp file + rename): wait until the
            // file has been quiet for a moment before reading it.
            _watcher.Changed += (s, e) => Touch();
            _watcher.Created += (s, e) => Touch();
            _watcher.Renamed += (s, e) => Touch();
            _watcher.Error += (s, e) => { _bus.Log($"[config] watcher error: {e.GetException()?.Message}"); Touch(); };
            _watcher.EnableRaisingEvents = true;
        }

        private void Touch()
        {
            // A late watcher event can arrive after Stop() disposed the timer.
            try { _debounce?.Change(QuietMs, Timeout.Infinite); }
            catch (ObjectDisposedException) { }
        }

        /// <summary>Reads and parses the file and raises <see cref="Changed"/>. Exposed for tests.</summary>
        internal void Reload()
        {
            HelperConfig fresh;
            try
            {
                string text = null;
                for (int i = 0; i < 5 && text == null; i++) // the editor may still hold the file
                {
                    try { text = File.ReadAllText(_path); }
                    catch (IOException) { Thread.Sleep(200); }
                }
                if (string.IsNullOrWhiteSpace(text)) { _bus.Log("[config] settings file is empty; keeping current settings."); return; }
                fresh = HelperConfig.Parse(text, _configType);
                if (fresh == null) throw new InvalidDataException("no settings object");
            }
            catch (Exception ex)
            {
                _bus.Log($"[config] settings not reloaded ({ex.Message}). Keeping current settings until it is fixed.");
                return;
            }

            foreach (Action<HelperConfig> handler in Changed?.GetInvocationList() ?? Array.Empty<Delegate>())
            {
                try { handler(fresh); }
                catch (Exception ex) { _bus.Log($"[config] applying reloaded settings failed: {ex.Message}"); }
            }
        }

        public void Stop()
        {
            _watcher?.Dispose(); _watcher = null;
            _debounce?.Dispose(); _debounce = null;
        }

        public void Dispose() => Stop();
    }
}
