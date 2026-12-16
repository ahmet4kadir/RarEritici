using System;
using System.IO;

namespace RarEritici
{
    /// <summary>
    /// Deflate64 çözücü (ZIP yöntem 9). Windows Gezgini büyük dosyaları bununla sıkıştırabilir,
    /// .NET'in DeflateStream sınıfı ise desteklemez. Deflate'ten farkı: 64 KB pencere, daha uzun tekrarlar.
    /// </summary>
    internal sealed class Inflate64
    {
        const int Window = 1 << 16, MaxMatch = 65538, Fast = 10, MaxBits = 15;

        static readonly int[] LenBase = { 3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 3 };
        static readonly int[] LenExtra = { 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 16 };
        static readonly int[] DistBase = new int[32], DistExtra = new int[32];
        static readonly int[] Order = { 16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15 };
        static readonly Huffman FixedLit, FixedDist;

        static Inflate64()
        {
            for (int i = 0, d = 1; i < 32; i++)
            {
                DistBase[i] = d;
                DistExtra[i] = i < 4 ? 0 : i / 2 - 1;
                d += 1 << DistExtra[i];
            }
            var lens = new byte[288];
            for (int i = 0; i < 288; i++) lens[i] = (byte)(i < 144 ? 8 : i < 256 ? 9 : i < 280 ? 7 : 8);
            FixedLit = new Huffman(lens, 0, 288);
            var dist = new byte[32];
            for (int i = 0; i < 32; i++) dist[i] = 5;
            FixedDist = new Huffman(dist, 0, 32);
        }

        sealed class Huffman
        {
            readonly int[] fast = new int[1 << Fast];       // simge << 4 | uzunluk
            readonly int[] count = new int[MaxBits + 1], symbols;

            public Huffman(byte[] lens, int off, int n)
            {
                for (int i = 0; i < n; i++) count[lens[off + i]]++;
                count[0] = 0;
                var first = new int[MaxBits + 2];
                var index = new int[MaxBits + 2];
                int code = 0, left = 1;
                for (int l = 1; l <= MaxBits; l++)
                {
                    left = (left << 1) - count[l];
                    if (left < 0) throw new InvalidDataException();
                    code = (code + count[l - 1]) << 1;
                    first[l] = code;
                    index[l + 1] = index[l] + count[l];
                }
                symbols = new int[n];
                for (int s = 0; s < n; s++)
                {
                    int l = lens[off + s];
                    if (l == 0) continue;
                    symbols[index[l]++] = s;
                    int c = first[l]++;
                    if (l > Fast) continue;
                    int rev = 0;
                    for (int b = 0; b < l; b++) rev |= ((c >> b) & 1) << (l - 1 - b);
                    for (; rev < 1 << Fast; rev += 1 << l) fast[rev] = s << 4 | l;
                }
            }

            public int Decode(Inflate64 z)
            {
                z.Need(MaxBits);
                int e = fast[(int)(z.bits & ((1 << Fast) - 1))];
                if (e != 0) { z.Drop(e & 15); return e >> 4; }
                int code = 0, start = 0, at = 0;
                for (int l = 1; l <= MaxBits; l++)
                {
                    code |= (int)(z.bits >> (l - 1)) & 1;
                    if (code - start < count[l]) { z.Drop(l); return symbols[at + code - start]; }
                    at += count[l];
                    start = (start + count[l]) << 1;
                    code <<= 1;
                }
                throw new InvalidDataException();
            }
        }

        readonly Stream input;
        readonly byte[] inBuf = new byte[1 << 16];
        readonly byte[] outBuf = new byte[Window + (1 << 20) + MaxMatch];
        Action<byte[], int, int> sink;
        ulong bits;
        int bitCount, inAt, inEnd, missing, at, sent;

        public Inflate64(Stream input) { this.input = input; }

        void Need(int n)
        {
            while (bitCount < n)
            {
                if (inAt == inEnd && missing == 0)
                {
                    inEnd = input.Read(inBuf, 0, inBuf.Length);
                    inAt = 0;
                }
                if (inAt == inEnd) missing++; // Son kodu çözebilmek için sıfır eklenir; gerçekten kullanılırsa Drop yakalar
                else bits |= (ulong)inBuf[inAt++] << bitCount;
                bitCount += 8;
            }
        }

        void Drop(int n)
        {
            bits >>= n;
            bitCount -= n;
            if (bitCount < missing * 8) throw new InvalidDataException();
        }

        int Bits(int n)
        {
            if (n == 0) return 0;
            Need(n);
            int v = (int)(bits & ((1UL << n) - 1));
            Drop(n);
            return v;
        }

        /// <summary>Yazılmamış veriyi iletir, son 64 KB'ı pencere olarak başa taşır.</summary>
        void Flush()
        {
            if (at > sent) sink(outBuf, sent, at - sent);
            int keep = Math.Min(at, Window);
            Buffer.BlockCopy(outBuf, at - keep, outBuf, 0, keep);
            at = sent = keep;
        }

        public void Run(Action<byte[], int, int> sink)
        {
            this.sink = sink;
            bool last;
            do
            {
                last = Bits(1) == 1;
                switch (Bits(2))
                {
                    case 0: Stored(); break;
                    case 1: Block(FixedLit, FixedDist); break;
                    case 2: Dynamic(); break;
                    default: throw new InvalidDataException();
                }
            } while (!last);
            Flush();
        }

        void Stored()
        {
            Drop(bitCount & 7);
            int len = Bits(16);
            if (len != (Bits(16) ^ 0xFFFF)) throw new InvalidDataException();
            if (at + len > outBuf.Length) Flush();
            while (len-- > 0) outBuf[at++] = (byte)Bits(8);
        }

        void Dynamic()
        {
            int lit = Bits(5) + 257, dist = Bits(5) + 1, n = Bits(4) + 4;
            var lens = new byte[320];
            for (int i = 0; i < n; i++) lens[Order[i]] = (byte)Bits(3);
            var h = new Huffman(lens, 0, 19);
            Array.Clear(lens, 0, lens.Length);
            for (int i = 0; i < lit + dist;)
            {
                int s = h.Decode(this);
                if (s < 16) { lens[i++] = (byte)s; continue; }
                if (s == 16 && i == 0) throw new InvalidDataException();
                byte v = s == 16 ? lens[i - 1] : (byte)0;
                int repeat = s == 16 ? 3 + Bits(2) : s == 17 ? 3 + Bits(3) : 11 + Bits(7);
                if (i + repeat > lit + dist) throw new InvalidDataException();
                while (repeat-- > 0) lens[i++] = v;
            }
            Block(new Huffman(lens, 0, lit), new Huffman(lens, lit, dist));
        }

        void Block(Huffman lit, Huffman dist)
        {
            while (true)
            {
                if (at + MaxMatch > outBuf.Length) Flush();
                int s = lit.Decode(this);
                if (s < 256) { outBuf[at++] = (byte)s; continue; }
                if (s == 256) return;
                s -= 257;
                if (s >= LenBase.Length) throw new InvalidDataException();
                int len = LenBase[s] + Bits(LenExtra[s]);
                int d = dist.Decode(this);
                int from = at - DistBase[d] - Bits(DistExtra[d]);
                if (from < 0) throw new InvalidDataException();
                while (len-- > 0) outBuf[at++] = outBuf[from++];
            }
        }
    }
}
