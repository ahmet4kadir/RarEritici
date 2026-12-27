using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace RarEritici
{
    internal sealed class Vol { public string Path; public long Length; }

    /// <summary>
    /// Arşivdeki bir kaydın nereye yazılacağı. Relative null ise kayıt atlanır (sembolik bağlantı).
    /// Volume ve Offset kaydın RAR'daki başlığının yeridir; her doğrulamada yeniden bulunur, kaydedilmez.
    /// </summary>
    internal sealed class Plan { public string Name = "", Relative, CopyFrom; public long Size, Offset; public int Volume; }

    /// <summary>
    /// "Bu dosyayı bitir ve kapat" ile bırakılan işin kaydı. Arşivin yanında değil kullanıcının kendi klasöründe durur;
    /// yoksa indirilen bir arşivle gelen sahte kayıt, dosyaları istediği yere yazdırabilirdi. Parola kaydedilmez.
    /// </summary>
    internal sealed class ResumeState
    {
        const string Magic = "RarEritici-devam-1", Extension = ".devam";

        internal static string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RarEritici");

        public string Destination;
        public bool Zip, Destroyed;                 // Destroyed: arşivin başı silindi
        public int Volume, Entry;                   // Sürdürülecek parça ve kayıt
        public long Punched, Written, Freed, UnpackedSize;
        public List<Vol> Volumes = new List<Vol>();
        public List<Plan> Plans = new List<Plan>();
        public List<string> Warnings = new List<string>();
        long stamp;                                 // Bırakılan parçanın son yazılma zamanı
        string file;

        public string Archive => Volumes[Volume].Path;
        public long Left => Volumes.Skip(Volume).Sum(v => v.Length) - Punched;

        public void Save()
        {
            stamp = File.GetLastWriteTimeUtc(Native.Long(Archive)).Ticks;
            Directory.CreateDirectory(Folder);
            string path = Path.Combine(Folder, Guid.NewGuid().ToString("N")), temp = path + ".tmp";
            using (var f = new FileStream(temp, FileMode.CreateNew))
            {
                var w = new BinaryWriter(f);
                void Text(string s) { w.Write(s != null); if (s != null) w.Write(s); }
                w.Write(Magic);
                w.Write(Destination); w.Write(Zip); w.Write(Destroyed); w.Write(Volume); w.Write(Entry);
                w.Write(Punched); w.Write(Written); w.Write(Freed); w.Write(UnpackedSize); w.Write(stamp);
                w.Write(Volumes.Count);
                foreach (var v in Volumes) { w.Write(v.Path); w.Write(v.Length); }
                w.Write(Plans.Count);
                foreach (var p in Plans) { w.Write(p.Name); Text(p.Relative); Text(p.CopyFrom); w.Write(p.Size); }
                w.Write(Warnings.Count);
                foreach (var s in Warnings) w.Write(s);
                w.Flush();
                f.Flush(true);
            }
            File.Move(temp, path + Extension); // Yarım yazılmış kayıt hiç görünmez
            file = path + Extension;
        }

        /// <summary>Kaydı okur; okunamıyorsa null.</summary>
        static ResumeState Load(string path)
        {
            try
            {
                using (var r = new BinaryReader(File.OpenRead(path)))
                {
                    string Text() => r.ReadBoolean() ? r.ReadString() : null;
                    if (r.ReadString() != Magic) return null;
                    var s = new ResumeState
                    {
                        file = path, Destination = r.ReadString(), Zip = r.ReadBoolean(), Destroyed = r.ReadBoolean(), Volume = r.ReadInt32(), Entry = r.ReadInt32(),
                        Punched = r.ReadInt64(), Written = r.ReadInt64(), Freed = r.ReadInt64(), UnpackedSize = r.ReadInt64(), stamp = r.ReadInt64()
                    };
                    for (int n = r.ReadInt32(); n > 0; n--) s.Volumes.Add(new Vol { Path = r.ReadString(), Length = r.ReadInt64() });
                    for (int n = r.ReadInt32(); n > 0; n--) s.Plans.Add(new Plan { Name = r.ReadString(), Relative = Text(), CopyFrom = Text(), Size = r.ReadInt64() });
                    for (int n = r.ReadInt32(); n > 0; n--) s.Warnings.Add(r.ReadString());
                    return s.Volume >= 0 && s.Volume < s.Volumes.Count && s.Entry > 0 && s.Entry < s.Plans.Count ? s : null;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is FormatException || ex is ArgumentException) { return null; }
        }

        /// <summary>Kalan parçalar bırakıldığı gibi mi? Aynı adla yeniden indirilmiş arşiv buna uymaz ve baştan açılır.</summary>
        bool Matches()
        {
            try
            {
                return Volumes.Skip(Volume).All(v => File.Exists(v.Path) && new FileInfo(v.Path).Length == v.Length) &&
                       Math.Abs(File.GetLastWriteTimeUtc(Archive).Ticks - stamp) <= 2 * TimeSpan.TicksPerSecond;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return false; }
        }

        static IEnumerable<ResumeState> All()
        {
            try
            {
                return !Directory.Exists(Folder) ? new ResumeState[0]
                    : new DirectoryInfo(Folder).GetFiles("*" + Extension).OrderByDescending(f => f.LastWriteTimeUtc).Select(f => Load(f.FullName)).Where(s => s != null && s.Matches());
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return new ResumeState[0]; }
        }

        /// <summary>Verilen arşiv (ya da kalan parçalarından biri) yarım bırakıldıysa kaydı, değilse null.</summary>
        public static ResumeState Find(string archive) =>
            All().FirstOrDefault(s => s.Volumes.Skip(s.Volume).Any(v => v.Path.Equals(archive, StringComparison.OrdinalIgnoreCase)));

        /// <summary>En son bırakılan iş; yoksa null.</summary>
        public static ResumeState Latest() => All().FirstOrDefault(s => Directory.Exists(s.Destination));

        public void Delete() => File.Delete(file);
    }

    /// <summary>
    /// Başı silinmiş RAR5 arşivini yeniden açılabilir kılar. İmza ve ana başlığın ardına, silinmiş bölgeyi
    /// "bilinmiyorsa atla" işaretli tek bir blok olarak tanıtan bir başlık yazılır. Okuyucu doğrudan sıradaki dosyaya gider.
    /// </summary>
    internal static class Rar5Bridge
    {
        public const int HeadSize = 64 << 10;       // Arşivin başında silinmeden bırakılan kısım (bayt)
        public const int FileHeader = 2, EndOfArchive = 5;
        static readonly byte[] Signature = { 0x52, 0x61, 0x72, 0x21, 0x1A, 7, 1, 0 };

        /// <summary>Ana başlığın bittiği yer; RAR5 değilse ya da başlıklar şifreliyse -1.</summary>
        public static int MainEnd(string path)
        {
            var b = new byte[HeadSize];
            using (var f = new FileStream(Native.Long(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                Array.Resize(ref b, ZipIndex.ReadFully(f, b, 0, b.Length));
            if (b.Length < 20 || !b.Take(8).SequenceEqual(Signature)) return -1;
            int p = 12;
            long size = Number(b, ref p), end = p + size;
            return size > 0 && end <= b.Length && Number(b, ref p) == 1 && Crc32.Update(0, b, 12, (int)end - 12) == BitConverter.ToUInt32(b, 8) ? (int)end : -1;
        }

        internal struct Block { public long Offset; public int Type; public bool Continued; }

        /// <summary>
        /// Ana başlıktan sonraki blokları sırayla verir; sağlaması tutmayan blokta hata verir. Yer bulmak için UnRAR'ın
        /// dosya konumuna güvenilemez: başlıkları arşivin sonundaki hızlı listeden okuyorsa konum orayı gösterir.
        /// </summary>
        public static IEnumerable<Block> Blocks(string path)
        {
            long at = MainEnd(path);
            if (at < 0) throw Unreadable();
            using (var f = new FileStream(Native.Long(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                while (at < f.Length)
                {
                    f.Position = at;
                    var start = new byte[7];        // Sağlama (4) + en çok 3 baytlık boyut
                    if (ZipIndex.ReadFully(f, start, 0, 7) != 7) throw Unreadable();
                    int p = 4;
                    long size = Number(start, ref p);
                    if (size <= 0 || size > 2 << 20) throw Unreadable();
                    var b = new byte[p - 4 + size];
                    f.Position = at + 4;
                    if (ZipIndex.ReadFully(f, b, 0, b.Length) != b.Length || Crc32.Update(0, b, 0, b.Length) != BitConverter.ToUInt32(start, 0)) throw Unreadable();
                    p -= 4;
                    long type = Number(b, ref p), flags = Number(b, ref p);
                    if ((flags & 1) != 0) Number(b, ref p);
                    long data = (flags & 2) != 0 ? Number(b, ref p) : 0;
                    if (data < 0) throw Unreadable();
                    yield return new Block { Offset = at, Type = (int)type, Continued = (flags & 8) != 0 };
                    if (type == EndOfArchive) yield break;
                    at += 4 + b.Length + data;
                }
        }

        static IOException Unreadable() => new IOException(Lang.T("Arşiv başlığı okunamadı.", "Could not read the archive header."));

        static long Number(byte[] b, ref int p)
        {
            long v = 0;
            for (int shift = 0; shift < 63 && p < b.Length; shift += 7)
            {
                byte c = b[p++];
                v |= (long)(c & 0x7F) << shift;
                if ((c & 0x80) == 0) return v;
            }
            return -1;
        }

        /// <summary>
        /// Arşivin başını, 'next' konumundaki kayıttan sürecek biçimde yeniden yazar. Ana başlıktaki ek alan atılır:
        /// oradaki "hızlı liste" adresi okuyucuya silinmiş dosyaları da göstertirdi.
        /// </summary>
        public static void Write(string path, long next)
        {
            int end = MainEnd(path);
            if (end < 0) throw Unreadable();
            using (var f = new FileStream(Native.Long(path), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete, 1))
            {
                var old = new byte[end];
                ZipIndex.ReadFully(f, old, 0, end);
                int p = 12;
                Number(old, ref p); Number(old, ref p);
                long flags = Number(old, ref p), extra = (flags & 1) != 0 ? Number(old, ref p) : 0;
                if ((flags & 2) != 0 || extra < 0 || extra > end - p) throw Unreadable();
                var main = Pack(new[] { (byte)1, (byte)(flags & 0x7E) }.Concat(old.Skip(p).Take(end - p - (int)extra)));

                long gap = next - Signature.Length - main.Length;
                int digits = gap < 128 ? 1 : 9;
                long skip = gap - (4 + 1 + 2 + digits);
                if (skip < 0) throw new IOException(Lang.T("Arşivde kayıt için yer yok.", "No room for the marker in the archive."));
                // 9: kullanılmayan blok türü; 2 | 4: veri alanı var, bilinmiyorsa atla
                var bridge = Pack(new byte[] { 9, 2 | 4 }.Concat(Enumerable.Range(0, digits).Select(i => (byte)(((skip >> (7 * i)) & 0x7F) + (i < digits - 1 ? 0x80 : 0)))));
                var all = Signature.Concat(main).Concat(bridge).ToArray();
                f.Position = 0;
                f.Write(all, 0, all.Length);
                f.Flush(true);
            }
            if (Blocks(path).Skip(1).First().Offset != next) throw Unreadable(); // Köprü gerçekten oraya çıkıyor mu?
        }

        /// <summary>Sağlama + boyut + içerik; içerik 128 bayttan kısadır.</summary>
        static byte[] Pack(IEnumerable<byte> body)
        {
            var b = body.ToArray();
            if (b.Length > 127) throw Unreadable();
            b = new[] { (byte)b.Length }.Concat(b).ToArray();
            return BitConverter.GetBytes(Crc32.Update(0, b, 0, b.Length)).Concat(b).ToArray();
        }
    }
}
