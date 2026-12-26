# Talkie

Windows için canlı konuşma çevirmeni. Discord aramalarını, oyunları ve videoları dinler, konuşulanı yazıya döker ve **kelime kelime** çevirir. Her şey kendi bilgisayarında çalışır: ses dışarı gönderilmez, hesap ya da abonelik gerekmez.

*A live speech translator for Discord calls, games and videos on Windows. Runs entirely on your own PC. Focused on Turkish, Russian and English. The interface is in Turkish.*

![Talkie penceresi](docs/pencere.png)

## Neler yapar

- **Discord kipi:** Aramadaki herkesi kendi adıyla yazar. Bot gerekmez; başkasının sunucusunda ve özel aramalarda da çalışır.
- **İki yönlü çeviri:** Onların sözleri senin dilinde, seninkiler onların dilinde yazılır. Bütün ekranını paylaşırsan onlar da okur.
- **Oyunun üstünde altyazı:** Tıklamaları geçiren, yeri ve boyutu ayarlanabilen bir pencere.
- **Masaüstü kipi:** Bir uygulamanın ya da bütün bilgisayarın sesini çevirir.
- **Sesli okuma:** İstersen çeviriler kulaklığına okunur.
- **Diller:** Türkçe, Rusça ve İngilizce için ayrı modeller. 15 dil daha eklenebilir.

![Altyazı](docs/altyazi.png)

## Kurulum

1. [Son sürümden](https://github.com/steamuck/talkie/releases/latest) `Talkie-1.0.0-win-x64.zip` dosyasını indir ve yazılabilir bir klasöre çıkar (Program Files olmasın).
2. `Talkie.exe` dosyasını çalıştır. İlk açılışta modelleri kendisi indirir: zorunlu kısım 640 MB, ekran kartın uygunsa toplam yaklaşık 3,3 GB. Zorunlular bitince kalanını atlayabilirsin.
3. **Başlat**'a bas.

Program imzalı olmadığı için Windows SmartScreen ilk açılışta uyarabilir.

**Gerekenler:** 64 bit Windows 10 (2004) ya da 11, AVX2 destekli işlemci. 8 GB bellek önerilir. Ekran kartı şart değildir; 6 GB ve üstü olanlarda biten cümleler ayrıca cilalanır.

Bütün ayrıntılar [kullanım kılavuzunda](KULLANIM.md).

## Bilinen sınırlar

- Discord sesleri karışık verir. **Aynı anda** konuşanların kelimeleri birbirine karışabilir ya da kaybolabilir, gelişmiş bağlantıda da.
- Altyazı, Discord'da yalnızca **bütün ekran** paylaşıldığında karşıya gider.
- Makine çevirisidir, hata yapar.

Konuşmaların yazıya döküldüğünü aramadakilere söyle: birçok ülkede bunun için izin gerekir.

## Kaynaktan derleme

.NET 10 SDK gerekir.

```powershell
dotnet test tests/Talkie.Tests -c Release
powershell -ExecutionPolicy Bypass -File tools/publish.ps1        # dist/Talkie klasörü
powershell -ExecutionPolicy Bypass -File tools/publish.ps1 -Zip   # sürüm paketi
```

| Klasör | İçinde |
| --- | --- |
| `src/Talkie` | Pencere, altyazı, ayarlar |
| `src/Talkie.Core` | Ses, Discord, tanıma, çeviri |
| `tests` | Testler |
| `tools` | Ölçüm aracı ve paketleme |

## Lisanslar

Kullanılan modellerin ve kitaplıkların lisansları [LISANSLAR.md](LISANSLAR.md) dosyasında. Bazı modellerin **ticari kullanım koşulları** vardır, önce onları oku.

Türkçe konuşma tanıma: **Powered by mihu**.
