using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using GameHelper.Core.Config;
using GameHelper.Core.Events;
using GameHelper.Core.Monitors;
using Xunit;

namespace GameHelper.Tests
{
    public sealed class LogCacheMonitorTests : IDisposable
    {
        private readonly string _dir;

        public LogCacheMonitorTests()
        {
            // Scratch on an NTFS drive when there is one (the repo may live on a Btrfs volume).
            string root = Directory.Exists(@"G:\_TEMP") ? @"G:\_TEMP" : Path.GetTempPath();
            _dir = Path.Combine(root, "gh-logwatch-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        public void Dispose()
        {
            try { Directory.Delete(_dir, true); } catch { }
        }

        private static void Append(string file, string text)
        {
            using (var fs = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
            {
                var b = Encoding.UTF8.GetBytes(text);
                fs.Write(b, 0, b.Length);
            }
        }

        private static bool WaitFor(Func<bool> condition, int ms = 5000)
        {
            var until = DateTime.UtcNow.AddMilliseconds(ms);
            while (DateTime.UtcNow < until) { if (condition()) return true; Thread.Sleep(25); }
            return condition();
        }

        [Fact]
        public void CompleteLinesOnlyAndOffsetAdvances()
        {
            var f = Path.Combine(_dir, "a.log");
            File.WriteAllText(f, "one\r\ntwo\r\nthr");
            long offset = 0;
            Assert.Equal(new[] { "one", "two" }, LogCacheMonitor.ReadCompleteLines(f, ref offset));
            Append(f, "ee\n\nfour");
            Assert.Equal(new[] { "three" }, LogCacheMonitor.ReadCompleteLines(f, ref offset));
            File.WriteAllText(f, "x\n");   // truncated
            Assert.Equal(new[] { "x" }, LogCacheMonitor.ReadCompleteLines(f, ref offset));
        }

        [Fact]
        public void EmitsEveryAppendedLineOfPreexistingAndNewFiles()
        {
            var old = Path.Combine(_dir, "old.log");
            File.WriteAllText(old, "history\n");
            Directory.CreateDirectory(Path.Combine(_dir, "sub"));

            var bus = new EventBus();
            var lines = new ConcurrentQueue<string>();
            bus.OnEvent += e => { if (e.Name == EventNames.LogLineAdded) lines.Enqueue((string)e.Data["line"]); };
            var cfg = new HelperConfig { WatchPaths = new[] { _dir }, WatchDebounceMs = 300 };
            using (var mon = new LogCacheMonitor(cfg, bus))
            {
                mon.Start();
                Assert.True(WaitFor(() => bus != null && Watching(mon)), "watcher not started");

                // First change of a pre-existing file is not dropped; rapid writes are all delivered.
                for (int i = 0; i < 20; i++) Append(old, "line" + i + "\n");
                Append(old, "partial");
                var created = Path.Combine(_dir, "sub", "new.log");
                File.WriteAllText(created, "n1\nn2\n");

                Assert.True(WaitFor(() => lines.Count >= 22), "got " + string.Join(",", lines));
                Thread.Sleep(600);
                Append(old, " done\n");
                Assert.True(WaitFor(() => lines.Contains("partial done")), "partial line not joined");
            }

            var all = lines.ToArray();
            Assert.DoesNotContain("history", all);
            Assert.DoesNotContain("partial", all);
            for (int i = 0; i < 20; i++) Assert.Equal(1, all.Count(l => l == "line" + i));
            Assert.Contains("n1", all);
            Assert.Contains("n2", all);
        }

        [Fact]
        public void DirectoryCreatedLaterIsPickedUp()
        {
            var late = Path.Combine(_dir, "late");
            var bus = new EventBus();
            var logs = new ConcurrentQueue<string>();
            bus.OnLog += m => logs.Enqueue(m);
            using (var mon = new LogCacheMonitor(new HelperConfig { WatchPaths = new[] { late } }, bus))
            {
                mon.Start();
                Assert.True(WaitFor(() => logs.Any(l => l.Contains("missing"))));
                Directory.CreateDirectory(late);
                Assert.True(WaitFor(() => logs.Any(l => l.Contains("watching")), 15000), "missing dir not retried");
            }
        }

        private static bool Watching(LogCacheMonitor mon) =>
            ((System.Collections.IDictionary)typeof(LogCacheMonitor)
                .GetField("_watchers", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .GetValue(mon)).Count > 0;
    }
}
