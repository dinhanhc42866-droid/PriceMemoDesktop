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
 internal static readonly TimeSpan CdnStorageRadarTtl = TimeSpan.FromMinutes(360);

 const int CdnStorageMaxPayloadBytes = 26624;
 const int CdnStorageConcurrency = 3;
 const int CdnStorageSourceTimeoutSeconds = 12;
 const int CdnStoragePrimaryAttemptSeconds = 7;
 const int CdnStorageMaxResponseBytes = 6 * 1024 * 1024;
 const int CdnStorageAtomMaxEntries = 6;

 const decimal CdnStorageFallbackUsdCny = 7.25m;
 const decimal CdnStorageMinUsdCny = 6.0m;
 const decimal CdnStorageMaxUsdCny = 8.5m;
 const decimal CdnStorageFallbackVpsUsdMo = 2.00m;
 const decimal CdnStorageFallbackStorageVpsUsdMo = 6.00m;

 const string CstCatZeroEgressS3 = "zero_egress_s3";
 const string CstCatGlobalCdnMedia = "global_cdn_media";
 const string CstCatCnStorageCdn = "cn_storage_cdn";
 const string CstCatSelfhostOssS3 = "selfhost_oss_s3";

 const string CstMinioAtomUrl = "https://github.com/minio/minio/releases.atom";
 const string CstSeaweedfsAtomUrl = "https://github.com/seaweedfs/seaweedfs/releases.atom";
 const string CstRustfsAtomUrl = "https://github.com/rustfs/rustfs/releases.atom";

 static readonly Regex cstUsdCnyHeadRegex = new Regex(
  @"""usd_cny""\s*:\s*([0-9]+(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex cstReleaseTagUrlRegex = new Regex(
  @"/releases/tag/([^?#]+)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex cstAtomIdTagRegex = new Regex(
  @"Repository/\d+/(.+)$",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex cstRollingTagRegex = new Regex(
  @"^(?:nightly|latest|edge|dev|main|master|continuous|canary|snapshot)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex cstPrereleaseTagRegex = new Regex(
  @"(?:alpha|beta|rc\d*|pre|preview|nightly|dev)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex cstNumericSemverRegex = new Regex(
  @"^\d+\.\d+(?:\.\d+)?(?:[-+][0-9A-Za-z.-]+)?$",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex cstControlCharRegex = new Regex(
  @"[\r\n\t\x00-\x1F\x7F]+",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 public sealed class CdnStorageSourceStatus {
  public bool ok { get; set; }
  public string repo_name { get; set; }
  public string version { get; set; }
  public string released_at { get; set; }
  public string url { get; set; }
 }

 public sealed class CdnStorageSources {
  public CdnStorageSourceStatus minio_atom { get; set; }
  public CdnStorageSourceStatus seaweedfs_atom { get; set; }
  public CdnStorageSourceStatus rustfs_atom { get; set; }
 }

 public sealed class CdnStorageCategoriesSummary {
  public int zero_egress_s3 { get; set; }
  public int global_cdn_media { get; set; }
  public int cn_storage_cdn { get; set; }
  public int selfhost_oss_s3 { get; set; }
 }

 public sealed class CdnStorageRadarSummary {
  public int total { get; set; }
  public int live_sources_ok { get; set; }
  public int live_sources_total { get; set; }
  public int live_verified_items { get; set; }
  public int zero_egress_count { get; set; }
  public int hard_cap_count { get; set; }
  public int assassin_ref_count { get; set; }
  public int cn_friendly_count { get; set; }
  public int ffd_verified_count { get; set; }
  public decimal cheapest_vps_cny_mo { get; set; }
  public string cheapest_vps_label { get; set; }
  public decimal cheapest_storage_vps_cny_mo { get; set; }
  public string cheapest_storage_vps_label { get; set; }
  public CdnStorageCategoriesSummary categories { get; set; }
 }

 public sealed class CdnStorageRadarItem {
  public string id { get; set; }
  public string name { get; set; }
  public string vendor { get; set; }
  public string category { get; set; }
  public bool zero_egress { get; set; }
  public bool has_hard_cap { get; set; }
  public bool is_assassin_ref { get; set; }
  public bool cn_friendly { get; set; }
  public string status_level { get; set; }
  public int free_storage_gb { get; set; }
  public int free_egress_gb { get; set; }
  public string free_note { get; set; }
  public decimal storage_usd_gb_mo { get; set; }
  public decimal egress_usd_gb { get; set; }
  public decimal min_monthly_usd { get; set; }
  public decimal selfhost_vps_cny_mo { get; set; }
  public string latest_version { get; set; }
  public string released_at { get; set; }
  public bool ffd_verified { get; set; }
  public bool live_verified { get; set; }
  public string quick_cmd { get; set; }
  public string pitfall_note { get; set; }
  public string url { get; set; }
 }

 public sealed class CdnStorageRadarPayload {
  public string updated_at { get; set; }
  public decimal usd_cny { get; set; }
  public CdnStorageSources sources { get; set; }
  public CdnStorageRadarSummary summary { get; set; }
  public List<CdnStorageRadarItem> items { get; set; }
 }

 internal sealed class CstAtomReleaseInfo {
  public bool Ok;
  public string Version;
  public string ReleasedAt;
  public string ReleaseUrl;
 }

 sealed class CstPriorItem {
  public string LatestVersion;
  public string ReleasedAt;
  public bool FfdVerified;
 }

 sealed class CstVpsBenchmarks {
  public decimal CpuVpsCnyMo;
  public string CpuVpsLabel;
  public decimal StorageVpsCnyMo;
  public string StorageVpsLabel;
 }

 sealed class CstCatalogSpec {
  public string Id;
  public string Name;
  public string Vendor;
  public string Category;
  public bool ZeroEgress;
  public bool HasHardCap;
  public bool IsAssassinRef;
  public bool CnFriendly;
  public string StatusProviderKey;
  public int FreeStorageGb;
  public int FreeEgressGb;
  public string FreeNote;
  public decimal StorageUsdGbMo;
  public decimal EgressUsdGb;
  public decimal MinMonthlyUsd;
  public bool UsesSelfhostVps;
  public string AtomKey;
  public string[] FfdHosts;
  public string QuickCmd;
  public string PitfallNote;
  public string Url;

  public CstCatalogSpec(
   string id,
   string name,
   string vendor,
   string category,
   bool zeroEgress,
   bool hasHardCap,
   bool isAssassinRef,
   bool cnFriendly,
   string statusProviderKey,
   int freeStorageGb,
   int freeEgressGb,
   string freeNote,
   decimal storageUsdGbMo,
   decimal egressUsdGb,
   decimal minMonthlyUsd,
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
   ZeroEgress = zeroEgress;
   HasHardCap = hasHardCap;
   IsAssassinRef = isAssassinRef;
   CnFriendly = cnFriendly;
   StatusProviderKey = statusProviderKey;
   FreeStorageGb = freeStorageGb;
   FreeEgressGb = freeEgressGb;
   FreeNote = freeNote;
   StorageUsdGbMo = storageUsdGbMo;
   EgressUsdGb = egressUsdGb;
   MinMonthlyUsd = minMonthlyUsd;
   UsesSelfhostVps = usesSelfhostVps;
   AtomKey = atomKey;
   FfdHosts = ffdHosts;
   QuickCmd = quickCmd;
   PitfallNote = pitfallNote;
   Url = url;
  }
 }

 static readonly CstCatalogSpec[] cstCatalogSpecs = {
  // ===== 1. zero_egress_s3 (6) =====
  new CstCatalogSpec(
   "cloudflare-r2",
   "Cloudflare R2 ($0 零出站费)",
   "Cloudflare",
   CstCatZeroEgressS3,
   true, false, false, true, "cloudflare",
   10, 0,
   "永久免费 10GB 存储 + 100万次 A 类/1000万次 B 类请求 · 出站永久 $0",
   0.015m, 0m, 0m, false, null,
   new string[] { "cloudflare.com" },
   "wrangler r2 bucket create my-assets && rclone copy ./dist r2:my-assets",
   "出站流量永久零费用彻底防流量刺客；需绑外币卡/PayPal 开通，高频小文件写入需留意 A 类请求 ($4.5/百万次)",
   "https://developers.cloudflare.com/r2/pricing/"),

  new CstCatalogSpec(
   "backblaze-b2-cf",
   "Backblaze B2 + CF 带宽联盟",
   "Backblaze",
   CstCatZeroEgressS3,
   true, true, false, true, null,
   10, 0,
   "免费 10GB 存储 · 直连含 3 倍存储量免费出站 · 走 Cloudflare 带宽联盟出站 $0",
   0.006m, 0m, 0m, false, null,
   new string[] { "backblaze.com" },
   "rclone copy ./backup b2:my-bucket --s3-provider=Other --fast-list",
   "存储仅 $6/TB/月为云端 S3 地板价，且后台原生支持 Caps & Alerts 账单硬封顶；公开分发务必套 CF 带宽联盟免出站费",
   "https://www.backblaze.com/cloud-storage/pricing"),

  new CstCatalogSpec(
   "tigris-global-s3",
   "Tigris Global S3 ($0 零出站费)",
   "Tigris Data",
   CstCatZeroEgressS3,
   true, false, false, false, null,
   5, 0,
   "永久免费 5GB 存储 + 1万次写/10万次读 · 全球自动多区缓存且零出站费",
   0.020m, 0m, 0m, false, null,
   null,
   "aws s3 ls --endpoint-url https://fly.storage.tigris.dev",
   "兼容标准 S3 协议并自动把热点对象缓存至全球边缘；单 GB 存储略高于 R2/B2，适合全球低延迟读多写少资产",
   "https://www.tigrisdata.com/docs/pricing/"),

  new CstCatalogSpec(
   "wasabi-hot-s3",
   "Wasabi Hot Cloud Storage (90天最低期预警)",
   "Wasabi",
   CstCatZeroEgressS3,
   true, false, false, false, null,
   0, 0,
   "无免费层 · 1TB 起购 ($6.99/月) · 合规比例内零出站费与零 API 请求费",
   0.00699m, 0m, 6.99m, false, null,
   null,
   "aws s3 sync ./archive s3://my-bucket --endpoint-url https://s3.wasabisys.com",
   "90 天最低存储计费期预警：提前删文件仍扣满 90 天费用；月下载量超过总存储量 100% 可能触发 Fair Use 限流",
   "https://wasabi.com/pricing"),

  new CstCatalogSpec(
   "digitalocean-spaces",
   "DigitalOcean Spaces (含1TB出站)",
   "DigitalOcean",
   CstCatZeroEgressS3,
   false, false, false, false, null,
   250, 1024,
   "$5/月起含 250GB 存储 + 1TB 免费出站 (内置 CDN)，超额存储 $0.02/GB、出站 $0.01/GB",
   0.020m, 0.010m, 5.00m, false, null,
   new string[] { "digitalocean.com" },
   "s3cmd --host=nyc3.digitaloceanspaces.com ls s3://my-space",
   "中小项目 250GB/1TB 以内固定 $5 极省心；超出 1TB 后按 $0.01/GB 自动计费且无默认硬停服封顶",
   "https://www.digitalocean.com/pricing/spaces-object-storage"),

  new CstCatalogSpec(
   "aws-s3-standard",
   "AWS S3 Standard (流量刺客对照组 $0.09/GB)",
   "AWS",
   CstCatZeroEgressS3,
   false, false, true, false, null,
   0, 100,
   "仅含每月 100GB 公网出站免费额，超出直出公网高达 $0.09/GB ($90/TB) 且无默认封顶",
   0.023m, 0.090m, 0m, false, null,
   new string[] { "aws.amazon.com" },
   "aws s3api put-public-access-block --bucket my-bucket --public-access-block-configuration BlockPublicAcls=true",
   "高危流量刺客对照组：公开桶遭遇脚本刷流或未套 CDN 直出 10TB 即产生近千元美元账单，且 AWS 默认不会自动断流",
   "https://aws.amazon.com/s3/pricing/"),

  // ===== 2. global_cdn_media (5) =====
  new CstCatalogSpec(
   "bunny-cdn-storage",
   "Bunny.net CDN + Storage (硬封顶防刷爆)",
   "Bunny.net",
   CstCatGlobalCdnMedia,
   false, true, false, true, null,
   0, 0,
   "按量预付最低 $1/月 · 欧美标准 $0.01/GB (Volume 仅 $0.005/GB) · 支持账户预算硬封顶",
   0.010m, 0.010m, 1.00m, false, null,
   null,
   "curl -X PUT https://storage.bunnycdn.com/my-zone/app.js -H \"AccessKey: <KEY>\" --data-binary @app.js",
   "后台可设 Monthly Spending Limit 硬封顶防 DDoS 刷爆；亚太/南美单价高于欧美，大流量静态建议选 Volume 节点",
   "https://bunny.net/pricing/"),

  new CstCatalogSpec(
   "cloudflare-cdn",
   "Cloudflare Free / Pro CDN (静态不限流)",
   "Cloudflare",
   CstCatGlobalCdnMedia,
   true, true, false, true, "cloudflare",
   0, 0,
   "Free 版永久 $0 不限流量与免费 SSL/DDoS 防护 · 需自备源站存储 (R2/B2/VPS)",
   0m, 0m, 0m, false, null,
   new string[] { "cloudflare.com" },
   "curl -I https://cdn.example.com/static/app.js | grep -i cf-cache-status",
   "Free/Pro 套餐静态缓存不限带宽且无超额账单风险；严禁违反 ToS 将纯免费 CDN 用于大体积视频点播或网盘盗链",
   "https://www.cloudflare.com/plans/"),

  new CstCatalogSpec(
   "aws-cloudfront",
   "AWS CloudFront (1TB免费后 $0.085/GB)",
   "AWS",
   CstCatGlobalCdnMedia,
   false, false, true, false, null,
   0, 1024,
   "永久免费层每月 1TB 出站 + 1000万次 HTTP 请求，超额欧美 $0.085/GB、亚太 $0.12/GB",
   0.023m, 0.085m, 0m, false, null,
   new string[] { "aws.amazon.com" },
   "aws cloudfront create-invalidation --distribution-id <DIST_ID> --paths \"/*\"",
   "1TB 免费额以内零成本极香，但无原生硬封顶断流；一旦被刷爆超 1TB 即按 $0.085-$0.12/GB 计费，须配 WAF/Budgets",
   "https://aws.amazon.com/cloudfront/pricing/"),

  new CstCatalogSpec(
   "vercel-blob-edge",
   "Vercel Blob / Fast Edge ($0.15/GB 刺客高危预警)",
   "Vercel",
   CstCatGlobalCdnMedia,
   false, false, true, false, "vercel",
   1, 100,
   "Hobby 免费 100GB/月 (仅非商)；Pro 含 1TB，超额 Fast Data Transfer 高达 $0.15/GB",
   0.023m, 0.150m, 0m, false, null,
   new string[] { "vercel.com" },
   "npx vercel blob put ./asset.png && npx vercel env pull",
   "高危流量刺客预警：默认超额出站 $0.15/GB 远超 AWS S3；大图/视频/安装包切勿放 Vercel，须手动开启 Spend Management",
   "https://vercel.com/pricing"),

  new CstCatalogSpec(
   "jsdelivr-github-releases",
   "jsDelivr + GitHub Releases 开源静态分发",
   "jsDelivr / GitHub",
   CstCatGlobalCdnMedia,
   true, true, false, true, null,
   100, 0,
   "100% 永久免费开源静态资源/npm/GitHub 加速分发 · 零账单风险 · 单文件有体积限制",
   0m, 0m, 0m, false, null,
   new string[] { "jsdelivr.com", "github.com" },
   "curl -I https://cdn.jsdelivr.net/gh/<USER>/<REPO>@v1.0.0/dist/bundle.min.js",
   "纯静态开源库/图标/JS 零成本首选且不可能刷爆账单；GitHub 仓库走 jsDelivr 限单文件 20MB 且国内偶发 DNS 波动",
   "https://www.jsdelivr.com/"),

  // ===== 3. cn_storage_cdn (5) =====
  new CstCatalogSpec(
   "tencent-cos-edgeone",
   "腾讯云 COS + EdgeOne 免费/个人版",
   "腾讯云",
   CstCatCnStorageCdn,
   false, true, false, true, null,
   50, 100,
   "COS 新客 50GB 体验 + EdgeOne 免费/个人版含安全加速与防刷封顶，超额流量包约 ¥0.15/GB",
   0.0165m, 0.022m, 0m, false, null,
   null,
   "coscmd config -a <SECRET_ID> -s <SECRET_KEY> -b mybucket-1250000000 -r ap-shanghai",
   "国内访问极快且支持封顶停服防恶意刷流；务必关闭 COS 默认公网直读并强制走 CDN/EdgeOne，避免直出 ¥0.50/GB",
   "https://cloud.tencent.com/product/cos"),

  new CstCatalogSpec(
   "aliyun-oss-cdn",
   "阿里云 OSS + 国内 CDN 流量包",
   "阿里云",
   CstCatCnStorageCdn,
   false, true, false, true, null,
   0, 0,
   "国内企业级最稳方案 · 须预购 CDN 流量包 (约 ¥0.18/GB) 并配置带宽封顶阈值",
   0.0166m, 0.025m, 0m, false, null,
   null,
   "ossutil cp -r ./dist oss://my-bucket/assets/ --update",
   "切忌开启 OSS 外网直连 (¥0.50/GB 高价刺客)；务必配置私有桶回源 + CDN 带宽封顶自动下线 + Referer 防盗链",
   "https://www.aliyun.com/product/oss"),

  new CstCatalogSpec(
   "qiniu-kodo",
   "七牛云 Kodo 对象存储 (10GB免费)",
   "七牛云",
   CstCatCnStorageCdn,
   false, true, false, true, null,
   10, 10,
   "实名账号永久免费 10GB 标准存储 + 每月 10GB 国内 HTTP 下载流量",
   0.0138m, 0.029m, 0m, false, null,
   null,
   "qshell qupload2 --src-dir=./dist --bucket=my-kodo --thread-count=4",
   "测试域名 30 天回收且仅支持 HTTP，生产需自备已备案域名；务必在控制台开启用量封顶与 IP 频控防盗刷 HTTPS 流量",
   "https://www.qiniu.com/prices/kodo"),

  new CstCatalogSpec(
   "upyun-uss-league",
   "又拍云 USS + 又拍云联盟 (10G+15G免费)",
   "又拍云",
   CstCatCnStorageCdn,
   false, true, false, true, null,
   10, 15,
   "加入又拍云联盟 (页脚挂标) 享每月 10GB 存储 + 15GB 免费流量，支持单日流量封顶",
   0.0180m, 0.028m, 0m, false, null,
   null,
   "upx login <BUCKET> <OP> <PASS> && upx sync ./dist /assets",
   "独立博客与个人图床性价比极佳，原生支持日流量封顶停服；加入免费联盟需已备案域名且在网站底部保留标识",
   "https://www.upyun.com/league"),

  new CstCatalogSpec(
   "dogecloud-oss-cdn",
   "多吉云 DogeCloud (融合CDN+点播)",
   "多吉云",
   CstCatCnStorageCdn,
   false, true, false, true, null,
   10, 20,
   "每月免费 10GB 存储 + 20GB 融合 CDN 流量 · 原生防盗刷带宽封顶 · 流量包低至 ¥0.13/GB",
   0.0140m, 0.018m, 0m, false, null,
   null,
   "curl -s https://api.dogecloud.com/auth/tmp_token.json -H \"Authorization: TOKEN <ACCESS>:<SIGN>\"",
   "多厂商融合调度且对个人站长友好，后台自带防刷封顶与免费证书；国内加速节点同样要求绑定已 ICP 备案域名",
   "https://www.dogecloud.com/price"),

  // ===== 4. selfhost_oss_s3 (4) =====
  new CstCatalogSpec(
   "rustfs-oss-s3",
   "RustFS (Rust 高性能开源 S3)",
   "RustFS (Apache-2.0)",
   CstCatSelfhostOssS3,
   true, true, false, true, null,
   0, 0,
   "Apache-2.0 开源 $0 · 仅付自建 VPS 固定月租 · 零出站天价账单风险",
   0m, 0m, 0m, true, "rustfs",
   null,
   "docker run -d --name rustfs -p 9000:9000 -p 9001:9001 -v /data:/data rustfs/rustfs:latest /data",
   "纯 Rust 编写内存占用极低且无 MinIO AGPL 商用顾虑；生产部署需挂载独立持久化卷并定期异地快照备份",
   "https://github.com/rustfs/rustfs"),

  new CstCatalogSpec(
   "minio-oss-s3",
   "MinIO (经典 S3 开源兼容)",
   "MinIO (AGPLv3)",
   CstCatSelfhostOssS3,
   true, true, false, true, null,
   0, 0,
   "AGPLv3 开源自建 $0 · 100% S3 生态兼容 · 仅付固定 VPS 成本可控封顶",
   0m, 0m, 0m, true, "minio",
   null,
   "docker run -d --name minio -p 9000:9000 -p 9001:9001 -v /data:/data quay.io/minio/minio server /data --console-address :9001",
   "生态最成熟但社区版已收紧 Web 控制台高级管理功能且为 AGPLv3；内网/对象存储服务需搭配反代或 mc CLI 管理",
   "https://github.com/minio/minio"),

  new CstCatalogSpec(
   "seaweedfs-oss-s3",
   "SeaweedFS (海量小文件分布式 S3)",
   "SeaweedFS (Apache-2.0)",
   CstCatSelfhostOssS3,
   true, true, false, true, null,
   0, 0,
   "Apache-2.0 开源 $0 · O(1) 磁盘寻道专治千万级小文件 · VPS 固定成本封顶",
   0m, 0m, 0m, true, "seaweedfs",
   null,
   "docker run -d --name seaweedfs -p 8333:8333 -v /data:/data chrislusf/seaweedfs server -s3 -dir=/data",
   "自带 S3 网关、Filer 与跨机房复制，极适合图片/文档/RAG 切片等海量小文件场景；集群部署需规划好 Master 节点",
   "https://github.com/seaweedfs/seaweedfs"),

  new CstCatalogSpec(
   "garage-caddy-cf",
   "Garage / Caddy 自建源站 + CF 免流加速",
   "Deuxfleurs / Caddy",
   CstCatSelfhostOssS3,
   true, true, false, true, null,
   0, 0,
   "AGPLv3/Apache 极轻量自建 ($0 软件) + 低配 VPS + Cloudflare 缓存免流",
   0m, 0m, 0m, true, null,
   new string[] { "cloudflare.com" },
   "caddy file-server --root /srv/assets --listen :8080 && docker run -d dxflrs/garage:v1.0.1",
   "极低内存 (128MB RAM 起) 即可在廉价大盘鸡跑 S3 或静态源站，外层套 CF 缓存吸收突发流量，月账单 100% 锁定 VPS 价",
   "https://garagehq.deuxfleurs.fr/")
 };

 static string CstCleanText(string value, int maxLen) {
  if (string.IsNullOrWhiteSpace(value)) return "";
  string cleaned;
  try {
   cleaned = cstControlCharRegex.Replace(value, " ").Trim();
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

 static decimal CstRoundClean(decimal value, int decimals) {
  decimal rounded = Math.Round(value, decimals, MidpointRounding.AwayFromZero);
  if (rounded == 0m) return 0m;
  string fmt = decimals <= 2 ? "0.##" : (decimals == 3 ? "0.###" : (decimals == 4 ? "0.####" : "0.#####"));
  decimal clean;
  if (decimal.TryParse(rounded.ToString(fmt, CultureInfo.InvariantCulture), NumberStyles.Number, CultureInfo.InvariantCulture, out clean)) {
   return clean;
  }
  return rounded;
 }

 static bool CstTryParseDecimal(object raw, out decimal value) {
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

 static bool CstParseBool(object raw) {
  if (raw == null) return false;
  if (raw is bool) return (bool)raw;
  string s = Convert.ToString(raw, CultureInfo.InvariantCulture);
  if (string.IsNullOrWhiteSpace(s)) return false;
  s = s.Trim();
  return string.Equals(s, "true", StringComparison.OrdinalIgnoreCase) || string.Equals(s, "1", StringComparison.Ordinal);
 }

 static string CstGetDictString(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return "";
  return Convert.ToString(obj, CultureInfo.InvariantCulture) ?? "";
 }

 static string CstSanitizeHttpsUrl(string rawUrl) {
  if (string.IsNullOrWhiteSpace(rawUrl)) return "";
  Uri parsed;
  if (Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out parsed) && IsSafeHttpsUri(parsed)) {
   return parsed.AbsoluteUri;
  }
  return "";
 }

 static string CstNormalizeIsoTimestamp(string raw) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  DateTimeOffset dt;
  if (DateTimeOffset.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt)) {
   return dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  }
  return CstCleanText(raw, 24);
 }

 static bool CstTryReadUsdCnyFromFxFile(string path, out decimal rate) {
  rate = 0m;
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
  try {
   string raw = ReadTextReadOnlyShared(path);
   if (!IsLikelyValidJson(raw)) return false;
   var root = Codec().DeserializeObject(raw) as Dictionary<string, object>;
   if (root == null) return false;

   object topRateObj;
   decimal parsed;
   if (root.TryGetValue("usd_cny", out topRateObj) && CstTryParseDecimal(topRateObj, out parsed)) {
    if (parsed >= CdnStorageMinUsdCny && parsed <= CdnStorageMaxUsdCny) {
     rate = CstRoundClean(parsed, 4);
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
      if (!string.Equals(CstGetDictString(cur, "code").Trim(), "USD", StringComparison.OrdinalIgnoreCase)) continue;
      object cnyObj;
      if (cur.TryGetValue("cny_per_unit", out cnyObj) && CstTryParseDecimal(cnyObj, out parsed)) {
       if (parsed >= CdnStorageMinUsdCny && parsed <= CdnStorageMaxUsdCny) {
        rate = CstRoundClean(parsed, 4);
        return true;
       }
      }
      object upcObj;
      decimal upc;
      if (cur.TryGetValue("units_per_cny", out upcObj) && CstTryParseDecimal(upcObj, out upc) && upc > 0.05m) {
       decimal inv = 1m / upc;
       if (inv >= CdnStorageMinUsdCny && inv <= CdnStorageMaxUsdCny) {
        rate = CstRoundClean(inv, 4);
        return true;
       }
      }
     }
    }
   }
  } catch (Exception) { }
  return false;
 }

 static bool CstTryReadUsdCnyFromHead(string path, out decimal rate) {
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
    var m = cstUsdCnyHeadRegex.Match(head);
    decimal parsed;
    if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)) {
     if (parsed >= CdnStorageMinUsdCny && parsed <= CdnStorageMaxUsdCny) {
      rate = CstRoundClean(parsed, 4);
      return true;
     }
    }
   } catch (RegexMatchTimeoutException) { }
  } catch (Exception) { }
  return false;
 }

 internal static decimal ReadCdnStorageUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return CdnStorageFallbackUsdCny;
  decimal rate;
  if (CstTryReadUsdCnyFromFxFile(Path.Combine(cacheDir, "live-fx-payment.json"), out rate)) {
   return rate;
  }
  if (CstTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-sms-prices.json"), out rate)) {
   return rate;
  }
  if (CstTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-model-radar.json"), out rate)) {
   return rate;
  }
  return CdnStorageFallbackUsdCny;
 }

 static Dictionary<string, string> CstParseApiStatusLevels(string statusRaw) {
  var levels = new Dictionary<string, string>(4, StringComparer.OrdinalIgnoreCase);
  if (string.IsNullOrWhiteSpace(statusRaw) || !IsLikelyValidJson(statusRaw)) return levels;
  try {
   var root = Codec().DeserializeObject(statusRaw) as Dictionary<string, object>;
   if (root == null) return levels;
   object provObj;
   if (!root.TryGetValue("providers", out provObj)) return levels;
   var list = provObj as IList;
   if (list == null) return levels;
   for (int i = 0; i < list.Count; i++) {
    var row = list[i] as Dictionary<string, object>;
    if (row == null) continue;
    string id = CstGetDictString(row, "id").Trim().ToLowerInvariant();
    string level = CstGetDictString(row, "level").Trim().ToLowerInvariant();
    if (string.IsNullOrEmpty(id)) continue;
    if (level != "ok" && level != "warn" && level != "err") level = "na";
    levels[id] = level;
   }
  } catch (Exception) { }
  return levels;
 }

 static CstVpsBenchmarks CstParseVpsBenchmarks(string vpsRaw, decimal usdCny) {
  var result = new CstVpsBenchmarks {
   CpuVpsCnyMo = CstRoundClean(CdnStorageFallbackVpsUsdMo * usdCny, 2),
   CpuVpsLabel = "1C/1G 入门 VPS 基准",
   StorageVpsCnyMo = CstRoundClean(CdnStorageFallbackStorageVpsUsdMo * usdCny, 2),
   StorageVpsLabel = "100GB+ 大盘 Storage VPS 基准"
  };
  if (string.IsNullOrWhiteSpace(vpsRaw) || !IsLikelyValidJson(vpsRaw)) return result;

  try {
   var root = Codec().DeserializeObject(vpsRaw) as Dictionary<string, object>;
   if (root == null) return result;
   object rowsObj;
   if (!root.TryGetValue("rows", out rowsObj)) return result;
   var rows = rowsObj as IList;
   if (rows == null || rows.Count == 0) return result;

   decimal bestCpuUsd = decimal.MaxValue;
   string bestCpuLabel = "";
   decimal bestStorageUsd = decimal.MaxValue;
   string bestStorageLabel = "";

   for (int i = 0; i < rows.Count; i++) {
    var row = rows[i] as Dictionary<string, object>;
    if (row == null) continue;
    object pObj, cObj, rObj, sObj;
    decimal priceUsd, vcpu, ramGb, storageGb;
    if (!row.TryGetValue("price_usd_month", out pObj) || !CstTryParseDecimal(pObj, out priceUsd) || priceUsd <= 0.2m) continue;
    if (!row.TryGetValue("vcpu", out cObj) || !CstTryParseDecimal(cObj, out vcpu) || vcpu < 1m) continue;
    if (!row.TryGetValue("ram_gb", out rObj) || !CstTryParseDecimal(rObj, out ramGb) || ramGb < 0.5m) continue;
    storageGb = 0m;
    if (row.TryGetValue("storage_gb", out sObj)) CstTryParseDecimal(sObj, out storageGb);

    string prov = CstCleanText(CstGetDictString(row, "provider"), 24);
    string plan = CstCleanText(CstGetDictString(row, "plan"), 28);
    string baseLabel = string.IsNullOrEmpty(plan) ? prov : (prov + " " + plan);

    if (ramGb >= 1m && storageGb >= 20m && priceUsd < bestCpuUsd) {
     bestCpuUsd = priceUsd;
     bestCpuLabel = baseLabel + " (" + Convert.ToInt32(Math.Floor(storageGb)).ToString(CultureInfo.InvariantCulture) + "GB)";
    }
    if (storageGb >= 100m && priceUsd < bestStorageUsd) {
     bestStorageUsd = priceUsd;
     bestStorageLabel = baseLabel + " (" + Convert.ToInt32(Math.Floor(storageGb)).ToString(CultureInfo.InvariantCulture) + "GB)";
    }
   }

   if (bestCpuUsd < decimal.MaxValue) {
    result.CpuVpsCnyMo = CstRoundClean(bestCpuUsd * usdCny, 2);
    result.CpuVpsLabel = CstCleanText(bestCpuLabel, 44);
   }
   if (bestStorageUsd < decimal.MaxValue) {
    result.StorageVpsCnyMo = CstRoundClean(bestStorageUsd * usdCny, 2);
    result.StorageVpsLabel = CstCleanText(bestStorageLabel, 44);
   }
  } catch (Exception) { }

  return result;
 }

 static void CstAddNormalizedHost(HashSet<string> hosts, string rawUrl) {
  if (hosts == null || string.IsNullOrWhiteSpace(rawUrl)) return;
  Uri parsed;
  if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out parsed)) return;
  string h = (parsed.Host ?? "").Trim().ToLowerInvariant();
  if (h.StartsWith("www.", StringComparison.Ordinal)) h = h.Substring(4);
  if (!string.IsNullOrEmpty(h)) hosts.Add(h);
 }

 static void CstCollectUrlsFromObject(object obj, HashSet<string> hosts, int depth) {
  if (obj == null || depth > 5) return;
  var dict = obj as Dictionary<string, object>;
  if (dict != null) {
   foreach (var kv in dict) {
    string s = kv.Value as string;
    if (s != null) {
     if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
      || s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) {
      CstAddNormalizedHost(hosts, s);
     }
    } else {
     CstCollectUrlsFromObject(kv.Value, hosts, depth + 1);
    }
   }
   return;
  }
  var list = obj as IList;
  if (list != null) {
   for (int i = 0; i < list.Count; i++) {
    CstCollectUrlsFromObject(list[i], hosts, depth + 1);
   }
  }
 }

 static HashSet<string> CstReadLocalFreeForDevHosts(string cacheDir) {
  var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  if (string.IsNullOrEmpty(cacheDir) || !Directory.Exists(cacheDir)) return hosts;

  try {
   string[] candidateFiles = Directory.GetFiles(cacheDir, "*free*dev*.json");
   for (int f = 0; f < candidateFiles.Length; f++) {
    string raw = ReadCstOptionalFile(candidateFiles[f]);
    if (string.IsNullOrEmpty(raw)) continue;
    object parsed = Codec().DeserializeObject(raw);
    CstCollectUrlsFromObject(parsed, hosts, 0);
   }
  } catch (Exception) { }

  try {
   string ciRaw = ReadCstOptionalFile(Path.Combine(cacheDir, "live-cloud-infra.json"));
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
       if (row.TryGetValue("ffd_verified", out fvObj) && CstParseBool(fvObj)) {
        CstAddNormalizedHost(hosts, CstGetDictString(row, "url"));
       }
      }
     }
    }
   }
  } catch (Exception) { }

  try {
   string benRaw = ReadCstOptionalFile(Path.Combine(cacheDir, "benefits-v3.json"));
   if (!string.IsNullOrEmpty(benRaw)) {
    var list = Codec().DeserializeObject(benRaw) as IList;
    if (list != null) {
     for (int i = 0; i < list.Count; i++) {
      var row = list[i] as Dictionary<string, object>;
      if (row == null) continue;
      string site = CstGetDictString(row, "site");
      if (site.IndexOf("Free for Dev", StringComparison.OrdinalIgnoreCase) >= 0
       || site.IndexOf("free-for-dev", StringComparison.OrdinalIgnoreCase) >= 0) {
       CstAddNormalizedHost(hosts, CstGetDictString(row, "url"));
      }
     }
    }
   }
  } catch (Exception) { }

  return hosts;
 }

 static bool CstMatchesFfdHosts(CstCatalogSpec spec, HashSet<string> ffdHosts) {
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

 static bool CstIsRollingTag(string tag) {
  if (string.IsNullOrWhiteSpace(tag)) return true;
  try {
   return cstRollingTagRegex.IsMatch(tag.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static bool CstIsPrereleaseTag(string tag) {
  if (string.IsNullOrWhiteSpace(tag)) return true;
  try {
   return cstPrereleaseTagRegex.IsMatch(tag.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static string CstNormalizeReleaseTag(string rawTag) {
  string cleaned = CstCleanText(rawTag, 36);
  if (string.IsNullOrEmpty(cleaned)) return "";
  try {
   if (cstNumericSemverRegex.IsMatch(cleaned)) {
    return "v" + cleaned;
   }
  } catch (RegexMatchTimeoutException) { }
  return cleaned;
 }

 static string CstExtractReleaseVersion(string releaseUrl, string entryId, string entryTitle) {
  if (!string.IsNullOrEmpty(releaseUrl)) {
   try {
    var m = cstReleaseTagUrlRegex.Match(releaseUrl);
    if (m.Success) {
     string rawTag = m.Groups[1].Value;
     try { rawTag = Uri.UnescapeDataString(rawTag); } catch (Exception) { }
     rawTag = rawTag.Trim('/');
     string norm = CstNormalizeReleaseTag(rawTag);
     if (!string.IsNullOrEmpty(norm)) return norm;
    }
   } catch (RegexMatchTimeoutException) { }
  }
  if (!string.IsNullOrEmpty(entryId)) {
   try {
    var m = cstAtomIdTagRegex.Match(entryId);
    if (m.Success) {
     string norm = CstNormalizeReleaseTag(m.Groups[1].Value);
     if (!string.IsNullOrEmpty(norm)) return norm;
    }
   } catch (RegexMatchTimeoutException) { }
  }
  return CstNormalizeReleaseTag(entryTitle);
 }

 internal static CstAtomReleaseInfo ParseCdnStorageAtom(string xmlRaw, string fallbackRepo) {
  var result = new CstAtomReleaseInfo { Ok = false, Version = "", ReleasedAt = "", ReleaseUrl = "" };
  if (string.IsNullOrWhiteSpace(xmlRaw)) return result;

  try {
   var settings = new XmlReaderSettings {
    DtdProcessing = DtdProcessing.Prohibit,
    XmlResolver = null,
    MaxCharactersInDocument = 8000000,
    IgnoreComments = true,
    IgnoreWhitespace = true
   };

   CstAtomReleaseInfo firstCandidate = null;
   CstAtomReleaseInfo nonRollingCandidate = null;
   CstAtomReleaseInfo stableSubPkgCandidate = null;
   CstAtomReleaseInfo stableMainCandidate = null;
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

      string safeLink = CstSanitizeHttpsUrl(linkHref);
      if (string.IsNullOrEmpty(safeLink) && !string.IsNullOrEmpty(fallbackRepo)) {
       safeLink = CstSanitizeHttpsUrl("https://github.com/" + fallbackRepo + "/releases");
      }
      string version = CstExtractReleaseVersion(safeLink, entryId, title);
      string normDate = CstNormalizeIsoTimestamp(updated);

      if (!string.IsNullOrEmpty(version)) {
       var cand = new CstAtomReleaseInfo {
        Ok = true,
        Version = version,
        ReleasedAt = normDate,
        ReleaseUrl = safeLink
       };
       if (firstCandidate == null) firstCandidate = cand;
       bool isRolling = CstIsRollingTag(version);
       bool isPrerelease = CstIsPrereleaseTag(version);
       bool isSubPkg = version.IndexOf('/') >= 0;

       if (!isRolling && nonRollingCandidate == null) {
        nonRollingCandidate = cand;
       }
       if (!isRolling && !isPrerelease) {
        if (!isSubPkg) {
         stableMainCandidate = cand;
         break;
        }
        if (stableSubPkgCandidate == null) {
         stableSubPkgCandidate = cand;
        }
       }
      }

      // Stop strictly after the first 6 <entry> elements so ~2.2 MB Atom feeds parse in < 5 ms.
      if (entriesSeen >= CdnStorageAtomMaxEntries) break;
     }
    }
   }

   if (stableMainCandidate != null) return stableMainCandidate;
   if (stableSubPkgCandidate != null) return stableSubPkgCandidate;
   if (nonRollingCandidate != null) return nonRollingCandidate;
   if (firstCandidate != null) return firstCandidate;
  } catch (Exception) { }

  return result;
 }

 static Dictionary<string, CstPriorItem> ParseExistingCdnStorageCache(string existingRaw, out Dictionary<string, CstAtomReleaseInfo> priorSources) {
  priorSources = new Dictionary<string, CstAtomReleaseInfo>(4, StringComparer.OrdinalIgnoreCase);
  var map = new Dictionary<string, CstPriorItem>(24, StringComparer.OrdinalIgnoreCase);
  if (string.IsNullOrWhiteSpace(existingRaw) || !IsLikelyValidJson(existingRaw)) return map;
  try {
   var root = Codec().DeserializeObject(existingRaw) as Dictionary<string, object>;
   if (root == null) return map;

   object sourcesObj;
   if (root.TryGetValue("sources", out sourcesObj)) {
    var srcDict = sourcesObj as Dictionary<string, object>;
    if (srcDict != null) {
     string[] keys = { "minio_atom", "seaweedfs_atom", "rustfs_atom" };
     string[] mapKeys = { "minio", "seaweedfs", "rustfs" };
     for (int i = 0; i < keys.Length; i++) {
      object sObj;
      if (srcDict.TryGetValue(keys[i], out sObj)) {
       var sd = sObj as Dictionary<string, object>;
       if (sd == null) continue;
       string ver = CstCleanText(CstGetDictString(sd, "version"), 36);
       string relAt = CstNormalizeIsoTimestamp(CstGetDictString(sd, "released_at"));
       string sUrl = CstSanitizeHttpsUrl(CstGetDictString(sd, "url"));
       if (!string.IsNullOrEmpty(ver)) {
        priorSources[mapKeys[i]] = new CstAtomReleaseInfo {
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
    string id = CstCleanText(CstGetDictString(row, "id"), 48);
    if (string.IsNullOrEmpty(id)) continue;
    object ffdObj;
    bool ffd = row.TryGetValue("ffd_verified", out ffdObj) && CstParseBool(ffdObj);
    map[id] = new CstPriorItem {
     LatestVersion = CstCleanText(CstGetDictString(row, "latest_version"), 36),
     ReleasedAt = CstNormalizeIsoTimestamp(CstGetDictString(row, "released_at")),
     FfdVerified = ffd
    };
   }
  } catch (Exception) {
   map.Clear();
   priorSources.Clear();
  }
  return map;
 }

 static CdnStorageSourceStatus BuildCstSourceStatus(
  string repoName,
  string key,
  string fallbackReleasesUrl,
  Dictionary<string, CstAtomReleaseInfo> liveAtoms,
  Dictionary<string, CstAtomReleaseInfo> priorSources) {
  CstAtomReleaseInfo live = null;
  if (liveAtoms != null) liveAtoms.TryGetValue(key, out live);
  CstAtomReleaseInfo prior = null;
  if (priorSources != null) priorSources.TryGetValue(key, out prior);
  bool ok = live != null && live.Ok;
  string url = ok ? CstSanitizeHttpsUrl(live.ReleaseUrl) : "";
  if (string.IsNullOrEmpty(url)) url = CstSanitizeHttpsUrl(fallbackReleasesUrl);
  return new CdnStorageSourceStatus {
   ok = ok,
   repo_name = repoName,
   version = ok ? CstCleanText(live.Version, 36) : (prior != null ? prior.Version : ""),
   released_at = ok ? CstNormalizeIsoTimestamp(live.ReleasedAt) : (prior != null ? prior.ReleasedAt : ""),
   url = url
  };
 }

 internal static string BuildCdnStorageRadarJson(
  Dictionary<string, CstAtomReleaseInfo> liveAtoms,
  string apiStatusRaw,
  string vpsPricesRaw,
  HashSet<string> ffdHosts,
  string existingCacheRaw,
  decimal usdCny) {
  Dictionary<string, CstAtomReleaseInfo> priorSources;
  var priorItems = ParseExistingCdnStorageCache(existingCacheRaw, out priorSources);

  decimal safeFx = (usdCny >= CdnStorageMinUsdCny && usdCny <= CdnStorageMaxUsdCny)
   ? CstRoundClean(usdCny, 4)
   : CdnStorageFallbackUsdCny;

  var srcMinio = BuildCstSourceStatus("MinIO", "minio", "https://github.com/minio/minio/releases", liveAtoms, priorSources);
  var srcSeaweedfs = BuildCstSourceStatus("SeaweedFS", "seaweedfs", "https://github.com/seaweedfs/seaweedfs/releases", liveAtoms, priorSources);
  var srcRustfs = BuildCstSourceStatus("RustFS", "rustfs", "https://github.com/rustfs/rustfs/releases", liveAtoms, priorSources);

  int liveSourcesOk = (srcMinio.ok ? 1 : 0) + (srcSeaweedfs.ok ? 1 : 0) + (srcRustfs.ok ? 1 : 0);

  // All-fail guard: preserve existing valid cache untouched when all 3 Atom feeds fail.
  if (liveSourcesOk == 0 && priorItems.Count > 0) {
   return null;
  }

  var statusMap = CstParseApiStatusLevels(apiStatusRaw);
  var vpsBench = CstParseVpsBenchmarks(vpsPricesRaw, safeFx);

  var items = new List<CdnStorageRadarItem>(cstCatalogSpecs.Length);
  int catZeroEgress = 0, catGlobalCdn = 0, catCnStorage = 0, catSelfhost = 0;
  int liveVerifiedItems = 0, zeroEgressCount = 0, hardCapCount = 0, assassinRefCount = 0, cnFriendlyCount = 0, ffdVerifiedCount = 0;

  for (int i = 0; i < cstCatalogSpecs.Length; i++) {
   var spec = cstCatalogSpecs[i];
   string safeUrl = CstSanitizeHttpsUrl(spec.Url);
   if (string.IsNullOrEmpty(safeUrl)) continue;

   CstAtomReleaseInfo liveRel = null;
   CstAtomReleaseInfo priorSrc = null;
   if (!string.IsNullOrEmpty(spec.AtomKey)) {
    if (liveAtoms != null) liveAtoms.TryGetValue(spec.AtomKey, out liveRel);
    priorSources.TryGetValue(spec.AtomKey, out priorSrc);
   }
   CstPriorItem priorItem = null;
   priorItems.TryGetValue(spec.Id, out priorItem);

   bool liveVerified = false;
   string latestVer = "";
   string releasedAt = "";

   if (liveRel != null && liveRel.Ok) {
    latestVer = CstCleanText(liveRel.Version, 36);
    releasedAt = CstNormalizeIsoTimestamp(liveRel.ReleasedAt);
    liveVerified = true;
   } else if (priorItem != null && !string.IsNullOrEmpty(priorItem.LatestVersion)) {
    latestVer = CstCleanText(priorItem.LatestVersion, 36);
    releasedAt = CstNormalizeIsoTimestamp(priorItem.ReleasedAt);
   } else if (priorSrc != null && !string.IsNullOrEmpty(priorSrc.Version)) {
    latestVer = CstCleanText(priorSrc.Version, 36);
    releasedAt = CstNormalizeIsoTimestamp(priorSrc.ReleasedAt);
   }

   string statusLevel = "na";
   if (!string.IsNullOrEmpty(spec.StatusProviderKey)) {
    string mapped;
    if (statusMap.TryGetValue(spec.StatusProviderKey, out mapped) && !string.IsNullOrEmpty(mapped)) {
     statusLevel = mapped;
    }
   }

   bool ffdVerified = CstMatchesFfdHosts(spec, ffdHosts) || (priorItem != null && priorItem.FfdVerified);
   decimal selfhostVpsCny = spec.UsesSelfhostVps ? vpsBench.CpuVpsCnyMo : 0m;

   if (string.Equals(spec.Category, CstCatZeroEgressS3, StringComparison.Ordinal)) catZeroEgress++;
   else if (string.Equals(spec.Category, CstCatGlobalCdnMedia, StringComparison.Ordinal)) catGlobalCdn++;
   else if (string.Equals(spec.Category, CstCatCnStorageCdn, StringComparison.Ordinal)) catCnStorage++;
   else if (string.Equals(spec.Category, CstCatSelfhostOssS3, StringComparison.Ordinal)) catSelfhost++;

   if (liveVerified) liveVerifiedItems++;
   if (spec.ZeroEgress) zeroEgressCount++;
   if (spec.HasHardCap) hardCapCount++;
   if (spec.IsAssassinRef) assassinRefCount++;
   if (spec.CnFriendly) cnFriendlyCount++;
   if (ffdVerified) ffdVerifiedCount++;

   items.Add(new CdnStorageRadarItem {
    id = spec.Id,
    name = spec.Name,
    vendor = spec.Vendor,
    category = spec.Category,
    zero_egress = spec.ZeroEgress,
    has_hard_cap = spec.HasHardCap,
    is_assassin_ref = spec.IsAssassinRef,
    cn_friendly = spec.CnFriendly,
    status_level = statusLevel,
    free_storage_gb = spec.FreeStorageGb,
    free_egress_gb = spec.FreeEgressGb,
    free_note = CstCleanText(spec.FreeNote, 64),
    storage_usd_gb_mo = CstRoundClean(spec.StorageUsdGbMo, 5),
    egress_usd_gb = CstRoundClean(spec.EgressUsdGb, 4),
    min_monthly_usd = CstRoundClean(spec.MinMonthlyUsd, 2),
    selfhost_vps_cny_mo = selfhostVpsCny,
    latest_version = latestVer,
    released_at = releasedAt,
    ffd_verified = ffdVerified,
    live_verified = liveVerified,
    quick_cmd = CstCleanText(spec.QuickCmd, 140),
    pitfall_note = CstCleanText(spec.PitfallNote, 84),
    url = safeUrl
   });
  }

  var payload = new CdnStorageRadarPayload {
   updated_at = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
   usd_cny = safeFx,
   sources = new CdnStorageSources {
    minio_atom = srcMinio,
    seaweedfs_atom = srcSeaweedfs,
    rustfs_atom = srcRustfs
   },
   summary = new CdnStorageRadarSummary {
    total = items.Count,
    live_sources_ok = liveSourcesOk,
    live_sources_total = 3,
    live_verified_items = liveVerifiedItems,
    zero_egress_count = zeroEgressCount,
    hard_cap_count = hardCapCount,
    assassin_ref_count = assassinRefCount,
    cn_friendly_count = cnFriendlyCount,
    ffd_verified_count = ffdVerifiedCount,
    cheapest_vps_cny_mo = vpsBench.CpuVpsCnyMo,
    cheapest_vps_label = vpsBench.CpuVpsLabel,
    cheapest_storage_vps_cny_mo = vpsBench.StorageVpsCnyMo,
    cheapest_storage_vps_label = vpsBench.StorageVpsLabel,
    categories = new CdnStorageCategoriesSummary {
     zero_egress_s3 = catZeroEgress,
     global_cdn_media = catGlobalCdn,
     cn_storage_cdn = catCnStorage,
     selfhost_oss_s3 = catSelfhost
    }
   },
   items = items
  };

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  // Progressive trimmer to strictly guarantee UTF-8 no BOM payload <= 26,624 bytes
  if (utf8NoBom.GetByteCount(serialized) > CdnStorageMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = CstCleanText(payload.items[i].pitfall_note, 52);
    payload.items[i].quick_cmd = CstCleanText(payload.items[i].quick_cmd, 96);
    payload.items[i].free_note = CstCleanText(payload.items[i].free_note, 42);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > CdnStorageMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = CstCleanText(payload.items[i].pitfall_note, 28);
    payload.items[i].quick_cmd = CstCleanText(payload.items[i].quick_cmd, 64);
    payload.items[i].free_note = CstCleanText(payload.items[i].free_note, 26);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > CdnStorageMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = "";
    payload.items[i].quick_cmd = CstCleanText(payload.items[i].quick_cmd, 42);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > CdnStorageMaxPayloadBytes) {
   return null;
  }

  return serialized;
 }

 static async Task<string> ReadCstBoundedStringAsync(HttpResponseMessage resp, int maxBytes, CancellationToken ct) {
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

 static async Task<string> FetchCdnStorageAtomAsync(HttpClient primary, HttpClient fallback, string url) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(CdnStorageSourceTimeoutSeconds))) {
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
        attemptCts.CancelAfter(TimeSpan.FromSeconds(CdnStoragePrimaryAttemptSeconds));
       }
       using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, "application/atom+xml,application/xml,text/xml;q=0.9,*/*;q=0.8", attemptCts.Token)) {
        if (!resp.IsSuccessStatusCode) {
         if (hasFallback) continue;
         return null;
        }
        return await ReadCstBoundedStringAsync(resp, CdnStorageMaxResponseBytes, attemptCts.Token);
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

 static string ReadCstOptionalFile(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   string content = ReadTextReadOnlyShared(path);
   return IsLikelyValidJson(content) ? content : null;
  } catch (Exception) {
   return null;
  }
 }

 internal static async Task<string> BuildCdnStorageRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  string apiStatusRaw = null;
  string vpsRaw = null;
  HashSet<string> ffdHosts = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = ReadCstOptionalFile(Path.Combine(cacheDir, "live-cdn-storage.json"));
   apiStatusRaw = ReadCstOptionalFile(Path.Combine(cacheDir, "live-api-status.json"));
   vpsRaw = ReadCstOptionalFile(Path.Combine(cacheDir, "live-vps-prices.json"));
   if (string.IsNullOrEmpty(vpsRaw)) vpsRaw = ReadCstOptionalFile(Path.Combine(cacheDir, "vps-prices.json"));
   ffdHosts = CstReadLocalFreeForDevHosts(cacheDir);
  }
  decimal usdCny = ReadCdnStorageUsdCny(cacheDir);

  var liveAtoms = new Dictionary<string, CstAtomReleaseInfo>(3, StringComparer.OrdinalIgnoreCase);
  var atomLock = new object();

  var atomEndpoints = new Tuple<string, string, string>[] {
   Tuple.Create("minio", CstMinioAtomUrl, "minio/minio"),
   Tuple.Create("seaweedfs", CstSeaweedfsAtomUrl, "seaweedfs/seaweedfs"),
   Tuple.Create("rustfs", CstRustfsAtomUrl, "rustfs/rustfs")
  };

  using (var gate = new SemaphoreSlim(CdnStorageConcurrency, CdnStorageConcurrency)) {
   var tasks = new List<Task>(atomEndpoints.Length);
   for (int i = 0; i < atomEndpoints.Length; i++) {
    var ep = atomEndpoints[i];
    tasks.Add(RunThrottledAsync(gate, async () => {
     string xmlRaw = await FetchCdnStorageAtomAsync(primary, fallback, ep.Item2);
     if (string.IsNullOrWhiteSpace(xmlRaw)) return;
     var parsed = await Task.Run(() => ParseCdnStorageAtom(xmlRaw, ep.Item3));
     if (parsed != null && parsed.Ok) {
      lock (atomLock) {
       liveAtoms[ep.Item1] = parsed;
      }
     }
    }));
   }
   await Task.WhenAll(tasks);
  }

  return await Task.Run(() => BuildCdnStorageRadarJson(liveAtoms, apiStatusRaw, vpsRaw, ffdHosts, existingRaw, usdCny));
 }

 internal static void SaveCdnStorageRadarCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid cdn-storage radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > CdnStorageMaxPayloadBytes) {
   throw new InvalidDataException("Cdn-storage radar cache exceeds 26624 byte limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  Directory.CreateDirectory(cacheDir);
  string livePath = Path.Combine(cacheDir, "live-cdn-storage.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncCdnStorageRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-cdn-storage.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, CdnStorageRadarTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["cdn-storage.jsonState"] = "ok";
    data["cdn-storage.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm");
   }
   return;
  }

  try {
   string payload = await BuildCdnStorageRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > CdnStorageMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["cdn-storage.jsonState"] = "error"; }
    }
    return;
   }
   SaveLiveCache("cdn-storage.json", payload);
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["cdn-storage.jsonState"] = "error"; }
   }
  }
 }
}
