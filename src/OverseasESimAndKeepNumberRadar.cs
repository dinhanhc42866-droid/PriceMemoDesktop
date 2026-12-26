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
 // ============================================================================
 // Overseas Keep-Number SIM & Global Roaming eSIM Radar (40th Engine · V16.0)
 // ============================================================================

 internal static readonly TimeSpan OverseasESimTtl = TimeSpan.FromMinutes(360);

 const int EsimMaxPayloadBytes = 26624;
 const int EsimSourceTimeoutSeconds = 12;
 const int EsimPrimaryAttemptSeconds = 7;
 const int EsimMaxResponseBytes = 2 * 1024 * 1024;
 const string EsimErApiUrl = "https://open.er-api.com/v6/latest/CNY";

 const string EsimCatZeroLowKeep = "zero_low_keep";
 const string EsimCatDataRoaming = "data_roaming_esim";
 const string EsimCatHardwareVoip = "esim_hardware_voip";

 static readonly TimeSpan esimRegexTimeout = TimeSpan.FromMilliseconds(500);

 static readonly Regex esimControlCharRegex = new Regex(
  @"[\r\n\t\x00-\x1F\x7F]+",
  RegexOptions.Compiled,
  esimRegexTimeout);

 static readonly Regex esimMarketNoiseRegex = new Regex(
  @"(?i)(?:测试商品|补差价|运费专拍|占位链接)",
  RegexOptions.Compiled,
  esimRegexTimeout);

 static readonly Regex esimGvTitleRegex = new Regex(
  @"(?i)(?:\bgoogle\s*voice\b|\bgv\s*号|\bgv\s*实体|\bgv\s*成品|\bgv\b|谷歌语音)",
  RegexOptions.Compiled,
  esimRegexTimeout);

 static readonly Regex esimGvExcludeRegex = new Regex(
  @"(?i)(?:不是谷歌|非谷歌|未接马|未接码|无接码)",
  RegexOptions.Compiled,
  esimRegexTimeout);

 static readonly Regex esimSmsExcludeRegex = new Regex(
  @"(?i)(?:未接马|未接码|无接码)",
  RegexOptions.Compiled,
  esimRegexTimeout);

 public sealed class EsimFxRateInfo {
  public string code { get; set; }
  public decimal fx_to_cny { get; set; }
  public bool live { get; set; }
 }

 public sealed class EsimSourceStatus {
  public bool ok { get; set; }
  public string source_used { get; set; }
  public int currencies_live { get; set; }
  public string detail { get; set; }
 }

 public sealed class EsimMarketRef {
  public decimal google_voice_cny { get; set; }
  public string google_voice_label { get; set; }
  public decimal phone_verification_cny { get; set; }
  public string phone_verification_label { get; set; }
  public decimal apple_id_cny { get; set; }
  public string apple_id_label { get; set; }
  public decimal vcc_cny { get; set; }
  public string vcc_label { get; set; }
 }

 public sealed class EsimSmsRef {
  public int items_count { get; set; }
  public int platforms_count { get; set; }
  public string updated_at { get; set; }
 }

 public sealed class EsimCategoriesSummary {
  public int zero_low_keep { get; set; }
  public int data_roaming_esim { get; set; }
  public int esim_hardware_voip { get; set; }
 }

 public sealed class EsimRadarSummary {
  public int total { get; set; }
  public bool live_fx_ok { get; set; }
  public int cn_no_esim_ok_count { get; set; }
  public int cn_roaming_sms_free_count { get; set; }
  public int native_carrier_count { get; set; }
  public int zero_annual_keep_count { get; set; }
  public decimal lowest_paid_keep_cny { get; set; }
  public string lowest_paid_keep_name { get; set; }
  public decimal lowest_3yr_native_cny { get; set; }
  public string lowest_3yr_native_name { get; set; }
  public EsimCategoriesSummary categories { get; set; }
 }

 public sealed class EsimRadarItem {
  public string id { get; set; }
  public string name { get; set; }
  public string region_label { get; set; }
  public string category { get; set; }
  public string currency { get; set; }
  public decimal fx_to_cny { get; set; }
  public decimal init_buy_cny { get; set; }
  public decimal annual_keep_native { get; set; }
  public decimal annual_keep_cny { get; set; }
  public decimal cost_1yr_cny { get; set; }
  public decimal cost_3yr_cny { get; set; }
  public decimal cost_5yr_cny { get; set; }
  public bool cn_phone_no_esim_ok { get; set; }
  public bool cn_roaming_sms_free { get; set; }
  public bool is_native_carrier { get; set; }
  public string keep_alive_rule_cn { get; set; }
  public decimal market_floor_cny { get; set; }
  public string market_floor_label { get; set; }
  public bool live_verified { get; set; }
  public string apply_tip_cn { get; set; }
  public string url { get; set; }
 }

 public sealed class EsimRadarPayload {
  public string updated_at { get; set; }
  public decimal usd_cny { get; set; }
  public EsimSourceStatus sources { get; set; }
  public Dictionary<string, decimal> fx_rates { get; set; }
  public EsimMarketRef market_refs { get; set; }
  public EsimSmsRef sms_ref { get; set; }
  public EsimRadarSummary summary { get; set; }
  public List<EsimRadarItem> items { get; set; }
 }

 sealed class EsimFxBound {
  public string Code;
  public decimal MinFxToCny;
  public decimal MaxFxToCny;
  public decimal DefaultFxToCny;

  public EsimFxBound(string code, decimal minFx, decimal maxFx, decimal defFx) {
   Code = code;
   MinFxToCny = minFx;
   MaxFxToCny = maxFx;
   DefaultFxToCny = defFx;
  }
 }

 sealed class EsimMarketFloorQuote {
  public decimal PriceCny;
  public string Label;
 }

 sealed class EsimCatalogSpec {
  public string Id;
  public string Name;
  public string RegionLabel;
  public string Category;
  public string Currency;
  public decimal InitBuyFixedCny;
  public decimal InitBuyNative;
  public decimal AnnualKeepNative;
  public bool CnPhoneNoEsimOk;
  public bool CnRoamingSmsFree;
  public bool IsNativeCarrier;
  public string KeepAliveRuleCn;
  public string MarketRefKey;
  public string ApplyTipCn;
  public string Url;

  public EsimCatalogSpec(
   string id,
   string name,
   string regionLabel,
   string category,
   string currency,
   decimal initBuyFixedCny,
   decimal initBuyNative,
   decimal annualKeepNative,
   bool cnPhoneNoEsimOk,
   bool cnRoamingSmsFree,
   bool isNativeCarrier,
   string keepAliveRuleCn,
   string marketRefKey,
   string applyTipCn,
   string url) {
   Id = id;
   Name = name;
   RegionLabel = regionLabel;
   Category = category;
   Currency = currency;
   InitBuyFixedCny = initBuyFixedCny;
   InitBuyNative = initBuyNative;
   AnnualKeepNative = annualKeepNative;
   CnPhoneNoEsimOk = cnPhoneNoEsimOk;
   CnRoamingSmsFree = cnRoamingSmsFree;
   IsNativeCarrier = isNativeCarrier;
   KeepAliveRuleCn = keepAliveRuleCn;
   MarketRefKey = marketRefKey;
   ApplyTipCn = applyTipCn;
   Url = url;
  }
 }

 static readonly EsimFxBound[] esimFxBounds = {
  new EsimFxBound("USD", 5.50m, 9.00m, 7.25m),
  new EsimFxBound("GBP", 7.00m, 11.50m, 9.15m),
  new EsimFxBound("HKD", 0.70m, 1.15m, 0.93m),
  new EsimFxBound("EUR", 6.00m, 10.00m, 7.85m),
  new EsimFxBound("NZD", 3.20m, 5.80m, 4.35m),
  new EsimFxBound("AUD", 3.50m, 6.20m, 4.75m),
  new EsimFxBound("MOP", 0.68m, 1.15m, 0.90m)
 };

 static readonly EsimCatalogSpec[] esimCatalog = {
  // ===== 1. zero_low_keep (8) =====
  new EsimCatalogSpec(
   "uk-giffgaff",
   "英国 Giffgaff 实体卡/eSIM (£0 月租 · 180天发1短信保号)",
   "英国 +44",
   EsimCatZeroLowKeep,
   "GBP",
   0m, 10m, 0.60m,
   true, true, true,
   "每180天发1条国际短信(£0.30/条)或产生余额变动，首充£10可用多年",
   "phone verification",
   "官网可免费直邮国内或直接App转eSIM；激活首充£10免选月包，纯PayAsYouGo保号",
   "https://www.giffgaff.com/"),

  new EsimCatalogSpec(
   "hk-clubsim",
   "香港 Club SIM (HK$6/年 课金保号)",
   "香港 +852",
   EsimCatZeroLowKeep,
   "HKD",
   0m, 50m, 6m,
   true, true, true,
   "每365天在App购买HK$6短信组合包即自动延期1年，大陆漫游收码免费",
   "apple id",
   "支持内地港澳通行证/护照线上实名，可选实体卡或eSIM，港服服务与AI注册通用",
   "https://www.clubsim.com.hk/"),

  new EsimCatalogSpec(
   "us-ultramobile-paygo",
   "美国 Ultra Mobile PayGo 紫卡 ($3/月 实体原生美卡)",
   "美国 +1",
   EsimCatZeroLowKeep,
   "USD",
   168m, 0m, 36m,
   true, true, true,
   "每月$3含100分钟通话+100条短信，连国内Wi-Fi开Wi-Fi Calling免漫游费",
   "phone verification",
   "T-Mobile原生实体号段，金融/银行/Claude/OpenAI最高过检率，注意关蜂窝数据防扣费",
   "https://www.ultramobile.com/paygo/"),

  new EsimCatalogSpec(
   "us-tello-esim",
   "美国 Tello Mobile eSIM ($5/月 Wi-Fi Calling 免漫游收码)",
   "美国 +1",
   EsimCatZeroLowKeep,
   "USD",
   0m, 3m, 60m,
   false, true, true,
   "选最低$5无流量100分钟+无限短信套餐，国内开Wi-Fi Calling零漫游费收发",
   "vcc",
   "支持国内直连官网用外币卡/PayPal买eSIM并国内激活，国行无eSIM需配ESTK/9eSIM",
   "https://tello.com/"),

  new EsimCatalogSpec(
   "hk-3hk-diy",
   "香港 哈哈卡 / 3HK DIY (HK$33-50/年 大湾区收码)",
   "香港 +852",
   EsimCatZeroLowKeep,
   "HKD",
   0m, 50m, 38m,
   true, true, true,
   "每年续购HK$33-50大湾区流量/保号储值即延期365天，内地漫游直接免费收短信",
   "apple id",
   "和记3HK原生号段，可选实体卡或官网直出eSIM，支持港澳通行证/护照在线实名",
   "https://www.three.com.hk/prepaid/DIY/tc/offer/travel"),

  new EsimCatalogSpec(
   "nz-skinny",
   "新西兰 Skinny 实体卡 (NZ$5/年 长期保号)",
   "新西兰 +64",
   EsimCatZeroLowKeep,
   "NZD",
   68m, 0m, 5m,
   true, true, true,
   "每365天内充值最低NZ$5即可再续一年，国内漫游收短信免费且余额可留存",
   "phone verification",
   "Spark NZ原生网络实体卡，适合注册海外AI与港区/澳新服务，激活时切记关闭移动数据",
   "https://www.skinny.co.nz/"),

  new EsimCatalogSpec(
   "eu-elisa-simyo",
   "爱沙尼亚 Elisa / 荷兰 Simyo 低成本欧卡",
   "欧盟 +372/+31",
   EsimCatZeroLowKeep,
   "EUR",
   75m, 0m, 10m,
   true, true, true,
   "每6-12个月小额充值€5-10或发1条计费短信延期，欧洲区原生收码免费",
   "vcc",
   "适合欧区银行/Wise/欧服AI与独立站验证，优先确认Simyo eSIM或Elisa实体卡渠道",
   "https://www.simyo.nl/"),

  new EsimCatalogSpec(
   "mo-ctm-chill",
   "澳门 CTM 预付卡 / 蓝卡低消保号",
   "澳门 +853",
   EsimCatZeroLowKeep,
   "MOP",
   0m, 50m, 50m,
   true, true, true,
   "每180天小额充值MOP50延长有效期，大湾区及内地漫游接短信零额外费用",
   "apple id",
   "澳门电讯原生号段，蓝卡可配大湾区流量包直连海外网络，支持证件自助实名",
   "https://www.ctm.net/"),

  // ===== 2. data_roaming_esim (5) =====
  new EsimCatalogSpec(
   "roamless-global",
   "Roamless Global eSIM (余额永不过期按MB计费)",
   "全球 200+ 地",
   EsimCatDataRoaming,
   "USD",
   0m, 0m, 10m,
   false, false, false,
   "单一全球eSIM按量扣费，账户余额永不过期无年费，按年均$10轻度漫游测算",
   "vcc",
   "纯数据漫游eSIM（原生海外出口IP），适合AI出海防风控与出差应急，不含实体收码号",
   "https://roamless.com/"),

  new EsimCatalogSpec(
   "redteago-esim",
   "RedteaGO 红茶移动 eSIM (国内直购含号/流量)",
   "全球 / 欧美亚",
   EsimCatDataRoaming,
   "USD",
   0m, 0m, 12m,
   false, true, false,
   "支持支付宝/外币卡按需购365天长效流量或含奥地利收码号套餐，到期再续",
   "apple id",
   "国人友好可直连下单，部分套餐自带+43接收短信能力；国行手机需搭ESTK/9eSIM写入",
   "https://esim.redteago.com/"),

  new EsimCatalogSpec(
   "airalo-discover-plus",
   "Airalo Discover+ 全球含号 eSIM",
   "全球 130+ 国",
   EsimCatDataRoaming,
   "USD",
   0m, 0m, 89m,
   false, true, false,
   "Discover+年包365天有效含全球流量+国际通话与短信收发，适合高频跨境差旅",
   "vcc",
   "单次购买一步到位覆盖全球漫游+短信；若仅保号收码优先选Giffgaff/Club SIM更省",
   "https://www.airalo.com/"),

  new EsimCatalogSpec(
   "eskimo-travel",
   "Eskimo.travel eSIM (2年超长有效全球流量)",
   "全球 80+ 国",
   EsimCatDataRoaming,
   "USD",
   0m, 0m, 7m,
   false, false, false,
   "全球流量包有效期长达2年（折合$7/年起），每次续购或转赠均自动再延2年",
   "vcc",
   "新加坡出海流量通道，纯数据不含手机号，超低年均成本适合长期备胎漫游网络",
   "https://www.eskimo.travel/"),

  new EsimCatalogSpec(
   "bnesim-lifetime",
   "BNESIM 永不过期流量 eSIM",
   "全球 / 欧洲",
   EsimCatDataRoaming,
   "EUR",
   0m, 0m, 12m,
   false, false, false,
   "One-Time永不过期流量包按需消耗不设到期日，按年均€12小额补量测算",
   "vcc",
   "可选欧洲/亚洲/全球单国或多国永不过期流量包，注册常有首单码，无自带收码号",
   "https://www.bnesim.com/"),

  // ===== 3. esim_hardware_voip (5) =====
  new EsimCatalogSpec(
   "estk-5ber-card",
   "ESTK.me / 5ber 可写实体 eSIM 芯片卡 (国行秒写15张海外eSIM)",
   "国行手机神器",
   EsimCatHardwareVoip,
   "USD",
   0m, 25m, 0m,
   true, true, true,
   "硬件实体SIM卡一次买断¥0年费，国行Android/iPhone可反复写入切换15+张海外eSIM",
   "phone verification",
   "国行无eSIM机救星：把Tello/Club SIM/Roamless写入实体卡槽，保留原生运营商属性",
   "https://www.estk.me/"),

  new EsimCatalogSpec(
   "9esim-opensource",
   "9eSIM 开源可写实体 eSIM 卡 (开源LPA客户端)",
   "国行开源写卡",
   EsimCatHardwareVoip,
   "USD",
   0m, 22m, 0m,
   true, true, true,
   "硬件一次买断¥0年费，兼容EasyEUICC/OpenEUICC开源客户端且支持USB读卡器写入",
   "phone verification",
   "不绑定厂商闭源App与云端次数限制，换机直插卡槽即用，搭配低价海外eSIM性价比最高",
   "https://www.9esim.com/"),

  new EsimCatalogSpec(
   "google-voice-us",
   "Google Voice 美国永久号码 ($0 月租防回收)",
   "美国 +1 VoIP",
   EsimCatHardwareVoip,
   "USD",
   45m, 0m, 0m,
   true, true, false,
   "永久$0月租，每90天用App发1条短信或打1次免费美国电话防回收（建议设提醒）",
   "google voice",
   "纯App/网页收发适合常规海外注册与通知；属VoIP号段，OpenAI/银行等强风控易拦截",
   "https://voice.google.com/"),

  new EsimCatalogSpec(
   "jmp-chat-xmpp",
   "JMP.chat 开源 XMPP 美加号",
   "美/加 +1 VoIP",
   EsimCatHardwareVoip,
   "USD",
   0m, 5m, 36m,
   true, true, false,
   "月费$2.99（年约$36）按余额扣费，支持开源XMPP全端收发短信、语音及转发邮件",
   "vcc",
   "重视隐私与自动化Webhook的极客优选，支持加密支付；属VoIP号段注意强风控限制",
   "https://jmp.chat/"),

  new EsimCatalogSpec(
   "talkatone-textnow",
   "Talkatone / TextNow 免费美加 VoIP 号 ($0 仅限非强风控)",
   "美/加 +1 免费",
   EsimCatHardwareVoip,
   "USD",
   0m, 0m, 0m,
   true, true, false,
   "免费保号需每30天内主动收发短信或拨打一次电话，且须保持纯净美区节点防封",
   "phone verification",
   "零成本临时注册常规App与测试账号可用，但免费版常屏蔽验证码且几乎被主流AI风控拦截",
   "https://www.talkatone.com/")
 };

 static string EsimCleanText(string value, int maxLen) {
  if (string.IsNullOrWhiteSpace(value)) return "";
  string cleaned;
  try {
   cleaned = esimControlCharRegex.Replace(value, " ").Trim();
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

 static decimal EsimRoundClean(decimal value, int decimals) {
  decimal rounded = Math.Round(value, decimals, MidpointRounding.AwayFromZero);
  if (rounded == 0m) return 0m;
  string fmt = decimals <= 2 ? "0.##" : "0.####";
  decimal clean;
  if (decimal.TryParse(rounded.ToString(fmt, CultureInfo.InvariantCulture), NumberStyles.Number, CultureInfo.InvariantCulture, out clean)) {
   return clean;
  }
  return rounded;
 }

 static bool EsimTryParseDecimal(object raw, out decimal value) {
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

 static EsimFxBound EsimFindBound(string code) {
  for (int i = 0; i < esimFxBounds.Length; i++) {
   if (string.Equals(esimFxBounds[i].Code, code, StringComparison.OrdinalIgnoreCase)) {
    return esimFxBounds[i];
   }
  }
  return null;
 }

 internal static decimal ClampEsimFxToCny(string code, decimal rawFxToCny, out bool inRange) {
  inRange = false;
  if (string.Equals(code, "CNY", StringComparison.OrdinalIgnoreCase)) {
   inRange = true;
   return 1m;
  }
  var b = EsimFindBound(code);
  if (b == null) return 0m;
  if (rawFxToCny >= b.MinFxToCny && rawFxToCny <= b.MaxFxToCny) {
   inRange = true;
   return EsimRoundClean(rawFxToCny, 4);
  }
  return b.DefaultFxToCny;
 }

 internal static Dictionary<string, decimal> ParseEsimErApiFxToCny(string raw, out bool ok, out int liveCount) {
  var result = new Dictionary<string, decimal>(8, StringComparer.OrdinalIgnoreCase);
  ok = false;
  liveCount = 0;
  if (string.IsNullOrWhiteSpace(raw) || !IsLikelyValidJson(raw)) return result;
  try {
   var root = Codec().DeserializeObject(raw) as Dictionary<string, object>;
   if (root == null) return result;
   object resObj;
   if (root.TryGetValue("result", out resObj) && resObj != null) {
    string resStr = Convert.ToString(resObj, CultureInfo.InvariantCulture);
    if (!string.Equals(resStr, "success", StringComparison.OrdinalIgnoreCase)) return result;
   }
   object baseObj;
   if (root.TryGetValue("base_code", out baseObj) && baseObj != null) {
    string baseStr = Convert.ToString(baseObj, CultureInfo.InvariantCulture);
    if (!string.Equals(baseStr, "CNY", StringComparison.OrdinalIgnoreCase)) return result;
   }
   object ratesObj;
   if (!root.TryGetValue("rates", out ratesObj)) return result;
   var ratesDict = ratesObj as Dictionary<string, object>;
   if (ratesDict == null) return result;

   for (int i = 0; i < esimFxBounds.Length; i++) {
    var b = esimFxBounds[i];
    object vObj;
    decimal unitsPerCny;
    if (!ratesDict.TryGetValue(b.Code, out vObj) || !EsimTryParseDecimal(vObj, out unitsPerCny)) continue;
    if (unitsPerCny <= 0.0001m || unitsPerCny >= 100000m) continue;
    decimal inv = 1m / unitsPerCny;
    bool inRange;
    decimal clamped = ClampEsimFxToCny(b.Code, inv, out inRange);
    if (inRange) {
     result[b.Code] = clamped;
    }
   }
   liveCount = result.Count;
   ok = liveCount >= 4 && result.ContainsKey("USD") && result.ContainsKey("GBP") && result.ContainsKey("HKD");
  } catch (Exception) {
   result.Clear();
   liveCount = 0;
   ok = false;
  }
  return result;
 }

 static Dictionary<string, decimal> ParseEsimFallbackFxPayment(string fxPaymentRaw) {
  var result = new Dictionary<string, decimal>(8, StringComparer.OrdinalIgnoreCase);
  if (string.IsNullOrWhiteSpace(fxPaymentRaw) || !IsLikelyValidJson(fxPaymentRaw)) return result;
  try {
   var root = Codec().DeserializeObject(fxPaymentRaw) as Dictionary<string, object>;
   if (root == null) return result;
   object curObj;
   if (!root.TryGetValue("currencies", out curObj)) return result;
   var curList = curObj as IList;
   if (curList == null) return result;

   for (int i = 0; i < curList.Count; i++) {
    var cDict = curList[i] as Dictionary<string, object>;
    if (cDict == null) continue;
    object codeObj;
    if (!cDict.TryGetValue("code", out codeObj) || codeObj == null) continue;
    string code = Convert.ToString(codeObj, CultureInfo.InvariantCulture).Trim().ToUpperInvariant();
    if (EsimFindBound(code) == null) continue;

    decimal fxToCny = 0m;
    object cnyPerUnitObj;
    decimal val;
    if (cDict.TryGetValue("cny_per_unit", out cnyPerUnitObj) && EsimTryParseDecimal(cnyPerUnitObj, out val) && val > 0m) {
     fxToCny = val;
    } else {
     object upcObj;
     if (cDict.TryGetValue("units_per_cny", out upcObj) && EsimTryParseDecimal(upcObj, out val) && val > 0.0001m) {
      fxToCny = 1m / val;
     }
    }
    if (fxToCny <= 0m) continue;
    bool inRange;
    decimal clamped = ClampEsimFxToCny(code, fxToCny, out inRange);
    if (inRange) result[code] = clamped;
   }

   // MOP is pegged closely to HKD (~1.03 MOP = 1 HKD) when live-fx-payment lacks MOP.
   decimal hkdFx;
   if (!result.ContainsKey("MOP") && result.TryGetValue("HKD", out hkdFx) && hkdFx > 0m) {
    bool inRange;
    decimal mopEst = ClampEsimFxToCny("MOP", hkdFx / 1.03m, out inRange);
    if (inRange) result["MOP"] = mopEst;
   }
  } catch (Exception) {
   result.Clear();
  }
  return result;
 }

 static bool HasValidPriorEsimCache(string existingCacheRaw) {
  if (string.IsNullOrWhiteSpace(existingCacheRaw) || !IsLikelyValidJson(existingCacheRaw)) return false;
  try {
   var root = Codec().DeserializeObject(existingCacheRaw) as Dictionary<string, object>;
   if (root == null) return false;
   object itemsObj;
   if (!root.TryGetValue("items", out itemsObj)) return false;
   var list = itemsObj as IList;
   return list != null && list.Count >= 10;
  } catch (Exception) {
   return false;
  }
 }

 static EsimSmsRef ParseEsimSmsRef(string smsPricesRaw) {
  var info = new EsimSmsRef { items_count = 0, platforms_count = 0, updated_at = "" };
  if (string.IsNullOrWhiteSpace(smsPricesRaw) || !IsLikelyValidJson(smsPricesRaw)) return info;
  try {
   var root = Codec().DeserializeObject(smsPricesRaw) as Dictionary<string, object>;
   if (root == null) return info;
   object itemsObj;
   if (root.TryGetValue("items", out itemsObj)) {
    var list = itemsObj as IList;
    if (list != null) info.items_count = list.Count;
   }
   object platsObj;
   if (root.TryGetValue("platforms", out platsObj)) {
    var list = platsObj as IList;
    if (list != null) info.platforms_count = list.Count;
   }
   object updObj;
   if (root.TryGetValue("updated_at", out updObj) && updObj != null) {
    info.updated_at = EsimCleanText(Convert.ToString(updObj, CultureInfo.InvariantCulture), 32);
   }
  } catch (Exception) {
   return new EsimSmsRef { items_count = 0, platforms_count = 0, updated_at = "" };
  }
  return info;
 }

 internal static EsimMarketRef ExtractEsimMarketFloors(string marketsPath) {
  var refs = new EsimMarketRef {
   google_voice_cny = 0m,
   google_voice_label = "",
   phone_verification_cny = 0m,
   phone_verification_label = "",
   apple_id_cny = 0m,
   apple_id_label = "",
   vcc_cny = 0m,
   vcc_label = ""
  };
  if (string.IsNullOrEmpty(marketsPath) || !File.Exists(marketsPath)) return refs;

  var trustedBest = new Dictionary<string, EsimMarketFloorQuote>(4, StringComparer.OrdinalIgnoreCase);
  var anyBest = new Dictionary<string, EsimMarketFloorQuote>(4, StringComparer.OrdinalIgnoreCase);

  try {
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
   if (boards == null || boards.Count == 0) return refs;

   for (int bIdx = 0; bIdx < boards.Count; bIdx++) {
    var board = boards[bIdx];
    if (board == null || !string.IsNullOrEmpty(board.error) || board.rows == null || board.rows.Count == 0) continue;
    string siteName = EsimCleanText(board.site, 24);
    if (string.IsNullOrEmpty(siteName)) siteName = "11站卡网";

    for (int rIdx = 0; rIdx < board.rows.Count; rIdx++) {
     var q = board.rows[rIdx];
     if (q == null || q.price <= 0m || q.ephemeral) continue;
     if (!IsStrictQuoteInStock(q)) continue;

     string title = q.title ?? "";
     bool isNoise = false;
     try { isNoise = esimMarketNoiseRegex.IsMatch(title); } catch (RegexMatchTimeoutException) { isNoise = false; }
     if (isNoise) continue;

     decimal price = EsimRoundClean(q.price, 2);
     if (price <= 0m) continue;

     string prod = (q.product ?? "").Trim();
     string shop = EsimCleanText(q.shop, 20);
     string sourceLbl = string.IsNullOrEmpty(shop) ? siteName : (siteName + " · " + shop);

     string matchedKey = null;
     if (string.Equals(prod, "google voice", StringComparison.OrdinalIgnoreCase)) {
      if (price >= 5m) matchedKey = "google voice";
     } else {
      bool isGvTitle = false;
      bool isGvExcl = false;
      try {
       isGvTitle = esimGvTitleRegex.IsMatch(title);
       if (isGvTitle) isGvExcl = esimGvExcludeRegex.IsMatch(title);
      } catch (RegexMatchTimeoutException) {
       isGvTitle = false;
      }
      if (isGvTitle && !isGvExcl && price >= 5m) {
       matchedKey = "google voice";
      }
     }

     if (matchedKey == null) {
      if (string.Equals(prod, "phone verification", StringComparison.OrdinalIgnoreCase)) {
       bool isUnverified = false;
       try { isUnverified = esimSmsExcludeRegex.IsMatch(title); } catch (RegexMatchTimeoutException) { isUnverified = false; }
       if (!isUnverified && price >= 0.50m) matchedKey = "phone verification";
      } else if (string.Equals(prod, "apple id", StringComparison.OrdinalIgnoreCase)) {
       if (price >= 1m) matchedKey = "apple id";
      } else if (string.Equals(prod, "vcc", StringComparison.OrdinalIgnoreCase)) {
       if (price >= 1m) matchedKey = "vcc";
      }
     }

     if (matchedKey == null) continue;

     EsimMarketFloorQuote curAny;
     if (!anyBest.TryGetValue(matchedKey, out curAny) || price < curAny.PriceCny) {
      anyBest[matchedKey] = new EsimMarketFloorQuote { PriceCny = price, Label = sourceLbl };
     }
     if (q.trusted) {
      EsimMarketFloorQuote curTrusted;
      if (!trustedBest.TryGetValue(matchedKey, out curTrusted) || price < curTrusted.PriceCny) {
       trustedBest[matchedKey] = new EsimMarketFloorQuote { PriceCny = price, Label = sourceLbl };
      }
     }
    }
   }

   EsimMarketFloorQuote qGv;
   if (trustedBest.TryGetValue("google voice", out qGv) || anyBest.TryGetValue("google voice", out qGv)) {
    refs.google_voice_cny = qGv.PriceCny;
    refs.google_voice_label = qGv.Label;
   }
   EsimMarketFloorQuote qPv;
   if (trustedBest.TryGetValue("phone verification", out qPv) || anyBest.TryGetValue("phone verification", out qPv)) {
    refs.phone_verification_cny = qPv.PriceCny;
    refs.phone_verification_label = qPv.Label;
   }
   EsimMarketFloorQuote qAp;
   if (trustedBest.TryGetValue("apple id", out qAp) || anyBest.TryGetValue("apple id", out qAp)) {
    refs.apple_id_cny = qAp.PriceCny;
    refs.apple_id_label = qAp.Label;
   }
   EsimMarketFloorQuote qVcc;
   if (trustedBest.TryGetValue("vcc", out qVcc) || anyBest.TryGetValue("vcc", out qVcc)) {
    refs.vcc_cny = qVcc.PriceCny;
    refs.vcc_label = qVcc.Label;
   }
  } catch (Exception) {
   return refs;
  }
  return refs;
 }

 static void EsimResolveMarketFloor(string key, EsimMarketRef mRef, out decimal floorCny, out string floorLabel) {
  floorCny = 0m;
  floorLabel = "";
  if (mRef == null || string.IsNullOrEmpty(key)) return;
  if (string.Equals(key, "google voice", StringComparison.OrdinalIgnoreCase)) {
   if (mRef.google_voice_cny > 0m) {
    floorCny = mRef.google_voice_cny;
    floorLabel = "11站 GV底价 · " + mRef.google_voice_label;
   } else if (mRef.phone_verification_cny > 0m) {
    floorCny = mRef.phone_verification_cny;
    floorLabel = "11站接码参考 · " + mRef.phone_verification_label;
   }
  } else if (string.Equals(key, "phone verification", StringComparison.OrdinalIgnoreCase)) {
   if (mRef.phone_verification_cny > 0m) {
    floorCny = mRef.phone_verification_cny;
    floorLabel = "11站接码底价 · " + mRef.phone_verification_label;
   }
  } else if (string.Equals(key, "apple id", StringComparison.OrdinalIgnoreCase)) {
   if (mRef.apple_id_cny > 0m) {
    floorCny = mRef.apple_id_cny;
    floorLabel = "11站 Apple ID · " + mRef.apple_id_label;
   }
  } else if (string.Equals(key, "vcc", StringComparison.OrdinalIgnoreCase)) {
   if (mRef.vcc_cny > 0m) {
    floorCny = mRef.vcc_cny;
    floorLabel = "11站 VCC底价 · " + mRef.vcc_label;
   }
  }
 }

 static string EsimSanitizeHttpsUrl(string url) {
  if (string.IsNullOrWhiteSpace(url)) return "";
  Uri parsed;
  if (Uri.TryCreate(url.Trim(), UriKind.Absolute, out parsed) && IsSafeHttpsUri(parsed)) {
   return parsed.AbsoluteUri;
  }
  return "";
 }

 internal static string BuildOverseasESimRadarJson(
  string erApiRaw,
  string fxPaymentRaw,
  string marketsPath,
  string smsPricesRaw,
  string existingCacheRaw) {
  bool erOk;
  int erLiveCount;
  var liveFxMap = ParseEsimErApiFxToCny(erApiRaw, out erOk, out erLiveCount);

  // Failure preservation: if live ER-API fails and valid prior cache exists, return null to preserve prior live FX.
  if (!erOk && HasValidPriorEsimCache(existingCacheRaw)) {
   return null;
  }

  var fallbackFxMap = ParseEsimFallbackFxPayment(fxPaymentRaw);

  var resolvedFx = new Dictionary<string, decimal>(8, StringComparer.OrdinalIgnoreCase);
  var liveFlagMap = new Dictionary<string, bool>(8, StringComparer.OrdinalIgnoreCase);
  for (int i = 0; i < esimFxBounds.Length; i++) {
   var b = esimFxBounds[i];
   decimal rate;
   if (erOk && liveFxMap.TryGetValue(b.Code, out rate)) {
    resolvedFx[b.Code] = rate;
    liveFlagMap[b.Code] = true;
   } else if (fallbackFxMap.TryGetValue(b.Code, out rate)) {
    resolvedFx[b.Code] = rate;
    liveFlagMap[b.Code] = false;
   } else {
    resolvedFx[b.Code] = b.DefaultFxToCny;
    liveFlagMap[b.Code] = false;
   }
  }

  string fxSourceUsed = erOk ? "er_api" : (fallbackFxMap.Count > 0 ? "fx_payment_cache" : "static_default");
  var marketRefs = ExtractEsimMarketFloors(marketsPath);
  var smsRef = ParseEsimSmsRef(smsPricesRaw);

  var items = new List<EsimRadarItem>(esimCatalog.Length);
  int catKeep = 0, catRoam = 0, catHw = 0;
  int cnNoEsimOk = 0, cnSmsFree = 0, nativeCarrier = 0, zeroAnnualKeep = 0;
  decimal lowestPaidKeepCny = decimal.MaxValue;
  string lowestPaidKeepName = "";
  decimal lowest3yrNativeCny = decimal.MaxValue;
  string lowest3yrNativeName = "";

  for (int i = 0; i < esimCatalog.Length; i++) {
   var spec = esimCatalog[i];
   string safeUrl = EsimSanitizeHttpsUrl(spec.Url);
   if (string.IsNullOrEmpty(safeUrl)) continue;

   decimal fxToCny;
   if (!resolvedFx.TryGetValue(spec.Currency, out fxToCny) || fxToCny <= 0m) {
    fxToCny = 7.25m;
   }
   bool itemLive = false;
   liveFlagMap.TryGetValue(spec.Currency, out itemLive);
   if (!erOk) itemLive = false;

   decimal initBuyCny = EsimRoundClean(spec.InitBuyFixedCny + (spec.InitBuyNative * fxToCny), 2);
   decimal annualKeepCny = EsimRoundClean(spec.AnnualKeepNative * fxToCny, 2);
   decimal cost1yr = EsimRoundClean(initBuyCny + annualKeepCny, 2);
   decimal cost3yr = EsimRoundClean(initBuyCny + (annualKeepCny * 3m), 2);
   decimal cost5yr = EsimRoundClean(initBuyCny + (annualKeepCny * 5m), 2);

   decimal floorCny;
   string floorLabel;
   EsimResolveMarketFloor(spec.MarketRefKey, marketRefs, out floorCny, out floorLabel);

   if (string.Equals(spec.Category, EsimCatZeroLowKeep, StringComparison.Ordinal)) catKeep++;
   else if (string.Equals(spec.Category, EsimCatDataRoaming, StringComparison.Ordinal)) catRoam++;
   else if (string.Equals(spec.Category, EsimCatHardwareVoip, StringComparison.Ordinal)) catHw++;

   if (spec.CnPhoneNoEsimOk) cnNoEsimOk++;
   if (spec.CnRoamingSmsFree) cnSmsFree++;
   if (spec.IsNativeCarrier) nativeCarrier++;
   if (annualKeepCny <= 0m) zeroAnnualKeep++;

   if (string.Equals(spec.Category, EsimCatZeroLowKeep, StringComparison.Ordinal) && annualKeepCny > 0m && annualKeepCny < lowestPaidKeepCny) {
    lowestPaidKeepCny = annualKeepCny;
    lowestPaidKeepName = spec.Name;
   }
   if (spec.IsNativeCarrier && string.Equals(spec.Category, EsimCatZeroLowKeep, StringComparison.Ordinal) && cost3yr > 0m && cost3yr < lowest3yrNativeCny) {
    lowest3yrNativeCny = cost3yr;
    lowest3yrNativeName = spec.Name;
   }

   items.Add(new EsimRadarItem {
    id = spec.Id,
    name = spec.Name,
    region_label = spec.RegionLabel,
    category = spec.Category,
    currency = spec.Currency,
    fx_to_cny = fxToCny,
    init_buy_cny = initBuyCny,
    annual_keep_native = EsimRoundClean(spec.AnnualKeepNative, 2),
    annual_keep_cny = annualKeepCny,
    cost_1yr_cny = cost1yr,
    cost_3yr_cny = cost3yr,
    cost_5yr_cny = cost5yr,
    cn_phone_no_esim_ok = spec.CnPhoneNoEsimOk,
    cn_roaming_sms_free = spec.CnRoamingSmsFree,
    is_native_carrier = spec.IsNativeCarrier,
    keep_alive_rule_cn = EsimCleanText(spec.KeepAliveRuleCn, 68),
    market_floor_cny = floorCny,
    market_floor_label = EsimCleanText(floorLabel, 48),
    live_verified = itemLive,
    apply_tip_cn = EsimCleanText(spec.ApplyTipCn, 72),
    url = safeUrl
   });
  }

  decimal usdCny = resolvedFx.ContainsKey("USD") ? resolvedFx["USD"] : 7.25m;
  var fxSummaryDict = new Dictionary<string, decimal>(esimFxBounds.Length, StringComparer.Ordinal);
  for (int i = 0; i < esimFxBounds.Length; i++) {
   string c = esimFxBounds[i].Code;
   fxSummaryDict[c] = resolvedFx[c];
  }

  var payload = new EsimRadarPayload {
   updated_at = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
   usd_cny = usdCny,
   sources = new EsimSourceStatus {
    ok = erOk,
    source_used = fxSourceUsed,
    currencies_live = erLiveCount,
    detail = erOk
     ? ("ER-API 实时 " + erLiveCount.ToString(CultureInfo.InvariantCulture) + " 币种")
     : (fallbackFxMap.Count > 0 ? "沿用本地汇率缓存" : "静态基准汇率")
   },
   fx_rates = fxSummaryDict,
   market_refs = marketRefs,
   sms_ref = smsRef,
   summary = new EsimRadarSummary {
    total = items.Count,
    live_fx_ok = erOk,
    cn_no_esim_ok_count = cnNoEsimOk,
    cn_roaming_sms_free_count = cnSmsFree,
    native_carrier_count = nativeCarrier,
    zero_annual_keep_count = zeroAnnualKeep,
    lowest_paid_keep_cny = lowestPaidKeepCny < decimal.MaxValue ? lowestPaidKeepCny : 0m,
    lowest_paid_keep_name = EsimCleanText(lowestPaidKeepName, 36),
    lowest_3yr_native_cny = lowest3yrNativeCny < decimal.MaxValue ? lowest3yrNativeCny : 0m,
    lowest_3yr_native_name = EsimCleanText(lowest3yrNativeName, 36),
    categories = new EsimCategoriesSummary {
     zero_low_keep = catKeep,
     data_roaming_esim = catRoam,
     esim_hardware_voip = catHw
    }
   },
   items = items
  };

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  // Progressive trimmer to strictly enforce <= 26,624 bytes (UTF-8 no BOM)
  if (utf8NoBom.GetByteCount(serialized) > EsimMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].apply_tip_cn = EsimCleanText(payload.items[i].apply_tip_cn, 48);
    payload.items[i].keep_alive_rule_cn = EsimCleanText(payload.items[i].keep_alive_rule_cn, 48);
    payload.items[i].market_floor_label = EsimCleanText(payload.items[i].market_floor_label, 32);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > EsimMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].apply_tip_cn = EsimCleanText(payload.items[i].apply_tip_cn, 28);
    payload.items[i].keep_alive_rule_cn = EsimCleanText(payload.items[i].keep_alive_rule_cn, 32);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > EsimMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].apply_tip_cn = "";
    payload.items[i].market_floor_label = "";
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > EsimMaxPayloadBytes) {
   return null;
  }

  return serialized;
 }

 static async Task<string> ReadEsimBoundedStringAsync(HttpResponseMessage resp, int maxBytes, CancellationToken ct) {
  if (resp == null || resp.Content == null) return null;
  using (var stream = await resp.Content.ReadAsStreamAsync())
  using (var ms = new MemoryStream()) {
   byte[] buffer = new byte[16384];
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

 static async Task<string> FetchEsimErApiAsync(HttpClient primary, HttpClient fallback) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(EsimErApiUrl, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(EsimSourceTimeoutSeconds))) {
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
        attemptCts.CancelAfter(TimeSpan.FromSeconds(EsimPrimaryAttemptSeconds));
       }
       using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, ApiAccept, attemptCts.Token)) {
        if (!resp.IsSuccessStatusCode) {
         if (hasFallback) continue;
         return null;
        }
        return await ReadEsimBoundedStringAsync(resp, EsimMaxResponseBytes, attemptCts.Token);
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

 static string ReadEsimOptionalFile(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   string content = ReadTextReadOnlyShared(path);
   return IsLikelyValidJson(content) ? content : null;
  } catch (Exception) {
   return null;
  }
 }

 internal static async Task<string> BuildOverseasESimRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  string fxPaymentRaw = null;
  string smsPricesRaw = null;
  string marketsPath = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = ReadEsimOptionalFile(Path.Combine(cacheDir, "live-esim-roaming.json"));
   fxPaymentRaw = ReadEsimOptionalFile(Path.Combine(cacheDir, "live-fx-payment.json"));
   smsPricesRaw = ReadEsimOptionalFile(Path.Combine(cacheDir, "live-sms-prices.json"));
   marketsPath = Path.Combine(cacheDir, "markets-v1.json");
  }

  string erRaw = await FetchEsimErApiAsync(primary, fallback);
  return await Task.Run(() => BuildOverseasESimRadarJson(erRaw, fxPaymentRaw, marketsPath, smsPricesRaw, existingRaw));
 }

 internal static void SaveOverseasESimCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid overseas eSIM & keep-number radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > EsimMaxPayloadBytes) {
   throw new InvalidDataException("Overseas eSIM radar cache exceeds 26624 byte limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  Directory.CreateDirectory(cacheDir);
  string livePath = Path.Combine(cacheDir, "live-esim-roaming.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncOverseasESimRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-esim-roaming.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, OverseasESimTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["esim-roaming.jsonState"] = "ok";
    data["esim-roaming.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm");
   }
   return;
  }

  try {
   string payload = await BuildOverseasESimRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > EsimMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["esim-roaming.jsonState"] = "error"; }
    }
    return;
   }
   SaveLiveCache("esim-roaming.json", payload);
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["esim-roaming.jsonState"] = "error"; }
   }
  }
 }
}
