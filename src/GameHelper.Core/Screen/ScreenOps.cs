using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;

namespace GameHelper.Core.Screen
{
    /// <summary>
    /// Game-agnostic image / OCR-text helpers shared by any game's screen analyzer: brightness
    /// grayscale, crop upscaling, OCR line splitting and integer clamping. No game knowledge here.
    /// </summary>
    public static class ScreenOps
    {
        /// <summary>
        /// Grayscale by brightness = max(R,G,B) rather than luminance. Bright colored/animated HUD
        /// text (e.g. a rainbow level number) becomes near-white regardless of hue, so Tesseract's
        /// internal Otsu binarization separates it cleanly from the darker background. Returns a new
        /// bitmap; the caller owns both it and the source.
        /// </summary>
        public static Bitmap MaxChannelGray(Bitmap src)
        {
            var rect = new Rectangle(0, 0, src.Width, src.Height);
            var s = src.Clone(rect, PixelFormat.Format24bppRgb);
            var data = s.LockBits(rect, ImageLockMode.ReadWrite, s.PixelFormat);
            try
            {
                int bytes = Math.Abs(data.Stride) * s.Height;
                var buf = new byte[bytes];
                Marshal.Copy(data.Scan0, buf, 0, bytes);
                for (int i = 0; i + 2 < bytes; i += 3)
                {
                    byte b = buf[i], g = buf[i + 1], r = buf[i + 2];
                    byte v = Math.Max(r, Math.Max(g, b));
                    buf[i] = buf[i + 1] = buf[i + 2] = v;
                }
                Marshal.Copy(buf, 0, data.Scan0, bytes);
            }
            finally { s.UnlockBits(data); }
            return s;
        }

        /// <summary>Integer scale factor to bring a crop of the given height up to ~<paramref name="target"/>px
        /// tall (Tesseract reads small text poorly), capped at <paramref name="max"/>. 1 = no scaling.</summary>
        public static int TargetScale(int height, int target = 48, int max = 4) =>
            height >= target || height <= 0 ? 1 : Math.Min(max, (int)Math.Ceiling((double)target / height));

        /// <summary>Bicubic-upscale a bitmap by an integer factor. Returns a new bitmap (caller owns
        /// both it and the source); returns the source unchanged when scale &lt;= 1.</summary>
        public static Bitmap Upscale(Bitmap src, int scale)
        {
            if (scale <= 1) return src;
            var big = new Bitmap(src.Width * scale, src.Height * scale);
            using (var g = Graphics.FromImage(big))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(src, 0, 0, big.Width, big.Height);
            }
            return big;
        }

        /// <summary>Split OCR output into trimmed, non-empty lines. Cleaning is left to the parsers.</summary>
        public static string[] SplitLines(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return Array.Empty<string>();
            return text.Split('\n')
                .Select(l => l.Trim())
                .Where(l => l.Length > 0 && l.Any(char.IsLetterOrDigit))
                .ToArray();
        }

        public static int Clamp(int v, int lo, int hi) => v < lo ? lo : (v > hi ? hi : v);

        /// <summary>Perceptual luminance of a pixel (Rec. 601).</summary>
        public static double Luminance(Color c) => 0.299 * c.R + 0.587 * c.G + 0.114 * c.B;

        /// <summary>Fraction of pixels in <paramref name="rect"/> matching <paramref name="predicate"/>,
        /// sampling every <paramref name="step"/> px on both axes (step &gt; 1 = faster/coarser).</summary>
        public static double PixelRatio(Bitmap b, Rectangle rect, System.Func<Color, bool> predicate, int step = 1)
        {
            if (step < 1) step = 1;
            rect.Intersect(new Rectangle(0, 0, b.Width, b.Height));
            if (rect.Width <= 0 || rect.Height <= 0) return 0;
            using (var px = new PixelReader(b, rect))
            {
                long match = 0, count = 0;
                for (int y = 0; y < rect.Height; y += step)
                    for (int x = 0; x < rect.Width; x += step)
                    {
                        count++;
                        if (predicate(px.Get(x, y))) match++;
                    }
                return count == 0 ? 0 : (double)match / count;
            }
        }

        /// <summary>Fraction of pixels along the horizontal mid-line of <paramref name="rect"/>
        /// matching <paramref name="predicate"/> (e.g. a health/progress bar fill).</summary>
        public static double RowRatio(Bitmap b, Rectangle rect, System.Func<Color, bool> predicate)
        {
            var row = new Rectangle(rect.X, rect.Y + rect.Height / 2, rect.Width, 1);
            row.Intersect(new Rectangle(0, 0, b.Width, b.Height));
            if (row.Width <= 0 || row.Height <= 0) return 0;
            using (var px = new PixelReader(b, row))
            {
                int match = 0;
                for (int x = 0; x < row.Width; x++)
                    if (predicate(px.Get(x, 0))) match++;
                return (double)match / row.Width;
            }
        }

        /// <summary>
        /// Copies the pixels of <paramref name="rect"/> as 32bpp BGRA rows (4 bytes per pixel, no row
        /// padding). Used to tell whether a region changed between frames.
        /// </summary>
        public static byte[] CopyPixels(Bitmap b, Rectangle rect)
        {
            using (var px = new PixelReader(b, rect, PixelFormat.Format32bppArgb))
                return px.ToArray();
        }
    }

    /// <summary>
    /// Read access to a rectangle of a bitmap through LockBits (GetPixel locks the bitmap per call
    /// and is orders of magnitude slower). Coordinates are relative to the rectangle. Dispose to
    /// unlock the bitmap.
    /// </summary>
    public sealed class PixelReader : IDisposable
    {
        private readonly Bitmap _bitmap;
        private readonly BitmapData _data;
        private readonly int _bytesPerPixel;

        public PixelReader(Bitmap bitmap, Rectangle rect) : this(bitmap, rect, NativeFormat(bitmap.PixelFormat)) { }

        public PixelReader(Bitmap bitmap, Rectangle rect, PixelFormat format)
        {
            _bitmap = bitmap;
            _bytesPerPixel = format == PixelFormat.Format24bppRgb ? 3 : 4;
            _data = bitmap.LockBits(rect, ImageLockMode.ReadOnly, format);
        }

        public int Width => _data.Width;
        public int Height => _data.Height;

        /// <summary>The pixel at (x, y), with alpha 255 (only colour is compared by callers).</summary>
        public Color Get(int x, int y)
        {
            int offset = y * _data.Stride + x * _bytesPerPixel;
            byte b = Marshal.ReadByte(_data.Scan0, offset);
            byte g = Marshal.ReadByte(_data.Scan0, offset + 1);
            byte r = Marshal.ReadByte(_data.Scan0, offset + 2);
            return Color.FromArgb(r, g, b);
        }

        /// <summary>All rows, unpadded.</summary>
        public byte[] ToArray()
        {
            int row = _data.Width * _bytesPerPixel;
            var buf = new byte[row * _data.Height];
            for (int y = 0; y < _data.Height; y++)
                Marshal.Copy(_data.Scan0 + y * _data.Stride, buf, y * row, row);
            return buf;
        }

        public void Dispose() => _bitmap.UnlockBits(_data);

        /// <summary>Formats read without conversion; anything else (palettes, 16bpp, ...) is
        /// converted to 32bpp by GDI+ on lock.</summary>
        private static PixelFormat NativeFormat(PixelFormat f) =>
            f == PixelFormat.Format24bppRgb || f == PixelFormat.Format32bppRgb || f == PixelFormat.Format32bppArgb
                ? f : PixelFormat.Format32bppArgb;
    }
}
