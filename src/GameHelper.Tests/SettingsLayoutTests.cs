using GameHelper.Core.Config;
using Newtonsoft.Json.Linq;
using WarzoneHelper.Game;
using Xunit;

namespace GameHelper.Tests
{
    public class SettingsLayoutTests
    {
        [Fact]
        public void NestedFile_SeparatesCoreFromGameSettings()
        {
            var doc = JObject.Parse(new WarzoneConfig().ToNestedJson());
            Assert.Equal(1000, (int)doc["core"]["network"]["NetworkPollMs"]);
            Assert.Equal(2, (int)doc["core"]["network"]["gameServer"]["MatchMinGameServers"]);
            Assert.NotNull(doc["warzone"]["sound"]["SoundCues"]);
            Assert.NotNull(doc["warzone"]["sound"]["voicemeeter"]["VoicemeeterRemoteDll"]);
            Assert.NotNull(doc["warzone"]["screen"]["Regions"]["EndBanner"]);
            Assert.Null(doc["NetworkPollMs"]); // nothing left at the top level
        }

        [Fact]
        public void NestedFile_RoundTrips()
        {
            var cfg = new WarzoneConfig { NetworkPollMs = 1234, SoundKeyLeadMs = 77, PlayerSelfName = "me" };
            var back = (WarzoneConfig)HelperConfig.Parse("// comment\n" + cfg.ToNestedJson(), typeof(WarzoneConfig));
            Assert.Equal(1234, back.NetworkPollMs);
            Assert.Equal(77, back.SoundKeyLeadMs);
            Assert.Equal("me", back.PlayerSelfName);
        }

        [Fact]
        public void FlatFile_StillLoads()
        {
            var back = (WarzoneConfig)HelperConfig.Parse("{ \"NetworkPollMs\": 4321, \"SoundKeyHoldMs\": 9 }", typeof(WarzoneConfig));
            Assert.Equal(4321, back.NetworkPollMs);
            Assert.Equal(9, back.SoundKeyHoldMs);
        }

        [Fact]
        public void RegionsPath_IsNested()
        {
            Assert.Equal("warzone.screen.Regions", SettingsLayout.For(typeof(WarzoneConfig)).PathOf(nameof(WarzoneConfig.Regions)));
        }
    }
}
