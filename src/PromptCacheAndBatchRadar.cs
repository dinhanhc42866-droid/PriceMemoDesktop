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

partial class PriceMemoLive {
 internal static readonly TimeSpan ApiDiscountsRadarTtl = TimeSpan.FromMinutes(240);

 const string PcbGenAiPricesUrl = "https://raw.githubusercontent.com/pydantic/genai-prices/main/prices/data.json";
 const decimal PcbFallbackUsdCny = 7.25m;
 const decimal PcbMinUsdCny = 6.0m;
 const decimal PcbMaxUsdCny = 8.5m;
 const int PcbMaxItems = 80;
 const int PcbMaxPayloadBytes = 30 * 1024;
 const int PcbMaxResponseBytes = 4 * 1024 * 1024;
 const int PcbFetchTimeoutSeconds = 12;
 const int PcbPrimaryAttemptTimeoutSeconds = 7;
 const int PcbCliffMinStartTokens = 64000;
 const decimal PcbCliffMinRatio = 1.2m;
 const int PcbMaxNameLength = 52;
 const int PcbMaxCliffWarningLength = 32;

 static readonly TimeSpan pcbRegexTimeout = TimeSpan.FromMilliseconds(500);
 static readonly Regex pcbUsdCnyHeadRegex = new Regex(@"""usd_cny""\s*:\s*([0-9]+(?:\.[0-9]+)?)", RegexOptions.Compiled, pcbRegexTimeout);
 static readonly Regex pcbWhitespaceRegex = new Regex(@"\s+", RegexOptions.Compiled, pcbRegexTimeout);
 static readonly Regex pcbControlCharRegex = new Regex(@"[\x00-\x08\x0B\x0C\x0E-\x1F\x7F]", RegexOptions.Compiled, pcbRegexTimeout);
 static readonly Regex pcbHtmlPrefixRegex = new Regex(@"\A[\uFEFF\s]*(?:<!DOCTYPE\b|<html\b)", RegexOptions.Compiled | RegexOptions.IgnoreCase, pcbRegexTimeout);
 static readonly Regex pcbUtilityModelRegex = new Regex(@"(?i)(?:^|[-/_:])(guard|safeguard|embed|embedding|moderation|tts|transcribe|realtime|audio-preview|lyria|whisper|dall-e|sora|imagen|veo|image-preview|image-\d|gpt-image|nano-banana|search-preview|deep-research|computer-use|babbage|davinci|curie|text-ada|customtools|omni-\d|voxtral)(?:$|[-/_:\d])", RegexOptions.Compiled, pcbRegexTimeout);
 static readonly Regex pcbNonBatchModelRegex = new Regex(@"(?i)(?:^|[-/_:])(realtime|audio|tts|whisper|transcribe|dall-e|image|sora|imagen|veo|lyria|moderation|safeguard|guard|embed|embedding|search-preview|deep-research|computer-use|nano-banana|omni-\d|voxtral)(?:$|[-/_:\d])", RegexOptions.Compiled, pcbRegexTimeout);
 static readonly Regex pcbIsoDateSuffixRegex = new Regex(@"-(?:20\d{2}-\d{2}-\d{2}|20\d{6})$", RegexOptions.Compiled, pcbRegexTimeout);
 static readonly Regex pcbShortDateSuffixRegex = new Regex(@"-(?:0[1-9]|1[0-2])(?:0[1-9]|[12]\d|3[01])$", RegexOptions.Compiled, pcbRegexTimeout);
 static readonly Regex pcbClaudeDashVersionRegex = new Regex(@"(?i)\b(claude-(?:(?:opus|sonnet|haiku)-)?\d+)-(\d+)(?=$|-)", RegexOptions.Compiled, pcbRegexTimeout);
 static readonly Regex pcbClaudeZeroMinorRegex = new Regex(@"(?i)\b(claude-(?:opus|sonnet|haiku)-\d+)\.0(?=$|-)", RegexOptions.Compiled, pcbRegexTimeout);
 static readonly Regex pcbVendorPrefixNameRegex = new Regex(@"(?i)\A(?:OpenAI|Anthropic|Google|DeepSeek|Qwen|Alibaba|Z\.ai|Zhipu|MoonshotAI|Moonshot|MiniMax|xAI|SpaceXSI|Meta|Mistral|ByteDance\s+Seed|ByteDance|Amazon|Cohere)\s*:\s*", RegexOptions.Compiled, pcbRegexTimeout);
 static readonly Regex pcbLegacyModelRegex = new Regex(@"(?i)(?:^|/)(?:gpt-3\.5|claude-2(?:\.|$)|claude-instant|claude-3-(?:sonnet|opus|haiku)$|gemini-1\.0|command-light|command-nightly|mistral-tiny|mistral-7b|mixtral-8x7b)", RegexOptions.Compiled, pcbRegexTimeout);

 public sealed class ApiDiscountsSummary {
  public int cache_supported_count { get; set; }
  public int batch_supported_count { get; set; }
  public int cliff_model_count { get; set; }
  public int max_cache_save_pct { get; set; }
 }

 public sealed class ApiDiscountItem {
  public string model_id { get; set; }
  public string name { get; set; }
  public string vendor { get; set; }
  public decimal input_usd_1m { get; set; }
  public decimal cache_read_usd_1m { get; set; }
  public decimal cache_write_usd_1m { get; set; }
  public int cache_save_pct { get; set; }
  public int batch_discount_pct { get; set; }
  public decimal batch_input_usd_1m { get; set; }
  public int cliff_threshold_k { get; set; }
  public decimal cliff_input_usd_1m { get; set; }
  public string cliff_warning { get; set; }
 }

 public sealed class ApiDiscountsRadarPayload {
  public string updated_at { get; set; }
  public decimal usd_cny { get; set; }
  public ApiDiscountsSummary summary { get; set; }
  public List<ApiDiscountItem> items { get; set; }
 }

 sealed class PcbVendorSpec {
  public string DisplayName;
  public string CanonicalPrefix;
  public int Priority;
  public int Quota;
  public PcbVendorSpec(string displayName, string canonicalPrefix, int priority, int quota) {
   DisplayName = displayName;
   CanonicalPrefix = canonicalPrefix;
   Priority = priority;
   Quota = quota;
  }
 }

 sealed class PcbCliffInfo {
  public int ThresholdK;
  public decimal CliffInputUsd1m;
  public string Warning;
 }

 sealed class PcbModelCandidate {
  public string ModelId;
  public string Name;
  public string Vendor;
  public int VendorPriority;
  public int VendorQuota;
  public decimal InputUsd1m;
  public decimal CacheReadUsd1m;
  public decimal CacheWriteUsd1m;
  public int CliffThresholdK;
  public decimal CliffInputUsd1m;
  public string CliffWarning;
  public bool FromOfficialGenAi;
  public bool FromGenAiOpenRouter;
  public bool InModelRadar;
  public bool OfficialVerified;
  public bool IsLegacy;
  public bool IsRestoredFromCache;
 }

 static readonly Dictionary<string, PcbVendorSpec> pcbVendorByKey = BuildPcbVendorMap();

 static Dictionary<string, PcbVendorSpec> BuildPcbVendorMap() {
  var openai = new PcbVendorSpec("OpenAI", "openai", 1, 14);
  var anthropic = new PcbVendorSpec("Anthropic", "anthropic", 2, 11);
  var google = new PcbVendorSpec("Google", "google", 3, 11);
  var deepseek = new PcbVendorSpec("DeepSeek", "deepseek", 4, 6);
  var qwen = new PcbVendorSpec("Qwen", "qwen", 5, 8);
  var zhipu = new PcbVendorSpec("Zhipu", "z-ai", 6, 6);
  var moonshot = new PcbVendorSpec("Moonshot", "moonshotai", 7, 4);
  var minimax = new PcbVendorSpec("MiniMax", "minimax", 8, 5);
  var xai = new PcbVendorSpec("xAI", "x-ai", 9, 5);
  var mistral = new PcbVendorSpec("Mistral", "mistralai", 10, 4);
  var meta = new PcbVendorSpec("Meta", "meta-llama", 11, 2);
  var amazon = new PcbVendorSpec("Amazon", "amazon", 12, 2);
  var bytedance = new PcbVendorSpec("ByteDance", "bytedance", 13, 2);
  var cohere = new PcbVendorSpec("Cohere", "cohere", 14, 1);

  var map = new Dictionary<string, PcbVendorSpec>(StringComparer.OrdinalIgnoreCase);
  map["openai"] = openai;
  map["anthropic"] = anthropic;
  map["google"] = google;
  map["deepseek"] = deepseek;
  map["qwen"] = qwen;
  map["alibaba"] = qwen;
  map["dashscope"] = qwen;
  map["z-ai"] = zhipu;
  map["zhipu"] = zhipu;
  map["zhipuai"] = zhipu;
  map["thudm"] = zhipu;
  map["moonshotai"] = moonshot;
  map["moonshot"] = moonshot;
  map["minimax"] = minimax;
  map["x-ai"] = xai;
  map["xai"] = xai;
  map["mistral"] = mistral;
  map["mistralai"] = mistral;
  map["meta"] = meta;
  map["meta-llama"] = meta;
  map["aws"] = amazon;
  map["amazon"] = amazon;
  map["bytedance"] = bytedance;
  map["bytedance-seed"] = bytedance;
  map["cohere"] = cohere;
  return map;
 }

 static bool PcbRegexIsMatch(Regex regex, string input) {
  if (regex == null || string.IsNullOrEmpty(input)) return false;
  try {
   return regex.IsMatch(input);
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static string PcbRegexReplace(Regex regex, string input, string replacement) {
  if (regex == null || string.IsNullOrEmpty(input)) return input ?? "";
  try {
   return regex.Replace(input, replacement);
  } catch (RegexMatchTimeoutException) {
   return input;
  }
 }

 static string PcbCleanText(string raw, int maxLen) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  string s = PcbRegexReplace(pcbControlCharRegex, raw, " ");
  s = PcbRegexReplace(pcbWhitespaceRegex, s, " ").Trim();
  if (maxLen > 0 && s.Length > maxLen) {
   int cut = maxLen;
   if (cut > 0 && char.IsHighSurrogate(s[cut - 1])) cut--;
   s = s.Substring(0, cut).TrimEnd();
  }
  return s;
 }

 static string PcbGetString(Dictionary<string, object> dict, string key) {
  object val;
  if (dict == null || !dict.TryGetValue(key, out val) || val == null) return "";
  return Convert.ToString(val, CultureInfo.InvariantCulture) ?? "";
 }

 static bool PcbGetBool(Dictionary<string, object> dict, string key, bool fallback) {
  object val;
  if (dict == null || !dict.TryGetValue(key, out val) || val == null) return fallback;
  if (val is bool) return (bool)val;
  string s = Convert.ToString(val, CultureInfo.InvariantCulture);
  if (string.IsNullOrWhiteSpace(s)) return fallback;
  s = s.Trim();
  if (string.Equals(s, "true", StringComparison.OrdinalIgnoreCase) || s == "1") return true;
  if (string.Equals(s, "false", StringComparison.OrdinalIgnoreCase) || s == "0") return false;
  return fallback;
 }

 static decimal PcbNormalizeDecimal(decimal value) {
  decimal rounded = Math.Round(value, 4, MidpointRounding.AwayFromZero);
  if (rounded == 0m) return 0m;
  decimal clean;
  if (decimal.TryParse(rounded.ToString("0.####", CultureInfo.InvariantCulture), NumberStyles.Number, CultureInfo.InvariantCulture, out clean)) {
   return clean;
  }
  return rounded;
 }

 static bool PcbTryParseDecimal(object raw, out decimal value) {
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

 static int PcbParseInt(object raw, int fallback) {
  if (raw == null) return fallback;
  if (raw is int) return (int)raw;
  if (raw is long) {
   long lv = (long)raw;
   if (lv >= int.MinValue && lv <= int.MaxValue) return (int)lv;
   return lv > int.MaxValue ? int.MaxValue : fallback;
  }
  decimal dv;
  if (PcbTryParseDecimal(raw, out dv)) {
   decimal r = Math.Round(dv, 0, MidpointRounding.AwayFromZero);
   if (r >= 0m && r <= int.MaxValue) return (int)r;
  }
  return fallback;
 }

 static decimal PcbClampUsdCny(decimal candidate) {
  if (candidate >= PcbMinUsdCny && candidate <= PcbMaxUsdCny) {
   return PcbNormalizeDecimal(candidate);
  }
  return PcbFallbackUsdCny;
 }

 static bool PcbIsValidUsdCny(decimal candidate) {
  return candidate >= PcbMinUsdCny && candidate <= PcbMaxUsdCny;
 }

 internal static decimal ReadApiDiscountsUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return PcbFallbackUsdCny;
  string[] candidates = new string[] {
   Path.Combine(cacheDir, "live-model-radar.json"),
   Path.Combine(cacheDir, "live-sms-prices.json")
  };
  for (int i = 0; i < candidates.Length; i++) {
   string path = candidates[i];
   if (!File.Exists(path)) continue;
   try {
    string head;
    using (var sr = new StreamReader(path, Encoding.UTF8)) {
     char[] buf = new char[1024];
     int n = sr.Read(buf, 0, buf.Length);
     head = new string(buf, 0, n);
    }
    Match m = null;
    try {
     m = pcbUsdCnyHeadRegex.Match(head);
    } catch (RegexMatchTimeoutException) {
     m = null;
    }
    decimal rate;
    if (m != null && m.Success
     && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out rate)
     && PcbIsValidUsdCny(rate)) {
     return PcbNormalizeDecimal(rate);
    }
    string full = File.ReadAllText(path, Encoding.UTF8);
    if (IsLikelyValidJson(full)) {
     var root = Codec().DeserializeObject(full) as Dictionary<string, object>;
     object rateObj;
     if (root != null && root.TryGetValue("usd_cny", out rateObj)
      && PcbTryParseDecimal(rateObj, out rate)
      && PcbIsValidUsdCny(rate)) {
      return PcbNormalizeDecimal(rate);
     }
    }
   } catch (Exception) { }
  }
  return PcbFallbackUsdCny;
 }

 internal static int ComputePromptCacheSavePct(decimal inputUsd1m, decimal cacheReadUsd1m) {
  if (inputUsd1m <= 0m || cacheReadUsd1m <= 0m || cacheReadUsd1m >= inputUsd1m) {
   return 0;
  }
  decimal pctRaw = (1m - (cacheReadUsd1m / inputUsd1m)) * 100m;
  int pct = (int)Math.Round(pctRaw, 0, MidpointRounding.AwayFromZero);
  if (pct < 0) return 0;
  if (pct > 99) return 99;
  return pct;
 }

 static int PcbTokenStartToThresholdK(int startTokens) {
  if (startTokens == 65536) return 64;
  if (startTokens == 131072) return 128;
  if (startTokens == 262144) return 256;
  if (startTokens == 524288) return 512;
  if (startTokens == 1048576) return 1024;
  return (int)Math.Round(startTokens / 1000.0, MidpointRounding.AwayFromZero);
 }

 static string PcbFormatCliffWarning(int thresholdK, decimal baseInput, decimal cliffInput) {
  if (thresholdK <= 0 || baseInput <= 0m || cliffInput <= 0m) return "";
  decimal ratio = cliffInput / baseInput;
  if (ratio < PcbCliffMinRatio) return "";
  string prefix = ">" + thresholdK.ToString(CultureInfo.InvariantCulture) + "K ";
  if (Math.Abs(ratio - 2.0m) < 0.05m) {
   return prefix + "输入翻倍";
  }
  decimal rounded = Math.Round(ratio, 2, MidpointRounding.AwayFromZero);
  string ratioText = rounded.ToString("0.##", CultureInfo.InvariantCulture);
  return prefix + "涨价" + ratioText + "x";
 }

 static PcbCliffInfo PcbExtractCliffFromTierList(IList tiersList, decimal baseInput) {
  if (tiersList == null || tiersList.Count == 0 || baseInput <= 0m) return null;

  int bestStart = int.MaxValue;
  decimal bestPrice = 0m;
  for (int i = 0; i < tiersList.Count; i++) {
   var tierDict = tiersList[i] as Dictionary<string, object>;
   if (tierDict == null) continue;

   object startObj;
   if (!tierDict.TryGetValue("start", out startObj)) continue;
   int startTokens = PcbParseInt(startObj, 0);
   if (startTokens < PcbCliffMinStartTokens) continue;

   object priceObj;
   decimal tierPrice = 0m;
   bool hasPrice = (tierDict.TryGetValue("price", out priceObj) && PcbTryParseDecimal(priceObj, out tierPrice))
    || (tierDict.TryGetValue("input_mtok", out priceObj) && PcbTryParseDecimal(priceObj, out tierPrice));
   if (!hasPrice || tierPrice <= 0m) continue;

   decimal ratio = tierPrice / baseInput;
   if (ratio < PcbCliffMinRatio) continue;

   if (startTokens < bestStart || (startTokens == bestStart && tierPrice > bestPrice)) {
    bestStart = startTokens;
    bestPrice = tierPrice;
   }
  }

  if (bestStart == int.MaxValue || bestPrice <= 0m) return null;
  int thresholdK = PcbTokenStartToThresholdK(bestStart);
  decimal cleanCliffPrice = PcbNormalizeDecimal(bestPrice);
  return new PcbCliffInfo {
   ThresholdK = thresholdK,
   CliffInputUsd1m = cleanCliffPrice,
   Warning = PcbFormatCliffWarning(thresholdK, baseInput, cleanCliffPrice)
  };
 }

 static bool PcbExtractPriceNumber(object obj, out decimal value) {
  if (PcbTryParseDecimal(obj, out value)) {
   return value >= 0m;
  }
  var dict = obj as Dictionary<string, object>;
  if (dict != null) {
   object baseObj;
   if (dict.TryGetValue("base", out baseObj) && PcbTryParseDecimal(baseObj, out value)) {
    return value >= 0m;
   }
  }
  value = 0m;
  return false;
 }

 static PcbCliffInfo PcbExtractLongContextCliff(Dictionary<string, object> priceDict, Dictionary<string, object> modelDict, decimal baseInput) {
  if (baseInput <= 0m) return null;

  if (priceDict != null) {
   object inputObj;
   if (priceDict.TryGetValue("input_mtok", out inputObj)) {
    var inputDict = inputObj as Dictionary<string, object>;
    if (inputDict != null) {
     object tiersObj;
     if (inputDict.TryGetValue("tiers", out tiersObj)) {
      var cliff = PcbExtractCliffFromTierList(tiersObj as IList, baseInput);
      if (cliff != null) return cliff;
     }
     if (inputDict.TryGetValue("tiered_prices", out tiersObj)) {
      var cliff = PcbExtractCliffFromTierList(tiersObj as IList, baseInput);
      if (cliff != null) return cliff;
     }
    }
   }

   object topTieredObj;
   if (priceDict.TryGetValue("tiered_prices", out topTieredObj)) {
    var cliff = PcbExtractCliffFromTierList(topTieredObj as IList, baseInput);
    if (cliff != null) return cliff;
   }
   if (priceDict.TryGetValue("tiers", out topTieredObj)) {
    var cliff = PcbExtractCliffFromTierList(topTieredObj as IList, baseInput);
    if (cliff != null) return cliff;
   }
  }

  if (modelDict != null) {
   object modelTieredObj;
   if (modelDict.TryGetValue("tiered_prices", out modelTieredObj)) {
    var cliff = PcbExtractCliffFromTierList(modelTieredObj as IList, baseInput);
    if (cliff != null) return cliff;
   }
  }

  return null;
 }

 static Dictionary<string, object> PcbResolveActivePriceDict(object pricesObj, DateTime utcNow) {
  if (pricesObj == null) return null;
  var direct = pricesObj as Dictionary<string, object>;
  if (direct != null) return direct;

  var list = pricesObj as IList;
  if (list == null || list.Count == 0) return null;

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

   string startDateStr = PcbGetString(constraint, "start_date");
   if (!string.IsNullOrEmpty(startDateStr)) {
    DateTime sd;
    if (DateTime.TryParseExact(
     startDateStr,
     "yyyy-MM-dd",
     CultureInfo.InvariantCulture,
     DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
     out sd)) {
     if (utcNow.Date >= sd.Date && sd >= bestStartDate) {
      bestStartDate = sd;
      bestDatePrices = pDict;
     }
    }
    continue;
   }

   string startTimeStr = PcbGetString(constraint, "start_time");
   string endTimeStr = PcbGetString(constraint, "end_time");
   if (!string.IsNullOrEmpty(startTimeStr) && !string.IsNullOrEmpty(endTimeStr)) {
    TimeSpan st;
    TimeSpan et;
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

  Dictionary<string, object> chosen = bestDatePrices ?? activeTimePrices ?? defaultPrices;
  if (chosen == null) {
   var lastEntry = list[list.Count - 1] as Dictionary<string, object>;
   object pObj;
   if (lastEntry != null && lastEntry.TryGetValue("prices", out pObj)) {
    chosen = pObj as Dictionary<string, object>;
   }
  }
  return chosen;
 }

 internal static int ResolveOfficialBatchDiscountPct(string vendor, string modelId, decimal inputUsd1m) {
  if (inputUsd1m <= 0m || string.IsNullOrWhiteSpace(vendor) || string.IsNullOrWhiteSpace(modelId)) {
   return 0;
  }
  string id = modelId.Trim().ToLowerInvariant();
  if (PcbRegexIsMatch(pcbNonBatchModelRegex, id)) {
   return 0;
  }

  if (string.Equals(vendor, "OpenAI", StringComparison.OrdinalIgnoreCase)) {
   return 50;
  }
  if (string.Equals(vendor, "Anthropic", StringComparison.OrdinalIgnoreCase)) {
   return 50;
  }
  if (string.Equals(vendor, "Google", StringComparison.OrdinalIgnoreCase)) {
   return id.IndexOf("gemini", StringComparison.OrdinalIgnoreCase) >= 0 ? 50 : 0;
  }
  if (string.Equals(vendor, "Qwen", StringComparison.OrdinalIgnoreCase)) {
   return id.IndexOf("qwen", StringComparison.OrdinalIgnoreCase) >= 0 ? 50 : 0;
  }
  if (string.Equals(vendor, "Zhipu", StringComparison.OrdinalIgnoreCase)) {
   return id.IndexOf("glm", StringComparison.OrdinalIgnoreCase) >= 0 ? 50 : 0;
  }
  if (string.Equals(vendor, "Mistral", StringComparison.OrdinalIgnoreCase)) {
   return 50;
  }
  if (string.Equals(vendor, "Amazon", StringComparison.OrdinalIgnoreCase)) {
   return id.IndexOf("nova", StringComparison.OrdinalIgnoreCase) >= 0 ? 50 : 0;
  }
  if (string.Equals(vendor, "ByteDance", StringComparison.OrdinalIgnoreCase)) {
   if (id.IndexOf("seed", StringComparison.OrdinalIgnoreCase) >= 0
    || id.IndexOf("doubao", StringComparison.OrdinalIgnoreCase) >= 0) {
    return 50;
   }
   return 0;
  }
  // DeepSeek (off-peak time window, no async Batch API), Moonshot, MiniMax, xAI (variable), Meta, Cohere
  return 0;
 }

 static bool PcbIsExcludedVariantSlug(string rawId) {
  if (string.IsNullOrWhiteSpace(rawId)) return true;
  string s = rawId.Trim();
  if (s.StartsWith("~", StringComparison.Ordinal)) return true;
  if (s.EndsWith(":free", StringComparison.OrdinalIgnoreCase)) return true;
  if (s.EndsWith(":batch", StringComparison.OrdinalIgnoreCase)) return true;
  if (s.EndsWith(":nitro", StringComparison.OrdinalIgnoreCase)) return true;
  if (s.EndsWith(":floor", StringComparison.OrdinalIgnoreCase)) return true;
  if (s.EndsWith(":tee", StringComparison.OrdinalIgnoreCase)) return true;
  if (s.EndsWith(":exacto", StringComparison.OrdinalIgnoreCase)) return true;
  if (s.EndsWith(":extended", StringComparison.OrdinalIgnoreCase)) return true;
  return false;
 }

 static string PcbNormalizeCanonicalSlug(PcbVendorSpec vendorSpec, string rawSlug) {
  if (vendorSpec == null || string.IsNullOrWhiteSpace(rawSlug)) return "";
  string slug = rawSlug.Trim().ToLowerInvariant();
  int colonIdx = slug.IndexOf(':');
  if (colonIdx > 0) {
   slug = slug.Substring(0, colonIdx);
  }
  if (string.IsNullOrEmpty(slug)) return "";

  if (string.Equals(vendorSpec.CanonicalPrefix, "amazon", StringComparison.OrdinalIgnoreCase)) {
   if (slug.StartsWith("amazon.", StringComparison.Ordinal)) {
    slug = slug.Substring(7);
   }
  } else if (string.Equals(vendorSpec.CanonicalPrefix, "anthropic", StringComparison.OrdinalIgnoreCase)) {
   if (slug.EndsWith("-latest", StringComparison.Ordinal)) {
    slug = slug.Substring(0, slug.Length - 7);
   }
   slug = PcbRegexReplace(pcbClaudeDashVersionRegex, slug, "$1.$2");
   slug = PcbRegexReplace(pcbClaudeZeroMinorRegex, slug, "$1");
  } else if (string.Equals(vendorSpec.CanonicalPrefix, "google", StringComparison.OrdinalIgnoreCase)) {
   if (string.Equals(slug, "gemini-flash-1.5", StringComparison.Ordinal)) {
    slug = "gemini-1.5-flash";
   } else if (string.Equals(slug, "gemini-flash-1.5-8b", StringComparison.Ordinal)) {
    slug = "gemini-1.5-flash-8b";
   } else if (string.Equals(slug, "gemini-pro-1.5", StringComparison.Ordinal)) {
    slug = "gemini-1.5-pro";
   }
  }

  return slug;
 }

 static string PcbTitleCaseSlugFallback(string slug) {
  if (string.IsNullOrWhiteSpace(slug)) return "";
  string[] parts = slug.Split(new char[] { '-', '_' }, StringSplitOptions.RemoveEmptyEntries);
  if (parts.Length == 0) return slug;
  var sb = new StringBuilder(slug.Length + 4);
  for (int i = 0; i < parts.Length; i++) {
   if (i > 0) sb.Append(' ');
   string p = parts[i];
   if (string.Equals(p, "gpt", StringComparison.OrdinalIgnoreCase)) sb.Append("GPT");
   else if (string.Equals(p, "glm", StringComparison.OrdinalIgnoreCase)) sb.Append("GLM");
   else if (string.Equals(p, "qwen", StringComparison.OrdinalIgnoreCase)) sb.Append("Qwen");
   else if (string.Equals(p, "grok", StringComparison.OrdinalIgnoreCase)) sb.Append("Grok");
   else if (string.Equals(p, "deepseek", StringComparison.OrdinalIgnoreCase)) sb.Append("DeepSeek");
   else if (string.Equals(p, "minimax", StringComparison.OrdinalIgnoreCase)) sb.Append("MiniMax");
   else if (p.Length > 0 && char.IsLetter(p[0])) sb.Append(char.ToUpperInvariant(p[0])).Append(p.Substring(1));
   else sb.Append(p);
  }
  return sb.ToString();
 }

 static string PcbFormatDisplayName(string rawName, string canonicalSlug, PcbVendorSpec vendorSpec) {
  string cleaned = PcbCleanText(rawName, PcbMaxNameLength + 24);
  if (!string.IsNullOrEmpty(cleaned)) {
   cleaned = PcbRegexReplace(pcbVendorPrefixNameRegex, cleaned, "").Trim();
  }
  if (string.IsNullOrEmpty(cleaned)) {
   cleaned = PcbTitleCaseSlugFallback(canonicalSlug);
  }
  if (vendorSpec != null
   && string.Equals(vendorSpec.DisplayName, "OpenAI", StringComparison.OrdinalIgnoreCase)
   && cleaned.StartsWith("gpt ", StringComparison.Ordinal)) {
   cleaned = "GPT-" + cleaned.Substring(4);
  } else if (vendorSpec != null
   && string.Equals(vendorSpec.DisplayName, "Google", StringComparison.OrdinalIgnoreCase)) {
   if (string.Equals(canonicalSlug, "gemini-1.5-flash-8b", StringComparison.OrdinalIgnoreCase)) {
    cleaned = "Gemini 1.5 Flash 8B";
   } else if (string.Equals(canonicalSlug, "gemini-1.5-flash", StringComparison.OrdinalIgnoreCase)) {
    cleaned = "Gemini 1.5 Flash";
   } else if (string.Equals(canonicalSlug, "gemini-1.5-pro", StringComparison.OrdinalIgnoreCase)) {
    cleaned = "Gemini 1.5 Pro";
   } else if (cleaned.StartsWith("gemini ", StringComparison.Ordinal)) {
    cleaned = "Gemini " + cleaned.Substring(7);
   }
  }
  return PcbCleanText(cleaned, PcbMaxNameLength);
 }

 static bool PcbIsBetterDisplayName(string candidateName, string currentName) {
  if (string.IsNullOrWhiteSpace(candidateName)) return false;
  if (string.IsNullOrWhiteSpace(currentName)) return true;
  bool curHasUpper = false;
  for (int i = 0; i < currentName.Length; i++) {
   if (char.IsUpper(currentName[i])) { curHasUpper = true; break; }
  }
  bool candHasUpper = false;
  for (int i = 0; i < candidateName.Length; i++) {
   if (char.IsUpper(candidateName[i])) { candHasUpper = true; break; }
  }
  if (!curHasUpper && candHasUpper) return true;
  bool curIsSlugLike = currentName.IndexOf('-') >= 0 && currentName.IndexOf(' ') < 0;
  bool candIsSlugLike = candidateName.IndexOf('-') >= 0 && candidateName.IndexOf(' ') < 0;
  if (curIsSlugLike && !candIsSlugLike) return true;
  return false;
 }

 static void PcbMergeCandidate(
  Dictionary<string, PcbModelCandidate> map,
  PcbModelCandidate incoming,
  bool incomingCanOverrideInput) {
  if (map == null || incoming == null || string.IsNullOrEmpty(incoming.ModelId) || incoming.InputUsd1m <= 0m) return;
  PcbModelCandidate existing;
  if (!map.TryGetValue(incoming.ModelId, out existing)) {
   map[incoming.ModelId] = incoming;
   return;
  }

  if (incomingCanOverrideInput && !existing.FromOfficialGenAi && incoming.FromOfficialGenAi) {
   existing.InputUsd1m = incoming.InputUsd1m;
   existing.FromOfficialGenAi = true;
  }
  if (incoming.FromOfficialGenAi) existing.FromOfficialGenAi = true;
  if (incoming.FromGenAiOpenRouter) existing.FromGenAiOpenRouter = true;
  if (incoming.InModelRadar) existing.InModelRadar = true;
  if (incoming.OfficialVerified) existing.OfficialVerified = true;

  if (PcbIsBetterDisplayName(incoming.Name, existing.Name)) {
   existing.Name = incoming.Name;
  }

  if (existing.CacheReadUsd1m <= 0m && incoming.CacheReadUsd1m > 0m) {
   bool priceCompatible = incoming.InputUsd1m <= 0m
    || (incoming.InputUsd1m >= existing.InputUsd1m * 0.45m && incoming.InputUsd1m <= existing.InputUsd1m * 2.2m);
   if (priceCompatible && incoming.CacheReadUsd1m < existing.InputUsd1m) {
    existing.CacheReadUsd1m = incoming.CacheReadUsd1m;
   }
  }
  if (existing.CacheWriteUsd1m <= 0m && incoming.CacheWriteUsd1m > 0m) {
   // Do not let third-party OpenRouter cache_write overwrite official first-party providers that have no write surcharge
   bool allowCacheWriteFill = !existing.FromOfficialGenAi || incoming.FromOfficialGenAi;
   bool priceCompatible = incoming.InputUsd1m <= 0m
    || (incoming.InputUsd1m >= existing.InputUsd1m * 0.45m && incoming.InputUsd1m <= existing.InputUsd1m * 2.2m);
   if (allowCacheWriteFill && priceCompatible) {
    existing.CacheWriteUsd1m = incoming.CacheWriteUsd1m;
   }
  }
  if (existing.CliffThresholdK <= 0 && incoming.CliffThresholdK > 0 && incoming.CliffInputUsd1m > 0m) {
   decimal cliffPrice = incoming.CliffInputUsd1m;
   if (cliffPrice >= existing.InputUsd1m * PcbCliffMinRatio) {
    existing.CliffThresholdK = incoming.CliffThresholdK;
    existing.CliffInputUsd1m = cliffPrice;
    existing.CliffWarning = !string.IsNullOrEmpty(incoming.CliffWarning)
     ? incoming.CliffWarning
     : PcbFormatCliffWarning(incoming.CliffThresholdK, existing.InputUsd1m, cliffPrice);
   }
  }
 }

 static void PcbParseGenAiPrices(
  string raw,
  DateTime utcNow,
  Dictionary<string, PcbModelCandidate> candidates,
  out bool ok) {
  ok = false;
  if (!IsLikelyValidJson(raw) || candidates == null) return;

  try {
   var arr = Codec().DeserializeObject(raw) as object[];
   if (arr == null || arr.Length == 0) return;

   var openRouterModels = new List<Dictionary<string, object>>();
   int parsedOfficial = 0;
   int parsedOpenRouter = 0;

   // Pass 1: Official first-party providers
   for (int i = 0; i < arr.Length; i++) {
    var provDict = arr[i] as Dictionary<string, object>;
    if (provDict == null) continue;
    string provId = PcbGetString(provDict, "id").Trim();
    if (string.IsNullOrEmpty(provId)) continue;

    object modelsObj;
    if (!provDict.TryGetValue("models", out modelsObj)) continue;
    var modelsList = modelsObj as IList;
    if (modelsList == null || modelsList.Count == 0) continue;

    if (string.Equals(provId, "openrouter", StringComparison.OrdinalIgnoreCase)) {
     for (int j = 0; j < modelsList.Count; j++) {
      var mDict = modelsList[j] as Dictionary<string, object>;
      if (mDict != null) openRouterModels.Add(mDict);
     }
     continue;
    }

    PcbVendorSpec vendorSpec;
    if (!pcbVendorByKey.TryGetValue(provId, out vendorSpec)) continue;

    for (int j = 0; j < modelsList.Count; j++) {
     var mDict = modelsList[j] as Dictionary<string, object>;
     if (mDict == null) continue;
     string rawModelId = PcbGetString(mDict, "id").Trim();
     if (string.IsNullOrEmpty(rawModelId) || PcbIsExcludedVariantSlug(rawModelId)) continue;

     if (string.Equals(provId, "google", StringComparison.OrdinalIgnoreCase)) {
      if (!rawModelId.StartsWith("gemini", StringComparison.OrdinalIgnoreCase)
       && !rawModelId.StartsWith("gemma", StringComparison.OrdinalIgnoreCase)) {
       continue;
      }
     } else if (string.Equals(provId, "aws", StringComparison.OrdinalIgnoreCase)) {
      if (!rawModelId.StartsWith("amazon.nova", StringComparison.OrdinalIgnoreCase)) {
       continue;
      }
     }

     string canonicalSlug = PcbNormalizeCanonicalSlug(vendorSpec, rawModelId);
     if (string.IsNullOrEmpty(canonicalSlug) || PcbRegexIsMatch(pcbUtilityModelRegex, canonicalSlug)) continue;

     object pricesObj;
     if (!mDict.TryGetValue("prices", out pricesObj)) continue;
     var activePrices = PcbResolveActivePriceDict(pricesObj, utcNow);
     if (activePrices == null) continue;

     object inObj;
     decimal inputMtok;
     if (!activePrices.TryGetValue("input_mtok", out inObj) || !PcbExtractPriceNumber(inObj, out inputMtok) || inputMtok <= 0m) {
      continue;
     }
     inputMtok = PcbNormalizeDecimal(inputMtok);

     decimal cacheReadMtok = 0m;
     object crObj;
     decimal parsedCr;
     if (activePrices.TryGetValue("cache_read_mtok", out crObj) && PcbExtractPriceNumber(crObj, out parsedCr) && parsedCr > 0m) {
      cacheReadMtok = PcbNormalizeDecimal(parsedCr);
     }

     decimal cacheWriteMtok = 0m;
     object cwObj;
     decimal parsedCw;
     if (activePrices.TryGetValue("cache_write_mtok", out cwObj) && PcbExtractPriceNumber(cwObj, out parsedCw) && parsedCw > 0m) {
      cacheWriteMtok = PcbNormalizeDecimal(parsedCw);
     }

     var cliff = PcbExtractLongContextCliff(activePrices, mDict, inputMtok);
     string canonicalId = vendorSpec.CanonicalPrefix + "/" + canonicalSlug;
     string displayName = PcbFormatDisplayName(PcbGetString(mDict, "name"), canonicalSlug, vendorSpec);

     var cand = new PcbModelCandidate {
      ModelId = canonicalId,
      Name = displayName,
      Vendor = vendorSpec.DisplayName,
      VendorPriority = vendorSpec.Priority,
      VendorQuota = vendorSpec.Quota,
      InputUsd1m = inputMtok,
      CacheReadUsd1m = cacheReadMtok,
      CacheWriteUsd1m = cacheWriteMtok,
      CliffThresholdK = cliff != null ? cliff.ThresholdK : 0,
      CliffInputUsd1m = cliff != null ? cliff.CliffInputUsd1m : 0m,
      CliffWarning = cliff != null ? (cliff.Warning ?? "") : "",
      FromOfficialGenAi = true,
      OfficialVerified = true,
      IsLegacy = PcbRegexIsMatch(pcbLegacyModelRegex, canonicalId)
     };
     PcbMergeCandidate(candidates, cand, true);
     parsedOfficial++;
    }
   }

   // Pass 2: OpenRouter entries inside genai-prices (fills Qwen/Meta/ByteDance + extra cliffs/cache_write)
   for (int j = 0; j < openRouterModels.Count; j++) {
    var mDict = openRouterModels[j];
    string rawId = PcbGetString(mDict, "id").Trim();
    if (string.IsNullOrEmpty(rawId) || PcbIsExcludedVariantSlug(rawId)) continue;
    int slashIdx = rawId.IndexOf('/');
    if (slashIdx <= 0 || slashIdx >= rawId.Length - 1) continue;

    string prefix = rawId.Substring(0, slashIdx);
    string slugPart = rawId.Substring(slashIdx + 1);
    PcbVendorSpec vendorSpec;
    if (!pcbVendorByKey.TryGetValue(prefix, out vendorSpec)) continue;

    string canonicalSlug = PcbNormalizeCanonicalSlug(vendorSpec, slugPart);
    if (string.IsNullOrEmpty(canonicalSlug) || PcbRegexIsMatch(pcbUtilityModelRegex, canonicalSlug)) continue;

    object pricesObj;
    if (!mDict.TryGetValue("prices", out pricesObj)) continue;
    var activePrices = PcbResolveActivePriceDict(pricesObj, utcNow);
    if (activePrices == null) continue;

    object inObj;
    decimal inputMtok;
    if (!activePrices.TryGetValue("input_mtok", out inObj) || !PcbExtractPriceNumber(inObj, out inputMtok) || inputMtok <= 0m) {
     continue;
    }
    inputMtok = PcbNormalizeDecimal(inputMtok);

    decimal cacheReadMtok = 0m;
    object crObj;
    decimal parsedCr;
    if (activePrices.TryGetValue("cache_read_mtok", out crObj) && PcbExtractPriceNumber(crObj, out parsedCr) && parsedCr > 0m) {
     cacheReadMtok = PcbNormalizeDecimal(parsedCr);
    }

    decimal cacheWriteMtok = 0m;
    object cwObj;
    decimal parsedCw;
    if (activePrices.TryGetValue("cache_write_mtok", out cwObj) && PcbExtractPriceNumber(cwObj, out parsedCw) && parsedCw > 0m) {
     cacheWriteMtok = PcbNormalizeDecimal(parsedCw);
    }

    var cliff = PcbExtractLongContextCliff(activePrices, mDict, inputMtok);
    bool hasAnySignal = cacheReadMtok > 0m || cacheWriteMtok > 0m || cliff != null;
    bool vendorLacksFirstParty = string.Equals(vendorSpec.DisplayName, "Qwen", StringComparison.OrdinalIgnoreCase)
     || string.Equals(vendorSpec.DisplayName, "Meta", StringComparison.OrdinalIgnoreCase)
     || string.Equals(vendorSpec.DisplayName, "ByteDance", StringComparison.OrdinalIgnoreCase);

    string canonicalId = vendorSpec.CanonicalPrefix + "/" + canonicalSlug;
    if (!hasAnySignal && !vendorLacksFirstParty && !candidates.ContainsKey(canonicalId)) {
     continue;
    }

    string displayName = PcbFormatDisplayName(PcbGetString(mDict, "name"), canonicalSlug, vendorSpec);
    var cand = new PcbModelCandidate {
     ModelId = canonicalId,
     Name = displayName,
     Vendor = vendorSpec.DisplayName,
     VendorPriority = vendorSpec.Priority,
     VendorQuota = vendorSpec.Quota,
     InputUsd1m = inputMtok,
     CacheReadUsd1m = cacheReadMtok,
     CacheWriteUsd1m = cacheWriteMtok,
     CliffThresholdK = cliff != null ? cliff.ThresholdK : 0,
     CliffInputUsd1m = cliff != null ? cliff.CliffInputUsd1m : 0m,
     CliffWarning = cliff != null ? (cliff.Warning ?? "") : "",
     FromGenAiOpenRouter = true,
     IsLegacy = PcbRegexIsMatch(pcbLegacyModelRegex, canonicalId)
    };
    PcbMergeCandidate(candidates, cand, false);
    parsedOpenRouter++;
   }

   ok = (parsedOfficial + parsedOpenRouter) > 0;
  } catch (Exception) {
   ok = false;
  }
 }

 static void PcbParseModelRadar(
  string raw,
  Dictionary<string, PcbModelCandidate> candidates,
  out decimal radarUsdCny,
  out bool ok) {
  radarUsdCny = 0m;
  ok = false;
  if (!IsLikelyValidJson(raw) || candidates == null) return;

  try {
   var root = Codec().DeserializeObject(raw) as Dictionary<string, object>;
   if (root == null) return;

   object rateObj;
   decimal parsedRate;
   if (root.TryGetValue("usd_cny", out rateObj) && PcbTryParseDecimal(rateObj, out parsedRate) && PcbIsValidUsdCny(parsedRate)) {
    radarUsdCny = PcbNormalizeDecimal(parsedRate);
   }

   object modelsObj;
   if (!root.TryGetValue("models", out modelsObj)) return;
   var modelsList = modelsObj as IList;
   if (modelsList == null || modelsList.Count == 0) return;

   int added = 0;
   for (int i = 0; i < modelsList.Count; i++) {
    var mDict = modelsList[i] as Dictionary<string, object>;
    if (mDict == null) continue;
    if (PcbGetBool(mDict, "is_free", false)) continue;

    string rawId = PcbGetString(mDict, "id").Trim();
    if (string.IsNullOrEmpty(rawId) || PcbIsExcludedVariantSlug(rawId)) continue;

    string providerStr = PcbGetString(mDict, "provider").Trim();
    PcbVendorSpec vendorSpec = null;
    string slugPart = rawId;
    int slashIdx = rawId.IndexOf('/');
    if (slashIdx > 0 && slashIdx < rawId.Length - 1) {
     string prefix = rawId.Substring(0, slashIdx);
     slugPart = rawId.Substring(slashIdx + 1);
     pcbVendorByKey.TryGetValue(prefix, out vendorSpec);
    }
    if (vendorSpec == null && !string.IsNullOrEmpty(providerStr)) {
     pcbVendorByKey.TryGetValue(providerStr, out vendorSpec);
    }
    if (vendorSpec == null) continue;

    string canonicalSlug = PcbNormalizeCanonicalSlug(vendorSpec, slugPart);
    if (string.IsNullOrEmpty(canonicalSlug) || PcbRegexIsMatch(pcbUtilityModelRegex, canonicalSlug)) continue;

    object inObj;
    decimal inputUsd1m;
    if (!mDict.TryGetValue("input_usd_1m", out inObj) || !PcbTryParseDecimal(inObj, out inputUsd1m) || inputUsd1m <= 0m) {
     continue;
    }
    inputUsd1m = PcbNormalizeDecimal(inputUsd1m);

    decimal cacheReadUsd1m = 0m;
    object crObj;
    decimal parsedCr;
    if (mDict.TryGetValue("cache_read_usd_1m", out crObj) && PcbTryParseDecimal(crObj, out parsedCr) && parsedCr > 0m) {
     cacheReadUsd1m = PcbNormalizeDecimal(parsedCr);
    }

    string canonicalId = vendorSpec.CanonicalPrefix + "/" + canonicalSlug;
    string displayName = PcbFormatDisplayName(PcbGetString(mDict, "name"), canonicalSlug, vendorSpec);
    bool officialVerified = PcbGetBool(mDict, "official_verified", false);

    var cand = new PcbModelCandidate {
     ModelId = canonicalId,
     Name = displayName,
     Vendor = vendorSpec.DisplayName,
     VendorPriority = vendorSpec.Priority,
     VendorQuota = vendorSpec.Quota,
     InputUsd1m = inputUsd1m,
     CacheReadUsd1m = cacheReadUsd1m,
     CacheWriteUsd1m = 0m,
     CliffThresholdK = 0,
     CliffInputUsd1m = 0m,
     CliffWarning = "",
     InModelRadar = true,
     OfficialVerified = officialVerified,
     IsLegacy = PcbRegexIsMatch(pcbLegacyModelRegex, canonicalId)
    };
    PcbMergeCandidate(candidates, cand, false);
    added++;
   }

   ok = added > 0;
  } catch (Exception) {
   ok = false;
  }
 }

 static ApiDiscountsRadarPayload PcbTryParseExistingCache(string raw) {
  if (!IsLikelyValidJson(raw)) return null;
  try {
   var parsed = Codec().Deserialize<ApiDiscountsRadarPayload>(raw);
   if (parsed == null || parsed.items == null || parsed.items.Count == 0) return null;
   return parsed;
  } catch (Exception) {
   return null;
  }
 }

 static void PcbRestoreCachedCandidates(
  ApiDiscountsRadarPayload existing,
  Dictionary<string, PcbModelCandidate> candidates) {
  if (existing == null || existing.items == null || candidates == null) return;
  for (int i = 0; i < existing.items.Count; i++) {
   var item = existing.items[i];
   if (item == null || string.IsNullOrWhiteSpace(item.model_id) || item.input_usd_1m <= 0m) continue;

   string rawId = item.model_id.Trim();
   PcbVendorSpec vendorSpec = null;
   string slugPart = rawId;
   int slashIdx = rawId.IndexOf('/');
   if (slashIdx > 0 && slashIdx < rawId.Length - 1) {
    string prefix = rawId.Substring(0, slashIdx);
    slugPart = rawId.Substring(slashIdx + 1);
    pcbVendorByKey.TryGetValue(prefix, out vendorSpec);
   }
   if (vendorSpec == null && !string.IsNullOrWhiteSpace(item.vendor)) {
    pcbVendorByKey.TryGetValue(item.vendor.Trim(), out vendorSpec);
   }
   if (vendorSpec == null) continue;

   string canonicalSlug = PcbNormalizeCanonicalSlug(vendorSpec, slugPart);
   if (string.IsNullOrEmpty(canonicalSlug)) continue;
   string canonicalId = vendorSpec.CanonicalPrefix + "/" + canonicalSlug;

   decimal inputVal = PcbNormalizeDecimal(item.input_usd_1m);
   decimal crVal = item.cache_read_usd_1m > 0m ? PcbNormalizeDecimal(item.cache_read_usd_1m) : 0m;
   decimal cwVal = item.cache_write_usd_1m > 0m ? PcbNormalizeDecimal(item.cache_write_usd_1m) : 0m;
   int cliffK = item.cliff_threshold_k >= 64 ? item.cliff_threshold_k : 0;
   decimal cliffIn = (cliffK > 0 && item.cliff_input_usd_1m >= inputVal * PcbCliffMinRatio)
    ? PcbNormalizeDecimal(item.cliff_input_usd_1m)
    : 0m;
   if (cliffIn <= 0m) cliffK = 0;
   string cliffWarn = cliffK > 0
    ? (!string.IsNullOrWhiteSpace(item.cliff_warning)
     ? PcbCleanText(item.cliff_warning, PcbMaxCliffWarningLength)
     : PcbFormatCliffWarning(cliffK, inputVal, cliffIn))
    : "";

   var cand = new PcbModelCandidate {
    ModelId = canonicalId,
    Name = PcbFormatDisplayName(item.name, canonicalSlug, vendorSpec),
    Vendor = vendorSpec.DisplayName,
    VendorPriority = vendorSpec.Priority,
    VendorQuota = vendorSpec.Quota,
    InputUsd1m = inputVal,
    CacheReadUsd1m = crVal,
    CacheWriteUsd1m = cwVal,
    CliffThresholdK = cliffK,
    CliffInputUsd1m = cliffIn,
    CliffWarning = cliffWarn,
    FromOfficialGenAi = true,
    OfficialVerified = true,
    IsLegacy = PcbRegexIsMatch(pcbLegacyModelRegex, canonicalId),
    IsRestoredFromCache = true
   };
   PcbMergeCandidate(candidates, cand, true);
  }
 }

 static bool PcbIsDatedDuplicate(string modelId, HashSet<string> allIds) {
  if (string.IsNullOrEmpty(modelId) || allIds == null) return false;
  int slashIdx = modelId.IndexOf('/');
  if (slashIdx <= 0 || slashIdx >= modelId.Length - 1) return false;
  string prefix = modelId.Substring(0, slashIdx);
  string slug = modelId.Substring(slashIdx + 1);

  if (PcbRegexIsMatch(pcbIsoDateSuffixRegex, slug)) {
   string baseSlug = PcbRegexReplace(pcbIsoDateSuffixRegex, slug, "");
   if (!string.IsNullOrEmpty(baseSlug) && allIds.Contains(prefix + "/" + baseSlug)) {
    return true;
   }
  }
  if (PcbRegexIsMatch(pcbShortDateSuffixRegex, slug)) {
   string baseSlug = PcbRegexReplace(pcbShortDateSuffixRegex, slug, "");
   if (!string.IsNullOrEmpty(baseSlug) && allIds.Contains(prefix + "/" + baseSlug)) {
    return true;
   }
  }
  return false;
 }

 static int PcbScoreCandidate(PcbModelCandidate c) {
  if (c == null) return -10000;
  int score = 0;
  if (c.CliffThresholdK > 0 && c.CliffInputUsd1m > 0m) score += 2000;
  if (c.FromOfficialGenAi && c.InModelRadar) score += 650;
  else if (c.FromOfficialGenAi) score += 380;
  else if (c.InModelRadar && c.OfficialVerified) score += 480;
  else if (c.InModelRadar && c.FromGenAiOpenRouter) score += 520;
  else if (c.InModelRadar) score += 360;
  else if (c.FromGenAiOpenRouter) score += 220;

  bool vendorLacksFirstParty = string.Equals(c.Vendor, "Qwen", StringComparison.OrdinalIgnoreCase)
   || string.Equals(c.Vendor, "Meta", StringComparison.OrdinalIgnoreCase)
   || string.Equals(c.Vendor, "ByteDance", StringComparison.OrdinalIgnoreCase);
  if (vendorLacksFirstParty && (c.InModelRadar || c.FromGenAiOpenRouter)) {
   score += 180;
  }

  if (c.IsRestoredFromCache) score += 260;

  int cacheSave = ComputePromptCacheSavePct(c.InputUsd1m, c.CacheReadUsd1m);
  if (cacheSave > 0) score += 220 + cacheSave;
  if (c.CacheWriteUsd1m > 0m) score += 90;

  int batchPct = ResolveOfficialBatchDiscountPct(c.Vendor, c.ModelId, c.InputUsd1m);
  if (batchPct > 0) score += 110;

  if (c.IsLegacy) score -= 500;
  if (PcbRegexIsMatch(pcbIsoDateSuffixRegex, c.ModelId)) score -= 240;

  // Favor flagship & mid-tier active API models slightly within same quality bucket
  if (c.InputUsd1m >= 1.0m) score += 45;
  else if (c.InputUsd1m >= 0.2m) score += 25;

  score += Math.Max(0, 16 - c.VendorPriority) * 4;
  return score;
 }

 static ApiDiscountItem PcbMaterializeItem(PcbModelCandidate c) {
  decimal inputVal = PcbNormalizeDecimal(c.InputUsd1m);
  decimal crVal = (c.CacheReadUsd1m > 0m && c.CacheReadUsd1m < inputVal)
   ? PcbNormalizeDecimal(c.CacheReadUsd1m)
   : 0m;
  decimal cwVal = c.CacheWriteUsd1m > 0m ? PcbNormalizeDecimal(c.CacheWriteUsd1m) : 0m;
  int cacheSavePct = ComputePromptCacheSavePct(inputVal, crVal);

  int batchPct = ResolveOfficialBatchDiscountPct(c.Vendor, c.ModelId, inputVal);
  decimal batchInput = (batchPct > 0 && inputVal > 0m)
   ? PcbNormalizeDecimal(inputVal * (100 - batchPct) / 100m)
   : 0m;

  int cliffK = (c.CliffThresholdK >= 64 && c.CliffInputUsd1m >= inputVal * PcbCliffMinRatio)
   ? c.CliffThresholdK
   : 0;
  decimal cliffIn = cliffK > 0 ? PcbNormalizeDecimal(c.CliffInputUsd1m) : 0m;
  string cliffWarn = cliffK > 0
   ? (!string.IsNullOrWhiteSpace(c.CliffWarning)
    ? PcbCleanText(c.CliffWarning, PcbMaxCliffWarningLength)
    : PcbFormatCliffWarning(cliffK, inputVal, cliffIn))
   : "";

  return new ApiDiscountItem {
   model_id = c.ModelId,
   name = PcbCleanText(c.Name, PcbMaxNameLength),
   vendor = c.Vendor,
   input_usd_1m = inputVal,
   cache_read_usd_1m = crVal,
   cache_write_usd_1m = cwVal,
   cache_save_pct = cacheSavePct,
   batch_discount_pct = batchPct,
   batch_input_usd_1m = batchInput,
   cliff_threshold_k = cliffK,
   cliff_input_usd_1m = cliffIn,
   cliff_warning = cliffWarn
  };
 }

 static ApiDiscountsSummary PcbComputeSummary(List<ApiDiscountItem> items) {
  int cacheCount = 0;
  int batchCount = 0;
  int cliffCount = 0;
  int maxCacheSave = 0;
  if (items != null) {
   for (int i = 0; i < items.Count; i++) {
    var it = items[i];
    if (it == null) continue;
    if (it.cache_save_pct > 0) {
     cacheCount++;
     if (it.cache_save_pct > maxCacheSave) maxCacheSave = it.cache_save_pct;
    }
    if (it.batch_discount_pct > 0) {
     batchCount++;
    }
    if (it.cliff_threshold_k > 0 && it.cliff_input_usd_1m > 0m) {
     cliffCount++;
    }
   }
  }
  return new ApiDiscountsSummary {
   cache_supported_count = cacheCount,
   batch_supported_count = batchCount,
   cliff_model_count = cliffCount,
   max_cache_save_pct = maxCacheSave
  };
 }

 static List<ApiDiscountItem> PcbSelectAndSortTopItems(Dictionary<string, PcbModelCandidate> candidates) {
  var allIds = new HashSet<string>(candidates.Keys, StringComparer.OrdinalIgnoreCase);
  var filtered = new List<PcbModelCandidate>(candidates.Count);
  foreach (var kv in candidates) {
   var c = kv.Value;
   if (c == null || c.InputUsd1m <= 0m) continue;
   if (c.CliffThresholdK <= 0 && PcbIsDatedDuplicate(c.ModelId, allIds)) continue;
   filtered.Add(c);
  }

  filtered.Sort(delegate(PcbModelCandidate a, PcbModelCandidate b) {
   int sa = PcbScoreCandidate(a);
   int sb = PcbScoreCandidate(b);
   int cmp = sb.CompareTo(sa);
   if (cmp != 0) return cmp;
   cmp = a.VendorPriority.CompareTo(b.VendorPriority);
   if (cmp != 0) return cmp;
   cmp = b.InputUsd1m.CompareTo(a.InputUsd1m);
   if (cmp != 0) return cmp;
   return StringComparer.OrdinalIgnoreCase.Compare(a.ModelId, b.ModelId);
  });

  var selected = new List<PcbModelCandidate>(Math.Min(PcbMaxItems, filtered.Count));
  var selectedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  var vendorCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

  // Pass 1: Respect soft vendor quotas (cliff models always bypass quota ceiling)
  for (int i = 0; i < filtered.Count && selected.Count < PcbMaxItems; i++) {
   var c = filtered[i];
   int curCount;
   vendorCounts.TryGetValue(c.Vendor, out curCount);
   bool hasCliff = c.CliffThresholdK > 0 && c.CliffInputUsd1m > 0m;
   if (!hasCliff && curCount >= c.VendorQuota) continue;
   selected.Add(c);
   selectedIds.Add(c.ModelId);
   vendorCounts[c.Vendor] = curCount + 1;
  }

  // Pass 2: Fill any remaining slots up to PcbMaxItems by global score
  for (int i = 0; i < filtered.Count && selected.Count < PcbMaxItems; i++) {
   var c = filtered[i];
   if (selectedIds.Contains(c.ModelId)) continue;
   selected.Add(c);
   selectedIds.Add(c.ModelId);
  }

  // Final deterministic display ordering: VendorPriority -> Cliff first -> CacheSave desc -> InputPrice desc
  var items = new List<ApiDiscountItem>(selected.Count);
  var priorityByModelId = new Dictionary<string, int>(selected.Count, StringComparer.OrdinalIgnoreCase);
  for (int i = 0; i < selected.Count; i++) {
   var c = selected[i];
   var materialized = PcbMaterializeItem(c);
   items.Add(materialized);
   priorityByModelId[materialized.model_id] = c.VendorPriority;
  }

  items.Sort(delegate(ApiDiscountItem a, ApiDiscountItem b) {
   int pa;
   int pb;
   if (!priorityByModelId.TryGetValue(a.model_id, out pa)) pa = 99;
   if (!priorityByModelId.TryGetValue(b.model_id, out pb)) pb = 99;
   int cmp = pa.CompareTo(pb);
   if (cmp != 0) return cmp;

   bool ca = a.cliff_threshold_k > 0;
   bool cb = b.cliff_threshold_k > 0;
   cmp = cb.CompareTo(ca);
   if (cmp != 0) return cmp;

   cmp = b.cache_save_pct.CompareTo(a.cache_save_pct);
   if (cmp != 0) return cmp;

   cmp = b.input_usd_1m.CompareTo(a.input_usd_1m);
   if (cmp != 0) return cmp;

   return StringComparer.OrdinalIgnoreCase.Compare(a.model_id, b.model_id);
  });

  return items;
 }

 static string PcbSerializeWithinBudget(ApiDiscountsRadarPayload payload) {
  var codec = Codec();
  payload.summary = PcbComputeSummary(payload.items);
  string serialized = codec.Serialize(payload);
  int bytes = Utf8NoBom.GetByteCount(serialized);
  if (bytes <= PcbMaxPayloadBytes) return serialized;

  // Step 1: Tighten display names and warnings
  for (int i = 0; i < payload.items.Count; i++) {
   payload.items[i].name = PcbCleanText(payload.items[i].name, 34);
   payload.items[i].cliff_warning = PcbCleanText(payload.items[i].cliff_warning, 24);
  }
  serialized = codec.Serialize(payload);
  bytes = Utf8NoBom.GetByteCount(serialized);
  if (bytes <= PcbMaxPayloadBytes) return serialized;

  // Step 2: Drop trailing non-cliff items first to preserve cliff warnings
  for (int i = payload.items.Count - 1; i >= 0 && bytes > PcbMaxPayloadBytes && payload.items.Count > 1; i--) {
   if (payload.items[i].cliff_threshold_k > 0) continue;
   payload.items.RemoveAt(i);
   payload.summary = PcbComputeSummary(payload.items);
   serialized = codec.Serialize(payload);
   bytes = Utf8NoBom.GetByteCount(serialized);
  }
  if (bytes <= PcbMaxPayloadBytes) return serialized;

  // Step 3: Drop any remaining trailing items until strictly within 30 KB
  while (bytes > PcbMaxPayloadBytes && payload.items.Count > 1) {
   payload.items.RemoveAt(payload.items.Count - 1);
   payload.summary = PcbComputeSummary(payload.items);
   serialized = codec.Serialize(payload);
   bytes = Utf8NoBom.GetByteCount(serialized);
  }
  return serialized;
 }

 internal static string BuildApiDiscountsRadarJson(
  string genAiPricesRaw,
  string modelRadarRaw,
  string existingCacheRaw,
  decimal usdCny) {
  return BuildApiDiscountsRadarJson(genAiPricesRaw, modelRadarRaw, existingCacheRaw, usdCny, DateTime.UtcNow);
 }

 internal static string BuildApiDiscountsRadarJson(
  string genAiPricesRaw,
  string modelRadarRaw,
  string existingCacheRaw,
  decimal usdCny,
  DateTime utcNow) {
  DateTime safeUtc = utcNow.Kind == DateTimeKind.Utc ? utcNow : utcNow.ToUniversalTime();
  var existing = PcbTryParseExistingCache(existingCacheRaw);

  var candidates = new Dictionary<string, PcbModelCandidate>(StringComparer.OrdinalIgnoreCase);
  bool genAiOk;
  PcbParseGenAiPrices(genAiPricesRaw, safeUtc, candidates, out genAiOk);

  decimal radarUsdCny = 0m;
  bool modelRadarOk = false;
  var radarCandidates = new Dictionary<string, PcbModelCandidate>(StringComparer.OrdinalIgnoreCase);
  PcbParseModelRadar(modelRadarRaw, radarCandidates, out radarUsdCny, out modelRadarOk);

  // All sources failed: return null so caller preserves existing valid cache on disk untouched.
  if (!genAiOk && !modelRadarOk) {
   return null;
  }

  if (!genAiOk && existing != null) {
   // Remote genai-prices failed: restore existing cached models (retaining cliffs & cache_write)
   // and cross-enrich with local live-model-radar.json without losing tiered metadata.
   PcbRestoreCachedCandidates(existing, candidates);
  }

  foreach (var kv in radarCandidates) {
   PcbMergeCandidate(candidates, kv.Value, false);
  }

  if (candidates.Count == 0) {
   return null;
  }

  decimal safeUsdCny = PcbFallbackUsdCny;
  if (PcbIsValidUsdCny(usdCny)) {
   safeUsdCny = PcbNormalizeDecimal(usdCny);
  } else if (PcbIsValidUsdCny(radarUsdCny)) {
   safeUsdCny = radarUsdCny;
  } else if (existing != null && PcbIsValidUsdCny(existing.usd_cny)) {
   safeUsdCny = PcbNormalizeDecimal(existing.usd_cny);
  } else {
   safeUsdCny = PcbClampUsdCny(usdCny);
  }

  var items = PcbSelectAndSortTopItems(candidates);
  if (items.Count == 0) {
   return null;
  }

  var payload = new ApiDiscountsRadarPayload {
   updated_at = safeUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
   usd_cny = safeUsdCny,
   summary = PcbComputeSummary(items),
   items = items
  };

  return PcbSerializeWithinBudget(payload);
 }

 static async Task<HttpResponseMessage> PcbSendGetWithSafeRedirectsAsync(
  HttpClient client,
  string url,
  CancellationToken cancellationToken) {
  Uri currentUri;
  if (!Uri.TryCreate(url, UriKind.Absolute, out currentUri) || !IsSafeHttpsUri(currentUri)) {
   throw new InvalidOperationException("Blocked unsafe API discounts request URI");
  }
  for (int hop = 0; hop <= MaxSafeRedirects; hop++) {
   using (var req = new HttpRequestMessage(HttpMethod.Get, currentUri)) {
    req.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);
    req.Headers.TryAddWithoutValidation("Accept", ApiAccept);
    req.Headers.TryAddWithoutValidation("Accept-Language", BrowserAcceptLanguage);
    var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    int code = (int)resp.StatusCode;
    bool isRedirect = code == 301 || code == 302 || code == 303 || code == 307 || code == 308;
    if (!isRedirect || hop == MaxSafeRedirects) {
     return resp;
    }
    Uri location = resp.Headers.Location;
    if (location == null) {
     IEnumerable<string> values;
     if (resp.Headers.TryGetValues("Location", out values)) {
      foreach (string v in values) {
       if (!string.IsNullOrWhiteSpace(v)) {
        Uri.TryCreate(v.Trim(), UriKind.RelativeOrAbsolute, out location);
        break;
       }
      }
     }
    }
    if (location == null) return resp;
    Uri nextUri;
    if (!Uri.TryCreate(currentUri, location, out nextUri)) return resp;
    if (!IsSafeHttpsUri(nextUri)) {
     resp.Dispose();
     throw new InvalidOperationException("Blocked unsafe API discounts redirect URI");
    }
    resp.Dispose();
    currentUri = nextUri;
   }
  }
  throw new HttpRequestException("Too many redirects");
 }

 static async Task<string> PcbReadBoundedJsonBodyAsync(HttpResponseMessage resp, int maxBytes, CancellationToken cancellationToken) {
  if (resp == null || !resp.IsSuccessStatusCode || resp.Content == null) return null;
  string mediaType = resp.Content.Headers.ContentType != null ? resp.Content.Headers.ContentType.MediaType : null;
  if (!string.IsNullOrEmpty(mediaType) && mediaType.IndexOf("html", StringComparison.OrdinalIgnoreCase) >= 0) {
   return null;
  }
  long? contentLength = resp.Content.Headers.ContentLength;
  if (contentLength.HasValue && contentLength.Value > maxBytes) {
   return null;
  }

  using (var stream = await resp.Content.ReadAsStreamAsync())
  using (var ms = new MemoryStream()) {
   byte[] buffer = new byte[16384];
   int total = 0;
   while (true) {
    int read = await stream.ReadAsync(buffer, 0, buffer.Length, cancellationToken);
    if (read <= 0) break;
    total += read;
    if (total > maxBytes) return null;
    ms.Write(buffer, 0, read);
   }
   string text = Encoding.UTF8.GetString(ms.ToArray());
   if (PcbRegexIsMatch(pcbHtmlPrefixRegex, text) || !IsLikelyValidJson(text)) {
    return null;
   }
   return text;
  }
 }

 static async Task<string> PcbFetchGenAiPricesSafeAsync(HttpClient primary, HttpClient fallback, string url) {
  Uri parsedUri;
  if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
   return null;
  }

  var clients = (fallback != null && !ReferenceEquals(primary, fallback))
   ? new HttpClient[] { primary, fallback }
   : new HttpClient[] { primary };

  using (var totalCts = new CancellationTokenSource(TimeSpan.FromSeconds(PcbFetchTimeoutSeconds))) {
   for (int i = 0; i < clients.Length; i++) {
    var client = clients[i];
    if (client == null) continue;
    bool hasFallback = (i < clients.Length - 1);
    try {
     using (var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(totalCts.Token)) {
      if (hasFallback) {
       attemptCts.CancelAfter(TimeSpan.FromSeconds(PcbPrimaryAttemptTimeoutSeconds));
      }
      using (var resp = await PcbSendGetWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, attemptCts.Token)) {
       if (!resp.IsSuccessStatusCode) {
        int code = (int)resp.StatusCode;
        if (hasFallback && (code == 408 || code == 429 || code >= 500)) continue;
        return null;
       }
       string body = await PcbReadBoundedJsonBodyAsync(resp, PcbMaxResponseBytes, attemptCts.Token);
       if (body != null) return body;
       return null;
      }
     }
    } catch (Exception ex) {
     if (totalCts.Token.IsCancellationRequested || !hasFallback || !IsTransientTransportError(ex)) {
      return null;
     }
    }
   }
  }
  return null;
 }

 static string PcbReadCacheFileSafe(string cacheDir, string fileName) {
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

 internal static async Task<string> BuildApiDiscountsRadarJsonAsync(
  HttpClient primary,
  HttpClient fallback,
  string cacheDir) {
  string existingRaw = null;
  string modelRadarRaw = null;
  decimal usdCny = PcbFallbackUsdCny;

  try {
   existingRaw = PcbReadCacheFileSafe(cacheDir, "live-api-discounts.json");
  } catch (Exception) {
   existingRaw = null;
  }

  try {
   modelRadarRaw = PcbReadCacheFileSafe(cacheDir, "live-model-radar.json");
   usdCny = ReadApiDiscountsUsdCny(cacheDir);
  } catch (Exception) {
   modelRadarRaw = null;
   usdCny = PcbFallbackUsdCny;
  }

  string genAiPricesRaw = null;
  try {
   genAiPricesRaw = await PcbFetchGenAiPricesSafeAsync(primary, fallback, PcbGenAiPricesUrl);
  } catch (Exception) {
   genAiPricesRaw = null;
  }

  return await Task.Run(() => BuildApiDiscountsRadarJson(genAiPricesRaw, modelRadarRaw, existingRaw, usdCny, DateTime.UtcNow));
 }

 internal static void SaveApiDiscountsRadarCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid API discounts radar cache payload");
  }
  int bytes = Utf8NoBom.GetByteCount(payload);
  if (bytes > PcbMaxPayloadBytes) {
   throw new InvalidDataException("API discounts radar cache exceeds 30 KB limit: " + bytes.ToString(CultureInfo.InvariantCulture));
  }
  string livePath = Path.Combine(cacheDir, "live-api-discounts.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncApiDiscountsRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-api-discounts.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, ApiDiscountsRadarTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["api-discounts.jsonState"] = "ok";
    data["api-discounts.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm");
   }
   return;
  }

  try {
   string payload = await BuildApiDiscountsRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   if (!IsLikelyValidJson(payload) || Utf8NoBom.GetByteCount(payload) > PcbMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["api-discounts.jsonState"] = "error"; }
    }
    return;
   }
   SaveLiveCache("api-discounts.json", payload);
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["api-discounts.jsonState"] = "error"; }
   }
  }
 }
}
