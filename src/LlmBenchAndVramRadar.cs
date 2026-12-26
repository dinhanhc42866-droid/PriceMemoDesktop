using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

partial class PriceMemoLive {
 internal static readonly TimeSpan LlmBenchRadarTtl = TimeSpan.FromMinutes(240);

 const string AiderPolyglotYamlUrl = "https://raw.githubusercontent.com/Aider-AI/aider/main/aider/website/_data/polyglot_leaderboard.yml";
 const decimal LlmBenchFallbackUsdCny = 7.25m;
 const int LlmBenchMaxLeaderboard = 65;
 const int LlmBenchMaxPayloadBytes = 38 * 1024;
 const int LlmBenchFetchTimeoutMs = 12000;
 const string LlmBenchSourceAider = "aider_polyglot";
 const string LlmBenchSourceCurated = "curated_2026";
 const string LlmBenchTierValueKing = "性价比天花板";
 const string LlmBenchTierMainstream = "主力推荐";
 const string LlmBenchTierLuxury = "旗舰高奢";

 static readonly TimeSpan lbRegexTimeout = TimeSpan.FromMilliseconds(500);
 static readonly Regex lbYamlItemStartRegex = new Regex(@"^\s*-\s+(?:([A-Za-z0-9_]+)\s*:\s*(.*))?$", RegexOptions.Compiled, lbRegexTimeout);
 static readonly Regex lbYamlBareDashRegex = new Regex(@"^\s*-\s*$", RegexOptions.Compiled, lbRegexTimeout);
 static readonly Regex lbYamlKvRegex = new Regex(@"^\s+([A-Za-z0-9_]+)\s*:\s*(.*)$", RegexOptions.Compiled, lbRegexTimeout);
 static readonly Regex lbParensRegex = new Regex(@"\([^)]*\)", RegexOptions.Compiled, lbRegexTimeout);
 static readonly Regex lbDateSuffixRegex = new Regex(@"(?:[-_\s](?:20\d{2}[-_]\d{2}[-_]\d{2}|20\d{6}|\d{2}[-_]20\d{2}|\d{2}[-_]\d{2}))+$", RegexOptions.Compiled, lbRegexTimeout);
 static readonly Regex lbTrailingTagRegex = new Regex(@"(?i)(?:[\s,_-]+(?:diff-fenced|udiff|diff|whole|architect|quality|beta|preview))+$", RegexOptions.Compiled, lbRegexTimeout);
 static readonly Regex lbClaudeDashVerRegex = new Regex(@"(?i)\b(claude)[-\s]+(\d+)[-\s]+(\d+)(?=[-\s]|$)", RegexOptions.Compiled, lbRegexTimeout);
 static readonly Regex lbQwenSpaceVerRegex = new Regex(@"(?i)\b(qwen)[-\s]+(\d+(?:\.\d+)?)(?=[-\s]|$)", RegexOptions.Compiled, lbRegexTimeout);
 static readonly Regex lbNonAlnumSepRegex = new Regex(@"[^a-z0-9.+]+", RegexOptions.Compiled, lbRegexTimeout);
 static readonly Regex lbMultiDashRegex = new Regex(@"-{2,}", RegexOptions.Compiled, lbRegexTimeout);

 public sealed class LlmBenchSourceStatus {
  public bool ok { get; set; }
  public int count { get; set; }
 }

 public sealed class LlmCodingBenchItem {
  public int rank { get; set; }
  public string model { get; set; }
  public string model_id { get; set; }
  public string vendor { get; set; }
  public decimal pass_rate { get; set; }
  public string edit_format { get; set; }
  public decimal total_cost_usd { get; set; }
  public decimal blended_usd_1m { get; set; }
  public string value_tier { get; set; }
  public string source { get; set; }
  public string date { get; set; }
 }

 public sealed class LlmVramMatrixItem {
  public string id { get; set; }
  public string name { get; set; }
  public string vendor { get; set; }
  public decimal params_b { get; set; }
  public decimal active_b { get; set; }
  public int q4_vram_gb { get; set; }
  public int fp8_vram_gb { get; set; }
  public int bf16_vram_gb { get; set; }
  public string rec_q4_setup { get; set; }
  public string rec_fp8_setup { get; set; }
  public decimal min_q4_cny_hr { get; set; }
  public decimal min_fp8_cny_hr { get; set; }
  public string best_gpu_provider { get; set; }
 }

 public sealed class LlmBenchRadarPayload {
  public string updated_at { get; set; }
  public decimal usd_cny { get; set; }
  public Dictionary<string, LlmBenchSourceStatus> sources { get; set; }
  public List<LlmCodingBenchItem> coding_leaderboard { get; set; }
  public List<LlmVramMatrixItem> vram_matrix { get; set; }
 }

 sealed class LlmBenchCuratedSpec {
  public string Model;
  public string PreferredModelId;
  public string Vendor;
  public decimal PassRate;
  public string EditFormat;
  public decimal TotalCostUsd;
  public string Date;
  public LlmBenchCuratedSpec(
   string model,
   string preferredModelId,
   string vendor,
   decimal passRate,
   string editFormat,
   decimal totalCostUsd,
   string date) {
   Model = model;
   PreferredModelId = preferredModelId;
   Vendor = vendor;
   PassRate = passRate;
   EditFormat = editFormat;
   TotalCostUsd = totalCostUsd;
   Date = date;
  }
 }

 sealed class LlmBenchRadarRef {
  public string ModelId;
  public string Vendor;
  public decimal BlendedUsd1m;
 }

 sealed class LlmVramModelSpec {
  public string Id;
  public string Name;
  public string Vendor;
  public decimal ParamsB;
  public decimal ActiveB;
  public int Q4VramGb;
  public int Fp8VramGb;
  public int Bf16VramGb;
  public LlmVramModelSpec(
   string id,
   string name,
   string vendor,
   decimal paramsB,
   decimal activeB,
   int q4VramGb,
   int fp8VramGb,
   int bf16VramGb) {
   Id = id;
   Name = name;
   Vendor = vendor;
   ParamsB = paramsB;
   ActiveB = activeB;
   Q4VramGb = q4VramGb;
   Fp8VramGb = fp8VramGb;
   Bf16VramGb = bf16VramGb;
  }
 }

 sealed class LlmGpuSkuPrice {
  public string Gpu;
  public int VramGb;
  public decimal MinCnyHr;
  public string Provider;
 }

 sealed class LlmGpuSetupChoice {
  public string Setup;
  public decimal TotalCnyHr;
  public string Provider;
  public int Cards;
  public int TotalVramGb;
 }

 static readonly LlmBenchCuratedSpec[] lbCurated2026Models = {
  new LlmBenchCuratedSpec("Claude Opus 4.6", "anthropic/claude-opus-4.6", "Anthropic", 89.5m, "diff", 52.00m, "2026-06-01"),
  new LlmBenchCuratedSpec("GPT-5.4", "openai/gpt-5.4", "OpenAI", 89.0m, "diff", 32.50m, "2026-06-01"),
  new LlmBenchCuratedSpec("Gemini 3.1 Pro Preview", "google/gemini-3.1-pro-preview", "Google", 85.2m, "diff-fenced", 24.80m, "2026-06-01"),
  new LlmBenchCuratedSpec("Claude Sonnet 4.6", "anthropic/claude-sonnet-4.6", "Anthropic", 84.5m, "diff", 28.40m, "2026-06-01"),
  new LlmBenchCuratedSpec("o3", "openai/o3", "OpenAI", 81.3m, "diff", 21.23m, "2025-06-25"),
  new LlmBenchCuratedSpec("DeepSeek-V3.2", "deepseek/deepseek-v3.2", "DeepSeek", 77.8m, "diff", 1.35m, "2026-03-01"),
  new LlmBenchCuratedSpec("GLM-5", "z-ai/glm-5", "Zhipu", 76.4m, "diff", 3.80m, "2026-04-01"),
  new LlmBenchCuratedSpec("Kimi K2.5", "moonshotai/kimi-k2.5", "Moonshot", 72.5m, "diff", 4.10m, "2026-05-01"),
  new LlmBenchCuratedSpec("o4-mini", "openai/o4-mini", "OpenAI", 72.0m, "diff", 19.64m, "2025-04-16"),
  new LlmBenchCuratedSpec("DeepSeek-R1", "deepseek/deepseek-r1-0528", "DeepSeek", 71.4m, "diff", 4.80m, "2025-06-06"),
  new LlmBenchCuratedSpec("MiniMax M2.5", "minimax/minimax-m2.5", "MiniMax", 68.5m, "diff", 2.10m, "2026-05-01"),
  new LlmBenchCuratedSpec("Qwen3-235B-A22B", "qwen/qwen3-235b-a22b", "Qwen", 59.6m, "diff", 1.50m, "2025-05-09")
 };

 static readonly Dictionary<string, string> lbModelIdAliases = BuildLlmBenchModelIdAliases();

 static readonly LlmVramModelSpec[] lbVramModelSpecs = {
  new LlmVramModelSpec("deepseek-v3.2-r1", "DeepSeek-V3.2 / R1 (671B MoE)", "DeepSeek", 671m, 37m, 400, 720, 1400),
  new LlmVramModelSpec("qwen3-235b-a22b", "Qwen3-235B-A22B", "Qwen", 235m, 22m, 145, 255, 495),
  new LlmVramModelSpec("qwen3-32b", "Qwen3-32B", "Qwen", 32.8m, 32.8m, 22, 38, 72),
  new LlmVramModelSpec("qwen2.5-coder-32b", "Qwen2.5-Coder-32B", "Qwen", 32.5m, 32.5m, 22, 38, 72),
  new LlmVramModelSpec("qwq-32b", "QwQ-32B", "Qwen", 32.5m, 32.5m, 22, 38, 72),
  new LlmVramModelSpec("qwen3-14b", "Qwen3-14B", "Qwen", 14.8m, 14.8m, 11, 18, 33),
  new LlmVramModelSpec("qwen3-8b", "Qwen3-8B", "Qwen", 8.2m, 8.2m, 6, 11, 19),
  new LlmVramModelSpec("llama-4-maverick-17b-128e", "Llama-4-Maverick-17B-128E", "Meta", 400m, 17m, 245, 430, 840),
  new LlmVramModelSpec("llama-4-scout-17b-16e", "Llama-4-Scout-17B-16E", "Meta", 109m, 17m, 68, 120, 235),
  new LlmVramModelSpec("llama-3.3-70b", "Llama-3.3-70B", "Meta", 70.6m, 70.6m, 44, 78, 152),
  new LlmVramModelSpec("gemma-3-27b", "Gemma-3-27B", "Google", 27m, 27m, 19, 32, 60),
  new LlmVramModelSpec("gemma-3-12b", "Gemma-3-12B", "Google", 12m, 12m, 9, 15, 28),
  new LlmVramModelSpec("glm-4-32b", "GLM-4-32B", "Zhipu", 32m, 32m, 22, 38, 72),
  new LlmVramModelSpec("mistral-large-2-123b", "Mistral-Large-2-123B", "Mistral", 123m, 123m, 76, 135, 265),
  new LlmVramModelSpec("mistral-small-3.1-24b", "Mistral-Small-3.1-24B", "Mistral", 24m, 24m, 17, 29, 54),
  new LlmVramModelSpec("devstral-small-24b", "Devstral-Small-24B", "Mistral", 24m, 24m, 17, 29, 54),
  new LlmVramModelSpec("phi-4-14b", "Phi-4-14B", "Microsoft", 14m, 14m, 10, 17, 32),
  new LlmVramModelSpec("minimax-text-01", "MiniMax-Text-01", "MiniMax", 456m, 45.9m, 280, 495, 960)
 };

 static readonly int[] lbSingleNodeGpuCounts = { 1, 2, 4, 8 };
 static readonly int[] lbMultiNodeGpuCounts = { 16, 32, 64 };

 static Dictionary<string, string> BuildLlmBenchModelIdAliases() {
  var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
  map["deepseek-r1"] = "deepseek/deepseek-r1-0528";
  map["deepseek-v3"] = "deepseek/deepseek-chat";
  map["deepseek-v3.2"] = "deepseek/deepseek-v3.2";
  map["deepseek-v3.2-exp"] = "deepseek/deepseek-v3.2-exp";
  map["gpt-5.4"] = "openai/gpt-5.4";
  map["gpt-5"] = "openai/gpt-5";
  map["gpt-4.1"] = "openai/gpt-4.1";
  map["gpt-4o"] = "openai/gpt-4o";
  map["o3"] = "openai/o3";
  map["o4-mini"] = "openai/o4-mini";
  map["claude-opus-4.6"] = "anthropic/claude-opus-4.6";
  map["claude-sonnet-4.6"] = "anthropic/claude-sonnet-4.6";
  map["gemini-3.1-pro"] = "google/gemini-3.1-pro-preview";
  map["gemini-2.5-flash"] = "google/gemini-2.5-flash";
  map["gemini-2.5-pro"] = "google/gemini-2.5-pro";
  map["glm-5"] = "z-ai/glm-5";
  map["glm-4.7"] = "z-ai/glm-4.7";
  map["grok-3"] = "x-ai/grok-3";
  map["grok-3-mini"] = "x-ai/grok-3-mini";
  map["llama-4-maverick"] = "meta-llama/llama-4-maverick";
  map["llama-4-scout"] = "meta-llama/llama-4-scout";
  map["llama-3.3-70b"] = "meta-llama/llama-3.3-70b-instruct";
  map["command-a"] = "cohere/command-a";
  map["kimi-k2.5"] = "moonshotai/kimi-k2.5";
  map["minimax-m2.5"] = "minimax/minimax-m2.5";
  return map;
 }

 static decimal NormalizeLlmBenchDecimal(decimal value, int decimals) {
  decimal rounded = Math.Round(value, decimals, MidpointRounding.AwayFromZero);
  if (rounded == 0m) return 0m;
  string fmt = decimals == 1 ? "0.#" : (decimals == 2 ? "0.##" : "0.####");
  decimal clean;
  if (decimal.TryParse(rounded.ToString(fmt, CultureInfo.InvariantCulture), NumberStyles.Number, CultureInfo.InvariantCulture, out clean)) {
   return clean;
  }
  return rounded;
 }

 static string TrimLlmBenchString(string value, int maxLen) {
  if (string.IsNullOrWhiteSpace(value)) return "";
  string s = value.Trim();
  if (maxLen > 0 && s.Length > maxLen) {
   int cut = maxLen;
   if (cut > 0 && char.IsHighSurrogate(s[cut - 1])) cut--;
   return s.Substring(0, cut);
  }
  return s;
 }

 static string CleanYamlScalar(string raw) {
  if (string.IsNullOrEmpty(raw)) return "";
  string s = raw.Trim();
  if (s.Length == 0) return "";
  if ((s[0] == '"' || s[0] == '\'') && s.Length >= 2) {
   char quote = s[0];
   int endIdx = -1;
   for (int i = 1; i < s.Length; i++) {
    if (quote == '"' && s[i] == '\\' && i + 1 < s.Length) {
     i++;
     continue;
    }
    if (s[i] == quote) {
     endIdx = i;
     break;
    }
   }
   if (endIdx > 0) {
    string inner = s.Substring(1, endIdx - 1);
    if (quote == '"') {
     inner = inner.Replace("\\\"", "\"").Replace("\\\\", "\\");
    } else {
     inner = inner.Replace("''", "'");
    }
    return inner.Trim();
   }
  }
  int hashIdx = s.IndexOf('#');
  if (hashIdx == 0) return "";
  while (hashIdx > 0) {
   if (char.IsWhiteSpace(s[hashIdx - 1])) {
    s = s.Substring(0, hashIdx).Trim();
    break;
   }
   hashIdx = s.IndexOf('#', hashIdx + 1);
  }
  if (string.Equals(s, "null", StringComparison.OrdinalIgnoreCase) || s == "~") return "";
  return s;
 }

 static string NormalizeSingleCodingModelKey(string rawName) {
  if (string.IsNullOrWhiteSpace(rawName)) return "";
  string s = rawName.Trim();
  int slashIdx = s.IndexOf('/');
  if (slashIdx > 0 && slashIdx + 1 < s.Length) {
   s = s.Substring(slashIdx + 1);
  }
  int colonIdx = s.IndexOf(':');
  if (colonIdx > 0 && colonIdx + 1 < s.Length) {
   string left = s.Substring(0, colonIdx).Trim();
   if (left.IndexOf(' ') < 0 || left.Length <= 18) {
    s = s.Substring(colonIdx + 1).Trim();
   }
  }
  int commaIdx = s.IndexOf(',');
  if (commaIdx > 0) {
   s = s.Substring(0, commaIdx);
  }
  try {
   s = lbParensRegex.Replace(s, " ").Trim();
   for (int pass = 0; pass < 3; pass++) {
    string next = lbDateSuffixRegex.Replace(s, "").Trim();
    next = lbTrailingTagRegex.Replace(next, "").Trim();
    if (string.Equals(next, s, StringComparison.Ordinal)) break;
    s = next;
   }
   s = lbClaudeDashVerRegex.Replace(s, "$1-$2.$3");
   s = lbQwenSpaceVerRegex.Replace(s, "$1$2");
   s = s.ToLowerInvariant();
   s = lbNonAlnumSepRegex.Replace(s, "-");
   s = lbMultiDashRegex.Replace(s, "-").Trim('-');
  } catch (RegexMatchTimeoutException) {
   s = s.ToLowerInvariant().Replace(' ', '-').Trim('-');
  }
  if (s == "deepseek-chat-v3") return "deepseek-v3";
  if (s == "deepseek-chat-v2.5") return "deepseek-v2.5";
  if (s == "llama-3.3-70b-instruct") return "llama-3.3-70b";
  if (s == "o4-mini-high") return "o4-mini";
  return s;
 }

 internal static string NormalizeCodingModelKey(string rawName) {
  if (string.IsNullOrWhiteSpace(rawName)) return "";
  if (rawName.IndexOf('+') >= 0) {
   string[] parts = rawName.Split('+');
   var normParts = new List<string>(parts.Length);
   for (int i = 0; i < parts.Length; i++) {
    string np = NormalizeSingleCodingModelKey(parts[i]);
    if (!string.IsNullOrEmpty(np)) normParts.Add(np);
   }
   return string.Join("+", normParts.ToArray());
  }
  return NormalizeSingleCodingModelKey(rawName);
 }

 static string InferCodingModelVendor(string modelName, string modelId) {
  if (!string.IsNullOrEmpty(modelId)) {
   int slash = modelId.IndexOf('/');
   if (slash > 0) {
    string prefix = modelId.Substring(0, slash);
    ModelRadarVendorSpec spec;
    if (mrVendorByPrefix.TryGetValue(prefix, out spec)) {
     return spec.DisplayName;
    }
   }
  }
  string lower = (modelName ?? "").Trim().ToLowerInvariant();
  if (lower.Length == 0) return "Community";
  if (lower.IndexOf('+') >= 0) {
   string firstPart = lower.Split('+')[0].Trim();
   if (firstPart.Length > 0) lower = firstPart;
  }
  if (lower.Contains("claude")) return "Anthropic";
  if (lower.Contains("gpt") || lower.Contains("chatgpt") || lower.StartsWith("o1") || lower.StartsWith("o3") || lower.StartsWith("o4")) return "OpenAI";
  if (lower.Contains("gemini") || lower.Contains("gemma")) return "Google";
  if (lower.Contains("deepseek")) return "DeepSeek";
  if (lower.Contains("qwen") || lower.Contains("qwq")) return "Qwen";
  if (lower.Contains("glm")) return "Zhipu";
  if (lower.Contains("kimi")) return "Moonshot";
  if (lower.Contains("minimax")) return "MiniMax";
  if (lower.Contains("grok")) return "xAI";
  if (lower.Contains("llama")) return "Meta";
  if (lower.Contains("mistral") || lower.Contains("codestral") || lower.Contains("devstral") || lower.Contains("pixtral")) return "Mistral";
  if (lower.Contains("command-")) return "Cohere";
  if (lower.Contains("phi-")) return "Microsoft";
  if (lower.StartsWith("yi-") || lower.Contains("yi lightning")) return "01.AI";
  if (lower.Contains("openhands")) return "OpenHands";
  return "Community";
 }

 static bool LooksLikeYamlLeaderboard(string raw) {
  if (string.IsNullOrWhiteSpace(raw)) return false;
  int start = 0;
  while (start < raw.Length && (char.IsWhiteSpace(raw[start]) || raw[start] == '\uFEFF')) start++;
  if (start >= raw.Length) return false;
  int headLen = Math.Min(256, raw.Length - start);
  string head = raw.Substring(start, headLen);
  if (head.StartsWith("<!DOCTYPE", StringComparison.OrdinalIgnoreCase)
   || head.StartsWith("<html", StringComparison.OrdinalIgnoreCase)
   || head.StartsWith("{", StringComparison.Ordinal)) {
   return false;
  }
  return raw.IndexOf("model:", StringComparison.OrdinalIgnoreCase) >= 0
   && (raw.IndexOf("pass_rate_2:", StringComparison.OrdinalIgnoreCase) >= 0
    || raw.IndexOf("pass_rate_1:", StringComparison.OrdinalIgnoreCase) >= 0);
 }

 static void CommitAiderYamlRecord(
  Dictionary<string, string> fields,
  Dictionary<string, LlmCodingBenchItem> bestByKey,
  ref int rawValidRows) {
  if (fields == null || fields.Count == 0) return;
  string model;
  if (!fields.TryGetValue("model", out model) || string.IsNullOrWhiteSpace(model)) return;

  decimal passRate = 0m;
  bool hasPass = false;
  string p2Raw;
  decimal p2;
  if (fields.TryGetValue("pass_rate_2", out p2Raw)
   && decimal.TryParse(p2Raw, NumberStyles.Float, CultureInfo.InvariantCulture, out p2)
   && p2 >= 0m && p2 <= 100m) {
   passRate = p2;
   hasPass = true;
  }
  if (!hasPass || passRate <= 0m) {
   string p1Raw;
   decimal p1;
   if (fields.TryGetValue("pass_rate_1", out p1Raw)
    && decimal.TryParse(p1Raw, NumberStyles.Float, CultureInfo.InvariantCulture, out p1)
    && p1 >= 0m && p1 <= 100m) {
    if (!hasPass || p1 > passRate) {
     passRate = p1;
     hasPass = true;
    }
   }
  }
  if (!hasPass) return;

  decimal totalCost = 0m;
  string costRaw;
  decimal parsedCost;
  if (fields.TryGetValue("total_cost", out costRaw)
   && decimal.TryParse(costRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out parsedCost)
   && parsedCost >= 0m && parsedCost < 100000m) {
   totalCost = NormalizeLlmBenchDecimal(parsedCost, 2);
  }

  string editFormat;
  if (!fields.TryGetValue("edit_format", out editFormat)) editFormat = "";
  string date;
  if (!fields.TryGetValue("date", out date)) date = "";

  string cleanModel = TrimLlmBenchString(model, 80);
  string normKey = NormalizeCodingModelKey(cleanModel);
  if (string.IsNullOrEmpty(normKey)) return;

  rawValidRows++;
  decimal normPass = NormalizeLlmBenchDecimal(passRate, 1);

  var candidate = new LlmCodingBenchItem {
   model = cleanModel,
   model_id = "",
   vendor = InferCodingModelVendor(cleanModel, ""),
   pass_rate = normPass,
   edit_format = TrimLlmBenchString(editFormat, 32),
   total_cost_usd = totalCost,
   blended_usd_1m = 0m,
   value_tier = "",
   source = LlmBenchSourceAider,
   date = TrimLlmBenchString(date, 20)
  };

  LlmCodingBenchItem existing;
  if (!bestByKey.TryGetValue(normKey, out existing)) {
   bestByKey[normKey] = candidate;
   return;
  }
  if (candidate.pass_rate > existing.pass_rate) {
   bestByKey[normKey] = candidate;
  } else if (candidate.pass_rate == existing.pass_rate) {
   int dateCmp = StringComparer.Ordinal.Compare(candidate.date ?? "", existing.date ?? "");
   if (dateCmp > 0) {
    bestByKey[normKey] = candidate;
   } else if (dateCmp == 0 && candidate.total_cost_usd > 0m
    && (existing.total_cost_usd <= 0m || candidate.total_cost_usd < existing.total_cost_usd)) {
    bestByKey[normKey] = candidate;
   }
  }
 }

 internal static Dictionary<string, LlmCodingBenchItem> ParseAiderPolyglotYaml(string yamlRaw, out int rawValidRows, out bool ok) {
  rawValidRows = 0;
  ok = false;
  var bestByKey = new Dictionary<string, LlmCodingBenchItem>(StringComparer.OrdinalIgnoreCase);
  if (!LooksLikeYamlLeaderboard(yamlRaw)) return bestByKey;

  var current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
  using (var reader = new StringReader(yamlRaw)) {
   string line;
   while ((line = reader.ReadLine()) != null) {
    if (line.Length > 0 && line[0] == '\uFEFF') line = line.Substring(1);
    string trimmed = line.Trim();
    if (trimmed.Length == 0 || trimmed[0] == '#') continue;

    try {
     if (lbYamlBareDashRegex.IsMatch(line)) {
      CommitAiderYamlRecord(current, bestByKey, ref rawValidRows);
      current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
      continue;
     }
     var startMatch = lbYamlItemStartRegex.Match(line);
     if (startMatch.Success) {
      CommitAiderYamlRecord(current, bestByKey, ref rawValidRows);
      current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
      string k = startMatch.Groups[1].Value;
      if (!string.IsNullOrEmpty(k)) {
       current[k] = CleanYamlScalar(startMatch.Groups[2].Value);
      }
      continue;
     }
     var kvMatch = lbYamlKvRegex.Match(line);
     if (kvMatch.Success) {
      string k = kvMatch.Groups[1].Value;
      if (!string.IsNullOrEmpty(k)) {
       current[k] = CleanYamlScalar(kvMatch.Groups[2].Value);
      }
     }
    } catch (RegexMatchTimeoutException) { }
   }
  }
  CommitAiderYamlRecord(current, bestByKey, ref rawValidRows);
  ok = bestByKey.Count > 0;
  return bestByKey;
 }

 static void RegisterRadarLookupKey(
  Dictionary<string, LlmBenchRadarRef> lookup,
  string key,
  LlmBenchRadarRef entry) {
  if (string.IsNullOrEmpty(key) || entry == null) return;
  if (!lookup.ContainsKey(key)) {
   lookup[key] = entry;
  }
 }

 static Dictionary<string, LlmBenchRadarRef> ParseModelRadarPriceIndex(string modelRadarRaw, out decimal extractedUsdCny) {
  extractedUsdCny = 0m;
  var lookup = new Dictionary<string, LlmBenchRadarRef>(StringComparer.OrdinalIgnoreCase);
  if (!IsLikelyValidJson(modelRadarRaw)) return lookup;
  try {
   var root = Codec().DeserializeObject(modelRadarRaw) as Dictionary<string, object>;
   if (root == null) return lookup;

   object usdObj;
   decimal parsedRate;
   if (root.TryGetValue("usd_cny", out usdObj) && TryParseRadarDecimal(usdObj, out parsedRate)) {
    if (parsedRate >= 6.0m && parsedRate <= 8.5m) {
     extractedUsdCny = NormalizeRadarDecimal(parsedRate);
    }
   }

   object modelsObj;
   if (!root.TryGetValue("models", out modelsObj)) return lookup;
   var models = modelsObj as IList;
   if (models == null) return lookup;

   for (int i = 0; i < models.Count; i++) {
    var m = models[i] as Dictionary<string, object>;
    if (m == null) continue;
    string id = TrimLlmBenchString(GetDictString(m, "id"), 120);
    if (string.IsNullOrEmpty(id)) continue;
    string name = TrimLlmBenchString(GetDictString(m, "name"), 120);
    string vendor = TrimLlmBenchString(GetDictString(m, "provider"), 40);
    if (string.IsNullOrEmpty(vendor)) {
     vendor = TrimLlmBenchString(GetDictString(m, "vendor"), 40);
    }
    if (string.IsNullOrEmpty(vendor)) {
     vendor = InferCodingModelVendor(name, id);
    }

    decimal promptUsd = 0m;
    decimal completionUsd = 0m;
    object pObj;
    if (m.TryGetValue("input_usd_1m", out pObj) && TryParseRadarDecimal(pObj, out promptUsd)) {
     if (promptUsd < 0m) promptUsd = 0m;
    } else if (m.TryGetValue("prompt_usd_1m", out pObj) && TryParseRadarDecimal(pObj, out promptUsd)) {
     if (promptUsd < 0m) promptUsd = 0m;
    }

    object cObj;
    if (m.TryGetValue("output_usd_1m", out cObj) && TryParseRadarDecimal(cObj, out completionUsd)) {
     if (completionUsd < 0m) completionUsd = 0m;
    } else if (m.TryGetValue("completion_usd_1m", out cObj) && TryParseRadarDecimal(cObj, out completionUsd)) {
     if (completionUsd < 0m) completionUsd = 0m;
    }

    decimal blended = NormalizeLlmBenchDecimal(0.75m * promptUsd + 0.25m * completionUsd, 4);
    var entry = new LlmBenchRadarRef {
     ModelId = id,
     Vendor = vendor,
     BlendedUsd1m = blended
    };

    RegisterRadarLookupKey(lookup, id.ToLowerInvariant(), entry);
    int slash = id.IndexOf('/');
    if (slash > 0 && slash + 1 < id.Length) {
     string slug = id.Substring(slash + 1).ToLowerInvariant();
     RegisterRadarLookupKey(lookup, slug, entry);
     RegisterRadarLookupKey(lookup, NormalizeSingleCodingModelKey(slug), entry);
    }
    if (!string.IsNullOrEmpty(name)) {
     RegisterRadarLookupKey(lookup, NormalizeSingleCodingModelKey(name), entry);
    }
   }
  } catch (Exception) { }
  return lookup;
 }

 static LlmBenchRadarRef FindRadarMatch(
  Dictionary<string, LlmBenchRadarRef> radarIndex,
  string normKey,
  string preferredModelId) {
  if (radarIndex == null || radarIndex.Count == 0) return null;
  LlmBenchRadarRef found;
  if (!string.IsNullOrEmpty(preferredModelId) && radarIndex.TryGetValue(preferredModelId, out found)) {
   return found;
  }
  if (string.IsNullOrEmpty(normKey)) return null;
  string aliasId;
  if (lbModelIdAliases.TryGetValue(normKey, out aliasId) && radarIndex.TryGetValue(aliasId, out found)) {
   return found;
  }
  if (radarIndex.TryGetValue(normKey, out found)) {
   return found;
  }
  return null;
 }

 internal static string ComputeCodingValueTier(decimal passRate, decimal blendedUsd1m, decimal totalCostUsd) {
  if (blendedUsd1m > 0m) {
   if (blendedUsd1m >= 8.0m || (blendedUsd1m >= 6.0m && totalCostUsd >= 40.0m)) {
    return LlmBenchTierLuxury;
   }
   if ((passRate >= 55.0m && blendedUsd1m <= 1.5m)
    || (passRate >= 40.0m && blendedUsd1m <= 0.6m)) {
    return LlmBenchTierValueKing;
   }
   return LlmBenchTierMainstream;
  }
  if (totalCostUsd >= 40.0m) {
   return LlmBenchTierLuxury;
  }
  if ((passRate >= 50.0m && totalCostUsd <= 6.0m)
   || (passRate >= 35.0m && totalCostUsd > 0m && totalCostUsd <= 1.5m)) {
   return LlmBenchTierValueKing;
  }
  return LlmBenchTierMainstream;
 }

 static Dictionary<string, LlmGpuSkuPrice> ParseGpuPriceCatalog(string gpuPricesRaw, out decimal extractedUsdCny, out bool ok) {
  extractedUsdCny = 0m;
  ok = false;
  var catalog = new Dictionary<string, LlmGpuSkuPrice>(StringComparer.OrdinalIgnoreCase);
  if (!IsLikelyValidJson(gpuPricesRaw)) return catalog;

  try {
   var root = Codec().DeserializeObject(gpuPricesRaw) as Dictionary<string, object>;
   if (root == null) return catalog;

   object usdObj;
   decimal parsedRate;
   if (root.TryGetValue("usd_cny", out usdObj) && TryParseRadarDecimal(usdObj, out parsedRate)) {
    if (parsedRate >= 6.0m && parsedRate <= 8.5m) {
     extractedUsdCny = NormalizeRadarDecimal(parsedRate);
    }
   }

   object summaryObj;
   if (root.TryGetValue("summary_by_gpu", out summaryObj)) {
    var summaryList = summaryObj as IList;
    if (summaryList != null) {
     for (int i = 0; i < summaryList.Count; i++) {
      var row = summaryList[i] as Dictionary<string, object>;
      if (row == null) continue;
      string gpu = TrimLlmBenchString(GetDictString(row, "gpu"), 48);
      int vramGb = row.ContainsKey("vram_gb") ? ParseRadarInt(row["vram_gb"], 0) : 0;
      if (string.IsNullOrEmpty(gpu) || vramGb <= 0) continue;

      decimal spot = 0m;
      decimal onDemand = 0m;
      object sObj;
      if (row.TryGetValue("best_spot_cny_hr", out sObj)) TryParseRadarDecimal(sObj, out spot);
      object odObj;
      if (row.TryGetValue("best_ondemand_cny_hr", out odObj)) TryParseRadarDecimal(odObj, out onDemand);

      decimal best = 0m;
      if (spot > 0m && onDemand > 0m) best = spot <= onDemand ? spot : onDemand;
      else if (spot > 0m) best = spot;
      else if (onDemand > 0m) best = onDemand;
      if (best <= 0m) continue;

      string provider = TrimLlmBenchString(GetDictString(row, "best_provider"), 48);
      UpsertGpuSkuPrice(catalog, gpu, vramGb, NormalizeLlmBenchDecimal(best, 2), provider);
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
      string gpu = TrimLlmBenchString(GetDictString(row, "gpu"), 48);
      int vramGb = row.ContainsKey("vram_gb") ? ParseRadarInt(row["vram_gb"], 0) : 0;
      decimal cnyHr = 0m;
      object pObj;
      if (!row.TryGetValue("cny_hr", out pObj) || !TryParseRadarDecimal(pObj, out cnyHr) || cnyHr <= 0m) {
       continue;
      }
      if (string.IsNullOrEmpty(gpu) || vramGb <= 0) continue;
      string provider = TrimLlmBenchString(GetDictString(row, "provider"), 48);
      UpsertGpuSkuPrice(catalog, gpu, vramGb, NormalizeLlmBenchDecimal(cnyHr, 2), provider);
     }
    }
   }

   ok = catalog.Count > 0;
  } catch (Exception) {
   catalog.Clear();
   ok = false;
  }
  return catalog;
 }

 static void UpsertGpuSkuPrice(
  Dictionary<string, LlmGpuSkuPrice> catalog,
  string gpu,
  int vramGb,
  decimal cnyHr,
  string provider) {
  if (cnyHr <= 0m || vramGb <= 0 || string.IsNullOrEmpty(gpu)) return;
  LlmGpuSkuPrice existing;
  if (!catalog.TryGetValue(gpu, out existing)) {
   catalog[gpu] = new LlmGpuSkuPrice {
    Gpu = gpu,
    VramGb = vramGb,
    MinCnyHr = cnyHr,
    Provider = provider ?? ""
   };
   return;
  }
  if (cnyHr < existing.MinCnyHr) {
   existing.MinCnyHr = cnyHr;
   if (!string.IsNullOrEmpty(provider)) existing.Provider = provider;
   if (vramGb > existing.VramGb) existing.VramGb = vramGb;
  } else if (cnyHr == existing.MinCnyHr && string.IsNullOrEmpty(existing.Provider) && !string.IsNullOrEmpty(provider)) {
   existing.Provider = provider;
  }
 }

 static LlmGpuSetupChoice SelectBestGpuSetupFromList(
  List<LlmGpuSkuPrice> skus,
  int neededVramGb,
  int[] allowedCounts) {
  LlmGpuSetupChoice best = null;
  for (int i = 0; i < skus.Count; i++) {
   var sku = skus[i];
   if (sku == null || sku.VramGb <= 0 || sku.MinCnyHr <= 0m) continue;
   int chosenCards = 0;
   for (int c = 0; c < allowedCounts.Length; c++) {
    int n = allowedCounts[c];
    if ((long)n * sku.VramGb >= neededVramGb) {
     chosenCards = n;
     break;
    }
   }
   if (chosenCards <= 0) continue;

   decimal totalCost = NormalizeLlmBenchDecimal(sku.MinCnyHr * chosenCards, 2);
   int totalVram = chosenCards * sku.VramGb;
   string setupLabel = chosenCards.ToString(CultureInfo.InvariantCulture) + "x " + sku.Gpu;
   var candidate = new LlmGpuSetupChoice {
    Setup = setupLabel,
    TotalCnyHr = totalCost,
    Provider = sku.Provider ?? "",
    Cards = chosenCards,
    TotalVramGb = totalVram
   };

   if (best == null) {
    best = candidate;
    continue;
   }
   if (candidate.TotalCnyHr < best.TotalCnyHr) {
    best = candidate;
   } else if (candidate.TotalCnyHr == best.TotalCnyHr) {
    if (candidate.Cards < best.Cards) {
     best = candidate;
    } else if (candidate.Cards == best.Cards) {
     if (candidate.TotalVramGb > best.TotalVramGb) {
      best = candidate;
     } else if (candidate.TotalVramGb == best.TotalVramGb
      && StringComparer.OrdinalIgnoreCase.Compare(candidate.Setup, best.Setup) < 0) {
      best = candidate;
     }
    }
   }
  }
  return best;
 }

 static LlmGpuSetupChoice SelectBestGpuSetup(List<LlmGpuSkuPrice> skus, int neededVramGb) {
  if (skus == null || skus.Count == 0 || neededVramGb <= 0) {
   return BuildFallbackGpuSetup(neededVramGb);
  }
  var choice = SelectBestGpuSetupFromList(skus, neededVramGb, lbSingleNodeGpuCounts);
  if (choice != null) return choice;
  choice = SelectBestGpuSetupFromList(skus, neededVramGb, lbMultiNodeGpuCounts);
  if (choice != null) return choice;

  LlmGpuSkuPrice largest = null;
  for (int i = 0; i < skus.Count; i++) {
   var sku = skus[i];
   if (sku == null || sku.VramGb <= 0 || sku.MinCnyHr <= 0m) continue;
   if (largest == null || sku.VramGb > largest.VramGb
    || (sku.VramGb == largest.VramGb && sku.MinCnyHr < largest.MinCnyHr)) {
    largest = sku;
   }
  }
  if (largest == null) return BuildFallbackGpuSetup(neededVramGb);
  int minCards = (neededVramGb + largest.VramGb - 1) / largest.VramGb;
  int pow2 = 1;
  while (pow2 < minCards && pow2 < 256) pow2 *= 2;
  return new LlmGpuSetupChoice {
   Setup = pow2.ToString(CultureInfo.InvariantCulture) + "x " + largest.Gpu,
   TotalCnyHr = NormalizeLlmBenchDecimal(largest.MinCnyHr * pow2, 2),
   Provider = largest.Provider ?? "",
   Cards = pow2,
   TotalVramGb = pow2 * largest.VramGb
  };
 }

 static LlmGpuSetupChoice BuildFallbackGpuSetup(int neededVramGb) {
  if (neededVramGb <= 24) {
   return new LlmGpuSetupChoice { Setup = "1x 24GB GPU", TotalCnyHr = 0m, Provider = "", Cards = 1, TotalVramGb = 24 };
  }
  if (neededVramGb <= 48) {
   return new LlmGpuSetupChoice { Setup = "1x 48GB GPU", TotalCnyHr = 0m, Provider = "", Cards = 1, TotalVramGb = 48 };
  }
  if (neededVramGb <= 80) {
   return new LlmGpuSetupChoice { Setup = "1x 80GB GPU", TotalCnyHr = 0m, Provider = "", Cards = 1, TotalVramGb = 80 };
  }
  int cards = (neededVramGb + 79) / 80;
  int pow2 = 2;
  while (pow2 < cards && pow2 < 32) pow2 *= 2;
  return new LlmGpuSetupChoice {
   Setup = pow2.ToString(CultureInfo.InvariantCulture) + "x 80GB GPU",
   TotalCnyHr = 0m,
   Provider = "",
   Cards = pow2,
   TotalVramGb = pow2 * 80
  };
 }

 static List<LlmVramMatrixItem> BuildVramMatrix(List<LlmGpuSkuPrice> gpuSkus) {
  var list = new List<LlmVramMatrixItem>(lbVramModelSpecs.Length);
  for (int i = 0; i < lbVramModelSpecs.Length; i++) {
   var spec = lbVramModelSpecs[i];
   var q4 = SelectBestGpuSetup(gpuSkus, spec.Q4VramGb);
   var fp8 = SelectBestGpuSetup(gpuSkus, spec.Fp8VramGb);
   string provider = !string.IsNullOrEmpty(q4.Provider) ? q4.Provider : (fp8.Provider ?? "");
   list.Add(new LlmVramMatrixItem {
    id = spec.Id,
    name = spec.Name,
    vendor = spec.Vendor,
    params_b = spec.ParamsB,
    active_b = spec.ActiveB,
    q4_vram_gb = spec.Q4VramGb,
    fp8_vram_gb = spec.Fp8VramGb,
    bf16_vram_gb = spec.Bf16VramGb,
    rec_q4_setup = q4.Setup,
    rec_fp8_setup = fp8.Setup,
    min_q4_cny_hr = q4.TotalCnyHr,
    min_fp8_cny_hr = fp8.TotalCnyHr,
    best_gpu_provider = provider
   });
  }
  return list;
 }

 static LlmBenchRadarPayload TryParseExistingLlmBenchCache(string raw) {
  if (!IsLikelyValidJson(raw)) return null;
  try {
   var parsed = Codec().Deserialize<LlmBenchRadarPayload>(raw);
   if (parsed == null) return null;
   if (parsed.coding_leaderboard == null) parsed.coding_leaderboard = new List<LlmCodingBenchItem>();
   if (parsed.vram_matrix == null) parsed.vram_matrix = new List<LlmVramMatrixItem>();
   return parsed;
  } catch (Exception) {
   return null;
  }
 }

 static void EnrichCodingItemWithRadar(
  LlmCodingBenchItem item,
  Dictionary<string, LlmBenchRadarRef> radarIndex,
  string preferredModelId) {
  if (item == null) return;
  string normKey = NormalizeCodingModelKey(item.model);
  var match = FindRadarMatch(radarIndex, normKey, preferredModelId);
  if (match != null) {
   item.model_id = match.ModelId;
   if (!string.IsNullOrEmpty(match.Vendor)) {
    item.vendor = match.Vendor;
   }
   item.blended_usd_1m = match.BlendedUsd1m;
  } else {
   if (item.model_id == null) item.model_id = "";
   if (string.IsNullOrEmpty(item.vendor)) {
    item.vendor = InferCodingModelVendor(item.model, item.model_id);
   }
  }
  item.value_tier = ComputeCodingValueTier(item.pass_rate, item.blended_usd_1m, item.total_cost_usd);
 }

 static int CompareCodingBenchItems(LlmCodingBenchItem a, LlmCodingBenchItem b) {
  int c = b.pass_rate.CompareTo(a.pass_rate);
  if (c != 0) return c;
  bool aLive = string.Equals(a.source, LlmBenchSourceAider, StringComparison.Ordinal);
  bool bLive = string.Equals(b.source, LlmBenchSourceAider, StringComparison.Ordinal);
  c = bLive.CompareTo(aLive);
  if (c != 0) return c;
  decimal costA = a.blended_usd_1m > 0m ? a.blended_usd_1m : (a.total_cost_usd > 0m ? a.total_cost_usd : 9999m);
  decimal costB = b.blended_usd_1m > 0m ? b.blended_usd_1m : (b.total_cost_usd > 0m ? b.total_cost_usd : 9999m);
  c = costA.CompareTo(costB);
  if (c != 0) return c;
  return StringComparer.OrdinalIgnoreCase.Compare(a.model ?? "", b.model ?? "");
 }

 internal static string BuildLlmBenchRadarJson(
  string aiderYamlRaw,
  string modelRadarRaw,
  string gpuPricesRaw,
  string existingCacheRaw,
  decimal usdCny) {
  DateTime utcNow = DateTime.UtcNow;
  LlmBenchRadarPayload existing = TryParseExistingLlmBenchCache(existingCacheRaw);

  decimal radarUsdCny;
  var radarIndex = ParseModelRadarPriceIndex(modelRadarRaw, out radarUsdCny);

  decimal gpuUsdCny;
  bool gpuOk;
  var gpuCatalog = ParseGpuPriceCatalog(gpuPricesRaw, out gpuUsdCny, out gpuOk);

  decimal safeUsdCny = LlmBenchFallbackUsdCny;
  if (usdCny >= 6.0m && usdCny <= 8.5m) {
   safeUsdCny = NormalizeRadarDecimal(usdCny);
  } else if (gpuUsdCny >= 6.0m && gpuUsdCny <= 8.5m) {
   safeUsdCny = gpuUsdCny;
  } else if (radarUsdCny >= 6.0m && radarUsdCny <= 8.5m) {
   safeUsdCny = radarUsdCny;
  } else if (existing != null && existing.usd_cny >= 6.0m && existing.usd_cny <= 8.5m) {
   safeUsdCny = NormalizeRadarDecimal(existing.usd_cny);
  }

  int aiderRawRows;
  bool aiderOk;
  var aiderByKey = ParseAiderPolyglotYaml(aiderYamlRaw, out aiderRawRows, out aiderOk);

  var leaderboard = new List<LlmCodingBenchItem>();
  int aiderSourceCount = 0;

  if (aiderOk) {
   var mergedByKey = new Dictionary<string, LlmCodingBenchItem>(aiderByKey, StringComparer.OrdinalIgnoreCase);
   var preferredIdsByKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
   aiderSourceCount = aiderByKey.Count;

   for (int i = 0; i < lbCurated2026Models.Length; i++) {
    var spec = lbCurated2026Models[i];
    string key = NormalizeCodingModelKey(spec.Model);
    if (string.IsNullOrEmpty(key)) continue;
    if (!string.IsNullOrEmpty(spec.PreferredModelId) && !preferredIdsByKey.ContainsKey(key)) {
     preferredIdsByKey[key] = spec.PreferredModelId;
    }
    if (mergedByKey.ContainsKey(key)) continue;
    mergedByKey[key] = new LlmCodingBenchItem {
     model = spec.Model,
     model_id = "",
     vendor = spec.Vendor,
     pass_rate = NormalizeLlmBenchDecimal(spec.PassRate, 1),
     edit_format = spec.EditFormat,
     total_cost_usd = NormalizeLlmBenchDecimal(spec.TotalCostUsd, 2),
     blended_usd_1m = 0m,
     value_tier = "",
     source = LlmBenchSourceCurated,
     date = spec.Date
    };
   }

   foreach (var kv in mergedByKey) {
    string prefId;
    preferredIdsByKey.TryGetValue(kv.Key, out prefId);
    EnrichCodingItemWithRadar(kv.Value, radarIndex, prefId);
    leaderboard.Add(kv.Value);
   }
   leaderboard.Sort(CompareCodingBenchItems);
   if (leaderboard.Count > LlmBenchMaxLeaderboard) {
    leaderboard.RemoveRange(LlmBenchMaxLeaderboard, leaderboard.Count - LlmBenchMaxLeaderboard);
   }
  } else if (existing != null && existing.coding_leaderboard != null && existing.coding_leaderboard.Count > 0) {
   for (int i = 0; i < existing.coding_leaderboard.Count && leaderboard.Count < LlmBenchMaxLeaderboard; i++) {
    var prev = existing.coding_leaderboard[i];
    if (prev == null || string.IsNullOrWhiteSpace(prev.model)) continue;
    var cloned = new LlmCodingBenchItem {
     rank = prev.rank,
     model = TrimLlmBenchString(prev.model, 80),
     model_id = TrimLlmBenchString(prev.model_id ?? "", 120),
     vendor = TrimLlmBenchString(prev.vendor ?? "", 40),
     pass_rate = NormalizeLlmBenchDecimal(prev.pass_rate, 1),
     edit_format = TrimLlmBenchString(prev.edit_format ?? "", 32),
     total_cost_usd = NormalizeLlmBenchDecimal(prev.total_cost_usd, 2),
     blended_usd_1m = NormalizeLlmBenchDecimal(prev.blended_usd_1m, 4),
     value_tier = prev.value_tier ?? "",
     source = string.IsNullOrEmpty(prev.source) ? LlmBenchSourceAider : prev.source,
     date = TrimLlmBenchString(prev.date ?? "", 20)
    };
    if (radarIndex.Count > 0) {
     EnrichCodingItemWithRadar(cloned, radarIndex, cloned.model_id);
    } else if (string.IsNullOrEmpty(cloned.value_tier)) {
     cloned.value_tier = ComputeCodingValueTier(cloned.pass_rate, cloned.blended_usd_1m, cloned.total_cost_usd);
    }
    leaderboard.Add(cloned);
   }
   leaderboard.Sort(CompareCodingBenchItems);
   aiderSourceCount = leaderboard.Count;
  } else {
   for (int i = 0; i < lbCurated2026Models.Length; i++) {
    var spec = lbCurated2026Models[i];
    var item = new LlmCodingBenchItem {
     model = spec.Model,
     model_id = "",
     vendor = spec.Vendor,
     pass_rate = NormalizeLlmBenchDecimal(spec.PassRate, 1),
     edit_format = spec.EditFormat,
     total_cost_usd = NormalizeLlmBenchDecimal(spec.TotalCostUsd, 2),
     blended_usd_1m = 0m,
     value_tier = "",
     source = LlmBenchSourceCurated,
     date = spec.Date
    };
    EnrichCodingItemWithRadar(item, radarIndex, spec.PreferredModelId);
    leaderboard.Add(item);
   }
   leaderboard.Sort(CompareCodingBenchItems);
   aiderSourceCount = 0;
  }

  for (int i = 0; i < leaderboard.Count; i++) {
   leaderboard[i].rank = i + 1;
  }

  var gpuSkus = gpuCatalog.Values.ToList();
  var vramMatrix = BuildVramMatrix(gpuSkus);

  var sourceMap = new Dictionary<string, LlmBenchSourceStatus>(2, StringComparer.Ordinal);
  sourceMap["aider_polyglot"] = new LlmBenchSourceStatus {
   ok = aiderOk,
   count = aiderSourceCount
  };
  sourceMap["gpu_crossjoin"] = new LlmBenchSourceStatus {
   ok = gpuOk,
   count = gpuOk ? gpuSkus.Count : 0
  };

  var payload = new LlmBenchRadarPayload {
   updated_at = utcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
   usd_cny = safeUsdCny,
   sources = sourceMap,
   coding_leaderboard = leaderboard,
   vram_matrix = vramMatrix
  };

  var codec = Codec();
  var utf8NoBom = new UTF8Encoding(false);
  string serialized = codec.Serialize(payload);
  while (utf8NoBom.GetByteCount(serialized) > LlmBenchMaxPayloadBytes && payload.coding_leaderboard.Count > 10) {
   int drop = Math.Min(5, payload.coding_leaderboard.Count - 10);
   payload.coding_leaderboard.RemoveRange(payload.coding_leaderboard.Count - drop, drop);
   serialized = codec.Serialize(payload);
  }
  while (utf8NoBom.GetByteCount(serialized) > LlmBenchMaxPayloadBytes && payload.coding_leaderboard.Count > 1) {
   payload.coding_leaderboard.RemoveAt(payload.coding_leaderboard.Count - 1);
   serialized = codec.Serialize(payload);
  }
  return serialized;
 }

 static async Task<string> FetchAiderPolyglotYamlSafeAsync(HttpClient primary, HttpClient fallback, string url) {
  Uri parsedUri;
  if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
   return null;
  }
  var clients = (fallback != null && !ReferenceEquals(primary, fallback))
   ? new[] { primary, fallback }
   : new[] { primary };

  for (int i = 0; i < clients.Length; i++) {
   var client = clients[i];
   if (client == null) continue;
   try {
    using (var cts = new CancellationTokenSource(LlmBenchFetchTimeoutMs))
    using (var resp = await SendWithSafeRedirectsAsync(client, url, null, "text/plain,*/*;q=0.8", cts.Token)) {
     if (!resp.IsSuccessStatusCode) continue;
     string body = await resp.Content.ReadAsStringAsync();
     if (LooksLikeYamlLeaderboard(body)) {
      return body;
     }
    }
   } catch (Exception) { }
  }
  return null;
 }

 static string ReadCacheFileSafe(string cacheDir, string fileName) {
  if (string.IsNullOrEmpty(cacheDir) || string.IsNullOrEmpty(fileName)) return null;
  string fullPath = Path.Combine(cacheDir, fileName);
  try {
   if (File.Exists(fullPath)) {
    string content = File.ReadAllText(fullPath, Encoding.UTF8);
    if (IsLikelyValidJson(content)) return content;
   }
  } catch (Exception) { }
  return null;
 }

 internal static async Task<string> BuildLlmBenchRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = ReadCacheFileSafe(cacheDir, "live-llm-benchmarks.json");
  string modelRadarRaw = ReadCacheFileSafe(cacheDir, "live-model-radar.json");
  string gpuPricesRaw = ReadCacheFileSafe(cacheDir, "live-gpu-prices.json");
  decimal usdCny = ReadModelRadarUsdCny(cacheDir);

  string aiderYamlRaw = await FetchAiderPolyglotYamlSafeAsync(primary, fallback, AiderPolyglotYamlUrl);
  return await Task.Run(() => BuildLlmBenchRadarJson(aiderYamlRaw, modelRadarRaw, gpuPricesRaw, existingRaw, usdCny));
 }

 internal static void SaveLlmBenchRadarCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid LLM benchmark radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int bytes = utf8NoBom.GetByteCount(payload);
  if (bytes > LlmBenchMaxPayloadBytes) {
   throw new InvalidDataException("LLM benchmark radar cache exceeds 38 KB limit: " + bytes.ToString(CultureInfo.InvariantCulture));
  }
  string livePath = Path.Combine(cacheDir, "live-llm-benchmarks.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncLlmBenchRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-llm-benchmarks.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, LlmBenchRadarTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["llm-benchmarks.jsonState"] = "ok";
    data["llm-benchmarks.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm");
   }
   return;
  }

  try {
   string payload = await BuildLlmBenchRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   if (!IsLikelyValidJson(payload)) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["llm-benchmarks.jsonState"] = "error"; }
    }
    return;
   }
   SaveLiveCache("llm-benchmarks.json", payload);
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["llm-benchmarks.jsonState"] = "error"; }
   }
  }
 }
}
