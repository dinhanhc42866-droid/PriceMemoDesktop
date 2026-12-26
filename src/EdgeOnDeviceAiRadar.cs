using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;

partial class PriceMemoLive {
 // ============================================================================
 // Edge WebGPU & Mobile Zero-Server On-Device AI Cost Radar (42nd Engine)
 // ============================================================================

 internal static readonly TimeSpan EdgeOnDeviceAiTtl = TimeSpan.FromMinutes(360);

 const int EaiMaxPayloadBytes = 26624;
 const int EaiConcurrency = 4;
 const int EaiSourceTimeoutSeconds = 12;
 const int EaiPrimaryAttemptSeconds = 7;
 const int EaiMaxResponseBytes = 6 * 1024 * 1024;
 const int EaiMaxAtomEntries = 6;

 const decimal EaiFallbackUsdCny = 7.25m;
 const decimal EaiMinUsdCny = 6.0m;
 const decimal EaiMaxUsdCny = 8.5m;

 // Reference scale: 10,000 DAU x 20 calls/day x 30 days = 6,000,000 calls/month = 6,000k calls
 const decimal EaiRefCallsKPer10kDau = 6000m;
 // Per 1,000 LLM calls: 800 input tokens + 300 output tokens each => 0.8M input + 0.3M output
 const decimal EaiLlmInputMillionsPer1k = 0.8m;
 const decimal EaiLlmOutputMillionsPer1k = 0.3m;

 const decimal EaiFallbackFlashUsd1kCalls = 0.046m;
 const decimal EaiFallbackMainstreamUsd1kCalls = 0.30m;
 const decimal EaiFallbackAsrUsd1kCalls = 0.25m;
 const decimal EaiFallbackR2StorageUsdGbMo = 0.015m;
 const decimal EaiFallbackR2FreeGb = 10m;
 const decimal EaiFallbackGpuCnyHr = 0.72m;

 const string EaiTrackBrowser = "browser_webgpu";
 const string EaiTrackDesktopDotnet = "desktop_dotnet_native";
 const string EaiTrackMobile = "mobile_ios_android";

 const string EaiTransformersAtomUrl = "https://github.com/huggingface/transformers.js/releases.atom";
 const string EaiWebLlmAtomUrl = "https://github.com/mlc-ai/web-llm/releases.atom";
 const string EaiOnnxRuntimeAtomUrl = "https://github.com/microsoft/onnxruntime/releases.atom";
 const string EaiMnnAtomUrl = "https://github.com/alibaba/MNN/releases.atom";
 const string EaiWhisperCppAtomUrl = "https://github.com/ggml-org/whisper.cpp/releases.atom";

 static readonly TimeSpan eaiRegexTimeout = TimeSpan.FromMilliseconds(500);

 static readonly Regex eaiUsdCnyHeadRegex = new Regex(
  @"""(?:usd_cny|fx_usd_cny)""\s*:\s*([0-9]+(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  eaiRegexTimeout);

 static readonly Regex eaiReleaseTagUrlRegex = new Regex(
  @"/releases/tag/([^?#]+)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  eaiRegexTimeout);

 static readonly Regex eaiAtomIdTagRegex = new Regex(
  @"Repository/\d+/(.+)$",
  RegexOptions.Compiled,
  eaiRegexTimeout);

 static readonly Regex eaiRollingTagRegex = new Regex(
  @"^(?:nightly|latest|edge|dev|main|master|continuous|canary|snapshot|alpha|beta|b\d+)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  eaiRegexTimeout);

 static readonly Regex eaiSemverExtractRegex = new Regex(
  @"(?:^|[/@_-]|v)(\d+\.\d+(?:\.\d+)?(?:-[0-9A-Za-z.-]+)?)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  eaiRegexTimeout);

 static readonly Regex eaiControlCharRegex = new Regex(
  @"[\r\n\t\x00-\x1F\x7F]+",
  RegexOptions.Compiled,
  eaiRegexTimeout);

 static readonly Regex eaiSmallLlmModelRegex = new Regex(
  @"(?i)(?:mini|flash|haiku|deepseek|qwen|llama|mistral|gemma|phi)",
  RegexOptions.Compiled,
  eaiRegexTimeout);

 public sealed class EaiSourceStatus {
  public bool ok { get; set; }
  public string version { get; set; }
  public string released_at { get; set; }
  public string url { get; set; }
 }

 public sealed class EaiSources {
  public EaiSourceStatus transformers_js_atom { get; set; }
  public EaiSourceStatus web_llm_atom { get; set; }
  public EaiSourceStatus onnxruntime_atom { get; set; }
  public EaiSourceStatus mnn_atom { get; set; }
  public EaiSourceStatus whisper_cpp_atom { get; set; }
 }

 public sealed class EaiBenchmarks {
  public decimal flash_api_usd_1k_calls { get; set; }
  public string flash_api_model { get; set; }
  public decimal mainstream_api_usd_1k_calls { get; set; }
  public string mainstream_api_model { get; set; }
  public decimal asr_api_usd_1k_calls { get; set; }
  public decimal r2_storage_usd_gb_mo { get; set; }
  public decimal r2_free_storage_gb { get; set; }
  public decimal r2_egress_usd_gb { get; set; }
  public decimal cheapest_gpu_cny_hr { get; set; }
  public string cheapest_gpu_label { get; set; }
  public string basis_note { get; set; }
 }

 public sealed class EaiSummary {
  public int total { get; set; }
  public int browser_count { get; set; }
  public int desktop_dotnet_count { get; set; }
  public int mobile_count { get; set; }
  public int live_feeds_ok { get; set; }
  public int live_feeds_total { get; set; }
  public decimal max_monthly_saved_10k_dau_cny { get; set; }
  public decimal cheapest_r2_cny_mo { get; set; }
 }

 public sealed class EaiRuntimeItem {
  public string id { get; set; }
  public string name { get; set; }
  public string track { get; set; }
  public string license { get; set; }
  public string engine_family { get; set; }
  public bool supports_dotnet { get; set; }
  public bool offline_ready { get; set; }
  public int bundle_size_mb { get; set; }
  public decimal min_client_ram_gb { get; set; }
  public string typical_models { get; set; }
  public string quant_format { get; set; }
  public decimal cloud_api_saved_per_10k_dau_cny { get; set; }
  public decimal r2_cdn_hosting_cny_mo { get; set; }
  public string latest_version { get; set; }
  public string released_at { get; set; }
  public bool source_matched { get; set; }
  public string quick_cmd { get; set; }
  public string pitfall_note { get; set; }
  public string url { get; set; }
 }

 public sealed class EaiRadarPayload {
  public string updated_at { get; set; }
  public decimal fx_usd_cny { get; set; }
  public EaiSources sources { get; set; }
  public EaiBenchmarks benchmarks { get; set; }
  public EaiSummary summary { get; set; }
  public List<EaiRuntimeItem> items { get; set; }
 }

 internal sealed class EaiReleaseInfo {
  public bool Ok;
  public string Version;
  public string ReleasedAt;
  public string ReleaseUrl;
 }

 sealed class EaiPriorItem {
  public string LatestVersion;
  public string ReleasedAt;
 }

 sealed class EaiCatalogSpec {
  public string Id;
  public string Name;
  public string Track;
  public string License;
  public string EngineFamily;
  public bool SupportsDotnet;
  public bool OfflineReady;
  public int BundleSizeMb;
  public decimal MinClientRamGb;
  public string TypicalModels;
  public string QuantFormat;
  public string CostTier;
  public decimal WorkloadFactor;
  public string AtomKey;
  public string QuickCmd;
  public string PitfallNote;
  public string Url;

  public EaiCatalogSpec(
   string id,
   string name,
   string track,
   string license,
   string engineFamily,
   bool supportsDotnet,
   bool offlineReady,
   int bundleSizeMb,
   decimal minClientRamGb,
   string typicalModels,
   string quantFormat,
   string costTier,
   decimal workloadFactor,
   string atomKey,
   string quickCmd,
   string pitfallNote,
   string url) {
   Id = id;
   Name = name;
   Track = track;
   License = license;
   EngineFamily = engineFamily;
   SupportsDotnet = supportsDotnet;
   OfflineReady = offlineReady;
   BundleSizeMb = bundleSizeMb;
   MinClientRamGb = minClientRamGb;
   TypicalModels = typicalModels;
   QuantFormat = quantFormat;
   CostTier = costTier;
   WorkloadFactor = workloadFactor;
   AtomKey = atomKey;
   QuickCmd = quickCmd;
   PitfallNote = pitfallNote;
   Url = url;
  }
 }

 static readonly EaiCatalogSpec[] eaiCatalog = {
  // ===== 1. browser_webgpu (6) =====
  new EaiCatalogSpec(
   "transformers-js",
   "Transformers.js v4 (HuggingFace WebGPU)",
   EaiTrackBrowser,
   "Apache-2.0",
   "HF WebGPU / WASM",
   false, true,
   420, 4m,
   "Qwen2.5-1.5B / BGE-small / Whisper-tiny",
   "q4f16 / fp16 / int8",
   "flash", 1.35m, "transformers_js",
   "npm install @huggingface/transformers",
   "首次加载走浏览器 Cache API 缓存权重，建议模型托管至 R2 零出站费分片分发并启用 WebGPU 回退 WASM",
   "https://github.com/huggingface/transformers.js"),

  new EaiCatalogSpec(
   "web-llm-mlc",
   "WebLLM (MLC 浏览器零服务器 LLM)",
   EaiTrackBrowser,
   "Apache-2.0",
   "MLC TVM WebGPU",
   false, true,
   1850, 8m,
   "Llama-3.2-3B / Qwen2.5-3B / Phi-3.5-mini",
   "q4f16_1 / q4f32_1",
   "mainstream", 0.95m, "web_llm",
   "npm install @mlc-ai/web-llm",
   "3B 模型需 6-8GB 显存与共享内存，Chrome/Edge WebGPU 表现最佳；Safari 旧版需关闭大上下文防 OOM",
   "https://github.com/mlc-ai/web-llm"),

  new EaiCatalogSpec(
   "onnxruntime-web",
   "ONNX Runtime Web (WebGPU / WASM)",
   EaiTrackBrowser,
   "MIT",
   "ONNX Runtime WebGPU",
   false, true,
   280, 4m,
   "Phi-3-mini / SAM / BGE / YOLOv8",
   "INT4 / INT8 / FP16",
   "flash", 1.25m, "onnxruntime",
   "npm install onnxruntime-web",
   "多线程 WASM 需配置 COOP/COEP 响应头开启 SharedArrayBuffer；WebGPU 模式需预热着色器编译管线",
   "https://github.com/microsoft/onnxruntime"),

  new EaiCatalogSpec(
   "mediapipe-tasks-web",
   "MediaPipe Tasks Web (LLM / 视觉 / 音频)",
   EaiTrackBrowser,
   "Apache-2.0",
   "Google MediaPipe WebGPU",
   false, true,
   650, 4m,
   "Gemma-2-2B / FaceMesh / HandLandmarker",
   "INT4 / INT8 (.task)",
   "flash", 1.20m, "",
   "npm install @mediapipe/tasks-genai @mediapipe/tasks-vision",
   "Gemma 端侧模型包体积与格式强绑定 MediaPipe 转换器，自定义 HuggingFace 权重需先转 .task 格式",
   "https://ai.google.dev/edge/mediapipe/solutions/guide"),

  new EaiCatalogSpec(
   "wllama-wasm",
   "wllama (llama.cpp 浏览器纯 WASM)",
   EaiTrackBrowser,
   "MIT",
   "llama.cpp WASM SIMD",
   false, true,
   780, 4m,
   "Qwen2.5-1.5B / SmolLM2-1.7B / TinyLlama",
   "GGUF Q4_K_M / Q3_K_S",
   "flash", 1.10m, "",
   "npm install @wllama/wllama",
   "不依赖 WebGPU 即可在老旧浏览器跑 GGUF，纯 CPU 推理速度约 4-12 tok/s，适合 1.5B 以下轻量任务",
   "https://github.com/ngxson/wllama"),

  new EaiCatalogSpec(
   "whisper-cpp-wasm",
   "whisper.cpp WASM (浏览器离线语音转写)",
   EaiTrackBrowser,
   "MIT",
   "ggml WASM SIMD",
   false, true,
   145, 2m,
   "Whisper-tiny / Whisper-base / Small-q5",
   "GGML q5_0 / q8_0",
   "asr", 0.90m, "whisper_cpp",
   "git clone https://github.com/ggml-org/whisper.cpp.git && cmake -B build-em",
   "音频全程留在本机浏览器内存零上传隐私合规；实时流式转写需用 AudioWorklet 切片避免主线程卡顿",
   "https://github.com/ggml-org/whisper.cpp"),

  // ===== 2. desktop_dotnet_native (6) =====
  new EaiCatalogSpec(
   "onnxruntime-genai-dotnet",
   "ONNX Runtime GenAI (.NET DirectML/CUDA)",
   EaiTrackDesktopDotnet,
   "MIT",
   "ONNX Runtime GenAI",
   true, true,
   2100, 8m,
   "Phi-4-mini / Qwen2.5-3B / Llama-3.2-3B",
   "INT4 AWQ / RTN DirectML",
   "mainstream", 1.00m, "onnxruntime",
   "dotnet add package Microsoft.ML.OnnxRuntimeGenAI.DirectML",
   "Windows 上位机与 WinForms/WPF 原生集成 DirectML 兼容 N/A/I 三家显卡；需随程序分发原生 DLL",
   "https://github.com/microsoft/onnxruntime-genai"),

  new EaiCatalogSpec(
   "llamasharp-dotnet",
   "LLamaSharp (C#/.NET llama.cpp 绑定)",
   EaiTrackDesktopDotnet,
   "MIT",
   "llama.cpp .NET Native",
   true, true,
   2400, 8m,
   "Qwen2.5-7B / DeepSeek-R1-Distill-7B",
   "GGUF Q4_K_M / Q5_K_M",
   "mainstream", 1.05m, "",
   "dotnet add package LLamaSharp && dotnet add package LLamaSharp.Backend.Cpu",
   "按目标机器选配 Backend.Cpu / Cuda12 / Vulkan 包，打包发布前确认 native runtime 与主版本严格一致",
   "https://github.com/SciSharp/LLamaSharp"),

  new EaiCatalogSpec(
   "ml-onnxruntime-dotnet",
   "Microsoft.ML.OnnxRuntime (C# 原生推理)",
   EaiTrackDesktopDotnet,
   "MIT",
   "ONNX Runtime Native",
   true, true,
   180, 2m,
   "PaddleOCR / YOLOv11 / BGE / Silero-VAD",
   "INT8 / FP16 / FP32",
   "flash", 1.15m, "onnxruntime",
   "dotnet add package Microsoft.ML.OnnxRuntime.DirectML",
   "工业视觉检测、OCR 与向量检索首选，零外部 Python 依赖；高并发调用务必复用 InferenceSession 单例",
   "https://github.com/microsoft/onnxruntime"),

  new EaiCatalogSpec(
   "whisper-net-cpp",
   "Whisper.net / whisper.cpp (.NET 离线 ASR)",
   EaiTrackDesktopDotnet,
   "MIT",
   "ggml .NET Native",
   true, true,
   480, 4m,
   "Whisper-small / Whisper-medium / Large-v3-turbo",
   "GGML q5_0 / q8_0",
   "asr", 1.00m, "whisper_cpp",
   "dotnet add package Whisper.net && dotnet add package Whisper.net.Runtime",
   "C# 上位机语音控制与会议离线转写零云端费用；输入需统一重采样为 16kHz 单声道 PCM 避免识别乱码",
   "https://github.com/sandrohanea/whisper.net"),

  new EaiCatalogSpec(
   "sherpa-onnx-dotnet",
   "Sherpa-ONNX (.NET 离线语音识别/TTS)",
   EaiTrackDesktopDotnet,
   "Apache-2.0",
   "k2-fsa ONNX Native",
   true, true,
   220, 2m,
   "Paraformer-zh / SenseVoice / Kokoro-TTS",
   "INT8 / FP32 ONNX",
   "asr", 0.95m, "",
   "dotnet add package org.k2fsa.sherpa.onnx",
   "中文普通话与方言离线识别延迟极低，支持 VAD + ASR + TTS 一体化；模型文件需匹配对应词表 tokens.txt",
   "https://github.com/k2-fsa/sherpa-onnx"),

  new EaiCatalogSpec(
   "mnn-desktop-native",
   "Alibaba MNN Desktop (CPU/OpenCL/Metal)",
   EaiTrackDesktopDotnet,
   "Apache-2.0",
   "Alibaba MNN C++",
   false, true,
   1650, 6m,
   "Qwen2.5-3B / Qwen2-VL / DeepSeek-1.5B",
   "INT4 / INT8 Asymmetric",
   "mainstream", 0.85m, "mnn",
   "git clone https://github.com/alibaba/MNN.git && cmake -DMNN_BUILD_LLM=ON",
   "阿里开源端侧引擎在 ARM/x86 CPU 推理带宽利用率极高，C# 可通过 P/Invoke 封装 C API 调用离线推理",
   "https://github.com/alibaba/MNN"),

  // ===== 3. mobile_ios_android (6) =====
  new EaiCatalogSpec(
   "alibaba-mnn-llm",
   "Alibaba MNN-LLM (Android/iOS 端侧大模型)",
   EaiTrackMobile,
   "Apache-2.0",
   "Alibaba MNN Mobile",
   false, true,
   1200, 6m,
   "Qwen2.5-1.5B / Qwen2.5-3B / SmolVLM",
   "INT4 / INT8 MNN",
   "mainstream", 0.90m, "mnn",
   "git clone https://github.com/alibaba/MNN.git && cd MNN/apps/Android/MnnLlmChat",
   "支持 Android OpenCL/CPU 与 iOS Metal 极速首字响应，模型首次启动按需从 CDN 拉取防安装包超限",
   "https://github.com/alibaba/MNN"),

  new EaiCatalogSpec(
   "executorch-mobile",
   "ExecuTorch (PyTorch 移动端轻量推理)",
   EaiTrackMobile,
   "BSD-3-Clause",
   "Meta PyTorch Edge",
   false, true,
   1350, 6m,
   "Llama-3.2-1B / 3B / Whisper / MobileNet",
   "INT4 XNNPACK / CoreML / QNN",
   "mainstream", 0.90m, "",
   "pip install executorch && python -m executorch.examples.models.llama.export_llama",
   "PyTorch 官方端侧导出链，支持高通 QNN 与苹果 CoreML 硬件委托；不同手机芯片需分别导出对应 PTE 产物",
   "https://github.com/pytorch/executorch"),

  new EaiCatalogSpec(
   "litert-tflite",
   "LiteRT (原 TFLite · 端侧 NPU/GPU)",
   EaiTrackMobile,
   "Apache-2.0",
   "Google LiteRT Edge",
   false, true,
   320, 3m,
   "Gemma-2B / EfficientDet / MoveNet / OCR",
   "INT4 / INT8 FlatBuffer",
   "flash", 1.25m, "",
   "pip install ai-edge-litert",
   "Android 生态最成熟且包体增量仅数 MB；接 NPU Delegate 需做真机机型白名单降级回退 GPU/CPU",
   "https://github.com/google-ai-edge/LiteRT"),

  new EaiCatalogSpec(
   "coreml-mlx-swift",
   "Core ML / MLX Swift (Apple Silicon & iOS)",
   EaiTrackMobile,
   "MIT",
   "Apple MLX / ANE",
   false, true,
   1550, 6m,
   "Qwen2.5-3B / Llama-3.2-3B / Flux-tiny",
   "4-bit MLX / Palettized",
   "mainstream", 0.95m, "",
   "git clone https://github.com/ml-explore/mlx-swift-examples.git",
   "iPhone 15 Pro+ / M 系列统一内存直跑 4-bit 流畅；iOS 后台与内存上限严格，需开启 Increased Memory Limit",
   "https://github.com/ml-explore/mlx-swift"),

  new EaiCatalogSpec(
   "mlc-llm-mobile",
   "MLC LLM Mobile (iOS Metal / Android Vulkan)",
   EaiTrackMobile,
   "Apache-2.0",
   "MLC TVM Mobile",
   false, true,
   1680, 6m,
   "Llama-3.2-3B / Qwen2.5-3B / Gemma-2-2B",
   "q4f16_1 TVM",
   "mainstream", 0.92m, "web_llm",
   "pip install mlc-llm && mlc_llm package",
   "一套权重编译同时覆盖 iOS Metal、Android Vulkan 与浏览器 WebGPU；首次编译模型库需准备 TVM 工具链",
   "https://github.com/mlc-ai/mlc-llm"),

  new EaiCatalogSpec(
   "whisper-cpp-mobile",
   "whisper.cpp Mobile (CoreML / NNAPI 离线语音)",
   EaiTrackMobile,
   "MIT",
   "ggml Mobile Native",
   false, true,
   160, 2m,
   "Whisper-tiny / Whisper-base / Small-q5",
   "GGML q5_0 + CoreML Encoder",
   "asr", 0.92m, "whisper_cpp",
   "git clone https://github.com/ggml-org/whisper.cpp.git && cd whisper.cpp/examples/whisper.swiftui",
   "iOS 开启 CoreML 神经网络引擎编码可大幅降耗电与发热；Android 建议默认量化模型防中端机内存抖动",
   "https://github.com/ggml-org/whisper.cpp")
 };

 static decimal EaiRoundClean(decimal value, int decimals) {
  decimal rounded = Math.Round(value, decimals, MidpointRounding.AwayFromZero);
  if (rounded == 0m) return 0m;
  string fmt = decimals == 1 ? "0.#"
   : (decimals == 2 ? "0.##"
   : (decimals == 3 ? "0.###"
   : (decimals == 4 ? "0.####" : "0.######")));
  decimal clean;
  if (decimal.TryParse(rounded.ToString(fmt, CultureInfo.InvariantCulture), NumberStyles.Number, CultureInfo.InvariantCulture, out clean)) {
   return clean;
  }
  return rounded;
 }

 static string EaiCleanText(string raw, int maxLen) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  string s;
  try {
   s = eaiControlCharRegex.Replace(raw, " ").Trim();
  } catch (RegexMatchTimeoutException) {
   s = raw.Trim();
  }
  if (maxLen > 0 && s.Length > maxLen) {
   int cut = maxLen;
   if (cut > 0 && char.IsHighSurrogate(s[cut - 1])) cut--;
   s = s.Substring(0, cut).Trim();
  }
  return s;
 }

 static bool EaiTryParseDecimal(object raw, out decimal value) {
  value = 0m;
  if (raw == null) return false;
  if (raw is decimal) { value = (decimal)raw; return true; }
  if (raw is int) { value = (int)raw; return true; }
  if (raw is long) { value = (long)raw; return true; }
  if (raw is double) {
   double d = (double)raw;
   if (double.IsNaN(d) || double.IsInfinity(d)) return false;
   if (d < -79228162514264337593543950335.0 || d > 79228162514264337593543950335.0) return false;
   value = Convert.ToDecimal(d);
   return true;
  }
  string s = Convert.ToString(raw, CultureInfo.InvariantCulture);
  if (string.IsNullOrWhiteSpace(s)) return false;
  s = s.Trim();
  if (decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return true;
  double pd;
  if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out pd) && !double.IsNaN(pd) && !double.IsInfinity(pd)) {
   try { value = Convert.ToDecimal(pd); return true; } catch (OverflowException) { return false; }
  }
  return false;
 }

 static string EaiGetDictString(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return "";
  return Convert.ToString(obj, CultureInfo.InvariantCulture) ?? "";
 }

 static string EaiSanitizeHttpsUrl(string rawUrl) {
  if (string.IsNullOrWhiteSpace(rawUrl)) return "";
  Uri parsed;
  if (Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out parsed) && IsSafeHttpsUri(parsed)) {
   return parsed.AbsoluteUri;
  }
  return "";
 }

 static string EaiNormalizeIsoTimestamp(string raw) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  DateTimeOffset dt;
  if (DateTimeOffset.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt)) {
   return dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  }
  return EaiCleanText(raw, 24);
 }

 static bool EaiTryReadUsdCnyFromFxFile(string path, out decimal rate) {
  rate = 0m;
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
  try {
   string raw = ReadTextReadOnlyShared(path);
   if (!IsLikelyValidJson(raw)) return false;
   var root = Codec().DeserializeObject(raw) as Dictionary<string, object>;
   if (root == null) return false;

   object topObj;
   decimal parsed;
   if (root.TryGetValue("usd_cny", out topObj) && EaiTryParseDecimal(topObj, out parsed)) {
    if (parsed >= EaiMinUsdCny && parsed <= EaiMaxUsdCny) {
     rate = EaiRoundClean(parsed, 4);
     return true;
    }
   }

   object currenciesObj;
   if (root.TryGetValue("currencies", out currenciesObj)) {
    var list = currenciesObj as IList;
    if (list != null) {
     for (int i = 0; i < list.Count; i++) {
      var cur = list[i] as Dictionary<string, object>;
      if (cur == null) continue;
      if (!string.Equals(EaiGetDictString(cur, "code").Trim(), "USD", StringComparison.OrdinalIgnoreCase)) continue;
      object cnyObj;
      if (cur.TryGetValue("cny_per_unit", out cnyObj) && EaiTryParseDecimal(cnyObj, out parsed)) {
       if (parsed >= EaiMinUsdCny && parsed <= EaiMaxUsdCny) {
        rate = EaiRoundClean(parsed, 4);
        return true;
       }
      }
      object upcObj;
      decimal upc;
      if (cur.TryGetValue("units_per_cny", out upcObj) && EaiTryParseDecimal(upcObj, out upc) && upc > 0.05m) {
       decimal inv = 1m / upc;
       if (inv >= EaiMinUsdCny && inv <= EaiMaxUsdCny) {
        rate = EaiRoundClean(inv, 4);
        return true;
       }
      }
     }
    }
   }
  } catch (Exception) { }
  return false;
 }

 static bool EaiTryReadUsdCnyFromHead(string path, out decimal rate) {
  rate = 0m;
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
  try {
   string head;
   using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
   using (var sr = new StreamReader(fs, Encoding.UTF8)) {
    char[] buf = new char[2048];
    int n = sr.Read(buf, 0, buf.Length);
    head = new string(buf, 0, n);
   }
   try {
    var m = eaiUsdCnyHeadRegex.Match(head);
    decimal parsed;
    if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)) {
     if (parsed >= EaiMinUsdCny && parsed <= EaiMaxUsdCny) {
      rate = EaiRoundClean(parsed, 4);
      return true;
     }
    }
   } catch (RegexMatchTimeoutException) { }
  } catch (Exception) { }
  return false;
 }

 internal static decimal ReadEdgeOnDeviceUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return EaiFallbackUsdCny;
  decimal rate;
  if (EaiTryReadUsdCnyFromFxFile(Path.Combine(cacheDir, "live-fx-payment.json"), out rate)) {
   return rate;
  }
  if (EaiTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-sms-prices.json"), out rate)) {
   return rate;
  }
  if (EaiTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-model-radar.json"), out rate)) {
   return rate;
  }
  return EaiFallbackUsdCny;
 }

 internal static EaiBenchmarks ComputeEdgeOnDeviceBenchmarks(string modelRadarRaw, string cdnStorageRaw, string gpuPricesRaw) {
  decimal bestFlashUsd1k = 0m;
  string bestFlashModel = "";
  decimal bestMainUsd1k = 0m;
  string bestMainModel = "";

  if (!string.IsNullOrWhiteSpace(modelRadarRaw) && IsLikelyValidJson(modelRadarRaw)) {
   try {
    var root = Codec().DeserializeObject(modelRadarRaw) as Dictionary<string, object>;
    object modelsObj;
    if (root != null && root.TryGetValue("models", out modelsObj)) {
     var list = modelsObj as IList;
     if (list != null) {
      for (int i = 0; i < list.Count; i++) {
       var row = list[i] as Dictionary<string, object>;
       if (row == null) continue;
       object freeObj;
       if (row.TryGetValue("is_free", out freeObj) && freeObj is bool && (bool)freeObj) continue;
       string id = EaiCleanText(EaiGetDictString(row, "id"), 80);
       string name = EaiCleanText(EaiGetDictString(row, "name"), 44);
       if (string.IsNullOrEmpty(id)) continue;
       if (string.IsNullOrEmpty(name)) name = id;

       decimal inUsd = 0m, outUsd = 0m;
       object inObj, outObj;
       if (!row.TryGetValue("input_usd_1m", out inObj) || !EaiTryParseDecimal(inObj, out inUsd) || inUsd <= 0m) continue;
       if (!row.TryGetValue("output_usd_1m", out outObj) || !EaiTryParseDecimal(outObj, out outUsd) || outUsd <= 0m) continue;

       decimal usd1kCalls = EaiLlmInputMillionsPer1k * inUsd + EaiLlmOutputMillionsPer1k * outUsd;
       if (usd1kCalls <= 0.005m) continue;

       bool isSmallLlm = false;
       try {
        isSmallLlm = eaiSmallLlmModelRegex.IsMatch(id) || eaiSmallLlmModelRegex.IsMatch(name);
       } catch (RegexMatchTimeoutException) { }

       if (isSmallLlm && inUsd <= 0.15m && outUsd <= 0.50m) {
        if (bestFlashUsd1k <= 0m || usd1kCalls < bestFlashUsd1k) {
         bestFlashUsd1k = usd1kCalls;
         bestFlashModel = name;
        }
       }
       if (inUsd >= 0.10m && inUsd <= 0.60m && outUsd >= 0.25m && outUsd <= 2.50m) {
        if (bestMainUsd1k <= 0m || usd1kCalls < bestMainUsd1k) {
         bestMainUsd1k = usd1kCalls;
         bestMainModel = name;
        }
       }
      }
     }
    }
   } catch (Exception) { }
  }

  if (bestFlashUsd1k <= 0m) {
   bestFlashUsd1k = EaiFallbackFlashUsd1kCalls;
   bestFlashModel = "Flash 轻量云端 API 基准";
  }
  if (bestMainUsd1k <= 0m) {
   bestMainUsd1k = EaiFallbackMainstreamUsd1kCalls;
   bestMainModel = "主流 Mini/Flash 云端 API 基准";
  }

  decimal r2StorageUsd = EaiFallbackR2StorageUsdGbMo;
  decimal r2FreeGb = EaiFallbackR2FreeGb;
  decimal r2EgressUsd = 0m;

  if (!string.IsNullOrWhiteSpace(cdnStorageRaw) && IsLikelyValidJson(cdnStorageRaw)) {
   try {
    var root = Codec().DeserializeObject(cdnStorageRaw) as Dictionary<string, object>;
    object itemsObj;
    if (root != null && root.TryGetValue("items", out itemsObj)) {
     var list = itemsObj as IList;
     if (list != null) {
      for (int i = 0; i < list.Count; i++) {
       var row = list[i] as Dictionary<string, object>;
       if (row == null) continue;
       string id = EaiGetDictString(row, "id").Trim();
       if (!string.Equals(id, "cloudflare-r2", StringComparison.OrdinalIgnoreCase)) continue;
       decimal st = 0m, fg = 0m, eg = 0m;
       object stObj, fgObj, egObj;
       if (row.TryGetValue("storage_usd_gb_mo", out stObj) && EaiTryParseDecimal(stObj, out st) && st > 0m && st < 1m) {
        r2StorageUsd = st;
       }
       if (row.TryGetValue("free_storage_gb", out fgObj) && EaiTryParseDecimal(fgObj, out fg) && fg >= 0m) {
        r2FreeGb = fg;
       }
       if (row.TryGetValue("egress_usd_gb", out egObj) && EaiTryParseDecimal(egObj, out eg) && eg >= 0m) {
        r2EgressUsd = eg;
       }
       break;
      }
     }
    }
   } catch (Exception) { }
  }

  decimal bestGpuCnyHr = 0m;
  string bestGpuLabel = "";
  if (!string.IsNullOrWhiteSpace(gpuPricesRaw) && IsLikelyValidJson(gpuPricesRaw)) {
   try {
    var root = Codec().DeserializeObject(gpuPricesRaw) as Dictionary<string, object>;
    object sumObj;
    if (root != null && root.TryGetValue("summary_by_gpu", out sumObj)) {
     var list = sumObj as IList;
     if (list != null) {
      for (int i = 0; i < list.Count; i++) {
       var row = list[i] as Dictionary<string, object>;
       if (row == null) continue;
       decimal spot = 0m, od = 0m;
       object sObj, oObj;
       if (row.TryGetValue("best_spot_cny_hr", out sObj)) EaiTryParseDecimal(sObj, out spot);
       if (row.TryGetValue("best_ondemand_cny_hr", out oObj)) EaiTryParseDecimal(oObj, out od);
       decimal cand = 0m;
       if (spot > 0.10m && od > 0.10m) cand = spot < od ? spot : od;
       else if (spot > 0.10m) cand = spot;
       else if (od > 0.10m) cand = od;
       if (cand <= 0.10m) continue;
       if (bestGpuCnyHr <= 0m || cand < bestGpuCnyHr) {
        bestGpuCnyHr = cand;
        string gpuName = EaiCleanText(EaiGetDictString(row, "gpu"), 24);
        string prov = EaiCleanText(EaiGetDictString(row, "best_provider"), 20);
        bestGpuLabel = string.IsNullOrEmpty(prov) ? gpuName : (gpuName + " (" + prov + ")");
       }
      }
     }
    }
   } catch (Exception) { }
  }
  if (bestGpuCnyHr <= 0m) {
   bestGpuCnyHr = EaiFallbackGpuCnyHr;
   bestGpuLabel = "24GB 裸卡时租基准";
  }

  return new EaiBenchmarks {
   flash_api_usd_1k_calls = EaiRoundClean(bestFlashUsd1k, 4),
   flash_api_model = EaiCleanText(bestFlashModel, 40),
   mainstream_api_usd_1k_calls = EaiRoundClean(bestMainUsd1k, 4),
   mainstream_api_model = EaiCleanText(bestMainModel, 40),
   asr_api_usd_1k_calls = EaiFallbackAsrUsd1kCalls,
   r2_storage_usd_gb_mo = EaiRoundClean(r2StorageUsd, 4),
   r2_free_storage_gb = EaiRoundClean(r2FreeGb, 1),
   r2_egress_usd_gb = EaiRoundClean(r2EgressUsd, 4),
   cheapest_gpu_cny_hr = EaiRoundClean(bestGpuCnyHr, 2),
   cheapest_gpu_label = EaiCleanText(bestGpuLabel, 38),
   basis_note = "按 10K DAU x 20 次/日 (600万次/月, 800输入+300输出 Token) 对比 R2 零出站静态分发核算"
  };
 }

 static bool EaiIsRollingTag(string tag) {
  if (string.IsNullOrWhiteSpace(tag)) return true;
  try {
   return eaiRollingTagRegex.IsMatch(tag.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static bool EaiIsPrereleaseTag(string version) {
  if (string.IsNullOrWhiteSpace(version)) return false;
  return version.IndexOf("-alpha", StringComparison.OrdinalIgnoreCase) >= 0
   || version.IndexOf("-beta", StringComparison.OrdinalIgnoreCase) >= 0
   || version.IndexOf("-rc", StringComparison.OrdinalIgnoreCase) >= 0
   || version.IndexOf("-canary", StringComparison.OrdinalIgnoreCase) >= 0
   || version.IndexOf("-next", StringComparison.OrdinalIgnoreCase) >= 0
   || version.IndexOf("-preview", StringComparison.OrdinalIgnoreCase) >= 0
   || version.IndexOf("-pre", StringComparison.OrdinalIgnoreCase) >= 0
   || version.IndexOf(".dev", StringComparison.OrdinalIgnoreCase) >= 0;
 }

 static string EaiExtractRawTag(string releaseUrl, string entryId) {
  if (!string.IsNullOrEmpty(releaseUrl)) {
   try {
    var m = eaiReleaseTagUrlRegex.Match(releaseUrl);
    if (m.Success) {
     string rawTag = m.Groups[1].Value;
     try { rawTag = Uri.UnescapeDataString(rawTag); } catch (Exception) { }
     return EaiCleanText(rawTag, 64);
    }
   } catch (RegexMatchTimeoutException) { }
  }
  if (!string.IsNullOrEmpty(entryId)) {
   try {
    var m = eaiAtomIdTagRegex.Match(entryId);
    if (m.Success) {
     return EaiCleanText(m.Groups[1].Value, 64);
    }
   } catch (RegexMatchTimeoutException) { }
  }
  return "";
 }

 static string EaiNormalizeReleaseTag(string rawTag) {
  string cleaned = EaiCleanText(rawTag, 36);
  if (string.IsNullOrEmpty(cleaned)) return "";
  try {
   var m = eaiSemverExtractRegex.Match(cleaned);
   if (m.Success) {
    return "v" + m.Groups[1].Value;
   }
  } catch (RegexMatchTimeoutException) { }
  return cleaned;
 }

 static string EaiExtractReleaseVersion(string releaseUrl, string entryId, string entryTitle) {
  string rawTag = EaiExtractRawTag(releaseUrl, entryId);
  if (!string.IsNullOrEmpty(rawTag)) {
   string norm = EaiNormalizeReleaseTag(rawTag);
   if (!string.IsNullOrEmpty(norm)) return norm;
  }
  return EaiNormalizeReleaseTag(entryTitle);
 }

 internal static EaiReleaseInfo ParseEdgeOnDeviceReleaseAtom(string xmlRaw, string fallbackRepo) {
  var result = new EaiReleaseInfo { Ok = false, Version = "", ReleasedAt = "", ReleaseUrl = "" };
  if (string.IsNullOrWhiteSpace(xmlRaw)) return result;

  try {
   var settings = new XmlReaderSettings {
    DtdProcessing = DtdProcessing.Prohibit,
    XmlResolver = null,
    MaxCharactersInDocument = 8000000,
    IgnoreComments = true,
    IgnoreWhitespace = true
   };

   EaiReleaseInfo firstCandidate = null;
   EaiReleaseInfo preferredCandidate = null;
   int entriesSeen = 0;

   using (var sr = new StringReader(xmlRaw))
   using (var reader = XmlReader.Create(sr, settings)) {
    while (reader.Read()) {
     if (reader.NodeType == XmlNodeType.Element && string.Equals(reader.LocalName, "entry", StringComparison.Ordinal)) {
      entriesSeen++;
      string title = "";
      string updated = "";
      string entryId = "";
      string linkHref = "";

      if (!reader.IsEmptyElement) {
       int entryDepth = reader.Depth;
       bool moved = reader.Read();
       while (moved) {
        if (reader.NodeType == XmlNodeType.EndElement
         && reader.Depth == entryDepth
         && string.Equals(reader.LocalName, "entry", StringComparison.Ordinal)) {
         break;
        }
        if (reader.NodeType == XmlNodeType.Element && reader.Depth == entryDepth + 1) {
         string local = reader.LocalName;
         if (string.Equals(local, "content", StringComparison.Ordinal)) {
          reader.Skip();
          moved = !reader.EOF;
          continue;
         }
         if (string.Equals(local, "title", StringComparison.Ordinal)) {
          title = reader.ReadElementContentAsString();
          moved = !reader.EOF;
          continue;
         }
         if (string.Equals(local, "updated", StringComparison.Ordinal)) {
          updated = reader.ReadElementContentAsString();
          moved = !reader.EOF;
          continue;
         }
         if (string.Equals(local, "id", StringComparison.Ordinal)) {
          entryId = reader.ReadElementContentAsString();
          moved = !reader.EOF;
          continue;
         }
         if (string.Equals(local, "link", StringComparison.Ordinal)) {
          string rel = reader.GetAttribute("rel");
          string href = reader.GetAttribute("href");
          if (!string.IsNullOrWhiteSpace(href)
           && (string.IsNullOrEmpty(rel) || string.Equals(rel, "alternate", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(linkHref))) {
           linkHref = href.Trim();
          }
         }
        }
        moved = reader.Read();
       }
      }

      string safeLink = EaiSanitizeHttpsUrl(linkHref);
      if (string.IsNullOrEmpty(safeLink) && !string.IsNullOrEmpty(fallbackRepo)) {
       safeLink = EaiSanitizeHttpsUrl("https://github.com/" + fallbackRepo + "/releases");
      }
      string rawTag = EaiExtractRawTag(safeLink, entryId);
      string version = EaiExtractReleaseVersion(safeLink, entryId, title);
      string normDate = EaiNormalizeIsoTimestamp(updated);

      if (!string.IsNullOrEmpty(version)) {
       var cand = new EaiReleaseInfo {
        Ok = true,
        Version = version,
        ReleasedAt = normDate,
        ReleaseUrl = safeLink
       };
       if (firstCandidate == null) firstCandidate = cand;
       bool isSubpackageTag = !string.IsNullOrEmpty(rawTag)
        && (rawTag.StartsWith("plugin-", StringComparison.OrdinalIgnoreCase)
         || rawTag.IndexOf('/') >= 0);
       bool isRolling = EaiIsRollingTag(version) || (!string.IsNullOrEmpty(rawTag) && EaiIsRollingTag(rawTag));
       bool isPre = EaiIsPrereleaseTag(version) || EaiIsPrereleaseTag(title);
       if (preferredCandidate == null && !isRolling && !isPre && !isSubpackageTag) {
        preferredCandidate = cand;
        break;
       }
      }
      if (entriesSeen >= EaiMaxAtomEntries) break;
     }
    }
   }

   if (preferredCandidate != null) return preferredCandidate;
   if (firstCandidate != null) return firstCandidate;
  } catch (Exception) { }

  return result;
 }

 static Dictionary<string, EaiPriorItem> ParseExistingEdgeOnDeviceCache(string existingRaw) {
  var map = new Dictionary<string, EaiPriorItem>(32, StringComparer.OrdinalIgnoreCase);
  if (string.IsNullOrWhiteSpace(existingRaw) || !IsLikelyValidJson(existingRaw)) return map;
  try {
   var root = Codec().DeserializeObject(existingRaw) as Dictionary<string, object>;
   if (root == null) return map;
   object itemsObj;
   if (!root.TryGetValue("items", out itemsObj)) return map;
   var list = itemsObj as IList;
   if (list == null) return map;

   for (int i = 0; i < list.Count; i++) {
    var row = list[i] as Dictionary<string, object>;
    if (row == null) continue;
    string id = EaiCleanText(EaiGetDictString(row, "id"), 48);
    if (string.IsNullOrEmpty(id)) continue;
    map[id] = new EaiPriorItem {
     LatestVersion = EaiCleanText(EaiGetDictString(row, "latest_version"), 36),
     ReleasedAt = EaiNormalizeIsoTimestamp(EaiGetDictString(row, "released_at"))
    };
   }
  } catch (Exception) {
   map.Clear();
  }
  return map;
 }

 static EaiSourceStatus BuildEaiSourceStatus(EaiReleaseInfo rel, string fallbackUrl) {
  bool ok = rel != null && rel.Ok;
  return new EaiSourceStatus {
   ok = ok,
   version = ok ? EaiCleanText(rel.Version, 36) : "",
   released_at = ok ? EaiNormalizeIsoTimestamp(rel.ReleasedAt) : "",
   url = ok && !string.IsNullOrEmpty(rel.ReleaseUrl) ? rel.ReleaseUrl : EaiSanitizeHttpsUrl(fallbackUrl)
  };
 }

 internal static string BuildEdgeOnDeviceAiRadarJson(
  Dictionary<string, EaiReleaseInfo> liveAtoms,
  string modelRadarRaw,
  string cdnStorageRaw,
  string gpuPricesRaw,
  string existingCacheRaw,
  decimal usdCny) {
  var priorMap = ParseExistingEdgeOnDeviceCache(existingCacheRaw);

  decimal safeFx = (usdCny >= EaiMinUsdCny && usdCny <= EaiMaxUsdCny)
   ? EaiRoundClean(usdCny, 4)
   : EaiFallbackUsdCny;

  EaiReleaseInfo tfRel = null;
  EaiReleaseInfo webLlmRel = null;
  EaiReleaseInfo ortRel = null;
  EaiReleaseInfo mnnRel = null;
  EaiReleaseInfo whisperRel = null;
  if (liveAtoms != null) {
   liveAtoms.TryGetValue("transformers_js", out tfRel);
   liveAtoms.TryGetValue("web_llm", out webLlmRel);
   liveAtoms.TryGetValue("onnxruntime", out ortRel);
   liveAtoms.TryGetValue("mnn", out mnnRel);
   liveAtoms.TryGetValue("whisper_cpp", out whisperRel);
  }

  int liveFeedsOk = ((tfRel != null && tfRel.Ok) ? 1 : 0)
   + ((webLlmRel != null && webLlmRel.Ok) ? 1 : 0)
   + ((ortRel != null && ortRel.Ok) ? 1 : 0)
   + ((mnnRel != null && mnnRel.Ok) ? 1 : 0)
   + ((whisperRel != null && whisperRel.Ok) ? 1 : 0);

  // Return null on all-5-source failure when valid prior cache exists so existing cache is preserved.
  if (liveFeedsOk == 0 && priorMap.Count > 0) {
   return null;
  }

  var benchmarks = ComputeEdgeOnDeviceBenchmarks(modelRadarRaw, cdnStorageRaw, gpuPricesRaw);
  string nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

  var items = new List<EaiRuntimeItem>(eaiCatalog.Length);
  int browserCnt = 0;
  int desktopDotnetCnt = 0;
  int mobileCnt = 0;
  decimal maxMonthlySaved = 0m;
  decimal cheapestR2 = decimal.MaxValue;

  for (int i = 0; i < eaiCatalog.Length; i++) {
   var spec = eaiCatalog[i];
   string safeUrl = EaiSanitizeHttpsUrl(spec.Url);
   if (string.IsNullOrEmpty(safeUrl)) continue;

   EaiPriorItem prior = null;
   priorMap.TryGetValue(spec.Id, out prior);

   string latestVersion = "";
   string releasedAt = "";
   bool sourceMatched = false;

   if (!string.IsNullOrEmpty(spec.AtomKey)) {
    EaiReleaseInfo rel = null;
    if (liveAtoms != null) liveAtoms.TryGetValue(spec.AtomKey, out rel);
    if (rel != null && rel.Ok) {
     latestVersion = EaiCleanText(rel.Version, 36);
     releasedAt = EaiNormalizeIsoTimestamp(rel.ReleasedAt);
     sourceMatched = true;
    } else if (prior != null) {
     latestVersion = EaiCleanText(prior.LatestVersion, 36);
     releasedAt = EaiNormalizeIsoTimestamp(prior.ReleasedAt);
    }
   }

   decimal usdPer1kCalls;
   if (string.Equals(spec.CostTier, "mainstream", StringComparison.Ordinal)) {
    usdPer1kCalls = benchmarks.mainstream_api_usd_1k_calls;
   } else if (string.Equals(spec.CostTier, "asr", StringComparison.Ordinal)) {
    usdPer1kCalls = benchmarks.asr_api_usd_1k_calls;
   } else {
    usdPer1kCalls = benchmarks.flash_api_usd_1k_calls;
   }

   decimal savedCny10kDau = EaiRoundClean(usdPer1kCalls * EaiRefCallsKPer10kDau * spec.WorkloadFactor * safeFx, 2);

   // R2 static model hosting reference (paid storage rate for bundle_size_mb, zero egress on Cloudflare R2)
   decimal bundleGb = (decimal)spec.BundleSizeMb / 1024m;
   decimal r2CnyMo = EaiRoundClean(bundleGb * benchmarks.r2_storage_usd_gb_mo * safeFx, 2);
   if (r2CnyMo < 0.01m && spec.BundleSizeMb > 0) r2CnyMo = 0.01m;

   if (string.Equals(spec.Track, EaiTrackBrowser, StringComparison.Ordinal)) browserCnt++;
   else if (string.Equals(spec.Track, EaiTrackDesktopDotnet, StringComparison.Ordinal)) desktopDotnetCnt++;
   else if (string.Equals(spec.Track, EaiTrackMobile, StringComparison.Ordinal)) mobileCnt++;

   if (savedCny10kDau > maxMonthlySaved) maxMonthlySaved = savedCny10kDau;
   if (r2CnyMo < cheapestR2) cheapestR2 = r2CnyMo;

   items.Add(new EaiRuntimeItem {
    id = spec.Id,
    name = spec.Name,
    track = spec.Track,
    license = spec.License,
    engine_family = spec.EngineFamily,
    supports_dotnet = spec.SupportsDotnet,
    offline_ready = spec.OfflineReady,
    bundle_size_mb = spec.BundleSizeMb,
    min_client_ram_gb = EaiRoundClean(spec.MinClientRamGb, 1),
    typical_models = EaiCleanText(spec.TypicalModels, 48),
    quant_format = EaiCleanText(spec.QuantFormat, 32),
    cloud_api_saved_per_10k_dau_cny = savedCny10kDau,
    r2_cdn_hosting_cny_mo = r2CnyMo,
    latest_version = latestVersion,
    released_at = releasedAt,
    source_matched = sourceMatched,
    quick_cmd = EaiCleanText(spec.QuickCmd, 140),
    pitfall_note = EaiCleanText(spec.PitfallNote, 76),
    url = safeUrl
   });
  }

  if (cheapestR2 == decimal.MaxValue) cheapestR2 = 0m;

  var payload = new EaiRadarPayload {
   updated_at = nowIso,
   fx_usd_cny = safeFx,
   sources = new EaiSources {
    transformers_js_atom = BuildEaiSourceStatus(tfRel, "https://github.com/huggingface/transformers.js/releases"),
    web_llm_atom = BuildEaiSourceStatus(webLlmRel, "https://github.com/mlc-ai/web-llm/releases"),
    onnxruntime_atom = BuildEaiSourceStatus(ortRel, "https://github.com/microsoft/onnxruntime/releases"),
    mnn_atom = BuildEaiSourceStatus(mnnRel, "https://github.com/alibaba/MNN/releases"),
    whisper_cpp_atom = BuildEaiSourceStatus(whisperRel, "https://github.com/ggml-org/whisper.cpp/releases")
   },
   benchmarks = benchmarks,
   summary = new EaiSummary {
    total = items.Count,
    browser_count = browserCnt,
    desktop_dotnet_count = desktopDotnetCnt,
    mobile_count = mobileCnt,
    live_feeds_ok = liveFeedsOk,
    live_feeds_total = 5,
    max_monthly_saved_10k_dau_cny = EaiRoundClean(maxMonthlySaved, 2),
    cheapest_r2_cny_mo = EaiRoundClean(cheapestR2, 2)
   },
   items = items
  };

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  // Progressive trimmer to strictly enforce <= 26,624 bytes (UTF-8 no BOM)
  if (utf8NoBom.GetByteCount(serialized) > EaiMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = EaiCleanText(payload.items[i].pitfall_note, 46);
    payload.items[i].typical_models = EaiCleanText(payload.items[i].typical_models, 34);
    payload.items[i].quick_cmd = EaiCleanText(payload.items[i].quick_cmd, 96);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > EaiMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = EaiCleanText(payload.items[i].pitfall_note, 26);
    payload.items[i].typical_models = EaiCleanText(payload.items[i].typical_models, 24);
    payload.items[i].quick_cmd = EaiCleanText(payload.items[i].quick_cmd, 64);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > EaiMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = "";
    payload.items[i].typical_models = EaiCleanText(payload.items[i].typical_models, 20);
    payload.items[i].quick_cmd = EaiCleanText(payload.items[i].quick_cmd, 48);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > EaiMaxPayloadBytes) {
   return null;
  }

  return serialized;
 }

 static async Task<string> ReadEdgeOnDeviceBoundedStringAsync(HttpResponseMessage resp, int maxBytes, CancellationToken ct) {
  if (resp == null || resp.Content == null) return null;
  using (var stream = await resp.Content.ReadAsStreamAsync())
  using (var ms = new MemoryStream()) {
   byte[] buffer = new byte[16384];
   int total = 0;
   while (true) {
    ct.ThrowIfCancellationRequested();
    int read = await stream.ReadAsync(buffer, 0, buffer.Length, ct);
    if (read <= 0) break;
    total += read;
    if (total > maxBytes) return null;
    ms.Write(buffer, 0, read);
   }
   return Encoding.UTF8.GetString(ms.ToArray());
  }
 }

 static async Task<string> FetchEdgeOnDeviceAtomAsync(HttpClient primary, HttpClient fallback, string url) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(EaiSourceTimeoutSeconds))) {
    var clients = (fallback != null && !ReferenceEquals(primary, fallback))
     ? new HttpClient[] { primary, fallback }
     : new HttpClient[] { primary };

    for (int i = 0; i < clients.Length; i++) {
     var client = clients[i];
     if (client == null) continue;
     bool hasFallback = (i < clients.Length - 1);
     try {
      using (var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token)) {
       if (hasFallback) {
        attemptCts.CancelAfter(TimeSpan.FromSeconds(EaiPrimaryAttemptSeconds));
       }
       using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, "application/atom+xml,application/xml,text/xml;q=0.9,*/*;q=0.8", attemptCts.Token)) {
        if (!resp.IsSuccessStatusCode) {
         if (hasFallback) continue;
         return null;
        }
        return await ReadEdgeOnDeviceBoundedStringAsync(resp, EaiMaxResponseBytes, attemptCts.Token);
       }
      }
     } catch (Exception ex) {
      if (cts.IsCancellationRequested || !hasFallback || !IsTransientTransportError(ex)) {
       return null;
      }
     }
    }
   }
  } catch (Exception) {
   return null;
  }
  return null;
 }

 static string ReadEdgeOnDeviceOptionalFile(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   string content = ReadTextReadOnlyShared(path);
   return IsLikelyValidJson(content) ? content : null;
  } catch (Exception) {
   return null;
  }
 }

 internal static async Task<string> BuildEdgeOnDeviceAiRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  string modelRadarRaw = null;
  string cdnStorageRaw = null;
  string gpuPricesRaw = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = ReadEdgeOnDeviceOptionalFile(Path.Combine(cacheDir, "live-edge-ondevice.json"));
   modelRadarRaw = ReadEdgeOnDeviceOptionalFile(Path.Combine(cacheDir, "live-model-radar.json"));
   cdnStorageRaw = ReadEdgeOnDeviceOptionalFile(Path.Combine(cacheDir, "live-cdn-storage.json"));
   gpuPricesRaw = ReadEdgeOnDeviceOptionalFile(Path.Combine(cacheDir, "live-gpu-prices.json"));
  }
  decimal usdCny = ReadEdgeOnDeviceUsdCny(cacheDir);

  var liveAtoms = new Dictionary<string, EaiReleaseInfo>(5, StringComparer.OrdinalIgnoreCase);
  var atomLock = new object();

  var atomEndpoints = new Tuple<string, string, string>[] {
   Tuple.Create("transformers_js", EaiTransformersAtomUrl, "huggingface/transformers.js"),
   Tuple.Create("web_llm", EaiWebLlmAtomUrl, "mlc-ai/web-llm"),
   Tuple.Create("onnxruntime", EaiOnnxRuntimeAtomUrl, "microsoft/onnxruntime"),
   Tuple.Create("mnn", EaiMnnAtomUrl, "alibaba/MNN"),
   Tuple.Create("whisper_cpp", EaiWhisperCppAtomUrl, "ggml-org/whisper.cpp")
  };

  using (var gate = new SemaphoreSlim(EaiConcurrency, EaiConcurrency)) {
   var tasks = new List<Task>(atomEndpoints.Length);
   for (int i = 0; i < atomEndpoints.Length; i++) {
    var ep = atomEndpoints[i];
    tasks.Add(RunThrottledAsync(gate, async () => {
     string xmlRaw = await FetchEdgeOnDeviceAtomAsync(primary, fallback, ep.Item2);
     if (string.IsNullOrWhiteSpace(xmlRaw)) return;
     var parsed = await Task.Run(() => ParseEdgeOnDeviceReleaseAtom(xmlRaw, ep.Item3));
     if (parsed != null && parsed.Ok) {
      lock (atomLock) {
       liveAtoms[ep.Item1] = parsed;
      }
     }
    }));
   }
   await Task.WhenAll(tasks);
  }

  return await Task.Run(() => BuildEdgeOnDeviceAiRadarJson(liveAtoms, modelRadarRaw, cdnStorageRaw, gpuPricesRaw, existingRaw, usdCny));
 }

 internal static void SaveEdgeOnDeviceCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid edge-ondevice radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > EaiMaxPayloadBytes) {
   throw new InvalidDataException("Edge-ondevice radar cache exceeds 26624 byte limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  Directory.CreateDirectory(cacheDir);
  string livePath = Path.Combine(cacheDir, "live-edge-ondevice.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncEdgeOnDeviceAiRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-edge-ondevice.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, EdgeOnDeviceAiTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["edge-ondevice.jsonState"] = "ok";
    data["edge-ondevice.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm");
   }
   return;
  }

  try {
   string payload = await BuildEdgeOnDeviceAiRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > EaiMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["edge-ondevice.jsonState"] = "error"; }
    }
    return;
   }
   SaveLiveCache("edge-ondevice.json", payload);
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["edge-ondevice.jsonState"] = "error"; }
   }
  }
 }
}
