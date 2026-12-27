using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace RarEritici
{
    internal sealed class ZipEntry
    {
        public RarEntry Info;
        public long Offset, Packed;         // Yerel başlığın bütün parçalar boyunca konumu, sıkıştırılmış boyut (bayt)
        public uint Crc;
        public int Method, AesStrength;     // AesStrength: 0 = AES değil, 1/2/3 = 128/192/256 bit
        public bool CheckCrc, Symlink;
        public byte TimeCheck;
    }

    /// <summary>
    /// ZIP arşivinin parçaları ve dosya listesi. Liste arşivin sonundadır; doğrulamadan önce bir kez okunup bellekte
    /// tutulur. Kayıtlar arşivdeki yerlerine göre sıralanır; böylece arşiv baştan sona tek yönde okunur.
    /// </summary>
    internal sealed class ZipIndex
    {
        public readonly List<string> Paths;
        public readonly List<long> Starts = new List<long>();
        public readonly List<ZipEntry> Entries = new List<ZipEntry>();
        public readonly long Length;

        static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);

        public static bool IsZip(string path)
        {
            var b = new byte[4];
            using (var f = OpenFile(path)) ReadFully(f, b, 0, 4);
            if (b[0] == 'R' && b[1] == 'a' && b[2] == 'r' && b[3] == '!') return false;
            return (b[0] == 'P' && b[1] == 'K') || Regex.IsMatch(path, @"\.(zip|zip\.\d{3,}|z\d\d+)$", RegexOptions.IgnoreCase);
        }

        internal static FileStream OpenFile(string path) =>
            new FileStream(Native.Long(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 18, FileOptions.SequentialScan);

        internal static int ReadFully(Stream s, byte[] b, int off, int count)
        {
            int total = 0;
            for (int n; total < count && (n = s.Read(b, off + total, count - total)) > 0;) total += n;
            return total;
        }

        static RarException Bad(string why) => new RarException(Lang.T("Bu ZIP arşivi açılamıyor: ", "This ZIP archive can't be opened: ") + why + Lang.T("\nArşive dokunulmadı.", "\nThe archive was not touched."));

        public ZipIndex(string first)
        {
            Paths = FindVolumes(first);
            foreach (var p in Paths) { Starts.Add(Length); Length += new FileInfo(p).Length; }
            Parse();
        }

        /// <summary>Yarım bırakılan iş için: biten parçalar silindiğinden boyutlar kayıttan gelir.</summary>
        public ZipIndex(IEnumerable<Vol> volumes)
        {
            Paths = volumes.Select(v => v.Path).ToList();
            foreach (var v in volumes) { Starts.Add(Length); Length += v.Length; }
            Parse();
        }

        static List<string> FindVolumes(string first)
        {
            var list = new List<string> { first };
            var m = Regex.Match(first, @"^(.*\.zip\.)(0+1)$", RegexOptions.IgnoreCase);
            if (m.Success)
            {
                for (int n = 2; ; n++)
                {
                    string p = m.Groups[1].Value + n.ToString().PadLeft(m.Groups[2].Length, '0');
                    if (!File.Exists(p)) return list;
                    list.Add(p);
                }
            }
            m = Regex.Match(first, @"^(.*\.)z01$", RegexOptions.IgnoreCase);
            if (m.Success)
            {
                for (int n = 2; File.Exists(m.Groups[1].Value + "z" + n.ToString("00")); n++)
                    list.Add(m.Groups[1].Value + "z" + n.ToString("00"));
                string last = m.Groups[1].Value + "zip";
                if (!File.Exists(last)) throw Bad(Lang.T("son parça bulunamadı (", "the last part was not found (") + Path.GetFileName(last) + ").");
                list.Add(last);
            }
            return list;
        }

        byte[] ReadAt(long offset, long count)
        {
            if (offset < 0 || count < 0 || count > 1 << 30 || offset > Length - count) throw Bad(Lang.T("dosya bozuk ya da eksik.", "the file is corrupt or incomplete."));
            var b = new byte[count];
            int done = 0;
            for (int i = 0; i < Paths.Count && done < count; i++)
            {
                long end = i + 1 < Paths.Count ? Starts[i + 1] : Length, at = offset + done;
                if (at >= end) continue;
                using (var f = OpenFile(Paths[i]))
                {
                    f.Position = at - Starts[i];
                    int want = (int)Math.Min(count - done, end - at);
                    if (ReadFully(f, b, done, want) != want) throw new IOException(Lang.T("Arşiv okunamadı: ", "Could not read the archive: ") + Paths[i]);
                    done += want;
                }
            }
            return b;
        }

        static ushort U16(byte[] b, int i) => BitConverter.ToUInt16(b, i);
        static uint U32(byte[] b, int i) => BitConverter.ToUInt32(b, i);
        static long I64(byte[] b, int i) => BitConverter.ToInt64(b, i);

        long Global(uint disk, long offset)
        {
            if (disk >= Starts.Count) throw Bad(Lang.T("parçalardan biri eksik.", "one of the parts is missing."));
            return Starts[(int)disk] + offset;
        }

        bool HasSignature(long at, uint signature) => at >= 0 && at <= Length - 4 && U32(ReadAt(at, 4), 0) == signature;

        void Parse()
        {
            // Liste sonu kaydı (EOCD): en sonda; ardından en çok 65535 baytlık yorum gelebilir.
            long tailAt = Math.Max(0, Length - 65557 - 76);
            var t = ReadAt(tailAt, Length - tailAt);
            int e = t.Length - 22;
            while (e >= 0 && !(U32(t, e) == 0x06054b50 && e + 22 + U16(t, e + 20) <= t.Length)) e--;
            if (e < 0) throw Bad(Lang.T("geçerli bir ZIP değil ya da sonu eksik (indirme yarım kalmış olabilir).", "it is not a valid ZIP or its end is missing (the download may be incomplete)."));

            uint disk = U16(t, e + 4), dirDisk = U16(t, e + 6);
            long count = U16(t, e + 10), size = U32(t, e + 12), offset = U32(t, e + 16), dirEnd = tailAt + e;
            bool zip64 = false;
            if (e >= 20 && U32(t, e - 20) == 0x07064b50)
            {
                long at = Global(U32(t, e - 16), I64(t, e - 12));
                if (!HasSignature(at, 0x06064b50)) at = tailAt + e - 76; // Başına veri eklenmiş arşiv
                var z = ReadAt(at, 56);
                if (U32(z, 0) != 0x06064b50) throw Bad(Lang.T("ZIP64 kaydı bozuk.", "the ZIP64 record is corrupt."));
                zip64 = true;
                disk = U32(z, 16); dirDisk = U32(z, 20); count = I64(z, 32); size = I64(z, 40); offset = I64(z, 48);
                dirEnd = at;
            }
            if (disk >= Paths.Count) throw Bad(Lang.T("parçalardan biri eksik.", "one of the parts is missing."));

            long start = Global(dirDisk, offset), bias = 0;
            if (Paths.Count == 1 && start != dirEnd - size && !HasSignature(start, 0x02014b50))
            {
                bias = dirEnd - size - start; // Kendi açılan (SFX) arşiv: konumlar kaymış
                start += bias;
            }
            var d = ReadAt(start, size);
            int p = 0;
            while (p + 46 <= d.Length && U32(d, p) == 0x02014b50) p = ParseEntry(d, p, bias);
            if (zip64 ? Entries.Count != count : (Entries.Count & 0xFFFF) != count) throw Bad(Lang.T("dosya listesi bozuk.", "the file list is corrupt."));
            if (Entries.Count == 0) throw Bad(Lang.T("arşiv boş.", "the archive is empty."));
            var sorted = Entries.OrderBy(x => x.Offset).ToList();
            Entries.Clear();
            Entries.AddRange(sorted);
        }

        int ParseEntry(byte[] d, int p, long bias)
        {
            int nameLen = U16(d, p + 28), extraLen = U16(d, p + 30), extra = p + 46 + nameLen, end = extra + extraLen;
            int next = end + U16(d, p + 32);
            if (next > d.Length) throw Bad(Lang.T("dosya listesi bozuk.", "the file list is corrupt."));
            int host = d[p + 5], flags = U16(d, p + 8);
            uint external = U32(d, p + 38), mode = host == 3 || host == 19 ? external >> 16 : 0, disk = U16(d, p + 34);
            long size = U32(d, p + 24), offset = U32(d, p + 42);
            var info = new RarEntry { HostOS = host == 0 || host == 10 || host == 11 || host == 14 ? 2u : 3u, RedirName = "" };
            var z = new ZipEntry { Info = info, Packed = U32(d, p + 20), Crc = U32(d, p + 16), Method = U16(d, p + 10), CheckCrc = true, TimeCheck = d[p + 13] };
            info.MTime = DosTime(U16(d, p + 14), U16(d, p + 12));
            var raw = new byte[nameLen];
            Array.Copy(d, p + 46, raw, 0, nameLen);
            string unicodeName = null;

            for (int x = extra; x + 4 <= end;)
            {
                int id = U16(d, x), len = U16(d, x + 2), v = x + 4, stop = v + len;
                if (stop > end) break;
                if (id == 0x0001)
                {
                    long Take()
                    {
                        if (v + 8 > stop) throw Bad(Lang.T("ZIP64 kaydı bozuk.", "the ZIP64 record is corrupt."));
                        v += 8;
                        return I64(d, v - 8);
                    }
                    if (size == uint.MaxValue) size = Take();
                    if (z.Packed == uint.MaxValue) z.Packed = Take();
                    if (offset == uint.MaxValue) offset = Take();
                    if (disk == 0xFFFF && v + 4 <= stop) disk = U32(d, v);
                }
                else if (id == 0x9901 && len >= 7 && z.Method == 99)
                {
                    z.CheckCrc = U16(d, v) == 1; // AE-2 sağlama yazmaz, yerine HMAC denetlenir
                    z.AesStrength = d[v + 4];
                    z.Method = U16(d, v + 5);
                    if (z.AesStrength < 1 || z.AesStrength > 3) throw Bad(Lang.T("bilinmeyen şifreleme.", "unknown encryption."));
                }
                else if (id == 0x7075 && len > 5 && d[v] == 1 && U32(d, v + 1) == Crc32.Update(0, raw, 0, raw.Length))
                    unicodeName = Encoding.UTF8.GetString(d, v + 5, len - 5);
                else if (id == 0x5455 && len >= 5 && (d[v] & 1) != 0)
                    info.MTime = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(BitConverter.ToInt32(d, v + 1)).ToFileTimeUtc();
                else if (id == 0x000A && len >= 32 && U16(d, v + 4) == 1 && U16(d, v + 6) >= 24)
                {
                    info.MTime = I64(d, v + 8); info.ATime = I64(d, v + 16); info.CTime = I64(d, v + 24);
                }
                x = stop;
            }

            info.Name = unicodeName ?? DecodeName(raw, (flags & 0x800) != 0);
            bool dir = info.Name.EndsWith("/") || info.Name.EndsWith("\\") || (mode & 0xF000) == 0x4000 ||
                       (info.HostOS == 2 && (external & 0x10) != 0 && size == 0);
            z.Symlink = (mode & 0xF000) == 0xA000;
            info.Size = size;
            info.Attributes = external & 0xFF;
            // Eski şifreleme yanlış parolayı kesin ayırt edemez (UnpVer < 50); Engine.Check buna bakar.
            info.UnpVer = z.AesStrength > 0 ? 50u : 20u;
            info.Flags = (dir ? 0x20u : 0) | ((flags & 1) != 0 ? 4u : 0);
            if (size < 0 || z.Packed < 0 || offset < 0) throw Bad(Lang.T("dosya listesi bozuk.", "the file list is corrupt."));
            if ((flags & 0x2040) != 0 || (z.AesStrength == 0 && z.Method == 99)) throw Bad(Lang.T("desteklenmeyen şifreleme.", "unsupported encryption."));
            if (!dir && z.Method != 0 && z.Method != 8 && z.Method != 9)
                throw Bad(Lang.T("desteklenmeyen sıkıştırma yöntemi (", "unsupported compression method (") + MethodName(z.Method) + "): " + info.Name);
            z.Offset = Global(disk, offset) + bias;
            Entries.Add(z);
            return next;
        }

        static string MethodName(int m)
        {
            switch (m)
            {
                case 12: return "BZip2";
                case 14: return "LZMA";
                case 20: case 93: return "Zstandard";
                case 95: return "XZ";
                case 98: return "PPMd";
                default: return m.ToString();
            }
        }

        static string DecodeName(byte[] raw, bool utf8)
        {
            if (utf8) return Encoding.UTF8.GetString(raw);
            try { return StrictUtf8.GetString(raw); } // Birçok program UTF-8 yazıp işaretini koymuyor
            catch (DecoderFallbackException) { return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage).GetString(raw); }
        }

        static long DosTime(int date, int time)
        {
            try
            {
                return new DateTime(1980 + (date >> 9), (date >> 5) & 15, date & 31, time >> 11, (time >> 5) & 63, (time & 31) * 2, DateTimeKind.Local).ToFileTimeUtc();
            }
            catch (ArgumentOutOfRangeException) { return 0; }
        }
    }

    /// <summary>ZIP kayıtlarını arşivdeki sırayla, yalnızca ileri giderek açar. Okunan yere bir daha dönülmez.</summary>
    internal sealed class ZipReader : IArchiveReader
    {
        readonly ZipIndex index;
        readonly Action<byte[], int, int> onData;
        readonly Action<string> onVolume;
        readonly Func<string> getPassword;
        readonly byte[] buffer = new byte[1 << 20];
        FileStream file;
        int volume, next;

        public ZipReader(ZipIndex index, Action<byte[], int, int> onData, Action<string> onVolume, Func<string> getPassword, int firstVolume = 0, int firstEntry = 0)
        {
            volume = firstVolume;
            next = firstEntry;
            this.index = index;
            this.onData = onData;
            this.onVolume = onVolume;
            this.getPassword = getPassword;
            file = ZipIndex.OpenFile(index.Paths[volume]);
        }

        /// <summary>Geçerli parçada nereye kadar okunduğu (bayt).</summary>
        public long Position => file.Position;

        long GlobalPosition => index.Starts[volume] + file.Position;
        long VolumeEnd => volume + 1 < index.Starts.Count ? index.Starts[volume + 1] : index.Length;

        void NextVolume()
        {
            file.Dispose(); // Motor biten parçayı siler
            onVolume(index.Paths[volume + 1]);
            volume++;
            file = ZipIndex.OpenFile(index.Paths[volume]);
        }

        internal int Read(byte[] b, int off, int count)
        {
            if (count == 0) return 0;
            while (GlobalPosition >= VolumeEnd)
            {
                if (volume + 1 == index.Paths.Count) return 0;
                NextVolume();
            }
            return file.Read(b, off, (int)Math.Min(count, VolumeEnd - GlobalPosition));
        }

        bool ReadExact(byte[] b)
        {
            for (int done = 0, n; done < b.Length; done += n)
                if ((n = Read(b, done, b.Length - done)) == 0) return false;
            return true;
        }

        public int ReadHeader(out RarEntry e)
        {
            e = null;
            if (next == index.Entries.Count)
            {
                while (volume + 1 < index.Paths.Count) NextVolume();
                return UnRar.EndArchive;
            }
            e = index.Entries[next++].Info;
            return 0;
        }

        public int Process()
        {
            var z = index.Entries[next - 1];
            if (z.Info.IsDirectory) return 0;
            if (z.Offset < GlobalPosition || z.Offset >= index.Length) return UnRar.BadData; // İç içe geçmiş kayıtlar
            while (z.Offset >= VolumeEnd) NextVolume();
            file.Position = z.Offset - index.Starts[volume];

            var h = new byte[30];
            if (!ReadExact(h) || BitConverter.ToUInt32(h, 0) != 0x04034b50) return UnRar.BadData;
            if (!ReadExact(new byte[BitConverter.ToUInt16(h, 26) + BitConverter.ToUInt16(h, 28)])) return UnRar.BadData;

            Stream raw = new PackedStream(this, z.Packed);
            ZipAesStream aes = null;
            uint crc = 0;
            long total = 0;
            var link = z.Symlink ? new MemoryStream() : null;
            void Emit(byte[] b, int off, int n)
            {
                total += n;
                if (total > z.Info.Size) throw new InvalidDataException();
                crc = Crc32.Update(crc, b, off, n);
                if (link == null) onData(b, off, n);
                else if (total > 1 << 16) throw new InvalidDataException();
                else link.Write(b, off, n);
            }
            try
            {
                if (z.Info.Encrypted)
                {
                    string password = getPassword();
                    if (password == null) return UnRar.MissingPassword;
                    if (z.AesStrength > 0) raw = aes = ZipAesStream.Open(this, z, password);
                    else raw = ZipCryptoStream.Open(raw, z, password);
                    if (raw == null) return UnRar.BadPassword;
                }
                if (z.Method == 9) new Inflate64(raw).Run(Emit);
                else
                {
                    Stream s = z.Method == 8 ? new DeflateStream(raw, CompressionMode.Decompress, true) : raw;
                    for (int n; (n = ZipIndex.ReadFully(s, buffer, 0, buffer.Length)) > 0;) Emit(buffer, 0, n);
                }
                if (aes != null && !aes.Authentic()) return UnRar.BadData;
            }
            catch (InvalidDataException) { return UnRar.BadData; }
            if (total != z.Info.Size || (z.CheckCrc && crc != z.Crc)) return UnRar.BadData;
            if (link != null)
            {
                z.Info.RedirType = 1;
                z.Info.RedirName = Encoding.UTF8.GetString(link.ToArray());
            }
            return 0;
        }

        public void Dispose() => file.Dispose();
    }

    /// <summary>Yalnızca ileri okunabilen akışların ortak tabanı.</summary>
    internal abstract class ForwardStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException();
        public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    }

    /// <summary>Tek kaydın sıkıştırılmış verisi; sonraki kayda taşmaz.</summary>
    internal sealed class PackedStream : ForwardStream
    {
        readonly ZipReader reader;
        long left;

        public PackedStream(ZipReader reader, long length) { this.reader = reader; left = length; }

        public override int Read(byte[] b, int off, int count)
        {
            int n = reader.Read(b, off, (int)Math.Min(count, left));
            left -= n;
            return n;
        }
    }
}
