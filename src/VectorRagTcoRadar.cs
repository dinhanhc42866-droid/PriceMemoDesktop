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
using System.Xml;

partial class PriceMemoLive {
 // ============================================================================
 // Vector RAG Full-Pipeline TCO & Quantization Radar (44th Engine)
 // ============================================================================

 internal static readonly TimeSpan VectorRagTcoTtl = TimeSpan.FromMinutes(360);

 const int RgtMaxPayloadBytes = 26624;
 const int RgtConcurrency = 4;
 const int RgtSourceTimeoutSeconds = 12;
 const int RgtPrimaryAttemptSeconds = 7;
 const int RgtMaxResponseBytes = 6 * 1024 * 1024;
 const int RgtMaxAtomEntries = 6;
 const int RgtMaxHfTopCount = 8;

 const decimal RgtFallbackUsdCny = 7.25m;
 const decimal RgtMinUsdCny = 6.0m;
 const decimal RgtMaxUsdCny = 8.5m;

 const decimal RgtFallbackVps2C4GUsdMo = 4.50m;
 const decimal RgtFallbackVps4C8GUsdMo = 7.50m;
 const decimal RgtFallbackVps8C16GUsdMo = 15.50m;

 const decimal RgtDefaultPineconeMinUsdMo = 50.00m;
 const decimal RgtDefaultEmbedSaasUsd1M = 0.13m;
 const decimal RgtDefaultRerankSaasUsd1K = 2.00m;

 // Baseline: 1M vectors x 1536d x INT8 x 10k queries/day (300k queries/mo)
 // Embedding monthly token ref: 25% monthly re-index (250k chunks x 500 tok = 125M) + 300k queries x 150 tok (45M) = 170M tok/mo
 const decimal RgtRefEmbedMillionTokensMo = 170.0m;
 // Reranker monthly searches ref: 10k queries/day x 30 days = 300k searches/mo (300 x 1K searches, ~5k tok/search = 1500M tok/mo)
 const decimal RgtRefRerankKiloSearchesMo = 300.0m;
 const decimal RgtRefRerankMillionTokensMo = 1500.0m;
 // 1M x 1536d raw FP32 + 25% HNSW overhead = 7.15 GB; INT8 (4x) = 1.79 GB; Binary (32x) = 0.22 GB
 const decimal RgtRefRam1MFp32Gb = 7.15m;
 const decimal RgtRefRam1MInt8Gb = 1.79m;
 const decimal RgtRefRam1MBinaryGb = 0.22m;

 const string RgtTrackEmbed = "embedding_api_local";
 const string RgtTrackIndex = "vector_quant_index";
 const string RgtTrackRerank = "reranker_hybrid";

 const string RgtHfEmbedTrendingUrl = "https://huggingface.co/api/models?pipeline_tag=feature-extraction&sort=trendingScore&direction=-1&limit=20";
 const string RgtQdrantAtomUrl = "https://github.com/qdrant/qdrant/releases.atom";

 static readonly TimeSpan rgtRegexTimeout = TimeSpan.FromMilliseconds(500);

 static readonly Regex rgtUsdCnyHeadRegex = new Regex(
  @"""(?:usd_cny|fx_usd_cny)""\s*:\s*([0-9]+(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  rgtRegexTimeout);

 static readonly Regex rgtReleaseTagUrlRegex = new Regex(
  @"/releases/tag/([^?#]+)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  rgtRegexTimeout);

 static readonly Regex rgtAtomIdTagRegex = new Regex(
  @"Repository/\d+/(.+)$",
  RegexOptions.Compiled,
  rgtRegexTimeout);

 static readonly Regex rgtRollingTagRegex = new Regex(
  @"^(?:nightly|latest|edge|dev|main|master|continuous|canary|snapshot|alpha|beta|b\d+)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  rgtRegexTimeout);

 static readonly Regex rgtPrereleaseTagRegex = new Regex(
  @"(?:-(?:alpha|beta|rc|pre|preview|canary|next|dev|snapshot)(?:[.\-_]?\d*)?|\.dev\d*$)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  rgtRegexTimeout);

 static readonly Regex rgtSemverExtractRegex = new Regex(
  @"(?:^|[/@_-]|v)(\d+\.\d+(?:\.\d+)?(?:-[0-9A-Za-z.-]+)?)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  rgtRegexTimeout);

 static readonly Regex rgtSafeHfRepoIdRegex = new Regex(
  @"^[A-Za-z0-9][A-Za-z0-9._-]{0,63}(?:/[A-Za-z0-9][A-Za-z0-9._-]{0,95})?$",
  RegexOptions.Compiled,
  rgtRegexTimeout);

 static readonly Regex rgtControlCharRegex = new Regex(
  @"[\r\n\t\x00-\x1F\x7F]+",
  RegexOptions.Compiled,
  rgtRegexTimeout);

 public sealed class RgtSourceStatus {
  public bool ok { get; set; }
  public string detail { get; set; }
  public string version { get; set; }
  public string released_at { get; set; }
  public int count { get; set; }
  public string url { get; set; }
 }

 public sealed class RgtSources {
  public RgtSourceStatus hf_embedding_trending { get; set; }
  public RgtSourceStatus qdrant_atom { get; set; }
 }

 public sealed class RgtHfEmbeddingItem {
  public string id { get; set; }
  public int likes { get; set; }
  public long downloads { get; set; }
  public decimal trending_score { get; set; }
  public string url { get; set; }
 }

 public sealed class RgtBenchmarks {
  public decimal vps_2c4g_cny_mo { get; set; }
  public string vps_2c4g_label { get; set; }
  public decimal vps_4c8g_cny_mo { get; set; }
  public string vps_4c8g_label { get; set; }
  public decimal vps_8c16g_cny_mo { get; set; }
  public string vps_8c16g_label { get; set; }
  public decimal ram_1m_fp32_gb { get; set; }
  public decimal ram_1m_int8_gb { get; set; }
  public decimal ram_1m_binary_gb { get; set; }
  public decimal pinecone_min_usd_mo { get; set; }
  public decimal pinecone_saas_1m_cny_mo { get; set; }
  public decimal embed_saas_1m_cny_mo { get; set; }
  public decimal rerank_saas_10k_cny_mo { get; set; }
  public int cloud_infra_vector_count { get; set; }
  public int model_radar_count { get; set; }
  public string basis_note { get; set; }
 }

 public sealed class RgtSummary {
  public int total { get; set; }
  public int embed_count { get; set; }
  public int index_count { get; set; }
  public int rerank_count { get; set; }
  public int selfhost_count { get; set; }
  public int binary_quant_count { get; set; }
  public int live_feeds_ok { get; set; }
  public int live_feeds_total { get; set; }
  public decimal max_monthly_saved_cny { get; set; }
  public decimal cheapest_vps_2c4g_cny { get; set; }
  public decimal cheapest_vps_4c8g_cny { get; set; }
  public decimal cheapest_vps_8c16g_cny { get; set; }
 }

 public sealed class RgtCatalogItem {
  public string id { get; set; }
  public string name { get; set; }
  public string track { get; set; }
  public string billing_model { get; set; }
  public string free_tier { get; set; }
  public bool supports_int8_quant { get; set; }
  public bool supports_binary_quant { get; set; }
  public bool selfhost_capable { get; set; }
  public decimal unit_price_usd { get; set; }
  public string unit_price_unit { get; set; }
  public decimal est_monthly_tco_1m_1536d_cny { get; set; }
  public decimal ram_required_gb_1m_fp32 { get; set; }
  public decimal ram_required_gb_1m_quant { get; set; }
  public decimal vs_saas_saved_cny_mo { get; set; }
  public string latest_version_or_trend { get; set; }
  public string released_at { get; set; }
  public bool source_matched { get; set; }
  public string quick_cmd { get; set; }
  public string pitfall_note { get; set; }
  public string url { get; set; }
 }

 public sealed class RgtRadarPayload {
  public string updated_at { get; set; }
  public decimal fx_usd_cny { get; set; }
  public RgtSources sources { get; set; }
  public List<RgtHfEmbeddingItem> hf_top_embeddings { get; set; }
  public RgtBenchmarks benchmarks { get; set; }
  public RgtSummary summary { get; set; }
  public List<RgtCatalogItem> items { get; set; }
 }

 internal sealed class RgtAtomReleaseInfo {
  public bool Ok;
  public string Version;
  public string ReleasedAt;
  public string ReleaseUrl;
 }

 internal sealed class RgtHfFeedResult {
  public bool Ok;
  public int RawCount;
  public List<RgtHfEmbeddingItem> Models;
 }

 sealed class RgtPriorItem {
  public string LatestVersionOrTrend;
  public string ReleasedAt;
 }

 sealed class RgtPriorCache {
  public RgtAtomReleaseInfo QdrantSource;
  public string HfDetail;
  public int HfCount;
  public List<RgtHfEmbeddingItem> HfModels;
  public Dictionary<string, RgtPriorItem> Items;
 }

 internal sealed class RgtVpsBench {
  public decimal Vps2C4GCnyMo;
  public string Vps2C4GLabel;
  public decimal Vps4C8GCnyMo;
  public string Vps4C8GLabel;
  public decimal Vps8C16GCnyMo;
  public string Vps8C16GLabel;
 }

 internal sealed class RgtCrossRefs {
  public decimal PineconeMinUsdMo;
  public int CloudInfraVectorCount;
  public int ModelRadarCount;
 }

 sealed class RgtCatalogSpec {
  public string Id;
  public string Name;
  public string Track;
  public string BillingModel;
  public string FreeTier;
  public bool SupportsInt8Quant;
  public bool SupportsBinaryQuant;
  public bool SelfhostCapable;
  public decimal UnitPriceUsd;
  public string UnitPriceUnit;
  public decimal RamFp32Gb;
  public decimal RamQuantGb;
  public string CostMode;
  public string LiveMatchKey;
  public string[] HfKeywords;
  public string QuickCmd;
  public string PitfallNote;
  public string Url;

  public RgtCatalogSpec(
   string id,
   string name,
   string track,
   string billingModel,
   string freeTier,
   bool supportsInt8Quant,
   bool supportsBinaryQuant,
   bool selfhostCapable,
   decimal unitPriceUsd,
   string unitPriceUnit,
   decimal ramFp32Gb,
   decimal ramQuantGb,
   string costMode,
   string liveMatchKey,
   string[] hfKeywords,
   string quickCmd,
   string pitfallNote,
   string url) {
   Id = id;
   Name = name;
   Track = track;
   BillingModel = billingModel;
   FreeTier = freeTier;
   SupportsInt8Quant = supportsInt8Quant;
   SupportsBinaryQuant = supportsBinaryQuant;
   SelfhostCapable = selfhostCapable;
   UnitPriceUsd = unitPriceUsd;
   UnitPriceUnit = unitPriceUnit;
   RamFp32Gb = ramFp32Gb;
   RamQuantGb = ramQuantGb;
   CostMode = costMode;
   LiveMatchKey = liveMatchKey;
   HfKeywords = hfKeywords;
   QuickCmd = quickCmd;
   PitfallNote = pitfallNote;
   Url = url;
  }
 }

 static readonly RgtCatalogSpec[] rgtCatalog = {
  // ===== 1. embedding_api_local (6) =====
  new RgtCatalogSpec(
   "openai-embed-3-small",
   "OpenAI text-embedding-3-small / 3-large",
   RgtTrackEmbed,
   "small $0.02/1M · large $0.13/1M (Batch 50%折)",
   "无常驻免费层 · 仅按实际 Token 计费 · 支持降维 Matryoshka",
   true, true, false,
   0.02m, "USD/1M tokens",
   0m, 0m,
   "embed_api", "", null,
   "curl -s https://api.openai.com/v1/embeddings -H \"Authorization: Bearer <KEY>\" -d '{\"model\":\"text-embedding-3-small\",\"input\":\"hello\",\"dimensions\":1024}'",
   "默认 3-large (3072d) 账单为 small 的 6.5 倍；建议传 dimensions=1024 兼顾检索精度与存储",
   "https://openai.com/api/pricing/"),

  new RgtCatalogSpec(
   "voyage-3-code",
   "Voyage-3 / voyage-code-3",
   RgtTrackEmbed,
   "voyage-3-lite $0.02/1M · voyage-3 $0.06/1M · code-3 $0.18/1M",
   "新账号赠送前 2 亿 (200M) Token 永久免费额度",
   true, true, false,
   0.06m, "USD/1M tokens",
   0m, 0m,
   "embed_api", "", null,
   "pip install voyageai && python -c \"import voyageai; vo=voyageai.Client(); print(vo.embed(['code'],model='voyage-code-3',output_dtype='int8'))\"",
   "原生输出 int8/binary 向量且代码检索榜领先；超出 2 亿免费额后需配置预算告警防全库重刷账单",
   "https://docs.voyageai.com/docs/pricing"),

  new RgtCatalogSpec(
   "jina-embeddings-v3",
   "Jina Embeddings v3 (8192 上下文多语向量)",
   RgtTrackEmbed,
   "按量约 $0.018/1M tokens · 支持 32d-1024d 动态降维",
   "注册即赠 1,000 万 Token 免费试用 · 支持开源自建权重",
   true, true, true,
   0.018m, "USD/1M tokens",
   2.20m, 0.58m,
   "embed_api", "hf_kw", new string[] { "jina" },
   "curl -s https://api.jina.ai/v1/embeddings -H \"Authorization: Bearer <KEY>\" -d '{\"model\":\"jina-embeddings-v3\",\"task\":\"retrieval.passage\",\"input\":[\"doc\"]}'",
   "原生内置 retrieval.query/passage 任务适配器且支持长文档 8K 切片；商业自建权重需留意 CC-BY-NC 协议",
   "https://jina.ai/embeddings/"),

  new RgtCatalogSpec(
   "cohere-embed-v35",
   "Cohere Embed v3.5 (企业多语/多模态基线)",
   RgtTrackEmbed,
   "$0.10/1M tokens · 原生输出 int8 / ubinary 量化向量",
   "Trial Key 免费限频测试 (禁商用) · Production 按量计费",
   true, true, false,
   0.10m, "USD/1M tokens",
   0m, 0m,
   "embed_api", "", null,
   "pip install cohere && python -c \"import cohere; co=cohere.ClientV2(); print(co.embed(model='embed-multilingual-v3.0',embedding_types=['int8'],texts=['hi']))\"",
   "企业级多语与图文检索精度稳定但单价偏高；高频全量重刷知识库建议切 Batch 或本地 TEI",
   "https://cohere.com/pricing"),

  new RgtCatalogSpec(
   "bge-m3-qwen3-local",
   "BGE-M3 / Qwen3-Embedding (本地 ONNX/TEI 零 Token 费)",
   RgtTrackEmbed,
   "Apache-2.0 / MIT 开源 $0 · 仅付自建 VPS 固定月租",
   "零按 Token 计费 · 支持稠密+稀疏+ColBERT 三路混合检索",
   true, true, true,
   0m, "USD/1M tokens",
   2.30m, 0.62m,
   "vps_2c4g", "hf_top", new string[] { "bge", "qwen", "embedding", "e5" },
   "docker run -d -p 8080:80 ghcr.io/huggingface/text-embeddings-inference:cpu-1.6 --model-id BAAI/bge-m3",
   "百万级以上文档重刷零 API 账单；CPU ONNX 批量入库吞吐约 30-80 句/秒，大批量导入可临时租按秒 GPU",
   "https://huggingface.co/BAAI/bge-m3"),

  new RgtCatalogSpec(
   "nomic-embed-v15-local",
   "Nomic Embed Text v1.5 (本地 ONNX / 低价 API)",
   RgtTrackEmbed,
   "本地 Apache-2.0 开源 $0 · 云端 API 约 $0.01/1M tokens",
   "Ollama / ONNX 永久免费离线运行 · 支持 64d-768d 弹性降维",
   true, true, true,
   0.01m, "USD/1M tokens",
   0.55m, 0.15m,
   "embed_local_low", "hf_kw", new string[] { "nomic" },
   "ollama pull nomic-embed-text && ollama run nomic-embed-text \"search_document: hello\"",
   "137M 轻量体量普通 2C4G VPS CPU 即可毫秒级响应；务必按规范加 search_query:/search_document: 前缀",
   "https://huggingface.co/nomic-ai/nomic-embed-text-v1.5"),

  // ===== 2. vector_quant_index (6) =====
  new RgtCatalogSpec(
   "qdrant-selfhost",
   "Qdrant (自建 VPS + INT8 4x / Binary 32x 量化)",
   RgtTrackIndex,
   "Apache-2.0 开源 $0 · 自建 VPS 固定月租 (Cloud 免费 1GB)",
   "不限集合与查询次数 · Scalar INT8 省 4x / Binary 省 32x 内存",
   true, true, true,
   0m, "USD/GB-mo",
   RgtRefRam1MFp32Gb, RgtRefRam1MInt8Gb,
   "index_qdrant_vps", "qdrant_atom", null,
   "docker run -d --name qdrant -p 6333:6333 -v ./qdrant_storage:/qdrant/storage qdrant/qdrant:latest",
   "1M×1536d 开 Scalar INT8 仅占 ~1.8GB 内存，2C4G 廉价 VPS 即可稳跑；Binary 量化建议配 oversampling=2 重打分",
   "https://github.com/qdrant/qdrant"),

  new RgtCatalogSpec(
   "pgvector-pgvectorscale",
   "PostgreSQL pgvector / pgvectorscale (DiskANN 自建)",
   RgtTrackIndex,
   "开源扩展 $0 · 复用现有业务 PG / 廉价 VPS 零额外集群",
   "StreamingDiskANN + SBQ 量化 · 磁盘索引内存占用压降 75%",
   true, true, true,
   0m, "USD/GB-mo",
   RgtRefRam1MFp32Gb, RgtRefRam1MInt8Gb,
   "index_pg_vps", "", null,
   "docker run -d --name pgvec -e POSTGRES_PASSWORD=demo -p 5432:5432 timescale/timescaledb-ha:pg17",
   "千万级以下免维护双库同步且支持 SQL 事务与权限联合过滤；原生 HNSW 建表极吃内存，务必升级 halfvec/DiskANN",
   "https://github.com/timescale/pgvectorscale"),

  new RgtCatalogSpec(
   "milvus-zilliz-serverless",
   "Milvus / Zilliz Serverless (弹性托管 / 自建集群)",
   RgtTrackIndex,
   "Serverless 按 VCU 与存储按量 (~$18/月起) · Milvus 开源自建 $0",
   "Zilliz Starter 免费 5GB (约 100 万向量 · 250 万 VCU)",
   true, true, true,
   0.04m, "USD/GB-mo",
   RgtRefRam1MFp32Gb, RgtRefRam1MInt8Gb,
   "index_zilliz", "", null,
   "curl -sfL https://raw.githubusercontent.com/milvus-io/milvus/master/scripts/standalone_embed.sh -o standalone_embed.sh && bash standalone_embed.sh start",
   "Milvus 生态成熟且支持新加坡/国内云节点；单机自建含 etcd/MinIO 组件内存基线偏高，建议 4C8G 起步",
   "https://zilliz.com/pricing"),

  new RgtCatalogSpec(
   "lancedb-s3-r2",
   "LanceDB (S3/R2 零服务器磁盘直读索引)",
   RgtTrackIndex,
   "Apache-2.0 嵌入式 $0 · R2 存储 $0.015/GB 零出站费",
   "CF R2 永久免费 10GB + 零流量费 · 免常驻向量数据库进程",
   true, true, true,
   0.015m, "USD/GB-mo",
   1.80m, 0.45m,
   "index_lancedb_r2", "", null,
   "pip install lancedb && python -c \"import lancedb; db=lancedb.connect('./rag_lance'); print(db.table_names())\"",
   "IVF-PQ 磁盘直读将千万级索引成本压至几美元对象存储；冷读首查 P99 略高于纯内存引擎，适合配合本地 NVMe 缓存",
   "https://lancedb.com/pricing/"),

  new RgtCatalogSpec(
   "turbopuffer-obj",
   "Turbopuffer (对象存储冷热分层向量引擎)",
   RgtTrackIndex,
   "存储 ~$0.33/GB/月 + 按扫描量计费 · 零 $50 最低保底",
   "按实际命名空间冷热分层计费 · 内置 BM25 混合检索",
   true, false, false,
   0.33m, "USD/GB-mo",
   2.40m, 0.72m,
   "index_turbopuffer", "", null,
   "pip install turbopuffer && python -c \"import turbopuffer as tpuf; print(tpuf.VERSION)\"",
   "海量多租户冷数据按对象存储价计费极省；首次冷命名空间加载需从对象存储预热到 NVMe 缓存 (~200-500ms)",
   "https://turbopuffer.com/pricing"),

  new RgtCatalogSpec(
   "pinecone-serverless",
   "Pinecone Serverless (官方托管 SaaS 基线)",
   RgtTrackIndex,
   "Standard $50/月最低保底 · 存储 $0.33/GB · RU $16/百万",
   "Starter 免费 2GB · 100 万 RU · 200 万 WU (仅限 us-east-1)",
   false, false, false,
   0.33m, "USD/GB-mo",
   RgtRefRam1MFp32Gb, RgtRefRam1MFp32Gb,
   "index_pinecone_base", "", null,
   "pip install pinecone && python -c \"from pinecone import Pinecone; print('Pinecone Serverless SDK ready')\"",
   "托管 SaaS 对照基线：Standard 档有 $50/月硬性最低消费，高维未量化且高频检索时 RU 读单元账单陡增",
   "https://www.pinecone.io/pricing/"),

  // ===== 3. reranker_hybrid (6) =====
  new RgtCatalogSpec(
   "cohere-rerank-35",
   "Cohere Rerank 3.5 (官方 SaaS 精排基线)",
   RgtTrackRerank,
   "$2.00 / 1,000 次精排检索 (10k/日 = $600/月)",
   "Trial 限频免费体验 · 商用全额按千次检索计费",
   false, false, false,
   2.00m, "USD/1K searches",
   0m, 0m,
   "rerank_cohere_base", "", null,
   "pip install cohere && python -c \"import cohere; co=cohere.ClientV2(); print(co.rerank(model='rerank-v3.5',query='rag',documents=['doc1'],top_n=3))\"",
   "RAG 隐形账单刺客基线：日均 1 万次检索月费直冲 $600，超百条候选文档还会按 100 档拆成多次计费",
   "https://cohere.com/pricing"),

  new RgtCatalogSpec(
   "voyage-rerank-2",
   "Voyage Rerank 2 (按 Token 计费高性价比精排)",
   RgtTrackRerank,
   "$0.05 / 1M tokens (约 $0.25/千次检索 · 比基准省 87%)",
   "新账号共享前 2 亿 (200M) Token 免费体验额度",
   false, false, false,
   0.05m, "USD/1M tokens",
   0m, 0m,
   "rerank_token_api", "", null,
   "pip install voyageai && python -c \"import voyageai; vo=voyageai.Client(); print(vo.rerank('rag',['doc1'],model='rerank-2',top_k=3))\"",
   "按实际候选文档 Token 计费而非固定次费，精简 top-k 切片长度即可直接砍半精排账单",
   "https://docs.voyageai.com/docs/pricing"),

  new RgtCatalogSpec(
   "jina-reranker-v2",
   "Jina Reranker v2-base-multilingual (多语精排)",
   RgtTrackRerank,
   "云 API ~$0.018/1M tokens (约 $0.09/千次) · 支持开源自建",
   "新号赠 1,000 万 Token · 支持中英日韩 100+ 语言与函数精排",
   true, false, true,
   0.018m, "USD/1M tokens",
   1.10m, 0.32m,
   "rerank_token_api", "hf_kw", new string[] { "jina-reranker" },
   "curl -s https://api.jina.ai/v1/rerank -H \"Authorization: Bearer <KEY>\" -d '{\"model\":\"jina-reranker-v2-base-multilingual\",\"query\":\"q\",\"documents\":[\"d1\"]}'",
   "云端按 Token 计费仅商业基线约 4.5%；若高频本地部署请注意商用权重授权范围",
   "https://jina.ai/reranker/"),

  new RgtCatalogSpec(
   "bge-reranker-v2-m3",
   "BGE-Reranker-v2-M3 (本地 CPU/GPU 开源精排 $0)",
   RgtTrackRerank,
   "MIT 开源权重 $0 · 4C8G VPS INT8 推理免调用次费",
   "零按次/Token 账单 · 中英混合长文本精排业内口碑极佳",
   true, false, true,
   0m, "USD/1K searches",
   2.20m, 0.60m,
   "vps_4c8g", "hf_kw", new string[] { "bge-reranker", "reranker" },
   "docker run -d -p 8081:80 ghcr.io/huggingface/text-embeddings-inference:cpu-1.6 --model-id BAAI/bge-reranker-v2-m3",
   "日均 1 万次精排对比商业 API 每月直省近四千元；CPU 建议仅对初筛 Top-15 精排并开 INT8 控延迟 <180ms",
   "https://huggingface.co/BAAI/bge-reranker-v2-m3"),

  new RgtCatalogSpec(
   "qwen3-reranker-local",
   "Qwen3-Reranker (本地自建 / 低价 API 精排)",
   RgtTrackRerank,
   "Apache-2.0 开源自建 $0 · 0.6B 轻量级 4C8G VPS 可稳跑",
   "开源 0.6B/4B/8B 全尺寸免费商用 · 支持指令化自定义相关性",
   true, false, true,
   0.01m, "USD/1M tokens",
   1.60m, 0.45m,
   "vps_4c8g", "hf_kw", new string[] { "qwen3-reranker", "qwen" },
   "vllm serve Qwen/Qwen3-Reranker-0.6B --task score --port 8082",
   "0.6B 量化版兼顾中文长文档与低算力开销；4B/8B 版本建议配按秒 Serverless GPU 处理高并发峰值",
   "https://huggingface.co/Qwen/Qwen3-Reranker-0.6B"),

  new RgtCatalogSpec(
   "flashrank-cpu-onnx",
   "FlashRank (4MB 超轻 CPU ONNX 零显卡精排)",
   RgtTrackRerank,
   "Apache-2.0 开源 $0 · 进程内零依赖直跑 (2C4G VPS)",
   "仅 4MB INT8 ONNX 模型 · 免 PyTorch/免 GPU · 毫秒级精排",
   true, false, true,
   0m, "USD/1K searches",
   0.04m, 0.01m,
   "vps_2c4g", "", null,
   "pip install flashrank && python -c \"from flashrank import Ranker,RerankRequest; r=Ranker(model_name='ms-marco-TinyBERT-L-2-v2'); print('FlashRank 4MB ready')\"",
   "体量仅 4MB 可直接嵌入现有后端进程免额外部署推理容器；中文长文场景建议选用内置多语 MiniLM 模型档",
   "https://github.com/PrithivirajDamodaran/FlashRank")
 };

 internal static decimal ClampVectorRagUsdCny(decimal rawRate) {
  if (rawRate <= 0m) return RgtFallbackUsdCny;
  if (rawRate < RgtMinUsdCny) return RgtMinUsdCny;
  if (rawRate > RgtMaxUsdCny) return RgtMaxUsdCny;
  return RgtRoundClean(rawRate, 4);
 }

 static decimal RgtRoundClean(decimal value, int decimals) {
  decimal rounded = Math.Round(value, decimals, MidpointRounding.AwayFromZero);
  if (rounded == 0m) return 0m;
  string fmt = decimals == 1 ? "0.#"
   : (decimals == 2 ? "0.##"
   : (decimals == 3 ? "0.###"
   : (decimals == 4 ? "0.####" : "0.######")));
  decimal clean;
  if (decimal.TryParse(rounded.ToString(fmt, CultureInfo.InvariantCulture), NumberStyles.Number, CultureInfo.InvariantCulture, out clean)) {
   return clean;
  }
  return rounded;
 }

 static string RgtCleanText(string raw, int maxLen) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  string s;
  try {
   s = rgtControlCharRegex.Replace(raw, " ").Trim();
  } catch (RegexMatchTimeoutException) {
   s = raw.Trim();
  }
  if (maxLen > 0 && s.Length > maxLen) {
   int cut = maxLen;
   if (cut > 0 && char.IsHighSurrogate(s[cut - 1])) cut--;
   s = s.Substring(0, cut).Trim();
  }
  return s;
 }

 static bool RgtTryParseDecimal(object raw, out decimal value) {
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

 static int RgtParseInt(object raw, int fallback) {
  if (raw == null) return fallback;
  if (raw is int) return (int)raw;
  if (raw is long) {
   long lv = (long)raw;
   if (lv >= int.MinValue && lv <= int.MaxValue) return (int)lv;
   return fallback;
  }
  decimal dv;
  if (RgtTryParseDecimal(raw, out dv)) {
   decimal r = Math.Round(dv, 0, MidpointRounding.AwayFromZero);
   if (r >= int.MinValue && r <= int.MaxValue) return (int)r;
  }
  return fallback;
 }

 static long RgtParseLong(object raw, long fallback) {
  if (raw == null) return fallback;
  if (raw is long) return (long)raw;
  if (raw is int) return (int)raw;
  decimal dv;
  if (RgtTryParseDecimal(raw, out dv)) {
   decimal r = Math.Round(dv, 0, MidpointRounding.AwayFromZero);
   if (r >= long.MinValue && r <= long.MaxValue) return (long)r;
  }
  return fallback;
 }

 static string RgtGetDictString(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return "";
  return Convert.ToString(obj, CultureInfo.InvariantCulture) ?? "";
 }

 static string RgtSanitizeHttpsUrl(string rawUrl) {
  if (string.IsNullOrWhiteSpace(rawUrl)) return "";
  Uri parsed;
  if (Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out parsed) && IsSafeHttpsUri(parsed)) {
   return parsed.AbsoluteUri;
  }
  return "";
 }

 static bool RgtIsSafeHfRepoId(string repoId) {
  if (string.IsNullOrWhiteSpace(repoId)) return false;
  string t = repoId.Trim();
  if (t.Length > 120 || t.IndexOf("..", StringComparison.Ordinal) >= 0) return false;
  try {
   return rgtSafeHfRepoIdRegex.IsMatch(t);
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static string RgtNormalizeIsoTimestamp(string raw) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  DateTimeOffset dt;
  if (DateTimeOffset.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt)) {
   return dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  }
  return RgtCleanText(raw, 24);
 }

 static bool RgtTryReadUsdCnyFromFxFile(string path, out decimal rate) {
  rate = 0m;
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
  try {
   string raw = ReadTextReadOnlyShared(path);
   if (!IsLikelyValidJson(raw)) return false;
   var root = Codec().DeserializeObject(raw) as Dictionary<string, object>;
   if (root == null) return false;

   object topObj;
   decimal parsed;
   if (root.TryGetValue("usd_cny", out topObj) && RgtTryParseDecimal(topObj, out parsed)) {
    if (parsed >= RgtMinUsdCny && parsed <= RgtMaxUsdCny) {
     rate = RgtRoundClean(parsed, 4);
     return true;
    }
   }

   object curObj;
   if (root.TryGetValue("currencies", out curObj)) {
    var list = curObj as IList;
    if (list != null) {
     for (int i = 0; i < list.Count; i++) {
      var cur = list[i] as Dictionary<string, object>;
      if (cur == null) continue;
      if (!string.Equals(RgtGetDictString(cur, "code").Trim(), "USD", StringComparison.OrdinalIgnoreCase)) continue;
      object cnyObj;
      if (cur.TryGetValue("cny_per_unit", out cnyObj) && RgtTryParseDecimal(cnyObj, out parsed)) {
       if (parsed >= RgtMinUsdCny && parsed <= RgtMaxUsdCny) {
        rate = RgtRoundClean(parsed, 4);
        return true;
       }
      }
      object upcObj;
      decimal upc;
      if (cur.TryGetValue("units_per_cny", out upcObj) && RgtTryParseDecimal(upcObj, out upc) && upc > 0.05m) {
       decimal inv = 1m / upc;
       if (inv >= RgtMinUsdCny && inv <= RgtMaxUsdCny) {
        rate = RgtRoundClean(inv, 4);
        return true;
       }
      }
     }
    }
   }
  } catch (Exception) { }
  return false;
 }

 static bool RgtTryReadUsdCnyFromHead(string path, out decimal rate) {
  rate = 0m;
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
  try {
   string head;
   using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
   using (var sr = new StreamReader(fs, Encoding.UTF8)) {
    char[] buf = new char[2048];
    int n = sr.Read(buf, 0, buf.Length);
    head = new string(buf, 0, n);
   }
   try {
    var m = rgtUsdCnyHeadRegex.Match(head);
    decimal parsed;
    if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)) {
     if (parsed >= RgtMinUsdCny && parsed <= RgtMaxUsdCny) {
      rate = RgtRoundClean(parsed, 4);
      return true;
     }
    }
   } catch (RegexMatchTimeoutException) { }
  } catch (Exception) { }
  return false;
 }

 internal static decimal ReadVectorRagTcoUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return RgtFallbackUsdCny;
  decimal rate;
  if (RgtTryReadUsdCnyFromFxFile(Path.Combine(cacheDir, "live-fx-payment.json"), out rate)) {
   return rate;
  }
  if (RgtTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-sms-prices.json"), out rate)) {
   return rate;
  }
  if (RgtTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-model-radar.json"), out rate)) {
   return rate;
  }
  return RgtFallbackUsdCny;
 }

 internal static RgtVpsBench ParseVectorRagVpsBenchmarks(string vpsRaw, decimal usdCny) {
  decimal safeFx = ClampVectorRagUsdCny(usdCny);
  var result = new RgtVpsBench {
   Vps2C4GCnyMo = RgtRoundClean(RgtFallbackVps2C4GUsdMo * safeFx, 2),
   Vps2C4GLabel = "2C4G 自建 VPS 基准",
   Vps4C8GCnyMo = RgtRoundClean(RgtFallbackVps4C8GUsdMo * safeFx, 2),
   Vps4C8GLabel = "4C8G 自建 VPS 基准",
   Vps8C16GCnyMo = RgtRoundClean(RgtFallbackVps8C16GUsdMo * safeFx, 2),
   Vps8C16GLabel = "8C16G 自建 VPS 基准"
  };

  if (string.IsNullOrWhiteSpace(vpsRaw) || !IsLikelyValidJson(vpsRaw)) return result;

  try {
   var root = Codec().DeserializeObject(vpsRaw) as Dictionary<string, object>;
   if (root == null) return result;
   object rowsObj;
   if (!root.TryGetValue("rows", out rowsObj)) return result;
   var rows = rowsObj as IList;
   if (rows == null || rows.Count == 0) return result;

   decimal best2C4GUsd = decimal.MaxValue;
   string best2C4GLabel = "";
   decimal best4C8GUsd = decimal.MaxValue;
   string best4C8GLabel = "";
   decimal best8C16GUsd = decimal.MaxValue;
   string best8C16GLabel = "";

   for (int i = 0; i < rows.Count; i++) {
    var row = rows[i] as Dictionary<string, object>;
    if (row == null) continue;
    object pObj, cObj, rObj;
    decimal priceUsd, vcpu, ramGb;
    if (!row.TryGetValue("price_usd_month", out pObj) || !RgtTryParseDecimal(pObj, out priceUsd) || priceUsd <= 0.2m) continue;
    if (!row.TryGetValue("vcpu", out cObj) || !RgtTryParseDecimal(cObj, out vcpu) || vcpu < 2m) continue;
    if (!row.TryGetValue("ram_gb", out rObj) || !RgtTryParseDecimal(rObj, out ramGb) || ramGb < 4m) continue;

    string prov = RgtCleanText(RgtGetDictString(row, "provider"), 24);
    string plan = RgtCleanText(RgtGetDictString(row, "plan"), 28);
    string baseLabel = string.IsNullOrEmpty(plan) ? prov : (prov + " " + plan);
    string specTag = " (" + Convert.ToInt32(Math.Floor(vcpu)).ToString(CultureInfo.InvariantCulture) + "C"
     + Convert.ToInt32(Math.Floor(ramGb)).ToString(CultureInfo.InvariantCulture) + "G)";

    if (vcpu >= 2m && ramGb >= 4m && priceUsd < best2C4GUsd) {
     best2C4GUsd = priceUsd;
     best2C4GLabel = baseLabel + specTag;
    }
    if (vcpu >= 4m && ramGb >= 8m && priceUsd < best4C8GUsd) {
     best4C8GUsd = priceUsd;
     best4C8GLabel = baseLabel + specTag;
    }
    if (vcpu >= 8m && ramGb >= 16m && priceUsd < best8C16GUsd) {
     best8C16GUsd = priceUsd;
     best8C16GLabel = baseLabel + specTag;
    }
   }

   if (best2C4GUsd < decimal.MaxValue) {
    result.Vps2C4GCnyMo = RgtRoundClean(best2C4GUsd * safeFx, 2);
    result.Vps2C4GLabel = RgtCleanText(best2C4GLabel, 44);
   }
   if (best4C8GUsd < decimal.MaxValue) {
    result.Vps4C8GCnyMo = RgtRoundClean(best4C8GUsd * safeFx, 2);
    result.Vps4C8GLabel = RgtCleanText(best4C8GLabel, 44);
   }
   if (best8C16GUsd < decimal.MaxValue) {
    result.Vps8C16GCnyMo = RgtRoundClean(best8C16GUsd * safeFx, 2);
    result.Vps8C16GLabel = RgtCleanText(best8C16GLabel, 44);
   }
  } catch (Exception) { }

  return result;
 }

 internal static RgtCrossRefs ParseVectorRagCrossReferences(string cloudInfraRaw, string modelRadarRaw) {
  var refs = new RgtCrossRefs {
   PineconeMinUsdMo = RgtDefaultPineconeMinUsdMo,
   CloudInfraVectorCount = 0,
   ModelRadarCount = 0
  };

  if (!string.IsNullOrWhiteSpace(cloudInfraRaw) && IsLikelyValidJson(cloudInfraRaw)) {
   try {
    var root = Codec().DeserializeObject(cloudInfraRaw) as Dictionary<string, object>;
    object itemsObj;
    if (root != null && root.TryGetValue("items", out itemsObj)) {
     var list = itemsObj as IList;
     if (list != null) {
      for (int i = 0; i < list.Count; i++) {
       var row = list[i] as Dictionary<string, object>;
       if (row == null) continue;
       string cat = RgtGetDictString(row, "category").Trim();
       if (string.Equals(cat, "vector_rag", StringComparison.OrdinalIgnoreCase)) {
        refs.CloudInfraVectorCount++;
        string id = RgtGetDictString(row, "id").Trim();
        if (string.Equals(id, "pinecone-serverless", StringComparison.OrdinalIgnoreCase)) {
         object usdObj;
         decimal usdVal;
         if (row.TryGetValue("entry_usd_mo", out usdObj) && RgtTryParseDecimal(usdObj, out usdVal) && usdVal >= 10m && usdVal <= 500m) {
          refs.PineconeMinUsdMo = RgtRoundClean(usdVal, 2);
         }
        }
       }
      }
     }
    }
   } catch (Exception) { }
  }

  if (!string.IsNullOrWhiteSpace(modelRadarRaw) && IsLikelyValidJson(modelRadarRaw)) {
   try {
    var root = Codec().DeserializeObject(modelRadarRaw) as Dictionary<string, object>;
    object modelsObj;
    if (root != null && root.TryGetValue("models", out modelsObj)) {
     var list = modelsObj as IList;
     if (list != null) refs.ModelRadarCount = list.Count;
    }
   } catch (Exception) { }
  }

  return refs;
 }

 static bool RgtIsRollingTag(string tag) {
  if (string.IsNullOrWhiteSpace(tag)) return true;
  try {
   return rgtRollingTagRegex.IsMatch(tag.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static bool RgtIsPrereleaseTag(string value) {
  if (string.IsNullOrWhiteSpace(value)) return false;
  try {
   return rgtPrereleaseTagRegex.IsMatch(value.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static string RgtExtractRawTag(string releaseUrl, string entryId) {
  if (!string.IsNullOrEmpty(releaseUrl)) {
   try {
    var m = rgtReleaseTagUrlRegex.Match(releaseUrl);
    if (m.Success) {
     string rawTag = m.Groups[1].Value;
     try { rawTag = Uri.UnescapeDataString(rawTag); } catch (Exception) { }
     return RgtCleanText(rawTag.Trim('/'), 64);
    }
   } catch (RegexMatchTimeoutException) { }
  }
  if (!string.IsNullOrEmpty(entryId)) {
   try {
    var m = rgtAtomIdTagRegex.Match(entryId);
    if (m.Success) {
     return RgtCleanText(m.Groups[1].Value.Trim('/'), 64);
    }
   } catch (RegexMatchTimeoutException) { }
  }
  return "";
 }

 static string RgtNormalizeReleaseTag(string rawTag) {
  string cleaned = RgtCleanText(rawTag, 36);
  if (string.IsNullOrEmpty(cleaned)) return "";
  try {
   var m = rgtSemverExtractRegex.Match(cleaned);
   if (m.Success) {
    return "v" + m.Groups[1].Value;
   }
  } catch (RegexMatchTimeoutException) { }
  return cleaned;
 }

 static string RgtExtractReleaseVersion(string releaseUrl, string entryId, string entryTitle) {
  string rawTag = RgtExtractRawTag(releaseUrl, entryId);
  if (!string.IsNullOrEmpty(rawTag)) {
   string norm = RgtNormalizeReleaseTag(rawTag);
   if (!string.IsNullOrEmpty(norm)) return norm;
  }
  return RgtNormalizeReleaseTag(entryTitle);
 }

 internal static RgtAtomReleaseInfo ParseQdrantReleaseAtom(string xmlRaw) {
  var result = new RgtAtomReleaseInfo { Ok = false, Version = "", ReleasedAt = "", ReleaseUrl = "" };
  if (string.IsNullOrWhiteSpace(xmlRaw)) return result;

  try {
   var settings = new XmlReaderSettings {
    DtdProcessing = DtdProcessing.Prohibit,
    XmlResolver = null,
    MaxCharactersInDocument = 8000000,
    IgnoreComments = true,
    IgnoreWhitespace = true
   };

   RgtAtomReleaseInfo firstCandidate = null;
   RgtAtomReleaseInfo nonRollingCandidate = null;
   RgtAtomReleaseInfo stableCandidate = null;
   int entriesSeen = 0;

   using (var sr = new StringReader(xmlRaw))
   using (var reader = XmlReader.Create(sr, settings)) {
    while (reader.Read()) {
     if (reader.NodeType == XmlNodeType.Element && string.Equals(reader.LocalName, "entry", StringComparison.Ordinal)) {
      entriesSeen++;
      string title = "";
      string updated = "";
      string entryId = "";
      string linkHref = "";

      if (!reader.IsEmptyElement) {
       int entryDepth = reader.Depth;
       bool moved = reader.Read();
       while (moved) {
        if (reader.NodeType == XmlNodeType.EndElement
         && reader.Depth == entryDepth
         && string.Equals(reader.LocalName, "entry", StringComparison.Ordinal)) {
         break;
        }
        if (reader.NodeType == XmlNodeType.Element && reader.Depth == entryDepth + 1) {
         string local = reader.LocalName;
         if (string.Equals(local, "content", StringComparison.Ordinal)) {
          reader.Skip();
          moved = !reader.EOF;
          continue;
         }
         if (string.Equals(local, "title", StringComparison.Ordinal)) {
          title = reader.ReadElementContentAsString();
          moved = !reader.EOF;
          continue;
         }
         if (string.Equals(local, "updated", StringComparison.Ordinal)) {
          updated = reader.ReadElementContentAsString();
          moved = !reader.EOF;
          continue;
         }
         if (string.Equals(local, "id", StringComparison.Ordinal)) {
          entryId = reader.ReadElementContentAsString();
          moved = !reader.EOF;
          continue;
         }
         if (string.Equals(local, "link", StringComparison.Ordinal)) {
          string rel = reader.GetAttribute("rel");
          string href = reader.GetAttribute("href");
          if (!string.IsNullOrWhiteSpace(href)
           && (string.IsNullOrEmpty(rel) || string.Equals(rel, "alternate", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(linkHref))) {
           linkHref = href.Trim();
          }
         }
        }
        moved = reader.Read();
       }
      }

      string safeLink = RgtSanitizeHttpsUrl(linkHref);
      if (string.IsNullOrEmpty(safeLink)) {
       safeLink = "https://github.com/qdrant/qdrant/releases";
      }
      string rawTag = RgtExtractRawTag(safeLink, entryId);
      string version = RgtExtractReleaseVersion(safeLink, entryId, title);
      string normDate = RgtNormalizeIsoTimestamp(updated);

      if (!string.IsNullOrEmpty(version)) {
       var cand = new RgtAtomReleaseInfo {
        Ok = true,
        Version = version,
        ReleasedAt = normDate,
        ReleaseUrl = safeLink
       };
       if (firstCandidate == null) firstCandidate = cand;

       bool isRolling = RgtIsRollingTag(version) || (!string.IsNullOrEmpty(rawTag) && RgtIsRollingTag(rawTag));
       bool isPrerelease = RgtIsPrereleaseTag(version) || RgtIsPrereleaseTag(rawTag) || RgtIsPrereleaseTag(title);

       if (!isRolling && nonRollingCandidate == null) {
        nonRollingCandidate = cand;
       }
       if (!isRolling && !isPrerelease) {
        stableCandidate = cand;
        break;
       }
      }

      if (entriesSeen >= RgtMaxAtomEntries) break;
     }
    }
   }

   if (stableCandidate != null) return stableCandidate;
   if (nonRollingCandidate != null) return nonRollingCandidate;
   if (firstCandidate != null) return firstCandidate;
  } catch (Exception) { }

  return result;
 }

 internal static RgtHfFeedResult ParseHfEmbeddingTrending(string jsonRaw) {
  var result = new RgtHfFeedResult {
   Ok = false,
   RawCount = 0,
   Models = new List<RgtHfEmbeddingItem>()
  };
  if (string.IsNullOrWhiteSpace(jsonRaw) || !IsLikelyValidJson(jsonRaw)) return result;

  try {
   var arr = Codec().DeserializeObject(jsonRaw) as IList;
   if (arr == null || arr.Count == 0) return result;
   result.RawCount = arr.Count;

   var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   for (int i = 0; i < arr.Count && result.Models.Count < RgtMaxHfTopCount; i++) {
    var row = arr[i] as Dictionary<string, object>;
    if (row == null) continue;
    string repoId = RgtCleanText(RgtGetDictString(row, "id"), 96);
    if (string.IsNullOrEmpty(repoId)) {
     repoId = RgtCleanText(RgtGetDictString(row, "modelId"), 96);
    }
    if (!RgtIsSafeHfRepoId(repoId)) continue;
    if (!seen.Add(repoId)) continue;

    string safeUrl = RgtSanitizeHttpsUrl("https://huggingface.co/" + repoId);
    if (string.IsNullOrEmpty(safeUrl)) continue;

    int likes = row.ContainsKey("likes") ? RgtParseInt(row["likes"], 0) : 0;
    if (likes < 0) likes = 0;
    long downloads = row.ContainsKey("downloads") ? RgtParseLong(row["downloads"], 0L) : 0L;
    if (downloads < 0L) downloads = 0L;
    decimal score = 0m;
    object scoreObj;
    if (row.TryGetValue("trendingScore", out scoreObj)) {
     RgtTryParseDecimal(scoreObj, out score);
     if (score < 0m) score = 0m;
    }

    result.Models.Add(new RgtHfEmbeddingItem {
     id = repoId,
     likes = likes,
     downloads = downloads,
     trending_score = RgtRoundClean(score, 1),
     url = safeUrl
    });
   }

   if (result.Models.Count > 0) {
    result.Ok = true;
   }
  } catch (Exception) {
   result.Ok = false;
   result.RawCount = 0;
   result.Models.Clear();
  }

  return result;
 }

 static RgtPriorCache ParseExistingVectorRagTcoCache(string existingRaw) {
  var prior = new RgtPriorCache {
   QdrantSource = null,
   HfDetail = "",
   HfCount = 0,
   HfModels = new List<RgtHfEmbeddingItem>(),
   Items = new Dictionary<string, RgtPriorItem>(24, StringComparer.OrdinalIgnoreCase)
  };
  if (string.IsNullOrWhiteSpace(existingRaw) || !IsLikelyValidJson(existingRaw)) return prior;

  try {
   var root = Codec().DeserializeObject(existingRaw) as Dictionary<string, object>;
   if (root == null) return prior;

   object srcObj;
   if (root.TryGetValue("sources", out srcObj)) {
    var srcDict = srcObj as Dictionary<string, object>;
    if (srcDict != null) {
     object qObj;
     if (srcDict.TryGetValue("qdrant_atom", out qObj)) {
      var qd = qObj as Dictionary<string, object>;
      if (qd != null) {
       string ver = RgtCleanText(RgtGetDictString(qd, "version"), 36);
       string relAt = RgtNormalizeIsoTimestamp(RgtGetDictString(qd, "released_at"));
       string sUrl = RgtSanitizeHttpsUrl(RgtGetDictString(qd, "url"));
       if (!string.IsNullOrEmpty(ver)) {
        prior.QdrantSource = new RgtAtomReleaseInfo {
         Ok = false,
         Version = ver,
         ReleasedAt = relAt,
         ReleaseUrl = sUrl
        };
       }
      }
     }
     object hfObj;
     if (srcDict.TryGetValue("hf_embedding_trending", out hfObj)) {
      var hd = hfObj as Dictionary<string, object>;
      if (hd != null) {
       prior.HfDetail = RgtCleanText(RgtGetDictString(hd, "detail"), 64);
       if (hd.ContainsKey("count")) prior.HfCount = RgtParseInt(hd["count"], 0);
      }
     }
    }
   }

   object hfListObj;
   if (root.TryGetValue("hf_top_embeddings", out hfListObj)) {
    var hfList = hfListObj as IList;
    if (hfList != null) {
     for (int i = 0; i < hfList.Count && prior.HfModels.Count < RgtMaxHfTopCount; i++) {
      var m = hfList[i] as Dictionary<string, object>;
      if (m == null) continue;
      string rid = RgtCleanText(RgtGetDictString(m, "id"), 96);
      if (!RgtIsSafeHfRepoId(rid)) continue;
      string safeUrl = RgtSanitizeHttpsUrl("https://huggingface.co/" + rid);
      if (string.IsNullOrEmpty(safeUrl)) continue;
      int likes = m.ContainsKey("likes") ? RgtParseInt(m["likes"], 0) : 0;
      long dls = m.ContainsKey("downloads") ? RgtParseLong(m["downloads"], 0L) : 0L;
      decimal ts = 0m;
      object tsObj;
      if (m.TryGetValue("trending_score", out tsObj)) RgtTryParseDecimal(tsObj, out ts);
      prior.HfModels.Add(new RgtHfEmbeddingItem {
       id = rid,
       likes = likes < 0 ? 0 : likes,
       downloads = dls < 0L ? 0L : dls,
       trending_score = RgtRoundClean(ts < 0m ? 0m : ts, 1),
       url = safeUrl
      });
     }
    }
   }

   object itemsObj;
   if (root.TryGetValue("items", out itemsObj)) {
    var list = itemsObj as IList;
    if (list != null) {
     for (int i = 0; i < list.Count; i++) {
      var row = list[i] as Dictionary<string, object>;
      if (row == null) continue;
      string id = RgtCleanText(RgtGetDictString(row, "id"), 48);
      if (string.IsNullOrEmpty(id)) continue;
      prior.Items[id] = new RgtPriorItem {
       LatestVersionOrTrend = RgtCleanText(RgtGetDictString(row, "latest_version_or_trend"), 48),
       ReleasedAt = RgtNormalizeIsoTimestamp(RgtGetDictString(row, "released_at"))
      };
     }
    }
   }
  } catch (Exception) {
   prior.QdrantSource = null;
   prior.HfModels.Clear();
   prior.Items.Clear();
  }

  return prior;
 }

 static decimal ComputeRgtBaselineMonthlyCny(
  RgtCatalogSpec spec,
  decimal safeFx,
  RgtVpsBench vpsBench,
  decimal pineconeMinUsdMo) {
  if (string.Equals(spec.CostMode, "embed_api", StringComparison.Ordinal)) {
   return RgtRoundClean(RgtRefEmbedMillionTokensMo * spec.UnitPriceUsd * safeFx, 2);
  }
  if (string.Equals(spec.CostMode, "embed_local_low", StringComparison.Ordinal)) {
   // Local ONNX on existing host / low-cost API fallback: compute API ref vs VPS
   return RgtRoundClean(RgtRefEmbedMillionTokensMo * spec.UnitPriceUsd * safeFx, 2);
  }
  if (string.Equals(spec.CostMode, "vps_2c4g", StringComparison.Ordinal)) {
   return vpsBench.Vps2C4GCnyMo;
  }
  if (string.Equals(spec.CostMode, "vps_4c8g", StringComparison.Ordinal)) {
   return vpsBench.Vps4C8GCnyMo;
  }
  if (string.Equals(spec.CostMode, "index_qdrant_vps", StringComparison.Ordinal)) {
   // 1M x 1536d x INT8 = 1.79 GB RAM -> fits cleanly on 2C4G VPS
   return vpsBench.Vps2C4GCnyMo;
  }
  if (string.Equals(spec.CostMode, "index_pg_vps", StringComparison.Ordinal)) {
   // 1M x 1536d with pgvectorscale DiskANN -> fits cleanly on 2C4G VPS
   return vpsBench.Vps2C4GCnyMo;
  }
  if (string.Equals(spec.CostMode, "index_zilliz", StringComparison.Ordinal)) {
   // Zilliz Serverless ~1M INT8 x 10k queries/day: storage + VCU ~$18/mo
   return RgtRoundClean(18.0m * safeFx, 2);
  }
  if (string.Equals(spec.CostMode, "index_lancedb_r2", StringComparison.Ordinal)) {
   // LanceDB on Cloudflare R2 (10GB free, zero egress) + lightweight compute share ~$2/mo
   return RgtRoundClean(2.0m * safeFx, 2);
  }
  if (string.Equals(spec.CostMode, "index_turbopuffer", StringComparison.Ordinal)) {
   // Turbopuffer object-storage warm index ~$15/mo for 1M INT8 x 10k/day
   return RgtRoundClean(15.0m * safeFx, 2);
  }
  if (string.Equals(spec.CostMode, "index_pinecone_base", StringComparison.Ordinal)) {
   // Pinecone Serverless Standard baseline: max($50 min, storage + 1.5M RU + 0.75M WU)
   decimal usageUsd = (7.37m * 0.33m) + (1.5m * 16.0m) + (0.75m * 4.0m);
   decimal totalUsd = usageUsd > pineconeMinUsdMo ? usageUsd : pineconeMinUsdMo;
   return RgtRoundClean(totalUsd * safeFx, 2);
  }
  if (string.Equals(spec.CostMode, "rerank_cohere_base", StringComparison.Ordinal)) {
   return RgtRoundClean(RgtRefRerankKiloSearchesMo * spec.UnitPriceUsd * safeFx, 2);
  }
  if (string.Equals(spec.CostMode, "rerank_token_api", StringComparison.Ordinal)) {
   return RgtRoundClean(RgtRefRerankMillionTokensMo * spec.UnitPriceUsd * safeFx, 2);
  }
  return vpsBench.Vps2C4GCnyMo;
 }

 static string RgtFindHfMatch(RgtCatalogSpec spec, RgtHfFeedResult hfFeed) {
  if (hfFeed == null || !hfFeed.Ok || hfFeed.Models == null || hfFeed.Models.Count == 0) return "";
  if (spec.HfKeywords != null && spec.HfKeywords.Length > 0) {
   for (int k = 0; k < spec.HfKeywords.Length; k++) {
    string kw = spec.HfKeywords[k];
    if (string.IsNullOrEmpty(kw)) continue;
    for (int m = 0; m < hfFeed.Models.Count; m++) {
     string mid = hfFeed.Models[m].id;
     if (!string.IsNullOrEmpty(mid) && mid.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0) {
      return "HF: " + RgtCleanText(mid, 38);
     }
    }
   }
  }
  if (string.Equals(spec.LiveMatchKey, "hf_top", StringComparison.Ordinal)) {
   return "HF #1: " + RgtCleanText(hfFeed.Models[0].id, 36);
  }
  return "";
 }

 internal static string BuildVectorRagTcoRadarJson(
  RgtHfFeedResult hfFeed,
  RgtAtomReleaseInfo qdrantRelease,
  string vpsPricesRaw,
  string cloudInfraRaw,
  string modelRadarRaw,
  string existingCacheRaw,
  decimal usdCny) {
  var prior = ParseExistingVectorRagTcoCache(existingCacheRaw);
  decimal safeFx = ClampVectorRagUsdCny(usdCny);

  bool hfOk = hfFeed != null && hfFeed.Ok && hfFeed.Models != null && hfFeed.Models.Count > 0;
  bool qdrantOk = qdrantRelease != null && qdrantRelease.Ok && !string.IsNullOrEmpty(qdrantRelease.Version);

  int liveFeedsOk = (hfOk ? 1 : 0) + (qdrantOk ? 1 : 0);
  // All-source failure guard: return null to preserve existing cache untouched.
  if (liveFeedsOk == 0) {
   return null;
  }

  List<RgtHfEmbeddingItem> hfTopList = hfOk ? hfFeed.Models : prior.HfModels;
  if (hfTopList == null) hfTopList = new List<RgtHfEmbeddingItem>();

  string qdrantUrl = qdrantOk
   ? RgtSanitizeHttpsUrl(qdrantRelease.ReleaseUrl)
   : (prior.QdrantSource != null ? RgtSanitizeHttpsUrl(prior.QdrantSource.ReleaseUrl) : "");
  if (string.IsNullOrEmpty(qdrantUrl)) {
   qdrantUrl = "https://github.com/qdrant/qdrant/releases";
  }

  var srcHf = new RgtSourceStatus {
   ok = hfOk,
   detail = hfOk
    ? ("Top: " + RgtCleanText(hfFeed.Models[0].id, 44))
    : (!string.IsNullOrEmpty(prior.HfDetail) ? prior.HfDetail : "cached"),
   version = hfOk ? RgtCleanText(hfFeed.Models[0].id, 38) : (hfTopList.Count > 0 ? RgtCleanText(hfTopList[0].id, 38) : ""),
   released_at = "",
   count = hfOk ? hfFeed.RawCount : prior.HfCount,
   url = "https://huggingface.co/models?pipeline_tag=feature-extraction&sort=trending"
  };

  var srcQdrant = new RgtSourceStatus {
   ok = qdrantOk,
   detail = qdrantOk ? ("Qdrant " + RgtCleanText(qdrantRelease.Version, 24)) : (prior.QdrantSource != null ? ("Cached " + prior.QdrantSource.Version) : ""),
   version = qdrantOk ? RgtCleanText(qdrantRelease.Version, 36) : (prior.QdrantSource != null ? RgtCleanText(prior.QdrantSource.Version, 36) : ""),
   released_at = qdrantOk ? RgtNormalizeIsoTimestamp(qdrantRelease.ReleasedAt) : (prior.QdrantSource != null ? RgtNormalizeIsoTimestamp(prior.QdrantSource.ReleasedAt) : ""),
   count = qdrantOk ? 1 : 0,
   url = qdrantUrl
  };

  var vpsBench = ParseVectorRagVpsBenchmarks(vpsPricesRaw, safeFx);
  var crossRefs = ParseVectorRagCrossReferences(cloudInfraRaw, modelRadarRaw);

  decimal embedSaasRefCny = RgtRoundClean(RgtRefEmbedMillionTokensMo * RgtDefaultEmbedSaasUsd1M * safeFx, 2);
  decimal pineconeUsageUsd = (7.37m * 0.33m) + (1.5m * 16.0m) + (0.75m * 4.0m);
  decimal pineconeTotalUsd = pineconeUsageUsd > crossRefs.PineconeMinUsdMo ? pineconeUsageUsd : crossRefs.PineconeMinUsdMo;
  decimal pineconeSaasRefCny = RgtRoundClean(pineconeTotalUsd * safeFx, 2);
  decimal rerankSaasRefCny = RgtRoundClean(RgtRefRerankKiloSearchesMo * RgtDefaultRerankSaasUsd1K * safeFx, 2);

  var items = new List<RgtCatalogItem>(rgtCatalog.Length);
  int embedCnt = 0;
  int indexCnt = 0;
  int rerankCnt = 0;
  int selfhostCnt = 0;
  int binaryQuantCnt = 0;
  decimal maxMonthlySaved = 0m;

  for (int i = 0; i < rgtCatalog.Length; i++) {
   var spec = rgtCatalog[i];
   string safeUrl = RgtSanitizeHttpsUrl(spec.Url);
   if (string.IsNullOrEmpty(safeUrl)) continue;

   RgtPriorItem priorItem = null;
   prior.Items.TryGetValue(spec.Id, out priorItem);

   string latestOrTrend = "";
   string releasedAt = "";
   bool sourceMatched = false;

   if (string.Equals(spec.LiveMatchKey, "qdrant_atom", StringComparison.Ordinal)) {
    if (qdrantOk) {
     latestOrTrend = RgtCleanText(qdrantRelease.Version, 36);
     releasedAt = RgtNormalizeIsoTimestamp(qdrantRelease.ReleasedAt);
     sourceMatched = true;
    } else if (priorItem != null && !string.IsNullOrEmpty(priorItem.LatestVersionOrTrend)) {
     latestOrTrend = RgtCleanText(priorItem.LatestVersionOrTrend, 36);
     releasedAt = RgtNormalizeIsoTimestamp(priorItem.ReleasedAt);
    } else if (prior.QdrantSource != null && !string.IsNullOrEmpty(prior.QdrantSource.Version)) {
     latestOrTrend = RgtCleanText(prior.QdrantSource.Version, 36);
     releasedAt = RgtNormalizeIsoTimestamp(prior.QdrantSource.ReleasedAt);
    }
   } else if (string.Equals(spec.LiveMatchKey, "hf_top", StringComparison.Ordinal)
    || string.Equals(spec.LiveMatchKey, "hf_kw", StringComparison.Ordinal)) {
    if (hfOk) {
     string matchedTrend = RgtFindHfMatch(spec, hfFeed);
     if (!string.IsNullOrEmpty(matchedTrend)) {
      latestOrTrend = matchedTrend;
      sourceMatched = true;
     }
    } else if (priorItem != null && !string.IsNullOrEmpty(priorItem.LatestVersionOrTrend)) {
     latestOrTrend = RgtCleanText(priorItem.LatestVersionOrTrend, 44);
     releasedAt = RgtNormalizeIsoTimestamp(priorItem.ReleasedAt);
    }
   }

   decimal estMonthlyCny = ComputeRgtBaselineMonthlyCny(spec, safeFx, vpsBench, crossRefs.PineconeMinUsdMo);
   decimal saasRefCny = string.Equals(spec.Track, RgtTrackEmbed, StringComparison.Ordinal) ? embedSaasRefCny
    : (string.Equals(spec.Track, RgtTrackIndex, StringComparison.Ordinal) ? pineconeSaasRefCny : rerankSaasRefCny);
   bool isBaseline = string.Equals(spec.Id, "pinecone-serverless", StringComparison.Ordinal)
    || string.Equals(spec.Id, "cohere-rerank-35", StringComparison.Ordinal);
   decimal savedCny = isBaseline ? 0m : RgtRoundClean(saasRefCny - estMonthlyCny, 2);
   if (savedCny < 0m) savedCny = 0m;

   if (string.Equals(spec.Track, RgtTrackEmbed, StringComparison.Ordinal)) embedCnt++;
   else if (string.Equals(spec.Track, RgtTrackIndex, StringComparison.Ordinal)) indexCnt++;
   else if (string.Equals(spec.Track, RgtTrackRerank, StringComparison.Ordinal)) rerankCnt++;

   if (spec.SelfhostCapable) selfhostCnt++;
   if (spec.SupportsBinaryQuant) binaryQuantCnt++;
   if (savedCny > maxMonthlySaved) maxMonthlySaved = savedCny;

   items.Add(new RgtCatalogItem {
    id = spec.Id,
    name = spec.Name,
    track = spec.Track,
    billing_model = RgtCleanText(spec.BillingModel, 64),
    free_tier = RgtCleanText(spec.FreeTier, 64),
    supports_int8_quant = spec.SupportsInt8Quant,
    supports_binary_quant = spec.SupportsBinaryQuant,
    selfhost_capable = spec.SelfhostCapable,
    unit_price_usd = RgtRoundClean(spec.UnitPriceUsd, 4),
    unit_price_unit = RgtCleanText(spec.UnitPriceUnit, 24),
    est_monthly_tco_1m_1536d_cny = estMonthlyCny,
    ram_required_gb_1m_fp32 = RgtRoundClean(spec.RamFp32Gb, 2),
    ram_required_gb_1m_quant = RgtRoundClean(spec.RamQuantGb, 2),
    vs_saas_saved_cny_mo = savedCny,
    latest_version_or_trend = latestOrTrend,
    released_at = releasedAt,
    source_matched = sourceMatched,
    quick_cmd = RgtCleanText(spec.QuickCmd, 140),
    pitfall_note = RgtCleanText(spec.PitfallNote, 76),
    url = safeUrl
   });
  }

  string nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  var payload = new RgtRadarPayload {
   updated_at = nowIso,
   fx_usd_cny = safeFx,
   sources = new RgtSources {
    hf_embedding_trending = srcHf,
    qdrant_atom = srcQdrant
   },
   hf_top_embeddings = hfTopList,
   benchmarks = new RgtBenchmarks {
    vps_2c4g_cny_mo = vpsBench.Vps2C4GCnyMo,
    vps_2c4g_label = vpsBench.Vps2C4GLabel,
    vps_4c8g_cny_mo = vpsBench.Vps4C8GCnyMo,
    vps_4c8g_label = vpsBench.Vps4C8GLabel,
    vps_8c16g_cny_mo = vpsBench.Vps8C16GCnyMo,
    vps_8c16g_label = vpsBench.Vps8C16GLabel,
    ram_1m_fp32_gb = RgtRefRam1MFp32Gb,
    ram_1m_int8_gb = RgtRefRam1MInt8Gb,
    ram_1m_binary_gb = RgtRefRam1MBinaryGb,
    pinecone_min_usd_mo = crossRefs.PineconeMinUsdMo,
    pinecone_saas_1m_cny_mo = pineconeSaasRefCny,
    embed_saas_1m_cny_mo = embedSaasRefCny,
    rerank_saas_10k_cny_mo = rerankSaasRefCny,
    cloud_infra_vector_count = crossRefs.CloudInfraVectorCount,
    model_radar_count = crossRefs.ModelRadarCount,
    basis_note = "基准口径：100万向量 x 1536维 x Scalar INT8 量化 x 日均1万次检索重排，联动实盘 2C4G/4C8G/8C16G VPS 底价"
   },
   summary = new RgtSummary {
    total = items.Count,
    embed_count = embedCnt,
    index_count = indexCnt,
    rerank_count = rerankCnt,
    selfhost_count = selfhostCnt,
    binary_quant_count = binaryQuantCnt,
    live_feeds_ok = liveFeedsOk,
    live_feeds_total = 2,
    max_monthly_saved_cny = RgtRoundClean(maxMonthlySaved, 2),
    cheapest_vps_2c4g_cny = vpsBench.Vps2C4GCnyMo,
    cheapest_vps_4c8g_cny = vpsBench.Vps4C8GCnyMo,
    cheapest_vps_8c16g_cny = vpsBench.Vps8C16GCnyMo
   },
   items = items
  };

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  // Progressive trimmer to hard-cap UTF-8 no BOM output <= 26,624 bytes
  if (utf8NoBom.GetByteCount(serialized) > RgtMaxPayloadBytes && payload.hf_top_embeddings != null && payload.hf_top_embeddings.Count > 5) {
   payload.hf_top_embeddings = payload.hf_top_embeddings.GetRange(0, 5);
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > RgtMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = RgtCleanText(payload.items[i].pitfall_note, 48);
    payload.items[i].billing_model = RgtCleanText(payload.items[i].billing_model, 44);
    payload.items[i].free_tier = RgtCleanText(payload.items[i].free_tier, 44);
    payload.items[i].quick_cmd = RgtCleanText(payload.items[i].quick_cmd, 96);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > RgtMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = RgtCleanText(payload.items[i].pitfall_note, 26);
    payload.items[i].billing_model = RgtCleanText(payload.items[i].billing_model, 32);
    payload.items[i].free_tier = RgtCleanText(payload.items[i].free_tier, 32);
    payload.items[i].quick_cmd = RgtCleanText(payload.items[i].quick_cmd, 64);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > RgtMaxPayloadBytes) {
   if (payload.hf_top_embeddings != null && payload.hf_top_embeddings.Count > 3) {
    payload.hf_top_embeddings = payload.hf_top_embeddings.GetRange(0, 3);
   }
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = "";
    payload.items[i].free_tier = RgtCleanText(payload.items[i].free_tier, 24);
    payload.items[i].quick_cmd = RgtCleanText(payload.items[i].quick_cmd, 48);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > RgtMaxPayloadBytes) {
   return null;
  }

  return serialized;
 }

 static async Task<string> ReadVectorRagBoundedStringAsync(HttpResponseMessage resp, int maxBytes, CancellationToken ct) {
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

 static async Task<string> FetchVectorRagEndpointAsync(HttpClient primary, HttpClient fallback, string url, string acceptHeader) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(RgtSourceTimeoutSeconds))) {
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
        attemptCts.CancelAfter(TimeSpan.FromSeconds(RgtPrimaryAttemptSeconds));
       }
       using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, acceptHeader, attemptCts.Token)) {
        if (!resp.IsSuccessStatusCode) {
         if (hasFallback) continue;
         return null;
        }
        return await ReadVectorRagBoundedStringAsync(resp, RgtMaxResponseBytes, attemptCts.Token);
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

 static string ReadVectorRagOptionalFile(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   string content = ReadTextReadOnlyShared(path);
   return IsLikelyValidJson(content) ? content : null;
  } catch (Exception) {
   return null;
  }
 }

 internal static async Task<string> BuildVectorRagTcoRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  string vpsRaw = null;
  string cloudInfraRaw = null;
  string modelRadarRaw = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = ReadVectorRagOptionalFile(Path.Combine(cacheDir, "live-rag-tco.json"));
   vpsRaw = ReadVectorRagOptionalFile(Path.Combine(cacheDir, "live-vps-prices.json"));
   if (string.IsNullOrEmpty(vpsRaw)) vpsRaw = ReadVectorRagOptionalFile(Path.Combine(cacheDir, "vps-prices.json"));
   cloudInfraRaw = ReadVectorRagOptionalFile(Path.Combine(cacheDir, "live-cloud-infra.json"));
   modelRadarRaw = ReadVectorRagOptionalFile(Path.Combine(cacheDir, "live-model-radar.json"));
  }
  decimal usdCny = ReadVectorRagTcoUsdCny(cacheDir);

  RgtHfFeedResult hfFeed = null;
  RgtAtomReleaseInfo qdrantRelease = null;

  using (var gate = new SemaphoreSlim(RgtConcurrency, RgtConcurrency)) {
   var tHf = RunThrottledAsync(gate, async () => {
    string jsonRaw = await FetchVectorRagEndpointAsync(primary, fallback, RgtHfEmbedTrendingUrl, "application/json,text/plain;q=0.8,*/*;q=0.5");
    if (!string.IsNullOrWhiteSpace(jsonRaw)) {
     hfFeed = await Task.Run(() => ParseHfEmbeddingTrending(jsonRaw));
    }
   });
   var tQdrant = RunThrottledAsync(gate, async () => {
    string xmlRaw = await FetchVectorRagEndpointAsync(primary, fallback, RgtQdrantAtomUrl, "application/atom+xml,application/xml,text/xml;q=0.9,*/*;q=0.8");
    if (!string.IsNullOrWhiteSpace(xmlRaw)) {
     qdrantRelease = await Task.Run(() => ParseQdrantReleaseAtom(xmlRaw));
    }
   });
   await Task.WhenAll(tHf, tQdrant);
  }

  return await Task.Run(() => BuildVectorRagTcoRadarJson(hfFeed, qdrantRelease, vpsRaw, cloudInfraRaw, modelRadarRaw, existingRaw, usdCny));
 }

 internal static void SaveVectorRagTcoCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid rag-tco radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > RgtMaxPayloadBytes) {
   throw new InvalidDataException("Vector RAG TCO radar cache exceeds 26624 byte limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  Directory.CreateDirectory(cacheDir);
  string livePath = Path.Combine(cacheDir, "live-rag-tco.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncVectorRagTcoRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-rag-tco.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, VectorRagTcoTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["rag-tco.jsonState"] = "ok";
    data["rag-tco.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm");
   }
   return;
  }

  try {
   string payload = await BuildVectorRagTcoRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > RgtMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["rag-tco.jsonState"] = "error"; }
    }
    return;
   }
   SaveLiveCache("rag-tco.json", payload);
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["rag-tco.jsonState"] = "error"; }
   }
  }
 }
}
