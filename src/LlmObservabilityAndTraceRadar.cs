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
 // LLM Observability, Tracing & AI Gateway Cache Audit Radar (46th Engine)
 // ============================================================================

 internal static readonly TimeSpan LlmObservabilityTtl = TimeSpan.FromMinutes(360);

 const int LoMaxPayloadBytes = 26624;
 const int LoConcurrency = 4;
 const int LoSourceTimeoutSeconds = 12;
 const int LoPrimaryAttemptSeconds = 7;
 const int LoMaxResponseBytes = 4 * 1024 * 1024;
 const int LoMaxAtomEntries = 6;

 const decimal LoFallbackUsdCny = 7.25m;
 const decimal LoMinUsdCny = 6.0m;
 const decimal LoMaxUsdCny = 8.5m;

 const decimal LoFallbackVps2C4GUsdMo = 5.50m;
 const decimal LoFallbackVps4C8GUsdMo = 9.00m;
 const decimal LoFallbackColdS3UsdGbMo = 0.015m;

 // Baseline workload: 500k traces/mo * 15 spans/trace * 5 seats * 30d retention
 const int LoBaselineTraces = 500000;
 const int LoBaselineSpansPerTrace = 15;
 const int LoBaselineSeats = 5;
 const int LoBaselineRetentionDays = 30;

 const string LoTrackOss = "oss_otel_tracing";
 const string LoTrackGateway = "gateway_cache_audit";
 const string LoTrackSaas = "commercial_apm_saas";

 const string LoLangfuseAtomUrl = "https://github.com/langfuse/langfuse/releases.atom";
 const string LoPhoenixAtomUrl = "https://github.com/Arize-ai/phoenix/releases.atom";
 const string LoHeliconeAtomUrl = "https://github.com/Helicone/helicone/releases.atom";
 const string LoOpenLLMetryAtomUrl = "https://github.com/traceloop/openllmetry/releases.atom";
 const string LoSigNozAtomUrl = "https://github.com/SigNoz/signoz/releases.atom";

 readonly object llmObservabilitySync = new object();

 static readonly TimeSpan loRegexTimeout = TimeSpan.FromMilliseconds(500);

 static readonly Regex loUsdCnyHeadRegex = new Regex(
  @"""(?:usd_cny|fx_usd_cny)""\s*:\s*([0-9]+(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  loRegexTimeout);

 static readonly Regex loReleaseTagUrlRegex = new Regex(
  @"/releases/tag/([^?#]+)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  loRegexTimeout);

 static readonly Regex loAtomIdTagRegex = new Regex(
  @"Repository/\d+/(.+)$",
  RegexOptions.Compiled,
  loRegexTimeout);

 static readonly Regex loReleasedSuffixRegex = new Regex(
  @"[-_](?:released|release)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  loRegexTimeout);

 static readonly Regex loRollingTagRegex = new Regex(
  @"^(?:nightly|latest|edge|dev|main|master|continuous|canary|snapshot|alpha|beta|rc|b\d+)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  loRegexTimeout);

 static readonly Regex loPrereleaseTagRegex = new Regex(
  @"(?:-(?:alpha|beta|rc|pre|preview|canary|next|dev|snapshot|nightly|edge)(?:[.\-_]?\d*)?|\.dev\d*$|(?:^|[._-])(?:a|b|rc)\d+$)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  loRegexTimeout);

 static readonly Regex loSemverExtractRegex = new Regex(
  @"(?:^|[/@_ -]|v)(\d+\.\d+(?:\.\d+)?(?:-[0-9A-Za-z.-]+)?)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  loRegexTimeout);

 static readonly Regex loControlCharRegex = new Regex(
  @"[\r\n\t\x00-\x1F\x7F]+",
  RegexOptions.Compiled,
  loRegexTimeout);

 public sealed class LoSourceStatus {
  public bool ok { get; set; }
  public string detail { get; set; }
  public string version { get; set; }
  public string released_at { get; set; }
  public int count { get; set; }
  public string url { get; set; }
 }

 public sealed class LoSources {
  public LoSourceStatus langfuse_atom { get; set; }
  public LoSourceStatus phoenix_atom { get; set; }
  public LoSourceStatus helicone_atom { get; set; }
  public LoSourceStatus openllmetry_atom { get; set; }
  public LoSourceStatus signoz_atom { get; set; }
 }

 public sealed class LoBenchmarks {
  public decimal cheapest_2c4g_vps_cny_mo { get; set; }
  public string cheapest_2c4g_vps_label { get; set; }
  public decimal cheapest_4c8g_vps_cny_mo { get; set; }
  public string cheapest_4c8g_vps_label { get; set; }
  public decimal cold_storage_cny_gb_mo { get; set; }
  public decimal cold_storage_usd_gb_mo { get; set; }
  public string cold_storage_label { get; set; }
  public int baseline_traces { get; set; }
  public int baseline_spans_per_trace { get; set; }
  public int baseline_seats { get; set; }
  public int baseline_retention_days { get; set; }
  public decimal langsmith_baseline_cny { get; set; }
  public string basis_note { get; set; }
 }

 public sealed class LoSummary {
  public int total { get; set; }
  public int oss_count { get; set; }
  public int gateway_count { get; set; }
  public int saas_count { get; set; }
  public int selfhost_count { get; set; }
  public int live_feeds_ok { get; set; }
  public int live_feeds_total { get; set; }
  public decimal max_saved_cny_baseline { get; set; }
 }

 public sealed class LoCatalogItem {
  public string id { get; set; }
  public string name { get; set; }
  public string track { get; set; }
  public string billing_model { get; set; }
  public string license { get; set; }
  public string free_tier { get; set; }
  public bool selfhost_capable { get; set; }
  public decimal base_usd_mo { get; set; }
  public decimal per_seat_usd_mo { get; set; }
  public decimal per_1k_traces_usd { get; set; }
  public decimal ext_retention_per_1k_usd { get; set; }
  public int free_traces_k { get; set; }
  public bool billed_by_span { get; set; }
  public decimal est_cny_baseline { get; set; }
  public decimal vs_saas_saved_cny { get; set; }
  public string vps_tier { get; set; }
  public string latest_version { get; set; }
  public string released_at { get; set; }
  public bool source_matched { get; set; }
  public string quick_cmd { get; set; }
  public string pitfall_note { get; set; }
  public string url { get; set; }
 }

 public sealed class LoRadarPayload {
  public string updated_at { get; set; }
  public decimal fx_usd_cny { get; set; }
  public LoSources sources { get; set; }
  public LoBenchmarks benchmarks { get; set; }
  public LoSummary summary { get; set; }
  public List<LoCatalogItem> items { get; set; }
 }

 internal sealed class LoAtomReleaseInfo {
  public bool Ok;
  public string Version;
  public string ReleasedAt;
  public string ReleaseUrl;
 }

 sealed class LoPriorItem {
  public string LatestVersion;
  public string ReleasedAt;
 }

 sealed class LoPriorCache {
  public Dictionary<string, LoAtomReleaseInfo> Sources;
  public Dictionary<string, LoPriorItem> Items;
 }

 internal sealed class LoVpsBench {
  public decimal Vps2C4GCnyMo;
  public string Vps2C4GLabel;
  public decimal Vps4C8GCnyMo;
  public string Vps4C8GLabel;
 }

 internal sealed class LoColdStorageBench {
  public decimal UsdGbMo;
  public decimal CnyGbMo;
  public string Label;
 }

 sealed class LoCatalogSpec {
  public string Id;
  public string Name;
  public string Track;
  public string BillingModel;
  public string License;
  public string FreeTier;
  public bool SelfhostCapable;
  public decimal BaseUsdMo;
  public decimal PerSeatUsdMo;
  public decimal Per1kTracesUsd;
  public decimal ExtRetentionPer1kUsd;
  public int FreeTracesK;
  public bool BilledBySpan;
  public string VpsTier;
  public string AtomKey;
  public string SecondaryAtomKey;
  public string QuickCmd;
  public string PitfallNote;
  public string Url;

  public LoCatalogSpec(
   string id,
   string name,
   string track,
   string billingModel,
   string license,
   string freeTier,
   bool selfhostCapable,
   decimal baseUsdMo,
   decimal perSeatUsdMo,
   decimal per1kTracesUsd,
   decimal extRetentionPer1kUsd,
   int freeTracesK,
   bool billedBySpan,
   string vpsTier,
   string atomKey,
   string secondaryAtomKey,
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
   BaseUsdMo = baseUsdMo;
   PerSeatUsdMo = perSeatUsdMo;
   Per1kTracesUsd = per1kTracesUsd;
   ExtRetentionPer1kUsd = extRetentionPer1kUsd;
   FreeTracesK = freeTracesK;
   BilledBySpan = billedBySpan;
   VpsTier = vpsTier;
   AtomKey = atomKey;
   SecondaryAtomKey = secondaryAtomKey;
   QuickCmd = quickCmd;
   PitfallNote = pitfallNote;
   Url = url;
  }
 }

 static readonly LoCatalogSpec[] loCatalog = {
  // ===== 1. oss_otel_tracing (7) =====
  new LoCatalogSpec(
   "langfuse-v3-selfhost",
   "Langfuse v3 Self-Host (ClickHouse + R2)",
   LoTrackOss,
   "MIT 开源 $0 · 4C8G VPS 跑 ClickHouse/Worker + S3/R2 归档",
   "MIT",
   "不限席位与 Trace 数量 · 原生 Prompt 版本管理/成本核算/Eval",
   true, 0m, 0m, 0m, 0m, 0, false, "4c8g", "langfuse_atom", "",
   "git clone https://github.com/langfuse/langfuse.git && cd langfuse && docker compose up -d",
   "v3 拆分为 ClickHouse + Postgres + Redis + MinIO/R2；内存至少 4C8G 起步，冷日志直落 R2 省盘",
   "https://github.com/langfuse/langfuse"),

  new LoCatalogSpec(
   "arize-phoenix-oss",
   "Arize Phoenix OSS (OTel Trace + RAG Eval)",
   LoTrackOss,
   "Elastic-2.0 开源 $0 · 轻量单容器 2C4G VPS 自建",
   "Elastic-2.0",
   "零席位限制 · OpenInference 标准自动采集 LangChain/LlamaIndex",
   true, 0m, 0m, 0m, 0m, 0, false, "2c4g", "phoenix_atom", "",
   "docker run -d --name phoenix -p 6006:6006 -p 4317:4317 -v ./px-data:/data arizephoenix/phoenix:latest",
   "单镜像启动最快且自带 Embedding UMAP 与 RAG 评测；生产环境建议切外部 Postgres 防止 SQLite 锁表",
   "https://github.com/Arize-ai/phoenix"),

  new LoCatalogSpec(
   "openllmetry-signoz",
   "OpenLLMetry + SigNoz Self-Host (全栈 OTel)",
   LoTrackOss,
   "Apache-2.0 开源 $0 · 4C8G ClickHouse 统一收拢 APM 与 LLM Trace",
   "Apache-2.0",
   "一套 OTel 管线通吃微服务+大模型 · 零 Span 采集税与席位费",
   true, 0m, 0m, 0m, 0m, 0, false, "4c8g", "openllmetry_atom", "signoz_atom",
   "pip install traceloop-sdk && git clone -b main https://github.com/SigNoz/signoz.git && cd signoz/deploy/docker && docker compose up -d",
   "把 LLM 调用与后端数据库/Redis 链路拼在同一张火焰图里；务必在 SigNoz 后台配置 ClickHouse TTL 防爆盘",
   "https://github.com/SigNoz/signoz"),

  new LoCatalogSpec(
   "openlit-oss",
   "OpenLIT OSS (ClickHouse + GPU/LLM OTel)",
   LoTrackOss,
   "Apache-2.0 开源 $0 · 2C4G VPS 自建 + 一行 SDK 无侵入埋点",
   "Apache-2.0",
   "零席位/零 Span 税 · 同步采集 Token 成本、向量库检索与 GPU 指标",
   true, 0m, 0m, 0m, 0m, 0, false, "2c4g", "", "",
   "pip install openlit && git clone https://github.com/openlit/openlit.git && cd openlit && docker compose up -d",
   "原生兼容 OpenTelemetry 语义约定并支持护栏检测；高并发百万级 Trace 时将 ClickHouse 单独升配至 4C8G",
   "https://github.com/openlit/openlit"),

  new LoCatalogSpec(
   "lunary-oss",
   "Lunary OSS (Postgres 轻量 Prompt/Cost 审计)",
   LoTrackOss,
   "Apache-2.0 开源 $0 · 仅依赖 Postgres 2C4G 极省内存",
   "Apache-2.0",
   "免 ClickHouse 运维负担 · 自带用户级成本归因、模板与 PII 脱敏",
   true, 0m, 0m, 0m, 0m, 0, false, "2c4g", "", "",
   "git clone https://github.com/lunary-ai/lunary.git && cd lunary && docker compose up -d",
   "小团队不愿维护 ClickHouse 时的轻巧替代；Postgres 存海量长 Prompt 需定期建分区表并归档冷数据",
   "https://github.com/lunary-ai/lunary"),

  new LoCatalogSpec(
   "grafana-tempo-otel",
   "Grafana Tempo + OpenTelemetry Collector",
   LoTrackOss,
   "AGPL-3.0/Apache-2.0 开源 $0 · 2C4G + R2/B2 无索引对象存储",
   "AGPL-3.0",
   "Trace 直写廉价零出站 S3 · 90 天冷归档成本近乎地板价",
   true, 0m, 0m, 0m, 0m, 0, false, "2c4g", "", "",
   "docker run -d --name tempo -p 3200:3200 -p 4317:4317 -v ./tempo.yaml:/etc/tempo.yaml grafana/tempo:latest -config.file=/etc/tempo.yaml",
   "对象存储直写模式把 90 天保留成本压到几元钱；缺少开箱即用 Prompt 标注 UI，适合已有 Grafana 体系团队",
   "https://github.com/grafana/tempo"),

  new LoCatalogSpec(
   "langwatch-oss",
   "LangWatch OSS (LLM 质量评测与护栏审计)",
   LoTrackOss,
   "MIT 开源 $0 · 2C4G 自建 Trace + 实时幻觉/越狱护栏",
   "MIT",
   "MIT 开源核心 · 支持 OpenTelemetry 接入、业务指标看板与数据集回流",
   true, 0m, 0m, 0m, 0m, 0, false, "2c4g", "", "",
   "git clone https://github.com/langwatch/langwatch.git && cd langwatch && docker compose up -d",
   "将线上 Trace 异常自动接入评测集与护栏策略；高吞吐写入需为 Elasticsearch/Postgres 预留独立 SSD 卷",
   "https://github.com/langwatch/langwatch"),

  // ===== 2. gateway_cache_audit (4) =====
  new LoCatalogSpec(
   "helicone-oss-free",
   "Helicone OSS / Cloud Free (100k + Semantic Cache)",
   LoTrackGateway,
   "Apache-2.0 自建 $0 (2C4G) · 云端 Free 每月 100k 请求含语义缓存",
   "Apache-2.0",
   "改一行 BaseURL 零侵入接入 · 语义缓存直接削减 20%-45% 重复 Token",
   true, 0m, 0m, 0m, 0m, 100, false, "2c4g", "helicone_atom", "",
   "git clone https://github.com/Helicone/helicone.git && cd helicone/docker && docker compose up -d",
   "代理层即开即用缓存与限流，省下的上游模型 Token 费常远超监控本身；切勿对含用户隐私上下文误开全局缓存",
   "https://github.com/Helicone/helicone"),

  new LoCatalogSpec(
   "portkey-ai-gateway",
   "Portkey AI Gateway OSS (Cache/Fallback/Guardrails)",
   LoTrackGateway,
   "MIT 开源 $0 · 极轻 Node/Rust 2C4G 自建统一路由与重试审计",
   "MIT",
   "毫秒级代理开销 · 内置多厂商自动故障转移、负载均衡与语义缓存",
   true, 0m, 0m, 0m, 0m, 0, false, "2c4g", "", "",
   "npx @portkey-ai/gateway",
   "开源版网关核心极轻可挂在 2C4G VPS；持久化 Trace 看板建议联动 OTel Exporter 转发至 Langfuse/SigNoz",
   "https://github.com/Portkey-AI/gateway"),

  new LoCatalogSpec(
   "litellm-proxy-langfuse",
   "LiteLLM Proxy + Langfuse Callback (预算硬封顶)",
   LoTrackGateway,
   "MIT 开源 $0 · 4C8G 组合统一 Key 预算限额 + 全链路 Trace 审计",
   "MIT",
   "100+ 模型统一 OpenAI 协议 · 虚拟 Key 按项目/用户硬封顶防盗刷",
   true, 0m, 0m, 0m, 0m, 0, false, "4c8g", "", "",
   "pip install \"litellm[proxy]\" && litellm --config config.yaml --port 4000",
   "生产标配防刷组合：LiteLLM 管路由/缓存/预算熔断，异步回调写入自建 Langfuse，注意开 Redis 缓存减延迟",
   "https://github.com/BerriAI/litellm"),

  new LoCatalogSpec(
   "cloudflare-ai-gateway",
   "Cloudflare AI Gateway (Free Analytics/Cache/Limit)",
   LoTrackGateway,
   "永久免费核心层 $0 · 全球边缘缓存/限流/日志分析零服务器运维",
   "Freemium SaaS",
   "核心代理分析、请求缓存与速率限制免费 · 零 VPS 运维负担",
   true, 0m, 0m, 0m, 0m, 0, false, "none", "", "",
   "curl -s https://gateway.ai.cloudflare.com/v1/<ACCOUNT>/<GW>/openai/chat/completions -H \"Authorization: Bearer <KEY>\"",
   "中小团队零成本网关首选，边缘缓存命中直接零上游费；持久日志超出免费保留条数需配 R2 导出归档",
   "https://developers.cloudflare.com/ai-gateway/"),

  // ===== 3. commercial_apm_saas (7) =====
  new LoCatalogSpec(
   "langsmith-plus",
   "LangSmith Plus (商业账单基准 · 扩展保留刺客)",
   LoTrackSaas,
   "$39/席位 + $0.50/1k 基础(14天) + $4.50/1k 扩展保留",
   "Commercial SaaS",
   "Developer 免费含 5k Trace/月；Plus 含 10k 基础 Trace，超 14 天飙 10 倍",
   false, 0m, 39m, 0.50m, 4.50m, 10, false, "saas", "", "",
   "pip install langsmith && export LANGSMITH_TRACING=true LANGSMITH_API_KEY=<KEY>",
   "典型商业对照基准：一旦开启 30-90 天扩展保留，单价从 $0.50 跳至 $5.00/1k Trace，50 万量级账单轻松破万",
   "https://www.langchain.com/pricing"),

  new LoCatalogSpec(
   "langfuse-cloud-pro",
   "Langfuse Cloud Core/Pro (按 Observation 计费)",
   LoTrackSaas,
   "Core $29/月起 + $8/100k Observations (含 100k 免费)",
   "Commercial SaaS",
   "Hobby 免费 50k units/月 · Agent 多步长链 Span 数会线性放大账单",
   false, 29m, 0m, 0.40m, 0.15m, 20, true, "saas", "", "",
   "pip install langfuse && export LANGFUSE_HOST=https://cloud.langfuse.com",
   "云端托管省去 ClickHouse 运维，但按 Observation 计费：40 Span Agent 长链每条 Trace 扣 40 单位，高频务必转自建",
   "https://langfuse.com/pricing"),

  new LoCatalogSpec(
   "helicone-pro",
   "Helicone Pro ($79/月起 + 请求分层)",
   LoTrackSaas,
   "Pro $79/月 + 席位/超额请求阶梯 · 含云端语义缓存",
   "Commercial SaaS",
   "Free 免费 100k req/月；Pro 版适合中低频免运维快速上线审计",
   false, 79m, 20m, 0.10m, 0.10m, 100, false, "saas", "", "",
   "curl -s https://oai.helicone.ai/v1/chat/completions -H \"Helicone-Auth: Bearer <KEY>\"",
   "按请求计数对多步 Agent 比按 Span 温和，但团队扩编与长保留叠加后仍显著贵于 2C4G 自建 Helicone OSS",
   "https://www.helicone.ai/pricing"),

  new LoCatalogSpec(
   "braintrust-pro",
   "Braintrust Pro ($249/月 + 写入流量计费)",
   LoTrackSaas,
   "Pro $249/月固定起步 + 超额数据写入与评测用量阶梯",
   "Commercial SaaS",
   "Free 含 1M Spans/月体验；Pro 专注企业级回归评测与线上日志回放",
   false, 249m, 0m, 0.25m, 0.20m, 100, true, "saas", "", "",
   "pip install braintrust && export BRAINTRUST_API_KEY=<KEY>",
   "评测体验与线上数据集闭环优秀，但 $249 起步月租加上多 Span 长上下文 Prompt 写入体积容易触发超额账单",
   "https://www.braintrust.dev/pricing"),

  new LoCatalogSpec(
   "arize-ax-phoenix-cloud",
   "Arize AX / Phoenix Cloud (托管 Span/Eval SaaS)",
   LoTrackSaas,
   "托管起步 $50/月 + 席位费 + 按 Span/评测吞吐计费",
   "Commercial SaaS",
   "Phoenix Cloud 免费层含有限 Span；企业级漂移监控与 SOC2 合规走 AX",
   false, 50m, 25m, 0.30m, 0.25m, 50, true, "saas", "", "",
   "pip install arize-phoenix-otel && export PHOENIX_CLIENT_HEADERS=\"api_key=<KEY>\"",
   "云版上手快但席位与高 Span 链路成本叠加速度快；核心功能与开源 Phoenix OSS 高度重合，推荐自建省 98%",
   "https://arize.com/pricing/"),

  new LoCatalogSpec(
   "datadog-llm-observability",
   "Datadog LLM Observability (高昂 Per-Span 采集税)",
   LoTrackSaas,
   "APM 底座 + 席位 + 高额 Per-Span 采集与索引保留税",
   "Commercial SaaS",
   "无永久免费层 · 绑定 Datadog APM 主机/Span 账单，长链极易触发刺客",
   false, 150m, 23m, 0.40m, 0.60m, 10, true, "saas", "", "",
   "pip install ddtrace && DD_LLMOBS_ENABLED=1 DD_LLMOBS_ML_APP=my-agent ddtrace-run python app.py",
   "高危 Span 账单刺客：Agent 长链动辄 40 Span/Trace 叠加强制索引与自定义指标税，千万级量级月账单可达数万元",
   "https://www.datadoghq.com/pricing/?product=llm-observability"),

  new LoCatalogSpec(
   "wandb-weave",
   "Weights & Biases Weave (席位 + Trace 写入)",
   LoTrackSaas,
   "Pro $50/席位起 + Trace/GB 写入超额阶梯",
   "Commercial SaaS",
   "个人免费层有限流量；与 W&B 训练实验追踪联动紧密",
   false, 0m, 50m, 0.20m, 0.15m, 50, true, "saas", "", "",
   "pip install weave && python -c \"import weave; weave.init('my-project')\"",
   "模型微调团队已有 W&B 时接入顺滑，但按席位 $50/人起叠加长 Prompt 图片/上下文体积计费，大团队成本偏高",
   "https://wandb.ai/site/pricing/")
 };

 internal static decimal ClampLlmObvUsdCny(decimal rawRate) {
  if (rawRate <= 0m) return LoFallbackUsdCny;
  if (rawRate < LoMinUsdCny) return LoMinUsdCny;
  if (rawRate > LoMaxUsdCny) return LoMaxUsdCny;
  return LoRoundClean(rawRate, 4);
 }

 static decimal LoRoundClean(decimal value, int decimals) {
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

 static string LoCleanText(string raw, int maxLen) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  string s;
  try {
   s = loControlCharRegex.Replace(raw, " ").Trim();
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

 static bool LoTryParseDecimal(object raw, out decimal value) {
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

 static string LoGetDictString(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return "";
  return Convert.ToString(obj, CultureInfo.InvariantCulture) ?? "";
 }

 static bool LoGetDictBool(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return false;
  if (obj is bool) return (bool)obj;
  string s = Convert.ToString(obj, CultureInfo.InvariantCulture);
  return string.Equals(s, "true", StringComparison.OrdinalIgnoreCase);
 }

 internal static string LoSanitizeHttpsUrl(string rawUrl) {
  if (string.IsNullOrWhiteSpace(rawUrl)) return "";
  Uri parsed;
  if (Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out parsed) && IsSafeHttpsUri(parsed)) {
   return parsed.AbsoluteUri;
  }
  return "";
 }

 static string LoNormalizeIsoTimestamp(string raw) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  DateTimeOffset dt;
  if (DateTimeOffset.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt)) {
   return dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  }
  return LoCleanText(raw, 24);
 }

 static bool LoTryReadUsdCnyFromFxFile(string path, out decimal rate) {
  rate = 0m;
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
  try {
   string raw = ReadTextReadOnlyShared(path);
   if (!IsLikelyValidJson(raw)) return false;
   var root = Codec().DeserializeObject(raw) as Dictionary<string, object>;
   if (root == null) return false;

   object topObj;
   decimal parsed;
   if (root.TryGetValue("usd_cny", out topObj) && LoTryParseDecimal(topObj, out parsed)) {
    if (parsed >= LoMinUsdCny && parsed <= LoMaxUsdCny) {
     rate = LoRoundClean(parsed, 4);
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
      if (!string.Equals(LoGetDictString(cur, "code").Trim(), "USD", StringComparison.OrdinalIgnoreCase)) continue;
      object cnyObj;
      if (cur.TryGetValue("cny_per_unit", out cnyObj) && LoTryParseDecimal(cnyObj, out parsed)) {
       if (parsed >= LoMinUsdCny && parsed <= LoMaxUsdCny) {
        rate = LoRoundClean(parsed, 4);
        return true;
       }
      }
      object upcObj;
      decimal upc;
      if (cur.TryGetValue("units_per_cny", out upcObj) && LoTryParseDecimal(upcObj, out upc) && upc > 0.05m) {
       decimal inv = 1m / upc;
       if (inv >= LoMinUsdCny && inv <= LoMaxUsdCny) {
        rate = LoRoundClean(inv, 4);
        return true;
       }
      }
     }
    }
   }
  } catch (Exception) { }
  return false;
 }

 static bool LoTryReadUsdCnyFromHead(string path, out decimal rate) {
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
    var m = loUsdCnyHeadRegex.Match(head);
    decimal parsed;
    if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)) {
     if (parsed >= LoMinUsdCny && parsed <= LoMaxUsdCny) {
      rate = LoRoundClean(parsed, 4);
      return true;
     }
    }
   } catch (RegexMatchTimeoutException) { }
  } catch (Exception) { }
  return false;
 }

 internal static decimal ReadLlmObvUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return LoFallbackUsdCny;
  decimal rate;
  if (LoTryReadUsdCnyFromFxFile(Path.Combine(cacheDir, "live-fx-payment.json"), out rate)) {
   return rate;
  }
  if (LoTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-cdn-storage.json"), out rate)) {
   return rate;
  }
  if (LoTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-model-radar.json"), out rate)) {
   return rate;
  }
  return LoFallbackUsdCny;
 }

 internal static LoVpsBench ParseLlmObvVpsBenchmarks(string vpsRaw, decimal usdCny) {
  decimal safeFx = ClampLlmObvUsdCny(usdCny);
  var result = new LoVpsBench {
   Vps2C4GCnyMo = LoRoundClean(LoFallbackVps2C4GUsdMo * safeFx, 2),
   Vps2C4GLabel = "2C4G 自建 VPS 基准",
   Vps4C8GCnyMo = LoRoundClean(LoFallbackVps4C8GUsdMo * safeFx, 2),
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
    if (!row.TryGetValue("price_usd_month", out pObj) || !LoTryParseDecimal(pObj, out priceUsd) || priceUsd <= 0.2m) continue;
    if (!row.TryGetValue("vcpu", out cObj) || !LoTryParseDecimal(cObj, out vcpu) || vcpu < 2m) continue;
    if (!row.TryGetValue("ram_gb", out rObj) || !LoTryParseDecimal(rObj, out ramGb) || ramGb < 4m) continue;

    string prov = LoCleanText(LoGetDictString(row, "provider"), 24);
    string plan = LoCleanText(LoGetDictString(row, "plan"), 28);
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
    result.Vps2C4GCnyMo = LoRoundClean(best2C4GUsd * safeFx, 2);
    result.Vps2C4GLabel = LoCleanText(best2C4GLabel, 44);
   }
   if (best4C8GUsd < decimal.MaxValue) {
    result.Vps4C8GCnyMo = LoRoundClean(best4C8GUsd * safeFx, 2);
    result.Vps4C8GLabel = LoCleanText(best4C8GLabel, 44);
   }
  } catch (Exception) { }

  return result;
 }

 internal static LoColdStorageBench ParseLlmObvColdStorageBenchmark(string cdnStorageRaw, decimal usdCny) {
  decimal safeFx = ClampLlmObvUsdCny(usdCny);
  var result = new LoColdStorageBench {
   UsdGbMo = LoFallbackColdS3UsdGbMo,
   CnyGbMo = LoRoundClean(LoFallbackColdS3UsdGbMo * safeFx, 4),
   Label = "Cloudflare R2 / B2 零出站冷归档"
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
    if (!LoGetDictBool(row, "zero_egress")) continue;

    decimal storageUsd = 0m;
    decimal minUsd = 0m;
    object sObj, mObj;
    if (!row.TryGetValue("storage_usd_gb_mo", out sObj) || !LoTryParseDecimal(sObj, out storageUsd) || storageUsd <= 0.0005m || storageUsd > 1.0m) {
     continue;
    }
    if (row.TryGetValue("min_monthly_usd", out mObj)) LoTryParseDecimal(mObj, out minUsd);
    if (minUsd > 0m) continue;

    if (storageUsd < bestUsd) {
     bestUsd = storageUsd;
     string name = LoCleanText(LoGetDictString(row, "name"), 36);
     bestLabel = string.IsNullOrEmpty(name) ? LoGetDictString(row, "id") : name;
    }
   }

   if (bestUsd < decimal.MaxValue) {
    result.UsdGbMo = LoRoundClean(bestUsd, 4);
    result.CnyGbMo = LoRoundClean(bestUsd * safeFx, 4);
    result.Label = LoCleanText(bestLabel, 44);
   }
  } catch (Exception) { }

  return result;
 }

 internal static decimal ComputeLlmObvMonthlyCny(
  bool selfhostCapable,
  string vpsTier,
  decimal baseUsdMo,
  decimal perSeatUsdMo,
  decimal per1kTracesUsd,
  decimal extRetentionPer1kUsd,
  int freeTracesK,
  bool billedBySpan,
  int monthlyTraces,
  int spansPerTrace,
  int seats,
  int retentionDays,
  decimal fxUsdCny,
  decimal vps2c4gCnyMo,
  decimal vps4c8gCnyMo,
  decimal coldStorageCnyGbMo) {
  decimal safeFx = ClampLlmObvUsdCny(fxUsdCny);
  int safeTraces = monthlyTraces < 1000 ? 1000 : monthlyTraces;
  int safeSpans = spansPerTrace < 1 ? 1 : spansPerTrace;
  int safeSeats = seats < 1 ? 1 : seats;
  int safeRetention = retentionDays < 1 ? 14 : retentionDays;

  decimal totalSpans = (decimal)safeTraces * (decimal)safeSpans;
  // ~2 KB compressed per span -> GB stored per month
  decimal monthlyArchiveGb = (totalSpans * 2.0m) / 1048576.0m;
  decimal archiveMonths = safeRetention <= 14 ? 0.5m : (safeRetention <= 30 ? 1.0m : ((decimal)safeRetention / 30.0m));
  decimal coldArchiveCny = monthlyArchiveGb * archiveMonths * (coldStorageCnyGbMo > 0m ? coldStorageCnyGbMo : LoRoundClean(LoFallbackColdS3UsdGbMo * safeFx, 4));

  if (selfhostCapable) {
   string tier = string.IsNullOrEmpty(vpsTier) ? "2c4g" : vpsTier.ToLowerInvariant();
   if (string.Equals(tier, "none", StringComparison.Ordinal)) {
    decimal cfArchive = safeRetention > 30 ? coldArchiveCny : 0m;
    return LoRoundClean(cfArchive, 2);
   }
   decimal hostCny;
   if (string.Equals(tier, "4c8g", StringComparison.Ordinal)) {
    int nodes = totalSpans <= 15000000m ? 1 : (totalSpans <= 80000000m ? 2 : 3);
    hostCny = vps4c8gCnyMo * nodes;
   } else {
    if (totalSpans <= 10000000m) hostCny = vps2c4gCnyMo;
    else if (totalSpans <= 50000000m) hostCny = vps4c8gCnyMo;
    else hostCny = vps4c8gCnyMo * 2m;
   }
   return LoRoundClean(hostCny + coldArchiveCny, 2);
  }

  decimal traceK = (decimal)safeTraces / 1000.0m;
  decimal billableK = traceK - (decimal)freeTracesK;
  if (billableK < 0m) billableK = 0m;

  decimal spanMult = billedBySpan ? ((decimal)safeSpans / 5.0m) : 1.0m;
  decimal extFactor = safeRetention <= 14 ? 0m : (safeRetention <= 30 ? 0.50m : 1.00m);

  decimal usdTotal = baseUsdMo
   + (perSeatUsdMo * (decimal)safeSeats)
   + (billableK * spanMult * per1kTracesUsd)
   + (billableK * spanMult * extFactor * extRetentionPer1kUsd);
  if (usdTotal < 0m) usdTotal = 0m;

  return LoRoundClean(usdTotal * safeFx, 2);
 }

 static bool LoIsRollingTag(string tag) {
  if (string.IsNullOrWhiteSpace(tag)) return true;
  try {
   return loRollingTagRegex.IsMatch(tag.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static bool LoIsPrereleaseTag(string value) {
  if (string.IsNullOrWhiteSpace(value)) return false;
  string cleaned = value.Trim();
  try {
   cleaned = loReleasedSuffixRegex.Replace(cleaned, "");
  } catch (RegexMatchTimeoutException) { }
  try {
   return loPrereleaseTagRegex.IsMatch(cleaned);
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static string LoExtractRawTag(string releaseUrl, string entryId) {
  if (!string.IsNullOrEmpty(releaseUrl)) {
   try {
    var m = loReleaseTagUrlRegex.Match(releaseUrl);
    if (m.Success) {
     string rawTag = m.Groups[1].Value;
     try { rawTag = Uri.UnescapeDataString(rawTag); } catch (Exception) { }
     return LoCleanText(rawTag.Trim('/'), 64);
    }
   } catch (RegexMatchTimeoutException) { }
  }
  if (!string.IsNullOrEmpty(entryId)) {
   try {
    var m = loAtomIdTagRegex.Match(entryId);
    if (m.Success) {
     return LoCleanText(m.Groups[1].Value.Trim('/'), 64);
    }
   } catch (RegexMatchTimeoutException) { }
  }
  return "";
 }

 static string LoNormalizeReleaseTag(string rawTag) {
  string cleaned = LoCleanText(rawTag, 48);
  if (string.IsNullOrEmpty(cleaned)) return "";
  try {
   cleaned = loReleasedSuffixRegex.Replace(cleaned, "");
  } catch (RegexMatchTimeoutException) { }
  try {
   var m = loSemverExtractRegex.Match(cleaned);
   if (m.Success) {
    return "v" + m.Groups[1].Value;
   }
  } catch (RegexMatchTimeoutException) { }
  return LoCleanText(cleaned, 36);
 }

 static string LoExtractReleaseVersion(string releaseUrl, string entryId, string entryTitle) {
  string rawTag = LoExtractRawTag(releaseUrl, entryId);
  if (!string.IsNullOrEmpty(rawTag)) {
   string norm = LoNormalizeReleaseTag(rawTag);
   if (!string.IsNullOrEmpty(norm)) return norm;
  }
  return LoNormalizeReleaseTag(entryTitle);
 }

 internal static LoAtomReleaseInfo ParseLlmObvReleaseAtom(string xmlRaw, string fallbackRepo) {
  var result = new LoAtomReleaseInfo { Ok = false, Version = "", ReleasedAt = "", ReleaseUrl = "" };
  if (string.IsNullOrWhiteSpace(xmlRaw)) return result;

  try {
   var settings = new XmlReaderSettings {
    DtdProcessing = DtdProcessing.Prohibit,
    XmlResolver = null,
    MaxCharactersInDocument = 4000000,
    IgnoreComments = true,
    IgnoreWhitespace = true
   };

   LoAtomReleaseInfo firstCandidate = null;
   LoAtomReleaseInfo nonRollingCandidate = null;
   LoAtomReleaseInfo stableCandidate = null;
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

      string safeLink = LoSanitizeHttpsUrl(linkHref);
      if (string.IsNullOrEmpty(safeLink) && !string.IsNullOrEmpty(fallbackRepo)) {
       safeLink = LoSanitizeHttpsUrl("https://github.com/" + fallbackRepo + "/releases");
      }
      string rawTag = LoExtractRawTag(safeLink, entryId);
      string version = LoExtractReleaseVersion(safeLink, entryId, title);
      string normDate = LoNormalizeIsoTimestamp(updated);

      if (!string.IsNullOrEmpty(version)) {
       var cand = new LoAtomReleaseInfo {
        Ok = true,
        Version = version,
        ReleasedAt = normDate,
        ReleaseUrl = safeLink
       };
       if (firstCandidate == null) firstCandidate = cand;

       bool isRolling = LoIsRollingTag(version) || (!string.IsNullOrEmpty(rawTag) && LoIsRollingTag(rawTag));
       bool isPrerelease = LoIsPrereleaseTag(version) || LoIsPrereleaseTag(rawTag) || LoIsPrereleaseTag(title);

       if (!isRolling && nonRollingCandidate == null) {
        nonRollingCandidate = cand;
       }
       if (!isRolling && !isPrerelease) {
        stableCandidate = cand;
        break;
       }
      }

      if (entriesSeen >= LoMaxAtomEntries) break;
     }
    }
   }

   if (stableCandidate != null) return stableCandidate;
   if (nonRollingCandidate != null) return nonRollingCandidate;
   if (firstCandidate != null) return firstCandidate;
  } catch (Exception) { }

  return result;
 }

 static LoPriorCache ParseExistingLlmObvCache(string existingRaw) {
  var prior = new LoPriorCache {
   Sources = new Dictionary<string, LoAtomReleaseInfo>(8, StringComparer.OrdinalIgnoreCase),
   Items = new Dictionary<string, LoPriorItem>(24, StringComparer.OrdinalIgnoreCase)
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
      "langfuse_atom", "phoenix_atom", "helicone_atom", "openllmetry_atom", "signoz_atom"
     };
     for (int i = 0; i < keys.Length; i++) {
      object sVal;
      if (!srcDict.TryGetValue(keys[i], out sVal)) continue;
      var sd = sVal as Dictionary<string, object>;
      if (sd == null) continue;
      string ver = LoCleanText(LoGetDictString(sd, "version"), 36);
      string relAt = LoNormalizeIsoTimestamp(LoGetDictString(sd, "released_at"));
      string sUrl = LoSanitizeHttpsUrl(LoGetDictString(sd, "url"));
      if (!string.IsNullOrEmpty(ver)) {
       prior.Sources[keys[i]] = new LoAtomReleaseInfo {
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
      string id = LoCleanText(LoGetDictString(row, "id"), 48);
      if (string.IsNullOrEmpty(id)) continue;
      prior.Items[id] = new LoPriorItem {
       LatestVersion = LoCleanText(LoGetDictString(row, "latest_version"), 36),
       ReleasedAt = LoNormalizeIsoTimestamp(LoGetDictString(row, "released_at"))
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

 static LoSourceStatus BuildLoSourceStatus(
  string key,
  string labelPrefix,
  string defaultUrl,
  Dictionary<string, LoAtomReleaseInfo> liveAtoms,
  LoPriorCache prior) {
  LoAtomReleaseInfo live = null;
  if (liveAtoms != null) liveAtoms.TryGetValue(key, out live);
  bool ok = live != null && live.Ok && !string.IsNullOrEmpty(live.Version);

  LoAtomReleaseInfo prev = null;
  if (prior != null && prior.Sources != null) prior.Sources.TryGetValue(key, out prev);

  string ver = ok ? LoCleanText(live.Version, 36) : (prev != null ? LoCleanText(prev.Version, 36) : "");
  string relAt = ok ? LoNormalizeIsoTimestamp(live.ReleasedAt) : (prev != null ? LoNormalizeIsoTimestamp(prev.ReleasedAt) : "");
  string sUrl = ok ? LoSanitizeHttpsUrl(live.ReleaseUrl) : (prev != null ? LoSanitizeHttpsUrl(prev.ReleaseUrl) : "");
  if (string.IsNullOrEmpty(sUrl)) sUrl = defaultUrl;

  string detail = ok
   ? (labelPrefix + " " + ver)
   : (!string.IsNullOrEmpty(ver) ? ("Cached " + ver) : "");

  return new LoSourceStatus {
   ok = ok,
   detail = LoCleanText(detail, 48),
   version = ver,
   released_at = relAt,
   count = ok ? 1 : 0,
   url = sUrl
  };
 }

 static bool LoResolveAtomVersion(
  string atomKey,
  Dictionary<string, LoAtomReleaseInfo> liveAtoms,
  LoPriorCache prior,
  out string version,
  out string releasedAt) {
  version = "";
  releasedAt = "";
  if (string.IsNullOrEmpty(atomKey)) return false;

  LoAtomReleaseInfo liveRel = null;
  if (liveAtoms != null) liveAtoms.TryGetValue(atomKey, out liveRel);
  if (liveRel != null && liveRel.Ok && !string.IsNullOrEmpty(liveRel.Version)) {
   version = LoCleanText(liveRel.Version, 36);
   releasedAt = LoNormalizeIsoTimestamp(liveRel.ReleasedAt);
   return true;
  }

  LoAtomReleaseInfo prevSrc = null;
  if (prior != null && prior.Sources != null && prior.Sources.TryGetValue(atomKey, out prevSrc) && !string.IsNullOrEmpty(prevSrc.Version)) {
   version = LoCleanText(prevSrc.Version, 36);
   releasedAt = LoNormalizeIsoTimestamp(prevSrc.ReleasedAt);
  }
  return false;
 }

 internal static string BuildLlmObservabilityRadarJson(
  Dictionary<string, LoAtomReleaseInfo> liveAtoms,
  string vpsPricesRaw,
  string cdnStorageRaw,
  string existingCacheRaw,
  decimal usdCny) {
  var prior = ParseExistingLlmObvCache(existingCacheRaw);
  decimal safeFx = ClampLlmObvUsdCny(usdCny);

  var srcLangfuse = BuildLoSourceStatus("langfuse_atom", "Langfuse", "https://github.com/langfuse/langfuse/releases", liveAtoms, prior);
  var srcPhoenix = BuildLoSourceStatus("phoenix_atom", "Phoenix", "https://github.com/Arize-ai/phoenix/releases", liveAtoms, prior);
  var srcHelicone = BuildLoSourceStatus("helicone_atom", "Helicone", "https://github.com/Helicone/helicone/releases", liveAtoms, prior);
  var srcOpenLLMetry = BuildLoSourceStatus("openllmetry_atom", "OpenLLMetry", "https://github.com/traceloop/openllmetry/releases", liveAtoms, prior);
  var srcSigNoz = BuildLoSourceStatus("signoz_atom", "SigNoz", "https://github.com/SigNoz/signoz/releases", liveAtoms, prior);

  int liveFeedsOk = (srcLangfuse.ok ? 1 : 0)
   + (srcPhoenix.ok ? 1 : 0)
   + (srcHelicone.ok ? 1 : 0)
   + (srcOpenLLMetry.ok ? 1 : 0)
   + (srcSigNoz.ok ? 1 : 0);

  // All-source failure guard: return null to preserve existing cache untouched.
  if (liveFeedsOk == 0) {
   return null;
  }

  var vpsBench = ParseLlmObvVpsBenchmarks(vpsPricesRaw, safeFx);
  var coldBench = ParseLlmObvColdStorageBenchmark(cdnStorageRaw, safeFx);

  // Compute LangSmith Plus baseline at 500k traces * 15 spans * 5 seats * 30d
  decimal langsmithBaselineCny = ComputeLlmObvMonthlyCny(
   false, "saas", 0m, 39m, 0.50m, 4.50m, 10, false,
   LoBaselineTraces, LoBaselineSpansPerTrace, LoBaselineSeats, LoBaselineRetentionDays,
   safeFx, vpsBench.Vps2C4GCnyMo, vpsBench.Vps4C8GCnyMo, coldBench.CnyGbMo);

  var items = new List<LoCatalogItem>(loCatalog.Length);
  int ossCnt = 0;
  int gatewayCnt = 0;
  int saasCnt = 0;
  int selfhostCnt = 0;
  decimal maxSavedCny = 0m;

  for (int i = 0; i < loCatalog.Length; i++) {
   var spec = loCatalog[i];
   string safeUrl = LoSanitizeHttpsUrl(spec.Url);
   if (string.IsNullOrEmpty(safeUrl)) continue;

   LoPriorItem priorItem = null;
   prior.Items.TryGetValue(spec.Id, out priorItem);

   string latestVer = "";
   string releasedAt = "";
   bool sourceMatched = false;

   if (!string.IsNullOrEmpty(spec.AtomKey)) {
    string v1, d1;
    bool ok1 = LoResolveAtomVersion(spec.AtomKey, liveAtoms, prior, out v1, out d1);
    string v2 = "";
    string d2 = "";
    bool ok2 = false;
    if (!string.IsNullOrEmpty(spec.SecondaryAtomKey)) {
     ok2 = LoResolveAtomVersion(spec.SecondaryAtomKey, liveAtoms, prior, out v2, out d2);
    }

    sourceMatched = ok1 || ok2;
    if (!string.IsNullOrEmpty(v1) && !string.IsNullOrEmpty(v2)) {
     latestVer = LoCleanText(v1 + " / " + v2, 36);
     releasedAt = string.Compare(d1, d2, StringComparison.Ordinal) >= 0 ? d1 : d2;
    } else if (!string.IsNullOrEmpty(v1)) {
     latestVer = v1;
     releasedAt = d1;
    } else if (!string.IsNullOrEmpty(v2)) {
     latestVer = v2;
     releasedAt = d2;
    } else if (priorItem != null && !string.IsNullOrEmpty(priorItem.LatestVersion)) {
     latestVer = LoCleanText(priorItem.LatestVersion, 36);
     releasedAt = LoNormalizeIsoTimestamp(priorItem.ReleasedAt);
    }
   }

   decimal estCny = ComputeLlmObvMonthlyCny(
    spec.SelfhostCapable, spec.VpsTier,
    spec.BaseUsdMo, spec.PerSeatUsdMo, spec.Per1kTracesUsd, spec.ExtRetentionPer1kUsd,
    spec.FreeTracesK, spec.BilledBySpan,
    LoBaselineTraces, LoBaselineSpansPerTrace, LoBaselineSeats, LoBaselineRetentionDays,
    safeFx, vpsBench.Vps2C4GCnyMo, vpsBench.Vps4C8GCnyMo, coldBench.CnyGbMo);

   decimal savedCny = string.Equals(spec.Id, "langsmith-plus", StringComparison.Ordinal)
    ? 0m
    : LoRoundClean(langsmithBaselineCny - estCny, 2);
   if (savedCny < 0m) savedCny = 0m;

   if (string.Equals(spec.Track, LoTrackOss, StringComparison.Ordinal)) ossCnt++;
   else if (string.Equals(spec.Track, LoTrackGateway, StringComparison.Ordinal)) gatewayCnt++;
   else if (string.Equals(spec.Track, LoTrackSaas, StringComparison.Ordinal)) saasCnt++;

   if (spec.SelfhostCapable) selfhostCnt++;
   if (savedCny > maxSavedCny) maxSavedCny = savedCny;

   items.Add(new LoCatalogItem {
    id = spec.Id,
    name = spec.Name,
    track = spec.Track,
    billing_model = LoCleanText(spec.BillingModel, 64),
    license = LoCleanText(spec.License, 24),
    free_tier = LoCleanText(spec.FreeTier, 64),
    selfhost_capable = spec.SelfhostCapable,
    base_usd_mo = LoRoundClean(spec.BaseUsdMo, 2),
    per_seat_usd_mo = LoRoundClean(spec.PerSeatUsdMo, 2),
    per_1k_traces_usd = LoRoundClean(spec.Per1kTracesUsd, 4),
    ext_retention_per_1k_usd = LoRoundClean(spec.ExtRetentionPer1kUsd, 4),
    free_traces_k = spec.FreeTracesK,
    billed_by_span = spec.BilledBySpan,
    est_cny_baseline = estCny,
    vs_saas_saved_cny = savedCny,
    vps_tier = LoCleanText(spec.VpsTier, 12),
    latest_version = latestVer,
    released_at = releasedAt,
    source_matched = sourceMatched,
    quick_cmd = LoCleanText(spec.QuickCmd, 140),
    pitfall_note = LoCleanText(spec.PitfallNote, 74),
    url = safeUrl
   });
  }

  string nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  var payload = new LoRadarPayload {
   updated_at = nowIso,
   fx_usd_cny = safeFx,
   sources = new LoSources {
    langfuse_atom = srcLangfuse,
    phoenix_atom = srcPhoenix,
    helicone_atom = srcHelicone,
    openllmetry_atom = srcOpenLLMetry,
    signoz_atom = srcSigNoz
   },
   benchmarks = new LoBenchmarks {
    cheapest_2c4g_vps_cny_mo = vpsBench.Vps2C4GCnyMo,
    cheapest_2c4g_vps_label = vpsBench.Vps2C4GLabel,
    cheapest_4c8g_vps_cny_mo = vpsBench.Vps4C8GCnyMo,
    cheapest_4c8g_vps_label = vpsBench.Vps4C8GLabel,
    cold_storage_cny_gb_mo = coldBench.CnyGbMo,
    cold_storage_usd_gb_mo = coldBench.UsdGbMo,
    cold_storage_label = coldBench.Label,
    baseline_traces = LoBaselineTraces,
    baseline_spans_per_trace = LoBaselineSpansPerTrace,
    baseline_seats = LoBaselineSeats,
    baseline_retention_days = LoBaselineRetentionDays,
    langsmith_baseline_cny = langsmithBaselineCny,
    basis_note = "基准口径：50万 Trace/月 × 15 Span/Trace × 5 席位 × 30天保留，联动实盘 2C4G/4C8G VPS 月费与零出站 R2/B2 冷归档价"
   },
   summary = new LoSummary {
    total = items.Count,
    oss_count = ossCnt,
    gateway_count = gatewayCnt,
    saas_count = saasCnt,
    selfhost_count = selfhostCnt,
    live_feeds_ok = liveFeedsOk,
    live_feeds_total = 5,
    max_saved_cny_baseline = LoRoundClean(maxSavedCny, 2)
   },
   items = items
  };

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  // Progressive trimmer to hard-cap UTF-8 no BOM output <= 26,624 bytes
  if (utf8NoBom.GetByteCount(serialized) > LoMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = LoCleanText(payload.items[i].pitfall_note, 48);
    payload.items[i].billing_model = LoCleanText(payload.items[i].billing_model, 44);
    payload.items[i].free_tier = LoCleanText(payload.items[i].free_tier, 44);
    payload.items[i].quick_cmd = LoCleanText(payload.items[i].quick_cmd, 96);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > LoMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = LoCleanText(payload.items[i].pitfall_note, 26);
    payload.items[i].billing_model = LoCleanText(payload.items[i].billing_model, 32);
    payload.items[i].free_tier = LoCleanText(payload.items[i].free_tier, 32);
    payload.items[i].quick_cmd = LoCleanText(payload.items[i].quick_cmd, 64);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > LoMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = "";
    payload.items[i].free_tier = LoCleanText(payload.items[i].free_tier, 24);
    payload.items[i].quick_cmd = LoCleanText(payload.items[i].quick_cmd, 48);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > LoMaxPayloadBytes) {
   return null;
  }

  return serialized;
 }

 static async Task<string> ReadLlmObvBoundedStringAsync(HttpResponseMessage resp, int maxBytes, CancellationToken ct) {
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

 static async Task<string> FetchLlmObvAtomAsync(HttpClient primary, HttpClient fallback, string url) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(LoSourceTimeoutSeconds))) {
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
        attemptCts.CancelAfter(TimeSpan.FromSeconds(LoPrimaryAttemptSeconds));
       }
       using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, "application/atom+xml,application/xml,text/xml;q=0.9,*/*;q=0.8", attemptCts.Token)) {
        if (!resp.IsSuccessStatusCode) {
         if (hasFallback) continue;
         return null;
        }
        return await ReadLlmObvBoundedStringAsync(resp, LoMaxResponseBytes, attemptCts.Token);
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

 static string ReadLlmObvOptionalFile(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   string content = ReadTextReadOnlyShared(path);
   return IsLikelyValidJson(content) ? content : null;
  } catch (Exception) {
   return null;
  }
 }

 internal static async Task<string> BuildLlmObservabilityRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  string vpsRaw = null;
  string cdnRaw = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = ReadLlmObvOptionalFile(Path.Combine(cacheDir, "live-llm-observability.json"));
   vpsRaw = ReadLlmObvOptionalFile(Path.Combine(cacheDir, "live-vps-prices.json"));
   cdnRaw = ReadLlmObvOptionalFile(Path.Combine(cacheDir, "live-cdn-storage.json"));
  }
  decimal usdCny = ReadLlmObvUsdCny(cacheDir);

  var liveAtoms = new Dictionary<string, LoAtomReleaseInfo>(8, StringComparer.OrdinalIgnoreCase);
  var atomSync = new object();

  var endpoints = new Tuple<string, string, string>[] {
   Tuple.Create("langfuse_atom", LoLangfuseAtomUrl, "langfuse/langfuse"),
   Tuple.Create("phoenix_atom", LoPhoenixAtomUrl, "Arize-ai/phoenix"),
   Tuple.Create("helicone_atom", LoHeliconeAtomUrl, "Helicone/helicone"),
   Tuple.Create("openllmetry_atom", LoOpenLLMetryAtomUrl, "traceloop/openllmetry"),
   Tuple.Create("signoz_atom", LoSigNozAtomUrl, "SigNoz/signoz")
  };

  using (var gate = new SemaphoreSlim(LoConcurrency, LoConcurrency)) {
   var tasks = new List<Task>(endpoints.Length);
   for (int i = 0; i < endpoints.Length; i++) {
    var ep = endpoints[i];
    tasks.Add(RunThrottledAsync(gate, async () => {
     string xmlRaw = await FetchLlmObvAtomAsync(primary, fallback, ep.Item2);
     if (!string.IsNullOrWhiteSpace(xmlRaw)) {
      var parsed = await Task.Run(() => ParseLlmObvReleaseAtom(xmlRaw, ep.Item3));
      lock (atomSync) {
       liveAtoms[ep.Item1] = parsed;
      }
     }
    }));
   }
   await Task.WhenAll(tasks);
  }

  return await Task.Run(() => BuildLlmObservabilityRadarJson(liveAtoms, vpsRaw, cdnRaw, existingRaw, usdCny));
 }

 internal static void SaveLlmObservabilityCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid llm-observability radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > LoMaxPayloadBytes) {
   throw new InvalidDataException("LLM Observability radar cache exceeds 26624 byte limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  Directory.CreateDirectory(cacheDir);
  string livePath = Path.Combine(cacheDir, "live-llm-observability.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncLlmObservabilityRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-llm-observability.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, LlmObservabilityTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["llm-observability.jsonState"] = "ok";
    data["llm-observability.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
   }
   return;
  }

  try {
   string payload = await BuildLlmObservabilityRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > LoMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["llm-observability.jsonState"] = "error"; }
    }
    return;
   }
   lock (llmObservabilitySync) {
    SaveLiveCache("llm-observability.json", payload);
   }
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["llm-observability.jsonState"] = "error"; }
   }
  }
 }
}
