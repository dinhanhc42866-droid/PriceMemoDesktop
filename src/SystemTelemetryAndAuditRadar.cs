using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

partial class PriceMemoLive {
 // ============================================================================
 // System Telemetry & Cache Audit Radar (Pure Local-Disk · 57 Engines · V24.5)
 // ============================================================================

 internal static readonly TimeSpan SystemTelemetryTtl = TimeSpan.FromMinutes(15);

 const int SystemTelemetryEngineCount = 57;
 const int SystemTelemetryMaxBytes = 24576;
 const int SystemTelemetryMaxTopCaches = 28;
 const long SystemTelemetryMaxParseBytes = 24L * 1024L * 1024L;
 const string SystemTelemetryFileName = "live-system-telemetry.json";

 readonly object systemTelemetrySync = new object();

 public sealed class SystemTelemetryRuntime {
  public int engine_count { get; set; }
  public double process_working_set_mb { get; set; }
  public string dotnet_version { get; set; }
  public bool os_64bit { get; set; }
  public string generated_at { get; set; }
 }

 public sealed class SystemTelemetryCacheHealth {
  public int total_json_files { get; set; }
  public double total_cache_kb { get; set; }
  public int valid_json_count { get; set; }
  public int no_bom_count { get; set; }
  public int error_txt_count { get; set; }
  public int fresh_1h { get; set; }
  public int fresh_6h { get; set; }
  public int fresh_24h { get; set; }
  public int stale_over_24h { get; set; }
  public int fresh_within_24h { get; set; }
  public double compliance_pct { get; set; }
 }

 public sealed class SystemTelemetryDomainItem {
  public string id { get; set; }
  public string label_cn { get; set; }
  public int file_count { get; set; }
  public int fresh_24h_count { get; set; }
  public double size_kb { get; set; }
  public int record_count { get; set; }
 }

 public sealed class SystemTelemetryTopCacheItem {
  public string file { get; set; }
  public string domain { get; set; }
  public double size_kb { get; set; }
  public int age_mins { get; set; }
  public string status { get; set; }
  public bool has_bom { get; set; }
  public bool valid_json { get; set; }
  public int record_count { get; set; }
 }

 public sealed class SystemTelemetryPayload {
  public string updated_at { get; set; }
  public SystemTelemetryRuntime runtime { get; set; }
  public SystemTelemetryCacheHealth cache_health { get; set; }
  public List<SystemTelemetryDomainItem> domain_inventory { get; set; }
  public List<SystemTelemetryTopCacheItem> top_caches { get; set; }
 }

 sealed class TelemetryDomainSpec {
  public string Id;
  public string LabelCn;
  public string[] Files;
 }

 sealed class TelemetryScannedCache {
  public string FileName;
  public string DomainId;
  public int Priority;
  public long SizeBytes;
  public double SizeKb;
  public int AgeMins;
  public string Status;
  public bool HasBom;
  public bool ValidJson;
  public int RecordCount;
  public bool IsFresh24h;
 }

 static readonly TelemetryDomainSpec[] TelemetryDomains = new TelemetryDomainSpec[] {
  new TelemetryDomainSpec {
   Id = "card_markets_ecommerce",
   LabelCn = "价格与卡网",
   Files = new string[] {
    "markets-v1.json",
    "live-products.json",
    "live-official-price.json",
    "live-kawang-lowest.json",
    "live-shop-trust.json",
    "live-market-trends.json",
    "live-fx-payment.json",
    "live-sms-prices.json",
    "live-esim-roaming.json",
    "live-cn-ai.json"
   }
  },
  new TelemetryDomainSpec {
   Id = "ai_models_relays_apis",
   LabelCn = "AI 模型与 API",
   Files = new string[] {
    "live-model-radar.json",
    "live-api-status.json",
    "live-api-discounts.json",
    "live-media-prices.json",
    "live-search-doc.json",
    "live-realtime-voice.json",
    "live-rag-tco.json",
    "live-llm-observability.json",
    "live-ai-gateway-hub.json",
    "live-llm-serving-engines.json",
    "live-cn-bigtech.json",
    "live-providers.json",
    "live-coding-plans.json",
    "live-swe-agents.json"
   }
  },
  new TelemetryDomainSpec {
   Id = "cloud_gpu_vps_infra",
   LabelCn = "VPS·算力·云基建",
   Files = new string[] {
    "live-vps-prices.json",
    "live-regional-vps.json",
    "live-vpn-prices.json",
    "live-proxy-routes.json",
    "live-gpu-prices.json",
    "live-cloud-infra.json",
    "live-domain-prices.json",
    "live-indie-saas.json",
    "live-finetune-serverless.json",
    "live-cdn-storage.json",
    "live-cicd-paas.json",
    "live-serverless-db.json",
    "live-queue-cache-alt.json",
    "live-search-log-alt.json",
    "live-zerotrust-auth-alt.json",
    "live-waf-edge-alt.json",
    "live-backup-dr-alt.json",
    "live-product-analytics-alt.json",
    "live-local-hardware.json"
   }
  },
  new TelemetryDomainSpec {
   Id = "coding_agents_clis_sandboxes",
   LabelCn = "开发工具·Agent·自建",
   Files = new string[] {
    "live-selfhost-stacks.json",
    "live-coding-clis.json",
    "live-agent-sandboxes.json",
    "live-eval-security.json",
    "live-edge-ondevice.json",
    "live-agent-workflows.json",
    "live-helpdesk-crm-alt.json",
    "live-creative-workflows.json",
    "live-local-gguf.json",
    "live-llm-benchmarks.json",
    "live-recentmcp.json",
    "live-mcpref.json",
    "live-awesomecc.json",
    "live-skills.json",
    "live-codex.json",
    "live-vs.json",
    "live-vsnew.json"
   }
  },
  new TelemetryDomainSpec {
   Id = "frontier_news_perks",
   LabelCn = "前沿资讯·论文·福利",
   Files = new string[] {
    "live-docparse-synth.json",
    "live-hf-ecosystem.json",
    "live-credits-perks.json",
    "live-daily-digest.json",
    "live-papers.json",
    "live-aireleases.json",
    "live-mitai.json",
    "live-hfblog.json",
    "live-infoq.json",
    "live-ruanyifeng.json",
    "live-arxivcl.json",
    "live-techcrunch.json",
    "live-arstechnica.json",
    "live-qbit.json",
    "live-openai.json",
    "live-google.json",
    "live-devnews.json",
    "live-hf.json",
    "live-hnai.json",
    "live-simon.json"
   }
  }
 };

 static readonly HashSet<string> TelemetryPriorityCoreFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
  "markets-v1.json",
  "live-products.json",
  "live-api-status.json",
  "live-daily-digest.json",
  "live-model-radar.json",
  "live-gpu-prices.json",
  "live-vps-prices.json",
  "live-sms-prices.json",
  "live-cn-ai.json",
  "live-cdn-storage.json",
  "live-cicd-paas.json",
  "live-rag-tco.json",
  "live-docparse-synth.json",
  "live-llm-observability.json",
  "live-serverless-db.json",
  "live-agent-workflows.json",
  "live-queue-cache-alt.json",
  "live-ai-gateway-hub.json",
  "live-search-log-alt.json",
  "live-zerotrust-auth-alt.json",
  "live-waf-edge-alt.json",
  "live-backup-dr-alt.json",
  "live-llm-serving-engines.json",
  "live-product-analytics-alt.json",
  "live-helpdesk-crm-alt.json"
 };

 static Dictionary<string, string> BuildTelemetryFileToDomainMap() {
  var map = new Dictionary<string, string>(64, StringComparer.OrdinalIgnoreCase);
  for (int i = 0; i < TelemetryDomains.Length; i++) {
   var spec = TelemetryDomains[i];
   for (int j = 0; j < spec.Files.Length; j++) {
    map[spec.Files[j]] = spec.Id;
   }
  }
  return map;
 }

 static readonly Dictionary<string, string> TelemetryFileToDomain = BuildTelemetryFileToDomainMap();

 static int TelemetryTryGetPositiveInt(Dictionary<string, object> dict, string key) {
  object raw;
  if (dict == null || !dict.TryGetValue(key, out raw) || raw == null) return 0;
  try {
   int v = Convert.ToInt32(raw, CultureInfo.InvariantCulture);
   return v > 0 ? v : 0;
  } catch (Exception) {
   return 0;
  }
 }

 static int TelemetryGetListCount(Dictionary<string, object> dict, string key) {
  object raw;
  if (dict == null || !dict.TryGetValue(key, out raw) || raw == null) return 0;
  var list = raw as IList;
  return list != null ? list.Count : 0;
 }

 static int TelemetryCountRecordsFromObject(string fileName, object parsed) {
  if (parsed == null) return 0;

  var list = parsed as IList;
  if (list != null) {
   if (list.Count == 0) return 0;
   // markets-v1.json is an array of market boards where each board has a rows array.
   int nestedRows = 0;
   bool hasBoardRows = false;
   for (int i = 0; i < list.Count; i++) {
    var board = list[i] as Dictionary<string, object>;
    if (board == null) continue;
    object rowsObj;
    if (board.TryGetValue("rows", out rowsObj)) {
     var rowsList = rowsObj as IList;
     if (rowsList != null) {
      hasBoardRows = true;
      nestedRows += rowsList.Count;
     }
    }
   }
   return hasBoardRows && nestedRows > 0 ? nestedRows : list.Count;
  }

  var dict = parsed as Dictionary<string, object>;
  if (dict == null) return 0;

  // live-products.json carries total live offer_count alongside catalog items.
  if (string.Equals(fileName, "live-products.json", StringComparison.OrdinalIgnoreCase)
   || string.Equals(fileName, "local.json", StringComparison.OrdinalIgnoreCase)) {
   int offerCount = TelemetryTryGetPositiveInt(dict, "offer_count");
   if (offerCount > 0) return offerCount;
  }

  // live-regional-vps.json nests offers inside regions[].offers.
  object regionsObj;
  if (dict.TryGetValue("regions", out regionsObj)) {
   var regList = regionsObj as IList;
   if (regList != null && regList.Count > 0) {
    int regionOffers = 0;
    for (int i = 0; i < regList.Count; i++) {
     var rDict = regList[i] as Dictionary<string, object>;
     if (rDict != null) regionOffers += TelemetryGetListCount(rDict, "offers");
    }
    return regionOffers > 0 ? regionOffers : regList.Count;
   }
  }

  // live-cn-ai.json nests offers inside products[].offers.
  object productsObj;
  if (dict.TryGetValue("products", out productsObj)) {
   var prodList = productsObj as IList;
   if (prodList != null) {
    int cnOffers = 0;
    for (int i = 0; i < prodList.Count; i++) {
     var pDict = prodList[i] as Dictionary<string, object>;
     if (pDict != null) cnOffers += TelemetryGetListCount(pDict, "offers");
    }
    return prodList.Count + cnOffers;
   }
  }

  // Composite multi-collection radar files
  int composite = 0;
  composite += TelemetryGetListCount(dict, "models");
  composite += TelemetryGetListCount(dict, "free_endpoints");
  composite += TelemetryGetListCount(dict, "hf_trending");
  if (composite > 0) return composite;

  int fxSum = TelemetryGetListCount(dict, "currencies") + TelemetryGetListCount(dict, "channels");
  if (fxSum > 0) return fxSum;

  int domSum = TelemetryGetListCount(dict, "tlds") + TelemetryGetListCount(dict, "free_tunnels");
  if (domSum > 0) return domSum;

  int sweSum = TelemetryGetListCount(dict, "swe_entries") + TelemetryGetListCount(dict, "providers");
  if (TelemetryGetListCount(dict, "swe_entries") > 0) return sweSum;

  int benchSum = TelemetryGetListCount(dict, "coding_leaderboard") + TelemetryGetListCount(dict, "vram_matrix");
  if (benchSum > 0) return benchSum;

  int hfEcoSum = TelemetryGetListCount(dict, "spaces") + TelemetryGetListCount(dict, "datasets");
  if (hfEcoSum > 0) return hfEcoSum;

  int digestSum = TelemetryGetListCount(dict, "arbitrage_top12") + TelemetryGetListCount(dict, "best_picks");
  if (digestSum > 0) return digestSum;

  string[] singleListKeys = new string[] {
   "items", "rows", "offers", "shops", "plans", "providers", "servers", "extensions"
  };
  for (int i = 0; i < singleListKeys.Length; i++) {
   int cnt = TelemetryGetListCount(dict, singleListKeys[i]);
   if (cnt > 0) return cnt;
  }

  return dict.Count > 0 ? 1 : 0;
 }

 static bool TelemetryProbeJsonFile(string path, string fileName, long fileLength, out bool hasBom, out bool validJson, out int recordCount) {
  hasBom = false;
  validJson = false;
  recordCount = 0;

  try {
   byte[] rawBytes;
   using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) {
    long len = fs.Length;
    if (len <= 0L) return true;
    if (len > SystemTelemetryMaxParseBytes) {
     byte[] head = new byte[Math.Min(3, (int)len)];
     int readHead = fs.Read(head, 0, head.Length);
     hasBom = (readHead >= 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF);
     validJson = false;
     return true;
    }
    rawBytes = new byte[(int)len];
    int offset = 0;
    while (offset < rawBytes.Length) {
     int n = fs.Read(rawBytes, offset, rawBytes.Length - offset);
     if (n <= 0) break;
     offset += n;
    }
    if (offset != rawBytes.Length) {
     Array.Resize(ref rawBytes, offset);
    }
   }

   if (rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF) {
    hasBom = true;
   }

   int textOffset = hasBom ? 3 : 0;
   if (rawBytes.Length <= textOffset) return true;

   string text = Utf8NoBom.GetString(rawBytes, textOffset, rawBytes.Length - textOffset);
   string trimmed = StripBomAndTrim(text);
   if (!IsLikelyValidJson(trimmed)) return true;

   object parsed = Codec().DeserializeObject(trimmed);
   if (parsed is Dictionary<string, object> || parsed is IList) {
    validJson = true;
    recordCount = TelemetryCountRecordsFromObject(fileName, parsed);
   }
   return true;
  } catch (Exception) {
   validJson = false;
   recordCount = 0;
   return false;
  }
 }

 static int TelemetryCountErrorTxtFiles(string cacheDirPath) {
  int count = 0;
  if (string.IsNullOrWhiteSpace(cacheDirPath)) return 0;

  try {
   if (Directory.Exists(cacheDirPath)) {
    string[] cacheErrs = Directory.GetFiles(cacheDirPath, "*-error.txt");
    count += cacheErrs.Length;
   }
  } catch (Exception) { }

  try {
   var dirInfo = new DirectoryInfo(cacheDirPath);
   if (dirInfo.Parent != null && dirInfo.Parent.Exists) {
    string parentFull = dirInfo.Parent.FullName;
    if (!string.IsNullOrEmpty(parentFull) && parentFull.Length > 3) {
     string[] parentErrs = Directory.GetFiles(parentFull, "*-error.txt");
     count += parentErrs.Length;
    }
   }
  } catch (Exception) { }

  return count;
 }

 static double TelemetryRound1(double value) {
  double r = Math.Round(value, 1, MidpointRounding.AwayFromZero);
  return r == 0.0 ? 0.0 : r;
 }

 static string TelemetrySerializeBounded(SystemTelemetryPayload payload) {
  string json = Codec().Serialize(payload);
  int bytes = Utf8NoBom.GetByteCount(json);
  if (bytes <= SystemTelemetryMaxBytes) return json;

  if (payload.top_caches != null) {
   while (bytes > SystemTelemetryMaxBytes && payload.top_caches.Count > 0) {
    payload.top_caches.RemoveAt(payload.top_caches.Count - 1);
    json = Codec().Serialize(payload);
    bytes = Utf8NoBom.GetByteCount(json);
   }
  }

  return json;
 }

 internal static string BuildSystemTelemetryJsonFromCacheDir(string cacheDirPath) {
  DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
  DateTime nowUtcDt = nowUtc.UtcDateTime;
  string nowIso = nowUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

  double workingSetMb = 0.0;
  try {
   workingSetMb = Math.Round(Process.GetCurrentProcess().WorkingSet64 / 1048576.0, 1);
  } catch (Exception) { }

  var runtime = new SystemTelemetryRuntime {
   engine_count = SystemTelemetryEngineCount,
   process_working_set_mb = workingSetMb,
   dotnet_version = Environment.Version.ToString(),
   os_64bit = Environment.Is64BitOperatingSystem,
   generated_at = nowIso
  };

  var health = new SystemTelemetryCacheHealth {
   total_json_files = 0,
   total_cache_kb = 0.0,
   valid_json_count = 0,
   no_bom_count = 0,
   error_txt_count = TelemetryCountErrorTxtFiles(cacheDirPath),
   fresh_1h = 0,
   fresh_6h = 0,
   fresh_24h = 0,
   stale_over_24h = 0,
   fresh_within_24h = 0,
   compliance_pct = 100.0
  };

  var domainList = new List<SystemTelemetryDomainItem>(TelemetryDomains.Length);
  var domainById = new Dictionary<string, SystemTelemetryDomainItem>(TelemetryDomains.Length, StringComparer.Ordinal);
  var domainBytes = new Dictionary<string, long>(TelemetryDomains.Length, StringComparer.Ordinal);
  for (int i = 0; i < TelemetryDomains.Length; i++) {
   var spec = TelemetryDomains[i];
   var item = new SystemTelemetryDomainItem {
    id = spec.Id,
    label_cn = spec.LabelCn,
    file_count = 0,
    fresh_24h_count = 0,
    size_kb = 0.0,
    record_count = 0
   };
   domainList.Add(item);
   domainById[spec.Id] = item;
   domainBytes[spec.Id] = 0L;
  }

  var scannedList = new List<TelemetryScannedCache>();
  long totalBytes = 0L;
  int cleanFilesCount = 0;

  if (!string.IsNullOrWhiteSpace(cacheDirPath) && Directory.Exists(cacheDirPath)) {
   string[] jsonFiles = new string[0];
   try {
    jsonFiles = Directory.GetFiles(cacheDirPath, "*.json");
   } catch (Exception) {
    jsonFiles = new string[0];
   }

   for (int i = 0; i < jsonFiles.Length; i++) {
    string fullPath = jsonFiles[i];
    string fn = Path.GetFileName(fullPath);
    if (string.IsNullOrEmpty(fn)) continue;
    if (fn.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
    if (string.Equals(fn, SystemTelemetryFileName, StringComparison.OrdinalIgnoreCase)) continue;

    FileInfo fi;
    try {
     fi = new FileInfo(fullPath);
     if (!fi.Exists) continue;
    } catch (Exception) {
     continue;
    }

    long len = fi.Length;
    totalBytes += len;
    health.total_json_files++;

    TimeSpan age = nowUtcDt - fi.LastWriteTimeUtc;
    int ageMins;
    bool isFresh24h;
    if (age < TimeSpan.FromMinutes(-15)) {
     ageMins = 1441;
     isFresh24h = false;
     health.stale_over_24h++;
    } else {
     double mins = age.TotalMinutes < 0.0 ? 0.0 : age.TotalMinutes;
     ageMins = mins > int.MaxValue ? int.MaxValue : (int)Math.Round(mins, MidpointRounding.AwayFromZero);
     if (mins <= 60.0) {
      health.fresh_1h++;
      isFresh24h = true;
     } else if (mins <= 360.0) {
      health.fresh_6h++;
      isFresh24h = true;
     } else if (mins <= 1440.0) {
      health.fresh_24h++;
      isFresh24h = true;
     } else {
      health.stale_over_24h++;
      isFresh24h = false;
     }
    }

    bool hasBom;
    bool validJson;
    int recordCount;
    TelemetryProbeJsonFile(fullPath, fn, len, out hasBom, out validJson, out recordCount);

    if (validJson) health.valid_json_count++;
    if (!hasBom) health.no_bom_count++;
    if (validJson && !hasBom) cleanFilesCount++;

    string domainId;
    if (!TelemetryFileToDomain.TryGetValue(fn, out domainId)) {
     domainId = "other";
    } else {
     SystemTelemetryDomainItem dItem;
     if (domainById.TryGetValue(domainId, out dItem)) {
      dItem.file_count++;
      if (isFresh24h && validJson) dItem.fresh_24h_count++;
      dItem.record_count += recordCount;
      domainBytes[domainId] = domainBytes[domainId] + len;
     }
    }

    string status;
    if (!validJson || !isFresh24h) {
     status = "stale";
    } else if (ageMins <= 360) {
     status = "fresh";
    } else {
     status = "cached";
    }

    int priority = 0;
    if (TelemetryPriorityCoreFiles.Contains(fn)) priority = 3;
    else if (!string.Equals(domainId, "other", StringComparison.Ordinal)) priority = 2;
    else if (fn.StartsWith("live-", StringComparison.OrdinalIgnoreCase)) priority = 1;

    scannedList.Add(new TelemetryScannedCache {
     FileName = fn,
     DomainId = domainId,
     Priority = priority,
     SizeBytes = len,
     SizeKb = TelemetryRound1(len / 1024.0),
     AgeMins = ageMins,
     Status = status,
     HasBom = hasBom,
     ValidJson = validJson,
     RecordCount = recordCount,
     IsFresh24h = isFresh24h
    });
   }
  }

  health.total_cache_kb = TelemetryRound1(totalBytes / 1024.0);
  health.fresh_within_24h = health.fresh_1h + health.fresh_6h + health.fresh_24h;

  if (health.total_json_files == 0) {
   health.compliance_pct = health.error_txt_count == 0 ? 100.0 : 0.0;
  } else {
   double basePct = (cleanFilesCount * 100.0) / health.total_json_files;
   double errPenalty = health.error_txt_count > 0 ? Math.Min(25.0, health.error_txt_count * 5.0) : 0.0;
   health.compliance_pct = TelemetryRound1(Math.Max(0.0, basePct - errPenalty));
  }

  for (int i = 0; i < domainList.Count; i++) {
   var dItem = domainList[i];
   long dBytes;
   if (domainBytes.TryGetValue(dItem.id, out dBytes)) {
    dItem.size_kb = TelemetryRound1(dBytes / 1024.0);
   }
  }

  scannedList.Sort(delegate(TelemetryScannedCache a, TelemetryScannedCache b) {
   int cmp = b.Priority.CompareTo(a.Priority);
   if (cmp != 0) return cmp;
   cmp = b.SizeBytes.CompareTo(a.SizeBytes);
   if (cmp != 0) return cmp;
   return string.Compare(a.FileName, b.FileName, StringComparison.OrdinalIgnoreCase);
  });

  int topCount = Math.Min(SystemTelemetryMaxTopCaches, scannedList.Count);
  var topCaches = new List<SystemTelemetryTopCacheItem>(topCount);
  for (int i = 0; i < topCount; i++) {
   var sc = scannedList[i];
   topCaches.Add(new SystemTelemetryTopCacheItem {
    file = sc.FileName,
    domain = sc.DomainId,
    size_kb = sc.SizeKb,
    age_mins = sc.AgeMins,
    status = sc.Status,
    has_bom = sc.HasBom,
    valid_json = sc.ValidJson,
    record_count = sc.RecordCount
   });
  }

  var payload = new SystemTelemetryPayload {
   updated_at = nowIso,
   runtime = runtime,
   cache_health = health,
   domain_inventory = domainList,
   top_caches = topCaches
  };

  return TelemetrySerializeBounded(payload);
 }

 internal static bool SaveSystemTelemetryCacheAtomic(string targetPath, string json) {
  if (string.IsNullOrWhiteSpace(targetPath) || string.IsNullOrWhiteSpace(json)) return false;
  if (!IsLikelyValidJson(json)) return false;
  if (Utf8NoBom.GetByteCount(json) > SystemTelemetryMaxBytes) return false;
  try {
   WriteAtomicUtf8NoBomWithRetry(targetPath, json);
   return true;
  } catch (Exception) {
   return false;
  }
 }

 internal void SyncSystemTelemetryFromDisk(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string targetPath = Path.Combine(cacheDir, SystemTelemetryFileName);

  if (!force) {
   DateTime lastUtc;
   int remMs;
   if (ShouldSkipNetworkFetch(targetPath, SystemTelemetryTtl, false, DateTime.UtcNow, out lastUtc, out remMs)) {
    lock (liveCacheSync) {
     data["system-telemetry.jsonState"] = "ok";
     data["system-telemetry.jsonTime"] = File.GetLastWriteTime(targetPath).ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
    }
    return;
   }
  }

  try {
   string payload = BuildSystemTelemetryJsonFromCacheDir(cacheDir);
   if (IsDisposed || string.IsNullOrEmpty(payload)) return;
   bool saved;
   lock (systemTelemetrySync) {
    saved = SaveSystemTelemetryCacheAtomic(targetPath, payload);
   }
   if (!saved) {
    if (!File.Exists(targetPath)) {
     lock (liveCacheSync) { data["system-telemetry.jsonState"] = "error"; }
    }
    return;
   }
   lock (liveCacheSync) {
    if (hasActiveView) data["system-telemetry.json"] = payload;
    data["system-telemetry.jsonState"] = "ok";
    data["system-telemetry.jsonTime"] = DateTime.Now.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
   }
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(targetPath)) {
    lock (liveCacheSync) { data["system-telemetry.jsonState"] = "error"; }
   }
  }
 }
}
