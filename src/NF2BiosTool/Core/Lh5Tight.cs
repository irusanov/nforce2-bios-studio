using System;
using System.Collections.Generic;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// Slower, tighter -lh5- packing for images that are nearly full. The output is an ordinary -lh5- stream, only the choice of
    /// matches and block boundaries differs from Encode: the cheapest parse for the block's own code lengths is searched
    /// repeatedly, and the blocks are split where that saves more than another set of tables costs.
    /// </summary>
    public static partial class Lh5
    {
        private const int SPLIT_STEP = 512;          // tokens between possible block boundaries
        private const int MAX_BLOCK_STEPS = 48;
        private const int ROUNDS = 3;                // split + parse
        private const int PARSES = 8;                // parses per block and round

        // Building and checking an image packs the same modules several times, and one takes up to some seconds
        private const int REMEMBERED = 48;
        private static readonly Dictionary<string, byte[]> packedBefore = new Dictionary<string, byte[]>();
        private static readonly Queue<string> packedOrder = new Queue<string>();

        /// <summary>The smaller one of the tight packing and Encode. Data packed before comes from memory.</summary>
        public static byte[] EncodeTight(byte[] data)
        {
            string key;
            using (var sha = System.Security.Cryptography.SHA256.Create()) key = data.Length + " " + Convert.ToBase64String(sha.ComputeHash(data));
            byte[] known;
            lock (packedBefore) if (packedBefore.TryGetValue(key, out known)) return (byte[])known.Clone();
            byte[] packed = PackTight(data);
            lock (packedBefore)
            {
                if (!packedBefore.ContainsKey(key))
                {
                    packedBefore.Add(key, (byte[])packed.Clone());
                    packedOrder.Enqueue(key);
                    if (packedOrder.Count > REMEMBERED) packedBefore.Remove(packedOrder.Dequeue());
                }
            }
            return packed;
        }

        private static byte[] PackTight(byte[] data)
        {
            byte[] best = Encode(data);
            if (data.Length < THRESHOLD) return best;

            var matches = new MatchTable(data);
            var cost = new Costs();
            var tokens = Parse(data, matches, 0, data.Length, cost);
            for (int i = 1; i < PARSES; i++)
            {
                cost = new Costs(tokens, 0, tokens.Count);
                tokens = Parse(data, matches, 0, data.Length, cost);
            }

            for (int round = 0; round < ROUNDS; round++)
            {
                var bw = new BitWriter(best.Length + 64);
                var next = new List<Token>(tokens.Count);
                int first = 0, position = 0;
                foreach (int count in Split(tokens))
                {
                    var block = tokens.GetRange(first, count);
                    first += count;
                    int end = position;
                    foreach (var t in block) end += TokenLength(t);
                    block = Improve(data, matches, position, end, block);
                    position = end;
                    SendBlock(bw, block);
                    next.AddRange(block);
                }
                byte[] packed = bw.Finish();
                if (packed.Length < best.Length) best = packed;
                tokens = next;
            }
            return best;
        }

        private static int TokenLength(Token t) { return t.C < 256 ? 1 : t.C - 256 + THRESHOLD; }

        /// <summary>Extra distance bits after the P code.</summary>
        private static int ExtraBits(int pCode) { return pCode > 1 ? pCode - 1 : 0; }

        /// <summary>For every position and distance code, the longest match and its distance, if closer ones aren't as long.</summary>
        private sealed class MatchTable
        {
            public readonly short[] Length;
            public readonly short[] Dist;

            public MatchTable(byte[] data)
            {
                Length = new short[data.Length * NP];
                Dist = new short[data.Length * NP];
                var head = new int[HASH_SIZE];
                for (int i = 0; i < HASH_SIZE; i++) head[i] = -1;
                var prev = new int[data.Length];

                for (int pos = 0; pos + THRESHOLD <= data.Length; pos++)
                {
                    int maxLen = Math.Min(MAXMATCH, data.Length - pos);
                    int hash = Hash(data, pos), row = pos * NP, longest = THRESHOLD - 1;
                    for (int cand = head[hash]; cand >= 0 && pos - cand < DICSIZ; cand = prev[cand])
                    {
                        if (data[cand + longest] != data[pos + longest]) continue;
                        int l = 0;
                        while (l < maxLen && data[cand + l] == data[pos + l]) l++;
                        if (l <= longest) continue;
                        longest = l;
                        int dist = pos - cand - 1, at = row + PCode(dist);
                        Length[at] = (short)l;
                        Dist[at] = (short)dist;
                        if (l == maxLen) break;
                    }
                    prev[pos] = head[hash];
                    head[hash] = pos;
                }
            }
        }

        /// <summary>Estimated bits per C and P symbol.</summary>
        private sealed class Costs
        {
            public readonly double[] C = new double[NC];
            public readonly double[] P = new double[NP];

            public Costs()
            {
                for (int i = 0; i < NC; i++) C[i] = i < 256 ? 8 : 9;
                for (int i = 0; i < NP; i++) P[i] = 4;
            }

            public Costs(List<Token> tokens, int first, int count)
            {
                var c = new int[NC];
                var p = new int[NP];
                Count(tokens, first, count, c, p);
                Fill(c, C);
                Fill(p, P);
            }

            private static void Fill(int[] freq, double[] bits)
            {
                double total = 0;
                foreach (int f in freq) total += f;
                for (int i = 0; i < freq.Length; i++)
                {
                    // A symbol the last parse didn't use would also cost a table entry
                    double b = freq[i] > 0 ? Math.Log(total / freq[i], 2) : Math.Log(total + 1, 2) + 2;
                    bits[i] = Math.Min(MAXBITS, b);
                }
            }
        }

        private static void Count(List<Token> tokens, int first, int count, int[] c, int[] p)
        {
            for (int i = first; i < first + count; i++)
            {
                c[tokens[i].C]++;
                if (tokens[i].C >= 256) p[PCode(tokens[i].Dist)]++;
            }
        }

        /// <summary>The cheapest tokens for data[from, to) at these costs.</summary>
        private static List<Token> Parse(byte[] data, MatchTable matches, int from, int to, Costs cost)
        {
            var best = new double[to - from + 1];
            var choice = new Token[to - from];
            for (int pos = to - 1; pos >= from; pos--)
            {
                double b = cost.C[data[pos]] + best[pos + 1 - from];
                var t = new Token { C = data[pos] };
                int row = pos * NP, limit = to - pos;
                for (int p = 0; p < NP; p++)
                {
                    int length = Math.Min(matches.Length[row + p], limit);
                    if (length < THRESHOLD) continue;
                    double pBits = cost.P[p] + ExtraBits(p);
                    for (int l = length; l >= THRESHOLD; l--)
                    {
                        double m = pBits + cost.C[l + 256 - THRESHOLD] + best[pos + l - from];
                        if (m >= b) continue;
                        b = m;
                        t.C = l + 256 - THRESHOLD;
                        t.Dist = matches.Dist[row + p];
                    }
                }
                best[pos - from] = b;
                choice[pos - from] = t;
            }

            var tokens = new List<Token>();
            for (int i = 0; i < choice.Length; i += TokenLength(choice[i])) tokens.Add(choice[i]);
            return tokens;
        }

        /// <summary>Parses a block again with its own costs and keeps the smallest result.</summary>
        private static List<Token> Improve(byte[] data, MatchTable matches, int from, int to, List<Token> tokens)
        {
            var best = tokens;
            int bestBits = BlockBits(tokens);
            for (int i = 0; i < PARSES; i++)
            {
                tokens = Parse(data, matches, from, to, new Costs(tokens, 0, tokens.Count));
                if (tokens.Count > 0xFFFF) break;
                int bits = BlockBits(tokens);
                if (bits < bestBits) { best = tokens; bestBits = bits; }
            }
            return best;
        }

        private static int BlockBits(List<Token> tokens)
        {
            var c = new int[NC];
            var p = new int[NP];
            Count(tokens, 0, tokens.Count, c, p);
            return BlockBits(c, p);
        }

        /// <summary>Exact size of a block with these symbol counts.</summary>
        private static int BlockBits(int[] c, int[] p)
        {
            var bw = new BitWriter(512);
            byte[] cLen, pLen;
            int[] cCode, pCode;
            SendTables(bw, c, p, out cLen, out cCode, out pLen, out pCode);
            int bits = 16 + bw.Bits;
            for (int i = 0; i < NC; i++) bits += c[i] * cLen[i];
            for (int i = 0; i < NP; i++) bits += p[i] * (pLen[i] + ExtraBits(i));
            return bits;
        }

        /// <summary>Token counts of the blocks that give the smallest total.</summary>
        private static List<int> Split(List<Token> tokens)
        {
            int steps = (tokens.Count + SPLIT_STEP - 1) / SPLIT_STEP;
            var best = new int[steps + 1];
            var start = new int[steps + 1];
            for (int i = 1; i <= steps; i++) best[i] = int.MaxValue;
            for (int i = 0; i < steps; i++)
            {
                var c = new int[NC];
                var p = new int[NP];
                for (int j = i + 1; j <= steps && j - i <= MAX_BLOCK_STEPS; j++)
                {
                    int first = (j - 1) * SPLIT_STEP;
                    Count(tokens, first, Math.Min(SPLIT_STEP, tokens.Count - first), c, p);
                    int bits = best[i] + BlockBits(c, p);
                    if (bits < best[j]) { best[j] = bits; start[j] = i; }
                }
            }
            var counts = new List<int>();
            for (int j = steps; j > 0; j = start[j])
                counts.Insert(0, Math.Min(j * SPLIT_STEP, tokens.Count) - start[j] * SPLIT_STEP);
            return counts;
        }
    }
}
