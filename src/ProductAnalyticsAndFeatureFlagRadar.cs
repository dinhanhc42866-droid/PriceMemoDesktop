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
 // Product Analytics, Session Replay, A/B Testing & Feature Flag Alt Radar (56th Engine · V24.0)
 // ============================================================================

 internal static readonly TimeSpan ProductAnalyticsAltTtl = TimeSpan.FromMinutes(360);

 const int PafMaxPayloadBytes = 26624;
 const int PafConcurrency = 4;
 const int PafSourceTimeoutSeconds = 12;
 const int PafPrimaryAttemptSeconds = 7;
 const int PafMaxResponseBytes = 4 * 1024 * 1024;
 const int PafMaxAtomEntries = 8;

 const decimal PafFallbackUsdCny = 6.6886m;
 const decimal PafMinUsdCny = 6.0m;
 const decimal PafMaxUsdCny = 8.5m;

 const decimal PafFallbackVps2C4GCnyMo = 27.69m;
 const decimal PafFallbackVps4C8GCnyMo = 52.44m;
 const decimal PafFallbackVps8C16GCnyMo = 118.19m;
 const decimal PafFallbackR2UsdGbMo = 0.015m;
 const decimal PafFallbackB2UsdGbMo = 0.006m;

 // Baseline workload: 10M events/mo * 25K session replays/mo * 50K flag eval MAU * 10 team seats
 const int PafBaselineEventsM = 10;
 const int PafBaselineReplaysK = 25;
 const int PafBaselineFlagMauK = 50;
 const int PafBaselineSeats = 10;

 const string PafTrackAnalytics = "product_web_analytics";
 const string PafTrackFlags = "feature_flags_ab_testing";
 const string PafTrackCommercial = "commercial_analytics_flag_assassins";

 const string PafKindSelfHostAnalytics = "selfhost_analytics";
 const string PafKindSelfHostAllInOne = "selfhost_allinone";
 const string PafKindSelfHostFlags = "selfhost_flags";
 const string PafKindCommercialFlags = "commercial_flags";
 const string PafKindCommercialAnalytics = "commercial_analytics";
 const string PafKindCommercialReplay = "commercial_replay";

 const string PafPostHogAtomUrl = "https://github.com/PostHog/posthog/releases.atom";
 const string PafUmamiAtomUrl = "https://github.com/umami-software/umami/releases.atom";
 const string PafPlausibleAtomUrl = "https://github.com/plausible/analytics/releases.atom";
 const string PafGrowthBookAtomUrl = "https://github.com/growthbook/growthbook/releases.atom";
 const string PafUnleashAtomUrl = "https://github.com/Unleash/unleash/releases.atom";

 readonly object productAnalyticsAltSync = new object();

 static readonly Regex pafUsdCnyHeadRegex = new Regex(
  @"""(?:usd_cny|fx_usd_cny)""\s*:\s*([0-9]+(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex pafReleaseTagUrlRegex = new Regex(
  @"/releases/tag/([^?#]+)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex pafAtomIdTagRegex = new Regex(
  @"Repository/\d+/(.+)$",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex pafReleasedSuffixRegex = new Regex(
  @"[-_\s](?:released|release)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 // Matches standalone rolling tags and scoped rolling tags such as hobby-latest or app-nightly
 static readonly Regex pafRollingTagRegex = new Regex(
  @"^(?:nightly|canary|alpha|beta|rc|preview|dev|pre|snapshot|edge|experimental|insiders|latest|main|master|continuous|stable|unstable)$|(?:^|[-_/@\s(])(?:nightly|canary|latest|snapshot|continuous|edge|experimental|insiders)\)?$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 // Covers v3.2.0-rc.0, hog/v1.2.1-beta.1, v2.0.0-alpha.2, 2.0.0b17, v8.5.0-canary.1, nightly/snapshot tags
 static readonly Regex pafPrereleaseTagRegex = new Regex(
  @"(?:(?:^|[-._/@])(?:nightly|canary|alpha|beta|rc|preview|dev|pre|snapshot|edge|experimental|insiders)(?:[-._]?\d*)?(?:$|[-._])|\d(?:a|b|rc)\d+$|\d[._-](?:a|b|rc)[._-]?\d+$)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 // Matches pure semver tags (v3.5.1, 3.2.2, release-v1.0.0)
 static readonly Regex pafPureSemverRegex = new Regex(
  @"^(?:(?:release|ver|version)[-_/ ]?)?v?(\d+\.\d+(?:\.\d+){0,2}(?:-[0-9A-Za-z.-]+)?)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 // Matches scoped monorepo tags: hog/v1.2.1, desktop-v0.61.1226, @posthog/agent@2.4.374, @posthog/agent 2.4.374, agent-v2.4.374
 static readonly Regex pafScopedMonorepoRegex = new Regex(
  @"^(?:@[A-Za-z0-9._-]+/)?([A-Za-z][A-Za-z0-9._-]{0,20})(?:/v?|@v?|-v|\s+v?)(\d+\.\d+(?:\.\d+){0,2}(?:-[0-9A-Za-z.-]+)?)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex pafSemverFallbackRegex = new Regex(
  @"(?:^|[/@_ -]|v)(\d+\.\d+(?:\.\d+){0,2}(?:-[0-9A-Za-z.-]+)?)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex pafControlCharRegex = new Regex(
  @"[\r\n\t\x00-\x1F\x7F]+",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 public sealed class PafSourceStatus {
  public bool ok { get; set; }
  public string detail { get; set; }
  public string version { get; set; }
  public string released_at { get; set; }
  public int count { get; set; }
  public string url { get; set; }
 }

 public sealed class PafSources {
  public PafSourceStatus posthog_atom { get; set; }
  public PafSourceStatus umami_atom { get; set; }
  public PafSourceStatus plausible_atom { get; set; }
  public PafSourceStatus growthbook_atom { get; set; }
  public PafSourceStatus unleash_atom { get; set; }
 }

 public sealed class PafBenchmarks {
  public decimal vps_2c4g_monthly_cny { get; set; }
  public string vps_2c4g_label { get; set; }
  public decimal vps_4c8g_monthly_cny { get; set; }
  public string vps_4c8g_label { get; set; }
  public decimal vps_8c16g_monthly_cny { get; set; }
  public string vps_8c16g_label { get; set; }
  public decimal r2_storage_gb_monthly_cny { get; set; }
  public decimal b2_storage_gb_monthly_cny { get; set; }
  public decimal storage_gb_monthly_cny { get; set; }
  public string storage_label { get; set; }
  public decimal assassin_peak_baseline_cny { get; set; }
  public string assassin_peak_label { get; set; }
  public decimal best_selfhost_baseline_cny { get; set; }
  public decimal max_saved_baseline_cny { get; set; }
 }

 public sealed class PafBaseline {
  public int events_m { get; set; }
  public int replays_k { get; set; }
  public int flag_mau_k { get; set; }
  public int seats { get; set; }
  public int[] events_m_options { get; set; }
  public int[] replays_k_options { get; set; }
  public int[] flag_mau_k_options { get; set; }
  public int[] seats_options { get; set; }
  public string basis_note { get; set; }
 }

 public sealed class PafSummary {
  public int total { get; set; }
  public int analytics_count { get; set; }
  public int flags_count { get; set; }
  public int commercial_count { get; set; }
  public int selfhost_count { get; set; }
  public int zero_mau_flag_tax_count { get; set; }
  public int live_feeds_ok { get; set; }
  public int live_feeds_total { get; set; }
  public decimal max_saved_cny_baseline { get; set; }
 }

 public sealed class PafPricingParams {
  public string kind { get; set; }
  public string vps_tier { get; set; }
  public decimal base_usd { get; set; }
  public decimal included_events_m { get; set; }
  public decimal per_extra_event_m_usd { get; set; }
  public decimal included_replays_k { get; set; }
  public decimal per_extra_replay_k_usd { get; set; }
  public decimal included_flag_mau_k { get; set; }
  public decimal per_extra_mau_k_usd { get; set; }
  public int included_seats { get; set; }
  public decimal per_extra_seat_usd { get; set; }
  public decimal archive_gb_per_m_events { get; set; }
  public decimal archive_gb_per_k_replays { get; set; }
 }

 public sealed class PafCatalogItem {
  public string id { get; set; }
  public string name { get; set; }
  public string track { get; set; }
  public string kind { get; set; }
  public bool selfhost_capable { get; set; }
  public bool zero_mau_flag_tax { get; set; }
  public string latest_version { get; set; }
  public string released_at { get; set; }
  public PafPricingParams pricing_params { get; set; }
  public string vps_tier { get; set; }
  public decimal est_cny_baseline { get; set; }
  public decimal vs_assassin_saved_cny { get; set; }
  public string quick_cmd { get; set; }
  public string license { get; set; }
  public string url { get; set; }
  public string summary { get; set; }
  public string pitfall_note { get; set; }
 }

 public sealed class PafRadarPayload {
  public string updated_at { get; set; }
  public decimal usd_cny { get; set; }
  public PafSources sources { get; set; }
  public PafBenchmarks benchmarks { get; set; }
  public PafBaseline baseline { get; set; }
  public PafSummary summary { get; set; }
  public List<PafCatalogItem> items { get; set; }
 }

 internal sealed class PafAtomReleaseInfo {
  public bool Ok;
  public string Version;
  public string ReleasedAt;
  public string ReleaseUrl;
 }

 sealed class PafPriorItem {
  public string LatestVersion;
  public string ReleasedAt;
 }

 sealed class PafPriorCache {
  public Dictionary<string, PafAtomReleaseInfo> Sources;
  public Dictionary<string, PafPriorItem> Items;
 }

 internal sealed class PafVpsBench {
  public decimal Vps2C4GCnyMo;
  public string Vps2C4GLabel;
  public decimal Vps4C8GCnyMo;
  public string Vps4C8GLabel;
  public decimal Vps8C16GCnyMo;
  public string Vps8C16GLabel;
 }

 internal sealed class PafStorageBench {
  public decimal R2UsdGbMo;
  public decimal B2UsdGbMo;
  public decimal R2CnyGbMo;
  public decimal B2CnyGbMo;
  public decimal BestCnyGbMo;
  public string Label;
 }

 sealed class PafCatalogSpec {
  public string Id;
  public string Name;
  public string Track;
  public string Kind;
  public string License;
  public bool SelfhostCapable;
  public bool ZeroMauFlagTax;
  public string VpsTier;
  public PafPricingParams Pricing;
  public string SourceKey;
  public string QuickCmd;
  public string Summary;
  public string PitfallNote;
  public string Url;

  public PafCatalogSpec(
   string id,
   string name,
   string track,
   string kind,
   string license,
   bool selfhostCapable,
   bool zeroMauFlagTax,
   string vpsTier,
   PafPricingParams pricing,
   string sourceKey,
   string quickCmd,
   string summary,
   string pitfallNote,
   string url) {
   Id = id;
   Name = name;
   Track = track;
   Kind = kind;
   License = license;
   SelfhostCapable = selfhostCapable;
   ZeroMauFlagTax = zeroMauFlagTax;
   VpsTier = vpsTier;
   Pricing = pricing;
   SourceKey = sourceKey;
   QuickCmd = quickCmd;
   Summary = summary;
   PitfallNote = pitfallNote;
   Url = url;
  }
 }

 static PafPricingParams MakePafPricing(
  string kind,
  string vpsTier,
  decimal baseUsd,
  decimal includedEventsM,
  decimal perExtraEventMUsd,
  decimal includedReplaysK,
  decimal perExtraReplayKUsd,
  decimal includedFlagMauK,
  decimal perExtraMauKUsd,
  int includedSeats,
  decimal perExtraSeatUsd,
  decimal archiveGbPerMEvents,
  decimal archiveGbPerKReplays) {
  return new PafPricingParams {
   kind = kind,
   vps_tier = vpsTier,
   base_usd = PafRoundClean(baseUsd, 2),
   included_events_m = PafRoundClean(includedEventsM, 2),
   per_extra_event_m_usd = PafRoundClean(perExtraEventMUsd, 2),
   included_replays_k = PafRoundClean(includedReplaysK, 2),
   per_extra_replay_k_usd = PafRoundClean(perExtraReplayKUsd, 2),
   included_flag_mau_k = PafRoundClean(includedFlagMauK, 2),
   per_extra_mau_k_usd = PafRoundClean(perExtraMauKUsd, 2),
   included_seats = includedSeats,
   per_extra_seat_usd = PafRoundClean(perExtraSeatUsd, 2),
   archive_gb_per_m_events = PafRoundClean(archiveGbPerMEvents, 2),
   archive_gb_per_k_replays = PafRoundClean(archiveGbPerKReplays, 2)
  };
 }

 static readonly PafCatalogSpec[] pafCatalog = {
  // ===== 1. product_web_analytics (7 items) =====
  new PafCatalogSpec(
   "umami-v2",
   "Umami v2 (轻量隐私 Web 埋点)",
   PafTrackAnalytics, PafKindSelfHostAnalytics, "MIT",
   true, true, "2c4g",
   MakePafPricing(PafKindSelfHostAnalytics, "2c4g", 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0, 0m, 0.35m, 0m),
   "umami_atom",
   "docker run -d --name umami -p 3000:3000 -e DATABASE_URL=postgresql://u:p@db/umami ghcr.io/umami-software/umami:postgresql-latest",
   "极简无 Cookie Web 分析与漏斗留存，2KB 脚本低入侵，PG 单机即可承载千万级 PV",
   "默认不带会话回放与特性开关；超 50M 月事件建议独立 Postgres NVMe 盘并按月分区",
   "https://github.com/umami-software/umami"),

  new PafCatalogSpec(
   "plausible-ce",
   "Plausible Community Edition (ClickHouse 统计)",
   PafTrackAnalytics, PafKindSelfHostAnalytics, "AGPL-3.0",
   true, true, "2c4g",
   MakePafPricing(PafKindSelfHostAnalytics, "2c4g", 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0, 0m, 0.25m, 0m),
   "plausible_atom",
   "git clone https://github.com/plausible/community-edition && cd community-edition && docker compose up -d",
   "ClickHouse 列式高压缩 + Elixir 后端，单屏实时看板，免 Cookie 弹窗且内存克制",
   "社区版按半年大版本打包；ClickHouse 需预留至少 2GB 内存防止高并发查询 OOM",
   "https://github.com/plausible/analytics"),

  new PafCatalogSpec(
   "posthog-selfhost",
   "PostHog Hobby / Self-Host (全栈埋点·回放·开关)",
   PafTrackAnalytics, PafKindSelfHostAllInOne, "MIT / Expat",
   true, true, "4c8g",
   MakePafPricing(PafKindSelfHostAllInOne, "4c8g", 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0, 0m, 0.85m, 0.80m),
   "posthog_atom",
   "curl -fsSL https://raw.githubusercontent.com/posthog/posthog/HEAD/bin/deploy-hobby -o deploy-hobby && bash deploy-hobby",
   "产品埋点、会话回放、漏斗留存、A/B 实验与特性开关五合一，回放直存 R2/B2 零出站",
   "全栈组件含 ClickHouse+Kafka+Redis，起配建议 4C8G 以上，超过 50M 事件需分离存储卷",
   "https://github.com/PostHog/posthog"),

  new PafCatalogSpec(
   "matomo-onprem",
   "Matomo On-Premise (自建企业 Web 分析)",
   PafTrackAnalytics, PafKindSelfHostAnalytics, "GPL-3.0",
   true, true, "4c8g",
   MakePafPricing(PafKindSelfHostAnalytics, "4c8g", 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0, 0m, 0.65m, 0m),
   "",
   "docker run -d --name matomo -p 8080:80 -v matomo_data:/var/www/html matomo:latest",
   "老牌全功能 GA4 替代，内置转化目标、归因报表与数据合规审计，数据 100% 落自有库",
   "热力图、会话录制与 A/B 测试属付费插件；千万级事件须关闭浏览器触发归档改走 Cron",
   "https://github.com/matomo-org/matomo"),

  new PafCatalogSpec(
   "rybbit-openpanel",
   "Rybbit / OpenPanel (ClickHouse 现代实时分析)",
   PafTrackAnalytics, PafKindSelfHostAnalytics, "AGPL-3.0",
   true, true, "2c4g",
   MakePafPricing(PafKindSelfHostAnalytics, "2c4g", 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0, 0m, 0.30m, 0m),
   "",
   "git clone https://github.com/rybbit-io/rybbit && cd rybbit && docker compose up -d",
   "新一代开源产品与 Web 事件分析，ClickHouse 引擎秒级下钻用户画像与自定义漏斗",
   "生态与移动端原生 SDK 尚在快速迭代期，生产升级前先锁死镜像标签并验证 Schema 迁移",
   "https://github.com/rybbit-io/rybbit"),

  new PafCatalogSpec(
   "pirsch-ackee-selfhost",
   "Pirsch / Ackee Self-Host (无 Cookie 服务端埋点)",
   PafTrackAnalytics, PafKindSelfHostAnalytics, "MIT",
   true, true, "2c4g",
   MakePafPricing(PafKindSelfHostAnalytics, "2c4g", 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0, 0m, 0.20m, 0m),
   "",
   "docker run -d --name ackee -p 3000:3000 -e ACKEE_MONGODB=mongodb://mongo/ackee electerious/ackee",
   "极简隐私优先架构，支持无前端脚本的服务端事件采集与自定义事件统计，资源极省",
   "偏向站点与轻量产品指标，缺少复杂群组留存、多步路径分析及原生 A/B 实验分流",
   "https://github.com/electerious/Ackee"),

  new PafCatalogSpec(
   "countly-ce",
   "Countly Community Edition (移动与产品埋点)",
   PafTrackAnalytics, PafKindSelfHostAnalytics, "AGPL-3.0",
   true, true, "4c8g",
   MakePafPricing(PafKindSelfHostAnalytics, "4c8g", 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0, 0m, 0.60m, 0m),
   "",
   "git clone https://github.com/Countly/countly-server && docker compose -f docker-compose.yml up -d",
   "iOS/Android/桌面/Web 全端 SDK 完备，自带崩溃堆栈与自定义事件监控，无按量抽税",
   "高级留存、漏斗与远程配置集中在企业版；MongoDB 高写入需配独立 SSD 与 TTL 清理",
   "https://github.com/Countly/countly-server"),

  // ===== 2. feature_flags_ab_testing (7 items) =====
  new PafCatalogSpec(
   "growthbook-selfhost",
   "GrowthBook Self-Host (贝叶斯 A/B 实验 + 开关)",
   PafTrackFlags, PafKindSelfHostFlags, "MIT",
   true, true, "2c4g",
   MakePafPricing(PafKindSelfHostFlags, "2c4g", 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0, 0m, 0.05m, 0m),
   "growthbook_atom",
   "docker run -d --name growthbook -p 3000:3000 -p 3100:3100 growthbook/growthbook:latest",
   "直连自有数仓跑贝叶斯/频率派 A/B 检验，零 MAU 开关税，本地 SDK 毫秒级离线评估",
   "SSO、RBAC 细粒度审批与多组织隔离属 Pro/Enterprise 特性；大流量建议前挂 Edge CDN",
   "https://github.com/growthbook/growthbook"),

  new PafCatalogSpec(
   "unleash-oss",
   "Unleash Open Source (企业级特性开关引擎)",
   PafTrackFlags, PafKindSelfHostFlags, "Apache-2.0",
   true, true, "2c4g",
   MakePafPricing(PafKindSelfHostFlags, "2c4g", 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0, 0m, 0.05m, 0m),
   "unleash_atom",
   "docker run -d --name unleash -p 4242:4242 -e DATABASE_URL=postgres://u:p@db/unleash unleashorg/unleash-server",
   "多语言官方 SDK 齐备，渐进灰度、约束规则与 Unleash Edge 边车缓存扛百万级并发评估",
   "开源版不内置变更审批流与多环境 RBAC 细控，超大客户端集群需配 Unleash Edge 代理",
   "https://github.com/Unleash/unleash"),

  new PafCatalogSpec(
   "flagsmith-oss",
   "Flagsmith Open Source (特性开关 + 远程配置)",
   PafTrackFlags, PafKindSelfHostFlags, "BSD-3-Clause",
   true, true, "2c4g",
   MakePafPricing(PafKindSelfHostFlags, "2c4g", 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0, 0m, 0.05m, 0m),
   "",
   "curl -fsSL https://raw.githubusercontent.com/Flagsmith/flagsmith/main/docker-compose.yml | docker compose -f - up -d",
   "特性开关 + 多变量远程配置 + 用户分群一体化，支持本地评估模式免除高频 API 往返",
   "开源自建版不含实时审计日志与 SAML SSO，高并发客户端务必开启本地规则缓存模式",
   "https://github.com/Flagsmith/flagsmith"),

  new PafCatalogSpec(
   "flipt-gitops",
   "Flipt (Go 单二进制 GitOps 开关)",
   PafTrackFlags, PafKindSelfHostFlags, "GPL-3.0",
   true, true, "2c4g",
   MakePafPricing(PafKindSelfHostFlags, "2c4g", 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0, 0m, 0.03m, 0m),
   "",
   "docker run -d --name flipt -p 8080:8080 -p 9000:9000 docker.flipt.io/flipt/flipt:latest",
   "Go 单二进制低内存，原生 GitOps YAML 声明式版本管理，gRPC/REST 与 OpenFeature 兼容",
   "纯开关与流量分配引擎，不包含内置统计显著性报表，需将曝光事件回流到自有分析库",
   "https://github.com/flipt-io/flipt"),

  new PafCatalogSpec(
   "go-feature-flag",
   "GO Feature Flag (无数据库轻量开关代理)",
   PafTrackFlags, PafKindSelfHostFlags, "MIT",
   true, true, "2c4g",
   MakePafPricing(PafKindSelfHostFlags, "2c4g", 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0, 0m, 0m, 0m),
   "",
   "docker run -d --name goff -p 1031:1031 -v ./flags.yaml:/goff/flags.yaml gofeatureflag/go-feature-flag:latest",
   "零数据库依赖，直接从 Git/S3/R2 拉取 YAML 规则，Relay Proxy 扛高并发几乎零额外开销",
   "没有内置可视化管理后台，修改开关通过 Git PR 或配置文件推送，适合工程师主导团队",
   "https://github.com/thomaspoignant/go-feature-flag"),

  new PafCatalogSpec(
   "openfeature-flagd",
   "OpenFeature + Flagd (CNCF 标准边车开关)",
   PafTrackFlags, PafKindSelfHostFlags, "Apache-2.0",
   true, true, "2c4g",
   MakePafPricing(PafKindSelfHostFlags, "2c4g", 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0, 0m, 0m, 0m),
   "",
   "docker run -d --name flagd -p 8013:8013 -v ./flags.json:/etc/flagd/flags.json ghcr.io/open-feature/flagd:latest start --uri file:/etc/flagd/flags.json",
   "CNCF 孵化中立标准接口，一次接入随时切换后端供应商，flagd 边车微秒级本地求值",
   "仅提供标准 SDK 与轻边车求值，管理 UI、权限审计与实验分析需搭配上游控制面实现",
   "https://github.com/open-feature/flagd"),

  new PafCatalogSpec(
   "featbit-selfhost",
   "FeatBit (高并发实时开关 + A/B 指标)",
   PafTrackFlags, PafKindSelfHostFlags, "MIT",
   true, true, "4c8g",
   MakePafPricing(PafKindSelfHostFlags, "4c8g", 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0, 0m, 0.08m, 0m),
   "",
   "git clone https://github.com/featbit/featbit && cd featbit && docker compose up -d",
   ".NET + ClickHouse 高吞吐 WebSocket 实时推送开关变更，内置 A/B 实验统计与中文友好 UI",
   "完整 Docker 栈含 MongoDB+Redis+ClickHouse，内存占用高于纯 Go 代理，建议 4C8G 起步",
   "https://github.com/featbit/featbit"),

  // ===== 3. commercial_analytics_flag_assassins (6 items) =====
  new PafCatalogSpec(
   "launchdarkly-pro",
   "LaunchDarkly Enterprise/Pro (席位+MAU开关刺客)",
   PafTrackCommercial, PafKindCommercialFlags, "Commercial SaaS",
   false, false, "saas",
   MakePafPricing(PafKindCommercialFlags, "saas", 200m, 0m, 0m, 0m, 0m, 10m, 12m, 5, 20m, 0m, 0m),
   "",
   "ldcli flags list --project default --environment production",
   "特性开关行业标杆，流式边缘分发与企业合规审批完备，生态插件最丰富",
   "典型席位+Client-side MAU 双重刺客：MAU 超 10K 与团队扩席后月账单迅速破千刀",
   "https://launchdarkly.com/pricing/"),

  new PafCatalogSpec(
   "mixpanel-growth",
   "Mixpanel Growth (事件量阶梯计费对照)",
   PafTrackCommercial, PafKindCommercialAnalytics, "Commercial SaaS",
   false, false, "saas",
   MakePafPricing(PafKindCommercialAnalytics, "saas", 28m, 1m, 115m, 10m, 12m, 0m, 0m, 0, 0m, 0m, 0m),
   "",
   "mixpanel.track('Signup Completed', { plan: 'pro' })",
   "漏斗、留存与用户路径分析交互体验一流，1M 事件内免费，免运维开箱即用",
   "一旦事件量越过 1M 免费阈值并叠加会话回放，按事件量线性暴涨极易触发月账单刺客",
   "https://mixpanel.com/pricing/"),

  new PafCatalogSpec(
   "amplitude-growth",
   "Amplitude Plus/Growth (MTU与事件阶梯对照)",
   PafTrackCommercial, PafKindCommercialAnalytics, "Commercial SaaS",
   false, false, "saas",
   MakePafPricing(PafKindCommercialAnalytics, "saas", 61m, 1m, 135m, 5m, 15m, 0m, 0m, 5, 15m, 0m, 0m),
   "",
   "amplitude.track('Feature Used', { source: 'web' })",
   "企业级产品分析与实验套件，归因建模、行为分群与数据治理能力成熟",
   "Plus 升 Growth 存在明显阶梯跳档，事件量、回放与席位叠加后总包月成本位居前列",
   "https://amplitude.com/pricing"),

  new PafCatalogSpec(
   "fullstory-logrocket",
   "FullStory / LogRocket (会话回放刺客对照)",
   PafTrackCommercial, PafKindCommercialReplay, "Commercial SaaS",
   false, false, "saas",
   MakePafPricing(PafKindCommercialReplay, "saas", 399m, 0m, 0m, 10m, 38m, 0m, 0m, 5, 25m, 0m, 0m),
   "",
   "LogRocket.init('org/app-id'); LogRocket.identify(userId)",
   "像素级 DOM 会话回放、愤怒点击检测与前端网络/控制台日志联动排障利器",
   "典型会话回放刺客：按录制会话条数高价计费，全量采集 25K-100K 回放月费轻松破万",
   "https://www.fullstory.com/plans/"),

  new PafCatalogSpec(
   "statsig-pro",
   "Statsig Pro (A/B实验与事件超额对照)",
   PafTrackCommercial, PafKindCommercialFlags, "Commercial SaaS",
   false, false, "saas",
   MakePafPricing(PafKindCommercialFlags, "saas", 150m, 5m, 50m, 10m, 10m, 20m, 6m, 0, 0m, 0m, 0m),
   "",
   "await Statsig.initialize(serverKey); Statsig.checkGate(user, 'new_checkout')",
   "内置 CUPED 方差缩减与脉冲实验引擎，兼顾开关、事件埋点与产品分析",
   "免费档适合早期，进入 Pro 后按事件、回放与高并发开关检查叠加计费，中大型流量成本攀升",
   "https://www.statsig.com/pricing"),

  new PafCatalogSpec(
   "split-harness-fme",
   "Split.io / Harness FME (席位+MTK开关对照)",
   PafTrackCommercial, PafKindCommercialFlags, "Commercial SaaS",
   false, false, "saas",
   MakePafPricing(PafKindCommercialFlags, "saas", 330m, 0m, 0m, 0m, 0m, 10m, 15m, 5, 33m, 0m, 0m),
   "",
   "var treatment = splitClient.getTreatment(userKey, 'checkout_v2')",
   "强于发布护栏与异常指标自动回滚，与 Harness CI/CD 流水线深度集成",
   "高起购底费叠加按席位 ($33+) 与 MTK 流量包计价，团队增长期年费门槛较高",
   "https://www.harness.io/pricing")
 };

 internal static decimal ClampPafUsdCny(decimal rawRate) {
  if (rawRate <= 0m) return PafFallbackUsdCny;
  if (rawRate < PafMinUsdCny) return PafMinUsdCny;
  if (rawRate > PafMaxUsdCny) return PafMaxUsdCny;
  return PafRoundClean(rawRate, 4);
 }

 static decimal PafRoundClean(decimal value, int decimals) {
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

 static string PafCleanText(string raw, int maxLen) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  string s;
  try {
   s = pafControlCharRegex.Replace(raw, " ").Trim();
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

 static bool PafTryParseDecimal(object raw, out decimal value) {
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

 static string PafGetDictString(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return "";
  return Convert.ToString(obj, CultureInfo.InvariantCulture) ?? "";
 }

 internal static string PafSanitizeHttpsUrl(string rawUrl) {
  if (string.IsNullOrWhiteSpace(rawUrl)) return "";
  Uri parsed;
  if (Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out parsed) && IsSafeHttpsUri(parsed)) {
   return parsed.AbsoluteUri;
  }
  return "";
 }

 static string PafNormalizeIsoTimestamp(string raw) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  DateTimeOffset dt;
  if (DateTimeOffset.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt)) {
   return dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  }
  return PafCleanText(raw, 24);
 }

 static bool PafTryReadUsdCnyFromFxFile(string path, out decimal rate) {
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
    && PafTryParseDecimal(topObj, out parsed)
    && parsed >= PafMinUsdCny && parsed <= PafMaxUsdCny) {
    rate = PafRoundClean(parsed, 4);
    return true;
   }

   object curObj;
   if (root.TryGetValue("currencies", out curObj)) {
    var list = curObj as IList;
    if (list != null) {
     for (int i = 0; i < list.Count; i++) {
      var cur = list[i] as Dictionary<string, object>;
      if (cur == null) continue;
      if (!string.Equals(PafGetDictString(cur, "code").Trim(), "USD", StringComparison.OrdinalIgnoreCase)) continue;
      object cnyObj;
      if (cur.TryGetValue("cny_per_unit", out cnyObj) && PafTryParseDecimal(cnyObj, out parsed)
       && parsed >= PafMinUsdCny && parsed <= PafMaxUsdCny) {
       rate = PafRoundClean(parsed, 4);
       return true;
      }
      object upcObj;
      decimal upc;
      if (cur.TryGetValue("units_per_cny", out upcObj) && PafTryParseDecimal(upcObj, out upc) && upc > 0.05m) {
       decimal inv = 1m / upc;
       if (inv >= PafMinUsdCny && inv <= PafMaxUsdCny) {
        rate = PafRoundClean(inv, 4);
        return true;
       }
      }
     }
    }
   }
  } catch (Exception) { }
  return false;
 }

 static bool PafTryReadUsdCnyFromHead(string path, out decimal rate) {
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
    var m = pafUsdCnyHeadRegex.Match(head);
    decimal parsed;
    if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)
     && parsed >= PafMinUsdCny && parsed <= PafMaxUsdCny) {
     rate = PafRoundClean(parsed, 4);
     return true;
    }
   } catch (RegexMatchTimeoutException) { }
  } catch (Exception) { }
  return false;
 }

 // Cross-read chain: live-fx-payment.json -> live-sms-prices.json -> live-model-radar.json -> 6.6886 fallback
 internal static decimal ReadProductAnalyticsUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return PafFallbackUsdCny;
  decimal rate;
  if (PafTryReadUsdCnyFromFxFile(Path.Combine(cacheDir, "live-fx-payment.json"), out rate)) return rate;
  if (PafTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-sms-prices.json"), out rate)) return rate;
  if (PafTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-model-radar.json"), out rate)) return rate;
  return PafFallbackUsdCny;
 }

 internal static PafVpsBench ParseProductAnalyticsVpsBenchmarks(string vpsRaw, decimal usdCny) {
  decimal safeFx = ClampPafUsdCny(usdCny);
  var result = new PafVpsBench {
   Vps2C4GCnyMo = PafFallbackVps2C4GCnyMo,
   Vps2C4GLabel = "2C4G NVMe VPS 基准",
   Vps4C8GCnyMo = PafFallbackVps4C8GCnyMo,
   Vps4C8GLabel = "4C8G NVMe VPS 基准",
   Vps8C16GCnyMo = PafFallbackVps8C16GCnyMo,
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
    if (!row.TryGetValue("price_usd_month", out pObj) || !PafTryParseDecimal(pObj, out priceUsd) || priceUsd <= 0.2m) continue;
    if (!row.TryGetValue("vcpu", out cObj) || !PafTryParseDecimal(cObj, out vcpu) || vcpu < 2m) continue;
    if (!row.TryGetValue("ram_gb", out rObj) || !PafTryParseDecimal(rObj, out ramGb) || ramGb < 4m) continue;

    string stType = PafGetDictString(row, "storage_type").Trim().ToLowerInvariant();
    bool isNvme = string.Equals(stType, "nvme", StringComparison.Ordinal);

    string prov = PafCleanText(PafGetDictString(row, "provider"), 20);
    string plan = PafCleanText(PafGetDictString(row, "plan"), 24);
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
    result.Vps2C4GCnyMo = PafRoundClean(best2 * safeFx, 2);
    result.Vps2C4GLabel = PafCleanText(lbl2, 44);
   }
   if (best4 < decimal.MaxValue) {
    result.Vps4C8GCnyMo = PafRoundClean(best4 * safeFx, 2);
    result.Vps4C8GLabel = PafCleanText(lbl4, 44);
   }
   if (best8 < decimal.MaxValue) {
    result.Vps8C16GCnyMo = PafRoundClean(best8 * safeFx, 2);
    result.Vps8C16GLabel = PafCleanText(lbl8, 44);
   }
  } catch (Exception) { }

  return result;
 }

 static bool PafTryReadStorageUsd(Dictionary<string, object> row, out decimal usd) {
  usd = 0m;
  object sObj;
  decimal parsed;
  if (row == null || !row.TryGetValue("storage_usd_gb_mo", out sObj) || !PafTryParseDecimal(sObj, out parsed)) return false;
  if (parsed <= 0.0005m || parsed > 1.0m) return false;
  usd = parsed;
  return true;
 }

 // Reads Cloudflare R2 + Backblaze B2 zero-egress cold storage USD/GB-mo from live-cdn-storage.json (read-only).
 internal static PafStorageBench ParseProductAnalyticsStorageBenchmark(string cdnStorageRaw, decimal usdCny) {
  decimal safeFx = ClampPafUsdCny(usdCny);
  decimal r2Usd = PafFallbackR2UsdGbMo;
  decimal b2Usd = PafFallbackB2UsdGbMo;

  if (!string.IsNullOrWhiteSpace(cdnStorageRaw) && IsLikelyValidJson(cdnStorageRaw)) {
   try {
    var root = Codec().DeserializeObject(cdnStorageRaw) as Dictionary<string, object>;
    object itemsObj;
    if (root != null && root.TryGetValue("items", out itemsObj)) {
     var list = itemsObj as IList;
     if (list != null) {
      for (int i = 0; i < list.Count; i++) {
       var row = list[i] as Dictionary<string, object>;
       if (row == null) continue;
       string id = PafGetDictString(row, "id").Trim().ToLowerInvariant();
       decimal usd;
       if (string.Equals(id, "cloudflare-r2", StringComparison.Ordinal) && PafTryReadStorageUsd(row, out usd)) {
        r2Usd = usd;
       } else if (id.StartsWith("backblaze-b2", StringComparison.Ordinal) && PafTryReadStorageUsd(row, out usd)) {
        b2Usd = usd;
       }
      }
     }
    }
   } catch (Exception) { }
  }

  decimal r2Cny = PafRoundClean(r2Usd * safeFx, 4);
  decimal b2Cny = PafRoundClean(b2Usd * safeFx, 4);
  bool b2Cheaper = b2Cny <= r2Cny;
  return new PafStorageBench {
   R2UsdGbMo = PafRoundClean(r2Usd, 4),
   B2UsdGbMo = PafRoundClean(b2Usd, 4),
   R2CnyGbMo = r2Cny,
   B2CnyGbMo = b2Cny,
   BestCnyGbMo = b2Cheaper ? b2Cny : r2Cny,
   Label = b2Cheaper ? "Backblaze B2 零出站回放/事件冷存" : "Cloudflare R2 零出站回放/事件冷存"
  };
 }

 internal static decimal ComputePafArchiveGb(PafPricingParams p, int eventsM, int replaysK) {
  if (p == null) return 0m;
  int safeEvents = eventsM < 1 ? 1 : eventsM;
  int safeReplays = replaysK < 0 ? 0 : replaysK;
  return ((decimal)safeEvents * p.archive_gb_per_m_events) + ((decimal)safeReplays * p.archive_gb_per_k_replays);
 }

 // 4D monthly CNY cost: monthly events (M) x session replays (K) x flag eval MAU (K) x team seats.
 internal static decimal ComputeProductAnalyticsMonthlyCny(
  PafPricingParams p,
  int eventsM,
  int replaysK,
  int flagMauK,
  int seats,
  decimal fxUsdCny,
  decimal vps2c4gCnyMo,
  decimal vps4c8gCnyMo,
  decimal vps8c16gCnyMo,
  decimal storageGbCnyMo) {
  if (p == null) return 0m;

  decimal safeFx = ClampPafUsdCny(fxUsdCny);
  int safeEvents = eventsM < 1 ? 1 : eventsM;
  int safeReplays = replaysK < 0 ? 0 : replaysK;
  int safeFlagMau = flagMauK < 1 ? 1 : flagMauK;
  int safeSeats = seats < 1 ? 1 : seats;

  decimal safeVps2 = vps2c4gCnyMo > 0m ? vps2c4gCnyMo : PafFallbackVps2C4GCnyMo;
  decimal safeVps4 = vps4c8gCnyMo > 0m ? vps4c8gCnyMo : PafFallbackVps4C8GCnyMo;
  decimal safeVps8 = vps8c16gCnyMo > 0m ? vps8c16gCnyMo : PafFallbackVps8C16GCnyMo;
  decimal safeStorageCny = storageGbCnyMo > 0m ? storageGbCnyMo : PafRoundClean(PafFallbackB2UsdGbMo * PafFallbackUsdCny, 4);

  string kind = string.IsNullOrEmpty(p.kind) ? PafKindCommercialAnalytics : p.kind;

  if (kind.StartsWith("selfhost", StringComparison.Ordinal)) {
   int baseTier = string.Equals(p.vps_tier, "4c8g", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
   int loadBump;
   if (string.Equals(kind, PafKindSelfHostFlags, StringComparison.Ordinal)) {
    loadBump = (safeFlagMau >= 250 ? 1 : 0) + (safeEvents >= 200 ? 1 : 0);
   } else {
    loadBump = (safeEvents >= 50 ? 1 : 0)
     + (safeEvents >= 200 ? 1 : 0)
     + ((p.archive_gb_per_k_replays > 0m && safeReplays >= 100) ? 1 : 0);
   }
   int idx = baseTier + loadBump;
   if (idx > 2) idx = 2;
   int nodeCount = (string.Equals(kind, PafKindSelfHostAllInOne, StringComparison.Ordinal) && safeEvents >= 200 && safeReplays >= 100) ? 2 : 1;
   decimal hostCny = (idx == 0 ? safeVps2 : (idx == 1 ? safeVps4 : safeVps8)) * (decimal)nodeCount;
   decimal archiveGb = ComputePafArchiveGb(p, safeEvents, safeReplays);
   decimal archiveCny = archiveGb * safeStorageCny;
   return PafRoundClean(hostCny + archiveCny, 2);
  }

  decimal extraEvents = (decimal)safeEvents > p.included_events_m ? ((decimal)safeEvents - p.included_events_m) : 0m;
  decimal extraReplays = (decimal)safeReplays > p.included_replays_k ? ((decimal)safeReplays - p.included_replays_k) : 0m;
  decimal extraMau = (decimal)safeFlagMau > p.included_flag_mau_k ? ((decimal)safeFlagMau - p.included_flag_mau_k) : 0m;
  decimal extraSeats = safeSeats > p.included_seats ? (decimal)(safeSeats - p.included_seats) : 0m;

  decimal totalUsd = p.base_usd
   + (extraEvents * p.per_extra_event_m_usd)
   + (extraReplays * p.per_extra_replay_k_usd)
   + (extraMau * p.per_extra_mau_k_usd)
   + (extraSeats * p.per_extra_seat_usd);
  if (totalUsd < 0m) totalUsd = 0m;
  return PafRoundClean(totalUsd * safeFx, 2);
 }

 internal static bool PafIsRollingTag(string tag) {
  if (string.IsNullOrWhiteSpace(tag)) return true;
  try {
   return pafRollingTagRegex.IsMatch(tag.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 internal static bool PafIsPrereleaseTag(string value) {
  if (string.IsNullOrWhiteSpace(value)) return false;
  string cleaned = value.Trim();
  try {
   cleaned = pafReleasedSuffixRegex.Replace(cleaned, "");
  } catch (RegexMatchTimeoutException) { }
  if (PafIsRollingTag(cleaned)) return true;
  try {
   return pafPrereleaseTagRegex.IsMatch(cleaned);
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static string PafExtractRawTag(string releaseUrl, string entryId) {
  if (!string.IsNullOrEmpty(releaseUrl)) {
   try {
    var m = pafReleaseTagUrlRegex.Match(releaseUrl);
    if (m.Success) {
     string rawTag = m.Groups[1].Value;
     try { rawTag = Uri.UnescapeDataString(rawTag); } catch (Exception) { }
     return PafCleanText(rawTag.Trim('/'), 64);
    }
   } catch (RegexMatchTimeoutException) { }
  }
  if (!string.IsNullOrEmpty(entryId)) {
   try {
    var m = pafAtomIdTagRegex.Match(entryId);
    if (m.Success) {
     string rawTag = m.Groups[1].Value;
     try { rawTag = Uri.UnescapeDataString(rawTag); } catch (Exception) { }
     return PafCleanText(rawTag.Trim('/'), 64);
    }
   } catch (RegexMatchTimeoutException) { }
  }
  return "";
 }

 // Cleanly normalizes both plain semver tags (v3.5.1) and scoped monorepo tags (hog/v1.2.1, desktop-v0.61.1226, @posthog/agent@2.4.374).
 internal static string PafNormalizeReleaseTag(string rawTag) {
  string cleaned = PafCleanText(rawTag, 56);
  if (string.IsNullOrEmpty(cleaned)) return "";
  try {
   cleaned = pafReleasedSuffixRegex.Replace(cleaned, "");
  } catch (RegexMatchTimeoutException) { }

  try {
   var pure = pafPureSemverRegex.Match(cleaned);
   if (pure.Success) {
    return "v" + pure.Groups[1].Value;
   }
  } catch (RegexMatchTimeoutException) { }

  try {
   var scoped = pafScopedMonorepoRegex.Match(cleaned);
   if (scoped.Success) {
    string scope = scoped.Groups[1].Value.Trim().ToLowerInvariant();
    string ver = scoped.Groups[2].Value.Trim();
    if (string.Equals(scope, "v", StringComparison.Ordinal)
     || string.Equals(scope, "release", StringComparison.Ordinal)
     || string.Equals(scope, "ver", StringComparison.Ordinal)
     || string.Equals(scope, "version", StringComparison.Ordinal)) {
     return "v" + ver;
    }
    return PafCleanText(scope + "/v" + ver, 36);
   }
  } catch (RegexMatchTimeoutException) { }

  try {
   var fb = pafSemverFallbackRegex.Match(cleaned);
   if (fb.Success) {
    return "v" + fb.Groups[1].Value;
   }
  } catch (RegexMatchTimeoutException) { }

  return PafCleanText(cleaned, 36);
 }

 static string PafExtractReleaseVersion(string releaseUrl, string entryId, string entryTitle) {
  string rawTag = PafExtractRawTag(releaseUrl, entryId);
  if (!string.IsNullOrEmpty(rawTag)) {
   string norm = PafNormalizeReleaseTag(rawTag);
   if (!string.IsNullOrEmpty(norm)) return norm;
  }
  return PafNormalizeReleaseTag(entryTitle);
 }

 // Streaming Atom parser: DTD prohibited, resolver null, <content> skipped, prerelease/rolling skipped, scoped monorepo clean, 8-entry early-stop.
 // Throws XmlException on malformed or DTD-bearing input so callers can treat the source as failed.
 internal static PafAtomReleaseInfo ParseProductAnalyticsReleaseAtom(string xmlRaw, string fallbackRepo) {
  var result = new PafAtomReleaseInfo { Ok = false, Version = "", ReleasedAt = "", ReleaseUrl = "" };
  if (string.IsNullOrWhiteSpace(xmlRaw)) return result;

  try {
   var settings = new XmlReaderSettings {
    DtdProcessing = DtdProcessing.Prohibit,
    XmlResolver = null,
    MaxCharactersInDocument = 4000000,
    IgnoreComments = true,
    IgnoreWhitespace = true
   };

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

      string safeLink = PafSanitizeHttpsUrl(linkHref);
      if (string.IsNullOrEmpty(safeLink) && !string.IsNullOrEmpty(fallbackRepo)) {
       safeLink = PafSanitizeHttpsUrl("https://github.com/" + fallbackRepo + "/releases");
      }
      string rawTag = PafExtractRawTag(safeLink, entryId);
      string version = PafExtractReleaseVersion(safeLink, entryId, title);
      string normDate = PafNormalizeIsoTimestamp(updated);

      if (!string.IsNullOrEmpty(version)) {
       bool isRolling = PafIsRollingTag(version)
        || (!string.IsNullOrEmpty(rawTag) && PafIsRollingTag(rawTag))
        || (!string.IsNullOrEmpty(title) && PafIsRollingTag(title));
       bool isPrerelease = PafIsPrereleaseTag(version)
        || PafIsPrereleaseTag(rawTag)
        || PafIsPrereleaseTag(title);
       if (!isRolling && !isPrerelease) {
        return new PafAtomReleaseInfo {
         Ok = true,
         Version = version,
         ReleasedAt = normDate,
         ReleaseUrl = safeLink
        };
       }
      }

      if (entriesSeen >= PafMaxAtomEntries) break;
     }
    }
   }
  } catch (XmlException) {
   throw;
  } catch (Exception) { }

  return result;
 }

 internal static bool IsValidRecentProductAnalyticsSnapshot(string existingRaw, DateTime utcNow) {
  if (string.IsNullOrWhiteSpace(existingRaw) || !IsLikelyValidJson(existingRaw)) return false;
  try {
   var root = Codec().DeserializeObject(existingRaw) as Dictionary<string, object>;
   if (root == null) return false;
   object itemsObj;
   if (!root.TryGetValue("items", out itemsObj)) return false;
   var list = itemsObj as IList;
   if (list == null || list.Count < 20) return false;
   string upd = PafGetDictString(root, "updated_at");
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

 static PafPriorCache ParseExistingProductAnalytics(string existingRaw) {
  var prior = new PafPriorCache {
   Sources = new Dictionary<string, PafAtomReleaseInfo>(8, StringComparer.OrdinalIgnoreCase),
   Items = new Dictionary<string, PafPriorItem>(24, StringComparer.OrdinalIgnoreCase)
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
      "posthog_atom", "umami_atom", "plausible_atom", "growthbook_atom", "unleash_atom"
     };
     for (int i = 0; i < keys.Length; i++) {
      object sVal;
      if (!srcDict.TryGetValue(keys[i], out sVal)) continue;
      var sd = sVal as Dictionary<string, object>;
      if (sd == null) continue;
      string ver = PafCleanText(PafGetDictString(sd, "version"), 36);
      string relAt = PafNormalizeIsoTimestamp(PafGetDictString(sd, "released_at"));
      string sUrl = PafSanitizeHttpsUrl(PafGetDictString(sd, "url"));
      if (!string.IsNullOrEmpty(ver)) {
       prior.Sources[keys[i]] = new PafAtomReleaseInfo {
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
      string id = PafCleanText(PafGetDictString(row, "id"), 48);
      if (string.IsNullOrEmpty(id)) continue;
      prior.Items[id] = new PafPriorItem {
       LatestVersion = PafCleanText(PafGetDictString(row, "latest_version"), 36),
       ReleasedAt = PafNormalizeIsoTimestamp(PafGetDictString(row, "released_at"))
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

 static PafSourceStatus BuildPafSourceStatus(
  string key,
  string labelPrefix,
  string defaultUrl,
  Dictionary<string, PafAtomReleaseInfo> liveAtoms,
  PafPriorCache prior) {
  PafAtomReleaseInfo live = null;
  if (liveAtoms != null) liveAtoms.TryGetValue(key, out live);
  bool ok = live != null && live.Ok && !string.IsNullOrEmpty(live.Version);

  PafAtomReleaseInfo prev = null;
  if (prior != null && prior.Sources != null) prior.Sources.TryGetValue(key, out prev);

  string ver = ok ? PafCleanText(live.Version, 36) : (prev != null ? PafCleanText(prev.Version, 36) : "");
  string relAt = ok ? PafNormalizeIsoTimestamp(live.ReleasedAt) : (prev != null ? PafNormalizeIsoTimestamp(prev.ReleasedAt) : "");
  string sUrl = ok ? PafSanitizeHttpsUrl(live.ReleaseUrl) : (prev != null ? PafSanitizeHttpsUrl(prev.ReleaseUrl) : "");
  if (string.IsNullOrEmpty(sUrl)) sUrl = defaultUrl;

  string detail = ok
   ? (labelPrefix + " " + ver)
   : (!string.IsNullOrEmpty(ver) ? ("Cached " + ver) : "");

  return new PafSourceStatus {
   ok = ok,
   detail = PafCleanText(detail, 48),
   version = ver,
   released_at = relAt,
   count = ok ? 1 : 0,
   url = sUrl
  };
 }

 static bool PafResolveAtomVersion(
  string sourceKey,
  Dictionary<string, PafAtomReleaseInfo> liveAtoms,
  PafPriorCache prior,
  out string version,
  out string releasedAt) {
  version = "";
  releasedAt = "";
  if (string.IsNullOrEmpty(sourceKey)) return false;

  PafAtomReleaseInfo liveRel = null;
  if (liveAtoms != null) liveAtoms.TryGetValue(sourceKey, out liveRel);
  if (liveRel != null && liveRel.Ok && !string.IsNullOrEmpty(liveRel.Version)) {
   version = PafCleanText(liveRel.Version, 36);
   releasedAt = PafNormalizeIsoTimestamp(liveRel.ReleasedAt);
   return true;
  }

  PafAtomReleaseInfo prevSrc = null;
  if (prior != null && prior.Sources != null && prior.Sources.TryGetValue(sourceKey, out prevSrc) && !string.IsNullOrEmpty(prevSrc.Version)) {
   version = PafCleanText(prevSrc.Version, 36);
   releasedAt = PafNormalizeIsoTimestamp(prevSrc.ReleasedAt);
  }
  return false;
 }

 internal static string BuildProductAnalyticsAltRadarJson(
  Dictionary<string, PafAtomReleaseInfo> liveAtoms,
  string vpsPricesRaw,
  string cdnStorageRaw,
  string existingCacheRaw,
  decimal usdCny) {
  var prior = ParseExistingProductAnalytics(existingCacheRaw);
  decimal safeFx = ClampPafUsdCny(usdCny);

  var srcPostHog = BuildPafSourceStatus("posthog_atom", "PostHog", "https://github.com/PostHog/posthog/releases", liveAtoms, prior);
  var srcUmami = BuildPafSourceStatus("umami_atom", "Umami", "https://github.com/umami-software/umami/releases", liveAtoms, prior);
  var srcPlausible = BuildPafSourceStatus("plausible_atom", "Plausible", "https://github.com/plausible/analytics/releases", liveAtoms, prior);
  var srcGrowthBook = BuildPafSourceStatus("growthbook_atom", "GrowthBook", "https://github.com/growthbook/growthbook/releases", liveAtoms, prior);
  var srcUnleash = BuildPafSourceStatus("unleash_atom", "Unleash", "https://github.com/Unleash/unleash/releases", liveAtoms, prior);

  int liveFeedsOk = (srcPostHog.ok ? 1 : 0)
   + (srcUmami.ok ? 1 : 0)
   + (srcPlausible.ok ? 1 : 0)
   + (srcGrowthBook.ok ? 1 : 0)
   + (srcUnleash.ok ? 1 : 0);

  // All-5 source failure guard: return null so caller preserves prior cache untouched
  if (liveFeedsOk == 0) {
   return null;
  }

  var vpsBench = ParseProductAnalyticsVpsBenchmarks(vpsPricesRaw, safeFx);
  var storageBench = ParseProductAnalyticsStorageBenchmark(cdnStorageRaw, safeFx);

  var baseCosts = new decimal[pafCatalog.Length];
  decimal assassinPeakCny = 0m;
  string assassinPeakLabel = "";
  decimal bestSelfhostCny = decimal.MaxValue;

  for (int i = 0; i < pafCatalog.Length; i++) {
   var spec = pafCatalog[i];
   decimal cny = ComputeProductAnalyticsMonthlyCny(
    spec.Pricing,
    PafBaselineEventsM, PafBaselineReplaysK, PafBaselineFlagMauK, PafBaselineSeats,
    safeFx, vpsBench.Vps2C4GCnyMo, vpsBench.Vps4C8GCnyMo, vpsBench.Vps8C16GCnyMo, storageBench.BestCnyGbMo);
   baseCosts[i] = cny;
   if (!spec.SelfhostCapable && cny > assassinPeakCny) {
    assassinPeakCny = cny;
    assassinPeakLabel = spec.Name;
   }
   if (spec.SelfhostCapable && cny < bestSelfhostCny) {
    bestSelfhostCny = cny;
   }
  }
  if (bestSelfhostCny == decimal.MaxValue) bestSelfhostCny = vpsBench.Vps2C4GCnyMo;

  var items = new List<PafCatalogItem>(pafCatalog.Length);
  int analyticsCnt = 0;
  int flagsCnt = 0;
  int commercialCnt = 0;
  int selfhostCnt = 0;
  int zeroTaxCnt = 0;
  decimal maxSavedCny = 0m;

  for (int i = 0; i < pafCatalog.Length; i++) {
   var spec = pafCatalog[i];
   string safeUrl = PafSanitizeHttpsUrl(spec.Url);
   if (string.IsNullOrEmpty(safeUrl)) continue;

   PafPriorItem priorItem = null;
   prior.Items.TryGetValue(spec.Id, out priorItem);

   string latestVer = "";
   string releasedAt = "";

   if (!string.IsNullOrEmpty(spec.SourceKey)) {
    string v1, d1;
    PafResolveAtomVersion(spec.SourceKey, liveAtoms, prior, out v1, out d1);
    if (!string.IsNullOrEmpty(v1)) {
     latestVer = v1;
     releasedAt = d1;
    } else if (priorItem != null && !string.IsNullOrEmpty(priorItem.LatestVersion)) {
     latestVer = PafCleanText(priorItem.LatestVersion, 36);
     releasedAt = PafNormalizeIsoTimestamp(priorItem.ReleasedAt);
    }
   }

   decimal estCny = baseCosts[i];
   decimal savedCny = PafRoundClean(assassinPeakCny - estCny, 2);
   if (savedCny < 0m) savedCny = 0m;

   if (string.Equals(spec.Track, PafTrackAnalytics, StringComparison.Ordinal)) analyticsCnt++;
   else if (string.Equals(spec.Track, PafTrackFlags, StringComparison.Ordinal)) flagsCnt++;
   else if (string.Equals(spec.Track, PafTrackCommercial, StringComparison.Ordinal)) commercialCnt++;

   if (spec.SelfhostCapable) selfhostCnt++;
   if (spec.ZeroMauFlagTax) zeroTaxCnt++;
   if (savedCny > maxSavedCny) maxSavedCny = savedCny;

   items.Add(new PafCatalogItem {
    id = spec.Id,
    name = spec.Name,
    track = spec.Track,
    kind = spec.Kind,
    selfhost_capable = spec.SelfhostCapable,
    zero_mau_flag_tax = spec.ZeroMauFlagTax,
    latest_version = latestVer,
    released_at = releasedAt,
    pricing_params = spec.Pricing,
    vps_tier = PafCleanText(spec.VpsTier, 10),
    est_cny_baseline = estCny,
    vs_assassin_saved_cny = savedCny,
    quick_cmd = PafCleanText(spec.QuickCmd, 118),
    license = PafCleanText(spec.License, 26),
    url = safeUrl,
    summary = PafCleanText(spec.Summary, 60),
    pitfall_note = PafCleanText(spec.PitfallNote, 60)
   });
  }

  string nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  var payload = new PafRadarPayload {
   updated_at = nowIso,
   usd_cny = safeFx,
   sources = new PafSources {
    posthog_atom = srcPostHog,
    umami_atom = srcUmami,
    plausible_atom = srcPlausible,
    growthbook_atom = srcGrowthBook,
    unleash_atom = srcUnleash
   },
   benchmarks = new PafBenchmarks {
    vps_2c4g_monthly_cny = vpsBench.Vps2C4GCnyMo,
    vps_2c4g_label = vpsBench.Vps2C4GLabel,
    vps_4c8g_monthly_cny = vpsBench.Vps4C8GCnyMo,
    vps_4c8g_label = vpsBench.Vps4C8GLabel,
    vps_8c16g_monthly_cny = vpsBench.Vps8C16GCnyMo,
    vps_8c16g_label = vpsBench.Vps8C16GLabel,
    r2_storage_gb_monthly_cny = storageBench.R2CnyGbMo,
    b2_storage_gb_monthly_cny = storageBench.B2CnyGbMo,
    storage_gb_monthly_cny = storageBench.BestCnyGbMo,
    storage_label = storageBench.Label,
    assassin_peak_baseline_cny = PafRoundClean(assassinPeakCny, 2),
    assassin_peak_label = PafCleanText(assassinPeakLabel, 44),
    best_selfhost_baseline_cny = PafRoundClean(bestSelfhostCny, 2),
    max_saved_baseline_cny = PafRoundClean(maxSavedCny, 2)
   },
   baseline = new PafBaseline {
    events_m = PafBaselineEventsM,
    replays_k = PafBaselineReplaysK,
    flag_mau_k = PafBaselineFlagMauK,
    seats = PafBaselineSeats,
    events_m_options = new int[] { 1, 10, 50, 200 },
    replays_k_options = new int[] { 0, 25, 100 },
    flag_mau_k_options = new int[] { 10, 50, 250 },
    seats_options = new int[] { 3, 10, 30 },
    basis_note = "基准：10M 月事件 / 25K 会话回放 / 50K 开关评估 MAU / 10 席位；自建=NVMe VPS+R2/B2冷存，商业档按公开阶梯标价估算"
   },
   summary = new PafSummary {
    total = items.Count,
    analytics_count = analyticsCnt,
    flags_count = flagsCnt,
    commercial_count = commercialCnt,
    selfhost_count = selfhostCnt,
    zero_mau_flag_tax_count = zeroTaxCnt,
    live_feeds_ok = liveFeedsOk,
    live_feeds_total = 5,
    max_saved_cny_baseline = PafRoundClean(maxSavedCny, 2)
   },
   items = items
  };

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  // Progressive trimmer to hard-cap UTF-8 no BOM output <= 26,624 bytes
  if (utf8NoBom.GetByteCount(serialized) > PafMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = PafCleanText(payload.items[i].pitfall_note, 40);
    payload.items[i].summary = PafCleanText(payload.items[i].summary, 44);
    payload.items[i].quick_cmd = PafCleanText(payload.items[i].quick_cmd, 78);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > PafMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = PafCleanText(payload.items[i].pitfall_note, 24);
    payload.items[i].summary = PafCleanText(payload.items[i].summary, 28);
    payload.items[i].quick_cmd = PafCleanText(payload.items[i].quick_cmd, 54);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > PafMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = "";
    payload.items[i].summary = PafCleanText(payload.items[i].summary, 16);
    payload.items[i].quick_cmd = PafCleanText(payload.items[i].quick_cmd, 40);
   }
   payload.baseline.basis_note = "";
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > PafMaxPayloadBytes) {
   return null;
  }

  return serialized;
 }

 static async Task<string> ReadPafBoundedStringAsync(HttpResponseMessage resp, int maxBytes, CancellationToken ct) {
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

 static async Task<string> FetchPafAtomAsync(HttpClient primary, HttpClient fallback, string url) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(PafSourceTimeoutSeconds))) {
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
        attemptCts.CancelAfter(TimeSpan.FromSeconds(PafPrimaryAttemptSeconds));
       }
       using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, "application/atom+xml,application/xml,text/xml;q=0.9,*/*;q=0.8", attemptCts.Token)) {
        if (!resp.IsSuccessStatusCode) {
         if (hasFallback) continue;
         return null;
        }
        return await ReadPafBoundedStringAsync(resp, PafMaxResponseBytes, attemptCts.Token);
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

 static string ReadPafOptionalFile(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   string content = ReadTextReadOnlyShared(path);
   return IsLikelyValidJson(content) ? content : null;
  } catch (Exception) {
   return null;
  }
 }

 internal static async Task<string> BuildProductAnalyticsAltRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  string vpsRaw = null;
  string cdnRaw = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = ReadPafOptionalFile(Path.Combine(cacheDir, "live-product-analytics-alt.json"));
   vpsRaw = ReadPafOptionalFile(Path.Combine(cacheDir, "live-vps-prices.json"));
   cdnRaw = ReadPafOptionalFile(Path.Combine(cacheDir, "live-cdn-storage.json"));
  }
  decimal usdCny = ReadProductAnalyticsUsdCny(cacheDir);

  var liveAtoms = new Dictionary<string, PafAtomReleaseInfo>(8, StringComparer.OrdinalIgnoreCase);
  var atomSync = new object();

  var endpoints = new Tuple<string, string, string>[] {
   Tuple.Create("posthog_atom", PafPostHogAtomUrl, "PostHog/posthog"),
   Tuple.Create("umami_atom", PafUmamiAtomUrl, "umami-software/umami"),
   Tuple.Create("plausible_atom", PafPlausibleAtomUrl, "plausible/analytics"),
   Tuple.Create("growthbook_atom", PafGrowthBookAtomUrl, "growthbook/growthbook"),
   Tuple.Create("unleash_atom", PafUnleashAtomUrl, "Unleash/unleash")
  };

  using (var gate = new SemaphoreSlim(PafConcurrency, PafConcurrency)) {
   var tasks = new List<Task>(endpoints.Length);
   for (int i = 0; i < endpoints.Length; i++) {
    var ep = endpoints[i];
    tasks.Add(RunThrottledAsync(gate, async () => {
     string xmlRaw = await FetchPafAtomAsync(primary, fallback, ep.Item2);
     if (!string.IsNullOrWhiteSpace(xmlRaw)) {
      try {
       var parsed = await Task.Run(() => ParseProductAnalyticsReleaseAtom(xmlRaw, ep.Item3));
       lock (atomSync) {
        liveAtoms[ep.Item1] = parsed;
       }
      } catch (XmlException) { }
     }
    }));
   }
   await Task.WhenAll(tasks);
  }

  return await Task.Run(() => BuildProductAnalyticsAltRadarJson(liveAtoms, vpsRaw, cdnRaw, existingRaw, usdCny));
 }

 internal static void SaveProductAnalyticsAltCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid product-analytics-alt radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > PafMaxPayloadBytes) {
   throw new InvalidDataException("Product Analytics & Feature Flag Alt cache exceeds 26624 byte limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  Directory.CreateDirectory(cacheDir);
  string livePath = Path.Combine(cacheDir, "live-product-analytics-alt.json");
  WriteAtomicUtf8NoBomWithRetry(livePath, payload);
 }

 internal async Task SyncProductAnalyticsAltRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-product-analytics-alt.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, ProductAnalyticsAltTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["product-analytics-alt.jsonState"] = "ok";
    data["product-analytics-alt.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
   }
   return;
  }

  try {
   string payload = await BuildProductAnalyticsAltRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > PafMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["product-analytics-alt.jsonState"] = "error"; }
    }
    return;
   }
   lock (productAnalyticsAltSync) {
    SaveLiveCache("product-analytics-alt.json", payload);
   }
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["product-analytics-alt.jsonState"] = "error"; }
   }
  }
 }
}
