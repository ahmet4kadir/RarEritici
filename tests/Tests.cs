using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;

namespace RarEritici
{
    /// <summary>
    /// Gerçek RAR arşivleriyle uçtan uca testler. Arşivleri üretmek için WinRAR'ın Rar.exe'si gerekir.
    /// ZIP testleri için SEVENZIP ortam değişkeni 7z.exe ya da 7za.exe'yi göstermelidir; yoksa atlanırlar.
    /// BUYUK=1 ise 4 GB sınırını aşan test de çalışır (yaklaşık 11 GB geçici alan).
    /// Kullanım: Tests.exe [boş çalışma klasörü] [parça/toplam]   (çıkış kodu = başarısız test sayısı)
    /// "2/4" testlerin ikinci dörtte birini çalıştırır; dört parça aynı anda çalıştırılabilir.
    /// </summary>
    static class Tests
    {
        const string RarExe = @"C:\Program Files\WinRAR\Rar.exe";
        static readonly string SevenZip = Environment.GetEnvironmentVariable("SEVENZIP");
        const int MB = 1 << 20;
        static string root;
        static int failed, seen, part = 1, parts = 1;

        static int Main(string[] args)
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            root = Path.Combine(args.Length > 0 ? Path.GetFullPath(args[0]) : Path.GetTempPath(), "RarEriticiTest-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            if (args.Length > 1) { part = int.Parse(args[1].Split('/')[0]); parts = int.Parse(args[1].Split('/')[1]); }
            Directory.CreateDirectory(root);
            ResumeState.Folder = Path.Combine(root, "kayitlar");
            try
            {
                string big = Source("buyuk", d => Random(d, "film.bin", 300 * MB, 1));
                string mixed = Source("karisik", d =>
                {
                    for (int i = 0; i < 200; i++) Random(d, @"küçük\şğüöçıİ " + i + ".dat", 5000 + i, i + 10);
                    Random(d, "orta.bin", 40 * MB, 2);
                    File.WriteAllBytes(Path.Combine(d, "sifirlar.bin"), new byte[60 * MB]);
                    File.WriteAllBytes(Path.Combine(d, "bos.txt"), new byte[0]);
                    Directory.CreateDirectory(Path.Combine(d, "boş klasör"));
                    Random(d, "ikiz1.bin", 3 * MB, 3);
                    Random(d, "ikiz2.bin", 3 * MB, 3);
                    Random(d, "salt.txt", 100, 4);
                    File.SetAttributes(Path.Combine(d, "salt.txt"), FileAttributes.ReadOnly);
                    File.SetLastWriteTimeUtc(Path.Combine(d, "orta.bin"), new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc));
                });

                Test("Tek büyük dosya iki kat alan istemez", () => Streaming(big, "-m0"));
                Test("Sıkıştırılmış büyük dosya", () => Streaming(big, "-m3"));
                Test("Karışık içerik", () => RoundTrip(mixed, null, "-m3"));
                Test("Solid arşiv", () => RoundTrip(mixed, null, "-m3", "-s"));
                Test("Aynı dosya başvuruları (-oi)", () => RoundTrip(mixed, null, "-m3", "-oi"));
                Test("Kurtarma kaydı ve quick open", () => RoundTrip(mixed, null, "-m3", "-rr5", "-qo+"));
                Test("Parolalı", () => RoundTrip(mixed, "gizli şifre", "-m3", "-pgizli şifre"));
                Test("Parolalı ve adları gizli, yanlış parola sonrası doğru", () =>
                {
                    int asked = 0;
                    string a = Pack(mixed, "-m3", "-hpdoğru");
                    var e = new Engine(a, Out(a)) { AskPassword = wrong => { True(wrong == asked > 0, "yanlış bayrağı"); return asked++ == 0 ? "yanlış" : "doğru"; } };
                    e.Run();
                    True(asked == 2, "iki kez sorulmalı");
                    Same(mixed, e.Destination);
                });
                Test("Çok parçalı: biten parça silinir", () =>
                {
                    string a = Pack(big, "-m0", "-v50m");
                    string dir = Path.GetDirectoryName(a);
                    string last = Directory.GetFiles(dir, "*.rar").OrderBy(x => x).Last();
                    int most = 0, least = 99;
                    Engine e = null;
                    e = new Engine(last, Out(a))
                    {
                        AfterChunk = () =>
                        {
                            int n = Directory.GetFiles(dir, "*.rar").Length;
                            if (e.Stage == Stage.Verifying) True(n >= 6, "doğrulamada parça silindi");
                            else { most = Math.Max(most, n); least = Math.Min(least, n); }
                        }
                    };
                    e.Run();
                    True(most >= 6 && least == 1, "parçalar açılırken azalmadı: " + most + "→" + least);
                    Same(big, e.Destination);
                    True(Directory.GetFiles(dir, "*.rar").Length == 0, "parça kaldı");
                });
                Test("Çok parçalı, solid, parolalı karışık", () => RoundTrip(mixed, "x1", "-m3", "-s", "-v7m", "-hpx1"));

                Test("Bozuk arşive dokunulmaz", () =>
                {
                    string a = Pack(big, "-m0");
                    using (var f = File.OpenWrite(a)) { f.Position = 250 * MB; f.WriteByte(1); f.WriteByte(2); f.WriteByte(3); f.WriteByte(4); }
                    Untouched(a, new Engine(a, Out(a)));
                });
                Test("Kesik arşive dokunulmaz", () =>
                {
                    string a = Pack(big, "-m0");
                    using (var f = File.OpenWrite(a)) f.SetLength(200 * MB);
                    Untouched(a, new Engine(a, Out(a)));
                });
                Test("Eksik parçada dokunulmaz", () =>
                {
                    string a = Pack(big, "-m0", "-v50m");
                    File.Delete(Directory.GetFiles(Path.GetDirectoryName(a), "*.rar").OrderBy(x => x).ElementAt(3));
                    Untouched(a, new Engine(a, Out(a)));
                });
                Test("Yer yetmiyorsa dokunulmaz", () =>
                {
                    string a = Pack(big, "-m0");
                    Untouched(a, new Engine(a, Out(a)) { FreeSpace = _ => 100 * MB });
                });
                Test("Doğrulamada iptal dokunmaz", () =>
                {
                    string a = Pack(big, "-m0");
                    Engine e = null;
                    e = new Engine(a, Out(a)) { AfterChunk = () => { if (e.Processed > 150 * MB) e.Cancel = true; } };
                    Untouched(a, e);
                });
                Test("RAR olmayan dosyaya dokunulmaz", () =>
                {
                    string a = Path.Combine(NewDir(), "sahte.rar");
                    File.WriteAllText(a, new string('x', 5000));
                    Untouched(a, new Engine(a, Out(a)));
                });
                Test("Disk dolunca bekler ve devam eder", () =>
                {
                    string a = Pack(big, "-m0");
                    int n = 0;
                    string reason = null;
                    Engine e = null;
                    e = new Engine(a, Out(a)) { RetryDelay = 100 };
                    e.BeforeWrite = () =>
                    {
                        if (reason == null) reason = e.WaitReason;
                        if (++n == 20 || n == 21) throw new IOException("Disk dolu", unchecked((int)0x80070070));
                    };
                    e.Run();
                    True(reason == "Disk dolu", "bekleme bildirilmedi");
                    Same(big, e.Destination);
                });
                Test("Çıkarırken iptal: yarım dosya .eksik olur", () =>
                {
                    string a = Pack(big, "-m0");
                    Engine e = null;
                    e = new Engine(a, Out(a)) { AfterChunk = () => { if (e.Stage == Stage.Extracting && e.Processed > 100 * MB) e.Cancel = true; } };
                    Throws<OperationCanceledException>(e.Run);
                    True(e.Destroyed && Directory.GetFiles(e.Destination, "*.eksik").Length == 1, ".eksik yok");
                });
                Test("Dolu hedef klasörün üzerine yazılmaz", () =>
                {
                    string a = Pack(mixed, "-m1"), o = Out(a);
                    Directory.CreateDirectory(o);
                    File.WriteAllText(Path.Combine(o, "orta.bin"), "eski");
                    var e = new Engine(a, o);
                    e.Run();
                    True(e.Destination != o && File.ReadAllText(Path.Combine(o, "orta.bin")) == "eski", "üzerine yazıldı");
                    Same(mixed, e.Destination);
                });
                Test("Salt okunur arşiv ve internet işareti", () =>
                {
                    string s = Source("program", d => { Random(d, "kur.exe", 1000, 5); });
                    string a = Pack(s, "-m1");
                    Native.WriteZone(a, System.Text.Encoding.ASCII.GetBytes("[ZoneTransfer]\r\nZoneId=3\r\n"));
                    File.SetAttributes(a, FileAttributes.ReadOnly);
                    var e = new Engine(a, Out(a));
                    e.Run();
                    True(!File.Exists(a), "arşiv silinmedi");
                    True(Native.ReadZone(Path.Combine(e.Destination, "kur.exe")) != null, "işaret aktarılmadı");
                });
                Test("Zararlı ve çakışan adlar", () =>
                {
                    var p = new PathPlanner();
                    Eq(p.Add(@"..\..\Windows\a.txt", false), @"Windows\a.txt");
                    Eq(p.Add(@"C:\x\b.txt", false), @"C_\x\b.txt");
                    Eq(p.Add("/kok/c", false), @"kok\c");
                    Eq(p.Add("con.txt", false), "_con.txt");
                    Eq(p.Add("a:b?.txt", false), "a_b_.txt");
                    Eq(p.Add("A.txt", false), "A.txt");
                    Eq(p.Add("a.TXT", false), "a (2).TXT");
                    Eq(p.Add(@"a.txt\ic", false), @"a (3).txt\ic");
                    Eq(p.Add("son. ", false), "son");
                    Eq(p.Add("..", false), "adsiz");
                    Eq(p.Add("..", true), "");
                });
                Test("Dil seçimi ve İngilizce iletiler", () =>
                {
                    var tr = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");
                    var de = System.Globalization.CultureInfo.GetCultureInfo("de-DE");
                    True(!Lang.Choose(null, tr) && Lang.Choose(null, de), "sistem dili");
                    True(Lang.Choose("en", tr) && !Lang.Choose("tr", de), "kayıtlı seçim");
                    Eq(Engine.Size(3 << 19), "1,5 MB");
                    Lang.Use(true);
                    try
                    {
                        Eq(Engine.Size(3 << 19), "1.5 MB");
                        string a = Path.Combine(NewDir(), "sahte.rar");
                        File.WriteAllText(a, new string('x', 5000));
                        try { new Engine(a, Out(a)).Run(); True(false, "hata gelmedi"); }
                        catch (RarException ex) { True(ex.Message.Contains("not a valid RAR") && ex.Message.EndsWith("The archive was not touched."), ex.Message); }
                    }
                    finally { Lang.Use(false); }
                });
                Test("Hız ve kalan süre", () =>
                {
                    var p = new Pace();
                    p.Add(0, 0);
                    p.Add(1, 10 * MB);
                    True(p.Rate == null && p.SecondsTo(100 * MB) == null, "erken tahmin");
                    for (int i = 2; i <= 20; i++) p.Add(i, i * 10L * MB);
                    True(Math.Abs(p.Rate.Value - 10 * MB) < 1 && Math.Abs(p.SecondsTo(500L * MB).Value - 30) < 0.01, "sabit hız");
                    for (int i = 21; i <= 35; i++) p.Add(i, 200L * MB + (i - 20) * 2L * MB);
                    True(Math.Abs(p.Rate.Value - 2 * MB) < 1, "eski hız unutulmalı");
                    for (int i = 36; i <= 50; i++) p.Add(i, 230L * MB);
                    True(p.Rate == 0 && p.SecondsTo(500L * MB) == null, "durunca süre verilmez");
                    p.Add(51, 0);
                    True(p.Rate == null, "yeni aşama baştan başlar");
                    Eq(Pace.Describe(3), "Birkaç saniye");
                    Eq(Pace.Describe(43), "45 sn");
                    Eq(Pace.Describe(57), "1 dk");
                    Eq(Pace.Describe(199), "3 dk 20 sn");
                    Eq(Pace.Describe(598), "10 dk");
                    Eq(Pace.Describe(3590), "1 sa");
                    Eq(Pace.Describe(3900), "1 sa 5 dk");
                    Eq(Pace.Describe(1e9), "99 saatten fazla");
                });
                PauseTests(big, mixed);
                string series = Source("dizi", d => { for (int i = 1; i <= 5; i++) Random(d, "bölüm " + i + ".bin", 30 * MB + i, 40 + i); });
                ResumeTests(series, mixed);
                if (File.Exists(SevenZip)) { ZipTests(big, mixed); ZipResumeTests(series, mixed); }
                else Console.WriteLine("ATLANDI  ZIP testleri (SEVENZIP ayarlı değil)");
            }
            finally { Wipe(root); }
            Console.WriteLine(failed == 0 ? "\nHEPSİ GEÇTİ" : "\n" + failed + " TEST BAŞARISIZ");
            return failed;
        }

        // ---------------------------------------------------------------- Duraklatma

        static void PauseTests(string big, string mixed)
        {
            foreach (var kind in new[] { "-m0", "-m3" })
                Test("Duraklat: beklerken hiçbir şey değişmez, sonra kaldığı yerden sürer (" + kind + ")", () => PausedStill(big, 100 * MB, kind));
            Test("Duraklat: çok parçalı arşivde kalan parçalar durur", () => PausedStill(big, 120 * MB, "-m0", "-v50m"));
            Test("Duraklat: solid, parolalı, çok parçalı arşivde sık sık", () => PausedOften(mixed, "x1", "-m3", "-s", "-v7m", "-hpx1"));
            Test("Duraklat: doğrulamada", () =>
            {
                string a = Pack(big, "-m0"), before = Hash(a);
                Engine e = null;
                e = new Engine(a, Out(a)) { AfterChunk = () => { if (e.Stage == Stage.Verifying && e.Processed > 100 * MB && e.Processed < 110 * MB) e.Pause = true; } };
                int held = WhilePaused(e, () => True(!e.Destroyed && !Directory.Exists(Out(a)) && Hash(a) == before, "doğrulamada arşive dokunuldu"));
                True(held > 0, "hiç duraklamadı");
                Same(big, e.Destination);
            });
            Test("Duraklat: beklerken arşiv silinemez ve taşınamaz", () =>
            {
                string a = Pack(big, "-m0", "-v50m");
                Engine e = null;
                e = new Engine(a, Out(a)) { AfterChunk = PauseOnce(() => e, 120 * MB) };
                WhilePaused(e, () =>
                {
                    var left = Directory.GetFiles(Path.GetDirectoryName(a), "*.rar");
                    True(left.Length >= 4, "parça kalmamış");
                    foreach (var f in left)
                    {
                        Throws<IOException>(() => File.Delete(f));
                        Throws<IOException>(() => File.Move(f, f + ".x"));
                    }
                });
                Same(big, e.Destination);
            });
            Test("Duraklat: beklerken iptal edilebilir", () =>
            {
                string a = Pack(big, "-m0");
                Engine e = null;
                e = new Engine(a, Out(a)) { AfterChunk = PauseOnce(() => e, 100 * MB) };
                Throws<OperationCanceledException>(() => WhilePaused(e, () => e.Cancel = true));
                True(!e.Paused && Directory.GetFiles(e.Destination, "*.eksik").Length == 1, ".eksik yok");
            });
            Test("Duraklat: disk doluyken de durur, yeniden denemez", () =>
            {
                string a = Pack(big, "-m0");
                int n = 0;
                Engine e = null;
                e = new Engine(a, Out(a)) { RetryDelay = 100 };
                e.BeforeWrite = () =>
                {
                    if (++n != 20) return;
                    e.Pause = true;
                    throw new IOException("Disk dolu", unchecked((int)0x80070070));
                };
                int held = WhilePaused(e, () => { System.Threading.Thread.Sleep(500); True(n == 20 && e.WaitReason == "Disk dolu", "beklerken yazmayı denedi"); });
                True(held == 1, "duraklama sayısı: " + held);
                Same(big, e.Destination);
            });
        }

        /// <summary>Çıkarma verilen konumu ilk geçtiğinde duraklatır.</summary>
        static Action PauseOnce(Func<Engine> engine, long at)
        {
            bool done = false;
            return () =>
            {
                var e = engine();
                if (done || e.Stage != Stage.Extracting || e.Processed < at) return;
                e.Pause = done = true;
            };
        }

        /// <summary>Motoru çalıştırır; her duraklamada denetimi yapıp devam ettirir. Duraklama sayısını döndürür.</summary>
        static int WhilePaused(Engine e, Action check)
        {
            int held = 0;
            var run = System.Threading.Tasks.Task.Run((Action)e.Run);
            try
            {
                while (!run.IsCompleted)
                {
                    if (e.Pause && e.Paused) { held++; check(); e.Pause = false; }
                    System.Threading.Thread.Sleep(5);
                }
            }
            catch { e.Cancel = true; try { run.Wait(); } catch (AggregateException) { } throw; }
            run.GetAwaiter().GetResult();
            return held;
        }

        static void PausedStill(string source, long at, params string[] options)
        {
            string a = Pack(source, options), dir = Path.GetDirectoryName(a);
            Engine e = null;
            e = new Engine(a, Out(a)) { AfterChunk = PauseOnce(() => e, at) };
            // Bütün dosyaların boyutu, diskteki yeri ve içeriği (hem arşiv hem çıkanlar)
            string State() => e.Processed + " " + e.Written + " " + e.Freed + "\n" + string.Join("\n", Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
                .OrderBy(f => f).Select(f => f + " " + new FileInfo(f).Length + " " + Native.AllocatedSize(f) + " " + SharedHash(f)));
            string first = null;
            int held = WhilePaused(e, () =>
            {
                True(e.Destroyed && e.Written > 0, "çıkarma başlamamış");
                first = State();
                System.Threading.Thread.Sleep(1500);
                string second = State();
                True(first == second, "beklerken değişti:\n" + first + "\n---\n" + second);
            });
            True(held == 1, "duraklama sayısı: " + held);
            Same(source, e.Destination);
            True(Directory.GetFiles(dir).Length == 0, "arşiv silinmedi");
        }

        static void PausedOften(string source, string password, params string[] options)
        {
            string a = Pack(source, options);
            int n = 0;
            Engine e = null;
            e = new Engine(a, Out(a)) { AskPassword = wrong => wrong ? null : password, AfterChunk = () => { if (++n % 25 == 0) e.Pause = true; } };
            int held = WhilePaused(e, () => { });
            True(held >= 10, "az duraklama: " + held);
            Same(source, e.Destination);
            True(Directory.GetFiles(Path.GetDirectoryName(a)).Length == 0, "arşiv silinmedi");
        }

        // ---------------------------------------------------------------- Bitir ve kapat, sonra sürdür

        static void ResumeTests(string series, string mixed)
        {
            foreach (var o in new[] { "-m0", "-m3", "-qo+", "-rr5", "-v20m", "-v31m", "-pgizli" })
                Test("Bitir ve kapat: her dosyada bırakılıp sürdürülür (" + o + ")", () => Relay(series, 4, "gizli", false, 0, o, "-s-"));
            Test("Bitir ve kapat: karışık içerik, aynı dosya başvuruları", () => Relay(mixed, 3, null, false, 3 * MB, "-m3", "-s-", "-oi"));
            Test("Bitir ve kapat: karışık içerik, çok parçalı", () => Relay(mixed, 3, null, false, 3 * MB, "-m3", "-s-", "-v7m"));
            Test("Bitir ve kapat: hedef başka diskte", () => Relay(series, 4, null, true, 0, "-m0", "-s-"));
            Test("Bitir ve kapat: hedef başka diskte, çok parçalı", () => Relay(series, 4, null, true, 0, "-m0", "-s-", "-v20m"));
            foreach (var o in new[] { "-s", "-hpx" })
                Test("Bitir ve kapat: sürdürülemeyen arşivde bırakmaz (" + o + ")", () =>
                {
                    string a = Pack(series, "-m1", o);
                    var e = new Engine(a, Out(a)) { AskPassword = _ => "x", StopAfterFile = true };
                    e.Run();
                    True(!e.Stopped && e.Stage == Stage.Done, "bıraktı");
                    Same(series, e.Destination);
                });
            Test("Bitir ve kapat: kayıt yazılamazsa açma sürer", () =>
            {
                string a = Pack(series, "-m0", "-s-"), good = ResumeState.Folder;
                File.WriteAllText(ResumeState.Folder = Path.Combine(root, "engel"), "x"); // Klasör yerine dosya
                try
                {
                    var e = new Engine(a, Out(a)) { StopAfterFile = true };
                    e.Run();
                    True(!e.Stopped && e.StopProblem != null && e.Stage == Stage.Done, "sorun bildirilmedi ya da durdu");
                    Same(series, e.Destination);
                }
                finally { ResumeState.Folder = good; }
            });
            Test("Sürdür: yanlış parola ve iptal dokunmaz, iş yine sürdürülür", () =>
            {
                string a = Left(series, "gizli", "-m0", "-s-", "-pgizli");
                Untouched(a, new Engine(ResumeState.Find(a)) { AskPassword = wrong => wrong ? null : "hatali" });
                Engine c = null;
                c = new Engine(ResumeState.Find(a)) { AskPassword = _ => "gizli", AfterChunk = () => c.Cancel = true };
                Untouched(a, c);
                var e = new Engine(ResumeState.Latest()) { AskPassword = _ => "gizli" };
                e.Run();
                Same(series, e.Destination);
            });
            Test("Sürdür: kalan kısım bozulduysa dokunulmaz", () =>
            {
                string a = Left(series, null, "-m0", "-s-");
                var time = File.GetLastWriteTimeUtc(a);
                using (var f = File.OpenWrite(a)) { f.Position = f.Length - 10 * MB; for (int i = 0; i < 16; i++) f.WriteByte(0x5A); }
                File.SetLastWriteTimeUtc(a, time);
                Untouched(a, new Engine(ResumeState.Find(a)));
            });
            Test("Sürdür: çıkan klasör yoksa dokunulmaz", () =>
            {
                string a = Left(series, null, "-m0", "-s-");
                Directory.Move(Out(a), Out(a) + "-tasindi");
                True(ResumeState.Latest() == null, "açılışta önerildi");
                Untouched(a, new Engine(ResumeState.Find(a)));
            });
            Test("Sürdür: aynı adla yeniden gelen arşiv ve bozuk kayıt baştan açılır", () =>
            {
                string a = Left(series, null, "-m0", "-s-");
                True(ResumeState.Find(a) != null, "kayıt bulunamadı");
                var time = File.GetLastWriteTimeUtc(a);
                File.SetLastWriteTimeUtc(a, time.AddMinutes(5));
                True(ResumeState.Find(a) == null, "değişen arşiv kabul edildi");
                File.SetLastWriteTimeUtc(a, time);
                string state = Directory.GetFiles(ResumeState.Folder).Single();
                using (var f = File.OpenWrite(state)) f.SetLength(f.Length / 2);
                True(ResumeState.Find(a) == null, "yarım kayıt kabul edildi");
                // Kayıt kaybolsa da RAR'ın kalanı sıradan arşiv gibi açılabilir
                var e = new Engine(a, Out(a));
                e.Run();
                True(Directory.GetFiles(e.Destination).Length == 4, "kalan dosyalar çıkmadı");
            });
        }

        static void ZipResumeTests(string series, string mixed)
        {
            foreach (var o in new[] { "-mm=Copy", "-mm=Deflate", "-mm=Deflate64" })
                Test("ZIP: bitir ve kapat, her dosyada (" + o + ")", () => Relay(series, 4, null, false, 0, "zip", o, "-mx1"));
            foreach (var o in new[] { "AES256", "ZipCrypto" })
                Test("ZIP: bitir ve kapat, " + o, () => Relay(series, 4, "gizli", false, 0, "zip", "-mm=Copy", "-pgizli", "-mem=" + o));
            Test("ZIP: bitir ve kapat, .zip.001 parçaları", () => Relay(series, 4, null, false, 0, "zip", "-mm=Copy", "-v20m"));
            Test("ZIP: bitir ve kapat, .z01 + .zip parçaları", () => Relay(series, 4, null, false, 0, "bol", "-mm=Copy"));
            Test("ZIP: bitir ve kapat, karışık içerik", () => Relay(mixed, 3, null, false, 3 * MB, "zip", "-mm=Deflate"));
            Test("ZIP: bitir ve kapat, hedef başka diskte", () => Relay(series, 4, null, true, 0, "zip", "-mm=Copy", "-v20m"));
        }

        /// <summary>
        /// İşi her seferinde en az 'step' bayt yazıp bırakır; her tur, program yeniden açılmış gibi kayıttan yeni motorla sürer.
        /// </summary>
        static void Relay(string source, int stops, string password, bool otherDisk, long step, params string[] options)
        {
            bool split = options[0] == "bol";
            if (split) options[0] = "zip";
            string a = Pack(source, options), dir = Path.GetDirectoryName(a);
            if (split) a = Spanned(a, 20 * MB);
            long packed = Directory.GetFiles(dir).Sum(f => new FileInfo(f).Length);
            int stopped = 0;
            var e = new Engine(a, Out(a));
            while (true)
            {
                var now = e;
                long start = e.Written;
                e.OtherDisk = otherDisk;
                e.AskPassword = wrong => wrong ? null : password;
                e.AfterChunk = () => { if (now.Stage == Stage.Extracting && now.Written - start >= step) now.StopAfterFile = true; };
                e.Run();
                True(e.StopProblem == null, "bırakılamadı: " + e.StopProblem);
                True(e.RequiredSpace < Engine.Margin + (otherDisk ? e.UnpackedSize : Math.Max(0, e.UnpackedSize - packed) + 32L * MB) + 16 * MB, "gereken alan fazla: " + Engine.Size(e.RequiredSpace));
                if (!e.Stopped) break;
                stopped++;
                True(Directory.GetFiles(e.Destination, "*.eksik", SearchOption.AllDirectories).Length == 0, "yarım dosya kaldı");
                var left = Directory.GetFiles(dir);
                var state = ResumeState.Find(left.OrderBy(f => f).Last());
                True(state != null && ResumeState.Latest() != null, "kayıt bulunamadı");
                e = new Engine(state);
            }
            True(stopped >= stops, "az bırakıldı: " + stopped);
            Same(source, e.Destination);
            True(e.Written == e.UnpackedSize, "yazılan " + e.Written + ", beklenen " + e.UnpackedSize);
            True(otherDisk || e.Freed == packed, "silinen " + e.Freed + ", beklenen " + packed);
            True(Directory.GetFiles(dir).Length == 0, "arşiv silinmedi");
            True(Directory.GetFiles(ResumeState.Folder).Length == 0, "kayıt silinmedi");
        }

        /// <summary>İlk dosyadan sonra bırakılmış bir arşiv hazırlar.</summary>
        static string Left(string source, string password, params string[] options)
        {
            string a = Pack(source, options);
            var e = new Engine(a, Out(a)) { AskPassword = _ => password, StopAfterFile = true };
            e.Run();
            True(e.Stopped && e.Destroyed, "bırakılmadı: " + e.StopProblem);
            return a;
        }

        // ---------------------------------------------------------------- ZIP

        static void ZipTests(string big, string mixed)
        {
            Test("ZIP: tek büyük dosya iki kat alan istemez", () => Streaming(big, "zip", "-mm=Copy"));
            Test("ZIP: sıkıştırılmış büyük dosya", () => Streaming(big, "zip", "-mm=Deflate", "-mx1"));
            Test("ZIP: Deflate64 büyük dosya", () => Streaming(big, "zip", "-mm=Deflate64", "-mx1"));
            Test("ZIP: karışık, Deflate", () => RoundTrip(mixed, null, "zip", "-mm=Deflate"));
            string text = Source("metin", d =>
            {
                var rnd = new Random(7);
                var w = new StreamWriter(Path.Combine(d, "metin.txt"));
                using (w) for (int i = 0; i < 3000000; i++) w.Write("kelime" + rnd.Next(rnd.Next(1, 5000)) + (i % 12 == 0 ? "\n" : " "));
            });
            Test("ZIP: metin, Deflate64", () => RoundTrip(text, null, "zip", "-mm=Deflate64", "-mx7"));
            Test("ZIP: karışık, Deflate64", () => RoundTrip(mixed, null, "zip", "-mm=Deflate64"));
            Test("ZIP: AES-256 parolalı", () => RoundTrip(mixed, "gizli", "zip", "-pgizli", "-mem=AES256"));
            Test("ZIP: AES-128 + Deflate64 + parçalı", () => RoundTrip(mixed, "gizli", "zip", "-pgizli", "-mem=AES128", "-mm=Deflate64", "-v7m"));
            foreach (var method in new[] { "ZipCrypto", "AES256" })
                Test("ZIP: " + method + ", yanlış parola sonrası doğru", () =>
                {
                    int asked = 0;
                    string a = Pack(mixed, "zip", "-pdogru", "-mem=" + method);
                    var e = new Engine(a, Out(a)) { AskPassword = wrong => { True(wrong == asked > 0, "yanlış bayrağı"); return asked++ == 0 ? "hatali" : "dogru"; } };
                    e.Run();
                    True(asked == 2, "iki kez sorulmalı");
                    Same(mixed, e.Destination);
                });
            Test("ZIP: parola sorusundan vazgeçmek dokunmaz", () =>
            {
                string a = Pack(mixed, "zip", "-px");
                Untouched(a, new Engine(a, Out(a)));
            });
            Test("ZIP: .zip.001 parçaları biter bitmez silinir", () =>
            {
                string a = Pack(big, "zip", "-mm=Copy", "-v50m");
                Shrinks(a, Directory.GetFiles(Path.GetDirectoryName(a)).OrderBy(x => x).Last(), big);
            });
            Test("ZIP: .z01 + .zip parçaları biter bitmez silinir", () =>
            {
                string a = Spanned(Pack(big, "zip", "-mm=Copy"), 50 * MB);
                Shrinks(a, a, big);
            });
            Test("ZIP: .z01 + .zip karışık içerik", () =>
            {
                string a = Spanned(Pack(mixed, "zip", "-mm=Deflate"), 5 * MB);
                var e = new Engine(a, Out(a));
                e.Run();
                Same(mixed, e.Destination);
                True(Directory.GetFiles(Path.GetDirectoryName(a)).Length == 0, "parça kaldı");
            });
            Test("ZIP: .zip.001 ortadaki parça eksikse dokunulmaz", () =>
            {
                string a = Pack(big, "zip", "-mm=Copy", "-v50m");
                File.Delete(Directory.GetFiles(Path.GetDirectoryName(a)).OrderBy(x => x).ElementAt(3));
                Untouched(a, new Engine(a, Out(a)));
            });
            Test("ZIP: .z01 ortadaki parça eksikse dokunulmaz", () =>
            {
                string a = Spanned(Pack(big, "zip", "-mm=Copy"), 50 * MB);
                File.Delete(Path.ChangeExtension(a, ".z03"));
                Untouched(a, new Engine(a, Out(a)));
            });
            foreach (var m in new[] { "Copy", "Deflate", "Deflate64" })
                Test("ZIP: bozuk veriye dokunulmaz, " + m, () =>
                {
                    string a = Pack(text, "zip", "-mm=" + m, "-mx1");
                    using (var f = new FileStream(a, FileMode.Open)) { f.Position = f.Length / 2; for (int i = 0; i < 16; i++) f.WriteByte(0x5A); }
                    Untouched(a, new Engine(a, Out(a)));
                });
            Test("ZIP: AES bozuk veriye dokunulmaz", () =>
            {
                string a = Pack(big, "zip", "-mm=Copy", "-px", "-mem=AES256");
                using (var f = new FileStream(a, FileMode.Open)) { f.Position = f.Length / 2; for (int i = 0; i < 16; i++) f.WriteByte(0x5A); }
                Untouched(a, new Engine(a, Out(a)) { AskPassword = wrong => wrong ? null : "x" });
            });
            Test("ZIP: yarım inmiş arşive dokunulmaz", () =>
            {
                string a = Pack(big, "zip", "-mm=Copy");
                using (var f = File.OpenWrite(a)) f.SetLength(200 * MB);
                Untouched(a, new Engine(a, Out(a)));
            });
            Test("ZIP: desteklenmeyen yönteme dokunulmaz", () =>
            {
                string a = Pack(mixed, "zip", "-mm=LZMA");
                Untouched(a, new Engine(a, Out(a)));
            });
            Test("ZIP: yer yetmiyorsa dokunulmaz", () =>
            {
                string a = Pack(big, "zip", "-mm=Copy");
                Untouched(a, new Engine(a, Out(a)) { FreeSpace = _ => 100 * MB });
            });
            foreach (var m in new[] { "Copy", "Deflate", "Deflate64" })
                Test("ZIP: duraklat, " + m, () => PausedStill(big, 100 * MB, "zip", "-mm=" + m, "-mx1"));
            Test("ZIP: duraklat, .zip.001 parçaları", () => PausedStill(big, 120 * MB, "zip", "-mm=Copy", "-v50m"));
            Test("ZIP: AES parolalı ve parçalı arşivde sık sık duraklat", () => PausedOften(mixed, "gizli", "zip", "-pgizli", "-mem=AES256", "-v7m"));
            Test("ZIP olmayan .zip dosyasına dokunulmaz", () =>
            {
                string a = Path.Combine(NewDir(), "sahte.zip");
                File.WriteAllText(a, new string('x', 5000));
                Untouched(a, new Engine(a, Out(a)));
            });
            Test("ZIP: başına veri eklenmiş arşiv", () =>
            {
                string a = Pack(mixed, "zip", "-mm=Deflate");
                var bytes = File.ReadAllBytes(a);
                using (var f = File.Create(a)) { f.Write(new byte[1234], 0, 1234); f.Write(bytes, 0, bytes.Length); }
                var e = new Engine(a, Out(a));
                e.Run();
                Same(mixed, e.Destination);
            });
            Test("ZIP: yarıda iptalde sıradaki dosyalar arşivde sağlam kalır", () =>
            {
                string s = Source("sirali", d => { for (int i = 0; i < 4; i++) Random(d, i + ".bin", 60 * MB, 20 + i); });
                string a = Pack(s, "zip", "-mm=Copy");
                Engine e = null;
                e = new Engine(a, Out(a)) { AfterChunk = () => { if (e.Stage == Stage.Extracting && e.Processed > 100 * MB) e.Cancel = true; } };
                Throws<OperationCanceledException>(e.Run);
                True(e.Destroyed, "henüz bir şey silinmemiş");
                True(Hash(Path.Combine(s, "0.bin")) == Hash(Path.Combine(e.Destination, "0.bin")), "çıkan dosya bozuk");
                using (var z = new ZipArchive(File.OpenRead(a)))
                    foreach (var n in new[] { "2.bin", "3.bin" })
                    {
                        string o = Path.Combine(root, "kalan.bin");
                        using (var i = z.GetEntry(n).Open()) using (var f = File.Create(o)) i.CopyTo(f);
                        True(Hash(o) == Hash(Path.Combine(s, n)), "kalan dosya okunamadı: " + n);
                    }
            });
            if (Environment.GetEnvironmentVariable("BUYUK") == "1")
            {
                string huge = Source("dev", d =>
                {
                    Random(d, "a.bin", MB, 8);
                    var b = new byte[64 * MB];
                    var rnd = new Random(9);
                    using (var f = File.Create(Path.Combine(d, "dev.bin"))) for (int i = 0; i < 80; i++) { rnd.NextBytes(b); f.Write(b, 0, b.Length); }
                    Random(d, "z.bin", MB, 10);
                });
                Test("ZIP64: 5 GB dosya", () => Streaming(huge, "zip", "-mm=Copy"));
            }
        }

        static void Shrinks(string archive, string chosen, string source)
        {
            string dir = Path.GetDirectoryName(archive);
            int most = 0, least = 99;
            Engine e = null;
            e = new Engine(chosen, Out(archive))
            {
                AfterChunk = () =>
                {
                    int n = Directory.GetFiles(dir).Length;
                    if (e.Stage == Stage.Verifying) True(n >= 6, "doğrulamada parça silindi");
                    else { most = Math.Max(most, n); least = Math.Min(least, n); }
                }
            };
            e.Run();
            True(most >= 6 && least == 1, "parçalar açılırken azalmadı: " + most + "→" + least);
            Same(source, e.Destination);
            True(Directory.GetFiles(dir).Length == 0, "parça kaldı");
        }

        /// <summary>Düz ZIP'i WinZip tarzı .z01, .z02, ..., .zip parçalarına böler; .zip'in yolunu döndürür.</summary>
        static string Spanned(string zip, int part)
        {
            var b = File.ReadAllBytes(zip);
            File.Delete(zip);
            void Put(int at, uint v, int n) { for (int i = 0; i < n; i++) b[at + i] = (byte)(v >> (8 * i)); }
            uint Get(int at) => BitConverter.ToUInt32(b, at);
            int end = b.Length - 22;
            int dir = (int)Get(end + 16), last = (b.Length + 4 - 1) / part;
            for (int p = dir; p < end; p += 46 + BitConverter.ToUInt16(b, p + 28) + BitConverter.ToUInt16(b, p + 30) + BitConverter.ToUInt16(b, p + 32))
            {
                uint at = Get(p + 42) + 4;
                Put(p + 34, at / (uint)part, 2);
                Put(p + 42, at % (uint)part, 4);
            }
            Put(end + 4, (uint)last, 2);
            Put(end + 6, (uint)((dir + 4) / part), 2);
            Put(end + 16, (uint)((dir + 4) % part), 4);
            var all = new byte[b.Length + 4];
            all[0] = (byte)'P'; all[1] = (byte)'K'; all[2] = 7; all[3] = 8;
            Buffer.BlockCopy(b, 0, all, 4, b.Length);
            for (int i = 0; i <= last; i++)
                using (var f = File.Create(i == last ? zip : Path.ChangeExtension(zip, ".z" + (i + 1).ToString("00"))))
                    f.Write(all, i * part, Math.Min(part, all.Length - i * part));
            return zip;
        }

        // ---------------------------------------------------------------- Senaryolar

        /// <summary>Açma boyunca arşiv + çıktının diskte kapladığı toplam alanı ölçer.</summary>
        static void Streaming(string source, params string[] options)
        {
            string a = Pack(source, options);
            long archive = new FileInfo(a).Length, peak = 0;
            Engine e = null;
            e = new Engine(a, Out(a))
            {
                AfterChunk = () =>
                {
                    if (e.Stage != Stage.Extracting) return;
                    long now = Native.AllocatedSize(a) + Directory.GetFiles(e.Destination, "*", SearchOption.AllDirectories).Sum(f => Native.AllocatedSize(f));
                    peak = Math.Max(peak, now);
                }
            };
            e.Run();
            Same(source, e.Destination);
            True(!File.Exists(a), "arşiv silinmedi");
            Console.WriteLine("     arşiv {0}, çıkan {1}, en yüksek toplam kullanım {2}, istenen boş alan {3}",
                Engine.Size(archive), Engine.Size(e.UnpackedSize), Engine.Size(peak), Engine.Size(e.RequiredSpace));
            True(peak < Math.Max(archive, e.UnpackedSize) + 64L * MB, "fazla alan kullanıldı");
            True(peak - archive <= e.RequiredSpace, "gereken alan hesabı düşük kaldı");
        }

        static void RoundTrip(string source, string password, params string[] options)
        {
            string a = Pack(source, options);
            var e = new Engine(a, Out(a)) { AskPassword = wrong => wrong ? null : password };
            e.Run();
            Same(source, e.Destination);
            True(Directory.GetFiles(Path.GetDirectoryName(a)).Length == 0, "arşiv silinmedi");
        }

        static void Untouched(string archive, Engine e)
        {
            string dir = Path.GetDirectoryName(archive);
            Dictionary<string, string> State() => Directory.GetFiles(dir).ToDictionary(f => f, Hash);
            var before = State();
            Exception ex = null;
            try { e.Run(); } catch (Exception x) { ex = x; }
            True(ex is RarException || ex is OperationCanceledException, "beklenen hata gelmedi: " + ex);
            True(!e.Destroyed && before.OrderBy(x => x.Key).SequenceEqual(State().OrderBy(x => x.Key)), "arşiv değişti");
        }

        // ---------------------------------------------------------------- Yardımcılar

        static void Test(string name, Action body)
        {
            if (seen++ % parts != part - 1) return;
            var sw = Stopwatch.StartNew();
            try { body(); Console.WriteLine("GEÇTİ  {0} ({1:0.0} s)", name, sw.Elapsed.TotalSeconds); }
            catch (Exception ex) { failed++; Console.WriteLine("KALDI  " + name + "\n       " + ex); }
            foreach (var d in Directory.GetDirectories(root, "t-*")) Wipe(d);
            Wipe(ResumeState.Folder);
        }

        static string Source(string name, Action<string> fill)
        {
            string d = Path.Combine(root, "kaynak-" + name);
            Directory.CreateDirectory(d);
            fill(d);
            return d;
        }

        static void Random(string dir, string name, int size, int seed)
        {
            string p = Path.Combine(dir, name);
            Directory.CreateDirectory(Path.GetDirectoryName(p));
            var b = new byte[size];
            new Random(seed).NextBytes(b);
            File.WriteAllBytes(p, b);
        }

        static string NewDir() => Directory.CreateDirectory(Path.Combine(root, "t-" + Guid.NewGuid().ToString("N").Substring(0, 8))).FullName;
        static string Out(string archive) => Path.Combine(Path.GetDirectoryName(archive), "cikti");

        /// <summary>İlk seçenek "zip" ise 7-Zip ile .zip, değilse WinRAR ile .rar üretir.</summary>
        static string Pack(string source, params string[] options)
        {
            bool zip = options[0] == "zip";
            string dir = NewDir();
            string a = Path.Combine(dir, zip ? "arşiv.zip" : "arşiv.rar");
            var info = new ProcessStartInfo(zip ? SevenZip : RarExe, (zip ? "a -tzip -bso0 -bsp0 " : "a -r -idq -ep1 ") +
                string.Join(" ", options.Skip(zip ? 1 : 0).Select(o => "\"" + o + "\"")) + " \"" + a + "\" \"" + source + "\\*\"")
            { UseShellExecute = false, CreateNoWindow = true };
            using (var p = Process.Start(info)) { p.WaitForExit(); True(p.ExitCode == 0, "arşivleyici hata verdi: " + p.ExitCode); }
            return File.Exists(a) ? a : Directory.GetFiles(dir).OrderBy(x => x).First();
        }

        static void Same(string expected, string actual)
        {
            List<string> Tree(string r) => Directory.GetFileSystemEntries(r, "*", SearchOption.AllDirectories).Select(x => x.Substring(r.Length)).OrderBy(x => x, StringComparer.Ordinal).ToList();
            var a = Tree(expected);
            True(a.SequenceEqual(Tree(actual)), "dosya listesi farklı");
            foreach (var f in a)
            {
                if (Directory.Exists(expected + f)) continue;
                True(Hash(expected + f) == Hash(actual + f), "içerik farklı: " + f);
                True(Math.Abs((File.GetLastWriteTimeUtc(expected + f) - File.GetLastWriteTimeUtc(actual + f)).TotalSeconds) < 1, "tarih farklı: " + f);
                True((File.GetAttributes(expected + f) & FileAttributes.ReadOnly) == (File.GetAttributes(actual + f) & FileAttributes.ReadOnly), "öznitelik farklı: " + f);
            }
        }

        static string Hash(string path)
        {
            using (var h = SHA256.Create())
            using (var f = File.OpenRead(path)) return BitConverter.ToString(h.ComputeHash(f));
        }

        /// <summary>Motorun o an açık tuttuğu dosyayı da okuyabilir.</summary>
        static string SharedHash(string path)
        {
            using (var h = SHA256.Create())
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) return BitConverter.ToString(h.ComputeHash(f));
        }

        /// <summary>Yalnızca testin kendi oluşturduğu klasörleri siler.</summary>
        static void Wipe(string dir)
        {
            if (!dir.StartsWith(root) || !Directory.Exists(dir)) return;
            foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(dir, true);
        }

        static void True(bool ok, string message) { if (!ok) throw new Exception(message); }
        static void Eq(string actual, string expected) => True(actual == expected, "beklenen " + expected + ", gelen " + actual);
        static void Throws<T>(Action a) where T : Exception
        {
            try { a(); } catch (T) { return; }
            throw new Exception(typeof(T).Name + " bekleniyordu");
        }
    }
}
