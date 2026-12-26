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
 internal static readonly TimeSpan DomainRadarTtl = TimeSpan.FromMinutes(360);

 const string DomainPorkbunCsvUrl = "https://raw.githubusercontent.com/AlonDrilich/tld-renewal-prices/main/data/latest.csv";
 const string DomainCloudflareTxtUrl = "https://raw.githubusercontent.com/matteotrubini/cloudflare-registrar-domain-prices/master/list.txt";

 const int DomainRadarMaxPayloadBytes = 26 * 1024;
 const int DomainSourceTimeoutSeconds = 10;
 const int DomainPrimaryAttemptSeconds = 6;
 const int DomainMaxResponseBytes = 2 * 1024 * 1024;

 const decimal DomainFallbackUsdCny = 7.25m;
 const decimal DomainMinUsdCny = 6.0m;
 const decimal DomainMaxUsdCny = 8.5m;
 const decimal DomainTrapThreshold = 2.5m;

 const string DomCatAiDev = "ai_dev";
 const string DomCatMainstream = "mainstream";
 const string DomCatPromo = "promo";
 const string DomCatCountry = "country";

 static readonly TimeSpan DomRegexTimeout = TimeSpan.FromMilliseconds(500);

 static readonly Regex domUsdCnyHeadRegex = new Regex(
  @"""usd_cny""\s*:\s*([0-9]+(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  DomRegexTimeout);

 static readonly Regex domCfLineRegex = new Regex(
  @"^\s*\.?([a-zA-Z0-9-]+)\s*:\s*([0-9]+(?:\.[0-9]+)?)\s*$",
  RegexOptions.Compiled,
  DomRegexTimeout);

 static readonly Regex domTldTokenRegex = new Regex(
  @"^[a-z0-9-]+$",
  RegexOptions.Compiled,
  DomRegexTimeout);

 static readonly Regex domHtmlPrefixRegex = new Regex(
  @"\A[\uFEFF\s]*(?:<!DOCTYPE\b|<html\b)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  DomRegexTimeout);

 static readonly Regex domControlCharRegex = new Regex(
  @"[\r\n\t\x00-\x1F\x7F]+",
  RegexOptions.Compiled,
  DomRegexTimeout);

 public sealed class DomainSourceStatus {
  public bool ok { get; set; }
  public int count { get; set; }
 }

 public sealed class DomainRadarSummary {
  public int total_tlds { get; set; }
  public int trap_count { get; set; }
  public int cf_supported_count { get; set; }
  public int tunnel_count { get; set; }
  public decimal com_best_renew_cny { get; set; }
 }

 public sealed class DomainTldItem {
  public string tld { get; set; }
  public string category { get; set; }
  public decimal? cf_wholesale_usd { get; set; }
  public decimal? porkbun_reg_usd { get; set; }
  public decimal? porkbun_renew_usd { get; set; }
  public decimal best_reg_cny { get; set; }
  public decimal best_renew_cny { get; set; }
  public decimal cost_3yr_cny { get; set; }
  public decimal cost_5yr_cny { get; set; }
  public decimal trap_ratio { get; set; }
  public bool is_trap { get; set; }
  public string trap_warning { get; set; }
  public string best_registrar { get; set; }
  public string url { get; set; }
 }

 public sealed class FreeTunnelItem {
  public string id { get; set; }
  public string name { get; set; }
  public string kind { get; set; }
  public string free_quota { get; set; }
  public bool needs_card { get; set; }
  public bool custom_domain { get; set; }
  public bool cn_friendly { get; set; }
  public string url { get; set; }
  public string note { get; set; }
 }

 public sealed class DomainRadarPayload {
  public string updated_at { get; set; }
  public decimal usd_cny { get; set; }
  public Dictionary<string, DomainSourceStatus> sources { get; set; }
  public DomainRadarSummary summary { get; set; }
  public List<DomainTldItem> tlds { get; set; }
  public List<FreeTunnelItem> free_tunnels { get; set; }
 }

 internal sealed class PorkbunTldPrice {
  public decimal RegUsd;
  public decimal RenewUsd;
  public decimal TransferUsd;
 }

 sealed class DomainTldSpec {
  public string Key;
  public string Category;
  public string NoteHint;
  public bool IsCnyRef;
  public decimal RefReg;
  public decimal RefRenew;
  public string RefRegistrar;
  public string RefUrl;

  public DomainTldSpec(
   string key,
   string category,
   string noteHint,
   bool isCnyRef = false,
   decimal refReg = 0m,
   decimal refRenew = 0m,
   string refRegistrar = null,
   string refUrl = null) {
   Key = key;
   Category = category;
   NoteHint = noteHint;
   IsCnyRef = isCnyRef;
   RefReg = refReg;
   RefRenew = refRenew;
   RefRegistrar = refRegistrar;
   RefUrl = refUrl;
  }
 }

 sealed class FreeTunnelSpec {
  public string Id;
  public string Name;
  public string Kind;
  public string FreeQuota;
  public bool NeedsCard;
  public bool CustomDomain;
  public bool CnFriendly;
  public string Url;
  public string Note;

  public FreeTunnelSpec(
   string id,
   string name,
   string kind,
   string freeQuota,
   bool needsCard,
   bool customDomain,
   bool cnFriendly,
   string url,
   string note) {
   Id = id;
   Name = name;
   Kind = kind;
   FreeQuota = freeQuota;
   NeedsCard = needsCard;
   CustomDomain = customDomain;
   CnFriendly = cnFriendly;
   Url = url;
   Note = note;
  }
 }

 static readonly DomainTldSpec[] domainTldSpecs = {
  // 1. Mainstream / Core (9)
  new DomainTldSpec("com", DomCatMainstream, "全球最稳首选，CF 零溢价续费无套路"),
  new DomainTldSpec("net", DomCatMainstream, "老牌网络后缀，CF 零溢价续费平稳"),
  new DomainTldSpec("org", DomCatMainstream, "开源社区/文档站首选，CF 长期续费稳"),
  new DomainTldSpec("co", DomCatMainstream, "初创项目热门短后缀，续费约 $31/年偏高"),
  new DomainTldSpec("me", DomCatMainstream, "个人博客/简历常用，CF 零溢价续费省心"),
  new DomainTldSpec("tv", DomCatMainstream, "流媒体/直播场景，年续费稳定但单价偏高"),
  new DomainTldSpec("info", DomCatMainstream, "首年低价但常规续费陡增，建议转 CF 降本"),
  new DomainTldSpec("biz", DomCatMainstream, "商业站后缀，续费约为首年 2.8x 建议走 CF"),
  new DomainTldSpec("pro", DomCatMainstream, "首年促销价低、常规续费飙升，务必看长期成本"),
  // 2. AI & Developer Hot (12)
  new DomainTldSpec("ai", DomCatAiDev, "AI 产品标配；注册局通常 2 年起购/续费，标价为折算年价"),
  new DomainTldSpec("io", DomCatAiDev, "SaaS/开发者老牌后缀；CF 零溢价续费比常规商省超 $17/年"),
  new DomainTldSpec("dev", DomCatAiDev, "Google 注册局强制 HSTS HTTPS，开发者性价比之选"),
  new DomainTldSpec("app", DomCatAiDev, "Google 注册局强制 HTTPS，适合独立应用与落地页"),
  new DomainTldSpec("sh", DomCatAiDev, "CLI/Shell 工具极客后缀，续费较高建议看 3-5 年预算"),
  new DomainTldSpec("tech", DomCatAiDev, "首年促销诱饵，常规续费超 $50/年，切忌盲目长持"),
  new DomainTldSpec("cloud", DomCatAiDev, "首年低价促销、次年续费涨超 5x，长持可转 CF 省费"),
  new DomainTldSpec("tools", DomCatAiDev, "效率/开发者工具后缀，续费超 3x 建议走 CF 零溢价"),
  new DomainTldSpec("run", DomCatAiDev, "Agent/服务端点短后缀，常规续费涨超 6x，转 CF 更划算"),
  new DomainTldSpec("chat", DomCatAiDev, "AI 对话产品后缀，首年低价但常规续费飙至 $40+/年"),
  new DomainTldSpec("bot", DomCatAiDev, "Amazon 运营的 Bot 专属后缀，首续同价但年费门槛较高"),
  new DomainTldSpec("gg", DomCatAiDev, "游戏/社区/AI 极简短后缀，无首年套路但年费稳定偏高"),
  // 3. Promo / Budget New gTLDs (8)
  new DomainTldSpec("cc", DomCatPromo, "短后缀常有首年优惠，次年续费约 $8 起，转 CF 最省"),
  new DomainTldSpec("xyz", DomCatPromo, "首年 $2 诱饵但常规续费近 7x；次年转 CF 或选 6-9 位纯数字"),
  new DomainTldSpec("top", DomCatPromo, "超低首年价但续费近 3x；部分邮件服务商风控较严，仅适合测试"),
  new DomainTldSpec("site", DomCatPromo, "典型续费刺客（涨超 14x），首年尝鲜切忌开启自动续费"),
  new DomainTldSpec("online", DomCatPromo, "典型续费刺客（涨超 14x），3 年总成本远高于 .com"),
  new DomainTldSpec("store", DomCatPromo, "重度续费刺客（涨超 17x），次年续费高达 $40+/年"),
  new DomainTldSpec("link", DomCatPromo, "短链/导航常用，Porkbun 首续同价 $7.72 较为透明"),
  new DomainTldSpec("work", DomCatPromo, "首年 $2 促销、次年涨超 5x，长期建站不如 .com/.dev"),
  // 4. Country Code TLDs (7)
  new DomainTldSpec("uk", DomCatCountry, "全球超低续费国家后缀，CF 零溢价约 $5.24/年极稳"),
  new DomainTldSpec("de", DomCatCountry, "欧洲超低续费后缀，Porkbun 续费约 $4.07/年极具性价比"),
  new DomainTldSpec("jp", DomCatCountry, "CF/Porkbun 暂未上架；续费较稳，部分注册商需日本地址代理", false, 34.99m, 36.99m, "Dynadot / Onamae", "https://www.dynadot.com/domain/jp"),
  new DomainTldSpec("cn", DomCatCountry, "国内建站刚需，需实名认证与 ICP 备案，长期续费 ¥39/年平稳", true, 29.00m, 39.00m, "阿里云 / 腾讯云", "https://wanwang.aliyun.com/domain/cn"),
  new DomainTldSpec("us", DomCatCountry, "价格低廉但 ICANN 禁止 WHOIS 隐私保护，注意注册信息公开"),
  new DomainTldSpec("ca", DomCatCountry, "续费较稳，注册局原则上要求加拿大本地关联资格 (CIRA)"),
  new DomainTldSpec("eu", DomCatCountry, "首续同价透明低价，注册需欧盟居民/企业资格声明")
 };

 static readonly FreeTunnelSpec[] domainFreeTunnelSpecs = {
  new FreeTunnelSpec(
   "cloudflare-tunnel",
   "Cloudflare Tunnel (cloudflared)",
   "内网穿透",
   "不限流量带宽 · TryCloudflare 临时域或绑自有域",
   false, true, true,
   "https://developers.cloudflare.com/cloudflare-one/connections/connect-networks/",
   "免公网IP与端口映射，自带HTTPS与DDoS防护；国内晚高峰直连延迟偏高，适合API/Webhook与面板"),
  new FreeTunnelSpec(
   "tailscale-funnel",
   "Tailscale Funnel",
   "内网穿透",
   "免费个人版 100 设备 · 自动签发 *.ts.net HTTPS",
   false, false, true,
   "https://tailscale.com/kb/1223/funnel",
   "WireGuard 组网一键公网暴露 443/8443/10000 端口；适合个人 Agent / MCP 服务远程调试"),
  new FreeTunnelSpec(
   "cloudflare-pages-workers",
   "Cloudflare Pages/Workers *.pages.dev",
   "免费托管+子域",
   "Pages 无限静态流量 · Workers 10万次/天 · *.pages.dev",
   false, true, true,
   "https://pages.cloudflare.com/",
   "免费二级域带自动 TLS，绑自有域零出站费；*.pages.dev 在国内部分运营商易受干扰，建议绑低价域"),
  new FreeTunnelSpec(
   "vercel-app",
   "Vercel *.vercel.app",
   "免费托管+子域",
   "Hobby 100GB/月流量 · 无限预览部署 · *.vercel.app",
   false, true, false,
   "https://vercel.com/docs/projects/domains",
   "前端/Next.js 一键上线自动签 SSL；默认 *.vercel.app 在国内通常被墙，面向国内务必绑自有域名"),
  new FreeTunnelSpec(
   "github-pages",
   "GitHub Pages *.github.io",
   "免费托管+子域",
   "100GB/月软限 · 1GB 仓库 · 免费 *.github.io + HTTPS",
   false, true, true,
   "https://pages.github.com/",
   "文档站、开源主页与纯静态前端长期零成本方案；支持 CNAME 绑定自有域并全自动续签 TLS"),
  new FreeTunnelSpec(
   "duckdns",
   "DuckDNS",
   "免费动态域名",
   "永久免费 5 个 *.duckdns.org 动态 DDNS 二级域",
   false, false, true,
   "https://www.duckdns.org/",
   "免实名免绑卡，极简 HTTP API 更新家宽动态公网 IP，配 acme.sh DNS-01 轻松签通配符证书"),
  new FreeTunnelSpec(
   "sslip-nip-io",
   "sslip.io / nip.io",
   "免注册通配DNS",
   "零注册永久免费 · 任意 IP 直映 <ip>.sslip.io",
   false, false, true,
   "https://sslip.io/",
   "无需账号与 DNS 配置，直接把 VPS IP 变为合法域名，测试 Caddy/Traefik 自动 HTTPS 神器"),
  new FreeTunnelSpec(
   "digitalplat-freedomain",
   "DigitalPlat FreeDomain (US.KG/DPDNS)",
   "免费二级域名",
   "免费申请 2-3 个长期域名 · 支持托管至 Cloudflare NS",
   false, true, true,
   "https://domain.digitalplat.org/",
   "可改 NS 接 Cloudflare 享全套 Tunnel/CDN；需 KYC 审核且曾有后缀调整，勿托管核心生产业务"),
  new FreeTunnelSpec(
   "eu-org",
   "EU.ORG Free Domain",
   "免费二级域名",
   "老牌公益免费 *.eu.org · 支持自定义 NS/Cloudflare",
   false, true, true,
   "https://nic.eu.org/",
   "1996 年起运营且口碑高，但人工审批周期极长（数月至一年以上），仅适合提前排队作长期备选"),
  new FreeTunnelSpec(
   "letsencrypt-acmesh",
   "Let's Encrypt + acme.sh",
   "免费自动SSL",
   "永久免费 DV 单域/通配符证书 · 90 天自动续签",
   false, true, true,
   "https://letsencrypt.org/",
   "配合 acme.sh + CF/DNSPod DNS API 零维护签发通配符 HTTPS；支持 ZeroSSL/Google Trust 备选 CA")
 };

 static string DomCleanText(string value, int maxLen) {
  if (string.IsNullOrWhiteSpace(value)) return "";
  string cleaned;
  try {
   cleaned = domControlCharRegex.Replace(value, " ").Trim();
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

 static decimal DomRoundClean(decimal value, int decimals) {
  decimal rounded = Math.Round(value, decimals, MidpointRounding.AwayFromZero);
  if (rounded == 0m) return 0m;
  string fmt = decimals <= 2 ? "0.##" : "0.####";
  decimal clean;
  if (decimal.TryParse(rounded.ToString(fmt, CultureInfo.InvariantCulture), NumberStyles.Number, CultureInfo.InvariantCulture, out clean)) {
   return clean;
  }
  return rounded;
 }

 static bool DomTryParseDecimal(object raw, out decimal value) {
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

 static bool DomIsHtml(string raw) {
  if (string.IsNullOrEmpty(raw)) return false;
  try {
   return domHtmlPrefixRegex.IsMatch(raw);
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static bool DomIsValidTldKey(string key) {
  if (string.IsNullOrEmpty(key) || key.Length > 32) return false;
  try {
   return domTldTokenRegex.IsMatch(key);
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static string DomSanitizeHttpsUrl(string rawUrl) {
  if (string.IsNullOrWhiteSpace(rawUrl)) return "";
  Uri parsed;
  if (Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out parsed) && IsSafeHttpsUri(parsed)) {
   return parsed.AbsoluteUri;
  }
  return "";
 }

 static bool DomTryReadUsdCnyFromFxFile(string path, out decimal rate) {
  rate = 0m;
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
  try {
   string raw = ReadTextReadOnlyShared(path);
   if (!IsLikelyValidJson(raw)) return false;
   var root = Codec().DeserializeObject(raw) as Dictionary<string, object>;
   if (root == null) return false;

   object topRateObj;
   decimal parsed;
   if (root.TryGetValue("usd_cny", out topRateObj) && DomTryParseDecimal(topRateObj, out parsed)) {
    if (parsed >= DomainMinUsdCny && parsed <= DomainMaxUsdCny) {
     rate = DomRoundClean(parsed, 4);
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
      object codeObj;
      if (!cur.TryGetValue("code", out codeObj) || codeObj == null) continue;
      if (!string.Equals(Convert.ToString(codeObj, CultureInfo.InvariantCulture).Trim(), "USD", StringComparison.OrdinalIgnoreCase)) continue;

      object cnyPerUnitObj;
      if (cur.TryGetValue("cny_per_unit", out cnyPerUnitObj) && DomTryParseDecimal(cnyPerUnitObj, out parsed)) {
       if (parsed >= DomainMinUsdCny && parsed <= DomainMaxUsdCny) {
        rate = DomRoundClean(parsed, 4);
        return true;
       }
      }
      object unitsPerCnyObj;
      decimal upc;
      if (cur.TryGetValue("units_per_cny", out unitsPerCnyObj) && DomTryParseDecimal(unitsPerCnyObj, out upc) && upc > 0.05m) {
       decimal inv = 1m / upc;
       if (inv >= DomainMinUsdCny && inv <= DomainMaxUsdCny) {
        rate = DomRoundClean(inv, 4);
        return true;
       }
      }
     }
    }
   }
  } catch (Exception) { }
  return false;
 }

 static bool DomTryReadUsdCnyFromSmsFile(string path, out decimal rate) {
  rate = 0m;
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
  try {
   string head;
   using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
   using (var sr = new StreamReader(fs, Encoding.UTF8)) {
    char[] buf = new char[1024];
    int n = sr.Read(buf, 0, buf.Length);
    head = new string(buf, 0, n);
   }
   try {
    var m = domUsdCnyHeadRegex.Match(head);
    decimal parsed;
    if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)) {
     if (parsed >= DomainMinUsdCny && parsed <= DomainMaxUsdCny) {
      rate = DomRoundClean(parsed, 4);
      return true;
     }
    }
   } catch (RegexMatchTimeoutException) { }
  } catch (Exception) { }
  return false;
 }

 internal static decimal ReadDomainRadarUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return DomainFallbackUsdCny;
  decimal rate;
  if (DomTryReadUsdCnyFromFxFile(Path.Combine(cacheDir, "live-fx-payment.json"), out rate)) {
   return rate;
  }
  if (DomTryReadUsdCnyFromSmsFile(Path.Combine(cacheDir, "live-sms-prices.json"), out rate)) {
   return rate;
  }
  return DomainFallbackUsdCny;
 }

 static string[] SplitSimpleCsvLine(string line) {
  if (string.IsNullOrEmpty(line)) return new string[0];
  var cols = new List<string>(8);
  var sb = new StringBuilder(line.Length);
  bool inQuotes = false;
  for (int i = 0; i < line.Length; i++) {
   char c = line[i];
   if (c == '"') {
    if (inQuotes && i + 1 < line.Length && line[i + 1] == '"') {
     sb.Append('"');
     i++;
    } else {
     inQuotes = !inQuotes;
    }
   } else if (c == ',' && !inQuotes) {
    cols.Add(sb.ToString().Trim());
    sb.Length = 0;
   } else {
    sb.Append(c);
   }
  }
  cols.Add(sb.ToString().Trim());
  return cols.ToArray();
 }

 internal static Dictionary<string, PorkbunTldPrice> ParsePorkbunCsv(string raw, out bool ok, out int count) {
  var map = new Dictionary<string, PorkbunTldPrice>(512, StringComparer.OrdinalIgnoreCase);
  ok = false;
  count = 0;
  if (string.IsNullOrWhiteSpace(raw) || DomIsHtml(raw)) return map;

  try {
   int tldCol = 0;
   int regCol = 1;
   int renewCol = 2;
   int xferCol = 3;
   bool headerProcessed = false;

   using (var sr = new StringReader(raw)) {
    string line;
    while ((line = sr.ReadLine()) != null) {
     string trimmed = line.Trim();
     if (trimmed.Length == 0) continue;
     if (trimmed[0] == '\uFEFF') trimmed = trimmed.Substring(1).Trim();
     if (trimmed.Length == 0 || trimmed[0] == '#') continue;

     string[] cols = SplitSimpleCsvLine(trimmed);
     if (!headerProcessed) {
      headerProcessed = true;
      bool looksHeader = false;
      for (int c = 0; c < cols.Length; c++) {
       string h = cols[c].Trim().ToLowerInvariant();
       if (h == "tld" || h == "extension") { tldCol = c; looksHeader = true; }
       else if (h == "first_year_usd" || h == "registration_usd" || h == "reg_usd") { regCol = c; looksHeader = true; }
       else if (h == "renewal_usd" || h == "renew_usd") { renewCol = c; looksHeader = true; }
       else if (h == "transfer_usd" || h == "xfer_usd") { xferCol = c; looksHeader = true; }
      }
      if (looksHeader) continue;
     }

     int minNeeded = Math.Max(tldCol, Math.Max(regCol, renewCol));
     if (cols.Length <= minNeeded) continue;

     string tldKey = cols[tldCol].Trim().TrimStart('.').ToLowerInvariant();
     if (!DomIsValidTldKey(tldKey)) continue;

     decimal regUsd;
     decimal renewUsd;
     if (!decimal.TryParse(cols[regCol], NumberStyles.Float, CultureInfo.InvariantCulture, out regUsd)) continue;
     if (!decimal.TryParse(cols[renewCol], NumberStyles.Float, CultureInfo.InvariantCulture, out renewUsd)) continue;
     if (regUsd <= 0m || regUsd > 10000m || renewUsd <= 0m || renewUsd > 10000m) continue;

     decimal xferUsd = 0m;
     if (xferCol >= 0 && xferCol < cols.Length) {
      decimal parsedXfer;
      if (decimal.TryParse(cols[xferCol], NumberStyles.Float, CultureInfo.InvariantCulture, out parsedXfer) && parsedXfer >= 0m && parsedXfer <= 10000m) {
       xferUsd = DomRoundClean(parsedXfer, 2);
      }
     }

     map[tldKey] = new PorkbunTldPrice {
      RegUsd = DomRoundClean(regUsd, 2),
      RenewUsd = DomRoundClean(renewUsd, 2),
      TransferUsd = xferUsd
     };
    }
   }
   count = map.Count;
   ok = count >= 20 && map.ContainsKey("com");
  } catch (Exception) {
   map.Clear();
   count = 0;
   ok = false;
  }
  return map;
 }

 internal static Dictionary<string, decimal> ParseCloudflareTxt(string raw, out bool ok, out int count) {
  var map = new Dictionary<string, decimal>(320, StringComparer.OrdinalIgnoreCase);
  ok = false;
  count = 0;
  if (string.IsNullOrWhiteSpace(raw) || DomIsHtml(raw)) return map;

  try {
   using (var sr = new StringReader(raw)) {
    string line;
    while ((line = sr.ReadLine()) != null) {
     string trimmed = line.Trim();
     if (trimmed.Length == 0 || trimmed[0] == '#') continue;
     if (trimmed[0] == '\uFEFF') trimmed = trimmed.Substring(1).Trim();
     if (trimmed.Length == 0) continue;

     Match m;
     try {
      m = domCfLineRegex.Match(trimmed);
     } catch (RegexMatchTimeoutException) {
      continue;
     }
     if (!m.Success) continue;

     string tldKey = m.Groups[1].Value.ToLowerInvariant();
     if (!DomIsValidTldKey(tldKey)) continue;

     decimal price;
     if (!decimal.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out price)) continue;
     if (price <= 0m || price > 10000m) continue;

     map[tldKey] = DomRoundClean(price, 2);
    }
   }
   count = map.Count;
   ok = count >= 20 && map.ContainsKey("com");
  } catch (Exception) {
   map.Clear();
   count = 0;
   ok = false;
  }
  return map;
 }

 static void ParseExistingDomainCache(
  string existingRaw,
  out Dictionary<string, PorkbunTldPrice> oldPorkbun,
  out Dictionary<string, decimal> oldCloudflare) {
  oldPorkbun = new Dictionary<string, PorkbunTldPrice>(64, StringComparer.OrdinalIgnoreCase);
  oldCloudflare = new Dictionary<string, decimal>(64, StringComparer.OrdinalIgnoreCase);
  if (string.IsNullOrWhiteSpace(existingRaw) || !IsLikelyValidJson(existingRaw)) return;

  try {
   var root = Codec().DeserializeObject(existingRaw) as Dictionary<string, object>;
   if (root == null) return;
   object tldsObj;
   if (!root.TryGetValue("tlds", out tldsObj)) return;
   var list = tldsObj as IList;
   if (list == null) return;

   for (int i = 0; i < list.Count; i++) {
    var row = list[i] as Dictionary<string, object>;
    if (row == null) continue;
    object tldObj;
    if (!row.TryGetValue("tld", out tldObj) || tldObj == null) continue;
    string key = Convert.ToString(tldObj, CultureInfo.InvariantCulture).Trim().TrimStart('.').ToLowerInvariant();
    if (!DomIsValidTldKey(key)) continue;

    object cfObj;
    decimal cfVal;
    if (row.TryGetValue("cf_wholesale_usd", out cfObj) && DomTryParseDecimal(cfObj, out cfVal) && cfVal > 0m && cfVal <= 10000m) {
     oldCloudflare[key] = DomRoundClean(cfVal, 2);
    }

    object regObj, renObj;
    decimal regVal, renVal;
    if (row.TryGetValue("porkbun_reg_usd", out regObj) && row.TryGetValue("porkbun_renew_usd", out renObj)
     && DomTryParseDecimal(regObj, out regVal) && DomTryParseDecimal(renObj, out renVal)
     && regVal > 0m && renVal > 0m) {
     oldPorkbun[key] = new PorkbunTldPrice {
      RegUsd = DomRoundClean(regVal, 2),
      RenewUsd = DomRoundClean(renVal, 2),
      TransferUsd = DomRoundClean(renVal, 2)
     };
    }
   }
  } catch (Exception) {
   oldPorkbun.Clear();
   oldCloudflare.Clear();
  }
 }

 static string BuildTrapWarningText(
  DomainTldSpec spec,
  decimal? cfUsd,
  PorkbunTldPrice pb,
  decimal trapRatio,
  bool isTrap) {
  if (isTrap) {
   string ratioStr = trapRatio.ToString("0.0", CultureInfo.InvariantCulture) + "x";
   if (cfUsd.HasValue) {
    return "续费刺客（首续涨 " + ratioStr + "）：转 Cloudflare 零溢价续费 $" + cfUsd.Value.ToString("0.00", CultureInfo.InvariantCulture) + "/年";
   }
   return "续费刺客（首续涨 " + ratioStr + "）：" + spec.NoteHint;
  }
  if (pb != null && pb.TransferUsd > pb.RenewUsd * 1.5m) {
   return spec.NoteHint;
  }
  return spec.NoteHint;
 }

 internal static string BuildDomainRadarJson(
  string porkbunCsvRaw,
  string cloudflareTxtRaw,
  string existingCacheRaw,
  decimal usdCny) {
  bool pbOk;
  int pbCount;
  var pbMap = ParsePorkbunCsv(porkbunCsvRaw, out pbOk, out pbCount);

  bool cfOk;
  int cfCount;
  var cfMap = ParseCloudflareTxt(cloudflareTxtRaw, out cfOk, out cfCount);

  // If both live sources fail, return null so caller preserves any existing valid cache.
  if (!pbOk && !cfOk) {
   return null;
  }

  // On single-source failure, preserve prior cached prices for the failed source.
  if (!pbOk || !cfOk) {
   Dictionary<string, PorkbunTldPrice> oldPb;
   Dictionary<string, decimal> oldCf;
   ParseExistingDomainCache(existingCacheRaw, out oldPb, out oldCf);
   if (!pbOk && oldPb.Count > 0) pbMap = oldPb;
   if (!cfOk && oldCf.Count > 0) cfMap = oldCf;
  }

  decimal safeFx = (usdCny >= DomainMinUsdCny && usdCny <= DomainMaxUsdCny)
   ? DomRoundClean(usdCny, 4)
   : DomainFallbackUsdCny;

  var tlds = new List<DomainTldItem>(domainTldSpecs.Length);
  int trapCount = 0;
  int cfSupportedCount = 0;
  decimal comBestRenewCny = 0m;

  for (int i = 0; i < domainTldSpecs.Length; i++) {
   var spec = domainTldSpecs[i];
   PorkbunTldPrice pb;
   pbMap.TryGetValue(spec.Key, out pb);

   decimal cfVal;
   decimal? cfUsd = cfMap.TryGetValue(spec.Key, out cfVal) ? (decimal?)cfVal : null;
   decimal? pbRegUsd = pb != null ? (decimal?)pb.RegUsd : null;
   decimal? pbRenewUsd = pb != null ? (decimal?)pb.RenewUsd : null;

   decimal bestRegCny;
   decimal bestRenewCny;
   decimal trapRatio;
   string bestRegistrar;
   string rawUrl;

   if (cfUsd.HasValue || pb != null) {
    decimal bestRegUsd;
    decimal bestRenewUsd;
    if (cfUsd.HasValue && pb != null) {
     bestRegUsd = Math.Min(cfUsd.Value, pb.RegUsd);
     bestRenewUsd = Math.Min(cfUsd.Value, pb.RenewUsd);
     if (cfUsd.Value <= pb.RenewUsd) {
      bestRegistrar = "Cloudflare Registrar";
      rawUrl = "https://www.cloudflare.com/products/registrar/";
     } else {
      bestRegistrar = "Porkbun";
      rawUrl = "https://porkbun.com/tld/" + spec.Key;
     }
    } else if (cfUsd.HasValue) {
     bestRegUsd = cfUsd.Value;
     bestRenewUsd = cfUsd.Value;
     bestRegistrar = "Cloudflare Registrar";
     rawUrl = "https://www.cloudflare.com/products/registrar/";
    } else {
     bestRegUsd = pb.RegUsd;
     bestRenewUsd = pb.RenewUsd;
     bestRegistrar = "Porkbun";
     rawUrl = "https://porkbun.com/tld/" + spec.Key;
    }

    bestRegCny = DomRoundClean(bestRegUsd * safeFx, 2);
    bestRenewCny = DomRoundClean(bestRenewUsd * safeFx, 2);

    if (pb != null && pb.RegUsd > 0m) {
     trapRatio = DomRoundClean(pb.RenewUsd / pb.RegUsd, 2);
    } else if (bestRegCny > 0m) {
     trapRatio = DomRoundClean(bestRenewCny / bestRegCny, 2);
    } else {
     trapRatio = 1m;
    }
   } else {
    // Reference baseline for ccTLDs not carried by Porkbun/Cloudflare (e.g., .cn / .jp)
    if (spec.IsCnyRef) {
     bestRegCny = DomRoundClean(spec.RefReg, 2);
     bestRenewCny = DomRoundClean(spec.RefRenew, 2);
    } else {
     bestRegCny = DomRoundClean(spec.RefReg * safeFx, 2);
     bestRenewCny = DomRoundClean(spec.RefRenew * safeFx, 2);
    }
    trapRatio = bestRegCny > 0m ? DomRoundClean(bestRenewCny / bestRegCny, 2) : 1m;
    bestRegistrar = string.IsNullOrEmpty(spec.RefRegistrar) ? "官方注册商" : spec.RefRegistrar;
    rawUrl = spec.RefUrl ?? "https://porkbun.com/products/domains";
   }

   decimal cost3Yr = DomRoundClean(bestRegCny + bestRenewCny * 2m, 2);
   decimal cost5Yr = DomRoundClean(bestRegCny + bestRenewCny * 4m, 2);
   bool isTrap = trapRatio >= DomainTrapThreshold;
   if (isTrap) trapCount++;
   if (cfUsd.HasValue) cfSupportedCount++;
   if (string.Equals(spec.Key, "com", StringComparison.OrdinalIgnoreCase)) {
    comBestRenewCny = bestRenewCny;
   }

   string safeUrl = DomSanitizeHttpsUrl(rawUrl);
   string warning = DomCleanText(BuildTrapWarningText(spec, cfUsd, pb, trapRatio, isTrap), 64);

   tlds.Add(new DomainTldItem {
    tld = "." + spec.Key,
    category = spec.Category,
    cf_wholesale_usd = cfUsd,
    porkbun_reg_usd = pbRegUsd,
    porkbun_renew_usd = pbRenewUsd,
    best_reg_cny = bestRegCny,
    best_renew_cny = bestRenewCny,
    cost_3yr_cny = cost3Yr,
    cost_5yr_cny = cost5Yr,
    trap_ratio = trapRatio,
    is_trap = isTrap,
    trap_warning = warning,
    best_registrar = bestRegistrar,
    url = safeUrl
   });
  }

  var tunnels = new List<FreeTunnelItem>(domainFreeTunnelSpecs.Length);
  for (int i = 0; i < domainFreeTunnelSpecs.Length; i++) {
   var ts = domainFreeTunnelSpecs[i];
   string safeUrl = DomSanitizeHttpsUrl(ts.Url);
   if (string.IsNullOrEmpty(safeUrl)) continue;
   tunnels.Add(new FreeTunnelItem {
    id = ts.Id,
    name = ts.Name,
    kind = ts.Kind,
    free_quota = ts.FreeQuota,
    needs_card = ts.NeedsCard,
    custom_domain = ts.CustomDomain,
    cn_friendly = ts.CnFriendly,
    url = safeUrl,
    note = ts.Note
   });
  }

  var sources = new Dictionary<string, DomainSourceStatus>(2, StringComparer.Ordinal);
  sources["porkbun_csv"] = new DomainSourceStatus { ok = pbOk, count = pbCount };
  sources["cloudflare_txt"] = new DomainSourceStatus { ok = cfOk, count = cfCount };

  var summary = new DomainRadarSummary {
   total_tlds = tlds.Count,
   trap_count = trapCount,
   cf_supported_count = cfSupportedCount,
   tunnel_count = tunnels.Count,
   com_best_renew_cny = comBestRenewCny
  };

  var payload = new DomainRadarPayload {
   updated_at = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
   usd_cny = safeFx,
   sources = sources,
   summary = summary,
   tlds = tlds,
   free_tunnels = tunnels
  };

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  if (utf8NoBom.GetByteCount(serialized) > DomainRadarMaxPayloadBytes) {
   for (int i = 0; i < payload.tlds.Count; i++) {
    payload.tlds[i].trap_warning = DomCleanText(payload.tlds[i].trap_warning, 36);
   }
   for (int i = 0; i < payload.free_tunnels.Count; i++) {
    payload.free_tunnels[i].note = DomCleanText(payload.free_tunnels[i].note, 48);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > DomainRadarMaxPayloadBytes) {
   for (int i = 0; i < payload.tlds.Count; i++) {
    payload.tlds[i].trap_warning = DomCleanText(payload.tlds[i].trap_warning, 22);
   }
   for (int i = 0; i < payload.free_tunnels.Count; i++) {
    payload.free_tunnels[i].note = DomCleanText(payload.free_tunnels[i].note, 28);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > DomainRadarMaxPayloadBytes) {
   return null;
  }

  return serialized;
 }

 static async Task<string> ReadDomainBoundedStringAsync(HttpResponseMessage resp, int maxBytes, CancellationToken ct) {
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

 static async Task<string> FetchDomainSourceAsync(HttpClient primary, HttpClient fallback, string url) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(DomainSourceTimeoutSeconds))) {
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
        attemptCts.CancelAfter(TimeSpan.FromSeconds(DomainPrimaryAttemptSeconds));
       }
       using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, "text/plain,text/csv,*/*;q=0.8", attemptCts.Token)) {
        if (!resp.IsSuccessStatusCode) {
         if (hasFallback) continue;
         return null;
        }
        return await ReadDomainBoundedStringAsync(resp, DomainMaxResponseBytes, attemptCts.Token);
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

 static string ReadDomainOptionalFile(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   string content = ReadTextReadOnlyShared(path);
   return IsLikelyValidJson(content) ? content : null;
  } catch (Exception) {
   return null;
  }
 }

 internal static async Task<string> BuildDomainRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = ReadDomainOptionalFile(Path.Combine(cacheDir, "live-domain-prices.json"));
  }
  decimal usdCny = ReadDomainRadarUsdCny(cacheDir);

  var pbTask = FetchDomainSourceAsync(primary, fallback, DomainPorkbunCsvUrl);
  var cfTask = FetchDomainSourceAsync(primary, fallback, DomainCloudflareTxtUrl);
  await Task.WhenAll(pbTask, cfTask);

  string pbRaw = pbTask.Result;
  string cfRaw = cfTask.Result;

  return await Task.Run(() => BuildDomainRadarJson(pbRaw, cfRaw, existingRaw, usdCny));
 }

 internal static void SaveDomainRadarCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid domain radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > DomainRadarMaxPayloadBytes) {
   throw new InvalidDataException("Domain radar cache exceeds 26 KB limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  Directory.CreateDirectory(cacheDir);
  string livePath = Path.Combine(cacheDir, "live-domain-prices.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncDomainRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-domain-prices.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, DomainRadarTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["domain-prices.jsonState"] = "ok";
    data["domain-prices.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm");
   }
   return;
  }

  try {
   string payload = await BuildDomainRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > DomainRadarMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["domain-prices.jsonState"] = "error"; }
    }
    return;
   }
   SaveLiveCache("domain-prices.json", payload);
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["domain-prices.jsonState"] = "error"; }
   }
  }
 }
}
