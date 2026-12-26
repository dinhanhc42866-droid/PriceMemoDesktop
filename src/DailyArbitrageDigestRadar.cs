using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

partial class PriceMemoLive {
 // ============================================================================
 // Daily Arbitrage Digest Radar (Pure Local-Disk Cross-Engine Aggregator)
 // ============================================================================

 internal static readonly TimeSpan DailyDigestRadarTtl = TimeSpan.FromMinutes(30);

 const int DailyDigestMaxBytes = 24576;
 const int DailyDigestTopArbitrageCount = 12;
 const int DailyDigestMaxAlerts = 8;
 const decimal DailyDigestMinUsdCny = 6.0m;
 const decimal DailyDigestMaxUsdCny = 8.5m;
 const decimal DailyDigestFallbackUsdCny = 7.25m;
 const decimal DailyDigestMinSavePct = 5.0m;
 const decimal DailyDigestMaxSavePct = 92.0m;
 const decimal DailyDigestMinBestCny = 1.0m;

 static readonly Regex digestUsdPriceRegex = new Regex(
  @"\$\s*([0-9]+(?:,[0-9]{3})*(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex digestUsdCodePriceRegex = new Regex(
  @"(?i)\bUSD\s*([0-9]+(?:,[0-9]{3})*(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex digestCnyPriceRegex = new Regex(
  @"[¥￥]\s*([0-9]+(?:,[0-9]{3})*(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex digestParenRegex = new Regex(
  @"\s*[\(（][^\)）]*[\)）]\s*",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex digestSpaceRegex = new Regex(
  @"[\s_\-/]+",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex digestSlugSafeRegex = new Regex(
  @"^[a-zA-Z0-9_-]{1,80}$",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex digestRegionPrefixRegex = new Regex(
  @"^([^\s0-9¥￥$€£₱₺R]+(?:\s+App\s+Store|\s+官网|\s+Web)?)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 readonly object dailyDigestSync = new object();

 public sealed class DailyDigestArbitrageDeal {
  public string name { get; set; }
  public string brand { get; set; }
  public string category { get; set; }
  public decimal official_cny { get; set; }
  public decimal best_cny { get; set; }
  public decimal save_cny { get; set; }
  public decimal save_pct { get; set; }
  public string best_channel { get; set; }
  public string best_shop { get; set; }
  public int target_page { get; set; }
  public string url { get; set; }
 }

 public sealed class DailyDigestStatusAlertItem {
  public string name { get; set; }
  public string level { get; set; }
  public string label_cn { get; set; }
  public string incident_title { get; set; }
  public string url { get; set; }
 }

 public sealed class DailyDigestStatusAlerts {
  public int total_providers { get; set; }
  public int ok_count { get; set; }
  public int degraded_count { get; set; }
  public int incident_count { get; set; }
  public List<DailyDigestStatusAlertItem> alerts { get; set; }
 }

 public sealed class DailyDigestBestPick {
  public string domain { get; set; }
  public string title { get; set; }
  public string value_label { get; set; }
  public string sub_label { get; set; }
  public int target_page { get; set; }
  public string target_subtab { get; set; }
  public string url { get; set; }
 }

 public sealed class DailyDigestCacheSummary {
  public int json_file_count { get; set; }
  public int fresh_24h_count { get; set; }
  public int total_cache_kb { get; set; }
  public string generated_at { get; set; }
 }

 public sealed class DailyDigestPayload {
  public string updated_at { get; set; }
  public decimal usd_cny { get; set; }
  public List<DailyDigestArbitrageDeal> arbitrage_top12 { get; set; }
  public DailyDigestStatusAlerts status_alerts { get; set; }
  public List<DailyDigestBestPick> best_picks { get; set; }
  public DailyDigestCacheSummary cache_summary { get; set; }
 }

 sealed class DigestOfficialBenchmark {
  public string Key;
  public string DisplayName;
  public string Brand;
  public string Category;
  public decimal OfficialCny;
  public bool IsStrictOfficialPrice;
  public string Url;
 }

 sealed class DigestDealCandidate {
  public string Key;
  public DailyDigestArbitrageDeal Deal;
  public int ChannelPriority;
 }

 static string DigestReadSharedText(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
   using (var sr = new StreamReader(fs, Encoding.UTF8, true)) {
    return sr.ReadToEnd();
   }
  } catch (Exception) {
   return null;
  }
 }

 static Dictionary<string, object> DigestReadJsonObject(string cacheDir, string fileName) {
  if (string.IsNullOrEmpty(cacheDir) || string.IsNullOrEmpty(fileName)) return null;
  string raw = DigestReadSharedText(Path.Combine(cacheDir, fileName));
  if (string.IsNullOrWhiteSpace(raw)) return null;
  string trimmed = StripBomAndTrim(raw);
  if (trimmed.Length < 2 || trimmed[0] != '{') return null;
  try {
   return Codec().DeserializeObject(trimmed) as Dictionary<string, object>;
  } catch (Exception) {
   return null;
  }
 }

 static string DigestDictString(Dictionary<string, object> dict, string key) {
  object val;
  if (dict == null || !dict.TryGetValue(key, out val) || val == null) return "";
  return Convert.ToString(val, CultureInfo.InvariantCulture) ?? "";
 }

 static bool DigestTryDecimal(object raw, out decimal val) {
  val = 0m;
  if (raw == null) return false;
  if (raw is decimal) { val = (decimal)raw; return true; }
  if (raw is int) { val = (int)raw; return true; }
  if (raw is long) { val = (long)raw; return true; }
  if (raw is double) {
   double d = (double)raw;
   if (double.IsNaN(d) || double.IsInfinity(d)) return false;
   if (d < -79228162514264337593543950335.0 || d > 79228162514264337593543950335.0) return false;
   val = Convert.ToDecimal(d);
   return true;
  }
  string s = Convert.ToString(raw, CultureInfo.InvariantCulture);
  if (string.IsNullOrWhiteSpace(s)) return false;
  s = s.Trim().Replace(",", "");
  if (decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out val)) return true;
  double pd;
  if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out pd) && !double.IsNaN(pd) && !double.IsInfinity(pd)) {
   try { val = Convert.ToDecimal(pd); return true; } catch (OverflowException) { return false; }
  }
  return false;
 }

 static bool DigestDictDecimal(Dictionary<string, object> dict, string key, out decimal val) {
  val = 0m;
  object raw;
  if (dict == null || !dict.TryGetValue(key, out raw) || raw == null) return false;
  return DigestTryDecimal(raw, out val);
 }

 static int DigestDictInt(Dictionary<string, object> dict, string key) {
  decimal d;
  if (!DigestDictDecimal(dict, key, out d)) return 0;
  if (d > int.MaxValue) return int.MaxValue;
  if (d < int.MinValue) return int.MinValue;
  return (int)Math.Round(d, 0, MidpointRounding.AwayFromZero);
 }

 static bool DigestDictBool(Dictionary<string, object> dict, string key) {
  object raw;
  if (dict == null || !dict.TryGetValue(key, out raw) || raw == null) return false;
  if (raw is bool) return (bool)raw;
  string s = Convert.ToString(raw, CultureInfo.InvariantCulture);
  return string.Equals(s, "true", StringComparison.OrdinalIgnoreCase) || string.Equals(s, "1", StringComparison.Ordinal);
 }

 static decimal DigestRound(decimal value, int decimals) {
  decimal rounded = Math.Round(value, decimals, MidpointRounding.AwayFromZero);
  if (rounded == 0m) return 0m;
  string fmt = decimals <= 1 ? "0.#" : (decimals == 2 ? "0.##" : "0.####");
  decimal clean;
  if (decimal.TryParse(rounded.ToString(fmt, CultureInfo.InvariantCulture), NumberStyles.Number, CultureInfo.InvariantCulture, out clean)) {
   return clean;
  }
  return rounded;
 }

 static bool DigestIsValidUsdCny(decimal rate) {
  return rate >= DailyDigestMinUsdCny && rate <= DailyDigestMaxUsdCny;
 }

 static decimal DigestResolveUsdCny(string cacheDir) {
  // 1. live-fx-payment.json -> currencies[code == "USD"].cny_per_unit
  var fxRoot = DigestReadJsonObject(cacheDir, "live-fx-payment.json");
  if (fxRoot != null) {
   object curObj;
   if (fxRoot.TryGetValue("currencies", out curObj)) {
    var curList = curObj as IList;
    if (curList != null) {
     for (int i = 0; i < curList.Count; i++) {
      var cur = curList[i] as Dictionary<string, object>;
      if (cur == null) continue;
      if (string.Equals(DigestDictString(cur, "code").Trim(), "USD", StringComparison.OrdinalIgnoreCase)) {
       decimal rate;
       if (DigestDictDecimal(cur, "cny_per_unit", out rate) && DigestIsValidUsdCny(rate)) {
        return DigestRound(rate, 4);
       }
      }
     }
    }
   }
  }

  // 2. live-sms-prices.json -> usd_cny
  var smsRoot = DigestReadJsonObject(cacheDir, "live-sms-prices.json");
  if (smsRoot != null) {
   decimal rate;
   if (DigestDictDecimal(smsRoot, "usd_cny", out rate) && DigestIsValidUsdCny(rate)) {
    return DigestRound(rate, 4);
   }
  }

  // 3. live-model-radar.json -> usd_cny
  var mrRoot = DigestReadJsonObject(cacheDir, "live-model-radar.json");
  if (mrRoot != null) {
   decimal rate;
   if (DigestDictDecimal(mrRoot, "usd_cny", out rate) && DigestIsValidUsdCny(rate)) {
    return DigestRound(rate, 4);
   }
  }

  return DailyDigestFallbackUsdCny;
 }

 static bool DigestTryParseRegexDecimal(Regex rx, string text, out decimal val) {
  val = 0m;
  if (string.IsNullOrWhiteSpace(text)) return false;
  try {
   var m = rx.Match(text);
   if (!m.Success || m.Groups.Count < 2) return false;
   return DigestTryDecimal(m.Groups[1].Value, out val);
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static string DigestCanonicalKey(string rawName, out string displayName, out string brand, out string category) {
  displayName = "";
  brand = "其他";
  category = "AI 订阅";
  if (string.IsNullOrWhiteSpace(rawName)) return "";

  string original = SanitizeSingleLineText(rawName, 80);
  string lower = original.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
  string noParen;
  try {
   noParen = digestParenRegex.Replace(lower, " ");
  } catch (RegexMatchTimeoutException) {
   noParen = lower;
  }
  string norm;
  try {
   norm = digestSpaceRegex.Replace(noParen, " ").Trim();
  } catch (RegexMatchTimeoutException) {
   norm = noParen.Trim();
  }
  string compact = norm.Replace(" ", "");

  if (compact == "chatgptplus" || compact == "gptplus") {
   displayName = "ChatGPT Plus"; brand = "OpenAI"; category = "AI 订阅"; return "chatgpt plus";
  }
  if (compact == "chatgptgo" || compact == "gptgo") {
   displayName = "ChatGPT Go"; brand = "OpenAI"; category = "AI 订阅"; return "chatgpt go";
  }
  if (compact == "chatgptpro100" || compact == "gptpro100" || compact == "chatgptpro5x" || compact == "gptpro5x") {
   displayName = "ChatGPT Pro 100"; brand = "OpenAI"; category = "AI 订阅"; return "chatgpt pro 100";
  }
  if (compact == "chatgptpro200" || compact == "gptpro200" || compact == "chatgptpro20x" || compact == "gptpro20x") {
   displayName = "ChatGPT Pro 200"; brand = "OpenAI"; category = "AI 订阅"; return "chatgpt pro 200";
  }
  if (compact == "chatgptpro500" || compact == "gptpro500") {
   displayName = "ChatGPT Pro 500"; brand = "OpenAI"; category = "AI 订阅"; return "chatgpt pro 500";
  }
  if (compact == "claudepro") {
   displayName = "Claude Pro"; brand = "Anthropic"; category = "AI 订阅"; return "claude pro";
  }
  if (compact == "claudemax5x" || compact == "claudemax100") {
   displayName = "Claude Max 5x"; brand = "Anthropic"; category = "AI 编程"; return "claude max 5x";
  }
  if (compact == "claudemax20x" || compact == "claudemaxultra" || compact == "claudemax200") {
   displayName = "Claude Max 20x"; brand = "Anthropic"; category = "AI 编程"; return "claude max 20x";
  }
  if (compact == "googleaipro" || compact == "geminipro") {
   displayName = "Gemini Pro"; brand = "Google"; category = "AI 订阅"; return "gemini pro";
  }
  if (compact == "geminiplus") {
   displayName = "Gemini Plus"; brand = "Google"; category = "AI 订阅"; return "gemini plus";
  }
  if (compact == "geminiultra5x") {
   displayName = "Gemini Ultra 5x"; brand = "Google"; category = "AI 订阅"; return "gemini ultra 5x";
  }
  if (compact == "geminiultra20x") {
   displayName = "Gemini Ultra 20x"; brand = "Google"; category = "AI 订阅"; return "gemini ultra 20x";
  }
  if (compact == "supergrok" || compact == "grokpremium") {
   displayName = "SuperGrok"; brand = "xAI"; category = "AI 订阅"; return "supergrok";
  }
  if (compact == "supergrokheavy" || compact == "grokheavy") {
   displayName = "SuperGrok Heavy"; brand = "xAI"; category = "AI 订阅"; return "supergrok heavy";
  }
  if (compact == "supergroklite" || compact == "groklite") {
   displayName = "SuperGrok Lite"; brand = "xAI"; category = "AI 订阅"; return "supergrok lite";
  }
  if (compact == "groksuper") {
   displayName = "Grok Super"; brand = "xAI"; category = "AI 订阅"; return "grok super";
  }
  if (compact == "grokplus") {
   displayName = "Grok Plus"; brand = "xAI"; category = "AI 订阅"; return "grok plus";
  }
  if (compact == "grokultra") {
   displayName = "Grok Ultra"; brand = "xAI"; category = "AI 订阅"; return "grok ultra";
  }
  if (compact == "cursorpro") {
   displayName = "Cursor Pro"; brand = "Anysphere"; category = "AI 编程"; return "cursor pro";
  }
  if (compact == "cursorultra") {
   displayName = "Cursor Ultra"; brand = "Anysphere"; category = "AI 编程"; return "cursor ultra";
  }
  if (compact == "windsurfpro") {
   displayName = "Windsurf Pro"; brand = "Codeium"; category = "AI 编程"; return "windsurf pro";
  }
  if (compact == "githubcopilotpro") {
   displayName = "GitHub Copilot Pro"; brand = "GitHub"; category = "AI 编程"; return "github copilot pro";
  }
  if (compact == "githubcopilotpro+") {
   displayName = "GitHub Copilot Pro+"; brand = "GitHub"; category = "AI 编程"; return "github copilot pro+";
  }
  if (compact == "xpremium") {
   displayName = "X Premium"; brand = "X"; category = "社媒订阅"; return "x premium";
  }

  displayName = original;
  if (compact.Contains("gpt") || compact.Contains("openai")) brand = "OpenAI";
  else if (compact.Contains("claude")) brand = "Anthropic";
  else if (compact.Contains("gemini") || compact.Contains("google")) brand = "Google";
  else if (compact.Contains("grok")) brand = "xAI";
  else if (compact.Contains("cursor")) { brand = "Anysphere"; category = "AI 编程"; }
  else if (compact.Contains("copilot")) { brand = "GitHub"; category = "AI 编程"; }
  else if (compact.Contains("windsurf")) { brand = "Codeium"; category = "AI 编程"; }
  else if (compact.Contains("deepseek")) brand = "DeepSeek";
  return norm;
 }

 static void DigestUpsertBenchmark(
  Dictionary<string, DigestOfficialBenchmark> map,
  string rawName,
  string explicitBrand,
  string explicitCategory,
  decimal officialCny,
  bool isStrictOfficialPrice,
  string url) {
  if (officialCny < 5m) return;
  string disp, brand, cat;
  string key = DigestCanonicalKey(rawName, out disp, out brand, out cat);
  if (string.IsNullOrEmpty(key)) return;
  if (!string.IsNullOrWhiteSpace(explicitBrand) && brand == "其他") brand = SanitizeSingleLineText(explicitBrand, 28);
  if (!string.IsNullOrWhiteSpace(explicitCategory) && cat == "AI 订阅") cat = SanitizeSingleLineText(explicitCategory, 24);
  string safeUrl = SanitizeSafeHttpsUrl(url);

  DigestOfficialBenchmark existing;
  if (!map.TryGetValue(key, out existing)) {
   map[key] = new DigestOfficialBenchmark {
    Key = key,
    DisplayName = disp,
    Brand = brand,
    Category = cat,
    OfficialCny = RoundCny(officialCny),
    IsStrictOfficialPrice = isStrictOfficialPrice,
    Url = safeUrl
   };
   return;
  }
  if (isStrictOfficialPrice && !existing.IsStrictOfficialPrice) {
   existing.OfficialCny = RoundCny(officialCny);
   existing.IsStrictOfficialPrice = true;
  }
  if (string.IsNullOrEmpty(existing.Url) && !string.IsNullOrEmpty(safeUrl)) {
   existing.Url = safeUrl;
  }
 }

 static void DigestAddCandidate(
  Dictionary<string, DigestDealCandidate> bestByKey,
  DigestOfficialBenchmark bench,
  decimal bestCny,
  string channel,
  string shop,
  int targetPage,
  int channelPriority,
  string url) {
  if (bench == null || bestCny < DailyDigestMinBestCny || bench.OfficialCny <= bestCny) return;
  decimal saveCny = RoundCny(bench.OfficialCny - bestCny);
  if (saveCny <= 0m) return;
  decimal savePct = DigestRound((saveCny * 100m) / bench.OfficialCny, 1);
  if (savePct < DailyDigestMinSavePct || savePct > DailyDigestMaxSavePct) return;

  string safeUrl = SanitizeSafeHttpsUrl(url);
  if (string.IsNullOrEmpty(safeUrl)) safeUrl = bench.Url ?? "";

  var deal = new DailyDigestArbitrageDeal {
   name = SanitizeSingleLineText(bench.DisplayName, 44),
   brand = SanitizeSingleLineText(bench.Brand, 24),
   category = SanitizeSingleLineText(bench.Category, 20),
   official_cny = RoundCny(bench.OfficialCny),
   best_cny = RoundCny(bestCny),
   save_cny = saveCny,
   save_pct = savePct,
   best_channel = SanitizeSingleLineText(channel, 36),
   best_shop = SanitizeSingleLineText(shop, 40),
   target_page = targetPage,
   url = safeUrl
  };

  DigestDealCandidate prev;
  if (!bestByKey.TryGetValue(bench.Key, out prev)) {
   bestByKey[bench.Key] = new DigestDealCandidate {
    Key = bench.Key,
    Deal = deal,
    ChannelPriority = channelPriority
   };
   return;
  }

  bool replace = false;
  if (deal.save_cny > prev.Deal.save_cny) {
   replace = true;
  } else if (deal.save_cny == prev.Deal.save_cny) {
   if (channelPriority > prev.ChannelPriority) replace = true;
   else if (channelPriority == prev.ChannelPriority && deal.save_pct > prev.Deal.save_pct) replace = true;
  }
  if (replace) {
   bestByKey[bench.Key] = new DigestDealCandidate {
    Key = bench.Key,
    Deal = deal,
    ChannelPriority = channelPriority
   };
  }
 }

 static string DigestExtractRegionShortLabel(string rawRegion) {
  string clean = SanitizeSingleLineText(rawRegion, 60);
  if (string.IsNullOrEmpty(clean)) return "全球低价区";
  try {
   var m = digestRegionPrefixRegex.Match(clean);
   if (m.Success && !string.IsNullOrWhiteSpace(m.Groups[1].Value)) {
    return SanitizeSingleLineText(m.Groups[1].Value, 32);
   }
  } catch (RegexMatchTimeoutException) { }
  return SanitizeSingleLineText(clean, 32);
 }

 static List<DailyDigestArbitrageDeal> DigestBuildArbitrageTop12(string cacheDir, decimal usdCny) {
  var benchmarks = new Dictionary<string, DigestOfficialBenchmark>(StringComparer.Ordinal);
  var bestByKey = new Dictionary<string, DigestDealCandidate>(StringComparer.Ordinal);

  var officialRoot = DigestReadJsonObject(cacheDir, "live-official-price.json");
  var codingRoot = DigestReadJsonObject(cacheDir, "live-coding-plans.json");
  var productsRoot = DigestReadJsonObject(cacheDir, "live-products.json") ?? DigestReadJsonObject(cacheDir, "local.json");
  var trendsRoot = DigestReadJsonObject(cacheDir, "live-market-trends.json");

  // Phase 1: Collect official benchmark prices from official-price, coding-plans, and products.
  if (officialRoot != null) {
   object itemsObj;
   if (officialRoot.TryGetValue("items", out itemsObj)) {
    var items = itemsObj as IList;
    if (items != null) {
     for (int i = 0; i < items.Count; i++) {
      var it = items[i] as Dictionary<string, object>;
      if (it == null) continue;
      string plan = DigestDictString(it, "plan");
      string usPrice = DigestDictString(it, "us_price");
      string url = DigestDictString(it, "url");
      decimal officialCny = 0m;
      bool strictOfficial = false;
      decimal usUsd, usCny;
      if (DigestTryParseRegexDecimal(digestUsdPriceRegex, usPrice, out usUsd) && usUsd > 0m) {
       officialCny = RoundCny(usUsd * usdCny);
       strictOfficial = true;
      } else if (DigestTryParseRegexDecimal(digestCnyPriceRegex, usPrice, out usCny) && usCny > 0m) {
       officialCny = RoundCny(usCny);
       strictOfficial = true;
      } else {
       decimal cheapCny;
       string cheapReg = DigestDictString(it, "cheapest_region");
       decimal regUsd;
       if (DigestTryParseRegexDecimal(digestUsdCodePriceRegex, cheapReg, out regUsd) && regUsd > 0m) {
        officialCny = RoundCny(regUsd * usdCny);
       } else if (DigestDictDecimal(it, "cheapest_cny", out cheapCny) && cheapCny > 0m) {
        officialCny = RoundCny(cheapCny);
       }
      }
      if (officialCny > 0m) {
       DigestUpsertBenchmark(benchmarks, plan, "", "", officialCny, strictOfficial, url);
      }
     }
    }
   }
  }

  if (codingRoot != null) {
   object plansObj;
   if (codingRoot.TryGetValue("plans", out plansObj)) {
    var plans = plansObj as IList;
    if (plans != null) {
     for (int i = 0; i < plans.Count; i++) {
      var p = plans[i] as Dictionary<string, object>;
      if (p == null) continue;
      string tool = DigestDictString(p, "tool");
      string tier = DigestDictString(p, "tier");
      string vendor = DigestDictString(p, "vendor");
      string url = DigestDictString(p, "url");
      decimal offCny;
      decimal offUsd;
      if (DigestDictDecimal(p, "official_usd_mo", out offUsd) && offUsd > 0m) {
       offCny = RoundCny(offUsd * usdCny);
      } else if (!DigestDictDecimal(p, "official_cny_mo", out offCny) || offCny <= 0m) {
       continue;
      }
      string planId = DigestDictString(p, "id").Trim().ToLowerInvariant();
      string comboName = planId == "chatgpt-pro-codex" ? "ChatGPT Pro 200" : (tool + " " + tier).Trim();
      DigestUpsertBenchmark(benchmarks, comboName, vendor, "AI 编程", offCny, true, url);
     }
    }
   }
  }

  if (productsRoot != null) {
   object itemsObj;
   if (productsRoot.TryGetValue("items", out itemsObj)) {
    var items = itemsObj as IList;
    if (items != null) {
     for (int i = 0; i < items.Count; i++) {
      var it = items[i] as Dictionary<string, object>;
      if (it == null) continue;
      object offRefObj;
      if (!it.TryGetValue("official_reference", out offRefObj)) continue;
      var offRef = offRefObj as Dictionary<string, object>;
      if (offRef == null) continue;
      decimal refPrice;
      if (!DigestDictDecimal(offRef, "price", out refPrice) || refPrice <= 0m) continue;
      string refCur = DigestDictString(offRef, "currency").Trim().ToUpperInvariant();
      string period = DigestDictString(offRef, "billing_period").Trim().ToLowerInvariant();
      if (!string.IsNullOrEmpty(period) && period != "month" && period != "monthly") continue;
      decimal offCny = refCur == "USD" ? RoundCny(refPrice * usdCny) : (refCur == "CNY" ? RoundCny(refPrice) : 0m);
      if (offCny <= 0m) continue;
      string name = DigestDictString(it, "display_name");
      string brand = DigestDictString(it, "brand");
      string refUrl = DigestDictString(offRef, "url");
      DigestUpsertBenchmark(benchmarks, name, brand, "", offCny, true, refUrl);
     }
    }
   }
  }

  // Phase 2A: Strict 11-site warranted floors from live-market-trends.json (target_page = 12)
  if (trendsRoot != null) {
   object itemsObj;
   if (trendsRoot.TryGetValue("items", out itemsObj)) {
    var items = itemsObj as IList;
    if (items != null) {
     for (int i = 0; i < items.Count; i++) {
      var it = items[i] as Dictionary<string, object>;
      if (it == null) continue;
      decimal minCny;
      if (!DigestDictDecimal(it, "min_cny", out minCny) || minCny < DailyDigestMinBestCny) continue;
      int offerCount = DigestDictInt(it, "offer_count");
      if (offerCount <= 0) continue;

      string d1, b1, c1;
      string key = DigestCanonicalKey(DigestDictString(it, "key"), out d1, out b1, out c1);
      DigestOfficialBenchmark bench;
      if (!benchmarks.TryGetValue(key, out bench)) {
       key = DigestCanonicalKey(DigestDictString(it, "name"), out d1, out b1, out c1);
       if (!benchmarks.TryGetValue(key, out bench)) continue;
      }
      string bestSite = SanitizeSingleLineText(DigestDictString(it, "best_site"), 20);
      string bestShop = SanitizeSingleLineText(DigestDictString(it, "best_shop"), 40);
      string bestUrl = DigestDictString(it, "best_url");
      string chan = string.IsNullOrEmpty(bestSite) ? "11站严选卡网" : ("11站严选 · " + bestSite);
      DigestAddCandidate(bestByKey, bench, minCny, chan, bestShop, 12, 3, bestUrl);
     }
    }
   }
  }

  // Phase 2B: Coding plans cross-channel floor from live-coding-plans.json (target_page = 2)
  if (codingRoot != null) {
   object plansObj;
   if (codingRoot.TryGetValue("plans", out plansObj)) {
    var plans = plansObj as IList;
    if (plans != null) {
     for (int i = 0; i < plans.Count; i++) {
      var p = plans[i] as Dictionary<string, object>;
      if (p == null) continue;
      decimal bestCny;
      if (!DigestDictDecimal(p, "market_best_cny", out bestCny) || bestCny < DailyDigestMinBestCny) continue;
      string planId = DigestDictString(p, "id").Trim().ToLowerInvariant();
      string comboName = planId == "chatgpt-pro-codex" ? "ChatGPT Pro 200" : (DigestDictString(p, "tool") + " " + DigestDictString(p, "tier")).Trim();
      string d1, b1, c1;
      string key = DigestCanonicalKey(comboName, out d1, out b1, out c1);
      DigestOfficialBenchmark bench;
      if (!benchmarks.TryGetValue(key, out bench)) continue;

      string src = SanitizeSingleLineText(DigestDictString(p, "market_best_source"), 44);
      string chan = "AI编程雷达";
      string shop = src;
      int dotIdx = src.IndexOf('·');
      if (dotIdx > 0) {
       string sitePart = src.Substring(0, dotIdx).Trim();
       string shopPart = src.Substring(dotIdx + 1).Trim();
       if (!string.IsNullOrEmpty(sitePart)) chan = "AI编程雷达 · " + sitePart;
       shop = shopPart;
      }
      DigestAddCandidate(bestByKey, bench, bestCny, chan, shop, 2, 2, DigestDictString(p, "url"));
     }
    }
   }
  }

  // Phase 2C: Trusted in-stock product floors from live-products.json / local.json (target_page = 0)
  if (productsRoot != null) {
   object itemsObj;
   if (productsRoot.TryGetValue("items", out itemsObj)) {
    var items = itemsObj as IList;
    if (items != null) {
     for (int i = 0; i < items.Count; i++) {
      var it = items[i] as Dictionary<string, object>;
      if (it == null) continue;
      int inStock = DigestDictInt(it, "in_stock_count");
      int trusted = DigestDictInt(it, "trusted_offer_count");
      if (inStock <= 0 || trusted <= 0) continue;
      string cur = DigestDictString(it, "price_currency").Trim().ToUpperInvariant();
      if (!string.IsNullOrEmpty(cur) && cur != "CNY") continue;

      decimal lowCny;
      if (!DigestDictDecimal(it, "lowest_price", out lowCny) || lowCny < DailyDigestMinBestCny) continue;
      decimal medCny;
      if (DigestDictDecimal(it, "median_price", out medCny) && medCny > 0m && lowCny < medCny * 0.20m) {
       continue;
      }

      string d1, b1, c1;
      string key = DigestCanonicalKey(DigestDictString(it, "display_name"), out d1, out b1, out c1);
      DigestOfficialBenchmark bench;
      if (!benchmarks.TryGetValue(key, out bench)) continue;

      string slug = DigestDictString(it, "slug").Trim();
      string prodUrl = "";
      try {
       if (!string.IsNullOrEmpty(slug) && digestSlugSafeRegex.IsMatch(slug)) {
        prodUrl = "https://ai.pricememo.cn/products/" + slug;
       }
      } catch (RegexMatchTimeoutException) { }
      int srcCnt = DigestDictInt(it, "source_count");
      string shop = srcCnt > 0
       ? string.Format(CultureInfo.InvariantCulture, "在售 {0} 条 · {1} 源", inStock, srcCnt)
       : string.Format(CultureInfo.InvariantCulture, "在售 {0} 条", inStock);
      DigestAddCandidate(bestByKey, bench, lowCny, "综合比价 · 平台现货", shop, 0, 2, prodUrl);
     }
    }
   }
  }

  // Phase 2D: Global regional official price arbitrage from live-official-price.json (target_page = 1)
  if (officialRoot != null) {
   object itemsObj;
   if (officialRoot.TryGetValue("items", out itemsObj)) {
    var items = itemsObj as IList;
    if (items != null) {
     for (int i = 0; i < items.Count; i++) {
      var it = items[i] as Dictionary<string, object>;
      if (it == null) continue;
      decimal cheapCny;
      if (!DigestDictDecimal(it, "cheapest_cny", out cheapCny) || cheapCny < DailyDigestMinBestCny) continue;
      string d1, b1, c1;
      string key = DigestCanonicalKey(DigestDictString(it, "plan"), out d1, out b1, out c1);
      DigestOfficialBenchmark bench;
      if (!benchmarks.TryGetValue(key, out bench) || !bench.IsStrictOfficialPrice) continue;

      string regShort = DigestExtractRegionShortLabel(DigestDictString(it, "cheapest_region"));
      DigestAddCandidate(bestByKey, bench, cheapCny, "全球官方低价区", regShort, 1, 1, DigestDictString(it, "url"));
     }
    }
   }
  }

  var ranked = new List<DailyDigestArbitrageDeal>(bestByKey.Count);
  foreach (var cand in bestByKey.Values) {
   ranked.Add(cand.Deal);
  }
  ranked.Sort((a, b) => {
   int cmp = b.save_pct.CompareTo(a.save_pct);
   if (cmp != 0) return cmp;
   cmp = b.save_cny.CompareTo(a.save_cny);
   if (cmp != 0) return cmp;
   return string.CompareOrdinal(a.name, b.name);
  });

  if (ranked.Count > DailyDigestTopArbitrageCount) {
   ranked.RemoveRange(DailyDigestTopArbitrageCount, ranked.Count - DailyDigestTopArbitrageCount);
  }
  return ranked;
 }

 static DailyDigestStatusAlerts DigestBuildStatusAlerts(string cacheDir) {
  var result = new DailyDigestStatusAlerts {
   total_providers = 0,
   ok_count = 0,
   degraded_count = 0,
   incident_count = 0,
   alerts = new List<DailyDigestStatusAlertItem>()
  };
  var root = DigestReadJsonObject(cacheDir, "live-api-status.json");
  if (root == null) return result;

  object overallObj;
  if (root.TryGetValue("overall", out overallObj)) {
   var overall = overallObj as Dictionary<string, object>;
   if (overall != null) {
    result.total_providers = DigestDictInt(overall, "total");
    result.ok_count = DigestDictInt(overall, "ok_count");
    result.degraded_count = DigestDictInt(overall, "degraded_count");
    result.incident_count = DigestDictInt(overall, "incident_count");
   }
  }

  object provObj;
  if (root.TryGetValue("providers", out provObj)) {
   var provList = provObj as IList;
   if (provList != null) {
    int calcTotal = 0, calcOk = 0, calcDeg = 0, calcInc = 0;
    for (int i = 0; i < provList.Count; i++) {
     var p = provList[i] as Dictionary<string, object>;
     if (p == null) continue;
     calcTotal++;
     string pName = SanitizeSingleLineText(DigestDictString(p, "name"), 36);
     string level = SanitizeSingleLineText(DigestDictString(p, "level"), 16).ToLowerInvariant();
     string labelCn = SanitizeSingleLineText(DigestDictString(p, "label_cn"), 20);
     string desc = SanitizeSingleLineText(DigestDictString(p, "description"), 90);
     string pUrl = SanitizeSafeHttpsUrl(DigestDictString(p, "url"));

     if (string.Equals(level, "ok", StringComparison.OrdinalIgnoreCase)) calcOk++;
     else calcDeg++;

     string incTitle = "";
     string incUrl = "";
     int pIncCount = 0;
     object incObj;
     if (p.TryGetValue("incidents", out incObj)) {
      var incList = incObj as IList;
      if (incList != null) {
       pIncCount = incList.Count;
       calcInc += pIncCount;
       if (incList.Count > 0) {
        var inc0 = incList[0] as Dictionary<string, object>;
        if (inc0 != null) {
         incTitle = SanitizeSingleLineText(DigestDictString(inc0, "title"), 100);
         incUrl = SanitizeSafeHttpsUrl(DigestDictString(inc0, "url"));
        }
       }
      }
     }

     if (!string.Equals(level, "ok", StringComparison.OrdinalIgnoreCase) || pIncCount > 0) {
      if (result.alerts.Count < DailyDigestMaxAlerts) {
       result.alerts.Add(new DailyDigestStatusAlertItem {
        name = pName,
        level = string.IsNullOrEmpty(level) ? "warn" : level,
        label_cn = string.IsNullOrEmpty(labelCn) ? "服务波动" : labelCn,
        incident_title = string.IsNullOrEmpty(incTitle) ? desc : incTitle,
        url = string.IsNullOrEmpty(incUrl) ? pUrl : incUrl
       });
      }
     }
    }
    if (result.total_providers <= 0) {
     result.total_providers = calcTotal;
     result.ok_count = calcOk;
     result.degraded_count = calcDeg;
     result.incident_count = calcInc;
    }
   }
  }
  return result;
 }

 static DailyDigestBestPick DigestBuildGpuPick(string cacheDir) {
  var root = DigestReadJsonObject(cacheDir, "live-gpu-prices.json");
  if (root == null) return null;
  object offersObj;
  if (!root.TryGetValue("offers", out offersObj)) return null;
  var offers = offersObj as IList;
  if (offers == null || offers.Count == 0) return null;

  Dictionary<string, object> best24 = null;
  decimal best24Price = decimal.MaxValue;
  Dictionary<string, object> best80 = null;
  decimal best80Price = decimal.MaxValue;

  for (int i = 0; i < offers.Count; i++) {
   var o = offers[i] as Dictionary<string, object>;
   if (o == null) continue;
   int vram = DigestDictInt(o, "vram_gb");
   decimal cnyHr;
   if (!DigestDictDecimal(o, "cny_hr", out cnyHr) || cnyHr <= 0m) continue;
   if (vram == 24 && cnyHr < best24Price) {
    best24Price = cnyHr;
    best24 = o;
   }
   if (vram == 80 && cnyHr < best80Price) {
    best80Price = cnyHr;
    best80 = o;
   }
  }
  if (best24 == null) {
   for (int i = 0; i < offers.Count; i++) {
    var o = offers[i] as Dictionary<string, object>;
    if (o == null) continue;
    int vram = DigestDictInt(o, "vram_gb");
    decimal cnyHr;
    if (!DigestDictDecimal(o, "cny_hr", out cnyHr) || cnyHr <= 0m) continue;
    if (vram >= 24 && vram <= 32 && cnyHr < best24Price) {
     best24Price = cnyHr;
     best24 = o;
    }
   }
  }
  if (best80 == null) {
   for (int i = 0; i < offers.Count; i++) {
    var o = offers[i] as Dictionary<string, object>;
    if (o == null) continue;
    int vram = DigestDictInt(o, "vram_gb");
    decimal cnyHr;
    if (!DigestDictDecimal(o, "cny_hr", out cnyHr) || cnyHr <= 0m) continue;
    if (vram >= 80 && cnyHr < best80Price) {
     best80Price = cnyHr;
     best80 = o;
    }
   }
  }

  if (best24 == null && best80 == null) return null;

  string title;
  string valueLabel;
  string subLabel;
  string url = "";

  if (best24 != null && best80 != null) {
   string g24 = SanitizeSingleLineText(DigestDictString(best24, "gpu"), 22);
   string g80 = SanitizeSingleLineText(DigestDictString(best80, "gpu"), 22);
   string p24 = SanitizeSingleLineText(DigestDictString(best24, "provider"), 18);
   string p80 = SanitizeSingleLineText(DigestDictString(best80, "provider"), 18);
   title = g24 + " / " + g80;
   valueLabel = string.Format(CultureInfo.InvariantCulture, "¥{0:0.00}/h · ¥{1:0.00}/h", best24Price, best80Price);
   subLabel = "24GB " + p24 + " · 80GB " + p80;
   url = SanitizeSafeHttpsUrl(DigestDictString(best24, "url"));
   if (string.IsNullOrEmpty(url)) url = SanitizeSafeHttpsUrl(DigestDictString(best80, "url"));
  } else {
   var pick = best24 ?? best80;
   decimal p = best24 != null ? best24Price : best80Price;
   title = SanitizeSingleLineText(DigestDictString(pick, "gpu"), 32);
   valueLabel = string.Format(CultureInfo.InvariantCulture, "¥{0:0.00}/小时", p);
   subLabel = SanitizeSingleLineText(DigestDictString(pick, "provider"), 24) + " · " + DigestDictInt(pick, "vram_gb") + "GB 显存";
   url = SanitizeSafeHttpsUrl(DigestDictString(pick, "url"));
  }

  return new DailyDigestBestPick {
   domain = "GPU 算力云底价",
   title = SanitizeSingleLineText(title, 44),
   value_label = SanitizeSingleLineText(valueLabel, 36),
   sub_label = SanitizeSingleLineText(subLabel, 64),
   target_page = 6,
   target_subtab = "gpu",
   url = url
  };
 }

 static DailyDigestBestPick DigestBuildVpsPick(string cacheDir, decimal usdCny) {
  var root = DigestReadJsonObject(cacheDir, "live-vps-prices.json") ?? DigestReadJsonObject(cacheDir, "vps-prices.json");
  if (root == null) return null;
  object rowsObj;
  if (!root.TryGetValue("rows", out rowsObj)) return null;
  var rows = rowsObj as IList;
  if (rows == null || rows.Count == 0) return null;

  Dictionary<string, object> best = null;
  decimal bestUsd = decimal.MaxValue;
  for (int i = 0; i < rows.Count; i++) {
   var r = rows[i] as Dictionary<string, object>;
   if (r == null) continue;
   decimal usdMo;
   if (!DigestDictDecimal(r, "price_usd_month", out usdMo) || usdMo < 0.3m) continue;
   if (usdMo < bestUsd) {
    bestUsd = usdMo;
    best = r;
   }
  }
  if (best == null) return null;

  decimal cnyMo = RoundCny(bestUsd * usdCny);
  string prov = SanitizeSingleLineText(DigestDictString(best, "provider"), 22);
  string plan = SanitizeSingleLineText(DigestDictString(best, "plan"), 24);
  int vcpu = DigestDictInt(best, "vcpu");
  decimal ram;
  DigestDictDecimal(best, "ram_gb", out ram);
  int disk = DigestDictInt(best, "storage_gb");
  string diskType = DigestDictString(best, "storage_type").Trim().ToUpperInvariant();
  decimal bw;
  DigestDictDecimal(best, "bandwidth_tb", out bw);

  string spec = string.Format(
   CultureInfo.InvariantCulture,
   "{0}C {1:0.#}G · {2}GB {3}{4}",
   Math.Max(1, vcpu),
   ram > 0m ? ram : 1m,
   disk,
   string.IsNullOrEmpty(diskType) ? "SSD" : diskType,
   bw > 0m ? string.Format(CultureInfo.InvariantCulture, " · {0:0.#}TB", bw) : "");

  return new DailyDigestBestPick {
   domain = "海外 VPS 月租底价",
   title = SanitizeSingleLineText(prov + " · " + plan, 44),
   value_label = string.Format(CultureInfo.InvariantCulture, "¥{0:0.00}/月 (${1:0.00})", cnyMo, bestUsd),
   sub_label = SanitizeSingleLineText(spec, 64),
   target_page = 6,
   target_subtab = "vps",
   url = SanitizeSafeHttpsUrl(DigestDictString(best, "source_url"))
  };
 }

 static DailyDigestBestPick DigestBuildDomainPick(string cacheDir) {
  var root = DigestReadJsonObject(cacheDir, "live-domain-prices.json");
  if (root == null) return null;
  object tldsObj;
  if (!root.TryGetValue("tlds", out tldsObj)) return null;
  var tlds = tldsObj as IList;
  if (tlds == null || tlds.Count == 0) return null;

  Dictionary<string, object> comItem = null;
  Dictionary<string, object> aiItem = null;
  for (int i = 0; i < tlds.Count; i++) {
   var t = tlds[i] as Dictionary<string, object>;
   if (t == null) continue;
   string tld = DigestDictString(t, "tld").Trim().ToLowerInvariant();
   if (tld == ".com") comItem = t;
   else if (tld == ".ai") aiItem = t;
  }
  if (comItem == null && aiItem == null) return null;

  decimal comCny = 0m, aiCny = 0m;
  bool hasCom = comItem != null && DigestDictDecimal(comItem, "best_renew_cny", out comCny) && comCny > 0m;
  bool hasAi = aiItem != null && DigestDictDecimal(aiItem, "best_renew_cny", out aiCny) && aiCny > 0m;
  if (!hasCom && !hasAi) return null;

  string valLabel;
  string subLabel;
  string url;
  if (hasCom && hasAi) {
   valLabel = string.Format(CultureInfo.InvariantCulture, ".com ¥{0:0.##} · .ai ¥{1:0.##}/年", comCny, aiCny);
   subLabel = ".com " + SanitizeSingleLineText(DigestDictString(comItem, "best_registrar"), 22)
    + " · .ai " + SanitizeSingleLineText(DigestDictString(aiItem, "best_registrar"), 18);
   url = SanitizeSafeHttpsUrl(DigestDictString(comItem, "url"));
  } else if (hasCom) {
   valLabel = string.Format(CultureInfo.InvariantCulture, ".com ¥{0:0.##}/年", comCny);
   subLabel = SanitizeSingleLineText(DigestDictString(comItem, "best_registrar"), 36) + " 零溢价续费";
   url = SanitizeSafeHttpsUrl(DigestDictString(comItem, "url"));
  } else {
   valLabel = string.Format(CultureInfo.InvariantCulture, ".ai ¥{0:0.##}/年", aiCny);
   subLabel = SanitizeSingleLineText(DigestDictString(aiItem, "best_registrar"), 36) + " 续费底价";
   url = SanitizeSafeHttpsUrl(DigestDictString(aiItem, "url"));
  }

  return new DailyDigestBestPick {
   domain = "域名续费底价",
   title = ".com / .ai 零溢价续费",
   value_label = SanitizeSingleLineText(valLabel, 38),
   sub_label = SanitizeSingleLineText(subLabel, 64),
   target_page = 6,
   target_subtab = "domain",
   url = url
  };
 }

 static DailyDigestBestPick DigestBuildSweBenchPick(string cacheDir, decimal usdCny) {
  var root = DigestReadJsonObject(cacheDir, "live-swe-agents.json");
  if (root == null) return null;
  object arrObj;
  if (!root.TryGetValue("swe_entries", out arrObj)) return null;
  var arr = arrObj as IList;
  if (arr == null || arr.Count == 0) return null;

  Dictionary<string, object> bestVerified = null;
  decimal bestVerifiedEff = -1m;
  Dictionary<string, object> bestAny = null;
  decimal bestAnyEff = -1m;

  for (int i = 0; i < arr.Count; i++) {
   var it = arr[i] as Dictionary<string, object>;
   if (it == null) continue;
   if (!DigestDictBool(it, "cost_measured")) continue;
   decimal costUsd, resolved;
   if (!DigestDictDecimal(it, "instance_cost_usd", out costUsd) || costUsd <= 0m) continue;
   if (!DigestDictDecimal(it, "resolved_pct", out resolved) || resolved < 70m) continue;
   decimal efficiency = resolved / costUsd;
   string board = DigestDictString(it, "board").Trim();
   if (string.Equals(board, "Verified", StringComparison.OrdinalIgnoreCase)) {
    if (efficiency > bestVerifiedEff) {
     bestVerifiedEff = efficiency;
     bestVerified = it;
    }
   }
   if (efficiency > bestAnyEff) {
    bestAnyEff = efficiency;
    bestAny = it;
   }
  }

  var pick = bestVerified ?? bestAny;
  if (pick == null) return null;

  decimal resPct, costUsdVal, costCnyVal, cost100Val;
  DigestDictDecimal(pick, "resolved_pct", out resPct);
  DigestDictDecimal(pick, "instance_cost_usd", out costUsdVal);
  if (!DigestDictDecimal(pick, "instance_cost_cny", out costCnyVal) || costCnyVal <= 0m) {
   costCnyVal = RoundCny(costUsdVal * usdCny);
  }
  if (!DigestDictDecimal(pick, "cost_100_cny", out cost100Val) || cost100Val <= 0m) {
   cost100Val = RoundCny(costCnyVal * 100m);
  }

  string name = SanitizeSingleLineText(DigestDictString(pick, "name"), 40);
  string agent = SanitizeSingleLineText(DigestDictString(pick, "agent"), 24);
  string boardName = SanitizeSingleLineText(DigestDictString(pick, "board"), 16);

  return new DailyDigestBestPick {
   domain = "SWE-bench 性价比王",
   title = name,
   value_label = string.Format(CultureInfo.InvariantCulture, "{0:0.#}% · ¥{1:0.##}/题", resPct, costCnyVal),
   sub_label = SanitizeSingleLineText(
    string.Format(CultureInfo.InvariantCulture, "{0} 实测 · {1} · 百题约 ¥{2:0.#}", boardName, agent, cost100Val), 64),
   target_page = 2,
   target_subtab = "swe",
   url = SanitizeSafeHttpsUrl(DigestDictString(pick, "url"))
  };
 }

 static DailyDigestBestPick DigestBuildApiDiscountPick(string cacheDir) {
  var root = DigestReadJsonObject(cacheDir, "live-api-discounts.json");
  if (root == null) return null;
  object itemsObj;
  if (!root.TryGetValue("items", out itemsObj)) return null;
  var items = itemsObj as IList;
  if (items == null || items.Count == 0) return null;

  Dictionary<string, object> best = null;
  decimal bestScore = -1m;
  decimal bestCachePct = 0m;
  decimal bestBatchPct = 0m;
  decimal bestInputUsd = 0m;

  for (int i = 0; i < items.Count; i++) {
   var it = items[i] as Dictionary<string, object>;
   if (it == null) continue;
   decimal cachePct, batchPct, inUsd;
   DigestDictDecimal(it, "cache_save_pct", out cachePct);
   DigestDictDecimal(it, "batch_discount_pct", out batchPct);
   DigestDictDecimal(it, "input_usd_1m", out inUsd);
   if (cachePct <= 0m && batchPct <= 0m) continue;

   // Favor flagship models with both high prompt-cache savings and batch discounts.
   decimal flagshipBonus = inUsd >= 1.0m ? 10m : (inUsd >= 0.4m ? 5m : 0m);
   decimal score = cachePct + (batchPct * 0.5m) + flagshipBonus;
   if (score > bestScore
    || (score == bestScore && cachePct > bestCachePct)
    || (score == bestScore && cachePct == bestCachePct && batchPct > bestBatchPct)
    || (score == bestScore && cachePct == bestCachePct && batchPct == bestBatchPct && inUsd > bestInputUsd)) {
    bestScore = score;
    bestCachePct = cachePct;
    bestBatchPct = batchPct;
    bestInputUsd = inUsd;
    best = it;
   }
  }
  if (best == null) return null;

  string name = SanitizeSingleLineText(DigestDictString(best, "name"), 30);
  string vendor = SanitizeSingleLineText(DigestDictString(best, "vendor"), 16);
  decimal readUsd;
  DigestDictDecimal(best, "cache_read_usd_1m", out readUsd);

  string valLabel = bestBatchPct > 0m
   ? string.Format(CultureInfo.InvariantCulture, "缓存省 {0:0}% · Batch 省 {1:0}%", bestCachePct, bestBatchPct)
   : string.Format(CultureInfo.InvariantCulture, "缓存命中立省 {0:0}%", bestCachePct);

  string subLabel = string.Format(
   CultureInfo.InvariantCulture,
   "输入 ${0:0.###}/M → 缓存读 ${1:0.####}/M",
   bestInputUsd,
   readUsd);

  return new DailyDigestBestPick {
   domain = "旗舰缓存与批处理折扣",
   title = SanitizeSingleLineText(string.IsNullOrEmpty(vendor) ? name : (name + " · " + vendor), 44),
   value_label = SanitizeSingleLineText(valLabel, 36),
   sub_label = SanitizeSingleLineText(subLabel, 64),
   target_page = 2,
   target_subtab = "models",
   url = ""
  };
 }

 static DailyDigestBestPick DigestBuildCodingCliPick(string cacheDir) {
  var root = DigestReadJsonObject(cacheDir, "live-coding-clis.json");
  if (root == null) return null;
  object itemsObj;
  if (!root.TryGetValue("items", out itemsObj)) return null;
  var items = itemsObj as IList;
  if (items == null || items.Count == 0) return null;

  Dictionary<string, object> bestDated = null;
  DateTimeOffset bestDate = DateTimeOffset.MinValue;
  Dictionary<string, object> fallbackFirst = null;

  for (int i = 0; i < items.Count; i++) {
   var it = items[i] as Dictionary<string, object>;
   if (it == null) continue;
   if (fallbackFirst == null) fallbackFirst = it;
   string relStr = DigestDictString(it, "released_at").Trim();
   DateTimeOffset dt;
   if (!string.IsNullOrEmpty(relStr)
    && DateTimeOffset.TryParse(relStr, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt)) {
    if (dt > bestDate) {
     bestDate = dt;
     bestDated = it;
    }
   }
  }

  var pick = bestDated ?? fallbackFirst;
  if (pick == null) return null;

  string name = SanitizeSingleLineText(DigestDictString(pick, "name"), 26);
  string ver = SanitizeSingleLineText(DigestDictString(pick, "latest_version"), 18);
  string vendor = SanitizeSingleLineText(DigestDictString(pick, "vendor"), 20);
  bool byok = DigestDictBool(pick, "supports_byok");
  bool mcp = DigestDictBool(pick, "supports_mcp");
  bool openSrc = DigestDictBool(pick, "open_source");

  string valLabel = bestDated != null
   ? (ver + " · " + bestDate.ToUniversalTime().ToString("MM-dd", CultureInfo.InvariantCulture) + " 发布")
   : (string.IsNullOrEmpty(ver) ? "实时监控在线" : (ver + " · 实时版"));

  var tags = new List<string>(4);
  if (!string.IsNullOrEmpty(vendor)) tags.Add(vendor);
  if (openSrc) tags.Add("开源");
  if (byok) tags.Add("BYOK");
  if (mcp) tags.Add("MCP");

  return new DailyDigestBestPick {
   domain = "编程 CLI 最新迭代",
   title = SanitizeSingleLineText(name, 40),
   value_label = SanitizeSingleLineText(valLabel, 34),
   sub_label = SanitizeSingleLineText(string.Join(" · ", tags.ToArray()), 64),
   target_page = 8,
   target_subtab = "clis",
   url = SanitizeSafeHttpsUrl(DigestDictString(pick, "url"))
  };
 }

 static DailyDigestBestPick DigestBuildAiGatewayPick(string cacheDir) {
  var root = DigestReadJsonObject(cacheDir, "live-ai-gateway-hub.json");
  if (root == null) return null;
  object itemsObj;
  if (!root.TryGetValue("items", out itemsObj)) return null;
  var items = itemsObj as IList;
  if (items == null || items.Count == 0) return null;

  Dictionary<string, object> best = null;
  decimal bestTotalSaved = -1m;
  decimal bestGwFee = decimal.MaxValue;

  for (int i = 0; i < items.Count; i++) {
   var it = items[i] as Dictionary<string, object>;
   if (it == null) continue;
   if (!DigestDictBool(it, "selfhost_capable")) continue;
   decimal totalSaved, gwFee;
   DigestDictDecimal(it, "total_saved_cny_baseline", out totalSaved);
   DigestDictDecimal(it, "gw_fee_cny_baseline", out gwFee);
   if (totalSaved > bestTotalSaved || (totalSaved == bestTotalSaved && gwFee < bestGwFee)) {
    bestTotalSaved = totalSaved;
    bestGwFee = gwFee;
    best = it;
   }
  }
  if (best == null || bestTotalSaved <= 0m) return null;

  string name = SanitizeSingleLineText(DigestDictString(best, "name"), 40);
  string ver = SanitizeSingleLineText(DigestDictString(best, "latest_version"), 18);
  decimal tokSaved;
  DigestDictDecimal(best, "token_saved_cny_baseline", out tokSaved);
  string valLabel = string.Format(
   CultureInfo.InvariantCulture,
   "月省 ¥{0:0} · 自建 ¥{1:0.#}/月",
   bestTotalSaved,
   bestGwFee);
  string subLabel = tokSaved > 0m
   ? string.Format(CultureInfo.InvariantCulture, "含语义缓存立省 ¥{0:0}/月{1}", tokSaved, string.IsNullOrEmpty(ver) ? "" : (" · " + ver))
   : (string.IsNullOrEmpty(ver) ? "多Key池429秒切 · 零抽成零席位税" : ("实时版 " + ver + " · 零抽成零席位税"));

  return new DailyDigestBestPick {
   domain = "AI 网关·语义缓存省钱王",
   title = name,
   value_label = SanitizeSingleLineText(valLabel, 36),
   sub_label = SanitizeSingleLineText(subLabel, 64),
   target_page = 2,
   target_subtab = "aigw",
   url = SanitizeSafeHttpsUrl(DigestDictString(best, "url"))
  };
 }

 static DailyDigestBestPick DigestBuildSearchLogAltPick(string cacheDir) {
  var root = DigestReadJsonObject(cacheDir, "live-search-log-alt.json");
  if (root == null) return null;
  object itemsObj;
  if (!root.TryGetValue("items", out itemsObj)) return null;
  var items = itemsObj as IList;
  if (items == null || items.Count == 0) return null;

  Dictionary<string, object> best = null;
  decimal bestSaved = -1m;
  decimal bestEst = decimal.MaxValue;

  for (int i = 0; i < items.Count; i++) {
   var it = items[i] as Dictionary<string, object>;
   if (it == null) continue;
   if (!DigestDictBool(it, "selfhost_capable")) continue;
   decimal saved, est;
   DigestDictDecimal(it, "vs_assassin_saved_cny", out saved);
   DigestDictDecimal(it, "est_cny_baseline", out est);
   if (saved > bestSaved || (saved == bestSaved && est < bestEst)) {
    bestSaved = saved;
    bestEst = est;
    best = it;
   }
  }
  if (best == null || bestSaved <= 0m) return null;

  string name = SanitizeSingleLineText(DigestDictString(best, "name"), 40);
  string ver = SanitizeSingleLineText(DigestDictString(best, "latest_version"), 18);
  string valLabel = string.Format(
   CultureInfo.InvariantCulture,
   "月省 ¥{0:0} · 自建 ¥{1:0.#}/月",
   bestSaved,
   bestEst);
  string subLabel = string.IsNullOrEmpty(ver)
   ? "500GB 日志+APM 零写入税 · R2 冷存压缩"
   : ("实时版 " + ver + " · 500GB 日志+APM 零写入税");

  return new DailyDigestBestPick {
   domain = "全文检索·日志APM省钱王",
   title = name,
   value_label = SanitizeSingleLineText(valLabel, 36),
   sub_label = SanitizeSingleLineText(subLabel, 64),
   target_page = 6,
   target_subtab = "searchlog",
   url = SanitizeSafeHttpsUrl(DigestDictString(best, "url"))
  };
 }

 static DailyDigestBestPick DigestBuildZeroTrustAuthAltPick(string cacheDir) {
  var root = DigestReadJsonObject(cacheDir, "live-zerotrust-auth-alt.json");
  if (root == null) return null;
  object itemsObj;
  if (!root.TryGetValue("items", out itemsObj)) return null;
  var items = itemsObj as IList;
  if (items == null || items.Count == 0) return null;

  Dictionary<string, object> best = null;
  decimal bestSaved = -1m;
  decimal bestEst = decimal.MaxValue;

  for (int i = 0; i < items.Count; i++) {
   var it = items[i] as Dictionary<string, object>;
   if (it == null) continue;
   if (!DigestDictBool(it, "selfhost_capable")) continue;
   decimal saved, est;
   DigestDictDecimal(it, "vs_assassin_saved_cny", out saved);
   DigestDictDecimal(it, "est_cny_baseline", out est);
   if (saved > bestSaved || (saved == bestSaved && est < bestEst)) {
    bestSaved = saved;
    bestEst = est;
    best = it;
   }
  }
  if (best == null || bestSaved <= 0m) return null;

  string name = SanitizeSingleLineText(DigestDictString(best, "name"), 40);
  string ver = SanitizeSingleLineText(DigestDictString(best, "latest_version"), 18);
  string valLabel = string.Format(
   CultureInfo.InvariantCulture,
   "月省 ¥{0:0} · 自建 ¥{1:0.#}/月",
   bestSaved,
   bestEst);
  string subLabel = string.IsNullOrEmpty(ver)
   ? "50席·50k MAU·500密钥 零席位与MAU税"
   : ("实时版 " + ver + " · 50席·50k MAU 零席位与MAU税");

  return new DailyDigestBestPick {
   domain = "零信任组网·SSO·密钥省钱王",
   title = name,
   value_label = SanitizeSingleLineText(valLabel, 36),
   sub_label = SanitizeSingleLineText(subLabel, 64),
   target_page = 7,
   target_subtab = "zerotrust",
   url = SanitizeSafeHttpsUrl(DigestDictString(best, "url"))
  };
 }

 static DailyDigestBestPick DigestBuildWafEdgeAltPick(string cacheDir) {
  var root = DigestReadJsonObject(cacheDir, "live-waf-edge-alt.json");
  if (root == null) return null;
  object itemsObj;
  if (!root.TryGetValue("items", out itemsObj)) return null;
  var items = itemsObj as IList;
  if (items == null || items.Count == 0) return null;

  Dictionary<string, object> best = null;
  decimal bestSaved = -1m;
  decimal bestEst = decimal.MaxValue;

  for (int i = 0; i < items.Count; i++) {
   var it = items[i] as Dictionary<string, object>;
   if (it == null) continue;
   if (!DigestDictBool(it, "selfhost_capable")) continue;
   decimal saved, est;
   DigestDictDecimal(it, "vs_assassin_saved_cny", out saved);
   DigestDictDecimal(it, "est_cny_baseline", out est);
   if (saved > bestSaved || (saved == bestSaved && est < bestEst)) {
    bestSaved = saved;
    bestEst = est;
    best = it;
   }
  }
  if (best == null || bestSaved <= 0m) return null;

  string name = SanitizeSingleLineText(DigestDictString(best, "name"), 40);
  string ver = SanitizeSingleLineText(DigestDictString(best, "latest_version"), 18);
  string valLabel = string.Format(
   CultureInfo.InvariantCulture,
   "月省 ¥{0:0} · 自建 ¥{1:0.#}/月",
   bestSaved,
   bestEst);
  string subLabel = string.IsNullOrEmpty(ver)
   ? "100M请求·25域名·100规则 零请求税自建"
   : ("实时版 " + ver + " · 100M请求·25域名 零请求税");

  return new DailyDigestBestPick {
   domain = "WAF网关·反代证书省钱王",
   title = name,
   value_label = SanitizeSingleLineText(valLabel, 36),
   sub_label = SanitizeSingleLineText(subLabel, 64),
   target_page = 7,
   target_subtab = "wafedge",
   url = SanitizeSafeHttpsUrl(DigestDictString(best, "url"))
  };
 }

 static DailyDigestBestPick DigestBuildBackupDrAltPick(string cacheDir) {
  var root = DigestReadJsonObject(cacheDir, "live-backup-dr-alt.json");
  if (root == null) return null;
  object itemsObj;
  if (!root.TryGetValue("items", out itemsObj)) return null;
  var items = itemsObj as IList;
  if (items == null || items.Count == 0) return null;

  Dictionary<string, object> best = null;
  decimal bestSaved = -1m;
  decimal bestEst = decimal.MaxValue;

  for (int i = 0; i < items.Count; i++) {
   var it = items[i] as Dictionary<string, object>;
   if (it == null) continue;
   if (!DigestDictBool(it, "selfhost_capable")) continue;
   decimal saved, est;
   DigestDictDecimal(it, "vs_assassin_saved_cny", out saved);
   DigestDictDecimal(it, "est_cny_baseline", out est);
   if (saved > bestSaved || (saved == bestSaved && est < bestEst)) {
    bestSaved = saved;
    bestEst = est;
    best = it;
   }
  }
  if (best == null || bestSaved <= 0m) return null;

  string name = SanitizeSingleLineText(DigestDictString(best, "name"), 40);
  string ver = SanitizeSingleLineText(DigestDictString(best, "latest_version"), 18);
  string valLabel = string.Format(
   CultureInfo.InvariantCulture,
   "月省 ¥{0:0} · 自建 ¥{1:0.#}/月",
   bestSaved,
   bestEst);
  string subLabel = string.IsNullOrEmpty(ver)
   ? "2TB源数据·25终端·30天22x 零席位税自建"
   : ("实时版 " + ver + " · 2TB源数据·25终端 零席位税");

  return new DailyDigestBestPick {
   domain = "灾备快照·加密同步省钱王",
   title = name,
   value_label = SanitizeSingleLineText(valLabel, 36),
   sub_label = SanitizeSingleLineText(subLabel, 64),
   target_page = 6,
   target_subtab = "backupdr",
   url = SanitizeSafeHttpsUrl(DigestDictString(best, "url"))
  };
 }

 static DailyDigestBestPick DigestBuildLlmServingEnginesPick(string cacheDir) {
  var root = DigestReadJsonObject(cacheDir, "live-llm-serving-engines.json");
  if (root == null) return null;
  object itemsObj;
  if (!root.TryGetValue("items", out itemsObj)) return null;
  var items = itemsObj as IList;
  if (items == null || items.Count == 0) return null;

  Dictionary<string, object> best = null;
  decimal bestSaved = -1m;
  decimal bestEst = decimal.MaxValue;
  decimal bestPer1M = decimal.MaxValue;

  for (int i = 0; i < items.Count; i++) {
   var it = items[i] as Dictionary<string, object>;
   if (it == null) continue;
   if (!DigestDictBool(it, "selfhost_capable")) continue;
   decimal saved, est, per1m;
   DigestDictDecimal(it, "vs_assassin_saved_cny", out saved);
   DigestDictDecimal(it, "est_cny_baseline", out est);
   DigestDictDecimal(it, "est_cny_per_1m_out", out per1m);
   if (saved > bestSaved || (saved == bestSaved && est < bestEst)) {
    bestSaved = saved;
    bestEst = est;
    bestPer1M = per1m;
    best = it;
   }
  }
  if (best == null || bestSaved <= 0m) return null;

  string name = SanitizeSingleLineText(DigestDictString(best, "name"), 40);
  string ver = SanitizeSingleLineText(DigestDictString(best, "latest_version"), 18);
  string valLabel = string.Format(
   CultureInfo.InvariantCulture,
   "¥{0:0.##}/1M出 · 月省 ¥{1:0}",
   bestPer1M,
   bestSaved);
  string subLabel = string.IsNullOrEmpty(ver)
   ? "100M/天·32B-70B FP8 零Token加价自建"
   : ("实时版 " + ver + " · 100M/天 32B-70B FP8 零加价");

  return new DailyDigestBestPick {
   domain = "推理引擎·自建吞吐省钱王",
   title = name,
   value_label = SanitizeSingleLineText(valLabel, 36),
   sub_label = SanitizeSingleLineText(subLabel, 64),
   target_page = 2,
   target_subtab = "llmserve",
   url = SanitizeSafeHttpsUrl(DigestDictString(best, "url"))
  };
 }

 static DailyDigestBestPick DigestBuildProductAnalyticsAltPick(string cacheDir) {
  var root = DigestReadJsonObject(cacheDir, "live-product-analytics-alt.json");
  if (root == null) return null;
  object itemsObj;
  if (!root.TryGetValue("items", out itemsObj)) return null;
  var items = itemsObj as IList;
  if (items == null || items.Count == 0) return null;

  Dictionary<string, object> best = null;
  decimal bestSaved = -1m;
  decimal bestEst = decimal.MaxValue;

  for (int i = 0; i < items.Count; i++) {
   var it = items[i] as Dictionary<string, object>;
   if (it == null) continue;
   if (!DigestDictBool(it, "selfhost_capable")) continue;
   decimal saved, est;
   DigestDictDecimal(it, "vs_assassin_saved_cny", out saved);
   DigestDictDecimal(it, "est_cny_baseline", out est);
   if (saved > bestSaved || (saved == bestSaved && est < bestEst)) {
    bestSaved = saved;
    bestEst = est;
    best = it;
   }
  }
  if (best == null || bestSaved <= 0m) return null;

  string name = SanitizeSingleLineText(DigestDictString(best, "name"), 40);
  string ver = SanitizeSingleLineText(DigestDictString(best, "latest_version"), 18);
  string valLabel = string.Format(
   CultureInfo.InvariantCulture,
   "月省 ¥{0:0} · 自建 ¥{1:0.#}/月",
   bestSaved,
   bestEst);
  string subLabel = string.IsNullOrEmpty(ver)
   ? "10M事件·25K回放·50K MAU 零开关税自建"
   : ("实时版 " + ver + " · 10M事件·50K MAU 零开关税");

  return new DailyDigestBestPick {
   domain = "埋点分析·A/B实验开关省钱王",
   title = name,
   value_label = SanitizeSingleLineText(valLabel, 36),
   sub_label = SanitizeSingleLineText(subLabel, 64),
   target_page = 6,
   target_subtab = "analytics",
   url = SanitizeSafeHttpsUrl(DigestDictString(best, "url"))
  };
 }

 static DailyDigestBestPick DigestBuildHelpdeskCrmAltPick(string cacheDir) {
  var root = DigestReadJsonObject(cacheDir, "live-helpdesk-crm-alt.json");
  if (root == null) return null;
  object itemsObj;
  if (!root.TryGetValue("items", out itemsObj)) return null;
  var items = itemsObj as IList;
  if (items == null || items.Count == 0) return null;

  Dictionary<string, object> best = null;
  decimal bestSaved = -1m;
  decimal bestEst = decimal.MaxValue;

  for (int i = 0; i < items.Count; i++) {
   var it = items[i] as Dictionary<string, object>;
   if (it == null) continue;
   if (!DigestDictBool(it, "selfhost_capable")) continue;
   decimal saved, est;
   DigestDictDecimal(it, "vs_assassin_saved_cny", out saved);
   DigestDictDecimal(it, "est_cny_baseline", out est);
   if (saved > bestSaved || (saved == bestSaved && est < bestEst)) {
    bestSaved = saved;
    bestEst = est;
    best = it;
   }
  }
  if (best == null || bestSaved <= 0m) return null;

  string name = SanitizeSingleLineText(DigestDictString(best, "name"), 40);
  string ver = SanitizeSingleLineText(DigestDictString(best, "latest_version"), 18);
  string valLabel = string.Format(
   CultureInfo.InvariantCulture,
   "月省 ¥{0:0} · 自建 ¥{1:0.#}/月",
   bestSaved,
   bestEst);
  string subLabel = string.IsNullOrEmpty(ver)
   ? "15席·3K AI结单·50K联系人 零席位与结单税"
   : ("实时版 " + ver + " · 15席·3K AI结单 零席位税");

  return new DailyDigestBestPick {
   domain = "AI客服·CRM·席位税省钱王",
   title = name,
   value_label = SanitizeSingleLineText(valLabel, 36),
   sub_label = SanitizeSingleLineText(subLabel, 64),
   target_page = 8,
   target_subtab = "crmhelp",
   url = SanitizeSafeHttpsUrl(DigestDictString(best, "url"))
  };
 }

 static DailyDigestCacheSummary DigestBuildCacheSummary(string cacheDir, DateTimeOffset nowUtc) {
  var summary = new DailyDigestCacheSummary {
   json_file_count = 0,
   fresh_24h_count = 0,
   total_cache_kb = 0,
   generated_at = nowUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)
  };
  if (string.IsNullOrEmpty(cacheDir) || !Directory.Exists(cacheDir)) return summary;

  long totalBytes = 0L;
  DateTime nowUtcDt = nowUtc.UtcDateTime;
  try {
   string[] files = Directory.GetFiles(cacheDir, "*.json");
   for (int i = 0; i < files.Length; i++) {
    string f = files[i];
    if (f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
    try {
     var fi = new FileInfo(f);
     if (!fi.Exists) continue;
     summary.json_file_count++;
     totalBytes += fi.Length;
     TimeSpan age = nowUtcDt - fi.LastWriteTimeUtc;
     if (fi.Length > 2 && age >= TimeSpan.FromMinutes(-15) && age <= TimeSpan.FromHours(24)) {
      summary.fresh_24h_count++;
     }
    } catch (Exception) { }
   }
  } catch (Exception) { }

  summary.total_cache_kb = totalBytes > 0L ? (int)Math.Round(totalBytes / 1024.0, MidpointRounding.AwayFromZero) : 0;
  return summary;
 }

 static string DigestSerializeBounded(DailyDigestPayload payload) {
  string json = Codec().Serialize(payload);
  int bytes = Utf8NoBom.GetByteCount(json);
  if (bytes <= DailyDigestMaxBytes) return json;

  // Stage 1: shorten text fields
  if (payload.arbitrage_top12 != null) {
   for (int i = 0; i < payload.arbitrage_top12.Count; i++) {
    payload.arbitrage_top12[i].best_shop = SanitizeSingleLineText(payload.arbitrage_top12[i].best_shop, 24);
    payload.arbitrage_top12[i].best_channel = SanitizeSingleLineText(payload.arbitrage_top12[i].best_channel, 24);
   }
  }
  if (payload.best_picks != null) {
   for (int i = 0; i < payload.best_picks.Count; i++) {
    payload.best_picks[i].sub_label = SanitizeSingleLineText(payload.best_picks[i].sub_label, 38);
   }
  }
  if (payload.status_alerts != null && payload.status_alerts.alerts != null) {
   for (int i = 0; i < payload.status_alerts.alerts.Count; i++) {
    payload.status_alerts.alerts[i].incident_title = SanitizeSingleLineText(payload.status_alerts.alerts[i].incident_title, 56);
   }
  }
  json = Codec().Serialize(payload);
  bytes = Utf8NoBom.GetByteCount(json);
  if (bytes <= DailyDigestMaxBytes) return json;

  // Stage 2: trim alerts to max 4
  if (payload.status_alerts != null && payload.status_alerts.alerts != null && payload.status_alerts.alerts.Count > 4) {
   payload.status_alerts.alerts.RemoveRange(4, payload.status_alerts.alerts.Count - 4);
   json = Codec().Serialize(payload);
   bytes = Utf8NoBom.GetByteCount(json);
   if (bytes <= DailyDigestMaxBytes) return json;
  }

  // Stage 3: progressively drop lowest arbitrage items while keeping at least 1
  if (payload.arbitrage_top12 != null) {
   while (bytes > DailyDigestMaxBytes && payload.arbitrage_top12.Count > 1) {
    payload.arbitrage_top12.RemoveAt(payload.arbitrage_top12.Count - 1);
    json = Codec().Serialize(payload);
    bytes = Utf8NoBom.GetByteCount(json);
   }
  }

  // Stage 4: progressively drop picks if still over budget
  if (payload.best_picks != null) {
   while (bytes > DailyDigestMaxBytes && payload.best_picks.Count > 0) {
    payload.best_picks.RemoveAt(payload.best_picks.Count - 1);
    json = Codec().Serialize(payload);
    bytes = Utf8NoBom.GetByteCount(json);
   }
  }

  return json;
 }

 internal static string BuildDailyDigestJsonFromCacheDir(string cacheDirPath) {
  DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
  string nowIso = nowUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

  decimal usdCny = DigestResolveUsdCny(cacheDirPath);
  var arbitrage = DigestBuildArbitrageTop12(cacheDirPath, usdCny);
  var statusAlerts = DigestBuildStatusAlerts(cacheDirPath);

  var picks = new List<DailyDigestBestPick>(14);
  var gpuPick = DigestBuildGpuPick(cacheDirPath);
  if (gpuPick != null) picks.Add(gpuPick);
  var vpsPick = DigestBuildVpsPick(cacheDirPath, usdCny);
  if (vpsPick != null) picks.Add(vpsPick);
  var domPick = DigestBuildDomainPick(cacheDirPath);
  if (domPick != null) picks.Add(domPick);
  var swePick = DigestBuildSweBenchPick(cacheDirPath, usdCny);
  if (swePick != null) picks.Add(swePick);
  var discPick = DigestBuildApiDiscountPick(cacheDirPath);
  if (discPick != null) picks.Add(discPick);
  var cliPick = DigestBuildCodingCliPick(cacheDirPath);
  if (cliPick != null) picks.Add(cliPick);
  var aigwPick = DigestBuildAiGatewayPick(cacheDirPath);
  if (aigwPick != null) picks.Add(aigwPick);
  var lsePick = DigestBuildLlmServingEnginesPick(cacheDirPath);
  if (lsePick != null) picks.Add(lsePick);
  var slaPick = DigestBuildSearchLogAltPick(cacheDirPath);
  if (slaPick != null) picks.Add(slaPick);
  var ztPick = DigestBuildZeroTrustAuthAltPick(cacheDirPath);
  if (ztPick != null) picks.Add(ztPick);
  var wafPick = DigestBuildWafEdgeAltPick(cacheDirPath);
  if (wafPick != null) picks.Add(wafPick);
  var bdrPick = DigestBuildBackupDrAltPick(cacheDirPath);
  if (bdrPick != null) picks.Add(bdrPick);
  var pafPick = DigestBuildProductAnalyticsAltPick(cacheDirPath);
  if (pafPick != null) picks.Add(pafPick);
  var hcrPick = DigestBuildHelpdeskCrmAltPick(cacheDirPath);
  if (hcrPick != null) picks.Add(hcrPick);

  var cacheSummary = DigestBuildCacheSummary(cacheDirPath, nowUtc);

  var payload = new DailyDigestPayload {
   updated_at = nowIso,
   usd_cny = usdCny,
   arbitrage_top12 = arbitrage,
   status_alerts = statusAlerts,
   best_picks = picks,
   cache_summary = cacheSummary
  };

  return DigestSerializeBounded(payload);
 }

 internal static bool SaveDailyDigestCacheAtomic(string targetPath, string json) {
  if (string.IsNullOrWhiteSpace(targetPath) || string.IsNullOrWhiteSpace(json)) return false;
  if (!IsLikelyValidJson(json)) return false;
  if (Utf8NoBom.GetByteCount(json) > DailyDigestMaxBytes) return false;
  try {
   WriteAtomicUtf8NoBomWithRetry(targetPath, json);
   return true;
  } catch (Exception) {
   return false;
  }
 }

 internal void SyncDailyDigestFromDisk(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string targetPath = Path.Combine(cacheDir, "live-daily-digest.json");

  if (!force) {
   DateTime lastUtc;
   int remMs;
   if (ShouldSkipNetworkFetch(targetPath, DailyDigestRadarTtl, false, DateTime.UtcNow, out lastUtc, out remMs)) {
    bool upstreamNewer = false;
    try {
     string trendsPath = Path.Combine(cacheDir, "live-market-trends.json");
     if (File.Exists(trendsPath) && File.GetLastWriteTimeUtc(trendsPath) > lastUtc) upstreamNewer = true;
     string marketsPath = Path.Combine(cacheDir, "markets-v1.json");
     if (!upstreamNewer && File.Exists(marketsPath) && File.GetLastWriteTimeUtc(marketsPath) > lastUtc) upstreamNewer = true;
    } catch (Exception) { }
    if (!upstreamNewer) {
     lock (liveCacheSync) {
      data["daily-digest.jsonState"] = "ok";
      data["daily-digest.jsonTime"] = File.GetLastWriteTime(targetPath).ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
     }
     return;
    }
   }
  }

  try {
   string payload = BuildDailyDigestJsonFromCacheDir(cacheDir);
   if (IsDisposed || string.IsNullOrEmpty(payload)) return;
   bool saved;
   lock (dailyDigestSync) {
    saved = SaveDailyDigestCacheAtomic(targetPath, payload);
   }
   if (!saved) {
    if (!File.Exists(targetPath)) {
     lock (liveCacheSync) { data["daily-digest.jsonState"] = "error"; }
    }
    return;
   }
   lock (liveCacheSync) {
    if (hasActiveView) data["daily-digest.json"] = payload;
    data["daily-digest.jsonState"] = "ok";
    data["daily-digest.jsonTime"] = DateTime.Now.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
   }
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(targetPath)) {
    lock (liveCacheSync) { data["daily-digest.jsonState"] = "error"; }
   }
  }
 }
}
