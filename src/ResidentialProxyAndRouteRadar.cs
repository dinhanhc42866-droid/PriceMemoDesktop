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
 internal static readonly TimeSpan ProxyRouteRadarTtl = TimeSpan.FromMinutes(240);

 const int ProxyRouteMaxPayloadBytes = 26624;
 const int ProxyRouteConcurrency = 4;
 const int ProxyRouteSourceTimeoutSeconds = 12;
 const int ProxyRoutePrimaryAttemptSeconds = 7;
 const int ProxyRouteMaxResponseBytes = 6 * 1024 * 1024;

 const decimal ProxyRouteFallbackUsdCny = 7.25m;
 const decimal ProxyRouteMinUsdCny = 6.0m;
 const decimal ProxyRouteMaxUsdCny = 8.5m;
 const decimal ProxyRouteFallbackVpsUsdMo = 3.00m;
 const decimal ProxyRouteFallbackVpnUsdMo = 1.99m;

 const string ProxyCatStaticIsp = "static_isp";
 const string ProxyCatRotatingScrape = "rotating_scrape";
 const string ProxyCatSelfhostCore = "selfhost_core";

 const string ProxySingBoxAtomUrl = "https://github.com/SagerNet/sing-box/releases.atom";
 const string ProxyMihomoAtomUrl = "https://github.com/MetaCubeX/mihomo/releases.atom";
 const string ProxyXrayCoreAtomUrl = "https://github.com/XTLS/Xray-core/releases.atom";
 const string ProxyHeadscaleAtomUrl = "https://github.com/juanfont/headscale/releases.atom";
 const string ProxyTailscaleAtomUrl = "https://github.com/tailscale/tailscale/releases.atom";

 static readonly TimeSpan prRegexTimeout = TimeSpan.FromMilliseconds(500);

 static readonly Regex prUsdCnyHeadRegex = new Regex(
  @"""usd_cny""\s*:\s*([0-9]+(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  prRegexTimeout);

 static readonly Regex prReleaseTagUrlRegex = new Regex(
  @"/releases/tag/([^?#]+)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  prRegexTimeout);

 static readonly Regex prAtomIdTagRegex = new Regex(
  @"Repository/\d+/(.+)$",
  RegexOptions.Compiled,
  prRegexTimeout);

 static readonly Regex prRollingTagRegex = new Regex(
  @"^(?:nightly|latest|edge|dev|main|master|continuous|canary|snapshot|alpha|beta|prerelease-alpha|prerelease)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  prRegexTimeout);

 static readonly Regex prPrereleaseTagRegex = new Regex(
  @"(?:alpha|beta|rc\d*|pre|preview|nightly|dev)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  prRegexTimeout);

 static readonly Regex prControlCharRegex = new Regex(
  @"[\r\n\t\x00-\x1F\x7F]+",
  RegexOptions.Compiled,
  prRegexTimeout);

 public sealed class ProxyRouteSourceStatus {
  public bool ok { get; set; }
  public string core_name { get; set; }
  public string version { get; set; }
  public string released_at { get; set; }
  public string url { get; set; }
 }

 public sealed class ProxyRouteSources {
  public ProxyRouteSourceStatus sing_box_atom { get; set; }
  public ProxyRouteSourceStatus mihomo_atom { get; set; }
  public ProxyRouteSourceStatus xray_core_atom { get; set; }
  public ProxyRouteSourceStatus headscale_atom { get; set; }
  public ProxyRouteSourceStatus tailscale_atom { get; set; }
 }

 public sealed class ProxyRouteCategoriesSummary {
  public int static_isp { get; set; }
  public int rotating_scrape { get; set; }
  public int selfhost_core { get; set; }
 }

 public sealed class ProxyRouteSummary {
  public int total { get; set; }
  public int live_sources_ok { get; set; }
  public int live_sources_total { get; set; }
  public int live_verified_items { get; set; }
  public int free_tier_count { get; set; }
  public int ffd_verified_count { get; set; }
  public decimal min_static_isp_usd_mo { get; set; }
  public decimal min_static_isp_cny_mo { get; set; }
  public decimal min_rotating_gb_usd { get; set; }
  public decimal min_rotating_gb_cny { get; set; }
  public decimal cheapest_vps_cny_mo { get; set; }
  public string cheapest_vps_label { get; set; }
  public decimal cheapest_vpn_cny_mo { get; set; }
  public string cheapest_vpn_label { get; set; }
  public ProxyRouteCategoriesSummary categories { get; set; }
 }

 public sealed class ProxyRouteItem {
  public string id { get; set; }
  public string name { get; set; }
  public string vendor { get; set; }
  public string category { get; set; }
  public string ip_purity_tier { get; set; }
  public string ai_antiban_level { get; set; }
  public bool has_free_tier { get; set; }
  public string free_note { get; set; }
  public string billing_unit { get; set; }
  public decimal usd_per_unit { get; set; }
  public decimal cny_per_unit { get; set; }
  public decimal selfhost_vps_cny_mo { get; set; }
  public string latest_version { get; set; }
  public string released_at { get; set; }
  public bool ffd_verified { get; set; }
  public bool live_verified { get; set; }
  public string quick_cmd { get; set; }
  public string pitfall_note { get; set; }
  public string url { get; set; }
 }

 public sealed class ProxyRoutePayload {
  public string updated_at { get; set; }
  public decimal usd_cny { get; set; }
  public ProxyRouteSources sources { get; set; }
  public ProxyRouteSummary summary { get; set; }
  public List<ProxyRouteItem> items { get; set; }
 }

 internal sealed class ProxyAtomReleaseInfo {
  public bool Ok;
  public string Version;
  public string ReleasedAt;
  public string ReleaseUrl;
 }

 sealed class ProxyPriorItem {
  public string LatestVersion;
  public string ReleasedAt;
  public bool FfdVerified;
 }

 sealed class ProxyBenchmarkRef {
  public decimal CnyMo;
  public string Label;
 }

 sealed class ProxyCatalogSpec {
  public string Id;
  public string Name;
  public string Vendor;
  public string Category;
  public string IpPurityTier;
  public string AiAntibanLevel;
  public bool HasFreeTier;
  public string FreeNote;
  public string BillingUnit;
  public decimal UsdPerUnit;
  public bool UsesSelfhostVps;
  public string AtomKey;
  public string[] FfdHosts;
  public string QuickCmd;
  public string PitfallNote;
  public string Url;

  public ProxyCatalogSpec(
   string id,
   string name,
   string vendor,
   string category,
   string ipPurityTier,
   string aiAntibanLevel,
   bool hasFreeTier,
   string freeNote,
   string billingUnit,
   decimal usdPerUnit,
   bool usesSelfhostVps,
   string atomKey,
   string[] ffdHosts,
   string quickCmd,
   string pitfallNote,
   string url) {
   Id = id;
   Name = name;
   Vendor = vendor;
   Category = category;
   IpPurityTier = ipPurityTier;
   AiAntibanLevel = aiAntibanLevel;
   HasFreeTier = hasFreeTier;
   FreeNote = freeNote;
   BillingUnit = billingUnit;
   UsdPerUnit = usdPerUnit;
   UsesSelfhostVps = usesSelfhostVps;
   AtomKey = atomKey;
   FfdHosts = ffdHosts;
   QuickCmd = quickCmd;
   PitfallNote = pitfallNote;
   Url = url;
  }
 }

 static readonly ProxyCatalogSpec[] proxyCatalogSpecs = {
  // ===== 1. static_isp (7) =====
  new ProxyCatalogSpec(
   "webshare-static-isp",
   "Webshare Static Residential ISP",
   "Webshare",
   ProxyCatStaticIsp,
   "ISP 静态原生住宅",
   "高 · 静态独享",
   true,
   "注册免费送 10 个共享代理 (1GB/月)；静态住宅按 IP 套餐起购",
   "ip_month",
   3.00m,
   false,
   null,
   null,
   "curl -x http://USER:PASS@p.webshare.io:80 https://api.ipify.org?format=json",
   "赠送 10 IP 为共享机房池仅作连通测试；登录 Claude/ChatGPT 请购独享 Static ISP 并绑定固定地区",
   "https://www.webshare.io/features/static-residential-proxy"),

  new ProxyCatalogSpec(
   "iproyal-static-isp",
   "IPRoyal Static Residential ISP",
   "IPRoyal",
   ProxyCatStaticIsp,
   "双ISP 原生静态住宅",
   "极高 · 防封首选",
   false,
   "支持 1 个 IP 起购 · 不限流量带宽 · 1/30/60/90天可选",
   "ip_month",
   2.40m,
   false,
   null,
   null,
   "curl -x socks5h://USER:PASS@geo.iproyal.com:12321 https://ipinfo.io/json",
   "美/英/日单 IP 门槛低且不限流量，适合 Claude/OpenAI 养号；下单选 Static ISP 勿误选 Datacenter",
   "https://iproyal.com/isp-proxies/"),

  new ProxyCatalogSpec(
   "proxy-cheap-static-isp",
   "Proxy-Cheap Static US/UK ISP",
   "Proxy-Cheap",
   ProxyCatStaticIsp,
   "美英原生静态 ISP",
   "极高 · 防封首选",
   false,
   "1 IP 起购月付 · 不限流量 · 支持 HTTP/SOCKS5",
   "ip_month",
   1.99m,
   false,
   null,
   null,
   "curl -x socks5h://USER:PASS@isp-us.proxy-cheap.com:31112 https://ipinfo.io/json",
   "单 IP 月价门槛最低的原生美英静态 ISP；部分特价段高峰期延迟偏高，建议前端加国内优化中转 VPS",
   "https://www.proxy-cheap.com/pricing/static-residential-proxies/"),

  new ProxyCatalogSpec(
   "decodo-static-isp",
   "Decodo (Smartproxy) Static ISP",
   "Decodo",
   ProxyCatStaticIsp,
   "Tier-1 原生静态 ISP",
   "极高 · 防封首选",
   false,
   "按单 IP 或流量包计费 · 欧美高质量原生 ASN",
   "ip_month",
   3.50m,
   false,
   null,
   null,
   "curl -x http://USER:PASS@isp.decodo.com:10001 https://ipinfo.io/json",
   "原 Smartproxy 更名 Decodo，静态 ISP 干净度与在线率极稳；注意选独享 Dedicated IP 避开共享池",
   "https://decodo.com/proxies/isp-proxies/pricing"),

  new ProxyCatalogSpec(
   "brightdata-isp",
   "Bright Data ISP Proxy",
   "Bright Data",
   ProxyCatStaticIsp,
   "企业级独享静态 ISP",
   "极高 · 企业级防封",
   false,
   "PAYG 按 IP 起购 · 支持精确城市/运营商 ASN 锁定",
   "ip_month",
   4.50m,
   false,
   null,
   null,
   "curl -x http://brd-customer-ID-zone-isp:PASS@brd.superproxy.io:33335 https://lumtest.com/myip.json",
   "高风控金融/美区企业号与大规模自动化稳健首选；需通过 KYC 实名且超出基础流量将额外按 GB 计费",
   "https://brightdata.com/pricing/proxy-network"),

  new ProxyCatalogSpec(
   "selfhost-vps-warp",
   "自建 VPS + Cloudflare WARP 双栈出口",
   "VPS + Cloudflare",
   ProxyCatStaticIsp,
   "机房 VPS + WARP 分流",
   "中 · 解锁降风控",
   true,
   "WARP 出口永久免费 · 仅需 1 台低价海外 VPS",
   "selfhost",
   0m,
   true,
   null,
   new string[] { "cloudflare.com" },
   "wget -N https://gitlab.com/fscarmen/warp/-/raw/main/menu.sh && bash menu.sh",
   "可将高风控机房 IPv4/IPv6 出口套壳 Cloudflare 干净段解锁 AI 网页；仍属共享出站，敏感主力号不如独享 ISP",
   "https://developers.cloudflare.com/warp-client/"),

  new ProxyCatalogSpec(
   "dual-hop-vps-isp",
   "双跳链式代理 (中转VPS + 原生ISP落地)",
   "自建链式组合",
   ProxyCatStaticIsp,
   "双ISP 原生独享落地",
   "极高 · 防封首选",
   false,
   "1 台优化中转 VPS 复用 + 按需挂载 N 个原生静态 ISP",
   "ip_month",
   1.99m,
   true,
   null,
   null,
   "sing-box run -c /etc/sing-box/dual-hop-isp.json",
   "国内低延迟直连中转 VPS，再经 dialer-proxy / detour 跳至独享静态 ISP；兼顾晚高峰速度与 Claude/OpenAI 零风控",
   "https://sing-box.sagernet.org/configuration/shared/dial/"),

  // ===== 2. rotating_scrape (6) =====
  new ProxyCatalogSpec(
   "webshare-rotating-res",
   "Webshare Rotating Residential",
   "Webshare",
   ProxyCatRotatingScrape,
   "动态真人家宽抓取池",
   "高 · 高并发爬虫",
   true,
   "注册免费送 10 代理 1GB 体验 · 住宅按量 1GB 起购",
   "gb",
   3.50m,
   false,
   null,
   null,
   "curl -x http://USER-rotate:PASS@p.webshare.io:80 https://httpbin.org/ip",
   "中小规模 AI Agent 网页抓取性价比极高；默认按月清零流量，低频抓取建议对照不过期流量池",
   "https://www.webshare.io/features/residential-proxy"),

  new ProxyCatalogSpec(
   "iproyal-rotating-res",
   "IPRoyal Rotating Residential",
   "IPRoyal",
   ProxyCatRotatingScrape,
   "动态真人家宽池 (不过期)",
   "高 · 流量永不过期",
   false,
   "1GB 起购 · 流量永不过期 · 支持最长 7 天粘性会话",
   "gb",
   3.68m,
   false,
   null,
   null,
   "curl -x http://USER:PASS_country-us_session-a1b2c3_lifetime-30m@geo.iproyal.com:12321 https://httpbin.org/ip",
   "流量永不过期非常适合间歇性 Agent 抓取与副业爬虫；单买 1GB 标价约 $7，叠加批量/常驻折扣低至 $3.68/GB",
   "https://iproyal.com/residential-proxies/"),

  new ProxyCatalogSpec(
   "decodo-rotating-res",
   "Decodo (Smartproxy) Residential",
   "Decodo",
   ProxyCatRotatingScrape,
   "195+国动态家宽池",
   "极高 · 爬虫首选",
   false,
   "PAYG 按 GB 随用随付 · 支持城市/ASN 精准定位",
   "gb",
   3.50m,
   false,
   null,
   null,
   "curl -x http://USER:PASS@gate.decodo.com:7000 https://ip.decodo.com/json",
   "并发连接数不限且响应快，兼容 Playwright/Puppeteer/Crawl4AI 抓反爬站点；注意开启粘性会话避免登录态掉线",
   "https://decodo.com/proxies/residential-proxies/pricing"),

  new ProxyCatalogSpec(
   "oxylabs-rotating-res",
   "Oxylabs Residential Scraping",
   "Oxylabs",
   ProxyCatRotatingScrape,
   "1亿+ 企业级动态家宽",
   "极高 · 反爬最强",
   true,
   "提供免费测试代理与按量 PAYG 档位",
   "gb",
   4.00m,
   false,
   null,
   null,
   "curl -x http://customer-USER-cc-us:PASS@pr.oxylabs.io:7777 https://ip.oxylabs.io/location",
   "电商/搜索引擎高强度反爬通过率拔尖；PAYG 单价高于 Webshare，务必屏蔽图片/视频资源节省 GB 流量",
   "https://oxylabs.io/products/residential-proxy-pool"),

  new ProxyCatalogSpec(
   "brightdata-rotating-res",
   "Bright Data Residential",
   "Bright Data",
   ProxyCatRotatingScrape,
   "全球顶配动态家宽池",
   "极高 · 反爬最强",
   true,
   "PAYG 无月最低消费 · 注册送小额测试额度",
   "gb",
   4.20m,
   false,
   null,
   null,
   "curl -x http://brd-customer-ID-zone-residential:PASS@brd.superproxy.io:33335 https://lumtest.com/myip.json",
   "复杂 Cloudflare/Akamai 反爬场景可无缝切 Scraping Browser；注意关闭默认高价附加项并配置流量上限",
   "https://brightdata.com/pricing/proxy-network"),

  new ProxyCatalogSpec(
   "cf-workers-tor-free",
   "Cloudflare Workers / Tor 轻量轮换 ($0)",
   "Cloudflare / Tor",
   ProxyCatRotatingScrape,
   "免费边缘节点 / Tor 出口",
   "低 · 仅公开页面",
   true,
   "Workers 每日 10 万次请求免费 · Tor 开源不限流",
   "gb",
   0m,
   false,
   null,
   new string[] { "cloudflare.com" },
   "docker run -d --name tor-socks -p 9050:9050 dperson/torproxy && curl --socks5-hostname 127.0.0.1:9050 https://check.torproject.org/api/ip",
   "零成本抓取公开 RSS/文档/API 首选；Tor 出口与 CF IP 易触发 Cloudflare 质询，切勿用于登录 AI/电商主力号",
   "https://workers.cloudflare.com/"),

  // ===== 3. selfhost_core (7) =====
  new ProxyCatalogSpec(
   "sing-box-core",
   "sing-box (全平台通用代理内核)",
   "SagerNet",
   ProxyCatSelfhostCore,
   "全协议自建内核 (依赖落地)",
   "高 · 防封首选内核",
   true,
   "GPLv3 开源免费 · 仅需低价 VPS (支持链式 ISP 落地)",
   "selfhost",
   0m,
   true,
   "sing_box",
   null,
   "curl -fsSL https://sing-box.app/install.sh | sh && sing-box version",
   "原生统一 VLESS-REALITY / Hysteria2 / TUIC / WireGuard 与 detour 链式转发；大版本配置字段常有破坏性变更",
   "https://github.com/SagerNet/sing-box"),

  new ProxyCatalogSpec(
   "xray-vless-reality",
   "Xray-core VLESS-XTLS-Vision-REALITY",
   "XTLS",
   ProxyCatSelfhostCore,
   "免域名 TLS 伪装隧道",
   "高 · 防封首选协议",
   true,
   "MPL-2.0 开源免费 · 无需买域名与申请 TLS 证书",
   "selfhost",
   0m,
   true,
   "xray_core",
   null,
   "bash -c \"$(curl -L https://github.com/XTLS/Xray-install/raw/main/install-release.sh)\" @ install",
   "REALITY 直接借用大站 TLS 指纹防主动探测，极稳抗封锁；需挑选支持 TLSv1.3+X25519 且非 CDN 的同区伪装目标",
   "https://github.com/XTLS/Xray-core"),

  new ProxyCatalogSpec(
   "mihomo-clash-meta",
   "Mihomo / Clash.Meta (智能分流内核)",
   "MetaCubeX",
   ProxyCatSelfhostCore,
   "精细规则分流 + 链式出口",
   "极高 · 精准防串IP",
   true,
   "GPLv3 开源免费 · 本机/软路由规则隔离 AI 域名",
   "selfhost",
   0m,
   true,
   "mihomo",
   null,
   "mihomo -d ~/.config/mihomo -f config.yaml",
   "用 dialer-proxy 把 claude.ai/openai.com 严格锁死到独享静态 ISP 落地，日常流量走普通线路，彻底避免串 IP 封号",
   "https://github.com/MetaCubeX/mihomo"),

  new ProxyCatalogSpec(
   "tailscale-exit-node",
   "Tailscale Exit Node (100设备免费组网)",
   "Tailscale",
   ProxyCatSelfhostCore,
   "自建真人家宽出口节点",
   "极高 · 防封首选",
   true,
   "个人版永久免费 100 设备 · 3 用户 · NAT 自动穿透",
   "selfhost",
   0m,
   true,
   "tailscale",
   new string[] { "tailscale.com" },
   "curl -fsSL https://tailscale.com/install.sh | sh && sudo tailscale up --advertise-exit-node",
   "在海外亲友家宽或自购住宅 VPS 开启 Exit Node，即可零配置直连真实家宽出口；国内直连 DERP 中继延迟偏高",
   "https://github.com/tailscale/tailscale"),

  new ProxyCatalogSpec(
   "headscale-selfhost",
   "Headscale (开源自建 Tailscale 控制面)",
   "juanfont",
   ProxyCatSelfhostCore,
   "完全私有化 Mesh 组网",
   "极高 · 无设备上限",
   true,
   "BSD-3 开源免费 · 摆脱官方 SaaS 限制与账号风控",
   "selfhost",
   0m,
   true,
   "headscale",
   null,
   "docker run -d --name headscale -v ./config:/etc/headscale -p 8080:8080 ghcr.io/juanfont/headscale:latest serve",
   "单核低配 VPS 即可自建私有控制面与自定义 DERP 中继，团队/多机内网直连极稳；升级大版本前务必备份 SQLite 库",
   "https://github.com/juanfont/headscale"),

  new ProxyCatalogSpec(
   "wireguard-native",
   "WireGuard 原生内核隧道",
   "WireGuard",
   ProxyCatSelfhostCore,
   "Linux 内核态极简 VPN",
   "中 · 适合中转互联",
   true,
   "GPLv2 内核内置全免费 · 吞吐极高且 CPU 占用极低",
   "selfhost",
   0m,
   true,
   null,
   null,
   "sudo apt install -y wireguard && wg genkey | tee private.key | wg pubkey > public.key",
   "海外机房互联、自建家宽回连或作为 WARP/ISP 底层隧道效率无敌；裸 UDP 握手特征明显，跨境直连建议套混淆隧道",
   "https://www.wireguard.com/"),

  new ProxyCatalogSpec(
   "cloudflare-zero-trust-warp",
   "Cloudflare Zero Trust WARP ($0 50席)",
   "Cloudflare",
   ProxyCatSelfhostCore,
   "Cloudflare 零信任边缘出口",
   "中 · 50席免费免VPS",
   true,
   "Zero Trust Free 永久免费 50 席 · 无需购买 VPS",
   "selfhost",
   0m,
   false,
   null,
   new string[] { "cloudflare.com" },
   "warp-cli registration new && warp-cli mode proxy && warp-cli proxy port 40000 && warp-cli connect",
   "开启本地 SOCKS5 代理模式可免 VPS 零成本接入 Cloudflare 边缘网络；出口为共享段且国内部分运营商 UDP 需优选节点",
   "https://one.dash.cloudflare.com/")
 };

 static string PrCleanText(string value, int maxLen) {
  if (string.IsNullOrWhiteSpace(value)) return "";
  string cleaned;
  try {
   cleaned = prControlCharRegex.Replace(value, " ").Trim();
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

 static decimal PrRoundClean(decimal value, int decimals) {
  decimal rounded = Math.Round(value, decimals, MidpointRounding.AwayFromZero);
  if (rounded == 0m) return 0m;
  string fmt = decimals == 0 ? "0" : (decimals == 1 ? "0.#" : (decimals == 2 ? "0.##" : "0.####"));
  decimal clean;
  if (decimal.TryParse(rounded.ToString(fmt, CultureInfo.InvariantCulture), NumberStyles.Number, CultureInfo.InvariantCulture, out clean)) {
   return clean;
  }
  return rounded;
 }

 static bool PrTryParseDecimal(object raw, out decimal value) {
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

 static bool PrParseBool(object raw) {
  if (raw == null) return false;
  if (raw is bool) return (bool)raw;
  string s = Convert.ToString(raw, CultureInfo.InvariantCulture);
  if (string.IsNullOrWhiteSpace(s)) return false;
  s = s.Trim();
  return string.Equals(s, "true", StringComparison.OrdinalIgnoreCase) || string.Equals(s, "1", StringComparison.Ordinal);
 }

 static string PrGetDictString(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return "";
  return Convert.ToString(obj, CultureInfo.InvariantCulture) ?? "";
 }

 static string PrSanitizeHttpsUrl(string rawUrl) {
  if (string.IsNullOrWhiteSpace(rawUrl)) return "";
  Uri parsed;
  if (Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out parsed) && IsSafeHttpsUri(parsed)) {
   return parsed.AbsoluteUri;
  }
  return "";
 }

 static string PrNormalizeIsoTimestamp(string raw) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  DateTimeOffset dt;
  if (DateTimeOffset.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt)) {
   return dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  }
  return PrCleanText(raw, 24);
 }

 static bool PrTryReadUsdCnyFromFxFile(string path, out decimal rate) {
  rate = 0m;
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
  try {
   string raw = ReadTextReadOnlyShared(path);
   if (!IsLikelyValidJson(raw)) return false;
   var root = Codec().DeserializeObject(raw) as Dictionary<string, object>;
   if (root == null) return false;

   object topRateObj;
   decimal parsed;
   if (root.TryGetValue("usd_cny", out topRateObj) && PrTryParseDecimal(topRateObj, out parsed)) {
    if (parsed >= ProxyRouteMinUsdCny && parsed <= ProxyRouteMaxUsdCny) {
     rate = PrRoundClean(parsed, 4);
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
      if (!string.Equals(PrGetDictString(cur, "code").Trim(), "USD", StringComparison.OrdinalIgnoreCase)) continue;
      object cnyObj;
      if (cur.TryGetValue("cny_per_unit", out cnyObj) && PrTryParseDecimal(cnyObj, out parsed)) {
       if (parsed >= ProxyRouteMinUsdCny && parsed <= ProxyRouteMaxUsdCny) {
        rate = PrRoundClean(parsed, 4);
        return true;
       }
      }
      object upcObj;
      decimal upc;
      if (cur.TryGetValue("units_per_cny", out upcObj) && PrTryParseDecimal(upcObj, out upc) && upc > 0.05m) {
       decimal inv = 1m / upc;
       if (inv >= ProxyRouteMinUsdCny && inv <= ProxyRouteMaxUsdCny) {
        rate = PrRoundClean(inv, 4);
        return true;
       }
      }
     }
    }
   }
  } catch (Exception) { }
  return false;
 }

 static bool PrTryReadUsdCnyFromHead(string path, out decimal rate) {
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
    var m = prUsdCnyHeadRegex.Match(head);
    decimal parsed;
    if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)) {
     if (parsed >= ProxyRouteMinUsdCny && parsed <= ProxyRouteMaxUsdCny) {
      rate = PrRoundClean(parsed, 4);
      return true;
     }
    }
   } catch (RegexMatchTimeoutException) { }
  } catch (Exception) { }
  return false;
 }

 internal static decimal ReadProxyRouteUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return ProxyRouteFallbackUsdCny;
  decimal rate;
  if (PrTryReadUsdCnyFromFxFile(Path.Combine(cacheDir, "live-fx-payment.json"), out rate)) {
   return rate;
  }
  if (PrTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-sms-prices.json"), out rate)) {
   return rate;
  }
  if (PrTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-model-radar.json"), out rate)) {
   return rate;
  }
  return ProxyRouteFallbackUsdCny;
 }

 static ProxyBenchmarkRef ParseCheapestVps1C2G(string vpsRaw, decimal usdCny) {
  decimal fallbackCny = PrRoundClean(ProxyRouteFallbackVpsUsdMo * usdCny, 2);
  var fallback = new ProxyBenchmarkRef { CnyMo = fallbackCny, Label = "1C/2G 入门 VPS 基准" };
  if (string.IsNullOrWhiteSpace(vpsRaw) || !IsLikelyValidJson(vpsRaw)) return fallback;

  try {
   var root = Codec().DeserializeObject(vpsRaw) as Dictionary<string, object>;
   if (root == null) return fallback;
   object rowsObj;
   if (!root.TryGetValue("rows", out rowsObj)) return fallback;
   var rows = rowsObj as IList;
   if (rows == null || rows.Count == 0) return fallback;

   decimal best1C2GUsd = decimal.MaxValue;
   string best1C2GLabel = "";
   decimal bestAny1GUsd = decimal.MaxValue;
   string bestAny1GLabel = "";

   for (int i = 0; i < rows.Count; i++) {
    var row = rows[i] as Dictionary<string, object>;
    if (row == null) continue;
    object pObj, cObj, rObj;
    decimal priceUsd, vcpu, ramGb;
    if (!row.TryGetValue("price_usd_month", out pObj) || !PrTryParseDecimal(pObj, out priceUsd) || priceUsd <= 0.2m) continue;
    if (!row.TryGetValue("vcpu", out cObj) || !PrTryParseDecimal(cObj, out vcpu) || vcpu < 1m) continue;
    if (!row.TryGetValue("ram_gb", out rObj) || !PrTryParseDecimal(rObj, out ramGb) || ramGb < 1m) continue;

    string prov = PrCleanText(PrGetDictString(row, "provider"), 24);
    string plan = PrCleanText(PrGetDictString(row, "plan"), 28);
    string label = string.IsNullOrEmpty(plan) ? prov : (prov + " " + plan);

    if (ramGb >= 2m && priceUsd < best1C2GUsd) {
     best1C2GUsd = priceUsd;
     best1C2GLabel = label;
    }
    if (priceUsd < bestAny1GUsd) {
     bestAny1GUsd = priceUsd;
     bestAny1GLabel = label;
    }
   }

   if (best1C2GUsd < decimal.MaxValue) {
    return new ProxyBenchmarkRef {
     CnyMo = PrRoundClean(best1C2GUsd * usdCny, 2),
     Label = PrCleanText(best1C2GLabel, 42)
    };
   }
   if (bestAny1GUsd < decimal.MaxValue) {
    return new ProxyBenchmarkRef {
     CnyMo = PrRoundClean(bestAny1GUsd * usdCny, 2),
     Label = PrCleanText(bestAny1GLabel, 42)
    };
   }
  } catch (Exception) { }

  return fallback;
 }

 static ProxyBenchmarkRef ParseCheapestCommercialVpn(string vpnRaw, decimal usdCny) {
  decimal fallbackCny = PrRoundClean(ProxyRouteFallbackVpnUsdMo * usdCny, 2);
  var fallback = new ProxyBenchmarkRef { CnyMo = fallbackCny, Label = "商业 VPN 基准" };
  if (string.IsNullOrWhiteSpace(vpnRaw) || !IsLikelyValidJson(vpnRaw)) return fallback;

  try {
   var root = Codec().DeserializeObject(vpnRaw) as Dictionary<string, object>;
   if (root == null) return fallback;
   object rowsObj;
   if (!root.TryGetValue("rows", out rowsObj)) return fallback;
   var rows = rowsObj as IList;
   if (rows == null || rows.Count == 0) return fallback;

   decimal bestUsd = decimal.MaxValue;
   string bestLabel = "";

   for (int i = 0; i < rows.Count; i++) {
    var row = rows[i] as Dictionary<string, object>;
    if (row == null) continue;
    object pObj;
    decimal priceUsd;
    if (!row.TryGetValue("price_usd_month", out pObj) || !PrTryParseDecimal(pObj, out priceUsd) || priceUsd <= 0.1m) continue;
    if (priceUsd < bestUsd) {
     bestUsd = priceUsd;
     string prov = PrCleanText(PrGetDictString(row, "provider"), 24);
     string plan = PrCleanText(PrGetDictString(row, "plan"), 28);
     bestLabel = string.IsNullOrEmpty(plan) ? prov : (prov + " " + plan);
    }
   }

   if (bestUsd < decimal.MaxValue) {
    return new ProxyBenchmarkRef {
     CnyMo = PrRoundClean(bestUsd * usdCny, 2),
     Label = PrCleanText(bestLabel, 42)
    };
   }
  } catch (Exception) { }

  return fallback;
 }

 static void PrAddNormalizedHost(HashSet<string> hosts, string rawUrl) {
  if (hosts == null || string.IsNullOrWhiteSpace(rawUrl)) return;
  Uri parsed;
  if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out parsed)) return;
  string h = (parsed.Host ?? "").Trim().ToLowerInvariant();
  if (h.StartsWith("www.", StringComparison.Ordinal)) h = h.Substring(4);
  if (!string.IsNullOrEmpty(h)) hosts.Add(h);
 }

 static void PrCollectUrlsFromObject(object obj, HashSet<string> hosts, int depth) {
  if (obj == null || depth > 5) return;
  var dict = obj as Dictionary<string, object>;
  if (dict != null) {
   foreach (var kv in dict) {
    string s = kv.Value as string;
    if (s != null) {
     if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
      || s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) {
      PrAddNormalizedHost(hosts, s);
     }
    } else {
     PrCollectUrlsFromObject(kv.Value, hosts, depth + 1);
    }
   }
   return;
  }
  var list = obj as IList;
  if (list != null) {
   for (int i = 0; i < list.Count; i++) {
    PrCollectUrlsFromObject(list[i], hosts, depth + 1);
   }
  }
 }

 static HashSet<string> PrReadLocalFreeForDevHosts(string cacheDir) {
  var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  if (string.IsNullOrEmpty(cacheDir) || !Directory.Exists(cacheDir)) return hosts;

  try {
   string[] candidateFiles = Directory.GetFiles(cacheDir, "*free*dev*.json");
   for (int f = 0; f < candidateFiles.Length; f++) {
    string raw = ReadPrOptionalFile(candidateFiles[f]);
    if (string.IsNullOrEmpty(raw)) continue;
    object parsed = Codec().DeserializeObject(raw);
    PrCollectUrlsFromObject(parsed, hosts, 0);
   }
  } catch (Exception) { }

  try {
   string ciRaw = ReadPrOptionalFile(Path.Combine(cacheDir, "live-cloud-infra.json"));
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
       if (row.TryGetValue("ffd_verified", out fvObj) && PrParseBool(fvObj)) {
        PrAddNormalizedHost(hosts, PrGetDictString(row, "url"));
       }
      }
     }
    }
   }
  } catch (Exception) { }

  try {
   string benRaw = ReadPrOptionalFile(Path.Combine(cacheDir, "benefits-v3.json"));
   if (!string.IsNullOrEmpty(benRaw)) {
    var list = Codec().DeserializeObject(benRaw) as IList;
    if (list != null) {
     for (int i = 0; i < list.Count; i++) {
      var row = list[i] as Dictionary<string, object>;
      if (row == null) continue;
      string site = PrGetDictString(row, "site");
      if (site.IndexOf("Free for Dev", StringComparison.OrdinalIgnoreCase) >= 0
       || site.IndexOf("free-for-dev", StringComparison.OrdinalIgnoreCase) >= 0) {
       PrAddNormalizedHost(hosts, PrGetDictString(row, "url"));
      }
     }
    }
   }
  } catch (Exception) { }

  return hosts;
 }

 static bool PrMatchesFfdHosts(ProxyCatalogSpec spec, HashSet<string> ffdHosts) {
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

 static bool PrIsRollingTag(string tag) {
  if (string.IsNullOrWhiteSpace(tag)) return true;
  try {
   return prRollingTagRegex.IsMatch(tag.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static bool PrIsPrereleaseTag(string tag) {
  if (string.IsNullOrWhiteSpace(tag)) return true;
  try {
   return prPrereleaseTagRegex.IsMatch(tag.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static string PrExtractReleaseVersion(string releaseUrl, string entryId, string entryTitle) {
  if (!string.IsNullOrEmpty(releaseUrl)) {
   try {
    var m = prReleaseTagUrlRegex.Match(releaseUrl);
    if (m.Success) {
     string rawTag = m.Groups[1].Value;
     try { rawTag = Uri.UnescapeDataString(rawTag); } catch (Exception) { }
     string cleaned = PrCleanText(rawTag, 36);
     if (!string.IsNullOrEmpty(cleaned)) return cleaned;
    }
   } catch (RegexMatchTimeoutException) { }
  }
  if (!string.IsNullOrEmpty(entryId)) {
   try {
    var m = prAtomIdTagRegex.Match(entryId);
    if (m.Success) {
     string cleaned = PrCleanText(m.Groups[1].Value, 36);
     if (!string.IsNullOrEmpty(cleaned)) return cleaned;
    }
   } catch (RegexMatchTimeoutException) { }
  }
  return PrCleanText(entryTitle, 36);
 }

 internal static ProxyAtomReleaseInfo ParseProxyRouteAtom(string xmlRaw, string fallbackRepo) {
  var result = new ProxyAtomReleaseInfo { Ok = false, Version = "", ReleasedAt = "", ReleaseUrl = "" };
  if (string.IsNullOrWhiteSpace(xmlRaw)) return result;

  try {
   var settings = new XmlReaderSettings {
    DtdProcessing = DtdProcessing.Prohibit,
    XmlResolver = null,
    MaxCharactersInDocument = 8000000,
    IgnoreComments = true,
    IgnoreWhitespace = true
   };

   ProxyAtomReleaseInfo firstCandidate = null;
   ProxyAtomReleaseInfo nonRollingCandidate = null;
   ProxyAtomReleaseInfo stableCandidate = null;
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

      string safeLink = PrSanitizeHttpsUrl(linkHref);
      if (string.IsNullOrEmpty(safeLink) && !string.IsNullOrEmpty(fallbackRepo)) {
       safeLink = PrSanitizeHttpsUrl("https://github.com/" + fallbackRepo + "/releases");
      }
      string version = PrExtractReleaseVersion(safeLink, entryId, title);
      string normDate = PrNormalizeIsoTimestamp(updated);

      if (!string.IsNullOrEmpty(version)) {
       var cand = new ProxyAtomReleaseInfo {
        Ok = true,
        Version = version,
        ReleasedAt = normDate,
        ReleaseUrl = safeLink
       };
       if (firstCandidate == null) firstCandidate = cand;
       if (nonRollingCandidate == null && !PrIsRollingTag(version)) {
        nonRollingCandidate = cand;
       }
       if (stableCandidate == null && !PrIsRollingTag(version) && !PrIsPrereleaseTag(version)) {
        stableCandidate = cand;
        break;
       }
      }
      if (entriesSeen >= 10) break;
     }
    }
   }

   if (stableCandidate != null) return stableCandidate;
   if (nonRollingCandidate != null) return nonRollingCandidate;
   if (firstCandidate != null) return firstCandidate;
  } catch (Exception) { }

  return result;
 }

 static Dictionary<string, ProxyPriorItem> ParseExistingProxyRouteCache(string existingRaw, out Dictionary<string, ProxyAtomReleaseInfo> priorSources) {
  priorSources = new Dictionary<string, ProxyAtomReleaseInfo>(6, StringComparer.OrdinalIgnoreCase);
  var map = new Dictionary<string, ProxyPriorItem>(24, StringComparer.OrdinalIgnoreCase);
  if (string.IsNullOrWhiteSpace(existingRaw) || !IsLikelyValidJson(existingRaw)) return map;
  try {
   var root = Codec().DeserializeObject(existingRaw) as Dictionary<string, object>;
   if (root == null) return map;

   object sourcesObj;
   if (root.TryGetValue("sources", out sourcesObj)) {
    var srcDict = sourcesObj as Dictionary<string, object>;
    if (srcDict != null) {
     string[] keys = { "sing_box_atom", "mihomo_atom", "xray_core_atom", "headscale_atom", "tailscale_atom" };
     string[] mapKeys = { "sing_box", "mihomo", "xray_core", "headscale", "tailscale" };
     for (int i = 0; i < keys.Length; i++) {
      object sObj;
      if (srcDict.TryGetValue(keys[i], out sObj)) {
       var sd = sObj as Dictionary<string, object>;
       if (sd == null) continue;
       string ver = PrCleanText(PrGetDictString(sd, "version"), 36);
       string relAt = PrNormalizeIsoTimestamp(PrGetDictString(sd, "released_at"));
       string sUrl = PrSanitizeHttpsUrl(PrGetDictString(sd, "url"));
       if (!string.IsNullOrEmpty(ver)) {
        priorSources[mapKeys[i]] = new ProxyAtomReleaseInfo {
         Ok = false,
         Version = ver,
         ReleasedAt = relAt,
         ReleaseUrl = sUrl
        };
       }
      }
     }
    }
   }

   object itemsObj;
   if (!root.TryGetValue("items", out itemsObj)) return map;
   var list = itemsObj as IList;
   if (list == null) return map;

   for (int i = 0; i < list.Count; i++) {
    var row = list[i] as Dictionary<string, object>;
    if (row == null) continue;
    string id = PrCleanText(PrGetDictString(row, "id"), 48);
    if (string.IsNullOrEmpty(id)) continue;
    object ffdObj;
    bool ffd = row.TryGetValue("ffd_verified", out ffdObj) && PrParseBool(ffdObj);
    map[id] = new ProxyPriorItem {
     LatestVersion = PrCleanText(PrGetDictString(row, "latest_version"), 36),
     ReleasedAt = PrNormalizeIsoTimestamp(PrGetDictString(row, "released_at")),
     FfdVerified = ffd
    };
   }
  } catch (Exception) {
   map.Clear();
   priorSources.Clear();
  }
  return map;
 }

 static ProxyRouteSourceStatus BuildPrSourceStatus(
  string coreName,
  string key,
  string fallbackReleasesUrl,
  Dictionary<string, ProxyAtomReleaseInfo> liveAtoms,
  Dictionary<string, ProxyAtomReleaseInfo> priorSources) {
  ProxyAtomReleaseInfo live = null;
  if (liveAtoms != null) liveAtoms.TryGetValue(key, out live);
  ProxyAtomReleaseInfo prior = null;
  if (priorSources != null) priorSources.TryGetValue(key, out prior);
  bool ok = live != null && live.Ok;
  string url = ok ? PrSanitizeHttpsUrl(live.ReleaseUrl) : "";
  if (string.IsNullOrEmpty(url)) url = PrSanitizeHttpsUrl(fallbackReleasesUrl);
  return new ProxyRouteSourceStatus {
   ok = ok,
   core_name = coreName,
   version = ok ? PrCleanText(live.Version, 36) : (prior != null ? prior.Version : ""),
   released_at = ok ? PrNormalizeIsoTimestamp(live.ReleasedAt) : (prior != null ? prior.ReleasedAt : ""),
   url = url
  };
 }

 internal static string BuildProxyRouteRadarJson(
  Dictionary<string, ProxyAtomReleaseInfo> liveAtoms,
  string vpsPricesRaw,
  string vpnPricesRaw,
  HashSet<string> ffdHosts,
  string existingCacheRaw,
  decimal usdCny) {
  Dictionary<string, ProxyAtomReleaseInfo> priorSources;
  var priorItems = ParseExistingProxyRouteCache(existingCacheRaw, out priorSources);

  decimal safeFx = (usdCny >= ProxyRouteMinUsdCny && usdCny <= ProxyRouteMaxUsdCny)
   ? PrRoundClean(usdCny, 4)
   : ProxyRouteFallbackUsdCny;

  var srcSingBox = BuildPrSourceStatus("sing-box", "sing_box", "https://github.com/SagerNet/sing-box/releases", liveAtoms, priorSources);
  var srcMihomo = BuildPrSourceStatus("Mihomo / Clash.Meta", "mihomo", "https://github.com/MetaCubeX/mihomo/releases", liveAtoms, priorSources);
  var srcXray = BuildPrSourceStatus("Xray-core VLESS Reality", "xray_core", "https://github.com/XTLS/Xray-core/releases", liveAtoms, priorSources);
  var srcHeadscale = BuildPrSourceStatus("Headscale", "headscale", "https://github.com/juanfont/headscale/releases", liveAtoms, priorSources);
  var srcTailscale = BuildPrSourceStatus("Tailscale Exit Node", "tailscale", "https://github.com/tailscale/tailscale/releases", liveAtoms, priorSources);

  int liveSourcesOk = (srcSingBox.ok ? 1 : 0)
   + (srcMihomo.ok ? 1 : 0)
   + (srcXray.ok ? 1 : 0)
   + (srcHeadscale.ok ? 1 : 0)
   + (srcTailscale.ok ? 1 : 0);

  // All-fail guard: preserve existing valid cache untouched when all 5 Atom feeds fail.
  if (liveSourcesOk == 0 && priorItems.Count > 0) {
   return null;
  }

  var vpsRef = ParseCheapestVps1C2G(vpsPricesRaw, safeFx);
  var vpnRef = ParseCheapestCommercialVpn(vpnPricesRaw, safeFx);

  var items = new List<ProxyRouteItem>(proxyCatalogSpecs.Length);
  int catStaticIsp = 0, catRotating = 0, catSelfhost = 0;
  int liveVerifiedItems = 0, freeTierCount = 0, ffdVerifiedCount = 0;
  decimal minStaticUsd = decimal.MaxValue;
  decimal minStaticCny = decimal.MaxValue;
  decimal minRotUsd = decimal.MaxValue;
  decimal minRotCny = decimal.MaxValue;

  for (int i = 0; i < proxyCatalogSpecs.Length; i++) {
   var spec = proxyCatalogSpecs[i];
   string safeUrl = PrSanitizeHttpsUrl(spec.Url);
   if (string.IsNullOrEmpty(safeUrl)) continue;

   ProxyAtomReleaseInfo liveRel = null;
   ProxyAtomReleaseInfo priorSrc = null;
   if (!string.IsNullOrEmpty(spec.AtomKey)) {
    if (liveAtoms != null) liveAtoms.TryGetValue(spec.AtomKey, out liveRel);
    priorSources.TryGetValue(spec.AtomKey, out priorSrc);
   }
   ProxyPriorItem priorItem = null;
   priorItems.TryGetValue(spec.Id, out priorItem);

   bool liveVerified = false;
   string latestVer = "";
   string releasedAt = "";

   if (liveRel != null && liveRel.Ok) {
    latestVer = PrCleanText(liveRel.Version, 36);
    releasedAt = PrNormalizeIsoTimestamp(liveRel.ReleasedAt);
    liveVerified = true;
   } else if (priorItem != null && !string.IsNullOrEmpty(priorItem.LatestVersion)) {
    latestVer = PrCleanText(priorItem.LatestVersion, 36);
    releasedAt = PrNormalizeIsoTimestamp(priorItem.ReleasedAt);
   } else if (priorSrc != null && !string.IsNullOrEmpty(priorSrc.Version)) {
    latestVer = PrCleanText(priorSrc.Version, 36);
    releasedAt = PrNormalizeIsoTimestamp(priorSrc.ReleasedAt);
   }

   bool ffdVerified = PrMatchesFfdHosts(spec, ffdHosts) || (priorItem != null && priorItem.FfdVerified);
   decimal usdUnit = PrRoundClean(spec.UsdPerUnit, 2);
   decimal cnyUnit = usdUnit > 0m ? PrRoundClean(usdUnit * safeFx, 2) : 0m;
   decimal selfhostVpsCny = spec.UsesSelfhostVps ? vpsRef.CnyMo : 0m;

   if (string.Equals(spec.Category, ProxyCatStaticIsp, StringComparison.Ordinal)) {
    catStaticIsp++;
    if (string.Equals(spec.BillingUnit, "ip_month", StringComparison.Ordinal) && usdUnit > 0m && selfhostVpsCny <= 0m) {
     if (usdUnit < minStaticUsd) {
      minStaticUsd = usdUnit;
      minStaticCny = cnyUnit;
     }
    }
   } else if (string.Equals(spec.Category, ProxyCatRotatingScrape, StringComparison.Ordinal)) {
    catRotating++;
    if (string.Equals(spec.BillingUnit, "gb", StringComparison.Ordinal) && usdUnit > 0m) {
     if (usdUnit < minRotUsd) {
      minRotUsd = usdUnit;
      minRotCny = cnyUnit;
     }
    }
   } else if (string.Equals(spec.Category, ProxyCatSelfhostCore, StringComparison.Ordinal)) {
    catSelfhost++;
   }

   if (liveVerified) liveVerifiedItems++;
   if (spec.HasFreeTier) freeTierCount++;
   if (ffdVerified) ffdVerifiedCount++;

   items.Add(new ProxyRouteItem {
    id = spec.Id,
    name = spec.Name,
    vendor = spec.Vendor,
    category = spec.Category,
    ip_purity_tier = spec.IpPurityTier,
    ai_antiban_level = spec.AiAntibanLevel,
    has_free_tier = spec.HasFreeTier,
    free_note = PrCleanText(spec.FreeNote, 64),
    billing_unit = spec.BillingUnit,
    usd_per_unit = usdUnit,
    cny_per_unit = cnyUnit,
    selfhost_vps_cny_mo = selfhostVpsCny,
    latest_version = latestVer,
    released_at = releasedAt,
    ffd_verified = ffdVerified,
    live_verified = liveVerified,
    quick_cmd = PrCleanText(spec.QuickCmd, 140),
    pitfall_note = PrCleanText(spec.PitfallNote, 84),
    url = safeUrl
   });
  }

  var payload = new ProxyRoutePayload {
   updated_at = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
   usd_cny = safeFx,
   sources = new ProxyRouteSources {
    sing_box_atom = srcSingBox,
    mihomo_atom = srcMihomo,
    xray_core_atom = srcXray,
    headscale_atom = srcHeadscale,
    tailscale_atom = srcTailscale
   },
   summary = new ProxyRouteSummary {
    total = items.Count,
    live_sources_ok = liveSourcesOk,
    live_sources_total = 5,
    live_verified_items = liveVerifiedItems,
    free_tier_count = freeTierCount,
    ffd_verified_count = ffdVerifiedCount,
    min_static_isp_usd_mo = minStaticUsd < decimal.MaxValue ? minStaticUsd : 0m,
    min_static_isp_cny_mo = minStaticCny < decimal.MaxValue ? minStaticCny : 0m,
    min_rotating_gb_usd = minRotUsd < decimal.MaxValue ? minRotUsd : 0m,
    min_rotating_gb_cny = minRotCny < decimal.MaxValue ? minRotCny : 0m,
    cheapest_vps_cny_mo = vpsRef.CnyMo,
    cheapest_vps_label = vpsRef.Label,
    cheapest_vpn_cny_mo = vpnRef.CnyMo,
    cheapest_vpn_label = vpnRef.Label,
    categories = new ProxyRouteCategoriesSummary {
     static_isp = catStaticIsp,
     rotating_scrape = catRotating,
     selfhost_core = catSelfhost
    }
   },
   items = items
  };

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  // Progressive trimmer to strictly enforce <= 26,624 bytes (UTF-8 no BOM)
  if (utf8NoBom.GetByteCount(serialized) > ProxyRouteMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = PrCleanText(payload.items[i].pitfall_note, 52);
    payload.items[i].quick_cmd = PrCleanText(payload.items[i].quick_cmd, 96);
    payload.items[i].free_note = PrCleanText(payload.items[i].free_note, 42);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > ProxyRouteMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = PrCleanText(payload.items[i].pitfall_note, 28);
    payload.items[i].quick_cmd = PrCleanText(payload.items[i].quick_cmd, 64);
    payload.items[i].free_note = PrCleanText(payload.items[i].free_note, 26);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > ProxyRouteMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = "";
    payload.items[i].quick_cmd = PrCleanText(payload.items[i].quick_cmd, 42);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > ProxyRouteMaxPayloadBytes) {
   return null;
  }

  return serialized;
 }

 static async Task<string> ReadPrBoundedStringAsync(HttpResponseMessage resp, int maxBytes, CancellationToken ct) {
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

 static async Task<string> FetchProxyRouteAtomAsync(HttpClient primary, HttpClient fallback, string url) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(ProxyRouteSourceTimeoutSeconds))) {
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
        attemptCts.CancelAfter(TimeSpan.FromSeconds(ProxyRoutePrimaryAttemptSeconds));
       }
       using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, "application/atom+xml,application/xml,text/xml;q=0.9,*/*;q=0.8", attemptCts.Token)) {
        if (!resp.IsSuccessStatusCode) {
         if (hasFallback) continue;
         return null;
        }
        return await ReadPrBoundedStringAsync(resp, ProxyRouteMaxResponseBytes, attemptCts.Token);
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

 static string ReadPrOptionalFile(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   string content = ReadTextReadOnlyShared(path);
   return IsLikelyValidJson(content) ? content : null;
  } catch (Exception) {
   return null;
  }
 }

 internal static async Task<string> BuildProxyRouteRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  string vpsRaw = null;
  string vpnRaw = null;
  HashSet<string> ffdHosts = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = ReadPrOptionalFile(Path.Combine(cacheDir, "live-proxy-routes.json"));
   vpsRaw = ReadPrOptionalFile(Path.Combine(cacheDir, "live-vps-prices.json"));
   if (string.IsNullOrEmpty(vpsRaw)) vpsRaw = ReadPrOptionalFile(Path.Combine(cacheDir, "vps-prices.json"));
   vpnRaw = ReadPrOptionalFile(Path.Combine(cacheDir, "live-vpn-prices.json"));
   if (string.IsNullOrEmpty(vpnRaw)) vpnRaw = ReadPrOptionalFile(Path.Combine(cacheDir, "vpn-prices.json"));
   ffdHosts = PrReadLocalFreeForDevHosts(cacheDir);
  }
  decimal usdCny = ReadProxyRouteUsdCny(cacheDir);

  var liveAtoms = new Dictionary<string, ProxyAtomReleaseInfo>(5, StringComparer.OrdinalIgnoreCase);
  var atomLock = new object();

  var atomEndpoints = new Tuple<string, string, string>[] {
   Tuple.Create("sing_box", ProxySingBoxAtomUrl, "SagerNet/sing-box"),
   Tuple.Create("mihomo", ProxyMihomoAtomUrl, "MetaCubeX/mihomo"),
   Tuple.Create("xray_core", ProxyXrayCoreAtomUrl, "XTLS/Xray-core"),
   Tuple.Create("headscale", ProxyHeadscaleAtomUrl, "juanfont/headscale"),
   Tuple.Create("tailscale", ProxyTailscaleAtomUrl, "tailscale/tailscale")
  };

  using (var gate = new SemaphoreSlim(ProxyRouteConcurrency, ProxyRouteConcurrency)) {
   var tasks = new List<Task>(atomEndpoints.Length);
   for (int i = 0; i < atomEndpoints.Length; i++) {
    var ep = atomEndpoints[i];
    tasks.Add(RunThrottledAsync(gate, async () => {
     string xmlRaw = await FetchProxyRouteAtomAsync(primary, fallback, ep.Item2);
     if (string.IsNullOrWhiteSpace(xmlRaw)) return;
     var parsed = await Task.Run(() => ParseProxyRouteAtom(xmlRaw, ep.Item3));
     if (parsed != null && parsed.Ok) {
      lock (atomLock) {
       liveAtoms[ep.Item1] = parsed;
      }
     }
    }));
   }
   await Task.WhenAll(tasks);
  }

  return await Task.Run(() => BuildProxyRouteRadarJson(liveAtoms, vpsRaw, vpnRaw, ffdHosts, existingRaw, usdCny));
 }

 internal static void SaveProxyRouteRadarCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid proxy-routes radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > ProxyRouteMaxPayloadBytes) {
   throw new InvalidDataException("Proxy-routes radar cache exceeds 26624 byte limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  Directory.CreateDirectory(cacheDir);
  string livePath = Path.Combine(cacheDir, "live-proxy-routes.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncProxyRouteRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-proxy-routes.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, ProxyRouteRadarTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["proxy-routes.jsonState"] = "ok";
    data["proxy-routes.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm");
   }
   return;
  }

  try {
   string payload = await BuildProxyRouteRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > ProxyRouteMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["proxy-routes.jsonState"] = "error"; }
    }
    return;
   }
   SaveLiveCache("proxy-routes.json", payload);
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["proxy-routes.jsonState"] = "error"; }
   }
  }
 }
}
