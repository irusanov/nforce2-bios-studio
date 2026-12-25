using System;
using System.Collections.Generic;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// LHA -lh5- codec (8 KB window, static Huffman blocks), compatible with the
    /// Award BIOS decompression block and with LHA/cbrom output.
    /// Based on the public domain ar002 algorithm by Haruhiko Okumura.
    /// </summary>
    public static partial class Lh5
    {
        private const int DICBIT = 13;
        private const int DICSIZ = 1 << DICBIT;
        private const int MAXMATCH = 256;
        private const int THRESHOLD = 3;
        private const int NC = 255 + MAXMATCH + 2 - THRESHOLD; // 510
        private const int CBIT = 9;
        private const int NP = DICBIT + 1;                    // 14
        private const int NT = 16 + 3;                        // 19
        private const int PBIT = 4;
        private const int TBIT = 5;
        private const int NPT = NT;                           // max(NT, NP)
        private const int MAXBITS = 16;

        #region Decoder

        private sealed class Decoder
        {
            private readonly byte[] src;
            private int srcPos;
            private readonly int srcEnd;

            private int bitbuf;
            private int subbitbuf;
            private int bitcount;

            private int blocksize;

            private readonly byte[] cLen = new byte[NC];
            private readonly byte[] ptLen = new byte[NPT];
            private readonly ushort[] cTable = new ushort[4096];
            private readonly ushort[] ptTable = new ushort[256];
            private readonly ushort[] left = new ushort[2 * NC - 1];
            private readonly ushort[] right = new ushort[2 * NC - 1];

            private long remainingBits;

            public Decoder(byte[] src, int offset, int length)
            {
                if (offset < 0 || length < 0 || offset > src.Length - length)
                    throw new ArgumentOutOfRangeException(nameof(length));
                this.src = src;
                srcPos = offset;
                srcEnd = offset + length;
                // The initial 16-bit lookahead may extend beyond the last byte.
                // Only bits actually consumed by the decoder must exist.
                remainingBits = 16 + 8L * length;
                FillBuf(16);
            }

            private void FillBuf(int n)
            {
                remainingBits -= n;
                if (remainingBits < 0) throw new InvalidOperationException("LH5: truncated input");
                bitbuf = (bitbuf << n) & 0xFFFF;
                while (n > bitcount)
                {
                    n -= bitcount;
                    bitbuf |= (subbitbuf << n) & 0xFFFF;
                    subbitbuf = srcPos < srcEnd ? src[srcPos++] : 0;
                    bitcount = 8;
                }
                bitcount -= n;
                bitbuf |= subbitbuf >> bitcount;
                bitbuf &= 0xFFFF;
            }

            private int GetBits(int n)
            {
                if (n == 0) return 0;
                int x = bitbuf >> (16 - n);
                FillBuf(n);
                return x;
            }

            private void MakeTable(int nchar, byte[] bitlen, int tablebits, ushort[] table)
            {
                int[] count = new int[17];
                int[] weight = new int[17];
                int[] start = new int[18];

                for (int i = 0; i < nchar; i++)
                {
                    if (bitlen[i] > 16) throw new InvalidOperationException("LH5: bad code length");
                    count[bitlen[i]]++;
                }

                start[1] = 0;
                for (int i = 1; i <= 16; i++)
                    start[i + 1] = start[i] + (count[i] << (16 - i));

                if ((start[17] & 0xFFFF) != 0)
                    throw new InvalidOperationException("LH5: bad Huffman table");

                int jutbits = 16 - tablebits;
                for (int i = 1; i <= tablebits; i++)
                {
                    start[i] >>= jutbits;
                    weight[i] = 1 << (tablebits - i);
                }
                for (int i = tablebits + 1; i <= 16; i++)
                    weight[i] = 1 << (16 - i);

                int idx = (start[tablebits + 1] >> jutbits) & 0xFFFF;
                if (idx != 0)
                {
                    int k = 1 << tablebits;
                    while (idx != k) table[idx++] = 0;
                }

                int avail = nchar;
                int mask = 1 << (15 - tablebits);

                for (int ch = 0; ch < nchar; ch++)
                {
                    int len = bitlen[ch];
                    if (len == 0) continue;

                    int nextcode = start[len] + weight[len];

                    if (len <= tablebits)
                    {
                        if (nextcode > (1 << tablebits))
                            throw new InvalidOperationException("LH5: bad Huffman table");
                        for (int i = start[len]; i < nextcode; i++)
                            table[i] = (ushort)ch;
                    }
                    else
                    {
                        int k = start[len];
                        // p points into table / left / right
                        ushort[] parr = table;
                        int pidx = k >> jutbits;
                        int i = len - tablebits;

                        while (i != 0)
                        {
                            if (parr[pidx] == 0)
                            {
                                if (avail >= left.Length)
                                    throw new InvalidOperationException("LH5: Huffman tree overflow");
                                right[avail] = left[avail] = 0;
                                parr[pidx] = (ushort)avail++;
                            }

                            int node = parr[pidx];
                            if ((k & mask) != 0) { parr = right; pidx = node; }
                            else { parr = left; pidx = node; }

                            k <<= 1;
                            i--;
                        }

                        parr[pidx] = (ushort)ch;
                    }

                    start[len] = nextcode;
                }
            }

            private void ReadPtLen(int nn, int nbit, int iSpecial)
            {
                int n = GetBits(nbit);

                if (n == 0)
                {
                    int c = GetBits(nbit);
                    if (c >= nn) throw new InvalidOperationException("LH5: invalid constant PT symbol");
                    for (int i = 0; i < nn; i++) ptLen[i] = 0;
                    for (int i = 0; i < 256; i++) ptTable[i] = (ushort)c;
                    return;
                }

                if (n > nn) throw new InvalidOperationException("LH5: bad pt length count");

                int idx = 0;
                while (idx < n)
                {
                    int c = bitbuf >> 13;
                    if (c == 7)
                    {
                        int mask = 1 << 12;
                        while ((mask & bitbuf) != 0)
                        {
                            mask >>= 1;
                            c++;
                            if (c > 16) throw new InvalidOperationException("LH5: bad pt length");
                        }
                    }
                    FillBuf(c < 7 ? 3 : c - 3);
                    ptLen[idx++] = (byte)c;

                    if (idx == iSpecial)
                    {
                        int z = GetBits(2);
                        while (--z >= 0 && idx < nn) ptLen[idx++] = 0;
                    }
                }

                while (idx < nn) ptLen[idx++] = 0;
                MakeTable(nn, ptLen, 8, ptTable);
            }

            private void ReadCLen()
            {
                int n = GetBits(CBIT);

                if (n == 0)
                {
                    int c = GetBits(CBIT);
                    if (c >= NC) throw new InvalidOperationException("LH5: invalid constant C symbol");
                    for (int i = 0; i < NC; i++) cLen[i] = 0;
                    for (int i = 0; i < 4096; i++) cTable[i] = (ushort)c;
                    return;
                }

                if (n > NC) throw new InvalidOperationException("LH5: bad c length count");

                int idx = 0;
                while (idx < n)
                {
                    int c = ptTable[bitbuf >> 8];
                    if (c >= NT)
                    {
                        int mask = 1 << 7;
                        do
                        {
                            c = (bitbuf & mask) != 0 ? right[c] : left[c];
                            mask >>= 1;
                        } while (c >= NT);
                    }
                    FillBuf(ptLen[c]);

                    if (c <= 2)
                    {
                        if (c == 0) c = 1;
                        else if (c == 1) c = GetBits(4) + 3;
                        else c = GetBits(CBIT) + 20;

                        while (--c >= 0)
                        {
                            if (idx >= NC) throw new InvalidOperationException("LH5: c length overflow");
                            cLen[idx++] = 0;
                        }
                    }
                    else
                    {
                        cLen[idx++] = (byte)(c - 2);
                    }
                }

                while (idx < NC) cLen[idx++] = 0;
                MakeTable(NC, cLen, 12, cTable);
            }

            private int DecodeC()
            {
                if (blocksize == 0)
                {
                    blocksize = GetBits(16);
                    if (blocksize == 0) throw new InvalidOperationException("LH5: empty block");
                    ReadPtLen(NT, TBIT, 3);
                    ReadCLen();
                    ReadPtLen(NP, PBIT, -1);
                }
                blocksize--;

                int j = cTable[bitbuf >> 4];
                if (j >= NC)
                {
                    int mask = 1 << 3;
                    do
                    {
                        j = (bitbuf & mask) != 0 ? right[j] : left[j];
                        mask >>= 1;
                    } while (j >= NC);
                }
                FillBuf(cLen[j]);
                return j;
            }

            private int DecodeP()
            {
                int j = ptTable[bitbuf >> 8];
                if (j >= NP)
                {
                    int mask = 1 << 7;
                    do
                    {
                        j = (bitbuf & mask) != 0 ? right[j] : left[j];
                        mask >>= 1;
                    } while (j >= NP);
                }
                FillBuf(ptLen[j]);
                if (j != 0) j = (1 << (j - 1)) + GetBits(j - 1);
                return j;
            }

            public byte[] Decode(int origSize)
            {
                byte[] output = new byte[origSize];
                int r = 0;

                while (r < origSize)
                {
                    int c = DecodeC();
                    if (c <= 255)
                    {
                        output[r++] = (byte)c;
                    }
                    else
                    {
                        int len = c - (256 - THRESHOLD);
                        int pos = r - DecodeP() - 1;
                        if (pos < 0) throw new InvalidOperationException("LH5: match before start of data");
                        while (len-- > 0 && r < origSize)
                            output[r++] = output[pos++];
                    }
                }

                return output;
            }
        }

        public static byte[] Decode(byte[] src, int offset, int length, int origSize)
        {
            return new Decoder(src, offset, length).Decode(origSize);
        }

        public static byte[] Decode(byte[] src, int origSize)
        {
            return Decode(src, 0, src.Length, origSize);
        }

        #endregion

        #region Encoder

        private sealed class BitWriter
        {
            private readonly List<byte> output;
            private int acc;
            private int count;

            public BitWriter(int capacity)
            {
                output = new List<byte>(capacity);
            }

            public void Put(int n, int x)
            {
                for (int i = n - 1; i >= 0; i--)
                {
                    acc = (acc << 1) | ((x >> i) & 1);
                    if (++count == 8)
                    {
                        output.Add((byte)acc);
                        acc = 0;
                        count = 0;
                    }
                }
            }

            public int Bits { get { return output.Count * 8 + count; } }

            public byte[] Finish()
            {
                if (count > 0)
                {
                    output.Add((byte)(acc << (8 - count)));
                    acc = 0;
                    count = 0;
                }
                return output.ToArray();
            }
        }

        private struct Token
        {
            public int C;      // 0..255 literal, 256..509 match length code
            public int Dist;   // distance - 1 for matches
        }

        /// <summary>Huffman code lengths limited to MAXBITS. Returns the number of used symbols.</summary>
        private static int MakeLengths(int[] freqIn, byte[] len)
        {
            int n = freqIn.Length;
            Array.Clear(len, 0, len.Length);

            int used = 0;
            for (int i = 0; i < n; i++)
            {
                if (freqIn[i] > 0) used++;
            }
            if (used == 0) return 0;
            if (used == 1) return 1; // caller handles single symbol (length 0)

            long[] freq = new long[n];
            for (int i = 0; i < n; i++) freq[i] = freqIn[i];

            while (true)
            {
                // Build the Huffman tree from two queues: the leaves by (weight, symbol), and the inner nodes, which come out
                // in order of weight already. On equal weights the leaf goes first.
                int maxNodes = 2 * n;
                long[] w = new long[maxNodes];
                int[] parent = new int[maxNodes];
                var leafWeights = new long[used];
                var leaves = new int[used];
                for (int i = 0, k = 0; i < n; i++)
                {
                    if (freq[i] == 0) continue;
                    w[i] = freq[i];
                    leafWeights[k] = freq[i] * n + i;
                    leaves[k++] = i;
                }
                Array.Sort(leafWeights, leaves);

                int leaf = 0, inner = n, next = n;
                for (int merges = used - 1; merges > 0; merges--)
                {
                    for (int side = 0; side < 2; side++)
                    {
                        int node = leaf < used && (inner >= next || w[leaves[leaf]] <= w[inner]) ? leaves[leaf++] : inner++;
                        w[next] += w[node];
                        parent[node] = next;
                    }
                    next++;
                }

                int root = next - 1;
                int maxLen = 0;
                for (int i = 0; i < n; i++)
                {
                    if (freq[i] == 0) continue;
                    int l = 0;
                    for (int p = i; p != root; p = parent[p]) l++;
                    len[i] = (byte)Math.Min(l, 255);
                    if (l > maxLen) maxLen = l;
                }

                if (maxLen <= MAXBITS) return used;

                // Flatten the distribution and retry
                for (int i = 0; i < n; i++)
                {
                    if (freq[i] > 0) freq[i] = (freq[i] + 1) / 2;
                }
            }
        }

        /// <summary>Canonical codes matching the decoder's make_table assignment.</summary>
        private static int[] MakeCodes(byte[] len, int n)
        {
            int[] count = new int[18];
            for (int i = 0; i < n; i++) count[len[i]]++;
            count[0] = 0;

            int[] start = new int[18];
            start[1] = 0;
            for (int i = 1; i <= 16; i++) start[i + 1] = start[i] + (count[i] << (16 - i));

            int[] nextCode = new int[17];
            for (int i = 1; i <= 16; i++) nextCode[i] = start[i] >> (16 - i);

            int[] code = new int[n];
            for (int i = 0; i < n; i++)
            {
                if (len[i] != 0) code[i] = nextCode[len[i]]++;
            }
            return code;
        }

        private static int PCode(int dist)
        {
            // dist = distance - 1 (0..8191). Category = bit length of dist.
            int c = 0;
            while (dist != 0) { c++; dist >>= 1; }
            return c;
        }

        private static void WritePtLen(BitWriter bw, byte[] ptLen, int n, int nbit, int iSpecial)
        {
            while (n > 0 && ptLen[n - 1] == 0) n--;
            bw.Put(nbit, n);

            int i = 0;
            while (i < n)
            {
                int k = ptLen[i++];
                if (k <= 6) bw.Put(3, k);
                else bw.Put(k - 3, (1 << (k - 3)) - 2);

                if (i == iSpecial)
                {
                    while (i < 6 && ptLen[i] == 0) i++;
                    bw.Put(2, (i - 3) & 3);
                }
            }
        }

        private static void SendBlock(BitWriter bw, List<Token> tokens)
        {
            int[] cFreq = new int[NC];
            int[] pFreq = new int[NP];

            foreach (var t in tokens)
            {
                cFreq[t.C]++;
                if (t.C >= 256) pFreq[PCode(t.Dist)]++;
            }

            bw.Put(16, tokens.Count);
            byte[] cLen, pLen;
            int[] cCode, pCode;
            SendTables(bw, cFreq, pFreq, out cLen, out cCode, out pLen, out pCode);

            foreach (var t in tokens)
            {
                bw.Put(cLen[t.C], cCode[t.C]);
                if (t.C >= 256)
                {
                    int pc = PCode(t.Dist);
                    bw.Put(pLen[pc], pCode[pc]);
                    if (pc > 1) bw.Put(pc - 1, t.Dist & ((1 << (pc - 1)) - 1));
                }
            }
        }

        /// <summary>Writes the code tables of a block; a table with one symbol gets length 0.</summary>
        private static void SendTables(BitWriter bw, int[] cFreq, int[] pFreq, out byte[] cLen, out int[] cCode, out byte[] pLen, out int[] pCode)
        {
            cLen = new byte[NC];
            int cUsed = MakeLengths(cFreq, cLen);
            if (cUsed > 1)
            {
                cCode = MakeCodes(cLen, NC);

                // Code the c lengths with the T tree
                int[] tFreq = new int[NT];
                int n = NC;
                while (n > 0 && cLen[n - 1] == 0) n--;
                int i = 0;
                while (i < n)
                {
                    int k = cLen[i++];
                    if (k == 0)
                    {
                        int count = 1;
                        while (i < n && cLen[i] == 0) { i++; count++; }
                        if (count <= 2) tFreq[0] += count;
                        else if (count <= 18) tFreq[1]++;
                        else if (count == 19) { tFreq[0]++; tFreq[1]++; }
                        else tFreq[2]++;
                    }
                    else
                    {
                        tFreq[k + 2]++;
                    }
                }

                byte[] tLen = new byte[NPT];
                int tUsed = MakeLengths(tFreq, tLen);
                int[] tCode;

                if (tUsed > 1)
                {
                    tCode = MakeCodes(tLen, NT);
                    WritePtLen(bw, tLen, NT, TBIT, 3);
                }
                else
                {
                    int sym = Array.FindIndex(tFreq, f => f > 0);
                    bw.Put(TBIT, 0);
                    bw.Put(TBIT, sym);
                    tLen = new byte[NPT];
                    tCode = new int[NT];
                }

                // write_c_len
                bw.Put(CBIT, n);
                i = 0;
                while (i < n)
                {
                    int k = cLen[i++];
                    if (k == 0)
                    {
                        int count = 1;
                        while (i < n && cLen[i] == 0) { i++; count++; }
                        if (count <= 2)
                        {
                            for (int j = 0; j < count; j++) bw.Put(tLen[0], tCode[0]);
                        }
                        else if (count <= 18)
                        {
                            bw.Put(tLen[1], tCode[1]);
                            bw.Put(4, count - 3);
                        }
                        else if (count == 19)
                        {
                            bw.Put(tLen[0], tCode[0]);
                            bw.Put(tLen[1], tCode[1]);
                            bw.Put(4, 15);
                        }
                        else
                        {
                            bw.Put(tLen[2], tCode[2]);
                            bw.Put(CBIT, count - 20);
                        }
                    }
                    else
                    {
                        bw.Put(tLen[k + 2], tCode[k + 2]);
                    }
                }
            }
            else
            {
                int sym = Math.Max(0, Array.FindIndex(cFreq, f => f > 0));
                bw.Put(TBIT, 0);
                bw.Put(TBIT, 0);
                bw.Put(CBIT, 0);
                bw.Put(CBIT, sym);
                cLen = new byte[NC];
                cCode = new int[NC];
            }

            pLen = new byte[NPT];
            int pUsed = MakeLengths(pFreq, pLen);
            if (pUsed > 1)
            {
                pCode = MakeCodes(pLen, NP);
                WritePtLen(bw, pLen, NP, PBIT, -1);
            }
            else
            {
                int sym = Math.Max(0, Array.FindIndex(pFreq, f => f > 0));
                bw.Put(PBIT, 0);
                bw.Put(PBIT, sym);
                pLen = new byte[NPT];
                pCode = new int[NP];
            }
        }

        private const int HASH_BITS = 15;
        private const int HASH_SIZE = 1 << HASH_BITS;
        private const int MAX_CHAIN = 4096;
        private const int BLOCK_TOKENS = 0x4000;

        private static int Hash(byte[] d, int i)
        {
            return ((d[i] << 10) ^ (d[i + 1] << 5) ^ d[i + 2]) & (HASH_SIZE - 1);
        }

        private static void FindMatch(byte[] data, int pos, int[] head, int[] prev, out int bestLen, out int bestDist)
        {
            bestLen = 0;
            bestDist = 0;
            if (pos + THRESHOLD > data.Length) return;

            int maxLen = Math.Min(MAXMATCH, data.Length - pos);
            int cand = head[Hash(data, pos)];
            int chain = MAX_CHAIN;
            int minPos = pos - DICSIZ;

            while (cand >= 0 && cand > minPos - 1 && chain-- > 0)
            {
                if (cand < pos && pos - cand < DICSIZ && data[cand + bestLen] == data[pos + bestLen])
                {
                    int l = 0;
                    while (l < maxLen && data[cand + l] == data[pos + l]) l++;
                    if (l > bestLen)
                    {
                        bestLen = l;
                        bestDist = pos - cand - 1;
                        if (l == maxLen) break;
                    }
                }
                cand = prev[cand & (DICSIZ * 2 - 1)];
            }

            if (bestLen < THRESHOLD) bestLen = 0;
        }

        private static void Insert(byte[] data, int pos, int[] head, int[] prev)
        {
            if (pos + 2 >= data.Length) return;
            int h = Hash(data, pos);
            prev[pos & (DICSIZ * 2 - 1)] = head[h];
            head[h] = pos;
        }

        public static byte[] Encode(byte[] data)
        {
            var bw = new BitWriter(data.Length / 2 + 64);
            var tokens = new List<Token>(BLOCK_TOKENS);

            int[] head = new int[HASH_SIZE];
            for (int i = 0; i < HASH_SIZE; i++) head[i] = -1;
            int[] prev = new int[DICSIZ * 2];
            for (int i = 0; i < prev.Length; i++) prev[i] = -1;

            int pos = 0;
            while (pos < data.Length)
            {
                int len, dist;
                FindMatch(data, pos, head, prev, out len, out dist);

                if (len >= THRESHOLD && len < MAXMATCH && pos + 1 < data.Length)
                {
                    // One step lazy evaluation
                    Insert(data, pos, head, prev);
                    int len2, dist2;
                    FindMatch(data, pos + 1, head, prev, out len2, out dist2);
                    if (len2 > len + 1)
                    {
                        tokens.Add(new Token { C = data[pos] });
                        pos++;
                        len = len2;
                        dist = dist2;
                    }
                    else
                    {
                        // already inserted pos
                        tokens.Add(new Token { C = len + 256 - THRESHOLD, Dist = dist });
                        for (int k = 1; k < len; k++) Insert(data, pos + k, head, prev);
                        pos += len;
                        if (tokens.Count >= BLOCK_TOKENS) { SendBlock(bw, tokens); tokens.Clear(); }
                        continue;
                    }
                }

                if (len >= THRESHOLD)
                {
                    tokens.Add(new Token { C = len + 256 - THRESHOLD, Dist = dist });
                    for (int k = 0; k < len; k++) Insert(data, pos + k, head, prev);
                    pos += len;
                }
                else
                {
                    tokens.Add(new Token { C = data[pos] });
                    Insert(data, pos, head, prev);
                    pos++;
                }

                if (tokens.Count >= BLOCK_TOKENS)
                {
                    SendBlock(bw, tokens);
                    tokens.Clear();
                }
            }

            if (tokens.Count > 0) SendBlock(bw, tokens);
            return bw.Finish();
        }

        #endregion
    }
}
