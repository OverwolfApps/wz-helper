using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Threading.Tasks;
using GameHelper.Core.Screen;
using WarzoneHelper.Game;
using Xunit;

namespace GameHelper.Tests
{
    public class ScreenOpsTests
    {
        private static Bitmap Noise(int w, int h, PixelFormat format, int seed)
        {
            var rnd = new Random(seed);
            var bmp = new Bitmap(w, h, format);
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    bmp.SetPixel(x, y, Color.FromArgb(255, rnd.Next(256), rnd.Next(256), rnd.Next(256)));
            return bmp;
        }

        // The GetPixel loop PixelRatio replaced; results must stay identical.
        private static double ReferenceRatio(Bitmap b, Rectangle rect, Func<Color, bool> p, int step)
        {
            long match = 0, count = 0;
            for (int y = rect.Y; y < rect.Y + rect.Height; y += step)
                for (int x = rect.X; x < rect.X + rect.Width; x += step)
                {
                    count++;
                    if (p(b.GetPixel(x, y))) match++;
                }
            return count == 0 ? 0 : (double)match / count;
        }

        [Theory]
        [InlineData(PixelFormat.Format32bppArgb)]
        [InlineData(PixelFormat.Format32bppRgb)]
        [InlineData(PixelFormat.Format24bppRgb)]
        public void PixelRatioMatchesGetPixel(PixelFormat format)
        {
            using (var bmp = Noise(97, 61, format, 7))
            {
                Func<Color, bool> red = c => c.R > 110 && c.R > c.G * 1.6 && c.R > c.B * 1.6;
                Func<Color, bool> bright = c => ScreenOps.Luminance(c) > 190;
                foreach (var rect in new[] { new Rectangle(0, 0, 97, 61), new Rectangle(13, 7, 40, 33) })
                    foreach (var step in new[] { 1, 2, 3 })
                    {
                        Assert.Equal(ReferenceRatio(bmp, rect, red, step), ScreenOps.PixelRatio(bmp, rect, red, step));
                        Assert.Equal(ReferenceRatio(bmp, rect, bright, step), ScreenOps.PixelRatio(bmp, rect, bright, step));
                    }
            }
        }

        [Fact]
        public void CopyPixelsSeesChanges()
        {
            using (var bmp = Noise(20, 10, PixelFormat.Format32bppArgb, 3))
            {
                var rect = new Rectangle(2, 2, 10, 5);
                var a = ScreenOps.CopyPixels(bmp, rect);
                Assert.Equal(a, ScreenOps.CopyPixels(bmp, rect));
                bmp.SetPixel(5, 5, Color.FromArgb(255, 1, 2, 3));
                Assert.NotEqual(a, ScreenOps.CopyPixels(bmp, rect));
            }
        }

        [Theory]
        [InlineData(5, 5)]
        [InlineData(14, 14)]
        [InlineData(200, 12)]
        public async Task AnalyzeFinishesOnTinyFrames(int w, int h)
        {
            using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            {
                var analyzer = new WarzoneScreenAnalyzer(new ScreenRegions(), null);
                var task = Task.Run(() => analyzer.Analyze(bmp, inMatch: true));
                Assert.Same(task, await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5))));
            }
        }

        [Fact]
        public void BlackFrameIsDark()
        {
            using (var bmp = new Bitmap(640, 360, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(bmp)) g.Clear(Color.Black);
                Assert.True(new WarzoneScreenAnalyzer(new ScreenRegions(), null).Analyze(bmp, false).IsDark);
                using (var g = Graphics.FromImage(bmp)) g.Clear(Color.Gray);
                Assert.False(new WarzoneScreenAnalyzer(new ScreenRegions(), null).Analyze(bmp, false).IsDark);
            }
        }
    }
}
