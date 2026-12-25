using System;
using System.IO;

namespace NF2BiosTool.Core
{
    // CBROM /epa and /logo store top-down AWBM scanlines followed by a VGA palette.
    public static class AwardBitmap
    {
        public static bool IsLogo(ushort id) =>
            id == 0x4000 || id == 0x4002 || id == 0x4011 || (id >= 0x4020 && id <= 0x4025);

        public static bool HasMagic(byte[] data) =>
            data != null && data.Length >= 4 && BitConverter.ToUInt32(data, 0) == 0x4D425741;

        private static int Depth(byte[] data)
        {
            if (!HasMagic(data) || data.Length < 8) return 0;
            int w = BitConverter.ToUInt16(data, 4), h = BitConverter.ToUInt16(data, 6);
            if (w == 0 || h == 0) return 0;
            long pixels = (long)w * h;
            int bits = pixels + 780 == data.Length ? 8 :
                w % 8 == 0 && pixels / 2 + 60 == data.Length ? 4 : 0;
            if (bits == 0) return 0;
            int rgb = data.Length - 3 * (1 << bits) - 4;
            if (BitConverter.ToUInt32(data, rgb) != 0x20424752) return 0;
            for (int i = rgb + 4; i < data.Length; ++i)
                if (data[i] > 63) return 0;
            return bits;
        }

        public static string Describe(byte[] data)
        {
            int bits = Depth(data);
            return bits == 0 ? null : $"AWBM {BitConverter.ToUInt16(data, 4)} × {BitConverter.ToUInt16(data, 6)}, {bits} bpp";
        }

        public static byte[] ToBmp(byte[] data)
        {
            int bits = Depth(data);
            if (bits == 0) throw new InvalidDataException("Unsupported Award bitmap. Extract the raw module instead.");
            int w = BitConverter.ToUInt16(data, 4), h = BitConverter.ToUInt16(data, 6);
            int colors = 1 << bits, offset = 54 + colors * 4;
            int stride = (w * bits + 31) / 32 * 4;
            var bmp = new byte[checked(offset + stride * h)];
            using (var writer = new BinaryWriter(new MemoryStream(bmp)))
            {
                writer.Write((ushort)0x4D42);
                writer.Write(bmp.Length);
                writer.Write(0);
                writer.Write(offset);
                writer.Write(40);
                writer.Write(w);
                writer.Write(h);
                writer.Write((ushort)1);
                writer.Write((ushort)bits);
                writer.Write(0);
                writer.Write(stride * h);
                writer.Write(3780);
                writer.Write(3780);
            }
            // CBROM 1.98 keeps 16-color entries in BMP (BGR) order, but
            // stores 256-color entries as RGB despite the same "RGB " tag.
            int palette = data.Length - colors * 3;
            for (int i = 0; i < colors; i++)
                for (int c = 0; c < 3; c++)
                    bmp[54 + 4 * i + c] = (byte)(data[palette + 3 * i + (bits == 4 ? c : 2 - c)] << 2);
            CopyPixels(data, bmp, w, h, bits, offset, stride, false, false);
            return bmp;
        }

        public static byte[] FromBmp(byte[] bmp)
        {
            if (bmp == null || bmp.Length < 54 || BitConverter.ToUInt16(bmp, 0) != 0x4D42 ||
                BitConverter.ToInt32(bmp, 14) != 40 || BitConverter.ToUInt16(bmp, 26) != 1 ||
                BitConverter.ToInt32(bmp, 30) != 0)
                throw new InvalidDataException("Use an uncompressed Windows BMP with a 40-byte BITMAPINFOHEADER.");
            int w = BitConverter.ToInt32(bmp, 18), height = BitConverter.ToInt32(bmp, 22);
            int bits = BitConverter.ToUInt16(bmp, 28);
            if (bits != 4 && bits != 8)
                throw new InvalidDataException("Save the BMP as indexed color (4-bit / 16 colors or 8-bit / 256 colors).");
            if (w <= 0 || w > 65535 || height == 0 || height < -65535 || height > 65535 || (bits == 4 && w % 8 != 0))
                throw new InvalidDataException("Invalid dimensions. A 4-bit logo needs a width divisible by eight.");
            int h = Math.Abs(height), colors = 1 << bits;
            int used = BitConverter.ToInt32(bmp, 46);
            if (used == 0) used = colors;
            int offset = BitConverter.ToInt32(bmp, 10), stride = (w * bits + 31) / 32 * 4;
            if (used < 1 || used > colors || offset < 54 + 4 * used || offset + (long)stride * h > bmp.Length)
                throw new InvalidDataException("Invalid BMP palette or pixel data.");
            int palette = checked(12 + (w * bits / 8) * h);
            var data = new byte[checked(palette + colors * 3)];
            using (var writer = new BinaryWriter(new MemoryStream(data)))
            {
                writer.Write(0x4D425741);
                writer.Write((ushort)w);
                writer.Write((ushort)h);
                writer.BaseStream.Position = palette - 4;
                writer.Write(0x20424752);
            }
            for (int i = 0; i < used; i++)
                for (int c = 0; c < 3; c++)
                    data[palette + 3 * i + c] = (byte)(bmp[54 + 4 * i + (bits == 4 ? c : 2 - c)] >> 2);
            CopyPixels(data, bmp, w, h, bits, offset, stride, height < 0, true);
            return data;
        }

        private static void CopyPixels(byte[] data, byte[] bmp, int w, int h, int bits,
                                       int offset, int stride, bool topDown, bool importing)
        {
            for (int y = 0; y < h; y++)
            {
                int row = offset + (topDown ? y : h - 1 - y) * stride;
                int src = 8 + y * (w * bits / 8);
                if (bits == 8)
                {
                    if (importing) Buffer.BlockCopy(bmp, row, data, src, w);
                    else Buffer.BlockCopy(data, src, bmp, row, w);
                    continue;
                }
                // Four VGA planes per row, MSB first. BMP packs two pixels per byte.
                for (int x = 0; x < w; x++)
                    for (int plane = 0; plane < 4; plane++)
                    {
                        int a = src + plane * (w / 8) + x / 8, b = row + x / 2;
                        int mask = 128 >> (x & 7), bit = 1 << (plane + (x % 2 == 0 ? 4 : 0));
                        if (importing) { if ((bmp[b] & bit) != 0) data[a] |= (byte)mask; }
                        else if ((data[a] & mask) != 0) bmp[b] |= (byte)bit;
                    }
            }
        }
    }
}
