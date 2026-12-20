using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace DropWheel
{
    // Windows can read WebP but not write it, so this is a compact lossless
    // WebP (VP8L) encoder: subtract-green and predictor transforms, simple
    // run matching, and Huffman coding.
    static class WebP
    {
        const int BlockBits = 4; // predictor is chosen per 16x16 block
        static readonly int[] Modes = { 1, 2, 11, 12 }; // left, top, select, gradient

        class BitWriter
        {
            readonly MemoryStream stream = new MemoryStream();
            ulong buffer;
            int used;
            public void Put(int value, int bits)
            {
                buffer |= (ulong)(uint)value << used;
                used += bits;
                while (used >= 8) { stream.WriteByte((byte)buffer); buffer >>= 8; used -= 8; }
            }
            public byte[] Finish()
            {
                if (used > 0) stream.WriteByte((byte)buffer);
                used = 0;
                return stream.ToArray();
            }
        }

        public static byte[] EncodeLossless(byte[] bgra, int width, int height)
        {
            if (width < 1 || height < 1 || width > 16384 || height > 16384)
                throw new InvalidOperationException("WebP images can be at most 16384 pixels on a side.");

            int count = width * height;
            var pixels = new uint[count];
            bool alpha = false;
            for (int i = 0; i < count; i++)
            {
                uint b = bgra[i * 4], g = bgra[i * 4 + 1], r = bgra[i * 4 + 2], a = bgra[i * 4 + 3];
                if (a != 255) alpha = true;
                // subtract green
                r = (r - g) & 255;
                b = (b - g) & 255;
                pixels[i] = a << 24 | r << 16 | g << 8 | b;
            }

            int block = 1 << BlockBits;
            int tilesX = (width + block - 1) >> BlockBits, tilesY = (height + block - 1) >> BlockBits;
            var modeImage = new uint[tilesX * tilesY];
            var residual = new uint[count];
            Parallel.For(0, tilesY, ty =>
            {
                for (int tx = 0; tx < tilesX; tx++)
                {
                    int x1 = Math.Min(width, (tx + 1) * block), y1 = Math.Min(height, (ty + 1) * block);
                    int best = Modes[0];
                    long bestCost = long.MaxValue;
                    foreach (int mode in Modes)
                    {
                        long cost = 0;
                        for (int y = ty * block; y < y1; y++)
                            for (int x = tx * block; x < x1; x++)
                            {
                                uint d = Sub(pixels[y * width + x], Predict(pixels, width, x, y, mode));
                                for (int s = 0; s < 32; s += 8)
                                {
                                    int v = (int)(d >> s) & 255;
                                    cost += v < 128 ? v : 256 - v;
                                }
                            }
                        if (cost < bestCost) { bestCost = cost; best = mode; }
                    }
                    modeImage[ty * tilesX + tx] = 0xff000000u | (uint)(best << 8);
                    for (int y = ty * block; y < y1; y++)
                        for (int x = tx * block; x < x1; x++)
                            residual[y * width + x] = Sub(pixels[y * width + x], Predict(pixels, width, x, y, best));
                }
            });

            var w = new BitWriter();
            w.Put(0x2f, 8);
            w.Put(width - 1, 14);
            w.Put(height - 1, 14);
            w.Put(alpha ? 1 : 0, 1);
            w.Put(0, 3);
            w.Put(1, 1); w.Put(2, 2);                    // transform: subtract green
            w.Put(1, 1); w.Put(0, 2);                    // transform: predictor
            w.Put(BlockBits - 2, 3);
            WriteImageData(w, modeImage, tilesX, false);
            w.Put(0, 1);                                 // no more transforms
            WriteImageData(w, residual, width, true);
            byte[] data = w.Finish();

            int pad = data.Length & 1;
            var file = new MemoryStream();
            var o = new BinaryWriter(file);
            o.Write(new[] { 'R', 'I', 'F', 'F' });
            o.Write(12 + data.Length + pad);
            o.Write(new[] { 'W', 'E', 'B', 'P', 'V', 'P', '8', 'L' });
            o.Write(data.Length);
            o.Write(data);
            if (pad == 1) o.Write((byte)0);
            o.Flush();
            return file.ToArray();
        }

        static uint Predict(uint[] p, int width, int x, int y, int mode)
        {
            int i = y * width + x;
            if (y == 0) return x == 0 ? 0xff000000u : p[i - 1];
            if (x == 0) return p[i - width];
            uint left = p[i - 1], top = p[i - width], corner = p[i - width - 1];
            if (mode == 1) return left;
            if (mode == 2) return top;
            if (mode == 11)
            {
                int toLeft = 0, toTop = 0;
                for (int s = 0; s < 32; s += 8)
                {
                    int l = (int)(left >> s) & 255, t = (int)(top >> s) & 255, c = (int)(corner >> s) & 255;
                    toLeft += Math.Abs(t - c);
                    toTop += Math.Abs(l - c);
                }
                return toLeft < toTop ? left : top;
            }
            uint result = 0;
            for (int s = 0; s < 32; s += 8)
            {
                int v = ((int)(left >> s) & 255) + ((int)(top >> s) & 255) - ((int)(corner >> s) & 255);
                result |= (uint)(v < 0 ? 0 : v > 255 ? 255 : v) << s;
            }
            return result;
        }

        static uint Sub(uint a, uint b)
        {
            uint ag = 0x00ff00ffu + (a & 0xff00ff00u) - (b & 0xff00ff00u);
            uint rb = 0xff00ff00u + (a & 0x00ff00ffu) - (b & 0x00ff00ffu);
            return (ag & 0xff00ff00u) | (rb & 0x00ff00ffu);
        }

        struct Token
        {
            public uint Pixel;
            public int Length; // 0 = a single pixel
            public int Code;   // 1 = copy from the row above, 2 = copy previous pixel
        }

        static void Prefix(int value, out int symbol, out int extraBits, out int extra)
        {
            if (value <= 4) { symbol = value - 1; extraBits = 0; extra = 0; return; }
            int d = value - 1, high = 0;
            while ((d >> (high + 1)) != 0) high++;
            extraBits = high - 1;
            symbol = 2 * high + ((d >> extraBits) & 1);
            extra = d & ((1 << extraBits) - 1);
        }

        static void WriteImageData(BitWriter w, uint[] pixels, int width, bool main)
        {
            var tokens = new List<Token>();
            for (int i = 0; i < pixels.Length; )
            {
                int run = 0, above = 0;
                if (i >= 1) while (run < 4096 && i + run < pixels.Length && pixels[i + run] == pixels[i + run - 1]) run++;
                if (i >= width) while (above < 4096 && i + above < pixels.Length && pixels[i + above] == pixels[i + above - width]) above++;
                int length = Math.Max(run, above);
                if (length >= 3)
                {
                    tokens.Add(new Token { Length = length, Code = run >= above ? 2 : 1 });
                    i += length;
                }
                else tokens.Add(new Token { Pixel = pixels[i++] });
            }

            var freq = new[] { new int[280], new int[256], new int[256], new int[256], new int[40] };
            foreach (Token t in tokens)
            {
                if (t.Length == 0)
                {
                    freq[0][(t.Pixel >> 8) & 255]++;
                    freq[1][(t.Pixel >> 16) & 255]++;
                    freq[2][t.Pixel & 255]++;
                    freq[3][t.Pixel >> 24]++;
                }
                else
                {
                    int symbol, bits, extra;
                    Prefix(t.Length, out symbol, out bits, out extra);
                    freq[0][256 + symbol]++;
                    freq[4][t.Code - 1]++;
                }
            }

            w.Put(0, 1);                 // no colour cache
            if (main) w.Put(0, 1);       // one set of Huffman codes
            var lengths = new int[5][];
            var codes = new int[5][];
            for (int k = 0; k < 5; k++) WriteCode(w, freq[k], out lengths[k], out codes[k]);

            foreach (Token t in tokens)
            {
                if (t.Length == 0)
                {
                    int g = (int)(t.Pixel >> 8) & 255, r = (int)(t.Pixel >> 16) & 255, b = (int)t.Pixel & 255, a = (int)(t.Pixel >> 24);
                    w.Put(codes[0][g], lengths[0][g]);
                    w.Put(codes[1][r], lengths[1][r]);
                    w.Put(codes[2][b], lengths[2][b]);
                    w.Put(codes[3][a], lengths[3][a]);
                }
                else
                {
                    int symbol, bits, extra;
                    Prefix(t.Length, out symbol, out bits, out extra);
                    w.Put(codes[0][256 + symbol], lengths[0][256 + symbol]);
                    w.Put(extra, bits);
                    int d = t.Code - 1; // distance codes 1 and 2 have no extra bits
                    w.Put(codes[4][d], lengths[4][d]);
                }
            }
        }

        static void WriteCode(BitWriter w, int[] freq, out int[] lengths, out int[] codes)
        {
            var used = new List<int>();
            for (int i = 0; i < freq.Length; i++) if (freq[i] > 0) used.Add(i);

            if (used.Count <= 1 && (used.Count == 0 || used[0] < 256))
            {
                int symbol = used.Count == 0 ? 0 : used[0];
                w.Put(1, 1); w.Put(0, 1); w.Put(1, 1); w.Put(symbol, 8);
                lengths = new int[freq.Length]; // a lone symbol costs no bits
                codes = new int[freq.Length];
                return;
            }

            lengths = Lengths(freq, 15);
            codes = Canonical(lengths);

            var lengthFreq = new int[19];
            foreach (int l in lengths) lengthFreq[l]++;
            int[] codeLengths = Lengths(lengthFreq, 7);
            int[] codeCodes = Canonical(codeLengths);
            int[] order = { 17, 18, 0, 1, 2, 3, 4, 5, 16, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15 };

            w.Put(0, 1);
            w.Put(19 - 4, 4);
            foreach (int s in order) w.Put(codeLengths[s], 3);
            w.Put(0, 1); // lengths for the whole alphabet follow
            foreach (int l in lengths) w.Put(codeCodes[l], codeLengths[l]);
        }

        // Huffman code lengths, flattened until they fit the limit.
        static int[] Lengths(int[] freq, int limit)
        {
            var f = (int[])freq.Clone();
            int present = 0;
            foreach (int v in f) if (v > 0) present++;
            for (int i = 0; present < 2; i++) if (f[i] == 0) { f[i] = 1; present++; }

            while (true)
            {
                var parent = new List<int>();
                var heap = new SortedSet<Tuple<long, int>>();
                var leaf = new int[f.Length];
                for (int i = 0; i < f.Length; i++)
                {
                    leaf[i] = -1;
                    if (f[i] == 0) continue;
                    leaf[i] = parent.Count;
                    heap.Add(Tuple.Create((long)f[i], parent.Count));
                    parent.Add(-1);
                }
                while (heap.Count > 1)
                {
                    var a = heap.Min; heap.Remove(a);
                    var b = heap.Min; heap.Remove(b);
                    int node = parent.Count;
                    parent.Add(-1);
                    parent[a.Item2] = node;
                    parent[b.Item2] = node;
                    heap.Add(Tuple.Create(a.Item1 + b.Item1, node));
                }
                var result = new int[f.Length];
                int deepest = 0;
                for (int i = 0; i < f.Length; i++)
                {
                    if (leaf[i] < 0) continue;
                    for (int n = leaf[i]; parent[n] >= 0; n = parent[n]) result[i]++;
                    deepest = Math.Max(deepest, result[i]);
                }
                if (deepest <= limit) return result;
                for (int i = 0; i < f.Length; i++) if (f[i] > 0) f[i] = (f[i] + 1) / 2;
            }
        }

        // Canonical codes, bit-reversed because the stream is least significant bit first.
        static int[] Canonical(int[] lengths)
        {
            var perLength = new int[16];
            foreach (int l in lengths) if (l > 0) perLength[l]++;
            var next = new int[16];
            for (int l = 1, code = 0; l < 16; l++) { code = (code + perLength[l - 1]) << 1; next[l] = code; }
            var codes = new int[lengths.Length];
            for (int i = 0; i < lengths.Length; i++)
            {
                if (lengths[i] == 0) continue;
                int c = next[lengths[i]]++, r = 0;
                for (int b = 0; b < lengths[i]; b++) r |= ((c >> b) & 1) << (lengths[i] - 1 - b);
                codes[i] = r;
            }
            return codes;
        }
    }
}
