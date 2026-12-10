using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using GameHelper.Core.Config;
using GameHelper.Core.Events;
using WarzoneHelper.Game;
using Xunit;

namespace GameHelper.Tests
{
    public sealed class ConfigWatcherTests : IDisposable
    {
        private readonly string _dir;

        public ConfigWatcherTests()
        {
            string root = Directory.Exists(@"G:\_TEMP") ? @"G:\_TEMP" : Path.GetTempPath();
            _dir = Path.Combine(root, "gh-config-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        public void Dispose()
        {
            try { Directory.Delete(_dir, true); } catch { }
        }

        [Fact]
        public void RaisesParsedConfigOnSaveAndIgnoresBrokenSaves()
        {
            var path = Path.Combine(_dir, "settings.jsonc");
            File.WriteAllText(path, "{ \"SoundToggleKey\": 0 }");
            var bus = new EventBus();
            var got = new ConcurrentQueue<HelperConfig>();
            using (var w = new ConfigWatcher(path, typeof(WarzoneConfig), bus))
            {
                w.Changed += c => got.Enqueue(c);
                w.Start();

                File.WriteAllText(path, "{ // comment\n \"SoundToggleKey\": 123 }");
                var until = DateTime.UtcNow.AddSeconds(5);
                while (got.IsEmpty && DateTime.UtcNow < until) Thread.Sleep(50);
                Assert.True(got.TryDequeue(out var fresh));
                Assert.Equal(123, ((WarzoneConfig)fresh).SoundToggleKey);

                File.WriteAllText(path, "{ \"SoundToggleKey\": ");
                Thread.Sleep(1500);
                Assert.True(got.IsEmpty);
            }
        }
    }
}
