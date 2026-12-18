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
    /// Kullanım: Tests.exe [boş çalışma klasörü]   (çıkış kodu = başarısız test sayısı)
    /// </summary>
    static class Tests
    {
        const string RarExe = @"C:\Program Files\WinRAR\Rar.exe";
        static readonly string SevenZip = Environment.GetEnvironmentVariable("SEVENZIP");
        const int MB = 1 << 20;
        static string root;
        static int failed;

        static int Main(string[] args)
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            root = Path.Combine(args.Length > 0 ? Path.GetFullPath(args[0]) : Path.GetTempPath(), "RarEriticiTest-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(root);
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
                if (File.Exists(SevenZip)) ZipTests(big, mixed);
                else Console.WriteLine("ATLANDI  ZIP testleri (SEVENZIP ayarlı değil)");
            }
            finally { Wipe(root); }
            Console.WriteLine(failed == 0 ? "\nHEPSİ GEÇTİ" : "\n" + failed + " TEST BAŞARISIZ");
            return failed;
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
            var sw = Stopwatch.StartNew();
            try { body(); Console.WriteLine("GEÇTİ  {0} ({1:0.0} s)", name, sw.Elapsed.TotalSeconds); }
            catch (Exception ex) { failed++; Console.WriteLine("KALDI  " + name + "\n       " + ex); }
            foreach (var d in Directory.GetDirectories(root, "t-*")) Wipe(d);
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
