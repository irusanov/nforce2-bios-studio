using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// A picture for SplashLogo: 640 x 480 (or 800 x 600) with a palette, as Award's logo code draws it. Pixels are 0RGB. Other sizes are scaled down
    /// to fit and centered on black, because the BIOS repeats a smaller picture like tiles. Fewer colors pack much smaller.
    /// </summary>
    public sealed class SplashPicture
    {
        public const int Width = 640, Height = 480;
        public static readonly int[] ColorSteps = { 256, 128, 64, 32, 16 };

        /// <summary>Text for the card: "Generic (DEMO / NF2)" or the file name.</summary>
        public string Name { get; private set; }
        public bool IsGeneric { get; private set; }

        private byte[] ready;           // AWBM of a file that already has the right format
        private int width, height;
        private int[] pixels;

        /// <summary>The picture that comes with the tool. bmp = Assets\splash-generic.bmp.</summary>
        public static SplashPicture Generic(byte[] bmp)
        {
            return new SplashPicture { Name = "Generic (DEMO / NF2)", IsGeneric = true, ready = AwardBitmap.FromBmp(bmp) };
        }

        /// <summary>file = the bytes of the picture file, pixels = the same picture decoded (0RGB, top row first).</summary>
        public static SplashPicture FromFile(string name, byte[] file, int width, int height, int[] pixels)
        {
            if (width <= 0 || height <= 0 || pixels == null || pixels.Length < width * height) throw new InvalidDataException("The picture is empty.");
            var picture = new SplashPicture { Name = name };
            bool native = (width == Width && height == Height) || (width == 800 && height == 600);
            if (native)
            {
                // An indexed BMP goes in as it is
                try { picture.ready = AwardBitmap.FromBmp(file); }
                catch (InvalidDataException) { }
            }
            picture.width = native ? width : Width;
            picture.height = native ? height : Height;
            picture.pixels = native ? pixels : Fit(pixels, width, height);
            return picture;
        }

        /// <summary>The module data (AWBM) with at most this many colors. used = how many it has.</summary>
        public byte[] Build(int colors, out int used)
        {
            if (ready != null)
            {
                used = ColorsOf(ready);
                if (IsGeneric || used <= colors) return ready;
            }
            return Quantize(colors, out used);
        }

        /// <summary>How many different palette entries the pixels of an AWBM picture use, 256 if it can't be read.</summary>
        private static int ColorsOf(byte[] awbm)
        {
            int w = BitConverter.ToUInt16(awbm, 4), h = BitConverter.ToUInt16(awbm, 6);
            if (awbm.Length != w * h + 780) return 16;
            return awbm.Skip(8).Take(w * h).Distinct().Count();
        }

        // ------------------------------------------------------------------ scaling

        private static int[] Fit(int[] source, int w, int h)
        {
            double scale = Math.Min(1.0, Math.Min((double)Width / w, (double)Height / h));
            int tw = Math.Max(1, (int)Math.Round(w * scale)), th = Math.Max(1, (int)Math.Round(h * scale));
            int left = (Width - tw) / 2, top = (Height - th) / 2;
            var result = new int[Width * Height];
            var sum = new double[3];
            for (int y = 0; y < th; y++)
                for (int x = 0; x < tw; x++)
                {
                    // the mean of the source pixels this one covers
                    double x0 = (double)x * w / tw, x1 = (double)(x + 1) * w / tw, y0 = (double)y * h / th, y1 = (double)(y + 1) * h / th, area = 0;
                    sum[0] = sum[1] = sum[2] = 0;
                    for (int sy = (int)y0; sy < h && sy < y1; sy++)
                        for (int sx = (int)x0; sx < w && sx < x1; sx++)
                        {
                            double part = (Math.Min(x1, sx + 1) - Math.Max(x0, sx)) * (Math.Min(y1, sy + 1) - Math.Max(y0, sy));
                            if (part <= 0) continue;
                            int c = source[sy * w + sx];
                            for (int k = 0; k < 3; k++) sum[k] += part * (c >> 8 * k & 0xFF);
                            area += part;
                        }
                    int color = 0;
                    for (int k = 0; k < 3; k++) color |= Math.Min(255, (int)(sum[k] / area + 0.5)) << 8 * k;
                    result[(top + y) * Width + left + x] = color;
                }
            return result;
        }

        // ------------------------------------------------------------------ colors (median cut)

        private sealed class Box
        {
            public List<KeyValuePair<int, int>> Colors;     // color, pixels
            public long Pixels;
            public int Channel, Range;

            public Box(List<KeyValuePair<int, int>> colors)
            {
                Colors = colors;
                Pixels = colors.Sum(c => (long)c.Value);
                for (int k = 0; k < 3; k++)
                {
                    int range = colors.Max(c => c.Key >> 8 * k & 0xFF) - colors.Min(c => c.Key >> 8 * k & 0xFF);
                    if (range > Range || k == 0) { Range = range; Channel = k; }
                }
            }

            public int Mean()
            {
                int color = 0;
                for (int k = 0; k < 3; k++) color |= (int)(Colors.Sum(c => (long)(c.Key >> 8 * k & 0xFF) * c.Value) / Pixels) << 8 * k;
                return color;
            }
        }

        private byte[] Quantize(int colors, out int used)
        {
            // The VGA palette has 6 bits for each color, so finer steps are lost anyway
            var six = pixels.Take(width * height).Select(c => c & 0xFCFCFC).ToArray();
            var counts = new Dictionary<int, int>();
            foreach (int c in six) { int n; counts.TryGetValue(c, out n); counts[c] = n + 1; }
            int[] palette;
            if (counts.Count <= colors) palette = counts.Keys.ToArray();
            else
            {
                var boxes = new List<Box> { new Box(counts.ToList()) };
                while (boxes.Count < colors)
                {
                    var box = boxes.Where(b => b.Colors.Count > 1).OrderByDescending(b => b.Range * Math.Sqrt(b.Pixels)).FirstOrDefault();
                    if (box == null) break;
                    var sorted = box.Colors.OrderBy(c => c.Key >> 8 * box.Channel & 0xFF).ToList();
                    long half = 0;
                    int cut = 0;
                    while (cut < sorted.Count - 1 && (cut == 0 || half + sorted[cut].Value <= box.Pixels / 2)) half += sorted[cut++].Value;
                    boxes.Remove(box);
                    boxes.Add(new Box(sorted.Take(cut).ToList()));
                    boxes.Add(new Box(sorted.Skip(cut).ToList()));
                }
                palette = boxes.Select(b => b.Mean() & 0xFCFCFC).Distinct().ToArray();
            }
            // Entry 0 is also the color of the screen border: the darkest one
            palette = palette.OrderBy(c => (c & 0xFF) + (c >> 8 & 0xFF) + (c >> 16 & 0xFF)).ToArray();
            used = palette.Length;

            var nearest = new Dictionary<int, byte>();
            foreach (int c in counts.Keys)
            {
                int best = 0, distance = int.MaxValue;
                for (int i = 0; i < palette.Length; i++)
                {
                    int b = (c & 0xFF) - (palette[i] & 0xFF), g = (c >> 8 & 0xFF) - (palette[i] >> 8 & 0xFF), r = (c >> 16 & 0xFF) - (palette[i] >> 16 & 0xFF);
                    int d = 3 * r * r + 6 * g * g + b * b;
                    if (d < distance) { distance = d; best = i; }
                }
                nearest[c] = (byte)best;
            }

            var bmp = new byte[54 + 1024 + width * height];
            using (var writer = new BinaryWriter(new MemoryStream(bmp)))
            {
                writer.Write((ushort)0x4D42);
                writer.Write(bmp.Length);
                writer.Write(0);
                writer.Write(54 + 1024);
                writer.Write(40);
                writer.Write(width);
                writer.Write(-height);          // top row first
                writer.Write((ushort)1);
                writer.Write((ushort)8);
                writer.Write(new byte[24]);
                foreach (int c in palette) writer.Write(c);
                writer.BaseStream.Position = 54 + 1024;
                writer.Write(six.Select(c => nearest[c]).ToArray());
            }
            return AwardBitmap.FromBmp(bmp);
        }
    }
}
