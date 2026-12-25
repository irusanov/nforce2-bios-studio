using System;
using System.Security.Cryptography;

namespace NF2BiosTool.Core
{
    // Match only the initialization block, so unrelated OEM changes survive.
    // Relative byte deltas come from the bundled on/off pairs, including 94h and 98h.
    public static class BplCpc
    {
        public static byte[] ConvertToOff(byte[] data)
        {
            if (data == null) return null;
            int pos = -1;
            for (int i = 0; i + 4 <= data.Length; i++)
            {
                if (data[i] != 0xF2 || data[i+1] != 0x13 || data[i+2] != 0x0F || (data[i+3] & 0xDF) != 3) continue;
                if (pos >= 0 || data[i+3] != 3) return null;
                pos = i;
            }
            if (pos < 8) return null;
            using (var sha = SHA256.Create())
            {
                string Signature(int count) => pos + count <= data.Length
                    ? BitConverter.ToString(sha.ComputeHash(data, pos - 8, count + 8)).Replace("-", "") : "";
                // 302, 304
                string block304 = Signature(492);
                if (block304 == "2E5D230ABD80DDBB16F3CEBD19C75B73137AA61AE1E6C08A0D04F3533736E97D" ||
                    block304 == "A9C7D878866F9526569D7F5274BE8D70C1045FCB6CD0105A0C8630672C1182FE")
                    return Patch(data, pos,
                        0x00323, 0x0B730, 0x0C630, 0x0D540, 0x13402, 0x14720,
                        0x14865, 0x14902, 0x15720, 0x15865, 0x15902, 0x16730,
                        0x16865, 0x16903, 0x17120, 0x17254, 0x17302, 0x18630,
                        0x18765, 0x18803, 0x19530, 0x19665, 0x19703, 0x1A430,
                        0x1A576, 0x1A603, 0x1AD20, 0x1AE65, 0x1AF02, 0x1C230,
                        0x1C376, 0x1C403, 0x1D130, 0x1D276, 0x1D303, 0x1E040,
                        0x1E176, 0x1E204, 0x1E930, 0x1EA65, 0x1EB03);
                // 317, 320
                string block320 = Signature(289);
                if (block320 == "D1DECC0ABC185E58125792D17B88C7E263CC6A588BAE3278BD04A9C57B80B6E3")
                    return Patch(data, pos,
                        0x00323, 0x07130, 0x07930, 0x08140, 0x0B902, 0x0C420,
                        0x0C565, 0x0C602, 0x0CC20, 0x0CD65, 0x0CE02, 0x0D430,
                        0x0D565, 0x0D603, 0x0DA20, 0x0DB54, 0x0DC02, 0x0E630,
                        0x0E765, 0x0E803, 0x0EE30, 0x0EF65, 0x0F003, 0x0F630,
                        0x0F776, 0x0F803, 0x0FC20, 0x0FD65, 0x0FE02, 0x10830,
                        0x10976, 0x10A03, 0x11030, 0x11176, 0x11203, 0x11840,
                        0x11976, 0x11A04, 0x11E30, 0x11F65, 0x12003);
            }
            return null;
        }

        // Each entry packs a relative offset followed by the replacement byte.
        private static byte[] Patch(byte[] data, int pos, params int[] edits)
        {
            var result = (byte[])data.Clone();
            foreach (int edit in edits) result[pos + (edit >> 8)] = (byte)(edit & 255);
            return result;
        }
    }
}
