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
 internal static readonly TimeSpan AgentSandboxRadarTtl = TimeSpan.FromMinutes(240);

 const int AsbMaxPayloadBytes = 26624;
 const int AsbConcurrency = 4;
 const int AsbSourceTimeoutSeconds = 12;
 const int AsbPrimaryAttemptSeconds = 7;
 const int AsbMaxResponseBytes = 6 * 1024 * 1024;

 const decimal AsbFallbackUsdCny = 7.25m;
 const decimal AsbMinUsdCny = 6.0m;
 const decimal AsbMaxUsdCny = 8.5m;

 const string AsbCatCodeSandbox = "code_sandbox";
 const string AsbCatAgentBrowser = "agent_browser";
 const string AsbCatToolAuthEval = "tool_auth_eval";

 const string AsbUnitHour = "hour";
 const string AsbUnit10kCalls = "10k_calls";

 const string AsbStatusOk = "ok";
 const string AsbStatusWarn = "warn";
 const string AsbStatusErr = "err";
 const string AsbStatusNa = "na";

 const string AsbE2bAtomUrl = "https://github.com/e2b-dev/E2B/releases.atom";
 const string AsbDaytonaAtomUrl = "https://github.com/daytonaio/daytona/releases.atom";
 const string AsbSteelAtomUrl = "https://github.com/steel-dev/steel-browser/releases.atom";
 const string AsbPhoenixAtomUrl = "https://github.com/Arize-ai/phoenix/releases.atom";
 const string AsbComposioAtomUrl = "https://github.com/ComposioHQ/composio/releases.atom";

 static readonly TimeSpan asbRegexTimeout = TimeSpan.FromMilliseconds(500);

 static readonly Regex asbUsdCnyHeadRegex = new Regex(
  @"""usd_cny""\s*:\s*([0-9]+(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  asbRegexTimeout);

 static readonly Regex asbReleaseTagUrlRegex = new Regex(
  @"/releases/tag/([^?#]+)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  asbRegexTimeout);

 static readonly Regex asbAtomIdTagRegex = new Regex(
  @"Repository/\d+/(.+)$",
  RegexOptions.Compiled,
  asbRegexTimeout);

 static readonly Regex asbRollingTagRegex = new Regex(
  @"^(?:nightly|latest|edge|dev|main|master|continuous|canary|snapshot|alpha|beta)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  asbRegexTimeout);

 static readonly Regex asbSemverExtractRegex = new Regex(
  @"(?:^|[/@_-]|v)(\d+\.\d+(?:\.\d+)?(?:-[0-9A-Za-z.-]+)?)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  asbRegexTimeout);

 static readonly Regex asbControlCharRegex = new Regex(
  @"[\r\n\t\x00-\x1F\x7F]+",
  RegexOptions.Compiled,
  asbRegexTimeout);

 public sealed class AsbSourceStatus {
  public bool ok { get; set; }
  public string detail { get; set; }
 }

 public sealed class AsbSources {
  public AsbSourceStatus e2b_atom { get; set; }
  public AsbSourceStatus daytona_atom { get; set; }
  public AsbSourceStatus steel_atom { get; set; }
  public AsbSourceStatus phoenix_atom { get; set; }
  public AsbSourceStatus composio_atom { get; set; }
 }

 public sealed class AsbSelfHostRefs {
  public decimal vps_1c2g_cny_mo { get; set; }
  public string vps_1c2g_label { get; set; }
  public decimal vps_2c4g_cny_mo { get; set; }
  public string vps_2c4g_label { get; set; }
 }

 public sealed class AsbCategoriesSummary {
  public int code_sandbox { get; set; }
  public int agent_browser { get; set; }
  public int tool_auth_eval { get; set; }
 }

 public sealed class AsbRadarSummary {
  public int total { get; set; }
  public int live_sources_ok { get; set; }
  public int live_sources_total { get; set; }
  public int live_verified_items { get; set; }
  public int free_tier_count { get; set; }
  public int selfhost_count { get; set; }
  public int mcp_ready_count { get; set; }
  public AsbCategoriesSummary categories { get; set; }
 }

 public sealed class AsbPlatformItem {
  public string id { get; set; }
  public string name { get; set; }
  public string vendor { get; set; }
  public string category { get; set; }
  public bool is_selfhost { get; set; }
  public bool mcp_ready { get; set; }
  public bool has_free_tier { get; set; }
  public decimal free_monthly_hours { get; set; }
  public decimal free_monthly_calls_k { get; set; }
  public decimal free_credit_usd { get; set; }
  public string free_quota_note { get; set; }
  public string unit_type { get; set; }
  public decimal usd_per_unit { get; set; }
  public decimal cny_per_unit { get; set; }
  public int boot_latency_ms { get; set; }
  public string status_level { get; set; }
  public decimal selfhost_vps_cny_mo { get; set; }
  public string latest_version { get; set; }
  public string released_at { get; set; }
  public bool ffd_verified { get; set; }
  public bool live_verified { get; set; }
  public string quick_cmd { get; set; }
  public string pitfall_note { get; set; }
  public string url { get; set; }
 }

 public sealed class AsbRadarPayload {
  public string updated_at { get; set; }
  public decimal usd_cny { get; set; }
  public AsbSources sources { get; set; }
  public AsbSelfHostRefs selfhost_refs { get; set; }
  public AsbRadarSummary summary { get; set; }
  public List<AsbPlatformItem> items { get; set; }
 }

 internal sealed class AsbReleaseInfo {
  public bool Ok;
  public string Version;
  public string ReleasedAt;
  public string ReleaseUrl;
 }

 sealed class AsbPriorItem {
  public string LatestVersion;
  public string ReleasedAt;
  public bool FfdVerified;
 }

 sealed class AsbVpsMatch {
  public string Provider;
  public string Plan;
  public decimal PriceUsdMo;
  public int Vcpu;
  public decimal RamGb;
 }

 sealed class AsbCatalogSpec {
  public string Id;
  public string Name;
  public string Vendor;
  public string Category;
  public bool IsSelfHost;
  public bool McpReady;
  public bool HasFreeTier;
  public decimal FreeMonthlyHours;
  public decimal FreeMonthlyCallsK;
  public decimal FreeCreditUsd;
  public string FreeQuotaNote;
  public string UnitType;
  public decimal UsdPerUnit;
  public int BootLatencyMs;
  public string SelfHostTier;
  public string AtomKey;
  public string[] StatusKeys;
  public string[] FfdHosts;
  public string QuickCmd;
  public string PitfallNote;
  public string Url;

  public AsbCatalogSpec(
   string id,
   string name,
   string vendor,
   string category,
   bool isSelfHost,
   bool mcpReady,
   bool hasFreeTier,
   decimal freeMonthlyHours,
   decimal freeMonthlyCallsK,
   decimal freeCreditUsd,
   string freeQuotaNote,
   string unitType,
   decimal usdPerUnit,
   int bootLatencyMs,
   string selfHostTier,
   string atomKey,
   string[] statusKeys,
   string[] ffdHosts,
   string quickCmd,
   string pitfallNote,
   string url) {
   Id = id;
   Name = name;
   Vendor = vendor;
   Category = category;
   IsSelfHost = isSelfHost;
   McpReady = mcpReady;
   HasFreeTier = hasFreeTier;
   FreeMonthlyHours = freeMonthlyHours;
   FreeMonthlyCallsK = freeMonthlyCallsK;
   FreeCreditUsd = freeCreditUsd;
   FreeQuotaNote = freeQuotaNote;
   UnitType = unitType;
   UsdPerUnit = usdPerUnit;
   BootLatencyMs = bootLatencyMs;
   SelfHostTier = selfHostTier;
   AtomKey = atomKey;
   StatusKeys = statusKeys;
   FfdHosts = ffdHosts;
   QuickCmd = quickCmd;
   PitfallNote = pitfallNote;
   Url = url;
  }
 }

 static readonly AsbCatalogSpec[] asbCatalog = {
  // ===== 1. code_sandbox (7) =====
  new AsbCatalogSpec(
   "e2b-code-interpreter",
   "E2B Code Interpreter",
   "E2B",
   AsbCatCodeSandbox,
   false, true, true, 20m, 0m, 100m,
   "Hobby 赠 $100 体验额（约 20h+/月低频开发）· Firecracker microVM",
   AsbUnitHour, 0.10m, 150,
   "", "e2b",
   new string[0],
   new string[] { "e2b.dev" },
   "pip install e2b-code-interpreter && python -c \"from e2b_code_interpreter import Sandbox\"",
   "单实例默认 5 分钟超时回收；Hobby 免费体验额耗尽后按 vCPU/RAM 秒级计费",
   "https://e2b.dev/pricing"),

  new AsbCatalogSpec(
   "daytona-cloud",
   "Daytona Cloud AI Sandbox",
   "Daytona",
   AsbCatCodeSandbox,
   false, true, true, 30m, 0m, 200m,
   "新号赠 $200 免费算力额（约 30h+ 沙箱）· 亚百毫秒冷启",
   AsbUnitHour, 0.09m, 90,
   "", "daytona",
   new string[0],
   new string[] { "daytona.io" },
   "pip install daytona-sdk && daytona create --language python",
   "高速弹性拉起适合高频代码评测；长驻容器注意设 auto-stop 防空跑扣费",
   "https://www.daytona.io/"),

  new AsbCatalogSpec(
   "daytona-selfhost",
   "Daytona Self-Host (Docker 开源 $0)",
   "Daytona OSS",
   AsbCatCodeSandbox,
   true, true, true, 0m, 0m, 0m,
   "Apache-2.0 开源 $0 · Docker 私有化无限沙箱时长",
   AsbUnitHour, 0m, 200,
   "vps_2c4g", "daytona",
   new string[0],
   new string[] { "daytona.io" },
   "docker run -d --name daytona-runner -v /var/run/docker.sock:/var/run/docker.sock daytonaio/daytona:latest",
   "暴露 Docker Socket 需配防火墙与网络隔离，生产建议配合 gVisor/Kata 加强隔离",
   "https://github.com/daytonaio/daytona"),

  new AsbCatalogSpec(
   "modal-sandboxes",
   "Modal Sandboxes ($30/月免费额)",
   "Modal",
   AsbCatCodeSandbox,
   false, true, true, 375m, 0m, 30m,
   "Starter 每月刷新 $30 免费额（CPU 沙箱约 375h/月）",
   AsbUnitHour, 0.08m, 450,
   "", "",
   new string[0],
   new string[] { "modal.com" },
   "pip install modal && modal run -c \"import modal; sb = modal.Sandbox.create('python', '-c', 'print(1)')\"",
   "月刷新 $30 额度覆盖个人高频 Agent 执行；挂 GPU 沙箱时会显著加速消耗额度",
   "https://modal.com/pricing"),

  new AsbCatalogSpec(
   "vercel-sandbox",
   "Vercel Sandbox (microVM)",
   "Vercel",
   AsbCatCodeSandbox,
   false, true, true, 5m, 0m, 0m,
   "Hobby 含基础 microVM 活跃 CPU 时长（约 5h/月）",
   AsbUnitHour, 0.13m, 350,
   "", "",
   new string[] { "vercel" },
   new string[] { "vercel.com" },
   "npm i @vercel/sandbox && npx vercel sandbox ls",
   "深度集成 Next.js / AI SDK；单次会话存在时长上限且 Pro 账单含带宽与请求叠加费",
   "https://vercel.com/docs/vercel-sandbox"),

  new AsbCatalogSpec(
   "cloudflare-sandboxes",
   "Cloudflare Sandboxes / Containers",
   "Cloudflare",
   AsbCatCodeSandbox,
   false, true, true, 10m, 0m, 0m,
   "Workers 含边缘容器起步免费额（约 10h/月）· 零出站费",
   AsbUnitHour, 0.07m, 300,
   "", "",
   new string[] { "cloudflare" },
   new string[] { "cloudflare.com" },
   "npm i @cloudflare/sandbox && npx wrangler deploy",
   "依托全球边缘节点就近执行，正式生产需开通 Workers Paid ($5/月) 起步套餐",
   "https://developers.cloudflare.com/containers/"),

  new AsbCatalogSpec(
   "piston-selfhost",
   "Piston Self-Host (多语言沙箱 开源 $0)",
   "EngineerMan OSS",
   AsbCatCodeSandbox,
   true, false, true, 0m, 0m, 0m,
   "MIT 开源 $0 · 内置 70+ 编程语言隔离执行引擎",
   AsbUnitHour, 0m, 80,
   "vps_1c2g", "",
   new string[0],
   new string[] { "github.com" },
   "docker run -d --name piston --privileged -p 2000:2000 ghcr.io/engineer-man/piston",
   "主打纯代码片段评测（不支持持久文件系统与网络）；需 --privileged 启用 isolate",
   "https://github.com/engineer-man/piston"),

  // ===== 2. agent_browser (6) =====
  new AsbCatalogSpec(
   "steel-cloud",
   "Steel.dev Cloud AI Browser",
   "Steel.dev",
   AsbCatAgentBrowser,
   false, true, true, 100m, 0m, 0m,
   "Hobby 每月免费 100 小时浏览器会话 · 内置反检测与 CDP",
   AsbUnitHour, 0.10m, 500,
   "", "steel",
   new string[0],
   new string[] { "steel.dev" },
   "npm i steel-sdk && npx @steel-dev/mcp-server",
   "免费层 100h/月对个人 Agent 极为充裕；住宅代理流量与验证码解码按量另算",
   "https://steel.dev/pricing"),

  new AsbCatalogSpec(
   "steel-selfhost",
   "Steel.dev Self-Host (Docker 开源 $0)",
   "Steel.dev OSS",
   AsbCatAgentBrowser,
   true, true, true, 0m, 0m, 0m,
   "Apache-2.0 开源 $0 · 自建无限浏览器会话与 CDP/Playwright",
   AsbUnitHour, 0m, 650,
   "vps_2c4g", "steel",
   new string[0],
   new string[] { "steel.dev" },
   "docker run -d --name steel-browser -p 3000:3000 -p 9223:9223 ghcr.io/steel-dev/steel-browser:latest",
   "每并发 Chromium 实例约占 500MB–1GB 内存，2C/4G VPS 建议限制 2–3 并发防 OOM",
   "https://github.com/steel-dev/steel-browser"),

  new AsbCatalogSpec(
   "browserbase-agent",
   "Browserbase Agent Browser",
   "Browserbase",
   AsbCatAgentBrowser,
   false, true, true, 1m, 0m, 0m,
   "Free 每月 1 小时浏览器会话 · Stagehand / MCP 原生支持",
   AsbUnitHour, 0.12m, 450,
   "", "",
   new string[0],
   new string[] { "browserbase.com" },
   "npm i @browserbasehq/sdk @browserbasehq/stagehand",
   "Free 层仅 1 并发与 1h/月仅够连通测试，生产套餐 $20/月起且代理流量按 GB 另计",
   "https://www.browserbase.com/pricing"),

  new AsbCatalogSpec(
   "scrapybara-desktop",
   "Scrapybara (Ubuntu Computer-Use 桌面)",
   "Scrapybara",
   AsbCatAgentBrowser,
   false, true, true, 10m, 0m, 5m,
   "免费起步含约 10h Ubuntu 桌面 / 浏览器实例 · 适配 Computer-Use",
   AsbUnitHour, 0.18m, 900,
   "", "",
   new string[0],
   new string[] { "scrapybara.com" },
   "pip install scrapybara && python -c \"from scrapybara import Scrapybara\"",
   "提供完整桌面 GUI 操控（支持 Claude Computer Use / CUA），单价高于纯无头浏览器",
   "https://scrapybara.com/pricing"),

  new AsbCatalogSpec(
   "hyperbrowser-ai",
   "Hyperbrowser AI",
   "Hyperbrowser",
   AsbCatAgentBrowser,
   false, true, true, 15m, 0m, 0m,
   "Free 每月约 15h（1,000 Credits）· 内置抓取与反爬代理",
   AsbUnitHour, 0.10m, 550,
   "", "",
   new string[0],
   new string[] { "hyperbrowser.ai" },
   "npm i @hyperbrowser/sdk && npx hyperbrowser-mcp",
   "高频启用 Stealth 隐身与住宅代理会按倍率扣减 Credits，建议按需开启代理开关",
   "https://www.hyperbrowser.ai/pricing"),

  new AsbCatalogSpec(
   "cloudflare-browser-rendering",
   "Cloudflare Browser Rendering",
   "Cloudflare",
   AsbCatAgentBrowser,
   false, true, true, 5m, 0m, 0m,
   "免费层每日 10 分钟（约 5h/月）· Workers 原生 Puppeteer/Playwright",
   AsbUnitHour, 0.09m, 400,
   "", "",
   new string[] { "cloudflare" },
   new string[] { "cloudflare.com" },
   "npm i @cloudflare/playwright && npx wrangler dev",
   "免费额度按日重置且限低并发，适合轻量截图与网页 Markdown 抽取；重反爬站点易受限",
   "https://developers.cloudflare.com/browser-rendering/pricing/"),

  // ===== 3. tool_auth_eval (7) =====
  new AsbCatalogSpec(
   "composio-tools",
   "Composio (250+ Agent OAuth 工具桥)",
   "Composio",
   AsbCatToolAuthEval,
   false, true, true, 0m, 20m, 0m,
   "Free 每月 20K 工具调用 · 一站托管 250+ SaaS OAuth 授权",
   AsbUnit10kCalls, 2.50m, 120,
   "", "composio",
   new string[0],
   new string[] { "composio.dev" },
   "pip install composio-core && composio login",
   "免自建 OAuth 回调与 Token 刷新；高并发付费层按活跃连接实体与调用量双维计费",
   "https://composio.dev/pricing"),

  new AsbCatalogSpec(
   "arcade-dev",
   "Arcade.dev (Agent 工具鉴权网关)",
   "Arcade.dev",
   AsbCatToolAuthEval,
   false, true, true, 0m, 10m, 0m,
   "Hobby 每月免费 10K 工具调用 · 细粒度 OAuth 权限隔离",
   AsbUnit10kCalls, 3.00m, 110,
   "", "",
   new string[0],
   new string[] { "arcade.dev" },
   "pip install arcadepy && arcade login",
   "强项在多用户场景下的即时 OAuth 授权弹窗与最小权限 Scope，免费层限集成数",
   "https://www.arcade.dev/pricing"),

  new AsbCatalogSpec(
   "arize-phoenix",
   "Arize Phoenix (开源 Tracing & Eval $0)",
   "Arize AI OSS",
   AsbCatToolAuthEval,
   true, false, true, 0m, 0m, 0m,
   "ELv2 开源 $0 · 本地/自建无限 OpenTelemetry Trace 与 Eval",
   AsbUnit10kCalls, 0m, 150,
   "vps_1c2g", "phoenix",
   new string[0],
   new string[] { "arize.com" },
   "pip install arize-phoenix && phoenix serve",
   "完全免云端按条计费；海量 Trace 长期留存建议挂 PostgreSQL 并设定期清理策略",
   "https://github.com/Arize-ai/phoenix"),

  new AsbCatalogSpec(
   "promptfoo-oss",
   "Promptfoo (开源红队与评测 CLI $0)",
   "Promptfoo OSS",
   AsbCatToolAuthEval,
   true, true, true, 0m, 0m, 0m,
   "MIT 开源 $0 · 本地/CI 无限自动化评测与提示词红队扫描",
   AsbUnit10kCalls, 0m, 60,
   "vps_1c2g", "",
   new string[0],
   new string[] { "promptfoo.dev" },
   "npx promptfoo@latest init && npx promptfoo@latest eval",
   "框架本身零费用，实际开销仅为被测/裁判 LLM API Token 费；CI 跑大矩阵建议开缓存",
   "https://github.com/promptfoo/promptfoo"),

  new AsbCatalogSpec(
   "langsmith-eval",
   "LangSmith (10K traces/月免费)",
   "LangChain",
   AsbCatToolAuthEval,
   false, true, true, 0m, 10m, 0m,
   "Developer 免费层含 10K traces/月（基础留存）· 原生 LangGraph 调试",
   AsbUnit10kCalls, 5.00m, 95,
   "", "",
   new string[0],
   new string[] { "langchain.com", "smith.langchain.com" },
   "pip install langsmith && export LANGSMITH_TRACING=true",
   "超额 Trace 与延长数据留存单价偏高（$0.50/1K 起），高频线上循环 Agent 建议采样上报",
   "https://www.langchain.com/pricing"),

  new AsbCatalogSpec(
   "braintrust-eval",
   "Braintrust (Agent Eval 免费层)",
   "Braintrust",
   AsbCatToolAuthEval,
   false, true, true, 0m, 10m, 0m,
   "Free 免费层含 10K 评测 Trace / 1M Spans · CI 回归对比与 Prompt Playground",
   AsbUnit10kCalls, 4.00m, 100,
   "", "",
   new string[0],
   new string[] { "braintrust.dev" },
   "npm i braintrust autoevals && npx braintrust eval",
   "免费层适合中小团队做版本回归对比，升级 Pro 起步价较高（$249/月），注意配额告警",
   "https://www.braintrust.dev/pricing"),

  new AsbCatalogSpec(
   "inspect-ai-oss",
   "UK AISI Inspect AI (开源 Agent 评测 $0)",
   "UK AISI OSS",
   AsbCatToolAuthEval,
   true, true, true, 0m, 0m, 0m,
   "MIT 开源 $0 · 内置 Docker 沙箱与多模型 Agent 基准评测框架",
   AsbUnit10kCalls, 0m, 90,
   "vps_1c2g", "",
   new string[0],
   new string[] { "inspect.aisi.org.uk" },
   "pip install inspect-ai && inspect eval inspect_evals/swe_bench_verified",
   "评测框架完全开源免费，跑 SWE/CTF 沙箱任务需本机或 VPS 具备 Docker 环境与模型 Key",
   "https://inspect.aisi.org.uk/")
 };

 static decimal AsbRoundClean(decimal value, int decimals) {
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

 static string AsbCleanText(string raw, int maxLen) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  string s;
  try {
   s = asbControlCharRegex.Replace(raw, " ").Trim();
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

 static bool AsbTryParseDecimal(object raw, out decimal value) {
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

 static int AsbParseInt(object raw, int fallback) {
  if (raw == null) return fallback;
  if (raw is int) return (int)raw;
  if (raw is long) {
   long lv = (long)raw;
   if (lv >= int.MinValue && lv <= int.MaxValue) return (int)lv;
   return fallback;
  }
  decimal dv;
  if (AsbTryParseDecimal(raw, out dv)) {
   decimal r = Math.Round(dv, 0, MidpointRounding.AwayFromZero);
   if (r >= int.MinValue && r <= int.MaxValue) return (int)r;
  }
  return fallback;
 }

 static bool AsbParseBool(object raw) {
  if (raw == null) return false;
  if (raw is bool) return (bool)raw;
  string s = Convert.ToString(raw, CultureInfo.InvariantCulture);
  if (string.IsNullOrWhiteSpace(s)) return false;
  s = s.Trim();
  return string.Equals(s, "true", StringComparison.OrdinalIgnoreCase) || s == "1";
 }

 static string AsbGetDictString(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return "";
  return Convert.ToString(obj, CultureInfo.InvariantCulture) ?? "";
 }

 static string AsbSanitizeHttpsUrl(string rawUrl) {
  if (string.IsNullOrWhiteSpace(rawUrl)) return "";
  Uri parsed;
  if (Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out parsed) && IsSafeHttpsUri(parsed)) {
   return parsed.AbsoluteUri;
  }
  return "";
 }

 static string AsbNormalizeIsoTimestamp(string raw) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  DateTimeOffset dt;
  if (DateTimeOffset.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt)) {
   return dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  }
  return AsbCleanText(raw, 24);
 }

 static bool AsbTryReadUsdCnyFromFxFile(string path, out decimal rate) {
  rate = 0m;
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
  try {
   string raw = ReadTextReadOnlyShared(path);
   if (!IsLikelyValidJson(raw)) return false;
   var root = Codec().DeserializeObject(raw) as Dictionary<string, object>;
   if (root == null) return false;

   object topObj;
   decimal parsed;
   if (root.TryGetValue("usd_cny", out topObj) && AsbTryParseDecimal(topObj, out parsed)) {
    if (parsed >= AsbMinUsdCny && parsed <= AsbMaxUsdCny) {
     rate = AsbRoundClean(parsed, 4);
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
      if (!string.Equals(AsbGetDictString(cur, "code").Trim(), "USD", StringComparison.OrdinalIgnoreCase)) continue;
      object cnyObj;
      if (cur.TryGetValue("cny_per_unit", out cnyObj) && AsbTryParseDecimal(cnyObj, out parsed)) {
       if (parsed >= AsbMinUsdCny && parsed <= AsbMaxUsdCny) {
        rate = AsbRoundClean(parsed, 4);
        return true;
       }
      }
      object upcObj;
      decimal upc;
      if (cur.TryGetValue("units_per_cny", out upcObj) && AsbTryParseDecimal(upcObj, out upc) && upc > 0.05m) {
       decimal inv = 1m / upc;
       if (inv >= AsbMinUsdCny && inv <= AsbMaxUsdCny) {
        rate = AsbRoundClean(inv, 4);
        return true;
       }
      }
     }
    }
   }
  } catch (Exception) { }
  return false;
 }

 static bool AsbTryReadUsdCnyFromHead(string path, out decimal rate) {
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
    var m = asbUsdCnyHeadRegex.Match(head);
    decimal parsed;
    if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)) {
     if (parsed >= AsbMinUsdCny && parsed <= AsbMaxUsdCny) {
      rate = AsbRoundClean(parsed, 4);
      return true;
     }
    }
   } catch (RegexMatchTimeoutException) { }
  } catch (Exception) { }
  return false;
 }

 internal static decimal ReadAgentSandboxUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return AsbFallbackUsdCny;
  decimal rate;
  if (AsbTryReadUsdCnyFromFxFile(Path.Combine(cacheDir, "live-fx-payment.json"), out rate)) {
   return rate;
  }
  if (AsbTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-sms-prices.json"), out rate)) {
   return rate;
  }
  if (AsbTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-model-radar.json"), out rate)) {
   return rate;
  }
  return AsbFallbackUsdCny;
 }

 static string AsbNormalizeStatusLevel(string rawLevel) {
  if (string.IsNullOrWhiteSpace(rawLevel)) return AsbStatusNa;
  string s = rawLevel.Trim().ToLowerInvariant();
  if (s == AsbStatusOk || s == "none" || s == "operational") return AsbStatusOk;
  if (s == AsbStatusWarn || s == "minor" || s == "degraded" || s == "degraded_performance" || s == "partial_outage") return AsbStatusWarn;
  if (s == AsbStatusErr || s == "error" || s == "major" || s == "critical" || s == "major_outage" || s == "outage") return AsbStatusErr;
  return AsbStatusNa;
 }

 static int AsbStatusSeverityRank(string level) {
  if (level == AsbStatusErr) return 3;
  if (level == AsbStatusWarn) return 2;
  if (level == AsbStatusOk) return 1;
  return 0;
 }

 internal static Dictionary<string, string> ParseAgentSandboxApiStatusMap(string apiStatusJson) {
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
    string id = AsbGetDictString(pDict, "id").Trim();
    if (string.IsNullOrEmpty(id)) continue;
    string level = AsbNormalizeStatusLevel(AsbGetDictString(pDict, "level"));
    if (level == AsbStatusNa) {
     level = AsbNormalizeStatusLevel(AsbGetDictString(pDict, "indicator"));
    }
    if (level == AsbStatusNa) continue;
    string existing;
    if (!map.TryGetValue(id, out existing) || AsbStatusSeverityRank(level) > AsbStatusSeverityRank(existing)) {
     map[id] = level;
    }
   }
  } catch (Exception) {
   map.Clear();
  }
  return map;
 }

 static string AsbResolveStatusLevel(AsbCatalogSpec spec, Dictionary<string, string> statusMap) {
  if (spec == null || spec.StatusKeys == null || spec.StatusKeys.Length == 0 || statusMap == null || statusMap.Count == 0) {
   return AsbStatusNa;
  }
  string best = AsbStatusNa;
  int bestRank = 0;
  for (int i = 0; i < spec.StatusKeys.Length; i++) {
   string key = spec.StatusKeys[i];
   if (string.IsNullOrEmpty(key)) continue;
   string level;
   if (statusMap.TryGetValue(key, out level)) {
    int rank = AsbStatusSeverityRank(level);
    if (rank > bestRank) {
     bestRank = rank;
     best = level;
    }
   }
  }
  return best;
 }

 static void AsbParseVpsMatches(string vpsRaw, out AsbVpsMatch best1c2g, out AsbVpsMatch best2c4g) {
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
    if (!row.TryGetValue("price_usd_month", out pObj) || !AsbTryParseDecimal(pObj, out priceUsd) || priceUsd <= 0m || priceUsd > 5000m) continue;
    if (!row.TryGetValue("ram_gb", out ramObj) || !AsbTryParseDecimal(ramObj, out ramGb) || ramGb <= 0m) continue;
    int vcpu = row.ContainsKey("vcpu") ? AsbParseInt(row["vcpu"], 0) : 0;
    if (vcpu <= 0) continue;
    string provider = AsbCleanText(AsbGetDictString(row, "provider"), 32);
    string plan = AsbCleanText(AsbGetDictString(row, "plan"), 36);
    if (string.IsNullOrEmpty(provider)) continue;

    var cand = new AsbVpsMatch {
     Provider = provider,
     Plan = plan,
     PriceUsdMo = AsbRoundClean(priceUsd, 2),
     Vcpu = vcpu,
     RamGb = AsbRoundClean(ramGb, 2)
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

 static void AsbAddNormalizedHost(HashSet<string> hosts, string rawUrl) {
  if (hosts == null || string.IsNullOrWhiteSpace(rawUrl)) return;
  Uri u;
  if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out u)) return;
  string h = (u.Host ?? "").ToLowerInvariant();
  if (h.StartsWith("www.", StringComparison.Ordinal)) h = h.Substring(4);
  if (h.Length > 0) hosts.Add(h);
 }

 static void AsbCollectUrlsFromObject(object obj, HashSet<string> hosts, int depth) {
  if (obj == null || depth > 4) return;
  string s = obj as string;
  if (s != null) {
   if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) {
    AsbAddNormalizedHost(hosts, s);
   }
   return;
  }
  var dict = obj as Dictionary<string, object>;
  if (dict != null) {
   foreach (var kv in dict) {
    AsbCollectUrlsFromObject(kv.Value, hosts, depth + 1);
   }
   return;
  }
  var list = obj as IList;
  if (list != null) {
   for (int i = 0; i < list.Count; i++) {
    AsbCollectUrlsFromObject(list[i], hosts, depth + 1);
   }
  }
 }

 static HashSet<string> AsbReadLocalFreeForDevHosts(string cacheDir) {
  var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  if (string.IsNullOrEmpty(cacheDir) || !Directory.Exists(cacheDir)) return hosts;

  try {
   string[] candidateFiles = Directory.GetFiles(cacheDir, "*free*dev*.json");
   for (int f = 0; f < candidateFiles.Length; f++) {
    string raw = ReadAgentSandboxOptionalFile(candidateFiles[f]);
    if (string.IsNullOrEmpty(raw)) continue;
    object parsed = Codec().DeserializeObject(raw);
    AsbCollectUrlsFromObject(parsed, hosts, 0);
   }
  } catch (Exception) { }

  try {
   string ciRaw = ReadAgentSandboxOptionalFile(Path.Combine(cacheDir, "live-cloud-infra.json"));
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
       if (row.TryGetValue("ffd_verified", out fvObj) && AsbParseBool(fvObj)) {
        AsbAddNormalizedHost(hosts, AsbGetDictString(row, "url"));
       }
      }
     }
    }
   }
  } catch (Exception) { }

  try {
   string benRaw = ReadAgentSandboxOptionalFile(Path.Combine(cacheDir, "benefits-v3.json"));
   if (!string.IsNullOrEmpty(benRaw)) {
    var list = Codec().DeserializeObject(benRaw) as IList;
    if (list != null) {
     for (int i = 0; i < list.Count; i++) {
      var row = list[i] as Dictionary<string, object>;
      if (row == null) continue;
      string site = AsbGetDictString(row, "site");
      if (site.IndexOf("Free for Dev", StringComparison.OrdinalIgnoreCase) >= 0
       || site.IndexOf("free-for-dev", StringComparison.OrdinalIgnoreCase) >= 0) {
       AsbAddNormalizedHost(hosts, AsbGetDictString(row, "url"));
      }
     }
    }
   }
  } catch (Exception) { }

  return hosts;
 }

 static bool AsbMatchesFfdHosts(AsbCatalogSpec spec, HashSet<string> ffdHosts) {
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

 static bool AsbIsRollingTag(string tag) {
  if (string.IsNullOrWhiteSpace(tag)) return true;
  try {
   return asbRollingTagRegex.IsMatch(tag.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static string AsbNormalizeReleaseTag(string rawTag) {
  string cleaned = AsbCleanText(rawTag, 36);
  if (string.IsNullOrEmpty(cleaned)) return "";
  try {
   var m = asbSemverExtractRegex.Match(cleaned);
   if (m.Success) {
    return "v" + m.Groups[1].Value;
   }
  } catch (RegexMatchTimeoutException) { }
  return cleaned;
 }

 static string AsbExtractReleaseVersion(string releaseUrl, string entryId, string entryTitle) {
  if (!string.IsNullOrEmpty(releaseUrl)) {
   try {
    var m = asbReleaseTagUrlRegex.Match(releaseUrl);
    if (m.Success) {
     string rawTag = m.Groups[1].Value;
     try { rawTag = Uri.UnescapeDataString(rawTag); } catch (Exception) { }
     string norm = AsbNormalizeReleaseTag(rawTag);
     if (!string.IsNullOrEmpty(norm)) return norm;
    }
   } catch (RegexMatchTimeoutException) { }
  }
  if (!string.IsNullOrEmpty(entryId)) {
   try {
    var m = asbAtomIdTagRegex.Match(entryId);
    if (m.Success) {
     string norm = AsbNormalizeReleaseTag(m.Groups[1].Value);
     if (!string.IsNullOrEmpty(norm)) return norm;
    }
   } catch (RegexMatchTimeoutException) { }
  }
  return AsbNormalizeReleaseTag(entryTitle);
 }

 internal static AsbReleaseInfo ParseAgentSandboxReleaseAtom(string xmlRaw, string fallbackRepo) {
  var result = new AsbReleaseInfo { Ok = false, Version = "", ReleasedAt = "", ReleaseUrl = "" };
  if (string.IsNullOrWhiteSpace(xmlRaw)) return result;

  try {
   var settings = new XmlReaderSettings {
    DtdProcessing = DtdProcessing.Prohibit,
    XmlResolver = null,
    MaxCharactersInDocument = 8000000,
    IgnoreComments = true,
    IgnoreWhitespace = true
   };

   AsbReleaseInfo firstCandidate = null;
   AsbReleaseInfo preferredCandidate = null;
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

      string safeLink = AsbSanitizeHttpsUrl(linkHref);
      if (string.IsNullOrEmpty(safeLink) && !string.IsNullOrEmpty(fallbackRepo)) {
       safeLink = AsbSanitizeHttpsUrl("https://github.com/" + fallbackRepo + "/releases");
      }
      string version = AsbExtractReleaseVersion(safeLink, entryId, title);
      string normDate = AsbNormalizeIsoTimestamp(updated);

      if (!string.IsNullOrEmpty(version)) {
       var cand = new AsbReleaseInfo {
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
       if (preferredCandidate == null && !AsbIsRollingTag(version) && !isPrerelease) {
        preferredCandidate = cand;
        break;
       }
      }
      if (entriesSeen >= 10) break;
     }
    }
   }

   if (preferredCandidate != null) return preferredCandidate;
   if (firstCandidate != null) return firstCandidate;
  } catch (Exception) { }

  return result;
 }

 static Dictionary<string, AsbPriorItem> ParseExistingAgentSandboxCache(string existingRaw) {
  var map = new Dictionary<string, AsbPriorItem>(32, StringComparer.OrdinalIgnoreCase);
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
    string id = AsbCleanText(AsbGetDictString(row, "id"), 48);
    if (string.IsNullOrEmpty(id)) continue;
    object fvObj;
    bool ffd = row.TryGetValue("ffd_verified", out fvObj) && AsbParseBool(fvObj);
    map[id] = new AsbPriorItem {
     LatestVersion = AsbCleanText(AsbGetDictString(row, "latest_version"), 36),
     ReleasedAt = AsbNormalizeIsoTimestamp(AsbGetDictString(row, "released_at")),
     FfdVerified = ffd
    };
   }
  } catch (Exception) {
   map.Clear();
  }
  return map;
 }

 internal static string BuildAgentSandboxRadarJson(
  Dictionary<string, AsbReleaseInfo> liveAtoms,
  string apiStatusRaw,
  string vpsPricesRaw,
  HashSet<string> ffdHosts,
  string existingCacheRaw,
  decimal usdCny) {
  var priorMap = ParseExistingAgentSandboxCache(existingCacheRaw);
  var statusMap = ParseAgentSandboxApiStatusMap(apiStatusRaw);

  decimal safeFx = (usdCny >= AsbMinUsdCny && usdCny <= AsbMaxUsdCny)
   ? AsbRoundClean(usdCny, 4)
   : AsbFallbackUsdCny;

  AsbReleaseInfo e2bRel = null;
  AsbReleaseInfo daytonaRel = null;
  AsbReleaseInfo steelRel = null;
  AsbReleaseInfo phoenixRel = null;
  AsbReleaseInfo composioRel = null;
  if (liveAtoms != null) {
   liveAtoms.TryGetValue("e2b", out e2bRel);
   liveAtoms.TryGetValue("daytona", out daytonaRel);
   liveAtoms.TryGetValue("steel", out steelRel);
   liveAtoms.TryGetValue("phoenix", out phoenixRel);
   liveAtoms.TryGetValue("composio", out composioRel);
  }

  bool okE2b = e2bRel != null && e2bRel.Ok;
  bool okDaytona = daytonaRel != null && daytonaRel.Ok;
  bool okSteel = steelRel != null && steelRel.Ok;
  bool okPhoenix = phoenixRel != null && phoenixRel.Ok;
  bool okComposio = composioRel != null && composioRel.Ok;

  int liveSourcesOk = (okE2b ? 1 : 0) + (okDaytona ? 1 : 0) + (okSteel ? 1 : 0) + (okPhoenix ? 1 : 0) + (okComposio ? 1 : 0);

  // If all 5 remote Atom feeds fail and a valid prior cache exists, return null to preserve prior cache.
  if (liveSourcesOk == 0 && priorMap.Count > 0) {
   return null;
  }

  AsbVpsMatch vps1c2g;
  AsbVpsMatch vps2c4g;
  AsbParseVpsMatches(vpsPricesRaw, out vps1c2g, out vps2c4g);

  decimal vps1c2gCny = vps1c2g != null ? AsbRoundClean(vps1c2g.PriceUsdMo * safeFx, 2) : AsbRoundClean(3.0m * safeFx, 2);
  string vps1c2gLabel = vps1c2g != null
   ? (vps1c2g.Provider + " " + vps1c2g.Plan + " (" + vps1c2g.Vcpu.ToString(CultureInfo.InvariantCulture) + "C/" + vps1c2g.RamGb.ToString("0.#", CultureInfo.InvariantCulture) + "G)")
   : "1C 2G 入门 VPS 基准";

  decimal vps2c4gCny = vps2c4g != null ? AsbRoundClean(vps2c4g.PriceUsdMo * safeFx, 2) : AsbRoundClean(4.5m * safeFx, 2);
  string vps2c4gLabel = vps2c4g != null
   ? (vps2c4g.Provider + " " + vps2c4g.Plan + " (" + vps2c4g.Vcpu.ToString(CultureInfo.InvariantCulture) + "C/" + vps2c4g.RamGb.ToString("0.#", CultureInfo.InvariantCulture) + "G)")
   : "2C 4G VPS 基准";

  string nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  var items = new List<AsbPlatformItem>(asbCatalog.Length);

  int catSandbox = 0, catBrowser = 0, catToolEval = 0;
  int liveVerifiedItems = 0, freeTierCount = 0, selfHostCount = 0, mcpReadyCount = 0;

  for (int i = 0; i < asbCatalog.Length; i++) {
   var spec = asbCatalog[i];
   string safeUrl = AsbSanitizeHttpsUrl(spec.Url);
   if (string.IsNullOrEmpty(safeUrl)) continue;

   AsbPriorItem prior = null;
   priorMap.TryGetValue(spec.Id, out prior);

   string latestVersion = "";
   string releasedAt = "";
   bool liveVerified = false;

   if (!string.IsNullOrEmpty(spec.AtomKey)) {
    AsbReleaseInfo rel = null;
    if (liveAtoms != null) liveAtoms.TryGetValue(spec.AtomKey, out rel);
    if (rel != null && rel.Ok) {
     latestVersion = AsbCleanText(rel.Version, 36);
     releasedAt = AsbNormalizeIsoTimestamp(rel.ReleasedAt);
     liveVerified = true;
    } else if (prior != null) {
     latestVersion = AsbCleanText(prior.LatestVersion, 36);
     releasedAt = AsbNormalizeIsoTimestamp(prior.ReleasedAt);
    }
   }

   decimal selfHostVpsCny = 0m;
   if (string.Equals(spec.SelfHostTier, "vps_1c2g", StringComparison.Ordinal)) {
    selfHostVpsCny = vps1c2gCny;
   } else if (string.Equals(spec.SelfHostTier, "vps_2c4g", StringComparison.Ordinal)) {
    selfHostVpsCny = vps2c4gCny;
   }

   decimal cleanUsd = AsbRoundClean(spec.UsdPerUnit, 4);
   decimal cleanCny = cleanUsd > 0m ? AsbRoundClean(cleanUsd * safeFx, 2) : 0m;

   bool ffdVerified = AsbMatchesFfdHosts(spec, ffdHosts);
   if (!ffdVerified && (ffdHosts == null || ffdHosts.Count == 0) && prior != null) {
    ffdVerified = prior.FfdVerified;
   }

   string statusLevel = AsbResolveStatusLevel(spec, statusMap);

   if (string.Equals(spec.Category, AsbCatCodeSandbox, StringComparison.Ordinal)) catSandbox++;
   else if (string.Equals(spec.Category, AsbCatAgentBrowser, StringComparison.Ordinal)) catBrowser++;
   else if (string.Equals(spec.Category, AsbCatToolAuthEval, StringComparison.Ordinal)) catToolEval++;

   if (liveVerified) liveVerifiedItems++;
   if (spec.HasFreeTier) freeTierCount++;
   if (spec.IsSelfHost) selfHostCount++;
   if (spec.McpReady) mcpReadyCount++;

   items.Add(new AsbPlatformItem {
    id = spec.Id,
    name = spec.Name,
    vendor = spec.Vendor,
    category = spec.Category,
    is_selfhost = spec.IsSelfHost,
    mcp_ready = spec.McpReady,
    has_free_tier = spec.HasFreeTier,
    free_monthly_hours = AsbRoundClean(spec.FreeMonthlyHours, 2),
    free_monthly_calls_k = AsbRoundClean(spec.FreeMonthlyCallsK, 2),
    free_credit_usd = AsbRoundClean(spec.FreeCreditUsd, 2),
    free_quota_note = AsbCleanText(spec.FreeQuotaNote, 56),
    unit_type = spec.UnitType,
    usd_per_unit = cleanUsd,
    cny_per_unit = cleanCny,
    boot_latency_ms = spec.BootLatencyMs,
    status_level = statusLevel,
    selfhost_vps_cny_mo = selfHostVpsCny,
    latest_version = latestVersion,
    released_at = releasedAt,
    ffd_verified = ffdVerified,
    live_verified = liveVerified,
    quick_cmd = AsbCleanText(spec.QuickCmd, 140),
    pitfall_note = AsbCleanText(spec.PitfallNote, 70),
    url = safeUrl
   });
  }

  var payload = new AsbRadarPayload {
   updated_at = nowIso,
   usd_cny = safeFx,
   sources = new AsbSources {
    e2b_atom = new AsbSourceStatus { ok = okE2b, detail = okE2b ? e2bRel.Version : "" },
    daytona_atom = new AsbSourceStatus { ok = okDaytona, detail = okDaytona ? daytonaRel.Version : "" },
    steel_atom = new AsbSourceStatus { ok = okSteel, detail = okSteel ? steelRel.Version : "" },
    phoenix_atom = new AsbSourceStatus { ok = okPhoenix, detail = okPhoenix ? phoenixRel.Version : "" },
    composio_atom = new AsbSourceStatus { ok = okComposio, detail = okComposio ? composioRel.Version : "" }
   },
   selfhost_refs = new AsbSelfHostRefs {
    vps_1c2g_cny_mo = vps1c2gCny,
    vps_1c2g_label = AsbCleanText(vps1c2gLabel, 48),
    vps_2c4g_cny_mo = vps2c4gCny,
    vps_2c4g_label = AsbCleanText(vps2c4gLabel, 48)
   },
   summary = new AsbRadarSummary {
    total = items.Count,
    live_sources_ok = liveSourcesOk,
    live_sources_total = 5,
    live_verified_items = liveVerifiedItems,
    free_tier_count = freeTierCount,
    selfhost_count = selfHostCount,
    mcp_ready_count = mcpReadyCount,
    categories = new AsbCategoriesSummary {
     code_sandbox = catSandbox,
     agent_browser = catBrowser,
     tool_auth_eval = catToolEval
    }
   },
   items = items
  };

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  // Progressive trimmer to strictly enforce <= 26,624 bytes (UTF-8 no BOM)
  if (utf8NoBom.GetByteCount(serialized) > AsbMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = AsbCleanText(payload.items[i].pitfall_note, 44);
    payload.items[i].free_quota_note = AsbCleanText(payload.items[i].free_quota_note, 36);
    payload.items[i].quick_cmd = AsbCleanText(payload.items[i].quick_cmd, 96);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > AsbMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = AsbCleanText(payload.items[i].pitfall_note, 26);
    payload.items[i].free_quota_note = AsbCleanText(payload.items[i].free_quota_note, 24);
    payload.items[i].quick_cmd = AsbCleanText(payload.items[i].quick_cmd, 64);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > AsbMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = "";
    payload.items[i].free_quota_note = AsbCleanText(payload.items[i].free_quota_note, 20);
    payload.items[i].quick_cmd = AsbCleanText(payload.items[i].quick_cmd, 48);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > AsbMaxPayloadBytes) {
   return null;
  }

  return serialized;
 }

 static async Task<string> ReadAgentSandboxBoundedStringAsync(HttpResponseMessage resp, int maxBytes, CancellationToken ct) {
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

 static async Task<string> FetchAgentSandboxAtomAsync(HttpClient primary, HttpClient fallback, string url) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(AsbSourceTimeoutSeconds))) {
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
        attemptCts.CancelAfter(TimeSpan.FromSeconds(AsbPrimaryAttemptSeconds));
       }
       using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, "application/atom+xml,application/xml,text/xml;q=0.9,*/*;q=0.8", attemptCts.Token)) {
        if (!resp.IsSuccessStatusCode) {
         if (hasFallback) continue;
         return null;
        }
        return await ReadAgentSandboxBoundedStringAsync(resp, AsbMaxResponseBytes, attemptCts.Token);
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

 static string ReadAgentSandboxOptionalFile(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   string content = ReadTextReadOnlyShared(path);
   return IsLikelyValidJson(content) ? content : null;
  } catch (Exception) {
   return null;
  }
 }

 internal static async Task<string> BuildAgentSandboxRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  string apiStatusRaw = null;
  string vpsRaw = null;
  HashSet<string> ffdHosts = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = ReadAgentSandboxOptionalFile(Path.Combine(cacheDir, "live-agent-sandboxes.json"));
   apiStatusRaw = ReadAgentSandboxOptionalFile(Path.Combine(cacheDir, "live-api-status.json"));
   vpsRaw = ReadAgentSandboxOptionalFile(Path.Combine(cacheDir, "live-vps-prices.json"));
   ffdHosts = AsbReadLocalFreeForDevHosts(cacheDir);
  }
  decimal usdCny = ReadAgentSandboxUsdCny(cacheDir);

  var liveAtoms = new Dictionary<string, AsbReleaseInfo>(5, StringComparer.OrdinalIgnoreCase);
  var atomLock = new object();

  var atomEndpoints = new Tuple<string, string, string>[] {
   Tuple.Create("e2b", AsbE2bAtomUrl, "e2b-dev/E2B"),
   Tuple.Create("daytona", AsbDaytonaAtomUrl, "daytonaio/daytona"),
   Tuple.Create("steel", AsbSteelAtomUrl, "steel-dev/steel-browser"),
   Tuple.Create("phoenix", AsbPhoenixAtomUrl, "Arize-ai/phoenix"),
   Tuple.Create("composio", AsbComposioAtomUrl, "ComposioHQ/composio")
  };

  using (var gate = new SemaphoreSlim(AsbConcurrency, AsbConcurrency)) {
   var tasks = new List<Task>(atomEndpoints.Length);
   for (int i = 0; i < atomEndpoints.Length; i++) {
    var ep = atomEndpoints[i];
    tasks.Add(RunThrottledAsync(gate, async () => {
     string xmlRaw = await FetchAgentSandboxAtomAsync(primary, fallback, ep.Item2);
     if (string.IsNullOrWhiteSpace(xmlRaw)) return;
     var parsed = await Task.Run(() => ParseAgentSandboxReleaseAtom(xmlRaw, ep.Item3));
     if (parsed != null && parsed.Ok) {
      lock (atomLock) {
       liveAtoms[ep.Item1] = parsed;
      }
     }
    }));
   }
   await Task.WhenAll(tasks);
  }

  return await Task.Run(() => BuildAgentSandboxRadarJson(liveAtoms, apiStatusRaw, vpsRaw, ffdHosts, existingRaw, usdCny));
 }

 internal static void SaveAgentSandboxCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid agent-sandboxes radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > AsbMaxPayloadBytes) {
   throw new InvalidDataException("Agent-sandboxes radar cache exceeds 26624 byte limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  Directory.CreateDirectory(cacheDir);
  string livePath = Path.Combine(cacheDir, "live-agent-sandboxes.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncAgentSandboxRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-agent-sandboxes.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, AgentSandboxRadarTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["agent-sandboxes.jsonState"] = "ok";
    data["agent-sandboxes.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm");
   }
   return;
  }

  try {
   string payload = await BuildAgentSandboxRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > AsbMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["agent-sandboxes.jsonState"] = "error"; }
    }
    return;
   }
   SaveLiveCache("agent-sandboxes.json", payload);
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["agent-sandboxes.jsonState"] = "error"; }
   }
  }
 }
}
