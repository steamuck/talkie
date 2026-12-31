# Kullanılan parçalar ve lisansları

*In English: the tables below name every model and library with its licence. Four models have terms of their own that you should know before any commercial use: mihu, balbal, VoxNexus and TinyASR. Their terms are summed up in English at the end.*

Talkie modelleri kendi içinde dağıtmaz. Seçtiğin dillere gerekenleri, ilk açılışta yayımcılarının sayfasından indirir.

## Konuşmayı yazıya döken modeller

| Model | Ne için | Lisans |
| --- | --- | --- |
| mihu turkish-stt-66m-v2 | Türkçe, canlı | mihu Community License 1.0, metni `models/asr-tr/NOTICE` |
| balbal-v2-manas | Türkçe, ikinci dinleyiş | balbal Community License 1.1, metni `models/asr-tr-check/LICENSE` |
| GigaAM v4, sherpa-onnx dönüşümü | Rusça ve İngilizce | MIT, metni `models/asr-ru-en/LICENSE` |
| Parakeet Ultra (Moondream, NVIDIA Parakeet TDT 0.6B v3 üzerine), sherpa-onnx dönüşümü | Avrupa dilleri | [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/) |
| X-ASR zh-en (GilgameshWind), sherpa-onnx dönüşümü | Çince | Apache 2.0 |
| Haas-ja v1.5 (Third Intelligence), sherpa-onnx dönüşümü | Japonca | Apache 2.0 |
| TinyASR ko (Telegram), sherpa-onnx dönüşümü | Korece | GPL 3.0, metni `models/asr-ko/LICENSE` |
| Cohere Transcribe 2.0, handy-computer dönüşümü | Ekran kartında ikinci dinleyiş | Apache 2.0 |
| VoxLingua107 ECAPA-TDNN (SpeechBrain), handy-computer dönüşümü | Hangi dilin konuşulduğu | Apache 2.0 |

## Diğer modeller

| Model | Ne için | Lisans |
| --- | --- | --- |
| VoxNexus-MT-0.6B, sherpa-onnx dönüşümü (`models/fast`; `models/fast.words` onun daha hassas kelime tablosudur) | Çeviri | VoxNexus MT Community License 1.0 ve Gemma Terms of Use, metinleri `models/fast` klasöründe |
| Gemma 4 E2B, unsloth dönüşümü | Biten cümleyi iyileştirme | Apache 2.0 |
| Supertonic 3 | Sesli okuma | MIT, metni `models/tts/LICENSE` |
| Silero VAD (`assets/vad.onnx`) | Konuşma var mı | MIT |
| [3D-Speaker](https://github.com/modelscope/3D-Speaker) CAM++ (`assets/voiceprint.onnx`) | Kimin konuştuğu | Apache 2.0, `native/licenses/3d-speaker`. Talkie için değiştirildi: kısa ve başka seslerin arasından ayrılmış sözlerle eğitimi sürdürüldü¹ |
| `assets/apart.bin` | Aynı anda konuşanları ayırır | Talkie'nin kendi modeli. [TIGER](https://github.com/JusperLee/TIGER)'ın küçük sürümünden (Apache 2.0, `native/licenses/tiger`) geliştirildi¹ |
| `assets/voices.bin` | Aynı anda kaç kişinin konuştuğu | Talkie'nin kendi modeli¹ |
| `assets/likeness.bin` | İki sesin aynı kişiye ait olma olasılığı | Talkie'nin kendi modeli, CAM++ ses izleri üzerine¹ |
| `assets/languages.bin` | Yazının dili | Talkie'nin kendi modeli. [Tatoeba](https://tatoeba.org) cümlelerinden öğrenildi (CC BY 2.0) |
| `assets/words.bin`, `assets/known.bin` | Her dilin kullandığı kelime parçaları ve gerçek kelimeler | Talkie'nin kendi listeleri. [Tatoeba](https://tatoeba.org) (CC BY 2.0) ve [Common Voice](https://github.com/common-voice/common-voice) (CC0) cümlelerinde sayıldı |

¹ [Common Voice](https://commonvoice.mozilla.org) (CC0) ve [AMI Meeting Corpus](https://groups.inf.ed.ac.uk/ami/corpus/) (CC BY 4.0) konuşmaları, [MUSAN](https://www.openslr.org/17/) (CC BY 4.0) müzik ve gürültüleriyle eğitildi. Kayıtların kendisi Talkie'nin içinde yoktur.

## Programlar, yazı tipi ve çizimler

| Parça | Lisans |
| --- | --- |
| sherpa-onnx | Apache 2.0, `native/licenses/sherpa-onnx` |
| transcribe.cpp ve içindeki ggml, miniz | MIT, `native/licenses/transcribe` |
| llama.cpp ve ggml | MIT, `native/licenses/llama.cpp`, `native/licenses/ggml` |
| balbal'ın iki işlemi (`native/listen/balbal_ops.dll`; Windows için Talkie'de değiştirildi, kaynağı `tools/balbal_ops`) | Apache 2.0, `native/licenses/balbal` |
| ONNX Runtime, .NET, WPF | MIT |
| NAudio | MIT |
| Sofia Sans yazı tipi (Talkie için küçültüldü ve Kiril harfleri Rusça biçimlerine getirildi) | SIL OFL 1.1, `native/licenses/sofia-sans` |
| Lucide çizimleri | ISC, `native/licenses/lucide` |
| Discord simgesi, Simple Icons | CC0. Discord adı ve simgesi Discord Inc.'in markasıdır |

## Özel koşulu olan modeller

**mihu:** Powered by mihu. Yıllık geliri 500.000 ABD dolarının altında olanlar için ücretsizdir; ticari kullanımda mihu'nun istediği kayıt yapılmalıdır. Üstünde olanlar mihu ile ayrıca anlaşmalıdır. Model, rakip bir yapay zekâ modeli eğitmek için kullanılamaz. Modeli dağıtırsan `NOTICE` dosyası yanında kalmalı ve "Powered by mihu" yazısı görünür olmalıdır.

**balbal:** [Powered by balbal](https://github.com/erayyap/balbal). balbal-v2-manas by Eray Yapağcı, licensed under the balbal Community License 1.1. The encoder was initialized from NVIDIA's [stt_en_fastconformer_ctc_large](https://huggingface.co/nvidia/stt_en_fastconformer_ctc_large) (CC BY 4.0). Ticari olmayan kullanım ücretsizdir. Ticari kullanım yalnızca yıllık geliri 1.000.000 ABD dolarının, çalışanı 25 kişinin ve aldığı yatırım 250.000 ABD dolarının altında olanlara açıktır; başkaları ayrıca lisans almalıdır. "Powered by balbal" yazısı görünür olmalıdır.

**VoxNexus:** kişisel, ticari olmayan kullanım ücretsizdir ve kayıt istemez. Ticari kullanım, yıllık geliri 1.000.000 ABD dolarını aşmayanlar için ücretsizdir ama önce [kayıt](https://voxnexus.ai/community-license/register) ve görünür bir "Powered by VoxNexus" yazısı ister. Daha büyük kuruluşlar ayrıca lisans almalıdır. Modeli dağıtırsan lisans dosyalarını da yanında ver.

**TinyASR:** GPL 3.0. Talkie onu yalnızca Korece seçilince indirir ve içine katmaz. Modeli kendin dağıtırsan GPL koşullarına uymalısın.

## The special terms in English

- **mihu** (Turkish speech): Powered by mihu. Free below US$500,000 of yearly revenue; commercial use needs a registration with mihu. Not to be used for training a competing model. Keep `NOTICE` with the model and "Powered by mihu" visible.
- **balbal** (Turkish speech): [Powered by balbal](https://github.com/erayyap/balbal). Free for any non-commercial use. Commercial use only below US$1,000,000 of yearly revenue, 25 people and US$250,000 of outside funding, with "Powered by balbal" visible.
- **VoxNexus** (translation): free for personal, non-commercial use. Commercial use up to US$1,000,000 of yearly revenue needs a [registration](https://voxnexus.ai/community-license/register) and a visible "Powered by VoxNexus".
- **TinyASR** (Korean speech): GPL 3.0. Talkie downloads it only when Korean is chosen and does not contain it.
