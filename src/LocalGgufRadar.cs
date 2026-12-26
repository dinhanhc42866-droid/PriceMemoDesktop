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
 internal static readonly TimeSpan LocalGgufRadarTtl = TimeSpan.FromMinutes(240);

 const string LocalGgufTrendingUrl = "https://huggingface.co/api/models?filter=gguf&sort=trendingScore&direction=-1&limit=25";
 const string LocalGgufLikesUrl = "https://huggingface.co/api/models?filter=gguf&sort=likes&direction=-1&limit=25";
 const string LocalGgufRepoBaseUrl = "https://huggingface.co/";

 const int LocalGgufMaxItems = 36;
 const int LocalGgufMaxPayloadBytes = 28 * 1024;
 const int LocalGgufSourceTimeoutSeconds = 12;
 const int LocalGgufPrimaryAttemptSeconds = 7;

 static readonly TimeSpan lgRegexTimeout = TimeSpan.FromMilliseconds(500);

 static readonly Regex lgSafeRepoIdRegex = new Regex(
  @"^[A-Za-z0-9._-]+/[A-Za-z0-9._-]+$",
  RegexOptions.Compiled,
  lgRegexTimeout);

 static readonly Regex lgMoeExpertsRegex = new Regex(
  @"(?i)(?<![a-z0-9])(\d+(?:\.\d+)?)b[-_ ]+(\d+)e(?![a-z0-9])",
  RegexOptions.Compiled,
  lgRegexTimeout);

 static readonly Regex lgMixtralRegex = new Regex(
  @"(?i)(?<![a-z0-9])(\d+)x(\d+(?:\.\d+)?)b(?![a-z0-9])",
  RegexOptions.Compiled,
  lgRegexTimeout);

 static readonly Regex lgTotalParamsBRegex = new Regex(
  @"(?i)(?<![a-z0-9])(\d+(?:\.\d+)?)\s*b(?![a-z0-9])",
  RegexOptions.Compiled,
  lgRegexTimeout);

 static readonly Regex lgActiveParamsBRegex = new Regex(
  @"(?i)(?<![a-z0-9])a(\d+(?:\.\d+)?)\s*b(?![a-z0-9])",
  RegexOptions.Compiled,
  lgRegexTimeout);

 static readonly Regex lgSubBillionMRegex = new Regex(
  @"(?i)(?<![a-z0-9])(\d{3,4})\s*m(?![a-z0-9])",
  RegexOptions.Compiled,
  lgRegexTimeout);

 static readonly Regex lgVramHintGbRegex = new Regex(
  @"(?i)(?<![a-z0-9])(\d{1,3})\s*gb(?![a-z0-9])",
  RegexOptions.Compiled,
  lgRegexTimeout);

 static readonly int[] lgGpuCardCounts = { 1, 2, 4, 8, 16 };

 public sealed class LocalGgufSourceStatus {
  public bool ok { get; set; }
  public int count { get; set; }
 }

 public sealed class LocalGgufModelItem {
  public string id { get; set; }
  public string name { get; set; }
  public string vendor { get; set; }
  public decimal params_b { get; set; }
  public int est_q4_vram_gb { get; set; }
  public int likes { get; set; }
  public long downloads { get; set; }
  public string last_modified { get; set; }
  public string rec_gpu_setup { get; set; }
  public decimal min_gpu_cny_hr { get; set; }
  public string ollama_cmd { get; set; }
  public string llamacpp_cmd { get; set; }
  public string url { get; set; }
 }

 public sealed class LocalGgufRadarPayload {
  public string updated_at { get; set; }
  public Dictionary<string, LocalGgufSourceStatus> sources { get; set; }
  public List<LocalGgufModelItem> items { get; set; }
 }

 sealed class LocalGgufCandidate {
  public string Id;
  public string Name;
  public string Vendor;
  public decimal ParamsB;
  public int EstQ4VramGb;
  public int Likes;
  public long Downloads;
  public double TrendingScore;
  public string LastModified;
  public string Url;
  public bool FromTrending;
  public bool FromLikes;
  public bool FromCache;
  public int TrendingRank;
  public int LikesRank;
 }

 sealed class LocalGgufGpuSku {
  public string Gpu;
  public int VramGb;
  public decimal MinCnyHr;
  public string Provider;
 }

 sealed class LocalGgufGpuMatch {
  public string Setup;
  public decimal TotalCnyHr;
  public int Cards;
  public int TotalVramGb;
 }

 static decimal LgNormalizeDecimal(decimal value, int decimals) {
  decimal rounded = Math.Round(value, decimals, MidpointRounding.AwayFromZero);
  if (rounded == 0m) return 0m;
  string fmt = decimals == 1 ? "0.#" : (decimals == 2 ? "0.##" : "0.####");
  decimal clean;
  if (decimal.TryParse(rounded.ToString(fmt, CultureInfo.InvariantCulture), NumberStyles.Number, CultureInfo.InvariantCulture, out clean)) {
   return clean;
  }
  return rounded;
 }

 static bool LgTryParseDecimal(object raw, out decimal value) {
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

 static int LgParseInt(object raw, int fallback) {
  if (raw == null) return fallback;
  if (raw is int) return (int)raw;
  if (raw is long) {
   long lv = (long)raw;
   if (lv >= int.MinValue && lv <= int.MaxValue) return (int)lv;
   return fallback;
  }
  decimal dv;
  if (LgTryParseDecimal(raw, out dv)) {
   decimal r = Math.Round(dv, 0, MidpointRounding.AwayFromZero);
   if (r >= int.MinValue && r <= int.MaxValue) return (int)r;
  }
  return fallback;
 }

 static long LgParseLong(object raw, long fallback) {
  if (raw == null) return fallback;
  if (raw is long) return (long)raw;
  if (raw is int) return (int)raw;
  decimal dv;
  if (LgTryParseDecimal(raw, out dv)) {
   decimal r = Math.Round(dv, 0, MidpointRounding.AwayFromZero);
   if (r >= long.MinValue && r <= long.MaxValue) return (long)r;
  }
  return fallback;
 }

 static double LgParseDouble(object raw, double fallback) {
  if (raw == null) return fallback;
  if (raw is double) {
   double d = (double)raw;
   return (double.IsNaN(d) || double.IsInfinity(d)) ? fallback : d;
  }
  decimal dv;
  if (LgTryParseDecimal(raw, out dv)) return (double)dv;
  return fallback;
 }

 static string LgGetDictString(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return "";
  return Convert.ToString(obj, CultureInfo.InvariantCulture) ?? "";
 }

 static bool LgIsSafeRepoId(string id) {
  if (string.IsNullOrWhiteSpace(id)) return false;
  string trimmed = id.Trim();
  if (trimmed.Length < 3 || trimmed.Length > 120) return false;
  if (trimmed.IndexOf("..", StringComparison.Ordinal) >= 0) return false;
  try {
   return lgSafeRepoIdRegex.IsMatch(trimmed);
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static string LgNormalizeIsoTimestamp(string raw) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  DateTimeOffset dt;
  if (DateTimeOffset.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt)) {
   return dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  }
  return Clean(raw, 24);
 }

 internal static decimal ExtractGgufParamsB(string id, string tagsBlob, out int vramHintGb) {
  vramHintGb = 0;
  string text = (id ?? "") + " " + (tagsBlob ?? "");
  if (string.IsNullOrWhiteSpace(text)) return 0m;

  try {
   var mMoe = lgMoeExpertsRegex.Match(text);
   if (mMoe.Success) {
    decimal activeB;
    int experts;
    if (decimal.TryParse(mMoe.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out activeB)
     && int.TryParse(mMoe.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out experts)
     && activeB > 0m && experts >= 2) {
     if (activeB == 17m && experts == 128) return 400m;
     if (activeB == 17m && experts == 16) return 109m;
     decimal estTotal = activeB * (1m + (experts - 1) * 0.25m);
     return LgNormalizeDecimal(estTotal, 1);
    }
   }

   var mMix = lgMixtralRegex.Match(text);
   if (mMix.Success) {
    int count;
    decimal perExpert;
    if (int.TryParse(mMix.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out count)
     && decimal.TryParse(mMix.Groups[2].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out perExpert)
     && count >= 2 && count <= 256 && perExpert > 0m) {
     if (count == 8 && perExpert == 7m) return 46.7m;
     if (count == 8 && perExpert == 22m) return 141m;
     return LgNormalizeDecimal(count * perExpert * 0.82m, 1);
    }
   }

   string repoPart = id ?? "";
   int slashIdx = repoPart.IndexOf('/');
   if (slashIdx > 0 && slashIdx + 1 < repoPart.Length) {
    repoPart = repoPart.Substring(slashIdx + 1);
   }

   decimal bestB = 0m;
   var matchesRepo = lgTotalParamsBRegex.Matches(repoPart);
   for (int i = 0; i < matchesRepo.Count; i++) {
    decimal parsed;
    if (decimal.TryParse(matchesRepo[i].Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)
     && parsed >= 0.1m && parsed <= 2000m) {
     if (parsed > bestB) bestB = parsed;
    }
   }
   if (bestB > 0m) return LgNormalizeDecimal(bestB, 1);

   var matchesAll = lgTotalParamsBRegex.Matches(text);
   for (int i = 0; i < matchesAll.Count; i++) {
    decimal parsed;
    if (decimal.TryParse(matchesAll[i].Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)
     && parsed >= 0.1m && parsed <= 2000m) {
     if (parsed > bestB) bestB = parsed;
    }
   }
   if (bestB > 0m) return LgNormalizeDecimal(bestB, 1);

   var mAct = lgActiveParamsBRegex.Match(text);
   if (mAct.Success) {
    decimal actB;
    if (decimal.TryParse(mAct.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out actB)
     && actB >= 0.5m && actB <= 500m) {
     return LgNormalizeDecimal(actB, 1);
    }
   }

   var mSub = lgSubBillionMRegex.Match(repoPart);
   if (mSub.Success) {
    decimal mVal;
    if (decimal.TryParse(mSub.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out mVal)
     && mVal >= 100m && mVal <= 999m) {
     return LgNormalizeDecimal(mVal / 1000m, 2);
    }
   }

   var mGb = lgVramHintGbRegex.Match(repoPart);
   if (mGb.Success) {
    int gb;
    if (int.TryParse(mGb.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out gb)
     && gb >= 2 && gb <= 256) {
     vramHintGb = gb;
     return LgNormalizeDecimal(Math.Max(1m, (gb - 1m) / 0.65m), 1);
    }
   }
  } catch (RegexMatchTimeoutException) { }

  string low = text.ToLowerInvariant();
  if (low.Contains("deepseek-r1") || low.Contains("deepseek-v3")) return 671m;
  if (low.Contains("deepseek-v4") && low.Contains("flash")) return 32m;
  if (low.Contains("phi-4") || low.Contains("phi4")) return 14m;
  if (low.Contains("mini") || low.Contains("tiny") || low.Contains("nano") || low.Contains("small")) return 4m;
  if (low.Contains("image") || low.Contains("flux") || low.Contains("sdxl")) return 12m;
  return 0m;
 }

 internal static int EstimateGgufQ4VramGb(decimal paramsB, int vramHintGb) {
  if (vramHintGb >= 2 && vramHintGb <= 256) return vramHintGb;
  if (paramsB <= 0m) return 8;
  if (paramsB <= 1.2m) return 2;
  if (paramsB <= 2.5m) return 3;
  if (paramsB <= 4.5m) return 5;
  decimal overhead = paramsB <= 10m ? 1.4m : (paramsB <= 40m ? 1.8m : 2.5m);
  decimal raw = paramsB * 0.60m + overhead;
  int gb = (int)Math.Ceiling(raw);
  if (gb < 2) gb = 2;
  return gb;
 }

 static string InferGgufVendor(string id) {
  if (string.IsNullOrWhiteSpace(id)) return "Community";
  string low = id.ToLowerInvariant();
  if (low.Contains("qwen") || low.Contains("qwq")) return "Qwen";
  if (low.Contains("deepseek")) return "DeepSeek";
  if (low.Contains("gemma") || low.Contains("google/")) return "Google";
  if (low.Contains("llama") || low.Contains("meta-models/") || low.Contains("meta-llama/") || low.Contains("muse-glimmer")) return "Meta";
  if (low.Contains("nemotron") || low.Contains("nvidia/")) return "NVIDIA";
  if (low.Contains("mistral") || low.Contains("mixtral") || low.Contains("devstral") || low.Contains("codestral")) return "Mistral";
  if (low.Contains("glm-") || low.Contains("glm4") || low.Contains("glm5") || low.Contains("zai-org/")) return "Zhipu";
  if (low.Contains("kimi") || low.Contains("moonshot")) return "Moonshot";
  if (low.Contains("minimax")) return "MiniMax";
  if (low.Contains("phi-") || low.Contains("phi4") || low.Contains("microsoft/")) return "Microsoft";
  if (low.Contains("gpt-oss") || low.Contains("openai/")) return "OpenAI";
  if (low.Contains("granite") || low.Contains("ibm")) return "IBM";
  if (low.Contains("command-") || low.Contains("cohere")) return "Cohere";
  int slash = id.IndexOf('/');
  if (slash > 0) return Clean(id.Substring(0, slash), 28);
  return "Community";
 }

 static string BuildGgufDisplayName(string id) {
  if (string.IsNullOrWhiteSpace(id)) return "";
  int slash = id.IndexOf('/');
  string repo = (slash > 0 && slash + 1 < id.Length) ? id.Substring(slash + 1) : id;
  return Clean(repo, 68);
 }

 static List<LocalGgufGpuSku> ParseGgufGpuSkus(string gpuPricesRaw) {
  var map = new Dictionary<string, LocalGgufGpuSku>(StringComparer.OrdinalIgnoreCase);
  if (string.IsNullOrWhiteSpace(gpuPricesRaw) || !IsLikelyValidJson(gpuPricesRaw)) {
   return new List<LocalGgufGpuSku>();
  }
  try {
   var root = Codec().DeserializeObject(gpuPricesRaw) as Dictionary<string, object>;
   if (root == null) return new List<LocalGgufGpuSku>();

   object sumObj;
   if (root.TryGetValue("summary_by_gpu", out sumObj)) {
    var sumList = sumObj as IList;
    if (sumList != null) {
     for (int i = 0; i < sumList.Count; i++) {
      var row = sumList[i] as Dictionary<string, object>;
      if (row == null) continue;
      string gpu = Clean(LgGetDictString(row, "gpu"), 40);
      int vramGb = row.ContainsKey("vram_gb") ? LgParseInt(row["vram_gb"], 0) : 0;
      decimal spot = 0m, od = 0m;
      object sObj, oObj;
      if (row.TryGetValue("best_spot_cny_hr", out sObj)) LgTryParseDecimal(sObj, out spot);
      if (row.TryGetValue("best_ondemand_cny_hr", out oObj)) LgTryParseDecimal(oObj, out od);
      decimal best = 0m;
      if (spot > 0m && od > 0m) best = spot < od ? spot : od;
      else if (spot > 0m) best = spot;
      else if (od > 0m) best = od;
      if (string.IsNullOrEmpty(gpu) || vramGb <= 0 || best <= 0m) continue;
      string provider = Clean(LgGetDictString(row, "best_provider"), 32);
      LgUpsertGpuSku(map, gpu, vramGb, LgNormalizeDecimal(best, 2), provider);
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
      string gpu = Clean(LgGetDictString(row, "gpu"), 40);
      int vramGb = row.ContainsKey("vram_gb") ? LgParseInt(row["vram_gb"], 0) : 0;
      decimal cnyHr = 0m;
      object pObj;
      if (!row.TryGetValue("cny_hr", out pObj) || !LgTryParseDecimal(pObj, out cnyHr) || cnyHr <= 0m) continue;
      if (string.IsNullOrEmpty(gpu) || vramGb <= 0) continue;
      string provider = Clean(LgGetDictString(row, "provider"), 32);
      LgUpsertGpuSku(map, gpu, vramGb, LgNormalizeDecimal(cnyHr, 2), provider);
     }
    }
   }
  } catch (Exception) {
   map.Clear();
  }
  return new List<LocalGgufGpuSku>(map.Values);
 }

 static void LgUpsertGpuSku(Dictionary<string, LocalGgufGpuSku> map, string gpu, int vramGb, decimal cnyHr, string provider) {
  if (string.IsNullOrEmpty(gpu) || vramGb <= 0 || cnyHr <= 0m) return;
  LocalGgufGpuSku cur;
  if (!map.TryGetValue(gpu, out cur)) {
   map[gpu] = new LocalGgufGpuSku { Gpu = gpu, VramGb = vramGb, MinCnyHr = cnyHr, Provider = provider ?? "" };
   return;
  }
  if (cnyHr < cur.MinCnyHr) {
   cur.MinCnyHr = cnyHr;
   if (!string.IsNullOrEmpty(provider)) cur.Provider = provider;
   if (vramGb > cur.VramGb) cur.VramGb = vramGb;
  }
 }

 static LocalGgufGpuMatch MatchBestGpuForVram(List<LocalGgufGpuSku> skus, int neededVramGb) {
  if (neededVramGb <= 0) neededVramGb = 8;
  LocalGgufGpuMatch best = null;

  if (skus != null && skus.Count > 0) {
   for (int i = 0; i < skus.Count; i++) {
    var sku = skus[i];
    if (sku == null || sku.VramGb <= 0 || sku.MinCnyHr <= 0m) continue;
    int chosenCards = 0;
    for (int c = 0; c < lgGpuCardCounts.Length; c++) {
     int n = lgGpuCardCounts[c];
     if ((long)n * sku.VramGb >= neededVramGb) {
      chosenCards = n;
      break;
     }
    }
    if (chosenCards <= 0) continue;

    decimal totalCost = LgNormalizeDecimal(sku.MinCnyHr * chosenCards, 2);
    int totalVram = chosenCards * sku.VramGb;
    string setup = chosenCards.ToString(CultureInfo.InvariantCulture) + "x " + sku.Gpu;
    if (!string.IsNullOrEmpty(sku.Provider)) {
     setup = setup + " (" + sku.Provider + ")";
    }

    var cand = new LocalGgufGpuMatch {
     Setup = Clean(setup, 44),
     TotalCnyHr = totalCost,
     Cards = chosenCards,
     TotalVramGb = totalVram
    };

    if (best == null
     || cand.TotalCnyHr < best.TotalCnyHr
     || (cand.TotalCnyHr == best.TotalCnyHr && cand.Cards < best.Cards)
     || (cand.TotalCnyHr == best.TotalCnyHr && cand.Cards == best.Cards && cand.TotalVramGb > best.TotalVramGb)) {
     best = cand;
    }
   }
  }

  if (best != null) return best;

  if (neededVramGb <= 24) return new LocalGgufGpuMatch { Setup = "1x 24GB GPU", TotalCnyHr = 0m, Cards = 1, TotalVramGb = 24 };
  if (neededVramGb <= 48) return new LocalGgufGpuMatch { Setup = "1x 48GB GPU", TotalCnyHr = 0m, Cards = 1, TotalVramGb = 48 };
  if (neededVramGb <= 80) return new LocalGgufGpuMatch { Setup = "1x 80GB GPU", TotalCnyHr = 0m, Cards = 1, TotalVramGb = 80 };
  int cards = (neededVramGb + 79) / 80;
  int pow2 = 2;
  while (pow2 < cards && pow2 < 32) pow2 *= 2;
  return new LocalGgufGpuMatch {
   Setup = pow2.ToString(CultureInfo.InvariantCulture) + "x 80GB GPU",
   TotalCnyHr = 0m,
   Cards = pow2,
   TotalVramGb = pow2 * 80
  };
 }

 static List<LocalGgufCandidate> ParseHfGgufList(string raw, bool isTrending, out bool ok, out int rawCount) {
  var list = new List<LocalGgufCandidate>();
  ok = false;
  rawCount = 0;
  if (string.IsNullOrWhiteSpace(raw) || !IsLikelyValidJson(raw)) return list;

  try {
   var arr = Codec().DeserializeObject(raw) as IList;
   if (arr == null || arr.Count == 0) return list;

   var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   for (int i = 0; i < arr.Count; i++) {
    var row = arr[i] as Dictionary<string, object>;
    if (row == null) continue;

    object privObj;
    if (row.TryGetValue("private", out privObj) && privObj is bool && (bool)privObj) continue;

    string id = LgGetDictString(row, "id").Trim();
    if (string.IsNullOrEmpty(id)) id = LgGetDictString(row, "modelId").Trim();
    if (!LgIsSafeRepoId(id)) continue;
    if (!seen.Add(id)) continue;

    Uri modelUri;
    string url = LocalGgufRepoBaseUrl + id;
    if (!Uri.TryCreate(url, UriKind.Absolute, out modelUri) || !IsSafeHttpsUri(modelUri)) continue;

    var tagsBuilder = new StringBuilder();
    object tagsObj;
    if (row.TryGetValue("tags", out tagsObj)) {
     var tagsList = tagsObj as IList;
     if (tagsList != null) {
      for (int t = 0; t < tagsList.Count && t < 24; t++) {
       string ts = Convert.ToString(tagsList[t], CultureInfo.InvariantCulture);
       if (!string.IsNullOrEmpty(ts)) {
        if (tagsBuilder.Length > 0) tagsBuilder.Append(' ');
        tagsBuilder.Append(ts);
       }
      }
     }
    }

    int vramHintGb;
    decimal paramsB = ExtractGgufParamsB(id, tagsBuilder.ToString(), out vramHintGb);
    int estVram = EstimateGgufQ4VramGb(paramsB, vramHintGb);

    int likes = row.ContainsKey("likes") ? Math.Max(0, LgParseInt(row["likes"], 0)) : 0;
    long downloads = row.ContainsKey("downloads") ? Math.Max(0L, LgParseLong(row["downloads"], 0L)) : 0L;
    double trendingScore = row.ContainsKey("trendingScore") ? Math.Max(0.0, LgParseDouble(row["trendingScore"], 0.0)) : 0.0;

    string lastMod = LgGetDictString(row, "lastModified");
    if (string.IsNullOrWhiteSpace(lastMod)) lastMod = LgGetDictString(row, "createdAt");
    lastMod = LgNormalizeIsoTimestamp(lastMod);

    list.Add(new LocalGgufCandidate {
     Id = id,
     Name = BuildGgufDisplayName(id),
     Vendor = InferGgufVendor(id),
     ParamsB = paramsB,
     EstQ4VramGb = estVram,
     Likes = likes,
     Downloads = downloads,
     TrendingScore = trendingScore,
     LastModified = lastMod,
     Url = modelUri.AbsoluteUri,
     FromTrending = isTrending,
     FromLikes = !isTrending,
     FromCache = false,
     TrendingRank = isTrending ? i : 999,
     LikesRank = !isTrending ? i : 999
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

 static List<LocalGgufCandidate> ParseExistingLocalGgufCache(string existingCacheRaw) {
  var list = new List<LocalGgufCandidate>();
  if (string.IsNullOrWhiteSpace(existingCacheRaw) || !IsLikelyValidJson(existingCacheRaw)) return list;
  try {
   var parsed = Codec().Deserialize<LocalGgufRadarPayload>(existingCacheRaw);
   if (parsed == null || parsed.items == null) return list;
   for (int i = 0; i < parsed.items.Count; i++) {
    var it = parsed.items[i];
    if (it == null || !LgIsSafeRepoId(it.id)) continue;
    Uri u;
    string url = !string.IsNullOrWhiteSpace(it.url) ? it.url.Trim() : (LocalGgufRepoBaseUrl + it.id.Trim());
    if (!Uri.TryCreate(url, UriKind.Absolute, out u) || !IsSafeHttpsUri(u)) continue;
    int vramHint;
    decimal paramsB = it.params_b > 0m ? LgNormalizeDecimal(it.params_b, 2) : ExtractGgufParamsB(it.id, "", out vramHint);
    int estVram = it.est_q4_vram_gb > 0 ? it.est_q4_vram_gb : EstimateGgufQ4VramGb(paramsB, 0);
    list.Add(new LocalGgufCandidate {
     Id = it.id.Trim(),
     Name = string.IsNullOrWhiteSpace(it.name) ? BuildGgufDisplayName(it.id.Trim()) : Clean(it.name, 68),
     Vendor = string.IsNullOrWhiteSpace(it.vendor) ? InferGgufVendor(it.id.Trim()) : Clean(it.vendor, 28),
     ParamsB = paramsB,
     EstQ4VramGb = estVram,
     Likes = Math.Max(0, it.likes),
     Downloads = Math.Max(0L, it.downloads),
     TrendingScore = 0.0,
     LastModified = LgNormalizeIsoTimestamp(it.last_modified),
     Url = u.AbsoluteUri,
     FromTrending = false,
     FromLikes = false,
     FromCache = true,
     TrendingRank = 999,
     LikesRank = 999
    });
   }
  } catch (Exception) {
   list.Clear();
  }
  return list;
 }

 static void MergeGgufCandidate(Dictionary<string, LocalGgufCandidate> byId, LocalGgufCandidate c) {
  if (c == null || string.IsNullOrEmpty(c.Id)) return;
  LocalGgufCandidate cur;
  if (!byId.TryGetValue(c.Id, out cur)) {
   byId[c.Id] = c;
   return;
  }
  if (c.FromTrending) {
   cur.FromTrending = true;
   if (c.TrendingRank < cur.TrendingRank) cur.TrendingRank = c.TrendingRank;
   if (c.TrendingScore > cur.TrendingScore) cur.TrendingScore = c.TrendingScore;
  }
  if (c.FromLikes) {
   cur.FromLikes = true;
   if (c.LikesRank < cur.LikesRank) cur.LikesRank = c.LikesRank;
  }
  if (c.Likes > cur.Likes) cur.Likes = c.Likes;
  if (c.Downloads > cur.Downloads) cur.Downloads = c.Downloads;
  if (cur.ParamsB <= 0m && c.ParamsB > 0m) {
   cur.ParamsB = c.ParamsB;
   cur.EstQ4VramGb = c.EstQ4VramGb;
  }
  if (string.IsNullOrEmpty(cur.LastModified) && !string.IsNullOrEmpty(c.LastModified)) {
   cur.LastModified = c.LastModified;
  }
  if (!c.FromCache) cur.FromCache = false;
 }

 static double ComputeGgufRankScore(LocalGgufCandidate c) {
  double score = 0.0;
  if (c.FromTrending) {
   score += 4200.0 + Math.Max(0.0, (25 - c.TrendingRank) * 140.0) + c.TrendingScore * 6.0;
  }
  if (c.FromLikes) {
   score += 3200.0 + Math.Max(0.0, (25 - c.LikesRank) * 110.0);
  }
  score += c.Likes * 0.9;
  if (c.Downloads > 0) {
   score += Math.Log10((double)c.Downloads + 1.0) * 180.0;
  }
  if (c.FromCache && !c.FromTrending && !c.FromLikes) {
   score *= 0.35;
  }
  return score;
 }

 static int CompareGgufCandidates(LocalGgufCandidate a, LocalGgufCandidate b) {
  double sa = ComputeGgufRankScore(a);
  double sb = ComputeGgufRankScore(b);
  int c = sb.CompareTo(sa);
  if (c != 0) return c;
  c = b.Likes.CompareTo(a.Likes);
  if (c != 0) return c;
  c = b.Downloads.CompareTo(a.Downloads);
  if (c != 0) return c;
  return StringComparer.OrdinalIgnoreCase.Compare(a.Id ?? "", b.Id ?? "");
 }

 internal static string BuildLocalGgufRadarJson(
  string hfTrendingRaw,
  string hfLikesRaw,
  string gpuPricesRaw,
  string existingCacheRaw) {
  bool trendingOk;
  int trendingCount;
  var trendingList = ParseHfGgufList(hfTrendingRaw, true, out trendingOk, out trendingCount);

  bool likesOk;
  int likesCount;
  var likesList = ParseHfGgufList(hfLikesRaw, false, out likesOk, out likesCount);

  // If both live HuggingFace endpoints fail, return null so valid existing cache is preserved.
  if (!trendingOk && !likesOk) {
   return null;
  }

  var gpuSkus = ParseGgufGpuSkus(gpuPricesRaw);
  var byId = new Dictionary<string, LocalGgufCandidate>(64, StringComparer.OrdinalIgnoreCase);

  if (trendingOk) {
   for (int i = 0; i < trendingList.Count; i++) MergeGgufCandidate(byId, trendingList[i]);
  }
  if (likesOk) {
   for (int i = 0; i < likesList.Count; i++) MergeGgufCandidate(byId, likesList[i]);
  }

  // Single-source failure fallback: backfill remaining slots from existing cache without overriding live hits.
  if (!trendingOk || !likesOk) {
   var cachedList = ParseExistingLocalGgufCache(existingCacheRaw);
   for (int i = 0; i < cachedList.Count; i++) {
    if (!byId.ContainsKey(cachedList[i].Id)) {
     MergeGgufCandidate(byId, cachedList[i]);
    }
   }
  }

  var merged = new List<LocalGgufCandidate>(byId.Values);
  merged.Sort(CompareGgufCandidates);
  if (merged.Count > LocalGgufMaxItems) {
   merged.RemoveRange(LocalGgufMaxItems, merged.Count - LocalGgufMaxItems);
  }

  var items = new List<LocalGgufModelItem>(merged.Count);
  for (int i = 0; i < merged.Count; i++) {
   var c = merged[i];
   var gpuMatch = MatchBestGpuForVram(gpuSkus, c.EstQ4VramGb);
   items.Add(new LocalGgufModelItem {
    id = c.Id,
    name = c.Name,
    vendor = c.Vendor,
    params_b = c.ParamsB,
    est_q4_vram_gb = c.EstQ4VramGb,
    likes = c.Likes,
    downloads = c.Downloads,
    last_modified = c.LastModified ?? "",
    rec_gpu_setup = gpuMatch.Setup,
    min_gpu_cny_hr = gpuMatch.TotalCnyHr,
    ollama_cmd = "ollama run hf.co/" + c.Id,
    llamacpp_cmd = "llama-cli -hf " + c.Id,
    url = c.Url
   });
  }

  if (items.Count == 0) return null;

  var sources = new Dictionary<string, LocalGgufSourceStatus>(2, StringComparer.Ordinal);
  sources["hf_trending"] = new LocalGgufSourceStatus { ok = trendingOk, count = trendingCount };
  sources["hf_likes"] = new LocalGgufSourceStatus { ok = likesOk, count = likesCount };

  var payload = new LocalGgufRadarPayload {
   updated_at = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
   sources = sources,
   items = items
  };

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  if (utf8NoBom.GetByteCount(serialized) > LocalGgufMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].name = Clean(payload.items[i].name, 42);
    payload.items[i].rec_gpu_setup = Clean(payload.items[i].rec_gpu_setup, 28);
   }
   serialized = Codec().Serialize(payload);
  }

  while (utf8NoBom.GetByteCount(serialized) > LocalGgufMaxPayloadBytes && payload.items.Count > 1) {
   payload.items.RemoveAt(payload.items.Count - 1);
   serialized = Codec().Serialize(payload);
  }

  return serialized;
 }

 static async Task<string> FetchLocalGgufEndpointAsync(HttpClient primary, HttpClient fallback, string url) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(LocalGgufSourceTimeoutSeconds))) {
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
        attemptCts.CancelAfter(TimeSpan.FromSeconds(LocalGgufPrimaryAttemptSeconds));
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

 static string ReadLocalGgufOptionalFile(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   string content = File.ReadAllText(path, Encoding.UTF8);
   return IsLikelyValidJson(content) ? content : null;
  } catch (Exception) {
   return null;
  }
 }

 internal static async Task<string> BuildLocalGgufRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  string gpuPricesRaw = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = ReadLocalGgufOptionalFile(Path.Combine(cacheDir, "live-local-gguf.json"));
   gpuPricesRaw = ReadLocalGgufOptionalFile(Path.Combine(cacheDir, "live-gpu-prices.json"));
  }

  var trendingTask = FetchLocalGgufEndpointAsync(primary, fallback, LocalGgufTrendingUrl);
  var likesTask = FetchLocalGgufEndpointAsync(primary, fallback, LocalGgufLikesUrl);
  await Task.WhenAll(trendingTask, likesTask);

  string trendingRaw = trendingTask.Result;
  string likesRaw = likesTask.Result;

  return await Task.Run(() => BuildLocalGgufRadarJson(trendingRaw, likesRaw, gpuPricesRaw, existingRaw));
 }

 internal static void SaveLocalGgufRadarCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid local GGUF radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > LocalGgufMaxPayloadBytes) {
   throw new InvalidDataException("Local GGUF radar cache exceeds 28 KB limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  string livePath = Path.Combine(cacheDir, "live-local-gguf.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncLocalGgufRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-local-gguf.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, LocalGgufRadarTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["local-gguf.jsonState"] = "ok";
    data["local-gguf.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm");
   }
   return;
  }

  try {
   string payload = await BuildLocalGgufRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > LocalGgufMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["local-gguf.jsonState"] = "error"; }
    }
    return;
   }
   SaveLiveCache("local-gguf.json", payload);
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["local-gguf.jsonState"] = "error"; }
   }
  }
 }
}
