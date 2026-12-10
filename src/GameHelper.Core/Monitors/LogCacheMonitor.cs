using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using GameHelper.Core.Config;
using GameHelper.Core.Events;

namespace GameHelper.Core.Monitors
{
    /// <summary>
    /// Watches the configured log/cache directories with FileSystemWatcher and emits generic,
    /// game-agnostic events: LOG_FILE_ADDED / LOG_FILE_REMOVED when watched files appear/disappear,
    /// and LOG_LINE_ADDED { path, line } for each newly appended (non-empty) line. When the config
    /// supplies LogLinePatterns, the first regex that matches a line contributes its named capture
    /// groups (timestamp, level, message, ...) as fields on the event, so consumers get pre-parsed
    /// lines. Game profiles decide which directories/filters/patterns apply.
    /// </summary>
    /// <remarks>
    /// Tailing: files that exist when a directory starts being watched are read from their length at
    /// that moment, new files from the start. Each file keeps the byte offset just past the last
    /// complete line it emitted, so a line still being written is emitted once it is finished, and
    /// a burst of change events is coalesced (debounced) into one read that still sees every line.
    /// Missing directories are retried, and a watcher that fails (e.g. buffer overflow) is rebuilt.
    /// </remarks>
    public sealed class LogCacheMonitor : IMonitor
    {
        private static readonly string[] TextExtensions = { ".log", ".txt", ".ndjson" };
        private const int RetryMs = 10000;

        private readonly HelperConfig _cfg;
        private readonly EventBus _bus;
        private readonly object _sync = new object();
        private readonly Dictionary<string, FileSystemWatcher> _watchers =
            new Dictionary<string, FileSystemWatcher>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _missingLogged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, FileTail> _tails =
            new ConcurrentDictionary<string, FileTail>(StringComparer.OrdinalIgnoreCase);
        private Regex[] _linePatterns = Array.Empty<Regex>();
        private Timer _retryTimer;
        private bool _stopped;

        public string Name => "logwatch";

        public LogCacheMonitor(HelperConfig cfg, EventBus bus) { _cfg = cfg; _bus = bus; }

        /// <summary>Per-file tail state. Reads of one file are serialized on the instance.</summary>
        private sealed class FileTail
        {
            public long Offset;
            public Timer Pending;   // debounce timer, non-null while a read is scheduled
        }

        public void Start()
        {
            _linePatterns = (_cfg.LogLinePatterns ?? Array.Empty<string>())
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p =>
                {
                    try { return new Regex(p, RegexOptions.Compiled); }
                    catch (Exception ex) { _bus.Log($"[logwatch] bad LogLinePattern '{p}': {ex.Message}"); return null; }
                })
                .Where(r => r != null).ToArray();
            _stopped = false;
            // First pass right away on a worker thread (scanning existing files must not hold up the
            // other monitors), then retry missing/failed directories periodically.
            _retryTimer = new Timer(_ => EnsureWatchers(), null, 0, RetryMs);
        }

        /// <summary>Creates a watcher for every configured directory that exists and has none yet.</summary>
        private void EnsureWatchers()
        {
            foreach (var path in _cfg.ExpandedWatchPaths())
            {
                lock (_sync)
                {
                    if (_stopped || _watchers.ContainsKey(path)) continue;
                    try
                    {
                        if (!Directory.Exists(path))
                        {
                            if (_missingLogged.Add(path)) _bus.Log($"[logwatch] missing (will retry): {path}");
                            continue;
                        }
                        // Baseline before watching: existing content is history, not new lines.
                        bool known = _missingLogged.Remove(path);
                        Baseline(path, fromStart: known);
                        var w = new FileSystemWatcher(path)
                        {
                            IncludeSubdirectories = true,
                            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName |
                                           NotifyFilters.Size | NotifyFilters.CreationTime,
                            InternalBufferSize = 64 * 1024,
                        };
                        w.Changed += OnChanged;
                        w.Created += OnCreated;
                        w.Deleted += OnDeleted;
                        w.Renamed += OnRenamed;
                        w.Error += (s, e) => OnError(path, e);
                        w.EnableRaisingEvents = true;
                        _watchers[path] = w;
                        _bus.Log($"[logwatch] watching {path}");
                    }
                    catch (Exception ex) { _bus.Log($"[logwatch] failed {path}: {ex.Message}"); }
                }
            }
        }

        /// <summary>
        /// Records where tailing starts for the text files under <paramref name="dir"/>: their current
        /// length, or 0 (<paramref name="fromStart"/>) for a directory that appeared after we started,
        /// whose files are all new. Files we already track (watcher rebuilt after an error) are caught
        /// up instead, so lines written while the watcher was down are emitted.
        /// </summary>
        private void Baseline(string dir, bool fromStart)
        {
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Where(IsTailed).ToList(); }
            catch (Exception ex) { _bus.Log($"[logwatch] scan {dir}: {ex.Message}"); return; }
            foreach (var f in files)
            {
                if (_tails.ContainsKey(f)) { ScheduleRead(f, immediate: true); continue; }
                long len = 0;
                if (!fromStart)
                    try { len = new FileInfo(f).Length; } catch { }
                _tails.TryAdd(f, new FileTail { Offset = len });
                if (fromStart)
                {
                    CoreEvents.LogFileAdded.Emit(_bus, x => x.With("path", f));
                    ScheduleRead(f, immediate: true);
                }
            }
        }

        private void OnError(string path, ErrorEventArgs e)
        {
            _bus.Log($"[logwatch] watcher error on {path}: {e.GetException()?.Message}; rebuilding");
            lock (_sync)
            {
                if (_watchers.TryGetValue(path, out var w))
                {
                    _watchers.Remove(path);
                    try { w.EnableRaisingEvents = false; w.Dispose(); } catch { }
                }
            }
            // Rebuilt (and caught up) by the next retry pass; start it now.
            ThreadPool.QueueUserWorkItem(_ => EnsureWatchers());
        }

        private bool Matches(string file)
        {
            var filters = _cfg.WatchFilters;
            if (filters == null || filters.Length == 0) return true;
            var name = Path.GetFileName(file);
            foreach (var f in filters)
            {
                var ext = f.TrimStart('*');
                if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>Text files whose appended lines are emitted (other matches only get added/removed).</summary>
        private bool IsTailed(string file) =>
            Matches(file) && TextExtensions.Contains(Path.GetExtension(file).ToLowerInvariant());

        private void OnCreated(object sender, FileSystemEventArgs e)
        {
            try
            {
                if (Directory.Exists(e.FullPath) || !Matches(e.FullPath)) return;
                CoreEvents.LogFileAdded.Emit(_bus, x => x.With("path", e.FullPath));
                StartFromBeginning(e.FullPath);
            }
            catch (Exception ex) { _bus.Log($"[logwatch] {ex.Message}"); }
        }

        private void OnDeleted(object sender, FileSystemEventArgs e)
        {
            try
            {
                if (!Matches(e.FullPath)) return;
                CoreEvents.LogFileRemoved.Emit(_bus, x => x.With("path", e.FullPath));
                Forget(e.FullPath);
            }
            catch (Exception ex) { _bus.Log($"[logwatch] {ex.Message}"); }
        }

        private void OnRenamed(object sender, RenamedEventArgs e)
        {
            try
            {
                if (Matches(e.OldFullPath))
                {
                    CoreEvents.LogFileRemoved.Emit(_bus, x => x.With("path", e.OldFullPath));
                    Forget(e.OldFullPath);
                }
                if (!Directory.Exists(e.FullPath) && Matches(e.FullPath))
                {
                    CoreEvents.LogFileAdded.Emit(_bus, x => x.With("path", e.FullPath));
                    StartFromBeginning(e.FullPath);
                }
            }
            catch (Exception ex) { _bus.Log($"[logwatch] {ex.Message}"); }
        }

        private void OnChanged(object sender, FileSystemEventArgs e)
        {
            try
            {
                if (Directory.Exists(e.FullPath) || !IsTailed(e.FullPath)) return;
                ScheduleRead(e.FullPath, immediate: false);
            }
            catch (Exception ex) { _bus.Log($"[logwatch] {ex.Message}"); }
        }

        private void StartFromBeginning(string path)
        {
            if (!IsTailed(path)) return;
            var tail = _tails.GetOrAdd(path, _ => new FileTail());
            lock (tail) tail.Offset = 0;
            ScheduleRead(path, immediate: true);
        }

        private void Forget(string path)
        {
            if (_tails.TryRemove(path, out var tail))
                lock (tail) { tail.Pending?.Dispose(); tail.Pending = null; }
        }

        /// <summary>
        /// Reads the file's new lines now, or after the debounce delay. Events arriving while a read
        /// is scheduled are folded into it: the read always goes from the saved offset to the end,
        /// so nothing is lost by skipping them.
        /// </summary>
        private void ScheduleRead(string path, bool immediate)
        {
            // A file we haven't baselined (e.g. it existed before but was written to before the
            // first scan reached it) starts at its current length, like the baseline would.
            var tail = _tails.GetOrAdd(path, p =>
            {
                long len = 0;
                try { len = new FileInfo(p).Length; } catch { }
                return new FileTail { Offset = len };
            });
            int delay = immediate ? 0 : Math.Max(0, _cfg.WatchDebounceMs);
            lock (tail)
            {
                if (tail.Pending != null) return;
                if (delay == 0) { ReadNow(path, tail); return; }
                tail.Pending = new Timer(_ =>
                {
                    lock (tail) { tail.Pending?.Dispose(); tail.Pending = null; }
                    ReadNow(path, tail);
                }, null, delay, Timeout.Infinite);
            }
        }

        private void ReadNow(string path, FileTail tail)
        {
            List<string> lines;
            lock (tail)
            {
                long offset = tail.Offset;
                lines = ReadCompleteLines(path, ref offset);
                tail.Offset = offset;
            }
            foreach (var line in lines) EmitLine(path, line);
        }

        /// <summary>
        /// Complete, non-blank lines from <paramref name="offset"/> to the last newline of the file;
        /// advances <paramref name="offset"/> past that newline. A trailing line without a newline is
        /// left for the next read. A file shorter than the offset was truncated and is read from 0.
        /// </summary>
        internal static List<string> ReadCompleteLines(string file, ref long offset)
        {
            var lines = new List<string>();
            try
            {
                using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long length = fs.Length;
                    if (length < offset) offset = 0;
                    if (length == offset) return lines;
                    fs.Seek(offset, SeekOrigin.Begin);
                    var buf = new byte[length - offset];
                    int read = 0, n;
                    while (read < buf.Length && (n = fs.Read(buf, read, buf.Length - read)) > 0) read += n;

                    int end = Array.LastIndexOf(buf, (byte)'\n', read - 1);
                    if (end < 0) return lines;   // no complete line yet
                    int start = offset == 0 && read >= 3 && buf[0] == 0xEF && buf[1] == 0xBB && buf[2] == 0xBF ? 3 : 0;
                    var text = Encoding.UTF8.GetString(buf, start, Math.Max(0, end + 1 - start));
                    foreach (var l in text.Split('\n'))
                    {
                        var line = l.TrimEnd('\r');
                        if (!string.IsNullOrWhiteSpace(line)) lines.Add(line);
                    }
                    offset += end + 1;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return lines;
        }

        /// <summary>Emit one LOG_LINE_ADDED (with parsed groups).</summary>
        private void EmitLine(string path, string line)
        {
            CoreEvents.LogLineAdded.Emit(_bus, evt =>
            {
                evt.With("path", path).With("line", line);
                foreach (var re in _linePatterns)
                {
                    var m = re.Match(line);
                    if (!m.Success) continue;
                    foreach (var g in re.GetGroupNames())
                        if (!int.TryParse(g, out _))      // named groups only (skip numeric indices)
                        {
                            var grp = m.Groups[g];
                            if (grp.Success) evt.With(g, grp.Value);
                        }
                    break;                                // first matching pattern wins
                }
            });
        }

        public void Stop()
        {
            lock (_sync)
            {
                _stopped = true;
                _retryTimer?.Dispose();
                _retryTimer = null;
                foreach (var w in _watchers.Values)
                {
                    try { w.EnableRaisingEvents = false; w.Dispose(); } catch { }
                }
                _watchers.Clear();
            }
            foreach (var tail in _tails.Values)
                lock (tail) { tail.Pending?.Dispose(); tail.Pending = null; }
        }

        public void Dispose() => Stop();
    }
}
