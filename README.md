# RarEritici

RAR arşivini açarken arşivin kendisini de siler. Böylece **arşiv + çıkan dosyalar için iki kat boş alan gerekmez**.

Örnek: 50 GB'lık bir arşivden 50 GB dosya çıkacaksa normalde 50 GB boş alan ister. RarEritici'ye birkaç yüz MB yeter.
Sıkıştırma oranı yüksekse aradaki fark kadar yer gerekir (50 GB arşivden 70 GB çıkıyorsa yaklaşık 20 GB).

## Kullanım

1. `RarEritici.exe`'yi açın, `.rar` dosyasını pencereye sürükleyin. Çok parçalı arşivde herhangi bir parça olur.
2. **Aç ve arşivi sil** düğmesine basıp onaylayın.

Gereksinim: 64 bit Windows 10/11. `UnRAR64.dll`, `RarEritici.exe` ile aynı klasörde kalmalıdır.

## Dikkat

- **Arşiv kalıcı olarak silinir**, çöp kutusuna gitmez.
- Önce arşivin tamamı doğrulanır. Arşiv bozuksa, parça eksikse, parola yanlışsa ya da yer yetmiyorsa **hiçbir şey silinmez**.
  Doğrulama yüzünden işlem, normal açmanın yaklaşık iki katı sürer.
- Çıkarma başladıktan sonra iptal, çökme ya da elektrik kesintisi olursa henüz çıkarılmamış dosyalar **kurtarılamaz**.
  Yerine konamayacak tek kopyalar için kullanmayın.
- Disk çıkarma sırasında dolarsa program durup bekler; yer açılınca kendiliğinden sürer.
- Sembolik bağlantılar, NTFS izinleri, alternatif veri akışları ve arşiv yorumu çıkarılmaz. Atlanan bağlantılar çıkan
  klasördeki `RarEritici-notlar.txt` dosyasına yazılır.
- Arşiv OneDrive klasöründeyse OneDrive işlem sırasında dosyayı eşitlemeye çalışabilir. Büyük arşivleri OneDrive dışında açın.

## Nasıl çalışıyor?

| Durum | Alan nasıl geri kazanılır? |
|---|---|
| Tek parça, NTFS | Dosya *sparse* yapılır; okunan kısımların disk alanı 16 MB'lık adımlarla geri verilir. Dosya bitince silinir. |
| Çok parçalı | Biten parça hemen silinir (parçanın içinde de yukarıdaki yöntem uygulanır). |
| FAT32/exFAT | Sparse desteklenmez: yalnızca biten parçalar silinir. Tek parçalı arşivde kazanç olmaz. |
| Hedef başka diskte | Erken silmenin yararı yoktur; arşiv ancak her şey başarıyla bitince silinir. |

Açma işini RARLAB'ın resmi `UnRAR64.dll` kütüphanesi yapar. Kütüphanenin kendi çıkarma modu hedef dosyanın tam boyutunu
baştan ayırdığı için kullanılmaz; veri bellekten alınıp program tarafından yazılır.

## Derleme ve test

.NET SDK (8 veya üstü) ile:

```
dotnet build src/RarEritici.csproj -c Release
dotnet build tests/Tests.csproj -c Release
tests\bin\Release\net48\Tests.exe
```

Testler gerçek arşivler üretir; bunun için WinRAR kurulu olmalıdır ve yaklaşık 1 GB geçici alan gerekir.

## Üçüncü taraf

`lib/UnRAR64.dll` © Alexander Roshal, ücretsiz dağıtılır; koşulları `lib/UnRAR-lisans.txt` dosyasındadır.
