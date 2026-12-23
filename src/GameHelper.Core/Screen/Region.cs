namespace GameHelper.Core.Screen
{
    /// <summary>
    /// A screen region anchored to an edge/corner so it stays correct across aspect ratios.
    /// Anchor is any combination of top/bottom/left/right (or "center"); X/Y are the offset (as
    /// fractions of the frame) FROM the anchored edge(s) — from center when an axis isn't anchored —
    /// and W/H are the size fractions. Deserializable from JSONC.
    /// </summary>
    public sealed class Region
    {
        public string Anchor { get; set; } = "topleft";
        public double X { get; set; }
        public double Y { get; set; }
        public double W { get; set; }
        public double H { get; set; }
        public Region() { }
        public Region(string anchor, double x, double y, double w, double h)
        { Anchor = anchor; X = x; Y = y; W = w; H = h; }

        private const double SafeAspect = 16.0 / 9.0;

        /// <summary>
        /// The area the fractions refer to: the whole frame, or (<paramref name="safeArea"/>) the centred
        /// 16:9 part of it, which is where many games keep their HUD on wider or taller screens.
        /// </summary>
        private static System.Drawing.Rectangle Area(int frameWidth, int frameHeight, bool safeArea)
        {
            int w = frameWidth, h = frameHeight, x = 0, y = 0;
            if (safeArea)
            {
                double aspect = (double)frameWidth / frameHeight;
                if (aspect > SafeAspect) { w = (int)(frameHeight * SafeAspect); x = (frameWidth - w) / 2; }
                else if (aspect < SafeAspect) { h = (int)(frameWidth / SafeAspect); y = (frameHeight - h) / 2; }
            }
            return new System.Drawing.Rectangle(x, y, w, h);
        }

        /// <summary>
        /// Pixel rectangle of this region in a frame of the given size. The one place this is computed:
        /// the analyzer crops with it and the region editors draw with it (tools/region-editor.html
        /// carries a line-by-line port), so a box in an editor is exactly what gets read.
        /// </summary>
        public System.Drawing.Rectangle ToRect(int frameWidth, int frameHeight, bool safeArea)
        {
            var area = Area(frameWidth, frameHeight, safeArea);
            int w = (int)(W * area.Width);
            int h = (int)(H * area.Height);
            var a = (Anchor ?? "topleft").ToLowerInvariant();

            int x;
            if (a.Contains("right")) x = frameWidth - area.X - (int)(X * area.Width) - w;
            else if (a.Contains("left")) x = area.X + (int)(X * area.Width);
            else x = area.X + (area.Width - w) / 2 + (int)(X * area.Width);

            int y;
            if (a.Contains("bottom")) y = frameHeight - area.Y - (int)(Y * area.Height) - h;
            else if (a.Contains("top")) y = area.Y + (int)(Y * area.Height);
            else y = area.Y + (area.Height - h) / 2 + (int)(Y * area.Height);

            x = Clamp(x, 0, frameWidth - 1); y = Clamp(y, 0, frameHeight - 1);
            w = Clamp(w, 1, frameWidth - x); h = Clamp(h, 1, frameHeight - y);
            return new System.Drawing.Rectangle(x, y, w, h);
        }

        /// <summary>Inverse of <see cref="ToRect"/>: sets X/Y/W/H (rounded to 4 decimals) from a pixel
        /// rectangle, keeping the anchor.</summary>
        public void SetFromRect(double x, double y, double width, double height, int frameWidth, int frameHeight, bool safeArea)
        {
            var area = Area(frameWidth, frameHeight, safeArea);
            var a = (Anchor ?? "topleft").ToLowerInvariant();
            W = Fraction(width, area.Width);
            H = Fraction(height, area.Height);
            // The pixel size ToRect will compute from the stored fractions, with its integer maths,
            // so the anchored offset puts the box back where it was drawn.
            int w = (int)(W * area.Width), h = (int)(H * area.Height);
            if (a.Contains("right")) X = Fraction(frameWidth - area.X - x - w, area.Width);
            else if (a.Contains("left")) X = Fraction(x - area.X, area.Width);
            else X = Fraction(x - area.X - (area.Width - w) / 2, area.Width);
            if (a.Contains("bottom")) Y = Fraction(frameHeight - area.Y - y - h, area.Height);
            else if (a.Contains("top")) Y = Fraction(y - area.Y, area.Height);
            else Y = Fraction(y - area.Y - (area.Height - h) / 2, area.Height);
        }

        /// <summary>
        /// <paramref name="pixels"/> / <paramref name="size"/> with 4 decimals, nudged by 0.0001 when
        /// rounding would make ToRect's (int)(fraction * size) land on a neighbouring pixel.
        /// tools/region-editor.html carries the same function.
        /// </summary>
        internal static double Fraction(double pixels, int size)
        {
            int target = (int)System.Math.Round(pixels, System.MidpointRounding.AwayFromZero);
            double f = Round(pixels / size);
            for (int i = 0; i < 3; i++)
            {
                int got = (int)(f * size);
                if (got < target) f = Round(f + 0.0001);
                else if (got > target) f = Round(f - 0.0001);
                else break;
            }
            return f;
        }

        private static int Clamp(int v, int lo, int hi) => v < lo ? lo : (v > hi ? hi : v);
        private static double Round(double v) => System.Math.Round(v, 4, System.MidpointRounding.AwayFromZero);
    }

    /// <summary>A game config whose screen regions can be edited by the region editor. The regions
    /// object's public <see cref="Region"/> properties are the editable boxes.</summary>
    public interface IScreenRegionConfig
    {
        /// <summary>The object holding the regions (one <see cref="Region"/> property per box).</summary>
        object RegionSet { get; }

        /// <summary>Name of the settings.jsonc block the regions live in (e.g. "Regions").</summary>
        string RegionSectionName { get; }

        /// <summary>Whether the named region is measured against the centred 16:9 safe area.</summary>
        bool UsesSafeArea(string regionName);
    }
}
