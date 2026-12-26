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
 internal static readonly TimeSpan IndieSaasRadarTtl = TimeSpan.FromMinutes(360);

 const int IndieSaasMaxPayloadBytes = 26 * 1024;
 const int IndieSaasConcurrency = 4;
 const int IndieSaasSourceTimeoutSeconds = 12;
 const int IndieSaasPrimaryAttemptSeconds = 7;
 const int IndieSaasMaxResponseBytes = 6 * 1024 * 1024;

 const decimal IndieSaasFallbackUsdCny = 7.25m;
 const decimal IndieSaasMinUsdCny = 6.0m;
 const decimal IndieSaasMaxUsdCny = 8.5m;

 const string IsCatAuth = "auth";
 const string IsCatEmail = "email";
 const string IsCatObservability = "observability";
 const string IsCatWorkflow = "workflow";
 const string IsCatPaymentMor = "payment_mor";

 const string IsStatusOk = "ok";
 const string IsStatusWarn = "warn";
 const string IsStatusErr = "err";
 const string IsStatusNa = "na";

 const string IsBetterAuthAtomUrl = "https://github.com/better-auth/better-auth/releases.atom";
 const string IsLangfuseAtomUrl = "https://github.com/langfuse/langfuse/releases.atom";
 const string IsUmamiAtomUrl = "https://github.com/umami-software/umami/releases.atom";
 const string IsTriggerAtomUrl = "https://github.com/triggerdotdev/trigger.dev/releases.atom";

 static readonly TimeSpan isRegexTimeout = TimeSpan.FromMilliseconds(500);

 static readonly Regex isUsdCnyHeadRegex = new Regex(
  @"""usd_cny""\s*:\s*([0-9]+(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  isRegexTimeout);

 static readonly Regex isReleaseTagUrlRegex = new Regex(
  @"/releases/tag/([^/?#]+)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  isRegexTimeout);

 static readonly Regex isAtomIdTagRegex = new Regex(
  @"Repository/\d+/(.+)$",
  RegexOptions.Compiled,
  isRegexTimeout);

 static readonly Regex isRollingTagRegex = new Regex(
  @"^(?:nightly|latest|edge|dev|main|master|continuous|canary|snapshot|alpha|beta)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  isRegexTimeout);

 static readonly Regex isSemverExtractRegex = new Regex(
  @"(?:^|[/@_-]|v)(\d+\.\d+(?:\.\d+)?(?:-[0-9A-Za-z.-]+)?)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  isRegexTimeout);

 static readonly Regex isControlCharRegex = new Regex(
  @"[\r\n\t\x00-\x1F\x7F]+",
  RegexOptions.Compiled,
  isRegexTimeout);

 public sealed class IndieSaasSourceStatus {
  public bool ok { get; set; }
  public string detail { get; set; }
 }

 public sealed class IndieSaasSources {
  public IndieSaasSourceStatus better_auth_atom { get; set; }
  public IndieSaasSourceStatus langfuse_atom { get; set; }
  public IndieSaasSourceStatus umami_atom { get; set; }
  public IndieSaasSourceStatus trigger_atom { get; set; }
 }

 public sealed class IndieSaasSelfHostRefs {
  public decimal vps_1c2g_cny_mo { get; set; }
  public string vps_1c2g_label { get; set; }
  public decimal vps_2c4g_cny_mo { get; set; }
  public string vps_2c4g_label { get; set; }
 }

 public sealed class IndieSaasCategoriesSummary {
  public int auth { get; set; }
  public int email { get; set; }
  public int observability { get; set; }
  public int workflow { get; set; }
  public int payment_mor { get; set; }
 }

 public sealed class IndieSaasRadarSummary {
  public int total { get; set; }
  public int live_sources_ok { get; set; }
  public int live_sources_total { get; set; }
  public int live_verified_items { get; set; }
  public int free_tier_count { get; set; }
  public int open_source_count { get; set; }
  public int mor_count { get; set; }
  public int no_company_mor_count { get; set; }
  public IndieSaasCategoriesSummary categories { get; set; }
 }

 public sealed class IndieSaasItem {
  public string id { get; set; }
  public string name { get; set; }
  public string vendor { get; set; }
  public string category { get; set; }
  public bool is_open_source { get; set; }
  public bool is_mor { get; set; }
  public bool no_company_ok { get; set; }
  public string status_level { get; set; }
  public bool has_free_tier { get; set; }
  public string free_quota_summary { get; set; }
  public decimal cost_1k_mau_usd { get; set; }
  public decimal cost_10k_mau_usd { get; set; }
  public decimal cost_50k_mau_usd { get; set; }
  public decimal fee_pct { get; set; }
  public decimal fixed_fee_usd { get; set; }
  public decimal intl_extra_pct { get; set; }
  public string latest_version { get; set; }
  public string released_at { get; set; }
  public decimal selfhost_vps_cny_mo { get; set; }
  public bool ffd_verified { get; set; }
  public bool live_verified { get; set; }
  public string quick_cmd { get; set; }
  public string pitfall_note { get; set; }
  public string url { get; set; }
 }

 public sealed class IndieSaasRadarPayload {
  public string updated_at { get; set; }
  public decimal usd_cny { get; set; }
  public IndieSaasSources sources { get; set; }
  public IndieSaasSelfHostRefs selfhost_refs { get; set; }
  public IndieSaasRadarSummary summary { get; set; }
  public List<IndieSaasItem> items { get; set; }
 }

 internal sealed class IsReleaseInfo {
  public bool Ok;
  public string Version;
  public string ReleasedAt;
  public string ReleaseUrl;
 }

 sealed class IsVpsMatch {
  public string Provider;
  public string Plan;
  public decimal PriceUsdMo;
  public int Vcpu;
  public decimal RamGb;
 }

 sealed class IsPriorItem {
  public string LatestVersion;
  public string ReleasedAt;
  public bool FfdVerified;
 }

 sealed class IsPlatformSpec {
  public string Id;
  public string Name;
  public string Vendor;
  public string Category;
  public bool IsOpenSource;
  public bool IsMor;
  public bool NoCompanyOk;
  public bool HasFreeTier;
  public string FreeQuotaSummary;
  public decimal Cost1kMauUsd;
  public decimal Cost10kMauUsd;
  public decimal Cost50kMauUsd;
  public decimal FeePct;
  public decimal FixedFeeUsd;
  public decimal IntlExtraPct;
  public string AtomKey;
  public string SelfHostTier;
  public string[] StatusKeys;
  public string[] FfdHosts;
  public string QuickCmd;
  public string PitfallNote;
  public string Url;

  public IsPlatformSpec(
   string id,
   string name,
   string vendor,
   string category,
   bool isOpenSource,
   bool isMor,
   bool noCompanyOk,
   bool hasFreeTier,
   string freeQuotaSummary,
   decimal cost1kMauUsd,
   decimal cost10kMauUsd,
   decimal cost50kMauUsd,
   decimal feePct,
   decimal fixedFeeUsd,
   decimal intlExtraPct,
   string atomKey,
   string selfHostTier,
   string[] statusKeys,
   string[] ffdHosts,
   string quickCmd,
   string pitfallNote,
   string url) {
   Id = id;
   Name = name;
   Vendor = vendor;
   Category = category;
   IsOpenSource = isOpenSource;
   IsMor = isMor;
   NoCompanyOk = noCompanyOk;
   HasFreeTier = hasFreeTier;
   FreeQuotaSummary = freeQuotaSummary;
   Cost1kMauUsd = cost1kMauUsd;
   Cost10kMauUsd = cost10kMauUsd;
   Cost50kMauUsd = cost50kMauUsd;
   FeePct = feePct;
   FixedFeeUsd = fixedFeeUsd;
   IntlExtraPct = intlExtraPct;
   AtomKey = atomKey;
   SelfHostTier = selfHostTier;
   StatusKeys = statusKeys;
   FfdHosts = ffdHosts;
   QuickCmd = quickCmd;
   PitfallNote = pitfallNote;
   Url = url;
  }
 }

 static readonly IsPlatformSpec[] isPlatformCatalog = {
  // ===== 1. auth (5) =====
  new IsPlatformSpec(
   "clerk", "Clerk", "Clerk", IsCatAuth,
   false, false, true, true,
   "10K MAU 免费 · Pro $25/月",
   0m, 0m, 825m,
   0m, 0m, 0m,
   "", "",
   new string[] { "clerk" },
   new string[] { "clerk.com", "clerk.dev" },
   "npm install @clerk/nextjs",
   "超 10K MAU 按 $0.02/人计费，50K 规模月费陡增至 ~$825",
   "https://clerk.com/pricing"),

  new IsPlatformSpec(
   "supabase-auth", "Supabase Auth", "Supabase", IsCatAuth,
   true, false, true, true,
   "50K MAU 免费 · Pro $25 含 100K",
   0m, 0m, 25m,
   0m, 0m, 0m,
   "", "",
   new string[] { "supabase" },
   new string[] { "supabase.com" },
   "npm install @supabase/supabase-js @supabase/ssr",
   "免费项目 7 天无请求暂停，正式商用需升 Pro $25/月",
   "https://supabase.com/pricing"),

  new IsPlatformSpec(
   "better-auth", "Better Auth (开源自建 $0)", "Better Auth", IsCatAuth,
   true, false, true, true,
   "MIT 开源自建 $0 · 无限 MAU 随库部署",
   0m, 0m, 0m,
   0m, 0m, 0m,
   "better_auth", "vps_1c2g",
   new string[0],
   new string[] { "better-auth.com" },
   "npm install better-auth && npx @better-auth/cli migrate",
   "直连自有 Postgres/SQLite 零按人头溢价，需自管发信与会话安全",
   "https://www.better-auth.com/"),

  new IsPlatformSpec(
   "auth0", "Auth0", "Okta / Auth0", IsCatAuth,
   false, false, true, true,
   "25K MAU 免费 · Essentials $35 起",
   0m, 0m, 350m,
   0m, 0m, 0m,
   "", "",
   new string[] { "auth0" },
   new string[] { "auth0.com" },
   "npm install @auth0/nextjs-auth0",
   "超 25K MAU 或开企业 SSO/MFA 价格跳涨，深度绑定后迁移贵",
   "https://auth0.com/pricing"),

  new IsPlatformSpec(
   "cloudflare-access", "Cloudflare Access (Zero Trust 50席免费)", "Cloudflare", IsCatAuth,
   false, false, true, true,
   "Zero Trust 50 席永久免费 · 边缘零信任",
   0m, 0m, 0m,
   0m, 0m, 0m,
   "", "",
   new string[] { "cloudflare" },
   new string[] { "cloudflare.com" },
   "npx wrangler login && cloudflared access login https://admin.example.com",
   "适合后台/内部工具 50 席内零成本防护，C 端万级用户需另配 Auth",
   "https://www.cloudflare.com/plans/zero-trust-services/"),

  // ===== 2. email (5) =====
  new IsPlatformSpec(
   "resend", "Resend", "Resend", IsCatEmail,
   false, false, true, true,
   "3K 封/月免费(日限100) · Pro $20 含 50K",
   0m, 20m, 90m,
   0m, 0m, 0m,
   "", "",
   new string[] { "resend" },
   new string[] { "resend.com" },
   "npm install resend",
   "免费层日限 100 封易在推广日触顶；上线前须配齐 SPF/DKIM/DMARC",
   "https://resend.com/pricing"),

  new IsPlatformSpec(
   "amazon-ses", "Amazon SES", "AWS", IsCatEmail,
   false, false, true, true,
   "$0.10/1K 封极低单价 · 新号含免费额",
   0.2m, 3m, 15m,
   0m, 0m, 0m,
   "", "",
   new string[] { "aws" },
   new string[] { "aws.amazon.com" },
   "npm install @aws-sdk/client-sesv2",
   "默认沙箱须申诉出沙箱；高退信率易遭 AWS 暂停发信权限",
   "https://aws.amazon.com/ses/pricing/"),

  new IsPlatformSpec(
   "postmark", "Postmark", "ActiveCampaign", IsCatEmail,
   false, false, true, true,
   "100 封/月开发免费 · $15/月含 10K 封",
   15m, 55m, 115m,
   0m, 0m, 0m,
   "", "",
   new string[0],
   new string[] { "postmarkapp.com" },
   "npm install postmark",
   "事务邮件到达率行业顶尖但无大免费档，禁止混发冷开发营销信",
   "https://postmarkapp.com/pricing"),

  new IsPlatformSpec(
   "brevo", "Brevo", "Brevo", IsCatEmail,
   false, false, true, true,
   "300 封/天(约 9K/月)永久免费",
   0m, 9m, 49m,
   0m, 0m, 0m,
   "", "",
   new string[0],
   new string[] { "brevo.com", "sendinblue.com" },
   "npm install @getbrevo/brevo",
   "免费版带 Brevo 底部标识且按日限流，突发注册波峰需升级",
   "https://www.brevo.com/pricing/"),

  new IsPlatformSpec(
   "cloudflare-email-routing", "Cloudflare Email Routing ($0 域名收信转发)", "Cloudflare", IsCatEmail,
   false, false, true, true,
   "无限域名收信转发 + Email Workers $0",
   0m, 0m, 0m,
   0m, 0m, 0m,
   "", "",
   new string[] { "cloudflare" },
   new string[] { "cloudflare.com" },
   "npx wrangler deploy --name email-worker",
   "仅负责收信转发与 Worker 触发，对外发送验证码需配 Resend/SES",
   "https://developers.cloudflare.com/email-routing/"),

  // ===== 3. observability (5) =====
  new IsPlatformSpec(
   "langfuse", "Langfuse (LLM 追踪开源可自建)", "Langfuse", IsCatObservability,
   true, false, true, true,
   "Cloud 50K 观测/月免费 · MIT 开源可自建",
   0m, 29m, 199m,
   0m, 0m, 0m,
   "langfuse", "vps_2c4g",
   new string[0],
   new string[] { "langfuse.com" },
   "git clone https://github.com/langfuse/langfuse.git && cd langfuse && docker compose up -d",
   "v3 自建依赖 ClickHouse+Redis，建议至少 2C 4G VPS 避免 OOM",
   "https://langfuse.com/pricing"),

  new IsPlatformSpec(
   "helicone", "Helicone LLM Gateway", "Helicone", IsCatObservability,
   true, false, true, true,
   "10K 请求/月免费 · Pro $20/月",
   0m, 20m, 79m,
   0m, 0m, 0m,
   "", "",
   new string[0],
   new string[] { "helicone.ai" },
   "curl -s https://oai.helicone.ai/v1/chat/completions -H \"Helicone-Auth: Bearer <KEY>\"",
   "仅需改 BaseURL 一行接入缓存与限流；高并发注意代理链路延迟",
   "https://www.helicone.ai/pricing"),

  new IsPlatformSpec(
   "sentry", "Sentry Developer", "Sentry", IsCatObservability,
   true, false, true, true,
   "Developer 5K 错误/月免费 · Team $26",
   0m, 26m, 80m,
   0m, 0m, 0m,
   "", "",
   new string[0],
   new string[] { "sentry.io" },
   "npx @sentry/wizard@latest -i nextjs",
   "默认全量采样 Trace 极易烧光免费额，须调低 tracesSampleRate",
   "https://sentry.io/pricing/"),

  new IsPlatformSpec(
   "posthog", "PostHog", "PostHog", IsCatObservability,
   true, false, true, true,
   "1M 事件 + 5K 录屏/月永久免费",
   0m, 0m, 45m,
   0m, 0m, 0m,
   "", "",
   new string[0],
   new string[] { "posthog.com" },
   "npm install posthog-js",
   "独立站一站式分析/录屏/实验神器；注意设消费上限防异常埋点暴增",
   "https://posthog.com/pricing"),

  new IsPlatformSpec(
   "umami-selfhost", "Umami Self-Host (开源轻量统计 $0)", "Umami", IsCatObservability,
   true, false, true, true,
   "MIT 开源无 Cookie 统计 $0 · Cloud 100K",
   0m, 0m, 0m,
   0m, 0m, 0m,
   "umami", "vps_1c2g",
   new string[0],
   new string[] { "umami.is" },
   "docker run -d --name umami -p 3000:3000 -e DATABASE_URL=<PG_URL> ghcr.io/umami-software/umami:postgresql-latest",
   "无 Cookie 免 GDPR 弹窗且脚本不足 2KB，1C 2G 小鸡即可稳跑",
   "https://umami.is/pricing"),

  // ===== 4. workflow (4) =====
  new IsPlatformSpec(
   "trigger-dev", "Trigger.dev", "Trigger.dev", IsCatWorkflow,
   true, false, true, true,
   "$5/月免费算力 · Hobby $10 · 开源可自建",
   0m, 10m, 50m,
   0m, 0m, 0m,
   "trigger", "vps_2c4g",
   new string[0],
   new string[] { "trigger.dev" },
   "npx trigger.dev@latest init",
   "长耗时 AI Agent 任务免受 Serverless 超时限制；自建需 2C 4G+ Docker",
   "https://trigger.dev/pricing"),

  new IsPlatformSpec(
   "inngest", "Inngest", "Inngest", IsCatWorkflow,
   true, false, true, true,
   "50K 执行/月免费 · Pro $75/月",
   0m, 0m, 75m,
   0m, 0m, 0m,
   "", "",
   new string[0],
   new string[] { "inngest.com" },
   "npm install inngest && npx inngest-cli@latest dev",
   "免费到 Pro 跨度较大($0->$75)，高并发步进队列提前评估并发上限",
   "https://www.inngest.com/pricing"),

  new IsPlatformSpec(
   "upstash-qstash", "Upstash QStash / Workflow", "Upstash", IsCatWorkflow,
   false, false, true, true,
   "500 消息/天免费 · 按量 $1/100K 消息",
   0m, 2m, 10m,
   0m, 0m, 0m,
   "", "",
   new string[] { "upstash" },
   new string[] { "upstash.com" },
   "npm install @upstash/qstash @upstash/workflow",
   "HTTP 推送模型完美适配 Vercel/CF Workers；须校验 Upstash 签名头",
   "https://upstash.com/pricing/qstash"),

  new IsPlatformSpec(
   "cloudflare-queues", "Cloudflare Queues & Cron", "Cloudflare", IsCatWorkflow,
   false, false, true, true,
   "Workers Paid $5/月含百万操作 · Cron 免费",
   5m, 5m, 15m,
   0m, 0m, 0m,
   "", "",
   new string[] { "cloudflare" },
   new string[] { "cloudflare.com" },
   "npx wrangler queues create saas-jobs",
   "绑定 CF 生态性价比极高且零出站费，单消息体上限 128KB",
   "https://developers.cloudflare.com/queues/platform/pricing/"),

  // ===== 5. payment_mor (5) =====
  new IsPlatformSpec(
   "stripe-direct", "Stripe Direct", "Stripe", IsCatPaymentMor,
   false, false, false, true,
   "无月租 · 2.9%+$0.30 (非美卡 +1.5%)",
   0m, 0m, 0m,
   2.9m, 0.30m, 1.5m,
   "", "",
   new string[] { "stripe" },
   new string[] { "stripe.com" },
   "npm install stripe && stripe listen --forward-to localhost:3000/api/webhook",
   "非 MoR 需自报全球 VAT/销售税且需海外/香港主体，新号遇争议易冻资",
   "https://stripe.com/pricing"),

  new IsPlatformSpec(
   "creem-mor", "Creem.io AI MoR", "Creem", IsCatPaymentMor,
   false, true, true, true,
   "个人免海外公司 MoR · 3.9%+$0.40 无跨境附加",
   0m, 0m, 0m,
   3.9m, 0.40m, 0m,
   "", "",
   new string[0],
   new string[] { "creem.io" },
   "npm install creem",
   "面向独立 AI SaaS 审核友好且代缴全球税，提现需确认目标币种通道费",
   "https://www.creem.io/pricing"),

  new IsPlatformSpec(
   "polar-mor", "Polar.sh Open-Source MoR", "Polar", IsCatPaymentMor,
   true, true, true, true,
   "开源 MoR · 4.0%+$0.40 个人免海外公司",
   0m, 0m, 0m,
   4.0m, 0.40m, 0m,
   "", "",
   new string[0],
   new string[] { "polar.sh" },
   "npm install @polar-sh/sdk @polar-sh/nextjs",
   "开源/开发者产品生态极佳，部分高风险类目及提现地区需核对支持列表",
   "https://polar.sh/docs/merchant-of-record/fees"),

  new IsPlatformSpec(
   "lemonsqueezy-mor", "Lemon Squeezy MoR", "Lemon Squeezy", IsCatPaymentMor,
   false, true, true, true,
   "个人可接 MoR · 5.0%+$0.50 (国际卡 +1.5%)",
   0m, 0m, 0m,
   5.0m, 0.50m, 1.5m,
   "", "",
   new string[0],
   new string[] { "lemonsqueezy.com" },
   "npm install @lemonsqueezy/lemonsqueezy.js",
   "已被 Stripe 收购；国际卡/PayPal 叠加 +1.5% 后小额客单损耗可达 9%+",
   "https://www.lemonsqueezy.com/pricing"),

  new IsPlatformSpec(
   "paddle-mor", "Paddle MoR", "Paddle", IsCatPaymentMor,
   false, true, false, true,
   "老牌 B2B SaaS MoR · 5.0%+$0.50 全包税",
   0m, 0m, 0m,
   5.0m, 0.50m, 0m,
   "", "",
   new string[0],
   new string[] { "paddle.com" },
   "npm install @paddle/paddle-node-sdk",
   "合规审核严格且通常需企业主体与完整退款/隐私页，适合高客单 B2B",
   "https://www.paddle.com/pricing")
 };

 static string IsCleanText(string value, int maxLen) {
  if (string.IsNullOrWhiteSpace(value)) return "";
  string cleaned;
  try {
   cleaned = isControlCharRegex.Replace(value, " ").Trim();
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

 static decimal IsRoundClean(decimal value, int decimals) {
  decimal rounded = Math.Round(value, decimals, MidpointRounding.AwayFromZero);
  if (rounded == 0m) return 0m;
  string fmt = decimals <= 2 ? "0.##" : "0.####";
  decimal clean;
  if (decimal.TryParse(rounded.ToString(fmt, CultureInfo.InvariantCulture), NumberStyles.Number, CultureInfo.InvariantCulture, out clean)) {
   return clean;
  }
  return rounded;
 }

 static bool IsTryParseDecimal(object raw, out decimal value) {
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

 static int IsParseInt(object raw, int fallback) {
  if (raw == null) return fallback;
  if (raw is int) return (int)raw;
  if (raw is long) {
   long lv = (long)raw;
   if (lv >= int.MinValue && lv <= int.MaxValue) return (int)lv;
   return fallback;
  }
  decimal dv;
  if (IsTryParseDecimal(raw, out dv)) {
   decimal r = Math.Round(dv, 0, MidpointRounding.AwayFromZero);
   if (r >= int.MinValue && r <= int.MaxValue) return (int)r;
  }
  return fallback;
 }

 static bool IsParseBool(object raw) {
  if (raw == null) return false;
  if (raw is bool) return (bool)raw;
  string s = Convert.ToString(raw, CultureInfo.InvariantCulture);
  if (string.IsNullOrWhiteSpace(s)) return false;
  s = s.Trim();
  return string.Equals(s, "true", StringComparison.OrdinalIgnoreCase) || s == "1";
 }

 static string IsGetDictString(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return "";
  return Convert.ToString(obj, CultureInfo.InvariantCulture) ?? "";
 }

 static string IsSanitizeHttpsUrl(string rawUrl) {
  if (string.IsNullOrWhiteSpace(rawUrl)) return "";
  Uri parsed;
  if (Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out parsed) && IsSafeHttpsUri(parsed)) {
   return parsed.AbsoluteUri;
  }
  return "";
 }

 static string IsNormalizeIsoTimestamp(string raw) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  DateTimeOffset dt;
  if (DateTimeOffset.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt)) {
   return dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  }
  return IsCleanText(raw, 24);
 }

 internal static decimal ComputeIndieSaasMorMonthlyFee(
  decimal mrrUsd,
  decimal aovUsd,
  decimal feePct,
  decimal fixedFeeUsd,
  decimal intlExtraPct,
  bool includeIntl,
  out decimal effectiveTakeRatePct) {
  effectiveTakeRatePct = 0m;
  if (mrrUsd <= 0m || aovUsd <= 0m) return 0m;
  decimal txCount = mrrUsd / aovUsd;
  decimal pctTotal = feePct + (includeIntl ? intlExtraPct : 0m);
  decimal feeUsd = (mrrUsd * pctTotal / 100m) + (txCount * fixedFeeUsd);
  effectiveTakeRatePct = IsRoundClean((feeUsd / mrrUsd) * 100m, 2);
  return IsRoundClean(feeUsd, 2);
 }

 static bool IsTryReadUsdCnyFromFxFile(string path, out decimal rate) {
  rate = 0m;
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
  try {
   string raw = ReadTextReadOnlyShared(path);
   if (!IsLikelyValidJson(raw)) return false;
   var root = Codec().DeserializeObject(raw) as Dictionary<string, object>;
   if (root == null) return false;

   object topRateObj;
   decimal parsed;
   if (root.TryGetValue("usd_cny", out topRateObj) && IsTryParseDecimal(topRateObj, out parsed)) {
    if (parsed >= IndieSaasMinUsdCny && parsed <= IndieSaasMaxUsdCny) {
     rate = IsRoundClean(parsed, 4);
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
      if (!string.Equals(IsGetDictString(cur, "code").Trim(), "USD", StringComparison.OrdinalIgnoreCase)) continue;
      object cnyObj;
      if (cur.TryGetValue("cny_per_unit", out cnyObj) && IsTryParseDecimal(cnyObj, out parsed)) {
       if (parsed >= IndieSaasMinUsdCny && parsed <= IndieSaasMaxUsdCny) {
        rate = IsRoundClean(parsed, 4);
        return true;
       }
      }
      object upcObj;
      decimal upc;
      if (cur.TryGetValue("units_per_cny", out upcObj) && IsTryParseDecimal(upcObj, out upc) && upc > 0.05m) {
       decimal inv = 1m / upc;
       if (inv >= IndieSaasMinUsdCny && inv <= IndieSaasMaxUsdCny) {
        rate = IsRoundClean(inv, 4);
        return true;
       }
      }
     }
    }
   }
  } catch (Exception) { }
  return false;
 }

 static bool IsTryReadUsdCnyFromHead(string path, out decimal rate) {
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
    var m = isUsdCnyHeadRegex.Match(head);
    decimal parsed;
    if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)) {
     if (parsed >= IndieSaasMinUsdCny && parsed <= IndieSaasMaxUsdCny) {
      rate = IsRoundClean(parsed, 4);
      return true;
     }
    }
   } catch (RegexMatchTimeoutException) { }
  } catch (Exception) { }
  return false;
 }

 internal static decimal ReadIndieSaasUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return IndieSaasFallbackUsdCny;
  decimal rate;
  if (IsTryReadUsdCnyFromFxFile(Path.Combine(cacheDir, "live-fx-payment.json"), out rate)) {
   return rate;
  }
  if (IsTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-sms-prices.json"), out rate)) {
   return rate;
  }
  if (IsTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-model-radar.json"), out rate)) {
   return rate;
  }
  return IndieSaasFallbackUsdCny;
 }

 static string IsNormalizeStatusLevel(string rawLevel) {
  if (string.IsNullOrWhiteSpace(rawLevel)) return IsStatusNa;
  string s = rawLevel.Trim().ToLowerInvariant();
  if (s == IsStatusOk || s == "none" || s == "operational") return IsStatusOk;
  if (s == IsStatusWarn || s == "minor" || s == "degraded" || s == "degraded_performance" || s == "partial_outage") return IsStatusWarn;
  if (s == IsStatusErr || s == "error" || s == "major" || s == "critical" || s == "major_outage" || s == "outage") return IsStatusErr;
  return IsStatusNa;
 }

 static int IsStatusSeverityRank(string level) {
  if (level == IsStatusErr) return 3;
  if (level == IsStatusWarn) return 2;
  if (level == IsStatusOk) return 1;
  return 0;
 }

 internal static Dictionary<string, string> ParseIndieSaasApiStatusMap(string apiStatusJson) {
  var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
  if (!IsLikelyValidJson(apiStatusJson)) return map;
  try {
   var root = Codec().DeserializeObject(apiStatusJson) as Dictionary<string, object>;
   if (root == null) return map;
   object providersObj;
   if (!root.TryGetValue("providers", out providersObj)) return map;
   var providers = providersObj as IList;
   if (providers == null) return map;

   for (int i = 0; i < providers.Count; i++) {
    var pDict = providers[i] as Dictionary<string, object>;
    if (pDict == null) continue;
    string id = IsGetDictString(pDict, "id").Trim();
    if (string.IsNullOrEmpty(id)) continue;
    string level = IsNormalizeStatusLevel(IsGetDictString(pDict, "level"));
    if (level == IsStatusNa) {
     level = IsNormalizeStatusLevel(IsGetDictString(pDict, "indicator"));
    }
    if (level == IsStatusNa) continue;
    string existing;
    if (!map.TryGetValue(id, out existing) || IsStatusSeverityRank(level) > IsStatusSeverityRank(existing)) {
     map[id] = level;
    }
   }
  } catch (Exception) {
   map.Clear();
  }
  return map;
 }

 static string IsResolveStatusLevel(IsPlatformSpec spec, Dictionary<string, string> statusMap) {
  if (spec == null || spec.StatusKeys == null || spec.StatusKeys.Length == 0 || statusMap == null || statusMap.Count == 0) {
   return IsStatusNa;
  }
  string best = IsStatusNa;
  int bestRank = 0;
  for (int i = 0; i < spec.StatusKeys.Length; i++) {
   string key = spec.StatusKeys[i];
   if (string.IsNullOrEmpty(key)) continue;
   string level;
   if (statusMap.TryGetValue(key, out level)) {
    int rank = IsStatusSeverityRank(level);
    if (rank > bestRank) {
     bestRank = rank;
     best = level;
    }
   }
  }
  return best;
 }

 static void IsParseVpsMatches(string vpsRaw, out IsVpsMatch best1c2g, out IsVpsMatch best2c4g) {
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
    if (!row.TryGetValue("price_usd_month", out pObj) || !IsTryParseDecimal(pObj, out priceUsd) || priceUsd <= 0m || priceUsd > 5000m) continue;
    if (!row.TryGetValue("ram_gb", out ramObj) || !IsTryParseDecimal(ramObj, out ramGb) || ramGb <= 0m) continue;
    int vcpu = row.ContainsKey("vcpu") ? IsParseInt(row["vcpu"], 0) : 0;
    if (vcpu <= 0) continue;
    string provider = IsCleanText(IsGetDictString(row, "provider"), 32);
    string plan = IsCleanText(IsGetDictString(row, "plan"), 36);
    if (string.IsNullOrEmpty(provider)) continue;

    var cand = new IsVpsMatch {
     Provider = provider,
     Plan = plan,
     PriceUsdMo = IsRoundClean(priceUsd, 2),
     Vcpu = vcpu,
     RamGb = IsRoundClean(ramGb, 2)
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

 static void IsAddNormalizedHost(HashSet<string> hosts, string rawUrl) {
  if (hosts == null || string.IsNullOrWhiteSpace(rawUrl)) return;
  Uri u;
  if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out u)) return;
  string h = (u.Host ?? "").ToLowerInvariant();
  if (h.StartsWith("www.", StringComparison.Ordinal)) h = h.Substring(4);
  if (h.Length > 0) hosts.Add(h);
 }

 static void IsCollectUrlsFromObject(object obj, HashSet<string> hosts, int depth) {
  if (obj == null || depth > 4) return;
  string s = obj as string;
  if (s != null) {
   if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) {
    IsAddNormalizedHost(hosts, s);
   }
   return;
  }
  var dict = obj as Dictionary<string, object>;
  if (dict != null) {
   foreach (var kv in dict) {
    IsCollectUrlsFromObject(kv.Value, hosts, depth + 1);
   }
   return;
  }
  var list = obj as IList;
  if (list != null) {
   for (int i = 0; i < list.Count; i++) {
    IsCollectUrlsFromObject(list[i], hosts, depth + 1);
   }
  }
 }

 static HashSet<string> IsReadLocalFreeForDevHosts(string cacheDir) {
  var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  if (string.IsNullOrEmpty(cacheDir) || !Directory.Exists(cacheDir)) return hosts;

  // 1. Check any local *free*dev*.json cache if present
  try {
   string[] candidateFiles = Directory.GetFiles(cacheDir, "*free*dev*.json");
   for (int f = 0; f < candidateFiles.Length; f++) {
    string raw = ReadIndieSaasOptionalFile(candidateFiles[f]);
    if (string.IsNullOrEmpty(raw)) continue;
    object parsed = Codec().DeserializeObject(raw);
    IsCollectUrlsFromObject(parsed, hosts, 0);
   }
  } catch (Exception) { }

  // 2. Cross-read live-cloud-infra.json entries where ffd_verified == true
  try {
   string ciRaw = ReadIndieSaasOptionalFile(Path.Combine(cacheDir, "live-cloud-infra.json"));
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
       if (row.TryGetValue("ffd_verified", out fvObj) && IsParseBool(fvObj)) {
        IsAddNormalizedHost(hosts, IsGetDictString(row, "url"));
       }
      }
     }
    }
   }
  } catch (Exception) { }

  // 3. Cross-read benefits-v3.json entries sourced from Free for Dev
  try {
   string benRaw = ReadIndieSaasOptionalFile(Path.Combine(cacheDir, "benefits-v3.json"));
   if (!string.IsNullOrEmpty(benRaw)) {
    var list = Codec().DeserializeObject(benRaw) as IList;
    if (list != null) {
     for (int i = 0; i < list.Count; i++) {
      var row = list[i] as Dictionary<string, object>;
      if (row == null) continue;
      string site = IsGetDictString(row, "site");
      if (site.IndexOf("Free for Dev", StringComparison.OrdinalIgnoreCase) >= 0
       || site.IndexOf("free-for-dev", StringComparison.OrdinalIgnoreCase) >= 0) {
       IsAddNormalizedHost(hosts, IsGetDictString(row, "url"));
      }
     }
    }
   }
  } catch (Exception) { }

  return hosts;
 }

 static bool IsMatchesFfdHosts(IsPlatformSpec spec, HashSet<string> ffdHosts) {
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

 static bool IsIndieSaasRollingTag(string tag) {
  if (string.IsNullOrWhiteSpace(tag)) return true;
  try {
   return isRollingTagRegex.IsMatch(tag.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static string IsNormalizeReleaseTag(string rawTag) {
  string cleaned = IsCleanText(rawTag, 36);
  if (string.IsNullOrEmpty(cleaned)) return "";
  try {
   var m = isSemverExtractRegex.Match(cleaned);
   if (m.Success) {
    return "v" + m.Groups[1].Value;
   }
  } catch (RegexMatchTimeoutException) { }
  return cleaned;
 }

 static string IsExtractReleaseVersion(string releaseUrl, string entryId, string entryTitle) {
  if (!string.IsNullOrEmpty(releaseUrl)) {
   try {
    var m = isReleaseTagUrlRegex.Match(releaseUrl);
    if (m.Success) {
     string rawTag = m.Groups[1].Value;
     try { rawTag = Uri.UnescapeDataString(rawTag); } catch (Exception) { }
     string norm = IsNormalizeReleaseTag(rawTag);
     if (!string.IsNullOrEmpty(norm)) return norm;
    }
   } catch (RegexMatchTimeoutException) { }
  }
  if (!string.IsNullOrEmpty(entryId)) {
   try {
    var m = isAtomIdTagRegex.Match(entryId);
    if (m.Success) {
     string norm = IsNormalizeReleaseTag(m.Groups[1].Value);
     if (!string.IsNullOrEmpty(norm)) return norm;
    }
   } catch (RegexMatchTimeoutException) { }
  }
  return IsNormalizeReleaseTag(entryTitle);
 }

 internal static IsReleaseInfo ParseIndieSaasReleaseAtom(string xmlRaw, string fallbackRepo) {
  var result = new IsReleaseInfo { Ok = false, Version = "", ReleasedAt = "", ReleaseUrl = "" };
  if (string.IsNullOrWhiteSpace(xmlRaw)) return result;

  try {
   var settings = new XmlReaderSettings {
    DtdProcessing = DtdProcessing.Prohibit,
    XmlResolver = null,
    MaxCharactersInDocument = 8000000,
    IgnoreComments = true,
    IgnoreWhitespace = true
   };

   IsReleaseInfo firstCandidate = null;
   IsReleaseInfo preferredCandidate = null;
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

      string safeLink = IsSanitizeHttpsUrl(linkHref);
      if (string.IsNullOrEmpty(safeLink) && !string.IsNullOrEmpty(fallbackRepo)) {
       safeLink = IsSanitizeHttpsUrl("https://github.com/" + fallbackRepo + "/releases");
      }
      string version = IsExtractReleaseVersion(safeLink, entryId, title);
      string normDate = IsNormalizeIsoTimestamp(updated);

      if (!string.IsNullOrEmpty(version)) {
       var cand = new IsReleaseInfo {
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
       if (preferredCandidate == null && !IsIndieSaasRollingTag(version) && !isPrerelease) {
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

 static Dictionary<string, IsPriorItem> ParseExistingIndieSaasCache(string existingRaw) {
  var map = new Dictionary<string, IsPriorItem>(32, StringComparer.OrdinalIgnoreCase);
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
    string id = IsCleanText(IsGetDictString(row, "id"), 40);
    if (string.IsNullOrEmpty(id)) continue;
    object fvObj;
    bool ffd = row.TryGetValue("ffd_verified", out fvObj) && IsParseBool(fvObj);
    map[id] = new IsPriorItem {
     LatestVersion = IsCleanText(IsGetDictString(row, "latest_version"), 36),
     ReleasedAt = IsNormalizeIsoTimestamp(IsGetDictString(row, "released_at")),
     FfdVerified = ffd
    };
   }
  } catch (Exception) {
   map.Clear();
  }
  return map;
 }

 internal static string BuildIndieSaasRadarJson(
  Dictionary<string, IsReleaseInfo> liveAtoms,
  string apiStatusRaw,
  string vpsPricesRaw,
  HashSet<string> ffdHosts,
  string existingCacheRaw,
  decimal usdCny) {
  var priorMap = ParseExistingIndieSaasCache(existingCacheRaw);
  var statusMap = ParseIndieSaasApiStatusMap(apiStatusRaw);

  decimal safeFx = (usdCny >= IndieSaasMinUsdCny && usdCny <= IndieSaasMaxUsdCny)
   ? IsRoundClean(usdCny, 4)
   : IndieSaasFallbackUsdCny;

  IsReleaseInfo betterAuthRel = null;
  IsReleaseInfo langfuseRel = null;
  IsReleaseInfo umamiRel = null;
  IsReleaseInfo triggerRel = null;
  if (liveAtoms != null) {
   liveAtoms.TryGetValue("better_auth", out betterAuthRel);
   liveAtoms.TryGetValue("langfuse", out langfuseRel);
   liveAtoms.TryGetValue("umami", out umamiRel);
   liveAtoms.TryGetValue("trigger", out triggerRel);
  }

  bool okBetterAuth = betterAuthRel != null && betterAuthRel.Ok;
  bool okLangfuse = langfuseRel != null && langfuseRel.Ok;
  bool okUmami = umamiRel != null && umamiRel.Ok;
  bool okTrigger = triggerRel != null && triggerRel.Ok;

  int liveSourcesOk = (okBetterAuth ? 1 : 0) + (okLangfuse ? 1 : 0) + (okUmami ? 1 : 0) + (okTrigger ? 1 : 0);

  // If all 4 remote Atom sources fail and a valid prior cache exists, return null to preserve prior cache.
  if (liveSourcesOk == 0 && priorMap.Count > 0) {
   return null;
  }

  IsVpsMatch vps1c2g;
  IsVpsMatch vps2c4g;
  IsParseVpsMatches(vpsPricesRaw, out vps1c2g, out vps2c4g);

  decimal vps1c2gCny = vps1c2g != null ? IsRoundClean(vps1c2g.PriceUsdMo * safeFx, 2) : IsRoundClean(3.0m * safeFx, 2);
  string vps1c2gLabel = vps1c2g != null
   ? (vps1c2g.Provider + " " + vps1c2g.Plan + " (" + vps1c2g.Vcpu.ToString(CultureInfo.InvariantCulture) + "C/" + vps1c2g.RamGb.ToString("0.#", CultureInfo.InvariantCulture) + "G)")
   : "1C 2G 入门 VPS 基准";

  decimal vps2c4gCny = vps2c4g != null ? IsRoundClean(vps2c4g.PriceUsdMo * safeFx, 2) : IsRoundClean(4.5m * safeFx, 2);
  string vps2c4gLabel = vps2c4g != null
   ? (vps2c4g.Provider + " " + vps2c4g.Plan + " (" + vps2c4g.Vcpu.ToString(CultureInfo.InvariantCulture) + "C/" + vps2c4g.RamGb.ToString("0.#", CultureInfo.InvariantCulture) + "G)")
   : "2C 4G VPS 基准";

  string nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  var items = new List<IndieSaasItem>(isPlatformCatalog.Length);

  int catAuth = 0, catEmail = 0, catObs = 0, catWf = 0, catMor = 0;
  int liveVerifiedItems = 0, freeTierCount = 0, openSourceCount = 0, morCount = 0, noCompanyMorCount = 0;

  for (int i = 0; i < isPlatformCatalog.Length; i++) {
   var spec = isPlatformCatalog[i];
   string safeUrl = IsSanitizeHttpsUrl(spec.Url);
   if (string.IsNullOrEmpty(safeUrl)) continue;

   IsPriorItem prior = null;
   priorMap.TryGetValue(spec.Id, out prior);

   string latestVersion = "";
   string releasedAt = "";
   bool liveVerified = false;

   if (!string.IsNullOrEmpty(spec.AtomKey)) {
    IsReleaseInfo rel = null;
    if (liveAtoms != null) liveAtoms.TryGetValue(spec.AtomKey, out rel);
    if (rel != null && rel.Ok) {
     latestVersion = IsCleanText(rel.Version, 36);
     releasedAt = IsNormalizeIsoTimestamp(rel.ReleasedAt);
     liveVerified = true;
    } else if (prior != null) {
     latestVersion = IsCleanText(prior.LatestVersion, 36);
     releasedAt = IsNormalizeIsoTimestamp(prior.ReleasedAt);
    }
   }

   decimal selfHostVpsCny = 0m;
   if (string.Equals(spec.SelfHostTier, "vps_1c2g", StringComparison.Ordinal)) {
    selfHostVpsCny = vps1c2gCny;
   } else if (string.Equals(spec.SelfHostTier, "vps_2c4g", StringComparison.Ordinal)) {
    selfHostVpsCny = vps2c4gCny;
   }

   bool ffdVerified = IsMatchesFfdHosts(spec, ffdHosts);
   if (!ffdVerified && (ffdHosts == null || ffdHosts.Count == 0) && prior != null) {
    ffdVerified = prior.FfdVerified;
   }

   string statusLevel = IsResolveStatusLevel(spec, statusMap);

   if (string.Equals(spec.Category, IsCatAuth, StringComparison.Ordinal)) catAuth++;
   else if (string.Equals(spec.Category, IsCatEmail, StringComparison.Ordinal)) catEmail++;
   else if (string.Equals(spec.Category, IsCatObservability, StringComparison.Ordinal)) catObs++;
   else if (string.Equals(spec.Category, IsCatWorkflow, StringComparison.Ordinal)) catWf++;
   else if (string.Equals(spec.Category, IsCatPaymentMor, StringComparison.Ordinal)) catMor++;

   if (liveVerified) liveVerifiedItems++;
   if (spec.HasFreeTier) freeTierCount++;
   if (spec.IsOpenSource) openSourceCount++;
   if (spec.IsMor) {
    morCount++;
    if (spec.NoCompanyOk) noCompanyMorCount++;
   }

   items.Add(new IndieSaasItem {
    id = spec.Id,
    name = spec.Name,
    vendor = spec.Vendor,
    category = spec.Category,
    is_open_source = spec.IsOpenSource,
    is_mor = spec.IsMor,
    no_company_ok = spec.NoCompanyOk,
    status_level = statusLevel,
    has_free_tier = spec.HasFreeTier,
    free_quota_summary = IsCleanText(spec.FreeQuotaSummary, 56),
    cost_1k_mau_usd = IsRoundClean(spec.Cost1kMauUsd, 2),
    cost_10k_mau_usd = IsRoundClean(spec.Cost10kMauUsd, 2),
    cost_50k_mau_usd = IsRoundClean(spec.Cost50kMauUsd, 2),
    fee_pct = IsRoundClean(spec.FeePct, 2),
    fixed_fee_usd = IsRoundClean(spec.FixedFeeUsd, 2),
    intl_extra_pct = IsRoundClean(spec.IntlExtraPct, 2),
    latest_version = latestVersion,
    released_at = releasedAt,
    selfhost_vps_cny_mo = selfHostVpsCny,
    ffd_verified = ffdVerified,
    live_verified = liveVerified,
    quick_cmd = IsCleanText(spec.QuickCmd, 140),
    pitfall_note = IsCleanText(spec.PitfallNote, 72),
    url = safeUrl
   });
  }

  var payload = new IndieSaasRadarPayload {
   updated_at = nowIso,
   usd_cny = safeFx,
   sources = new IndieSaasSources {
    better_auth_atom = new IndieSaasSourceStatus { ok = okBetterAuth, detail = okBetterAuth ? betterAuthRel.Version : "" },
    langfuse_atom = new IndieSaasSourceStatus { ok = okLangfuse, detail = okLangfuse ? langfuseRel.Version : "" },
    umami_atom = new IndieSaasSourceStatus { ok = okUmami, detail = okUmami ? umamiRel.Version : "" },
    trigger_atom = new IndieSaasSourceStatus { ok = okTrigger, detail = okTrigger ? triggerRel.Version : "" }
   },
   selfhost_refs = new IndieSaasSelfHostRefs {
    vps_1c2g_cny_mo = vps1c2gCny,
    vps_1c2g_label = IsCleanText(vps1c2gLabel, 48),
    vps_2c4g_cny_mo = vps2c4gCny,
    vps_2c4g_label = IsCleanText(vps2c4gLabel, 48)
   },
   summary = new IndieSaasRadarSummary {
    total = items.Count,
    live_sources_ok = liveSourcesOk,
    live_sources_total = 4,
    live_verified_items = liveVerifiedItems,
    free_tier_count = freeTierCount,
    open_source_count = openSourceCount,
    mor_count = morCount,
    no_company_mor_count = noCompanyMorCount,
    categories = new IndieSaasCategoriesSummary {
     auth = catAuth,
     email = catEmail,
     observability = catObs,
     workflow = catWf,
     payment_mor = catMor
    }
   },
   items = items
  };

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  // Progressive trimmer to strictly enforce <= 26,624 bytes (UTF-8 no BOM)
  if (utf8NoBom.GetByteCount(serialized) > IndieSaasMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = IsCleanText(payload.items[i].pitfall_note, 44);
    payload.items[i].free_quota_summary = IsCleanText(payload.items[i].free_quota_summary, 36);
    payload.items[i].quick_cmd = IsCleanText(payload.items[i].quick_cmd, 96);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > IndieSaasMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = IsCleanText(payload.items[i].pitfall_note, 26);
    payload.items[i].free_quota_summary = IsCleanText(payload.items[i].free_quota_summary, 24);
    payload.items[i].quick_cmd = IsCleanText(payload.items[i].quick_cmd, 64);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > IndieSaasMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = "";
    payload.items[i].free_quota_summary = IsCleanText(payload.items[i].free_quota_summary, 20);
    payload.items[i].quick_cmd = IsCleanText(payload.items[i].quick_cmd, 48);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > IndieSaasMaxPayloadBytes) {
   return null;
  }

  return serialized;
 }

 static async Task<string> ReadIndieSaasBoundedStringAsync(HttpResponseMessage resp, int maxBytes, CancellationToken ct) {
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

 static async Task<string> FetchIndieSaasAtomAsync(HttpClient primary, HttpClient fallback, string url) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(IndieSaasSourceTimeoutSeconds))) {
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
        attemptCts.CancelAfter(TimeSpan.FromSeconds(IndieSaasPrimaryAttemptSeconds));
       }
       using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, "application/atom+xml,application/xml,text/xml;q=0.9,*/*;q=0.8", attemptCts.Token)) {
        if (!resp.IsSuccessStatusCode) {
         if (hasFallback) continue;
         return null;
        }
        return await ReadIndieSaasBoundedStringAsync(resp, IndieSaasMaxResponseBytes, attemptCts.Token);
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

 static string ReadIndieSaasOptionalFile(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   string content = ReadTextReadOnlyShared(path);
   return IsLikelyValidJson(content) ? content : null;
  } catch (Exception) {
   return null;
  }
 }

 internal static async Task<string> BuildIndieSaasRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  string apiStatusRaw = null;
  string vpsRaw = null;
  HashSet<string> ffdHosts = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = ReadIndieSaasOptionalFile(Path.Combine(cacheDir, "live-indie-saas.json"));
   apiStatusRaw = ReadIndieSaasOptionalFile(Path.Combine(cacheDir, "live-api-status.json"));
   vpsRaw = ReadIndieSaasOptionalFile(Path.Combine(cacheDir, "live-vps-prices.json"));
   ffdHosts = IsReadLocalFreeForDevHosts(cacheDir);
  }
  decimal usdCny = ReadIndieSaasUsdCny(cacheDir);

  var liveAtoms = new Dictionary<string, IsReleaseInfo>(4, StringComparer.OrdinalIgnoreCase);
  var atomLock = new object();

  var atomEndpoints = new Tuple<string, string, string>[] {
   Tuple.Create("better_auth", IsBetterAuthAtomUrl, "better-auth/better-auth"),
   Tuple.Create("langfuse", IsLangfuseAtomUrl, "langfuse/langfuse"),
   Tuple.Create("umami", IsUmamiAtomUrl, "umami-software/umami"),
   Tuple.Create("trigger", IsTriggerAtomUrl, "triggerdotdev/trigger.dev")
  };

  using (var gate = new SemaphoreSlim(IndieSaasConcurrency, IndieSaasConcurrency)) {
   var tasks = new List<Task>(atomEndpoints.Length);
   for (int i = 0; i < atomEndpoints.Length; i++) {
    var ep = atomEndpoints[i];
    tasks.Add(RunThrottledAsync(gate, async () => {
     string xmlRaw = await FetchIndieSaasAtomAsync(primary, fallback, ep.Item2);
     if (string.IsNullOrWhiteSpace(xmlRaw)) return;
     var parsed = await Task.Run(() => ParseIndieSaasReleaseAtom(xmlRaw, ep.Item3));
     if (parsed != null && parsed.Ok) {
      lock (atomLock) {
       liveAtoms[ep.Item1] = parsed;
      }
     }
    }));
   }
   await Task.WhenAll(tasks);
  }

  return await Task.Run(() => BuildIndieSaasRadarJson(liveAtoms, apiStatusRaw, vpsRaw, ffdHosts, existingRaw, usdCny));
 }

 internal static void SaveIndieSaasCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid indie-saas radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > IndieSaasMaxPayloadBytes) {
   throw new InvalidDataException("Indie-saas radar cache exceeds 26624 byte limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  Directory.CreateDirectory(cacheDir);
  string livePath = Path.Combine(cacheDir, "live-indie-saas.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncIndieSaasRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-indie-saas.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, IndieSaasRadarTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["indie-saas.jsonState"] = "ok";
    data["indie-saas.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm");
   }
   return;
  }

  try {
   string payload = await BuildIndieSaasRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > IndieSaasMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["indie-saas.jsonState"] = "error"; }
    }
    return;
   }
   SaveLiveCache("indie-saas.json", payload);
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["indie-saas.jsonState"] = "error"; }
   }
  }
 }
}
