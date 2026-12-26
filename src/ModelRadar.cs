using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

partial class PriceMemoLive {
 internal static readonly TimeSpan ModelRadarTtl = TimeSpan.FromMinutes(120);

 const string OpenRouterModelsUrl = "https://openrouter.ai/api/v1/models";
 const string GenAiPricesDataUrl = "https://raw.githubusercontent.com/pydantic/genai-prices/main/prices/data.json";
 const string HfTrendingModelsUrl = "https://huggingface.co/api/models?sort=trendingScore&limit=30";
 const decimal ModelRadarFallbackUsdCny = 7.25m;
 const int ModelRadarMaxModels = 160;
 const int ModelRadarMaxHfTrending = 25;
 const int ModelRadarMaxPayloadBytes = 128 * 1024;

 static readonly TimeSpan MrRegexTimeout = TimeSpan.FromMilliseconds(500);
 static readonly Regex mrUsdCnyHeadRegex = new Regex(@"""usd_cny""\s*:\s*([0-9]+(?:\.[0-9]+)?)", RegexOptions.Compiled, MrRegexTimeout);
 static readonly Regex mrDatedSnapshotRegex = new Regex(@"-\d{4}-\d{2}-\d{2}$", RegexOptions.Compiled, MrRegexTimeout);
 static readonly Regex mrUtilityModelRegex = new Regex(@"(?i)(^|[-/_])(guard|safeguard|embed|embedding|moderation|tts|transcribe|realtime|lyria|whisper|dall-e|sora|imagen|veo|image-preview|image-\d|flash-lite-image)($|[-/_0-9])", RegexOptions.Compiled, MrRegexTimeout);
 static readonly Regex mrCoreBenchmarkRegex = new Regex(@"(?i)^(openai/(gpt-5\.4|gpt-5|gpt-4\.1|gpt-4o|o3|o4-mini)|anthropic/(claude-opus-4\.6|claude-sonnet-4\.6|claude-haiku-4\.5)|google/(gemini-2\.5-pro|gemini-2\.5-flash|gemini-3-pro-preview)|deepseek/(deepseek-v3\.2|deepseek-r1-0528|deepseek-chat))$", RegexOptions.Compiled, MrRegexTimeout);

 public sealed class ModelRadarSourceStatus {
  public bool ok { get; set; }
  public int count { get; set; }
 }

 public sealed class ModelRadarItem {
  public string id { get; set; }
  public string name { get; set; }
  public string provider { get; set; }
  public decimal input_usd_1m { get; set; }
  public decimal output_usd_1m { get; set; }
  public decimal? cache_read_usd_1m { get; set; }
  public int context_length { get; set; }
  public int max_output { get; set; }
  public bool vision { get; set; }
  public bool tools { get; set; }
  public bool reasoning { get; set; }
  public bool is_free { get; set; }
  public bool official_verified { get; set; }
 }

 public sealed class ModelRadarFreeEndpoint {
  public string id { get; set; }
  public string name { get; set; }
  public int context_length { get; set; }
  public string modality { get; set; }
 }

 public sealed class ModelRadarHfItem {
  public string id { get; set; }
  public int likes { get; set; }
  public long downloads { get; set; }
  public int trendingScore { get; set; }
  public string tag { get; set; }
  public string url { get; set; }
 }

 public sealed class ModelRadarPayload {
  public string updated_at { get; set; }
  public decimal usd_cny { get; set; }
  public Dictionary<string, ModelRadarSourceStatus> sources { get; set; }
  public List<ModelRadarItem> models { get; set; }
  public List<ModelRadarFreeEndpoint> free_endpoints { get; set; }
  public List<ModelRadarHfItem> hf_trending { get; set; }
 }

 sealed class ModelRadarVendorSpec {
  public string DisplayName;
  public string CanonicalPrefix;
  public string GenAiProviderId;
  public int Priority;
  public int Quota;
  public ModelRadarVendorSpec(string displayName, string canonicalPrefix, string genAiProviderId, int priority, int quota) {
   DisplayName = displayName;
   CanonicalPrefix = canonicalPrefix;
   GenAiProviderId = genAiProviderId;
   Priority = priority;
   Quota = quota;
  }
 }

 sealed class ModelRadarCandidate {
  public ModelRadarItem Item;
  public int VendorPriority;
  public int VendorQuota;
  public long CreatedUnix;
  public bool IsUtility;
  public bool IsFreeDuplicate;
  public bool IsPreviewDuplicate;
  public bool IsCoreBenchmark;
  public bool IsSupplemented;
 }

 sealed class GenAiPriceEntry {
  public string ProviderDisplayName;
  public string GenAiProviderId;
  public string ModelId;
  public string DisplayName;
  public int ContextWindow;
  public decimal InputMtok;
  public decimal OutputMtok;
  public decimal? CacheReadMtok;
  public Dictionary<string, object> MatchRule;
  public bool MatchedOpenRouter;
 }

 sealed class CoreSupplementSpec {
  public string GenAiProviderId;
  public string GenAiModelId;
  public string OutputId;
  public string FallbackName;
  public int FallbackContext;
  public int FallbackMaxOutput;
  public bool Vision;
  public bool Tools;
  public bool Reasoning;
  public CoreSupplementSpec(
   string genAiProviderId,
   string genAiModelId,
   string outputId,
   string fallbackName,
   int fallbackContext,
   int fallbackMaxOutput,
   bool vision,
   bool tools,
   bool reasoning) {
   GenAiProviderId = genAiProviderId;
   GenAiModelId = genAiModelId;
   OutputId = outputId;
   FallbackName = fallbackName;
   FallbackContext = fallbackContext;
   FallbackMaxOutput = fallbackMaxOutput;
   Vision = vision;
   Tools = tools;
   Reasoning = reasoning;
  }
 }

 static readonly Dictionary<string, ModelRadarVendorSpec> mrVendorByPrefix = BuildModelRadarVendorMap();
 static readonly Dictionary<string, ModelRadarVendorSpec> mrVendorByDisplay = BuildModelRadarVendorByDisplayMap();
 static readonly Dictionary<string, ModelRadarVendorSpec> mrVendorByGenAiProvider = BuildModelRadarVendorByGenAiMap();

 static readonly CoreSupplementSpec[] mrCoreSupplements = {
  new CoreSupplementSpec("openai", "o3", "openai/o3", "OpenAI: o3", 200000, 100000, true, true, true),
  new CoreSupplementSpec("openai", "o3-pro", "openai/o3-pro", "OpenAI: o3 Pro", 200000, 100000, true, true, true),
  new CoreSupplementSpec("openai", "o4-mini", "openai/o4-mini", "OpenAI: o4 Mini", 200000, 100000, true, true, true),
  new CoreSupplementSpec("openai", "o3-mini", "openai/o3-mini", "OpenAI: o3 Mini", 200000, 100000, false, true, true),
  new CoreSupplementSpec("openai", "o1", "openai/o1", "OpenAI: o1", 200000, 100000, true, true, true),
  new CoreSupplementSpec("anthropic", "claude-3-7-sonnet-latest", "anthropic/claude-3.7-sonnet", "Anthropic: Claude 3.7 Sonnet", 200000, 64000, true, true, true),
  new CoreSupplementSpec("anthropic", "claude-3-5-sonnet", "anthropic/claude-3.5-sonnet", "Anthropic: Claude 3.5 Sonnet", 200000, 8192, true, true, false),
  new CoreSupplementSpec("anthropic", "claude-3-5-haiku-latest", "anthropic/claude-3.5-haiku", "Anthropic: Claude 3.5 Haiku", 200000, 8192, false, true, false),
  new CoreSupplementSpec("google", "gemini-2.5-pro", "google/gemini-2.5-pro", "Google: Gemini 2.5 Pro", 1048576, 65536, true, true, true),
  new CoreSupplementSpec("google", "gemini-2.5-flash", "google/gemini-2.5-flash", "Google: Gemini 2.5 Flash", 1048576, 65536, true, true, true),
  new CoreSupplementSpec("deepseek", "deepseek-reasoner", "deepseek/deepseek-reasoner", "DeepSeek: DeepSeek R1 Reasoner", 128000, 64000, false, true, true),
  new CoreSupplementSpec("x-ai", "grok-3", "x-ai/grok-3", "xAI: Grok 3", 131072, 32768, false, true, false),
  new CoreSupplementSpec("x-ai", "grok-3-mini", "x-ai/grok-3-mini", "xAI: Grok 3 Mini", 131072, 32768, false, true, true),
  new CoreSupplementSpec("zhipuai", "GLM-5", "z-ai/glm-5", "Zhipu: GLM-5", 200000, 32768, false, true, true),
  new CoreSupplementSpec("zhipuai", "GLM-4.7", "z-ai/glm-4.7", "Zhipu: GLM-4.7", 200000, 32768, false, true, true)
 };

 static Dictionary<string, ModelRadarVendorSpec> BuildModelRadarVendorMap() {
  var openai = new ModelRadarVendorSpec("OpenAI", "openai", "openai", 1, 24);
  var anthropic = new ModelRadarVendorSpec("Anthropic", "anthropic", "anthropic", 2, 18);
  var google = new ModelRadarVendorSpec("Google", "google", "google", 3, 20);
  var deepseek = new ModelRadarVendorSpec("DeepSeek", "deepseek", "deepseek", 4, 14);
  var qwen = new ModelRadarVendorSpec("Qwen", "qwen", null, 5, 18);
  var zhipu = new ModelRadarVendorSpec("Zhipu", "z-ai", "zhipuai", 6, 12);
  var moonshot = new ModelRadarVendorSpec("Moonshot", "moonshotai", "moonshotai", 7, 8);
  var minimax = new ModelRadarVendorSpec("MiniMax", "minimax", "minimax", 8, 8);
  var xai = new ModelRadarVendorSpec("xAI", "x-ai", "x-ai", 9, 10);
  var meta = new ModelRadarVendorSpec("Meta", "meta-llama", null, 10, 12);
  var mistral = new ModelRadarVendorSpec("Mistral", "mistralai", "mistral", 11, 10);
  var bytedance = new ModelRadarVendorSpec("ByteDance", "bytedance", null, 12, 6);
  var amazon = new ModelRadarVendorSpec("Amazon", "amazon", "aws", 13, 6);
  var cohere = new ModelRadarVendorSpec("Cohere", "cohere", "cohere", 14, 6);

  var map = new Dictionary<string, ModelRadarVendorSpec>(StringComparer.OrdinalIgnoreCase);
  map["openai"] = openai;
  map["anthropic"] = anthropic;
  map["google"] = google;
  map["deepseek"] = deepseek;
  map["qwen"] = qwen;
  map["z-ai"] = zhipu;
  map["zhipu"] = zhipu;
  map["zhipuai"] = zhipu;
  map["thudm"] = zhipu;
  map["moonshotai"] = moonshot;
  map["moonshot"] = moonshot;
  map["minimax"] = minimax;
  map["x-ai"] = xai;
  map["xai"] = xai;
  map["meta"] = meta;
  map["meta-llama"] = meta;
  map["mistralai"] = mistral;
  map["mistral"] = mistral;
  map["bytedance"] = bytedance;
  map["bytedance-seed"] = bytedance;
  map["amazon"] = amazon;
  map["cohere"] = cohere;
  return map;
 }

 static Dictionary<string, ModelRadarVendorSpec> BuildModelRadarVendorByDisplayMap() {
  var map = new Dictionary<string, ModelRadarVendorSpec>(StringComparer.OrdinalIgnoreCase);
  foreach (var kv in mrVendorByPrefix) {
   if (!map.ContainsKey(kv.Value.DisplayName)) {
    map[kv.Value.DisplayName] = kv.Value;
   }
  }
  return map;
 }

 static Dictionary<string, ModelRadarVendorSpec> BuildModelRadarVendorByGenAiMap() {
  var map = new Dictionary<string, ModelRadarVendorSpec>(StringComparer.OrdinalIgnoreCase);
  foreach (var kv in mrVendorByPrefix) {
   if (!string.IsNullOrEmpty(kv.Value.GenAiProviderId) && !map.ContainsKey(kv.Value.GenAiProviderId)) {
    map[kv.Value.GenAiProviderId] = kv.Value;
   }
  }
  return map;
 }

 static decimal NormalizeRadarDecimal(decimal value) {
  decimal rounded = Math.Round(value, 4, MidpointRounding.AwayFromZero);
  if (rounded == 0m) return 0m;
  decimal clean;
  if (decimal.TryParse(rounded.ToString("0.####", CultureInfo.InvariantCulture), NumberStyles.Number, CultureInfo.InvariantCulture, out clean)) {
   return clean;
  }
  return rounded;
 }

 static bool TryParseRadarDecimal(object raw, out decimal value) {
  value = 0m;
  if (raw == null) return false;
  if (raw is decimal) {
   value = (decimal)raw;
   return true;
  }
  if (raw is int) {
   value = (int)raw;
   return true;
  }
  if (raw is long) {
   value = (long)raw;
   return true;
  }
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
  if (decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) {
   return true;
  }
  double parsedDouble;
  if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out parsedDouble)
   && !double.IsNaN(parsedDouble) && !double.IsInfinity(parsedDouble)) {
   try {
    value = Convert.ToDecimal(parsedDouble);
    return true;
   } catch (OverflowException) {
    return false;
   }
  }
  return false;
 }

 static int ParseRadarInt(object raw, int fallback) {
  if (raw == null) return fallback;
  if (raw is int) return (int)raw;
  if (raw is long) {
   long lv = (long)raw;
   if (lv >= int.MinValue && lv <= int.MaxValue) return (int)lv;
   return lv > int.MaxValue ? int.MaxValue : fallback;
  }
  decimal dv;
  if (TryParseRadarDecimal(raw, out dv)) {
   decimal r = Math.Round(dv, 0, MidpointRounding.AwayFromZero);
   if (r >= 0m && r <= int.MaxValue) return (int)r;
  }
  return fallback;
 }

 static long ParseRadarLong(object raw, long fallback) {
  if (raw == null) return fallback;
  if (raw is long) return (long)raw;
  if (raw is int) return (int)raw;
  decimal dv;
  if (TryParseRadarDecimal(raw, out dv)) {
   decimal r = Math.Round(dv, 0, MidpointRounding.AwayFromZero);
   if (r >= 0m && r <= long.MaxValue) return (long)r;
  }
  return fallback;
 }

 static string TruncateRadarText(string value, int maxLen) {
  if (string.IsNullOrWhiteSpace(value)) return "";
  string s = value.Trim();
  if (maxLen > 0 && s.Length > maxLen) {
   int cut = maxLen;
   if (cut > 0 && char.IsHighSurrogate(s[cut - 1])) cut--;
   return s.Substring(0, cut);
  }
  return s;
 }

 static string GetDictString(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return "";
  return Convert.ToString(obj, CultureInfo.InvariantCulture) ?? "";
 }

 internal static decimal ReadModelRadarUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return ModelRadarFallbackUsdCny;
  string smsPath = Path.Combine(cacheDir, "live-sms-prices.json");
  if (!File.Exists(smsPath)) return ModelRadarFallbackUsdCny;
  try {
   string head;
   using (var sr = new StreamReader(smsPath, Encoding.UTF8)) {
    char[] buf = new char[1024];
    int n = sr.Read(buf, 0, buf.Length);
    head = new string(buf, 0, n);
   }
   var m = mrUsdCnyHeadRegex.Match(head);
   decimal rate;
   if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out rate)) {
    if (rate >= 6.0m && rate <= 8.5m) return NormalizeRadarDecimal(rate);
    return ModelRadarFallbackUsdCny;
   }
   string full = File.ReadAllText(smsPath, Encoding.UTF8);
   if (IsLikelyValidJson(full)) {
    var root = Codec().DeserializeObject(full) as Dictionary<string, object>;
    object rateObj;
    if (root != null && root.TryGetValue("usd_cny", out rateObj) && TryParseRadarDecimal(rateObj, out rate)) {
     if (rate >= 6.0m && rate <= 8.5m) return NormalizeRadarDecimal(rate);
    }
   }
  } catch (Exception) { }
  return ModelRadarFallbackUsdCny;
 }

 static bool IsExcludedOpenRouterVariant(string id) {
  if (string.IsNullOrWhiteSpace(id)) return true;
  if (id.StartsWith("~", StringComparison.Ordinal)) return true;
  if (id.EndsWith(":batch", StringComparison.OrdinalIgnoreCase)) return true;
  if (id.EndsWith(":tee", StringComparison.OrdinalIgnoreCase)) return true;
  if (id.EndsWith(":nitro", StringComparison.OrdinalIgnoreCase)) return true;
  if (id.EndsWith(":floor", StringComparison.OrdinalIgnoreCase)) return true;
  return false;
 }

 static bool HasListTokenIgnoreCase(IList list, string token) {
  if (list == null) return false;
  for (int i = 0; i < list.Count; i++) {
   if (list[i] == null) continue;
   string s = Convert.ToString(list[i], CultureInfo.InvariantCulture);
   if (string.Equals(s, token, StringComparison.OrdinalIgnoreCase)) return true;
  }
  return false;
 }

 static bool ExtractGenAiPriceNumber(object obj, out decimal value) {
  if (TryParseRadarDecimal(obj, out value)) {
   return value >= 0m;
  }
  var dict = obj as Dictionary<string, object>;
  if (dict != null) {
   object baseObj;
   if (dict.TryGetValue("base", out baseObj) && TryParseRadarDecimal(baseObj, out value)) {
    return value >= 0m;
   }
  }
  value = 0m;
  return false;
 }

 static bool ExtractGenAiPriceMap(object pricesObj, DateTime utcNow, out decimal inputMtok, out decimal outputMtok, out decimal? cacheReadMtok) {
  inputMtok = 0m;
  outputMtok = 0m;
  cacheReadMtok = null;
  if (pricesObj == null) return false;

  Dictionary<string, object> chosen = pricesObj as Dictionary<string, object>;
  if (chosen == null) {
   var list = pricesObj as IList;
   if (list == null || list.Count == 0) return false;

   Dictionary<string, object> defaultPrices = null;
   Dictionary<string, object> bestDatePrices = null;
   DateTime bestStartDate = DateTime.MinValue;
   Dictionary<string, object> activeTimePrices = null;

   for (int i = 0; i < list.Count; i++) {
    var entry = list[i] as Dictionary<string, object>;
    if (entry == null) continue;
    object pObj;
    if (!entry.TryGetValue("prices", out pObj)) continue;
    var pDict = pObj as Dictionary<string, object>;
    if (pDict == null) continue;

    object cObj;
    var constraint = entry.TryGetValue("constraint", out cObj) ? (cObj as Dictionary<string, object>) : null;
    if (constraint == null || constraint.Count == 0) {
     defaultPrices = pDict;
     continue;
    }

    string startDateStr = GetDictString(constraint, "start_date");
    if (!string.IsNullOrEmpty(startDateStr)) {
     DateTime sd;
     if (DateTime.TryParseExact(startDateStr, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out sd)) {
      if (utcNow.Date >= sd.Date && sd >= bestStartDate) {
       bestStartDate = sd;
       bestDatePrices = pDict;
      }
     }
     continue;
    }

    string startTimeStr = GetDictString(constraint, "start_time");
    string endTimeStr = GetDictString(constraint, "end_time");
    if (!string.IsNullOrEmpty(startTimeStr) && !string.IsNullOrEmpty(endTimeStr)) {
     TimeSpan st, et;
     if (TimeSpan.TryParse(startTimeStr.TrimEnd('Z', 'z'), CultureInfo.InvariantCulture, out st)
      && TimeSpan.TryParse(endTimeStr.TrimEnd('Z', 'z'), CultureInfo.InvariantCulture, out et)) {
      TimeSpan nowTod = utcNow.TimeOfDay;
      bool inWindow = st <= et ? (nowTod >= st && nowTod <= et) : (nowTod >= st || nowTod <= et);
      if (inWindow) {
       activeTimePrices = pDict;
      }
     }
    }
   }

   chosen = bestDatePrices ?? activeTimePrices ?? defaultPrices;
   if (chosen == null) {
    var firstEntry = list[list.Count - 1] as Dictionary<string, object>;
    object pObj;
    if (firstEntry != null && firstEntry.TryGetValue("prices", out pObj)) {
     chosen = pObj as Dictionary<string, object>;
    }
   }
  }

  if (chosen == null) return false;
  object inObj, outObj, crObj;
  bool hasIn = chosen.TryGetValue("input_mtok", out inObj) && ExtractGenAiPriceNumber(inObj, out inputMtok);
  bool hasOut = chosen.TryGetValue("output_mtok", out outObj) && ExtractGenAiPriceNumber(outObj, out outputMtok);
  if (!hasIn || !hasOut) return false;

  inputMtok = NormalizeRadarDecimal(inputMtok);
  outputMtok = NormalizeRadarDecimal(outputMtok);
  decimal crVal;
  if (chosen.TryGetValue("cache_read_mtok", out crObj) && ExtractGenAiPriceNumber(crObj, out crVal)) {
   cacheReadMtok = NormalizeRadarDecimal(crVal);
  }
  return true;
 }

 static bool EvaluateGenAiMatchRule(Dictionary<string, object> rule, string slug) {
  if (rule == null || string.IsNullOrEmpty(slug)) return false;
  object val;
  if (rule.TryGetValue("equals", out val) && val != null) {
   return string.Equals(slug, Convert.ToString(val, CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
  }
  if (rule.TryGetValue("starts_with", out val) && val != null) {
   string prefix = Convert.ToString(val, CultureInfo.InvariantCulture);
   return !string.IsNullOrEmpty(prefix) && slug.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
  }
  if (rule.TryGetValue("ends_with", out val) && val != null) {
   string suffix = Convert.ToString(val, CultureInfo.InvariantCulture);
   return !string.IsNullOrEmpty(suffix) && slug.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);
  }
  if (rule.TryGetValue("contains", out val) && val != null) {
   string sub = Convert.ToString(val, CultureInfo.InvariantCulture);
   return !string.IsNullOrEmpty(sub) && slug.IndexOf(sub, StringComparison.OrdinalIgnoreCase) >= 0;
  }
  if (rule.TryGetValue("regex", out val) && val != null) {
   string pattern = Convert.ToString(val, CultureInfo.InvariantCulture);
   if (string.IsNullOrEmpty(pattern)) return false;
   try {
    return Regex.IsMatch(slug, pattern, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(250));
   } catch (ArgumentException) {
    return false;
   } catch (RegexMatchTimeoutException) {
    return false;
   }
  }
  if (rule.TryGetValue("or", out val)) {
   var subList = val as IList;
   if (subList != null) {
    for (int i = 0; i < subList.Count; i++) {
     var subDict = subList[i] as Dictionary<string, object>;
     if (subDict != null && EvaluateGenAiMatchRule(subDict, slug)) return true;
    }
   }
   return false;
  }
  if (rule.TryGetValue("and", out val)) {
   var subList = val as IList;
   if (subList == null || subList.Count == 0) return false;
   for (int i = 0; i < subList.Count; i++) {
    var subDict = subList[i] as Dictionary<string, object>;
    if (subDict == null || !EvaluateGenAiMatchRule(subDict, slug)) return false;
   }
   return true;
  }
  return false;
 }

 static bool MatchesGenAiEntry(GenAiPriceEntry entry, string modelSlug) {
  if (entry == null || string.IsNullOrEmpty(modelSlug)) return false;
  string slug = modelSlug.Trim();
  int colonIdx = slug.IndexOf(':');
  if (colonIdx > 0) slug = slug.Substring(0, colonIdx);
  if (string.IsNullOrEmpty(slug)) return false;

  string altPrefixSlug = string.Equals(entry.GenAiProviderId, "aws", StringComparison.OrdinalIgnoreCase)
   ? ("amazon." + slug)
   : null;
  string dashSlug = slug.Replace('.', '-');
  string dotSlug = slug.Replace('-', '.');

  if (string.Equals(entry.ModelId, slug, StringComparison.OrdinalIgnoreCase)
   || string.Equals(entry.ModelId, dashSlug, StringComparison.OrdinalIgnoreCase)
   || (!string.IsNullOrEmpty(altPrefixSlug) && string.Equals(entry.ModelId, altPrefixSlug, StringComparison.OrdinalIgnoreCase))) {
   return true;
  }

  if (entry.MatchRule != null) {
   if (EvaluateGenAiMatchRule(entry.MatchRule, slug)) return true;
   if (!string.Equals(dashSlug, slug, StringComparison.Ordinal) && EvaluateGenAiMatchRule(entry.MatchRule, dashSlug)) return true;
   if (!string.Equals(dotSlug, slug, StringComparison.Ordinal) && EvaluateGenAiMatchRule(entry.MatchRule, dotSlug)) return true;
   if (!string.IsNullOrEmpty(altPrefixSlug) && EvaluateGenAiMatchRule(entry.MatchRule, altPrefixSlug)) return true;
  }
  return false;
 }

 static Dictionary<string, List<GenAiPriceEntry>> ParseGenAiPricesOfficial(string raw, DateTime utcNow, out int providerCount, out bool ok) {
  providerCount = 0;
  ok = false;
  var byVendorDisplay = new Dictionary<string, List<GenAiPriceEntry>>(StringComparer.OrdinalIgnoreCase);
  if (!IsLikelyValidJson(raw)) return byVendorDisplay;
  try {
   var arr = Codec().DeserializeObject(raw) as object[];
   if (arr == null || arr.Length == 0) return byVendorDisplay;

   var seenProviders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   for (int i = 0; i < arr.Length; i++) {
    var provDict = arr[i] as Dictionary<string, object>;
    if (provDict == null) continue;
    string provId = GetDictString(provDict, "id").Trim();
    ModelRadarVendorSpec vendorSpec;
    if (string.IsNullOrEmpty(provId) || !mrVendorByGenAiProvider.TryGetValue(provId, out vendorSpec)) continue;

    object modelsObj;
    if (!provDict.TryGetValue("models", out modelsObj)) continue;
    var modelsList = modelsObj as IList;
    if (modelsList == null || modelsList.Count == 0) continue;

    List<GenAiPriceEntry> bucket;
    if (!byVendorDisplay.TryGetValue(vendorSpec.DisplayName, out bucket)) {
     bucket = new List<GenAiPriceEntry>();
     byVendorDisplay[vendorSpec.DisplayName] = bucket;
    }

    int addedForProv = 0;
    for (int j = 0; j < modelsList.Count; j++) {
     var mDict = modelsList[j] as Dictionary<string, object>;
     if (mDict == null) continue;
     string modelId = GetDictString(mDict, "id").Trim();
     if (string.IsNullOrEmpty(modelId)) continue;

     if (string.Equals(provId, "google", StringComparison.OrdinalIgnoreCase)) {
      if (!modelId.StartsWith("gemini", StringComparison.OrdinalIgnoreCase)
       && !modelId.StartsWith("gemma", StringComparison.OrdinalIgnoreCase)) {
       continue;
      }
     } else if (string.Equals(provId, "aws", StringComparison.OrdinalIgnoreCase)) {
      if (!modelId.StartsWith("amazon.", StringComparison.OrdinalIgnoreCase)) {
       continue;
      }
     }

     object pricesObj;
     if (!mDict.TryGetValue("prices", out pricesObj)) continue;
     decimal inMtok, outMtok;
     decimal? crMtok;
     if (!ExtractGenAiPriceMap(pricesObj, utcNow, out inMtok, out outMtok, out crMtok)) continue;

     object ctxObj;
     int ctx = mDict.TryGetValue("context_window", out ctxObj) ? ParseRadarInt(ctxObj, 0) : 0;
     object matchObj;
     var matchRule = mDict.TryGetValue("match", out matchObj) ? (matchObj as Dictionary<string, object>) : null;
     string mName = TruncateRadarText(GetDictString(mDict, "name"), 80);

     bucket.Add(new GenAiPriceEntry {
      ProviderDisplayName = vendorSpec.DisplayName,
      GenAiProviderId = provId,
      ModelId = modelId,
      DisplayName = mName,
      ContextWindow = ctx,
      InputMtok = inMtok,
      OutputMtok = outMtok,
      CacheReadMtok = crMtok,
      MatchRule = matchRule
     });
     addedForProv++;
    }

    if (addedForProv > 0) {
     seenProviders.Add(provId);
    }
   }

   providerCount = seenProviders.Count;
   ok = providerCount > 0;
  } catch (Exception) {
   ok = false;
   providerCount = 0;
  }
  return byVendorDisplay;
 }

 static void ParseOpenRouterModels(
  string raw,
  out List<ModelRadarCandidate> targetCandidates,
  out List<ModelRadarFreeEndpoint> freeEndpoints,
  out int totalActiveParsed,
  out bool ok) {
  targetCandidates = new List<ModelRadarCandidate>();
  freeEndpoints = new List<ModelRadarFreeEndpoint>();
  totalActiveParsed = 0;
  ok = false;
  if (!IsLikelyValidJson(raw)) return;

  try {
   var root = Codec().DeserializeObject(raw) as Dictionary<string, object>;
   if (root == null) return;
   object dataObj;
   if (!root.TryGetValue("data", out dataObj)) return;
   var dataList = dataObj as IList;
   if (dataList == null || dataList.Count == 0) return;

   var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   var seenFreeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   var allRawSlugs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   var paidBaseIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

   // First pass: collect active non-variant IDs for snapshot & free-variant dedup detection.
   for (int i = 0; i < dataList.Count; i++) {
    var mDict = dataList[i] as Dictionary<string, object>;
    if (mDict == null) continue;
    string id = GetDictString(mDict, "id").Trim();
    if (IsExcludedOpenRouterVariant(id)) continue;
    allRawSlugs.Add(id);

    if (!id.EndsWith(":free", StringComparison.OrdinalIgnoreCase)) {
     object pObj;
     var pr = mDict.TryGetValue("pricing", out pObj) ? (pObj as Dictionary<string, object>) : null;
     if (pr != null) {
      object ppObj, pcObj;
      decimal pp, pc;
      if (pr.TryGetValue("prompt", out ppObj) && pr.TryGetValue("completion", out pcObj)
       && TryParseRadarDecimal(ppObj, out pp) && TryParseRadarDecimal(pcObj, out pc)
       && (pp > 0m || pc > 0m)) {
       paidBaseIds.Add(id);
      }
     }
    }
   }

   for (int i = 0; i < dataList.Count; i++) {
    var mDict = dataList[i] as Dictionary<string, object>;
    if (mDict == null) continue;
    string id = GetDictString(mDict, "id").Trim();
    if (IsExcludedOpenRouterVariant(id)) continue;
    if (!seenIds.Add(id)) continue;

    object pricingObj;
    var pricing = mDict.TryGetValue("pricing", out pricingObj) ? (pricingObj as Dictionary<string, object>) : null;
    if (pricing == null) continue;

    object promptObj, compObj;
    decimal promptPerToken = 0m;
    decimal compPerToken = 0m;
    bool hasPrompt = pricing.TryGetValue("prompt", out promptObj) && TryParseRadarDecimal(promptObj, out promptPerToken);
    bool hasComp = pricing.TryGetValue("completion", out compObj) && TryParseRadarDecimal(compObj, out compPerToken);
    if (!hasPrompt || !hasComp) continue;
    if (promptPerToken < 0m || compPerToken < 0m) continue;

    totalActiveParsed++;

    string name = TruncateRadarText(GetDictString(mDict, "name"), 90);
    if (string.IsNullOrEmpty(name)) name = id;

    object ctxObj;
    int contextLen = mDict.TryGetValue("context_length", out ctxObj) ? ParseRadarInt(ctxObj, 0) : 0;
    int maxOut = 0;
    object topProvObj;
    var topProv = mDict.TryGetValue("top_provider", out topProvObj) ? (topProvObj as Dictionary<string, object>) : null;
    if (topProv != null) {
     object tpCtxObj, tpMaxOutObj;
     if (contextLen <= 0 && topProv.TryGetValue("context_length", out tpCtxObj)) {
      contextLen = ParseRadarInt(tpCtxObj, 0);
     }
     if (topProv.TryGetValue("max_completion_tokens", out tpMaxOutObj)) {
      maxOut = ParseRadarInt(tpMaxOutObj, 0);
     }
    }

    string modality = "text->text";
    bool hasVision = false;
    object archObj;
    var arch = mDict.TryGetValue("architecture", out archObj) ? (archObj as Dictionary<string, object>) : null;
    if (arch != null) {
     string rawMod = TruncateRadarText(GetDictString(arch, "modality"), 40);
     if (!string.IsNullOrEmpty(rawMod)) modality = rawMod;
     object inModObj;
     var inMods = arch.TryGetValue("input_modalities", out inModObj) ? (inModObj as IList) : null;
     if (HasListTokenIgnoreCase(inMods, "image")) {
      hasVision = true;
     } else {
      int arrow = modality.IndexOf("->", StringComparison.Ordinal);
      string inputSide = arrow > 0 ? modality.Substring(0, arrow) : modality;
      if (inputSide.IndexOf("image", StringComparison.OrdinalIgnoreCase) >= 0) hasVision = true;
     }
    }

    bool isFree = (promptPerToken == 0m && compPerToken == 0m)
     || id.EndsWith(":free", StringComparison.OrdinalIgnoreCase);

    if (isFree && seenFreeIds.Add(id)) {
     freeEndpoints.Add(new ModelRadarFreeEndpoint {
      id = id,
      name = name,
      context_length = contextLen,
      modality = modality
     });
    }

    int slashIdx = id.IndexOf('/');
    if (slashIdx <= 0 || slashIdx >= id.Length - 1) continue;
    string prefix = id.Substring(0, slashIdx);
    string slug = id.Substring(slashIdx + 1);

    ModelRadarVendorSpec vendorSpec;
    if (!mrVendorByPrefix.TryGetValue(prefix, out vendorSpec)) continue;

    // Skip dated YYYY-MM-DD snapshots when the canonical undated model exists in OpenRouter.
    if (mrDatedSnapshotRegex.IsMatch(slug)) {
     string baseId = prefix + "/" + mrDatedSnapshotRegex.Replace(slug, "");
     if (allRawSlugs.Contains(baseId)) continue;
    }

    decimal inputUsd1M = NormalizeRadarDecimal(promptPerToken * 1000000m);
    decimal outputUsd1M = NormalizeRadarDecimal(compPerToken * 1000000m);
    decimal? cacheReadUsd1M = null;
    object crObj;
    decimal crPerToken;
    if (pricing.TryGetValue("input_cache_read", out crObj)
     && TryParseRadarDecimal(crObj, out crPerToken)
     && crPerToken >= 0m) {
     cacheReadUsd1M = NormalizeRadarDecimal(crPerToken * 1000000m);
    }

    object spObj;
    var supportedParams = mDict.TryGetValue("supported_parameters", out spObj) ? (spObj as IList) : null;
    bool hasTools = HasListTokenIgnoreCase(supportedParams, "tools")
     || HasListTokenIgnoreCase(supportedParams, "tool_choice");
    bool hasReasoning = HasListTokenIgnoreCase(supportedParams, "reasoning")
     || HasListTokenIgnoreCase(supportedParams, "include_reasoning");
    if (!hasReasoning) {
     object reasonObj;
     if (mDict.TryGetValue("reasoning", out reasonObj) && reasonObj is Dictionary<string, object>) {
      hasReasoning = true;
     }
    }

    object createdObj;
    long createdUnix = mDict.TryGetValue("created", out createdObj) ? ParseRadarLong(createdObj, 0L) : 0L;

    bool isFreeDup = false;
    if (id.EndsWith(":free", StringComparison.OrdinalIgnoreCase)) {
     string basePaid = id.Substring(0, id.Length - 5);
     if (paidBaseIds.Contains(basePaid)) isFreeDup = true;
    }

    bool isPreviewDup = false;
    if (id.EndsWith("-preview", StringComparison.OrdinalIgnoreCase)) {
     string baseGa = id.Substring(0, id.Length - 8);
     if (allRawSlugs.Contains(baseGa)) isPreviewDup = true;
    }

    targetCandidates.Add(new ModelRadarCandidate {
     Item = new ModelRadarItem {
      id = id,
      name = name,
      provider = vendorSpec.DisplayName,
      input_usd_1m = inputUsd1M,
      output_usd_1m = outputUsd1M,
      cache_read_usd_1m = cacheReadUsd1M,
      context_length = contextLen,
      max_output = maxOut,
      vision = hasVision,
      tools = hasTools,
      reasoning = hasReasoning,
      is_free = isFree,
      official_verified = false
     },
     VendorPriority = vendorSpec.Priority,
     VendorQuota = vendorSpec.Quota,
     CreatedUnix = createdUnix,
     IsUtility = mrUtilityModelRegex.IsMatch(slug),
     IsFreeDuplicate = isFreeDup,
     IsPreviewDuplicate = isPreviewDup,
     IsCoreBenchmark = mrCoreBenchmarkRegex.IsMatch(id),
     IsSupplemented = false
    });
   }

   // Drop identical-price "-pro" twin variants when the base model has the exact same pricing & context.
   var baseModelIndex = new Dictionary<string, ModelRadarItem>(StringComparer.OrdinalIgnoreCase);
   for (int i = 0; i < targetCandidates.Count; i++) {
    var item = targetCandidates[i].Item;
    if (item != null && !string.IsNullOrEmpty(item.id) && !baseModelIndex.ContainsKey(item.id)) {
     baseModelIndex[item.id] = item;
    }
   }
   for (int i = targetCandidates.Count - 1; i >= 0; i--) {
    var item = targetCandidates[i].Item;
    if (item == null || string.IsNullOrEmpty(item.id)) continue;
    if (item.id.EndsWith("-pro", StringComparison.OrdinalIgnoreCase)) {
     string baseId = item.id.Substring(0, item.id.Length - 4);
     ModelRadarItem baseItem;
     if (baseModelIndex.TryGetValue(baseId, out baseItem)
      && baseItem.input_usd_1m == item.input_usd_1m
      && baseItem.output_usd_1m == item.output_usd_1m
      && baseItem.context_length == item.context_length) {
      targetCandidates.RemoveAt(i);
     }
    }
   }

   freeEndpoints.Sort(delegate(ModelRadarFreeEndpoint a, ModelRadarFreeEndpoint b) {
    int c = b.context_length.CompareTo(a.context_length);
    if (c != 0) return c;
    return StringComparer.OrdinalIgnoreCase.Compare(a.id, b.id);
   });

   ok = totalActiveParsed > 0;
  } catch (Exception) {
   targetCandidates.Clear();
   freeEndpoints.Clear();
   totalActiveParsed = 0;
   ok = false;
  }
 }

 static List<ModelRadarHfItem> ParseHfTrendingModels(string raw, out bool ok) {
  var result = new List<ModelRadarHfItem>();
  ok = false;
  if (!IsLikelyValidJson(raw)) return result;

  try {
   var arr = Codec().DeserializeObject(raw) as object[];
   if (arr == null || arr.Length == 0) return result;

   var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   for (int i = 0; i < arr.Length; i++) {
    var dict = arr[i] as Dictionary<string, object>;
    if (dict == null) continue;
    string id = GetDictString(dict, "id").Trim();
    if (string.IsNullOrEmpty(id)) id = GetDictString(dict, "modelId").Trim();
    if (string.IsNullOrEmpty(id) || id.Length > 140 || id.IndexOf(' ') >= 0) continue;
    if (!seen.Add(id)) continue;

    string url = "https://huggingface.co/" + id;
    Uri u;
    if (!Uri.TryCreate(url, UriKind.Absolute, out u) || !IsSafeHttpsUri(u)) continue;

    object likesObj, dlObj, scoreObj;
    int likes = dict.TryGetValue("likes", out likesObj) ? Math.Max(0, ParseRadarInt(likesObj, 0)) : 0;
    long downloads = dict.TryGetValue("downloads", out dlObj) ? Math.Max(0L, ParseRadarLong(dlObj, 0L)) : 0L;
    int score = dict.TryGetValue("trendingScore", out scoreObj) ? Math.Max(0, ParseRadarInt(scoreObj, 0)) : 0;
    string tag = TruncateRadarText(GetDictString(dict, "pipeline_tag"), 40);

    result.Add(new ModelRadarHfItem {
     id = id,
     likes = likes,
     downloads = downloads,
     trendingScore = score,
     tag = tag,
     url = u.AbsoluteUri
    });
   }

   result.Sort(delegate(ModelRadarHfItem a, ModelRadarHfItem b) {
    int c = b.trendingScore.CompareTo(a.trendingScore);
    if (c != 0) return c;
    c = b.likes.CompareTo(a.likes);
    if (c != 0) return c;
    return b.downloads.CompareTo(a.downloads);
   });

   if (result.Count > ModelRadarMaxHfTrending) {
    result.RemoveRange(ModelRadarMaxHfTrending, result.Count - ModelRadarMaxHfTrending);
   }

   ok = result.Count > 0;
  } catch (Exception) {
   result.Clear();
   ok = false;
  }
  return result;
 }

 static void CrossVerifyAndSupplement(
  List<ModelRadarCandidate> candidates,
  Dictionary<string, List<GenAiPriceEntry>> officialByVendor,
  bool openRouterOk,
  out int verifiedOrSupplementedCount) {
  verifiedOrSupplementedCount = 0;
  if (officialByVendor == null || officialByVendor.Count == 0) return;

  var existingIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  for (int i = 0; i < candidates.Count; i++) {
   var cand = candidates[i];
   if (cand == null || cand.Item == null) continue;
   existingIds.Add(cand.Item.id);

   List<GenAiPriceEntry> entries;
   if (!officialByVendor.TryGetValue(cand.Item.provider, out entries) || entries.Count == 0) continue;

   string id = cand.Item.id ?? "";
   int slash = id.IndexOf('/');
   string slug = slash >= 0 && slash < id.Length - 1 ? id.Substring(slash + 1) : id;

   for (int j = 0; j < entries.Count; j++) {
    var gp = entries[j];
    if (!MatchesGenAiEntry(gp, slug)) continue;

    cand.Item.official_verified = true;
    gp.MatchedOpenRouter = true;
    verifiedOrSupplementedCount++;

    if (!cand.Item.cache_read_usd_1m.HasValue && gp.CacheReadMtok.HasValue) {
     cand.Item.cache_read_usd_1m = gp.CacheReadMtok;
    }
    if (cand.Item.context_length <= 0 && gp.ContextWindow > 0) {
     cand.Item.context_length = gp.ContextWindow;
    }
    break;
   }
  }

  // Supplement iconic core official models present in genai-prices but missing from OpenRouter.
  for (int i = 0; i < mrCoreSupplements.Length; i++) {
   var spec = mrCoreSupplements[i];
   if (existingIds.Contains(spec.OutputId)) continue;
   ModelRadarVendorSpec vendorSpec;
   if (!mrVendorByGenAiProvider.TryGetValue(spec.GenAiProviderId, out vendorSpec)) continue;
   List<GenAiPriceEntry> entries;
   if (!officialByVendor.TryGetValue(vendorSpec.DisplayName, out entries)) continue;

   GenAiPriceEntry matchedEntry = null;
   for (int j = 0; j < entries.Count; j++) {
    if (string.Equals(entries[j].ModelId, spec.GenAiModelId, StringComparison.OrdinalIgnoreCase)) {
     matchedEntry = entries[j];
     break;
    }
   }
   if (matchedEntry == null || matchedEntry.MatchedOpenRouter) continue;

   string displayName = string.IsNullOrEmpty(matchedEntry.DisplayName)
    ? spec.FallbackName
    : (vendorSpec.DisplayName + ": " + matchedEntry.DisplayName);
   if (displayName.StartsWith(vendorSpec.DisplayName + ": " + vendorSpec.DisplayName, StringComparison.OrdinalIgnoreCase)) {
    displayName = vendorSpec.DisplayName + ": " + matchedEntry.DisplayName.Substring(vendorSpec.DisplayName.Length).Trim();
   }

   candidates.Add(new ModelRadarCandidate {
    Item = new ModelRadarItem {
     id = spec.OutputId,
     name = TruncateRadarText(displayName, 90),
     provider = vendorSpec.DisplayName,
     input_usd_1m = matchedEntry.InputMtok,
     output_usd_1m = matchedEntry.OutputMtok,
     cache_read_usd_1m = matchedEntry.CacheReadMtok,
     context_length = matchedEntry.ContextWindow > 0 ? matchedEntry.ContextWindow : spec.FallbackContext,
     max_output = spec.FallbackMaxOutput,
     vision = spec.Vision,
     tools = spec.Tools,
     reasoning = spec.Reasoning,
     is_free = matchedEntry.InputMtok == 0m && matchedEntry.OutputMtok == 0m,
     official_verified = true
    },
    VendorPriority = vendorSpec.Priority,
    VendorQuota = vendorSpec.Quota,
    CreatedUnix = 1765000000L,
    IsUtility = false,
    IsFreeDuplicate = false,
    IsPreviewDuplicate = false,
    IsCoreBenchmark = mrCoreBenchmarkRegex.IsMatch(spec.OutputId),
    IsSupplemented = true
   });
   existingIds.Add(spec.OutputId);
   verifiedOrSupplementedCount++;
  }

  // Fallback bootstrap: if OpenRouter failed and no cached models exist, populate from official genai-prices entries.
  if (!openRouterOk && candidates.Count < 30) {
   foreach (var kv in officialByVendor) {
    ModelRadarVendorSpec vendorSpec;
    if (!mrVendorByDisplay.TryGetValue(kv.Key, out vendorSpec)) continue;
    var list = kv.Value;
    for (int i = 0; i < list.Count; i++) {
     var gp = list[i];
     if (mrUtilityModelRegex.IsMatch(gp.ModelId)) continue;
     string slug = gp.ModelId;
     if (slug.StartsWith("amazon.", StringComparison.OrdinalIgnoreCase)) slug = slug.Substring(7);
     string outId = vendorSpec.CanonicalPrefix + "/" + slug;
     if (existingIds.Contains(outId)) continue;

     string label = string.IsNullOrEmpty(gp.DisplayName) ? slug : gp.DisplayName;
     candidates.Add(new ModelRadarCandidate {
      Item = new ModelRadarItem {
       id = outId,
       name = TruncateRadarText(vendorSpec.DisplayName + ": " + label, 90),
       provider = vendorSpec.DisplayName,
       input_usd_1m = gp.InputMtok,
       output_usd_1m = gp.OutputMtok,
       cache_read_usd_1m = gp.CacheReadMtok,
       context_length = gp.ContextWindow > 0 ? gp.ContextWindow : 128000,
       max_output = 16384,
       vision = false,
       tools = true,
       reasoning = false,
       is_free = gp.InputMtok == 0m && gp.OutputMtok == 0m,
       official_verified = true
      },
      VendorPriority = vendorSpec.Priority,
      VendorQuota = vendorSpec.Quota,
      CreatedUnix = 0L,
      IsUtility = false,
      IsFreeDuplicate = false,
      IsSupplemented = true
     });
     existingIds.Add(outId);
     verifiedOrSupplementedCount++;
    }
   }
  }
 }

 static int CompareCandidateForSelection(ModelRadarCandidate a, ModelRadarCandidate b) {
  int c = a.IsUtility.CompareTo(b.IsUtility);
  if (c != 0) return c;
  c = a.IsFreeDuplicate.CompareTo(b.IsFreeDuplicate);
  if (c != 0) return c;
  c = a.IsPreviewDuplicate.CompareTo(b.IsPreviewDuplicate);
  if (c != 0) return c;
  c = b.CreatedUnix.CompareTo(a.CreatedUnix);
  if (c != 0) return c;
  c = b.Item.official_verified.CompareTo(a.Item.official_verified);
  if (c != 0) return c;
  c = b.Item.context_length.CompareTo(a.Item.context_length);
  if (c != 0) return c;
  c = b.Item.output_usd_1m.CompareTo(a.Item.output_usd_1m);
  if (c != 0) return c;
  return StringComparer.OrdinalIgnoreCase.Compare(a.Item.id, b.Item.id);
 }

 static List<ModelRadarItem> SelectAndOrderRadarModels(List<ModelRadarCandidate> candidates, int maxModels) {
  var selected = new List<ModelRadarCandidate>(Math.Min(maxModels, candidates.Count));
  var selectedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

  var groups = new Dictionary<string, List<ModelRadarCandidate>>(StringComparer.OrdinalIgnoreCase);
  for (int i = 0; i < candidates.Count; i++) {
   var cand = candidates[i];
   if (cand == null || cand.Item == null) continue;
   List<ModelRadarCandidate> grp;
   if (!groups.TryGetValue(cand.Item.provider, out grp)) {
    grp = new List<ModelRadarCandidate>();
    groups[cand.Item.provider] = grp;
   }
   grp.Add(cand);
  }

  var orderedGroups = groups.Values
   .OrderBy(g => g[0].VendorPriority)
   .ToList();

  var overflow = new List<ModelRadarCandidate>();
  for (int gIdx = 0; gIdx < orderedGroups.Count; gIdx++) {
   var grp = orderedGroups[gIdx];
   int quota = grp[0].VendorQuota;
   if (grp.Count <= quota) {
    grp.Sort(CompareCandidateForSelection);
    for (int i = 0; i < grp.Count; i++) {
     if (selectedIds.Add(grp[i].Item.id)) selected.Add(grp[i]);
    }
    continue;
   }

   // Balance newest flagship models, core verified benchmarks, and remaining verified mainstream models within provider quota.
   var benchmarkPool = grp.Where(x => x.IsCoreBenchmark).ToList();
   benchmarkPool.Sort(CompareCandidateForSelection);
   var verifiedPool = grp.Where(x => x.Item.official_verified && !x.IsUtility && !x.IsFreeDuplicate && !x.IsPreviewDuplicate).ToList();
   verifiedPool.Sort(CompareCandidateForSelection);
   var allPool = new List<ModelRadarCandidate>(grp);
   allPool.Sort(CompareCandidateForSelection);

   var picked = new List<ModelRadarCandidate>(quota);
   var pickedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

   int benchmarkCap = Math.Min(benchmarkPool.Count, Math.Max(2, quota / 3));
   for (int i = 0; i < benchmarkPool.Count && picked.Count < benchmarkCap; i++) {
    if (pickedIds.Add(benchmarkPool[i].Item.id)) picked.Add(benchmarkPool[i]);
   }
   int newestTarget = Math.Min(quota, picked.Count + Math.Max(1, (int)Math.Ceiling((quota - picked.Count) * 0.55)));
   for (int i = 0; i < allPool.Count && picked.Count < newestTarget; i++) {
    if (pickedIds.Add(allPool[i].Item.id)) picked.Add(allPool[i]);
   }
   for (int i = 0; i < verifiedPool.Count && picked.Count < quota; i++) {
    if (pickedIds.Add(verifiedPool[i].Item.id)) picked.Add(verifiedPool[i]);
   }
   for (int i = 0; i < allPool.Count && picked.Count < quota; i++) {
    if (pickedIds.Add(allPool[i].Item.id)) picked.Add(allPool[i]);
   }

   for (int i = 0; i < picked.Count; i++) {
    if (selectedIds.Add(picked[i].Item.id)) selected.Add(picked[i]);
   }
   for (int i = 0; i < allPool.Count; i++) {
    if (!pickedIds.Contains(allPool[i].Item.id)) overflow.Add(allPool[i]);
   }
  }

  if (selected.Count < maxModels && overflow.Count > 0) {
   overflow.Sort(delegate(ModelRadarCandidate a, ModelRadarCandidate b) {
    int c = a.IsUtility.CompareTo(b.IsUtility);
    if (c != 0) return c;
    c = a.IsFreeDuplicate.CompareTo(b.IsFreeDuplicate);
    if (c != 0) return c;
    c = a.VendorPriority.CompareTo(b.VendorPriority);
    if (c != 0) return c;
    c = b.Item.official_verified.CompareTo(a.Item.official_verified);
    if (c != 0) return c;
    c = b.CreatedUnix.CompareTo(a.CreatedUnix);
    if (c != 0) return c;
    return b.Item.context_length.CompareTo(a.Item.context_length);
   });
   for (int i = 0; i < overflow.Count && selected.Count < maxModels; i++) {
    if (selectedIds.Add(overflow[i].Item.id)) selected.Add(overflow[i]);
   }
  }

  if (selected.Count > maxModels) {
   selected.Sort(delegate(ModelRadarCandidate a, ModelRadarCandidate b) {
    int c = a.VendorPriority.CompareTo(b.VendorPriority);
    if (c != 0) return c;
    return CompareCandidateForSelection(a, b);
   });
   selected.RemoveRange(maxModels, selected.Count - maxModels);
  }

  // Final output sort: provider priority -> price tier (output + input desc) -> context length desc -> id asc.
  selected.Sort(delegate(ModelRadarCandidate a, ModelRadarCandidate b) {
   int c = a.VendorPriority.CompareTo(b.VendorPriority);
   if (c != 0) return c;
   decimal totalA = a.Item.output_usd_1m + a.Item.input_usd_1m;
   decimal totalB = b.Item.output_usd_1m + b.Item.input_usd_1m;
   c = totalB.CompareTo(totalA);
   if (c != 0) return c;
   c = b.Item.context_length.CompareTo(a.Item.context_length);
   if (c != 0) return c;
   c = b.Item.official_verified.CompareTo(a.Item.official_verified);
   if (c != 0) return c;
   return StringComparer.OrdinalIgnoreCase.Compare(a.Item.id, b.Item.id);
  });

  var output = new List<ModelRadarItem>(selected.Count);
  for (int i = 0; i < selected.Count; i++) {
   output.Add(selected[i].Item);
  }
  return output;
 }

 static ModelRadarPayload TryParseExistingModelRadarCache(string raw) {
  if (!IsLikelyValidJson(raw)) return null;
  try {
   var parsed = Codec().Deserialize<ModelRadarPayload>(raw);
   if (parsed == null) return null;
   if (parsed.models == null) parsed.models = new List<ModelRadarItem>();
   if (parsed.free_endpoints == null) parsed.free_endpoints = new List<ModelRadarFreeEndpoint>();
   if (parsed.hf_trending == null) parsed.hf_trending = new List<ModelRadarHfItem>();
   return parsed;
  } catch (Exception) {
   return null;
  }
 }

 internal static string BuildModelRadarJson(
  string openRouterRaw,
  string genaiPricesRaw,
  string hfTrendingRaw,
  string existingCacheRaw,
  decimal usdCny) {
  DateTime utcNow = DateTime.UtcNow;
  decimal safeUsdCny = (usdCny >= 6.0m && usdCny <= 8.5m)
   ? NormalizeRadarDecimal(usdCny)
   : ModelRadarFallbackUsdCny;

  ModelRadarPayload existing = TryParseExistingModelRadarCache(existingCacheRaw);

  List<ModelRadarCandidate> candidates;
  List<ModelRadarFreeEndpoint> freeEndpoints;
  int orActiveCount;
  bool orOk;
  ParseOpenRouterModels(openRouterRaw, out candidates, out freeEndpoints, out orActiveCount, out orOk);

  int gpProviderCount;
  bool gpOk;
  var officialByVendor = ParseGenAiPricesOfficial(genaiPricesRaw, utcNow, out gpProviderCount, out gpOk);

  bool hfOk;
  var hfTrending = ParseHfTrendingModels(hfTrendingRaw, out hfOk);

  if (!orOk && !gpOk && !hfOk) {
   return null;
  }

  if (!orOk && existing != null && existing.models.Count > 0) {
   for (int i = 0; i < existing.models.Count; i++) {
    var m = existing.models[i];
    if (m == null || string.IsNullOrWhiteSpace(m.id)) continue;
    ModelRadarVendorSpec vendorSpec;
    if (!mrVendorByDisplay.TryGetValue(m.provider ?? "", out vendorSpec)) {
     int slash = m.id.IndexOf('/');
     string prefix = slash > 0 ? m.id.Substring(0, slash) : "";
     if (!mrVendorByPrefix.TryGetValue(prefix, out vendorSpec)) continue;
    }
    candidates.Add(new ModelRadarCandidate {
     Item = m,
     VendorPriority = vendorSpec.Priority,
     VendorQuota = vendorSpec.Quota,
     CreatedUnix = 0L,
     IsUtility = false,
     IsFreeDuplicate = false,
     IsSupplemented = false
    });
   }
   if (existing.free_endpoints.Count > 0) {
    freeEndpoints = new List<ModelRadarFreeEndpoint>(existing.free_endpoints);
   }
  }

  int gpVerifiedCount = 0;
  if (gpOk) {
   CrossVerifyAndSupplement(candidates, officialByVendor, orOk, out gpVerifiedCount);
  } else if (orOk && existing != null && existing.models.Count > 0) {
   var prevVerified = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   for (int i = 0; i < existing.models.Count; i++) {
    var m = existing.models[i];
    if (m != null && m.official_verified && !string.IsNullOrEmpty(m.id)) {
     prevVerified.Add(m.id);
    }
   }
   for (int i = 0; i < candidates.Count; i++) {
    if (prevVerified.Contains(candidates[i].Item.id)) {
     candidates[i].Item.official_verified = true;
    }
   }
  }

  if (!hfOk && existing != null && existing.hf_trending.Count > 0) {
   hfTrending = existing.hf_trending.Take(ModelRadarMaxHfTrending).ToList();
  }

  var finalModels = SelectAndOrderRadarModels(candidates, ModelRadarMaxModels);

  int finalVerifiedInList = 0;
  for (int i = 0; i < finalModels.Count; i++) {
   if (finalModels[i].official_verified) finalVerifiedInList++;
  }

  var sourceMap = new Dictionary<string, ModelRadarSourceStatus>(3, StringComparer.Ordinal);
  sourceMap["openrouter"] = new ModelRadarSourceStatus {
   ok = orOk,
   count = orOk ? orActiveCount : finalModels.Count
  };
  sourceMap["genai_prices"] = new ModelRadarSourceStatus {
   ok = gpOk,
   count = gpOk ? (finalVerifiedInList > 0 ? finalVerifiedInList : (gpVerifiedCount > 0 ? gpVerifiedCount : gpProviderCount)) : 0
  };
  sourceMap["hf_trending"] = new ModelRadarSourceStatus {
   ok = hfOk,
   count = hfTrending.Count
  };

  var payload = new ModelRadarPayload {
   updated_at = utcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
   usd_cny = safeUsdCny,
   sources = sourceMap,
   models = finalModels,
   free_endpoints = freeEndpoints,
   hf_trending = hfTrending
  };

  var codec = Codec();
  string serialized = codec.Serialize(payload);
  var utf8NoBom = new UTF8Encoding(false);
  while (utf8NoBom.GetByteCount(serialized) > ModelRadarMaxPayloadBytes && payload.models.Count > 40) {
   int trim = Math.Max(1, payload.models.Count - 10);
   payload.models.RemoveRange(trim, payload.models.Count - trim);
   serialized = codec.Serialize(payload);
  }
  return serialized;
 }

 static async Task<string> FetchRadarSourceSafeAsync(HttpClient first, HttpClient second, string url) {
  try {
   return await FetchStringOrderedAsync(first, second, url, ApiAccept);
  } catch (Exception) {
   return null;
  }
 }

 internal static async Task<string> BuildModelRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   string livePath = Path.Combine(cacheDir, "live-model-radar.json");
   try {
    if (File.Exists(livePath)) {
     string content = File.ReadAllText(livePath, Encoding.UTF8);
     if (IsLikelyValidJson(content)) existingRaw = content;
    }
   } catch (Exception) { }
  }

  decimal usdCny = ReadModelRadarUsdCny(cacheDir);

  var orTask = FetchRadarSourceSafeAsync(primary, fallback, OpenRouterModelsUrl);
  var gpTask = FetchRadarSourceSafeAsync(primary, fallback, GenAiPricesDataUrl);
  var hfTask = FetchRadarSourceSafeAsync(primary, fallback, HfTrendingModelsUrl);

  await Task.WhenAll(orTask, gpTask, hfTask);

  string orRaw = orTask.Result;
  string gpRaw = gpTask.Result;
  string hfRaw = hfTask.Result;

  return await Task.Run(() => BuildModelRadarJson(orRaw, gpRaw, hfRaw, existingRaw, usdCny));
 }

 internal static void SaveModelRadarCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid model radar cache payload");
  }
  string livePath = Path.Combine(cacheDir, "live-model-radar.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncModelRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-model-radar.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, ModelRadarTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["model-radar.jsonState"] = "ok";
    data["model-radar.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm");
   }
   return;
  }

  try {
   string payload = await BuildModelRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   if (!IsLikelyValidJson(payload)) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["model-radar.jsonState"] = "error"; }
    }
    return;
   }
   SaveLiveCache("model-radar.json", payload);
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["model-radar.jsonState"] = "error"; }
   }
  }
 }
}
