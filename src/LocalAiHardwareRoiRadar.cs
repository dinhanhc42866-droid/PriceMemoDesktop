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
 internal static readonly TimeSpan LocalHardwareRoiTtl = TimeSpan.FromMinutes(360);

 const int HwRoiMaxPayloadBytes = 26624;
 const int HwRoiConcurrency = 3;
 const int HwRoiSourceTimeoutSeconds = 12;
 const int HwRoiPrimaryAttemptSeconds = 7;
 const int HwRoiMaxResponseBytes = 6 * 1024 * 1024;

 const decimal HwRoiFallbackUsdCny = 7.25m;
 const decimal HwRoiMinUsdCny = 6.0m;
 const decimal HwRoiMaxUsdCny = 8.5m;

 const string HwCatAppleUnified = "apple_unified";
 const string HwCatNvidiaWorkstation = "nvidia_workstation";
 const string HwCatMiniAiPc = "mini_ai_pc";

 const string HwLlamaCppAtomUrl = "https://github.com/ggml-org/llama.cpp/releases.atom";
 const string HwMlxLmAtomUrl = "https://github.com/ml-explore/mlx-lm/releases.atom";
 const string HwVllmAtomUrl = "https://github.com/vllm-project/vllm/releases.atom";

 static readonly TimeSpan hwRegexTimeout = TimeSpan.FromMilliseconds(500);

 static readonly Regex hwUsdCnyHeadRegex = new Regex(
  @"""usd_cny""\s*:\s*([0-9]+(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  hwRegexTimeout);

 static readonly Regex hwReleaseTagUrlRegex = new Regex(
  @"/releases/tag/([^?#]+)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  hwRegexTimeout);

 static readonly Regex hwAtomIdTagRegex = new Regex(
  @"Repository/\d+/(.+)$",
  RegexOptions.Compiled,
  hwRegexTimeout);

 static readonly Regex hwRollingTagRegex = new Regex(
  @"^(?:nightly|latest|edge|dev|main|master|continuous|canary|snapshot|alpha|beta)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  hwRegexTimeout);

 static readonly Regex hwControlCharRegex = new Regex(
  @"[\r\n\t\x00-\x1F\x7F]+",
  RegexOptions.Compiled,
  hwRegexTimeout);

 static readonly Regex hwGgufSpamRegex = new Regex(
  @"(?i)(?:heretic|uncensored|abliterated|cold-fusion|aggressive|fable-?fusion|gsq-rco|strata)",
  RegexOptions.Compiled,
  hwRegexTimeout);

 public sealed class HwRoiSourceStatus {
  public bool ok { get; set; }
  public string runtime_name { get; set; }
  public string version { get; set; }
  public string released_at { get; set; }
  public string url { get; set; }
 }

 public sealed class HwRoiSources {
  public HwRoiSourceStatus llama_cpp_atom { get; set; }
  public HwRoiSourceStatus mlx_lm_atom { get; set; }
  public HwRoiSourceStatus vllm_atom { get; set; }
 }

 public sealed class HwRoiCategoriesSummary {
  public int apple_unified { get; set; }
  public int nvidia_workstation { get; set; }
  public int mini_ai_pc { get; set; }
 }

 public sealed class HwRoiSummary {
  public int total { get; set; }
  public int live_sources_ok { get; set; }
  public int live_sources_total { get; set; }
  public int live_verified_items { get; set; }
  public decimal min_buy_cny { get; set; }
  public int max_usable_gb { get; set; }
  public int gguf_matched_count { get; set; }
  public HwRoiCategoriesSummary categories { get; set; }
 }

 public sealed class HwRoiItem {
  public string id { get; set; }
  public string name { get; set; }
  public string vendor { get; set; }
  public string category { get; set; }
  public int vram_gb { get; set; }
  public int usable_ai_gb { get; set; }
  public int mem_bw_gbs { get; set; }
  public int load_watts { get; set; }
  public int idle_watts { get; set; }
  public decimal buy_price_cny { get; set; }
  public decimal resale_2yr_pct { get; set; }
  public decimal net_2yr_depr_cny { get; set; }
  public int max_q4_params_b { get; set; }
  public List<string> rec_models { get; set; }
  public decimal est_tok_s_32b { get; set; }
  public decimal est_tok_s_70b { get; set; }
  public string matched_cloud_tier { get; set; }
  public decimal matched_cloud_cny_hr { get; set; }
  public string runtime_name { get; set; }
  public string runtime_version { get; set; }
  public string released_at { get; set; }
  public bool live_verified { get; set; }
  public string quick_cmd { get; set; }
  public string pitfall_note { get; set; }
  public string url { get; set; }
 }

 public sealed class HwRoiPayload {
  public string updated_at { get; set; }
  public decimal usd_cny { get; set; }
  public HwRoiSources sources { get; set; }
  public HwRoiSummary summary { get; set; }
  public List<HwRoiItem> items { get; set; }
 }

 internal sealed class HwAtomReleaseInfo {
  public bool Ok;
  public string Version;
  public string ReleasedAt;
  public string ReleaseUrl;
 }

 sealed class HwPriorItem {
  public string RuntimeVersion;
  public string ReleasedAt;
 }

 sealed class HwGpuSku {
  public string Gpu;
  public int VramGb;
  public decimal OnDemandCnyHr;
  public decimal SpotCnyHr;
  public string Provider;
 }

 sealed class HwCloudMatch {
  public string TierLabel;
  public decimal CnyHr;
 }

 sealed class HwGgufEntry {
  public string Name;
  public string Id;
  public decimal ParamsB;
  public int EstQ4VramGb;
  public int Likes;
  public long Downloads;
  public bool IsClean;
 }

 sealed class HwCatalogSpec {
  public string Id;
  public string Name;
  public string Vendor;
  public string Category;
  public int VramGb;
  public int UsableAiGb;
  public int MemBwGbs;
  public int LoadWatts;
  public int IdleWatts;
  public decimal BuyPriceCny;
  public decimal Resale2YrPct;
  public int MaxQ4ParamsB;
  public decimal EstTokS32b;
  public decimal EstTokS70b;
  public int CloudVramTierGb;
  public string PreferredCloudGpu;
  public int PreferredCloudCards;
  public string FallbackCloudLabel;
  public decimal FallbackCloudUsdHr;
  public string RuntimeKey;
  public string RuntimeName;
  public string[] BaselineModels;
  public string QuickCmd;
  public string PitfallNote;
  public string Url;

  public HwCatalogSpec(
   string id,
   string name,
   string vendor,
   string category,
   int vramGb,
   int usableAiGb,
   int memBwGbs,
   int loadWatts,
   int idleWatts,
   decimal buyPriceCny,
   decimal resale2YrPct,
   int maxQ4ParamsB,
   decimal estTokS32b,
   decimal estTokS70b,
   int cloudVramTierGb,
   string preferredCloudGpu,
   int preferredCloudCards,
   string fallbackCloudLabel,
   decimal fallbackCloudUsdHr,
   string runtimeKey,
   string runtimeName,
   string[] baselineModels,
   string quickCmd,
   string pitfallNote,
   string url) {
   Id = id;
   Name = name;
   Vendor = vendor;
   Category = category;
   VramGb = vramGb;
   UsableAiGb = usableAiGb;
   MemBwGbs = memBwGbs;
   LoadWatts = loadWatts;
   IdleWatts = idleWatts;
   BuyPriceCny = buyPriceCny;
   Resale2YrPct = resale2YrPct;
   MaxQ4ParamsB = maxQ4ParamsB;
   EstTokS32b = estTokS32b;
   EstTokS70b = estTokS70b;
   CloudVramTierGb = cloudVramTierGb;
   PreferredCloudGpu = preferredCloudGpu;
   PreferredCloudCards = preferredCloudCards;
   FallbackCloudLabel = fallbackCloudLabel;
   FallbackCloudUsdHr = fallbackCloudUsdHr;
   RuntimeKey = runtimeKey;
   RuntimeName = runtimeName;
   BaselineModels = baselineModels;
   QuickCmd = quickCmd;
   PitfallNote = pitfallNote;
   Url = url;
  }
 }

 static readonly HwCatalogSpec[] hwCatalogSpecs = {
  // ===== 1. apple_unified (6) =====
  new HwCatalogSpec(
   "mac-mini-m4-24g",
   "Mac mini M4 24GB",
   "Apple",
   HwCatAppleUnified,
   24, 18, 120, 38, 5, 5999m, 65m, 27, 0m, 0m,
   16, "RTX 3090", 1, "1x RTX 3090 24GB", 0.14m,
   "mlx_lm", "Apple MLX-LM",
   new string[] { "Qwen3-14B Q4", "Gemma-3-12B Q4" },
   "pip install -U mlx-lm && mlx_lm.generate --model mlx-community/Qwen2.5-14B-Instruct-4bit --prompt \"Hello\"",
   "120GB/s 带宽仅适合 7B-14B 个人轻量辅助；macOS 默认 GPU 上限约 75%，大上下文易触发 swap",
   "https://www.apple.com.cn/mac-mini/"),

  new HwCatalogSpec(
   "mac-mini-m4pro-48g",
   "Mac mini M4 Pro 48GB",
   "Apple",
   HwCatAppleUnified,
   48, 36, 273, 65, 7, 13999m, 65m, 48, 12.5m, 0m,
   48, "A6000", 1, "1x A6000 48GB", 0.33m,
   "mlx_lm", "Apple MLX-LM",
   new string[] { "Qwen2.5-32B Q4", "QwQ-32B Q4" },
   "mlx_lm.server --model mlx-community/Qwen2.5-Coder-32B-Instruct-4bit --port 8080",
   "静音极省电且二手保值高，适合桌面 32B 日常编码；长文本 Prompt Prefill 速度明显慢于独显",
   "https://www.apple.com.cn/mac-mini/"),

  new HwCatalogSpec(
   "mac-mini-m4pro-64g",
   "Mac mini M4 Pro 64GB",
   "Apple",
   HwCatAppleUnified,
   64, 48, 273, 70, 8, 15499m, 65m, 72, 12.8m, 6.1m,
   48, "L20", 1, "1x L20 48GB", 0.38m,
   "mlx_lm", "Apple MLX-LM",
   new string[] { "Llama-3.3-70B Q4", "Qwen2.5-32B Q8" },
   "sudo sysctl iogpu.wired_limit_mb=55296 && mlx_lm.server --model mlx-community/Llama-3.3-70B-Instruct-4bit --port 8080",
   "64GB 刚好越过 70B Q4 门槛，需用 sysctl 放宽 wired_limit_mb；273GB/s 跑 70B 约 6 tok/s",
   "https://www.apple.com.cn/mac-mini/"),

  new HwCatalogSpec(
   "mac-studio-m4max-128g",
   "Mac Studio M4 Max 128GB",
   "Apple",
   HwCatAppleUnified,
   128, 96, 546, 135, 12, 27999m, 65m, 140, 24.0m, 11.8m,
   128, "A100 80GB", 2, "2x A100 80GB", 1.72m,
   "mlx_lm", "Apple MLX-LM",
   new string[] { "Llama-3.3-70B Q6", "Qwen3-110B MoE Q4" },
   "sudo sysctl iogpu.wired_limit_mb=114688 && mlx_lm.server --model mlx-community/Qwen2.5-72B-Instruct-4bit --port 8080",
   "546GB/s 带宽兼顾安静与速度，桌面单机跑 70B-120B 最均衡甜点；大并发吞吐弱于多卡 vLLM",
   "https://www.apple.com.cn/mac-studio/"),

  new HwCatalogSpec(
   "mac-studio-m3ultra-256g",
   "Mac Studio M3 Ultra 256GB",
   "Apple",
   HwCatAppleUnified,
   256, 192, 819, 195, 16, 46999m, 60m, 280, 35.0m, 17.5m,
   256, "A100 80GB", 4, "4x A100 80GB", 3.44m,
   "mlx_lm", "Apple MLX-LM",
   new string[] { "Qwen3-235B-A22B Q4", "DeepSeek-R1 671B IQ2" },
   "sudo sysctl iogpu.wired_limit_mb=229376 && mlx_lm.server --model mlx-community/Qwen3-235B-A22B-4bit --port 8080",
   "256GB 统一内存不到 200W 满载即可私有化跑 235B MoE，同级云端需 4x80GB 节点；首字延迟略高",
   "https://www.apple.com.cn/mac-studio/"),

  new HwCatalogSpec(
   "mac-studio-m3ultra-512g",
   "Mac Studio M3 Ultra 512GB",
   "Apple",
   HwCatAppleUnified,
   512, 448, 819, 215, 18, 74999m, 55m, 671, 36.0m, 18.0m,
   384, "A100 80GB", 8, "8x A100 80GB", 6.88m,
   "mlx_lm", "Apple MLX-LM",
   new string[] { "DeepSeek-R1 671B Q4", "DeepSeek-V3 671B Q4" },
   "sudo sysctl iogpu.wired_limit_mb=475136 && mlx_lm.server --model mlx-community/DeepSeek-R1-4bit --port 8080",
   "消费级桌面唯一单机满血跑 DeepSeek 671B Q4 方案，满载仅 215W；单用户可用但不适合多人高并发",
   "https://www.apple.com.cn/mac-studio/"),

  // ===== 2. nvidia_workstation (8) =====
  new HwCatalogSpec(
   "rtx-4060ti-16g-rig",
   "单卡 RTX 4060 Ti 16GB 整机",
   "NVIDIA",
   HwCatNvidiaWorkstation,
   16, 15, 288, 220, 45, 6800m, 55m, 22, 0m, 0m,
   16, "RTX 3090", 1, "1x RTX 3090 24GB", 0.14m,
   "llama_cpp", "llama.cpp",
   new string[] { "Qwen3-14B Q4", "Gemma-3-12B Q4" },
   "llama-server -hf unsloth/Qwen2.5-14B-Instruct-GGUF:Q4_K_M -ngl 99 -c 8192 --port 8080",
   "全新质保入手门槛最低，支持 FP8/CUDA 全生态；128-bit 位宽仅 288GB/s，性价比不如二手 3090",
   "https://www.nvidia.cn/geforce/graphics-cards/40-series/rtx-4060-4060ti/"),

  new HwCatalogSpec(
   "rtx-3090-24g-used",
   "单卡二手 RTX 3090 24GB 工作站",
   "NVIDIA",
   HwCatNvidiaWorkstation,
   24, 23, 936, 420, 65, 9500m, 58m, 35, 38.0m, 0m,
   24, "RTX 3090", 1, "1x RTX 3090 24GB", 0.14m,
   "llama_cpp", "llama.cpp",
   new string[] { "Qwen2.5-32B Q4", "DeepSeek-R1-Distill-32B Q4" },
   "llama-server -hf unsloth/Qwen2.5-Coder-32B-Instruct-GGUF:Q4_K_M -ngl 99 -fa on -c 8192 --port 8080",
   "936GB/s 显存带宽与二手保值双优，本地 32B 守门员；二手矿卡需查显存温度并换相变硅脂垫",
   "https://github.com/ggml-org/llama.cpp"),

  new HwCatalogSpec(
   "rtx-3090-48g-2x",
   "双卡二手 RTX 3090 48GB NVLink",
   "NVIDIA",
   HwCatNvidiaWorkstation,
   48, 46, 936, 760, 95, 17800m, 55m, 72, 46.0m, 21.5m,
   48, "A6000", 1, "1x A6000 48GB", 0.33m,
   "vllm", "vLLM",
   new string[] { "Llama-3.3-70B AWQ", "Qwen2.5-72B Q4" },
   "vllm serve Qwen/Qwen2.5-72B-Instruct-AWQ --tensor-parallel-size 2 --gpu-memory-utilization 0.92 --port 8000",
   "双卡 NVLink 跑 70B AWQ 超过 20 tok/s 且支持并发；需 1200W+ 电源、双槽涡轮卡与独立风道",
   "https://github.com/vllm-project/vllm"),

  new HwCatalogSpec(
   "rtx-3090-96g-4x",
   "四卡二手 RTX 3090 96GB 服务器",
   "NVIDIA",
   HwCatNvidiaWorkstation,
   96, 92, 936, 1420, 160, 35500m, 52m, 140, 58.0m, 32.0m,
   96, "A6000", 2, "2x A6000 48GB", 0.66m,
   "vllm", "vLLM",
   new string[] { "Llama-3.3-70B FP8", "Qwen3-110B MoE AWQ" },
   "vllm serve meta-llama/Llama-3.3-70B-Instruct --tensor-parallel-size 4 --max-model-len 32768 --port 8000",
   "小团队自建高并发吞吐神器；满载 1400W+ 需 2000W 电源、机柜散热与降压限功耗(250W/卡)",
   "https://github.com/vllm-project/vllm"),

  new HwCatalogSpec(
   "rtx-4090-24g-rig",
   "单卡 RTX 4090 24GB 工作站",
   "NVIDIA",
   HwCatNvidiaWorkstation,
   24, 23, 1008, 480, 65, 19800m, 62m, 35, 45.0m, 0m,
   24, "RTX 4090", 1, "1x RTX 4090 24GB", 0.30m,
   "llama_cpp", "llama.cpp",
   new string[] { "Qwen2.5-32B Q4", "Flux.1-Dev FP8" },
   "llama-server -hf unsloth/Qwen2.5-Coder-32B-Instruct-GGUF:Q4_K_M -ngl 99 -fa on -c 16384 --port 8080",
   "FP8 算力与 Prefill 速度强于 3090 且兼顾生图/微调；24GB 显存上限仍是瓶颈，注意 12VHPWR 接口防烧",
   "https://www.nvidia.cn/geforce/graphics-cards/40-series/rtx-4090/"),

  new HwCatalogSpec(
   "rtx-4090-48g-2x",
   "双卡 RTX 4090 48GB 工作站",
   "NVIDIA",
   HwCatNvidiaWorkstation,
   48, 46, 1008, 900, 95, 38800m, 60m, 72, 56.0m, 26.5m,
   48, "RTX 4090", 2, "2x RTX 4090 24GB", 0.60m,
   "vllm", "vLLM",
   new string[] { "Llama-3.3-70B AWQ", "Qwen2.5-72B AWQ" },
   "vllm serve Qwen/Qwen2.5-72B-Instruct-AWQ --tensor-parallel-size 2 --enable-chunked-prefill --port 8000",
   "4090 无 NVLink 需走 PCIe 4.0 x8/x8 通信，但高算力与 FP8 让 70B 推理及 LoRA 微调极为流畅",
   "https://github.com/vllm-project/vllm"),

  new HwCatalogSpec(
   "rtx-5090-32g-rig",
   "单卡 RTX 5090 32GB 工作站",
   "NVIDIA",
   HwCatNvidiaWorkstation,
   32, 31, 1792, 620, 75, 26800m, 65m, 45, 74.0m, 0m,
   32, "RTX 5090", 1, "1x RTX 5090 32GB", 0.45m,
   "llama_cpp", "llama.cpp",
   new string[] { "Qwen2.5-32B Q6_K", "DeepSeek-R1-Distill-32B Q6" },
   "llama-server -hf unsloth/Qwen2.5-Coder-32B-Instruct-GGUF:Q6_K -ngl 99 -fa on -c 32768 --port 8080",
   "1792GB/s GDDR7 + 原生 FP4，单卡 32B Q6/长上下文飙至 74 tok/s；需 ATX 3.1 1000W+ 电源与强散热",
   "https://www.nvidia.cn/geforce/graphics-cards/50-series/rtx-5090/"),

  new HwCatalogSpec(
   "rtx-5090-64g-2x",
   "双卡 RTX 5090 64GB 工作站",
   "NVIDIA",
   HwCatNvidiaWorkstation,
   64, 62, 1792, 1180, 110, 52800m, 62m, 96, 88.0m, 44.0m,
   64, "RTX 5090", 2, "2x RTX 5090 32GB", 0.90m,
   "vllm", "vLLM",
   new string[] { "Llama-3.3-70B FP4", "Qwen2.5-72B AWQ" },
   "vllm serve meta-llama/Llama-3.3-70B-Instruct --quantization fp8 --tensor-parallel-size 2 --port 8000",
   "消费级最强双卡推理怪兽，70B 超 40 tok/s 且兼顾视频生成；整机满载近 1200W，采购溢价波动大",
   "https://github.com/vllm-project/vllm"),

  // ===== 3. mini_ai_pc (4) =====
  new HwCatalogSpec(
   "amd-strix-halo-128g",
   "AMD Ryzen AI Max+ 395 128GB (Strix Halo 迷你主机)",
   "AMD",
   HwCatMiniAiPc,
   128, 96, 256, 125, 18, 14999m, 52m, 140, 12.0m, 5.8m,
   128, "A100 80GB", 2, "2x A100 80GB", 1.72m,
   "llama_cpp", "llama.cpp",
   new string[] { "Llama-3.3-70B Q4", "Qwen3-110B MoE Q4" },
   "llama-server -hf unsloth/Qwen2.5-32B-Instruct-GGUF:Q4_K_M -ngl 99 --port 8080",
   "¥1.5万买到 96GB+ 可分配显存的 x86/Linux 迷你主机，性价比炸裂；256GB/s 带宽跑 MoE 远快于稠密 70B",
   "https://www.amd.com/en/products/processors/laptop/ryzen/ai-300-series/amd-ryzen-ai-max-plus-395.html"),

  new HwCatalogSpec(
   "nvidia-dgx-spark-128g",
   "NVIDIA DGX Spark 128GB (Grace Blackwell 桌面超算)",
   "NVIDIA",
   HwCatMiniAiPc,
   128, 116, 273, 170, 20, 29999m, 58m, 180, 14.5m, 7.2m,
   128, "A100 80GB", 2, "2x A100 80GB", 1.72m,
   "vllm", "vLLM",
   new string[] { "Llama-3.3-70B FP4", "Qwen3-120B MoE FP4" },
   "vllm serve nvidia/Llama-3.3-70B-Instruct-FP4 --gpu-memory-utilization 0.90 --port 8000",
   "原生 CUDA/Blackwell FP4 算力 + 128GB 统一内存，支持双机 ConnectX-7 互联；LPDDR5X 273GB/s 限制稠密解码",
   "https://www.nvidia.com/en-us/products/workstations/dgx-spark/"),

  new HwCatalogSpec(
   "mbp-m4max-128g",
   "MacBook Pro M4 Max 128GB (移动工作站)",
   "Apple",
   HwCatMiniAiPc,
   128, 96, 546, 110, 10, 36999m, 62m, 140, 23.5m, 11.5m,
   128, "A100 80GB", 2, "2x A100 80GB", 1.72m,
   "mlx_lm", "Apple MLX-LM",
   new string[] { "Llama-3.3-70B Q4", "Qwen2.5-Coder-32B Q8" },
   "mlx_lm.server --model mlx-community/Qwen2.5-Coder-32B-Instruct-8bit --port 8080",
   "唯一可离线断网随身携带的 128GB 大模型工作站；较同配置 Mac Studio 溢价约 ¥9000 且持续满载风扇较明显",
   "https://www.apple.com.cn/macbook-pro/"),

  new HwCatalogSpec(
   "p40-2080ti-22g-budget",
   "二手 Tesla P40 / 2080Ti 22GB 极客入门机",
   "NVIDIA",
   HwCatMiniAiPc,
   22, 21, 616, 310, 55, 4200m, 45m, 32, 24.0m, 0m,
   24, "RTX 3090", 1, "1x RTX 3090 24GB", 0.14m,
   "llama_cpp", "llama.cpp",
   new string[] { "Qwen2.5-32B IQ4_XS", "Qwen3-14B Q8" },
   "llama-server -hf unsloth/Qwen2.5-14B-Instruct-GGUF:Q4_K_M -ngl 99 -c 8192 --port 8080",
   "¥4000 档极客魔改 22GB/24GB 入门之选；2080Ti 22G 无官保且 P40 缺原生 FP16/BF16、需自行改涡轮散热",
   "https://github.com/ggml-org/llama.cpp")
 };

 static string HwCleanText(string value, int maxLen) {
  if (string.IsNullOrWhiteSpace(value)) return "";
  string cleaned;
  try {
   cleaned = hwControlCharRegex.Replace(value, " ").Trim();
  } catch (RegexMatchTimeoutException) {
   cleaned = value.Trim();
  }
  if (maxLen > 0 && cleaned.Length > maxLen) {
   int cut = maxLen;
   if (cut > 0 && char.IsHighSurrogate(cleaned[cut - 1])) cut--;
   cleaned = cleaned.Substring(0, cut).TrimEnd();
  }
  return cleaned;
 }

 static decimal HwRoundClean(decimal value, int decimals) {
  decimal rounded = Math.Round(value, decimals, MidpointRounding.AwayFromZero);
  if (rounded == 0m) return 0m;
  string fmt = decimals == 0 ? "0" : (decimals == 1 ? "0.#" : (decimals == 2 ? "0.##" : "0.####"));
  decimal clean;
  if (decimal.TryParse(rounded.ToString(fmt, CultureInfo.InvariantCulture), NumberStyles.Number, CultureInfo.InvariantCulture, out clean)) {
   return clean;
  }
  return rounded;
 }

 static bool HwTryParseDecimal(object raw, out decimal value) {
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

 static int HwParseInt(object raw, int fallback) {
  if (raw == null) return fallback;
  if (raw is int) return (int)raw;
  if (raw is long) {
   long lv = (long)raw;
   if (lv >= int.MinValue && lv <= int.MaxValue) return (int)lv;
   return fallback;
  }
  decimal dv;
  if (HwTryParseDecimal(raw, out dv)) {
   decimal r = Math.Round(dv, 0, MidpointRounding.AwayFromZero);
   if (r >= int.MinValue && r <= int.MaxValue) return (int)r;
  }
  return fallback;
 }

 static long HwParseLong(object raw, long fallback) {
  if (raw == null) return fallback;
  if (raw is long) return (long)raw;
  if (raw is int) return (int)raw;
  decimal dv;
  if (HwTryParseDecimal(raw, out dv)) {
   decimal r = Math.Round(dv, 0, MidpointRounding.AwayFromZero);
   if (r >= long.MinValue && r <= long.MaxValue) return (long)r;
  }
  return fallback;
 }

 static string HwGetDictString(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return "";
  return Convert.ToString(obj, CultureInfo.InvariantCulture) ?? "";
 }

 static string HwSanitizeHttpsUrl(string rawUrl) {
  if (string.IsNullOrWhiteSpace(rawUrl)) return "";
  Uri parsed;
  if (Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out parsed) && IsSafeHttpsUri(parsed)) {
   return parsed.AbsoluteUri;
  }
  return "";
 }

 static string HwNormalizeIsoTimestamp(string raw) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  DateTimeOffset dt;
  if (DateTimeOffset.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt)) {
   return dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  }
  return HwCleanText(raw, 24);
 }

 internal static decimal ComputeHwNet2YrDeprCny(decimal buyPriceCny, decimal resale2YrPct) {
  if (buyPriceCny <= 0m) return 0m;
  decimal pct = resale2YrPct;
  if (pct < 0m) pct = 0m;
  if (pct > 95m) pct = 95m;
  decimal net = buyPriceCny * (1m - (pct / 100m));
  return HwRoundClean(net, 0);
 }

 static bool HwTryReadUsdCnyFromFxFile(string path, out decimal rate) {
  rate = 0m;
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
  try {
   string raw = ReadTextReadOnlyShared(path);
   if (!IsLikelyValidJson(raw)) return false;
   var root = Codec().DeserializeObject(raw) as Dictionary<string, object>;
   if (root == null) return false;

   object topRateObj;
   decimal parsed;
   if (root.TryGetValue("usd_cny", out topRateObj) && HwTryParseDecimal(topRateObj, out parsed)) {
    if (parsed >= HwRoiMinUsdCny && parsed <= HwRoiMaxUsdCny) {
     rate = HwRoundClean(parsed, 4);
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
      if (!string.Equals(HwGetDictString(cur, "code").Trim(), "USD", StringComparison.OrdinalIgnoreCase)) continue;
      object cnyObj;
      if (cur.TryGetValue("cny_per_unit", out cnyObj) && HwTryParseDecimal(cnyObj, out parsed)) {
       if (parsed >= HwRoiMinUsdCny && parsed <= HwRoiMaxUsdCny) {
        rate = HwRoundClean(parsed, 4);
        return true;
       }
      }
      object upcObj;
      decimal upc;
      if (cur.TryGetValue("units_per_cny", out upcObj) && HwTryParseDecimal(upcObj, out upc) && upc > 0.05m) {
       decimal inv = 1m / upc;
       if (inv >= HwRoiMinUsdCny && inv <= HwRoiMaxUsdCny) {
        rate = HwRoundClean(inv, 4);
        return true;
       }
      }
     }
    }
   }
  } catch (Exception) { }
  return false;
 }

 static bool HwTryReadUsdCnyFromHead(string path, out decimal rate) {
  rate = 0m;
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
  try {
   string head;
   using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
   using (var sr = new StreamReader(fs, Encoding.UTF8)) {
    char[] buf = new char[1024];
    int n = sr.Read(buf, 0, buf.Length);
    head = new string(buf, 0, n);
   }
   try {
    var m = hwUsdCnyHeadRegex.Match(head);
    decimal parsed;
    if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)) {
     if (parsed >= HwRoiMinUsdCny && parsed <= HwRoiMaxUsdCny) {
      rate = HwRoundClean(parsed, 4);
      return true;
     }
    }
   } catch (RegexMatchTimeoutException) { }
  } catch (Exception) { }
  return false;
 }

 internal static decimal ReadLocalHardwareUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return HwRoiFallbackUsdCny;
  decimal rate;
  if (HwTryReadUsdCnyFromFxFile(Path.Combine(cacheDir, "live-fx-payment.json"), out rate)) {
   return rate;
  }
  if (HwTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-sms-prices.json"), out rate)) {
   return rate;
  }
  if (HwTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-model-radar.json"), out rate)) {
   return rate;
  }
  return HwRoiFallbackUsdCny;
 }

 static void HwUpsertGpuSku(Dictionary<string, HwGpuSku> map, string gpu, int vramGb, decimal onDemandCny, decimal spotCny, string provider) {
  if (string.IsNullOrEmpty(gpu) || vramGb <= 0) return;
  if (onDemandCny <= 0m && spotCny <= 0m) return;
  HwGpuSku cur;
  if (!map.TryGetValue(gpu, out cur)) {
   map[gpu] = new HwGpuSku {
    Gpu = gpu,
    VramGb = vramGb,
    OnDemandCnyHr = onDemandCny > 0m ? onDemandCny : 0m,
    SpotCnyHr = spotCny > 0m ? spotCny : 0m,
    Provider = provider ?? ""
   };
   return;
  }
  if (vramGb > cur.VramGb) cur.VramGb = vramGb;
  if (onDemandCny > 0m && (cur.OnDemandCnyHr <= 0m || onDemandCny < cur.OnDemandCnyHr)) {
   cur.OnDemandCnyHr = onDemandCny;
   if (!string.IsNullOrEmpty(provider)) cur.Provider = provider;
  }
  if (spotCny > 0m && (cur.SpotCnyHr <= 0m || spotCny < cur.SpotCnyHr)) {
   cur.SpotCnyHr = spotCny;
  }
 }

 static List<HwGpuSku> ParseHwGpuSkus(string gpuRaw) {
  var map = new Dictionary<string, HwGpuSku>(StringComparer.OrdinalIgnoreCase);
  if (string.IsNullOrWhiteSpace(gpuRaw) || !IsLikelyValidJson(gpuRaw)) return new List<HwGpuSku>();
  try {
   var root = Codec().DeserializeObject(gpuRaw) as Dictionary<string, object>;
   if (root == null) return new List<HwGpuSku>();

   object sumObj;
   if (root.TryGetValue("summary_by_gpu", out sumObj)) {
    var sumList = sumObj as IList;
    if (sumList != null) {
     for (int i = 0; i < sumList.Count; i++) {
      var row = sumList[i] as Dictionary<string, object>;
      if (row == null) continue;
      string gpu = HwCleanText(HwGetDictString(row, "gpu"), 40);
      int vramGb = row.ContainsKey("vram_gb") ? HwParseInt(row["vram_gb"], 0) : 0;
      decimal spot = 0m, od = 0m;
      object sObj, oObj;
      if (row.TryGetValue("best_spot_cny_hr", out sObj)) HwTryParseDecimal(sObj, out spot);
      if (row.TryGetValue("best_ondemand_cny_hr", out oObj)) HwTryParseDecimal(oObj, out od);
      // Guard against low-stock / anomalous enterprise GPU outlier (< 6 CNY/hr for >= 100GB H200/B200)
      if (vramGb >= 100 && od > 0m && od < 6.0m) od = 0m;
      string provider = HwCleanText(HwGetDictString(row, "best_provider"), 32);
      HwUpsertGpuSku(map, gpu, vramGb, od > 0m ? HwRoundClean(od, 2) : 0m, spot > 0m ? HwRoundClean(spot, 2) : 0m, provider);
     }
    }
   }

   object offersObj;
   if (root.TryGetValue("offers", out offersObj)) {
    var offersList = offersObj as IList;
    if (offersList != null) {
     for (int i = 0; i < offersList.Count; i++) {
      var row = offersList[i] as Dictionary<string, object>;
      if (row == null) continue;
      string gpu = HwCleanText(HwGetDictString(row, "gpu"), 40);
      int vramGb = row.ContainsKey("vram_gb") ? HwParseInt(row["vram_gb"], 0) : 0;
      decimal cnyHr = 0m;
      object pObj;
      if (!row.TryGetValue("cny_hr", out pObj) || !HwTryParseDecimal(pObj, out cnyHr) || cnyHr <= 0m) continue;
      if (vramGb >= 100 && cnyHr < 6.0m) continue;
      string billing = HwGetDictString(row, "billing").Trim();
      string provider = HwCleanText(HwGetDictString(row, "provider"), 32);
      if (string.Equals(billing, "spot", StringComparison.OrdinalIgnoreCase)) {
       HwUpsertGpuSku(map, gpu, vramGb, 0m, HwRoundClean(cnyHr, 2), provider);
      } else {
       HwUpsertGpuSku(map, gpu, vramGb, HwRoundClean(cnyHr, 2), 0m, provider);
      }
     }
    }
   }
  } catch (Exception) {
   map.Clear();
  }
  return new List<HwGpuSku>(map.Values);
 }

 static decimal GetEffectiveSkuCnyHr(HwGpuSku sku) {
  if (sku == null) return 0m;
  if (sku.OnDemandCnyHr > 0m) return sku.OnDemandCnyHr;
  return sku.SpotCnyHr;
 }

 static HwCloudMatch MatchCloudTierForSpec(HwCatalogSpec spec, List<HwGpuSku> skus, decimal usdCny) {
  if (spec == null) {
   return new HwCloudMatch { TierLabel = "1x 24GB GPU", CnyHr = HwRoundClean(0.20m * usdCny, 2) };
  }

  // 1. Try exact preferred GPU class first (keeps 4090/5090/A100/L20/A6000 apples-to-apples)
  if (skus != null && skus.Count > 0 && !string.IsNullOrEmpty(spec.PreferredCloudGpu)) {
   HwGpuSku bestPref = null;
   decimal bestPrefPrice = decimal.MaxValue;
   for (int i = 0; i < skus.Count; i++) {
    var s = skus[i];
    if (s == null || s.VramGb <= 0) continue;
    decimal hr = GetEffectiveSkuCnyHr(s);
    if (hr <= 0m) continue;
    if (s.Gpu.IndexOf(spec.PreferredCloudGpu, StringComparison.OrdinalIgnoreCase) >= 0) {
     // Avoid matching RTX 4090D when RTX 4090 was explicitly requested if exact RTX 4090 exists
     bool isExact = string.Equals(s.Gpu, spec.PreferredCloudGpu, StringComparison.OrdinalIgnoreCase)
      || s.Gpu.StartsWith(spec.PreferredCloudGpu + " ", StringComparison.OrdinalIgnoreCase);
     decimal score = isExact ? hr : (hr + 1000m);
     if (bestPref == null || score < bestPrefPrice) {
      bestPref = s;
      bestPrefPrice = score;
     }
    }
   }
   if (bestPref != null) {
    int cards = spec.PreferredCloudCards > 0 ? spec.PreferredCloudCards : 1;
    if ((long)cards * bestPref.VramGb < spec.CloudVramTierGb) {
     int needed = (int)Math.Ceiling((double)spec.CloudVramTierGb / bestPref.VramGb);
     cards = needed <= 1 ? 1 : (needed <= 2 ? 2 : (needed <= 4 ? 4 : 8));
    }
    decimal totalHr = HwRoundClean(GetEffectiveSkuCnyHr(bestPref) * cards, 2);
    string label = cards.ToString(CultureInfo.InvariantCulture) + "x " + bestPref.Gpu;
    if (!string.IsNullOrEmpty(bestPref.Provider)) {
     label = label + " (" + bestPref.Provider + ")";
    }
    return new HwCloudMatch { TierLabel = HwCleanText(label, 44), CnyHr = totalHr };
   }
  }

  // 2. Fallback: find lowest-cost cloud GPU configuration >= CloudVramTierGb across 1/2/4/8 cards
  if (skus != null && skus.Count > 0) {
   int[] cardCounts = { 1, 2, 4, 8 };
   HwCloudMatch bestAny = null;
   for (int i = 0; i < skus.Count; i++) {
    var s = skus[i];
    if (s == null || s.VramGb <= 0) continue;
    decimal hr = GetEffectiveSkuCnyHr(s);
    if (hr <= 0m) continue;
    int chosenCards = 0;
    for (int c = 0; c < cardCounts.Length; c++) {
     if ((long)cardCounts[c] * s.VramGb >= spec.CloudVramTierGb) {
      chosenCards = cardCounts[c];
      break;
     }
    }
    if (chosenCards <= 0) continue;
    decimal totalHr = HwRoundClean(hr * chosenCards, 2);
    if (bestAny == null || totalHr < bestAny.CnyHr) {
     string label = chosenCards.ToString(CultureInfo.InvariantCulture) + "x " + s.Gpu;
     if (!string.IsNullOrEmpty(s.Provider)) label = label + " (" + s.Provider + ")";
     bestAny = new HwCloudMatch { TierLabel = HwCleanText(label, 44), CnyHr = totalHr };
    }
   }
   if (bestAny != null) return bestAny;
  }

  // 3. Offline baseline fallback scaled by live USD/CNY
  return new HwCloudMatch {
   TierLabel = HwCleanText(spec.FallbackCloudLabel, 44),
   CnyHr = HwRoundClean(spec.FallbackCloudUsdHr * usdCny, 2)
  };
 }

 static List<HwGgufEntry> ParseLocalGgufEntries(string ggufRaw) {
  var list = new List<HwGgufEntry>();
  if (string.IsNullOrWhiteSpace(ggufRaw) || !IsLikelyValidJson(ggufRaw)) return list;
  try {
   var root = Codec().DeserializeObject(ggufRaw) as Dictionary<string, object>;
   if (root == null) return list;
   object itemsObj;
   if (!root.TryGetValue("items", out itemsObj)) return list;
   var arr = itemsObj as IList;
   if (arr == null) return list;

   for (int i = 0; i < arr.Count; i++) {
    var row = arr[i] as Dictionary<string, object>;
    if (row == null) continue;
    string name = HwCleanText(HwGetDictString(row, "name"), 44);
    string id = HwCleanText(HwGetDictString(row, "id"), 64);
    if (string.IsNullOrEmpty(name)) continue;
    int vramGb = row.ContainsKey("est_q4_vram_gb") ? HwParseInt(row["est_q4_vram_gb"], 0) : 0;
    if (vramGb <= 0) continue;
    decimal paramsB = 0m;
    object pbObj;
    if (row.TryGetValue("params_b", out pbObj)) HwTryParseDecimal(pbObj, out paramsB);
    int likes = row.ContainsKey("likes") ? HwParseInt(row["likes"], 0) : 0;
    long downloads = row.ContainsKey("downloads") ? HwParseLong(row["downloads"], 0L) : 0L;

    bool isSpam = false;
    try {
     isSpam = hwGgufSpamRegex.IsMatch(name) || hwGgufSpamRegex.IsMatch(id);
    } catch (RegexMatchTimeoutException) { }
    bool isTrustedOrg = id.StartsWith("unsloth/", StringComparison.OrdinalIgnoreCase)
     || id.StartsWith("google/", StringComparison.OrdinalIgnoreCase)
     || id.StartsWith("nvidia/", StringComparison.OrdinalIgnoreCase)
     || id.StartsWith("meta-models/", StringComparison.OrdinalIgnoreCase)
     || id.StartsWith("Qwen/", StringComparison.OrdinalIgnoreCase);

    string cleanDisplay = name;
    if (cleanDisplay.EndsWith("-GGUF", StringComparison.OrdinalIgnoreCase)) {
     cleanDisplay = cleanDisplay.Substring(0, cleanDisplay.Length - 5);
    }
    if (cleanDisplay.EndsWith("-Preview", StringComparison.OrdinalIgnoreCase)) {
     cleanDisplay = cleanDisplay.Substring(0, cleanDisplay.Length - 8);
    }
    cleanDisplay = HwCleanText(cleanDisplay, 32);
    if (string.IsNullOrEmpty(cleanDisplay)) continue;

    list.Add(new HwGgufEntry {
     Name = cleanDisplay,
     Id = id,
     ParamsB = paramsB,
     EstQ4VramGb = vramGb,
     Likes = likes,
     Downloads = downloads,
     IsClean = !isSpam && isTrustedOrg && cleanDisplay.Length <= 26
    });
   }
  } catch (Exception) {
   list.Clear();
  }
  return list;
 }

 static List<string> MatchRecModelsForHardware(HwCatalogSpec spec, List<HwGgufEntry> ggufEntries, out bool matchedFromGguf) {
  matchedFromGguf = false;
  var result = new List<string>(3);
  var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

  int budgetGb = spec.UsableAiGb;
  int minSweetGb = budgetGb >= 60 ? 20 : (budgetGb >= 30 ? 16 : (budgetGb >= 20 ? 12 : 5));

  if (ggufEntries != null && ggufEntries.Count > 0) {
   var candidates = new List<HwGgufEntry>();
   for (int i = 0; i < ggufEntries.Count; i++) {
    var g = ggufEntries[i];
    if (g.EstQ4VramGb <= budgetGb && g.EstQ4VramGb >= minSweetGb) {
     candidates.Add(g);
    }
   }
   if (candidates.Count == 0) {
    for (int i = 0; i < ggufEntries.Count; i++) {
     var g = ggufEntries[i];
     if (g.EstQ4VramGb <= budgetGb) candidates.Add(g);
    }
   }

   candidates.Sort(delegate(HwGgufEntry a, HwGgufEntry b) {
    if (a.IsClean != b.IsClean) return a.IsClean ? -1 : 1;
    int vramCmp = b.EstQ4VramGb.CompareTo(a.EstQ4VramGb);
    if (vramCmp != 0) return vramCmp;
    int dlCmp = b.Downloads.CompareTo(a.Downloads);
    if (dlCmp != 0) return dlCmp;
    return b.Likes.CompareTo(a.Likes);
   });

   int ggufTarget = budgetGb >= 96 ? 1 : 2;
   for (int i = 0; i < candidates.Count && result.Count < ggufTarget; i++) {
    var g = candidates[i];
    string label = g.Name + " (" + g.EstQ4VramGb.ToString(CultureInfo.InvariantCulture) + "G)";
    if (seen.Add(g.Name)) {
     result.Add(label);
     matchedFromGguf = true;
    }
   }
  }

  if (spec.BaselineModels != null) {
   for (int i = 0; i < spec.BaselineModels.Length && result.Count < 3; i++) {
    string bm = HwCleanText(spec.BaselineModels[i], 28);
    if (!string.IsNullOrEmpty(bm) && seen.Add(bm)) {
     result.Add(bm);
    }
   }
  }

  return result;
 }

 static bool HwIsRollingTag(string tag) {
  if (string.IsNullOrWhiteSpace(tag)) return true;
  try {
   return hwRollingTagRegex.IsMatch(tag.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static string HwExtractReleaseVersion(string releaseUrl, string entryId, string entryTitle) {
  if (!string.IsNullOrEmpty(releaseUrl)) {
   try {
    var m = hwReleaseTagUrlRegex.Match(releaseUrl);
    if (m.Success) {
     string rawTag = m.Groups[1].Value;
     try { rawTag = Uri.UnescapeDataString(rawTag); } catch (Exception) { }
     string cleaned = HwCleanText(rawTag, 36);
     if (!string.IsNullOrEmpty(cleaned)) return cleaned;
    }
   } catch (RegexMatchTimeoutException) { }
  }
  if (!string.IsNullOrEmpty(entryId)) {
   try {
    var m = hwAtomIdTagRegex.Match(entryId);
    if (m.Success) {
     string cleaned = HwCleanText(m.Groups[1].Value, 36);
     if (!string.IsNullOrEmpty(cleaned)) return cleaned;
    }
   } catch (RegexMatchTimeoutException) { }
  }
  return HwCleanText(entryTitle, 36);
 }

 internal static HwAtomReleaseInfo ParseLocalHardwareAtom(string xmlRaw, string fallbackRepo) {
  var result = new HwAtomReleaseInfo { Ok = false, Version = "", ReleasedAt = "", ReleaseUrl = "" };
  if (string.IsNullOrWhiteSpace(xmlRaw)) return result;

  try {
   var settings = new XmlReaderSettings {
    DtdProcessing = DtdProcessing.Prohibit,
    XmlResolver = null,
    MaxCharactersInDocument = 8000000,
    IgnoreComments = true,
    IgnoreWhitespace = true
   };

   HwAtomReleaseInfo firstCandidate = null;
   HwAtomReleaseInfo preferredCandidate = null;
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

      string safeLink = HwSanitizeHttpsUrl(linkHref);
      if (string.IsNullOrEmpty(safeLink) && !string.IsNullOrEmpty(fallbackRepo)) {
       safeLink = HwSanitizeHttpsUrl("https://github.com/" + fallbackRepo + "/releases");
      }
      string version = HwExtractReleaseVersion(safeLink, entryId, title);
      string normDate = HwNormalizeIsoTimestamp(updated);

      if (!string.IsNullOrEmpty(version)) {
       var cand = new HwAtomReleaseInfo {
        Ok = true,
        Version = version,
        ReleasedAt = normDate,
        ReleaseUrl = safeLink
       };
       if (firstCandidate == null) firstCandidate = cand;
       if (preferredCandidate == null && !HwIsRollingTag(version)) {
        preferredCandidate = cand;
        break;
       }
      }
      if (entriesSeen >= 6) break;
     }
    }
   }

   if (preferredCandidate != null) return preferredCandidate;
   if (firstCandidate != null) return firstCandidate;
  } catch (Exception) { }

  return result;
 }

 static Dictionary<string, HwPriorItem> ParseExistingLocalHardwareCache(string existingRaw, out Dictionary<string, HwAtomReleaseInfo> priorSources) {
  priorSources = new Dictionary<string, HwAtomReleaseInfo>(4, StringComparer.OrdinalIgnoreCase);
  var map = new Dictionary<string, HwPriorItem>(24, StringComparer.OrdinalIgnoreCase);
  if (string.IsNullOrWhiteSpace(existingRaw) || !IsLikelyValidJson(existingRaw)) return map;
  try {
   var root = Codec().DeserializeObject(existingRaw) as Dictionary<string, object>;
   if (root == null) return map;

   object sourcesObj;
   if (root.TryGetValue("sources", out sourcesObj)) {
    var srcDict = sourcesObj as Dictionary<string, object>;
    if (srcDict != null) {
     string[] keys = { "llama_cpp_atom", "mlx_lm_atom", "vllm_atom" };
     string[] mapKeys = { "llama_cpp", "mlx_lm", "vllm" };
     for (int i = 0; i < keys.Length; i++) {
      object sObj;
      if (srcDict.TryGetValue(keys[i], out sObj)) {
       var sd = sObj as Dictionary<string, object>;
       if (sd == null) continue;
       string ver = HwCleanText(HwGetDictString(sd, "version"), 36);
       string relAt = HwNormalizeIsoTimestamp(HwGetDictString(sd, "released_at"));
       string sUrl = HwSanitizeHttpsUrl(HwGetDictString(sd, "url"));
       if (!string.IsNullOrEmpty(ver)) {
        priorSources[mapKeys[i]] = new HwAtomReleaseInfo {
         Ok = false,
         Version = ver,
         ReleasedAt = relAt,
         ReleaseUrl = sUrl
        };
       }
      }
     }
    }
   }

   object itemsObj;
   if (!root.TryGetValue("items", out itemsObj)) return map;
   var list = itemsObj as IList;
   if (list == null) return map;

   for (int i = 0; i < list.Count; i++) {
    var row = list[i] as Dictionary<string, object>;
    if (row == null) continue;
    string id = HwCleanText(HwGetDictString(row, "id"), 48);
    if (string.IsNullOrEmpty(id)) continue;
    map[id] = new HwPriorItem {
     RuntimeVersion = HwCleanText(HwGetDictString(row, "runtime_version"), 36),
     ReleasedAt = HwNormalizeIsoTimestamp(HwGetDictString(row, "released_at"))
    };
   }
  } catch (Exception) {
   map.Clear();
   priorSources.Clear();
  }
  return map;
 }

 internal static string BuildLocalHardwareRoiJson(
  Dictionary<string, HwAtomReleaseInfo> liveAtoms,
  string gpuPricesRaw,
  string localGgufRaw,
  string existingCacheRaw,
  decimal usdCny) {
  Dictionary<string, HwAtomReleaseInfo> priorSources;
  var priorItems = ParseExistingLocalHardwareCache(existingCacheRaw, out priorSources);

  decimal safeFx = (usdCny >= HwRoiMinUsdCny && usdCny <= HwRoiMaxUsdCny)
   ? HwRoundClean(usdCny, 4)
   : HwRoiFallbackUsdCny;

  HwAtomReleaseInfo llamaLive = null;
  HwAtomReleaseInfo mlxLive = null;
  HwAtomReleaseInfo vllmLive = null;
  if (liveAtoms != null) {
   liveAtoms.TryGetValue("llama_cpp", out llamaLive);
   liveAtoms.TryGetValue("mlx_lm", out mlxLive);
   liveAtoms.TryGetValue("vllm", out vllmLive);
  }

  bool okLlama = llamaLive != null && llamaLive.Ok;
  bool okMlx = mlxLive != null && mlxLive.Ok;
  bool okVllm = vllmLive != null && vllmLive.Ok;
  int liveSourcesOk = (okLlama ? 1 : 0) + (okMlx ? 1 : 0) + (okVllm ? 1 : 0);

  // All-fail guard: preserve existing valid cache untouched when all 3 Atom feeds fail.
  if (liveSourcesOk == 0 && priorItems.Count > 0) {
   return null;
  }

  var gpuSkus = ParseHwGpuSkus(gpuPricesRaw);
  var ggufEntries = ParseLocalGgufEntries(localGgufRaw);

  var items = new List<HwRoiItem>(hwCatalogSpecs.Length);
  int catApple = 0, catNvidia = 0, catMini = 0;
  int liveVerifiedItems = 0, ggufMatchedCount = 0;
  decimal minBuyCny = decimal.MaxValue;
  int maxUsableGb = 0;

  for (int i = 0; i < hwCatalogSpecs.Length; i++) {
   var spec = hwCatalogSpecs[i];
   string safeUrl = HwSanitizeHttpsUrl(spec.Url);
   if (string.IsNullOrEmpty(safeUrl)) continue;

   HwAtomReleaseInfo liveRel = null;
   if (liveAtoms != null) liveAtoms.TryGetValue(spec.RuntimeKey, out liveRel);
   HwAtomReleaseInfo priorSrc = null;
   priorSources.TryGetValue(spec.RuntimeKey, out priorSrc);
   HwPriorItem priorItem = null;
   priorItems.TryGetValue(spec.Id, out priorItem);

   bool liveVerified = false;
   string runtimeVer = "";
   string releasedAt = "";

   if (liveRel != null && liveRel.Ok) {
    runtimeVer = HwCleanText(liveRel.Version, 36);
    releasedAt = HwNormalizeIsoTimestamp(liveRel.ReleasedAt);
    liveVerified = true;
   } else if (priorItem != null && !string.IsNullOrEmpty(priorItem.RuntimeVersion)) {
    runtimeVer = HwCleanText(priorItem.RuntimeVersion, 36);
    releasedAt = HwNormalizeIsoTimestamp(priorItem.ReleasedAt);
   } else if (priorSrc != null && !string.IsNullOrEmpty(priorSrc.Version)) {
    runtimeVer = HwCleanText(priorSrc.Version, 36);
    releasedAt = HwNormalizeIsoTimestamp(priorSrc.ReleasedAt);
   }

   var cloudMatch = MatchCloudTierForSpec(spec, gpuSkus, safeFx);
   bool matchedGguf;
   var recModels = MatchRecModelsForHardware(spec, ggufEntries, out matchedGguf);
   if (matchedGguf) ggufMatchedCount++;

   decimal netDepr = ComputeHwNet2YrDeprCny(spec.BuyPriceCny, spec.Resale2YrPct);

   if (string.Equals(spec.Category, HwCatAppleUnified, StringComparison.Ordinal)) catApple++;
   else if (string.Equals(spec.Category, HwCatNvidiaWorkstation, StringComparison.Ordinal)) catNvidia++;
   else if (string.Equals(spec.Category, HwCatMiniAiPc, StringComparison.Ordinal)) catMini++;

   if (liveVerified) liveVerifiedItems++;
   if (spec.BuyPriceCny < minBuyCny) minBuyCny = spec.BuyPriceCny;
   if (spec.UsableAiGb > maxUsableGb) maxUsableGb = spec.UsableAiGb;

   items.Add(new HwRoiItem {
    id = spec.Id,
    name = spec.Name,
    vendor = spec.Vendor,
    category = spec.Category,
    vram_gb = spec.VramGb,
    usable_ai_gb = spec.UsableAiGb,
    mem_bw_gbs = spec.MemBwGbs,
    load_watts = spec.LoadWatts,
    idle_watts = spec.IdleWatts,
    buy_price_cny = HwRoundClean(spec.BuyPriceCny, 0),
    resale_2yr_pct = HwRoundClean(spec.Resale2YrPct, 1),
    net_2yr_depr_cny = netDepr,
    max_q4_params_b = spec.MaxQ4ParamsB,
    rec_models = recModels,
    est_tok_s_32b = HwRoundClean(spec.EstTokS32b, 1),
    est_tok_s_70b = HwRoundClean(spec.EstTokS70b, 1),
    matched_cloud_tier = cloudMatch.TierLabel,
    matched_cloud_cny_hr = cloudMatch.CnyHr,
    runtime_name = spec.RuntimeName,
    runtime_version = runtimeVer,
    released_at = releasedAt,
    live_verified = liveVerified,
    quick_cmd = HwCleanText(spec.QuickCmd, 140),
    pitfall_note = HwCleanText(spec.PitfallNote, 76),
    url = safeUrl
   });
  }

  HwAtomReleaseInfo priorLlama = null;
  HwAtomReleaseInfo priorMlx = null;
  HwAtomReleaseInfo priorVllm = null;
  priorSources.TryGetValue("llama_cpp", out priorLlama);
  priorSources.TryGetValue("mlx_lm", out priorMlx);
  priorSources.TryGetValue("vllm", out priorVllm);

  var payload = new HwRoiPayload {
   updated_at = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
   usd_cny = safeFx,
   sources = new HwRoiSources {
    llama_cpp_atom = new HwRoiSourceStatus {
     ok = okLlama,
     runtime_name = "llama.cpp",
     version = okLlama ? HwCleanText(llamaLive.Version, 36) : (priorLlama != null ? priorLlama.Version : ""),
     released_at = okLlama ? HwNormalizeIsoTimestamp(llamaLive.ReleasedAt) : (priorLlama != null ? priorLlama.ReleasedAt : ""),
     url = okLlama ? HwSanitizeHttpsUrl(llamaLive.ReleaseUrl) : "https://github.com/ggml-org/llama.cpp/releases"
    },
    mlx_lm_atom = new HwRoiSourceStatus {
     ok = okMlx,
     runtime_name = "Apple MLX-LM",
     version = okMlx ? HwCleanText(mlxLive.Version, 36) : (priorMlx != null ? priorMlx.Version : ""),
     released_at = okMlx ? HwNormalizeIsoTimestamp(mlxLive.ReleasedAt) : (priorMlx != null ? priorMlx.ReleasedAt : ""),
     url = okMlx ? HwSanitizeHttpsUrl(mlxLive.ReleaseUrl) : "https://github.com/ml-explore/mlx-lm/releases"
    },
    vllm_atom = new HwRoiSourceStatus {
     ok = okVllm,
     runtime_name = "vLLM",
     version = okVllm ? HwCleanText(vllmLive.Version, 36) : (priorVllm != null ? priorVllm.Version : ""),
     released_at = okVllm ? HwNormalizeIsoTimestamp(vllmLive.ReleasedAt) : (priorVllm != null ? priorVllm.ReleasedAt : ""),
     url = okVllm ? HwSanitizeHttpsUrl(vllmLive.ReleaseUrl) : "https://github.com/vllm-project/vllm/releases"
    }
   },
   summary = new HwRoiSummary {
    total = items.Count,
    live_sources_ok = liveSourcesOk,
    live_sources_total = 3,
    live_verified_items = liveVerifiedItems,
    min_buy_cny = minBuyCny < decimal.MaxValue ? HwRoundClean(minBuyCny, 0) : 0m,
    max_usable_gb = maxUsableGb,
    gguf_matched_count = ggufMatchedCount,
    categories = new HwRoiCategoriesSummary {
     apple_unified = catApple,
     nvidia_workstation = catNvidia,
     mini_ai_pc = catMini
    }
   },
   items = items
  };

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  // Progressive trimmer to strictly enforce <= 26,624 bytes (UTF-8 no BOM)
  if (utf8NoBom.GetByteCount(serialized) > HwRoiMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = HwCleanText(payload.items[i].pitfall_note, 48);
    payload.items[i].quick_cmd = HwCleanText(payload.items[i].quick_cmd, 96);
    if (payload.items[i].rec_models != null && payload.items[i].rec_models.Count > 2) {
     payload.items[i].rec_models.RemoveRange(2, payload.items[i].rec_models.Count - 2);
    }
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > HwRoiMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = HwCleanText(payload.items[i].pitfall_note, 28);
    payload.items[i].quick_cmd = HwCleanText(payload.items[i].quick_cmd, 64);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > HwRoiMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = "";
    payload.items[i].quick_cmd = HwCleanText(payload.items[i].quick_cmd, 44);
    if (payload.items[i].rec_models != null && payload.items[i].rec_models.Count > 1) {
     payload.items[i].rec_models.RemoveRange(1, payload.items[i].rec_models.Count - 1);
    }
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > HwRoiMaxPayloadBytes) {
   return null;
  }

  return serialized;
 }

 static async Task<string> ReadHwBoundedStringAsync(HttpResponseMessage resp, int maxBytes, CancellationToken ct) {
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

 static async Task<string> FetchLocalHardwareAtomAsync(HttpClient primary, HttpClient fallback, string url) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(HwRoiSourceTimeoutSeconds))) {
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
        attemptCts.CancelAfter(TimeSpan.FromSeconds(HwRoiPrimaryAttemptSeconds));
       }
       using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, "application/atom+xml,application/xml,text/xml;q=0.9,*/*;q=0.8", attemptCts.Token)) {
        if (!resp.IsSuccessStatusCode) {
         if (hasFallback) continue;
         return null;
        }
        return await ReadHwBoundedStringAsync(resp, HwRoiMaxResponseBytes, attemptCts.Token);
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

 static string ReadHwOptionalFile(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   string content = ReadTextReadOnlyShared(path);
   return IsLikelyValidJson(content) ? content : null;
  } catch (Exception) {
   return null;
  }
 }

 internal static async Task<string> BuildLocalHardwareRoiJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  string gpuRaw = null;
  string ggufRaw = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = ReadHwOptionalFile(Path.Combine(cacheDir, "live-local-hardware.json"));
   gpuRaw = ReadHwOptionalFile(Path.Combine(cacheDir, "live-gpu-prices.json"));
   ggufRaw = ReadHwOptionalFile(Path.Combine(cacheDir, "live-local-gguf.json"));
  }
  decimal usdCny = ReadLocalHardwareUsdCny(cacheDir);

  var liveAtoms = new Dictionary<string, HwAtomReleaseInfo>(3, StringComparer.OrdinalIgnoreCase);
  var atomLock = new object();

  var atomEndpoints = new Tuple<string, string, string>[] {
   Tuple.Create("llama_cpp", HwLlamaCppAtomUrl, "ggml-org/llama.cpp"),
   Tuple.Create("mlx_lm", HwMlxLmAtomUrl, "ml-explore/mlx-lm"),
   Tuple.Create("vllm", HwVllmAtomUrl, "vllm-project/vllm")
  };

  using (var gate = new SemaphoreSlim(HwRoiConcurrency, HwRoiConcurrency)) {
   var tasks = new List<Task>(atomEndpoints.Length);
   for (int i = 0; i < atomEndpoints.Length; i++) {
    var ep = atomEndpoints[i];
    tasks.Add(RunThrottledAsync(gate, async () => {
     string xmlRaw = await FetchLocalHardwareAtomAsync(primary, fallback, ep.Item2);
     if (string.IsNullOrWhiteSpace(xmlRaw)) return;
     var parsed = await Task.Run(() => ParseLocalHardwareAtom(xmlRaw, ep.Item3));
     if (parsed != null && parsed.Ok) {
      lock (atomLock) {
       liveAtoms[ep.Item1] = parsed;
      }
     }
    }));
   }
   await Task.WhenAll(tasks);
  }

  return await Task.Run(() => BuildLocalHardwareRoiJson(liveAtoms, gpuRaw, ggufRaw, existingRaw, usdCny));
 }

 internal static void SaveLocalHardwareRoiCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid local-hardware ROI radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > HwRoiMaxPayloadBytes) {
   throw new InvalidDataException("Local-hardware ROI radar cache exceeds 26624 byte limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  Directory.CreateDirectory(cacheDir);
  string livePath = Path.Combine(cacheDir, "live-local-hardware.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncLocalHardwareRoiRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-local-hardware.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, LocalHardwareRoiTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["local-hardware.jsonState"] = "ok";
    data["local-hardware.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm");
   }
   return;
  }

  try {
   string payload = await BuildLocalHardwareRoiJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > HwRoiMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["local-hardware.jsonState"] = "error"; }
    }
    return;
   }
   SaveLiveCache("local-hardware.json", payload);
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["local-hardware.jsonState"] = "error"; }
   }
  }
 }
}
