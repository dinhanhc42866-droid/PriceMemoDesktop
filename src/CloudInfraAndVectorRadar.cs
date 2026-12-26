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
 internal static readonly TimeSpan CloudInfraRadarTtl = TimeSpan.FromMinutes(360);

 const string CloudInfraFreeForDevUrl = "https://raw.githubusercontent.com/ripienaar/free-for-dev/refs/heads/master/README.md";
 const decimal CloudInfraFallbackUsdCny = 7.25m;
 const decimal CloudInfraMinUsdCny = 6.0m;
 const decimal CloudInfraMaxUsdCny = 8.5m;
 const int CloudInfraFfdTimeoutSeconds = 10;
 const int CloudInfraFfdPrimaryAttemptSeconds = 6;
 const int CloudInfraFfdMaxResponseBytes = 2 * 1024 * 1024;
 const int CloudInfraMaxPayloadBytes = 30 * 1024;

 const string CiCatPostgresDb = "postgres_db";
 const string CiCatVectorRag = "vector_rag";
 const string CiCatEdgeDeploy = "edge_deploy";
 const string CiCatAuthEmail = "auth_email";

 const string CiStatusOk = "ok";
 const string CiStatusWarn = "warn";
 const string CiStatusErr = "err";
 const string CiStatusUnknown = "unknown";

 static readonly TimeSpan CiRegexTimeout = TimeSpan.FromMilliseconds(500);

 static readonly Regex ciUsdCnyHeadRegex = new Regex(
  @"""usd_cny""\s*:\s*([0-9]+(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  CiRegexTimeout);

 static readonly Regex ciHtmlPrefixRegex = new Regex(
  @"\A[\uFEFF\s]*(?:<!DOCTYPE\b|<html\b)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  CiRegexTimeout);

 static readonly Regex ciMarkdownLinkUrlRegex = new Regex(
  @"\]\(\s*(https?://[^)\s""<>]+)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  CiRegexTimeout);

 static readonly Regex ciControlCharRegex = new Regex(
  @"[\x00-\x08\x0B\x0C\x0E-\x1F\x7F]",
  RegexOptions.Compiled,
  CiRegexTimeout);

 static readonly Regex ciWhitespaceRegex = new Regex(
  @"\s+",
  RegexOptions.Compiled,
  CiRegexTimeout);

 public sealed class CloudInfraRadarSummary {
  public int total { get; set; }
  public int free_tier_count { get; set; }
  public int zero_egress_count { get; set; }
  public int ffd_verified_count { get; set; }
  public Dictionary<string, int> categories { get; set; }
 }

 public sealed class CloudInfraRadarItem {
  public string id { get; set; }
  public string name { get; set; }
  public string vendor { get; set; }
  public string category { get; set; }
  public bool has_free_tier { get; set; }
  public string free_quota_summary { get; set; }
  public string entry_paid_tier { get; set; }
  public decimal entry_usd_mo { get; set; }
  public decimal entry_cny_mo { get; set; }
  public string overage_metric { get; set; }
  public bool egress_free { get; set; }
  public bool cn_friendly { get; set; }
  public bool ffd_verified { get; set; }
  public string status_level { get; set; }
  public string url { get; set; }
  public string pitfall_note { get; set; }
 }

 public sealed class CloudInfraRadarPayload {
  public string updated_at { get; set; }
  public decimal usd_cny { get; set; }
  public CloudInfraRadarSummary summary { get; set; }
  public List<CloudInfraRadarItem> items { get; set; }
 }

 sealed class CloudInfraPlatformSpec {
  public string Id;
  public string Name;
  public string Vendor;
  public string Category;
  public bool HasFreeTier;
  public string FreeQuotaSummary;
  public string EntryPaidTier;
  public bool IsCnyBase;
  public decimal EntryBasePriceMo;
  public string OverageMetric;
  public bool EgressFree;
  public bool CnFriendly;
  public string Url;
  public string PitfallNote;
  public string[] StatusProviderKeys;
  public string[] FfdUrlPatterns;

  public CloudInfraPlatformSpec(
   string id,
   string name,
   string vendor,
   string category,
   bool hasFreeTier,
   string freeQuotaSummary,
   string entryPaidTier,
   bool isCnyBase,
   decimal entryBasePriceMo,
   string overageMetric,
   bool egressFree,
   bool cnFriendly,
   string url,
   string pitfallNote,
   string[] statusProviderKeys,
   string[] ffdUrlPatterns) {
   Id = id;
   Name = name;
   Vendor = vendor;
   Category = category;
   HasFreeTier = hasFreeTier;
   FreeQuotaSummary = freeQuotaSummary;
   EntryPaidTier = entryPaidTier;
   IsCnyBase = isCnyBase;
   EntryBasePriceMo = entryBasePriceMo;
   OverageMetric = overageMetric;
   EgressFree = egressFree;
   CnFriendly = cnFriendly;
   Url = url;
   PitfallNote = pitfallNote;
   StatusProviderKeys = statusProviderKeys;
   FfdUrlPatterns = ffdUrlPatterns;
  }
 }

 sealed class CiParsedLink {
  public string Host;
  public string HostAndPath;
  public CiParsedLink(string host, string hostAndPath) {
   Host = host;
   HostAndPath = hostAndPath;
  }
 }

 static readonly CloudInfraPlatformSpec[] ciPlatformCatalog = {
  // ===== 1. postgres_db (Serverless SQL / KV, 7 platforms) =====
  new CloudInfraPlatformSpec(
   "supabase", "Supabase", "Supabase", CiCatPostgresDb,
   true, "2项目·500MB DB·5GB出站·5万MAU",
   "Pro ($25/月)", false, 25m,
   "DB $0.125/GB · 出站 $0.09/GB",
   false, false,
   "https://supabase.com/pricing",
   "免费库7天无访问自动暂停;Pro含250GB出站,超额$0.09/GB",
   new string[] { "supabase" },
   new string[] { "supabase.com" }),

  new CloudInfraPlatformSpec(
   "neon-postgres", "Neon Postgres", "Neon", CiCatPostgresDb,
   true, "100项目·1GB/库·100 CU时·5GB出站",
   "Launch 按量 ($0起)", false, 0m,
   "计算 $0.106/CU时 · 存储 $0.35/GB",
   false, false,
   "https://neon.com/pricing",
   "缩容至零冷启动约0.5-2s;高频心跳轮询易耗尽CU小时",
   new string[] { "neon" },
   new string[] { "neon.com", "neon.tech" }),

  new CloudInfraPlatformSpec(
   "turso-sqlite", "Turso SQLite", "Turso", CiCatPostgresDb,
   true, "5GB存储·5亿行读·1000万行写/月",
   "Developer ($4.99/月)", false, 4.99m,
   "行读 $1/10亿 · 行写 $1/百万 · 存储 $0.75/GB",
   true, false,
   "https://turso.tech/pricing",
   "不按出站流量计费,但无索引全表扫描会瞬间击穿行读配额",
   new string[] { "turso" },
   new string[] { "turso.tech" }),

  new CloudInfraPlatformSpec(
   "tidb-serverless", "TiDB Serverless", "PingCAP", CiCatPostgresDb,
   true, "5GiB行存+5GiB列存·5000万RU/月",
   "Starter 按量 ($0起)", false, 0m,
   "RU $0.10/百万 · 存储 $0.20/GiB · 出站 $0.09/GB",
   false, true,
   "https://www.pingcap.com/tidb-cloud-pricing-details/",
   "兼容MySQL且中文文档完善;跨区公网出站与复杂JOIN耗RU快",
   new string[] { "tidb" },
   new string[] { "tidbcloud.com", "pingcap.com/tidb-cloud" }),

  new CloudInfraPlatformSpec(
   "upstash-redis", "Upstash Redis", "Upstash", CiCatPostgresDb,
   true, "250MB内存·50万命令/月·10GB流量",
   "Fixed ($10/月) / PAYG", false, 10m,
   "PAYG $0.20/10万命令 · 超200GB出站 $0.03/GB",
   false, false,
   "https://upstash.com/pricing/redis",
   "PAYG高频队列轮询命令数暴涨;持续高QPS改选Fixed更省",
   new string[] { "upstash" },
   new string[] { "upstash.com" }),

  new CloudInfraPlatformSpec(
   "mongodb-atlas", "MongoDB Atlas", "MongoDB", CiCatPostgresDb,
   true, "M0共享实例·512MB存储·限500连接",
   "Flex ($8/月起)", false, 8m,
   "Flex封顶$30/月 · 公网出站约 $0.09/GB",
   false, false,
   "https://www.mongodb.com/pricing",
   "M0不支持VPC对等与自动备份;跨云公网拉取数据出站费高",
   new string[] { "mongodb", "mongodb-atlas" },
   new string[] { "mongodb.com/cloud/atlas", "mongodb.com/atlas" }),

  new CloudInfraPlatformSpec(
   "cockroachdb-basic", "CockroachDB Basic", "Cockroach Labs", CiCatPostgresDb,
   true, "10GiB存储·5000万RU/月(按区可用)",
   "Basic 按量 ($0起)", false, 0m,
   "RU $0.20/百万 · 存储 $1.00/GiB · 出站 $0.09/GB",
   false, false,
   "https://www.cockroachlabs.com/pricing/",
   "多区域强一致写入延迟高且放大RU消耗;大表导入易触限",
   new string[] { "cockroachdb" },
   new string[] { "cockroachlabs.com" }),

  // ===== 2. vector_rag (Vector Database & RAG, 6 platforms) =====
  new CloudInfraPlatformSpec(
   "pinecone-serverless", "Pinecone Serverless", "Pinecone", CiCatVectorRag,
   true, "Starter 2GB·100万RU·200万WU/月",
   "Standard ($50/月最低消费)", false, 50m,
   "存储 $0.33/GB · RU $16/百万 · WU $4/百万",
   false, false,
   "https://www.pinecone.io/pricing/",
   "免费层仅us-east-1且到限硬拒;Standard有$50/月最低保底",
   new string[] { "pinecone" },
   new string[] { "pinecone.io" }),

  new CloudInfraPlatformSpec(
   "qdrant-cloud", "Qdrant Cloud", "Qdrant", CiCatVectorRag,
   true, "永久免费单节点·1GB RAM·4GB磁盘",
   "Standard (~$25/月起)", false, 25m,
   "按节点vCPU/RAM/磁盘小时计费 · 含云商出站",
   false, false,
   "https://qdrant.tech/pricing/",
   "免费节点28天不活跃会休眠删除;纯内存索引下RAM最先见顶",
   new string[] { "qdrant" },
   new string[] { "qdrant.tech" }),

  new CloudInfraPlatformSpec(
   "zilliz-cloud", "Zilliz Cloud (Milvus)", "Zilliz", CiCatVectorRag,
   true, "Starter 5GB·约100万向量·250万VCU",
   "Serverless 按量 ($0起)", false, 0m,
   "按VCU与存储按量计费 · 公网出站约 $0.09/GB",
   false, true,
   "https://zilliz.com/pricing",
   "Milvus生态成熟且支持新加坡/国内云;专用CU集群起步价较高",
   new string[] { "zilliz" },
   new string[] { "zilliz.com" }),

  new CloudInfraPlatformSpec(
   "weaviate-cloud", "Weaviate Cloud", "Weaviate", CiCatVectorRag,
   true, "永久免费集群·10万对象·1GB RAM",
   "Flex ($45/月起)", false, 45m,
   "按存储向量维度与对象量阶梯计费",
   false, false,
   "https://weaviate.io/pricing",
   "高维向量(1536/3072d)按维度乘数计费,未量化成本涨得快",
   new string[] { "weaviate" },
   new string[] { "weaviate.io" }),

  new CloudInfraPlatformSpec(
   "pgvector-supabase-neon", "pgvector (Supabase/Neon)", "PostgreSQL / pgvector", CiCatVectorRag,
   true, "随宿主免费层(500MB-1GB含向量索引)",
   "宿主付费 ($19-$25/月)", false, 25m,
   "HNSW索引占约2-3倍内存 · 随宿主出站 $0.09/GB",
   false, false,
   "https://supabase.com/modules/vector",
   "百万级以下RAG最省架构;HNSW建索引极吃RAM,小规格易OOM",
   new string[] { "supabase", "neon" },
   new string[] { "github.com/pgvector", "pgvector.org" }),

  new CloudInfraPlatformSpec(
   "cloudflare-vectorize", "Cloudflare Vectorize", "Cloudflare", CiCatVectorRag,
   true, "3000万查询维度/月·500万存储维度",
   "Workers Paid ($5/月起)", false, 5m,
   "查询 $0.01/百万维 · 存储 $0.05/亿维 · 零出站费",
   true, false,
   "https://developers.cloudflare.com/vectorize/platform/pricing/",
   "零出站费且紧耦合Workers,但单索引维度与元数据过滤较受限",
   new string[] { "cloudflare" },
   new string[] { "developers.cloudflare.com/vectorize" }),

  // ===== 3. edge_deploy (Edge Functions / Hosting / Object Storage, 8 platforms) =====
  new CloudInfraPlatformSpec(
   "cloudflare-workers-r2", "Cloudflare Workers + R2", "Cloudflare", CiCatEdgeDeploy,
   true, "Workers 10万请求/天 · R2 10GB零出站",
   "Workers Paid ($5/月)", false, 5m,
   "Workers $0.30/百万 · R2 $0.015/GB · 零出站费",
   true, true,
   "https://www.cloudflare.com/plans/developer-platform/",
   "R2零出站费完杀S3;但免费Worker限10ms CPU时间,大计算易超时",
   new string[] { "cloudflare" },
   new string[] { "developers.cloudflare.com/workers", "developers.cloudflare.com/r2" }),

  new CloudInfraPlatformSpec(
   "vercel", "Vercel", "Vercel", CiCatEdgeDeploy,
   true, "Hobby 100GB传输·限个人非商用项目",
   "Pro ($20/席位/月)", false, 20m,
   "超1TB快传 $0.15/GB · 函数按Active CPU计费",
   false, false,
   "https://vercel.com/pricing",
   "未配Spend Limit遭刷流量会爆账单;团队协作按人头收$20/席",
   new string[] { "vercel" },
   new string[] { "vercel.com" }),

  new CloudInfraPlatformSpec(
   "railway", "Railway", "Railway", CiCatEdgeDeploy,
   true, "Free含$1-$5试用额度·1vCPU/512MB",
   "Hobby ($5/月含$5额度)", false, 5m,
   "CPU $20/vCPU月 · RAM $10/GB月 · 出站 $0.05/GB",
   false, false,
   "https://railway.com/pricing",
   "免费额度用完即停机;常驻内存型AI后端按GB秒计费开销不低",
   new string[] { "railway" },
   new string[] { "railway.com", "railway.app" }),

  new CloudInfraPlatformSpec(
   "fly-io", "Fly.io", "Fly.io", CiCatEdgeDeploy,
   false, "无永久免费层(新号仅少量试用额度)",
   "PAYG (~$2.19/月起)", false, 2.19m,
   "256MB VM ~$2.19/月 · 亚太出站 $0.04-$0.12/GB",
   false, false,
   "https://fly.io/docs/about/pricing/",
   "已取消新账号永久免费机;独享IPv4收$2/月且亚太出站价翻倍",
   new string[] { "fly", "flyio" },
   new string[] { "fly.io" }),

  new CloudInfraPlatformSpec(
   "render", "Render", "Render", CiCatEdgeDeploy,
   true, "Hobby免费Web实例(15分钟无访问休眠)",
   "Starter ($7/月起)", false, 7m,
   "带宽超额 $0.15/GB · 团队Workspace另收$25/月",
   false, false,
   "https://render.com/pricing",
   "免费实例休眠冷启动长达30-60s;免费Postgres仅保留30天",
   new string[] { "render" },
   new string[] { "render.com" }),

  new CloudInfraPlatformSpec(
   "zeabur", "Zeabur", "Zeabur", CiCatEdgeDeploy,
   true, "Free $0(基础额度/1台外接服务)",
   "Developer ($5/月含额度)", false, 5m,
   "按vCPU/RAM/出站流量扣减额度 · 支持支付宝",
   false, true,
   "https://zeabur.com/pricing",
   "中文体验与亚太节点友好;注意平台2026年底业务调整/关停风险",
   new string[] { "zeabur" },
   new string[] { "zeabur.com" }),

  new CloudInfraPlatformSpec(
   "backblaze-b2", "Backblaze B2", "Backblaze", CiCatEdgeDeploy,
   true, "永久免费10GB对象存储·免入站费",
   "PAYG ($0起·$6/TB月)", false, 0m,
   "存储 $0.006/GB · 3倍存储内/经CF联盟零出站",
   true, false,
   "https://www.backblaze.com/cloud-storage/pricing",
   "套Cloudflare走Bandwidth Alliance可免出站;直连超3倍存量收$0.01/GB",
   new string[] { "backblaze" },
   new string[] { "backblaze.com/b2", "backblaze.com/cloud-storage" }),

  new CloudInfraPlatformSpec(
   "aliyun-fc-oss", "阿里云函数计算 FC / OSS", "阿里云", CiCatEdgeDeploy,
   true, "FC月度免费调用/CU试用额度+OSS按量",
   "按量付费 (¥0起)", true, 0m,
   "OSS标准存储 ¥0.12/GB · 公网下行 ¥0.50/GB",
   false, true,
   "https://www.aliyun.com/product/fc",
   "国内低延迟+支付宝发票齐全;OSS公网出站¥0.50/GB贵,须配CDN/流量包",
   new string[] { "aliyun" },
   new string[] { "aliyun.com", "alibabacloud.com" }),

  // ===== 4. auth_email (Auth / AI Web Search / Transactional Email, 5 platforms) =====
  new CloudInfraPlatformSpec(
   "clerk", "Clerk", "Clerk", CiCatAuthEmail,
   true, "Hobby 5万MRU免费·含预制登录UI",
   "Pro ($25/月)", false, 25m,
   "超额 $0.02/MRU · 企业SSO附加 $75/连接/月",
   true, false,
   "https://clerk.com/pricing",
   "免费版强制带Clerk角标;B2B多租户SAML与高MRU下月费飙升",
   new string[] { "clerk" },
   new string[] { "clerk.com", "clerk.dev" }),

  new CloudInfraPlatformSpec(
   "auth0", "Auth0", "Okta / Auth0", CiCatAuthEmail,
   true, "25,000 MAU·无限社交登录·1自定义域名",
   "B2C Essentials ($35/月)", false, 35m,
   "按MAU阶梯跳涨 · B2B Essentials $150/月起",
   true, false,
   "https://auth0.com/pricing",
   "超过免费MAU或启用MFA/B2B组织功能后陡崖式涨价,迁移成本高",
   new string[] { "auth0" },
   new string[] { "auth0.com" }),

  new CloudInfraPlatformSpec(
   "resend", "Resend", "Resend", CiCatAuthEmail,
   true, "3,000封/月·限100封/天·3自定义域名",
   "Pro ($20/月·5万封)", false, 20m,
   "超额 $0.90/千封 · 独立IP附加 $30/月",
   true, false,
   "https://resend.com/pricing",
   "免费层日限100封极易在注册高峰触顶;务必配齐SPF/DKIM/DMARC",
   new string[] { "resend" },
   new string[] { "resend.com" }),

  new CloudInfraPlatformSpec(
   "tavily-search", "Tavily AI Search API", "Tavily", CiCatAuthEmail,
   true, "Researcher 1,000次搜索积分/月(免卡)",
   "Project ($30/月·4000分)", false, 30m,
   "PAYG $0.008/积分 · Advanced搜索耗2积分",
   true, false,
   "https://tavily.com/pricing",
   "Advanced深度搜索与Extract消耗双倍积分;Agent循环调用需设预算上限",
   new string[] { "tavily" },
   new string[] { "tavily.com" }),

  new CloudInfraPlatformSpec(
   "jina-exa-search", "Jina Reader / Exa Search", "Jina AI / Exa", CiCatAuthEmail,
   true, "Jina 1000万免费Token · Exa $10体验金",
   "PAYG ($0起按量)", false, 0m,
   "Exa $4-$7/千次搜索 · Jina按返回Token计费",
   true, true,
   "https://exa.ai/pricing",
   "Jina抓取长网页单页常超7500 Token;Exa取正文与超10条结果另计费",
   new string[] { "jina", "exa" },
   new string[] { "jina.ai", "exa.ai" })
 };

 static bool CiRegexIsMatch(Regex regex, string input) {
  if (regex == null || string.IsNullOrEmpty(input)) return false;
  try {
   return regex.IsMatch(input);
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static string CiRegexReplace(Regex regex, string input, string replacement) {
  if (regex == null || string.IsNullOrEmpty(input)) return input ?? "";
  try {
   return regex.Replace(input, replacement);
  } catch (RegexMatchTimeoutException) {
   return input;
  }
 }

 static string CiCleanText(string raw, int maxLen) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  string s = CiRegexReplace(ciControlCharRegex, raw, " ");
  s = CiRegexReplace(ciWhitespaceRegex, s, " ").Trim();
  if (maxLen > 0 && s.Length > maxLen) {
   int cut = maxLen;
   if (cut > 0 && char.IsHighSurrogate(s[cut - 1])) cut--;
   s = s.Substring(0, cut).TrimEnd();
  }
  return s;
 }

 static decimal CiNormalizeDecimal(decimal value, int decimals) {
  decimal rounded = Math.Round(value, decimals, MidpointRounding.AwayFromZero);
  if (rounded == 0m) return 0m;
  string fmt = decimals <= 2 ? "0.##" : "0.####";
  decimal clean;
  if (decimal.TryParse(rounded.ToString(fmt, CultureInfo.InvariantCulture), NumberStyles.Number, CultureInfo.InvariantCulture, out clean)) {
   return clean;
  }
  return rounded;
 }

 static bool CiTryParseDecimal(object raw, out decimal value) {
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

 static string CiGetDictString(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return "";
  return Convert.ToString(obj, CultureInfo.InvariantCulture) ?? "";
 }

 static bool CiGetDictBool(Dictionary<string, object> dict, string key, bool fallback) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return fallback;
  if (obj is bool) return (bool)obj;
  string s = Convert.ToString(obj, CultureInfo.InvariantCulture);
  if (string.IsNullOrWhiteSpace(s)) return fallback;
  s = s.Trim();
  if (string.Equals(s, "true", StringComparison.OrdinalIgnoreCase) || s == "1") return true;
  if (string.Equals(s, "false", StringComparison.OrdinalIgnoreCase) || s == "0") return false;
  return fallback;
 }

 internal static bool CiTrySanitizeHttpsUrl(string rawUrl, out string safeUrl) {
  safeUrl = "";
  if (string.IsNullOrWhiteSpace(rawUrl)) return false;
  Uri parsed;
  if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out parsed)) return false;
  if (!IsSafeHttpsUri(parsed)) return false;
  safeUrl = parsed.AbsoluteUri;
  return true;
 }

 static bool CiTryReadUsdCnyFromFile(string path, out decimal rate) {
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
    var m = ciUsdCnyHeadRegex.Match(head);
    decimal parsed;
    if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)) {
     if (parsed >= CloudInfraMinUsdCny && parsed <= CloudInfraMaxUsdCny) {
      rate = CiNormalizeDecimal(parsed, 4);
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
    if (root != null && root.TryGetValue("usd_cny", out rateObj) && CiTryParseDecimal(rateObj, out parsedFull)) {
     if (parsedFull >= CloudInfraMinUsdCny && parsedFull <= CloudInfraMaxUsdCny) {
      rate = CiNormalizeDecimal(parsedFull, 4);
      return true;
     }
    }
   }
  } catch (Exception) { }
  return false;
 }

 internal static decimal ReadCloudInfraUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return CloudInfraFallbackUsdCny;
  string[] candidates = {
   Path.Combine(cacheDir, "live-sms-prices.json"),
   Path.Combine(cacheDir, "live-model-radar.json")
  };
  for (int i = 0; i < candidates.Length; i++) {
   decimal rate;
   if (CiTryReadUsdCnyFromFile(candidates[i], out rate)) {
    return rate;
   }
  }
  return CloudInfraFallbackUsdCny;
 }

 static string CiNormalizeStatusLevel(string rawLevel) {
  if (string.IsNullOrWhiteSpace(rawLevel)) return CiStatusUnknown;
  string s = rawLevel.Trim().ToLowerInvariant();
  if (s == CiStatusOk || s == "none" || s == "operational") return CiStatusOk;
  if (s == CiStatusWarn || s == "minor" || s == "degraded" || s == "degraded_performance" || s == "partial_outage") return CiStatusWarn;
  if (s == CiStatusErr || s == "error" || s == "major" || s == "critical" || s == "major_outage" || s == "outage") return CiStatusErr;
  return CiStatusUnknown;
 }

 static int CiStatusSeverityRank(string level) {
  if (level == CiStatusErr) return 3;
  if (level == CiStatusWarn) return 2;
  if (level == CiStatusOk) return 1;
  return 0;
 }

 internal static Dictionary<string, string> ParseCloudInfraApiStatusMap(string apiStatusJson) {
  var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
  if (!IsLikelyValidJson(apiStatusJson)) return map;
  try {
   var root = Codec().DeserializeObject(apiStatusJson) as Dictionary<string, object>;
   if (root == null) return map;
   object providersObj;
   if (!root.TryGetValue("providers", out providersObj)) return map;
   var providers = providersObj as IList;
   if (providers == null) return map;

   for (int i = 0; i < providers.Count; i++) {
    var pDict = providers[i] as Dictionary<string, object>;
    if (pDict == null) continue;
    string id = CiGetDictString(pDict, "id").Trim();
    if (string.IsNullOrEmpty(id)) continue;
    string level = CiNormalizeStatusLevel(CiGetDictString(pDict, "level"));
    if (level == CiStatusUnknown) {
     string indicator = CiGetDictString(pDict, "indicator");
     if (!string.IsNullOrWhiteSpace(indicator)) {
      level = CiNormalizeStatusLevel(indicator);
     }
    }
    string existing;
    if (!map.TryGetValue(id, out existing) || CiStatusSeverityRank(level) > CiStatusSeverityRank(existing)) {
     map[id] = level;
    }
   }
  } catch (Exception) {
   map.Clear();
  }
  return map;
 }

 static string CiResolveStatusLevel(CloudInfraPlatformSpec spec, Dictionary<string, string> statusMap) {
  if (spec == null || spec.StatusProviderKeys == null || statusMap == null || statusMap.Count == 0) {
   return CiStatusUnknown;
  }
  string best = CiStatusUnknown;
  int bestRank = 0;
  for (int i = 0; i < spec.StatusProviderKeys.Length; i++) {
   string key = spec.StatusProviderKeys[i];
   if (string.IsNullOrEmpty(key)) continue;
   string level;
   if (statusMap.TryGetValue(key, out level)) {
    int rank = CiStatusSeverityRank(level);
    if (rank > bestRank) {
     bestRank = rank;
     best = level;
    }
   }
  }
  return best;
 }

 static Dictionary<string, bool> ParseExistingCloudInfraFfdMap(string existingCacheJson) {
  var map = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
  if (!IsLikelyValidJson(existingCacheJson)) return map;
  try {
   var root = Codec().DeserializeObject(existingCacheJson) as Dictionary<string, object>;
   if (root == null) return map;
   object itemsObj;
   if (!root.TryGetValue("items", out itemsObj)) return map;
   var items = itemsObj as IList;
   if (items == null) return map;

   for (int i = 0; i < items.Count; i++) {
    var dict = items[i] as Dictionary<string, object>;
    if (dict == null) continue;
    string id = CiGetDictString(dict, "id").Trim();
    if (string.IsNullOrEmpty(id) || map.ContainsKey(id)) continue;
    map[id] = CiGetDictBool(dict, "ffd_verified", false);
   }
  } catch (Exception) {
   map.Clear();
  }
  return map;
 }

 static List<CiParsedLink> ParseFreeForDevLinks(string markdown, out bool ok) {
  var links = new List<CiParsedLink>();
  ok = false;
  if (string.IsNullOrWhiteSpace(markdown)) return links;
  if (CiRegexIsMatch(ciHtmlPrefixRegex, markdown)) return links;

  var seen = new HashSet<string>(StringComparer.Ordinal);
  try {
   var m = ciMarkdownLinkUrlRegex.Match(markdown);
   while (m.Success) {
    string rawUrl = m.Groups[1].Value;
    Uri uri;
    if (Uri.TryCreate(rawUrl, UriKind.Absolute, out uri)) {
     string scheme = uri.Scheme ?? "";
     if (string.Equals(scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
      || string.Equals(scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)) {
      string host = (uri.Host ?? "").ToLowerInvariant();
      if (host.StartsWith("www.", StringComparison.Ordinal)) {
       host = host.Substring(4);
      }
      if (host.Length > 0) {
       string path = (uri.AbsolutePath ?? "").ToLowerInvariant().TrimEnd('/');
       string hostAndPath = host + path;
       if (seen.Add(hostAndPath)) {
        links.Add(new CiParsedLink(host, hostAndPath));
       }
      }
     }
    }
    m = m.NextMatch();
   }
  } catch (RegexMatchTimeoutException) {
   if (links.Count == 0) {
    ok = false;
    return links;
   }
  }

  ok = links.Count > 0;
  return links;
 }

 static bool CiMatchesFreeForDevPattern(List<CiParsedLink> links, string pattern) {
  if (links == null || links.Count == 0 || string.IsNullOrWhiteSpace(pattern)) return false;
  string norm = pattern.Trim().ToLowerInvariant();
  if (norm.StartsWith("www.", StringComparison.Ordinal)) {
   norm = norm.Substring(4);
  }
  norm = norm.TrimEnd('/');
  if (norm.Length == 0) return false;

  bool hasPath = norm.IndexOf('/') >= 0;
  string dotSuffix = "." + norm;
  string pathPrefix = norm + "/";

  for (int i = 0; i < links.Count; i++) {
   var link = links[i];
   if (hasPath) {
    if (string.Equals(link.HostAndPath, norm, StringComparison.Ordinal)
     || link.HostAndPath.StartsWith(pathPrefix, StringComparison.Ordinal)) {
     return true;
    }
   } else {
    if (string.Equals(link.Host, norm, StringComparison.Ordinal)
     || link.Host.EndsWith(dotSuffix, StringComparison.Ordinal)) {
     return true;
    }
   }
  }
  return false;
 }

 static bool CiIsPlatformFfdVerified(CloudInfraPlatformSpec spec, List<CiParsedLink> links) {
  if (spec == null || spec.FfdUrlPatterns == null || links == null || links.Count == 0) return false;
  for (int i = 0; i < spec.FfdUrlPatterns.Length; i++) {
   if (CiMatchesFreeForDevPattern(links, spec.FfdUrlPatterns[i])) {
    return true;
   }
  }
  return false;
 }

 static CloudInfraRadarSummary BuildCloudInfraSummary(List<CloudInfraRadarItem> items) {
  var categories = new Dictionary<string, int>(4, StringComparer.Ordinal);
  categories[CiCatPostgresDb] = 0;
  categories[CiCatVectorRag] = 0;
  categories[CiCatEdgeDeploy] = 0;
  categories[CiCatAuthEmail] = 0;

  var summary = new CloudInfraRadarSummary {
   total = 0,
   free_tier_count = 0,
   zero_egress_count = 0,
   ffd_verified_count = 0,
   categories = categories
  };

  if (items == null) return summary;
  summary.total = items.Count;
  for (int i = 0; i < items.Count; i++) {
   var it = items[i];
   if (it == null) continue;
   if (it.has_free_tier) summary.free_tier_count++;
   if (it.egress_free) summary.zero_egress_count++;
   if (it.ffd_verified) summary.ffd_verified_count++;
   int cur;
   if (!string.IsNullOrEmpty(it.category) && categories.TryGetValue(it.category, out cur)) {
    categories[it.category] = cur + 1;
   }
  }
  return summary;
 }

 internal static string BuildCloudInfraRadarJson(
  string freeForDevMarkdown,
  string apiStatusJson,
  string existingCacheJson,
  decimal usdCny) {
  DateTime utcNow = DateTime.UtcNow;
  decimal safeUsdCny = (usdCny >= CloudInfraMinUsdCny && usdCny <= CloudInfraMaxUsdCny)
   ? CiNormalizeDecimal(usdCny, 4)
   : CloudInfraFallbackUsdCny;

  var statusMap = ParseCloudInfraApiStatusMap(apiStatusJson);
  var existingFfdMap = ParseExistingCloudInfraFfdMap(existingCacheJson);

  bool ffdOk;
  var ffdLinks = ParseFreeForDevLinks(freeForDevMarkdown, out ffdOk);

  var items = new List<CloudInfraRadarItem>(ciPlatformCatalog.Length);
  for (int i = 0; i < ciPlatformCatalog.Length; i++) {
   var spec = ciPlatformCatalog[i];
   string safeUrl;
   if (!CiTrySanitizeHttpsUrl(spec.Url, out safeUrl)) continue;

   decimal entryUsd;
   decimal entryCny;
   if (spec.EntryBasePriceMo <= 0m) {
    entryUsd = 0m;
    entryCny = 0m;
   } else if (spec.IsCnyBase) {
    entryCny = CiNormalizeDecimal(spec.EntryBasePriceMo, 2);
    entryUsd = CiNormalizeDecimal(spec.EntryBasePriceMo / safeUsdCny, 2);
   } else {
    entryUsd = CiNormalizeDecimal(spec.EntryBasePriceMo, 2);
    entryCny = CiNormalizeDecimal(spec.EntryBasePriceMo * safeUsdCny, 2);
   }

   bool ffdVerified;
   if (ffdOk) {
    ffdVerified = CiIsPlatformFfdVerified(spec, ffdLinks);
   } else {
    bool prevVerified;
    ffdVerified = existingFfdMap.TryGetValue(spec.Id, out prevVerified) && prevVerified;
   }

   items.Add(new CloudInfraRadarItem {
    id = spec.Id,
    name = spec.Name,
    vendor = spec.Vendor,
    category = spec.Category,
    has_free_tier = spec.HasFreeTier,
    free_quota_summary = spec.FreeQuotaSummary,
    entry_paid_tier = spec.EntryPaidTier,
    entry_usd_mo = entryUsd,
    entry_cny_mo = entryCny,
    overage_metric = spec.OverageMetric,
    egress_free = spec.EgressFree,
    cn_friendly = spec.CnFriendly,
    ffd_verified = ffdVerified,
    status_level = CiResolveStatusLevel(spec, statusMap),
    url = safeUrl,
    pitfall_note = spec.PitfallNote
   });
  }

  var payload = new CloudInfraRadarPayload {
   updated_at = utcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
   usd_cny = safeUsdCny,
   summary = BuildCloudInfraSummary(items),
   items = items
  };

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  if (utf8NoBom.GetByteCount(serialized) > CloudInfraMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = CiCleanText(payload.items[i].pitfall_note, 28);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > CloudInfraMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = "";
    payload.items[i].overage_metric = CiCleanText(payload.items[i].overage_metric, 24);
   }
   serialized = Codec().Serialize(payload);
  }

  return serialized;
 }

 static async Task<string> ReadCloudInfraBoundedStringAsync(HttpResponseMessage resp, int maxBytes, CancellationToken ct) {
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
    if (total > maxBytes) {
     return null;
    }
    ms.Write(buffer, 0, read);
   }
   return Encoding.UTF8.GetString(ms.ToArray());
  }
 }

 static async Task<string> FetchCloudInfraFreeForDevAsync(HttpClient primary, HttpClient fallback, string url) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(CloudInfraFfdTimeoutSeconds))) {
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
        attemptCts.CancelAfter(TimeSpan.FromSeconds(CloudInfraFfdPrimaryAttemptSeconds));
       }
       using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, "text/plain,text/markdown,*/*;q=0.8", attemptCts.Token)) {
        if (!resp.IsSuccessStatusCode) {
         if (hasFallback) continue;
         return null;
        }
        return await ReadCloudInfraBoundedStringAsync(resp, CloudInfraFfdMaxResponseBytes, attemptCts.Token);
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

 static string ReadCloudInfraOptionalFile(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   string content = File.ReadAllText(path, Encoding.UTF8);
   return IsLikelyValidJson(content) ? content : null;
  } catch (Exception) {
   return null;
  }
 }

 internal static async Task<string> BuildCloudInfraRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  string apiStatusRaw = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = ReadCloudInfraOptionalFile(Path.Combine(cacheDir, "live-cloud-infra.json"));
   apiStatusRaw = ReadCloudInfraOptionalFile(Path.Combine(cacheDir, "live-api-status.json"));
  }

  decimal usdCny = ReadCloudInfraUsdCny(cacheDir);
  string ffdRaw = await FetchCloudInfraFreeForDevAsync(primary, fallback, CloudInfraFreeForDevUrl);

  return await Task.Run(() => BuildCloudInfraRadarJson(ffdRaw, apiStatusRaw, existingRaw, usdCny));
 }

 internal static void SaveCloudInfraCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid cloud infra radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > CloudInfraMaxPayloadBytes) {
   throw new InvalidDataException("Cloud infra radar cache exceeds 30 KB limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  string livePath = Path.Combine(cacheDir, "live-cloud-infra.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncCloudInfraRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-cloud-infra.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, CloudInfraRadarTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["cloud-infra.jsonState"] = "ok";
    data["cloud-infra.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm");
   }
   return;
  }

  try {
   string payload = await BuildCloudInfraRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > CloudInfraMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["cloud-infra.jsonState"] = "error"; }
    }
    return;
   }
   SaveLiveCache("cloud-infra.json", payload);
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["cloud-infra.jsonState"] = "error"; }
   }
  }
 }
}
