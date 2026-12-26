using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows.Forms;

partial class PriceMemoLive {
 public class Quote {
  public string title, shop, term, delivery, product, stock, url;
  public decimal price;
  public bool auto;
  public string warranty;
  public string access;
  public string login;
  public string channel;
  public int stockNum;
  public bool trusted;
  public bool ephemeral;
 }
 public class Board { public string site, url, stamp, error, partial; public int pages, expected; public List<Quote> rows = new List<Quote>(); }

 sealed class PlatformSourceConfig {
  public string Site { get; set; }
  public string Platform { get; set; }
  public string WebPlatform { get; set; }
  public int MaxPages { get; set; }
  public bool PreferAllCatalog { get; set; }
 }

 static readonly string[] brands = {
  "CardNav",
  "OpenPrice",
  "PriceAI",
  "AICheap",
  "链动小铺",
  "云猫寄售",
  "16688卡网",
  "卡密小店",
  "独立发卡站",
  "异次元发卡",
  "独角数卡"
 };

 static readonly string[] openPriceRoots = {
  "https://cardnav.xyz/market/category/",
  "https://www.openprice.cc/card-products/"
 };

 static readonly string[] aiCheapProducts = {
  "chatgpt",
  "claude",
  "gemini",
  "kiro",
  "grok",
  "muse",
  "deepseek",
  "telegram",
  "gmail"
 };

 static readonly PlatformSourceConfig[] priceMemoPlatforms = {
  new PlatformSourceConfig { Site = "链动小铺", Platform = "ldxp", MaxPages = 6 },
  new PlatformSourceConfig { Site = "云猫寄售", Platform = "yunmao", MaxPages = 5 },
  new PlatformSourceConfig { Site = "16688卡网", Platform = "16688", MaxPages = 5 },
  new PlatformSourceConfig { Site = "卡密小店", Platform = "kmdian", MaxPages = 4 },
  new PlatformSourceConfig { Site = "独立发卡站", Platform = "schema_org", WebPlatform = "independent", MaxPages = 4, PreferAllCatalog = true },
  new PlatformSourceConfig { Site = "异次元发卡", Platform = "acg_faka", MaxPages = 4, PreferAllCatalog = true },
  new PlatformSourceConfig { Site = "独角数卡", Platform = "dujiao_next", MaxPages = 3, PreferAllCatalog = true }
 };

 const int PriceAiRollingBatchSize = 10;

 static readonly string[] priceAiPrioritySlugs = {
  "gpt-plus", "claude-pro", "gemini-pro", "gpt-pro-200", "gpt-team",
  "claude-max-5x", "claude-max-20x", "gemini-ultra-5x", "gemini-ultra-20x",
  "grok-super", "supergrok-heavy", "cursor-pro", "kiro-pro", "gpt-pro-100", "gpt-pro-500"
 };

 static readonly string[] openPricePrioritySlugs = {
  "chatgpt-plus-recharge",
  "chatgpt-plus-finished-product",
  "claude-pro-recharge",
  "claude-pro-finished-product",
  "gemini-pro-recharge",
  "gemini-pro-finished-product",
  "chatgpt-team",
  "chatgpt-pro-20x-recharge",
  "chatgpt-pro-5x-recharge",
  "claude-max-20x-recharge",
  "claude-max-5x-recharge",
  "grok-super",
  "cursor",
  "kiro-pro",
  "chatgpt-pro-20x-finished-product",
  "gemini-ultra-20x-finished-product"
 };

 static readonly string[] priceMemoHotOfferSlugs = {
  "chatgpt-plus",
  "claude-pro",
  "gemini-pro",
  "chatgpt-pro-200",
  "grok-super",
  "cursor-pro"
 };

 const int OpenPriceApiBlockedCategoryCap = 12;
 const int OpenPriceCategoryDelayMs = 1500;
 const int PriceMemoPlatformSupplementThreshold = 80;
 const int PriceMemoPlatformHotFallbackThreshold = 40;

 static readonly TimeSpan MarketSnapshotTtl = TimeSpan.FromHours(24);
 static readonly TimeSpan MarketRegexTimeout = TimeSpan.FromMilliseconds(500);
 static readonly TimeSpan MarketHtmlRegexTimeout = TimeSpan.FromMilliseconds(1500);
 static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
 static readonly object marketFileSync = new object();
 static readonly object marketLogSync = new object();
 const int MaxMarketLogBytes = 200 * 1024;
 const int KeepMarketLogBytes = 100 * 1024;
 const int MaxConcurrentMarketCrawls = 4;

 static readonly Regex marketRow = new Regex(@"<tr\b[^>]*>(.*?)</tr>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled, MarketHtmlRegexTimeout);
 static readonly Regex marketCell = new Regex(@"<td\b[^>]*>(.*?)</td>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled, MarketHtmlRegexTimeout);
 static readonly Regex challengeTitleRegex = new Regex(@"<title[^>]*>\s*(?:Just a moment\.\.\.|Attention Required!\s*\|\s*Cloudflare|请稍候\.\.\.|One more step)\s*</title>", RegexOptions.IgnoreCase | RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex priceAiSameShopRegex = new Regex(@"<small\b[^>]*class=""[^""]*cx-same[^""]*""[^>]*>.*?</small>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex priceAiTermTagRegex = new Regex(@"<em\b[^>]*>(.*?)</em>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex digitsRegex = new Regex(@"\d+", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex apiTempRegex = new Regex(@"(?i)(?:临时|测试号|体验号|24\s*[h小时]\s*有效)", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex firstAnchorRegex = new Regex(@"<a\b[^>]*>(.*?)</a>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex periodStripWarrantyRegex = new Regex(@"(?:双?质保|双保(?!险)|首登保|售后|保修|包赔|包补|保号|保)\s*(?:期|订|订阅|封号|首登录?[和及与]?)?\s*\d+\s*个?[天日月年]|\d+\s*个?[天日月年]\s*(?:内)?\s*(?:双?质保|双保(?!险)|售后|保修|包赔|包补|保号)|\d{4}年", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex periodCalendarYearRegex = new Regex(@"\d{4}年", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex periodYearRegex = new Regex("年卡|年付|一年|包年", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex periodQuarterRegex = new Regex("季卡|季付|三个月", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex periodNumericRegex = new Regex(@"(?i)(?<!\d)(\d{1,3})\s*(?:个)?(月|天|日|年|days?|months?)", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex periodMonthRegex = new Regex("月卡|月付|包月|一个月|一月", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex periodWeekRegex = new Regex("周卡|周付|包周|一周", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex periodDayRegex = new Regex(@"(?<!非|不|绝非|拒绝|远离|告别)(?:日卡|日抛)|单日|一天", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex outOfStockTextRegex = new Regex("缺货|无货|售罄|下架|库存\\s*0(?![0-9])|^0$", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex htmlTagRegex = new Regex("<[^>]+>", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex cnyPriceRegex = new Regex(@"[¥￥]\s*([0-9]+(?:\.[0-9]+)?)", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex sameNameTailRegex = new Regex(@"同名报价.*$", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex whitespaceCollapseRegex = new Regex(@"\s+", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex deliverySlugAccountRegex = new Regex("(finished-product|account)$", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex deliveryCardKeyRegex = new Regex(@"(?i)(?<!非|不)(?:卡密|兑换码|激活码|礼品卡|\bCDK\b)", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex deliveryTrialRegex = new Regex(@"(?<!非|不)(?:限卡冲|限卡充|未到期|仅限|半价|资格号|试用|体验号|日抛|抽奖|新号限定|优惠资格|学生认证资格|首月优惠资格)", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex deliverySharedRegex = new Regex(@"(?<!非|不|拒绝|绝非|严禁)(?:共享|拼车|合租|车位|家庭组|邀请上车|拉人|拼团)", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex deliveryStrongAccountRegex = new Regex(@"成品号|成品账号|成品帐号|成品账户|独享号|独享账号|独享帐号|独享账户|独立号|独立账号|独立帐号|一人一号|直登|现号|现货号|已接码|已接马|账密|帐密|自带邮箱|送邮箱|带原邮|原邮", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex deliveryStrongRechargeRegex = new Regex(@"(?<!非|不|无法|不可|禁止|勿拍|无需)(?:充自己|充您|自备号|自己账号|自己帐号|原有账号|直充|代充|帮充|官网代付|代付|代开|续费直充)", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex deliveryExcludeRechargeRegex = new Regex(@"(?<!非|不|无法|不可)(?:充自己|充您|自备号|自己账号|自己帐号|代充|直充)", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex deliveryWeakAccountRegex = new Regex(@"成品|独享", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex deliveryWeakRechargeRegex = new Regex(@"(?<!非|不|无法|不可|禁止|勿拍)(?:充值|续费)", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex planStripRegex = new Regex(@"[\s\p{P}|]+", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex codeWordRegex = new Regex(@"(?<![a-z])code(?![a-z])", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex tgWordRegex = new Regex(@"(?<![a-z])tg(?![a-z])", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex nonGptPlusBrandRegex = new Regex(@"google\s*one|youtube|spotify|netflix|adobe|canva|figma|duolingo|deepl|apple|office|microsoft|poe|suno|manus", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex grokObfuscatedRegex = new Regex(
  @"(?i)(?<![a-z])(?:gr[o0][\s。._/-]*k|gork|super\s*gr[o0]k?|gr[o0]\s+(?:plus|super|heavy|ultra|premium|pro)|x\s*ai(?=\s*(?:super|plus|heavy|ultra|会员|月卡|订阅|pro)))",
  RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex freeOrBaseAccountGuardRegex = new Regex(
  @"(?i)(?:不带\s*(?:pro|plus|ultra|会员|订阅)|不含\s*(?:pro|plus|ultra|会员|订阅)|(?<!需|须|仅限|限|赠)无会员|未开通(?!验证)|反重力(?:资格)?[白普]号|(?<![a-z])g\s*free(?![a-z])|free\s*(?:普号|白号|成品号|账号)|可升级\s*(?:plus|pro)|升\s*plus\s*专用|(?<!需|须|仅限|限|赠)半价资格号|非成品\s*plus|不是\s*成品\s*plus|适合订阅\s*(?:ultra|utral|pro))",
  RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex activePaidSubExemptRegex = new Regex(
  @"(?i)(?:已开通|已含|含\s*1\s*个月|含一个月|三个月会员|官方直充|官方卡充|充值开通)",
  RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex compareOrUsageClauseRegex = new Regex(
  @"(?i)(?:【[^】]*平替】|可以用来注册[^\s|｜,，。]*|支持\s*gr[o0]k?\s*bot[、,/]\s*cursor|能用\s*claude\s*模型|赠\s*gr[o0]k)",
  RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex pureSmsProductRegex = new Regex(
  @"(?i)(?:自助接[码马]|长效接[码马]|包成功接[码马]|接[码马]专用|实卡接[码马]|短信接[码马]|一次性(?:兑换码)?[^\r\n]{0,40}?接[码马])",
  RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex pureVccProductRegex = new Regex(
  @"(?i)(?:(?:0|1|2|5|10)\s*刀卡(?!密)|虚拟(?:信用)?卡|万事达\s*\d{6}|visa\s*\d+刀|(?<![a-z])vcc(?![a-z]))",
  RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex rechargeMethodExcludeRegex = new Regex(
  @"(?i)(?:代充|直充|直冲|卡充|卡冲|卡付代充|官网充值|官充)",
  RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex githubBaseAccountRegex = new Regex(
  @"(?i)(?:github\s*(?:\d+号)?(?:新注册|成品|独享|白号)?账号|github\s*新号)",
  RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex gpProTierRegex = new Regex(
  @"(?i)(?<![a-z])(?:(?:gp|g)\s*pro\s*(?:(?:100|200|500)(?![0-9])|(?:10x|20x|5x)(?![a-z0-9]))|pro\s*(?:(?:100|200|500)(?![0-9])|(?:10x|5x)(?![a-z0-9])))",
  RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex tier500Regex = new Regex(@"(?i)(?<![0-9])(?:500(?![0-9])|50x(?![a-z0-9]))", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex tier200StrictRegex = new Regex(@"(?i)(?:pro\s*200(?![0-9])|(?:pro|codex)\s*20x(?![a-z0-9]))", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex tier200NumRegex = new Regex(@"(?<![0-9])200(?![0-9])", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex tier100StrictRegex = new Regex(@"(?i)(?:pro\s*100(?![0-9])|pro\s*(?:10x|5x)(?![a-z0-9])|(?<![0-9])(?:100(?![0-9])|(?:10x|5x)(?![a-z0-9])))", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex tier20xRegex = new Regex(@"(?i)(?<![0-9])20x(?![a-z0-9])", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex claude20xRegex = new Regex(@"(?i)(?:(?<![0-9])20x(?![a-z0-9])|x20(?![0-9])|max\s*20(?![0-9]))", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex claude5xRegex = new Regex(@"(?i)(?:(?<![0-9])5x(?![a-z0-9])|x5(?![0-9])|max\s*5(?![0-9]))", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex claudeUltraRegex = new Regex(@"(?i)(?<![a-z])ultra(?![a-z])", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex teamSeatAliasRegex = new Regex(@"(?i)(?:(?<![a-z])team\s*(?:[125]x|席位|车位|商业版|团队版)|团队版|商业版)", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex slugSuffixRegex = new Regex("-(finished-product|recharge|account)$", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex snapshotReuseRegex = new Regex(@"\A沿用上次有效快照\s*\((.*)\)\z", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex priceAiSubSlugRegex = new Regex(@"href=""/subscriptions/([a-z0-9-]+)""", RegexOptions.IgnoreCase | RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex nextFlightPushRegex = new Regex(@"self\.__next_f\.push\(\[1,(""(?:[^""\\]|\\.)*"")\]\)", RegexOptions.Compiled, MarketHtmlRegexTimeout);
 static readonly Regex initialProductIdRegex = new Regex("\"initialProduct\":\\{\"id\":\"([a-z0-9-]+)\"", RegexOptions.Compiled, MarketRegexTimeout);

 static readonly Regex aiOrSubscriptionGuard = new Regex(
  @"(?i)(?:plus|codex|chatgpt|\bgpt\b|gpt-?[345o]|openai|claude|gemini|cursor|grok|kiro|sora|midjourney|perplexity|windsurf|copilot|manus|suno|runway|poe|lovable|augment|work\s*buddy|code\s*buddy|商汤|小浣熊|(?<![a-z])raccoon(?![a-z])|sensetime|(?<![a-z])qoder(?![a-z])|(?<![a-z])zcode(?![a-z])|(?<![a-z0-9])z\.ai(?![a-z0-9])|codearts|(?<![a-z])opencode(?![a-z])|金山灵犀|wps\s*灵犀|书生|端砚|浦语|internlm|(?<![a-z])marvis(?![a-z])|马维斯|autoclaw|autoglm|(?<![a-z])loomy(?![a-z])|iflycode|deepseek|kling|可灵|minimax|海螺|即梦|jimeng|dreamina|智谱|清言|(?<![a-z])glm(?:-?[345](?:\.\d)?)?(?![a-z])|(?<![a-z])kimi(?![a-z])|千问|通义|(?<![a-z])qwen(?![a-z])|豆包|硅基流动|(?<![a-z])trae(?![a-z])|wps\s*ai|文心一言|notion|telegram|youtube|spotify|netflix|adobe|canva|figma|duolingo|deepl|office\s*365|microsoft\s*365|google\s*(?:one|ai)|antigravity|(?<![a-z])muse(?:ai|pro|plus|max|会员|月卡|年卡|成品|代充|账号|帐号|(?![a-z]))|(?<![a-z])pro(?![a-z])|(?<![a-z])max(?![a-z])|(?<![a-z])ultra(?![a-z])|(?<![a-z])team(?![a-z])|(?<![a-z])business(?![a-z])|(?<![a-z])premium(?![a-z])|会员|订阅|月卡|季卡|年卡|月付|季付|年付|代充|直充|团队版|商业版)",
  RegexOptions.Compiled, MarketRegexTimeout);

 static readonly Regex cnPlanSmsSignalRegex = new Regex(@"(?i)(?<!已|未|没|免|送|带|包|需|不带|不含)(?:接[码马玛🐎🐴]|接ma|短信验证|手机验证|代接|验证码)", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex cnPlanAccountSignalRegex = new Regex(@"(?i)(?:成品号|成品账号|独享号|代充|直充|月卡|年卡|季卡|周卡|会员|套餐|订阅|积分|车位|团队版|\btoken\b|额度|\bapi\b)", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex cnPlanOverseasGuardRegex = new Regex(@"(?i)(?:chatgpt|gpt\s*plus|g\s*plus|g皮t|claude\s*pro|gemini\s*pro|team\s*车位)", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex cnWorkBuddyBrandRegex = new Regex(@"(?i)work\s*buddy|code\s*buddy", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex cnRaccoonBrandRegex = new Regex(@"(?i)商汤|小浣熊|(?<![a-z])raccoon(?![a-z])|sensetime", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex cnQoderBrandRegex = new Regex(@"(?i)(?<![a-z])qoder(?![a-z])|通义灵码", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex cnZCodeBrandRegex = new Regex(@"(?i)(?<![a-z])zcode(?![a-z])|(?<![a-z0-9])z\.ai(?![a-z0-9])", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex cnCodeArtsBrandRegex = new Regex(@"(?i)codearts|华为云.*(?:ai|代码|盘古)|盘古.*大模型", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex cnOpenCodeBrandRegex = new Regex(@"(?i)(?<![a-z])opencode(?![a-z])", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex cnKlingBrandRegex = new Regex(@"(?i)(?<![a-z])kling(?![a-z])|可灵", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex cnMiniMaxBrandRegex = new Regex(@"(?i)(?<![a-z])minimax(?![a-z])|海螺\s*ai|海螺视频|(?<![a-z])hailuo(?![a-z])", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex cnJimengBrandRegex = new Regex(@"(?i)即梦|(?<![a-z])jimeng(?![a-z])|(?<![a-z])dreamina(?![a-z])", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex cnGlmBrandRegex = new Regex(@"(?i)(?<![a-z])glm(?:-?[345](?:\.\d)?)?(?![a-z])|智谱|清言|(?<![a-z])zhipu(?![a-z])|bigmodel", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex cnKimiBrandRegex = new Regex(@"(?i)(?<![a-z])kimi(?![a-z])|moonshot|月之暗面", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex cnQwenBrandRegex = new Regex(@"(?i)通义千问|阿里云百炼|(?<![a-z])qwen(?![a-z])|千问", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex cnDoubaoBrandRegex = new Regex(@"(?i)豆包|(?<![a-z])doubao(?![a-z])|火山方舟", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex cnWpsAiBrandRegex = new Regex(@"(?i)wps\s*(?:ai|灵犀|大会员|超级会员|pro会员)|金山灵犀", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex cnSiliconFlowBrandRegex = new Regex(@"(?i)硅基流动|siliconflow", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex cnTraeBrandRegex = new Regex(@"(?i)(?<![a-z])trae(?![a-z])", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex cnWenxinBrandRegex = new Regex(@"(?i)文心一言|文心大模型|(?<![a-z])ernie(?![a-z])", RegexOptions.Compiled, MarketRegexTimeout);

 static readonly Regex museBrandRegex = new Regex(
  @"(?i)(?<![a-z])muse(?:ai|pro|plus|max|会员|月卡|年卡|成品|代充|账号|帐号|(?![a-z]))",
  RegexOptions.Compiled, MarketRegexTimeout);

 static readonly Regex proWordRegex = new Regex(@"(?i)(?<![a-z])pro(?![a-z])", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex goWordRegex = new Regex(@"(?i)(?<![a-z])go(?![a-z])", RegexOptions.Compiled, MarketRegexTimeout);
 static readonly Regex plusWordRegex = new Regex(@"(?i)(?<![a-z])plus(?![a-z])", RegexOptions.Compiled, MarketRegexTimeout);

 static readonly Regex ephemeralSafe24hRegex = new Regex(
  @"(?i)(?:(?:双?质保|首登质保|首登保|售后|保修|包赔|包补|保换|换货|保)\s*(?:订阅|封号|期)?\s*(?:24|48)\s*(?:h|小时)|(?:24|48)\s*(?:h|小时)\s*(?:内)?\s*(?:质保|包赔|包补|换货|售后|全?自动|自助|秒发|秒充|发卡|发货|交付|到账|卡密|充值|代充|直充|在线|客服|接单|不间断|营业|随时)|(?:cdk|卡密)\s*(?:24|48)\s*(?:h|小时)|(?:0?\d|1\d|2[0-4]):00\s*[-~到至]\s*(?:24|23):00)",
  RegexOptions.Compiled, MarketRegexTimeout);

 static readonly Regex ephemeralNonNegRegex = new Regex(
  @"(?i)(?:非|不|绝非|拒绝|远离|告别)日抛",
  RegexOptions.Compiled, MarketRegexTimeout);

 static readonly Regex ephemeralExplicitRegex = new Regex(
  @"(?i)(?<!非|不|绝非|拒绝|远离|告别)(?:日抛(?:号|成品|产品|账号|帐号)?|周抛|天卡|日卡|小时卡|一次性(?:号|账号|帐号|成品|API|接[码马])|临时(?:号|账号|帐号|API|体验|邮箱|接[码马]|用)|短期(?:号|体验|测试|API)|体验号|测试号|接[码马]专用|接[码马]服务|实卡接[码马]|(?:24|48)\s*(?:h|小时)\s*(?:卡|号|体验|临时|有效|到期|日抛|短期|成品|账号|帐号|API)|(?:可用|有效|有效期|限时|仅限)\s*(?:24|48)\s*(?:h|小时)|(?:1|2)\s*(?:天|日)\s*(?:卡|体验|日抛|短期|临时))",
  RegexOptions.Compiled, MarketRegexTimeout);

 static readonly Regex warrantyNegClauseRegex = new Regex(
  @"(?i)(?:封号|被封|违规|滥用|掉号|掉订阅|订阅|翻车|改密|自己改[^\s,，。|｜)）】\]]*)?\s*(?:不质保|无质保|不保修|不售后|无售后|不包赔|不包补|不保号|不保|免质保|零质保|无任何质保)(?:订阅|封号|售后|翻车|掉线)?|售出不退|不退不换",
  RegexOptions.Compiled, MarketRegexTimeout);

 static readonly Regex warrantyShortExplicitRegex = new Regex(
  @"(?i)(?:(?:双保(?!险)|双?质保|质保订阅|订阅质保|售后|保修|包赔|包补|保号|保)\s*(?:期|订|订阅|封号|首登录?)?\s*(?:(?<!\d)(?:[1-9]|1[0-4])\s*[天日]|(?:一|两|二|三|四|五|六|七|半)\s*(?:天|日|周)|(?<!\d)(?:\d+|一|两|二|三|半)\s*(?:小时|h|分钟|分)(?!\s*(?:全?自动|自助|秒发|秒充|发卡|发货|交付|到账|充值|代充|直充|在线|客服|接单|营业)))|(?:(?<!\d)(?:[1-9]|1[0-4])\s*[天日]|(?:一|两|二|三|四|五|六|七|半)\s*(?:天|日|周)|(?<!\d)(?:\d+|一|两|二|三|半)\s*(?:小时|h|分钟|分))\s*(?:内)?\s*(?:双保(?!险)|双?质保|质保|包赔|包补|售后|保号|保换|保))",
  RegexOptions.Compiled, MarketRegexTimeout);

 static readonly Regex warrantyLongDurationRegex = new Regex(
  @"(?i)(?:(?:双保(?!险)|双?质保|全程质保|质保全程|质保订阅|订阅质保|封号也?质保|售后|保修|包赔|包补|保号|保)\s*(?:期|订|订阅|封号|首登录?[和及与]?(?:订阅)?)?\s*(?:(?:1[5-9]|[2-9]\d|\d{3,}|十五|二十[一二三四五六七八九]?|三十一?)\s*[天日]|(?:[1-9]\d*|一|两|二|三|六|半|整)\s*(?:个?月|年))|(?:(?:1[5-9]|[2-9]\d|\d{3,}|十五|二十[一二三四五六七八九]?|三十一?)\s*[天日]|(?:[1-9]\d*|一|两|二|三|六|半|整)\s*(?:个?月|年))\s*(?:内)?\s*(?:双保(?!险)|双?质保|全程质保|质保|订阅质保|包赔|包补|售后|保号|全保|保(?![存留护密证管]))(?!\s*(?:期|订|订阅|封号|首登录?)?\s*(?:(?<!\d)(?:[1-9]|1[0-4])\s*[天日]|(?:一|两|二|三|四|五|六|七|半)\s*(?:天|日|周)|(?<!\d)(?:\d+|一|两|二|三|半)\s*(?:小时|h|分钟|分))))",
  RegexOptions.Compiled, MarketRegexTimeout);

 static readonly Regex warrantyLongPhraseRegex = new Regex(
  @"(?i)(?:全程(?:双)?质保|质保全程|全程包赔|全程包补|全程售后|终身质保|永久质保|封号包赔|封号包补|封号也质保|质保封号|掉线包补|掉线包赔|掉订阅包补|掉号包补|翻车包赔|翻车包补|质保订阅|订阅质保|质保首订阅|质保掉订阅|(?<!不|无|免|零)保订阅|带官方账单质保|同步官方售后|售后同步官方|双质保|双保(?!险))",
  RegexOptions.Compiled, MarketRegexTimeout);

 static readonly Regex warrantyLongStrongPhraseRegex = new Regex(
  @"(?i)(?:(?:全程(?:双)?质保|质保全程|全程包赔|全程包补|全程售后)(?!\s*(?:期|订|订阅|封号)?\s*(?:(?<!\d)(?:[1-9]|1[0-4])\s*[天日]|(?:一|两|二|三|四|五|六|七|半)\s*(?:天|日|周)|(?<!\d)(?:\d+|一|两|二|三|半)\s*(?:小时|h|分钟|分)))|终身质保|永久质保|同步官方售后|售后同步官方)",
  RegexOptions.Compiled, MarketRegexTimeout);

 static readonly Regex warrantyScopedExclusionRegex = new Regex(
  @"(?i)(?:封号|被封|违规|滥用|掉号|掉订阅|翻车|降智|限流|超期|改密|自己改[^\s,，。|｜)）】\]]*)\s*(?:不质保|无质保|无售后|不售后|不包赔|不保修|不保号|不保)|(?:不质保|无售后|不售后|不包赔)\s*(?:封号|被封|掉订阅|掉号|订阅|降智|限流|必过|风控|违规|滥用|超期|翻车)",
  RegexOptions.Compiled, MarketRegexTimeout);

 static readonly Regex warrantyBlanketNoneRegex = new Regex(
  @"(?i)(?<!非|绝非|并非)(?:无质保|不质保|无任何质保|免质保|零质保|无售后|不售后|不包赔|售出不退|不退不换|首登后无(?:质保|售后)|下号后?无(?:质保|售后))",
  RegexOptions.Compiled, MarketRegexTimeout);

 static readonly Regex warrantyCoveredRegex = new Regex(
  @"(?i)(?:首登质保|质保首登|仅首登|仅保首登|只保首登|保首登|首登保|首登包赔|包首登|首登\s*\d+\s*(?:h|小时)|只售后登不上|可申请售后退款|售后退款|RT\s*质保|带RT质保|质保换货|退款质保|质保期内|有质保|质保|包赔|包补|售后保障)",
  RegexOptions.Compiled, MarketRegexTimeout);

 static readonly Regex manualDeliveryRegex = new Regex(
  @"(?i)(?<!非|不)(?:人工发货|手动发货|手工发货|人工代充|手动代充|人工代开|手动代开|联系客服下单|联系客服咨询下单|下单后联系客服|拍前联系客服|需联系客服|人工客服处理|客服发货)",
  RegexOptions.Compiled, MarketRegexTimeout);

 static readonly Regex autoDeliveryRegex = new Regex(
  @"(?i)(?:自动发货|自动发卡|全自动|自助充值|自助卡密|自助\s*CDK|自助兑换|自助发卡|自助邀请|自助开通|自助上车|自助卡充|24\s*[h小时]\s*(?:全?自动|自助|秒发|秒充|发卡|发货|卡密)|秒发|秒充|秒到|自动秒发|自动卡密|自动充值|拍下自动|即买即用|CDK\s*自助|自动提卡|卡密可囤)",
  RegexOptions.Compiled, MarketRegexTimeout);

 static readonly Regex sharedAccessRegex = new Regex(
  @"(?i)(?<!非|不|绝非|拒绝|严禁|无)(?:合租|共享|拼车|镜像池|镜像站|号池|多人共用|多人共享|多人合租|车位|拼团|家庭组共享|共享号|拼车号|公共号)",
  RegexOptions.Compiled, MarketRegexTimeout);

 static readonly Regex exclusiveAccessRegex = new Regex(
  @"(?i)(?:独享|个人号|个人独享|个人账号|个人帐号|1人1号|一人一号|1号1卡|一号一卡|一卡一充|一卡一付|一卡一绑|独立号|独立账号|独立帐号|独立卡密|独立成品|直充自己|直冲自己|充自己号?|充值自己|充您|充个人|自己账号|自己帐号|原有账号|自备号|官方代充|官方直充|官方直冲|官网直充|官网直冲|官网代充|正价代充|正规代充|正价直充|官方充值|官方正规|官充|官冲|卡充|卡冲|官网代付|个人直充|个人代充|自助卡充|卡密直充|卡付代充)",
  RegexOptions.Compiled, MarketRegexTimeout);

 static readonly Regex smsNeededRegex = new Regex(
  @"(?i)(?:未接[码马玛🐎🐴]|未接手机|未接\s*phone|未接\s*codex|(?<![已])未接(?=\s|$|[|｜,，、/()（）【】])|没接[码马玛🐎🐴]|codex\s*没接|未绑手机|未过手机|需接[码马玛🐎🐴]|需要(?:手机)?接[码马玛🐎🐴]|需号主|号主配合|配合验证|需联系[^\s,，。|｜]*验证|不带邮箱|无邮箱|自行接[码马]|自备接[码马]|需自备手机|需绑手机|需验证手机)",
  RegexOptions.Compiled, MarketRegexTimeout);

 static readonly Regex loginReadyRegex = new Regex(
  @"(?i)(?:直登|直接登录|直接用|免接[码马玛🐎🐴]|免扫码|免验证|免手机|免K成品|免k成品|已过手机|已过验证|已接[码马玛🐎🐴]|codex\s*已接|codex\s*已绑|codex\s*已验证|已验证号码|(?<![未没不])已接(?=\s|$|[|｜,，、/()（）【】])|带\s*2fa|2fa\s*发货|账密\s*[+&、\-/]*\s*2fa|张密\s*2fa|2fa认证|带原邮|自带邮箱|送邮箱|含原邮|带邮箱|原邮|带取件)",
  RegexOptions.Compiled, MarketRegexTimeout);

 static readonly Regex lowRegionChannelRegex = new Regex(
  @"(?i)(?:(?<![a-z])upi(?![a-z])|印区|印度|尼区|尼日利亚|菲区|菲律宾|土区|土耳其|越卡|越南|巴基斯坦|阿根廷|埃及|智利|巴西|印尼|印度尼西亚|(?<![a-z])(?:gcash|gopay|pix)(?![a-z]))",
  RegexOptions.Compiled, MarketRegexTimeout);

 static readonly Regex officialChannelRegex = new Regex(
  @"(?i)(?:官方直充|官方直冲|官网直充|官网直冲|官方代充|官网代充|官方充值|官方正规|正价卡|正价代充|正价直充|官网正价|官方正价|官充|官冲|美卡|美区|美国实卡|欧美区|app\s*store|苹果内购|ios\s*渠道|ios\s*官方|苹果渠道|苹果正价|带官方账单|带账单|官方账单|有账单|(?<![a-z])stripe(?![a-z]))",
  RegexOptions.Compiled, MarketRegexTimeout);

 static readonly Regex reputableHintRegex = new Regex(
  @"(?i)(?:自营|已售\s*\d+[+wW万千百]?|严选|精选|源头|官方认证|众选|老店|金牌|旗舰|可开票|带官方账单|官方账单)",
  RegexOptions.Compiled, MarketRegexTimeout);

 static readonly Regex stockZeroRegex = new Regex(
  @"^(?:0|无货|缺货|售罄|已售罄|下架|暂无库存|库存\s*0)$",
  RegexOptions.Compiled, MarketRegexTimeout);

 static readonly Regex stockInRegex = new Regex(
  @"(?i)(?:有货|现货|充足|少量|在售|in_stock|ample|low)",
  RegexOptions.Compiled, MarketRegexTimeout);

 static readonly Regex stockUnknownRegex = new Regex(
  @"(?i)(?:未注明|未知|unknown|--|-)",
  RegexOptions.Compiled, MarketRegexTimeout);

 static int ParseStockNum(string stock, int? nativeStockCount, string nativeStockStatus) {
  if (nativeStockCount.HasValue && nativeStockCount.Value > 0) return nativeStockCount.Value;
  string s = (stock ?? "").Normalize(NormalizationForm.FormKC).Trim();
  if (!string.IsNullOrEmpty(s)) {
   if (stockZeroRegex.IsMatch(s)) return 0;
   var m = digitsRegex.Match(s);
   int parsed;
   if (m.Success && int.TryParse(m.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed)) {
    return parsed;
   }
   if (stockInRegex.IsMatch(s)) return 1;
   if (stockUnknownRegex.IsMatch(s)) return -1;
  }
  string nst = (nativeStockStatus ?? "").Trim().ToLowerInvariant();
  if (nativeStockCount.HasValue && nativeStockCount.Value == 0) {
   if (nst == "out_of_stock" || nst == "sold_out") return 0;
  }
  if (nst == "out_of_stock" || nst == "sold_out") return 0;
  if (nst == "in_stock" || nst == "ample" || nst == "low") return 1;
  return -1;
 }

 static string MapNativeWarranty(string nativeWarranty) {
  string nw = (nativeWarranty ?? "").Trim().ToLowerInvariant();
  if (nw == "" || nw == "unknown") return "";
  if (nw == "long" || nw == "subscription_term" || nw == "full" || nw == "lifetime"
   || nw == "fifteen_days" || nw == "twenty_eight_days" || nw == "thirty_days"
   || nw == "one_month" || nw == "three_months" || nw == "six_months" || nw == "one_year") {
   return "long";
  }
  if (nw == "covered" || nw == "first_login" || nw == "one_hour" || nw == "one_day"
   || nw == "three_days" || nw == "seven_days" || nw == "short" || nw == "true") {
   return "covered";
  }
  if (nw == "none" || nw == "false") return "none";
  return "";
 }

 public static Quote EnrichQuote(
  Quote q,
  string extraHint = "",
  bool? nativeAuto = null,
  string nativeWarranty = null,
  bool? nativeTrusted = null,
  string[] tags = null,
  string[] riskFlags = null,
  string[] useScenarios = null,
  string nativeDeliveryType = null,
  int? nativeStockCount = null,
  string nativeStockStatus = null) {
  if (q == null) return null;

  string titleText = (q.title ?? "").Normalize(NormalizationForm.FormKC);
  string hintText = (extraHint ?? "").Normalize(NormalizationForm.FormKC);
  string tagsText = (tags != null && tags.Length > 0)
   ? string.Join(" ", tags.Where(t => !string.IsNullOrEmpty(t))).Normalize(NormalizationForm.FormKC)
   : "";
  string riskText = (riskFlags != null && riskFlags.Length > 0)
   ? string.Join(" ", riskFlags.Where(t => !string.IsNullOrEmpty(t))).Normalize(NormalizationForm.FormKC)
   : "";
  string combined = string.Join(" ", new[] { titleText, hintText, tagsText }.Where(s => !string.IsNullOrWhiteSpace(s)));
  string shopText = (q.shop ?? "").Normalize(NormalizationForm.FormKC);
  string deliveryText = (q.delivery ?? "").Trim();
  string dt = (nativeDeliveryType ?? "").Trim().ToLowerInvariant();

  // 1. stockNum
  q.stockNum = ParseStockNum(q.stock, nativeStockCount, nativeStockStatus);

  // 2. warranty: "long" | "covered" | "none"
  string nativeW = MapNativeWarranty(nativeWarranty);
  string cleanedWarranty = warrantyNegClauseRegex.Replace(combined, " ");
  string textW = "none";
  if (warrantyLongDurationRegex.IsMatch(cleanedWarranty)) {
   textW = "long";
  } else if (warrantyLongPhraseRegex.IsMatch(cleanedWarranty)) {
   if (!warrantyShortExplicitRegex.IsMatch(cleanedWarranty) || warrantyLongStrongPhraseRegex.IsMatch(cleanedWarranty)) {
    textW = "long";
   } else {
    textW = "covered";
   }
  } else if (warrantyShortExplicitRegex.IsMatch(cleanedWarranty) || warrantyCoveredRegex.IsMatch(cleanedWarranty)) {
   textW = "covered";
  }

  string withoutScopedExcl = warrantyScopedExclusionRegex.Replace(titleText, " ");
  bool hasBlanketNoWarranty = warrantyBlanketNoneRegex.IsMatch(withoutScopedExcl);

  if (hasBlanketNoWarranty && textW != "long") {
   q.warranty = "none";
  } else if (nativeW == "long") {
   if (warrantyShortExplicitRegex.IsMatch(cleanedWarranty)
    && !warrantyLongDurationRegex.IsMatch(cleanedWarranty)
    && !warrantyLongStrongPhraseRegex.IsMatch(cleanedWarranty)) {
    q.warranty = "covered";
   } else {
    q.warranty = "long";
   }
  } else if (nativeW == "none") {
   q.warranty = textW != "none" ? textW : "none";
  } else if (nativeW == "covered") {
   q.warranty = textW == "long" && riskText.IndexOf("仅首登", StringComparison.Ordinal) < 0 ? "long" : "covered";
  } else {
   if (textW == "none" && riskText.IndexOf("仅首登", StringComparison.Ordinal) >= 0) q.warranty = "covered";
   else q.warranty = textW;
  }

  // 3. ephemeral (exempt 24h warranty / 24h auto-delivery / non-ephemeral / long-warranty subscription)
  string strippedEphemeral = ephemeralSafe24hRegex.Replace(combined, " ");
  bool hasNonEphemeralGuard = ephemeralNonNegRegex.IsMatch(combined);
  bool riskEphemeral = !hasNonEphemeralGuard
   && q.warranty != "long"
   && dt != "subscription_recharge"
   && (riskText.IndexOf("日抛", StringComparison.Ordinal) >= 0 || riskText.IndexOf("体验", StringComparison.Ordinal) >= 0);
  bool apiOnlyTemp = useScenarios != null
   && useScenarios.Length > 0
   && useScenarios.All(u => string.Equals(u, "api", StringComparison.OrdinalIgnoreCase))
   && q.warranty != "long"
   && apiTempRegex.IsMatch(strippedEphemeral);
  q.ephemeral = dt == "verification_service"
   || ephemeralExplicitRegex.IsMatch(strippedEphemeral)
   || riskEphemeral
   || apiOnlyTemp;

  // 4. auto
  if (nativeAuto.HasValue) {
   q.auto = nativeAuto.Value;
  } else {
   bool isManual = manualDeliveryRegex.IsMatch(combined);
   q.auto = !isManual && autoDeliveryRegex.IsMatch(combined);
  }

  // 5. access: "exclusive" | "shared" | ""
  if (deliveryText == "共享"
   || dt == "shared_pool" || dt == "shared" || dt == "family" || dt == "team_seat"
   || sharedAccessRegex.IsMatch(combined)) {
   q.access = "shared";
  } else if (exclusiveAccessRegex.IsMatch(combined)) {
   q.access = "exclusive";
  } else if (riskText.IndexOf("共享", StringComparison.Ordinal) >= 0) {
   q.access = "shared";
  } else {
   q.access = "";
  }

  // 6. login: "ready" | "sms_needed" | ""
  if (smsNeededRegex.IsMatch(combined)) {
   q.login = "sms_needed";
  } else if (loginReadyRegex.IsMatch(combined)) {
   q.login = "ready";
  } else {
   q.login = "";
  }

  // 7. channel: "official" | "low_region" | ""
  if (lowRegionChannelRegex.IsMatch(combined)) {
   q.channel = "low_region";
  } else if (officialChannelRegex.IsMatch(combined)) {
   q.channel = "official";
  } else {
   q.channel = "";
  }

  // 8. trusted
  if (nativeTrusted.HasValue) {
   q.trusted = nativeTrusted.Value;
  } else {
   bool hasReputableSignal = q.warranty != "none"
    || q.stockNum >= 3
    || reputableHintRegex.IsMatch(combined)
    || reputableHintRegex.IsMatch(shopText);
   q.trusted = q.price >= 1m && !q.ephemeral && hasReputableSignal;
  }

  return q;
 }

 public static List<Board> EnrichBoards(List<Board> boards) {
  if (boards == null) return new List<Board>();
  foreach (var b in boards) {
   if (b == null || b.rows == null) continue;
   foreach (var q in b.rows) {
    if (q == null) continue;
    if (q.warranty == null || q.access == null || q.login == null || q.channel == null) {
     EnrichQuote(q);
    } else {
     if (q.stockNum == 0 && !string.IsNullOrEmpty(q.stock)) {
      int parsed = ParseStockNum(q.stock, null, null);
      if (parsed != 0) q.stockNum = parsed;
     }
     if (q.warranty != "none") {
      string nt = (q.title ?? "").Normalize(NormalizationForm.FormKC);
      string cleaned = warrantyNegClauseRegex.Replace(nt, " ");
      bool isLongText = warrantyLongDurationRegex.IsMatch(cleaned)
       || (warrantyLongPhraseRegex.IsMatch(cleaned) && (!warrantyShortExplicitRegex.IsMatch(cleaned) || warrantyLongStrongPhraseRegex.IsMatch(cleaned)));
      if (!isLongText && warrantyBlanketNoneRegex.IsMatch(warrantyScopedExclusionRegex.Replace(nt, " "))) {
       q.warranty = "none";
      }
     }
    }
   }
  }
  return boards;
 }

 public static List<Board> ReEnrichAllBoards(List<Board> boards) {
  if (boards == null) return new List<Board>();
  foreach (var b in boards) {
   if (b == null || b.rows == null) continue;
   bool hasNativePlatformMeta = b.site == "AICheap" || priceMemoPlatforms.Any(p => string.Equals(p.Site, b.site, StringComparison.OrdinalIgnoreCase));
   foreach (var q in b.rows) {
    if (q == null) continue;
    string prevWarranty = hasNativePlatformMeta ? q.warranty : null;
    bool? prevAuto = hasNativePlatformMeta ? (bool?)q.auto : null;
    int? prevStock = q.stockNum > 0 ? (int?)q.stockNum : null;
    EnrichQuote(q, "", prevAuto, prevWarranty, null, null, null, null, null, prevStock, null);
   }
  }
  return boards;
 }

 static string FirstAnchor(string cell) { return Plain(firstAnchorRegex.Match(cell).Groups[1].Value).Trim(); }

 internal static string Period(string t) {
  string raw = (t ?? "").Normalize(NormalizationForm.FormKC);
  string stripped = periodStripWarrantyRegex.Replace(raw, "");
  string primary = ExtractPeriodCore(stripped, 1);
  if (primary != "期限未明") return primary;
  string fallbackSource = periodCalendarYearRegex.Replace(raw, "");
  return ExtractPeriodCore(fallbackSource, 15);
 }

 static string ExtractPeriodCore(string text, int minDays) {
  if (string.IsNullOrWhiteSpace(text)) return "期限未明";
  if (periodYearRegex.IsMatch(text)) return "12 个月";
  if (periodQuarterRegex.IsMatch(text)) return "3 个月";
  var matches = periodNumericRegex.Matches(text);
  for (int i = 0; i < matches.Count; i++) {
   var m = matches[i];
   int n;
   if (!int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) continue;
   string unit = m.Groups[2].Value.ToLowerInvariant();
   if (n == 0 || n > 365 || (unit == "年" && n > 3) || ((unit == "月" || unit.StartsWith("m")) && n > 36)) continue;
   if (unit == "年") return (12 * n) + " 个月";
   if (unit == "月" || unit.StartsWith("m")) return n + " 个月";
   if (n >= minDays) return n + " 天";
  }
  if (periodMonthRegex.IsMatch(text)) return "1 个月";
  if (minDays <= 7 && periodWeekRegex.IsMatch(text)) return "7 天";
  if (minDays <= 1 && periodDayRegex.IsMatch(text)) return "1 天";
  return "期限未明";
 }

 static string MapServicePeriod(string servicePeriod) {
  string sp = (servicePeriod ?? "").Trim().ToLowerInvariant();
  if (sp == "" || sp == "unknown") return "期限未明";
  if (sp == "1m" || sp == "month" || sp == "monthly" || sp == "30d" || sp == "one_month") return "1 个月";
  if (sp == "3m" || sp == "quarter" || sp == "quarterly" || sp == "three_months") return "3 个月";
  if (sp == "6m" || sp == "half_year" || sp == "six_months") return "6 个月";
  if (sp == "1y" || sp == "12m" || sp == "year" || sp == "yearly" || sp == "annual" || sp == "one_year") return "12 个月";
  if (sp == "1d" || sp == "day" || sp == "daily" || sp == "one_day") return "1 天";
  if (sp == "7d" || sp == "week" || sp == "weekly" || sp == "one_week") return "7 天";
  if (sp == "15d" || sp == "fifteen_days") return "15 天";
  return Period(sp);
 }

 static List<Quote> ReadQuotes(string html, int site, int index) {
  var result = new List<Quote>();
  foreach (Match m in marketRow.Matches(html)) {
   var cells = marketCell.Matches(m.Groups[1].Value).Cast<Match>().Select(v => v.Groups[1].Value).ToArray();
   if (cells.Length < (site == 0 ? 6 : 7)) continue;
   string title = site == 0 ? FirstAnchor(cells[0]) : sameNameTailRegex.Replace(Plain(cells[2]), "").Trim();
   string shop = FirstAnchor(cells[site == 0 ? 4 : 1]);
   var stock = Plain(cells[site == 0 ? 2 : 0]).Trim();
   if (title.Length < 2 || shop.Length < 1 || outOfStockTextRegex.IsMatch(stock)) continue;
   string raw = System.Net.WebUtility.HtmlDecode(htmlTagRegex.Replace(cells[site == 0 ? 1 : 3], " ")).Replace(",", "");
   var match = cnyPriceRegex.Match(raw); decimal price;
   if (!match.Success || !decimal.TryParse(match.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out price) || price <= 0) continue;
   string delivery = Delivery(title, "market");
   var count = digitsRegex.Match(stock);
   result.Add(EnrichQuote(new Quote { product = NormalizeCrossSiteProduct("market", title), delivery = delivery, term = Period(title), shop = shop, title = title, stock = count.Success ? count.Value : "未注明", price = price }));
  }
  return result;
 }

 static List<Quote> ReadPriceAiClubQuotes(string html, string slug) {
  var result = new List<Quote>();
  string currentShop = "";
  var dedup = new HashSet<string>(StringComparer.Ordinal);
  foreach (Match m in marketRow.Matches(html)) {
   var cells = marketCell.Matches(m.Groups[1].Value).Cast<Match>().Select(v => v.Groups[1].Value).ToArray();
   if (cells.Length < 4) continue;
   string statusText = Plain(cells[0]).Trim();
   string shopCell = cells[1];
   string shopName = FirstAnchor(shopCell);
   if (string.IsNullOrEmpty(shopName)) {
    string fallbackShop = Plain(shopCell).Trim();
    if (!string.IsNullOrEmpty(fallbackShop)) shopName = fallbackShop.Split('\n')[0].Trim();
   }
   if (!string.IsNullOrEmpty(shopName)) currentShop = shopName;
   if (string.IsNullOrEmpty(currentShop)) continue;
   if (outOfStockTextRegex.IsMatch(statusText)) continue;

   string titleCell = priceAiSameShopRegex.Replace(cells[2], "");
   string emHint = string.Join(" ", priceAiTermTagRegex.Matches(titleCell).Cast<Match>().Select(em => Plain(em.Groups[1].Value).Trim()).Where(s => s.Length > 0));
   titleCell = priceAiTermTagRegex.Replace(titleCell, " ");
   string title = whitespaceCollapseRegex.Replace(Plain(titleCell), " ").Trim();
   if (title.Length < 2) continue;

   string rawPrice = System.Net.WebUtility.HtmlDecode(htmlTagRegex.Replace(cells[3], " ")).Replace(",", "");
   var match = cnyPriceRegex.Match(rawPrice);
   decimal price;
   if (!match.Success || !decimal.TryParse(match.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out price) || price <= 0) continue;

   string key = currentShop + "|" + title + "|" + price.ToString(CultureInfo.InvariantCulture);
   if (!dedup.Add(key)) continue;

   var count = digitsRegex.Match(statusText);
   string normalizedProduct = NormalizeCrossSiteProduct(slug, title);
   string term = Period(title);
   if (term == "期限未明" && !string.IsNullOrEmpty(emHint)) term = Period(emHint);
   string deliv = Delivery(title, slug);
   if (deliv == "未分类" && !string.IsNullOrEmpty(emHint)) deliv = Delivery(emHint, slug);
   result.Add(EnrichQuote(new Quote {
    product = normalizedProduct,
    delivery = deliv,
    term = term,
    shop = currentShop,
    title = title,
    stock = count.Success ? count.Value : "有货",
    price = price
   }, emHint));
  }
  return result;
 }

 Timer marketClock = new Timer { Interval = 3600000 };
 bool marketBusy, marketOpen;
 DateTime lastFetch = DateTime.MinValue;
 DateTime verifiedMarketFileUtc = DateTime.MinValue;
 DateTime lastSentMarketFileUtc = DateTime.MinValue;
 DateTime inFlightMarketFileUtc = DateTime.MinValue;
 object inFlightMarketView;
 bool inFlightMarketBusy;
 bool marketSendInFlight;
 string marketFile { get { return Path.Combine(dir, "cache", "markets-v1.json"); } }

 static string StripBomAndTrim(string raw) {
  if (string.IsNullOrEmpty(raw)) return "";
  return raw.TrimStart('\uFEFF').Trim();
 }

 internal static void WriteMarketFileAtomic(string path, string content) {
  string dirPath = Path.GetDirectoryName(path);
  if (!string.IsNullOrEmpty(dirPath)) Directory.CreateDirectory(dirPath);
  string tmp = path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
  lock (marketFileSync) {
   try {
    File.WriteAllText(tmp, content ?? "", Utf8NoBom);
    if (File.Exists(path)) File.Replace(tmp, path, null);
    else File.Move(tmp, path);
   } finally {
    try {
     if (File.Exists(tmp)) File.Delete(tmp);
    } catch (Exception) { }
   }
  }
 }

 List<Board> LoadBoards() {
  try {
   string rawJson = null;
   lock (marketFileSync) {
    if (File.Exists(marketFile)) rawJson = File.ReadAllText(marketFile, Encoding.UTF8);
   }
   if (!string.IsNullOrEmpty(rawJson)) {
    var boards = Codec().Deserialize<List<Board>>(StripBomAndTrim(rawJson)) ?? new List<Board>();
    return EnrichBoards(boards);
   }
  } catch (Exception) { }
  return new List<Board>();
 }

 internal static bool IsMarketsFileHealthy(string path) {
  try {
   lock (marketFileSync) {
    var info = new FileInfo(path);
    if (!info.Exists || info.Length < 2) return false;
    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) {
     int headLen = (int)Math.Min(256, fs.Length);
     byte[] head = new byte[headLen];
     int nHead = fs.Read(head, 0, headLen);
     int s = 0;
     if (nHead >= 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF) s = 3;
     while (s < nHead && (head[s] == ' ' || head[s] == '\t' || head[s] == '\r' || head[s] == '\n')) s++;
     if (s >= nHead || head[s] != (byte)'[') return false;

     int tailLen = (int)Math.Min(256, fs.Length);
     fs.Seek(-tailLen, SeekOrigin.End);
     byte[] tail = new byte[tailLen];
     int nTail = fs.Read(tail, 0, tailLen);
     int e = nTail - 1;
     while (e >= 0 && (tail[e] == ' ' || tail[e] == '\t' || tail[e] == '\r' || tail[e] == '\n')) e--;
     if (e < 0 || tail[e] != (byte)']') return false;

     fs.Seek(0, SeekOrigin.Begin);
     using (var sr = new StreamReader(fs, Encoding.UTF8, true)) {
      string text = sr.ReadToEnd();
      return text.IndexOf("\"独立发卡站\"", StringComparison.Ordinal) >= 0
       && text.IndexOf("\"异次元发卡\"", StringComparison.Ordinal) >= 0
       && text.IndexOf("\"独角数卡\"", StringComparison.Ordinal) >= 0;
     }
    }
   }
  } catch (Exception) {
   return false;
  }
 }

 internal static bool IsRawMarketJsonVerified(string rawJson) {
  if (string.IsNullOrWhiteSpace(rawJson)) return false;
  string trimmed = StripBomAndTrim(rawJson);
  if (trimmed.Length < 2 || trimmed[0] != '[' || trimmed[trimmed.Length - 1] != ']') return false;
  if (trimmed == "[]") return true;
  if (trimmed.IndexOf("\"title\":", StringComparison.Ordinal) < 0) return true;
  return trimmed.IndexOf("\"stockNum\":", StringComparison.Ordinal) >= 0
   && trimmed.IndexOf("\"warranty\":", StringComparison.Ordinal) >= 0
   && trimmed.IndexOf("\"access\":", StringComparison.Ordinal) >= 0;
 }

 internal static string BuildMarketsMessageJson(string rawBoardsJson, bool busy) {
  string boards = StripBomAndTrim(rawBoardsJson);
  if (string.IsNullOrEmpty(boards)) {
   boards = "[]";
  }
  string busyLit = busy ? "true" : "false";
  var sb = new StringBuilder(boards.Length + 48);
  sb.Append("{\"markets\":");
  sb.Append(boards);
  sb.Append(",\"marketBusy\":");
  sb.Append(busyLit);
  sb.Append('}');
  return sb.ToString();
 }

 internal static string BuildMarketsPayloadFromFile(string path, bool busy, ref DateTime verifiedUtc, out DateTime fileUtc) {
  fileUtc = DateTime.MinValue;
  try {
   DateTime currentUtc;
   string rawJson;
   lock (marketFileSync) {
    if (string.IsNullOrEmpty(path) || !File.Exists(path)) {
     return BuildMarketsMessageJson("[]", busy);
    }
    currentUtc = File.GetLastWriteTimeUtc(path);
    rawJson = File.ReadAllText(path, Encoding.UTF8);
   }
   string candidate = StripBomAndTrim(rawJson);
   if (verifiedUtc != DateTime.MinValue && verifiedUtc == currentUtc) {
    if (candidate.Length >= 2 && candidate[0] == '[' && candidate[candidate.Length - 1] == ']') {
     fileUtc = currentUtc;
     return BuildMarketsMessageJson(candidate, busy);
    }
   }
   if (IsRawMarketJsonVerified(candidate)) {
    verifiedUtc = currentUtc;
    fileUtc = currentUtc;
    return BuildMarketsMessageJson(candidate, busy);
   }
   var boards = Codec().Deserialize<List<Board>>(candidate) ?? new List<Board>();
   EnrichBoards(boards);
   string enrichedJson = Codec().Serialize(boards);
   try {
    WriteMarketFileAtomic(path, enrichedJson);
    lock (marketFileSync) {
     currentUtc = File.GetLastWriteTimeUtc(path);
    }
    verifiedUtc = currentUtc;
   } catch (Exception) { }
   fileUtc = currentUtc;
   return BuildMarketsMessageJson(enrichedJson, busy);
  } catch (Exception) {
   return BuildMarketsMessageJson("[]", busy);
  }
 }

 void SendMarketBusyOnly() {
  try {
   if (!marketOpen || !CanPost) return;
   view.CoreWebView2.PostWebMessageAsJson(marketBusy ? "{\"marketBusy\":true}" : "{\"marketBusy\":false}");
  } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.Message); }
 }

 async void SendBoards(bool force = false) {
  bool startedFlight = false;
  try {
   var source = view;
   if (!marketOpen || !CanPost || source == null) return;
   bool busy = marketBusy;
   string filePath = marketFile;
   DateTime currentWriteUtc = File.Exists(filePath) ? File.GetLastWriteTimeUtc(filePath) : DateTime.MinValue;
   if (!force && lastSentMarketFileUtc != DateTime.MinValue && currentWriteUtc != DateTime.MinValue && lastSentMarketFileUtc == currentWriteUtc) {
    SendMarketBusyOnly();
    return;
   }
   if (marketSendInFlight && inFlightMarketView == source && currentWriteUtc != DateTime.MinValue && inFlightMarketFileUtc == currentWriteUtc && inFlightMarketBusy == busy) {
    return;
   }
   marketSendInFlight = true;
   inFlightMarketFileUtc = currentWriteUtc;
   inFlightMarketView = source;
   inFlightMarketBusy = busy;
   startedFlight = true;
   DateTime prevVerified = verifiedMarketFileUtc;
   var result = await Task.Run(() => {
    DateTime ver = prevVerified;
    DateTime fileUtc;
    string payload = BuildMarketsPayloadFromFile(filePath, busy, ref ver, out fileUtc);
    return new Tuple<string, DateTime, DateTime>(payload, ver, fileUtc);
   });
   if (result.Item2 != DateTime.MinValue) verifiedMarketFileUtc = result.Item2;
   if (!IsDisposed && source == view && marketOpen && CanPost) {
    view.CoreWebView2.PostWebMessageAsJson(result.Item1);
    if (result.Item3 != DateTime.MinValue) lastSentMarketFileUtc = result.Item3;
    if (busy != marketBusy) SendMarketBusyOnly();
   }
  } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.Message); }
  finally {
   if (startedFlight) {
    marketSendInFlight = false;
    inFlightMarketView = null;
   }
  }
 }

 internal static void AppendBoundedLog(string logPath, string line, int maxBytes, int keepBytes) {
  lock (marketLogSync) {
   string tmp = null;
   try {
    string dirPath = Path.GetDirectoryName(logPath);
    if (!string.IsNullOrEmpty(dirPath)) Directory.CreateDirectory(dirPath);
    File.AppendAllText(logPath, line, Utf8NoBom);
    var info = new FileInfo(logPath);
    if (info.Exists && info.Length > maxBytes) {
     byte[] tail;
     using (var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) {
      int readLen = (int)Math.Min(Math.Max(1024, keepBytes), fs.Length);
      fs.Seek(-readLen, SeekOrigin.End);
      tail = new byte[readLen];
      int offset = 0;
      while (offset < readLen) {
       int n = fs.Read(tail, offset, readLen - offset);
       if (n <= 0) break;
       offset += n;
      }
      if (offset < readLen) Array.Resize(ref tail, offset);
     }
     int start = 0;
     for (int i = 0; i < tail.Length; i++) {
      if (tail[i] == (byte)'\n') { start = i + 1; break; }
     }
     tmp = logPath + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
     using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None)) {
      if (start < tail.Length) fs.Write(tail, start, tail.Length - start);
     }
     File.Replace(tmp, logPath, null);
    }
   } catch (Exception) {
   } finally {
    if (!string.IsNullOrEmpty(tmp)) {
     try {
      if (File.Exists(tmp)) File.Delete(tmp);
     } catch (Exception) { }
    }
   }
  }
 }

 internal static string Delivery(string title, string slug) {
  string raw = (title ?? "").Normalize(NormalizationForm.FormKC);
  string s = slug ?? "";
  string delivery = s.EndsWith("-recharge") ? "代充" : deliverySlugAccountRegex.IsMatch(s) ? "成品号" : "未分类";

  if (deliveryCardKeyRegex.IsMatch(raw))
   return "卡密";
  if (deliveryTrialRegex.IsMatch(raw))
   return "限资格 / 试用";
  if (deliverySharedRegex.IsMatch(raw))
   return "共享";

  bool strongAccount = deliveryStrongAccountRegex.IsMatch(raw);
  bool strongRecharge = deliveryStrongRechargeRegex.IsMatch(raw);
  bool weakAccount = deliveryWeakAccountRegex.IsMatch(raw);
  bool weakRecharge = deliveryWeakRechargeRegex.IsMatch(raw);

  if (strongAccount && !deliveryExcludeRechargeRegex.IsMatch(raw)) {
   delivery = "成品号";
  } else if (strongRecharge) {
   delivery = "代充";
  } else if (strongAccount || weakAccount) {
   delivery = "成品号";
  } else if (weakRecharge) {
   delivery = "代充";
  }
  return delivery;
 }

 static string DeliveryWithHint(string title, string slug, string deliveryType) {
  string inferred = Delivery(title, slug);
  if (inferred != "未分类") return inferred;
  string dt = (deliveryType ?? "").Trim().ToLowerInvariant();
  if (dt == "finished_account" || dt == "account") return "成品号";
  if (dt == "subscription_recharge" || dt == "recharge" || dt == "topup" || dt == "direct_recharge") return "代充";
  if (dt == "card_code" || dt == "cdk" || dt == "card_key" || dt == "redeem_code" || dt == "gift_card") return "卡密";
  if (dt == "shared_pool" || dt == "shared" || dt == "family" || dt == "team_seat") return "共享";
  if (dt == "trial_account" || dt == "semi_finished_account") return "限资格 / 试用";
  return inferred;
 }

 static string CanonicalizeProductKey(string product) {
  if (string.IsNullOrWhiteSpace(product)) return product;
  string low = product.Trim().ToLowerInvariant();
  if (low == "virtual card") return "vcc";
  if (low == "email icloud") return "icloud";
  if (low == "chatgpt pro 20x") return "chatgpt pro 200";
  if (low == "chatgpt pro 5x") return "chatgpt pro 100";
  if (low == "verification" || low.StartsWith("verification ", StringComparison.Ordinal)) return "phone verification";
  return product;
 }

 internal static string NormalizeCrossSiteProduct(string slug, string title) {
  string byTitle = Plan("market", title);
  if (byTitle != "CardNav · 其他商品") {
   string canonTitle = CanonicalizeProductKey(byTitle);
   if (canonTitle == "claude max" && !string.IsNullOrEmpty(slug)) {
    string combinedMax = ((slug ?? "").Replace("-", " ") + " " + (title ?? "")).Trim();
    string byCombinedMax = CanonicalizeProductKey(Plan("market", combinedMax));
    if (byCombinedMax.StartsWith("claude max ", StringComparison.Ordinal)) return byCombinedMax;
   }
   return canonTitle;
  }
  string combined = ((slug ?? "").Replace("-", " ") + " " + (title ?? "")).Trim();
  string byCombined = Plan("market", combined);
  if (byCombined != "CardNav · 其他商品") return CanonicalizeProductKey(byCombined);
  return CanonicalizeProductKey(Plan(slug, title));
 }

 internal static string Plan(string slug, string title) {
  if (slug == "market") {
   string rawLower = (title ?? "").Normalize(NormalizationForm.FormKC).ToLowerInvariant();
   string coreLower = compareOrUsageClauseRegex.Replace(rawLower, " ");
   string t = planStripRegex.Replace(coreLower, "");

   // 0a. 纯手机接码 / 纯虚拟卡 / GitHub 基础账号优先归类，防止被适用平台名截胡
   if (pureSmsProductRegex.IsMatch(coreLower)) return "phone verification";
   if (pureVccProductRegex.IsMatch(coreLower) && !rechargeMethodExcludeRegex.IsMatch(coreLower)) return "vcc";
   if (githubBaseAccountRegex.IsMatch(coreLower) && !t.Contains("copilot")) return "github account";

   // 0b. 优先识别国产 AI 品牌及多模型编程工作台（排除纯接码/验证码单及明确海外订阅串类，防止可灵/海螺/WorkBuddy等落入其他分类）
   bool isPureSmsVerif = cnPlanSmsSignalRegex.IsMatch(coreLower) && !cnPlanAccountSignalRegex.IsMatch(coreLower);
   if (!isPureSmsVerif) {
    if (cnWorkBuddyBrandRegex.IsMatch(coreLower)) return "WorkBuddy";
    if (cnRaccoonBrandRegex.IsMatch(coreLower)) return "商汤小浣熊";
    if (cnQoderBrandRegex.IsMatch(coreLower) && !cnPlanOverseasGuardRegex.IsMatch(coreLower)) return "Qoder CN";
    if (cnZCodeBrandRegex.IsMatch(coreLower) && !cnPlanOverseasGuardRegex.IsMatch(coreLower)) return "ZCode / Z.ai";
    if (cnCodeArtsBrandRegex.IsMatch(coreLower)) return "华为云 CodeArts";
    if (cnOpenCodeBrandRegex.IsMatch(coreLower) && !cnPlanOverseasGuardRegex.IsMatch(coreLower)) return "OpenCode";
    if (cnKlingBrandRegex.IsMatch(coreLower)) return "Kling 可灵";
    if (cnMiniMaxBrandRegex.IsMatch(coreLower)) return "MiniMax 海螺";
    if (cnJimengBrandRegex.IsMatch(coreLower)) return "即梦 AI";
    if (t.Contains("deepseek") && !cnPlanOverseasGuardRegex.IsMatch(coreLower)) return "DeepSeek";
    if (cnGlmBrandRegex.IsMatch(coreLower) && !cnPlanOverseasGuardRegex.IsMatch(coreLower)) return "智谱 GLM";
    if (cnKimiBrandRegex.IsMatch(coreLower) && !cnPlanOverseasGuardRegex.IsMatch(coreLower)) return "Kimi";
    if (cnQwenBrandRegex.IsMatch(coreLower) && !cnPlanOverseasGuardRegex.IsMatch(coreLower)) return "通义千问";
    if (cnDoubaoBrandRegex.IsMatch(coreLower) && !cnPlanOverseasGuardRegex.IsMatch(coreLower)) return "豆包";
    if (cnWpsAiBrandRegex.IsMatch(coreLower)) return "WPS AI";
    if (cnSiliconFlowBrandRegex.IsMatch(coreLower)) return "硅基流动";
    if (cnTraeBrandRegex.IsMatch(coreLower)) return "Trae AI";
    if (cnWenxinBrandRegex.IsMatch(coreLower)) return "文心一言";
   }

   bool isFreeOrBaseAccount = freeOrBaseAccountGuardRegex.IsMatch(coreLower)
    && !activePaidSubExemptRegex.IsMatch(coreLower);

   // 1. 优先识别核心 AI / 开发订阅主体，防止附带 gmail/outlook/appleid 说明时被误归类为邮箱
   if (t.Contains("claude")) {
    bool isClaudeProMulti = proWordRegex.IsMatch(coreLower) || t.Contains("claudepro");
    if (t.Contains("max") || (!isClaudeProMulti && (claude20xRegex.IsMatch(coreLower) || claude5xRegex.IsMatch(coreLower) || claudeUltraRegex.IsMatch(coreLower)))) {
     if (!isClaudeProMulti && claude20xRegex.IsMatch(coreLower)) return "claude max 20x";
     if (!isClaudeProMulti && claude5xRegex.IsMatch(coreLower)) return "claude max 5x";
     if (!isClaudeProMulti && claudeUltraRegex.IsMatch(coreLower)) return "claude max 20x";
     if (t.Contains("max") && !isClaudeProMulti) return "claude max";
    }
    if (t.Contains("team")) {
     if (t.Contains("premium")) return "claude team premium";
     if (t.Contains("standard")) return "claude team standard";
     return "claude team";
    }
    if (isClaudeProMulti) return "Claude Pro";
    if (t.Contains("claudecode") || codeWordRegex.IsMatch(coreLower)) return "claude code";
    return "Claude";
   }

   if (t.Contains("gemini")) {
    if (t.Contains("ultra") && !isFreeOrBaseAccount) {
     if (t.Contains("20x")) return "gemini ultra 20x";
     if (t.Contains("5x")) return "gemini ultra 5x";
     return "gemini ultra";
    }
    if ((proWordRegex.IsMatch(coreLower) || t.Contains("geminipro")) && !isFreeOrBaseAccount) return "Gemini Pro";
    if (t.Contains("plus") && !isFreeOrBaseAccount) return "gemini plus";
    return "Gemini";
   }

   bool isGpProAlias = gpProTierRegex.IsMatch(coreLower);
   bool isGptBrand = isGpProAlias || t.Contains("gpt") || t.Contains("openai") || t.Contains("gplus") || t.Contains("codex") || t.Contains("sora");
   if (isGptBrand) {
    bool isProTier = isGpProAlias || t.Contains("chatgptpro") || t.Contains("gptpro") || t.Contains("pro20x") || t.Contains("pro10x") || t.Contains("pro5x") || t.Contains("pro500") || t.Contains("pro200") || t.Contains("pro100") || proWordRegex.IsMatch(coreLower);
    if (isProTier) {
     if (tier500Regex.IsMatch(coreLower)) return "chatgpt pro 500";
     if (tier200StrictRegex.IsMatch(coreLower) || (tier200NumRegex.IsMatch(coreLower) && !tier100StrictRegex.IsMatch(coreLower))) return "chatgpt pro 200";
     if (tier100StrictRegex.IsMatch(coreLower)) return "chatgpt pro 100";
     if (tier20xRegex.IsMatch(coreLower) || tier200NumRegex.IsMatch(coreLower)) return "chatgpt pro 200";
     return "chatgpt pro";
    }
    if (t.Contains("team") || t.Contains("business") || t.Contains("团队版") || t.Contains("商业版")) return "chatgpt team";
    if (t.Contains("plus") || t.Contains("gplus")) return isFreeOrBaseAccount ? "ChatGPT" : "ChatGPT Plus";
    if (t.Contains("chatgptgo") || goWordRegex.IsMatch(coreLower)) return "chatgpt go";
    if (t.Contains("codex")) return "ChatGPT Codex";
    return "ChatGPT";
   }

   // Grok（含谐音/拆字/xAI）抢在 cursor 与 ChatGPT Plus 兜底之前优先归类
   if (t.Contains("grok") || grokObfuscatedRegex.IsMatch(coreLower)) {
    if (t.Contains("heavy") || t.Contains("ultra")) return "super grok heavy";
    if (t.Contains("lite")) return "super grok lite";
    return "super grok";
   }

   if (t.Contains("cursor")) {
    if (t.Contains("ultra")) return "cursor ultra";
    if (t.Contains("proplus") || t.Contains("pro+")) return "cursor pro plus";
    if (proWordRegex.IsMatch(coreLower) || t.Contains("cursorpro")) return "cursor pro";
    if (t.Contains("business") || t.Contains("team")) return "cursor business";
    return "cursor";
   }

   if (museBrandRegex.IsMatch(coreLower)) {
    if (proWordRegex.IsMatch(coreLower) || t.Contains("musepro")) return "muse pro";
    if (t.Contains("plus")) return "muse plus";
    return "muse";
   }

   if (t.Contains("kiro")) {
    if (proWordRegex.IsMatch(coreLower) || t.Contains("kiropro")) return "kiro pro";
    return "kiro";
   }

   if (t.Contains("deepseek")) {
    return "DeepSeek";
   }

   if (t.Contains("notion")) {
    if (t.Contains("notionai")) return "notion ai";
    if (t.Contains("business")) return "notion business";
    if (t.Contains("plus")) return "notion plus";
   }

   if (t.Contains("telegrampremium") || ((t.Contains("telegram") || tgWordRegex.IsMatch(coreLower)) && (t.Contains("premium") || t.Contains("大会员") || t.Contains("会员")))) {
    return "telegram premium";
   }

   if (t.Contains("perplexity")) return (proWordRegex.IsMatch(coreLower) || t.Contains("perplexitypro")) ? "perplexity pro" : "perplexity";
   if (t.Contains("windsurf")) return (proWordRegex.IsMatch(coreLower) || t.Contains("windsurfpro")) ? "windsurf pro" : "windsurf";
   if (t.Contains("midjourney")) return "midjourney";
   if (t.Contains("copilot")) return "github copilot";

   if (teamSeatAliasRegex.IsMatch(coreLower) && !nonGptPlusBrandRegex.IsMatch(coreLower)) {
    return "chatgpt team";
   }

   // 未写出品牌名但明确是卡网高频 "Plus月卡/独享/成品/代充" 商品，且不含其他品牌词时归入 ChatGPT Plus
   if ((t.Contains("plus") || plusWordRegex.IsMatch(coreLower))
    && !nonGptPlusBrandRegex.IsMatch(coreLower)) {
    return isFreeOrBaseAccount ? "ChatGPT" : "ChatGPT Plus";
   }

   // 2. 只有商品主体不含 AI / 会员订阅词时，才归入基础邮箱/Apple ID 分类
   if (!aiOrSubscriptionGuard.IsMatch(coreLower)) {
    if (t.Contains("gmail") || t.Contains("谷歌邮箱")) return "gmail";
    if (t.Contains("outlook") || t.Contains("hotmail") || t.Contains("微软邮箱")) return "outlook";
    if (t.Contains("appleid") || t.Contains("苹果id") || t.Contains("苹果账号") || t.Contains("苹果帐号")) return "apple id";
   }

   return "CardNav · 其他商品";
  }

  string key = slugSuffixRegex.Replace(slug ?? "", "").Replace("claude-pro-month", "claude-pro").Replace("gemini-pro-year", "gemini-pro");
  if (key.StartsWith("account-")) key = key.Substring(8);
  if (key == "gpt-plus" || key == "chatgpt-plus") return "ChatGPT Plus";
  if (key == "chatgpt-business" || key == "gpt-team" || key == "gpt-team-5x") return "chatgpt team";
  if (key == "gpt-pro-100" || key == "chatgpt-pro-100" || key == "chatgpt-pro-5x" || key == "gpt-pro-5x") return "chatgpt pro 100";
  if (key == "gpt-pro-200" || key == "chatgpt-pro-200" || key == "chatgpt-pro-20x" || key == "gpt-pro-20x") return "chatgpt pro 200";
  if (key == "gpt-pro-500" || key == "chatgpt-pro-500") return "chatgpt pro 500";
  if (key == "gpt-go" || key == "chatgpt-go") return "chatgpt go";
  if (key == "claude-pro") return "Claude Pro";
  if (key == "claude-pro-20x" || key == "claude-max-20x") return "claude max 20x";
  if (key == "claude-max-5x") return "claude max 5x";
  if (key == "gemini-pro") return "Gemini Pro";
  if (key == "grok-super" || key == "grok-plan-super" || key == "grok-plus" || key == "grok-premium") key = "super-grok";
  if (key == "grok-heavy" || key == "supergrok-heavy") key = "super-grok-heavy";
  if (key == "workbuddy" || key == "codebuddy") return "WorkBuddy";
  if (key == "raccoon" || key == "sensetime-raccoon") return "商汤小浣熊";
  if (key == "qoder") return "Qoder CN";
  if (key == "zcode" || key == "zai" || key == "z-ai") return "ZCode / Z.ai";
  if (key == "codearts" || key == "codearts-snap") return "华为云 CodeArts";
  if (key == "opencode") return "OpenCode";
  if (key == "deepseek") return "DeepSeek";
  if (key == "kling") return "Kling 可灵";
  if (key == "minimax" || key == "hailuo") return "MiniMax 海螺";
  if (key == "glm" || key == "zhipu") return "智谱 GLM";
  if (key == "kimi") return "Kimi";
  if (key == "qwen") return "通义千问";
  if (key == "doubao") return "豆包";
  if (key == "jimeng") return "即梦 AI";
  if (key == "wps-ai") return "WPS AI";
  if (key == "email-gmail") return "gmail";
  if (key == "email-outlook") return "outlook";
  if (key == "email-icloud") return "icloud";
  if (key == "virtual-card") return "vcc";
  if (key == "verification-kyc") return "kyc";
  if (key == "verification" || key.StartsWith("verification-", StringComparison.Ordinal)) return "phone verification";
  if (key == "apple-id" || key == "apple-id-account") return "apple id";
  if (string.IsNullOrWhiteSpace(key)) return "其他商品";
  return CanonicalizeProductKey(key.Replace("-", " "));
 }

 class Item {
  public string id { get; set; }
  public string originalName { get; set; }
  public string sourceTitle { get; set; }
  public string channel { get; set; }
  public string sourceName { get; set; }
  public string status { get; set; }
  public string currency { get; set; }
  public string effectiveStatus { get; set; }
  public string expiresAt { get; set; }
  public decimal? price { get; set; }
  public object inventory { get; set; }
  public object stockCount { get; set; }
  public bool hidden { get; set; }
 }

 class Batch {
  public int total { get; set; }
  public int totalItems { get; set; }
  public int totalPages { get; set; }
  public string version { get; set; }
  public Item[] items { get; set; }
  public Item[] offers { get; set; }
  public bool limited { get; set; }
  public bool degraded { get; set; }
 }

 class AiCheapOffer {
  public string id { get; set; }
  public string product_slug { get; set; }
  public string category_key { get; set; }
  public string category_name { get; set; }
  public string seller_name { get; set; }
  public string title { get; set; }
  public decimal? price { get; set; }
  public decimal? price_amount { get; set; }
  public string price_currency { get; set; }
  public int? stock_count { get; set; }
  public string stock_status { get; set; }
  public string stock_label { get; set; }
  public string status { get; set; }
  public int? min_order_quantity { get; set; }
  public bool? has_warranty { get; set; }
  public string warranty { get; set; }
  public bool? auto_delivery { get; set; }
  public string[] tags { get; set; }
  public string source_url { get; set; }
 }

 class AiCheapPage {
  public int page { get; set; }
  public int total { get; set; }
  public int total_pages { get; set; }
  public AiCheapOffer[] offers { get; set; }
 }

 class PriceMemoRep {
  public long id { get; set; }
  public string shop_token { get; set; }
  public string shop_name { get; set; }
  public string source_platform { get; set; }
  public string source_platform_label { get; set; }
  public string original_name { get; set; }
  public string price { get; set; }
  public string currency { get; set; }
  public int? stock_count { get; set; }
  public string stock_status { get; set; }
  public string delivery_type { get; set; }
  public string service_period { get; set; }
  public string source_url { get; set; }
  public bool? auto_delivery { get; set; }
  public string warranty { get; set; }
  public bool is_trusted_price { get; set; }
  public string low_price_warning { get; set; }
  public string item_fingerprint { get; set; }
  public string[] tags { get; set; }
  public string[] risk_flags { get; set; }
  public string[] use_scenarios { get; set; }
 }

 class PriceMemoDirectOffersPage {
  public PriceMemoRep[] items { get; set; }
  public PriceMemoRep[] offers { get; set; }
 }

 class PriceMemoGroupItem {
  public string product_slug { get; set; }
  public string product_name { get; set; }
  public string fingerprint { get; set; }
  public string lowest_price { get; set; }
  public string price_currency { get; set; }
  public int in_stock_count { get; set; }
  public PriceMemoRep representative { get; set; }
 }

 class PriceMemoCatalogPage {
  public int total { get; set; }
  public PriceMemoGroupItem[] items { get; set; }
 }

 static System.Web.Script.Serialization.JavaScriptSerializer Codec() { return new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = 128000000 }; }

 internal static bool IsChallengeHtml(string html) {
  if (string.IsNullOrEmpty(html)) return false;
  if (challengeTitleRegex.IsMatch(html)) return true;
  if (html.IndexOf("window._cf_chl_opt", StringComparison.OrdinalIgnoreCase) >= 0) return true;
  if (html.IndexOf("id=\"cf-challenge-running\"", StringComparison.OrdinalIgnoreCase) >= 0) return true;
  if (html.IndexOf("id=\"challenge-form\"", StringComparison.OrdinalIgnoreCase) >= 0) return true;
  if (html.Length < 65536 && html.IndexOf("cf-turnstile", StringComparison.OrdinalIgnoreCase) >= 0) return true;
  if (html.Length < 32768 && html.IndexOf("cdn-cgi/challenge-platform", StringComparison.OrdinalIgnoreCase) >= 0) return true;
  return false;
 }

 static bool IsChallengeOrForbidden(string why) {
  return why == "HTTP 403" || why == "人机验证受限";
 }

 async Task<string> Pull(string url) {
  using (var r = await FetchPublic(url, null)) {
   string text = await r.Content.ReadAsStringAsync();
   if ((int)r.StatusCode == 403 && IsChallengeHtml(text)) throw new InvalidDataException("人机验证受限");
   if (!r.IsSuccessStatusCode) throw new InvalidDataException("HTTP " + (int)r.StatusCode);
   if (IsChallengeHtml(text)) throw new InvalidDataException("人机验证受限");
   return text;
  }
 }

 static void AddBatch(Board b, Batch batch, string slug, HashSet<string> ids) {
  var items = batch.items ?? batch.offers;
  if (items == null || batch.degraded) throw new InvalidDataException("受限或降级");
  foreach (var x in items) {
   if (string.IsNullOrEmpty(x.id) || !ids.Add(x.id)) continue;
   string title = x.originalName ?? x.sourceTitle, shop = x.channel ?? x.sourceName;
   DateTimeOffset exp;
   if (x.hidden || x.status != "in_stock" || x.price.GetValueOrDefault() <= 0 || string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(shop) || (x.currency != null && x.currency != "CNY") || (DateTimeOffset.TryParse(x.expiresAt, out exp) && exp < DateTimeOffset.Now)) continue;
   string stock = Convert.ToString(x.inventory ?? x.stockCount);
   if (stock == "0") continue;
   b.rows.Add(EnrichQuote(new Quote { product = NormalizeCrossSiteProduct(slug, title), delivery = Delivery(title, slug), term = Period(title), shop = shop, title = title, stock = stock == "" ? "未注明" : stock, price = x.price.Value }));
  }
 }

 static string Reason(Exception ex) { return ex is InvalidDataException ? ex.Message : ex.GetType().Name; }
 Board NewBoard(int site, string url) { return new Board { site = brands[site], url = url, stamp = DateTimeOffset.Now.ToString("o") }; }

 static string NormalizeBoardUrl(string url) {
  if (string.IsNullOrEmpty(url)) return "";
  return url.Trim().TrimEnd('/').ToLowerInvariant();
 }

 internal static bool IsFreshSnapshot(Board b, DateTimeOffset now) {
  if (b == null || b.rows == null || b.rows.Count == 0) return false;
  DateTimeOffset ts;
  if (!DateTimeOffset.TryParse(b.stamp, out ts)) return false;
  TimeSpan age = now - ts;
  return age >= TimeSpan.FromMinutes(-10) && age <= MarketSnapshotTtl;
 }

 static string SnapshotReuseNote(string why) {
  string reason = string.IsNullOrWhiteSpace(why) ? "本次无有效报价" : why.Trim();
  var m = snapshotReuseRegex.Match(reason);
  if (m.Success) reason = m.Groups[1].Value;
  return "沿用上次有效快照 (" + reason + ")";
 }

 static Board CloneSnapshotAsReused(Board oldBoard, string why) {
  return new Board {
   site = oldBoard.site,
   url = oldBoard.url,
   stamp = oldBoard.stamp,
   error = null,
   partial = SnapshotReuseNote(why),
   pages = oldBoard.pages,
   expected = oldBoard.expected,
   rows = oldBoard.rows != null ? new List<Quote>(oldBoard.rows) : new List<Quote>()
  };
 }

 static Board CloneFreshSnapshotClean(Board oldBoard) {
  return new Board {
   site = oldBoard.site,
   url = oldBoard.url,
   stamp = oldBoard.stamp,
   error = null,
   partial = null,
   pages = oldBoard.pages > 0 ? oldBoard.pages : 1,
   expected = oldBoard.expected > 0 ? oldBoard.expected : (oldBoard.rows != null ? oldBoard.rows.Count : 0),
   rows = oldBoard.rows != null ? new List<Quote>(oldBoard.rows) : new List<Quote>()
  };
 }

 internal static void ApplyAntiDropUnionMerge(Board freshBoard, Board prevBoard) {
  if (freshBoard == null || prevBoard == null || freshBoard.rows == null || prevBoard.rows == null) return;
  int prevCount = prevBoard.rows.Count;
  int freshCount = freshBoard.rows.Count;
  if (prevCount < 30 || freshCount <= 0 || (double)freshCount >= prevCount * 0.55) return;

  var mergedRows = new List<Quote>(prevCount);
  var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  for (int i = 0; i < freshBoard.rows.Count; i++) {
   var q = freshBoard.rows[i];
   if (q == null) continue;
   mergedRows.Add(q);
   string key = (q.shop ?? "").Trim() + "|" + (q.title ?? "").Trim();
   seenKeys.Add(key);
  }
  for (int i = 0; i < prevBoard.rows.Count && mergedRows.Count < prevCount; i++) {
   var pq = prevBoard.rows[i];
   if (pq == null || string.IsNullOrWhiteSpace(pq.title) || pq.price <= 0m) continue;
   string key = (pq.shop ?? "").Trim() + "|" + (pq.title ?? "").Trim();
   if (seenKeys.Add(key)) {
    mergedRows.Add(pq);
   }
  }
  freshBoard.rows = mergedRows;
  if (prevBoard.expected > freshBoard.expected) freshBoard.expected = prevBoard.expected;
  freshBoard.error = null;
  if (string.IsNullOrWhiteSpace(freshBoard.partial)) {
   freshBoard.partial = "增量合并历史有效快照";
  } else if (freshBoard.partial.IndexOf("增量合并历史有效快照", StringComparison.Ordinal) < 0) {
   freshBoard.partial = freshBoard.partial + " · 增量合并历史有效快照";
  }
 }

 internal static List<Board> MergeSiteBoards(string siteName, List<Board> current, List<Board> previousAll, DateTimeOffset now) {
  var prevSite = (previousAll ?? new List<Board>())
   .Where(b => b != null && string.Equals(b.site, siteName, StringComparison.OrdinalIgnoreCase) && IsFreshSnapshot(b, now))
   .ToList();
  var cur = current ?? new List<Board>();
  int curRows = cur.Sum(b => b != null && b.rows != null ? b.rows.Count : 0);

  if (curRows == 0 && prevSite.Count > 0) {
   string why = cur.Select(b => b != null ? (b.error ?? b.partial) : null)
    .FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) ?? "返回 0 条报价";
   return prevSite.Select(b => CloneSnapshotAsReused(b, why)).ToList();
  }

  if (prevSite.Count == 0) {
   return cur;
  }

  var prevByUrl = new Dictionary<string, Board>(StringComparer.Ordinal);
  foreach (var pb in prevSite) {
   string k = NormalizeBoardUrl(pb.url);
   if (!string.IsNullOrEmpty(k) && !prevByUrl.ContainsKey(k)) prevByUrl[k] = pb;
  }

  if (string.Equals(siteName, brands[0], StringComparison.OrdinalIgnoreCase)) {
   foreach (var b in cur) {
    if (b == null || b.rows == null || b.rows.Count == 0) continue;
    string k = NormalizeBoardUrl(b.url);
    Board prevMatch;
    if (!string.IsNullOrEmpty(k) && prevByUrl.TryGetValue(k, out prevMatch)) {
     ApplyAntiDropUnionMerge(b, prevMatch);
    }
   }
   return cur;
  }

  var merged = new List<Board>();
  var seenUrls = new HashSet<string>(StringComparer.Ordinal);
  string siteStopReason = null;

  foreach (var b in cur) {
   if (b == null) continue;
   string k = NormalizeBoardUrl(b.url);
   if (!string.IsNullOrEmpty(k)) seenUrls.Add(k);
   if (siteStopReason == null && !string.IsNullOrWhiteSpace(b.error)) siteStopReason = b.error;
   else if (siteStopReason == null && !string.IsNullOrWhiteSpace(b.partial)) siteStopReason = b.partial;

   Board prevMatch = null;
   if (!string.IsNullOrEmpty(k)) prevByUrl.TryGetValue(k, out prevMatch);

   if (b.rows != null && b.rows.Count > 0) {
    if (prevMatch != null) ApplyAntiDropUnionMerge(b, prevMatch);
    merged.Add(b);
   } else {
    if (prevMatch != null) {
     string why = !string.IsNullOrWhiteSpace(b.error) ? b.error : !string.IsNullOrWhiteSpace(b.partial) ? b.partial : "本次无有效报价";
     merged.Add(CloneSnapshotAsReused(prevMatch, why));
    } else {
     merged.Add(b);
    }
   }
  }

  if (siteStopReason != null) {
   foreach (var pb in prevSite) {
    string k = NormalizeBoardUrl(pb.url);
    if (!string.IsNullOrEmpty(k) && !seenUrls.Contains(k)) {
     seenUrls.Add(k);
     merged.Add(CloneSnapshotAsReused(pb, siteStopReason));
    }
   }
  }

  return merged;
 }

 static DateTimeOffset ParseBoardStampOrMin(Board b) {
  DateTimeOffset ts;
  if (b != null && DateTimeOffset.TryParse(b.stamp, out ts)) return ts;
  return DateTimeOffset.MinValue;
 }

 async Task<List<Board>> GetPriceAiClubBoards(int site, DateTime until, List<Board> previousBoards) {
  var list = new List<Board>();
  string homeUrl = "https://priceai.club/";
  const string subPrefix = "https://priceai.club/subscriptions/";
  var now = DateTimeOffset.Now;

  var prevByUrl = new Dictionary<string, Board>(StringComparer.Ordinal);
  var prevSlugs = new List<string>();
  if (previousBoards != null) {
   foreach (var pb in previousBoards) {
    if (pb == null || !string.Equals(pb.site, brands[site], StringComparison.OrdinalIgnoreCase) || !IsFreshSnapshot(pb, now)) continue;
    string key = NormalizeBoardUrl(pb.url);
    if (string.IsNullOrEmpty(key) || prevByUrl.ContainsKey(key)) continue;
    prevByUrl[key] = pb;
    if (key.StartsWith(subPrefix, StringComparison.Ordinal)) {
     string sl = key.Substring(subPrefix.Length).Trim('/');
     if (!string.IsNullOrEmpty(sl)) prevSlugs.Add(sl);
    }
   }
  }

  bool hasCachedCatalog = prevByUrl.Count > 0;
  try {
   string[] slugs;
   bool needHomeDiscovery = prevSlugs.Count < 30;
   if (!needHomeDiscovery) {
    DateTimeOffset oldestStamp = prevByUrl.Values.Min(b => ParseBoardStampOrMin(b));
    if ((now - oldestStamp).TotalHours >= 18.0) needHomeDiscovery = true;
   }

   if (needHomeDiscovery) {
    try {
     string homeHtml = await Pull(homeUrl);
     slugs = priceAiSubSlugRegex.Matches(homeHtml)
      .Cast<Match>()
      .Select(m => m.Groups[1].Value.ToLowerInvariant())
      .Distinct()
      .ToArray();
     if (slugs.Length == 0 && prevSlugs.Count > 0) slugs = prevSlugs.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    } catch (Exception ex) {
     string homeWhy = Reason(ex);
     if (hasCachedCatalog && (IsChallengeOrForbidden(homeWhy) || homeWhy == "HTTP 429")) {
      var orderedPrev = prevByUrl.Values.OrderBy(b => ParseBoardStampOrMin(b)).ToList();
      for (int i = 0; i < orderedPrev.Count; i++) {
       if (i == 0) {
        var firstErr = NewBoard(site, orderedPrev[i].url);
        firstErr.error = homeWhy;
        list.Add(firstErr);
       } else {
        list.Add(CloneFreshSnapshotClean(orderedPrev[i]));
       }
      }
      return list;
     }
     if (prevSlugs.Count > 0) {
      slugs = prevSlugs.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
     } else {
      throw;
     }
    }
   } else {
    slugs = prevSlugs.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
   }

   if (slugs.Length == 0) throw new InvalidDataException("目录为空");

   var orderedSlugs = slugs
    .OrderBy(s => {
     Board cb;
     return prevByUrl.TryGetValue(NormalizeBoardUrl(subPrefix + s), out cb) ? 1 : 0;
    })
    .ThenBy(s => {
     Board cb;
     return prevByUrl.TryGetValue(NormalizeBoardUrl(subPrefix + s), out cb) ? ParseBoardStampOrMin(cb) : DateTimeOffset.MinValue;
    })
    .ThenBy(s => {
     int idx = Array.IndexOf(priceAiPrioritySlugs, s);
     return idx >= 0 ? idx : 1000;
    })
    .ToArray();

   int batchLimit = hasCachedCatalog ? Math.Min(PriceAiRollingBatchSize, orderedSlugs.Length) : orderedSlugs.Length;
   var rng = new Random(Environment.TickCount ^ (site * 397));
   string blocked = null;
   int attempted = 0;

   for (int i = 0; i < orderedSlugs.Length; i++) {
    if (IsDisposed) return list;
    string slug = orderedSlugs[i];
    string subUrl = subPrefix + slug;
    string normUrl = NormalizeBoardUrl(subUrl);
    Board cachedBoard;
    bool hasFreshCache = prevByUrl.TryGetValue(normUrl, out cachedBoard);

    if (i >= batchLimit && hasFreshCache) {
     list.Add(CloneFreshSnapshotClean(cachedBoard));
     continue;
    }

    if (blocked != null) {
     if (hasFreshCache) {
      list.Add(CloneFreshSnapshotClean(cachedBoard));
     } else {
      var skipped = NewBoard(site, subUrl);
      skipped.error = blocked;
      list.Add(skipped);
     }
     continue;
    }

    var b = NewBoard(site, subUrl);
    list.Add(b);
    if (DateTime.UtcNow > until) {
     if (hasFreshCache) {
      list[list.Count - 1] = CloneFreshSnapshotClean(cachedBoard);
     } else {
      b.error = "超时";
     }
     continue;
    }

    try {
     if (attempted > 0 || hasCachedCatalog) {
      await Task.Delay(rng.Next(450, 701));
     }
     attempted++;
     string html = await Pull(subUrl);
     b.rows = ReadPriceAiClubQuotes(html, slug);
     b.pages = 1;
     b.expected = b.rows.Count;
     if (b.rows.Count == 0) b.partial = "暂无有货报价";
    } catch (Exception ex) {
     string why = Reason(ex);
     b.error = why;
     if (IsChallengeOrForbidden(why) || why == "HTTP 429") {
      blocked = why;
     }
    }

    if (attempted % 5 == 0) {
     File.WriteAllText(marketFile + "." + site + ".progress", DateTime.Now + " batch=" + attempted + "/" + batchLimit + " total=" + slugs.Length + " rows=" + list.Sum(z => z.rows.Count), Utf8NoBom);
    }
   }
  } catch (Exception ex) {
   var bad = NewBoard(site, homeUrl);
   bad.error = Reason(ex);
   list.Add(bad);
  }
  return list;
 }

 internal static int AppendAiCheapOffers(Board b, string rawJson, string slug, string pageUrl, HashSet<string> ids, out int totalPages) {
  var data = Codec().Deserialize<AiCheapPage>(rawJson);
  if (data == null || data.offers == null) throw new InvalidDataException("格式变化");
  b.pages++;
  if (data.total > 0) b.expected = data.total;
  totalPages = data.total_pages > 0 ? data.total_pages : 1;
  foreach (var o in data.offers) {
   if (o == null) continue;
   string oid = string.IsNullOrEmpty(o.id) ? (o.seller_name + "|" + o.title + "|" + o.price) : o.id;
   if (!ids.Add(oid)) continue;
   string currency = (o.price_currency ?? "CNY").Trim().ToUpperInvariant();
   if (currency != "" && currency != "CNY") continue;
   decimal price = o.price.HasValue ? o.price.Value : o.price_amount.GetValueOrDefault();
   if (price <= 0) continue;
   string title = (o.title ?? "").Trim();
   string shop = (o.seller_name ?? "").Trim();
   if (title.Length < 2 || shop.Length < 1) continue;
   if (string.Equals(o.stock_status, "out_of_stock", StringComparison.OrdinalIgnoreCase) || (o.stock_count.HasValue && o.stock_count.Value <= 0)) continue;
   string catSlug = string.IsNullOrEmpty(o.category_key) ? slug : (slug + "-" + o.category_key);
   string prod = NormalizeCrossSiteProduct(catSlug, title);
   string stock = o.stock_count.HasValue && o.stock_count.Value > 0 ? o.stock_count.Value.ToString(CultureInfo.InvariantCulture) : "有货";
   Uri offerUri;
   string offerUrl = (!string.IsNullOrWhiteSpace(o.source_url) && Uri.TryCreate(o.source_url, UriKind.Absolute, out offerUri) && IsSafeHttpsUri(offerUri)) ? offerUri.AbsoluteUri : pageUrl;
   string extraHint = string.Join(" ", new[] { o.category_name, o.stock_label }.Where(s => !string.IsNullOrWhiteSpace(s)));
   string nativeWarranty = !string.IsNullOrWhiteSpace(o.warranty) ? o.warranty : (o.has_warranty == true ? "covered" : null);
   b.rows.Add(EnrichQuote(new Quote {
    product = prod,
    delivery = Delivery(title, catSlug),
    term = Period(title),
    shop = shop,
    title = title,
    stock = stock,
    url = offerUrl,
    price = price
   }, extraHint, o.auto_delivery, nativeWarranty, null, o.tags, null, null, null, o.stock_count, o.stock_status));
  }
  return data.offers.Length;
 }

 async Task<List<Board>> GetAiCheapBoards(int site, DateTime until) {
  var list = new List<Board>();
  string blocked = null;
  foreach (string slug in aiCheapProducts) {
   if (IsDisposed) return list;
   string pageUrl = "https://aicheap.net/" + slug;
   var b = NewBoard(site, pageUrl);
   list.Add(b);
   if (DateTime.UtcNow > until) { b.error = "超时"; continue; }
   if (blocked != null) { b.error = blocked; continue; }
   var ids = new HashSet<string>(StringComparer.Ordinal);
   try {
    int totalPages = 1;
    for (int p = 1; p <= totalPages && p <= 4 && !IsDisposed; p++) {
     if (DateTime.UtcNow > until) { b.partial = "超时"; break; }
     if (p > 1 || list.Count > 1) await Task.Delay(250);
     string apiUrl = "https://aicheap.net/api/seller-offers?product=" + Uri.EscapeDataString(slug) + "&page=" + p + "&page_size=50";
     string raw = await Pull(apiUrl);
     int parsedTotalPages;
     int fetched = AppendAiCheapOffers(b, raw, slug, pageUrl, ids, out parsedTotalPages);
     if (parsedTotalPages > totalPages) totalPages = parsedTotalPages;
     if (fetched == 0) break;
    }
    if (b.rows.Count == 0 && b.error == null) b.partial = "暂无有货报价";
   } catch (Exception ex) {
    string why = Reason(ex);
    if (b.pages == 0) b.error = why; else b.partial = why;
    if (IsChallengeOrForbidden(why) || why == "HTTP 429") {
     blocked = why;
     break;
    }
   }
  }
  return list;
 }

 internal static int AppendPriceMemoItems(Board b, string rawJson, string webUrl, int maxExpected, HashSet<string> seen, string expectedPlatform = null, bool requireExplicitInStock = false) {
  var data = Codec().Deserialize<PriceMemoCatalogPage>(rawJson);
  if (data == null || data.items == null) throw new InvalidDataException("格式变化");
  b.pages++;
  int nextExpected = Math.Min(data.total, maxExpected);
  if (nextExpected > b.expected) b.expected = nextExpected;
  foreach (var item in data.items) {
   if (item == null || item.representative == null) continue;
   var rep = item.representative;
   if (!string.IsNullOrEmpty(expectedPlatform)
    && !string.IsNullOrEmpty(rep.source_platform)
    && !string.Equals(rep.source_platform, expectedPlatform, StringComparison.OrdinalIgnoreCase)) continue;
   string key = !string.IsNullOrEmpty(item.fingerprint) ? item.fingerprint : rep.id.ToString(CultureInfo.InvariantCulture);
   if (!seen.Add(key)) continue;
   if (!string.IsNullOrEmpty(rep.stock_status) && !string.Equals(rep.stock_status, "in_stock", StringComparison.OrdinalIgnoreCase)) continue;
   if (requireExplicitInStock) {
    bool statusInStock = string.Equals(rep.stock_status, "in_stock", StringComparison.OrdinalIgnoreCase);
    bool positiveCount = (rep.stock_count.HasValue && rep.stock_count.Value > 0) || item.in_stock_count > 0;
    if (!statusInStock && !positiveCount) continue;
    if (rep.stock_count.HasValue && rep.stock_count.Value <= 0 && item.in_stock_count <= 0) continue;
   }
   string currency = (rep.currency ?? item.price_currency ?? "CNY").Trim().ToUpperInvariant();
   if (currency != "" && currency != "CNY") continue;
   string priceText = !string.IsNullOrWhiteSpace(rep.price) ? rep.price : item.lowest_price;
   decimal price;
   if (!decimal.TryParse(priceText, NumberStyles.Number, CultureInfo.InvariantCulture, out price) || price <= 0) continue;
   string title = !string.IsNullOrWhiteSpace(rep.original_name) ? rep.original_name.Trim() : (item.product_name ?? "").Trim();
   string shop = !string.IsNullOrWhiteSpace(rep.shop_name) ? rep.shop_name.Trim() : (rep.shop_token ?? "").Trim();
   if (title.Length < 2 || shop.Length < 1) continue;
   int stockNum = rep.stock_count.HasValue && rep.stock_count.Value > 0 ? rep.stock_count.Value : item.in_stock_count;
   string stock = stockNum > 0 ? stockNum.ToString(CultureInfo.InvariantCulture) : "有货";
   string prodHint = string.IsNullOrWhiteSpace(item.product_slug) ? (item.product_name ?? "") : item.product_slug;
   string product = NormalizeCrossSiteProduct(prodHint, title);
   string term = Period(title);
   if (term == "期限未明" && !string.IsNullOrWhiteSpace(rep.service_period)) {
    term = MapServicePeriod(rep.service_period);
   }
   Uri offerUri;
   string offerUrl = (!string.IsNullOrWhiteSpace(rep.source_url) && Uri.TryCreate(rep.source_url, UriKind.Absolute, out offerUri) && IsSafeHttpsUri(offerUri))
    ? offerUri.AbsoluteUri
    : (!string.IsNullOrWhiteSpace(item.product_slug) ? ("https://ai.pricememo.cn/products/" + Uri.EscapeDataString(item.product_slug)) : webUrl);
   bool nativeTrusted = rep.is_trusted_price && string.IsNullOrEmpty(rep.low_price_warning);
   b.rows.Add(EnrichQuote(new Quote {
    product = product,
    delivery = DeliveryWithHint(title, item.product_slug, rep.delivery_type),
    term = term,
    shop = shop,
    title = title,
    stock = stock,
    url = offerUrl,
    price = price
   }, "", rep.auto_delivery, rep.warranty, nativeTrusted, rep.tags, rep.risk_flags, rep.use_scenarios, rep.delivery_type, stockNum > 0 ? (int?)stockNum : rep.stock_count, rep.stock_status));
  }
  return data.items.Length;
 }

 internal static int AppendPriceMemoDirectOffers(Board b, string rawJson, string slug, string webUrl, string expectedPlatform, HashSet<string> seen) {
  var page = Codec().Deserialize<PriceMemoDirectOffersPage>(rawJson);
  var arr = page != null ? (page.items ?? page.offers) : null;
  if (arr == null) return 0;
  b.pages++;
  int added = 0;
  foreach (var rep in arr) {
   if (rep == null) continue;
   if (!string.IsNullOrEmpty(expectedPlatform)
    && !string.IsNullOrEmpty(rep.source_platform)
    && !string.Equals(rep.source_platform, expectedPlatform, StringComparison.OrdinalIgnoreCase)) continue;
   if (!string.Equals(rep.stock_status, "in_stock", StringComparison.OrdinalIgnoreCase)) continue;
   if (rep.stock_count.HasValue && rep.stock_count.Value <= 0) continue;
   string key = !string.IsNullOrEmpty(rep.item_fingerprint) ? rep.item_fingerprint : ("offer:" + rep.id.ToString(CultureInfo.InvariantCulture));
   if (!seen.Add(key)) continue;
   string currency = (rep.currency ?? "CNY").Trim().ToUpperInvariant();
   if (currency != "" && currency != "CNY") continue;
   decimal price;
   if (!decimal.TryParse(rep.price, NumberStyles.Number, CultureInfo.InvariantCulture, out price) || price <= 0) continue;
   string title = (rep.original_name ?? "").Trim();
   string shop = !string.IsNullOrWhiteSpace(rep.shop_name) ? rep.shop_name.Trim() : (rep.shop_token ?? "").Trim();
   if (title.Length < 2 || shop.Length < 1) continue;
   int stockNum = rep.stock_count.HasValue && rep.stock_count.Value > 0 ? rep.stock_count.Value : 0;
   string stock = stockNum > 0 ? stockNum.ToString(CultureInfo.InvariantCulture) : "有货";
   string product = NormalizeCrossSiteProduct(slug, title);
   string term = Period(title);
   if (term == "期限未明" && !string.IsNullOrWhiteSpace(rep.service_period)) {
    term = MapServicePeriod(rep.service_period);
   }
   Uri offerUri;
   string offerUrl = (!string.IsNullOrWhiteSpace(rep.source_url) && Uri.TryCreate(rep.source_url, UriKind.Absolute, out offerUri) && IsSafeHttpsUri(offerUri))
    ? offerUri.AbsoluteUri
    : (!string.IsNullOrWhiteSpace(slug) ? ("https://ai.pricememo.cn/products/" + Uri.EscapeDataString(slug)) : webUrl);
   bool nativeTrusted = rep.is_trusted_price && string.IsNullOrEmpty(rep.low_price_warning);
   b.rows.Add(EnrichQuote(new Quote {
    product = product,
    delivery = DeliveryWithHint(title, slug, rep.delivery_type),
    term = term,
    shop = shop,
    title = title,
    stock = stock,
    url = offerUrl,
    price = price
   }, "", rep.auto_delivery, rep.warranty, nativeTrusted, rep.tags, rep.risk_flags, rep.use_scenarios, rep.delivery_type, stockNum > 0 ? (int?)stockNum : rep.stock_count, rep.stock_status));
   added++;
  }
  return added;
 }

 async Task<List<Board>> GetPriceMemoPlatformBoards(int site, PlatformSourceConfig cfg, DateTime until) {
  var list = new List<Board>();
  string baseUrl = "https://ai.pricememo.cn/api/v1/catalog/groups?in_stock=true&source_platform=" + Uri.EscapeDataString(cfg.Platform) + "&sort=heat";
  string broaderBaseUrl = "https://ai.pricememo.cn/api/v1/catalog/groups?source_platform=" + Uri.EscapeDataString(cfg.Platform) + "&sort=heat";
  string webPlatform = !string.IsNullOrWhiteSpace(cfg.WebPlatform) ? cfg.WebPlatform : cfg.Platform;
  string webUrl = "https://ai.pricememo.cn/products?source_platform=" + Uri.EscapeDataString(webPlatform);
  var b = NewBoard(site, webUrl);
  list.Add(b);
  var seen = new HashSet<string>(StringComparer.Ordinal);
  try {
   const int pageSize = 100;
   if (!cfg.PreferAllCatalog) {
    for (int page = 0; page < cfg.MaxPages && !IsDisposed; page++) {
     if (DateTime.UtcNow > until) { b.partial = "超时"; break; }
     if (page > 0) await Task.Delay(180);
     string url = baseUrl + "&limit=" + pageSize + "&offset=" + (page * pageSize);
     string raw = await FetchHttpStringAsync(url);
     int before = seen.Count;
     int fetched = AppendPriceMemoItems(b, raw, webUrl, cfg.MaxPages * pageSize, seen, cfg.Platform, false);
     if (fetched < pageSize || seen.Count == before) break;
    }
   }
   if ((cfg.PreferAllCatalog || b.rows.Count < PriceMemoPlatformSupplementThreshold) && !IsDisposed && DateTime.UtcNow <= until) {
    int beforeFallback = seen.Count;
    for (int page = 0; page < cfg.MaxPages && !IsDisposed; page++) {
     if (DateTime.UtcNow > until) { b.partial = "超时"; break; }
     if (page > 0 || beforeFallback > 0) await Task.Delay(180);
     string url = broaderBaseUrl + "&limit=" + pageSize + "&offset=" + (page * pageSize);
     string raw = await FetchHttpStringAsync(url);
     int before = seen.Count;
     int fetched = AppendPriceMemoItems(b, raw, webUrl, cfg.MaxPages * pageSize, seen, cfg.Platform, true);
     if (fetched < pageSize || (seen.Count == before && page > 0)) break;
    }
   }
   if (b.rows.Count < PriceMemoPlatformHotFallbackThreshold && !IsDisposed && DateTime.UtcNow <= until) {
    for (int i = 0; i < priceMemoHotOfferSlugs.Length && !IsDisposed; i++) {
     if (DateTime.UtcNow > until) { b.partial = "超时"; break; }
     string slug = priceMemoHotOfferSlugs[i];
     try {
      await Task.Delay(180);
      string offerApiUrl = "https://ai.pricememo.cn/api/v1/products/" + Uri.EscapeDataString(slug) + "/offers?source_platform=" + Uri.EscapeDataString(cfg.Platform) + "&limit=50";
      string raw = await FetchHttpStringAsync(offerApiUrl);
      AppendPriceMemoDirectOffers(b, raw, slug, webUrl, cfg.Platform, seen);
     } catch (Exception) { }
    }
   }
   if (b.rows.Count == 0 && b.error == null) b.error = "无有效报价";
  } catch (Exception ex) {
   string why = Reason(ex);
   if (b.pages == 0) b.error = why; else b.partial = why;
  }
  return list;
 }

 internal Task<List<Board>> GetBoards(int site) {
  return GetBoards(site, null);
 }

 internal async Task<List<Board>> GetBoards(int site, List<Board> previousBoards) {
  var until = DateTime.UtcNow.AddMinutes(53);
  Directory.CreateDirectory(Path.GetDirectoryName(marketFile));
  if (site == 2) {
   var pList = await GetPriceAiClubBoards(site, until, previousBoards);
   WriteMarketProgress(site, pList);
   return pList;
  }
  if (site == 3) {
   var aList = await GetAiCheapBoards(site, until);
   WriteMarketProgress(site, aList);
   return aList;
  }
  if (site >= 4 && site < 4 + priceMemoPlatforms.Length) {
   var mList = await GetPriceMemoPlatformBoards(site, priceMemoPlatforms[site - 4], until);
   WriteMarketProgress(site, mList);
   return mList;
  }

  var list = new List<Board>();
  string url = site == 0 ? "https://cardnav.xyz/market" : "https://www.openprice.cc/card-products";
  try {
   string body = await Pull(url);
   if (site == 0) {
    var seen = new HashSet<string>();
    for (int page = 1; !IsDisposed; page++) {
     var b = NewBoard(site, url); list.Add(b);
     b.rows = ReadQuotes(body, 0, 0);
     if (b.rows.Count > 0 && !seen.Add(string.Join("|", b.rows.Select(x => x.title + x.shop + x.price)))) { b.error = "重复或空页"; break; }
     b.pages = 1;
     var m = Regex.Match(body, "href=\"(/market\\?[^\"]*?\\bpage=" + (page + 1) + ")\"", RegexOptions.None, MarketHtmlRegexTimeout);
     if (!m.Success) { if (b.rows.Count == 0) b.error = "无有效报价"; if (body.Contains(">加载更多</a>")) b.partial = "未识别下一页"; break; }
     if (DateTime.UtcNow > until) { b.partial = "超时"; break; }
     url = "https://cardnav.xyz" + System.Net.WebUtility.HtmlDecode(m.Groups[1].Value);
     if (page % 10 == 1) File.WriteAllText(marketFile + ".0.progress", DateTime.Now + " " + page, Utf8NoBom);
     await Task.Delay(6500);
     try {
      body = await Pull(url);
     } catch (InvalidDataException ex) {
      if (IsChallengeOrForbidden(ex.Message)) {
       b.partial = "下一页需人机验证，已停止翻页";
       break;
      }
      if (ex.Message != "HTTP 429") {
       b.partial = ex.Message;
       break;
      }
      body = null;
     } catch (Exception ex) {
      b.partial = Reason(ex);
      break;
     }
     if (body == null) {
      await Task.Delay(120000);
      if (IsDisposed) return list;
      try {
       body = await Pull(url);
      } catch (Exception ex) {
       b.partial = IsChallengeOrForbidden(Reason(ex)) ? "下一页需人机验证，已停止翻页" : Reason(ex);
       break;
      }
     }
    }
   } else {
    string path = new Uri(openPriceRoots[site]).AbsolutePath;
    var slugs = Regex.Matches(body, "href=\"" + Regex.Escape(path) + "([a-z0-9-]+)/?\"", RegexOptions.None, MarketHtmlRegexTimeout)
     .Cast<Match>()
     .Select(x => x.Groups[1].Value)
     .Distinct()
     .OrderBy(s => {
      int idx = Array.IndexOf(openPricePrioritySlugs, s);
      return idx >= 0 ? idx : 1000;
     })
     .ToArray();
    if (slugs.Length == 0) throw new InvalidDataException("目录为空");
    bool apiPaginationBlocked = false;
    string apiBlockReason = null;
    int firstScreenFetched = 0;
    foreach (string slug in slugs) {
     if (IsDisposed) return list;
     if (apiPaginationBlocked && firstScreenFetched >= OpenPriceApiBlockedCategoryCap) break;
     File.WriteAllText(marketFile + "." + site + ".progress", DateTime.Now + " " + list.Count + " " + slug + " apiBlocked=" + apiPaginationBlocked + " " + list.Sum(z => z.rows.Count), Utf8NoBom);
     url = openPriceRoots[site] + slug;
     var b = NewBoard(site, url); list.Add(b);
     if (DateTime.UtcNow > until) { b.error = "超时"; continue; }
     string payload = "";
     var codec = Codec();
     var ids = new HashSet<string>();
     Batch first = null;
     try {
      await Task.Delay(OpenPriceCategoryDelayMs);
      string html = await Pull(url);
      var lines = nextFlightPushRegex.Matches(html).Cast<Match>();
      payload = string.Concat(lines.Select(x => codec.Deserialize<string>(x.Groups[1].Value)));
      const string marker = "\"initialSnapshot\":";
      int start = payload.IndexOf(marker, StringComparison.Ordinal);
      if (start >= 0) {
       int offset = start + marker.Length, depth = 0; bool quoted = false;
       for (int j = offset; j < payload.Length; j++) {
        char c = payload[j];
        if (quoted && c == '\\') { j++; continue; }
        if (c == '"') quoted = !quoted;
        if (quoted) continue;
        if (c == '{') depth++;
        if (c == '}' && --depth == 0) { first = codec.Deserialize<Batch>(payload.Substring(offset, j - offset + 1)); break; }
        if (depth == 0) break;
       }
      }
      if (first != null) {
       AddBatch(b, first, slug, ids); b.pages = 1; b.expected = first.totalItems;
      } else {
       b.rows = ReadQuotes(html, site, 0);
       foreach (var q in b.rows) { q.product = NormalizeCrossSiteProduct(slug, q.title); q.delivery = Delivery(q.title, slug); EnrichQuote(q); }
       b.pages = 1;
      }
      firstScreenFetched++;
      if (first != null && ids.Count >= b.expected) continue;
     } catch (Exception ex) {
      string why = Reason(ex);
      if (b.pages == 0) b.error = why; else b.partial = why;
      if (IsChallengeOrForbidden(why) || why == "HTTP 429") {
       break;
      }
      continue;
     }

     if (apiPaginationBlocked) {
      if (b.rows.Count > 0 && (b.expected > b.rows.Count || b.expected == 0)) {
       b.partial = "仅首屏公开报价 (" + apiBlockReason + ")";
      }
      continue;
     }

     try {
      string id = initialProductIdRegex.Match(payload).Groups[1].Value;
      if (id == "") throw new InvalidDataException("商品标识缺失");
      int pos = 0;
      string version = null;
      while (!IsDisposed) {
       if (DateTime.UtcNow > until) throw new InvalidDataException("超时");
       await Task.Delay(700);
       string apiUrl = "https://www.openprice.cc/api/product-offers/" + id + "/" + pos + (version == null ? "" : "?snapshot=" + Uri.EscapeDataString(version));
       var batch = codec.Deserialize<Batch>(await Pull(apiUrl));
       if (batch.degraded) throw new InvalidDataException("受限或降级");
       if (pos == 0) { b.rows.Clear(); ids.Clear(); b.pages = 0; version = batch.version; }
       if (version == null || batch.version != version) throw new InvalidDataException("快照改变");
       int before = ids.Count; AddBatch(b, batch, slug, ids); b.pages++;
       b.expected = batch.totalItems;
       pos += 1;
       if (pos >= batch.totalPages) { if (ids.Count != b.expected) b.partial = "分页数量不符"; break; }
       if (before == ids.Count) throw new InvalidDataException("分页无新增");
      }
     } catch (Exception ex) {
      string why = Reason(ex);
      if (b.rows.Count > 0) {
       b.partial = why;
       if (IsChallengeOrForbidden(why) || why == "HTTP 429") {
        apiPaginationBlocked = true;
        apiBlockReason = why;
       }
      } else {
       b.error = why;
       if (IsChallengeOrForbidden(why) || why == "HTTP 429") {
        break;
       }
      }
     }
    }
   }
  } catch (Exception ex) {
   var bad = NewBoard(site, url); bad.error = Reason(ex); list.Add(bad);
  }
  WriteMarketProgress(site, list);
  return list;
 }

 void WriteMarketProgress(int site, List<Board> list) {
  var tail = list.LastOrDefault();
  File.WriteAllText(marketFile + "." + site + ".progress", DateTime.Now + " done " + list.Count + " " + list.Sum(z => z.rows.Count) + " " + (tail != null ? tail.error : "") + " " + (tail != null ? tail.partial : ""), Utf8NoBom);
 }

 async Task SyncMarkets(bool force = false) {
  if (IsDisposed || marketBusy || (!force && (DateTime.UtcNow - lastFetch).TotalSeconds < 60)) return;
  lastFetch = DateTime.UtcNow; marketBusy = true; marketClock.Stop(); SendMarketBusyOnly();
  bool marketFileChanged = false;
  bool performedNetworkSync = false;
  int onlineSites = 0;
  try {
   var started = DateTime.UtcNow;
   Directory.CreateDirectory(Path.GetDirectoryName(marketFile));
   AppendBoundedLog(marketFile + ".log", "START " + started.ToString("o") + " " + System.Diagnostics.Process.GetCurrentProcess().Id + Environment.NewLine, MaxMarketLogBytes, KeepMarketLogBytes);
   performedNetworkSync = true;
   var previousBoards = await Task.Run(() => LoadBoards());
   List<Board>[] lists;
   using (var gate = new System.Threading.SemaphoreSlim(MaxConcurrentMarketCrawls, MaxConcurrentMarketCrawls)) {
    var crawlTasks = Enumerable.Range(0, brands.Length).Select(idx => Task.Run(async () => {
     await gate.WaitAsync();
     try {
      return await GetBoards(idx, previousBoards);
     } finally {
      gate.Release();
     }
    })).ToArray();
    lists = await Task.WhenAll(crawlTasks);
   }
   if (IsDisposed) return;
   var now = DateTimeOffset.Now;
   var mergedLists = Enumerable.Range(0, brands.Length).Select(i => MergeSiteBoards(brands[i], lists[i], previousBoards, now)).ToArray();
   previousBoards = null;
   lists = null;
   for (int i = 0; i < mergedLists.Length; i++) {
    var l = mergedLists[i];
    if (l != null && l.Any(b => b != null && b.rows != null && b.rows.Count > 0)) onlineSites++;
   }
   var allBoards = EnrichBoards(mergedLists.SelectMany(x => x).ToList());
   string summaryLine = started.ToString("o") + " " + DateTime.UtcNow.ToString("o") + " " + string.Join(" ", Enumerable.Range(0, brands.Length).Select(i => {
    var l = mergedLists[i];
    return brands[i] + ":" + l.Sum(b => b.pages) + "/" + l.Sum(b => b.rows.Count) + "/" + l.Count(b => b.error != null || b.partial != null);
   })) + Environment.NewLine;
   mergedLists = null;
   string serialized = await Task.Run(() => Codec().Serialize(allBoards));
   if (!IsDisposed) await Task.Run(() => CheckMarketPriceTargetAlerts(allBoards));
   if (!IsDisposed) {
    try {
     await Task.Run(() => {
      RecordMarketTrendSnapshot(allBoards, false);
      SyncShopTrustFromMarkets(allBoards);
     });
    } catch (Exception) { }
   }
   allBoards = null;
   if (IsDisposed) return;
   await Task.Run(() => WriteMarketFileAtomic(marketFile, serialized));
   lock (marketFileSync) {
    verifiedMarketFileUtc = File.GetLastWriteTimeUtc(marketFile);
   }
   marketFileChanged = true;
   AppendBoundedLog(marketFile + ".log", summaryLine, MaxMarketLogBytes, KeepMarketLogBytes);
   if (!IsDisposed) {
    try {
     await SyncCodingPlansRadarAsync(true);
    } catch (Exception) { }
   }
  } catch (Exception ex) {
   if (!IsDisposed) File.WriteAllText(Path.Combine(dir, "cache", "markets-error.txt"), ex.Message, Utf8NoBom);
  } finally {
   marketBusy = false;
   if (!IsDisposed) {
    marketClock.Interval = Math.Max(60000, 3600000 - (int)(DateTime.UtcNow - lastFetch).TotalMilliseconds);
    marketClock.Start();
    if (marketFileChanged) {
     SendBoards(true);
     int sitesCount = onlineSites > 0 ? onlineSites : brands.Length;
     SetTrayTooltipSafe("实时比价 · " + sitesCount + "站在线 · " + DateTime.Now.ToString("HH:mm") + " · 单击打开");
    } else {
     SendBoards(false);
    }
    if (performedNetworkSync && !Visible) CompactMemory(true);
    QueueRecovery();
   }
  }
 }
}
