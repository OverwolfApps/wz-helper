using System;
using System.IO;
using System.Text;

namespace GameHelper.Core
{
    /// <summary>
    /// Minimal append-only text sink with size-based rotation. Thread-safe, auto-flushing, so a
    /// long-running background host (e.g. the elevated scheduled task) keeps a durable log even
    /// with no console attached. On rotation, "file.ndjson" -> "file.1.ndjson" (one backup).
    /// </summary>
    public sealed class RollingFileSink : IDisposable
    {
        private readonly string _path;
        private readonly long _maxBytes;
        private readonly object _lock = new object();
        private StreamWriter _writer;
        private bool _rotationBlocked, _disposed;

        public RollingFileSink(string path, int maxMb)
        {
            _path = path;
            _maxBytes = maxMb > 0 ? (long)maxMb * 1024 * 1024 : 0;
            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            Open();
        }

        private void Open()
        {
            _writer = new StreamWriter(new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.Read),
                new UTF8Encoding(false)) { AutoFlush = true };
        }

        public void WriteLine(string line)
        {
            lock (_lock)
            {
                try
                {
                    if (_disposed) return;
                    if (_writer == null) Open(); // a reopen after rotation failed earlier: try again
                    _writer.WriteLine(line);
                    if (_maxBytes > 0 && !_rotationBlocked && _writer.BaseStream.Length >= _maxBytes) Rotate();
                }
                catch { /* never let logging kill the pipeline */ }
            }
        }

        private void Rotate()
        {
            try
            {
                _writer.Dispose();
                _writer = null;
                var backup = Path.Combine(
                    Path.GetDirectoryName(_path) ?? ".",
                    Path.GetFileNameWithoutExtension(_path) + ".1" + Path.GetExtension(_path));
                // The helper runs elevated but logs into a user-writable folder: never delete or move
                // through a planted link (junction/symlink), which could redirect it to a system file.
                if (IsLink(Path.GetDirectoryName(Path.GetFullPath(_path))) || IsLink(backup) || IsLink(_path))
                { _rotationBlocked = true; return; } // keep appending to the current file instead
                if (File.Exists(backup)) File.Delete(backup);
                File.Move(_path, backup);
            }
            catch { }
            finally
            {
                try { if (_writer == null) Open(); } catch { _writer = null; }
            }
        }

        private static bool IsLink(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            try
            {
                if (!File.Exists(path) && !Directory.Exists(path)) return false;
                return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
            }
            catch { return true; }
        }

        public void Dispose()
        {
            lock (_lock) { _disposed = true; try { _writer?.Dispose(); } catch { } _writer = null; }
        }
    }
}
