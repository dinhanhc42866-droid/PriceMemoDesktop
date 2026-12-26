using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

partial class PriceMemoLive {
 internal static readonly TimeSpan GpuRadarTtl = TimeSpan.FromMinutes(180);

 const string HundredthRunPricesUrl = "https://hundredthrun-compute-desk.pages.dev/api/v1/prices.json";
 const string RunPodGraphQlUrl = "https://api.runpod.io/graphql";
 const string RunPodGraphQlBody = "{\"query\":\"query { gpuTypes { id displayName memoryInGb securePrice communityPrice lowestPrice(input: { gpuCount: 1 }) { minimumBidPrice uninterruptablePrice stockStatus } } }\"}";
 const string RunPodOfferUrl = "https://www.runpod.io/console/gpu-cloud";
 const string VastAiBundlesBaseUrl = "https://cloud.vast.ai/api/v0/bundles/?q=";
 const string VastAiOfferUrl = "https://cloud.vast.ai/create/";

 const decimal GpuRadarFallbackUsdCny = 7.25m;
 const decimal GpuRadarMinUsdHr = 0.0001m;
 const decimal GpuRadarMaxUsdHr = 50.0m;
 const decimal VastAiMinReliability = 0.98m;
 const int GpuRadarMaxOffers = 140;
 const int GpuRadarMaxPayloadBytes = 48 * 1024;
 const int GpuRadarSourceTimeoutSeconds = 12;
 const int GpuRadarVastConcurrency = 3;

 static readonly TimeSpan GpuRegexTimeout = TimeSpan.FromMilliseconds(500);

 static readonly Regex grUsdCnyHeadRegex = new Regex(@"""usd_cny""\s*:\s*([0-9]+(?:\.[0-9]+)?)", RegexOptions.Compiled, GpuRegexTimeout);
 static readonly Regex grB200Regex = new Regex(@"(?i)(?<![a-z0-9])b200(?![a-z0-9])", RegexOptions.Compiled, GpuRegexTimeout);
 static readonly Regex grH200Regex = new Regex(@"(?i)(?<![a-z0-9])h200(?![a-z0-9])", RegexOptions.Compiled, GpuRegexTimeout);
 static readonly Regex grH100Regex = new Regex(@"(?i)(?<![a-z0-9])h100(?![a-z0-9])", RegexOptions.Compiled, GpuRegexTimeout);
 static readonly Regex grH800Regex = new Regex(@"(?i)(?<![a-z0-9])h800(?![a-z0-9])", RegexOptions.Compiled, GpuRegexTimeout);
 static readonly Regex grA100Regex = new Regex(@"(?i)(?<![a-z0-9])a100(?![a-z0-9])", RegexOptions.Compiled, GpuRegexTimeout);
 static readonly Regex grA800Regex = new Regex(@"(?i)(?<![a-z0-9])a800(?![a-z0-9])", RegexOptions.Compiled, GpuRegexTimeout);
 static readonly Regex grL40sRegex = new Regex(@"(?i)(?<![a-z0-9])l40s(?![a-z0-9])", RegexOptions.Compiled, GpuRegexTimeout);
 static readonly Regex grL20Regex = new Regex(@"(?i)(?<![a-z0-9])l20(?![a-z0-9])", RegexOptions.Compiled, GpuRegexTimeout);
 static readonly Regex grA6000Regex = new Regex(@"(?i)(?<![a-z0-9])a6000(?![a-z0-9])", RegexOptions.Compiled, GpuRegexTimeout);
 static readonly Regex grRtx5090Regex = new Regex(@"(?i)(?<![a-z0-9])5090(?![a-z0-9])", RegexOptions.Compiled, GpuRegexTimeout);
 static readonly Regex grRtx4090dRegex = new Regex(@"(?i)(?<![a-z0-9])4090\s*d(?![a-z0-9])", RegexOptions.Compiled, GpuRegexTimeout);
 static readonly Regex grRtx4090Regex = new Regex(@"(?i)(?<![a-z0-9])4090(?![a-z0-9])", RegexOptions.Compiled, GpuRegexTimeout);
 static readonly Regex grRtx3090Regex = new Regex(@"(?i)(?<![a-z0-9])3090(?!\s*ti)(?![a-z0-9])", RegexOptions.Compiled, GpuRegexTimeout);
 static readonly Regex grA10gL4Regex = new Regex(@"(?i)(?<![a-z0-9])(a10g|l4)(?![a-z0-9])", RegexOptions.Compiled, GpuRegexTimeout);
 static readonly Regex grT4Regex = new Regex(@"(?i)(?<![a-z0-9])t4(?![a-z0-9])", RegexOptions.Compiled, GpuRegexTimeout);
 static readonly Regex grVram40Regex = new Regex(@"(?i)(?<![0-9])40\s*g(b)?(?![0-9])", RegexOptions.Compiled, GpuRegexTimeout);

 public sealed class GpuRadarSourceStatus {
  public bool ok { get; set; }
  public int count { get; set; }
 }

 public sealed class GpuRadarSummaryItem {
  public string gpu { get; set; }
  public int vram_gb { get; set; }
  public decimal best_spot_cny_hr { get; set; }
  public decimal best_ondemand_cny_hr { get; set; }
  public string best_provider { get; set; }
  public int offer_count { get; set; }
 }

 public sealed class GpuRadarOffer {
  public string gpu { get; set; }
  public string raw_name { get; set; }
  public int vram_gb { get; set; }
  public string provider { get; set; }
  public string region { get; set; }
  public string billing { get; set; }
  public decimal usd_hr { get; set; }
  public decimal cny_hr { get; set; }
  public string stock { get; set; }
  public string url { get; set; }
  public string note { get; set; }
 }

 public sealed class GpuRadarPayload {
  public string updated_at { get; set; }
  public decimal usd_cny { get; set; }
  public Dictionary<string, GpuRadarSourceStatus> sources { get; set; }
  public List<GpuRadarSummaryItem> summary_by_gpu { get; set; }
  public List<GpuRadarOffer> offers { get; set; }
 }

 sealed class GpuTierSpec {
  public string Name;
  public int VramGb;
  public int Priority;
  public GpuTierSpec(string name, int vramGb, int priority) {
   Name = name;
   VramGb = vramGb;
   Priority = priority;
  }
 }

 sealed class GpuOfferCandidate {
  public GpuRadarOffer Offer;
  public string SourceKey;
  public int SourceFreshnessRank;
  public int TierPriority;
 }

 sealed class CnGpuBaselineSpec {
  public string Provider;
  public string Url;
  public string GpuTier;
  public string RawName;
  public string Billing;
  public decimal CnyHr;
  public string Stock;
  public string Note;
  public CnGpuBaselineSpec(
   string provider,
   string url,
   string gpuTier,
   string rawName,
   string billing,
   decimal cnyHr,
   string stock,
   string note) {
   Provider = provider;
   Url = url;
   GpuTier = gpuTier;
   RawName = rawName;
   Billing = billing;
   CnyHr = cnyHr;
   Stock = stock;
   Note = note;
  }
 }

 static readonly GpuTierSpec[] grCanonicalTiers = {
  new GpuTierSpec("B200 180GB", 180, 1),
  new GpuTierSpec("H200 141GB", 141, 2),
  new GpuTierSpec("H100 80GB", 80, 3),
  new GpuTierSpec("H800 80GB", 80, 4),
  new GpuTierSpec("A100 80GB", 80, 5),
  new GpuTierSpec("A800 80GB", 80, 6),
  new GpuTierSpec("A100 40GB", 40, 7),
  new GpuTierSpec("L40S 48GB", 48, 8),
  new GpuTierSpec("L20 48GB", 48, 9),
  new GpuTierSpec("A6000 48GB", 48, 10),
  new GpuTierSpec("RTX 5090 32GB", 32, 11),
  new GpuTierSpec("RTX 4090 24GB", 24, 12),
  new GpuTierSpec("RTX 4090D 24GB", 24, 13),
  new GpuTierSpec("RTX 3090 24GB", 24, 14),
  new GpuTierSpec("A10G/L4 24GB", 24, 15),
  new GpuTierSpec("T4 16GB", 16, 16)
 };

 static readonly Dictionary<string, GpuTierSpec> grTierByName = BuildGpuTierMap();

 static readonly string[] grVastQueryPayloads = {
  "{\"rentable\":{\"eq\":true},\"verified\":{\"eq\":true},\"num_gpus\":{\"eq\":1},\"gpu_name\":{\"eq\":\"H100 SXM\"},\"reliability2\":{\"gte\":0.98},\"order\":[[\"dph_total\",\"asc\"]],\"limit\":6}",
  "{\"rentable\":{\"eq\":true},\"verified\":{\"eq\":true},\"num_gpus\":{\"eq\":1},\"gpu_name\":{\"eq\":\"H100 NVL\"},\"reliability2\":{\"gte\":0.98},\"order\":[[\"dph_total\",\"asc\"]],\"limit\":6}",
  "{\"rentable\":{\"eq\":true},\"verified\":{\"eq\":true},\"num_gpus\":{\"eq\":1},\"gpu_name\":{\"eq\":\"H200\"},\"reliability2\":{\"gte\":0.98},\"order\":[[\"dph_total\",\"asc\"]],\"limit\":6}",
  "{\"rentable\":{\"eq\":true},\"verified\":{\"eq\":true},\"num_gpus\":{\"eq\":1},\"gpu_name\":{\"eq\":\"B200\"},\"reliability2\":{\"gte\":0.98},\"order\":[[\"dph_total\",\"asc\"]],\"limit\":4}",
  "{\"rentable\":{\"eq\":true},\"verified\":{\"eq\":true},\"num_gpus\":{\"eq\":1},\"gpu_name\":{\"in\":[\"A100 SXM4\",\"A100 PCIE\"]},\"gpu_ram\":{\"gte\":75000},\"reliability2\":{\"gte\":0.98},\"order\":[[\"dph_total\",\"asc\"]],\"limit\":10}",
  "{\"rentable\":{\"eq\":true},\"verified\":{\"eq\":true},\"num_gpus\":{\"eq\":1},\"gpu_name\":{\"in\":[\"A100 SXM4\",\"A100 PCIE\"]},\"gpu_ram\":{\"lt\":65000},\"reliability2\":{\"gte\":0.98},\"order\":[[\"dph_total\",\"asc\"]],\"limit\":10}",
  "{\"rentable\":{\"eq\":true},\"verified\":{\"eq\":true},\"num_gpus\":{\"eq\":1},\"gpu_name\":{\"eq\":\"L40S\"},\"reliability2\":{\"gte\":0.98},\"order\":[[\"dph_total\",\"asc\"]],\"limit\":6}",
  "{\"rentable\":{\"eq\":true},\"verified\":{\"eq\":true},\"num_gpus\":{\"eq\":1},\"gpu_name\":{\"eq\":\"RTX A6000\"},\"reliability2\":{\"gte\":0.98},\"order\":[[\"dph_total\",\"asc\"]],\"limit\":6}",
  "{\"rentable\":{\"eq\":true},\"verified\":{\"eq\":true},\"num_gpus\":{\"eq\":1},\"gpu_name\":{\"eq\":\"RTX 5090\"},\"reliability2\":{\"gte\":0.98},\"order\":[[\"dph_total\",\"asc\"]],\"limit\":6}",
  "{\"rentable\":{\"eq\":true},\"verified\":{\"eq\":true},\"num_gpus\":{\"eq\":1},\"gpu_name\":{\"eq\":\"RTX 4090\"},\"reliability2\":{\"gte\":0.98},\"order\":[[\"dph_total\",\"asc\"]],\"limit\":6}",
  "{\"rentable\":{\"eq\":true},\"verified\":{\"eq\":true},\"num_gpus\":{\"eq\":1},\"gpu_name\":{\"eq\":\"RTX 3090\"},\"reliability2\":{\"gte\":0.98},\"order\":[[\"dph_total\",\"asc\"]],\"limit\":6}",
  "{\"rentable\":{\"eq\":true},\"verified\":{\"eq\":true},\"num_gpus\":{\"eq\":1},\"gpu_name\":{\"eq\":\"L4\"},\"reliability2\":{\"gte\":0.98},\"order\":[[\"dph_total\",\"asc\"]],\"limit\":4}"
 };

 static readonly CnGpuBaselineSpec[] grCnBaselines = {
  new CnGpuBaselineSpec("AutoDL 算力云", "https://www.autodl.com/market/list", "RTX 4090D 24GB", "RTX 4090D 24GB", "on_demand", 1.88m, "国内现货", "国内直连基准 · AutoDL 按量参考"),
  new CnGpuBaselineSpec("AutoDL 算力云", "https://www.autodl.com/market/list", "RTX 4090D 24GB", "RTX 4090D 24GB", "spot", 1.38m, "闲时/竞价", "国内直连基准 · AutoDL 竞价参考"),
  new CnGpuBaselineSpec("AutoDL 算力云", "https://www.autodl.com/market/list", "RTX 4090 24GB", "RTX 4090 24GB", "on_demand", 2.18m, "国内现货", "国内直连基准 · AutoDL 按量参考"),
  new CnGpuBaselineSpec("AutoDL 算力云", "https://www.autodl.com/market/list", "RTX 4090 24GB", "RTX 4090 24GB", "spot", 1.58m, "闲时/竞价", "国内直连基准 · AutoDL 竞价参考"),
  new CnGpuBaselineSpec("AutoDL 算力云", "https://www.autodl.com/market/list", "RTX 5090 32GB", "RTX 5090 32GB", "on_demand", 3.98m, "国内现货", "国内直连基准 · AutoDL 5090 参考"),
  new CnGpuBaselineSpec("AutoDL 算力云", "https://www.autodl.com/market/list", "L20 48GB", "NVIDIA L20 48GB", "on_demand", 2.88m, "国内现货", "国内直连基准 · AutoDL 48GB 参考"),
  new CnGpuBaselineSpec("AutoDL 算力云", "https://www.autodl.com/market/list", "A800 80GB", "NVIDIA A800 80GB", "on_demand", 7.80m, "国内现货", "国内直连基准 · AutoDL 80GB 参考"),
  new CnGpuBaselineSpec("AutoDL 算力云", "https://www.autodl.com/market/list", "H800 80GB", "NVIDIA H800 80GB", "on_demand", 13.80m, "国内现货", "国内直连基准 · AutoDL 旗舰参考"),
  new CnGpuBaselineSpec("AutoDL 算力云", "https://www.autodl.com/market/list", "RTX 3090 24GB", "RTX 3090 24GB", "on_demand", 1.18m, "国内现货", "国内直连基准 · AutoDL 入门参考"),

  new CnGpuBaselineSpec("仙宫云 XiangongYun", "https://www.xiangongyun.com/", "RTX 4090D 24GB", "RTX 4090D 24GB", "on_demand", 1.68m, "国内现货", "国内直连基准 · 仙宫云秒级按量"),
  new CnGpuBaselineSpec("仙宫云 XiangongYun", "https://www.xiangongyun.com/", "RTX 4090 24GB", "RTX 4090 24GB", "on_demand", 1.98m, "国内现货", "国内直连基准 · 仙宫云秒级按量"),
  new CnGpuBaselineSpec("仙宫云 XiangongYun", "https://www.xiangongyun.com/", "RTX 5090 32GB", "RTX 5090 32GB", "on_demand", 3.68m, "国内现货", "国内直连基准 · 仙宫云 32GB 参考"),
  new CnGpuBaselineSpec("仙宫云 XiangongYun", "https://www.xiangongyun.com/", "L20 48GB", "NVIDIA L20 48GB", "on_demand", 2.58m, "国内现货", "国内直连基准 · 仙宫云 48GB 参考"),
  new CnGpuBaselineSpec("仙宫云 XiangongYun", "https://www.xiangongyun.com/", "A800 80GB", "NVIDIA A800 80GB", "on_demand", 7.20m, "国内现货", "国内直连基准 · 仙宫云 80GB 参考"),
  new CnGpuBaselineSpec("仙宫云 XiangongYun", "https://www.xiangongyun.com/", "H800 80GB", "NVIDIA H800 80GB", "on_demand", 12.90m, "国内现货", "国内直连基准 · 仙宫云旗舰参考"),

  new CnGpuBaselineSpec("矩池云 Matpool", "https://matpool.com/host-market", "RTX 4090D 24GB", "RTX 4090D 24GB", "on_demand", 1.95m, "国内现货", "国内直连基准 · 矩池云算力市场"),
  new CnGpuBaselineSpec("矩池云 Matpool", "https://matpool.com/host-market", "RTX 4090 24GB", "RTX 4090 24GB", "on_demand", 2.28m, "国内现货", "国内直连基准 · 矩池云算力市场"),
  new CnGpuBaselineSpec("矩池云 Matpool", "https://matpool.com/host-market", "RTX 5090 32GB", "RTX 5090 32GB", "on_demand", 4.18m, "国内现货", "国内直连基准 · 矩池云 32GB 参考"),
  new CnGpuBaselineSpec("矩池云 Matpool", "https://matpool.com/host-market", "L20 48GB", "NVIDIA L20 48GB", "on_demand", 2.98m, "国内现货", "国内直连基准 · 矩池云 48GB 参考"),
  new CnGpuBaselineSpec("矩池云 Matpool", "https://matpool.com/host-market", "A800 80GB", "NVIDIA A800 80GB", "on_demand", 8.20m, "国内现货", "国内直连基准 · 矩池云 80GB 参考"),
  new CnGpuBaselineSpec("矩池云 Matpool", "https://matpool.com/host-market", "H800 80GB", "NVIDIA H800 80GB", "on_demand", 14.50m, "国内现货", "国内直连基准 · 矩池云旗舰参考"),
  new CnGpuBaselineSpec("矩池云 Matpool", "https://matpool.com/host-market", "RTX 3090 24GB", "RTX 3090 24GB", "on_demand", 1.28m, "国内现货", "国内直连基准 · 矩池云入门参考")
 };

 static Dictionary<string, GpuTierSpec> BuildGpuTierMap() {
  var map = new Dictionary<string, GpuTierSpec>(StringComparer.OrdinalIgnoreCase);
  for (int i = 0; i < grCanonicalTiers.Length; i++) {
   map[grCanonicalTiers[i].Name] = grCanonicalTiers[i];
  }
  return map;
 }

 static bool SafeRegexIsMatch(Regex regex, string input) {
  if (regex == null || string.IsNullOrEmpty(input)) return false;
  try {
   return regex.IsMatch(input);
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static decimal NormalizeGpuDecimal(decimal value, int decimals) {
  decimal rounded = Math.Round(value, decimals, MidpointRounding.AwayFromZero);
  if (rounded == 0m) return 0m;
  string fmt = decimals == 2 ? "0.##" : "0.####";
  decimal clean;
  if (decimal.TryParse(rounded.ToString(fmt, CultureInfo.InvariantCulture), NumberStyles.Number, CultureInfo.InvariantCulture, out clean)) {
   return clean;
  }
  return rounded;
 }

 static bool TryParseGpuDecimal(object raw, out decimal value) {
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

 static bool TryParseGpuBool(object raw, out bool value) {
  value = false;
  if (raw == null) return false;
  if (raw is bool) {
   value = (bool)raw;
   return true;
  }
  string s = Convert.ToString(raw, CultureInfo.InvariantCulture);
  if (string.IsNullOrWhiteSpace(s)) return false;
  s = s.Trim();
  if (string.Equals(s, "true", StringComparison.OrdinalIgnoreCase) || s == "1") {
   value = true;
   return true;
  }
  if (string.Equals(s, "false", StringComparison.OrdinalIgnoreCase) || s == "0") {
   value = false;
   return true;
  }
  return false;
 }

 static int ParseGpuInt(object raw, int fallback) {
  if (raw == null) return fallback;
  if (raw is int) return (int)raw;
  if (raw is long) {
   long lv = (long)raw;
   if (lv >= int.MinValue && lv <= int.MaxValue) return (int)lv;
   return fallback;
  }
  decimal dv;
  if (TryParseGpuDecimal(raw, out dv)) {
   decimal r = Math.Round(dv, 0, MidpointRounding.AwayFromZero);
   if (r >= int.MinValue && r <= int.MaxValue) return (int)r;
  }
  return fallback;
 }

 static string GetGpuDictString(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return "";
  return Convert.ToString(obj, CultureInfo.InvariantCulture) ?? "";
 }

 static bool TrySanitizeHttpsUrl(string rawUrl, out string safeUrl) {
  safeUrl = null;
  if (string.IsNullOrWhiteSpace(rawUrl)) return false;
  Uri u;
  if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out u)) return false;
  if (!IsSafeHttpsUri(u)) return false;
  safeUrl = u.AbsoluteUri;
  return true;
 }

 static bool TryReadUsdCnyFromFile(string path, out decimal rate) {
  rate = 0m;
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
  try {
   string head;
   using (var sr = new StreamReader(path, Encoding.UTF8)) {
    char[] buf = new char[1024];
    int n = sr.Read(buf, 0, buf.Length);
    head = new string(buf, 0, n);
   }
   try {
    var m = grUsdCnyHeadRegex.Match(head);
    decimal parsed;
    if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)) {
     if (parsed >= 6.0m && parsed <= 8.5m) {
      rate = NormalizeGpuDecimal(parsed, 4);
      return true;
     }
     return false;
    }
   } catch (RegexMatchTimeoutException) { }

   string full = File.ReadAllText(path, Encoding.UTF8);
   if (IsLikelyValidJson(full)) {
    var root = Codec().DeserializeObject(full) as Dictionary<string, object>;
    object rateObj;
    decimal parsedFull;
    if (root != null && root.TryGetValue("usd_cny", out rateObj) && TryParseGpuDecimal(rateObj, out parsedFull)) {
     if (parsedFull >= 6.0m && parsedFull <= 8.5m) {
      rate = NormalizeGpuDecimal(parsedFull, 4);
      return true;
     }
    }
   }
  } catch (Exception) { }
  return false;
 }

 internal static decimal ReadGpuRadarUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return GpuRadarFallbackUsdCny;
  string[] candidates = {
   Path.Combine(cacheDir, "live-sms-prices.json"),
   Path.Combine(cacheDir, "live-model-radar.json")
  };
  for (int i = 0; i < candidates.Length; i++) {
   decimal rate;
   if (TryReadUsdCnyFromFile(candidates[i], out rate)) {
    return rate;
   }
  }
  return GpuRadarFallbackUsdCny;
 }

 internal static bool TryNormalizeGpuTier(string rawName, string variant, int memoryGb, out string canonicalTier, out int canonicalVramGb) {
  canonicalTier = null;
  canonicalVramGb = 0;

  string primary = (rawName ?? "").Trim();
  string extra = (variant ?? "").Trim();
  if (string.IsNullOrEmpty(primary) && string.IsNullOrEmpty(extra)) return false;

  GpuTierSpec directSpec;
  if (grTierByName.TryGetValue(primary, out directSpec)) {
   canonicalTier = directSpec.Name;
   canonicalVramGb = directSpec.VramGb;
   return true;
  }

  string combined = string.IsNullOrEmpty(extra) ? primary : (primary + " " + extra);
  string target = !string.IsNullOrEmpty(primary) ? primary : combined;

  string matchedName = null;
  if (SafeRegexIsMatch(grB200Regex, target)) {
   matchedName = "B200 180GB";
  } else if (SafeRegexIsMatch(grH200Regex, target)) {
   matchedName = "H200 141GB";
  } else if (SafeRegexIsMatch(grH100Regex, target)) {
   matchedName = "H100 80GB";
  } else if (SafeRegexIsMatch(grH800Regex, target)) {
   matchedName = "H800 80GB";
  } else if (SafeRegexIsMatch(grA800Regex, target)) {
   matchedName = "A800 80GB";
  } else if (SafeRegexIsMatch(grA100Regex, target)) {
   bool is40Gb = false;
   if (memoryGb > 0) {
    is40Gb = memoryGb <= 48;
   } else if (SafeRegexIsMatch(grVram40Regex, combined)) {
    is40Gb = true;
   }
   matchedName = is40Gb ? "A100 40GB" : "A100 80GB";
  } else if (SafeRegexIsMatch(grL40sRegex, target)) {
   matchedName = "L40S 48GB";
  } else if (SafeRegexIsMatch(grL20Regex, target)) {
   matchedName = "L20 48GB";
  } else if (SafeRegexIsMatch(grA6000Regex, target)) {
   matchedName = "A6000 48GB";
  } else if (SafeRegexIsMatch(grRtx5090Regex, target)) {
   matchedName = "RTX 5090 32GB";
  } else if (SafeRegexIsMatch(grRtx4090dRegex, target)) {
   matchedName = "RTX 4090D 24GB";
  } else if (SafeRegexIsMatch(grRtx4090Regex, target)) {
   matchedName = "RTX 4090 24GB";
  } else if (SafeRegexIsMatch(grRtx3090Regex, target)) {
   matchedName = "RTX 3090 24GB";
  } else if (SafeRegexIsMatch(grA10gL4Regex, target)) {
   matchedName = "A10G/L4 24GB";
  } else if (SafeRegexIsMatch(grT4Regex, target)) {
   matchedName = "T4 16GB";
  }

  if (matchedName == null) return false;
  GpuTierSpec spec;
  if (!grTierByName.TryGetValue(matchedName, out spec)) return false;
  canonicalTier = spec.Name;
  canonicalVramGb = spec.VramGb;
  return true;
 }

 static int GetGpuTierPriority(string gpuTier) {
  GpuTierSpec spec;
  if (!string.IsNullOrEmpty(gpuTier) && grTierByName.TryGetValue(gpuTier, out spec)) {
   return spec.Priority;
  }
  return 999;
 }

 static bool IsValidGpuUsdPrice(decimal usdHr) {
  return usdHr >= GpuRadarMinUsdHr && usdHr <= GpuRadarMaxUsdHr;
 }

 static GpuOfferCandidate CreateOfferCandidate(
  string canonicalTier,
  int vramGb,
  string rawName,
  string provider,
  string region,
  string billing,
  decimal usdHr,
  decimal cnyHr,
  string stock,
  string url,
  string note,
  string sourceKey,
  int freshnessRank) {
  string safeUrl;
  if (!TrySanitizeHttpsUrl(url, out safeUrl)) return null;
  if (!IsValidGpuUsdPrice(usdHr)) return null;

  string cleanProvider = Clean(provider ?? "", 48);
  if (string.IsNullOrEmpty(cleanProvider)) return null;
  string cleanRaw = Clean(string.IsNullOrWhiteSpace(rawName) ? canonicalTier : rawName, 64);
  string cleanStock = Clean(stock ?? "", 24);
  string cleanNote = Clean(note ?? "", 72);
  string cleanRegion = string.Equals(region, "cn", StringComparison.OrdinalIgnoreCase) ? "cn" : "global";
  string cleanBilling = string.Equals(billing, "spot", StringComparison.OrdinalIgnoreCase) ? "spot" : "on_demand";

  return new GpuOfferCandidate {
   Offer = new GpuRadarOffer {
    gpu = canonicalTier,
    raw_name = cleanRaw,
    vram_gb = vramGb,
    provider = cleanProvider,
    region = cleanRegion,
    billing = cleanBilling,
    usd_hr = NormalizeGpuDecimal(usdHr, 4),
    cny_hr = NormalizeGpuDecimal(cnyHr, 2),
    stock = cleanStock,
    url = safeUrl,
    note = cleanNote
   },
   SourceKey = sourceKey,
   SourceFreshnessRank = freshnessRank,
   TierPriority = GetGpuTierPriority(canonicalTier)
  };
 }

 static List<GpuOfferCandidate> ParseHundredthRunOffers(string raw, decimal usdCny, out int parsedCount, out bool ok) {
  var list = new List<GpuOfferCandidate>();
  parsedCount = 0;
  ok = false;
  if (!IsLikelyValidJson(raw)) return list;

  try {
   var root = Codec().DeserializeObject(raw) as Dictionary<string, object>;
   if (root == null) return list;
   object rowsObj;
   if (!root.TryGetValue("rows", out rowsObj)) return list;
   var rows = rowsObj as IList;
   if (rows == null || rows.Count == 0) return list;

   for (int i = 0; i < rows.Count; i++) {
    var row = rows[i] as Dictionary<string, object>;
    if (row == null) continue;

    string priceType = GetGpuDictString(row, "price_type").Trim().ToLowerInvariant();
    string billing;
    string typeTag;
    if (priceType == "on_demand") {
     billing = "on_demand";
     typeTag = "按量";
    } else if (priceType == "serverless_per_second") {
     billing = "on_demand";
     typeTag = "按秒弹性";
    } else if (priceType == "spot") {
     billing = "spot";
     typeTag = "Spot";
    } else if (priceType == "preemptible") {
     billing = "spot";
     typeTag = "可抢占";
    } else {
     continue;
    }

    object priceObj;
    decimal usdHr;
    if (!row.TryGetValue("price_usd_per_gpu_hr", out priceObj) || !TryParseGpuDecimal(priceObj, out usdHr)) continue;
    if (!IsValidGpuUsdPrice(usdHr)) continue;

    string gpu = GetGpuDictString(row, "gpu").Trim();
    string variant = GetGpuDictString(row, "variant").Trim();
    string canonicalTier;
    int vramGb;
    if (!TryNormalizeGpuTier(gpu, variant, 0, out canonicalTier, out vramGb)) continue;

    string provider = GetGpuDictString(row, "provider").Trim();
    string sourceUrl = GetGpuDictString(row, "source_url").Trim();
    string leadTime = GetGpuDictString(row, "lead_time_class").Trim();
    string dateChecked = GetGpuDictString(row, "date_checked").Trim();

    string rawName = string.IsNullOrEmpty(variant) ? gpu : (gpu + " " + variant);
    string stock = string.Equals(leadTime, "instant_self_serve", StringComparison.OrdinalIgnoreCase) ? "Self-Serve" : "";
    string note = string.IsNullOrEmpty(dateChecked)
     ? ("Hundredth Run · " + typeTag)
     : ("Hundredth Run · " + typeTag + " · " + dateChecked);

    decimal normUsd = NormalizeGpuDecimal(usdHr, 4);
    decimal cnyHr = NormalizeGpuDecimal(normUsd * usdCny, 2);

    var cand = CreateOfferCandidate(
     canonicalTier,
     vramGb,
     rawName,
     provider,
     "global",
     billing,
     normUsd,
     cnyHr,
     stock,
     sourceUrl,
     note,
     "hundredthrun",
     1);
    if (cand != null) {
     list.Add(cand);
     parsedCount++;
    }
   }

   ok = parsedCount > 0;
  } catch (Exception) {
   list.Clear();
   parsedCount = 0;
   ok = false;
  }
  return list;
 }

 static List<GpuOfferCandidate> ParseRunPodOffers(string raw, decimal usdCny, out int parsedCount, out bool ok) {
  var list = new List<GpuOfferCandidate>();
  parsedCount = 0;
  ok = false;
  if (!IsLikelyValidJson(raw)) return list;

  try {
   var root = Codec().DeserializeObject(raw) as Dictionary<string, object>;
   if (root == null) return list;
   object dataObj;
   if (!root.TryGetValue("data", out dataObj)) return list;
   var dataDict = dataObj as Dictionary<string, object>;
   if (dataDict == null) return list;
   object gpuTypesObj;
   if (!dataDict.TryGetValue("gpuTypes", out gpuTypesObj)) return list;
   var gpuTypes = gpuTypesObj as IList;
   if (gpuTypes == null || gpuTypes.Count == 0) return list;

   for (int i = 0; i < gpuTypes.Count; i++) {
    var item = gpuTypes[i] as Dictionary<string, object>;
    if (item == null) continue;

    string id = GetGpuDictString(item, "id").Trim();
    string displayName = GetGpuDictString(item, "displayName").Trim();
    object memObj;
    int memGb = item.TryGetValue("memoryInGb", out memObj) ? ParseGpuInt(memObj, 0) : 0;

    string canonicalTier;
    int vramGb;
    if (!TryNormalizeGpuTier(id, displayName, memGb, out canonicalTier, out vramGb)) {
     if (!TryNormalizeGpuTier(displayName, id, memGb, out canonicalTier, out vramGb)) continue;
    }

    object secObj, comObj, lowObj;
    decimal secPrice = 0m;
    decimal comPrice = 0m;
    bool hasSec = item.TryGetValue("securePrice", out secObj) && TryParseGpuDecimal(secObj, out secPrice) && IsValidGpuUsdPrice(secPrice);
    bool hasCom = item.TryGetValue("communityPrice", out comObj) && TryParseGpuDecimal(comObj, out comPrice) && IsValidGpuUsdPrice(comPrice);

    decimal minBidPrice = 0m;
    decimal unintPrice = 0m;
    bool hasMinBid = false;
    bool hasUnint = false;
    string stockStatus = "";

    var lowDict = item.TryGetValue("lowestPrice", out lowObj) ? (lowObj as Dictionary<string, object>) : null;
    if (lowDict != null) {
     object bidObj, unintObj;
     if (lowDict.TryGetValue("minimumBidPrice", out bidObj) && TryParseGpuDecimal(bidObj, out minBidPrice) && IsValidGpuUsdPrice(minBidPrice)) {
      hasMinBid = true;
     }
     if (lowDict.TryGetValue("uninterruptablePrice", out unintObj) && TryParseGpuDecimal(unintObj, out unintPrice) && IsValidGpuUsdPrice(unintPrice)) {
      hasUnint = true;
     }
     stockStatus = GetGpuDictString(lowDict, "stockStatus").Trim();
    }

    // Filter out RunPod's $0.50 default placeholder on unstocked high-tier community entries.
    if (hasCom && !hasUnint && comPrice == 0.5m && hasSec && secPrice >= 2.0m) {
     hasCom = false;
    }

    decimal bestOnDemand = 0m;
    if (hasUnint) {
     bestOnDemand = unintPrice;
    }
    if (hasCom && (bestOnDemand <= 0m || comPrice < bestOnDemand)) {
     bestOnDemand = comPrice;
    }
    if (hasSec && (bestOnDemand <= 0m || secPrice < bestOnDemand)) {
     bestOnDemand = secPrice;
    }

    string rawLabel = string.IsNullOrEmpty(displayName) ? id : displayName;

    if (IsValidGpuUsdPrice(bestOnDemand)) {
     decimal normUsd = NormalizeGpuDecimal(bestOnDemand, 4);
     decimal cnyHr = NormalizeGpuDecimal(normUsd * usdCny, 2);
     string note;
     if (hasCom && hasSec) {
      note = string.Format(
       CultureInfo.InvariantCulture,
       "RunPod 实时 · 社区 ${0:0.##} / 安全 ${1:0.##}",
       NormalizeGpuDecimal(comPrice, 2),
       NormalizeGpuDecimal(secPrice, 2));
     } else if (hasSec) {
      note = "RunPod 实时 · Secure Cloud";
     } else {
      note = "RunPod 实时 · Community Cloud";
     }
     var cand = CreateOfferCandidate(
      canonicalTier,
      vramGb,
      rawLabel,
      "RunPod",
      "global",
      "on_demand",
      normUsd,
      cnyHr,
      stockStatus,
      RunPodOfferUrl,
      note,
      "runpod",
      3);
     if (cand != null) {
      list.Add(cand);
      parsedCount++;
     }
    }

    if (hasMinBid && (bestOnDemand <= 0m || minBidPrice <= bestOnDemand)) {
     decimal normSpot = NormalizeGpuDecimal(minBidPrice, 4);
     decimal spotCny = NormalizeGpuDecimal(normSpot * usdCny, 2);
     var spotCand = CreateOfferCandidate(
      canonicalTier,
      vramGb,
      rawLabel,
      "RunPod",
      "global",
      "spot",
      normSpot,
      spotCny,
      stockStatus,
      RunPodOfferUrl,
      "RunPod 实时 · 竞价 Spot",
      "runpod",
      3);
     if (spotCand != null) {
      list.Add(spotCand);
      parsedCount++;
     }
    }
   }

   ok = parsedCount > 0;
  } catch (Exception) {
   list.Clear();
   parsedCount = 0;
   ok = false;
  }
  return list;
 }

 static List<GpuOfferCandidate> ParseVastAiOffers(string[] rawPages, decimal usdCny, out int parsedCount, out bool ok) {
  var list = new List<GpuOfferCandidate>();
  parsedCount = 0;
  ok = false;
  if (rawPages == null || rawPages.Length == 0) return list;

  var bestOnDemandByTier = new Dictionary<string, GpuOfferCandidate>(StringComparer.OrdinalIgnoreCase);
  var bestSpotByTier = new Dictionary<string, GpuOfferCandidate>(StringComparer.OrdinalIgnoreCase);
  var hostCountByTier = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
  int validPages = 0;

  for (int p = 0; p < rawPages.Length; p++) {
   string raw = rawPages[p];
   if (!IsLikelyValidJson(raw)) continue;
   try {
    object deserialized = Codec().DeserializeObject(raw);
    IList offers = null;
    var rootDict = deserialized as Dictionary<string, object>;
    if (rootDict != null) {
     object offersObj;
     if (rootDict.TryGetValue("offers", out offersObj)) {
      offers = offersObj as IList;
     }
    } else {
     offers = deserialized as IList;
    }
    if (offers == null) continue;
    validPages++;

    for (int i = 0; i < offers.Count; i++) {
     var row = offers[i] as Dictionary<string, object>;
     if (row == null) continue;

     object rentableObj;
     bool rentable;
     if (row.TryGetValue("rentable", out rentableObj) && TryParseGpuBool(rentableObj, out rentable) && !rentable) {
      continue;
     }

     object numGpusObj;
     if (row.TryGetValue("num_gpus", out numGpusObj) && ParseGpuInt(numGpusObj, 1) != 1) {
      continue;
     }

     object verifiedObj;
     bool verifiedBool;
     if (row.TryGetValue("verified", out verifiedObj) && TryParseGpuBool(verifiedObj, out verifiedBool) && !verifiedBool) {
      continue;
     }
     string verificationStr = GetGpuDictString(row, "verification").Trim();
     if (!string.IsNullOrEmpty(verificationStr)
      && !string.Equals(verificationStr, "verified", StringComparison.OrdinalIgnoreCase)) {
      continue;
     }

     object relObj;
     decimal reliability = 0m;
     bool hasRel = false;
     if (row.TryGetValue("reliability2", out relObj) && TryParseGpuDecimal(relObj, out reliability)) {
      hasRel = true;
     } else if (row.TryGetValue("reliability", out relObj) && TryParseGpuDecimal(relObj, out reliability)) {
      hasRel = true;
     }
     if (!hasRel || reliability < VastAiMinReliability) continue;

     object dphObj;
     decimal dphTotal;
     if (!row.TryGetValue("dph_total", out dphObj) || !TryParseGpuDecimal(dphObj, out dphTotal)) continue;
     if (!IsValidGpuUsdPrice(dphTotal)) continue;

     string gpuName = GetGpuDictString(row, "gpu_name").Trim();
     object ramObj;
     int gpuRamMb = row.TryGetValue("gpu_ram", out ramObj) ? ParseGpuInt(ramObj, 0) : 0;
     int vramGuessGb = gpuRamMb > 0 ? (int)Math.Round(gpuRamMb / 1024.0) : 0;

     string canonicalTier;
     int canonicalVram;
     if (!TryNormalizeGpuTier(gpuName, "", vramGuessGb, out canonicalTier, out canonicalVram)) continue;

     int prevCount;
     hostCountByTier.TryGetValue(canonicalTier, out prevCount);
     hostCountByTier[canonicalTier] = prevCount + 1;

     string geo = Clean(GetGpuDictString(row, "geolocation"), 24);
     string relPct = (reliability * 100m).ToString("0.0", CultureInfo.InvariantCulture) + "%";
     string noteBase = string.IsNullOrEmpty(geo)
      ? ("Vast.ai 实盘 · 可靠性 " + relPct)
      : ("Vast.ai 实盘 · " + relPct + " · " + geo);

     decimal normUsd = NormalizeGpuDecimal(dphTotal, 4);
     decimal cnyHr = NormalizeGpuDecimal(normUsd * usdCny, 2);
     var odCand = CreateOfferCandidate(
      canonicalTier,
      canonicalVram,
      gpuName,
      "Vast.ai",
      "global",
      "on_demand",
      normUsd,
      cnyHr,
      "Available",
      VastAiOfferUrl,
      noteBase,
      "vastai",
      3);
     if (odCand != null) {
      GpuOfferCandidate existingOd;
      if (!bestOnDemandByTier.TryGetValue(canonicalTier, out existingOd) || odCand.Offer.usd_hr < existingOd.Offer.usd_hr) {
       bestOnDemandByTier[canonicalTier] = odCand;
      }
     }

     object bidObj;
     decimal minBid;
     if (row.TryGetValue("min_bid", out bidObj)
      && TryParseGpuDecimal(bidObj, out minBid)
      && IsValidGpuUsdPrice(minBid)
      && minBid < dphTotal
      && minBid >= dphTotal * 0.25m) {
      decimal normBid = NormalizeGpuDecimal(minBid, 4);
      decimal bidCny = NormalizeGpuDecimal(normBid * usdCny, 2);
      var spCand = CreateOfferCandidate(
       canonicalTier,
       canonicalVram,
       gpuName,
       "Vast.ai",
       "global",
       "spot",
       normBid,
       bidCny,
       "Bid",
       VastAiOfferUrl,
       "Vast.ai 实盘 · 竞价底价 · 可靠性 " + relPct,
       "vastai",
       3);
      if (spCand != null) {
       GpuOfferCandidate existingSp;
       if (!bestSpotByTier.TryGetValue(canonicalTier, out existingSp) || spCand.Offer.usd_hr < existingSp.Offer.usd_hr) {
        bestSpotByTier[canonicalTier] = spCand;
       }
      }
     }
    }
   } catch (Exception) { }
  }

  foreach (var kv in bestOnDemandByTier) {
   int cnt;
   if (hostCountByTier.TryGetValue(kv.Key, out cnt) && cnt > 1) {
    kv.Value.Offer.stock = cnt.ToString(CultureInfo.InvariantCulture) + "+ 节点";
   }
   list.Add(kv.Value);
   parsedCount++;
  }

  foreach (var kv in bestSpotByTier) {
   GpuOfferCandidate odRef;
   if (bestOnDemandByTier.TryGetValue(kv.Key, out odRef) && kv.Value.Offer.usd_hr >= odRef.Offer.usd_hr) {
    continue;
   }
   list.Add(kv.Value);
   parsedCount++;
  }

  ok = validPages > 0 && parsedCount > 0;
  return list;
 }

 static List<GpuOfferCandidate> BuildCnBaselineOffers(decimal usdCny) {
  var list = new List<GpuOfferCandidate>(grCnBaselines.Length);
  for (int i = 0; i < grCnBaselines.Length; i++) {
   var spec = grCnBaselines[i];
   GpuTierSpec tier;
   if (!grTierByName.TryGetValue(spec.GpuTier, out tier)) continue;
   decimal cnyHr = NormalizeGpuDecimal(spec.CnyHr, 2);
   decimal usdHr = NormalizeGpuDecimal(cnyHr / usdCny, 4);
   var cand = CreateOfferCandidate(
    tier.Name,
    tier.VramGb,
    spec.RawName,
    spec.Provider,
    "cn",
    spec.Billing,
    usdHr,
    cnyHr,
    spec.Stock,
    spec.Url,
    spec.Note,
    "cn_baseline",
    2);
   if (cand != null) list.Add(cand);
  }
  return list;
 }

 static string ClassifyCachedOfferSource(GpuRadarOffer offer) {
  if (offer == null) return "hundredthrun";
  string region = (offer.region ?? "").Trim();
  string note = offer.note ?? "";
  string provider = (offer.provider ?? "").Trim();

  if (string.Equals(region, "cn", StringComparison.OrdinalIgnoreCase)
   || note.IndexOf("国内直连基准", StringComparison.Ordinal) >= 0) {
   return "cn_baseline";
  }
  if (note.IndexOf("Hundredth Run", StringComparison.OrdinalIgnoreCase) >= 0) {
   return "hundredthrun";
  }
  if (string.Equals(provider, "RunPod", StringComparison.OrdinalIgnoreCase)
   || note.IndexOf("RunPod", StringComparison.OrdinalIgnoreCase) >= 0) {
   return "runpod";
  }
  if (string.Equals(provider, "Vast.ai", StringComparison.OrdinalIgnoreCase)
   || note.IndexOf("Vast.ai", StringComparison.OrdinalIgnoreCase) >= 0) {
   return "vastai";
  }
  return "hundredthrun";
 }

 static GpuRadarPayload TryParseExistingGpuRadarCache(string raw) {
  if (!IsLikelyValidJson(raw)) return null;
  try {
   var parsed = Codec().Deserialize<GpuRadarPayload>(raw);
   if (parsed == null) return null;
   if (parsed.offers == null) parsed.offers = new List<GpuRadarOffer>();
   if (parsed.summary_by_gpu == null) parsed.summary_by_gpu = new List<GpuRadarSummaryItem>();
   return parsed;
  } catch (Exception) {
   return null;
  }
 }

 static List<GpuOfferCandidate> ExtractCachedOffersBySource(GpuRadarPayload existing, string targetSourceKey, decimal usdCny) {
  var list = new List<GpuOfferCandidate>();
  if (existing == null || existing.offers == null || existing.offers.Count == 0) return list;

  for (int i = 0; i < existing.offers.Count; i++) {
   var o = existing.offers[i];
   if (o == null) continue;
   if (!string.Equals(ClassifyCachedOfferSource(o), targetSourceKey, StringComparison.OrdinalIgnoreCase)) continue;

   string canonicalTier;
   int canonicalVram;
   if (!TryNormalizeGpuTier(o.gpu, o.raw_name, o.vram_gb, out canonicalTier, out canonicalVram)) continue;
   if (!IsValidGpuUsdPrice(o.usd_hr)) continue;

   decimal normUsd = NormalizeGpuDecimal(o.usd_hr, 4);
   decimal cnyHr = NormalizeGpuDecimal(normUsd * usdCny, 2);
   var cand = CreateOfferCandidate(
    canonicalTier,
    canonicalVram,
    o.raw_name,
    o.provider,
    o.region,
    o.billing,
    normUsd,
    cnyHr,
    o.stock,
    o.url,
    o.note,
    targetSourceKey,
    0);
   if (cand != null) list.Add(cand);
  }
  return list;
 }

 static List<GpuOfferCandidate> DeduplicateGpuCandidates(List<GpuOfferCandidate> allCandidates) {
  var bestByKey = new Dictionary<string, GpuOfferCandidate>(StringComparer.OrdinalIgnoreCase);
  for (int i = 0; i < allCandidates.Count; i++) {
   var cand = allCandidates[i];
   if (cand == null || cand.Offer == null) continue;
   string key = cand.Offer.provider + "|" + cand.Offer.gpu + "|" + cand.Offer.billing;
   GpuOfferCandidate existing;
   if (!bestByKey.TryGetValue(key, out existing)) {
    bestByKey[key] = cand;
    continue;
   }

   bool replace = false;
   if (cand.Offer.usd_hr < existing.Offer.usd_hr) {
    replace = true;
   } else if (cand.Offer.usd_hr == existing.Offer.usd_hr) {
    if (cand.SourceFreshnessRank > existing.SourceFreshnessRank) {
     replace = true;
    } else if (cand.SourceFreshnessRank == existing.SourceFreshnessRank
     && string.IsNullOrEmpty(existing.Offer.stock)
     && !string.IsNullOrEmpty(cand.Offer.stock)) {
     replace = true;
    }
   }

   if (replace) {
    bestByKey[key] = cand;
   }
  }
  return bestByKey.Values.ToList();
 }

 static int CompareOfferCandidates(GpuOfferCandidate a, GpuOfferCandidate b) {
  int c = a.TierPriority.CompareTo(b.TierPriority);
  if (c != 0) return c;
  c = a.Offer.usd_hr.CompareTo(b.Offer.usd_hr);
  if (c != 0) return c;
  c = StringComparer.Ordinal.Compare(a.Offer.billing, b.Offer.billing);
  if (c != 0) return c;
  return StringComparer.OrdinalIgnoreCase.Compare(a.Offer.provider, b.Offer.provider);
 }

 static List<GpuRadarOffer> SelectBalancedGpuOffers(List<GpuOfferCandidate> deduped, int maxOffers) {
  if (deduped.Count <= maxOffers) {
   deduped.Sort(CompareOfferCandidates);
   var direct = new List<GpuRadarOffer>(deduped.Count);
   for (int i = 0; i < deduped.Count; i++) direct.Add(deduped[i].Offer);
   return direct;
  }

  var byTier = new Dictionary<string, List<GpuOfferCandidate>>(StringComparer.OrdinalIgnoreCase);
  for (int i = 0; i < deduped.Count; i++) {
   var cand = deduped[i];
   List<GpuOfferCandidate> bucket;
   if (!byTier.TryGetValue(cand.Offer.gpu, out bucket)) {
    bucket = new List<GpuOfferCandidate>();
    byTier[cand.Offer.gpu] = bucket;
   }
   bucket.Add(cand);
  }

  var orderedBuckets = byTier.Values.OrderBy(b => b[0].TierPriority).ToList();
  for (int i = 0; i < orderedBuckets.Count; i++) {
   orderedBuckets[i].Sort(delegate(GpuOfferCandidate a, GpuOfferCandidate b) {
    int c = a.Offer.usd_hr.CompareTo(b.Offer.usd_hr);
    if (c != 0) return c;
    return StringComparer.OrdinalIgnoreCase.Compare(a.Offer.provider, b.Offer.provider);
   });
  }

  var selected = new List<GpuOfferCandidate>(maxOffers);
  var pickedSet = new HashSet<GpuOfferCandidate>();

  // Phase 1: protect cheapest on_demand, cheapest spot, and domestic baseline entries per tier.
  for (int i = 0; i < orderedBuckets.Count && selected.Count < maxOffers; i++) {
   var bucket = orderedBuckets[i];
   GpuOfferCandidate bestOd = null;
   GpuOfferCandidate bestSp = null;
   for (int j = 0; j < bucket.Count; j++) {
    var c = bucket[j];
    if (c.Offer.billing == "on_demand" && bestOd == null) bestOd = c;
    if (c.Offer.billing == "spot" && bestSp == null) bestSp = c;
   }
   if (bestOd != null && pickedSet.Add(bestOd) && selected.Count < maxOffers) selected.Add(bestOd);
   if (bestSp != null && pickedSet.Add(bestSp) && selected.Count < maxOffers) selected.Add(bestSp);
   for (int j = 0; j < bucket.Count && selected.Count < maxOffers; j++) {
    if (bucket[j].Offer.region == "cn" && pickedSet.Add(bucket[j])) {
     selected.Add(bucket[j]);
    }
   }
  }

  // Phase 2: round-robin across tiers by ascending price until cap reached.
  var cursors = new int[orderedBuckets.Count];
  bool progressed = true;
  while (selected.Count < maxOffers && progressed) {
   progressed = false;
   for (int i = 0; i < orderedBuckets.Count && selected.Count < maxOffers; i++) {
    var bucket = orderedBuckets[i];
    while (cursors[i] < bucket.Count) {
     var cand = bucket[cursors[i]];
     cursors[i]++;
     if (pickedSet.Add(cand)) {
      selected.Add(cand);
      progressed = true;
      break;
     }
    }
   }
  }

  selected.Sort(CompareOfferCandidates);
  var result = new List<GpuRadarOffer>(selected.Count);
  for (int i = 0; i < selected.Count; i++) result.Add(selected[i].Offer);
  return result;
 }

 static List<GpuRadarSummaryItem> BuildGpuSummary(List<GpuRadarOffer> offers) {
  var groups = new Dictionary<string, List<GpuRadarOffer>>(StringComparer.OrdinalIgnoreCase);
  for (int i = 0; i < offers.Count; i++) {
   var o = offers[i];
   if (o == null || string.IsNullOrEmpty(o.gpu)) continue;
   List<GpuRadarOffer> grp;
   if (!groups.TryGetValue(o.gpu, out grp)) {
    grp = new List<GpuRadarOffer>();
    groups[o.gpu] = grp;
   }
   grp.Add(o);
  }

  var summary = new List<GpuRadarSummaryItem>(groups.Count);
  for (int t = 0; t < grCanonicalTiers.Length; t++) {
   var tier = grCanonicalTiers[t];
   List<GpuRadarOffer> grp;
   if (!groups.TryGetValue(tier.Name, out grp) || grp.Count == 0) continue;

   decimal bestSpot = 0m;
   decimal bestOnDemand = 0m;
   GpuRadarOffer overallBest = null;

   for (int i = 0; i < grp.Count; i++) {
    var o = grp[i];
    if (o.billing == "spot") {
     if (bestSpot == 0m || o.cny_hr < bestSpot) bestSpot = o.cny_hr;
    } else {
     if (bestOnDemand == 0m || o.cny_hr < bestOnDemand) bestOnDemand = o.cny_hr;
    }

    if (overallBest == null
     || o.cny_hr < overallBest.cny_hr
     || (o.cny_hr == overallBest.cny_hr && o.usd_hr < overallBest.usd_hr)
     || (o.cny_hr == overallBest.cny_hr && o.usd_hr == overallBest.usd_hr && o.billing == "on_demand" && overallBest.billing != "on_demand")) {
     overallBest = o;
    }
   }

   summary.Add(new GpuRadarSummaryItem {
    gpu = tier.Name,
    vram_gb = tier.VramGb,
    best_spot_cny_hr = NormalizeGpuDecimal(bestSpot, 2),
    best_ondemand_cny_hr = NormalizeGpuDecimal(bestOnDemand, 2),
    best_provider = overallBest != null ? overallBest.provider : "",
    offer_count = grp.Count
   });
  }
  return summary;
 }

 static bool TrimOneMostExpensiveOffer(List<GpuRadarOffer> offers) {
  if (offers == null || offers.Count <= 1) return false;
  var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
  for (int i = 0; i < offers.Count; i++) {
   int c;
   counts.TryGetValue(offers[i].gpu, out c);
   counts[offers[i].gpu] = c + 1;
  }

  int victimIdx = -1;
  int maxBucket = 0;
  decimal maxPrice = -1m;

  for (int i = 0; i < offers.Count; i++) {
   int bucketCount = counts[offers[i].gpu];
   if (bucketCount <= 1) continue;
   if (bucketCount > maxBucket || (bucketCount == maxBucket && offers[i].usd_hr > maxPrice)) {
    maxBucket = bucketCount;
    maxPrice = offers[i].usd_hr;
    victimIdx = i;
   }
  }

  if (victimIdx < 0) {
   victimIdx = offers.Count - 1;
  }
  offers.RemoveAt(victimIdx);
  return true;
 }

 internal static string BuildGpuRadarJson(
  string hundredthRunRaw,
  string runPodRaw,
  string vastAiRaw,
  string existingCacheRaw,
  decimal usdCny) {
  string[] vastPages = vastAiRaw == null ? null : new string[] { vastAiRaw };
  return BuildGpuRadarJson(hundredthRunRaw, runPodRaw, vastPages, existingCacheRaw, usdCny);
 }

 internal static string BuildGpuRadarJson(
  string hundredthRunRaw,
  string runPodRaw,
  string[] vastAiRaws,
  string existingCacheRaw,
  decimal usdCny) {
  DateTime utcNow = DateTime.UtcNow;
  decimal safeUsdCny = (usdCny >= 6.0m && usdCny <= 8.5m)
   ? NormalizeGpuDecimal(usdCny, 4)
   : GpuRadarFallbackUsdCny;

  int hrParsedCount;
  bool hrOk;
  var hrOffers = ParseHundredthRunOffers(hundredthRunRaw, safeUsdCny, out hrParsedCount, out hrOk);

  int rpParsedCount;
  bool rpOk;
  var rpOffers = ParseRunPodOffers(runPodRaw, safeUsdCny, out rpParsedCount, out rpOk);

  int vastParsedCount;
  bool vastOk;
  var vastOffers = ParseVastAiOffers(vastAiRaws, safeUsdCny, out vastParsedCount, out vastOk);

  // If all remote sources failed, return null to avoid overwriting valid existing cache.
  if (!hrOk && !rpOk && !vastOk) {
   return null;
  }

  GpuRadarPayload existing = TryParseExistingGpuRadarCache(existingCacheRaw);
  var allCandidates = new List<GpuOfferCandidate>(192);

  int hrEffectiveCount = hrParsedCount;
  if (hrOk) {
   allCandidates.AddRange(hrOffers);
  } else if (existing != null) {
   var cachedHr = ExtractCachedOffersBySource(existing, "hundredthrun", safeUsdCny);
   allCandidates.AddRange(cachedHr);
   hrEffectiveCount = cachedHr.Count;
  }

  int rpEffectiveCount = rpParsedCount;
  if (rpOk) {
   allCandidates.AddRange(rpOffers);
  } else if (existing != null) {
   var cachedRp = ExtractCachedOffersBySource(existing, "runpod", safeUsdCny);
   allCandidates.AddRange(cachedRp);
   rpEffectiveCount = cachedRp.Count;
  }

  int vastEffectiveCount = vastParsedCount;
  if (vastOk) {
   allCandidates.AddRange(vastOffers);
  } else if (existing != null) {
   var cachedVast = ExtractCachedOffersBySource(existing, "vastai", safeUsdCny);
   allCandidates.AddRange(cachedVast);
   vastEffectiveCount = cachedVast.Count;
  }

  var cnOffers = BuildCnBaselineOffers(safeUsdCny);
  allCandidates.AddRange(cnOffers);

  var deduped = DeduplicateGpuCandidates(allCandidates);
  var finalOffers = SelectBalancedGpuOffers(deduped, GpuRadarMaxOffers);
  var summary = BuildGpuSummary(finalOffers);

  var sourceMap = new Dictionary<string, GpuRadarSourceStatus>(4, StringComparer.Ordinal);
  sourceMap["hundredthrun"] = new GpuRadarSourceStatus { ok = hrOk, count = hrEffectiveCount };
  sourceMap["runpod"] = new GpuRadarSourceStatus { ok = rpOk, count = rpEffectiveCount };
  sourceMap["vastai"] = new GpuRadarSourceStatus { ok = vastOk, count = vastEffectiveCount };
  sourceMap["cn_baseline"] = new GpuRadarSourceStatus { ok = true, count = cnOffers.Count };

  var payload = new GpuRadarPayload {
   updated_at = utcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
   usd_cny = safeUsdCny,
   sources = sourceMap,
   summary_by_gpu = summary,
   offers = finalOffers
  };

  var codec = Codec();
  var utf8NoBom = new UTF8Encoding(false);
  string serialized = codec.Serialize(payload);

  if (utf8NoBom.GetByteCount(serialized) > GpuRadarMaxPayloadBytes) {
   for (int i = 0; i < payload.offers.Count; i++) {
    payload.offers[i].note = Clean(payload.offers[i].note, 28);
   }
   serialized = codec.Serialize(payload);
  }

  while (utf8NoBom.GetByteCount(serialized) > GpuRadarMaxPayloadBytes && payload.offers.Count > 1) {
   if (!TrimOneMostExpensiveOffer(payload.offers)) break;
   payload.summary_by_gpu = BuildGpuSummary(payload.offers);
   serialized = codec.Serialize(payload);
  }

  return serialized;
 }

 static async Task<string> FetchGpuGetOrderedWithTimeoutAsync(HttpClient first, HttpClient second, string url, CancellationToken parentToken) {
  Uri parsedUri;
  if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
   return null;
  }
  var clients = (second != null && !ReferenceEquals(first, second))
   ? new HttpClient[] { first, second }
   : new HttpClient[] { first };

  for (int i = 0; i < clients.Length; i++) {
   var client = clients[i];
   if (client == null) continue;
   bool hasFallback = (i < clients.Length - 1);
   try {
    using (var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(parentToken)) {
     if (hasFallback) {
      attemptCts.CancelAfter(TimeSpan.FromSeconds(7));
     }
     using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, ApiAccept, attemptCts.Token)) {
      resp.EnsureSuccessStatusCode();
      return await resp.Content.ReadAsStringAsync();
     }
    }
   } catch (Exception ex) {
    if (parentToken.IsCancellationRequested || !hasFallback || !IsTransientTransportError(ex)) {
     return null;
    }
   }
  }
  return null;
 }

 static async Task<HttpResponseMessage> PostGpuJsonSafeRedirectsAsync(HttpClient client, string url, string jsonBody, CancellationToken token) {
  Uri currentUri;
  if (!Uri.TryCreate(url, UriKind.Absolute, out currentUri) || !IsSafeHttpsUri(currentUri)) {
   throw new InvalidOperationException("Blocked unsafe POST URI");
  }
  for (int hop = 0; hop <= MaxSafeRedirects; hop++) {
   using (var req = new HttpRequestMessage(HttpMethod.Post, currentUri)) {
    req.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);
    req.Headers.TryAddWithoutValidation("Accept", ApiAccept);
    req.Headers.TryAddWithoutValidation("Accept-Language", BrowserAcceptLanguage);
    req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
    var resp = await client.SendAsync(req, HttpCompletionOption.ResponseContentRead, token);
    try {
     int code = (int)resp.StatusCode;
     if ((code != 307 && code != 308) || hop == MaxSafeRedirects) {
      return resp;
     }
     Uri location = resp.Headers.Location;
     if (location == null) return resp;
     Uri nextUri;
     if (!Uri.TryCreate(currentUri, location, out nextUri) || !IsSafeHttpsUri(nextUri)) {
      throw new InvalidOperationException("Blocked unsafe POST redirect URI");
     }
     resp.Dispose();
     currentUri = nextUri;
    } catch (Exception) {
     resp.Dispose();
     throw;
    }
   }
  }
  throw new HttpRequestException("Too many POST redirects");
 }

 static async Task<string> FetchGpuPostOrderedWithTimeoutAsync(HttpClient first, HttpClient second, string url, string jsonBody, CancellationToken parentToken) {
  Uri parsedUri;
  if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
   return null;
  }
  var clients = (second != null && !ReferenceEquals(first, second))
   ? new HttpClient[] { first, second }
   : new HttpClient[] { first };

  for (int i = 0; i < clients.Length; i++) {
   var client = clients[i];
   if (client == null) continue;
   bool hasFallback = (i < clients.Length - 1);
   try {
    using (var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(parentToken)) {
     if (hasFallback) {
      attemptCts.CancelAfter(TimeSpan.FromSeconds(7));
     }
     using (var resp = await PostGpuJsonSafeRedirectsAsync(client, parsedUri.AbsoluteUri, jsonBody, attemptCts.Token)) {
      resp.EnsureSuccessStatusCode();
      return await resp.Content.ReadAsStringAsync();
     }
    }
   } catch (Exception ex) {
    if (parentToken.IsCancellationRequested || !hasFallback || !IsTransientTransportError(ex)) {
     return null;
    }
   }
  }
  return null;
 }

 static async Task<string> FetchHundredthRunSafeAsync(HttpClient primary, HttpClient fallback) {
  try {
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(GpuRadarSourceTimeoutSeconds))) {
    return await FetchGpuGetOrderedWithTimeoutAsync(primary, fallback, HundredthRunPricesUrl, cts.Token);
   }
  } catch (Exception) {
   return null;
  }
 }

 static async Task<string> FetchRunPodSafeAsync(HttpClient primary, HttpClient fallback) {
  try {
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(GpuRadarSourceTimeoutSeconds))) {
    return await FetchGpuPostOrderedWithTimeoutAsync(primary, fallback, RunPodGraphQlUrl, RunPodGraphQlBody, cts.Token);
   }
  } catch (Exception) {
   return null;
  }
 }

 static async Task<string[]> FetchVastAiSafeAsync(HttpClient primary, HttpClient fallback) {
  var results = new string[grVastQueryPayloads.Length];
  try {
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(GpuRadarSourceTimeoutSeconds)))
   using (var gate = new SemaphoreSlim(GpuRadarVastConcurrency, GpuRadarVastConcurrency)) {
    var tasks = new List<Task>(grVastQueryPayloads.Length);
    for (int i = 0; i < grVastQueryPayloads.Length; i++) {
     int idx = i;
     string queryUrl = VastAiBundlesBaseUrl + Uri.EscapeDataString(grVastQueryPayloads[idx]);
     tasks.Add(RunThrottledAsync(gate, async () => {
      try {
       if (cts.IsCancellationRequested) return;
       results[idx] = await FetchGpuGetOrderedWithTimeoutAsync(primary, fallback, queryUrl, cts.Token);
      } catch (Exception) {
       results[idx] = null;
      }
     }));
    }
    await Task.WhenAll(tasks);
   }
  } catch (Exception) { }
  return results;
 }

 internal static async Task<string> BuildGpuRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   string livePath = Path.Combine(cacheDir, "live-gpu-prices.json");
   try {
    if (File.Exists(livePath)) {
     string content = File.ReadAllText(livePath, Encoding.UTF8);
     if (IsLikelyValidJson(content)) existingRaw = content;
    }
   } catch (Exception) { }
  }

  decimal usdCny = ReadGpuRadarUsdCny(cacheDir);

  var hrTask = FetchHundredthRunSafeAsync(primary, fallback);
  var rpTask = FetchRunPodSafeAsync(primary, fallback);
  var vastTask = FetchVastAiSafeAsync(primary, fallback);

  await Task.WhenAll(hrTask, rpTask, vastTask);

  string hrRaw = hrTask.Result;
  string rpRaw = rpTask.Result;
  string[] vastRaws = vastTask.Result;

  return await Task.Run(() => BuildGpuRadarJson(hrRaw, rpRaw, vastRaws, existingRaw, usdCny));
 }

 internal static void SaveGpuRadarCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid GPU radar cache payload");
  }
  string livePath = Path.Combine(cacheDir, "live-gpu-prices.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncGpuRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-gpu-prices.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, GpuRadarTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["gpu-prices.jsonState"] = "ok";
    data["gpu-prices.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm");
   }
   return;
  }

  try {
   string payload = await BuildGpuRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   if (!IsLikelyValidJson(payload)) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["gpu-prices.jsonState"] = "error"; }
    }
    return;
   }
   SaveLiveCache("gpu-prices.json", payload);
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["gpu-prices.jsonState"] = "error"; }
   }
  }
 }
}
