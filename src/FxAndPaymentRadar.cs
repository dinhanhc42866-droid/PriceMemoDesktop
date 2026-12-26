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
 internal static readonly TimeSpan FxPaymentRadarTtl = TimeSpan.FromMinutes(180);

 const string FxErApiUrl = "https://open.er-api.com/v6/latest/CNY";
 const string FxFawazCdnUrl = "https://cdn.jsdelivr.net/npm/@fawazahmed0/currency-api@latest/v1/currencies/cny.min.json";

 const int FxPaymentMaxPayloadBytes = 24 * 1024;
 const int FxSourceTimeoutSeconds = 10;
 const int FxPrimaryAttemptSeconds = 6;

 static readonly TimeSpan FxRegexTimeout = TimeSpan.FromMilliseconds(500);

 static readonly Regex fxCurrencyCodeRegex = new Regex(
  @"^[A-Z]{3}$",
  RegexOptions.Compiled,
  FxRegexTimeout);

 static readonly Regex fxControlCharRegex = new Regex(
  @"[\r\n\t\x00-\x1F\x7F]+",
  RegexOptions.Compiled,
  FxRegexTimeout);

 static readonly Regex fxMarketNoiseRegex = new Regex(
  @"(?i)(?:测试商品|补差价|运费专拍|占位链接)",
  RegexOptions.Compiled,
  FxRegexTimeout);

 public sealed class FxPaymentSourceStatus {
  public bool ok { get; set; }
  public int count { get; set; }
 }

 public sealed class FxCurrencyItem {
  public string code { get; set; }
  public string symbol { get; set; }
  public string name_cn { get; set; }
  public string typical_region { get; set; }
  public decimal units_per_cny { get; set; }
  public decimal cny_per_unit { get; set; }
  public decimal cny_per_100 { get; set; }
 }

 public sealed class FxPaymentChannelItem {
  public string id { get; set; }
  public string name { get; set; }
  public string category { get; set; }
  public decimal fee_low_pct { get; set; }
  public decimal fee_high_pct { get; set; }
  public decimal default_fee_pct { get; set; }
  public string risk_level { get; set; }
  public string supported_regions { get; set; }
  public string pitfall_note { get; set; }
  public string url { get; set; }
  public string market_key { get; set; }
  public decimal? market_best_cny { get; set; }
  public string market_best_source { get; set; }
 }

 public sealed class FxPaymentRadarPayload {
  public string updated_at { get; set; }
  public string source_used { get; set; }
  public Dictionary<string, FxPaymentSourceStatus> sources { get; set; }
  public List<FxCurrencyItem> currencies { get; set; }
  public List<FxPaymentChannelItem> channels { get; set; }
 }

 sealed class FxCurrencySpec {
  public string Code;
  public string Symbol;
  public string NameCn;
  public string TypicalRegion;

  public FxCurrencySpec(string code, string symbol, string nameCn, string typicalRegion) {
   Code = code;
   Symbol = symbol;
   NameCn = nameCn;
   TypicalRegion = typicalRegion;
  }
 }

 sealed class FxChannelSpec {
  public string Id;
  public string Name;
  public string Category;
  public decimal FeeLowPct;
  public decimal FeeHighPct;
  public decimal DefaultFeePct;
  public string RiskLevel;
  public string SupportedRegions;
  public string PitfallNote;
  public string Url;
  public string MarketKey;

  public FxChannelSpec(
   string id,
   string name,
   string category,
   decimal feeLowPct,
   decimal feeHighPct,
   decimal defaultFeePct,
   string riskLevel,
   string supportedRegions,
   string pitfallNote,
   string url,
   string marketKey) {
   Id = id;
   Name = name;
   Category = category;
   FeeLowPct = feeLowPct;
   FeeHighPct = feeHighPct;
   DefaultFeePct = defaultFeePct;
   RiskLevel = riskLevel;
   SupportedRegions = supportedRegions;
   PitfallNote = pitfallNote;
   Url = url;
   MarketKey = marketKey;
  }
 }

 sealed class FxMarketBestQuote {
  public decimal PriceCny;
  public string SourceLabel;
 }

 static readonly FxCurrencySpec[] fxCurrencySpecs = {
  new FxCurrencySpec("USD", "$", "美元", "美区官网 / 全球主流 API·VPS 基准"),
  new FxCurrencySpec("EUR", "€", "欧元", "欧区官网 / 欧洲节点 VPS"),
  new FxCurrencySpec("GBP", "£", "英镑", "英区订阅 / 英国节点"),
  new FxCurrencySpec("TRY", "₺", "土耳其里拉", "土区 App Store / 礼品卡低价区"),
  new FxCurrencySpec("NGN", "₦", "尼日利亚奈拉", "尼区 App Store / 极低价内购"),
  new FxCurrencySpec("PKR", "Rs", "巴基斯坦卢比", "巴区 App Store（Claude/GPT 低价）"),
  new FxCurrencySpec("INR", "₹", "印度卢比", "印区 Google Play / App Store"),
  new FxCurrencySpec("EGP", "E£", "埃及镑", "埃及区官网（GPT Go 极低价）"),
  new FxCurrencySpec("UAH", "₴", "乌克兰格里夫纳", "乌区订阅 / 跨区低价区"),
  new FxCurrencySpec("ARS", "AR$", "阿根廷比索", "阿区低价订阅（防外卡风控）"),
  new FxCurrencySpec("BRL", "R$", "巴西雷亚尔", "巴西官网 / App Store（Gemini/Claude Max）"),
  new FxCurrencySpec("JPY", "¥", "日元", "日区 App Store / 礼品卡稳定区"),
  new FxCurrencySpec("KRW", "₩", "韩元", "韩区订阅 / 亚太节点"),
  new FxCurrencySpec("TWD", "NT$", "新台币", "台区 App Store / 港台服务"),
  new FxCurrencySpec("HKD", "HK$", "港元", "港区 App Store / PayPal / 节点"),
  new FxCurrencySpec("SGD", "S$", "新加坡元", "新区服务 / 亚太低延迟节点"),
  new FxCurrencySpec("MYR", "RM", "马来西亚林吉特", "马区 App Store / 东南亚低价区"),
  new FxCurrencySpec("CAD", "CA$", "加拿大元", "加区 App Store（Grok Super 低价）")
 };

 static readonly FxChannelSpec[] fxChannelSpecs = {
  new FxChannelSpec(
   "no_fx_credit_card",
   "免货转全币种信用卡（Visa/Mastercard）",
   "银行直刷",
   0m, 1.5m, 0m,
   "low",
   "美区 / 欧区 / 港区 / 日区 / 加区官网 & VPS",
   "优先选标注 0% 货币转换费的全币种卡，直接按卡组织汇率入账；OpenAI/Anthropic 网页端常校验发卡行国家 BIN，大陆发卡易拒付，适合 VPS/云服务与直刷商户。",
   "https://www.visa.com/",
   ""),
  new FxChannelSpec(
   "us_taxfree_apple_giftcard",
   "美区免税州 Apple ID + 官方礼品卡",
   "苹果内购",
   0m, 3.5m, 2.0m,
   "low",
   "美区 App Store（OR/DE/MT/NH/AK 免税州）",
   "账单地址务必设免税州（如 Oregon 俄勒冈 97201）省 6%-10% 消费税；通过 Apple 官网或美亚购官卡，严禁买来路不明折价黑卡以免 Apple ID 永久封号。",
   "https://www.apple.com/shop/buy-giftcard/giftcard",
   "apple id"),
  new FxChannelSpec(
   "jp_apple_giftcard",
   "日区 Apple ID + 日区官方礼品卡",
   "苹果内购",
   1.5m, 5.0m, 3.0m,
   "low",
   "日区 App Store（JPY 稳定低汇率区）",
   "日区汇率友好且风控显著低于土区/尼区，可在 Apple Japan 或日亚直购官方卡密；保持固定日区节点并避免短时大额高频充值。",
   "https://www.apple.com/jp/shop/gift-cards",
   "apple id"),
  new FxChannelSpec(
   "pk_in_iap",
   "巴基斯坦 / 印度区 App Store 内购",
   "低价区内购",
   3.0m, 7.0m, 5.0m,
   "mid",
   "巴基斯坦（PKR）/ 印度（INR）内购",
   "Claude Pro 巴区与部分印区套餐为全球低价；建议用独立 iCloud 小号隔离操作，切忌在主力高价值 Apple ID 上频繁跨区以免触发账单风控。",
   "https://apps.apple.com/",
   "icloud"),
  new FxChannelSpec(
   "tr_apple_giftcard",
   "土耳其区礼品卡 / 土区 App Store 内购",
   "低价区内购",
   4.0m, 9.0m, 6.5m,
   "mid",
   "土耳其（TRY）App Store（Grok / 订阅）",
   "里拉汇率令土区名义价偏低，但第三方土区礼品卡溢价与点差常达 4%-9%，新号大额充卡易锁余额；建议在老号上按月小额充值。",
   "https://www.turgame.com/",
   "apple id"),
  new FxChannelSpec(
   "ng_eg_low_region",
   "尼日利亚 / 埃及区低价内购与官网直付",
   "低价区套利",
   5.0m, 12.0m, 8.0m,
   "high",
   "尼日利亚（NGN）/ 埃及（EGP）/ 阿根廷（ARS）",
   "GPT Go 埃及区、尼区内购标价极低，但通常要求当地银行卡/钱包、干净节点与独立接码验证；锁卡掉订阅率高，叠加损耗后未必省于卡网直买。",
   "https://aiprice.club/",
   "phone verification"),
  new FxChannelSpec(
   "overseas_vcc_ucard",
   "海外虚拟卡 VCC / U 卡（开卡直绑）",
   "虚拟卡",
   2.0m, 5.5m, 3.5m,
   "mid",
   "美区 / 港区 / 欧区 AI 官网与 API 账单",
   "实际成本含开卡费 + 充值费（1.5%-3.5%）+ 非美元货转；选支持 3DS 且未大规模滥用的美港 BIN 卡头，一卡专绑少号，防关联封号。",
   "https://aiprice.club/market/category/vcc",
   "vcc"),
  new FxChannelSpec(
   "us_hk_paypal",
   "美区 / 港区 PayPal 绑卡代扣",
   "第三方钱包",
   1.0m, 4.5m, 2.5m,
   "mid",
   "美区 / 港区官网 & VPS / 云服务商",
   "付款时务必关闭 PayPal 默认货币转换（加价 3.5%-4.5%）改走发卡行原币种结算；美区 PayPal 需海外实体号接码与固定环境防二审。",
   "https://www.paypal.com/",
   "phone verification"),
  new FxChannelSpec(
   "crypto_gateway",
   "加密货币网关（USDT / USDC 链上直付）",
   "加密支付",
   0.5m, 2.5m, 1.2m,
   "mid",
   "全球 GPU 算力云 / VPS / 海外中转充值",
   "优先 TRC20 / Arbitrum / Base / Solana 等低 Gas 链路（单笔 <$0.5），留意出入金溢价与链上不可逆；仅向透明老牌商家付款并先小额测试。",
   "https://cloud.vast.ai/",
   "vcc"),
  new FxChannelSpec(
   "kawang_strict_direct",
   "11 站严选成品号 / 正价代充直购",
   "卡网直购",
   0m, 3.0m, 0m,
   "low",
   "国内人民币直付（支付宝 / 微信 · 免外卡）",
   "当自开叠加 3.5%-6.5% 支付损耗后与卡网差价 <=¥8 时，直接买 11 站严选 30 天质保正价代充或独享成品号更省心，避开无质保共享日抛号。",
   "https://ai.pricememo.cn/",
   "icloud")
 };

 static readonly string[] fxTrackedMarketKeys = {
  "apple id",
  "vcc",
  "icloud",
  "phone verification"
 };

 static string FxCleanText(string value, int maxLen) {
  if (string.IsNullOrWhiteSpace(value)) return "";
  string cleaned;
  try {
   cleaned = fxControlCharRegex.Replace(value, " ").Trim();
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

 static decimal FxRoundClean(decimal value, int decimals) {
  decimal rounded = Math.Round(value, decimals, MidpointRounding.AwayFromZero);
  if (rounded == 0m) return 0m;
  string fmt = decimals <= 2 ? "0.##" : (decimals <= 4 ? "0.####" : "0.######");
  decimal clean;
  if (decimal.TryParse(rounded.ToString(fmt, CultureInfo.InvariantCulture), NumberStyles.Number, CultureInfo.InvariantCulture, out clean)) {
   return clean;
  }
  return rounded;
 }

 static bool FxTryParseDecimal(object raw, out decimal value) {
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

 static bool FxIsPlausibleRate(string code, decimal unitsPerCny) {
  if (unitsPerCny <= 0.0001m || unitsPerCny >= 1000000m) return false;
  if (string.Equals(code, "USD", StringComparison.OrdinalIgnoreCase)) {
   return unitsPerCny >= 0.08m && unitsPerCny <= 0.25m;
  }
  return true;
 }

 static Dictionary<string, decimal> ParseErApiRates(string raw, out bool ok, out int matchedCount) {
  var rates = new Dictionary<string, decimal>(24, StringComparer.OrdinalIgnoreCase);
  ok = false;
  matchedCount = 0;
  if (string.IsNullOrWhiteSpace(raw) || !IsLikelyValidJson(raw)) return rates;
  try {
   var root = Codec().DeserializeObject(raw) as Dictionary<string, object>;
   if (root == null) return rates;
   object resObj;
   if (root.TryGetValue("result", out resObj) && resObj != null) {
    string resStr = Convert.ToString(resObj, CultureInfo.InvariantCulture);
    if (!string.Equals(resStr, "success", StringComparison.OrdinalIgnoreCase)) return rates;
   }
   object baseObj;
   if (root.TryGetValue("base_code", out baseObj) && baseObj != null) {
    string baseStr = Convert.ToString(baseObj, CultureInfo.InvariantCulture);
    if (!string.Equals(baseStr, "CNY", StringComparison.OrdinalIgnoreCase)) return rates;
   }
   object ratesObj;
   if (!root.TryGetValue("rates", out ratesObj)) return rates;
   var ratesDict = ratesObj as Dictionary<string, object>;
   if (ratesDict == null) return rates;

   for (int i = 0; i < fxCurrencySpecs.Length; i++) {
    string code = fxCurrencySpecs[i].Code;
    object valObj;
    decimal val;
    if (ratesDict.TryGetValue(code, out valObj) && FxTryParseDecimal(valObj, out val) && FxIsPlausibleRate(code, val)) {
     rates[code] = val;
    }
   }
   matchedCount = rates.Count;
   ok = matchedCount >= 12 && rates.ContainsKey("USD");
  } catch (Exception) {
   rates.Clear();
   matchedCount = 0;
   ok = false;
  }
  return rates;
 }

 static Dictionary<string, decimal> ParseFawazCdnRates(string raw, out bool ok, out int matchedCount) {
  var rates = new Dictionary<string, decimal>(24, StringComparer.OrdinalIgnoreCase);
  ok = false;
  matchedCount = 0;
  if (string.IsNullOrWhiteSpace(raw) || !IsLikelyValidJson(raw)) return rates;
  try {
   var root = Codec().DeserializeObject(raw) as Dictionary<string, object>;
   if (root == null) return rates;
   object cnyObj;
   if (!root.TryGetValue("cny", out cnyObj)) return rates;
   var cnyDict = cnyObj as Dictionary<string, object>;
   if (cnyDict == null) return rates;

   for (int i = 0; i < fxCurrencySpecs.Length; i++) {
    string code = fxCurrencySpecs[i].Code;
    string lower = code.ToLowerInvariant();
    object valObj;
    decimal val;
    if ((cnyDict.TryGetValue(lower, out valObj) || cnyDict.TryGetValue(code, out valObj))
     && FxTryParseDecimal(valObj, out val)
     && FxIsPlausibleRate(code, val)) {
     rates[code] = val;
    }
   }
   matchedCount = rates.Count;
   ok = matchedCount >= 12 && rates.ContainsKey("USD");
  } catch (Exception) {
   rates.Clear();
   matchedCount = 0;
   ok = false;
  }
  return rates;
 }

 static Dictionary<string, decimal> ParseExistingFxCacheRates(string existingCacheRaw) {
  var rates = new Dictionary<string, decimal>(24, StringComparer.OrdinalIgnoreCase);
  if (string.IsNullOrWhiteSpace(existingCacheRaw) || !IsLikelyValidJson(existingCacheRaw)) return rates;
  try {
   var parsed = Codec().Deserialize<FxPaymentRadarPayload>(existingCacheRaw);
   if (parsed == null || parsed.currencies == null) return rates;
   for (int i = 0; i < parsed.currencies.Count; i++) {
    var c = parsed.currencies[i];
    if (c == null || string.IsNullOrWhiteSpace(c.code)) continue;
    string code = c.code.Trim().ToUpperInvariant();
    bool validCode;
    try { validCode = fxCurrencyCodeRegex.IsMatch(code); } catch (RegexMatchTimeoutException) { validCode = false; }
    if (!validCode) continue;
    if (FxIsPlausibleRate(code, c.units_per_cny)) {
     rates[code] = c.units_per_cny;
    }
   }
  } catch (Exception) {
   rates.Clear();
  }
  return rates;
 }

 static Dictionary<string, FxMarketBestQuote> ExtractPaymentMarketBestQuotes(string marketsPath) {
  var trustedBest = new Dictionary<string, FxMarketBestQuote>(StringComparer.OrdinalIgnoreCase);
  var anyBest = new Dictionary<string, FxMarketBestQuote>(StringComparer.OrdinalIgnoreCase);
  if (string.IsNullOrEmpty(marketsPath) || !File.Exists(marketsPath)) {
   return trustedBest;
  }
  try {
   var trackedSet = new HashSet<string>(fxTrackedMarketKeys, StringComparer.OrdinalIgnoreCase);
   var boards = LoadFreshMarketBoardsReadOnly(marketsPath, DateTimeOffset.UtcNow);
   if (boards == null || boards.Count == 0) {
    string raw = ReadTextReadOnlyShared(marketsPath);
    if (!string.IsNullOrWhiteSpace(raw)) {
     string trimmed = StripBomAndTrim(raw);
     if (trimmed.Length >= 2 && trimmed[0] == '[') {
      var parsed = Codec().Deserialize<List<Board>>(trimmed);
      if (parsed != null && parsed.Count > 0) {
       EnrichBoards(parsed);
       boards = parsed;
      }
     }
    }
   }
   if (boards == null || boards.Count == 0) return trustedBest;

   for (int bIdx = 0; bIdx < boards.Count; bIdx++) {
    var board = boards[bIdx];
    if (board == null || !string.IsNullOrEmpty(board.error) || board.rows == null || board.rows.Count == 0) continue;
    string siteName = FxCleanText(board.site, 28);
    if (string.IsNullOrEmpty(siteName)) siteName = "11站卡网";

    for (int rIdx = 0; rIdx < board.rows.Count; rIdx++) {
     var q = board.rows[rIdx];
     if (q == null || q.price <= 0m || q.ephemeral) continue;
     if (!IsStrictQuoteInStock(q)) continue;
     string prod = (q.product ?? "").Trim();
     if (prod.Length == 0 || !trackedSet.Contains(prod)) continue;

     string title = q.title ?? "";
     bool isNoise = false;
     try {
      isNoise = fxMarketNoiseRegex.IsMatch(title);
     } catch (RegexMatchTimeoutException) {
      isNoise = false;
     }
     if (isNoise) continue;

     decimal price = FxRoundClean(q.price, 2);
     if (price <= 0m) continue;
     string shop = FxCleanText(q.shop, 24);
     string sourceLbl = string.IsNullOrEmpty(shop) ? siteName : (siteName + " · " + shop);

     FxMarketBestQuote curAny;
     if (!anyBest.TryGetValue(prod, out curAny) || price < curAny.PriceCny) {
      anyBest[prod] = new FxMarketBestQuote { PriceCny = price, SourceLabel = sourceLbl };
     }

     if (q.trusted) {
      FxMarketBestQuote curTrusted;
      if (!trustedBest.TryGetValue(prod, out curTrusted) || price < curTrusted.PriceCny) {
       trustedBest[prod] = new FxMarketBestQuote { PriceCny = price, SourceLabel = sourceLbl };
      }
     }
    }
   }

   for (int i = 0; i < fxTrackedMarketKeys.Length; i++) {
    string k = fxTrackedMarketKeys[i];
    if (!trustedBest.ContainsKey(k) && anyBest.ContainsKey(k)) {
     trustedBest[k] = anyBest[k];
    }
   }
  } catch (Exception) {
   trustedBest.Clear();
  }
  return trustedBest;
 }

 internal static string BuildFxPaymentRadarJson(
  string erApiRaw,
  string fawazCdnRaw,
  string marketsPath,
  string existingCacheRaw) {
  bool erOk;
  int erCount;
  var erRates = ParseErApiRates(erApiRaw, out erOk, out erCount);

  bool fawazOk;
  int fawazCount;
  var fawazRates = ParseFawazCdnRates(fawazCdnRaw, out fawazOk, out fawazCount);

  // If both live FX endpoints fail, return null to preserve any existing valid cache.
  if (!erOk && !fawazOk) {
   return null;
  }

  var cachedRates = ParseExistingFxCacheRates(existingCacheRaw);
  string sourceUsed = erOk ? "er_api" : "fawaz_cdn";

  var currencies = new List<FxCurrencyItem>(fxCurrencySpecs.Length);
  for (int i = 0; i < fxCurrencySpecs.Length; i++) {
   var spec = fxCurrencySpecs[i];
   decimal unitsPerCny;
   bool found = false;
   if (erOk && erRates.TryGetValue(spec.Code, out unitsPerCny)) {
    found = true;
   } else if (fawazOk && fawazRates.TryGetValue(spec.Code, out unitsPerCny)) {
    found = true;
   } else if (cachedRates.TryGetValue(spec.Code, out unitsPerCny)) {
    found = true;
   } else {
    unitsPerCny = 0m;
   }

   if (!found || unitsPerCny <= 0m) continue;

   decimal rawCnyPerUnit = 1m / unitsPerCny;
   decimal rawCnyPer100 = 100m / unitsPerCny;
   int unitDecimals = rawCnyPerUnit < 0.05m ? 5 : 4;
   int perCnyDecimals = unitsPerCny < 1m ? 5 : 4;

   currencies.Add(new FxCurrencyItem {
    code = spec.Code,
    symbol = spec.Symbol,
    name_cn = spec.NameCn,
    typical_region = spec.TypicalRegion,
    units_per_cny = FxRoundClean(unitsPerCny, perCnyDecimals),
    cny_per_unit = FxRoundClean(rawCnyPerUnit, unitDecimals),
    cny_per_100 = FxRoundClean(rawCnyPer100, 2)
   });
  }

  if (currencies.Count == 0) return null;

  var marketBestMap = ExtractPaymentMarketBestQuotes(marketsPath);
  var channels = new List<FxPaymentChannelItem>(fxChannelSpecs.Length);
  for (int i = 0; i < fxChannelSpecs.Length; i++) {
   var ch = fxChannelSpecs[i];
   Uri safeUri;
   string safeUrl = (Uri.TryCreate(ch.Url, UriKind.Absolute, out safeUri) && IsSafeHttpsUri(safeUri))
    ? safeUri.AbsoluteUri
    : "";

   decimal? bestCny = null;
   string bestSource = "";
   if (!string.IsNullOrEmpty(ch.MarketKey)) {
    FxMarketBestQuote mq;
    if (marketBestMap.TryGetValue(ch.MarketKey, out mq) && mq != null && mq.PriceCny > 0m) {
     bestCny = mq.PriceCny;
     bestSource = mq.SourceLabel ?? "";
    }
   }

   channels.Add(new FxPaymentChannelItem {
    id = ch.Id,
    name = ch.Name,
    category = ch.Category,
    fee_low_pct = FxRoundClean(ch.FeeLowPct, 2),
    fee_high_pct = FxRoundClean(ch.FeeHighPct, 2),
    default_fee_pct = FxRoundClean(ch.DefaultFeePct, 2),
    risk_level = ch.RiskLevel,
    supported_regions = ch.SupportedRegions,
    pitfall_note = ch.PitfallNote,
    url = safeUrl,
    market_key = ch.MarketKey ?? "",
    market_best_cny = bestCny,
    market_best_source = bestSource
   });
  }

  var sources = new Dictionary<string, FxPaymentSourceStatus>(2, StringComparer.Ordinal);
  sources["er_api"] = new FxPaymentSourceStatus { ok = erOk, count = erCount };
  sources["fawaz_cdn"] = new FxPaymentSourceStatus { ok = fawazOk, count = fawazCount };

  var payload = new FxPaymentRadarPayload {
   updated_at = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
   source_used = sourceUsed,
   sources = sources,
   currencies = currencies,
   channels = channels
  };

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  if (utf8NoBom.GetByteCount(serialized) > FxPaymentMaxPayloadBytes) {
   for (int i = 0; i < payload.channels.Count; i++) {
    payload.channels[i].pitfall_note = FxCleanText(payload.channels[i].pitfall_note, 96);
    payload.channels[i].supported_regions = FxCleanText(payload.channels[i].supported_regions, 42);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > FxPaymentMaxPayloadBytes) {
   for (int i = 0; i < payload.channels.Count; i++) {
    payload.channels[i].pitfall_note = FxCleanText(payload.channels[i].pitfall_note, 64);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > FxPaymentMaxPayloadBytes) {
   return null;
  }

  return serialized;
 }

 static async Task<string> FetchFxEndpointAsync(HttpClient primary, HttpClient fallback, string url) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(FxSourceTimeoutSeconds))) {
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
        attemptCts.CancelAfter(TimeSpan.FromSeconds(FxPrimaryAttemptSeconds));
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

 static string ReadFxOptionalFile(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   string content = ReadTextReadOnlyShared(path);
   return IsLikelyValidJson(content) ? content : null;
  } catch (Exception) {
   return null;
  }
 }

 internal static async Task<string> BuildFxPaymentRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  string marketsPath = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = ReadFxOptionalFile(Path.Combine(cacheDir, "live-fx-payment.json"));
   marketsPath = Path.Combine(cacheDir, "markets-v1.json");
  }

  var erTask = FetchFxEndpointAsync(primary, fallback, FxErApiUrl);
  var fawazTask = FetchFxEndpointAsync(primary, fallback, FxFawazCdnUrl);
  await Task.WhenAll(erTask, fawazTask);

  string erRaw = erTask.Result;
  string fawazRaw = fawazTask.Result;

  return await Task.Run(() => BuildFxPaymentRadarJson(erRaw, fawazRaw, marketsPath, existingRaw));
 }

 internal static void SaveFxPaymentRadarCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid FX & payment radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > FxPaymentMaxPayloadBytes) {
   throw new InvalidDataException("FX & payment radar cache exceeds 24 KB limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  string livePath = Path.Combine(cacheDir, "live-fx-payment.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncFxPaymentRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-fx-payment.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, FxPaymentRadarTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["fx-payment.jsonState"] = "ok";
    data["fx-payment.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm");
   }
   return;
  }

  try {
   string payload = await BuildFxPaymentRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > FxPaymentMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["fx-payment.jsonState"] = "error"; }
    }
    return;
   }
   SaveLiveCache("fx-payment.json", payload);
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["fx-payment.jsonState"] = "error"; }
   }
  }
 }
}
