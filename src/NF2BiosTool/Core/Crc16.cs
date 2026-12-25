namespace NF2BiosTool.Core
{
    /// <summary>CRC-16 as used in LHA headers (polynomial 0xA001, reflected, initial value 0).</summary>
    public static class Crc16
    {
        private static readonly ushort[] Table = BuildTable();

        private static ushort[] BuildTable()
        {
            var table = new ushort[256];
            for (int i = 0; i < 256; i++)
            {
                int r = i;
                for (int j = 0; j < 8; j++)
                    r = (r & 1) != 0 ? (r >> 1) ^ 0xA001 : r >> 1;
                table[i] = (ushort)r;
            }
            return table;
        }

        public static ushort Compute(byte[] data)
        {
            return Compute(data, 0, data.Length);
        }

        public static ushort Compute(byte[] data, int offset, int length)
        {
            int crc = 0;
            for (int i = offset; i < offset + length; i++)
                crc = Table[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
            return (ushort)crc;
        }
    }
}
