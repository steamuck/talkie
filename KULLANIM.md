# Talkie kullanım kılavuzu

*English version: [GUIDE.md](GUIDE.md)*

Talkie, çevrende konuşulanı anında yazıya döker ve kelime kelime çevirir. 13 dil bilir: Türkçe, İngilizce, Almanca, Fransızca, İspanyolca, Portekizce, Rusça, Ukraynaca, İtalyanca, Lehçe, Çince, Japonca ve Korece. Her şey bu bilgisayarda çalışır, hiçbir ses dışarı gönderilmez.

## İlk açılış

`Talkie.exe` dosyasını çalıştır. Kurulum gerekmez. Üç soru gelir: hangi dilde okumak istediğin, çevrende hangi dillerin konuşulduğu ve nelerin çevrileceği. Sonra **İndir ve başla**'ya bas.

- Yalnızca seçtiğin dillerin modelleri iner. Çalışmak için gerekenler inince Talkie hemen başlar. **En iyi kalite için** olanlar sen kullanırken arka planda iner ve konuşma durduğunda kendiliğinden devreye girer.
- **Ne kadar az dil seçersen o kadar iyi.** Talkie daha hızlı karar verir, daha az karıştırır, daha az bellek kullanır. Dilleri sonradan Canlı sayfasında **Değiştir** ile değiştirirsin.
- İndirme yarıda kalırsa kaldığı yerden sürer.

> Cümleleri ekran kartında iyileştirme açıksa ilk açılışlarda ekran kartı sürücüsü 1-2 dakika arka planda hazırlık yapar. Bu bir kez olur.

## Üç kaynak, aynı anda

Canlı sayfasının solunda üç anahtar var. İstediğini, istediğin an, Talkie çalışırken de açıp kapatırsın.

| Kaynak | Ne çevirir |
| --- | --- |
| **Discord** | Aramadaki herkesi kendi adıyla |
| **Masaüstü** | Oyunları, videoları ve başka programlardaki görüşmeleri; her programı ve içinde konuşan her sesi ayrı ayrı |
| **Benim sözlerim** | Mikrofonunu, karşındakilerin diline |

**Masaüstü** açıkken ses çıkaran programlar listede belirir. **Tüm programlar** hepsini çevirir, yanındaki anahtarla tek tek kapatırsın. **Seçtiklerim** yalnızca açtıklarını çevirir. Müzik programları kapalı gelir. Discord anahtarı açıkken Discord'un sesi burada ikinci kez çevrilmez.

Sağdaki listede **Tümü**, **Discord**, **Masaüstü** ve **Ben** ile süzebilir, konuşmayı metin ya da altyazı dosyası (SRT) olarak kaydedebilirsin.

**Mesaj kopyalama:** Biten bir mesajın yazısını fareyle seçip Ctrl + C'ye bas ya da sağ tıklayıp neyi kopyalayacağını seç. Fare mesajın üzerindeyken saatin yanında çıkan düğme çeviriyi tek tıkla kopyalar.

## Herkes kendi satırında

Discord da programlar da bütün sesleri karışık çalar. İki kişi üst üste konuşmaya başladığı anda Talkie sesleri birbirinden ayırır ve herkesin sözünü kendi satırına yazar. Discord'dakiler kendi adıyla görünür. Bir videoda, oyunda ya da görüşmede konuşanlar "Chrome · 1", "Chrome · 2" gibi numara ve ayrı renk alır.

- **Tek kişi konuşurken** hiçbir şey değişmez: yazı aynı hızda gelir. Ayırma yalnızca sesler üst üste bindiğinde çalışır ve o sözler yaklaşık bir saniye daha geç görünür.
- **Talkie sesleri dinledikçe tanır.** En zor an başlangıçtır: tek başına hiç duyulmamış bir sesi ayırmak da tanımak da daha güçtür. Ses tanındıkça yanlış yazılmış eski satırlar kendiliğinden doğru kişiye geçer.
- **Bir söz yanlış kişiye yazıldıysa** mesaja sağ tıkla ve **Bunu kim söyledi?** altından doğru kişiyi seç. Programlarda, henüz fark edilmemiş bir ses için **Başka biri**'ni seç. Talkie bundan öğrenir: o ses bundan sonra daha iyi tanınır.
- **"Bilinmeyen 1" gibi adsız bir ses** için soldaki listede ona sağ ya da sol tıkla ve **Bu kim?** altından kişiyi seç. O sesin bütün satırları, eskileri de, o kişinin olur.
- **Ayarlar > Konuşanlar** ayırmayı açar, kapatır ya da programlarda kullanmaz. **Otomatik**'te Talkie, bilgisayarın yetişemiyorsa ayırmayı kendiliğinden bırakır. Aynı sayfa, bilgisayarının sesleri ne kadar hızlı ayırdığını gösterir.
- Sesler yalnızca bellekte tutulur, Talkie durunca silinir.

## Altyazının yeri

**Altyazı** sayfasında her kaynağın ekranda nerede duracağını seçersin:

- **Hepsi bir arada:** tek pencere, altta ortada.
- **Solda ve sağda:** Discord ve sen solda, masaüstü sağda. İki kaynak birden açıkken kendiliğinden bu olur.
- **Üstte ve altta:** masaüstü üstte, Discord altta.
- **Kendi düzenim:** haritadaki parçaları istediğin yere sürükle.

**Elle yerleştir** gerçek pencereleri ekranında gösterir. Sürükleyerek taşır, köşesinden boyutlandırırsın. Yazı boyutunu, arka planı, satır sayısını ve ekranda kalma süresini de burada ayarlarsın.

Altyazı tıklamaları oyuna geçirir. Oyun **kenarlıksız pencere** kipinde olmalı: tam ekran kipindeki oyunlar üstlerine pencere çizdirmez.

| Kısayol | İş |
| --- | --- |
| Ctrl + Alt + T | Başlat / durdur |
| Ctrl + Alt + O | Altyazıyı aç / kapat |

## Performans düzeyleri

Ayarlar > **Performans**. Çeviriyi her düzeyde **aynı model** yapar, düşük düzeyde çeviri kalitesi düşmez. Düzey, sözlerin ne kadar erken göründüğünü ve ne kadar dikkatli dinlendiğini değiştirir.

| Düzey | Kimin için | İlk sözler | Yenilenme | İşlemci | Bellek |
| --- | --- | --- | --- | --- | --- |
| **Hafif** | Zayıf bilgisayarlar, ağır oyunlar | 1,1 sn | 0,6 sn'de bir | %3-5 | 2,5 GB |
| **Dengeli** | Çoğu bilgisayar | 0,9 sn | 0,4 sn'de bir | %3-8 | 2,5 GB |
| **Yüksek** | 6 çekirdekli işlemci ve üstü | 0,8 sn | 0,3 sn'de bir | %5-17 | 2,5-4,5 GB |
| **Azami** | Güçlü bilgisayarlar ya da başka bir şey çalışmıyorken | 0,7 sn | 0,2 sn'de bir | %6-27 | 2,5-4,5 GB |

*6 çekirdekli bir Ryzen 5 5600X üzerinde, Türkçe, Rusça ve İngilizce seçiliyken ölçüldü. İşlemci yüzdesi, bir kişi hiç durmadan konuşurken bütün işlemcinin ne kadarının kullanıldığıdır; aynı anda üç kişi konuşursa iki üç katına çıkar, herkes susunca sıfıra iner. Sesleri birbirinden ayırmak, yalnızca üst üste konuşulduğu sürece, Hafif'te %6, Azami'de %17'ye kadar daha ister. İlk sözler, kişi konuşmaya başladıktan ne kadar sonra yazıldıklarıdır.*

- **Otomatik** bilgisayarına uyanı seçer.
- **Ekran kartını kullan:** kart, biten cümleyi ikinci kez dinler. **Otomatik**'te Talkie, oyunun kartın belleğine ihtiyaç duyarsa kendiliğinden yer açar ve oyun kapanınca geri döner. **Açık** ve **Azami**'de hep kartta kalır.
- **Biten cümleyi iyileştir:** cümle bitince daha büyük bir model onu daha doğal bir çeviriyle değiştirir. Yaklaşık 2 GB ekran kartı belleği ister.
- Artık gerekmeyen modelleri aynı sayfanın altından silebilirsin.

**Gerekenler:** 64 bit Windows 10 (2004) ya da 11 ve AVX2 destekli bir işlemci (2013 sonrası Intel, 2015 sonrası AMD işlemcilerin çoğu). 8 GB bellek önerilir. Ekran kartı şart değildir.

## Discord: herkes kendi adıyla

**Başlat**'a bas, sonra her zamanki gibi bir ses kanalına ya da aramaya gir. Hesap, kimlik, izin, bot gerekmez. Başkasının sunucusunda ve özel aramalarda da çalışır. Discord'un masaüstü uygulaması gerekir, tarayıcıdaki Discord olmaz.

Talkie, Discord'a dokunmaz. Aramada kimlerin olduğunu ve kimin konuştuğunu ekrandaki Discord penceresinden okur: Windows'un ekran okuyucular için sunduğu yolla. Sesi de Discord'un hoparlöre verdiği sesten alır.

- **Discord görünürken** (bir kenarı bile yeter) konuşan kişi Discord'un yeşil işaretinden bilinir. Talkie bu sırada herkesin sesini öğrenir.
- **Discord arkada kaldığında, küçültüldüğünde ya da oyun tam ekranken** işaretler gelmez ya da seyrek gelir. Kişiler o zaman en çok seslerinden tanınır. Yazı yine hemen akar, isim genellikle yarım saniye içinde yerine oturur; o ana kadar satırda "…" görürsün.
- **Discord görünürken hiç konuşmamış biri** "Bilinmeyen 1" gibi görünür. Discord'u açtığında o konuşurken kendiliğinden adını alır, eski satırları da düzelir. Beklemek istemezsen listede ona sağ tıkla ve **Bu kim?** altından seç.
- **İki ekranın varsa** Discord'u ikinci ekranda açık bırakmak en iyi sonucu verir.
- **Aynı anda konuşanlar** birbirinden ayrılır, bkz. [Herkes kendi satırında](#herkes-kendi-satırında). En iyi sonuç, Discord görünürken ve herkes en az bir kez tek başına konuştuktan sonra gelir.
- **Grup aramalarında** Discord konuşan kişiyi dışarıya göstermez. Adlar listelenir ama seslerle eşleştirmeyi **Bu kim?** ile senin yapman gerekir. İki kişilik özel aramada buna gerek yoktur.
- Listedeki bir kişiye tıklayarak dilini sabitleyebilir ya da onu çeviriden çıkarabilirsin. Dili sabitlemek ilk cümleyi hızlandırır.
- Karşıdakiler, ekranını paylaşmadıkça Talkie'yi göremez. Konuşmaların yazıya döküldüğünü sen söyle: birçok ülkede bunun için izin gerekir.

### Gelişmiş bağlantı (isteğe bağlı)

Çoğu kişiye gerekmez. Discord kimin konuştuğunu, penceresi hangi durumda olursa olsun kendisi bildirir. Karşılığında Discord'a kayıtlı, sana ait bir uygulama numarası ister:

1. [Geliştirici sayfasını](https://discord.com/developers/applications) aç. **Discord masaüstü uygulamasında açık olan hesapla** gir, yoksa Discord izin vermez.
2. **New Application** ile bir uygulama oluştur.
3. **OAuth2** sekmesinde **Public Client**'ı aç, **Redirects** bölümüne `http://127.0.0.1` ekle ve kaydet.
4. Talkie'de Ayarlar > Discord > **Gelişmiş bağlantı**'yı aç, **General Information** sekmesindeki **Application ID**'yi yapıştır.
5. **Başlat**'a bas, Discord'da açılan pencerede **Yetkilendir**'e bas.


## Kendi sözlerin: karşındakiler seni kendi dillerinde okur

**Benim sözlerim** açıkken Talkie mikrofonunu da dinler. Sözlerin karşındakilerin dilinde, onların sözleri senin dilinde yazılır. Ses bilgisayarından çıkmaz. Discord açıksa yalnızca bir aramadayken dinler.

**Karşındakilerin okuması için ekranını paylaş:**

1. Discord'da **Ekranını Paylaş**'a bas ve **bütün ekranını** seç. Altyazı ayrı bir penceredir: yalnızca oyunu ya da başka bir pencereyi paylaşırsan altyazı onlara gitmez.
2. İki ekranın varsa altyazının durduğu ekranı paylaş. Yerini Altyazı > **Elle yerleştir** ile değiştirirsin.
3. Bütün ekranını göstermek istemezsen Talkie'nin kendi penceresini paylaş. Bütün satırlar orada da akar.

**Hangi dilde yazılır?** Canlı sayfasındaki **Benim sözlerim** kartında, eklediğin dillerden istediğin kadarını seç. Sözlerin seçtiğin sırayla, hepsinde alt alta yazılır ve sen değiştirene kadar öyle kalır. Her dil ayrıca çevrildiği için az dil daha hızlıdır.

**Otomatik** seçiliyken Talkie, karşındakilerin hangi dili konuştuğunu duydukça dili kendisi seçer (en fazla iki dil). Karşındakiler daha konuşmadıysa Ayarlar > Benim sözlerim > **Daha kimse konuşmadıysa** dilini kullanır.

- Discord'da kendini susturduğunda Talkie de seni dinlemez. Gelişmiş bağlantı kapalıysa bunun için Discord'un görünür olması gerekir.
- **Bas-konuş** kullanıyorsan dikkat: Talkie tuşa basmadığın anlarda söylediklerini de duyar ve ekrana yazar. Bunu istemiyorsan Discord'da kendini sustur ya da anahtarı kapat.
- **Kulaklık en iyi sonucu verir.** Hoparlör kullanıyorsan Talkie, mikrofonuna geri dönen sesleri ayıklar. Ama biri konuşurken sen de konuşursan bazı kelimelerin kaybolabilir.

Çevirin yazı yerine ses olarak da gidebilir: Ayarlar > Benim sözlerim > **Çevirim nereye gitsin** > **Sesli olarak sanal mikrofona**. Sonra oyunda ya da Discord'da mikrofon olarak sanal kabloyu seç. Steam kuruluysa "Steam Streaming Microphone" hazır gelir. Yoksa [VB-CABLE](https://vb-audio.com/Cable/) ücretsizdir. Birden fazla dil varsa yalnızca ilki seslendirilir.

## Sesli okuma

Ayarlar > Sesli okuma > **Çevirileri bana oku** açıkken çeviriler kulaklığına okunur, her kişi farklı bir sesle. Çince için henüz ses yok.

## Diller ve hitap

- Talkie ilk kelimelerden hangi dilin konuşulduğunu bulur, biri bir cümleden sonra dil değiştirirse onu da yakalar.
- **Arkadaş gibi konuş** (Ayarlar > Diller) açıkken çeviriler "siz" yerine "sen" der.
- Hiç anlaşılmayan, çok boğuk bir ses için Talkie uydurma bir cümle yazmaz, satırı boş geçer.

## Oyun terimleri

`assets/glossary.json` oyun argosunu içerir. Kendi sözlerini eklemek için Talkie klasöründe `data/sozluk.json` adında bir dosya oluştur; güncellemede silinmez:

```json
[
  { "tr": ["can paketi*=ilk yardım çantası"], "en": ["medkit*=first aid kit", "med kit*=first aid kit"] }
]
```

Her dil için önce söylenişi, `=` işaretinden sonra aynı dildeki sade karşılığını yaz: çevirmen argonun yerine bu karşılığı görür. Sondaki `*` ekleri de kapsar, sondaki `$` sözü yalnızca cümle sonunda, baştaki `^` yalnızca cümle başında arar. `#`, ondan başlayan bir sayının yerini tutar: `# canı kaldı=# HP'si kaldı`. Kendi sözlerin hazır listeden önce gelir. Değişiklik bir sonraki başlatmada geçerli olur.

## Sorun giderme

- **Altyazı gecikiyor ya da oyun yavaşlıyor:** Ayarlar > Performans'tan bir alt düzeyi seç. Oyun ekran kartını zorluyorsa **Ekran kartını kullan**'ı kapat.
- **Yanlış dil algılanıyor:** Canlı sayfasında **Değiştir**'e bas, yalnızca gerçekten konuşulan dilleri bırak ya da kişiye tıklayıp dili sabitle.
- **Karşındakiler altyazıyı görmüyor:** Discord'da tek bir pencereyi değil, bütün ekranı paylaş. Altyazının açık ve paylaştığın ekranda olduğuna bak.
- **Kendi sözlerin hiç yazılmıyor:** Ayarlar > Benim sözlerim > **Mikrofon**'da Discord'da kullandığın mikrofonu seç.
- **Hiçbir şey çıkmıyor:** Masaüstü kaynağında program listede görünmeli ve anahtarı açık olmalı. Discord kaynağında solda kanalın adını görmelisin.
- **"Discord penceresini bir kez öne getir":** Discord, içeriğini diğer programlara ancak ekranda bir kez göründükten sonra açar. Simge durumundaysa tıklayıp aç, sonra kapatabilirsin.
- **"Discord penceresi okunamadı":** Discord'un Ayarlar sayfası açıksa kapat. Sürerse Discord güncellenip iç adlarını değiştirmiş olabilir; bu adlar `assets/discord.json` dosyasındadır. O arada Discord'u kapatıp Masaüstü'nü aç: çeviri sürer, kişi adları olmaz.
- **Gelişmiş bağlantıda "Discord izin vermedi":** Uygulama, Discord'da açık olandan başka bir hesapla oluşturulmuş. Ya doğru hesapla yeniden oluştur ya da gelişmiş bağlantıyı kapat.
- **Tek kişi iki kişi gibi ya da iki kişi tek kişi gibi yazılıyor:** Mesaja sağ tıklayıp doğrusunu seç; bir iki düzeltme çoğu zaman yeter. Tek bir anlatıcının olduğu videolarda Ayarlar > Konuşanlar > **Programlardaki sesleri de ayır**'ı kapatabilirsin.
- **Bir kişi hiç yazıya dökülmüyor:** Talkie kısık mikrofonları kendiliğinden yükseltir, ama ses Discord'da da zor duyuluyorsa kişinin Discord'daki ses düzeyini artır.
- Ayarlar `data/ayarlar.json`, olası hatalar `data/error.log` dosyasındadır.

---

Türkçe konuşma tanıma: **Powered by mihu** ve **[Powered by balbal](https://github.com/erayyap/balbal)**. Bütün parçalar ve lisansları `LISANSLAR.md` dosyasında.
