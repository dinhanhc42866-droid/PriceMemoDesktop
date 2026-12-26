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
 // ============================================================================
 // WAF Edge Proxy, Auto-TLS Ingress & Bot Shield Self-Host Alt Radar (53rd Engine · V22.5)
 // ============================================================================

 internal static readonly TimeSpan WafEdgeAltTtl = TimeSpan.FromMinutes(360);

 const int WafMaxPayloadBytes = 26624;
 const int WafConcurrency = 4;
 const int WafSourceTimeoutSeconds = 12;
 const int WafPrimaryAttemptSeconds = 7;
 const int WafMaxResponseBytes = 4 * 1024 * 1024;
 const int WafMaxAtomEntries = 6;

 const decimal WafFallbackUsdCny = 6.6886m;
 const decimal WafMinUsdCny = 6.0m;
 const decimal WafMaxUsdCny = 8.5m;

 const decimal WafFallbackVps2C4GCnyMo = 27.69m;
 const decimal WafFallbackVps4C8GCnyMo = 52.44m;
 const decimal WafFallbackVps8C16GCnyMo = 118.19m;
 const decimal WafFallbackBackupCnyGbMo = 0.0401m;
 const decimal WafFallbackBackupUsdGbMo = 0.006m;

 // Baseline workload: 100M req/mo * 25 protected domains * 100 custom rules * web_api_waf profile
 const int WafBaselineReqMillions = 100;
 const int WafBaselineDomains = 25;
 const int WafBaselineRules = 100;
 const string WafBaselineProfile = "web_api_waf";

 const string WafTrackSelfHost = "selfhost_waf_bot";
 const string WafTrackEdgeProxy = "edge_ingress_proxy";
 const string WafTrackManagedCloud = "managed_cloud_waf";

 const string WafKindSelfHost = "selfhost_waf";
 const string WafKindCloudDomain = "cloud_waf_domain";
 const string WafKindCloudReq = "cloud_waf_req";
 const string WafKindCloudBot = "cloud_waf_bot";

 const string WafSafeLineAtomUrl = "https://github.com/chaitin/SafeLine/releases.atom";
 const string WafCaddyAtomUrl = "https://github.com/caddyserver/caddy/releases.atom";
 const string WafTraefikAtomUrl = "https://github.com/traefik/traefik/releases.atom";
 const string WafCrowdSecAtomUrl = "https://github.com/crowdsecurity/crowdsec/releases.atom";
 const string WafCorazaAtomUrl = "https://github.com/corazawaf/coraza/releases.atom";

 readonly object wafEdgeAltSync = new object();

 static readonly Regex wafUsdCnyHeadRegex = new Regex(
  @"""(?:usd_cny|fx_usd_cny)""\s*:\s*([0-9]+(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex wafReleaseTagUrlRegex = new Regex(
  @"/releases/tag/([^?#]+)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex wafAtomIdTagRegex = new Regex(
  @"Repository/\d+/(.+)$",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex wafReleasedSuffixRegex = new Regex(
  @"[-_\s](?:released|release)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex wafRollingTagRegex = new Regex(
  @"^(?:nightly|canary|alpha|beta|rc|preview|dev|pre|snapshot|edge|experimental|insiders|latest|main|master|continuous)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex wafPrereleaseTagRegex = new Regex(
  @"(?:(?:^|[-._])(?:nightly|canary|alpha|beta|rc|preview|dev|pre|snapshot|edge|experimental|insiders)(?:[-._]?\d*)?(?:$|[-._])|(?:^|[._-])(?:a|b|rc)[._-]?\d+$)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex wafSecondaryTagRegex = new Regex(
  @"^(?!version/)(?:[a-z0-9._-]+/|prototype-)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex wafSemverExtractRegex = new Regex(
  @"(?:^|[/@_ -]|v)(\d+\.\d+(?:\.\d+){0,2}(?:-[0-9A-Za-z.-]+)?)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex wafControlCharRegex = new Regex(
  @"[\r\n\t\x00-\x1F\x7F]+",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 public sealed class WafSourceStatus {
  public bool ok { get; set; }
  public string detail { get; set; }
  public string version { get; set; }
  public string released_at { get; set; }
  public int count { get; set; }
  public string url { get; set; }
 }

 public sealed class WafSources {
  public WafSourceStatus safeline_atom { get; set; }
  public WafSourceStatus caddy_atom { get; set; }
  public WafSourceStatus traefik_atom { get; set; }
  public WafSourceStatus crowdsec_atom { get; set; }
  public WafSourceStatus coraza_atom { get; set; }
 }

 public sealed class WafBenchmarks {
  public decimal vps_2c4g_monthly_cny { get; set; }
  public string vps_2c4g_label { get; set; }
  public decimal vps_4c8g_monthly_cny { get; set; }
  public string vps_4c8g_label { get; set; }
  public decimal vps_8c16g_monthly_cny { get; set; }
  public string vps_8c16g_label { get; set; }
  public decimal backup_gb_monthly_cny { get; set; }
  public decimal backup_gb_monthly_usd { get; set; }
  public string backup_storage_label { get; set; }
  public int baseline_req_millions { get; set; }
  public int baseline_domains { get; set; }
  public int baseline_rules { get; set; }
  public string baseline_profile { get; set; }
  public decimal assassin_peak_baseline_cny { get; set; }
  public string assassin_peak_label { get; set; }
  public decimal best_selfhost_baseline_cny { get; set; }
  public decimal max_saved_baseline_cny { get; set; }
  public string basis_note { get; set; }
 }

 public sealed class WafSummary {
  public int total { get; set; }
  public int selfhost_waf_bot_count { get; set; }
  public int edge_ingress_proxy_count { get; set; }
  public int managed_cloud_waf_count { get; set; }
  public int selfhost_count { get; set; }
  public int zero_req_tax_count { get; set; }
  public int live_feeds_ok { get; set; }
  public int live_feeds_total { get; set; }
  public decimal max_saved_cny_baseline { get; set; }
 }

 public sealed class WafPricingParams {
  public string kind { get; set; }
  public string vps_tier { get; set; }
  public int free_req_m { get; set; }
  public int free_domains { get; set; }
  public int free_rules { get; set; }
  public decimal base_usd { get; set; }
  public decimal per_10m_req_usd { get; set; }
  public decimal per_domain_usd { get; set; }
  public decimal per_10_rules_usd { get; set; }
  public bool zero_req_tax { get; set; }
  public bool selfhost_capable { get; set; }
 }

 public sealed class WafCatalogItem {
  public string id { get; set; }
  public string name { get; set; }
  public string track { get; set; }
  public string kind { get; set; }
  public string billing_model { get; set; }
  public string license { get; set; }
  public string free_tier { get; set; }
  public bool selfhost_capable { get; set; }
  public bool zero_req_tax { get; set; }
  public bool is_assassin_ref { get; set; }
  public string vps_tier { get; set; }
  public string source_key { get; set; }
  public decimal est_cny_baseline { get; set; }
  public decimal vs_assassin_saved_cny { get; set; }
  public WafPricingParams pricing_params { get; set; }
  public string latest_version { get; set; }
  public string released_at { get; set; }
  public bool source_matched { get; set; }
  public string quick_cmd { get; set; }
  public string summary { get; set; }
  public string pitfall_note { get; set; }
  public string url { get; set; }
 }

 public sealed class WafRadarPayload {
  public string updated_at { get; set; }
  public decimal fx_usd_cny { get; set; }
  public WafSources sources { get; set; }
  public WafBenchmarks benchmarks { get; set; }
  public WafSummary summary { get; set; }
  public List<WafCatalogItem> items { get; set; }
 }

 internal sealed class WafAtomReleaseInfo {
  public bool Ok;
  public string Version;
  public string ReleasedAt;
  public string ReleaseUrl;
 }

 sealed class WafPriorItem {
  public string LatestVersion;
  public string ReleasedAt;
 }

 sealed class WafPriorCache {
  public Dictionary<string, WafAtomReleaseInfo> Sources;
  public Dictionary<string, WafPriorItem> Items;
 }

 internal sealed class WafVpsBench {
  public decimal Vps2C4GCnyMo;
  public string Vps2C4GLabel;
  public decimal Vps4C8GCnyMo;
  public string Vps4C8GLabel;
  public decimal Vps8C16GCnyMo;
  public string Vps8C16GLabel;
 }

 internal sealed class WafBackupBench {
  public decimal UsdGbMo;
  public decimal CnyGbMo;
  public string Label;
 }

 sealed class WafCatalogSpec {
  public string Id;
  public string Name;
  public string Track;
  public string Kind;
  public string BillingModel;
  public string License;
  public string FreeTier;
  public bool SelfhostCapable;
  public bool ZeroReqTax;
  public bool IsAssassinRef;
  public string VpsTier;
  public WafPricingParams Pricing;
  public string SourceKey;
  public string QuickCmd;
  public string Summary;
  public string PitfallNote;
  public string Url;

  public WafCatalogSpec(
   string id,
   string name,
   string track,
   string kind,
   string billingModel,
   string license,
   string freeTier,
   bool selfhostCapable,
   bool zeroReqTax,
   bool isAssassinRef,
   string vpsTier,
   WafPricingParams pricing,
   string sourceKey,
   string quickCmd,
   string summary,
   string pitfallNote,
   string url) {
   Id = id;
   Name = name;
   Track = track;
   Kind = kind;
   BillingModel = billingModel;
   License = license;
   FreeTier = freeTier;
   SelfhostCapable = selfhostCapable;
   ZeroReqTax = zeroReqTax;
   IsAssassinRef = isAssassinRef;
   VpsTier = vpsTier;
   Pricing = pricing;
   SourceKey = sourceKey;
   QuickCmd = quickCmd;
   Summary = summary;
   PitfallNote = pitfallNote;
   Url = url;
  }
 }

 static WafPricingParams MakeWafPricing(
  string kind,
  string vpsTier,
  int freeReqM,
  int freeDomains,
  int freeRules,
  decimal baseUsd,
  decimal per10mReqUsd,
  decimal perDomainUsd,
  decimal per10RulesUsd,
  bool zeroReqTax,
  bool selfhostCapable) {
  return new WafPricingParams {
   kind = kind,
   vps_tier = vpsTier,
   free_req_m = freeReqM,
   free_domains = freeDomains,
   free_rules = freeRules,
   base_usd = WafRoundClean(baseUsd, 2),
   per_10m_req_usd = WafRoundClean(per10mReqUsd, 2),
   per_domain_usd = WafRoundClean(perDomainUsd, 2),
   per_10_rules_usd = WafRoundClean(per10RulesUsd, 2),
   zero_req_tax = zeroReqTax,
   selfhost_capable = selfhostCapable
  };
 }

 static readonly WafCatalogSpec[] wafCatalog = {
  // ===== 1. selfhost_waf_bot (7 items: 开源自建 WAF 与防爬虫护盾) =====
  new WafCatalogSpec(
   "safeline-waf-selfhost",
   "SafeLine (雷池 WAF)",
   WafTrackSelfHost,
   WafKindSelfHost,
   "社区版开源 $0 · 4C8G 语义分析零请求税",
   "GPL-3.0",
   "不限域名与请求量 · 内置人机校验与动态混淆",
   true, true, false, "4c8g",
   MakeWafPricing(WafKindSelfHost, "4c8g", 0, 0, 0, 0m, 0m, 0m, 0m, true, true),
   "safeline_atom",
   "bash -c \"$(curl -fsSLk https://waf-ce.chaitin.cn/release/latest/manager.sh)\"",
   "智能语义分析驱动的国产开源反代 WAF，自带人机验证与可视化控制台",
   "语义检测误报率极低；建议 4C8G 起步并定期清理攻击统计日志防占盘",
   "https://github.com/chaitin/SafeLine"),

  new WafCatalogSpec(
   "coraza-waf-oss",
   "Coraza WAF",
   WafTrackSelfHost,
   WafKindSelfHost,
   "Apache-2.0 开源 $0 · 2C4G Go 内核零请求税",
   "Apache-2.0",
   "100% 兼容 SecLang 与 OWASP CRS · 零流量抽税",
   true, true, false, "2c4g",
   MakeWafPricing(WafKindSelfHost, "2c4g", 0, 0, 0, 0m, 0m, 0m, 0m, true, true),
   "coraza_atom",
   "docker run -d --name coraza-waf -p 8080:8080 ghcr.io/corazawaf/coraza-proxy-wasm:latest",
   "纯 Go 编写的新一代 OWASP 规则引擎，支持 Wasm 与多网关原生嵌入",
   "内存安全无 C++ 泄漏隐患；启用全量 CRS 严格档前建议先开观察模式排误报",
   "https://github.com/corazawaf/coraza"),

  new WafCatalogSpec(
   "crowdsec-bot-shield",
   "CrowdSec",
   WafTrackSelfHost,
   WafKindSelfHost,
   "MIT 开源 $0 · 2C4G 协作威胁情报零请求税",
   "MIT",
   "本地行为引擎 + 社区黑名单 + Bouncer 自动封禁",
   true, true, false, "2c4g",
   MakeWafPricing(WafKindSelfHost, "2c4g", 0, 0, 0, 0m, 0m, 0m, 0m, true, true),
   "crowdsec_atom",
   "docker run -d --name crowdsec -v ./crowdsec/config:/etc/crowdsec crowdsecurity/crowdsec:latest",
   "众包威胁情报与行为入侵防御引擎，通过 Bouncer 毫秒级拦截恶意爬虫",
   "解析日志零侵入业务链路；生产务必同步配置防火墙或反代 Bouncer 才生效",
   "https://github.com/crowdsecurity/crowdsec"),

  new WafCatalogSpec(
   "modsecurity-v3-crs",
   "ModSecurity v3 (CRS)",
   WafTrackSelfHost,
   WafKindSelfHost,
   "Apache-2.0 开源 $0 · 2C4G 经典 CRS 零请求税",
   "Apache-2.0",
   "OWASP 核心规则集工业标准 · 无限规则零许可费",
   true, true, false, "2c4g",
   MakeWafPricing(WafKindSelfHost, "2c4g", 0, 0, 0, 0m, 0m, 0m, 0m, true, true),
   "",
   "docker run -d --name modsec-crs -p 80:8080 -e BACKEND=http://app:8000 owasp/modsecurity-crs:nginx",
   "历经二十年验证的 OWASP CRS 标准规则防火墙，适合合规审计场景",
   "高并发下正则回溯开销偏大；需按业务调整 Paranoia 等级避免误拦 JSON 负载",
   "https://github.com/owasp-modsecurity/ModSecurity"),

  new WafCatalogSpec(
   "bunkerweb-waf-oss",
   "BunkerWeb",
   WafTrackSelfHost,
   WafKindSelfHost,
   "AGPL-3.0 开源 $0 · 4C8G 安全优先反代一体",
   "AGPL-3.0",
   "默认集成 TLS/CRS/限流/抗扫描 · Web UI 开箱即用",
   true, true, false, "4c8g",
   MakeWafPricing(WafKindSelfHost, "4c8g", 0, 0, 0, 0m, 0m, 0m, 0m, true, true),
   "",
   "docker run -d --name bunkerweb -p 80:8080 -p 443:8443 bunkerity/bunkerweb:latest",
   "默认安全优先的全功能 Web 防护网关，开箱整合自动证书、限频与黑名单",
   "内置插件丰富适合一键托底；完整调度器与 Web UI 组合建议 4C8G 起步",
   "https://github.com/bunkerity/bunkerweb"),

  new WafCatalogSpec(
   "openappsec-ml-waf",
   "OpenAppSec",
   WafTrackSelfHost,
   WafKindSelfHost,
   "Apache-2.0 开源 $0 · 4C8G 机器学习零特征库",
   "Apache-2.0",
   "无须维护正则签名 · 本地 ML 模型拦截 0-Day 攻击",
   true, true, false, "4c8g",
   MakeWafPricing(WafKindSelfHost, "4c8g", 0, 0, 0, 0m, 0m, 0m, 0m, true, true),
   "",
   "docker run -d --name openappsec-agent -v ./appsec:/etc/cp/conf ghcr.io/openappsec/agent:latest",
   "基于上下文机器学习的开源应用安全引擎，主打零特征维护与抗 0-Day",
   "初装需经历短暂学习期校准正常流量；内存开销高于轻量静态规则引擎",
   "https://github.com/openappsec/openappsec"),

  new WafCatalogSpec(
   "anubis-pow-bot-shield",
   "Anubis (Bot Proof-of-Work)",
   WafTrackSelfHost,
   WafKindSelfHost,
   "MIT 开源 $0 · 2C4G 工作量证明拦截 AI 爬虫",
   "MIT",
   "SHA-256 浏览器算力挑战 · 零第三方隐私追踪",
   true, true, false, "2c4g",
   MakeWafPricing(WafKindSelfHost, "2c4g", 0, 0, 0, 0m, 0m, 0m, 0m, true, true),
   "",
   "docker run -d --name anubis -p 8923:8923 -e TARGET=http://app:8080 ghcr.io/techarohq/anubis:latest",
   "极轻 Go 反代工作量证明护盾，专为阻断高频无头 AI 采集爬虫设计",
   "对正常浏览器几乎无感且极省 CPU；API 接口路由需配置白名单放行非浏览器端",
   "https://github.com/TecharoHQ/anubis"),

  // ===== 2. edge_ingress_proxy (7 items: 边缘反代·自动证书·网关平替) =====
  new WafCatalogSpec(
   "caddy-v2-edge",
   "Caddy v2",
   WafTrackEdgeProxy,
   WafKindSelfHost,
   "Apache-2.0 开源 $0 · 2C4G 自动 HTTPS 零证书税",
   "Apache-2.0",
   "全自动 ACME 签发续期 + HTTP/3 + 多域名零运维",
   true, true, false, "2c4g",
   MakeWafPricing(WafKindSelfHost, "2c4g", 0, 0, 0, 0m, 0m, 0m, 0m, true, true),
   "caddy_atom",
   "docker run -d --name caddy -p 80:80 -p 443:443 -v ./Caddyfile:/etc/caddy/Caddyfile caddy:2-alpine",
   "现代 Go 边缘反代标杆，原生自动签发与续期 HTTPS 证书且原生支持 HTTP/3",
   "多租户按需签发证书务必配置 ask 校验接口，防止恶意域名耗尽 ACME 速率额度",
   "https://github.com/caddyserver/caddy"),

  new WafCatalogSpec(
   "traefik-v3-ingress",
   "Traefik v3",
   WafTrackEdgeProxy,
   WafKindSelfHost,
   "MIT 开源 $0 · 2C4G 容器云原生动态路由零税",
   "MIT",
   "自动发现 Docker/K8s 服务 + 自动 TLS + 中间件链",
   true, true, false, "2c4g",
   MakeWafPricing(WafKindSelfHost, "2c4g", 0, 0, 0, 0m, 0m, 0m, 0m, true, true),
   "traefik_atom",
   "docker run -d --name traefik -p 80:80 -p 443:443 -v /var/run/docker.sock:/var/run/docker.sock traefik:v3",
   "云原生动态边缘路由器，容器标签即生效自动配路由、限流与 TLS 证书",
   "切勿在公网暴露无鉴权的 Dashboard 端口；挂载 Docker Socket 建议使用只读代理",
   "https://github.com/traefik/traefik"),

  new WafCatalogSpec(
   "nginx-proxy-manager",
   "Nginx Proxy Manager",
   WafTrackEdgeProxy,
   WafKindSelfHost,
   "MIT 开源 $0 · 2C4G 可视化反代与证书管理",
   "MIT",
   "零手写配置可视化面板 · 一键泛域名证书与访问控制",
   true, true, false, "2c4g",
   MakeWafPricing(WafKindSelfHost, "2c4g", 0, 0, 0, 0m, 0m, 0m, 0m, true, true),
   "",
   "docker run -d --name npm -p 80:80 -p 81:81 -p 443:443 jc21/nginx-proxy-manager:latest",
   "可视化 Web 面板驱动的反向代理与 SSL 证书管理器，中小站点上手最快",
   "首次部署立即修改默认 81 端口管理密码，并将管理面限定在内网或零信任隧道",
   "https://github.com/NginxProxyManager/nginx-proxy-manager"),

  new WafCatalogSpec(
   "pingora-rust-proxy",
   "Pingora (Cloudflare OSS)",
   WafTrackEdgeProxy,
   WafKindSelfHost,
   "Apache-2.0 开源 $0 · 2C4G Rust 内存安全代理框架",
   "Apache-2.0",
   "亿级 QPS 生产同源 Rust 框架 · 极低内存与零停机热重连",
   true, true, false, "2c4g",
   MakeWafPricing(WafKindSelfHost, "2c4g", 0, 0, 0, 0m, 0m, 0m, 0m, true, true),
   "",
   "cargo new edge-gw && cargo add pingora --features lb,openssl && cargo build --release",
   "可编程 Rust 高性能网络代理底座，兼具极低内存占用与热升级不丢连接",
   "定位为代码级框架而非成品配置文件网关，适合有 Rust 定制能力的团队构建边缘",
   "https://github.com/cloudflare/pingora"),

  new WafCatalogSpec(
   "haproxy-oss-edge",
   "HAProxy OSS",
   WafTrackEdgeProxy,
   WafKindSelfHost,
   "GPL-2.0 开源 $0 · 2C4G L4/L7 极致吞吐零请求税",
   "GPL-2.0",
   "百万级并发连接 + 细粒度 Stick-Table 限频防刷",
   true, true, false, "2c4g",
   MakeWafPricing(WafKindSelfHost, "2c4g", 0, 0, 0, 0m, 0m, 0m, 0m, true, true),
   "",
   "docker run -d --name haproxy -p 80:80 -p 443:443 -v ./haproxy.cfg:/usr/local/etc/haproxy/haproxy.cfg haproxy:lts-alpine",
   "老牌工业级四/七层负载均衡与限频利器，Stick-Table 抗突发 CC 极稳",
   "配置语法偏底层且原生 ACME 生态较弱，常与外部证书续期脚本组合使用",
   "https://github.com/haproxy/haproxy"),

  new WafCatalogSpec(
   "envoy-gateway-oss",
   "Envoy Gateway",
   WafTrackEdgeProxy,
   WafKindSelfHost,
   "Apache-2.0 开源 $0 · 4C8G K8s Gateway API 旗舰",
   "Apache-2.0",
   "CNCF 毕业级数据面 · 原生 gRPC/熔断/JWT/Wasm 扩展",
   true, true, false, "4c8g",
   MakeWafPricing(WafKindSelfHost, "4c8g", 0, 0, 0, 0m, 0m, 0m, 0m, true, true),
   "",
   "helm install eg oci://docker.io/envoyproxy/gateway-helm -n envoy-gateway-system --create-namespace",
   "面向 Kubernetes Gateway API 的企业级开源流量网关，扩展与观测能力完备",
   "控制面加数据面组合资源占用高于单进程反代，中小单机建议轻量引擎",
   "https://github.com/envoyproxy/gateway"),

  new WafCatalogSpec(
   "frp-ingress-tunnel",
   "FRP Ingress",
   WafTrackEdgeProxy,
   WafKindSelfHost,
   "Apache-2.0 开源 $0 · 2C4G 私有内网穿透与多域名入口",
   "Apache-2.0",
   "自建公网边缘节点映射家庭/内网服务 · 零带宽抽成",
   true, true, false, "2c4g",
   MakeWafPricing(WafKindSelfHost, "2c4g", 0, 0, 0, 0m, 0m, 0m, 0m, true, true),
   "",
   "docker run -d --name frps --network host -v ./frps.toml:/etc/frp/frps.toml snowdreamtech/frps:latest",
   "高速开源内网穿透与边缘入口代理，支持 HTTP/HTTPS 虚拟主机与多路复用",
   "务必开启 TLS 加密传输与强 Token 鉴权，避免穿透中继端口被扫包滥用",
   "https://github.com/fatedier/frp"),

  // ===== 3. managed_cloud_waf (6 items: 商业云端托管 WAF 刺客对照) =====
  new WafCatalogSpec(
   "cloudflare-biz-ent-waf",
   "Cloudflare Business/Enterprise WAF",
   WafTrackManagedCloud,
   WafKindCloudDomain,
   "$200/域名起 + 高级 Bot/多域名企业合约按站抽税",
   "Commercial SaaS",
   "免费层仅 5 条规则 · 多站点高阶规则与 Bot 管理昂贵",
   false, false, true, "edge",
   MakeWafPricing(WafKindCloudDomain, "edge", 50, 1, 50, 200.0m, 5.0m, 120.0m, 15.0m, false, false),
   "",
   "curl -s \"https://api.cloudflare.com/client/v4/zones/<ZONE>/rulesets\" -H \"Authorization: Bearer <TOK>\"",
   "全球边缘网络覆盖强，但多域名开启商业规则集与高级防护后按域名线性涨价",
   "典型多域名席位刺客：25~100 个业务域名逐站升级付费档月费轻松突破数万元",
   "https://www.cloudflare.com/plans/"),

  new WafCatalogSpec(
   "aws-waf-shield-cloud",
   "AWS WAF + Shield",
   WafTrackManagedCloud,
   WafKindCloudReq,
   "WebACL + 规则数 + $2.6/百万请求(含Bot/日志) 叠加",
   "Commercial Cloud",
   "无永久免费 WAF 额度 · 高 QPS 与 Bot Control 账单暴涨",
   false, false, true, "cloud",
   MakeWafPricing(WafKindCloudReq, "cloud", 0, 5, 20, 180.0m, 26.0m, 15.0m, 18.0m, false, false),
   "",
   "aws wafv2 list-web-acls --scope REGIONAL --region us-east-1",
   "深度集成云原生负载均衡与 CDN，但按请求量、规则容量与 Bot 识别层层累加",
   "遭遇高频刷量攻击时仍按总请求数计费，且 Shield Advanced 仅底消即 $3000/月",
   "https://aws.amazon.com/waf/pricing/"),

  new WafCatalogSpec(
   "vercel-firewall-ent",
   "Vercel Firewall Enterprise",
   WafTrackManagedCloud,
   WafKindCloudReq,
   "企业底消 + 多域名附加 + 超额请求与规则阶梯计费",
   "Commercial SaaS",
   "Hobby 档规则极少 · 生产高阶防护与自定义规则锁企业版",
   false, false, true, "saas",
   MakeWafPricing(WafKindCloudReq, "saas", 20, 5, 20, 600.0m, 22.0m, 35.0m, 25.0m, false, false),
   "",
   "curl -s \"https://api.vercel.com/v1/security/firewall/config\" -H \"Authorization: Bearer <TOK>\"",
   "前端部署平台一体化边缘防火墙，配置便捷但高阶自定义规则绑定高价企业套餐",
   "高流量 API 与多租户自定义域名叠加极易触发超额账单，核心入口建议前置自建",
   "https://vercel.com/pricing"),

  new WafCatalogSpec(
   "fastly-nextgen-waf",
   "Fastly Next-Gen WAF",
   WafTrackManagedCloud,
   WafKindCloudBot,
   "$1500 起步底消 + 站点扩充 + 超额请求与高阶规则费",
   "Commercial SaaS",
   "无免费层 · 企业级边缘检测按月固定底消加流量抽税",
   false, false, true, "cloud",
   MakeWafPricing(WafKindCloudBot, "cloud", 50, 5, 50, 1500.0m, 30.0m, 55.0m, 20.0m, false, false),
   "",
   "curl -s \"https://dashboard.signalsciences.net/api/v0/corps/<CORP>/sites\" -H \"x-api-token: <TOK>\"",
   "主打低误报的商业新一代云端应用防火墙，面向中大型企业按站点与流量收费",
   "高额固定起步门槛对中小研发极不友好，切开源语义自建方案可立省 99% 以上",
   "https://www.fastly.com/pricing"),

  new WafCatalogSpec(
   "cn-cloud-waf-commercial",
   "Aliyun/Tencent Commercial WAF",
   WafTrackManagedCloud,
   WafKindCloudDomain,
   "国内云企业/旗舰包月 + 域名扩展包 + QPS/Bot 增值包",
   "Commercial Cloud",
   "免费/基础档限极低 QPS · 生产防爬虫与多域名需叠包",
   false, false, true, "cloud",
   MakeWafPricing(WafKindCloudDomain, "cloud", 50, 10, 50, 480.0m, 18.0m, 28.0m, 12.0m, false, false),
   "",
   "aliyun waf-openapi DescribeDomainNames --InstanceId <WAF_INST_ID>",
   "国内主流公有云托管安全防火墙，等保合规便捷但域名数与 QPS 扩展包价格高昂",
   "业务域名超过基础配额或遇到突发脉冲 QPS 极易触发弹性后付费账单飙升",
   "https://www.aliyun.com/product/waf"),

  new WafCatalogSpec(
   "datadome-bot-assassin",
   "DataDome",
   WafTrackManagedCloud,
   WafKindCloudBot,
   "$2400 起步底消 + $95/千万请求阶梯 + 多域名附加费",
   "Commercial SaaS",
   "仅短期试用无永久免费 · 高 QPS 防爬按请求量陡峭抽税",
   false, false, true, "saas",
   MakeWafPricing(WafKindCloudBot, "saas", 50, 5, 50, 2400.0m, 95.0m, 60.0m, 30.0m, false, false),
   "",
   "curl -s \"https://api.datadome.co/1.1/protection\" -H \"x-datadome-key: <KEY>\"",
   "高端商业实时反爬与反欺诈防护服务，按保护域名与千万级请求量阶梯计费",
   "头号防爬账单刺客：高 QPS 场景月费动辄数万至十余万元，自建护盾可省 99.8%",
   "https://datadome.co/pricing/")
 };

 internal static decimal ClampWafEdgeUsdCny(decimal rawRate) {
  if (rawRate <= 0m) return WafFallbackUsdCny;
  if (rawRate < WafMinUsdCny) return WafMinUsdCny;
  if (rawRate > WafMaxUsdCny) return WafMaxUsdCny;
  return WafRoundClean(rawRate, 4);
 }

 static decimal WafRoundClean(decimal value, int decimals) {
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

 static string WafCleanText(string raw, int maxLen) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  string s;
  try {
   s = wafControlCharRegex.Replace(raw, " ").Trim();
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

 static bool WafTryParseDecimal(object raw, out decimal value) {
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

 static string WafGetDictString(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return "";
  return Convert.ToString(obj, CultureInfo.InvariantCulture) ?? "";
 }

 static bool WafGetDictBool(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return false;
  if (obj is bool) return (bool)obj;
  string s = Convert.ToString(obj, CultureInfo.InvariantCulture);
  return string.Equals(s, "true", StringComparison.OrdinalIgnoreCase);
 }

 internal static string WafSanitizeHttpsUrl(string rawUrl) {
  if (string.IsNullOrWhiteSpace(rawUrl)) return "";
  Uri parsed;
  if (Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out parsed) && IsSafeHttpsUri(parsed)) {
   return parsed.AbsoluteUri;
  }
  return "";
 }

 static string WafNormalizeIsoTimestamp(string raw) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  DateTimeOffset dt;
  if (DateTimeOffset.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt)) {
   return dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  }
  return WafCleanText(raw, 24);
 }

 static bool WafTryReadUsdCnyFromFxFile(string path, out decimal rate) {
  rate = 0m;
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
  try {
   string raw = ReadTextReadOnlyShared(path);
   if (!IsLikelyValidJson(raw)) return false;
   var root = Codec().DeserializeObject(raw) as Dictionary<string, object>;
   if (root == null) return false;

   object topObj;
   decimal parsed;
   if ((root.TryGetValue("fx_usd_cny", out topObj) || root.TryGetValue("usd_cny", out topObj))
    && WafTryParseDecimal(topObj, out parsed)
    && parsed > 0m) {
    rate = ClampWafEdgeUsdCny(parsed);
    return true;
   }

   object curObj;
   if (root.TryGetValue("currencies", out curObj)) {
    var list = curObj as IList;
    if (list != null) {
     for (int i = 0; i < list.Count; i++) {
      var cur = list[i] as Dictionary<string, object>;
      if (cur == null) continue;
      if (!string.Equals(WafGetDictString(cur, "code").Trim(), "USD", StringComparison.OrdinalIgnoreCase)) continue;
      object cnyObj;
      if (cur.TryGetValue("cny_per_unit", out cnyObj) && WafTryParseDecimal(cnyObj, out parsed) && parsed > 0m) {
       rate = ClampWafEdgeUsdCny(parsed);
       return true;
      }
      object upcObj;
      decimal upc;
      if (cur.TryGetValue("units_per_cny", out upcObj) && WafTryParseDecimal(upcObj, out upc) && upc > 0.05m) {
       rate = ClampWafEdgeUsdCny(1m / upc);
       return true;
      }
     }
    }
   }
  } catch (Exception) { }
  return false;
 }

 static bool WafTryReadUsdCnyFromHead(string path, out decimal rate) {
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
    var m = wafUsdCnyHeadRegex.Match(head);
    decimal parsed;
    if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed) && parsed > 0m) {
     rate = ClampWafEdgeUsdCny(parsed);
     return true;
    }
   } catch (RegexMatchTimeoutException) { }
  } catch (Exception) { }
  return false;
 }

 internal static decimal ReadWafEdgeUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return WafFallbackUsdCny;
  decimal rate;
  if (WafTryReadUsdCnyFromFxFile(Path.Combine(cacheDir, "live-fx-payment.json"), out rate)) return rate;
  if (WafTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-sms-prices.json"), out rate)) return rate;
  if (WafTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-model-radar.json"), out rate)) return rate;
  return WafFallbackUsdCny;
 }

 internal static WafVpsBench ParseWafEdgeVpsBenchmarks(string vpsRaw, decimal usdCny) {
  decimal safeFx = ClampWafEdgeUsdCny(usdCny);
  var result = new WafVpsBench {
   Vps2C4GCnyMo = WafFallbackVps2C4GCnyMo,
   Vps2C4GLabel = "2C4G NVMe VPS 基准",
   Vps4C8GCnyMo = WafFallbackVps4C8GCnyMo,
   Vps4C8GLabel = "4C8G NVMe VPS 基准",
   Vps8C16GCnyMo = WafFallbackVps8C16GCnyMo,
   Vps8C16GLabel = "8C16G NVMe VPS 基准"
  };

  if (string.IsNullOrWhiteSpace(vpsRaw) || !IsLikelyValidJson(vpsRaw)) return result;

  try {
   var root = Codec().DeserializeObject(vpsRaw) as Dictionary<string, object>;
   if (root == null) return result;
   object rowsObj;
   if (!root.TryGetValue("rows", out rowsObj)) return result;
   var rows = rowsObj as IList;
   if (rows == null || rows.Count == 0) return result;

   decimal nvme2Usd = decimal.MaxValue, any2Usd = decimal.MaxValue;
   string nvme2Label = "", any2Label = "";
   decimal nvme4Usd = decimal.MaxValue, any4Usd = decimal.MaxValue;
   string nvme4Label = "", any4Label = "";
   decimal nvme8Usd = decimal.MaxValue, any8Usd = decimal.MaxValue;
   string nvme8Label = "", any8Label = "";

   for (int i = 0; i < rows.Count; i++) {
    var row = rows[i] as Dictionary<string, object>;
    if (row == null) continue;
    object pObj, cObj, rObj;
    decimal priceUsd, vcpu, ramGb;
    if (!row.TryGetValue("price_usd_month", out pObj) || !WafTryParseDecimal(pObj, out priceUsd) || priceUsd <= 0.2m) continue;
    if (!row.TryGetValue("vcpu", out cObj) || !WafTryParseDecimal(cObj, out vcpu) || vcpu < 2m) continue;
    if (!row.TryGetValue("ram_gb", out rObj) || !WafTryParseDecimal(rObj, out ramGb) || ramGb < 4m) continue;

    string stType = WafGetDictString(row, "storage_type").Trim().ToLowerInvariant();
    bool isNvme = string.Equals(stType, "nvme", StringComparison.Ordinal);

    string prov = WafCleanText(WafGetDictString(row, "provider"), 20);
    string plan = WafCleanText(WafGetDictString(row, "plan"), 24);
    string baseLabel = string.IsNullOrEmpty(plan) ? prov : (prov + " " + plan);
    string specTag = " (" + Convert.ToInt32(Math.Floor(vcpu)).ToString(CultureInfo.InvariantCulture) + "C"
     + Convert.ToInt32(Math.Floor(ramGb)).ToString(CultureInfo.InvariantCulture) + "G"
     + (isNvme ? " NVMe" : "") + ")";
    string fullLabel = baseLabel + specTag;

    if (vcpu >= 2m && ramGb >= 4m) {
     if (priceUsd < any2Usd) { any2Usd = priceUsd; any2Label = fullLabel; }
     if (isNvme && priceUsd < nvme2Usd) { nvme2Usd = priceUsd; nvme2Label = fullLabel; }
    }
    if (vcpu >= 4m && ramGb >= 8m) {
     if (priceUsd < any4Usd) { any4Usd = priceUsd; any4Label = fullLabel; }
     if (isNvme && priceUsd < nvme4Usd) { nvme4Usd = priceUsd; nvme4Label = fullLabel; }
    }
    if (vcpu >= 8m && ramGb >= 16m) {
     if (priceUsd < any8Usd) { any8Usd = priceUsd; any8Label = fullLabel; }
     if (isNvme && priceUsd < nvme8Usd) { nvme8Usd = priceUsd; nvme8Label = fullLabel; }
    }
   }

   decimal best2 = nvme2Usd < decimal.MaxValue ? nvme2Usd : any2Usd;
   string lbl2 = nvme2Usd < decimal.MaxValue ? nvme2Label : any2Label;
   decimal best4 = nvme4Usd < decimal.MaxValue ? nvme4Usd : any4Usd;
   string lbl4 = nvme4Usd < decimal.MaxValue ? nvme4Label : any4Label;
   decimal best8 = nvme8Usd < decimal.MaxValue ? nvme8Usd : any8Usd;
   string lbl8 = nvme8Usd < decimal.MaxValue ? nvme8Label : any8Label;

   if (best2 < decimal.MaxValue) {
    result.Vps2C4GCnyMo = WafRoundClean(best2 * safeFx, 2);
    result.Vps2C4GLabel = WafCleanText(lbl2, 44);
   }
   if (best4 < decimal.MaxValue) {
    result.Vps4C8GCnyMo = WafRoundClean(best4 * safeFx, 2);
    result.Vps4C8GLabel = WafCleanText(lbl4, 44);
   }
   if (best8 < decimal.MaxValue) {
    result.Vps8C16GCnyMo = WafRoundClean(best8 * safeFx, 2);
    result.Vps8C16GLabel = WafCleanText(lbl8, 44);
   }
  } catch (Exception) { }

  return result;
 }

 internal static WafBackupBench ParseWafEdgeBackupBenchmark(string cdnStorageRaw, decimal usdCny) {
  decimal safeFx = ClampWafEdgeUsdCny(usdCny);
  var result = new WafBackupBench {
   UsdGbMo = WafFallbackBackupUsdGbMo,
   CnyGbMo = WafFallbackBackupCnyGbMo,
   Label = "Backblaze B2 / R2 零出站冷归档"
  };

  if (!string.IsNullOrWhiteSpace(cdnStorageRaw) && IsLikelyValidJson(cdnStorageRaw)) {
   try {
    var root = Codec().DeserializeObject(cdnStorageRaw) as Dictionary<string, object>;
    object itemsObj;
    if (root != null && root.TryGetValue("items", out itemsObj)) {
     var list = itemsObj as IList;
     if (list != null) {
      decimal bestUsd = decimal.MaxValue;
      string bestLabel = "";
      for (int i = 0; i < list.Count; i++) {
       var row = list[i] as Dictionary<string, object>;
       if (row == null) continue;
       if (!WafGetDictBool(row, "zero_egress")) continue;
       decimal storageUsd = 0m;
       decimal minUsd = 0m;
       object sObj, mObj;
       if (!row.TryGetValue("storage_usd_gb_mo", out sObj) || !WafTryParseDecimal(sObj, out storageUsd) || storageUsd <= 0.0005m || storageUsd > 1.0m) continue;
       if (row.TryGetValue("min_monthly_usd", out mObj)) WafTryParseDecimal(mObj, out minUsd);
       if (minUsd > 0m) continue;
       if (storageUsd < bestUsd) {
        bestUsd = storageUsd;
        string name = WafCleanText(WafGetDictString(row, "name"), 36);
        bestLabel = string.IsNullOrEmpty(name) ? WafGetDictString(row, "id") : name;
       }
      }
      if (bestUsd < decimal.MaxValue) {
       result.UsdGbMo = WafRoundClean(bestUsd, 4);
       result.CnyGbMo = WafRoundClean(bestUsd * safeFx, 4);
       result.Label = WafCleanText(bestLabel, 44);
       return result;
      }
     }
    }
   } catch (Exception) { }
  }

  return result;
 }

 internal static string NormalizeWafProfile(string profile) {
  if (string.Equals(profile, "high_qps_bot", StringComparison.OrdinalIgnoreCase)) return "high_qps_bot";
  if (string.Equals(profile, "multi_domain_ssl", StringComparison.OrdinalIgnoreCase)) return "multi_domain_ssl";
  return WafBaselineProfile;
 }

 internal static decimal ComputeWafEdgeMonthlyCny(
  WafPricingParams p,
  int reqMillions,
  int domains,
  int rules,
  string profile,
  decimal fxUsdCny,
  decimal vps2c4gCnyMo,
  decimal vps4c8gCnyMo,
  decimal vps8c16gCnyMo,
  decimal backupGbCnyMo) {
  if (p == null) return 0m;

  decimal safeFx = ClampWafEdgeUsdCny(fxUsdCny);
  int safeReqM = reqMillions < 1 ? 1 : reqMillions;
  int safeDomains = domains < 1 ? 1 : domains;
  int safeRules = rules < 1 ? 1 : rules;
  string safeProfile = NormalizeWafProfile(profile);

  decimal safeVps2 = vps2c4gCnyMo > 0m ? vps2c4gCnyMo : WafFallbackVps2C4GCnyMo;
  decimal safeVps4 = vps4c8gCnyMo > 0m ? vps4c8gCnyMo : WafFallbackVps4C8GCnyMo;
  decimal safeVps8 = vps8c16gCnyMo > 0m ? vps8c16gCnyMo : WafFallbackVps8C16GCnyMo;
  decimal safeBackupCny = backupGbCnyMo > 0m ? backupGbCnyMo : WafFallbackBackupCnyGbMo;

  decimal reqFactor = string.Equals(safeProfile, "high_qps_bot", StringComparison.Ordinal)
   ? 1.35m
   : (string.Equals(safeProfile, "multi_domain_ssl", StringComparison.Ordinal) ? 0.85m : 1.0m);
  decimal domainFactor = string.Equals(safeProfile, "multi_domain_ssl", StringComparison.Ordinal)
   ? 1.30m
   : (string.Equals(safeProfile, "high_qps_bot", StringComparison.Ordinal) ? 0.90m : 1.0m);
  decimal ruleFactor = string.Equals(safeProfile, "high_qps_bot", StringComparison.Ordinal)
   ? 1.20m
   : (string.Equals(safeProfile, "multi_domain_ssl", StringComparison.Ordinal) ? 1.10m : 1.0m);

  string kind = string.IsNullOrEmpty(p.kind) ? WafKindCloudReq : p.kind;

  if (string.Equals(kind, WafKindSelfHost, StringComparison.Ordinal)) {
   int highDims = (safeReqM >= 500 ? 1 : 0)
    + (safeReqM >= 2000 ? 1 : 0)
    + (safeDomains >= 100 ? 1 : 0)
    + (safeRules >= 500 ? 1 : 0)
    + ((string.Equals(safeProfile, "high_qps_bot", StringComparison.Ordinal) && safeReqM >= 500) ? 1 : 0);
   string tier = string.IsNullOrEmpty(p.vps_tier) ? "2c4g" : p.vps_tier.ToLowerInvariant();
   decimal hostCny;
   if (string.Equals(tier, "2c4g", StringComparison.Ordinal)) {
    hostCny = highDims == 0 ? safeVps2
     : (highDims == 1 ? safeVps4
     : (highDims == 2 ? safeVps8 : (safeVps8 * 2m)));
   } else {
    hostCny = highDims == 0 ? safeVps4
     : (highDims == 1 ? safeVps8
     : (highDims == 2 ? (safeVps8 * 2m) : (safeVps8 * 3m)));
   }

   decimal logGb = ((decimal)safeReqM * 0.45m * reqFactor)
    + ((decimal)safeDomains * 0.20m * domainFactor)
    + ((decimal)safeRules * 0.05m * ruleFactor);
   decimal archiveCny = logGb * safeBackupCny;
   return WafRoundClean(hostCny + archiveCny, 2);
  }

  decimal effReqM = (decimal)safeReqM * reqFactor;
  decimal effDomains = (decimal)safeDomains * domainFactor;
  decimal effRules = (decimal)safeRules * ruleFactor;

  decimal billableReq10M = effReqM > (decimal)p.free_req_m ? ((effReqM - (decimal)p.free_req_m) / 10m) : 0m;
  decimal billableDomains = effDomains > (decimal)p.free_domains ? (effDomains - (decimal)p.free_domains) : 0m;
  decimal billableRules10 = effRules > (decimal)p.free_rules ? ((effRules - (decimal)p.free_rules) / 10m) : 0m;

  decimal totalUsd = p.base_usd
   + (billableReq10M * p.per_10m_req_usd)
   + (billableDomains * p.per_domain_usd)
   + (billableRules10 * p.per_10_rules_usd);
  if (totalUsd < 0m) totalUsd = 0m;
  return WafRoundClean(totalUsd * safeFx, 2);
 }

 internal static bool WafIsRollingTag(string tag) {
  if (string.IsNullOrWhiteSpace(tag)) return true;
  try {
   return wafRollingTagRegex.IsMatch(tag.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 internal static bool WafIsPrereleaseTag(string value) {
  if (string.IsNullOrWhiteSpace(value)) return false;
  string cleaned = value.Trim();
  try {
   cleaned = wafReleasedSuffixRegex.Replace(cleaned, "");
  } catch (RegexMatchTimeoutException) { }
  if (WafIsRollingTag(cleaned)) return true;
  try {
   return wafPrereleaseTagRegex.IsMatch(cleaned);
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static bool WafIsSecondaryTag(string value) {
  if (string.IsNullOrWhiteSpace(value)) return false;
  try {
   return wafSecondaryTagRegex.IsMatch(value.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static string WafExtractRawTag(string releaseUrl, string entryId) {
  if (!string.IsNullOrEmpty(releaseUrl)) {
   try {
    var m = wafReleaseTagUrlRegex.Match(releaseUrl);
    if (m.Success) {
     string rawTag = m.Groups[1].Value;
     try { rawTag = Uri.UnescapeDataString(rawTag); } catch (Exception) { }
     return WafCleanText(rawTag.Trim('/'), 64);
    }
   } catch (RegexMatchTimeoutException) { }
  }
  if (!string.IsNullOrEmpty(entryId)) {
   try {
    var m = wafAtomIdTagRegex.Match(entryId);
    if (m.Success) {
     return WafCleanText(m.Groups[1].Value.Trim('/'), 64);
    }
   } catch (RegexMatchTimeoutException) { }
  }
  return "";
 }

 static string WafNormalizeReleaseTag(string rawTag) {
  string cleaned = WafCleanText(rawTag, 48);
  if (string.IsNullOrEmpty(cleaned)) return "";
  try {
   cleaned = wafReleasedSuffixRegex.Replace(cleaned, "");
  } catch (RegexMatchTimeoutException) { }
  try {
   var m = wafSemverExtractRegex.Match(cleaned);
   if (m.Success) {
    return "v" + m.Groups[1].Value;
   }
  } catch (RegexMatchTimeoutException) { }
  return WafCleanText(cleaned, 36);
 }

 static string WafExtractReleaseVersion(string releaseUrl, string entryId, string entryTitle) {
  string rawTag = WafExtractRawTag(releaseUrl, entryId);
  if (!string.IsNullOrEmpty(rawTag)) {
   string norm = WafNormalizeReleaseTag(rawTag);
   if (!string.IsNullOrEmpty(norm)) return norm;
  }
  return WafNormalizeReleaseTag(entryTitle);
 }

 internal static WafAtomReleaseInfo ParseWafEdgeReleaseAtom(string xmlRaw, string fallbackRepo) {
  var result = new WafAtomReleaseInfo { Ok = false, Version = "", ReleasedAt = "", ReleaseUrl = "" };
  if (string.IsNullOrWhiteSpace(xmlRaw)) return result;

  try {
   var settings = new XmlReaderSettings {
    DtdProcessing = DtdProcessing.Prohibit,
    XmlResolver = null,
    MaxCharactersInDocument = 4000000,
    IgnoreComments = true,
    IgnoreWhitespace = true
   };

   WafAtomReleaseInfo primaryStable = null;
   WafAtomReleaseInfo primaryPrerelease = null;
   WafAtomReleaseInfo secondaryStable = null;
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

      string safeLink = WafSanitizeHttpsUrl(linkHref);
      if (string.IsNullOrEmpty(safeLink) && !string.IsNullOrEmpty(fallbackRepo)) {
       safeLink = WafSanitizeHttpsUrl("https://github.com/" + fallbackRepo + "/releases");
      }
      string rawTag = WafExtractRawTag(safeLink, entryId);
      string version = WafExtractReleaseVersion(safeLink, entryId, title);
      string normDate = WafNormalizeIsoTimestamp(updated);

      if (!string.IsNullOrEmpty(version)) {
       bool isRolling = WafIsRollingTag(version) || (!string.IsNullOrEmpty(rawTag) && WafIsRollingTag(rawTag));
       bool isPrerelease = WafIsPrereleaseTag(version) || WafIsPrereleaseTag(rawTag) || WafIsPrereleaseTag(title);
       bool isSecondary = WafIsSecondaryTag(rawTag);

       if (!isRolling) {
        var cand = new WafAtomReleaseInfo {
         Ok = true,
         Version = version,
         ReleasedAt = normDate,
         ReleaseUrl = safeLink
        };
        if (!isPrerelease) {
         if (isSecondary) {
          if (secondaryStable == null) secondaryStable = cand;
         } else {
          primaryStable = cand;
          break;
         }
        } else if (!isSecondary && primaryPrerelease == null) {
         primaryPrerelease = cand;
        }
       }
      }

      if (entriesSeen >= WafMaxAtomEntries) break;
     }
    }
   }

   if (primaryStable != null) return primaryStable;
   if (primaryPrerelease != null) return primaryPrerelease;
   if (secondaryStable != null) return secondaryStable;
  } catch (XmlException) {
   throw;
  } catch (Exception) { }

  return result;
 }

 internal static bool IsValidRecentWafEdgeSnapshot(string existingRaw, DateTime utcNow) {
  if (string.IsNullOrWhiteSpace(existingRaw) || !IsLikelyValidJson(existingRaw)) return false;
  try {
   var root = Codec().DeserializeObject(existingRaw) as Dictionary<string, object>;
   if (root == null) return false;
   object itemsObj;
   if (!root.TryGetValue("items", out itemsObj)) return false;
   var list = itemsObj as IList;
   if (list == null || list.Count < 20) return false;
   string upd = WafGetDictString(root, "updated_at");
   DateTimeOffset dt;
   if (!string.IsNullOrWhiteSpace(upd)
    && DateTimeOffset.TryParse(upd, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt)) {
    TimeSpan age = utcNow - dt.UtcDateTime;
    return age >= TimeSpan.FromMinutes(-15) && age <= TimeSpan.FromHours(24);
   }
   return true;
  } catch (Exception) {
   return false;
  }
 }

 static WafPriorCache ParseExistingWafEdge(string existingRaw) {
  var prior = new WafPriorCache {
   Sources = new Dictionary<string, WafAtomReleaseInfo>(8, StringComparer.OrdinalIgnoreCase),
   Items = new Dictionary<string, WafPriorItem>(24, StringComparer.OrdinalIgnoreCase)
  };
  if (string.IsNullOrWhiteSpace(existingRaw) || !IsLikelyValidJson(existingRaw)) return prior;

  try {
   var root = Codec().DeserializeObject(existingRaw) as Dictionary<string, object>;
   if (root == null) return prior;

   object srcObj;
   if (root.TryGetValue("sources", out srcObj)) {
    var srcDict = srcObj as Dictionary<string, object>;
    if (srcDict != null) {
     string[] keys = new string[] {
      "safeline_atom", "caddy_atom", "traefik_atom", "crowdsec_atom", "coraza_atom"
     };
     for (int i = 0; i < keys.Length; i++) {
      object sVal;
      if (!srcDict.TryGetValue(keys[i], out sVal)) continue;
      var sd = sVal as Dictionary<string, object>;
      if (sd == null) continue;
      string ver = WafCleanText(WafGetDictString(sd, "version"), 36);
      string relAt = WafNormalizeIsoTimestamp(WafGetDictString(sd, "released_at"));
      string sUrl = WafSanitizeHttpsUrl(WafGetDictString(sd, "url"));
      if (!string.IsNullOrEmpty(ver)) {
       prior.Sources[keys[i]] = new WafAtomReleaseInfo {
        Ok = false,
        Version = ver,
        ReleasedAt = relAt,
        ReleaseUrl = sUrl
       };
      }
     }
    }
   }

   object itemsObj;
   if (root.TryGetValue("items", out itemsObj)) {
    var list = itemsObj as IList;
    if (list != null) {
     for (int i = 0; i < list.Count; i++) {
      var row = list[i] as Dictionary<string, object>;
      if (row == null) continue;
      string id = WafCleanText(WafGetDictString(row, "id"), 48);
      if (string.IsNullOrEmpty(id)) continue;
      prior.Items[id] = new WafPriorItem {
       LatestVersion = WafCleanText(WafGetDictString(row, "latest_version"), 36),
       ReleasedAt = WafNormalizeIsoTimestamp(WafGetDictString(row, "released_at"))
      };
     }
    }
   }
  } catch (Exception) {
   prior.Sources.Clear();
   prior.Items.Clear();
  }

  return prior;
 }

 static WafSourceStatus BuildWafSourceStatus(
  string key,
  string labelPrefix,
  string defaultUrl,
  Dictionary<string, WafAtomReleaseInfo> liveAtoms,
  WafPriorCache prior) {
  WafAtomReleaseInfo live = null;
  if (liveAtoms != null) liveAtoms.TryGetValue(key, out live);
  bool ok = live != null && live.Ok && !string.IsNullOrEmpty(live.Version);

  WafAtomReleaseInfo prev = null;
  if (prior != null && prior.Sources != null) prior.Sources.TryGetValue(key, out prev);

  string ver = ok ? WafCleanText(live.Version, 36) : (prev != null ? WafCleanText(prev.Version, 36) : "");
  string relAt = ok ? WafNormalizeIsoTimestamp(live.ReleasedAt) : (prev != null ? WafNormalizeIsoTimestamp(prev.ReleasedAt) : "");
  string sUrl = ok ? WafSanitizeHttpsUrl(live.ReleaseUrl) : (prev != null ? WafSanitizeHttpsUrl(prev.ReleaseUrl) : "");
  if (string.IsNullOrEmpty(sUrl)) sUrl = defaultUrl;

  string detail = ok
   ? (labelPrefix + " " + ver)
   : (!string.IsNullOrEmpty(ver) ? ("Cached " + ver) : "");

  return new WafSourceStatus {
   ok = ok,
   detail = WafCleanText(detail, 48),
   version = ver,
   released_at = relAt,
   count = ok ? 1 : 0,
   url = sUrl
  };
 }

 static bool WafResolveAtomVersion(
  string sourceKey,
  Dictionary<string, WafAtomReleaseInfo> liveAtoms,
  WafPriorCache prior,
  out string version,
  out string releasedAt) {
  version = "";
  releasedAt = "";
  if (string.IsNullOrEmpty(sourceKey)) return false;

  WafAtomReleaseInfo liveRel = null;
  if (liveAtoms != null) liveAtoms.TryGetValue(sourceKey, out liveRel);
  if (liveRel != null && liveRel.Ok && !string.IsNullOrEmpty(liveRel.Version)) {
   version = WafCleanText(liveRel.Version, 36);
   releasedAt = WafNormalizeIsoTimestamp(liveRel.ReleasedAt);
   return true;
  }

  WafAtomReleaseInfo prevSrc = null;
  if (prior != null && prior.Sources != null && prior.Sources.TryGetValue(sourceKey, out prevSrc) && !string.IsNullOrEmpty(prevSrc.Version)) {
   version = WafCleanText(prevSrc.Version, 36);
   releasedAt = WafNormalizeIsoTimestamp(prevSrc.ReleasedAt);
  }
  return false;
 }

 internal static string BuildWafEdgeAltRadarJson(
  Dictionary<string, WafAtomReleaseInfo> liveAtoms,
  string vpsPricesRaw,
  string cdnStorageRaw,
  string existingCacheRaw,
  decimal usdCny) {
  var prior = ParseExistingWafEdge(existingCacheRaw);
  decimal safeFx = ClampWafEdgeUsdCny(usdCny);

  var srcSafeLine = BuildWafSourceStatus("safeline_atom", "SafeLine", "https://github.com/chaitin/SafeLine/releases", liveAtoms, prior);
  var srcCaddy = BuildWafSourceStatus("caddy_atom", "Caddy", "https://github.com/caddyserver/caddy/releases", liveAtoms, prior);
  var srcTraefik = BuildWafSourceStatus("traefik_atom", "Traefik", "https://github.com/traefik/traefik/releases", liveAtoms, prior);
  var srcCrowdSec = BuildWafSourceStatus("crowdsec_atom", "CrowdSec", "https://github.com/crowdsecurity/crowdsec/releases", liveAtoms, prior);
  var srcCoraza = BuildWafSourceStatus("coraza_atom", "Coraza", "https://github.com/corazawaf/coraza/releases", liveAtoms, prior);

  int liveFeedsOk = (srcSafeLine.ok ? 1 : 0)
   + (srcCaddy.ok ? 1 : 0)
   + (srcTraefik.ok ? 1 : 0)
   + (srcCrowdSec.ok ? 1 : 0)
   + (srcCoraza.ok ? 1 : 0);

  // All-5 source failure guard: return null to preserve prior cache file
  if (liveFeedsOk == 0) {
   return null;
  }

  var vpsBench = ParseWafEdgeVpsBenchmarks(vpsPricesRaw, safeFx);
  var backupBench = ParseWafEdgeBackupBenchmark(cdnStorageRaw, safeFx);

  var baseCosts = new decimal[wafCatalog.Length];
  decimal assassinPeakCny = 0m;
  string assassinPeakLabel = "";
  decimal bestSelfhostCny = decimal.MaxValue;

  for (int i = 0; i < wafCatalog.Length; i++) {
   var spec = wafCatalog[i];
   decimal cny = ComputeWafEdgeMonthlyCny(
    spec.Pricing,
    WafBaselineReqMillions, WafBaselineDomains, WafBaselineRules, WafBaselineProfile,
    safeFx, vpsBench.Vps2C4GCnyMo, vpsBench.Vps4C8GCnyMo, vpsBench.Vps8C16GCnyMo, backupBench.CnyGbMo);
   baseCosts[i] = cny;
   if (spec.IsAssassinRef && cny > assassinPeakCny) {
    assassinPeakCny = cny;
    assassinPeakLabel = spec.Name;
   }
   if (spec.SelfhostCapable && cny < bestSelfhostCny) {
    bestSelfhostCny = cny;
   }
  }
  if (bestSelfhostCny == decimal.MaxValue) bestSelfhostCny = vpsBench.Vps2C4GCnyMo;

  var items = new List<WafCatalogItem>(wafCatalog.Length);
  int wafBotCnt = 0;
  int proxyCnt = 0;
  int managedCnt = 0;
  int selfhostCnt = 0;
  int zeroReqTaxCnt = 0;
  decimal maxSavedCny = 0m;

  for (int i = 0; i < wafCatalog.Length; i++) {
   var spec = wafCatalog[i];
   string safeUrl = WafSanitizeHttpsUrl(spec.Url);
   if (string.IsNullOrEmpty(safeUrl)) continue;

   WafPriorItem priorItem = null;
   prior.Items.TryGetValue(spec.Id, out priorItem);

   string latestVer = "";
   string releasedAt = "";
   bool sourceMatched = false;

   if (!string.IsNullOrEmpty(spec.SourceKey)) {
    string v1, d1;
    bool ok1 = WafResolveAtomVersion(spec.SourceKey, liveAtoms, prior, out v1, out d1);
    sourceMatched = ok1;
    if (!string.IsNullOrEmpty(v1)) {
     latestVer = v1;
     releasedAt = d1;
    } else if (priorItem != null && !string.IsNullOrEmpty(priorItem.LatestVersion)) {
     latestVer = WafCleanText(priorItem.LatestVersion, 36);
     releasedAt = WafNormalizeIsoTimestamp(priorItem.ReleasedAt);
    }
   }

   decimal estCny = baseCosts[i];
   decimal savedCny = WafRoundClean(assassinPeakCny - estCny, 2);
   if (savedCny < 0m) savedCny = 0m;

   if (string.Equals(spec.Track, WafTrackSelfHost, StringComparison.Ordinal)) wafBotCnt++;
   else if (string.Equals(spec.Track, WafTrackEdgeProxy, StringComparison.Ordinal)) proxyCnt++;
   else if (string.Equals(spec.Track, WafTrackManagedCloud, StringComparison.Ordinal)) managedCnt++;

   if (spec.SelfhostCapable) selfhostCnt++;
   if (spec.ZeroReqTax) zeroReqTaxCnt++;
   if (savedCny > maxSavedCny) maxSavedCny = savedCny;

   items.Add(new WafCatalogItem {
    id = spec.Id,
    name = spec.Name,
    track = spec.Track,
    kind = spec.Kind,
    billing_model = WafCleanText(spec.BillingModel, 44),
    license = WafCleanText(spec.License, 20),
    free_tier = WafCleanText(spec.FreeTier, 44),
    selfhost_capable = spec.SelfhostCapable,
    zero_req_tax = spec.ZeroReqTax,
    is_assassin_ref = spec.IsAssassinRef,
    vps_tier = WafCleanText(spec.VpsTier, 10),
    source_key = WafCleanText(spec.SourceKey, 24),
    est_cny_baseline = estCny,
    vs_assassin_saved_cny = savedCny,
    pricing_params = spec.Pricing,
    latest_version = latestVer,
    released_at = releasedAt,
    source_matched = sourceMatched,
    quick_cmd = WafCleanText(spec.QuickCmd, 104),
    summary = WafCleanText(spec.Summary, 48),
    pitfall_note = WafCleanText(spec.PitfallNote, 48),
    url = safeUrl
   });
  }

  string nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  var payload = new WafRadarPayload {
   updated_at = nowIso,
   fx_usd_cny = safeFx,
   sources = new WafSources {
    safeline_atom = srcSafeLine,
    caddy_atom = srcCaddy,
    traefik_atom = srcTraefik,
    crowdsec_atom = srcCrowdSec,
    coraza_atom = srcCoraza
   },
   benchmarks = new WafBenchmarks {
    vps_2c4g_monthly_cny = vpsBench.Vps2C4GCnyMo,
    vps_2c4g_label = vpsBench.Vps2C4GLabel,
    vps_4c8g_monthly_cny = vpsBench.Vps4C8GCnyMo,
    vps_4c8g_label = vpsBench.Vps4C8GLabel,
    vps_8c16g_monthly_cny = vpsBench.Vps8C16GCnyMo,
    vps_8c16g_label = vpsBench.Vps8C16GLabel,
    backup_gb_monthly_cny = backupBench.CnyGbMo,
    backup_gb_monthly_usd = backupBench.UsdGbMo,
    backup_storage_label = backupBench.Label,
    baseline_req_millions = WafBaselineReqMillions,
    baseline_domains = WafBaselineDomains,
    baseline_rules = WafBaselineRules,
    baseline_profile = WafBaselineProfile,
    assassin_peak_baseline_cny = WafRoundClean(assassinPeakCny, 2),
    assassin_peak_label = WafCleanText(assassinPeakLabel, 44),
    best_selfhost_baseline_cny = WafRoundClean(bestSelfhostCny, 2),
    max_saved_baseline_cny = WafRoundClean(maxSavedCny, 2),
    basis_note = "基准：月 100M 请求 · 25 防护域名 · 100 自定义规则 · Web/API WAF 综合防护，联动实盘 NVMe VPS 与 R2/B2 日志冷存"
   },
   summary = new WafSummary {
    total = items.Count,
    selfhost_waf_bot_count = wafBotCnt,
    edge_ingress_proxy_count = proxyCnt,
    managed_cloud_waf_count = managedCnt,
    selfhost_count = selfhostCnt,
    zero_req_tax_count = zeroReqTaxCnt,
    live_feeds_ok = liveFeedsOk,
    live_feeds_total = 5,
    max_saved_cny_baseline = WafRoundClean(maxSavedCny, 2)
   },
   items = items
  };

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  // Progressive trimmer to hard-cap UTF-8 no BOM output <= 26,624 bytes (26 KB)
  if (utf8NoBom.GetByteCount(serialized) > WafMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].summary = WafCleanText(payload.items[i].summary, 32);
    payload.items[i].pitfall_note = WafCleanText(payload.items[i].pitfall_note, 34);
    payload.items[i].billing_model = WafCleanText(payload.items[i].billing_model, 32);
    payload.items[i].free_tier = WafCleanText(payload.items[i].free_tier, 30);
    payload.items[i].quick_cmd = WafCleanText(payload.items[i].quick_cmd, 72);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > WafMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].summary = WafCleanText(payload.items[i].summary, 20);
    payload.items[i].pitfall_note = WafCleanText(payload.items[i].pitfall_note, 20);
    payload.items[i].billing_model = WafCleanText(payload.items[i].billing_model, 24);
    payload.items[i].free_tier = WafCleanText(payload.items[i].free_tier, 20);
    payload.items[i].quick_cmd = WafCleanText(payload.items[i].quick_cmd, 50);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > WafMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = "";
    payload.items[i].summary = WafCleanText(payload.items[i].summary, 16);
    payload.items[i].free_tier = WafCleanText(payload.items[i].free_tier, 14);
    payload.items[i].quick_cmd = WafCleanText(payload.items[i].quick_cmd, 36);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > WafMaxPayloadBytes) {
   return null;
  }

  return serialized;
 }

 static async Task<string> ReadWafBoundedStringAsync(HttpResponseMessage resp, int maxBytes, CancellationToken ct) {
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

 static async Task<string> FetchWafAtomAsync(HttpClient primary, HttpClient fallback, string url) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(WafSourceTimeoutSeconds))) {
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
        attemptCts.CancelAfter(TimeSpan.FromSeconds(WafPrimaryAttemptSeconds));
       }
       using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, "application/atom+xml,application/xml,text/xml;q=0.9,*/*;q=0.8", attemptCts.Token)) {
        if (!resp.IsSuccessStatusCode) {
         if (hasFallback) continue;
         return null;
        }
        return await ReadWafBoundedStringAsync(resp, WafMaxResponseBytes, attemptCts.Token);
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

 static string ReadWafOptionalFile(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   string content = ReadTextReadOnlyShared(path);
   return IsLikelyValidJson(content) ? content : null;
  } catch (Exception) {
   return null;
  }
 }

 internal static async Task<string> BuildWafEdgeAltRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  string vpsRaw = null;
  string cdnRaw = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = ReadWafOptionalFile(Path.Combine(cacheDir, "live-waf-edge-alt.json"));
   vpsRaw = ReadWafOptionalFile(Path.Combine(cacheDir, "live-vps-prices.json"));
   cdnRaw = ReadWafOptionalFile(Path.Combine(cacheDir, "live-cdn-storage.json"));
  }
  decimal usdCny = ReadWafEdgeUsdCny(cacheDir);

  var liveAtoms = new Dictionary<string, WafAtomReleaseInfo>(8, StringComparer.OrdinalIgnoreCase);
  var atomSync = new object();

  var endpoints = new Tuple<string, string, string>[] {
   Tuple.Create("safeline_atom", WafSafeLineAtomUrl, "chaitin/SafeLine"),
   Tuple.Create("caddy_atom", WafCaddyAtomUrl, "caddyserver/caddy"),
   Tuple.Create("traefik_atom", WafTraefikAtomUrl, "traefik/traefik"),
   Tuple.Create("crowdsec_atom", WafCrowdSecAtomUrl, "crowdsecurity/crowdsec"),
   Tuple.Create("coraza_atom", WafCorazaAtomUrl, "corazawaf/coraza")
  };

  using (var gate = new SemaphoreSlim(WafConcurrency, WafConcurrency)) {
   var tasks = new List<Task>(endpoints.Length);
   for (int i = 0; i < endpoints.Length; i++) {
    var ep = endpoints[i];
    tasks.Add(RunThrottledAsync(gate, async () => {
     string xmlRaw = await FetchWafAtomAsync(primary, fallback, ep.Item2);
     if (!string.IsNullOrWhiteSpace(xmlRaw)) {
      try {
       var parsed = await Task.Run(() => ParseWafEdgeReleaseAtom(xmlRaw, ep.Item3));
       lock (atomSync) {
        liveAtoms[ep.Item1] = parsed;
       }
      } catch (XmlException) { }
     }
    }));
   }
   await Task.WhenAll(tasks);
  }

  return await Task.Run(() => BuildWafEdgeAltRadarJson(liveAtoms, vpsRaw, cdnRaw, existingRaw, usdCny));
 }

 internal static void SaveWafEdgeAltCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid waf-edge-alt radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > WafMaxPayloadBytes) {
   throw new InvalidDataException("WAF Edge Alt cache exceeds 26624 byte limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  Directory.CreateDirectory(cacheDir);
  string livePath = Path.Combine(cacheDir, "live-waf-edge-alt.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncWafEdgeAltRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-waf-edge-alt.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, WafEdgeAltTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["waf-edge-alt.jsonState"] = "ok";
    data["waf-edge-alt.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
   }
   return;
  }

  try {
   string payload = await BuildWafEdgeAltRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > WafMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["waf-edge-alt.jsonState"] = "error"; }
    }
    return;
   }
   lock (wafEdgeAltSync) {
    SaveLiveCache("waf-edge-alt.json", payload);
   }
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["waf-edge-alt.jsonState"] = "error"; }
   }
  }
 }
}
