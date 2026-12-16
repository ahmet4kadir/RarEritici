using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace RarEritici
{
    /// <summary>
    /// Gerçek RAR arşivleriyle uçtan uca testler. Arşivleri üretmek için WinRAR'ın Rar.exe'si gerekir.
    /// Kullanım: Tests.exe [boş çalışma klasörü]   (çıkış kodu = başarısız test sayısı)
    /// </summary>
    static class Tests
    {
        const string RarExe = @"C:\Program Files\WinRAR\Rar.exe";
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
            }
            finally { Wipe(root); }
            Console.WriteLine(failed == 0 ? "\nHEPSİ GEÇTİ" : "\n" + failed + " TEST BAŞARISIZ");
            return failed;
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
            True(Directory.GetFiles(Path.GetDirectoryName(a), "*.rar").Length == 0, "arşiv silinmedi");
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

        static string Pack(string source, params string[] options)
        {
            string dir = NewDir();
            string a = Path.Combine(dir, "arşiv.rar");
            var info = new ProcessStartInfo(RarExe, "a -r -idq -ep1 " + string.Join(" ", options.Select(o => "\"" + o + "\"")) + " \"" + a + "\" \"" + source + "\\*\"")
            { UseShellExecute = false, CreateNoWindow = true };
            using (var p = Process.Start(info)) { p.WaitForExit(); True(p.ExitCode == 0, "Rar.exe hata verdi: " + p.ExitCode); }
            return File.Exists(a) ? a : Directory.GetFiles(dir, "*.rar").OrderBy(x => x).First();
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
