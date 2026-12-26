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
 // AI Helpdesk, Open-Source CRM, Scheduling, eSign & Seat-Tax Alt Radar (57th Engine · V24.5)
 // ============================================================================

 internal static readonly TimeSpan AiHelpdeskCrmTtl = TimeSpan.FromMinutes(360);

 const int HcrMaxPayloadBytes = 26624;
 const int HcrConcurrency = 4;
 const int HcrSourceTimeoutSeconds = 12;
 const int HcrPrimaryAttemptSeconds = 7;
 const int HcrMaxResponseBytes = 4 * 1024 * 1024;
 const int HcrMaxAtomEntries = 8;

 const decimal HcrFallbackUsdCny = 6.6886m;
 const decimal HcrMinUsdCny = 6.0m;
 const decimal HcrMaxUsdCny = 8.5m;

 const decimal HcrFallbackVps2C4GCnyMo = 27.69m;
 const decimal HcrFallbackVps4C8GCnyMo = 52.44m;
 const decimal HcrFallbackVps8C16GCnyMo = 118.19m;
 const decimal HcrFallbackR2UsdGbMo = 0.015m;
 const decimal HcrFallbackB2UsdGbMo = 0.006m;

 // BYOK AI resolution: ~3,000 input tokens + 600 output tokens vs Intercom Fin AI $0.99 / resolution
 const decimal HcrResolutionInputTokensM = 0.003m;
 const decimal HcrResolutionOutputTokensM = 0.0006m;
 const decimal HcrFallbackByokInUsd1M = 0.25m;
 const decimal HcrFallbackByokOutUsd1M = 1.00m;
 const decimal HcrFinAiResolutionUsd = 0.99m;
 const decimal HcrFallbackEmailUsdPer1K = 0.10m;

 // Baseline workload: 15 seats * 3K AI ticket resolutions/mo * 50K CRM contacts * 300 eSign/scheduling envelopes/mo
 const int HcrBaselineSeats = 15;
 const decimal HcrBaselineAiTicketsK = 3m;
 const int HcrBaselineContactsK = 50;
 const int HcrBaselineEnvelopesMo = 300;

 const string HcrTrackHelpdesk = "ai_helpdesk_ticketing";
 const string HcrTrackCrmSchedEsign = "crm_scheduling_esign";
 const string HcrTrackCommercial = "commercial_seat_resolution_assassins";

 const string HcrKindSelfHostHelpdesk = "selfhost_helpdesk";
 const string HcrKindSelfHostCrm = "selfhost_crm";
 const string HcrKindSelfHostSchedEsign = "selfhost_sched_esign";
 const string HcrKindCommercialHelpdesk = "commercial_helpdesk";
 const string HcrKindCommercialCrm = "commercial_crm";
 const string HcrKindCommercialEsign = "commercial_esign";
 const string HcrKindCommercialSched = "commercial_sched";

 const string HcrChatwootAtomUrl = "https://github.com/chatwoot/chatwoot/releases.atom";
 const string HcrTwentyAtomUrl = "https://github.com/twentyhq/twenty/releases.atom";
 const string HcrZammadAtomUrl = "https://github.com/zammad/zammad/releases.atom";
 const string HcrCalcomAtomUrl = "https://github.com/calcom/cal.com/releases.atom";
 const string HcrDocumensoAtomUrl = "https://github.com/documenso/documenso/releases.atom";

 readonly object aiHelpdeskCrmSync = new object();

 static readonly Regex hcrUsdCnyHeadRegex = new Regex(
  @"""(?:usd_cny|fx_usd_cny)""\s*:\s*([0-9]+(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex hcrEmailPer1KRegex = new Regex(
  @"\$([0-9]+(?:\.[0-9]+)?)\s*/\s*1[kK]",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex hcrReleaseTagUrlRegex = new Regex(
  @"/releases/tag/([^?#]+)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex hcrAtomIdTagRegex = new Regex(
  @"Repository/\d+/(.+)$",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex hcrReleasedSuffixRegex = new Regex(
  @"[-_\s](?:released|release)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex hcrRollingTagRegex = new Regex(
  @"^(?:nightly|canary|alpha|beta|rc|preview|dev|pre|snapshot|edge|experimental|insiders|latest|main|master|continuous|stable|unstable)$|(?:^|[-_/@\s(])(?:nightly|canary|latest|snapshot|continuous|edge|experimental|insiders)\)?$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex hcrPrereleaseTagRegex = new Regex(
  @"(?:(?:^|[-._/@])(?:nightly|canary|alpha|beta|rc|preview|dev|pre|snapshot|edge|experimental|insiders)(?:[-._]?\d*)?(?:$|[-._])|\d(?:a|b|rc)\d+$|\d[._-](?:a|b|rc)[._-]?\d+$)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex hcrPureSemverRegex = new Regex(
  @"^(?:(?:release|ver|version)[-_/ ]?)?v?(\d+\.\d+(?:\.\d+){0,2}(?:-[0-9A-Za-z.-]+)?)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex hcrScopedMonorepoRegex = new Regex(
  @"^(?:@[A-Za-z0-9._-]+/)?([A-Za-z][A-Za-z0-9._-]{0,20})(?:/v?|@v?|-v|\s+v?)(\d+\.\d+(?:\.\d+){0,2}(?:-[0-9A-Za-z.-]+)?)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex hcrSemverFallbackRegex = new Regex(
  @"(?:^|[/@_ -]|v)(\d+\.\d+(?:\.\d+){0,2}(?:-[0-9A-Za-z.-]+)?)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex hcrControlCharRegex = new Regex(
  @"[\r\n\t\x00-\x1F\x7F]+",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 public sealed class HcrSourceStatus {
  public bool ok { get; set; }
  public string detail { get; set; }
  public string version { get; set; }
  public string released_at { get; set; }
  public int count { get; set; }
  public string url { get; set; }
 }

 public sealed class HcrSources {
  public HcrSourceStatus chatwoot_atom { get; set; }
  public HcrSourceStatus twenty_atom { get; set; }
  public HcrSourceStatus zammad_atom { get; set; }
  public HcrSourceStatus calcom_atom { get; set; }
  public HcrSourceStatus documenso_atom { get; set; }
 }

 public sealed class HcrBenchmarks {
  public decimal vps_2c4g_monthly_cny { get; set; }
  public string vps_2c4g_label { get; set; }
  public decimal vps_4c8g_monthly_cny { get; set; }
  public string vps_4c8g_label { get; set; }
  public decimal vps_8c16g_monthly_cny { get; set; }
  public string vps_8c16g_label { get; set; }
  public decimal byok_llm_in_usd_1m { get; set; }
  public decimal byok_llm_out_usd_1m { get; set; }
  public decimal byok_resolution_usd { get; set; }
  public decimal byok_resolution_cny { get; set; }
  public string byok_llm_label { get; set; }
  public decimal fin_ai_resolution_usd { get; set; }
  public decimal fin_ai_resolution_cny { get; set; }
  public decimal email_1k_usd { get; set; }
  public decimal email_1k_cny { get; set; }
  public string email_label { get; set; }
  public decimal r2_storage_gb_monthly_cny { get; set; }
  public decimal b2_storage_gb_monthly_cny { get; set; }
  public decimal storage_gb_monthly_cny { get; set; }
  public string storage_label { get; set; }
  public decimal assassin_peak_baseline_cny { get; set; }
  public string assassin_peak_label { get; set; }
  public decimal best_selfhost_baseline_cny { get; set; }
  public decimal max_saved_baseline_cny { get; set; }
 }

 public sealed class HcrBaseline {
  public int seats { get; set; }
  public decimal ai_tickets_k { get; set; }
  public int contacts_k { get; set; }
  public int envelopes_mo { get; set; }
  public int[] seats_options { get; set; }
  public decimal[] ai_tickets_k_options { get; set; }
  public int[] contacts_k_options { get; set; }
  public int[] envelopes_mo_options { get; set; }
  public string basis_note { get; set; }
 }

 public sealed class HcrSummary {
  public int total { get; set; }
  public int helpdesk_count { get; set; }
  public int crm_sched_esign_count { get; set; }
  public int commercial_count { get; set; }
  public int selfhost_count { get; set; }
  public int zero_seat_resolution_tax_count { get; set; }
  public int live_feeds_ok { get; set; }
  public int live_feeds_total { get; set; }
  public decimal max_saved_cny_baseline { get; set; }
 }

 public sealed class HcrPricingParams {
  public string kind { get; set; }
  public string vps_tier { get; set; }
  public bool uses_byok_llm { get; set; }
  public decimal base_usd { get; set; }
  public int included_seats { get; set; }
  public decimal per_extra_seat_usd { get; set; }
  public decimal included_ai_tickets_k { get; set; }
  public decimal per_ai_resolution_usd { get; set; }
  public decimal included_contacts_k { get; set; }
  public decimal per_extra_10k_contacts_usd { get; set; }
  public int included_envelopes_mo { get; set; }
  public decimal per_extra_envelope_usd { get; set; }
  public decimal email_mult { get; set; }
  public decimal storage_gb_per_k_tickets { get; set; }
  public decimal storage_gb_per_k_contacts { get; set; }
  public decimal storage_gb_per_100_env { get; set; }
 }

 public sealed class HcrCatalogItem {
  public string id { get; set; }
  public string name { get; set; }
  public string track { get; set; }
  public string kind { get; set; }
  public bool selfhost_capable { get; set; }
  public bool zero_seat_resolution_tax { get; set; }
  public string latest_version { get; set; }
  public string released_at { get; set; }
  public HcrPricingParams pricing_params { get; set; }
  public string vps_tier { get; set; }
  public decimal est_cny_baseline { get; set; }
  public decimal vs_assassin_saved_cny { get; set; }
  public string quick_cmd { get; set; }
  public string license { get; set; }
  public string url { get; set; }
  public string summary { get; set; }
  public string pitfall_note { get; set; }
 }

 public sealed class HcrRadarPayload {
  public string updated_at { get; set; }
  public decimal usd_cny { get; set; }
  public HcrSources sources { get; set; }
  public HcrBenchmarks benchmarks { get; set; }
  public HcrBaseline baseline { get; set; }
  public HcrSummary summary { get; set; }
  public List<HcrCatalogItem> items { get; set; }
 }

 internal sealed class HcrAtomReleaseInfo {
  public bool Ok;
  public string Version;
  public string ReleasedAt;
  public string ReleaseUrl;
 }

 sealed class HcrPriorItem {
  public string LatestVersion;
  public string ReleasedAt;
 }

 sealed class HcrPriorCache {
  public Dictionary<string, HcrAtomReleaseInfo> Sources;
  public Dictionary<string, HcrPriorItem> Items;
 }

 internal sealed class HcrVpsBench {
  public decimal Vps2C4GCnyMo;
  public string Vps2C4GLabel;
  public decimal Vps4C8GCnyMo;
  public string Vps4C8GLabel;
  public decimal Vps8C16GCnyMo;
  public string Vps8C16GLabel;
 }

 internal sealed class HcrByokLlmBench {
  public decimal InUsd1M;
  public decimal OutUsd1M;
  public decimal ResolutionUsd;
  public decimal ResolutionCny;
  public string Label;
 }

 internal sealed class HcrEmailBench {
  public decimal Email1KUsd;
  public decimal Email1KCny;
  public string Label;
 }

 internal sealed class HcrStorageBench {
  public decimal R2UsdGbMo;
  public decimal B2UsdGbMo;
  public decimal R2CnyGbMo;
  public decimal B2CnyGbMo;
  public decimal BestCnyGbMo;
  public string Label;
 }

 sealed class HcrCatalogSpec {
  public string Id;
  public string Name;
  public string Track;
  public string Kind;
  public string License;
  public bool SelfhostCapable;
  public bool ZeroSeatResolutionTax;
  public string VpsTier;
  public HcrPricingParams Pricing;
  public string SourceKey;
  public string QuickCmd;
  public string Summary;
  public string PitfallNote;
  public string Url;

  public HcrCatalogSpec(
   string id,
   string name,
   string track,
   string kind,
   string license,
   bool selfhostCapable,
   bool zeroSeatResolutionTax,
   string vpsTier,
   HcrPricingParams pricing,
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
   ZeroSeatResolutionTax = zeroSeatResolutionTax;
   VpsTier = vpsTier;
   Pricing = pricing;
   SourceKey = sourceKey;
   QuickCmd = quickCmd;
   Summary = summary;
   PitfallNote = pitfallNote;
   Url = url;
  }
 }

 static HcrPricingParams MakeHcrPricing(
  string kind,
  string vpsTier,
  bool usesByokLlm,
  decimal baseUsd,
  int includedSeats,
  decimal perExtraSeatUsd,
  decimal includedAiTicketsK,
  decimal perAiResolutionUsd,
  decimal includedContactsK,
  decimal perExtra10kContactsUsd,
  int includedEnvelopesMo,
  decimal perExtraEnvelopeUsd,
  decimal emailMult,
  decimal storageGbPerKTickets,
  decimal storageGbPerKContacts,
  decimal storageGbPer100Env) {
  return new HcrPricingParams {
   kind = kind,
   vps_tier = vpsTier,
   uses_byok_llm = usesByokLlm,
   base_usd = HcrRoundClean(baseUsd, 2),
   included_seats = includedSeats,
   per_extra_seat_usd = HcrRoundClean(perExtraSeatUsd, 2),
   included_ai_tickets_k = HcrRoundClean(includedAiTicketsK, 2),
   per_ai_resolution_usd = HcrRoundClean(perAiResolutionUsd, 2),
   included_contacts_k = HcrRoundClean(includedContactsK, 2),
   per_extra_10k_contacts_usd = HcrRoundClean(perExtra10kContactsUsd, 2),
   included_envelopes_mo = includedEnvelopesMo,
   per_extra_envelope_usd = HcrRoundClean(perExtraEnvelopeUsd, 2),
   email_mult = HcrRoundClean(emailMult, 2),
   storage_gb_per_k_tickets = HcrRoundClean(storageGbPerKTickets, 2),
   storage_gb_per_k_contacts = HcrRoundClean(storageGbPerKContacts, 2),
   storage_gb_per_100_env = HcrRoundClean(storageGbPer100Env, 2)
  };
 }

 static readonly HcrCatalogSpec[] hcrCatalog = {
  // ===== 1. ai_helpdesk_ticketing (7 items) =====
  new HcrCatalogSpec(
   "chatwoot-captain-byok",
   "Chatwoot Community + Captain BYOK",
   HcrTrackHelpdesk, HcrKindSelfHostHelpdesk, "MIT",
   true, true, "4c8g",
   MakeHcrPricing(HcrKindSelfHostHelpdesk, "4c8g", true, 0m, 0, 0m, 0m, 0m, 0m, 0m, 0, 0m, 2.5m, 1.8m, 0.08m, 0m),
   "chatwoot_atom",
   "wget https://get.chatwoot.app/linux/install.sh && chmod +x install.sh && ./install.sh --install",
   "全渠道客服收件箱 + 知识库 + Captain AI 客服直连自有 LLM Key，彻底告别席位与 $0.99 结单税",
   "Rails+Sidekiq+PG+Redis 全套建议 4C8G 起步；SAML SSO 与审计日志属企业版授权项",
   "https://github.com/chatwoot/chatwoot"),

  new HcrCatalogSpec(
   "zammad-selfhost",
   "Zammad Self-Host",
   HcrTrackHelpdesk, HcrKindSelfHostHelpdesk, "AGPL-3.0",
   true, true, "4c8g",
   MakeHcrPricing(HcrKindSelfHostHelpdesk, "4c8g", true, 0m, 0, 0m, 0m, 0m, 0m, 0m, 0, 0m, 3.0m, 2.0m, 0.10m, 0m),
   "zammad_atom",
   "git clone https://github.com/zammad/zammad-docker-compose.git && cd zammad-docker-compose && docker compose up -d",
   "德系严谨多渠道工单与 SLA 升级矩阵，自带全文搜索与 Webhook 接入 BYOK AI 自动分单",
   "内置 Elasticsearch 索引较吃内存，建议至少 4C8G 并对历史附件启用对象存储归档",
   "https://github.com/zammad/zammad"),

  new HcrCatalogSpec(
   "freescout-selfhost",
   "FreeScout",
   HcrTrackHelpdesk, HcrKindSelfHostHelpdesk, "AGPL-3.0",
   true, true, "2c4g",
   MakeHcrPricing(HcrKindSelfHostHelpdesk, "2c4g", true, 0m, 0, 0m, 0m, 0m, 0m, 0m, 0, 0m, 2.2m, 1.2m, 0.05m, 0m),
   "",
   "docker run -d --name freescout -p 8080:80 -e DB_HOST=mysql tiredofit/freescout:latest",
   "超轻量共享邮箱与工单系统（Help Scout 平替），2C4G 小鸡稳跑百人团队，插件直连 OpenAI/DeepSeek",
   "核心免费开源但实时聊天、知识库与 AI 助手模块多为一次性买断付费插件（无按席位续费）",
   "https://github.com/freescout-help-desk/freescout"),

  new HcrCatalogSpec(
   "peppermint-chaskiq",
   "Peppermint / Chaskiq",
   HcrTrackHelpdesk, HcrKindSelfHostHelpdesk, "MIT",
   true, true, "2c4g",
   MakeHcrPricing(HcrKindSelfHostHelpdesk, "2c4g", true, 0m, 0, 0m, 0m, 0m, 0m, 0m, 0, 0m, 2.0m, 1.0m, 0.04m, 0m),
   "",
   "docker run -d --name peppermint -p 3000:3000 -e DATABASE_URL=postgres://u:p@db/pep peppermintlabs/peppermint",
   "轻量现代开源工单与实时对话框双方案，零席位限制且支持 Webhook 挂载自有 LLM 自动回复",
   "生态插件与电话呼叫中心集成弱于 Chatwoot/Zammad，更适合中小 SaaS 与内部 IT 支持台",
   "https://github.com/Peppermint-Lab/peppermint"),

  new HcrCatalogSpec(
   "frappe-helpdesk",
   "Frappe Helpdesk",
   HcrTrackHelpdesk, HcrKindSelfHostHelpdesk, "AGPL-3.0",
   true, true, "4c8g",
   MakeHcrPricing(HcrKindSelfHostHelpdesk, "4c8g", true, 0m, 0, 0m, 0m, 0m, 0m, 0m, 0, 0m, 2.4m, 1.5m, 0.08m, 0m),
   "",
   "git clone https://github.com/frappe/helpdesk && cd helpdesk && docker compose -f pwd.yml up -d",
   "现代 Vue 交互 + SLA 规则引擎 + 知识库，与 Frappe CRM/ERPNext 天然共享客户主数据",
   "依赖 Frappe Bench 框架生态，二次定制需熟悉 DocType 与 Python 钩子体系",
   "https://github.com/frappe/helpdesk"),

  new HcrCatalogSpec(
   "onyx-danswer-ai-bot",
   "Onyx / Danswer AI Support Bot",
   HcrTrackHelpdesk, HcrKindSelfHostHelpdesk, "MIT",
   true, true, "4c8g",
   MakeHcrPricing(HcrKindSelfHostHelpdesk, "4c8g", true, 0m, 0, 0m, 0m, 0m, 0m, 0m, 0, 0m, 1.5m, 1.6m, 0.06m, 0m),
   "",
   "git clone https://github.com/onyx-dot-app/onyx && cd onyx/deployment/docker_compose && docker compose up -d",
   "40+ 文档库连接器 + RAG 检索问答机器人，替代 Fin AI 做自助结单，只付自有模型 Token 底价",
   "侧重 AI 知识库问答与自助拦截，复杂人工工单流转与 SLA 排班需搭配 Chatwoot/Zammad",
   "https://github.com/onyx-dot-app/onyx"),

  new HcrCatalogSpec(
   "papercups-tiledesk",
   "Papercups / Tiledesk Open Source",
   HcrTrackHelpdesk, HcrKindSelfHostHelpdesk, "MIT",
   true, true, "2c4g",
   MakeHcrPricing(HcrKindSelfHostHelpdesk, "2c4g", true, 0m, 0, 0m, 0m, 0m, 0m, 0m, 0, 0m, 1.8m, 1.1m, 0.04m, 0m),
   "",
   "git clone https://github.com/Tiledesk/tiledesk-deployment && cd tiledesk-deployment/docker-compose && docker compose up -d",
   "可视化 AI 客服对话编排 + 人工无缝接管，支持自定义 LLM 知识块与多渠道 Web/WhatsApp 嵌入",
   "社区版部分高级分析报表与多租户白标受限；部署前需锁定 Docker Compose 镜像版本",
   "https://github.com/Tiledesk/tiledesk-server"),

  // ===== 2. crm_scheduling_esign (7 items) =====
  new HcrCatalogSpec(
   "twenty-crm-selfhost",
   "Twenty CRM Self-Host",
   HcrTrackCrmSchedEsign, HcrKindSelfHostCrm, "AGPL-3.0",
   true, true, "4c8g",
   MakeHcrPricing(HcrKindSelfHostCrm, "4c8g", false, 0m, 0, 0m, 0m, 0m, 0m, 0m, 0, 0m, 1.2m, 0m, 0.28m, 0m),
   "twenty_atom",
   "curl -sL https://raw.githubusercontent.com/twentyhq/twenty/main/packages/twenty-docker/docker-compose.yml | docker compose -f - up -d",
   "新一代开源现代 CRM（Salesforce/HubSpot 平替），自定义对象+看板+GraphQL API，零席位与联系人阶梯税",
   "版本迭代极快（日更级别），生产升级前务必备份 Postgres 并先在测试库跑通迁移脚本",
   "https://github.com/twentyhq/twenty"),

  new HcrCatalogSpec(
   "calcom-selfhost",
   "Cal.com Self-Host",
   HcrTrackCrmSchedEsign, HcrKindSelfHostSchedEsign, "AGPL-3.0",
   true, true, "2c4g",
   MakeHcrPricing(HcrKindSelfHostSchedEsign, "2c4g", false, 0m, 0, 0m, 0m, 0m, 0m, 0m, 0, 0m, 1.5m, 0m, 0m, 0.12m),
   "calcom_atom",
   "git clone https://github.com/calcom/docker.git && cd docker && docker compose up -d",
   "开源日程预约标杆（Calendly 平替），支持团队轮询分配、路由表单与全量日历双向同步",
   "部分高级组织路由与白标属性涉及商业 EE 许可开关，自建前核对环境变量与 AGPL 边界",
   "https://github.com/calcom/cal.com"),

  new HcrCatalogSpec(
   "documenso-selfhost",
   "Documenso Self-Host",
   HcrTrackCrmSchedEsign, HcrKindSelfHostSchedEsign, "AGPL-3.0",
   true, true, "2c4g",
   MakeHcrPricing(HcrKindSelfHostSchedEsign, "2c4g", false, 0m, 0, 0m, 0m, 0m, 0m, 0m, 0, 0m, 1.8m, 0m, 0m, 0.85m),
   "documenso_atom",
   "docker run -d --name documenso -p 3000:3000 -e NEXT_PRIVATE_DATABASE_URL=postgres://u:p@db/doc documenso/documenso:latest",
   "开源电子签平台（DocuSign 平替），支持多方签署模板、审计追踪与自有证书签名，零信封超额税",
   "须自行配置 P12 签名证书与 SMTP/SES 发信通道；跨国司法合规场景需确认当地电子签法要求",
   "https://github.com/documenso/documenso"),

  new HcrCatalogSpec(
   "docuseal-oss",
   "DocuSeal Open Source",
   HcrTrackCrmSchedEsign, HcrKindSelfHostSchedEsign, "AGPL-3.0",
   true, true, "2c4g",
   MakeHcrPricing(HcrKindSelfHostSchedEsign, "2c4g", false, 0m, 0, 0m, 0m, 0m, 0m, 0m, 0, 0m, 1.6m, 0m, 0m, 0.75m),
   "",
   "docker run -d --name docuseal -p 3000:3000 -v docuseal_data:/data docuseal/docuseal:latest",
   "单容器极简电子签与可填 PDF 表单引擎，内嵌签名组件轻量流畅，无限签署份数与无限成员",
   "批量发送、自定义域名白标与 SMS 验证码签署属 Pro 授权功能，基础签署全量免费开源",
   "https://github.com/docusealco/docuseal"),

  new HcrCatalogSpec(
   "monica-espocrm",
   "Monica / EspoCRM",
   HcrTrackCrmSchedEsign, HcrKindSelfHostCrm, "AGPL-3.0 / GPL-3.0",
   true, true, "2c4g",
   MakeHcrPricing(HcrKindSelfHostCrm, "2c4g", false, 0m, 0, 0m, 0m, 0m, 0m, 0m, 0, 0m, 1.0m, 0m, 0.22m, 0m),
   "",
   "docker run -d --name espocrm -p 8080:80 -e ESPOCRM_DATABASE_HOST=mysql espocrm/espocrm:latest",
   "低内存高稳态开源 CRM 组合（EspoCRM 销售漏斗 + Monica 个人人脉），2C4G 即可扛住数十万客户档案",
   "UI 视觉偏传统企业风；高级报表与 BPM 流程编排扩展需购买 EspoCRM 一次性扩展包",
   "https://github.com/espocrm/espocrm"),

  new HcrCatalogSpec(
   "suitecrm-krayin",
   "SuiteCRM / Krayin CRM",
   HcrTrackCrmSchedEsign, HcrKindSelfHostCrm, "AGPL-3.0 / MIT",
   true, true, "4c8g",
   MakeHcrPricing(HcrKindSelfHostCrm, "4c8g", false, 0m, 0, 0m, 0m, 0m, 0m, 0m, 0, 0m, 1.2m, 0m, 0.26m, 0m),
   "",
   "git clone https://github.com/krayin/laravel-crm && cd laravel-crm && docker compose up -d",
   "成熟企业级线索-商机-报价单全流程开源 CRM，无席位膨胀与联系人封顶，易做本地私有化二开",
   "SuiteCRM 历史包袱较重升级略繁琐；Krayin 轻量现代但原生营销自动化与生态插件相对较少",
   "https://github.com/salesagility/SuiteCRM"),

  new HcrCatalogSpec(
   "erxes-growth-os",
   "Erxes Open Source Growth OS",
   HcrTrackCrmSchedEsign, HcrKindSelfHostCrm, "AGPL-3.0",
   true, true, "4c8g",
   MakeHcrPricing(HcrKindSelfHostCrm, "4c8g", true, 0m, 0, 0m, 0m, 0m, 0m, 0m, 0, 0m, 1.8m, 1.2m, 0.24m, 0m),
   "",
   "git clone https://github.com/erxes/erxes && cd erxes && docker compose up -d",
   "开源增长操作系统（XOS），将 CRM、全渠道客服收件箱、营销自动化与知识库合而为一，零席位抽税",
   "微服务插件架构模块众多，初期资源占用与运维学习曲线高于单一工具，建议 4C8G 起步",
   "https://github.com/erxes/erxes"),

  // ===== 3. commercial_seat_resolution_assassins (6 items) =====
  new HcrCatalogSpec(
   "intercom-pro-fin",
   "Intercom Pro + Fin AI",
   HcrTrackCommercial, HcrKindCommercialHelpdesk, "Commercial SaaS",
   false, false, "saas",
   MakeHcrPricing(HcrKindCommercialHelpdesk, "saas", false, 0m, 0, 85m, 0m, 0.99m, 0m, 0m, 0, 0m, 0m, 0m, 0m, 0m),
   "",
   "Intercom('boot', { app_id: 'APP_ID', email: user.email })",
   "顶级 SaaS 客服体验与 Fin AI 问答标杆，产品内引导与多渠道收件箱一体化开箱即用",
   "典型双刺客：Advanced $85/席位叠加 Fin AI $0.99/次结单税，3K AI 工单即暴涨至近 3 万/月",
   "https://www.intercom.com/pricing"),

  new HcrCatalogSpec(
   "zendesk-suite-pro",
   "Zendesk Suite Professional",
   HcrTrackCommercial, HcrKindCommercialHelpdesk, "Commercial SaaS",
   false, false, "saas",
   MakeHcrPricing(HcrKindCommercialHelpdesk, "saas", false, 0m, 0, 115m, 0.1m, 1.50m, 0m, 0m, 0, 0m, 0m, 0m, 0m, 0m),
   "",
   "curl -u user/token:API_TOKEN https://SUBDOMAIN.zendesk.com/api/v2/tickets.json",
   "企业级全渠道工单、SLA 治理与多品牌帮助中心标杆，生态集成与报表审计极成熟",
   "席位高价 ($115/席位) 叠加自动化 AI 结单按 $1.50/次超额抽税，高工单量月账单直逼 4 万+",
   "https://www.zendesk.com/pricing/"),

  new HcrCatalogSpec(
   "hubspot-service-sales-pro",
   "HubSpot Service & Sales Pro",
   HcrTrackCommercial, HcrKindCommercialCrm, "Commercial SaaS",
   false, false, "saas",
   MakeHcrPricing(HcrKindCommercialCrm, "saas", false, 450m, 5, 90m, 0.5m, 0.25m, 2m, 225m, 0, 0m, 0m, 0m, 0m, 0m),
   "",
   "curl -H 'Authorization: Bearer TOKEN' https://api.hubapi.com/crm/v3/objects/contacts",
   "营销-销售-客服一体化 Growth CRM 标杆，工作流自动化与归因看板易用性行业领先",
   "三重叠加税：基础包+高额强制入职费+$90/加席+每 10K 活跃联系人阶梯跳档，50K 客户即破 2 万/月",
   "https://www.hubspot.com/pricing/crm"),

  new HcrCatalogSpec(
   "salesforce-service-enterprise",
   "Salesforce Service Cloud Enterprise",
   HcrTrackCommercial, HcrKindCommercialHelpdesk, "Commercial SaaS",
   false, false, "saas",
   MakeHcrPricing(HcrKindCommercialHelpdesk, "saas", false, 0m, 0, 165m, 0m, 2.00m, 20m, 120m, 0, 0m, 0m, 0m, 0m, 0m),
   "",
   "sf data query --query 'SELECT Id, Subject, Status FROM Case LIMIT 10'",
   "超大型跨国企业 CRM 与客服中台霸主，复杂权限模型、Apex 扩展与合规背书无人能及",
   "企业级终极账单刺客：$165/席位起叠加 Agentforce $2/对话税与数据存储加购，15 人基准近 6 万/月",
   "https://www.salesforce.com/service/pricing/"),

  new HcrCatalogSpec(
   "docusign-business-pro",
   "DocuSign Business Pro",
   HcrTrackCommercial, HcrKindCommercialEsign, "Commercial SaaS",
   false, false, "saas",
   MakeHcrPricing(HcrKindCommercialEsign, "saas", false, 0m, 0, 40m, 0m, 0m, 0m, 0m, 125, 2.20m, 0m, 0m, 0m, 0m),
   "",
   "curl -X POST https://demo.docusign.net/restapi/v2.1/accounts/ACC_ID/envelopes",
   "全球法务认知度最高的商业电子签平台，跨国合规审计与主流 CRM 原生连接器完善",
   "席位费 ($40/席位) 与信封限额双重收割，高频合同/表单场景触发超额信封费后成本飙升",
   "https://www.docusign.com/products-and-pricing"),

  new HcrCatalogSpec(
   "calendly-teams-routing",
   "Calendly Teams + Routing",
   HcrTrackCommercial, HcrKindCommercialSched, "Commercial SaaS",
   false, false, "saas",
   MakeHcrPricing(HcrKindCommercialSched, "saas", false, 80m, 0, 16m, 0m, 0m, 0m, 0m, 0, 0m, 0m, 0m, 0m, 0m),
   "",
   "curl -H 'Authorization: Bearer TOKEN' https://api.calendly.com/scheduled_events",
   "极简外部销售预约与 Salesforce/HubSpot 路由分发，零部署成本且客户熟悉度最高",
   "按全员席位累计 ($16/席位) 且高级路由/SSO 锁定高阶套餐，团队扩张后不如自建 Cal.com 省钱",
   "https://calendly.com/pricing")
 };

 internal static decimal ClampHcrUsdCny(decimal rawRate) {
  if (rawRate <= 0m) return HcrFallbackUsdCny;
  if (rawRate < HcrMinUsdCny) return HcrMinUsdCny;
  if (rawRate > HcrMaxUsdCny) return HcrMaxUsdCny;
  return HcrRoundClean(rawRate, 4);
 }

 static decimal HcrRoundClean(decimal value, int decimals) {
  decimal rounded = Math.Round(value, decimals, MidpointRounding.AwayFromZero);
  if (rounded == 0m) return 0m;
  string fmt = decimals == 1 ? "0.#"
   : (decimals == 2 ? "0.##"
   : (decimals == 3 ? "0.###"
   : (decimals == 4 ? "0.####"
   : (decimals == 5 ? "0.#####" : "0.######"))));
  decimal clean;
  if (decimal.TryParse(rounded.ToString(fmt, CultureInfo.InvariantCulture), NumberStyles.Number, CultureInfo.InvariantCulture, out clean)) {
   return clean;
  }
  return rounded;
 }

 static string HcrCleanText(string raw, int maxLen) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  string s;
  try {
   s = hcrControlCharRegex.Replace(raw, " ").Trim();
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

 static bool HcrTryParseDecimal(object raw, out decimal value) {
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

 static bool HcrGetDictBool(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return false;
  if (obj is bool) return (bool)obj;
  string s = Convert.ToString(obj, CultureInfo.InvariantCulture);
  return string.Equals(s, "true", StringComparison.OrdinalIgnoreCase) || string.Equals(s, "1", StringComparison.Ordinal);
 }

 static string HcrGetDictString(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return "";
  return Convert.ToString(obj, CultureInfo.InvariantCulture) ?? "";
 }

 internal static string HcrSanitizeHttpsUrl(string rawUrl) {
  if (string.IsNullOrWhiteSpace(rawUrl)) return "";
  Uri parsed;
  if (Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out parsed) && IsSafeHttpsUri(parsed)) {
   return parsed.AbsoluteUri;
  }
  return "";
 }

 static string HcrNormalizeIsoTimestamp(string raw) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  DateTimeOffset dt;
  if (DateTimeOffset.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt)) {
   return dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  }
  return HcrCleanText(raw, 24);
 }

 static bool HcrTryReadUsdCnyFromFxFile(string path, out decimal rate) {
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
    && HcrTryParseDecimal(topObj, out parsed)
    && parsed >= HcrMinUsdCny && parsed <= HcrMaxUsdCny) {
    rate = HcrRoundClean(parsed, 4);
    return true;
   }

   object curObj;
   if (root.TryGetValue("currencies", out curObj)) {
    var list = curObj as IList;
    if (list != null) {
     for (int i = 0; i < list.Count; i++) {
      var cur = list[i] as Dictionary<string, object>;
      if (cur == null) continue;
      if (!string.Equals(HcrGetDictString(cur, "code").Trim(), "USD", StringComparison.OrdinalIgnoreCase)) continue;
      object cnyObj;
      if (cur.TryGetValue("cny_per_unit", out cnyObj) && HcrTryParseDecimal(cnyObj, out parsed)
       && parsed >= HcrMinUsdCny && parsed <= HcrMaxUsdCny) {
       rate = HcrRoundClean(parsed, 4);
       return true;
      }
      object upcObj;
      decimal upc;
      if (cur.TryGetValue("units_per_cny", out upcObj) && HcrTryParseDecimal(upcObj, out upc) && upc > 0.05m) {
       decimal inv = 1m / upc;
       if (inv >= HcrMinUsdCny && inv <= HcrMaxUsdCny) {
        rate = HcrRoundClean(inv, 4);
        return true;
       }
      }
     }
    }
   }
  } catch (Exception) { }
  return false;
 }

 static bool HcrTryReadUsdCnyFromHead(string path, out decimal rate) {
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
    var m = hcrUsdCnyHeadRegex.Match(head);
    decimal parsed;
    if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)
     && parsed >= HcrMinUsdCny && parsed <= HcrMaxUsdCny) {
     rate = HcrRoundClean(parsed, 4);
     return true;
    }
   } catch (RegexMatchTimeoutException) { }
  } catch (Exception) { }
  return false;
 }

 // Cross-read chain: live-fx-payment.json -> live-sms-prices.json -> live-model-radar.json -> 6.6886 fallback
 internal static decimal ReadAiHelpdeskCrmUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return HcrFallbackUsdCny;
  decimal rate;
  if (HcrTryReadUsdCnyFromFxFile(Path.Combine(cacheDir, "live-fx-payment.json"), out rate)) return rate;
  if (HcrTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-sms-prices.json"), out rate)) return rate;
  if (HcrTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-model-radar.json"), out rate)) return rate;
  return HcrFallbackUsdCny;
 }

 // Reads 2C4G / 4C8G / 8C16G NVMe monthly CNY floors from live-vps-prices.json (read-only).
 internal static HcrVpsBench ParseAiHelpdeskCrmVpsBenchmarks(string vpsRaw, decimal usdCny) {
  decimal safeFx = ClampHcrUsdCny(usdCny);
  var result = new HcrVpsBench {
   Vps2C4GCnyMo = HcrFallbackVps2C4GCnyMo,
   Vps2C4GLabel = "2C4G NVMe VPS 基准",
   Vps4C8GCnyMo = HcrFallbackVps4C8GCnyMo,
   Vps4C8GLabel = "4C8G NVMe VPS 基准",
   Vps8C16GCnyMo = HcrFallbackVps8C16GCnyMo,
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
    if (!row.TryGetValue("price_usd_month", out pObj) || !HcrTryParseDecimal(pObj, out priceUsd) || priceUsd <= 0.2m) continue;
    if (!row.TryGetValue("vcpu", out cObj) || !HcrTryParseDecimal(cObj, out vcpu) || vcpu < 2m) continue;
    if (!row.TryGetValue("ram_gb", out rObj) || !HcrTryParseDecimal(rObj, out ramGb) || ramGb < 4m) continue;

    string stType = HcrGetDictString(row, "storage_type").Trim().ToLowerInvariant();
    bool isNvme = string.Equals(stType, "nvme", StringComparison.Ordinal);

    string prov = HcrCleanText(HcrGetDictString(row, "provider"), 20);
    string plan = HcrCleanText(HcrGetDictString(row, "plan"), 24);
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
    result.Vps2C4GCnyMo = HcrRoundClean(best2 * safeFx, 2);
    result.Vps2C4GLabel = HcrCleanText(lbl2, 44);
   }
   if (best4 < decimal.MaxValue) {
    result.Vps4C8GCnyMo = HcrRoundClean(best4 * safeFx, 2);
    result.Vps4C8GLabel = HcrCleanText(lbl4, 44);
   }
   if (best8 < decimal.MaxValue) {
    result.Vps8C16GCnyMo = HcrRoundClean(best8 * safeFx, 2);
    result.Vps8C16GLabel = HcrCleanText(lbl8, 44);
   }
  } catch (Exception) { }

  return result;
 }

 // Reads BYOK LLM cost per AI ticket resolution (~3,000 input + 600 output tokens) from live-model-radar.json.
 internal static HcrByokLlmBench ParseAiHelpdeskCrmByokLlmBenchmark(string modelRadarRaw, decimal usdCny) {
  decimal safeFx = ClampHcrUsdCny(usdCny);
  decimal chosenIn = HcrFallbackByokInUsd1M;
  decimal chosenOut = HcrFallbackByokOutUsd1M;
  string chosenLbl = "DeepSeek / Flash BYOK (3K+600 tok)";

  if (!string.IsNullOrWhiteSpace(modelRadarRaw) && IsLikelyValidJson(modelRadarRaw)) {
   try {
    var root = Codec().DeserializeObject(modelRadarRaw) as Dictionary<string, object>;
    object modelsObj;
    if (root != null && root.TryGetValue("models", out modelsObj)) {
     var list = modelsObj as IList;
     if (list != null && list.Count > 0) {
      int bestRank = int.MaxValue;
      decimal bestPerResUsd = decimal.MaxValue;
      decimal bestIn = 0m;
      decimal bestOut = 0m;
      string bestLabel = "";

      for (int i = 0; i < list.Count; i++) {
       var row = list[i] as Dictionary<string, object>;
       if (row == null) continue;
       if (HcrGetDictBool(row, "is_free")) continue;

       object inObj, outObj;
       decimal inP, outP;
       if (!row.TryGetValue("input_usd_1m", out inObj) || !HcrTryParseDecimal(inObj, out inP) || inP < 0.02m || inP > 0.60m) continue;
       if (!row.TryGetValue("output_usd_1m", out outObj) || !HcrTryParseDecimal(outObj, out outP) || outP < 0.08m || outP > 3.00m) continue;

       string id = HcrGetDictString(row, "id").Trim().ToLowerInvariant();
       string name = HcrCleanText(HcrGetDictString(row, "name"), 36);
       if (string.IsNullOrEmpty(name)) name = HcrCleanText(id, 36);

       int rank = 99;
       if (id.Contains("deepseek") && (id.Contains("chat") || id.Contains("v3"))) rank = 1;
       else if (id.Contains("deepseek") && id.Contains("flash")) rank = 2;
       else if (id.Contains("gemini") && id.Contains("flash")) rank = 3;
       else if (id.Contains("qwen") && id.Contains("flash")) rank = 4;
       else if (id.Contains("gpt") && (id.Contains("mini") || id.Contains("nano"))) rank = 5;
       else if (HcrGetDictBool(row, "tools")) rank = 10;

       decimal perResUsd = (inP * HcrResolutionInputTokensM) + (outP * HcrResolutionOutputTokensM);
       if (rank < bestRank || (rank == bestRank && perResUsd < bestPerResUsd)) {
        bestRank = rank;
        bestPerResUsd = perResUsd;
        bestIn = inP;
        bestOut = outP;
        bestLabel = name;
       }
      }

      if (bestRank < int.MaxValue && bestPerResUsd > 0m) {
       chosenIn = bestIn;
       chosenOut = bestOut;
       chosenLbl = HcrCleanText(bestLabel, 40);
      }
     }
    }
   } catch (Exception) { }
  }

  decimal resUsd = HcrRoundClean((chosenIn * HcrResolutionInputTokensM) + (chosenOut * HcrResolutionOutputTokensM), 5);
  decimal resCny = HcrRoundClean(resUsd * safeFx, 4);
  if (resCny <= 0m) resCny = 0.0001m;
  return new HcrByokLlmBench {
   InUsd1M = HcrRoundClean(chosenIn, 4),
   OutUsd1M = HcrRoundClean(chosenOut, 4),
   ResolutionUsd = resUsd,
   ResolutionCny = resCny,
   Label = chosenLbl
  };
 }

 // Reads outbound transactional email cost per 1K emails from live-indie-saas.json (read-only).
 internal static HcrEmailBench ParseAiHelpdeskCrmEmailBenchmark(string indieSaasRaw, decimal usdCny) {
  decimal safeFx = ClampHcrUsdCny(usdCny);
  decimal bestUsd1K = HcrFallbackEmailUsdPer1K;
  string bestLabel = "Amazon SES 事务发信 ($0.10/1K)";

  if (!string.IsNullOrWhiteSpace(indieSaasRaw) && IsLikelyValidJson(indieSaasRaw)) {
   try {
    var root = Codec().DeserializeObject(indieSaasRaw) as Dictionary<string, object>;
    object itemsObj;
    if (root != null && root.TryGetValue("items", out itemsObj)) {
     var list = itemsObj as IList;
     if (list != null) {
      decimal lowest = decimal.MaxValue;
      string lowestLbl = "";
      for (int i = 0; i < list.Count; i++) {
       var row = list[i] as Dictionary<string, object>;
       if (row == null) continue;
       string cat = HcrGetDictString(row, "category").Trim().ToLowerInvariant();
       if (!string.Equals(cat, "email", StringComparison.Ordinal)) continue;
       string id = HcrGetDictString(row, "id").Trim().ToLowerInvariant();
       if (id.Contains("email-routing")) continue;

       string name = HcrCleanText(HcrGetDictString(row, "name"), 26);
       string quota = HcrGetDictString(row, "free_quota_summary");
       decimal parsedUsd = 0m;
       try {
        var m = hcrEmailPer1KRegex.Match(quota);
        decimal v;
        if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out v) && v >= 0.02m && v <= 5.0m) {
         parsedUsd = v;
        }
       } catch (RegexMatchTimeoutException) { }

       if (parsedUsd <= 0m) {
        object c50Obj;
        decimal c50;
        if (row.TryGetValue("cost_50k_mau_usd", out c50Obj) && HcrTryParseDecimal(c50Obj, out c50) && c50 > 0m) {
         decimal est = c50 / 150m;
         if (est >= 0.02m && est <= 5.0m) parsedUsd = est;
        }
       }

       if (parsedUsd > 0m && parsedUsd < lowest) {
        lowest = parsedUsd;
        lowestLbl = (string.IsNullOrEmpty(name) ? "Amazon SES" : name) + " 事务发信";
       }
      }
      if (lowest < decimal.MaxValue) {
       bestUsd1K = HcrRoundClean(lowest, 4);
       bestLabel = HcrCleanText(lowestLbl, 40);
      }
     }
    }
   } catch (Exception) { }
  }

  return new HcrEmailBench {
   Email1KUsd = HcrRoundClean(bestUsd1K, 4),
   Email1KCny = HcrRoundClean(bestUsd1K * safeFx, 2),
   Label = bestLabel
  };
 }

 static bool HcrTryReadStorageUsd(Dictionary<string, object> row, out decimal usd) {
  usd = 0m;
  object sObj;
  decimal parsed;
  if (row == null || !row.TryGetValue("storage_usd_gb_mo", out sObj) || !HcrTryParseDecimal(sObj, out parsed)) return false;
  if (parsed <= 0.0005m || parsed > 1.0m) return false;
  usd = parsed;
  return true;
 }

 // Reads Cloudflare R2 + Backblaze B2 zero-egress attachment storage USD/GB-mo from live-cdn-storage.json (read-only).
 internal static HcrStorageBench ParseAiHelpdeskCrmStorageBenchmark(string cdnStorageRaw, decimal usdCny) {
  decimal safeFx = ClampHcrUsdCny(usdCny);
  decimal r2Usd = HcrFallbackR2UsdGbMo;
  decimal b2Usd = HcrFallbackB2UsdGbMo;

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
       string id = HcrGetDictString(row, "id").Trim().ToLowerInvariant();
       decimal usd;
       if (string.Equals(id, "cloudflare-r2", StringComparison.Ordinal) && HcrTryReadStorageUsd(row, out usd)) {
        r2Usd = usd;
       } else if (id.StartsWith("backblaze-b2", StringComparison.Ordinal) && HcrTryReadStorageUsd(row, out usd)) {
        b2Usd = usd;
       }
      }
     }
    }
   } catch (Exception) { }
  }

  decimal r2Cny = HcrRoundClean(r2Usd * safeFx, 4);
  decimal b2Cny = HcrRoundClean(b2Usd * safeFx, 4);
  bool b2Cheaper = b2Cny <= r2Cny;
  return new HcrStorageBench {
   R2UsdGbMo = HcrRoundClean(r2Usd, 4),
   B2UsdGbMo = HcrRoundClean(b2Usd, 4),
   R2CnyGbMo = r2Cny,
   B2CnyGbMo = b2Cny,
   BestCnyGbMo = b2Cheaper ? b2Cny : r2Cny,
   Label = b2Cheaper ? "Backblaze B2 零出站附件/合同存储" : "Cloudflare R2 零出站附件/合同存储"
  };
 }

 // 4D monthly CNY cost: seats x monthly AI resolutions (K) x active CRM contacts (K) x scheduling/eSign envelopes/mo.
 internal static decimal ComputeHelpdeskCrmMonthlyCny(
  HcrPricingParams p,
  int seats,
  decimal aiTicketsK,
  int contactsK,
  int envelopesMo,
  decimal fxUsdCny,
  decimal vps2c4gCnyMo,
  decimal vps4c8gCnyMo,
  decimal vps8c16gCnyMo,
  decimal byokResolutionCny,
  decimal email1kCny,
  decimal storageGbCnyMo) {
  if (p == null) return 0m;

  decimal safeFx = ClampHcrUsdCny(fxUsdCny);
  int safeSeats = seats < 1 ? 1 : seats;
  decimal safeAiTicketsK = aiTicketsK < 0m ? 0m : aiTicketsK;
  int safeContactsK = contactsK < 1 ? 1 : contactsK;
  int safeEnvelopes = envelopesMo < 0 ? 0 : envelopesMo;

  decimal safeVps2 = vps2c4gCnyMo > 0m ? vps2c4gCnyMo : HcrFallbackVps2C4GCnyMo;
  decimal safeVps4 = vps4c8gCnyMo > 0m ? vps4c8gCnyMo : HcrFallbackVps4C8GCnyMo;
  decimal safeVps8 = vps8c16gCnyMo > 0m ? vps8c16gCnyMo : HcrFallbackVps8C16GCnyMo;
  decimal safeByokCny = byokResolutionCny > 0m ? byokResolutionCny : HcrRoundClean(((HcrFallbackByokInUsd1M * HcrResolutionInputTokensM) + (HcrFallbackByokOutUsd1M * HcrResolutionOutputTokensM)) * HcrFallbackUsdCny, 4);
  decimal safeEmailCny = email1kCny > 0m ? email1kCny : HcrRoundClean(HcrFallbackEmailUsdPer1K * HcrFallbackUsdCny, 2);
  decimal safeStorageCny = storageGbCnyMo > 0m ? storageGbCnyMo : HcrRoundClean(HcrFallbackB2UsdGbMo * HcrFallbackUsdCny, 4);

  string kind = string.IsNullOrEmpty(p.kind) ? HcrKindCommercialHelpdesk : p.kind;

  if (kind.StartsWith("selfhost", StringComparison.Ordinal)) {
   int baseTier = string.Equals(p.vps_tier, "4c8g", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
   int loadBump;
   if (string.Equals(kind, HcrKindSelfHostHelpdesk, StringComparison.Ordinal)) {
    loadBump = (safeSeats >= 40 ? 1 : 0) + (safeAiTicketsK >= 15m ? 1 : 0);
   } else if (string.Equals(kind, HcrKindSelfHostCrm, StringComparison.Ordinal)) {
    loadBump = (safeContactsK >= 250 ? 1 : 0) + (safeSeats >= 100 ? 1 : 0);
   } else {
    loadBump = (safeEnvelopes >= 1500 ? 1 : 0) + (safeSeats >= 100 ? 1 : 0);
   }
   int idx = baseTier + loadBump;
   if (idx > 2) idx = 2;
   int nodeCount = (baseTier == 1 && safeSeats >= 100 && (safeAiTicketsK >= 15m || safeContactsK >= 250)) ? 2 : 1;
   decimal hostCny = (idx == 0 ? safeVps2 : (idx == 1 ? safeVps4 : safeVps8)) * (decimal)nodeCount;

   decimal byokLlmCny = p.uses_byok_llm ? (safeAiTicketsK * 1000m * safeByokCny) : 0m;

   decimal emailsK;
   if (string.Equals(kind, HcrKindSelfHostHelpdesk, StringComparison.Ordinal)) {
    emailsK = safeAiTicketsK * p.email_mult;
   } else if (string.Equals(kind, HcrKindSelfHostCrm, StringComparison.Ordinal)) {
    emailsK = ((decimal)safeContactsK * 0.2m) * p.email_mult;
   } else {
    emailsK = (((decimal)safeEnvelopes * 3m) / 1000m) * p.email_mult;
   }
   decimal emailCny = emailsK * safeEmailCny;

   decimal storageGb = (safeAiTicketsK * p.storage_gb_per_k_tickets)
    + ((decimal)safeContactsK * p.storage_gb_per_k_contacts)
    + (((decimal)safeEnvelopes / 100m) * p.storage_gb_per_100_env);
   decimal storageCny = storageGb * safeStorageCny;

   return HcrRoundClean(hostCny + byokLlmCny + emailCny + storageCny, 2);
  }

  decimal extraSeats = safeSeats > p.included_seats ? (decimal)(safeSeats - p.included_seats) : 0m;
  decimal extraAiRes = safeAiTicketsK > p.included_ai_tickets_k ? ((safeAiTicketsK - p.included_ai_tickets_k) * 1000m) : 0m;
  decimal extraContacts10k = (decimal)safeContactsK > p.included_contacts_k ? (((decimal)safeContactsK - p.included_contacts_k) / 10m) : 0m;
  decimal extraEnvelopes = safeEnvelopes > p.included_envelopes_mo ? (decimal)(safeEnvelopes - p.included_envelopes_mo) : 0m;

  decimal totalUsd = p.base_usd
   + (extraSeats * p.per_extra_seat_usd)
   + (extraAiRes * p.per_ai_resolution_usd)
   + (extraContacts10k * p.per_extra_10k_contacts_usd)
   + (extraEnvelopes * p.per_extra_envelope_usd);
  if (totalUsd < 0m) totalUsd = 0m;
  return HcrRoundClean(totalUsd * safeFx, 2);
 }

 internal static bool HcrIsRollingTag(string tag) {
  if (string.IsNullOrWhiteSpace(tag)) return true;
  try {
   return hcrRollingTagRegex.IsMatch(tag.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 internal static bool HcrIsPrereleaseTag(string value) {
  if (string.IsNullOrWhiteSpace(value)) return false;
  string cleaned = value.Trim();
  try {
   cleaned = hcrReleasedSuffixRegex.Replace(cleaned, "");
  } catch (RegexMatchTimeoutException) { }
  if (HcrIsRollingTag(cleaned)) return true;
  try {
   return hcrPrereleaseTagRegex.IsMatch(cleaned);
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static string HcrExtractRawTag(string releaseUrl, string entryId) {
  if (!string.IsNullOrEmpty(releaseUrl)) {
   try {
    var m = hcrReleaseTagUrlRegex.Match(releaseUrl);
    if (m.Success) {
     string rawTag = m.Groups[1].Value;
     try { rawTag = Uri.UnescapeDataString(rawTag); } catch (Exception) { }
     return HcrCleanText(rawTag.Trim('/'), 64);
    }
   } catch (RegexMatchTimeoutException) { }
  }
  if (!string.IsNullOrEmpty(entryId)) {
   try {
    var m = hcrAtomIdTagRegex.Match(entryId);
    if (m.Success) {
     string rawTag = m.Groups[1].Value;
     try { rawTag = Uri.UnescapeDataString(rawTag); } catch (Exception) { }
     return HcrCleanText(rawTag.Trim('/'), 64);
    }
   } catch (RegexMatchTimeoutException) { }
  }
  return "";
 }

 // Cleanly normalizes both plain semver tags (v4.21.0, 7.3.1) and scoped monorepo tags (twenty/v2.75.2).
 internal static string HcrNormalizeReleaseTag(string rawTag) {
  string cleaned = HcrCleanText(rawTag, 56);
  if (string.IsNullOrEmpty(cleaned)) return "";
  try {
   cleaned = hcrReleasedSuffixRegex.Replace(cleaned, "");
  } catch (RegexMatchTimeoutException) { }

  try {
   var pure = hcrPureSemverRegex.Match(cleaned);
   if (pure.Success) {
    return "v" + pure.Groups[1].Value;
   }
  } catch (RegexMatchTimeoutException) { }

  try {
   var scoped = hcrScopedMonorepoRegex.Match(cleaned);
   if (scoped.Success) {
    string scope = scoped.Groups[1].Value.Trim().ToLowerInvariant();
    string ver = scoped.Groups[2].Value.Trim();
    if (string.Equals(scope, "v", StringComparison.Ordinal)
     || string.Equals(scope, "release", StringComparison.Ordinal)
     || string.Equals(scope, "ver", StringComparison.Ordinal)
     || string.Equals(scope, "version", StringComparison.Ordinal)) {
     return "v" + ver;
    }
    return HcrCleanText(scope + "/v" + ver, 36);
   }
  } catch (RegexMatchTimeoutException) { }

  try {
   var fb = hcrSemverFallbackRegex.Match(cleaned);
   if (fb.Success) {
    return "v" + fb.Groups[1].Value;
   }
  } catch (RegexMatchTimeoutException) { }

  return HcrCleanText(cleaned, 36);
 }

 static string HcrExtractReleaseVersion(string releaseUrl, string entryId, string entryTitle) {
  string rawTag = HcrExtractRawTag(releaseUrl, entryId);
  if (!string.IsNullOrEmpty(rawTag)) {
   string norm = HcrNormalizeReleaseTag(rawTag);
   if (!string.IsNullOrEmpty(norm)) return norm;
  }
  return HcrNormalizeReleaseTag(entryTitle);
 }

 // Streaming Atom parser: DTD prohibited, resolver null, <content> skipped, prerelease/rolling skipped, scoped monorepo clean, 8-entry early-stop.
 // Throws XmlException on malformed or DTD-bearing input so callers treat the source as failed.
 internal static HcrAtomReleaseInfo ParseAiHelpdeskCrmReleaseAtom(string xmlRaw, string fallbackRepo) {
  var result = new HcrAtomReleaseInfo { Ok = false, Version = "", ReleasedAt = "", ReleaseUrl = "" };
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

      string safeLink = HcrSanitizeHttpsUrl(linkHref);
      if (string.IsNullOrEmpty(safeLink) && !string.IsNullOrEmpty(fallbackRepo)) {
       safeLink = HcrSanitizeHttpsUrl("https://github.com/" + fallbackRepo + "/releases");
      }
      string rawTag = HcrExtractRawTag(safeLink, entryId);
      string version = HcrExtractReleaseVersion(safeLink, entryId, title);
      string normDate = HcrNormalizeIsoTimestamp(updated);

      if (!string.IsNullOrEmpty(version)) {
       bool isRolling = HcrIsRollingTag(version)
        || (!string.IsNullOrEmpty(rawTag) && HcrIsRollingTag(rawTag))
        || (!string.IsNullOrEmpty(title) && HcrIsRollingTag(title));
       bool isPrerelease = HcrIsPrereleaseTag(version)
        || HcrIsPrereleaseTag(rawTag)
        || HcrIsPrereleaseTag(title);
       if (!isRolling && !isPrerelease) {
        return new HcrAtomReleaseInfo {
         Ok = true,
         Version = version,
         ReleasedAt = normDate,
         ReleaseUrl = safeLink
        };
       }
      }

      if (entriesSeen >= HcrMaxAtomEntries) break;
     }
    }
   }
  } catch (XmlException) {
   throw;
  } catch (Exception) { }

  return result;
 }

 internal static bool IsValidRecentAiHelpdeskCrmSnapshot(string existingRaw, DateTime utcNow) {
  if (string.IsNullOrWhiteSpace(existingRaw) || !IsLikelyValidJson(existingRaw)) return false;
  try {
   var root = Codec().DeserializeObject(existingRaw) as Dictionary<string, object>;
   if (root == null) return false;
   object itemsObj;
   if (!root.TryGetValue("items", out itemsObj)) return false;
   var list = itemsObj as IList;
   if (list == null || list.Count < 20) return false;
   string upd = HcrGetDictString(root, "updated_at");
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

 static HcrPriorCache ParseExistingAiHelpdeskCrm(string existingRaw) {
  var prior = new HcrPriorCache {
   Sources = new Dictionary<string, HcrAtomReleaseInfo>(8, StringComparer.OrdinalIgnoreCase),
   Items = new Dictionary<string, HcrPriorItem>(24, StringComparer.OrdinalIgnoreCase)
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
      "chatwoot_atom", "twenty_atom", "zammad_atom", "calcom_atom", "documenso_atom"
     };
     for (int i = 0; i < keys.Length; i++) {
      object sVal;
      if (!srcDict.TryGetValue(keys[i], out sVal)) continue;
      var sd = sVal as Dictionary<string, object>;
      if (sd == null) continue;
      string ver = HcrCleanText(HcrGetDictString(sd, "version"), 36);
      string relAt = HcrNormalizeIsoTimestamp(HcrGetDictString(sd, "released_at"));
      string sUrl = HcrSanitizeHttpsUrl(HcrGetDictString(sd, "url"));
      if (!string.IsNullOrEmpty(ver)) {
       prior.Sources[keys[i]] = new HcrAtomReleaseInfo {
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
      string id = HcrCleanText(HcrGetDictString(row, "id"), 48);
      if (string.IsNullOrEmpty(id)) continue;
      prior.Items[id] = new HcrPriorItem {
       LatestVersion = HcrCleanText(HcrGetDictString(row, "latest_version"), 36),
       ReleasedAt = HcrNormalizeIsoTimestamp(HcrGetDictString(row, "released_at"))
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

 static HcrSourceStatus BuildHcrSourceStatus(
  string key,
  string labelPrefix,
  string defaultUrl,
  Dictionary<string, HcrAtomReleaseInfo> liveAtoms,
  HcrPriorCache prior) {
  HcrAtomReleaseInfo live = null;
  if (liveAtoms != null) liveAtoms.TryGetValue(key, out live);
  bool ok = live != null && live.Ok && !string.IsNullOrEmpty(live.Version);

  HcrAtomReleaseInfo prev = null;
  if (prior != null && prior.Sources != null) prior.Sources.TryGetValue(key, out prev);

  string ver = ok ? HcrCleanText(live.Version, 36) : (prev != null ? HcrCleanText(prev.Version, 36) : "");
  string relAt = ok ? HcrNormalizeIsoTimestamp(live.ReleasedAt) : (prev != null ? HcrNormalizeIsoTimestamp(prev.ReleasedAt) : "");
  string sUrl = ok ? HcrSanitizeHttpsUrl(live.ReleaseUrl) : (prev != null ? HcrSanitizeHttpsUrl(prev.ReleaseUrl) : "");
  if (string.IsNullOrEmpty(sUrl)) sUrl = defaultUrl;

  string detail = ok
   ? (labelPrefix + " " + ver)
   : (!string.IsNullOrEmpty(ver) ? ("Cached " + ver) : "");

  return new HcrSourceStatus {
   ok = ok,
   detail = HcrCleanText(detail, 48),
   version = ver,
   released_at = relAt,
   count = ok ? 1 : 0,
   url = sUrl
  };
 }

 static bool HcrResolveAtomVersion(
  string sourceKey,
  Dictionary<string, HcrAtomReleaseInfo> liveAtoms,
  HcrPriorCache prior,
  out string version,
  out string releasedAt) {
  version = "";
  releasedAt = "";
  if (string.IsNullOrEmpty(sourceKey)) return false;

  HcrAtomReleaseInfo liveRel = null;
  if (liveAtoms != null) liveAtoms.TryGetValue(sourceKey, out liveRel);
  if (liveRel != null && liveRel.Ok && !string.IsNullOrEmpty(liveRel.Version)) {
   version = HcrCleanText(liveRel.Version, 36);
   releasedAt = HcrNormalizeIsoTimestamp(liveRel.ReleasedAt);
   return true;
  }

  HcrAtomReleaseInfo prevSrc = null;
  if (prior != null && prior.Sources != null && prior.Sources.TryGetValue(sourceKey, out prevSrc) && !string.IsNullOrEmpty(prevSrc.Version)) {
   version = HcrCleanText(prevSrc.Version, 36);
   releasedAt = HcrNormalizeIsoTimestamp(prevSrc.ReleasedAt);
  }
  return false;
 }

 internal static string BuildAiHelpdeskCrmRadarJson(
  Dictionary<string, HcrAtomReleaseInfo> liveAtoms,
  string vpsPricesRaw,
  string modelRadarRaw,
  string indieSaasRaw,
  string cdnStorageRaw,
  string existingCacheRaw,
  decimal usdCny) {
  var prior = ParseExistingAiHelpdeskCrm(existingCacheRaw);
  decimal safeFx = ClampHcrUsdCny(usdCny);

  var srcChatwoot = BuildHcrSourceStatus("chatwoot_atom", "Chatwoot", "https://github.com/chatwoot/chatwoot/releases", liveAtoms, prior);
  var srcTwenty = BuildHcrSourceStatus("twenty_atom", "Twenty CRM", "https://github.com/twentyhq/twenty/releases", liveAtoms, prior);
  var srcZammad = BuildHcrSourceStatus("zammad_atom", "Zammad", "https://github.com/zammad/zammad/releases", liveAtoms, prior);
  var srcCalcom = BuildHcrSourceStatus("calcom_atom", "Cal.com", "https://github.com/calcom/cal.com/releases", liveAtoms, prior);
  var srcDocumenso = BuildHcrSourceStatus("documenso_atom", "Documenso", "https://github.com/documenso/documenso/releases", liveAtoms, prior);

  int liveFeedsOk = (srcChatwoot.ok ? 1 : 0)
   + (srcTwenty.ok ? 1 : 0)
   + (srcZammad.ok ? 1 : 0)
   + (srcCalcom.ok ? 1 : 0)
   + (srcDocumenso.ok ? 1 : 0);

  // All-5 source failure guard: return null so caller preserves prior cache untouched
  if (liveFeedsOk == 0) {
   return null;
  }

  var vpsBench = ParseAiHelpdeskCrmVpsBenchmarks(vpsPricesRaw, safeFx);
  var llmBench = ParseAiHelpdeskCrmByokLlmBenchmark(modelRadarRaw, safeFx);
  var emailBench = ParseAiHelpdeskCrmEmailBenchmark(indieSaasRaw, safeFx);
  var storageBench = ParseAiHelpdeskCrmStorageBenchmark(cdnStorageRaw, safeFx);

  var baseCosts = new decimal[hcrCatalog.Length];
  decimal assassinPeakCny = 0m;
  string assassinPeakLabel = "";
  decimal bestSelfhostCny = decimal.MaxValue;

  for (int i = 0; i < hcrCatalog.Length; i++) {
   var spec = hcrCatalog[i];
   decimal cny = ComputeHelpdeskCrmMonthlyCny(
    spec.Pricing,
    HcrBaselineSeats, HcrBaselineAiTicketsK, HcrBaselineContactsK, HcrBaselineEnvelopesMo,
    safeFx,
    vpsBench.Vps2C4GCnyMo, vpsBench.Vps4C8GCnyMo, vpsBench.Vps8C16GCnyMo,
    llmBench.ResolutionCny, emailBench.Email1KCny, storageBench.BestCnyGbMo);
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

  var items = new List<HcrCatalogItem>(hcrCatalog.Length);
  int helpdeskCnt = 0;
  int crmSchedEsignCnt = 0;
  int commercialCnt = 0;
  int selfhostCnt = 0;
  int zeroTaxCnt = 0;
  decimal maxSavedCny = 0m;

  for (int i = 0; i < hcrCatalog.Length; i++) {
   var spec = hcrCatalog[i];
   string safeUrl = HcrSanitizeHttpsUrl(spec.Url);
   if (string.IsNullOrEmpty(safeUrl)) continue;

   HcrPriorItem priorItem = null;
   prior.Items.TryGetValue(spec.Id, out priorItem);

   string latestVer = "";
   string releasedAt = "";

   if (!string.IsNullOrEmpty(spec.SourceKey)) {
    string v1, d1;
    HcrResolveAtomVersion(spec.SourceKey, liveAtoms, prior, out v1, out d1);
    if (!string.IsNullOrEmpty(v1)) {
     latestVer = v1;
     releasedAt = d1;
    } else if (priorItem != null && !string.IsNullOrEmpty(priorItem.LatestVersion)) {
     latestVer = HcrCleanText(priorItem.LatestVersion, 36);
     releasedAt = HcrNormalizeIsoTimestamp(priorItem.ReleasedAt);
    }
   }

   decimal estCny = baseCosts[i];
   decimal savedCny = HcrRoundClean(assassinPeakCny - estCny, 2);
   if (savedCny < 0m) savedCny = 0m;

   if (string.Equals(spec.Track, HcrTrackHelpdesk, StringComparison.Ordinal)) helpdeskCnt++;
   else if (string.Equals(spec.Track, HcrTrackCrmSchedEsign, StringComparison.Ordinal)) crmSchedEsignCnt++;
   else if (string.Equals(spec.Track, HcrTrackCommercial, StringComparison.Ordinal)) commercialCnt++;

   if (spec.SelfhostCapable) selfhostCnt++;
   if (spec.ZeroSeatResolutionTax) zeroTaxCnt++;
   if (savedCny > maxSavedCny) maxSavedCny = savedCny;

   items.Add(new HcrCatalogItem {
    id = spec.Id,
    name = spec.Name,
    track = spec.Track,
    kind = spec.Kind,
    selfhost_capable = spec.SelfhostCapable,
    zero_seat_resolution_tax = spec.ZeroSeatResolutionTax,
    latest_version = latestVer,
    released_at = releasedAt,
    pricing_params = spec.Pricing,
    vps_tier = HcrCleanText(spec.VpsTier, 10),
    est_cny_baseline = estCny,
    vs_assassin_saved_cny = savedCny,
    quick_cmd = HcrCleanText(spec.QuickCmd, 118),
    license = HcrCleanText(spec.License, 26),
    url = safeUrl,
    summary = HcrCleanText(spec.Summary, 60),
    pitfall_note = HcrCleanText(spec.PitfallNote, 60)
   });
  }

  string nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  var payload = new HcrRadarPayload {
   updated_at = nowIso,
   usd_cny = safeFx,
   sources = new HcrSources {
    chatwoot_atom = srcChatwoot,
    twenty_atom = srcTwenty,
    zammad_atom = srcZammad,
    calcom_atom = srcCalcom,
    documenso_atom = srcDocumenso
   },
   benchmarks = new HcrBenchmarks {
    vps_2c4g_monthly_cny = vpsBench.Vps2C4GCnyMo,
    vps_2c4g_label = vpsBench.Vps2C4GLabel,
    vps_4c8g_monthly_cny = vpsBench.Vps4C8GCnyMo,
    vps_4c8g_label = vpsBench.Vps4C8GLabel,
    vps_8c16g_monthly_cny = vpsBench.Vps8C16GCnyMo,
    vps_8c16g_label = vpsBench.Vps8C16GLabel,
    byok_llm_in_usd_1m = llmBench.InUsd1M,
    byok_llm_out_usd_1m = llmBench.OutUsd1M,
    byok_resolution_usd = llmBench.ResolutionUsd,
    byok_resolution_cny = llmBench.ResolutionCny,
    byok_llm_label = llmBench.Label,
    fin_ai_resolution_usd = HcrFinAiResolutionUsd,
    fin_ai_resolution_cny = HcrRoundClean(HcrFinAiResolutionUsd * safeFx, 2),
    email_1k_usd = emailBench.Email1KUsd,
    email_1k_cny = emailBench.Email1KCny,
    email_label = emailBench.Label,
    r2_storage_gb_monthly_cny = storageBench.R2CnyGbMo,
    b2_storage_gb_monthly_cny = storageBench.B2CnyGbMo,
    storage_gb_monthly_cny = storageBench.BestCnyGbMo,
    storage_label = storageBench.Label,
    assassin_peak_baseline_cny = HcrRoundClean(assassinPeakCny, 2),
    assassin_peak_label = HcrCleanText(assassinPeakLabel, 44),
    best_selfhost_baseline_cny = HcrRoundClean(bestSelfhostCny, 2),
    max_saved_baseline_cny = HcrRoundClean(maxSavedCny, 2)
   },
   baseline = new HcrBaseline {
    seats = HcrBaselineSeats,
    ai_tickets_k = HcrBaselineAiTicketsK,
    contacts_k = HcrBaselineContactsK,
    envelopes_mo = HcrBaselineEnvelopesMo,
    seats_options = new int[] { 5, 15, 40, 100 },
    ai_tickets_k_options = new decimal[] { 0.5m, 3m, 15m },
    contacts_k_options = new int[] { 10, 50, 250 },
    envelopes_mo_options = new int[] { 50, 300, 1500 },
    basis_note = "基准：15 席位 / 3K 月 AI 结单 / 50K 客户联系人 / 300 月预约与电子签；自建=NVMe VPS+BYOK模型(3K+600tok)+SES+R2/B2，商业档按席位+结单税公开价估算"
   },
   summary = new HcrSummary {
    total = items.Count,
    helpdesk_count = helpdeskCnt,
    crm_sched_esign_count = crmSchedEsignCnt,
    commercial_count = commercialCnt,
    selfhost_count = selfhostCnt,
    zero_seat_resolution_tax_count = zeroTaxCnt,
    live_feeds_ok = liveFeedsOk,
    live_feeds_total = 5,
    max_saved_cny_baseline = HcrRoundClean(maxSavedCny, 2)
   },
   items = items
  };

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  // Progressive trimmer to hard-cap UTF-8 no BOM output <= 26,624 bytes
  if (utf8NoBom.GetByteCount(serialized) > HcrMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = HcrCleanText(payload.items[i].pitfall_note, 40);
    payload.items[i].summary = HcrCleanText(payload.items[i].summary, 44);
    payload.items[i].quick_cmd = HcrCleanText(payload.items[i].quick_cmd, 78);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > HcrMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = HcrCleanText(payload.items[i].pitfall_note, 24);
    payload.items[i].summary = HcrCleanText(payload.items[i].summary, 28);
    payload.items[i].quick_cmd = HcrCleanText(payload.items[i].quick_cmd, 54);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > HcrMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = "";
    payload.items[i].summary = HcrCleanText(payload.items[i].summary, 16);
    payload.items[i].quick_cmd = HcrCleanText(payload.items[i].quick_cmd, 40);
   }
   payload.baseline.basis_note = "";
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > HcrMaxPayloadBytes) {
   return null;
  }

  return serialized;
 }

 static async Task<string> ReadHcrBoundedStringAsync(HttpResponseMessage resp, int maxBytes, CancellationToken ct) {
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

 static async Task<string> FetchHcrAtomAsync(HttpClient primary, HttpClient fallback, string url) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(HcrSourceTimeoutSeconds))) {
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
        attemptCts.CancelAfter(TimeSpan.FromSeconds(HcrPrimaryAttemptSeconds));
       }
       using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, "application/atom+xml,application/xml,text/xml;q=0.9,*/*;q=0.8", attemptCts.Token)) {
        if (!resp.IsSuccessStatusCode) {
         if (hasFallback) continue;
         return null;
        }
        return await ReadHcrBoundedStringAsync(resp, HcrMaxResponseBytes, attemptCts.Token);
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

 static string ReadHcrOptionalFile(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   string content = ReadTextReadOnlyShared(path);
   return IsLikelyValidJson(content) ? content : null;
  } catch (Exception) {
   return null;
  }
 }

 internal static async Task<string> BuildAiHelpdeskCrmRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  string vpsRaw = null;
  string modelRaw = null;
  string indieRaw = null;
  string cdnRaw = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = ReadHcrOptionalFile(Path.Combine(cacheDir, "live-helpdesk-crm-alt.json"));
   vpsRaw = ReadHcrOptionalFile(Path.Combine(cacheDir, "live-vps-prices.json"));
   modelRaw = ReadHcrOptionalFile(Path.Combine(cacheDir, "live-model-radar.json"));
   indieRaw = ReadHcrOptionalFile(Path.Combine(cacheDir, "live-indie-saas.json"));
   cdnRaw = ReadHcrOptionalFile(Path.Combine(cacheDir, "live-cdn-storage.json"));
  }
  decimal usdCny = ReadAiHelpdeskCrmUsdCny(cacheDir);

  var liveAtoms = new Dictionary<string, HcrAtomReleaseInfo>(8, StringComparer.OrdinalIgnoreCase);
  var atomSync = new object();

  var endpoints = new Tuple<string, string, string>[] {
   Tuple.Create("chatwoot_atom", HcrChatwootAtomUrl, "chatwoot/chatwoot"),
   Tuple.Create("twenty_atom", HcrTwentyAtomUrl, "twentyhq/twenty"),
   Tuple.Create("zammad_atom", HcrZammadAtomUrl, "zammad/zammad"),
   Tuple.Create("calcom_atom", HcrCalcomAtomUrl, "calcom/cal.com"),
   Tuple.Create("documenso_atom", HcrDocumensoAtomUrl, "documenso/documenso")
  };

  using (var gate = new SemaphoreSlim(HcrConcurrency, HcrConcurrency)) {
   var tasks = new List<Task>(endpoints.Length);
   for (int i = 0; i < endpoints.Length; i++) {
    var ep = endpoints[i];
    tasks.Add(RunThrottledAsync(gate, async () => {
     string xmlRaw = await FetchHcrAtomAsync(primary, fallback, ep.Item2);
     if (!string.IsNullOrWhiteSpace(xmlRaw)) {
      try {
       var parsed = await Task.Run(() => ParseAiHelpdeskCrmReleaseAtom(xmlRaw, ep.Item3));
       lock (atomSync) {
        liveAtoms[ep.Item1] = parsed;
       }
      } catch (XmlException) { }
     }
    }));
   }
   await Task.WhenAll(tasks);
  }

  return await Task.Run(() => BuildAiHelpdeskCrmRadarJson(liveAtoms, vpsRaw, modelRaw, indieRaw, cdnRaw, existingRaw, usdCny));
 }

 internal static void SaveAiHelpdeskCrmCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid helpdesk-crm-alt radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > HcrMaxPayloadBytes) {
   throw new InvalidDataException("AI Helpdesk & CRM Seat-Tax Alt cache exceeds 26624 byte limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  Directory.CreateDirectory(cacheDir);
  string livePath = Path.Combine(cacheDir, "live-helpdesk-crm-alt.json");
  WriteAtomicUtf8NoBomWithRetry(livePath, payload);
 }

 internal async Task SyncAiHelpdeskCrmRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-helpdesk-crm-alt.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, AiHelpdeskCrmTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["helpdesk-crm-alt.jsonState"] = "ok";
    data["helpdesk-crm-alt.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
   }
   return;
  }

  try {
   string payload = await BuildAiHelpdeskCrmRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > HcrMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["helpdesk-crm-alt.jsonState"] = "error"; }
    }
    return;
   }
   lock (aiHelpdeskCrmSync) {
    SaveLiveCache("helpdesk-crm-alt.json", payload);
   }
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["helpdesk-crm-alt.jsonState"] = "error"; }
   }
  }
 }
}
