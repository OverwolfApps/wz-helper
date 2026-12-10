using System;
using System.Drawing;
using System.Linq;
using System.Reflection;
using WarzoneHelper.Game;
using Xunit;
using Region = WarzoneHelper.Game.Region;

namespace GameHelper.Tests
{
    public class RegionTests
    {
        [Fact]
        public void FullFrameRegionUsesTheWholeFrame()
        {
            // Bottom-right corner of a 21:9 frame.
            var r = new Region("bottomright", 0.0, 0.006, 0.26, 0.02).ToRect(3440, 1440, safeArea: false);
            Assert.Equal(new Rectangle(3440 - 894, 1440 - 8 - 28, 894, 28), r);
        }

        [Fact]
        public void SafeAreaRegionIsPlacedInsideTheCentred16By9Area()
        {
            // 3440x1440: the safe area is 2560 wide and starts at x = 440.
            var left = new Region("topleft", 0.1, 0.5, 0.2, 0.1).ToRect(3440, 1440, safeArea: true);
            Assert.Equal(new Rectangle(440 + 256, 720, 512, 144), left);

            var right = new Region("topright", 0.0, 0.14, 0.23, 0.28).ToRect(3440, 1440, safeArea: true);
            Assert.Equal(3440 - 440, right.Right);

            var centre = new Region("center", 0.0, 0.0, 0.5, 0.5).ToRect(3440, 1440, safeArea: true);
            Assert.Equal(new Rectangle(440 + 640, 360, 1280, 720), centre);
        }

        [Fact]
        public void SafeAreaIsLetterboxedOnTallFrames()
        {
            // 1600x1200 (4:3): the safe area is 1600x900, starting at y = 150.
            var r = new Region("topleft", 0.0, 0.0, 1.0, 1.0).ToRect(1600, 1200, safeArea: true);
            Assert.Equal(new Rectangle(0, 150, 1600, 900), r);
        }

        [Fact]
        public void SafeAreaChangesNothingOn16By9()
        {
            var region = new Region("bottom", 0.05, 0.17, 0.26, 0.10);
            Assert.Equal(region.ToRect(2560, 1440, false), region.ToRect(2560, 1440, true));
        }

        [Fact]
        public void RectIsClampedToTheFrame()
        {
            var r = new Region("topleft", -0.5, 0.9, 2.0, 0.5).ToRect(1920, 1080, safeArea: false);
            Assert.Equal(new Rectangle(0, 972, 1920, 108), r);
        }

        [Theory]
        [InlineData(3440, 1440)]
        [InlineData(2560, 1440)]
        [InlineData(1920, 1200)]
        public void SetFromRectIsTheInverseOfToRect(int width, int height)
        {
            var anchors = new[] { "topleft", "top", "topright", "left", "center", "right", "bottomleft", "bottom", "bottomright" };
            foreach (var anchor in anchors)
                foreach (var safeArea in new[] { false, true })
                {
                    var original = new Region(anchor, 0.03, 0.07, 0.21, 0.13);
                    var rect = original.ToRect(width, height, safeArea);

                    var copy = new Region { Anchor = anchor };
                    copy.SetFromRect(rect.X, rect.Y, rect.Width, rect.Height, width, height, safeArea);

                    // Fractions are stored with 4 decimals, so a pixel of drift is allowed.
                    var back = copy.ToRect(width, height, safeArea);
                    Assert.InRange(Math.Abs(back.X - rect.X), 0, 1);
                    Assert.InRange(Math.Abs(back.Y - rect.Y), 0, 1);
                    Assert.InRange(Math.Abs(back.Width - rect.Width), 0, 1);
                    Assert.InRange(Math.Abs(back.Height - rect.Height), 0, 1);
                }
        }

        [Fact]
        public void FullFrameNamesMatchTheRegionObjects()
        {
            var regions = new ScreenRegions();
            foreach (var p in typeof(ScreenRegions).GetProperties(BindingFlags.Public | BindingFlags.Instance))
                Assert.Equal(ScreenRegions.UsesSafeArea(p.Name), regions.UsesSafeArea((Region)p.GetValue(regions)));
            Assert.All(ScreenRegions.FullFrameRegions, n => Assert.NotNull(typeof(ScreenRegions).GetProperty(n)));
        }

        [Fact]
        public void HtmlEditorListsTheSameFullFrameRegions()
        {
            var html = System.IO.File.ReadAllText(RepoFile("tools", "region-editor.html"));
            var line = html.Split('\n').Single(l => l.Contains("const FULL_FRAME_REGIONS"));
            var names = System.Text.RegularExpressions.Regex.Matches(line, "'(\\w+)'")
                .Cast<System.Text.RegularExpressions.Match>().Select(m => m.Groups[1].Value);
            Assert.Equal(ScreenRegions.FullFrameRegions.OrderBy(n => n), names.OrderBy(n => n));
        }

        internal static string RepoFile(params string[] parts)
        {
            var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "build.ps1"))) dir = dir.Parent;
            Assert.NotNull(dir);
            return System.IO.Path.Combine(new[] { dir.FullName }.Concat(parts).ToArray());
        }
    }
}
