using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace RarEritici
{
    internal enum Stage { Idle, Verifying, Extracting, Done }

    internal sealed class RarException : Exception
    {
        public readonly int Code;
        public RarException(string message, int code = 0) : base(message) { Code = code; }
    }

    /// <summary>
    /// Arşivi iki geçişte açar:
    ///  1) Doğrulama: her şey bellekte açılır, sağlamalar denetlenir, gereken boş alan ölçülür. Hiçbir şey silinmez.
    ///  2) Çıkarma: dosyalar yazılır, arşivin okunmuş kısmı diskten hemen silinir.
    /// Hedef başka bir diskteyse erken silmenin yararı yoktur; arşiv ancak her şey bitince silinir.
    /// </summary>
    internal sealed class Engine
    {
        internal const long Step = 16L << 20;       // Delikler bu aralıklarla açılır (bayt)
        internal const long Margin = 128L << 20;    // Boş alan hesabına eklenen güvenlik payı (bayt)
        const long Align = 64 << 10;                // NTFS sparse birimi (bayt)
        const long EntryOverhead = 8192;            // Dosya başına küme yuvarlaması + kayıt payı (bayt)

        // "İnternetten indirildi" işaretinin aktarıldığı türler.
        static readonly HashSet<string> ZoneExtensions = new HashSet<string>(
            (".exe .msi .msix .appx .dll .scr .com .pif .cpl .bat .cmd .ps1 .vbs .vbe .js .jse .wsf .hta .jar .reg .lnk .url " +
             ".iso .img .vhd .vhdx .zip .rar .7z .doc .docm .docx .xls .xlsm .xlsx .ppt .pptm .pptx .chm").Split(' '),
            StringComparer.OrdinalIgnoreCase);

        // ---- Arayüzün okuduğu durum ----
        public volatile Stage Stage;
        public volatile string CurrentFile = "";
        public volatile string WaitReason;          // Dolu ise yazma bekliyor (disk doldu vb.)
        public volatile bool Cancel;
        public volatile bool Pause;                 // Arayüz ister; motor ilk güvenli noktada durur
        public volatile bool Paused;                // Motor gerçekten durdu, diske dokunmuyor
        public volatile bool Destroyed;             // Arşivden bir şey silindi mi?
        public volatile bool StopAfterFile;         // Arayüz ister: eldeki dosya bitince iş kaydedilip bırakılır
        public volatile string StopProblem;         // Bırakılamadıysa nedeni; açma sürer
        public bool Stopped { get; private set; }   // İş kaydedilip bırakıldı, sonra sürdürülebilir
        public bool CanStop => resumable && Stage == Stage.Extracting;
        public long Processed, Total, Written, Freed, RequiredSpace, UnpackedSize;
        public readonly List<string> Warnings = new List<string>();
        public string Destination { get; private set; }

        /// <summary>Parola ister; parametre, önceki denemenin yanlış olup olmadığıdır. null = vazgeç.</summary>
        public Func<bool, string> AskPassword = _ => null;

        // ---- Testler için kancalar ----
        internal Func<string, long> FreeSpace = Native.FreeSpace;
        internal Action BeforeWrite = null, AfterChunk = null;
        internal int RetryDelay = 2000;             // ms
        internal bool OtherDisk = false;            // Hedef başka diskteymiş gibi davranır

        sealed class Known { public string Relative; public long Size; }

        readonly string archive;
        readonly List<Vol> volumes = new List<Vol>();
        readonly List<Plan> plans = new List<Plan>();
        readonly UnRar.Callback callback;
        string password;
        readonly ResumeState from;                  // Dolu ise yarım bırakılmış iş sürdürülüyor
        volatile bool resumable;
        bool passwordAsked, sameDisk, sparse, solid;
        uint rarFlags;
        long[] ends;                                // RAR: her parçanın "arşiv sonu" bloğunun yeri
        long largest;
        byte[] zone;

        // ---- Geçerli geçişin durumu ----
        bool extracting;
        Exception failure;
        int volumeIndex;
        long volumeBase, punched, entryBytes, used, peak;
        IntPtr reader;
        ZipIndex zipIndex;                          // null = RAR
        ZipReader zipReader;
        SafeFileHandle hole;
        FileStream output;
        string currentPath;
        byte[] buffer = new byte[4 << 20];

        public Engine(string archivePath, string destination)
        {
            archive = FirstVolume(Path.GetFullPath(archivePath));
            Destination = Path.GetFullPath(destination);
            callback = OnCallback;
        }

        /// <summary>Yarım bırakılmış işi sürdürür. Kalan kısım silinmeden önce yeniden doğrulanır.</summary>
        public Engine(ResumeState state)
        {
            from = state;
            archive = state.Archive;
            Destination = state.Destination;
            callback = OnCallback;
            volumes.AddRange(state.Volumes);
            plans.AddRange(state.Plans);
            Warnings.AddRange(state.Warnings);
            Total = volumes.Sum(v => v.Length);
            Written = state.Written;
            Freed = state.Freed;
            UnpackedSize = state.UnpackedSize;
        }

        public static string NotesFile => Lang.T("RarEritici-notlar.txt", "RarEritici-notes.txt");

        static string Intact => Lang.T("Arşive dokunulmadı.", "The archive was not touched.");

        public static string FirstVolume(string path)
        {
            var m = Regex.Match(path, @"^(.*\.part)(\d+)(\.[^.\\]+)$", RegexOptions.IgnoreCase);
            if (m.Success && int.TryParse(m.Groups[2].Value, out int n) && n != 1)
                return MustExist(m.Groups[1].Value + "1".PadLeft(m.Groups[2].Length, '0') + m.Groups[3].Value);
            m = Regex.Match(path, @"^(.*\.zip\.)(\d{3,})$", RegexOptions.IgnoreCase);
            if (m.Success) return MustExist(m.Groups[1].Value + "1".PadLeft(m.Groups[2].Length, '0'));
            // Parçalı ZIP: .z01, .z02, ..., .zip (son parça). Eski adlandırmalı RAR da .z01'e kadar varabilir.
            m = Regex.Match(path, @"^(.*)\.(zip|z\d\d+)$", RegexOptions.IgnoreCase);
            if (m.Success && File.Exists(m.Groups[1].Value + ".z01") && !File.Exists(m.Groups[1].Value + ".rar")) return m.Groups[1].Value + ".z01";
            m = Regex.Match(path, @"^(.*)\.[r-z]\d\d$", RegexOptions.IgnoreCase);
            return m.Success ? MustExist(m.Groups[1].Value + ".rar") : path;
        }

        static string MustExist(string first) =>
            File.Exists(first) ? first : throw new RarException(Lang.T("İlk parça bulunamadı: ", "First part not found: ") + Path.GetFileName(first));

        /// <summary>Arşivin yanında, henüz var olmayan bir klasör önerir.</summary>
        public static string SuggestDestination(string archivePath)
        {
            string name = Regex.Replace(Path.GetFileNameWithoutExtension(archivePath), @"\.(part\d+|zip)$", "", RegexOptions.IgnoreCase).TrimEnd('.', ' ');
            return UniqueFolder(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(archivePath)), name == "" ? Lang.T("arsiv", "archive") : name));
        }

        static string UniqueFolder(string path)
        {
            string result = path;
            for (int n = 2; File.Exists(result) || (Directory.Exists(result) && Directory.EnumerateFileSystemEntries(result).Any()); n++)
                result = path + " (" + n + ")";
            return result;
        }

        public void Run()
        {
            try
            {
                Stage = Stage.Verifying;
                Verify();
                Prepare();
                if (from != null)
                {
                    BestEffort(from.Delete); // Buradan sonra dosyalar değişir, kayıt eskir
                    Destroyed = from.Destroyed;
                }
                Stage = Stage.Extracting;
                Pass(true);
                if (Stopped) return;
                for (int i = sameDisk ? volumeIndex : 0; i < volumes.Count; i++) DeleteVolume(i);
                if (Warnings.Count > 0)
                    BestEffort(() => File.WriteAllLines(Native.Long(Path.Combine(Destination, NotesFile)), Warnings, Encoding.UTF8));
                Stage = Stage.Done;
            }
            finally { password = null; }
        }

        // ------------------------------------------------------------------ Doğrulama ve hazırlık

        void Verify()
        {
            if (!File.Exists(archive)) throw new RarException(Lang.T("Arşiv bulunamadı: ", "Archive not found: ") + archive);
            string parent = Destination;
            while (!Directory.Exists(parent))
                parent = Path.GetDirectoryName(parent) ?? throw new RarException(Lang.T("Hedef disk bulunamadı.", "Destination drive not found."));
            var source = Native.Volume(archive);
            var target = Native.Volume(parent);
            if (from != null && parent != Destination)
                throw new RarException(Lang.T("Çıkarılan dosyaların klasörü bulunamadı: ", "The folder with the extracted files was not found: ") + Destination + "\n" + Intact);
            sameDisk = source.Serial == target.Serial && !OtherDisk;
            sparse = source.Sparse;
            if (from != null) zipIndex = from.Zip ? new ZipIndex(volumes) : null;
            else zipIndex = ZipIndex.IsZip(archive) ? new ZipIndex(archive) : null;

            while (true)
            {
                used = peak = largest = 0;
                solid = false;
                if (from == null)
                {
                    volumes.Clear(); plans.Clear(); Warnings.Clear();
                    UnpackedSize = 0;
                    AddVolume(archive);
                }
                try { Pass(false); break; }
                catch (RarException ex) when (password != null && ex.Code == UnRar.BadPassword)
                {
                    password = AskPassword(true);
                    if (password == null) throw new OperationCanceledException();
                }
            }

            if (target.FileSystem.Equals("FAT32", StringComparison.OrdinalIgnoreCase) && largest > uint.MaxValue)
                throw new RarException(Lang.T("Hedef disk FAT32; 4 GB'tan büyük dosya yazılamaz. ", "The destination drive is FAT32 and can't hold files larger than 4 GB. ") + Intact);

            // NTFS sıkıştırmalı arşiv diskte boyutundan az yer kaplar; aradaki fark geri kazanılamaz.
            // Yarım bırakılan işte başı zaten silinmiş parça da öyledir; o kısım hesaba hiç girmedi, düşülür.
            long notReclaimable = sameDisk ? volumes.Skip(StartVolume).Select((v, i) => Math.Max(0, v.Length - (i == 0 ? StartPunched : 0) - Native.AllocatedSize(v.Path))).Sum() : 0;
            RequiredSpace = peak + notReclaimable + Margin;
            long free = FreeSpace(parent);
            if (free < RequiredSpace)
                throw new RarException(Lang.T("Yeterli boş alan yok. Gereken: ", "Not enough free space. Needed: ") + Size(RequiredSpace) + Lang.T(", boş: ", ", free: ") + Size(free) + ".\n" + Intact);

            // Solid arşivde her dosya öncekilere dayanır; şifreli başlıklarda ve eski RAR4'te köprü yazılamaz.
            resumable = zipIndex != null || (!solid && (rarFlags & 0x88) == 0 && Locate());
        }

        /// <summary>Her kaydın başlığının ve her parçanın son bloğunun yerini bulur; bulamazsa iş yarıda bırakılamaz.</summary>
        bool Locate()
        {
            try
            {
                int next = from != null && from.Destroyed ? from.Entry : 0;
                ends = new long[volumes.Count];
                for (int v = StartVolume; v < volumes.Count; v++)
                    foreach (var b in Rar5Bridge.Blocks(volumes[v].Path))
                    {
                        if (b.Type == Rar5Bridge.EndOfArchive) ends[v] = b.Offset;
                        if (b.Type != Rar5Bridge.FileHeader || b.Continued) continue;
                        if (next == plans.Count) return false;
                        plans[next].Volume = v;
                        plans[next++].Offset = b.Offset;
                    }
                return next == plans.Count;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return false; }
        }

        int StartVolume => from?.Volume ?? 0;
        long StartPunched => from?.Punched ?? 0;

        /// <summary>Silme başladıktan sonra hata çıkarabilecek her şeyi önceden dener.</summary>
        void Prepare()
        {
            foreach (var v in volumes.Skip(StartVolume))
            {
                string name = Path.GetFileName(v.Path);
                var attr = File.GetAttributes(v.Path);
                if ((attr & FileAttributes.ReadOnly) != 0) File.SetAttributes(v.Path, attr & ~FileAttributes.ReadOnly);
                using (var h = Native.Open(v.Path, true))
                {
                    var info = Native.Info(h);
                    if (info.LinkCount > 1)
                        throw new RarException(name + Lang.T(" dosyasının başka bir sabit bağlantısı var; silinirse o da bozulur. ", " has another hard link, which would be damaged too. ") + Intact);
                    if ((((long)info.SizeHigh << 32) | info.SizeLow) != v.Length)
                        throw new RarException(name + Lang.T(" doğrulamadan sonra değişti. ", " changed after it was checked. ") + Intact);
                }
            }
            zone = Native.ReadZone(archive);
            if (from == null)
            {
                Destination = UniqueFolder(Destination);
                Directory.CreateDirectory(Native.Long(Destination));
            }
            string probe = Native.Long(Path.Combine(Destination, "~rareritici.tmp"));
            File.WriteAllText(probe, "x");
            File.Delete(probe);
        }

        // ------------------------------------------------------------------ İki geçişin ortak döngüsü

        void Pass(bool extract)
        {
            extracting = extract;
            failure = null;
            volumeIndex = StartVolume;
            volumeBase = volumes.Take(StartVolume).Sum(v => v.Length);
            punched = StartPunched;
            Processed = volumeBase + punched;
            reader = IntPtr.Zero;
            passwordAsked = false;
            var planner = new PathPlanner();
            var known = new Dictionary<string, Known>(StringComparer.OrdinalIgnoreCase);
            // Sürdürülürken okuyucu doğrudan sıradaki kayıttan başlar; başı duran RAR'da ise baştan geçilerek oraya varılır.
            int first = from?.Entry ?? 0, begin = from != null && (from.Zip || from.Destroyed) ? first : 0;
            try
            {
                using (var rar = OpenReader())
                {
                    for (int i = begin; ; i++)
                    {
                        Checkpoint();
                        if (extract && StopAfterFile && resumable && i > first && i < plans.Count && Stop(i)) return;
                        int r = rar.ReadHeader(out var e);
                        if (failure == null && r == UnRar.EndArchive)
                        {
                            if (!extract && i < plans.Count) throw Changed();
                            break;
                        }
                        Check(r, null);
                        if (i == 0 && e.SplitBefore) throw NotFirstVolume();
                        if (begin < first && i <= first && e.SplitBefore) { Check(((UnRar)rar).Skip(), e); i--; continue; } // Geçilen dosyanın sonraki parçadaki devamı
                        if ((extract || from != null) && (i >= plans.Count || plans[i].Name != e.Name)) throw Changed();
                        if (i < first) { Check(((UnRar)rar).Skip(), e); continue; }
                        CurrentFile = e.Name;
                        entryBytes = 0;
                        if (extract) ExtractEntry(rar, e, plans[i]);
                        else VerifyEntry(rar, e, from == null ? null : plans[i], planner, known);
                    }
                }
            }
            finally
            {
                if (output != null)
                {
                    BestEffort(output.Dispose);
                    output = null;
                    BestEffort(() => File.Move(currentPath, currentPath + Lang.T(".eksik", ".incomplete"))); // Yarım dosya sağlam sanılmasın
                }
                hole?.Dispose();
                hole = null;
            }
        }

        static RarException Changed() => new RarException(Lang.T("Arşiv doğrulamadan sonra değişti.", "The archive changed after it was checked."));

        /// <summary>
        /// Dosya sınırında işi kaydeder. Bir şey ters giderse false döner ve açma sürer: arşivin başı silinmişken
        /// kayıtsız durmak veri kaybı olurdu.
        /// </summary>
        bool Stop(int next)
        {
            try
            {
                hole?.Dispose();
                hole = null;
                string path = volumes[volumeIndex].Path;
                if (Destroyed && zipIndex == null)
                {
                    // Sıradaki kayıt sonraki parçadaysa bu parçadan yalnızca sonu okunur, oradan ona geçilir.
                    // Denemek için ikinci bir UnRAR açılamaz: hata durumu süreçte ortaktır, asıl açmayı da bozar.
                    long at = plans[next].Volume == volumeIndex ? plans[next].Offset : ends[volumeIndex];
                    if (at < punched) throw new IOException(Lang.T("Sıradaki dosyanın yeri bulunamadı.", "Could not find the next file in the archive."));
                    Rar5Bridge.Write(path, at);
                }
                var state = new ResumeState
                {
                    Destination = Destination, Zip = zipIndex != null, Destroyed = Destroyed, Entry = next,
                    Volume = Destroyed ? volumeIndex : 0, Punched = Destroyed ? punched : 0,
                    Written = Written, Freed = Freed, UnpackedSize = UnpackedSize
                };
                state.Volumes.AddRange(volumes);
                state.Plans.AddRange(plans);
                state.Warnings.AddRange(Warnings);
                state.Save();
                return Stopped = true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                StopAfterFile = false;
                StopProblem = ex.Message;
                return false;
            }
        }

        IArchiveReader OpenReader()
        {
            if (zipIndex != null) return zipReader = new ZipReader(zipIndex, OnZipData, OnNextVolume, Password, StartVolume, from?.Entry ?? 0);
            var rar = new UnRar(archive, callback);
            try
            {
                Check(rar.OpenResult, null);
                // Parçalı (0x01), yeni adlandırmalı (0x10) ama ilk parça (0x100) değil
                if (from == null && (rar.Flags & 0x111) == 0x11) throw NotFirstVolume();
                rarFlags = rar.Flags;
                return rar;
            }
            catch { rar.Dispose(); throw; }
        }

        /// <summary>Parolayı geçiş başına en çok bir kez sorar; null = vazgeçildi.</summary>
        string Password()
        {
            if (password == null && !passwordAsked) { passwordAsked = true; password = AskPassword(false); }
            return password;
        }

        static RarException NotFirstVolume() =>
            new RarException(Lang.T("Bu, arşivin ilk parçası değil. İlk parçayı seçin.\n", "This is not the first part of the archive. Choose the first part.\n") + Intact);

        /// <summary>ready: sürdürülen işte daha önce yapılmış plan; yeni işte null.</summary>
        void VerifyEntry(IArchiveReader rar, RarEntry e, Plan ready, PathPlanner planner, Dictionary<string, Known> known)
        {
            used += EntryOverhead;
            solid |= e.Solid;
            Check(rar.Process(), e);
            if (ready != null)
            {
                if (ready.CopyFrom != null) { used += ready.Size; peak = Math.Max(peak, used); }
                else if (ready.Size != entryBytes) throw Changed();
                return;
            }
            var plan = new Plan { Name = e.Name };
            plans.Add(plan);
            if (e.RedirType >= 1 && e.RedirType <= 3)
            {
                // Bağlantılar hedef klasörün dışını gösterebilir; oluşturulmaz, nota yazılır.
                Warnings.Add(Lang.T("Sembolik bağlantı oluşturulmadı: ", "Symbolic link not created: ") + e.Name + " -> " + e.RedirName);
                return;
            }
            plan.Relative = planner.Add(e.Name, e.IsDirectory);
            if (e.IsDirectory) return;

            long size = entryBytes;
            if (e.RedirType == 4 || e.RedirType == 5) // Sabit bağlantı / aynı dosyaya başvuru
            {
                if (!known.TryGetValue(e.RedirName.Replace('/', '\\'), out var src))
                    throw new RarException("\"" + e.Name + Lang.T("\" dosyasının kaynağı arşivde yok: ", "\" refers to a file that is not in the archive: ") + e.RedirName + "\n" + Intact);
                plan.CopyFrom = src.Relative;
                size = src.Size;
                used += size;
                peak = Math.Max(peak, used);
            }
            else if (e.SizeKnown && entryBytes != e.Size)
                throw new RarException("\"" + e.Name + Lang.T("\" beklenen boyutta değil. ", "\" does not have the expected size. ") + Intact);
            plan.Size = size;
            UnpackedSize += size;
            largest = Math.Max(largest, size);
            known[e.Name.Replace('/', '\\')] = new Known { Relative = plan.Relative, Size = size };
        }

        void ExtractEntry(IArchiveReader rar, RarEntry e, Plan plan)
        {
            if (plan.Relative == null) { Check(rar.Process(), e); return; }
            currentPath = Native.Long(Path.Combine(Destination, plan.Relative));
            if (e.IsDirectory)
            {
                Retry(() => Directory.CreateDirectory(currentPath));
                Check(rar.Process(), e);
                BestEffort(() => ApplyAttributes(e));
                return;
            }
            Retry(() => Directory.CreateDirectory(Path.GetDirectoryName(currentPath)));
            if (plan.CopyFrom != null)
            {
                string src = Native.Long(Path.Combine(Destination, plan.CopyFrom));
                try
                {
                    if (e.RedirType != 4 || !Native.CreateHardLink(currentPath, src, IntPtr.Zero))
                        Retry(() => File.Copy(src, currentPath, true));
                    Written += new FileInfo(currentPath).Length;
                }
                catch (FileNotFoundException) { Warnings.Add(Lang.T("Kopya oluşturulamadı, kaynak dosya artık yok: ", "Copy not created, the source file no longer exists: ") + e.Name); }
                Check(rar.Process(), e);
                return;
            }
            // bufferSize 1: .NET arabelleği kullanılmaz, yazma hatası anında ve yeniden denenebilir biçimde gelir.
            Retry(() => output = new FileStream(currentPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1));
            Check(rar.Process(), e);
            if (StopAfterFile) Retry(() => output.Flush(true)); // Bu dosya bir daha arşivden alınamayacak
            output.Dispose();
            output = null;
            if (zone != null && ZoneExtensions.Contains(Path.GetExtension(currentPath)))
                BestEffort(() => Native.WriteZone(currentPath, zone));
            BestEffort(() =>
            {
                if (e.CTime > 0) File.SetCreationTimeUtc(currentPath, DateTime.FromFileTimeUtc(e.CTime));
                if (e.ATime > 0) File.SetLastAccessTimeUtc(currentPath, DateTime.FromFileTimeUtc(e.ATime));
                if (e.MTime > 0) File.SetLastWriteTimeUtc(currentPath, DateTime.FromFileTimeUtc(e.MTime));
            });
            BestEffort(() => ApplyAttributes(e));
        }

        void ApplyAttributes(RarEntry e)
        {
            var attr = (FileAttributes)e.Attributes & (FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System | FileAttributes.Archive);
            if (e.HostOS == 2 && attr != 0) File.SetAttributes(currentPath, attr); // 2 = Windows
        }

        void Check(int code, RarEntry e)
        {
            if (failure is OperationCanceledException) throw new OperationCanceledException();
            if (failure != null) throw new RarException(failure.Message);
            if (code == 0) return;
            if (code == UnRar.MissingPassword) throw new OperationCanceledException();
            // Eski biçim yanlış parolayı ayırt edemez, sağlama hatası verir.
            if (code == UnRar.BadData && password != null && (e == null || (e.Encrypted && e.UnpVer < 50))) code = UnRar.BadPassword;
            throw new RarException(UnRar.Describe(code) + (e != null ? Lang.T("\nDosya: ", "\nFile: ") + e.Name : "") +
                                   (extracting ? "" : "\n" + Intact), code);
        }

        // ------------------------------------------------------------------ İptal ve duraklatma

        /// <summary>
        /// İptal edildiyse vazgeçer, duraklatıldıysa devam edilene kadar bekler. Açma, iş parçacığı burada
        /// tutularak durur: okuyucunun durumu bellekte kaldığından devam edince hiçbir şey yeniden okunmaz.
        /// </summary>
        void Checkpoint()
        {
            if (Pause && !Cancel) Hold();
            if (Cancel) throw new OperationCanceledException();
        }

        void Hold()
        {
            if (output != null) BestEffort(() => output.Flush(true)); // Beklerken elektrik kesilirse yazılan kaybolmasın
            var guards = new List<FileStream>();
            uint awake = Native.SetThreadExecutionState(0x80000000); // Beklerken bilgisayar uyuyabilir
            try
            {
                // Silme paylaşımı verilmez: beklerken kalan parçalar silinemez, taşınamaz, adı değiştirilemez.
                foreach (var v in volumes.Skip(volumeIndex))
                    BestEffort(() => guards.Add(new FileStream(Native.Long(v.Path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1)));
                Paused = true;
                while (Pause && !Cancel) Thread.Sleep(50);
            }
            finally
            {
                // Bekçiler okumadan önce kapanmalı: FindReader arşivin tek bir okuyucusu olmasını ister.
                foreach (var g in guards) g.Dispose();
                Native.SetThreadExecutionState(awake);
                Paused = false;
            }
        }

        // ------------------------------------------------------------------ UnRAR geri çağrısı

        int OnCallback(uint msg, IntPtr user, IntPtr p1, IntPtr p2)
        {
            // Yönetilen istisna yerel koddan geçemez: saklanır, -1 ile durdurulur, Check() yeniden fırlatır.
            try
            {
                if (failure != null) return -1;
                Checkpoint();
                switch (msg)
                {
                    case UnRar.MsgProcessData:
                        int count = checked((int)p2.ToInt64());
                        if (extracting)
                        {
                            if (buffer.Length < count) buffer = new byte[count];
                            Marshal.Copy(p1, buffer, 0, count);
                        }
                        OnData(buffer, 0, count);
                        return 1;
                    case UnRar.MsgVolume:
                        if (p2 == IntPtr.Zero) return -1; // Sonraki parça bulunamadı
                        OnNextVolume(Marshal.PtrToStringUni(p1));
                        return 1;
                    case UnRar.MsgPassword:
                        if (Password() == null) return -1;
                        var chars = (password + "\0").ToCharArray();
                        if (chars.Length > p2.ToInt64()) throw new RarException(Lang.T("Parola çok uzun.", "The password is too long."));
                        Marshal.Copy(chars, 0, p1, chars.Length);
                        return 1;
                    case UnRar.MsgLargeDict:
                        return 1;
                    default:
                        return 0;
                }
            }
            catch (Exception ex) { failure = ex; return -1; }
        }

        void OnZipData(byte[] data, int offset, int count)
        {
            Checkpoint();
            OnData(data, offset, count);
        }

        void OnData(byte[] data, int offset, int count)
        {
            entryBytes += count;
            if (extracting) Write(data, offset, count);
            else { used += count; peak = Math.Max(peak, used); }

            long pos;
            if (zipIndex != null) pos = zipReader.Position;
            else
            {
                if (reader == IntPtr.Zero) reader = Native.FindReader(volumes[volumeIndex].Path);
                pos = Native.Position(reader);
            }
            Processed = volumeBase + pos;

            // Bu konuma kadar olan her şey okundu ve bir daha okunmayacak: alanını geri ver.
            long to = pos / Align * Align;
            if (sameDisk && sparse && to - punched >= Step)
            {
                if (extracting)
                {
                    output.Flush(true);
                    if (hole == null) { hole = Native.Open(volumes[volumeIndex].Path, true); Native.SetSparse(hole); }
                    Destroyed = true;
                    // Baştaki küçük kısım durur: iş yarıda bırakılırsa arşiv onunla yeniden açılır.
                    if (to > Rar5Bridge.HeadSize) Native.Punch(hole, Math.Max(punched, Rar5Bridge.HeadSize), to);
                    Freed += to - punched;
                }
                else used -= to - punched;
                punched = to;
            }
            AfterChunk?.Invoke();
        }

        void OnNextVolume(string path)
        {
            if (!extracting && from == null) AddVolume(path);
            else if (volumeIndex + 1 >= volumes.Count || !path.Equals(volumes[volumeIndex + 1].Path, StringComparison.OrdinalIgnoreCase))
                throw new RarException(Lang.T("Arşiv parçaları doğrulamadan sonra değişti.", "The archive parts changed after they were checked."));
            if (sameDisk && extracting)
            {
                output?.Flush(true);
                DeleteVolume(volumeIndex);
            }
            else if (sameDisk) used -= volumes[volumeIndex].Length - punched;
            volumeBase += volumes[volumeIndex].Length;
            volumeIndex++;
            punched = 0;
            reader = IntPtr.Zero;
        }

        void AddVolume(string path)
        {
            volumes.Add(new Vol { Path = path, Length = new FileInfo(path).Length });
            Total = volumes.Sum(v => v.Length);
        }

        void DeleteVolume(int index)
        {
            hole?.Dispose();
            hole = null;
            Destroyed = true;
            try
            {
                File.Delete(volumes[index].Path);
                Freed += volumes[index].Length - punched;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Warnings.Add(Lang.T("İçeriği çıkarıldı ama silinemedi, elle silebilirsiniz: ", "Extracted but could not be deleted; you can delete it yourself: ") + volumes[index].Path);
            }
        }

        // ------------------------------------------------------------------ Yazma

        void Write(byte[] data, int offset, int count)
        {
            if (output == null) throw new RarException(Lang.T("Beklenmeyen veri: ", "Unexpected data: ") + CurrentFile);
            long start = output.Position;
            Retry(() =>
            {
                BeforeWrite?.Invoke();
                output.Position = start;
                output.Write(data, offset, count);
            });
            Written += count;
        }

        /// <summary>
        /// Arşivin başı silinmiş olabileceğinden yazma hatasında vazgeçmek veri kaybıdır.
        /// Sorun (disk doldu vb.) giderilene ya da kullanıcı iptal edene kadar bekleyip yeniden dener.
        /// </summary>
        void Retry(Action action)
        {
            while (true)
            {
                try { action(); WaitReason = null; return; }
                catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && !(ex is FileNotFoundException))
                {
                    int code = ex.HResult & 0xFFFF;
                    bool full = ex is IOException && (code == 112 || code == 39); // ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL
                    WaitReason = full ? Lang.T("Disk dolu", "The disk is full") : ex.Message;
                    for (int waited = 0; waited < RetryDelay; waited += 100)
                    {
                        if (Cancel) { WaitReason = null; throw new OperationCanceledException(); }
                        Thread.Sleep(100);
                    }
                    Checkpoint(); // Duraklatılmışken yeniden denenmez
                }
            }
        }

        static void BestEffort(Action action)
        {
            try { action(); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException) { }
        }

        public static string Size(long bytes)
        {
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double v = Math.Max(0, bytes);
            int u = 0;
            while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
            return v.ToString(u == 0 ? "0" : "0.0", Lang.Culture) + " " + units[u];
        }
    }
}
