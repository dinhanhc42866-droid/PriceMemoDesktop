using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

partial class PriceMemoLive {
 static readonly Regex mdComment3Regex = new Regex(@"<!---[\s\S]*?--->", RegexOptions.Compiled, TimeSpan.FromMilliseconds(1500));
 static readonly Regex mdComment2Regex = new Regex(@"<!--[\s\S]*?-->", RegexOptions.Compiled, TimeSpan.FromMilliseconds(1500));
 static readonly Regex mdDetailsRegex = new Regex(@"<details\b[^>]*>|<\/details>|<summary\b[^>]*>|<\/summary>", RegexOptions.IgnoreCase | RegexOptions.Compiled, TimeSpan.FromMilliseconds(1500));
 static readonly Regex mdBrRegex = new Regex(@"<br\s*/?>", RegexOptions.IgnoreCase | RegexOptions.Compiled, TimeSpan.FromMilliseconds(1500));
 static readonly Regex mdImgRegex = new Regex(@"!\[[^\]]*\]\([^)]+\)", RegexOptions.Compiled, TimeSpan.FromMilliseconds(1500));
 static readonly Regex mdLinkHttpRegex = new Regex(@"\[([^\]]+)\]\((https?://[^)\s]+)\)", RegexOptions.Compiled, TimeSpan.FromMilliseconds(1500));
 static readonly Regex mdLinkAnchorRegex = new Regex(@"\[([^\]]+)\]\(#[^)]+\)", RegexOptions.Compiled, TimeSpan.FromMilliseconds(1500));
 static readonly Regex mdBoldRegex = new Regex(@"\*\*([^*]+)\*\*", RegexOptions.Compiled, TimeSpan.FromMilliseconds(1500));
 static readonly Regex mdCodeRegex = new Regex(@"`([^`]+)`", RegexOptions.Compiled, TimeSpan.FromMilliseconds(1500));
 static readonly Regex mdQuoteRegex = new Regex(@"(?m)^>\s?", RegexOptions.Compiled, TimeSpan.FromMilliseconds(1500));
 static readonly Regex mdRuleRegex = new Regex(@"(?m)^---+\s*$", RegexOptions.Compiled, TimeSpan.FromMilliseconds(1500));
 static readonly Regex mdBlankLinesRegex = new Regex(@"\n{3,}", RegexOptions.Compiled, TimeSpan.FromMilliseconds(1500));

 static readonly Regex extraSkipTitleRegex = new Regex("求购|求推荐|求助|收一|出一|破甲|绕过|注册机|撞库|接码|批量注册", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex extraVpnRegex = new Regex("(?i)VPN|机场|免费节点", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex extraServerRegex = new Regex(@"(?i)VPS|[0-9]+C[0-9]+G|虚拟机|服务器|主机|云电脑|云桌面|hosting|dedicated|KVM|compute|\bservers?\b|seedbox|storage\s*box", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex extraOfferRegex = new Regex(@"(?i)免费|福利|优惠|白嫖|限免|试用|折扣|特价|促销|赠送|羊毛|抽奖|giveaway|\bfree\b|deal|sale|discount|coupon|\$\d|[€£]\s*\d|\d+(?:\.\d+)?\s*[€£]", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex extraPaidTagRegex = new Regex(@"(?i)\$\d|[€£]\s*\d|\d+(?:\.\d+)?\s*[€£]|优惠码|折扣|付费|\d元|\d折|\d+%", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex extraFreeTagRegex = new Regex(@"(?i)免费|白嫖|限免|\bfree (vps|vpn|hosting|trial)\b", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex extraDomainRegex = new Regex("(?i)domain|域名", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex extraAiRegex = new Regex("(?i)AI|GPT|模型", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));

 static readonly Regex dirItemRegex = new Regex(@"^\s*[-*]\s+\[([^\]]+)\]\((https://[^\s)]+)\)\s*[-–—:]\s*(.+)", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex dirDiscontinuedRegex = new Regex("(?i)discontinued|no longer free|shut down", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));

 static readonly Regex v2exSkipTitleRegex = new Regex(@"求购|求助|求推荐|求解|收一|出一|出二手|北京出|上海出|深圳出|杭州出|广州出|自提|顺丰|闲鱼|显示器|显卡|主板|内存条|固态硬盘|耳机|手机壳|水果|柿饼|苹果醋|茶叶|护肤|化妆品|租房|招租|合租房|招聘|内推|破甲|绕过|注册机|撞库|接码|批量注册", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex v2exTechRegex = new Regex(@"(?i)VPS|云服务器|服务器|主机|机房|CN2|KVM|带宽|流量|代理|机场|VPN|节点|AI|GPT|Claude|Gemini|DeepSeek|LLM|API|中转|额度|Token|域名|SSL|CDN|OSS|对象存储|数据库|GitHub|开发|工具|软件|App|插件|订阅|会员|SaaS|云端|算力|GPU", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex v2exOfferRegex = new Regex(@"(?i)免费|白嫖|限免|试用|体验|赠送|送|福利|优惠|折扣|特价|促销|抽奖|羊毛|鸡蛋|兑换码|优惠码|返现|月付|年付|\$\d|\d元|\d折|\bfree\b|coupon|promo|deal", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex v2exVpsTitleRegex = new Regex(@"(?i)VPS|服务器|主机|年付|月付|续费|推荐|测评|线路", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex v2exFreeTitleRegex = new Regex(@"(?i)送|免费|邀请码|兑换码|会员|激活码|软件|工具|AI|API", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex v2exVpnRegex = new Regex(@"(?i)VPN|机场|代理|节点|专线|梯子", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex v2exServerRegex = new Regex(@"(?i)VPS|云服务器|服务器|主机|机房|KVM|CN2|带宽|算力|GPU", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex v2exAiRegex = new Regex(@"(?i)\b(AI|GPT|Claude|Gemini|DeepSeek|LLM|API|Token|Codex|Cursor|Grok)\b|中转站|模型额度|大模型", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex v2exDomainRegex = new Regex(@"(?i)域名|domain|DNS", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex v2exFreeTagRegex = new Regex(@"(?i)免费|白嫖|限免|赠送|送\s*\$?\d+|领鸡蛋|试用|体验额度|(?<!\d)0\s*元", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex v2exPaidTagRegex = new Regex(@"(?i)\$\d|优惠码|折扣|月付|年付|\d元|\d折", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));

 static readonly Regex llmMdLinkRegex = new Regex(@"\[[^\]]+\]\((https://[^)\s]+)\)", RegexOptions.Compiled, TimeSpan.FromMilliseconds(1500));
 static readonly Regex llmRawLinkRegex = new Regex(@"(https://[^\s)`""'<>]+)", RegexOptions.Compiled, TimeSpan.FromMilliseconds(1500));
 static readonly Regex llmNormKeyRegex = new Regex(@"[\s\p{P}（()）]+", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex llmGlobalHeaderRegex = new Regex(@"^###\s+\[([^\]]+)\]\((https://[^)\s]+)\)", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));

 static readonly Regex hnSkipTitleRegex = new Regex(@"(?i)\b(game|mmo|chess|sudoku|puzzle|recipe|dating|brainrot|questionnaire|astrology)\b", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex hnRelevantRegex = new Regex(@"(?i)\b(free|open[- ]?source|self[- ]?hosted|tier|api|vps|cloud|hosting|llm|ai|gpu|database|postgres|redis|domain|dns|vpn|proxy|credit|credits|grant|tool|cli|server|dev|deploy|cdn|storage|email|smtp)\b", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex hnFreeIntentRegex = new Regex(@"(?i)\b(free|tier|open[- ]?source|self[- ]?hosted|credits?|grant|forever|zero[- ]?cost)\b", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex hnAiRegex = new Regex(@"(?i)\b(AI|LLM|GPT|Claude|Gemini|OpenAI|Model|Agent|MCP|Inference|Token)\b", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex hnServerRegex = new Regex(@"(?i)\b(VPS|Cloud|Server|Hosting|Deploy|Docker|Kubernetes|VM|Compute|Database|CDN|Storage)\b", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex hnVpnRegex = new Regex(@"(?i)\b(VPN|Proxy|WireGuard|Tunnel|Mesh)\b", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex hnDomainRegex = new Regex(@"(?i)\b(Domain|DNS|SSL|TLS)\b", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex hnFreeTagRegex = new Regex(@"(?i)\bfree\s+(tier|api|vps|hosting|cloud|plan)\b|\bopen[- ]?source\b", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));

 static readonly Regex oschinaRelevantRegex = new Regex(@"(?i)开源|免费|限免|发布|工具|框架|模型|AI|LLM|Agent|CLI|API|云|服务器|数据库|插件|自托管|优惠|赠送|开放", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex oschinaAiRegex = new Regex(@"(?i)AI|LLM|GPT|Claude|Gemini|DeepSeek|Qwen|大模型|智能体|Agent|MCP", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex oschinaServerRegex = new Regex(@"(?i)云|服务器|VPS|Linux|Docker|K8s|数据库|自托管|部署", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex oschinaVpnRegex = new Regex(@"(?i)VPN|组网|内网穿透|代理", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex oschinaFreeTagRegex = new Regex(@"(?i)免费|限免|开源", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));

 static readonly Regex appinnSkipRegex = new Regex(@"严重漏洞|请尽快升级|关闭.*天后", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex appinnRelevantRegex = new Regex(@"(?i)免费|开源|限免|工具|软件|应用|App|插件|扩展|自托管|组网|同步|AI|效率|桌面|便携|下载", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex appinnVpnRegex = new Regex(@"(?i)VPN|组网|Tailscale|EasyTier|穿透|代理", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex appinnAiRegex = new Regex(@"(?i)\bAI\b|LLM|GPT|Claude|Gemini|大模型|语音转文字", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex appinnServerRegex = new Regex(@"(?i)服务器|自托管|NAS|Docker|VPS|云", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex appinnFreeTagRegex = new Regex(@"(?i)免费|开源|限免", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex rssTzAbbrevRegex = new Regex(@"(?i)\s+(?<tz>CST|EST|EDT|PST|PDT|GMT|UTC)\s*$", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));

 static readonly string[] RssDateFallbackFormats = {
  "ddd, d MMM yyyy HH:mm:ss zzz",
  "ddd, dd MMM yyyy HH:mm:ss zzz",
  "d MMM yyyy HH:mm:ss zzz",
  "dd MMM yyyy HH:mm:ss zzz",
  "ddd, d MMM yyyy HH:mm zzz",
  "d MMM yyyy HH:mm zzz",
  "yyyy-MM-dd HH:mm:ss zzz"
 };

 internal static bool IsHostOrSubdomain(string host, string domain) {
  if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(domain)) return false;
  string h = host.Trim().TrimEnd('.');
  string d = domain.Trim().TrimStart('.').TrimEnd('.');
  if (h.Length == 0 || d.Length == 0 || h[0] == '.') return false;
  return string.Equals(h, d, StringComparison.OrdinalIgnoreCase)
   || (h.Length > d.Length + 1 && h.EndsWith("." + d, StringComparison.OrdinalIgnoreCase));
 }

 internal static bool TryParseRssDate(string raw, out DateTimeOffset dt) {
  dt = default(DateTimeOffset);
  if (string.IsNullOrWhiteSpace(raw)) return false;
  string s = raw.Trim();
  if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out dt)) {
   return true;
  }
  var m = rssTzAbbrevRegex.Match(s);
  if (m.Success) {
   string offset = null;
   switch (m.Groups["tz"].Value.ToUpperInvariant()) {
    case "CST": offset = "+08:00"; break;
    case "EST": offset = "-05:00"; break;
    case "EDT": offset = "-04:00"; break;
    case "PST": offset = "-08:00"; break;
    case "PDT": offset = "-07:00"; break;
    case "GMT":
    case "UTC": offset = "+00:00"; break;
   }
   if (offset != null) {
    string normalized = s.Substring(0, m.Index) + " " + offset;
    if (DateTimeOffset.TryParse(normalized, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out dt)) {
     return true;
    }
    if (DateTimeOffset.TryParseExact(normalized, RssDateFallbackFormats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out dt)) {
     return true;
    }
   }
  }
  return false;
 }

 static readonly string[] names = {
  "NodeSeek",
  "LowEndTalk",
  "LowEndBox",
  "Free for Dev",
  "V2EX 优惠",
  "Free LLM API",
  "HN 开发者福利",
  "开源中国限免",
  "小众免费软件",
  "LowEndSpirit"
 };

 static readonly string[] endpoints = {
  "https://rss.nodeseek.com/",
  "https://lowendtalk.com/categories/offers/feed.rss",
  "https://lowendbox.com/feed/",
  "https://raw.githubusercontent.com/ripienaar/free-for-dev/master/README.md",
  "https://www.v2ex.com/api/topics/show.json?node_name=promotions",
  "https://raw.githubusercontent.com/CYBIRD-D/FREE-LLM-API-Provider/main/README.zh-CN.md",
  "https://hn.algolia.com/api/v1/search_by_date?tags=story&query=free%20tier&restrictSearchableAttributes=title&hitsPerPage=30",
  "https://www.oschina.net/news/rss",
  "https://www.appinn.com/feed/",
  "https://lowendspirit.com/categories/offers/feed.rss"
 };

 static readonly string[] v2exEndpoints = {
  "https://www.v2ex.com/api/topics/show.json?node_name=promotions",
  "https://www.v2ex.com/api/topics/show.json?node_name=vps",
  "https://www.v2ex.com/api/topics/show.json?node_name=free"
 };

 const string freeLlmCnEndpoint = "https://raw.githubusercontent.com/CYBIRD-D/FREE-LLM-API-Provider/main/README.zh-CN.md";
 const string freeLlmGlobalEndpoint = "https://raw.githubusercontent.com/archive-of-deleted-repositories/cheahjs__free-llm-api-resources/main/README.md";
 const string freeLlmModelsEndpoint = "https://raw.githubusercontent.com/luongnv89/free-llm-models/main/web/public/free_models.json";

 static readonly string[] hnFreeEndpoints = {
  "https://hn.algolia.com/api/v1/search_by_date?tags=story&query=free%20tier&restrictSearchableAttributes=title&hitsPerPage=30",
  "https://hn.algolia.com/api/v1/search_by_date?tags=story&query=free%20API&restrictSearchableAttributes=title&hitsPerPage=30",
  "https://hn.algolia.com/api/v1/search_by_date?tags=story&query=free%20VPS&restrictSearchableAttributes=title&hitsPerPage=30",
  "https://hn.algolia.com/api/v1/search_by_date?tags=story&query=free&restrictSearchableAttributes=title&numericFilters=points%3E5&hitsPerPage=40"
 };

 readonly Dictionary<string, string> sources = new Dictionary<string, string>();
 string freeETag;

 static bool IsDirectorySite(string site) {
  return site == names[3] || site == names[5];
 }

 static string Clean(string s, int max) {
  s = Plain(s);
  return s.Length <= max ? s : s.Substring(0, max);
 }

 static string CleanMarkdown(string md, int max) {
  if (string.IsNullOrEmpty(md)) return "";
  string t = md.Replace("\r", "");
  t = mdComment3Regex.Replace(t, "");
  t = mdComment2Regex.Replace(t, "");
  t = mdDetailsRegex.Replace(t, "\n");
  t = mdBrRegex.Replace(t, "\n");
  t = mdImgRegex.Replace(t, "");
  t = mdLinkHttpRegex.Replace(t, "$1 ($2)");
  t = mdLinkAnchorRegex.Replace(t, "$1");
  t = mdBoldRegex.Replace(t, "$1");
  t = mdCodeRegex.Replace(t, "$1");
  t = mdQuoteRegex.Replace(t, "");
  t = mdRuleRegex.Replace(t, "");
  t = mdBlankLinesRegex.Replace(t, "\n\n").Trim();
  return t.Length <= max ? t : t.Substring(0, max) + "\n[余下内容见原仓库]";
 }

 class V2exMember {
  public string username { get; set; }
 }

 class V2exNode {
  public string name { get; set; }
  public string title { get; set; }
 }

 class V2exTopic {
  public long id { get; set; }
  public string title { get; set; }
  public string url { get; set; }
  public string content { get; set; }
  public string content_rendered { get; set; }
  public long created { get; set; }
  public int replies { get; set; }
  public V2exMember member { get; set; }
  public V2exNode node { get; set; }
 }

 class HnHit {
  public string objectID { get; set; }
  public string title { get; set; }
  public string url { get; set; }
  public string author { get; set; }
  public string story_text { get; set; }
  public string created_at { get; set; }
  public long created_at_i { get; set; }
  public int? points { get; set; }
  public int? num_comments { get; set; }
 }

 class HnResponse {
  public HnHit[] hits { get; set; }
 }

 internal static List<Post> ExtraFeed(string xml, int i, out int count) {
  XDocument doc;
  using (var sr = new StringReader(xml))
  using (var r = XmlReader.Create(sr, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 6000000 })) doc = XDocument.Load(r);
  var entries = doc.Descendants().Where(v => v.Name.LocalName == "item" || v.Name.LocalName == "entry").Take(100).ToList();
  count = entries.Count;
  if (entries.Count == 0) throw new InvalidDataException();
  var a = new List<Post>();
  var allowedHosts = new Dictionary<int, string> {
   { 0, "nodeseek.com" },
   { 1, "lowendtalk.com" },
   { 2, "lowendbox.com" },
   { 9, "lowendspirit.com" }
  };
  string allowedHost;
  if (!allowedHosts.TryGetValue(i, out allowedHost)) throw new ArgumentOutOfRangeException("i");
  foreach (var item in entries) {
   Func<string, string> field = k => item.Elements().Where(x => x.Name.LocalName == k).Select(x => x.Value).FirstOrDefault() ?? "";
   string url = field("link").Trim();
   if (url == "") url = item.Elements().Where(x => x.Name.LocalName == "link").Select(x => (string)x.Attribute("href")).FirstOrDefault();
   Uri u;
   if (!TryParseHttpsUri(url, out u) || (!string.Equals(u.Host, "www." + allowedHost, StringComparison.OrdinalIgnoreCase) && !string.Equals(u.Host, allowedHost, StringComparison.OrdinalIgnoreCase))) continue;
   string title = Clean(field("title"), 160);
   if (title == "" || extraSkipTitleRegex.IsMatch(title)) continue;
   string full = field("encoded");
   if (full == "") full = field("content");
   string body = Clean(full == "" ? field("description") + field("summary") : full, 7000);
   string text = title + " " + string.Join(" ", item.Elements("category").Select(x => x.Value));
   bool vpn = extraVpnRegex.IsMatch(text);
   bool server = extraServerRegex.IsMatch(text);
   bool offer = extraOfferRegex.IsMatch(text);
   if (!offer && !((i == 1 || i == 9) && (server || vpn))) continue;
   DateTimeOffset dt;
   if (!TryParseRssDate(field("pubDate") != "" ? field("pubDate") : field("published") != "" ? field("published") : field("updated"), out dt)) continue;
   string tag = extraPaidTagRegex.IsMatch(title) ? "优惠 / 付费" : extraFreeTagRegex.IsMatch(title) ? "原帖称免费" : "福利线索";
   string kind = vpn ? "VPN" : server ? "服务器" : extraDomainRegex.IsMatch(title) ? "域名" : extraAiRegex.IsMatch(title) ? "AI" : "其他福利";
   a.Add(new Post { site = names[i], kind = kind, tag = tag, author = Clean(field("creator") + field("author"), 60), url = u.AbsoluteUri, title = title, time = (long)(dt.UtcDateTime - new DateTime(1970, 1, 1)).TotalMilliseconds, body = body == "" ? "订阅源仅包含标题，请打开原站查看内容。" : body, brief = full == "" || full.Length > 7000 });
  }
  return a;
 }

 internal static List<Post> DirectoryFeed(string md) {
  var a = new List<Post>();
  string section = "";
  var sections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
   { "Major Cloud Providers", "云平台" },
   { "IaaS", "云平台" },
   { "Generative AI", "AI" },
   { "Domain", "域名" },
   { "DNS", "域名" },
   { "PaaS", "部署" },
   { "Web Hosting", "部署" },
   { "Managed Data Services", "数据库" },
   { "Authentication, Authorization and User Management", "认证与安全" },
   { "Authentication, Authorization, and User Management", "认证与安全" },
   { "Monitoring", "监控运维" },
   { "CDN and Protection", "CDN与加速" },
   { "Storage and Media Processing", "存储与媒体" },
   { "Email", "邮件服务" },
   { "CI / CD", "CI/CD" },
   { "CI and CD", "CI/CD" }
  };
  var cappedKinds = new HashSet<string>(StringComparer.Ordinal) {
   "认证与安全",
   "监控运维",
   "CDN与加速",
   "存储与媒体",
   "邮件服务",
   "CI/CD"
  };
  const int maxItemsPerNewSection = 20;
  var sectionCounts = new Dictionary<string, int>(StringComparer.Ordinal);
  var seenUrls = new HashSet<string>(StringComparer.Ordinal);
  foreach (string rawLine in md.Split('\n')) {
   string line = rawLine.TrimEnd('\r');
   if (line.StartsWith("## ")) { section = line.Substring(3).Trim(); continue; }
   string kind;
   if (!sections.TryGetValue(section, out kind)) continue;
   bool isCapped = cappedKinds.Contains(kind);
   int currentCount = 0;
   if (isCapped) {
    sectionCounts.TryGetValue(kind, out currentCount);
    if (currentCount >= maxItemsPerNewSection) continue;
   }
   var m = dirItemRegex.Match(line);
   if (!m.Success) continue;
   Uri u;
   if (!TryParseHttpsUri(m.Groups[2].Value, out u)) continue;
   string desc = Clean(m.Groups[3].Value, 1800);
   if (dirDiscontinuedRegex.IsMatch(desc)) continue;
   if (!seenUrls.Add(u.AbsoluteUri)) continue;
   if (isCapped) sectionCounts[kind] = currentCount + 1;
   a.Add(new Post { site = names[3], title = Clean(m.Groups[1].Value, 120), url = u.AbsoluteUri, kind = kind, tag = "免费层 / 有限制", body = desc, author = section, brief = true, time = 0 });
  }
  if (a.Count < 10) throw new InvalidDataException();
  return a;
 }

 static List<Post> ParseV2exTopics(IEnumerable<V2exTopic> topics, out int count) {
  var all = topics.Where(t => t != null && !string.IsNullOrWhiteSpace(t.title)).ToList();
  count = all.Count;
  var result = new List<Post>();
  var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  foreach (var t in all) {
   string url = (t.url ?? "").Trim();
   if (url == "" && t.id > 0) url = "https://www.v2ex.com/t/" + t.id;
   Uri u;
   if (!TryParseHttpsUri(url, out u) || (!string.Equals(u.Host, "www.v2ex.com", StringComparison.OrdinalIgnoreCase) && !string.Equals(u.Host, "v2ex.com", StringComparison.OrdinalIgnoreCase))) continue;
   if (!seen.Add(u.AbsoluteUri)) continue;
   string title = Clean(t.title, 160);
   if (title.Length < 4) continue;
   if (v2exSkipTitleRegex.IsMatch(title)) continue;
   string nodeName = t.node != null ? (t.node.name ?? "").ToLowerInvariant() : "";
   string rawBody = !string.IsNullOrWhiteSpace(t.content_rendered) ? t.content_rendered : (t.content ?? "");
   string body = Clean(rawBody, 7000);
   string combined = title + " " + (body.Length > 400 ? body.Substring(0, 400) : body);
   bool isTech = v2exTechRegex.IsMatch(combined);
   bool isOffer = v2exOfferRegex.IsMatch(combined);
   if (nodeName == "vps") {
    if (!isOffer && !v2exVpsTitleRegex.IsMatch(title)) continue;
   } else if (nodeName == "free") {
    if (!isTech && !v2exFreeTitleRegex.IsMatch(title)) continue;
   } else {
    if (!isTech || !isOffer) continue;
   }
   if (t.created <= 0) continue;
   bool vpn = v2exVpnRegex.IsMatch(combined);
   bool server = v2exServerRegex.IsMatch(combined);
   bool ai = v2exAiRegex.IsMatch(combined);
   bool domain = v2exDomainRegex.IsMatch(title);
   string kind = vpn ? "VPN" : ai ? "AI" : server ? "服务器" : domain ? "域名" : "其他福利";
   string tag = v2exFreeTagRegex.IsMatch(title) ? "原帖称免费" : v2exPaidTagRegex.IsMatch(title) ? "优惠 / 付费" : "福利线索";
   string author = t.member != null ? Clean(t.member.username, 60) : "";
   string nodeLabel = t.node != null && !string.IsNullOrWhiteSpace(t.node.title) ? ("[" + t.node.title + "] ") : "";
   string finalBody = body == "" ? "原帖正文为空，请打开 V2EX 查看详情。" : (nodeLabel + body);
   result.Add(new Post {
    site = names[4],
    kind = kind,
    tag = tag,
    author = author,
    url = u.AbsoluteUri,
    title = title,
    time = t.created * 1000L,
    body = finalBody,
    brief = body == "" || rawBody.Length > 7000
   });
  }
  return result;
 }

 internal static void ParseFreeLlmCnMarkdown(string md, List<Post> output, HashSet<string> seenKeys) {
  if (string.IsNullOrEmpty(md)) return;
  string section = "";
  string currentTitle = null;
  var buf = new StringBuilder();
  Action flush = () => {
   if (string.IsNullOrWhiteSpace(currentTitle)) return;
   string name = currentTitle.Trim();
   if (name.Contains("~~") || name.Contains("已停止") || name.Contains("已取消") || name.Contains("价格表")) return;
   string bodyMd = buf.ToString();
   var linkMatch = llmMdLinkRegex.Match(bodyMd);
   if (!linkMatch.Success) linkMatch = llmRawLinkRegex.Match(bodyMd);
   if (!linkMatch.Success) return;
   Uri u;
   if (!TryParseHttpsUri(linkMatch.Groups[1].Value.TrimEnd('.', ',', '；', '。'), out u)) return;
   string normKey = llmNormKeyRegex.Replace(name.ToLowerInvariant(), "");
   string hostKey = u.Host.ToLowerInvariant() + u.AbsolutePath.TrimEnd('/').ToLowerInvariant();
   string uKey = "u:" + hostKey;
   string nKey = "n:" + normKey;
   if (seenKeys.Contains(uKey) || seenKeys.Contains(nKey)) return;
   string body = CleanMarkdown(bodyMd, 2600);
   if (body.Length < 15) return;
   seenKeys.Add(uKey);
   seenKeys.Add(nKey);
   output.Add(new Post {
    site = names[5],
    title = Clean(name, 120),
    url = u.AbsoluteUri,
    kind = "AI",
    tag = "免费层 / 有限制",
    author = section,
    body = body,
    brief = false,
    time = 0
   });
  };

  foreach (string rawLine in md.Split('\n')) {
   string line = rawLine.TrimEnd('\r');
   if (line.StartsWith("## ")) {
    flush();
    currentTitle = null;
    buf.Length = 0;
    string sec = line.Substring(3).Trim();
    section = (sec.Contains("中国大陆") || sec.Contains("国际平台")) ? sec : "";
    continue;
   }
   if (string.IsNullOrEmpty(section)) continue;
   if (line.StartsWith("### ")) {
    flush();
    currentTitle = line.Substring(4).Trim();
    buf.Length = 0;
    continue;
   }
   if (currentTitle != null) {
    buf.AppendLine(line);
   }
  }
  flush();
 }

 internal static void ParseFreeLlmGlobalMarkdown(string md, List<Post> output, HashSet<string> seenKeys) {
  if (string.IsNullOrEmpty(md)) return;
  string section = "";
  string currentTitle = null;
  string currentUrl = null;
  var buf = new StringBuilder();
  Action flush = () => {
   if (string.IsNullOrWhiteSpace(currentTitle) || string.IsNullOrWhiteSpace(currentUrl)) return;
   Uri u;
   if (!TryParseHttpsUri(currentUrl, out u)) return;
   string cleanTitle = Clean(currentTitle, 120);
   string normKey = llmNormKeyRegex.Replace(cleanTitle.ToLowerInvariant(), "");
   string hostKey = u.Host.ToLowerInvariant() + u.AbsolutePath.TrimEnd('/').ToLowerInvariant();
   string uKey = "u:" + hostKey;
   string nKey = "n:" + normKey;
   if (seenKeys.Contains(uKey) || seenKeys.Contains(nKey)) return;
   seenKeys.Add(uKey);
   seenKeys.Add(nKey);
   string body = CleanMarkdown(buf.ToString(), 2400);
   if (body.Length < 10) body = section + " - 免费大模型 API 推理平台，详见官方控制台。";
   output.Add(new Post {
    site = names[5],
    title = cleanTitle,
    url = u.AbsoluteUri,
    kind = "AI",
    tag = section.IndexOf("trial", StringComparison.OrdinalIgnoreCase) >= 0 ? "免费试用额度" : "免费层 / 有限制",
    author = section,
    body = body,
    brief = false,
    time = 0
   });
  };

  foreach (string rawLine in md.Split('\n')) {
   string line = rawLine.TrimEnd('\r');
   if (line.StartsWith("## ")) {
    flush();
    currentTitle = null;
    currentUrl = null;
    buf.Length = 0;
    string sec = line.Substring(3).Trim();
    section = (sec.IndexOf("Free Providers", StringComparison.OrdinalIgnoreCase) >= 0 || sec.IndexOf("trial credits", StringComparison.OrdinalIgnoreCase) >= 0) ? sec : "";
    continue;
   }
   if (string.IsNullOrEmpty(section)) continue;
   var hm = llmGlobalHeaderRegex.Match(line);
   if (hm.Success) {
    flush();
    currentTitle = hm.Groups[1].Value.Trim();
    currentUrl = hm.Groups[2].Value.Trim();
    buf.Length = 0;
    continue;
   }
   if (currentTitle != null) {
    buf.AppendLine(line);
   }
  }
  flush();
 }

 sealed class FreeLlmProviderMeta {
  public string Id;
  public string DisplayName;
  public string BaseUrl;
  public string ApiKeySignupUrl;
  public string DocsUrl;
  public string OpenAiCompatibleBaseUrl;
  public string Notes;
  public int Order;
 }

 sealed class FreeLlmModelItem {
  public string Id;
  public string Name;
  public string ProviderId;
  public string ProviderName;
  public long ContextLength;
  public long MaxCompletionTokens;
  public string RateLimit;
  public string Modality;
  public string Url;
 }

 sealed class DomesticFreeLlmSeed {
  public string Title;
  public string Url;
  public string Body;
  public string[] Aliases;
 }

 static bool TryParseHttpsUri(string raw, out Uri uri) {
  uri = null;
  if (string.IsNullOrWhiteSpace(raw)) return false;
  Uri u;
  if (!Uri.TryCreate(raw.Trim(), UriKind.Absolute, out u)) return false;
  if (!string.Equals(u.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) || u.IsLoopback || !string.IsNullOrEmpty(u.UserInfo)) return false;
  uri = u;
  return true;
 }

 static string ReadJsonString(Dictionary<string, object> dict, params string[] keys) {
  if (dict == null || keys == null) return "";
  for (int k = 0; k < keys.Length; k++) {
   object val;
   if (dict.TryGetValue(keys[k], out val) && val != null) {
    string s = Convert.ToString(val, CultureInfo.InvariantCulture);
    if (!string.IsNullOrWhiteSpace(s)) return s.Trim();
   }
  }
  return "";
 }

 static long ReadJsonLong(Dictionary<string, object> dict, params string[] keys) {
  if (dict == null || keys == null) return 0L;
  for (int k = 0; k < keys.Length; k++) {
   object val;
   if (!dict.TryGetValue(keys[k], out val) || val == null) continue;
   if (val is int) return (int)val;
   if (val is long) return (long)val;
   if (val is double) return (long)(double)val;
   if (val is decimal) return (long)(decimal)val;
   long parsed;
   if (long.TryParse(Convert.ToString(val, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed)) return parsed;
  }
  return 0L;
 }

 static string ReadJsonRateLimit(Dictionary<string, object> dict) {
  string direct = ReadJsonString(dict, "rateLimit", "rate_limit");
  if (!string.IsNullOrEmpty(direct)) return direct;
  object perReqObj;
  if (dict != null && dict.TryGetValue("per_request_limits", out perReqObj)) {
   var perReq = perReqObj as Dictionary<string, object>;
   if (perReq != null && perReq.Count > 0) {
    var parts = new List<string>();
    foreach (var kv in perReq) {
     if (kv.Value != null) parts.Add(kv.Key + "=" + Convert.ToString(kv.Value, CultureInfo.InvariantCulture));
    }
    if (parts.Count > 0) return string.Join(", ", parts);
   }
  }
  return "";
 }

 static string FormatContextTokens(long tokens) {
  if (tokens <= 0) return "";
  if (tokens % 1048576L == 0) return (tokens / 1048576L).ToString(CultureInfo.InvariantCulture) + "M";
  if (tokens >= 1000000L) return (tokens / 1000000.0).ToString("0.##", CultureInfo.InvariantCulture) + "M";
  if (tokens % 1024L == 0 && tokens >= 1024L) return (tokens / 1024L).ToString(CultureInfo.InvariantCulture) + "K";
  if (tokens >= 1000L) return (tokens / 1000.0).ToString("0.#", CultureInfo.InvariantCulture) + "K";
  return tokens.ToString(CultureInfo.InvariantCulture);
 }

 internal static void ParseFreeLlmModelsJson(string json, List<Post> output, HashSet<string> seenKeys) {
  if (string.IsNullOrWhiteSpace(json) || output == null) return;
  if (seenKeys == null) seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  object parsed;
  try {
   parsed = Codec().DeserializeObject(json);
  } catch (Exception) {
   return;
  }
  var root = parsed as Dictionary<string, object>;
  object[] rawModels = null;
  string fetchedAt = "";
  var providerMap = new Dictionary<string, FreeLlmProviderMeta>(StringComparer.OrdinalIgnoreCase);

  if (root != null) {
   fetchedAt = ReadJsonString(root, "fetchedAt", "updatedAt");
   object provObj;
   if (root.TryGetValue("providers", out provObj)) {
    var provArr = provObj as object[];
    if (provArr != null) {
     for (int idx = 0; idx < provArr.Length; idx++) {
      var pd = provArr[idx] as Dictionary<string, object>;
      if (pd == null) continue;
      string pid = ReadJsonString(pd, "id", "providerId", "provider");
      if (string.IsNullOrEmpty(pid)) continue;
      providerMap[pid] = new FreeLlmProviderMeta {
       Id = pid,
       DisplayName = ReadJsonString(pd, "displayName", "name", "providerName"),
       BaseUrl = ReadJsonString(pd, "baseUrl", "url"),
       ApiKeySignupUrl = ReadJsonString(pd, "apiKeySignupUrl", "consoleUrl"),
       DocsUrl = ReadJsonString(pd, "docsUrl"),
       OpenAiCompatibleBaseUrl = ReadJsonString(pd, "openaiCompatibleBaseUrl"),
       Notes = ReadJsonString(pd, "notes"),
       Order = idx
      };
     }
    }
   }
   object modelsObj;
   if (root.TryGetValue("models", out modelsObj)) rawModels = modelsObj as object[];
  } else {
   rawModels = parsed as object[];
  }

  if (rawModels == null || rawModels.Length == 0) return;

  var grouped = new Dictionary<string, List<FreeLlmModelItem>>(StringComparer.OrdinalIgnoreCase);
  for (int idx = 0; idx < rawModels.Length; idx++) {
   var md = rawModels[idx] as Dictionary<string, object>;
   if (md == null) continue;
   string id = ReadJsonString(md, "id", "canonical_slug");
   string name = ReadJsonString(md, "name");
   if (string.IsNullOrEmpty(id) && string.IsNullOrEmpty(name)) continue;
   if (string.IsNullOrEmpty(name)) name = id;
   if (string.IsNullOrEmpty(id)) id = name;
   string pid = ReadJsonString(md, "providerId", "provider");
   if (string.IsNullOrEmpty(pid)) pid = "unknown";
   string pName = ReadJsonString(md, "providerName", "provider_name");
   long ctx = ReadJsonLong(md, "context_length", "contextWindow", "context_window");
   long maxOut = 0L;
   object topProvObj;
   if (md.TryGetValue("top_provider", out topProvObj)) {
    var topProv = topProvObj as Dictionary<string, object>;
    if (topProv != null) {
     if (ctx <= 0L) ctx = ReadJsonLong(topProv, "context_length", "contextWindow");
     maxOut = ReadJsonLong(topProv, "max_completion_tokens", "maxOutputTokens");
    }
   }
   string modality = "";
   object archObj;
   if (md.TryGetValue("architecture", out archObj)) {
    var arch = archObj as Dictionary<string, object>;
    if (arch != null) modality = ReadJsonString(arch, "modality");
   }
   string rateLimit = ReadJsonRateLimit(md);
   string modelUrl = ReadJsonString(md, "url", "sourceUrl");

   List<FreeLlmModelItem> bucket;
   if (!grouped.TryGetValue(pid, out bucket)) {
    bucket = new List<FreeLlmModelItem>();
    grouped[pid] = bucket;
   }
   bucket.Add(new FreeLlmModelItem {
    Id = id,
    Name = name,
    ProviderId = pid,
    ProviderName = pName,
    ContextLength = ctx,
    MaxCompletionTokens = maxOut,
    RateLimit = rateLimit,
    Modality = modality,
    Url = modelUrl
   });
  }

  var orderedGroups = grouped.OrderBy(kv => {
   FreeLlmProviderMeta pm;
   return providerMap.TryGetValue(kv.Key, out pm) ? pm.Order : int.MaxValue;
  }).ThenByDescending(kv => kv.Value.Count).ToList();

  foreach (var kv in orderedGroups) {
   string pid = kv.Key;
   var models = kv.Value
    .GroupBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
    .Select(g => g.First())
    .OrderByDescending(m => m.ContextLength)
    .ThenBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
    .ToList();
   if (models.Count == 0) continue;

   FreeLlmProviderMeta meta;
   providerMap.TryGetValue(pid, out meta);
   string displayName = meta != null && !string.IsNullOrEmpty(meta.DisplayName)
    ? meta.DisplayName
    : models.Select(m => m.ProviderName).FirstOrDefault(s => !string.IsNullOrEmpty(s));
   if (string.IsNullOrEmpty(displayName)) displayName = pid;

   string title = Clean(displayName + " 实测免费模型清单 (" + models.Count + " 款)", 120);
   string normKey = llmNormKeyRegex.Replace(title.ToLowerInvariant(), "");
   if (seenKeys.Contains("n:" + normKey)) continue;

   var candidateUrls = new List<string>();
   if (meta != null) {
    if (!string.IsNullOrEmpty(meta.ApiKeySignupUrl)) candidateUrls.Add(meta.ApiKeySignupUrl);
    if (!string.IsNullOrEmpty(meta.DocsUrl)) candidateUrls.Add(meta.DocsUrl);
    if (!string.IsNullOrEmpty(meta.BaseUrl)) candidateUrls.Add(meta.BaseUrl);
    if (!string.IsNullOrEmpty(meta.OpenAiCompatibleBaseUrl)) candidateUrls.Add(meta.OpenAiCompatibleBaseUrl);
   }
   for (int mIdx = 0; mIdx < models.Count && candidateUrls.Count < 8; mIdx++) {
    if (!string.IsNullOrEmpty(models[mIdx].Url)) candidateUrls.Add(models[mIdx].Url);
   }

   Uri chosenUri = null;
   string chosenHostKey = null;
   for (int cIdx = 0; cIdx < candidateUrls.Count; cIdx++) {
    Uri u;
    if (!TryParseHttpsUri(candidateUrls[cIdx], out u)) continue;
    string hk = u.Host.ToLowerInvariant() + u.AbsolutePath.TrimEnd('/').ToLowerInvariant();
    if (!seenKeys.Contains("u:" + hk)) {
     chosenUri = u;
     chosenHostKey = hk;
     break;
    }
   }
   if (chosenUri == null) continue;

   seenKeys.Add("u:" + chosenHostKey);
   seenKeys.Add("n:" + normKey);

   var sb = new StringBuilder();
   sb.Append("平台：").Append(displayName).Append(" · 自动化验证免费模型共 ").Append(models.Count).Append(" 款");
   if (!string.IsNullOrEmpty(fetchedAt)) sb.Append("（核验时间：").Append(fetchedAt).Append("）");
   sb.AppendLine();

   Uri consoleUri = null;
   if (meta != null && TryParseHttpsUri(meta.ApiKeySignupUrl, out consoleUri)) {
    sb.AppendLine("官方控制台 / API Key：" + consoleUri.AbsoluteUri);
   } else {
    sb.AppendLine("官方控制台：" + chosenUri.AbsoluteUri);
   }
   Uri docsUri;
   if (meta != null && TryParseHttpsUri(meta.DocsUrl, out docsUri) && (consoleUri == null || !string.Equals(docsUri.AbsoluteUri, consoleUri.AbsoluteUri, StringComparison.OrdinalIgnoreCase))) {
    sb.AppendLine("官方文档：" + docsUri.AbsoluteUri);
   }
   Uri baseUri;
   if (meta != null && TryParseHttpsUri(meta.BaseUrl, out baseUri)) {
    Uri compatUri;
    if (TryParseHttpsUri(meta.OpenAiCompatibleBaseUrl, out compatUri)) {
     sb.AppendLine("API 端点：" + baseUri.AbsoluteUri + "（OpenAI 兼容：" + compatUri.AbsoluteUri + "）");
    } else {
     sb.AppendLine("API 端点：" + baseUri.AbsoluteUri);
    }
   }

   var distinctRates = models.Select(m => m.RateLimit).Where(s => !string.IsNullOrEmpty(s)).Distinct(StringComparer.OrdinalIgnoreCase).Take(3).ToList();
   if (meta != null && !string.IsNullOrEmpty(meta.Notes)) {
    sb.AppendLine("速率与额度说明：" + meta.Notes);
   } else if (distinctRates.Count > 0) {
    sb.AppendLine("速率限制：" + string.Join("；", distinctRates));
   } else {
    sb.AppendLine("速率与额度说明：免费层提示词/输出标价 $0，实际 RPM/RPD 限流以官方控制台为准。");
   }

   const int maxModelsShown = 24;
   int showCount = Math.Min(models.Count, maxModelsShown);
   sb.AppendLine();
   sb.AppendLine("实测可用免费模型（展示前 " + showCount + " / 共 " + models.Count + " 款）：");
   for (int mIdx = 0; mIdx < showCount; mIdx++) {
    var m = models[mIdx];
    sb.Append("- ").Append(Clean(m.Name, 100));
    if (!string.Equals(m.Name, m.Id, StringComparison.OrdinalIgnoreCase) && m.Name.IndexOf(m.Id, StringComparison.OrdinalIgnoreCase) < 0) {
     sb.Append(" [").Append(Clean(m.Id, 90)).Append("]");
    }
    string ctxLabel = FormatContextTokens(m.ContextLength);
    sb.Append(" | 上下文: ").Append(string.IsNullOrEmpty(ctxLabel) ? "见官网" : ctxLabel);
    if (m.MaxCompletionTokens > 0) sb.Append(" | 最大输出: ").Append(FormatContextTokens(m.MaxCompletionTokens));
    if (!string.IsNullOrEmpty(m.Modality)) sb.Append(" | 模态: ").Append(Clean(m.Modality, 40));
    if (!string.IsNullOrEmpty(m.RateLimit)) sb.Append(" | 限流: ").Append(Clean(m.RateLimit, 60));
    sb.AppendLine();
   }
   if (models.Count > showCount) {
    sb.AppendLine("……其余 " + (models.Count - showCount) + " 款实测免费模型见官方控制台或文档。");
   }

   string bodyText = sb.ToString().Trim();
   if (bodyText.Length > 4200) bodyText = bodyText.Substring(0, 4200) + "\n[余下模型见官方控制台]";

   output.Add(new Post {
    site = names[5],
    title = title,
    url = chosenUri.AbsoluteUri,
    kind = "AI",
    tag = "免费层 / 实测",
    author = Clean("free-llm-models · " + displayName, 60),
    body = bodyText,
    brief = false,
    time = 0
   });
  }
 }

 internal static void AppendDomesticFreeLlmFallbacks(List<Post> output, HashSet<string> seenKeys) {
  if (output == null) return;
  if (seenKeys == null) seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  var seeds = new[] {
   new DomesticFreeLlmSeed {
    Title = "ModelScope 魔搭社区 (Qwen/DeepSeek 免费推理)",
    Url = "https://modelscope.cn/docs/model-service/API-Inference/intro",
    Aliases = new[] { "modelscope", "魔搭" },
    Body = "平台：ModelScope 魔搭社区（国内免费大模型推理服务）\n官方控制台与文档：https://modelscope.cn/docs/model-service/API-Inference/intro\nAPI 端点（OpenAI 兼容）：https://api-inference.modelscope.cn/v1\n可用免费模型：Qwen、DeepSeek 等开源大模型免费推理接口\n速率与额度说明：绑定实名认证阿里云账号即可领取每日免费推理额度/魔粒积分，具体限流与消耗以控制台为准。"
   },
   new DomesticFreeLlmSeed {
    Title = "SiliconFlow 硅基流动 (永久免费小模型池)",
    Url = "https://cloud.siliconflow.cn/models",
    Aliases = new[] { "siliconflow", "硅基流动" },
    Body = "平台：SiliconFlow 硅基流动（国内永久免费小模型池）\n官方控制台与模型列表：https://cloud.siliconflow.cn/models\nAPI 端点（OpenAI 兼容）：https://api.siliconflow.cn/v1\n可用免费模型：Qwen、GLM、DeepSeek 蒸馏版等标注 0 元的永久免费小模型池\n速率与额度说明：实名认证后可长期免费调用 0 元模型，按模型区分 RPM/TPM 速率限制。"
   },
   new DomesticFreeLlmSeed {
    Title = "智谱开放平台 GLM-4-Flash (永久免费 API)",
    Url = "https://open.bigmodel.cn/",
    Aliases = new[] { "bigmodel", "智谱" },
    Body = "平台：智谱开放平台（GLM-4-Flash 国内永久免费 API）\n官方控制台：https://open.bigmodel.cn/\nAPI 端点（OpenAI 兼容）：https://open.bigmodel.cn/api/paas/v4\n可用免费模型：GLM-4-Flash（128K 上下文，官方开放永久免费调用）\n速率与额度说明：国内直连免绑国际信用卡，按账号并发数限流，详情见智谱开放平台控制台。"
   },
   new DomesticFreeLlmSeed {
    Title = "讯飞星火 Spark Lite (永久免费 API)",
    Url = "https://xinghuo.xfyun.cn/sparkapi",
    Aliases = new[] { "xfyun", "讯飞星火" },
    Body = "平台：讯飞星火开放平台（Spark Lite 国内永久免费 API）\n官方控制台：https://xinghuo.xfyun.cn/sparkapi\nAPI 端点（OpenAI 兼容）：https://spark-api-open.xf-yun.com/v1\n可用免费模型：Spark Lite（model: lite，支持 HTTP OpenAI 兼容及 WebSocket 协议）\n速率与额度说明：官方提供 Spark Lite 永久免费 API 调用，按账号 QPS/并发限流。"
   }
  };

  for (int idx = 0; idx < seeds.Length; idx++) {
   var seed = seeds[idx];
   Uri u;
   if (!TryParseHttpsUri(seed.Url, out u)) continue;
   string hostKey = u.Host.ToLowerInvariant() + u.AbsolutePath.TrimEnd('/').ToLowerInvariant();
   string normKey = llmNormKeyRegex.Replace(seed.Title.ToLowerInvariant(), "");
   if (seenKeys.Contains("u:" + hostKey) || seenKeys.Contains("n:" + normKey)) continue;
   bool aliasExists = false;
   foreach (string existingKey in seenKeys) {
    for (int k = 0; k < seed.Aliases.Length; k++) {
     if (existingKey.IndexOf(seed.Aliases[k], StringComparison.OrdinalIgnoreCase) >= 0) {
      aliasExists = true;
      break;
     }
    }
    if (aliasExists) break;
   }
   if (aliasExists) continue;
   seenKeys.Add("u:" + hostKey);
   seenKeys.Add("n:" + normKey);
   output.Add(new Post {
    site = names[5],
    title = Clean(seed.Title, 120),
    url = u.AbsoluteUri,
    kind = "AI",
    tag = "免费层 / 有限制",
    author = "中国大陆平台 · 永久免费补充",
    body = seed.Body,
    brief = false,
    time = 0
   });
  }
 }

 static List<Post> ParseHnFreeHits(IEnumerable<HnHit> hits, out int count) {
  var list = hits.Where(h => h != null && !string.IsNullOrWhiteSpace(h.title)).ToList();
  count = list.Count;
  var result = new List<Post>();
  var seen = new HashSet<string>(StringComparer.Ordinal);
  DateTimeOffset cutoff = DateTimeOffset.UtcNow.AddDays(-30);
  foreach (var h in list.OrderByDescending(x => x.created_at_i)) {
   if (string.IsNullOrEmpty(h.objectID) || !seen.Add(h.objectID)) continue;
   DateTimeOffset dt;
   if (h.created_at_i > 0) dt = new DateTimeOffset(1970, 1, 1, 0, 0, 0, TimeSpan.Zero).AddSeconds(h.created_at_i);
   else if (!DateTimeOffset.TryParse(h.created_at, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out dt)) continue;
   if (dt < cutoff) continue;

   string title = Clean(h.title, 160);
   if (title.Length < 6) continue;
   if (hnSkipTitleRegex.IsMatch(title)) continue;
   bool relevant = hnRelevantRegex.IsMatch(title);
   bool freeIntent = hnFreeIntentRegex.IsMatch(title);
   if (!relevant || !freeIntent) continue;

   string targetUrl = (h.url ?? "").Trim();
   Uri u;
   if (!TryParseHttpsUri(targetUrl, out u)) {
    targetUrl = "https://news.ycombinator.com/item?id=" + h.objectID;
    u = new Uri(targetUrl);
   }

   bool ai = hnAiRegex.IsMatch(title);
   bool server = hnServerRegex.IsMatch(title);
   bool vpn = hnVpnRegex.IsMatch(title);
   bool domain = hnDomainRegex.IsMatch(title);
   string kind = vpn ? "VPN" : ai ? "AI" : server ? "服务器" : domain ? "域名" : "其他福利";
   string tag = hnFreeTagRegex.IsMatch(title) ? "原帖称免费" : "福利线索";

   var sb = new StringBuilder();
   sb.AppendLine("Hacker News 热度：" + (h.points ?? 0) + " points · " + (h.num_comments ?? 0) + " comments · by " + (h.author ?? "anonymous"));
   sb.AppendLine("HN 讨论：https://news.ycombinator.com/item?id=" + h.objectID);
   if (u.Host != "news.ycombinator.com") sb.AppendLine("项目地址：" + u.AbsoluteUri);
   if (!string.IsNullOrWhiteSpace(h.story_text)) {
    sb.AppendLine();
    sb.Append(Clean(h.story_text, 4000));
   }

   result.Add(new Post {
    site = names[6],
    kind = kind,
    tag = tag,
    author = Clean(h.author ?? "", 60),
    url = u.AbsoluteUri,
    title = title,
    time = (long)(dt.UtcDateTime - new DateTime(1970, 1, 1)).TotalMilliseconds,
    body = sb.ToString().Trim(),
    brief = string.IsNullOrWhiteSpace(h.story_text)
   });
  }
  return result.Take(40).ToList();
 }

 internal static List<Post> ParseOschinaPerksFeed(string xml, out int count) {
  XDocument doc;
  using (var sr = new StringReader(xml))
  using (var r = XmlReader.Create(sr, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 6000000 })) doc = XDocument.Load(r);
  var entries = doc.Descendants().Where(v => v.Name.LocalName == "item" || v.Name.LocalName == "entry").Take(60).ToList();
  count = entries.Count;
  if (entries.Count == 0) throw new InvalidDataException();
  var result = new List<Post>();
  foreach (var item in entries) {
   Func<string, string> field = k => item.Elements().Where(x => x.Name.LocalName == k).Select(x => x.Value).FirstOrDefault() ?? "";
   string url = field("link").Trim();
   Uri u;
   if (!TryParseHttpsUri(url, out u) || !IsHostOrSubdomain(u.Host, "oschina.net")) continue;
   string title = Clean(field("title"), 160);
   if (title.Length < 4) continue;
   string desc = Clean(field("description"), 5000);
   string text = title + " " + (desc.Length > 300 ? desc.Substring(0, 300) : desc);
   if (!oschinaRelevantRegex.IsMatch(text)) continue;
   DateTimeOffset dt;
   if (!TryParseRssDate(field("pubDate"), out dt)) continue;
   bool ai = oschinaAiRegex.IsMatch(text);
   bool server = oschinaServerRegex.IsMatch(text);
   bool vpn = oschinaVpnRegex.IsMatch(text);
   string kind = vpn ? "VPN" : ai ? "AI" : server ? "服务器" : "其他福利";
   string tag = oschinaFreeTagRegex.IsMatch(title) ? "原帖称免费" : "福利线索";
   result.Add(new Post {
    site = names[7],
    kind = kind,
    tag = tag,
    author = "OSCHINA",
    url = u.AbsoluteUri,
    title = title,
    time = (long)(dt.UtcDateTime - new DateTime(1970, 1, 1)).TotalMilliseconds,
    body = desc == "" ? "详见开源中国原文。" : desc,
    brief = desc.Length < 120
   });
  }
  return result;
 }

 internal static List<Post> ParseAppinnPerksFeed(string xml, out int count) {
  XDocument doc;
  using (var sr = new StringReader(xml))
  using (var r = XmlReader.Create(sr, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 6000000 })) doc = XDocument.Load(r);
  var entries = doc.Descendants().Where(v => v.Name.LocalName == "item" || v.Name.LocalName == "entry").Take(40).ToList();
  count = entries.Count;
  if (entries.Count == 0) throw new InvalidDataException();
  var result = new List<Post>();
  foreach (var item in entries) {
   Func<string, string> field = k => item.Elements().Where(x => x.Name.LocalName == k).Select(x => x.Value).FirstOrDefault() ?? "";
   string url = field("link").Trim();
   Uri u;
   if (!TryParseHttpsUri(url, out u) || !IsHostOrSubdomain(u.Host, "appinn.com")) continue;
   string title = Clean(field("title"), 160);
   if (title.Length < 4 || appinnSkipRegex.IsMatch(title)) continue;
   string full = field("encoded");
   string body = Clean(full != "" ? full : field("description"), 6500);
   string text = title + " " + (body.Length > 300 ? body.Substring(0, 300) : body);
   if (!appinnRelevantRegex.IsMatch(text)) continue;
   DateTimeOffset dt;
   if (!TryParseRssDate(field("pubDate"), out dt)) continue;
   bool vpn = appinnVpnRegex.IsMatch(text);
   bool ai = appinnAiRegex.IsMatch(text);
   bool server = appinnServerRegex.IsMatch(text);
   string kind = vpn ? "VPN" : ai ? "AI" : server ? "服务器" : "其他福利";
   string tag = appinnFreeTagRegex.IsMatch(text) ? "原帖称免费" : "福利线索";
   result.Add(new Post {
    site = names[8],
    kind = kind,
    tag = tag,
    author = Clean(field("creator"), 60),
    url = u.AbsoluteUri,
    title = title,
    time = (long)(dt.UtcDateTime - new DateTime(1970, 1, 1)).TotalMilliseconds,
    body = body == "" ? "详见小众软件原文。" : body,
    brief = full == "" || full.Length > 6500
   });
  }
  return result;
 }

 async Task<List<Post>> FetchV2exAsync() {
  var codec = Codec();
  var allTopics = new List<V2exTopic>();
  int okNodes = 0;
  foreach (string ep in v2exEndpoints) {
   try {
    using (var resp = await FetchPublic(ep, null)) {
     if (!resp.IsSuccessStatusCode) continue;
     string raw = await resp.Content.ReadAsStringAsync();
     var arr = codec.Deserialize<V2exTopic[]>(raw);
     if (arr != null && arr.Length > 0) {
      allTopics.AddRange(arr);
      okNodes++;
     }
    }
   } catch (Exception) { }
  }
  if (okNodes == 0) {
   sources[names[4]] = "暂不可用";
   return null;
  }
  int count = 0;
  var result = await Task.Run(() => ParseV2exTopics(allTopics, out count));
  sources[names[4]] = "读取 " + count + " · 匹配 " + result.Count;
  return result;
 }

 async Task<List<Post>> FetchFreeLlmApiAsync() {
  string mdCn = null;
  string mdGlobal = null;
  string modelsJson = null;
  try {
   using (var r1 = await FetchPublic(freeLlmCnEndpoint, null)) {
    if (r1.IsSuccessStatusCode) mdCn = await r1.Content.ReadAsStringAsync();
   }
  } catch (Exception) { }
  try {
   using (var r2 = await FetchPublic(freeLlmGlobalEndpoint, null)) {
    if (r2.IsSuccessStatusCode) mdGlobal = await r2.Content.ReadAsStringAsync();
   }
  } catch (Exception) { }
  try {
   using (var r3 = await FetchPublic(freeLlmModelsEndpoint, null)) {
    if (r3.IsSuccessStatusCode) modelsJson = await r3.Content.ReadAsStringAsync();
   }
  } catch (Exception) { }
  if (string.IsNullOrEmpty(mdCn) && string.IsNullOrEmpty(mdGlobal) && string.IsNullOrEmpty(modelsJson)) {
   sources[names[5]] = "暂不可用";
   return null;
  }
  var result = await Task.Run(() => {
   var list = new List<Post>();
   var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   ParseFreeLlmCnMarkdown(mdCn, list, seen);
   ParseFreeLlmGlobalMarkdown(mdGlobal, list, seen);
   ParseFreeLlmModelsJson(modelsJson, list, seen);
   AppendDomesticFreeLlmFallbacks(list, seen);
   return list;
  });
  if (result.Count == 0) {
   sources[names[5]] = "格式变化";
   return null;
  }
  sources[names[5]] = "目录 " + result.Count + " 条";
  return result;
 }

 async Task<List<Post>> FetchHnFreeAsync() {
  var codec = Codec();
  var hits = new List<HnHit>();
  int okQueries = 0;
  foreach (string ep in hnFreeEndpoints) {
   try {
    using (var resp = await FetchPublic(ep, null)) {
     if (!resp.IsSuccessStatusCode) continue;
     string raw = await resp.Content.ReadAsStringAsync();
     var parsed = codec.Deserialize<HnResponse>(raw);
     if (parsed != null && parsed.hits != null) {
      hits.AddRange(parsed.hits);
      okQueries++;
     }
    }
   } catch (Exception) { }
  }
  if (okQueries == 0) {
   sources[names[6]] = "暂不可用";
   return null;
  }
  int count = 0;
  var result = await Task.Run(() => ParseHnFreeHits(hits, out count));
  sources[names[6]] = "读取 " + count + " · 匹配 " + result.Count;
  return result;
 }

 async Task<List<Post>> FetchExtraThrottledAsync(SemaphoreSlim gate, int i) {
  await gate.WaitAsync();
  try {
   if (IsDisposed) return null;
   return await FetchExtra(i);
  } finally {
   gate.Release();
  }
 }

 internal async Task<List<Post>> FetchExtra(int i) {
  string key = names[i];
  try {
   if (i == 4) return await FetchV2exAsync();
   if (i == 5) return await FetchFreeLlmApiAsync();
   if (i == 6) return await FetchHnFreeAsync();

   using (var resp = await FetchPublic(endpoints[i], i == 3 ? freeETag : null)) {
    if ((int)resp.StatusCode == 304) { sources[key] = "无变化"; return null; }
    if (!resp.IsSuccessStatusCode) { sources[key] = "HTTP " + (int)resp.StatusCode; return null; }
    string raw = await resp.Content.ReadAsStringAsync();
    int count = 0;
    List<Post> result;
    if (i == 3) {
     result = await Task.Run(() => DirectoryFeed(raw));
     if (resp.Headers.ETag != null) freeETag = resp.Headers.ETag.ToString();
     sources[key] = "目录 " + result.Count + " 条";
    } else if (i == 7) {
     result = await Task.Run(() => ParseOschinaPerksFeed(raw, out count));
     sources[key] = "读取 " + count + " · 匹配 " + result.Count;
    } else if (i == 8) {
     result = await Task.Run(() => ParseAppinnPerksFeed(raw, out count));
     sources[key] = "读取 " + count + " · 匹配 " + result.Count;
    } else {
     result = await Task.Run(() => ExtraFeed(raw, i, out count));
     sources[key] = "读取 " + count + " · 匹配 " + result.Count;
    }
    return result;
   }
  } catch (TaskCanceledException) { sources[key] = "超时"; } catch (InvalidDataException) { sources[key] = "格式变化"; } catch (Exception) { sources[key] = "暂不可用"; }
  return null;
 }
}
