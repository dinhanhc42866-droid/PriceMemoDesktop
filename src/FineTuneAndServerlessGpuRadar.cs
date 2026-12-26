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
 internal static readonly TimeSpan FineTuneServerlessTtl = TimeSpan.FromMinutes(240);

 const int FtMaxPayloadBytes = 26624;
 const int FtConcurrency = 4;
 const int FtSourceTimeoutSeconds = 12;
 const int FtPrimaryAttemptSeconds = 7;
 const int FtMaxResponseBytes = 6 * 1024 * 1024;

 const decimal FtFallbackUsdCny = 7.25m;
 const decimal FtMinUsdCny = 6.0m;
 const decimal FtMaxUsdCny = 8.5m;

 const string FtCatServerlessGpu = "serverless_gpu";
 const string FtCatManagedFineTune = "managed_finetune";
 const string FtCatOssFineTune = "oss_finetune";

 const string FtUnslothAtomUrl = "https://github.com/unslothai/unsloth/releases.atom";
 const string FtLlamaFactoryAtomUrl = "https://github.com/hiyouga/LLaMA-Factory/releases.atom";
 const string FtAxolotlAtomUrl = "https://github.com/axolotl-ai-cloud/axolotl/releases.atom";
 const string FtGenAiPricesUrl = "https://raw.githubusercontent.com/pydantic/genai-prices/main/prices/data.json";

 static readonly TimeSpan ftRegexTimeout = TimeSpan.FromMilliseconds(500);

 static readonly Regex ftUsdCnyHeadRegex = new Regex(
  @"""usd_cny""\s*:\s*([0-9]+(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  ftRegexTimeout);

 static readonly Regex ftReleaseTagUrlRegex = new Regex(
  @"/releases/tag/([^/?#]+)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  ftRegexTimeout);

 static readonly Regex ftAtomIdTagRegex = new Regex(
  @"Repository/\d+/(.+)$",
  RegexOptions.Compiled,
  ftRegexTimeout);

 static readonly Regex ftRollingTagRegex = new Regex(
  @"^(?:nightly|latest|edge|dev|main|master|continuous|canary|snapshot|alpha|beta)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  ftRegexTimeout);

 static readonly Regex ftSemverExtractRegex = new Regex(
  @"(?:^|[/@_-]|v)(\d+\.\d+(?:\.\d+)?(?:-[0-9A-Za-z.-]+)?)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  ftRegexTimeout);

 static readonly Regex ftControlCharRegex = new Regex(
  @"[\r\n\t\x00-\x1F\x7F]+",
  RegexOptions.Compiled,
  ftRegexTimeout);

 public sealed class FtSourceStatus {
  public bool ok { get; set; }
  public string detail { get; set; }
 }

 public sealed class FtSources {
  public FtSourceStatus unsloth_atom { get; set; }
  public FtSourceStatus llama_factory_atom { get; set; }
  public FtSourceStatus axolotl_atom { get; set; }
  public FtSourceStatus genai_prices { get; set; }
 }

 public sealed class FtPodRefs {
  public decimal gpu_24g_cny_hr { get; set; }
  public string gpu_24g_label { get; set; }
  public decimal gpu_48g_cny_hr { get; set; }
  public string gpu_48g_label { get; set; }
  public decimal gpu_80g_cny_hr { get; set; }
  public string gpu_80g_label { get; set; }
 }

 public sealed class FtCategoriesSummary {
  public int serverless_gpu { get; set; }
  public int managed_finetune { get; set; }
  public int oss_finetune { get; set; }
 }

 public sealed class FtRadarSummary {
  public int total { get; set; }
  public int live_sources_ok { get; set; }
  public int live_sources_total { get; set; }
  public int live_verified_items { get; set; }
  public int free_tier_count { get; set; }
  public int cn_friendly_count { get; set; }
  public FtCategoriesSummary categories { get; set; }
 }

 public sealed class FtServerlessItem {
  public string id { get; set; }
  public string name { get; set; }
  public string vendor { get; set; }
  public string category { get; set; }
  public string gpu_or_model_tier { get; set; }
  public int vram_gb { get; set; }
  public bool cn_friendly { get; set; }
  public bool has_free_tier { get; set; }
  public decimal free_credit_usd_mo { get; set; }
  public string free_note { get; set; }
  public decimal usd_per_sec { get; set; }
  public decimal usd_per_hr_equiv { get; set; }
  public decimal cny_per_hr_equiv { get; set; }
  public decimal matched_pod_cny_hr { get; set; }
  public decimal breakeven_hrs_per_day { get; set; }
  public decimal train_usd_1m_tok { get; set; }
  public decimal train_cny_1m_tok { get; set; }
  public string latest_version { get; set; }
  public string released_at { get; set; }
  public bool ffd_verified { get; set; }
  public bool live_verified { get; set; }
  public string quick_cmd { get; set; }
  public string pitfall_note { get; set; }
  public string url { get; set; }
 }

 public sealed class FtServerlessRadarPayload {
  public string updated_at { get; set; }
  public decimal usd_cny { get; set; }
  public FtSources sources { get; set; }
  public FtPodRefs pod_refs { get; set; }
  public FtRadarSummary summary { get; set; }
  public List<FtServerlessItem> items { get; set; }
 }

 internal sealed class FtReleaseInfo {
  public bool Ok;
  public string Version;
  public string ReleasedAt;
  public string ReleaseUrl;
 }

 internal sealed class FtGenAiPriceInfo {
  public bool Ok;
  public string Detail;
  public bool HasOpenAi41Mini;
  public decimal OpenAi41MiniInMtok;
  public decimal OpenAi41MiniOutMtok;
  public decimal OpenAi41MiniTrainMtok;
  public bool HasOpenAi41;
  public decimal OpenAi41InMtok;
  public decimal OpenAi41OutMtok;
  public decimal OpenAi41TrainMtok;
  public bool HasMistral;
  public decimal MistralInMtok;
  public decimal MistralOutMtok;
  public decimal MistralTrainMtok;
 }

 sealed class FtPriorItem {
  public string LatestVersion;
  public string ReleasedAt;
  public bool FfdVerified;
 }

 sealed class FtCatalogSpec {
  public string Id;
  public string Name;
  public string Vendor;
  public string Category;
  public string GpuOrModelTier;
  public int VramGb;
  public int PodVramTier;
  public bool CnFriendly;
  public bool HasFreeTier;
  public decimal FreeCreditUsdMo;
  public string FreeNote;
  public decimal UsdPerSec;
  public decimal TrainUsd1mTok;
  public string AtomKey;
  public string GenAiKey;
  public string[] FfdHosts;
  public string QuickCmd;
  public string PitfallNote;
  public string Url;

  public FtCatalogSpec(
   string id,
   string name,
   string vendor,
   string category,
   string gpuOrModelTier,
   int vramGb,
   int podVramTier,
   bool cnFriendly,
   bool hasFreeTier,
   decimal freeCreditUsdMo,
   string freeNote,
   decimal usdPerSec,
   decimal trainUsd1mTok,
   string atomKey,
   string genAiKey,
   string[] ffdHosts,
   string quickCmd,
   string pitfallNote,
   string url) {
   Id = id;
   Name = name;
   Vendor = vendor;
   Category = category;
   GpuOrModelTier = gpuOrModelTier;
   VramGb = vramGb;
   PodVramTier = podVramTier;
   CnFriendly = cnFriendly;
   HasFreeTier = hasFreeTier;
   FreeCreditUsdMo = freeCreditUsdMo;
   FreeNote = freeNote;
   UsdPerSec = usdPerSec;
   TrainUsd1mTok = trainUsd1mTok;
   AtomKey = atomKey;
   GenAiKey = genAiKey;
   FfdHosts = ffdHosts;
   QuickCmd = quickCmd;
   PitfallNote = pitfallNote;
   Url = url;
  }
 }

 static readonly FtCatalogSpec[] ftCatalog = {
  // ===== 1. serverless_gpu (10) =====
  new FtCatalogSpec(
   "modal-a10g-24g",
   "Modal.com A10G 24GB ($30/\u6708\u514d\u8d39\u989d)",
   "Modal",
   FtCatServerlessGpu,
   "NVIDIA A10G 24GB",
   24, 24, false, true, 30m,
   "Starter \u6bcf\u6708\u9001 $30 \u7b97\u529b\u989d (\u7ea6 27h A10G)",
   0.000306m, 0m,
   "", "",
   new string[] { "modal.com" },
   "pip install modal && modal setup && modal deploy app.py",
   "\u51b7\u542f\u52a8 1\u20133s \u6309\u79d2\u8ba1\u8d39\uff1b\u6bcf\u6708 $30 \u514d\u8d39\u989d\u8986\u76d6\u4e2d\u4f4e\u9891\u63a8\u7406",
   "https://modal.com/pricing"),

  new FtCatalogSpec(
   "modal-h100-80g",
   "Modal.com H100 80GB ($30/\u6708\u514d\u8d39\u989d)",
   "Modal",
   FtCatServerlessGpu,
   "NVIDIA H100 80GB",
   80, 80, false, true, 30m,
   "\u6bcf\u6708 $30 \u514d\u8d39\u989d\u53ef\u76f4\u8dd1 H100 (\u7ea6 7.5h)",
   0.001097m, 0m,
   "", "",
   new string[] { "modal.com" },
   "modal run --gpu H100 serve_vllm.py",
   "\u77ed\u65f6\u6279\u91cf\u63a8\u7406\u4e0e LoRA \u6781\u7701\uff1b\u957f\u65f6\u6ee1\u8f7d\u5efa\u8bae\u8f6c\u6574\u5361\u957f\u79df",
   "https://modal.com/pricing"),

  new FtCatalogSpec(
   "runpod-sls-4090-a40",
   "RunPod Serverless RTX 4090 / A40",
   "RunPod",
   FtCatServerlessGpu,
   "RTX 4090 24GB / A40 48GB",
   24, 24, false, false, 0m,
   "\u65e0\u6708\u514d\u8d39\u989d \u00b7 Flex \u6309\u79d2\u8ba1\u8d39\u96f6\u95f2\u7f6e\u8d39",
   0.000310m, 0m,
   "", "",
   new string[] { "runpod.io" },
   "runpodctl project create && runpodctl project deploy",
   "Flex \u51b7\u542f\u52a8 5\u201315s\uff0cActive Worker \u53ef\u964d\u5ef6\u8fdf\u4f46\u6309\u95f2\u7f6e\u8ba1\u8d39",
   "https://www.runpod.io/pricing"),

  new FtCatalogSpec(
   "runpod-sls-a100-80g",
   "RunPod Serverless A100 80GB",
   "RunPod",
   FtCatServerlessGpu,
   "NVIDIA A100 80GB",
   80, 80, false, false, 0m,
   "Flex \u6309\u79d2 $0.00076/s \u00b7 Active \u66f4\u4f4e\u6298\u6263",
   0.000760m, 0m,
   "", "",
   new string[] { "runpod.io" },
   "curl -X POST https://api.runpod.ai/v2/ENDPOINT/runsync -H \"Authorization: Bearer $RUNPOD_API_KEY\"",
   "\u5927\u955c\u50cf\u62c9\u53d6\u8017\u65f6\u8f83\u957f\uff0c\u5efa\u8bae\u6302 Network Volume \u7f13\u5b58\u6743\u91cd",
   "https://www.runpod.io/pricing"),

  new FtCatalogSpec(
   "replicate-l40s-48g",
   "Replicate L40S 48GB",
   "Replicate",
   FtCatServerlessGpu,
   "NVIDIA L40S 48GB",
   48, 48, false, false, 0m,
   "\u6309\u9884\u6d4b\u79d2\u6570\u8ba1\u8d39 \u00b7 Cog \u4e00\u952e\u53d1\u5e03",
   0.000975m, 0m,
   "", "",
   new string[] { "replicate.com" },
   "cog login && cog push r8.im/your-user/your-model",
   "\u516c\u5171\u6a21\u578b\u4ec5\u6536\u9884\u6d4b\u79d2\u6570\uff1b\u79c1\u6709\u90e8\u7f72\u7f29\u5bb9\u524d\u542b\u4fdd\u6d3b\u7a7a\u95f2\u8d39",
   "https://replicate.com/pricing"),

  new FtCatalogSpec(
   "replicate-a100-80g",
   "Replicate A100 80GB",
   "Replicate",
   FtCatServerlessGpu,
   "NVIDIA A100 80GB",
   80, 80, false, false, 0m,
   "\u6309\u79d2\u81ea\u52a8\u6269\u7f29 \u00b7 \u6d77\u91cf\u73b0\u6210\u591a\u6a21\u6001\u6743\u91cd",
   0.001400m, 0m,
   "", "",
   new string[] { "replicate.com" },
   "pip install replicate && python -c \"import replicate; print(replicate.models.list())\"",
   "\u5355\u79d2\u6ea2\u4ef7\u9ad8\u4e8e RunPod/Modal\uff0c\u80dc\u5728\u514d\u8fd0\u7ef4\u4e0e\u5f00\u7bb1\u5373\u7528",
   "https://replicate.com/pricing"),

  new FtCatalogSpec(
   "fal-sls-h100",
   "Fal.ai Serverless H100",
   "Fal.ai",
   FtCatServerlessGpu,
   "NVIDIA H100 80GB (\u591a\u6a21\u6001\u7279\u5316)",
   80, 80, false, false, 0m,
   "\u6309\u79d2\u8ba1\u8d39\u96f6\u95f2\u7f6e \u00b7 \u591a\u6a21\u6001\u6781\u901f\u51b7\u542f\u52a8",
   0.001110m, 0m,
   "", "",
   new string[] { "fal.ai" },
   "pip install fal && fal deploy app.py::MyApp",
   "Flux/\u89c6\u9891\u751f\u6210\u51b7\u542f\u52a8\u4e1a\u5185\u6700\u5feb\uff1b\u7eaf LLM \u541e\u5410\u4e0d\u5982\u4e13\u7528 API",
   "https://fal.ai/pricing"),

  new FtCatalogSpec(
   "baseten-sls-l4-a10g",
   "Baseten Serverless L4 / A10G",
   "Baseten",
   FtCatServerlessGpu,
   "NVIDIA L4 / A10G 24GB",
   24, 24, false, true, 30m,
   "\u65b0\u53f7\u8d60 $30 \u8bd5\u7528\u989d \u00b7 Truss \u4e00\u952e\u6253\u5305",
   0.000236m, 0m,
   "", "",
   new string[] { "baseten.co" },
   "pip install truss && truss init my-model && truss push",
   "\u4e3b\u6253 TensorRT-LLM \u4f4e\u5ef6\u8fdf\uff0c\u9700\u624b\u52a8\u5c06 min_replica \u8bbe 0 \u9632\u7a7a\u8dd1",
   "https://www.baseten.co/pricing/"),

  new FtCatalogSpec(
   "beam-sls-gpu",
   "Beam.cloud Serverless GPU",
   "Beam.cloud",
   FtCatServerlessGpu,
   "NVIDIA A10G 24GB / A100",
   24, 24, false, true, 10m,
   "\u542b $10 \u8d77\u6b65\u514d\u8d39\u989d \u00b7 \u7a7a\u95f2\u81ea\u52a8\u7f29\u81f3 0",
   0.000333m, 0m,
   "", "",
   new string[] { "beam.cloud" },
   "pip install beam-client && beam deploy app.py:predict",
   "Python \u88c5\u9970\u5668\u4f53\u9a8c\u63a5\u8fd1 Modal\uff0c\u4e9a\u592a\u8bbf\u95ee\u5ef6\u8fdf\u76f8\u5bf9\u504f\u9ad8",
   "https://www.beam.cloud/pricing"),

  new FtCatalogSpec(
   "cf-workers-ai",
   "Cloudflare Workers AI Serverless",
   "Cloudflare",
   FtCatServerlessGpu,
   "\u8fb9\u7f18 Serverless GPU (Neurons)",
   24, 24, true, true, 3.30m,
   "\u6bcf\u65e5\u514d\u8d39 10K Neurons (\u2248$3.3/\u6708) \u00b7 \u5168\u7403\u8fb9\u7f18",
   0.000055m, 0m,
   "", "",
   new string[] { "cloudflare.com" },
   "npx wrangler ai run @cf/meta/llama-3.1-8b-instruct",
   "\u6bcf\u65e5 10K Neurons \u9002\u5408\u8f7b\u91cf\u63a8\u7406/\u5411\u91cf\uff0c\u4e0d\u652f\u6301\u81ea\u5b9a\u4e49\u6743\u91cd",
   "https://developers.cloudflare.com/workers-ai/platform/pricing/"),

  // ===== 2. managed_finetune (7) =====
  new FtCatalogSpec(
   "together-lora-ft",
   "Together AI LoRA Fine-Tuning (8B\u201370B)",
   "Together AI",
   FtCatManagedFineTune,
   "Llama / Qwen 8B\u201370B LoRA",
   80, 80, false, false, 0m,
   "8B LoRA $0.48/1M tok \u8d77 \u00b7 \u652f\u6301\u5bfc\u51fa\u6743\u91cd",
   0m, 0.48m,
   "", "",
   new string[] { "together.ai" },
   "together fine-tuning create --training-file file-id --model meta-llama/Meta-Llama-3.1-8B-Instruct-Reference --lora",
   "\u5355\u6b21\u4efb\u52a1\u6700\u4f4e\u8ba1\u8d39 $5\uff1b\u72ec\u5360\u7aef\u70b9\u6309\u65f6\u6536\u8d39\uff0c\u4f18\u5148\u7528 Serverless LoRA",
   "https://www.together.ai/pricing"),

  new FtCatalogSpec(
   "fireworks-lora-ft",
   "Fireworks AI LoRA ($0 \u90e8\u7f72\u9644\u52a0\u8d39)",
   "Fireworks AI",
   FtCatManagedFineTune,
   "8B\u201370B Serverless LoRA",
   80, 80, false, true, 1m,
   "\u8d60 $1 \u8bd5\u7528 \u00b7 LoRA \u90e8\u7f72\u4e0e\u57fa\u5ea7\u540c\u4ef7\u96f6\u6708\u79df",
   0m, 0.50m,
   "", "",
   new string[] { "fireworks.ai" },
   "firectl create fine-tuning-job --dataset my-ds --base-model accounts/fireworks/models/llama-v3p1-8b-instruct",
   "\u8bad\u5b8c\u5373\u53ef\u70ed\u63d2\u62d4\u63a8\u7406\u4e14\u96f6\u9a7b\u7559\u6708\u79df\uff0c\u975e\u5e38\u9002\u5408\u591a\u79df\u6237\u5fae\u8c03",
   "https://fireworks.ai/pricing"),

  new FtCatalogSpec(
   "openai-ft-41-mini",
   "OpenAI GPT-4.1-mini Fine-Tuning",
   "OpenAI",
   FtCatManagedFineTune,
   "GPT-4.1-mini SFT / DPO",
   0, 24, false, false, 0m,
   "\u8bad\u7ec3 $5.00/1M tok \u00b7 \u5168\u6258\u7ba1\u96f6\u8fd0\u7ef4",
   0m, 5.00m,
   "", "openai_41_mini",
   new string[] { "openai.com" },
   "curl https://api.openai.com/v1/fine_tuning/jobs -H \"Authorization: Bearer $OPENAI_API_KEY\" -d '{\"training_file\":\"file-xxx\",\"model\":\"gpt-4.1-mini-2025-04-14\"}'",
   "\u5fae\u8c03\u540e\u63a8\u7406\u5355\u4ef7\u8f83\u57fa\u7840\u7248\u7ffb\u500d\uff0c\u5c0f\u6570\u636e\u96c6\u5148\u8bd5 Prompt Caching",
   "https://openai.com/api/pricing/"),

  new FtCatalogSpec(
   "openai-ft-41",
   "OpenAI GPT-4.1 Fine-Tuning",
   "OpenAI",
   FtCatManagedFineTune,
   "GPT-4.1 \u65d7\u8230 SFT / RFT",
   0, 80, false, false, 0m,
   "\u8bad\u7ec3 $25.00/1M tok \u00b7 \u65d7\u8230\u7ea7\u5fae\u8c03",
   0m, 25.00m,
   "", "openai_41",
   new string[] { "openai.com" },
   "curl https://api.openai.com/v1/fine_tuning/jobs -H \"Authorization: Bearer $OPENAI_API_KEY\" -d '{\"training_file\":\"file-xxx\",\"model\":\"gpt-4.1-2025-04-14\"}'",
   "\u6bcf 10M \u8bad\u7ec3 Token \u5373\u9700 $250\uff0c\u5efa\u8bae\u5148\u7528 4.1-mini \u6216\u5f00\u6e90 QLoRA \u9a8c\u8bc1",
   "https://openai.com/api/pricing/"),

  new FtCatalogSpec(
   "siliconflow-lora-ft",
   "\u7845\u57fa\u6d41\u52a8 SiliconFlow LoRA \u5fae\u8c03 (\u56fd\u5185\u76f4\u8fde)",
   "SiliconFlow",
   FtCatManagedFineTune,
   "Qwen / DeepSeek 7B\u201332B LoRA",
   48, 48, true, true, 2m,
   "\u56fd\u5185\u76f4\u8fde\u4eba\u6c11\u5e01\u7ed3\u7b97 \u00b7 \u65b0\u53f7\u8d60 \u00a514 \u4f53\u9a8c\u91d1",
   0m, 0.42m,
   "", "",
   new string[] { "siliconflow.cn" },
   "curl -X POST https://api.siliconflow.cn/v1/fine-tuning/jobs -H \"Authorization: Bearer $SILICONFLOW_KEY\"",
   "\u652f\u4ed8\u5b9d/\u5fae\u4fe1\u76f4\u5145\u514d\u6d77\u5916\u5361\uff0c\u5bfc\u51fa\u6743\u91cd\u524d\u8bf7\u786e\u8ba4\u6a21\u578b\u8bb8\u53ef\u6761\u6b3e",
   "https://cloud.siliconflow.cn/"),

  new FtCatalogSpec(
   "mistral-ft-api",
   "Mistral Fine-Tuning API",
   "Mistral AI",
   FtCatManagedFineTune,
   "Ministral 8B / Mistral Small-Large",
   48, 48, false, false, 0m,
   "Small/8B \u7ea6 $2.00/1M tok \u00b7 \u652f\u6301\u5bfc\u51fa LoRA",
   0m, 2.00m,
   "", "mistral_ft",
   new string[] { "mistral.ai" },
   "curl -X POST https://api.mistral.ai/v1/fine_tuning/jobs -H \"Authorization: Bearer $MISTRAL_API_KEY\"",
   "\u4e0d\u540c\u5c3a\u5bf8\u6a21\u578b\u8bad\u7ec3\u5355\u4ef7\u5dee\u5f02\u5927\uff0c\u5927\u6a21\u578b\u9700\u7559\u610f\u6700\u4f4e\u6d88\u8d39\u95e8\u69db",
   "https://mistral.ai/pricing/"),

  new FtCatalogSpec(
   "vertex-gemini-sft",
   "Google Vertex Gemini Supervised Tuning",
   "Google Cloud",
   FtCatManagedFineTune,
   "Gemini 2.5 Flash / Pro SFT",
   0, 80, false, true, 100m,
   "GCP \u65b0\u53f7\u8d60 $300/90\u5929 \u00b7 Flash \u7ea6 $3/1M tok",
   0m, 3.00m,
   "", "",
   new string[] { "cloud.google.com" },
   "gcloud ai tuning-jobs create --region=us-central1 --base-model=gemini-2.5-flash",
   "\u9700\u7ed1\u5916\u5e01\u5361\u5e76\u5f00\u901a Vertex AI \u8d26\u5355\uff0c\u6570\u636e\u96c6\u987b\u5b58 GCS \u540c\u533a\u6876",
   "https://cloud.google.com/vertex-ai/generative-ai/pricing"),

  // ===== 3. oss_finetune (5) =====
  new FtCatalogSpec(
   "unsloth",
   "Unsloth (\u5355\u5361\u770170%\u663e\u5b58 2x\u63d0\u901f \u5f00\u6e90$0)",
   "Unsloth AI",
   FtCatOssFineTune,
   "\u5355\u5361 4bit QLoRA / GRPO (16\u201324GB\u8d77)",
   24, 24, true, true, 0m,
   "Apache-2.0 \u5f00\u6e90 $0 \u00b7 Colab \u514d\u8d39 T4 \u53ef\u8dd1 8B",
   0m, 0m,
   "unsloth", "",
   new string[] { "unsloth.ai" },
   "pip install unsloth && python -c \"from unsloth import FastLanguageModel\"",
   "\u5355\u5361 QLoRA/GRPO \u663e\u5b58\u6781\u7701\uff1b\u539f\u751f\u591a\u673a\u591a\u5361\u9700\u914d\u5408 DDP \u6216\u5546\u4e1a\u7248",
   "https://github.com/unslothai/unsloth"),

  new FtCatalogSpec(
   "llama-factory",
   "LLaMA-Factory (\u96f6\u4ee3\u7801 WebUI \u5fae\u8c03 \u5f00\u6e90$0)",
   "hiyouga",
   FtCatOssFineTune,
   "100+ \u6a21\u578b WebUI SFT/DPO/ORPO",
   24, 24, true, true, 0m,
   "Apache-2.0 \u5f00\u6e90 $0 \u00b7 \u4e2d\u6587\u793e\u533a\u751f\u6001\u6700\u5168",
   0m, 0m,
   "llama_factory", "",
   new string[] { "llamafactory.cn" },
   "pip install llamafactory && llamafactory-cli webui",
   "\u652f\u6301\u56fd\u5185 ModelScope \u955c\u50cf\u76f4\u4e0b\uff1b\u663e\u5b58\u5403\u7d27\u53ef\u4e00\u952e\u5f00 QLoRA + Unsloth",
   "https://github.com/hiyouga/LLaMA-Factory"),

  new FtCatalogSpec(
   "axolotl",
   "Axolotl (YAML \u591a\u5361\u5fae\u8c03 \u5f00\u6e90$0)",
   "Axolotl AI",
   FtCatOssFineTune,
   "YAML \u9a71\u52a8\u591a\u5361 DeepSpeed / FSDP",
   48, 48, true, true, 0m,
   "Apache-2.0 \u5f00\u6e90 $0 \u00b7 \u751f\u4ea7\u7ea7 YAML \u590d\u73b0",
   0m, 0m,
   "axolotl", "",
   new string[] { "axolotl.ai" },
   "pip install axolotl && axolotl train config.yaml",
   "FlashAttention/CUDA \u4f9d\u8d56\u8f83\u4e25\uff0c\u63a8\u8350\u76f4\u63a5\u7528\u5b98\u65b9 Docker \u955c\u50cf",
   "https://github.com/axolotl-ai-cloud/axolotl"),

  new FtCatalogSpec(
   "torchtune",
   "torchtune (PyTorch \u539f\u751f\u5fae\u8c03 \u5f00\u6e90$0)",
   "PyTorch / Meta",
   FtCatOssFineTune,
   "PyTorch \u539f\u751f\u6781\u7b80 Recipe",
   24, 24, true, true, 0m,
   "BSD-3 \u5f00\u6e90 $0 \u00b7 \u5b98\u65b9\u914d\u65b9\u6613\u9b54\u6539",
   0m, 0m,
   "", "",
   new string[] { "pytorch.org" },
   "pip install torchtune && tune run lora_finetune_single_device --config llama3_1/8B_lora_single_device",
   "\u9002\u5408\u6df1\u5ea6\u5b9a\u5236 Loss \u4e0e\u8bad\u7ec3\u5faa\u73af\uff0c\u5f00\u7bb1\u6a21\u578b\u8986\u76d6\u7a84\u4e8e LLaMA-Factory",
   "https://github.com/pytorch/torchtune"),

  new FtCatalogSpec(
   "hf-trl-peft",
   "HuggingFace TRL + PEFT (GRPO/DPO \u5f00\u6e90$0)",
   "Hugging Face",
   FtCatOssFineTune,
   "SFT / DPO / GRPO / LoRA \u6807\u51c6\u5e93",
   24, 24, true, true, 0m,
   "Apache-2.0 \u5f00\u6e90 $0 \u00b7 \u65b0\u5bf9\u9f50\u7b97\u6cd5\u9996\u53d1\u6700\u5feb",
   0m, 0m,
   "", "",
   new string[] { "huggingface.co" },
   "pip install trl peft bitsandbytes && trl sft --model_name_or_path Qwen/Qwen2.5-7B-Instruct",
   "\u7248\u672c\u8fed\u4ee3\u5feb\uff0c\u5efa\u8bae\u9501\u6b7b transformers + trl + peft \u517c\u5bb9\u7248\u672c",
   "https://github.com/huggingface/trl")
 };

 static decimal FtRoundClean(decimal value, int decimals) {
  decimal rounded = Math.Round(value, decimals, MidpointRounding.AwayFromZero);
  if (rounded == 0m) return 0m;
  string fmt = decimals == 1 ? "0.#"
   : (decimals == 2 ? "0.##"
   : (decimals == 4 ? "0.####" : "0.######"));
  decimal clean;
  if (decimal.TryParse(rounded.ToString(fmt, CultureInfo.InvariantCulture), NumberStyles.Number, CultureInfo.InvariantCulture, out clean)) {
   return clean;
  }
  return rounded;
 }

 static string FtCleanText(string raw, int maxLen) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  string s;
  try {
   s = ftControlCharRegex.Replace(raw, " ").Trim();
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

 static bool FtTryParseDecimal(object raw, out decimal value) {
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

 static int FtParseInt(object raw, int fallback) {
  if (raw == null) return fallback;
  if (raw is int) return (int)raw;
  if (raw is long) {
   long lv = (long)raw;
   if (lv >= int.MinValue && lv <= int.MaxValue) return (int)lv;
   return fallback;
  }
  decimal dv;
  if (FtTryParseDecimal(raw, out dv)) {
   decimal r = Math.Round(dv, 0, MidpointRounding.AwayFromZero);
   if (r >= int.MinValue && r <= int.MaxValue) return (int)r;
  }
  return fallback;
 }

 static bool FtParseBool(object raw) {
  if (raw == null) return false;
  if (raw is bool) return (bool)raw;
  string s = Convert.ToString(raw, CultureInfo.InvariantCulture);
  if (string.IsNullOrWhiteSpace(s)) return false;
  s = s.Trim();
  return string.Equals(s, "true", StringComparison.OrdinalIgnoreCase) || s == "1";
 }

 static string FtGetDictString(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return "";
  return Convert.ToString(obj, CultureInfo.InvariantCulture) ?? "";
 }

 static string FtSanitizeHttpsUrl(string rawUrl) {
  if (string.IsNullOrWhiteSpace(rawUrl)) return "";
  Uri parsed;
  if (Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out parsed) && IsSafeHttpsUri(parsed)) {
   return parsed.AbsoluteUri;
  }
  return "";
 }

 static string FtNormalizeIsoTimestamp(string raw) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  DateTimeOffset dt;
  if (DateTimeOffset.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt)) {
   return dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  }
  return FtCleanText(raw, 24);
 }

 internal static decimal ComputeServerlessBreakevenHrsPerDay(decimal serverlessCnyHr, decimal matchedPodCnyHr) {
  if (serverlessCnyHr <= 0m || matchedPodCnyHr <= 0m) return 0m;
  decimal hrs = (matchedPodCnyHr * 24m) / serverlessCnyHr;
  if (hrs > 24m) hrs = 24m;
  if (hrs < 0.01m) hrs = 0.01m;
  return FtRoundClean(hrs, 2);
 }

 static bool FtTryReadUsdCnyFromFxFile(string path, out decimal rate) {
  rate = 0m;
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
  try {
   string raw = ReadTextReadOnlyShared(path);
   if (!IsLikelyValidJson(raw)) return false;
   var root = Codec().DeserializeObject(raw) as Dictionary<string, object>;
   if (root == null) return false;

   object topObj;
   decimal parsed;
   if (root.TryGetValue("usd_cny", out topObj) && FtTryParseDecimal(topObj, out parsed)) {
    if (parsed >= FtMinUsdCny && parsed <= FtMaxUsdCny) {
     rate = FtRoundClean(parsed, 4);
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
      if (!string.Equals(FtGetDictString(cur, "code").Trim(), "USD", StringComparison.OrdinalIgnoreCase)) continue;
      object cnyObj;
      if (cur.TryGetValue("cny_per_unit", out cnyObj) && FtTryParseDecimal(cnyObj, out parsed)) {
       if (parsed >= FtMinUsdCny && parsed <= FtMaxUsdCny) {
        rate = FtRoundClean(parsed, 4);
        return true;
       }
      }
      object upcObj;
      decimal upc;
      if (cur.TryGetValue("units_per_cny", out upcObj) && FtTryParseDecimal(upcObj, out upc) && upc > 0.05m) {
       decimal inv = 1m / upc;
       if (inv >= FtMinUsdCny && inv <= FtMaxUsdCny) {
        rate = FtRoundClean(inv, 4);
        return true;
       }
      }
     }
    }
   }
  } catch (Exception) { }
  return false;
 }

 static bool FtTryReadUsdCnyFromHead(string path, out decimal rate) {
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
    var m = ftUsdCnyHeadRegex.Match(head);
    decimal parsed;
    if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)) {
     if (parsed >= FtMinUsdCny && parsed <= FtMaxUsdCny) {
      rate = FtRoundClean(parsed, 4);
      return true;
     }
    }
   } catch (RegexMatchTimeoutException) { }
  } catch (Exception) { }
  return false;
 }

 internal static decimal ReadFineTuneUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return FtFallbackUsdCny;
  decimal rate;
  if (FtTryReadUsdCnyFromFxFile(Path.Combine(cacheDir, "live-fx-payment.json"), out rate)) {
   return rate;
  }
  if (FtTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-sms-prices.json"), out rate)) {
   return rate;
  }
  if (FtTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-model-radar.json"), out rate)) {
   return rate;
  }
  return FtFallbackUsdCny;
 }

 internal static FtPodRefs ParseFineTuneGpuPodRefs(string gpuPricesRaw, decimal safeFx) {
  decimal fallback24 = FtRoundClean(0.22m * safeFx, 2);
  decimal fallback48 = FtRoundClean(0.45m * safeFx, 2);
  decimal fallback80 = FtRoundClean(1.00m * safeFx, 2);

  var refs = new FtPodRefs {
   gpu_24g_cny_hr = 0m,
   gpu_24g_label = "",
   gpu_48g_cny_hr = 0m,
   gpu_48g_label = "",
   gpu_80g_cny_hr = 0m,
   gpu_80g_label = ""
  };

  decimal best80Strict = 0m;
  string best80StrictLbl = "";
  decimal best80Any = 0m;
  string best80AnyLbl = "";

  if (!string.IsNullOrWhiteSpace(gpuPricesRaw) && IsLikelyValidJson(gpuPricesRaw)) {
   try {
    var root = Codec().DeserializeObject(gpuPricesRaw) as Dictionary<string, object>;
    if (root != null) {
     object sumObj;
     if (root.TryGetValue("summary_by_gpu", out sumObj)) {
      var list = sumObj as IList;
      if (list != null) {
       for (int i = 0; i < list.Count; i++) {
        var row = list[i] as Dictionary<string, object>;
        if (row == null) continue;
        string gpuName = FtCleanText(FtGetDictString(row, "gpu"), 32);
        int vramGb = row.ContainsKey("vram_gb") ? FtParseInt(row["vram_gb"], 0) : 0;
        if (string.IsNullOrEmpty(gpuName) || vramGb < 24) continue;

        decimal od = 0m, spot = 0m;
        object oObj, sObj;
        if (row.TryGetValue("best_ondemand_cny_hr", out oObj)) FtTryParseDecimal(oObj, out od);
        if (row.TryGetValue("best_spot_cny_hr", out sObj)) FtTryParseDecimal(sObj, out spot);
        decimal chosen = od > 0m ? od : spot;
        if (chosen <= 0m) continue;
        decimal clean = FtRoundClean(chosen, 2);

        if (vramGb >= 24 && vramGb < 48) {
         if (refs.gpu_24g_cny_hr <= 0m || clean < refs.gpu_24g_cny_hr) {
          refs.gpu_24g_cny_hr = clean;
          refs.gpu_24g_label = gpuName;
         }
        } else if (vramGb >= 48 && vramGb < 80) {
         if (refs.gpu_48g_cny_hr <= 0m || clean < refs.gpu_48g_cny_hr) {
          refs.gpu_48g_cny_hr = clean;
          refs.gpu_48g_label = gpuName;
         }
        } else if (vramGb >= 80) {
         if (vramGb <= 96) {
          if (best80Strict <= 0m || clean < best80Strict) {
           best80Strict = clean;
           best80StrictLbl = gpuName;
          }
         }
         if (best80Any <= 0m || clean < best80Any) {
          best80Any = clean;
          best80AnyLbl = gpuName;
         }
        }
       }
      }
     }

     object offersObj;
     if ((refs.gpu_24g_cny_hr <= 0m || refs.gpu_48g_cny_hr <= 0m || (best80Strict <= 0m && best80Any <= 0m))
      && root.TryGetValue("offers", out offersObj)) {
      var offers = offersObj as IList;
      if (offers != null) {
       for (int i = 0; i < offers.Count; i++) {
        var row = offers[i] as Dictionary<string, object>;
        if (row == null) continue;
        string gpuName = FtCleanText(FtGetDictString(row, "gpu"), 32);
        int vramGb = row.ContainsKey("vram_gb") ? FtParseInt(row["vram_gb"], 0) : 0;
        decimal cnyHr = 0m;
        object pObj;
        if (string.IsNullOrEmpty(gpuName) || vramGb < 24 || !row.TryGetValue("cny_hr", out pObj) || !FtTryParseDecimal(pObj, out cnyHr) || cnyHr <= 0m) {
         continue;
        }
        decimal clean = FtRoundClean(cnyHr, 2);
        if (vramGb >= 24 && vramGb < 48) {
         if (refs.gpu_24g_cny_hr <= 0m || clean < refs.gpu_24g_cny_hr) {
          refs.gpu_24g_cny_hr = clean;
          refs.gpu_24g_label = gpuName;
         }
        } else if (vramGb >= 48 && vramGb < 80) {
         if (refs.gpu_48g_cny_hr <= 0m || clean < refs.gpu_48g_cny_hr) {
          refs.gpu_48g_cny_hr = clean;
          refs.gpu_48g_label = gpuName;
         }
        } else if (vramGb >= 80) {
         if (vramGb <= 96 && (best80Strict <= 0m || clean < best80Strict)) {
          best80Strict = clean;
          best80StrictLbl = gpuName;
         }
         if (best80Any <= 0m || clean < best80Any) {
          best80Any = clean;
          best80AnyLbl = gpuName;
         }
        }
       }
      }
     }
    }
   } catch (Exception) { }
  }

  if (best80Strict > 0m) {
   refs.gpu_80g_cny_hr = best80Strict;
   refs.gpu_80g_label = best80StrictLbl;
  } else if (best80Any > 0m) {
   refs.gpu_80g_cny_hr = best80Any;
   refs.gpu_80g_label = best80AnyLbl;
  }

  if (refs.gpu_24g_cny_hr <= 0m) {
   refs.gpu_24g_cny_hr = fallback24;
   refs.gpu_24g_label = "24GB GPU \u57fa\u51c6";
  }
  if (refs.gpu_48g_cny_hr <= 0m) {
   refs.gpu_48g_cny_hr = fallback48;
   refs.gpu_48g_label = "48GB GPU \u57fa\u51c6";
  }
  if (refs.gpu_80g_cny_hr <= 0m) {
   refs.gpu_80g_cny_hr = fallback80;
   refs.gpu_80g_label = "80GB GPU \u57fa\u51c6";
  }
  return refs;
 }

 static void FtAddNormalizedHost(HashSet<string> hosts, string rawUrl) {
  if (hosts == null || string.IsNullOrWhiteSpace(rawUrl)) return;
  Uri u;
  if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out u)) return;
  string h = (u.Host ?? "").ToLowerInvariant();
  if (h.StartsWith("www.", StringComparison.Ordinal)) h = h.Substring(4);
  if (h.Length > 0) hosts.Add(h);
 }

 static void FtCollectUrlsFromObject(object obj, HashSet<string> hosts, int depth) {
  if (obj == null || depth > 4) return;
  string s = obj as string;
  if (s != null) {
   if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) {
    FtAddNormalizedHost(hosts, s);
   }
   return;
  }
  var dict = obj as Dictionary<string, object>;
  if (dict != null) {
   foreach (var kv in dict) {
    FtCollectUrlsFromObject(kv.Value, hosts, depth + 1);
   }
   return;
  }
  var list = obj as IList;
  if (list != null) {
   for (int i = 0; i < list.Count; i++) {
    FtCollectUrlsFromObject(list[i], hosts, depth + 1);
   }
  }
 }

 static HashSet<string> FtReadLocalFreeForDevHosts(string cacheDir) {
  var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  if (string.IsNullOrEmpty(cacheDir) || !Directory.Exists(cacheDir)) return hosts;

  try {
   string[] candidateFiles = Directory.GetFiles(cacheDir, "*free*dev*.json");
   for (int f = 0; f < candidateFiles.Length; f++) {
    string raw = ReadFineTuneOptionalFile(candidateFiles[f]);
    if (string.IsNullOrEmpty(raw)) continue;
    object parsed = Codec().DeserializeObject(raw);
    FtCollectUrlsFromObject(parsed, hosts, 0);
   }
  } catch (Exception) { }

  try {
   string ciRaw = ReadFineTuneOptionalFile(Path.Combine(cacheDir, "live-cloud-infra.json"));
   if (!string.IsNullOrEmpty(ciRaw)) {
    var root = Codec().DeserializeObject(ciRaw) as Dictionary<string, object>;
    object itemsObj;
    if (root != null && root.TryGetValue("items", out itemsObj)) {
     var list = itemsObj as IList;
     if (list != null) {
      for (int i = 0; i < list.Count; i++) {
       var row = list[i] as Dictionary<string, object>;
       if (row == null) continue;
       object fvObj;
       if (row.TryGetValue("ffd_verified", out fvObj) && FtParseBool(fvObj)) {
        FtAddNormalizedHost(hosts, FtGetDictString(row, "url"));
       }
      }
     }
    }
   }
  } catch (Exception) { }

  try {
   string benRaw = ReadFineTuneOptionalFile(Path.Combine(cacheDir, "benefits-v3.json"));
   if (!string.IsNullOrEmpty(benRaw)) {
    var list = Codec().DeserializeObject(benRaw) as IList;
    if (list != null) {
     for (int i = 0; i < list.Count; i++) {
      var row = list[i] as Dictionary<string, object>;
      if (row == null) continue;
      string site = FtGetDictString(row, "site");
      if (site.IndexOf("Free for Dev", StringComparison.OrdinalIgnoreCase) >= 0
       || site.IndexOf("free-for-dev", StringComparison.OrdinalIgnoreCase) >= 0) {
       FtAddNormalizedHost(hosts, FtGetDictString(row, "url"));
      }
     }
    }
   }
  } catch (Exception) { }

  return hosts;
 }

 static bool FtMatchesFfdHosts(FtCatalogSpec spec, HashSet<string> ffdHosts) {
  if (spec == null || spec.FfdHosts == null || ffdHosts == null || ffdHosts.Count == 0) return false;
  for (int i = 0; i < spec.FfdHosts.Length; i++) {
   string target = (spec.FfdHosts[i] ?? "").Trim().ToLowerInvariant();
   if (string.IsNullOrEmpty(target)) continue;
   if (ffdHosts.Contains(target)) return true;
   string suffix = "." + target;
   foreach (string h in ffdHosts) {
    if (h.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return true;
   }
  }
  return false;
 }

 static bool FtIsRollingTag(string tag) {
  if (string.IsNullOrWhiteSpace(tag)) return true;
  try {
   return ftRollingTagRegex.IsMatch(tag.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static string FtNormalizeReleaseTag(string rawTag) {
  string cleaned = FtCleanText(rawTag, 36);
  if (string.IsNullOrEmpty(cleaned)) return "";
  try {
   var m = ftSemverExtractRegex.Match(cleaned);
   if (m.Success) {
    return "v" + m.Groups[1].Value;
   }
  } catch (RegexMatchTimeoutException) { }
  return cleaned;
 }

 static string FtExtractReleaseVersion(string releaseUrl, string entryId, string entryTitle) {
  if (!string.IsNullOrEmpty(releaseUrl)) {
   try {
    var m = ftReleaseTagUrlRegex.Match(releaseUrl);
    if (m.Success) {
     string rawTag = m.Groups[1].Value;
     try { rawTag = Uri.UnescapeDataString(rawTag); } catch (Exception) { }
     string norm = FtNormalizeReleaseTag(rawTag);
     if (!string.IsNullOrEmpty(norm)) return norm;
    }
   } catch (RegexMatchTimeoutException) { }
  }
  if (!string.IsNullOrEmpty(entryId)) {
   try {
    var m = ftAtomIdTagRegex.Match(entryId);
    if (m.Success) {
     string norm = FtNormalizeReleaseTag(m.Groups[1].Value);
     if (!string.IsNullOrEmpty(norm)) return norm;
    }
   } catch (RegexMatchTimeoutException) { }
  }
  return FtNormalizeReleaseTag(entryTitle);
 }

 internal static FtReleaseInfo ParseFineTuneReleaseAtom(string xmlRaw, string fallbackRepo) {
  var result = new FtReleaseInfo { Ok = false, Version = "", ReleasedAt = "", ReleaseUrl = "" };
  if (string.IsNullOrWhiteSpace(xmlRaw)) return result;

  try {
   var settings = new XmlReaderSettings {
    DtdProcessing = DtdProcessing.Prohibit,
    XmlResolver = null,
    MaxCharactersInDocument = 8000000,
    IgnoreComments = true,
    IgnoreWhitespace = true
   };

   FtReleaseInfo firstCandidate = null;
   FtReleaseInfo preferredCandidate = null;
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

      string safeLink = FtSanitizeHttpsUrl(linkHref);
      if (string.IsNullOrEmpty(safeLink) && !string.IsNullOrEmpty(fallbackRepo)) {
       safeLink = FtSanitizeHttpsUrl("https://github.com/" + fallbackRepo + "/releases");
      }
      string version = FtExtractReleaseVersion(safeLink, entryId, title);
      string normDate = FtNormalizeIsoTimestamp(updated);

      if (!string.IsNullOrEmpty(version)) {
       var cand = new FtReleaseInfo {
        Ok = true,
        Version = version,
        ReleasedAt = normDate,
        ReleaseUrl = safeLink
       };
       if (firstCandidate == null) firstCandidate = cand;
       bool isPrerelease = version.IndexOf("-alpha", StringComparison.OrdinalIgnoreCase) >= 0
        || version.IndexOf("-beta", StringComparison.OrdinalIgnoreCase) >= 0
        || version.IndexOf("-rc", StringComparison.OrdinalIgnoreCase) >= 0
        || version.IndexOf("-canary", StringComparison.OrdinalIgnoreCase) >= 0;
       if (preferredCandidate == null && !FtIsRollingTag(version) && !isPrerelease) {
        preferredCandidate = cand;
        break;
       }
      }
      if (entriesSeen >= 8) break;
     }
    }
   }

   if (preferredCandidate != null) return preferredCandidate;
   if (firstCandidate != null) return firstCandidate;
  } catch (Exception) { }

  return result;
 }

 static bool FtExtractGenAiNumber(object raw, out decimal value) {
  value = 0m;
  if (raw == null) return false;
  if (FtTryParseDecimal(raw, out value) && value >= 0m) return true;
  var dict = raw as Dictionary<string, object>;
  if (dict != null) {
   object baseObj;
   if (dict.TryGetValue("base", out baseObj) && FtTryParseDecimal(baseObj, out value) && value >= 0m) {
    return true;
   }
  }
  value = 0m;
  return false;
 }

 static Dictionary<string, object> FtSelectGenAiPriceDict(object pricesObj, DateTime utcNow) {
  if (pricesObj == null) return null;
  var direct = pricesObj as Dictionary<string, object>;
  if (direct != null) return direct;
  var list = pricesObj as IList;
  if (list == null || list.Count == 0) return null;

  Dictionary<string, object> defaultPrices = null;
  Dictionary<string, object> bestDatePrices = null;
  DateTime bestStartDate = DateTime.MinValue;

  for (int i = 0; i < list.Count; i++) {
   var entry = list[i] as Dictionary<string, object>;
   if (entry == null) continue;
   object pObj;
   if (!entry.TryGetValue("prices", out pObj)) continue;
   var pDict = pObj as Dictionary<string, object>;
   if (pDict == null) continue;

   object cObj;
   var constraint = entry.TryGetValue("constraint", out cObj) ? (cObj as Dictionary<string, object>) : null;
   if (constraint == null || constraint.Count == 0) {
    defaultPrices = pDict;
    continue;
   }
   string startDateStr = FtGetDictString(constraint, "start_date");
   if (!string.IsNullOrEmpty(startDateStr)) {
    DateTime sd;
    if (DateTime.TryParseExact(startDateStr, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out sd)) {
     if (utcNow.Date >= sd.Date && sd >= bestStartDate) {
      bestStartDate = sd;
      bestDatePrices = pDict;
     }
    }
   }
  }

  if (bestDatePrices != null) return bestDatePrices;
  if (defaultPrices != null) return defaultPrices;
  var last = list[list.Count - 1] as Dictionary<string, object>;
  object lp;
  return (last != null && last.TryGetValue("prices", out lp)) ? (lp as Dictionary<string, object>) : null;
 }

 internal static FtGenAiPriceInfo ParseFineTuneGenAiPrices(string raw, DateTime utcNow) {
  var info = new FtGenAiPriceInfo { Ok = false, Detail = "" };
  if (!IsLikelyValidJson(raw)) return info;

  try {
   var arr = Codec().DeserializeObject(raw) as object[];
   if (arr == null || arr.Length == 0) return info;

   for (int i = 0; i < arr.Length; i++) {
    var prov = arr[i] as Dictionary<string, object>;
    if (prov == null) continue;
    string provId = FtGetDictString(prov, "id").Trim();
    if (!string.Equals(provId, "openai", StringComparison.OrdinalIgnoreCase)
     && !string.Equals(provId, "mistral", StringComparison.OrdinalIgnoreCase)) {
     continue;
    }

    object modelsObj;
    if (!prov.TryGetValue("models", out modelsObj)) continue;
    var models = modelsObj as IList;
    if (models == null) continue;

    for (int j = 0; j < models.Count; j++) {
     var mDict = models[j] as Dictionary<string, object>;
     if (mDict == null) continue;
     string modelId = FtGetDictString(mDict, "id").Trim();
     if (string.IsNullOrEmpty(modelId)) continue;

     object pricesObj;
     if (!mDict.TryGetValue("prices", out pricesObj)) continue;
     var pDict = FtSelectGenAiPriceDict(pricesObj, utcNow);
     if (pDict == null || pDict.Count == 0) continue;

     object tmpObj;
     decimal inVal = 0m, outVal = 0m, trVal = 0m;
     bool hasIn = pDict.TryGetValue("input_mtok", out tmpObj) && FtExtractGenAiNumber(tmpObj, out inVal) && inVal > 0m;
     bool hasOut = pDict.TryGetValue("output_mtok", out tmpObj) && FtExtractGenAiNumber(tmpObj, out outVal) && outVal > 0m;
     bool hasTrain = pDict.TryGetValue("training_mtok", out tmpObj) && FtExtractGenAiNumber(tmpObj, out trVal) && trVal > 0m;

     if (string.Equals(provId, "openai", StringComparison.OrdinalIgnoreCase)) {
      if (string.Equals(modelId, "gpt-4.1-mini", StringComparison.OrdinalIgnoreCase)
       || string.Equals(modelId, "ft:gpt-4.1-mini", StringComparison.OrdinalIgnoreCase)) {
       if (hasIn && hasOut) {
        info.HasOpenAi41Mini = true;
        info.OpenAi41MiniInMtok = FtRoundClean(inVal, 2);
        info.OpenAi41MiniOutMtok = FtRoundClean(outVal, 2);
       }
       if (hasTrain) {
        info.HasOpenAi41Mini = true;
        info.OpenAi41MiniTrainMtok = FtRoundClean(trVal, 2);
       }
      } else if (string.Equals(modelId, "gpt-4.1", StringComparison.OrdinalIgnoreCase)
       || string.Equals(modelId, "ft:gpt-4.1", StringComparison.OrdinalIgnoreCase)) {
       if (hasIn && hasOut) {
        info.HasOpenAi41 = true;
        info.OpenAi41InMtok = FtRoundClean(inVal, 2);
        info.OpenAi41OutMtok = FtRoundClean(outVal, 2);
       }
       if (hasTrain) {
        info.HasOpenAi41 = true;
        info.OpenAi41TrainMtok = FtRoundClean(trVal, 2);
       }
      }
     } else if (string.Equals(provId, "mistral", StringComparison.OrdinalIgnoreCase)) {
      if (string.Equals(modelId, "mistral-small-latest", StringComparison.OrdinalIgnoreCase)
       || string.Equals(modelId, "ministral-8b", StringComparison.OrdinalIgnoreCase)) {
       if (hasIn && hasOut && (!info.HasMistral || string.Equals(modelId, "mistral-small-latest", StringComparison.OrdinalIgnoreCase))) {
        info.HasMistral = true;
        info.MistralInMtok = FtRoundClean(inVal, 2);
        info.MistralOutMtok = FtRoundClean(outVal, 2);
       }
       if (hasTrain) {
        info.HasMistral = true;
        info.MistralTrainMtok = FtRoundClean(trVal, 2);
       }
      }
     }
    }
   }

   if (info.HasOpenAi41Mini || info.HasOpenAi41 || info.HasMistral) {
    info.Ok = true;
    var parts = new List<string>(3);
    if (info.HasOpenAi41Mini) {
     parts.Add("4.1-mini $" + info.OpenAi41MiniInMtok.ToString("0.##", CultureInfo.InvariantCulture) + "/$" + info.OpenAi41MiniOutMtok.ToString("0.##", CultureInfo.InvariantCulture) + "M");
    }
    if (info.HasOpenAi41) {
     parts.Add("4.1 $" + info.OpenAi41InMtok.ToString("0.##", CultureInfo.InvariantCulture) + "/$" + info.OpenAi41OutMtok.ToString("0.##", CultureInfo.InvariantCulture) + "M");
    }
    if (info.HasMistral) {
     parts.Add("mistral $" + info.MistralInMtok.ToString("0.##", CultureInfo.InvariantCulture) + "/$" + info.MistralOutMtok.ToString("0.##", CultureInfo.InvariantCulture) + "M");
    }
    info.Detail = FtCleanText(string.Join(" | ", parts.ToArray()), 64);
   }
  } catch (Exception) {
   info.Ok = false;
   info.Detail = "";
  }
  return info;
 }

 static Dictionary<string, FtPriorItem> ParseExistingFineTuneCache(string existingRaw) {
  var map = new Dictionary<string, FtPriorItem>(32, StringComparer.OrdinalIgnoreCase);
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
    string id = FtCleanText(FtGetDictString(row, "id"), 40);
    if (string.IsNullOrEmpty(id)) continue;
    object fvObj;
    bool ffd = row.TryGetValue("ffd_verified", out fvObj) && FtParseBool(fvObj);
    map[id] = new FtPriorItem {
     LatestVersion = FtCleanText(FtGetDictString(row, "latest_version"), 40),
     ReleasedAt = FtNormalizeIsoTimestamp(FtGetDictString(row, "released_at")),
     FfdVerified = ffd
    };
   }
  } catch (Exception) {
   map.Clear();
  }
  return map;
 }

 internal static string BuildFineTuneServerlessJson(
  Dictionary<string, FtReleaseInfo> liveAtoms,
  FtGenAiPriceInfo genAiInfo,
  string gpuPricesRaw,
  HashSet<string> ffdHosts,
  string existingCacheRaw,
  decimal usdCny) {
  var priorMap = ParseExistingFineTuneCache(existingCacheRaw);

  decimal safeFx = (usdCny >= FtMinUsdCny && usdCny <= FtMaxUsdCny)
   ? FtRoundClean(usdCny, 4)
   : FtFallbackUsdCny;

  FtReleaseInfo unslothRel = null;
  FtReleaseInfo llamaRel = null;
  FtReleaseInfo axolotlRel = null;
  if (liveAtoms != null) {
   liveAtoms.TryGetValue("unsloth", out unslothRel);
   liveAtoms.TryGetValue("llama_factory", out llamaRel);
   liveAtoms.TryGetValue("axolotl", out axolotlRel);
  }

  bool okUnsloth = unslothRel != null && unslothRel.Ok;
  bool okLlama = llamaRel != null && llamaRel.Ok;
  bool okAxolotl = axolotlRel != null && axolotlRel.Ok;
  bool okGenAi = genAiInfo != null && genAiInfo.Ok;

  int liveSourcesOk = (okUnsloth ? 1 : 0) + (okLlama ? 1 : 0) + (okAxolotl ? 1 : 0) + (okGenAi ? 1 : 0);

  // All remote sources failed and a valid prior cache exists -> return null to preserve cache
  if (liveSourcesOk == 0 && priorMap.Count > 0) {
   return null;
  }

  var podRefs = ParseFineTuneGpuPodRefs(gpuPricesRaw, safeFx);
  string nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

  var items = new List<FtServerlessItem>(ftCatalog.Length);
  int catSls = 0, catManaged = 0, catOss = 0;
  int liveVerifiedItems = 0, freeTierCount = 0, cnFriendlyCount = 0;

  for (int i = 0; i < ftCatalog.Length; i++) {
   var spec = ftCatalog[i];
   string safeUrl = FtSanitizeHttpsUrl(spec.Url);
   if (string.IsNullOrEmpty(safeUrl)) continue;

   FtPriorItem prior = null;
   priorMap.TryGetValue(spec.Id, out prior);

   string latestVersion = "";
   string releasedAt = "";
   bool liveVerified = false;
   decimal trainUsd = spec.TrainUsd1mTok;

   if (!string.IsNullOrEmpty(spec.AtomKey)) {
    FtReleaseInfo rel = null;
    if (liveAtoms != null) liveAtoms.TryGetValue(spec.AtomKey, out rel);
    if (rel != null && rel.Ok) {
     latestVersion = FtCleanText(rel.Version, 36);
     releasedAt = FtNormalizeIsoTimestamp(rel.ReleasedAt);
     liveVerified = true;
    } else if (prior != null) {
     latestVersion = FtCleanText(prior.LatestVersion, 36);
     releasedAt = FtNormalizeIsoTimestamp(prior.ReleasedAt);
    }
   } else if (!string.IsNullOrEmpty(spec.GenAiKey)) {
    if (okGenAi) {
     if (string.Equals(spec.GenAiKey, "openai_41_mini", StringComparison.Ordinal) && genAiInfo.HasOpenAi41Mini) {
      if (genAiInfo.OpenAi41MiniTrainMtok > 0m) trainUsd = genAiInfo.OpenAi41MiniTrainMtok;
      latestVersion = "\u63a8\u7406 $" + genAiInfo.OpenAi41MiniInMtok.ToString("0.##", CultureInfo.InvariantCulture) + "/$" + genAiInfo.OpenAi41MiniOutMtok.ToString("0.##", CultureInfo.InvariantCulture) + "M";
      releasedAt = nowIso;
      liveVerified = true;
     } else if (string.Equals(spec.GenAiKey, "openai_41", StringComparison.Ordinal) && genAiInfo.HasOpenAi41) {
      if (genAiInfo.OpenAi41TrainMtok > 0m) trainUsd = genAiInfo.OpenAi41TrainMtok;
      latestVersion = "\u63a8\u7406 $" + genAiInfo.OpenAi41InMtok.ToString("0.##", CultureInfo.InvariantCulture) + "/$" + genAiInfo.OpenAi41OutMtok.ToString("0.##", CultureInfo.InvariantCulture) + "M";
      releasedAt = nowIso;
      liveVerified = true;
     } else if (string.Equals(spec.GenAiKey, "mistral_ft", StringComparison.Ordinal) && genAiInfo.HasMistral) {
      if (genAiInfo.MistralTrainMtok > 0m) trainUsd = genAiInfo.MistralTrainMtok;
      latestVersion = "\u63a8\u7406 $" + genAiInfo.MistralInMtok.ToString("0.##", CultureInfo.InvariantCulture) + "/$" + genAiInfo.MistralOutMtok.ToString("0.##", CultureInfo.InvariantCulture) + "M";
      releasedAt = nowIso;
      liveVerified = true;
     }
    } else if (prior != null) {
     latestVersion = FtCleanText(prior.LatestVersion, 36);
     releasedAt = FtNormalizeIsoTimestamp(prior.ReleasedAt);
    }
   }

   decimal matchedPodCnyHr = podRefs.gpu_24g_cny_hr;
   if (spec.PodVramTier >= 80) matchedPodCnyHr = podRefs.gpu_80g_cny_hr;
   else if (spec.PodVramTier >= 48) matchedPodCnyHr = podRefs.gpu_48g_cny_hr;

   decimal usdPerSec = FtRoundClean(spec.UsdPerSec, 6);
   decimal usdPerHrEquiv = usdPerSec > 0m ? FtRoundClean(usdPerSec * 3600m, 2) : 0m;
   decimal cnyPerHrEquiv = usdPerHrEquiv > 0m ? FtRoundClean(usdPerHrEquiv * safeFx, 2) : 0m;
   decimal breakevenHrs = (string.Equals(spec.Category, FtCatServerlessGpu, StringComparison.Ordinal) && cnyPerHrEquiv > 0m)
    ? ComputeServerlessBreakevenHrsPerDay(cnyPerHrEquiv, matchedPodCnyHr)
    : 0m;

   decimal cleanTrainUsd = FtRoundClean(trainUsd, 2);
   decimal cleanTrainCny = cleanTrainUsd > 0m ? FtRoundClean(cleanTrainUsd * safeFx, 2) : 0m;

   bool ffdVerified = FtMatchesFfdHosts(spec, ffdHosts);
   if (!ffdVerified && (ffdHosts == null || ffdHosts.Count == 0) && prior != null) {
    ffdVerified = prior.FfdVerified;
   }

   if (string.Equals(spec.Category, FtCatServerlessGpu, StringComparison.Ordinal)) catSls++;
   else if (string.Equals(spec.Category, FtCatManagedFineTune, StringComparison.Ordinal)) catManaged++;
   else if (string.Equals(spec.Category, FtCatOssFineTune, StringComparison.Ordinal)) catOss++;

   if (liveVerified) liveVerifiedItems++;
   if (spec.HasFreeTier) freeTierCount++;
   if (spec.CnFriendly) cnFriendlyCount++;

   items.Add(new FtServerlessItem {
    id = spec.Id,
    name = spec.Name,
    vendor = spec.Vendor,
    category = spec.Category,
    gpu_or_model_tier = FtCleanText(spec.GpuOrModelTier, 40),
    vram_gb = spec.VramGb,
    cn_friendly = spec.CnFriendly,
    has_free_tier = spec.HasFreeTier,
    free_credit_usd_mo = FtRoundClean(spec.FreeCreditUsdMo, 2),
    free_note = FtCleanText(spec.FreeNote, 52),
    usd_per_sec = usdPerSec,
    usd_per_hr_equiv = usdPerHrEquiv,
    cny_per_hr_equiv = cnyPerHrEquiv,
    matched_pod_cny_hr = FtRoundClean(matchedPodCnyHr, 2),
    breakeven_hrs_per_day = breakevenHrs,
    train_usd_1m_tok = cleanTrainUsd,
    train_cny_1m_tok = cleanTrainCny,
    latest_version = latestVersion,
    released_at = releasedAt,
    ffd_verified = ffdVerified,
    live_verified = liveVerified,
    quick_cmd = FtCleanText(spec.QuickCmd, 140),
    pitfall_note = FtCleanText(spec.PitfallNote, 68),
    url = safeUrl
   });
  }

  var payload = new FtServerlessRadarPayload {
   updated_at = nowIso,
   usd_cny = safeFx,
   sources = new FtSources {
    unsloth_atom = new FtSourceStatus { ok = okUnsloth, detail = okUnsloth ? unslothRel.Version : "" },
    llama_factory_atom = new FtSourceStatus { ok = okLlama, detail = okLlama ? llamaRel.Version : "" },
    axolotl_atom = new FtSourceStatus { ok = okAxolotl, detail = okAxolotl ? axolotlRel.Version : "" },
    genai_prices = new FtSourceStatus { ok = okGenAi, detail = okGenAi ? FtCleanText(genAiInfo.Detail, 64) : "" }
   },
   pod_refs = podRefs,
   summary = new FtRadarSummary {
    total = items.Count,
    live_sources_ok = liveSourcesOk,
    live_sources_total = 4,
    live_verified_items = liveVerifiedItems,
    free_tier_count = freeTierCount,
    cn_friendly_count = cnFriendlyCount,
    categories = new FtCategoriesSummary {
     serverless_gpu = catSls,
     managed_finetune = catManaged,
     oss_finetune = catOss
    }
   },
   items = items
  };

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  // Progressive trimmer to strictly enforce <= 26,624 bytes (UTF-8 no BOM)
  if (utf8NoBom.GetByteCount(serialized) > FtMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = FtCleanText(payload.items[i].pitfall_note, 42);
    payload.items[i].free_note = FtCleanText(payload.items[i].free_note, 34);
    payload.items[i].quick_cmd = FtCleanText(payload.items[i].quick_cmd, 96);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > FtMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = FtCleanText(payload.items[i].pitfall_note, 24);
    payload.items[i].free_note = FtCleanText(payload.items[i].free_note, 22);
    payload.items[i].quick_cmd = FtCleanText(payload.items[i].quick_cmd, 64);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > FtMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = "";
    payload.items[i].free_note = FtCleanText(payload.items[i].free_note, 18);
    payload.items[i].quick_cmd = FtCleanText(payload.items[i].quick_cmd, 48);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > FtMaxPayloadBytes) {
   return null;
  }

  return serialized;
 }

 static async Task<string> ReadFineTuneBoundedStringAsync(HttpResponseMessage resp, int maxBytes, CancellationToken ct) {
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

 static async Task<string> FetchFineTuneEndpointAsync(HttpClient primary, HttpClient fallback, string url, string accept) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(FtSourceTimeoutSeconds))) {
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
        attemptCts.CancelAfter(TimeSpan.FromSeconds(FtPrimaryAttemptSeconds));
       }
       using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, accept, attemptCts.Token)) {
        if (!resp.IsSuccessStatusCode) {
         if (hasFallback) continue;
         return null;
        }
        return await ReadFineTuneBoundedStringAsync(resp, FtMaxResponseBytes, attemptCts.Token);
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

 static string ReadFineTuneOptionalFile(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   string content = ReadTextReadOnlyShared(path);
   return IsLikelyValidJson(content) ? content : null;
  } catch (Exception) {
   return null;
  }
 }

 internal static async Task<string> BuildFineTuneServerlessJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  string gpuPricesRaw = null;
  HashSet<string> ffdHosts = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = ReadFineTuneOptionalFile(Path.Combine(cacheDir, "live-finetune-serverless.json"));
   gpuPricesRaw = ReadFineTuneOptionalFile(Path.Combine(cacheDir, "live-gpu-prices.json"));
   ffdHosts = FtReadLocalFreeForDevHosts(cacheDir);
  }
  decimal usdCny = ReadFineTuneUsdCny(cacheDir);

  var liveAtoms = new Dictionary<string, FtReleaseInfo>(3, StringComparer.OrdinalIgnoreCase);
  FtGenAiPriceInfo genAiInfo = null;
  var syncLock = new object();
  DateTime nowUtc = DateTime.UtcNow;

  var atomEndpoints = new Tuple<string, string, string>[] {
   Tuple.Create("unsloth", FtUnslothAtomUrl, "unslothai/unsloth"),
   Tuple.Create("llama_factory", FtLlamaFactoryAtomUrl, "hiyouga/LLaMA-Factory"),
   Tuple.Create("axolotl", FtAxolotlAtomUrl, "axolotl-ai-cloud/axolotl")
  };

  using (var gate = new SemaphoreSlim(FtConcurrency, FtConcurrency)) {
   var tasks = new List<Task>(4);
   for (int i = 0; i < atomEndpoints.Length; i++) {
    var ep = atomEndpoints[i];
    tasks.Add(RunThrottledAsync(gate, async () => {
     string xmlRaw = await FetchFineTuneEndpointAsync(primary, fallback, ep.Item2, "application/atom+xml,application/xml,text/xml;q=0.9,*/*;q=0.8");
     if (string.IsNullOrWhiteSpace(xmlRaw)) return;
     var parsed = await Task.Run(() => ParseFineTuneReleaseAtom(xmlRaw, ep.Item3));
     if (parsed != null && parsed.Ok) {
      lock (syncLock) {
       liveAtoms[ep.Item1] = parsed;
      }
     }
    }));
   }

   tasks.Add(RunThrottledAsync(gate, async () => {
    string raw = await FetchFineTuneEndpointAsync(primary, fallback, FtGenAiPricesUrl, "application/json,text/plain;q=0.9,*/*;q=0.8");
    if (string.IsNullOrWhiteSpace(raw)) return;
    var parsed = await Task.Run(() => ParseFineTuneGenAiPrices(raw, nowUtc));
    if (parsed != null && parsed.Ok) {
     lock (syncLock) {
      genAiInfo = parsed;
     }
    }
   }));

   await Task.WhenAll(tasks);
  }

  return await Task.Run(() => BuildFineTuneServerlessJson(liveAtoms, genAiInfo, gpuPricesRaw, ffdHosts, existingRaw, usdCny));
 }

 internal static void SaveFineTuneServerlessCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid finetune-serverless radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > FtMaxPayloadBytes) {
   throw new InvalidDataException("Finetune-serverless radar cache exceeds 26624 byte limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  Directory.CreateDirectory(cacheDir);
  string livePath = Path.Combine(cacheDir, "live-finetune-serverless.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncFineTuneServerlessRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-finetune-serverless.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, FineTuneServerlessTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["finetune-serverless.jsonState"] = "ok";
    data["finetune-serverless.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm");
   }
   return;
  }

  try {
   string payload = await BuildFineTuneServerlessJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > FtMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["finetune-serverless.jsonState"] = "error"; }
    }
    return;
   }
   SaveLiveCache("finetune-serverless.json", payload);
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["finetune-serverless.jsonState"] = "error"; }
   }
  }
 }
}
