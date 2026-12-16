using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace RarEritici
{
    /// <summary>Eski ZIP şifrelemesi (ZipCrypto).</summary>
    internal sealed class ZipCryptoStream : ForwardStream
    {
        readonly Stream inner;
        uint k0 = 0x12345678, k1 = 0x23456789, k2 = 0x34567890;

        ZipCryptoStream(Stream inner, byte[] password)
        {
            this.inner = inner;
            foreach (byte b in password) Update(b);
        }

        /// <summary>Parola yanlışsa null döner. Denetim tek bayttır; 256'da bir yanlış parola sağlama hatasına kadar fark edilmez.</summary>
        public static Stream Open(Stream packed, ZipEntry z, string password)
        {
            var header = new byte[12];
            if (ZipIndex.ReadFully(packed, header, 0, 12) != 12) throw new InvalidDataException();
            foreach (var candidate in Candidates(password))
            {
                var s = new ZipCryptoStream(packed, candidate);
                var h = (byte[])header.Clone();
                s.Decrypt(h, 0, 12);
                if (h[11] == (byte)(z.Crc >> 24) || h[11] == z.TimeCheck) return s;
            }
            return null;
        }

        /// <summary>ZIP, parolanın hangi kodlamayla yazıldığını söylemez; Türkçe harfler için olası olanlar denenir.</summary>
        internal static IEnumerable<byte[]> Candidates(string password)
        {
            var text = CultureInfo.CurrentCulture.TextInfo;
            return new[] { Encoding.UTF8, Encoding.GetEncoding(text.OEMCodePage), Encoding.GetEncoding(text.ANSICodePage) }
                .Select(e => e.GetBytes(password)).GroupBy(Convert.ToBase64String).Select(g => g.First());
        }

        void Update(byte plain)
        {
            k0 = Crc32.Step(k0, plain);
            k1 = (k1 + (k0 & 0xFF)) * 134775813 + 1;
            k2 = Crc32.Step(k2, (byte)(k1 >> 24));
        }

        void Decrypt(byte[] b, int off, int count)
        {
            for (int i = off; i < off + count; i++)
            {
                uint t = (k2 | 2) & 0xFFFF;
                b[i] ^= (byte)((t * (t ^ 1)) >> 8);
                Update(b[i]);
            }
        }

        public override int Read(byte[] b, int off, int count)
        {
            int n = inner.Read(b, off, count);
            Decrypt(b, off, n);
            return n;
        }
    }

    /// <summary>WinZip AES (AE-1 / AE-2): CTR kipinde AES, sonda 10 baytlık HMAC-SHA1.</summary>
    internal sealed class ZipAesStream : ForwardStream
    {
        const int MacSize = 10, Block = 16, PadSize = 4096 * Block;
        readonly Stream inner;
        readonly ZipReader reader;
        readonly HMACSHA1 mac;
        readonly ICryptoTransform cipher;
        readonly byte[] counter = new byte[PadSize], pad = new byte[PadSize];
        long blocks;
        int padAt = PadSize;

        ZipAesStream(ZipReader reader, long length, byte[] key, byte[] macKey)
        {
            this.reader = reader;
            inner = new PackedStream(reader, length);
            mac = new HMACSHA1(macKey);
            var aes = Aes.Create();
            aes.Mode = CipherMode.ECB;
            aes.Padding = PaddingMode.None;
            cipher = aes.CreateEncryptor(key, null);
        }

        /// <summary>Parola yanlışsa null döner.</summary>
        public static ZipAesStream Open(ZipReader reader, ZipEntry z, string password)
        {
            int keySize = 8 + 8 * z.AesStrength, saltSize = keySize / 2;
            long length = z.Packed - saltSize - 2 - MacSize;
            var head = new byte[saltSize + 2];
            if (length < 0 || ZipIndex.ReadFully(new PackedStream(reader, head.Length), head, 0, head.Length) != head.Length)
                throw new InvalidDataException();
            var salt = head.Take(saltSize).ToArray();
            foreach (var candidate in ZipCryptoStream.Candidates(password))
                using (var kdf = new Rfc2898DeriveBytes(candidate, salt, 1000))
                {
                    byte[] key = kdf.GetBytes(keySize), macKey = kdf.GetBytes(keySize), check = kdf.GetBytes(2);
                    if (check[0] == head[saltSize] && check[1] == head[saltSize + 1]) return new ZipAesStream(reader, length, key, macKey);
                }
            return null;
        }

        public override int Read(byte[] b, int off, int count)
        {
            int n = inner.Read(b, off, count);
            mac.TransformBlock(b, off, n, null, 0);
            for (int i = off; i < off + n; i++)
            {
                if (padAt == PadSize) NextPad();
                b[i] ^= pad[padAt++];
            }
            return n;
        }

        void NextPad()
        {
            for (int i = 0; i < PadSize; i += Block)
            {
                long c = ++blocks;
                for (int j = 0; j < 8; j++) counter[i + j] = (byte)(c >> (8 * j));
            }
            cipher.TransformBlock(counter, 0, PadSize, pad, 0);
            padAt = 0;
        }

        /// <summary>Kalan veriyi okuyup sondaki doğrulama kodunu karşılaştırır.</summary>
        public bool Authentic()
        {
            var b = new byte[4096];
            while (Read(b, 0, b.Length) > 0) { }
            mac.TransformFinalBlock(b, 0, 0);
            var stored = new byte[MacSize];
            return ZipIndex.ReadFully(new PackedStream(reader, MacSize), stored, 0, MacSize) == MacSize &&
                   mac.Hash.Take(MacSize).SequenceEqual(stored);
        }
    }

    internal static class Crc32
    {
        static readonly uint[][] T = Build();

        static uint[][] Build()
        {
            var t = Enumerable.Range(0, 8).Select(_ => new uint[256]).ToArray();
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
                t[0][i] = c;
            }
            for (int k = 1; k < 8; k++)
                for (int i = 0; i < 256; i++) t[k][i] = (t[k - 1][i] >> 8) ^ t[0][t[k - 1][i] & 0xFF];
            return t;
        }

        public static uint Step(uint c, byte b) => T[0][(c ^ b) & 0xFF] ^ (c >> 8);

        public static uint Update(uint crc, byte[] b, int off, int count)
        {
            uint c = ~crc;
            int i = off, end = off + count;
            uint[] t0 = T[0], t1 = T[1], t2 = T[2], t3 = T[3], t4 = T[4], t5 = T[5], t6 = T[6], t7 = T[7];
            for (; i + 8 <= end; i += 8)
            {
                c ^= BitConverter.ToUInt32(b, i);
                c = t7[c & 0xFF] ^ t6[(c >> 8) & 0xFF] ^ t5[(c >> 16) & 0xFF] ^ t4[c >> 24] ^
                    t3[b[i + 4]] ^ t2[b[i + 5]] ^ t1[b[i + 6]] ^ t0[b[i + 7]];
            }
            for (; i < end; i++) c = t0[(c ^ b[i]) & 0xFF] ^ (c >> 8);
            return ~c;
        }
    }
}
