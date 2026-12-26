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
 internal static readonly TimeSpan SearchDocRadarTtl = TimeSpan.FromMinutes(240);

 const int SearchDocMaxPayloadBytes = 26624;
 const int SearchDocConcurrency = 4;
 const int SearchDocSourceTimeoutSeconds = 12;
 const int SearchDocPrimaryAttemptSeconds = 7;
 const int SearchDocMaxResponseBytes = 6 * 1024 * 1024;

 const decimal SearchDocFallbackUsdCny = 7.25m;
 const decimal SearchDocMinUsdCny = 6.0m;
 const decimal SearchDocMaxUsdCny = 8.5m;
 const decimal SearchDocGpuBatchHoursMo = 10m;

 const string SdCatSearch = "search";
 const string SdCatScrape = "scrape";
 const string SdCatDocOcr = "doc_ocr";

 const string SdCrawl4AiAtomUrl = "https://github.com/unclecode/crawl4ai/releases.atom";
 const string SdFirecrawlAtomUrl = "https://github.com/mendableai/firecrawl/releases.atom";
 const string SdMinerUAtomUrl = "https://github.com/opendatalab/MinerU/releases.atom";
 const string SdMarkerAtomUrl = "https://github.com/VikParuchuri/marker/releases.atom";
 const string SdGenAiPricesUrl = "https://raw.githubusercontent.com/pydantic/genai-prices/main/prices/data.json";

 static readonly Regex sdUsdCnyHeadRegex = new Regex(
  @"""usd_cny""\s*:\s*([0-9]+(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex sdReleaseTagUrlRegex = new Regex(
  @"/releases/tag/([^/?#]+)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex sdAtomIdTagRegex = new Regex(
  @"Repository/\d+/(.+)$",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex sdRollingTagRegex = new Regex(
  @"^(?:nightly|latest|edge|dev|main|master|continuous|canary|snapshot)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex sdSemverExtractRegex = new Regex(
  @"v?(\d+\.\d+(?:\.\d+)?(?:[-+][0-9A-Za-z.-]+)?)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex sdControlCharRegex = new Regex(
  @"[\r\n\t\x00-\x1F\x7F]+",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 public sealed class SearchDocSourceStatus {
  public bool ok { get; set; }
  public string detail { get; set; }
 }

 public sealed class SearchDocSources {
  public SearchDocSourceStatus crawl4ai_atom { get; set; }
  public SearchDocSourceStatus firecrawl_atom { get; set; }
  public SearchDocSourceStatus mineru_atom { get; set; }
  public SearchDocSourceStatus marker_atom { get; set; }
  public SearchDocSourceStatus genai_prices { get; set; }
 }

 public sealed class SearchDocSelfHostRefs {
  public decimal vps_1c2g_cny_mo { get; set; }
  public string vps_1c2g_label { get; set; }
  public decimal vps_2c4g_cny_mo { get; set; }
  public string vps_2c4g_label { get; set; }
  public decimal gpu_24g_cny_hr { get; set; }
  public string gpu_24g_label { get; set; }
 }

 public sealed class SearchDocCategoriesSummary {
  public int search { get; set; }
  public int scrape { get; set; }
  public int doc_ocr { get; set; }
 }

 public sealed class SearchDocRadarSummary {
  public int total { get; set; }
  public int live_sources_ok { get; set; }
  public int live_sources_total { get; set; }
  public int live_verified_items { get; set; }
  public int free_tier_count { get; set; }
  public int selfhost_count { get; set; }
  public int cn_friendly_count { get; set; }
  public int mcp_ready_count { get; set; }
  public SearchDocCategoriesSummary categories { get; set; }
 }

 public sealed class SearchDocRadarItem {
  public string id { get; set; }
  public string name { get; set; }
  public string vendor { get; set; }
  public string category { get; set; }
  public bool is_selfhost { get; set; }
  public bool cn_friendly { get; set; }
  public bool mcp_ready { get; set; }
  public bool has_free_tier { get; set; }
  public int free_monthly_units { get; set; }
  public string free_quota_note { get; set; }
  public string unit_label { get; set; }
  public decimal price_1k_usd { get; set; }
  public decimal price_1k_cny { get; set; }
  public string latest_version { get; set; }
  public string released_at { get; set; }
  public decimal selfhost_cny_mo { get; set; }
  public string selfhost_note { get; set; }
  public bool ffd_verified { get; set; }
  public bool live_verified { get; set; }
  public string quick_cmd { get; set; }
  public string pitfall_note { get; set; }
  public string url { get; set; }
 }

 public sealed class SearchDocRadarPayload {
  public string updated_at { get; set; }
  public decimal usd_cny { get; set; }
  public SearchDocSources sources { get; set; }
  public SearchDocSelfHostRefs selfhost_refs { get; set; }
  public SearchDocRadarSummary summary { get; set; }
  public List<SearchDocRadarItem> items { get; set; }
 }

 internal sealed class SdReleaseInfo {
  public bool Ok;
  public string Version;
  public string ReleasedAt;
  public string ReleaseUrl;
 }

 internal sealed class SdGenAiExtraction {
  public bool Ok;
  public bool HasSonar;
  public decimal SonarReqKUsd;
  public decimal SonarInMtok;
  public decimal SonarOutMtok;
  public bool HasSonarPro;
  public decimal SonarProReqKUsd;
  public bool HasSonarDeep;
  public decimal SonarDeepInMtok;
  public decimal SonarDeepOutMtok;
  public bool HasMistralOcr;
  public decimal MistralOcrPrice1kUsd;
  public string Detail;
 }

 sealed class SdPriorItem {
  public string LatestVersion;
  public string ReleasedAt;
  public decimal Price1kUsd;
  public decimal Price1kCny;
  public bool FfdVerified;
 }

 sealed class SdVpsMatch {
  public string Provider;
  public string Plan;
  public decimal PriceUsdMo;
  public int Vcpu;
  public decimal RamGb;
 }

 sealed class SdGpuMatch {
  public string Gpu;
  public int VramGb;
  public decimal CnyHr;
  public string Provider;
 }

 sealed class SdServiceSpec {
  public string Id;
  public string Name;
  public string Vendor;
  public string Category;
  public bool IsSelfHost;
  public bool CnFriendly;
  public bool McpReady;
  public bool HasFreeTier;
  public int FreeMonthlyUnits;
  public string FreeQuotaNote;
  public string UnitLabel;
  public decimal BasePrice1k;
  public bool IsCnyBase;
  public string AtomKey;
  public string SelfHostTier;
  public string QuickCmd;
  public string PitfallNote;
  public string Url;
  public string[] FfdHosts;

  public SdServiceSpec(
   string id,
   string name,
   string vendor,
   string category,
   bool isSelfHost,
   bool cnFriendly,
   bool mcpReady,
   bool hasFreeTier,
   int freeMonthlyUnits,
   string freeQuotaNote,
   string unitLabel,
   decimal basePrice1k,
   bool isCnyBase,
   string atomKey,
   string selfHostTier,
   string quickCmd,
   string pitfallNote,
   string url,
   string[] ffdHosts) {
   Id = id;
   Name = name;
   Vendor = vendor;
   Category = category;
   IsSelfHost = isSelfHost;
   CnFriendly = cnFriendly;
   McpReady = mcpReady;
   HasFreeTier = hasFreeTier;
   FreeMonthlyUnits = freeMonthlyUnits;
   FreeQuotaNote = freeQuotaNote;
   UnitLabel = unitLabel;
   BasePrice1k = basePrice1k;
   IsCnyBase = isCnyBase;
   AtomKey = atomKey;
   SelfHostTier = selfHostTier;
   QuickCmd = quickCmd;
   PitfallNote = pitfallNote;
   Url = url;
   FfdHosts = ffdHosts;
  }
 }

 static readonly SdServiceSpec[] sdServiceCatalog = {
  // 1. search (8)
  new SdServiceSpec(
   "tavily-search",
   "Tavily AI Search",
   "Tavily",
   SdCatSearch,
   false, false, true, true, 1000,
   "每月 1,000 次免费 Credits（免绑卡）",
   "千次检索",
   8.0m, false, "", "",
   "npx -y tavily-mcp@latest",
   "basic 扣 1 credit，advanced 深度检索扣 2 credits；国内直连需代理",
   "https://tavily.com/pricing",
   new[] { "tavily.com" }),
  new SdServiceSpec(
   "exa-search",
   "Exa.ai Neural Search",
   "Exa",
   SdCatSearch,
   false, false, true, true, 1000,
   "注册赠 $10 体验金（折合月 1,000 次基础检索）",
   "千次检索",
   5.0m, false, "", "",
   "npx -y exa-mcp-server",
   "神经检索与全文抽取（contents）分开计费，取正文约额外 +$1/千页",
   "https://exa.ai/pricing",
   new[] { "exa.ai" }),
  new SdServiceSpec(
   "brave-search",
   "Brave Search API",
   "Brave",
   SdCatSearch,
   false, false, true, true, 2000,
   "Free 档每月 2,000 次免费检索（1 QPS）",
   "千次检索",
   5.0m, false, "", "",
   "npx -y @modelcontextprotocol/server-brave-search",
   "免费档限 1 QPS 且需绑国际卡验证；独立网页索引非 Google 套壳",
   "https://brave.com/search/api/",
   new[] { "brave.com" }),
  new SdServiceSpec(
   "serper-dev",
   "Serper.dev Google SERP",
   "Serper",
   SdCatSearch,
   false, false, true, true, 2500,
   "注册送 2,500 次免费 Google SERP 查询（免绑卡）",
   "千次检索",
   1.0m, false, "", "",
   "curl -s https://google.serper.dev/search -H \"X-API-KEY: <YOUR_API_KEY>\" -H \"Content-Type: application/json\" -d '{\"q\":\"AI\"}'",
   "Google SERP 结构化 JSON 延迟极低；仅含摘要，抓正文需配 Reader",
   "https://serper.dev/",
   new[] { "serper.dev" }),
  new SdServiceSpec(
   "perplexity-sonar",
   "Perplexity Sonar Search",
   "Perplexity",
   SdCatSearch,
   false, false, true, false, 0,
   "无常驻免费 API（Pro 会员每月含 $5 API 额度）",
   "千次检索",
   12.0m, false, "", "",
   "curl -s https://api.perplexity.ai/chat/completions -H \"Authorization: Bearer <YOUR_API_KEY>\" -H \"Content-Type: application/json\" -d '{\"model\":\"sonar\",\"messages\":[{\"role\":\"user\",\"content\":\"latest AI news\"}]}'",
   "检索请求费 + Token 费双计（sonar $12/千次、sonar-pro $14/千次）",
   "https://docs.perplexity.ai/getting-started/pricing",
   new[] { "perplexity.ai" }),
  new SdServiceSpec(
   "openai-web-search",
   "OpenAI Web Search Tool",
   "OpenAI",
   SdCatSearch,
   false, false, false, false, 0,
   "无免费额度，随 Responses API web_search 按次计费",
   "千次检索",
   10.0m, false, "", "",
   "curl -s https://api.openai.com/v1/responses -H \"Authorization: Bearer <YOUR_API_KEY>\" -H \"Content-Type: application/json\" -d '{\"model\":\"gpt-4o-mini\",\"tools\":[{\"type\":\"web_search_preview\"}],\"input\":\"AI news\"}'",
   "Responses API 检索工具费 $10/千次起，另计模型上下文与输出 Token 费",
   "https://openai.com/api/pricing/",
   new[] { "openai.com" }),
  new SdServiceSpec(
   "bocha-ai-search",
   "博查 Bocha AI 搜索 (国内直连)",
   "博查 Bocha",
   SdCatSearch,
   false, true, true, true, 1000,
   "注册赠约 1,000 次中文搜索体验（支持支付宝/微信）",
   "千次检索",
   36.0m, true, "", "",
   "curl -s https://api.bochaai.com/v1/web-search -H \"Authorization: Bearer <YOUR_API_KEY>\" -H \"Content-Type: application/json\" -d '{\"query\":\"AI 模型价格\",\"count\":10}'",
   "国内免梯直连、原生中文正文摘要与 MCP 插件；人民币约 ¥0.036/次",
   "https://open.bochaai.com/",
   new[] { "bochaai.com" }),
  new SdServiceSpec(
   "searxng-selfhost",
   "SearXNG (开源自建 $0)",
   "SearXNG",
   SdCatSearch,
   true, true, true, true, 0,
   "开源自建无限检索 $0，仅需 1C 2G VPS 托管",
   "千次检索",
   0m, false, "", "vps_1c2g",
   "docker run -d --name searxng --restart always -p 8080:8080 searxng/searxng:latest",
   "默认关闭 JSON 输出，需在 settings.yml 启用 formats: [html, json]",
   "https://github.com/searxng/searxng",
   new[] { "searxng.org" }),

  // 2. scrape (7)
  new SdServiceSpec(
   "jina-reader",
   "Jina Reader (r.jina.ai)",
   "Jina AI",
   SdCatScrape,
   false, true, true, true, 5000,
   "免费 Key 含 1,000 万 Token（约 5,000 页网页转 MD）",
   "千页抓取",
   1.0m, false, "", "",
   "curl -s https://r.jina.ai/https://example.com -H \"Authorization: Bearer <YOUR_API_KEY>\"",
   "URL 前加 r.jina.ai/ 即转干净 Markdown；超长 SPA 页按 Token 消耗偏高",
   "https://jina.ai/reader/",
   new[] { "jina.ai" }),
  new SdServiceSpec(
   "firecrawl-cloud",
   "Firecrawl Cloud",
   "Firecrawl",
   SdCatScrape,
   false, false, true, true, 500,
   "Free 档赠 500 Credits（约 500 页单页抓取）",
   "千页抓取",
   5.33m, false, "firecrawl", "",
   "npx -y firecrawl-mcp",
   "Hobby 档 $16/3K 页（$5.33/千页），Standard 档降为 $0.83/千页",
   "https://www.firecrawl.dev/pricing",
   new[] { "firecrawl.dev" }),
  new SdServiceSpec(
   "firecrawl-selfhost",
   "Firecrawl Self-Host (Docker)",
   "Firecrawl",
   SdCatScrape,
   true, true, true, true, 0,
   "开源 Docker 自建 $0，需 2C 4G+ VPS 运行 Playwright",
   "千页抓取",
   0m, false, "firecrawl", "vps_2c4g",
   "git clone https://github.com/mendableai/firecrawl.git && cd firecrawl && docker compose up -d",
   "自建版不含官方住宅代理池，强反爬站点需自配代理与并发限流",
   "https://github.com/mendableai/firecrawl",
   new[] { "firecrawl.dev" }),
  new SdServiceSpec(
   "crawl4ai-selfhost",
   "Crawl4AI (开源自建 $0)",
   "Crawl4AI",
   SdCatScrape,
   true, true, true, true, 0,
   "Apache 2.0 开源本地/Docker 无限抓取 $0（2C 4G VPS）",
   "千页抓取",
   0m, false, "crawl4ai", "vps_2c4g",
   "pip install -U crawl4ai && crawl4ai-setup",
   "内置异步 Playwright 与 BM25 清洗转 Markdown，首次需下载 Chromium",
   "https://github.com/unclecode/crawl4ai",
   new[] { "crawl4ai.com" }),
  new SdServiceSpec(
   "browserbase",
   "Browserbase Agent Browser",
   "Browserbase",
   SdCatScrape,
   false, false, true, true, 100,
   "Free 档含 1 小时云端浏览器时长（约 100 页重交互）",
   "千页抓取",
   3.3m, false, "", "",
   "npx -y @browserbasehq/mcp-server-browserbase",
   "按浏览器小时 ($0.10–$0.20/h) 与代理流量双计，适合登录态与防封会话",
   "https://www.browserbase.com/pricing",
   new[] { "browserbase.com" }),
  new SdServiceSpec(
   "cloudflare-browser",
   "Cloudflare Browser Rendering",
   "Cloudflare",
   SdCatScrape,
   false, true, true, true, 500,
   "Free 档每日 10 分钟（月约 5h ≈ 500 页）；Paid $5/月含 10h",
   "千页抓取",
   1.5m, false, "", "",
   "curl -s \"https://api.cloudflare.com/client/v4/accounts/<ACCOUNT_ID>/browser-rendering/markdown\" -H \"Authorization: Bearer <YOUR_API_KEY>\" -d '{\"url\":\"https://example.com\"}'",
   "原生 /markdown 与 /crawl REST 接口免运维 Chrome；免费档限 2 并发",
   "https://developers.cloudflare.com/browser-rendering/pricing/",
   new[] { "cloudflare.com", "developers.cloudflare.com" }),
  new SdServiceSpec(
   "scrapingbee",
   "ScrapingBee",
   "ScrapingBee",
   SdCatScrape,
   false, false, false, true, 200,
   "免费试用 1,000 Credits（开 JS 渲染 5 Credits/页 ≈ 200 页）",
   "千页抓取",
   4.9m, false, "", "",
   "curl -s \"https://app.scrapingbee.com/api/v1/?api_key=<YOUR_API_KEY>&url=https://example.com&render_js=true\"",
   "静态 HTML 扣 1 Credit、JS 渲染扣 5 Credits、高匿名代理扣 25–75 Credits",
   "https://www.scrapingbee.com/pricing/",
   new[] { "scrapingbee.com" }),

  // 3. doc_ocr (7)
  new SdServiceSpec(
   "mistral-ocr",
   "Mistral OCR API",
   "Mistral AI",
   SdCatDocOcr,
   false, false, false, false, 0,
   "按页计费 $1/千页（Batch API 半价 $0.50/千页）",
   "千页解析",
   1.0m, false, "", "",
   "curl -s https://api.mistral.ai/v1/ocr -H \"Authorization: Bearer <YOUR_API_KEY>\" -H \"Content-Type: application/json\" -d '{\"model\":\"mistral-ocr-latest\",\"document\":{\"type\":\"document_url\",\"document_url\":\"https://arxiv.org/pdf/2201.04234\"}}'",
   "多语种公式/表格转 Markdown 性价比极高；含结构化标注档为 $2/千页",
   "https://mistral.ai/pricing",
   new[] { "mistral.ai" }),
  new SdServiceSpec(
   "llamaparse",
   "LlamaParse (LlamaCloud)",
   "LlamaIndex",
   SdCatDocOcr,
   false, false, true, true, 10000,
   "Free 档每月 10,000 Credits（标准档约 3,300–10,000 页）",
   "千页解析",
   3.0m, false, "", "",
   "pip install llama-parse && python -c \"from llama_parse import LlamaParse; print(LlamaParse(api_key='<YOUR_API_KEY>').load_data('doc.pdf'))\"",
   "复杂多栏/表格开 Agentic 或 Premium 模式会扣 10–45 Credits/页",
   "https://cloud.llamaindex.ai/",
   new[] { "llamaindex.ai", "cloud.llamaindex.ai" }),
  new SdServiceSpec(
   "mineru-selfhost",
   "MinerU (开源 PDF->MD)",
   "OpenDataLab",
   SdCatDocOcr,
   true, true, true, true, 0,
   "开源自建 $0（需 16–24GB GPU 批跑，官方亦含免费体验额）",
   "千页解析",
   0m, false, "mineru", "gpu_24g",
   "pip install -U \"mineru[core]\" && mineru -p input.pdf -o ./out",
   "中文财报/论文/扫描件公式与跨页表格还原极强，按需租卡批跑最省",
   "https://github.com/opendatalab/MinerU",
   new[] { "mineru.net" }),
  new SdServiceSpec(
   "marker-selfhost",
   "Marker (开源高精度 PDF->MD)",
   "Datalab",
   SdCatDocOcr,
   true, true, false, true, 0,
   "开源自建 $0（本地或 16–24GB 云 GPU 按需批跑）",
   "千页解析",
   0m, false, "marker", "gpu_24g",
   "pip install marker-pdf && marker_single input.pdf --output_dir ./out",
   "英文论文与书籍转 Markdown 精度高；商业使用须注意权重营收许可门槛",
   "https://github.com/VikParuchuri/marker",
   new[] { "datalab.to" }),
  new SdServiceSpec(
   "textin-doc",
   "合合 TextIn 文档解析 (国内直连)",
   "合合信息 TextIn",
   SdCatDocOcr,
   false, true, true, true, 1000,
   "开发者注册赠 1,000 页免费通用文档解析（国内直连）",
   "千页解析",
   30.0m, true, "", "",
   "curl -s \"https://api.textin.com/ai/service/v1/pdf_to_markdown\" -H \"x-ti-app-id: <APP_ID>\" -H \"x-ti-secret-code: <SECRET>\" --data-binary @doc.pdf",
   "中文扫描件/盖章合同/无线表格识别领先；大额资源包可压至 ¥15–¥25/千页",
   "https://www.textin.com/market/detail/pdf_to_markdown",
   new[] { "textin.com" }),
  new SdServiceSpec(
   "unstructured-api",
   "Unstructured API",
   "Unstructured",
   SdCatDocOcr,
   false, false, false, true, 1000,
   "Free 档赠 1,000 页/月基础解析（支持 PDF/Office/邮件）",
   "千页解析",
   10.0m, false, "", "",
   "pip install unstructured-client && curl -s https://api.unstructuredapp.io/general/v0/general -H \"unstructured-api-key: <YOUR_API_KEY>\" -F \"files=@doc.pdf\"",
   "Fast 档 $1/千页、Hi-Res 版面档 $10/千页、VLM 档可达 $30/千页需防误开",
   "https://unstructured.io/pricing",
   new[] { "unstructured.io" }),
  new SdServiceSpec(
   "jina-reader-pdf",
   "Jina Reader PDF",
   "Jina AI",
   SdCatDocOcr,
   false, true, true, true, 3000,
   "共享 1,000 万免费 Token（约 3,000 页标准文本 PDF）",
   "千页解析",
   1.5m, false, "", "",
   "curl -s https://r.jina.ai/https://arxiv.org/pdf/2201.04234 -H \"Authorization: Bearer <YOUR_API_KEY>\"",
   "纯文本 PDF 与 arXiv 论文秒转 Markdown；复杂扫描件建议换 MinerU/Mistral",
   "https://jina.ai/reader/",
   new[] { "jina.ai" })
 };

 static string SdCleanText(string value, int maxLen) {
  if (string.IsNullOrWhiteSpace(value)) return "";
  string cleaned;
  try {
   cleaned = sdControlCharRegex.Replace(value, " ").Trim();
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

 static decimal SdRoundClean(decimal value, int decimals) {
  decimal rounded = Math.Round(value, decimals, MidpointRounding.AwayFromZero);
  if (rounded == 0m) return 0m;
  string fmt = decimals <= 2 ? "0.##" : "0.####";
  decimal clean;
  if (decimal.TryParse(rounded.ToString(fmt, CultureInfo.InvariantCulture), NumberStyles.Number, CultureInfo.InvariantCulture, out clean)) {
   return clean;
  }
  return rounded;
 }

 static bool SdTryParseDecimal(object raw, out decimal value) {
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

 static int SdParseInt(object raw, int fallback) {
  if (raw == null) return fallback;
  if (raw is int) return (int)raw;
  if (raw is long) {
   long lv = (long)raw;
   if (lv >= int.MinValue && lv <= int.MaxValue) return (int)lv;
   return fallback;
  }
  decimal dv;
  if (SdTryParseDecimal(raw, out dv)) {
   decimal r = Math.Round(dv, 0, MidpointRounding.AwayFromZero);
   if (r >= int.MinValue && r <= int.MaxValue) return (int)r;
  }
  return fallback;
 }

 static bool SdParseBool(object raw) {
  if (raw == null) return false;
  if (raw is bool) return (bool)raw;
  string s = Convert.ToString(raw, CultureInfo.InvariantCulture);
  bool b;
  return !string.IsNullOrWhiteSpace(s) && bool.TryParse(s.Trim(), out b) && b;
 }

 static string SdGetDictString(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return "";
  return Convert.ToString(obj, CultureInfo.InvariantCulture) ?? "";
 }

 static string SdSanitizeHttpsUrl(string rawUrl) {
  if (string.IsNullOrWhiteSpace(rawUrl)) return "";
  Uri parsed;
  if (Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out parsed) && IsSafeHttpsUri(parsed)) {
   return parsed.AbsoluteUri;
  }
  return "";
 }

 static string SdNormalizeIsoTimestamp(string raw) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  DateTimeOffset dt;
  if (DateTimeOffset.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt)) {
   return dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  }
  return SdCleanText(raw, 24);
 }

 static bool SdTryReadUsdCnyFromFxFile(string path, out decimal rate) {
  rate = 0m;
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
  try {
   string raw = ReadTextReadOnlyShared(path);
   if (!IsLikelyValidJson(raw)) return false;
   var root = Codec().DeserializeObject(raw) as Dictionary<string, object>;
   if (root == null) return false;

   object topObj;
   decimal parsed;
   if (root.TryGetValue("usd_cny", out topObj) && SdTryParseDecimal(topObj, out parsed)) {
    if (parsed >= SearchDocMinUsdCny && parsed <= SearchDocMaxUsdCny) {
     rate = SdRoundClean(parsed, 4);
     return true;
    }
   }

   object curObj;
   if (root.TryGetValue("currencies", out curObj)) {
    var list = curObj as IList;
    if (list != null) {
     for (int i = 0; i < list.Count; i++) {
      var row = list[i] as Dictionary<string, object>;
      if (row == null) continue;
      if (!string.Equals(SdGetDictString(row, "code").Trim(), "USD", StringComparison.OrdinalIgnoreCase)) continue;
      object cnyObj;
      if (row.TryGetValue("cny_per_unit", out cnyObj) && SdTryParseDecimal(cnyObj, out parsed)) {
       if (parsed >= SearchDocMinUsdCny && parsed <= SearchDocMaxUsdCny) {
        rate = SdRoundClean(parsed, 4);
        return true;
       }
      }
      object upcObj;
      decimal upc;
      if (row.TryGetValue("units_per_cny", out upcObj) && SdTryParseDecimal(upcObj, out upc) && upc > 0.05m) {
       decimal inv = 1m / upc;
       if (inv >= SearchDocMinUsdCny && inv <= SearchDocMaxUsdCny) {
        rate = SdRoundClean(inv, 4);
        return true;
       }
      }
     }
    }
   }
  } catch (Exception) { }
  return false;
 }

 static bool SdTryReadUsdCnyFromHead(string path, out decimal rate) {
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
    var m = sdUsdCnyHeadRegex.Match(head);
    decimal parsed;
    if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)) {
     if (parsed >= SearchDocMinUsdCny && parsed <= SearchDocMaxUsdCny) {
      rate = SdRoundClean(parsed, 4);
      return true;
     }
    }
   } catch (RegexMatchTimeoutException) { }
  } catch (Exception) { }
  return false;
 }

 internal static decimal ReadSearchDocUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return SearchDocFallbackUsdCny;
  decimal rate;
  if (SdTryReadUsdCnyFromFxFile(Path.Combine(cacheDir, "live-fx-payment.json"), out rate)) {
   return rate;
  }
  if (SdTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-sms-prices.json"), out rate)) {
   return rate;
  }
  if (SdTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-model-radar.json"), out rate)) {
   return rate;
  }
  return SearchDocFallbackUsdCny;
 }

 static void SdParseVpsMatches(string vpsRaw, out SdVpsMatch best1c2g, out SdVpsMatch best2c4g) {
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
    if (!row.TryGetValue("price_usd_month", out pObj) || !SdTryParseDecimal(pObj, out priceUsd) || priceUsd <= 0m || priceUsd > 5000m) continue;
    if (!row.TryGetValue("ram_gb", out ramObj) || !SdTryParseDecimal(ramObj, out ramGb) || ramGb <= 0m) continue;
    int vcpu = row.ContainsKey("vcpu") ? SdParseInt(row["vcpu"], 0) : 0;
    if (vcpu <= 0) continue;
    string provider = SdCleanText(SdGetDictString(row, "provider"), 32);
    string plan = SdCleanText(SdGetDictString(row, "plan"), 36);
    if (string.IsNullOrEmpty(provider)) continue;

    var cand = new SdVpsMatch {
     Provider = provider,
     Plan = plan,
     PriceUsdMo = SdRoundClean(priceUsd, 2),
     Vcpu = vcpu,
     RamGb = SdRoundClean(ramGb, 2)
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

 static SdGpuMatch SdParseCheapestMidGpu(string gpuRaw) {
  SdGpuMatch best = null;
  if (string.IsNullOrWhiteSpace(gpuRaw) || !IsLikelyValidJson(gpuRaw)) return null;
  try {
   var root = Codec().DeserializeObject(gpuRaw) as Dictionary<string, object>;
   if (root == null) return null;

   object sumObj;
   if (root.TryGetValue("summary_by_gpu", out sumObj)) {
    var list = sumObj as IList;
    if (list != null) {
     for (int i = 0; i < list.Count; i++) {
      var row = list[i] as Dictionary<string, object>;
      if (row == null) continue;
      int vram = row.ContainsKey("vram_gb") ? SdParseInt(row["vram_gb"], 0) : 0;
      if (vram < 16 || vram > 24) continue;
      decimal spot = 0m, od = 0m;
      object sObj, oObj;
      if (row.TryGetValue("best_spot_cny_hr", out sObj)) SdTryParseDecimal(sObj, out spot);
      if (row.TryGetValue("best_ondemand_cny_hr", out oObj)) SdTryParseDecimal(oObj, out od);
      decimal price = 0m;
      if (spot > 0m && od > 0m) price = spot < od ? spot : od;
      else if (spot > 0m) price = spot;
      else if (od > 0m) price = od;
      if (price <= 0m) continue;
      string gpu = SdCleanText(SdGetDictString(row, "gpu"), 32);
      string prov = SdCleanText(SdGetDictString(row, "best_provider"), 28);
      if (string.IsNullOrEmpty(gpu)) continue;
      if (best == null || price < best.CnyHr || (price == best.CnyHr && vram > best.VramGb)) {
       best = new SdGpuMatch { Gpu = gpu, VramGb = vram, CnyHr = SdRoundClean(price, 2), Provider = prov };
      }
     }
    }
   }

   object offersObj;
   if (root.TryGetValue("offers", out offersObj)) {
    var list = offersObj as IList;
    if (list != null) {
     for (int i = 0; i < list.Count; i++) {
      var row = list[i] as Dictionary<string, object>;
      if (row == null) continue;
      int vram = row.ContainsKey("vram_gb") ? SdParseInt(row["vram_gb"], 0) : 0;
      if (vram < 16 || vram > 24) continue;
      object pObj;
      decimal price = 0m;
      if (!row.TryGetValue("cny_hr", out pObj) || !SdTryParseDecimal(pObj, out price) || price <= 0m) continue;
      string gpu = SdCleanText(SdGetDictString(row, "gpu"), 32);
      string prov = SdCleanText(SdGetDictString(row, "provider"), 28);
      if (string.IsNullOrEmpty(gpu)) continue;
      if (best == null || price < best.CnyHr || (price == best.CnyHr && vram > best.VramGb)) {
       best = new SdGpuMatch { Gpu = gpu, VramGb = vram, CnyHr = SdRoundClean(price, 2), Provider = prov };
      }
     }
    }
   }
  } catch (Exception) { }
  return best;
 }

 static void SdAddNormalizedHost(HashSet<string> hosts, string rawUrl) {
  if (hosts == null || string.IsNullOrWhiteSpace(rawUrl)) return;
  Uri u;
  if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out u)) return;
  string h = (u.Host ?? "").ToLowerInvariant();
  if (h.StartsWith("www.", StringComparison.Ordinal)) h = h.Substring(4);
  if (h.Length > 0) hosts.Add(h);
 }

 static HashSet<string> SdReadLocalFreeForDevHosts(string cacheDir) {
  var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  if (string.IsNullOrEmpty(cacheDir) || !Directory.Exists(cacheDir)) return hosts;

  // 1. Check live-freefordev.json or any *free*dev*.json if present
  try {
   string[] candidateFiles = Directory.GetFiles(cacheDir, "*free*dev*.json");
   for (int f = 0; f < candidateFiles.Length; f++) {
    string raw = ReadSearchDocOptionalFile(candidateFiles[f]);
    if (string.IsNullOrEmpty(raw)) continue;
    object parsed = Codec().DeserializeObject(raw);
    SdCollectUrlsFromObject(parsed, hosts, 0);
   }
  } catch (Exception) { }

  // 2. Cross-read live-cloud-infra.json entries where ffd_verified == true
  try {
   string ciRaw = ReadSearchDocOptionalFile(Path.Combine(cacheDir, "live-cloud-infra.json"));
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
       if (row.TryGetValue("ffd_verified", out fvObj) && SdParseBool(fvObj)) {
        SdAddNormalizedHost(hosts, SdGetDictString(row, "url"));
       }
      }
     }
    }
   }
  } catch (Exception) { }

  // 3. Cross-read benefits-v3.json entries sourced from Free for Dev
  try {
   string benRaw = ReadSearchDocOptionalFile(Path.Combine(cacheDir, "benefits-v3.json"));
   if (!string.IsNullOrEmpty(benRaw)) {
    var list = Codec().DeserializeObject(benRaw) as IList;
    if (list != null) {
     for (int i = 0; i < list.Count; i++) {
      var row = list[i] as Dictionary<string, object>;
      if (row == null) continue;
      string site = SdGetDictString(row, "site");
      if (site.IndexOf("Free for Dev", StringComparison.OrdinalIgnoreCase) >= 0
       || site.IndexOf("free-for-dev", StringComparison.OrdinalIgnoreCase) >= 0) {
       SdAddNormalizedHost(hosts, SdGetDictString(row, "url"));
      }
     }
    }
   }
  } catch (Exception) { }

  return hosts;
 }

 static void SdCollectUrlsFromObject(object obj, HashSet<string> hosts, int depth) {
  if (obj == null || depth > 4) return;
  string s = obj as string;
  if (s != null) {
   if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) {
    SdAddNormalizedHost(hosts, s);
   }
   return;
  }
  var dict = obj as Dictionary<string, object>;
  if (dict != null) {
   foreach (var kv in dict) {
    SdCollectUrlsFromObject(kv.Value, hosts, depth + 1);
   }
   return;
  }
  var list = obj as IList;
  if (list != null) {
   for (int i = 0; i < list.Count; i++) {
    SdCollectUrlsFromObject(list[i], hosts, depth + 1);
   }
  }
 }

 static bool SdMatchesFfdHosts(SdServiceSpec spec, HashSet<string> ffdHosts) {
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

 static bool SdIsRollingTag(string tag) {
  if (string.IsNullOrWhiteSpace(tag)) return true;
  try {
   return sdRollingTagRegex.IsMatch(tag.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static string SdNormalizeReleaseTag(string rawTag) {
  string cleaned = SdCleanText(rawTag, 36);
  if (string.IsNullOrEmpty(cleaned)) return "";
  try {
   var m = sdSemverExtractRegex.Match(cleaned);
   if (m.Success) {
    string ver = m.Groups[1].Value;
    int relIdx = ver.IndexOf("-released", StringComparison.OrdinalIgnoreCase);
    if (relIdx > 0) ver = ver.Substring(0, relIdx);
    return "v" + ver;
   }
  } catch (RegexMatchTimeoutException) { }
  return cleaned;
 }

 static string SdExtractReleaseVersion(string releaseUrl, string entryId, string entryTitle) {
  if (!string.IsNullOrEmpty(releaseUrl)) {
   try {
    var m = sdReleaseTagUrlRegex.Match(releaseUrl);
    if (m.Success) {
     string rawTag = m.Groups[1].Value;
     try { rawTag = Uri.UnescapeDataString(rawTag); } catch (Exception) { }
     string norm = SdNormalizeReleaseTag(rawTag);
     if (!string.IsNullOrEmpty(norm)) return norm;
    }
   } catch (RegexMatchTimeoutException) { }
  }
  if (!string.IsNullOrEmpty(entryId)) {
   try {
    var m = sdAtomIdTagRegex.Match(entryId);
    if (m.Success) {
     string norm = SdNormalizeReleaseTag(m.Groups[1].Value);
     if (!string.IsNullOrEmpty(norm)) return norm;
    }
   } catch (RegexMatchTimeoutException) { }
  }
  return SdNormalizeReleaseTag(entryTitle);
 }

 internal static SdReleaseInfo ParseSearchDocReleaseAtom(string xmlRaw, string fallbackRepo) {
  var result = new SdReleaseInfo { Ok = false, Version = "", ReleasedAt = "", ReleaseUrl = "" };
  if (string.IsNullOrWhiteSpace(xmlRaw)) return result;

  try {
   var settings = new XmlReaderSettings {
    DtdProcessing = DtdProcessing.Prohibit,
    XmlResolver = null,
    MaxCharactersInDocument = 8000000,
    IgnoreComments = true,
    IgnoreWhitespace = true
   };

   SdReleaseInfo firstCandidate = null;
   SdReleaseInfo preferredCandidate = null;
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

      string safeLink = SdSanitizeHttpsUrl(linkHref);
      if (string.IsNullOrEmpty(safeLink) && !string.IsNullOrEmpty(fallbackRepo)) {
       safeLink = SdSanitizeHttpsUrl("https://github.com/" + fallbackRepo + "/releases");
      }
      string version = SdExtractReleaseVersion(safeLink, entryId, title);
      string normDate = SdNormalizeIsoTimestamp(updated);

      if (!string.IsNullOrEmpty(version)) {
       var cand = new SdReleaseInfo {
        Ok = true,
        Version = version,
        ReleasedAt = normDate,
        ReleaseUrl = safeLink
       };
       if (firstCandidate == null) firstCandidate = cand;
       if (preferredCandidate == null && !SdIsRollingTag(version)) {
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

 static bool SdExtractGenAiNumber(object raw, out decimal value) {
  value = 0m;
  if (raw == null) return false;
  if (SdTryParseDecimal(raw, out value) && value >= 0m) return true;
  var dict = raw as Dictionary<string, object>;
  if (dict != null) {
   object baseObj;
   if (dict.TryGetValue("base", out baseObj) && SdTryParseDecimal(baseObj, out value) && value >= 0m) {
    return true;
   }
  }
  value = 0m;
  return false;
 }

 static Dictionary<string, object> SdSelectGenAiPriceDict(object pricesObj, DateTime utcNow) {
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
   string startDateStr = SdGetDictString(constraint, "start_date");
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

 internal static SdGenAiExtraction ParseSearchDocGenAiPrices(string raw, DateTime utcNow) {
  var info = new SdGenAiExtraction { Ok = false, Detail = "" };
  if (!IsLikelyValidJson(raw)) return info;

  try {
   var arr = Codec().DeserializeObject(raw) as object[];
   if (arr == null || arr.Length == 0) return info;

   for (int i = 0; i < arr.Length; i++) {
    var prov = arr[i] as Dictionary<string, object>;
    if (prov == null) continue;
    string provId = SdGetDictString(prov, "id").Trim();
    if (!string.Equals(provId, "perplexity", StringComparison.OrdinalIgnoreCase)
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
     string modelId = SdGetDictString(mDict, "id").Trim();
     if (string.IsNullOrEmpty(modelId)) continue;

     object pricesObj;
     if (!mDict.TryGetValue("prices", out pricesObj)) continue;
     var pDict = SdSelectGenAiPriceDict(pricesObj, utcNow);
     if (pDict == null || pDict.Count == 0) continue;

     object tmpObj;
     decimal tmpVal;

     if (string.Equals(provId, "perplexity", StringComparison.OrdinalIgnoreCase)) {
      if (string.Equals(modelId, "sonar", StringComparison.OrdinalIgnoreCase)) {
       info.HasSonar = true;
       if (pDict.TryGetValue("requests_kcount", out tmpObj) && SdExtractGenAiNumber(tmpObj, out tmpVal) && tmpVal > 0m) {
        info.SonarReqKUsd = SdRoundClean(tmpVal, 2);
       }
       if (pDict.TryGetValue("input_mtok", out tmpObj) && SdExtractGenAiNumber(tmpObj, out tmpVal)) {
        info.SonarInMtok = SdRoundClean(tmpVal, 2);
       }
       if (pDict.TryGetValue("output_mtok", out tmpObj) && SdExtractGenAiNumber(tmpObj, out tmpVal)) {
        info.SonarOutMtok = SdRoundClean(tmpVal, 2);
       }
      } else if (string.Equals(modelId, "sonar-pro", StringComparison.OrdinalIgnoreCase)) {
       info.HasSonarPro = true;
       if (pDict.TryGetValue("requests_kcount", out tmpObj) && SdExtractGenAiNumber(tmpObj, out tmpVal) && tmpVal > 0m) {
        info.SonarProReqKUsd = SdRoundClean(tmpVal, 2);
       }
      } else if (string.Equals(modelId, "sonar-deep-research", StringComparison.OrdinalIgnoreCase)) {
       info.HasSonarDeep = true;
       if (pDict.TryGetValue("input_mtok", out tmpObj) && SdExtractGenAiNumber(tmpObj, out tmpVal)) {
        info.SonarDeepInMtok = SdRoundClean(tmpVal, 2);
       }
       if (pDict.TryGetValue("output_mtok", out tmpObj) && SdExtractGenAiNumber(tmpObj, out tmpVal)) {
        info.SonarDeepOutMtok = SdRoundClean(tmpVal, 2);
       }
      }
     } else if (string.Equals(provId, "mistral", StringComparison.OrdinalIgnoreCase)) {
      if (modelId.IndexOf("mistral-ocr", StringComparison.OrdinalIgnoreCase) >= 0) {
       decimal ocrPrice = 0m;
       if (pDict.TryGetValue("requests_kcount", out tmpObj) && SdExtractGenAiNumber(tmpObj, out tmpVal) && tmpVal > 0m) {
        ocrPrice = SdRoundClean(tmpVal, 2);
       } else if (pDict.TryGetValue("input_mtok", out tmpObj) && SdExtractGenAiNumber(tmpObj, out tmpVal) && tmpVal > 0m) {
        ocrPrice = SdRoundClean(tmpVal, 2);
       }
       if (ocrPrice > 0m) {
        info.HasMistralOcr = true;
        info.MistralOcrPrice1kUsd = ocrPrice;
       }
      }
     }
    }
   }

   if (info.HasSonar || info.HasSonarPro || info.HasSonarDeep || info.HasMistralOcr) {
    info.Ok = true;
    var parts = new List<string>(4);
    if (info.HasSonar) {
     parts.Add(info.SonarReqKUsd > 0m
      ? ("sonar $" + info.SonarReqKUsd.ToString("0.##", CultureInfo.InvariantCulture) + "/1k")
      : "sonar ok");
    }
    if (info.HasSonarPro && info.SonarProReqKUsd > 0m) {
     parts.Add("pro $" + info.SonarProReqKUsd.ToString("0.##", CultureInfo.InvariantCulture) + "/1k");
    }
    if (info.HasSonarDeep) {
     parts.Add("deep $" + info.SonarDeepInMtok.ToString("0.##", CultureInfo.InvariantCulture) + "/$" + info.SonarDeepOutMtok.ToString("0.##", CultureInfo.InvariantCulture) + "M");
    }
    if (info.HasMistralOcr) {
     parts.Add("mistral-ocr $" + info.MistralOcrPrice1kUsd.ToString("0.##", CultureInfo.InvariantCulture) + "/1k");
    }
    info.Detail = string.Join(" · ", parts.ToArray());
   }
  } catch (Exception) {
   info.Ok = false;
  }
  return info;
 }

 static Dictionary<string, SdPriorItem> ParseExistingSearchDocCache(string existingRaw) {
  var map = new Dictionary<string, SdPriorItem>(32, StringComparer.OrdinalIgnoreCase);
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
    string id = SdCleanText(SdGetDictString(row, "id"), 40);
    if (string.IsNullOrEmpty(id)) continue;
    decimal pUsd = 0m, pCny = 0m;
    object uObj, cObj, fvObj;
    if (row.TryGetValue("price_1k_usd", out uObj)) SdTryParseDecimal(uObj, out pUsd);
    if (row.TryGetValue("price_1k_cny", out cObj)) SdTryParseDecimal(cObj, out pCny);
    bool ffd = row.TryGetValue("ffd_verified", out fvObj) && SdParseBool(fvObj);
    map[id] = new SdPriorItem {
     LatestVersion = SdCleanText(SdGetDictString(row, "latest_version"), 40),
     ReleasedAt = SdNormalizeIsoTimestamp(SdGetDictString(row, "released_at")),
     Price1kUsd = pUsd > 0m ? SdRoundClean(pUsd, 2) : 0m,
     Price1kCny = pCny > 0m ? SdRoundClean(pCny, 2) : 0m,
     FfdVerified = ffd
    };
   }
  } catch (Exception) {
   map.Clear();
  }
  return map;
 }

 internal static string BuildSearchDocRadarJson(
  Dictionary<string, SdReleaseInfo> liveAtoms,
  SdGenAiExtraction genAiInfo,
  string vpsPricesRaw,
  string gpuPricesRaw,
  HashSet<string> ffdHosts,
  string existingCacheRaw,
  decimal usdCny) {
  var priorMap = ParseExistingSearchDocCache(existingCacheRaw);
  decimal safeFx = (usdCny >= SearchDocMinUsdCny && usdCny <= SearchDocMaxUsdCny)
   ? SdRoundClean(usdCny, 4)
   : SearchDocFallbackUsdCny;

  SdReleaseInfo crawl4aiRel = null;
  SdReleaseInfo firecrawlRel = null;
  SdReleaseInfo mineruRel = null;
  SdReleaseInfo markerRel = null;
  if (liveAtoms != null) {
   liveAtoms.TryGetValue("crawl4ai", out crawl4aiRel);
   liveAtoms.TryGetValue("firecrawl", out firecrawlRel);
   liveAtoms.TryGetValue("mineru", out mineruRel);
   liveAtoms.TryGetValue("marker", out markerRel);
  }

  bool okCrawl4Ai = crawl4aiRel != null && crawl4aiRel.Ok;
  bool okFirecrawl = firecrawlRel != null && firecrawlRel.Ok;
  bool okMinerU = mineruRel != null && mineruRel.Ok;
  bool okMarker = markerRel != null && markerRel.Ok;
  bool okGenAi = genAiInfo != null && genAiInfo.Ok;

  int liveSourcesOk = (okCrawl4Ai ? 1 : 0) + (okFirecrawl ? 1 : 0) + (okMinerU ? 1 : 0) + (okMarker ? 1 : 0) + (okGenAi ? 1 : 0);

  // All 5 remote sources failed while a valid prior cache exists: return null so caller preserves prior cache untouched.
  if (liveSourcesOk == 0 && priorMap.Count > 0) {
   return null;
  }

  SdVpsMatch vps1c2g;
  SdVpsMatch vps2c4g;
  SdParseVpsMatches(vpsPricesRaw, out vps1c2g, out vps2c4g);
  SdGpuMatch gpu24g = SdParseCheapestMidGpu(gpuPricesRaw);

  decimal vps1c2gCny = vps1c2g != null ? SdRoundClean(vps1c2g.PriceUsdMo * safeFx, 2) : SdRoundClean(3.0m * safeFx, 2);
  string vps1c2gLabel = vps1c2g != null
   ? (vps1c2g.Provider + " " + vps1c2g.Plan + " (" + vps1c2g.Vcpu.ToString(CultureInfo.InvariantCulture) + "C/" + vps1c2g.RamGb.ToString("0.#", CultureInfo.InvariantCulture) + "G)")
   : "1C 2G 入门 VPS 基准";

  decimal vps2c4gCny = vps2c4g != null ? SdRoundClean(vps2c4g.PriceUsdMo * safeFx, 2) : SdRoundClean(4.5m * safeFx, 2);
  string vps2c4gLabel = vps2c4g != null
   ? (vps2c4g.Provider + " " + vps2c4g.Plan + " (" + vps2c4g.Vcpu.ToString(CultureInfo.InvariantCulture) + "C/" + vps2c4g.RamGb.ToString("0.#", CultureInfo.InvariantCulture) + "G)")
   : "2C 4G VPS 基准";

  decimal gpu24gHr = gpu24g != null ? gpu24g.CnyHr : 0.90m;
  string gpu24gLabel = gpu24g != null
   ? (gpu24g.Gpu + (string.IsNullOrEmpty(gpu24g.Provider) ? "" : (" · " + gpu24g.Provider)))
   : "24GB GPU 按需基准";
  decimal gpu24gBatchMo = SdRoundClean(gpu24gHr * SearchDocGpuBatchHoursMo, 2);

  string nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  var items = new List<SearchDocRadarItem>(sdServiceCatalog.Length);

  int catSearch = 0, catScrape = 0, catDocOcr = 0;
  int liveVerifiedItems = 0, freeTierCount = 0, selfHostCount = 0, cnFriendlyCount = 0, mcpReadyCount = 0;

  for (int i = 0; i < sdServiceCatalog.Length; i++) {
   var spec = sdServiceCatalog[i];
   string safeUrl = SdSanitizeHttpsUrl(spec.Url);
   if (string.IsNullOrEmpty(safeUrl)) continue;

   SdPriorItem prior = null;
   priorMap.TryGetValue(spec.Id, out prior);

   decimal priceUsd = 0m;
   decimal priceCny = 0m;
   if (spec.IsSelfHost || spec.BasePrice1k <= 0m) {
    priceUsd = 0m;
    priceCny = 0m;
   } else if (spec.IsCnyBase) {
    priceCny = SdRoundClean(spec.BasePrice1k, 2);
    priceUsd = SdRoundClean(spec.BasePrice1k / safeFx, 2);
   } else {
    priceUsd = SdRoundClean(spec.BasePrice1k, 2);
    priceCny = SdRoundClean(spec.BasePrice1k * safeFx, 2);
   }

   string latestVersion = "";
   string releasedAt = "";
   bool liveVerified = false;
   string pitfallNote = spec.PitfallNote;

   if (!string.IsNullOrEmpty(spec.AtomKey)) {
    SdReleaseInfo rel = null;
    if (liveAtoms != null) liveAtoms.TryGetValue(spec.AtomKey, out rel);
    if (rel != null && rel.Ok) {
     latestVersion = SdCleanText(rel.Version, 36);
     releasedAt = SdNormalizeIsoTimestamp(rel.ReleasedAt);
     liveVerified = true;
    } else if (prior != null) {
     latestVersion = SdCleanText(prior.LatestVersion, 36);
     releasedAt = SdNormalizeIsoTimestamp(prior.ReleasedAt);
    }
   } else if (string.Equals(spec.Id, "perplexity-sonar", StringComparison.Ordinal)) {
    if (okGenAi && genAiInfo.HasSonar) {
     if (genAiInfo.SonarReqKUsd > 0m) {
      priceUsd = genAiInfo.SonarReqKUsd;
      priceCny = SdRoundClean(priceUsd * safeFx, 2);
     }
     var verParts = new List<string>(2);
     verParts.Add("sonar $" + priceUsd.ToString("0.##", CultureInfo.InvariantCulture) + "/1k");
     if (genAiInfo.HasSonarPro && genAiInfo.SonarProReqKUsd > 0m) {
      verParts.Add("pro $" + genAiInfo.SonarProReqKUsd.ToString("0.##", CultureInfo.InvariantCulture) + "/1k");
     }
     latestVersion = SdCleanText(string.Join(" · ", verParts.ToArray()), 36);
     releasedAt = nowIso;
     liveVerified = true;
    } else if (prior != null) {
     if (prior.Price1kUsd > 0m) {
      priceUsd = prior.Price1kUsd;
      priceCny = SdRoundClean(priceUsd * safeFx, 2);
     }
     latestVersion = SdCleanText(prior.LatestVersion, 36);
     releasedAt = SdNormalizeIsoTimestamp(prior.ReleasedAt);
    }
   } else if (string.Equals(spec.Id, "mistral-ocr", StringComparison.Ordinal)) {
    if (okGenAi && genAiInfo.HasMistralOcr && genAiInfo.MistralOcrPrice1kUsd > 0m) {
     priceUsd = genAiInfo.MistralOcrPrice1kUsd;
     priceCny = SdRoundClean(priceUsd * safeFx, 2);
     latestVersion = "ocr $" + priceUsd.ToString("0.##", CultureInfo.InvariantCulture) + "/1k";
     releasedAt = nowIso;
     liveVerified = true;
    } else if (prior != null) {
     if (!string.IsNullOrEmpty(prior.LatestVersion)) {
      latestVersion = SdCleanText(prior.LatestVersion, 36);
      releasedAt = SdNormalizeIsoTimestamp(prior.ReleasedAt);
      if (prior.Price1kUsd > 0m) {
       priceUsd = prior.Price1kUsd;
       priceCny = SdRoundClean(priceUsd * safeFx, 2);
      }
     }
    }
   }

   decimal selfHostCnyMo = 0m;
   string selfHostNote = "";
   if (spec.IsSelfHost) {
    if (string.Equals(spec.SelfHostTier, "vps_1c2g", StringComparison.Ordinal)) {
     selfHostCnyMo = vps1c2gCny;
     selfHostNote = "1C 2G VPS · " + vps1c2gLabel + " 约 ¥" + vps1c2gCny.ToString("0.##", CultureInfo.InvariantCulture) + "/月";
    } else if (string.Equals(spec.SelfHostTier, "vps_2c4g", StringComparison.Ordinal)) {
     selfHostCnyMo = vps2c4gCny;
     selfHostNote = "2C 4G VPS · " + vps2c4gLabel + " 约 ¥" + vps2c4gCny.ToString("0.##", CultureInfo.InvariantCulture) + "/月";
    } else if (string.Equals(spec.SelfHostTier, "gpu_24g", StringComparison.Ordinal)) {
     selfHostCnyMo = gpu24gBatchMo;
     selfHostNote = "24GB GPU · " + gpu24gLabel + " ¥" + gpu24gHr.ToString("0.##", CultureInfo.InvariantCulture) + "/h（按 10h/月批跑估算）";
    }
   }

   bool ffdVerified = SdMatchesFfdHosts(spec, ffdHosts);
   if (!ffdVerified && (ffdHosts == null || ffdHosts.Count == 0) && prior != null) {
    ffdVerified = prior.FfdVerified;
   }

   if (string.Equals(spec.Category, SdCatSearch, StringComparison.Ordinal)) catSearch++;
   else if (string.Equals(spec.Category, SdCatScrape, StringComparison.Ordinal)) catScrape++;
   else if (string.Equals(spec.Category, SdCatDocOcr, StringComparison.Ordinal)) catDocOcr++;

   if (liveVerified) liveVerifiedItems++;
   if (spec.HasFreeTier) freeTierCount++;
   if (spec.IsSelfHost) selfHostCount++;
   if (spec.CnFriendly) cnFriendlyCount++;
   if (spec.McpReady) mcpReadyCount++;

   items.Add(new SearchDocRadarItem {
    id = spec.Id,
    name = spec.Name,
    vendor = spec.Vendor,
    category = spec.Category,
    is_selfhost = spec.IsSelfHost,
    cn_friendly = spec.CnFriendly,
    mcp_ready = spec.McpReady,
    has_free_tier = spec.HasFreeTier,
    free_monthly_units = spec.FreeMonthlyUnits,
    free_quota_note = SdCleanText(spec.FreeQuotaNote, 64),
    unit_label = spec.UnitLabel,
    price_1k_usd = priceUsd,
    price_1k_cny = priceCny,
    latest_version = latestVersion,
    released_at = releasedAt,
    selfhost_cny_mo = selfHostCnyMo,
    selfhost_note = SdCleanText(selfHostNote, 72),
    ffd_verified = ffdVerified,
    live_verified = liveVerified,
    quick_cmd = SdCleanText(spec.QuickCmd, 180),
    pitfall_note = SdCleanText(pitfallNote, 84),
    url = safeUrl
   });
  }

  var payload = new SearchDocRadarPayload {
   updated_at = nowIso,
   usd_cny = safeFx,
   sources = new SearchDocSources {
    crawl4ai_atom = new SearchDocSourceStatus { ok = okCrawl4Ai, detail = okCrawl4Ai ? crawl4aiRel.Version : "" },
    firecrawl_atom = new SearchDocSourceStatus { ok = okFirecrawl, detail = okFirecrawl ? firecrawlRel.Version : "" },
    mineru_atom = new SearchDocSourceStatus { ok = okMinerU, detail = okMinerU ? mineruRel.Version : "" },
    marker_atom = new SearchDocSourceStatus { ok = okMarker, detail = okMarker ? markerRel.Version : "" },
    genai_prices = new SearchDocSourceStatus { ok = okGenAi, detail = okGenAi ? SdCleanText(genAiInfo.Detail, 64) : "" }
   },
   selfhost_refs = new SearchDocSelfHostRefs {
    vps_1c2g_cny_mo = vps1c2gCny,
    vps_1c2g_label = SdCleanText(vps1c2gLabel, 48),
    vps_2c4g_cny_mo = vps2c4gCny,
    vps_2c4g_label = SdCleanText(vps2c4gLabel, 48),
    gpu_24g_cny_hr = gpu24gHr,
    gpu_24g_label = SdCleanText(gpu24gLabel, 48)
   },
   summary = new SearchDocRadarSummary {
    total = items.Count,
    live_sources_ok = liveSourcesOk,
    live_sources_total = 5,
    live_verified_items = liveVerifiedItems,
    free_tier_count = freeTierCount,
    selfhost_count = selfHostCount,
    cn_friendly_count = cnFriendlyCount,
    mcp_ready_count = mcpReadyCount,
    categories = new SearchDocCategoriesSummary {
     search = catSearch,
     scrape = catScrape,
     doc_ocr = catDocOcr
    }
   },
   items = items
  };

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  // Progressive trimmer to guarantee UTF-8 payload <= 26,624 bytes
  if (utf8NoBom.GetByteCount(serialized) > SearchDocMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = SdCleanText(payload.items[i].pitfall_note, 48);
    payload.items[i].free_quota_note = SdCleanText(payload.items[i].free_quota_note, 36);
    payload.items[i].selfhost_note = SdCleanText(payload.items[i].selfhost_note, 42);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > SearchDocMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = SdCleanText(payload.items[i].pitfall_note, 28);
    payload.items[i].free_quota_note = SdCleanText(payload.items[i].free_quota_note, 24);
    payload.items[i].quick_cmd = SdCleanText(payload.items[i].quick_cmd, 96);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > SearchDocMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = "";
    payload.items[i].selfhost_note = SdCleanText(payload.items[i].selfhost_note, 24);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > SearchDocMaxPayloadBytes) {
   return null;
  }

  return serialized;
 }

 static async Task<string> ReadSearchDocBoundedStringAsync(HttpResponseMessage resp, int maxBytes, CancellationToken ct) {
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

 static async Task<string> FetchSearchDocEndpointAsync(HttpClient primary, HttpClient fallback, string url, string accept) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(SearchDocSourceTimeoutSeconds))) {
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
        attemptCts.CancelAfter(TimeSpan.FromSeconds(SearchDocPrimaryAttemptSeconds));
       }
       using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, accept, attemptCts.Token)) {
        if (!resp.IsSuccessStatusCode) {
         if (hasFallback) continue;
         return null;
        }
        return await ReadSearchDocBoundedStringAsync(resp, SearchDocMaxResponseBytes, attemptCts.Token);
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

 static string ReadSearchDocOptionalFile(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   string content = ReadTextReadOnlyShared(path);
   return IsLikelyValidJson(content) ? content : null;
  } catch (Exception) {
   return null;
  }
 }

 internal static async Task<string> BuildSearchDocRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  string vpsRaw = null;
  string gpuRaw = null;
  HashSet<string> ffdHosts = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = ReadSearchDocOptionalFile(Path.Combine(cacheDir, "live-search-doc.json"));
   vpsRaw = ReadSearchDocOptionalFile(Path.Combine(cacheDir, "live-vps-prices.json"));
   gpuRaw = ReadSearchDocOptionalFile(Path.Combine(cacheDir, "live-gpu-prices.json"));
   ffdHosts = SdReadLocalFreeForDevHosts(cacheDir);
  }
  decimal usdCny = ReadSearchDocUsdCny(cacheDir);

  var liveAtoms = new Dictionary<string, SdReleaseInfo>(4, StringComparer.OrdinalIgnoreCase);
  var atomLock = new object();
  SdGenAiExtraction genAiInfo = null;

  var atomEndpoints = new Tuple<string, string, string>[] {
   Tuple.Create("crawl4ai", SdCrawl4AiAtomUrl, "unclecode/crawl4ai"),
   Tuple.Create("firecrawl", SdFirecrawlAtomUrl, "mendableai/firecrawl"),
   Tuple.Create("mineru", SdMinerUAtomUrl, "opendatalab/MinerU"),
   Tuple.Create("marker", SdMarkerAtomUrl, "VikParuchuri/marker")
  };

  using (var gate = new SemaphoreSlim(SearchDocConcurrency, SearchDocConcurrency)) {
   var tasks = new List<Task>(5);
   for (int i = 0; i < atomEndpoints.Length; i++) {
    var ep = atomEndpoints[i];
    tasks.Add(RunThrottledAsync(gate, async () => {
     string xmlRaw = await FetchSearchDocEndpointAsync(primary, fallback, ep.Item2, "application/atom+xml,application/xml,text/xml;q=0.9,*/*;q=0.8");
     if (string.IsNullOrWhiteSpace(xmlRaw)) return;
     var parsed = await Task.Run(() => ParseSearchDocReleaseAtom(xmlRaw, ep.Item3));
     if (parsed != null && parsed.Ok) {
      lock (atomLock) {
       liveAtoms[ep.Item1] = parsed;
      }
     }
    }));
   }

   tasks.Add(RunThrottledAsync(gate, async () => {
    string raw = await FetchSearchDocEndpointAsync(primary, fallback, SdGenAiPricesUrl, ApiAccept);
    if (string.IsNullOrWhiteSpace(raw)) return;
    DateTime nowUtc = DateTime.UtcNow;
    var parsed = await Task.Run(() => ParseSearchDocGenAiPrices(raw, nowUtc));
    if (parsed != null && parsed.Ok) {
     genAiInfo = parsed;
    }
   }));

   await Task.WhenAll(tasks);
  }

  return await Task.Run(() => BuildSearchDocRadarJson(liveAtoms, genAiInfo, vpsRaw, gpuRaw, ffdHosts, existingRaw, usdCny));
 }

 internal static void SaveSearchDocCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid search-doc radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > SearchDocMaxPayloadBytes) {
   throw new InvalidDataException("Search-doc radar cache exceeds 26624 byte limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  Directory.CreateDirectory(cacheDir);
  string livePath = Path.Combine(cacheDir, "live-search-doc.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncSearchDocRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-search-doc.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, SearchDocRadarTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["search-doc.jsonState"] = "ok";
    data["search-doc.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm");
   }
   return;
  }

  try {
   string payload = await BuildSearchDocRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > SearchDocMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["search-doc.jsonState"] = "error"; }
    }
    return;
   }
   SaveLiveCache("search-doc.json", payload);
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["search-doc.jsonState"] = "error"; }
   }
  }
 }
}
