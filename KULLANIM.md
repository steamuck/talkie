# Talkie kullanım kılavuzu

Talkie, konuşmaları anında yazıya döker ve kelime kelime çevirir. Türkçe, Rusça ve İngilizce için ayrı ayrı seçilmiş modeller kullanır, 15 dili daha destekler. Her şey bu bilgisayarda çalışır, ses dışarı gönderilmez.

`Talkie.exe` dosyasını çalıştır. Kurulum gerekmez. İlk açılışta modelleri kendisi indirir: zorunlu kısım 640 MB, ekran kartın uygunsa cilalama modeliyle birlikte yaklaşık 3,3 GB. Zorunlular bitince **Kalanı atla ve başla** diyebilirsin; atladığını sonra Ayarlar > Performans'tan indirirsin.

> Cilalama açıksa ilk iki açılışta ekran kartı sürücüsü 1-2 dakika arka planda hazırlık yapar ve bir işlemci çekirdeğini kullanır. Bu bir kez olur.

## Discord kipi: herkes kendi adıyla

**Başlat**'a bas, sonra her zamanki gibi bir ses kanalına ya da aramaya gir. Hesap, kimlik, izin, bot gerekmez. Başkasının sunucusunda ve özel aramalarda da çalışır. Discord'un masaüstü uygulaması gerekir, tarayıcıdaki Discord olmaz.

Talkie, Discord'a dokunmaz. Aramada kimlerin olduğunu ve kimin konuştuğunu ekrandaki Discord penceresinden okur: Windows'un ekran okuyucular için sunduğu yolla. Sesi de Discord'un hoparlöre verdiği sesten alır.

- **Discord görünürken** (bir kenarı bile yeter) konuşan kişi Discord'un yeşil işaretinden bilinir. Talkie bu sırada herkesin sesini öğrenir.
- **Discord arkada kaldığında, küçültüldüğünde ya da oyun tam ekranken** işaretler gelmez. Kişiler seslerinden tanınır. Yazı yine hemen akar, isim genellikle yarım saniye içinde yerine oturur; o ana kadar satırda "…" görürsün.
- **Discord görünürken hiç konuşmamış biri** "Bilinmeyen 1" gibi görünür. Discord'u açtığında o konuşurken kendiliğinden adını alır, eski satırları da düzelir. Beklemek istemezsen listede ona tıkla ve **Bu ses: …** ile kim olduğunu seç.
- **İki ekranın varsa** Discord'u ikinci ekranda açık bırakmak en iyi sonucu verir.
- **Aynı anda konuşanlar:** Discord sesleri karışık çalar. Üst üste binen kelimeler ilk konuşana yazılır, bazıları kaybolabilir. Bunun için aşağıdaki gelişmiş bağlantı var.
- **Grup aramalarında** Discord konuşan kişiyi dışarıya göstermez. Adlar listelenir ama seslerle eşleştirmeyi **Bu ses: …** ile senin yapman gerekir. İki kişilik özel aramada buna gerek yoktur.
- Öğrenilen sesler yalnızca bellekte durur, Talkie durunca silinir.
- Listedeki bir kişiye tıklayarak dilini sabitleyebilir ya da onu çeviriden çıkarabilirsin. Dili sabitlemek ilk cümleyi hızlandırır.
- Karşıdakiler, ekranını paylaşmadıkça Talkie'yi göremez. Konuşmaların yazıya döküldüğünü sen söyle: birçok ülkede bunun için izin gerekir.

### Gelişmiş bağlantı (isteğe bağlı)

Çoğu kişiye gerekmez. Üst üste konuşanları da ayırır, Discord hangi durumda olursa olsun kişiyi kesin bilir. Karşılığında Discord'a kayıtlı, sana ait bir uygulama numarası ister:

1. [Geliştirici sayfasını](https://discord.com/developers/applications) aç. **Discord masaüstü uygulamasında açık olan hesapla** gir, yoksa Discord izin vermez.
2. **New Application** ile bir uygulama oluştur.
3. **OAuth2** sekmesinde **Public Client**'ı aç, **Redirects** bölümüne `http://127.0.0.1` ekle ve kaydet.
4. Talkie'de Ayarlar > Discord > **Gelişmiş bağlantı**'yı aç, **General Information** sekmesindeki **Application ID**'yi yapıştır.
5. **Başlat**'a bas, Discord'da açılan pencerede **Yetkilendir**'e bas.

Bu yolda Talkie herkese hafifçe farklı bir yön verir, sesler sağdan soldan gelir. Talkie kapanınca yönler eski haline döner.

## Masaüstü kipi: oyun, video, başka görüşmeler

**Neyi dinleyelim?** listesinden bir uygulama ya da bütün bilgisayar sesini seç, **Başlat**'a bas. Bu kipte sesler tek kanaldan gelir, kişi adları ayrılamaz. Diller cümle cümle algılanır.

## Oyunun üstünde altyazı

Altyazı penceresine tıklanmaz, tıklamalar oyuna geçer. Yerini Ayarlar > Altyazı penceresi > **Yerleştir** ile seç. Oyun **kenarlıksız pencere** kipinde olmalı: tam ekran kipindeki oyunlar üstlerine pencere çizdirmez.

| Kısayol | İş |
| --- | --- |
| Ctrl + Alt + T | Başlat / durdur |
| Ctrl + Alt + O | Altyazıyı aç / kapat |

## Diller

Türkçe, Rusça ve İngilizcenin kendi modelleri vardır. Talkie ilk kelimelerden hangi dilin konuşulduğunu bulur, biri bir cümleden sonra dil değiştirirse onu da yakalar.

Başka bir dil (Almanca, Fransızca, Ukraynaca…) eklersen Talkie bir sonraki başlatmada 710 MB'lık ek bir model ister. O dillerde metin, Türkçe, Rusça ve İngilizcedeki kadar isabetli olmayabilir.

Hiç anlaşılmayan, çok boğuk bir ses için Talkie uydurma bir cümle yazmaz, satırı boş geçer.

## Kendi sözlerin: karşındakiler seni kendi dillerinde okur

Discord kipinde sen konuşurken Talkie mikrofonunu da dinler. Sözlerin karşındakilerin dilinde, onların sözleri senin dilinde yazılır. Açıp kapatmak için soldaki **Benim sözlerimi de çevir** anahtarını kullan. Ses bilgisayarından çıkmaz.

**Karşındakilerin okuması için ekranını paylaş:**

1. Discord'da **Ekranını Paylaş**'a bas ve **bütün ekranını** seç. Altyazı ayrı bir penceredir: yalnızca oyunu ya da başka bir pencereyi paylaşırsan altyazı onlara gitmez.
2. İki ekranın varsa altyazının durduğu ekranı paylaş. Yerini Ayarlar > Altyazı penceresi > **Yerleştir** ile değiştirirsin.
3. Bütün ekranını göstermek istemezsen Talkie'nin kendi penceresini paylaş. Bütün satırlar orada da akar.

**Hangi dilde yazılır?** Talkie, kimin hangi dili konuştuğunu duydukça dili kendisi seçer. Aramada iki yabancı dil konuşuluyorsa çevirin ikisinde de, alt alta yazılır (en fazla iki dil). Karşındakiler daha konuşmadıysa Ayarlar > Benim sesim > **Daha kimse konuşmadıysa** dilini kullanır. Gelişmiş bağlantıda kişilerin son konuştuğu dil hatırlanır. Dili kendin sabitlemek istersen aynı yerde **Hangi dilde yazılsın**'ı değiştir.

- Discord'da kendini susturduğunda Talkie de seni dinlemez. Gelişmiş bağlantı kapalıysa bunun için Discord'un görünür olması gerekir.
- **Bas-konuş** kullanıyorsan dikkat: Talkie tuşa basmadığın anlarda söylediklerini de duyar ve ekrana yazar. Bunu istemiyorsan Discord'da kendini sustur ya da anahtarı kapat.
- **Kulaklık en iyi sonucu verir.** Hoparlör kullanıyorsan Talkie, mikrofonuna geri dönen sesleri ayıklar. Ama biri konuşurken sen de konuşursan bazı kelimelerin kaybolabilir.
- Masaüstü kipi için ayrı bir anahtar vardır ve kapalı gelir: tek başına video izlerken mikrofonunun dinlenmesi gerekmez.

Çevirin yazı yerine ses olarak da gidebilir: Ayarlar > Benim sesim > **Çeviri nereye gitsin** > sanal mikrofon. Sonra oyunda ya da Discord'da mikrofon olarak sanal kabloyu seç. Steam kuruluysa "Steam Streaming Microphone" hazır gelir. Yoksa [VB-CABLE](https://vb-audio.com/Cable/) ücretsizdir. İki dil varsa yalnızca ilki seslendirilir.

## Performans

Otomatik ayar bilgisayarı açılışta ölçer:

| Bilgisayar | Ne yapar |
| --- | --- |
| 6 GB ve üstü, boş belleği yeterli ekran kartı | Tanıma ve çeviri işlemcide, cilalama ekran kartında |
| Daha küçük, dolu ya da tümleşik ekran kartı, kartsız | Tanıma ve çeviri işlemcide, cilalama kapalı |
| 4 iş parçacıklı eski işlemci | Aynısı, tek iş parçacığıyla ve daha seyrek adımlarla |

Türkçe, Rusça ve İngilizce tanıma ekran kartına hiç yük bindirmez, oyuna kalır. İşlemcinin AVX2 desteklemesi gerekir (2013 ve sonrası Intel, 2015 ve sonrası AMD işlemcilerin çoğu). 8 GB bellek önerilir. Oyun ekran kartını zorluyorsa Ayarlar > Performans'tan **Biten cümleyi cilala**'yı kapat, yaklaşık 2 GB ekran kartı belleği boşalır.

## Oyun terimleri

`assets/glossary.json` oyun argosunu içerir. Yeni satır ekleyebilirsin: her dil için söylenişleri yaz, ilk yazdığın çeviride kullanılır. Sondaki `*` ekleri de kapsar. Değişiklik bir sonraki başlatmada geçerli olur.

## Sorun giderme

- **Karşındakiler altyazıyı görmüyor:** Discord'da tek bir pencereyi değil, bütün ekranı paylaş. Altyazının açık ve paylaştığın ekranda olduğuna bak.
- **Kendi sözlerin hiç yazılmıyor:** Ayarlar > Benim sesim > **Mikrofon**'da Discord'da kullandığın mikrofonu seç.
- **Hiçbir şey çıkmıyor:** Masaüstü kipinde uygulamada ses çalarken listeyi yeniden aç. Discord kipinde solda kanalın adını görmelisin.
- **"Discord penceresini bir kez öne getir":** Discord, içeriğini diğer programlara ancak ekranda bir kez göründükten sonra açar. Simge durumundaysa tıklayıp aç, sonra kapatabilirsin.
- **"Discord penceresi okunamadı":** Discord'un Ayarlar sayfası açıksa kapat. Sürerse Discord güncellenip iç adlarını değiştirmiş olabilir; bu adlar `assets/discord.json` dosyasındadır. O arada Masaüstü kipinde Discord'u seç: çeviri sürer, kişi adları olmaz.
- **Gelişmiş bağlantıda "Discord izin vermedi":** Uygulama, Discord'da açık olandan başka bir hesapla oluşturulmuş. Ya doğru hesapla yeniden oluştur ya da gelişmiş bağlantıyı kapat.
- **Gelişmiş bağlantıda "Discord sesleri sağa sola yerleştirmedi":** Discord'un ses ayarlarını aynı anda tek bir program yönetebilir. Stream Deck gibi bir program Discord'a bağlıysa kapatıp Talkie'yi yeniden başlat.
- **Yanlış dil algılanıyor:** Ayarlar > Kanalda konuşulan diller bölümünde yalnızca gerçekten konuşulanları bırak ya da kişiye tıklayıp dili sabitle.
- **Ekran kartı hatası:** Talkie kendiliğinden işlemciye geçer. Kalıcı olması için Ayarlar > Çalışma yeri > Yalnızca işlemci.
- **Bir kişi hiç yazıya dökülmüyor:** Talkie kısık mikrofonları kendiliğinden yükseltir, ama ses Discord'da da zor duyuluyorsa kişinin Discord'daki ses düzeyini artır.
- Ayarlar `data/ayarlar.json`, olası hatalar `data/hata.log` dosyasındadır.

---

Türkçe konuşma tanıma: **Powered by mihu**. Bütün parçalar ve lisansları `LISANSLAR.md` dosyasında.
