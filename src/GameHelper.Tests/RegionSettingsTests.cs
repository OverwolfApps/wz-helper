using GameHelper.Core.Screen;
using Newtonsoft.Json.Linq;
using WarzoneHelper.Game;
using Xunit;

namespace GameHelper.Tests
{
    public class RegionSettingsTests
    {
        private const string Settings =
            "{\r\n" +
            "  // top comment\r\n" +
            "  \"PollMs\": 500, // trailing\r\n" +
            "  \"Regions\": {\r\n" +
            "    // the chat box\r\n" +
            "    \"Chat\": { \"Anchor\": \"topright\", \"X\": 0.0, \"Y\": 0.14, \"W\": 0.23, \"H\": 0.28 }\r\n" +
            "  },\r\n" +
            "  /* block */ \"Other\": [1, 2]\r\n" +
            "}\r\n";

        [Fact]
        public void PatchKeepsCommentsAndOtherSettings()
        {
            var regions = new ScreenRegions();
            regions.Chat.X = 0.05;
            string text = RegionSettings.Patch(Settings, regions);

            Assert.Contains("// top comment", text);
            Assert.Contains("// trailing", text);
            Assert.Contains("// the chat box", text);
            Assert.Contains("/* block */", text);
            var doc = JObject.Parse(text);
            Assert.Equal(500, (int)doc["PollMs"]);
            Assert.Equal(0.05, (double)doc["Regions"]["Chat"]["X"], 6);
            Assert.NotNull(doc["Regions"]["EndBanner"]);   // regions missing from the file are added
        }

        [Fact]
        public void PatchUpdatesEachListedRegionInPlace()
        {
            var regions = new ScreenRegions();
            string full = RegionSettings.Patch(Settings, regions);   // now lists every region
            regions.Feed.W = 0.5;
            string again = RegionSettings.Patch(full, regions);
            Assert.Equal(0.5, (double)JObject.Parse(again)["Regions"]["Feed"]["W"], 6);
            Assert.Contains("// trailing", again);
        }

        [Fact]
        public void PatchAddsRegionsWhenTheFileHasNone()
        {
            string text = RegionSettings.Patch("{\n  // only a comment\n  \"A\": 1\n}\n", new ScreenRegions());
            Assert.Contains("// only a comment", text);
            var doc = JObject.Parse(text);
            Assert.Equal(1, (int)doc["A"]);
            Assert.NotNull(doc["Regions"]["Chat"]);
        }
    }
}
