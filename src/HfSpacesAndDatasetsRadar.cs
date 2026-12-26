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
 internal static readonly TimeSpan HfEcosystemRadarTtl = TimeSpan.FromMinutes(180);

 const string HfEcoSpacesPrimaryUrl =
  "https://huggingface.co/api/spaces?sort=trendingScore&limit=25"
  + "&expand[]=runtime&expand[]=tags&expand[]=sdk&expand[]=likes"
  + "&expand[]=trendingScore&expand[]=lastModified&expand[]=createdAt&expand[]=author";
 const string HfEcoSpacesFallbackUrl = "https://huggingface.co/api/spaces?sort=trendingScore&limit=25";
 const string HfEcoDatasetsPrimaryUrl = "https://huggingface.co/api/datasets?sort=trendingScore&limit=20";

 const string HfEcoSpaceWebBase = "https://huggingface.co/spaces/";
 const string HfEcoDatasetWebBase = "https://huggingface.co/datasets/";

 const int HfEcoMaxSpaces = 25;
 const int HfEcoMaxDatasets = 20;
 const int HfEcoMaxPayloadBytes = 26624;
 const int HfEcoSourceTimeoutSeconds = 12;
 const int HfEcoPrimaryAttemptSeconds = 7;

 const decimal HfEcoFallbackUsdCny = 7.25m;
 const decimal HfEcoMinUsdCny = 6.0m;
 const decimal HfEcoMaxUsdCny = 8.5m;

 const string HfEcoTierZeroGpu = "ZeroGPU \u514d\u8d39";
 const string HfEcoTierStatic = "Static \u514d\u7b97\u529b";
 const string HfEcoTierCpu = "CPU \u8f7b\u91cf\u81ea\u5efa";
 const string HfEcoTierGpu24 = "24GB GPU \u81ea\u5efa";
 const string HfEcoTierGpu80 = "80GB GPU \u81ea\u5efa";

 static readonly TimeSpan hfEcoRegexTimeout = TimeSpan.FromMilliseconds(500);

 static readonly Regex hfEcoSafeRepoIdRegex = new Regex(
  @"^[A-Za-z0-9._-]+/[A-Za-z0-9._-]+$",
  RegexOptions.Compiled,
  hfEcoRegexTimeout);

 static readonly Regex hfEcoControlCharRegex = new Regex(
  @"[\r\n\t\x00-\x1F\x7F]+",
  RegexOptions.Compiled,
  hfEcoRegexTimeout);

 static readonly Regex hfEcoUsdCnyHeadRegex = new Regex(
  @"""usd_cny""\s*:\s*([0-9]+(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  hfEcoRegexTimeout);

 static readonly Regex hfEcoGpu80HintRegex = new Regex(
  @"(?i)(?:a100|h100|h200|b200|l40s|pro[-_ ]?6000|80gb|x4|x8|x2|70b|72b|120b|405b|671b)",
  RegexOptions.Compiled,
  hfEcoRegexTimeout);

 static readonly Regex hfEcoGpu24HintRegex = new Regex(
  @"(?i)(?:t4|l4\b|a10g|a10\b|rtx|gpu|cuda|diffusion|image-to-video|text-to-video|image-to-image|text-to-image|video-to-|flux|wan[-_ ]?2|lora|face-swap|tts|voice|upscal)",
  RegexOptions.Compiled,
  hfEcoRegexTimeout);

 public sealed class HfEcoSourceStatus {
  public bool ok { get; set; }
  public int count { get; set; }
 }

 public sealed class HfEcoSources {
  public HfEcoSourceStatus hf_spaces { get; set; }
  public HfEcoSourceStatus hf_datasets { get; set; }
 }

 public sealed class HfEcoSpaceItem {
  public string id { get; set; }
  public string author { get; set; }
  public string title { get; set; }
  public string sdk { get; set; }
  public int likes { get; set; }
  public decimal trending_score { get; set; }
  public bool is_zero_gpu { get; set; }
  public bool free_online { get; set; }
  public string compute_tier { get; set; }
  public string est_selfhost_label { get; set; }
  public List<string> tags { get; set; }
  public string updated_at { get; set; }
  public string quick_cmd { get; set; }
  public string url { get; set; }
 }

 public sealed class HfEcoDatasetItem {
  public string id { get; set; }
  public string author { get; set; }
  public string title { get; set; }
  public int likes { get; set; }
  public long downloads { get; set; }
  public decimal trending_score { get; set; }
  public string license { get; set; }
  public string size_tier { get; set; }
  public List<string> tags { get; set; }
  public string updated_at { get; set; }
  public string quick_cmd { get; set; }
  public string url { get; set; }
 }

 public sealed class HfEcoSummary {
  public int space_count { get; set; }
  public int free_online_count { get; set; }
  public int dataset_count { get; set; }
  public decimal cheapest_24g_cny_hr { get; set; }
  public string cheapest_24g_gpu { get; set; }
  public decimal cheapest_80g_cny_hr { get; set; }
  public string cheapest_80g_gpu { get; set; }
  public decimal cheapest_vps_cny_mo { get; set; }
  public int sources_ok { get; set; }
 }

 public sealed class HfEcoRadarPayload {
  public string updated_at { get; set; }
  public decimal usd_cny { get; set; }
  public HfEcoSources sources { get; set; }
  public HfEcoSummary summary { get; set; }
  public List<HfEcoSpaceItem> spaces { get; set; }
  public List<HfEcoDatasetItem> datasets { get; set; }
 }

 internal sealed class HfEcoInfraRefs {
  public decimal Cheapest24gCnyHr;
  public string Cheapest24gGpu;
  public decimal Cheapest80gCnyHr;
  public string Cheapest80gGpu;
  public decimal CheapestVpsCnyMo;
  public decimal UsdCny;
 }

 static decimal HfEcoRoundClean(decimal value, int decimals) {
  decimal rounded = Math.Round(value, decimals, MidpointRounding.AwayFromZero);
  if (rounded == 0m) return 0m;
  string fmt = decimals == 1 ? "0.#" : (decimals == 2 ? "0.##" : "0.####");
  decimal clean;
  if (decimal.TryParse(rounded.ToString(fmt, CultureInfo.InvariantCulture), NumberStyles.Number, CultureInfo.InvariantCulture, out clean)) {
   return clean;
  }
  return rounded;
 }

 static bool HfEcoTryParseDecimal(object raw, out decimal value) {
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

 static int HfEcoParseInt(object raw, int fallback) {
  if (raw == null) return fallback;
  if (raw is int) return (int)raw;
  if (raw is long) {
   long lv = (long)raw;
   if (lv >= int.MinValue && lv <= int.MaxValue) return (int)lv;
   return fallback;
  }
  decimal dv;
  if (HfEcoTryParseDecimal(raw, out dv)) {
   decimal r = Math.Round(dv, 0, MidpointRounding.AwayFromZero);
   if (r >= int.MinValue && r <= int.MaxValue) return (int)r;
  }
  return fallback;
 }

 static long HfEcoParseLong(object raw, long fallback) {
  if (raw == null) return fallback;
  if (raw is long) return (long)raw;
  if (raw is int) return (int)raw;
  decimal dv;
  if (HfEcoTryParseDecimal(raw, out dv)) {
   decimal r = Math.Round(dv, 0, MidpointRounding.AwayFromZero);
   if (r >= long.MinValue && r <= long.MaxValue) return (long)r;
  }
  return fallback;
 }

 static string HfEcoCleanText(string raw, int maxLen) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  string s;
  try {
   s = hfEcoControlCharRegex.Replace(raw, " ").Trim();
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

 static string HfEcoGetDictString(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return "";
  return Convert.ToString(obj, CultureInfo.InvariantCulture) ?? "";
 }

 internal static bool IsSafeHfRepoId(string rawId) {
  if (string.IsNullOrWhiteSpace(rawId)) return false;
  string trimmed = rawId.Trim();
  if (trimmed.Length < 3 || trimmed.Length > 120) return false;
  if (trimmed.IndexOf("..", StringComparison.Ordinal) >= 0) return false;
  if (trimmed.IndexOf('\'') >= 0
   || trimmed.IndexOf('"') >= 0
   || trimmed.IndexOf('`') >= 0
   || trimmed.IndexOf(';') >= 0
   || trimmed.IndexOf('$') >= 0
   || trimmed.IndexOf('|') >= 0
   || trimmed.IndexOf('&') >= 0
   || trimmed.IndexOf('\\') >= 0) {
   return false;
  }
  try {
   return hfEcoSafeRepoIdRegex.IsMatch(trimmed);
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 internal static string BuildSafeSpaceCloneCmd(string id) {
  if (!IsSafeHfRepoId(id)) return "";
  string safeId = id.Trim();
  string url = HfEcoSpaceWebBase + safeId;
  Uri u;
  if (!Uri.TryCreate(url, UriKind.Absolute, out u) || !IsSafeHttpsUri(u)) return "";
  return "git clone " + u.AbsoluteUri;
 }

 internal static string BuildSafeDatasetLoadCmd(string id) {
  if (!IsSafeHfRepoId(id)) return "";
  string safeId = id.Trim();
  return "python -c \"from datasets import load_dataset; ds=load_dataset('" + safeId + "')\"";
 }

 static string HfEcoNormalizeIsoTimestamp(string raw) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  DateTimeOffset dt;
  if (DateTimeOffset.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt)) {
   return dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  }
  return HfEcoCleanText(raw, 24);
 }

 static string HfEcoShortenGpuName(string gpu) {
  if (string.IsNullOrWhiteSpace(gpu)) return "";
  string s = HfEcoCleanText(gpu, 32);
  if (s.EndsWith(" 24GB", StringComparison.OrdinalIgnoreCase)) {
   return s.Substring(0, s.Length - 5).Trim();
  }
  return s;
 }

 static string ReadHfEcoFileShared(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
   using (var sr = new StreamReader(fs, Encoding.UTF8)) {
    string content = sr.ReadToEnd();
    return IsLikelyValidJson(content) ? content : null;
   }
  } catch (Exception) {
   return null;
  }
 }

 static bool HfEcoTryReadUsdCnyFromHead(string path, out decimal rate) {
  rate = 0m;
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
  try {
   using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
   using (var sr = new StreamReader(fs, Encoding.UTF8)) {
    char[] buf = new char[1024];
    int n = sr.Read(buf, 0, buf.Length);
    if (n <= 0) return false;
    string head = new string(buf, 0, n);
    var m = hfEcoUsdCnyHeadRegex.Match(head);
    if (m.Success) {
     decimal parsed;
     if (decimal.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed)
      && parsed >= HfEcoMinUsdCny && parsed <= HfEcoMaxUsdCny) {
      rate = HfEcoRoundClean(parsed, 4);
      return true;
     }
    }
   }
  } catch (Exception) { }
  return false;
 }

 internal static decimal ReadHfEcoUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return HfEcoFallbackUsdCny;
  decimal rate;
  if (HfEcoTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-fx-payment.json"), out rate)) return rate;
  if (HfEcoTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-gpu-prices.json"), out rate)) return rate;
  if (HfEcoTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-sms-prices.json"), out rate)) return rate;
  return HfEcoFallbackUsdCny;
 }

 static HfEcoInfraRefs ParseHfEcoInfraRefs(string gpuPricesRaw, string vpsPricesRaw, decimal usdCny) {
  var refs = new HfEcoInfraRefs {
   Cheapest24gCnyHr = 0m,
   Cheapest24gGpu = "",
   Cheapest80gCnyHr = 0m,
   Cheapest80gGpu = "",
   CheapestVpsCnyMo = 0m,
   UsdCny = (usdCny >= HfEcoMinUsdCny && usdCny <= HfEcoMaxUsdCny) ? HfEcoRoundClean(usdCny, 4) : HfEcoFallbackUsdCny
  };

  if (!string.IsNullOrWhiteSpace(gpuPricesRaw) && IsLikelyValidJson(gpuPricesRaw)) {
   try {
    var root = Codec().DeserializeObject(gpuPricesRaw) as Dictionary<string, object>;
    if (root != null) {
     object fxObj;
     decimal parsedFx;
     if (root.TryGetValue("usd_cny", out fxObj) && HfEcoTryParseDecimal(fxObj, out parsedFx)
      && parsedFx >= HfEcoMinUsdCny && parsedFx <= HfEcoMaxUsdCny) {
      refs.UsdCny = HfEcoRoundClean(parsedFx, 4);
     }

     object sumObj;
     if (root.TryGetValue("summary_by_gpu", out sumObj)) {
      var list = sumObj as IList;
      if (list != null) {
       for (int i = 0; i < list.Count; i++) {
        var row = list[i] as Dictionary<string, object>;
        if (row == null) continue;
        string gpuName = HfEcoCleanText(HfEcoGetDictString(row, "gpu"), 36);
        int vramGb = row.ContainsKey("vram_gb") ? HfEcoParseInt(row["vram_gb"], 0) : 0;
        decimal spot = 0m, od = 0m;
        object sObj, oObj;
        if (row.TryGetValue("best_spot_cny_hr", out sObj)) HfEcoTryParseDecimal(sObj, out spot);
        if (row.TryGetValue("best_ondemand_cny_hr", out oObj)) HfEcoTryParseDecimal(oObj, out od);
        decimal best = 0m;
        if (spot > 0m && od > 0m) best = spot < od ? spot : od;
        else if (spot > 0m) best = spot;
        else if (od > 0m) best = od;
        if (string.IsNullOrEmpty(gpuName) || vramGb <= 0 || best <= 0m) continue;
        decimal cleanBest = HfEcoRoundClean(best, 2);

        if (vramGb >= 24 && vramGb < 80) {
         if (refs.Cheapest24gCnyHr <= 0m || cleanBest < refs.Cheapest24gCnyHr) {
          refs.Cheapest24gCnyHr = cleanBest;
          refs.Cheapest24gGpu = gpuName;
         }
        }
        if (vramGb >= 80) {
         if (refs.Cheapest80gCnyHr <= 0m || cleanBest < refs.Cheapest80gCnyHr) {
          refs.Cheapest80gCnyHr = cleanBest;
          refs.Cheapest80gGpu = gpuName;
         }
        }
       }
      }
     }

     object offersObj;
     if ((refs.Cheapest24gCnyHr <= 0m || refs.Cheapest80gCnyHr <= 0m) && root.TryGetValue("offers", out offersObj)) {
      var offers = offersObj as IList;
      if (offers != null) {
       for (int i = 0; i < offers.Count; i++) {
        var row = offers[i] as Dictionary<string, object>;
        if (row == null) continue;
        string gpuName = HfEcoCleanText(HfEcoGetDictString(row, "gpu"), 36);
        int vramGb = row.ContainsKey("vram_gb") ? HfEcoParseInt(row["vram_gb"], 0) : 0;
        decimal cnyHr = 0m;
        object pObj;
        if (!row.TryGetValue("cny_hr", out pObj) || !HfEcoTryParseDecimal(pObj, out cnyHr) || cnyHr <= 0m) continue;
        if (string.IsNullOrEmpty(gpuName) || vramGb <= 0) continue;
        decimal cleanBest = HfEcoRoundClean(cnyHr, 2);
        if (vramGb >= 24 && vramGb < 80) {
         if (refs.Cheapest24gCnyHr <= 0m || cleanBest < refs.Cheapest24gCnyHr) {
          refs.Cheapest24gCnyHr = cleanBest;
          refs.Cheapest24gGpu = gpuName;
         }
        }
        if (vramGb >= 80) {
         if (refs.Cheapest80gCnyHr <= 0m || cleanBest < refs.Cheapest80gCnyHr) {
          refs.Cheapest80gCnyHr = cleanBest;
          refs.Cheapest80gGpu = gpuName;
         }
        }
       }
      }
     }
    }
   } catch (Exception) { }
  }

  if (!string.IsNullOrWhiteSpace(vpsPricesRaw) && IsLikelyValidJson(vpsPricesRaw)) {
   try {
    var root = Codec().DeserializeObject(vpsPricesRaw) as Dictionary<string, object>;
    object rowsObj;
    if (root != null && root.TryGetValue("rows", out rowsObj)) {
     var rows = rowsObj as IList;
     if (rows != null) {
      decimal best1c2gUsd = 0m;
      decimal bestAnyUsd = 0m;
      for (int i = 0; i < rows.Count; i++) {
       var row = rows[i] as Dictionary<string, object>;
       if (row == null) continue;
       object pObj, ramObj;
       decimal priceUsd = 0m, ramGb = 0m;
       if (!row.TryGetValue("price_usd_month", out pObj) || !HfEcoTryParseDecimal(pObj, out priceUsd) || priceUsd <= 0m || priceUsd > 5000m) continue;
       if (!row.TryGetValue("ram_gb", out ramObj) || !HfEcoTryParseDecimal(ramObj, out ramGb) || ramGb <= 0m) continue;
       int vcpu = row.ContainsKey("vcpu") ? HfEcoParseInt(row["vcpu"], 0) : 0;
       if (vcpu <= 0) continue;
       if (bestAnyUsd <= 0m || priceUsd < bestAnyUsd) bestAnyUsd = priceUsd;
       if (vcpu >= 1 && ramGb >= 2m) {
        if (best1c2gUsd <= 0m || priceUsd < best1c2gUsd) best1c2gUsd = priceUsd;
       }
      }
      decimal chosenUsd = best1c2gUsd > 0m ? best1c2gUsd : bestAnyUsd;
      if (chosenUsd > 0m) {
       refs.CheapestVpsCnyMo = HfEcoRoundClean(chosenUsd * refs.UsdCny, 2);
      }
     }
    }
   } catch (Exception) { }
  }

  return refs;
 }

 static string HfEcoExtractSpaceHardware(Dictionary<string, object> row) {
  if (row == null) return "";
  object rtObj;
  if (!row.TryGetValue("runtime", out rtObj)) return "";
  var rt = rtObj as Dictionary<string, object>;
  if (rt == null) return "";
  object hwObj;
  if (!rt.TryGetValue("hardware", out hwObj) || hwObj == null) return "";
  var hwDict = hwObj as Dictionary<string, object>;
  if (hwDict != null) {
   string cur = HfEcoGetDictString(hwDict, "current").Trim();
   if (!string.IsNullOrEmpty(cur)) return cur.ToLowerInvariant();
   string req = HfEcoGetDictString(hwDict, "requested").Trim();
   if (!string.IsNullOrEmpty(req)) return req.ToLowerInvariant();
   return "";
  }
  return HfEcoCleanText(Convert.ToString(hwObj, CultureInfo.InvariantCulture), 40).ToLowerInvariant();
 }

 static List<string> HfEcoCleanSpaceTags(IList rawTags, string sdk) {
  var result = new List<string>(4);
  if (rawTags == null) return result;
  var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  string sdkLow = (sdk ?? "").Trim().ToLowerInvariant();
  for (int i = 0; i < rawTags.Count && result.Count < 4; i++) {
   string t = HfEcoCleanText(Convert.ToString(rawTags[i], CultureInfo.InvariantCulture), 32);
   if (string.IsNullOrEmpty(t)) continue;
   string low = t.ToLowerInvariant();
   if (low.StartsWith("region:", StringComparison.Ordinal)) continue;
   if (low.StartsWith("license:", StringComparison.Ordinal)) continue;
   if (low == sdkLow) continue;
   if (t.Length > 24) t = t.Substring(0, 24).Trim();
   if (string.IsNullOrEmpty(t)) continue;
   if (seen.Add(t)) result.Add(t);
  }
  return result;
 }

 static void HfEcoExtractDatasetTags(IList rawTags, out string license, out string sizeTier, out List<string> cleanTags) {
  license = "";
  sizeTier = "";
  cleanTags = new List<string>(4);
  if (rawTags == null) return;

  var preferred = new List<string>(8);
  var secondary = new List<string>(8);
  var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

  for (int i = 0; i < rawTags.Count; i++) {
   string t = HfEcoCleanText(Convert.ToString(rawTags[i], CultureInfo.InvariantCulture), 48);
   if (string.IsNullOrEmpty(t)) continue;
   string low = t.ToLowerInvariant();
   if (low.StartsWith("region:", StringComparison.Ordinal)) continue;
   if (low.StartsWith("license:", StringComparison.Ordinal)) {
    if (string.IsNullOrEmpty(license)) {
     license = HfEcoCleanText(t.Substring(8), 28);
    }
    continue;
   }
   if (low.StartsWith("size_categories:", StringComparison.Ordinal)) {
    if (string.IsNullOrEmpty(sizeTier)) {
     sizeTier = HfEcoCleanText(t.Substring(16), 24);
    }
    continue;
   }
   if (low.StartsWith("library:", StringComparison.Ordinal)
    || low.StartsWith("format:", StringComparison.Ordinal)
    || low.StartsWith("arxiv:", StringComparison.Ordinal)
    || low.StartsWith("language:", StringComparison.Ordinal)
    || low.StartsWith("benchmark:", StringComparison.Ordinal)
    || low.StartsWith("croissant", StringComparison.Ordinal)) {
    continue;
   }
   if (low.StartsWith("task_categories:", StringComparison.Ordinal)) {
    string val = HfEcoCleanText(t.Substring(16), 24);
    if (!string.IsNullOrEmpty(val) && seen.Add(val)) secondary.Add(val);
    continue;
   }
   if (low.StartsWith("modality:", StringComparison.Ordinal)) {
    string val = HfEcoCleanText(t.Substring(9), 20);
    if (!string.IsNullOrEmpty(val) && seen.Add(val)) secondary.Add(val);
    continue;
   }
   if (t.IndexOf(':') >= 0) continue;
   if (t.Length > 24) t = t.Substring(0, 24).Trim();
   if (!string.IsNullOrEmpty(t) && seen.Add(t)) preferred.Add(t);
  }

  for (int i = 0; i < preferred.Count && cleanTags.Count < 4; i++) cleanTags.Add(preferred[i]);
  for (int i = 0; i < secondary.Count && cleanTags.Count < 4; i++) cleanTags.Add(secondary[i]);
 }

 static void HfEcoClassifySpaceCompute(
  string id,
  string author,
  string sdk,
  string hwCurrent,
  IList rawTags,
  HfEcoInfraRefs refs,
  out bool isZeroGpu,
  out bool freeOnline,
  out string computeTier,
  out string selfHostLabel) {
  string sdkLow = (sdk ?? "").Trim().ToLowerInvariant();
  string hwLow = (hwCurrent ?? "").Trim().ToLowerInvariant();
  var tagBlobBuilder = new StringBuilder();
  bool tagZeroGpu = false;
  bool tagCpuBasic = false;
  bool tagStatic = false;
  if (rawTags != null) {
   for (int i = 0; i < rawTags.Count; i++) {
    string ts = Convert.ToString(rawTags[i], CultureInfo.InvariantCulture);
    if (string.IsNullOrWhiteSpace(ts)) continue;
    string tl = ts.Trim().ToLowerInvariant();
    if (tl == "zerogpu" || tl == "zero-gpu" || tl == "zero-a10g" || tl.StartsWith("hardware:zero", StringComparison.Ordinal)) {
     tagZeroGpu = true;
    }
    if (tl == "cpu-basic" || tl == "hardware:cpu-basic") tagCpuBasic = true;
    if (tl == "static") tagStatic = true;
    if (tagBlobBuilder.Length > 0) tagBlobBuilder.Append(' ');
    tagBlobBuilder.Append(tl);
   }
  }
  string blob = ((id ?? "") + " " + tagBlobBuilder.ToString()).ToLowerInvariant();

  bool isStatic = (sdkLow == "static") || (string.IsNullOrEmpty(sdkLow) && tagStatic);
  isZeroGpu = hwLow.IndexOf("zero", StringComparison.Ordinal) >= 0
   || tagZeroGpu
   || string.Equals((author ?? "").Trim(), "zerogpu-aoti", StringComparison.OrdinalIgnoreCase);
  bool isCpuBasic = (hwLow == "cpu-basic" || hwLow == "cpu") || tagCpuBasic;

  freeOnline = isZeroGpu || isStatic || isCpuBasic;

  bool hasHw80 = false;
  bool hasHw24 = false;
  if (!string.IsNullOrEmpty(hwLow)) {
   try {
    hasHw80 = hfEcoGpu80HintRegex.IsMatch(hwLow);
    hasHw24 = !hasHw80 && !hwLow.StartsWith("cpu", StringComparison.Ordinal) && !isZeroGpu;
   } catch (RegexMatchTimeoutException) { }
  }

  bool hintGpu24 = false;
  if (string.IsNullOrEmpty(hwLow) && !isStatic && !isZeroGpu && !isCpuBasic) {
   try {
    hintGpu24 = hfEcoGpu24HintRegex.IsMatch(blob);
   } catch (RegexMatchTimeoutException) { }
  }

  if (isZeroGpu) {
   computeTier = HfEcoTierZeroGpu;
  } else if (isStatic) {
   computeTier = HfEcoTierStatic;
  } else if (hasHw80) {
   computeTier = HfEcoTierGpu80;
  } else if (hasHw24 || hintGpu24) {
   computeTier = HfEcoTierGpu24;
  } else {
   computeTier = HfEcoTierCpu;
  }

  string gpu24Short = HfEcoShortenGpuName(refs != null ? refs.Cheapest24gGpu : "");
  if (string.IsNullOrEmpty(gpu24Short)) gpu24Short = "24GB GPU";
  string gpu80Short = HfEcoShortenGpuName(refs != null ? refs.Cheapest80gGpu : "");
  if (string.IsNullOrEmpty(gpu80Short)) gpu80Short = "80GB GPU";

  if (computeTier == HfEcoTierStatic) {
   selfHostLabel = "\u9759\u6001\u6258\u7ba1 \u00a50/\u6708";
  } else if (computeTier == HfEcoTierCpu) {
   if (refs != null && refs.CheapestVpsCnyMo > 0m) {
    selfHostLabel = "VPS \u00a5" + refs.CheapestVpsCnyMo.ToString("0.00", CultureInfo.InvariantCulture) + "/\u6708";
   } else {
    selfHostLabel = "CPU VPS \u81ea\u5efa";
   }
  } else if (computeTier == HfEcoTierGpu80) {
   if (refs != null && refs.Cheapest80gCnyHr > 0m) {
    selfHostLabel = gpu80Short + " \u00a5" + refs.Cheapest80gCnyHr.ToString("0.00", CultureInfo.InvariantCulture) + "/\u65f6";
   } else {
    selfHostLabel = "80GB GPU \u81ea\u5efa";
   }
  } else {
   if (refs != null && refs.Cheapest24gCnyHr > 0m) {
    selfHostLabel = gpu24Short + " \u00a5" + refs.Cheapest24gCnyHr.ToString("0.00", CultureInfo.InvariantCulture) + "/\u65f6";
   } else {
    selfHostLabel = "24GB GPU \u81ea\u5efa";
   }
  }
 }

 internal static List<HfEcoSpaceItem> ParseHfSpacesJson(string raw, HfEcoInfraRefs refs, out bool ok, out int rawCount) {
  var list = new List<HfEcoSpaceItem>();
  ok = false;
  rawCount = 0;
  if (string.IsNullOrWhiteSpace(raw) || !IsLikelyValidJson(raw)) return list;

  try {
   var arr = Codec().DeserializeObject(raw) as IList;
   if (arr == null || arr.Count == 0) return list;

   var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   for (int i = 0; i < arr.Count && list.Count < HfEcoMaxSpaces; i++) {
    var row = arr[i] as Dictionary<string, object>;
    if (row == null) continue;

    object privObj;
    if (row.TryGetValue("private", out privObj) && privObj is bool && (bool)privObj) continue;

    string id = HfEcoGetDictString(row, "id").Trim();
    if (!IsSafeHfRepoId(id)) continue;
    if (!seen.Add(id)) continue;

    string spaceUrl = HfEcoSpaceWebBase + id;
    Uri parsedUri;
    if (!Uri.TryCreate(spaceUrl, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) continue;

    string quickCmd = BuildSafeSpaceCloneCmd(id);
    if (string.IsNullOrEmpty(quickCmd)) continue;

    int slash = id.IndexOf('/');
    string derivedAuthor = slash > 0 ? id.Substring(0, slash) : "";
    string derivedTitle = (slash > 0 && slash + 1 < id.Length) ? id.Substring(slash + 1) : id;

    string author = HfEcoCleanText(HfEcoGetDictString(row, "author"), 40);
    if (string.IsNullOrEmpty(author)) author = HfEcoCleanText(derivedAuthor, 40);

    string title = HfEcoCleanText(derivedTitle, 64);
    string sdk = HfEcoCleanText(HfEcoGetDictString(row, "sdk"), 20).ToLowerInvariant();
    if (string.IsNullOrEmpty(sdk)) sdk = "other";

    int likes = row.ContainsKey("likes") ? Math.Max(0, HfEcoParseInt(row["likes"], 0)) : 0;
    decimal trendScore = 0m;
    object trObj;
    if (row.TryGetValue("trendingScore", out trObj)) {
     HfEcoTryParseDecimal(trObj, out trendScore);
     if (trendScore < 0m) trendScore = 0m;
     trendScore = HfEcoRoundClean(trendScore, 1);
    }

    string hwCurrent = HfEcoExtractSpaceHardware(row);
    IList rawTags = null;
    object tagsObj;
    if (row.TryGetValue("tags", out tagsObj)) rawTags = tagsObj as IList;

    bool isZeroGpu, freeOnline;
    string computeTier, selfHostLabel;
    HfEcoClassifySpaceCompute(id, author, sdk, hwCurrent, rawTags, refs, out isZeroGpu, out freeOnline, out computeTier, out selfHostLabel);

    string updatedAt = HfEcoGetDictString(row, "lastModified");
    if (string.IsNullOrWhiteSpace(updatedAt)) updatedAt = HfEcoGetDictString(row, "createdAt");
    updatedAt = HfEcoNormalizeIsoTimestamp(updatedAt);

    list.Add(new HfEcoSpaceItem {
     id = id,
     author = author,
     title = title,
     sdk = sdk,
     likes = likes,
     trending_score = trendScore,
     is_zero_gpu = isZeroGpu,
     free_online = freeOnline,
     compute_tier = computeTier,
     est_selfhost_label = selfHostLabel,
     tags = HfEcoCleanSpaceTags(rawTags, sdk),
     updated_at = updatedAt,
     quick_cmd = quickCmd,
     url = parsedUri.AbsoluteUri
    });
   }

   rawCount = list.Count;
   ok = rawCount > 0;
  } catch (Exception) {
   list.Clear();
   rawCount = 0;
   ok = false;
  }
  return list;
 }

 internal static List<HfEcoDatasetItem> ParseHfDatasetsJson(string raw, out bool ok, out int rawCount) {
  var list = new List<HfEcoDatasetItem>();
  ok = false;
  rawCount = 0;
  if (string.IsNullOrWhiteSpace(raw) || !IsLikelyValidJson(raw)) return list;

  try {
   var arr = Codec().DeserializeObject(raw) as IList;
   if (arr == null || arr.Count == 0) return list;

   var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   for (int i = 0; i < arr.Count && list.Count < HfEcoMaxDatasets; i++) {
    var row = arr[i] as Dictionary<string, object>;
    if (row == null) continue;

    object privObj;
    if (row.TryGetValue("private", out privObj) && privObj is bool && (bool)privObj) continue;

    string id = HfEcoGetDictString(row, "id").Trim();
    if (!IsSafeHfRepoId(id)) continue;
    if (!seen.Add(id)) continue;

    string dsUrl = HfEcoDatasetWebBase + id;
    Uri parsedUri;
    if (!Uri.TryCreate(dsUrl, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) continue;

    string quickCmd = BuildSafeDatasetLoadCmd(id);
    if (string.IsNullOrEmpty(quickCmd)) continue;

    int slash = id.IndexOf('/');
    string derivedAuthor = slash > 0 ? id.Substring(0, slash) : "";
    string derivedTitle = (slash > 0 && slash + 1 < id.Length) ? id.Substring(slash + 1) : id;

    string author = HfEcoCleanText(HfEcoGetDictString(row, "author"), 40);
    if (string.IsNullOrEmpty(author)) author = HfEcoCleanText(derivedAuthor, 40);
    string title = HfEcoCleanText(derivedTitle, 64);

    int likes = row.ContainsKey("likes") ? Math.Max(0, HfEcoParseInt(row["likes"], 0)) : 0;
    long downloads = row.ContainsKey("downloads") ? Math.Max(0L, HfEcoParseLong(row["downloads"], 0L)) : 0L;
    decimal trendScore = 0m;
    object trObj;
    if (row.TryGetValue("trendingScore", out trObj)) {
     HfEcoTryParseDecimal(trObj, out trendScore);
     if (trendScore < 0m) trendScore = 0m;
     trendScore = HfEcoRoundClean(trendScore, 1);
    }

    IList rawTags = null;
    object tagsObj;
    if (row.TryGetValue("tags", out tagsObj)) rawTags = tagsObj as IList;

    string license, sizeTier;
    List<string> cleanTags;
    HfEcoExtractDatasetTags(rawTags, out license, out sizeTier, out cleanTags);

    string updatedAt = HfEcoGetDictString(row, "lastModified");
    if (string.IsNullOrWhiteSpace(updatedAt)) updatedAt = HfEcoGetDictString(row, "createdAt");
    updatedAt = HfEcoNormalizeIsoTimestamp(updatedAt);

    list.Add(new HfEcoDatasetItem {
     id = id,
     author = author,
     title = title,
     likes = likes,
     downloads = downloads,
     trending_score = trendScore,
     license = license,
     size_tier = sizeTier,
     tags = cleanTags,
     updated_at = updatedAt,
     quick_cmd = quickCmd,
     url = parsedUri.AbsoluteUri
    });
   }

   rawCount = list.Count;
   ok = rawCount > 0;
  } catch (Exception) {
   list.Clear();
   rawCount = 0;
   ok = false;
  }
  return list;
 }

 static void ParseExistingHfEcoCache(
  string existingCacheRaw,
  out List<HfEcoSpaceItem> prevSpaces,
  out List<HfEcoDatasetItem> prevDatasets) {
  prevSpaces = new List<HfEcoSpaceItem>();
  prevDatasets = new List<HfEcoDatasetItem>();
  if (string.IsNullOrWhiteSpace(existingCacheRaw) || !IsLikelyValidJson(existingCacheRaw)) return;

  try {
   var parsed = Codec().Deserialize<HfEcoRadarPayload>(existingCacheRaw);
   if (parsed == null) return;

   if (parsed.spaces != null) {
    for (int i = 0; i < parsed.spaces.Count && prevSpaces.Count < HfEcoMaxSpaces; i++) {
     var s = parsed.spaces[i];
     if (s == null || !IsSafeHfRepoId(s.id)) continue;
     string id = s.id.Trim();
     Uri u;
     string safeUrl = !string.IsNullOrWhiteSpace(s.url) ? s.url.Trim() : (HfEcoSpaceWebBase + id);
     if (!Uri.TryCreate(safeUrl, UriKind.Absolute, out u) || !IsSafeHttpsUri(u)) continue;
     string safeCmd = BuildSafeSpaceCloneCmd(id);
     if (string.IsNullOrEmpty(safeCmd)) continue;
     prevSpaces.Add(new HfEcoSpaceItem {
      id = id,
      author = HfEcoCleanText(s.author, 40),
      title = HfEcoCleanText(s.title, 64),
      sdk = HfEcoCleanText(s.sdk, 20),
      likes = Math.Max(0, s.likes),
      trending_score = s.trending_score >= 0m ? HfEcoRoundClean(s.trending_score, 1) : 0m,
      is_zero_gpu = s.is_zero_gpu,
      free_online = s.free_online,
      compute_tier = HfEcoCleanText(s.compute_tier, 28),
      est_selfhost_label = HfEcoCleanText(s.est_selfhost_label, 36),
      tags = s.tags != null ? new List<string>(s.tags) : new List<string>(),
      updated_at = HfEcoNormalizeIsoTimestamp(s.updated_at),
      quick_cmd = safeCmd,
      url = u.AbsoluteUri
     });
    }
   }

   if (parsed.datasets != null) {
    for (int i = 0; i < parsed.datasets.Count && prevDatasets.Count < HfEcoMaxDatasets; i++) {
     var d = parsed.datasets[i];
     if (d == null || !IsSafeHfRepoId(d.id)) continue;
     string id = d.id.Trim();
     Uri u;
     string safeUrl = !string.IsNullOrWhiteSpace(d.url) ? d.url.Trim() : (HfEcoDatasetWebBase + id);
     if (!Uri.TryCreate(safeUrl, UriKind.Absolute, out u) || !IsSafeHttpsUri(u)) continue;
     string safeCmd = BuildSafeDatasetLoadCmd(id);
     if (string.IsNullOrEmpty(safeCmd)) continue;
     prevDatasets.Add(new HfEcoDatasetItem {
      id = id,
      author = HfEcoCleanText(d.author, 40),
      title = HfEcoCleanText(d.title, 64),
      likes = Math.Max(0, d.likes),
      downloads = Math.Max(0L, d.downloads),
      trending_score = d.trending_score >= 0m ? HfEcoRoundClean(d.trending_score, 1) : 0m,
      license = HfEcoCleanText(d.license, 28),
      size_tier = HfEcoCleanText(d.size_tier, 24),
      tags = d.tags != null ? new List<string>(d.tags) : new List<string>(),
      updated_at = HfEcoNormalizeIsoTimestamp(d.updated_at),
      quick_cmd = safeCmd,
      url = u.AbsoluteUri
     });
    }
   }
  } catch (Exception) {
   prevSpaces.Clear();
   prevDatasets.Clear();
  }
 }

 static void HfEcoRecomputeSummary(HfEcoRadarPayload payload, HfEcoInfraRefs refs, int sourcesOk) {
  int freeOnlineCnt = 0;
  if (payload.spaces != null) {
   for (int i = 0; i < payload.spaces.Count; i++) {
    if (payload.spaces[i] != null && payload.spaces[i].free_online) freeOnlineCnt++;
   }
  }
  payload.summary = new HfEcoSummary {
   space_count = payload.spaces != null ? payload.spaces.Count : 0,
   free_online_count = freeOnlineCnt,
   dataset_count = payload.datasets != null ? payload.datasets.Count : 0,
   cheapest_24g_cny_hr = refs != null ? refs.Cheapest24gCnyHr : 0m,
   cheapest_24g_gpu = refs != null ? (refs.Cheapest24gGpu ?? "") : "",
   cheapest_80g_cny_hr = refs != null ? refs.Cheapest80gCnyHr : 0m,
   cheapest_80g_gpu = refs != null ? (refs.Cheapest80gGpu ?? "") : "",
   cheapest_vps_cny_mo = refs != null ? refs.CheapestVpsCnyMo : 0m,
   sources_ok = sourcesOk
  };
 }

 internal static string BuildHfEcosystemRadarJson(
  string spacesRaw,
  string datasetsRaw,
  string gpuPricesRaw,
  string vpsPricesRaw,
  string existingCacheRaw,
  decimal usdCny) {
  var refs = ParseHfEcoInfraRefs(gpuPricesRaw, vpsPricesRaw, usdCny);

  bool spacesOk;
  int spacesCount;
  var spaces = ParseHfSpacesJson(spacesRaw, refs, out spacesOk, out spacesCount);

  bool datasetsOk;
  int datasetsCount;
  var datasets = ParseHfDatasetsJson(datasetsRaw, out datasetsOk, out datasetsCount);

  // Dual failure: return null so valid existing cache is never overwritten.
  if (!spacesOk && !datasetsOk) {
   return null;
  }

  // Partial failure: preserve previous spaces or datasets from existing cache.
  if (!spacesOk || !datasetsOk) {
   List<HfEcoSpaceItem> prevSpaces;
   List<HfEcoDatasetItem> prevDatasets;
   ParseExistingHfEcoCache(existingCacheRaw, out prevSpaces, out prevDatasets);
   if (!spacesOk && prevSpaces.Count > 0) {
    spaces = prevSpaces;
   }
   if (!datasetsOk && prevDatasets.Count > 0) {
    datasets = prevDatasets;
   }
  }

  if (spaces.Count == 0 && datasets.Count == 0) {
   return null;
  }

  int sourcesOk = (spacesOk ? 1 : 0) + (datasetsOk ? 1 : 0);
  var payload = new HfEcoRadarPayload {
   updated_at = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
   usd_cny = refs.UsdCny,
   sources = new HfEcoSources {
    hf_spaces = new HfEcoSourceStatus { ok = spacesOk, count = spacesOk ? spacesCount : spaces.Count },
    hf_datasets = new HfEcoSourceStatus { ok = datasetsOk, count = datasetsOk ? datasetsCount : datasets.Count }
   },
   spaces = spaces,
   datasets = datasets
  };
  HfEcoRecomputeSummary(payload, refs, sourcesOk);

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  // Stage 1 trim: shorten titles & cap tags at 2
  if (utf8NoBom.GetByteCount(serialized) > HfEcoMaxPayloadBytes) {
   for (int i = 0; i < payload.spaces.Count; i++) {
    payload.spaces[i].title = HfEcoCleanText(payload.spaces[i].title, 44);
    if (payload.spaces[i].tags != null && payload.spaces[i].tags.Count > 2) {
     payload.spaces[i].tags.RemoveRange(2, payload.spaces[i].tags.Count - 2);
    }
   }
   for (int i = 0; i < payload.datasets.Count; i++) {
    payload.datasets[i].title = HfEcoCleanText(payload.datasets[i].title, 44);
    if (payload.datasets[i].tags != null && payload.datasets[i].tags.Count > 2) {
     payload.datasets[i].tags.RemoveRange(2, payload.datasets[i].tags.Count - 2);
    }
   }
   serialized = Codec().Serialize(payload);
  }

  // Stage 2 trim: clear tags
  if (utf8NoBom.GetByteCount(serialized) > HfEcoMaxPayloadBytes) {
   for (int i = 0; i < payload.spaces.Count; i++) {
    payload.spaces[i].tags = new List<string>();
   }
   for (int i = 0; i < payload.datasets.Count; i++) {
    payload.datasets[i].tags = new List<string>();
   }
   serialized = Codec().Serialize(payload);
  }

  // Stage 3 trim: drop trailing items progressively until <= 26,624 bytes
  while (utf8NoBom.GetByteCount(serialized) > HfEcoMaxPayloadBytes) {
   bool trimmed = false;
   if (payload.datasets.Count > 1 && payload.datasets.Count >= payload.spaces.Count) {
    payload.datasets.RemoveAt(payload.datasets.Count - 1);
    trimmed = true;
   } else if (payload.spaces.Count > 1) {
    payload.spaces.RemoveAt(payload.spaces.Count - 1);
    trimmed = true;
   } else if (payload.datasets.Count > 1) {
    payload.datasets.RemoveAt(payload.datasets.Count - 1);
    trimmed = true;
   }
   if (!trimmed) break;
   HfEcoRecomputeSummary(payload, refs, sourcesOk);
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > HfEcoMaxPayloadBytes) {
   return null;
  }
  return serialized;
 }

 static async Task<string> FetchHfEcoEndpointAsync(HttpClient primary, HttpClient fallback, string url) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(HfEcoSourceTimeoutSeconds))) {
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
        attemptCts.CancelAfter(TimeSpan.FromSeconds(HfEcoPrimaryAttemptSeconds));
       }
       using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, ApiAccept, attemptCts.Token)) {
        if (!resp.IsSuccessStatusCode) {
         if (hasFallback) continue;
         return null;
        }
        return await resp.Content.ReadAsStringAsync();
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

 static async Task<string> FetchHfSpacesWithFallbackAsync(HttpClient primary, HttpClient fallback) {
  string expanded = await FetchHfEcoEndpointAsync(primary, fallback, HfEcoSpacesPrimaryUrl);
  if (!string.IsNullOrWhiteSpace(expanded) && IsLikelyValidJson(expanded)) {
   return expanded;
  }
  return await FetchHfEcoEndpointAsync(primary, fallback, HfEcoSpacesFallbackUrl);
 }

 internal static async Task<string> BuildHfEcosystemRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  string gpuRaw = null;
  string vpsRaw = null;
  decimal usdCny = HfEcoFallbackUsdCny;

  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = ReadHfEcoFileShared(Path.Combine(cacheDir, "live-hf-ecosystem.json"));
   gpuRaw = ReadHfEcoFileShared(Path.Combine(cacheDir, "live-gpu-prices.json"));
   vpsRaw = ReadHfEcoFileShared(Path.Combine(cacheDir, "live-vps-prices.json"));
   usdCny = ReadHfEcoUsdCny(cacheDir);
  }

  var spacesTask = FetchHfSpacesWithFallbackAsync(primary, fallback);
  var datasetsTask = FetchHfEcoEndpointAsync(primary, fallback, HfEcoDatasetsPrimaryUrl);
  await Task.WhenAll(spacesTask, datasetsTask);

  string spacesRaw = spacesTask.Result;
  string datasetsRaw = datasetsTask.Result;

  return await Task.Run(() => BuildHfEcosystemRadarJson(spacesRaw, datasetsRaw, gpuRaw, vpsRaw, existingRaw, usdCny));
 }

 internal static void SaveHfEcosystemCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid HF ecosystem radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > HfEcoMaxPayloadBytes) {
   throw new InvalidDataException("HF ecosystem radar cache exceeds 26624 byte limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  Directory.CreateDirectory(cacheDir);
  string livePath = Path.Combine(cacheDir, "live-hf-ecosystem.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncHfEcosystemRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-hf-ecosystem.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, HfEcosystemRadarTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["hf-ecosystem.jsonState"] = "ok";
    data["hf-ecosystem.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm");
   }
   return;
  }

  try {
   string payload = await BuildHfEcosystemRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > HfEcoMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["hf-ecosystem.jsonState"] = "error"; }
    }
    return;
   }
   SaveLiveCache("hf-ecosystem.json", payload);
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["hf-ecosystem.jsonState"] = "error"; }
   }
  }
 }
}
