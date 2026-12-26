# Kullanılan parçalar ve lisansları

## Modeller

| Parça | Lisans |
| --- | --- |
| mihu turkish-stt-66m-v2 (Türkçe konuşma) | mihu Community License 1.0. Metin: `models/asr-tr/NOTICE` |
| GigaAM v4 (Rusça ve İngilizce konuşma, sherpa-onnx dönüşümü) | MIT, metin: `models/asr-ru-en/LICENSE` |
| NVIDIA Nemotron 3.5 ASR Streaming 0.6B (yalnızca diğer diller) | [OpenMDW 1.1](https://openmdw.ai/license/1-1/) |
| VoxNexus-MT-0.6B (sherpa-onnx dönüşümü) | VoxNexus MT Community License 1.0 ve Gemma Terms of Use. Metinler: `models/fast/LICENSE`, `NOTICE`, `GEMMA_TERMS` |
| Gemma 4 E2B (unsloth GGUF) | Apache 2.0 |
| Supertonic 3 | MIT, metin: `models/tts/LICENSE` |
| Silero VAD | MIT |
| 3D-Speaker CAM++ (ses tanıma, `assets/voiceprint.onnx`) | Apache 2.0 |

**mihu koşulu:** Powered by mihu. Yıllık geliri 500.000 ABD dolarının altında olanlar için ücretsizdir; ticari kullanımda mihu'nun istediği kayıt yapılmalıdır. Üstünde olanlar mihu ile ayrıca anlaşmalıdır. Model, rakip bir yapay zekâ modeli eğitmek için kullanılamaz. Modeli dağıtırsan `NOTICE` dosyası yanında kalmalı ve "Powered by mihu" yazısı görünür olmalıdır.

**VoxNexus koşulu:** kişisel, ticari olmayan kullanım ücretsizdir ve kayıt istemez. Ticari kullanım, yıllık geliri 1.000.000 ABD dolarını aşmayanlar için ücretsizdir ama önce [kayıt](https://voxnexus.ai/community-license/register) ve görünür bir "Powered by VoxNexus" yazısı ister. Daha büyük kuruluşlar ayrıca lisans almalıdır. Modeli dağıtırsan bu dosyaları da yanında ver.

## Programlar

| Parça | Lisans |
| --- | --- |
| sherpa-onnx | Apache 2.0, `native/licenses/sherpa-onnx` |
| NeMo-Speech.cpp, NVIDIA | Apache 2.0, `native/licenses/nemo-speech` |
| llama.cpp / ggml | MIT, `native/licenses/nemo-speech/third_party` |
| ONNX Runtime, .NET, WPF | MIT |
| NAudio | MIT |
