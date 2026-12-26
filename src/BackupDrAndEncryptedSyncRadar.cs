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
 // Encrypted Backup, Cross-Cloud Sync & DR Self-Host Alt Radar (54th Engine · V23.0)
 // ============================================================================

 internal static readonly TimeSpan BackupDrAltTtl = TimeSpan.FromMinutes(360);

 const int BdrMaxPayloadBytes = 26624;
 const int BdrConcurrency = 4;
 const int BdrSourceTimeoutSeconds = 12;
 const int BdrPrimaryAttemptSeconds = 7;
 const int BdrMaxResponseBytes = 4 * 1024 * 1024;
 const int BdrMaxAtomEntries = 6;

 const decimal BdrFallbackUsdCny = 6.6886m;
 const decimal BdrMinUsdCny = 6.0m;
 const decimal BdrMaxUsdCny = 8.5m;

 const decimal BdrFallbackVps2C4GCnyMo = 27.69m;
 const decimal BdrFallbackVps4C8GCnyMo = 52.44m;
 const decimal BdrFallbackVps8C16GCnyMo = 118.19m;
 const decimal BdrFallbackR2UsdGbMo = 0.015m;
 const decimal BdrFallbackB2UsdGbMo = 0.006m;

 // Baseline workload: 2000 GB source * 30d_22x retention/dedup * 25 endpoints * full_fleet_backup
 const int BdrBaselineSourceGb = 2000;
 const string BdrBaselineRetention = "30d_22x";
 const int BdrBaselineEndpoints = 25;
 const string BdrBaselineMode = "full_fleet_backup";

 // Fraction of source data that changes (and must be copied cross-region/cross-cloud) per month
 const decimal BdrMonthlyChurn = 0.04m;

 const string BdrTrackDedup = "dedup_encrypted_backup";
 const string BdrTrackSync = "sync_object_replication";
 const string BdrTrackCommercial = "commercial_dr_backup";

 const string BdrKindSelfHostBackup = "selfhost_backup";
 const string BdrKindSelfHostSync = "selfhost_sync";
 const string BdrKindSelfHostDb = "selfhost_db_dr";
 const string BdrKindCommercialSeat = "commercial_seat";
 const string BdrKindCommercialStorage = "commercial_storage";

 const string BdrResticAtomUrl = "https://github.com/restic/restic/releases.atom";
 const string BdrKopiaAtomUrl = "https://github.com/kopia/kopia/releases.atom";
 const string BdrRcloneAtomUrl = "https://github.com/rclone/rclone/releases.atom";
 const string BdrSyncthingAtomUrl = "https://github.com/syncthing/syncthing/releases.atom";
 const string BdrBorgAtomUrl = "https://github.com/borgbackup/borg/releases.atom";

 readonly object backupDrAltSync = new object();

 static readonly Regex bdrUsdCnyHeadRegex = new Regex(
  @"""(?:usd_cny|fx_usd_cny)""\s*:\s*([0-9]+(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex bdrReleaseTagUrlRegex = new Regex(
  @"/releases/tag/([^?#]+)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex bdrAtomIdTagRegex = new Regex(
  @"Repository/\d+/(.+)$",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex bdrReleasedSuffixRegex = new Regex(
  @"[-_\s](?:released|release)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex bdrRollingTagRegex = new Regex(
  @"^(?:nightly|canary|alpha|beta|rc|preview|dev|pre|snapshot|edge|experimental|insiders|latest|main|master|continuous|stable|unstable)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 // Covers v1.2.3-rc.1, v2.0.0-beta1, 2.0.0b17 (borg style), 1.4.0rc2, v1.0.0-alpha, snapshot/nightly tags
 static readonly Regex bdrPrereleaseTagRegex = new Regex(
  @"(?:(?:^|[-._])(?:nightly|canary|alpha|beta|rc|preview|dev|pre|snapshot|edge|experimental|insiders)(?:[-._]?\d*)?(?:$|[-._])|(?:^|[._-])(?:a|b|rc)[._-]?\d+$|\d(?:a|b|rc)\d+$)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex bdrSemverExtractRegex = new Regex(
  @"(?:^|[/@_ -]|v)(\d+\.\d+(?:\.\d+){0,2}(?:-[0-9A-Za-z.-]+)?)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex bdrControlCharRegex = new Regex(
  @"[\r\n\t\x00-\x1F\x7F]+",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 public sealed class BdrSourceStatus {
  public bool ok { get; set; }
  public string detail { get; set; }
  public string version { get; set; }
  public string released_at { get; set; }
  public int count { get; set; }
  public string url { get; set; }
 }

 public sealed class BdrSources {
  public BdrSourceStatus restic_atom { get; set; }
  public BdrSourceStatus kopia_atom { get; set; }
  public BdrSourceStatus rclone_atom { get; set; }
  public BdrSourceStatus syncthing_atom { get; set; }
  public BdrSourceStatus borg_atom { get; set; }
 }

 public sealed class BdrBenchmarks {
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

 public sealed class BdrBaseline {
  public int source_gb { get; set; }
  public string retention { get; set; }
  public int endpoints { get; set; }
  public string recovery_mode { get; set; }
  public decimal stored_gb { get; set; }
  public int[] source_gb_options { get; set; }
  public string[] retention_options { get; set; }
  public int[] endpoints_options { get; set; }
  public string[] recovery_mode_options { get; set; }
  public string basis_note { get; set; }
 }

 public sealed class BdrSummary {
  public int total { get; set; }
  public int dedup_count { get; set; }
  public int sync_count { get; set; }
  public int commercial_count { get; set; }
  public int selfhost_count { get; set; }
  public int zero_egress_count { get; set; }
  public int live_feeds_ok { get; set; }
  public int live_feeds_total { get; set; }
  public decimal max_saved_cny_baseline { get; set; }
 }

 public sealed class BdrPricingParams {
  public string kind { get; set; }
  public string vps_tier { get; set; }
  public int free_endpoints { get; set; }
  public decimal included_tb { get; set; }
  public decimal base_usd { get; set; }
  public decimal per_endpoint_usd { get; set; }
  public decimal per_source_tb_usd { get; set; }
  public decimal per_stored_gb_usd { get; set; }
  public decimal per_xfer_gb_usd { get; set; }
  public decimal retention_weight { get; set; }
  public decimal object_storage_weight { get; set; }
 }

 public sealed class BdrCatalogItem {
  public string id { get; set; }
  public string name { get; set; }
  public string track { get; set; }
  public string kind { get; set; }
  public bool selfhost_capable { get; set; }
  public bool zero_egress_tax { get; set; }
  public string latest_version { get; set; }
  public string released_at { get; set; }
  public BdrPricingParams pricing_params { get; set; }
  public string vps_tier { get; set; }
  public decimal est_cny_baseline { get; set; }
  public decimal vs_assassin_saved_cny { get; set; }
  public string quick_cmd { get; set; }
  public string license { get; set; }
  public string url { get; set; }
  public string summary { get; set; }
  public string pitfall_note { get; set; }
 }

 public sealed class BdrRadarPayload {
  public string updated_at { get; set; }
  public decimal usd_cny { get; set; }
  public BdrSources sources { get; set; }
  public BdrBenchmarks benchmarks { get; set; }
  public BdrBaseline baseline { get; set; }
  public BdrSummary summary { get; set; }
  public List<BdrCatalogItem> items { get; set; }
 }

 internal sealed class BdrAtomReleaseInfo {
  public bool Ok;
  public string Version;
  public string ReleasedAt;
  public string ReleaseUrl;
 }

 sealed class BdrPriorItem {
  public string LatestVersion;
  public string ReleasedAt;
 }

 sealed class BdrPriorCache {
  public Dictionary<string, BdrAtomReleaseInfo> Sources;
  public Dictionary<string, BdrPriorItem> Items;
 }

 internal sealed class BdrVpsBench {
  public decimal Vps2C4GCnyMo;
  public string Vps2C4GLabel;
  public decimal Vps4C8GCnyMo;
  public string Vps4C8GLabel;
  public decimal Vps8C16GCnyMo;
  public string Vps8C16GLabel;
 }

 internal sealed class BdrStorageBench {
  public decimal R2UsdGbMo;
  public decimal B2UsdGbMo;
  public decimal R2CnyGbMo;
  public decimal B2CnyGbMo;
  public decimal BestCnyGbMo;
  public string Label;
 }

 sealed class BdrCatalogSpec {
  public string Id;
  public string Name;
  public string Track;
  public string Kind;
  public string License;
  public bool SelfhostCapable;
  public bool ZeroEgressTax;
  public string VpsTier;
  public BdrPricingParams Pricing;
  public string SourceKey;
  public string QuickCmd;
  public string Summary;
  public string PitfallNote;
  public string Url;

  public BdrCatalogSpec(
   string id,
   string name,
   string track,
   string kind,
   string license,
   bool selfhostCapable,
   bool zeroEgressTax,
   string vpsTier,
   BdrPricingParams pricing,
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
   ZeroEgressTax = zeroEgressTax;
   VpsTier = vpsTier;
   Pricing = pricing;
   SourceKey = sourceKey;
   QuickCmd = quickCmd;
   Summary = summary;
   PitfallNote = pitfallNote;
   Url = url;
  }
 }

 static BdrPricingParams MakeBdrPricing(
  string kind,
  string vpsTier,
  int freeEndpoints,
  decimal includedTb,
  decimal baseUsd,
  decimal perEndpointUsd,
  decimal perSourceTbUsd,
  decimal perStoredGbUsd,
  decimal perXferGbUsd,
  decimal retentionWeight,
  decimal objectStorageWeight) {
  return new BdrPricingParams {
   kind = kind,
   vps_tier = vpsTier,
   free_endpoints = freeEndpoints,
   included_tb = BdrRoundClean(includedTb, 2),
   base_usd = BdrRoundClean(baseUsd, 2),
   per_endpoint_usd = BdrRoundClean(perEndpointUsd, 2),
   per_source_tb_usd = BdrRoundClean(perSourceTbUsd, 2),
   per_stored_gb_usd = BdrRoundClean(perStoredGbUsd, 4),
   per_xfer_gb_usd = BdrRoundClean(perXferGbUsd, 4),
   retention_weight = BdrRoundClean(retentionWeight, 2),
   object_storage_weight = BdrRoundClean(objectStorageWeight, 2)
  };
 }

 static readonly BdrCatalogSpec[] bdrCatalog = {
  // ===== 1. dedup_encrypted_backup (7 items) =====
  new BdrCatalogSpec(
   "restic-dedup",
   "Restic (Go 加密去重快照)",
   BdrTrackDedup, BdrKindSelfHostBackup, "BSD-2-Clause",
   true, true, "2c4g",
   MakeBdrPricing(BdrKindSelfHostBackup, "2c4g", 0, 0m, 0m, 0m, 0m, 0m, 0m, 1.0m, 1.0m),
   "restic_atom",
   "restic -r s3:s3.us-west-004.backblazeb2.com/BUCKET init && restic backup /data --exclude-caches",
   "单二进制 AES-256 端到端加密 + 内容寻址去重，原生直连 R2/B2",
   "无服务端并发写锁需配合 forget --prune 定期清理，否则存储线性膨胀",
   "https://github.com/restic/restic"),

  new BdrCatalogSpec(
   "kopia-dedup",
   "Kopia (Web UI + 策略化快照)",
   BdrTrackDedup, BdrKindSelfHostBackup, "Apache-2.0",
   true, true, "2c4g",
   MakeBdrPricing(BdrKindSelfHostBackup, "2c4g", 0, 0m, 0m, 0m, 0m, 0m, 0m, 1.0m, 1.0m),
   "kopia_atom",
   "kopia repository create b2 --bucket=BUCKET --key-id=KEYID --key=KEY && kopia snapshot create /data",
   "自带 Web 管理台与多端策略，纠删码校验，适合多终端统一备份",
   "仓库密码丢失即数据不可恢复；多机同仓库需开启仓库服务器模式避免元数据冲突",
   "https://github.com/kopia/kopia"),

  new BdrCatalogSpec(
   "borgbackup-dedup",
   "BorgBackup (块级去重 + SSH 仓库)",
   BdrTrackDedup, BdrKindSelfHostBackup, "BSD-3-Clause",
   true, true, "2c4g",
   MakeBdrPricing(BdrKindSelfHostBackup, "2c4g", 0, 0m, 0m, 0m, 0m, 0m, 0m, 1.0m, 1.0m),
   "borg_atom",
   "borg init --encryption=repokey-blake2 ssh://USER@HOST/./repo && borg create ::{now} /data",
   "压缩率与去重比极高，SSH 远端仓库配合 append-only 防勒索",
   "不原生支持对象存储，需 rclone mount 或 BorgBase 类 SSH 主机；2.x 仍属测试线",
   "https://github.com/borgbackup/borg"),

  new BdrCatalogSpec(
   "duplicacy-lockfree",
   "Duplicacy (无锁去重 · 多机共享)",
   BdrTrackDedup, BdrKindSelfHostBackup, "Free personal / Commercial",
   true, true, "2c4g",
   MakeBdrPricing(BdrKindSelfHostBackup, "2c4g", 0, 0m, 0m, 0m, 0m, 0m, 0m, 1.0m, 1.0m),
   "",
   "duplicacy init -e my-repo b2://BUCKET && duplicacy backup -stats",
   "无锁并发去重，多台机器可共享同一存储桶，跨机全局去重",
   "CLI 个人免费、商业与 Web 版需付费授权，企业使用需核对许可条款",
   "https://github.com/gilbertchen/duplicacy"),

  new BdrCatalogSpec(
   "rustic-restic-compat",
   "Rustic (Rust 版 Restic 兼容仓库)",
   BdrTrackDedup, BdrKindSelfHostBackup, "Apache-2.0/MIT",
   true, true, "2c4g",
   MakeBdrPricing(BdrKindSelfHostBackup, "2c4g", 0, 0m, 0m, 0m, 0m, 0m, 0m, 1.0m, 1.0m),
   "",
   "rustic -r rclone:r2:BUCKET init && rustic -r rclone:r2:BUCKET backup /data",
   "兼容 Restic 仓库格式，内存占用更低，原生支持冷热仓库",
   "项目迭代较快，生产使用前固定版本并先做一次完整还原演练",
   "https://github.com/rustic-rs/rustic"),

  new BdrCatalogSpec(
   "proxmox-backup-server",
   "Proxmox Backup Server (虚拟机增量快照)",
   BdrTrackDedup, BdrKindSelfHostBackup, "AGPL-3.0",
   true, true, "4c8g",
   MakeBdrPricing(BdrKindSelfHostBackup, "4c8g", 0, 0m, 0m, 0m, 0m, 0m, 0m, 1.0m, 1.0m),
   "",
   "docker run -d --name pbs -p 8007:8007 -v pbs_data:/datastore ayufan/proxmox-backup-server",
   "PVE 原生块级增量与去重，支持服务端加密与远程同步 (Sync Job)",
   "数据存储依赖本地磁盘，异地副本需用 Sync Job 推送至第二台 PBS 或对象存储",
   "https://www.proxmox.com/en/products/proxmox-backup-server/overview"),

  new BdrCatalogSpec(
   "urbackup-fleet",
   "UrBackup (局域网整机与文件备份)",
   BdrTrackDedup, BdrKindSelfHostBackup, "AGPL-3.0",
   true, true, "2c4g",
   MakeBdrPricing(BdrKindSelfHostBackup, "2c4g", 0, 0m, 0m, 0m, 0m, 0m, 0m, 1.0m, 1.0m),
   "",
   "docker run -d --name urbackup -p 55413-55415:55413-55415 -v ub_data:/backups uroni/urbackup-server",
   "Windows/Linux 客户端整机镜像 + 文件级增量，零席位授权税",
   "默认不加密传输内容，建议启用客户端加密并将备份卷同步到 R2/B2",
   "https://www.urbackup.org/"),

  // ===== 2. sync_object_replication (7 items) =====
  new BdrCatalogSpec(
   "rclone-r2-b2-crypt",
   "Rclone + R2/B2 (crypt 加密对象同步)",
   BdrTrackSync, BdrKindSelfHostSync, "MIT",
   true, true, "2c4g",
   MakeBdrPricing(BdrKindSelfHostSync, "2c4g", 0, 0m, 0m, 0m, 0m, 0m, 0m, 0.25m, 1.0m),
   "rclone_atom",
   "rclone sync /data r2:BUCKET --fast-list --transfers 16 --checksum",
   "70+ 后端统一入口，crypt 层加密文件名与内容，R2/B2 零出站",
   "sync 会单向删除目标端多余文件，务必先 --dry-run 并开启桶版本控制",
   "https://github.com/rclone/rclone"),

  new BdrCatalogSpec(
   "syncthing-p2p",
   "Syncthing (P2P 去中心化实时同步)",
   BdrTrackSync, BdrKindSelfHostSync, "MPL-2.0",
   true, true, "2c4g",
   MakeBdrPricing(BdrKindSelfHostSync, "2c4g", 0, 0m, 0m, 0m, 0m, 0m, 0m, 0.25m, 0m),
   "syncthing_atom",
   "docker run -d --name syncthing -p 8384:8384 -p 22000:22000 -v st_data:/var/syncthing syncthing/syncthing",
   "设备间 TLS 直连同步，无中心服务器，仅需自建发现与中继节点",
   "同步不等于备份：误删与勒索会实时扩散，需开启文件版本控制并另做离线快照",
   "https://github.com/syncthing/syncthing"),

  new BdrCatalogSpec(
   "seafile-ce",
   "Seafile CE (块级增量网盘)",
   BdrTrackSync, BdrKindSelfHostSync, "GPL-2.0",
   true, true, "4c8g",
   MakeBdrPricing(BdrKindSelfHostSync, "4c8g", 0, 0m, 0m, 0m, 0m, 0m, 0m, 0.25m, 1.0m),
   "",
   "docker compose -f seafile-server.yml up -d",
   "块级增量同步速度快，资料库级端到端加密，社区版零席位税",
   "社区版缺少部分企业审计与集群特性，启用加密库后服务端无法全文检索",
   "https://github.com/haiwen/seafile"),

  new BdrCatalogSpec(
   "nextcloud-s3-primary",
   "Nextcloud (S3 主存储自建协作盘)",
   BdrTrackSync, BdrKindSelfHostSync, "AGPL-3.0",
   true, true, "4c8g",
   MakeBdrPricing(BdrKindSelfHostSync, "4c8g", 0, 0m, 0m, 0m, 0m, 0m, 0m, 0.25m, 1.0m),
   "",
   "docker run -d --name nextcloud -p 8080:80 -v nc_data:/var/www/html nextcloud:latest",
   "可将 R2/B2 挂为主存储，配合端到端加密与多端客户端同步",
   "S3 主存储需规划元数据库备份；大量小文件会放大请求次数与同步延迟",
   "https://github.com/nextcloud/server"),

  new BdrCatalogSpec(
   "litestream-sqlite-dr",
   "Litestream (SQLite 实时流式 DR)",
   BdrTrackSync, BdrKindSelfHostDb, "Apache-2.0",
   true, true, "2c4g",
   MakeBdrPricing(BdrKindSelfHostDb, "2c4g", 0, 0m, 0m, 0m, 0m, 0m, 0m, 1.0m, 0.04m),
   "",
   "litestream replicate /data/app.db s3://BUCKET/app.db",
   "WAL 秒级流式复制到 R2/B2，单库 DR 近零成本，恢复到任意时间点",
   "仅适用单写入进程的 SQLite；不要同时对同一库运行多个 replicate 实例",
   "https://github.com/benbjohnson/litestream"),

  new BdrCatalogSpec(
   "walg-postgres-pitr",
   "WAL-G (Postgres PITR 归档)",
   BdrTrackSync, BdrKindSelfHostDb, "Apache-2.0",
   true, true, "2c4g",
   MakeBdrPricing(BdrKindSelfHostDb, "2c4g", 0, 0m, 0m, 0m, 0m, 0m, 0m, 1.0m, 0.1m),
   "",
   "wal-g backup-push /var/lib/postgresql/data && wal-g wal-push %p",
   "基础备份 + WAL 归档到对象存储，支持 Postgres/MySQL 的 PITR 恢复",
   "archive_command 失败会导致 pg_wal 堆积撑满磁盘，必须配置监控与告警",
   "https://github.com/wal-g/wal-g"),

  new BdrCatalogSpec(
   "minio-mirror-site",
   "MinIO Mirror (双站点对象镜像)",
   BdrTrackSync, BdrKindSelfHostSync, "AGPL-3.0",
   true, true, "4c8g",
   MakeBdrPricing(BdrKindSelfHostSync, "4c8g", 0, 0m, 0m, 0m, 0m, 0m, 0m, 0.25m, 1.0m),
   "",
   "mc mirror --watch --overwrite local/BUCKET remote/BUCKET",
   "mc mirror 持续镜像到第二站点或 R2/B2，S3 兼容、易与现有应用对接",
   "社区版控制台功能已收缩，生产建议固定镜像版本并评估 AGPL 合规边界",
   "https://github.com/minio/minio"),

  // ===== 3. commercial_dr_backup (6 items) =====
  new BdrCatalogSpec(
   "aws-backup-cross-region",
   "AWS Backup Cross-Region (跨区域复制)",
   BdrTrackCommercial, BdrKindCommercialStorage, "Commercial Cloud",
   false, false, "cloud",
   MakeBdrPricing(BdrKindCommercialStorage, "cloud", 0, 0m, 0m, 0m, 0m, 0.05m, 0.02m, 1.0m, 1.0m),
   "",
   "aws backup start-copy-job --recovery-point-arn ARN --source-backup-vault-name VAULT --destination-backup-vault-arn DEST --iam-role-arn ROLE",
   "按 GB 存储计费叠加跨区域传输费，与 AWS 资源深度集成",
   "跨区复制每次增量都付出站费，快照数量多时账单呈线性放大",
   "https://aws.amazon.com/backup/pricing/"),

  new BdrCatalogSpec(
   "veeam-data-cloud",
   "Veeam Data Cloud (托管 Vault 存储)",
   BdrTrackCommercial, BdrKindCommercialStorage, "Commercial SaaS",
   false, true, "saas",
   MakeBdrPricing(BdrKindCommercialStorage, "saas", 0, 0m, 0m, 3.5m, 0m, 0.014m, 0m, 1.0m, 1.0m),
   "",
   "veeamconfig job start --name JOBNAME",
   "托管 Vault 无出站费，按工作负载与存储双维度计价",
   "按保护实例数加存储容量双向计费，扩容时需核对最低购买量",
   "https://www.veeam.com/products/veeam-data-cloud.html"),

  new BdrCatalogSpec(
   "acronis-cyber-protect",
   "Acronis Cyber Protect (整机 + 反勒索)",
   BdrTrackCommercial, BdrKindCommercialSeat, "Commercial SaaS",
   false, true, "saas",
   MakeBdrPricing(BdrKindCommercialSeat, "saas", 0, 0m, 0m, 7.5m, 0m, 0.02m, 0m, 1.0m, 1.0m),
   "",
   "systemctl status acronis_mms",
   "一体化备份、反勒索与补丁管理，按工作负载订阅",
   "云存储另计，超出套餐的存储配额按档位阶梯加价",
   "https://www.acronis.com/en-us/products/cyber-protect/"),

  new BdrCatalogSpec(
   "druva-data-resilience",
   "Druva (SaaS 数据韧性平台)",
   BdrTrackCommercial, BdrKindCommercialSeat, "Commercial SaaS",
   false, true, "saas",
   MakeBdrPricing(BdrKindCommercialSeat, "saas", 0, 0m, 0m, 8.0m, 0m, 0.025m, 0m, 1.0m, 1.0m),
   "",
   "Druva Console > Protect > Backup Policies",
   "纯 SaaS 免运维，按终端数 + 存储用量计价，含合规留存",
   "起购门槛与合同年限较高，小团队按席位摊销后单价偏贵",
   "https://www.druva.com/pricing"),

  new BdrCatalogSpec(
   "backblaze-business-seat",
   "Backblaze Business (按终端不限量)",
   BdrTrackCommercial, BdrKindCommercialSeat, "Commercial SaaS",
   false, true, "saas",
   MakeBdrPricing(BdrKindCommercialSeat, "saas", 0, 0m, 0m, 8.25m, 0m, 0m, 0m, 1.0m, 0m),
   "",
   "Backblaze Admin > Groups > Deploy",
   "每台电脑固定月费不限容量，终端数少而数据量大时极划算",
   "仅限电脑端，服务器与 NAS 需改用 B2 按量计费，终端越多越贵",
   "https://www.backblaze.com/cloud-backup/business"),

  new BdrCatalogSpec(
   "dropbox-business-advanced",
   "Dropbox Business Advanced (席位刺客对照)",
   BdrTrackCommercial, BdrKindCommercialSeat, "Commercial SaaS",
   false, true, "saas",
   MakeBdrPricing(BdrKindCommercialSeat, "saas", 0, 0m, 0m, 24.0m, 0m, 0m, 0m, 1.0m, 0m),
   "",
   "dropbox status",
   "席位计价同步盘，含版本历史与找回，3 席起购",
   "典型席位税：每席 $24 左右线性累加，仅同步不等于备份，勒索时同步扩散",
   "https://www.dropbox.com/business/plans-comparison")
 };

 internal static decimal ClampBackupDrUsdCny(decimal rawRate) {
  if (rawRate <= 0m) return BdrFallbackUsdCny;
  if (rawRate < BdrMinUsdCny) return BdrMinUsdCny;
  if (rawRate > BdrMaxUsdCny) return BdrMaxUsdCny;
  return BdrRoundClean(rawRate, 4);
 }

 static decimal BdrRoundClean(decimal value, int decimals) {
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

 static string BdrCleanText(string raw, int maxLen) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  string s;
  try {
   s = bdrControlCharRegex.Replace(raw, " ").Trim();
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

 static bool BdrTryParseDecimal(object raw, out decimal value) {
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

 static string BdrGetDictString(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return "";
  return Convert.ToString(obj, CultureInfo.InvariantCulture) ?? "";
 }

 static bool BdrGetDictBool(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return false;
  if (obj is bool) return (bool)obj;
  string s = Convert.ToString(obj, CultureInfo.InvariantCulture);
  return string.Equals(s, "true", StringComparison.OrdinalIgnoreCase);
 }

 internal static string BdrSanitizeHttpsUrl(string rawUrl) {
  if (string.IsNullOrWhiteSpace(rawUrl)) return "";
  Uri parsed;
  if (Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out parsed) && IsSafeHttpsUri(parsed)) {
   return parsed.AbsoluteUri;
  }
  return "";
 }

 static string BdrNormalizeIsoTimestamp(string raw) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  DateTimeOffset dt;
  if (DateTimeOffset.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt)) {
   return dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  }
  return BdrCleanText(raw, 24);
 }

 static bool BdrTryReadUsdCnyFromFxFile(string path, out decimal rate) {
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
    && BdrTryParseDecimal(topObj, out parsed)
    && parsed >= BdrMinUsdCny && parsed <= BdrMaxUsdCny) {
    rate = BdrRoundClean(parsed, 4);
    return true;
   }

   object curObj;
   if (root.TryGetValue("currencies", out curObj)) {
    var list = curObj as IList;
    if (list != null) {
     for (int i = 0; i < list.Count; i++) {
      var cur = list[i] as Dictionary<string, object>;
      if (cur == null) continue;
      if (!string.Equals(BdrGetDictString(cur, "code").Trim(), "USD", StringComparison.OrdinalIgnoreCase)) continue;
      object cnyObj;
      if (cur.TryGetValue("cny_per_unit", out cnyObj) && BdrTryParseDecimal(cnyObj, out parsed)
       && parsed >= BdrMinUsdCny && parsed <= BdrMaxUsdCny) {
       rate = BdrRoundClean(parsed, 4);
       return true;
      }
      object upcObj;
      decimal upc;
      if (cur.TryGetValue("units_per_cny", out upcObj) && BdrTryParseDecimal(upcObj, out upc) && upc > 0.05m) {
       decimal inv = 1m / upc;
       if (inv >= BdrMinUsdCny && inv <= BdrMaxUsdCny) {
        rate = BdrRoundClean(inv, 4);
        return true;
       }
      }
     }
    }
   }
  } catch (Exception) { }
  return false;
 }

 static bool BdrTryReadUsdCnyFromHead(string path, out decimal rate) {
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
    var m = bdrUsdCnyHeadRegex.Match(head);
    decimal parsed;
    if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)
     && parsed >= BdrMinUsdCny && parsed <= BdrMaxUsdCny) {
     rate = BdrRoundClean(parsed, 4);
     return true;
    }
   } catch (RegexMatchTimeoutException) { }
  } catch (Exception) { }
  return false;
 }

 // Cross-read chain: live-fx-payment.json -> live-sms-prices.json -> live-model-radar.json -> 6.6886 fallback
 internal static decimal ReadBackupDrUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return BdrFallbackUsdCny;
  decimal rate;
  if (BdrTryReadUsdCnyFromFxFile(Path.Combine(cacheDir, "live-fx-payment.json"), out rate)) return rate;
  if (BdrTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-sms-prices.json"), out rate)) return rate;
  if (BdrTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-model-radar.json"), out rate)) return rate;
  return BdrFallbackUsdCny;
 }

 internal static BdrVpsBench ParseBackupDrVpsBenchmarks(string vpsRaw, decimal usdCny) {
  decimal safeFx = ClampBackupDrUsdCny(usdCny);
  var result = new BdrVpsBench {
   Vps2C4GCnyMo = BdrFallbackVps2C4GCnyMo,
   Vps2C4GLabel = "2C4G NVMe VPS 基准",
   Vps4C8GCnyMo = BdrFallbackVps4C8GCnyMo,
   Vps4C8GLabel = "4C8G NVMe VPS 基准",
   Vps8C16GCnyMo = BdrFallbackVps8C16GCnyMo,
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
    if (!row.TryGetValue("price_usd_month", out pObj) || !BdrTryParseDecimal(pObj, out priceUsd) || priceUsd <= 0.2m) continue;
    if (!row.TryGetValue("vcpu", out cObj) || !BdrTryParseDecimal(cObj, out vcpu) || vcpu < 2m) continue;
    if (!row.TryGetValue("ram_gb", out rObj) || !BdrTryParseDecimal(rObj, out ramGb) || ramGb < 4m) continue;

    string stType = BdrGetDictString(row, "storage_type").Trim().ToLowerInvariant();
    bool isNvme = string.Equals(stType, "nvme", StringComparison.Ordinal);

    string prov = BdrCleanText(BdrGetDictString(row, "provider"), 20);
    string plan = BdrCleanText(BdrGetDictString(row, "plan"), 24);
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
    result.Vps2C4GCnyMo = BdrRoundClean(best2 * safeFx, 2);
    result.Vps2C4GLabel = BdrCleanText(lbl2, 44);
   }
   if (best4 < decimal.MaxValue) {
    result.Vps4C8GCnyMo = BdrRoundClean(best4 * safeFx, 2);
    result.Vps4C8GLabel = BdrCleanText(lbl4, 44);
   }
   if (best8 < decimal.MaxValue) {
    result.Vps8C16GCnyMo = BdrRoundClean(best8 * safeFx, 2);
    result.Vps8C16GLabel = BdrCleanText(lbl8, 44);
   }
  } catch (Exception) { }

  return result;
 }

 static bool BdrTryReadStorageUsd(Dictionary<string, object> row, out decimal usd) {
  usd = 0m;
  object sObj;
  decimal parsed;
  if (row == null || !row.TryGetValue("storage_usd_gb_mo", out sObj) || !BdrTryParseDecimal(sObj, out parsed)) return false;
  if (parsed <= 0.0005m || parsed > 1.0m) return false;
  usd = parsed;
  return true;
 }

 // Reads Cloudflare R2 + Backblaze B2 storage USD/GB-mo from live-cdn-storage.json (read-only).
 internal static BdrStorageBench ParseBackupDrStorageBenchmark(string cdnStorageRaw, decimal usdCny) {
  decimal safeFx = ClampBackupDrUsdCny(usdCny);
  decimal r2Usd = BdrFallbackR2UsdGbMo;
  decimal b2Usd = BdrFallbackB2UsdGbMo;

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
       string id = BdrGetDictString(row, "id").Trim().ToLowerInvariant();
       decimal usd;
       if (string.Equals(id, "cloudflare-r2", StringComparison.Ordinal) && BdrTryReadStorageUsd(row, out usd)) {
        r2Usd = usd;
       } else if (id.StartsWith("backblaze-b2", StringComparison.Ordinal) && BdrTryReadStorageUsd(row, out usd)) {
        b2Usd = usd;
       }
      }
     }
    }
   } catch (Exception) { }
  }

  decimal r2Cny = BdrRoundClean(r2Usd * safeFx, 4);
  decimal b2Cny = BdrRoundClean(b2Usd * safeFx, 4);
  bool b2Cheaper = b2Cny <= r2Cny;
  return new BdrStorageBench {
   R2UsdGbMo = BdrRoundClean(r2Usd, 4),
   B2UsdGbMo = BdrRoundClean(b2Usd, 4),
   R2CnyGbMo = r2Cny,
   B2CnyGbMo = b2Cny,
   BestCnyGbMo = b2Cheaper ? b2Cny : r2Cny,
   Label = b2Cheaper ? "Backblaze B2 零出站冷归档" : "Cloudflare R2 零出站对象存储"
  };
 }

 internal static string NormalizeBdrRetention(string retention) {
  if (string.Equals(retention, "90d_30x", StringComparison.OrdinalIgnoreCase)) return "90d_30x";
  if (string.Equals(retention, "365d_40x", StringComparison.OrdinalIgnoreCase)) return "365d_40x";
  return BdrBaselineRetention;
 }

 internal static string NormalizeBdrMode(string mode) {
  if (string.Equals(mode, "db_pitr_hourly", StringComparison.OrdinalIgnoreCase)) return "db_pitr_hourly";
  if (string.Equals(mode, "cross_cloud_sync", StringComparison.OrdinalIgnoreCase)) return "cross_cloud_sync";
  return BdrBaselineMode;
 }

 // Retention multiplier = retained days / dedup ratio (30d_22x = 1.3636, 90d_30x = 3.0, 365d_40x = 9.125)
 internal static decimal ResolveBdrRetentionMultiplier(string retention) {
  string r = NormalizeBdrRetention(retention);
  if (string.Equals(r, "90d_30x", StringComparison.Ordinal)) return 90m / 30m;
  if (string.Equals(r, "365d_40x", StringComparison.Ordinal)) return 365m / 40m;
  return 30m / 22m;
 }

 internal static decimal ResolveBdrModeStorageFactor(string mode) {
  string m = NormalizeBdrMode(mode);
  if (string.Equals(m, "db_pitr_hourly", StringComparison.Ordinal)) return 1.25m;
  if (string.Equals(m, "cross_cloud_sync", StringComparison.Ordinal)) return 2.0m;
  return 1.0m;
 }

 internal static decimal ResolveBdrModeXferFactor(string mode) {
  string m = NormalizeBdrMode(mode);
  if (string.Equals(m, "db_pitr_hourly", StringComparison.Ordinal)) return 0.5m;
  if (string.Equals(m, "cross_cloud_sync", StringComparison.Ordinal)) return 2.0m;
  return 1.0m;
 }

 internal static decimal ComputeBackupDrStoredGb(BdrPricingParams p, int sourceGb, string retention, string mode) {
  if (p == null) return 0m;
  int safeSource = sourceGb < 1 ? 1 : sourceGb;
  decimal retMult = ResolveBdrRetentionMultiplier(retention);
  decimal retWeight = p.retention_weight;
  decimal histFactor = 1m + ((retMult - 1m) * retWeight);
  return (decimal)safeSource * histFactor * ResolveBdrModeStorageFactor(mode) * p.object_storage_weight;
 }

 // 4D monthly CNY cost: source GB x retention/dedup x endpoints x recovery mode.
 internal static decimal ComputeBackupDrMonthlyCny(
  BdrPricingParams p,
  int sourceGb,
  string retention,
  int endpoints,
  string mode,
  decimal fxUsdCny,
  decimal vps2c4gCnyMo,
  decimal vps4c8gCnyMo,
  decimal vps8c16gCnyMo,
  decimal storageGbCnyMo) {
  if (p == null) return 0m;

  decimal safeFx = ClampBackupDrUsdCny(fxUsdCny);
  int safeSource = sourceGb < 1 ? 1 : sourceGb;
  int safeEndpoints = endpoints < 1 ? 1 : endpoints;

  decimal safeVps2 = vps2c4gCnyMo > 0m ? vps2c4gCnyMo : BdrFallbackVps2C4GCnyMo;
  decimal safeVps4 = vps4c8gCnyMo > 0m ? vps4c8gCnyMo : BdrFallbackVps4C8GCnyMo;
  decimal safeVps8 = vps8c16gCnyMo > 0m ? vps8c16gCnyMo : BdrFallbackVps8C16GCnyMo;
  decimal safeStorageCny = storageGbCnyMo > 0m ? storageGbCnyMo : BdrRoundClean(BdrFallbackB2UsdGbMo * BdrFallbackUsdCny, 4);

  decimal storedGb = ComputeBackupDrStoredGb(p, safeSource, retention, mode);
  string kind = string.IsNullOrEmpty(p.kind) ? BdrKindCommercialSeat : p.kind;

  if (kind.StartsWith("selfhost", StringComparison.Ordinal)) {
   int highDims = (safeSource >= 10000 ? 1 : 0) + (safeSource >= 50000 ? 1 : 0) + (safeEndpoints >= 100 ? 1 : 0);
   int tierIdx = string.Equals(p.vps_tier, "4c8g", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
   int idx = tierIdx + highDims;
   if (idx > 2) idx = 2;
   decimal hostCny = idx == 0 ? safeVps2 : (idx == 1 ? safeVps4 : safeVps8);
   decimal archiveCny = storedGb * safeStorageCny;
   return BdrRoundClean(hostCny + archiveCny, 2);
  }

  decimal billableEndpoints = safeEndpoints > p.free_endpoints ? (decimal)(safeEndpoints - p.free_endpoints) : 0m;
  decimal sourceTb = (decimal)safeSource / 1000m;
  decimal billableTb = sourceTb > p.included_tb ? (sourceTb - p.included_tb) : 0m;
  decimal xferGb = (decimal)safeSource * BdrMonthlyChurn * ResolveBdrModeXferFactor(mode);

  decimal totalUsd = p.base_usd
   + (billableEndpoints * p.per_endpoint_usd)
   + (billableTb * p.per_source_tb_usd)
   + (storedGb * p.per_stored_gb_usd)
   + (xferGb * p.per_xfer_gb_usd);
  if (totalUsd < 0m) totalUsd = 0m;
  return BdrRoundClean(totalUsd * safeFx, 2);
 }

 internal static bool BdrIsRollingTag(string tag) {
  if (string.IsNullOrWhiteSpace(tag)) return true;
  try {
   return bdrRollingTagRegex.IsMatch(tag.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 internal static bool BdrIsPrereleaseTag(string value) {
  if (string.IsNullOrWhiteSpace(value)) return false;
  string cleaned = value.Trim();
  try {
   cleaned = bdrReleasedSuffixRegex.Replace(cleaned, "");
  } catch (RegexMatchTimeoutException) { }
  if (BdrIsRollingTag(cleaned)) return true;
  try {
   return bdrPrereleaseTagRegex.IsMatch(cleaned);
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static string BdrExtractRawTag(string releaseUrl, string entryId) {
  if (!string.IsNullOrEmpty(releaseUrl)) {
   try {
    var m = bdrReleaseTagUrlRegex.Match(releaseUrl);
    if (m.Success) {
     string rawTag = m.Groups[1].Value;
     try { rawTag = Uri.UnescapeDataString(rawTag); } catch (Exception) { }
     return BdrCleanText(rawTag.Trim('/'), 64);
    }
   } catch (RegexMatchTimeoutException) { }
  }
  if (!string.IsNullOrEmpty(entryId)) {
   try {
    var m = bdrAtomIdTagRegex.Match(entryId);
    if (m.Success) {
     return BdrCleanText(m.Groups[1].Value.Trim('/'), 64);
    }
   } catch (RegexMatchTimeoutException) { }
  }
  return "";
 }

 static string BdrNormalizeReleaseTag(string rawTag) {
  string cleaned = BdrCleanText(rawTag, 48);
  if (string.IsNullOrEmpty(cleaned)) return "";
  try {
   cleaned = bdrReleasedSuffixRegex.Replace(cleaned, "");
  } catch (RegexMatchTimeoutException) { }
  try {
   var m = bdrSemverExtractRegex.Match(cleaned);
   if (m.Success) {
    return "v" + m.Groups[1].Value;
   }
  } catch (RegexMatchTimeoutException) { }
  return BdrCleanText(cleaned, 36);
 }

 static string BdrExtractReleaseVersion(string releaseUrl, string entryId, string entryTitle) {
  string rawTag = BdrExtractRawTag(releaseUrl, entryId);
  if (!string.IsNullOrEmpty(rawTag)) {
   string norm = BdrNormalizeReleaseTag(rawTag);
   if (!string.IsNullOrEmpty(norm)) return norm;
  }
  return BdrNormalizeReleaseTag(entryTitle);
 }

 // Atom parser: DTD prohibited, resolver null, <content> skipped, prerelease/rolling skipped, early-stop after 6 entries.
 // Throws XmlException on malformed or DTD-bearing input so callers can treat the source as failed.
 internal static BdrAtomReleaseInfo ParseBackupDrReleaseAtom(string xmlRaw, string fallbackRepo) {
  var result = new BdrAtomReleaseInfo { Ok = false, Version = "", ReleasedAt = "", ReleaseUrl = "" };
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

      string safeLink = BdrSanitizeHttpsUrl(linkHref);
      if (string.IsNullOrEmpty(safeLink) && !string.IsNullOrEmpty(fallbackRepo)) {
       safeLink = BdrSanitizeHttpsUrl("https://github.com/" + fallbackRepo + "/releases");
      }
      string rawTag = BdrExtractRawTag(safeLink, entryId);
      string version = BdrExtractReleaseVersion(safeLink, entryId, title);
      string normDate = BdrNormalizeIsoTimestamp(updated);

      if (!string.IsNullOrEmpty(version)) {
       bool isRolling = BdrIsRollingTag(version) || (!string.IsNullOrEmpty(rawTag) && BdrIsRollingTag(rawTag));
       bool isPrerelease = BdrIsPrereleaseTag(version) || BdrIsPrereleaseTag(rawTag) || BdrIsPrereleaseTag(title);
       if (!isRolling && !isPrerelease) {
        return new BdrAtomReleaseInfo {
         Ok = true,
         Version = version,
         ReleasedAt = normDate,
         ReleaseUrl = safeLink
        };
       }
      }

      if (entriesSeen >= BdrMaxAtomEntries) break;
     }
    }
   }
  } catch (XmlException) {
   throw;
  } catch (Exception) { }

  return result;
 }

 internal static bool IsValidRecentBackupDrSnapshot(string existingRaw, DateTime utcNow) {
  if (string.IsNullOrWhiteSpace(existingRaw) || !IsLikelyValidJson(existingRaw)) return false;
  try {
   var root = Codec().DeserializeObject(existingRaw) as Dictionary<string, object>;
   if (root == null) return false;
   object itemsObj;
   if (!root.TryGetValue("items", out itemsObj)) return false;
   var list = itemsObj as IList;
   if (list == null || list.Count < 20) return false;
   string upd = BdrGetDictString(root, "updated_at");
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

 static BdrPriorCache ParseExistingBackupDr(string existingRaw) {
  var prior = new BdrPriorCache {
   Sources = new Dictionary<string, BdrAtomReleaseInfo>(8, StringComparer.OrdinalIgnoreCase),
   Items = new Dictionary<string, BdrPriorItem>(24, StringComparer.OrdinalIgnoreCase)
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
      "restic_atom", "kopia_atom", "rclone_atom", "syncthing_atom", "borg_atom"
     };
     for (int i = 0; i < keys.Length; i++) {
      object sVal;
      if (!srcDict.TryGetValue(keys[i], out sVal)) continue;
      var sd = sVal as Dictionary<string, object>;
      if (sd == null) continue;
      string ver = BdrCleanText(BdrGetDictString(sd, "version"), 36);
      string relAt = BdrNormalizeIsoTimestamp(BdrGetDictString(sd, "released_at"));
      string sUrl = BdrSanitizeHttpsUrl(BdrGetDictString(sd, "url"));
      if (!string.IsNullOrEmpty(ver)) {
       prior.Sources[keys[i]] = new BdrAtomReleaseInfo {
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
      string id = BdrCleanText(BdrGetDictString(row, "id"), 48);
      if (string.IsNullOrEmpty(id)) continue;
      prior.Items[id] = new BdrPriorItem {
       LatestVersion = BdrCleanText(BdrGetDictString(row, "latest_version"), 36),
       ReleasedAt = BdrNormalizeIsoTimestamp(BdrGetDictString(row, "released_at"))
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

 static BdrSourceStatus BuildBdrSourceStatus(
  string key,
  string labelPrefix,
  string defaultUrl,
  Dictionary<string, BdrAtomReleaseInfo> liveAtoms,
  BdrPriorCache prior) {
  BdrAtomReleaseInfo live = null;
  if (liveAtoms != null) liveAtoms.TryGetValue(key, out live);
  bool ok = live != null && live.Ok && !string.IsNullOrEmpty(live.Version);

  BdrAtomReleaseInfo prev = null;
  if (prior != null && prior.Sources != null) prior.Sources.TryGetValue(key, out prev);

  string ver = ok ? BdrCleanText(live.Version, 36) : (prev != null ? BdrCleanText(prev.Version, 36) : "");
  string relAt = ok ? BdrNormalizeIsoTimestamp(live.ReleasedAt) : (prev != null ? BdrNormalizeIsoTimestamp(prev.ReleasedAt) : "");
  string sUrl = ok ? BdrSanitizeHttpsUrl(live.ReleaseUrl) : (prev != null ? BdrSanitizeHttpsUrl(prev.ReleaseUrl) : "");
  if (string.IsNullOrEmpty(sUrl)) sUrl = defaultUrl;

  string detail = ok
   ? (labelPrefix + " " + ver)
   : (!string.IsNullOrEmpty(ver) ? ("Cached " + ver) : "");

  return new BdrSourceStatus {
   ok = ok,
   detail = BdrCleanText(detail, 48),
   version = ver,
   released_at = relAt,
   count = ok ? 1 : 0,
   url = sUrl
  };
 }

 static bool BdrResolveAtomVersion(
  string sourceKey,
  Dictionary<string, BdrAtomReleaseInfo> liveAtoms,
  BdrPriorCache prior,
  out string version,
  out string releasedAt) {
  version = "";
  releasedAt = "";
  if (string.IsNullOrEmpty(sourceKey)) return false;

  BdrAtomReleaseInfo liveRel = null;
  if (liveAtoms != null) liveAtoms.TryGetValue(sourceKey, out liveRel);
  if (liveRel != null && liveRel.Ok && !string.IsNullOrEmpty(liveRel.Version)) {
   version = BdrCleanText(liveRel.Version, 36);
   releasedAt = BdrNormalizeIsoTimestamp(liveRel.ReleasedAt);
   return true;
  }

  BdrAtomReleaseInfo prevSrc = null;
  if (prior != null && prior.Sources != null && prior.Sources.TryGetValue(sourceKey, out prevSrc) && !string.IsNullOrEmpty(prevSrc.Version)) {
   version = BdrCleanText(prevSrc.Version, 36);
   releasedAt = BdrNormalizeIsoTimestamp(prevSrc.ReleasedAt);
  }
  return false;
 }

 internal static string BuildBackupDrAltRadarJson(
  Dictionary<string, BdrAtomReleaseInfo> liveAtoms,
  string vpsPricesRaw,
  string cdnStorageRaw,
  string existingCacheRaw,
  decimal usdCny) {
  var prior = ParseExistingBackupDr(existingCacheRaw);
  decimal safeFx = ClampBackupDrUsdCny(usdCny);

  var srcRestic = BuildBdrSourceStatus("restic_atom", "Restic", "https://github.com/restic/restic/releases", liveAtoms, prior);
  var srcKopia = BuildBdrSourceStatus("kopia_atom", "Kopia", "https://github.com/kopia/kopia/releases", liveAtoms, prior);
  var srcRclone = BuildBdrSourceStatus("rclone_atom", "Rclone", "https://github.com/rclone/rclone/releases", liveAtoms, prior);
  var srcSyncthing = BuildBdrSourceStatus("syncthing_atom", "Syncthing", "https://github.com/syncthing/syncthing/releases", liveAtoms, prior);
  var srcBorg = BuildBdrSourceStatus("borg_atom", "Borg", "https://github.com/borgbackup/borg/releases", liveAtoms, prior);

  int liveFeedsOk = (srcRestic.ok ? 1 : 0)
   + (srcKopia.ok ? 1 : 0)
   + (srcRclone.ok ? 1 : 0)
   + (srcSyncthing.ok ? 1 : 0)
   + (srcBorg.ok ? 1 : 0);

  // All-source failure guard: preserve valid prior 20-item snapshot
  if (liveFeedsOk == 0 && IsValidRecentBackupDrSnapshot(existingCacheRaw, DateTime.UtcNow)) {
   return null;
  }
  if (liveFeedsOk == 0 && !string.IsNullOrWhiteSpace(existingCacheRaw) && prior.Items.Count >= 20) {
   return null;
  }

  var vpsBench = ParseBackupDrVpsBenchmarks(vpsPricesRaw, safeFx);
  var storageBench = ParseBackupDrStorageBenchmark(cdnStorageRaw, safeFx);

  var baseCosts = new decimal[bdrCatalog.Length];
  decimal assassinPeakCny = 0m;
  string assassinPeakLabel = "";
  decimal bestSelfhostCny = decimal.MaxValue;

  for (int i = 0; i < bdrCatalog.Length; i++) {
   var spec = bdrCatalog[i];
   decimal cny = ComputeBackupDrMonthlyCny(
    spec.Pricing,
    BdrBaselineSourceGb, BdrBaselineRetention, BdrBaselineEndpoints, BdrBaselineMode,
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

  var baselineProbe = bdrCatalog[0].Pricing;
  decimal baselineStoredGb = BdrRoundClean(ComputeBackupDrStoredGb(baselineProbe, BdrBaselineSourceGb, BdrBaselineRetention, BdrBaselineMode), 1);

  var items = new List<BdrCatalogItem>(bdrCatalog.Length);
  int dedupCnt = 0;
  int syncCnt = 0;
  int commercialCnt = 0;
  int selfhostCnt = 0;
  int zeroEgressCnt = 0;
  decimal maxSavedCny = 0m;

  for (int i = 0; i < bdrCatalog.Length; i++) {
   var spec = bdrCatalog[i];
   string safeUrl = BdrSanitizeHttpsUrl(spec.Url);
   if (string.IsNullOrEmpty(safeUrl)) continue;

   BdrPriorItem priorItem = null;
   prior.Items.TryGetValue(spec.Id, out priorItem);

   string latestVer = "";
   string releasedAt = "";

   if (!string.IsNullOrEmpty(spec.SourceKey)) {
    string v1, d1;
    BdrResolveAtomVersion(spec.SourceKey, liveAtoms, prior, out v1, out d1);
    if (!string.IsNullOrEmpty(v1)) {
     latestVer = v1;
     releasedAt = d1;
    } else if (priorItem != null && !string.IsNullOrEmpty(priorItem.LatestVersion)) {
     latestVer = BdrCleanText(priorItem.LatestVersion, 36);
     releasedAt = BdrNormalizeIsoTimestamp(priorItem.ReleasedAt);
    }
   }

   decimal estCny = baseCosts[i];
   decimal savedCny = BdrRoundClean(assassinPeakCny - estCny, 2);
   if (savedCny < 0m) savedCny = 0m;

   if (string.Equals(spec.Track, BdrTrackDedup, StringComparison.Ordinal)) dedupCnt++;
   else if (string.Equals(spec.Track, BdrTrackSync, StringComparison.Ordinal)) syncCnt++;
   else if (string.Equals(spec.Track, BdrTrackCommercial, StringComparison.Ordinal)) commercialCnt++;

   if (spec.SelfhostCapable) selfhostCnt++;
   if (spec.ZeroEgressTax) zeroEgressCnt++;
   if (savedCny > maxSavedCny) maxSavedCny = savedCny;

   items.Add(new BdrCatalogItem {
    id = spec.Id,
    name = spec.Name,
    track = spec.Track,
    kind = spec.Kind,
    selfhost_capable = spec.SelfhostCapable,
    zero_egress_tax = spec.ZeroEgressTax,
    latest_version = latestVer,
    released_at = releasedAt,
    pricing_params = spec.Pricing,
    vps_tier = BdrCleanText(spec.VpsTier, 10),
    est_cny_baseline = estCny,
    vs_assassin_saved_cny = savedCny,
    quick_cmd = BdrCleanText(spec.QuickCmd, 118),
    license = BdrCleanText(spec.License, 26),
    url = safeUrl,
    summary = BdrCleanText(spec.Summary, 60),
    pitfall_note = BdrCleanText(spec.PitfallNote, 60)
   });
  }

  string nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  var payload = new BdrRadarPayload {
   updated_at = nowIso,
   usd_cny = safeFx,
   sources = new BdrSources {
    restic_atom = srcRestic,
    kopia_atom = srcKopia,
    rclone_atom = srcRclone,
    syncthing_atom = srcSyncthing,
    borg_atom = srcBorg
   },
   benchmarks = new BdrBenchmarks {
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
    assassin_peak_baseline_cny = BdrRoundClean(assassinPeakCny, 2),
    assassin_peak_label = BdrCleanText(assassinPeakLabel, 44),
    best_selfhost_baseline_cny = BdrRoundClean(bestSelfhostCny, 2),
    max_saved_baseline_cny = BdrRoundClean(maxSavedCny, 2)
   },
   baseline = new BdrBaseline {
    source_gb = BdrBaselineSourceGb,
    retention = BdrBaselineRetention,
    endpoints = BdrBaselineEndpoints,
    recovery_mode = BdrBaselineMode,
    stored_gb = baselineStoredGb,
    source_gb_options = new int[] { 500, 2000, 10000, 50000 },
    retention_options = new string[] { "30d_22x", "90d_30x", "365d_40x" },
    endpoints_options = new int[] { 5, 25, 100 },
    recovery_mode_options = new string[] { "db_pitr_hourly", "full_fleet_backup", "cross_cloud_sync" },
    basis_note = "基准：2000GB 源数据 / 30天保留22x去重 / 25终端 / 全机队备份；自建=NVMe VPS+R2/B2加密冷备，商业档为公开标价估算"
   },
   summary = new BdrSummary {
    total = items.Count,
    dedup_count = dedupCnt,
    sync_count = syncCnt,
    commercial_count = commercialCnt,
    selfhost_count = selfhostCnt,
    zero_egress_count = zeroEgressCnt,
    live_feeds_ok = liveFeedsOk,
    live_feeds_total = 5,
    max_saved_cny_baseline = BdrRoundClean(maxSavedCny, 2)
   },
   items = items
  };

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  // Progressive trimmer to hard-cap UTF-8 no BOM output <= 26,624 bytes
  if (utf8NoBom.GetByteCount(serialized) > BdrMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = BdrCleanText(payload.items[i].pitfall_note, 40);
    payload.items[i].summary = BdrCleanText(payload.items[i].summary, 44);
    payload.items[i].quick_cmd = BdrCleanText(payload.items[i].quick_cmd, 78);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > BdrMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = BdrCleanText(payload.items[i].pitfall_note, 24);
    payload.items[i].summary = BdrCleanText(payload.items[i].summary, 28);
    payload.items[i].quick_cmd = BdrCleanText(payload.items[i].quick_cmd, 54);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > BdrMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = "";
    payload.items[i].summary = BdrCleanText(payload.items[i].summary, 16);
    payload.items[i].quick_cmd = BdrCleanText(payload.items[i].quick_cmd, 40);
   }
   payload.baseline.basis_note = "";
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > BdrMaxPayloadBytes) {
   return null;
  }

  return serialized;
 }

 static async Task<string> ReadBdrBoundedStringAsync(HttpResponseMessage resp, int maxBytes, CancellationToken ct) {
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

 static async Task<string> FetchBdrAtomAsync(HttpClient primary, HttpClient fallback, string url) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(BdrSourceTimeoutSeconds))) {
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
        attemptCts.CancelAfter(TimeSpan.FromSeconds(BdrPrimaryAttemptSeconds));
       }
       using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, "application/atom+xml,application/xml,text/xml;q=0.9,*/*;q=0.8", attemptCts.Token)) {
        if (!resp.IsSuccessStatusCode) {
         if (hasFallback) continue;
         return null;
        }
        return await ReadBdrBoundedStringAsync(resp, BdrMaxResponseBytes, attemptCts.Token);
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

 static string ReadBdrOptionalFile(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   string content = ReadTextReadOnlyShared(path);
   return IsLikelyValidJson(content) ? content : null;
  } catch (Exception) {
   return null;
  }
 }

 internal static async Task<string> BuildBackupDrAltRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  string vpsRaw = null;
  string cdnRaw = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = ReadBdrOptionalFile(Path.Combine(cacheDir, "live-backup-dr-alt.json"));
   vpsRaw = ReadBdrOptionalFile(Path.Combine(cacheDir, "live-vps-prices.json"));
   cdnRaw = ReadBdrOptionalFile(Path.Combine(cacheDir, "live-cdn-storage.json"));
  }
  decimal usdCny = ReadBackupDrUsdCny(cacheDir);

  var liveAtoms = new Dictionary<string, BdrAtomReleaseInfo>(8, StringComparer.OrdinalIgnoreCase);
  var atomSync = new object();

  var endpoints = new Tuple<string, string, string>[] {
   Tuple.Create("restic_atom", BdrResticAtomUrl, "restic/restic"),
   Tuple.Create("kopia_atom", BdrKopiaAtomUrl, "kopia/kopia"),
   Tuple.Create("rclone_atom", BdrRcloneAtomUrl, "rclone/rclone"),
   Tuple.Create("syncthing_atom", BdrSyncthingAtomUrl, "syncthing/syncthing"),
   Tuple.Create("borg_atom", BdrBorgAtomUrl, "borgbackup/borg")
  };

  using (var gate = new SemaphoreSlim(BdrConcurrency, BdrConcurrency)) {
   var tasks = new List<Task>(endpoints.Length);
   for (int i = 0; i < endpoints.Length; i++) {
    var ep = endpoints[i];
    tasks.Add(RunThrottledAsync(gate, async () => {
     string xmlRaw = await FetchBdrAtomAsync(primary, fallback, ep.Item2);
     if (!string.IsNullOrWhiteSpace(xmlRaw)) {
      try {
       var parsed = await Task.Run(() => ParseBackupDrReleaseAtom(xmlRaw, ep.Item3));
       lock (atomSync) {
        liveAtoms[ep.Item1] = parsed;
       }
      } catch (XmlException) { }
     }
    }));
   }
   await Task.WhenAll(tasks);
  }

  return await Task.Run(() => BuildBackupDrAltRadarJson(liveAtoms, vpsRaw, cdnRaw, existingRaw, usdCny));
 }

 internal static void SaveBackupDrAltCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid backup-dr-alt radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > BdrMaxPayloadBytes) {
   throw new InvalidDataException("Backup/DR Alt cache exceeds 26624 byte limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  Directory.CreateDirectory(cacheDir);
  string livePath = Path.Combine(cacheDir, "live-backup-dr-alt.json");
  WriteAtomicUtf8NoBomWithRetry(livePath, payload);
 }

 internal async Task SyncBackupDrAltRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-backup-dr-alt.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, BackupDrAltTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["backup-dr-alt.jsonState"] = "ok";
    data["backup-dr-alt.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
   }
   return;
  }

  try {
   string payload = await BuildBackupDrAltRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > BdrMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["backup-dr-alt.jsonState"] = "error"; }
    }
    return;
   }
   lock (backupDrAltSync) {
    SaveLiveCache("backup-dr-alt.json", payload);
   }
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["backup-dr-alt.jsonState"] = "error"; }
   }
  }
 }
}
