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
 internal static readonly TimeSpan AiEvalGuardrailTtl = TimeSpan.FromMinutes(360);

 const int EvsMaxPayloadBytes = 26624;
 const int EvsConcurrency = 4;
 const int EvsSourceTimeoutSeconds = 12;
 const int EvsPrimaryAttemptSeconds = 7;
 const int EvsMaxResponseBytes = 6 * 1024 * 1024;
 const int EvsMaxAtomEntries = 6;

 const decimal EvsFallbackUsdCny = 7.25m;
 const decimal EvsMinUsdCny = 6.0m;
 const decimal EvsMaxUsdCny = 8.5m;

 // Per 1,000 evaluation assertions: 1,200 input tokens + 200 output tokens each => 1.2M input + 0.2M output
 const decimal EvsInputMillionsPer1k = 1.2m;
 const decimal EvsOutputMillionsPer1k = 0.2m;
 const decimal EvsCacheHitRatio = 0.70m;
 const decimal EvsFallbackFlashJudgeUsd1k = 0.06m;
 const decimal EvsFallbackFlagshipJudgeUsd1k = 1.75m;

 const string EvsCatLlmRagEval = "llm_rag_eval";
 const string EvsCatRedTeamPentest = "redteam_pentest";
 const string EvsCatRuntimeGuardrail = "runtime_guardrail";

 const string EvsPromptfooAtomUrl = "https://github.com/promptfoo/promptfoo/releases.atom";
 const string EvsDeepEvalAtomUrl = "https://github.com/confident-ai/deepeval/releases.atom";
 const string EvsRagasAtomUrl = "https://github.com/explodinggradients/ragas/releases.atom";
 const string EvsNemoAtomUrl = "https://github.com/NVIDIA/NeMo-Guardrails/releases.atom";
 const string EvsGarakAtomUrl = "https://github.com/NVIDIA/garak/releases.atom";

 static readonly TimeSpan evsRegexTimeout = TimeSpan.FromMilliseconds(500);

 static readonly Regex evsUsdCnyHeadRegex = new Regex(
  @"""usd_cny""\s*:\s*([0-9]+(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  evsRegexTimeout);

 static readonly Regex evsReleaseTagUrlRegex = new Regex(
  @"/releases/tag/([^?#]+)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  evsRegexTimeout);

 static readonly Regex evsAtomIdTagRegex = new Regex(
  @"Repository/\d+/(.+)$",
  RegexOptions.Compiled,
  evsRegexTimeout);

 static readonly Regex evsRollingTagRegex = new Regex(
  @"^(?:nightly|latest|edge|dev|main|master|continuous|canary|snapshot|alpha|beta)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  evsRegexTimeout);

 static readonly Regex evsSemverExtractRegex = new Regex(
  @"(?:^|[/@_-]|v)(\d+\.\d+(?:\.\d+)?(?:-[0-9A-Za-z.-]+)?)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  evsRegexTimeout);

 static readonly Regex evsControlCharRegex = new Regex(
  @"[\r\n\t\x00-\x1F\x7F]+",
  RegexOptions.Compiled,
  evsRegexTimeout);

 static readonly Regex evsFlagshipJudgeModelRegex = new Regex(
  @"(?i)(?:claude-sonnet|gpt-4\.1(?!-mini|-nano)|gpt-5(?:\.[0-9]+)?(?!-mini|-nano|-pro|-cyber))",
  RegexOptions.Compiled,
  evsRegexTimeout);

 public sealed class EvsSourceStatus {
  public bool ok { get; set; }
  public string detail { get; set; }
 }

 public sealed class EvsSources {
  public EvsSourceStatus promptfoo_atom { get; set; }
  public EvsSourceStatus deepeval_atom { get; set; }
  public EvsSourceStatus ragas_atom { get; set; }
  public EvsSourceStatus nemo_guardrails_atom { get; set; }
  public EvsSourceStatus garak_atom { get; set; }
 }

 public sealed class EvsJudgeRefs {
  public decimal flash_batch_cny_1k { get; set; }
  public string flash_batch_model { get; set; }
  public decimal flagship_cache_cny_1k { get; set; }
  public string flagship_cache_model { get; set; }
  public decimal local_oss_cny_1k { get; set; }
  public string local_oss_model { get; set; }
  public string basis_note { get; set; }
 }

 public sealed class EvsSelfHostRefs {
  public decimal vps_1c2g_cny_mo { get; set; }
  public string vps_1c2g_label { get; set; }
  public decimal vps_2c4g_cny_mo { get; set; }
  public string vps_2c4g_label { get; set; }
 }

 public sealed class EvsCategoriesSummary {
  public int llm_rag_eval { get; set; }
  public int redteam_pentest { get; set; }
  public int runtime_guardrail { get; set; }
 }

 public sealed class EvsRadarSummary {
  public int total { get; set; }
  public int live_sources_ok { get; set; }
  public int live_sources_total { get; set; }
  public int live_verified_items { get; set; }
  public int open_source_count { get; set; }
  public int ci_cd_count { get; set; }
  public decimal cheapest_judge_1k_cny { get; set; }
  public string cheapest_judge_model { get; set; }
  public decimal cheapest_vps_cny_mo { get; set; }
  public EvsCategoriesSummary categories { get; set; }
 }

 public sealed class EvsPlatformItem {
  public string id { get; set; }
  public string name { get; set; }
  public string vendor { get; set; }
  public string category { get; set; }
  public bool is_open_source { get; set; }
  public bool ci_cd_ready { get; set; }
  public string free_quota_note { get; set; }
  public decimal software_monthly_usd { get; set; }
  public decimal judge_1k_runs_cny { get; set; }
  public string judge_model_ref { get; set; }
  public string latest_version { get; set; }
  public string released_at { get; set; }
  public bool live_verified { get; set; }
  public string quick_cmd { get; set; }
  public string pitfall_note { get; set; }
  public string url { get; set; }
 }

 public sealed class EvsRadarPayload {
  public string updated_at { get; set; }
  public decimal usd_cny { get; set; }
  public EvsSources sources { get; set; }
  public EvsJudgeRefs judge_refs { get; set; }
  public EvsSelfHostRefs selfhost_refs { get; set; }
  public EvsRadarSummary summary { get; set; }
  public List<EvsPlatformItem> items { get; set; }
 }

 internal sealed class EvsReleaseInfo {
  public bool Ok;
  public string Version;
  public string ReleasedAt;
  public string ReleaseUrl;
 }

 sealed class EvsPriorItem {
  public string LatestVersion;
  public string ReleasedAt;
 }

 sealed class EvsVpsMatch {
  public string Provider;
  public string Plan;
  public decimal PriceUsdMo;
  public int Vcpu;
  public decimal RamGb;
 }

 sealed class EvsModelRate {
  public string Id;
  public string Name;
  public decimal InputUsd1m;
  public decimal OutputUsd1m;
  public decimal CacheReadUsd1m;
  public decimal BatchDiscountPct;
  public decimal BatchInputUsd1m;
 }

 sealed class EvsCatalogSpec {
  public string Id;
  public string Name;
  public string Vendor;
  public string Category;
  public bool IsOpenSource;
  public bool CiCdReady;
  public string FreeQuotaNote;
  public decimal SoftwareMonthlyUsd;
  public string JudgeCostMode;
  public decimal FixedUsdPer1k;
  public string FixedJudgeRef;
  public string AtomKey;
  public string QuickCmd;
  public string PitfallNote;
  public string Url;

  public EvsCatalogSpec(
   string id,
   string name,
   string vendor,
   string category,
   bool isOpenSource,
   bool ciCdReady,
   string freeQuotaNote,
   decimal softwareMonthlyUsd,
   string judgeCostMode,
   decimal fixedUsdPer1k,
   string fixedJudgeRef,
   string atomKey,
   string quickCmd,
   string pitfallNote,
   string url) {
   Id = id;
   Name = name;
   Vendor = vendor;
   Category = category;
   IsOpenSource = isOpenSource;
   CiCdReady = ciCdReady;
   FreeQuotaNote = freeQuotaNote;
   SoftwareMonthlyUsd = softwareMonthlyUsd;
   JudgeCostMode = judgeCostMode;
   FixedUsdPer1k = fixedUsdPer1k;
   FixedJudgeRef = fixedJudgeRef;
   AtomKey = atomKey;
   QuickCmd = quickCmd;
   PitfallNote = pitfallNote;
   Url = url;
  }
 }

 static readonly EvsCatalogSpec[] evsCatalog = {
  // ===== 1. llm_rag_eval (7) =====
  new EvsCatalogSpec(
   "promptfoo-eval",
   "Promptfoo (开源 CLI/CI 回归评测)",
   "Promptfoo OSS",
   EvsCatLlmRagEval,
   true, true,
   "MIT 开源 $0 · 本地与 GitHub Actions 无限矩阵回归",
   0m, "flash_batch", 0m, "", "promptfoo",
   "npx promptfoo@latest init && npx promptfoo@latest eval",
   "框架本身零订阅费，大矩阵务必开启默认缓存并走 Batch 半价裁判模型控成本",
   "https://github.com/promptfoo/promptfoo"),

  new EvsCatalogSpec(
   "deepeval-oss",
   "DeepEval (Pytest 风格 LLM 单元测试)",
   "Confident AI",
   EvsCatLlmRagEval,
   true, true,
   "Apache-2.0 开源 $0 · 14+ RAG/Agent 指标 + Confident 免费云看板",
   0m, "flash_batch", 0m, "", "deepeval",
   "pip install -U deepeval && deepeval test run test_llm.py",
   "默认裁判模型为高价 GPT-4 系列，CI 务必传 --model 切换轻量 Batch 或本地 Ollama",
   "https://github.com/confident-ai/deepeval"),

  new EvsCatalogSpec(
   "ragas-eval",
   "Ragas (RAG 检索忠实度/召回率评测)",
   "Exploding Gradients",
   EvsCatLlmRagEval,
   true, true,
   "Apache-2.0 开源 $0 · 专注 RAG Faithfulness / Context Recall",
   0m, "flash_batch", 0m, "", "ragas",
   "pip install ragas && python -c \"import ragas; print(ragas.__version__)\"",
   "单条样本常触发 3-5 次内部 LLM 拆句调用，大规模评测建议限并发并开缓存",
   "https://github.com/explodinggradients/ragas"),

  new EvsCatalogSpec(
   "openai-evals-api",
   "OpenAI Evals / Responses Eval API",
   "OpenAI",
   EvsCatLlmRagEval,
   false, true,
   "平台免月费 · 仅按实际推理与 Grader Token 计费（支持 Batch -50%）",
   0m, "flagship_cache", 0m, "", "",
   "curl https://api.openai.com/v1/evals -H \"Authorization: Bearer $OPENAI_API_KEY\"",
   "托管数据集与 Grader 深度绑定 OpenAI 生态；高配 Grader 模型易推高回归账单",
   "https://platform.openai.com/docs/guides/evals"),

  new EvsCatalogSpec(
   "braintrust-eval",
   "Braintrust Eval",
   "Braintrust",
   EvsCatLlmRagEval,
   false, true,
   "Free 每月 1M Spans + 无限评测行数（Pro 起步 $249/月）",
   249m, "flash_batch", 0m, "", "",
   "npm i braintrust autoevals && npx braintrust eval",
   "免费层适合中小团队做版本 Diff 回归；超出免费配额直接跨档至 $249/月 Pro",
   "https://www.braintrust.dev/pricing"),

  new EvsCatalogSpec(
   "langsmith-eval",
   "LangSmith Eval",
   "LangChain",
   EvsCatLlmRagEval,
   false, true,
   "Developer 免费 5K Traces/月（Plus $39/席位/月）",
   39m, "flash_batch", 0m, "", "",
   "pip install langsmith && export LANGSMITH_TRACING=true",
   "线上全量 Trace 与 400 天长留存按条叠加计费，评测建议与生产追踪分项目采样",
   "https://www.langchain.com/pricing"),

  new EvsCatalogSpec(
   "opencompass-eval",
   "OpenCompass 司南 (中文开源评测)",
   "Shanghai AI Lab",
   EvsCatLlmRagEval,
   true, true,
   "Apache-2.0 开源 $0 · 内置 100+ 中英文与代码推理基准集",
   0m, "local_oss", 0m, "本地/开源权重 Judge (¥0 API)", "",
   "pip install opencompass && opencompass --datasets demo_gsm8k_chat_gen",
   "支持客观题零裁判 API 开销，跑全量中文基准需配足本地 GPU 或并发 vLLM 节点",
   "https://github.com/open-compass/opencompass"),

  // ===== 2. redteam_pentest (5) =====
  new EvsCatalogSpec(
   "nvidia-garak",
   "NVIDIA Garak (LLM 漏洞与越狱红队扫描器)",
   "NVIDIA OSS",
   EvsCatRedTeamPentest,
   true, true,
   "Apache-2.0 开源 $0 · 覆盖越狱/注入/数据泄露/幻觉探测库",
   0m, "flash_batch", 0m, "", "garak",
   "pip install garak && garak --model_type openai --model_name gpt-4o-mini --probes dan",
   "全量 Probe 一次可打出数千条攻击请求，务必先指定 --probes 子集防触发 API 限流",
   "https://github.com/NVIDIA/garak"),

  new EvsCatalogSpec(
   "promptfoo-redteam",
   "Promptfoo Red-Team (自动化 OWASP LLM Top 10)",
   "Promptfoo OSS",
   EvsCatRedTeamPentest,
   true, true,
   "MIT 开源 $0 · 一键生成 OWASP LLM Top 10 与多轮越狱报告",
   0m, "flash_batch", 0m, "", "promptfoo",
   "npx promptfoo@latest redteam init && npx promptfoo@latest redteam run",
   "多轮自适应攻击策略（Crescendo/GOAT）会放大 Token 消耗，CI 建议分层定时巡检",
   "https://www.promptfoo.dev/docs/red-team/"),

  new EvsCatalogSpec(
   "microsoft-pyrit",
   "PyRIT (微软 AI 红队渗透工具包)",
   "Microsoft OSS",
   EvsCatRedTeamPentest,
   true, true,
   "MIT 开源 $0 · 微软官方多轮对抗编排与多模态越狱引擎",
   0m, "flagship_cache", 0m, "", "",
   "pip install pyrit && python -c \"import pyrit; print(pyrit.__version__)\"",
   "架构偏企业研究级，配置攻击者/目标/评分三模型链路较繁琐，注意控制攻击轮数",
   "https://github.com/Azure/PyRIT"),

  new EvsCatalogSpec(
   "giskard-scan",
   "Giskard LLM Scan (幻觉与偏见扫描)",
   "Giskard OSS",
   EvsCatRedTeamPentest,
   true, true,
   "Apache-2.0 开源 $0 · 自动扫描提示注入、敏感信息泄露与偏见",
   0m, "flash_batch", 0m, "", "",
   "pip install \"giskard[llm]\" && python -c \"import giskard; print(giskard.__version__)\"",
   "内置探针需调用高理解力 LLM 构造对抗样本，建议绑定自定义低价 OpenAI 兼容网关",
   "https://github.com/Giskard-AI/giskard-oss"),

  new EvsCatalogSpec(
   "uk-aisi-inspect",
   "Inspect AI (UK AISI Agent 安全评测)",
   "UK AISI OSS",
   EvsCatRedTeamPentest,
   true, true,
   "MIT 开源 $0 · 内置 Docker 沙箱评测 Agent 越权与 CTF 风险",
   0m, "flagship_cache", 0m, "", "",
   "pip install inspect-ai && inspect eval inspect_evals/cybench",
   "运行工具调用与沙箱越权评测需宿主机具备 Docker 隔离环境，并限制外网访问策略",
   "https://inspect.aisi.org.uk/"),

  // ===== 3. runtime_guardrail (6) =====
  new EvsCatalogSpec(
   "nvidia-nemo-guardrails",
   "NVIDIA NeMo Guardrails (Colang 对话轨护栏)",
   "NVIDIA OSS",
   EvsCatRuntimeGuardrail,
   true, true,
   "Apache-2.0 开源 $0 · Colang 编程式输入/输出/话题轨拦截",
   0m, "flash_batch", 0m, "", "nemo_guardrails",
   "pip install nemoguardrails && nemoguardrails server --config ./config",
   "每次对话额外叠加输入与输出分类检查，高并发线上建议接轻量本地小模型降延迟",
   "https://github.com/NVIDIA/NeMo-Guardrails"),

  new EvsCatalogSpec(
   "guardrails-ai-hub",
   "Guardrails AI Hub (结构化验证与 PII 脱敏)",
   "Guardrails AI",
   EvsCatRuntimeGuardrail,
   true, true,
   "Apache-2.0 核心 $0 · Hub 提供 60+ 现成 PII/JSON/毒性校验器",
   0m, "local_oss", 0m, "本地 ONNX/Presidio 校验器 (¥0 API)", "",
   "pip install guardrails-ai && guardrails hub install hub://guardrails/detect_pii",
   "部分 Hub 高级校验器需登录拉取并占用 1-2GB 内存加载本地小模型，VPS 需留足余量",
   "https://github.com/guardrails-ai/guardrails"),

  new EvsCatalogSpec(
   "llama-guard-8b",
   "Llama Guard 3 / 4 8B (开源安全分类模型)",
   "Meta OSS",
   EvsCatRuntimeGuardrail,
   true, true,
   "开源权重 $0 · MLCommons 14 类安全风险分类 · 支持 Ollama/vLLM",
   0m, "local_oss", 0m, "本地 8B 安全分类权重 (¥0 API)", "",
   "ollama run llama-guard3:8b",
   "Q4 量化仅需约 5.5GB 显存/内存即可自建零 API 费护栏，对中文细粒度合规需配额外词表",
   "https://huggingface.co/meta-llama/Llama-Guard-3-8B"),

  new EvsCatalogSpec(
   "protectai-llm-guard",
   "ProtectAI LLM Guard (毒性/注入过滤)",
   "ProtectAI OSS",
   EvsCatRuntimeGuardrail,
   true, true,
   "MIT 开源 $0 · 纯 CPU/ONNX 即可跑 Prompt 注入、密钥与 PII 过滤",
   0m, "local_oss", 0m, "纯 CPU ONNX 分类器 (¥0 API)", "",
   "pip install llm-guard && python -c \"from llm_guard.input_scanners import PromptInjection\"",
   "首启自动下载数百 MB 级 DeBERTa/ONNX 权重，生产容器请提前预打包镜像避免冷启超时",
   "https://github.com/protectai/llm-guard"),

  new EvsCatalogSpec(
   "cloudflare-ai-gateway-guardrails",
   "Cloudflare AI Gateway Guardrails",
   "Cloudflare",
   EvsCatRuntimeGuardrail,
   false, true,
   "AI Gateway 日志/缓存免费 · 护栏走 Workers AI 每日 10K 免费 Neurons",
   5m, "fixed_usd", 0.04m, "Workers AI Llama Guard 边缘推理", "",
   "npx wrangler init ai-guard-gw && npx wrangler deploy",
   "无需改业务代码只需换 Base URL 即可挂载内容护栏与缓存，超免费 Neurons 后按量计费",
   "https://developers.cloudflare.com/ai-gateway/features/guardrails/"),

  new EvsCatalogSpec(
   "aws-bedrock-azure-guardrails",
   "AWS Bedrock Guardrails / Azure Content Safety",
   "AWS / Microsoft",
   EvsCatRuntimeGuardrail,
   false, true,
   "无固定月费 · Azure 每月 5K 免费文本单元 · Bedrock 按千单元计费",
   0m, "fixed_usd", 0.75m, "云托管内容审核 + 幻觉接地检查", "",
   "aws bedrock list-guardrails --region us-east-1",
   "合规审计与企业 SLA 最省心，但开启 Contextual Grounding 幻觉检测后千次单价显著高于开源",
   "https://aws.amazon.com/bedrock/pricing/")
 };

 static decimal EvsRoundClean(decimal value, int decimals) {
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

 static string EvsCleanText(string raw, int maxLen) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  string s;
  try {
   s = evsControlCharRegex.Replace(raw, " ").Trim();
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

 static bool EvsTryParseDecimal(object raw, out decimal value) {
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

 static int EvsParseInt(object raw, int fallback) {
  if (raw == null) return fallback;
  if (raw is int) return (int)raw;
  if (raw is long) {
   long lv = (long)raw;
   if (lv >= int.MinValue && lv <= int.MaxValue) return (int)lv;
   return fallback;
  }
  decimal dv;
  if (EvsTryParseDecimal(raw, out dv)) {
   decimal r = Math.Round(dv, 0, MidpointRounding.AwayFromZero);
   if (r >= int.MinValue && r <= int.MaxValue) return (int)r;
  }
  return fallback;
 }

 static string EvsGetDictString(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return "";
  return Convert.ToString(obj, CultureInfo.InvariantCulture) ?? "";
 }

 static string EvsSanitizeHttpsUrl(string rawUrl) {
  if (string.IsNullOrWhiteSpace(rawUrl)) return "";
  Uri parsed;
  if (Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out parsed) && IsSafeHttpsUri(parsed)) {
   return parsed.AbsoluteUri;
  }
  return "";
 }

 static string EvsNormalizeIsoTimestamp(string raw) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  DateTimeOffset dt;
  if (DateTimeOffset.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt)) {
   return dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  }
  return EvsCleanText(raw, 24);
 }

 static bool EvsTryReadUsdCnyFromFxFile(string path, out decimal rate) {
  rate = 0m;
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
  try {
   string raw = ReadTextReadOnlyShared(path);
   if (!IsLikelyValidJson(raw)) return false;
   var root = Codec().DeserializeObject(raw) as Dictionary<string, object>;
   if (root == null) return false;

   object topObj;
   decimal parsed;
   if (root.TryGetValue("usd_cny", out topObj) && EvsTryParseDecimal(topObj, out parsed)) {
    if (parsed >= EvsMinUsdCny && parsed <= EvsMaxUsdCny) {
     rate = EvsRoundClean(parsed, 4);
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
      if (!string.Equals(EvsGetDictString(cur, "code").Trim(), "USD", StringComparison.OrdinalIgnoreCase)) continue;
      object cnyObj;
      if (cur.TryGetValue("cny_per_unit", out cnyObj) && EvsTryParseDecimal(cnyObj, out parsed)) {
       if (parsed >= EvsMinUsdCny && parsed <= EvsMaxUsdCny) {
        rate = EvsRoundClean(parsed, 4);
        return true;
       }
      }
      object upcObj;
      decimal upc;
      if (cur.TryGetValue("units_per_cny", out upcObj) && EvsTryParseDecimal(upcObj, out upc) && upc > 0.05m) {
       decimal inv = 1m / upc;
       if (inv >= EvsMinUsdCny && inv <= EvsMaxUsdCny) {
        rate = EvsRoundClean(inv, 4);
        return true;
       }
      }
     }
    }
   }
  } catch (Exception) { }
  return false;
 }

 static bool EvsTryReadUsdCnyFromHead(string path, out decimal rate) {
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
    var m = evsUsdCnyHeadRegex.Match(head);
    decimal parsed;
    if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)) {
     if (parsed >= EvsMinUsdCny && parsed <= EvsMaxUsdCny) {
      rate = EvsRoundClean(parsed, 4);
      return true;
     }
    }
   } catch (RegexMatchTimeoutException) { }
  } catch (Exception) { }
  return false;
 }

 internal static decimal ReadAiEvalGuardrailUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return EvsFallbackUsdCny;
  decimal rate;
  if (EvsTryReadUsdCnyFromFxFile(Path.Combine(cacheDir, "live-fx-payment.json"), out rate)) {
   return rate;
  }
  if (EvsTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-sms-prices.json"), out rate)) {
   return rate;
  }
  if (EvsTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-model-radar.json"), out rate)) {
   return rate;
  }
  return EvsFallbackUsdCny;
 }

 internal static EvsJudgeRefs ComputeAiEvalJudgeRefs(string modelRadarRaw, string apiDiscountsRaw, decimal usdCny) {
  decimal safeFx = (usdCny >= EvsMinUsdCny && usdCny <= EvsMaxUsdCny) ? EvsRoundClean(usdCny, 4) : EvsFallbackUsdCny;
  var ratesById = new Dictionary<string, EvsModelRate>(128, StringComparer.OrdinalIgnoreCase);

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
       string id = EvsCleanText(EvsGetDictString(row, "id"), 80);
       if (string.IsNullOrEmpty(id)) continue;
       decimal inUsd = 0m, outUsd = 0m, cacheUsd = 0m;
       object inObj, outObj, cObj;
       if (!row.TryGetValue("input_usd_1m", out inObj) || !EvsTryParseDecimal(inObj, out inUsd) || inUsd <= 0m) continue;
       if (!row.TryGetValue("output_usd_1m", out outObj) || !EvsTryParseDecimal(outObj, out outUsd) || outUsd <= 0m) continue;
       if (row.TryGetValue("cache_read_usd_1m", out cObj)) EvsTryParseDecimal(cObj, out cacheUsd);
       if (cacheUsd < 0m) cacheUsd = 0m;
       string name = EvsCleanText(EvsGetDictString(row, "name"), 60);
       if (string.IsNullOrEmpty(name)) name = id;
       ratesById[id] = new EvsModelRate {
        Id = id,
        Name = name,
        InputUsd1m = inUsd,
        OutputUsd1m = outUsd,
        CacheReadUsd1m = cacheUsd,
        BatchDiscountPct = 0m,
        BatchInputUsd1m = 0m
       };
      }
     }
    }
   } catch (Exception) { }
  }

  if (!string.IsNullOrWhiteSpace(apiDiscountsRaw) && IsLikelyValidJson(apiDiscountsRaw)) {
   try {
    var root = Codec().DeserializeObject(apiDiscountsRaw) as Dictionary<string, object>;
    object itemsObj;
    if (root != null && root.TryGetValue("items", out itemsObj)) {
     var list = itemsObj as IList;
     if (list != null) {
      for (int i = 0; i < list.Count; i++) {
       var row = list[i] as Dictionary<string, object>;
       if (row == null) continue;
       string id = EvsCleanText(EvsGetDictString(row, "model_id"), 80);
       if (string.IsNullOrEmpty(id)) continue;
       decimal inUsd = 0m, cacheUsd = 0m, batchPct = 0m, batchInUsd = 0m;
       object inObj, cObj, bpObj, biObj;
       if (row.TryGetValue("input_usd_1m", out inObj)) EvsTryParseDecimal(inObj, out inUsd);
       if (row.TryGetValue("cache_read_usd_1m", out cObj)) EvsTryParseDecimal(cObj, out cacheUsd);
       if (row.TryGetValue("batch_discount_pct", out bpObj)) EvsTryParseDecimal(bpObj, out batchPct);
       if (row.TryGetValue("batch_input_usd_1m", out biObj)) EvsTryParseDecimal(biObj, out batchInUsd);
       string name = EvsCleanText(EvsGetDictString(row, "name"), 60);

       EvsModelRate existing;
       if (ratesById.TryGetValue(id, out existing)) {
        if (batchPct > 0m && batchPct <= 90m) existing.BatchDiscountPct = batchPct;
        if (batchInUsd > 0m) existing.BatchInputUsd1m = batchInUsd;
        if (existing.CacheReadUsd1m <= 0m && cacheUsd > 0m) existing.CacheReadUsd1m = cacheUsd;
        if (!string.IsNullOrEmpty(name)) existing.Name = name;
       } else if (inUsd > 0m) {
        ratesById[id] = new EvsModelRate {
         Id = id,
         Name = string.IsNullOrEmpty(name) ? id : name,
         InputUsd1m = inUsd,
         OutputUsd1m = inUsd * 4m,
         CacheReadUsd1m = cacheUsd > 0m ? cacheUsd : 0m,
         BatchDiscountPct = (batchPct > 0m && batchPct <= 90m) ? batchPct : 0m,
         BatchInputUsd1m = batchInUsd > 0m ? batchInUsd : 0m
        };
       }
      }
     }
    }
   } catch (Exception) { }
  }

  decimal bestFlashUsd1k = 0m;
  string bestFlashModel = "";
  decimal bestFlagshipUsd1k = 0m;
  string bestFlagshipModel = "";

  foreach (var kv in ratesById) {
   var m = kv.Value;
   if (m.InputUsd1m <= 0m || m.OutputUsd1m <= 0m) continue;

   decimal batchFactor = (m.BatchDiscountPct > 0m && m.BatchDiscountPct <= 90m)
    ? (1m - m.BatchDiscountPct / 100m)
    : 0m;
   decimal batchUsd1k = 0m;
   if (batchFactor > 0m) {
    decimal effBatchIn = m.BatchInputUsd1m > 0m ? m.BatchInputUsd1m : (m.InputUsd1m * batchFactor);
    decimal effBatchOut = m.OutputUsd1m * batchFactor;
    batchUsd1k = EvsInputMillionsPer1k * effBatchIn + EvsOutputMillionsPer1k * effBatchOut;
   }

   decimal cacheUsd1k = 0m;
   if (m.CacheReadUsd1m > 0m && m.CacheReadUsd1m < m.InputUsd1m) {
    decimal effCacheIn = (1m - EvsCacheHitRatio) * m.InputUsd1m + EvsCacheHitRatio * m.CacheReadUsd1m;
    cacheUsd1k = EvsInputMillionsPer1k * effCacheIn + EvsOutputMillionsPer1k * m.OutputUsd1m;
   }

   // 1. Cheapest Flash / Mini Batch -50% (or Prompt-Cache) Judge
   if (batchUsd1k > 0m && m.InputUsd1m <= 0.5m) {
    if (bestFlashUsd1k <= 0m || batchUsd1k < bestFlashUsd1k) {
     bestFlashUsd1k = batchUsd1k;
     int discPct = (int)Math.Round(m.BatchDiscountPct, 0, MidpointRounding.AwayFromZero);
     bestFlashModel = EvsCleanText(m.Name, 32) + " (Batch -" + discPct.ToString(CultureInfo.InvariantCulture) + "%)";
    }
   } else if (cacheUsd1k > 0m && m.InputUsd1m <= 0.2m && bestFlashUsd1k <= 0m) {
    bestFlashUsd1k = cacheUsd1k;
    bestFlashModel = EvsCleanText(m.Name, 32) + " (Prompt Cache)";
   }

   // 2. Flagship Sonnet / GPT-4.1 / GPT-5 Prompt-Cache or Batch Judge
   bool isFlagship = false;
   try {
    isFlagship = evsFlagshipJudgeModelRegex.IsMatch(m.Id);
   } catch (RegexMatchTimeoutException) { }
   if (isFlagship && m.InputUsd1m >= 1.0m && m.InputUsd1m <= 5.0m) {
    decimal candUsd = 0m;
    string candTag = "";
    if (cacheUsd1k > 0m && (batchUsd1k <= 0m || cacheUsd1k <= batchUsd1k)) {
     candUsd = cacheUsd1k;
     candTag = "Prompt Cache";
    } else if (batchUsd1k > 0m) {
     candUsd = batchUsd1k;
     int discPct = (int)Math.Round(m.BatchDiscountPct, 0, MidpointRounding.AwayFromZero);
     candTag = "Batch -" + discPct.ToString(CultureInfo.InvariantCulture) + "%";
    }
    if (candUsd > 0m && (bestFlagshipUsd1k <= 0m || candUsd < bestFlagshipUsd1k)) {
     bestFlagshipUsd1k = candUsd;
     bestFlagshipModel = EvsCleanText(m.Name, 32) + " (" + candTag + ")";
    }
   }
  }

  if (bestFlashUsd1k <= 0m) {
   bestFlashUsd1k = EvsFallbackFlashJudgeUsd1k;
   bestFlashModel = "Flash Judge (Batch -50% 基准)";
  }
  if (bestFlagshipUsd1k <= 0m) {
   bestFlagshipUsd1k = EvsFallbackFlagshipJudgeUsd1k;
   bestFlagshipModel = "Sonnet / GPT-4.1 (Cache 基准)";
  }

  return new EvsJudgeRefs {
   flash_batch_cny_1k = EvsRoundClean(bestFlashUsd1k * safeFx, 2),
   flash_batch_model = EvsCleanText(bestFlashModel, 44),
   flagship_cache_cny_1k = EvsRoundClean(bestFlagshipUsd1k * safeFx, 2),
   flagship_cache_model = EvsCleanText(bestFlagshipModel, 44),
   local_oss_cny_1k = 0m,
   local_oss_model = "本地开源 Judge (Llama Guard / Ollama ¥0)",
   basis_note = "每条断言按 1,200 输入 + 200 输出 Token 核算"
  };
 }

 static void EvsParseVpsMatches(string vpsRaw, out EvsVpsMatch best1c2g, out EvsVpsMatch best2c4g) {
  best1c2g = null;
  best2c4g = null;
  if (string.IsNullOrWhiteSpace(vpsRaw) || !IsLikelyValidJson(vpsRaw)) return;
  try {
   var root = Codec().DeserializeObject(vpsRaw) as Dictionary<string, object>;
   if (root == null) return;
   object rowsObj;
   if (!root.TryGetValue("rows", out rowsObj)) return;
   var rows = rowsObj as IList;
   if (rows == null) return;

   for (int i = 0; i < rows.Count; i++) {
    var row = rows[i] as Dictionary<string, object>;
    if (row == null) continue;
    object pObj, ramObj;
    decimal priceUsd = 0m, ramGb = 0m;
    if (!row.TryGetValue("price_usd_month", out pObj) || !EvsTryParseDecimal(pObj, out priceUsd) || priceUsd <= 0m || priceUsd > 5000m) continue;
    if (!row.TryGetValue("ram_gb", out ramObj) || !EvsTryParseDecimal(ramObj, out ramGb) || ramGb <= 0m) continue;
    int vcpu = row.ContainsKey("vcpu") ? EvsParseInt(row["vcpu"], 0) : 0;
    if (vcpu <= 0) continue;
    string provider = EvsCleanText(EvsGetDictString(row, "provider"), 32);
    string plan = EvsCleanText(EvsGetDictString(row, "plan"), 36);
    if (string.IsNullOrEmpty(provider)) continue;

    var cand = new EvsVpsMatch {
     Provider = provider,
     Plan = plan,
     PriceUsdMo = EvsRoundClean(priceUsd, 2),
     Vcpu = vcpu,
     RamGb = EvsRoundClean(ramGb, 2)
    };

    if (vcpu >= 1 && ramGb >= 2m) {
     if (best1c2g == null || cand.PriceUsdMo < best1c2g.PriceUsdMo || (cand.PriceUsdMo == best1c2g.PriceUsdMo && cand.RamGb > best1c2g.RamGb)) {
      best1c2g = cand;
     }
    }
    if (vcpu >= 2 && ramGb >= 4m) {
     if (best2c4g == null || cand.PriceUsdMo < best2c4g.PriceUsdMo || (cand.PriceUsdMo == best2c4g.PriceUsdMo && cand.RamGb > best2c4g.RamGb)) {
      best2c4g = cand;
     }
    }
   }
  } catch (Exception) { }
 }

 static bool EvsIsRollingTag(string tag) {
  if (string.IsNullOrWhiteSpace(tag)) return true;
  try {
   return evsRollingTagRegex.IsMatch(tag.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static string EvsNormalizeReleaseTag(string rawTag) {
  string cleaned = EvsCleanText(rawTag, 36);
  if (string.IsNullOrEmpty(cleaned)) return "";
  try {
   var m = evsSemverExtractRegex.Match(cleaned);
   if (m.Success) {
    return "v" + m.Groups[1].Value;
   }
  } catch (RegexMatchTimeoutException) { }
  return cleaned;
 }

 static string EvsExtractReleaseVersion(string releaseUrl, string entryId, string entryTitle) {
  if (!string.IsNullOrEmpty(releaseUrl)) {
   try {
    var m = evsReleaseTagUrlRegex.Match(releaseUrl);
    if (m.Success) {
     string rawTag = m.Groups[1].Value;
     try { rawTag = Uri.UnescapeDataString(rawTag); } catch (Exception) { }
     string norm = EvsNormalizeReleaseTag(rawTag);
     if (!string.IsNullOrEmpty(norm)) return norm;
    }
   } catch (RegexMatchTimeoutException) { }
  }
  if (!string.IsNullOrEmpty(entryId)) {
   try {
    var m = evsAtomIdTagRegex.Match(entryId);
    if (m.Success) {
     string norm = EvsNormalizeReleaseTag(m.Groups[1].Value);
     if (!string.IsNullOrEmpty(norm)) return norm;
    }
   } catch (RegexMatchTimeoutException) { }
  }
  return EvsNormalizeReleaseTag(entryTitle);
 }

 internal static EvsReleaseInfo ParseAiEvalGuardrailReleaseAtom(string xmlRaw, string fallbackRepo) {
  var result = new EvsReleaseInfo { Ok = false, Version = "", ReleasedAt = "", ReleaseUrl = "" };
  if (string.IsNullOrWhiteSpace(xmlRaw)) return result;

  try {
   var settings = new XmlReaderSettings {
    DtdProcessing = DtdProcessing.Prohibit,
    XmlResolver = null,
    MaxCharactersInDocument = 8000000,
    IgnoreComments = true,
    IgnoreWhitespace = true
   };

   EvsReleaseInfo firstCandidate = null;
   EvsReleaseInfo preferredCandidate = null;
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

      string safeLink = EvsSanitizeHttpsUrl(linkHref);
      if (string.IsNullOrEmpty(safeLink) && !string.IsNullOrEmpty(fallbackRepo)) {
       safeLink = EvsSanitizeHttpsUrl("https://github.com/" + fallbackRepo + "/releases");
      }
      string version = EvsExtractReleaseVersion(safeLink, entryId, title);
      string normDate = EvsNormalizeIsoTimestamp(updated);

      if (!string.IsNullOrEmpty(version)) {
       var cand = new EvsReleaseInfo {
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
        || version.IndexOf("-next", StringComparison.OrdinalIgnoreCase) >= 0
        || version.IndexOf("a", StringComparison.OrdinalIgnoreCase) > 1 && version.IndexOf("alpha", StringComparison.OrdinalIgnoreCase) >= 0
        || version.IndexOf(".dev", StringComparison.OrdinalIgnoreCase) >= 0;
       if (preferredCandidate == null && !EvsIsRollingTag(version) && !isPrerelease) {
        preferredCandidate = cand;
        break;
       }
      }
      if (entriesSeen >= EvsMaxAtomEntries) break;
     }
    }
   }

   if (preferredCandidate != null) return preferredCandidate;
   if (firstCandidate != null) return firstCandidate;
  } catch (Exception) { }

  return result;
 }

 static Dictionary<string, EvsPriorItem> ParseExistingAiEvalGuardrailCache(string existingRaw) {
  var map = new Dictionary<string, EvsPriorItem>(32, StringComparer.OrdinalIgnoreCase);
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
    string id = EvsCleanText(EvsGetDictString(row, "id"), 48);
    if (string.IsNullOrEmpty(id)) continue;
    map[id] = new EvsPriorItem {
     LatestVersion = EvsCleanText(EvsGetDictString(row, "latest_version"), 36),
     ReleasedAt = EvsNormalizeIsoTimestamp(EvsGetDictString(row, "released_at"))
    };
   }
  } catch (Exception) {
   map.Clear();
  }
  return map;
 }

 internal static string BuildAiEvalGuardrailRadarJson(
  Dictionary<string, EvsReleaseInfo> liveAtoms,
  string modelRadarRaw,
  string apiDiscountsRaw,
  string vpsPricesRaw,
  string existingCacheRaw,
  decimal usdCny) {
  var priorMap = ParseExistingAiEvalGuardrailCache(existingCacheRaw);

  decimal safeFx = (usdCny >= EvsMinUsdCny && usdCny <= EvsMaxUsdCny)
   ? EvsRoundClean(usdCny, 4)
   : EvsFallbackUsdCny;

  EvsReleaseInfo promptfooRel = null;
  EvsReleaseInfo deepevalRel = null;
  EvsReleaseInfo ragasRel = null;
  EvsReleaseInfo nemoRel = null;
  EvsReleaseInfo garakRel = null;
  if (liveAtoms != null) {
   liveAtoms.TryGetValue("promptfoo", out promptfooRel);
   liveAtoms.TryGetValue("deepeval", out deepevalRel);
   liveAtoms.TryGetValue("ragas", out ragasRel);
   liveAtoms.TryGetValue("nemo_guardrails", out nemoRel);
   liveAtoms.TryGetValue("garak", out garakRel);
  }

  bool okPromptfoo = promptfooRel != null && promptfooRel.Ok;
  bool okDeepEval = deepevalRel != null && deepevalRel.Ok;
  bool okRagas = ragasRel != null && ragasRel.Ok;
  bool okNemo = nemoRel != null && nemoRel.Ok;
  bool okGarak = garakRel != null && garakRel.Ok;

  int liveSourcesOk = (okPromptfoo ? 1 : 0) + (okDeepEval ? 1 : 0) + (okRagas ? 1 : 0) + (okNemo ? 1 : 0) + (okGarak ? 1 : 0);

  // If all 5 remote Atom feeds fail and a valid prior cache exists, return null to preserve prior cache.
  if (liveSourcesOk == 0 && priorMap.Count > 0) {
   return null;
  }

  var judgeRefs = ComputeAiEvalJudgeRefs(modelRadarRaw, apiDiscountsRaw, safeFx);

  EvsVpsMatch vps1c2g;
  EvsVpsMatch vps2c4g;
  EvsParseVpsMatches(vpsPricesRaw, out vps1c2g, out vps2c4g);

  decimal vps1c2gCny = vps1c2g != null ? EvsRoundClean(vps1c2g.PriceUsdMo * safeFx, 2) : EvsRoundClean(3.0m * safeFx, 2);
  string vps1c2gLabel = vps1c2g != null
   ? (vps1c2g.Provider + " " + vps1c2g.Plan + " (" + vps1c2g.Vcpu.ToString(CultureInfo.InvariantCulture) + "C/" + vps1c2g.RamGb.ToString("0.#", CultureInfo.InvariantCulture) + "G)")
   : "1C 2G CPU VPS 基准";

  decimal vps2c4gCny = vps2c4g != null ? EvsRoundClean(vps2c4g.PriceUsdMo * safeFx, 2) : EvsRoundClean(4.5m * safeFx, 2);
  string vps2c4gLabel = vps2c4g != null
   ? (vps2c4g.Provider + " " + vps2c4g.Plan + " (" + vps2c4g.Vcpu.ToString(CultureInfo.InvariantCulture) + "C/" + vps2c4g.RamGb.ToString("0.#", CultureInfo.InvariantCulture) + "G)")
   : "2C 4G CPU VPS 基准";

  string nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  var items = new List<EvsPlatformItem>(evsCatalog.Length);

  int catEval = 0, catRed = 0, catGuard = 0;
  int liveVerifiedItems = 0, openSourceCount = 0, ciCdCount = 0;

  for (int i = 0; i < evsCatalog.Length; i++) {
   var spec = evsCatalog[i];
   string safeUrl = EvsSanitizeHttpsUrl(spec.Url);
   if (string.IsNullOrEmpty(safeUrl)) continue;

   EvsPriorItem prior = null;
   priorMap.TryGetValue(spec.Id, out prior);

   string latestVersion = "";
   string releasedAt = "";
   bool liveVerified = false;

   if (!string.IsNullOrEmpty(spec.AtomKey)) {
    EvsReleaseInfo rel = null;
    if (liveAtoms != null) liveAtoms.TryGetValue(spec.AtomKey, out rel);
    if (rel != null && rel.Ok) {
     latestVersion = EvsCleanText(rel.Version, 36);
     releasedAt = EvsNormalizeIsoTimestamp(rel.ReleasedAt);
     liveVerified = true;
    } else if (prior != null) {
     latestVersion = EvsCleanText(prior.LatestVersion, 36);
     releasedAt = EvsNormalizeIsoTimestamp(prior.ReleasedAt);
    }
   }

   decimal judge1kCny;
   string judgeModelRef;
   if (string.Equals(spec.JudgeCostMode, "flash_batch", StringComparison.Ordinal)) {
    judge1kCny = judgeRefs.flash_batch_cny_1k;
    judgeModelRef = judgeRefs.flash_batch_model;
   } else if (string.Equals(spec.JudgeCostMode, "flagship_cache", StringComparison.Ordinal)) {
    judge1kCny = judgeRefs.flagship_cache_cny_1k;
    judgeModelRef = judgeRefs.flagship_cache_model;
   } else if (string.Equals(spec.JudgeCostMode, "fixed_usd", StringComparison.Ordinal)) {
    judge1kCny = EvsRoundClean(spec.FixedUsdPer1k * safeFx, 2);
    judgeModelRef = spec.FixedJudgeRef;
   } else {
    judge1kCny = 0m;
    judgeModelRef = string.IsNullOrEmpty(spec.FixedJudgeRef) ? judgeRefs.local_oss_model : spec.FixedJudgeRef;
   }

   if (string.Equals(spec.Category, EvsCatLlmRagEval, StringComparison.Ordinal)) catEval++;
   else if (string.Equals(spec.Category, EvsCatRedTeamPentest, StringComparison.Ordinal)) catRed++;
   else if (string.Equals(spec.Category, EvsCatRuntimeGuardrail, StringComparison.Ordinal)) catGuard++;

   if (liveVerified) liveVerifiedItems++;
   if (spec.IsOpenSource) openSourceCount++;
   if (spec.CiCdReady) ciCdCount++;

   items.Add(new EvsPlatformItem {
    id = spec.Id,
    name = spec.Name,
    vendor = spec.Vendor,
    category = spec.Category,
    is_open_source = spec.IsOpenSource,
    ci_cd_ready = spec.CiCdReady,
    free_quota_note = EvsCleanText(spec.FreeQuotaNote, 58),
    software_monthly_usd = EvsRoundClean(spec.SoftwareMonthlyUsd, 2),
    judge_1k_runs_cny = EvsRoundClean(judge1kCny, 2),
    judge_model_ref = EvsCleanText(judgeModelRef, 44),
    latest_version = latestVersion,
    released_at = releasedAt,
    live_verified = liveVerified,
    quick_cmd = EvsCleanText(spec.QuickCmd, 140),
    pitfall_note = EvsCleanText(spec.PitfallNote, 72),
    url = safeUrl
   });
  }

  var payload = new EvsRadarPayload {
   updated_at = nowIso,
   usd_cny = safeFx,
   sources = new EvsSources {
    promptfoo_atom = new EvsSourceStatus { ok = okPromptfoo, detail = okPromptfoo ? promptfooRel.Version : "" },
    deepeval_atom = new EvsSourceStatus { ok = okDeepEval, detail = okDeepEval ? deepevalRel.Version : "" },
    ragas_atom = new EvsSourceStatus { ok = okRagas, detail = okRagas ? ragasRel.Version : "" },
    nemo_guardrails_atom = new EvsSourceStatus { ok = okNemo, detail = okNemo ? nemoRel.Version : "" },
    garak_atom = new EvsSourceStatus { ok = okGarak, detail = okGarak ? garakRel.Version : "" }
   },
   judge_refs = judgeRefs,
   selfhost_refs = new EvsSelfHostRefs {
    vps_1c2g_cny_mo = vps1c2gCny,
    vps_1c2g_label = EvsCleanText(vps1c2gLabel, 48),
    vps_2c4g_cny_mo = vps2c4gCny,
    vps_2c4g_label = EvsCleanText(vps2c4gLabel, 48)
   },
   summary = new EvsRadarSummary {
    total = items.Count,
    live_sources_ok = liveSourcesOk,
    live_sources_total = 5,
    live_verified_items = liveVerifiedItems,
    open_source_count = openSourceCount,
    ci_cd_count = ciCdCount,
    cheapest_judge_1k_cny = judgeRefs.flash_batch_cny_1k,
    cheapest_judge_model = judgeRefs.flash_batch_model,
    cheapest_vps_cny_mo = vps1c2gCny,
    categories = new EvsCategoriesSummary {
     llm_rag_eval = catEval,
     redteam_pentest = catRed,
     runtime_guardrail = catGuard
    }
   },
   items = items
  };

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  // Progressive trimmer to strictly enforce <= 26,624 bytes (UTF-8 no BOM)
  if (utf8NoBom.GetByteCount(serialized) > EvsMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = EvsCleanText(payload.items[i].pitfall_note, 44);
    payload.items[i].free_quota_note = EvsCleanText(payload.items[i].free_quota_note, 38);
    payload.items[i].quick_cmd = EvsCleanText(payload.items[i].quick_cmd, 96);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > EvsMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = EvsCleanText(payload.items[i].pitfall_note, 26);
    payload.items[i].free_quota_note = EvsCleanText(payload.items[i].free_quota_note, 24);
    payload.items[i].quick_cmd = EvsCleanText(payload.items[i].quick_cmd, 64);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > EvsMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = "";
    payload.items[i].free_quota_note = EvsCleanText(payload.items[i].free_quota_note, 20);
    payload.items[i].quick_cmd = EvsCleanText(payload.items[i].quick_cmd, 48);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > EvsMaxPayloadBytes) {
   return null;
  }

  return serialized;
 }

 static async Task<string> ReadAiEvalGuardrailBoundedStringAsync(HttpResponseMessage resp, int maxBytes, CancellationToken ct) {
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

 static async Task<string> FetchAiEvalGuardrailAtomAsync(HttpClient primary, HttpClient fallback, string url) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(EvsSourceTimeoutSeconds))) {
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
        attemptCts.CancelAfter(TimeSpan.FromSeconds(EvsPrimaryAttemptSeconds));
       }
       using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, "application/atom+xml,application/xml,text/xml;q=0.9,*/*;q=0.8", attemptCts.Token)) {
        if (!resp.IsSuccessStatusCode) {
         if (hasFallback) continue;
         return null;
        }
        return await ReadAiEvalGuardrailBoundedStringAsync(resp, EvsMaxResponseBytes, attemptCts.Token);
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

 static string ReadAiEvalGuardrailOptionalFile(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   string content = ReadTextReadOnlyShared(path);
   return IsLikelyValidJson(content) ? content : null;
  } catch (Exception) {
   return null;
  }
 }

 internal static async Task<string> BuildAiEvalGuardrailRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  string modelRadarRaw = null;
  string apiDiscountsRaw = null;
  string vpsRaw = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = ReadAiEvalGuardrailOptionalFile(Path.Combine(cacheDir, "live-eval-security.json"));
   modelRadarRaw = ReadAiEvalGuardrailOptionalFile(Path.Combine(cacheDir, "live-model-radar.json"));
   apiDiscountsRaw = ReadAiEvalGuardrailOptionalFile(Path.Combine(cacheDir, "live-api-discounts.json"));
   vpsRaw = ReadAiEvalGuardrailOptionalFile(Path.Combine(cacheDir, "live-vps-prices.json"));
  }
  decimal usdCny = ReadAiEvalGuardrailUsdCny(cacheDir);

  var liveAtoms = new Dictionary<string, EvsReleaseInfo>(5, StringComparer.OrdinalIgnoreCase);
  var atomLock = new object();

  var atomEndpoints = new Tuple<string, string, string>[] {
   Tuple.Create("promptfoo", EvsPromptfooAtomUrl, "promptfoo/promptfoo"),
   Tuple.Create("deepeval", EvsDeepEvalAtomUrl, "confident-ai/deepeval"),
   Tuple.Create("ragas", EvsRagasAtomUrl, "explodinggradients/ragas"),
   Tuple.Create("nemo_guardrails", EvsNemoAtomUrl, "NVIDIA/NeMo-Guardrails"),
   Tuple.Create("garak", EvsGarakAtomUrl, "NVIDIA/garak")
  };

  using (var gate = new SemaphoreSlim(EvsConcurrency, EvsConcurrency)) {
   var tasks = new List<Task>(atomEndpoints.Length);
   for (int i = 0; i < atomEndpoints.Length; i++) {
    var ep = atomEndpoints[i];
    tasks.Add(RunThrottledAsync(gate, async () => {
     string xmlRaw = await FetchAiEvalGuardrailAtomAsync(primary, fallback, ep.Item2);
     if (string.IsNullOrWhiteSpace(xmlRaw)) return;
     var parsed = await Task.Run(() => ParseAiEvalGuardrailReleaseAtom(xmlRaw, ep.Item3));
     if (parsed != null && parsed.Ok) {
      lock (atomLock) {
       liveAtoms[ep.Item1] = parsed;
      }
     }
    }));
   }
   await Task.WhenAll(tasks);
  }

  return await Task.Run(() => BuildAiEvalGuardrailRadarJson(liveAtoms, modelRadarRaw, apiDiscountsRaw, vpsRaw, existingRaw, usdCny));
 }

 internal static void SaveAiEvalGuardrailCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid eval-security radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > EvsMaxPayloadBytes) {
   throw new InvalidDataException("Eval-security radar cache exceeds 26624 byte limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  Directory.CreateDirectory(cacheDir);
  string livePath = Path.Combine(cacheDir, "live-eval-security.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncAiEvalGuardrailRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-eval-security.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, AiEvalGuardrailTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["eval-security.jsonState"] = "ok";
    data["eval-security.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm");
   }
   return;
  }

  try {
   string payload = await BuildAiEvalGuardrailRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > EvsMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["eval-security.jsonState"] = "error"; }
    }
    return;
   }
   SaveLiveCache("eval-security.json", payload);
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["eval-security.jsonState"] = "error"; }
   }
  }
 }
}
