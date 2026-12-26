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
 // CI/CD Runner Acceleration & Open-Source PaaS Alternatives Radar (43rd Engine)
 // ============================================================================

 internal static readonly TimeSpan CicdPaasRadarTtl = TimeSpan.FromMinutes(360);

 const int CcpMaxPayloadBytes = 26624;
 const int CcpConcurrency = 4;
 const int CcpSourceTimeoutSeconds = 12;
 const int CcpPrimaryAttemptSeconds = 7;
 const int CcpMaxResponseBytes = 6 * 1024 * 1024;
 const int CcpMaxAtomEntries = 6;

 const decimal CcpFallbackUsdCny = 7.25m;
 const decimal CcpMinUsdCny = 6.0m;
 const decimal CcpMaxUsdCny = 8.5m;

 const decimal CcpFallbackVps2C4GUsdMo = 4.50m;
 const decimal CcpFallbackVps4C8GUsdMo = 7.50m;

 const int CcpRefMonthlyMins = 3000;
 const int CcpRefSeats = 3;

 const string CcpTrackGha = "gha_runners";
 const string CcpTrackPaas = "paas_deploy";
 const string CcpTrackDevenv = "cloud_devenv";

 const string CcpActAtomUrl = "https://github.com/nektos/act/releases.atom";
 const string CcpCoolifyAtomUrl = "https://github.com/coollabsio/coolify/releases.atom";
 const string CcpDokployAtomUrl = "https://github.com/Dokploy/dokploy/releases.atom";
 const string CcpDevpodAtomUrl = "https://github.com/loft-sh/devpod/releases.atom";

 static readonly TimeSpan ccpRegexTimeout = TimeSpan.FromMilliseconds(500);

 static readonly Regex ccpUsdCnyHeadRegex = new Regex(
  @"""(?:usd_cny|fx_usd_cny)""\s*:\s*([0-9]+(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  ccpRegexTimeout);

 static readonly Regex ccpReleaseTagUrlRegex = new Regex(
  @"/releases/tag/([^?#]+)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  ccpRegexTimeout);

 static readonly Regex ccpAtomIdTagRegex = new Regex(
  @"Repository/\d+/(.+)$",
  RegexOptions.Compiled,
  ccpRegexTimeout);

 static readonly Regex ccpRollingTagRegex = new Regex(
  @"^(?:nightly|latest|edge|dev|main|master|continuous|canary|snapshot|alpha|beta|b\d+)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  ccpRegexTimeout);

 static readonly Regex ccpPrereleaseTagRegex = new Regex(
  @"(?:-(?:alpha|beta|rc|pre|preview|canary|next|dev|snapshot)(?:[.\-_]?\d*)?|\.dev\d*$)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  ccpRegexTimeout);

 static readonly Regex ccpSemverExtractRegex = new Regex(
  @"(?:^|[/@_-]|v)(\d+\.\d+(?:\.\d+)?(?:-[0-9A-Za-z.-]+)?)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  ccpRegexTimeout);

 static readonly Regex ccpControlCharRegex = new Regex(
  @"[\r\n\t\x00-\x1F\x7F]+",
  RegexOptions.Compiled,
  ccpRegexTimeout);

 public sealed class CcpSourceStatus {
  public bool ok { get; set; }
  public string version { get; set; }
  public string released_at { get; set; }
  public string url { get; set; }
 }

 public sealed class CcpSources {
  public CcpSourceStatus act_atom { get; set; }
  public CcpSourceStatus coolify_atom { get; set; }
  public CcpSourceStatus dokploy_atom { get; set; }
  public CcpSourceStatus devpod_atom { get; set; }
 }

 public sealed class CcpBenchmarks {
  public decimal vps_2c4g_cny_mo { get; set; }
  public string vps_2c4g_label { get; set; }
  public decimal vps_4c8g_cny_mo { get; set; }
  public string vps_4c8g_label { get; set; }
  public decimal gha_official_3k_3s_cny { get; set; }
  public decimal vercel_pro_3k_3s_cny { get; set; }
  public decimal codespaces_4c_3k_3s_cny { get; set; }
  public int ffd_host_count { get; set; }
  public int cloud_infra_items_count { get; set; }
  public string basis_note { get; set; }
 }

 public sealed class CcpSummary {
  public int total { get; set; }
  public int gha_count { get; set; }
  public int paas_count { get; set; }
  public int devenv_count { get; set; }
  public int selfhost_count { get; set; }
  public int live_feeds_ok { get; set; }
  public int live_feeds_total { get; set; }
  public decimal max_monthly_saved_cny { get; set; }
  public decimal cheapest_vps_2c4g_cny { get; set; }
  public decimal cheapest_vps_4c8g_cny { get; set; }
 }

 public sealed class CcpCatalogItem {
  public string id { get; set; }
  public string name { get; set; }
  public string track { get; set; }
  public string billing_model { get; set; }
  public string free_tier { get; set; }
  public decimal per_min_usd { get; set; }
  public decimal per_min_cny { get; set; }
  public decimal seat_fee_usd_mo { get; set; }
  public bool selfhost_vps_capable { get; set; }
  public decimal est_monthly_cny_3k_mins_3seats { get; set; }
  public decimal vs_official_saved_cny_mo { get; set; }
  public string latest_version { get; set; }
  public string released_at { get; set; }
  public bool source_matched { get; set; }
  public string quick_cmd { get; set; }
  public string pitfall_note { get; set; }
  public string url { get; set; }
 }

 public sealed class CcpRadarPayload {
  public string updated_at { get; set; }
  public decimal fx_usd_cny { get; set; }
  public CcpSources sources { get; set; }
  public CcpBenchmarks benchmarks { get; set; }
  public CcpSummary summary { get; set; }
  public List<CcpCatalogItem> items { get; set; }
 }

 internal sealed class CcpAtomReleaseInfo {
  public bool Ok;
  public string Version;
  public string ReleasedAt;
  public string ReleaseUrl;
 }

 sealed class CcpPriorItem {
  public string LatestVersion;
  public string ReleasedAt;
 }

 internal sealed class CcpVpsBench {
  public decimal Vps2C4GCnyMo;
  public string Vps2C4GLabel;
  public decimal Vps4C8GCnyMo;
  public string Vps4C8GLabel;
 }

 sealed class CcpCatalogSpec {
  public string Id;
  public string Name;
  public string Track;
  public string BillingModel;
  public string FreeTier;
  public decimal PerMinUsd;
  public decimal SeatFeeUsdMo;
  public bool SelfhostVpsCapable;
  public bool Uses4C8GVps;
  public string AtomKey;
  public string QuickCmd;
  public string PitfallNote;
  public string Url;

  public CcpCatalogSpec(
   string id,
   string name,
   string track,
   string billingModel,
   string freeTier,
   decimal perMinUsd,
   decimal seatFeeUsdMo,
   bool selfhostVpsCapable,
   bool uses4C8GVps,
   string atomKey,
   string quickCmd,
   string pitfallNote,
   string url) {
   Id = id;
   Name = name;
   Track = track;
   BillingModel = billingModel;
   FreeTier = freeTier;
   PerMinUsd = perMinUsd;
   SeatFeeUsdMo = seatFeeUsdMo;
   SelfhostVpsCapable = selfhostVpsCapable;
   Uses4C8GVps = uses4C8GVps;
   AtomKey = atomKey;
   QuickCmd = quickCmd;
   PitfallNote = pitfallNote;
   Url = url;
  }
 }

 static readonly CcpCatalogSpec[] ccpCatalog = {
  // ===== 1. gha_runners (7) =====
  new CcpCatalogSpec(
   "gha-official",
   "GitHub Actions Official (Linux/macOS 基线)",
   CcpTrackGha,
   "4核 Linux $0.016/分 · macOS $0.08/分 + Team $4/席",
   "免费层含 2,000 分钟/月 (2核 Linux) · 公开仓库不限量",
   0.016m, 4.00m, false, false, "",
   "gh workflow run ci.yml --ref main",
   "官方对照基线：macOS Runner 计费倍率高达 10x，超额按分钟线性计费且大镜像拉取拖慢流水线",
   "https://docs.github.com/en/billing/managing-billing-for-products/about-billing-for-github-actions"),

  new CcpCatalogSpec(
   "blacksmith-runner",
   "Blacksmith (高频游戏级 NVMe Runner)",
   CcpTrackGha,
   "4核 $0.008/分 (官方半价 · 零席位费)",
   "每月赠送 3,000 免费构建分钟 (不限仓库数)",
   0.008m, 0m, false, false, "",
   "runs-on: blacksmith-4vcpu-ubuntu-2404",
   "仅改一行 runs-on 即可提速 2x 且单价腰斩；构建缓存跨作业持久化，需授权 GitHub App 仓库权限",
   "https://www.blacksmith.sh/pricing"),

  new CcpCatalogSpec(
   "warpbuild-runner",
   "WarpBuild (半价高速 Linux/macOS Runner)",
   CcpTrackGha,
   "4核 Linux $0.008/分 · M2 Pro macOS $0.04/分",
   "新账号含免费试用额度 · 支持 BYOC 自有云部署",
   0.008m, 0m, false, false, "",
   "runs-on: warp-ubuntu-latest-x64-4x",
   "macOS Apple Silicon 节点比官方便宜一半且免去排队；高频 Docker 构建建议同步开启 WarpCache",
   "https://www.warpbuild.com/pricing"),

  new CcpCatalogSpec(
   "namespace-runner",
   "Namespace.so (极速容器缓存 Runner)",
   CcpTrackGha,
   "按 vCPU 秒计费 (4核约 $0.010/分 · 零席位费)",
   "免费试用含即时缓存与 Docker 远程构建层",
   0.010m, 0m, false, false, "",
   "runs-on: namespace-profile-4x16",
   "原生内置极速持久化卷与远程 Docker Buildx 集群，专治 Rust/Monorepo 反复冷编译耗时痛点",
   "https://namespace.so/pricing"),

  new CcpCatalogSpec(
   "runson-aws-spot",
   "RunsOn (自有 AWS Spot 降本 90%)",
   CcpTrackGha,
   "AWS EC2 Spot 实价约 $0.0025/分 (零按席位抽成)",
   "个人与非商永久免费 · 商业团队按年封顶许可",
   0.0025m, 0m, false, false, "",
   "runs-on: runs-on=${{ github.run_id }}/runner=4cpu-linux-x64",
   "直接调度自有 AWS 账号 Spot 实例并利用 AWS 赠金抵扣，出站与 S3 缓存走同区 VPC 零流量费",
   "https://runs-on.com/pricing/"),

  new CcpCatalogSpec(
   "depot-dev-runner",
   "Depot.dev (Docker 分层缓存 + 加速 Runner)",
   CcpTrackGha,
   "4核约 $0.008/分 · 原生高速远程 BuildKit 缓存",
   "支持 7 天免费试用 · 按分钟计费零席位费",
   0.008m, 0m, false, false, "",
   "depot build --project <ID> --push .",
   "多架构 ARM64/AMD64 容器构建不再走 QEMU 模拟提速 10x；重度镜像构建可叠加 GHA Runner 套餐",
   "https://depot.dev/pricing"),

  new CcpCatalogSpec(
   "nektos-act-selfhost",
   "nektos/act + 自建 VPS Runner (开源 $0)",
   CcpTrackGha,
   "开源软件 $0 · 仅付自建 VPS 固定月租 · 无限分钟",
   "MIT 开源永久免费 · 本地与廉价 VPS 零分钟计费",
   0m, 0m, true, false, "act",
   "act -j build -P ubuntu-latest=catthehacker/ubuntu:act-latest",
   "本地先用 act 跑通工作流省去反复 push 调试；自建 Actions Runner 严禁接公开仓库防 PR 恶意注入",
   "https://github.com/nektos/act"),

  // ===== 2. paas_deploy (7) =====
  new CcpCatalogSpec(
   "vercel-pro",
   "Vercel Pro (官方商用基线)",
   CcpTrackPaas,
   "$20/席/月 + 超额构建/流量按量计费",
   "Hobby 仅限个人非商 (100GB/月 · 禁商用)",
   0.003m, 20.00m, false, false, "",
   "npx vercel --prod",
   "商业团队按 Git 提交人头收 $20/席且超额 Fast Data Transfer 高达 $0.15/GB，务必开 Spend Management",
   "https://vercel.com/pricing"),

  new CcpCatalogSpec(
   "railway-pro",
   "Railway Pro (按秒容器 + 数据库 PaaS)",
   CcpTrackPaas,
   "Hobby $5/月起 · Pro $20/席含等额用量抵扣",
   "Trial 含 $5 体验额 · 真实按 vCPU/RAM 秒计费",
   0.002m, 10.00m, false, false, "",
   "railway up --detach",
   "零配置一键起 Postgres/Redis/Worker 体验极佳；出站流量 $0.05/GB，大静态资源务必改走 R2/CDN",
   "https://railway.com/pricing"),

  new CcpCatalogSpec(
   "render-standard",
   "Render Standard (零运维托管 PaaS)",
   CcpTrackPaas,
   "Web 服务 $7-$25/月 + Pro $19/席 (含 100GB 出站)",
   "Free 静态站不限量 · 免费 Web 服务 15 分钟休眠",
   0.0015m, 15.00m, false, false, "",
   "render blueprint launch",
   "支持蓝图声明式部署与自动回滚；免费实例冷启动耗时 30-50 秒且免费 Postgres 仅保留 30 天",
   "https://render.com/pricing"),

  new CcpCatalogSpec(
   "flyio-machines",
   "Fly.io Machines (全球边缘按秒缩零)",
   CcpTrackPaas,
   "无强制席位费 · 1GB Machine 约 $5/月按秒计费",
   "按量付费零保底 · 低负载支持自动缩容至零",
   0.001m, 5.00m, false, false, "",
   "fly launch && fly deploy --ha=false",
   "默认 deploy 会启双实例冗余导致账单翻倍，单人项目务必加 --ha=false 并留意公网 IPv4 $2/月费用",
   "https://fly.io/docs/about/pricing/"),

  new CcpCatalogSpec(
   "zeabur-paas",
   "Zeabur (亚太友好全栈部署 PaaS)",
   CcpTrackPaas,
   "Developer $5/月起 (含 $5 用量 · 零人头席位税)",
   "提供免费静态与轻量体验额度 · 支付宝/微信友好",
   0.0015m, 5.00m, false, false, "",
   "npx zeabur deploy",
   "支持香港/东京/新加坡节点对国内开发体验友好；高内存常驻服务建议绑定自有服务器模式控成本",
   "https://zeabur.com/pricing"),

  new CcpCatalogSpec(
   "coolify-selfhost",
   "Coolify (开源自建全栈 PaaS 平替)",
   CcpTrackPaas,
   "Apache-2.0 开源 $0 · 仅付自建 VPS 固定月租 · 零席位税",
   "不限团队人数、不限项目数与自定义域名",
   0m, 0m, true, true, "coolify",
   "curl -fsSL https://cdn.coollabs.io/coolify/install.sh | bash",
   "内置 Git 推送自动构建、SSL 证书与一键数据库；建议至少 4C8G VPS 并开启 Swap 防止构建 OOM",
   "https://github.com/coollabsio/coolify"),

  new CcpCatalogSpec(
   "dokploy-selfhost",
   "Dokploy (轻量 Docker/Traefik 自建 PaaS)",
   CcpTrackPaas,
   "Apache-2.0 开源 $0 · 2C4G 廉价 VPS 丝滑运行",
   "零席位费 · 内置 Compose/Swarm/定时备份与监控",
   0m, 0m, true, false, "dokploy",
   "curl -sSL https://dokploy.com/install.sh | sh",
   "面板自身内存占用极低，2C4G 廉价 VPS 即可托管多套应用；务必配置自动 S3 异地备份",
   "https://github.com/Dokploy/dokploy"),

  // ===== 3. cloud_devenv (6) =====
  new CcpCatalogSpec(
   "github-codespaces",
   "GitHub Codespaces (4-core 官方基线)",
   CcpTrackDevenv,
   "4核 $0.36/时 ($0.006/分) + 存储 $0.07/GB/月",
   "个人免费 120 核时/月 (4核仅 30 小时) + 15GB 存储",
   0.006m, 10.00m, false, false, "",
   "gh codespace create -m standardLinux32gb -r owner/repo",
   "官方对照基线：忘记调短自动休眠或残留大量未删除容器会持续扣存储费，团队重度使用月账单陡增",
   "https://docs.github.com/en/billing/managing-billing-for-products/about-billing-for-github-codespaces"),

  new CcpCatalogSpec(
   "gitpod-ona",
   "Gitpod / Ona (云端隔离开发环境)",
   CcpTrackDevenv,
   "4核约 $0.30/时 ($0.005/分) · Flex/Core 按量",
   "免费层每月 50 小时云端标准工作区",
   0.005m, 9.00m, false, false, "",
   "gitpod workspace create https://github.com/org/repo",
   "预构建快照启动速度极快并已演进至 Ona 自主云端代理；重度并行多工作区建议绑定 AWS/GCP Runner",
   "https://www.gitpod.io/pricing"),

  new CcpCatalogSpec(
   "daytona-devenv",
   "Daytona (开源极速 DevContainer 工作区)",
   CcpTrackDevenv,
   "开源自建 $0 · 仅付自建 VPS 固定月租 · 支持云沙箱",
   "Apache-2.0 自建不限工作区 · 云版含免费体验额",
   0m, 0m, true, true, "",
   "daytona create https://github.com/org/repo --ide vscode",
   "一条命令在任意 SSH/VPS/Docker 主机拉起标准 devcontainer.json 环境；自建建议预留 4C8G 以上内存",
   "https://github.com/daytonaio/daytona"),

  new CcpCatalogSpec(
   "devpod-selfhost",
   "DevPod (开源无服务端 · 廉价 VPS 直连)",
   CcpTrackDevenv,
   "MPL-2.0 客户端开源 $0 · 直连任意廉价 2C4G VPS",
   "100% 免费开源 · 零常驻控制面服务器开销",
   0m, 0m, true, false, "devpod",
   "devpod provider add ssh && devpod up github.com/org/repo",
   "云端开发机高性价比平替：纯本地客户端通过 SSH 调度廉价 VPS 跑 DevContainer，闲置可自动休眠",
   "https://github.com/loft-sh/devpod"),

  new CcpCatalogSpec(
   "coder-selfhost",
   "Coder (开源 Terraform 自建云开发环境)",
   CcpTrackDevenv,
   "AGPLv3 开源自建 $0 · 仅付 VPS 固定成本",
   "自建不限工作区 · 支持 VS Code / JetBrains / 浏览器",
   0m, 0m, true, true, "",
   "curl -L https://coder.com/install.sh | sh && coder server",
   "用 Terraform 模板统一编排 Docker/VPS/K8s 开发机，适合小团队标准化上云；注意 AGPLv3 与企业功能边界",
   "https://github.com/coder/coder"),

  new CcpCatalogSpec(
   "cloudflare-pages-builds",
   "Cloudflare Pages / Workers Builds (零席位费)",
   CcpTrackDevenv,
   "Free 500次构建/月 · Workers Builds 3,000分钟免额 · 零席位税",
   "永久免费无限静态带宽 + 无限团队席位 + 全球预览链接",
   0.001m, 0m, false, false, "",
   "npx wrangler pages deploy ./dist --project-name my-app",
   "商业站点零席位费且零带宽出站费，彻底消除按席位与超额流量账单；纯前端与全栈 Edge API 首选平替",
   "https://developers.cloudflare.com/workers/ci-cd/builds/limits-and-pricing/")
 };

 internal static decimal ClampCicdUsdCny(decimal rawRate) {
  if (rawRate <= 0m) return CcpFallbackUsdCny;
  if (rawRate < CcpMinUsdCny) return CcpMinUsdCny;
  if (rawRate > CcpMaxUsdCny) return CcpMaxUsdCny;
  return CcpRoundClean(rawRate, 4);
 }

 static decimal CcpRoundClean(decimal value, int decimals) {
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

 static string CcpCleanText(string raw, int maxLen) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  string s;
  try {
   s = ccpControlCharRegex.Replace(raw, " ").Trim();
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

 static bool CcpTryParseDecimal(object raw, out decimal value) {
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

 static string CcpGetDictString(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return "";
  return Convert.ToString(obj, CultureInfo.InvariantCulture) ?? "";
 }

 static string CcpSanitizeHttpsUrl(string rawUrl) {
  if (string.IsNullOrWhiteSpace(rawUrl)) return "";
  Uri parsed;
  if (Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out parsed) && IsSafeHttpsUri(parsed)) {
   return parsed.AbsoluteUri;
  }
  return "";
 }

 static string CcpNormalizeIsoTimestamp(string raw) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  DateTimeOffset dt;
  if (DateTimeOffset.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt)) {
   return dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  }
  return CcpCleanText(raw, 24);
 }

 static bool CcpTryReadUsdCnyFromFxFile(string path, out decimal rate) {
  rate = 0m;
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
  try {
   string raw = ReadTextReadOnlyShared(path);
   if (!IsLikelyValidJson(raw)) return false;
   var root = Codec().DeserializeObject(raw) as Dictionary<string, object>;
   if (root == null) return false;

   object topObj;
   decimal parsed;
   if (root.TryGetValue("usd_cny", out topObj) && CcpTryParseDecimal(topObj, out parsed)) {
    if (parsed >= CcpMinUsdCny && parsed <= CcpMaxUsdCny) {
     rate = CcpRoundClean(parsed, 4);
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
      if (!string.Equals(CcpGetDictString(cur, "code").Trim(), "USD", StringComparison.OrdinalIgnoreCase)) continue;
      object cnyObj;
      if (cur.TryGetValue("cny_per_unit", out cnyObj) && CcpTryParseDecimal(cnyObj, out parsed)) {
       if (parsed >= CcpMinUsdCny && parsed <= CcpMaxUsdCny) {
        rate = CcpRoundClean(parsed, 4);
        return true;
       }
      }
      object upcObj;
      decimal upc;
      if (cur.TryGetValue("units_per_cny", out upcObj) && CcpTryParseDecimal(upcObj, out upc) && upc > 0.05m) {
       decimal inv = 1m / upc;
       if (inv >= CcpMinUsdCny && inv <= CcpMaxUsdCny) {
        rate = CcpRoundClean(inv, 4);
        return true;
       }
      }
     }
    }
   }
  } catch (Exception) { }
  return false;
 }

 static bool CcpTryReadUsdCnyFromHead(string path, out decimal rate) {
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
    var m = ccpUsdCnyHeadRegex.Match(head);
    decimal parsed;
    if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)) {
     if (parsed >= CcpMinUsdCny && parsed <= CcpMaxUsdCny) {
      rate = CcpRoundClean(parsed, 4);
      return true;
     }
    }
   } catch (RegexMatchTimeoutException) { }
  } catch (Exception) { }
  return false;
 }

 internal static decimal ReadCicdPaasUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return CcpFallbackUsdCny;
  decimal rate;
  if (CcpTryReadUsdCnyFromFxFile(Path.Combine(cacheDir, "live-fx-payment.json"), out rate)) {
   return rate;
  }
  if (CcpTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-sms-prices.json"), out rate)) {
   return rate;
  }
  if (CcpTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-model-radar.json"), out rate)) {
   return rate;
  }
  return CcpFallbackUsdCny;
 }

 internal static CcpVpsBench ParseCicdVpsBenchmarks(string vpsRaw, decimal usdCny) {
  decimal safeFx = ClampCicdUsdCny(usdCny);
  var result = new CcpVpsBench {
   Vps2C4GCnyMo = CcpRoundClean(CcpFallbackVps2C4GUsdMo * safeFx, 2),
   Vps2C4GLabel = "2C4G 自建 VPS 基准",
   Vps4C8GCnyMo = CcpRoundClean(CcpFallbackVps4C8GUsdMo * safeFx, 2),
   Vps4C8GLabel = "4C8G 自建 VPS 基准"
  };

  if (string.IsNullOrWhiteSpace(vpsRaw) || !IsLikelyValidJson(vpsRaw)) return result;

  try {
   var root = Codec().DeserializeObject(vpsRaw) as Dictionary<string, object>;
   if (root == null) return result;
   object rowsObj;
   if (!root.TryGetValue("rows", out rowsObj)) return result;
   var rows = rowsObj as IList;
   if (rows == null || rows.Count == 0) return result;

   decimal best2C4GUsd = decimal.MaxValue;
   string best2C4GLabel = "";
   decimal best4C8GUsd = decimal.MaxValue;
   string best4C8GLabel = "";

   for (int i = 0; i < rows.Count; i++) {
    var row = rows[i] as Dictionary<string, object>;
    if (row == null) continue;
    object pObj, cObj, rObj;
    decimal priceUsd, vcpu, ramGb;
    if (!row.TryGetValue("price_usd_month", out pObj) || !CcpTryParseDecimal(pObj, out priceUsd) || priceUsd <= 0.2m) continue;
    if (!row.TryGetValue("vcpu", out cObj) || !CcpTryParseDecimal(cObj, out vcpu) || vcpu < 2m) continue;
    if (!row.TryGetValue("ram_gb", out rObj) || !CcpTryParseDecimal(rObj, out ramGb) || ramGb < 4m) continue;

    string prov = CcpCleanText(CcpGetDictString(row, "provider"), 24);
    string plan = CcpCleanText(CcpGetDictString(row, "plan"), 28);
    string baseLabel = string.IsNullOrEmpty(plan) ? prov : (prov + " " + plan);
    string specTag = " (" + Convert.ToInt32(Math.Floor(vcpu)).ToString(CultureInfo.InvariantCulture) + "C"
     + Convert.ToInt32(Math.Floor(ramGb)).ToString(CultureInfo.InvariantCulture) + "G)";

    if (vcpu >= 2m && ramGb >= 4m && priceUsd < best2C4GUsd) {
     best2C4GUsd = priceUsd;
     best2C4GLabel = baseLabel + specTag;
    }
    if (vcpu >= 4m && ramGb >= 8m && priceUsd < best4C8GUsd) {
     best4C8GUsd = priceUsd;
     best4C8GLabel = baseLabel + specTag;
    }
   }

   if (best2C4GUsd < decimal.MaxValue) {
    result.Vps2C4GCnyMo = CcpRoundClean(best2C4GUsd * safeFx, 2);
    result.Vps2C4GLabel = CcpCleanText(best2C4GLabel, 44);
   }
   if (best4C8GUsd < decimal.MaxValue) {
    result.Vps4C8GCnyMo = CcpRoundClean(best4C8GUsd * safeFx, 2);
    result.Vps4C8GLabel = CcpCleanText(best4C8GLabel, 44);
   }
  } catch (Exception) { }

  return result;
 }

 static void ParseCicdCloudReferences(string creditsRaw, string cloudInfraRaw, out int ffdHostCount, out int cloudInfraCount) {
  ffdHostCount = 0;
  cloudInfraCount = 0;

  if (!string.IsNullOrWhiteSpace(creditsRaw) && IsLikelyValidJson(creditsRaw)) {
   try {
    var root = Codec().DeserializeObject(creditsRaw) as Dictionary<string, object>;
    object srcObj;
    if (root != null && root.TryGetValue("sources", out srcObj)) {
     var srcDict = srcObj as Dictionary<string, object>;
     object ffdObj;
     if (srcDict != null && srcDict.TryGetValue("free_for_dev", out ffdObj)) {
      var ffdDict = ffdObj as Dictionary<string, object>;
      object hcObj;
      decimal hc;
      if (ffdDict != null && ffdDict.TryGetValue("host_count", out hcObj) && CcpTryParseDecimal(hcObj, out hc) && hc > 0m) {
       ffdHostCount = Convert.ToInt32(Math.Floor(hc));
      }
     }
    }
   } catch (Exception) { }
  }

  if (!string.IsNullOrWhiteSpace(cloudInfraRaw) && IsLikelyValidJson(cloudInfraRaw)) {
   try {
    var root = Codec().DeserializeObject(cloudInfraRaw) as Dictionary<string, object>;
    object itemsObj;
    if (root != null && root.TryGetValue("items", out itemsObj)) {
     var list = itemsObj as IList;
     if (list != null) cloudInfraCount = list.Count;
    }
   } catch (Exception) { }
  }
 }

 static bool CcpIsRollingTag(string tag) {
  if (string.IsNullOrWhiteSpace(tag)) return true;
  try {
   return ccpRollingTagRegex.IsMatch(tag.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static bool CcpIsPrereleaseTag(string value) {
  if (string.IsNullOrWhiteSpace(value)) return false;
  try {
   return ccpPrereleaseTagRegex.IsMatch(value.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static bool CcpIsSubpackageTag(string rawTag) {
  if (string.IsNullOrWhiteSpace(rawTag)) return false;
  string t = rawTag.Trim();
  return t.IndexOf('/') >= 0
   || t.IndexOf('@') >= 0
   || t.StartsWith("plugin-", StringComparison.OrdinalIgnoreCase)
   || t.StartsWith("provider-", StringComparison.OrdinalIgnoreCase)
   || t.StartsWith("cli-", StringComparison.OrdinalIgnoreCase)
   || t.StartsWith("pkg-", StringComparison.OrdinalIgnoreCase);
 }

 static string CcpExtractRawTag(string releaseUrl, string entryId) {
  if (!string.IsNullOrEmpty(releaseUrl)) {
   try {
    var m = ccpReleaseTagUrlRegex.Match(releaseUrl);
    if (m.Success) {
     string rawTag = m.Groups[1].Value;
     try { rawTag = Uri.UnescapeDataString(rawTag); } catch (Exception) { }
     return CcpCleanText(rawTag.Trim('/'), 64);
    }
   } catch (RegexMatchTimeoutException) { }
  }
  if (!string.IsNullOrEmpty(entryId)) {
   try {
    var m = ccpAtomIdTagRegex.Match(entryId);
    if (m.Success) {
     return CcpCleanText(m.Groups[1].Value.Trim('/'), 64);
    }
   } catch (RegexMatchTimeoutException) { }
  }
  return "";
 }

 static string CcpNormalizeReleaseTag(string rawTag) {
  string cleaned = CcpCleanText(rawTag, 36);
  if (string.IsNullOrEmpty(cleaned)) return "";
  try {
   var m = ccpSemverExtractRegex.Match(cleaned);
   if (m.Success) {
    return "v" + m.Groups[1].Value;
   }
  } catch (RegexMatchTimeoutException) { }
  return cleaned;
 }

 static string CcpExtractReleaseVersion(string releaseUrl, string entryId, string entryTitle) {
  string rawTag = CcpExtractRawTag(releaseUrl, entryId);
  if (!string.IsNullOrEmpty(rawTag)) {
   string norm = CcpNormalizeReleaseTag(rawTag);
   if (!string.IsNullOrEmpty(norm)) return norm;
  }
  return CcpNormalizeReleaseTag(entryTitle);
 }

 internal static CcpAtomReleaseInfo ParseCicdPaasReleaseAtom(string xmlRaw, string fallbackRepo) {
  var result = new CcpAtomReleaseInfo { Ok = false, Version = "", ReleasedAt = "", ReleaseUrl = "" };
  if (string.IsNullOrWhiteSpace(xmlRaw)) return result;

  try {
   var settings = new XmlReaderSettings {
    DtdProcessing = DtdProcessing.Prohibit,
    XmlResolver = null,
    MaxCharactersInDocument = 8000000,
    IgnoreComments = true,
    IgnoreWhitespace = true
   };

   CcpAtomReleaseInfo firstCandidate = null;
   CcpAtomReleaseInfo nonRollingCandidate = null;
   CcpAtomReleaseInfo stableSubPkgCandidate = null;
   CcpAtomReleaseInfo stableMainCandidate = null;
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

      string safeLink = CcpSanitizeHttpsUrl(linkHref);
      if (string.IsNullOrEmpty(safeLink) && !string.IsNullOrEmpty(fallbackRepo)) {
       safeLink = CcpSanitizeHttpsUrl("https://github.com/" + fallbackRepo + "/releases");
      }
      string rawTag = CcpExtractRawTag(safeLink, entryId);
      string version = CcpExtractReleaseVersion(safeLink, entryId, title);
      string normDate = CcpNormalizeIsoTimestamp(updated);

      if (!string.IsNullOrEmpty(version)) {
       var cand = new CcpAtomReleaseInfo {
        Ok = true,
        Version = version,
        ReleasedAt = normDate,
        ReleaseUrl = safeLink
       };
       if (firstCandidate == null) firstCandidate = cand;

       bool isRolling = CcpIsRollingTag(version) || (!string.IsNullOrEmpty(rawTag) && CcpIsRollingTag(rawTag));
       bool isPrerelease = CcpIsPrereleaseTag(version) || CcpIsPrereleaseTag(rawTag) || CcpIsPrereleaseTag(title);
       bool isSubPkg = CcpIsSubpackageTag(rawTag);

       if (!isRolling && !isSubPkg && nonRollingCandidate == null) {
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

      // Early-stop strictly after first 6 <entry> elements
      if (entriesSeen >= CcpMaxAtomEntries) break;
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

 static Dictionary<string, CcpPriorItem> ParseExistingCicdPaasCache(
  string existingRaw,
  out Dictionary<string, CcpAtomReleaseInfo> priorSources) {
  priorSources = new Dictionary<string, CcpAtomReleaseInfo>(4, StringComparer.OrdinalIgnoreCase);
  var map = new Dictionary<string, CcpPriorItem>(24, StringComparer.OrdinalIgnoreCase);
  if (string.IsNullOrWhiteSpace(existingRaw) || !IsLikelyValidJson(existingRaw)) return map;

  try {
   var root = Codec().DeserializeObject(existingRaw) as Dictionary<string, object>;
   if (root == null) return map;

   object srcObj;
   if (root.TryGetValue("sources", out srcObj)) {
    var srcDict = srcObj as Dictionary<string, object>;
    if (srcDict != null) {
     string[] jsonKeys = { "act_atom", "coolify_atom", "dokploy_atom", "devpod_atom" };
     string[] atomKeys = { "act", "coolify", "dokploy", "devpod" };
     for (int i = 0; i < jsonKeys.Length; i++) {
      object sObj;
      if (srcDict.TryGetValue(jsonKeys[i], out sObj)) {
       var sd = sObj as Dictionary<string, object>;
       if (sd == null) continue;
       string ver = CcpCleanText(CcpGetDictString(sd, "version"), 36);
       string relAt = CcpNormalizeIsoTimestamp(CcpGetDictString(sd, "released_at"));
       string sUrl = CcpSanitizeHttpsUrl(CcpGetDictString(sd, "url"));
       if (!string.IsNullOrEmpty(ver)) {
        priorSources[atomKeys[i]] = new CcpAtomReleaseInfo {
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
    string id = CcpCleanText(CcpGetDictString(row, "id"), 48);
    if (string.IsNullOrEmpty(id)) continue;
    map[id] = new CcpPriorItem {
     LatestVersion = CcpCleanText(CcpGetDictString(row, "latest_version"), 36),
     ReleasedAt = CcpNormalizeIsoTimestamp(CcpGetDictString(row, "released_at"))
    };
   }
  } catch (Exception) {
   map.Clear();
   priorSources.Clear();
  }

  return map;
 }

 static CcpSourceStatus BuildCcpSourceStatus(
  string atomKey,
  string fallbackUrl,
  Dictionary<string, CcpAtomReleaseInfo> liveAtoms,
  Dictionary<string, CcpAtomReleaseInfo> priorSources) {
  CcpAtomReleaseInfo live = null;
  if (liveAtoms != null) liveAtoms.TryGetValue(atomKey, out live);
  CcpAtomReleaseInfo prior = null;
  if (priorSources != null) priorSources.TryGetValue(atomKey, out prior);

  bool ok = live != null && live.Ok;
  string safeUrl = ok ? CcpSanitizeHttpsUrl(live.ReleaseUrl) : (prior != null ? CcpSanitizeHttpsUrl(prior.ReleaseUrl) : "");
  if (string.IsNullOrEmpty(safeUrl)) safeUrl = CcpSanitizeHttpsUrl(fallbackUrl);

  return new CcpSourceStatus {
   ok = ok,
   version = ok ? CcpCleanText(live.Version, 36) : (prior != null ? CcpCleanText(prior.Version, 36) : ""),
   released_at = ok ? CcpNormalizeIsoTimestamp(live.ReleasedAt) : (prior != null ? CcpNormalizeIsoTimestamp(prior.ReleasedAt) : ""),
   url = safeUrl
  };
 }

 static decimal ComputeCcpEstMonthlyCny(CcpCatalogSpec spec, decimal safeFx, CcpVpsBench vpsBench) {
  if (spec.SelfhostVpsCapable) {
   return spec.Uses4C8GVps ? vpsBench.Vps4C8GCnyMo : vpsBench.Vps2C4GCnyMo;
  }
  decimal monthlyUsd = (CcpRefMonthlyMins * spec.PerMinUsd) + (CcpRefSeats * spec.SeatFeeUsdMo);
  return CcpRoundClean(monthlyUsd * safeFx, 2);
 }

 internal static string BuildCicdPaasRadarJson(
  Dictionary<string, CcpAtomReleaseInfo> liveAtoms,
  string vpsPricesRaw,
  string creditsPerksRaw,
  string cloudInfraRaw,
  string existingCacheRaw,
  decimal usdCny) {
  Dictionary<string, CcpAtomReleaseInfo> priorSources;
  var priorItems = ParseExistingCicdPaasCache(existingCacheRaw, out priorSources);

  decimal safeFx = ClampCicdUsdCny(usdCny);

  var srcAct = BuildCcpSourceStatus("act", "https://github.com/nektos/act/releases", liveAtoms, priorSources);
  var srcCoolify = BuildCcpSourceStatus("coolify", "https://github.com/coollabsio/coolify/releases", liveAtoms, priorSources);
  var srcDokploy = BuildCcpSourceStatus("dokploy", "https://github.com/Dokploy/dokploy/releases", liveAtoms, priorSources);
  var srcDevpod = BuildCcpSourceStatus("devpod", "https://github.com/loft-sh/devpod/releases", liveAtoms, priorSources);

  int liveFeedsOk = (srcAct.ok ? 1 : 0)
   + (srcCoolify.ok ? 1 : 0)
   + (srcDokploy.ok ? 1 : 0)
   + (srcDevpod.ok ? 1 : 0);

  // All-4 failure guard: return null so existing cache is preserved untouched.
  if (liveFeedsOk == 0) {
   return null;
  }

  var vpsBench = ParseCicdVpsBenchmarks(vpsPricesRaw, safeFx);
  int ffdHostCount;
  int cloudInfraCount;
  ParseCicdCloudReferences(creditsPerksRaw, cloudInfraRaw, out ffdHostCount, out cloudInfraCount);

  decimal ghaOfficialCny = CcpRoundClean(((CcpRefMonthlyMins * 0.016m) + (CcpRefSeats * 4.00m)) * safeFx, 2);
  decimal vercelProCny = CcpRoundClean(((CcpRefMonthlyMins * 0.003m) + (CcpRefSeats * 20.00m)) * safeFx, 2);
  decimal codespacesCny = CcpRoundClean(((CcpRefMonthlyMins * 0.006m) + (CcpRefSeats * 10.00m)) * safeFx, 2);

  var items = new List<CcpCatalogItem>(ccpCatalog.Length);
  int ghaCnt = 0;
  int paasCnt = 0;
  int devenvCnt = 0;
  int selfhostCnt = 0;
  decimal maxMonthlySaved = 0m;

  for (int i = 0; i < ccpCatalog.Length; i++) {
   var spec = ccpCatalog[i];
   string safeUrl = CcpSanitizeHttpsUrl(spec.Url);
   if (string.IsNullOrEmpty(safeUrl)) continue;

   CcpPriorItem priorItem = null;
   priorItems.TryGetValue(spec.Id, out priorItem);

   string latestVer = "";
   string releasedAt = "";
   bool sourceMatched = false;

   if (!string.IsNullOrEmpty(spec.AtomKey)) {
    CcpAtomReleaseInfo liveRel = null;
    if (liveAtoms != null) liveAtoms.TryGetValue(spec.AtomKey, out liveRel);
    CcpAtomReleaseInfo priorSrc = null;
    priorSources.TryGetValue(spec.AtomKey, out priorSrc);

    if (liveRel != null && liveRel.Ok) {
     latestVer = CcpCleanText(liveRel.Version, 36);
     releasedAt = CcpNormalizeIsoTimestamp(liveRel.ReleasedAt);
     sourceMatched = true;
    } else if (priorItem != null && !string.IsNullOrEmpty(priorItem.LatestVersion)) {
     latestVer = CcpCleanText(priorItem.LatestVersion, 36);
     releasedAt = CcpNormalizeIsoTimestamp(priorItem.ReleasedAt);
    } else if (priorSrc != null && !string.IsNullOrEmpty(priorSrc.Version)) {
     latestVer = CcpCleanText(priorSrc.Version, 36);
     releasedAt = CcpNormalizeIsoTimestamp(priorSrc.ReleasedAt);
    }
   }

   decimal perMinCny = CcpRoundClean(spec.PerMinUsd * safeFx, 4);
   decimal estMonthlyCny = ComputeCcpEstMonthlyCny(spec, safeFx, vpsBench);
   decimal officialRefCny = string.Equals(spec.Track, CcpTrackGha, StringComparison.Ordinal) ? ghaOfficialCny
    : (string.Equals(spec.Track, CcpTrackPaas, StringComparison.Ordinal) ? vercelProCny : codespacesCny);
   decimal savedCny = CcpRoundClean(officialRefCny - estMonthlyCny, 2);

   if (string.Equals(spec.Track, CcpTrackGha, StringComparison.Ordinal)) ghaCnt++;
   else if (string.Equals(spec.Track, CcpTrackPaas, StringComparison.Ordinal)) paasCnt++;
   else if (string.Equals(spec.Track, CcpTrackDevenv, StringComparison.Ordinal)) devenvCnt++;

   if (spec.SelfhostVpsCapable) selfhostCnt++;
   if (savedCny > maxMonthlySaved) maxMonthlySaved = savedCny;

   items.Add(new CcpCatalogItem {
    id = spec.Id,
    name = spec.Name,
    track = spec.Track,
    billing_model = CcpCleanText(spec.BillingModel, 64),
    free_tier = CcpCleanText(spec.FreeTier, 64),
    per_min_usd = CcpRoundClean(spec.PerMinUsd, 4),
    per_min_cny = perMinCny,
    seat_fee_usd_mo = CcpRoundClean(spec.SeatFeeUsdMo, 2),
    selfhost_vps_capable = spec.SelfhostVpsCapable,
    est_monthly_cny_3k_mins_3seats = estMonthlyCny,
    vs_official_saved_cny_mo = savedCny,
    latest_version = latestVer,
    released_at = releasedAt,
    source_matched = sourceMatched,
    quick_cmd = CcpCleanText(spec.QuickCmd, 128),
    pitfall_note = CcpCleanText(spec.PitfallNote, 76),
    url = safeUrl
   });
  }

  string nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  var payload = new CcpRadarPayload {
   updated_at = nowIso,
   fx_usd_cny = safeFx,
   sources = new CcpSources {
    act_atom = srcAct,
    coolify_atom = srcCoolify,
    dokploy_atom = srcDokploy,
    devpod_atom = srcDevpod
   },
   benchmarks = new CcpBenchmarks {
    vps_2c4g_cny_mo = vpsBench.Vps2C4GCnyMo,
    vps_2c4g_label = vpsBench.Vps2C4GLabel,
    vps_4c8g_cny_mo = vpsBench.Vps4C8GCnyMo,
    vps_4c8g_label = vpsBench.Vps4C8GLabel,
    gha_official_3k_3s_cny = ghaOfficialCny,
    vercel_pro_3k_3s_cny = vercelProCny,
    codespaces_4c_3k_3s_cny = codespacesCny,
    ffd_host_count = ffdHostCount,
    cloud_infra_items_count = cloudInfraCount,
    basis_note = "按月构建 3,000 分钟 x 3 席位对比 GitHub Actions / Vercel Pro / Codespaces 官方基线并联动实盘 2C4G/4C8G VPS 底价"
   },
   summary = new CcpSummary {
    total = items.Count,
    gha_count = ghaCnt,
    paas_count = paasCnt,
    devenv_count = devenvCnt,
    selfhost_count = selfhostCnt,
    live_feeds_ok = liveFeedsOk,
    live_feeds_total = 4,
    max_monthly_saved_cny = CcpRoundClean(maxMonthlySaved, 2),
    cheapest_vps_2c4g_cny = vpsBench.Vps2C4GCnyMo,
    cheapest_vps_4c8g_cny = vpsBench.Vps4C8GCnyMo
   },
   items = items
  };

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  // Progressive trimmer to hard-cap UTF-8 no BOM output <= 26,624 bytes
  if (utf8NoBom.GetByteCount(serialized) > CcpMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = CcpCleanText(payload.items[i].pitfall_note, 48);
    payload.items[i].billing_model = CcpCleanText(payload.items[i].billing_model, 44);
    payload.items[i].free_tier = CcpCleanText(payload.items[i].free_tier, 44);
    payload.items[i].quick_cmd = CcpCleanText(payload.items[i].quick_cmd, 96);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > CcpMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = CcpCleanText(payload.items[i].pitfall_note, 26);
    payload.items[i].billing_model = CcpCleanText(payload.items[i].billing_model, 32);
    payload.items[i].free_tier = CcpCleanText(payload.items[i].free_tier, 32);
    payload.items[i].quick_cmd = CcpCleanText(payload.items[i].quick_cmd, 64);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > CcpMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = "";
    payload.items[i].free_tier = CcpCleanText(payload.items[i].free_tier, 24);
    payload.items[i].quick_cmd = CcpCleanText(payload.items[i].quick_cmd, 48);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > CcpMaxPayloadBytes) {
   return null;
  }

  return serialized;
 }

 static async Task<string> ReadCicdPaasBoundedStringAsync(HttpResponseMessage resp, int maxBytes, CancellationToken ct) {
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

 static async Task<string> FetchCicdPaasAtomAsync(HttpClient primary, HttpClient fallback, string url) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(CcpSourceTimeoutSeconds))) {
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
        attemptCts.CancelAfter(TimeSpan.FromSeconds(CcpPrimaryAttemptSeconds));
       }
       using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, "application/atom+xml,application/xml,text/xml;q=0.9,*/*;q=0.8", attemptCts.Token)) {
        if (!resp.IsSuccessStatusCode) {
         if (hasFallback) continue;
         return null;
        }
        return await ReadCicdPaasBoundedStringAsync(resp, CcpMaxResponseBytes, attemptCts.Token);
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

 static string ReadCicdPaasOptionalFile(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   string content = ReadTextReadOnlyShared(path);
   return IsLikelyValidJson(content) ? content : null;
  } catch (Exception) {
   return null;
  }
 }

 internal static async Task<string> BuildCicdPaasRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  string vpsRaw = null;
  string creditsRaw = null;
  string cloudInfraRaw = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = ReadCicdPaasOptionalFile(Path.Combine(cacheDir, "live-cicd-paas.json"));
   vpsRaw = ReadCicdPaasOptionalFile(Path.Combine(cacheDir, "live-vps-prices.json"));
   if (string.IsNullOrEmpty(vpsRaw)) vpsRaw = ReadCicdPaasOptionalFile(Path.Combine(cacheDir, "vps-prices.json"));
   creditsRaw = ReadCicdPaasOptionalFile(Path.Combine(cacheDir, "live-credits-perks.json"));
   cloudInfraRaw = ReadCicdPaasOptionalFile(Path.Combine(cacheDir, "live-cloud-infra.json"));
  }
  decimal usdCny = ReadCicdPaasUsdCny(cacheDir);

  var liveAtoms = new Dictionary<string, CcpAtomReleaseInfo>(4, StringComparer.OrdinalIgnoreCase);
  var atomLock = new object();

  var atomEndpoints = new Tuple<string, string, string>[] {
   Tuple.Create("act", CcpActAtomUrl, "nektos/act"),
   Tuple.Create("coolify", CcpCoolifyAtomUrl, "coollabsio/coolify"),
   Tuple.Create("dokploy", CcpDokployAtomUrl, "Dokploy/dokploy"),
   Tuple.Create("devpod", CcpDevpodAtomUrl, "loft-sh/devpod")
  };

  using (var gate = new SemaphoreSlim(CcpConcurrency, CcpConcurrency)) {
   var tasks = new List<Task>(atomEndpoints.Length);
   for (int i = 0; i < atomEndpoints.Length; i++) {
    var ep = atomEndpoints[i];
    tasks.Add(RunThrottledAsync(gate, async () => {
     string xmlRaw = await FetchCicdPaasAtomAsync(primary, fallback, ep.Item2);
     if (string.IsNullOrWhiteSpace(xmlRaw)) return;
     var parsed = await Task.Run(() => ParseCicdPaasReleaseAtom(xmlRaw, ep.Item3));
     if (parsed != null && parsed.Ok) {
      lock (atomLock) {
       liveAtoms[ep.Item1] = parsed;
      }
     }
    }));
   }
   await Task.WhenAll(tasks);
  }

  return await Task.Run(() => BuildCicdPaasRadarJson(liveAtoms, vpsRaw, creditsRaw, cloudInfraRaw, existingRaw, usdCny));
 }

 internal static void SaveCicdPaasCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid cicd-paas radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > CcpMaxPayloadBytes) {
   throw new InvalidDataException("Cicd-paas radar cache exceeds 26624 byte limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  Directory.CreateDirectory(cacheDir);
  string livePath = Path.Combine(cacheDir, "live-cicd-paas.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncCicdPaasRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-cicd-paas.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, CicdPaasRadarTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["cicd-paas.jsonState"] = "ok";
    data["cicd-paas.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm");
   }
   return;
  }

  try {
   string payload = await BuildCicdPaasRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > CcpMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["cicd-paas.jsonState"] = "error"; }
    }
    return;
   }
   SaveLiveCache("cicd-paas.json", payload);
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["cicd-paas.jsonState"] = "error"; }
   }
  }
 }
}
