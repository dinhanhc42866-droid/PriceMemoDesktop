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

partial class PriceMemoLive {
 internal static readonly TimeSpan CnBigTechPromoTtl = TimeSpan.FromMinutes(240);

 const int CnBtMaxPayloadBytes = 26624;
 const int CnBtConcurrency = 3;
 const int CnBtSourceTimeoutSeconds = 12;
 const int CnBtPrimaryAttemptSeconds = 7;
 const int CnBtMaxResponseBytes = 2 * 1024 * 1024;

 const decimal CnBtFallbackUsdCny = 7.25m;
 const decimal CnBtMinUsdCny = 6.0m;
 const decimal CnBtMaxUsdCny = 8.5m;

 const string CnBtCatFreePermanent = "free_permanent";
 const string CnBtCatNewUserPack = "new_user_pack";
 const string CnBtCatCacheOffpeak = "cache_offpeak";
 const string CnBtCatCodingPack = "coding_resource_pack";

 const string CnBtHfQwenUrl = "https://huggingface.co/api/models?author=Qwen&sort=likes&direction=-1&limit=10";
 const string CnBtHfDeepSeekUrl = "https://huggingface.co/api/models?author=deepseek-ai&sort=likes&direction=-1&limit=10";
 const string CnBtHfMiniMaxUrl = "https://huggingface.co/api/models?author=MiniMaxAI&sort=likes&direction=-1&limit=10";

 static readonly TimeSpan cnBtRegexTimeout = TimeSpan.FromMilliseconds(500);

 static readonly Regex cnBtUsdCnyHeadRegex = new Regex(
  @"""usd_cny""\s*:\s*([0-9]+(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  cnBtRegexTimeout);

 static readonly Regex cnBtControlCharRegex = new Regex(
  @"[\r\n\t\x00-\x1F\x7F]+",
  RegexOptions.Compiled,
  cnBtRegexTimeout);

 static readonly Regex cnBtNonLlmMediaRegex = new Regex(
  @"(?i)(?:text-to-image|image-to-video|text-to-video|text-to-audio|text-to-speech|automatic-speech-recognition|feature-extraction|image-segmentation|depth-estimation)",
  RegexOptions.Compiled,
  cnBtRegexTimeout);

 static readonly Regex cnBtNonLlmNameRegex = new Regex(
  @"(?i)(?:-image|-video|-music|-tts|-asr|-audio|-whisper|-embedding|-reranker|wan2|flux|sdxl)",
  RegexOptions.Compiled,
  cnBtRegexTimeout);

 static readonly Regex cnBtSafeRepoIdRegex = new Regex(
  @"\A[A-Za-z0-9._-]+/[A-Za-z0-9._-]+\z",
  RegexOptions.Compiled,
  cnBtRegexTimeout);

 public sealed class CnBigTechSourceStatus {
  public bool ok { get; set; }
  public string org { get; set; }
  public int count { get; set; }
  public List<string> top_models { get; set; }
  public int top_likes { get; set; }
 }

 public sealed class CnBigTechSources {
  public CnBigTechSourceStatus qwen_hf { get; set; }
  public CnBigTechSourceStatus deepseek_hf { get; set; }
  public CnBigTechSourceStatus minimax_hf { get; set; }
 }

 public sealed class CnBigTechCategoriesSummary {
  public int free_permanent { get; set; }
  public int new_user_pack { get; set; }
  public int cache_offpeak { get; set; }
  public int coding_resource_pack { get; set; }
 }

 public sealed class CnBigTechSummary {
  public int total { get; set; }
  public int live_sources_ok { get; set; }
  public int live_sources_total { get; set; }
  public int live_verified_items { get; set; }
  public int free_permanent_count { get; set; }
  public int openai_compat_count { get; set; }
  public int max_cache_save_pct { get; set; }
  public int kawang_linked_count { get; set; }
  public CnBigTechCategoriesSummary categories { get; set; }
 }

 public sealed class CnBigTechItem {
  public string id { get; set; }
  public string name { get; set; }
  public string vendor { get; set; }
  public string category { get; set; }
  public List<string> flagship_models { get; set; }
  public string openai_compat_base_url { get; set; }
  public decimal free_tokens_m { get; set; }
  public string free_policy_cn { get; set; }
  public decimal input_cny_1m { get; set; }
  public decimal output_cny_1m { get; set; }
  public decimal cache_hit_cny_1m { get; set; }
  public int batch_discount_pct { get; set; }
  public decimal pack_monthly_cny { get; set; }
  public decimal? kawang_floor_cny { get; set; }
  public bool live_verified { get; set; }
  public string quick_cmd { get; set; }
  public string pitfall_note { get; set; }
  public string url { get; set; }
 }

 public sealed class CnBigTechPayload {
  public string updated_at { get; set; }
  public decimal usd_cny { get; set; }
  public CnBigTechSources sources { get; set; }
  public CnBigTechSummary summary { get; set; }
  public List<CnBigTechItem> items { get; set; }
 }

 internal sealed class CnBtHfModelEntry {
  public string Id;
  public int Likes;
  public int Downloads;
  public string PipelineTag;
  public bool IsLlm;
 }

 internal sealed class CnBtHfOrgResult {
  public bool Ok;
  public string Org;
  public int RawCount;
  public int TopLikes;
  public List<string> TopLlmModels;
 }

 sealed class CnBtPriorItem {
  public List<string> FlagshipModels;
  public decimal? KawangFloorCny;
  public bool LiveVerified;
 }

 sealed class CnBtLocalCrossData {
  public Dictionary<string, decimal> CnAiKawangById;
  public Dictionary<string, decimal> CnAiOfficialMonthlyById;
  public decimal KawangRelayFloorCny;
  public Dictionary<string, int> MaxCacheSaveByVendor;
  public Dictionary<string, int> MaxBatchDiscountByVendor;
  public Dictionary<string, decimal> CodingPlanMonthlyById;
  public int DomesticModelRadarCount;
 }

 sealed class CnBtCatalogSpec {
  public string Id;
  public string Name;
  public string Vendor;
  public string Category;
  public string[] BaseModels;
  public string[] HfOrgs;
  public string OpenAiBaseUrl;
  public decimal FreeTokensM;
  public string FreePolicyCn;
  public decimal InputCny1m;
  public decimal OutputCny1m;
  public decimal CacheHitCny1m;
  public int BatchDiscountPct;
  public decimal PackMonthlyCny;
  public string CnAiId;
  public string CodingPlanId;
  public string DiscountVendorKey;
  public string QuickCmd;
  public string PitfallNote;
  public string Url;

  public CnBtCatalogSpec(
   string id,
   string name,
   string vendor,
   string category,
   string[] baseModels,
   string[] hfOrgs,
   string openAiBaseUrl,
   decimal freeTokensM,
   string freePolicyCn,
   decimal inputCny1m,
   decimal outputCny1m,
   decimal cacheHitCny1m,
   int batchDiscountPct,
   decimal packMonthlyCny,
   string cnAiId,
   string codingPlanId,
   string discountVendorKey,
   string quickCmd,
   string pitfallNote,
   string url) {
   Id = id;
   Name = name;
   Vendor = vendor;
   Category = category;
   BaseModels = baseModels;
   HfOrgs = hfOrgs;
   OpenAiBaseUrl = openAiBaseUrl;
   FreeTokensM = freeTokensM;
   FreePolicyCn = freePolicyCn;
   InputCny1m = inputCny1m;
   OutputCny1m = outputCny1m;
   CacheHitCny1m = cacheHitCny1m;
   BatchDiscountPct = batchDiscountPct;
   PackMonthlyCny = packMonthlyCny;
   CnAiId = cnAiId;
   CodingPlanId = codingPlanId;
   DiscountVendorKey = discountVendorKey;
   QuickCmd = quickCmd;
   PitfallNote = pitfallNote;
   Url = url;
  }
 }

 static readonly CnBtCatalogSpec[] cnBtCatalog = {
  // === Category 1: free_permanent (5) ===
  new CnBtCatalogSpec(
   "zhipu-glm-flash-free",
   "智谱 BigModel GLM-4-Flash / Z1-Flash",
   "智谱 AI BigModel",
   CnBtCatFreePermanent,
   new[] { "glm-4-flash-250414", "glm-z1-flash", "glm-4v-flash" },
   new string[0],
   "https://open.bigmodel.cn/api/paas/v4",
   0m,
   "永久免费不限量（含文本 Flash / 推理 Z1-Flash / 视觉 4V-Flash）",
   0m, 0m, 0m, 0, 0m,
   "glm", "", "zhipu",
   "curl -s https://open.bigmodel.cn/api/paas/v4/chat/completions -H \"Authorization: Bearer <YOUR_API_KEY>\" -H \"Content-Type: application/json\" -d '{\"model\":\"glm-4-flash-250414\",\"messages\":[{\"role\":\"user\",\"content\":\"hi\"}]}'",
   "免费模型并发受账号等级限制（默认 5~20 并发），超限返回 429；实名认证后可提额",
   "https://bigmodel.cn/pricing"),

  new CnBtCatalogSpec(
   "siliconflow-free-9b",
   "硅基流动 SiliconFlow ≤9B 开源模型群",
   "硅基流动 SiliconFlow",
   CnBtCatFreePermanent,
   new[] { "Qwen/Qwen2.5-7B-Instruct", "THUDM/glm-4-9b-chat", "Qwen/Qwen3-8B" },
   new string[0],
   "https://api.siliconflow.cn/v1",
   0m,
   "永久免费不限量（7B/8B/9B 开源文本、Embedding 与 Reranker 多款长期 ¥0）",
   0m, 0m, 0m, 0, 0m,
   "siliconflow", "", "qwen",
   "curl -s https://api.siliconflow.cn/v1/chat/completions -H \"Authorization: Bearer <YOUR_API_KEY>\" -H \"Content-Type: application/json\" -d '{\"model\":\"Qwen/Qwen3-8B\",\"messages\":[{\"role\":\"user\",\"content\":\"hi\"}]}'",
   "免费模型限 RPM/TPM（需完成实名）；部分 Pro/蒸馏旗舰模型仅消耗赠金或充值余额",
   "https://siliconflow.cn/pricing"),

  new CnBtCatalogSpec(
   "baidu-qianfan-ernie-free",
   "百度智能云千帆 ERNIE-Speed / Lite",
   "百度智能云千帆",
   CnBtCatFreePermanent,
   new[] { "ernie-speed-128k", "ernie-lite-8k", "ernie-tiny-8k" },
   new string[0],
   "https://qianfan.baidubce.com/v2",
   0m,
   "永久免费不限量（ERNIE-Speed-128K / Lite-8K 长期 ¥0，兼容 OpenAI V2 接口）",
   0m, 0m, 0m, 0, 0m,
   "wenxin", "", "",
   "curl -s https://qianfan.baidubce.com/v2/chat/completions -H \"Authorization: Bearer <YOUR_API_KEY>\" -H \"Content-Type: application/json\" -d '{\"model\":\"ernie-speed-128k\",\"messages\":[{\"role\":\"user\",\"content\":\"hi\"}]}'",
   "必须使用千帆 V2 Bearer API Key（bce-v3/...）；旧版 AK/SK OAuth 鉴权路径不兼容 OpenAI SDK",
   "https://cloud.baidu.com/doc/WENXINWORKSHOP/s/hlrk4akp7"),

  new CnBtCatalogSpec(
   "tencent-hunyuan-lite-free",
   "腾讯混元 Hunyuan-Lite",
   "腾讯云混元",
   CnBtCatFreePermanent,
   new[] { "hunyuan-lite", "hunyuan-turbos-latest" },
   new string[0],
   "https://api.hunyuan.cloud.tencent.com/v1",
   0m,
   "永久免费不限量（hunyuan-lite 256K 上下文长期 ¥0，默认 5 并发）",
   0m, 0m, 0m, 0, 0m,
   "marvis", "", "",
   "curl -s https://api.hunyuan.cloud.tencent.com/v1/chat/completions -H \"Authorization: Bearer <YOUR_API_KEY>\" -H \"Content-Type: application/json\" -d '{\"model\":\"hunyuan-lite\",\"messages\":[{\"role\":\"user\",\"content\":\"hi\"}]}'",
   "需在混元控制台单独生成 OpenAI 兼容 API Key；256K 长文本稳定但输出速度略慢于 TurboS",
   "https://cloud.tencent.com/document/product/1729/111007"),

  new CnBtCatalogSpec(
   "xfyun-spark-lite-free",
   "讯飞开放平台 Spark-Lite",
   "科大讯飞 iFLYTEK",
   CnBtCatFreePermanent,
   new[] { "lite", "generalv3.5", "4.0Ultra" },
   new string[0],
   "https://spark-api-open.xf-yun.com/v1",
   0m,
   "永久免费不限量（Spark Lite HTTP OpenAI 兼容接口长期 ¥0，个人实名即用）",
   0m, 0m, 0m, 0, 0m,
   "spark", "", "",
   "curl -s https://spark-api-open.xf-yun.com/v1/chat/completions -H \"Authorization: Bearer <YOUR_API_KEY>\" -H \"Content-Type: application/json\" -d '{\"model\":\"lite\",\"messages\":[{\"role\":\"user\",\"content\":\"hi\"}]}'",
   "HTTP Bearer Key 为控制台独立生成的 APIPassword（格式 APIKey:APISecret），非 WebSocket 鉴权串",
   "https://www.xfyun.cn/doc/spark/HTTP%E8%B0%83%E7%94%A8%E6%96%87%E6%A1%A3.html"),

  // === Category 2: new_user_pack (5) ===
  new CnBtCatalogSpec(
   "aliyun-bailian-newuser",
   "阿里云百炼 (新人每模型各赠 100 万 Token)",
   "阿里云百炼 DashScope",
   CnBtCatNewUserPack,
   new[] { "qwen-plus", "qwen-turbo", "qwen-coder-plus" },
   new[] { "qwen" },
   "https://dashscope.aliyuncs.com/compatible-mode/v1",
   10.0m,
   "新人开通百炼后每个主力模型各赠 100 万免费 Token（多模型叠加约 10M+，有效期 90~180 天）",
   0.8m, 2.0m, 0.16m, 50, 0m,
   "qwen", "", "qwen",
   "curl -s https://dashscope.aliyuncs.com/compatible-mode/v1/chat/completions -H \"Authorization: Bearer <YOUR_API_KEY>\" -H \"Content-Type: application/json\" -d '{\"model\":\"qwen-plus\",\"messages\":[{\"role\":\"user\",\"content\":\"hi\"}]}'",
   "免费额度按单个模型独立计算且有有效期，超额后默认自动转按量后付费（可在控制台开「仅用免费额」）",
   "https://help.aliyun.com/zh/model-studio/new-free-quota"),

  new CnBtCatalogSpec(
   "volcengine-ark-daily500k",
   "火山引擎方舟 (豆包/DeepSeek 每日 50 万免额)",
   "字节跳动 火山方舟",
   CnBtCatNewUserPack,
   new[] { "doubao-1-5-pro-32k", "deepseek-r1", "deepseek-v3" },
   new[] { "deepseek" },
   "https://ark.cn-beijing.volces.com/api/v3",
   15.0m,
   "开通「免费模型体验/协作计划」每模型每日 50 万免费 Token（折合月 15M 免额）",
   0.8m, 2.0m, 0.16m, 50, 0m,
   "doubao", "", "bytedance",
   "curl -s https://ark.cn-beijing.volces.com/api/v3/chat/completions -H \"Authorization: Bearer <YOUR_API_KEY>\" -H \"Content-Type: application/json\" -d '{\"model\":\"doubao-1-5-pro-32k-250115\",\"messages\":[{\"role\":\"user\",\"content\":\"hi\"}]}'",
   "免费额度需在控制台「安全体验/协作计划」勾选授权数据回流；生产隐私业务请关闭协作走按量计费",
   "https://www.volcengine.com/docs/82379/1399514"),

  new CnBtCatalogSpec(
   "siliconflow-newuser-14cny",
   "硅基流动 SiliconFlow (实名新人赠 ¥14)",
   "硅基流动 SiliconFlow",
   CnBtCatNewUserPack,
   new[] { "deepseek-ai/DeepSeek-V3", "deepseek-ai/DeepSeek-R1", "Qwen/Qwen3-32B" },
   new[] { "deepseek", "qwen" },
   "https://api.siliconflow.cn/v1",
   7.0m,
   "新用户注册并实名认证赠 ¥14 算力赠金（折合中端模型约 7M 混合 Token，支持满血 DeepSeek）",
   1.0m, 4.0m, 0.25m, 0, 0m,
   "siliconflow", "", "deepseek",
   "curl -s https://api.siliconflow.cn/v1/chat/completions -H \"Authorization: Bearer <YOUR_API_KEY>\" -H \"Content-Type: application/json\" -d '{\"model\":\"deepseek-ai/DeepSeek-V3\",\"messages\":[{\"role\":\"user\",\"content\":\"hi\"}]}'",
   "赠金不可提现且 Pro 高速通道仅支持充值余额扣费；满血 R1 思考 Token 计入输出，注意控长",
   "https://cloud.siliconflow.cn/models"),

  new CnBtCatalogSpec(
   "infini-ai-genstudio-credit",
   "无问芯穹 Infini-AI GenStudio (注册赠算力金)",
   "无问芯穹 Infini-AI",
   CnBtCatNewUserPack,
   new[] { "deepseek-r1", "deepseek-v3", "qwen2.5-72b-instruct" },
   new[] { "deepseek" },
   "https://cloud.infini-ai.com/maas/v1",
   5.0m,
   "实名注册赠新手算力体验金与阶段性百万 Token 免费活动（折合约 5M 混合 Token）",
   1.2m, 4.0m, 0.30m, 0, 0m,
   "", "", "deepseek",
   "curl -s https://cloud.infini-ai.com/maas/v1/chat/completions -H \"Authorization: Bearer <YOUR_API_KEY>\" -H \"Content-Type: application/json\" -d '{\"model\":\"deepseek-v3\",\"messages\":[{\"role\":\"user\",\"content\":\"hi\"}]}'",
   "国产异构芯片推理集群吞吐稳，但赠金通常带 30~90 天有效期；超期未用自动清零",
   "https://cloud.infini-ai.com/genstudio"),

  new CnBtCatalogSpec(
   "stepfun-newuser-credit",
   "阶跃星辰 StepFun 开放平台 (实名赠体验金)",
   "阶跃星辰 StepFun",
   CnBtCatNewUserPack,
   new[] { "step-2-mini", "step-1-flash", "step-1v-8k" },
   new string[0],
   "https://api.stepfun.com/v1",
   5.0m,
   "个人实名认证赠新客体验金（折合 step-1-flash / step-2-mini 约 5M 混合 Token）",
   1.5m, 4.5m, 0.30m, 0, 0m,
   "", "", "",
   "curl -s https://api.stepfun.com/v1/chat/completions -H \"Authorization: Bearer <YOUR_API_KEY>\" -H \"Content-Type: application/json\" -d '{\"model\":\"step-2-mini\",\"messages\":[{\"role\":\"user\",\"content\":\"hi\"}]}'",
   "长上下文与多模态视觉模型单价高于 Flash 档，调用前先核对模型 ID 与每分钟 RPM 限额",
   "https://platform.stepfun.com/docs/pricing/details"),

  // === Category 3: cache_offpeak (5) ===
  new CnBtCatalogSpec(
   "deepseek-official-cache",
   "DeepSeek 官方开放平台 (硬盘缓存 0.1x)",
   "深度求索 DeepSeek",
   CnBtCatCacheOffpeak,
   new[] { "deepseek-chat", "deepseek-reasoner" },
   new[] { "deepseek" },
   "https://api.deepseek.com/v1",
   0m,
   "自动硬盘前缀缓存无需改代码（缓存命中输入低至 ¥0.2/M，直降 90%），无常驻免费额",
   2.0m, 3.0m, 0.20m, 50, 0m,
   "deepseek", "", "deepseek",
   "curl -s https://api.deepseek.com/v1/chat/completions -H \"Authorization: Bearer <YOUR_API_KEY>\" -H \"Content-Type: application/json\" -d '{\"model\":\"deepseek-chat\",\"messages\":[{\"role\":\"user\",\"content\":\"hi\"}]}'",
   "缓存命中按 64-Token 块自动生效，固定系统提示词放最前最省；夜间错峰折扣以官方公告为准",
   "https://api-docs.deepseek.com/zh-cn/quick_start/pricing"),

  new CnBtCatalogSpec(
   "kimi-moonshot-cache",
   "月之暗面 Kimi 开放平台 (Context Cache 省90%)",
   "月之暗面 Moonshot",
   CnBtCatCacheOffpeak,
   new[] { "kimi-k2.5", "kimi-k2-turbo-preview", "moonshot-v1-auto" },
   new string[0],
   "https://api.moonshot.cn/v1",
   1.5m,
   "新账号赠 ¥15 体验金（约合 1.5M+ 混合 Token）+ Context Caching 命中最高省 90%",
   4.0m, 16.0m, 0.40m, 50, 0m,
   "kimi", "", "moonshot",
   "curl -s https://api.moonshot.cn/v1/chat/completions -H \"Authorization: Bearer <YOUR_API_KEY>\" -H \"Content-Type: application/json\" -d '{\"model\":\"kimi-k2.5\",\"messages\":[{\"role\":\"user\",\"content\":\"hi\"}]}'",
   "Context Cache 需配合 TTL 维护长文档上下文；未充值 Tier 0 账号限低 RPM/并发，充值 ¥50 起解锁高并发",
   "https://platform.moonshot.cn/docs/pricing/chat"),

  new CnBtCatalogSpec(
   "aliyun-bailian-qwen-cache",
   "阿里云百炼 Qwen-Max / Coder (缓存+Batch半价)",
   "阿里云百炼 DashScope",
   CnBtCatCacheOffpeak,
   new[] { "qwen-max", "qwen-coder-plus", "qwen-plus" },
   new[] { "qwen" },
   "https://dashscope.aliyuncs.com/compatible-mode/v1",
   1.0m,
   "每款主力模型新人各赠 100 万 Token + 隐式/显式缓存低至 0.1x + Batch 异步批量 5 折",
   2.4m, 9.6m, 0.24m, 50, 0m,
   "qwen", "", "qwen",
   "curl -s https://dashscope.aliyuncs.com/compatible-mode/v1/chat/completions -H \"Authorization: Bearer <YOUR_API_KEY>\" -H \"Content-Type: application/json\" -d '{\"model\":\"qwen-max\",\"messages\":[{\"role\":\"user\",\"content\":\"hi\"}]}'",
   "Batch 离线批处理 24 小时内交付享半价，适合离线清洗/评测；显式缓存长上下文省费最稳",
   "https://help.aliyun.com/zh/model-studio/getting-started/models"),

  new CnBtCatalogSpec(
   "volcengine-ark-doubao-cache",
   "火山方舟 Doubao-Pro / Seed (上下文缓存+批量5折)",
   "字节跳动 火山方舟",
   CnBtCatCacheOffpeak,
   new[] { "doubao-seed-1-6", "doubao-1-5-pro-32k", "doubao-1-5-thinking-pro" },
   new string[0],
   "https://ark.cn-beijing.volces.com/api/v3",
   15.0m,
   "每日 50 万免额（月 15M）+ Context Caching 命中低至 0.2x + Batch 批量推理 5 折",
   0.8m, 2.0m, 0.16m, 50, 0m,
   "doubao", "", "bytedance",
   "curl -s https://ark.cn-beijing.volces.com/api/v3/chat/completions -H \"Authorization: Bearer <YOUR_API_KEY>\" -H \"Content-Type: application/json\" -d '{\"model\":\"doubao-seed-1-6-250615\",\"messages\":[{\"role\":\"user\",\"content\":\"hi\"}]}'",
   "显式 Context Cache 需按小时计少许存储费；中高频多轮 Agent 命中率 >=50% 时总成本可腰斩",
   "https://www.volcengine.com/docs/82379/1544106"),

  new CnBtCatalogSpec(
   "minimax-official-cache",
   "MiniMax 开放平台 (Prompt Cache 折扣)",
   "稀宇科技 MiniMax",
   CnBtCatCacheOffpeak,
   new[] { "MiniMax-M2.5", "MiniMax-M2", "MiniMax-Text-01" },
   new[] { "minimax" },
   "https://api.minimaxi.com/v1",
   1.0m,
   "新注册赠体验额度（约 1M Token）+ Prompt Cache 缓存读取低至 0.1x（省 90%）",
   2.1m, 8.4m, 0.21m, 0, 0m,
   "hailuo", "", "minimax",
   "curl -s https://api.minimaxi.com/v1/chat/completions -H \"Authorization: Bearer <YOUR_API_KEY>\" -H \"Content-Type: application/json\" -d '{\"model\":\"MiniMax-M2.5\",\"messages\":[{\"role\":\"user\",\"content\":\"hi\"}]}'",
   "同时提供 OpenAI 与 Anthropic 兼容端点（适配 Claude Code 接入）；国内直连用 api.minimaxi.com",
   "https://platform.minimaxi.com/document/Price"),

  // === Category 4: coding_resource_pack (5) ===
  new CnBtCatalogSpec(
   "zhipu-glm-coding-pack",
   "智谱 GLM Coding Plan (¥49/月直连)",
   "智谱 AI BigModel",
   CnBtCatCodingPack,
   new[] { "glm-4.7", "glm-5", "glm-4.5-air" },
   new string[0],
   "https://open.bigmodel.cn/api/coding/paas/v4",
   0m,
   "包月 ¥49 直连 Claude Code / Cline / Roo Code（首月常有 ¥20 促销，免按 Token 计费焦虑）",
   0m, 0m, 0m, 50, 49.0m,
   "glm", "zhipu-glm-coding", "zhipu",
   "OPENAI_BASE_URL=https://open.bigmodel.cn/api/coding/paas/v4 OPENAI_API_KEY=<YOUR_API_KEY>",
   "Coding Plan 需使用专属 /api/coding/paas/v4 端点（兼容 Anthropic 协议），限个人开发不可商用反代",
   "https://bigmodel.cn/glm-coding"),

  new CnBtCatalogSpec(
   "aliyun-bailian-coding-pack",
   "阿里云百炼 通义灵码 / Coding 资源包",
   "阿里云百炼 DashScope",
   CnBtCatCodingPack,
   new[] { "qwen-coder-plus", "qwen3-coder-plus" },
   new[] { "qwen" },
   "https://dashscope.aliyuncs.com/compatible-mode/v1",
   0m,
   "通义灵码个人版基础补全免费；百炼 Coding 订阅/资源包 ¥39/月起，支持直连 IDE 与 CLI",
   0m, 0m, 0m, 50, 39.0m,
   "qwen", "", "qwen",
   "OPENAI_BASE_URL=https://dashscope.aliyuncs.com/compatible-mode/v1 OPENAI_API_KEY=<YOUR_API_KEY>",
   "百炼资源包按 1 年或月度有效期抵扣对应模型簇，购买前确认包含 Coder / Qwen-Max 抵扣范围",
   "https://tongyi.aliyun.com/lingma/pricing"),

  new CnBtCatalogSpec(
   "volcengine-ark-trae-pack",
   "火山方舟 TRAE / 豆包编程资源包",
   "字节跳动 火山方舟",
   CnBtCatCodingPack,
   new[] { "doubao-seed-code", "deepseek-v3", "doubao-1-5-pro" },
   new[] { "deepseek" },
   "https://ark.cn-beijing.volces.com/api/v3",
   0m,
   "TRAE CN 版免费内建豆包/DeepSeek 编程额度；方舟 Coding Plan 套餐 ¥40/月起支持高并发补全",
   0m, 0m, 0m, 50, 40.0m,
   "doubao", "", "bytedance",
   "OPENAI_BASE_URL=https://ark.cn-beijing.volces.com/api/v3 OPENAI_API_KEY=<YOUR_API_KEY>",
   "TRAE CN 与国际版账号隔离；接入外部 IDE 需在方舟控制台创建 Coding 推理接入点或专用 Key",
   "https://www.volcengine.com/activity/codingplan"),

  new CnBtCatalogSpec(
   "deepseek-bailian-10m-pack",
   "DeepSeek / 百炼 千万 Token 预付费资源包",
   "阿里云百炼 · DeepSeek",
   CnBtCatCodingPack,
   new[] { "deepseek-v3", "deepseek-r1", "qwen-plus" },
   new[] { "deepseek", "qwen" },
   "https://dashscope.aliyuncs.com/compatible-mode/v1",
   1.0m,
   "预购千万 Token 资源包折合单价较按量省 20%~45%（百炼/方舟/腾讯云均提供 10M~100M 阶梯包）",
   1.2m, 3.6m, 0.15m, 50, 19.9m,
   "deepseek", "", "deepseek",
   "OPENAI_BASE_URL=https://dashscope.aliyuncs.com/compatible-mode/v1 OPENAI_API_KEY=<YOUR_API_KEY>",
   "预付费资源包通常限 6~12 个月有效期且不支持退款；中重度调用按月消耗选包才划算",
   "https://www.aliyun.com/product/bailian"),

  new CnBtCatalogSpec(
   "baidu-tencent-code-free",
   "百度文心快码 Comate / 腾讯云 AI 代码助手免费版",
   "百度 · 腾讯云",
   CnBtCatCodingPack,
   new[] { "ernie-speed-128k", "hunyuan-lite", "deepseek-v3" },
   new string[0],
   "https://api.hunyuan.cloud.tencent.com/v1",
   0m,
   "个人版 IDE 插件永久免费（支持 VS Code / JetBrains 不限次基础代码补全与行内问答）",
   0m, 0m, 0m, 0, 0m,
   "marvis", "", "",
   "code --install-extension BaiduComate.comate && code --install-extension tencent-cloud.coding-copilot",
   "免费版仅限 IDE 插件内使用，不支持直接导出为无限外部 API；团队级代码库索引需付费专业版",
   "https://comate.baidu.com/zh")
 };

 static string CnBtCleanText(string raw, int maxLen) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  string s;
  try {
   s = cnBtControlCharRegex.Replace(raw, " ").Trim();
  } catch (RegexMatchTimeoutException) {
   s = raw.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Trim();
  }
  if (maxLen > 0 && s.Length > maxLen) {
   int cut = maxLen;
   if (cut > 0 && char.IsHighSurrogate(s[cut - 1])) cut--;
   s = s.Substring(0, cut).TrimEnd();
  }
  return s;
 }

 static string CnBtSanitizeHttpsUrl(string raw) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  Uri u;
  if (!Uri.TryCreate(raw.Trim(), UriKind.Absolute, out u) || !IsSafeHttpsUri(u)) {
   return "";
  }
  return u.AbsoluteUri;
 }

 static decimal CnBtRoundClean(decimal value, int decimals) {
  decimal r = Math.Round(value, decimals, MidpointRounding.AwayFromZero);
  if (r == 0m) return 0m;
  string fmt = decimals == 2 ? "0.##" : (decimals == 4 ? "0.####" : "0.###");
  decimal clean;
  if (decimal.TryParse(r.ToString(fmt, CultureInfo.InvariantCulture), NumberStyles.Number, CultureInfo.InvariantCulture, out clean)) {
   return clean;
  }
  return r;
 }

 static bool CnBtTryParseDecimal(object raw, out decimal value) {
  value = 0m;
  if (raw == null) return false;
  if (raw is decimal) { value = (decimal)raw; return true; }
  if (raw is int) { value = (int)raw; return true; }
  if (raw is long) { value = (long)raw; return true; }
  if (raw is double) {
   double d = (double)raw;
   if (double.IsNaN(d) || double.IsInfinity(d)) return false;
   try { value = Convert.ToDecimal(d); return true; } catch (OverflowException) { return false; }
  }
  string s = Convert.ToString(raw, CultureInfo.InvariantCulture);
  if (string.IsNullOrWhiteSpace(s)) return false;
  return decimal.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
 }

 static int CnBtParseInt(object raw, int fallback) {
  if (raw == null) return fallback;
  if (raw is int) return (int)raw;
  if (raw is long) {
   long lv = (long)raw;
   if (lv >= int.MinValue && lv <= int.MaxValue) return (int)lv;
   return fallback;
  }
  decimal dv;
  if (CnBtTryParseDecimal(raw, out dv)) {
   decimal r = Math.Round(dv, 0, MidpointRounding.AwayFromZero);
   if (r >= int.MinValue && r <= int.MaxValue) return (int)r;
  }
  return fallback;
 }

 static bool CnBtRegexIsMatch(Regex regex, string input) {
  if (regex == null || string.IsNullOrEmpty(input)) return false;
  try {
   return regex.IsMatch(input);
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static string CnBtReadOptionalFile(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   string content = ReadTextReadOnlyShared(path);
   return IsLikelyValidJson(content) ? content : null;
  } catch (Exception) {
   return null;
  }
 }

 internal static decimal ReadCnBigTechUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return CnBtFallbackUsdCny;
  string[] candidates = new string[] {
   Path.Combine(cacheDir, "live-fx-payment.json"),
   Path.Combine(cacheDir, "live-model-radar.json"),
   Path.Combine(cacheDir, "live-api-discounts.json"),
   Path.Combine(cacheDir, "live-coding-plans.json")
  };
  for (int i = 0; i < candidates.Length; i++) {
   string path = candidates[i];
   if (!File.Exists(path)) continue;
   try {
    string content = ReadTextReadOnlyShared(path);
    if (string.IsNullOrWhiteSpace(content)) continue;
    string head = content.Length > 1024 ? content.Substring(0, 1024) : content;
    Match m = null;
    try {
     m = cnBtUsdCnyHeadRegex.Match(head);
    } catch (RegexMatchTimeoutException) {
     m = null;
    }
    decimal rate;
    if (m != null && m.Success
     && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out rate)
     && rate >= CnBtMinUsdCny && rate <= CnBtMaxUsdCny) {
     return CnBtRoundClean(rate, 4);
    }
   } catch (Exception) { }
  }
  return CnBtFallbackUsdCny;
 }

 internal static CnBtHfOrgResult ParseCnBigTechHfOrgJson(string rawJson, string orgName) {
  var result = new CnBtHfOrgResult {
   Ok = false,
   Org = orgName ?? "",
   RawCount = 0,
   TopLikes = 0,
   TopLlmModels = new List<string>()
  };
  if (string.IsNullOrWhiteSpace(rawJson) || !IsLikelyValidJson(rawJson)) {
   return result;
  }
  try {
   object parsed = Codec().DeserializeObject(rawJson);
   IList arr = parsed as IList;
   if (arr == null || arr.Count == 0) return result;

   var entries = new List<CnBtHfModelEntry>(arr.Count);
   var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   for (int i = 0; i < arr.Count; i++) {
    var dict = arr[i] as Dictionary<string, object>;
    if (dict == null) continue;
    object idObj;
    if (!dict.TryGetValue("id", out idObj) || idObj == null) {
     dict.TryGetValue("modelId", out idObj);
    }
    string id = CnBtCleanText(Convert.ToString(idObj, CultureInfo.InvariantCulture), 80);
    if (string.IsNullOrEmpty(id) || !CnBtRegexIsMatch(cnBtSafeRepoIdRegex, id)) continue;
    if (!seen.Add(id)) continue;

    object likesObj;
    dict.TryGetValue("likes", out likesObj);
    int likes = Math.Max(0, CnBtParseInt(likesObj, 0));

    object dlObj;
    dict.TryGetValue("downloads", out dlObj);
    int downloads = Math.Max(0, CnBtParseInt(dlObj, 0));

    object pipeObj;
    dict.TryGetValue("pipeline_tag", out pipeObj);
    string pipe = CnBtCleanText(Convert.ToString(pipeObj, CultureInfo.InvariantCulture), 48);

    bool isMediaPipe = !string.IsNullOrEmpty(pipe) && CnBtRegexIsMatch(cnBtNonLlmMediaRegex, pipe);
    bool isMediaName = CnBtRegexIsMatch(cnBtNonLlmNameRegex, id);
    bool isLlm = !isMediaPipe && !isMediaName;

    entries.Add(new CnBtHfModelEntry {
     Id = id,
     Likes = likes,
     Downloads = downloads,
     PipelineTag = pipe,
     IsLlm = isLlm
    });
    if (likes > result.TopLikes) result.TopLikes = likes;
   }

   if (entries.Count == 0) return result;
   entries.Sort(delegate(CnBtHfModelEntry a, CnBtHfModelEntry b) {
    if (a.IsLlm != b.IsLlm) return a.IsLlm ? -1 : 1;
    int lc = b.Likes.CompareTo(a.Likes);
    if (lc != 0) return lc;
    return b.Downloads.CompareTo(a.Downloads);
   });

   for (int i = 0; i < entries.Count && result.TopLlmModels.Count < 3; i++) {
    result.TopLlmModels.Add(entries[i].Id);
   }
   result.RawCount = entries.Count;
   result.Ok = result.TopLlmModels.Count > 0;
   return result;
  } catch (Exception) {
   return result;
  }
 }

 static Dictionary<string, CnBtPriorItem> ParsePriorCnBigTechCache(string existingRaw) {
  var map = new Dictionary<string, CnBtPriorItem>(StringComparer.OrdinalIgnoreCase);
  if (string.IsNullOrWhiteSpace(existingRaw) || !IsLikelyValidJson(existingRaw)) return map;
  try {
   var root = Codec().DeserializeObject(existingRaw) as Dictionary<string, object>;
   if (root == null) return map;
   object itemsObj;
   if (!root.TryGetValue("items", out itemsObj)) return map;
   var arr = itemsObj as IList;
   if (arr == null) return map;
   for (int i = 0; i < arr.Count; i++) {
    var d = arr[i] as Dictionary<string, object>;
    if (d == null) continue;
    object idObj;
    if (!d.TryGetValue("id", out idObj) || idObj == null) continue;
    string id = CnBtCleanText(Convert.ToString(idObj, CultureInfo.InvariantCulture), 64);
    if (string.IsNullOrEmpty(id)) continue;

    var models = new List<string>();
    object fmObj;
    if (d.TryGetValue("flagship_models", out fmObj)) {
     var fmList = fmObj as IList;
     if (fmList != null) {
      for (int m = 0; m < fmList.Count && models.Count < 4; m++) {
       string ms = CnBtCleanText(Convert.ToString(fmList[m], CultureInfo.InvariantCulture), 72);
       if (!string.IsNullOrEmpty(ms)) models.Add(ms);
      }
     }
    }

    decimal? kw = null;
    object kwObj;
    decimal kwVal;
    if (d.TryGetValue("kawang_floor_cny", out kwObj) && kwObj != null && CnBtTryParseDecimal(kwObj, out kwVal) && kwVal > 0m) {
     kw = CnBtRoundClean(kwVal, 2);
    }

    bool lv = false;
    object lvObj;
    if (d.TryGetValue("live_verified", out lvObj) && lvObj is bool) {
     lv = (bool)lvObj;
    }

    map[id] = new CnBtPriorItem {
     FlagshipModels = models,
     KawangFloorCny = kw,
     LiveVerified = lv
    };
   }
  } catch (Exception) { }
  return map;
 }

 static CnBtLocalCrossData ParseLocalCrossCaches(
  string cnAiRaw,
  string kawangRaw,
  string modelRadarRaw,
  string apiDiscountsRaw,
  string codingPlansRaw) {
  var cross = new CnBtLocalCrossData {
   CnAiKawangById = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase),
   CnAiOfficialMonthlyById = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase),
   KawangRelayFloorCny = 0m,
   MaxCacheSaveByVendor = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase),
   MaxBatchDiscountByVendor = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase),
   CodingPlanMonthlyById = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase),
   DomesticModelRadarCount = 0
  };

  // 1. live-cn-ai.json
  if (!string.IsNullOrWhiteSpace(cnAiRaw) && IsLikelyValidJson(cnAiRaw)) {
   try {
    var root = Codec().DeserializeObject(cnAiRaw) as Dictionary<string, object>;
    object prodsObj;
    if (root != null && root.TryGetValue("products", out prodsObj)) {
     var arr = prodsObj as IList;
     if (arr != null) {
      for (int i = 0; i < arr.Count; i++) {
       var p = arr[i] as Dictionary<string, object>;
       if (p == null) continue;
       object idObj;
       if (!p.TryGetValue("id", out idObj) || idObj == null) continue;
       string pid = CnBtCleanText(Convert.ToString(idObj, CultureInfo.InvariantCulture), 48).ToLowerInvariant();
       if (string.IsNullOrEmpty(pid)) continue;
       object kwObj;
       decimal kwVal;
       if (p.TryGetValue("kawangLowest", out kwObj) && CnBtTryParseDecimal(kwObj, out kwVal) && kwVal >= 5m && kwVal <= 999m) {
        cross.CnAiKawangById[pid] = CnBtRoundClean(kwVal, 2);
       }
       object offObj;
       decimal offVal;
       if (p.TryGetValue("officialMonthly", out offObj) && CnBtTryParseDecimal(offObj, out offVal) && offVal > 0m && offVal <= 999m) {
        cross.CnAiOfficialMonthlyById[pid] = CnBtRoundClean(offVal, 2);
       }
      }
     }
    }
   } catch (Exception) { }
  }

  // 2. live-kawang-lowest.json
  if (!string.IsNullOrWhiteSpace(kawangRaw) && IsLikelyValidJson(kawangRaw)) {
   try {
    var root = Codec().DeserializeObject(kawangRaw) as Dictionary<string, object>;
    object itemsObj;
    if (root != null && root.TryGetValue("items", out itemsObj)) {
     var arr = itemsObj as IList;
     if (arr != null) {
      for (int i = 0; i < arr.Count; i++) {
       var it = arr[i] as Dictionary<string, object>;
       if (it == null) continue;
       object prodObj;
       if (!it.TryGetValue("product", out prodObj) || prodObj == null) continue;
       string pname = CnBtCleanText(Convert.ToString(prodObj, CultureInfo.InvariantCulture), 48);
       object lowObj;
       decimal lowVal;
       if (it.TryGetValue("lowest_cny", out lowObj) && CnBtTryParseDecimal(lowObj, out lowVal) && lowVal > 0m) {
        if (pname.IndexOf("中转", StringComparison.OrdinalIgnoreCase) >= 0) {
         cross.KawangRelayFloorCny = CnBtRoundClean(lowVal, 2);
        }
       }
      }
     }
    }
   } catch (Exception) { }
  }

  // 3. live-model-radar.json
  if (!string.IsNullOrWhiteSpace(modelRadarRaw) && IsLikelyValidJson(modelRadarRaw)) {
   try {
    var root = Codec().DeserializeObject(modelRadarRaw) as Dictionary<string, object>;
    object modelsObj;
    if (root != null && root.TryGetValue("models", out modelsObj)) {
     var arr = modelsObj as IList;
     if (arr != null) {
      for (int i = 0; i < arr.Count; i++) {
       var m = arr[i] as Dictionary<string, object>;
       if (m == null) continue;
       object idObj;
       if (!m.TryGetValue("id", out idObj) || idObj == null) continue;
       string mid = Convert.ToString(idObj, CultureInfo.InvariantCulture) ?? "";
       if (mid.StartsWith("deepseek/", StringComparison.OrdinalIgnoreCase)
        || mid.StartsWith("qwen/", StringComparison.OrdinalIgnoreCase)
        || mid.StartsWith("z-ai/", StringComparison.OrdinalIgnoreCase)
        || mid.StartsWith("moonshotai/", StringComparison.OrdinalIgnoreCase)
        || mid.StartsWith("minimax/", StringComparison.OrdinalIgnoreCase)
        || mid.StartsWith("bytedance", StringComparison.OrdinalIgnoreCase)) {
        cross.DomesticModelRadarCount++;
       }
      }
     }
    }
   } catch (Exception) { }
  }

  // 4. live-api-discounts.json
  if (!string.IsNullOrWhiteSpace(apiDiscountsRaw) && IsLikelyValidJson(apiDiscountsRaw)) {
   try {
    var root = Codec().DeserializeObject(apiDiscountsRaw) as Dictionary<string, object>;
    object itemsObj;
    if (root != null && root.TryGetValue("items", out itemsObj)) {
     var arr = itemsObj as IList;
     if (arr != null) {
      for (int i = 0; i < arr.Count; i++) {
       var it = arr[i] as Dictionary<string, object>;
       if (it == null) continue;
       object vObj;
       string vendorRaw = (it.TryGetValue("vendor", out vObj) && vObj != null)
        ? Convert.ToString(vObj, CultureInfo.InvariantCulture).Trim().ToLowerInvariant()
        : "";
       if (string.IsNullOrEmpty(vendorRaw)) continue;
       string vKey = vendorRaw;
       if (vKey == "z-ai" || vKey == "zhipuai") vKey = "zhipu";
       else if (vKey == "alibaba" || vKey == "dashscope") vKey = "qwen";
       else if (vKey == "moonshotai" || vKey == "kimi") vKey = "moonshot";

       object csObj;
       int cs = it.TryGetValue("cache_save_pct", out csObj) ? CnBtParseInt(csObj, 0) : 0;
       if (cs > 0 && cs <= 99) {
        int prevCs;
        if (!cross.MaxCacheSaveByVendor.TryGetValue(vKey, out prevCs) || cs > prevCs) {
         cross.MaxCacheSaveByVendor[vKey] = cs;
        }
       }

       object bdObj;
       int bd = it.TryGetValue("batch_discount_pct", out bdObj) ? CnBtParseInt(bdObj, 0) : 0;
       if (bd > 0 && bd <= 90) {
        int prevBd;
        if (!cross.MaxBatchDiscountByVendor.TryGetValue(vKey, out prevBd) || bd > prevBd) {
         cross.MaxBatchDiscountByVendor[vKey] = bd;
        }
       }
      }
     }
    }
   } catch (Exception) { }
  }

  // 5. live-coding-plans.json
  if (!string.IsNullOrWhiteSpace(codingPlansRaw) && IsLikelyValidJson(codingPlansRaw)) {
   try {
    var root = Codec().DeserializeObject(codingPlansRaw) as Dictionary<string, object>;
    object plansObj;
    if (root != null && root.TryGetValue("plans", out plansObj)) {
     var arr = plansObj as IList;
     if (arr != null) {
      for (int i = 0; i < arr.Count; i++) {
       var p = arr[i] as Dictionary<string, object>;
       if (p == null) continue;
       object idObj;
       if (!p.TryGetValue("id", out idObj) || idObj == null) continue;
       string pid = CnBtCleanText(Convert.ToString(idObj, CultureInfo.InvariantCulture), 64);
       object moObj;
       decimal moVal;
       if (!string.IsNullOrEmpty(pid) && p.TryGetValue("official_cny_mo", out moObj) && CnBtTryParseDecimal(moObj, out moVal) && moVal > 0m) {
        cross.CodingPlanMonthlyById[pid] = CnBtRoundClean(moVal, 2);
       }
      }
     }
    }
   } catch (Exception) { }
  }

  return cross;
 }

 static List<string> CnBtBuildFlagshipModels(
  CnBtCatalogSpec spec,
  Dictionary<string, CnBtHfOrgResult> liveOrgs,
  CnBtPriorItem prior,
  out bool liveVerified) {
  liveVerified = false;
  var result = new List<string>(4);
  var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  var seenShort = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  Func<string, bool> tryAdd = delegate(string candidate) {
   if (string.IsNullOrEmpty(candidate)) return false;
   int slash = candidate.LastIndexOf('/');
   string shortName = slash >= 0 && slash + 1 < candidate.Length ? candidate.Substring(slash + 1) : candidate;
   if (!seen.Add(candidate) || !seenShort.Add(shortName)) return false;
   result.Add(candidate);
   return true;
  };

  bool hasLiveOrg = false;
  bool anyExpectedOrgFailed = false;
  if (spec.HfOrgs != null && spec.HfOrgs.Length > 0) {
   for (int i = 0; i < spec.HfOrgs.Length; i++) {
    string orgKey = spec.HfOrgs[i];
    CnBtHfOrgResult orgRes = null;
    if (liveOrgs != null) liveOrgs.TryGetValue(orgKey, out orgRes);
    if (orgRes != null && orgRes.Ok && orgRes.TopLlmModels != null && orgRes.TopLlmModels.Count > 0) {
     hasLiveOrg = true;
     int take = spec.HfOrgs.Length > 1 ? 1 : 2;
     for (int m = 0; m < orgRes.TopLlmModels.Count && take > 0; m++) {
      string mid = orgRes.TopLlmModels[m];
      if (tryAdd(mid)) {
       take--;
      }
     }
    } else {
     anyExpectedOrgFailed = true;
    }
   }
  }

  // Partial-source failure: preserve previous live HF model tags (repo IDs containing '/') for failed orgs.
  if (anyExpectedOrgFailed && prior != null && prior.FlagshipModels != null && prior.FlagshipModels.Count > 0) {
   for (int i = 0; i < prior.FlagshipModels.Count && result.Count < 3; i++) {
    string pm = prior.FlagshipModels[i];
    if (!string.IsNullOrEmpty(pm) && pm.IndexOf('/') > 0) {
     tryAdd(pm);
    }
   }
  }

  if (spec.BaseModels != null) {
   for (int i = 0; i < spec.BaseModels.Length && result.Count < 3; i++) {
    tryAdd(spec.BaseModels[i]);
   }
  }

  liveVerified = hasLiveOrg;
  return result;
 }

 internal static string BuildCnBigTechRadarJson(
  Dictionary<string, CnBtHfOrgResult> liveOrgs,
  string cnAiRaw,
  string kawangRaw,
  string modelRadarRaw,
  string apiDiscountsRaw,
  string codingPlansRaw,
  string existingCacheRaw,
  decimal usdCny) {
  var priorMap = ParsePriorCnBigTechCache(existingCacheRaw);
  decimal safeFx = (usdCny >= CnBtMinUsdCny && usdCny <= CnBtMaxUsdCny)
   ? CnBtRoundClean(usdCny, 4)
   : CnBtFallbackUsdCny;

  CnBtHfOrgResult qwenRes = null;
  CnBtHfOrgResult deepseekRes = null;
  CnBtHfOrgResult minimaxRes = null;
  if (liveOrgs != null) {
   liveOrgs.TryGetValue("qwen", out qwenRes);
   liveOrgs.TryGetValue("deepseek", out deepseekRes);
   liveOrgs.TryGetValue("minimax", out minimaxRes);
  }

  bool okQwen = qwenRes != null && qwenRes.Ok;
  bool okDeepSeek = deepseekRes != null && deepseekRes.Ok;
  bool okMiniMax = minimaxRes != null && minimaxRes.Ok;
  int liveSourcesOk = (okQwen ? 1 : 0) + (okDeepSeek ? 1 : 0) + (okMiniMax ? 1 : 0);

  // All-fail guard: preserve valid existing cache untouched when all 3 live HF feeds fail.
  if (liveSourcesOk == 0 && priorMap.Count > 0) {
   return null;
  }

  var cross = ParseLocalCrossCaches(cnAiRaw, kawangRaw, modelRadarRaw, apiDiscountsRaw, codingPlansRaw);
  string nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

  var items = new List<CnBigTechItem>(cnBtCatalog.Length);
  int catFree = 0, catNew = 0, catCache = 0, catCode = 0;
  int liveVerifiedItems = 0, openAiCompatCount = 0, maxCacheSavePct = 0, kawangLinkedCount = 0;

  for (int i = 0; i < cnBtCatalog.Length; i++) {
   var spec = cnBtCatalog[i];
   string safeUrl = CnBtSanitizeHttpsUrl(spec.Url);
   string safeBaseUrl = CnBtSanitizeHttpsUrl(spec.OpenAiBaseUrl);
   if (string.IsNullOrEmpty(safeUrl) || string.IsNullOrEmpty(safeBaseUrl)) continue;

   CnBtPriorItem prior = null;
   priorMap.TryGetValue(spec.Id, out prior);

   bool liveVerified;
   var flagshipModels = CnBtBuildFlagshipModels(spec, liveOrgs, prior, out liveVerified);

   decimal inputCny = CnBtRoundClean(spec.InputCny1m, 3);
   decimal outputCny = CnBtRoundClean(spec.OutputCny1m, 3);
   decimal cacheHitCny = CnBtRoundClean(spec.CacheHitCny1m, 3);
   int batchPct = spec.BatchDiscountPct;
   decimal packMo = CnBtRoundClean(spec.PackMonthlyCny, 2);

   // Cross-sync batch discount from live-api-discounts.json if available and higher
   if (!string.IsNullOrEmpty(spec.DiscountVendorKey)) {
    int liveBatch;
    if (cross.MaxBatchDiscountByVendor.TryGetValue(spec.DiscountVendorKey, out liveBatch) && liveBatch > batchPct && inputCny > 0m) {
     batchPct = liveBatch;
    }
   }

   // Cross-sync official Coding Plan monthly price from live-coding-plans.json / live-cn-ai.json
   if (!string.IsNullOrEmpty(spec.CodingPlanId)) {
    decimal cpMo;
    if (cross.CodingPlanMonthlyById.TryGetValue(spec.CodingPlanId, out cpMo) && cpMo > 0m) {
     packMo = cpMo;
    }
   } else if (string.Equals(spec.Category, CnBtCatCodingPack, StringComparison.Ordinal) && packMo > 0m && inputCny <= 0m && !string.IsNullOrEmpty(spec.CnAiId)) {
    decimal cnOff;
    if (cross.CnAiOfficialMonthlyById.TryGetValue(spec.CnAiId, out cnOff) && cnOff > 0m) {
     packMo = cnOff;
    }
   }

   // Cross-sync card-market floor price from live-cn-ai.json / live-kawang-lowest.json
   decimal? kawangFloor = null;
   if (!string.IsNullOrEmpty(spec.CnAiId)) {
    decimal kw;
    if (cross.CnAiKawangById.TryGetValue(spec.CnAiId, out kw) && kw > 0m) {
     kawangFloor = kw;
    }
   }
   if (!kawangFloor.HasValue && string.Equals(spec.Id, "deepseek-bailian-10m-pack", StringComparison.Ordinal) && cross.KawangRelayFloorCny > 0m) {
    kawangFloor = cross.KawangRelayFloorCny;
   }
   if (!kawangFloor.HasValue && prior != null && prior.KawangFloorCny.HasValue) {
    kawangFloor = prior.KawangFloorCny.Value;
   }

   if (inputCny > 0m && cacheHitCny > 0m && cacheHitCny < inputCny) {
    int savePct = (int)Math.Round((1m - (cacheHitCny / inputCny)) * 100m, 0, MidpointRounding.AwayFromZero);
    if (savePct > maxCacheSavePct) maxCacheSavePct = savePct;
   }

   if (string.Equals(spec.Category, CnBtCatFreePermanent, StringComparison.Ordinal)) catFree++;
   else if (string.Equals(spec.Category, CnBtCatNewUserPack, StringComparison.Ordinal)) catNew++;
   else if (string.Equals(spec.Category, CnBtCatCacheOffpeak, StringComparison.Ordinal)) catCache++;
   else if (string.Equals(spec.Category, CnBtCatCodingPack, StringComparison.Ordinal)) catCode++;

   if (liveVerified) liveVerifiedItems++;
   if (!string.IsNullOrEmpty(safeBaseUrl)) openAiCompatCount++;
   if (kawangFloor.HasValue) kawangLinkedCount++;

   items.Add(new CnBigTechItem {
    id = spec.Id,
    name = spec.Name,
    vendor = spec.Vendor,
    category = spec.Category,
    flagship_models = flagshipModels,
    openai_compat_base_url = safeBaseUrl,
    free_tokens_m = CnBtRoundClean(spec.FreeTokensM, 2),
    free_policy_cn = CnBtCleanText(spec.FreePolicyCn, 72),
    input_cny_1m = inputCny,
    output_cny_1m = outputCny,
    cache_hit_cny_1m = cacheHitCny,
    batch_discount_pct = batchPct,
    pack_monthly_cny = packMo,
    kawang_floor_cny = kawangFloor,
    live_verified = liveVerified,
    quick_cmd = CnBtCleanText(spec.QuickCmd, 200),
    pitfall_note = CnBtCleanText(spec.PitfallNote, 84),
    url = safeUrl
   });
  }

  var payload = new CnBigTechPayload {
   updated_at = nowIso,
   usd_cny = safeFx,
   sources = new CnBigTechSources {
    qwen_hf = new CnBigTechSourceStatus {
     ok = okQwen,
     org = "Qwen",
     count = okQwen ? qwenRes.RawCount : 0,
     top_models = okQwen ? qwenRes.TopLlmModels : new List<string>(),
     top_likes = okQwen ? qwenRes.TopLikes : 0
    },
    deepseek_hf = new CnBigTechSourceStatus {
     ok = okDeepSeek,
     org = "deepseek-ai",
     count = okDeepSeek ? deepseekRes.RawCount : 0,
     top_models = okDeepSeek ? deepseekRes.TopLlmModels : new List<string>(),
     top_likes = okDeepSeek ? deepseekRes.TopLikes : 0
    },
    minimax_hf = new CnBigTechSourceStatus {
     ok = okMiniMax,
     org = "MiniMaxAI",
     count = okMiniMax ? minimaxRes.RawCount : 0,
     top_models = okMiniMax ? minimaxRes.TopLlmModels : new List<string>(),
     top_likes = okMiniMax ? minimaxRes.TopLikes : 0
    }
   },
   summary = new CnBigTechSummary {
    total = items.Count,
    live_sources_ok = liveSourcesOk,
    live_sources_total = 3,
    live_verified_items = liveVerifiedItems,
    free_permanent_count = catFree,
    openai_compat_count = openAiCompatCount,
    max_cache_save_pct = maxCacheSavePct,
    kawang_linked_count = kawangLinkedCount,
    categories = new CnBigTechCategoriesSummary {
     free_permanent = catFree,
     new_user_pack = catNew,
     cache_offpeak = catCache,
     coding_resource_pack = catCode
    }
   },
   items = items
  };

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  // Progressive trimmer to guarantee UTF-8 payload <= 26,624 bytes
  if (utf8NoBom.GetByteCount(serialized) > CnBtMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = CnBtCleanText(payload.items[i].pitfall_note, 48);
    payload.items[i].free_policy_cn = CnBtCleanText(payload.items[i].free_policy_cn, 44);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > CnBtMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = CnBtCleanText(payload.items[i].pitfall_note, 28);
    payload.items[i].free_policy_cn = CnBtCleanText(payload.items[i].free_policy_cn, 30);
    payload.items[i].quick_cmd = CnBtCleanText(payload.items[i].quick_cmd, 120);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > CnBtMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = "";
    if (payload.items[i].flagship_models != null && payload.items[i].flagship_models.Count > 2) {
     payload.items[i].flagship_models = payload.items[i].flagship_models.GetRange(0, 2);
    }
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > CnBtMaxPayloadBytes) {
   return null;
  }

  return serialized;
 }

 static async Task<string> ReadCnBtBoundedStringAsync(HttpResponseMessage resp, int maxBytes, CancellationToken ct) {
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

 static async Task<string> FetchCnBtEndpointAsync(HttpClient primary, HttpClient fallback, string url) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(CnBtSourceTimeoutSeconds))) {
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
        attemptCts.CancelAfter(TimeSpan.FromSeconds(CnBtPrimaryAttemptSeconds));
       }
       using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, ApiAccept, attemptCts.Token)) {
        if (!resp.IsSuccessStatusCode) {
         if (hasFallback) continue;
         return null;
        }
        return await ReadCnBtBoundedStringAsync(resp, CnBtMaxResponseBytes, attemptCts.Token);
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

 internal static async Task<string> BuildCnBigTechRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  string cnAiRaw = null;
  string kawangRaw = null;
  string modelRadarRaw = null;
  string apiDiscountsRaw = null;
  string codingPlansRaw = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = CnBtReadOptionalFile(Path.Combine(cacheDir, "live-cn-bigtech.json"));
   cnAiRaw = CnBtReadOptionalFile(Path.Combine(cacheDir, "live-cn-ai.json"));
   kawangRaw = CnBtReadOptionalFile(Path.Combine(cacheDir, "live-kawang-lowest.json"));
   modelRadarRaw = CnBtReadOptionalFile(Path.Combine(cacheDir, "live-model-radar.json"));
   apiDiscountsRaw = CnBtReadOptionalFile(Path.Combine(cacheDir, "live-api-discounts.json"));
   codingPlansRaw = CnBtReadOptionalFile(Path.Combine(cacheDir, "live-coding-plans.json"));
  }
  decimal usdCny = ReadCnBigTechUsdCny(cacheDir);

  var liveOrgs = new Dictionary<string, CnBtHfOrgResult>(3, StringComparer.OrdinalIgnoreCase);
  var orgLock = new object();

  var endpoints = new Tuple<string, string, string>[] {
   Tuple.Create("qwen", "Qwen", CnBtHfQwenUrl),
   Tuple.Create("deepseek", "deepseek-ai", CnBtHfDeepSeekUrl),
   Tuple.Create("minimax", "MiniMaxAI", CnBtHfMiniMaxUrl)
  };

  using (var gate = new SemaphoreSlim(CnBtConcurrency, CnBtConcurrency)) {
   var tasks = new List<Task>(3);
   for (int i = 0; i < endpoints.Length; i++) {
    var ep = endpoints[i];
    tasks.Add(RunThrottledAsync(gate, async () => {
     string raw = await FetchCnBtEndpointAsync(primary, fallback, ep.Item3);
     if (string.IsNullOrWhiteSpace(raw)) return;
     var parsed = await Task.Run(() => ParseCnBigTechHfOrgJson(raw, ep.Item2));
     if (parsed != null && parsed.Ok) {
      lock (orgLock) {
       liveOrgs[ep.Item1] = parsed;
      }
     }
    }));
   }
   await Task.WhenAll(tasks);
  }

  return await Task.Run(() => BuildCnBigTechRadarJson(
   liveOrgs,
   cnAiRaw,
   kawangRaw,
   modelRadarRaw,
   apiDiscountsRaw,
   codingPlansRaw,
   existingRaw,
   usdCny));
 }

 internal static void SaveCnBigTechCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid cn-bigtech radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > CnBtMaxPayloadBytes) {
   throw new InvalidDataException("CnBigTech radar cache exceeds 26624 byte limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  Directory.CreateDirectory(cacheDir);
  string livePath = Path.Combine(cacheDir, "live-cn-bigtech.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncCnBigTechPromoRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-cn-bigtech.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, CnBigTechPromoTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["cn-bigtech.jsonState"] = "ok";
    data["cn-bigtech.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm");
   }
   return;
  }

  try {
   string payload = await BuildCnBigTechRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > CnBtMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["cn-bigtech.jsonState"] = "error"; }
    }
    return;
   }
   SaveLiveCache("cn-bigtech.json", payload);
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["cn-bigtech.jsonState"] = "error"; }
   }
  }
 }
}
