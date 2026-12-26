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
 // Zero Trust Mesh VPN, SSO/CIAM & Secrets Vault Self-Host Alt Radar (52nd Engine · V22.0)
 // ============================================================================

 internal static readonly TimeSpan ZeroTrustAuthAltTtl = TimeSpan.FromMinutes(360);

 const int ZtMaxPayloadBytes = 26624;
 const int ZtConcurrency = 4;
 const int ZtSourceTimeoutSeconds = 12;
 const int ZtPrimaryAttemptSeconds = 7;
 const int ZtMaxResponseBytes = 4 * 1024 * 1024;
 const int ZtMaxAtomEntries = 6;

 const decimal ZtFallbackUsdCny = 6.6886m;
 const decimal ZtMinUsdCny = 6.0m;
 const decimal ZtMaxUsdCny = 8.5m;

 const decimal ZtFallbackVps2C4GCnyMo = 27.69m;
 const decimal ZtFallbackVps4C8GCnyMo = 52.44m;
 const decimal ZtFallbackVps8C16GCnyMo = 118.19m;
 const decimal ZtFallbackBackupCnyGbMo = 0.0401m;
 const decimal ZtFallbackBackupUsdGbMo = 0.006m;

 // Baseline workload: 50 seats * 50k external MAU * 500 secrets (5 SAML conns) * full_zt_iam focus
 const int ZtBaselineSeats = 50;
 const int ZtBaselineMau = 50000;
 const int ZtBaselineSecrets = 500;
 const string ZtBaselineFocus = "full_zt_iam";

 const string ZtTrackMesh = "zerotrust_mesh";
 const string ZtTrackSso = "sso_iam";
 const string ZtTrackSecrets = "secrets_kms";

 const string ZtKindSelfHost = "selfhost_zt";
 const string ZtKindSeatSaas = "seat_saas";
 const string ZtKindCiamMauSaas = "ciam_mau_saas";
 const string ZtKindSecretsCloud = "secrets_cloud";

 const string ZtHeadscaleAtomUrl = "https://github.com/juanfont/headscale/releases.atom";
 const string ZtNetBirdAtomUrl = "https://github.com/netbirdio/netbird/releases.atom";
 const string ZtCasdoorAtomUrl = "https://github.com/casdoor/casdoor/releases.atom";
 const string ZtAuthentikAtomUrl = "https://github.com/goauthentik/authentik/releases.atom";
 const string ZtInfisicalAtomUrl = "https://github.com/Infisical/infisical/releases.atom";

 readonly object zeroTrustAuthAltSync = new object();

 static readonly Regex ztUsdCnyHeadRegex = new Regex(
  @"""(?:usd_cny|fx_usd_cny)""\s*:\s*([0-9]+(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex ztReleaseTagUrlRegex = new Regex(
  @"/releases/tag/([^?#]+)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex ztAtomIdTagRegex = new Regex(
  @"Repository/\d+/(.+)$",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex ztReleasedSuffixRegex = new Regex(
  @"[-_\s](?:released|release)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex ztRollingTagRegex = new Regex(
  @"^(?:nightly|canary|alpha|beta|rc|preview|dev|pre|snapshot|edge|experimental|insiders|latest|main|master|continuous)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex ztPrereleaseTagRegex = new Regex(
  @"(?:(?:^|[-._])(?:nightly|canary|alpha|beta|rc|preview|dev|pre|snapshot|edge|experimental|insiders)(?:[-._]?\d*)?(?:$|[-._])|(?:^|[._-])(?:a|b|rc)[._-]?\d+$)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 // Sub-package tags like cli/v0.1.0 or sdk/v1.0.0, while allowing authentik's primary "version/2026.x.y" tag format
 static readonly Regex ztSecondaryTagRegex = new Regex(
  @"^(?!version/)(?:[a-z0-9._-]+/|prototype-)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex ztSemverExtractRegex = new Regex(
  @"(?:^|[/@_ -]|v)(\d+\.\d+(?:\.\d+){0,2}(?:-[0-9A-Za-z.-]+)?)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex ztControlCharRegex = new Regex(
  @"[\r\n\t\x00-\x1F\x7F]+",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 public sealed class ZtSourceStatus {
  public bool ok { get; set; }
  public string detail { get; set; }
  public string version { get; set; }
  public string released_at { get; set; }
  public int count { get; set; }
  public string url { get; set; }
 }

 public sealed class ZtSources {
  public ZtSourceStatus headscale_atom { get; set; }
  public ZtSourceStatus netbird_atom { get; set; }
  public ZtSourceStatus casdoor_atom { get; set; }
  public ZtSourceStatus authentik_atom { get; set; }
  public ZtSourceStatus infisical_atom { get; set; }
 }

 public sealed class ZtBenchmarks {
  public decimal vps_2c4g_monthly_cny { get; set; }
  public string vps_2c4g_label { get; set; }
  public decimal vps_4c8g_monthly_cny { get; set; }
  public string vps_4c8g_label { get; set; }
  public decimal vps_8c16g_monthly_cny { get; set; }
  public string vps_8c16g_label { get; set; }
  public decimal backup_gb_monthly_cny { get; set; }
  public decimal backup_gb_monthly_usd { get; set; }
  public string backup_storage_label { get; set; }
  public int baseline_team_seats { get; set; }
  public int baseline_external_mau { get; set; }
  public int baseline_secrets_count { get; set; }
  public string baseline_focus { get; set; }
  public decimal assassin_peak_baseline_cny { get; set; }
  public string assassin_peak_label { get; set; }
  public decimal best_selfhost_baseline_cny { get; set; }
  public decimal max_saved_baseline_cny { get; set; }
  public string basis_note { get; set; }
 }

 public sealed class ZtSummary {
  public int total { get; set; }
  public int mesh_count { get; set; }
  public int sso_count { get; set; }
  public int secrets_count { get; set; }
  public int selfhost_count { get; set; }
  public int zero_seat_mau_tax_count { get; set; }
  public int live_feeds_ok { get; set; }
  public int live_feeds_total { get; set; }
  public decimal max_saved_cny_baseline { get; set; }
 }

 public sealed class ZtPricingParams {
  public string kind { get; set; }
  public string vps_tier { get; set; }
  public int free_seats { get; set; }
  public int free_mau { get; set; }
  public decimal base_usd { get; set; }
  public decimal per_seat_usd { get; set; }
  public decimal per_1k_mau_usd { get; set; }
  public decimal per_saml_conn_usd { get; set; }
  public decimal per_100_secrets_usd { get; set; }
  public bool zero_seat_mau_tax { get; set; }
  public bool selfhost_capable { get; set; }
 }

 public sealed class ZtCatalogItem {
  public string id { get; set; }
  public string name { get; set; }
  public string track { get; set; }
  public string billing_model { get; set; }
  public string license { get; set; }
  public string free_tier { get; set; }
  public bool selfhost_capable { get; set; }
  public bool zero_seat_mau_tax { get; set; }
  public bool is_assassin_ref { get; set; }
  public string vps_tier { get; set; }
  public string source_key { get; set; }
  public decimal est_cny_baseline { get; set; }
  public decimal vs_assassin_saved_cny { get; set; }
  public ZtPricingParams pricing_params { get; set; }
  public string latest_version { get; set; }
  public string released_at { get; set; }
  public bool source_matched { get; set; }
  public string quick_cmd { get; set; }
  public string pitfall_note { get; set; }
  public string url { get; set; }
 }

 public sealed class ZtRadarPayload {
  public string updated_at { get; set; }
  public decimal fx_usd_cny { get; set; }
  public ZtSources sources { get; set; }
  public ZtBenchmarks benchmarks { get; set; }
  public ZtSummary summary { get; set; }
  public List<ZtCatalogItem> items { get; set; }
 }

 internal sealed class ZtAtomReleaseInfo {
  public bool Ok;
  public string Version;
  public string ReleasedAt;
  public string ReleaseUrl;
 }

 sealed class ZtPriorItem {
  public string LatestVersion;
  public string ReleasedAt;
 }

 sealed class ZtPriorCache {
  public Dictionary<string, ZtAtomReleaseInfo> Sources;
  public Dictionary<string, ZtPriorItem> Items;
 }

 internal sealed class ZtVpsBench {
  public decimal Vps2C4GCnyMo;
  public string Vps2C4GLabel;
  public decimal Vps4C8GCnyMo;
  public string Vps4C8GLabel;
  public decimal Vps8C16GCnyMo;
  public string Vps8C16GLabel;
 }

 internal sealed class ZtBackupBench {
  public decimal UsdGbMo;
  public decimal CnyGbMo;
  public string Label;
 }

 sealed class ZtCatalogSpec {
  public string Id;
  public string Name;
  public string Track;
  public string BillingModel;
  public string License;
  public string FreeTier;
  public bool SelfhostCapable;
  public bool ZeroSeatMauTax;
  public bool IsAssassinRef;
  public string VpsTier;
  public ZtPricingParams Pricing;
  public string SourceKey;
  public string QuickCmd;
  public string PitfallNote;
  public string Url;

  public ZtCatalogSpec(
   string id,
   string name,
   string track,
   string billingModel,
   string license,
   string freeTier,
   bool selfhostCapable,
   bool zeroSeatMauTax,
   bool isAssassinRef,
   string vpsTier,
   ZtPricingParams pricing,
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
   ZeroSeatMauTax = zeroSeatMauTax;
   IsAssassinRef = isAssassinRef;
   VpsTier = vpsTier;
   Pricing = pricing;
   SourceKey = sourceKey;
   QuickCmd = quickCmd;
   PitfallNote = pitfallNote;
   Url = url;
  }
 }

 static ZtPricingParams MakeZtPricing(
  string kind,
  string vpsTier,
  int freeSeats,
  int freeMau,
  decimal baseUsd,
  decimal perSeatUsd,
  decimal per1kMauUsd,
  decimal perSamlConnUsd,
  decimal per100SecretsUsd,
  bool zeroSeatMauTax,
  bool selfhostCapable) {
  return new ZtPricingParams {
   kind = kind,
   vps_tier = vpsTier,
   free_seats = freeSeats,
   free_mau = freeMau,
   base_usd = ZtRoundClean(baseUsd, 2),
   per_seat_usd = ZtRoundClean(perSeatUsd, 2),
   per_1k_mau_usd = ZtRoundClean(per1kMauUsd, 2),
   per_saml_conn_usd = ZtRoundClean(perSamlConnUsd, 2),
   per_100_secrets_usd = ZtRoundClean(per100SecretsUsd, 2),
   zero_seat_mau_tax = zeroSeatMauTax,
   selfhost_capable = selfhostCapable
  };
 }

 static readonly ZtCatalogSpec[] ztCatalog = {
  // ===== 1. zerotrust_mesh (7 items: 零信任异地组网与内网穿透平替) =====
  new ZtCatalogSpec(
   "headscale-selfhost",
   "Headscale + DERP (Tailscale 控制面开源平替)",
   ZtTrackMesh,
   "BSD-3 开源 $0 · 2C4G 自建零席位税+低延迟DERP",
   "BSD-3-Clause",
   "100% 兼容 Tailscale 客户端 · 无限节点/无限席位零税",
   true, true, false, "2c4g",
   MakeZtPricing(ZtKindSelfHost, "2c4g", 0, 0, 0m, 0m, 0m, 0m, 0m, true, true),
   "headscale_atom",
   "docker run -d --name headscale -p 8080:8080 -v ./config:/etc/headscale headscale/headscale:latest serve",
   "直连 Tailscale 官方客户端零席位税；建议自建亚太 DERP 中继并开启 OIDC 登录防打洞受限",
   "https://github.com/juanfont/headscale"),

  new ZtCatalogSpec(
   "netbird-wireguard-oss",
   "NetBird WireGuard (零信任组网+SSO+细粒度ACL)",
   ZtTrackMesh,
   "BSD-3 开源 $0 · 4C8G 一体控制面零设备席位税",
   "BSD-3-Clause",
   "内置 Web 管理台 + OIDC 单点登录 + 零设备数限制",
   true, true, false, "4c8g",
   MakeZtPricing(ZtKindSelfHost, "4c8g", 0, 0, 0m, 0m, 0m, 0m, 0m, true, true),
   "netbird_atom",
   "curl -fsSL https://github.com/netbirdio/netbird/releases/latest/download/getting-started-with-zitadel.sh | bash",
   "开箱自带 Web UI 与组策略 ACL，平替商业组网；全栈含 TURN 中继建议 4C8G 起步",
   "https://github.com/netbirdio/netbird"),

  new ZtCatalogSpec(
   "firezone-rust-ztna",
   "Firezone Rust ZTNA (WireGuard 企业网关+DNS分流)",
   ZtTrackMesh,
   "Apache-2.0 开源 $0 · 2C4G Rust 内核零席位税",
   "Apache-2.0",
   "Rust 内核低占用 + 域名级资源网关 + OIDC/MFA",
   true, true, false, "2c4g",
   MakeZtPricing(ZtKindSelfHost, "2c4g", 0, 0, 0m, 0m, 0m, 0m, 0m, true, true),
   "",
   "docker run -d --name firezone-gw --cap-add=NET_ADMIN -e FIREZONE_TOKEN=<TOKEN> ghcr.io/firezone/gateway:latest",
   "Rust WireGuard 性能极稳，适合按内部域名颗粒度开放数据库/管理台；自建控制面版本需核对授权",
   "https://github.com/firezone/firezone"),

  new ZtCatalogSpec(
   "cloudflare-zero-trust-free",
   "Cloudflare Zero Trust (Access + Tunnel 50席免)",
   ZtTrackMesh,
   "<=50 席永久 $0 · 超 50 席按 $7/席/月阶梯计费",
   "Freemium SaaS",
   "50 席免费内网穿透 + 浏览器零信任 Access 免公网IP",
   false, false, false, "edge",
   MakeZtPricing(ZtKindSeatSaas, "edge", 50, 0, 0m, 7.0m, 0m, 0m, 0m, false, false),
   "",
   "docker run -d --name cloudflared cloudflare/cloudflared:latest tunnel --no-autoupdate run --token <TOKEN>",
   "50 席以内中小团队免费天花板，免公网中继；超 50 席按 $7/席/月计费，大团队建议切自建",
   "https://www.cloudflare.com/plans/zero-trust-services/"),

  new ZtCatalogSpec(
   "zerotier-selfhost-planet",
   "ZeroTier + 自建 Planet/Moon (二层局域网零税)",
   ZtTrackMesh,
   "开源自建 $0 · 2C4G 私有 Planet 根服务器零席位税",
   "MPL/BSL",
   "二层虚拟局域网 P2P 打洞 · 自建根服解除免费节点限制",
   true, true, false, "2c4g",
   MakeZtPricing(ZtKindSelfHost, "2c4g", 0, 0, 0m, 0m, 0m, 0m, 0m, true, true),
   "",
   "docker run -d --name zt-planet -p 9993:9993/udp -p 3443:3443 -v zt_data:/var/lib/zerotier-one xubiaolin/zerotier-planet:latest",
   "原生二层组播适合 NAS/工控/异地局域网互联；务必自建 Planet 替代官方免费 10 节点上限",
   "https://github.com/zerotier/ZeroTierOne"),

  new ZtCatalogSpec(
   "tailscale-enterprise-assassin",
   "Tailscale Premium / Enterprise (席位刺客对照)",
   ZtTrackMesh,
   "$6~$18/用户/月按席位线性抽税 · 团队扩编账单暴涨",
   "Commercial SaaS",
   "Personal 免费仅 3 用户 · 企业 SSO/审计强制 $18/席/月",
   false, false, true, "saas",
   MakeZtPricing(ZtKindSeatSaas, "saas", 3, 0, 0m, 18.0m, 0m, 0m, 0m, false, false),
   "",
   "curl -fsSL https://tailscale.com/install.sh | sh && tailscale up --authkey=<TSKEY>",
   "典型席位税刺客：50~200 人开启审计与 ACL 按 $18/人/月线性扣费，切 Headscale 省 99%",
   "https://tailscale.com/pricing"),

  new ZtCatalogSpec(
   "twingate-perimeter81-assassin",
   "Twingate / Harmony SASE (高阶席位+SSO刺客)",
   ZtTrackMesh,
   "$10~$16+/席/月 + 企业 SSO/IdP 同步高阶强制加价",
   "Commercial SaaS",
   "Starter 仅 5 席 · 接企业 SAML/SCIM 强制升级高价档",
   false, false, true, "saas",
   MakeZtPricing(ZtKindSeatSaas, "saas", 0, 0, 0m, 16.0m, 0m, 45.0m, 0m, false, false),
   "",
   "docker run -d --name twingate-conn -e TWINGATE_NETWORK=<NET> -e TWINGATE_ACCESS_TOKEN=<TOK> twingate/connector:1",
   "企业 ZTNA 典型 SSO 税刺客：仅基础连接器免费，团队接 Okta/SAML 与日志审计月费轻松破万",
   "https://www.twingate.com/pricing"),

  // ===== 2. sso_iam (7 items: 开源 SSO 单点登录与 CIAM 用户鉴权平替) =====
  new ZtCatalogSpec(
   "casdoor-iam-selfhost",
   "Casdoor Go IAM (微信/飞书/钉钉/OIDC 统一中台)",
   ZtTrackSso,
   "Apache-2.0 开源 $0 · 2C4G 自建零 MAU 零席位税",
   "Apache-2.0",
   "原生支持微信/飞书/钉钉/GitHub/Passkey 扫码零 MAU 税",
   true, true, false, "2c4g",
   MakeZtPricing(ZtKindSelfHost, "2c4g", 0, 0, 0m, 0m, 0m, 0m, 0m, true, true),
   "casdoor_atom",
   "docker run -d --name casdoor -p 8000:8000 -v ./conf/app.conf:/conf/app.conf casbin/casdoor:latest",
   "国内团队 SSO/CIAM 性价比王者，Go 单进程低内存自带国内全渠道扫码登录；生产请外置 MySQL/PG",
   "https://github.com/casdoor/casdoor"),

  new ZtCatalogSpec(
   "authentik-sso-selfhost",
   "Authentik 企业级 SSO 与反向代理鉴权网关",
   ZtTrackSso,
   "MIT 开源 $0 · 4C8G 一体替代 Okta 零席位零 MAU 税",
   "MIT",
   "OIDC/SAML/LDAP/Radius/ForwardAuth 网关一体零税",
   true, true, false, "4c8g",
   MakeZtPricing(ZtKindSelfHost, "4c8g", 0, 0, 0m, 0m, 0m, 0m, 0m, true, true),
   "authentik_atom",
   "wget https://goauthentik.io/docker-compose.yml && docker compose up -d",
   "Okta 最佳开源平替：可视化鉴权流极强且自带 Outpost 代理保护无鉴权内网面板；需 4C8G RAM",
   "https://github.com/goauthentik/authentik"),

  new ZtCatalogSpec(
   "keycloak-iam-selfhost",
   "Keycloak 旗舰开源 IAM (金融级多租户联邦身份)",
   ZtTrackSso,
   "Apache-2.0 开源 $0 · 4C8G 全协议零席位零 MAU 税",
   "Apache-2.0",
   "SAML2/OIDC/OAuth2/LDAP 联邦标准底座 · 零许可费",
   true, true, false, "4c8g",
   MakeZtPricing(ZtKindSelfHost, "4c8g", 0, 0, 0m, 0m, 0m, 0m, 0m, true, true),
   "",
   "docker run -d --name keycloak -p 8080:8080 -e KC_BOOTSTRAP_ADMIN_USERNAME=admin -e KC_BOOTSTRAP_ADMIN_PASSWORD=<PASS> quay.io/keycloak/keycloak:latest start",
   "政企金融级 IAM 工业标准，协议覆盖无死角；JVM 内存起步较高，建议 4C8G 并做双机缓存同步",
   "https://github.com/keycloak/keycloak"),

  new ZtCatalogSpec(
   "zitadel-logto-oss",
   "Logto / Zitadel 云原生多租户 CIAM 自建版",
   ZtTrackSso,
   "MPL-2.0/Apache-2.0 $0 · 4C8G 现代 SaaS 登录零 MAU 税",
   "MPL-2.0/Apache-2.0",
   "开箱现代登录框 + 组织多租户 RBAC + Passkey 零 MAU 税",
   true, true, false, "4c8g",
   MakeZtPricing(ZtKindSelfHost, "4c8g", 0, 0, 0m, 0m, 0m, 0m, 0m, true, true),
   "",
   "curl -fsSL https://raw.githubusercontent.com/logto-io/logto/HEAD/docker-compose.yml | docker compose -f - up -d",
   "出海 SaaS 现代鉴权平替：内置 B2B 组织与 RBAC 权限，250k MAU 也能零税运行",
   "https://github.com/logto-io/logto"),

  new ZtCatalogSpec(
   "auth0-b2b-mau-assassin",
   "Auth0 B2B / Enterprise (MAU+企业SAML双重刺客)",
   ZtTrackSso,
   "$240 底消 + $28/千MAU 阶梯暴涨 + $250/企业SAML连接",
   "Commercial SaaS",
   "Free 档缺企业 SAML/高阶 MFA · B2B 客户越多越天价",
   false, false, true, "saas",
   MakeZtPricing(ZtKindCiamMauSaas, "saas", 0, 5000, 240.0m, 0m, 28.0m, 250.0m, 0m, false, false),
   "",
   "npm i @auth0/auth0-react && curl -s https://<TENANT>.auth0.com/.well-known/openid-configuration",
   "头号 CIAM 刺客：外部 MAU 阶梯价叠加每个 B2B 企业 SAML 连接年费，切 Logto 省 99%",
   "https://auth0.com/pricing"),

  new ZtCatalogSpec(
   "clerk-pro-mau-assassin",
   "Clerk Pro + B2B SaaS (超10k MAU+$100/SSO刺客)",
   ZtTrackSso,
   "$25 底座 + 超 10k MAU 按 $0.02/MAU + $100/企业SSO",
   "Commercial SaaS",
   "Free 10k MAU 上手丝滑 · 破圈增长后 MAU 与 SSO 暴雷",
   false, false, true, "saas",
   MakeZtPricing(ZtKindCiamMauSaas, "saas", 0, 10000, 25.0m, 0m, 20.0m, 100.0m, 0m, false, false),
   "",
   "npm i @clerk/nextjs && export NEXT_PUBLIC_CLERK_PUBLISHABLE_KEY=<PK>",
   "独立开发增长刺客：50k~250k MAU 叠加 5~20 个企业 SSO 连接月费飙至数万元，建议早切自建",
   "https://clerk.com/pricing"),

  new ZtCatalogSpec(
   "okta-workforce-sso-assassin",
   "Okta Workforce Identity (SSO+MFA+生命周期刺客)",
   ZtTrackSso,
   "SSO+MFA+Lifecycle 叠加高达 $12~$23+/员工席位/月",
   "Commercial SaaS",
   "无免费层 · 仅买基础 SSO 不够，安全合规组件全按人头叠加",
   false, false, true, "saas",
   MakeZtPricing(ZtKindSeatSaas, "saas", 0, 0, 0m, 21.0m, 0m, 25.0m, 0m, false, false),
   "",
   "curl -s https://<ORG>.okta.com/api/v1/users -H \"Authorization: SSWS <API_TOKEN>\"",
   "典型企业席位刺客：50~200 员工配齐 SSO+MFA+生命周期管理月费高企，切 Authentik 省 99%",
   "https://www.okta.com/pricing/"),

  // ===== 3. secrets_kms (6 items: 密钥托管 Vault·环境变量同步与密码库平替) =====
  new ZtCatalogSpec(
   "infisical-secrets-selfhost",
   "Infisical 密钥与环境变量协同中台 (自建开源版)",
   ZtTrackSecrets,
   "MIT 开源 $0 · 4C8G 自建零席位税+K8s/CI实时同步",
   "MIT",
   "GitHub/K8s/Docker 密钥同步 + 动态轮换 + 审计零席位税",
   true, true, false, "4c8g",
   MakeZtPricing(ZtKindSelfHost, "4c8g", 0, 0, 0m, 0m, 0m, 0m, 0m, true, true),
   "infisical_atom",
   "docker run -d --name infisical -p 8080:8080 -e ENCRYPTION_KEY=<KEY> -e DB_CONNECTION_URI=<PG> infisical/infisical:latest",
   "Doppler 开源平替，CLI 实时注入 .env 告别明文；生产务必异地加密备份主密钥",
   "https://github.com/Infisical/infisical"),

  new ZtCatalogSpec(
   "vaultwarden-rust-selfhost",
   "Vaultwarden Rust (极轻 Bitwarden 团队密码库)",
   ZtTrackSecrets,
   "GPL-3.0 开源 $0 · 2C4G (<50MB RAM) 零席位税",
   "GPL-3.0",
   "100% 兼容 Bitwarden 全端 · 团队共享库/TOTP/Passkey 零税",
   true, true, false, "2c4g",
   MakeZtPricing(ZtKindSelfHost, "2c4g", 0, 0, 0m, 0m, 0m, 0m, 0m, true, true),
   "",
   "docker run -d --name vaultwarden -p 8080:80 -v vw_data:/data vaultwarden/server:latest",
   "团队密码库神兵，<50MB 内存省掉商业密码库席位税；务必配 R2 加密定时冷备",
   "https://github.com/dani-garcia/vaultwarden"),

  new ZtCatalogSpec(
   "openbao-sops-age-oss",
   "OpenBao (开源 Vault 分支) + Mozilla SOPS/age",
   ZtTrackSecrets,
   "MPL-2.0 开源 $0 · 2C4G Linux 基金会托管零许可税",
   "MPL-2.0",
   "100% 兼容 Vault API 动态凭据 + GitOps SOPS/age 零税",
   true, true, false, "2c4g",
   MakeZtPricing(ZtKindSelfHost, "2c4g", 0, 0, 0m, 0m, 0m, 0m, 0m, true, true),
   "",
   "docker run -d --name openbao --cap-add=IPC_LOCK -p 8200:8200 quay.io/openbao/openbao:latest server",
   "彻底规避 BSL 变更与 HCP 集群底消；中小项目配合 SOPS+age 直入 Git 运维零负担",
   "https://github.com/openbao/openbao"),

  new ZtCatalogSpec(
   "doppler-team-seat-assassin",
   "Doppler Team / Enterprise (密钥席位刺客对照)",
   ZtTrackSecrets,
   "$21~$45+/开发者席位/月 · 团队扩编环境变量税飙升",
   "Commercial SaaS",
   "Free 限 5 人且无 SAML/审计 · Team 档按 $21/席/月抽税",
   false, false, true, "saas",
   MakeZtPricing(ZtKindSeatSaas, "saas", 5, 0, 0m, 21.0m, 0m, 40.0m, 0m, false, false),
   "",
   "doppler login && doppler run -- node server.js",
   "典型开发者席位税：同步 .env 环境变量 50 人月费破 ¥7,600，切 Infisical 自建省 99%",
   "https://www.doppler.com/pricing"),

  new ZtCatalogSpec(
   "hashicorp-hcp-vault-assassin",
   "HCP Vault Dedicated (云托管集群底消+实体刺客)",
   ZtTrackSecrets,
   "集群小时底消 ~$500~$1,580+/月 + 超额 Client 实体税",
   "Commercial Cloud",
   "无永久免费集群 · 仅 Standard Small 常驻即破 $1,150/月",
   false, false, true, "cloud",
   MakeZtPricing(ZtKindSecretsCloud, "cloud", 25, 0, 1150.0m, 1.50m, 0m, 0m, 18.0m, false, false),
   "",
   "export VAULT_ADDR=https://<CLUSTER>.vault.hashicorp.cloud:8200 && vault status",
   "云托管底消巨兽：即使极低流量也按小时扣高额集群费，容器频繁重启还会触发 Client 实体账单暴涨",
   "https://www.hashicorp.com/en/products/vault/pricing"),

  new ZtCatalogSpec(
   "aws-secrets-kms-assassin",
   "AWS Secrets Manager + KMS (密钥条数+API刺客)",
   ZtTrackSecrets,
   "$0.40/Secret/月 + $1/CMK + $0.05/万次 API 调用税",
   "Commercial Cloud",
   "无免费 Secrets · 多环境微服务与高频拉取账单滚雪球",
   false, false, true, "cloud",
   MakeZtPricing(ZtKindSecretsCloud, "cloud", 0, 0, 12.0m, 0m, 0m, 0m, 55.0m, false, false),
   "",
   "aws secretsmanager get-secret-value --secret-id prod/app/env --query SecretString",
   "隐形微服务税：拆分独立 Secret 叠加高频冷启动调用极易超支，建议合包或切 OpenBao",
   "https://aws.amazon.com/secrets-manager/pricing/")
 };

 internal static decimal ClampZeroTrustAuthUsdCny(decimal rawRate) {
  if (rawRate <= 0m) return ZtFallbackUsdCny;
  if (rawRate < ZtMinUsdCny) return ZtMinUsdCny;
  if (rawRate > ZtMaxUsdCny) return ZtMaxUsdCny;
  return ZtRoundClean(rawRate, 4);
 }

 static decimal ZtRoundClean(decimal value, int decimals) {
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

 static string ZtCleanText(string raw, int maxLen) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  string s;
  try {
   s = ztControlCharRegex.Replace(raw, " ").Trim();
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

 static bool ZtTryParseDecimal(object raw, out decimal value) {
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

 static string ZtGetDictString(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return "";
  return Convert.ToString(obj, CultureInfo.InvariantCulture) ?? "";
 }

 static bool ZtGetDictBool(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return false;
  if (obj is bool) return (bool)obj;
  string s = Convert.ToString(obj, CultureInfo.InvariantCulture);
  return string.Equals(s, "true", StringComparison.OrdinalIgnoreCase);
 }

 internal static string ZtSanitizeHttpsUrl(string rawUrl) {
  if (string.IsNullOrWhiteSpace(rawUrl)) return "";
  Uri parsed;
  if (Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out parsed) && IsSafeHttpsUri(parsed)) {
   return parsed.AbsoluteUri;
  }
  return "";
 }

 static string ZtNormalizeIsoTimestamp(string raw) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  DateTimeOffset dt;
  if (DateTimeOffset.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt)) {
   return dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  }
  return ZtCleanText(raw, 24);
 }

 static bool ZtTryReadUsdCnyFromFxFile(string path, out decimal rate) {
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
    && ZtTryParseDecimal(topObj, out parsed)
    && parsed >= ZtMinUsdCny && parsed <= ZtMaxUsdCny) {
    rate = ZtRoundClean(parsed, 4);
    return true;
   }

   object curObj;
   if (root.TryGetValue("currencies", out curObj)) {
    var list = curObj as IList;
    if (list != null) {
     for (int i = 0; i < list.Count; i++) {
      var cur = list[i] as Dictionary<string, object>;
      if (cur == null) continue;
      if (!string.Equals(ZtGetDictString(cur, "code").Trim(), "USD", StringComparison.OrdinalIgnoreCase)) continue;
      object cnyObj;
      if (cur.TryGetValue("cny_per_unit", out cnyObj) && ZtTryParseDecimal(cnyObj, out parsed)
       && parsed >= ZtMinUsdCny && parsed <= ZtMaxUsdCny) {
       rate = ZtRoundClean(parsed, 4);
       return true;
      }
      object upcObj;
      decimal upc;
      if (cur.TryGetValue("units_per_cny", out upcObj) && ZtTryParseDecimal(upcObj, out upc) && upc > 0.05m) {
       decimal inv = 1m / upc;
       if (inv >= ZtMinUsdCny && inv <= ZtMaxUsdCny) {
        rate = ZtRoundClean(inv, 4);
        return true;
       }
      }
     }
    }
   }
  } catch (Exception) { }
  return false;
 }

 static bool ZtTryReadUsdCnyFromHead(string path, out decimal rate) {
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
    var m = ztUsdCnyHeadRegex.Match(head);
    decimal parsed;
    if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)
     && parsed >= ZtMinUsdCny && parsed <= ZtMaxUsdCny) {
     rate = ZtRoundClean(parsed, 4);
     return true;
    }
   } catch (RegexMatchTimeoutException) { }
  } catch (Exception) { }
  return false;
 }

 internal static decimal ReadZeroTrustAuthUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return ZtFallbackUsdCny;
  decimal rate;
  if (ZtTryReadUsdCnyFromFxFile(Path.Combine(cacheDir, "live-fx-payment.json"), out rate)) return rate;
  if (ZtTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-search-log-alt.json"), out rate)) return rate;
  if (ZtTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-cdn-storage.json"), out rate)) return rate;
  return ZtFallbackUsdCny;
 }

 internal static ZtVpsBench ParseZeroTrustAuthVpsBenchmarks(string vpsRaw, decimal usdCny) {
  decimal safeFx = ClampZeroTrustAuthUsdCny(usdCny);
  var result = new ZtVpsBench {
   Vps2C4GCnyMo = ZtFallbackVps2C4GCnyMo,
   Vps2C4GLabel = "2C4G NVMe VPS 基准",
   Vps4C8GCnyMo = ZtFallbackVps4C8GCnyMo,
   Vps4C8GLabel = "4C8G NVMe VPS 基准",
   Vps8C16GCnyMo = ZtFallbackVps8C16GCnyMo,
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
    if (!row.TryGetValue("price_usd_month", out pObj) || !ZtTryParseDecimal(pObj, out priceUsd) || priceUsd <= 0.2m) continue;
    if (!row.TryGetValue("vcpu", out cObj) || !ZtTryParseDecimal(cObj, out vcpu) || vcpu < 2m) continue;
    if (!row.TryGetValue("ram_gb", out rObj) || !ZtTryParseDecimal(rObj, out ramGb) || ramGb < 4m) continue;

    string stType = ZtGetDictString(row, "storage_type").Trim().ToLowerInvariant();
    bool isNvme = string.Equals(stType, "nvme", StringComparison.Ordinal);

    string prov = ZtCleanText(ZtGetDictString(row, "provider"), 20);
    string plan = ZtCleanText(ZtGetDictString(row, "plan"), 24);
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
    result.Vps2C4GCnyMo = ZtRoundClean(best2 * safeFx, 2);
    result.Vps2C4GLabel = ZtCleanText(lbl2, 44);
   }
   if (best4 < decimal.MaxValue) {
    result.Vps4C8GCnyMo = ZtRoundClean(best4 * safeFx, 2);
    result.Vps4C8GLabel = ZtCleanText(lbl4, 44);
   }
   if (best8 < decimal.MaxValue) {
    result.Vps8C16GCnyMo = ZtRoundClean(best8 * safeFx, 2);
    result.Vps8C16GLabel = ZtCleanText(lbl8, 44);
   }
  } catch (Exception) { }

  return result;
 }

 internal static ZtBackupBench ParseZeroTrustAuthBackupBenchmark(string cdnStorageRaw, decimal usdCny) {
  decimal safeFx = ClampZeroTrustAuthUsdCny(usdCny);
  var result = new ZtBackupBench {
   UsdGbMo = ZtFallbackBackupUsdGbMo,
   CnyGbMo = ZtFallbackBackupCnyGbMo,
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
       if (!ZtGetDictBool(row, "zero_egress")) continue;
       decimal storageUsd = 0m;
       decimal minUsd = 0m;
       object sObj, mObj;
       if (!row.TryGetValue("storage_usd_gb_mo", out sObj) || !ZtTryParseDecimal(sObj, out storageUsd) || storageUsd <= 0.0005m || storageUsd > 1.0m) continue;
       if (row.TryGetValue("min_monthly_usd", out mObj)) ZtTryParseDecimal(mObj, out minUsd);
       if (minUsd > 0m) continue;
       if (storageUsd < bestUsd) {
        bestUsd = storageUsd;
        string name = ZtCleanText(ZtGetDictString(row, "name"), 36);
        bestLabel = string.IsNullOrEmpty(name) ? ZtGetDictString(row, "id") : name;
       }
      }
      if (bestUsd < decimal.MaxValue) {
       result.UsdGbMo = ZtRoundClean(bestUsd, 4);
       result.CnyGbMo = ZtRoundClean(bestUsd * safeFx, 4);
       result.Label = ZtCleanText(bestLabel, 44);
       return result;
      }
     }
    }
   } catch (Exception) { }
  }

  return result;
 }

 internal static string NormalizeZtFocus(string focus) {
  if (string.Equals(focus, "ztna_mesh", StringComparison.OrdinalIgnoreCase)) return "ztna_mesh";
  if (string.Equals(focus, "ciam_secrets", StringComparison.OrdinalIgnoreCase)) return "ciam_secrets";
  return ZtBaselineFocus;
 }

 internal static int ResolveZtSamlConns(int secretsCount) {
  if (secretsCount <= 100) return 1;
  if (secretsCount <= 500) return 5;
  return 20;
 }

 internal static decimal ComputeZeroTrustAuthMonthlyCny(
  ZtPricingParams p,
  int teamSeats,
  int externalMau,
  int secretsCount,
  string focus,
  decimal fxUsdCny,
  decimal vps2c4gCnyMo,
  decimal vps4c8gCnyMo,
  decimal backupGbCnyMo) {
  if (p == null) return 0m;

  decimal safeFx = ClampZeroTrustAuthUsdCny(fxUsdCny);
  int safeSeats = teamSeats < 1 ? 1 : teamSeats;
  int safeMau = externalMau < 0 ? 0 : externalMau;
  int safeSecrets = secretsCount < 1 ? 1 : secretsCount;
  string safeFocus = NormalizeZtFocus(focus);

  decimal safeVps2 = vps2c4gCnyMo > 0m ? vps2c4gCnyMo : ZtFallbackVps2C4GCnyMo;
  decimal safeVps4 = vps4c8gCnyMo > 0m ? vps4c8gCnyMo : ZtFallbackVps4C8GCnyMo;
  decimal safeBackupCny = backupGbCnyMo > 0m ? backupGbCnyMo : ZtFallbackBackupCnyGbMo;

  int samlConns = ResolveZtSamlConns(safeSecrets);
  decimal seatFactor = string.Equals(safeFocus, "ztna_mesh", StringComparison.Ordinal)
   ? 1.2m
   : (string.Equals(safeFocus, "ciam_secrets", StringComparison.Ordinal) ? 0.6m : 1.0m);
  decimal mauFactor = string.Equals(safeFocus, "ciam_secrets", StringComparison.Ordinal)
   ? 1.25m
   : (string.Equals(safeFocus, "ztna_mesh", StringComparison.Ordinal) ? 0.25m : 1.0m);
  decimal secretFactor = string.Equals(safeFocus, "ciam_secrets", StringComparison.Ordinal)
   ? 1.25m
   : (string.Equals(safeFocus, "ztna_mesh", StringComparison.Ordinal) ? 0.5m : 1.0m);

  string kind = string.IsNullOrEmpty(p.kind) ? ZtKindSeatSaas : p.kind;

  if (string.Equals(kind, ZtKindSelfHost, StringComparison.Ordinal)) {
   int highDims = (safeSeats >= 200 ? 1 : 0) + (safeMau >= 250000 ? 1 : 0) + (safeSecrets >= 2500 ? 1 : 0);
   string tier = string.IsNullOrEmpty(p.vps_tier) ? "4c8g" : p.vps_tier.ToLowerInvariant();
   decimal hostCny;
   if (string.Equals(tier, "2c4g", StringComparison.Ordinal)) {
    hostCny = highDims == 0 ? safeVps2 : (highDims == 1 ? safeVps4 : (safeVps4 * 2m));
   } else {
    hostCny = highDims == 0 ? safeVps4 : (highDims == 1 ? (safeVps4 * 2m) : (safeVps4 * 3m));
   }

   decimal backupGb = ((decimal)safeSeats * 0.20m * seatFactor)
    + (((decimal)safeMau / 1000m) * 0.10m * mauFactor)
    + (((decimal)safeSecrets / 100m) * 0.50m * secretFactor);
   decimal archiveCny = backupGb * safeBackupCny;
   return ZtRoundClean(hostCny + archiveCny, 2);
  }

  decimal effSeats = (decimal)safeSeats * seatFactor;
  decimal billableSeats = effSeats > (decimal)p.free_seats ? (effSeats - (decimal)p.free_seats) : 0m;
  decimal effSaml = (decimal)samlConns * secretFactor;

  if (string.Equals(kind, ZtKindCiamMauSaas, StringComparison.Ordinal)) {
   decimal effMau = (decimal)safeMau * mauFactor;
   decimal billableMauK = effMau > (decimal)p.free_mau ? ((effMau - (decimal)p.free_mau) / 1000m) : 0m;
   decimal totalUsd = p.base_usd
    + (billableMauK * p.per_1k_mau_usd)
    + (effSaml * p.per_saml_conn_usd);
   if (totalUsd < 0m) totalUsd = 0m;
   return ZtRoundClean(totalUsd * safeFx, 2);
  }

  if (string.Equals(kind, ZtKindSecretsCloud, StringComparison.Ordinal)) {
   decimal effSecrets100 = ((decimal)safeSecrets / 100m) * secretFactor;
   decimal totalUsd = p.base_usd
    + (effSecrets100 * p.per_100_secrets_usd)
    + (billableSeats * p.per_seat_usd);
   if (totalUsd < 0m) totalUsd = 0m;
   return ZtRoundClean(totalUsd * safeFx, 2);
  }

  // seat_saas (default)
  decimal seatTotalUsd = p.base_usd
   + (billableSeats * p.per_seat_usd)
   + (effSaml * p.per_saml_conn_usd);
  if (seatTotalUsd < 0m) seatTotalUsd = 0m;
  return ZtRoundClean(seatTotalUsd * safeFx, 2);
 }

 internal static bool ZtIsRollingTag(string tag) {
  if (string.IsNullOrWhiteSpace(tag)) return true;
  try {
   return ztRollingTagRegex.IsMatch(tag.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 internal static bool ZtIsPrereleaseTag(string value) {
  if (string.IsNullOrWhiteSpace(value)) return false;
  string cleaned = value.Trim();
  try {
   cleaned = ztReleasedSuffixRegex.Replace(cleaned, "");
  } catch (RegexMatchTimeoutException) { }
  if (ZtIsRollingTag(cleaned)) return true;
  try {
   return ztPrereleaseTagRegex.IsMatch(cleaned);
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static bool ZtIsSecondaryTag(string value) {
  if (string.IsNullOrWhiteSpace(value)) return false;
  try {
   return ztSecondaryTagRegex.IsMatch(value.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static string ZtExtractRawTag(string releaseUrl, string entryId) {
  if (!string.IsNullOrEmpty(releaseUrl)) {
   try {
    var m = ztReleaseTagUrlRegex.Match(releaseUrl);
    if (m.Success) {
     string rawTag = m.Groups[1].Value;
     try { rawTag = Uri.UnescapeDataString(rawTag); } catch (Exception) { }
     return ZtCleanText(rawTag.Trim('/'), 64);
    }
   } catch (RegexMatchTimeoutException) { }
  }
  if (!string.IsNullOrEmpty(entryId)) {
   try {
    var m = ztAtomIdTagRegex.Match(entryId);
    if (m.Success) {
     return ZtCleanText(m.Groups[1].Value.Trim('/'), 64);
    }
   } catch (RegexMatchTimeoutException) { }
  }
  return "";
 }

 static string ZtNormalizeReleaseTag(string rawTag) {
  string cleaned = ZtCleanText(rawTag, 48);
  if (string.IsNullOrEmpty(cleaned)) return "";
  try {
   cleaned = ztReleasedSuffixRegex.Replace(cleaned, "");
  } catch (RegexMatchTimeoutException) { }
  try {
   var m = ztSemverExtractRegex.Match(cleaned);
   if (m.Success) {
    return "v" + m.Groups[1].Value;
   }
  } catch (RegexMatchTimeoutException) { }
  return ZtCleanText(cleaned, 36);
 }

 static string ZtExtractReleaseVersion(string releaseUrl, string entryId, string entryTitle) {
  string rawTag = ZtExtractRawTag(releaseUrl, entryId);
  if (!string.IsNullOrEmpty(rawTag)) {
   string norm = ZtNormalizeReleaseTag(rawTag);
   if (!string.IsNullOrEmpty(norm)) return norm;
  }
  return ZtNormalizeReleaseTag(entryTitle);
 }

 internal static ZtAtomReleaseInfo ParseZeroTrustAuthReleaseAtom(string xmlRaw, string fallbackRepo) {
  var result = new ZtAtomReleaseInfo { Ok = false, Version = "", ReleasedAt = "", ReleaseUrl = "" };
  if (string.IsNullOrWhiteSpace(xmlRaw)) return result;

  try {
   var settings = new XmlReaderSettings {
    DtdProcessing = DtdProcessing.Prohibit,
    XmlResolver = null,
    MaxCharactersInDocument = 4000000,
    IgnoreComments = true,
    IgnoreWhitespace = true
   };

   ZtAtomReleaseInfo primaryStable = null;
   ZtAtomReleaseInfo primaryPrerelease = null;
   ZtAtomReleaseInfo secondaryStable = null;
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

      string safeLink = ZtSanitizeHttpsUrl(linkHref);
      if (string.IsNullOrEmpty(safeLink) && !string.IsNullOrEmpty(fallbackRepo)) {
       safeLink = ZtSanitizeHttpsUrl("https://github.com/" + fallbackRepo + "/releases");
      }
      string rawTag = ZtExtractRawTag(safeLink, entryId);
      string version = ZtExtractReleaseVersion(safeLink, entryId, title);
      string normDate = ZtNormalizeIsoTimestamp(updated);

      if (!string.IsNullOrEmpty(version)) {
       bool isRolling = ZtIsRollingTag(version) || (!string.IsNullOrEmpty(rawTag) && ZtIsRollingTag(rawTag));
       bool isPrerelease = ZtIsPrereleaseTag(version) || ZtIsPrereleaseTag(rawTag) || ZtIsPrereleaseTag(title);
       bool isSecondary = ZtIsSecondaryTag(rawTag);

       if (!isRolling) {
        var cand = new ZtAtomReleaseInfo {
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

      if (entriesSeen >= ZtMaxAtomEntries) break;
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

 internal static bool IsValidRecentZeroTrustAuthSnapshot(string existingRaw, DateTime utcNow) {
  if (string.IsNullOrWhiteSpace(existingRaw) || !IsLikelyValidJson(existingRaw)) return false;
  try {
   var root = Codec().DeserializeObject(existingRaw) as Dictionary<string, object>;
   if (root == null) return false;
   object itemsObj;
   if (!root.TryGetValue("items", out itemsObj)) return false;
   var list = itemsObj as IList;
   if (list == null || list.Count < 20) return false;
   string upd = ZtGetDictString(root, "updated_at");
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

 static ZtPriorCache ParseExistingZeroTrustAuth(string existingRaw) {
  var prior = new ZtPriorCache {
   Sources = new Dictionary<string, ZtAtomReleaseInfo>(8, StringComparer.OrdinalIgnoreCase),
   Items = new Dictionary<string, ZtPriorItem>(24, StringComparer.OrdinalIgnoreCase)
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
      "headscale_atom", "netbird_atom", "casdoor_atom", "authentik_atom", "infisical_atom"
     };
     for (int i = 0; i < keys.Length; i++) {
      object sVal;
      if (!srcDict.TryGetValue(keys[i], out sVal)) continue;
      var sd = sVal as Dictionary<string, object>;
      if (sd == null) continue;
      string ver = ZtCleanText(ZtGetDictString(sd, "version"), 36);
      string relAt = ZtNormalizeIsoTimestamp(ZtGetDictString(sd, "released_at"));
      string sUrl = ZtSanitizeHttpsUrl(ZtGetDictString(sd, "url"));
      if (!string.IsNullOrEmpty(ver)) {
       prior.Sources[keys[i]] = new ZtAtomReleaseInfo {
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
      string id = ZtCleanText(ZtGetDictString(row, "id"), 48);
      if (string.IsNullOrEmpty(id)) continue;
      prior.Items[id] = new ZtPriorItem {
       LatestVersion = ZtCleanText(ZtGetDictString(row, "latest_version"), 36),
       ReleasedAt = ZtNormalizeIsoTimestamp(ZtGetDictString(row, "released_at"))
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

 static ZtSourceStatus BuildZtSourceStatus(
  string key,
  string labelPrefix,
  string defaultUrl,
  Dictionary<string, ZtAtomReleaseInfo> liveAtoms,
  ZtPriorCache prior) {
  ZtAtomReleaseInfo live = null;
  if (liveAtoms != null) liveAtoms.TryGetValue(key, out live);
  bool ok = live != null && live.Ok && !string.IsNullOrEmpty(live.Version);

  ZtAtomReleaseInfo prev = null;
  if (prior != null && prior.Sources != null) prior.Sources.TryGetValue(key, out prev);

  string ver = ok ? ZtCleanText(live.Version, 36) : (prev != null ? ZtCleanText(prev.Version, 36) : "");
  string relAt = ok ? ZtNormalizeIsoTimestamp(live.ReleasedAt) : (prev != null ? ZtNormalizeIsoTimestamp(prev.ReleasedAt) : "");
  string sUrl = ok ? ZtSanitizeHttpsUrl(live.ReleaseUrl) : (prev != null ? ZtSanitizeHttpsUrl(prev.ReleaseUrl) : "");
  if (string.IsNullOrEmpty(sUrl)) sUrl = defaultUrl;

  string detail = ok
   ? (labelPrefix + " " + ver)
   : (!string.IsNullOrEmpty(ver) ? ("Cached " + ver) : "");

  return new ZtSourceStatus {
   ok = ok,
   detail = ZtCleanText(detail, 48),
   version = ver,
   released_at = relAt,
   count = ok ? 1 : 0,
   url = sUrl
  };
 }

 static bool ZtResolveAtomVersion(
  string sourceKey,
  Dictionary<string, ZtAtomReleaseInfo> liveAtoms,
  ZtPriorCache prior,
  out string version,
  out string releasedAt) {
  version = "";
  releasedAt = "";
  if (string.IsNullOrEmpty(sourceKey)) return false;

  ZtAtomReleaseInfo liveRel = null;
  if (liveAtoms != null) liveAtoms.TryGetValue(sourceKey, out liveRel);
  if (liveRel != null && liveRel.Ok && !string.IsNullOrEmpty(liveRel.Version)) {
   version = ZtCleanText(liveRel.Version, 36);
   releasedAt = ZtNormalizeIsoTimestamp(liveRel.ReleasedAt);
   return true;
  }

  ZtAtomReleaseInfo prevSrc = null;
  if (prior != null && prior.Sources != null && prior.Sources.TryGetValue(sourceKey, out prevSrc) && !string.IsNullOrEmpty(prevSrc.Version)) {
   version = ZtCleanText(prevSrc.Version, 36);
   releasedAt = ZtNormalizeIsoTimestamp(prevSrc.ReleasedAt);
  }
  return false;
 }

 internal static string BuildZeroTrustAuthAltRadarJson(
  Dictionary<string, ZtAtomReleaseInfo> liveAtoms,
  string vpsPricesRaw,
  string cdnStorageRaw,
  string existingCacheRaw,
  decimal usdCny) {
  var prior = ParseExistingZeroTrustAuth(existingCacheRaw);
  decimal safeFx = ClampZeroTrustAuthUsdCny(usdCny);

  var srcHeadscale = BuildZtSourceStatus("headscale_atom", "Headscale", "https://github.com/juanfont/headscale/releases", liveAtoms, prior);
  var srcNetBird = BuildZtSourceStatus("netbird_atom", "NetBird", "https://github.com/netbirdio/netbird/releases", liveAtoms, prior);
  var srcCasdoor = BuildZtSourceStatus("casdoor_atom", "Casdoor", "https://github.com/casdoor/casdoor/releases", liveAtoms, prior);
  var srcAuthentik = BuildZtSourceStatus("authentik_atom", "Authentik", "https://github.com/goauthentik/authentik/releases", liveAtoms, prior);
  var srcInfisical = BuildZtSourceStatus("infisical_atom", "Infisical", "https://github.com/Infisical/infisical/releases", liveAtoms, prior);

  int liveFeedsOk = (srcHeadscale.ok ? 1 : 0)
   + (srcNetBird.ok ? 1 : 0)
   + (srcCasdoor.ok ? 1 : 0)
   + (srcAuthentik.ok ? 1 : 0)
   + (srcInfisical.ok ? 1 : 0);

  // All-source failure guard: preserve valid prior 20-item snapshot within 24h
  if (liveFeedsOk == 0 && IsValidRecentZeroTrustAuthSnapshot(existingCacheRaw, DateTime.UtcNow)) {
   return null;
  }
  if (liveFeedsOk == 0 && !string.IsNullOrWhiteSpace(existingCacheRaw) && prior.Items.Count >= 20) {
   return null;
  }

  var vpsBench = ParseZeroTrustAuthVpsBenchmarks(vpsPricesRaw, safeFx);
  var backupBench = ParseZeroTrustAuthBackupBenchmark(cdnStorageRaw, safeFx);

  var baseCosts = new decimal[ztCatalog.Length];
  decimal assassinPeakCny = 0m;
  string assassinPeakLabel = "";
  decimal bestSelfhostCny = decimal.MaxValue;

  for (int i = 0; i < ztCatalog.Length; i++) {
   var spec = ztCatalog[i];
   decimal cny = ComputeZeroTrustAuthMonthlyCny(
    spec.Pricing,
    ZtBaselineSeats, ZtBaselineMau, ZtBaselineSecrets, ZtBaselineFocus,
    safeFx, vpsBench.Vps2C4GCnyMo, vpsBench.Vps4C8GCnyMo, backupBench.CnyGbMo);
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

  var items = new List<ZtCatalogItem>(ztCatalog.Length);
  int meshCnt = 0;
  int ssoCnt = 0;
  int secretsCnt = 0;
  int selfhostCnt = 0;
  int zeroTaxCnt = 0;
  decimal maxSavedCny = 0m;

  for (int i = 0; i < ztCatalog.Length; i++) {
   var spec = ztCatalog[i];
   string safeUrl = ZtSanitizeHttpsUrl(spec.Url);
   if (string.IsNullOrEmpty(safeUrl)) continue;

   ZtPriorItem priorItem = null;
   prior.Items.TryGetValue(spec.Id, out priorItem);

   string latestVer = "";
   string releasedAt = "";
   bool sourceMatched = false;

   if (!string.IsNullOrEmpty(spec.SourceKey)) {
    string v1, d1;
    bool ok1 = ZtResolveAtomVersion(spec.SourceKey, liveAtoms, prior, out v1, out d1);
    sourceMatched = ok1;
    if (!string.IsNullOrEmpty(v1)) {
     latestVer = v1;
     releasedAt = d1;
    } else if (priorItem != null && !string.IsNullOrEmpty(priorItem.LatestVersion)) {
     latestVer = ZtCleanText(priorItem.LatestVersion, 36);
     releasedAt = ZtNormalizeIsoTimestamp(priorItem.ReleasedAt);
    }
   }

   decimal estCny = baseCosts[i];
   decimal savedCny = ZtRoundClean(assassinPeakCny - estCny, 2);
   if (savedCny < 0m) savedCny = 0m;

   if (string.Equals(spec.Track, ZtTrackMesh, StringComparison.Ordinal)) meshCnt++;
   else if (string.Equals(spec.Track, ZtTrackSso, StringComparison.Ordinal)) ssoCnt++;
   else if (string.Equals(spec.Track, ZtTrackSecrets, StringComparison.Ordinal)) secretsCnt++;

   if (spec.SelfhostCapable) selfhostCnt++;
   if (spec.ZeroSeatMauTax) zeroTaxCnt++;
   if (savedCny > maxSavedCny) maxSavedCny = savedCny;

   items.Add(new ZtCatalogItem {
    id = spec.Id,
    name = spec.Name,
    track = spec.Track,
    billing_model = ZtCleanText(spec.BillingModel, 52),
    license = ZtCleanText(spec.License, 20),
    free_tier = ZtCleanText(spec.FreeTier, 50),
    selfhost_capable = spec.SelfhostCapable,
    zero_seat_mau_tax = spec.ZeroSeatMauTax,
    is_assassin_ref = spec.IsAssassinRef,
    vps_tier = ZtCleanText(spec.VpsTier, 10),
    source_key = ZtCleanText(spec.SourceKey, 24),
    est_cny_baseline = estCny,
    vs_assassin_saved_cny = savedCny,
    pricing_params = spec.Pricing,
    latest_version = latestVer,
    released_at = releasedAt,
    source_matched = sourceMatched,
    quick_cmd = ZtCleanText(spec.QuickCmd, 118),
    pitfall_note = ZtCleanText(spec.PitfallNote, 56),
    url = safeUrl
   });
  }

  string nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  var payload = new ZtRadarPayload {
   updated_at = nowIso,
   fx_usd_cny = safeFx,
   sources = new ZtSources {
    headscale_atom = srcHeadscale,
    netbird_atom = srcNetBird,
    casdoor_atom = srcCasdoor,
    authentik_atom = srcAuthentik,
    infisical_atom = srcInfisical
   },
   benchmarks = new ZtBenchmarks {
    vps_2c4g_monthly_cny = vpsBench.Vps2C4GCnyMo,
    vps_2c4g_label = vpsBench.Vps2C4GLabel,
    vps_4c8g_monthly_cny = vpsBench.Vps4C8GCnyMo,
    vps_4c8g_label = vpsBench.Vps4C8GLabel,
    vps_8c16g_monthly_cny = vpsBench.Vps8C16GCnyMo,
    vps_8c16g_label = vpsBench.Vps8C16GLabel,
    backup_gb_monthly_cny = backupBench.CnyGbMo,
    backup_gb_monthly_usd = backupBench.UsdGbMo,
    backup_storage_label = backupBench.Label,
    baseline_team_seats = ZtBaselineSeats,
    baseline_external_mau = ZtBaselineMau,
    baseline_secrets_count = ZtBaselineSecrets,
    baseline_focus = ZtBaselineFocus,
    assassin_peak_baseline_cny = ZtRoundClean(assassinPeakCny, 2),
    assassin_peak_label = ZtCleanText(assassinPeakLabel, 44),
    best_selfhost_baseline_cny = ZtRoundClean(bestSelfhostCny, 2),
    max_saved_baseline_cny = ZtRoundClean(maxSavedCny, 2),
    basis_note = "基准：50内部席位 · 50k外部MAU · 500密钥(5个企业SAML) · 零信任组网+SSO+密钥全栈，联动实盘NVMe VPS与R2/B2加密冷备"
   },
   summary = new ZtSummary {
    total = items.Count,
    mesh_count = meshCnt,
    sso_count = ssoCnt,
    secrets_count = secretsCnt,
    selfhost_count = selfhostCnt,
    zero_seat_mau_tax_count = zeroTaxCnt,
    live_feeds_ok = liveFeedsOk,
    live_feeds_total = 5,
    max_saved_cny_baseline = ZtRoundClean(maxSavedCny, 2)
   },
   items = items
  };

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  // Progressive trimmer to hard-cap UTF-8 no BOM output <= 26,624 bytes (26 KB)
  if (utf8NoBom.GetByteCount(serialized) > ZtMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = ZtCleanText(payload.items[i].pitfall_note, 40);
    payload.items[i].billing_model = ZtCleanText(payload.items[i].billing_model, 36);
    payload.items[i].free_tier = ZtCleanText(payload.items[i].free_tier, 34);
    payload.items[i].quick_cmd = ZtCleanText(payload.items[i].quick_cmd, 78);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > ZtMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = ZtCleanText(payload.items[i].pitfall_note, 22);
    payload.items[i].billing_model = ZtCleanText(payload.items[i].billing_model, 26);
    payload.items[i].free_tier = ZtCleanText(payload.items[i].free_tier, 22);
    payload.items[i].quick_cmd = ZtCleanText(payload.items[i].quick_cmd, 54);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > ZtMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = "";
    payload.items[i].free_tier = ZtCleanText(payload.items[i].free_tier, 16);
    payload.items[i].quick_cmd = ZtCleanText(payload.items[i].quick_cmd, 40);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > ZtMaxPayloadBytes) {
   return null;
  }

  return serialized;
 }

 static async Task<string> ReadZtBoundedStringAsync(HttpResponseMessage resp, int maxBytes, CancellationToken ct) {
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

 static async Task<string> FetchZtAtomAsync(HttpClient primary, HttpClient fallback, string url) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(ZtSourceTimeoutSeconds))) {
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
        attemptCts.CancelAfter(TimeSpan.FromSeconds(ZtPrimaryAttemptSeconds));
       }
       using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, "application/atom+xml,application/xml,text/xml;q=0.9,*/*;q=0.8", attemptCts.Token)) {
        if (!resp.IsSuccessStatusCode) {
         if (hasFallback) continue;
         return null;
        }
        return await ReadZtBoundedStringAsync(resp, ZtMaxResponseBytes, attemptCts.Token);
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

 static string ReadZtOptionalFile(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   string content = ReadTextReadOnlyShared(path);
   return IsLikelyValidJson(content) ? content : null;
  } catch (Exception) {
   return null;
  }
 }

 internal static async Task<string> BuildZeroTrustAuthAltRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  string vpsRaw = null;
  string cdnRaw = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = ReadZtOptionalFile(Path.Combine(cacheDir, "live-zerotrust-auth-alt.json"));
   vpsRaw = ReadZtOptionalFile(Path.Combine(cacheDir, "live-vps-prices.json"));
   cdnRaw = ReadZtOptionalFile(Path.Combine(cacheDir, "live-cdn-storage.json"));
  }
  decimal usdCny = ReadZeroTrustAuthUsdCny(cacheDir);

  var liveAtoms = new Dictionary<string, ZtAtomReleaseInfo>(8, StringComparer.OrdinalIgnoreCase);
  var atomSync = new object();

  var endpoints = new Tuple<string, string, string>[] {
   Tuple.Create("headscale_atom", ZtHeadscaleAtomUrl, "juanfont/headscale"),
   Tuple.Create("netbird_atom", ZtNetBirdAtomUrl, "netbirdio/netbird"),
   Tuple.Create("casdoor_atom", ZtCasdoorAtomUrl, "casdoor/casdoor"),
   Tuple.Create("authentik_atom", ZtAuthentikAtomUrl, "goauthentik/authentik"),
   Tuple.Create("infisical_atom", ZtInfisicalAtomUrl, "Infisical/infisical")
  };

  using (var gate = new SemaphoreSlim(ZtConcurrency, ZtConcurrency)) {
   var tasks = new List<Task>(endpoints.Length);
   for (int i = 0; i < endpoints.Length; i++) {
    var ep = endpoints[i];
    tasks.Add(RunThrottledAsync(gate, async () => {
     string xmlRaw = await FetchZtAtomAsync(primary, fallback, ep.Item2);
     if (!string.IsNullOrWhiteSpace(xmlRaw)) {
      try {
       var parsed = await Task.Run(() => ParseZeroTrustAuthReleaseAtom(xmlRaw, ep.Item3));
       lock (atomSync) {
        liveAtoms[ep.Item1] = parsed;
       }
      } catch (XmlException) { }
     }
    }));
   }
   await Task.WhenAll(tasks);
  }

  return await Task.Run(() => BuildZeroTrustAuthAltRadarJson(liveAtoms, vpsRaw, cdnRaw, existingRaw, usdCny));
 }

 internal static void SaveZeroTrustAuthAltCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid zerotrust-auth-alt radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > ZtMaxPayloadBytes) {
   throw new InvalidDataException("ZeroTrust/SSO/Secrets Alt cache exceeds 26624 byte limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  Directory.CreateDirectory(cacheDir);
  string livePath = Path.Combine(cacheDir, "live-zerotrust-auth-alt.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncZeroTrustAuthAltRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-zerotrust-auth-alt.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, ZeroTrustAuthAltTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["zerotrust-auth-alt.jsonState"] = "ok";
    data["zerotrust-auth-alt.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
   }
   return;
  }

  try {
   string payload = await BuildZeroTrustAuthAltRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > ZtMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["zerotrust-auth-alt.jsonState"] = "error"; }
    }
    return;
   }
   lock (zeroTrustAuthAltSync) {
    SaveLiveCache("zerotrust-auth-alt.json", payload);
   }
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["zerotrust-auth-alt.jsonState"] = "error"; }
   }
  }
 }
}
