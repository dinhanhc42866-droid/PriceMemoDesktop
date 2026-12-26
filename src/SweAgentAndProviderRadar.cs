using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

partial class PriceMemoLive {
 internal static readonly TimeSpan SweAgentRadarTtl = TimeSpan.FromMinutes(360);

 const string SweBenchLeaderboardsUrl = "https://raw.githubusercontent.com/swe-bench/swe-bench.github.io/master/data/leaderboards.json";
 const string ModelsDevApiUrl = "https://models.dev/api.json";
 const string SweBenchFallbackUrl = "https://www.swebench.com/";

 const int SweRadarMaxPayloadBytes = 28672;
 const int SweRadarMaxResponseBytes = 20 * 1024 * 1024;
 const int SweRadarTimeoutSeconds = 15;
 const int SweRadarPrimaryAttemptSeconds = 10;
 const int SweRadarMaxEntries = 36;
 const int SweRadarTargetVerified = 28;
 const int SweRadarTargetMultilingual = 8;

 const decimal SweRadarFallbackUsdCny = 7.25m;
 const decimal SweRadarMinUsdCny = 6.0m;
 const decimal SweRadarMaxUsdCny = 8.5m;
 const decimal SweTrajectoryInputM = 0.45m;
 const decimal SweTrajectoryOutputM = 0.018m;

 static readonly Regex sweUsdCnyHeadRegex = new Regex(
  @"""usd_cny""\s*:\s*([0-9]+(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex sweControlCharRegex = new Regex(
  @"[\r\n\t\x00-\x1F\x7F]+",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex sweTokenSplitRegex = new Regex(
  @"[^a-z0-9.]+",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex sweVersionDashRegex = new Regex(
  @"(?<=\d)-(?=\d)",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex sweDatePrefixRegex = new Regex(
  @"^(\d{4}-\d{2}-\d{2})",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 static readonly string[] sweCuratedProviderOrder = {
  "openai",
  "anthropic",
  "google",
  "deepseek",
  "zai",
  "zhipuai",
  "moonshotai",
  "alibaba",
  "minimax",
  "siliconflow",
  "openrouter",
  "xai",
  "mistral",
  "groq",
  "cerebras",
  "togetherai",
  "fireworks-ai",
  "perplexity",
  "cohere",
  "github-models",
  "vercel",
  "cloudflare-workers-ai",
  "huggingface",
  "venice"
 };

 public sealed class SweBenchEntry {
  public int rank { get; set; }
  public string board { get; set; }
  public string name { get; set; }
  public string agent { get; set; }
  public string model { get; set; }
  public string org { get; set; }
  public decimal resolved_pct { get; set; }
  public decimal? instance_cost_usd { get; set; }
  public bool cost_measured { get; set; }
  public decimal? instance_cost_cny { get; set; }
  public decimal? cost_100_cny { get; set; }
  public decimal? avg_calls { get; set; }
  public bool os_agent { get; set; }
  public bool os_model { get; set; }
  public string date { get; set; }
  public string value_tier { get; set; }
  public string url { get; set; }
 }

 public sealed class ProviderSdkEntry {
  public string id { get; set; }
  public string name { get; set; }
  public string npm { get; set; }
  public string env { get; set; }
  public string api_url { get; set; }
  public string doc_url { get; set; }
  public int model_count { get; set; }
  public int reasoning_count { get; set; }
  public int tool_call_count { get; set; }
  public int open_weights_count { get; set; }
  public int free_count { get; set; }
  public decimal? min_in_usd_1m { get; set; }
  public decimal? min_out_usd_1m { get; set; }
  public decimal? min_in_cny_1m { get; set; }
  public string flagship_model { get; set; }
 }

 public sealed class SweSourceStatus {
  public bool ok { get; set; }
  public int count { get; set; }
  public int verified_total { get; set; }
  public int multilingual_total { get; set; }
 }

 public sealed class SweSourcesEnvelope {
  public SweSourceStatus swe_bench { get; set; }
  public SweSourceStatus models_dev { get; set; }
 }

 public sealed class SweRadarSummary {
  public int swe_count { get; set; }
  public int measured_cost_count { get; set; }
  public int os_agent_count { get; set; }
  public int os_model_count { get; set; }
  public decimal best_resolved_pct { get; set; }
  public string best_resolved_name { get; set; }
  public decimal? min_cost_cny { get; set; }
  public string min_cost_name { get; set; }
  public int provider_count { get; set; }
  public int total_models { get; set; }
 }

 public sealed class SweAgentRadarPayload {
  public string updated_at { get; set; }
  public decimal usd_cny { get; set; }
  public SweSourcesEnvelope sources { get; set; }
  public SweRadarSummary summary { get; set; }
  public List<SweBenchEntry> swe_entries { get; set; }
  public List<ProviderSdkEntry> providers { get; set; }
 }

 sealed class SweModelRateRef {
  public string Id;
  public string Name;
  public string NormKey;
  public HashSet<string> Tokens;
  public decimal InputUsd1M;
  public decimal OutputUsd1M;
 }

 static string SweCleanText(string value, int maxLen) {
  if (string.IsNullOrWhiteSpace(value)) return "";
  string cleaned;
  try {
   cleaned = sweControlCharRegex.Replace(value, " ").Trim();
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

 static decimal SweRoundClean(decimal value, int decimals) {
  decimal rounded = Math.Round(value, decimals, MidpointRounding.AwayFromZero);
  if (rounded == 0m) return 0m;
  string fmt = decimals <= 2 ? "0.##" : (decimals <= 3 ? "0.###" : "0.####");
  decimal clean;
  if (decimal.TryParse(rounded.ToString(fmt, CultureInfo.InvariantCulture), NumberStyles.Number, CultureInfo.InvariantCulture, out clean)) {
   return clean;
  }
  return rounded;
 }

 static bool SweTryParseDecimal(object raw, out decimal value) {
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

 static bool SweParseBool(object raw) {
  if (raw == null) return false;
  if (raw is bool) return (bool)raw;
  string s = Convert.ToString(raw, CultureInfo.InvariantCulture);
  if (string.IsNullOrWhiteSpace(s)) return false;
  bool parsed;
  return bool.TryParse(s.Trim(), out parsed) && parsed;
 }

 static int SweParseInt(object raw, int fallback) {
  if (raw == null) return fallback;
  if (raw is int) return (int)raw;
  if (raw is long) {
   long lv = (long)raw;
   if (lv >= int.MinValue && lv <= int.MaxValue) return (int)lv;
   return fallback;
  }
  decimal dv;
  if (SweTryParseDecimal(raw, out dv)) {
   decimal r = Math.Round(dv, 0, MidpointRounding.AwayFromZero);
   if (r >= int.MinValue && r <= int.MaxValue) return (int)r;
  }
  return fallback;
 }

 static string SweGetDictString(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return "";
  return Convert.ToString(obj, CultureInfo.InvariantCulture) ?? "";
 }

 static string SweSanitizeHttpsUrl(string rawUrl) {
  if (string.IsNullOrWhiteSpace(rawUrl)) return "";
  string candidate = rawUrl.Trim();
  Uri parsed;
  if (Uri.TryCreate(candidate, UriKind.Absolute, out parsed) && IsSafeHttpsUri(parsed)) {
   return parsed.AbsoluteUri;
  }
  return "";
 }

 static string SweExtractSafeUrlField(Dictionary<string, object> dict, string key, string fallbackUrl) {
  object obj;
  if (dict != null && dict.TryGetValue(key, out obj) && obj != null) {
   string single = obj as string;
   if (!string.IsNullOrWhiteSpace(single)) {
    string safe = SweSanitizeHttpsUrl(single);
    if (!string.IsNullOrEmpty(safe)) return safe;
   } else {
    var list = obj as IList;
    if (list != null) {
     for (int i = 0; i < list.Count; i++) {
      string itemStr = list[i] as string;
      string safe = SweSanitizeHttpsUrl(itemStr);
      if (!string.IsNullOrEmpty(safe)) return safe;
     }
    }
   }
  }
  return fallbackUrl ?? "";
 }

 static bool SweTryReadUsdCnyFromHead(string path, out decimal rate) {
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
    var m = sweUsdCnyHeadRegex.Match(head);
    decimal parsed;
    if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)) {
     if (parsed >= SweRadarMinUsdCny && parsed <= SweRadarMaxUsdCny) {
      rate = SweRoundClean(parsed, 4);
      return true;
     }
    }
   } catch (RegexMatchTimeoutException) { }
  } catch (Exception) { }
  return false;
 }

 static bool SweTryReadUsdCnyFromFxFile(string path, out decimal rate) {
  rate = 0m;
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
  try {
   string raw = ReadTextReadOnlyShared(path);
   if (!IsLikelyValidJson(raw)) return false;
   var root = Codec().DeserializeObject(raw) as Dictionary<string, object>;
   if (root == null) return false;

   object topObj;
   decimal parsed;
   if (root.TryGetValue("usd_cny", out topObj) && SweTryParseDecimal(topObj, out parsed)) {
    if (parsed >= SweRadarMinUsdCny && parsed <= SweRadarMaxUsdCny) {
     rate = SweRoundClean(parsed, 4);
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
      if (!string.Equals(SweGetDictString(cur, "code").Trim(), "USD", StringComparison.OrdinalIgnoreCase)) continue;
      object cnyObj;
      if (cur.TryGetValue("cny_per_unit", out cnyObj) && SweTryParseDecimal(cnyObj, out parsed)) {
       if (parsed >= SweRadarMinUsdCny && parsed <= SweRadarMaxUsdCny) {
        rate = SweRoundClean(parsed, 4);
        return true;
       }
      }
      object upcObj;
      decimal upc;
      if (cur.TryGetValue("units_per_cny", out upcObj) && SweTryParseDecimal(upcObj, out upc) && upc > 0.05m) {
       decimal inv = 1m / upc;
       if (inv >= SweRadarMinUsdCny && inv <= SweRadarMaxUsdCny) {
        rate = SweRoundClean(inv, 4);
        return true;
       }
      }
     }
    }
   }
  } catch (Exception) { }
  return false;
 }

 internal static decimal ReadSweRadarUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return SweRadarFallbackUsdCny;
  decimal rate;
  if (SweTryReadUsdCnyFromFxFile(Path.Combine(cacheDir, "live-fx-payment.json"), out rate)) {
   return rate;
  }
  if (SweTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-sms-prices.json"), out rate)) {
   return rate;
  }
  if (SweTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-model-radar.json"), out rate)) {
   return rate;
  }
  return SweRadarFallbackUsdCny;
 }

 static int SkipJsonWhitespace(string s, int pos) {
  int n = s.Length;
  while (pos < n) {
   char c = s[pos];
   if (c == ' ' || c == '\t' || c == '\r' || c == '\n') {
    pos++;
   } else {
    break;
   }
  }
  return pos;
 }

 static int ScanJsonStringEnd(string s, int openQuoteIdx) {
  int n = s.Length;
  int p = openQuoteIdx + 1;
  while (p < n) {
   char c = s[p];
   if (c == '\\') {
    p += 2;
    continue;
   }
   if (c == '"') {
    return p;
   }
   p++;
  }
  return -1;
 }

 static int ScanJsonBalancedContainerEnd(string s, int openIdx) {
  int n = s.Length;
  if (openIdx < 0 || openIdx >= n) return -1;
  char openChar = s[openIdx];
  char closeChar = openChar == '{' ? '}' : ']';
  int depth = 0;
  int p = openIdx;
  while (p < n) {
   char c = s[p];
   if (c == '"') {
    int strEnd = ScanJsonStringEnd(s, p);
    if (strEnd < 0) return -1;
    p = strEnd + 1;
    continue;
   }
   if (c == openChar) {
    depth++;
   } else if (c == closeChar) {
    depth--;
    if (depth == 0) return p;
   }
   p++;
  }
  return -1;
 }

 static int ScanJsonAnyValueEnd(string s, int valStart) {
  int n = s.Length;
  if (valStart < 0 || valStart >= n) return -1;
  char c = s[valStart];
  if (c == '{' || c == '[') {
   return ScanJsonBalancedContainerEnd(s, valStart);
  }
  if (c == '"') {
   return ScanJsonStringEnd(s, valStart);
  }
  int p = valStart;
  while (p < n) {
   char ch = s[p];
   if (ch == ',' || ch == '}' || ch == ']' || ch == ' ' || ch == '\t' || ch == '\r' || ch == '\n') {
    return p - 1;
   }
   p++;
  }
  return n - 1;
 }

 static bool JsonStringTokenEqualsLiteral(string json, int openQuote, int closeQuote, string expected) {
  int rawLen = closeQuote - openQuote - 1;
  if (rawLen == expected.Length) {
   bool hasEscape = false;
   for (int i = 0; i < rawLen; i++) {
    char ch = json[openQuote + 1 + i];
    if (ch == '\\') { hasEscape = true; break; }
    if (ch != expected[i]) return false;
   }
   if (!hasEscape) return true;
  }
  if (json.IndexOf('\\', openQuote + 1, Math.Max(0, rawLen)) < 0) return false;
  var sb = new StringBuilder(rawLen);
  int p = openQuote + 1;
  while (p < closeQuote) {
   char ch = json[p];
   if (ch == '\\' && p + 1 < closeQuote) {
    char nxt = json[p + 1];
    if (nxt == '"' || nxt == '\\' || nxt == '/') { sb.Append(nxt); p += 2; continue; }
    if (nxt == 'b') { sb.Append('\b'); p += 2; continue; }
    if (nxt == 'f') { sb.Append('\f'); p += 2; continue; }
    if (nxt == 'n') { sb.Append('\n'); p += 2; continue; }
    if (nxt == 'r') { sb.Append('\r'); p += 2; continue; }
    if (nxt == 't') { sb.Append('\t'); p += 2; continue; }
    if (nxt == 'u' && p + 5 < closeQuote) {
     int code;
     if (int.TryParse(json.Substring(p + 2, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code)) {
      sb.Append((char)code);
      p += 6;
      continue;
     }
    }
   }
   sb.Append(ch);
   p++;
  }
  return string.Equals(sb.ToString(), expected, StringComparison.Ordinal);
 }

 static string ReadJsonStringToken(string json, int openQuote, int closeQuote) {
  int rawLen = closeQuote - openQuote - 1;
  if (rawLen <= 0) return "";
  if (json.IndexOf('\\', openQuote + 1, rawLen) < 0) {
   return json.Substring(openQuote + 1, rawLen);
  }
  var sb = new StringBuilder(rawLen);
  int p = openQuote + 1;
  while (p < closeQuote) {
   char ch = json[p];
   if (ch == '\\' && p + 1 < closeQuote) {
    char nxt = json[p + 1];
    if (nxt == '"' || nxt == '\\' || nxt == '/') { sb.Append(nxt); p += 2; continue; }
    if (nxt == 'b') { sb.Append('\b'); p += 2; continue; }
    if (nxt == 'f') { sb.Append('\f'); p += 2; continue; }
    if (nxt == 'n') { sb.Append('\n'); p += 2; continue; }
    if (nxt == 'r') { sb.Append('\r'); p += 2; continue; }
    if (nxt == 't') { sb.Append('\t'); p += 2; continue; }
    if (nxt == 'u' && p + 5 < closeQuote) {
     int code;
     if (int.TryParse(json.Substring(p + 2, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code)) {
      sb.Append((char)code);
      p += 6;
      continue;
     }
    }
   }
   sb.Append(ch);
   p++;
  }
  return sb.ToString();
 }

 internal static string StripJsonPropertyObjects(string json, string propName) {
  if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(propName)) return json;
  int n = json.Length;
  var sb = new StringBuilder(Math.Min(n, 262144));
  int copyStart = 0;
  int i = 0;

  while (i < n) {
   char c = json[i];
   if (c != '"') {
    i++;
    continue;
   }
   int closeQuote = ScanJsonStringEnd(json, i);
   if (closeQuote < 0) break;

   if (JsonStringTokenEqualsLiteral(json, i, closeQuote, propName)) {
    int afterKey = SkipJsonWhitespace(json, closeQuote + 1);
    if (afterKey < n && json[afterKey] == ':') {
     int valStart = SkipJsonWhitespace(json, afterKey + 1);
     if (valStart < n && json[valStart] == '{') {
      int valEnd = ScanJsonBalancedContainerEnd(json, valStart);
      if (valEnd > valStart) {
       sb.Append(json, copyStart, valStart - copyStart);
       sb.Append("null");
       copyStart = valEnd + 1;
       i = valEnd + 1;
       continue;
      }
     }
    }
   }
   i = closeQuote + 1;
  }

  if (copyStart == 0) return json;
  if (copyStart < n) {
   sb.Append(json, copyStart, n - copyStart);
  }
  return sb.ToString();
 }

 internal static Dictionary<string, string> ExtractTopLevelProviderObjects(string rawJson, HashSet<string> wantedIds) {
  var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
  if (string.IsNullOrEmpty(rawJson) || wantedIds == null || wantedIds.Count == 0) return result;

  int n = rawJson.Length;
  int p = SkipJsonWhitespace(rawJson, 0);
  if (p < n && rawJson[p] == '\uFEFF') {
   p = SkipJsonWhitespace(rawJson, p + 1);
  }
  if (p >= n || rawJson[p] != '{') return result;
  p++;

  while (p < n) {
   p = SkipJsonWhitespace(rawJson, p);
   if (p >= n || rawJson[p] == '}') break;
   if (rawJson[p] == ',') {
    p++;
    continue;
   }
   if (rawJson[p] != '"') break;
   int keyEnd = ScanJsonStringEnd(rawJson, p);
   if (keyEnd < 0) break;

   string key = ReadJsonStringToken(rawJson, p, keyEnd);
   p = SkipJsonWhitespace(rawJson, keyEnd + 1);
   if (p >= n || rawJson[p] != ':') break;
   p = SkipJsonWhitespace(rawJson, p + 1);
   if (p >= n) break;

   int valStart = p;
   int valEnd = ScanJsonAnyValueEnd(rawJson, valStart);
   if (valEnd < valStart) break;

   if (rawJson[valStart] == '{' && wantedIds.Contains(key)) {
    result[key] = rawJson.Substring(valStart, valEnd - valStart + 1);
    if (result.Count >= wantedIds.Count) break;
   }

   p = valEnd + 1;
  }

  return result;
 }

 static HashSet<string> TokenizeModelName(string raw) {
  var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  if (string.IsNullOrWhiteSpace(raw)) return set;
  string s = raw.Trim().ToLowerInvariant();
  int slash = s.IndexOf('/');
  if (slash >= 0 && slash + 1 < s.Length) {
   s = s.Substring(slash + 1);
  }
  int colon = s.IndexOf(':');
  if (colon >= 0 && colon + 1 < s.Length) {
   string beforeColon = s.Substring(0, colon).Trim();
   if (beforeColon == "openai" || beforeColon == "anthropic" || beforeColon == "google"
    || beforeColon == "deepseek" || beforeColon == "qwen" || beforeColon == "z.ai"
    || beforeColon == "moonshotai" || beforeColon == "minimax" || beforeColon == "xai"
    || beforeColon == "meta" || beforeColon == "mistral") {
    s = s.Substring(colon + 1);
   }
  }
  try {
   s = sweVersionDashRegex.Replace(s, ".");
  } catch (RegexMatchTimeoutException) { }

  string[] parts;
  try {
   parts = sweTokenSplitRegex.Split(s);
  } catch (RegexMatchTimeoutException) {
   parts = s.Split(new[] { ' ', '-', '_', '/', ':' }, StringSplitOptions.RemoveEmptyEntries);
  }
  for (int i = 0; i < parts.Length; i++) {
   string tok = parts[i].Trim('.');
   if (tok.Length == 0) continue;
   if (tok == "preview" || tok == "high" || tok == "medium" || tok == "low" || tok == "thinking" || tok == "latest" || tok == "instruct" || tok == "chat" || tok == "exp") {
    continue;
   }
   if (tok.Length == 8) {
    bool allDigits = true;
    for (int j = 0; j < 8; j++) {
     if (!char.IsDigit(tok[j])) { allDigits = false; break; }
    }
    if (allDigits) continue;
   }
   set.Add(tok);
  }
  return set;
 }

 static string BuildCanonicalTokenKey(HashSet<string> tokens) {
  if (tokens == null || tokens.Count == 0) return "";
  var list = new List<string>(tokens);
  list.Sort(StringComparer.OrdinalIgnoreCase);
  return string.Join(" ", list.ToArray());
 }

 static List<SweModelRateRef> ParseModelRadarRates(string modelRadarRaw) {
  var list = new List<SweModelRateRef>();
  if (string.IsNullOrWhiteSpace(modelRadarRaw) || !IsLikelyValidJson(modelRadarRaw)) return list;
  try {
   var root = Codec().DeserializeObject(modelRadarRaw) as Dictionary<string, object>;
   if (root == null) return list;
   object modelsObj;
   if (!root.TryGetValue("models", out modelsObj)) return list;
   var arr = modelsObj as IList;
   if (arr == null) return list;

   for (int i = 0; i < arr.Count; i++) {
    var row = arr[i] as Dictionary<string, object>;
    if (row == null) continue;
    decimal inUsd = 0m, outUsd = 0m;
    object inObj, outObj;
    if (!row.TryGetValue("input_usd_1m", out inObj) || !SweTryParseDecimal(inObj, out inUsd)) continue;
    if (!row.TryGetValue("output_usd_1m", out outObj) || !SweTryParseDecimal(outObj, out outUsd)) continue;
    if (inUsd <= 0m && outUsd <= 0m) continue;

    string id = SweGetDictString(row, "id").Trim();
    string name = SweGetDictString(row, "name").Trim();
    if (string.IsNullOrEmpty(id) && string.IsNullOrEmpty(name)) continue;

    var tokens = TokenizeModelName(string.IsNullOrEmpty(id) ? name : id);
    if (tokens.Count < 2) {
     var nameTokens = TokenizeModelName(name);
     foreach (var nt in nameTokens) tokens.Add(nt);
    }
    if (tokens.Count == 0) continue;

    list.Add(new SweModelRateRef {
     Id = id,
     Name = name,
     NormKey = BuildCanonicalTokenKey(tokens),
     Tokens = tokens,
     InputUsd1M = inUsd,
     OutputUsd1M = outUsd
    });
   }
  } catch (Exception) {
   list.Clear();
  }
  return list;
 }

 static bool HasDigitToken(string s) {
  for (int i = 0; i < s.Length; i++) {
   if (char.IsDigit(s[i])) return true;
  }
  return false;
 }

 static readonly HashSet<string> sweTierDiscriminators = new HashSet<string>(new[] {
  "opus", "sonnet", "haiku", "fable", "mythos",
  "pro", "flash", "lite", "mini", "nano", "ultra", "air", "plus", "max", "prime", "turbo",
  "codex", "cyber", "vision", "omni", "spark", "ember", "glimmer", "wonder",
  "r1", "v3", "v4", "o1", "o3", "o4", "k2", "k3", "m2", "m3", "m4"
 }, StringComparer.OrdinalIgnoreCase);

 static SweModelRateRef MatchModelRate(string modelDisplay, string tagModel, List<SweModelRateRef> rates) {
  if (rates == null || rates.Count == 0) return null;
  string[] candidates = new string[] { tagModel, modelDisplay };

  for (int c = 0; c < candidates.Length; c++) {
   string cand = candidates[c];
   if (string.IsNullOrWhiteSpace(cand)) continue;
   if (string.Equals(cand.Trim(), "Multiple", StringComparison.OrdinalIgnoreCase)) continue;
   var qTokens = TokenizeModelName(cand);
   if (qTokens.Count < 2) continue;
   string qKey = BuildCanonicalTokenKey(qTokens);

   for (int i = 0; i < rates.Count; i++) {
    if (string.Equals(rates[i].NormKey, qKey, StringComparison.OrdinalIgnoreCase)) {
     return rates[i];
    }
   }

   SweModelRateRef best = null;
   int bestScore = 0;
   for (int i = 0; i < rates.Count; i++) {
    var r = rates[i];
    bool allMatched = true;
    foreach (string qt in qTokens) {
     if (!r.Tokens.Contains(qt)) {
      allMatched = false;
      break;
     }
    }
    if (!allMatched) continue;

    bool extraMismatch = false;
    int extraTokens = 0;
    foreach (string rt in r.Tokens) {
     if (!qTokens.Contains(rt)) {
      extraTokens++;
      if (HasDigitToken(rt) || sweTierDiscriminators.Contains(rt)) {
       extraMismatch = true;
       break;
      }
     }
    }
    if (extraMismatch || extraTokens > 2) continue;

    int score = qTokens.Count * 100 - extraTokens * 20;
    if (score > bestScore) {
     bestScore = score;
     best = r;
    }
   }
   if (best != null) return best;
  }
  return null;
 }

 static string ExtractTagModel(Dictionary<string, object> row) {
  object tagsObj;
  if (row == null || !row.TryGetValue("tags", out tagsObj)) return "";
  var list = tagsObj as IList;
  if (list == null) return "";
  for (int i = 0; i < list.Count; i++) {
   string tag = list[i] as string;
   if (string.IsNullOrWhiteSpace(tag)) continue;
   string trimmed = tag.Trim();
   if (trimmed.StartsWith("Model:", StringComparison.OrdinalIgnoreCase)) {
    return trimmed.Substring(6).Trim();
   }
  }
  return "";
 }

 static string ClassifySweValueTier(decimal resolvedPct, decimal? costUsd) {
  if (costUsd.HasValue && costUsd.Value > 0m) {
   if ((costUsd.Value <= 0.40m && resolvedPct >= 68.0m) || (costUsd.Value <= 0.20m && resolvedPct >= 58.0m)) {
    return "性价比天花板";
   }
   decimal scorePerUsd = resolvedPct / Math.Max(0.05m, costUsd.Value);
   if (scorePerUsd >= 220m && resolvedPct >= 60.0m) {
    return "性价比天花板";
   }
  }
  if (resolvedPct >= 76.0m) {
   return "SOTA旗舰";
  }
  return "主力均衡";
 }

 static string NormalizeSweDate(string raw) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  string trimmed = raw.Trim();
  try {
   var m = sweDatePrefixRegex.Match(trimmed);
   if (m.Success) return m.Groups[1].Value;
  } catch (RegexMatchTimeoutException) { }
  DateTime dt;
  if (DateTime.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out dt)) {
   return dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
  }
  return SweCleanText(trimmed, 16);
 }

 static List<SweBenchEntry> ParseSweBenchBoardList(
  IList results,
  string boardName,
  decimal usdCny,
  List<SweModelRateRef> modelRates) {
  var list = new List<SweBenchEntry>();
  if (results == null) return list;

  var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  for (int i = 0; i < results.Count; i++) {
   var row = results[i] as Dictionary<string, object>;
   if (row == null) continue;

   decimal resolvedPct = 0m;
   object resObj;
   if (!row.TryGetValue("resolved", out resObj) || !SweTryParseDecimal(resObj, out resolvedPct)) continue;
   if (resolvedPct <= 0m || resolvedPct > 100m) continue;

   string name = SweCleanText(SweGetDictString(row, "name"), 64);
   string agent = SweCleanText(SweGetDictString(row, "agent"), 40);
   string model = SweCleanText(SweGetDictString(row, "model_display"), 40);
   string tagModel = ExtractTagModel(row);
   if (string.IsNullOrEmpty(model)) model = SweCleanText(tagModel, 40);
   if (string.IsNullOrEmpty(name)) {
    name = !string.IsNullOrEmpty(agent) && !string.IsNullOrEmpty(model)
     ? SweCleanText(agent + " + " + model, 64)
     : (!string.IsNullOrEmpty(model) ? model : agent);
   }
   if (string.IsNullOrEmpty(name)) continue;

   string org = SweCleanText(SweGetDictString(row, "model_org"), 32);
   if (string.IsNullOrEmpty(org)) org = SweCleanText(SweGetDictString(row, "agent_org"), 32);

   string dedupKey = boardName + "|" + agent + "|" + model + "|" + name;
   if (!seen.Add(dedupKey)) continue;

   decimal? costUsd = null;
   bool costMeasured = false;
   object instCostObj;
   decimal parsedCost;
   if (row.TryGetValue("instance_cost", out instCostObj) && SweTryParseDecimal(instCostObj, out parsedCost) && parsedCost > 0m && parsedCost < 500m) {
    costUsd = SweRoundClean(parsedCost, 4);
    costMeasured = true;
   } else {
    var matchedRate = MatchModelRate(model, tagModel, modelRates);
    if (matchedRate != null) {
     decimal est = matchedRate.InputUsd1M * SweTrajectoryInputM + matchedRate.OutputUsd1M * SweTrajectoryOutputM;
     if (est > 0m && est < 500m) {
      costUsd = SweRoundClean(est, 4);
      costMeasured = false;
     }
    }
   }

   decimal? costCny = null;
   decimal? cost100Cny = null;
   if (costUsd.HasValue) {
    costCny = SweRoundClean(costUsd.Value * usdCny, 2);
    cost100Cny = SweRoundClean(costUsd.Value * 100m * usdCny, 1);
   }

   decimal? avgCalls = null;
   object callsObj;
   decimal parsedCalls;
   if (row.TryGetValue("instance_calls", out callsObj) && SweTryParseDecimal(callsObj, out parsedCalls) && parsedCalls > 0m && parsedCalls < 10000m) {
    avgCalls = SweRoundClean(parsedCalls, 1);
   }

   bool osAgent = SweParseBool(row.ContainsKey("os_system") ? row["os_system"] : null);
   bool osModel = SweParseBool(row.ContainsKey("os_model") ? row["os_model"] : null);
   string dateStr = NormalizeSweDate(SweGetDictString(row, "date"));
   string url = SweExtractSafeUrlField(row, "site", SweBenchFallbackUrl);

   decimal roundedRes = SweRoundClean(resolvedPct, 2);
   list.Add(new SweBenchEntry {
    rank = 0,
    board = boardName,
    name = name,
    agent = agent,
    model = model,
    org = org,
    resolved_pct = roundedRes,
    instance_cost_usd = costUsd,
    cost_measured = costMeasured,
    instance_cost_cny = costCny,
    cost_100_cny = cost100Cny,
    avg_calls = avgCalls,
    os_agent = osAgent,
    os_model = osModel,
    date = dateStr,
    value_tier = ClassifySweValueTier(roundedRes, costUsd),
    url = url
   });
  }

  list.Sort(delegate(SweBenchEntry a, SweBenchEntry b) {
   int cmp = b.resolved_pct.CompareTo(a.resolved_pct);
   if (cmp != 0) return cmp;
   if (a.cost_measured != b.cost_measured) return b.cost_measured.CompareTo(a.cost_measured);
   decimal ca = a.instance_cost_usd.HasValue ? a.instance_cost_usd.Value : 999999m;
   decimal cb = b.instance_cost_usd.HasValue ? b.instance_cost_usd.Value : 999999m;
   cmp = ca.CompareTo(cb);
   if (cmp != 0) return cmp;
   cmp = string.Compare(b.date ?? "", a.date ?? "", StringComparison.Ordinal);
   if (cmp != 0) return cmp;
   return string.Compare(a.name ?? "", b.name ?? "", StringComparison.OrdinalIgnoreCase);
  });

  return list;
 }

 static List<SweBenchEntry> ParseSweBenchEntries(
  string sweRaw,
  decimal usdCny,
  List<SweModelRateRef> modelRates,
  out int verifiedTotal,
  out int multilingualTotal) {
  verifiedTotal = 0;
  multilingualTotal = 0;
  var merged = new List<SweBenchEntry>();
  if (string.IsNullOrWhiteSpace(sweRaw)) return merged;

  try {
   string stripped = StripJsonPropertyObjects(sweRaw, "per_instance_details");
   if (!IsLikelyValidJson(stripped)) return merged;
   var root = Codec().DeserializeObject(stripped) as Dictionary<string, object>;
   if (root == null) return merged;

   object lbObj;
   if (!root.TryGetValue("leaderboards", out lbObj)) return merged;
   var lbList = lbObj as IList;
   if (lbList == null) return merged;

   List<SweBenchEntry> verifiedList = new List<SweBenchEntry>();
   List<SweBenchEntry> multiList = new List<SweBenchEntry>();

   for (int i = 0; i < lbList.Count; i++) {
    var boardDict = lbList[i] as Dictionary<string, object>;
    if (boardDict == null) continue;
    string bName = SweGetDictString(boardDict, "name").Trim();
    object resListObj;
    if (!boardDict.TryGetValue("results", out resListObj)) continue;
    var resList = resListObj as IList;
    if (resList == null || resList.Count == 0) continue;

    if (string.Equals(bName, "Verified", StringComparison.OrdinalIgnoreCase)) {
     verifiedTotal = resList.Count;
     verifiedList = ParseSweBenchBoardList(resList, "Verified", usdCny, modelRates);
    } else if (string.Equals(bName, "Multilingual", StringComparison.OrdinalIgnoreCase)) {
     multilingualTotal = resList.Count;
     multiList = ParseSweBenchBoardList(resList, "Multilingual", usdCny, modelRates);
    }
   }

   int takeMulti = Math.Min(SweRadarTargetMultilingual, multiList.Count);
   int takeVerified = Math.Min(SweRadarMaxEntries - takeMulti, verifiedList.Count);
   if (takeVerified + takeMulti < SweRadarMaxEntries && multiList.Count > takeMulti) {
    takeMulti = Math.Min(multiList.Count, SweRadarMaxEntries - takeVerified);
   }

   for (int i = 0; i < takeVerified; i++) merged.Add(verifiedList[i]);
   for (int i = 0; i < takeMulti; i++) merged.Add(multiList[i]);

   merged.Sort(delegate(SweBenchEntry a, SweBenchEntry b) {
    int cmp = b.resolved_pct.CompareTo(a.resolved_pct);
    if (cmp != 0) return cmp;
    if (a.board != b.board) {
     return string.Equals(a.board, "Verified", StringComparison.Ordinal) ? -1 : 1;
    }
    if (a.cost_measured != b.cost_measured) return b.cost_measured.CompareTo(a.cost_measured);
    decimal ca = a.instance_cost_usd.HasValue ? a.instance_cost_usd.Value : 999999m;
    decimal cb = b.instance_cost_usd.HasValue ? b.instance_cost_usd.Value : 999999m;
    cmp = ca.CompareTo(cb);
    if (cmp != 0) return cmp;
    return string.Compare(a.name ?? "", b.name ?? "", StringComparison.OrdinalIgnoreCase);
   });

   for (int i = 0; i < merged.Count; i++) {
    merged[i].rank = i + 1;
   }
  } catch (Exception) {
   merged.Clear();
  }
  return merged;
 }

 static bool IsNonChatSpecialtyModel(string idAndName) {
  if (string.IsNullOrEmpty(idAndName)) return false;
  string low = idAndName.ToLowerInvariant();
  return low.IndexOf("embed", StringComparison.Ordinal) >= 0
   || low.IndexOf("rerank", StringComparison.Ordinal) >= 0
   || low.IndexOf("whisper", StringComparison.Ordinal) >= 0
   || low.IndexOf("tts", StringComparison.Ordinal) >= 0
   || low.IndexOf("moderation", StringComparison.Ordinal) >= 0
   || low.IndexOf("dall-e", StringComparison.Ordinal) >= 0
   || low.IndexOf("imagen", StringComparison.Ordinal) >= 0
   || low.IndexOf("veo", StringComparison.Ordinal) >= 0
   || low.IndexOf("sora", StringComparison.Ordinal) >= 0
   || low.IndexOf("audio", StringComparison.Ordinal) >= 0
   || low.IndexOf("realtime", StringComparison.Ordinal) >= 0
   || low.IndexOf("transcribe", StringComparison.Ordinal) >= 0;
 }

 static ProviderSdkEntry ParseSingleProviderSlice(string providerId, string sliceJson, decimal usdCny) {
  if (string.IsNullOrWhiteSpace(sliceJson) || !IsLikelyValidJson(sliceJson)) return null;
  try {
   var obj = Codec().DeserializeObject(sliceJson) as Dictionary<string, object>;
   if (obj == null) return null;

   string id = SweCleanText(SweGetDictString(obj, "id"), 32);
   if (string.IsNullOrEmpty(id)) id = SweCleanText(providerId, 32);
   string name = SweCleanText(SweGetDictString(obj, "name"), 36);
   if (string.IsNullOrEmpty(name)) name = id;
   string npm = SweCleanText(SweGetDictString(obj, "npm"), 44);

   string envVar = "";
   object envObj;
   if (obj.TryGetValue("env", out envObj)) {
    var envList = envObj as IList;
    if (envList != null) {
     for (int i = 0; i < envList.Count; i++) {
      string ev = SweCleanText(envList[i] as string, 44);
      if (!string.IsNullOrEmpty(ev)) {
       envVar = ev;
       break;
      }
     }
    } else {
     envVar = SweCleanText(envObj as string, 44);
    }
   }

   string apiUrl = SweSanitizeHttpsUrl(SweGetDictString(obj, "api"));
   string docUrl = SweSanitizeHttpsUrl(SweGetDictString(obj, "doc"));

   int modelCount = 0;
   int reasoningCount = 0;
   int toolCallCount = 0;
   int openWeightsCount = 0;
   int freeCount = 0;
   decimal? minInUsd = null;
   decimal? minOutUsd = null;

   string bestFlagship = "";
   int bestFlagshipTier = -1;
   decimal bestFlagshipOut = -1m;
   string bestFlagshipDate = "";

   object modelsObj;
   if (obj.TryGetValue("models", out modelsObj)) {
    var modelsDict = modelsObj as Dictionary<string, object>;
    if (modelsDict != null) {
     foreach (var kv in modelsDict) {
      var m = kv.Value as Dictionary<string, object>;
      if (m == null) continue;
      modelCount++;

      bool isReasoning = SweParseBool(m.ContainsKey("reasoning") ? m["reasoning"] : null);
      bool isToolCall = SweParseBool(m.ContainsKey("tool_call") ? m["tool_call"] : null);
      bool isOpenWeights = SweParseBool(m.ContainsKey("open_weights") ? m["open_weights"] : null);
      if (isReasoning) reasoningCount++;
      if (isToolCall) toolCallCount++;
      if (isOpenWeights) openWeightsCount++;

      decimal inCost = -1m;
      decimal outCost = -1m;
      bool hasIn = false;
      bool hasOut = false;

      object costObj;
      if (m.TryGetValue("cost", out costObj)) {
       var costDict = costObj as Dictionary<string, object>;
       if (costDict != null) {
        object ciObj, coObj;
        if (costDict.TryGetValue("input", out ciObj) && SweTryParseDecimal(ciObj, out inCost) && inCost >= 0m) {
         hasIn = true;
        }
        if (costDict.TryGetValue("output", out coObj) && SweTryParseDecimal(coObj, out outCost) && outCost >= 0m) {
         hasOut = true;
        }
       }
      }

      if (hasIn && inCost == 0m && (!hasOut || outCost == 0m)) {
       freeCount++;
      } else {
       if (hasIn && inCost > 0m && (!minInUsd.HasValue || inCost < minInUsd.Value)) {
        minInUsd = SweRoundClean(inCost, 4);
       }
       if (hasOut && outCost > 0m && (!minOutUsd.HasValue || outCost < minOutUsd.Value)) {
        minOutUsd = SweRoundClean(outCost, 4);
       }
      }

      string mName = SweCleanText(SweGetDictString(m, "name"), 36);
      if (string.IsNullOrEmpty(mName)) mName = SweCleanText(kv.Key, 36);
      string mDate = NormalizeSweDate(SweGetDictString(m, "release_date"));
      if (string.IsNullOrEmpty(mDate)) mDate = NormalizeSweDate(SweGetDictString(m, "last_updated"));

      bool isSpecialty = IsNonChatSpecialtyModel(kv.Key + " " + mName);
      string lowerKeyName = (kv.Key + " " + mName).ToLowerInvariant();
      bool isFlashOrMini = lowerKeyName.IndexOf("flash", StringComparison.Ordinal) >= 0
       || lowerKeyName.IndexOf("mini", StringComparison.Ordinal) >= 0
       || lowerKeyName.IndexOf("nano", StringComparison.Ordinal) >= 0
       || lowerKeyName.IndexOf("lite", StringComparison.Ordinal) >= 0
       || lowerKeyName.IndexOf("haiku", StringComparison.Ordinal) >= 0;
      int tier = (isSpecialty ? 0 : 8) + (isFlashOrMini ? 0 : 4) + (isReasoning ? 2 : 0) + (isToolCall ? 1 : 0);
      decimal rankOut = hasOut ? outCost : 0m;

      bool isBetter = false;
      if (tier > bestFlagshipTier) {
       isBetter = true;
      } else if (tier == bestFlagshipTier) {
       if (rankOut > bestFlagshipOut) {
        isBetter = true;
       } else if (rankOut == bestFlagshipOut && string.Compare(mDate ?? "", bestFlagshipDate ?? "", StringComparison.Ordinal) > 0) {
        isBetter = true;
       }
      }
      if (isBetter && !string.IsNullOrEmpty(mName)) {
       bestFlagship = mName;
       bestFlagshipTier = tier;
       bestFlagshipOut = rankOut;
       bestFlagshipDate = mDate;
      }
     }
    }
   }

   if (modelCount <= 0) return null;

   decimal? minInCny = minInUsd.HasValue ? (decimal?)SweRoundClean(minInUsd.Value * usdCny, 3) : null;

   return new ProviderSdkEntry {
    id = id,
    name = name,
    npm = npm,
    env = envVar,
    api_url = apiUrl,
    doc_url = docUrl,
    model_count = modelCount,
    reasoning_count = reasoningCount,
    tool_call_count = toolCallCount,
    open_weights_count = openWeightsCount,
    free_count = freeCount,
    min_in_usd_1m = minInUsd,
    min_out_usd_1m = minOutUsd,
    min_in_cny_1m = minInCny,
    flagship_model = bestFlagship
   };
  } catch (Exception) {
   return null;
  }
 }

 static List<ProviderSdkEntry> ParseModelsDevProviders(string modelsDevRaw, decimal usdCny) {
  var list = new List<ProviderSdkEntry>();
  if (string.IsNullOrWhiteSpace(modelsDevRaw)) return list;

  var wanted = new HashSet<string>(sweCuratedProviderOrder, StringComparer.OrdinalIgnoreCase);
  var slices = ExtractTopLevelProviderObjects(modelsDevRaw, wanted);
  if (slices.Count == 0) return list;

  for (int i = 0; i < sweCuratedProviderOrder.Length; i++) {
   string id = sweCuratedProviderOrder[i];
   string slice;
   if (!slices.TryGetValue(id, out slice) || string.IsNullOrWhiteSpace(slice)) continue;
   var entry = ParseSingleProviderSlice(id, slice, usdCny);
   if (entry != null) {
    list.Add(entry);
   }
  }
  return list;
 }

 static void ParseExistingSweCache(
  string existingRaw,
  out List<SweBenchEntry> priorSwe,
  out List<ProviderSdkEntry> priorProviders) {
  priorSwe = new List<SweBenchEntry>();
  priorProviders = new List<ProviderSdkEntry>();
  if (string.IsNullOrWhiteSpace(existingRaw) || !IsLikelyValidJson(existingRaw)) return;

  try {
   var root = Codec().DeserializeObject(existingRaw) as Dictionary<string, object>;
   if (root == null) return;

   object sweObj;
   if (root.TryGetValue("swe_entries", out sweObj)) {
    var sweArr = sweObj as IList;
    if (sweArr != null) {
     for (int i = 0; i < sweArr.Count; i++) {
      var d = sweArr[i] as Dictionary<string, object>;
      if (d == null) continue;
      decimal resPct = 0m;
      if (!d.ContainsKey("resolved_pct") || !SweTryParseDecimal(d["resolved_pct"], out resPct)) continue;
      decimal? costUsd = null, costCny = null, cost100 = null, calls = null;
      decimal tmp;
      if (d.ContainsKey("instance_cost_usd") && SweTryParseDecimal(d["instance_cost_usd"], out tmp)) costUsd = tmp;
      if (d.ContainsKey("instance_cost_cny") && SweTryParseDecimal(d["instance_cost_cny"], out tmp)) costCny = tmp;
      if (d.ContainsKey("cost_100_cny") && SweTryParseDecimal(d["cost_100_cny"], out tmp)) cost100 = tmp;
      if (d.ContainsKey("avg_calls") && SweTryParseDecimal(d["avg_calls"], out tmp)) calls = tmp;

      priorSwe.Add(new SweBenchEntry {
       rank = d.ContainsKey("rank") ? SweParseInt(d["rank"], priorSwe.Count + 1) : priorSwe.Count + 1,
       board = SweCleanText(SweGetDictString(d, "board"), 24),
       name = SweCleanText(SweGetDictString(d, "name"), 64),
       agent = SweCleanText(SweGetDictString(d, "agent"), 40),
       model = SweCleanText(SweGetDictString(d, "model"), 40),
       org = SweCleanText(SweGetDictString(d, "org"), 32),
       resolved_pct = resPct,
       instance_cost_usd = costUsd,
       cost_measured = SweParseBool(d.ContainsKey("cost_measured") ? d["cost_measured"] : null),
       instance_cost_cny = costCny,
       cost_100_cny = cost100,
       avg_calls = calls,
       os_agent = SweParseBool(d.ContainsKey("os_agent") ? d["os_agent"] : null),
       os_model = SweParseBool(d.ContainsKey("os_model") ? d["os_model"] : null),
       date = SweCleanText(SweGetDictString(d, "date"), 16),
       value_tier = SweCleanText(SweGetDictString(d, "value_tier"), 20),
       url = SweSanitizeHttpsUrl(SweGetDictString(d, "url"))
      });
     }
    }
   }

   object provObj;
   if (root.TryGetValue("providers", out provObj)) {
    var provArr = provObj as IList;
    if (provArr != null) {
     for (int i = 0; i < provArr.Count; i++) {
      var d = provArr[i] as Dictionary<string, object>;
      if (d == null) continue;
      string pid = SweCleanText(SweGetDictString(d, "id"), 32);
      if (string.IsNullOrEmpty(pid)) continue;
      decimal? minIn = null, minOut = null, minCny = null;
      decimal tmp;
      if (d.ContainsKey("min_in_usd_1m") && SweTryParseDecimal(d["min_in_usd_1m"], out tmp)) minIn = tmp;
      if (d.ContainsKey("min_out_usd_1m") && SweTryParseDecimal(d["min_out_usd_1m"], out tmp)) minOut = tmp;
      if (d.ContainsKey("min_in_cny_1m") && SweTryParseDecimal(d["min_in_cny_1m"], out tmp)) minCny = tmp;

      priorProviders.Add(new ProviderSdkEntry {
       id = pid,
       name = SweCleanText(SweGetDictString(d, "name"), 36),
       npm = SweCleanText(SweGetDictString(d, "npm"), 44),
       env = SweCleanText(SweGetDictString(d, "env"), 44),
       api_url = SweSanitizeHttpsUrl(SweGetDictString(d, "api_url")),
       doc_url = SweSanitizeHttpsUrl(SweGetDictString(d, "doc_url")),
       model_count = d.ContainsKey("model_count") ? SweParseInt(d["model_count"], 0) : 0,
       reasoning_count = d.ContainsKey("reasoning_count") ? SweParseInt(d["reasoning_count"], 0) : 0,
       tool_call_count = d.ContainsKey("tool_call_count") ? SweParseInt(d["tool_call_count"], 0) : 0,
       open_weights_count = d.ContainsKey("open_weights_count") ? SweParseInt(d["open_weights_count"], 0) : 0,
       free_count = d.ContainsKey("free_count") ? SweParseInt(d["free_count"], 0) : 0,
       min_in_usd_1m = minIn,
       min_out_usd_1m = minOut,
       min_in_cny_1m = minCny,
       flagship_model = SweCleanText(SweGetDictString(d, "flagship_model"), 36)
      });
     }
    }
   }
  } catch (Exception) {
   priorSwe.Clear();
   priorProviders.Clear();
  }
 }

 static SweRadarSummary BuildSweRadarSummary(List<SweBenchEntry> sweEntries, List<ProviderSdkEntry> providers) {
  int measuredCnt = 0;
  int osAgentCnt = 0;
  int osModelCnt = 0;
  decimal bestRes = 0m;
  string bestName = "";
  decimal? minCostCny = null;
  string minCostName = "";

  for (int i = 0; i < sweEntries.Count; i++) {
   var e = sweEntries[i];
   if (e.cost_measured) measuredCnt++;
   if (e.os_agent) osAgentCnt++;
   if (e.os_model) osModelCnt++;
   if (e.resolved_pct > bestRes) {
    bestRes = e.resolved_pct;
    bestName = e.name;
   }
   if (e.instance_cost_cny.HasValue && e.instance_cost_cny.Value > 0m) {
    if (!minCostCny.HasValue || e.instance_cost_cny.Value < minCostCny.Value) {
     minCostCny = e.instance_cost_cny.Value;
     minCostName = e.name;
    }
   }
  }

  int totalModels = 0;
  for (int i = 0; i < providers.Count; i++) {
   totalModels += providers[i].model_count;
  }

  return new SweRadarSummary {
   swe_count = sweEntries.Count,
   measured_cost_count = measuredCnt,
   os_agent_count = osAgentCnt,
   os_model_count = osModelCnt,
   best_resolved_pct = bestRes,
   best_resolved_name = bestName,
   min_cost_cny = minCostCny,
   min_cost_name = minCostName,
   provider_count = providers.Count,
   total_models = totalModels
  };
 }

 internal static string BuildSweAgentRadarJson(
  string sweRaw,
  string modelsDevRaw,
  string modelRadarRaw,
  string existingCacheRaw,
  decimal usdCny) {
  decimal safeFx = (usdCny >= SweRadarMinUsdCny && usdCny <= SweRadarMaxUsdCny)
   ? SweRoundClean(usdCny, 4)
   : SweRadarFallbackUsdCny;

  var modelRates = ParseModelRadarRates(modelRadarRaw);
  List<SweBenchEntry> priorSwe;
  List<ProviderSdkEntry> priorProviders;
  ParseExistingSweCache(existingCacheRaw, out priorSwe, out priorProviders);

  int verifiedTotal = 0;
  int multilingualTotal = 0;
  var liveSwe = ParseSweBenchEntries(sweRaw, safeFx, modelRates, out verifiedTotal, out multilingualTotal);
  var liveProviders = ParseModelsDevProviders(modelsDevRaw, safeFx);

  bool sweOk = liveSwe.Count > 0;
  bool mdOk = liveProviders.Count > 0;

  // Dual-source failure: return null so caller preserves existing valid cache.
  if (!sweOk && !mdOk) {
   return null;
  }

  var finalSwe = sweOk ? liveSwe : priorSwe;
  var finalProviders = mdOk ? liveProviders : priorProviders;

  for (int i = 0; i < finalSwe.Count; i++) {
   finalSwe[i].rank = i + 1;
   if (string.IsNullOrEmpty(finalSwe[i].url)) finalSwe[i].url = SweBenchFallbackUrl;
  }

  var payload = new SweAgentRadarPayload {
   updated_at = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
   usd_cny = safeFx,
   sources = new SweSourcesEnvelope {
    swe_bench = new SweSourceStatus {
     ok = sweOk,
     count = finalSwe.Count,
     verified_total = verifiedTotal,
     multilingual_total = multilingualTotal
    },
    models_dev = new SweSourceStatus {
     ok = mdOk,
     count = finalProviders.Count
    }
   },
   summary = BuildSweRadarSummary(finalSwe, finalProviders),
   swe_entries = finalSwe,
   providers = finalProviders
  };

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  if (utf8NoBom.GetByteCount(serialized) > SweRadarMaxPayloadBytes) {
   for (int i = 0; i < payload.swe_entries.Count; i++) {
    payload.swe_entries[i].name = SweCleanText(payload.swe_entries[i].name, 42);
    payload.swe_entries[i].agent = SweCleanText(payload.swe_entries[i].agent, 28);
    payload.swe_entries[i].model = SweCleanText(payload.swe_entries[i].model, 28);
   }
   for (int i = 0; i < payload.providers.Count; i++) {
    payload.providers[i].flagship_model = SweCleanText(payload.providers[i].flagship_model, 26);
   }
   payload.summary = BuildSweRadarSummary(payload.swe_entries, payload.providers);
   serialized = Codec().Serialize(payload);
  }

  while (utf8NoBom.GetByteCount(serialized) > SweRadarMaxPayloadBytes && payload.swe_entries.Count > 16) {
   int nextCap = Math.Max(16, payload.swe_entries.Count - 4);
   payload.swe_entries.RemoveRange(nextCap, payload.swe_entries.Count - nextCap);
   for (int i = 0; i < payload.swe_entries.Count; i++) payload.swe_entries[i].rank = i + 1;
   payload.sources.swe_bench.count = payload.swe_entries.Count;
   payload.summary = BuildSweRadarSummary(payload.swe_entries, payload.providers);
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > SweRadarMaxPayloadBytes) {
   for (int i = 0; i < payload.providers.Count; i++) {
    if (!string.IsNullOrEmpty(payload.providers[i].doc_url)) {
     payload.providers[i].api_url = "";
    }
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > SweRadarMaxPayloadBytes) {
   return null;
  }

  return serialized;
 }

 static async Task<string> ReadSweBoundedStringAsync(HttpResponseMessage resp, int maxBytes, CancellationToken ct) {
  if (resp == null || resp.Content == null) return null;
  using (var stream = await resp.Content.ReadAsStreamAsync())
  using (var ms = new MemoryStream()) {
   byte[] buffer = new byte[32768];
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

 static HttpClient CreateSweLargeHttpClient(bool useProxy, int timeoutSeconds) {
  var handler = new HttpClientHandler {
   UseProxy = useProxy,
   AllowAutoRedirect = false,
   AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
  };
  return new HttpClient(handler) {
   Timeout = TimeSpan.FromSeconds(timeoutSeconds),
   MaxResponseContentBufferSize = SweRadarMaxResponseBytes
  };
 }

 static async Task<string> FetchSweSourceAsync(string url) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(SweRadarTimeoutSeconds))) {
    bool[] modes = new bool[] { true, false };
    for (int i = 0; i < modes.Length; i++) {
     bool hasFallback = (i < modes.Length - 1);
     try {
      using (var client = CreateSweLargeHttpClient(modes[i], SweRadarTimeoutSeconds))
      using (var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token)) {
       if (hasFallback) {
        attemptCts.CancelAfter(TimeSpan.FromSeconds(SweRadarPrimaryAttemptSeconds));
       }
       using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, ApiAccept, attemptCts.Token)) {
        if (!resp.IsSuccessStatusCode) {
         if (hasFallback) continue;
         return null;
        }
        return await ReadSweBoundedStringAsync(resp, SweRadarMaxResponseBytes, attemptCts.Token);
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

 static string ReadSweOptionalJsonFile(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   string content = ReadTextReadOnlyShared(path);
   return IsLikelyValidJson(content) ? content : null;
  } catch (Exception) {
   return null;
  }
 }

 internal static async Task<string> BuildSweAgentRadarJsonAsync(
  string cacheDir,
  Func<string, Task<string>> customFetcher = null) {
  string existingRaw = null;
  string modelRadarRaw = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = ReadSweOptionalJsonFile(Path.Combine(cacheDir, "live-swe-agents.json"));
   modelRadarRaw = ReadSweOptionalJsonFile(Path.Combine(cacheDir, "live-model-radar.json"));
  }
  decimal usdCny = ReadSweRadarUsdCny(cacheDir);

  Func<string, Task<string>> fetcher = customFetcher ?? FetchSweSourceAsync;
  var sweTask = fetcher(SweBenchLeaderboardsUrl);
  var mdTask = fetcher(ModelsDevApiUrl);

  string sweRaw = null;
  string mdRaw = null;
  try { sweRaw = await sweTask; } catch (Exception) { sweRaw = null; }
  try { mdRaw = await mdTask; } catch (Exception) { mdRaw = null; }

  return await Task.Run(() => BuildSweAgentRadarJson(sweRaw, mdRaw, modelRadarRaw, existingRaw, usdCny));
 }

 internal static void SaveSweAgentRadarCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid SWE agent radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > SweRadarMaxPayloadBytes) {
   throw new InvalidDataException("SWE agent radar cache exceeds 28 KB limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  Directory.CreateDirectory(cacheDir);
  string livePath = Path.Combine(cacheDir, "live-swe-agents.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncSweAgentRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-swe-agents.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, SweAgentRadarTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["swe-agents.jsonState"] = "ok";
    data["swe-agents.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm");
   }
   return;
  }

  try {
   string payload = await BuildSweAgentRadarJsonAsync(cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > SweRadarMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["swe-agents.jsonState"] = "error"; }
    }
    return;
   }
   SaveLiveCache("swe-agents.json", payload);
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["swe-agents.jsonState"] = "error"; }
   }
  }
 }
}
