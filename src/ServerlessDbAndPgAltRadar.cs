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
 // Serverless DB, Postgres / Edge SQLite Cost Traps & Self-Host Radar (47th Engine)
 // ============================================================================

 internal static readonly TimeSpan ServerlessDbTtl = TimeSpan.FromMinutes(360);

 const int SdbMaxPayloadBytes = 26624;
 const int SdbConcurrency = 4;
 const int SdbSourceTimeoutSeconds = 12;
 const int SdbPrimaryAttemptSeconds = 7;
 const int SdbMaxResponseBytes = 4 * 1024 * 1024;
 const int SdbMaxAtomEntries = 6;

 const decimal SdbFallbackUsdCny = 7.25m;
 const decimal SdbMinUsdCny = 6.0m;
 const decimal SdbMaxUsdCny = 8.5m;

 const decimal SdbFallbackVps2C4GUsdMo = 4.50m;
 const decimal SdbFallbackVps4C8GUsdMo = 8.50m;
 const decimal SdbFallbackVps8C16GUsdMo = 18.00m;
 const decimal SdbFallbackWalS3UsdGbMo = 0.015m;

 // Baseline workload: 25 GB storage * 8h/day active compute * 500M row ops/mo * 5 preview branches
 const int SdbBaselineStorageGb = 25;
 const int SdbBaselineActiveHours = 8;
 const int SdbBaselineRowOpsM = 500;
 const int SdbBaselineBranches = 5;

 const string SdbTrackServerlessPg = "serverless_pg_mysql";
 const string SdbTrackEdgeSqlite = "edge_sqlite_htap";
 const string SdbTrackSelfHost = "selfhost_nvme_pg";

 const string SdbModeAuroraV2 = "aurora_v2";
 const string SdbModeCuServerless = "cu_serverless";
 const string SdbModeRowOps = "row_ops";
 const string SdbModeSelfHostNvme = "selfhost_nvme";

 const string SdbNeonAtomUrl = "https://github.com/neondatabase/neon/releases.atom";
 const string SdbSupabaseAtomUrl = "https://github.com/supabase/cli/releases.atom";
 const string SdbTursoAtomUrl = "https://github.com/tursodatabase/libsql/releases.atom";
 const string SdbPocketBaseAtomUrl = "https://github.com/pocketbase/pocketbase/releases.atom";
 const string SdbCnpgAtomUrl = "https://github.com/cloudnative-pg/cloudnative-pg/releases.atom";

 readonly object serverlessDbSync = new object();

 static readonly TimeSpan sdbRegexTimeout = TimeSpan.FromMilliseconds(500);

 static readonly Regex sdbUsdCnyHeadRegex = new Regex(
  @"""(?:usd_cny|fx_usd_cny)""\s*:\s*([0-9]+(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  sdbRegexTimeout);

 static readonly Regex sdbReleaseTagUrlRegex = new Regex(
  @"/releases/tag/([^?#]+)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  sdbRegexTimeout);

 static readonly Regex sdbAtomIdTagRegex = new Regex(
  @"Repository/\d+/(.+)$",
  RegexOptions.Compiled,
  sdbRegexTimeout);

 static readonly Regex sdbReleasedSuffixRegex = new Regex(
  @"[-_\s](?:released|release)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  sdbRegexTimeout);

 static readonly Regex sdbRollingTagRegex = new Regex(
  @"^(?:nightly|latest|edge|dev|main|master|continuous|canary|snapshot|alpha|beta|rc|b\d+)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  sdbRegexTimeout);

 static readonly Regex sdbPrereleaseTagRegex = new Regex(
  @"(?:-(?:alpha|beta|rc|pre|preview|canary|next|dev|snapshot|nightly|edge)(?:[.\-_]?\d*)?|\.dev\d*$|(?:^|[._-])(?:a|b|rc)\d+$)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  sdbRegexTimeout);

 static readonly Regex sdbSemverExtractRegex = new Regex(
  @"(?:^|[/@_ -]|v)(\d+\.\d+(?:\.\d+)?(?:-[0-9A-Za-z.-]+)?)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  sdbRegexTimeout);

 static readonly Regex sdbControlCharRegex = new Regex(
  @"[\r\n\t\x00-\x1F\x7F]+",
  RegexOptions.Compiled,
  sdbRegexTimeout);

 public sealed class SdbSourceStatus {
  public bool ok { get; set; }
  public string detail { get; set; }
  public string version { get; set; }
  public string released_at { get; set; }
  public int count { get; set; }
  public string url { get; set; }
 }

 public sealed class SdbSources {
  public SdbSourceStatus neon_atom { get; set; }
  public SdbSourceStatus supabase_atom { get; set; }
  public SdbSourceStatus turso_atom { get; set; }
  public SdbSourceStatus pocketbase_atom { get; set; }
  public SdbSourceStatus cnpg_atom { get; set; }
 }

 public sealed class SdbBenchmarks {
  public decimal vps_2c4g_cny_mo { get; set; }
  public string vps_2c4g_label { get; set; }
  public decimal vps_4c8g_cny_mo { get; set; }
  public string vps_4c8g_label { get; set; }
  public decimal vps_8c16g_cny_mo { get; set; }
  public string vps_8c16g_label { get; set; }
  public decimal wal_storage_cny_gb_mo { get; set; }
  public decimal wal_storage_usd_gb_mo { get; set; }
  public string wal_storage_label { get; set; }
  public int baseline_storage_gb { get; set; }
  public int baseline_active_hours { get; set; }
  public int baseline_row_ops_m { get; set; }
  public int baseline_branches { get; set; }
  public decimal aurora_floor_baseline_cny { get; set; }
  public string basis_note { get; set; }
 }

 public sealed class SdbSummary {
  public int total { get; set; }
  public int serverless_count { get; set; }
  public int edge_count { get; set; }
  public int selfhost_count { get; set; }
  public int zero_row_tax_count { get; set; }
  public int live_feeds_ok { get; set; }
  public int live_feeds_total { get; set; }
  public decimal max_saved_cny_baseline { get; set; }
 }

 public sealed class SdbPricingParams {
  public string mode { get; set; }
  public decimal base_usd_mo { get; set; }
  public decimal min_acu { get; set; }
  public decimal active_acu { get; set; }
  public decimal cu_usd_hr { get; set; }
  public decimal free_cu_hrs { get; set; }
  public bool scales_to_zero { get; set; }
  public decimal free_storage_gb { get; set; }
  public decimal storage_usd_gb_mo { get; set; }
  public decimal free_row_ops_m { get; set; }
  public decimal row_ops_usd_per_m { get; set; }
  public int free_branches { get; set; }
  public decimal branch_fee_usd { get; set; }
  public decimal branch_gb_factor { get; set; }
  public bool free_covers_base { get; set; }
 }

 public sealed class SdbCatalogItem {
  public string id { get; set; }
  public string name { get; set; }
  public string track { get; set; }
  public string billing_model { get; set; }
  public string license { get; set; }
  public string free_tier { get; set; }
  public bool selfhost_capable { get; set; }
  public bool zero_row_tax { get; set; }
  public string vps_tier { get; set; }
  public decimal est_cny_baseline { get; set; }
  public decimal vs_assassin_saved_cny { get; set; }
  public SdbPricingParams pricing_params { get; set; }
  public string latest_version { get; set; }
  public string released_at { get; set; }
  public bool source_matched { get; set; }
  public string quick_cmd { get; set; }
  public string pitfall_note { get; set; }
  public string url { get; set; }
 }

 public sealed class SdbRadarPayload {
  public string updated_at { get; set; }
  public decimal fx_usd_cny { get; set; }
  public SdbSources sources { get; set; }
  public SdbBenchmarks benchmarks { get; set; }
  public SdbSummary summary { get; set; }
  public List<SdbCatalogItem> items { get; set; }
 }

 internal sealed class SdbAtomReleaseInfo {
  public bool Ok;
  public string Version;
  public string ReleasedAt;
  public string ReleaseUrl;
 }

 sealed class SdbPriorItem {
  public string LatestVersion;
  public string ReleasedAt;
 }

 sealed class SdbPriorCache {
  public Dictionary<string, SdbAtomReleaseInfo> Sources;
  public Dictionary<string, SdbPriorItem> Items;
 }

 internal sealed class SdbVpsBench {
  public decimal Vps2C4GCnyMo;
  public string Vps2C4GLabel;
  public decimal Vps4C8GCnyMo;
  public string Vps4C8GLabel;
  public decimal Vps8C16GCnyMo;
  public string Vps8C16GLabel;
 }

 internal sealed class SdbWalStorageBench {
  public decimal UsdGbMo;
  public decimal CnyGbMo;
  public string Label;
 }

 sealed class SdbCatalogSpec {
  public string Id;
  public string Name;
  public string Track;
  public string BillingModel;
  public string License;
  public string FreeTier;
  public bool SelfhostCapable;
  public bool ZeroRowTax;
  public string VpsTier;
  public SdbPricingParams Pricing;
  public string AtomKey;
  public string QuickCmd;
  public string PitfallNote;
  public string Url;

  public SdbCatalogSpec(
   string id,
   string name,
   string track,
   string billingModel,
   string license,
   string freeTier,
   bool selfhostCapable,
   bool zeroRowTax,
   string vpsTier,
   SdbPricingParams pricing,
   string atomKey,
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
   ZeroRowTax = zeroRowTax;
   VpsTier = vpsTier;
   Pricing = pricing;
   AtomKey = atomKey;
   QuickCmd = quickCmd;
   PitfallNote = pitfallNote;
   Url = url;
  }
 }

 static SdbPricingParams MakeSdbPricing(
  string mode,
  decimal baseUsdMo,
  decimal minAcu,
  decimal activeAcu,
  decimal cuUsdHr,
  decimal freeCuHrs,
  bool scalesToZero,
  decimal freeStorageGb,
  decimal storageUsdGbMo,
  decimal freeRowOpsM,
  decimal rowOpsUsdPerM,
  int freeBranches,
  decimal branchFeeUsd,
  decimal branchGbFactor,
  bool freeCoversBase) {
  return new SdbPricingParams {
   mode = mode,
   base_usd_mo = SdbRoundClean(baseUsdMo, 2),
   min_acu = SdbRoundClean(minAcu, 2),
   active_acu = SdbRoundClean(activeAcu, 2),
   cu_usd_hr = SdbRoundClean(cuUsdHr, 4),
   free_cu_hrs = SdbRoundClean(freeCuHrs, 2),
   scales_to_zero = scalesToZero,
   free_storage_gb = SdbRoundClean(freeStorageGb, 2),
   storage_usd_gb_mo = SdbRoundClean(storageUsdGbMo, 4),
   free_row_ops_m = SdbRoundClean(freeRowOpsM, 2),
   row_ops_usd_per_m = SdbRoundClean(rowOpsUsdPerM, 4),
   free_branches = freeBranches,
   branch_fee_usd = SdbRoundClean(branchFeeUsd, 2),
   branch_gb_factor = SdbRoundClean(branchGbFactor, 3),
   free_covers_base = freeCoversBase
  };
 }

 static readonly SdbCatalogSpec[] sdbCatalog = {
  // ===== 1. serverless_pg_mysql (7) =====
  new SdbCatalogSpec(
   "neon-launch-scale",
   "Neon Launch/Scale (CU-hr 休眠 vs 24/7 常驻刺客)",
   SdbTrackServerlessPg,
   "Launch $19/月含300 CU-hr+$0.16/CU-hr · $0.35/GB · 超10分支$1.5",
   "Apache-2.0 Core",
   "Free 0.5GB + 190 CU-hr/月 · 5分钟自动休眠归零",
   false, false, "cloud",
   MakeSdbPricing(SdbModeCuServerless, 19m, 0m, 1.5m, 0.16m, 300m, true, 10m, 0.35m, 0m, 0m, 10, 1.50m, 0.20m, false),
   "neon_atom",
   "npx neonctl projects create --name prod && npx neonctl branches create --name dev",
   "2h 间歇休眠很省，但一旦 24/7 常驻叠加 Autoscale 与多预览分支 Delta 存储账单会骤增",
   "https://neon.tech/pricing"),

  new SdbCatalogSpec(
   "supabase-pro",
   "Supabase Free/Pro ($25/月 + 计算插件 + 分支税)",
   SdbTrackServerlessPg,
   "Pro $25/月含8GB+Micro · 预览分支约$9.7/月 + 超额出站/存储",
   "Apache-2.0 Core",
   "Free 2项目 500MB(7天无访问休眠) · 自带 Auth/Storage/REST",
   false, false, "cloud",
   MakeSdbPricing(SdbModeCuServerless, 25m, 0m, 1.0m, 0.02m, 720m, false, 8m, 0.125m, 100m, 0.012m, 1, 9.70m, 0.05m, false),
   "supabase_atom",
   "npx supabase init && npx supabase link --project-ref <REF> && npx supabase db push",
   "开启多条持久化 Preview Branch 每个约 $9.7/月；高并发出站或升配 Small/Medium 计算需防账单阶梯",
   "https://supabase.com/pricing"),

  new SdbCatalogSpec(
   "aws-aurora-serverless-v2",
   "AWS Aurora Serverless v2 (0.5 ACU 地板价刺客基准)",
   SdbTrackServerlessPg,
   "0.5 ACU 永不归零($0.12/ACU-hr) + $0.10/GB + I/O 读写税",
   "Commercial Cloud",
   "无永久免费层 · 最小 0.5 ACU 全天候空转起步约 $43.2/月",
   false, false, "cloud",
   MakeSdbPricing(SdbModeAuroraV2, 0m, 0.5m, 1.0m, 0.12m, 0m, false, 0m, 0.10m, 0m, 0.02m, 1, 0m, 0.25m, false),
   "",
   "aws rds create-db-cluster --engine aurora-postgresql --serverless-v2-scaling-configuration MinCapacity=0.5,MaxCapacity=4",
   "典型 Serverless 刺客基准：0.5 ACU 地板价 24h 空转永不归零，叠加 Standard I/O 读写计费月费居高不下",
   "https://aws.amazon.com/rds/aurora/pricing/"),

  new SdbCatalogSpec(
   "cockroachdb-serverless",
   "CockroachDB Serverless Basic (分布式 SQL · RU 计费)",
   SdbTrackServerlessPg,
   "含10GB+50M RU免费 · 超额 $1.00/GB + $0.20/1M RU 读写税",
   "BSL-1.1",
   "Basic 免费 10GB 存储 + 50M RU/月 · 多区强一致自动分片",
   false, false, "cloud",
   MakeSdbPricing(SdbModeRowOps, 0m, 0m, 0m, 0m, 0m, true, 10m, 1.00m, 50m, 0.20m, 1, 0m, 0.15m, false),
   "",
   "ccloud cluster create prod --serverless --spend-limit=0",
   "可设 $0 消费硬上限防爆单；一旦超免费层存储 $1/GB 且全表扫描或高频写入极易触发 RU 飙升",
   "https://www.cockroachlabs.com/pricing/"),

  new SdbCatalogSpec(
   "aiven-free-startup-pg",
   "Aiven Free/Startup PG (固定套餐免行读税)",
   SdbTrackServerlessPg,
   "Startup $19/月固定80GB起 · 零行读税 · 多实例按套加购",
   "Commercial Cloud",
   "永久免费 1C1G 5GB PG · 适合轻量托管与平滑升级固定价",
   false, true, "cloud",
   MakeSdbPricing(SdbModeCuServerless, 19m, 0m, 1.0m, 0m, 720m, false, 80m, 0.25m, 0m, 0m, 1, 19m, 0m, false),
   "",
   "avn service create pg-prod -t pg --plan startup-4 --cloud aws-us-east-1",
   "单实例固定月租不收行读税，但免费层无自动备份，且预览分支需另开独立实例导致多环境费用翻倍",
   "https://aiven.io/pricing"),

  new SdbCatalogSpec(
   "koyeb-serverless-pg",
   "Koyeb Serverless Postgres (按秒休眠轻量 PG)",
   SdbTrackServerlessPg,
   "免费 50h/月 · 超额 $0.09/CU-hr + $0.25/GB · 支持休眠归零",
   "Commercial Cloud",
   "免费 1 实例 50h/月 + 1GB · 同区应用内网零延迟连接",
   false, false, "cloud",
   MakeSdbPricing(SdbModeCuServerless, 0m, 0m, 1.0m, 0.09m, 50m, true, 1m, 0.25m, 0m, 0m, 1, 0m, 0.15m, false),
   "",
   "koyeb databases create prod-pg --region fra --instance-type small",
   "间歇型 Side Project 按活跃小时计费极省；24/7 高频运行下按时计费反而贵过同配 4C8G NVMe VPS",
   "https://www.koyeb.com/pricing"),

  new SdbCatalogSpec(
   "xata-nile-pg",
   "Xata / Nile Serverless Postgres (多租户分支 PG)",
   SdbTrackServerlessPg,
   "Pro $15/月含15GB+150h · $0.14/CU-hr + $0.30/GB + 分支费",
   "Commercial Cloud",
   "Free 含 15GB 分支测试库 · 原生多租户隔离与向量检索",
   false, false, "cloud",
   MakeSdbPricing(SdbModeCuServerless, 15m, 0m, 1.0m, 0.14m, 150m, true, 15m, 0.30m, 0m, 0m, 5, 2.00m, 0.15m, false),
   "",
   "npx @xata.io/cli init && npx @xata.io/cli branch create staging",
   "开发体验与多租户路由出色，但超 5 条活跃分支叠加全天候计算后月账单仍远高于自建 PG17",
   "https://xata.io/pricing"),

  // ===== 2. edge_sqlite_htap (5) =====
  new SdbCatalogSpec(
   "cloudflare-d1",
   "Cloudflare D1 (5M/日免费行读 · 写溢出刺客)",
   SdbTrackEdgeSqlite,
   "Free 5GB+5M读/日 · Paid $5含50M写 · 超额 $0.75/GB + 写税",
   "Commercial Edge",
   "每日 5M 行读 + 100k 行写 + 5GB 免费 · 零冷启全球边缘读",
   false, false, "edge",
   MakeSdbPricing(SdbModeRowOps, 5m, 0m, 0m, 0m, 0m, true, 5m, 0.75m, 500m, 0.10m, 10, 0m, 0.05m, true),
   "",
   "npx wrangler d1 create app-db && npx wrangler d1 execute app-db --file=./schema.sql",
   "读多写少极便宜，但写单价 $1/1M 行：无索引全表扫描或亿级高频写入会触发剧烈行读写溢出刺客",
   "https://developers.cloudflare.com/d1/platform/pricing/"),

  new SdbCatalogSpec(
   "turso-libsql",
   "Turso libSQL Free/Scaler (多库 SQLite · 行写税)",
   SdbTrackEdgeSqlite,
   "Free 5GB · Scaler $29含24GB+100M写 · 超额 $0.75/GB + 写税",
   "MIT (libSQL)",
   "Free 100库 5GB + 500M 行读/月 · 支持嵌入式本地副本同步",
   true, false, "edge",
   MakeSdbPricing(SdbModeRowOps, 29m, 0m, 0m, 0m, 0m, true, 24m, 0.75m, 1000m, 0.10m, 25, 0m, 0.05m, true),
   "turso_atom",
   "turso db create prod && turso db tokens create prod",
   "每租户一库架构极佳且底层 libSQL 开源可自建；托管版遇到十亿级高频行写会触发高额超额账单",
   "https://turso.tech/pricing"),

  new SdbCatalogSpec(
   "tidb-serverless",
   "TiDB Serverless (50M RU 免费层 · HTAP 兼容 MySQL)",
   SdbTrackEdgeSqlite,
   "免费 5GB+50M RU · 超额 $0.20/GB + $0.10/1M RU 按量计费",
   "Apache-2.0 Core",
   "永久免费 5GB 行存 + 5GB 列存 + 50M RU/月 · MySQL 协议",
   false, false, "cloud",
   MakeSdbPricing(SdbModeRowOps, 0m, 0m, 0m, 0m, 0m, true, 5m, 0.20m, 50m, 0.10m, 5, 0m, 0.10m, false),
   "",
   "ticloud serverless create --display-name prod --region aws-us-east-1",
   "内置消费封顶与列存 HTAP 极适合 MySQL 轻量起步；但 50 亿级高吞吐 RU 计费会显著高于 NVMe 自建",
   "https://www.pingcap.com/tidb-cloud-pricing-details/"),

  new SdbCatalogSpec(
   "upstash-serverless",
   "Upstash Redis/SQL Serverless (按请求阶梯计费)",
   SdbTrackEdgeSqlite,
   "Free 500k请求 · PayG $0.20/1M 等效批量请求 + $0.25/GB",
   "Commercial Edge",
   "HTTP REST 零连接池直连 Edge Functions · 免费 256MB-1GB",
   false, false, "edge",
   MakeSdbPricing(SdbModeRowOps, 0m, 0m, 0m, 0m, 0m, true, 1m, 0.25m, 10m, 0.20m, 2, 0m, 0.05m, false),
   "",
   "npm i @upstash/redis && curl -s https://api.upstash.com/v2/redis/databases",
   "Edge 缓存与限流极丝滑，但按命令计费在高频轮询/队列场景容易翻车，高流量建议切 Fixed 套餐或自建",
   "https://upstash.com/pricing"),

  new SdbCatalogSpec(
   "convex-free-pro",
   "Convex Free/Pro (实时响应后端 · 按函数调用/带宽)",
   SdbTrackEdgeSqlite,
   "Pro $25/月起 · 超额存储 $0.20/GB + 调用带宽按量 + 分支$5",
   "FSL-1.1-Apache-2.0",
   "Free 1M 函数调用 + 1GB 免费 · 全栈 TS 端到端强类型实时同步",
   true, false, "cloud",
   MakeSdbPricing(SdbModeRowOps, 25m, 0m, 0m, 0m, 0m, true, 1m, 0.20m, 25m, 0.08m, 3, 5.00m, 0.10m, true),
   "",
   "npx convex dev && npx convex deploy",
   "实时订阅体验顶流且内核已开源可自建；托管版高频响应式推送叠加带宽消耗易超免费层",
   "https://www.convex.dev/pricing"),

  // ===== 3. selfhost_nvme_pg (8) =====
  new SdbCatalogSpec(
   "pg17-pgbouncer-r2",
   "PostgreSQL 17 + PgBouncer + pgBackRest→R2 (4C8G NVMe)",
   SdbTrackSelfHost,
   "PostgreSQL 开源 $0 · 4C8G NVMe VPS + 零出站 R2/B2 WAL 归档",
   "PostgreSQL",
   "无限行读/写 · 无限分支 · pgBackRest 增量 PITR 秒级回档",
   true, true, "4c8g",
   MakeSdbPricing(SdbModeSelfHostNvme, 0m, 0m, 0m, 0m, 0m, false, 0m, 0m, 0m, 0m, 0, 0m, 0m, false),
   "",
   "docker run -d --name pg17 -e POSTGRES_PASSWORD=strong -v pgdata:/var/lib/postgresql/data -p 5432:5432 postgres:17-alpine",
   "生产全能性价比之王：PgBouncer 事务级连接池扛数千并发，WAL 直写零出站 R2/B2 彻底消灭行读与待机税",
   "https://www.postgresql.org/"),

  new SdbCatalogSpec(
   "pigsty-pg-distro",
   "Pigsty 电池全含 PG 发行版 (Grafana+Patroni+PITR)",
   SdbTrackSelfHost,
   "Apache-2.0 开源 $0 · 4C8G NVMe VPS 一键拉起企业级 RDS 平替",
   "Apache-2.0",
   "内置 300+ PG 插件(pgvector/Timescale) + 全套监控与备份",
   true, true, "4c8g",
   MakeSdbPricing(SdbModeSelfHostNvme, 0m, 0m, 0m, 0m, 0m, false, 0m, 0m, 0m, 0m, 0, 0m, 0m, false),
   "",
   "curl -fsSL https://repo.pigsty.io/get | bash && cd ~/pigsty && ./configure && ./install.yml",
   "最接近 AWS RDS 体验的开源自建发行版，零行读税零分支税；建议用干净 Debian/Ubuntu 4C8G NVMe 节点部署",
   "https://github.com/pgsty/pigsty"),

  new SdbCatalogSpec(
   "cloudnative-pg-k8s",
   "CloudNativePG (K8s 声明式双节点 HA PG Operator)",
   SdbTrackSelfHost,
   "Apache-2.0 开源 $0 · 2×4C8G NVMe K3s/K8s 主从自动故障转移",
   "Apache-2.0",
   "CNCF 孵化项目 · 滚动升级、零停机主从切换与 S3 持续归档",
   true, true, "4c8g_ha",
   MakeSdbPricing(SdbModeSelfHostNvme, 0m, 0m, 0m, 0m, 0m, false, 0m, 0m, 0m, 0m, 0, 0m, 0m, false),
   "cnpg_atom",
   "kubectl apply --server-side -f https://raw.githubusercontent.com/cloudnative-pg/cloudnative-pg/release-1.31/releases/cnpg-1.31.0.yaml",
   "双节点 HA 方案费用约为单节点 2 倍仍远低于 Aurora；务必配置本地 NVMe StorageClass 与独立对象存储 WAL 归档",
   "https://github.com/cloudnative-pg/cloudnative-pg"),

  new SdbCatalogSpec(
   "supabase-docker-selfhost",
   "Supabase Docker Self-Host (全套 PG+Auth+Storage 自建)",
   SdbTrackSelfHost,
   "Apache-2.0 开源 $0 · 4C8G NVMe VPS 跑全栈 BaaS 零出站/席位税",
   "Apache-2.0",
   "完整 GoTrue/PostgREST/Realtime/Studio · 无 8GB/出站/分支税",
   true, true, "4c8g",
   MakeSdbPricing(SdbModeSelfHostNvme, 0m, 0m, 0m, 0m, 0m, false, 0m, 0m, 0m, 0m, 0, 0m, 0m, false),
   "supabase_atom",
   "git clone --depth 1 https://github.com/supabase/supabase && cd supabase/docker && cp .env.example .env && docker compose up -d",
   "容器数量较多建议 4C8G 起步，文件 Storage 对接零出站 R2/B2，并切记修改默认 JWT_SECRET 与 Studio 密码",
   "https://github.com/supabase/cli"),

  new SdbCatalogSpec(
   "pocketbase-sqlite-vps",
   "PocketBase 单文件 SQLite+Auth+Realtime (2C4G NVMe)",
   SdbTrackSelfHost,
   "MIT 开源 $0 · 2C4G NVMe VPS 单二进制起飞 · 零行读税",
   "MIT",
   "单文件 Go 引擎内置 WAL SQLite、用户鉴权、管理后台与 S3 备份",
   true, true, "2c4g",
   MakeSdbPricing(SdbModeSelfHostNvme, 0m, 0m, 0m, 0m, 0m, false, 0m, 0m, 0m, 0m, 0, 0m, 0m, false),
   "pocketbase_atom",
   "curl -sL https://github.com/pocketbase/pocketbase/releases/latest/download/pocketbase_linux_amd64.zip -o pb.zip && ./pocketbase serve",
   "独立开发极简神器，单机 WAL 模式轻松扛万级 QPS 且月费不到 ¥30；适合单节点高读写，不适用多写分片",
   "https://github.com/pocketbase/pocketbase"),

  new SdbCatalogSpec(
   "ferretdb-pg-mongo",
   "FerretDB + PostgreSQL (MongoDB 协议零行读税平替)",
   SdbTrackSelfHost,
   "Apache-2.0 开源 $0 · 4C8G NVMe VPS 零代码迁移 Mongo Atlas",
   "Apache-2.0",
   "兼容主流 MongoDB 驱动 · 底层直落开源 Postgres/DocumentDB",
   true, true, "4c8g",
   MakeSdbPricing(SdbModeSelfHostNvme, 0m, 0m, 0m, 0m, 0m, false, 0m, 0m, 0m, 0m, 0, 0m, 0m, false),
   "",
   "docker run -d --name ferretdb -p 27017:27017 -e FERRETDB_POSTGRESQL_URL=postgres://user:pass@pg:5432/app ghcr.io/ferretdb/ferretdb:latest",
   "摆脱 MongoDB Atlas 高昂托管与 SSPL 许可束缚；复杂聚合管道需先压测覆盖度，底层 PG 照常走 pgBackRest 备份",
   "https://github.com/FerretDB/FerretDB"),

  new SdbCatalogSpec(
   "litestream-sqlite-r2",
   "LiteFS / Litestream + SQLite→R2 (< ¥30/月零行读税)",
   SdbTrackSelfHost,
   "Apache-2.0 开源 $0 · 2C4G NVMe VPS + R2 连续流式 WAL 复制",
   "Apache-2.0",
   "微秒级本地 NVMe 读写 · 零行读/行写税 · 秒级 RPO 异地恢复",
   true, true, "2c4g",
   MakeSdbPricing(SdbModeSelfHostNvme, 0m, 0m, 0m, 0m, 0m, false, 0m, 0m, 0m, 0m, 0, 0m, 0m, false),
   "",
   "litestream replicate -exec \"./app\" /data/app.db s3://my-r2-bucket/app.db",
   "极致省钱组合：彻底消除 D1/Turso 行写溢出与 Aurora 待机地板价，2C4G NVMe + R2 月总费不足 ¥30",
   "https://github.com/benbjohnson/litestream"),

  new SdbCatalogSpec(
   "pg17-pgvector-duckdb-aio",
   "PostgreSQL 17 + pgvector + DuckDB Lakehouse 一体机 (8C16G)",
   SdbTrackSelfHost,
   "开源 $0 · 8C16G 大盘 NVMe VPS 兼顾 OLTP+向量+亿行 OLAP 分析",
   "MIT / PostgreSQL",
   "一套 8C16G 通吃业务事务、pgvector 检索与 DuckDB Parquet 分析",
   true, true, "8c16g",
   MakeSdbPricing(SdbModeSelfHostNvme, 0m, 0m, 0m, 0m, 0m, false, 0m, 0m, 0m, 0m, 0, 0m, 0m, false),
   "",
   "docker run -d --name pg-vec -e POSTGRES_PASSWORD=strong -p 5432:5432 pgvector/pgvector:pg17 && duckdb -c \"INSTALL httpfs;\"",
   "100GB-500GB 中大型业务终极平替：冷表定时导 Parquet 落 R2 给 DuckDB 零成本分析，比云托管省 90%+",
   "https://github.com/duckdb/duckdb")
 };

 internal static decimal ClampServerlessDbUsdCny(decimal rawRate) {
  if (rawRate <= 0m) return SdbFallbackUsdCny;
  if (rawRate < SdbMinUsdCny) return SdbMinUsdCny;
  if (rawRate > SdbMaxUsdCny) return SdbMaxUsdCny;
  return SdbRoundClean(rawRate, 4);
 }

 static decimal SdbRoundClean(decimal value, int decimals) {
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

 static string SdbCleanText(string raw, int maxLen) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  string s;
  try {
   s = sdbControlCharRegex.Replace(raw, " ").Trim();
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

 static bool SdbTryParseDecimal(object raw, out decimal value) {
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

 static string SdbGetDictString(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return "";
  return Convert.ToString(obj, CultureInfo.InvariantCulture) ?? "";
 }

 static bool SdbGetDictBool(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return false;
  if (obj is bool) return (bool)obj;
  string s = Convert.ToString(obj, CultureInfo.InvariantCulture);
  return string.Equals(s, "true", StringComparison.OrdinalIgnoreCase);
 }

 internal static string SdbSanitizeHttpsUrl(string rawUrl) {
  if (string.IsNullOrWhiteSpace(rawUrl)) return "";
  Uri parsed;
  if (Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out parsed) && IsSafeHttpsUri(parsed)) {
   return parsed.AbsoluteUri;
  }
  return "";
 }

 static string SdbNormalizeIsoTimestamp(string raw) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  DateTimeOffset dt;
  if (DateTimeOffset.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt)) {
   return dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  }
  return SdbCleanText(raw, 24);
 }

 static bool SdbTryReadUsdCnyFromFxFile(string path, out decimal rate) {
  rate = 0m;
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
  try {
   string raw = ReadTextReadOnlyShared(path);
   if (!IsLikelyValidJson(raw)) return false;
   var root = Codec().DeserializeObject(raw) as Dictionary<string, object>;
   if (root == null) return false;

   object topObj;
   decimal parsed;
   if (root.TryGetValue("usd_cny", out topObj) && SdbTryParseDecimal(topObj, out parsed)) {
    if (parsed >= SdbMinUsdCny && parsed <= SdbMaxUsdCny) {
     rate = SdbRoundClean(parsed, 4);
     return true;
    }
   }

   object curObj;
   if (root.TryGetValue("currencies", out curObj)) {
    var list = curObj as IList;
    if (list != null) {
     for (int i = 0; i < list.Count; i++) {
      var cur = list[i] as Dictionary<string, object>;
      if (cur == null) continue;
      if (!string.Equals(SdbGetDictString(cur, "code").Trim(), "USD", StringComparison.OrdinalIgnoreCase)) continue;
      object cnyObj;
      if (cur.TryGetValue("cny_per_unit", out cnyObj) && SdbTryParseDecimal(cnyObj, out parsed)) {
       if (parsed >= SdbMinUsdCny && parsed <= SdbMaxUsdCny) {
        rate = SdbRoundClean(parsed, 4);
        return true;
       }
      }
      object upcObj;
      decimal upc;
      if (cur.TryGetValue("units_per_cny", out upcObj) && SdbTryParseDecimal(upcObj, out upc) && upc > 0.05m) {
       decimal inv = 1m / upc;
       if (inv >= SdbMinUsdCny && inv <= SdbMaxUsdCny) {
        rate = SdbRoundClean(inv, 4);
        return true;
       }
      }
     }
    }
   }
  } catch (Exception) { }
  return false;
 }

 static bool SdbTryReadUsdCnyFromHead(string path, out decimal rate) {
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
    var m = sdbUsdCnyHeadRegex.Match(head);
    decimal parsed;
    if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)) {
     if (parsed >= SdbMinUsdCny && parsed <= SdbMaxUsdCny) {
      rate = SdbRoundClean(parsed, 4);
      return true;
     }
    }
   } catch (RegexMatchTimeoutException) { }
  } catch (Exception) { }
  return false;
 }

 internal static decimal ReadServerlessDbUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return SdbFallbackUsdCny;
  decimal rate;
  if (SdbTryReadUsdCnyFromFxFile(Path.Combine(cacheDir, "live-fx-payment.json"), out rate)) {
   return rate;
  }
  if (SdbTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-cdn-storage.json"), out rate)) {
   return rate;
  }
  if (SdbTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-model-radar.json"), out rate)) {
   return rate;
  }
  return SdbFallbackUsdCny;
 }

 internal static SdbVpsBench ParseServerlessDbVpsBenchmarks(string vpsRaw, decimal usdCny) {
  decimal safeFx = ClampServerlessDbUsdCny(usdCny);
  var result = new SdbVpsBench {
   Vps2C4GCnyMo = SdbRoundClean(SdbFallbackVps2C4GUsdMo * safeFx, 2),
   Vps2C4GLabel = "2C4G NVMe VPS 基准",
   Vps4C8GCnyMo = SdbRoundClean(SdbFallbackVps4C8GUsdMo * safeFx, 2),
   Vps4C8GLabel = "4C8G NVMe VPS 基准",
   Vps8C16GCnyMo = SdbRoundClean(SdbFallbackVps8C16GUsdMo * safeFx, 2),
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
    if (!row.TryGetValue("price_usd_month", out pObj) || !SdbTryParseDecimal(pObj, out priceUsd) || priceUsd <= 0.2m) continue;
    if (!row.TryGetValue("vcpu", out cObj) || !SdbTryParseDecimal(cObj, out vcpu) || vcpu < 2m) continue;
    if (!row.TryGetValue("ram_gb", out rObj) || !SdbTryParseDecimal(rObj, out ramGb) || ramGb < 4m) continue;

    string stType = SdbGetDictString(row, "storage_type").Trim().ToLowerInvariant();
    bool isNvme = string.Equals(stType, "nvme", StringComparison.Ordinal);

    string prov = SdbCleanText(SdbGetDictString(row, "provider"), 20);
    string plan = SdbCleanText(SdbGetDictString(row, "plan"), 24);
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
    result.Vps2C4GCnyMo = SdbRoundClean(best2 * safeFx, 2);
    result.Vps2C4GLabel = SdbCleanText(lbl2, 44);
   }
   if (best4 < decimal.MaxValue) {
    result.Vps4C8GCnyMo = SdbRoundClean(best4 * safeFx, 2);
    result.Vps4C8GLabel = SdbCleanText(lbl4, 44);
   }
   if (best8 < decimal.MaxValue) {
    result.Vps8C16GCnyMo = SdbRoundClean(best8 * safeFx, 2);
    result.Vps8C16GLabel = SdbCleanText(lbl8, 44);
   }
  } catch (Exception) { }

  return result;
 }

 internal static SdbWalStorageBench ParseServerlessDbWalStorageBenchmark(string cdnStorageRaw, decimal usdCny) {
  decimal safeFx = ClampServerlessDbUsdCny(usdCny);
  var result = new SdbWalStorageBench {
   UsdGbMo = SdbFallbackWalS3UsdGbMo,
   CnyGbMo = SdbRoundClean(SdbFallbackWalS3UsdGbMo * safeFx, 4),
   Label = "Cloudflare R2 / B2 零出站 WAL 备份"
  };

  if (string.IsNullOrWhiteSpace(cdnStorageRaw) || !IsLikelyValidJson(cdnStorageRaw)) return result;

  try {
   var root = Codec().DeserializeObject(cdnStorageRaw) as Dictionary<string, object>;
   object itemsObj;
   if (root == null || !root.TryGetValue("items", out itemsObj)) return result;
   var list = itemsObj as IList;
   if (list == null) return result;

   decimal bestUsd = decimal.MaxValue;
   string bestLabel = "";

   for (int i = 0; i < list.Count; i++) {
    var row = list[i] as Dictionary<string, object>;
    if (row == null) continue;
    if (!SdbGetDictBool(row, "zero_egress")) continue;

    decimal storageUsd = 0m;
    decimal minUsd = 0m;
    object sObj, mObj;
    if (!row.TryGetValue("storage_usd_gb_mo", out sObj) || !SdbTryParseDecimal(sObj, out storageUsd) || storageUsd <= 0.0005m || storageUsd > 1.0m) {
     continue;
    }
    if (row.TryGetValue("min_monthly_usd", out mObj)) SdbTryParseDecimal(mObj, out minUsd);
    if (minUsd > 0m) continue;

    if (storageUsd < bestUsd) {
     bestUsd = storageUsd;
     string name = SdbCleanText(SdbGetDictString(row, "name"), 36);
     bestLabel = string.IsNullOrEmpty(name) ? SdbGetDictString(row, "id") : name;
    }
   }

   if (bestUsd < decimal.MaxValue) {
    result.UsdGbMo = SdbRoundClean(bestUsd, 4);
    result.CnyGbMo = SdbRoundClean(bestUsd * safeFx, 4);
    result.Label = SdbCleanText(bestLabel, 44);
   }
  } catch (Exception) { }

  return result;
 }

 internal static decimal ComputeServerlessDbMonthlyCny(
  SdbPricingParams p,
  string vpsTier,
  int storageGb,
  int activeHoursPerDay,
  int monthlyRowOpsM,
  int branches,
  decimal fxUsdCny,
  decimal vps2c4gCnyMo,
  decimal vps4c8gCnyMo,
  decimal vps8c16gCnyMo,
  decimal walStorageCnyGbMo) {
  if (p == null) return 0m;
  decimal safeFx = ClampServerlessDbUsdCny(fxUsdCny);
  int safeStorage = storageGb < 1 ? 1 : storageGb;
  int safeHoursDay = activeHoursPerDay < 1 ? 1 : (activeHoursPerDay > 24 ? 24 : activeHoursPerDay);
  int safeRowOpsM = monthlyRowOpsM < 1 ? 1 : monthlyRowOpsM;
  int safeBranches = branches < 1 ? 1 : branches;

  decimal walCnyGb = walStorageCnyGbMo > 0m ? walStorageCnyGbMo : SdbRoundClean(SdbFallbackWalS3UsdGbMo * safeFx, 4);
  string mode = string.IsNullOrEmpty(p.mode) ? SdbModeCuServerless : p.mode;

  if (string.Equals(mode, SdbModeSelfHostNvme, StringComparison.Ordinal)) {
   string tier = string.IsNullOrEmpty(vpsTier) ? "4c8g" : vpsTier.ToLowerInvariant();
   decimal hostCny;
   if (string.Equals(tier, "2c4g", StringComparison.Ordinal)) {
    if (safeStorage <= 25 && safeRowOpsM <= 500) hostCny = vps2c4gCnyMo;
    else if (safeStorage <= 100) hostCny = vps4c8gCnyMo;
    else hostCny = vps8c16gCnyMo;
   } else if (string.Equals(tier, "4c8g_ha", StringComparison.Ordinal)) {
    hostCny = safeStorage <= 100 ? (vps4c8gCnyMo * 2m) : (vps8c16gCnyMo * 2m);
   } else if (string.Equals(tier, "8c16g", StringComparison.Ordinal)) {
    hostCny = vps8c16gCnyMo;
   } else {
    hostCny = safeStorage <= 100 ? vps4c8gCnyMo : vps8c16gCnyMo;
   }
   // WAL + pgBackRest/Litestream continuous snapshot archive ~1.5x DB size on zero-egress R2/B2
   decimal backupCny = (decimal)safeStorage * 1.5m * walCnyGb;
   return SdbRoundClean(hostCny + backupCny, 2);
  }

  decimal activeHoursMo = (decimal)safeHoursDay * 30m;
  decimal idleHoursMo = 720m - activeHoursMo;
  if (idleHoursMo < 0m) idleHoursMo = 0m;

  decimal extraBranchCount = safeBranches > 1 ? (decimal)(safeBranches - 1) : 0m;
  decimal effectiveStorageGb = (decimal)safeStorage + (extraBranchCount * p.branch_gb_factor * (decimal)safeStorage);

  if (string.Equals(mode, SdbModeAuroraV2, StringComparison.Ordinal)) {
   decimal activeAcu = p.active_acu > p.min_acu ? p.active_acu : p.min_acu;
   decimal computeUsd = (activeAcu * activeHoursMo * p.cu_usd_hr)
    + (p.min_acu * idleHoursMo * p.cu_usd_hr);
   decimal storageUsd = effectiveStorageGb * p.storage_usd_gb_mo;
   decimal ioUsd = (decimal)safeRowOpsM * p.row_ops_usd_per_m;
   decimal totalUsd = p.base_usd_mo + computeUsd + storageUsd + ioUsd;
   if (totalUsd < 0m) totalUsd = 0m;
   return SdbRoundClean(totalUsd * safeFx, 2);
  }

  if (string.Equals(mode, SdbModeRowOps, StringComparison.Ordinal)) {
   decimal freeOpsCap = p.free_covers_base ? (p.free_row_ops_m > 50m ? 50m : p.free_row_ops_m) : p.free_row_ops_m;
   decimal freeGbCap = p.free_covers_base ? (p.free_storage_gb > 5m ? 5m : p.free_storage_gb) : p.free_storage_gb;
   if (p.free_covers_base && (decimal)safeRowOpsM <= freeOpsCap && effectiveStorageGb <= freeGbCap && safeBranches <= p.free_branches) {
    return 0m;
   }
   decimal billableOpsM = (decimal)safeRowOpsM - p.free_row_ops_m;
   if (billableOpsM < 0m) billableOpsM = 0m;
   decimal billableGb = effectiveStorageGb - p.free_storage_gb;
   if (billableGb < 0m) billableGb = 0m;
   decimal paidBranches = safeBranches > p.free_branches ? (decimal)(safeBranches - p.free_branches) : 0m;
   decimal totalUsd = p.base_usd_mo
    + (billableOpsM * p.row_ops_usd_per_m)
    + (billableGb * p.storage_usd_gb_mo)
    + (paidBranches * p.branch_fee_usd);
   if (totalUsd < 0m) totalUsd = 0m;
   return SdbRoundClean(totalUsd * safeFx, 2);
  }

  // Default: cu_serverless (Neon, Supabase Pro, Aiven, Koyeb, Xata/Nile)
  decimal billedHours = p.scales_to_zero ? activeHoursMo : 720m;
  decimal cuHours = billedHours * p.active_acu;
  decimal billableCuHrs = cuHours - p.free_cu_hrs;
  if (billableCuHrs < 0m) billableCuHrs = 0m;
  decimal cuUsd = billableCuHrs * p.cu_usd_hr;

  decimal billableStorage = effectiveStorageGb - p.free_storage_gb;
  if (billableStorage < 0m) billableStorage = 0m;
  decimal stUsd = billableStorage * p.storage_usd_gb_mo;

  decimal billableOps = (decimal)safeRowOpsM - p.free_row_ops_m;
  if (billableOps < 0m) billableOps = 0m;
  decimal opsCostUsd = billableOps * p.row_ops_usd_per_m;

  decimal billableBr = safeBranches > p.free_branches ? (decimal)(safeBranches - p.free_branches) : 0m;
  decimal brUsd = billableBr * p.branch_fee_usd;

  decimal sumUsd = p.base_usd_mo + cuUsd + stUsd + opsCostUsd + brUsd;
  if (sumUsd < 0m) sumUsd = 0m;
  return SdbRoundClean(sumUsd * safeFx, 2);
 }

 static bool SdbIsRollingTag(string tag) {
  if (string.IsNullOrWhiteSpace(tag)) return true;
  try {
   return sdbRollingTagRegex.IsMatch(tag.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static bool SdbIsPrereleaseTag(string value) {
  if (string.IsNullOrWhiteSpace(value)) return false;
  string cleaned = value.Trim();
  try {
   cleaned = sdbReleasedSuffixRegex.Replace(cleaned, "");
  } catch (RegexMatchTimeoutException) { }
  try {
   return sdbPrereleaseTagRegex.IsMatch(cleaned);
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static string SdbExtractRawTag(string releaseUrl, string entryId) {
  if (!string.IsNullOrEmpty(releaseUrl)) {
   try {
    var m = sdbReleaseTagUrlRegex.Match(releaseUrl);
    if (m.Success) {
     string rawTag = m.Groups[1].Value;
     try { rawTag = Uri.UnescapeDataString(rawTag); } catch (Exception) { }
     return SdbCleanText(rawTag.Trim('/'), 64);
    }
   } catch (RegexMatchTimeoutException) { }
  }
  if (!string.IsNullOrEmpty(entryId)) {
   try {
    var m = sdbAtomIdTagRegex.Match(entryId);
    if (m.Success) {
     return SdbCleanText(m.Groups[1].Value.Trim('/'), 64);
    }
   } catch (RegexMatchTimeoutException) { }
  }
  return "";
 }

 static string SdbNormalizeReleaseTag(string rawTag) {
  string cleaned = SdbCleanText(rawTag, 48);
  if (string.IsNullOrEmpty(cleaned)) return "";
  try {
   cleaned = sdbReleasedSuffixRegex.Replace(cleaned, "");
  } catch (RegexMatchTimeoutException) { }
  try {
   var m = sdbSemverExtractRegex.Match(cleaned);
   if (m.Success) {
    return "v" + m.Groups[1].Value;
   }
  } catch (RegexMatchTimeoutException) { }
  return SdbCleanText(cleaned, 36);
 }

 static string SdbExtractReleaseVersion(string releaseUrl, string entryId, string entryTitle) {
  string rawTag = SdbExtractRawTag(releaseUrl, entryId);
  if (!string.IsNullOrEmpty(rawTag)) {
   string norm = SdbNormalizeReleaseTag(rawTag);
   if (!string.IsNullOrEmpty(norm)) return norm;
  }
  return SdbNormalizeReleaseTag(entryTitle);
 }

 internal static SdbAtomReleaseInfo ParseServerlessDbReleaseAtom(string xmlRaw, string fallbackRepo) {
  var result = new SdbAtomReleaseInfo { Ok = false, Version = "", ReleasedAt = "", ReleaseUrl = "" };
  if (string.IsNullOrWhiteSpace(xmlRaw)) return result;

  try {
   var settings = new XmlReaderSettings {
    DtdProcessing = DtdProcessing.Prohibit,
    XmlResolver = null,
    MaxCharactersInDocument = 4000000,
    IgnoreComments = true,
    IgnoreWhitespace = true
   };

   SdbAtomReleaseInfo nonRollingCandidate = null;
   SdbAtomReleaseInfo stableCandidate = null;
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

      string safeLink = SdbSanitizeHttpsUrl(linkHref);
      if (string.IsNullOrEmpty(safeLink) && !string.IsNullOrEmpty(fallbackRepo)) {
       safeLink = SdbSanitizeHttpsUrl("https://github.com/" + fallbackRepo + "/releases");
      }
      string rawTag = SdbExtractRawTag(safeLink, entryId);
      string version = SdbExtractReleaseVersion(safeLink, entryId, title);
      string normDate = SdbNormalizeIsoTimestamp(updated);

      if (!string.IsNullOrEmpty(version)) {
       bool isRolling = SdbIsRollingTag(version) || (!string.IsNullOrEmpty(rawTag) && SdbIsRollingTag(rawTag));
       bool isPrerelease = SdbIsPrereleaseTag(version) || SdbIsPrereleaseTag(rawTag) || SdbIsPrereleaseTag(title);

       if (!isRolling) {
        var cand = new SdbAtomReleaseInfo {
         Ok = true,
         Version = version,
         ReleasedAt = normDate,
         ReleaseUrl = safeLink
        };
        if (nonRollingCandidate == null) {
         nonRollingCandidate = cand;
        }
        if (!isPrerelease) {
         stableCandidate = cand;
         break;
        }
       }
      }

      if (entriesSeen >= SdbMaxAtomEntries) break;
     }
    }
   }

   if (stableCandidate != null) return stableCandidate;
   if (nonRollingCandidate != null) return nonRollingCandidate;
  } catch (Exception) { }

  return result;
 }

 static SdbPriorCache ParseExistingServerlessDbCache(string existingRaw) {
  var prior = new SdbPriorCache {
   Sources = new Dictionary<string, SdbAtomReleaseInfo>(8, StringComparer.OrdinalIgnoreCase),
   Items = new Dictionary<string, SdbPriorItem>(24, StringComparer.OrdinalIgnoreCase)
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
      "neon_atom", "supabase_atom", "turso_atom", "pocketbase_atom", "cnpg_atom"
     };
     for (int i = 0; i < keys.Length; i++) {
      object sVal;
      if (!srcDict.TryGetValue(keys[i], out sVal)) continue;
      var sd = sVal as Dictionary<string, object>;
      if (sd == null) continue;
      string ver = SdbCleanText(SdbGetDictString(sd, "version"), 36);
      string relAt = SdbNormalizeIsoTimestamp(SdbGetDictString(sd, "released_at"));
      string sUrl = SdbSanitizeHttpsUrl(SdbGetDictString(sd, "url"));
      if (!string.IsNullOrEmpty(ver)) {
       prior.Sources[keys[i]] = new SdbAtomReleaseInfo {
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
      string id = SdbCleanText(SdbGetDictString(row, "id"), 48);
      if (string.IsNullOrEmpty(id)) continue;
      prior.Items[id] = new SdbPriorItem {
       LatestVersion = SdbCleanText(SdbGetDictString(row, "latest_version"), 36),
       ReleasedAt = SdbNormalizeIsoTimestamp(SdbGetDictString(row, "released_at"))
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

 static SdbSourceStatus BuildSdbSourceStatus(
  string key,
  string labelPrefix,
  string defaultUrl,
  Dictionary<string, SdbAtomReleaseInfo> liveAtoms,
  SdbPriorCache prior) {
  SdbAtomReleaseInfo live = null;
  if (liveAtoms != null) liveAtoms.TryGetValue(key, out live);
  bool ok = live != null && live.Ok && !string.IsNullOrEmpty(live.Version);

  SdbAtomReleaseInfo prev = null;
  if (prior != null && prior.Sources != null) prior.Sources.TryGetValue(key, out prev);

  string ver = ok ? SdbCleanText(live.Version, 36) : (prev != null ? SdbCleanText(prev.Version, 36) : "");
  string relAt = ok ? SdbNormalizeIsoTimestamp(live.ReleasedAt) : (prev != null ? SdbNormalizeIsoTimestamp(prev.ReleasedAt) : "");
  string sUrl = ok ? SdbSanitizeHttpsUrl(live.ReleaseUrl) : (prev != null ? SdbSanitizeHttpsUrl(prev.ReleaseUrl) : "");
  if (string.IsNullOrEmpty(sUrl)) sUrl = defaultUrl;

  string detail = ok
   ? (labelPrefix + " " + ver)
   : (!string.IsNullOrEmpty(ver) ? ("Cached " + ver) : "");

  return new SdbSourceStatus {
   ok = ok,
   detail = SdbCleanText(detail, 48),
   version = ver,
   released_at = relAt,
   count = ok ? 1 : 0,
   url = sUrl
  };
 }

 static bool SdbResolveAtomVersion(
  string atomKey,
  Dictionary<string, SdbAtomReleaseInfo> liveAtoms,
  SdbPriorCache prior,
  out string version,
  out string releasedAt) {
  version = "";
  releasedAt = "";
  if (string.IsNullOrEmpty(atomKey)) return false;

  SdbAtomReleaseInfo liveRel = null;
  if (liveAtoms != null) liveAtoms.TryGetValue(atomKey, out liveRel);
  if (liveRel != null && liveRel.Ok && !string.IsNullOrEmpty(liveRel.Version)) {
   version = SdbCleanText(liveRel.Version, 36);
   releasedAt = SdbNormalizeIsoTimestamp(liveRel.ReleasedAt);
   return true;
  }

  SdbAtomReleaseInfo prevSrc = null;
  if (prior != null && prior.Sources != null && prior.Sources.TryGetValue(atomKey, out prevSrc) && !string.IsNullOrEmpty(prevSrc.Version)) {
   version = SdbCleanText(prevSrc.Version, 36);
   releasedAt = SdbNormalizeIsoTimestamp(prevSrc.ReleasedAt);
  }
  return false;
 }

 internal static string BuildServerlessDbRadarJson(
  Dictionary<string, SdbAtomReleaseInfo> liveAtoms,
  string vpsPricesRaw,
  string cdnStorageRaw,
  string existingCacheRaw,
  decimal usdCny) {
  var prior = ParseExistingServerlessDbCache(existingCacheRaw);
  decimal safeFx = ClampServerlessDbUsdCny(usdCny);

  var srcNeon = BuildSdbSourceStatus("neon_atom", "Neon", "https://github.com/neondatabase/neon/releases", liveAtoms, prior);
  var srcSupabase = BuildSdbSourceStatus("supabase_atom", "Supabase CLI", "https://github.com/supabase/cli/releases", liveAtoms, prior);
  var srcTurso = BuildSdbSourceStatus("turso_atom", "Turso libSQL", "https://github.com/tursodatabase/libsql/releases", liveAtoms, prior);
  var srcPocketBase = BuildSdbSourceStatus("pocketbase_atom", "PocketBase", "https://github.com/pocketbase/pocketbase/releases", liveAtoms, prior);
  var srcCnpg = BuildSdbSourceStatus("cnpg_atom", "CloudNativePG", "https://github.com/cloudnative-pg/cloudnative-pg/releases", liveAtoms, prior);

  int liveFeedsOk = (srcNeon.ok ? 1 : 0)
   + (srcSupabase.ok ? 1 : 0)
   + (srcTurso.ok ? 1 : 0)
   + (srcPocketBase.ok ? 1 : 0)
   + (srcCnpg.ok ? 1 : 0);

  // All-source failure guard: return null to preserve existing cache untouched.
  if (liveFeedsOk == 0) {
   return null;
  }

  var vpsBench = ParseServerlessDbVpsBenchmarks(vpsPricesRaw, safeFx);
  var walBench = ParseServerlessDbWalStorageBenchmark(cdnStorageRaw, safeFx);

  SdbPricingParams auroraPricing = null;
  for (int i = 0; i < sdbCatalog.Length; i++) {
   if (string.Equals(sdbCatalog[i].Id, "aws-aurora-serverless-v2", StringComparison.Ordinal)) {
    auroraPricing = sdbCatalog[i].Pricing;
    break;
   }
  }
  decimal auroraBaselineCny = ComputeServerlessDbMonthlyCny(
   auroraPricing, "cloud",
   SdbBaselineStorageGb, SdbBaselineActiveHours, SdbBaselineRowOpsM, SdbBaselineBranches,
   safeFx, vpsBench.Vps2C4GCnyMo, vpsBench.Vps4C8GCnyMo, vpsBench.Vps8C16GCnyMo, walBench.CnyGbMo);

  var items = new List<SdbCatalogItem>(sdbCatalog.Length);
  int serverlessCnt = 0;
  int edgeCnt = 0;
  int selfhostCnt = 0;
  int zeroRowTaxCnt = 0;
  decimal maxSavedCny = 0m;

  for (int i = 0; i < sdbCatalog.Length; i++) {
   var spec = sdbCatalog[i];
   string safeUrl = SdbSanitizeHttpsUrl(spec.Url);
   if (string.IsNullOrEmpty(safeUrl)) continue;

   SdbPriorItem priorItem = null;
   prior.Items.TryGetValue(spec.Id, out priorItem);

   string latestVer = "";
   string releasedAt = "";
   bool sourceMatched = false;

   if (!string.IsNullOrEmpty(spec.AtomKey)) {
    string v1, d1;
    bool ok1 = SdbResolveAtomVersion(spec.AtomKey, liveAtoms, prior, out v1, out d1);
    sourceMatched = ok1;
    if (!string.IsNullOrEmpty(v1)) {
     latestVer = v1;
     releasedAt = d1;
    } else if (priorItem != null && !string.IsNullOrEmpty(priorItem.LatestVersion)) {
     latestVer = SdbCleanText(priorItem.LatestVersion, 36);
     releasedAt = SdbNormalizeIsoTimestamp(priorItem.ReleasedAt);
    }
   }

   decimal estCny = ComputeServerlessDbMonthlyCny(
    spec.Pricing, spec.VpsTier,
    SdbBaselineStorageGb, SdbBaselineActiveHours, SdbBaselineRowOpsM, SdbBaselineBranches,
    safeFx, vpsBench.Vps2C4GCnyMo, vpsBench.Vps4C8GCnyMo, vpsBench.Vps8C16GCnyMo, walBench.CnyGbMo);

   decimal savedCny = string.Equals(spec.Id, "aws-aurora-serverless-v2", StringComparison.Ordinal)
    ? 0m
    : SdbRoundClean(auroraBaselineCny - estCny, 2);
   if (savedCny < 0m) savedCny = 0m;

   if (string.Equals(spec.Track, SdbTrackServerlessPg, StringComparison.Ordinal)) serverlessCnt++;
   else if (string.Equals(spec.Track, SdbTrackEdgeSqlite, StringComparison.Ordinal)) edgeCnt++;
   else if (string.Equals(spec.Track, SdbTrackSelfHost, StringComparison.Ordinal)) selfhostCnt++;

   if (spec.ZeroRowTax) zeroRowTaxCnt++;
   if (savedCny > maxSavedCny) maxSavedCny = savedCny;

   items.Add(new SdbCatalogItem {
    id = spec.Id,
    name = spec.Name,
    track = spec.Track,
    billing_model = SdbCleanText(spec.BillingModel, 60),
    license = SdbCleanText(spec.License, 22),
    free_tier = SdbCleanText(spec.FreeTier, 58),
    selfhost_capable = spec.SelfhostCapable,
    zero_row_tax = spec.ZeroRowTax,
    vps_tier = SdbCleanText(spec.VpsTier, 12),
    est_cny_baseline = estCny,
    vs_assassin_saved_cny = savedCny,
    pricing_params = spec.Pricing,
    latest_version = latestVer,
    released_at = releasedAt,
    source_matched = sourceMatched,
    quick_cmd = SdbCleanText(spec.QuickCmd, 128),
    pitfall_note = SdbCleanText(spec.PitfallNote, 68),
    url = safeUrl
   });
  }

  string nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  var payload = new SdbRadarPayload {
   updated_at = nowIso,
   fx_usd_cny = safeFx,
   sources = new SdbSources {
    neon_atom = srcNeon,
    supabase_atom = srcSupabase,
    turso_atom = srcTurso,
    pocketbase_atom = srcPocketBase,
    cnpg_atom = srcCnpg
   },
   benchmarks = new SdbBenchmarks {
    vps_2c4g_cny_mo = vpsBench.Vps2C4GCnyMo,
    vps_2c4g_label = vpsBench.Vps2C4GLabel,
    vps_4c8g_cny_mo = vpsBench.Vps4C8GCnyMo,
    vps_4c8g_label = vpsBench.Vps4C8GLabel,
    vps_8c16g_cny_mo = vpsBench.Vps8C16GCnyMo,
    vps_8c16g_label = vpsBench.Vps8C16GLabel,
    wal_storage_cny_gb_mo = walBench.CnyGbMo,
    wal_storage_usd_gb_mo = walBench.UsdGbMo,
    wal_storage_label = walBench.Label,
    baseline_storage_gb = SdbBaselineStorageGb,
    baseline_active_hours = SdbBaselineActiveHours,
    baseline_row_ops_m = SdbBaselineRowOpsM,
    baseline_branches = SdbBaselineBranches,
    aurora_floor_baseline_cny = auroraBaselineCny,
    basis_note = "基准：25GB 存储 × 8h/日活跃 × 5亿行读写 × 5 预览分支，联动实盘 NVMe VPS 与零出站 R2/B2 WAL 备份"
   },
   summary = new SdbSummary {
    total = items.Count,
    serverless_count = serverlessCnt,
    edge_count = edgeCnt,
    selfhost_count = selfhostCnt,
    zero_row_tax_count = zeroRowTaxCnt,
    live_feeds_ok = liveFeedsOk,
    live_feeds_total = 5,
    max_saved_cny_baseline = SdbRoundClean(maxSavedCny, 2)
   },
   items = items
  };

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  // Progressive trimmer to hard-cap UTF-8 no BOM output <= 26,624 bytes
  if (utf8NoBom.GetByteCount(serialized) > SdbMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = SdbCleanText(payload.items[i].pitfall_note, 46);
    payload.items[i].billing_model = SdbCleanText(payload.items[i].billing_model, 42);
    payload.items[i].free_tier = SdbCleanText(payload.items[i].free_tier, 40);
    payload.items[i].quick_cmd = SdbCleanText(payload.items[i].quick_cmd, 86);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > SdbMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = SdbCleanText(payload.items[i].pitfall_note, 26);
    payload.items[i].billing_model = SdbCleanText(payload.items[i].billing_model, 30);
    payload.items[i].free_tier = SdbCleanText(payload.items[i].free_tier, 28);
    payload.items[i].quick_cmd = SdbCleanText(payload.items[i].quick_cmd, 60);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > SdbMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = "";
    payload.items[i].free_tier = SdbCleanText(payload.items[i].free_tier, 20);
    payload.items[i].quick_cmd = SdbCleanText(payload.items[i].quick_cmd, 44);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > SdbMaxPayloadBytes) {
   return null;
  }

  return serialized;
 }

 static async Task<string> ReadSdbBoundedStringAsync(HttpResponseMessage resp, int maxBytes, CancellationToken ct) {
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

 static async Task<string> FetchSdbAtomAsync(HttpClient primary, HttpClient fallback, string url) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(SdbSourceTimeoutSeconds))) {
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
        attemptCts.CancelAfter(TimeSpan.FromSeconds(SdbPrimaryAttemptSeconds));
       }
       using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, "application/atom+xml,application/xml,text/xml;q=0.9,*/*;q=0.8", attemptCts.Token)) {
        if (!resp.IsSuccessStatusCode) {
         if (hasFallback) continue;
         return null;
        }
        return await ReadSdbBoundedStringAsync(resp, SdbMaxResponseBytes, attemptCts.Token);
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

 static string ReadSdbOptionalFile(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   string content = ReadTextReadOnlyShared(path);
   return IsLikelyValidJson(content) ? content : null;
  } catch (Exception) {
   return null;
  }
 }

 internal static async Task<string> BuildServerlessDbRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  string vpsRaw = null;
  string cdnRaw = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = ReadSdbOptionalFile(Path.Combine(cacheDir, "live-serverless-db.json"));
   vpsRaw = ReadSdbOptionalFile(Path.Combine(cacheDir, "live-vps-prices.json"));
   cdnRaw = ReadSdbOptionalFile(Path.Combine(cacheDir, "live-cdn-storage.json"));
  }
  decimal usdCny = ReadServerlessDbUsdCny(cacheDir);

  var liveAtoms = new Dictionary<string, SdbAtomReleaseInfo>(8, StringComparer.OrdinalIgnoreCase);
  var atomSync = new object();

  var endpoints = new Tuple<string, string, string>[] {
   Tuple.Create("neon_atom", SdbNeonAtomUrl, "neondatabase/neon"),
   Tuple.Create("supabase_atom", SdbSupabaseAtomUrl, "supabase/cli"),
   Tuple.Create("turso_atom", SdbTursoAtomUrl, "tursodatabase/libsql"),
   Tuple.Create("pocketbase_atom", SdbPocketBaseAtomUrl, "pocketbase/pocketbase"),
   Tuple.Create("cnpg_atom", SdbCnpgAtomUrl, "cloudnative-pg/cloudnative-pg")
  };

  using (var gate = new SemaphoreSlim(SdbConcurrency, SdbConcurrency)) {
   var tasks = new List<Task>(endpoints.Length);
   for (int i = 0; i < endpoints.Length; i++) {
    var ep = endpoints[i];
    tasks.Add(RunThrottledAsync(gate, async () => {
     string xmlRaw = await FetchSdbAtomAsync(primary, fallback, ep.Item2);
     if (!string.IsNullOrWhiteSpace(xmlRaw)) {
      var parsed = await Task.Run(() => ParseServerlessDbReleaseAtom(xmlRaw, ep.Item3));
      lock (atomSync) {
       liveAtoms[ep.Item1] = parsed;
      }
     }
    }));
   }
   await Task.WhenAll(tasks);
  }

  return await Task.Run(() => BuildServerlessDbRadarJson(liveAtoms, vpsRaw, cdnRaw, existingRaw, usdCny));
 }

 internal static void SaveServerlessDbCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid serverless-db radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > SdbMaxPayloadBytes) {
   throw new InvalidDataException("Serverless DB radar cache exceeds 26624 byte limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  Directory.CreateDirectory(cacheDir);
  string livePath = Path.Combine(cacheDir, "live-serverless-db.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncServerlessDbRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-serverless-db.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, ServerlessDbTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["serverless-db.jsonState"] = "ok";
    data["serverless-db.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
   }
   return;
  }

  try {
   string payload = await BuildServerlessDbRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > SdbMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["serverless-db.jsonState"] = "error"; }
    }
    return;
   }
   lock (serverlessDbSync) {
    SaveLiveCache("serverless-db.json", payload);
   }
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["serverless-db.jsonState"] = "error"; }
   }
  }
 }
}
