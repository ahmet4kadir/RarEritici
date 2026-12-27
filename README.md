# RarEritici

**Türkçe** | [English](README.en.md)

RAR ya da ZIP arşivini açarken arşivin kendisini de siler. Böylece **arşiv + çıkan dosyalar için iki kat boş alan gerekmez**.

Örnek: 50 GB'lık bir arşivden 50 GB dosya çıkacaksa normalde 50 GB boş alan ister. RarEritici'ye birkaç yüz MB yeter.
Sıkıştırma oranı yüksekse aradaki fark kadar yer gerekir (50 GB arşivden 70 GB çıkıyorsa yaklaşık 20 GB).

Arayüz Türkçe ve İngilizcedir. İlk açılışta Windows'un görüntü dili kullanılır (Türkçe değilse İngilizce); dili pencereden
değiştirebilirsiniz, seçiminiz hatırlanır.

<table>
  <tr>
    <td><img src="docs/tr-1-light.png" alt="Açılış: arşivi sürükleyip bırakma alanı"></td>
    <td><img src="docs/tr-2-light.png" alt="Açmaya hazır ekranı"></td>
  </tr>
  <tr>
    <td><img src="docs/tr-3-light.png" alt="İlerleme ekranı"></td>
    <td><img src="docs/tr-4-light.png" alt="Sonuç ekranı"></td>
  </tr>
</table>

<details>
<summary>Koyu tema</summary>

<table>
  <tr>
    <td><img src="docs/tr-1-dark.png" alt="Açılış: arşivi sürükleyip bırakma alanı"></td>
    <td><img src="docs/tr-2-dark.png" alt="Açmaya hazır ekranı"></td>
  </tr>
  <tr>
    <td><img src="docs/tr-3-dark.png" alt="İlerleme ekranı"></td>
    <td><img src="docs/tr-4-dark.png" alt="Sonuç ekranı"></td>
  </tr>
</table>

</details>

## Kullanım

1. `RarEritici.exe`'yi açın, `.rar` ya da `.zip` dosyasını pencereye sürükleyin. Çok parçalı arşivde herhangi bir parça olur.
2. **Aç ve arşivi sil** düğmesine basıp onaylayın.

Gereksinim: 64 bit Windows 10/11. `UnRAR64.dll`, `RarEritici.exe` ile aynı klasörde kalmalıdır.

### ZIP desteği

- Sıkıştırma: sıkıştırmasız, Deflate, Deflate64. 4 GB'tan büyük dosyalar (ZIP64) desteklenir.
- Parola: AES-128/192/256 ve eski ZipCrypto.
- Parçalı: `.zip.001, .zip.002, …` ve `.z01, .z02, …, .zip`.
- BZip2, LZMA, Zstandard, XZ ve PPMd ile sıkıştırılmış ZIP'ler açılmaz; program bunu baştan söyler ve arşive dokunmaz.

## Dikkat

- **Arşiv kalıcı olarak silinir**, çöp kutusuna gitmez.
- Önce arşivin tamamı doğrulanır. Arşiv bozuksa, parça eksikse, parola yanlışsa ya da yer yetmiyorsa **hiçbir şey silinmez**.
  Doğrulama yüzünden işlem, normal açmanın yaklaşık iki katı sürer.
- Çıkarma başladıktan sonra iptal, çökme ya da elektrik kesintisi olursa henüz çıkarılmamış dosyalar **kurtarılamaz**.
  Yerine konamayacak tek kopyalar için kullanmayın.
- Disk çıkarma sırasında dolarsa program durup bekler; yer açılınca kendiliğinden sürer.
- **Duraklat** ile işlemi istediğiniz an durdurup kaldığı yerden sürdürebilirsiniz; bu sırada bilgisayar uyku moduna geçebilir.
- Simge durumuna küçültünce program bildirim alanına (saatin yanına) iner ve çalışmayı sürdürür. Simgeye tıklayınca pencere açılır,
  sağ tıklayınca duraklatılabilir. İş orada biterse klasör açılmaz, bildirim gelir.
- **Bu dosyayı bitir ve kapat**, eldeki dosya bitince işi kaydedip programı kapatır. Programı yeniden açınca kalanı doğrulayıp
  sıradaki dosyadan sürer. ZIP'te ve solid olmayan RAR5'te vardır; solid, dosya adları şifreli ya da eski biçim (RAR4) arşivlerde
  sonraki dosyalar bırakılıp açılamayacağı için düğme görünmez. Arşivi ve çıkan klasörü bu arada taşımayın.
- Sembolik bağlantılar, NTFS izinleri, alternatif veri akışları ve arşiv yorumu çıkarılmaz. Atlanan bağlantılar çıkan
  klasördeki `RarEritici-notlar.txt` (İngilizce arayüzde `RarEritici-notes.txt`) dosyasına yazılır.
- Arşiv OneDrive klasöründeyse OneDrive işlem sırasında dosyayı eşitlemeye çalışabilir. Büyük arşivleri OneDrive dışında açın.

## Nasıl çalışıyor?

| Durum | Alan nasıl geri kazanılır? |
|---|---|
| Tek parça, NTFS | Dosya *sparse* yapılır; okunan kısımların disk alanı 16 MB'lık adımlarla geri verilir. Dosya bitince silinir. |
| Çok parçalı | Biten parça hemen silinir (parçanın içinde de yukarıdaki yöntem uygulanır). |
| FAT32/exFAT | Sparse desteklenmez: yalnızca biten parçalar silinir. Tek parçalı arşivde kazanç olmaz. |
| Hedef başka diskte | Erken silmenin yararı yoktur; arşiv ancak her şey başarıyla bitince silinir. |

Açma işini RAR'da RARLAB'ın resmi `UnRAR64.dll` kütüphanesi yapar. Kütüphanenin kendi çıkarma modu hedef dosyanın tam boyutunu
baştan ayırdığı için kullanılmaz; veri bellekten alınıp program tarafından yazılır.
ZIP'i program kendisi okur: sondaki dosya listesi önce belleğe alınır, sonra arşiv baştan sona tek yönde açılır.

İş yarıda bırakılınca nerede kalındığı `%LocalAppData%\RarEritici` klasörüne yazılır (parola yazılmaz). RAR'da ayrıca arşivin başına,
silinmiş kısmı atlatan küçük bir kayıt konur; böylece kalan dosyalar WinRAR ile de açılabilir (7-Zip açamaz).

## Derleme ve test

.NET SDK (8 veya üstü) ile:

```
dotnet build src/RarEritici.csproj -c Release
dotnet build tests/Tests.csproj -c Release
tests\bin\Release\net48\Tests.exe
```

Testleri hızlandırmak için parçalara bölüp aynı anda çalıştırabilirsiniz: `Tests.exe %TEMP% 1/4`, `Tests.exe %TEMP% 2/4`, …

Testler gerçek arşivler üretir; bunun için WinRAR kurulu olmalıdır ve yaklaşık 1 GB geçici alan gerekir.
ZIP testleri için `SEVENZIP` ortam değişkeni `7z.exe` ya da `7za.exe` yolunu göstermelidir; yoksa atlanırlar. `BUYUK=1` ise 5 GB'lık
ZIP64 testi de çalışır (yaklaşık 11 GB geçici alan).

## Üçüncü taraf

`lib/UnRAR64.dll` © Alexander Roshal, ücretsiz dağıtılır; koşulları `lib/UnRAR-lisans.txt` dosyasındadır.
