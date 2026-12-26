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
 internal static readonly TimeSpan ComfyCreativeTtl = TimeSpan.FromMinutes(240);

 const int CwfMaxPayloadBytes = 26624;
 const int CwfConcurrency = 4;
 const int CwfSourceTimeoutSeconds = 12;
 const int CwfPrimaryAttemptSeconds = 7;
 const int CwfMaxResponseBytes = 6 * 1024 * 1024;
 const int CwfAtomMaxEntries = 6;

 const decimal CwfFallbackUsdCny = 7.25m;
 const decimal CwfMinUsdCny = 6.0m;
 const decimal CwfMaxUsdCny = 8.5m;

 const string CwfCatOpenImage = "open_image";
 const string CwfCatOpenVideo = "open_video";
 const string CwfCatUpscale3dAudio = "upscale_3d_audio";
 const string CwfCatWorkflowEngine = "workflow_engine";

 const string CwfComfyAtomUrl = "https://github.com/comfyanonymous/ComfyUI/releases.atom";
 const string CwfInvokeAtomUrl = "https://github.com/invoke-ai/InvokeAI/releases.atom";
 const string CwfHfImageTrendingUrl = "https://huggingface.co/api/models?pipeline_tag=text-to-image&sort=trendingScore&limit=10";
 const string CwfHfVideoTrendingUrl = "https://huggingface.co/api/models?pipeline_tag=image-to-video&sort=trendingScore&limit=10";

 static readonly TimeSpan cwfRegexTimeout = TimeSpan.FromMilliseconds(500);

 static readonly Regex cwfUsdCnyHeadRegex = new Regex(
  @"""usd_cny""\s*:\s*([0-9]+(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  cwfRegexTimeout);

 static readonly Regex cwfReleaseTagUrlRegex = new Regex(
  @"/releases/tag/([^?#]+)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  cwfRegexTimeout);

 static readonly Regex cwfAtomIdTagRegex = new Regex(
  @"Repository/\d+/(.+)$",
  RegexOptions.Compiled,
  cwfRegexTimeout);

 static readonly Regex cwfRollingTagRegex = new Regex(
  @"^(?:nightly|latest|edge|dev|main|master|continuous|canary|snapshot|alpha|beta)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  cwfRegexTimeout);

 static readonly Regex cwfSemverExtractRegex = new Regex(
  @"(?:^|[/@_-]|v)(\d+\.\d+(?:\.\d+)?(?:-[0-9A-Za-z.-]+)?)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  cwfRegexTimeout);

 static readonly Regex cwfControlCharRegex = new Regex(
  @"[\r\n\t\x00-\x1F\x7F]+",
  RegexOptions.Compiled,
  cwfRegexTimeout);

 public sealed class CwfSourceStatus {
  public bool ok { get; set; }
  public string detail { get; set; }
 }

 public sealed class CwfSources {
  public CwfSourceStatus comfyui_atom { get; set; }
  public CwfSourceStatus invokeai_atom { get; set; }
  public CwfSourceStatus hf_text_to_image { get; set; }
  public CwfSourceStatus hf_image_to_video { get; set; }
 }

 public sealed class CwfGpuBenchmarks {
  public decimal gpu_16gb_cny_hr { get; set; }
  public string gpu_16gb_label { get; set; }
  public decimal gpu_24gb_cny_hr { get; set; }
  public string gpu_24gb_label { get; set; }
  public decimal gpu_48gb_cny_hr { get; set; }
  public string gpu_48gb_label { get; set; }
  public decimal gpu_80gb_cny_hr { get; set; }
  public string gpu_80gb_label { get; set; }
  public decimal gpu_cn_24gb_cny_hr { get; set; }
  public string gpu_cn_24gb_label { get; set; }
 }

 public sealed class CwfApiBenchmarks {
  public decimal image_api_ref_cny { get; set; }
  public string image_api_ref_label { get; set; }
  public decimal video_5s_api_ref_cny { get; set; }
  public string video_5s_api_ref_label { get; set; }
 }

 public sealed class CwfCategoriesSummary {
  public int open_image { get; set; }
  public int open_video { get; set; }
  public int upscale_3d_audio { get; set; }
  public int workflow_engine { get; set; }
 }

 public sealed class CwfRadarSummary {
  public int total { get; set; }
  public int live_sources_ok { get; set; }
  public int live_sources_total { get; set; }
  public int live_verified_items { get; set; }
  public int vram_16g_ready_count { get; set; }
  public int cn_friendly_count { get; set; }
  public decimal lowest_image_cny { get; set; }
  public decimal lowest_video_5s_cny { get; set; }
  public string top_hf_image_model { get; set; }
  public string top_hf_video_model { get; set; }
  public CwfCategoriesSummary categories { get; set; }
 }

 public sealed class CwfWorkflowItem {
  public string id { get; set; }
  public string name { get; set; }
  public string vendor { get; set; }
  public string category { get; set; }
  public int min_vram_gb { get; set; }
  public string rec_gpu_tier { get; set; }
  public decimal matched_gpu_cny_hr { get; set; }
  public int sec_per_output { get; set; }
  public decimal selfhost_cost_per_unit_cny { get; set; }
  public decimal commercial_api_ref_cny { get; set; }
  public decimal save_vs_api_pct { get; set; }
  public string unit_label { get; set; }
  public string trending_hf_model { get; set; }
  public string latest_version { get; set; }
  public string released_at { get; set; }
  public bool cn_friendly { get; set; }
  public bool live_verified { get; set; }
  public string quick_cmd { get; set; }
  public string pitfall_note { get; set; }
  public string url { get; set; }
 }

 public sealed class CwfRadarPayload {
  public string updated_at { get; set; }
  public decimal usd_cny { get; set; }
  public CwfSources sources { get; set; }
  public CwfGpuBenchmarks gpu_refs { get; set; }
  public CwfApiBenchmarks api_refs { get; set; }
  public CwfRadarSummary summary { get; set; }
  public List<CwfWorkflowItem> items { get; set; }
 }

 internal sealed class CwfReleaseInfo {
  public bool Ok;
  public string Version;
  public string ReleasedAt;
  public string ReleaseUrl;
 }

 internal sealed class CwfHfModelEntry {
  public string Id;
  public int Likes;
  public long Downloads;
  public decimal TrendingScore;
  public string TagsJoined;
 }

 internal sealed class CwfHfFeedResult {
  public bool Ok;
  public string TopModelId;
  public List<CwfHfModelEntry> Models;
 }

 sealed class CwfPriorItem {
  public string LatestVersion;
  public string ReleasedAt;
  public string TrendingHfModel;
 }

 sealed class CwfGpuOffer {
  public string Gpu;
  public string Provider;
  public string Region;
  public int VramGb;
  public decimal CnyHr;
 }

 sealed class CwfCatalogSpec {
  public string Id;
  public string Name;
  public string Vendor;
  public string Category;
  public int MinVramGb;
  public string GpuTierKey;
  public int SecPerOutput;
  public string UnitLabel;
  public string ApiRefKind;
  public decimal FallbackApiUsd;
  public string AtomKey;
  public string HfFeedKind;
  public string[] HfKeywords;
  public bool CnFriendly;
  public string QuickCmd;
  public string PitfallNote;
  public string Url;

  public CwfCatalogSpec(
   string id,
   string name,
   string vendor,
   string category,
   int minVramGb,
   string gpuTierKey,
   int secPerOutput,
   string unitLabel,
   string apiRefKind,
   decimal fallbackApiUsd,
   string atomKey,
   string hfFeedKind,
   string[] hfKeywords,
   bool cnFriendly,
   string quickCmd,
   string pitfallNote,
   string url) {
   Id = id;
   Name = name;
   Vendor = vendor;
   Category = category;
   MinVramGb = minVramGb;
   GpuTierKey = gpuTierKey;
   SecPerOutput = secPerOutput;
   UnitLabel = unitLabel;
   ApiRefKind = apiRefKind;
   FallbackApiUsd = fallbackApiUsd;
   AtomKey = atomKey;
   HfFeedKind = hfFeedKind;
   HfKeywords = hfKeywords;
   CnFriendly = cnFriendly;
   QuickCmd = quickCmd;
   PitfallNote = pitfallNote;
   Url = url;
  }
 }

 static readonly CwfCatalogSpec[] cwfCatalog = {
  // ===== 1. open_image (6) =====
  new CwfCatalogSpec(
   "flux1-dev-fp8",
   "FLUX.1-dev FP8 (ComfyUI 1024px)",
   "Black Forest Labs",
   CwfCatOpenImage,
   16, "16GB", 18, "张图", "image", 0.04m,
   "", "image", new string[] { "flux" },
   true,
   "huggingface-cli download Comfy-Org/flux1-dev flux1-dev-fp8.safetensors --local-dir models/checkpoints",
   "FP8 权重约 11.9GB，16G 显存配 --lowvram 稳跑；商用需注意非商业许可限制",
   "https://huggingface.co/black-forest-labs/FLUX.1-dev"),

  new CwfCatalogSpec(
   "flux1-schnell-4step",
   "FLUX.1-schnell 4-Step 极速出图 (Apache-2.0)",
   "Black Forest Labs",
   CwfCatOpenImage,
   12, "16GB", 4, "张图", "image", 0.04m,
   "", "image", new string[] { "schnell", "flux" },
   true,
   "huggingface-cli download Comfy-Org/flux1-schnell flux1-schnell-fp8.safetensors --local-dir models/checkpoints",
   "Apache-2.0 可商用且 4 步出图极快，复杂细节与二次元质感略逊 FLUX.1-dev",
   "https://huggingface.co/black-forest-labs/FLUX.1-schnell"),

  new CwfCatalogSpec(
   "qwen-image-hidream-17b",
   "Qwen-Image / HiDream-I1 17B 中文原生",
   "Qwen / HiDream OSS",
   CwfCatOpenImage,
   24, "24GB", 22, "张图", "image", 0.04m,
   "", "image", new string[] { "qwen-image", "qwen", "hidream" },
   true,
   "huggingface-cli download Qwen/Qwen-Image --local-dir models/diffusion_models/Qwen-Image",
   "中文排版与海报文字渲染极强；17B 全量吃满 24G，建议启用 FP8/GGUF Q4 量化",
   "https://huggingface.co/Qwen"),

  new CwfCatalogSpec(
   "sdxl-illustrious-xl",
   "SDXL / Illustrious-XL 高速动漫写实",
   "Stability AI / OnomaAI",
   CwfCatOpenImage,
   8, "16GB", 5, "张图", "image", 0.035m,
   "", "image", new string[] { "illustrious", "sdxl", "pony" },
   true,
   "huggingface-cli download stabilityai/stable-diffusion-xl-base-1.0 sd_xl_base_1.0.safetensors --local-dir models/checkpoints",
   "生态 LoRA 与 ControlNet 最全、8G 消费卡可跑；默认原生提示词对自然语言不如 FLUX",
   "https://huggingface.co/stabilityai/stable-diffusion-xl-base-1.0"),

  new CwfCatalogSpec(
   "sd35-large",
   "Stable Diffusion 3.5 Large",
   "Stability AI",
   CwfCatOpenImage,
   16, "16GB", 16, "张图", "image", 0.04m,
   "", "image", new string[] { "sd3", "stable-diffusion-3" },
   true,
   "huggingface-cli download stabilityai/stable-diffusion-3.5-large --local-dir models/checkpoints/sd35",
   "T5-XXL 文本编码器占显存，建议换 FP8 编码器防爆显存；年营收超百万美元需商业授权",
   "https://huggingface.co/stabilityai/stable-diffusion-3.5-large"),

  new CwfCatalogSpec(
   "flux-sdxl-lora-train",
   "Flux / SDXL LoRA 角色画风训练 (ai-toolkit 1000步)",
   "Ostris / Kohya OSS",
   CwfCatOpenImage,
   24, "24GB", 1800, "套LoRA", "fixed", 2.00m,
   "", "image", new string[] { "lora", "flux" },
   true,
   "git clone https://github.com/ostris/ai-toolkit.git && cd ai-toolkit && python run.py config/train_lora_flux_24gb.yaml",
   "24G 显存约 30 分钟练完 1000 步；训练集切忌超 30 张杂图，务必打标防过拟合",
   "https://github.com/ostris/ai-toolkit"),

  // ===== 2. open_video (5) =====
  new CwfCatalogSpec(
   "wan22-14b-i2v",
   "Wan 2.2 14B I2V/T2V 720p (5s)",
   "Alibaba Wan OSS",
   CwfCatOpenVideo,
   48, "48GB", 150, "条5s视频", "video", 0.40m,
   "", "video", new string[] { "wan2", "wan-2", "wan2.2", "wan" },
   true,
   "huggingface-cli download Wan-AI/Wan2.2-I2V-A14B --local-dir models/diffusion_models/Wan2.2",
   "720p 81 帧开 SageAttention + FP8 约 2.5 分钟；24G 卡需开 block offload 会翻倍耗时",
   "https://huggingface.co/Wan-AI"),

  new CwfCatalogSpec(
   "wan22-1.3b-lite",
   "Wan 2.2 1.3B 轻量消费卡 (8–12G)",
   "Alibaba Wan OSS",
   CwfCatOpenVideo,
   12, "16GB", 45, "条5s视频", "video", 0.35m,
   "", "video", new string[] { "wan2", "wan" },
   true,
   "huggingface-cli download Wan-AI/Wan2.1-T2V-1.3B --local-dir models/diffusion_models/Wan1.3B",
   "8-12G 消费卡 480p 流畅出片；复杂物理交互与大幅运镜稳定性弱于 14B 旗舰版",
   "https://github.com/Wan-Video/Wan2.2"),

  new CwfCatalogSpec(
   "hunyuan-video-13b",
   "HunyuanVideo 13B 开源旗舰视频",
   "Tencent Hunyuan OSS",
   CwfCatOpenVideo,
   48, "80GB", 95, "条5s视频", "video", 0.40m,
   "", "video", new string[] { "hunyuan" },
   true,
   "huggingface-cli download tencent/HunyuanVideo --local-dir models/diffusion_models/HunyuanVideo",
   "80GB BF16 满血画质最优；支持 ComfyUI 原生节点，GGUF/FP8 可压到 24G 但细节略降",
   "https://github.com/Tencent/HunyuanVideo"),

  new CwfCatalogSpec(
   "ltx-video-realtime",
   "LTX-Video 实时极速生视频",
   "Lightricks OSS",
   CwfCatOpenVideo,
   16, "16GB", 12, "条5s视频", "video", 0.35m,
   "", "video", new string[] { "ltx-2", "ltx-video", "ltx" },
   true,
   "huggingface-cli download Lightricks/LTX-Video --local-dir models/checkpoints/LTX-Video",
   "生成速度比视频播放还快，适合分镜抽卡；写实长提示词需加 detailer 二阶段精修",
   "https://github.com/Lightricks/LTX-Video"),

  new CwfCatalogSpec(
   "skyreels-cogvideox",
   "SkyReels / CogVideoX 短剧工作流",
   "Skywork / Zhipu OSS",
   CwfCatOpenVideo,
   24, "24GB", 110, "条5s视频", "video", 0.40m,
   "", "video", new string[] { "skyreels", "cogvideo", "minimax" },
   true,
   "huggingface-cli download Skywork/SkyReels-V2-DF-14B-540P --local-dir models/diffusion_models/SkyReels",
   "专为人物微表情与无限长镜头短剧优化；建议固定种子并接入首尾帧约束防闪烁",
   "https://github.com/SkyworkAI/SkyReels-V2"),

  // ===== 3. upscale_3d_audio (4) =====
  new CwfCatalogSpec(
   "seedvr2-supir-4k",
   "SeedVR2 / Real-ESRGAN + SUPIR 4K 超分修复",
   "ByteDance / Fanghua OSS",
   CwfCatUpscale3dAudio,
   16, "16GB", 24, "次", "fixed", 0.18m,
   "", "", new string[0],
   true,
   "git clone https://github.com/kijai/ComfyUI-SUPIR.git custom_nodes/ComfyUI-SUPIR",
   "4K 精修务必开启 Tiled VAE 分块解码防 OOM；人像老照片建议降 denoise 防塑胶脸",
   "https://github.com/Fanghua-Yu/SUPIR"),

  new CwfCatalogSpec(
   "hunyuan3d-trellis",
   "Hunyuan3D-2 / Trellis 图生 3D 白模",
   "Tencent / Microsoft OSS",
   CwfCatUpscale3dAudio,
   16, "16GB", 30, "次", "fixed", 0.30m,
   "", "", new string[0],
   true,
   "git clone https://github.com/Tencent/Hunyuan3D-2.git && pip install -r Hunyuan3D-2/requirements.txt",
   "单图 30 秒生成带 PBR 贴图 GLB 模型；输入图先抠净白底可显著减少背面破面",
   "https://github.com/Tencent/Hunyuan3D-2"),

  new CwfCatalogSpec(
   "mmaudio-foley",
   "MMAudio / Foley 视频自动配音效",
   "HKCheng OSS",
   CwfCatUpscale3dAudio,
   12, "16GB", 10, "次", "fixed", 0.08m,
   "", "", new string[0],
   true,
   "git clone https://github.com/kijai/ComfyUI-MMAudio.git custom_nodes/ComfyUI-MMAudio",
   "看视频画面自动合成同步脚步/环境音效；仅 6-8G 显存即可跑，长片需按 8 秒分段拼接",
   "https://github.com/hkchengrex/MMAudio"),

  new CwfCatalogSpec(
   "acestep-yue-music",
   "ACE-Step / YuE 开源 AI 音乐生成",
   "StepFun / HKUST OSS",
   CwfCatUpscale3dAudio,
   16, "16GB", 25, "次", "fixed", 0.12m,
   "", "", new string[0],
   true,
   "pip install git+https://github.com/ace-step/ACE-Step.git && acestep --port 7865",
   "Apache-2.0 开源支持中英人声与伴奏直出；4 分钟完整曲约 25 秒出炉，免 Suno 月费",
   "https://github.com/ace-step/ACE-Step"),

  // ===== 4. workflow_engine (5) =====
  new CwfCatalogSpec(
   "comfyui-oss",
   "ComfyUI (节点式生图视频引擎 开源$0)",
   "Comfy-Org OSS",
   CwfCatWorkflowEngine,
   8, "16GB", 10, "张图", "image", 0.04m,
   "comfyui", "", new string[0],
   true,
   "pip install comfy-cli && comfy install && comfy launch --listen 0.0.0.0",
   "开源生态绝对事实标准，节点图 JSON 可复用可 API 化；装第三方节点前先核对依赖冲突",
   "https://github.com/comfyanonymous/ComfyUI"),

  new CwfCatalogSpec(
   "invokeai-oss",
   "InvokeAI (专业画布工作流 开源$0)",
   "InvokeAI OSS",
   CwfCatWorkflowEngine,
   8, "16GB", 12, "张图", "image", 0.04m,
   "invokeai", "", new string[0],
   true,
   "uvx --from invokeai invokeai-web --root ./invokeai",
   "局部重绘 Unified Canvas 与图层控制极顺手；前沿视频新模型落地节奏略慢于 ComfyUI",
   "https://github.com/invoke-ai/InvokeAI"),

  new CwfCatalogSpec(
   "runninghub-liblib-seaart",
   "RunningHub / LiblibAI / SeaArt 在线免部署 ComfyUI",
   "RunningHub / LiblibAI",
   CwfCatWorkflowEngine,
   0, "cloud_24g", 25, "张图", "image", 0.04m,
   "", "", new string[0],
   true,
   "curl -s https://www.runninghub.cn/task/openapi/create -H \"Content-Type: application/json\"",
   "国内免显卡打开网页即跑现成工作流并有每日免费算力；重度批量出图单价高于自租裸卡",
   "https://www.runninghub.cn/"),

  new CwfCatalogSpec(
   "siliconflow-fal-comfyui",
   "SiliconFlow / Fal.ai Serverless ComfyUI API",
   "SiliconFlow / Fal.ai",
   CwfCatWorkflowEngine,
   0, "cloud_48g", 18, "张图", "image", 0.04m,
   "", "", new string[0],
   true,
   "curl -X POST https://api.siliconflow.cn/v1/images/generations -H \"Authorization: Bearer $SF_KEY\"",
   "按次弹性无闲置计费，适合低频线上业务与 App 接入；月超 5,000 张转自租 GPU 更省钱",
   "https://fal.ai/pricing"),

  new CwfCatalogSpec(
   "autodl-xiangong-comfyui",
   "AutoDL / 仙宫云 预置 ComfyUI 镜像一键开机",
   "AutoDL / 仙宫云",
   CwfCatWorkflowEngine,
   24, "cn_24gb", 12, "张图", "image", 0.04m,
   "comfyui", "", new string[0],
   true,
   "ssh -CNg -L 8188:127.0.0.1:8188 root@connect.westb.seetacloud.com -p 22000",
   "国内支付宝/微信直充、内置 HuggingFace 镜像加速；用完务必关机释放算力防空跑扣费",
   "https://www.autodl.com/market/list")
 };

 static decimal CwfRoundClean(decimal value, int decimals) {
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

 static string CwfCleanText(string raw, int maxLen) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  string s;
  try {
   s = cwfControlCharRegex.Replace(raw, " ").Trim();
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

 static bool CwfTryParseDecimal(object raw, out decimal value) {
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

 static int CwfParseInt(object raw, int fallback) {
  if (raw == null) return fallback;
  if (raw is int) return (int)raw;
  if (raw is long) {
   long lv = (long)raw;
   if (lv >= int.MinValue && lv <= int.MaxValue) return (int)lv;
   return fallback;
  }
  decimal dv;
  if (CwfTryParseDecimal(raw, out dv)) {
   decimal r = Math.Round(dv, 0, MidpointRounding.AwayFromZero);
   if (r >= int.MinValue && r <= int.MaxValue) return (int)r;
  }
  return fallback;
 }

 static long CwfParseLong(object raw, long fallback) {
  if (raw == null) return fallback;
  if (raw is long) return (long)raw;
  if (raw is int) return (int)raw;
  decimal dv;
  if (CwfTryParseDecimal(raw, out dv)) {
   decimal r = Math.Round(dv, 0, MidpointRounding.AwayFromZero);
   if (r >= long.MinValue && r <= long.MaxValue) return (long)r;
  }
  return fallback;
 }

 static bool CwfParseBool(object raw) {
  if (raw == null) return false;
  if (raw is bool) return (bool)raw;
  string s = Convert.ToString(raw, CultureInfo.InvariantCulture);
  if (string.IsNullOrWhiteSpace(s)) return false;
  s = s.Trim();
  return string.Equals(s, "true", StringComparison.OrdinalIgnoreCase) || s == "1";
 }

 static string CwfGetDictString(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return "";
  return Convert.ToString(obj, CultureInfo.InvariantCulture) ?? "";
 }

 static string CwfSanitizeHttpsUrl(string rawUrl) {
  if (string.IsNullOrWhiteSpace(rawUrl)) return "";
  Uri parsed;
  if (Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out parsed) && IsSafeHttpsUri(parsed)) {
   return parsed.AbsoluteUri;
  }
  return "";
 }

 static string CwfNormalizeIsoTimestamp(string raw) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  DateTimeOffset dt;
  if (DateTimeOffset.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt)) {
   return dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  }
  return CwfCleanText(raw, 24);
 }

 static bool CwfTryReadUsdCnyFromFxFile(string path, out decimal rate) {
  rate = 0m;
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
  try {
   string raw = ReadTextReadOnlyShared(path);
   if (!IsLikelyValidJson(raw)) return false;
   var root = Codec().DeserializeObject(raw) as Dictionary<string, object>;
   if (root == null) return false;

   object topObj;
   decimal parsed;
   if (root.TryGetValue("usd_cny", out topObj) && CwfTryParseDecimal(topObj, out parsed)) {
    if (parsed >= CwfMinUsdCny && parsed <= CwfMaxUsdCny) {
     rate = CwfRoundClean(parsed, 4);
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
      if (!string.Equals(CwfGetDictString(cur, "code").Trim(), "USD", StringComparison.OrdinalIgnoreCase)) continue;
      object cnyObj;
      if (cur.TryGetValue("cny_per_unit", out cnyObj) && CwfTryParseDecimal(cnyObj, out parsed)) {
       if (parsed >= CwfMinUsdCny && parsed <= CwfMaxUsdCny) {
        rate = CwfRoundClean(parsed, 4);
        return true;
       }
      }
      object upcObj;
      decimal upc;
      if (cur.TryGetValue("units_per_cny", out upcObj) && CwfTryParseDecimal(upcObj, out upc) && upc > 0.05m) {
       decimal inv = 1m / upc;
       if (inv >= CwfMinUsdCny && inv <= CwfMaxUsdCny) {
        rate = CwfRoundClean(inv, 4);
        return true;
       }
      }
     }
    }
   }
  } catch (Exception) { }
  return false;
 }

 static bool CwfTryReadUsdCnyFromHead(string path, out decimal rate) {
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
    var m = cwfUsdCnyHeadRegex.Match(head);
    decimal parsed;
    if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)) {
     if (parsed >= CwfMinUsdCny && parsed <= CwfMaxUsdCny) {
      rate = CwfRoundClean(parsed, 4);
      return true;
     }
    }
   } catch (RegexMatchTimeoutException) { }
  } catch (Exception) { }
  return false;
 }

 internal static decimal ReadComfyCreativeUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return CwfFallbackUsdCny;
  decimal rate;
  if (CwfTryReadUsdCnyFromFxFile(Path.Combine(cacheDir, "live-fx-payment.json"), out rate)) {
   return rate;
  }
  if (CwfTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-sms-prices.json"), out rate)) {
   return rate;
  }
  if (CwfTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-model-radar.json"), out rate)) {
   return rate;
  }
  return CwfFallbackUsdCny;
 }

 internal static CwfGpuBenchmarks ParseComfyCreativeGpuBenchmarks(string gpuRaw) {
  var bench = new CwfGpuBenchmarks {
   gpu_16gb_cny_hr = 0.72m,
   gpu_16gb_label = "16G/24G 云卡基准",
   gpu_24gb_cny_hr = 1.05m,
   gpu_24gb_label = "RTX 3090/4090 24GB 基准",
   gpu_48gb_cny_hr = 1.98m,
   gpu_48gb_label = "L40S / A6000 48GB 基准",
   gpu_80gb_cny_hr = 3.50m,
   gpu_80gb_label = "A100 80GB 基准",
   gpu_cn_24gb_cny_hr = 1.38m,
   gpu_cn_24gb_label = "AutoDL / 仙宫云 24GB 基准"
  };

  if (string.IsNullOrWhiteSpace(gpuRaw) || !IsLikelyValidJson(gpuRaw)) return bench;

  var allOffers = new List<CwfGpuOffer>();
  try {
   var root = Codec().DeserializeObject(gpuRaw) as Dictionary<string, object>;
   if (root == null) return bench;

   object offersObj;
   if (root.TryGetValue("offers", out offersObj)) {
    var offersList = offersObj as IList;
    if (offersList != null) {
     for (int i = 0; i < offersList.Count; i++) {
      var row = offersList[i] as Dictionary<string, object>;
      if (row == null) continue;
      int vram = row.ContainsKey("vram_gb") ? CwfParseInt(row["vram_gb"], 0) : 0;
      if (vram < 12) continue;
      decimal cnyHr = 0m;
      object pObj;
      if (!row.TryGetValue("cny_hr", out pObj) || !CwfTryParseDecimal(pObj, out cnyHr) || cnyHr <= 0.10m || cnyHr > 500m) continue;
      string gpu = CwfCleanText(CwfGetDictString(row, "gpu"), 32);
      string provider = CwfCleanText(CwfGetDictString(row, "provider"), 28);
      string region = CwfCleanText(CwfGetDictString(row, "region"), 16).ToLowerInvariant();
      if (string.IsNullOrEmpty(gpu)) continue;
      allOffers.Add(new CwfGpuOffer {
       Gpu = gpu,
       Provider = provider,
       Region = region,
       VramGb = vram,
       CnyHr = CwfRoundClean(cnyHr, 2)
      });
     }
    }
   }

   if (allOffers.Count == 0) {
    object sumObj;
    if (root.TryGetValue("summary_by_gpu", out sumObj)) {
     var sumList = sumObj as IList;
     if (sumList != null) {
      for (int i = 0; i < sumList.Count; i++) {
       var row = sumList[i] as Dictionary<string, object>;
       if (row == null) continue;
       int vram = row.ContainsKey("vram_gb") ? CwfParseInt(row["vram_gb"], 0) : 0;
       if (vram < 12) continue;
       decimal spot = 0m, od = 0m;
       object sObj, oObj;
       if (row.TryGetValue("best_spot_cny_hr", out sObj)) CwfTryParseDecimal(sObj, out spot);
       if (row.TryGetValue("best_ondemand_cny_hr", out oObj)) CwfTryParseDecimal(oObj, out od);
       decimal best = 0m;
       if (spot > 0.10m && od > 0.10m) best = spot < od ? spot : od;
       else if (spot > 0.10m) best = spot;
       else if (od > 0.10m) best = od;
       if (best <= 0.10m) continue;
       string gpu = CwfCleanText(CwfGetDictString(row, "gpu"), 32);
       string provider = CwfCleanText(CwfGetDictString(row, "best_provider"), 28);
       allOffers.Add(new CwfGpuOffer {
        Gpu = gpu,
        Provider = provider,
        Region = "",
        VramGb = vram,
        CnyHr = CwfRoundClean(best, 2)
       });
      }
     }
    }
   }
  } catch (Exception) {
   return bench;
  }

  if (allOffers.Count == 0) return bench;

  CwfGpuOffer best16 = null;
  CwfGpuOffer best24 = null;
  CwfGpuOffer best48 = null;
  CwfGpuOffer best80 = null;
  CwfGpuOffer bestCn24 = null;

  for (int i = 0; i < allOffers.Count; i++) {
   var o = allOffers[i];
   if (o.VramGb >= 16) {
    if (best16 == null || o.CnyHr < best16.CnyHr) best16 = o;
   }
   if (o.VramGb >= 24) {
    if (best24 == null || o.CnyHr < best24.CnyHr) best24 = o;
    if (string.Equals(o.Region, "cn", StringComparison.OrdinalIgnoreCase)) {
     if (bestCn24 == null || o.CnyHr < bestCn24.CnyHr) bestCn24 = o;
    }
   }
   if (o.VramGb >= 48) {
    if (best48 == null || o.CnyHr < best48.CnyHr) best48 = o;
   }
   if (o.VramGb >= 80) {
    if (best80 == null || o.CnyHr < best80.CnyHr) best80 = o;
   }
  }

  if (best16 != null) {
   bench.gpu_16gb_cny_hr = best16.CnyHr;
   bench.gpu_16gb_label = CwfCleanText(best16.Gpu + " (" + best16.Provider + ")", 40);
  }
  if (best24 != null) {
   bench.gpu_24gb_cny_hr = best24.CnyHr;
   bench.gpu_24gb_label = CwfCleanText(best24.Gpu + " (" + best24.Provider + ")", 40);
  }
  if (best48 != null) {
   bench.gpu_48gb_cny_hr = best48.CnyHr;
   bench.gpu_48gb_label = CwfCleanText(best48.Gpu + " (" + best48.Provider + ")", 40);
  }
  if (best80 != null) {
   bench.gpu_80gb_cny_hr = best80.CnyHr;
   bench.gpu_80gb_label = CwfCleanText(best80.Gpu + " (" + best80.Provider + ")", 40);
  }
  if (bestCn24 != null) {
   bench.gpu_cn_24gb_cny_hr = bestCn24.CnyHr;
   bench.gpu_cn_24gb_label = CwfCleanText(bestCn24.Gpu + " (" + bestCn24.Provider + ")", 40);
  }

  return bench;
 }

 internal static CwfApiBenchmarks ParseComfyCreativeApiBenchmarks(string mediaRaw, decimal usdCny) {
  decimal safeFx = (usdCny >= CwfMinUsdCny && usdCny <= CwfMaxUsdCny) ? usdCny : CwfFallbackUsdCny;
  var bench = new CwfApiBenchmarks {
   image_api_ref_cny = CwfRoundClean(0.04m * safeFx, 4),
   image_api_ref_label = "商业文生图 API 中位基准 (FLUX 1.1 Pro / Imagen 4)",
   video_5s_api_ref_cny = CwfRoundClean(0.40m * safeFx, 4),
   video_5s_api_ref_label = "商业 5s 视频 API 中位基准 (Runway / Kling / Luma)"
  };

  if (string.IsNullOrWhiteSpace(mediaRaw) || !IsLikelyValidJson(mediaRaw)) return bench;

  try {
   var root = Codec().DeserializeObject(mediaRaw) as Dictionary<string, object>;
   if (root == null) return bench;
   object itemsObj;
   if (!root.TryGetValue("items", out itemsObj)) return bench;
   var list = itemsObj as IList;
   if (list == null || list.Count == 0) return bench;

   var imgPrices = new List<Tuple<decimal, string>>();
   var vidPrices = new List<Tuple<decimal, string>>();

   for (int i = 0; i < list.Count; i++) {
    var row = list[i] as Dictionary<string, object>;
    if (row == null) continue;
    object freeObj;
    if (row.TryGetValue("is_free", out freeObj) && CwfParseBool(freeObj)) continue;
    string mod = CwfGetDictString(row, "modality").Trim().ToLowerInvariant();
    string name = CwfCleanText(CwfGetDictString(row, "name"), 36);
    if (mod == "image") {
     decimal cny = 0m;
     object uObj;
     if (row.TryGetValue("unit_cny", out uObj) && CwfTryParseDecimal(uObj, out cny) && cny >= 0.05m && cny <= 10m) {
      imgPrices.Add(Tuple.Create(CwfRoundClean(cny, 4), name));
     }
    } else if (mod == "video") {
     decimal norm5s = 0m;
     object nObj;
     if (row.TryGetValue("norm_cny", out nObj) && CwfTryParseDecimal(nObj, out norm5s) && norm5s >= 0.20m && norm5s <= 50m) {
      vidPrices.Add(Tuple.Create(CwfRoundClean(norm5s, 4), name));
     }
    }
   }

   if (imgPrices.Count > 0) {
    imgPrices.Sort(delegate(Tuple<decimal, string> a, Tuple<decimal, string> b) {
     return a.Item1.CompareTo(b.Item1);
    });
    var med = imgPrices[imgPrices.Count / 2];
    bench.image_api_ref_cny = med.Item1;
    bench.image_api_ref_label = CwfCleanText("商业图 API 中位 (" + med.Item2 + ")", 44);
   }

   if (vidPrices.Count > 0) {
    vidPrices.Sort(delegate(Tuple<decimal, string> a, Tuple<decimal, string> b) {
     return a.Item1.CompareTo(b.Item1);
    });
    var med = vidPrices[vidPrices.Count / 2];
    bench.video_5s_api_ref_cny = med.Item1;
    bench.video_5s_api_ref_label = CwfCleanText("商业 5s 视频 API 中位 (" + med.Item2 + ")", 44);
   }
  } catch (Exception) { }

  return bench;
 }

 static bool CwfIsRollingTag(string tag) {
  if (string.IsNullOrWhiteSpace(tag)) return true;
  try {
   return cwfRollingTagRegex.IsMatch(tag.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static string CwfNormalizeReleaseTag(string rawTag) {
  string cleaned = CwfCleanText(rawTag, 36);
  if (string.IsNullOrEmpty(cleaned)) return "";
  try {
   var m = cwfSemverExtractRegex.Match(cleaned);
   if (m.Success) {
    return "v" + m.Groups[1].Value;
   }
  } catch (RegexMatchTimeoutException) { }
  return cleaned;
 }

 static string CwfExtractReleaseVersion(string releaseUrl, string entryId, string entryTitle) {
  if (!string.IsNullOrEmpty(releaseUrl)) {
   try {
    var m = cwfReleaseTagUrlRegex.Match(releaseUrl);
    if (m.Success) {
     string rawTag = m.Groups[1].Value;
     try { rawTag = Uri.UnescapeDataString(rawTag); } catch (Exception) { }
     string norm = CwfNormalizeReleaseTag(rawTag);
     if (!string.IsNullOrEmpty(norm)) return norm;
    }
   } catch (RegexMatchTimeoutException) { }
  }
  if (!string.IsNullOrEmpty(entryId)) {
   try {
    var m = cwfAtomIdTagRegex.Match(entryId);
    if (m.Success) {
     string norm = CwfNormalizeReleaseTag(m.Groups[1].Value);
     if (!string.IsNullOrEmpty(norm)) return norm;
    }
   } catch (RegexMatchTimeoutException) { }
  }
  return CwfNormalizeReleaseTag(entryTitle);
 }

 internal static CwfReleaseInfo ParseComfyCreativeReleaseAtom(string xmlRaw, string fallbackRepo) {
  var result = new CwfReleaseInfo { Ok = false, Version = "", ReleasedAt = "", ReleaseUrl = "" };
  if (string.IsNullOrWhiteSpace(xmlRaw)) return result;

  try {
   var settings = new XmlReaderSettings {
    DtdProcessing = DtdProcessing.Prohibit,
    XmlResolver = null,
    MaxCharactersInDocument = 8000000,
    IgnoreComments = true,
    IgnoreWhitespace = true
   };

   CwfReleaseInfo firstCandidate = null;
   CwfReleaseInfo preferredCandidate = null;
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

      string safeLink = CwfSanitizeHttpsUrl(linkHref);
      if (string.IsNullOrEmpty(safeLink) && !string.IsNullOrEmpty(fallbackRepo)) {
       safeLink = CwfSanitizeHttpsUrl("https://github.com/" + fallbackRepo + "/releases");
      }
      string version = CwfExtractReleaseVersion(safeLink, entryId, title);
      string normDate = CwfNormalizeIsoTimestamp(updated);

      if (!string.IsNullOrEmpty(version)) {
       var cand = new CwfReleaseInfo {
        Ok = true,
        Version = version,
        ReleasedAt = normDate,
        ReleaseUrl = safeLink
       };
       if (firstCandidate == null) firstCandidate = cand;
       bool isPrerelease = version.IndexOf("-alpha", StringComparison.OrdinalIgnoreCase) >= 0
        || version.IndexOf("-beta", StringComparison.OrdinalIgnoreCase) >= 0
        || version.IndexOf("-rc", StringComparison.OrdinalIgnoreCase) >= 0
        || version.IndexOf("-canary", StringComparison.OrdinalIgnoreCase) >= 0
        || version.IndexOf("-next", StringComparison.OrdinalIgnoreCase) >= 0;
       if (preferredCandidate == null && !CwfIsRollingTag(version) && !isPrerelease) {
        preferredCandidate = cand;
        break;
       }
      }
      if (entriesSeen >= CwfAtomMaxEntries) break;
     }
    }
   }

   if (preferredCandidate != null) return preferredCandidate;
   if (firstCandidate != null) return firstCandidate;
  } catch (Exception) { }

  return result;
 }

 internal static CwfHfFeedResult ParseComfyCreativeHfTrending(string jsonRaw) {
  var result = new CwfHfFeedResult {
   Ok = false,
   TopModelId = "",
   Models = new List<CwfHfModelEntry>()
  };
  if (string.IsNullOrWhiteSpace(jsonRaw) || !IsLikelyValidJson(jsonRaw)) return result;

  try {
   var arr = Codec().DeserializeObject(jsonRaw) as IList;
   if (arr == null || arr.Count == 0) return result;

   for (int i = 0; i < arr.Count && result.Models.Count < 10; i++) {
    var row = arr[i] as Dictionary<string, object>;
    if (row == null) continue;
    string id = CwfCleanText(CwfGetDictString(row, "id"), 80);
    if (string.IsNullOrEmpty(id)) {
     id = CwfCleanText(CwfGetDictString(row, "modelId"), 80);
    }
    if (string.IsNullOrEmpty(id)) continue;

    int likes = row.ContainsKey("likes") ? CwfParseInt(row["likes"], 0) : 0;
    long downloads = row.ContainsKey("downloads") ? CwfParseLong(row["downloads"], 0L) : 0L;
    decimal score = 0m;
    object scoreObj;
    if (row.TryGetValue("trendingScore", out scoreObj)) {
     CwfTryParseDecimal(scoreObj, out score);
    }

    var sbTags = new StringBuilder();
    object tagsObj;
    if (row.TryGetValue("tags", out tagsObj)) {
     var tagList = tagsObj as IList;
     if (tagList != null) {
      for (int t = 0; t < tagList.Count; t++) {
       string ts = Convert.ToString(tagList[t], CultureInfo.InvariantCulture);
       if (!string.IsNullOrEmpty(ts)) {
        if (sbTags.Length > 0) sbTags.Append(' ');
        sbTags.Append(ts);
       }
      }
     }
    }

    result.Models.Add(new CwfHfModelEntry {
     Id = id,
     Likes = likes,
     Downloads = downloads,
     TrendingScore = CwfRoundClean(score, 1),
     TagsJoined = sbTags.ToString()
    });
   }

   if (result.Models.Count > 0) {
    result.Ok = true;
    result.TopModelId = result.Models[0].Id;
   }
  } catch (Exception) {
   result.Ok = false;
   result.TopModelId = "";
   result.Models.Clear();
  }

  return result;
 }

 static string CwfPickTrendingHfModel(CwfCatalogSpec spec, CwfHfFeedResult feed) {
  if (spec == null || feed == null || !feed.Ok || feed.Models == null || feed.Models.Count == 0) return "";
  if (spec.HfKeywords != null && spec.HfKeywords.Length > 0) {
   for (int k = 0; k < spec.HfKeywords.Length; k++) {
    string kw = spec.HfKeywords[k];
    if (string.IsNullOrEmpty(kw)) continue;
    for (int m = 0; m < feed.Models.Count; m++) {
     var model = feed.Models[m];
     if (model.Id.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0
      || (!string.IsNullOrEmpty(model.TagsJoined) && model.TagsJoined.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)) {
      return CwfCleanText(model.Id, 68);
     }
    }
   }
  }
  return CwfCleanText(feed.TopModelId, 68);
 }

 static Dictionary<string, CwfPriorItem> ParseExistingComfyCreativeCache(string existingRaw) {
  var map = new Dictionary<string, CwfPriorItem>(32, StringComparer.OrdinalIgnoreCase);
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
    string id = CwfCleanText(CwfGetDictString(row, "id"), 48);
    if (string.IsNullOrEmpty(id)) continue;
    map[id] = new CwfPriorItem {
     LatestVersion = CwfCleanText(CwfGetDictString(row, "latest_version"), 36),
     ReleasedAt = CwfNormalizeIsoTimestamp(CwfGetDictString(row, "released_at")),
     TrendingHfModel = CwfCleanText(CwfGetDictString(row, "trending_hf_model"), 68)
    };
   }
  } catch (Exception) {
   map.Clear();
  }
  return map;
 }

 static void CwfResolveGpuTier(
  string tierKey,
  CwfGpuBenchmarks gpuRefs,
  out string tierLabel,
  out decimal gpuCnyHr) {
  if (string.Equals(tierKey, "16GB", StringComparison.Ordinal)) {
   tierLabel = "16GB (" + gpuRefs.gpu_16gb_label + ")";
   gpuCnyHr = gpuRefs.gpu_16gb_cny_hr;
  } else if (string.Equals(tierKey, "24GB", StringComparison.Ordinal)) {
   tierLabel = "24GB (" + gpuRefs.gpu_24gb_label + ")";
   gpuCnyHr = gpuRefs.gpu_24gb_cny_hr;
  } else if (string.Equals(tierKey, "48GB", StringComparison.Ordinal)) {
   tierLabel = "48GB (" + gpuRefs.gpu_48gb_label + ")";
   gpuCnyHr = gpuRefs.gpu_48gb_cny_hr;
  } else if (string.Equals(tierKey, "80GB", StringComparison.Ordinal)) {
   tierLabel = "80GB (" + gpuRefs.gpu_80gb_label + ")";
   gpuCnyHr = gpuRefs.gpu_80gb_cny_hr;
  } else if (string.Equals(tierKey, "cn_24gb", StringComparison.Ordinal)) {
   tierLabel = "国内24GB (" + gpuRefs.gpu_cn_24gb_label + ")";
   gpuCnyHr = gpuRefs.gpu_cn_24gb_cny_hr;
  } else if (string.Equals(tierKey, "cloud_24g", StringComparison.Ordinal)) {
   tierLabel = "在线托管 24G (免部署)";
   decimal hosted = CwfRoundClean(gpuRefs.gpu_24gb_cny_hr * 2.5m, 2);
   gpuCnyHr = hosted > 3.60m ? hosted : 3.60m;
  } else if (string.Equals(tierKey, "cloud_48g", StringComparison.Ordinal)) {
   tierLabel = "Serverless 48G (按次弹性)";
   decimal hosted = CwfRoundClean(gpuRefs.gpu_48gb_cny_hr * 2.2m, 2);
   gpuCnyHr = hosted > 4.80m ? hosted : 4.80m;
  } else {
   tierLabel = "24GB (" + gpuRefs.gpu_24gb_label + ")";
   gpuCnyHr = gpuRefs.gpu_24gb_cny_hr;
  }
  tierLabel = CwfCleanText(tierLabel, 44);
 }

 internal static string BuildComfyCreativeRadarJson(
  CwfReleaseInfo comfyRel,
  CwfReleaseInfo invokeRel,
  CwfHfFeedResult hfImageFeed,
  CwfHfFeedResult hfVideoFeed,
  string gpuPricesRaw,
  string mediaPricesRaw,
  string existingCacheRaw,
  decimal usdCny) {
  var priorMap = ParseExistingComfyCreativeCache(existingCacheRaw);

  decimal safeFx = (usdCny >= CwfMinUsdCny && usdCny <= CwfMaxUsdCny)
   ? CwfRoundClean(usdCny, 4)
   : CwfFallbackUsdCny;

  bool okComfy = comfyRel != null && comfyRel.Ok;
  bool okInvoke = invokeRel != null && invokeRel.Ok;
  bool okHfImg = hfImageFeed != null && hfImageFeed.Ok;
  bool okHfVid = hfVideoFeed != null && hfVideoFeed.Ok;

  int liveSourcesOk = (okComfy ? 1 : 0) + (okInvoke ? 1 : 0) + (okHfImg ? 1 : 0) + (okHfVid ? 1 : 0);

  // If all 4 remote sources fail and a valid prior cache exists, return null to preserve prior cache.
  if (liveSourcesOk == 0 && priorMap.Count > 0) {
   return null;
  }

  var gpuRefs = ParseComfyCreativeGpuBenchmarks(gpuPricesRaw);
  var apiRefs = ParseComfyCreativeApiBenchmarks(mediaPricesRaw, safeFx);

  string nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  var items = new List<CwfWorkflowItem>(cwfCatalog.Length);

  int catImg = 0, catVid = 0, catUp3d = 0, catEng = 0;
  int liveVerifiedItems = 0, vram16ReadyCount = 0, cnFriendlyCount = 0;
  decimal lowestImageCny = decimal.MaxValue;
  decimal lowestVideo5sCny = decimal.MaxValue;

  for (int i = 0; i < cwfCatalog.Length; i++) {
   var spec = cwfCatalog[i];
   string safeUrl = CwfSanitizeHttpsUrl(spec.Url);
   if (string.IsNullOrEmpty(safeUrl)) continue;

   CwfPriorItem prior = null;
   priorMap.TryGetValue(spec.Id, out prior);

   string tierLabel;
   decimal gpuCnyHr;
   CwfResolveGpuTier(spec.GpuTierKey, gpuRefs, out tierLabel, out gpuCnyHr);

   decimal selfHostUnitCny = CwfRoundClean((gpuCnyHr * spec.SecPerOutput) / 3600m, 4);

   decimal commercialRefCny;
   if (string.Equals(spec.ApiRefKind, "image", StringComparison.Ordinal)) {
    commercialRefCny = apiRefs.image_api_ref_cny;
   } else if (string.Equals(spec.ApiRefKind, "video", StringComparison.Ordinal)) {
    commercialRefCny = apiRefs.video_5s_api_ref_cny;
   } else {
    commercialRefCny = CwfRoundClean(spec.FallbackApiUsd * safeFx, 4);
   }

   decimal savePct = 0m;
   if (commercialRefCny > 0m && selfHostUnitCny < commercialRefCny) {
    decimal rawSave = ((commercialRefCny - selfHostUnitCny) / commercialRefCny) * 100m;
    if (rawSave > 99.9m) rawSave = 99.9m;
    if (rawSave < 0m) rawSave = 0m;
    savePct = CwfRoundClean(rawSave, 1);
   }

   string latestVersion = "";
   string releasedAt = "";
   string trendingHfModel = "";
   bool liveVerified = false;

   if (string.Equals(spec.AtomKey, "comfyui", StringComparison.Ordinal)) {
    if (okComfy) {
     latestVersion = CwfCleanText(comfyRel.Version, 36);
     releasedAt = CwfNormalizeIsoTimestamp(comfyRel.ReleasedAt);
     liveVerified = true;
    } else if (prior != null) {
     latestVersion = CwfCleanText(prior.LatestVersion, 36);
     releasedAt = CwfNormalizeIsoTimestamp(prior.ReleasedAt);
    }
   } else if (string.Equals(spec.AtomKey, "invokeai", StringComparison.Ordinal)) {
    if (okInvoke) {
     latestVersion = CwfCleanText(invokeRel.Version, 36);
     releasedAt = CwfNormalizeIsoTimestamp(invokeRel.ReleasedAt);
     liveVerified = true;
    } else if (prior != null) {
     latestVersion = CwfCleanText(prior.LatestVersion, 36);
     releasedAt = CwfNormalizeIsoTimestamp(prior.ReleasedAt);
    }
   }

   if (string.Equals(spec.HfFeedKind, "image", StringComparison.Ordinal)) {
    if (okHfImg) {
     trendingHfModel = CwfPickTrendingHfModel(spec, hfImageFeed);
     if (!string.IsNullOrEmpty(trendingHfModel)) liveVerified = true;
    } else if (prior != null) {
     trendingHfModel = CwfCleanText(prior.TrendingHfModel, 68);
    }
   } else if (string.Equals(spec.HfFeedKind, "video", StringComparison.Ordinal)) {
    if (okHfVid) {
     trendingHfModel = CwfPickTrendingHfModel(spec, hfVideoFeed);
     if (!string.IsNullOrEmpty(trendingHfModel)) liveVerified = true;
    } else if (prior != null) {
     trendingHfModel = CwfCleanText(prior.TrendingHfModel, 68);
    }
   }

   if (liveSourcesOk == 0) {
    liveVerified = false;
   }

   if (string.Equals(spec.Category, CwfCatOpenImage, StringComparison.Ordinal)) catImg++;
   else if (string.Equals(spec.Category, CwfCatOpenVideo, StringComparison.Ordinal)) catVid++;
   else if (string.Equals(spec.Category, CwfCatUpscale3dAudio, StringComparison.Ordinal)) catUp3d++;
   else if (string.Equals(spec.Category, CwfCatWorkflowEngine, StringComparison.Ordinal)) catEng++;

   if (liveVerified) liveVerifiedItems++;
   if (spec.MinVramGb <= 16) vram16ReadyCount++;
   if (spec.CnFriendly) cnFriendlyCount++;

   if (string.Equals(spec.UnitLabel, "张图", StringComparison.Ordinal) && selfHostUnitCny > 0m && selfHostUnitCny < lowestImageCny) {
    lowestImageCny = selfHostUnitCny;
   }
   if (string.Equals(spec.UnitLabel, "条5s视频", StringComparison.Ordinal) && selfHostUnitCny > 0m && selfHostUnitCny < lowestVideo5sCny) {
    lowestVideo5sCny = selfHostUnitCny;
   }

   items.Add(new CwfWorkflowItem {
    id = spec.Id,
    name = spec.Name,
    vendor = spec.Vendor,
    category = spec.Category,
    min_vram_gb = spec.MinVramGb,
    rec_gpu_tier = tierLabel,
    matched_gpu_cny_hr = gpuCnyHr,
    sec_per_output = spec.SecPerOutput,
    selfhost_cost_per_unit_cny = selfHostUnitCny,
    commercial_api_ref_cny = commercialRefCny,
    save_vs_api_pct = savePct,
    unit_label = spec.UnitLabel,
    trending_hf_model = trendingHfModel,
    latest_version = latestVersion,
    released_at = releasedAt,
    cn_friendly = spec.CnFriendly,
    live_verified = liveVerified,
    quick_cmd = CwfCleanText(spec.QuickCmd, 140),
    pitfall_note = CwfCleanText(spec.PitfallNote, 72),
    url = safeUrl
   });
  }

  var payload = new CwfRadarPayload {
   updated_at = nowIso,
   usd_cny = safeFx,
   sources = new CwfSources {
    comfyui_atom = new CwfSourceStatus { ok = okComfy, detail = okComfy ? comfyRel.Version : "" },
    invokeai_atom = new CwfSourceStatus { ok = okInvoke, detail = okInvoke ? invokeRel.Version : "" },
    hf_text_to_image = new CwfSourceStatus { ok = okHfImg, detail = okHfImg ? CwfCleanText(hfImageFeed.TopModelId, 60) : "" },
    hf_image_to_video = new CwfSourceStatus { ok = okHfVid, detail = okHfVid ? CwfCleanText(hfVideoFeed.TopModelId, 60) : "" }
   },
   gpu_refs = gpuRefs,
   api_refs = apiRefs,
   summary = new CwfRadarSummary {
    total = items.Count,
    live_sources_ok = liveSourcesOk,
    live_sources_total = 4,
    live_verified_items = liveVerifiedItems,
    vram_16g_ready_count = vram16ReadyCount,
    cn_friendly_count = cnFriendlyCount,
    lowest_image_cny = lowestImageCny < decimal.MaxValue ? lowestImageCny : 0m,
    lowest_video_5s_cny = lowestVideo5sCny < decimal.MaxValue ? lowestVideo5sCny : 0m,
    top_hf_image_model = okHfImg ? CwfCleanText(hfImageFeed.TopModelId, 68) : "",
    top_hf_video_model = okHfVid ? CwfCleanText(hfVideoFeed.TopModelId, 68) : "",
    categories = new CwfCategoriesSummary {
     open_image = catImg,
     open_video = catVid,
     upscale_3d_audio = catUp3d,
     workflow_engine = catEng
    }
   },
   items = items
  };

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  // Progressive trimmer to strictly enforce <= 26,624 bytes (UTF-8 no BOM)
  if (utf8NoBom.GetByteCount(serialized) > CwfMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = CwfCleanText(payload.items[i].pitfall_note, 48);
    payload.items[i].quick_cmd = CwfCleanText(payload.items[i].quick_cmd, 96);
    payload.items[i].trending_hf_model = CwfCleanText(payload.items[i].trending_hf_model, 48);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > CwfMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = CwfCleanText(payload.items[i].pitfall_note, 28);
    payload.items[i].quick_cmd = CwfCleanText(payload.items[i].quick_cmd, 64);
    payload.items[i].rec_gpu_tier = CwfCleanText(payload.items[i].rec_gpu_tier, 28);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > CwfMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = "";
    payload.items[i].quick_cmd = CwfCleanText(payload.items[i].quick_cmd, 48);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > CwfMaxPayloadBytes) {
   return null;
  }

  return serialized;
 }

 static async Task<string> ReadComfyCreativeBoundedStringAsync(HttpResponseMessage resp, int maxBytes, CancellationToken ct) {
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

 static async Task<string> FetchComfyCreativeFeedAsync(HttpClient primary, HttpClient fallback, string url, string accept) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(CwfSourceTimeoutSeconds))) {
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
        attemptCts.CancelAfter(TimeSpan.FromSeconds(CwfPrimaryAttemptSeconds));
       }
       using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, accept, attemptCts.Token)) {
        if (!resp.IsSuccessStatusCode) {
         if (hasFallback) continue;
         return null;
        }
        return await ReadComfyCreativeBoundedStringAsync(resp, CwfMaxResponseBytes, attemptCts.Token);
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

 static string ReadComfyCreativeOptionalFile(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   string content = ReadTextReadOnlyShared(path);
   return IsLikelyValidJson(content) ? content : null;
  } catch (Exception) {
   return null;
  }
 }

 internal static async Task<string> BuildComfyCreativeRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  string gpuRaw = null;
  string mediaRaw = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = ReadComfyCreativeOptionalFile(Path.Combine(cacheDir, "live-creative-workflows.json"));
   gpuRaw = ReadComfyCreativeOptionalFile(Path.Combine(cacheDir, "live-gpu-prices.json"));
   mediaRaw = ReadComfyCreativeOptionalFile(Path.Combine(cacheDir, "live-media-prices.json"));
  }
  decimal usdCny = ReadComfyCreativeUsdCny(cacheDir);

  CwfReleaseInfo comfyRel = null;
  CwfReleaseInfo invokeRel = null;
  CwfHfFeedResult hfImgFeed = null;
  CwfHfFeedResult hfVidFeed = null;

  const string atomAccept = "application/atom+xml,application/xml,text/xml;q=0.9,*/*;q=0.8";
  const string jsonAccept = "application/json,text/plain;q=0.8,*/*;q=0.5";

  using (var gate = new SemaphoreSlim(CwfConcurrency, CwfConcurrency)) {
   var tasks = new List<Task>(4);
   tasks.Add(RunThrottledAsync(gate, async () => {
    string xmlRaw = await FetchComfyCreativeFeedAsync(primary, fallback, CwfComfyAtomUrl, atomAccept);
    if (!string.IsNullOrWhiteSpace(xmlRaw)) {
     comfyRel = await Task.Run(() => ParseComfyCreativeReleaseAtom(xmlRaw, "comfyanonymous/ComfyUI"));
    }
   }));
   tasks.Add(RunThrottledAsync(gate, async () => {
    string xmlRaw = await FetchComfyCreativeFeedAsync(primary, fallback, CwfInvokeAtomUrl, atomAccept);
    if (!string.IsNullOrWhiteSpace(xmlRaw)) {
     invokeRel = await Task.Run(() => ParseComfyCreativeReleaseAtom(xmlRaw, "invoke-ai/InvokeAI"));
    }
   }));
   tasks.Add(RunThrottledAsync(gate, async () => {
    string raw = await FetchComfyCreativeFeedAsync(primary, fallback, CwfHfImageTrendingUrl, jsonAccept);
    if (!string.IsNullOrWhiteSpace(raw)) {
     hfImgFeed = await Task.Run(() => ParseComfyCreativeHfTrending(raw));
    }
   }));
   tasks.Add(RunThrottledAsync(gate, async () => {
    string raw = await FetchComfyCreativeFeedAsync(primary, fallback, CwfHfVideoTrendingUrl, jsonAccept);
    if (!string.IsNullOrWhiteSpace(raw)) {
     hfVidFeed = await Task.Run(() => ParseComfyCreativeHfTrending(raw));
    }
   }));
   await Task.WhenAll(tasks);
  }

  return await Task.Run(() => BuildComfyCreativeRadarJson(comfyRel, invokeRel, hfImgFeed, hfVidFeed, gpuRaw, mediaRaw, existingRaw, usdCny));
 }

 internal static void SaveComfyCreativeCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid creative-workflows radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > CwfMaxPayloadBytes) {
   throw new InvalidDataException("Creative-workflows radar cache exceeds 26624 byte limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  Directory.CreateDirectory(cacheDir);
  string livePath = Path.Combine(cacheDir, "live-creative-workflows.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncComfyCreativeRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-creative-workflows.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, ComfyCreativeTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["creative-workflows.jsonState"] = "ok";
    data["creative-workflows.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm");
   }
   return;
  }

  try {
   string payload = await BuildComfyCreativeRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > CwfMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["creative-workflows.jsonState"] = "error"; }
    }
    return;
   }
   SaveLiveCache("creative-workflows.json", payload);
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["creative-workflows.jsonState"] = "error"; }
   }
  }
 }
}
