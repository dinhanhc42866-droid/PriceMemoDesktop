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
 // Serverless Redis, Message Queue & Realtime Pub/Sub Traps & Self-Host Radar (49th Engine)
 // ============================================================================

 internal static readonly TimeSpan QueueCacheAltTtl = TimeSpan.FromMinutes(360);

 const int QcaMaxPayloadBytes = 26624;
 const int QcaConcurrency = 4;
 const int QcaSourceTimeoutSeconds = 12;
 const int QcaPrimaryAttemptSeconds = 7;
 const int QcaMaxResponseBytes = 4 * 1024 * 1024;
 const int QcaMaxAtomEntries = 6;

 const decimal QcaFallbackUsdCny = 7.25m;
 const decimal QcaMinUsdCny = 6.0m;
 const decimal QcaMaxUsdCny = 8.5m;

 const decimal QcaFallbackVps2C4GUsdMo = 4.50m;
 const decimal QcaFallbackVps4C8GUsdMo = 8.50m;
 const decimal QcaFallbackVps8C16GUsdMo = 18.00m;
 const decimal QcaFallbackBackupUsdGbMo = 0.015m;

 // Baseline workload: 500M cmds/mo * 10 GB memory/stream * 10,000 peak WS conns * mixed workload
 const int QcaBaselineCmdsM = 500;
 const int QcaBaselineMemoryGb = 10;
 const int QcaBaselineWsConns = 10000;
 const string QcaBaselineWorkload = "mixed";

 const string QcaTrackRedisKv = "serverless_redis_kv";
 const string QcaTrackQueueStream = "message_queue_stream";
 const string QcaTrackRealtimeWs = "realtime_ws_pubsub";

 const string QcaModeSelfHostNvme = "selfhost_nvme";
 const string QcaModeCmdPayg = "cmd_payg";
 const string QcaModeMemoryEcpu = "memory_ecpu";
 const string QcaModeWsRealtime = "ws_realtime";

 const string QcaValkeyAtomUrl = "https://github.com/valkey-io/valkey/releases.atom";
 const string QcaDragonflyAtomUrl = "https://github.com/dragonflydb/dragonfly/releases.atom";
 const string QcaNatsAtomUrl = "https://github.com/nats-io/nats-server/releases.atom";
 const string QcaCentrifugoAtomUrl = "https://github.com/centrifugal/centrifugo/releases.atom";
 const string QcaBullmqAtomUrl = "https://github.com/taskforcesh/bullmq/releases.atom";

 readonly object queueCacheAltSync = new object();

 static readonly TimeSpan qcaRegexTimeout = TimeSpan.FromMilliseconds(500);

 static readonly Regex qcaUsdCnyHeadRegex = new Regex(
  @"""(?:usd_cny|fx_usd_cny)""\s*:\s*([0-9]+(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  qcaRegexTimeout);

 static readonly Regex qcaReleaseTagUrlRegex = new Regex(
  @"/releases/tag/([^?#]+)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  qcaRegexTimeout);

 static readonly Regex qcaAtomIdTagRegex = new Regex(
  @"Repository/\d+/(.+)$",
  RegexOptions.Compiled,
  qcaRegexTimeout);

 static readonly Regex qcaReleasedSuffixRegex = new Regex(
  @"[-_\s](?:released|release)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  qcaRegexTimeout);

 static readonly Regex qcaRollingTagRegex = new Regex(
  @"^(?:nightly|latest|edge|dev|main|master|continuous|canary|snapshot|alpha|beta|rc|b\d+)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  qcaRegexTimeout);

 static readonly Regex qcaPrereleaseTagRegex = new Regex(
  @"(?:-(?:alpha|beta|rc|pre|preview|canary|next|dev|snapshot|nightly|edge)(?:[.\-_]?\d*)?|\.dev\d*$|(?:^|[._-])(?:a|b|rc)[.\-_]?\d+$)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  qcaRegexTimeout);

 // Dragonfly internal tags (i2.2.2) or multi-language sub-SDK tags (vpy3.8.0, vphp2.1.3, vnet1.4.1, vex2.5.3)
 static readonly Regex qcaSecondaryTagRegex = new Regex(
  @"^(?:i\d+\.\d+|v(?:py|php|net|ex)\d+\.\d+)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  qcaRegexTimeout);

 static readonly Regex qcaSemverExtractRegex = new Regex(
  @"(?:^|[/@_ -]|v)(\d+\.\d+(?:\.\d+)?(?:-[0-9A-Za-z.-]+)?)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  qcaRegexTimeout);

 static readonly Regex qcaControlCharRegex = new Regex(
  @"[\r\n\t\x00-\x1F\x7F]+",
  RegexOptions.Compiled,
  qcaRegexTimeout);

 public sealed class QcaSourceStatus {
  public bool ok { get; set; }
  public string detail { get; set; }
  public string version { get; set; }
  public string released_at { get; set; }
  public int count { get; set; }
  public string url { get; set; }
 }

 public sealed class QcaSources {
  public QcaSourceStatus valkey_atom { get; set; }
  public QcaSourceStatus dragonfly_atom { get; set; }
  public QcaSourceStatus nats_atom { get; set; }
  public QcaSourceStatus centrifugo_atom { get; set; }
  public QcaSourceStatus bullmq_atom { get; set; }
 }

 public sealed class QcaBenchmarks {
  public decimal vps_2c4g_cny_mo { get; set; }
  public string vps_2c4g_label { get; set; }
  public decimal vps_4c8g_cny_mo { get; set; }
  public string vps_4c8g_label { get; set; }
  public decimal vps_8c16g_cny_mo { get; set; }
  public string vps_8c16g_label { get; set; }
  public decimal backup_per_gb_cny_mo { get; set; }
  public decimal backup_per_gb_usd_mo { get; set; }
  public string backup_storage_label { get; set; }
  public int baseline_cmds_m { get; set; }
  public int baseline_memory_gb { get; set; }
  public int baseline_ws_conns { get; set; }
  public string baseline_workload { get; set; }
  public decimal assassin_peak_baseline_cny { get; set; }
  public string assassin_peak_label { get; set; }
  public decimal best_selfhost_baseline_cny { get; set; }
  public decimal max_saved_baseline_cny { get; set; }
  public string basis_note { get; set; }
 }

 public sealed class QcaSummary {
  public int total { get; set; }
  public int redis_count { get; set; }
  public int queue_count { get; set; }
  public int ws_count { get; set; }
  public int selfhost_count { get; set; }
  public int zero_cmd_tax_count { get; set; }
  public int live_feeds_ok { get; set; }
  public int live_feeds_total { get; set; }
  public decimal max_saved_cny_baseline { get; set; }
 }

 public sealed class QcaPricingParams {
  public string mode { get; set; }
  public decimal base_usd_mo { get; set; }
  public decimal free_cmds_m { get; set; }
  public decimal cmd_usd_per_1m { get; set; }
  public decimal free_mem_gb { get; set; }
  public decimal mem_usd_gb_mo { get; set; }
  public decimal ecpu_usd_per_1m { get; set; }
  public int free_ws_conns { get; set; }
  public decimal ws_usd_per_1k_conn { get; set; }
  public decimal cmd_share_mixed { get; set; }
  public decimal cmd_share_kv { get; set; }
  public decimal cmd_share_ws { get; set; }
  public bool free_covers_base { get; set; }
 }

 public sealed class QcaCatalogItem {
  public string id { get; set; }
  public string name { get; set; }
  public string track { get; set; }
  public string billing_model { get; set; }
  public string license { get; set; }
  public string free_tier { get; set; }
  public bool selfhost_capable { get; set; }
  public bool zero_cmd_tax { get; set; }
  public bool is_assassin_ref { get; set; }
  public string vps_tier { get; set; }
  public decimal est_cny_baseline { get; set; }
  public decimal vs_assassin_saved_cny { get; set; }
  public QcaPricingParams pricing_params { get; set; }
  public string latest_version { get; set; }
  public string released_at { get; set; }
  public bool source_matched { get; set; }
  public string quick_cmd { get; set; }
  public string pitfall_note { get; set; }
  public string url { get; set; }
 }

 public sealed class QcaRadarPayload {
  public string updated_at { get; set; }
  public decimal fx_usd_cny { get; set; }
  public QcaSources sources { get; set; }
  public QcaBenchmarks benchmarks { get; set; }
  public QcaSummary summary { get; set; }
  public List<QcaCatalogItem> items { get; set; }
 }

 internal sealed class QcaAtomReleaseInfo {
  public bool Ok;
  public string Version;
  public string ReleasedAt;
  public string ReleaseUrl;
 }

 sealed class QcaPriorItem {
  public string LatestVersion;
  public string ReleasedAt;
 }

 sealed class QcaPriorCache {
  public Dictionary<string, QcaAtomReleaseInfo> Sources;
  public Dictionary<string, QcaPriorItem> Items;
 }

 internal sealed class QcaVpsBench {
  public decimal Vps2C4GCnyMo;
  public string Vps2C4GLabel;
  public decimal Vps4C8GCnyMo;
  public string Vps4C8GLabel;
  public decimal Vps8C16GCnyMo;
  public string Vps8C16GLabel;
 }

 internal sealed class QcaBackupBench {
  public decimal UsdGbMo;
  public decimal CnyGbMo;
  public string Label;
 }

 sealed class QcaCatalogSpec {
  public string Id;
  public string Name;
  public string Track;
  public string BillingModel;
  public string License;
  public string FreeTier;
  public bool SelfhostCapable;
  public bool ZeroCmdTax;
  public bool IsAssassinRef;
  public string VpsTier;
  public QcaPricingParams Pricing;
  public string AtomKey;
  public string QuickCmd;
  public string PitfallNote;
  public string Url;

  public QcaCatalogSpec(
   string id,
   string name,
   string track,
   string billingModel,
   string license,
   string freeTier,
   bool selfhostCapable,
   bool zeroCmdTax,
   bool isAssassinRef,
   string vpsTier,
   QcaPricingParams pricing,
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
   ZeroCmdTax = zeroCmdTax;
   IsAssassinRef = isAssassinRef;
   VpsTier = vpsTier;
   Pricing = pricing;
   AtomKey = atomKey;
   QuickCmd = quickCmd;
   PitfallNote = pitfallNote;
   Url = url;
  }
 }

 static QcaPricingParams MakeQcaPricing(
  string mode,
  decimal baseUsdMo,
  decimal freeCmdsM,
  decimal cmdUsdPer1M,
  decimal freeMemGb,
  decimal memUsdGbMo,
  decimal ecpuUsdPer1M,
  int freeWsConns,
  decimal wsUsdPer1kConn,
  decimal cmdShareMixed,
  decimal cmdShareKv,
  decimal cmdShareWs,
  bool freeCoversBase) {
  return new QcaPricingParams {
   mode = mode,
   base_usd_mo = QcaRoundClean(baseUsdMo, 2),
   free_cmds_m = QcaRoundClean(freeCmdsM, 2),
   cmd_usd_per_1m = QcaRoundClean(cmdUsdPer1M, 4),
   free_mem_gb = QcaRoundClean(freeMemGb, 2),
   mem_usd_gb_mo = QcaRoundClean(memUsdGbMo, 4),
   ecpu_usd_per_1m = QcaRoundClean(ecpuUsdPer1M, 4),
   free_ws_conns = freeWsConns,
   ws_usd_per_1k_conn = QcaRoundClean(wsUsdPer1kConn, 2),
   cmd_share_mixed = QcaRoundClean(cmdShareMixed, 3),
   cmd_share_kv = QcaRoundClean(cmdShareKv, 3),
   cmd_share_ws = QcaRoundClean(cmdShareWs, 3),
   free_covers_base = freeCoversBase
  };
 }

 static readonly QcaCatalogSpec[] qcaCatalog = {
  // ===== 1. serverless_redis_kv (7) =====
  new QcaCatalogSpec(
   "valkey-oss-selfhost",
   "Valkey OSS Self-Host (Linux 基金会 BSD-3 原生 Redis 平替)",
   QcaTrackRedisKv,
   "BSD-3 开源 $0 · 4C8G NVMe VPS 无限命令 · R2 快照备份",
   "BSD-3",
   "零命令税 · 100% 兼容 Redis 7.2 协议与集群/Streams",
   true, true, false, "4c8g",
   MakeQcaPricing(QcaModeSelfHostNvme, 0m, 0m, 0m, 0m, 0m, 0m, 0, 0m, 1m, 1m, 1m, false),
   "valkey_atom",
   "docker run -d --name valkey -p 6379:6379 -v valkey_data:/data valkey/valkey:9-alpine valkey-server --appendonly yes",
   "Redis 开源正统继承者，免商业许可风险且零命令税；生产请绑内网并开启 requirepass 与定期 RDB 归档",
   "https://github.com/valkey-io/valkey"),

  new QcaCatalogSpec(
   "dragonfly-selfhost",
   "DragonflyDB Self-Host (多线程零 GIL 极速内存平替)",
   QcaTrackRedisKv,
   "BSL 自建免费 $0 · 4C8G NVMe 单机顶多实例 Redis 集群",
   "BSL-1.1 (Self-Host Free)",
   "多线程共享无锁架构 · 单机百万 QPS · 内存省约 30%",
   true, true, false, "4c8g",
   MakeQcaPricing(QcaModeSelfHostNvme, 0m, 0m, 0m, 0m, 0m, 0m, 0, 0m, 1m, 1m, 1m, false),
   "dragonfly_atom",
   "docker run -d --name dragonfly --ulimit memlock=-1 -p 6379:6379 docker.dragonflydb.io/dragonflydb/dragonfly",
   "高并发缓存首选，吃满多核 CPU 且快照不 fork 翻倍内存；仅禁止对外直接转售托管数据库服务 (BSL)",
   "https://github.com/dragonflydb/dragonfly"),

  new QcaCatalogSpec(
   "keydb-oss-selfhost",
   "KeyDB OSS Self-Host (多线程 Active-Replica Redis 分支)",
   QcaTrackRedisKv,
   "BSD-3 开源 $0 · 4C8G NVMe VPS 支持多主双活与 FLASH 分级",
   "BSD-3",
   "原生多线程 I/O + 免费 Active-Replica 多活主主同步",
   true, true, false, "4c8g",
   MakeQcaPricing(QcaModeSelfHostNvme, 0m, 0m, 0m, 0m, 0m, 0m, 0, 0m, 1m, 1m, 1m, false),
   "",
   "docker run -d --name keydb -p 6379:6379 eqalpha/keydb keydb-server --server-threads 4 --appendonly yes",
   "老牌多线程兼容分支，内置多主复制免企业版授权；但近年社区更新放缓，新建集群优先 Valkey/Dragonfly",
   "https://github.com/Snapchat/KeyDB"),

  new QcaCatalogSpec(
   "garnet-dotnet-selfhost",
   "Garnet Self-Host (微软 .NET 高并发 RESP 缓存存储引擎)",
   QcaTrackRedisKv,
   "MIT 开源 $0 · 4C8G NVMe VPS 支持 RAM+NVMe 分层缓存",
   "MIT",
   "微软研究院开源 · 低延迟高吞吐 · 原生分层落盘大容量",
   true, true, false, "4c8g",
   MakeQcaPricing(QcaModeSelfHostNvme, 0m, 0m, 0m, 0m, 0m, 0m, 0, 0m, 1m, 1m, 1m, false),
   "",
   "docker run -d --name garnet -p 6379:6379 ghcr.io/microsoft/garnet --storage-tier --checkpointdir /data",
   ".NET / Windows / Linux 全平台丝滑兼容，大数据集可开 NVMe 存储分层省内存；Lua 脚本生态略弱于 Valkey",
   "https://github.com/microsoft/garnet"),

  new QcaCatalogSpec(
   "upstash-redis-payg",
   "Upstash Redis Pay-as-You-Go ($0.2/100K 命令刺客对照)",
   QcaTrackRedisKv,
   "PayG $0.20/100K 命令($2/1M) + $0.25/GB · 高频轮询刺客",
   "Commercial Serverless",
   "Free 500K 命令/月 + 256MB · HTTP REST 直连边缘函数",
   false, false, true, "edge",
   MakeQcaPricing(QcaModeCmdPayg, 0m, 0.5m, 2.00m, 0.25m, 0.25m, 0m, 0, 0m, 1.0m, 1.25m, 0.65m, false),
   "",
   "npm i @upstash/redis && curl -s https://api.upstash.com/v2/redis/databases",
   "典型命令税刺客：5亿次命令 PayG 账单直冲 $1000/月！高频队列或热缓存务必切 Fixed 封顶或改自建 Valkey",
   "https://upstash.com/pricing/redis"),

  new QcaCatalogSpec(
   "redis-cloud-pro",
   "Redis Cloud Flex/Pro (托管内存阶梯刺客对照)",
   QcaTrackRedisKv,
   "Pro 按内存与吞吐阶梯约 $22/GB/月 + 基座 · 托管溢价高",
   "Commercial Cloud",
   "Free 30MB 体验库 · 全托管 HA 与自动故障转移",
   false, false, true, "cloud",
   MakeQcaPricing(QcaModeMemoryEcpu, 7m, 0m, 0m, 0m, 22.0m, 0.025m, 0, 0m, 1.0m, 1.2m, 0.8m, false),
   "",
   "redis-cli -u redis://default:<PASS>@redis-12345.c1.us-east-1.ec2.redns.redis-cloud.com:12345",
   "托管省心但按 GB 阶梯定价昂贵：10GB-50GB 生产内存月账单可达自建 NVMe Valkey/Dragonfly 的 15-40 倍",
   "https://redis.io/pricing/"),

  new QcaCatalogSpec(
   "aws-elasticache-serverless",
   "AWS ElastiCache Serverless ($0.125/GB-hr + ECPU 刺客)",
   QcaTrackRedisKv,
   "$0.125/GB-hr ($90/GB/月) + $0.0034/1M ECPU · 最小 1GB",
   "Commercial Cloud",
   "无永久免费层 · 1GB 空载起步即 $90/月 (¥600+)",
   false, false, true, "cloud",
   MakeQcaPricing(QcaModeMemoryEcpu, 0m, 0m, 0m, 0m, 90.0m, 0.0102m, 0, 0m, 1.0m, 1.2m, 0.8m, false),
   "",
   "aws elasticache create-serverless-cache --serverless-cache-name prod --engine valkey",
   "头号内存时长刺客：$0.125/GB-hr 折合每 GB $90/月，10GB 哪怕几乎无请求也要 $900+/月，自建省 98%+",
   "https://aws.amazon.com/elasticache/pricing/"),

  // ===== 2. message_queue_stream (7) =====
  new QcaCatalogSpec(
   "nats-jetstream-selfhost",
   "NATS JetStream Self-Host (10MB 单二进制零税消息流)",
   QcaTrackQueueStream,
   "Apache-2.0 开源 $0 · 2C4G NVMe 单二进制跑 KV+队列+流",
   "Apache-2.0",
   "CNCF 毕业项目 · 零依赖 10MB 可执行文件 · 亚毫秒延迟",
   true, true, false, "2c4g",
   MakeQcaPricing(QcaModeSelfHostNvme, 0m, 0m, 0m, 0m, 0m, 0m, 0, 0m, 1m, 1m, 1m, false),
   "nats_atom",
   "docker run -d --name nats -p 4222:4222 -p 8222:8222 -v nats_js:/data nats:latest -js -sd /data",
   "极致轻量化王炸：2C4G 轻松扛数十万 msg/s，自带 JetStream 持久化/KV/对象存储，彻底摆脱 SQS/MSK 账单",
   "https://github.com/nats-io/nats-server"),

  new QcaCatalogSpec(
   "bullmq-valkey-selfhost",
   "BullMQ + Valkey Self-Host (Node/TS 分布式任务队列零税)",
   QcaTrackQueueStream,
   "MIT/BSD-3 开源 $0 · 4C8G NVMe VPS 零命令税跑亿级任务",
   "MIT / BSD-3",
   "原生延迟任务/重试/速率限制/父子流编排 · 零按条收费",
   true, true, false, "4c8g",
   MakeQcaPricing(QcaModeSelfHostNvme, 0m, 0m, 0m, 0m, 0m, 0m, 0, 0m, 1m, 1m, 1m, false),
   "bullmq_atom",
   "npm i bullmq ioredis && docker run -d --name valkey-mq -p 6379:6379 valkey/valkey:9-alpine --appendonly yes",
   "避坑关键：BullMQ 内部高频执行 Lua/轮询，切忌直连 Upstash PayG 否则月账单爆表，务必配自建 Valkey！",
   "https://github.com/taskforcesh/bullmq"),

  new QcaCatalogSpec(
   "rabbitmq-quorum-selfhost",
   "RabbitMQ Quorum Self-Host (AMQP/Streams 经典高可靠队列)",
   QcaTrackQueueStream,
   "MPL-2.0 开源 $0 · 4C8G NVMe VPS 零请求税 · 死信/路由全能",
   "MPL-2.0",
   "内置 Web 管理台 · Quorum Raft 队列 + Streams 百万吞吐",
   true, true, false, "4c8g",
   MakeQcaPricing(QcaModeSelfHostNvme, 0m, 0m, 0m, 0m, 0m, 0m, 0, 0m, 1m, 1m, 1m, false),
   "",
   "docker run -d --name rabbitmq -p 5672:5672 -p 15672:15672 rabbitmq:4-management-alpine",
   "复杂 Exchange 路由与延迟重试最稳选型；高堆积场景请用 Quorum/Stream 队列并限制单队列长度防内存告警",
   "https://www.rabbitmq.com/"),

  new QcaCatalogSpec(
   "redpanda-selfhost",
   "Redpanda Self-Host (C++ 无 JVM Kafka 协议零税平替)",
   QcaTrackQueueStream,
   "BSL 自建免费 $0 · 8C16G NVMe VPS 兼容 Kafka 免 ZooKeeper",
   "BSL-1.1 (Self-Host Free)",
   "单二进制 C++ Seastar 引擎 · 零 JVM GC 抖动 · 低延迟流",
   true, true, false, "8c16g",
   MakeQcaPricing(QcaModeSelfHostNvme, 0m, 0m, 0m, 0m, 0m, 0m, 0, 0m, 1m, 1m, 1m, false),
   "",
   "docker run -d --name redpanda -p 9092:9092 -p 9644:9644 redpandadata/redpanda:latest redpanda start --smp 4 --memory 8G",
   "比 AWS MSK Serverless 省 95%+ 且免运维 JVM；生产需配 XFS/NVMe 磁盘并注意 BSL 商业转售条款",
   "https://github.com/redpanda-data/redpanda"),

  new QcaCatalogSpec(
   "rocketmq-kafka-kraft-selfhost",
   "Apache RocketMQ / Kafka KRaft Self-Host (金融级高吞吐流)",
   QcaTrackQueueStream,
   "Apache-2.0 开源 $0 · 8C16G NVMe VPS 无分区税与流量税",
   "Apache-2.0",
   "Kafka 4.0 纯 KRaft 去 ZK / RocketMQ 原生事务与定时消息",
   true, true, false, "8c16g",
   MakeQcaPricing(QcaModeSelfHostNvme, 0m, 0m, 0m, 0m, 0m, 0m, 0, 0m, 1m, 1m, 1m, false),
   "",
   "docker run -d --name kafka-kraft -p 9092:9092 -e KAFKA_NODE_ID=1 -e KAFKA_PROCESS_ROLES=broker,controller apache/kafka:latest",
   "超大吞吐与事件溯源工业标准，无云厂商每分区每小时与跨 AZ 出站税；单机建议 8C16G 起步预留 PageCache",
   "https://kafka.apache.org/"),

  new QcaCatalogSpec(
   "upstash-qstash-kafka",
   "Upstash QStash / Workflow Serverless (商业按消息对照)",
   QcaTrackQueueStream,
   "PayG $1/100K ($10/1M) 或队列等效 $0.60/1M + $0.25/GB",
   "Commercial Serverless",
   "Free 500 消息/日 · HTTP Webhook 零连接池自动重试",
   false, false, true, "edge",
   MakeQcaPricing(QcaModeCmdPayg, 0m, 0.5m, 0.60m, 1m, 0.25m, 0m, 0, 0m, 1.0m, 0.6m, 0.8m, false),
   "",
   "curl -X POST https://qstash.upstash.io/v2/publish/https://example.com/hook -H \"Authorization: Bearer <TOKEN>\"",
   "轻量 Serverless Webhook 极顺手，但亿级消息或高频重试场景单价偏高，批量事件流宜切 NATS/BullMQ 自建",
   "https://upstash.com/pricing/qstash"),

  new QcaCatalogSpec(
   "aws-sqs-msk-serverless",
   "AWS SQS / Amazon MSK Serverless (商业高税对照)",
   QcaTrackQueueStream,
   "MSK 集群底座 $0.75/hr($540/月) + SQS $0.40/1M + 存储/流量",
   "Commercial Cloud",
   "SQS 含 1M 免费请求/月 · MSK Serverless 无免费层起步 $540",
   false, false, true, "cloud",
   MakeQcaPricing(QcaModeCmdPayg, 540m, 1m, 0.40m, 0m, 0.10m, 0m, 0, 0m, 1.0m, 0.75m, 0.85m, false),
   "",
   "aws sqs create-queue --queue-name jobs-prod && aws msk create-cluster-v2 --cluster-name stream-sls",
   "MSK Serverless 仅空闲集群底座就达 $540/月，另收每分区小时费与跨区流量费；SQS 高频短轮询也会触发高额请求税",
   "https://aws.amazon.com/msk/pricing/"),

  // ===== 3. realtime_ws_pubsub (6) =====
  new QcaCatalogSpec(
   "centrifugo-selfhost",
   "Centrifugo Self-Host (Go 高并发百万 WS 连接推送引擎)",
   QcaTrackRealtimeWs,
   "Apache-2.0 开源 $0 · 2C4G NVMe VPS 零连接分钟税/消息税",
   "Apache-2.0",
   "单机 Go 轻松撑数万-数十万并发 WS/SSE · 对接任意后端",
   true, true, false, "2c4g",
   MakeQcaPricing(QcaModeSelfHostNvme, 0m, 0m, 0m, 0m, 0m, 0m, 0, 0m, 1m, 1m, 1m, false),
   "centrifugo_atom",
   "docker run -d --name centrifugo -p 8000:8000 -v ./config.json:/centrifugo/config.json centrifugo/centrifugo:v6",
   "Ably/Pusher 终极开源平替：零消息税零连接分钟税，自带 Presence/历史回放/GRPC 接口，2C4G 月费不到 ¥30",
   "https://github.com/centrifugal/centrifugo"),

  new QcaCatalogSpec(
   "soketi-selfhost",
   "Soketi Self-Host (Pusher 协议零代码迁移开源平替)",
   QcaTrackRealtimeWs,
   "MIT 开源 $0 · 2C4G NVMe VPS 极速 C++ uWebSockets.js 内核",
   "MIT",
   "100% 兼容 Pusher SDK 与 Laravel Echo · 改 Endpoint 即省 99%",
   true, true, false, "2c4g",
   MakeQcaPricing(QcaModeSelfHostNvme, 0m, 0m, 0m, 0m, 0m, 0m, 0, 0m, 1m, 1m, 1m, false),
   "",
   "docker run -d --name soketi -p 6001:6001 -e SOKETI_DEFAULT_APP_ID=app -e SOKETI_DEFAULT_APP_KEY=key quay.io/soketi/soketi:1.6-16-debian",
   "已有 Pusher 客户端零改造成本平移；生产需调高 Linux ulimit -n 文件描述符上限并配 Nginx/Caddy WSS 反代",
   "https://github.com/soketi/soketi"),

  new QcaCatalogSpec(
   "ably-realtime",
   "Ably Realtime (消息 + 连接分钟双向刺客对照)",
   QcaTrackRealtimeWs,
   "Standard $29起 + $2.50/1M 消息 + $1/1M 连接分钟(约$21.6/千并发)",
   "Commercial Realtime",
   "Free 6M 消息/月 + 200 峰值并发 · 全球多区低延迟 SLA",
   false, false, true, "cloud",
   MakeQcaPricing(QcaModeWsRealtime, 29m, 6m, 2.50m, 0m, 0m, 0m, 200, 21.60m, 0.15m, 0.04m, 1.00m, true),
   "",
   "npm i ably && node -e \"const Ably=require('ably');console.log(typeof Ably.Realtime)\"",
   "典型双向计费刺客：挂机不发消息照收连接分钟费，广播群聊时 1 条消息×1万在线直接放大成 1万条计费消息！",
   "https://ably.com/pricing"),

  new QcaCatalogSpec(
   "pusher-channels-pro",
   "Pusher Channels Pro/Scale (并发阶梯商业刺客对照)",
   QcaTrackRealtimeWs,
   "Pro $99(2K并发) -> Scale $499+(1万并发) + 每增1K并发约$45",
   "Commercial Realtime",
   "Sandbox 免费 100 并发 + 20万消息/日 · 上手最简",
   false, false, true, "cloud",
   MakeQcaPricing(QcaModeWsRealtime, 99m, 30m, 1.50m, 0m, 0m, 0m, 2000, 45.00m, 0.15m, 0.04m, 1.00m, true),
   "",
   "npm i pusher pusher-js",
   "并发连接阶梯跃升剧烈：从 2K 涨到 1万-5万并发月费飙至 $499-$2200+，用 Soketi 兼容协议自建可立省 98%",
   "https://pusher.com/channels/pricing/"),

  new QcaCatalogSpec(
   "livekit-partykit-cf-do",
   "LiveKit / PartyKit Cloudflare DO (按请求+连接时长对照)",
   QcaTrackRealtimeWs,
   "DO $5起 + $0.15/1M 请求 + 休眠连接/时长约 $12/千并发",
   "Commercial Edge / Apache-2.0",
   "CF Workers/DO Hibernation 显著降空闲时长费 · 边缘低延迟",
   false, false, false, "edge",
   MakeQcaPricing(QcaModeWsRealtime, 5m, 1m, 0.15m, 1m, 0.20m, 0m, 100, 12.00m, 0.20m, 0.10m, 1.00m, false),
   "",
   "npx partykit init && npx partykit deploy",
   "CF DO WebSocket Hibernation 比 Ably/Pusher 便宜很多；但高频亿级广播或音视频流量仍建议自建 LiveKit/Centrifugo",
   "https://developers.cloudflare.com/durable-objects/platform/pricing/"),

  new QcaCatalogSpec(
   "supabase-realtime-selfhost",
   "Supabase Realtime Self-Host (Elixir 广播 + PG CDC 订阅)",
   QcaTrackRealtimeWs,
   "Apache-2.0 开源 $0 · 4C8G NVMe VPS 无并发与消息条数限制",
   "Apache-2.0",
   "基于 Elixir/BEAM 虚拟机 · 原生 Broadcast / Presence / DB 变更监听",
   true, true, false, "4c8g",
   MakeQcaPricing(QcaModeSelfHostNvme, 0m, 0m, 0m, 0m, 0m, 0m, 0, 0m, 1m, 1m, 1m, false),
   "",
   "docker run -d --name supabase-realtime -p 4000:4000 -e PORT=4000 -e DB_HOST=pg supabase/realtime:latest",
   "已用 PostgreSQL 时的天然实时推送方案：Broadcast 模式免查库直推，但 PG Changes 监听高写表需控制订阅粒度",
   "https://github.com/supabase/realtime")
 };

 internal static decimal ClampQueueCacheUsdCny(decimal rawRate) {
  if (rawRate <= 0m) return QcaFallbackUsdCny;
  if (rawRate < QcaMinUsdCny) return QcaMinUsdCny;
  if (rawRate > QcaMaxUsdCny) return QcaMaxUsdCny;
  return QcaRoundClean(rawRate, 4);
 }

 static decimal QcaRoundClean(decimal value, int decimals) {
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

 static string QcaCleanText(string raw, int maxLen) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  string s;
  try {
   s = qcaControlCharRegex.Replace(raw, " ").Trim();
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

 static bool QcaTryParseDecimal(object raw, out decimal value) {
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

 static string QcaGetDictString(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return "";
  return Convert.ToString(obj, CultureInfo.InvariantCulture) ?? "";
 }

 static bool QcaGetDictBool(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return false;
  if (obj is bool) return (bool)obj;
  string s = Convert.ToString(obj, CultureInfo.InvariantCulture);
  return string.Equals(s, "true", StringComparison.OrdinalIgnoreCase);
 }

 internal static string QcaSanitizeHttpsUrl(string rawUrl) {
  if (string.IsNullOrWhiteSpace(rawUrl)) return "";
  Uri parsed;
  if (Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out parsed) && IsSafeHttpsUri(parsed)) {
   return parsed.AbsoluteUri;
  }
  return "";
 }

 static string QcaNormalizeIsoTimestamp(string raw) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  DateTimeOffset dt;
  if (DateTimeOffset.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt)) {
   return dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  }
  return QcaCleanText(raw, 24);
 }

 static bool QcaTryReadUsdCnyFromFxFile(string path, out decimal rate) {
  rate = 0m;
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
  try {
   string raw = ReadTextReadOnlyShared(path);
   if (!IsLikelyValidJson(raw)) return false;
   var root = Codec().DeserializeObject(raw) as Dictionary<string, object>;
   if (root == null) return false;

   object topObj;
   decimal parsed;
   if (root.TryGetValue("usd_cny", out topObj) && QcaTryParseDecimal(topObj, out parsed)) {
    if (parsed >= QcaMinUsdCny && parsed <= QcaMaxUsdCny) {
     rate = QcaRoundClean(parsed, 4);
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
      if (!string.Equals(QcaGetDictString(cur, "code").Trim(), "USD", StringComparison.OrdinalIgnoreCase)) continue;
      object cnyObj;
      if (cur.TryGetValue("cny_per_unit", out cnyObj) && QcaTryParseDecimal(cnyObj, out parsed)) {
       if (parsed >= QcaMinUsdCny && parsed <= QcaMaxUsdCny) {
        rate = QcaRoundClean(parsed, 4);
        return true;
       }
      }
      object upcObj;
      decimal upc;
      if (cur.TryGetValue("units_per_cny", out upcObj) && QcaTryParseDecimal(upcObj, out upc) && upc > 0.05m) {
       decimal inv = 1m / upc;
       if (inv >= QcaMinUsdCny && inv <= QcaMaxUsdCny) {
        rate = QcaRoundClean(inv, 4);
        return true;
       }
      }
     }
    }
   }
  } catch (Exception) { }
  return false;
 }

 static bool QcaTryReadUsdCnyFromHead(string path, out decimal rate) {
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
    var m = qcaUsdCnyHeadRegex.Match(head);
    decimal parsed;
    if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)) {
     if (parsed >= QcaMinUsdCny && parsed <= QcaMaxUsdCny) {
      rate = QcaRoundClean(parsed, 4);
      return true;
     }
    }
   } catch (RegexMatchTimeoutException) { }
  } catch (Exception) { }
  return false;
 }

 internal static decimal ReadQueueCacheUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return QcaFallbackUsdCny;
  decimal rate;
  if (QcaTryReadUsdCnyFromFxFile(Path.Combine(cacheDir, "live-fx-payment.json"), out rate)) {
   return rate;
  }
  if (QcaTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-cdn-storage.json"), out rate)) {
   return rate;
  }
  if (QcaTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-serverless-db.json"), out rate)) {
   return rate;
  }
  return QcaFallbackUsdCny;
 }

 internal static QcaVpsBench ParseQueueCacheVpsBenchmarks(string vpsRaw, decimal usdCny) {
  decimal safeFx = ClampQueueCacheUsdCny(usdCny);
  var result = new QcaVpsBench {
   Vps2C4GCnyMo = QcaRoundClean(QcaFallbackVps2C4GUsdMo * safeFx, 2),
   Vps2C4GLabel = "2C4G NVMe VPS 基准",
   Vps4C8GCnyMo = QcaRoundClean(QcaFallbackVps4C8GUsdMo * safeFx, 2),
   Vps4C8GLabel = "4C8G NVMe VPS 基准",
   Vps8C16GCnyMo = QcaRoundClean(QcaFallbackVps8C16GUsdMo * safeFx, 2),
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
    if (!row.TryGetValue("price_usd_month", out pObj) || !QcaTryParseDecimal(pObj, out priceUsd) || priceUsd <= 0.2m) continue;
    if (!row.TryGetValue("vcpu", out cObj) || !QcaTryParseDecimal(cObj, out vcpu) || vcpu < 2m) continue;
    if (!row.TryGetValue("ram_gb", out rObj) || !QcaTryParseDecimal(rObj, out ramGb) || ramGb < 4m) continue;

    string stType = QcaGetDictString(row, "storage_type").Trim().ToLowerInvariant();
    bool isNvme = string.Equals(stType, "nvme", StringComparison.Ordinal);

    string prov = QcaCleanText(QcaGetDictString(row, "provider"), 20);
    string plan = QcaCleanText(QcaGetDictString(row, "plan"), 24);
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
    result.Vps2C4GCnyMo = QcaRoundClean(best2 * safeFx, 2);
    result.Vps2C4GLabel = QcaCleanText(lbl2, 44);
   }
   if (best4 < decimal.MaxValue) {
    result.Vps4C8GCnyMo = QcaRoundClean(best4 * safeFx, 2);
    result.Vps4C8GLabel = QcaCleanText(lbl4, 44);
   }
   if (best8 < decimal.MaxValue) {
    result.Vps8C16GCnyMo = QcaRoundClean(best8 * safeFx, 2);
    result.Vps8C16GLabel = QcaCleanText(lbl8, 44);
   }
  } catch (Exception) { }

  return result;
 }

 internal static QcaBackupBench ParseQueueCacheBackupBenchmark(string cdnStorageRaw, decimal usdCny) {
  decimal safeFx = ClampQueueCacheUsdCny(usdCny);
  var result = new QcaBackupBench {
   UsdGbMo = QcaFallbackBackupUsdGbMo,
   CnyGbMo = QcaRoundClean(QcaFallbackBackupUsdGbMo * safeFx, 4),
   Label = "Cloudflare R2 / B2 零出站快照备份"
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
    if (!QcaGetDictBool(row, "zero_egress")) continue;

    decimal storageUsd = 0m;
    decimal minUsd = 0m;
    object sObj, mObj;
    if (!row.TryGetValue("storage_usd_gb_mo", out sObj) || !QcaTryParseDecimal(sObj, out storageUsd) || storageUsd <= 0.0005m || storageUsd > 1.0m) {
     continue;
    }
    if (row.TryGetValue("min_monthly_usd", out mObj)) QcaTryParseDecimal(mObj, out minUsd);
    if (minUsd > 0m) continue;

    if (storageUsd < bestUsd) {
     bestUsd = storageUsd;
     string name = QcaCleanText(QcaGetDictString(row, "name"), 36);
     bestLabel = string.IsNullOrEmpty(name) ? QcaGetDictString(row, "id") : name;
    }
   }

   if (bestUsd < decimal.MaxValue) {
    result.UsdGbMo = QcaRoundClean(bestUsd, 4);
    result.CnyGbMo = QcaRoundClean(bestUsd * safeFx, 4);
    result.Label = QcaCleanText(bestLabel, 44);
   }
  } catch (Exception) { }

  return result;
 }

 internal static string NormalizeQcaWorkload(string workload) {
  if (string.Equals(workload, "kv_cache", StringComparison.OrdinalIgnoreCase)) return "kv_cache";
  if (string.Equals(workload, "ws_broadcast", StringComparison.OrdinalIgnoreCase)) return "ws_broadcast";
  return QcaBaselineWorkload;
 }

 internal static decimal ComputeQueueCacheMonthlyCny(
  QcaPricingParams p,
  string vpsTier,
  int cmdsM,
  int memoryGb,
  int wsConns,
  string workload,
  decimal fxUsdCny,
  decimal vps2c4gCnyMo,
  decimal vps4c8gCnyMo,
  decimal vps8c16gCnyMo,
  decimal backupPerGbCnyMo) {
  if (p == null) return 0m;
  decimal safeFx = ClampQueueCacheUsdCny(fxUsdCny);
  int safeCmdsM = cmdsM < 1 ? 1 : cmdsM;
  int safeMemGb = memoryGb < 1 ? 1 : memoryGb;
  int safeWsConns = wsConns < 100 ? 100 : wsConns;
  string wl = NormalizeQcaWorkload(workload);

  decimal safeBackupCny = backupPerGbCnyMo > 0m
   ? backupPerGbCnyMo
   : QcaRoundClean(QcaFallbackBackupUsdGbMo * safeFx, 4);

  string mode = string.IsNullOrEmpty(p.mode) ? QcaModeCmdPayg : p.mode;

  if (string.Equals(mode, QcaModeSelfHostNvme, StringComparison.Ordinal)) {
   string tier = string.IsNullOrEmpty(vpsTier) ? "4c8g" : vpsTier.ToLowerInvariant();
   decimal hostCny;
   if (string.Equals(tier, "2c4g", StringComparison.Ordinal)) {
    if (safeMemGb <= 10 && safeWsConns <= 10000 && safeCmdsM <= 500) {
     hostCny = vps2c4gCnyMo;
    } else if (safeMemGb <= 10 || (safeMemGb <= 50 && safeWsConns <= 10000 && safeCmdsM <= 500)) {
     hostCny = vps4c8gCnyMo;
    } else {
     hostCny = vps8c16gCnyMo;
    }
   } else if (string.Equals(tier, "8c16g", StringComparison.Ordinal)) {
    if (safeMemGb <= 10 && safeCmdsM <= 500 && safeWsConns <= 10000) {
     hostCny = vps8c16gCnyMo;
    } else {
     hostCny = vps8c16gCnyMo * 2m;
    }
   } else {
    // 4c8g default (Valkey / DragonflyDB / KeyDB / Garnet / BullMQ / RabbitMQ / Supabase Realtime)
    if (safeMemGb <= 10 && safeCmdsM <= 500 && safeWsConns <= 10000) {
     hostCny = vps4c8gCnyMo;
    } else if (safeMemGb <= 10) {
     hostCny = vps8c16gCnyMo;
    } else {
     hostCny = vps8c16gCnyMo * 2m;
    }
   }
   decimal backupCny = (decimal)safeMemGb * 1.2m * safeBackupCny;
   return QcaRoundClean(hostCny + backupCny, 2);
  }

  decimal cmdShare = string.Equals(wl, "kv_cache", StringComparison.Ordinal)
   ? p.cmd_share_kv
   : (string.Equals(wl, "ws_broadcast", StringComparison.Ordinal) ? p.cmd_share_ws : p.cmd_share_mixed);
  if (cmdShare <= 0m) cmdShare = 1m;
  decimal effCmdsM = (decimal)safeCmdsM * cmdShare;

  if (string.Equals(mode, QcaModeMemoryEcpu, StringComparison.Ordinal)) {
   decimal billMemGb = (decimal)safeMemGb - p.free_mem_gb;
   if (billMemGb < 0m) billMemGb = 0m;
   decimal memUsd = billMemGb * p.mem_usd_gb_mo;
   decimal ecpuUsd = effCmdsM * p.ecpu_usd_per_1m;
   decimal totalUsd = p.base_usd_mo + memUsd + ecpuUsd;
   if (totalUsd < 0m) totalUsd = 0m;
   return QcaRoundClean(totalUsd * safeFx, 2);
  }

  if (string.Equals(mode, QcaModeWsRealtime, StringComparison.Ordinal)) {
   decimal wsFactor = string.Equals(wl, "ws_broadcast", StringComparison.Ordinal)
    ? 1.25m
    : (string.Equals(wl, "kv_cache", StringComparison.Ordinal) ? 0.50m : 1.00m);
   decimal effWsConns = (decimal)safeWsConns * wsFactor;
   if (p.free_covers_base && effCmdsM <= p.free_cmds_m && effWsConns <= (decimal)p.free_ws_conns) {
    return 0m;
   }
   decimal billCmdsM = effCmdsM - p.free_cmds_m;
   if (billCmdsM < 0m) billCmdsM = 0m;
   decimal billWsK = (effWsConns - (decimal)p.free_ws_conns) / 1000m;
   if (billWsK < 0m) billWsK = 0m;
   decimal billMemGb = (decimal)safeMemGb - p.free_mem_gb;
   if (billMemGb < 0m) billMemGb = 0m;
   decimal totalUsd = p.base_usd_mo
    + (billCmdsM * p.cmd_usd_per_1m)
    + (billWsK * p.ws_usd_per_1k_conn)
    + (billMemGb * p.mem_usd_gb_mo);
   if (totalUsd < 0m) totalUsd = 0m;
   return QcaRoundClean(totalUsd * safeFx, 2);
  }

  // Default: cmd_payg (Upstash Redis PayG, Upstash QStash/Kafka, AWS SQS/MSK)
  decimal billPaygCmdsM = effCmdsM - p.free_cmds_m;
  if (billPaygCmdsM < 0m) billPaygCmdsM = 0m;
  decimal billPaygMemGb = (decimal)safeMemGb - p.free_mem_gb;
  if (billPaygMemGb < 0m) billPaygMemGb = 0m;
  decimal sumUsd = p.base_usd_mo
   + (billPaygCmdsM * p.cmd_usd_per_1m)
   + (billPaygMemGb * p.mem_usd_gb_mo);
  if (sumUsd < 0m) sumUsd = 0m;
  return QcaRoundClean(sumUsd * safeFx, 2);
 }

 static bool QcaIsRollingTag(string tag) {
  if (string.IsNullOrWhiteSpace(tag)) return true;
  try {
   return qcaRollingTagRegex.IsMatch(tag.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static bool QcaIsPrereleaseTag(string value) {
  if (string.IsNullOrWhiteSpace(value)) return false;
  string cleaned = value.Trim();
  try {
   cleaned = qcaReleasedSuffixRegex.Replace(cleaned, "");
  } catch (RegexMatchTimeoutException) { }
  try {
   return qcaPrereleaseTagRegex.IsMatch(cleaned);
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static bool QcaIsSecondaryTag(string value) {
  if (string.IsNullOrWhiteSpace(value)) return false;
  try {
   return qcaSecondaryTagRegex.IsMatch(value.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static string QcaExtractRawTag(string releaseUrl, string entryId) {
  if (!string.IsNullOrEmpty(releaseUrl)) {
   try {
    var m = qcaReleaseTagUrlRegex.Match(releaseUrl);
    if (m.Success) {
     string rawTag = m.Groups[1].Value;
     try { rawTag = Uri.UnescapeDataString(rawTag); } catch (Exception) { }
     return QcaCleanText(rawTag.Trim('/'), 64);
    }
   } catch (RegexMatchTimeoutException) { }
  }
  if (!string.IsNullOrEmpty(entryId)) {
   try {
    var m = qcaAtomIdTagRegex.Match(entryId);
    if (m.Success) {
     return QcaCleanText(m.Groups[1].Value.Trim('/'), 64);
    }
   } catch (RegexMatchTimeoutException) { }
  }
  return "";
 }

 static string QcaNormalizeReleaseTag(string rawTag) {
  string cleaned = QcaCleanText(rawTag, 48);
  if (string.IsNullOrEmpty(cleaned)) return "";
  try {
   cleaned = qcaReleasedSuffixRegex.Replace(cleaned, "");
  } catch (RegexMatchTimeoutException) { }
  try {
   var m = qcaSemverExtractRegex.Match(cleaned);
   if (m.Success) {
    return "v" + m.Groups[1].Value;
   }
  } catch (RegexMatchTimeoutException) { }
  return QcaCleanText(cleaned, 36);
 }

 static string QcaExtractReleaseVersion(string releaseUrl, string entryId, string entryTitle) {
  string rawTag = QcaExtractRawTag(releaseUrl, entryId);
  if (!string.IsNullOrEmpty(rawTag)) {
   string norm = QcaNormalizeReleaseTag(rawTag);
   if (!string.IsNullOrEmpty(norm)) return norm;
  }
  return QcaNormalizeReleaseTag(entryTitle);
 }

 internal static QcaAtomReleaseInfo ParseQueueCacheReleaseAtom(string xmlRaw, string fallbackRepo) {
  var result = new QcaAtomReleaseInfo { Ok = false, Version = "", ReleasedAt = "", ReleaseUrl = "" };
  if (string.IsNullOrWhiteSpace(xmlRaw)) return result;

  try {
   var settings = new XmlReaderSettings {
    DtdProcessing = DtdProcessing.Prohibit,
    XmlResolver = null,
    MaxCharactersInDocument = 4000000,
    IgnoreComments = true,
    IgnoreWhitespace = true
   };

   QcaAtomReleaseInfo nonRollingCandidate = null;
   QcaAtomReleaseInfo secondaryStableCandidate = null;
   QcaAtomReleaseInfo stableCandidate = null;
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

      string safeLink = QcaSanitizeHttpsUrl(linkHref);
      if (string.IsNullOrEmpty(safeLink) && !string.IsNullOrEmpty(fallbackRepo)) {
       safeLink = QcaSanitizeHttpsUrl("https://github.com/" + fallbackRepo + "/releases");
      }
      string rawTag = QcaExtractRawTag(safeLink, entryId);
      string version = QcaExtractReleaseVersion(safeLink, entryId, title);
      string normDate = QcaNormalizeIsoTimestamp(updated);

      if (!string.IsNullOrEmpty(version)) {
       bool isRolling = QcaIsRollingTag(version) || (!string.IsNullOrEmpty(rawTag) && QcaIsRollingTag(rawTag));
       bool isPrerelease = QcaIsPrereleaseTag(version) || QcaIsPrereleaseTag(rawTag) || QcaIsPrereleaseTag(title);
       bool isSecondary = QcaIsSecondaryTag(rawTag) || QcaIsSecondaryTag(version);

       if (!isRolling) {
        var cand = new QcaAtomReleaseInfo {
         Ok = true,
         Version = version,
         ReleasedAt = normDate,
         ReleaseUrl = safeLink
        };
        if (nonRollingCandidate == null) {
         nonRollingCandidate = cand;
        }
        if (!isPrerelease) {
         if (isSecondary) {
          if (secondaryStableCandidate == null) secondaryStableCandidate = cand;
         } else {
          stableCandidate = cand;
          break;
         }
        }
       }
      }

      if (entriesSeen >= QcaMaxAtomEntries) break;
     }
    }
   }

   if (stableCandidate != null) return stableCandidate;
   if (secondaryStableCandidate != null) return secondaryStableCandidate;
   if (nonRollingCandidate != null) return nonRollingCandidate;
  } catch (Exception) { }

  return result;
 }

 static QcaPriorCache ParseExistingQueueCacheAlt(string existingRaw) {
  var prior = new QcaPriorCache {
   Sources = new Dictionary<string, QcaAtomReleaseInfo>(8, StringComparer.OrdinalIgnoreCase),
   Items = new Dictionary<string, QcaPriorItem>(24, StringComparer.OrdinalIgnoreCase)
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
      "valkey_atom", "dragonfly_atom", "nats_atom", "centrifugo_atom", "bullmq_atom"
     };
     for (int i = 0; i < keys.Length; i++) {
      object sVal;
      if (!srcDict.TryGetValue(keys[i], out sVal)) continue;
      var sd = sVal as Dictionary<string, object>;
      if (sd == null) continue;
      string ver = QcaCleanText(QcaGetDictString(sd, "version"), 36);
      string relAt = QcaNormalizeIsoTimestamp(QcaGetDictString(sd, "released_at"));
      string sUrl = QcaSanitizeHttpsUrl(QcaGetDictString(sd, "url"));
      if (!string.IsNullOrEmpty(ver)) {
       prior.Sources[keys[i]] = new QcaAtomReleaseInfo {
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
      string id = QcaCleanText(QcaGetDictString(row, "id"), 48);
      if (string.IsNullOrEmpty(id)) continue;
      prior.Items[id] = new QcaPriorItem {
       LatestVersion = QcaCleanText(QcaGetDictString(row, "latest_version"), 36),
       ReleasedAt = QcaNormalizeIsoTimestamp(QcaGetDictString(row, "released_at"))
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

 static QcaSourceStatus BuildQcaSourceStatus(
  string key,
  string labelPrefix,
  string defaultUrl,
  Dictionary<string, QcaAtomReleaseInfo> liveAtoms,
  QcaPriorCache prior) {
  QcaAtomReleaseInfo live = null;
  if (liveAtoms != null) liveAtoms.TryGetValue(key, out live);
  bool ok = live != null && live.Ok && !string.IsNullOrEmpty(live.Version);

  QcaAtomReleaseInfo prev = null;
  if (prior != null && prior.Sources != null) prior.Sources.TryGetValue(key, out prev);

  string ver = ok ? QcaCleanText(live.Version, 36) : (prev != null ? QcaCleanText(prev.Version, 36) : "");
  string relAt = ok ? QcaNormalizeIsoTimestamp(live.ReleasedAt) : (prev != null ? QcaNormalizeIsoTimestamp(prev.ReleasedAt) : "");
  string sUrl = ok ? QcaSanitizeHttpsUrl(live.ReleaseUrl) : (prev != null ? QcaSanitizeHttpsUrl(prev.ReleaseUrl) : "");
  if (string.IsNullOrEmpty(sUrl)) sUrl = defaultUrl;

  string detail = ok
   ? (labelPrefix + " " + ver)
   : (!string.IsNullOrEmpty(ver) ? ("Cached " + ver) : "");

  return new QcaSourceStatus {
   ok = ok,
   detail = QcaCleanText(detail, 48),
   version = ver,
   released_at = relAt,
   count = ok ? 1 : 0,
   url = sUrl
  };
 }

 static bool QcaResolveAtomVersion(
  string atomKey,
  Dictionary<string, QcaAtomReleaseInfo> liveAtoms,
  QcaPriorCache prior,
  out string version,
  out string releasedAt) {
  version = "";
  releasedAt = "";
  if (string.IsNullOrEmpty(atomKey)) return false;

  QcaAtomReleaseInfo liveRel = null;
  if (liveAtoms != null) liveAtoms.TryGetValue(atomKey, out liveRel);
  if (liveRel != null && liveRel.Ok && !string.IsNullOrEmpty(liveRel.Version)) {
   version = QcaCleanText(liveRel.Version, 36);
   releasedAt = QcaNormalizeIsoTimestamp(liveRel.ReleasedAt);
   return true;
  }

  QcaAtomReleaseInfo prevSrc = null;
  if (prior != null && prior.Sources != null && prior.Sources.TryGetValue(atomKey, out prevSrc) && !string.IsNullOrEmpty(prevSrc.Version)) {
   version = QcaCleanText(prevSrc.Version, 36);
   releasedAt = QcaNormalizeIsoTimestamp(prevSrc.ReleasedAt);
  }
  return false;
 }

 internal static string BuildQueueCacheAltRadarJson(
  Dictionary<string, QcaAtomReleaseInfo> liveAtoms,
  string vpsPricesRaw,
  string cdnStorageRaw,
  string existingCacheRaw,
  decimal usdCny) {
  var prior = ParseExistingQueueCacheAlt(existingCacheRaw);
  decimal safeFx = ClampQueueCacheUsdCny(usdCny);

  var srcValkey = BuildQcaSourceStatus("valkey_atom", "Valkey", "https://github.com/valkey-io/valkey/releases", liveAtoms, prior);
  var srcDragonfly = BuildQcaSourceStatus("dragonfly_atom", "DragonflyDB", "https://github.com/dragonflydb/dragonfly/releases", liveAtoms, prior);
  var srcNats = BuildQcaSourceStatus("nats_atom", "NATS Server", "https://github.com/nats-io/nats-server/releases", liveAtoms, prior);
  var srcCentrifugo = BuildQcaSourceStatus("centrifugo_atom", "Centrifugo", "https://github.com/centrifugal/centrifugo/releases", liveAtoms, prior);
  var srcBullmq = BuildQcaSourceStatus("bullmq_atom", "BullMQ", "https://github.com/taskforcesh/bullmq/releases", liveAtoms, prior);

  int liveFeedsOk = (srcValkey.ok ? 1 : 0)
   + (srcDragonfly.ok ? 1 : 0)
   + (srcNats.ok ? 1 : 0)
   + (srcCentrifugo.ok ? 1 : 0)
   + (srcBullmq.ok ? 1 : 0);

  // All-source failure guard: return null to preserve existing cache untouched.
  if (liveFeedsOk == 0) {
   return null;
  }

  var vpsBench = ParseQueueCacheVpsBenchmarks(vpsPricesRaw, safeFx);
  var backupBench = ParseQueueCacheBackupBenchmark(cdnStorageRaw, safeFx);

  // First pass: compute baseline cost for every item to identify assassin peak & best self-host
  decimal[] baseCosts = new decimal[qcaCatalog.Length];
  decimal assassinPeakCny = 0m;
  string assassinPeakLabel = "";
  decimal bestSelfhostCny = decimal.MaxValue;

  for (int i = 0; i < qcaCatalog.Length; i++) {
   var spec = qcaCatalog[i];
   decimal cny = ComputeQueueCacheMonthlyCny(
    spec.Pricing, spec.VpsTier,
    QcaBaselineCmdsM, QcaBaselineMemoryGb, QcaBaselineWsConns, QcaBaselineWorkload,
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

  var items = new List<QcaCatalogItem>(qcaCatalog.Length);
  int redisCnt = 0;
  int queueCnt = 0;
  int wsCnt = 0;
  int selfhostCnt = 0;
  int zeroCmdTaxCnt = 0;
  decimal maxSavedCny = 0m;

  for (int i = 0; i < qcaCatalog.Length; i++) {
   var spec = qcaCatalog[i];
   string safeUrl = QcaSanitizeHttpsUrl(spec.Url);
   if (string.IsNullOrEmpty(safeUrl)) continue;

   QcaPriorItem priorItem = null;
   prior.Items.TryGetValue(spec.Id, out priorItem);

   string latestVer = "";
   string releasedAt = "";
   bool sourceMatched = false;

   if (!string.IsNullOrEmpty(spec.AtomKey)) {
    string v1, d1;
    bool ok1 = QcaResolveAtomVersion(spec.AtomKey, liveAtoms, prior, out v1, out d1);
    sourceMatched = ok1;
    if (!string.IsNullOrEmpty(v1)) {
     latestVer = v1;
     releasedAt = d1;
    } else if (priorItem != null && !string.IsNullOrEmpty(priorItem.LatestVersion)) {
     latestVer = QcaCleanText(priorItem.LatestVersion, 36);
     releasedAt = QcaNormalizeIsoTimestamp(priorItem.ReleasedAt);
    }
   }

   decimal estCny = baseCosts[i];
   decimal savedCny = QcaRoundClean(assassinPeakCny - estCny, 2);
   if (savedCny < 0m) savedCny = 0m;

   if (string.Equals(spec.Track, QcaTrackRedisKv, StringComparison.Ordinal)) redisCnt++;
   else if (string.Equals(spec.Track, QcaTrackQueueStream, StringComparison.Ordinal)) queueCnt++;
   else if (string.Equals(spec.Track, QcaTrackRealtimeWs, StringComparison.Ordinal)) wsCnt++;

   if (spec.SelfhostCapable) selfhostCnt++;
   if (spec.ZeroCmdTax) zeroCmdTaxCnt++;
   if (savedCny > maxSavedCny) maxSavedCny = savedCny;

   items.Add(new QcaCatalogItem {
    id = spec.Id,
    name = spec.Name,
    track = spec.Track,
    billing_model = QcaCleanText(spec.BillingModel, 56),
    license = QcaCleanText(spec.License, 24),
    free_tier = QcaCleanText(spec.FreeTier, 54),
    selfhost_capable = spec.SelfhostCapable,
    zero_cmd_tax = spec.ZeroCmdTax,
    is_assassin_ref = spec.IsAssassinRef,
    vps_tier = QcaCleanText(spec.VpsTier, 12),
    est_cny_baseline = estCny,
    vs_assassin_saved_cny = savedCny,
    pricing_params = spec.Pricing,
    latest_version = latestVer,
    released_at = releasedAt,
    source_matched = sourceMatched,
    quick_cmd = QcaCleanText(spec.QuickCmd, 124),
    pitfall_note = QcaCleanText(spec.PitfallNote, 64),
    url = safeUrl
   });
  }

  string nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  var payload = new QcaRadarPayload {
   updated_at = nowIso,
   fx_usd_cny = safeFx,
   sources = new QcaSources {
    valkey_atom = srcValkey,
    dragonfly_atom = srcDragonfly,
    nats_atom = srcNats,
    centrifugo_atom = srcCentrifugo,
    bullmq_atom = srcBullmq
   },
   benchmarks = new QcaBenchmarks {
    vps_2c4g_cny_mo = vpsBench.Vps2C4GCnyMo,
    vps_2c4g_label = vpsBench.Vps2C4GLabel,
    vps_4c8g_cny_mo = vpsBench.Vps4C8GCnyMo,
    vps_4c8g_label = vpsBench.Vps4C8GLabel,
    vps_8c16g_cny_mo = vpsBench.Vps8C16GCnyMo,
    vps_8c16g_label = vpsBench.Vps8C16GLabel,
    backup_per_gb_cny_mo = backupBench.CnyGbMo,
    backup_per_gb_usd_mo = backupBench.UsdGbMo,
    backup_storage_label = backupBench.Label,
    baseline_cmds_m = QcaBaselineCmdsM,
    baseline_memory_gb = QcaBaselineMemoryGb,
    baseline_ws_conns = QcaBaselineWsConns,
    baseline_workload = QcaBaselineWorkload,
    assassin_peak_baseline_cny = QcaRoundClean(assassinPeakCny, 2),
    assassin_peak_label = QcaCleanText(assassinPeakLabel, 48),
    best_selfhost_baseline_cny = QcaRoundClean(bestSelfhostCny, 2),
    max_saved_baseline_cny = QcaRoundClean(maxSavedCny, 2),
    basis_note = "基准：5亿命令/月 · 10GB 内存/流 · 1万WS并发 · 缓存+队列混合场景，联动实盘 NVMe VPS 与零出站 R2/B2 快照备份"
   },
   summary = new QcaSummary {
    total = items.Count,
    redis_count = redisCnt,
    queue_count = queueCnt,
    ws_count = wsCnt,
    selfhost_count = selfhostCnt,
    zero_cmd_tax_count = zeroCmdTaxCnt,
    live_feeds_ok = liveFeedsOk,
    live_feeds_total = 5,
    max_saved_cny_baseline = QcaRoundClean(maxSavedCny, 2)
   },
   items = items
  };

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  // Progressive trimmer to hard-cap UTF-8 no BOM output <= 26,624 bytes
  if (utf8NoBom.GetByteCount(serialized) > QcaMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = QcaCleanText(payload.items[i].pitfall_note, 46);
    payload.items[i].billing_model = QcaCleanText(payload.items[i].billing_model, 42);
    payload.items[i].free_tier = QcaCleanText(payload.items[i].free_tier, 40);
    payload.items[i].quick_cmd = QcaCleanText(payload.items[i].quick_cmd, 86);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > QcaMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = QcaCleanText(payload.items[i].pitfall_note, 26);
    payload.items[i].billing_model = QcaCleanText(payload.items[i].billing_model, 30);
    payload.items[i].free_tier = QcaCleanText(payload.items[i].free_tier, 28);
    payload.items[i].quick_cmd = QcaCleanText(payload.items[i].quick_cmd, 60);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > QcaMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = "";
    payload.items[i].free_tier = QcaCleanText(payload.items[i].free_tier, 20);
    payload.items[i].quick_cmd = QcaCleanText(payload.items[i].quick_cmd, 44);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > QcaMaxPayloadBytes) {
   return null;
  }

  return serialized;
 }

 static async Task<string> ReadQcaBoundedStringAsync(HttpResponseMessage resp, int maxBytes, CancellationToken ct) {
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

 static async Task<string> FetchQcaAtomAsync(HttpClient primary, HttpClient fallback, string url) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(QcaSourceTimeoutSeconds))) {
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
        attemptCts.CancelAfter(TimeSpan.FromSeconds(QcaPrimaryAttemptSeconds));
       }
       using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, "application/atom+xml,application/xml,text/xml;q=0.9,*/*;q=0.8", attemptCts.Token)) {
        if (!resp.IsSuccessStatusCode) {
         if (hasFallback) continue;
         return null;
        }
        return await ReadQcaBoundedStringAsync(resp, QcaMaxResponseBytes, attemptCts.Token);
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

 static string ReadQcaOptionalFile(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   string content = ReadTextReadOnlyShared(path);
   return IsLikelyValidJson(content) ? content : null;
  } catch (Exception) {
   return null;
  }
 }

 internal static async Task<string> BuildQueueCacheAltRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  string vpsRaw = null;
  string cdnRaw = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = ReadQcaOptionalFile(Path.Combine(cacheDir, "live-queue-cache-alt.json"));
   vpsRaw = ReadQcaOptionalFile(Path.Combine(cacheDir, "live-vps-prices.json"));
   cdnRaw = ReadQcaOptionalFile(Path.Combine(cacheDir, "live-cdn-storage.json"));
  }
  decimal usdCny = ReadQueueCacheUsdCny(cacheDir);

  var liveAtoms = new Dictionary<string, QcaAtomReleaseInfo>(8, StringComparer.OrdinalIgnoreCase);
  var atomSync = new object();

  var endpoints = new Tuple<string, string, string>[] {
   Tuple.Create("valkey_atom", QcaValkeyAtomUrl, "valkey-io/valkey"),
   Tuple.Create("dragonfly_atom", QcaDragonflyAtomUrl, "dragonflydb/dragonfly"),
   Tuple.Create("nats_atom", QcaNatsAtomUrl, "nats-io/nats-server"),
   Tuple.Create("centrifugo_atom", QcaCentrifugoAtomUrl, "centrifugal/centrifugo"),
   Tuple.Create("bullmq_atom", QcaBullmqAtomUrl, "taskforcesh/bullmq")
  };

  using (var gate = new SemaphoreSlim(QcaConcurrency, QcaConcurrency)) {
   var tasks = new List<Task>(endpoints.Length);
   for (int i = 0; i < endpoints.Length; i++) {
    var ep = endpoints[i];
    tasks.Add(RunThrottledAsync(gate, async () => {
     string xmlRaw = await FetchQcaAtomAsync(primary, fallback, ep.Item2);
     if (!string.IsNullOrWhiteSpace(xmlRaw)) {
      var parsed = await Task.Run(() => ParseQueueCacheReleaseAtom(xmlRaw, ep.Item3));
      lock (atomSync) {
       liveAtoms[ep.Item1] = parsed;
      }
     }
    }));
   }
   await Task.WhenAll(tasks);
  }

  return await Task.Run(() => BuildQueueCacheAltRadarJson(liveAtoms, vpsRaw, cdnRaw, existingRaw, usdCny));
 }

 internal static void SaveQueueCacheAltCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid queue-cache-alt radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > QcaMaxPayloadBytes) {
   throw new InvalidDataException("Queue/cache radar cache exceeds 26624 byte limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  Directory.CreateDirectory(cacheDir);
  string livePath = Path.Combine(cacheDir, "live-queue-cache-alt.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncQueueCacheAltRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-queue-cache-alt.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, QueueCacheAltTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["queue-cache-alt.jsonState"] = "ok";
    data["queue-cache-alt.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
   }
   return;
  }

  try {
   string payload = await BuildQueueCacheAltRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > QcaMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["queue-cache-alt.jsonState"] = "error"; }
    }
    return;
   }
   lock (queueCacheAltSync) {
    SaveLiveCache("queue-cache-alt.json", payload);
   }
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["queue-cache-alt.jsonState"] = "error"; }
   }
  }
 }
}
