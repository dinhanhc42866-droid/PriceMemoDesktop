using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

partial class PriceMemoLive {
 // ============================================================================
 // 1. 11-Site Strict Market Price Distribution & Rolling Trend History Engine
 // ============================================================================

 const int MarketTrendsMaxProducts = 60;
 const int MarketTrendsMaxPoints = 90;
 const int MarketTrendsMaxBytes = 48 * 1024;
 const int MarketTrendsBacklogMaxFiles = 180;
 const decimal MarketTrendsOutlierFloorRatio = 0.35m;
 const decimal MarketTrendsMinChangeRatio = 0.01m;
 static readonly TimeSpan MarketTrendsThrottleWindow = TimeSpan.FromMinutes(30);

 readonly object marketTrendsSync = new object();

 string marketTrendsFile {
  get { return Path.Combine(dir, "cache", "live-market-trends.json"); }
 }

 public sealed class MarketTrendPoint {
  public string t { get; set; }
  public decimal min { get; set; }
  public decimal med { get; set; }
  public string site { get; set; }
 }

 public sealed class MarketTrendItem {
  public string key { get; set; }
  public string name { get; set; }
  public decimal min_cny { get; set; }
  public decimal p25_cny { get; set; }
  public decimal median_cny { get; set; }
  public int offer_count { get; set; }
  public int site_count { get; set; }
  public string best_site { get; set; }
  public string best_shop { get; set; }
  public string best_url { get; set; }
  public List<MarketTrendPoint> points { get; set; }
 }

 public sealed class MarketTrendsPayload {
  public string updated_at { get; set; }
  public List<MarketTrendItem> items { get; set; }
 }

 sealed class MarketQuoteCandidate {
  public Quote Quote;
  public string Site;
  public string BoardUrl;
  public string CanonicalName;
 }

 sealed class MarketProductAggregate {
  public string Key;
  public string DisplayName;
  public decimal MinCny;
  public decimal P25Cny;
  public decimal MedianCny;
  public int OfferCount;
  public int SiteCount;
  public string BestSite;
  public string BestShop;
  public string BestUrl;
 }

 static readonly Regex singleLineControlRegex = new Regex(@"[\r\n\t\x00-\x1F]+", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex subLedgerIsoDateRegex = new Regex(@"^\d{4}-\d{2}-\d{2}$", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex codingPlansUsdCnyRegex = new Regex(@"""usd_cny""\s*:\s*([0-9]+(?:\.[0-9]+)?)", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));

 static decimal RoundCny(decimal value) {
  decimal rounded = Math.Round(value, 2, MidpointRounding.AwayFromZero);
  if (rounded == 0m) return 0m;
  decimal clean;
  if (decimal.TryParse(rounded.ToString("0.##", CultureInfo.InvariantCulture), NumberStyles.Number, CultureInfo.InvariantCulture, out clean)) {
   return clean;
  }
  return rounded;
 }

 static string SanitizeSafeHttpsUrl(string rawUrl) {
  if (string.IsNullOrWhiteSpace(rawUrl)) return "";
  Uri u;
  if (Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out u) && IsSafeHttpsUri(u)) {
   return u.AbsoluteUri;
  }
  return "";
 }

 static string SanitizeSingleLineText(string value, int maxLen) {
  if (string.IsNullOrWhiteSpace(value)) return "";
  string cleaned = singleLineControlRegex.Replace(value, " ").Trim();
  if (maxLen > 0 && cleaned.Length > maxLen) {
   int cut = maxLen;
   if (cut > 0 && char.IsHighSurrogate(cleaned[cut - 1])) cut--;
   cleaned = cleaned.Substring(0, cut).TrimEnd();
  }
  return cleaned;
 }

 static void WriteAtomicUtf8NoBomWithRetry(string path, string content) {
  string dirPath = Path.GetDirectoryName(path);
  if (!string.IsNullOrEmpty(dirPath)) Directory.CreateDirectory(dirPath);
  string tmp = path + ".tmp";
  Exception lastError = null;
  for (int attempt = 0; attempt < 3; attempt++) {
   try {
    File.WriteAllText(tmp, content, Utf8NoBom);
    if (File.Exists(path)) {
     File.Replace(tmp, path, null);
    } else {
     File.Move(tmp, path);
    }
    return;
   } catch (Exception ex) {
    lastError = ex;
    try {
     if (File.Exists(tmp)) File.Delete(tmp);
    } catch (Exception) { }
    if (attempt < 2) {
     Thread.Sleep(50 * (attempt + 1));
    }
   }
  }
  if (lastError != null) throw lastError;
 }

 static string ReadTextReadOnlyShared(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
  using (var sr = new StreamReader(fs, Encoding.UTF8, true)) {
   return sr.ReadToEnd();
  }
 }

 internal static List<Board> LoadFreshMarketBoardsReadOnly(string path, DateTimeOffset nowUtc) {
  var result = new List<Board>();
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return result;
  try {
   string rawJson = ReadTextReadOnlyShared(path);
   if (string.IsNullOrWhiteSpace(rawJson)) return result;
   string trimmed = StripBomAndTrim(rawJson);
   if (trimmed.Length < 2 || trimmed[0] != '[') return result;
   var boards = Codec().Deserialize<List<Board>>(trimmed);
   if (boards == null || boards.Count == 0) return result;
   EnrichBoards(boards);
   for (int i = 0; i < boards.Count; i++) {
    var b = boards[i];
    if (IsFreshStrictMarketBoard(b, nowUtc)) {
     result.Add(b);
    }
   }
  } catch (Exception) { }
  return result;
 }

 static bool IsFreshStrictMarketBoard(Board b, DateTimeOffset nowUtc) {
  if (b == null || !string.IsNullOrEmpty(b.error) || b.rows == null || b.rows.Count == 0) return false;
  DateTimeOffset boardTs;
  if (string.IsNullOrWhiteSpace(b.stamp) || !DateTimeOffset.TryParse(b.stamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out boardTs)) {
   return false;
  }
  TimeSpan age = nowUtc - boardTs;
  return age >= TimeSpan.FromMinutes(-10) && age < TimeSpan.FromHours(24);
 }

 static bool IsStrictQuoteInStock(Quote q) {
  if (q == null) return false;
  string s = (q.stock ?? "").Trim();
  if (string.Equals(s, "0", StringComparison.Ordinal)) return false;
  if (s.Length > 0 && outOfStockTextRegex.IsMatch(s)) return false;
  if (q.stockNum > 0 || q.stockNum < 0) return true;
  if (s.Length > 0) {
   return ParseStockNum(s, null, null) != 0;
  }
  return false;
 }

 static bool PassesStrictMarketQualityFilter(Quote q) {
  if (q == null || q.price <= 0m) return false;
  if (!IsStrictQuoteInStock(q)) return false;
  if (q.ephemeral) return false;
  string w = (q.warranty ?? "").Trim();
  if (string.Equals(w, "none", StringComparison.OrdinalIgnoreCase) || string.Equals(w, "无质保", StringComparison.Ordinal)) {
   return false;
  }
  if (marketAlertNoiseRegex.IsMatch(q.title ?? "")) return false;
  return true;
 }

 static decimal ComputeLinearPercentile(List<decimal> sortedPrices, double percentile) {
  int n = sortedPrices.Count;
  if (n == 0) return 0m;
  if (n == 1) return sortedPrices[0];
  double pos = percentile * (n - 1);
  int lo = (int)Math.Floor(pos);
  int hi = (int)Math.Ceiling(pos);
  if (lo < 0) lo = 0;
  if (hi >= n) hi = n - 1;
  if (lo == hi) return sortedPrices[lo];
  decimal weight = (decimal)(pos - lo);
  return sortedPrices[lo] + (sortedPrices[hi] - sortedPrices[lo]) * weight;
 }

 static bool HasUppercaseLetter(string text) {
  if (string.IsNullOrEmpty(text)) return false;
  for (int i = 0; i < text.Length; i++) {
   if (char.IsUpper(text[i])) return true;
  }
  return false;
 }

 static string ChoosePreferredDisplayName(List<MarketQuoteCandidate> group, string fallbackKey) {
  var counts = new Dictionary<string, int>(StringComparer.Ordinal);
  for (int i = 0; i < group.Count; i++) {
   string name = group[i].CanonicalName;
   if (string.IsNullOrWhiteSpace(name)) continue;
   int cnt;
   counts[name] = counts.TryGetValue(name, out cnt) ? (cnt + 1) : 1;
  }
  string best = fallbackKey;
  int bestCount = -1;
  bool bestHasUpper = false;
  foreach (var kv in counts) {
   bool hasUpper = HasUppercaseLetter(kv.Key);
   if (kv.Value > bestCount
    || (kv.Value == bestCount && hasUpper && !bestHasUpper)
    || (kv.Value == bestCount && hasUpper == bestHasUpper && string.CompareOrdinal(kv.Key, best) < 0)) {
    best = kv.Key;
    bestCount = kv.Value;
    bestHasUpper = hasUpper;
   }
  }
  return SanitizeSingleLineText(best, 80);
 }

 static Dictionary<string, MarketProductAggregate> AggregateStrictMarketProducts(IList<Board> marketBoards, DateTimeOffset nowUtc) {
  var grouped = new Dictionary<string, List<MarketQuoteCandidate>>(StringComparer.Ordinal);
  if (marketBoards == null || marketBoards.Count == 0) {
   return new Dictionary<string, MarketProductAggregate>(StringComparer.Ordinal);
  }

  for (int bi = 0; bi < marketBoards.Count; bi++) {
   var b = marketBoards[bi];
   if (!IsFreshStrictMarketBoard(b, nowUtc)) continue;
   string siteName = SanitizeSingleLineText(b.site, 40);
   string boardUrl = SanitizeSafeHttpsUrl(b.url);
   for (int qi = 0; qi < b.rows.Count; qi++) {
    var q = b.rows[qi];
    if (!PassesStrictMarketQualityFilter(q)) continue;
    string rawProduct = (q.product ?? "").Trim();
    if (string.IsNullOrEmpty(rawProduct)) continue;
    string canonical = CanonicalizeProductKey(rawProduct);
    if (string.IsNullOrWhiteSpace(canonical) || string.Equals(canonical, "CardNav · 其他商品", StringComparison.Ordinal)) {
     continue;
    }
    string key = NormalizeProductKey(canonical);
    if (string.IsNullOrEmpty(key)) continue;

    List<MarketQuoteCandidate> list;
    if (!grouped.TryGetValue(key, out list)) {
     list = new List<MarketQuoteCandidate>();
     grouped[key] = list;
    }
    list.Add(new MarketQuoteCandidate {
     Quote = q,
     Site = siteName,
     BoardUrl = boardUrl,
     CanonicalName = canonical.Trim()
    });
   }
  }

  var result = new Dictionary<string, MarketProductAggregate>(grouped.Count, StringComparer.Ordinal);
  foreach (var pair in grouped) {
   var candidates = pair.Value;
   if (candidates == null || candidates.Count == 0) continue;

   candidates.Sort((a, b) => {
    int cmp = a.Quote.price.CompareTo(b.Quote.price);
    if (cmp != 0) return cmp;
    int wA = string.Equals(a.Quote.warranty, "long", StringComparison.OrdinalIgnoreCase) ? 0 : 1;
    int wB = string.Equals(b.Quote.warranty, "long", StringComparison.OrdinalIgnoreCase) ? 0 : 1;
    cmp = wA.CompareTo(wB);
    if (cmp != 0) return cmp;
    cmp = b.Quote.trusted.CompareTo(a.Quote.trusted);
    if (cmp != 0) return cmp;
    cmp = string.CompareOrdinal(a.Site, b.Site);
    if (cmp != 0) return cmp;
    return string.CompareOrdinal(a.Quote.shop ?? "", b.Quote.shop ?? "");
   });

   List<MarketQuoteCandidate> filtered = candidates;
   if (candidates.Count >= 4) {
    var rawPrices = new List<decimal>(candidates.Count);
    for (int i = 0; i < candidates.Count; i++) rawPrices.Add(candidates[i].Quote.price);
    decimal rawMedian = ComputeLinearPercentile(rawPrices, 0.5);
    decimal floor = rawMedian * MarketTrendsOutlierFloorRatio;
    var kept = new List<MarketQuoteCandidate>(candidates.Count);
    for (int i = 0; i < candidates.Count; i++) {
     if (candidates[i].Quote.price >= floor) {
      kept.Add(candidates[i]);
     }
    }
    if (kept.Count > 0) filtered = kept;
   }

   var cleanPrices = new List<decimal>(filtered.Count);
   var sites = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   for (int i = 0; i < filtered.Count; i++) {
    cleanPrices.Add(filtered[i].Quote.price);
    if (!string.IsNullOrEmpty(filtered[i].Site)) {
     sites.Add(filtered[i].Site);
    }
   }

   var best = filtered[0];
   string bestUrl = SanitizeSafeHttpsUrl(best.Quote.url);
   if (string.IsNullOrEmpty(bestUrl)) {
    bestUrl = best.BoardUrl;
   }

   result[pair.Key] = new MarketProductAggregate {
    Key = pair.Key,
    DisplayName = ChoosePreferredDisplayName(filtered, pair.Key),
    MinCny = RoundCny(cleanPrices[0]),
    P25Cny = RoundCny(ComputeLinearPercentile(cleanPrices, 0.25)),
    MedianCny = RoundCny(ComputeLinearPercentile(cleanPrices, 0.5)),
    OfferCount = filtered.Count,
    SiteCount = sites.Count,
    BestSite = best.Site,
    BestShop = SanitizeSingleLineText(best.Quote.shop, 48),
    BestUrl = bestUrl
   };
  }

  return result;
 }

 static Dictionary<string, List<MarketTrendPoint>> ParseExistingMarketTrendPoints(string existingRawJson) {
  var map = new Dictionary<string, List<MarketTrendPoint>>(StringComparer.Ordinal);
  if (string.IsNullOrWhiteSpace(existingRawJson) || !IsLikelyValidJson(existingRawJson)) return map;
  try {
   var payload = Codec().Deserialize<MarketTrendsPayload>(StripBomAndTrim(existingRawJson));
   if (payload == null || payload.items == null) return map;
   for (int i = 0; i < payload.items.Count; i++) {
    var it = payload.items[i];
    if (it == null || string.IsNullOrWhiteSpace(it.key) || it.points == null) continue;
    string normKey = NormalizeProductKey(CanonicalizeProductKey(it.key));
    if (string.IsNullOrEmpty(normKey)) continue;
    var cleanPts = new List<MarketTrendPoint>();
    for (int j = 0; j < it.points.Count; j++) {
     var pt = it.points[j];
     if (pt == null || string.IsNullOrWhiteSpace(pt.t) || pt.min <= 0m) continue;
     cleanPts.Add(new MarketTrendPoint {
      t = pt.t.Trim(),
      min = RoundCny(pt.min),
      med = RoundCny(pt.med > 0m ? pt.med : pt.min),
      site = SanitizeSingleLineText(pt.site, 40)
     });
    }
    if (cleanPts.Count > MarketTrendsMaxPoints) {
     cleanPts.RemoveRange(0, cleanPts.Count - MarketTrendsMaxPoints);
    }
    map[normKey] = cleanPts;
   }
  } catch (Exception) { }
  return map;
 }

 static bool ShouldAppendTrendPoint(List<MarketTrendPoint> existingPoints, decimal currentMin, DateTimeOffset nowUtc, bool forcePoint) {
  if (existingPoints == null || existingPoints.Count == 0) return true;
  if (forcePoint) return true;
  var last = existingPoints[existingPoints.Count - 1];
  if (last == null || string.IsNullOrWhiteSpace(last.t)) return true;

  decimal changeRatio = last.min > 0m
   ? Math.Abs(currentMin - last.min) / last.min
   : (currentMin != last.min ? 1m : 0m);
  if (changeRatio >= MarketTrendsMinChangeRatio) return true;

  DateTimeOffset lastTs;
  if (!DateTimeOffset.TryParse(last.t, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out lastTs)) {
   return true;
  }
  TimeSpan elapsed = nowUtc - lastTs;
  return elapsed >= MarketTrendsThrottleWindow;
 }

 internal static string BuildMarketTrendsJson(
  IList<Board> marketBoards,
  string existingRawJson,
  bool forcePoint,
  DateTimeOffset nowUtc,
  out MarketTrendsPayload builtPayload) {
  builtPayload = null;
  var aggregates = AggregateStrictMarketProducts(marketBoards, nowUtc);
  if (aggregates.Count == 0) return null;

  var ranked = new List<MarketProductAggregate>(aggregates.Values);
  ranked.Sort((a, b) => {
   int cmp = b.OfferCount.CompareTo(a.OfferCount);
   if (cmp != 0) return cmp;
   cmp = b.SiteCount.CompareTo(a.SiteCount);
   if (cmp != 0) return cmp;
   return string.CompareOrdinal(a.Key, b.Key);
  });
  if (ranked.Count > MarketTrendsMaxProducts) {
   ranked.RemoveRange(MarketTrendsMaxProducts, ranked.Count - MarketTrendsMaxProducts);
  }

  var existingPointsByKey = ParseExistingMarketTrendPoints(existingRawJson);
  string isoUtc = nowUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

  var items = new List<MarketTrendItem>(ranked.Count);
  for (int i = 0; i < ranked.Count; i++) {
   var agg = ranked[i];
   List<MarketTrendPoint> pts;
   if (!existingPointsByKey.TryGetValue(agg.Key, out pts) || pts == null) {
    pts = new List<MarketTrendPoint>();
   } else {
    pts = new List<MarketTrendPoint>(pts);
   }

   if (ShouldAppendTrendPoint(pts, agg.MinCny, nowUtc, forcePoint)) {
    pts.Add(new MarketTrendPoint {
     t = isoUtc,
     min = agg.MinCny,
     med = agg.MedianCny,
     site = agg.BestSite
    });
   }
   if (pts.Count > MarketTrendsMaxPoints) {
    pts.RemoveRange(0, pts.Count - MarketTrendsMaxPoints);
   }

   items.Add(new MarketTrendItem {
    key = agg.Key,
    name = agg.DisplayName,
    min_cny = agg.MinCny,
    p25_cny = agg.P25Cny,
    median_cny = agg.MedianCny,
    offer_count = agg.OfferCount,
    site_count = agg.SiteCount,
    best_site = agg.BestSite,
    best_shop = agg.BestShop,
    best_url = agg.BestUrl,
    points = pts
   });
  }

  var payload = new MarketTrendsPayload {
   updated_at = isoUtc,
   items = items
  };

  var codec = Codec();
  string serialized = codec.Serialize(payload);
  int byteCount = Utf8NoBom.GetByteCount(serialized);

  // Enforce strict <= 48 KB UTF-8 ceiling: first trim oldest points, then trailing low-heat items.
  while (byteCount > MarketTrendsMaxBytes) {
   int maxPts = 0;
   for (int i = 0; i < payload.items.Count; i++) {
    int c = payload.items[i].points != null ? payload.items[i].points.Count : 0;
    if (c > maxPts) maxPts = c;
   }
   if (maxPts > 1) {
    int step = byteCount > (MarketTrendsMaxBytes + MarketTrendsMaxBytes / 4)
     ? Math.Max(1, maxPts / 4)
     : Math.Max(1, Math.Min(4, maxPts - 1));
    int targetCap = Math.Max(1, maxPts - step);
    for (int i = 0; i < payload.items.Count; i++) {
     var pts = payload.items[i].points;
     if (pts != null && pts.Count > targetCap) {
      pts.RemoveRange(0, pts.Count - targetCap);
     }
    }
   } else if (payload.items.Count > 1) {
    payload.items.RemoveAt(payload.items.Count - 1);
   } else {
    break;
   }
   serialized = codec.Serialize(payload);
   byteCount = Utf8NoBom.GetByteCount(serialized);
  }

  builtPayload = payload;
  return serialized;
 }

 internal static void WriteMarketTrendsBacklog(string backlogDir, MarketTrendsPayload payload, DateTime utcNow) {
  if (string.IsNullOrEmpty(backlogDir) || payload == null || payload.items == null || payload.items.Count == 0) return;
  try {
   var prices = new Dictionary<string, string>(payload.items.Count, StringComparer.Ordinal);
   for (int i = 0; i < payload.items.Count; i++) {
    var it = payload.items[i];
    if (it == null || string.IsNullOrWhiteSpace(it.name) || it.min_cny <= 0m) continue;
    prices[it.name] = it.min_cny.ToString("0.##", CultureInfo.InvariantCulture);
   }
   if (prices.Count == 0) return;

   Directory.CreateDirectory(backlogDir);
   string t = !string.IsNullOrWhiteSpace(payload.updated_at)
    ? payload.updated_at
    : utcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
   long ticks = utcNow.Ticks;
   string filePath = Path.Combine(backlogDir, "3-" + ticks.ToString(CultureInfo.InvariantCulture) + ".json");
   while (File.Exists(filePath)) {
    ticks++;
    filePath = Path.Combine(backlogDir, "3-" + ticks.ToString(CultureInfo.InvariantCulture) + ".json");
   }
   string batchJson = Codec().Serialize(new { index = 3, t = t, prices = prices });
   WriteAtomicUtf8NoBomWithRetry(filePath, batchJson);

   var oldFiles = Directory.GetFiles(backlogDir, "3-*.json")
    .OrderByDescending(x => x, StringComparer.Ordinal)
    .Skip(MarketTrendsBacklogMaxFiles)
    .ToArray();
   for (int i = 0; i < oldFiles.Length; i++) {
    try { File.Delete(oldFiles[i]); } catch (Exception) { }
   }
  } catch (Exception) { }
 }

 internal void RecordMarketTrendSnapshot(IList<Board> marketBoards, bool forcePoint = false) {
  if (IsDisposed || marketBoards == null || marketBoards.Count == 0) return;
  string serialized = null;
  MarketTrendsPayload builtPayload = null;
  DateTimeOffset nowUtc = DateTimeOffset.UtcNow;

  lock (marketTrendsSync) {
   try {
    string existingRaw = ReadTextReadOnlyShared(marketTrendsFile);
    serialized = BuildMarketTrendsJson(marketBoards, existingRaw, forcePoint, nowUtc, out builtPayload);
    if (string.IsNullOrEmpty(serialized) || builtPayload == null) return;
    WriteAtomicUtf8NoBomWithRetry(marketTrendsFile, serialized);
   } catch (Exception) {
    return;
   }
  }

  lock (liveCacheSync) {
   if (hasActiveView) data["market-trends.json"] = serialized;
   data["market-trends.jsonState"] = "ok";
   data["market-trends.jsonTime"] = DateTime.Now.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
  }

  bool uiVisibleAndReady = InvokeRequired ? (uiReady && hasActiveView) : CanPost;
  if (!uiVisibleAndReady) {
   WriteMarketTrendsBacklog(Backlog, builtPayload, nowUtc.UtcDateTime);
  }
 }

 internal void SyncMarketTrendsFromDisk() {
  if (IsDisposed) return;
  try {
   var freshBoards = LoadFreshMarketBoardsReadOnly(marketFile, DateTimeOffset.UtcNow);
   if (freshBoards.Count == 0) return;
   RecordMarketTrendSnapshot(freshBoards, false);
  } catch (Exception) { }
 }

 // ============================================================================
 // 2. Native Tray Subscription Expiry & Auto-Renew Guardian
 // ============================================================================

 const int SubLedgerMaxEntries = 200;
 const int SubLedgerMaxSeenEntries = 2000;

 readonly object ledgerSync = new object();
 List<SubscriptionLedgerEntry> subLedgerEntries;
 Dictionary<string, long> subLedgerSeen;
 AlertForm ledgerToast;

 string subLedgerFile {
  get { return Path.Combine(dir, "cache", "sub-ledger.json"); }
 }

 string subLedgerSeenFile {
  get { return Path.Combine(dir, "cache", "sub-ledger-seen.json"); }
 }

 public sealed class SubscriptionLedgerEntry {
  public string id { get; set; }
  public string name { get; set; }
  public string cycle { get; set; }
  public decimal priceCny { get; set; }
  public string nextDate { get; set; }
  public bool autoRenew { get; set; }
  public string channel { get; set; }
  public string note { get; set; }
 }

 public sealed class SubscriptionExpiryHit {
  public string SeenKey { get; set; }
  public SubscriptionLedgerEntry Entry { get; set; }
  public int DaysRemaining { get; set; }
 }

 static bool TryParseStrictIsoDate(string rawDate, out DateTime parsedDate) {
  parsedDate = DateTime.MinValue;
  if (string.IsNullOrWhiteSpace(rawDate)) return false;
  string trimmed = rawDate.Trim();
  if (!subLedgerIsoDateRegex.IsMatch(trimmed)) return false;
  return DateTime.TryParseExact(
   trimmed,
   "yyyy-MM-dd",
   CultureInfo.InvariantCulture,
   DateTimeStyles.None,
   out parsedDate);
 }

 static bool TryParseNonNegDecimal(object obj, out decimal value) {
  value = 0m;
  if (obj == null) return false;
  decimal parsed;
  if (!TryParseRadarDecimal(obj, out parsed)) return false;
  if (parsed < 0m || parsed > 1000000m) return false;
  value = RoundCny(parsed);
  return true;
 }

 static bool ParseLooseBool(object obj) {
  if (obj == null) return false;
  if (obj is bool) return (bool)obj;
  if (obj is int) return (int)obj != 0;
  if (obj is long) return (long)obj != 0L;
  string s = Convert.ToString(obj, CultureInfo.InvariantCulture);
  if (string.IsNullOrWhiteSpace(s)) return false;
  s = s.Trim();
  return string.Equals(s, "true", StringComparison.OrdinalIgnoreCase)
   || string.Equals(s, "1", StringComparison.Ordinal)
   || string.Equals(s, "yes", StringComparison.OrdinalIgnoreCase);
 }

 internal static List<SubscriptionLedgerEntry> ParseSubscriptionLedgerJson(string rawJson) {
  if (string.IsNullOrWhiteSpace(rawJson) || !IsLikelyValidJson(rawJson)) return null;
  try {
   object parsedObj = Codec().DeserializeObject(StripBomAndTrim(rawJson));
   IEnumerable rawItems = parsedObj as IEnumerable;
   var rootDict = parsedObj as Dictionary<string, object>;
   if (rootDict != null) {
    object candidate;
    if (rootDict.TryGetValue("items", out candidate) && candidate is IEnumerable && !(candidate is string)) {
     rawItems = (IEnumerable)candidate;
    } else if (rootDict.TryGetValue("entries", out candidate) && candidate is IEnumerable && !(candidate is string)) {
     rawItems = (IEnumerable)candidate;
    } else if (rootDict.TryGetValue("ledger", out candidate) && candidate is IEnumerable && !(candidate is string)) {
     rawItems = (IEnumerable)candidate;
    } else {
     return null;
    }
   }
   if (rawItems == null || rawItems is string) return null;

   var result = new List<SubscriptionLedgerEntry>();
   var seenIds = new HashSet<string>(StringComparer.Ordinal);
   foreach (object rowObj in rawItems) {
    if (result.Count >= SubLedgerMaxEntries) break;
    var row = rowObj as Dictionary<string, object>;
    if (row == null) continue;

    string name = SanitizeSingleLineText(GetDictString(row, "name"), 100);
    if (string.IsNullOrEmpty(name)) continue;

    string nextDateRaw = GetDictString(row, "nextDate");
    if (string.IsNullOrEmpty(nextDateRaw) && !row.ContainsKey("nextDate")) {
     nextDateRaw = GetDictString(row, "expireDate");
    }
    DateTime parsedDate;
    if (!TryParseStrictIsoDate(nextDateRaw, out parsedDate)) continue;
    string normalizedDate = parsedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    string id = SanitizeSingleLineText(GetDictString(row, "id"), 64);
    if (string.IsNullOrEmpty(id)) {
     id = "sub_" + ComputeContentFingerprint(name + "|" + normalizedDate).ToString("x16", CultureInfo.InvariantCulture);
    }
    if (!seenIds.Add(id)) continue;

    string cycle = SanitizeSingleLineText(GetDictString(row, "cycle"), 32);
    if (string.IsNullOrEmpty(cycle)) cycle = "monthly";

    decimal priceCny = 0m;
    object priceObj;
    if (row.TryGetValue("priceCny", out priceObj) && priceObj != null) {
     TryParseNonNegDecimal(priceObj, out priceCny);
    } else if (row.TryGetValue("amount", out priceObj) && priceObj != null) {
     TryParseNonNegDecimal(priceObj, out priceCny);
    }

    object autoRenewObj;
    bool autoRenew = row.TryGetValue("autoRenew", out autoRenewObj) && ParseLooseBool(autoRenewObj);

    string channel = SanitizeSingleLineText(GetDictString(row, "channel"), 64);
    string note = SanitizeSingleLineText(GetDictString(row, "note"), 200);

    result.Add(new SubscriptionLedgerEntry {
     id = id,
     name = name,
     cycle = cycle,
     priceCny = priceCny,
     nextDate = normalizedDate,
     autoRenew = autoRenew,
     channel = channel,
     note = note
    });
   }
   return result;
  } catch (Exception) {
   return null;
  }
 }

 internal static List<SubscriptionExpiryHit> EvaluateSubscriptionExpiryHits(
  IList<SubscriptionLedgerEntry> entries,
  Dictionary<string, long> seenMap,
  DateTime todayLocalDate,
  long nowMs,
  out bool seenChanged) {
  var hits = new List<SubscriptionExpiryHit>();
  seenChanged = false;
  if (seenMap == null) return hits;

  DateTime today = todayLocalDate.Date;
  var activeKeys = new HashSet<string>(StringComparer.Ordinal);

  if (entries != null && entries.Count > 0) {
   for (int i = 0; i < entries.Count; i++) {
    var entry = entries[i];
    if (entry == null || string.IsNullOrWhiteSpace(entry.id) || string.IsNullOrWhiteSpace(entry.name)) continue;
    DateTime nextDt;
    if (!TryParseStrictIsoDate(entry.nextDate, out nextDt)) continue;
    string seenKey = entry.id + "|" + nextDt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    activeKeys.Add(seenKey);

    int days = (nextDt.Date - today).Days;
    bool isDue = (days >= 0 && days <= 3) || (entry.autoRenew && days == -1);
    if (!isDue) continue;
    if (seenMap.ContainsKey(seenKey)) continue;

    seenMap[seenKey] = nowMs;
    seenChanged = true;
    hits.Add(new SubscriptionExpiryHit {
     SeenKey = seenKey,
     Entry = entry,
     DaysRemaining = days
    });
   }
  }

  List<string> staleKeys = null;
  foreach (var kv in seenMap) {
   if (!activeKeys.Contains(kv.Key)) {
    if (staleKeys == null) staleKeys = new List<string>();
    staleKeys.Add(kv.Key);
   }
  }
  if (staleKeys != null && staleKeys.Count > 0) {
   for (int i = 0; i < staleKeys.Count; i++) {
    seenMap.Remove(staleKeys[i]);
   }
   seenChanged = true;
  }

  if (seenMap.Count > SubLedgerMaxSeenEntries) {
   var trimmed = seenMap.OrderByDescending(x => x.Value).Take(SubLedgerMaxSeenEntries).ToList();
   seenMap.Clear();
   for (int i = 0; i < trimmed.Count; i++) {
    seenMap[trimmed[i].Key] = trimmed[i].Value;
   }
   seenChanged = true;
  }

  hits.Sort((a, b) => {
   int cmp = a.DaysRemaining.CompareTo(b.DaysRemaining);
   if (cmp != 0) return cmp;
   cmp = b.Entry.priceCny.CompareTo(a.Entry.priceCny);
   if (cmp != 0) return cmp;
   return string.CompareOrdinal(a.Entry.id, b.Entry.id);
  });

  return hits;
 }

 void EnsureSubLedgerStateLoaded() {
  if (subLedgerEntries == null) {
   List<SubscriptionLedgerEntry> loaded = null;
   try {
    string raw = ReadTextReadOnlyShared(subLedgerFile);
    if (!string.IsNullOrWhiteSpace(raw)) {
     loaded = ParseSubscriptionLedgerJson(raw);
    }
   } catch (Exception) {
    loaded = null;
   }
   subLedgerEntries = loaded ?? new List<SubscriptionLedgerEntry>();
  }

  if (subLedgerSeen == null) {
   Dictionary<string, long> loadedSeen = null;
   try {
    string rawSeen = ReadTextReadOnlyShared(subLedgerSeenFile);
    if (!string.IsNullOrWhiteSpace(rawSeen) && IsLikelyValidJson(rawSeen)) {
     var parsed = Codec().Deserialize<Dictionary<string, long>>(StripBomAndTrim(rawSeen));
     if (parsed != null) {
      loadedSeen = new Dictionary<string, long>(parsed, StringComparer.Ordinal);
     }
    }
   } catch (Exception) {
    loadedSeen = null;
   }
   subLedgerSeen = loadedSeen ?? new Dictionary<string, long>(StringComparer.Ordinal);
  }
 }

 internal void UpdateSubscriptionLedgerFromJson(string rawJson) {
  var parsed = ParseSubscriptionLedgerJson(rawJson);
  if (parsed == null) return;

  lock (ledgerSync) {
   EnsureSubLedgerStateLoaded();
   subLedgerEntries = parsed;
   try {
    WriteAtomicUtf8NoBomWithRetry(subLedgerFile, Codec().Serialize(subLedgerEntries));
   } catch (Exception) { }

   var activeKeys = new HashSet<string>(StringComparer.Ordinal);
   for (int i = 0; i < subLedgerEntries.Count; i++) {
    var entry = subLedgerEntries[i];
    if (entry != null && !string.IsNullOrEmpty(entry.id) && !string.IsNullOrEmpty(entry.nextDate)) {
     activeKeys.Add(entry.id + "|" + entry.nextDate);
    }
   }
   List<string> staleKeys = null;
   foreach (var key in subLedgerSeen.Keys) {
    if (!activeKeys.Contains(key)) {
     if (staleKeys == null) staleKeys = new List<string>();
     staleKeys.Add(key);
    }
   }
   if (staleKeys != null && staleKeys.Count > 0) {
    for (int i = 0; i < staleKeys.Count; i++) {
     subLedgerSeen.Remove(staleKeys[i]);
    }
    try {
     WriteAtomicUtf8NoBomWithRetry(subLedgerSeenFile, Codec().Serialize(subLedgerSeen));
    } catch (Exception) { }
   }
  }
 }

 internal void CheckSubscriptionExpiryAlerts() {
  if (IsDisposed) return;
  List<SubscriptionExpiryHit> hits;
  long nowMs = (long)(DateTime.UtcNow - epoch).TotalMilliseconds;

  lock (ledgerSync) {
   EnsureSubLedgerStateLoaded();
   bool seenChanged;
   hits = EvaluateSubscriptionExpiryHits(subLedgerEntries, subLedgerSeen, DateTime.Now.Date, nowMs, out seenChanged);
   if (seenChanged) {
    try {
     WriteAtomicUtf8NoBomWithRetry(subLedgerSeenFile, Codec().Serialize(subLedgerSeen));
    } catch (Exception) { }
   }
  }

  if (hits != null && hits.Count > 0) {
   PopupSubscriptionExpiryHits(hits);
  }
 }

 static string FormatSubscriptionHitSummary(List<SubscriptionExpiryHit> hits) {
  var first = hits[0];
  var entry = first.Entry;
  string timing;
  if (first.DaysRemaining == -1) {
   timing = "昨日自动续费（" + entry.nextDate + "）";
  } else if (first.DaysRemaining == 0) {
   timing = "今日到期（" + entry.nextDate + "）";
  } else {
   timing = "还有 " + first.DaysRemaining.ToString(CultureInfo.InvariantCulture) + " 天到期（" + entry.nextDate + "）";
  }
  string pricePart = entry.priceCny > 0m
   ? " · ¥" + entry.priceCny.ToString("0.##", CultureInfo.InvariantCulture)
   : "";
  string renewPart = entry.autoRenew ? " · 自动续费" : "";
  string line = entry.name + " " + timing + pricePart + renewPart;
  if (hits.Count > 1) {
   line += "\n另有 " + (hits.Count - 1).ToString(CultureInfo.InvariantCulture) + " 项订阅即将到期";
  }
  return line;
 }

 void PopupSubscriptionExpiryHits(List<SubscriptionExpiryHit> hits) {
  if (IsDisposed || Disposing || hits == null || hits.Count == 0) return;
  if (InvokeRequired) {
   try {
    BeginInvoke((Action)(() => PopupSubscriptionExpiryHits(hits)));
   } catch (Exception) { }
   return;
  }

  try {
   if (ledgerToast != null && !ledgerToast.IsDisposed) {
    ledgerToast.Close();
   }
   var f = ledgerToast = new AlertForm {
    FormBorderStyle = FormBorderStyle.None,
    ShowInTaskbar = false,
    TopMost = true,
    StartPosition = FormStartPosition.Manual,
    BackColor = Color.FromArgb(16, 29, 53)
   };

   float scale = 1f;
   try {
    using (var g = CreateGraphics()) scale = g.DpiX / 96f;
   } catch (Exception) {
    scale = 1f;
   }
   Func<int, int> px = v => (int)Math.Round(v * scale);

   var area = Screen.FromControl(this).WorkingArea;
   f.ClientSize = new Size(px(372), px(152));

   int gap = px(10);
   int bottomEdge = area.Bottom - px(15);
   if (toast != null && !toast.IsDisposed && toast.Visible) {
    bottomEdge = Math.Min(bottomEdge, toast.Top - gap);
   }
   if (priceToast != null && !priceToast.IsDisposed && priceToast.Visible) {
    bottomEdge = Math.Min(bottomEdge, priceToast.Top - gap);
   }
   int topY = Math.Max(area.Top + px(15), bottomEdge - f.Height);
   f.Location = new Point(area.Right - f.Width - px(15), topY);

   f.Paint += (s, e) => {
    using (var borderPen = new Pen(Color.FromArgb(120, 88, 36), 1)) {
     e.Graphics.DrawRectangle(borderPen, 0, 0, f.ClientSize.Width - 1, f.ClientSize.Height - 1);
    }
   };

   var accentBar = new Panel {
    BackColor = Color.FromArgb(245, 158, 11),
    Bounds = new Rectangle(0, 0, f.ClientSize.Width, Math.Max(3, px(3)))
   };

   var headFont = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold);
   var descFont = new Font("Microsoft YaHei UI", 9.5f);
   var btnFont = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);

   string headText = "订阅账本  ·  " + hits.Count.ToString(CultureInfo.InvariantCulture) + " 项到期提醒";
   string descText = FormatSubscriptionHitSummary(hits);

   var head = new Label {
    Text = headText,
    ForeColor = Color.FromArgb(251, 191, 36),
    Font = headFont,
    UseMnemonic = false,
    Bounds = new Rectangle(px(16), px(14), px(302), px(26))
   };

   var desc = new Label {
    Text = descText,
    ForeColor = Color.FromArgb(254, 243, 199),
    AutoEllipsis = true,
    UseMnemonic = false,
    Font = descFont,
    Bounds = new Rectangle(px(16), px(45), px(340), px(52))
   };

   var open = new Button {
    Text = "查看账本 →",
    FlatStyle = FlatStyle.Flat,
    BackColor = Color.FromArgb(245, 158, 11),
    ForeColor = Color.FromArgb(18, 22, 32),
    Font = btnFont,
    Cursor = Cursors.Hand,
    Bounds = new Rectangle(px(16), px(108), px(116), px(31))
   };
   open.FlatAppearance.BorderSize = 0;

   var close = new Button {
    Text = "×",
    FlatStyle = FlatStyle.Flat,
    ForeColor = Color.FromArgb(186, 204, 226),
    Bounds = new Rectangle(px(332), px(9), px(31), px(28))
   };
   close.FlatAppearance.BorderSize = 0;
   close.Click += (s, e) => {
    try { f.Close(); } catch (Exception) { }
   };

   open.Click += (s, e) => {
    try {
     f.Close();
     pendingPriceAlertKey = null;
     pendingNavPage = 3;
     pendingHostCommand = "open-sub-ledger";
     RestoreWindow();
     if (CanPost) SendAlerts();
    } catch (Exception) { }
   };

   f.Controls.AddRange(new Control[] { accentBar, head, desc, open, close });

   var timeout = new System.Windows.Forms.Timer { Interval = 18000 };
   timeout.Tick += (s, e) => {
    try { f.Close(); } catch (Exception) { }
   };
   FormClosedEventHandler ownerClosedHandler = null;
   ownerClosedHandler = (s, e) => {
    try {
     if (!f.IsDisposed) f.Close();
    } catch (Exception) { }
   };
   FormClosed += ownerClosedHandler;
   f.FormClosed += (s, e) => {
    try { FormClosed -= ownerClosedHandler; } catch (Exception) { }
    timeout.Dispose();
    headFont.Dispose();
    descFont.Dispose();
    btnFont.Dispose();
   };

   f.Show();
   timeout.Start();
  } catch (Exception) { }
 }

 // ============================================================================
 // 3. AI Coding IDE & CLI Agent Subscription Radar
 // ============================================================================

 internal static readonly TimeSpan CodingPlansTtl = TimeSpan.FromMinutes(120);

 const int CodingPlansMaxBytes = 32 * 1024;
 const decimal CodingPlansFallbackUsdCny = 7.25m;
 const decimal CodingPlansMinUsdCny = 6.0m;
 const decimal CodingPlansMaxUsdCny = 8.5m;
 const decimal CodingPlansMonthlyTokensM = 30m;
 const decimal CodingPlansInputShare = 0.85m;
 const decimal CodingPlansCacheHitShare = 0.50m;
 const decimal CodingPlansOutputShare = 0.15m;
 const decimal CodingPlansDefaultCacheDiscount = 0.10m;

 readonly object codingPlansSync = new object();

 public sealed class CodingPlanRadarItem {
  public string id { get; set; }
  public string tool { get; set; }
  public string tier { get; set; }
  public string vendor { get; set; }
  public string category { get; set; }
  public decimal official_usd_mo { get; set; }
  public decimal official_cny_mo { get; set; }
  public string quota_summary { get; set; }
  public string[] core_models { get; set; }
  public string market_key { get; set; }
  public decimal? market_best_cny { get; set; }
  public string market_best_source { get; set; }
  public decimal save_pct { get; set; }
  public string api_equiv_model { get; set; }
  public decimal? api_30m_cny { get; set; }
  public string verdict { get; set; }
  public string url { get; set; }
 }

 public sealed class CodingPlansRadarPayload {
  public string updated_at { get; set; }
  public decimal usd_cny { get; set; }
  public List<CodingPlanRadarItem> plans { get; set; }
 }

 sealed class CodingPlanBenchmarkSpec {
  public string Id;
  public string Tool;
  public string Tier;
  public string Vendor;
  public string Category;
  public decimal OfficialUsdMo;
  public decimal? FixedOfficialCnyMo;
  public string QuotaSummary;
  public string[] CoreModels;
  public string MarketKey;
  public string[] MarketAliases;
  public string[] ApiModelCandidates;
  public string Url;
 }

 sealed class RadarModelPriceInfo {
  public string Id;
  public decimal InputUsd1M;
  public decimal OutputUsd1M;
  public decimal? CacheReadUsd1M;
 }

 static readonly CodingPlanBenchmarkSpec[] codingPlanBenchmarks = {
  new CodingPlanBenchmarkSpec {
   Id = "cursor-pro",
   Tool = "Cursor",
   Tier = "Pro",
   Vendor = "Anysphere",
   Category = "IDE",
   OfficialUsdMo = 20m,
   QuotaSummary = "含 $20 旗舰模型额度与不限次 Tab 自动补全、Agent 模式",
   CoreModels = new[] { "Claude Sonnet", "GPT-5", "Gemini Pro" },
   MarketKey = "cursor pro",
   MarketAliases = new[] { "cursor pro" },
   ApiModelCandidates = new[] { "anthropic/claude-sonnet-4.6", "anthropic/claude-sonnet-5.6", "anthropic/claude-sonnet-5", "openai/gpt-5.4" },
   Url = "https://cursor.com/pricing"
  },
  new CodingPlanBenchmarkSpec {
   Id = "cursor-ultra",
   Tool = "Cursor",
   Tier = "Ultra",
   Vendor = "Anysphere",
   Category = "IDE",
   OfficialUsdMo = 200m,
   QuotaSummary = "Pro 20 倍旗舰模型用量池，优先体验新功能与高并发 Agent",
   CoreModels = new[] { "Claude Opus", "Claude Sonnet", "GPT-5" },
   MarketKey = "cursor ultra",
   MarketAliases = new[] { "cursor ultra" },
   ApiModelCandidates = new[] { "anthropic/claude-opus-4.6", "anthropic/claude-opus-5.6", "anthropic/claude-opus-5", "anthropic/claude-sonnet-4.6" },
   Url = "https://cursor.com/pricing"
  },
  new CodingPlanBenchmarkSpec {
   Id = "windsurf-pro",
   Tool = "Windsurf",
   Tier = "Pro",
   Vendor = "Codeium",
   Category = "IDE",
   OfficialUsdMo = 15m,
   QuotaSummary = "每月 500 Cascade 提示积分，含快速补全与多文件编辑",
   CoreModels = new[] { "SWE-1", "Claude Sonnet", "GPT-5" },
   MarketKey = "windsurf pro",
   MarketAliases = new[] { "windsurf pro", "windsurf" },
   ApiModelCandidates = new[] { "anthropic/claude-sonnet-4.6", "anthropic/claude-sonnet-5.6", "openai/gpt-5.4" },
   Url = "https://windsurf.com/pricing"
  },
  new CodingPlanBenchmarkSpec {
   Id = "claude-pro",
   Tool = "Claude (Claude Code)",
   Tier = "Pro",
   Vendor = "Anthropic",
   Category = "CLI Agent",
   OfficialUsdMo = 20m,
   QuotaSummary = "5 小时滚动会话窗口，支持终端 Claude Code 与网页端共用额度",
   CoreModels = new[] { "Claude Sonnet", "Claude Haiku" },
   MarketKey = "claude pro",
   MarketAliases = new[] { "claude pro" },
   ApiModelCandidates = new[] { "anthropic/claude-sonnet-4.6", "anthropic/claude-sonnet-5.6", "anthropic/claude-sonnet-5" },
   Url = "https://www.anthropic.com/pricing"
  },
  new CodingPlanBenchmarkSpec {
   Id = "claude-max-5x",
   Tool = "Claude (Claude Code)",
   Tier = "Max 5x",
   Vendor = "Anthropic",
   Category = "CLI Agent",
   OfficialUsdMo = 100m,
   QuotaSummary = "Pro 5 倍用量上限，适合高频 Claude Code 仓库重构与长会话",
   CoreModels = new[] { "Claude Opus", "Claude Sonnet" },
   MarketKey = "claude max 5x",
   MarketAliases = new[] { "claude max 5x" },
   ApiModelCandidates = new[] { "anthropic/claude-sonnet-4.6", "anthropic/claude-opus-4.6", "anthropic/claude-sonnet-5.6" },
   Url = "https://www.anthropic.com/pricing"
  },
  new CodingPlanBenchmarkSpec {
   Id = "claude-max-20x",
   Tool = "Claude (Claude Code)",
   Tier = "Max 20x",
   Vendor = "Anthropic",
   Category = "CLI Agent",
   OfficialUsdMo = 200m,
   QuotaSummary = "Pro 20 倍高并发额度，重度 Opus / 多 Agent 并行开发主力",
   CoreModels = new[] { "Claude Opus", "Claude Sonnet" },
   MarketKey = "claude max 20x",
   MarketAliases = new[] { "claude max 20x" },
   ApiModelCandidates = new[] { "anthropic/claude-opus-4.6", "anthropic/claude-opus-5.6", "anthropic/claude-opus-5" },
   Url = "https://www.anthropic.com/pricing"
  },
  new CodingPlanBenchmarkSpec {
   Id = "chatgpt-plus-codex",
   Tool = "ChatGPT (Codex)",
   Tier = "Plus",
   Vendor = "OpenAI",
   Category = "CLI Agent",
   OfficialUsdMo = 20m,
   QuotaSummary = "含 Codex CLI 与云端沙盒编程任务配额，叠加 ChatGPT Plus 对话",
   CoreModels = new[] { "GPT-5.4", "GPT-5", "o4-mini" },
   MarketKey = "gpt plus",
   MarketAliases = new[] { "gpt plus", "chatgpt plus" },
   ApiModelCandidates = new[] { "openai/gpt-5.4", "openai/gpt-5", "openai/gpt-4.1", "openai/gpt-4o" },
   Url = "https://openai.com/chatgpt/pricing/"
  },
  new CodingPlanBenchmarkSpec {
   Id = "chatgpt-pro-codex",
   Tool = "ChatGPT (Codex)",
   Tier = "Pro",
   Vendor = "OpenAI",
   Category = "CLI Agent",
   OfficialUsdMo = 200m,
   QuotaSummary = "高并发 Codex CLI / 云端 Agent 与深度推理 Pro 模型优先配额",
   CoreModels = new[] { "GPT-5.4", "o3", "GPT-5.5 Pro" },
   MarketKey = "gpt pro 200",
   MarketAliases = new[] { "gpt pro 200", "chatgpt pro 200" },
   ApiModelCandidates = new[] { "openai/gpt-5.4", "openai/gpt-5.5", "openai/o3", "openai/gpt-5" },
   Url = "https://openai.com/chatgpt/pricing/"
  },
  new CodingPlanBenchmarkSpec {
   Id = "github-copilot-pro",
   Tool = "GitHub Copilot",
   Tier = "Pro",
   Vendor = "GitHub",
   Category = "Plugin",
   OfficialUsdMo = 10m,
   QuotaSummary = "不限次基础补全与对话，每月 300 次高级模型请求，覆盖主流 IDE",
   CoreModels = new[] { "GPT-4.1", "Claude Sonnet", "Gemini Pro" },
   MarketKey = "github copilot pro",
   MarketAliases = new[] { "github copilot pro", "github copilot" },
   ApiModelCandidates = new[] { "openai/gpt-4.1", "openai/gpt-5", "anthropic/claude-sonnet-4.6" },
   Url = "https://github.com/features/copilot/plans"
  },
  new CodingPlanBenchmarkSpec {
   Id = "github-copilot-pro-plus",
   Tool = "GitHub Copilot",
   Tier = "Pro+",
   Vendor = "GitHub",
   Category = "Plugin",
   OfficialUsdMo = 39m,
   QuotaSummary = "每月 1500 次高级模型请求，解锁全量旗舰模型与 Copilot Coding Agent",
   CoreModels = new[] { "Claude Opus", "Claude Sonnet", "o3" },
   MarketKey = "github copilot pro+",
   MarketAliases = new[] { "github copilot pro+", "github copilot pro plus" },
   ApiModelCandidates = new[] { "anthropic/claude-sonnet-4.6", "openai/gpt-5.4", "openai/gpt-4.1" },
   Url = "https://github.com/features/copilot/plans"
  },
  new CodingPlanBenchmarkSpec {
   Id = "augment-developer",
   Tool = "Augment Code",
   Tier = "Developer",
   Vendor = "Augment",
   Category = "Plugin",
   OfficialUsdMo = 50m,
   QuotaSummary = "每月 600 条高上下文 Agent 消息，深度全仓库索引适配大项目",
   CoreModels = new[] { "Claude Sonnet", "Augment Context Engine" },
   MarketKey = "augment code",
   MarketAliases = new[] { "augment code", "augment developer", "augment" },
   ApiModelCandidates = new[] { "anthropic/claude-sonnet-4.6", "anthropic/claude-sonnet-5.6", "openai/gpt-5.4" },
   Url = "https://www.augmentcode.com/pricing"
  },
  new CodingPlanBenchmarkSpec {
   Id = "trae-pro",
   Tool = "Trae",
   Tier = "Pro",
   Vendor = "ByteDance",
   Category = "IDE",
   OfficialUsdMo = 10m,
   QuotaSummary = "每月 600 次快速旗舰请求 + 不限次慢速补全，支持 SOLO 与多模型切换",
   CoreModels = new[] { "Claude Sonnet", "GPT-5", "DeepSeek V3" },
   MarketKey = "trae ai",
   MarketAliases = new[] { "trae pro", "trae ai", "trae" },
   ApiModelCandidates = new[] { "anthropic/claude-sonnet-4.6", "bytedance-seed/seed-2-1-turbo", "deepseek/deepseek-v3.2" },
   Url = "https://www.trae.ai/pricing"
  },
  new CodingPlanBenchmarkSpec {
   Id = "jetbrains-ai-pro",
   Tool = "JetBrains AI",
   Tier = "Pro",
   Vendor = "JetBrains",
   Category = "Plugin",
   OfficialUsdMo = 10m,
   QuotaSummary = "深度集成 IDEA / Rider / PyCharm，含云端配额与 Junie Agent 支持",
   CoreModels = new[] { "Claude Sonnet", "GPT-4.1", "Gemini Pro" },
   MarketKey = "jetbrains ai",
   MarketAliases = new[] { "jetbrains ai pro", "jetbrains ai" },
   ApiModelCandidates = new[] { "openai/gpt-4.1", "anthropic/claude-sonnet-4.6", "openai/gpt-4o" },
   Url = "https://www.jetbrains.com/ai-ides/buy/"
  },
  new CodingPlanBenchmarkSpec {
   Id = "zhipu-glm-coding",
   Tool = "智谱 GLM",
   Tier = "Coding Plan",
   Vendor = "智谱 AI",
   Category = "CLI Agent",
   OfficialUsdMo = 0m,
   FixedOfficialCnyMo = 49m,
   QuotaSummary = "国产高性价比包月编程套餐，原生兼容 Claude Code / Cline / Roo Code",
   CoreModels = new[] { "GLM-5", "GLM-4.7" },
   MarketKey = "智谱 glm",
   MarketAliases = new[] { "智谱 glm", "glm coding", "glm" },
   ApiModelCandidates = new[] { "z-ai/glm-5", "z-ai/glm-5.2", "z-ai/glm-4.7", "z-ai/glm-5.4" },
   Url = "https://bigmodel.cn/glm-coding"
  }
 };

 static bool TryExtractUsdCnyFromFile(string filePath, out decimal rate) {
  rate = 0m;
  if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return false;
  try {
   string head;
   using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
   using (var sr = new StreamReader(fs, Encoding.UTF8, true)) {
    char[] buf = new char[2048];
    int n = sr.Read(buf, 0, buf.Length);
    head = new string(buf, 0, n);
   }
   var m = codingPlansUsdCnyRegex.Match(head);
   decimal parsed;
   if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)) {
    if (parsed >= CodingPlansMinUsdCny && parsed <= CodingPlansMaxUsdCny) {
     rate = NormalizeRadarDecimal(parsed);
     return true;
    }
    return false;
   }
   string full = ReadTextReadOnlyShared(filePath);
   if (IsLikelyValidJson(full)) {
    var root = Codec().DeserializeObject(StripBomAndTrim(full)) as Dictionary<string, object>;
    object rateObj;
    if (root != null && root.TryGetValue("usd_cny", out rateObj) && TryParseRadarDecimal(rateObj, out parsed)) {
     if (parsed >= CodingPlansMinUsdCny && parsed <= CodingPlansMaxUsdCny) {
      rate = NormalizeRadarDecimal(parsed);
      return true;
     }
    }
   }
  } catch (Exception) { }
  return false;
 }

 internal static decimal ReadCodingPlansUsdCny(string cacheDir) {
  if (!string.IsNullOrEmpty(cacheDir)) {
   decimal rate;
   if (TryExtractUsdCnyFromFile(Path.Combine(cacheDir, "live-sms-prices.json"), out rate)) {
    return rate;
   }
   if (TryExtractUsdCnyFromFile(Path.Combine(cacheDir, "live-model-radar.json"), out rate)) {
    return rate;
   }
  }
  return CodingPlansFallbackUsdCny;
 }

 static Dictionary<string, RadarModelPriceInfo> ParseModelRadarPricesMap(string modelRadarRawJson) {
  var map = new Dictionary<string, RadarModelPriceInfo>(StringComparer.OrdinalIgnoreCase);
  if (string.IsNullOrWhiteSpace(modelRadarRawJson) || !IsLikelyValidJson(modelRadarRawJson)) return map;
  try {
   var root = Codec().DeserializeObject(StripBomAndTrim(modelRadarRawJson)) as Dictionary<string, object>;
   object modelsObj;
   if (root == null || !root.TryGetValue("models", out modelsObj)) return map;
   var modelsList = modelsObj as IEnumerable;
   if (modelsList == null) return map;

   foreach (object itemObj in modelsList) {
    var row = itemObj as Dictionary<string, object>;
    if (row == null) continue;
    string id = GetDictString(row, "id").Trim();
    if (string.IsNullOrEmpty(id)) continue;

    decimal inputUsd, outputUsd;
    object inObj, outObj, cacheObj;
    if (!row.TryGetValue("input_usd_1m", out inObj) || !TryParseRadarDecimal(inObj, out inputUsd) || inputUsd < 0m) continue;
    if (!row.TryGetValue("output_usd_1m", out outObj) || !TryParseRadarDecimal(outObj, out outputUsd) || outputUsd < 0m) continue;

    decimal? cacheReadUsd = null;
    decimal parsedCache;
    if (row.TryGetValue("cache_read_usd_1m", out cacheObj) && cacheObj != null && TryParseRadarDecimal(cacheObj, out parsedCache) && parsedCache >= 0m) {
     cacheReadUsd = parsedCache;
    }

    map[id] = new RadarModelPriceInfo {
     Id = id,
     InputUsd1M = inputUsd,
     OutputUsd1M = outputUsd,
     CacheReadUsd1M = cacheReadUsd
    };
   }
  } catch (Exception) { }
  return map;
 }

 internal static decimal ComputeApi30mMonthlyCny(decimal inputUsd1M, decimal outputUsd1M, decimal? cacheReadUsd1M, decimal usdCny) {
  decimal effectiveCacheRead = (cacheReadUsd1M.HasValue && cacheReadUsd1M.Value >= 0m)
   ? cacheReadUsd1M.Value
   : (inputUsd1M * CodingPlansDefaultCacheDiscount);
  decimal inputM = CodingPlansMonthlyTokensM * CodingPlansInputShare;
  decimal uncachedInputM = inputM * (1m - CodingPlansCacheHitShare);
  decimal cachedInputM = inputM * CodingPlansCacheHitShare;
  decimal outputM = CodingPlansMonthlyTokensM * CodingPlansOutputShare;
  decimal totalUsd = (uncachedInputM * inputUsd1M) + (cachedInputM * effectiveCacheRead) + (outputM * outputUsd1M);
  return RoundCny(totalUsd * usdCny);
 }

 static RadarModelPriceInfo ResolveEquivModel(string[] candidates, Dictionary<string, RadarModelPriceInfo> modelMap) {
  if (candidates == null || modelMap == null || modelMap.Count == 0) return null;
  for (int i = 0; i < candidates.Length; i++) {
   string cand = candidates[i];
   if (string.IsNullOrEmpty(cand)) continue;
   RadarModelPriceInfo info;
   if (modelMap.TryGetValue(cand, out info)) return info;
  }
  return null;
 }

 static MarketProductAggregate ResolveCodingPlanMarketMatch(
  CodingPlanBenchmarkSpec spec,
  Dictionary<string, MarketProductAggregate> aggregates,
  decimal officialCny) {
  if (spec == null || aggregates == null || aggregates.Count == 0 || officialCny <= 0m) return null;
  decimal minPlausible = officialCny * 0.15m;
  decimal maxPlausible = officialCny * 2.0m;

  var keysToCheck = new List<string>();
  if (!string.IsNullOrEmpty(spec.MarketKey)) keysToCheck.Add(NormalizeProductKey(CanonicalizeProductKey(spec.MarketKey)));
  if (spec.MarketAliases != null) {
   for (int i = 0; i < spec.MarketAliases.Length; i++) {
    string norm = NormalizeProductKey(CanonicalizeProductKey(spec.MarketAliases[i]));
    if (!string.IsNullOrEmpty(norm) && !keysToCheck.Contains(norm)) {
     keysToCheck.Add(norm);
    }
   }
  }

  MarketProductAggregate best = null;
  for (int i = 0; i < keysToCheck.Count; i++) {
   MarketProductAggregate agg;
   if (!aggregates.TryGetValue(keysToCheck[i], out agg) || agg == null) continue;
   if (agg.MinCny < minPlausible || agg.MinCny > maxPlausible) continue;
   if (best == null || agg.MinCny < best.MinCny) {
    best = agg;
   }
  }
  return best;
 }

 static string FormatMarketBestSource(string site, string shop) {
  string s = (site ?? "").Trim();
  string sh = (shop ?? "").Trim();
  if (s.Length > 0 && sh.Length > 0) return s + " · " + sh;
  if (s.Length > 0) return s;
  return sh;
 }

 static string BuildCodingPlanVerdict(decimal officialCny, decimal? marketBestCny, decimal savePct, decimal? api30mCny) {
  decimal effectiveSubCny = (marketBestCny.HasValue && marketBestCny.Value > 0m && marketBestCny.Value < officialCny)
   ? marketBestCny.Value
   : officialCny;
  if (api30mCny.HasValue && api30mCny.Value > 0m && api30mCny.Value < effectiveSubCny * 0.85m) {
   return "轻度走API更省";
  }
  if (savePct >= 5m) {
   decimal wholePct = Math.Round(savePct, 0, MidpointRounding.AwayFromZero);
   return "卡网省" + wholePct.ToString("0", CultureInfo.InvariantCulture) + "%优先";
  }
  if (api30mCny.HasValue && api30mCny.Value > 0m && api30mCny.Value < officialCny) {
   return "轻度走API更省";
  }
  return "官订更划算";
 }

 internal static string BuildCodingPlansRadarJson(
  IList<Board> marketBoards,
  string modelRadarRawJson,
  decimal usdCny,
  DateTimeOffset nowUtc) {
  decimal safeUsdCny = (usdCny >= CodingPlansMinUsdCny && usdCny <= CodingPlansMaxUsdCny)
   ? NormalizeRadarDecimal(usdCny)
   : CodingPlansFallbackUsdCny;

  var marketAggregates = AggregateStrictMarketProducts(marketBoards, nowUtc);
  var modelMap = ParseModelRadarPricesMap(modelRadarRawJson);
  var plans = new List<CodingPlanRadarItem>(codingPlanBenchmarks.Length);

  for (int i = 0; i < codingPlanBenchmarks.Length; i++) {
   var spec = codingPlanBenchmarks[i];
   decimal officialCny;
   decimal officialUsd;
   if (spec.FixedOfficialCnyMo.HasValue && spec.FixedOfficialCnyMo.Value > 0m) {
    officialCny = RoundCny(spec.FixedOfficialCnyMo.Value);
    officialUsd = RoundCny(officialCny / safeUsdCny);
   } else {
    officialUsd = RoundCny(spec.OfficialUsdMo);
    officialCny = RoundCny(officialUsd * safeUsdCny);
   }

   var mkMatch = ResolveCodingPlanMarketMatch(spec, marketAggregates, officialCny);
   decimal? marketBestCny = null;
   string marketBestSource = null;
   decimal savePct = 0m;
   if (mkMatch != null) {
    marketBestCny = mkMatch.MinCny;
    marketBestSource = FormatMarketBestSource(mkMatch.BestSite, mkMatch.BestShop);
    if (officialCny > 0m && mkMatch.MinCny < officialCny) {
     savePct = Math.Round((officialCny - mkMatch.MinCny) / officialCny * 100m, 1, MidpointRounding.AwayFromZero);
    }
   }

   var modelInfo = ResolveEquivModel(spec.ApiModelCandidates, modelMap);
   string apiEquivModel = modelInfo != null
    ? modelInfo.Id
    : (spec.ApiModelCandidates != null && spec.ApiModelCandidates.Length > 0 ? spec.ApiModelCandidates[0] : "");
   decimal? api30mCny = modelInfo != null
    ? (decimal?)ComputeApi30mMonthlyCny(modelInfo.InputUsd1M, modelInfo.OutputUsd1M, modelInfo.CacheReadUsd1M, safeUsdCny)
    : null;

   string verdict = BuildCodingPlanVerdict(officialCny, marketBestCny, savePct, api30mCny);
   string safeUrl = SanitizeSafeHttpsUrl(spec.Url);

   plans.Add(new CodingPlanRadarItem {
    id = spec.Id,
    tool = spec.Tool,
    tier = spec.Tier,
    vendor = spec.Vendor,
    category = spec.Category,
    official_usd_mo = officialUsd,
    official_cny_mo = officialCny,
    quota_summary = spec.QuotaSummary,
    core_models = spec.CoreModels ?? new string[0],
    market_key = spec.MarketKey,
    market_best_cny = marketBestCny,
    market_best_source = marketBestSource,
    save_pct = savePct,
    api_equiv_model = apiEquivModel,
    api_30m_cny = api30mCny,
    verdict = verdict,
    url = safeUrl
   });
  }

  var payload = new CodingPlansRadarPayload {
   updated_at = nowUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
   usd_cny = safeUsdCny,
   plans = plans
  };

  var codec = Codec();
  string serialized = codec.Serialize(payload);
  if (Utf8NoBom.GetByteCount(serialized) > CodingPlansMaxBytes) {
   for (int i = 0; i < payload.plans.Count; i++) {
    payload.plans[i].quota_summary = SanitizeSingleLineText(payload.plans[i].quota_summary, 48);
   }
   serialized = codec.Serialize(payload);
  }
  return serialized;
 }

 internal static string BuildCodingPlansRadarJsonFromCacheDir(string cacheDir, DateTimeOffset nowUtc) {
  decimal usdCny = ReadCodingPlansUsdCny(cacheDir);
  string marketsPath = string.IsNullOrEmpty(cacheDir) ? null : Path.Combine(cacheDir, "markets-v1.json");
  string modelRadarPath = string.IsNullOrEmpty(cacheDir) ? null : Path.Combine(cacheDir, "live-model-radar.json");
  var freshBoards = LoadFreshMarketBoardsReadOnly(marketsPath, nowUtc);
  string modelRadarRaw = ReadTextReadOnlyShared(modelRadarPath);
  return BuildCodingPlansRadarJson(freshBoards, modelRadarRaw, usdCny, nowUtc);
 }

 internal async Task SyncCodingPlansRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-coding-plans.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, CodingPlansTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["coding-plans.jsonState"] = "ok";
    data["coding-plans.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
   }
   return;
  }

  try {
   string payload = await Task.Run(() => BuildCodingPlansRadarJsonFromCacheDir(cacheDir, DateTimeOffset.UtcNow));
   if (IsDisposed) return;
   if (!IsLikelyValidJson(payload) || Utf8NoBom.GetByteCount(payload) > CodingPlansMaxBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["coding-plans.jsonState"] = "error"; }
    }
    return;
   }

   lock (codingPlansSync) {
    WriteAtomicUtf8NoBomWithRetry(livePath, payload);
   }

   lock (liveCacheSync) {
    if (hasActiveView) data["coding-plans.json"] = payload;
    data["coding-plans.jsonState"] = "ok";
    data["coding-plans.jsonTime"] = DateTime.Now.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
   }
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["coding-plans.jsonState"] = "error"; }
   }
  }
 }
}
