using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Net.Http;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

partial class PriceMemoLive {
 public class SmsPricesPayload {
  public string updated_at { get; set; }
  public decimal usd_cny { get; set; }
  public List<SmsSourceStatus> sources { get; set; }
  public List<SmsPlatformInfo> platforms { get; set; }
  public List<SmsPriceItem> items { get; set; }
 }

 public class SmsSourceStatus {
  public string id { get; set; }
  public string name { get; set; }
  public string zone { get; set; }
  public bool ok { get; set; }
  public int count { get; set; }
  public string url { get; set; }
  public string note { get; set; }
 }

 public class SmsPlatformInfo {
  public string id { get; set; }
  public string name { get; set; }
  public string zone { get; set; }
  public string cardType { get; set; }
  public string cardLabel { get; set; }
  public string minTopup { get; set; }
  public string priceRange { get; set; }
  public string payMethods { get; set; }
  public string bestFor { get; set; }
  public string tip { get; set; }
  public string url { get; set; }
 }

 public class SmsPriceItem {
  public string zone { get; set; }
  public string region { get; set; }
  public string regionCode { get; set; }
  public string app { get; set; }
  public string platform { get; set; }
  public string sourceKind { get; set; }
  public string title { get; set; }
  public string cardType { get; set; }
  public string duration { get; set; }
  public decimal priceCny { get; set; }
  public string rawPrice { get; set; }
  public int? stock { get; set; }
  public decimal? successRate { get; set; }
  public bool auto { get; set; }
  public string url { get; set; }
 }

 public class CnAiPayload {
  public string updated_at { get; set; }
  public List<CnAiProduct> products { get; set; }
 }

 public class CnAiProduct {
  public string id { get; set; }
  public string name { get; set; }
  public string vendor { get; set; }
  public string category { get; set; }
  public bool isPool { get; set; }
  public int modelCount { get; set; }
  public string banRisk { get; set; }
  public string loginMethod { get; set; }
  public string accountTip { get; set; }
  public string smsZone { get; set; }
  public string officialUrl { get; set; }
  public string freeTier { get; set; }
  public decimal officialMonthly { get; set; }
  public string officialPlanLabel { get; set; }
  public List<CnAiTier> tiers { get; set; }
  public decimal? kawangLowest { get; set; }
  public int kawangCount { get; set; }
  public string relayKey { get; set; }
  public List<string> tags { get; set; }
  public List<CnAiOffer> offers { get; set; }
 }

 public class CnAiTier {
  public string plan { get; set; }
  public string monthly { get; set; }
  public string yearly { get; set; }
  public string quota { get; set; }
 }

 public class CnAiOffer {
  public string title { get; set; }
  public string shop { get; set; }
  public string platform { get; set; }
  public string delivery { get; set; }
  public string term { get; set; }
  public decimal price { get; set; }
  public int? stock { get; set; }
  public bool auto { get; set; }
  public string warranty { get; set; }
  public string url { get; set; }
 }

 sealed class RegionMeta {
  public string Zone;
  public string Region;
  public string Code;
  public RegionMeta(string zone, string region, string code) {
   Zone = zone;
   Region = region;
   Code = code;
  }
 }

 sealed class SmsPoolBest {
  public decimal PriceUsd;
  public int Pool;
  public string ServiceName;
 }

 sealed class MarketScanRow {
  public string Site;
  public string BoardUrl;
  public Quote Quote;
 }

 sealed class CnAiSpec {
  public string Id;
  public string Name;
  public string Vendor;
  public string Category;
  public bool IsPool;
  public int ModelCount;
  public string BanRisk;
  public string LoginMethod;
  public string AccountTip;
  public string SmsZone;
  public string OfficialUrl;
  public string FreeTier;
  public decimal OfficialMonthly;
  public string OfficialPlanLabel;
  public string RelayKey;
  public string[] Tags;
  public CnAiTier[] Tiers;
  public Regex TitleGuard;
  public bool AllowOverseasModelMention;
  public int MatchPriority;
 }

 const decimal DefaultUsdCnyRate = 7.25m;
 const string KawangSmsPlatformName = "卡网免充接码CDK";

 static readonly Tuple<string, string>[] FiveSimServices = {
  Tuple.Create("openai", "OpenAI / Codex"),
  Tuple.Create("google", "Google / Gmail"),
  Tuple.Create("telegram", "Telegram"),
  Tuple.Create("microsoft", "Microsoft / GitHub"),
  Tuple.Create("apple", "Apple ID"),
  Tuple.Create("tiktok", "TikTok / 社媒"),
  Tuple.Create("wechat", "微信 / QQ"),
  Tuple.Create("tencentqq", "微信 / QQ"),
  Tuple.Create("taobao", "淘宝 / 阿里 / 国内App"),
  Tuple.Create("baidu", "淘宝 / 阿里 / 国内App"),
  Tuple.Create("alipay", "淘宝 / 阿里 / 国内App"),
  Tuple.Create("paypal", "PayPal"),
  Tuple.Create("other", "通用全项目")
 };

 static readonly Dictionary<string, RegionMeta> FiveSimCountryMap = new Dictionary<string, RegionMeta>(StringComparer.OrdinalIgnoreCase) {
  { "china", new RegionMeta("cn", "中国大陆 +86", "CN") },
  { "hongkong", new RegionMeta("cn", "中国香港 +852", "HK") },
  { "taiwan", new RegionMeta("cn", "中国台湾 +886", "TW") },
  { "macau", new RegionMeta("cn", "中国澳门 +853", "MO") },
  { "usa", new RegionMeta("global", "美国 +1", "US") },
  { "england", new RegionMeta("global", "英国 +44", "GB") },
  { "canada", new RegionMeta("global", "加拿大 +1", "CA") },
  { "indonesia", new RegionMeta("global", "印尼 +62", "ID") },
  { "vietnam", new RegionMeta("global", "越南 +84", "VN") },
  { "philippines", new RegionMeta("global", "菲律宾 +63", "PH") },
  { "malaysia", new RegionMeta("global", "马来西亚 +60", "MY") },
  { "japan", new RegionMeta("global", "日本 +81", "JP") },
  { "germany", new RegionMeta("global", "德国 +49", "DE") },
  { "netherlands", new RegionMeta("global", "荷兰 +31", "NL") }
 };

 static readonly Tuple<int, RegionMeta>[] OnlineSimCountries = {
  Tuple.Create(852, new RegionMeta("cn", "中国香港 +852", "HK")),
  Tuple.Create(886, new RegionMeta("cn", "中国台湾 +886", "TW")),
  Tuple.Create(1, new RegionMeta("global", "美国 +1", "US")),
  Tuple.Create(44, new RegionMeta("global", "英国 +44", "GB")),
  Tuple.Create(62, new RegionMeta("global", "印尼 +62", "ID")),
  Tuple.Create(84, new RegionMeta("global", "越南 +84", "VN")),
  Tuple.Create(49, new RegionMeta("global", "德国 +49", "DE"))
 };

 static readonly Dictionary<string, RegionMeta> SmsPoolCountryMap = new Dictionary<string, RegionMeta>(StringComparer.OrdinalIgnoreCase) {
  { "CN", new RegionMeta("cn", "中国大陆 +86", "CN") },
  { "HK", new RegionMeta("cn", "中国香港 +852", "HK") },
  { "TW", new RegionMeta("cn", "中国台湾 +886", "TW") },
  { "MO", new RegionMeta("cn", "中国澳门 +853", "MO") },
  { "US", new RegionMeta("global", "美国 +1", "US") },
  { "GB", new RegionMeta("global", "英国 +44", "GB") },
  { "CA", new RegionMeta("global", "加拿大 +1", "CA") },
  { "ID", new RegionMeta("global", "印尼 +62", "ID") },
  { "VN", new RegionMeta("global", "越南 +84", "VN") },
  { "PH", new RegionMeta("global", "菲律宾 +63", "PH") },
  { "MY", new RegionMeta("global", "马来西亚 +60", "MY") },
  { "JP", new RegionMeta("global", "日本 +81", "JP") },
  { "DE", new RegionMeta("global", "德国 +49", "DE") },
  { "NL", new RegionMeta("global", "荷兰 +31", "NL") }
 };

 static readonly string[] PriceMemoSmsSlugs = {
  "verification-general",
  "chatgpt-access-service",
  "verification-google",
  "verification-claude",
  "verification-cursor",
  "muse-access-service",
  "verification-social",
  "verification-paypal"
 };

 static readonly string[] PriceMemoCnAiQueries = {
  "deepseek",
  "glm",
  "智谱",
  "kimi",
  "千问",
  "通义",
  "百炼",
  "Qwen",
  "豆包",
  "火山方舟",
  "可灵",
  "kling",
  "即梦",
  "Dreamina",
  "minimax",
  "海螺",
  "硅基",
  "硅基流动",
  "SiliconFlow",
  "trae",
  "WPS",
  "金山",
  "超级会员",
  "灵犀",
  "文心",
  "百度文库",
  "秘塔",
  "workbuddy",
  "codebuddy",
  "小浣熊",
  "商汤",
  "zcode",
  "qoder",
  "灵码",
  "codearts",
  "opencode",
  "openclaw",
  "autoclaw",
  "loomy",
  "星火",
  "GitHub 2FA",
  "GitHub 新号",
  "GitHub 老号",
  "GitHub 账号",
  "GitHub 学生",
  "Copilot",
  "企业邮箱"
 };

 static readonly string[] BaseAccountWorkbenchIds = {
  "workbuddy",
  "qoder",
  "opencode",
  "trae"
 };

 sealed class BaseAccountCandidate {
  public int Tier;
  public CnAiOffer Offer;
 }

 static readonly Regex baseAccountFastScanRegex = new Regex(
  @"(?i)(?:\bgithub\b|\bcopilot\b|学生包|高校学生邮箱|\.edu\b|企业谷歌|谷歌企业|企业邮箱|google\s*workspace)",
  RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex baseAccountGitHubRegex = new Regex(
  @"(?i)\bgithub\b",
  RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex baseAccountGitHubDirectRegex = new Regex(
  @"(?i)(?:2fa|老号|新号|新注册|成品|直登|账号|帐号|恢复码|换绑)",
  RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex baseAccountCopilotStudentRegex = new Regex(
  @"(?i)(?:copilot|学生包|学生认证|教育包|高校学生邮箱|\.edu\b.*(?:邮箱|学生))",
  RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex baseAccountEnterpriseEmailRegex = new Regex(
  @"(?i)(?:企业谷歌|谷歌企业|google\s*workspace|企业邮箱.*(?:谷歌|google|2fa)|(?:谷歌|google).*企业邮箱)",
  RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex baseAccountRejectRegex = new Regex(
  @"(?i)(?:临时邮箱|一次性邮箱|1次验证码|25分钟验证码|注册github专用|注册\s*github|邮箱api|接[码马玛🐎🐴]|验证码|无法使用|不可用|codex\s*\d+点|反重力|antigravity|muse\d*亿)",
  RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));

 static readonly Regex usdCnyExtractRegex = new Regex(@"""CNY""\s*:\s*([0-9]+(?:\.[0-9]+)?)", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex fiveSimPhysicalOpRegex = new Regex(@"(?i)\b(ee|o2|three|vodafone|lycamobile|att|tmobile|verizon|physical|sim|orange|telekom|telenor)\b", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));

 static readonly Regex smsPoolShortRegex = new Regex(@"""short_name""\s*:\s*""([A-Z]{2})""", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex smsPoolServiceRegex = new Regex(@"""service_name""\s*:\s*""((?:[^""\\]|\\.)*)""", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex smsPoolPriceRegex = new Regex(@"""price""\s*:\s*""?([0-9]+(?:\.[0-9]+)?)""?", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex smsPoolPoolRegex = new Regex(@"""pool""\s*:\s*(\d+)", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));

 static readonly Regex smsDirtyRejectRegex = new Regex(
  @"(?i)(?:未接[码马玛🐎🐴]|不带接[码马玛🐎🐴]|不含接[码马玛🐎🐴]|需自备接[码马]|自行接[码马]|已接[码马玛🐎🐴]|送接[码马玛🐎🐴]|包接[码马玛🐎🐴]|成品号|成品账号|成品帐号|独享号|独享账号|免费白号|普号|撞试用|大残号|人机号.*申诉|官方代充|官方直充|官网直充|team\s*车位|家庭组|账密\s*[+&\-/]?\s*2fa)",
  RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex smsEmailOnlyRejectRegex = new Regex(
  @"(?i)(?:接[码马]邮箱|邮箱接[码马]|单邮箱|全能邮箱接[码马]|短效[^\s]*邮箱|(?:icloud|gmail|outlook|hotmail|微软|谷歌|苹果)\s*邮箱)",
  RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex smsPhoneExplicitRegex = new Regex(
  @"(?i)(?:手机|短信|实卡|实体卡|\+1\b|\+86\b|\+44\b|\+852\b|\bsms\b|美\+1|美区)",
  RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex smsGenuineSignalRegex = new Regex(
  @"(?i)(?:接[码马玛🐎🐴]|接ma|验证码|代接|短信验证|手机验证|实卡绑定|实卡接|短信接|\bsms\b|phone\s*verif)",
  RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex smsPhysicalCardRegex = new Regex(
  @"(?i)(?:实卡|实体卡|at&t|t-?mobile|verizon|giffgaff|非\s*voip|真机|三网|原生\s*sim)",
  RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex smsLongDurationRegex = new Regex(
  @"(?i)(?:15\s*[-~到至]\s*30\s*天|20\s*[-~到至]\s*30\s*天|16\s*[-~到至]\s*22\s*天|23\s*[-~到至]\s*26\s*天|27\s*[-~到至]\s*30\s*天|18\s*[-~到至]\s*30\s*天|16\s*[-~到至]\s*30\s*天|5\s*[-~到至]\s*14\s*天|长效|复接|有效期|月租|租号|长期|(?:15|30|60|90)\s*天)",
  RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex smsTgTokenRegex = new Regex(@"(?<![a-z])tg(?![a-z])", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex smsQqTokenRegex = new Regex(@"(?<![a-z])qq(?![a-z])", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));

 static readonly Regex smsCnMainlandRegex = new Regex(@"(?i)(?:\+86\b|中国大陆|大陆实卡|国内实卡|国内号|国内手机|中国手机|三网实卡|椰子|豪猪|德芙|火云|米粒)", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex smsHkRegex = new Regex(@"(?i)(?:\+852\b|香港|港卡|\bhk\b|hong\s*kong)", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex smsTwRegex = new Regex(@"(?i)(?:\+886\b|台湾|台灣|\btw\b|taiwan)", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex smsMoRegex = new Regex(@"(?i)(?:\+853\b|澳门|澳門|\bmo\b|macau|macao)", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex smsUsRegex = new Regex(@"(?i)(?:美\s*\+1|美国|美区|美卡|at&t|t-?mobile|verizon|\busa?\b|\+1\b)", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex smsCaRegex = new Regex(@"(?i)(?:加拿大|canada)", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex smsGbRegex = new Regex(@"(?i)(?:\+44\b|英国|英区|英卡|giffgaff|\buk\b|\bgb\b|england)", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex smsIdRegex = new Regex(@"(?i)(?:\+62\b|印尼|印度尼西亚|indonesia)", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex smsVnRegex = new Regex(@"(?i)(?:\+84\b|越南|vietnam)", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex smsPhRegex = new Regex(@"(?i)(?:\+63\b|菲律宾|philippines)", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex smsMyRegex = new Regex(@"(?i)(?:\+60\b|马来西亚|大马|malaysia)", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex smsJpRegex = new Regex(@"(?i)(?:\+81\b|日本|日区|japan)", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex smsDeRegex = new Regex(@"(?i)(?:\+49\b|德国|德区|germany)", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex smsNlRegex = new Regex(@"(?i)(?:\+31\b|荷兰|netherlands)", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex smsBrRegex = new Regex(@"(?i)(?:\+55\b|巴西|brazil)", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));

 static readonly Regex cnAiSmsRejectRegex = new Regex(
  @"(?i)(?<!已|未|没|免|送|带|包|需|不带|不含)(?:接[码马玛🐎🐴]|接ma|短信验证|手机验证|代接|验证码)",
  RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex cnAiAccountAnchorRegex = new Regex(
  @"(?i)(?:会员|月卡|年卡|季卡|周卡|单日|日卡|套餐|订阅|积分|成品号|成品账号|独享|代充|直充|\btoken\b|额度|\bapi\b|coding\s*plan|中转|兑换码)",
  RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex cnAiOverseasExcludeRegex = new Regex(
  @"(?i)(?:chatgpt|\bgpt\b|gpt-?[345o]|g\s*plus|g皮t|openai|codex|claude|anthropic|gemini|cursor|grok|kiro|midjourney|perplexity|windsurf|copilot|team\s*车位|business\s*席位)",
  RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex cnAiPureOverseasSellRegex = new Regex(
  @"(?i)(?:chatgpt\s*(?:plus|pro|team|business|go)|gpt\s*(?:plus|pro|team|go)|g\s*plus|g皮t|claude\s*(?:code\s*)?(?:pro|max|team)\s*(?:5x|20x|成品|独享|月卡|年卡|季卡|周卡|代充|直充|账号|帐号|订阅|会员)|gemini\s*(?:pro|ultra|plus)\s*(?:5x|20x|成品|独享|月卡|年卡|季卡|周卡|代充|直充|账号|帐号|家庭组|订阅|会员)|cursor\s*(?:pro|ultra|business)\s*(?:成品|独享|月卡|年卡|代充|直充|账号|帐号|订阅|会员)|super\s*grok|grok\s*(?:super|heavy)|team\s*车位|business\s*席位)",
  RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex cnAiCompatMentionStripRegex = new Regex(
  @"(?i)(?:适配|支持|兼容|可用于|接入|内置|调用|平替)\s*(?:claude\s*code|claude|openai|gpt|cursor|roo|cline|windsurf|copilot|codex)(?:\s*[/、,+&]\s*(?:claude\s*code|claude|openai|gpt|cursor|roo|cline|windsurf|copilot|codex|兼容接口|接口|协议))*|openai\s*兼容(?:接口|协议|api)?",
  RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex cnAiFastTitleScanRegex = new Regex(
  @"(?i)(?:work\s*buddy|code\s*buddy|商汤|小浣熊|(?<![a-z])raccoon(?![a-z])|sensetime|(?<![a-z])zcode(?![a-z])|(?<![a-z0-9])z\.ai(?![a-z0-9])|(?<![a-z])qoder(?![a-z])|wps\s*(?:ai|灵犀|大会员|超级会员|pro会员|会员|年卡|月卡|稻壳)|金山(?:灵犀|办公|文档|wps)|codearts|华为云|盘古|书生|端砚|浦语|internlm|(?<![a-z])marvis(?![a-z])|马维斯|腾讯云\s*ai\s*代码|腾讯代码助手|autoclaw|autoglm|openclaw|(?<![a-z])loomy(?![a-z])|iflycode|(?<![a-z])opencode(?![a-z])|deepseek|深度求索|智谱|清言|zhipu|bigmodel|\bglm\b|glm-?[345]|kimi|moonshot|月之暗面|千问|通义|百炼|灵码|\bqwen\b|豆包|doubao|火山方舟|火山引擎|可灵|\bkling\b|即梦|jimeng|dreamina|海螺|hailuo|minimax|硅基流动|硅基\s*(?:api|额度|余额|代金券|充值|算力)|siliconflow|\btrae\b|文心|百度文库|ernie|秘塔|metaso|写作猫|讯飞星火|讯飞听见|(?<![a-z])xinghuo(?![a-z])|腾讯元宝)",
  RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex marketHeaderSiteRegex = new Regex(@"""site""\s*:\s*""((?:[^""\\]|\\.)*)""", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex marketHeaderUrlRegex = new Regex(@"""url""\s*:\s*""((?:[^""\\]|\\.)*)""", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
 static readonly Regex marketHeaderErrNullRegex = new Regex(@"""error""\s*:\s*null\b", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));

 static readonly CnAiSpec[] CnAiCatalog = BuildCnAiCatalog();
 static readonly CnAiSpec[] CnAiCatalogByMatchPriority = CnAiCatalog.OrderByDescending(s => s.MatchPriority).ToArray();

 static CnAiSpec[] BuildCnAiCatalog() {
  return new[] {
   new CnAiSpec {
    Id = "workbuddy",
    Name = "WorkBuddy（腾讯云 AI 编程与办公工作台）",
    Vendor = "腾讯云 Tencent",
    Category = "coding",
    IsPool = true,
    ModelCount = 11,
    BanRisk = "high",
    LoginMethod = "+86 手机 / 国际版 GitHub·Google 免手机",
    AccountTip = "国际版优先用 ¥0.80~0.87 GitHub 新号 OAuth 零成本开号；高频反代有封号风险，务必小号/接码号隔离",
    SmsZone = "global",
    OfficialUrl = "https://www.workbuddy.ai/",
    FreeTier = "国际版支持 Google / GitHub OAuth 免 +86 手机号零成本开号（内置 Claude / GPT 等 11 模型体验配额）；国内版 (workbuddy.cn) 走腾讯云 / +86 登录",
    OfficialMonthly = 0m,
    OfficialPlanLabel = "国际版 OAuth 免费开号 · 国内版 ¥0 起 · 成品 JSON 号 ¥3~9.9",
    RelayKey = "",
    Tags = new[] { "多模型号池", "11模型", "免+86开号", "有封号风险" },
    Tiers = new[] {
     new CnAiTier { plan = "WorkBuddy 国际版 (workbuddy.ai)", monthly = "$0 / 月", yearly = "OAuth 零成本", quota = "Google / GitHub 免 +86 直登，内置 Claude / GPT 等 11 模型体验配额" },
     new CnAiTier { plan = "WorkBuddy 国内版 (workbuddy.cn)", monthly = "¥0 / 月", yearly = "腾讯云 / +86", quota = "腾讯云账号或 +86 手机号登录，提供国产与主流编程工作台额度" },
     new CnAiTier { plan = "卡网开号底料 / 成品 JSON 号", monthly = "¥0.80 ~ ¥9.9/个", yearly = "按需小号轮换", quota = "GitHub 新号底料约 ¥0.80~0.87 开国际版，国内成品 JSON 号行情 ¥3~4（闲鱼约 ¥9.9）；高频反代有封号风险" }
    },
    TitleGuard = new Regex(@"(?i)work\s*buddy|code\s*buddy", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500)),
    AllowOverseasModelMention = true,
    MatchPriority = 10
   },
   new CnAiSpec {
    Id = "raccoon",
    Name = "商汤小浣熊 (SenseTime Raccoon)",
    Vendor = "商汤科技 SenseTime",
    Category = "coding",
    IsPool = true,
    ModelCount = 13,
    BanRisk = "low",
    LoginMethod = "+86 / +852 香港号破局 / +853 / +81",
    AccountTip = "登录框原生支持 +86/+852/+853/+81 四个区号，国内 +86 虚商/实卡收不到短信时直接切 +852 香港号秒收开号",
    SmsZone = "hk",
    OfficialUrl = "https://www.xiaohuanxiong.com/",
    FreeTier = "个人免费版 ¥0 每日送 300 积分（0 点重置，新号注册/多端登录另送数千积分），代码端 raccoon.sensetime.com 通用",
    OfficialMonthly = 29.9m,
    OfficialPlanLabel = "免费每日 300 积分 · 个人升级版 ¥29.9/月 · 加油包 ¥9.9 起",
    RelayKey = "",
    Tags = new[] { "多模型号池", "13模型", "香港+852破局", "每日300积分" },
    Tiers = new[] {
     new CnAiTier { plan = "个人免费版", monthly = "¥0 / 月", yearly = "每日 0 点重置", quota = "每日送 300 积分，新号注册/多端登录另送数千积分，支持 13 模型代码与办公工作台" },
     new CnAiTier { plan = "个人升级版", monthly = "¥29.9/月", yearly = "高性价比主力", quota = "每日 500 积分 + 每月 10,000 积分，代码小浣熊 (raccoon.sensetime.com) 与办公端共享" },
     new CnAiTier { plan = "积分加油包", monthly = "¥9.9 ~ ¥19.9", yearly = "按需叠加", quota = "¥9.9 / 1500 积分、¥19.9 / 3500 积分，高峰任务灵活补充" }
    },
    TitleGuard = new Regex(@"(?i)商汤|小浣熊|(?<![a-z])raccoon(?![a-z])|sensetime", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500)),
    AllowOverseasModelMention = true,
    MatchPriority = 10
   },
   new CnAiSpec {
    Id = "zcode",
    Name = "ZCode (智谱 Z.ai 智能体开发环境)",
    Vendor = "智谱 AI Z.ai",
    Category = "coding",
    IsPool = true,
    ModelCount = 1,
    BanRisk = "high",
    LoginMethod = "Z.ai 谷歌邮箱 / 智谱开放平台账号",
    AccountTip = "卡网有 ¥0.40 起 Z.ai 谷歌邮箱 API 48h 体验底料；高频反代调用有封号风险，建议小号隔离",
    SmsZone = "global",
    OfficialUrl = "https://z.ai/",
    FreeTier = "依托 Z.ai / 智谱开放平台账号免费体验 GLM-5 编程环境，支持挂载 GLM Coding Plan",
    OfficialMonthly = 20m,
    OfficialPlanLabel = "Z.ai 免费体验 · GLM Coding Lite ¥20~40/月 · 底料 ¥0.40 起",
    RelayKey = "glm.md",
    Tags = new[] { "多模型号池", "GLM-5编程", "Z.ai底料", "有封号风险" },
    Tiers = new[] {
     new CnAiTier { plan = "ZCode / Z.ai 免费体验", monthly = "¥0 / 月", yearly = "邮箱 / 智谱账号", quota = "依托 Z.ai 或智谱开放平台登录体验 GLM-5 智能体编程工作台" },
     new CnAiTier { plan = "GLM Coding Plan Lite", monthly = "¥20~40/月", yearly = "按季/年更低", quota = "官方编程包月配额，兼顾长上下文代码生成与 Agent 执行" },
     new CnAiTier { plan = "卡网 Z.ai 开号底料 / API", monthly = "¥0.40 起", yearly = "48h 短效测试", quota = "卡网在售 Z.ai 谷歌邮箱 API 48小时体验底料；反代高频调用存在封号风险" }
    },
    TitleGuard = new Regex(@"(?i)(?<![a-z])zcode(?![a-z])|(?<![a-z0-9])z\.ai(?![a-z0-9])", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500)),
    AllowOverseasModelMention = true,
    MatchPriority = 10
   },
   new CnAiSpec {
    Id = "qoder",
    Name = "Qoder CN (阿里 Agentic AI 编程 IDE)",
    Vendor = "阿里云 Alibaba Cloud",
    Category = "coding",
    IsPool = true,
    ModelCount = 9,
    BanRisk = "high",
    LoginMethod = "阿里云 / +86 手机号注册",
    AccountTip = "通义灵码升级演进版，+86 阿里云账号领基础体验额度；高频反代有封号风险，避免主阿里云号直连",
    SmsZone = "cn",
    OfficialUrl = "https://qoder.cn/",
    FreeTier = "由通义灵码升级演进的新一代 Agentic AI IDE，个人基础版免费赠送体验额度（内置 9 个模型）",
    OfficialMonthly = 0m,
    OfficialPlanLabel = "个人基础版免费体验 · 企业版按席位订阅",
    RelayKey = "qwen.md",
    Tags = new[] { "多模型号池", "9模型", "通义灵码升级", "有封号风险" },
    Tiers = new[] {
     new CnAiTier { plan = "Qoder CN 个人基础版", monthly = "¥0 / 月", yearly = "注册送体验额度", quota = "阿里云/+86 手机号注册，内置 9 模型支持工程级 Agent 编程与代码重构" },
     new CnAiTier { plan = "企业席位版", monthly = "按席位订阅", yearly = "团队统一管理", quota = "企业代码库安全隔离、团队统一席位与高并发调用 SLA" }
    },
    TitleGuard = new Regex(@"(?i)(?<![a-z])qoder(?![a-z])|通义灵码", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500)),
    AllowOverseasModelMention = true,
    MatchPriority = 10
   },
   new CnAiSpec {
    Id = "codearts",
    Name = "华为云 CodeArts Snap",
    Vendor = "华为云 Huawei Cloud",
    Category = "coding",
    IsPool = true,
    ModelCount = 9,
    BanRisk = "low",
    LoginMethod = "华为云 +86 手机号账号",
    AccountTip = "个人开发者注册华为云 +86 账号即可零成本开通盘古研发 9 模型免费编程额度，风控低较稳定",
    SmsZone = "cn",
    OfficialUrl = "https://www.huaweicloud.com/product/codeartside.html",
    FreeTier = "个人开发者注册华为云 +86 账号享盘古研发编程助手免费编程额度（内置 9 个模型）",
    OfficialMonthly = 0m,
    OfficialPlanLabel = "个人开发者免费额度 · 企业版按席位/资源包计费",
    RelayKey = "",
    Tags = new[] { "多模型号池", "9模型", "盘古研发", "免费编程额度" },
    Tiers = new[] {
     new CnAiTier { plan = "个人开发者免费版", monthly = "¥0 / 月", yearly = "注册即享免费额度", quota = "华为云 +86 账号直开，盘古代码补全、注释生成、单测与 9 模型辅助研发" },
     new CnAiTier { plan = "企业版 / 资源包", monthly = "按席位/资源包", yearly = "企业合规部署", quota = "面向研发团队的私有代码库接入、安全审计与高并发资源包" }
    },
    TitleGuard = new Regex(@"(?i)codearts|华为云.*(?:ai|代码|盘古)|盘古.*大模型", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500)),
    AllowOverseasModelMention = true,
    MatchPriority = 10
   },
   new CnAiSpec {
    Id = "doubao",
    Name = "豆包工作 / 火山方舟 Coding Plan",
    Vendor = "字节跳动 ByteDance",
    Category = "chat",
    IsPool = true,
    ModelCount = 8,
    BanRisk = "low",
    LoginMethod = "+86 手机号 / 抖音扫码",
    AccountTip = "豆包日常对话免费，火山方舟 Coding Plan 支持按量付费与包月（约 ¥40/月）覆盖 8 模型，非常稳",
    SmsZone = "cn",
    OfficialUrl = "https://www.doubao.com/",
    FreeTier = "豆包网页/App 语音通话、生图与写作全面免费，火山方舟提供 8 模型工作台免费体验额度",
    OfficialMonthly = 40m,
    OfficialPlanLabel = "豆包免费 · 火山方舟 Coding Plan 按量/包月约 ¥40/月起",
    RelayKey = "",
    Tags = new[] { "多模型号池", "8模型", "火山方舟", "Coding Plan" },
    Tiers = new[] {
     new CnAiTier { plan = "豆包免费版", monthly = "¥0 / 月", yearly = "长期免费", quota = "日常问答、实时语音对话、文档总结与基础绘画免费" },
     new CnAiTier { plan = "火山方舟 Coding Plan", monthly = "约 ¥40/月起", yearly = "按量/包月可选", quota = "字节豆包/DeepSeek 等 8 模型编程加速包月，适配主流 AI IDE 接入" },
     new CnAiTier { plan = "火山方舟 API 按量", monthly = "按量计费", yearly = "资源包优惠", quota = "豆包大模型高并发企业级推理节点与上下文缓存" }
    },
    TitleGuard = new Regex(@"(?i)豆包|(?<![a-z])doubao(?![a-z])|火山方舟|火山引擎\s*(?:ai|大模型|方舟|coding)", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500)),
    AllowOverseasModelMention = true,
    MatchPriority = 5
   },
   new CnAiSpec {
    Id = "wps",
    Name = "WPS 灵犀 / WPS AI 大会员",
    Vendor = "金山办公 Kingsoft",
    Category = "chat",
    IsPool = true,
    ModelCount = 7,
    BanRisk = "low",
    LoginMethod = "+86 手机号 / 微信扫码",
    AccountTip = "区分两套体系：轻度用 WPS 灵犀独立版每月免费 800 灵点，重度办公买卡网 WPS AI 大会员年卡更省",
    SmsZone = "cn",
    OfficialUrl = "https://ai.wps.cn/",
    FreeTier = "WPS 灵犀独立版体验版每月免费送 800 灵点（可用 Pro/Max 等 7 模型）；基础文档编辑免费",
    OfficialMonthly = 25m,
    OfficialPlanLabel = "灵犀免费 800 灵点/月 · 灵犀标准 ¥48/月 · AI 大会员 ¥25~35/月",
    RelayKey = "",
    Tags = new[] { "多模型号池", "7模型", "800免费灵点", "年卡激活码" },
    Tiers = new[] {
     new CnAiTier { plan = "WPS 灵犀体验版（独立灵点）", monthly = "¥0 / 月", yearly = "每月 800 免费灵点", quota = "WPS 灵犀独立工作台，每月免费 800 灵点可调用 Pro/Max 等 7 个模型" },
     new CnAiTier { plan = "WPS 灵犀标准 / 进阶版", monthly = "¥48 / ¥128 月", yearly = "加量包 ¥25/2000灵点", quota = "标准版 5000 灵点/月、进阶版 14000 灵点/月，独立灵点 AI 办公与模型配额" },
     new CnAiTier { plan = "WPS AI 大会员 / 超级会员 Pro", monthly = "¥25 ~ ¥35/月", yearly = "卡网年卡激活码更低", quota = "AI 写文档、一键生成 PPT、PDF 深度阅读、表格公式与 1TB 云空间" }
    },
    TitleGuard = new Regex(@"(?i)wps\s*(?:ai|灵犀|大会员|超级会员|pro会员|会员|年卡|月卡|稻壳)|金山(?:灵犀|办公|文档|wps)", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500)),
    AllowOverseasModelMention = true,
    MatchPriority = 10
   },
   new CnAiSpec {
    Id = "trae",
    Name = "Trae CN / Trae AI IDE",
    Vendor = "字节跳动 ByteDance",
    Category = "coding",
    IsPool = true,
    ModelCount = 7,
    BanRisk = "low",
    LoginMethod = "国内版 +86 手机 / 国际版 GitHub·Google",
    AccountTip = "Trae CN 国内版完全免费内置 7 个国产旗舰模型零门槛；国际版 Pro 首月 $3 体验最划算",
    SmsZone = "cn",
    OfficialUrl = "https://www.trae.cn/",
    FreeTier = "Trae CN 国内版免费内置豆包 / DeepSeek 等 7 模型；国际版提供基础免费额度",
    OfficialMonthly = 72m,
    OfficialPlanLabel = "Trae CN 国内版免费(7模型) · 国际版 Pro $10/月(首月 $3)",
    RelayKey = "",
    Tags = new[] { "多模型号池", "7模型", "国内版免费", "国际版Pro" },
    Tiers = new[] {
     new CnAiTier { plan = "Trae CN 国内版", monthly = "¥0 / 月", yearly = "免费使用", quota = "原生中文体验，集成豆包 / DeepSeek-R1 / V3 等 7 模型与 Builder 模式" },
     new CnAiTier { plan = "Trae 国际版 Free", monthly = "$0 / 月", yearly = "基础配额", quota = "限量快速请求与不限次慢速补全，支持自定义 API Key" },
     new CnAiTier { plan = "Trae 国际版 Pro", monthly = "$10/月 (约¥72)", yearly = "首月 $3 优惠", quota = "每月 600 次快速请求 + 高级旗舰模型访问与优先队列" }
    },
    TitleGuard = new Regex(@"(?i)(?<![a-z])trae(?![a-z])", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500)),
    AllowOverseasModelMention = true,
    MatchPriority = 10
   },
   new CnAiSpec {
    Id = "marvis",
    Name = "腾讯 Marvis (马维斯) / 腾讯云 AI 代码助手",
    Vendor = "腾讯云 Tencent",
    Category = "coding",
    IsPool = true,
    ModelCount = 5,
    BanRisk = "low",
    LoginMethod = "QQ / 微信直登",
    AccountTip = "无需额外接码或绑卡，QQ/微信直登即享每日数百万级基础免费 Token，内置混元与满血 DeepSeek",
    SmsZone = "",
    OfficialUrl = "https://copilot.tencent.com/",
    FreeTier = "QQ / 微信直登，内置混元与满血 DeepSeek（5 模型），每日提供数百万级基础免费 Token 额度，无需复杂绑卡",
    OfficialMonthly = 0m,
    OfficialPlanLabel = "QQ/微信直登每日数百万级免费 Token · 企业按席位",
    RelayKey = "",
    Tags = new[] { "多模型号池", "5模型", "QQ微信直登", "满血DeepSeek" },
    Tiers = new[] {
     new CnAiTier { plan = "个人免费版", monthly = "¥0 / 月", yearly = "QQ / 微信直登", quota = "无需绑卡，内置 5 模型（腾讯混元 + 满血 DeepSeek），每日数百万级基础免费 Token" },
     new CnAiTier { plan = "企业专业版", monthly = "按席位订阅", yearly = "团队代码库", quota = "支持企业私有仓库检索、团队编码规范与更高并发 SLA" }
    },
    TitleGuard = new Regex(@"(?i)(?<![a-z])marvis(?![a-z])|马维斯|腾讯云\s*ai\s*代码|腾讯代码助手", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500)),
    AllowOverseasModelMention = true,
    MatchPriority = 10
   },
   new CnAiSpec {
    Id = "internlm",
    Name = "书生·端砚 / 书生·浦语 (InternLM)",
    Vendor = "上海人工智能实验室 Shanghai AI Lab",
    Category = "coding",
    IsPool = true,
    ModelCount = 4,
    BanRisk = "low",
    LoginMethod = "+86 手机号直登",
    AccountTip = "上海 AI 实验室官方免费开放 4 模型端砚工作台与浦语 API 免费 Token，+86 手机直登零成本",
    SmsZone = "cn",
    OfficialUrl = "https://intern-ai.org.cn/",
    FreeTier = "官方免费开放对话、科研端砚工作台（4 模型）与浦语 API 免费 Token 配额，+86 手机号直登零成本",
    OfficialMonthly = 0m,
    OfficialPlanLabel = "官方全面免费 · 浦语 API 赠送免费 Token 配额",
    RelayKey = "",
    Tags = new[] { "多模型号池", "4模型", "科研工作台", "免费API" },
    Tiers = new[] {
     new CnAiTier { plan = "书生·端砚工作台", monthly = "¥0 / 月", yearly = "官方免费开放", quota = "+86 手机号直登，内置 4 个书生系列模型用于科研、推理与代码开发" },
     new CnAiTier { plan = "书生·浦语 API 免费配额", monthly = "¥0 / 月", yearly = "免费 Token", quota = "提供 OpenAI 兼容接口免费 Token 配额，适合个人工具与实验调用" }
    },
    TitleGuard = new Regex(@"(?i)书生|端砚|浦语|internlm", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500)),
    AllowOverseasModelMention = true,
    MatchPriority = 10
   },
   new CnAiSpec {
    Id = "spark",
    Name = "Loomy (讯飞) / 讯飞星火 iFlyCode",
    Vendor = "科大讯飞 iFLYTEK",
    Category = "coding",
    IsPool = true,
    ModelCount = 3,
    BanRisk = "low",
    LoginMethod = "+86 手机号注册",
    AccountTip = "+86 手机号注册即享 Loomy 3 模型免费套餐配额与星火免费对话；重度 IDE 补全再订 ¥39/月 iFlyCode",
    SmsZone = "cn",
    OfficialUrl = "https://xinghuo.xfyun.cn/",
    FreeTier = "+86 手机号注册享 Loomy 3 模型免费套餐配额与讯飞星火网页/App 对话免费",
    OfficialMonthly = 39m,
    OfficialPlanLabel = "Loomy(3模型)/星火免费 · iFlyCode 个人专业版 ¥39/月起",
    RelayKey = "",
    Tags = new[] { "多模型号池", "3模型", "iFlyCode", "语音办公" },
    Tiers = new[] {
     new CnAiTier { plan = "Loomy 3 模型 / 星火免费版", monthly = "¥0 / 月", yearly = "+86 免费注册", quota = "Loomy 3 模型免费编程/办公套餐配额 + 讯飞星火日常对话免费" },
     new CnAiTier { plan = "iFlyCode 个人专业版", monthly = "¥39/月起", yearly = "按年更优惠", quota = "VS Code / JetBrains 代码生成、单元测试与项目级工程问答" },
     new CnAiTier { plan = "讯飞听见 / 语音办公包", monthly = "¥39 ~ ¥68/月", yearly = "时长包可选", quota = "高精度会议录音实时转写、多语种同传与会议纪要自动提炼" }
    },
    TitleGuard = new Regex(@"(?i)(?<![a-z])loomy(?![a-z])|iflycode|讯飞星火|讯飞听见|(?<![a-z])xinghuo(?![a-z])", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500)),
    AllowOverseasModelMention = true,
    MatchPriority = 10
   },
   new CnAiSpec {
    Id = "hailuo",
    Name = "MiniMax Code / 海螺 AI",
    Vendor = "稀宇科技 MiniMax",
    Category = "video",
    IsPool = true,
    ModelCount = 2,
    BanRisk = "low",
    LoginMethod = "+86 手机号 / 微信扫码",
    AccountTip = "MiniMax Coding Starter 官方 ¥29/月覆盖 2 模型，卡网 M3/M3.1 中转低至 ¥10.90 起性价比极高",
    SmsZone = "cn",
    OfficialUrl = "https://hailuoai.com/",
    FreeTier = "海螺每日赠送免费视频体验积分，文本与语音对话免费；MiniMax 编程模型支持低价月卡与中转",
    OfficialMonthly = 29m,
    OfficialPlanLabel = "Coding Starter ¥29/月 · 海螺视频 ¥68/月 · 卡网 ¥10.90 起",
    RelayKey = "",
    Tags = new[] { "多模型号池", "2模型", "MiniMax Code", "视频生成" },
    Tiers = new[] {
     new CnAiTier { plan = "MiniMax Coding Plan Starter", monthly = "¥29/月", yearly = "卡网中转 ¥10.90 起", quota = "2 模型编程月卡，适配 Claude Code / Roo / Cline 与高性价比 API 额度" },
     new CnAiTier { plan = "海螺视频标准会员", monthly = "¥68/月", yearly = "年付优惠", quota = "每月 1000 贝壳积分、去水印与快速队列渲染" },
     new CnAiTier { plan = "海螺高阶 / 无限会员", monthly = "¥198 ~ ¥688/月", yearly = "重度视频产出", quota = "大额积分或不限次放松模式生成，支持主体参考与运镜控制" }
    },
    TitleGuard = new Regex(@"(?i)海螺\s*ai|海螺视频|(?<![a-z])hailuo(?![a-z])|(?<![a-z])minimax(?![a-z])", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500)),
    AllowOverseasModelMention = true,
    MatchPriority = 5
   },
   new CnAiSpec {
    Id = "autoclaw",
    Name = "AutoClaw 国内 (Zhipu)",
    Vendor = "智谱 AI Zhipu",
    Category = "coding",
    IsPool = true,
    ModelCount = 2,
    BanRisk = "low",
    LoginMethod = "+86 手机号注册",
    AccountTip = "客户端免费下载体验 2 模型本地智能体，重度执行直接挂载智谱 GLM Coding Plan 或 glm.md 中转底价",
    SmsZone = "cn",
    OfficialUrl = "https://autoglm.zhipuai.cn/",
    FreeTier = "客户端免费下载，+86 手机号注册体验本地 AI 智能体员工（2 模型），支持挂载智谱 GLM Coding Plan / API Token 包",
    OfficialMonthly = 0m,
    OfficialPlanLabel = "客户端免费体验 · 共享 GLM Coding Plan / 中转底价",
    RelayKey = "glm.md",
    Tags = new[] { "多模型号池", "2模型", "本地智能体", "共享GLM底价" },
    Tiers = new[] {
     new CnAiTier { plan = "AutoClaw / AutoGLM 客户端体验", monthly = "¥0 / 月", yearly = "免费下载", quota = "+86 手机号注册体验 2 模型本地 AI 智能体员工与桌面自动化任务" },
     new CnAiTier { plan = "挂载 GLM Coding Plan / API", monthly = "¥20~40/月起", yearly = "共享 glm.md 底价", quota = "绑定智谱 GLM 编程包月或 API Token 包实现高性价比长任务执行" }
    },
    TitleGuard = new Regex(@"(?i)autoclaw|autoglm|openclaw", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500)),
    AllowOverseasModelMention = false,
    MatchPriority = 10
   },
   new CnAiSpec {
    Id = "opencode",
    Name = "OpenCode Zen Free / OpenCode Go",
    Vendor = "Anomaly / OpenCode",
    Category = "coding",
    IsPool = true,
    ModelCount = 1,
    BanRisk = "low",
    LoginMethod = "邮箱 / GitHub 直登（免 +86）",
    AccountTip = "支持邮箱/GitHub 免 +86 零门槛登录即用 Zen Free 免费模型层；主力终端编程订 Go $10/月(约¥72)",
    SmsZone = "",
    OfficialUrl = "https://opencode.ai/",
    FreeTier = "Zen Free 免费模型层 $0/月 登录即用，支持邮箱 / GitHub 免 +86 零门槛注册",
    OfficialMonthly = 72m,
    OfficialPlanLabel = "Zen Free $0/月 · OpenCode Go $10/月(约¥72) · Go Plus $40/月",
    RelayKey = "",
    Tags = new[] { "多模型号池", "Zen Free免费", "免+86注册", "终端编程" },
    Tiers = new[] {
     new CnAiTier { plan = "OpenCode Zen Free", monthly = "$0 / 月", yearly = "邮箱 / GitHub 直登", quota = "免费编程模型控制台，免 +86 手机注册即开即用" },
     new CnAiTier { plan = "OpenCode Go", monthly = "$10/月 (约¥72)", yearly = "个人主力编程", quota = "高频终端 Agent 编程订阅配额，适合日常开发主力" },
     new CnAiTier { plan = "OpenCode Go Plus", monthly = "$40/月", yearly = "重度开发档", quota = "大额并发与长会话多文件重构编程配额" }
    },
    TitleGuard = new Regex(@"(?i)(?<![a-z])opencode(?![a-z])", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500)),
    AllowOverseasModelMention = true,
    MatchPriority = 10
   },
   new CnAiSpec {
    Id = "glm",
    Name = "智谱清言 / GLM Coding Plan",
    Vendor = "智谱 AI Zhipu",
    Category = "coding",
    IsPool = true,
    ModelCount = 3,
    BanRisk = "low",
    LoginMethod = "+86 手机号 / 智谱开放平台",
    AccountTip = "GLM Coding Lite ¥20~40/月原生适配 Claude Code / Roo / Cline，官方包月与卡网亿级 Token 包双低价",
    SmsZone = "cn",
    OfficialUrl = "https://bigmodel.cn/",
    FreeTier = "智谱清言网页/App 日常对话免费，BigModel 注册送开源模型免费额度",
    OfficialMonthly = 40m,
    OfficialPlanLabel = "Lite ¥20~40/月 · Pro ¥134~149/月 · Max ¥422/月",
    RelayKey = "glm.md",
    Tags = new[] { "多模型号池", "Coding Plan", "Claude Code适配", "Token包" },
    Tiers = new[] {
     new CnAiTier { plan = "GLM Coding Lite", monthly = "¥20~40/月", yearly = "按季/年更低", quota = "轻度 AI 编程包月，兼容 Claude Code / Roo / Cline 等工具" },
     new CnAiTier { plan = "GLM Coding Pro", monthly = "¥134~149/月", yearly = "高频开发主力", quota = "更高 5 小时滚动请求配额，适配高强度代码补全与 Agent 编程" },
     new CnAiTier { plan = "GLM Coding Max", monthly = "¥422/月", yearly = "重度工程团队", quota = "旗舰高并发与超高额度包，兼顾长上下文与多文件重构" }
    },
    TitleGuard = new Regex(@"(?i)(?<![a-z])glm(?:-?[345](?:\.\d)?)?(?![a-z])|智谱|清言|(?<![a-z])zhipu(?![a-z])|bigmodel", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500)),
    AllowOverseasModelMention = true,
    MatchPriority = 5
   },
   new CnAiSpec {
    Id = "deepseek",
    Name = "DeepSeek 深度求索",
    Vendor = "深度求索 DeepSeek",
    Category = "coding",
    IsPool = false,
    ModelCount = 0,
    BanRisk = "low",
    LoginMethod = "+86 手机号 / 邮箱 / 微信",
    AccountTip = "网页与 App 免费用满血 V3/R1，API 优先选夜间错峰或卡网 $30 兑换码 / 中转站进一步压低成本",
    SmsZone = "cn",
    OfficialUrl = "https://chat.deepseek.com/",
    FreeTier = "网页/App 深度思考 R1 与 V3 全免费使用，无固定月卡订阅门槛",
    OfficialMonthly = 0m,
    OfficialPlanLabel = "网页/App 免费 · 官方 API 按量低价计费",
    RelayKey = "deepseek.md",
    Tags = new[] { "开源推理", "按量计费", "代码编程" },
    Tiers = new[] {
     new CnAiTier { plan = "网页 / App 免费版", monthly = "¥0 / 月", yearly = "长期免费", quota = "DeepSeek-V3 / R1 深度思考与联网搜索免费使用" },
     new CnAiTier { plan = "DeepSeek-V3.2 API", monthly = "按量计费", yearly = "缓存命中更低", quota = "百万 Token 输入约 ¥2 / 输出约 ¥3（以官网实时计费为准）" },
     new CnAiTier { plan = "DeepSeek-R1 API", monthly = "按量计费", yearly = "夜间错峰折扣", quota = "复杂推理与代码生成旗舰模型，支持 OpenAI 兼容接口" }
    },
    TitleGuard = new Regex(@"(?i)deepseek|深度求索", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500)),
    AllowOverseasModelMention = true,
    MatchPriority = 0
   },
   new CnAiSpec {
    Id = "kimi",
    Name = "Kimi 智能助手",
    Vendor = "月之暗面 Moonshot",
    Category = "chat",
    IsPool = false,
    ModelCount = 0,
    BanRisk = "low",
    LoginMethod = "+86 手机号 / 微信扫码",
    AccountTip = "常规长文档与搜索用免费版即可，高频编程或长文研究选 Kimi Go 年付折 ¥39/月或看 kimi.md 中转",
    SmsZone = "cn",
    OfficialUrl = "https://kimi.moonshot.cn/",
    FreeTier = "网页/App 长文本对话与联网搜索免费，高峰期受排队与探索版次数限制",
    OfficialMonthly = 49m,
    OfficialPlanLabel = "Go ¥49/月 · Plus ¥99/月 · Pro ¥199/月 · Max ¥699/月",
    RelayKey = "kimi.md",
    Tags = new[] { "长文本", "联网搜索", "打赏会员" },
    Tiers = new[] {
     new CnAiTier { plan = "Kimi Go", monthly = "¥49/月", yearly = "约 ¥468/年 (折¥39/月)", quota = "高峰优先响应 + 扩展长文本解析与探索版额度" },
     new CnAiTier { plan = "Kimi Plus", monthly = "¥99/月", yearly = "进阶科研办公", quota = "更高频深度研究、长文档对比与多模态分析配额" },
     new CnAiTier { plan = "Kimi Pro / Max", monthly = "¥199 ~ ¥699/月", yearly = "重度专业用户", quota = "最高并发优先通道与大额 Agent 深度研究/编程额度" }
    },
    TitleGuard = new Regex(@"(?i)(?<![a-z])kimi(?![a-z])|moonshot|月之暗面", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500)),
    AllowOverseasModelMention = false,
    MatchPriority = 0
   },
   new CnAiSpec {
    Id = "qwen",
    Name = "通义千问 / 阿里云百炼 Coding Plan",
    Vendor = "阿里云 Alibaba Cloud",
    Category = "coding",
    IsPool = false,
    ModelCount = 0,
    BanRisk = "low",
    LoginMethod = "阿里云 / +86 手机号",
    AccountTip = "新阿里云号在百炼可白嫖 Qwen 千万级体验 Token；CLI 编程优先选百炼 Coding Plan ¥39/月起",
    SmsZone = "cn",
    OfficialUrl = "https://tongyi.aliyun.com/",
    FreeTier = "通义千问网页/App 免费，百炼新用户赠送 Qwen 系列千万级体验 Token",
    OfficialMonthly = 39m,
    OfficialPlanLabel = "千问免费 · 百炼 Coding Plan ¥39~79/月起",
    RelayKey = "qwen.md",
    Tags = new[] { "Qwen模型", "百炼Coding", "OpenAI兼容" },
    Tiers = new[] {
     new CnAiTier { plan = "通义千问免费版", monthly = "¥0 / 月", yearly = "日常免费", quota = "Qwen 旗舰对话、音视频听悟转写与文档解读" },
     new CnAiTier { plan = "阿里云百炼 Coding Plan", monthly = "¥39 ~ ¥79/月", yearly = "包月开发套餐", quota = "面向 IDE 与 CLI Agent 的 Qwen-Coder 专属高速包月额度" },
     new CnAiTier { plan = "百炼 API 资源包", monthly = "按量 / 资源包", yearly = "新号送千万Token", quota = "OpenAI 兼容接口调用 Qwen-Max / Qwen-Coder / QwQ 推理模型" }
    },
    TitleGuard = new Regex(@"(?i)通义千问|阿里云百炼|(?<![a-z])qwen(?![a-z])|千问|通义\s*(?:ai|万相|听悟|会员|百炼)|百炼\s*(?:coding|api|token|套餐|模型)", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500)),
    AllowOverseasModelMention = true,
    MatchPriority = 0
   },
   new CnAiSpec {
    Id = "kling",
    Name = "可灵 AI (Kling)",
    Vendor = "快手 Kuaishou",
    Category = "video",
    IsPool = false,
    ModelCount = 0,
    BanRisk = "low",
    LoginMethod = "快手 / +86 手机 / 国际版邮箱",
    AccountTip = "国际版高积分成品号（726/8800 积分）在卡网常低于官网直充价，认准首登质保现号",
    SmsZone = "cn",
    OfficialUrl = "https://klingai.kuaishou.com/",
    FreeTier = "每日登录赠送免费灵感值，支持基础文生图与标准文生视频体验",
    OfficialMonthly = 66m,
    OfficialPlanLabel = "黄金 ¥66/月 · 铂金 ¥266/月 · 钻石 ¥666/月",
    RelayKey = "",
    Tags = new[] { "AI视频", "高画质运镜", "国际版积分号" },
    Tiers = new[] {
     new CnAiTier { plan = "黄金会员 (Standard)", monthly = "¥66/月", yearly = "年付约 8 折", quota = "每月 660 灵感值、去水印、高品质视频生成与优先队列" },
     new CnAiTier { plan = "铂金会员 (Pro)", monthly = "¥266/月", yearly = "年付约 8 折", quota = "每月 3000 灵感值、高清 1080p 尾帧控制与运动笔刷" },
     new CnAiTier { plan = "钻石 / 国际版 Premier", monthly = "¥666/月", yearly = "8000~8800 积分", quota = "最高并发加速、商用无水印与大额长视频创作配额" }
    },
    TitleGuard = new Regex(@"(?i)(?<![a-z])kling(?![a-z])|可灵", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500)),
    AllowOverseasModelMention = false,
    MatchPriority = 0
   },
   new CnAiSpec {
    Id = "jimeng",
    Name = "即梦 AI (Dreamina)",
    Vendor = "字节跳动 剪映",
    Category = "video",
    IsPool = false,
    ModelCount = 0,
    BanRisk = "low",
    LoginMethod = "抖音 / +86 手机号",
    AccountTip = "每日登录可白领免费体验积分出中文海报，重度生图视频优先蹲连续包月或剪映联合优惠",
    SmsZone = "cn",
    OfficialUrl = "https://jimeng.jianying.com/",
    FreeTier = "每日登录送免费体验积分，支持中文海报生图与基础视频片段",
    OfficialMonthly = 69m,
    OfficialPlanLabel = "基础 ¥69/月 · 标准 ¥199/月 · 高级 ¥499/月",
    RelayKey = "",
    Tags = new[] { "AI生图", "中文海报", "剪映联动" },
    Tiers = new[] {
     new CnAiTier { plan = "基础会员", monthly = "¥69/月", yearly = "连续包月/年更低", quota = "每月约 505 积分，支持高速出图与文生/图生视频" },
     new CnAiTier { plan = "标准会员", monthly = "¥199/月", yearly = "创作者主力档", quota = "每月约 1600 积分、智能画布扩展与动作模仿优先通道" },
     new CnAiTier { plan = "高级会员", monthly = "¥499/月", yearly = "工作室高频档", quota = "每月约 4500 积分，商用去水印与多任务并发渲染" }
    },
    TitleGuard = new Regex(@"(?i)即梦|(?<![a-z])jimeng(?![a-z])|(?<![a-z])dreamina(?![a-z])", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500)),
    AllowOverseasModelMention = false,
    MatchPriority = 0
   },
   new CnAiSpec {
    Id = "siliconflow",
    Name = "硅基流动 SiliconFlow",
    Vendor = "硅基流动 SiliconFlow",
    Category = "coding",
    IsPool = false,
    ModelCount = 0,
    BanRisk = "low",
    LoginMethod = "+86 手机号实名认证",
    AccountTip = "实名注册即领 ¥14 体验金，多款 7B~9B 开源模型永久免费，满血 DeepSeek/Qwen 按量不过期",
    SmsZone = "cn",
    OfficialUrl = "https://cloud.siliconflow.cn/",
    FreeTier = "实名注册送 ¥14 体验金，多款 7B~9B 开源模型 API 永久免费调用",
    OfficialMonthly = 0m,
    OfficialPlanLabel = "按量余额充值 · 满血 DeepSeek / Qwen / Flux 算力",
    RelayKey = "",
    Tags = new[] { "满血DeepSeek", "开源算力", "代金券" },
    Tiers = new[] {
     new CnAiTier { plan = "免费开源模型层", monthly = "¥0 / 月", yearly = "限速免费", quota = "Qwen2.5-7B / GLM-4-9B / DeepSeek-R1-Distill 等免费 API" },
     new CnAiTier { plan = "按量余额充值", monthly = "按量计费", yearly = "余额不过期", quota = "满血 DeepSeek-R1/V3、Qwen、FLUX 生图高速推理" },
     new CnAiTier { plan = "Pro 专属加速通道", monthly = "充值达标开通", yearly = "高 RPM/TPM", quota = "更高并发限额与稳定商业 SLA，适合开发与团队共享" }
    },
    TitleGuard = new Regex(@"(?i)硅基流动|siliconflow|硅基\s*(?:api|额度|余额|代金券|充值|算力)", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500)),
    AllowOverseasModelMention = true,
    MatchPriority = 0
   },
   new CnAiSpec {
    Id = "wenxin",
    Name = "文心一言 / 百度文库 AI",
    Vendor = "百度 Baidu",
    Category = "chat",
    IsPool = false,
    ModelCount = 0,
    BanRisk = "low",
    LoginMethod = "百度账号 / +86 手机号",
    AccountTip = "文心基础对话全面免费开放，学术 PPT 与研报需求可等大促买百度文库 AI 联合年卡",
    SmsZone = "cn",
    OfficialUrl = "https://yiyan.baidu.com/",
    FreeTier = "文心大模型网页与 App 基础对话全面免费开放",
    OfficialMonthly = 49.9m,
    OfficialPlanLabel = "文心对话免费 · 百度文库 AI / 联合会员 ¥49.9/月起",
    RelayKey = "",
    Tags = new[] { "中文写作", "百度文库", "学术PPT" },
    Tiers = new[] {
     new CnAiTier { plan = "文心一言免费版", monthly = "¥0 / 月", yearly = "免费开放", quota = "文心大模型基础对话、深度搜索与生图体验" },
     new CnAiTier { plan = "百度文库 AI / 联合会员", monthly = "¥49.9/月", yearly = "大促年卡更低", quota = "智能研报、学术润色、PPT 一键美化与文库资料下载权益" }
    },
    TitleGuard = new Regex(@"(?i)文心一言|文心大模型|文心\s*(?:4|5|pro|会员|ai|快码)|百度文库\s*(?:ai|会员|年卡|月卡|联合)|(?<![a-z])ernie(?![a-z])", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500)),
    AllowOverseasModelMention = false,
    MatchPriority = 0
   },
   new CnAiSpec {
    Id = "metaso",
    Name = "秘塔 AI 搜索 / 写作猫",
    Vendor = "秘塔科技 MetaSo",
    Category = "chat",
    IsPool = false,
    ModelCount = 0,
    BanRisk = "low",
    LoginMethod = "+86 手机号 / 微信扫码",
    AccountTip = "秘塔 AI 搜索与学术检索无广告免费直用，无需充值即可满足绝大多数查文献与大纲整理需求",
    SmsZone = "cn",
    OfficialUrl = "https://metaso.cn/",
    FreeTier = "秘塔 AI 搜索无广告免费使用，学术模式与简洁/深入回答直接开放",
    OfficialMonthly = 29m,
    OfficialPlanLabel = "搜索免费 · 秘塔专业研究 / 写作猫会员 ¥29/月起",
    RelayKey = "",
    Tags = new[] { "无广告搜索", "学术文献", "深度研究" },
    Tiers = new[] {
     new CnAiTier { plan = "秘塔 AI 搜索免费版", monthly = "¥0 / 月", yearly = "免费无广告", quota = "全网/学术/文库直达检索，自动生成思维导图与引用大纲" },
     new CnAiTier { plan = "专业研究 / 写作猫会员", monthly = "¥29 ~ ¥59/月", yearly = "年卡享折扣", quota = "大额专题知识库、长篇深度研究报告与专业文案改写校对" }
    },
    TitleGuard = new Regex(@"(?i)秘塔|(?<![a-z])metaso(?![a-z])|写作猫", RegexOptions.Compiled, TimeSpan.FromMilliseconds(500)),
    AllowOverseasModelMention = false,
    MatchPriority = 0
   }
  };
 }

 static string SafeHttpsUrl(string candidate, string fallback) {
  Uri u;
  if (!string.IsNullOrWhiteSpace(candidate) && Uri.TryCreate(candidate.Trim(), UriKind.Absolute, out u) && IsSafeHttpsUri(u)) {
   return u.AbsoluteUri;
  }
  return fallback;
 }

 static async Task<string> FetchStringWithClientsAsync(HttpClient primary, HttpClient fallback, string url, int timeoutMs) {
  var clients = fallback != null && !ReferenceEquals(primary, fallback)
   ? new[] { primary, fallback }
   : new[] { primary };
  Exception lastErr = null;
  for (int i = 0; i < clients.Length; i++) {
   var client = clients[i];
   if (client == null) continue;
   bool isLast = (i == clients.Length - 1);
   try {
    using (var cts = new CancellationTokenSource(timeoutMs)) {
     using (var resp = await SendWithSafeRedirectsAsync(client, url, null, ApiAccept, cts.Token)) {
      resp.EnsureSuccessStatusCode();
      return await resp.Content.ReadAsStringAsync();
     }
    }
   } catch (Exception ex) {
    lastErr = ex;
    if (isLast || !IsTransientTransportError(ex)) throw;
   }
  }
  throw lastErr ?? new HttpRequestException("FetchStringWithClientsAsync failed");
 }

 static async Task<decimal> FetchUsdCnyRateAsync(HttpClient primary, HttpClient fallback) {
  try {
   string raw = await FetchStringWithClientsAsync(primary, fallback, "https://open.er-api.com/v6/latest/USD", 5000);
   if (IsLikelyValidJson(raw)) {
    try {
     var root = Codec().Deserialize<Dictionary<string, object>>(raw);
     object ratesObj;
     if (root != null && root.TryGetValue("rates", out ratesObj)) {
      var rates = ratesObj as Dictionary<string, object>;
      object cnyObj;
      decimal parsed;
      if (rates != null && rates.TryGetValue("CNY", out cnyObj) && cnyObj != null
       && decimal.TryParse(Convert.ToString(cnyObj, CultureInfo.InvariantCulture), NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)
       && parsed >= 6.0m && parsed <= 8.5m) {
       return Math.Round(parsed, 4);
      }
     }
    } catch (Exception) { }
   }
   var m = usdCnyExtractRegex.Match(raw);
   decimal rate;
   if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out rate)) {
    if (rate >= 6.0m && rate <= 8.5m) return Math.Round(rate, 4);
   }
  } catch (Exception) { }
  return DefaultUsdCnyRate;
 }

 static string FormatUsdPrice(decimal usd) {
  if (usd < 0.01m) return "$" + usd.ToString("0.####", CultureInfo.InvariantCulture);
  return "$" + usd.ToString("0.00", CultureInfo.InvariantCulture);
 }

 static string FormatCnyPrice(decimal cny) {
  return "¥" + cny.ToString("0.00", CultureInfo.InvariantCulture);
 }

 static string NormalizeSmsAppName(string rawService, string fallbackApp) {
  string s = (rawService ?? "").Normalize(NormalizationForm.FormKC).ToLowerInvariant();
  if (s.Contains("openai") || s.Contains("chatgpt") || s.Contains("codex")) return "OpenAI / Codex";
  if (s.Contains("claude") || s.Contains("anthropic")) return "Claude";
  if (s.Contains("cursor") || s.Contains("muse") || s.Contains("windsurf")) return "Cursor / MUSE";
  if (s.Contains("google") || s.Contains("gmail") || s.Contains("youtube")) return "Google / Gmail";
  if (s.Contains("telegram") || smsTgTokenRegex.IsMatch(s)) return "Telegram";
  if (s.Contains("microsoft") || s.Contains("outlook") || s.Contains("github") || s.Contains("azure")) return "Microsoft / GitHub";
  if (s.Contains("apple") || s.Contains("icloud") || s.Contains("ios")) return "Apple ID";
  if (s.Contains("paypal") || s.Contains("stripe") || s.Contains("wise")) return "PayPal";
  if (s.Contains("wechat") || s.Contains("微信") || s.Contains("tencentqq") || smsQqTokenRegex.IsMatch(s)) return "微信 / QQ";
  if (s.Contains("douyin") || s.Contains("抖音") || s.Contains("小红书") || s.Contains("rednote") || s.Contains("xiaohongshu") || s.Contains("快手")) return "抖音 / 小红书";
  if (s.Contains("taobao") || s.Contains("淘宝") || s.Contains("alipay") || s.Contains("支付宝") || s.Contains("baidu") || s.Contains("百度") || s.Contains("阿里") || s.Contains("alibaba") || s.Contains("闲鱼") || s.Contains("美团") || s.Contains("京东")) return "淘宝 / 阿里 / 国内App";
  if (s.Contains("deepseek") || s.Contains("kimi") || s.Contains("千问") || s.Contains("qwen") || s.Contains("豆包") || s.Contains("智谱") || s.Contains("可灵") || s.Contains("即梦") || s.Contains("海螺") || s.Contains("minimax")) return "国内 AI 平台";
  if (s.Contains("tiktok") || s.Contains("discord") || s.Contains("whatsapp") || s.Contains("twitter") || s.Contains("facebook") || s.Contains("instagram") || s.Contains("line") || s.Contains("社媒")) return "TikTok / 社媒";
  if (s.Contains("other") || s.Contains("general") || s.Contains("通用") || s.Contains("全项目")) return "通用全项目";
  return string.IsNullOrEmpty(fallbackApp) ? "通用全项目" : fallbackApp;
 }

 static decimal? ParseFiveSimRate(Dictionary<string, object> opDict) {
  string[] keys = { "rate", "rate24", "rate72", "rate168", "rate720" };
  for (int i = 0; i < keys.Length; i++) {
   object val;
   if (!opDict.TryGetValue(keys[i], out val) || val == null) continue;
   decimal d;
   if (decimal.TryParse(Convert.ToString(val, CultureInfo.InvariantCulture), NumberStyles.Number, CultureInfo.InvariantCulture, out d)) {
    decimal rounded = Math.Round(d, 1);
    if (rounded > 1m) return Math.Min(100m, rounded);
   }
  }
  return null;
 }

 static async Task<Tuple<List<SmsPriceItem>, int>> FetchFiveSimItemsAsync(HttpClient primary, HttpClient fallback, decimal usdCny) {
  var results = new List<SmsPriceItem>();
  int okServices = 0;
  var lockObj = new object();
  using (var gate = new SemaphoreSlim(3, 3)) {
   var tasks = new List<Task>(FiveSimServices.Length);
   for (int i = 0; i < FiveSimServices.Length; i++) {
    var svc = FiveSimServices[i];
    tasks.Add(Task.Run(async () => {
     await gate.WaitAsync();
     try {
      string url = "https://5sim.net/v1/guest/prices?product=" + Uri.EscapeDataString(svc.Item1);
      string raw = await FetchStringWithClientsAsync(primary, fallback, url, 10000);
      var root = Codec().Deserialize<Dictionary<string, object>>(raw);
      if (root == null) return;
      object svcObj;
      if (!root.TryGetValue(svc.Item1, out svcObj)) return;
      var countries = svcObj as Dictionary<string, object>;
      if (countries == null || countries.Count == 0) return;

      var local = new List<SmsPriceItem>();
      foreach (var ckv in FiveSimCountryMap) {
       object opsObj;
       if (!countries.TryGetValue(ckv.Key, out opsObj)) continue;
       var opsDict = opsObj as Dictionary<string, object>;
       if (opsDict == null || opsDict.Count == 0) continue;

       string cheapOp = null;
       decimal cheapCost = decimal.MaxValue;
       int cheapCount = 0;
       decimal? cheapRate = null;

       string bestRateOp = null;
       decimal bestRateCost = decimal.MaxValue;
       int bestRateCount = 0;
       decimal bestRateVal = -1m;

       foreach (var okv in opsDict) {
        var opMap = okv.Value as Dictionary<string, object>;
        if (opMap == null) continue;
        object costObj, countObj;
        if (!opMap.TryGetValue("cost", out costObj) || costObj == null) continue;
        decimal costUsd;
        if (!decimal.TryParse(Convert.ToString(costObj, CultureInfo.InvariantCulture), NumberStyles.Number, CultureInfo.InvariantCulture, out costUsd) || costUsd <= 0m) continue;
        int count = 0;
        if (opMap.TryGetValue("count", out countObj) && countObj != null) {
         int.TryParse(Convert.ToString(countObj, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out count);
        }
        if (count <= 0) continue;
        decimal? rate = ParseFiveSimRate(opMap);

        if (costUsd < cheapCost || (costUsd == cheapCost && (rate ?? -1m) > (cheapRate ?? -1m))) {
         cheapOp = okv.Key;
         cheapCost = costUsd;
         cheapCount = count;
         cheapRate = rate;
        }
        if (rate.HasValue && rate.Value >= 15m) {
         if (rate.Value > bestRateVal || (rate.Value == bestRateVal && costUsd < bestRateCost)) {
          bestRateOp = okv.Key;
          bestRateCost = costUsd;
          bestRateCount = count;
          bestRateVal = rate.Value;
         }
        }
       }

       RegionMeta rm = ckv.Value;
       if (cheapOp != null) {
        string cardType = fiveSimPhysicalOpRegex.IsMatch(cheapOp) ? "physical" : "virtual";
        local.Add(new SmsPriceItem {
         zone = rm.Zone,
         region = rm.Region,
         regionCode = rm.Code,
         app = svc.Item2,
         platform = "5SIM",
         sourceKind = "api",
         title = rm.Region + " · " + svc.Item2 + " 低价实时通道 (" + cheapOp + ")",
         cardType = cardType,
         duration = "once",
         priceCny = Math.Round(cheapCost * usdCny, 2),
         rawPrice = FormatUsdPrice(cheapCost),
         stock = cheapCount,
         successRate = cheapRate,
         auto = true,
         url = "https://5sim.net/"
        });
       }
       if (bestRateOp != null && !string.Equals(bestRateOp, cheapOp, StringComparison.OrdinalIgnoreCase)) {
        string cardType = fiveSimPhysicalOpRegex.IsMatch(bestRateOp) ? "physical" : "virtual";
        local.Add(new SmsPriceItem {
         zone = rm.Zone,
         region = rm.Region,
         regionCode = rm.Code,
         app = svc.Item2,
         platform = "5SIM",
         sourceKind = "api",
         title = rm.Region + " · " + svc.Item2 + " 高成功率通道 (" + bestRateOp + ")",
         cardType = cardType,
         duration = "once",
         priceCny = Math.Round(bestRateCost * usdCny, 2),
         rawPrice = FormatUsdPrice(bestRateCost),
         stock = bestRateCount,
         successRate = bestRateVal,
         auto = true,
         url = "https://5sim.net/"
        });
       }
      }

      lock (lockObj) {
       okServices++;
       results.AddRange(local);
      }
     } catch (Exception) {
     } finally {
      gate.Release();
     }
    }));
   }
   await Task.WhenAll(tasks);
  }
  return Tuple.Create(results, okServices);
 }

 static string MapOnlineSimSlugToApp(string slug, string serviceName) {
  string sl = (slug ?? "").Trim().ToLowerInvariant();
  if (sl == "openai") return "OpenAI / Codex";
  if (sl == "claude") return "Claude";
  if (sl == "google") return "Google / Gmail";
  if (sl == "telegram") return "Telegram";
  if (sl == "microsoft") return "Microsoft / GitHub";
  if (sl == "apple") return "Apple ID";
  if (sl == "tiktok") return "TikTok / 社媒";
  if (sl == "wechat") return "微信 / QQ";
  if (sl == "tencentqq" || sl == "qq") return "微信 / QQ";
  if (sl == "taobao" || sl == "baidu" || sl == "alipay") return "淘宝 / 阿里 / 国内App";
  if (sl == "paypal") return "PayPal";
  if (sl == "discord" || sl == "whatsapp") return "TikTok / 社媒";

  string nm = (serviceName ?? "").ToLowerInvariant();
  if (nm.Contains("openai") || nm.Contains("chatgpt")) return "OpenAI / Codex";
  if (nm.Contains("claude") || nm.Contains("anthropic")) return "Claude";
  if (nm.Contains("wechat")) return "微信 / QQ";
  if (nm.Contains("alipay") || nm.Contains("taobao")) return "淘宝 / 阿里 / 国内App";
  return null;
 }

 static async Task<Tuple<List<SmsPriceItem>, int>> FetchOnlineSimItemsAsync(HttpClient primary, HttpClient fallback, decimal usdCny) {
  var results = new List<SmsPriceItem>();
  int okCountries = 0;
  var lockObj = new object();
  using (var gate = new SemaphoreSlim(3, 3)) {
   var tasks = new List<Task>(OnlineSimCountries.Length);
   for (int i = 0; i < OnlineSimCountries.Length; i++) {
    var entry = OnlineSimCountries[i];
    tasks.Add(Task.Run(async () => {
     await gate.WaitAsync();
     try {
      string url = "https://onlinesim.io/api/getNumbersStats.php?country=" + entry.Item1.ToString(CultureInfo.InvariantCulture);
      string raw = await FetchStringWithClientsAsync(primary, fallback, url, 10000);
      if (string.IsNullOrWhiteSpace(raw) || raw.IndexOf("NO_COUNTRY", StringComparison.OrdinalIgnoreCase) >= 0) return;
      var root = Codec().Deserialize<Dictionary<string, object>>(raw);
      if (root == null) return;
      object svcsObj;
      if (!root.TryGetValue("services", out svcsObj)) return;
      var svcsDict = svcsObj as Dictionary<string, object>;
      if (svcsDict == null || svcsDict.Count == 0) return;

      RegionMeta rm = entry.Item2;
      var bestByApp = new Dictionary<string, SmsPriceItem>(StringComparer.Ordinal);
      foreach (var kv in svcsDict) {
       var sMap = kv.Value as Dictionary<string, object>;
       if (sMap == null) continue;
       object slugObj, svcObj, priceObj, countObj;
       sMap.TryGetValue("slug", out slugObj);
       sMap.TryGetValue("service", out svcObj);
       string slug = Convert.ToString(slugObj, CultureInfo.InvariantCulture) ?? "";
       string svcName = Convert.ToString(svcObj, CultureInfo.InvariantCulture) ?? "";
       string app = MapOnlineSimSlugToApp(slug, svcName);
       if (app == null) continue;
       if (!sMap.TryGetValue("price", out priceObj) || priceObj == null) continue;
       decimal priceUsd;
       if (!decimal.TryParse(Convert.ToString(priceObj, CultureInfo.InvariantCulture), NumberStyles.Number, CultureInfo.InvariantCulture, out priceUsd) || priceUsd <= 0m) continue;
       int count = 0;
       if (sMap.TryGetValue("count", out countObj) && countObj != null) {
        int.TryParse(Convert.ToString(countObj, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out count);
       }
       if (count <= 0) continue;

       decimal priceCny = Math.Round(priceUsd * usdCny, 2);
       SmsPriceItem existing;
       if (bestByApp.TryGetValue(app, out existing) && existing.priceCny <= priceCny) continue;

       bestByApp[app] = new SmsPriceItem {
        zone = rm.Zone,
        region = rm.Region,
        regionCode = rm.Code,
        app = app,
        platform = "OnlineSim",
        sourceKind = "api",
        title = rm.Region + " · " + (string.IsNullOrWhiteSpace(svcName) ? app : svcName.Trim()) + " 实时接码",
        cardType = "virtual",
        duration = "once",
        priceCny = priceCny,
        rawPrice = FormatUsdPrice(priceUsd),
        stock = count,
        successRate = null,
        auto = true,
        url = "https://onlinesim.io/"
       };
      }

      lock (lockObj) {
       okCountries++;
       results.AddRange(bestByApp.Values);
      }
     } catch (Exception) {
     } finally {
      gate.Release();
     }
    }));
   }
   await Task.WhenAll(tasks);
  }
  return Tuple.Create(results, okCountries);
 }

 static string MapSmsPoolServiceToApp(string rawServiceName) {
  if (string.IsNullOrWhiteSpace(rawServiceName)) return null;
  string s = rawServiceName.Trim().ToLowerInvariant();
  if (s.Contains("openai") || s.Contains("chatgpt")) return "OpenAI / Codex";
  if (s == "claude" || s.Contains("claude") || s.Contains("anthropic")) return "Claude";
  if (s == "google" || s == "google/gmail" || s.StartsWith("google /") || s.Contains("gmail")) return "Google / Gmail";
  if (s == "telegram" || s.StartsWith("telegram ")) return "Telegram";
  if (s == "microsoft" || s.StartsWith("microsoft ") || s == "github") return "Microsoft / GitHub";
  if (s == "apple" || s.StartsWith("apple ")) return "Apple ID";
  if (s == "tiktok" || s.StartsWith("tiktok ")) return "TikTok / 社媒";
  if (s == "wechat" || s.Contains("wechat")) return "微信 / QQ";
  if (s == "qq" || s == "tencent qq" || s == "tencentqq") return "微信 / QQ";
  if (s == "alipay" || s == "taobao" || s.StartsWith("taobao ")) return "淘宝 / 阿里 / 国内App";
  if (s == "paypal" || s.StartsWith("paypal ")) return "PayPal";
  if (s == "cursor" || s == "cursor ai") return "Cursor / MUSE";
  if (s == "douyin" || s == "xiaohongshu" || s == "rednote") return "抖音 / 小红书";
  return null;
 }

 static async Task<List<SmsPriceItem>> FetchSmsPoolItemsStreamingAsync(HttpClient primary, HttpClient fallback, decimal usdCny) {
  var results = new List<SmsPriceItem>();
  var clients = fallback != null && !ReferenceEquals(primary, fallback)
   ? new[] { primary, fallback }
   : new[] { primary };

  var bestMap = new Dictionary<string, SmsPoolBest>(StringComparer.Ordinal);
  bool streamOk = false;

  for (int cIdx = 0; cIdx < clients.Length; cIdx++) {
   var client = clients[cIdx];
   if (client == null) continue;
   try {
    using (var cts = new CancellationTokenSource(8000)) {
     using (var req = new HttpRequestMessage(HttpMethod.Post, "https://api.smspool.net/request/pricing")) {
      req.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);
      req.Headers.TryAddWithoutValidation("Accept", ApiAccept);
      req.Content = new ByteArrayContent(new byte[0]);
      using (var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token)) {
       if (!resp.IsSuccessStatusCode) continue;
       using (var stream = await resp.Content.ReadAsStreamAsync())
       using (var reader = new StreamReader(stream, Encoding.UTF8, false, 8192)) {
        char[] buf = new char[8192];
        var objBuf = new StringBuilder(256);
        bool inStr = false;
        bool esc = false;
        int depth = 0;
        int read;
        while ((read = await reader.ReadAsync(buf, 0, buf.Length)) > 0) {
         if (cts.IsCancellationRequested) break;
         for (int i = 0; i < read; i++) {
          char ch = buf[i];
          if (depth > 0) {
           if (objBuf.Length < 1024) objBuf.Append(ch);
          }
          if (inStr) {
           if (esc) { esc = false; continue; }
           if (ch == '\\') { esc = true; continue; }
           if (ch == '"') inStr = false;
           continue;
          }
          if (ch == '"') { inStr = true; continue; }
          if (ch == '{') {
           depth++;
           if (depth == 1) {
            objBuf.Length = 0;
            objBuf.Append('{');
           }
          } else if (ch == '}') {
           depth--;
           if (depth == 0 && objBuf.Length > 20) {
            ParseSmsPoolObjectCandidate(objBuf.ToString(), bestMap);
            objBuf.Length = 0;
           }
          }
         }
        }
        streamOk = true;
       }
      }
     }
    }
    if (streamOk) break;
   } catch (Exception) {
    if (bestMap.Count > 0) break;
   }
  }

  foreach (var kv in bestMap) {
   int sep = kv.Key.IndexOf('|');
   if (sep <= 0) continue;
   string shortCode = kv.Key.Substring(0, sep);
   string app = kv.Key.Substring(sep + 1);
   RegionMeta rm;
   if (!SmsPoolCountryMap.TryGetValue(shortCode, out rm)) continue;
   SmsPoolBest best = kv.Value;
   bool isPhys = shortCode == "US" || shortCode == "GB" || shortCode == "CA" || shortCode == "DE"
    || shortCode == "NL" || shortCode == "JP" || shortCode == "HK" || shortCode == "TW" || shortCode == "CN";
   results.Add(new SmsPriceItem {
    zone = rm.Zone,
    region = rm.Region,
    regionCode = rm.Code,
    app = app,
    platform = "SMSPool",
    sourceKind = "api",
    title = rm.Region + " · " + best.ServiceName + (isPhys ? " 非VoIP实卡池" : " 高优接码池") + (best.Pool > 0 ? " (Pool #" + best.Pool + ")" : ""),
    cardType = isPhys ? "physical" : "virtual",
    duration = "once",
    priceCny = Math.Round(best.PriceUsd * usdCny, 2),
    rawPrice = FormatUsdPrice(best.PriceUsd),
    stock = null,
    successRate = null,
    auto = true,
    url = "https://www.smspool.net/"
   });
  }

  return results;
 }

 static void ParseSmsPoolObjectCandidate(string objJson, Dictionary<string, SmsPoolBest> bestMap) {
  var sm = smsPoolShortRegex.Match(objJson);
  if (!sm.Success) return;
  string shortCode = sm.Groups[1].Value;
  if (!SmsPoolCountryMap.ContainsKey(shortCode)) return;

  var svm = smsPoolServiceRegex.Match(objJson);
  if (!svm.Success) return;
  string rawSvc = svm.Groups[1].Value.Replace("\\/", "/");
  string app = MapSmsPoolServiceToApp(rawSvc);
  if (app == null) return;

  var pm = smsPoolPriceRegex.Match(objJson);
  decimal priceUsd;
  if (!pm.Success || !decimal.TryParse(pm.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out priceUsd) || priceUsd <= 0m) return;

  int pool = 0;
  var plm = smsPoolPoolRegex.Match(objJson);
  if (plm.Success) int.TryParse(plm.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out pool);

  string key = shortCode + "|" + app;
  SmsPoolBest existing;
  if (!bestMap.TryGetValue(key, out existing) || priceUsd < existing.PriceUsd) {
   bestMap[key] = new SmsPoolBest { PriceUsd = priceUsd, Pool = pool, ServiceName = rawSvc };
  }
 }

 static RegionMeta DetectKawangSmsRegion(string title) {
  string t = (title ?? "").Normalize(NormalizationForm.FormKC);
  if (smsCnMainlandRegex.IsMatch(t)) return new RegionMeta("cn", "中国大陆 +86", "CN");
  if (smsHkRegex.IsMatch(t)) return new RegionMeta("cn", "中国香港 +852", "HK");
  if (smsTwRegex.IsMatch(t)) return new RegionMeta("cn", "中国台湾 +886", "TW");
  if (smsMoRegex.IsMatch(t)) return new RegionMeta("cn", "中国澳门 +853", "MO");
  if (smsCaRegex.IsMatch(t)) return new RegionMeta("global", "加拿大 +1", "CA");
  if (smsUsRegex.IsMatch(t)) return new RegionMeta("global", "美国 +1", "US");
  if (smsGbRegex.IsMatch(t)) return new RegionMeta("global", "英国 +44", "GB");
  if (smsIdRegex.IsMatch(t)) return new RegionMeta("global", "印尼 +62", "ID");
  if (smsVnRegex.IsMatch(t)) return new RegionMeta("global", "越南 +84", "VN");
  if (smsPhRegex.IsMatch(t)) return new RegionMeta("global", "菲律宾 +63", "PH");
  if (smsMyRegex.IsMatch(t)) return new RegionMeta("global", "马来西亚 +60", "MY");
  if (smsJpRegex.IsMatch(t)) return new RegionMeta("global", "日本 +81", "JP");
  if (smsDeRegex.IsMatch(t)) return new RegionMeta("global", "德国 +49", "DE");
  if (smsNlRegex.IsMatch(t)) return new RegionMeta("global", "荷兰 +31", "NL");
  if (smsBrRegex.IsMatch(t)) return new RegionMeta("global", "巴西 +55", "BR");
  return new RegionMeta("global", "全球多国号段", "OTHER");
 }

 static string SlugFallbackSmsApp(string slug) {
  string s = (slug ?? "").ToLowerInvariant();
  if (s == "chatgpt-access-service") return "OpenAI / Codex";
  if (s == "verification-google") return "Google / Gmail";
  if (s == "verification-claude") return "Claude";
  if (s == "verification-cursor" || s == "muse-access-service") return "Cursor / MUSE";
  if (s == "verification-social") return "TikTok / 社媒";
  if (s == "verification-paypal") return "PayPal";
  return "通用全项目";
 }

 static bool IsGenuineKawangSmsOffer(string title, decimal price) {
  if (string.IsNullOrWhiteSpace(title) || price <= 0m || price > 260m) return false;
  string norm = title.Normalize(NormalizationForm.FormKC);
  if (smsDirtyRejectRegex.IsMatch(norm)) return false;
  if (smsEmailOnlyRejectRegex.IsMatch(norm) && !smsPhoneExplicitRegex.IsMatch(norm)) return false;
  return smsGenuineSignalRegex.IsMatch(norm);
 }

 static SmsPriceItem BuildKawangSmsItem(string origTitle, string shop, decimal price, int? stock, bool auto, string url, string slugHint) {
  if (!IsGenuineKawangSmsOffer(origTitle, price)) return null;
  string normTitle = whitespaceCollapseRegex.Replace(origTitle.Trim(), " ");
  RegionMeta rm = DetectKawangSmsRegion(normTitle);
  string app = NormalizeSmsAppName(normTitle, SlugFallbackSmsApp(slugHint));
  string cardType = smsPhysicalCardRegex.IsMatch(normTitle) ? "physical" : "virtual";
  string duration = smsLongDurationRegex.IsMatch(normTitle) ? "long" : "once";
  string cleanShop = string.IsNullOrWhiteSpace(shop) ? "" : whitespaceCollapseRegex.Replace(shop.Trim(), " ");
  string displayTitle = cleanShop.Length > 0 ? ("【" + cleanShop + "】" + normTitle) : normTitle;
  if (displayTitle.Length > 140) displayTitle = displayTitle.Substring(0, 140);
  int? safeStock = (stock.HasValue && stock.Value > 0) ? stock : null;

  return new SmsPriceItem {
   zone = rm.Zone,
   region = rm.Region,
   regionCode = rm.Code,
   app = app,
   platform = KawangSmsPlatformName,
   sourceKind = "cdk",
   title = displayTitle,
   cardType = cardType,
   duration = duration,
   priceCny = Math.Round(price, 2),
   rawPrice = FormatCnyPrice(Math.Round(price, 2)),
   stock = safeStock,
   successRate = null,
   auto = auto,
   url = SafeHttpsUrl(url, "https://ai.pricememo.cn/products/" + (string.IsNullOrEmpty(slugHint) ? "verification-general" : slugHint))
  };
 }

 static List<MarketScanRow> ScanMarketsFileStreaming(string marketsFilePath, Func<string, bool> quickRawFilter) {
  var rows = new List<MarketScanRow>();
  if (string.IsNullOrEmpty(marketsFilePath) || !File.Exists(marketsFilePath)) return rows;
  try {
   var codec = Codec();
   using (var fs = new FileStream(marketsFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
   using (var reader = new StreamReader(fs, Encoding.UTF8, true, 8192)) {
    char[] buf = new char[8192];
    var headerBuf = new StringBuilder(512);
    var objBuf = new StringBuilder(512);
    bool inStr = false;
    bool esc = false;
    int braceDepth = 0;
    bool boardHeaderClosed = false;
    bool boardHasError = false;
    string boardSite = "";
    string boardUrl = "";

    int read;
    while ((read = reader.Read(buf, 0, buf.Length)) > 0) {
     for (int i = 0; i < read; i++) {
      char ch = buf[i];
      if (braceDepth == 1 && !boardHeaderClosed && headerBuf.Length < 1024) {
       headerBuf.Append(ch);
      } else if (braceDepth >= 2 && objBuf.Length < 4096) {
       objBuf.Append(ch);
      }

      if (inStr) {
       if (esc) { esc = false; continue; }
       if (ch == '\\') { esc = true; continue; }
       if (ch == '"') inStr = false;
       continue;
      }
      if (ch == '"') { inStr = true; continue; }

      if (ch == '{') {
       braceDepth++;
       if (braceDepth == 1) {
        headerBuf.Length = 0;
        headerBuf.Append('{');
        boardHeaderClosed = false;
        boardHasError = false;
        boardSite = "";
        boardUrl = "";
       } else if (braceDepth == 2) {
        if (!boardHeaderClosed) {
         boardHeaderClosed = true;
         string hdr = headerBuf.ToString();
         boardHasError = hdr.IndexOf("\"error\":", StringComparison.Ordinal) >= 0 && !marketHeaderErrNullRegex.IsMatch(hdr);
         var sm = marketHeaderSiteRegex.Match(hdr);
         if (sm.Success) boardSite = UnescapeJsonFragment(sm.Groups[1].Value);
         var um = marketHeaderUrlRegex.Match(hdr);
         if (um.Success) boardUrl = UnescapeJsonFragment(um.Groups[1].Value);
        }
        objBuf.Length = 0;
        objBuf.Append('{');
       }
      } else if (ch == '}') {
       if (braceDepth == 2) {
        if (!boardHasError && objBuf.Length > 20) {
         string rawObj = objBuf.ToString();
         if (quickRawFilter(rawObj)) {
          try {
           var q = codec.Deserialize<Quote>(rawObj);
           if (q != null && !string.IsNullOrWhiteSpace(q.title) && q.price > 0m) {
            rows.Add(new MarketScanRow { Site = boardSite, BoardUrl = boardUrl, Quote = q });
           }
          } catch (Exception) { }
         }
        }
        objBuf.Length = 0;
       }
       braceDepth--;
      }
     }
    }
   }
  } catch (Exception) { }
  return rows;
 }

 static string UnescapeJsonFragment(string raw) {
  if (string.IsNullOrEmpty(raw)) return "";
  if (raw.IndexOf('\\') < 0) return raw;
  try {
   return Codec().Deserialize<string>("\"" + raw + "\"") ?? raw;
  } catch (Exception) {
   return raw.Replace("\\/", "/");
  }
 }

 static async Task<List<SmsPriceItem>> FetchKawangSmsItemsAsync(HttpClient primary, HttpClient fallback, string marketsFilePath) {
  var collected = new List<SmsPriceItem>();
  var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  var lockObj = new object();

  using (var gate = new SemaphoreSlim(3, 3)) {
   var tasks = new List<Task>(PriceMemoSmsSlugs.Length);
   for (int i = 0; i < PriceMemoSmsSlugs.Length; i++) {
    string slug = PriceMemoSmsSlugs[i];
    tasks.Add(Task.Run(async () => {
     await gate.WaitAsync();
     try {
      string url = api + "catalog/groups?in_stock=true&limit=40&product=" + Uri.EscapeDataString(slug);
      string raw = await FetchStringWithClientsAsync(primary, fallback, url, 11000);
      var page = Codec().Deserialize<PriceMemoCatalogPage>(raw);
      if (page == null || page.items == null) return;

      var local = new List<SmsPriceItem>();
      for (int k = 0; k < page.items.Length; k++) {
       var g = page.items[k];
       if (g == null || g.representative == null) continue;
       var rep = g.representative;
       string currency = (rep.currency ?? g.price_currency ?? "CNY").Trim().ToUpperInvariant();
       if (currency != "" && currency != "CNY") continue;
       string priceStr = !string.IsNullOrWhiteSpace(rep.price) ? rep.price : g.lowest_price;
       decimal price;
       if (!decimal.TryParse(priceStr, NumberStyles.Number, CultureInfo.InvariantCulture, out price) || price <= 0m) continue;
       string origTitle = !string.IsNullOrWhiteSpace(rep.original_name) ? rep.original_name : (g.product_name ?? "");
       string shop = !string.IsNullOrWhiteSpace(rep.shop_name) ? rep.shop_name : (rep.shop_token ?? "");
       int? stk = (rep.stock_count.HasValue && rep.stock_count.Value > 0)
        ? rep.stock_count
        : (g.in_stock_count > 0 ? (int?)g.in_stock_count : null);
       bool isAuto = rep.auto_delivery.HasValue ? rep.auto_delivery.Value : autoDeliveryRegex.IsMatch(origTitle);
       var item = BuildKawangSmsItem(origTitle, shop, price, stk, isAuto, rep.source_url, slug);
       if (item != null) local.Add(item);
      }

      lock (lockObj) {
       for (int k = 0; k < local.Count; k++) {
        var it = local[k];
        string dedupKey = it.zone + "|" + it.app + "|" + planStripRegex.Replace(it.title.ToLowerInvariant(), "") + "|" + it.priceCny.ToString(CultureInfo.InvariantCulture);
        if (seen.Add(dedupKey)) collected.Add(it);
       }
      }
     } catch (Exception) {
     } finally {
      gate.Release();
     }
    }));
   }
   await Task.WhenAll(tasks);
  }

  // 合并本地 markets-v1.json 中 phone-verification / 接码报价（流式低内存扫描）
  var localRows = await Task.Run(() => ScanMarketsFileStreaming(marketsFilePath, rawObj =>
   rawObj.IndexOf("phone verification", StringComparison.OrdinalIgnoreCase) >= 0
   || rawObj.IndexOf("verification", StringComparison.OrdinalIgnoreCase) >= 0
   || smsGenuineSignalRegex.IsMatch(rawObj)));

  for (int i = 0; i < localRows.Count; i++) {
   var row = localRows[i];
   var q = row.Quote;
   if (q.stockNum == 0) continue;
   int? stk = q.stockNum > 0 ? (int?)q.stockNum : null;
   string url = SafeHttpsUrl(q.url, SafeHttpsUrl(row.BoardUrl, "https://ai.pricememo.cn/products/verification-general"));
   string shopLabel = string.IsNullOrWhiteSpace(q.shop) ? row.Site : q.shop;
   var item = BuildKawangSmsItem(q.title, shopLabel, q.price, stk, q.auto, url, "verification-general");
   if (item == null) continue;
   string dedupKey = item.zone + "|" + item.app + "|" + planStripRegex.Replace(item.title.ToLowerInvariant(), "") + "|" + item.priceCny.ToString(CultureInfo.InvariantCulture);
   if (seen.Add(dedupKey)) collected.Add(item);
  }

  var cnItems = collected.Where(x => x.zone == "cn").OrderBy(x => x.priceCny).Take(80).ToList();
  var glItems = collected.Where(x => x.zone != "cn").OrderBy(x => x.priceCny).Take(160).ToList();
  cnItems.AddRange(glItems);
  return cnItems;
 }

 static List<SmsPlatformInfo> BuildSmsPlatformsCatalog() {
  return new List<SmsPlatformInfo> {
   new SmsPlatformInfo {
    id = "haozhu", name = "豪猪接码", zone = "cn", cardType = "mixed",
    cardLabel = "三网实卡 / 虚商专属", minTopup = "¥10 起充", priceRange = "¥0.10 ~ ¥1.50/条",
    payMethods = "支付宝 / 微信", bestFor = "微信 / 抖音 / 小红书 / 淘宝 / 国产AI注册",
    tip = "优先选三网实卡专属号段，170/171虚商仅适合常规低风控App",
    url = "https://www.haozhuma.com/"
   },
   new SmsPlatformInfo {
    id = "yezi", name = "椰子云接码", zone = "cn", cardType = "mixed",
    cardLabel = "三网实卡 / 虚商", minTopup = "¥10 起充", priceRange = "¥0.10 ~ ¥1.20/条",
    payMethods = "支付宝 / 微信", bestFor = "国内App / 微信 / 小红书 / Kimi / DeepSeek",
    tip = "支持筛选归属地与三大运营商实卡，专属项目需按对应项目ID取号",
    url = "https://www.yezi66.com/"
   },
   new SmsPlatformInfo {
    id = "defu", name = "德芙云接码", zone = "cn", cardType = "mixed",
    cardLabel = "三网实卡 / 专属卡", minTopup = "¥10 起充", priceRange = "¥0.12 ~ ¥1.50/条",
    payMethods = "支付宝 / 微信", bestFor = "淘宝 / 京东 / 美团 / 智谱 / 豆包等国内业务",
    tip = "下单前先看在线卡数，风控严格的国内AI及社媒建议切实卡通道",
    url = "https://www.defuyun.com/"
   },
   new SmsPlatformInfo {
    id = "huoyun", name = "火云接码", zone = "cn", cardType = "virtual",
    cardLabel = "虚商多号段 + 实卡", minTopup = "¥10 起充", priceRange = "¥0.10 ~ ¥1.00/条",
    payMethods = "支付宝 / 微信", bestFor = "批量测试 / 常规国内App / 通用验证码",
    tip = "低价档多为虚拟运营商号段，微信/金融/实名强风控请避开虚商",
    url = "https://www.huoyunma.com/"
   },
   new SmsPlatformInfo {
    id = "5sim", name = "5SIM", zone = "both", cardType = "virtual",
    cardLabel = "全球多国 + 港澳台号段", minTopup = "$1 起充", priceRange = "¥0.40 ~ ¥15.00/条",
    payMethods = "支付宝 / USDT / 银行卡", bestFor = "港澳台(+852/+886/+853)及海外 OpenAI / Google / Telegram",
    tip = "按实时成功率优先挑选算子，未收到短信前取消订单自动全额退回",
    url = "https://5sim.net/"
   },
   new SmsPlatformInfo {
    id = "onlinesim", name = "OnlineSim", zone = "both", cardType = "virtual",
    cardLabel = "欧美亚多国 + 港台实时池", minTopup = "$1 起充", priceRange = "¥2.00 ~ ¥35.00/条",
    payMethods = "USDT / 国际卡 / 支付网关", bestFor = "香港+852 / 台湾+886 及美国/欧洲 OpenAI / Claude / Google",
    tip = "支持单次验证与长效租号，热门AI业务建议避开高峰期取号",
    url = "https://onlinesim.io/"
   },
   new SmsPlatformInfo {
    id = "smspool", name = "SMSPool", zone = "both", cardType = "physical",
    cardLabel = "美国/英国非VoIP实卡池", minTopup = "$1 起充", priceRange = "¥0.80 ~ ¥25.00/条",
    payMethods = "支付宝 / USDT / 信用卡", bestFor = "OpenAI / Claude / Google / PayPal 高通过率实卡验证",
    tip = "美英非VoIP实卡池通过率显著高于虚拟号，按次扣费免月租",
    url = "https://www.smspool.net/"
   },
   new SmsPlatformInfo {
    id = "kawang_sms", name = KawangSmsPlatformName, zone = "both", cardType = "mixed",
    cardLabel = "免充单次 / 15-30天长效CDK", minTopup = "免充·单次即买", priceRange = "¥0.50 ~ ¥25.00/次",
    payMethods = "支付宝 / 微信", bestFor = "免充值低频验证 OpenAI / Codex / Claude / Cursor / Google",
    tip = "认准「未收码可换号/质保不来码」商品，避免误拍仅标注未接码的成品号",
    url = "https://ai.pricememo.cn/products/verification-general"
   },
   new SmsPlatformInfo {
    id = "daisysms", name = "DaisySMS", zone = "global", cardType = "physical",
    cardLabel = "美国非VoIP真机实卡", minTopup = "$1 起充", priceRange = "¥3.50 ~ ¥18.00/条",
    payMethods = "USDT / 信用卡", bestFor = "纯美国 +1 真机实卡验证 OpenAI / Claude / Google / PayPal",
    tip = "专注美国本土 AT&T / T-Mobile 真机号段，不支持 +86 国内号",
    url = "https://daisysms.com/"
   },
   new SmsPlatformInfo {
    id = "herosms", name = "HeroSMS", zone = "global", cardType = "virtual",
    cardLabel = "多国低价即时虚拟池", minTopup = "$1 起充", priceRange = "¥0.60 ~ ¥12.00/条",
    payMethods = "USDT / 加密货币", bestFor = "东南亚/欧洲低价批量接码 Telegram / TikTok / Google",
    tip = "低价东南亚号段适合常规验证，高风控金融与AI账号建议改用实卡",
    url = "https://hero-sms.com/"
   }
  };
 }

 static List<SmsPriceItem> BuildCnAndGlobalRefItems(decimal usdCny) {
  var list = new List<SmsPriceItem> {
   // 国内 +86 专业平台基准行情（stock=null, successRate=null, sourceKind="ref"）
   new SmsPriceItem {
    zone = "cn", region = "中国大陆 +86", regionCode = "CN", app = "国内 AI 平台",
    platform = "豪猪接码", sourceKind = "ref",
    title = "中国大陆 +86 三网实卡 · 智谱清言 / Kimi / DeepSeek / 豆包 / 可灵 / 通义千问 国产AI注册",
    cardType = "physical", duration = "once", priceCny = 0.50m, rawPrice = "¥0.50",
    stock = null, successRate = null, auto = true, url = "https://www.haozhuma.com/"
   },
   new SmsPriceItem {
    zone = "cn", region = "中国大陆 +86", regionCode = "CN", app = "微信 / QQ",
    platform = "豪猪接码", sourceKind = "ref",
    title = "中国大陆 +86 三网实卡专属 · 微信 / 企业微信 / QQ 辅助验证基准通道",
    cardType = "physical", duration = "once", priceCny = 1.20m, rawPrice = "¥1.20",
    stock = null, successRate = null, auto = true, url = "https://www.haozhuma.com/"
   },
   new SmsPriceItem {
    zone = "cn", region = "中国大陆 +86", regionCode = "CN", app = "抖音 / 小红书",
    platform = "豪猪接码", sourceKind = "ref",
    title = "中国大陆 +86 三网实卡 · 抖音 / 小红书 / 快手 高通过率短信验证",
    cardType = "physical", duration = "once", priceCny = 0.60m, rawPrice = "¥0.60",
    stock = null, successRate = null, auto = true, url = "https://www.haozhuma.com/"
   },
   new SmsPriceItem {
    zone = "cn", region = "中国大陆 +86", regionCode = "CN", app = "淘宝 / 阿里 / 国内App",
    platform = "豪猪接码", sourceKind = "ref",
    title = "中国大陆 +86 虚商/实卡 · 淘宝 / 闲鱼 / 支付宝 / 美团 国内App基准价",
    cardType = "virtual", duration = "once", priceCny = 0.25m, rawPrice = "¥0.25",
    stock = null, successRate = null, auto = true, url = "https://www.haozhuma.com/"
   },
   new SmsPriceItem {
    zone = "cn", region = "中国大陆 +86", regionCode = "CN", app = "国内 AI 平台",
    platform = "椰子云接码", sourceKind = "ref",
    title = "中国大陆 +86 三网实卡 · DeepSeek / Kimi / 豆包 / 智谱清言 / 可灵 国产AI实卡接码",
    cardType = "physical", duration = "once", priceCny = 0.45m, rawPrice = "¥0.45",
    stock = null, successRate = null, auto = true, url = "https://www.yezi66.com/"
   },
   new SmsPriceItem {
    zone = "cn", region = "中国大陆 +86", regionCode = "CN", app = "抖音 / 小红书",
    platform = "椰子云接码", sourceKind = "ref",
    title = "中国大陆 +86 三网实卡 · 小红书 / 抖音 / B站 指定归属地验证",
    cardType = "physical", duration = "once", priceCny = 0.55m, rawPrice = "¥0.55",
    stock = null, successRate = null, auto = true, url = "https://www.yezi66.com/"
   },
   new SmsPriceItem {
    zone = "cn", region = "中国大陆 +86", regionCode = "CN", app = "通用全项目",
    platform = "椰子云接码", sourceKind = "ref",
    title = "中国大陆 +86 虚商多号段 · 国内App 通用全项目注册验证基准",
    cardType = "virtual", duration = "once", priceCny = 0.15m, rawPrice = "¥0.15",
    stock = null, successRate = null, auto = true, url = "https://www.yezi66.com/"
   },
   new SmsPriceItem {
    zone = "cn", region = "中国大陆 +86", regionCode = "CN", app = "国内 AI 平台",
    platform = "德芙云接码", sourceKind = "ref",
    title = "中国大陆 +86 三网专属实卡 · 通义千问 / 豆包 / 智谱 / 即梦 / 海螺 国产AI验证",
    cardType = "physical", duration = "once", priceCny = 0.55m, rawPrice = "¥0.55",
    stock = null, successRate = null, auto = true, url = "https://www.defuyun.com/"
   },
   new SmsPriceItem {
    zone = "cn", region = "中国大陆 +86", regionCode = "CN", app = "淘宝 / 阿里 / 国内App",
    platform = "德芙云接码", sourceKind = "ref",
    title = "中国大陆 +86 三网实卡 · 淘宝 / 京东 / 拼多多 / 百度 国内主流App实卡",
    cardType = "physical", duration = "once", priceCny = 0.40m, rawPrice = "¥0.40",
    stock = null, successRate = null, auto = true, url = "https://www.defuyun.com/"
   },
   new SmsPriceItem {
    zone = "cn", region = "中国大陆 +86", regionCode = "CN", app = "微信 / QQ",
    platform = "德芙云接码", sourceKind = "ref",
    title = "中国大陆 +86 专属实卡 · 微信 / QQ 国内实卡通道基准行情",
    cardType = "physical", duration = "once", priceCny = 1.30m, rawPrice = "¥1.30",
    stock = null, successRate = null, auto = true, url = "https://www.defuyun.com/"
   },
   new SmsPriceItem {
    zone = "cn", region = "中国大陆 +86", regionCode = "CN", app = "国内 AI 平台",
    platform = "火云接码", sourceKind = "ref",
    title = "中国大陆 +86 虚商低价 · Kimi / DeepSeek / 通义千问 / 秘塔 国产AI通用验证",
    cardType = "virtual", duration = "once", priceCny = 0.20m, rawPrice = "¥0.20",
    stock = null, successRate = null, auto = true, url = "https://www.huoyunma.com/"
   },
   new SmsPriceItem {
    zone = "cn", region = "中国大陆 +86", regionCode = "CN", app = "通用全项目",
    platform = "火云接码", sourceKind = "ref",
    title = "中国大陆 +86 虚商170/171 · 国内常规App批量测试通用全项目基准",
    cardType = "virtual", duration = "once", priceCny = 0.12m, rawPrice = "¥0.12",
    stock = null, successRate = null, auto = true, url = "https://www.huoyunma.com/"
   },
   // 海外代表性平台基准行情（DaisySMS / HeroSMS）
   new SmsPriceItem {
    zone = "global", region = "美国 +1", regionCode = "US", app = "OpenAI / Codex",
    platform = "DaisySMS", sourceKind = "ref",
    title = "美国 +1 非VoIP 真机实卡 · OpenAI / ChatGPT / Codex 验证基准",
    cardType = "physical", duration = "once", priceCny = Math.Round(0.80m * usdCny, 2), rawPrice = "$0.80",
    stock = null, successRate = null, auto = true, url = "https://daisysms.com/"
   },
   new SmsPriceItem {
    zone = "global", region = "美国 +1", regionCode = "US", app = "Claude",
    platform = "DaisySMS", sourceKind = "ref",
    title = "美国 +1 非VoIP 真机实卡 · Claude / Anthropic 高通过率实卡基准",
    cardType = "physical", duration = "once", priceCny = Math.Round(1.00m * usdCny, 2), rawPrice = "$1.00",
    stock = null, successRate = null, auto = true, url = "https://daisysms.com/"
   },
   new SmsPriceItem {
    zone = "global", region = "美国 +1", regionCode = "US", app = "Google / Gmail",
    platform = "DaisySMS", sourceKind = "ref",
    title = "美国 +1 非VoIP 真机实卡 · Google / Gmail / YouTube 实卡基准",
    cardType = "physical", duration = "once", priceCny = Math.Round(0.65m * usdCny, 2), rawPrice = "$0.65",
    stock = null, successRate = null, auto = true, url = "https://daisysms.com/"
   },
   new SmsPriceItem {
    zone = "global", region = "美国 +1", regionCode = "US", app = "PayPal",
    platform = "DaisySMS", sourceKind = "ref",
    title = "美国 +1 非VoIP 真机实卡 · PayPal / Apple ID 金融级实卡基准",
    cardType = "physical", duration = "once", priceCny = Math.Round(1.20m * usdCny, 2), rawPrice = "$1.20",
    stock = null, successRate = null, auto = true, url = "https://daisysms.com/"
   },
   new SmsPriceItem {
    zone = "global", region = "印尼 +62", regionCode = "ID", app = "OpenAI / Codex",
    platform = "HeroSMS", sourceKind = "ref",
    title = "印尼 +62 低价即时虚拟池 · OpenAI / ChatGPT 基准通道",
    cardType = "virtual", duration = "once", priceCny = Math.Round(0.18m * usdCny, 2), rawPrice = "$0.18",
    stock = null, successRate = null, auto = true, url = "https://hero-sms.com/"
   },
   new SmsPriceItem {
    zone = "global", region = "越南 +84", regionCode = "VN", app = "Telegram",
    platform = "HeroSMS", sourceKind = "ref",
    title = "越南 +84 低价虚拟池 · Telegram / 社媒 批量注册基准",
    cardType = "virtual", duration = "once", priceCny = Math.Round(0.35m * usdCny, 2), rawPrice = "$0.35",
    stock = null, successRate = null, auto = true, url = "https://hero-sms.com/"
   },
   new SmsPriceItem {
    zone = "global", region = "英国 +44", regionCode = "GB", app = "Google / Gmail",
    platform = "HeroSMS", sourceKind = "ref",
    title = "英国 +44 即时号段 · Google / Gmail / TikTok 基准通道",
    cardType = "virtual", duration = "once", priceCny = Math.Round(0.30m * usdCny, 2), rawPrice = "$0.30",
    stock = null, successRate = null, auto = true, url = "https://hero-sms.com/"
   }
  };
  return list;
 }

 internal static async Task<string> BuildSmsPricesJsonAsync(HttpClient primary, HttpClient fallback, string marketsFilePath) {
  decimal usdCny = await FetchUsdCnyRateAsync(primary, fallback);

  var t5sim = FetchFiveSimItemsAsync(primary, fallback, usdCny);
  var tOnline = FetchOnlineSimItemsAsync(primary, fallback, usdCny);
  var tPool = FetchSmsPoolItemsStreamingAsync(primary, fallback, usdCny);
  var tKawang = FetchKawangSmsItemsAsync(primary, fallback, marketsFilePath);
  await Task.WhenAll(t5sim, tOnline, tPool, tKawang);

  var res5sim = t5sim.Result;
  var resOnline = tOnline.Result;
  var itemsPool = tPool.Result;
  var itemsKawang = tKawang.Result;
  var itemsRef = BuildCnAndGlobalRefItems(usdCny);

  var allItems = new List<SmsPriceItem>(res5sim.Item1.Count + resOnline.Item1.Count + itemsPool.Count + itemsKawang.Count + itemsRef.Count);
  allItems.AddRange(res5sim.Item1);
  allItems.AddRange(resOnline.Item1);
  allItems.AddRange(itemsPool);
  allItems.AddRange(itemsKawang);
  allItems.AddRange(itemsRef);

  var sources = new List<SmsSourceStatus> {
   new SmsSourceStatus {
    id = "5sim",
    name = "5SIM 国际接码",
    zone = "both",
    ok = res5sim.Item1.Count > 0,
    count = res5sim.Item1.Count,
    url = "https://5sim.net/",
    note = res5sim.Item1.Count > 0 ? ("实时 API · " + res5sim.Item2 + " 业务在线") : "接口暂不可用"
   },
   new SmsSourceStatus {
    id = "onlinesim",
    name = "OnlineSim",
    zone = "both",
    ok = resOnline.Item1.Count > 0,
    count = resOnline.Item1.Count,
    url = "https://onlinesim.io/",
    note = resOnline.Item1.Count > 0 ? ("实时 API · " + resOnline.Item2 + " 国家/地区在线") : "接口暂不可用"
   },
   new SmsSourceStatus {
    id = "smspool",
    name = "SMSPool 实体高优池",
    zone = "both",
    ok = itemsPool.Count > 0,
    count = itemsPool.Count,
    url = "https://www.smspool.net/",
    note = itemsPool.Count > 0 ? "实时 API · 流式提取非VoIP池" : "超时或接口受限"
   },
   new SmsSourceStatus {
    id = "kawang_sms",
    name = "卡网直发接码 CDK",
    zone = "both",
    ok = itemsKawang.Count > 0,
    count = itemsKawang.Count,
    url = "https://ai.pricememo.cn/products/verification-general",
    note = "免充值单次/长效CDK（已净化脏数据）"
   },
   new SmsSourceStatus {
    id = "cn_plus86_ref",
    name = "国内 +86 专业平台行情",
    zone = "cn",
    ok = true,
    count = itemsRef.Count(x => x.zone == "cn"),
    url = "https://www.haozhuma.com/",
    note = "豪猪/椰子/德芙/火云 +86 三网实卡与虚商基准"
   }
  };

  var payload = new SmsPricesPayload {
   updated_at = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
   usd_cny = usdCny,
   sources = sources,
   platforms = BuildSmsPlatformsCatalog(),
   items = allItems
  };

  return await Task.Run(() => Codec().Serialize(payload));
 }

 static string FormatCnAiWarranty(string rawWarranty, string title) {
  string nw = MapNativeWarranty(rawWarranty);
  if (nw == "long") return "30天/全程质保";
  if (nw == "covered") return "首登/短期质保";

  string t = (title ?? "").Normalize(NormalizationForm.FormKC);
  string cleaned = warrantyNegClauseRegex.Replace(t, " ");
  if (warrantyLongDurationRegex.IsMatch(cleaned) || warrantyLongStrongPhraseRegex.IsMatch(cleaned)) return "30天/全程质保";
  if (warrantyShortExplicitRegex.IsMatch(cleaned) || warrantyCoveredRegex.IsMatch(cleaned)) return "有质保";
  return "";
 }

 static CnAiSpec MatchCnAiProductByTitleOnly(string title) {
  if (string.IsNullOrWhiteSpace(title)) return null;
  string norm = title.Normalize(NormalizationForm.FormKC);
  if (!cnAiFastTitleScanRegex.IsMatch(norm)) return null;

  // 严格拦截纯接码/验证码单（如“千问 接马 美+1”）
  if (cnAiSmsRejectRegex.IsMatch(norm) && !cnAiAccountAnchorRegex.IsMatch(norm)) return null;

  // 严格拦截明确以海外订阅成品/车位为主体的商品（如“ChatGPT Plus成品号”“Claude Max 5X成品号”）
  if (cnAiPureOverseasSellRegex.IsMatch(norm)) return null;

  string strippedCompat = cnAiCompatMentionStripRegex.Replace(norm, " ");
  bool hasOverseasBrand = cnAiOverseasExcludeRegex.IsMatch(strippedCompat);
  for (int i = 0; i < CnAiCatalogByMatchPriority.Length; i++) {
   var spec = CnAiCatalogByMatchPriority[i];
   if (!spec.TitleGuard.IsMatch(norm)) continue;
   if (hasOverseasBrand && !spec.AllowOverseasModelMention) continue;
   return spec;
  }
  return null;
 }

 static int ClassifyBaseAccountOfferTier(string title, decimal price) {
  if (string.IsNullOrWhiteSpace(title) || price <= 0m || price > 260m) return 0;
  string norm = title.Normalize(NormalizationForm.FormKC);
  if (!baseAccountFastScanRegex.IsMatch(norm)) return 0;
  if (baseAccountRejectRegex.IsMatch(norm)) return 0;
  if (cnAiPureOverseasSellRegex.IsMatch(norm)) return 0;

  if (baseAccountGitHubRegex.IsMatch(norm)) {
   if (baseAccountGitHubDirectRegex.IsMatch(norm)) return 1;
   if (baseAccountCopilotStudentRegex.IsMatch(norm)) return 2;
  }
  if (baseAccountCopilotStudentRegex.IsMatch(norm)) return 2;
  if (baseAccountEnterpriseEmailRegex.IsMatch(norm)) return 3;
  return 0;
 }

 static void TryCollectBaseAccountCandidate(
  List<BaseAccountCandidate> basePool,
  HashSet<string> baseDedup,
  string title,
  string shop,
  string platform,
  string delivery,
  string term,
  decimal price,
  int? stock,
  bool auto,
  string rawWarranty,
  string url) {
  int tier = ClassifyBaseAccountOfferTier(title, price);
  if (tier <= 0) return;

  string cleanTitle = whitespaceCollapseRegex.Replace(title.Trim(), " ");
  if (cleanTitle.StartsWith("[开号底料]", StringComparison.Ordinal)) {
   cleanTitle = cleanTitle.Substring(6).Trim();
  }
  string taggedTitle = "[开号底料] " + cleanTitle;
  if (taggedTitle.Length > 150) taggedTitle = taggedTitle.Substring(0, 150);
  string cleanShop = string.IsNullOrWhiteSpace(shop) ? (string.IsNullOrWhiteSpace(platform) ? "卡网店铺" : platform) : whitespaceCollapseRegex.Replace(shop.Trim(), " ");
  string key = planStripRegex.Replace(cleanShop.ToLowerInvariant(), "") + "|" + planStripRegex.Replace(cleanTitle.ToLowerInvariant(), "") + "|" + price.ToString("0.00", CultureInfo.InvariantCulture);
  if (!baseDedup.Add(key)) return;

  string resolvedDelivery = !string.IsNullOrWhiteSpace(delivery) && delivery != "未分类" ? delivery : Delivery(cleanTitle, "github");
  if (resolvedDelivery == "未分类") resolvedDelivery = "开号底料";
  string resolvedTerm = !string.IsNullOrWhiteSpace(term) && term != "期限未明" ? term : Period(cleanTitle);
  int? safeStock = (stock.HasValue && stock.Value > 0) ? stock : null;

  basePool.Add(new BaseAccountCandidate {
   Tier = tier,
   Offer = new CnAiOffer {
    title = taggedTitle,
    shop = cleanShop,
    platform = string.IsNullOrWhiteSpace(platform) ? "卡网聚合" : platform.Trim(),
    delivery = resolvedDelivery,
    term = resolvedTerm,
    price = Math.Round(price, 2),
    stock = safeStock,
    auto = auto,
    warranty = FormatCnAiWarranty(rawWarranty, cleanTitle),
    url = SafeHttpsUrl(url, "https://ai.pricememo.cn/")
   }
  });
 }

 static bool TryAddCnAiOffer(
  Dictionary<string, List<CnAiOffer>> buckets,
  Dictionary<string, HashSet<string>> dedups,
  string title,
  string shop,
  string platform,
  string delivery,
  string term,
  decimal price,
  int? stock,
  bool auto,
  string rawWarranty,
  string url) {
  if (price <= 0m || string.IsNullOrWhiteSpace(title)) return false;
  var spec = MatchCnAiProductByTitleOnly(title);
  if (spec == null) return false;

  string cleanTitle = whitespaceCollapseRegex.Replace(title.Trim(), " ");
  if (cleanTitle.Length > 150) cleanTitle = cleanTitle.Substring(0, 150);
  string cleanShop = string.IsNullOrWhiteSpace(shop) ? (string.IsNullOrWhiteSpace(platform) ? "卡网店铺" : platform) : whitespaceCollapseRegex.Replace(shop.Trim(), " ");
  string key = planStripRegex.Replace(cleanShop.ToLowerInvariant(), "") + "|" + planStripRegex.Replace(cleanTitle.ToLowerInvariant(), "") + "|" + price.ToString("0.00", CultureInfo.InvariantCulture);

  HashSet<string> seen = dedups[spec.Id];
  if (!seen.Add(key)) return true;

  string resolvedDelivery = !string.IsNullOrWhiteSpace(delivery) && delivery != "未分类" ? delivery : Delivery(cleanTitle, spec.Id);
  if (resolvedDelivery == "未分类") resolvedDelivery = cleanTitle.IndexOf("API", StringComparison.OrdinalIgnoreCase) >= 0 || cleanTitle.IndexOf("token", StringComparison.OrdinalIgnoreCase) >= 0 ? "API 额度" : "现货";
  string resolvedTerm = !string.IsNullOrWhiteSpace(term) && term != "期限未明" ? term : Period(cleanTitle);
  int? safeStock = (stock.HasValue && stock.Value > 0) ? stock : null;

  buckets[spec.Id].Add(new CnAiOffer {
   title = cleanTitle,
   shop = cleanShop,
   platform = string.IsNullOrWhiteSpace(platform) ? "卡网聚合" : platform.Trim(),
   delivery = resolvedDelivery,
   term = resolvedTerm,
   price = Math.Round(price, 2),
   stock = safeStock,
   auto = auto,
   warranty = FormatCnAiWarranty(rawWarranty, cleanTitle),
   url = SafeHttpsUrl(url, spec.OfficialUrl)
  });
  return true;
 }

 static void AttachBaseAccountOffersToWorkbenches(
  Dictionary<string, List<CnAiOffer>> buckets,
  Dictionary<string, HashSet<string>> dedups,
  List<BaseAccountCandidate> basePool) {
  if (basePool == null || basePool.Count == 0) return;

  var selected = new List<CnAiOffer>(8);
  selected.AddRange(basePool.Where(c => c.Tier == 1).OrderBy(c => c.Offer.price).Take(4).Select(c => c.Offer));
  selected.AddRange(basePool.Where(c => c.Tier == 2).OrderBy(c => c.Offer.price).Take(2).Select(c => c.Offer));
  selected.AddRange(basePool.Where(c => c.Tier == 3).OrderBy(c => c.Offer.price).Take(2).Select(c => c.Offer));
  if (selected.Count == 0) return;

  for (int i = 0; i < BaseAccountWorkbenchIds.Length; i++) {
   string id = BaseAccountWorkbenchIds[i];
   List<CnAiOffer> bucket;
   HashSet<string> seen;
   if (!buckets.TryGetValue(id, out bucket) || !dedups.TryGetValue(id, out seen)) continue;
   for (int k = 0; k < selected.Count; k++) {
    var src = selected[k];
    string rawNoTag = src.title.StartsWith("[开号底料] ", StringComparison.Ordinal) ? src.title.Substring(7) : src.title;
    string key = planStripRegex.Replace((src.shop ?? "").ToLowerInvariant(), "") + "|" + planStripRegex.Replace(rawNoTag.ToLowerInvariant(), "") + "|" + src.price.ToString("0.00", CultureInfo.InvariantCulture);
    if (!seen.Add(key)) continue;
    bucket.Add(new CnAiOffer {
     title = src.title,
     shop = src.shop,
     platform = src.platform,
     delivery = src.delivery,
     term = src.term,
     price = src.price,
     stock = src.stock,
     auto = src.auto,
     warranty = src.warranty,
     url = src.url
    });
   }
  }
 }

 internal static async Task<string> BuildCnAiJsonAsync(HttpClient primary, HttpClient fallback, string marketsFilePath) {
  var buckets = new Dictionary<string, List<CnAiOffer>>(StringComparer.Ordinal);
  var dedups = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
  for (int i = 0; i < CnAiCatalog.Length; i++) {
   buckets[CnAiCatalog[i].Id] = new List<CnAiOffer>();
   dedups[CnAiCatalog[i].Id] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  }
  var basePool = new List<BaseAccountCandidate>();
  var baseDedup = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  var lockObj = new object();

  // 1. AICheap DeepSeek 实时现货
  var aiCheapTask = Task.Run(async () => {
   try {
    string raw = await FetchStringWithClientsAsync(primary, fallback, "https://aicheap.net/api/seller-offers?product=deepseek&page=1&page_size=50", 10000);
    var page = Codec().Deserialize<AiCheapPage>(raw);
    if (page == null || page.offers == null) return;
    lock (lockObj) {
     for (int i = 0; i < page.offers.Length; i++) {
      var o = page.offers[i];
      if (o == null) continue;
      string currency = (o.price_currency ?? "CNY").Trim().ToUpperInvariant();
      if (currency != "" && currency != "CNY") continue;
      if (string.Equals(o.stock_status, "out_of_stock", StringComparison.OrdinalIgnoreCase) || (o.stock_count.HasValue && o.stock_count.Value <= 0)) continue;
      decimal price = o.price.HasValue ? o.price.Value : o.price_amount.GetValueOrDefault();
      if (price <= 0m) continue;
      int? stk = (o.stock_count.HasValue && o.stock_count.Value > 0) ? o.stock_count : null;
      string rawWar = !string.IsNullOrWhiteSpace(o.warranty) ? o.warranty : (o.has_warranty == true ? "covered" : null);
      bool isAuto = o.auto_delivery.HasValue ? o.auto_delivery.Value : autoDeliveryRegex.IsMatch(o.title ?? "");
      bool matched = TryAddCnAiOffer(buckets, dedups, o.title, o.seller_name, "AICheap", Delivery(o.title, "deepseek"), Period(o.title), price, stk, isAuto, rawWar, o.source_url ?? "https://aicheap.net/deepseek");
      if (!matched) {
       TryCollectBaseAccountCandidate(basePool, baseDedup, o.title, o.seller_name, "AICheap", Delivery(o.title, "github"), Period(o.title), price, stk, isAuto, rawWar, o.source_url ?? "https://aicheap.net/");
      }
     }
    }
   } catch (Exception) { }
  });

  // 2. PriceMemo 实时关键词聚合（严格 Title-Only 品牌守卫，绝不匹配店铺名；放开分组索引限制并按单品 rep.stock_status == "in_stock" 精确验真）
  var priceMemoTask = Task.Run(async () => {
   using (var gate = new SemaphoreSlim(3, 3)) {
    var qTasks = new List<Task>(PriceMemoCnAiQueries.Length);
    for (int i = 0; i < PriceMemoCnAiQueries.Length; i++) {
     string kw = PriceMemoCnAiQueries[i];
     qTasks.Add(Task.Run(async () => {
      await gate.WaitAsync();
      try {
       string url = api + "catalog/groups?limit=40&q=" + Uri.EscapeDataString(kw);
       string raw = await FetchStringWithClientsAsync(primary, fallback, url, 10000);
       var page = Codec().Deserialize<PriceMemoCatalogPage>(raw);
       if (page == null || page.items == null) return;
       lock (lockObj) {
        for (int k = 0; k < page.items.Length; k++) {
         var g = page.items[k];
         if (g == null || g.representative == null) continue;
         var rep = g.representative;
         if (!string.Equals(rep.stock_status, "in_stock", StringComparison.OrdinalIgnoreCase)) continue;
         if (rep.stock_count.HasValue && rep.stock_count.Value <= 0) continue;
         string currency = (rep.currency ?? g.price_currency ?? "CNY").Trim().ToUpperInvariant();
         if (currency != "" && currency != "CNY") continue;
         string priceStr = !string.IsNullOrWhiteSpace(rep.price) ? rep.price : g.lowest_price;
         decimal price;
         if (!decimal.TryParse(priceStr, NumberStyles.Number, CultureInfo.InvariantCulture, out price) || price <= 0m) continue;
         string origTitle = !string.IsNullOrWhiteSpace(rep.original_name) ? rep.original_name : (g.product_name ?? "");
         string shop = !string.IsNullOrWhiteSpace(rep.shop_name) ? rep.shop_name : (rep.shop_token ?? "");
         string plat = !string.IsNullOrWhiteSpace(rep.source_platform_label) ? rep.source_platform_label : "PriceMemo";
         int? stk = (rep.stock_count.HasValue && rep.stock_count.Value > 0)
          ? rep.stock_count
          : (g.in_stock_count > 0 ? (int?)g.in_stock_count : null);
         bool isAuto = rep.auto_delivery.HasValue ? rep.auto_delivery.Value : autoDeliveryRegex.IsMatch(origTitle);
         string term = Period(origTitle);
         if (term == "期限未明" && !string.IsNullOrWhiteSpace(rep.service_period)) term = MapServicePeriod(rep.service_period);
         string delivery = DeliveryWithHint(origTitle, g.product_slug, rep.delivery_type);
         string offerUrl = !string.IsNullOrWhiteSpace(rep.source_url)
          ? rep.source_url
          : (!string.IsNullOrWhiteSpace(g.product_slug) ? ("https://ai.pricememo.cn/products/" + Uri.EscapeDataString(g.product_slug)) : "https://ai.pricememo.cn/");
         bool matched = TryAddCnAiOffer(buckets, dedups, origTitle, shop, plat, delivery, term, price, stk, isAuto, rep.warranty, offerUrl);
         if (!matched) {
          TryCollectBaseAccountCandidate(basePool, baseDedup, origTitle, shop, plat, delivery, term, price, stk, isAuto, rep.warranty, offerUrl);
         }
        }
       }
      } catch (Exception) {
      } finally {
       gate.Release();
      }
     }));
    }
    await Task.WhenAll(qTasks);
   }
  });

  // 3. 本地 markets-v1.json 流式低内存扫描（同步提取国产 AI 现货与 GitHub/Copilot/企业邮箱开号底料）
  var marketScanTask = Task.Run(() => ScanMarketsFileStreaming(marketsFilePath, rawObj =>
   cnAiFastTitleScanRegex.IsMatch(rawObj) || baseAccountFastScanRegex.IsMatch(rawObj)));

  await Task.WhenAll(aiCheapTask, priceMemoTask, marketScanTask);

  var marketRows = marketScanTask.Result;
  for (int i = 0; i < marketRows.Count; i++) {
   var row = marketRows[i];
   var q = row.Quote;
   if (q.stockNum == 0) continue;
   int? stk = q.stockNum > 0 ? (int?)q.stockNum : null;
   string offerUrl = SafeHttpsUrl(q.url, SafeHttpsUrl(row.BoardUrl, "https://ai.pricememo.cn/"));
   bool matched = TryAddCnAiOffer(buckets, dedups, q.title, q.shop, row.Site, q.delivery, q.term, q.price, stk, q.auto, q.warranty, offerUrl);
   if (!matched) {
    TryCollectBaseAccountCandidate(basePool, baseDedup, q.title, q.shop, row.Site, q.delivery, q.term, q.price, stk, q.auto, q.warranty, offerUrl);
   }
  }

  AttachBaseAccountOffersToWorkbenches(buckets, dedups, basePool);

  var products = new List<CnAiProduct>(CnAiCatalog.Length);
  for (int i = 0; i < CnAiCatalog.Length; i++) {
   var spec = CnAiCatalog[i];
   var offers = buckets[spec.Id]
    .OrderBy(o => o.title != null && o.title.StartsWith("[开号底料]", StringComparison.Ordinal) ? 1 : 0)
    .ThenBy(o => o.price)
    .Take(35)
    .ToList();
   decimal? lowest = offers.Count > 0 ? (decimal?)offers.Min(o => o.price) : null;
   products.Add(new CnAiProduct {
    id = spec.Id,
    name = spec.Name,
    vendor = spec.Vendor,
    category = spec.Category,
    isPool = spec.IsPool,
    modelCount = spec.ModelCount,
    banRisk = string.IsNullOrEmpty(spec.BanRisk) ? "low" : spec.BanRisk,
    loginMethod = spec.LoginMethod ?? "",
    accountTip = spec.AccountTip ?? "",
    smsZone = spec.SmsZone ?? "",
    officialUrl = spec.OfficialUrl,
    freeTier = spec.FreeTier,
    officialMonthly = spec.OfficialMonthly,
    officialPlanLabel = spec.OfficialPlanLabel,
    tiers = new List<CnAiTier>(spec.Tiers),
    kawangLowest = lowest,
    kawangCount = offers.Count,
    relayKey = spec.RelayKey,
    tags = new List<string>(spec.Tags),
    offers = offers
   });
  }

  var payload = new CnAiPayload {
   updated_at = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
   products = products
  };
  return await Task.Run(() => Codec().Serialize(payload));
 }

 async Task SyncSmsPricesAsync() {
  try {
   string raw = await BuildSmsPricesJsonAsync(http, directFeeds, marketFile);
   if (IsDisposed) return;
   if (!IsLikelyValidJson(raw)) throw new InvalidDataException();
   SaveLiveCache("sms-prices.json", raw);
  } catch (Exception) {
   lock (liveCacheSync) { data["sms-prices.jsonState"] = "error"; }
  }
 }

 async Task SyncCnAiAsync() {
  try {
   string raw = await BuildCnAiJsonAsync(http, directFeeds, marketFile);
   if (IsDisposed) return;
   if (!IsLikelyValidJson(raw)) throw new InvalidDataException();
   SaveLiveCache("cn-ai.json", raw);
  } catch (Exception) {
   lock (liveCacheSync) { data["cn-ai.jsonState"] = "error"; }
  }
 }
}
