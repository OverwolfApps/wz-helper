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
            Assert.Equal(1000, (int)doc["Core"]["Network"]["NetworkPollMs"]);
            Assert.Equal(2, (int)doc["Core"]["Network"]["GameServer"]["MatchMinGameServers"]);
            Assert.NotNull(doc["Warzone"]["Sound"]["SoundCues"]);
            Assert.NotNull(doc["Warzone"]["Sound"]["Voicemeeter"]["VoicemeeterRemoteDll"]);
            Assert.NotNull(doc["Warzone"]["Screen"]["Regions"]["EndBanner"]);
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
            Assert.Equal("Warzone.Screen.Regions", SettingsLayout.For(typeof(WarzoneConfig)).PathOf(nameof(WarzoneConfig.Regions)));
        }
    }
}
