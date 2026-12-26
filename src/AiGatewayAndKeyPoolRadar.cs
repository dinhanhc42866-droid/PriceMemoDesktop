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
 // AI Gateway HA Routing, Multi-Key Pool & Semantic Cache Savings Radar (50th Engine · V21.0)
 // ============================================================================

 internal static readonly TimeSpan AiGatewayHubTtl = TimeSpan.FromMinutes(360);

 const int AigwMaxPayloadBytes = 26624;
 const int AigwConcurrency = 4;
 const int AigwSourceTimeoutSeconds = 12;
 const int AigwPrimaryAttemptSeconds = 7;
 const int AigwMaxResponseBytes = 4 * 1024 * 1024;
 const int AigwMaxAtomEntries = 6;

 const decimal AigwFallbackUsdCny = 6.6887m;
 const decimal AigwMinUsdCny = 6.0m;
 const decimal AigwMaxUsdCny = 8.5m;

 const decimal AigwFallbackVps2C4GCnyMo = 27.69m;
 const decimal AigwFallbackVps4C8GCnyMo = 52.44m;
 const decimal AigwFallbackVps8C16GCnyMo = 118.19m;
 const decimal AigwFallbackBackupCnyGbMo = 0.0401m;
 const decimal AigwFallbackBackupUsdGbMo = 0.006m;

 // Baseline workload: 50M reqs/mo ($2,000 upstream LLM spend) * 35% cache hit * 25 seats * failover mode
 const int AigwBaselineReqsM = 50;
 const int AigwBaselineCacheHitPct = 35;
 const int AigwBaselineSeats = 25;
 const string AigwBaselineMode = "failover";
 const decimal AigwUpstreamUsdPerMReq = 40.0m;

 const string AigwTrackKeyPool = "keypool_hub";
 const string AigwTrackCloudNative = "cloudnative_gw";
 const string AigwTrackManagedAssassin = "managed_assassin";

 const string AigwKindSelfHost = "selfhost_gw";
 const string AigwKindMarkupPct = "markup_pct";
 const string AigwKindSeatPlusReq = "seat_plus_req";
 const string AigwKindFixedPlusReq = "fixed_plus_req";

 const string AigwLiteLlmAtomUrl = "https://github.com/BerriAI/litellm/releases.atom";
 const string AigwPortkeyAtomUrl = "https://github.com/Portkey-AI/gateway/releases.atom";
 const string AigwNewApiAtomUrl = "https://github.com/QuantumNous/new-api/releases.atom";
 const string AigwHigressAtomUrl = "https://github.com/alibaba/higress/releases.atom";
 const string AigwKongAtomUrl = "https://github.com/Kong/kong/releases.atom";

 readonly object aiGatewayHubSync = new object();

 static readonly TimeSpan aigwRegexTimeout = TimeSpan.FromMilliseconds(500);

 static readonly Regex aigwUsdCnyHeadRegex = new Regex(
  @"""(?:usd_cny|fx_usd_cny)""\s*:\s*([0-9]+(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  aigwRegexTimeout);

 static readonly Regex aigwReleaseTagUrlRegex = new Regex(
  @"/releases/tag/([^?#]+)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  aigwRegexTimeout);

 static readonly Regex aigwAtomIdTagRegex = new Regex(
  @"Repository/\d+/(.+)$",
  RegexOptions.Compiled,
  aigwRegexTimeout);

 static readonly Regex aigwReleasedSuffixRegex = new Regex(
  @"[-_\s](?:released|release)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  aigwRegexTimeout);

 static readonly Regex aigwRollingTagRegex = new Regex(
  @"^(?:nightly|canary|alpha|beta|rc|preview|dev|pre|snapshot|edge|experimental|insiders|latest|main|master|continuous)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  aigwRegexTimeout);

 static readonly Regex aigwPrereleaseTagRegex = new Regex(
  @"(?:(?:^|[-._])(?:nightly|canary|alpha|beta|rc|preview|dev|pre|snapshot|edge|experimental|insiders)(?:[-._]?\d*)?(?:$|[-._])|(?:^|[._-])(?:a|b|rc)[._-]?\d+$)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  aigwRegexTimeout);

 // Sub-module / sub-package tags like relaykit/v0.3.9 or pluginkit/v0.1.0
 static readonly Regex aigwSubpackageTagRegex = new Regex(
  @"^[a-z0-9._-]+/",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  aigwRegexTimeout);

 static readonly Regex aigwSemverExtractRegex = new Regex(
  @"(?:^|[/@_ -]|v)(\d+\.\d+(?:\.\d+)?(?:-[0-9A-Za-z.-]+)?)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  aigwRegexTimeout);

 static readonly Regex aigwControlCharRegex = new Regex(
  @"[\r\n\t\x00-\x1F\x7F]+",
  RegexOptions.Compiled,
  aigwRegexTimeout);

 public sealed class AigwSourceStatus {
  public bool ok { get; set; }
  public string detail { get; set; }
  public string version { get; set; }
  public string released_at { get; set; }
  public int count { get; set; }
  public string url { get; set; }
 }

 public sealed class AigwSources {
  public AigwSourceStatus litellm_atom { get; set; }
  public AigwSourceStatus portkey_atom { get; set; }
  public AigwSourceStatus newapi_atom { get; set; }
  public AigwSourceStatus higress_atom { get; set; }
  public AigwSourceStatus kong_atom { get; set; }
 }

 public sealed class AigwBenchmarks {
  public decimal vps_2c4g_monthly_cny { get; set; }
  public string vps_2c4g_label { get; set; }
  public decimal vps_4c8g_monthly_cny { get; set; }
  public string vps_4c8g_label { get; set; }
  public decimal vps_8c16g_monthly_cny { get; set; }
  public string vps_8c16g_label { get; set; }
  public decimal backup_gb_monthly_cny { get; set; }
  public decimal backup_gb_monthly_usd { get; set; }
  public string backup_storage_label { get; set; }
  public int baseline_reqs_m { get; set; }
  public decimal baseline_upstream_usd { get; set; }
  public int baseline_cache_hit_pct { get; set; }
  public int baseline_seats { get; set; }
  public string baseline_mode { get; set; }
  public decimal assassin_peak_gw_fee_cny { get; set; }
  public string assassin_peak_label { get; set; }
  public decimal best_selfhost_gw_fee_cny { get; set; }
  public decimal max_gw_saved_cny { get; set; }
  public decimal max_semantic_token_saved_cny { get; set; }
  public decimal max_total_saved_cny { get; set; }
  public string basis_note { get; set; }
 }

 public sealed class AigwSummary {
  public int total { get; set; }
  public int keypool_count { get; set; }
  public int cloudnative_count { get; set; }
  public int assassin_count { get; set; }
  public int selfhost_count { get; set; }
  public int zero_tax_count { get; set; }
  public int semantic_cache_count { get; set; }
  public int live_feeds_ok { get; set; }
  public int live_feeds_total { get; set; }
  public decimal max_gw_saved_cny_baseline { get; set; }
  public decimal max_total_saved_cny_baseline { get; set; }
 }

 public sealed class AigwPricingParams {
  public string kind { get; set; }
  public string vps_tier { get; set; }
  public decimal markup_rate { get; set; }
  public decimal base_usd { get; set; }
  public decimal per_seat_usd { get; set; }
  public int included_seats { get; set; }
  public decimal per_m_req_usd { get; set; }
  public decimal included_reqs_m { get; set; }
  public decimal audit_gb_per_m_req { get; set; }
  public bool supports_semantic_cache { get; set; }
  public decimal semantic_discount_factor { get; set; }
 }

 public sealed class AigwCatalogItem {
  public string id { get; set; }
  public string name { get; set; }
  public string track { get; set; }
  public string billing_model { get; set; }
  public string license { get; set; }
  public string free_tier { get; set; }
  public bool selfhost_capable { get; set; }
  public bool zero_markup_seat_tax { get; set; }
  public bool supports_semantic_cache { get; set; }
  public bool is_assassin_ref { get; set; }
  public string vps_tier { get; set; }
  public string source_key { get; set; }
  public decimal gw_fee_cny_baseline { get; set; }
  public decimal token_saved_cny_baseline { get; set; }
  public decimal net_gw_saved_cny_baseline { get; set; }
  public decimal total_saved_cny_baseline { get; set; }
  public AigwPricingParams pricing_params { get; set; }
  public string latest_version { get; set; }
  public string released_at { get; set; }
  public bool source_matched { get; set; }
  public string quick_cmd { get; set; }
  public string pitfall_note { get; set; }
  public string url { get; set; }
 }

 public sealed class AigwRadarPayload {
  public string updated_at { get; set; }
  public decimal fx_usd_cny { get; set; }
  public AigwSources sources { get; set; }
  public AigwBenchmarks benchmarks { get; set; }
  public AigwSummary summary { get; set; }
  public List<AigwCatalogItem> items { get; set; }
 }

 internal sealed class AigwAtomReleaseInfo {
  public bool Ok;
  public string Version;
  public string ReleasedAt;
  public string ReleaseUrl;
 }

 internal sealed class AigwCostResult {
  public decimal GwFeeCny;
  public decimal TokenSavedCny;
 }

 sealed class AigwPriorItem {
  public string LatestVersion;
  public string ReleasedAt;
 }

 sealed class AigwPriorCache {
  public Dictionary<string, AigwAtomReleaseInfo> Sources;
  public Dictionary<string, AigwPriorItem> Items;
 }

 internal sealed class AigwVpsBench {
  public decimal Vps2C4GCnyMo;
  public string Vps2C4GLabel;
  public decimal Vps4C8GCnyMo;
  public string Vps4C8GLabel;
  public decimal Vps8C16GCnyMo;
  public string Vps8C16GLabel;
 }

 internal sealed class AigwBackupBench {
  public decimal UsdGbMo;
  public decimal CnyGbMo;
  public string Label;
 }

 sealed class AigwCatalogSpec {
  public string Id;
  public string Name;
  public string Track;
  public string BillingModel;
  public string License;
  public string FreeTier;
  public bool SelfhostCapable;
  public bool ZeroMarkupSeatTax;
  public bool IsAssassinRef;
  public string VpsTier;
  public AigwPricingParams Pricing;
  public string SourceKey;
  public string QuickCmd;
  public string PitfallNote;
  public string Url;

  public AigwCatalogSpec(
   string id,
   string name,
   string track,
   string billingModel,
   string license,
   string freeTier,
   bool selfhostCapable,
   bool zeroMarkupSeatTax,
   bool isAssassinRef,
   string vpsTier,
   AigwPricingParams pricing,
   string sourceKey,
   string quickCmd,
   string pitfallNote,
   string url) {
   Id = id;
   Name = name;
   Track = track;
   BillingModel = billingModel;
   License = license;
   FreeTier = freeTier;
   SelfhostCapable = selfhostCapable;
   ZeroMarkupSeatTax = zeroMarkupSeatTax;
   IsAssassinRef = isAssassinRef;
   VpsTier = vpsTier;
   Pricing = pricing;
   SourceKey = sourceKey;
   QuickCmd = quickCmd;
   PitfallNote = pitfallNote;
   Url = url;
  }
 }

 static AigwPricingParams MakeAigwPricing(
  string kind,
  string vpsTier,
  decimal markupRate,
  decimal baseUsd,
  decimal perSeatUsd,
  int includedSeats,
  decimal perMReqUsd,
  decimal includedReqsM,
  decimal auditGbPerMReq,
  bool supportsSemanticCache,
  decimal semanticDiscountFactor) {
  return new AigwPricingParams {
   kind = kind,
   vps_tier = vpsTier,
   markup_rate = AigwRoundClean(markupRate, 4),
   base_usd = AigwRoundClean(baseUsd, 2),
   per_seat_usd = AigwRoundClean(perSeatUsd, 2),
   included_seats = includedSeats,
   per_m_req_usd = AigwRoundClean(perMReqUsd, 3),
   included_reqs_m = AigwRoundClean(includedReqsM, 2),
   audit_gb_per_m_req = AigwRoundClean(auditGbPerMReq, 3),
   supports_semantic_cache = supportsSemanticCache,
   semantic_discount_factor = AigwRoundClean(semanticDiscountFactor, 3)
  };
 }

 static readonly AigwCatalogSpec[] aigwCatalog = {
  // ===== 1. keypool_hub (7 items: 开源多Key池与中转分发中台) =====
  new AigwCatalogSpec(
   "new-api-selfhost",
   "QuantumNous New API (多Key池分账中台)",
   AigwTrackKeyPool,
   "开源自建 $0 · 2C4G VPS · 零抽成零席位税",
   "Apache-2.0/AGPL",
   "多渠道权重轮询+429秒切+令牌额度分账+兑换码",
   true, true, false, "2c4g",
   MakeAigwPricing(AigwKindSelfHost, "2c4g", 0m, 0m, 0m, 0, 0m, 0m, 0.40m, false, 0m),
   "newapi_atom",
   "docker run -d --name new-api -p 3000:3000 -e TZ=Asia/Shanghai -v newapi:/data calciumion/new-api:latest",
   "国内团队多号池首选，内置 OpenAI/Claude/Gemini 协议转换与额度分账；生产务必换 PG+Redis",
   "https://github.com/QuantumNous/new-api"),

  new AigwCatalogSpec(
   "litellm-proxy-oss",
   "BerriAI LiteLLM Proxy OSS (100+模型网关+语义缓存)",
   AigwTrackKeyPool,
   "MIT 开源 $0 · 2C4G/4C8G VPS · Redis 语义缓存",
   "MIT",
   "100+厂商统一 OpenAI 格式+预算限流+虚拟Key分账",
   true, true, false, "2c4g",
   MakeAigwPricing(AigwKindSelfHost, "2c4g", 0m, 0m, 0m, 0, 0m, 0m, 0.45m, true, 0.85m),
   "litellm_atom",
   "docker run -d --name litellm -p 4000:4000 -v ./config.yaml:/app/config.yaml ghcr.io/berriai/litellm:main-latest --config /app/config.yaml",
   "生态最全的 Python 网关，自带 Redis 语义缓存与预算熔断；高并发请开多 worker 与 Postgres",
   "https://github.com/BerriAI/litellm"),

  new AigwCatalogSpec(
   "one-hub-martialbe",
   "One Hub 多渠道增强中台 (渠道测速自愈)",
   AigwTrackKeyPool,
   "MIT 开源 $0 · 2C4G VPS · 零抽成零席位税",
   "MIT",
   "渠道测速自愈+分组倍率计费+多用户配额统计",
   true, true, false, "2c4g",
   MakeAigwPricing(AigwKindSelfHost, "2c4g", 0m, 0m, 0m, 0, 0m, 0m, 0.35m, false, 0m),
   "",
   "docker run -d --name one-hub -p 3000:3000 -e TZ=Asia/Shanghai -v onehub:/data martialbe/one-hub:latest",
   "Go 单二进制低内存，渠道健康检查与倍率计费成熟；不含原生向量语义缓存需前置网关",
   "https://github.com/MartialBE/one-hub"),

  new AigwCatalogSpec(
   "cliproxy-pool-selfhost",
   "CLIProxyAPI / 多账号 OAuth 号池网关",
   AigwTrackKeyPool,
   "MIT 开源 $0 · 2C4G VPS · 订阅号池负载均摊",
   "MIT",
   "多 OAuth 订阅号池轮询均摊+429自动冷却切换",
   true, true, false, "2c4g",
   MakeAigwPricing(AigwKindSelfHost, "2c4g", 0m, 0m, 0m, 0, 0m, 0m, 0.30m, false, 0m),
   "",
   "docker run -d --name cliproxy -p 8317:8317 -v ./auths:/root/.cli-proxy-api eceasy/cli-proxy-api:latest",
   "适合把多账号 CLI 订阅额度封装为标准本地端点；注意严格控频与住宅 IP 防账号风控",
   "https://github.com/router-for-me/CLIProxyAPI"),

  new AigwCatalogSpec(
   "voapi-gateway",
   "VoAPI 高并发 AI 分发中台 (Go 令牌桶)",
   AigwTrackKeyPool,
   "开源自建 $0 · 2C4G VPS · 高并发令牌桶分发",
   "MIT",
   "Go 高性能令牌桶限流+多租户用量统计+429故障转移",
   true, true, false, "2c4g",
   MakeAigwPricing(AigwKindSelfHost, "2c4g", 0m, 0m, 0m, 0, 0m, 0m, 0.35m, false, 0m),
   "",
   "docker run -d --name voapi -p 3000:3000 -v voapi_data:/data voapi/voapi:latest",
   "并发吞吐与后台统计简洁流畅，适合中小团队内部多 Key 池分发；需关注社区版本更新节奏",
   "https://github.com/VoAPI/VoAPI"),

  new AigwCatalogSpec(
   "uni-api-router",
   "uni-api 多 Key 聚合故障转移网关 (YAML)",
   AigwTrackKeyPool,
   "MIT 开源 $0 · 2C4G VPS · 极简声明式配置",
   "MIT",
   "YAML 声明式多上游 fallback + 模型别名映射 + 权重路由",
   true, true, false, "2c4g",
   MakeAigwPricing(AigwKindSelfHost, "2c4g", 0m, 0m, 0m, 0, 0m, 0m, 0.25m, false, 0m),
   "",
   "docker run -d --name uni-api -p 8000:8000 -v ./api.yaml:/home/api.yaml yym68686/uni-api:latest",
   "零数据库依赖，单份 YAML 即管多上游 Key 与模型重命名；缺少复杂部门财务分账报表",
   "https://github.com/yym68686/uni-api"),

  new AigwCatalogSpec(
   "dify-lobehub-builtin-gw",
   "LobeHub / FastGPT 内置多模型路由层",
   AigwTrackKeyPool,
   "开源自建 $0 · 4C8G VPS · 团队 SSO 共享多 Key 池",
   "Apache-2.0/MIT",
   "团队内部 SSO 共享多 Key 池+应用级用量配额管理",
   true, true, false, "4c8g",
   MakeAigwPricing(AigwKindSelfHost, "4c8g", 0m, 0m, 0m, 0, 0m, 0m, 0.50m, false, 0m),
   "",
   "docker run -d --name lobehub -p 3210:3210 -e AUTH_SECRET=<SECRET> lobehub/lobe-chat-database:latest",
   "适合直接面向员工交付对话/知识库+统一 Key 管理；对外暴露高并发 API 仍建议前置专业网关",
   "https://github.com/lobehub/lobe-chat"),

  // ===== 2. cloudnative_gw (7 items: 云原生高性能 AI 网关与语义缓存) =====
  new AigwCatalogSpec(
   "higress-ai-gateway",
   "Alibaba Higress AI Gateway (Envoy+Wasm 语义缓存)",
   AigwTrackCloudNative,
   "Apache-2.0 开源 $0 · 4C8G VPS · 零抽成零席位税",
   "Apache-2.0",
   "Envoy+Wasm 毫秒级语义缓存+多Key池故障逃逸+内容护栏",
   true, true, false, "4c8g",
   MakeAigwPricing(AigwKindSelfHost, "4c8g", 0m, 0m, 0m, 0, 0m, 0m, 0.50m, true, 0.85m),
   "higress_atom",
   "docker run -d --name higress -p 8080:8080 -p 8001:8001 higress-registry.cn-hangzhou.cr.aliyuncs.com/higress/all-in-one:latest",
   "云原生标杆：内置 ai-cache/ai-proxy/ai-security-guard 插件，毫秒级多 Key 逃逸与护栏合一",
   "https://github.com/alibaba/higress"),

  new AigwCatalogSpec(
   "portkey-gateway-oss",
   "Portkey AI Gateway OSS (<1ms 极速路由+缓存)",
   AigwTrackCloudNative,
   "MIT 开源 $0 · 2C4G VPS · <1ms 代理极速开销",
   "MIT",
   "<1ms 路由延迟+自动重试 fallback+负载均衡+语义缓存",
   true, true, false, "2c4g",
   MakeAigwPricing(AigwKindSelfHost, "2c4g", 0m, 0m, 0m, 0, 0m, 0m, 0.40m, true, 0.85m),
   "portkey_atom",
   "docker run -d --name portkey-gw -p 8787:8787 portkeyai/gateway:latest",
   "2C4G 即可扛极高并发，彻底避开 Portkey Cloud 席位税；审计看板可接 OTel 转 Langfuse",
   "https://github.com/Portkey-AI/gateway"),

  new AigwCatalogSpec(
   "kong-ai-gateway-oss",
   "Kong AI Gateway OSS (AI Proxy+Semantic Cache)",
   AigwTrackCloudNative,
   "Apache-2.0 开源 $0 · 4C8G VPS · 插件链全能",
   "Apache-2.0",
   "AI Proxy + AI Semantic Cache + Prompt Guard 插件链",
   true, true, false, "4c8g",
   MakeAigwPricing(AigwKindSelfHost, "4c8g", 0m, 0m, 0m, 0, 0m, 0m, 0.50m, true, 0.85m),
   "kong_atom",
   "docker run -d --name kong-ai -p 8000:8000 -e KONG_DATABASE=off -v ./kong.yml:/etc/kong/kong.yml kong/kong-gateway:latest",
   "DB-less 声明式部署极省运维，免 Kong Konnect 流量税；部分高级企业护栏需商业授权",
   "https://github.com/Kong/kong"),

  new AigwCatalogSpec(
   "bifrost-maxim-gw",
   "Maxim Bifrost Go AI Gateway (超低延迟+MCP网关)",
   AigwTrackCloudNative,
   "Apache-2.0 开源 $0 · 2C4G VPS · 纯 Go 零 GIL",
   "Apache-2.0",
   "超低延迟 Go 核心+MCP 工具网关+语义缓存+自动故障切换",
   true, true, false, "2c4g",
   MakeAigwPricing(AigwKindSelfHost, "2c4g", 0m, 0m, 0m, 0, 0m, 0m, 0.40m, true, 0.85m),
   "",
   "docker run -d --name bifrost -p 8080:8080 maximhq/bifrost:latest",
   "Go 编译单进程延迟比 Python 网关低一个量级，原生支持 MCP 聚合；生态较新需盯版本演进",
   "https://github.com/maximhq/bifrost"),

  new AigwCatalogSpec(
   "envoy-ai-gateway",
   "Envoy AI Gateway CNCF (K8s Token 级限流)",
   AigwTrackCloudNative,
   "Apache-2.0 开源 $0 · 4C8G VPS/K8s · CNCF 标准",
   "Apache-2.0",
   "K8s Gateway API 原生 Token 级限流与上游权重故障路由",
   true, true, false, "4c8g",
   MakeAigwPricing(AigwKindSelfHost, "4c8g", 0m, 0m, 0m, 0, 0m, 0m, 0.45m, false, 0m),
   "",
   "helm install aigw oci://docker.io/envoyproxy/ai-gateway-helm --namespace envoy-ai-gateway-system --create-namespace",
   "已有 K8s 集群的长期基础设施标准，原生接管 Token 限流与后端扩缩；独立单机部署门槛略高",
   "https://github.com/envoyproxy/ai-gateway"),

  new AigwCatalogSpec(
   "valkey-gptcache-semantic",
   "Valkey Vector + GPTCache 语义缓存网关层",
   AigwTrackCloudNative,
   "Apache-2.0/BSD 开源 $0 · 4C8G NVMe · 向量命中直省",
   "Apache-2.0",
   "相似 Prompt 向量命中免调上游 Token 立省 35%~65%",
   true, true, false, "4c8g",
   MakeAigwPricing(AigwKindSelfHost, "4c8g", 0m, 0m, 0m, 0, 0m, 0m, 0.55m, true, 0.85m),
   "",
   "docker run -d --name valkey-vec -p 6379:6379 valkey/valkey-bundle:latest && pip install gptcache",
   "客服/RAG/高频问答降本杀器；相似度阈值建议 >=0.92 且严格按租户隔离，防误命中泄露上下文",
   "https://github.com/zilliztech/GPTCache"),

  new AigwCatalogSpec(
   "apisix-ai-gateway",
   "Apache APISIX AI Gateway (动态多 LLM 健康检查)",
   AigwTrackCloudNative,
   "Apache-2.0 开源 $0 · 4C8G VPS · 动态热更新路由",
   "Apache-2.0",
   "动态多 LLM 上游健康检查+Token 速率限制+语义缓存",
   true, true, false, "4c8g",
   MakeAigwPricing(AigwKindSelfHost, "4c8g", 0m, 0m, 0m, 0, 0m, 0m, 0.45m, true, 0.85m),
   "",
   "docker run -d --name apisix-ai -p 9080:9080 -e APISIX_STAND_ALONE=true apache/apisix:latest",
   "Standalone 模式免 etcd 轻量启动，ai-proxy-multi 支持多上游平滑降级与限流熔断",
   "https://github.com/apache/apisix"),

  // ===== 3. managed_assassin (6 items: 商业托管 AI 网关与抽成/席位刺客对照) =====
  new AigwCatalogSpec(
   "openrouter-markup-assassin",
   "OpenRouter Hosted Gateway (5.5% 充值抽成税对照)",
   AigwTrackManagedAssassin,
   "5.5% 充值/调用抽成税 · 无私有语义缓存",
   "Commercial Hosted",
   "免部署一站式聚合 300+ 模型 · 固定 5.5% 抽成随用量线性暴涨",
   false, false, true, "cloud",
   MakeAigwPricing(AigwKindMarkupPct, "cloud", 0.055m, 0m, 0m, 0, 0m, 0m, 0m, false, 0m),
   "",
   "curl https://openrouter.ai/api/v1/chat/completions -H \"Authorization: Bearer <OR_KEY>\"",
   "典型百分比抽成税：月消费 $8,000 时仅 5.5% 抽成就要交 $440/月，且无法自定义私有语义缓存",
   "https://openrouter.ai/pricing"),

  new AigwCatalogSpec(
   "portkey-cloud-enterprise",
   "Portkey Cloud Pro/Enterprise (席位+请求日志税对照)",
   AigwTrackManagedAssassin,
   "$249/月起步 + $19/席位 + $2/百万超额请求日志税",
   "Commercial SaaS",
   "托管语义缓存+SSO 审计；团队扩编与千万级日志叠加账单飙升",
   false, false, true, "saas",
   MakeAigwPricing(AigwKindSeatPlusReq, "saas", 0m, 249m, 19m, 5, 2.0m, 10m, 0m, true, 0.75m),
   "",
   "npm i portkey-ai && export PORTKEY_API_KEY=<KEY>",
   "典型席位税刺客：25~100 人企业团队仅网关控制面月费即可破万，用同源 Portkey OSS 自建省 99%",
   "https://portkey.ai/pricing"),

  new AigwCatalogSpec(
   "azure-apim-ai-gateway",
   "Azure APIM Standard v2 AI Gateway ($700+ 实例税)",
   AigwTrackManagedAssassin,
   "$700/月固定网关实例税 + $3.5/百万请求阶梯计费",
   "Commercial Cloud",
   "企业级 VNet/Azure OpenAI 深度集成 · 空载起步即 $700/月",
   false, false, true, "cloud",
   MakeAigwPricing(AigwKindFixedPlusReq, "cloud", 0m, 700m, 0m, 0, 3.5m, 5m, 0m, false, 0m),
   "",
   "az apim create --name ai-gw-prod --resource-group rg-ai --sku-name StandardV2",
   "头号固定实例税刺客：50M 请求月网关费超 ¥5,700 且缺开箱即用开源语义缓存，适合强绑定 Azure 合规",
   "https://azure.microsoft.com/en-us/pricing/details/api-management/"),

  new AigwCatalogSpec(
   "kong-konnect-cloud",
   "Kong Konnect Cloud Plus (控制面月租+流量税对照)",
   AigwTrackManagedAssassin,
   "$250/月控制面服务组 + $3/百万 API 请求流量税",
   "Commercial SaaS",
   "全托管多区控制面 + AI Semantic Cache 插件 · 高频流量税偏高",
   false, false, true, "saas",
   MakeAigwPricing(AigwKindFixedPlusReq, "saas", 0m, 250m, 0m, 0, 3.0m, 10m, 0m, true, 0.80m),
   "",
   "curl -s https://us.api.konghq.com/v2/control-planes -H \"Authorization: Bearer <KONNECT_PAT>\"",
   "200M 请求量级仅控制面与流量税即破 ¥5,500/月；中小团队直接用自建 Kong OSS / Higress 省 97%",
   "https://konghq.com/pricing"),

  new AigwCatalogSpec(
   "cloudflare-ai-gateway-paid",
   "Cloudflare AI Gateway + Workers Paid (高留存日志税)",
   AigwTrackManagedAssassin,
   "$5/月 Workers Paid + $0.60/百万持久化日志与缓存请求",
   "Commercial Edge",
   "基础转发免费 · 高留存持久化日志与语义缓存受 Workers 计费约束",
   false, false, true, "edge",
   MakeAigwPricing(AigwKindFixedPlusReq, "edge", 0m, 5m, 0m, 0, 0.60m, 10m, 0m, true, 0.75m),
   "",
   "curl https://gateway.ai.cloudflare.com/v1/<ACC>/<GW>/compat/chat/completions -H \"Authorization: Bearer <KEY>\"",
   "轻量边缘转发性价比高，但缺乏多租户部门分账/兑换码且大规模自定义语义缓存受限",
   "https://developers.cloudflare.com/ai-gateway/"),

  new AigwCatalogSpec(
   "aws-bedrock-apigw-stack",
   "AWS API Gateway + Bedrock Guardrails/Cache 托管栈",
   AigwTrackManagedAssassin,
   "$120/月缓存实例底座 + $3.50/百万 REST API 网关请求税",
   "Commercial Cloud",
   "IAM 深度集成 · REST API 网关每百万 $3.50 + 托管缓存按小时叠加",
   false, false, true, "cloud",
   MakeAigwPricing(AigwKindFixedPlusReq, "cloud", 0m, 120m, 0m, 0, 3.50m, 1m, 0m, true, 0.70m),
   "",
   "aws apigatewayv2 create-api --name bedrock-ai-gw --protocol-type HTTP",
   "切 HTTP API 可将请求税从 $3.50 压至 $1.00/百万，但跨模型路由与多 Key 池分账仍需自写 Lambda",
   "https://aws.amazon.com/api-gateway/pricing/")
 };

 internal static decimal ClampAiGatewayUsdCny(decimal rawRate) {
  if (rawRate <= 0m) return AigwFallbackUsdCny;
  if (rawRate < AigwMinUsdCny) return AigwMinUsdCny;
  if (rawRate > AigwMaxUsdCny) return AigwMaxUsdCny;
  return AigwRoundClean(rawRate, 4);
 }

 static decimal AigwRoundClean(decimal value, int decimals) {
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

 static string AigwCleanText(string raw, int maxLen) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  string s;
  try {
   s = aigwControlCharRegex.Replace(raw, " ").Trim();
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

 static bool AigwTryParseDecimal(object raw, out decimal value) {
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

 static string AigwGetDictString(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return "";
  return Convert.ToString(obj, CultureInfo.InvariantCulture) ?? "";
 }

 static bool AigwGetDictBool(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return false;
  if (obj is bool) return (bool)obj;
  string s = Convert.ToString(obj, CultureInfo.InvariantCulture);
  return string.Equals(s, "true", StringComparison.OrdinalIgnoreCase);
 }

 internal static string AigwSanitizeHttpsUrl(string rawUrl) {
  if (string.IsNullOrWhiteSpace(rawUrl)) return "";
  Uri parsed;
  if (Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out parsed) && IsSafeHttpsUri(parsed)) {
   return parsed.AbsoluteUri;
  }
  return "";
 }

 static string AigwNormalizeIsoTimestamp(string raw) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  DateTimeOffset dt;
  if (DateTimeOffset.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt)) {
   return dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  }
  return AigwCleanText(raw, 24);
 }

 static bool AigwTryReadUsdCnyFromFxFile(string path, out decimal rate) {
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
    && AigwTryParseDecimal(topObj, out parsed)
    && parsed >= AigwMinUsdCny && parsed <= AigwMaxUsdCny) {
    rate = AigwRoundClean(parsed, 4);
    return true;
   }

   object curObj;
   if (root.TryGetValue("currencies", out curObj)) {
    var list = curObj as IList;
    if (list != null) {
     for (int i = 0; i < list.Count; i++) {
      var cur = list[i] as Dictionary<string, object>;
      if (cur == null) continue;
      if (!string.Equals(AigwGetDictString(cur, "code").Trim(), "USD", StringComparison.OrdinalIgnoreCase)) continue;
      object cnyObj;
      if (cur.TryGetValue("cny_per_unit", out cnyObj) && AigwTryParseDecimal(cnyObj, out parsed)
       && parsed >= AigwMinUsdCny && parsed <= AigwMaxUsdCny) {
       rate = AigwRoundClean(parsed, 4);
       return true;
      }
      object upcObj;
      decimal upc;
      if (cur.TryGetValue("units_per_cny", out upcObj) && AigwTryParseDecimal(upcObj, out upc) && upc > 0.05m) {
       decimal inv = 1m / upc;
       if (inv >= AigwMinUsdCny && inv <= AigwMaxUsdCny) {
        rate = AigwRoundClean(inv, 4);
        return true;
       }
      }
     }
    }
   }
  } catch (Exception) { }
  return false;
 }

 static bool AigwTryReadUsdCnyFromHead(string path, out decimal rate) {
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
    var m = aigwUsdCnyHeadRegex.Match(head);
    decimal parsed;
    if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)
     && parsed >= AigwMinUsdCny && parsed <= AigwMaxUsdCny) {
     rate = AigwRoundClean(parsed, 4);
     return true;
    }
   } catch (RegexMatchTimeoutException) { }
  } catch (Exception) { }
  return false;
 }

 internal static decimal ReadAiGatewayUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return AigwFallbackUsdCny;
  decimal rate;
  if (AigwTryReadUsdCnyFromFxFile(Path.Combine(cacheDir, "live-fx-payment.json"), out rate)) return rate;
  if (AigwTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-queue-cache-alt.json"), out rate)) return rate;
  if (AigwTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-cdn-storage.json"), out rate)) return rate;
  return AigwFallbackUsdCny;
 }

 internal static AigwVpsBench ParseAiGatewayVpsBenchmarks(string vpsRaw, decimal usdCny) {
  decimal safeFx = ClampAiGatewayUsdCny(usdCny);
  var result = new AigwVpsBench {
   Vps2C4GCnyMo = AigwFallbackVps2C4GCnyMo,
   Vps2C4GLabel = "2C4G NVMe VPS 基准",
   Vps4C8GCnyMo = AigwFallbackVps4C8GCnyMo,
   Vps4C8GLabel = "4C8G NVMe VPS 基准",
   Vps8C16GCnyMo = AigwFallbackVps8C16GCnyMo,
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
    if (!row.TryGetValue("price_usd_month", out pObj) || !AigwTryParseDecimal(pObj, out priceUsd) || priceUsd <= 0.2m) continue;
    if (!row.TryGetValue("vcpu", out cObj) || !AigwTryParseDecimal(cObj, out vcpu) || vcpu < 2m) continue;
    if (!row.TryGetValue("ram_gb", out rObj) || !AigwTryParseDecimal(rObj, out ramGb) || ramGb < 4m) continue;

    string stType = AigwGetDictString(row, "storage_type").Trim().ToLowerInvariant();
    bool isNvme = string.Equals(stType, "nvme", StringComparison.Ordinal);

    string prov = AigwCleanText(AigwGetDictString(row, "provider"), 20);
    string plan = AigwCleanText(AigwGetDictString(row, "plan"), 24);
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
    result.Vps2C4GCnyMo = AigwRoundClean(best2 * safeFx, 2);
    result.Vps2C4GLabel = AigwCleanText(lbl2, 44);
   }
   if (best4 < decimal.MaxValue) {
    result.Vps4C8GCnyMo = AigwRoundClean(best4 * safeFx, 2);
    result.Vps4C8GLabel = AigwCleanText(lbl4, 44);
   }
   if (best8 < decimal.MaxValue) {
    result.Vps8C16GCnyMo = AigwRoundClean(best8 * safeFx, 2);
    result.Vps8C16GLabel = AigwCleanText(lbl8, 44);
   }
  } catch (Exception) { }

  return result;
 }

 internal static AigwBackupBench ParseAiGatewayBackupBenchmark(string qcaRaw, string cdnStorageRaw, decimal usdCny) {
  decimal safeFx = ClampAiGatewayUsdCny(usdCny);
  var result = new AigwBackupBench {
   UsdGbMo = AigwFallbackBackupUsdGbMo,
   CnyGbMo = AigwFallbackBackupCnyGbMo,
   Label = "Backblaze B2 / R2 零出站归档"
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
       if (!AigwGetDictBool(row, "zero_egress")) continue;
       decimal storageUsd = 0m;
       decimal minUsd = 0m;
       object sObj, mObj;
       if (!row.TryGetValue("storage_usd_gb_mo", out sObj) || !AigwTryParseDecimal(sObj, out storageUsd) || storageUsd <= 0.0005m || storageUsd > 1.0m) continue;
       if (row.TryGetValue("min_monthly_usd", out mObj)) AigwTryParseDecimal(mObj, out minUsd);
       if (minUsd > 0m) continue;
       if (storageUsd < bestUsd) {
        bestUsd = storageUsd;
        string name = AigwCleanText(AigwGetDictString(row, "name"), 36);
        bestLabel = string.IsNullOrEmpty(name) ? AigwGetDictString(row, "id") : name;
       }
      }
      if (bestUsd < decimal.MaxValue) {
       result.UsdGbMo = AigwRoundClean(bestUsd, 4);
       result.CnyGbMo = AigwRoundClean(bestUsd * safeFx, 4);
       result.Label = AigwCleanText(bestLabel, 44);
       return result;
      }
     }
    }
   } catch (Exception) { }
  }

  if (!string.IsNullOrWhiteSpace(qcaRaw) && IsLikelyValidJson(qcaRaw)) {
   try {
    var root = Codec().DeserializeObject(qcaRaw) as Dictionary<string, object>;
    object bmObj;
    if (root != null && root.TryGetValue("benchmarks", out bmObj)) {
     var bm = bmObj as Dictionary<string, object>;
     if (bm != null) {
      object cObj, uObj;
      decimal cVal, uVal;
      if (bm.TryGetValue("backup_per_gb_cny_mo", out cObj) && AigwTryParseDecimal(cObj, out cVal) && cVal > 0.001m && cVal < 5m) {
       result.CnyGbMo = AigwRoundClean(cVal, 4);
       if (bm.TryGetValue("backup_per_gb_usd_mo", out uObj) && AigwTryParseDecimal(uObj, out uVal) && uVal > 0.0005m) {
        result.UsdGbMo = AigwRoundClean(uVal, 4);
       }
       string lbl = AigwCleanText(AigwGetDictString(bm, "backup_storage_label"), 44);
       if (!string.IsNullOrEmpty(lbl)) result.Label = lbl;
      }
     }
    }
   } catch (Exception) { }
  }

  return result;
 }

 internal static string NormalizeAigwMode(string mode) {
  if (string.Equals(mode, "semantic", StringComparison.OrdinalIgnoreCase)) return "semantic";
  if (string.Equals(mode, "enterprise", StringComparison.OrdinalIgnoreCase)) return "enterprise";
  return AigwBaselineMode;
 }

 internal static AigwCostResult ComputeAiGatewayHubCost(
  AigwPricingParams p,
  int reqsM,
  int cacheHitPct,
  int seats,
  string mode,
  decimal fxUsdCny,
  decimal vps2c4gCnyMo,
  decimal vps4c8gCnyMo,
  decimal vps8c16gCnyMo,
  decimal backupGbCnyMo) {
  var res = new AigwCostResult { GwFeeCny = 0m, TokenSavedCny = 0m };
  if (p == null) return res;

  decimal safeFx = ClampAiGatewayUsdCny(fxUsdCny);
  int safeReqsM = reqsM < 1 ? 1 : reqsM;
  int safeHitPct = cacheHitPct < 0 ? 0 : (cacheHitPct > 95 ? 95 : cacheHitPct);
  int safeSeats = seats < 1 ? 1 : seats;
  string safeMode = NormalizeAigwMode(mode);

  decimal safeVps2 = vps2c4gCnyMo > 0m ? vps2c4gCnyMo : AigwFallbackVps2C4GCnyMo;
  decimal safeVps4 = vps4c8gCnyMo > 0m ? vps4c8gCnyMo : AigwFallbackVps4C8GCnyMo;
  decimal safeVps8 = vps8c16gCnyMo > 0m ? vps8c16gCnyMo : AigwFallbackVps8C16GCnyMo;
  decimal safeBackupCny = backupGbCnyMo > 0m ? backupGbCnyMo : AigwFallbackBackupCnyGbMo;

  decimal upstreamUsd = (decimal)safeReqsM * AigwUpstreamUsdPerMReq;
  string kind = string.IsNullOrEmpty(p.kind) ? AigwKindFixedPlusReq : p.kind;

  if (string.Equals(kind, AigwKindSelfHost, StringComparison.Ordinal)) {
   string tier = string.IsNullOrEmpty(p.vps_tier) ? "2c4g" : p.vps_tier.ToLowerInvariant();
   decimal hostCny;
   if (string.Equals(tier, "2c4g", StringComparison.Ordinal)) {
    if (safeReqsM <= 50 && string.Equals(safeMode, "failover", StringComparison.Ordinal)) {
     hostCny = safeVps2;
    } else if (safeReqsM <= 50 || string.Equals(safeMode, "failover", StringComparison.Ordinal)) {
     hostCny = safeVps4;
    } else {
     hostCny = safeVps8;
    }
   } else if (string.Equals(tier, "8c16g", StringComparison.Ordinal)) {
    hostCny = safeReqsM <= 50 ? safeVps8 : (safeVps8 * 2m);
   } else {
    // 4c8g
    if (safeReqsM <= 50 && !string.Equals(safeMode, "enterprise", StringComparison.Ordinal)) {
     hostCny = safeVps4;
    } else if (safeReqsM <= 50 || !string.Equals(safeMode, "enterprise", StringComparison.Ordinal)) {
     hostCny = safeVps8;
    } else {
     hostCny = safeVps8 * 2m;
    }
   }

   decimal modeAuditMult = string.Equals(safeMode, "enterprise", StringComparison.Ordinal)
    ? 1.5m
    : (string.Equals(safeMode, "semantic", StringComparison.Ordinal) ? 1.2m : 1.0m);
   decimal auditGb = (decimal)safeReqsM * p.audit_gb_per_m_req * modeAuditMult;
   decimal archiveCny = auditGb * safeBackupCny;
   res.GwFeeCny = AigwRoundClean(hostCny + archiveCny, 2);
  } else if (string.Equals(kind, AigwKindMarkupPct, StringComparison.Ordinal)) {
   decimal feeUsd = upstreamUsd * p.markup_rate;
   if (feeUsd < 0m) feeUsd = 0m;
   res.GwFeeCny = AigwRoundClean(feeUsd * safeFx, 2);
  } else if (string.Equals(kind, AigwKindSeatPlusReq, StringComparison.Ordinal)) {
   decimal modeBaseMult = string.Equals(safeMode, "enterprise", StringComparison.Ordinal) ? 1.5m : 1.0m;
   decimal extraSeats = (decimal)safeSeats - (decimal)p.included_seats;
   if (extraSeats < 0m) extraSeats = 0m;
   decimal extraReqsM = (decimal)safeReqsM - p.included_reqs_m;
   if (extraReqsM < 0m) extraReqsM = 0m;
   decimal feeUsd = (p.base_usd * modeBaseMult) + (extraSeats * p.per_seat_usd) + (extraReqsM * p.per_m_req_usd);
   if (feeUsd < 0m) feeUsd = 0m;
   res.GwFeeCny = AigwRoundClean(feeUsd * safeFx, 2);
  } else {
   // fixed_plus_req
   decimal modeBaseMult = string.Equals(safeMode, "enterprise", StringComparison.Ordinal) ? 1.25m : 1.0m;
   decimal extraReqsM = (decimal)safeReqsM - p.included_reqs_m;
   if (extraReqsM < 0m) extraReqsM = 0m;
   decimal feeUsd = (p.base_usd * modeBaseMult) + (extraReqsM * p.per_m_req_usd);
   if (feeUsd < 0m) feeUsd = 0m;
   res.GwFeeCny = AigwRoundClean(feeUsd * safeFx, 2);
  }

  if (p.supports_semantic_cache && safeHitPct > 0 && p.semantic_discount_factor > 0m) {
   decimal savedUsd = upstreamUsd * ((decimal)safeHitPct / 100m) * p.semantic_discount_factor;
   res.TokenSavedCny = AigwRoundClean(savedUsd * safeFx, 2);
  } else {
   res.TokenSavedCny = 0m;
  }

  return res;
 }

 internal static bool AigwIsRollingTag(string tag) {
  if (string.IsNullOrWhiteSpace(tag)) return true;
  try {
   return aigwRollingTagRegex.IsMatch(tag.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 internal static bool AigwIsPrereleaseTag(string value) {
  if (string.IsNullOrWhiteSpace(value)) return false;
  string cleaned = value.Trim();
  try {
   cleaned = aigwReleasedSuffixRegex.Replace(cleaned, "");
  } catch (RegexMatchTimeoutException) { }
  if (AigwIsRollingTag(cleaned)) return true;
  try {
   return aigwPrereleaseTagRegex.IsMatch(cleaned);
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static bool AigwIsSubpackageTag(string value) {
  if (string.IsNullOrWhiteSpace(value)) return false;
  try {
   return aigwSubpackageTagRegex.IsMatch(value.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static string AigwExtractRawTag(string releaseUrl, string entryId) {
  if (!string.IsNullOrEmpty(releaseUrl)) {
   try {
    var m = aigwReleaseTagUrlRegex.Match(releaseUrl);
    if (m.Success) {
     string rawTag = m.Groups[1].Value;
     try { rawTag = Uri.UnescapeDataString(rawTag); } catch (Exception) { }
     return AigwCleanText(rawTag.Trim('/'), 64);
    }
   } catch (RegexMatchTimeoutException) { }
  }
  if (!string.IsNullOrEmpty(entryId)) {
   try {
    var m = aigwAtomIdTagRegex.Match(entryId);
    if (m.Success) {
     return AigwCleanText(m.Groups[1].Value.Trim('/'), 64);
    }
   } catch (RegexMatchTimeoutException) { }
  }
  return "";
 }

 static string AigwNormalizeReleaseTag(string rawTag) {
  string cleaned = AigwCleanText(rawTag, 48);
  if (string.IsNullOrEmpty(cleaned)) return "";
  try {
   cleaned = aigwReleasedSuffixRegex.Replace(cleaned, "");
  } catch (RegexMatchTimeoutException) { }
  try {
   var m = aigwSemverExtractRegex.Match(cleaned);
   if (m.Success) {
    return "v" + m.Groups[1].Value;
   }
  } catch (RegexMatchTimeoutException) { }
  return AigwCleanText(cleaned, 36);
 }

 static string AigwExtractReleaseVersion(string releaseUrl, string entryId, string entryTitle) {
  string rawTag = AigwExtractRawTag(releaseUrl, entryId);
  if (!string.IsNullOrEmpty(rawTag)) {
   string norm = AigwNormalizeReleaseTag(rawTag);
   if (!string.IsNullOrEmpty(norm)) return norm;
  }
  return AigwNormalizeReleaseTag(entryTitle);
 }

 internal static AigwAtomReleaseInfo ParseAiGatewayReleaseAtom(string xmlRaw, string fallbackRepo) {
  var result = new AigwAtomReleaseInfo { Ok = false, Version = "", ReleasedAt = "", ReleaseUrl = "" };
  if (string.IsNullOrWhiteSpace(xmlRaw)) return result;

  try {
   var settings = new XmlReaderSettings {
    DtdProcessing = DtdProcessing.Prohibit,
    XmlResolver = null,
    MaxCharactersInDocument = 4000000,
    IgnoreComments = true,
    IgnoreWhitespace = true
   };

   AigwAtomReleaseInfo primaryStable = null;
   AigwAtomReleaseInfo primaryPrerelease = null;
   AigwAtomReleaseInfo subpkgStable = null;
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

      string safeLink = AigwSanitizeHttpsUrl(linkHref);
      if (string.IsNullOrEmpty(safeLink) && !string.IsNullOrEmpty(fallbackRepo)) {
       safeLink = AigwSanitizeHttpsUrl("https://github.com/" + fallbackRepo + "/releases");
      }
      string rawTag = AigwExtractRawTag(safeLink, entryId);
      string version = AigwExtractReleaseVersion(safeLink, entryId, title);
      string normDate = AigwNormalizeIsoTimestamp(updated);

      if (!string.IsNullOrEmpty(version)) {
       bool isRolling = AigwIsRollingTag(version) || (!string.IsNullOrEmpty(rawTag) && AigwIsRollingTag(rawTag));
       bool isPrerelease = AigwIsPrereleaseTag(version) || AigwIsPrereleaseTag(rawTag) || AigwIsPrereleaseTag(title);
       bool isSubpkg = AigwIsSubpackageTag(rawTag);

       if (!isRolling) {
        var cand = new AigwAtomReleaseInfo {
         Ok = true,
         Version = version,
         ReleasedAt = normDate,
         ReleaseUrl = safeLink
        };
        if (!isPrerelease) {
         if (isSubpkg) {
          if (subpkgStable == null) subpkgStable = cand;
         } else {
          primaryStable = cand;
          break;
         }
        } else if (!isSubpkg && primaryPrerelease == null) {
         primaryPrerelease = cand;
        }
       }
      }

      if (entriesSeen >= AigwMaxAtomEntries) break;
     }
    }
   }

   if (primaryStable != null) return primaryStable;
   if (primaryPrerelease != null) return primaryPrerelease;
   if (subpkgStable != null) return subpkgStable;
  } catch (XmlException) {
   throw;
  } catch (Exception) { }

  return result;
 }

 internal static bool IsValidRecentAiGatewaySnapshot(string existingRaw, DateTime utcNow) {
  if (string.IsNullOrWhiteSpace(existingRaw) || !IsLikelyValidJson(existingRaw)) return false;
  try {
   var root = Codec().DeserializeObject(existingRaw) as Dictionary<string, object>;
   if (root == null) return false;
   object itemsObj;
   if (!root.TryGetValue("items", out itemsObj)) return false;
   var list = itemsObj as IList;
   if (list == null || list.Count < 20) return false;
   string upd = AigwGetDictString(root, "updated_at");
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

 static AigwPriorCache ParseExistingAiGatewayHub(string existingRaw) {
  var prior = new AigwPriorCache {
   Sources = new Dictionary<string, AigwAtomReleaseInfo>(8, StringComparer.OrdinalIgnoreCase),
   Items = new Dictionary<string, AigwPriorItem>(24, StringComparer.OrdinalIgnoreCase)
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
      "litellm_atom", "portkey_atom", "newapi_atom", "higress_atom", "kong_atom"
     };
     for (int i = 0; i < keys.Length; i++) {
      object sVal;
      if (!srcDict.TryGetValue(keys[i], out sVal)) continue;
      var sd = sVal as Dictionary<string, object>;
      if (sd == null) continue;
      string ver = AigwCleanText(AigwGetDictString(sd, "version"), 36);
      string relAt = AigwNormalizeIsoTimestamp(AigwGetDictString(sd, "released_at"));
      string sUrl = AigwSanitizeHttpsUrl(AigwGetDictString(sd, "url"));
      if (!string.IsNullOrEmpty(ver)) {
       prior.Sources[keys[i]] = new AigwAtomReleaseInfo {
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
      string id = AigwCleanText(AigwGetDictString(row, "id"), 48);
      if (string.IsNullOrEmpty(id)) continue;
      prior.Items[id] = new AigwPriorItem {
       LatestVersion = AigwCleanText(AigwGetDictString(row, "latest_version"), 36),
       ReleasedAt = AigwNormalizeIsoTimestamp(AigwGetDictString(row, "released_at"))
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

 static AigwSourceStatus BuildAigwSourceStatus(
  string key,
  string labelPrefix,
  string defaultUrl,
  Dictionary<string, AigwAtomReleaseInfo> liveAtoms,
  AigwPriorCache prior) {
  AigwAtomReleaseInfo live = null;
  if (liveAtoms != null) liveAtoms.TryGetValue(key, out live);
  bool ok = live != null && live.Ok && !string.IsNullOrEmpty(live.Version);

  AigwAtomReleaseInfo prev = null;
  if (prior != null && prior.Sources != null) prior.Sources.TryGetValue(key, out prev);

  string ver = ok ? AigwCleanText(live.Version, 36) : (prev != null ? AigwCleanText(prev.Version, 36) : "");
  string relAt = ok ? AigwNormalizeIsoTimestamp(live.ReleasedAt) : (prev != null ? AigwNormalizeIsoTimestamp(prev.ReleasedAt) : "");
  string sUrl = ok ? AigwSanitizeHttpsUrl(live.ReleaseUrl) : (prev != null ? AigwSanitizeHttpsUrl(prev.ReleaseUrl) : "");
  if (string.IsNullOrEmpty(sUrl)) sUrl = defaultUrl;

  string detail = ok
   ? (labelPrefix + " " + ver)
   : (!string.IsNullOrEmpty(ver) ? ("Cached " + ver) : "");

  return new AigwSourceStatus {
   ok = ok,
   detail = AigwCleanText(detail, 48),
   version = ver,
   released_at = relAt,
   count = ok ? 1 : 0,
   url = sUrl
  };
 }

 static bool AigwResolveAtomVersion(
  string sourceKey,
  Dictionary<string, AigwAtomReleaseInfo> liveAtoms,
  AigwPriorCache prior,
  out string version,
  out string releasedAt) {
  version = "";
  releasedAt = "";
  if (string.IsNullOrEmpty(sourceKey)) return false;

  AigwAtomReleaseInfo liveRel = null;
  if (liveAtoms != null) liveAtoms.TryGetValue(sourceKey, out liveRel);
  if (liveRel != null && liveRel.Ok && !string.IsNullOrEmpty(liveRel.Version)) {
   version = AigwCleanText(liveRel.Version, 36);
   releasedAt = AigwNormalizeIsoTimestamp(liveRel.ReleasedAt);
   return true;
  }

  AigwAtomReleaseInfo prevSrc = null;
  if (prior != null && prior.Sources != null && prior.Sources.TryGetValue(sourceKey, out prevSrc) && !string.IsNullOrEmpty(prevSrc.Version)) {
   version = AigwCleanText(prevSrc.Version, 36);
   releasedAt = AigwNormalizeIsoTimestamp(prevSrc.ReleasedAt);
  }
  return false;
 }

 internal static string BuildAiGatewayHubRadarJson(
  Dictionary<string, AigwAtomReleaseInfo> liveAtoms,
  string vpsPricesRaw,
  string qcaRaw,
  string cdnStorageRaw,
  string existingCacheRaw,
  decimal usdCny) {
  var prior = ParseExistingAiGatewayHub(existingCacheRaw);
  decimal safeFx = ClampAiGatewayUsdCny(usdCny);

  var srcLiteLlm = BuildAigwSourceStatus("litellm_atom", "LiteLLM", "https://github.com/BerriAI/litellm/releases", liveAtoms, prior);
  var srcPortkey = BuildAigwSourceStatus("portkey_atom", "Portkey", "https://github.com/Portkey-AI/gateway/releases", liveAtoms, prior);
  var srcNewApi = BuildAigwSourceStatus("newapi_atom", "New API", "https://github.com/QuantumNous/new-api/releases", liveAtoms, prior);
  var srcHigress = BuildAigwSourceStatus("higress_atom", "Higress", "https://github.com/alibaba/higress/releases", liveAtoms, prior);
  var srcKong = BuildAigwSourceStatus("kong_atom", "Kong", "https://github.com/Kong/kong/releases", liveAtoms, prior);

  int liveFeedsOk = (srcLiteLlm.ok ? 1 : 0)
   + (srcPortkey.ok ? 1 : 0)
   + (srcNewApi.ok ? 1 : 0)
   + (srcHigress.ok ? 1 : 0)
   + (srcKong.ok ? 1 : 0);

  // All-source failure guard: preserve valid prior 20-item snapshot within 24h
  if (liveFeedsOk == 0 && IsValidRecentAiGatewaySnapshot(existingCacheRaw, DateTime.UtcNow)) {
   return null;
  }
  if (liveFeedsOk == 0 && !string.IsNullOrWhiteSpace(existingCacheRaw) && prior.Items.Count >= 20) {
   return null;
  }

  var vpsBench = ParseAiGatewayVpsBenchmarks(vpsPricesRaw, safeFx);
  var backupBench = ParseAiGatewayBackupBenchmark(qcaRaw, cdnStorageRaw, safeFx);

  var baseCosts = new AigwCostResult[aigwCatalog.Length];
  decimal assassinPeakGwCny = 0m;
  string assassinPeakLabel = "";
  decimal bestSelfhostGwCny = decimal.MaxValue;

  for (int i = 0; i < aigwCatalog.Length; i++) {
   var spec = aigwCatalog[i];
   var c = ComputeAiGatewayHubCost(
    spec.Pricing,
    AigwBaselineReqsM, AigwBaselineCacheHitPct, AigwBaselineSeats, AigwBaselineMode,
    safeFx, vpsBench.Vps2C4GCnyMo, vpsBench.Vps4C8GCnyMo, vpsBench.Vps8C16GCnyMo, backupBench.CnyGbMo);
   baseCosts[i] = c;
   if (spec.IsAssassinRef && c.GwFeeCny > assassinPeakGwCny) {
    assassinPeakGwCny = c.GwFeeCny;
    assassinPeakLabel = spec.Name;
   }
   if (spec.SelfhostCapable && c.GwFeeCny < bestSelfhostGwCny) {
    bestSelfhostGwCny = c.GwFeeCny;
   }
  }
  if (bestSelfhostGwCny == decimal.MaxValue) bestSelfhostGwCny = vpsBench.Vps2C4GCnyMo;

  var items = new List<AigwCatalogItem>(aigwCatalog.Length);
  int keypoolCnt = 0;
  int cloudnativeCnt = 0;
  int assassinCnt = 0;
  int selfhostCnt = 0;
  int zeroTaxCnt = 0;
  int semanticCnt = 0;
  decimal maxGwSavedCny = 0m;
  decimal maxTokenSavedCny = 0m;
  decimal maxTotalSavedCny = 0m;

  for (int i = 0; i < aigwCatalog.Length; i++) {
   var spec = aigwCatalog[i];
   string safeUrl = AigwSanitizeHttpsUrl(spec.Url);
   if (string.IsNullOrEmpty(safeUrl)) continue;

   AigwPriorItem priorItem = null;
   prior.Items.TryGetValue(spec.Id, out priorItem);

   string latestVer = "";
   string releasedAt = "";
   bool sourceMatched = false;

   if (!string.IsNullOrEmpty(spec.SourceKey)) {
    string v1, d1;
    bool ok1 = AigwResolveAtomVersion(spec.SourceKey, liveAtoms, prior, out v1, out d1);
    sourceMatched = ok1;
    if (!string.IsNullOrEmpty(v1)) {
     latestVer = v1;
     releasedAt = d1;
    } else if (priorItem != null && !string.IsNullOrEmpty(priorItem.LatestVersion)) {
     latestVer = AigwCleanText(priorItem.LatestVersion, 36);
     releasedAt = AigwNormalizeIsoTimestamp(priorItem.ReleasedAt);
    }
   }

   var c = baseCosts[i];
   decimal netGwSaved = AigwRoundClean(assassinPeakGwCny - c.GwFeeCny, 2);
   if (netGwSaved < 0m) netGwSaved = 0m;
   decimal totalSaved = AigwRoundClean(netGwSaved + c.TokenSavedCny, 2);
   if (totalSaved < 0m) totalSaved = 0m;

   if (string.Equals(spec.Track, AigwTrackKeyPool, StringComparison.Ordinal)) keypoolCnt++;
   else if (string.Equals(spec.Track, AigwTrackCloudNative, StringComparison.Ordinal)) cloudnativeCnt++;
   else if (string.Equals(spec.Track, AigwTrackManagedAssassin, StringComparison.Ordinal)) assassinCnt++;

   if (spec.SelfhostCapable) selfhostCnt++;
   if (spec.ZeroMarkupSeatTax) zeroTaxCnt++;
   if (spec.Pricing.supports_semantic_cache) semanticCnt++;
   if (netGwSaved > maxGwSavedCny) maxGwSavedCny = netGwSaved;
   if (c.TokenSavedCny > maxTokenSavedCny) maxTokenSavedCny = c.TokenSavedCny;
   if (totalSaved > maxTotalSavedCny) maxTotalSavedCny = totalSaved;

   items.Add(new AigwCatalogItem {
    id = spec.Id,
    name = spec.Name,
    track = spec.Track,
    billing_model = AigwCleanText(spec.BillingModel, 54),
    license = AigwCleanText(spec.License, 22),
    free_tier = AigwCleanText(spec.FreeTier, 52),
    selfhost_capable = spec.SelfhostCapable,
    zero_markup_seat_tax = spec.ZeroMarkupSeatTax,
    supports_semantic_cache = spec.Pricing.supports_semantic_cache,
    is_assassin_ref = spec.IsAssassinRef,
    vps_tier = AigwCleanText(spec.VpsTier, 10),
    source_key = AigwCleanText(spec.SourceKey, 20),
    gw_fee_cny_baseline = c.GwFeeCny,
    token_saved_cny_baseline = c.TokenSavedCny,
    net_gw_saved_cny_baseline = netGwSaved,
    total_saved_cny_baseline = totalSaved,
    pricing_params = spec.Pricing,
    latest_version = latestVer,
    released_at = releasedAt,
    source_matched = sourceMatched,
    quick_cmd = AigwCleanText(spec.QuickCmd, 118),
    pitfall_note = AigwCleanText(spec.PitfallNote, 58),
    url = safeUrl
   });
  }

  string nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  var payload = new AigwRadarPayload {
   updated_at = nowIso,
   fx_usd_cny = safeFx,
   sources = new AigwSources {
    litellm_atom = srcLiteLlm,
    portkey_atom = srcPortkey,
    newapi_atom = srcNewApi,
    higress_atom = srcHigress,
    kong_atom = srcKong
   },
   benchmarks = new AigwBenchmarks {
    vps_2c4g_monthly_cny = vpsBench.Vps2C4GCnyMo,
    vps_2c4g_label = vpsBench.Vps2C4GLabel,
    vps_4c8g_monthly_cny = vpsBench.Vps4C8GCnyMo,
    vps_4c8g_label = vpsBench.Vps4C8GLabel,
    vps_8c16g_monthly_cny = vpsBench.Vps8C16GCnyMo,
    vps_8c16g_label = vpsBench.Vps8C16GLabel,
    backup_gb_monthly_cny = backupBench.CnyGbMo,
    backup_gb_monthly_usd = backupBench.UsdGbMo,
    backup_storage_label = backupBench.Label,
    baseline_reqs_m = AigwBaselineReqsM,
    baseline_upstream_usd = AigwRoundClean((decimal)AigwBaselineReqsM * AigwUpstreamUsdPerMReq, 2),
    baseline_cache_hit_pct = AigwBaselineCacheHitPct,
    baseline_seats = AigwBaselineSeats,
    baseline_mode = AigwBaselineMode,
    assassin_peak_gw_fee_cny = AigwRoundClean(assassinPeakGwCny, 2),
    assassin_peak_label = AigwCleanText(assassinPeakLabel, 46),
    best_selfhost_gw_fee_cny = AigwRoundClean(bestSelfhostGwCny, 2),
    max_gw_saved_cny = AigwRoundClean(maxGwSavedCny, 2),
    max_semantic_token_saved_cny = AigwRoundClean(maxTokenSavedCny, 2),
    max_total_saved_cny = AigwRoundClean(maxTotalSavedCny, 2),
    basis_note = "基准：50M请求/月($2000上游) · 35%语义缓存命中 · 25席位 · 多号池429秒切，联动实盘NVMe VPS与R2/B2归档"
   },
   summary = new AigwSummary {
    total = items.Count,
    keypool_count = keypoolCnt,
    cloudnative_count = cloudnativeCnt,
    assassin_count = assassinCnt,
    selfhost_count = selfhostCnt,
    zero_tax_count = zeroTaxCnt,
    semantic_cache_count = semanticCnt,
    live_feeds_ok = liveFeedsOk,
    live_feeds_total = 5,
    max_gw_saved_cny_baseline = AigwRoundClean(maxGwSavedCny, 2),
    max_total_saved_cny_baseline = AigwRoundClean(maxTotalSavedCny, 2)
   },
   items = items
  };

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  // Progressive trimmer to hard-cap UTF-8 no BOM output <= 26,624 bytes (26 KB)
  if (utf8NoBom.GetByteCount(serialized) > AigwMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = AigwCleanText(payload.items[i].pitfall_note, 42);
    payload.items[i].billing_model = AigwCleanText(payload.items[i].billing_model, 38);
    payload.items[i].free_tier = AigwCleanText(payload.items[i].free_tier, 36);
    payload.items[i].quick_cmd = AigwCleanText(payload.items[i].quick_cmd, 80);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > AigwMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = AigwCleanText(payload.items[i].pitfall_note, 24);
    payload.items[i].billing_model = AigwCleanText(payload.items[i].billing_model, 28);
    payload.items[i].free_tier = AigwCleanText(payload.items[i].free_tier, 24);
    payload.items[i].quick_cmd = AigwCleanText(payload.items[i].quick_cmd, 56);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > AigwMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = "";
    payload.items[i].free_tier = AigwCleanText(payload.items[i].free_tier, 18);
    payload.items[i].quick_cmd = AigwCleanText(payload.items[i].quick_cmd, 42);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > AigwMaxPayloadBytes) {
   return null;
  }

  return serialized;
 }

 static async Task<string> ReadAigwBoundedStringAsync(HttpResponseMessage resp, int maxBytes, CancellationToken ct) {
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

 static async Task<string> FetchAigwAtomAsync(HttpClient primary, HttpClient fallback, string url) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(AigwSourceTimeoutSeconds))) {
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
        attemptCts.CancelAfter(TimeSpan.FromSeconds(AigwPrimaryAttemptSeconds));
       }
       using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, "application/atom+xml,application/xml,text/xml;q=0.9,*/*;q=0.8", attemptCts.Token)) {
        if (!resp.IsSuccessStatusCode) {
         if (hasFallback) continue;
         return null;
        }
        return await ReadAigwBoundedStringAsync(resp, AigwMaxResponseBytes, attemptCts.Token);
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

 static string ReadAigwOptionalFile(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   string content = ReadTextReadOnlyShared(path);
   return IsLikelyValidJson(content) ? content : null;
  } catch (Exception) {
   return null;
  }
 }

 internal static async Task<string> BuildAiGatewayHubRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  string vpsRaw = null;
  string qcaRaw = null;
  string cdnRaw = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = ReadAigwOptionalFile(Path.Combine(cacheDir, "live-ai-gateway-hub.json"));
   vpsRaw = ReadAigwOptionalFile(Path.Combine(cacheDir, "live-vps-prices.json"));
   qcaRaw = ReadAigwOptionalFile(Path.Combine(cacheDir, "live-queue-cache-alt.json"));
   cdnRaw = ReadAigwOptionalFile(Path.Combine(cacheDir, "live-cdn-storage.json"));
  }
  decimal usdCny = ReadAiGatewayUsdCny(cacheDir);

  var liveAtoms = new Dictionary<string, AigwAtomReleaseInfo>(8, StringComparer.OrdinalIgnoreCase);
  var atomSync = new object();

  var endpoints = new Tuple<string, string, string>[] {
   Tuple.Create("litellm_atom", AigwLiteLlmAtomUrl, "BerriAI/litellm"),
   Tuple.Create("portkey_atom", AigwPortkeyAtomUrl, "Portkey-AI/gateway"),
   Tuple.Create("newapi_atom", AigwNewApiAtomUrl, "QuantumNous/new-api"),
   Tuple.Create("higress_atom", AigwHigressAtomUrl, "alibaba/higress"),
   Tuple.Create("kong_atom", AigwKongAtomUrl, "Kong/kong")
  };

  using (var gate = new SemaphoreSlim(AigwConcurrency, AigwConcurrency)) {
   var tasks = new List<Task>(endpoints.Length);
   for (int i = 0; i < endpoints.Length; i++) {
    var ep = endpoints[i];
    tasks.Add(RunThrottledAsync(gate, async () => {
     string xmlRaw = await FetchAigwAtomAsync(primary, fallback, ep.Item2);
     if (!string.IsNullOrWhiteSpace(xmlRaw)) {
      try {
       var parsed = await Task.Run(() => ParseAiGatewayReleaseAtom(xmlRaw, ep.Item3));
       lock (atomSync) {
        liveAtoms[ep.Item1] = parsed;
       }
      } catch (XmlException) { }
     }
    }));
   }
   await Task.WhenAll(tasks);
  }

  return await Task.Run(() => BuildAiGatewayHubRadarJson(liveAtoms, vpsRaw, qcaRaw, cdnRaw, existingRaw, usdCny));
 }

 internal static void SaveAiGatewayHubCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid ai-gateway-hub radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > AigwMaxPayloadBytes) {
   throw new InvalidDataException("AI Gateway Hub cache exceeds 26624 byte limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  Directory.CreateDirectory(cacheDir);
  string livePath = Path.Combine(cacheDir, "live-ai-gateway-hub.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncAiGatewayHubRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-ai-gateway-hub.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, AiGatewayHubTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["ai-gateway-hub.jsonState"] = "ok";
    data["ai-gateway-hub.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
   }
   return;
  }

  try {
   string payload = await BuildAiGatewayHubRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > AigwMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["ai-gateway-hub.jsonState"] = "error"; }
    }
    return;
   }
   lock (aiGatewayHubSync) {
    SaveLiveCache("ai-gateway-hub.json", payload);
   }
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["ai-gateway-hub.jsonState"] = "error"; }
   }
  }
 }
}
