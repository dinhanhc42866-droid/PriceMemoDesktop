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
 // Full-Text Search, High-Compression Logs & APM Self-Host Alt Radar (51st Engine · V21.5)
 // ============================================================================

 internal static readonly TimeSpan SearchLogAltTtl = TimeSpan.FromMinutes(360);

 const int SlaMaxPayloadBytes = 26624;
 const int SlaConcurrency = 4;
 const int SlaSourceTimeoutSeconds = 12;
 const int SlaPrimaryAttemptSeconds = 7;
 const int SlaMaxResponseBytes = 4 * 1024 * 1024;
 const int SlaMaxAtomEntries = 6;

 const decimal SlaFallbackUsdCny = 6.6886m;
 const decimal SlaMinUsdCny = 6.0m;
 const decimal SlaMaxUsdCny = 8.5m;

 const decimal SlaFallbackVps2C4GCnyMo = 27.69m;
 const decimal SlaFallbackVps4C8GCnyMo = 52.44m;
 const decimal SlaFallbackVps8C16GCnyMo = 118.19m;
 const decimal SlaFallbackBackupCnyGbMo = 0.0401m;
 const decimal SlaFallbackBackupUsdGbMo = 0.006m;

 // Baseline workload: 500 GB/mo ingest * 10M docs (20M queries) * 30d retention * log_apm workload
 const int SlaBaselineIngestGb = 500;
 const int SlaBaselineDocsM = 10;
 const int SlaBaselineRetainDays = 30;
 const string SlaBaselineWorkload = "log_apm";

 const string SlaTrackFulltext = "fulltext_search";
 const string SlaTrackLogAnalytics = "log_analytics";
 const string SlaTrackApmMetrics = "apm_metrics";

 const string SlaKindSelfHost = "selfhost_nvme";
 const string SlaKindSearchSaas = "search_saas";
 const string SlaKindLogSaas = "log_saas";
 const string SlaKindApmSaas = "apm_saas";

 const string SlaMeilisearchAtomUrl = "https://github.com/meilisearch/meilisearch/releases.atom";
 const string SlaTypesenseAtomUrl = "https://github.com/typesense/typesense/releases.atom";
 const string SlaClickHouseAtomUrl = "https://github.com/ClickHouse/ClickHouse/releases.atom";
 const string SlaOpenObserveAtomUrl = "https://github.com/openobserve/openobserve/releases.atom";
 const string SlaVictoriaMetricsAtomUrl = "https://github.com/VictoriaMetrics/VictoriaMetrics/releases.atom";

 readonly object searchLogAltSync = new object();

 static readonly TimeSpan slaRegexTimeout = TimeSpan.FromMilliseconds(500);

 static readonly Regex slaUsdCnyHeadRegex = new Regex(
  @"""(?:usd_cny|fx_usd_cny)""\s*:\s*([0-9]+(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  slaRegexTimeout);

 static readonly Regex slaReleaseTagUrlRegex = new Regex(
  @"/releases/tag/([^?#]+)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  slaRegexTimeout);

 static readonly Regex slaAtomIdTagRegex = new Regex(
  @"Repository/\d+/(.+)$",
  RegexOptions.Compiled,
  slaRegexTimeout);

 static readonly Regex slaReleasedSuffixRegex = new Regex(
  @"[-_\s](?:released|release)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  slaRegexTimeout);

 static readonly Regex slaRollingTagRegex = new Regex(
  @"^(?:nightly|canary|alpha|beta|rc|preview|dev|pre|snapshot|edge|experimental|insiders|latest|main|master|continuous)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  slaRegexTimeout);

 static readonly Regex slaPrereleaseTagRegex = new Regex(
  @"(?:(?:^|[-._])(?:nightly|canary|alpha|beta|rc|preview|dev|pre|snapshot|edge|experimental|insiders)(?:[-._]?\d*)?(?:$|[-._])|(?:^|[._-])(?:a|b|rc)[._-]?\d+$)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  slaRegexTimeout);

 // Sub-package, prototype, or vendor fork tags like archive/..., pmm-6401-v1.159.0, prototype-v1.60.0-profiles.2
 static readonly Regex slaSecondaryTagRegex = new Regex(
  @"^(?:[a-z0-9._-]+/|pmm-\d+-|prototype-)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  slaRegexTimeout);

 // Supports 2, 3, or 4 numeric segments (e.g. v30.2, v1.60.2, v26.12.7.8-stable, v26.8.76.5-lts)
 static readonly Regex slaSemverExtractRegex = new Regex(
  @"(?:^|[/@_ -]|v)(\d+\.\d+(?:\.\d+){0,2}(?:-[0-9A-Za-z.-]+)?)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  slaRegexTimeout);

 static readonly Regex slaControlCharRegex = new Regex(
  @"[\r\n\t\x00-\x1F\x7F]+",
  RegexOptions.Compiled,
  slaRegexTimeout);

 public sealed class SlaSourceStatus {
  public bool ok { get; set; }
  public string detail { get; set; }
  public string version { get; set; }
  public string released_at { get; set; }
  public int count { get; set; }
  public string url { get; set; }
 }

 public sealed class SlaSources {
  public SlaSourceStatus meilisearch_atom { get; set; }
  public SlaSourceStatus typesense_atom { get; set; }
  public SlaSourceStatus clickhouse_atom { get; set; }
  public SlaSourceStatus openobserve_atom { get; set; }
  public SlaSourceStatus victoriametrics_atom { get; set; }
 }

 public sealed class SlaBenchmarks {
  public decimal vps_2c4g_monthly_cny { get; set; }
  public string vps_2c4g_label { get; set; }
  public decimal vps_4c8g_monthly_cny { get; set; }
  public string vps_4c8g_label { get; set; }
  public decimal vps_8c16g_monthly_cny { get; set; }
  public string vps_8c16g_label { get; set; }
  public decimal backup_gb_monthly_cny { get; set; }
  public decimal backup_gb_monthly_usd { get; set; }
  public string backup_storage_label { get; set; }
  public int baseline_ingest_gb { get; set; }
  public int baseline_docs_m { get; set; }
  public int baseline_retain_days { get; set; }
  public string baseline_workload { get; set; }
  public decimal assassin_peak_baseline_cny { get; set; }
  public string assassin_peak_label { get; set; }
  public decimal best_selfhost_baseline_cny { get; set; }
  public decimal max_saved_baseline_cny { get; set; }
  public string basis_note { get; set; }
 }

 public sealed class SlaSummary {
  public int total { get; set; }
  public int fulltext_count { get; set; }
  public int log_count { get; set; }
  public int apm_count { get; set; }
  public int selfhost_count { get; set; }
  public int zero_ingest_tax_count { get; set; }
  public int live_feeds_ok { get; set; }
  public int live_feeds_total { get; set; }
  public decimal max_saved_cny_baseline { get; set; }
 }

 public sealed class SlaPricingParams {
  public string kind { get; set; }
  public string vps_tier { get; set; }
  public decimal compression_ratio { get; set; }
  public decimal base_usd { get; set; }
  public decimal per_gb_ingest_usd { get; set; }
  public decimal per_m_events_retain_usd { get; set; }
  public decimal per_m_queries_usd { get; set; }
  public decimal per_m_docs_usd { get; set; }
  public decimal per_host_or_seat_usd { get; set; }
  public bool zero_ingest_tax { get; set; }
  public bool selfhost_capable { get; set; }
 }

 public sealed class SlaCatalogItem {
  public string id { get; set; }
  public string name { get; set; }
  public string track { get; set; }
  public string billing_model { get; set; }
  public string license { get; set; }
  public string free_tier { get; set; }
  public bool selfhost_capable { get; set; }
  public bool zero_ingest_tax { get; set; }
  public bool is_assassin_ref { get; set; }
  public string vps_tier { get; set; }
  public string source_key { get; set; }
  public decimal est_cny_baseline { get; set; }
  public decimal vs_assassin_saved_cny { get; set; }
  public SlaPricingParams pricing_params { get; set; }
  public string latest_version { get; set; }
  public string released_at { get; set; }
  public bool source_matched { get; set; }
  public string quick_cmd { get; set; }
  public string pitfall_note { get; set; }
  public string url { get; set; }
 }

 public sealed class SlaRadarPayload {
  public string updated_at { get; set; }
  public decimal fx_usd_cny { get; set; }
  public SlaSources sources { get; set; }
  public SlaBenchmarks benchmarks { get; set; }
  public SlaSummary summary { get; set; }
  public List<SlaCatalogItem> items { get; set; }
 }

 internal sealed class SlaAtomReleaseInfo {
  public bool Ok;
  public string Version;
  public string ReleasedAt;
  public string ReleaseUrl;
 }

 sealed class SlaPriorItem {
  public string LatestVersion;
  public string ReleasedAt;
 }

 sealed class SlaPriorCache {
  public Dictionary<string, SlaAtomReleaseInfo> Sources;
  public Dictionary<string, SlaPriorItem> Items;
 }

 internal sealed class SlaVpsBench {
  public decimal Vps2C4GCnyMo;
  public string Vps2C4GLabel;
  public decimal Vps4C8GCnyMo;
  public string Vps4C8GLabel;
  public decimal Vps8C16GCnyMo;
  public string Vps8C16GLabel;
 }

 internal sealed class SlaBackupBench {
  public decimal UsdGbMo;
  public decimal CnyGbMo;
  public string Label;
 }

 sealed class SlaCatalogSpec {
  public string Id;
  public string Name;
  public string Track;
  public string BillingModel;
  public string License;
  public string FreeTier;
  public bool SelfhostCapable;
  public bool ZeroIngestTax;
  public bool IsAssassinRef;
  public string VpsTier;
  public SlaPricingParams Pricing;
  public string SourceKey;
  public string QuickCmd;
  public string PitfallNote;
  public string Url;

  public SlaCatalogSpec(
   string id,
   string name,
   string track,
   string billingModel,
   string license,
   string freeTier,
   bool selfhostCapable,
   bool zeroIngestTax,
   bool isAssassinRef,
   string vpsTier,
   SlaPricingParams pricing,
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
   ZeroIngestTax = zeroIngestTax;
   IsAssassinRef = isAssassinRef;
   VpsTier = vpsTier;
   Pricing = pricing;
   SourceKey = sourceKey;
   QuickCmd = quickCmd;
   PitfallNote = pitfallNote;
   Url = url;
  }
 }

 static SlaPricingParams MakeSlaPricing(
  string kind,
  string vpsTier,
  decimal compressionRatio,
  decimal baseUsd,
  decimal perGbIngestUsd,
  decimal perMEventsRetainUsd,
  decimal perMQueriesUsd,
  decimal perMDocsUsd,
  decimal perHostOrSeatUsd,
  bool zeroIngestTax,
  bool selfhostCapable) {
  return new SlaPricingParams {
   kind = kind,
   vps_tier = vpsTier,
   compression_ratio = SlaRoundClean(compressionRatio, 2),
   base_usd = SlaRoundClean(baseUsd, 2),
   per_gb_ingest_usd = SlaRoundClean(perGbIngestUsd, 3),
   per_m_events_retain_usd = SlaRoundClean(perMEventsRetainUsd, 3),
   per_m_queries_usd = SlaRoundClean(perMQueriesUsd, 2),
   per_m_docs_usd = SlaRoundClean(perMDocsUsd, 2),
   per_host_or_seat_usd = SlaRoundClean(perHostOrSeatUsd, 2),
   zero_ingest_tax = zeroIngestTax,
   selfhost_capable = selfhostCapable
  };
 }

 static readonly SlaCatalogSpec[] slaCatalog = {
  // ===== 1. fulltext_search (7 items: 开源站内全文与混合检索引擎平替) =====
  new SlaCatalogSpec(
   "meilisearch-selfhost",
   "Meilisearch OSS (毫秒级容错+混合搜索)",
   SlaTrackFulltext,
   "MIT 开源 $0 · 2C4G/4C8G NVMe 自建零查询税",
   "MIT",
   "开箱即用拼写容错/前缀/语义混合搜索 · 零请求税",
   true, true, false, "2c4g",
   MakeSlaPricing(SlaKindSelfHost, "2c4g", 4.0m, 0m, 0m, 0m, 0m, 0m, 0m, true, true),
   "meilisearch_atom",
   "docker run -d --name meilisearch -p 7700:7700 -e MEILI_MASTER_KEY=<KEY> -v meili_data:/meili_data getmeili/meilisearch:latest",
   "站内搜索体验标杆，替代 Algolia 省 98%+；千万级文档建议 4C8G 起步并配 NVMe 防写入抖动",
   "https://github.com/meilisearch/meilisearch"),

  new SlaCatalogSpec(
   "typesense-selfhost",
   "Typesense OSS (C++ 内存极速纠错+向量搜索)",
   SlaTrackFulltext,
   "GPL-3.0 开源 $0 · 2C4G/4C8G 自建零查询税",
   "GPL-3.0",
   "纯内存 C++ 极速容错+内置向量检索+RAG 会话搜索",
   true, true, false, "2c4g",
   MakeSlaPricing(SlaKindSelfHost, "2c4g", 4.5m, 0m, 0m, 0m, 0m, 0m, 0m, true, true),
   "typesense_atom",
   "docker run -d --name typesense -p 8108:8108 -v ts_data:/data typesense/typesense:latest --data-dir /data --api-key=<KEY>",
   "延迟极稳且原生支持 Raft 高可用；全索引常驻 RAM，内存按原始索引 2-3x 预留避免 OOM",
   "https://github.com/typesense/typesense"),

  new SlaCatalogSpec(
   "quickwit-s3-search",
   "Quickwit Rust (无状态直读 R2/S3 零出站搜索)",
   SlaTrackFulltext,
   "AGPL-3.0 开源 $0 · 2C4G+R2 存算分离零盘税",
   "AGPL-3.0",
   "无状态 Rust 直查 R2/S3 索引 · 零本地大盘存储费",
   true, true, false, "2c4g",
   MakeSlaPricing(SlaKindSelfHost, "2c4g", 10.0m, 0m, 0m, 0m, 0m, 0m, 0m, true, true),
   "",
   "docker run -d --name quickwit -p 7280:7280 -v ./qwdata:/quickwit/qwdata quickwit/quickwit:latest run",
   "海量不可变日志/文档检索神兵，10x 压缩直落 R2 零流量费；不适合高频单条原地更新场景",
   "https://github.com/quickwit-oss/quickwit"),

  new SlaCatalogSpec(
   "manticore-search-oss",
   "Manticore Search (C++ 低内存全文+列式平替)",
   SlaTrackFulltext,
   "GPL-3.0 开源 $0 · 2C4G 自建省 4~10x 内存",
   "GPL-3.0",
   "兼容 MySQL/ES HTTP 协议 · 内存仅为 ES 的 1/5",
   true, true, false, "2c4g",
   MakeSlaPricing(SlaKindSelfHost, "2c4g", 6.0m, 0m, 0m, 0m, 0m, 0m, 0m, true, true),
   "",
   "docker run -d --name manticore -p 9306:9306 -p 9308:9308 -v manti_data:/var/lib/manticore manticoresearch/manticore:latest",
   "老牌 Sphinx 进化版，小内存 VPS 也能扛亿级全文与列式聚合；高级向量/分片生态较 ES 轻量",
   "https://github.com/manticoresoftware/manticoresearch"),

  new SlaCatalogSpec(
   "zincsearch-parade-pg",
   "ParadeDB pg_search / ZincSearch 轻量全文",
   SlaTrackFulltext,
   "Apache-2.0 开源 $0 · 2C4G 零 JVM 内存负担",
   "Apache-2.0",
   "PG 内嵌 Tantivy BM25 或单二进制 Go 兼容 ES API",
   true, true, false, "2c4g",
   MakeSlaPricing(SlaKindSelfHost, "2c4g", 5.0m, 0m, 0m, 0m, 0m, 0m, 0m, true, true),
   "",
   "docker run -d --name paradedb -p 5432:5432 -e POSTGRES_PASSWORD=<PASS> paradedb/paradedb:latest",
   "已有 PG 直接装 pg_search 免双写同步；ZincSearch 适合轻量单机替代 ES 告别 JVM GC 抖动",
   "https://github.com/paradedb/paradedb"),

  new SlaCatalogSpec(
   "algolia-grow-assassin",
   "Algolia Grow/Pro (托管搜索请求+记录刺客)",
   SlaTrackFulltext,
   "$0.50~$1.50/千次请求 + 记录条数阶梯税",
   "Commercial SaaS",
   "Free 1万次搜索+1万条记录 · 流量一涨账单飙升",
   false, false, true, "cloud",
   MakeSlaPricing(SlaKindSearchSaas, "cloud", 1.0m, 50m, 0m, 0m, 120.0m, 35.0m, 0m, false, false),
   "",
   "npm i algoliasearch && curl -s https://<APP_ID>-dsn.algolia.net/1/indexes",
   "站内搜索头号请求税刺客：按千次搜索与记录条数双向计费，千万级查询切 Meilisearch 省 98%",
   "https://www.algolia.com/pricing/"),

  new SlaCatalogSpec(
   "aws-opensearch-serverless",
   "AWS OpenSearch Serverless (4 OCU 底消刺客)",
   SlaTrackFulltext,
   "最低 4 OCU 常驻 ~$700+/月起步 · 空载照扣",
   "Commercial Cloud",
   "无免费层 · 仅 2 索引+2 搜索 OCU 起步即 $700.8/月",
   false, false, true, "cloud",
   MakeSlaPricing(SlaKindSearchSaas, "cloud", 1.0m, 700.80m, 0.35m, 0m, 4.0m, 12.0m, 0m, false, false),
   "",
   "aws opensearchserverless create-collection --name prod-search --type SEARCH",
   "名义 Serverless 实则高额常驻底消：0 流量每月也扣 $700+，中小团队千万别误开此选项",
   "https://aws.amazon.com/opensearch-service/pricing/"),

  // ===== 2. log_analytics (7 items: 高压缩日志检索与 SIEM 平替) =====
  new SlaCatalogSpec(
   "openobserve-s3-selfhost",
   "OpenObserve Rust+R2 (140x 压缩替代 ES/Splunk)",
   SlaTrackLogAnalytics,
   "AGPL-3.0 开源 $0 · 4C8G+R2 零写入税省 95%+",
   "AGPL-3.0",
   "Rust+Parquet 直写 R2/S3 · Logs+Metrics+Traces 合一",
   true, true, false, "4c8g",
   MakeSlaPricing(SlaKindSelfHost, "4c8g", 14.0m, 0m, 0m, 0m, 0m, 0m, 0m, true, true),
   "openobserve_atom",
   "docker run -d --name openobserve -p 5080:5080 -e ZO_ROOT_USER_EMAIL=admin@local -e ZO_ROOT_USER_PASSWORD=<PASS> public.ecr.aws/zinclabs/openobserve:latest",
   "比 ES 存储体积低一个数量级且自带精美 SQL/告警 UI；生产建议配 S3/R2 后端防止本地盘打满",
   "https://github.com/openobserve/openobserve"),

  new SlaCatalogSpec(
   "victorialogs-selfhost",
   "VictoriaLogs (比 Loki/ES 省 10~30x 内存)",
   SlaTrackLogAnalytics,
   "Apache-2.0 开源 $0 · 2C4G/4C8G 单二进制零税",
   "Apache-2.0",
   "无高基数惩罚 · LogsQL 极速全文检索 · 超低 RAM",
   true, true, false, "2c4g",
   MakeSlaPricing(SlaKindSelfHost, "2c4g", 12.0m, 0m, 0m, 0m, 0m, 0m, 0m, true, true),
   "victoriametrics_atom",
   "docker run -d --name victorialogs -p 9428:9428 -v vlogs_data:/victoria-logs-data victoriametrics/victoria-logs:latest",
   "日志界性价比天花板：无需调优 JVM 也无 Loki 高基数坑，2C4G 轻松扛每日几十 GB 日志",
   "https://github.com/VictoriaMetrics/VictoriaMetrics"),

  new SlaCatalogSpec(
   "clickhouse-logs-oss",
   "ClickHouse OSS (PB 级 ZSTD 列式日志分析)",
   SlaTrackLogAnalytics,
   "Apache-2.0 开源 $0 · 4C8G/8C16G + R2 冷热分层",
   "Apache-2.0",
   "ZSTD 12x+ 压缩 · 亿行 SQL 聚合秒出 · SIEM 底座",
   true, true, false, "4c8g",
   MakeSlaPricing(SlaKindSelfHost, "4c8g", 12.0m, 0m, 0m, 0m, 0m, 0m, 0m, true, true),
   "clickhouse_atom",
   "docker run -d --name clickhouse -p 8123:8123 -p 9000:9000 -v ch_data:/var/lib/clickhouse clickhouse/clickhouse-server:latest",
   "高压缩审计日志与 SIEM 分析工业标杆；配 Vector/OTel 批量写入免小碎片 Merge 压力",
   "https://github.com/ClickHouse/ClickHouse"),

  new SlaCatalogSpec(
   "grafana-loki-r2-stack",
   "Grafana Loki + R2 (标签索引零出站日志栈)",
   SlaTrackLogAnalytics,
   "AGPL-3.0 开源 $0 · 2C4G+R2 零流量费归档",
   "AGPL-3.0",
   "仅索引标签不索引全文 · 与 Grafana 看板原生无缝",
   true, true, false, "2c4g",
   MakeSlaPricing(SlaKindSelfHost, "2c4g", 10.0m, 0m, 0m, 0m, 0m, 0m, 0m, true, true),
   "",
   "docker run -d --name loki -p 3100:3100 -v ./loki-config.yaml:/etc/loki/local-config.yaml grafana/loki:latest",
   "海量合规归档极省钱，但严禁把 user_id/trace_id 设为 Label 否则高基数会直接拖垮内存",
   "https://github.com/grafana/loki"),

  new SlaCatalogSpec(
   "datadog-logs-assassin",
   "Datadog Log Management (写入+留存双重刺客)",
   SlaTrackLogAnalytics,
   "$0.10/GB 写入 + $1.70~$2.50/百万事件留存索引税",
   "Commercial SaaS",
   "无永久免费日志层 · 30天索引每百万事件高达 $2.50",
   false, false, true, "saas",
   MakeSlaPricing(SlaKindLogSaas, "saas", 1.0m, 0m, 0.10m, 2.50m, 0m, 0m, 0m, false, false),
   "",
   "curl -X POST https://http-intake.logs.datadoghq.com/api/v2/logs -H \"DD-API-KEY: <KEY>\"",
   "典型双重计费刺客：写入收一遍 GB 费、索引留存再按百万事件收大头，90天合规留存直接天价",
   "https://www.datadoghq.com/pricing/"),

  new SlaCatalogSpec(
   "splunk-cloud-assassin",
   "Splunk Cloud (每日 GB 写入容量年付刺客)",
   SlaTrackLogAnalytics,
   "按每日写入 GB 定价年付高价税 · 存算捆绑溢价",
   "Commercial SaaS",
   "仅14天试用 · 16GB/日量级年费轻松突破 $30,000+",
   false, false, true, "saas",
   MakeSlaPricing(SlaKindLogSaas, "saas", 1.0m, 150.0m, 3.80m, 1.20m, 0m, 0m, 0m, false, false),
   "",
   "curl -k https://<HOST>:8088/services/collector/event -H \"Authorization: Splunk <HEC_TOKEN>\"",
   "企业 SIEM 头号预算吞噬兽：写入超额即触发昂贵扩容惩罚，切 OpenObserve/ClickHouse 省 99%",
   "https://www.splunk.com/en_us/software/pricing.html"),

  new SlaCatalogSpec(
   "elastic-cloud-hosted",
   "Elastic Cloud Hosted ES (高内存 JVM 溢价对照)",
   SlaTrackLogAnalytics,
   "托管高内存 JVM 节点溢价 + 快照传输与跨区税",
   "Commercial Cloud",
   "14天试用 · 64GB RAM 集群+温冷存储月账单高企",
   false, false, true, "cloud",
   MakeSlaPricing(SlaKindLogSaas, "cloud", 1.0m, 95.0m, 0.85m, 0.65m, 0m, 0m, 0m, false, false),
   "",
   "curl -s https://<DEPLOYMENT>.es.us-east-1.aws.found.io/_cluster/health -H \"Authorization: ApiKey <KEY>\"",
   "ES 生态最全但 JVM 内存密度与托管溢价偏高，纯日志场景改用 VictoriaLogs/OpenObserve 省 95%",
   "https://www.elastic.co/pricing"),

  // ===== 3. apm_metrics (6 items: 开源 APM 链路监控与指标平替) =====
  new SlaCatalogSpec(
   "signoz-otel-selfhost",
   "SigNoz OpenTelemetry (ClickHouse 一体全栈 APM)",
   SlaTrackApmMetrics,
   "Apache-2.0/MIT $0 · 4C8G 自建零席位零主机税",
   "Apache-2.0/MIT",
   "Metrics+Traces+Logs+异常告警一体 · Datadog 开源平替",
   true, true, false, "4c8g",
   MakeSlaPricing(SlaKindSelfHost, "4c8g", 10.0m, 0m, 0m, 0m, 0m, 0m, 0m, true, true),
   "",
   "git clone -b main https://github.com/SigNoz/signoz.git && cd signoz/deploy/docker && docker compose up -d",
   "Datadog/New Relic 最成熟全栈开源平替：零席位税零主机税，配 OTel Collector 统一采集",
   "https://github.com/SigNoz/signoz"),

  new SlaCatalogSpec(
   "victoriametrics-single",
   "VictoriaMetrics (Prometheus 平替省 7x 内存)",
   SlaTrackApmMetrics,
   "Apache-2.0 开源 $0 · 2C4G 自建零自定义指标税",
   "Apache-2.0",
   "兼容 PromQL + 写入吞吐高 10x · 磁盘压缩省 7x",
   true, true, false, "2c4g",
   MakeSlaPricing(SlaKindSelfHost, "2c4g", 12.0m, 0m, 0m, 0m, 0m, 0m, 0m, true, true),
   "victoriametrics_atom",
   "docker run -d --name victoriametrics -p 8428:8428 -v vm_data:/victoria-metrics-data victoriametrics/victoria-metrics:latest",
   "Prometheus 远端长期存储终极平替，高基数自定义指标不额外收钱，与 VictoriaLogs 组成黄金搭档",
   "https://github.com/VictoriaMetrics/VictoriaMetrics"),

  new SlaCatalogSpec(
   "uptrace-skywalking-apm",
   "Uptrace / Apache SkyWalking (OTel 分布式 APM)",
   SlaTrackApmMetrics,
   "Apache-2.0 开源 $0 · 4C8G 零主机税零席位税",
   "Apache-2.0",
   "OpenTelemetry 原生高吞吐链路追踪+服务拓扑+SQL剖析",
   true, true, false, "4c8g",
   MakeSlaPricing(SlaKindSelfHost, "4c8g", 10.0m, 0m, 0m, 0m, 0m, 0m, 0m, true, true),
   "",
   "docker run -d --name uptrace -p 14318:14318 -v ./uptrace.yml:/etc/uptrace/uptrace.yml uptrace/uptrace:latest",
   "微服务分布式追踪利器，Uptrace 基于 ClickHouse 轻量部署，SkyWalking 适配 Java/.NET 无侵入探针",
   "https://github.com/uptrace/uptrace"),

  new SlaCatalogSpec(
   "datadog-apm-host-assassin",
   "Datadog APM + Infra ($31~$40+/Host+Span 刺客)",
   SlaTrackApmMetrics,
   "$15 Infra + $40 APM/Host/月 + 超额 Span/指标附加税",
   "Commercial SaaS",
   "仅14天试用 · 容器/微服务扩容即触发主机与指标倍增",
   false, false, true, "saas",
   MakeSlaPricing(SlaKindApmSaas, "saas", 1.0m, 0m, 0.30m, 0.50m, 0m, 0m, 55.0m, false, false),
   "",
   "DD_API_KEY=<KEY> DD_SITE=\"datadoghq.com\" bash -c \"$(curl -L https://install.datadoghq.com/scripts/install_script_agent7.sh)\"",
   "典型主机+自定义指标刺客：每台节点 $55+ 且超额 Custom Metrics 按百条叠加，切 SigNoz 省 99%",
   "https://www.datadoghq.com/pricing/"),

  new SlaCatalogSpec(
   "newrelic-seat-data-assassin",
   "New Relic ($99~$349 席位+数据写入双重刺客)",
   SlaTrackApmMetrics,
   "$99~$349/Full User 席位税 + $0.35~$0.55/GB 数据写入税",
   "Commercial SaaS",
   "Free 100GB+1全功能席位 · 团队扩编席位费瞬间破万",
   false, false, true, "saas",
   MakeSlaPricing(SlaKindApmSaas, "saas", 1.0m, 0m, 0.45m, 0.15m, 0m, 0m, 149.0m, false, false),
   "",
   "curl -Ls https://download.newrelic.com/install/newrelic-cli/scripts/install.sh | bash && newrelic install",
   "头号席位税刺客：免费 100GB 看似诱人，但只要超过 1 名工程师即按 $99~$349/人/月收全平台席位费",
   "https://newrelic.com/pricing"),

  new SlaCatalogSpec(
   "aws-cloudwatch-xray-assassin",
   "AWS CloudWatch Logs+Metrics+X-Ray (写入扫描刺客)",
   SlaTrackApmMetrics,
   "$0.50/GB 日志写入 + 自定义指标按条计费 + 查询扫描税",
   "Commercial Cloud",
   "Free 5GB 日志+10自定义指标 · 生产写入比 S3 贵 20 倍",
   false, false, true, "cloud",
   MakeSlaPricing(SlaKindApmSaas, "cloud", 1.0m, 0m, 0.55m, 0.12m, 0m, 0m, 18.0m, false, false),
   "",
   "aws logs create-log-group --log-group-name /app/prod && aws logs put-retention-policy --log-group-name /app/prod --retention-in-days 30",
   "隐形云税王：$0.50/GB 写入税叠加 Insights 扫描费，高并发 Lambda/EKS 日志建议旁路直发 VictoriaLogs",
   "https://aws.amazon.com/cloudwatch/pricing/")
 };

 internal static decimal ClampSearchLogAltUsdCny(decimal rawRate) {
  if (rawRate <= 0m) return SlaFallbackUsdCny;
  if (rawRate < SlaMinUsdCny) return SlaMinUsdCny;
  if (rawRate > SlaMaxUsdCny) return SlaMaxUsdCny;
  return SlaRoundClean(rawRate, 4);
 }

 static decimal SlaRoundClean(decimal value, int decimals) {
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

 static string SlaCleanText(string raw, int maxLen) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  string s;
  try {
   s = slaControlCharRegex.Replace(raw, " ").Trim();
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

 static bool SlaTryParseDecimal(object raw, out decimal value) {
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

 static string SlaGetDictString(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return "";
  return Convert.ToString(obj, CultureInfo.InvariantCulture) ?? "";
 }

 static bool SlaGetDictBool(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return false;
  if (obj is bool) return (bool)obj;
  string s = Convert.ToString(obj, CultureInfo.InvariantCulture);
  return string.Equals(s, "true", StringComparison.OrdinalIgnoreCase);
 }

 internal static string SlaSanitizeHttpsUrl(string rawUrl) {
  if (string.IsNullOrWhiteSpace(rawUrl)) return "";
  Uri parsed;
  if (Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out parsed) && IsSafeHttpsUri(parsed)) {
   return parsed.AbsoluteUri;
  }
  return "";
 }

 static string SlaNormalizeIsoTimestamp(string raw) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  DateTimeOffset dt;
  if (DateTimeOffset.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt)) {
   return dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  }
  return SlaCleanText(raw, 24);
 }

 static bool SlaTryReadUsdCnyFromFxFile(string path, out decimal rate) {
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
    && SlaTryParseDecimal(topObj, out parsed)
    && parsed >= SlaMinUsdCny && parsed <= SlaMaxUsdCny) {
    rate = SlaRoundClean(parsed, 4);
    return true;
   }

   object curObj;
   if (root.TryGetValue("currencies", out curObj)) {
    var list = curObj as IList;
    if (list != null) {
     for (int i = 0; i < list.Count; i++) {
      var cur = list[i] as Dictionary<string, object>;
      if (cur == null) continue;
      if (!string.Equals(SlaGetDictString(cur, "code").Trim(), "USD", StringComparison.OrdinalIgnoreCase)) continue;
      object cnyObj;
      if (cur.TryGetValue("cny_per_unit", out cnyObj) && SlaTryParseDecimal(cnyObj, out parsed)
       && parsed >= SlaMinUsdCny && parsed <= SlaMaxUsdCny) {
       rate = SlaRoundClean(parsed, 4);
       return true;
      }
      object upcObj;
      decimal upc;
      if (cur.TryGetValue("units_per_cny", out upcObj) && SlaTryParseDecimal(upcObj, out upc) && upc > 0.05m) {
       decimal inv = 1m / upc;
       if (inv >= SlaMinUsdCny && inv <= SlaMaxUsdCny) {
        rate = SlaRoundClean(inv, 4);
        return true;
       }
      }
     }
    }
   }
  } catch (Exception) { }
  return false;
 }

 static bool SlaTryReadUsdCnyFromHead(string path, out decimal rate) {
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
    var m = slaUsdCnyHeadRegex.Match(head);
    decimal parsed;
    if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)
     && parsed >= SlaMinUsdCny && parsed <= SlaMaxUsdCny) {
     rate = SlaRoundClean(parsed, 4);
     return true;
    }
   } catch (RegexMatchTimeoutException) { }
  } catch (Exception) { }
  return false;
 }

 internal static decimal ReadSearchLogAltUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return SlaFallbackUsdCny;
  decimal rate;
  if (SlaTryReadUsdCnyFromFxFile(Path.Combine(cacheDir, "live-fx-payment.json"), out rate)) return rate;
  if (SlaTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-ai-gateway-hub.json"), out rate)) return rate;
  if (SlaTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-cdn-storage.json"), out rate)) return rate;
  return SlaFallbackUsdCny;
 }

 internal static SlaVpsBench ParseSearchLogAltVpsBenchmarks(string vpsRaw, decimal usdCny) {
  decimal safeFx = ClampSearchLogAltUsdCny(usdCny);
  var result = new SlaVpsBench {
   Vps2C4GCnyMo = SlaFallbackVps2C4GCnyMo,
   Vps2C4GLabel = "2C4G NVMe VPS 基准",
   Vps4C8GCnyMo = SlaFallbackVps4C8GCnyMo,
   Vps4C8GLabel = "4C8G NVMe VPS 基准",
   Vps8C16GCnyMo = SlaFallbackVps8C16GCnyMo,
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
    if (!row.TryGetValue("price_usd_month", out pObj) || !SlaTryParseDecimal(pObj, out priceUsd) || priceUsd <= 0.2m) continue;
    if (!row.TryGetValue("vcpu", out cObj) || !SlaTryParseDecimal(cObj, out vcpu) || vcpu < 2m) continue;
    if (!row.TryGetValue("ram_gb", out rObj) || !SlaTryParseDecimal(rObj, out ramGb) || ramGb < 4m) continue;

    string stType = SlaGetDictString(row, "storage_type").Trim().ToLowerInvariant();
    bool isNvme = string.Equals(stType, "nvme", StringComparison.Ordinal);

    string prov = SlaCleanText(SlaGetDictString(row, "provider"), 20);
    string plan = SlaCleanText(SlaGetDictString(row, "plan"), 24);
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
    result.Vps2C4GCnyMo = SlaRoundClean(best2 * safeFx, 2);
    result.Vps2C4GLabel = SlaCleanText(lbl2, 44);
   }
   if (best4 < decimal.MaxValue) {
    result.Vps4C8GCnyMo = SlaRoundClean(best4 * safeFx, 2);
    result.Vps4C8GLabel = SlaCleanText(lbl4, 44);
   }
   if (best8 < decimal.MaxValue) {
    result.Vps8C16GCnyMo = SlaRoundClean(best8 * safeFx, 2);
    result.Vps8C16GLabel = SlaCleanText(lbl8, 44);
   }
  } catch (Exception) { }

  return result;
 }

 internal static SlaBackupBench ParseSearchLogAltBackupBenchmark(string cdnStorageRaw, decimal usdCny) {
  decimal safeFx = ClampSearchLogAltUsdCny(usdCny);
  var result = new SlaBackupBench {
   UsdGbMo = SlaFallbackBackupUsdGbMo,
   CnyGbMo = SlaFallbackBackupCnyGbMo,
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
       if (!SlaGetDictBool(row, "zero_egress")) continue;
       decimal storageUsd = 0m;
       decimal minUsd = 0m;
       object sObj, mObj;
       if (!row.TryGetValue("storage_usd_gb_mo", out sObj) || !SlaTryParseDecimal(sObj, out storageUsd) || storageUsd <= 0.0005m || storageUsd > 1.0m) continue;
       if (row.TryGetValue("min_monthly_usd", out mObj)) SlaTryParseDecimal(mObj, out minUsd);
       if (minUsd > 0m) continue;
       if (storageUsd < bestUsd) {
        bestUsd = storageUsd;
        string name = SlaCleanText(SlaGetDictString(row, "name"), 36);
        bestLabel = string.IsNullOrEmpty(name) ? SlaGetDictString(row, "id") : name;
       }
      }
      if (bestUsd < decimal.MaxValue) {
       result.UsdGbMo = SlaRoundClean(bestUsd, 4);
       result.CnyGbMo = SlaRoundClean(bestUsd * safeFx, 4);
       result.Label = SlaCleanText(bestLabel, 44);
       return result;
      }
     }
    }
   } catch (Exception) { }
  }

  return result;
 }

 internal static string NormalizeSlaWorkload(string workload) {
  if (string.Equals(workload, "search", StringComparison.OrdinalIgnoreCase)) return "search";
  if (string.Equals(workload, "hybrid", StringComparison.OrdinalIgnoreCase)) return "hybrid";
  return SlaBaselineWorkload;
 }

 internal static decimal ComputeSearchLogAltMonthlyCny(
  SlaPricingParams p,
  int ingestGb,
  int docsM,
  int retainDays,
  string workload,
  decimal fxUsdCny,
  decimal vps2c4gCnyMo,
  decimal vps4c8gCnyMo,
  decimal vps8c16gCnyMo,
  decimal backupGbCnyMo) {
  if (p == null) return 0m;

  decimal safeFx = ClampSearchLogAltUsdCny(fxUsdCny);
  int safeIngestGb = ingestGb < 1 ? 1 : ingestGb;
  int safeDocsM = docsM < 1 ? 1 : docsM;
  int safeRetainDays = retainDays < 1 ? 1 : retainDays;
  string safeWl = NormalizeSlaWorkload(workload);

  decimal safeVps2 = vps2c4gCnyMo > 0m ? vps2c4gCnyMo : SlaFallbackVps2C4GCnyMo;
  decimal safeVps4 = vps4c8gCnyMo > 0m ? vps4c8gCnyMo : SlaFallbackVps4C8GCnyMo;
  decimal safeVps8 = vps8c16gCnyMo > 0m ? vps8c16gCnyMo : SlaFallbackVps8C16GCnyMo;
  decimal safeBackupCny = backupGbCnyMo > 0m ? backupGbCnyMo : SlaFallbackBackupCnyGbMo;

  decimal queriesM = safeDocsM == 1 ? 2m : (safeDocsM == 10 ? 20m : (safeDocsM == 100 ? 150m : (decimal)safeDocsM * 2m));
  decimal logFactor = string.Equals(safeWl, "hybrid", StringComparison.Ordinal)
   ? 1.15m
   : (string.Equals(safeWl, "search", StringComparison.Ordinal) ? 0.40m : 1.00m);
  decimal searchFactor = string.Equals(safeWl, "hybrid", StringComparison.Ordinal)
   ? 1.15m
   : (string.Equals(safeWl, "search", StringComparison.Ordinal) ? 1.00m : 0.50m);
  decimal retainFactor = (decimal)safeRetainDays / 30m;

  string kind = string.IsNullOrEmpty(p.kind) ? SlaKindLogSaas : p.kind;

  if (string.Equals(kind, SlaKindSelfHost, StringComparison.Ordinal)) {
   string tier = string.IsNullOrEmpty(p.vps_tier) ? "4c8g" : p.vps_tier.ToLowerInvariant();
   decimal hostCny;
   if (string.Equals(tier, "2c4g", StringComparison.Ordinal)) {
    if (safeIngestGb <= 500 && safeDocsM <= 10) {
     hostCny = safeVps2;
    } else if (safeIngestGb <= 500 || safeDocsM <= 10) {
     hostCny = safeVps4;
    } else {
     hostCny = safeVps8;
    }
   } else if (string.Equals(tier, "8c16g", StringComparison.Ordinal)) {
    hostCny = (safeIngestGb <= 500 && safeDocsM <= 10) ? safeVps8 : (safeVps8 * 2m);
   } else {
    // 4c8g
    if (safeIngestGb <= 500 && safeDocsM <= 10) {
     hostCny = safeVps4;
    } else if (safeIngestGb <= 500 || safeDocsM <= 10) {
     hostCny = safeVps8;
    } else {
     hostCny = safeVps8 * 2m;
    }
   }

   decimal comp = p.compression_ratio > 0m ? p.compression_ratio : 1m;
   decimal rawDataGb = ((decimal)safeIngestGb * logFactor) + ((decimal)safeDocsM * 1.5m * searchFactor);
   decimal storedGb = (rawDataGb / comp) * retainFactor;
   decimal archiveCny = storedGb * safeBackupCny;
   return SlaRoundClean(hostCny + archiveCny, 2);
  }

  decimal effIngestGb = (decimal)safeIngestGb * logFactor;
  if (string.Equals(kind, SlaKindSearchSaas, StringComparison.Ordinal)) {
   decimal effQueriesM = queriesM * searchFactor;
   decimal effDocsM = (decimal)safeDocsM * searchFactor;
   decimal totalUsd = p.base_usd
    + (effQueriesM * p.per_m_queries_usd)
    + (effDocsM * p.per_m_docs_usd)
    + (effIngestGb * p.per_gb_ingest_usd * retainFactor);
   if (totalUsd < 0m) totalUsd = 0m;
   return SlaRoundClean(totalUsd * safeFx, 2);
  }

  if (string.Equals(kind, SlaKindApmSaas, StringComparison.Ordinal)) {
   decimal baseHosts = safeIngestGb <= 50 ? 6m : (safeIngestGb <= 500 ? 20m : 80m);
   decimal hostMult = string.Equals(safeWl, "search", StringComparison.Ordinal) ? 0.5m : 1.0m;
   decimal effHosts = baseHosts * hostMult;
   decimal totalUsd = p.base_usd
    + (effHosts * p.per_host_or_seat_usd)
    + (effIngestGb * p.per_gb_ingest_usd)
    + (effIngestGb * p.per_m_events_retain_usd * retainFactor);
   if (totalUsd < 0m) totalUsd = 0m;
   return SlaRoundClean(totalUsd * safeFx, 2);
  }

  // log_saas (default)
  decimal logTotalUsd = p.base_usd
   + (effIngestGb * p.per_gb_ingest_usd)
   + (effIngestGb * p.per_m_events_retain_usd * retainFactor);
  if (logTotalUsd < 0m) logTotalUsd = 0m;
  return SlaRoundClean(logTotalUsd * safeFx, 2);
 }

 internal static bool SlaIsRollingTag(string tag) {
  if (string.IsNullOrWhiteSpace(tag)) return true;
  try {
   return slaRollingTagRegex.IsMatch(tag.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 internal static bool SlaIsPrereleaseTag(string value) {
  if (string.IsNullOrWhiteSpace(value)) return false;
  string cleaned = value.Trim();
  try {
   cleaned = slaReleasedSuffixRegex.Replace(cleaned, "");
  } catch (RegexMatchTimeoutException) { }
  if (SlaIsRollingTag(cleaned)) return true;
  try {
   return slaPrereleaseTagRegex.IsMatch(cleaned);
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static bool SlaIsSecondaryTag(string value) {
  if (string.IsNullOrWhiteSpace(value)) return false;
  try {
   return slaSecondaryTagRegex.IsMatch(value.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static string SlaExtractRawTag(string releaseUrl, string entryId) {
  if (!string.IsNullOrEmpty(releaseUrl)) {
   try {
    var m = slaReleaseTagUrlRegex.Match(releaseUrl);
    if (m.Success) {
     string rawTag = m.Groups[1].Value;
     try { rawTag = Uri.UnescapeDataString(rawTag); } catch (Exception) { }
     return SlaCleanText(rawTag.Trim('/'), 64);
    }
   } catch (RegexMatchTimeoutException) { }
  }
  if (!string.IsNullOrEmpty(entryId)) {
   try {
    var m = slaAtomIdTagRegex.Match(entryId);
    if (m.Success) {
     return SlaCleanText(m.Groups[1].Value.Trim('/'), 64);
    }
   } catch (RegexMatchTimeoutException) { }
  }
  return "";
 }

 static string SlaNormalizeReleaseTag(string rawTag) {
  string cleaned = SlaCleanText(rawTag, 48);
  if (string.IsNullOrEmpty(cleaned)) return "";
  try {
   cleaned = slaReleasedSuffixRegex.Replace(cleaned, "");
  } catch (RegexMatchTimeoutException) { }
  try {
   var m = slaSemverExtractRegex.Match(cleaned);
   if (m.Success) {
    return "v" + m.Groups[1].Value;
   }
  } catch (RegexMatchTimeoutException) { }
  return SlaCleanText(cleaned, 36);
 }

 static string SlaExtractReleaseVersion(string releaseUrl, string entryId, string entryTitle) {
  string rawTag = SlaExtractRawTag(releaseUrl, entryId);
  if (!string.IsNullOrEmpty(rawTag)) {
   string norm = SlaNormalizeReleaseTag(rawTag);
   if (!string.IsNullOrEmpty(norm)) return norm;
  }
  return SlaNormalizeReleaseTag(entryTitle);
 }

 internal static SlaAtomReleaseInfo ParseSearchLogAltReleaseAtom(string xmlRaw, string fallbackRepo) {
  var result = new SlaAtomReleaseInfo { Ok = false, Version = "", ReleasedAt = "", ReleaseUrl = "" };
  if (string.IsNullOrWhiteSpace(xmlRaw)) return result;

  try {
   var settings = new XmlReaderSettings {
    DtdProcessing = DtdProcessing.Prohibit,
    XmlResolver = null,
    MaxCharactersInDocument = 4000000,
    IgnoreComments = true,
    IgnoreWhitespace = true
   };

   SlaAtomReleaseInfo primaryStable = null;
   SlaAtomReleaseInfo primaryPrerelease = null;
   SlaAtomReleaseInfo secondaryStable = null;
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

      string safeLink = SlaSanitizeHttpsUrl(linkHref);
      if (string.IsNullOrEmpty(safeLink) && !string.IsNullOrEmpty(fallbackRepo)) {
       safeLink = SlaSanitizeHttpsUrl("https://github.com/" + fallbackRepo + "/releases");
      }
      string rawTag = SlaExtractRawTag(safeLink, entryId);
      string version = SlaExtractReleaseVersion(safeLink, entryId, title);
      string normDate = SlaNormalizeIsoTimestamp(updated);

      if (!string.IsNullOrEmpty(version)) {
       bool isRolling = SlaIsRollingTag(version) || (!string.IsNullOrEmpty(rawTag) && SlaIsRollingTag(rawTag));
       bool isPrerelease = SlaIsPrereleaseTag(version) || SlaIsPrereleaseTag(rawTag) || SlaIsPrereleaseTag(title);
       bool isSecondary = SlaIsSecondaryTag(rawTag);

       if (!isRolling) {
        var cand = new SlaAtomReleaseInfo {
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

      if (entriesSeen >= SlaMaxAtomEntries) break;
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

 internal static bool IsValidRecentSearchLogAltSnapshot(string existingRaw, DateTime utcNow) {
  if (string.IsNullOrWhiteSpace(existingRaw) || !IsLikelyValidJson(existingRaw)) return false;
  try {
   var root = Codec().DeserializeObject(existingRaw) as Dictionary<string, object>;
   if (root == null) return false;
   object itemsObj;
   if (!root.TryGetValue("items", out itemsObj)) return false;
   var list = itemsObj as IList;
   if (list == null || list.Count < 20) return false;
   string upd = SlaGetDictString(root, "updated_at");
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

 static SlaPriorCache ParseExistingSearchLogAlt(string existingRaw) {
  var prior = new SlaPriorCache {
   Sources = new Dictionary<string, SlaAtomReleaseInfo>(8, StringComparer.OrdinalIgnoreCase),
   Items = new Dictionary<string, SlaPriorItem>(24, StringComparer.OrdinalIgnoreCase)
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
      "meilisearch_atom", "typesense_atom", "clickhouse_atom", "openobserve_atom", "victoriametrics_atom"
     };
     for (int i = 0; i < keys.Length; i++) {
      object sVal;
      if (!srcDict.TryGetValue(keys[i], out sVal)) continue;
      var sd = sVal as Dictionary<string, object>;
      if (sd == null) continue;
      string ver = SlaCleanText(SlaGetDictString(sd, "version"), 36);
      string relAt = SlaNormalizeIsoTimestamp(SlaGetDictString(sd, "released_at"));
      string sUrl = SlaSanitizeHttpsUrl(SlaGetDictString(sd, "url"));
      if (!string.IsNullOrEmpty(ver)) {
       prior.Sources[keys[i]] = new SlaAtomReleaseInfo {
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
      string id = SlaCleanText(SlaGetDictString(row, "id"), 48);
      if (string.IsNullOrEmpty(id)) continue;
      prior.Items[id] = new SlaPriorItem {
       LatestVersion = SlaCleanText(SlaGetDictString(row, "latest_version"), 36),
       ReleasedAt = SlaNormalizeIsoTimestamp(SlaGetDictString(row, "released_at"))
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

 static SlaSourceStatus BuildSlaSourceStatus(
  string key,
  string labelPrefix,
  string defaultUrl,
  Dictionary<string, SlaAtomReleaseInfo> liveAtoms,
  SlaPriorCache prior) {
  SlaAtomReleaseInfo live = null;
  if (liveAtoms != null) liveAtoms.TryGetValue(key, out live);
  bool ok = live != null && live.Ok && !string.IsNullOrEmpty(live.Version);

  SlaAtomReleaseInfo prev = null;
  if (prior != null && prior.Sources != null) prior.Sources.TryGetValue(key, out prev);

  string ver = ok ? SlaCleanText(live.Version, 36) : (prev != null ? SlaCleanText(prev.Version, 36) : "");
  string relAt = ok ? SlaNormalizeIsoTimestamp(live.ReleasedAt) : (prev != null ? SlaNormalizeIsoTimestamp(prev.ReleasedAt) : "");
  string sUrl = ok ? SlaSanitizeHttpsUrl(live.ReleaseUrl) : (prev != null ? SlaSanitizeHttpsUrl(prev.ReleaseUrl) : "");
  if (string.IsNullOrEmpty(sUrl)) sUrl = defaultUrl;

  string detail = ok
   ? (labelPrefix + " " + ver)
   : (!string.IsNullOrEmpty(ver) ? ("Cached " + ver) : "");

  return new SlaSourceStatus {
   ok = ok,
   detail = SlaCleanText(detail, 48),
   version = ver,
   released_at = relAt,
   count = ok ? 1 : 0,
   url = sUrl
  };
 }

 static bool SlaResolveAtomVersion(
  string sourceKey,
  Dictionary<string, SlaAtomReleaseInfo> liveAtoms,
  SlaPriorCache prior,
  out string version,
  out string releasedAt) {
  version = "";
  releasedAt = "";
  if (string.IsNullOrEmpty(sourceKey)) return false;

  SlaAtomReleaseInfo liveRel = null;
  if (liveAtoms != null) liveAtoms.TryGetValue(sourceKey, out liveRel);
  if (liveRel != null && liveRel.Ok && !string.IsNullOrEmpty(liveRel.Version)) {
   version = SlaCleanText(liveRel.Version, 36);
   releasedAt = SlaNormalizeIsoTimestamp(liveRel.ReleasedAt);
   return true;
  }

  SlaAtomReleaseInfo prevSrc = null;
  if (prior != null && prior.Sources != null && prior.Sources.TryGetValue(sourceKey, out prevSrc) && !string.IsNullOrEmpty(prevSrc.Version)) {
   version = SlaCleanText(prevSrc.Version, 36);
   releasedAt = SlaNormalizeIsoTimestamp(prevSrc.ReleasedAt);
  }
  return false;
 }

 internal static string BuildSearchLogAltRadarJson(
  Dictionary<string, SlaAtomReleaseInfo> liveAtoms,
  string vpsPricesRaw,
  string cdnStorageRaw,
  string existingCacheRaw,
  decimal usdCny) {
  var prior = ParseExistingSearchLogAlt(existingCacheRaw);
  decimal safeFx = ClampSearchLogAltUsdCny(usdCny);

  var srcMeili = BuildSlaSourceStatus("meilisearch_atom", "Meilisearch", "https://github.com/meilisearch/meilisearch/releases", liveAtoms, prior);
  var srcTypesense = BuildSlaSourceStatus("typesense_atom", "Typesense", "https://github.com/typesense/typesense/releases", liveAtoms, prior);
  var srcClickHouse = BuildSlaSourceStatus("clickhouse_atom", "ClickHouse", "https://github.com/ClickHouse/ClickHouse/releases", liveAtoms, prior);
  var srcOpenObserve = BuildSlaSourceStatus("openobserve_atom", "OpenObserve", "https://github.com/openobserve/openobserve/releases", liveAtoms, prior);
  var srcVictoria = BuildSlaSourceStatus("victoriametrics_atom", "VictoriaMetrics", "https://github.com/VictoriaMetrics/VictoriaMetrics/releases", liveAtoms, prior);

  int liveFeedsOk = (srcMeili.ok ? 1 : 0)
   + (srcTypesense.ok ? 1 : 0)
   + (srcClickHouse.ok ? 1 : 0)
   + (srcOpenObserve.ok ? 1 : 0)
   + (srcVictoria.ok ? 1 : 0);

  // All-source failure guard: preserve valid prior 20-item snapshot within 24h
  if (liveFeedsOk == 0 && IsValidRecentSearchLogAltSnapshot(existingCacheRaw, DateTime.UtcNow)) {
   return null;
  }
  if (liveFeedsOk == 0 && !string.IsNullOrWhiteSpace(existingCacheRaw) && prior.Items.Count >= 20) {
   return null;
  }

  var vpsBench = ParseSearchLogAltVpsBenchmarks(vpsPricesRaw, safeFx);
  var backupBench = ParseSearchLogAltBackupBenchmark(cdnStorageRaw, safeFx);

  var baseCosts = new decimal[slaCatalog.Length];
  decimal assassinPeakCny = 0m;
  string assassinPeakLabel = "";
  decimal bestSelfhostCny = decimal.MaxValue;

  for (int i = 0; i < slaCatalog.Length; i++) {
   var spec = slaCatalog[i];
   decimal cny = ComputeSearchLogAltMonthlyCny(
    spec.Pricing,
    SlaBaselineIngestGb, SlaBaselineDocsM, SlaBaselineRetainDays, SlaBaselineWorkload,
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

  var items = new List<SlaCatalogItem>(slaCatalog.Length);
  int fulltextCnt = 0;
  int logCnt = 0;
  int apmCnt = 0;
  int selfhostCnt = 0;
  int zeroIngestCnt = 0;
  decimal maxSavedCny = 0m;

  for (int i = 0; i < slaCatalog.Length; i++) {
   var spec = slaCatalog[i];
   string safeUrl = SlaSanitizeHttpsUrl(spec.Url);
   if (string.IsNullOrEmpty(safeUrl)) continue;

   SlaPriorItem priorItem = null;
   prior.Items.TryGetValue(spec.Id, out priorItem);

   string latestVer = "";
   string releasedAt = "";
   bool sourceMatched = false;

   if (!string.IsNullOrEmpty(spec.SourceKey)) {
    string v1, d1;
    bool ok1 = SlaResolveAtomVersion(spec.SourceKey, liveAtoms, prior, out v1, out d1);
    sourceMatched = ok1;
    if (!string.IsNullOrEmpty(v1)) {
     latestVer = v1;
     releasedAt = d1;
    } else if (priorItem != null && !string.IsNullOrEmpty(priorItem.LatestVersion)) {
     latestVer = SlaCleanText(priorItem.LatestVersion, 36);
     releasedAt = SlaNormalizeIsoTimestamp(priorItem.ReleasedAt);
    }
   }

   decimal estCny = baseCosts[i];
   decimal savedCny = SlaRoundClean(assassinPeakCny - estCny, 2);
   if (savedCny < 0m) savedCny = 0m;

   if (string.Equals(spec.Track, SlaTrackFulltext, StringComparison.Ordinal)) fulltextCnt++;
   else if (string.Equals(spec.Track, SlaTrackLogAnalytics, StringComparison.Ordinal)) logCnt++;
   else if (string.Equals(spec.Track, SlaTrackApmMetrics, StringComparison.Ordinal)) apmCnt++;

   if (spec.SelfhostCapable) selfhostCnt++;
   if (spec.ZeroIngestTax) zeroIngestCnt++;
   if (savedCny > maxSavedCny) maxSavedCny = savedCny;

   items.Add(new SlaCatalogItem {
    id = spec.Id,
    name = spec.Name,
    track = spec.Track,
    billing_model = SlaCleanText(spec.BillingModel, 52),
    license = SlaCleanText(spec.License, 20),
    free_tier = SlaCleanText(spec.FreeTier, 50),
    selfhost_capable = spec.SelfhostCapable,
    zero_ingest_tax = spec.ZeroIngestTax,
    is_assassin_ref = spec.IsAssassinRef,
    vps_tier = SlaCleanText(spec.VpsTier, 10),
    source_key = SlaCleanText(spec.SourceKey, 24),
    est_cny_baseline = estCny,
    vs_assassin_saved_cny = savedCny,
    pricing_params = spec.Pricing,
    latest_version = latestVer,
    released_at = releasedAt,
    source_matched = sourceMatched,
    quick_cmd = SlaCleanText(spec.QuickCmd, 118),
    pitfall_note = SlaCleanText(spec.PitfallNote, 56),
    url = safeUrl
   });
  }

  string nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  var payload = new SlaRadarPayload {
   updated_at = nowIso,
   fx_usd_cny = safeFx,
   sources = new SlaSources {
    meilisearch_atom = srcMeili,
    typesense_atom = srcTypesense,
    clickhouse_atom = srcClickHouse,
    openobserve_atom = srcOpenObserve,
    victoriametrics_atom = srcVictoria
   },
   benchmarks = new SlaBenchmarks {
    vps_2c4g_monthly_cny = vpsBench.Vps2C4GCnyMo,
    vps_2c4g_label = vpsBench.Vps2C4GLabel,
    vps_4c8g_monthly_cny = vpsBench.Vps4C8GCnyMo,
    vps_4c8g_label = vpsBench.Vps4C8GLabel,
    vps_8c16g_monthly_cny = vpsBench.Vps8C16GCnyMo,
    vps_8c16g_label = vpsBench.Vps8C16GLabel,
    backup_gb_monthly_cny = backupBench.CnyGbMo,
    backup_gb_monthly_usd = backupBench.UsdGbMo,
    backup_storage_label = backupBench.Label,
    baseline_ingest_gb = SlaBaselineIngestGb,
    baseline_docs_m = SlaBaselineDocsM,
    baseline_retain_days = SlaBaselineRetainDays,
    baseline_workload = SlaBaselineWorkload,
    assassin_peak_baseline_cny = SlaRoundClean(assassinPeakCny, 2),
    assassin_peak_label = SlaCleanText(assassinPeakLabel, 44),
    best_selfhost_baseline_cny = SlaRoundClean(bestSelfhostCny, 2),
    max_saved_baseline_cny = SlaRoundClean(maxSavedCny, 2),
    basis_note = "基准：500GB/月写入 · 1000万文档(20M查询) · 30天留存 · 日志+APM全栈，联动实盘NVMe VPS与R2/B2冷归档"
   },
   summary = new SlaSummary {
    total = items.Count,
    fulltext_count = fulltextCnt,
    log_count = logCnt,
    apm_count = apmCnt,
    selfhost_count = selfhostCnt,
    zero_ingest_tax_count = zeroIngestCnt,
    live_feeds_ok = liveFeedsOk,
    live_feeds_total = 5,
    max_saved_cny_baseline = SlaRoundClean(maxSavedCny, 2)
   },
   items = items
  };

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  // Progressive trimmer to hard-cap UTF-8 no BOM output <= 26,624 bytes (26 KB)
  if (utf8NoBom.GetByteCount(serialized) > SlaMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = SlaCleanText(payload.items[i].pitfall_note, 40);
    payload.items[i].billing_model = SlaCleanText(payload.items[i].billing_model, 36);
    payload.items[i].free_tier = SlaCleanText(payload.items[i].free_tier, 34);
    payload.items[i].quick_cmd = SlaCleanText(payload.items[i].quick_cmd, 78);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > SlaMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = SlaCleanText(payload.items[i].pitfall_note, 22);
    payload.items[i].billing_model = SlaCleanText(payload.items[i].billing_model, 26);
    payload.items[i].free_tier = SlaCleanText(payload.items[i].free_tier, 22);
    payload.items[i].quick_cmd = SlaCleanText(payload.items[i].quick_cmd, 54);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > SlaMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = "";
    payload.items[i].free_tier = SlaCleanText(payload.items[i].free_tier, 16);
    payload.items[i].quick_cmd = SlaCleanText(payload.items[i].quick_cmd, 40);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > SlaMaxPayloadBytes) {
   return null;
  }

  return serialized;
 }

 static async Task<string> ReadSlaBoundedStringAsync(HttpResponseMessage resp, int maxBytes, CancellationToken ct) {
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

 static async Task<string> FetchSlaAtomAsync(HttpClient primary, HttpClient fallback, string url) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(SlaSourceTimeoutSeconds))) {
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
        attemptCts.CancelAfter(TimeSpan.FromSeconds(SlaPrimaryAttemptSeconds));
       }
       using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, "application/atom+xml,application/xml,text/xml;q=0.9,*/*;q=0.8", attemptCts.Token)) {
        if (!resp.IsSuccessStatusCode) {
         if (hasFallback) continue;
         return null;
        }
        return await ReadSlaBoundedStringAsync(resp, SlaMaxResponseBytes, attemptCts.Token);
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

 static string ReadSlaOptionalFile(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   string content = ReadTextReadOnlyShared(path);
   return IsLikelyValidJson(content) ? content : null;
  } catch (Exception) {
   return null;
  }
 }

 internal static async Task<string> BuildSearchLogAltRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  string vpsRaw = null;
  string cdnRaw = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = ReadSlaOptionalFile(Path.Combine(cacheDir, "live-search-log-alt.json"));
   vpsRaw = ReadSlaOptionalFile(Path.Combine(cacheDir, "live-vps-prices.json"));
   cdnRaw = ReadSlaOptionalFile(Path.Combine(cacheDir, "live-cdn-storage.json"));
  }
  decimal usdCny = ReadSearchLogAltUsdCny(cacheDir);

  var liveAtoms = new Dictionary<string, SlaAtomReleaseInfo>(8, StringComparer.OrdinalIgnoreCase);
  var atomSync = new object();

  var endpoints = new Tuple<string, string, string>[] {
   Tuple.Create("meilisearch_atom", SlaMeilisearchAtomUrl, "meilisearch/meilisearch"),
   Tuple.Create("typesense_atom", SlaTypesenseAtomUrl, "typesense/typesense"),
   Tuple.Create("clickhouse_atom", SlaClickHouseAtomUrl, "ClickHouse/ClickHouse"),
   Tuple.Create("openobserve_atom", SlaOpenObserveAtomUrl, "openobserve/openobserve"),
   Tuple.Create("victoriametrics_atom", SlaVictoriaMetricsAtomUrl, "VictoriaMetrics/VictoriaMetrics")
  };

  using (var gate = new SemaphoreSlim(SlaConcurrency, SlaConcurrency)) {
   var tasks = new List<Task>(endpoints.Length);
   for (int i = 0; i < endpoints.Length; i++) {
    var ep = endpoints[i];
    tasks.Add(RunThrottledAsync(gate, async () => {
     string xmlRaw = await FetchSlaAtomAsync(primary, fallback, ep.Item2);
     if (!string.IsNullOrWhiteSpace(xmlRaw)) {
      try {
       var parsed = await Task.Run(() => ParseSearchLogAltReleaseAtom(xmlRaw, ep.Item3));
       lock (atomSync) {
        liveAtoms[ep.Item1] = parsed;
       }
      } catch (XmlException) { }
     }
    }));
   }
   await Task.WhenAll(tasks);
  }

  return await Task.Run(() => BuildSearchLogAltRadarJson(liveAtoms, vpsRaw, cdnRaw, existingRaw, usdCny));
 }

 internal static void SaveSearchLogAltCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid search-log-alt radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > SlaMaxPayloadBytes) {
   throw new InvalidDataException("Search/Log/APM Alt cache exceeds 26624 byte limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  Directory.CreateDirectory(cacheDir);
  string livePath = Path.Combine(cacheDir, "live-search-log-alt.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncSearchLogAltRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-search-log-alt.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, SearchLogAltTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["search-log-alt.jsonState"] = "ok";
    data["search-log-alt.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
   }
   return;
  }

  try {
   string payload = await BuildSearchLogAltRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > SlaMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["search-log-alt.jsonState"] = "error"; }
    }
    return;
   }
   lock (searchLogAltSync) {
    SaveLiveCache("search-log-alt.json", payload);
   }
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["search-log-alt.jsonState"] = "error"; }
   }
  }
 }
}
