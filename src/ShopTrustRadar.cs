using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

partial class PriceMemoLive {
 // ============================================================================
 // Cross-Site Shop Reputation & Anomaly Risk Control Radar
 // ============================================================================

 const int ShopTrustTopTrustedCap = 75;
 const int ShopTrustTopRiskOrVolumeCap = 25;
 const int ShopTrustMaxBytes = 42 * 1024;
 const decimal ShopTrustOutlierFloorRatio = 0.35m;
 const int ShopTrustMinProductSamplesForMedian = 3;
 const int ShopTrustDefaultSampleProducts = 4;
 const int ShopTrustMaxShopNameLen = 52;
 const int ShopTrustMaxProductNameLen = 32;

 static readonly Regex shopTrustWhitespaceRegex = new Regex(@"\s+", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));

 readonly object shopTrustSync = new object();

 string shopTrustFile {
  get { return Path.Combine(dir, "cache", "live-shop-trust.json"); }
 }

 public sealed class ShopTrustEntry {
  public string shop { get; set; }
  public List<string> sites { get; set; }
  public int site_count { get; set; }
  public int offer_count { get; set; }
  public int in_stock_count { get; set; }
  public int product_count { get; set; }
  public int auto_delivery_pct { get; set; }
  public int long_warranty_pct { get; set; }
  public int no_warranty_pct { get; set; }
  public int outlier_low_count { get; set; }
  public int trust_score { get; set; }
  public string tier { get; set; }
  public List<string> risk_flags { get; set; }
  public List<string> sample_products { get; set; }
 }

 public sealed class ShopTrustPayload {
  public string updated_at { get; set; }
  public int total_shops { get; set; }
  public int total_offers { get; set; }
  public List<ShopTrustEntry> shops { get; set; }
 }

 sealed class ShopTrustAccumulator {
  public string Key;
  public Dictionary<string, int> DisplayNameCounts = new Dictionary<string, int>(StringComparer.Ordinal);
  public HashSet<string> Sites = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  public HashSet<string> ProductKeys = new HashSet<string>(StringComparer.Ordinal);
  public Dictionary<string, int> ProductDisplayCounts = new Dictionary<string, int>(StringComparer.Ordinal);
  public Dictionary<string, int> FallbackProductCounts = new Dictionary<string, int>(StringComparer.Ordinal);
  public int OfferCount;
  public int InStockCount;
  public int AutoCount;
  public int LongWarrantyCount;
  public int NoWarrantyCount;
  public int EphemeralCount;
  public int OutlierLowCount;
 }

 static string NormalizeShopDisplayName(string rawShop, int maxLen) {
  if (string.IsNullOrWhiteSpace(rawShop)) return "";
  string norm = rawShop.Normalize(NormalizationForm.FormKC);
  string collapsed;
  try {
   collapsed = shopTrustWhitespaceRegex.Replace(norm, " ");
  } catch (RegexMatchTimeoutException) {
   collapsed = norm;
  }
  return SanitizeSingleLineText(collapsed, maxLen);
 }

 static int ComputeShopPct(int part, int total) {
  if (total <= 0 || part <= 0) return 0;
  int pct = (int)Math.Round(100.0 * part / total, MidpointRounding.AwayFromZero);
  if (pct < 0) return 0;
  if (pct > 100) return 100;
  return pct;
 }

 static int GetShopSiteSortOrder(string site) {
  if (!string.IsNullOrEmpty(site) && brands != null) {
   for (int i = 0; i < brands.Length; i++) {
    if (string.Equals(brands[i], site, StringComparison.OrdinalIgnoreCase)) return i;
   }
  }
  return 1000;
 }

 static string PickBestShopDisplayName(Dictionary<string, int> counts, string fallbackKey) {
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
  return best;
 }

 static List<string> PickTopShopProducts(ShopTrustAccumulator acc, int maxCount) {
  var source = acc.ProductDisplayCounts.Count > 0 ? acc.ProductDisplayCounts : acc.FallbackProductCounts;
  if (source.Count == 0 || maxCount <= 0) return new List<string>();
  var list = source.ToList();
  list.Sort((a, b) => {
   int cmp = b.Value.CompareTo(a.Value);
   if (cmp != 0) return cmp;
   return string.CompareOrdinal(a.Key, b.Key);
  });
  int take = Math.Min(maxCount, list.Count);
  var result = new List<string>(take);
  for (int i = 0; i < take; i++) {
   result.Add(list[i].Key);
  }
  return result;
 }

 static bool IsSubstantiveShopRiskFlag(string flag) {
  return string.Equals(flag, "含异常低价噪音", StringComparison.Ordinal)
   || string.Equals(flag, "无质保占比高", StringComparison.Ordinal)
   || string.Equals(flag, "缺货率高", StringComparison.Ordinal);
 }

 static int GetShopRiskPoolPriority(ShopTrustEntry entry) {
  if (entry == null) return 0;
  bool hasSubstantive = string.Equals(entry.tier, "低价无保需谨慎", StringComparison.Ordinal);
  if (!hasSubstantive && entry.risk_flags != null) {
   for (int i = 0; i < entry.risk_flags.Count; i++) {
    if (IsSubstantiveShopRiskFlag(entry.risk_flags[i])) {
     hasSubstantive = true;
     break;
    }
   }
  }
  if (hasSubstantive && entry.offer_count >= 5) return 3;
  if (entry.offer_count >= 15) return 2;
  if (hasSubstantive || entry.outlier_low_count > 0 || (entry.risk_flags != null && entry.risk_flags.Count > 0)) return 1;
  return 0;
 }

 static void ResolveShopProductInfo(Quote q, out string canonical, out string prodKey) {
  canonical = "";
  prodKey = "";
  if (q == null) return;
  string rawProd = (q.product ?? "").Trim();
  if (string.IsNullOrEmpty(rawProd)) return;
  string canon = CanonicalizeProductKey(rawProd);
  if (string.IsNullOrWhiteSpace(canon)) return;
  canonical = SanitizeSingleLineText(canon, ShopTrustMaxProductNameLen);
  prodKey = NormalizeProductKey(canon);
 }

 static bool IsOtherBucketProduct(string canonical) {
  return string.IsNullOrEmpty(canonical)
   || string.Equals(canonical, "CardNav · 其他商品", StringComparison.Ordinal);
 }

 static Dictionary<string, decimal> ComputeProductMediansForTrust(List<Board> freshBoards) {
  var cleanPricesByKey = new Dictionary<string, List<decimal>>(StringComparer.Ordinal);
  var allPricesByKey = new Dictionary<string, List<decimal>>(StringComparer.Ordinal);

  for (int bi = 0; bi < freshBoards.Count; bi++) {
   var b = freshBoards[bi];
   for (int qi = 0; qi < b.rows.Count; qi++) {
    var q = b.rows[qi];
    if (q == null || q.price <= 0m) continue;
    if (string.IsNullOrWhiteSpace(q.shop)) continue;

    string canonical, prodKey;
    ResolveShopProductInfo(q, out canonical, out prodKey);
    if (string.IsNullOrEmpty(prodKey) || IsOtherBucketProduct(canonical)) continue;

    List<decimal> allList;
    if (!allPricesByKey.TryGetValue(prodKey, out allList)) {
     allList = new List<decimal>();
     allPricesByKey[prodKey] = allList;
    }
    allList.Add(q.price);

    if (!q.ephemeral && IsStrictQuoteInStock(q)) {
     List<decimal> cleanList;
     if (!cleanPricesByKey.TryGetValue(prodKey, out cleanList)) {
      cleanList = new List<decimal>();
      cleanPricesByKey[prodKey] = cleanList;
     }
     cleanList.Add(q.price);
    }
   }
  }

  var medians = new Dictionary<string, decimal>(allPricesByKey.Count, StringComparer.Ordinal);
  foreach (var kv in allPricesByKey) {
   List<decimal> chosen = null;
   List<decimal> cleanList;
   if (cleanPricesByKey.TryGetValue(kv.Key, out cleanList) && cleanList.Count >= ShopTrustMinProductSamplesForMedian) {
    chosen = cleanList;
   } else if (kv.Value.Count >= ShopTrustMinProductSamplesForMedian) {
    chosen = kv.Value;
   }
   if (chosen == null) continue;
   chosen.Sort();
   decimal med = ComputeLinearPercentile(chosen, 0.5);
   if (med > 0m) {
    medians[kv.Key] = med;
   }
  }
  return medians;
 }

 static ShopTrustEntry BuildShopTrustEntry(ShopTrustAccumulator acc) {
  var orderedSites = acc.Sites.ToList();
  orderedSites.Sort((a, b) => {
   int cmp = GetShopSiteSortOrder(a).CompareTo(GetShopSiteSortOrder(b));
   if (cmp != 0) return cmp;
   return string.CompareOrdinal(a, b);
  });

  int siteCount = orderedSites.Count;
  int offerCount = acc.OfferCount;
  int inStockCount = acc.InStockCount;
  int prodCount = acc.ProductKeys.Count;

  int autoPct = ComputeShopPct(acc.AutoCount, offerCount);
  int longWarrPct = ComputeShopPct(acc.LongWarrantyCount, offerCount);
  int noWarrPct = ComputeShopPct(acc.NoWarrantyCount, offerCount);
  int coveredPct = Math.Max(0, 100 - longWarrPct - noWarrPct);
  int outOfStockPct = ComputeShopPct(offerCount - inStockCount, offerCount);
  int ephemeralPct = ComputeShopPct(acc.EphemeralCount, offerCount);

  double sitePts;
  if (siteCount >= 5) sitePts = 30.0;
  else if (siteCount == 4) sitePts = 26.0;
  else if (siteCount == 3) sitePts = 21.0;
  else if (siteCount == 2) sitePts = 14.0;
  else if (siteCount == 1) sitePts = 5.0;
  else sitePts = 0.0;

  double warrantyPts = (0.28 * longWarrPct) + (0.14 * coveredPct);
  double stockPts = offerCount > 0 ? (15.0 * inStockCount / offerCount) : 0.0;
  double autoPts = 0.10 * autoPct;
  double offerPts = Math.Min(9.0, Math.Log(offerCount + 1.0, 2.0) * 1.4);
  double prodPts = Math.Min(8.0, prodCount * 0.45);

  double rawScore = sitePts + warrantyPts + stockPts + autoPts + offerPts + prodPts;

  double outlierRatio = offerCount > 0 ? ((double)acc.OutlierLowCount / offerCount) : 0.0;
  double outlierPenalty = acc.OutlierLowCount > 0
   ? Math.Min(30.0, Math.Min(12.0, acc.OutlierLowCount * 1.5) + (outlierRatio * 75.0))
   : 0.0;
  double noWarrPenalty = noWarrPct >= 65
   ? Math.Min(20.0, (noWarrPct - 55) * 0.45)
   : 0.0;
  double oosPenalty = outOfStockPct >= 35
   ? Math.Min(24.0, (outOfStockPct - 25) * 0.35)
   : 0.0;
  double ephPenalty = ephemeralPct >= 40
   ? Math.Min(16.0, (ephemeralPct - 30) * 0.25)
   : 0.0;

  int score = (int)Math.Round(rawScore - outlierPenalty - noWarrPenalty - oosPenalty - ephPenalty, MidpointRounding.AwayFromZero);
  if (score < 0) score = 0;
  if (score > 100) score = 100;

  var riskFlags = new List<string>(4);
  bool hasOutlierNoise = acc.OutlierLowCount >= 2
   || (acc.OutlierLowCount >= 1 && offerCount > 0 && (acc.OutlierLowCount * 100) >= (offerCount * 20));
  if (hasOutlierNoise) riskFlags.Add("含异常低价噪音");
  if (noWarrPct >= 65) riskFlags.Add("无质保占比高");
  if (outOfStockPct >= 40) riskFlags.Add("缺货率高");
  if (siteCount <= 1 && offerCount <= 5) riskFlags.Add("仅单站新店");

  string tier;
  bool severeCaution = score < 42
   || (noWarrPct >= 75 && acc.OutlierLowCount >= 1)
   || (acc.OutlierLowCount >= 3 && noWarrPct >= 60)
   || (offerCount >= 2 && (acc.OutlierLowCount * 100) >= (offerCount * 35));
  if (severeCaution) {
   tier = "低价无保需谨慎";
  } else if (score >= 76 && siteCount >= 3 && noWarrPct < 55 && !hasOutlierNoise && outOfStockPct < 25) {
   tier = "金牌跨站老店";
  } else if (score >= 58 && noWarrPct < 65 && !hasOutlierNoise && outOfStockPct < 35) {
   tier = "认证稳价店";
  } else {
   tier = "观察店铺";
  }

  return new ShopTrustEntry {
   shop = PickBestShopDisplayName(acc.DisplayNameCounts, acc.Key),
   sites = orderedSites,
   site_count = siteCount,
   offer_count = offerCount,
   in_stock_count = inStockCount,
   product_count = prodCount,
   auto_delivery_pct = autoPct,
   long_warranty_pct = longWarrPct,
   no_warranty_pct = noWarrPct,
   outlier_low_count = acc.OutlierLowCount,
   trust_score = score,
   tier = tier,
   risk_flags = riskFlags,
   sample_products = PickTopShopProducts(acc, ShopTrustDefaultSampleProducts)
  };
 }

 internal static string BuildShopTrustJson(IList<Board> boards, string updatedAtUtc) {
  if (boards == null || boards.Count == 0) return null;

  DateTimeOffset refNowUtc;
  string isoUpdatedAt;
  if (!string.IsNullOrWhiteSpace(updatedAtUtc)
   && DateTimeOffset.TryParse(updatedAtUtc.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out refNowUtc)) {
   isoUpdatedAt = refNowUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  } else {
   refNowUtc = DateTimeOffset.UtcNow;
   isoUpdatedAt = refNowUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  }

  var freshBoards = new List<Board>(boards.Count);
  for (int i = 0; i < boards.Count; i++) {
   var b = boards[i];
   if (IsFreshStrictMarketBoard(b, refNowUtc)) {
    freshBoards.Add(b);
   }
  }
  if (freshBoards.Count == 0) return null;

  var productMedians = ComputeProductMediansForTrust(freshBoards);
  var accumulators = new Dictionary<string, ShopTrustAccumulator>(StringComparer.Ordinal);
  int totalOffers = 0;

  for (int bi = 0; bi < freshBoards.Count; bi++) {
   var b = freshBoards[bi];
   string siteName = SanitizeSingleLineText(b.site, 36);
   for (int qi = 0; qi < b.rows.Count; qi++) {
    var q = b.rows[qi];
    if (q == null || q.price <= 0m) continue;
    string cleanShop = NormalizeShopDisplayName(q.shop, ShopTrustMaxShopNameLen);
    if (string.IsNullOrEmpty(cleanShop)) continue;

    string shopKey = cleanShop.ToLowerInvariant();
    ShopTrustAccumulator acc;
    if (!accumulators.TryGetValue(shopKey, out acc)) {
     acc = new ShopTrustAccumulator { Key = shopKey };
     accumulators[shopKey] = acc;
    }

    int nameCnt;
    acc.DisplayNameCounts[cleanShop] = acc.DisplayNameCounts.TryGetValue(cleanShop, out nameCnt) ? (nameCnt + 1) : 1;
    if (!string.IsNullOrEmpty(siteName)) acc.Sites.Add(siteName);

    acc.OfferCount++;
    totalOffers++;

    if (IsStrictQuoteInStock(q)) acc.InStockCount++;
    if (q.auto) acc.AutoCount++;
    if (q.ephemeral) acc.EphemeralCount++;

    string w = (q.warranty ?? "").Trim();
    if (string.Equals(w, "long", StringComparison.OrdinalIgnoreCase)) {
     acc.LongWarrantyCount++;
    } else if (w.Length == 0
     || string.Equals(w, "none", StringComparison.OrdinalIgnoreCase)
     || string.Equals(w, "无质保", StringComparison.Ordinal)) {
     acc.NoWarrantyCount++;
    }

    string canonical, prodKey;
    ResolveShopProductInfo(q, out canonical, out prodKey);
    if (!string.IsNullOrEmpty(prodKey)) {
     acc.ProductKeys.Add(prodKey);
     if (!IsOtherBucketProduct(canonical)) {
      int pCnt;
      acc.ProductDisplayCounts[canonical] = acc.ProductDisplayCounts.TryGetValue(canonical, out pCnt) ? (pCnt + 1) : 1;
      decimal prodMedian;
      if (productMedians.TryGetValue(prodKey, out prodMedian) && prodMedian > 0m && q.price < (prodMedian * ShopTrustOutlierFloorRatio)) {
       acc.OutlierLowCount++;
      }
     } else if (!string.IsNullOrEmpty(canonical)) {
      int fCnt;
      acc.FallbackProductCounts[canonical] = acc.FallbackProductCounts.TryGetValue(canonical, out fCnt) ? (fCnt + 1) : 1;
     }
    }
   }
  }

  if (accumulators.Count == 0 || totalOffers == 0) return null;

  var allEntries = new List<ShopTrustEntry>(accumulators.Count);
  foreach (var acc in accumulators.Values) {
   allEntries.Add(BuildShopTrustEntry(acc));
  }

  // Pool A: Top 75 high-trust shops
  var trustRanked = new List<ShopTrustEntry>(allEntries);
  trustRanked.Sort((a, b) => {
   int cmp = b.trust_score.CompareTo(a.trust_score);
   if (cmp != 0) return cmp;
   cmp = b.site_count.CompareTo(a.site_count);
   if (cmp != 0) return cmp;
   cmp = b.long_warranty_pct.CompareTo(a.long_warranty_pct);
   if (cmp != 0) return cmp;
   cmp = b.in_stock_count.CompareTo(a.in_stock_count);
   if (cmp != 0) return cmp;
   cmp = b.offer_count.CompareTo(a.offer_count);
   if (cmp != 0) return cmp;
   return string.CompareOrdinal(a.shop, b.shop);
  });

  var selected = new List<ShopTrustEntry>(ShopTrustTopTrustedCap + ShopTrustTopRiskOrVolumeCap);
  var pickedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

  for (int i = 0; i < trustRanked.Count && selected.Count < ShopTrustTopTrustedCap; i++) {
   var e = trustRanked[i];
   if (pickedKeys.Add(e.shop)) {
    selected.Add(e);
   }
  }

  // Pool B: Top 25 high-volume or risk-flagged shops (deduplicated against Pool A)
  var remaining = new List<ShopTrustEntry>(Math.Max(0, allEntries.Count - selected.Count));
  for (int i = 0; i < allEntries.Count; i++) {
   if (!pickedKeys.Contains(allEntries[i].shop)) {
    remaining.Add(allEntries[i]);
   }
  }

  remaining.Sort((a, b) => {
   int cmp = GetShopRiskPoolPriority(b).CompareTo(GetShopRiskPoolPriority(a));
   if (cmp != 0) return cmp;
   cmp = b.offer_count.CompareTo(a.offer_count);
   if (cmp != 0) return cmp;
   cmp = b.outlier_low_count.CompareTo(a.outlier_low_count);
   if (cmp != 0) return cmp;
   int rfA = a.risk_flags != null ? a.risk_flags.Count : 0;
   int rfB = b.risk_flags != null ? b.risk_flags.Count : 0;
   cmp = rfB.CompareTo(rfA);
   if (cmp != 0) return cmp;
   cmp = b.site_count.CompareTo(a.site_count);
   if (cmp != 0) return cmp;
   return string.CompareOrdinal(a.shop, b.shop);
  });

  int riskAdded = 0;
  for (int i = 0; i < remaining.Count && riskAdded < ShopTrustTopRiskOrVolumeCap; i++) {
   var e = remaining[i];
   if (pickedKeys.Add(e.shop)) {
    selected.Add(e);
    riskAdded++;
   }
  }

  var payload = new ShopTrustPayload {
   updated_at = isoUpdatedAt,
   total_shops = accumulators.Count,
   total_offers = totalOffers,
   shops = selected
  };

  var codec = Codec();
  string serialized = codec.Serialize(payload);
  int byteCount = Utf8NoBom.GetByteCount(serialized);

  // Enforce strict <= 42 KB UTF-8 ceiling (43,008 bytes)
  for (int cap = ShopTrustDefaultSampleProducts - 1; byteCount > ShopTrustMaxBytes && cap >= 0; cap--) {
   for (int i = 0; i < payload.shops.Count; i++) {
    var sp = payload.shops[i].sample_products;
    if (sp != null && sp.Count > cap) {
     sp.RemoveRange(cap, sp.Count - cap);
    }
   }
   serialized = codec.Serialize(payload);
   byteCount = Utf8NoBom.GetByteCount(serialized);
  }

  if (byteCount > ShopTrustMaxBytes) {
   for (int i = 0; i < payload.shops.Count; i++) {
    payload.shops[i].shop = NormalizeShopDisplayName(payload.shops[i].shop, 32);
   }
   serialized = codec.Serialize(payload);
   byteCount = Utf8NoBom.GetByteCount(serialized);
  }

  while (byteCount > ShopTrustMaxBytes && payload.shops.Count > 1) {
   payload.shops.RemoveAt(payload.shops.Count - 1);
   serialized = codec.Serialize(payload);
   byteCount = Utf8NoBom.GetByteCount(serialized);
  }

  return serialized;
 }

 internal void SyncShopTrustFromMarkets(IList<Board> boards) {
  if (IsDisposed || boards == null || boards.Count == 0) return;
  string serialized;
  try {
   string nowIso = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
   serialized = BuildShopTrustJson(boards, nowIso);
   if (string.IsNullOrEmpty(serialized)
    || !IsLikelyValidJson(serialized)
    || Utf8NoBom.GetByteCount(serialized) > ShopTrustMaxBytes) {
    return;
   }
   lock (shopTrustSync) {
    WriteAtomicUtf8NoBomWithRetry(shopTrustFile, serialized);
   }
  } catch (Exception) {
   return;
  }

  lock (liveCacheSync) {
   if (hasActiveView) data["shop-trust.json"] = serialized;
   data["shop-trust.jsonState"] = "ok";
   data["shop-trust.jsonTime"] = DateTime.Now.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
  }
 }

 internal void SyncShopTrustFromDisk() {
  if (IsDisposed) return;
  try {
   var freshBoards = LoadFreshMarketBoardsReadOnly(marketFile, DateTimeOffset.UtcNow);
   if (freshBoards.Count == 0) return;
   SyncShopTrustFromMarkets(freshBoards);
  } catch (Exception) { }
 }
}
