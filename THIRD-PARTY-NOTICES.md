# Third-party notices

kritzel is a modified version of [Amanu](https://github.com/gsamat/amanu),
Copyright (c) 2026 Andrew Jones and Samat Galimov, under the MIT licence. The
notice is kept in [LICENSE](LICENSE).

It includes these components. Their licence texts are in the `Licenses` folder
of every installed copy.

| Component | Version | Licence |
|---|---|---|
| [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) | 2.0.4 | Apache 2.0 |
| [ONNX Runtime](https://github.com/microsoft/onnxruntime), distributed with sherpa-onnx | 1.28.2 | MIT |
| Both once more in the folder `voices`, to tell voices apart: sherpa-onnx, build of 2026-12-23, and ONNX Runtime | 1.32.0 | Apache 2.0 and MIT |
| [ONNX Runtime QNN](https://github.com/onnxruntime/onnxruntime-qnn), in the installer for ARM only | 2.9.0 | MIT |
| Qualcomm AI Runtime, distributed with it | 2.53 | Qualcomm AI Stack Licence |
| [Silero VAD](https://github.com/snakers4/silero-vad), which finds the speech in a recording | | MIT |
| [OpenVINO](https://github.com/openvinotoolkit/openvino) with oneTBB and oneDNN, in the installer for Intel and AMD only | 2026.5.0 | Apache 2.0 |
| [NAudio](https://github.com/naudio/NAudio) | 3.1.0 | MIT |
| [Velopack](https://github.com/velopack/velopack) | 1.2.0 | MIT |
| [WebView2 SDK](https://www.nuget.org/packages/Microsoft.Web.WebView2), which shows the page of the kritzel-Bot | 1.0.4443.33 | BSD 3-Clause |
| [Markdig](https://github.com/xoofx/markdig) | 1.4.0 | BSD 2-Clause |
| [Lucide](https://lucide.dev), the feather in the icon | | ISC |

The speech model is not part of kritzel. It is downloaded during setup:
[Parakeet TDT 0.6B v3](https://huggingface.co/nvidia/parakeet-tdt-0.6b-v3) by
NVIDIA, under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/),
converted to [ONNX](https://huggingface.co/csukuangfj/sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8)
by the sherpa-onnx project and, for Intel NPUs, to
[OpenVINO](https://huggingface.co/FluidInference/parakeet-tdt-0.6b-v3-ov) by
FluidInference. For the NPU of Snapdragon X, kritzel translates
[Qualcomm's ONNX form](https://huggingface.co/qualcomm/Parakeet-TDT-0.6B-v3) and
publishes the result in a [release of its own](https://github.com/palatine-dev/kritzel/releases/tag/speech-model-1)
(`scripts/speech-model`).

The model that tells voices apart is downloaded as well:
[Nemotron-3-Diarization](https://huggingface.co/nvidia/Nemotron-3-Diarization) by
NVIDIA, under the [OpenMDW License Agreement 1.1](https://openmdw.ai/license/1-1/),
converted to ONNX by the sherpa-onnx project. kritzel keeps an unchanged copy in a
[release of its own](https://github.com/palatine-dev/kritzel/releases/tag/voice-model-1)
(`scripts/voice-model`).
