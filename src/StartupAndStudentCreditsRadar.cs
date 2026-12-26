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
 internal static readonly TimeSpan CreditsPerksRadarTtl = TimeSpan.FromMinutes(360);

 const int CpMaxPayloadBytes = 26624;
 const int CpSourceTimeoutSeconds = 12;
 const int CpPrimaryAttemptSeconds = 7;
 const int CpMaxResponseBytes = 2 * 1024 * 1024;

 const decimal CpFallbackUsdCny = 7.25m;
 const decimal CpMinUsdCny = 6.0m;
 const decimal CpMaxUsdCny = 8.5m;

 const string CpTrackIndie = "indie_no_company";
 const string CpTrackStudent = "student_edu";
 const string CpTrackOpenSource = "open_source";
 const string CpTrackStartup = "registered_startup";

 const string CpDiffEasy = "极易·即申即用";
 const string CpDiffMedium = "中等·需材料审核";
 const string CpDiffStrict = "严格·人工复核";

 const string CpFreeForDevUrl = "https://raw.githubusercontent.com/ripienaar/free-for-dev/master/README.md";

 static readonly TimeSpan cpRegexTimeout = TimeSpan.FromMilliseconds(500);

 static readonly Regex cpUsdCnyHeadRegex = new Regex(
  @"""usd_cny""\s*:\s*([0-9]+(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  cpRegexTimeout);

 static readonly Regex cpHtmlPrefixRegex = new Regex(
  @"\A[\uFEFF\s]*(?:<!DOCTYPE\b|<html\b)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  cpRegexTimeout);

 static readonly Regex cpMarkdownLinkRegex = new Regex(
  @"\]\(\s*(https?://[^)\s""<>]+)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  cpRegexTimeout);

 static readonly Regex cpControlCharRegex = new Regex(
  @"[\r\n\t\x00-\x1F\x7F]+",
  RegexOptions.Compiled,
  cpRegexTimeout);

 static readonly Regex cpMarketNoiseRegex = new Regex(
  @"(?i)(?:测试商品|补差价|运费专拍|占位链接)",
  RegexOptions.Compiled,
  cpRegexTimeout);

 static readonly string[] cpTrackedMarketKeys = {
  "vcc",
  "github account",
  "apple id",
  "phone verification"
 };

 public sealed class CreditsPerksSourceStatus {
  public bool ok { get; set; }
  public string url { get; set; }
  public int host_count { get; set; }
  public int matched_programs { get; set; }
 }

 public sealed class CreditsPerksSources {
  public CreditsPerksSourceStatus free_for_dev { get; set; }
 }

 public sealed class CreditsPerksMarketPrereq {
  public string product { get; set; }
  public string label { get; set; }
  public decimal? floor_cny { get; set; }
  public string site { get; set; }
  public string shop { get; set; }
  public bool warranted { get; set; }
 }

 public sealed class CreditsPerksTrackSums {
  public int indie_no_company_count { get; set; }
  public decimal indie_no_company_usd { get; set; }
  public int student_edu_count { get; set; }
  public decimal student_edu_usd { get; set; }
  public int open_source_count { get; set; }
  public decimal open_source_usd { get; set; }
  public int registered_startup_count { get; set; }
  public decimal registered_startup_usd { get; set; }
 }

 public sealed class CreditsPerksSummary {
  public int total { get; set; }
  public decimal total_value_usd { get; set; }
  public decimal total_value_cny { get; set; }
  public int no_card_count { get; set; }
  public decimal no_card_value_usd { get; set; }
  public int no_company_count { get; set; }
  public decimal no_company_value_usd { get; set; }
  public int covers_ai_count { get; set; }
  public int ffd_verified_count { get; set; }
  public int live_verified_count { get; set; }
  public CreditsPerksTrackSums tracks { get; set; }
 }

 public sealed class CreditsPerksItem {
  public string id { get; set; }
  public string name { get; set; }
  public string provider { get; set; }
  public string track { get; set; }
  public decimal value_usd { get; set; }
  public decimal value_cny { get; set; }
  public string validity_label { get; set; }
  public bool needs_card { get; set; }
  public bool needs_company { get; set; }
  public string difficulty { get; set; }
  public bool covers_ai_models { get; set; }
  public string prereq_note { get; set; }
  public string market_prereq_label { get; set; }
  public decimal? market_prereq_cny { get; set; }
  public bool ffd_verified { get; set; }
  public bool live_verified { get; set; }
  public string apply_tip_cn { get; set; }
  public string url { get; set; }
 }

 public sealed class CreditsPerksPayload {
  public string updated_at { get; set; }
  public decimal usd_cny { get; set; }
  public CreditsPerksSources sources { get; set; }
  public Dictionary<string, CreditsPerksMarketPrereq> market_prereqs { get; set; }
  public CreditsPerksSummary summary { get; set; }
  public List<CreditsPerksItem> items { get; set; }
 }

 internal sealed class CpMarketFloorQuote {
  public string Product;
  public decimal PriceCny;
  public string Site;
  public string Shop;
  public bool Warranted;
 }

 sealed class CpProgramSpec {
  public string Id;
  public string Name;
  public string Provider;
  public string Track;
  public decimal ValueUsd;
  public string ValidityLabel;
  public bool NeedsCard;
  public bool NeedsCompany;
  public string Difficulty;
  public bool CoversAiModels;
  public string PrereqNote;
  public string MarketPrereqKey;
  public string[] FfdHosts;
  public string ApplyTipCn;
  public string Url;

  public CpProgramSpec(
   string id,
   string name,
   string provider,
   string track,
   decimal valueUsd,
   string validityLabel,
   bool needsCard,
   bool needsCompany,
   string difficulty,
   bool coversAiModels,
   string prereqNote,
   string marketPrereqKey,
   string[] ffdHosts,
   string applyTipCn,
   string url) {
   Id = id;
   Name = name;
   Provider = provider;
   Track = track;
   ValueUsd = valueUsd;
   ValidityLabel = validityLabel;
   NeedsCard = needsCard;
   NeedsCompany = needsCompany;
   Difficulty = difficulty;
   CoversAiModels = coversAiModels;
   PrereqNote = prereqNote;
   MarketPrereqKey = marketPrereqKey;
   FfdHosts = ffdHosts;
   ApplyTipCn = applyTipCn;
   Url = url;
  }
 }

 static readonly CpProgramSpec[] cpProgramCatalog = {
  // ===== Track 1: indie_no_company (7 items, $2,285) =====
  new CpProgramSpec(
   "ms-founders-hub-indie",
   "Microsoft for Startups Founders Hub (免公司个人阶段)",
   "Microsoft",
   CpTrackIndie,
   1000m,
   "12 个月有效（可进阶升档）",
   false, false,
   CpDiffMedium,
   true,
   "需 LinkedIn 与个人项目说明，Ideate 个人阶段免公司营业执照与外币卡",
   "github account",
   new[] { "microsoft.com", "azure.microsoft.com" },
   "先用英文完整填写产品原型与 GitHub 主页申请 $1,000 Azure/OpenAI 额度，后续注册公司可继续升档",
   "https://www.microsoft.com/en-us/startups"),

  new CpProgramSpec(
   "gcp-free-trial-vertex",
   "Google Cloud Free Trial + Vertex AI",
   "Google Cloud",
   CpTrackIndie,
   300m,
   "90 天有效",
   true, false,
   CpDiffEasy,
   true,
   "需支持美元预授权的外币信用卡/借记卡（仅验证不自动扣费）",
   "vcc",
   new[] { "cloud.google.com" },
   "优先在 Vertex AI 调用 Gemini 与 Claude API，90 天到期不会自动转付费；避免用高风控虚拟卡段",
   "https://cloud.google.com/free"),

  new CpProgramSpec(
   "modal-starter-credits",
   "Modal Monthly + Starter Credits",
   "Modal",
   CpTrackIndie,
   360m,
   "每月 $30 刷新（年化 $360）",
   false, false,
   CpDiffEasy,
   true,
   "GitHub 账号一键登录即送 $30/月 Serverless GPU 算力，无需绑卡即可开跑",
   "github account",
   new[] { "modal.com" },
   "按秒计费且闲置自动缩容至零，极适合轻量推理与定时 LoRA/批处理脚本，月结自动清零重置",
   "https://modal.com/pricing"),

  new CpProgramSpec(
   "oracle-cloud-free-trial",
   "Oracle Cloud Free Tier + $300 Trial",
   "Oracle Cloud",
   CpTrackIndie,
   300m,
   "30 天赠金 + 永久免费 ARM",
   true, false,
   CpDiffMedium,
   false,
   "需实体外币 Visa/Mastercard 验卡与真实账单地址，风控较严",
   "vcc",
   new[] { "oracle.com" },
   "慎选主区域（东京/新加坡/圣何塞易缺 ARM 库存），试用结束后升级 PAYG 可保 4C24G 永久免费机",
   "https://www.oracle.com/cloud/free/"),

  new CpProgramSpec(
   "do-akamai-vultr-grant",
   "DigitalOcean / Akamai / Vultr New Grant",
   "DigitalOcean / Akamai / Vultr",
   CpTrackIndie,
   200m,
   "60 天体验金",
   true, false,
   CpDiffEasy,
   false,
   "新账号需外币卡或 PayPal 预授权验证（约 $5 退回）",
   "vcc",
   new[] { "digitalocean.com", "akamai.com", "linode.com", "vultr.com" },
   "适合短期压测、海外节点中转与 GPU Droplet 尝鲜；务必提前设日历提醒在第 58 天销毁实例防扣费",
   "https://www.digitalocean.com/try/free-trial-offers"),

  new CpProgramSpec(
   "e2b-browserbase-tavily",
   "E2B / Browserbase / Tavily Builder Bundle",
   "E2B / Browserbase / Tavily",
   CpTrackIndie,
   100m,
   "长期免费额 + 新户抵扣",
   false, false,
   CpDiffEasy,
   true,
   "GitHub 或邮箱直接注册即领 Agent 沙箱、无头浏览器与 1,000 次/月搜索额",
   "github account",
   new[] { "tavily.com", "e2b.dev", "browserbase.com" },
   "三家叠加覆盖代码执行沙箱 + 云浏览器 + RAG 联网搜索，个人做 AI Agent 零成本跑通全链路",
   "https://e2b.dev/pricing"),

  new CpProgramSpec(
   "openrouter-together-fireworks",
   "OpenRouter / Together / Fireworks Starter",
   "OpenRouter / Together / Fireworks",
   CpTrackIndie,
   25m,
   "长期 :free 端点 + 新户赠金",
   false, false,
   CpDiffEasy,
   true,
   "邮箱/GitHub 注册即用 OpenRouter 免费模型池，部分推理平台领赠金需手机号验证",
   "phone verification",
   new[] { "openrouter.ai", "together.ai", "fireworks.ai" },
   "OpenRouter :free 每日免额可直接调试开源旗舰，Together/Fireworks 新户赠金适合压测高速推理",
   "https://openrouter.ai/models"),

  // ===== Track 2: student_edu (6 items, $3,899) =====
  new CpProgramSpec(
   "github-student-pack",
   "GitHub Student Developer Pack (Copilot Pro 全家桶)",
   "GitHub Education",
   CpTrackStudent,
   2400m,
   "在读期间有效（按年复审）",
   false, false,
   CpDiffMedium,
   true,
   "需校园 .edu 邮箱或学信网英文学籍证明，免绑外币卡",
   "github account",
   new[] { "education.github.com", "github.com" },
   "必领权益：Copilot Pro 免费、DigitalOcean $200、Namecheap 免费域名、JetBrains 全家桶与 Heroku 抵扣金",
   "https://education.github.com/pack"),

  new CpProgramSpec(
   "cursor-student-edu",
   "Cursor Student / Education Free Year",
   "Cursor",
   CpTrackStudent,
   240m,
   "12 个月 Pro 订阅",
   false, false,
   CpDiffMedium,
   true,
   "需支持地区的高校教育认证（SheerID / 校园邮箱），按官方最新地区名单核验",
   "github account",
   new[] { "cursor.com", "cursor.sh" },
   "审核通过后直接折抵 1 年 Cursor Pro（$20/月 × 12），申请前先确认所在国家高校是否在当期开放清单",
   "https://www.cursor.com/students"),

  new CpProgramSpec(
   "jetbrains-student-pack",
   "JetBrains All Products Pack for Students",
   "JetBrains",
   CpTrackStudent,
   299m,
   "12 个月（毕业前每年免费续）",
   false, false,
   CpDiffEasy,
   false,
   "凭校园 .edu 邮箱、ISIC 学生证或已通过的 GitHub 学生包秒过，免绑卡",
   "github account",
   new[] { "jetbrains.com" },
   "最稳路径是先过 GitHub Student Pack 再一键授权 JetBrains，全套 Rider/IDEA/PyCharm/WebStorm 均可用",
   "https://www.jetbrains.com/community/education/"),

  new CpProgramSpec(
   "azure-for-students",
   "Azure for Students (免绑外币卡)",
   "Microsoft Azure",
   CpTrackStudent,
   100m,
   "12 个月（次年在读可续领）",
   false, false,
   CpDiffEasy,
   true,
   "仅需校园教育邮箱与手机号验证，全程免绑外币信用卡",
   "phone verification",
   new[] { "azure.microsoft.com" },
   "学生档 $100 可开 Azure AI Foundry 与轻量 Linux VM；务必设置预算告警并关掉闲置公网 IP 与高配磁盘",
   "https://azure.microsoft.com/en-us/free/students/"),

  new CpProgramSpec(
   "modal-academic-grant",
   "Modal Academic & Research Compute Grant",
   "Modal",
   CpTrackStudent,
   500m,
   "按课题/学期发放",
   false, false,
   CpDiffMedium,
   true,
   "需高校 .edu 邮箱与简短科研/课程实验说明，免公司与信用卡",
   "github account",
   new[] { "modal.com" },
   "附带论文复现或课程开源仓库链接通过率最高，获批算力可直接跑 H100/A100 推理与 LoRA 实验",
   "https://modal.com/pricing"),

  new CpProgramSpec(
   "notion-figma-1password-edu",
   "Notion Plus + Figma + 1Password Education",
   "Notion / Figma / 1Password",
   CpTrackStudent,
   360m,
   "在读期间全年免费",
   false, false,
   CpDiffEasy,
   false,
   "需高校 .edu 邮箱或 GitHub 学生包联动验证，免绑外币卡",
   "apple id",
   new[] { "figma.com", "notion.so", "1password.com" },
   "三件套覆盖笔记知识库、原型设计与跨端密钥同步；移动端如在美区下载客户端可自备海外 Apple ID",
   "https://www.figma.com/education/"),

  // ===== Track 3: open_source (5 items, $10,349) =====
  new CpProgramSpec(
   "vercel-open-source",
   "Vercel for Open Source Program",
   "Vercel",
   CpTrackOpenSource,
   3600m,
   "12 个月（$300/月抵扣）",
   false, false,
   CpDiffMedium,
   true,
   "需采用 OSI 开源协议且持续活跃的公开 GitHub 仓库（非商业站点）",
   "github account",
   new[] { "vercel.com" },
   "项目需有清晰文档与社区维护记录，获批后可覆盖文档站、Demo 托管与 Vercel AI Gateway 边缘调用",
   "https://vercel.com/open-source-program"),

  new CpProgramSpec(
   "anthropic-claude-oss",
   "Anthropic / Claude Open Source & Research",
   "Anthropic",
   CpTrackOpenSource,
   2500m,
   "按期核发（科研/开源专项）",
   false, false,
   CpDiffStrict,
   true,
   "需高星活跃开源维护者身份或 AI 安全/评测研究计划，人工复核严格",
   "github account",
   new[] { "anthropic.com", "claude.ai" },
   "提交高星仓库维护证明、近期 Commit 活跃度与清晰的 Claude API/Claude Code 使用场景可显著提升通过率",
   "https://www.anthropic.com/research"),

  new CpProgramSpec(
   "cloudflare-alexandria-oss",
   "Cloudflare Project Alexandria / OSS",
   "Cloudflare",
   CpTrackOpenSource,
   2400m,
   "12 个月（可年度续审）",
   false, false,
   CpDiffMedium,
   true,
   "需非商业开源项目公开仓库与独立官网域名，免公司主体与信用卡",
   "github account",
   new[] { "cloudflare.com" },
   "获批可享免费 Pro/Business 方案、R2 零出站对象存储、Workers 与 Workers AI 边缘推理额度",
   "https://www.cloudflare.com/lp/project-alexandria/"),

  new CpProgramSpec(
   "jetbrains-oss-license",
   "JetBrains Open Source License",
   "JetBrains",
   CpTrackOpenSource,
   649m,
   "12 个月（持续维护可续）",
   false, false,
   CpDiffMedium,
   false,
   "需公开开源仓库连续活跃 ≥3 个月，且项目不提供付费商业版本",
   "github account",
   new[] { "jetbrains.com" },
   "核心维护者均可凭个人 GitHub 申请全系商业版 IDE 授权，到期前 30 天保持近期提交即可一键续期",
   "https://www.jetbrains.com/community/opensource/"),

  new CpProgramSpec(
   "sentry-posthog-1pass-oss",
   "Sentry / PostHog / 1Password for OSS",
   "Sentry / PostHog / 1Password",
   CpTrackOpenSource,
   1200m,
   "12 个月（活跃仓库可续）",
   false, false,
   CpDiffEasy,
   false,
   "公开 GitHub 仓库挂 OSI 开源协议即可分头提交，审核周期通常 1–5 天",
   "github account",
   new[] { "sentry.io", "posthog.com", "1password.com" },
   "开源团队一站配齐线上报错追踪（Sentry）、匿名埋点（PostHog）与密钥共享库（1Password）",
   "https://sentry.io/for/open-source/"),

  // ===== Track 4: registered_startup (6 items, $90,000) =====
  new CpProgramSpec(
   "aws-activate-founders",
   "AWS Activate Founders (免风投初创档)",
   "Amazon AWS",
   CpTrackStartup,
   1000m,
   "24 个月有效",
   true, true,
   CpDiffMedium,
   true,
   "需已注册企业主体、企业域名官网与外币卡（无需 VC/孵化器邀请码）",
   "vcc",
   new[] { "aws.amazon.com" },
   "自筹初创必领第一桶金，额度可直接抵扣 Amazon Bedrock（Claude/Llama）与 EC2/S3 账单，有效期长达 2 年",
   "https://aws.amazon.com/startups/credits"),

  new CpProgramSpec(
   "cloudflare-for-startups",
   "Cloudflare for Startups",
   "Cloudflare",
   CpTrackStartup,
   5000m,
   "12 个月有效",
   true, true,
   CpDiffMedium,
   true,
   "需成立 5 年内初创公司、企业域名与合作加速器/社区背书（最高 $5K–$250K 阶梯）",
   "vcc",
   new[] { "cloudflare.com" },
   "出海 SaaS 与 AI 网关首选，覆盖 R2 零出站存储、Workers、DDoS 防护与 AI Gateway 日志缓存",
   "https://www.cloudflare.com/forstartups/"),

  new CpProgramSpec(
   "elevenlabs-startup-grants",
   "ElevenLabs Startup Grants",
   "ElevenLabs",
   CpTrackStartup,
   4000m,
   "12 个月（3,300 万字符）",
   false, true,
   CpDiffMedium,
   true,
   "需员工 <25 人的已注册初创公司与线上产品网址，免预绑外币卡即可申请",
   "vcc",
   new[] { "elevenlabs.io" },
   "语音 Agent、播客与多语种配音项目必申，12 个月 3,300 万字符约折合 $4,000+ 语音 API 价值",
   "https://elevenlabs.io/grants"),

  new CpProgramSpec(
   "posthog-for-startups",
   "PostHog for Startups",
   "PostHog",
   CpTrackStartup,
   50000m,
   "12 个月有效",
   true, true,
   CpDiffEasy,
   true,
   "成立 2 年内且总融资 <$5M 的已注册初创，需绑卡启用按量账户防滥用",
   "vcc",
   new[] { "posthog.com" },
   "审核极快，额度全覆盖产品埋点、Session Replay、A/B 实验与 LLM Observability 调用成本分析",
   "https://posthog.com/startups"),

  new CpProgramSpec(
   "mongodb-supabase-neon-startup",
   "MongoDB Atlas / Supabase / Neon Startup",
   "MongoDB / Supabase / Neon",
   CpTrackStartup,
   5000m,
   "12 个月有效",
   true, true,
   CpDiffMedium,
   true,
   "需企业官网邮箱、公司注册信息与外币账单卡，可三家按技术栈组合申领",
   "vcc",
   new[] { "mongodb.com", "supabase.com", "neon.com", "neon.tech" },
   "MongoDB Atlas 初创最高 $5,000 含 Vector Search，Supabase/Neon 同步提供 pgvector 与托管数据库抵扣",
   "https://www.mongodb.com/solutions/startups"),

  new CpProgramSpec(
   "google-for-startups-cloud",
   "Google for Startups Cloud Program",
   "Google Cloud",
   CpTrackStartup,
   25000m,
   "24 个月分期发放",
   true, true,
   CpDiffStrict,
   true,
   "需已注册初创公司、企业域名与结算账号（AI 初创有融资/孵化背书可升至 $200K+）",
   "vcc",
   new[] { "cloud.google.com" },
   "未融资档首年 $2,000 起、AI 初创核验档 $25,000+，可全额用于 Vertex AI Gemini/Claude 模型与 GPU 节点",
   "https://cloud.google.com/startup")
 };

 static string CpCleanText(string s, int maxLen) {
  if (string.IsNullOrWhiteSpace(s)) return "";
  string cleaned;
  try {
   cleaned = cpControlCharRegex.Replace(s, " ").Trim();
  } catch (RegexMatchTimeoutException) {
   cleaned = s.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Trim();
  }
  while (cleaned.IndexOf("  ", StringComparison.Ordinal) >= 0) {
   cleaned = cleaned.Replace("  ", " ");
  }
  if (maxLen > 0 && cleaned.Length > maxLen) {
   cleaned = cleaned.Substring(0, maxLen).Trim();
  }
  return cleaned;
 }

 static decimal CpRoundClean(decimal v, int decimals) {
  decimal r = Math.Round(v, decimals, MidpointRounding.AwayFromZero);
  return r == 0m ? 0m : r;
 }

 static bool CpTryParseDecimal(object raw, out decimal val) {
  val = 0m;
  if (raw == null) return false;
  if (raw is decimal) { val = (decimal)raw; return true; }
  if (raw is double) {
   double d = (double)raw;
   if (double.IsNaN(d) || double.IsInfinity(d)) return false;
   val = (decimal)d;
   return true;
  }
  if (raw is float) {
   float f = (float)raw;
   if (float.IsNaN(f) || float.IsInfinity(f)) return false;
   val = (decimal)f;
   return true;
  }
  if (raw is int) { val = (int)raw; return true; }
  if (raw is long) { val = (long)raw; return true; }
  string s = Convert.ToString(raw, CultureInfo.InvariantCulture);
  return !string.IsNullOrWhiteSpace(s)
   && decimal.TryParse(s.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out val);
 }

 static string CpSanitizeHttpsUrl(string rawUrl) {
  if (string.IsNullOrWhiteSpace(rawUrl)) return "";
  Uri u;
  if (Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out u) && IsSafeHttpsUri(u)) {
   return u.AbsoluteUri;
  }
  return "";
 }

 static string CpReadOptionalFileShared(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
   using (var sr = new StreamReader(fs, Encoding.UTF8)) {
    return sr.ReadToEnd();
   }
  } catch (Exception) {
   return null;
  }
 }

 static bool CpTryReadUsdCnyFromFxPayment(string path, out decimal rate) {
  rate = 0m;
  string raw = CpReadOptionalFileShared(path);
  if (string.IsNullOrWhiteSpace(raw) || !IsLikelyValidJson(raw)) return false;
  try {
   var root = Codec().DeserializeObject(raw) as Dictionary<string, object>;
   if (root == null) return false;
   object topObj;
   decimal topVal;
   if (root.TryGetValue("usd_cny", out topObj) && CpTryParseDecimal(topObj, out topVal)) {
    if (topVal >= CpMinUsdCny && topVal <= CpMaxUsdCny) {
     rate = CpRoundClean(topVal, 4);
     return true;
    }
   }
   object currObj;
   if (root.TryGetValue("currencies", out currObj)) {
    var arr = currObj as IList;
    if (arr != null) {
     for (int i = 0; i < arr.Count; i++) {
      var item = arr[i] as Dictionary<string, object>;
      if (item == null) continue;
      object codeObj;
      if (!item.TryGetValue("code", out codeObj) || codeObj == null) continue;
      string code = Convert.ToString(codeObj, CultureInfo.InvariantCulture).Trim();
      if (!string.Equals(code, "USD", StringComparison.OrdinalIgnoreCase)) continue;
      object cnyObj;
      decimal cnyPerUnit;
      if (item.TryGetValue("cny_per_unit", out cnyObj) && CpTryParseDecimal(cnyObj, out cnyPerUnit)) {
       if (cnyPerUnit >= CpMinUsdCny && cnyPerUnit <= CpMaxUsdCny) {
        rate = CpRoundClean(cnyPerUnit, 4);
        return true;
       }
      }
      object unitsObj;
      decimal unitsPerCny;
      if (item.TryGetValue("units_per_cny", out unitsObj) && CpTryParseDecimal(unitsObj, out unitsPerCny) && unitsPerCny > 0m) {
       decimal inv = 1m / unitsPerCny;
       if (inv >= CpMinUsdCny && inv <= CpMaxUsdCny) {
        rate = CpRoundClean(inv, 4);
        return true;
       }
      }
     }
    }
   }
  } catch (Exception) { }
  return false;
 }

 static bool CpTryReadUsdCnyFromTopField(string path, out decimal rate) {
  rate = 0m;
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
  try {
   string head;
   using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
   using (var sr = new StreamReader(fs, Encoding.UTF8)) {
    char[] buf = new char[1024];
    int n = sr.Read(buf, 0, buf.Length);
    head = new string(buf, 0, n);
   }
   try {
    var m = cpUsdCnyHeadRegex.Match(head);
    decimal parsed;
    if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)) {
     if (parsed >= CpMinUsdCny && parsed <= CpMaxUsdCny) {
      rate = CpRoundClean(parsed, 4);
      return true;
     }
    }
   } catch (RegexMatchTimeoutException) { }
  } catch (Exception) { }
  return false;
 }

 internal static decimal ReadCreditsPerksUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return CpFallbackUsdCny;
  decimal rate;
  if (CpTryReadUsdCnyFromFxPayment(Path.Combine(cacheDir, "live-fx-payment.json"), out rate)) {
   return rate;
  }
  if (CpTryReadUsdCnyFromTopField(Path.Combine(cacheDir, "live-sms-prices.json"), out rate)) {
   return rate;
  }
  if (CpTryReadUsdCnyFromTopField(Path.Combine(cacheDir, "live-model-radar.json"), out rate)) {
   return rate;
  }
  return CpFallbackUsdCny;
 }

 internal static HashSet<string> ParseCreditsPerksFfdHosts(string markdown, out bool ok) {
  var hosts = new HashSet<string>(StringComparer.Ordinal);
  ok = false;
  if (string.IsNullOrWhiteSpace(markdown)) return hosts;
  try {
   if (cpHtmlPrefixRegex.IsMatch(markdown)) return hosts;
  } catch (RegexMatchTimeoutException) {
   return hosts;
  }

  try {
   var m = cpMarkdownLinkRegex.Match(markdown);
   while (m.Success) {
    string rawUrl = m.Groups[1].Value;
    Uri uri;
    if (Uri.TryCreate(rawUrl, UriKind.Absolute, out uri)) {
     string scheme = uri.Scheme ?? "";
     if (string.Equals(scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
      || string.Equals(scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)) {
      string host = (uri.Host ?? "").Trim().ToLowerInvariant();
      if (host.StartsWith("www.", StringComparison.Ordinal)) {
       host = host.Substring(4);
      }
      if (host.Length > 0) {
       hosts.Add(host);
      }
     }
    }
    m = m.NextMatch();
   }
  } catch (RegexMatchTimeoutException) {
   if (hosts.Count == 0) {
    ok = false;
    return hosts;
   }
  }

  ok = hosts.Count > 0;
  return hosts;
 }

 internal static bool CpMatchesFfdHosts(HashSet<string> ffdHosts, string[] patterns) {
  if (ffdHosts == null || ffdHosts.Count == 0 || patterns == null || patterns.Length == 0) return false;
  for (int i = 0; i < patterns.Length; i++) {
   string pat = (patterns[i] ?? "").Trim().ToLowerInvariant();
   if (pat.StartsWith("www.", StringComparison.Ordinal)) pat = pat.Substring(4);
   if (pat.Length == 0) continue;
   if (ffdHosts.Contains(pat)) return true;
   string suffix = "." + pat;
   foreach (string h in ffdHosts) {
    if (h.EndsWith(suffix, StringComparison.Ordinal)) {
     return true;
    }
   }
  }
  return false;
 }

 static bool CpIsWarrantedQuote(Quote q) {
  if (q == null) return false;
  string w = (q.warranty ?? "").Trim();
  return string.Equals(w, "long", StringComparison.OrdinalIgnoreCase)
   || string.Equals(w, "covered", StringComparison.OrdinalIgnoreCase);
 }

 internal static Dictionary<string, CpMarketFloorQuote> ExtractCreditsMarketPrereqs(string marketsPath) {
  var warrantedBest = new Dictionary<string, CpMarketFloorQuote>(StringComparer.OrdinalIgnoreCase);
  var trustedBest = new Dictionary<string, CpMarketFloorQuote>(StringComparer.OrdinalIgnoreCase);
  var anyBest = new Dictionary<string, CpMarketFloorQuote>(StringComparer.OrdinalIgnoreCase);
  if (string.IsNullOrEmpty(marketsPath) || !File.Exists(marketsPath)) {
   return warrantedBest;
  }

  try {
   var trackedSet = new HashSet<string>(cpTrackedMarketKeys, StringComparer.OrdinalIgnoreCase);
   var boards = LoadFreshMarketBoardsReadOnly(marketsPath, DateTimeOffset.UtcNow);
   if (boards == null || boards.Count == 0) {
    string raw = CpReadOptionalFileShared(marketsPath);
    if (!string.IsNullOrWhiteSpace(raw)) {
     string trimmed = StripBomAndTrim(raw);
     if (trimmed.Length >= 2 && trimmed[0] == '[') {
      var parsed = Codec().Deserialize<List<Board>>(trimmed);
      if (parsed != null && parsed.Count > 0) {
       EnrichBoards(parsed);
       boards = parsed;
      }
     }
    }
   }
   if (boards == null || boards.Count == 0) return warrantedBest;

   for (int bIdx = 0; bIdx < boards.Count; bIdx++) {
    var board = boards[bIdx];
    if (board == null || !string.IsNullOrEmpty(board.error) || board.rows == null || board.rows.Count == 0) continue;
    string siteName = CpCleanText(board.site, 24);
    if (string.IsNullOrEmpty(siteName)) siteName = "11站卡网";

    for (int rIdx = 0; rIdx < board.rows.Count; rIdx++) {
     var q = board.rows[rIdx];
     if (q == null || q.price <= 0m || q.ephemeral) continue;
     if (!IsStrictQuoteInStock(q)) continue;
     string prod = (q.product ?? "").Trim().ToLowerInvariant();
     if (prod.Length == 0 || !trackedSet.Contains(prod)) continue;

     string title = q.title ?? "";
     bool isNoise = false;
     try {
      isNoise = cpMarketNoiseRegex.IsMatch(title);
     } catch (RegexMatchTimeoutException) {
      isNoise = false;
     }
     if (isNoise) continue;

     decimal price = CpRoundClean(q.price, 2);
     if (price <= 0m) continue;
     string shopName = CpCleanText(q.shop, 24);
     bool warranted = CpIsWarrantedQuote(q);

     CpMarketFloorQuote curAny;
     if (!anyBest.TryGetValue(prod, out curAny) || price < curAny.PriceCny) {
      anyBest[prod] = new CpMarketFloorQuote {
       Product = prod,
       PriceCny = price,
       Site = siteName,
       Shop = shopName,
       Warranted = warranted
      };
     }

     if (q.trusted) {
      CpMarketFloorQuote curTrusted;
      if (!trustedBest.TryGetValue(prod, out curTrusted) || price < curTrusted.PriceCny) {
       trustedBest[prod] = new CpMarketFloorQuote {
        Product = prod,
        PriceCny = price,
        Site = siteName,
        Shop = shopName,
        Warranted = warranted
       };
      }
     }

     if (warranted) {
      CpMarketFloorQuote curW;
      if (!warrantedBest.TryGetValue(prod, out curW) || price < curW.PriceCny) {
       warrantedBest[prod] = new CpMarketFloorQuote {
        Product = prod,
        PriceCny = price,
        Site = siteName,
        Shop = shopName,
        Warranted = true
       };
      }
     }
    }
   }

   for (int i = 0; i < cpTrackedMarketKeys.Length; i++) {
    string k = cpTrackedMarketKeys[i];
    if (!warrantedBest.ContainsKey(k)) {
     CpMarketFloorQuote fallbackQuote;
     if (trustedBest.TryGetValue(k, out fallbackQuote)) {
      warrantedBest[k] = fallbackQuote;
     } else if (anyBest.TryGetValue(k, out fallbackQuote)) {
      warrantedBest[k] = fallbackQuote;
     }
    }
   }
  } catch (Exception) {
   warrantedBest.Clear();
  }

  return warrantedBest;
 }

 static string CpMarketPrereqShortName(string key) {
  if (string.Equals(key, "vcc", StringComparison.OrdinalIgnoreCase)) return "海外虚拟卡 VCC";
  if (string.Equals(key, "github account", StringComparison.OrdinalIgnoreCase)) return "GitHub 账号";
  if (string.Equals(key, "apple id", StringComparison.OrdinalIgnoreCase)) return "海外 Apple ID";
  if (string.Equals(key, "phone verification", StringComparison.OrdinalIgnoreCase)) return "海外接码验证";
  return key ?? "";
 }

 static string CpMarketPrereqDictKey(string key) {
  if (string.Equals(key, "vcc", StringComparison.OrdinalIgnoreCase)) return "vcc";
  if (string.Equals(key, "github account", StringComparison.OrdinalIgnoreCase)) return "github_account";
  if (string.Equals(key, "apple id", StringComparison.OrdinalIgnoreCase)) return "apple_id";
  if (string.Equals(key, "phone verification", StringComparison.OrdinalIgnoreCase)) return "phone_verification";
  return (key ?? "").Replace(' ', '_');
 }

 static bool HasValidPriorCreditsPerksCache(string existingCacheRaw) {
  if (string.IsNullOrWhiteSpace(existingCacheRaw) || !IsLikelyValidJson(existingCacheRaw)) return false;
  try {
   var root = Codec().DeserializeObject(existingCacheRaw) as Dictionary<string, object>;
   if (root == null) return false;
   object itemsObj;
   if (!root.TryGetValue("items", out itemsObj)) return false;
   var arr = itemsObj as IList;
   return arr != null && arr.Count >= 12;
  } catch (Exception) {
   return false;
  }
 }

 internal static string BuildCreditsPerksRadarJson(
  string freeForDevMarkdown,
  string marketsPath,
  string existingCacheRaw,
  decimal usdCny) {
  bool ffdOk;
  var ffdHosts = ParseCreditsPerksFfdHosts(freeForDevMarkdown, out ffdOk);

  // Failure preservation: if README.md fails and a valid prior cache exists, return null to preserve prior live-verified flags.
  if (!ffdOk && HasValidPriorCreditsPerksCache(existingCacheRaw)) {
   return null;
  }

  decimal safeFx = (usdCny >= CpMinUsdCny && usdCny <= CpMaxUsdCny)
   ? CpRoundClean(usdCny, 4)
   : CpFallbackUsdCny;

  var marketFloors = ExtractCreditsMarketPrereqs(marketsPath);
  var marketPrereqsOut = new Dictionary<string, CreditsPerksMarketPrereq>(cpTrackedMarketKeys.Length, StringComparer.Ordinal);
  for (int i = 0; i < cpTrackedMarketKeys.Length; i++) {
   string mk = cpTrackedMarketKeys[i];
   string outKey = CpMarketPrereqDictKey(mk);
   CpMarketFloorQuote q;
   if (marketFloors.TryGetValue(mk, out q) && q != null && q.PriceCny > 0m) {
    marketPrereqsOut[outKey] = new CreditsPerksMarketPrereq {
     product = mk,
     label = CpMarketPrereqShortName(mk),
     floor_cny = q.PriceCny,
     site = q.Site ?? "",
     shop = q.Shop ?? "",
     warranted = q.Warranted
    };
   } else {
    marketPrereqsOut[outKey] = new CreditsPerksMarketPrereq {
     product = mk,
     label = CpMarketPrereqShortName(mk),
     floor_cny = null,
     site = "",
     shop = "",
     warranted = false
    };
   }
  }

  var items = new List<CreditsPerksItem>(cpProgramCatalog.Length);
  decimal totalUsd = 0m, totalCny = 0m, noCardUsd = 0m, noCompanyUsd = 0m;
  int noCardCnt = 0, noCompanyCnt = 0, coversAiCnt = 0, ffdVerifiedCnt = 0, liveVerifiedCnt = 0;
  var trackSums = new CreditsPerksTrackSums();

  for (int i = 0; i < cpProgramCatalog.Length; i++) {
   var spec = cpProgramCatalog[i];
   string safeUrl = CpSanitizeHttpsUrl(spec.Url);
   if (string.IsNullOrEmpty(safeUrl)) continue;

   bool ffdVerified = ffdOk && CpMatchesFfdHosts(ffdHosts, spec.FfdHosts);
   bool liveVerified = ffdVerified;

   decimal valUsd = CpRoundClean(spec.ValueUsd, 2);
   decimal valCny = CpRoundClean(valUsd * safeFx, 0);

   decimal? prereqCny = null;
   string prereqLabel = "";
   if (!string.IsNullOrEmpty(spec.MarketPrereqKey)) {
    CpMarketFloorQuote mq;
    if (marketFloors.TryGetValue(spec.MarketPrereqKey, out mq) && mq != null && mq.PriceCny > 0m) {
     prereqCny = mq.PriceCny;
     string wTag = mq.Warranted ? "质保" : "有货";
     prereqLabel = CpMarketPrereqShortName(spec.MarketPrereqKey) + " · " + mq.Site + " (" + wTag + ")";
    }
   }

   totalUsd += valUsd;
   totalCny += valCny;
   if (!spec.NeedsCard) {
    noCardCnt++;
    noCardUsd += valUsd;
   }
   if (!spec.NeedsCompany) {
    noCompanyCnt++;
    noCompanyUsd += valUsd;
   }
   if (spec.CoversAiModels) coversAiCnt++;
   if (ffdVerified) ffdVerifiedCnt++;
   if (liveVerified) liveVerifiedCnt++;

   if (string.Equals(spec.Track, CpTrackIndie, StringComparison.Ordinal)) {
    trackSums.indie_no_company_count++;
    trackSums.indie_no_company_usd += valUsd;
   } else if (string.Equals(spec.Track, CpTrackStudent, StringComparison.Ordinal)) {
    trackSums.student_edu_count++;
    trackSums.student_edu_usd += valUsd;
   } else if (string.Equals(spec.Track, CpTrackOpenSource, StringComparison.Ordinal)) {
    trackSums.open_source_count++;
    trackSums.open_source_usd += valUsd;
   } else if (string.Equals(spec.Track, CpTrackStartup, StringComparison.Ordinal)) {
    trackSums.registered_startup_count++;
    trackSums.registered_startup_usd += valUsd;
   }

   items.Add(new CreditsPerksItem {
    id = spec.Id,
    name = CpCleanText(spec.Name, 76),
    provider = CpCleanText(spec.Provider, 40),
    track = spec.Track,
    value_usd = valUsd,
    value_cny = valCny,
    validity_label = CpCleanText(spec.ValidityLabel, 32),
    needs_card = spec.NeedsCard,
    needs_company = spec.NeedsCompany,
    difficulty = spec.Difficulty,
    covers_ai_models = spec.CoversAiModels,
    prereq_note = CpCleanText(spec.PrereqNote, 72),
    market_prereq_label = CpCleanText(prereqLabel, 48),
    market_prereq_cny = prereqCny,
    ffd_verified = ffdVerified,
    live_verified = liveVerified,
    apply_tip_cn = CpCleanText(spec.ApplyTipCn, 84),
    url = safeUrl
   });
  }

  var payload = new CreditsPerksPayload {
   updated_at = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
   usd_cny = safeFx,
   sources = new CreditsPerksSources {
    free_for_dev = new CreditsPerksSourceStatus {
     ok = ffdOk,
     url = CpFreeForDevUrl,
     host_count = ffdOk ? ffdHosts.Count : 0,
     matched_programs = ffdVerifiedCnt
    }
   },
   market_prereqs = marketPrereqsOut,
   summary = new CreditsPerksSummary {
    total = items.Count,
    total_value_usd = CpRoundClean(totalUsd, 2),
    total_value_cny = CpRoundClean(totalCny, 0),
    no_card_count = noCardCnt,
    no_card_value_usd = CpRoundClean(noCardUsd, 2),
    no_company_count = noCompanyCnt,
    no_company_value_usd = CpRoundClean(noCompanyUsd, 2),
    covers_ai_count = coversAiCnt,
    ffd_verified_count = ffdVerifiedCnt,
    live_verified_count = liveVerifiedCnt,
    tracks = trackSums
   },
   items = items
  };

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  // Progressive trimmer to guarantee UTF-8 payload <= 26,624 bytes
  if (utf8NoBom.GetByteCount(serialized) > CpMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].apply_tip_cn = CpCleanText(payload.items[i].apply_tip_cn, 52);
    payload.items[i].prereq_note = CpCleanText(payload.items[i].prereq_note, 48);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > CpMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].apply_tip_cn = CpCleanText(payload.items[i].apply_tip_cn, 32);
    payload.items[i].prereq_note = CpCleanText(payload.items[i].prereq_note, 32);
    payload.items[i].market_prereq_label = CpCleanText(payload.items[i].market_prereq_label, 28);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > CpMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].apply_tip_cn = "";
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > CpMaxPayloadBytes) {
   return null;
  }

  return serialized;
 }

 static async Task<string> ReadCpBoundedStringAsync(HttpResponseMessage resp, int maxBytes, CancellationToken ct) {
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

 static async Task<string> FetchCpEndpointAsync(HttpClient primary, HttpClient fallback, string url) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(CpSourceTimeoutSeconds))) {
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
        attemptCts.CancelAfter(TimeSpan.FromSeconds(CpPrimaryAttemptSeconds));
       }
       using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, "text/plain, text/markdown, */*;q=0.8", attemptCts.Token)) {
        if (!resp.IsSuccessStatusCode) {
         if (hasFallback) continue;
         return null;
        }
        return await ReadCpBoundedStringAsync(resp, CpMaxResponseBytes, attemptCts.Token);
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

 internal static async Task<string> BuildCreditsPerksRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  string marketsPath = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = CpReadOptionalFileShared(Path.Combine(cacheDir, "live-credits-perks.json"));
   marketsPath = Path.Combine(cacheDir, "markets-v1.json");
  }
  decimal usdCny = ReadCreditsPerksUsdCny(cacheDir);
  string ffdMarkdown = await FetchCpEndpointAsync(primary, fallback, CpFreeForDevUrl);

  return await Task.Run(() => BuildCreditsPerksRadarJson(ffdMarkdown, marketsPath, existingRaw, usdCny));
 }

 internal static void SaveCreditsPerksCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid credits-perks radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > CpMaxPayloadBytes) {
   throw new InvalidDataException("CreditsPerks radar cache exceeds 26624 byte limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  Directory.CreateDirectory(cacheDir);
  string livePath = Path.Combine(cacheDir, "live-credits-perks.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncCreditsPerksRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-credits-perks.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, CreditsPerksRadarTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["credits-perks.jsonState"] = "ok";
    data["credits-perks.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm");
   }
   return;
  }

  try {
   string payload = await BuildCreditsPerksRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > CpMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["credits-perks.jsonState"] = "error"; }
    }
    return;
   }
   SaveLiveCache("credits-perks.json", payload);
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["credits-perks.jsonState"] = "error"; }
   }
  }
 }
}
