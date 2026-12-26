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
 internal static readonly TimeSpan SelfHostStackRadarTtl = TimeSpan.FromMinutes(240);

 const int SelfHostMaxPayloadBytes = 28 * 1024;
 const int SelfHostConcurrency = 4;
 const int SelfHostSourceTimeoutSeconds = 10;
 const int SelfHostPrimaryAttemptSeconds = 6;
 const int SelfHostMaxResponseBytes = 6 * 1024 * 1024;

 const decimal SelfHostFallbackUsdCny = 7.25m;
 const decimal SelfHostMinUsdCny = 6.0m;
 const decimal SelfHostMaxUsdCny = 8.5m;

 const string ShCatGateway = "gateway";
 const string ShCatWebUi = "webui";
 const string ShCatAgentRag = "agent_rag";
 const string ShCatInference = "inference";

 static readonly TimeSpan shRegexTimeout = TimeSpan.FromMilliseconds(500);

 static readonly Regex shUsdCnyHeadRegex = new Regex(
  @"""usd_cny""\s*:\s*([0-9]+(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  shRegexTimeout);

 static readonly Regex shReleaseTagUrlRegex = new Regex(
  @"/releases/tag/([^/?#]+)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  shRegexTimeout);

 static readonly Regex shAtomIdTagRegex = new Regex(
  @"Repository/\d+/(.+)$",
  RegexOptions.Compiled,
  shRegexTimeout);

 static readonly Regex shRollingTagRegex = new Regex(
  @"^(?:nightly|latest|edge|dev|main|master|continuous|canary|snapshot)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  shRegexTimeout);

 static readonly Regex shControlCharRegex = new Regex(
  @"[\r\n\t\x00-\x1F\x7F]+",
  RegexOptions.Compiled,
  shRegexTimeout);

 static readonly int[] shGpuCardCounts = { 1, 2, 4, 8 };

 public sealed class SelfHostStackCategories {
  public int gateway { get; set; }
  public int webui { get; set; }
  public int agent_rag { get; set; }
  public int inference { get; set; }
 }

 public sealed class SelfHostStackSummary {
  public int total { get; set; }
  public int ok_count { get; set; }
  public int gpu_count { get; set; }
  public int cpu_count { get; set; }
  public SelfHostStackCategories categories { get; set; }
 }

 public sealed class SelfHostStackItem {
  public string id { get; set; }
  public string name { get; set; }
  public string repo { get; set; }
  public string category { get; set; }
  public bool needs_gpu { get; set; }
  public int min_vcpu { get; set; }
  public decimal min_ram_gb { get; set; }
  public int min_vram_gb { get; set; }
  public string hw_label { get; set; }
  public string use_case_cn { get; set; }
  public string latest_version { get; set; }
  public string released_at { get; set; }
  public string release_url { get; set; }
  public string repo_url { get; set; }
  public bool live_ok { get; set; }
  public string best_vps_provider { get; set; }
  public string best_vps_plan { get; set; }
  public decimal best_vps_cny_mo { get; set; }
  public string best_vps_url { get; set; }
  public string best_gpu_setup { get; set; }
  public decimal best_gpu_cny_hr { get; set; }
  public string best_gpu_provider { get; set; }
  public string docker_cmd { get; set; }
 }

 public sealed class SelfHostStackRadarPayload {
  public string updated_at { get; set; }
  public decimal usd_cny { get; set; }
  public SelfHostStackSummary summary { get; set; }
  public List<SelfHostStackItem> items { get; set; }
 }

 sealed class SelfHostStackSpec {
  public string Id;
  public string Name;
  public string Repo;
  public string Category;
  public bool NeedsGpu;
  public int MinVcpu;
  public decimal MinRamGb;
  public int MinVramGb;
  public string HwLabel;
  public string UseCaseCn;
  public string DockerCmd;

  public SelfHostStackSpec(
   string id,
   string name,
   string repo,
   string category,
   bool needsGpu,
   int minVcpu,
   decimal minRamGb,
   int minVramGb,
   string hwLabel,
   string useCaseCn,
   string dockerCmd) {
   Id = id;
   Name = name;
   Repo = repo;
   Category = category;
   NeedsGpu = needsGpu;
   MinVcpu = minVcpu;
   MinRamGb = minRamGb;
   MinVramGb = minVramGb;
   HwLabel = hwLabel;
   UseCaseCn = useCaseCn;
   DockerCmd = dockerCmd;
  }
 }

 internal sealed class SelfHostReleaseInfo {
  public bool Ok;
  public string Version;
  public string ReleasedAt;
  public string ReleaseUrl;
 }

 sealed class SelfHostVpsRow {
  public string Provider;
  public string Plan;
  public decimal PriceUsdMonth;
  public int Vcpu;
  public decimal RamGb;
  public int TermMonths;
  public string Url;
 }

 sealed class SelfHostGpuSku {
  public string Gpu;
  public int VramGb;
  public decimal MinCnyHr;
  public string Provider;
 }

 sealed class SelfHostGpuMatch {
  public string Setup;
  public decimal CnyHr;
  public string Provider;
  public int Cards;
  public int TotalVramGb;
 }

 static readonly SelfHostStackSpec[] selfHostStackSpecs = {
  // 1. gateway (4)
  new SelfHostStackSpec(
   "new-api",
   "New API",
   "Calcium-Ion/new-api",
   ShCatGateway,
   false, 1, 2m, 0,
   "1C 2G VPS",
   "高并发开源 API 分发网关，支持 OpenAI/Claude/Gemini 协议互转与额度计费",
   "docker run -d --name new-api --restart always -p 3000:3000 -e SESSION_SECRET=<YOUR_SECRET_KEY> -e TZ=Asia/Shanghai -v new-api-data:/data calciumion/new-api:latest"),
  new SelfHostStackSpec(
   "litellm",
   "LiteLLM Proxy",
   "BerriAI/litellm",
   ShCatGateway,
   false, 2, 4m, 0,
   "2C 4G VPS",
   "统一 100+ 模型 OpenAI 格式代理，支持负载均衡、预算限额与调用追踪",
   "docker run -d --name litellm --restart always -p 4000:4000 -e LITELLM_MASTER_KEY=<YOUR_SECRET_KEY> -e OPENAI_API_KEY=<YOUR_SECRET_KEY> ghcr.io/berriai/litellm:main-latest --port 4000"),
  new SelfHostStackSpec(
   "one-hub",
   "One Hub",
   "MartialBE/one-hub",
   ShCatGateway,
   false, 1, 2m, 0,
   "1C 2G VPS",
   "轻量多渠道中转聚合面板，支持分组倍率、兑换码管理与多用户统计报表",
   "docker run -d --name one-hub --restart always -p 3000:3000 -e SESSION_SECRET=<YOUR_SECRET_KEY> -e TZ=Asia/Shanghai -v one-hub-data:/data martialbe/one-hub:latest"),
  new SelfHostStackSpec(
   "portkey-gateway",
   "Portkey Gateway",
   "Portkey-AI/gateway",
   ShCatGateway,
   false, 1, 2m, 0,
   "1C 2G VPS",
   "超低延迟 AI 网关，内置故障自动回退、语义缓存、重试与多路权重路由",
   "docker run -d --name portkey-gateway --restart always -p 8787:8787 -e PORTKEY_API_KEY=<YOUR_SECRET_KEY> portkeyai/gateway:latest"),

  // 2. webui (4)
  new SelfHostStackSpec(
   "open-webui",
   "Open WebUI",
   "open-webui/open-webui",
   ShCatWebUi,
   false, 2, 4m, 0,
   "2C 4G VPS",
   "全能自建 AI 对话面板，原生对接 Ollama 与 OpenAI 中转、知识库与联网检索",
   "docker run -d --name open-webui --restart always -p 3000:8080 -e WEBUI_SECRET_KEY=<YOUR_SECRET_KEY> -e OPENAI_API_KEY=<YOUR_SECRET_KEY> -v open-webui:/app/backend/data ghcr.io/open-webui/open-webui:main"),
  new SelfHostStackSpec(
   "cherry-studio",
   "Cherry Studio",
   "CherryHQ/cherry-studio",
   ShCatWebUi,
   false, 1, 2m, 0,
   "桌面端 / 1C 2G 同步",
   "多模型开源桌面客户端，内置 MCP 工具、本地知识库与多中转站快速切换",
   "winget install CherryHQ.CherryStudio && docker run -d --name cherry-webdav --restart always -p 8080:80 -e USERNAME=admin -e PASSWORD=<YOUR_SECRET_KEY> bytemark/webdav"),
  new SelfHostStackSpec(
   "lobe-chat",
   "LobeChat",
   "lobehub/lobe-chat",
   ShCatWebUi,
   false, 2, 4m, 0,
   "2C 4G VPS",
   "现代化多模态对话工作台，支持插件市场、语音对话、Artifacts 与多端同步",
   "docker run -d --name lobe-chat --restart always -p 3210:3210 -e OPENAI_API_KEY=<YOUR_SECRET_KEY> -e ACCESS_CODE=<YOUR_SECRET_KEY> lobehub/lobe-chat:latest"),
  new SelfHostStackSpec(
   "nextchat",
   "NextChat",
   "ChatGPTNextWeb/NextChat",
   ShCatWebUi,
   false, 1, 2m, 0,
   "1C 2G VPS",
   "极简轻快跨端 Chat WebUI，秒级启动、低内存占用、兼容主流中转 API",
   "docker run -d --name nextchat --restart always -p 3000:3000 -e OPENAI_API_KEY=<YOUR_SECRET_KEY> -e CODE=<YOUR_SECRET_KEY> yidadaa/chatgpt-next-web:latest"),

  // 3. agent_rag (4)
  new SelfHostStackSpec(
   "dify",
   "Dify",
   "langgenius/dify",
   ShCatAgentRag,
   false, 2, 4m, 0,
   "2C 4G VPS",
   "可视化 LLM 应用与 Agent 编排平台，内置 RAG 知识库、工作流与 API 发布",
   "git clone https://github.com/langgenius/dify.git && cd dify/docker && cp .env.example .env && sed -i 's/SECRET_KEY=.*/SECRET_KEY=<YOUR_SECRET_KEY>/' .env && docker compose up -d"),
  new SelfHostStackSpec(
   "n8n",
   "n8n",
   "n8n-io/n8n",
   ShCatAgentRag,
   false, 2, 4m, 0,
   "2C 4G VPS",
   "开源自动化与 AI Agent 工作流引擎，支持 400+ 节点、MCP 与定时任务触发",
   "docker run -d --name n8n --restart always -p 5678:5678 -e N8N_ENCRYPTION_KEY=<YOUR_SECRET_KEY> -e GENERIC_TIMEZONE=Asia/Shanghai -v n8n_data:/home/node/.n8n docker.n8n.io/n8nio/n8n:latest"),
  new SelfHostStackSpec(
   "ragflow",
   "RAGFlow",
   "infiniflow/ragflow",
   ShCatAgentRag,
   false, 4, 16m, 0,
   "4C 16G VPS",
   "基于深度文档解析的企业级 RAG 引擎，擅长复杂 PDF/表格切片与溯源引用",
   "git clone https://github.com/infiniflow/ragflow.git && cd ragflow/docker && sed -i 's/API_KEY=.*/API_KEY=<YOUR_SECRET_KEY>/' .env && docker compose -f docker-compose.yml up -d"),
  new SelfHostStackSpec(
   "anything-llm",
   "AnythingLLM",
   "Mintplex-Labs/anything-llm",
   ShCatAgentRag,
   false, 2, 4m, 0,
   "2C 4G VPS",
   "开箱即用私有文档 RAG 与多工作区 Agent，支持嵌入向量库与网页抓取",
   "docker run -d --name anything-llm --restart always -p 3001:3001 -e STORAGE_DIR=/app/server/storage -e JWT_SECRET=<YOUR_SECRET_KEY> -v anythingllm_storage:/app/server/storage mintplexlabs/anythingllm:latest"),

  // 4. inference (4)
  new SelfHostStackSpec(
   "ollama",
   "Ollama",
   "ollama/ollama",
   ShCatInference,
   true, 4, 16m, 24,
   "24GB GPU (7B-32B Q4)",
   "省心本地大模型推理服务，一行拉取 GGUF 并暴露 OpenAI 兼容推理接口",
   "docker run -d --gpus all --name ollama --restart always -p 11434:11434 -v ollama:/root/.ollama ollama/ollama:latest && docker exec ollama ollama pull qwen2.5:14b"),
  new SelfHostStackSpec(
   "vllm",
   "vLLM",
   "vllm-project/vllm",
   ShCatInference,
   true, 8, 32m, 40,
   "40GB+ GPU (PagedAttention)",
   "生产级高吞吐 LLM 推理框架，支持连续批处理、FP8 量化与多卡张量并行",
   "docker run -d --gpus all --name vllm --restart always -p 8000:8000 -e HUGGING_FACE_HUB_TOKEN=<YOUR_SECRET_KEY> -e VLLM_API_KEY=<YOUR_SECRET_KEY> vllm/vllm-openai:latest --model Qwen/Qwen2.5-32B-Instruct"),
  new SelfHostStackSpec(
   "sglang",
   "SGLang",
   "sgl-project/sglang",
   ShCatInference,
   true, 8, 32m, 48,
   "48GB+ GPU (RadixAttention)",
   "前缀缓存极速推理引擎，擅长长上下文 Agent、结构化 JSON 与 DeepSeek 部署",
   "docker run -d --gpus all --name sglang --restart always -p 30000:30000 -e HF_TOKEN=<YOUR_SECRET_KEY> lmsysorg/sglang:latest python3 -m sglang.launch_server --model-path Qwen/Qwen2.5-32B-Instruct --api-key <YOUR_SECRET_KEY> --host 0.0.0.0 --port 30000"),
  new SelfHostStackSpec(
   "llama-cpp",
   "llama.cpp",
   "ggml-org/llama.cpp",
   ShCatInference,
   true, 4, 16m, 24,
   "24GB GPU / CPU 混合",
   "C++ 极简跨平台 GGUF 推理核心，支持显存与内存混合卸载及 OpenAI Server",
   "docker run -d --gpus all --name llama-server --restart always -p 8080:8080 -e LLAMA_API_KEY=<YOUR_SECRET_KEY> ghcr.io/ggml-org/llama.cpp:server-cuda -hf Qwen/Qwen2.5-14B-Instruct-GGUF:Q4_K_M --port 8080 --host 0.0.0.0")
 };

 static string ShCleanText(string value, int maxLen) {
  if (string.IsNullOrWhiteSpace(value)) return "";
  string cleaned;
  try {
   cleaned = shControlCharRegex.Replace(value, " ").Trim();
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

 static decimal ShRoundClean(decimal value, int decimals) {
  decimal rounded = Math.Round(value, decimals, MidpointRounding.AwayFromZero);
  if (rounded == 0m) return 0m;
  string fmt = decimals <= 2 ? "0.##" : "0.####";
  decimal clean;
  if (decimal.TryParse(rounded.ToString(fmt, CultureInfo.InvariantCulture), NumberStyles.Number, CultureInfo.InvariantCulture, out clean)) {
   return clean;
  }
  return rounded;
 }

 static bool ShTryParseDecimal(object raw, out decimal value) {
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

 static int ShParseInt(object raw, int fallback) {
  if (raw == null) return fallback;
  if (raw is int) return (int)raw;
  if (raw is long) {
   long lv = (long)raw;
   if (lv >= int.MinValue && lv <= int.MaxValue) return (int)lv;
   return fallback;
  }
  decimal dv;
  if (ShTryParseDecimal(raw, out dv)) {
   decimal r = Math.Round(dv, 0, MidpointRounding.AwayFromZero);
   if (r >= int.MinValue && r <= int.MaxValue) return (int)r;
  }
  return fallback;
 }

 static string ShGetDictString(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return "";
  return Convert.ToString(obj, CultureInfo.InvariantCulture) ?? "";
 }

 static string ShSanitizeHttpsUrl(string rawUrl) {
  if (string.IsNullOrWhiteSpace(rawUrl)) return "";
  Uri parsed;
  if (Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out parsed) && IsSafeHttpsUri(parsed)) {
   return parsed.AbsoluteUri;
  }
  return "";
 }

 static string ShNormalizeIsoTimestamp(string raw) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  DateTimeOffset dt;
  if (DateTimeOffset.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt)) {
   return dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  }
  return ShCleanText(raw, 24);
 }

 static bool ShTryReadUsdCnyFromFxFile(string path, out decimal rate) {
  rate = 0m;
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
  try {
   string raw = ReadTextReadOnlyShared(path);
   if (!IsLikelyValidJson(raw)) return false;
   var root = Codec().DeserializeObject(raw) as Dictionary<string, object>;
   if (root == null) return false;

   object topRateObj;
   decimal parsed;
   if (root.TryGetValue("usd_cny", out topRateObj) && ShTryParseDecimal(topRateObj, out parsed)) {
    if (parsed >= SelfHostMinUsdCny && parsed <= SelfHostMaxUsdCny) {
     rate = ShRoundClean(parsed, 4);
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
      if (!string.Equals(ShGetDictString(cur, "code").Trim(), "USD", StringComparison.OrdinalIgnoreCase)) continue;
      object cnyObj;
      if (cur.TryGetValue("cny_per_unit", out cnyObj) && ShTryParseDecimal(cnyObj, out parsed)) {
       if (parsed >= SelfHostMinUsdCny && parsed <= SelfHostMaxUsdCny) {
        rate = ShRoundClean(parsed, 4);
        return true;
       }
      }
      object upcObj;
      decimal upc;
      if (cur.TryGetValue("units_per_cny", out upcObj) && ShTryParseDecimal(upcObj, out upc) && upc > 0.05m) {
       decimal inv = 1m / upc;
       if (inv >= SelfHostMinUsdCny && inv <= SelfHostMaxUsdCny) {
        rate = ShRoundClean(inv, 4);
        return true;
       }
      }
     }
    }
   }
  } catch (Exception) { }
  return false;
 }

 static bool ShTryReadUsdCnyFromSmsFile(string path, out decimal rate) {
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
    var m = shUsdCnyHeadRegex.Match(head);
    decimal parsed;
    if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)) {
     if (parsed >= SelfHostMinUsdCny && parsed <= SelfHostMaxUsdCny) {
      rate = ShRoundClean(parsed, 4);
      return true;
     }
    }
   } catch (RegexMatchTimeoutException) { }
  } catch (Exception) { }
  return false;
 }

 internal static decimal ReadSelfHostUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return SelfHostFallbackUsdCny;
  decimal rate;
  if (ShTryReadUsdCnyFromFxFile(Path.Combine(cacheDir, "live-fx-payment.json"), out rate)) {
   return rate;
  }
  if (ShTryReadUsdCnyFromSmsFile(Path.Combine(cacheDir, "live-sms-prices.json"), out rate)) {
   return rate;
  }
  return SelfHostFallbackUsdCny;
 }

 static List<SelfHostVpsRow> ParseSelfHostVpsRows(string vpsRaw) {
  var list = new List<SelfHostVpsRow>();
  if (string.IsNullOrWhiteSpace(vpsRaw) || !IsLikelyValidJson(vpsRaw)) return list;
  try {
   var root = Codec().DeserializeObject(vpsRaw) as Dictionary<string, object>;
   if (root == null) return list;
   object rowsObj;
   if (!root.TryGetValue("rows", out rowsObj)) return list;
   var rowsList = rowsObj as IList;
   if (rowsList == null) return list;

   for (int i = 0; i < rowsList.Count; i++) {
    var row = rowsList[i] as Dictionary<string, object>;
    if (row == null) continue;
    decimal priceUsd = 0m;
    object priceObj;
    if (!row.TryGetValue("price_usd_month", out priceObj) || !ShTryParseDecimal(priceObj, out priceUsd)) continue;
    if (priceUsd <= 0m || priceUsd > 5000m) continue;

    decimal ramGb = 0m;
    object ramObj;
    if (!row.TryGetValue("ram_gb", out ramObj) || !ShTryParseDecimal(ramObj, out ramGb) || ramGb <= 0m) continue;

    int vcpu = row.ContainsKey("vcpu") ? ShParseInt(row["vcpu"], 0) : 0;
    if (vcpu <= 0) continue;

    string provider = ShCleanText(ShGetDictString(row, "provider"), 40);
    string plan = ShCleanText(ShGetDictString(row, "plan"), 48);
    if (string.IsNullOrEmpty(provider)) continue;

    int termMonths = row.ContainsKey("term_months") ? ShParseInt(row["term_months"], 12) : 12;
    string safeUrl = ShSanitizeHttpsUrl(ShGetDictString(row, "source_url"));

    list.Add(new SelfHostVpsRow {
     Provider = provider,
     Plan = plan,
     PriceUsdMonth = ShRoundClean(priceUsd, 2),
     Vcpu = vcpu,
     RamGb = ShRoundClean(ramGb, 2),
     TermMonths = termMonths > 0 ? termMonths : 12,
     Url = safeUrl
    });
   }
  } catch (Exception) {
   list.Clear();
  }
  return list;
 }

 static SelfHostVpsRow MatchBestVps(List<SelfHostVpsRow> rows, int minVcpu, decimal minRamGb) {
  if (rows == null || rows.Count == 0) return null;
  SelfHostVpsRow best = null;
  for (int i = 0; i < rows.Count; i++) {
   var r = rows[i];
   if (r == null) continue;
   if (r.Vcpu < minVcpu || r.RamGb < minRamGb || r.PriceUsdMonth <= 0m) continue;
   if (best == null
    || r.PriceUsdMonth < best.PriceUsdMonth
    || (r.PriceUsdMonth == best.PriceUsdMonth && r.RamGb > best.RamGb)
    || (r.PriceUsdMonth == best.PriceUsdMonth && r.RamGb == best.RamGb && r.Vcpu > best.Vcpu)
    || (r.PriceUsdMonth == best.PriceUsdMonth && r.RamGb == best.RamGb && r.Vcpu == best.Vcpu && r.TermMonths < best.TermMonths)) {
    best = r;
   }
  }
  return best;
 }

 static void ShUpsertGpuSku(Dictionary<string, SelfHostGpuSku> map, string gpu, int vramGb, decimal cnyHr, string provider) {
  if (string.IsNullOrEmpty(gpu) || vramGb <= 0 || cnyHr <= 0m) return;
  SelfHostGpuSku cur;
  if (!map.TryGetValue(gpu, out cur)) {
   map[gpu] = new SelfHostGpuSku { Gpu = gpu, VramGb = vramGb, MinCnyHr = cnyHr, Provider = provider ?? "" };
   return;
  }
  if (cnyHr < cur.MinCnyHr) {
   cur.MinCnyHr = cnyHr;
   if (!string.IsNullOrEmpty(provider)) cur.Provider = provider;
   if (vramGb > cur.VramGb) cur.VramGb = vramGb;
  }
 }

 static List<SelfHostGpuSku> ParseSelfHostGpuSkus(string gpuRaw) {
  var map = new Dictionary<string, SelfHostGpuSku>(StringComparer.OrdinalIgnoreCase);
  if (string.IsNullOrWhiteSpace(gpuRaw) || !IsLikelyValidJson(gpuRaw)) return new List<SelfHostGpuSku>();
  try {
   var root = Codec().DeserializeObject(gpuRaw) as Dictionary<string, object>;
   if (root == null) return new List<SelfHostGpuSku>();

   object sumObj;
   if (root.TryGetValue("summary_by_gpu", out sumObj)) {
    var sumList = sumObj as IList;
    if (sumList != null) {
     for (int i = 0; i < sumList.Count; i++) {
      var row = sumList[i] as Dictionary<string, object>;
      if (row == null) continue;
      string gpu = ShCleanText(ShGetDictString(row, "gpu"), 40);
      int vramGb = row.ContainsKey("vram_gb") ? ShParseInt(row["vram_gb"], 0) : 0;
      decimal spot = 0m, od = 0m;
      object sObj, oObj;
      if (row.TryGetValue("best_spot_cny_hr", out sObj)) ShTryParseDecimal(sObj, out spot);
      if (row.TryGetValue("best_ondemand_cny_hr", out oObj)) ShTryParseDecimal(oObj, out od);
      decimal best = 0m;
      if (spot > 0m && od > 0m) best = spot < od ? spot : od;
      else if (spot > 0m) best = spot;
      else if (od > 0m) best = od;
      if (string.IsNullOrEmpty(gpu) || vramGb <= 0 || best <= 0m) continue;
      string provider = ShCleanText(ShGetDictString(row, "best_provider"), 32);
      ShUpsertGpuSku(map, gpu, vramGb, ShRoundClean(best, 2), provider);
     }
    }
   }

   object offersObj;
   if (root.TryGetValue("offers", out offersObj)) {
    var offersList = offersObj as IList;
    if (offersList != null) {
     for (int i = 0; i < offersList.Count; i++) {
      var row = offersList[i] as Dictionary<string, object>;
      if (row == null) continue;
      string gpu = ShCleanText(ShGetDictString(row, "gpu"), 40);
      int vramGb = row.ContainsKey("vram_gb") ? ShParseInt(row["vram_gb"], 0) : 0;
      decimal cnyHr = 0m;
      object pObj;
      if (!row.TryGetValue("cny_hr", out pObj) || !ShTryParseDecimal(pObj, out cnyHr) || cnyHr <= 0m) continue;
      if (string.IsNullOrEmpty(gpu) || vramGb <= 0) continue;
      string provider = ShCleanText(ShGetDictString(row, "provider"), 32);
      ShUpsertGpuSku(map, gpu, vramGb, ShRoundClean(cnyHr, 2), provider);
     }
    }
   }
  } catch (Exception) {
   map.Clear();
  }
  return new List<SelfHostGpuSku>(map.Values);
 }

 static SelfHostGpuMatch MatchBestGpu(List<SelfHostGpuSku> skus, int minVramGb) {
  if (minVramGb <= 0) minVramGb = 24;
  SelfHostGpuMatch bestSingle = null;
  SelfHostGpuMatch bestAny = null;

  if (skus != null && skus.Count > 0) {
   for (int i = 0; i < skus.Count; i++) {
    var sku = skus[i];
    if (sku == null || sku.VramGb <= 0 || sku.MinCnyHr <= 0m) continue;
    int chosenCards = 0;
    for (int c = 0; c < shGpuCardCounts.Length; c++) {
     int n = shGpuCardCounts[c];
     if ((long)n * sku.VramGb >= minVramGb) {
      chosenCards = n;
      break;
     }
    }
    if (chosenCards <= 0) continue;

    decimal totalCost = ShRoundClean(sku.MinCnyHr * chosenCards, 2);
    int totalVram = chosenCards * sku.VramGb;
    string setup = chosenCards.ToString(CultureInfo.InvariantCulture) + "x " + sku.Gpu;
    var cand = new SelfHostGpuMatch {
     Setup = ShCleanText(setup, 40),
     CnyHr = totalCost,
     Provider = ShCleanText(sku.Provider, 32),
     Cards = chosenCards,
     TotalVramGb = totalVram
    };

    if (chosenCards == 1) {
     if (bestSingle == null
      || cand.CnyHr < bestSingle.CnyHr
      || (cand.CnyHr == bestSingle.CnyHr && cand.TotalVramGb > bestSingle.TotalVramGb)) {
      bestSingle = cand;
     }
    }
    if (bestAny == null
     || cand.CnyHr < bestAny.CnyHr
     || (cand.CnyHr == bestAny.CnyHr && cand.Cards < bestAny.Cards)
     || (cand.CnyHr == bestAny.CnyHr && cand.Cards == bestAny.Cards && cand.TotalVramGb > bestAny.TotalVramGb)) {
     bestAny = cand;
    }
   }
  }

  if (bestSingle != null) return bestSingle;
  if (bestAny != null) return bestAny;

  return new SelfHostGpuMatch {
   Setup = "1x " + minVramGb.ToString(CultureInfo.InvariantCulture) + "GB GPU",
   CnyHr = 0m,
   Provider = "",
   Cards = 1,
   TotalVramGb = minVramGb
  };
 }

 static bool IsRollingTag(string tag) {
  if (string.IsNullOrWhiteSpace(tag)) return true;
  try {
   return shRollingTagRegex.IsMatch(tag.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static string ExtractReleaseVersion(string releaseUrl, string entryId, string entryTitle) {
  if (!string.IsNullOrEmpty(releaseUrl)) {
   try {
    var m = shReleaseTagUrlRegex.Match(releaseUrl);
    if (m.Success) {
     string rawTag = m.Groups[1].Value;
     try { rawTag = Uri.UnescapeDataString(rawTag); } catch (Exception) { }
     string cleaned = ShCleanText(rawTag, 36);
     if (!string.IsNullOrEmpty(cleaned)) return cleaned;
    }
   } catch (RegexMatchTimeoutException) { }
  }
  if (!string.IsNullOrEmpty(entryId)) {
   try {
    var m = shAtomIdTagRegex.Match(entryId);
    if (m.Success) {
     string cleaned = ShCleanText(m.Groups[1].Value, 36);
     if (!string.IsNullOrEmpty(cleaned)) return cleaned;
    }
   } catch (RegexMatchTimeoutException) { }
  }
  return ShCleanText(entryTitle, 36);
 }

 internal static SelfHostReleaseInfo ParseGitHubReleaseAtom(string xmlRaw, string fallbackRepo) {
  var result = new SelfHostReleaseInfo { Ok = false, Version = "", ReleasedAt = "", ReleaseUrl = "" };
  if (string.IsNullOrWhiteSpace(xmlRaw)) return result;

  try {
   var settings = new XmlReaderSettings {
    DtdProcessing = DtdProcessing.Prohibit,
    XmlResolver = null,
    MaxCharactersInDocument = 8000000,
    IgnoreComments = true,
    IgnoreWhitespace = true
   };

   SelfHostReleaseInfo firstCandidate = null;
   SelfHostReleaseInfo preferredCandidate = null;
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

      string safeLink = ShSanitizeHttpsUrl(linkHref);
      if (string.IsNullOrEmpty(safeLink) && !string.IsNullOrEmpty(fallbackRepo)) {
       safeLink = ShSanitizeHttpsUrl("https://github.com/" + fallbackRepo + "/releases");
      }
      string version = ExtractReleaseVersion(safeLink, entryId, title);
      string normDate = ShNormalizeIsoTimestamp(updated);

      if (!string.IsNullOrEmpty(version)) {
       var cand = new SelfHostReleaseInfo {
        Ok = true,
        Version = version,
        ReleasedAt = normDate,
        ReleaseUrl = safeLink
       };
       if (firstCandidate == null) firstCandidate = cand;
       if (preferredCandidate == null && !IsRollingTag(version)) {
        preferredCandidate = cand;
        break;
       }
      }
      if (entriesSeen >= 6) break;
     }
    }
   }

   if (preferredCandidate != null) return preferredCandidate;
   if (firstCandidate != null) return firstCandidate;
  } catch (Exception) { }

  return result;
 }

 static Dictionary<string, SelfHostReleaseInfo> ParseExistingSelfHostCache(string existingRaw) {
  var map = new Dictionary<string, SelfHostReleaseInfo>(32, StringComparer.OrdinalIgnoreCase);
  if (string.IsNullOrWhiteSpace(existingRaw) || !IsLikelyValidJson(existingRaw)) return map;
  try {
   var root = Codec().DeserializeObject(existingRaw) as Dictionary<string, object>;
   if (root == null) return map;
   object itemsObj;
   if (!root.TryGetValue("items", out itemsObj)) return map;
   var list = itemsObj as IList;
   if (list == null) return map;

   for (int i = 0; i < list.Count; i++) {
    var row = list[i] as Dictionary<string, object>;
    if (row == null) continue;
    string id = ShCleanText(ShGetDictString(row, "id"), 40);
    if (string.IsNullOrEmpty(id)) continue;
    string ver = ShCleanText(ShGetDictString(row, "latest_version"), 36);
    string relAt = ShNormalizeIsoTimestamp(ShGetDictString(row, "released_at"));
    string relUrl = ShSanitizeHttpsUrl(ShGetDictString(row, "release_url"));
    if (!string.IsNullOrEmpty(ver) || !string.IsNullOrEmpty(relAt)) {
     map[id] = new SelfHostReleaseInfo {
      Ok = false,
      Version = ver,
      ReleasedAt = relAt,
      ReleaseUrl = relUrl
     };
    }
   }
  } catch (Exception) {
   map.Clear();
  }
  return map;
 }

 internal static string BuildSelfHostStackRadarJson(
  Dictionary<string, SelfHostReleaseInfo> liveReleases,
  string vpsPricesRaw,
  string gpuPricesRaw,
  string existingCacheRaw,
  decimal usdCny) {
  var priorMap = ParseExistingSelfHostCache(existingCacheRaw);
  var vpsRows = ParseSelfHostVpsRows(vpsPricesRaw);
  var gpuSkus = ParseSelfHostGpuSkus(gpuPricesRaw);

  decimal safeFx = (usdCny >= SelfHostMinUsdCny && usdCny <= SelfHostMaxUsdCny)
   ? ShRoundClean(usdCny, 4)
   : SelfHostFallbackUsdCny;

  int okCount = 0;
  if (liveReleases != null) {
   for (int i = 0; i < selfHostStackSpecs.Length; i++) {
    SelfHostReleaseInfo info;
    if (liveReleases.TryGetValue(selfHostStackSpecs[i].Id, out info) && info != null && info.Ok) {
     okCount++;
    }
   }
  }

  // If every live Atom fetch failed and we already have a valid prior cache, preserve the prior cache unchanged.
  if (okCount == 0 && priorMap.Count > 0) {
   return null;
  }

  var items = new List<SelfHostStackItem>(selfHostStackSpecs.Length);
  int gpuCount = 0;
  int cpuCount = 0;
  int catGateway = 0;
  int catWebUi = 0;
  int catAgentRag = 0;
  int catInference = 0;

  for (int i = 0; i < selfHostStackSpecs.Length; i++) {
   var spec = selfHostStackSpecs[i];
   string repoUrl = ShSanitizeHttpsUrl("https://github.com/" + spec.Repo);
   string defaultRelUrl = ShSanitizeHttpsUrl("https://github.com/" + spec.Repo + "/releases");

   SelfHostReleaseInfo live = null;
   if (liveReleases != null) liveReleases.TryGetValue(spec.Id, out live);
   SelfHostReleaseInfo prior = null;
   priorMap.TryGetValue(spec.Id, out prior);

   bool liveOk = live != null && live.Ok;
   string latestVer = "";
   string releasedAt = "";
   string releaseUrl = defaultRelUrl;

   if (liveOk) {
    latestVer = ShCleanText(live.Version, 36);
    releasedAt = ShNormalizeIsoTimestamp(live.ReleasedAt);
    string candidateUrl = ShSanitizeHttpsUrl(live.ReleaseUrl);
    if (!string.IsNullOrEmpty(candidateUrl)) releaseUrl = candidateUrl;
   } else if (prior != null) {
    latestVer = ShCleanText(prior.Version, 36);
    releasedAt = ShNormalizeIsoTimestamp(prior.ReleasedAt);
    string candidateUrl = ShSanitizeHttpsUrl(prior.ReleaseUrl);
    if (!string.IsNullOrEmpty(candidateUrl)) releaseUrl = candidateUrl;
   }

   string bestVpsProvider = "";
   string bestVpsPlan = "";
   decimal bestVpsCnyMo = 0m;
   string bestVpsUrl = "";
   string bestGpuSetup = "";
   decimal bestGpuCnyHr = 0m;
   string bestGpuProvider = "";

   if (spec.NeedsGpu) {
    gpuCount++;
    var gpuMatch = MatchBestGpu(gpuSkus, spec.MinVramGb);
    bestGpuSetup = gpuMatch.Setup;
    bestGpuCnyHr = gpuMatch.CnyHr;
    bestGpuProvider = gpuMatch.Provider;
   } else {
    cpuCount++;
    var vpsMatch = MatchBestVps(vpsRows, spec.MinVcpu, spec.MinRamGb);
    if (vpsMatch != null) {
     bestVpsProvider = vpsMatch.Provider;
     bestVpsPlan = vpsMatch.Plan;
     bestVpsCnyMo = ShRoundClean(vpsMatch.PriceUsdMonth * safeFx, 2);
     bestVpsUrl = vpsMatch.Url;
    }
   }

   if (string.Equals(spec.Category, ShCatGateway, StringComparison.Ordinal)) catGateway++;
   else if (string.Equals(spec.Category, ShCatWebUi, StringComparison.Ordinal)) catWebUi++;
   else if (string.Equals(spec.Category, ShCatAgentRag, StringComparison.Ordinal)) catAgentRag++;
   else if (string.Equals(spec.Category, ShCatInference, StringComparison.Ordinal)) catInference++;

   items.Add(new SelfHostStackItem {
    id = spec.Id,
    name = spec.Name,
    repo = spec.Repo,
    category = spec.Category,
    needs_gpu = spec.NeedsGpu,
    min_vcpu = spec.MinVcpu,
    min_ram_gb = spec.MinRamGb,
    min_vram_gb = spec.MinVramGb,
    hw_label = spec.HwLabel,
    use_case_cn = spec.UseCaseCn,
    latest_version = latestVer,
    released_at = releasedAt,
    release_url = releaseUrl,
    repo_url = repoUrl,
    live_ok = liveOk,
    best_vps_provider = bestVpsProvider,
    best_vps_plan = bestVpsPlan,
    best_vps_cny_mo = bestVpsCnyMo,
    best_vps_url = bestVpsUrl,
    best_gpu_setup = bestGpuSetup,
    best_gpu_cny_hr = bestGpuCnyHr,
    best_gpu_provider = bestGpuProvider,
    docker_cmd = spec.DockerCmd
   });
  }

  var payload = new SelfHostStackRadarPayload {
   updated_at = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
   usd_cny = safeFx,
   summary = new SelfHostStackSummary {
    total = items.Count,
    ok_count = okCount,
    gpu_count = gpuCount,
    cpu_count = cpuCount,
    categories = new SelfHostStackCategories {
     gateway = catGateway,
     webui = catWebUi,
     agent_rag = catAgentRag,
     inference = catInference
    }
   },
   items = items
  };

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  if (utf8NoBom.GetByteCount(serialized) > SelfHostMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].use_case_cn = ShCleanText(payload.items[i].use_case_cn, 38);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > SelfHostMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].use_case_cn = ShCleanText(payload.items[i].use_case_cn, 24);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > SelfHostMaxPayloadBytes) {
   return null;
  }

  return serialized;
 }

 static async Task<string> ReadSelfHostBoundedStringAsync(HttpResponseMessage resp, int maxBytes, CancellationToken ct) {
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

 static async Task<string> FetchSelfHostAtomAsync(HttpClient primary, HttpClient fallback, string url) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(SelfHostSourceTimeoutSeconds))) {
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
        attemptCts.CancelAfter(TimeSpan.FromSeconds(SelfHostPrimaryAttemptSeconds));
       }
       using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, "application/atom+xml,application/xml,text/xml;q=0.9,*/*;q=0.8", attemptCts.Token)) {
        if (!resp.IsSuccessStatusCode) {
         if (hasFallback) continue;
         return null;
        }
        return await ReadSelfHostBoundedStringAsync(resp, SelfHostMaxResponseBytes, attemptCts.Token);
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

 static string ReadSelfHostOptionalFile(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   string content = ReadTextReadOnlyShared(path);
   return IsLikelyValidJson(content) ? content : null;
  } catch (Exception) {
   return null;
  }
 }

 internal static async Task<string> BuildSelfHostStackRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  string vpsRaw = null;
  string gpuRaw = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = ReadSelfHostOptionalFile(Path.Combine(cacheDir, "live-selfhost-stacks.json"));
   vpsRaw = ReadSelfHostOptionalFile(Path.Combine(cacheDir, "live-vps-prices.json"));
   gpuRaw = ReadSelfHostOptionalFile(Path.Combine(cacheDir, "live-gpu-prices.json"));
  }
  decimal usdCny = ReadSelfHostUsdCny(cacheDir);

  var liveReleases = new Dictionary<string, SelfHostReleaseInfo>(selfHostStackSpecs.Length, StringComparer.OrdinalIgnoreCase);
  var relLock = new object();

  using (var gate = new SemaphoreSlim(SelfHostConcurrency, SelfHostConcurrency)) {
   var tasks = new List<Task>(selfHostStackSpecs.Length);
   for (int i = 0; i < selfHostStackSpecs.Length; i++) {
    var spec = selfHostStackSpecs[i];
    tasks.Add(RunThrottledAsync(gate, async () => {
     string atomUrl = "https://github.com/" + spec.Repo + "/releases.atom";
     string xmlRaw = await FetchSelfHostAtomAsync(primary, fallback, atomUrl);
     if (string.IsNullOrWhiteSpace(xmlRaw)) return;
     var parsed = await Task.Run(() => ParseGitHubReleaseAtom(xmlRaw, spec.Repo));
     if (parsed != null && parsed.Ok) {
      lock (relLock) {
       liveReleases[spec.Id] = parsed;
      }
     }
    }));
   }
   await Task.WhenAll(tasks);
  }

  return await Task.Run(() => BuildSelfHostStackRadarJson(liveReleases, vpsRaw, gpuRaw, existingRaw, usdCny));
 }

 internal static void SaveSelfHostStackRadarCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid selfhost stack radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > SelfHostMaxPayloadBytes) {
   throw new InvalidDataException("Selfhost stack radar cache exceeds 28 KB limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  Directory.CreateDirectory(cacheDir);
  string livePath = Path.Combine(cacheDir, "live-selfhost-stacks.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncSelfHostStackRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-selfhost-stacks.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, SelfHostStackRadarTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["selfhost-stacks.jsonState"] = "ok";
    data["selfhost-stacks.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm");
   }
   return;
  }

  try {
   string payload = await BuildSelfHostStackRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > SelfHostMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["selfhost-stacks.jsonState"] = "error"; }
    }
    return;
   }
   SaveLiveCache("selfhost-stacks.json", payload);
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["selfhost-stacks.jsonState"] = "error"; }
   }
  }
 }
}
