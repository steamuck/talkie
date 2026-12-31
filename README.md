# Talkie

Windows için canlı konuşma çevirmeni. Discord aramalarını, oyunları ve videoları dinler, konuşulanı yazıya döker ve daha cümle bitmeden **kelime kelime** çevirir. Her şey kendi bilgisayarında çalışır: ses dışarı gönderilmez, hesap ya da abonelik gerekmez.

*[English below](#in-english)*

![Talkie penceresi](docs/pencere.png)

## Neler yapar

- **Discord:** Aramadaki herkesi kendi adıyla yazar. Bot gerekmez; başkasının sunucusunda ve özel aramalarda da çalışır.
- **Masaüstü:** Oyunları, videoları ve başka programlardaki görüşmeleri, her programı ayrı ayrı çevirir. Discord ile **aynı anda** çalışır.
- **Herkes kendi satırında:** İki kişi üst üste konuşunca seslerini birbirinden ayırır ve her sözü söyleyenin satırına yazar. Bir videodaki ya da oyundaki sesleri de ayrı ayrı yazar.
- **Benim sözlerim:** Sen konuşunca sözlerin karşındakilerin dilinde yazılır. Bütün ekranını paylaşırsan onlar da okur.
- **Altyazı:** Oyunun üzerinde durur, tıklamaları geçirir. Her kaynak kendi yerinde: örneğin Discord solda, oyun sağda.
- **13 dil:** Türkçe, İngilizce, Almanca, Fransızca, İspanyolca, Portekizce, Rusça, Ukraynaca, İtalyanca, Lehçe, Çince, Japonca, Korece. Pencere de bu 13 dilde.
- **Dört güç düzeyi:** Zayıf bilgisayarlar için Hafif'ten güçlüler için Azami'ye. Çeviriyi hepsinde aynı model yapar.
- **Sesli okuma:** İstersen çeviriler kulaklığına okunur.

![Altyazı](docs/altyazi.png)

## Kurulum

1. [Son sürümden](https://github.com/steamuck/talkie/releases/latest) `win-x64.zip` dosyasını indir ve yazılabilir bir klasöre çıkar (Program Files olmasın).
2. `Talkie.exe` dosyasını çalıştır, dillerini seç. Yalnızca o dillerin modelleri iner: Türkçe, Rusça ve İngilizce için düzeye göre 640-950 MB. En iyi kalite için olan ek modeller (500 MB, güçlü ekran kartında ayrıca 4 GB) sen kullanırken arka planda iner, istemezsen kapatırsın.
3. **Başlat**'a bas.

Program imzalı olmadığı için Windows SmartScreen ilk açılışta uyarabilir.

**Gerekenler:** 64 bit Windows 10 (2004) ya da 11, AVX2 destekli işlemci. 8 GB bellek önerilir. Ekran kartı şart değildir. Varsa Yüksek ve Azami düzeyde yardım eder: 4 GB'lık kart biten cümleyi ikinci kez dinler, 6 GB'lık ayrıca iyileştirir.

Bütün ayrıntılar [kullanım kılavuzunda](KULLANIM.md).

## Bilinen sınırlar

- Üç ve daha çok kişi **aynı anda** konuşursa ya da bir ses henüz hiç tek başına duyulmadıysa bazı kelimeler kaçabilir. Yanlış kişiye yazılan sözü sağ tıkla düzeltebilirsin, Talkie bundan öğrenir.
- Altyazı, Discord'da yalnızca **bütün ekran** paylaşıldığında karşıya gider.
- Tam ekran kipindeki oyunların üzerine altyazı çıkamaz, oyun kenarlıksız pencerede olmalıdır.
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
| `src/Talkie.Core` | Ses, Discord, tanıma, çeviri, 13 dilin metinleri |
| `native`, `assets` | Hazır kitaplıklar ve küçük modeller |
| `tests` | Testler |
| `tools` | Ölçüm aracı ve paketleme |

## Lisanslar

Kullanılan modellerin ve kitaplıkların lisansları [LISANSLAR.md](LISANSLAR.md) dosyasında. Bazı modellerin **ticari kullanım koşulları** vardır, önce onları oku.

Türkçe konuşma tanıma: **Powered by mihu** ve **[Powered by balbal](https://github.com/erayyap/balbal)**.

## In English

Talkie is a live speech translator for Discord calls, games and videos on Windows. It writes down what is said and translates it word by word, before the sentence is finished. Everything runs on your own PC.

- **Discord:** everybody in the call with their name, without a bot.
- **Desktop:** games, videos and other calls, each program separately, and at the same time as Discord.
- **Everybody on their own line:** when people talk at once, their voices are taken apart, in Discord and in every other program.
- **My words:** what you say appears in the language of the others, who can read it when you share your screen.
- **Subtitles** above your game, each source in its own place.
- **13 languages,** for speech, translation and the window: English, Turkish, German, French, Spanish, Portuguese, Russian, Ukrainian, Italian, Polish, Chinese, Japanese, Korean.
- **Four performance levels,** all with the same translation model.

Unpack the [latest release](https://github.com/steamuck/talkie/releases/latest) into a folder you can write to and run `Talkie.exe`. It downloads the models for the languages you choose, for example 640 to 950 MB for Turkish, Russian and English; optional ones for the best quality follow in the background. You need 64-bit Windows 10 (2004) or 11 and a processor with AVX2; a graphics card is optional. More in the [guide](GUIDE.md); some models have [terms for commercial use](LISANSLAR.md#the-special-terms-in-english).
