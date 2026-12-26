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
 // LLM Serving Throughput, Self-Host Engine & Dedicated TCO Radar (55th Engine · V23.5)
 // ============================================================================

 internal static readonly TimeSpan LlmServingEngineTtl = TimeSpan.FromMinutes(240);

 const int LseMaxPayloadBytes = 26624;
 const int LseConcurrency = 4;
 const int LseSourceTimeoutSeconds = 12;
 const int LsePrimaryAttemptSeconds = 7;
 const int LseMaxResponseBytes = 4 * 1024 * 1024;
 const int LseMaxAtomEntries = 6;

 const decimal LseFallbackUsdCny = 6.6886m;
 const decimal LseMinUsdCny = 6.0m;
 const decimal LseMaxUsdCny = 8.5m;

 const decimal LseFallbackGpu24GCnyHr = 1.05m;
 const decimal LseFallbackGpu48GCnyHr = 2.21m;
 const decimal LseFallbackGpu80GCnyHr = 5.38m;

 const decimal LseFallbackApi8bOutUsd1M = 0.20m;
 const decimal LseFallbackApi70bOutUsd1M = 0.79m;
 const decimal LseFallbackApiMoeOutUsd1M = 3.96m;

 // Baseline workload: 100M out tokens/day (3,000M/mo) * 32b_70b * fp8_awq * online_chat_p95
 const int LseBaselineDailyOutM = 100;
 const string LseBaselineModelTier = "32b_70b";
 const string LseBaselineQuantMode = "fp8_awq";
 const string LseBaselineWorkloadSla = "online_chat_p95";

 const string LseTrackDatacenter = "datacenter_gpu_engines";
 const string LseTrackHybrid = "hybrid_cpu_quant_engines";
 const string LseTrackManaged = "managed_dedicated_endpoints";

 const string LseKindSelfHostGpu = "selfhost_gpu";
 const string LseKindSelfHostHybrid = "selfhost_hybrid";
 const string LseKindManagedPtu = "managed_ptu";
 const string LseKindManagedGpu = "managed_gpu";

 const string LseVllmAtomUrl = "https://github.com/vllm-project/vllm/releases.atom";
 const string LseSglangAtomUrl = "https://github.com/sgl-project/sglang/releases.atom";
 const string LseLlamaCppAtomUrl = "https://github.com/ggml-org/llama.cpp/releases.atom";
 const string LseLmdeployAtomUrl = "https://github.com/InternLM/lmdeploy/releases.atom";
 const string LseKtransformersAtomUrl = "https://github.com/kvcache-ai/ktransformers/releases.atom";

 readonly object llmServingEngineSync = new object();

 static readonly Regex lseUsdCnyHeadRegex = new Regex(
  @"""(?:usd_cny|fx_usd_cny)""\s*:\s*([0-9]+(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex lseReleaseTagUrlRegex = new Regex(
  @"/releases/tag/([^?#]+)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex lseAtomIdTagRegex = new Regex(
  @"Repository/\d+/(.+)$",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex lseReleasedSuffixRegex = new Regex(
  @"[-_\s](?:released|release)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex lseRollingTagRegex = new Regex(
  @"^(?:nightly|canary|alpha|beta|rc|preview|dev|pre|snapshot|edge|experimental|insiders|latest|main|master|continuous|stable|unstable)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 // Matches llama.cpp stable build tags such as b13719 so they are not mistaken for beta tags.
 static readonly Regex lseBuildTagRegex = new Regex(
  @"^b\d{3,7}$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 // Covers v0.36.0rc2, v0.14.0a2, 2.0.0b17, v2.0.0-beta1, v1.0.0-alpha, nightly/snapshot tags
 static readonly Regex lsePrereleaseTagRegex = new Regex(
  @"(?:(?:^|[-._])(?:nightly|canary|alpha|beta|rc|preview|dev|pre|snapshot|edge|experimental|insiders)(?:[-._]?\d*)?(?:$|[-._])|\d(?:a|b|rc)\d+$|\d[._-](?:a|b|rc)[._-]?\d+$)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 // Skips auxiliary sub-component release tags such as proto-v0.7.0, router-v0.1.0, paper-ktft-v1.1
 static readonly Regex lseSubComponentTagRegex = new Regex(
  @"^(?:proto|router|paper)[-_]",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex lseSemverExtractRegex = new Regex(
  @"(?:^|[/@_ -]|v)(\d+\.\d+(?:\.\d+){0,2}(?:\.post\d+)?(?:-[0-9A-Za-z.-]+)?)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex lseControlCharRegex = new Regex(
  @"[\r\n\t\x00-\x1F\x7F]+",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 public sealed class LseSourceStatus {
  public bool ok { get; set; }
  public string detail { get; set; }
  public string version { get; set; }
  public string released_at { get; set; }
  public int count { get; set; }
  public string url { get; set; }
 }

 public sealed class LseSources {
  public LseSourceStatus vllm_atom { get; set; }
  public LseSourceStatus sglang_atom { get; set; }
  public LseSourceStatus llamacpp_atom { get; set; }
  public LseSourceStatus lmdeploy_atom { get; set; }
  public LseSourceStatus ktransformers_atom { get; set; }
 }

 public sealed class LseBenchmarks {
  public decimal gpu_24g_cny_hr { get; set; }
  public string gpu_24g_label { get; set; }
  public decimal gpu_48g_cny_hr { get; set; }
  public string gpu_48g_label { get; set; }
  public decimal gpu_80g_cny_hr { get; set; }
  public string gpu_80g_label { get; set; }
  public decimal api_8b_out_usd_1m { get; set; }
  public decimal api_8b_out_cny_1m { get; set; }
  public string api_8b_label { get; set; }
  public decimal api_70b_out_usd_1m { get; set; }
  public decimal api_70b_out_cny_1m { get; set; }
  public string api_70b_label { get; set; }
  public decimal api_moe_out_usd_1m { get; set; }
  public decimal api_moe_out_cny_1m { get; set; }
  public string api_moe_label { get; set; }
  public decimal assassin_peak_baseline_cny { get; set; }
  public string assassin_peak_label { get; set; }
  public decimal best_selfhost_baseline_cny { get; set; }
  public decimal best_selfhost_cny_per_1m_out { get; set; }
  public decimal max_saved_baseline_cny { get; set; }
 }

 public sealed class LseBaseline {
  public int daily_out_m { get; set; }
  public string model_tier { get; set; }
  public string quant_mode { get; set; }
  public string workload_sla { get; set; }
  public int monthly_out_m { get; set; }
  public int[] daily_out_m_options { get; set; }
  public string[] model_tier_options { get; set; }
  public string[] quant_mode_options { get; set; }
  public string[] workload_sla_options { get; set; }
  public string basis_note { get; set; }
 }

 public sealed class LseSummary {
  public int total { get; set; }
  public int datacenter_count { get; set; }
  public int hybrid_count { get; set; }
  public int managed_count { get; set; }
  public int selfhost_count { get; set; }
  public int zero_markup_count { get; set; }
  public int live_feeds_ok { get; set; }
  public int live_feeds_total { get; set; }
  public decimal max_saved_cny_baseline { get; set; }
  public decimal best_cny_per_1m_out_baseline { get; set; }
 }

 public sealed class LsePricingParams {
  public string kind { get; set; }
  public string gpu_tier { get; set; }
  public decimal base_tps_per_unit { get; set; }
  public decimal tier_mult_8b { get; set; }
  public decimal tier_mult_70b { get; set; }
  public decimal tier_mult_moe { get; set; }
  public decimal quant_mult_bf16 { get; set; }
  public decimal quant_mult_fp8 { get; set; }
  public decimal quant_mult_int4 { get; set; }
  public decimal prefix_cache_mult { get; set; }
  public int min_units_8b { get; set; }
  public int min_units_70b { get; set; }
  public int min_units_moe { get; set; }
  public decimal host_ram_cny_mo { get; set; }
  public decimal unit_usd_hr { get; set; }
  public decimal batch_hours_factor { get; set; }
 }

 public sealed class LseCatalogItem {
  public string id { get; set; }
  public string name { get; set; }
  public string track { get; set; }
  public string kind { get; set; }
  public bool selfhost_capable { get; set; }
  public bool zero_token_markup { get; set; }
  public string latest_version { get; set; }
  public string released_at { get; set; }
  public LsePricingParams pricing_params { get; set; }
  public string gpu_tier { get; set; }
  public decimal est_cny_baseline { get; set; }
  public decimal est_cny_per_1m_out { get; set; }
  public decimal vs_assassin_saved_cny { get; set; }
  public string quick_cmd { get; set; }
  public string license { get; set; }
  public string url { get; set; }
  public string summary { get; set; }
  public string pitfall_note { get; set; }
 }

 public sealed class LseRadarPayload {
  public string updated_at { get; set; }
  public decimal usd_cny { get; set; }
  public LseSources sources { get; set; }
  public LseBenchmarks benchmarks { get; set; }
  public LseBaseline baseline { get; set; }
  public LseSummary summary { get; set; }
  public List<LseCatalogItem> items { get; set; }
 }

 internal sealed class LseAtomReleaseInfo {
  public bool Ok;
  public string Version;
  public string ReleasedAt;
  public string ReleaseUrl;
 }

 sealed class LsePriorItem {
  public string LatestVersion;
  public string ReleasedAt;
 }

 sealed class LsePriorCache {
  public Dictionary<string, LseAtomReleaseInfo> Sources;
  public Dictionary<string, LsePriorItem> Items;
 }

 internal sealed class LseGpuBench {
  public decimal Gpu24GCnyHr;
  public string Gpu24GLabel;
  public decimal Gpu48GCnyHr;
  public string Gpu48GLabel;
  public decimal Gpu80GCnyHr;
  public string Gpu80GLabel;
 }

 internal sealed class LseApiBench {
  public decimal Api8bUsd1M;
  public decimal Api8bCny1M;
  public string Api8bLabel;
  public decimal Api70bUsd1M;
  public decimal Api70bCny1M;
  public string Api70bLabel;
  public decimal ApiMoeUsd1M;
  public decimal ApiMoeCny1M;
  public string ApiMoeLabel;
 }

 internal sealed class LseCostResult {
  public int RequiredUnits;
  public decimal EffectiveTpsPerUnit;
  public decimal MonthlyCny;
  public decimal CnyPer1MOut;
  public decimal BillableHours;
 }

 sealed class LseCatalogSpec {
  public string Id;
  public string Name;
  public string Track;
  public string Kind;
  public string License;
  public bool SelfhostCapable;
  public bool ZeroTokenMarkup;
  public string GpuTier;
  public LsePricingParams Pricing;
  public string SourceKey;
  public string QuickCmd;
  public string Summary;
  public string PitfallNote;
  public string Url;

  public LseCatalogSpec(
   string id,
   string name,
   string track,
   string kind,
   string license,
   bool selfhostCapable,
   bool zeroTokenMarkup,
   string gpuTier,
   LsePricingParams pricing,
   string sourceKey,
   string quickCmd,
   string summary,
   string pitfallNote,
   string url) {
   Id = id;
   Name = name;
   Track = track;
   Kind = kind;
   License = license;
   SelfhostCapable = selfhostCapable;
   ZeroTokenMarkup = zeroTokenMarkup;
   GpuTier = gpuTier;
   Pricing = pricing;
   SourceKey = sourceKey;
   QuickCmd = quickCmd;
   Summary = summary;
   PitfallNote = pitfallNote;
   Url = url;
  }
 }

 static LsePricingParams MakeLsePricing(
  string kind,
  string gpuTier,
  decimal baseTpsPerUnit,
  decimal tierMult8b,
  decimal tierMult70b,
  decimal tierMultMoe,
  decimal quantMultBf16,
  decimal quantMultFp8,
  decimal quantMultInt4,
  decimal prefixCacheMult,
  int minUnits8b,
  int minUnits70b,
  int minUnitsMoe,
  decimal hostRamCnyMo,
  decimal unitUsdHr,
  decimal batchHoursFactor) {
  return new LsePricingParams {
   kind = kind,
   gpu_tier = gpuTier,
   base_tps_per_unit = LseRoundClean(baseTpsPerUnit, 1),
   tier_mult_8b = LseRoundClean(tierMult8b, 2),
   tier_mult_70b = LseRoundClean(tierMult70b, 2),
   tier_mult_moe = LseRoundClean(tierMultMoe, 2),
   quant_mult_bf16 = LseRoundClean(quantMultBf16, 2),
   quant_mult_fp8 = LseRoundClean(quantMultFp8, 2),
   quant_mult_int4 = LseRoundClean(quantMultInt4, 2),
   prefix_cache_mult = LseRoundClean(prefixCacheMult, 2),
   min_units_8b = minUnits8b,
   min_units_70b = minUnits70b,
   min_units_moe = minUnitsMoe,
   host_ram_cny_mo = LseRoundClean(hostRamCnyMo, 2),
   unit_usd_hr = LseRoundClean(unitUsdHr, 2),
   batch_hours_factor = LseRoundClean(batchHoursFactor, 2)
  };
 }

 static readonly LseCatalogSpec[] lseCatalog = {
  // ===== 1. datacenter_gpu_engines (7 items) =====
  new LseCatalogSpec(
   "vllm-paged-v1",
   "vLLM (PagedAttention / V1)",
   LseTrackDatacenter, LseKindSelfHostGpu, "Apache-2.0",
   true, true, "80g",
   MakeLsePricing(LseKindSelfHostGpu, "80g", 1380m, 3.1m, 1.0m, 0.36m, 0.62m, 1.0m, 1.12m, 1.4m, 1, 1, 4, 0m, 0m, 0.5m),
   "vllm_atom",
   "vllm serve Qwen/Qwen2.5-72B-Instruct-AWQ --enable-prefix-caching --gpu-memory-utilization 0.92",
   "V1 引擎重构 + PagedAttention + Chunked Prefill，生态与新模型首发最全",
   "多卡张量并行需高速 NVLink；默认开启 CUDA Graph 会多占 2-4GB 显存",
   "https://github.com/vllm-project/vllm"),

  new LseCatalogSpec(
   "sglang-radix",
   "SGLang (RadixAttention 前缀复用)",
   LseTrackDatacenter, LseKindSelfHostGpu, "Apache-2.0",
   true, true, "80g",
   MakeLsePricing(LseKindSelfHostGpu, "80g", 1520m, 3.2m, 1.0m, 0.4m, 0.64m, 1.0m, 1.1m, 1.58m, 1, 1, 4, 0m, 0m, 0.5m),
   "sglang_atom",
   "python3 -m sglang.launch_server --model-path Qwen/Qwen2.5-72B-Instruct --tp 2 --port 30000",
   "RadixAttention 树状 KV 复用 + 零开销调度，Agent 多轮长前缀吞吐领先",
   "版本迭代快且对 FlashInfer/CUDA 驱动敏感，生产部署建议锁死镜像 Digest",
   "https://github.com/sgl-project/sglang"),

  new LseCatalogSpec(
   "tensorrt-llm",
   "TensorRT-LLM (NVIDIA FP8/FP4)",
   LseTrackDatacenter, LseKindSelfHostGpu, "Apache-2.0",
   true, true, "80g",
   MakeLsePricing(LseKindSelfHostGpu, "80g", 1860m, 3.3m, 1.0m, 0.42m, 0.66m, 1.0m, 1.15m, 1.38m, 1, 1, 4, 0m, 0m, 0.5m),
   "",
   "trtllm-serve meta-llama/Llama-3.3-70B-Instruct --backend pytorch --tp_size 2",
   "NVIDIA 官方深度内核融合，Hopper/Blackwell FP8 与投机解码单卡极限吞吐",
   "强绑定 NVIDIA GPU 架构与 TensorRT 引擎版本，老卡适配和排错成本较高",
   "https://github.com/NVIDIA/TensorRT-LLM"),

  new LseCatalogSpec(
   "lmdeploy-turbomind",
   "LMDeploy (TurboMind W4A16)",
   LseTrackDatacenter, LseKindSelfHostGpu, "Apache-2.0",
   true, true, "48g",
   MakeLsePricing(LseKindSelfHostGpu, "48g", 1040m, 3.0m, 1.0m, 0.34m, 0.6m, 1.0m, 1.24m, 1.32m, 1, 2, 6, 0m, 0m, 0.5m),
   "lmdeploy_atom",
   "lmdeploy serve api_server internlm/internlm3-8b-instruct --backend turbomind --cache-max-entry-count 0.85",
   "TurboMind C++ 推理核 + W4A16/KV INT4 量化，48GB 卡跑 32B-70B 性价比极高",
   "非主流架构需回退 PyTorch 后端；跨卡通信调优文档相对 vLLM 略少",
   "https://github.com/InternLM/lmdeploy"),

  new LseCatalogSpec(
   "hf-tgi-v3",
   "HuggingFace TGI (Prefix Caching)",
   LseTrackDatacenter, LseKindSelfHostGpu, "Apache-2.0",
   true, true, "80g",
   MakeLsePricing(LseKindSelfHostGpu, "80g", 1020m, 2.9m, 1.0m, 0.32m, 0.6m, 1.0m, 1.08m, 1.28m, 1, 1, 4, 0m, 0m, 0.5m),
   "",
   "docker run --gpus all -p 8080:80 ghcr.io/huggingface/text-generation-inference:latest --model-id MODEL",
   "Rust 路由层 + 原生 HF Hub 权重直拉，开箱集成结构化 JSON 输出与 Prometheus",
   "高并发吞吐与 MoE 细粒度优化落后于 vLLM/SGLang，超大集群扩展弹性偏弱",
   "https://github.com/huggingface/text-generation-inference"),

  new LseCatalogSpec(
   "nvidia-dynamo-triton",
   "NVIDIA Dynamo / Triton (PD 分离)",
   LseTrackDatacenter, LseKindSelfHostGpu, "Apache-2.0",
   true, true, "80g",
   MakeLsePricing(LseKindSelfHostGpu, "80g", 1640m, 3.0m, 1.0m, 0.44m, 0.64m, 1.0m, 1.12m, 1.48m, 1, 1, 4, 0m, 0m, 0.5m),
   "",
   "dynamo serve graphs.disagg:Frontend --model Qwen/Qwen2.5-72B-Instruct",
   "Prefill/Decode 分离调度 + KV 路由与 NIXL 传输，多节点集群尾延迟最稳",
   "编排链路复杂，需额外维护 NATS/etcd 控制面，小规模单机反而增加运维负担",
   "https://github.com/ai-dynamo/dynamo"),

  new LseCatalogSpec(
   "aphrodite-engine",
   "Aphrodite Engine (Paged + EXL2/GGUF)",
   LseTrackDatacenter, LseKindSelfHostGpu, "AGPL-3.0",
   true, true, "48g",
   MakeLsePricing(LseKindSelfHostGpu, "48g", 920m, 3.0m, 1.0m, 0.32m, 0.6m, 1.0m, 1.22m, 1.22m, 1, 2, 6, 0m, 0m, 0.5m),
   "",
   "aphrodite run Qwen/Qwen2.5-32B-Instruct --quantization fp8 --max-model-len 32768",
   "基于 vLLM 内核扩展 EXL2/GGUF/AQLM 量化与高级采样器，适合角色扮演与多租户",
   "采用 AGPL-3.0 协议且同步上游 vLLM 存在滞后，对外提供 SaaS 需核对许可边界",
   "https://github.com/PygmalionAI/aphrodite-engine"),

  // ===== 2. hybrid_cpu_quant_engines (7 items) =====
  new LseCatalogSpec(
   "llamacpp-server",
   "llama.cpp Server (llama-server)",
   LseTrackHybrid, LseKindSelfHostHybrid, "MIT",
   true, true, "24g",
   MakeLsePricing(LseKindSelfHostHybrid, "24g", 440m, 3.1m, 1.0m, 0.32m, 0.52m, 0.92m, 1.32m, 1.26m, 1, 2, 2, 120m, 0m, 0.5m),
   "llamacpp_atom",
   "llama-server -hf bartowski/Qwen2.5-32B-Instruct-GGUF:Q4_K_M -ngl 99 -np 8 --port 8080",
   "零依赖 C++ 单二进制，GGUF 全量化 + 多槽位并发 + KV 缓存复用，极易部署",
   "高并发连续批处理吞吐不及 vLLM/SGLang，适合中小流量、边缘机房或消费卡池",
   "https://github.com/ggml-org/llama.cpp"),

  new LseCatalogSpec(
   "ktransformers-moe",
   "KTransformers (CPU+GPU MoE 卸载)",
   LseTrackHybrid, LseKindSelfHostHybrid, "Apache-2.0",
   true, true, "24g",
   MakeLsePricing(LseKindSelfHostHybrid, "24g", 410m, 2.4m, 1.0m, 0.62m, 0.55m, 0.95m, 1.35m, 1.18m, 1, 1, 1, 380m, 0m, 0.5m),
   "ktransformers_atom",
   "ktransformers --model_path deepseek-ai/DeepSeek-R1 --gguf_path /models/r1-q4 --cpu_infer 32 --port 10002",
   "AMX/AVX-512 稀疏专家卸载 + 单张 24GB 显存跑 235B/671B MoE，极限压缩显存门槛",
   "高度依赖多通道 DDR5 内存带宽与大内存主机，高并发下 CPU 专家计算易成瓶颈",
   "https://github.com/kvcache-ai/ktransformers"),

  new LseCatalogSpec(
   "exllamav2-v3",
   "ExLlamaV2 / ExLlamaV3 (EXL2/EXL3)",
   LseTrackHybrid, LseKindSelfHostHybrid, "MIT",
   true, true, "24g",
   MakeLsePricing(LseKindSelfHostHybrid, "24g", 580m, 3.2m, 1.0m, 0.28m, 0.58m, 0.95m, 1.38m, 1.24m, 1, 2, 4, 0m, 0m, 0.5m),
   "",
   "python3 tabbyapi/main.py --model-name Qwen2.5-72B-EXL2-4bpw --cache-mode Q4",
   "细粒度 2-6 bpw 混合比特量化，搭配 TabbyAPI 在消费级 24GB 卡上吞吐极猛",
   "强依赖 NVIDIA GPU 且仅支持 EXL2/EXL3 权重格式，新模型需等待社区转换量化",
   "https://github.com/turboderp-org/exllamav2"),

  new LseCatalogSpec(
   "ik-llamacpp",
   "ik_llama.cpp (IQ1/IQ2 MoE 量化)",
   LseTrackHybrid, LseKindSelfHostHybrid, "MIT",
   true, true, "24g",
   MakeLsePricing(LseKindSelfHostHybrid, "24g", 460m, 2.8m, 1.0m, 0.54m, 0.5m, 0.92m, 1.42m, 1.2m, 1, 1, 1, 280m, 0m, 0.5m),
   "",
   "llama-server -m DeepSeek-V3-IQ2_K.gguf -ngl 99 -ot 'exps=CPU' -fa -ctk q8_0 --port 8080",
   "特化 IQ1/IQ2/IQ4 量化核与按层张量卸载，低显存跑满血 MoE 的 CPU+GPU 提速分支",
   "部分自定义量化格式与上游 llama.cpp 不完全互操作，生产前需验证模型精度",
   "https://github.com/ikawrakow/ik_llama.cpp"),

  new LseCatalogSpec(
   "mlc-llm-serve",
   "MLC-LLM Serve (跨平台编译引擎)",
   LseTrackHybrid, LseKindSelfHostHybrid, "Apache-2.0",
   true, true, "24g",
   MakeLsePricing(LseKindSelfHostHybrid, "24g", 540m, 3.1m, 1.0m, 0.26m, 0.58m, 0.98m, 1.26m, 1.22m, 1, 2, 4, 0m, 0m, 0.5m),
   "",
   "mlc_llm serve HF://mlc-ai/Qwen2.5-32B-Instruct-q4f16_1-MLC --host 0.0.0.0 --port 8000",
   "TVM 编译优化，一套模型横跨 CUDA/ROCm/Vulkan/Metal，适合异构卡与非 N 卡集群",
   "需预编译目标硬件库，首次冷启编译耗时较长且小众架构调试门槛偏高",
   "https://github.com/mlc-ai/mlc-llm"),

  new LseCatalogSpec(
   "ollama-concurrent",
   "Ollama Concurrent Server (轻量并发)",
   LseTrackHybrid, LseKindSelfHostHybrid, "MIT",
   true, true, "24g",
   MakeLsePricing(LseKindSelfHostHybrid, "24g", 350m, 3.0m, 1.0m, 0.26m, 0.52m, 0.9m, 1.25m, 1.15m, 1, 2, 2, 90m, 0m, 0.5m),
   "",
   "OLLAMA_NUM_PARALLEL=8 OLLAMA_FLASH_ATTENTION=1 ollama serve",
   "极简模型拉取与多模型自动换入换出，团队内网 5 分钟落地 OpenAI 兼容端点",
   "多并发下显存按槽位线性膨胀，吞吐上限明显低于 vLLM/SGLang，不适合高 QPS",
   "https://github.com/ollama/ollama"),

  new LseCatalogSpec(
   "openvino-model-server",
   "OpenVINO Model Server (CPU/NPU)",
   LseTrackHybrid, LseKindSelfHostHybrid, "Apache-2.0",
   true, true, "24g",
   MakeLsePricing(LseKindSelfHostHybrid, "24g", 300m, 3.3m, 1.0m, 0.2m, 0.52m, 0.9m, 1.28m, 1.12m, 1, 2, 4, 180m, 0m, 0.5m),
   "",
   "docker run -d -p 8000:8000 -v /models:/models openvino/model_server:latest --port 8000",
   "面向 Intel Xeon AMX 与 Arc/NPU 的连续批处理推理服务，免 N 卡政企内网友好",
   "无独立显卡时 70B 以上模型首字延迟偏高，最适合 8B-14B INT4 轻量高频场景",
   "https://github.com/openvinotoolkit/model_server"),

  // ===== 3. managed_dedicated_endpoints (6 items) =====
  new LseCatalogSpec(
   "aws-bedrock-pt",
   "AWS Bedrock Provisioned Throughput",
   LseTrackManaged, LseKindManagedPtu, "Commercial Cloud",
   false, false, "ptu",
   MakeLsePricing(LseKindManagedPtu, "ptu", 950m, 2.4m, 1.0m, 0.35m, 0.85m, 1.0m, 1.0m, 1.15m, 1, 1, 4, 0m, 21.0m, 1.0m),
   "",
   "aws bedrock create-provisioned-model-throughput --model-units 2 --model-id MODEL_ARN",
   "按 Model Unit 预留独占吞吐，含企业 SLA 与 VPC 私有链路，无自运维负担",
   "典型云吞吐刺客：按小时硬锁定 720h/月 承诺，闲时照单全收且低量折算单价极高",
   "https://aws.amazon.com/bedrock/pricing/"),

  new LseCatalogSpec(
   "azure-ai-foundry-ptu",
   "Azure AI Foundry PTU (预置吞吐)",
   LseTrackManaged, LseKindManagedPtu, "Commercial Cloud",
   false, false, "ptu",
   MakeLsePricing(LseKindManagedPtu, "ptu", 1080m, 2.5m, 1.0m, 0.38m, 0.85m, 1.0m, 1.0m, 1.2m, 1, 1, 4, 0m, 16.0m, 1.0m),
   "",
   "az cognitiveservices account deployment create --sku-name ProvisionedManaged --sku-capacity 100",
   "按 PTU 配额包月锁定延迟与 TPM 上限，企业合规审计与 Entra ID 原生打通",
   "起购配额门槛高且闲时吞吐不可转存，吞吐利用率低于 50% 时等效 Token 成本翻倍",
   "https://azure.microsoft.com/en-us/pricing/details/cognitive-services/openai-service/"),

  new LseCatalogSpec(
   "together-dedicated",
   "Together Dedicated Endpoints",
   LseTrackManaged, LseKindManagedGpu, "Commercial Cloud",
   false, true, "cloud_h100",
   MakeLsePricing(LseKindManagedGpu, "cloud_h100", 1420m, 3.1m, 1.0m, 0.4m, 0.65m, 1.0m, 1.1m, 1.35m, 1, 1, 4, 0m, 4.25m, 0.75m),
   "",
   "together endpoints create --model meta-llama/Llama-3.3-70B-Instruct --hardware 2x_nvidia_h100_80gb",
   "托管专属 H100/B200 端点按卡时计费，免 Token 加价且自动伸缩与权重热加载",
   "单卡小时价约为裸算力云按需底价的 3-5 倍，长期满载不如自建 vLLM/SGLang 划算",
   "https://www.together.ai/pricing"),

  new LseCatalogSpec(
   "fireworks-dedicated",
   "Fireworks Dedicated Deployments",
   LseTrackManaged, LseKindManagedGpu, "Commercial Cloud",
   false, true, "cloud_h100",
   MakeLsePricing(LseKindManagedGpu, "cloud_h100", 1560m, 3.2m, 1.0m, 0.42m, 0.66m, 1.0m, 1.12m, 1.42m, 1, 1, 4, 0m, 3.99m, 0.75m),
   "",
   "firectl create deployment accounts/fireworks/models/llama-v3p3-70b-instruct --accelerator-type NVIDIA_H100_80GB",
   "FireAttention 专有推理内核 + FP8/投机解码，托管独享 GPU 阵营里吞吐性价比靠前",
   "需按活跃 GPU 小时持续付费，跨区多活与自定义内核插件受限于平台白名单",
   "https://fireworks.ai/pricing"),

  new LseCatalogSpec(
   "baseten-dedicated-gpu",
   "Baseten Dedicated GPU (Truss/TRT)",
   LseTrackManaged, LseKindManagedGpu, "Commercial Cloud",
   false, true, "cloud_h100",
   MakeLsePricing(LseKindManagedGpu, "cloud_h100", 1380m, 3.0m, 1.0m, 0.38m, 0.64m, 1.0m, 1.1m, 1.32m, 1, 1, 4, 0m, 4.95m, 0.75m),
   "",
   "truss push --publish --environment production",
   "集成 TensorRT-LLM 与多云 GPU 弹性扩缩，支持自定义 Python 前后处理管线",
   "包含平台托管溢价与常驻最低副本费，大流量 24x7 常驻账单显著高于裸卡自建",
   "https://www.baseten.co/pricing/"),

  new LseCatalogSpec(
   "replicate-deployments",
   "Replicate Deployments (常驻独享)",
   LseTrackManaged, LseKindManagedGpu, "Commercial Cloud",
   false, true, "cloud_h100",
   MakeLsePricing(LseKindManagedGpu, "cloud_h100", 1120m, 2.9m, 1.0m, 0.34m, 0.62m, 1.0m, 1.08m, 1.18m, 1, 1, 4, 0m, 5.49m, 0.75m),
   "",
   "cog push r8.im/ORG/MODEL && replicate deployments update ORG/MODEL --min-instances 1",
   "Cog 打包一键托管独享实例，支持缩容到 0 或保持常驻副本应对突发流量",
   "GPU 秒级单价溢价明显且并发批处理效率弱于专用推理集群，高频文本推理偏贵",
   "https://replicate.com/pricing")
 };

 internal static decimal ClampLseUsdCny(decimal rawRate) {
  if (rawRate <= 0m) return LseFallbackUsdCny;
  if (rawRate < LseMinUsdCny) return LseMinUsdCny;
  if (rawRate > LseMaxUsdCny) return LseMaxUsdCny;
  return LseRoundClean(rawRate, 4);
 }

 static decimal LseRoundClean(decimal value, int decimals) {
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

 static string LseCleanText(string raw, int maxLen) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  string s;
  try {
   s = lseControlCharRegex.Replace(raw, " ").Trim();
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

 static bool LseTryParseDecimal(object raw, out decimal value) {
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

 static string LseGetDictString(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return "";
  return Convert.ToString(obj, CultureInfo.InvariantCulture) ?? "";
 }

 internal static string LseSanitizeHttpsUrl(string rawUrl) {
  if (string.IsNullOrWhiteSpace(rawUrl)) return "";
  Uri parsed;
  if (Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out parsed) && IsSafeHttpsUri(parsed)) {
   return parsed.AbsoluteUri;
  }
  return "";
 }

 static string LseNormalizeIsoTimestamp(string raw) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  DateTimeOffset dt;
  if (DateTimeOffset.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt)) {
   return dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  }
  return LseCleanText(raw, 24);
 }

 static bool LseTryReadUsdCnyFromFxFile(string path, out decimal rate) {
  rate = 0m;
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
  try {
   string raw = ReadTextReadOnlyShared(path);
   if (!IsLikelyValidJson(raw)) return false;
   var root = Codec().DeserializeObject(raw) as Dictionary<string, object>;
   if (root == null) return false;

   object topObj;
   decimal parsed;
   if ((root.TryGetValue("fx_usd_cny", out topObj) || root.TryGetValue("usd_cny", out topObj))
    && LseTryParseDecimal(topObj, out parsed)
    && parsed >= LseMinUsdCny && parsed <= LseMaxUsdCny) {
    rate = LseRoundClean(parsed, 4);
    return true;
   }

   object curObj;
   if (root.TryGetValue("currencies", out curObj)) {
    var list = curObj as IList;
    if (list != null) {
     for (int i = 0; i < list.Count; i++) {
      var cur = list[i] as Dictionary<string, object>;
      if (cur == null) continue;
      if (!string.Equals(LseGetDictString(cur, "code").Trim(), "USD", StringComparison.OrdinalIgnoreCase)) continue;
      object cnyObj;
      if (cur.TryGetValue("cny_per_unit", out cnyObj) && LseTryParseDecimal(cnyObj, out parsed)
       && parsed >= LseMinUsdCny && parsed <= LseMaxUsdCny) {
       rate = LseRoundClean(parsed, 4);
       return true;
      }
      object upcObj;
      decimal upc;
      if (cur.TryGetValue("units_per_cny", out upcObj) && LseTryParseDecimal(upcObj, out upc) && upc > 0.05m) {
       decimal inv = 1m / upc;
       if (inv >= LseMinUsdCny && inv <= LseMaxUsdCny) {
        rate = LseRoundClean(inv, 4);
        return true;
       }
      }
     }
    }
   }
  } catch (Exception) { }
  return false;
 }

 static bool LseTryReadUsdCnyFromHead(string path, out decimal rate) {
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
    var m = lseUsdCnyHeadRegex.Match(head);
    decimal parsed;
    if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)
     && parsed >= LseMinUsdCny && parsed <= LseMaxUsdCny) {
     rate = LseRoundClean(parsed, 4);
     return true;
    }
   } catch (RegexMatchTimeoutException) { }
  } catch (Exception) { }
  return false;
 }

 // Cross-read chain: live-fx-payment.json -> live-sms-prices.json -> live-model-radar.json -> 6.6886 fallback
 internal static decimal ReadLlmServingUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return LseFallbackUsdCny;
  decimal rate;
  if (LseTryReadUsdCnyFromFxFile(Path.Combine(cacheDir, "live-fx-payment.json"), out rate)) return rate;
  if (LseTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-sms-prices.json"), out rate)) return rate;
  if (LseTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-model-radar.json"), out rate)) return rate;
  return LseFallbackUsdCny;
 }

 // Reads 24GB / 48GB / 80GB hourly CNY on-demand floors from live-gpu-prices.json (read-only).
 internal static LseGpuBench ParseLseGpuBenchmarks(string gpuRaw) {
  var res = new LseGpuBench {
   Gpu24GCnyHr = LseFallbackGpu24GCnyHr,
   Gpu24GLabel = "24GB GPU 按需底价",
   Gpu48GCnyHr = LseFallbackGpu48GCnyHr,
   Gpu48GLabel = "48GB GPU 按需底价",
   Gpu80GCnyHr = LseFallbackGpu80GCnyHr,
   Gpu80GLabel = "80GB GPU 按需底价"
  };

  if (string.IsNullOrWhiteSpace(gpuRaw) || !IsLikelyValidJson(gpuRaw)) return res;

  try {
   var root = Codec().DeserializeObject(gpuRaw) as Dictionary<string, object>;
   if (root == null) return res;

   decimal best24 = decimal.MaxValue, best48 = decimal.MaxValue, best80 = decimal.MaxValue;
   string lbl24 = "", lbl48 = "", lbl80 = "";

   object sumObj;
   if (root.TryGetValue("summary_by_gpu", out sumObj)) {
    var list = sumObj as IList;
    if (list != null) {
     for (int i = 0; i < list.Count; i++) {
      var row = list[i] as Dictionary<string, object>;
      if (row == null) continue;
      object vObj, odObj, spObj;
      decimal vram, odHr = 0m, spHr = 0m;
      if (!row.TryGetValue("vram_gb", out vObj) || !LseTryParseDecimal(vObj, out vram) || vram <= 0m) continue;
      if (row.TryGetValue("best_ondemand_cny_hr", out odObj)) LseTryParseDecimal(odObj, out odHr);
      if (row.TryGetValue("best_spot_cny_hr", out spObj)) LseTryParseDecimal(spObj, out spHr);
      decimal cnyHr = odHr > 0.1m ? odHr : (spHr > 0.1m ? spHr : 0m);
      if (cnyHr <= 0.1m) continue;

      string gpuName = LseCleanText(LseGetDictString(row, "gpu"), 24);
      string prov = LseCleanText(LseGetDictString(row, "best_provider"), 18);
      string fullLabel = string.IsNullOrEmpty(prov) ? gpuName : (gpuName + " · " + prov);

      if (vram >= 20m && vram <= 32m && cnyHr < best24) {
       best24 = cnyHr;
       lbl24 = fullLabel;
      } else if (vram >= 40m && vram <= 56m && cnyHr < best48) {
       best48 = cnyHr;
       lbl48 = fullLabel;
      } else if (vram >= 76m && vram <= 96m && cnyHr < best80) {
       best80 = cnyHr;
       lbl80 = fullLabel;
      }
     }
    }
   }

   if (best24 < decimal.MaxValue) {
    res.Gpu24GCnyHr = LseRoundClean(best24, 2);
    res.Gpu24GLabel = LseCleanText(lbl24, 40);
   }
   if (best48 < decimal.MaxValue) {
    res.Gpu48GCnyHr = LseRoundClean(best48, 2);
    res.Gpu48GLabel = LseCleanText(lbl48, 40);
   }
   if (best80 < decimal.MaxValue) {
    res.Gpu80GCnyHr = LseRoundClean(best80, 2);
    res.Gpu80GLabel = LseCleanText(lbl80, 40);
   }
  } catch (Exception) { }

  return res;
 }

 // Reads commercial API $/1M output token benchmarks per model tier from live-model-radar.json (read-only).
 internal static LseApiBench ParseLseApiBenchmarks(string modelRadarRaw, decimal usdCny) {
  decimal safeFx = ClampLseUsdCny(usdCny);
  var res = new LseApiBench {
   Api8bUsd1M = LseFallbackApi8bOutUsd1M,
   Api8bCny1M = LseRoundClean(LseFallbackApi8bOutUsd1M * safeFx, 2),
   Api8bLabel = "8B-14B 商业 API 输出均价",
   Api70bUsd1M = LseFallbackApi70bOutUsd1M,
   Api70bCny1M = LseRoundClean(LseFallbackApi70bOutUsd1M * safeFx, 2),
   Api70bLabel = "Llama 3.3 70B 商业 API 输出价",
   ApiMoeUsd1M = LseFallbackApiMoeOutUsd1M,
   ApiMoeCny1M = LseRoundClean(LseFallbackApiMoeOutUsd1M * safeFx, 2),
   ApiMoeLabel = "旗舰 MoE 商业 API 输出价"
  };

  if (string.IsNullOrWhiteSpace(modelRadarRaw) || !IsLikelyValidJson(modelRadarRaw)) return res;

  try {
   var root = Codec().DeserializeObject(modelRadarRaw) as Dictionary<string, object>;
   if (root == null) return res;
   object modelsObj;
   if (!root.TryGetValue("models", out modelsObj)) return res;
   var list = modelsObj as IList;
   if (list == null || list.Count == 0) return res;

   decimal pick8b = 0m, pick70b = 0m, pickMoe = 0m;
   string lbl8b = "", lbl70b = "", lblMoe = "";

   for (int i = 0; i < list.Count; i++) {
    var row = list[i] as Dictionary<string, object>;
    if (row == null) continue;
    object outObj;
    decimal outUsd;
    if (!row.TryGetValue("output_usd_1m", out outObj) || !LseTryParseDecimal(outObj, out outUsd) || outUsd <= 0.01m || outUsd > 100m) continue;
    string id = LseGetDictString(row, "id").Trim().ToLowerInvariant();
    string name = LseCleanText(LseGetDictString(row, "name"), 36);

    if (pick8b == 0m && (id.Contains("ministral-14b") || id.Contains("ministral-8b") || id.Contains("qwen3.5-9b") || id.Contains("nova-lite"))) {
     pick8b = outUsd;
     lbl8b = name;
    }
    if (pick70b == 0m && (id.Contains("llama-3.3-70b") || id.Contains("deepseek-chat") || id.Contains("llama-4-maverick"))) {
     pick70b = outUsd;
     lbl70b = name;
    }
    if (pickMoe == 0m && (id.Contains("deepseek-v4-pro") || id.Contains("qwen3.8-max") || id.Contains("qwen4-max") || id.Contains("deepseek-r1"))) {
     pickMoe = outUsd;
     lblMoe = name;
    }
   }

   if (pick8b > 0m) {
    res.Api8bUsd1M = LseRoundClean(pick8b, 4);
    res.Api8bCny1M = LseRoundClean(pick8b * safeFx, 2);
    res.Api8bLabel = LseCleanText(lbl8b, 38);
   }
   if (pick70b > 0m) {
    res.Api70bUsd1M = LseRoundClean(pick70b, 4);
    res.Api70bCny1M = LseRoundClean(pick70b * safeFx, 2);
    res.Api70bLabel = LseCleanText(lbl70b, 38);
   }
   if (pickMoe > 0m) {
    res.ApiMoeUsd1M = LseRoundClean(pickMoe, 4);
    res.ApiMoeCny1M = LseRoundClean(pickMoe * safeFx, 2);
    res.ApiMoeLabel = LseCleanText(lblMoe, 38);
   }
  } catch (Exception) { }

  return res;
 }

 internal static string NormalizeLseModelTier(string tier) {
  if (string.Equals(tier, "8b_14b", StringComparison.OrdinalIgnoreCase)) return "8b_14b";
  if (string.Equals(tier, "235b_671b_moe", StringComparison.OrdinalIgnoreCase)) return "235b_671b_moe";
  return LseBaselineModelTier;
 }

 internal static string NormalizeLseQuantMode(string quant) {
  if (string.Equals(quant, "bf16", StringComparison.OrdinalIgnoreCase)) return "bf16";
  if (string.Equals(quant, "int4_gguf", StringComparison.OrdinalIgnoreCase)) return "int4_gguf";
  return LseBaselineQuantMode;
 }

 internal static string NormalizeLseWorkloadSla(string sla) {
  if (string.Equals(sla, "batch_offline", StringComparison.OrdinalIgnoreCase)) return "batch_offline";
  if (string.Equals(sla, "prefix_heavy_agent", StringComparison.OrdinalIgnoreCase)) return "prefix_heavy_agent";
  return LseBaselineWorkloadSla;
 }

 // 4D TCO & CNY/1M output token model: daily_out_m x model_tier x quant_mode x workload_sla.
 // Uses identical rounding and epsilon-guarded ceiling so C# and JS match within 0.000 across all 2,160 states.
 internal static LseCostResult ComputeLlmServingCost(
  LsePricingParams p,
  int dailyOutM,
  string modelTier,
  string quantMode,
  string workloadSla,
  decimal fxUsdCny,
  decimal gpu24gCnyHr,
  decimal gpu48gCnyHr,
  decimal gpu80gCnyHr) {
  if (p == null) {
   return new LseCostResult { RequiredUnits = 0, EffectiveTpsPerUnit = 0m, MonthlyCny = 0m, CnyPer1MOut = 0m, BillableHours = 720m };
  }

  decimal safeFx = ClampLseUsdCny(fxUsdCny);
  int safeDailyM = dailyOutM < 1 ? 1 : dailyOutM;
  string tier = NormalizeLseModelTier(modelTier);
  string quant = NormalizeLseQuantMode(quantMode);
  string sla = NormalizeLseWorkloadSla(workloadSla);

  decimal safe24 = gpu24gCnyHr > 0m ? gpu24gCnyHr : LseFallbackGpu24GCnyHr;
  decimal safe48 = gpu48gCnyHr > 0m ? gpu48gCnyHr : LseFallbackGpu48GCnyHr;
  decimal safe80 = gpu80gCnyHr > 0m ? gpu80gCnyHr : LseFallbackGpu80GCnyHr;

  decimal tierMult = string.Equals(tier, "8b_14b", StringComparison.Ordinal)
   ? (p.tier_mult_8b > 0m ? p.tier_mult_8b : 3.0m)
   : (string.Equals(tier, "235b_671b_moe", StringComparison.Ordinal)
    ? (p.tier_mult_moe > 0m ? p.tier_mult_moe : 0.35m)
    : (p.tier_mult_70b > 0m ? p.tier_mult_70b : 1.0m));

  decimal quantMult = string.Equals(quant, "bf16", StringComparison.Ordinal)
   ? (p.quant_mult_bf16 > 0m ? p.quant_mult_bf16 : 0.62m)
   : (string.Equals(quant, "int4_gguf", StringComparison.Ordinal)
    ? (p.quant_mult_int4 > 0m ? p.quant_mult_int4 : 1.15m)
    : (p.quant_mult_fp8 > 0m ? p.quant_mult_fp8 : 1.0m));

  decimal slaTpsMult = string.Equals(sla, "batch_offline", StringComparison.Ordinal)
   ? 1.35m
   : (string.Equals(sla, "prefix_heavy_agent", StringComparison.Ordinal)
    ? (p.prefix_cache_mult > 0m ? p.prefix_cache_mult : 1.2m)
    : 1.0m);

  decimal peakFactor = string.Equals(sla, "batch_offline", StringComparison.Ordinal)
   ? 1.05m
   : (string.Equals(sla, "prefix_heavy_agent", StringComparison.Ordinal) ? 1.45m : 1.6m);

  decimal baseTps = p.base_tps_per_unit > 0m ? p.base_tps_per_unit : 500m;
  decimal effTps = LseRoundClean(baseTps * tierMult * quantMult * slaTpsMult, 2);
  if (effTps < 1m) effTps = 1m;

  int baseMinUnits = string.Equals(tier, "8b_14b", StringComparison.Ordinal)
   ? (p.min_units_8b > 0 ? p.min_units_8b : 1)
   : (string.Equals(tier, "235b_671b_moe", StringComparison.Ordinal)
    ? (p.min_units_moe > 0 ? p.min_units_moe : 4)
    : (p.min_units_70b > 0 ? p.min_units_70b : 1));

  // BF16 doubles VRAM footprint for 70B/MoE; INT4 halves VRAM floor for multi-GPU MoE.
  int minUnits = baseMinUnits;
  if (string.Equals(quant, "bf16", StringComparison.Ordinal) && !string.Equals(tier, "8b_14b", StringComparison.Ordinal)) {
   minUnits = baseMinUnits * 2;
  } else if (string.Equals(quant, "int4_gguf", StringComparison.Ordinal) && string.Equals(tier, "235b_671b_moe", StringComparison.Ordinal) && baseMinUnits >= 2) {
   minUnits = (baseMinUnits + 1) / 2;
  }
  if (minUnits < 1) minUnits = 1;

  // Required peak output tokens/s = (dailyOutM * 1,000,000 / 86,400) * peakFactor
  decimal peakReqTps = ((decimal)safeDailyM * 1000000m * peakFactor) / 86400m;
  decimal rawUnits = peakReqTps / effTps;
  int neededByTps = (int)Math.Ceiling(Math.Round(rawUnits, 6, MidpointRounding.AwayFromZero) - 0.000001m);
  if (neededByTps < 1) neededByTps = 1;
  int reqUnits = neededByTps > minUnits ? neededByTps : minUnits;

  decimal batchFactor = p.batch_hours_factor > 0m ? p.batch_hours_factor : 0.5m;
  decimal billableHours = string.Equals(sla, "batch_offline", StringComparison.Ordinal)
   ? LseRoundClean(720m * batchFactor, 2)
   : 720m;

  string kind = string.IsNullOrEmpty(p.kind) ? LseKindSelfHostGpu : p.kind;
  decimal hourlyUnitCny;
  if (kind.StartsWith("managed", StringComparison.Ordinal)) {
   hourlyUnitCny = p.unit_usd_hr * safeFx;
  } else {
   string gTier = (p.gpu_tier ?? "80g").ToLowerInvariant();
   hourlyUnitCny = string.Equals(gTier, "24g", StringComparison.Ordinal)
    ? safe24
    : (string.Equals(gTier, "48g", StringComparison.Ordinal) ? safe48 : safe80);
  }

  decimal ramOverhead = p.host_ram_cny_mo > 0m
   ? (string.Equals(tier, "235b_671b_moe", StringComparison.Ordinal) ? p.host_ram_cny_mo : (string.Equals(tier, "32b_70b", StringComparison.Ordinal) ? LseRoundClean(p.host_ram_cny_mo * 0.5m, 2) : LseRoundClean(p.host_ram_cny_mo * 0.25m, 2)))
   : 0m;

  decimal monthlyCny = LseRoundClean(((decimal)reqUnits * hourlyUnitCny * billableHours) + ramOverhead, 2);
  decimal monthlyOutM = (decimal)safeDailyM * 30m;
  decimal cnyPer1MOut = monthlyOutM > 0m ? LseRoundClean(monthlyCny / monthlyOutM, 2) : 0m;

  return new LseCostResult {
   RequiredUnits = reqUnits,
   EffectiveTpsPerUnit = effTps,
   MonthlyCny = monthlyCny,
   CnyPer1MOut = cnyPer1MOut,
   BillableHours = billableHours
  };
 }

 internal static bool LseIsRollingTag(string tag) {
  if (string.IsNullOrWhiteSpace(tag)) return true;
  try {
   return lseRollingTagRegex.IsMatch(tag.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 internal static bool LseIsPrereleaseTag(string value) {
  if (string.IsNullOrWhiteSpace(value)) return false;
  string cleaned = value.Trim();
  try {
   if (lseBuildTagRegex.IsMatch(cleaned)) return false;
  } catch (RegexMatchTimeoutException) { }
  try {
   cleaned = lseReleasedSuffixRegex.Replace(cleaned, "");
  } catch (RegexMatchTimeoutException) { }
  if (LseIsRollingTag(cleaned)) return true;
  try {
   if (lseSubComponentTagRegex.IsMatch(cleaned)) return true;
  } catch (RegexMatchTimeoutException) { }
  try {
   return lsePrereleaseTagRegex.IsMatch(cleaned);
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static string LseExtractRawTag(string releaseUrl, string entryId) {
  if (!string.IsNullOrEmpty(releaseUrl)) {
   try {
    var m = lseReleaseTagUrlRegex.Match(releaseUrl);
    if (m.Success) {
     string rawTag = m.Groups[1].Value;
     try { rawTag = Uri.UnescapeDataString(rawTag); } catch (Exception) { }
     return LseCleanText(rawTag.Trim('/'), 64);
    }
   } catch (RegexMatchTimeoutException) { }
  }
  if (!string.IsNullOrEmpty(entryId)) {
   try {
    var m = lseAtomIdTagRegex.Match(entryId);
    if (m.Success) {
     return LseCleanText(m.Groups[1].Value.Trim('/'), 64);
    }
   } catch (RegexMatchTimeoutException) { }
  }
  return "";
 }

 static string LseNormalizeReleaseTag(string rawTag) {
  string cleaned = LseCleanText(rawTag, 48);
  if (string.IsNullOrEmpty(cleaned)) return "";
  try {
   if (lseBuildTagRegex.IsMatch(cleaned)) return cleaned.ToLowerInvariant();
  } catch (RegexMatchTimeoutException) { }
  try {
   cleaned = lseReleasedSuffixRegex.Replace(cleaned, "");
  } catch (RegexMatchTimeoutException) { }
  try {
   var m = lseSemverExtractRegex.Match(cleaned);
   if (m.Success) {
    return "v" + m.Groups[1].Value;
   }
  } catch (RegexMatchTimeoutException) { }
  return LseCleanText(cleaned, 36);
 }

 static string LseExtractReleaseVersion(string releaseUrl, string entryId, string entryTitle) {
  string rawTag = LseExtractRawTag(releaseUrl, entryId);
  if (!string.IsNullOrEmpty(rawTag)) {
   string norm = LseNormalizeReleaseTag(rawTag);
   if (!string.IsNullOrEmpty(norm)) return norm;
  }
  return LseNormalizeReleaseTag(entryTitle);
 }

 // Streaming Atom parser: DTD prohibited, resolver null, <content> skipped, prerelease/rolling skipped, 6-entry early-stop.
 // Throws XmlException on malformed or DTD-bearing input so callers treat the source as failed.
 internal static LseAtomReleaseInfo ParseLlmServingReleaseAtom(string xmlRaw, string fallbackRepo) {
  var result = new LseAtomReleaseInfo { Ok = false, Version = "", ReleasedAt = "", ReleaseUrl = "" };
  if (string.IsNullOrWhiteSpace(xmlRaw)) return result;

  try {
   var settings = new XmlReaderSettings {
    DtdProcessing = DtdProcessing.Prohibit,
    XmlResolver = null,
    MaxCharactersInDocument = 4000000,
    IgnoreComments = true,
    IgnoreWhitespace = true
   };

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

      string safeLink = LseSanitizeHttpsUrl(linkHref);
      if (string.IsNullOrEmpty(safeLink) && !string.IsNullOrEmpty(fallbackRepo)) {
       safeLink = LseSanitizeHttpsUrl("https://github.com/" + fallbackRepo + "/releases");
      }
      string rawTag = LseExtractRawTag(safeLink, entryId);
      string version = LseExtractReleaseVersion(safeLink, entryId, title);
      string normDate = LseNormalizeIsoTimestamp(updated);

      if (!string.IsNullOrEmpty(version)) {
       bool isRolling = LseIsRollingTag(version) || (!string.IsNullOrEmpty(rawTag) && LseIsRollingTag(rawTag));
       bool isPrerelease = LseIsPrereleaseTag(version) || LseIsPrereleaseTag(rawTag) || LseIsPrereleaseTag(title);
       if (!isRolling && !isPrerelease) {
        return new LseAtomReleaseInfo {
         Ok = true,
         Version = version,
         ReleasedAt = normDate,
         ReleaseUrl = safeLink
        };
       }
      }

      if (entriesSeen >= LseMaxAtomEntries) break;
     }
    }
   }
  } catch (XmlException) {
   throw;
  } catch (Exception) { }

  return result;
 }

 internal static bool IsValidRecentLseSnapshot(string existingRaw, DateTime utcNow) {
  if (string.IsNullOrWhiteSpace(existingRaw) || !IsLikelyValidJson(existingRaw)) return false;
  try {
   var root = Codec().DeserializeObject(existingRaw) as Dictionary<string, object>;
   if (root == null) return false;
   object itemsObj;
   if (!root.TryGetValue("items", out itemsObj)) return false;
   var list = itemsObj as IList;
   if (list == null || list.Count < 20) return false;
   string upd = LseGetDictString(root, "updated_at");
   DateTimeOffset dt;
   if (!string.IsNullOrWhiteSpace(upd)
    && DateTimeOffset.TryParse(upd, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt)) {
    TimeSpan age = utcNow - dt.UtcDateTime;
    return age >= TimeSpan.FromMinutes(-15) && age <= TimeSpan.FromHours(24);
   }
   return true;
  } catch (Exception) {
   return false;
  }
 }

 static LsePriorCache ParseExistingLlmServing(string existingRaw) {
  var prior = new LsePriorCache {
   Sources = new Dictionary<string, LseAtomReleaseInfo>(8, StringComparer.OrdinalIgnoreCase),
   Items = new Dictionary<string, LsePriorItem>(24, StringComparer.OrdinalIgnoreCase)
  };
  if (string.IsNullOrWhiteSpace(existingRaw) || !IsLikelyValidJson(existingRaw)) return prior;

  try {
   var root = Codec().DeserializeObject(existingRaw) as Dictionary<string, object>;
   if (root == null) return prior;

   object srcObj;
   if (root.TryGetValue("sources", out srcObj)) {
    var srcDict = srcObj as Dictionary<string, object>;
    if (srcDict != null) {
     string[] keys = new string[] {
      "vllm_atom", "sglang_atom", "llamacpp_atom", "lmdeploy_atom", "ktransformers_atom"
     };
     for (int i = 0; i < keys.Length; i++) {
      object sVal;
      if (!srcDict.TryGetValue(keys[i], out sVal)) continue;
      var sd = sVal as Dictionary<string, object>;
      if (sd == null) continue;
      string ver = LseCleanText(LseGetDictString(sd, "version"), 36);
      string relAt = LseNormalizeIsoTimestamp(LseGetDictString(sd, "released_at"));
      string sUrl = LseSanitizeHttpsUrl(LseGetDictString(sd, "url"));
      if (!string.IsNullOrEmpty(ver)) {
       prior.Sources[keys[i]] = new LseAtomReleaseInfo {
        Ok = false,
        Version = ver,
        ReleasedAt = relAt,
        ReleaseUrl = sUrl
       };
      }
     }
    }
   }

   object itemsObj;
   if (root.TryGetValue("items", out itemsObj)) {
    var list = itemsObj as IList;
    if (list != null) {
     for (int i = 0; i < list.Count; i++) {
      var row = list[i] as Dictionary<string, object>;
      if (row == null) continue;
      string id = LseCleanText(LseGetDictString(row, "id"), 48);
      if (string.IsNullOrEmpty(id)) continue;
      prior.Items[id] = new LsePriorItem {
       LatestVersion = LseCleanText(LseGetDictString(row, "latest_version"), 36),
       ReleasedAt = LseNormalizeIsoTimestamp(LseGetDictString(row, "released_at"))
      };
     }
    }
   }
  } catch (Exception) {
   prior.Sources.Clear();
   prior.Items.Clear();
  }

  return prior;
 }

 static LseSourceStatus BuildLseSourceStatus(
  string key,
  string labelPrefix,
  string defaultUrl,
  Dictionary<string, LseAtomReleaseInfo> liveAtoms,
  LsePriorCache prior) {
  LseAtomReleaseInfo live = null;
  if (liveAtoms != null) liveAtoms.TryGetValue(key, out live);
  bool ok = live != null && live.Ok && !string.IsNullOrEmpty(live.Version);

  LseAtomReleaseInfo prev = null;
  if (prior != null && prior.Sources != null) prior.Sources.TryGetValue(key, out prev);

  string ver = ok ? LseCleanText(live.Version, 36) : (prev != null ? LseCleanText(prev.Version, 36) : "");
  string relAt = ok ? LseNormalizeIsoTimestamp(live.ReleasedAt) : (prev != null ? LseNormalizeIsoTimestamp(prev.ReleasedAt) : "");
  string sUrl = ok ? LseSanitizeHttpsUrl(live.ReleaseUrl) : (prev != null ? LseSanitizeHttpsUrl(prev.ReleaseUrl) : "");
  if (string.IsNullOrEmpty(sUrl)) sUrl = defaultUrl;

  string detail = ok
   ? (labelPrefix + " " + ver)
   : (!string.IsNullOrEmpty(ver) ? ("Cached " + ver) : "");

  return new LseSourceStatus {
   ok = ok,
   detail = LseCleanText(detail, 48),
   version = ver,
   released_at = relAt,
   count = ok ? 1 : 0,
   url = sUrl
  };
 }

 static bool LseResolveAtomVersion(
  string sourceKey,
  Dictionary<string, LseAtomReleaseInfo> liveAtoms,
  LsePriorCache prior,
  out string version,
  out string releasedAt) {
  version = "";
  releasedAt = "";
  if (string.IsNullOrEmpty(sourceKey)) return false;

  LseAtomReleaseInfo liveRel = null;
  if (liveAtoms != null) liveAtoms.TryGetValue(sourceKey, out liveRel);
  if (liveRel != null && liveRel.Ok && !string.IsNullOrEmpty(liveRel.Version)) {
   version = LseCleanText(liveRel.Version, 36);
   releasedAt = LseNormalizeIsoTimestamp(liveRel.ReleasedAt);
   return true;
  }

  LseAtomReleaseInfo prevSrc = null;
  if (prior != null && prior.Sources != null && prior.Sources.TryGetValue(sourceKey, out prevSrc) && !string.IsNullOrEmpty(prevSrc.Version)) {
   version = LseCleanText(prevSrc.Version, 36);
   releasedAt = LseNormalizeIsoTimestamp(prevSrc.ReleasedAt);
  }
  return false;
 }

 internal static string BuildLlmServingEnginesRadarJson(
  Dictionary<string, LseAtomReleaseInfo> liveAtoms,
  string gpuPricesRaw,
  string modelRadarRaw,
  string existingCacheRaw,
  decimal usdCny) {
  var prior = ParseExistingLlmServing(existingCacheRaw);
  decimal safeFx = ClampLseUsdCny(usdCny);

  var srcVllm = BuildLseSourceStatus("vllm_atom", "vLLM", "https://github.com/vllm-project/vllm/releases", liveAtoms, prior);
  var srcSglang = BuildLseSourceStatus("sglang_atom", "SGLang", "https://github.com/sgl-project/sglang/releases", liveAtoms, prior);
  var srcLlamaCpp = BuildLseSourceStatus("llamacpp_atom", "llama.cpp", "https://github.com/ggml-org/llama.cpp/releases", liveAtoms, prior);
  var srcLmdeploy = BuildLseSourceStatus("lmdeploy_atom", "LMDeploy", "https://github.com/InternLM/lmdeploy/releases", liveAtoms, prior);
  var srcKtrans = BuildLseSourceStatus("ktransformers_atom", "KTransformers", "https://github.com/kvcache-ai/ktransformers/releases", liveAtoms, prior);

  int liveFeedsOk = (srcVllm.ok ? 1 : 0)
   + (srcSglang.ok ? 1 : 0)
   + (srcLlamaCpp.ok ? 1 : 0)
   + (srcLmdeploy.ok ? 1 : 0)
   + (srcKtrans.ok ? 1 : 0);

  // All-5 failure guard: keep prior cache intact when all live Atom sources fail.
  if (liveFeedsOk == 0 && IsValidRecentLseSnapshot(existingCacheRaw, DateTime.UtcNow)) {
   return null;
  }
  if (liveFeedsOk == 0 && !string.IsNullOrWhiteSpace(existingCacheRaw) && prior.Items.Count >= 20) {
   return null;
  }
  if (liveFeedsOk == 0 && string.IsNullOrWhiteSpace(existingCacheRaw)) {
   return null;
  }

  var gpuBench = ParseLseGpuBenchmarks(gpuPricesRaw);
  var apiBench = ParseLseApiBenchmarks(modelRadarRaw, safeFx);

  var baseCosts = new LseCostResult[lseCatalog.Length];
  decimal assassinPeakCny = 0m;
  string assassinPeakLabel = "";
  decimal bestSelfhostCny = decimal.MaxValue;
  decimal bestSelfhostPer1M = decimal.MaxValue;

  for (int i = 0; i < lseCatalog.Length; i++) {
   var spec = lseCatalog[i];
   var cost = ComputeLlmServingCost(
    spec.Pricing,
    LseBaselineDailyOutM, LseBaselineModelTier, LseBaselineQuantMode, LseBaselineWorkloadSla,
    safeFx, gpuBench.Gpu24GCnyHr, gpuBench.Gpu48GCnyHr, gpuBench.Gpu80GCnyHr);
   baseCosts[i] = cost;
   if (!spec.SelfhostCapable && cost.MonthlyCny > assassinPeakCny) {
    assassinPeakCny = cost.MonthlyCny;
    assassinPeakLabel = spec.Name;
   }
   if (spec.SelfhostCapable && cost.MonthlyCny < bestSelfhostCny) {
    bestSelfhostCny = cost.MonthlyCny;
    bestSelfhostPer1M = cost.CnyPer1MOut;
   }
  }
  if (bestSelfhostCny == decimal.MaxValue) {
   bestSelfhostCny = 0m;
   bestSelfhostPer1M = 0m;
  }

  var items = new List<LseCatalogItem>(lseCatalog.Length);
  int dcCnt = 0;
  int hybCnt = 0;
  int mgdCnt = 0;
  int selfhostCnt = 0;
  int zeroMarkupCnt = 0;
  decimal maxSavedCny = 0m;

  for (int i = 0; i < lseCatalog.Length; i++) {
   var spec = lseCatalog[i];
   string safeUrl = LseSanitizeHttpsUrl(spec.Url);
   if (string.IsNullOrEmpty(safeUrl)) continue;

   LsePriorItem priorItem = null;
   prior.Items.TryGetValue(spec.Id, out priorItem);

   string latestVer = "";
   string releasedAt = "";

   if (!string.IsNullOrEmpty(spec.SourceKey)) {
    string v1, d1;
    LseResolveAtomVersion(spec.SourceKey, liveAtoms, prior, out v1, out d1);
    if (!string.IsNullOrEmpty(v1)) {
     latestVer = v1;
     releasedAt = d1;
    } else if (priorItem != null && !string.IsNullOrEmpty(priorItem.LatestVersion)) {
     latestVer = LseCleanText(priorItem.LatestVersion, 36);
     releasedAt = LseNormalizeIsoTimestamp(priorItem.ReleasedAt);
    }
   }

   var cost = baseCosts[i];
   decimal savedCny = LseRoundClean(assassinPeakCny - cost.MonthlyCny, 2);
   if (savedCny < 0m) savedCny = 0m;

   if (string.Equals(spec.Track, LseTrackDatacenter, StringComparison.Ordinal)) dcCnt++;
   else if (string.Equals(spec.Track, LseTrackHybrid, StringComparison.Ordinal)) hybCnt++;
   else if (string.Equals(spec.Track, LseTrackManaged, StringComparison.Ordinal)) mgdCnt++;

   if (spec.SelfhostCapable) selfhostCnt++;
   if (spec.ZeroTokenMarkup) zeroMarkupCnt++;
   if (savedCny > maxSavedCny) maxSavedCny = savedCny;

   items.Add(new LseCatalogItem {
    id = spec.Id,
    name = spec.Name,
    track = spec.Track,
    kind = spec.Kind,
    selfhost_capable = spec.SelfhostCapable,
    zero_token_markup = spec.ZeroTokenMarkup,
    latest_version = latestVer,
    released_at = releasedAt,
    pricing_params = spec.Pricing,
    gpu_tier = LseCleanText(spec.GpuTier, 14),
    est_cny_baseline = cost.MonthlyCny,
    est_cny_per_1m_out = cost.CnyPer1MOut,
    vs_assassin_saved_cny = savedCny,
    quick_cmd = LseCleanText(spec.QuickCmd, 118),
    license = LseCleanText(spec.License, 24),
    url = safeUrl,
    summary = LseCleanText(spec.Summary, 60),
    pitfall_note = LseCleanText(spec.PitfallNote, 60)
   });
  }

  string nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  var payload = new LseRadarPayload {
   updated_at = nowIso,
   usd_cny = safeFx,
   sources = new LseSources {
    vllm_atom = srcVllm,
    sglang_atom = srcSglang,
    llamacpp_atom = srcLlamaCpp,
    lmdeploy_atom = srcLmdeploy,
    ktransformers_atom = srcKtrans
   },
   benchmarks = new LseBenchmarks {
    gpu_24g_cny_hr = gpuBench.Gpu24GCnyHr,
    gpu_24g_label = gpuBench.Gpu24GLabel,
    gpu_48g_cny_hr = gpuBench.Gpu48GCnyHr,
    gpu_48g_label = gpuBench.Gpu48GLabel,
    gpu_80g_cny_hr = gpuBench.Gpu80GCnyHr,
    gpu_80g_label = gpuBench.Gpu80GLabel,
    api_8b_out_usd_1m = apiBench.Api8bUsd1M,
    api_8b_out_cny_1m = apiBench.Api8bCny1M,
    api_8b_label = apiBench.Api8bLabel,
    api_70b_out_usd_1m = apiBench.Api70bUsd1M,
    api_70b_out_cny_1m = apiBench.Api70bCny1M,
    api_70b_label = apiBench.Api70bLabel,
    api_moe_out_usd_1m = apiBench.ApiMoeUsd1M,
    api_moe_out_cny_1m = apiBench.ApiMoeCny1M,
    api_moe_label = apiBench.ApiMoeLabel,
    assassin_peak_baseline_cny = LseRoundClean(assassinPeakCny, 2),
    assassin_peak_label = LseCleanText(assassinPeakLabel, 44),
    best_selfhost_baseline_cny = LseRoundClean(bestSelfhostCny, 2),
    best_selfhost_cny_per_1m_out = LseRoundClean(bestSelfhostPer1M, 2),
    max_saved_baseline_cny = LseRoundClean(maxSavedCny, 2)
   },
   baseline = new LseBaseline {
    daily_out_m = LseBaselineDailyOutM,
    model_tier = LseBaselineModelTier,
    quant_mode = LseBaselineQuantMode,
    workload_sla = LseBaselineWorkloadSla,
    monthly_out_m = LseBaselineDailyOutM * 30,
    daily_out_m_options = new int[] { 10, 100, 500, 2000 },
    model_tier_options = new string[] { "8b_14b", "32b_70b", "235b_671b_moe" },
    quant_mode_options = new string[] { "bf16", "fp8_awq", "int4_gguf" },
    workload_sla_options = new string[] { "batch_offline", "online_chat_p95", "prefix_heavy_agent" },
    basis_note = "基准：100M输出/天(3000M/月) / 32B-70B / FP8-AWQ / 线上对话P95；自建=实盘GPU时租×所需卡数，托管=官方PTU/专属卡公开标价估算"
   },
   summary = new LseSummary {
    total = items.Count,
    datacenter_count = dcCnt,
    hybrid_count = hybCnt,
    managed_count = mgdCnt,
    selfhost_count = selfhostCnt,
    zero_markup_count = zeroMarkupCnt,
    live_feeds_ok = liveFeedsOk,
    live_feeds_total = 5,
    max_saved_cny_baseline = LseRoundClean(maxSavedCny, 2),
    best_cny_per_1m_out_baseline = LseRoundClean(bestSelfhostPer1M, 2)
   },
   items = items
  };

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  // Progressive trimmer to hard-cap UTF-8 no BOM output <= 26,624 bytes
  if (utf8NoBom.GetByteCount(serialized) > LseMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = LseCleanText(payload.items[i].pitfall_note, 40);
    payload.items[i].summary = LseCleanText(payload.items[i].summary, 42);
    payload.items[i].quick_cmd = LseCleanText(payload.items[i].quick_cmd, 78);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > LseMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = LseCleanText(payload.items[i].pitfall_note, 22);
    payload.items[i].summary = LseCleanText(payload.items[i].summary, 26);
    payload.items[i].quick_cmd = LseCleanText(payload.items[i].quick_cmd, 52);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > LseMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = "";
    payload.items[i].summary = LseCleanText(payload.items[i].summary, 16);
    payload.items[i].quick_cmd = LseCleanText(payload.items[i].quick_cmd, 38);
   }
   payload.baseline.basis_note = "";
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > LseMaxPayloadBytes) {
   return null;
  }

  return serialized;
 }

 static async Task<string> ReadLseBoundedStringAsync(HttpResponseMessage resp, int maxBytes, CancellationToken ct) {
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

 static async Task<string> FetchLseAtomAsync(HttpClient primary, HttpClient fallback, string url) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(LseSourceTimeoutSeconds))) {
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
        attemptCts.CancelAfter(TimeSpan.FromSeconds(LsePrimaryAttemptSeconds));
       }
       using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, "application/atom+xml,application/xml,text/xml;q=0.9,*/*;q=0.8", attemptCts.Token)) {
        if (!resp.IsSuccessStatusCode) {
         if (hasFallback) continue;
         return null;
        }
        return await ReadLseBoundedStringAsync(resp, LseMaxResponseBytes, attemptCts.Token);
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

 static string ReadLseOptionalFile(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   string content = ReadTextReadOnlyShared(path);
   return IsLikelyValidJson(content) ? content : null;
  } catch (Exception) {
   return null;
  }
 }

 internal static async Task<string> BuildLlmServingEnginesRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  string gpuRaw = null;
  string modelRadarRaw = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = ReadLseOptionalFile(Path.Combine(cacheDir, "live-llm-serving-engines.json"));
   gpuRaw = ReadLseOptionalFile(Path.Combine(cacheDir, "live-gpu-prices.json"));
   modelRadarRaw = ReadLseOptionalFile(Path.Combine(cacheDir, "live-model-radar.json"));
  }
  decimal usdCny = ReadLlmServingUsdCny(cacheDir);

  var liveAtoms = new Dictionary<string, LseAtomReleaseInfo>(8, StringComparer.OrdinalIgnoreCase);
  var atomSync = new object();

  var endpoints = new Tuple<string, string, string>[] {
   Tuple.Create("vllm_atom", LseVllmAtomUrl, "vllm-project/vllm"),
   Tuple.Create("sglang_atom", LseSglangAtomUrl, "sgl-project/sglang"),
   Tuple.Create("llamacpp_atom", LseLlamaCppAtomUrl, "ggml-org/llama.cpp"),
   Tuple.Create("lmdeploy_atom", LseLmdeployAtomUrl, "InternLM/lmdeploy"),
   Tuple.Create("ktransformers_atom", LseKtransformersAtomUrl, "kvcache-ai/ktransformers")
  };

  using (var gate = new SemaphoreSlim(LseConcurrency, LseConcurrency)) {
   var tasks = new List<Task>(endpoints.Length);
   for (int i = 0; i < endpoints.Length; i++) {
    var ep = endpoints[i];
    tasks.Add(RunThrottledAsync(gate, async () => {
     string xmlRaw = await FetchLseAtomAsync(primary, fallback, ep.Item2);
     if (!string.IsNullOrWhiteSpace(xmlRaw)) {
      try {
       var parsed = await Task.Run(() => ParseLlmServingReleaseAtom(xmlRaw, ep.Item3));
       lock (atomSync) {
        liveAtoms[ep.Item1] = parsed;
       }
      } catch (XmlException) { }
     }
    }));
   }
   await Task.WhenAll(tasks);
  }

  return await Task.Run(() => BuildLlmServingEnginesRadarJson(liveAtoms, gpuRaw, modelRadarRaw, existingRaw, usdCny));
 }

 internal static void SaveLlmServingEnginesCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid llm-serving-engines radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > LseMaxPayloadBytes) {
   throw new InvalidDataException("LLM Serving Engines cache exceeds 26624 byte limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  Directory.CreateDirectory(cacheDir);
  string livePath = Path.Combine(cacheDir, "live-llm-serving-engines.json");
  WriteAtomicUtf8NoBomWithRetry(livePath, payload);
 }

 internal async Task SyncLlmServingEnginesRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-llm-serving-engines.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, LlmServingEngineTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["llm-serving-engines.jsonState"] = "ok";
    data["llm-serving-engines.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
   }
   return;
  }

  try {
   string payload = await BuildLlmServingEnginesRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > LseMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["llm-serving-engines.jsonState"] = "error"; }
    }
    return;
   }
   lock (llmServingEngineSync) {
    SaveLiveCache("llm-serving-engines.json", payload);
   }
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["llm-serving-engines.jsonState"] = "error"; }
   }
  }
 }
}
