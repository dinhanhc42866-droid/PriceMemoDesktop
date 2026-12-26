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
 // Multi-Agent Orchestration & Durable Workflow Token Tax Radar (48th Engine)
 // ============================================================================

 internal static readonly TimeSpan AgentWorkflowsTtl = TimeSpan.FromMinutes(360);

 const int AwMaxPayloadBytes = 26624;
 const int AwConcurrency = 4;
 const int AwSourceTimeoutSeconds = 12;
 const int AwPrimaryAttemptSeconds = 7;
 const int AwMaxResponseBytes = 4 * 1024 * 1024;
 const int AwMaxAtomEntries = 6;

 const decimal AwFallbackUsdCny = 7.25m;
 const decimal AwMinUsdCny = 6.0m;
 const decimal AwMaxUsdCny = 8.5m;

 const decimal AwFallbackVps2C4GUsdMo = 4.50m;
 const decimal AwFallbackVps4C8GUsdMo = 8.50m;

 const decimal AwFallbackFlagshipInUsd1M = 3.00m;
 const decimal AwFallbackFlagshipOutUsd1M = 15.00m;
 const decimal AwFallbackEcoInUsd1M = 0.06m;
 const decimal AwFallbackEcoOutUsd1M = 0.18m;
 const decimal AwFallbackPromptCacheFactor = 0.10m;

 // Baseline workload: 10,000 runs/day * 12 steps/run * pruned+cached * eco model
 const int AwBaselineRunsPerDay = 10000;
 const int AwBaselineStepsPerRun = 12;

 const string AwTrackCode = "code_agent_orchestration";
 const string AwTrackDurable = "durable_workflow_engine";
 const string AwTrackVisual = "visual_agent_platform";

 const string AwModeSelfHostVps = "selfhost_vps";
 const string AwModeActions = "actions";
 const string AwModePerStep = "per_step";
 const string AwModePerRun = "per_run";
 const string AwModeCredits = "credits";

 const string AwLangGraphAtomUrl = "https://github.com/langchain-ai/langgraph/releases.atom";
 const string AwTemporalAtomUrl = "https://github.com/temporalio/temporal/releases.atom";
 const string AwPydanticAiAtomUrl = "https://github.com/pydantic/pydantic-ai/releases.atom";
 const string AwSemanticKernelAtomUrl = "https://github.com/microsoft/semantic-kernel/releases.atom";
 const string AwTriggerDevAtomUrl = "https://github.com/triggerdotdev/trigger.dev/releases.atom";

 readonly object agentWorkflowsSync = new object();

 static readonly TimeSpan awRegexTimeout = TimeSpan.FromMilliseconds(500);

 static readonly Regex awUsdCnyHeadRegex = new Regex(
  @"""(?:usd_cny|fx_usd_cny)""\s*:\s*([0-9]+(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  awRegexTimeout);

 static readonly Regex awReleaseTagUrlRegex = new Regex(
  @"/releases/tag/([^?#]+)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  awRegexTimeout);

 static readonly Regex awAtomIdTagRegex = new Regex(
  @"Repository/\d+/(.+)$",
  RegexOptions.Compiled,
  awRegexTimeout);

 static readonly Regex awReleasedSuffixRegex = new Regex(
  @"[-_\s](?:released|release)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  awRegexTimeout);

 static readonly Regex awRollingTagRegex = new Regex(
  @"^(?:nightly|latest|edge|dev|main|master|continuous|canary|snapshot|alpha|beta|rc|bleeding|b\d+)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  awRegexTimeout);

 static readonly Regex awPrereleaseTagRegex = new Regex(
  @"(?:-(?:alpha|beta|rc|pre|preview|canary|next|dev|snapshot|nightly|edge|bleeding)(?:[.\-_]?\d*)?|\.dev\d*$|(?:^|[._-])(?:a|b|rc)\d+$|-\d+\.\d+$)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  awRegexTimeout);

 static readonly Regex awSemverExtractRegex = new Regex(
  @"(?:^|[/@_ -]|v)(\d+\.\d+(?:\.\d+)?(?:-[0-9A-Za-z.-]+)?)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  awRegexTimeout);

 static readonly Regex awSdkPrefixSemverRegex = new Regex(
  @"^((?:dotnet|python|java)-)(\d+\.\d+(?:\.\d+)?)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  awRegexTimeout);

 static readonly Regex awControlCharRegex = new Regex(
  @"[\r\n\t\x00-\x1F\x7F]+",
  RegexOptions.Compiled,
  awRegexTimeout);

 public sealed class AwSourceStatus {
  public bool ok { get; set; }
  public string detail { get; set; }
  public string version { get; set; }
  public string released_at { get; set; }
  public int count { get; set; }
  public string url { get; set; }
 }

 public sealed class AwSources {
  public AwSourceStatus langgraph_atom { get; set; }
  public AwSourceStatus temporal_atom { get; set; }
  public AwSourceStatus pydantic_ai_atom { get; set; }
  public AwSourceStatus semantic_kernel_atom { get; set; }
  public AwSourceStatus trigger_dev_atom { get; set; }
 }

 public sealed class AwBenchmarks {
  public decimal vps_2c4g_cny_mo { get; set; }
  public string vps_2c4g_label { get; set; }
  public decimal vps_4c8g_cny_mo { get; set; }
  public string vps_4c8g_label { get; set; }
  public decimal flagship_in_usd_1m { get; set; }
  public decimal flagship_out_usd_1m { get; set; }
  public string flagship_label { get; set; }
  public decimal eco_in_usd_1m { get; set; }
  public decimal eco_out_usd_1m { get; set; }
  public string eco_label { get; set; }
  public decimal prompt_cache_hit_factor { get; set; }
  public int baseline_runs_per_day { get; set; }
  public int baseline_steps_per_run { get; set; }
  public decimal baseline_unpruned_cny_mo { get; set; }
  public decimal baseline_pruned_cached_cny_mo { get; set; }
  public decimal baseline_flagship_unpruned_cny_mo { get; set; }
  public decimal baseline_flagship_pruned_cny_mo { get; set; }
  public decimal temporal_cloud_platform_cny_mo { get; set; }
  public decimal temporal_cloud_baseline_cny_mo { get; set; }
  public string basis_note { get; set; }
 }

 public sealed class AwSummary {
  public int total { get; set; }
  public int code_count { get; set; }
  public int durable_count { get; set; }
  public int visual_count { get; set; }
  public int selfhost_count { get; set; }
  public int live_feeds_ok { get; set; }
  public int live_feeds_total { get; set; }
  public decimal max_saved_cny_baseline { get; set; }
 }

 public sealed class AwPricingParams {
  public string mode { get; set; }
  public decimal base_usd_mo { get; set; }
  public decimal free_units_m { get; set; }
  public decimal usd_per_1m_units { get; set; }
  public int actions_per_step { get; set; }
  public decimal storage_usd_per_1m_runs { get; set; }
  public decimal token_amp_factor { get; set; }
 }

 public sealed class AwCatalogItem {
  public string id { get; set; }
  public string name { get; set; }
  public string track { get; set; }
  public string billing_model { get; set; }
  public string license { get; set; }
  public string free_tier { get; set; }
  public bool selfhost_capable { get; set; }
  public string vps_tier { get; set; }
  public decimal est_platform_cny_baseline { get; set; }
  public decimal est_llm_cny_baseline { get; set; }
  public decimal est_cny_baseline { get; set; }
  public decimal vs_assassin_saved_cny { get; set; }
  public AwPricingParams pricing_params { get; set; }
  public string latest_version { get; set; }
  public string released_at { get; set; }
  public bool source_matched { get; set; }
  public string quick_cmd { get; set; }
  public string pitfall_note { get; set; }
  public string url { get; set; }
 }

 public sealed class AwRadarPayload {
  public string updated_at { get; set; }
  public decimal fx_usd_cny { get; set; }
  public AwSources sources { get; set; }
  public AwBenchmarks benchmarks { get; set; }
  public AwSummary summary { get; set; }
  public List<AwCatalogItem> items { get; set; }
 }

 internal sealed class AwAtomReleaseInfo {
  public bool Ok;
  public string Version;
  public string ReleasedAt;
  public string ReleaseUrl;
 }

 sealed class AwPriorItem {
  public string LatestVersion;
  public string ReleasedAt;
 }

 sealed class AwPriorCache {
  public Dictionary<string, AwAtomReleaseInfo> Sources;
  public Dictionary<string, AwPriorItem> Items;
 }

 internal sealed class AwVpsBench {
  public decimal Vps2C4GCnyMo;
  public string Vps2C4GLabel;
  public decimal Vps4C8GCnyMo;
  public string Vps4C8GLabel;
 }

 internal sealed class AwModelBench {
  public decimal FlagshipInUsd1M;
  public decimal FlagshipOutUsd1M;
  public string FlagshipLabel;
  public decimal EcoInUsd1M;
  public decimal EcoOutUsd1M;
  public string EcoLabel;
 }

 internal sealed class AwCostBreakdown {
  public decimal PlatformCnyMo;
  public decimal LlmCnyMo;
  public decimal TotalCnyMo;
  public decimal UnprunedLlmCnyMo;
  public decimal PrunedLlmCnyMo;
 }

 sealed class AwCatalogSpec {
  public string Id;
  public string Name;
  public string Track;
  public string BillingModel;
  public string License;
  public string FreeTier;
  public bool SelfhostCapable;
  public string VpsTier;
  public AwPricingParams Pricing;
  public string AtomKey;
  public string QuickCmd;
  public string PitfallNote;
  public string Url;

  public AwCatalogSpec(
   string id,
   string name,
   string track,
   string billingModel,
   string license,
   string freeTier,
   bool selfhostCapable,
   string vpsTier,
   AwPricingParams pricing,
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
   VpsTier = vpsTier;
   Pricing = pricing;
   AtomKey = atomKey;
   QuickCmd = quickCmd;
   PitfallNote = pitfallNote;
   Url = url;
  }
 }

 static AwPricingParams MakeAwPricing(
  string mode,
  decimal baseUsdMo,
  decimal freeUnitsM,
  decimal usdPer1MUnits,
  int actionsPerStep,
  decimal storageUsdPer1MRuns,
  decimal tokenAmpFactor) {
  return new AwPricingParams {
   mode = mode,
   base_usd_mo = AwRoundClean(baseUsdMo, 2),
   free_units_m = AwRoundClean(freeUnitsM, 4),
   usd_per_1m_units = AwRoundClean(usdPer1MUnits, 2),
   actions_per_step = actionsPerStep,
   storage_usd_per_1m_runs = AwRoundClean(storageUsdPer1MRuns, 2),
   token_amp_factor = AwRoundClean(tokenAmpFactor, 3)
  };
 }

 static readonly AwCatalogSpec[] awCatalog = {
  // ===== 1. code_agent_orchestration (7) =====
  new AwCatalogSpec(
   "langgraph-oss-pg",
   "LangGraph OSS + Postgres Checkpointer",
   AwTrackCode,
   "MIT 开源 $0 · 2C4G/4C8G VPS + Postgres 状态断点续跑",
   "MIT",
   "状态图循环/人工审批中断/时光倒流完全开源 · 零云编排税",
   true, "2c4g",
   MakeAwPricing(AwModeSelfHostVps, 0m, 0m, 0m, 1, 0m, 1.00m),
   "langgraph_atom",
   "pip install -U langgraph langgraph-checkpoint-postgres",
   "必须用 RemoveMessage / 摘要节点裁剪历史，否则 30 步循环把全量 tool_calls 重放会导致 Token 账单暴涨 6 倍+",
   "https://github.com/langchain-ai/langgraph"),

  new AwCatalogSpec(
   "semantic-kernel-autogen",
   "Microsoft Semantic Kernel + AutoGen (.NET/C# 原生)",
   AwTrackCode,
   "MIT 开源 $0 · C#/.NET 与 Python 原生编排 · 零中间层税",
   "MIT",
   "微软官方 Agent Framework · 强类型函数调用与精简上下文无胶水损耗",
   true, "2c4g",
   MakeAwPricing(AwModeSelfHostVps, 0m, 0m, 0m, 1, 0m, 0.95m),
   "semantic_kernel_atom",
   "dotnet add package Microsoft.SemanticKernel.Agents.Core",
   ".NET 上位机与企业后端直连零跨语言进程开销；多 Agent 群聊务必配置 TerminationStrategy 与最大轮次硬上限",
   "https://github.com/microsoft/semantic-kernel"),

  new AwCatalogSpec(
   "pydantic-ai-oss",
   "PydanticAI Type-Safe Agents",
   AwTrackCode,
   "MIT 开源 $0 · 极轻异步 Python Worker · 强类型 Schema 降重放",
   "MIT",
   "Pydantic 团队出品 · 依赖注入、流式结构化校验与原生产出零胶水税",
   true, "2c4g",
   MakeAwPricing(AwModeSelfHostVps, 0m, 0m, 0m, 1, 0m, 0.95m),
   "pydantic_ai_atom",
   "pip install pydantic-ai && uv run python agent.py",
   "用 history_processors 钩子在每次请求前做滑动窗口摘要裁剪，再叠加 Prompt Cache 可稳压长对话输入费",
   "https://github.com/pydantic/pydantic-ai"),

  new AwCatalogSpec(
   "openai-agents-sdk",
   "OpenAI Agents SDK / Swarm OSS",
   AwTrackCode,
   "MIT 开源 $0 · 轻量 Handoffs 多智能体交接 · 支持任意兼容网关",
   "MIT",
   "极简多 Agent 路由/护栏/Tracing · 零编排平台抽成",
   true, "2c4g",
   MakeAwPricing(AwModeSelfHostVps, 0m, 0m, 0m, 1, 0m, 1.00m),
   "",
   "pip install openai-agents",
   "轻量易上手但本身不含持久化队列；长任务需外挂 Postgres/Temporal 防止进程重启丢失中间状态",
   "https://github.com/openai/openai-agents-python"),

  new AwCatalogSpec(
   "crewai-oss",
   "CrewAI OSS (角色多 Agent 协作框架)",
   AwTrackCode,
   "MIT 开源 $0 · 2C4G 自建 · 角色设定与 Manager 委派放大 Token",
   "MIT",
   "声明式 Role/Task 快速原型 · 支持本地 Ollama 与任意 OpenAI API",
   true, "2c4g",
   MakeAwPricing(AwModeSelfHostVps, 0m, 0m, 0m, 1, 0m, 1.35m),
   "",
   "pip install crewai && crewai create crew my_team",
   "注意 Token 放大税：默认角色 backstory + Manager 反思委派会使总 Token 消耗比手写状态机高约 35%，务必限 max_iter",
   "https://github.com/crewAIInc/crewAI"),

  new AwCatalogSpec(
   "crewai-amp-cloud",
   "CrewAI AMP Cloud (商业托管对照)",
   AwTrackCode,
   "商业托管 $99/月起步 + $12/1万次执行 + 角色多轮 Token 放大",
   "Commercial Cloud",
   "免运维部署与可视化监控面板 · 超额按执行次数叠加 Token 双重计费",
   false, "cloud",
   MakeAwPricing(AwModePerRun, 99m, 0.01m, 1200m, 1, 0m, 1.35m),
   "",
   "crewai login && crewai deploy create && crewai deploy push",
   "典型商业编排对照：平台执行费 + 角色委派 1.35x Token 放大双重叠加，高频任务流建议回迁自建 Worker",
   "https://www.crewai.com/pricing"),

  new AwCatalogSpec(
   "llamaindex-workflows",
   "LlamaIndex Workflows OSS (事件驱动异步流)",
   AwTrackCode,
   "MIT 开源 $0 · 事件驱动 Python 异步工作流 · 2C4G 低内存",
   "MIT",
   "原生融合 RAG 检索与并发分支扇出 · 无平台抽成",
   true, "2c4g",
   MakeAwPricing(AwModeSelfHostVps, 0m, 0m, 0m, 1, 0m, 1.02m),
   "",
   "pip install llama-index-workflows",
   "事件总线并发扇出简洁，适合 RAG+Agent 混合链路；务必把检索返回 Chunk 截断在 Top-K 防止上下文膨胀",
   "https://github.com/run-llama/workflows-py"),

  // ===== 2. durable_workflow_engine (7) =====
  new AwCatalogSpec(
   "temporal-selfhost",
   "Temporal Server Self-Host (工业级持久化引擎)",
   AwTrackDurable,
   "MIT 开源 $0 · 4C8G NVMe VPS 跑 Server+Postgres · 零 Actions 税",
   "MIT",
   "崩溃自动恢复/长休眠/幂等重试工业标杆 · 千万级动作零平台费",
   true, "4c8g",
   MakeAwPricing(AwModeSelfHostVps, 0m, 0m, 0m, 1, 0m, 1.00m),
   "temporal_atom",
   "git clone https://github.com/temporalio/docker-compose && cd docker-compose && docker compose up -d",
   "自建彻底消灭 $25~$100/1M Actions 刺客；务必调优 Postgres 连接池并配 History 保留周期避免磁盘膨胀",
   "https://github.com/temporalio/temporal"),

  new AwCatalogSpec(
   "temporal-cloud",
   "Temporal Cloud ($25~$100/1M Actions 刺客对照)",
   AwTrackDurable,
   "Essentials $100/月含1M Actions + $25/1M超额 + 活跃状态存储税",
   "Commercial Cloud",
   "99.99% 多区托管 SLA · 每步 Agent 产生约 4 Actions 触发高频账单刺客",
   false, "cloud",
   MakeAwPricing(AwModeActions, 100m, 1.0m, 25m, 4, 15m, 1.00m),
   "temporal_atom",
   "temporal operator namespace describe --namespace prod.acct --address prod.acct.tmprl.cloud:7233",
   "典型高动作刺客基准：每个 Agent 步骤拆成 WorkflowTask+Activity+Timer+Heartbeat ≈4 Actions，30步长循环月费轻松飙升",
   "https://temporal.io/pricing"),

  new AwCatalogSpec(
   "trigger-dev-selfhost",
   "Trigger.dev v3 Self-Host (TS 长任务持久队列)",
   AwTrackDurable,
   "Apache-2.0 开源 $0 · 4C8G VPS Docker 自建 · 无限长时任务",
   "Apache-2.0",
   "无 Serverless 超时限制 · 原生 TypeScript SDK 与任务回放日志",
   true, "4c8g",
   MakeAwPricing(AwModeSelfHostVps, 0m, 0m, 0m, 1, 0m, 1.00m),
   "trigger_dev_atom",
   "git clone https://github.com/triggerdotdev/trigger.dev && cd trigger.dev/hosting/docker && docker compose up -d",
   "TypeScript 全栈团队自建首选，支持流式 checkpoint 暂停不占 CPU；注意隔离 Worker 容器内存防 OOM",
   "https://github.com/triggerdotdev/trigger.dev"),

  new AwCatalogSpec(
   "trigger-dev-cloud",
   "Trigger.dev Cloud (Pro 托管计费)",
   AwTrackDurable,
   "Pro $50/月含50万步 · 超额按步骤+计算秒数约 $20/1M 步",
   "Commercial Cloud",
   "Free 含 $5/月算力额 · 零运维秒级部署带 Waitpoint 休眠计费免除",
   false, "cloud",
   MakeAwPricing(AwModePerStep, 50m, 0.5m, 20m, 1, 0m, 1.00m),
   "trigger_dev_atom",
   "npx trigger.dev@latest init && npx trigger.dev@latest deploy",
   "低中频项目上手极快；一旦日流破万且单流 30 步，百万级步骤与并发加购费将显著高于 4C8G 自建",
   "https://trigger.dev/pricing"),

  new AwCatalogSpec(
   "inngest-oss-pro",
   "Inngest OSS / Pro ($75 + $50/1M Steps 对照)",
   AwTrackDurable,
   "Pro $75/月含1M Steps + $50/1M 超额 (开源单二进制可自建)",
   "FSL-1.1 / Cloud",
   "Free 免费 5万步/月 · 事件驱动防抖/限流/并发控速开箱即用",
   true, "cloud",
   MakeAwPricing(AwModePerStep, 75m, 1.0m, 50m, 1, 0m, 1.00m),
   "",
   "npx inngest-cli@latest dev && inngest start",
   "云端 Pro 按 $50/1M Steps 计费，多步 Agent 循环极易超额；高吞吐场景直接切 Inngest OSS 自建或 DBOS",
   "https://www.inngest.com/pricing"),

  new AwCatalogSpec(
   "restate-durable-oss",
   "Restate Durable Execution OSS (Rust 单二进制)",
   AwTrackDurable,
   "BSL-1.1 开源 $0 · Rust 极轻单二进制 2C4G 扛十万流 · 零动作税",
   "BSL-1.1",
   "自带 Raft 持久化日志免外部重型集群 · 原生 TS/Python/Go/Java SDK",
   true, "2c4g_lite",
   MakeAwPricing(AwModeSelfHostVps, 0m, 0m, 0m, 1, 0m, 1.00m),
   "",
   "docker run --name restate -d -p 8080:8080 -p 9070:9070 docker.restate.dev/restatedev/restate:latest",
   "比 Temporal 自建轻 5 倍的 Rust 持久化引擎，2C4G 即可跑通高频虚拟对象与 Agent 断点恢复",
   "https://github.com/restatedev/restate"),

  new AwCatalogSpec(
   "dbos-transactional-oss",
   "DBOS Transactional Workflows (零独立队列服务)",
   AwTrackDurable,
   "MIT 开源 $0 · 直接复用现有 Postgres 持久化 · 零独立队列集群",
   "MIT",
   "仅引入轻量库无需部署 Redis/RabbitMQ/Temporal Server · 极低运维成本",
   true, "2c4g_lite",
   MakeAwPricing(AwModeSelfHostVps, 0m, 0m, 0m, 1, 0m, 0.98m),
   "",
   "pip install dbos && dbos init --template dbos-app-starter",
   "把工作流状态直接落现有业务 Postgres 事务表，彻底消除额外队列服务器与跨网络序列化延迟",
   "https://github.com/dbos-inc/dbos-transact-py"),

  // ===== 3. visual_agent_platform (6) =====
  new AwCatalogSpec(
   "dify-community-docker",
   "Dify Community Docker (开源自建可视化 Agent)",
   AwTrackVisual,
   "Apache-2.0 Mod 开源 $0 · 4C8G VPS 全套容器 · 零席位与积分税",
   "Apache-2.0 Mod",
   "无限工作流节点与消息额度 · 自带知识库/Prompt 编排与日志审计",
   true, "4c8g",
   MakeAwPricing(AwModeSelfHostVps, 0m, 0m, 0m, 1, 0m, 1.12m),
   "",
   "git clone https://github.com/langgenius/dify.git && cd dify/docker && cp .env.example .env && docker compose up -d",
   "容器较多建议 4C8G 起步；工作流画布内开启记忆窗口截断，避免长对话把全量节点变量反复喂给 LLM",
   "https://github.com/langgenius/dify"),

  new AwCatalogSpec(
   "dify-cloud-team",
   "Dify Cloud Team ($159/月 + 消息积分商业对照)",
   AwTrackVisual,
   "Team $159/月含1万消息积分 + 超额约 $15/1万次 + 节点提示税",
   "Commercial SaaS",
   "Sandbox 免费 200 次消息体验 · 商业版按席位+消息积分双重阶梯计费",
   false, "cloud",
   MakeAwPricing(AwModeCredits, 159m, 0.01m, 1500m, 1, 0m, 1.12m),
   "",
   "curl -s https://api.dify.ai/v1/workflows/run -H \"Authorization: Bearer <API_KEY>\"",
   "典型低代码云端刺客：不仅 $159/月基础费偏高，高频自动化触发超 1 万次后积分包费用远超 4C8G 自建 Docker",
   "https://dify.ai/pricing"),

  new AwCatalogSpec(
   "n8n-selfhost-queue",
   "n8n Self-Host Queue Mode (Redis 队列并发自建)",
   AwTrackVisual,
   "Sustainable Use 自建 $0 · 4C8G VPS+Redis Queue · 零按次税",
   "Sustainable Use",
   "400+ 节点生态 + 原生 AI Agent/MCP 节点 · 百万次执行不收平台费",
   true, "4c8g",
   MakeAwPricing(AwModeSelfHostVps, 0m, 0m, 0m, 1, 0m, 1.10m),
   "",
   "docker run -d --name n8n -p 5678:5678 -e EXECUTIONS_MODE=queue -v n8n_data:/home/node/.n8n n8nio/n8n",
   "切 Postgres + Redis Queue Mode 后多 Worker 稳定扛高并发；务必设置 EXECUTIONS_DATA_MAX_AGE 自动清理日志",
   "https://github.com/n8n-io/n8n"),

  new AwCatalogSpec(
   "n8n-cloud-pro",
   "n8n Cloud Pro (按执行次数托管计费)",
   AwTrackVisual,
   "Pro $60/月含1万次执行 · 超额扩包约 $10/1万次 · 无自建运维",
   "Commercial SaaS",
   "官方托管免配 Webhook 与 SSL · 高频循环 Agent 流容易撞月度执行上限",
   false, "cloud",
   MakeAwPricing(AwModePerRun, 60m, 0.01m, 1000m, 1, 0m, 1.10m),
   "",
   "npx n8n import:workflow --input=agent-workflow.json",
   "轻度定时任务很省心；一旦用于日万级实时 Agent 编排，执行配额扩容费会快速飙至自建 4C8G 的 40 倍+",
   "https://n8n.io/pricing/"),

  new AwCatalogSpec(
   "flowise-langflow-oss",
   "Flowise / Langflow OSS (轻量拖拽 Agent 画布)",
   AwTrackVisual,
   "Apache-2.0 / MIT 开源 $0 · 2C4G VPS 单容器部署 · 零平台抽成",
   "Apache-2.0 / MIT",
   "可视化连线快速出 API · 兼容 LangChain/MCP 与本地模型网关",
   true, "2c4g",
   MakeAwPricing(AwModeSelfHostVps, 0m, 0m, 0m, 1, 0m, 1.14m),
   "",
   "npx flowise start || uvx langflow run --host 0.0.0.0 --port 7860",
   "适合非研发快速搭原型与内部工具；生产高并发时建议开启外部 Postgres 存储并切出复杂循环至代码 SDK",
   "https://github.com/FlowiseAI/Flowise"),

  new AwCatalogSpec(
   "coze-studio-commercial",
   "Coze Studio 开源版 / 商业版席位+资源点税对照",
   AwTrackVisual,
   "商业版约 $39/月席位 + $18/1万资源点 (Coze Studio 开源可自建)",
   "Apache-2.0 / SaaS",
   "国内插件生态丰富 · 开源 Coze Studio 可转 4C8G Docker 摆脱资源点税",
   true, "cloud",
   MakeAwPricing(AwModeCredits, 39m, 0.005m, 1800m, 1, 0m, 1.18m),
   "",
   "git clone https://github.com/coze-dev/coze-studio.git && cd coze-studio/docker && docker compose up -d",
   "商业版按席位+资源点叠加插件调用扣点，日万流月费直逼 ¥4000；建议直接部署开源 Coze Studio 或 Dify Docker",
   "https://github.com/coze-dev/coze-studio")
 };

 internal static decimal ClampAgentWorkflowsUsdCny(decimal rawRate) {
  if (rawRate <= 0m) return AwFallbackUsdCny;
  if (rawRate < AwMinUsdCny) return AwMinUsdCny;
  if (rawRate > AwMaxUsdCny) return AwMaxUsdCny;
  return AwRoundClean(rawRate, 4);
 }

 static decimal AwRoundClean(decimal value, int decimals) {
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

 static string AwCleanText(string raw, int maxLen) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  string s;
  try {
   s = awControlCharRegex.Replace(raw, " ").Trim();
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

 static bool AwTryParseDecimal(object raw, out decimal value) {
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

 static string AwGetDictString(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return "";
  return Convert.ToString(obj, CultureInfo.InvariantCulture) ?? "";
 }

 static bool AwGetDictBool(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return false;
  if (obj is bool) return (bool)obj;
  string s = Convert.ToString(obj, CultureInfo.InvariantCulture);
  return string.Equals(s, "true", StringComparison.OrdinalIgnoreCase);
 }

 internal static string AwSanitizeHttpsUrl(string rawUrl) {
  if (string.IsNullOrWhiteSpace(rawUrl)) return "";
  Uri parsed;
  if (Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out parsed) && IsSafeHttpsUri(parsed)) {
   return parsed.AbsoluteUri;
  }
  return "";
 }

 static string AwNormalizeIsoTimestamp(string raw) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  DateTimeOffset dt;
  if (DateTimeOffset.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt)) {
   return dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  }
  return AwCleanText(raw, 24);
 }

 static bool AwTryReadUsdCnyFromFxFile(string path, out decimal rate) {
  rate = 0m;
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
  try {
   string raw = ReadTextReadOnlyShared(path);
   if (!IsLikelyValidJson(raw)) return false;
   var root = Codec().DeserializeObject(raw) as Dictionary<string, object>;
   if (root == null) return false;

   object topObj;
   decimal parsed;
   if (root.TryGetValue("usd_cny", out topObj) && AwTryParseDecimal(topObj, out parsed)) {
    if (parsed >= AwMinUsdCny && parsed <= AwMaxUsdCny) {
     rate = AwRoundClean(parsed, 4);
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
      if (!string.Equals(AwGetDictString(cur, "code").Trim(), "USD", StringComparison.OrdinalIgnoreCase)) continue;
      object cnyObj;
      if (cur.TryGetValue("cny_per_unit", out cnyObj) && AwTryParseDecimal(cnyObj, out parsed)) {
       if (parsed >= AwMinUsdCny && parsed <= AwMaxUsdCny) {
        rate = AwRoundClean(parsed, 4);
        return true;
       }
      }
      object upcObj;
      decimal upc;
      if (cur.TryGetValue("units_per_cny", out upcObj) && AwTryParseDecimal(upcObj, out upc) && upc > 0.05m) {
       decimal inv = 1m / upc;
       if (inv >= AwMinUsdCny && inv <= AwMaxUsdCny) {
        rate = AwRoundClean(inv, 4);
        return true;
       }
      }
     }
    }
   }
  } catch (Exception) { }
  return false;
 }

 static bool AwTryReadUsdCnyFromHead(string path, out decimal rate) {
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
    var m = awUsdCnyHeadRegex.Match(head);
    decimal parsed;
    if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)) {
     if (parsed >= AwMinUsdCny && parsed <= AwMaxUsdCny) {
      rate = AwRoundClean(parsed, 4);
      return true;
     }
    }
   } catch (RegexMatchTimeoutException) { }
  } catch (Exception) { }
  return false;
 }

 internal static decimal ReadAgentWorkflowsUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return AwFallbackUsdCny;
  decimal rate;
  if (AwTryReadUsdCnyFromFxFile(Path.Combine(cacheDir, "live-fx-payment.json"), out rate)) {
   return rate;
  }
  if (AwTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-model-radar.json"), out rate)) {
   return rate;
  }
  if (AwTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-api-discounts.json"), out rate)) {
   return rate;
  }
  return AwFallbackUsdCny;
 }

 internal static AwVpsBench ParseAgentWorkflowsVpsBenchmarks(string vpsRaw, decimal usdCny) {
  decimal safeFx = ClampAgentWorkflowsUsdCny(usdCny);
  var result = new AwVpsBench {
   Vps2C4GCnyMo = AwRoundClean(AwFallbackVps2C4GUsdMo * safeFx, 2),
   Vps2C4GLabel = "2C4G NVMe VPS 基准",
   Vps4C8GCnyMo = AwRoundClean(AwFallbackVps4C8GUsdMo * safeFx, 2),
   Vps4C8GLabel = "4C8G NVMe VPS 基准"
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

   for (int i = 0; i < rows.Count; i++) {
    var row = rows[i] as Dictionary<string, object>;
    if (row == null) continue;
    object pObj, cObj, rObj;
    decimal priceUsd, vcpu, ramGb;
    if (!row.TryGetValue("price_usd_month", out pObj) || !AwTryParseDecimal(pObj, out priceUsd) || priceUsd <= 0.2m) continue;
    if (!row.TryGetValue("vcpu", out cObj) || !AwTryParseDecimal(cObj, out vcpu) || vcpu < 2m) continue;
    if (!row.TryGetValue("ram_gb", out rObj) || !AwTryParseDecimal(rObj, out ramGb) || ramGb < 4m) continue;

    string stType = AwGetDictString(row, "storage_type").Trim().ToLowerInvariant();
    bool isNvme = string.Equals(stType, "nvme", StringComparison.Ordinal);

    string prov = AwCleanText(AwGetDictString(row, "provider"), 20);
    string plan = AwCleanText(AwGetDictString(row, "plan"), 24);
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
   }

   decimal best2 = nvme2Usd < decimal.MaxValue ? nvme2Usd : any2Usd;
   string lbl2 = nvme2Usd < decimal.MaxValue ? nvme2Label : any2Label;
   decimal best4 = nvme4Usd < decimal.MaxValue ? nvme4Usd : any4Usd;
   string lbl4 = nvme4Usd < decimal.MaxValue ? nvme4Label : any4Label;

   if (best2 < decimal.MaxValue) {
    result.Vps2C4GCnyMo = AwRoundClean(best2 * safeFx, 2);
    result.Vps2C4GLabel = AwCleanText(lbl2, 44);
   }
   if (best4 < decimal.MaxValue) {
    result.Vps4C8GCnyMo = AwRoundClean(best4 * safeFx, 2);
    result.Vps4C8GLabel = AwCleanText(lbl4, 44);
   }
  } catch (Exception) { }

  return result;
 }

 internal static AwModelBench ParseAgentWorkflowsModelBenchmarks(string modelRadarRaw) {
  var result = new AwModelBench {
   FlagshipInUsd1M = AwFallbackFlagshipInUsd1M,
   FlagshipOutUsd1M = AwFallbackFlagshipOutUsd1M,
   FlagshipLabel = "Claude Sonnet / GPT Flagship",
   EcoInUsd1M = AwFallbackEcoInUsd1M,
   EcoOutUsd1M = AwFallbackEcoOutUsd1M,
   EcoLabel = "DeepSeek / Flash Eco Agent"
  };

  if (string.IsNullOrWhiteSpace(modelRadarRaw) || !IsLikelyValidJson(modelRadarRaw)) return result;

  try {
   var root = Codec().DeserializeObject(modelRadarRaw) as Dictionary<string, object>;
   object modelsObj;
   if (root == null || !root.TryGetValue("models", out modelsObj)) return result;
   var list = modelsObj as IList;
   if (list == null || list.Count == 0) return result;

   int bestFlagRank = int.MaxValue;
   decimal flagIn = 0m, flagOut = 0m;
   string flagLbl = "";

   int bestEcoRank = int.MaxValue;
   decimal ecoBestScore = decimal.MaxValue;
   decimal ecoIn = 0m, ecoOut = 0m;
   string ecoLbl = "";

   for (int i = 0; i < list.Count; i++) {
    var row = list[i] as Dictionary<string, object>;
    if (row == null) continue;
    if (AwGetDictBool(row, "is_free")) continue;
    if (!AwGetDictBool(row, "tools")) continue;

    object inObj, outObj;
    decimal inP, outP;
    if (!row.TryGetValue("input_usd_1m", out inObj) || !AwTryParseDecimal(inObj, out inP) || inP <= 0m) continue;
    if (!row.TryGetValue("output_usd_1m", out outObj) || !AwTryParseDecimal(outObj, out outP) || outP <= 0m) continue;

    string id = AwGetDictString(row, "id").Trim().ToLowerInvariant();
    string name = AwCleanText(AwGetDictString(row, "name"), 36);
    if (string.IsNullOrEmpty(name)) name = AwCleanText(id, 36);

    // Flagship Agent model candidate ($1.5~$6.0/1M in, $6~$30/1M out)
    if (inP >= 1.5m && inP <= 6.0m && outP >= 6.0m && outP <= 30.0m) {
     int rank = 99;
     if (id.Contains("claude-sonnet")) rank = 1;
     else if (id.Contains("gpt-5.4") && !id.Contains("mini") && !id.Contains("nano") && !id.Contains("pro")) rank = 2;
     else if (id.Contains("gpt-4o") && !id.Contains("mini")) rank = 3;
     else if (id.Contains("claude-opus") && inP <= 5.5m) rank = 4;
     else if (id.Contains("gemini") && id.Contains("pro")) rank = 5;
     if (rank < bestFlagRank) {
      bestFlagRank = rank;
      flagIn = inP;
      flagOut = outP;
      flagLbl = name;
     }
    }

    // Eco / lightweight Agent model candidate ($0.03~$0.50/1M in, $0.10~$2.00/1M out)
    if (inP >= 0.03m && inP <= 0.50m && outP >= 0.10m && outP <= 2.00m) {
     int rank = 99;
     if (id.Contains("deepseek") && id.Contains("flash")) rank = 1;
     else if (id.Contains("deepseek")) rank = 2;
     else if (id.Contains("qwen") && id.Contains("flash")) rank = 3;
     else if (id.Contains("gpt-5") && id.Contains("nano")) rank = 4;
     else if (id.Contains("gemini") && id.Contains("flash")) rank = 5;
     else rank = 10;
     decimal blended = inP + outP * 0.25m;
     if (rank < bestEcoRank || (rank == bestEcoRank && blended < ecoBestScore)) {
      bestEcoRank = rank;
      ecoBestScore = blended;
      ecoIn = inP;
      ecoOut = outP;
      ecoLbl = name;
     }
    }
   }

   if (bestFlagRank < int.MaxValue && flagIn > 0m && flagOut > 0m) {
    result.FlagshipInUsd1M = AwRoundClean(flagIn, 4);
    result.FlagshipOutUsd1M = AwRoundClean(flagOut, 4);
    result.FlagshipLabel = AwCleanText(flagLbl, 36);
   }
   if (bestEcoRank < int.MaxValue && ecoIn > 0m && ecoOut > 0m) {
    result.EcoInUsd1M = AwRoundClean(ecoIn, 4);
    result.EcoOutUsd1M = AwRoundClean(ecoOut, 4);
    result.EcoLabel = AwCleanText(ecoLbl, 36);
   }
  } catch (Exception) { }

  return result;
 }

 internal static decimal ParseAgentWorkflowsPromptCacheFactor(string apiDiscountsRaw) {
  if (string.IsNullOrWhiteSpace(apiDiscountsRaw) || !IsLikelyValidJson(apiDiscountsRaw)) {
   return AwFallbackPromptCacheFactor;
  }
  try {
   var root = Codec().DeserializeObject(apiDiscountsRaw) as Dictionary<string, object>;
   object itemsObj;
   if (root == null || !root.TryGetValue("items", out itemsObj)) return AwFallbackPromptCacheFactor;
   var list = itemsObj as IList;
   if (list == null || list.Count == 0) return AwFallbackPromptCacheFactor;

   var factors = new List<decimal>();
   for (int i = 0; i < list.Count; i++) {
    var row = list[i] as Dictionary<string, object>;
    if (row == null) continue;
    object saveObj;
    decimal savePct;
    if (!row.TryGetValue("cache_save_pct", out saveObj) || !AwTryParseDecimal(saveObj, out savePct)) continue;
    if (savePct < 50m || savePct > 95m) continue;
    decimal factor = (100m - savePct) / 100m;
    if (factor >= 0.05m && factor <= 0.50m) {
     factors.Add(AwRoundClean(factor, 4));
    }
   }
   if (factors.Count > 0) {
    factors.Sort();
    decimal median = factors[factors.Count / 2];
    if (median >= 0.05m && median <= 0.50m) {
     return AwRoundClean(median, 4);
    }
   }
  } catch (Exception) { }
  return AwFallbackPromptCacheFactor;
 }

 internal static decimal ComputeAgentWorkflowLlmMonthlyCny(
  int runsPerDay,
  int stepsPerRun,
  bool prunedCached,
  decimal inUsd1m,
  decimal outUsd1m,
  decimal promptCacheHitFactor,
  decimal tokenAmpFactor,
  decimal fxUsdCny) {
  int safeRuns = runsPerDay < 100 ? 100 : runsPerDay;
  int safeSteps = stepsPerRun < 1 ? 1 : stepsPerRun;
  decimal safeFx = ClampAgentWorkflowsUsdCny(fxUsdCny);
  decimal safeCache = (promptCacheHitFactor >= 0.05m && promptCacheHitFactor <= 0.95m)
   ? promptCacheHitFactor
   : AwFallbackPromptCacheFactor;
  decimal safeAmp = tokenAmpFactor > 0m ? tokenAmpFactor : 1.0m;

  decimal monthlyRuns = (decimal)safeRuns * 30m;

  // Step 1..N input history tokens:
  // Unpruned quadratic O(N^2): 1200*N + 800 * N*(N-1)/2
  decimal unprunedInPerRun = ((decimal)safeSteps * 1200m)
   + (((decimal)safeSteps * (decimal)(safeSteps - 1)) / 2m) * 800m;

  // Pruned linear sliding window + summary compaction:
  // Step1=1200, Step2=2000, Step3=2800, Step4+=3200
  decimal prunedInPerRun;
  if (safeSteps == 1) prunedInPerRun = 1200m;
  else if (safeSteps == 2) prunedInPerRun = 3200m;
  else if (safeSteps == 3) prunedInPerRun = 6000m;
  else prunedInPerRun = 6000m + ((decimal)(safeSteps - 3) * 3200m);

  // Prompt Cache applies to 85% stable prefix (system + tools + summarized history)
  decimal cacheBillingMult = 0.15m + (0.85m * safeCache);
  decimal effectiveInPerRun = prunedCached ? (prunedInPerRun * cacheBillingMult) : unprunedInPerRun;
  decimal outPerRun = (decimal)safeSteps * 250m;

  decimal usdPerRun = ((effectiveInPerRun * inUsd1m) + (outPerRun * outUsd1m)) / 1000000m;
  decimal totalCny = monthlyRuns * usdPerRun * safeAmp * safeFx;
  if (totalCny < 0m) totalCny = 0m;
  return AwRoundClean(totalCny, 2);
 }

 internal static decimal ComputeAgentWorkflowPlatformMonthlyCny(
  AwPricingParams p,
  string vpsTier,
  int runsPerDay,
  int stepsPerRun,
  decimal fxUsdCny,
  decimal vps2c4gCnyMo,
  decimal vps4c8gCnyMo) {
  if (p == null) return 0m;
  int safeRuns = runsPerDay < 100 ? 100 : runsPerDay;
  int safeSteps = stepsPerRun < 1 ? 1 : stepsPerRun;
  decimal safeFx = ClampAgentWorkflowsUsdCny(fxUsdCny);
  string mode = string.IsNullOrEmpty(p.mode) ? AwModeSelfHostVps : p.mode;

  if (string.Equals(mode, AwModeSelfHostVps, StringComparison.Ordinal)) {
   string tier = string.IsNullOrEmpty(vpsTier) ? "2c4g" : vpsTier.ToLowerInvariant();
   decimal hostCny;
   if (string.Equals(tier, "2c4g_lite", StringComparison.Ordinal)) {
    hostCny = vps2c4gCnyMo;
   } else if (string.Equals(tier, "4c8g", StringComparison.Ordinal)) {
    hostCny = safeRuns <= 10000 ? vps4c8gCnyMo : (vps4c8gCnyMo * 2m);
   } else {
    hostCny = safeRuns <= 10000 ? vps2c4gCnyMo : vps4c8gCnyMo;
   }
   return AwRoundClean(hostCny, 2);
  }

  decimal monthlyRuns = (decimal)safeRuns * 30m;
  decimal monthlySteps = monthlyRuns * (decimal)safeSteps;
  decimal monthlyRunsM = monthlyRuns / 1000000m;

  decimal unitsM;
  if (string.Equals(mode, AwModeActions, StringComparison.Ordinal)) {
   int actPerStep = p.actions_per_step > 0 ? p.actions_per_step : 4;
   unitsM = (monthlySteps * (decimal)actPerStep) / 1000000m;
  } else if (string.Equals(mode, AwModePerStep, StringComparison.Ordinal)) {
   unitsM = monthlySteps / 1000000m;
  } else {
   unitsM = monthlyRunsM;
  }

  decimal billableUnitsM = unitsM - p.free_units_m;
  if (billableUnitsM < 0m) billableUnitsM = 0m;

  decimal usdTotal = p.base_usd_mo
   + (billableUnitsM * p.usd_per_1m_units)
   + (monthlyRunsM * p.storage_usd_per_1m_runs);
  if (usdTotal < 0m) usdTotal = 0m;
  return AwRoundClean(usdTotal * safeFx, 2);
 }

 internal static AwCostBreakdown ComputeAgentWorkflowCost(
  AwPricingParams p,
  string vpsTier,
  int runsPerDay,
  int stepsPerRun,
  bool prunedCached,
  decimal inUsd1m,
  decimal outUsd1m,
  decimal promptCacheHitFactor,
  decimal fxUsdCny,
  decimal vps2c4gCnyMo,
  decimal vps4c8gCnyMo) {
  decimal amp = (p != null && p.token_amp_factor > 0m) ? p.token_amp_factor : 1.0m;
  decimal plat = ComputeAgentWorkflowPlatformMonthlyCny(p, vpsTier, runsPerDay, stepsPerRun, fxUsdCny, vps2c4gCnyMo, vps4c8gCnyMo);
  decimal unprunedLlm = ComputeAgentWorkflowLlmMonthlyCny(runsPerDay, stepsPerRun, false, inUsd1m, outUsd1m, promptCacheHitFactor, amp, fxUsdCny);
  decimal prunedLlm = ComputeAgentWorkflowLlmMonthlyCny(runsPerDay, stepsPerRun, true, inUsd1m, outUsd1m, promptCacheHitFactor, amp, fxUsdCny);
  decimal llm = prunedCached ? prunedLlm : unprunedLlm;
  return new AwCostBreakdown {
   PlatformCnyMo = plat,
   LlmCnyMo = llm,
   TotalCnyMo = AwRoundClean(plat + llm, 2),
   UnprunedLlmCnyMo = unprunedLlm,
   PrunedLlmCnyMo = prunedLlm
  };
 }

 static bool AwIsRollingTag(string tag) {
  if (string.IsNullOrWhiteSpace(tag)) return true;
  try {
   return awRollingTagRegex.IsMatch(tag.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static bool AwIsPrereleaseTag(string value) {
  if (string.IsNullOrWhiteSpace(value)) return false;
  string cleaned = value.Trim();
  try {
   cleaned = awReleasedSuffixRegex.Replace(cleaned, "");
  } catch (RegexMatchTimeoutException) { }
  try {
   return awPrereleaseTagRegex.IsMatch(cleaned);
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static string AwExtractRawTag(string releaseUrl, string entryId) {
  if (!string.IsNullOrEmpty(releaseUrl)) {
   try {
    var m = awReleaseTagUrlRegex.Match(releaseUrl);
    if (m.Success) {
     string rawTag = m.Groups[1].Value;
     try { rawTag = Uri.UnescapeDataString(rawTag); } catch (Exception) { }
     return AwCleanText(rawTag.Trim('/'), 64);
    }
   } catch (RegexMatchTimeoutException) { }
  }
  if (!string.IsNullOrEmpty(entryId)) {
   try {
    var m = awAtomIdTagRegex.Match(entryId);
    if (m.Success) {
     return AwCleanText(m.Groups[1].Value.Trim('/'), 64);
    }
   } catch (RegexMatchTimeoutException) { }
  }
  return "";
 }

 static string AwNormalizeReleaseTag(string rawTag) {
  string cleaned = AwCleanText(rawTag, 48);
  if (string.IsNullOrEmpty(cleaned)) return "";
  try {
   cleaned = awReleasedSuffixRegex.Replace(cleaned, "");
  } catch (RegexMatchTimeoutException) { }
  try {
   var sdkM = awSdkPrefixSemverRegex.Match(cleaned);
   if (sdkM.Success) {
    return sdkM.Groups[1].Value.ToLowerInvariant() + sdkM.Groups[2].Value;
   }
  } catch (RegexMatchTimeoutException) { }
  try {
   var m = awSemverExtractRegex.Match(cleaned);
   if (m.Success) {
    return "v" + m.Groups[1].Value;
   }
  } catch (RegexMatchTimeoutException) { }
  return AwCleanText(cleaned, 36);
 }

 static string AwExtractReleaseVersion(string releaseUrl, string entryId, string entryTitle) {
  string rawTag = AwExtractRawTag(releaseUrl, entryId);
  if (!string.IsNullOrEmpty(rawTag)) {
   string norm = AwNormalizeReleaseTag(rawTag);
   if (!string.IsNullOrEmpty(norm)) return norm;
  }
  return AwNormalizeReleaseTag(entryTitle);
 }

 internal static AwAtomReleaseInfo ParseAgentWorkflowsReleaseAtom(string xmlRaw, string fallbackRepo) {
  var result = new AwAtomReleaseInfo { Ok = false, Version = "", ReleasedAt = "", ReleaseUrl = "" };
  if (string.IsNullOrWhiteSpace(xmlRaw)) return result;

  try {
   var settings = new XmlReaderSettings {
    DtdProcessing = DtdProcessing.Prohibit,
    XmlResolver = null,
    MaxCharactersInDocument = 4000000,
    IgnoreComments = true,
    IgnoreWhitespace = true
   };

   AwAtomReleaseInfo nonRollingCandidate = null;
   AwAtomReleaseInfo stableCandidate = null;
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

      string safeLink = AwSanitizeHttpsUrl(linkHref);
      if (string.IsNullOrEmpty(safeLink) && !string.IsNullOrEmpty(fallbackRepo)) {
       safeLink = AwSanitizeHttpsUrl("https://github.com/" + fallbackRepo + "/releases");
      }
      string rawTag = AwExtractRawTag(safeLink, entryId);
      string version = AwExtractReleaseVersion(safeLink, entryId, title);
      string normDate = AwNormalizeIsoTimestamp(updated);

      if (!string.IsNullOrEmpty(version)) {
       bool isRolling = AwIsRollingTag(version) || (!string.IsNullOrEmpty(rawTag) && AwIsRollingTag(rawTag));
       bool isPrerelease = AwIsPrereleaseTag(version) || AwIsPrereleaseTag(rawTag) || AwIsPrereleaseTag(title);

       if (!isRolling) {
        var cand = new AwAtomReleaseInfo {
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

      if (entriesSeen >= AwMaxAtomEntries) break;
     }
    }
   }

   if (stableCandidate != null) return stableCandidate;
   if (nonRollingCandidate != null) return nonRollingCandidate;
  } catch (Exception) { }

  return result;
 }

 static AwPriorCache ParseExistingAgentWorkflowsCache(string existingRaw) {
  var prior = new AwPriorCache {
   Sources = new Dictionary<string, AwAtomReleaseInfo>(8, StringComparer.OrdinalIgnoreCase),
   Items = new Dictionary<string, AwPriorItem>(24, StringComparer.OrdinalIgnoreCase)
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
      "langgraph_atom", "temporal_atom", "pydantic_ai_atom", "semantic_kernel_atom", "trigger_dev_atom"
     };
     for (int i = 0; i < keys.Length; i++) {
      object sVal;
      if (!srcDict.TryGetValue(keys[i], out sVal)) continue;
      var sd = sVal as Dictionary<string, object>;
      if (sd == null) continue;
      string ver = AwCleanText(AwGetDictString(sd, "version"), 36);
      string relAt = AwNormalizeIsoTimestamp(AwGetDictString(sd, "released_at"));
      string sUrl = AwSanitizeHttpsUrl(AwGetDictString(sd, "url"));
      if (!string.IsNullOrEmpty(ver)) {
       prior.Sources[keys[i]] = new AwAtomReleaseInfo {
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
      string id = AwCleanText(AwGetDictString(row, "id"), 48);
      if (string.IsNullOrEmpty(id)) continue;
      prior.Items[id] = new AwPriorItem {
       LatestVersion = AwCleanText(AwGetDictString(row, "latest_version"), 36),
       ReleasedAt = AwNormalizeIsoTimestamp(AwGetDictString(row, "released_at"))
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

 static AwSourceStatus BuildAwSourceStatus(
  string key,
  string labelPrefix,
  string defaultUrl,
  Dictionary<string, AwAtomReleaseInfo> liveAtoms,
  AwPriorCache prior) {
  AwAtomReleaseInfo live = null;
  if (liveAtoms != null) liveAtoms.TryGetValue(key, out live);
  bool ok = live != null && live.Ok && !string.IsNullOrEmpty(live.Version);

  AwAtomReleaseInfo prev = null;
  if (prior != null && prior.Sources != null) prior.Sources.TryGetValue(key, out prev);

  string ver = ok ? AwCleanText(live.Version, 36) : (prev != null ? AwCleanText(prev.Version, 36) : "");
  string relAt = ok ? AwNormalizeIsoTimestamp(live.ReleasedAt) : (prev != null ? AwNormalizeIsoTimestamp(prev.ReleasedAt) : "");
  string sUrl = ok ? AwSanitizeHttpsUrl(live.ReleaseUrl) : (prev != null ? AwSanitizeHttpsUrl(prev.ReleaseUrl) : "");
  if (string.IsNullOrEmpty(sUrl)) sUrl = defaultUrl;

  string detail = ok
   ? (labelPrefix + " " + ver)
   : (!string.IsNullOrEmpty(ver) ? ("Cached " + ver) : "");

  return new AwSourceStatus {
   ok = ok,
   detail = AwCleanText(detail, 48),
   version = ver,
   released_at = relAt,
   count = ok ? 1 : 0,
   url = sUrl
  };
 }

 static bool AwResolveAtomVersion(
  string atomKey,
  Dictionary<string, AwAtomReleaseInfo> liveAtoms,
  AwPriorCache prior,
  out string version,
  out string releasedAt) {
  version = "";
  releasedAt = "";
  if (string.IsNullOrEmpty(atomKey)) return false;

  AwAtomReleaseInfo liveRel = null;
  if (liveAtoms != null) liveAtoms.TryGetValue(atomKey, out liveRel);
  if (liveRel != null && liveRel.Ok && !string.IsNullOrEmpty(liveRel.Version)) {
   version = AwCleanText(liveRel.Version, 36);
   releasedAt = AwNormalizeIsoTimestamp(liveRel.ReleasedAt);
   return true;
  }

  AwAtomReleaseInfo prevSrc = null;
  if (prior != null && prior.Sources != null && prior.Sources.TryGetValue(atomKey, out prevSrc) && !string.IsNullOrEmpty(prevSrc.Version)) {
   version = AwCleanText(prevSrc.Version, 36);
   releasedAt = AwNormalizeIsoTimestamp(prevSrc.ReleasedAt);
  }
  return false;
 }

 internal static string BuildAgentWorkflowsRadarJson(
  Dictionary<string, AwAtomReleaseInfo> liveAtoms,
  string vpsPricesRaw,
  string modelRadarRaw,
  string apiDiscountsRaw,
  string existingCacheRaw,
  decimal usdCny) {
  var prior = ParseExistingAgentWorkflowsCache(existingCacheRaw);
  decimal safeFx = ClampAgentWorkflowsUsdCny(usdCny);

  var srcLangGraph = BuildAwSourceStatus("langgraph_atom", "LangGraph", "https://github.com/langchain-ai/langgraph/releases", liveAtoms, prior);
  var srcTemporal = BuildAwSourceStatus("temporal_atom", "Temporal", "https://github.com/temporalio/temporal/releases", liveAtoms, prior);
  var srcPydanticAi = BuildAwSourceStatus("pydantic_ai_atom", "PydanticAI", "https://github.com/pydantic/pydantic-ai/releases", liveAtoms, prior);
  var srcSemanticKernel = BuildAwSourceStatus("semantic_kernel_atom", "Semantic Kernel", "https://github.com/microsoft/semantic-kernel/releases", liveAtoms, prior);
  var srcTriggerDev = BuildAwSourceStatus("trigger_dev_atom", "Trigger.dev", "https://github.com/triggerdotdev/trigger.dev/releases", liveAtoms, prior);

  int liveFeedsOk = (srcLangGraph.ok ? 1 : 0)
   + (srcTemporal.ok ? 1 : 0)
   + (srcPydanticAi.ok ? 1 : 0)
   + (srcSemanticKernel.ok ? 1 : 0)
   + (srcTriggerDev.ok ? 1 : 0);

  // All-source failure guard: return null to preserve existing cache untouched.
  if (liveFeedsOk == 0) {
   return null;
  }

  var vpsBench = ParseAgentWorkflowsVpsBenchmarks(vpsPricesRaw, safeFx);
  var modelBench = ParseAgentWorkflowsModelBenchmarks(modelRadarRaw);
  decimal cacheFactor = ParseAgentWorkflowsPromptCacheFactor(apiDiscountsRaw);

  decimal baseUnprunedEco = ComputeAgentWorkflowLlmMonthlyCny(
   AwBaselineRunsPerDay, AwBaselineStepsPerRun, false,
   modelBench.EcoInUsd1M, modelBench.EcoOutUsd1M, cacheFactor, 1.0m, safeFx);
  decimal basePrunedEco = ComputeAgentWorkflowLlmMonthlyCny(
   AwBaselineRunsPerDay, AwBaselineStepsPerRun, true,
   modelBench.EcoInUsd1M, modelBench.EcoOutUsd1M, cacheFactor, 1.0m, safeFx);
  decimal baseUnprunedFlag = ComputeAgentWorkflowLlmMonthlyCny(
   AwBaselineRunsPerDay, AwBaselineStepsPerRun, false,
   modelBench.FlagshipInUsd1M, modelBench.FlagshipOutUsd1M, cacheFactor, 1.0m, safeFx);
  decimal basePrunedFlag = ComputeAgentWorkflowLlmMonthlyCny(
   AwBaselineRunsPerDay, AwBaselineStepsPerRun, true,
   modelBench.FlagshipInUsd1M, modelBench.FlagshipOutUsd1M, cacheFactor, 1.0m, safeFx);

  AwPricingParams temporalPricing = null;
  for (int i = 0; i < awCatalog.Length; i++) {
   if (string.Equals(awCatalog[i].Id, "temporal-cloud", StringComparison.Ordinal)) {
    temporalPricing = awCatalog[i].Pricing;
    break;
   }
  }
  var temporalCost = ComputeAgentWorkflowCost(
   temporalPricing, "cloud",
   AwBaselineRunsPerDay, AwBaselineStepsPerRun, true,
   modelBench.EcoInUsd1M, modelBench.EcoOutUsd1M, cacheFactor,
   safeFx, vpsBench.Vps2C4GCnyMo, vpsBench.Vps4C8GCnyMo);

  var items = new List<AwCatalogItem>(awCatalog.Length);
  int codeCnt = 0;
  int durableCnt = 0;
  int visualCnt = 0;
  int selfhostCnt = 0;
  decimal maxSavedCny = 0m;

  for (int i = 0; i < awCatalog.Length; i++) {
   var spec = awCatalog[i];
   string safeUrl = AwSanitizeHttpsUrl(spec.Url);
   if (string.IsNullOrEmpty(safeUrl)) continue;

   AwPriorItem priorItem = null;
   prior.Items.TryGetValue(spec.Id, out priorItem);

   string latestVer = "";
   string releasedAt = "";
   bool sourceMatched = false;

   if (!string.IsNullOrEmpty(spec.AtomKey)) {
    string v1, d1;
    bool ok1 = AwResolveAtomVersion(spec.AtomKey, liveAtoms, prior, out v1, out d1);
    sourceMatched = ok1;
    if (!string.IsNullOrEmpty(v1)) {
     latestVer = v1;
     releasedAt = d1;
    } else if (priorItem != null && !string.IsNullOrEmpty(priorItem.LatestVersion)) {
     latestVer = AwCleanText(priorItem.LatestVersion, 36);
     releasedAt = AwNormalizeIsoTimestamp(priorItem.ReleasedAt);
    }
   }

   var est = ComputeAgentWorkflowCost(
    spec.Pricing, spec.VpsTier,
    AwBaselineRunsPerDay, AwBaselineStepsPerRun, true,
    modelBench.EcoInUsd1M, modelBench.EcoOutUsd1M, cacheFactor,
    safeFx, vpsBench.Vps2C4GCnyMo, vpsBench.Vps4C8GCnyMo);

   decimal savedCny = string.Equals(spec.Id, "temporal-cloud", StringComparison.Ordinal)
    ? 0m
    : AwRoundClean(temporalCost.TotalCnyMo - est.TotalCnyMo, 2);
   if (savedCny < 0m) savedCny = 0m;

   if (string.Equals(spec.Track, AwTrackCode, StringComparison.Ordinal)) codeCnt++;
   else if (string.Equals(spec.Track, AwTrackDurable, StringComparison.Ordinal)) durableCnt++;
   else if (string.Equals(spec.Track, AwTrackVisual, StringComparison.Ordinal)) visualCnt++;

   if (spec.SelfhostCapable) selfhostCnt++;
   if (savedCny > maxSavedCny) maxSavedCny = savedCny;

   items.Add(new AwCatalogItem {
    id = spec.Id,
    name = spec.Name,
    track = spec.Track,
    billing_model = AwCleanText(spec.BillingModel, 60),
    license = AwCleanText(spec.License, 22),
    free_tier = AwCleanText(spec.FreeTier, 58),
    selfhost_capable = spec.SelfhostCapable,
    vps_tier = AwCleanText(spec.VpsTier, 12),
    est_platform_cny_baseline = est.PlatformCnyMo,
    est_llm_cny_baseline = est.LlmCnyMo,
    est_cny_baseline = est.TotalCnyMo,
    vs_assassin_saved_cny = savedCny,
    pricing_params = spec.Pricing,
    latest_version = latestVer,
    released_at = releasedAt,
    source_matched = sourceMatched,
    quick_cmd = AwCleanText(spec.QuickCmd, 128),
    pitfall_note = AwCleanText(spec.PitfallNote, 68),
    url = safeUrl
   });
  }

  string nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  var payload = new AwRadarPayload {
   updated_at = nowIso,
   fx_usd_cny = safeFx,
   sources = new AwSources {
    langgraph_atom = srcLangGraph,
    temporal_atom = srcTemporal,
    pydantic_ai_atom = srcPydanticAi,
    semantic_kernel_atom = srcSemanticKernel,
    trigger_dev_atom = srcTriggerDev
   },
   benchmarks = new AwBenchmarks {
    vps_2c4g_cny_mo = vpsBench.Vps2C4GCnyMo,
    vps_2c4g_label = vpsBench.Vps2C4GLabel,
    vps_4c8g_cny_mo = vpsBench.Vps4C8GCnyMo,
    vps_4c8g_label = vpsBench.Vps4C8GLabel,
    flagship_in_usd_1m = modelBench.FlagshipInUsd1M,
    flagship_out_usd_1m = modelBench.FlagshipOutUsd1M,
    flagship_label = modelBench.FlagshipLabel,
    eco_in_usd_1m = modelBench.EcoInUsd1M,
    eco_out_usd_1m = modelBench.EcoOutUsd1M,
    eco_label = modelBench.EcoLabel,
    prompt_cache_hit_factor = cacheFactor,
    baseline_runs_per_day = AwBaselineRunsPerDay,
    baseline_steps_per_run = AwBaselineStepsPerRun,
    baseline_unpruned_cny_mo = baseUnprunedEco,
    baseline_pruned_cached_cny_mo = basePrunedEco,
    baseline_flagship_unpruned_cny_mo = baseUnprunedFlag,
    baseline_flagship_pruned_cny_mo = basePrunedFlag,
    temporal_cloud_platform_cny_mo = temporalCost.PlatformCnyMo,
    temporal_cloud_baseline_cny_mo = temporalCost.TotalCnyMo,
    basis_note = "基准：1万流/日 × 12步 × 摘要裁剪+90%缓存命中，联动实盘模型单价、Prompt Cache 折扣与 2C4G/4C8G VPS 月费"
   },
   summary = new AwSummary {
    total = items.Count,
    code_count = codeCnt,
    durable_count = durableCnt,
    visual_count = visualCnt,
    selfhost_count = selfhostCnt,
    live_feeds_ok = liveFeedsOk,
    live_feeds_total = 5,
    max_saved_cny_baseline = AwRoundClean(maxSavedCny, 2)
   },
   items = items
  };

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  // Progressive trimmer to hard-cap UTF-8 no BOM output <= 26,624 bytes
  if (utf8NoBom.GetByteCount(serialized) > AwMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = AwCleanText(payload.items[i].pitfall_note, 46);
    payload.items[i].billing_model = AwCleanText(payload.items[i].billing_model, 42);
    payload.items[i].free_tier = AwCleanText(payload.items[i].free_tier, 40);
    payload.items[i].quick_cmd = AwCleanText(payload.items[i].quick_cmd, 86);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > AwMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = AwCleanText(payload.items[i].pitfall_note, 26);
    payload.items[i].billing_model = AwCleanText(payload.items[i].billing_model, 30);
    payload.items[i].free_tier = AwCleanText(payload.items[i].free_tier, 28);
    payload.items[i].quick_cmd = AwCleanText(payload.items[i].quick_cmd, 60);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > AwMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = "";
    payload.items[i].free_tier = AwCleanText(payload.items[i].free_tier, 20);
    payload.items[i].quick_cmd = AwCleanText(payload.items[i].quick_cmd, 44);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > AwMaxPayloadBytes) {
   return null;
  }

  return serialized;
 }

 static async Task<string> ReadAwBoundedStringAsync(HttpResponseMessage resp, int maxBytes, CancellationToken ct) {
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

 static async Task<string> FetchAwAtomAsync(HttpClient primary, HttpClient fallback, string url) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(AwSourceTimeoutSeconds))) {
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
        attemptCts.CancelAfter(TimeSpan.FromSeconds(AwPrimaryAttemptSeconds));
       }
       using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, "application/atom+xml,application/xml,text/xml;q=0.9,*/*;q=0.8", attemptCts.Token)) {
        if (!resp.IsSuccessStatusCode) {
         if (hasFallback) continue;
         return null;
        }
        return await ReadAwBoundedStringAsync(resp, AwMaxResponseBytes, attemptCts.Token);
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

 static string ReadAwOptionalFile(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   string content = ReadTextReadOnlyShared(path);
   return IsLikelyValidJson(content) ? content : null;
  } catch (Exception) {
   return null;
  }
 }

 internal static async Task<string> BuildAgentWorkflowsRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  string vpsRaw = null;
  string modelRaw = null;
  string discountsRaw = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = ReadAwOptionalFile(Path.Combine(cacheDir, "live-agent-workflows.json"));
   vpsRaw = ReadAwOptionalFile(Path.Combine(cacheDir, "live-vps-prices.json"));
   modelRaw = ReadAwOptionalFile(Path.Combine(cacheDir, "live-model-radar.json"));
   discountsRaw = ReadAwOptionalFile(Path.Combine(cacheDir, "live-api-discounts.json"));
  }
  decimal usdCny = ReadAgentWorkflowsUsdCny(cacheDir);

  var liveAtoms = new Dictionary<string, AwAtomReleaseInfo>(8, StringComparer.OrdinalIgnoreCase);
  var atomSync = new object();

  var endpoints = new Tuple<string, string, string>[] {
   Tuple.Create("langgraph_atom", AwLangGraphAtomUrl, "langchain-ai/langgraph"),
   Tuple.Create("temporal_atom", AwTemporalAtomUrl, "temporalio/temporal"),
   Tuple.Create("pydantic_ai_atom", AwPydanticAiAtomUrl, "pydantic/pydantic-ai"),
   Tuple.Create("semantic_kernel_atom", AwSemanticKernelAtomUrl, "microsoft/semantic-kernel"),
   Tuple.Create("trigger_dev_atom", AwTriggerDevAtomUrl, "triggerdotdev/trigger.dev")
  };

  using (var gate = new SemaphoreSlim(AwConcurrency, AwConcurrency)) {
   var tasks = new List<Task>(endpoints.Length);
   for (int i = 0; i < endpoints.Length; i++) {
    var ep = endpoints[i];
    tasks.Add(RunThrottledAsync(gate, async () => {
     string xmlRaw = await FetchAwAtomAsync(primary, fallback, ep.Item2);
     if (!string.IsNullOrWhiteSpace(xmlRaw)) {
      var parsed = await Task.Run(() => ParseAgentWorkflowsReleaseAtom(xmlRaw, ep.Item3));
      lock (atomSync) {
       liveAtoms[ep.Item1] = parsed;
      }
     }
    }));
   }
   await Task.WhenAll(tasks);
  }

  return await Task.Run(() => BuildAgentWorkflowsRadarJson(liveAtoms, vpsRaw, modelRaw, discountsRaw, existingRaw, usdCny));
 }

 internal static void SaveAgentWorkflowsCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid agent-workflows radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > AwMaxPayloadBytes) {
   throw new InvalidDataException("Agent Workflows radar cache exceeds 26624 byte limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  Directory.CreateDirectory(cacheDir);
  string livePath = Path.Combine(cacheDir, "live-agent-workflows.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncAgentWorkflowsRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-agent-workflows.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, AgentWorkflowsTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["agent-workflows.jsonState"] = "ok";
    data["agent-workflows.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
   }
   return;
  }

  try {
   string payload = await BuildAgentWorkflowsRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > AwMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["agent-workflows.jsonState"] = "error"; }
    }
    return;
   }
   lock (agentWorkflowsSync) {
    SaveLiveCache("agent-workflows.json", payload);
   }
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["agent-workflows.jsonState"] = "error"; }
   }
  }
 }
}
