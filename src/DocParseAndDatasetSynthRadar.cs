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
 // PDF Layout Parsing & Synthetic Fine-Tune Dataset Workbench (45th Engine)
 // ============================================================================

 internal static readonly TimeSpan DocParseSynthTtl = TimeSpan.FromMinutes(360);

 const int DpsMaxPayloadBytes = 26624;
 const int DpsConcurrency = 4;
 const int DpsSourceTimeoutSeconds = 12;
 const int DpsPrimaryAttemptSeconds = 7;
 const int DpsMaxResponseBytes = 6 * 1024 * 1024;
 const int DpsMaxAtomEntries = 6;

 const decimal DpsFallbackUsdCny = 7.25m;
 const decimal DpsMinUsdCny = 6.0m;
 const decimal DpsMaxUsdCny = 8.5m;

 const decimal DpsFallbackGpu24GCnyHr = 1.20m;
 const decimal DpsFallbackCloudOcrStdUsd1K = 3.00m;
 const decimal DpsFallbackMistralOcrUsd1K = 1.00m;
 const decimal DpsFallbackCloudOcrPremiumUsd1K = 9.00m;

 const decimal DpsFallbackCommTeacherInUsd1M = 2.50m;
 const decimal DpsFallbackCommTeacherOutUsd1M = 10.00m;
 const decimal DpsFallbackDeepSeekInUsd1M = 0.27m;
 const decimal DpsFallbackDeepSeekOutUsd1M = 1.10m;
 const decimal DpsFallbackBatchLowInUsd1M = 0.15m;
 const decimal DpsFallbackBatchLowOutUsd1M = 0.60m;
 const decimal DpsFallbackBatchDiscountFactor = 0.50m;
 const decimal DpsFallbackCloudLabelUsd1KQa = 20.00m;
 const decimal DpsSelfHostVpsMonthUsd = 4.50m;

 // Baseline workload: 10,000 PDF pages + 25,000 synthetic QA pairs
 // Each QA pair: ~1,200 input tokens + ~400 output tokens => 25k QA = 30M input + 10M output (40M total tokens)
 const int DpsBaselinePages = 10000;
 const int DpsBaselineQaPairs = 25000;
 const decimal DpsInputMillionsPer25kQa = 30.0m;
 const decimal DpsOutputMillionsPer25kQa = 10.0m;

 const string DpsTrackParse = "pdf_layout_parse";
 const string DpsTrackSynth = "synthetic_distill_gen";
 const string DpsTrackLabel = "labeling_qa_curation";

 const string DpsMinerUAtomUrl = "https://github.com/opendatalab/MinerU/releases.atom";
 const string DpsDoclingAtomUrl = "https://github.com/DS4SD/docling/releases.atom";
 const string DpsMarkerAtomUrl = "https://github.com/datalab-to/marker/releases.atom";
 const string DpsLabelStudioAtomUrl = "https://github.com/HumanSignal/label-studio/releases.atom";

 static readonly TimeSpan dpsRegexTimeout = TimeSpan.FromMilliseconds(500);

 static readonly Regex dpsUsdCnyHeadRegex = new Regex(
  @"""(?:usd_cny|fx_usd_cny)""\s*:\s*([0-9]+(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  dpsRegexTimeout);

 static readonly Regex dpsReleaseTagUrlRegex = new Regex(
  @"/releases/tag/([^?#]+)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  dpsRegexTimeout);

 static readonly Regex dpsAtomIdTagRegex = new Regex(
  @"Repository/\d+/(.+)$",
  RegexOptions.Compiled,
  dpsRegexTimeout);

 static readonly Regex dpsReleasedSuffixRegex = new Regex(
  @"[-_](?:released|release)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  dpsRegexTimeout);

 static readonly Regex dpsRollingTagRegex = new Regex(
  @"^(?:nightly|latest|edge|dev|main|master|continuous|canary|snapshot|alpha|beta|b\d+)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  dpsRegexTimeout);

 static readonly Regex dpsPrereleaseTagRegex = new Regex(
  @"(?:-(?:alpha|beta|rc|pre|preview|canary|next|dev|snapshot)(?:[.\-_]?\d*)?|\.dev\d*$|(?:^|[._-])(?:a|b|rc)\d+$)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  dpsRegexTimeout);

 static readonly Regex dpsSemverExtractRegex = new Regex(
  @"(?:^|[/@_ -]|v)(\d+\.\d+(?:\.\d+)?(?:-[0-9A-Za-z.-]+)?)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  dpsRegexTimeout);

 static readonly Regex dpsControlCharRegex = new Regex(
  @"[\r\n\t\x00-\x1F\x7F]+",
  RegexOptions.Compiled,
  dpsRegexTimeout);

 public sealed class DpsSourceStatus {
  public bool ok { get; set; }
  public string detail { get; set; }
  public string version { get; set; }
  public string released_at { get; set; }
  public int count { get; set; }
  public string url { get; set; }
 }

 public sealed class DpsSources {
  public DpsSourceStatus mineru_atom { get; set; }
  public DpsSourceStatus docling_atom { get; set; }
  public DpsSourceStatus marker_atom { get; set; }
  public DpsSourceStatus label_studio_atom { get; set; }
 }

 public sealed class DpsBenchmarks {
  public decimal cheapest_24g_gpu_cny_hr { get; set; }
  public string cheapest_24g_gpu_label { get; set; }
  public decimal cloud_ocr_usd_1k_pages { get; set; }
  public decimal cloud_ocr_std_usd_1k_pages { get; set; }
  public decimal mistral_ocr_usd_1k_pages { get; set; }
  public decimal cloud_ocr_cny_1k_pages { get; set; }
  public string cloud_ocr_label { get; set; }
  public decimal teacher_commercial_usd_1m { get; set; }
  public decimal teacher_commercial_in_usd_1m { get; set; }
  public decimal teacher_commercial_out_usd_1m { get; set; }
  public string teacher_commercial_label { get; set; }
  public decimal teacher_deepseek_usd_1m { get; set; }
  public decimal teacher_deepseek_in_usd_1m { get; set; }
  public decimal teacher_deepseek_out_usd_1m { get; set; }
  public string teacher_deepseek_label { get; set; }
  public decimal teacher_batch_low_usd_1m { get; set; }
  public decimal teacher_batch_low_in_usd_1m { get; set; }
  public decimal teacher_batch_low_out_usd_1m { get; set; }
  public string teacher_batch_low_label { get; set; }
  public decimal batch_discount_factor { get; set; }
  public decimal cloud_label_usd_1k_qa { get; set; }
  public int baseline_pdf_pages { get; set; }
  public int baseline_qa_pairs { get; set; }
  public string basis_note { get; set; }
 }

 public sealed class DpsSummary {
  public int total { get; set; }
  public int parse_count { get; set; }
  public int synth_count { get; set; }
  public int label_count { get; set; }
  public int selfhost_count { get; set; }
  public int live_feeds_ok { get; set; }
  public int live_feeds_total { get; set; }
  public decimal max_saved_cny_baseline { get; set; }
  public decimal cheapest_24g_gpu_cny_hr { get; set; }
 }

 public sealed class DpsCatalogItem {
  public string id { get; set; }
  public string name { get; set; }
  public string track { get; set; }
  public string billing_model { get; set; }
  public string license { get; set; }
  public string free_tier { get; set; }
  public bool selfhost_gpu_capable { get; set; }
  public decimal unit_cost_usd { get; set; }
  public string unit_cost_label { get; set; }
  public int pages_per_gpu_hr { get; set; }
  public decimal est_cny_10k_pages_25k_qa { get; set; }
  public decimal vs_cloud_saved_cny { get; set; }
  public string latest_version { get; set; }
  public string released_at { get; set; }
  public bool source_matched { get; set; }
  public string quick_cmd { get; set; }
  public string pitfall_note { get; set; }
  public string url { get; set; }
 }

 public sealed class DpsRadarPayload {
  public string updated_at { get; set; }
  public decimal fx_usd_cny { get; set; }
  public DpsSources sources { get; set; }
  public DpsBenchmarks benchmarks { get; set; }
  public DpsSummary summary { get; set; }
  public List<DpsCatalogItem> items { get; set; }
 }

 internal sealed class DpsAtomReleaseInfo {
  public bool Ok;
  public string Version;
  public string ReleasedAt;
  public string ReleaseUrl;
 }

 sealed class DpsPriorItem {
  public string LatestVersion;
  public string ReleasedAt;
 }

 sealed class DpsPriorCache {
  public Dictionary<string, DpsAtomReleaseInfo> Sources;
  public Dictionary<string, DpsPriorItem> Items;
 }

 internal sealed class DpsGpu24GBench {
  public decimal CnyHr;
  public string Label;
 }

 internal sealed class DpsCloudOcrBench {
  public decimal StdUsd1K;
  public decimal PremiumUsd1K;
  public decimal MistralUsd1K;
  public string Label;
 }

 internal sealed class DpsTeacherBench {
  public decimal CommercialInUsd1M;
  public decimal CommercialOutUsd1M;
  public string CommercialLabel;
  public decimal DeepSeekInUsd1M;
  public decimal DeepSeekOutUsd1M;
  public string DeepSeekLabel;
  public decimal BatchLowInUsd1M;
  public decimal BatchLowOutUsd1M;
  public string BatchLowLabel;
  public decimal BatchDiscountFactor;
 }

 sealed class DpsModelRate {
  public string Id;
  public string Name;
  public decimal InputUsd1M;
  public decimal OutputUsd1M;
  public decimal BatchDiscountPct;
  public decimal BatchInputUsd1M;
 }

 sealed class DpsCatalogSpec {
  public string Id;
  public string Name;
  public string Track;
  public string BillingModel;
  public string License;
  public string FreeTier;
  public bool SelfhostGpuCapable;
  public int PagesPerGpuHr;
  public string CostMode;
  public string UnitCostLabel;
  public string AtomKey;
  public string QuickCmd;
  public string PitfallNote;
  public string Url;

  public DpsCatalogSpec(
   string id,
   string name,
   string track,
   string billingModel,
   string license,
   string freeTier,
   bool selfhostGpuCapable,
   int pagesPerGpuHr,
   string costMode,
   string unitCostLabel,
   string atomKey,
   string quickCmd,
   string pitfallNote,
   string url) {
   Id = id;
   Name = name;
   Track = track;
   BillingModel = billingModel;
   License = license;
   FreeTier = freeTier;
   SelfhostGpuCapable = selfhostGpuCapable;
   PagesPerGpuHr = pagesPerGpuHr;
   CostMode = costMode;
   UnitCostLabel = unitCostLabel;
   AtomKey = atomKey;
   QuickCmd = quickCmd;
   PitfallNote = pitfallNote;
   Url = url;
  }
 }

 static readonly DpsCatalogSpec[] dpsCatalog = {
  // ===== 1. pdf_layout_parse (6) =====
  new DpsCatalogSpec(
   "mineru-magic-pdf",
   "OpenDataLab MinerU (Magic-PDF GPU/CPU)",
   DpsTrackParse,
   "开源自建 $0 · 24GB GPU 批跑 (~600 页/小时)",
   "AGPL-3.0",
   "全功能开源离线解析 · 中文公式/多栏财报/跨页表格强项",
   true, 600, "parse_gpu_hr", "USD/GPU-hr", "mineru_atom",
   "pip install -U \"mineru[core]\" && mineru -p ./docs/ -o ./md_out -m auto",
   "复杂扫描件与双栏论文转 Markdown 精度领先；批跑万页租 24GB 显卡按小时计费比云端省超 95%",
   "https://github.com/opendatalab/MinerU"),

  new DpsCatalogSpec(
   "ibm-docling",
   "IBM Docling (MIT 本地 PDF/Office->MD/JSON)",
   DpsTrackParse,
   "MIT 商用开源 $0 · 24GB GPU 批跑 (~900 页/小时)",
   "MIT",
   "商用零许可障碍 · 一站式解析 PDF/DOCX/PPTX/HTML/图片",
   true, 900, "parse_gpu_hr", "USD/GPU-hr", "docling_atom",
   "pip install docling && docling ./input.pdf --to md --output ./out",
   "MIT 协议适合企业商用落盘；内置 TableFormer 表格结构还原快，CPU 亦可直接跑中小批次文档",
   "https://github.com/docling-project/docling"),

  new DpsCatalogSpec(
   "marker-surya-ocr",
   "Marker + Surya OCR (Datalab 高精度版面)",
   DpsTrackParse,
   "开源自建 $0 · 24GB GPU 批跑 (~720 页/小时)",
   "GPL-3.0 / 商用分层",
   "本地开源免费批跑 · 英文书籍/科研论文公式还原口碑极佳",
   true, 720, "parse_gpu_hr", "USD/GPU-hr", "marker_atom",
   "pip install marker-pdf && marker ./pdf_dir --output_dir ./md_out --workers 2",
   "英文长论文与多级标题还原细腻；商业营收超阈值需留意权重附加许可，大批量切多 worker 控显存",
   "https://github.com/datalab-to/marker"),

  new DpsCatalogSpec(
   "paddleocr-vl-ppstruct",
   "PaddleOCR-VL / PP-StructureV3 (中文版面表格)",
   DpsTrackParse,
   "Apache-2.0 开源 $0 · 高吞吐 GPU (~1,200 页/小时)",
   "Apache-2.0",
   "全开源免费商用 · 中文印章/竖排/票据/复杂合并单元格强项",
   true, 1200, "parse_gpu_hr", "USD/GPU-hr", "",
   "pip install paddleocr && paddleocr pp_structurev3 -i ./scan.pdf --save_path ./out",
   "中文扫描合同与密集表格识别吞吐最高；首次启动需下载版面+公式模型权重，建议离线打包镜像",
   "https://github.com/PaddlePaddle/PaddleOCR"),

  new DpsCatalogSpec(
   "mistral-ocr-api",
   "Mistral OCR API (云端按页解析基线)",
   DpsTrackParse,
   "$1.00 / 1K 页 (Batch 异步半价 $0.50/1K 页)",
   "Commercial API",
   "免运维按页计费 · 多语种公式与表格秒转 Markdown",
   false, 0, "parse_mistral_api", "USD/1K pages", "",
   "curl -s https://api.mistral.ai/v1/ocr -H \"Authorization: Bearer <KEY>\" -H \"Content-Type: application/json\" -d '{\"model\":\"mistral-ocr-latest\",\"document\":{\"type\":\"document_url\",\"document_url\":\"https://arxiv.org/pdf/2201.04234\"}}'",
   "无显卡团队中小规模 PDF 解析高性价比云基线；开启结构化注释字段会加价至 $2/1K 页",
   "https://mistral.ai/pricing"),

  new DpsCatalogSpec(
   "llamaparse-premium",
   "LlamaParse Premium (云端复杂文档托管基线)",
   DpsTrackParse,
   "Standard $3/1K 页 · Agentic/Premium $9+/1K 页",
   "Commercial SaaS",
   "Free 每月 10,000 Credits · 超额后多栏/图表模式扣 10-45 点/页",
   false, 0, "parse_cloud_baseline", "USD/1K pages", "",
   "pip install llama-parse && python -c \"from llama_parse import LlamaParse; print(LlamaParse(api_key='<KEY>',premium_mode=True).load_data('doc.pdf'))\"",
   "云端复杂文档解析费用对照基线：误开 Premium/Agentic 模式单页扣点数翻 3-15 倍，十万页账单陡增",
   "https://cloud.llamaindex.ai/"),

  // ===== 2. synthetic_distill_gen (6) =====
  new DpsCatalogSpec(
   "argilla-distilabel",
   "Argilla Distilabel (开源 SFT/DPO 合成流水线)",
   DpsTrackSynth,
   "开源编排 $0 · 仅付低价 Batch/本地 vLLM 教师算力",
   "Apache-2.0",
   "全开源零订阅 · 内置 Evol-Instruct / UltraFeedback / DPO 节点",
   true, 0, "synth_batch_low", "USD/1M tokens", "",
   "pip install \"distilabel[openai,vllm]\" && python -c \"import distilabel; print(distilabel.__version__)\"",
   "将 PDF 切片直接串成多阶段指令演化+裁判打分 DAG；开启缓存与 Batch 后端可防中途断线重烧 Token",
   "https://github.com/argilla-io/distilabel"),

  new DpsCatalogSpec(
   "bespoke-curator",
   "Bespoke Curator (高并发结构化数据蒸馏引擎)",
   DpsTrackSynth,
   "开源编排 $0 · 自动接 Batch API -50% 与断点缓存",
   "Apache-2.0",
   "零月租开源 · 原生支持结构化 JSON Schema 约束与并发限流",
   true, 0, "synth_batch_low", "USD/1M tokens", "",
   "pip install bespokelabs-curator && python -c \"from bespokelabs import curator; print('Curator ready')\"",
   "内置 SQLite 请求级缓存与 Batch 自动拆包，重跑提示词仅计算变更切片，避免十万条 QA 重复付费",
   "https://github.com/bespokelabsai/curator"),

  new DpsCatalogSpec(
   "nvidia-nemo-curator",
   "NVIDIA NeMo Curator (GPU 大规模清洗与合成)",
   DpsTrackSynth,
   "开源 $0 · 24GB GPU 批跑去重/脱敏 + 合成过滤",
   "Apache-2.0",
   "全开源免费商用 · GPU 加速 MinHash LSH 去重比 CPU 快 10x+",
   true, 0, "synth_gpu_curator", "USD/GPU-hr", "",
   "pip install nemo-curator && python -c \"import nemo_curator; print('NeMo Curator ready')\"",
   "百万级文档语料清洗、PII 脱敏与质量打分利器；依赖 RAPIDS/CUDA 环境，推荐直接拉官方容器镜像",
   "https://github.com/NVIDIA/NeMo-Curator"),

  new DpsCatalogSpec(
   "easydataset-pdf-qa",
   "EasyDataset (可视化文档切块->QA 微调数据台)",
   DpsTrackSynth,
   "开源自建 $0 · 接 DeepSeek/Qwen 等 OpenAI 兼容接口",
   "Apache-2.0",
   "本地 Docker/桌面免费运行 · 支持领域标签树与 Alpaca/ShareGPT 导出",
   true, 0, "synth_deepseek_offpeak", "USD/1M tokens", "",
   "docker run -d --name easy-dataset -p 1717:1717 -v ./local-db:/app/local-db ghcr.io/conardli/easy-dataset:latest",
   "适合垂直领域小团队把解析后的 Markdown 快速拆成高质量问答对；大批量建议切错峰/Batch 模型降本",
   "https://github.com/ConardLi/easy-dataset"),

  new DpsCatalogSpec(
   "deepseek-offpeak-distill",
   "DeepSeek-V3/R1 错峰教师蒸馏 (推理链 SFT)",
   DpsTrackSynth,
   "错峰半价 -50% · 低单价高质量中文/代码 CoT 蒸馏",
   "Commercial API",
   "按量无月保底 · 夜间错峰窗口叠加缓存读取极致控成本",
   false, 0, "synth_deepseek_offpeak", "USD/1M tokens", "",
   "curl -s https://api.deepseek.com/chat/completions -H \"Authorization: Bearer <KEY>\" -H \"Content-Type: application/json\" -d '{\"model\":\"deepseek-chat\",\"messages\":[{\"role\":\"user\",\"content\":\"Generate 3 QA pairs from doc\"}]}'",
   "高性价比推理与中文知识蒸馏教师；注意在错峰窗口批量调度，并校验合成 CoT 长度防止输出 Token 膨胀",
   "https://api-docs.deepseek.com/quick_start/pricing"),

  new DpsCatalogSpec(
   "batch-api-sft-pipeline",
   "Batch API 半价合成 SFT 流水线 (50%-Off 异步)",
   DpsTrackSynth,
   "24h 异步 Batch -50% · Qwen/Mini 教师批量蒸馏",
   "Commercial Batch API",
   "无固定机费 · 24 小时内异步落盘直接省去一半 Token 账单",
   false, 0, "synth_batch_low", "USD/1M tokens", "",
   "python -c \"import json; print(json.dumps({'custom_id':'qa-1','method':'POST','url':'/v1/chat/completions','body':{'model':'gpt-4o-mini','messages':[]}}))\"",
   "所有离线微调数据合成优先走 Batch JSONL 异步通道；单批文件上限 50K 行/200MB，须先做去重再提交",
   "https://platform.openai.com/docs/guides/batch"),

  // ===== 3. labeling_qa_curation (6) =====
  new DpsCatalogSpec(
   "label-studio-oss",
   "Label Studio Open-Source (自建多模态标注平台)",
   DpsTrackLabel,
   "Apache-2.0 开源 $0 · 轻量 VPS/Docker 自建零席位费",
   "Apache-2.0",
   "不限标注人数与样本量 · 支持 RLHF 偏好排序/SFT 精修/OCR 框选",
   true, 0, "label_selfhost_vps", "USD/mo host", "label_studio_atom",
   "docker run -d --name label-studio -p 8080:8080 -v ./ls-data:/label-studio/data heartexlabs/label-studio:latest",
   "开源版零席位费，但原生 SQLite 并发有限；超过 3 名标注员并行请切 PostgreSQL 并挂 ML Backend 预标注",
   "https://github.com/HumanSignal/label-studio"),

  new DpsCatalogSpec(
   "argilla-feedback-server",
   "Argilla Feedback Server (LLM 反馈与偏好对齐库)",
   DpsTrackLabel,
   "Apache-2.0 开源 $0 · 自建 Docker / HF Spaces 零月租",
   "Apache-2.0",
   "无限反馈记录 · 原生双向同步 HuggingFace Datasets 导出 DPO/SFT",
   true, 0, "label_selfhost_vps", "USD/mo host", "",
   "docker run -d --name argilla -p 6900:6900 argilla/argilla-quickstart:latest",
   "专攻大模型提示词审核、多回答排序与 RAG 忠实度人工抽检；配合 Distilabel 形成合成->抽检闭环",
   "https://github.com/argilla-io/argilla"),

  new DpsCatalogSpec(
   "cleanlab-oss-pruning",
   "Cleanlab Open-Source (脏标签/低质样本自动剪枝)",
   DpsTrackLabel,
   "AGPL-3.0 开源 $0 · 24GB GPU 跑向量置信度去噪 (~2h)",
   "AGPL-3.0",
   "本地 Python 免费自动筛查错标/近重复/离群指令，省 70%+ 人工复核",
   true, 0, "label_gpu_curation", "USD/GPU-hr", "",
   "pip install cleanlab && python -c \"import cleanlab; print(cleanlab.__version__)\"",
   "微调前先跑一轮置信度学习剔除 5-15% 幻觉与错标样本，常见效果增益大于盲目翻倍训练步数",
   "https://github.com/cleanlab/cleanlab"),

  new DpsCatalogSpec(
   "lilac-hf-curation",
   "Lilac / HF Dataset Curation (语义聚类与去重清洗)",
   DpsTrackLabel,
   "Apache-2.0 开源 $0 · GPU 向量语义聚类/PII 脱敏 (~2h)",
   "Apache-2.0",
   "直读 Parquet 与 HF Hub 数据集 · 零行数税与席位费",
   true, 0, "label_gpu_curation", "USD/GPU-hr", "",
   "pip install datasets datatrove && python -c \"import datasets; print(datasets.__version__)\"",
   "微调数据最怕高度相似 QA 导致过拟合；先做语义聚类降采样与 PII 脱敏再入库可大幅提质减量",
   "https://github.com/lilacai/lilac"),

  new DpsCatalogSpec(
   "cvat-selfhost-vision",
   "CVAT Self-Hosted (多模态/版面精修标注平台)",
   DpsTrackLabel,
   "MIT 开源 $0 · 自建 Docker + SAM/YOLO 自动预标注",
   "MIT",
   "MIT 开源无限任务 · 专精扫描件版面框/图表/VLM 视觉微调数据",
   true, 0, "label_selfhost_vps", "USD/mo host", "",
   "git clone https://github.com/cvat-ai/cvat && cd cvat && docker compose up -d",
   "视觉与文档版面框选效率极高；自建含 Redis/PG/OPA 多容器，建议配 4C8G 以上宿主机并定期清理缓存卷",
   "https://github.com/cvat-ai/cvat"),

  new DpsCatalogSpec(
   "managed-human-qa-saas",
   "Managed Human Annotation SaaS (Scale/Labelbox 托管基线)",
   DpsTrackLabel,
   "企业全托管标注/质检基线 (~$20/1K QA 抽检+席位)",
   "Enterprise SaaS",
   "按样本单价与企业席位阶梯计费 · 用于核算自建标注省钱幅度",
   false, 0, "label_cloud_baseline", "USD/1K QA", "",
   "pip install labelbox && python -c \"import labelbox; print('Labelbox SDK ready')\"",
   "全托管人工标注与企业平台对照基线：2.5 万条 QA 审核叠加席位费账单轻松破数千元，常规项目优先自建+抽检",
   "https://labelbox.com/pricing/")
 };

 internal static decimal ClampDocParseSynthUsdCny(decimal rawRate) {
  if (rawRate <= 0m) return DpsFallbackUsdCny;
  if (rawRate < DpsMinUsdCny) return DpsMinUsdCny;
  if (rawRate > DpsMaxUsdCny) return DpsMaxUsdCny;
  return DpsRoundClean(rawRate, 4);
 }

 static decimal DpsRoundClean(decimal value, int decimals) {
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

 static string DpsCleanText(string raw, int maxLen) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  string s;
  try {
   s = dpsControlCharRegex.Replace(raw, " ").Trim();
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

 static bool DpsTryParseDecimal(object raw, out decimal value) {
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

 static int DpsParseInt(object raw, int fallback) {
  if (raw == null) return fallback;
  if (raw is int) return (int)raw;
  if (raw is long) {
   long lv = (long)raw;
   if (lv >= int.MinValue && lv <= int.MaxValue) return (int)lv;
   return fallback;
  }
  decimal dv;
  if (DpsTryParseDecimal(raw, out dv)) {
   decimal r = Math.Round(dv, 0, MidpointRounding.AwayFromZero);
   if (r >= int.MinValue && r <= int.MaxValue) return (int)r;
  }
  return fallback;
 }

 static string DpsGetDictString(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return "";
  return Convert.ToString(obj, CultureInfo.InvariantCulture) ?? "";
 }

 static string DpsSanitizeHttpsUrl(string rawUrl) {
  if (string.IsNullOrWhiteSpace(rawUrl)) return "";
  Uri parsed;
  if (Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out parsed) && IsSafeHttpsUri(parsed)) {
   return parsed.AbsoluteUri;
  }
  return "";
 }

 static string DpsNormalizeIsoTimestamp(string raw) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  DateTimeOffset dt;
  if (DateTimeOffset.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt)) {
   return dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  }
  return DpsCleanText(raw, 24);
 }

 static bool DpsTryReadUsdCnyFromFxFile(string path, out decimal rate) {
  rate = 0m;
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
  try {
   string raw = ReadTextReadOnlyShared(path);
   if (!IsLikelyValidJson(raw)) return false;
   var root = Codec().DeserializeObject(raw) as Dictionary<string, object>;
   if (root == null) return false;

   object topObj;
   decimal parsed;
   if (root.TryGetValue("usd_cny", out topObj) && DpsTryParseDecimal(topObj, out parsed)) {
    if (parsed >= DpsMinUsdCny && parsed <= DpsMaxUsdCny) {
     rate = DpsRoundClean(parsed, 4);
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
      if (!string.Equals(DpsGetDictString(cur, "code").Trim(), "USD", StringComparison.OrdinalIgnoreCase)) continue;
      object cnyObj;
      if (cur.TryGetValue("cny_per_unit", out cnyObj) && DpsTryParseDecimal(cnyObj, out parsed)) {
       if (parsed >= DpsMinUsdCny && parsed <= DpsMaxUsdCny) {
        rate = DpsRoundClean(parsed, 4);
        return true;
       }
      }
      object upcObj;
      decimal upc;
      if (cur.TryGetValue("units_per_cny", out upcObj) && DpsTryParseDecimal(upcObj, out upc) && upc > 0.05m) {
       decimal inv = 1m / upc;
       if (inv >= DpsMinUsdCny && inv <= DpsMaxUsdCny) {
        rate = DpsRoundClean(inv, 4);
        return true;
       }
      }
     }
    }
   }
  } catch (Exception) { }
  return false;
 }

 static bool DpsTryReadUsdCnyFromHead(string path, out decimal rate) {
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
    var m = dpsUsdCnyHeadRegex.Match(head);
    decimal parsed;
    if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)) {
     if (parsed >= DpsMinUsdCny && parsed <= DpsMaxUsdCny) {
      rate = DpsRoundClean(parsed, 4);
      return true;
     }
    }
   } catch (RegexMatchTimeoutException) { }
  } catch (Exception) { }
  return false;
 }

 internal static decimal ReadDocParseSynthUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return DpsFallbackUsdCny;
  decimal rate;
  if (DpsTryReadUsdCnyFromFxFile(Path.Combine(cacheDir, "live-fx-payment.json"), out rate)) {
   return rate;
  }
  if (DpsTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-sms-prices.json"), out rate)) {
   return rate;
  }
  if (DpsTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-model-radar.json"), out rate)) {
   return rate;
  }
  return DpsFallbackUsdCny;
 }

 internal static DpsGpu24GBench ParseDocParseCheapest24GGpu(string gpuRaw) {
  var result = new DpsGpu24GBench {
   CnyHr = DpsFallbackGpu24GCnyHr,
   Label = "24GB GPU 基准 (RTX 3090/4090)"
  };
  if (string.IsNullOrWhiteSpace(gpuRaw) || !IsLikelyValidJson(gpuRaw)) return result;

  try {
   var root = Codec().DeserializeObject(gpuRaw) as Dictionary<string, object>;
   if (root == null) return result;
   object sumObj;
   if (root.TryGetValue("summary_by_gpu", out sumObj)) {
    var list = sumObj as IList;
    if (list != null) {
     decimal bestCny = decimal.MaxValue;
     string bestLabel = "";
     for (int i = 0; i < list.Count; i++) {
      var row = list[i] as Dictionary<string, object>;
      if (row == null) continue;
      int vram = row.ContainsKey("vram_gb") ? DpsParseInt(row["vram_gb"], 0) : 0;
      if (vram < 20 || vram > 24) continue;

      decimal spot = 0m, od = 0m;
      object sObj, oObj;
      if (row.TryGetValue("best_spot_cny_hr", out sObj)) DpsTryParseDecimal(sObj, out spot);
      if (row.TryGetValue("best_ondemand_cny_hr", out oObj)) DpsTryParseDecimal(oObj, out od);
      decimal price = 0m;
      if (spot > 0.1m && od > 0.1m) price = spot < od ? spot : od;
      else if (spot > 0.1m) price = spot;
      else if (od > 0.1m) price = od;

      if (price > 0.1m && price < 50m && price < bestCny) {
       bestCny = price;
       string gpuName = DpsCleanText(DpsGetDictString(row, "gpu"), 28);
       string prov = DpsCleanText(DpsGetDictString(row, "best_provider"), 20);
       bestLabel = string.IsNullOrEmpty(prov) ? gpuName : (gpuName + " · " + prov);
      }
     }
     if (bestCny < decimal.MaxValue) {
      result.CnyHr = DpsRoundClean(bestCny, 2);
      result.Label = DpsCleanText(string.IsNullOrEmpty(bestLabel) ? result.Label : bestLabel, 48);
     }
    }
   }
  } catch (Exception) { }

  return result;
 }

 internal static DpsCloudOcrBench ParseDocParseCloudOcrBaseline(string searchDocRaw) {
  var result = new DpsCloudOcrBench {
   StdUsd1K = DpsFallbackCloudOcrStdUsd1K,
   PremiumUsd1K = DpsFallbackCloudOcrPremiumUsd1K,
   MistralUsd1K = DpsFallbackMistralOcrUsd1K,
   Label = "LlamaParse Premium 云端解析基线"
  };
  if (string.IsNullOrWhiteSpace(searchDocRaw) || !IsLikelyValidJson(searchDocRaw)) return result;

  try {
   var root = Codec().DeserializeObject(searchDocRaw) as Dictionary<string, object>;
   object itemsObj;
   if (root == null || !root.TryGetValue("items", out itemsObj)) return result;
   var list = itemsObj as IList;
   if (list == null) return result;

   for (int i = 0; i < list.Count; i++) {
    var row = list[i] as Dictionary<string, object>;
    if (row == null) continue;
    string cat = DpsGetDictString(row, "category").Trim();
    if (!string.Equals(cat, "doc_ocr", StringComparison.OrdinalIgnoreCase)) continue;
    string id = DpsGetDictString(row, "id").Trim();
    object pObj;
    decimal price1kUsd;
    if (!row.TryGetValue("price_1k_usd", out pObj) || !DpsTryParseDecimal(pObj, out price1kUsd) || price1kUsd <= 0m || price1kUsd > 200m) {
     continue;
    }
    if (string.Equals(id, "mistral-ocr", StringComparison.OrdinalIgnoreCase)) {
     result.MistralUsd1K = DpsRoundClean(price1kUsd, 2);
    } else if (string.Equals(id, "llamaparse", StringComparison.OrdinalIgnoreCase)) {
     result.StdUsd1K = DpsRoundClean(price1kUsd, 2);
     decimal prem = DpsRoundClean(price1kUsd * 3.0m, 2);
     result.PremiumUsd1K = prem >= 6.0m ? prem : DpsFallbackCloudOcrPremiumUsd1K;
     result.Label = "LlamaParse Premium ($" + result.PremiumUsd1K.ToString("0.##", CultureInfo.InvariantCulture)
      + "/1K · Std $" + result.StdUsd1K.ToString("0.##", CultureInfo.InvariantCulture) + ")";
    }
   }
  } catch (Exception) { }

  return result;
 }

 internal static DpsTeacherBench ParseDocParseTeacherBenchmarks(string modelRadarRaw, string apiDiscountsRaw) {
  var bench = new DpsTeacherBench {
   CommercialInUsd1M = DpsFallbackCommTeacherInUsd1M,
   CommercialOutUsd1M = DpsFallbackCommTeacherOutUsd1M,
   CommercialLabel = "GPT-4o 商业教师基线",
   DeepSeekInUsd1M = DpsFallbackDeepSeekInUsd1M,
   DeepSeekOutUsd1M = DpsFallbackDeepSeekOutUsd1M,
   DeepSeekLabel = "DeepSeek-V3 错峰半价",
   BatchLowInUsd1M = DpsFallbackBatchLowInUsd1M,
   BatchLowOutUsd1M = DpsFallbackBatchLowOutUsd1M,
   BatchLowLabel = "Qwen/Mini Batch -50%",
   BatchDiscountFactor = DpsFallbackBatchDiscountFactor
  };

  var ratesById = new Dictionary<string, DpsModelRate>(128, StringComparer.OrdinalIgnoreCase);

  if (!string.IsNullOrWhiteSpace(modelRadarRaw) && IsLikelyValidJson(modelRadarRaw)) {
   try {
    var root = Codec().DeserializeObject(modelRadarRaw) as Dictionary<string, object>;
    object modelsObj;
    if (root != null && root.TryGetValue("models", out modelsObj)) {
     var list = modelsObj as IList;
     if (list != null) {
      for (int i = 0; i < list.Count; i++) {
       var row = list[i] as Dictionary<string, object>;
       if (row == null) continue;
       object freeObj;
       if (row.TryGetValue("is_free", out freeObj) && freeObj is bool && (bool)freeObj) continue;
       string id = DpsCleanText(DpsGetDictString(row, "id"), 80);
       if (string.IsNullOrEmpty(id)) continue;
       decimal inUsd = 0m, outUsd = 0m;
       object inObj, outObj;
       if (!row.TryGetValue("input_usd_1m", out inObj) || !DpsTryParseDecimal(inObj, out inUsd) || inUsd <= 0m) continue;
       if (!row.TryGetValue("output_usd_1m", out outObj) || !DpsTryParseDecimal(outObj, out outUsd) || outUsd <= 0m) continue;
       string name = DpsCleanText(DpsGetDictString(row, "name"), 54);
       ratesById[id] = new DpsModelRate {
        Id = id,
        Name = string.IsNullOrEmpty(name) ? id : name,
        InputUsd1M = inUsd,
        OutputUsd1M = outUsd,
        BatchDiscountPct = 0m,
        BatchInputUsd1M = 0m
       };
      }
     }
    }
   } catch (Exception) { }
  }

  decimal detectedBatchPct = 0m;
  if (!string.IsNullOrWhiteSpace(apiDiscountsRaw) && IsLikelyValidJson(apiDiscountsRaw)) {
   try {
    var root = Codec().DeserializeObject(apiDiscountsRaw) as Dictionary<string, object>;
    object itemsObj;
    if (root != null && root.TryGetValue("items", out itemsObj)) {
     var list = itemsObj as IList;
     if (list != null) {
      for (int i = 0; i < list.Count; i++) {
       var row = list[i] as Dictionary<string, object>;
       if (row == null) continue;
       string id = DpsCleanText(DpsGetDictString(row, "model_id"), 80);
       if (string.IsNullOrEmpty(id)) continue;
       decimal inUsd = 0m, batchPct = 0m, batchInUsd = 0m;
       object inObj, bpObj, biObj;
       if (row.TryGetValue("input_usd_1m", out inObj)) DpsTryParseDecimal(inObj, out inUsd);
       if (row.TryGetValue("batch_discount_pct", out bpObj)) DpsTryParseDecimal(bpObj, out batchPct);
       if (row.TryGetValue("batch_input_usd_1m", out biObj)) DpsTryParseDecimal(biObj, out batchInUsd);
       if (batchPct >= 20m && batchPct <= 80m && detectedBatchPct <= 0m) {
        detectedBatchPct = batchPct;
       }
       string name = DpsCleanText(DpsGetDictString(row, "name"), 54);
       DpsModelRate existing;
       if (ratesById.TryGetValue(id, out existing)) {
        if (batchPct > 0m && batchPct <= 90m) existing.BatchDiscountPct = batchPct;
        if (batchInUsd > 0m) existing.BatchInputUsd1M = batchInUsd;
        if (!string.IsNullOrEmpty(name)) existing.Name = name;
       } else if (inUsd > 0m) {
        ratesById[id] = new DpsModelRate {
         Id = id,
         Name = string.IsNullOrEmpty(name) ? id : name,
         InputUsd1M = inUsd,
         OutputUsd1M = inUsd * 4m,
         BatchDiscountPct = (batchPct > 0m && batchPct <= 90m) ? batchPct : 0m,
         BatchInputUsd1M = batchInUsd > 0m ? batchInUsd : 0m
        };
       }
      }
     }
    }
   } catch (Exception) { }
  }

  if (detectedBatchPct >= 20m && detectedBatchPct <= 80m) {
   bench.BatchDiscountFactor = DpsRoundClean(1m - detectedBatchPct / 100m, 2);
  }

  // 1. Commercial flagship teacher baseline (prefer openai/gpt-4o, then openai/gpt-4.1, then flagship >= $2/1M in)
  DpsModelRate commMatch = null;
  if (!ratesById.TryGetValue("openai/gpt-4o", out commMatch)) {
   ratesById.TryGetValue("openai/gpt-4.1", out commMatch);
  }
  if (commMatch == null) {
   foreach (var kv in ratesById) {
    var m = kv.Value;
    if (m.InputUsd1M >= 2.0m && m.InputUsd1M <= 4.0m && m.OutputUsd1M >= 6.0m && m.OutputUsd1M <= 16.0m) {
     commMatch = m;
     break;
    }
   }
  }
  if (commMatch != null) {
   bench.CommercialInUsd1M = DpsRoundClean(commMatch.InputUsd1M, 4);
   bench.CommercialOutUsd1M = DpsRoundClean(commMatch.OutputUsd1M, 4);
   bench.CommercialLabel = DpsCleanText(commMatch.Name, 36) + " (标准直连)";
  }

  // 2. DeepSeek V3 / R1 distillation teacher
  DpsModelRate dsMatch = null;
  if (!ratesById.TryGetValue("deepseek/deepseek-chat", out dsMatch)) {
   if (!ratesById.TryGetValue("deepseek/deepseek-chat-v3.1", out dsMatch)) {
    foreach (var kv in ratesById) {
     string lid = kv.Key.ToLowerInvariant();
     if (lid.IndexOf("deepseek", StringComparison.Ordinal) >= 0 && kv.Value.InputUsd1M >= 0.15m && kv.Value.InputUsd1M <= 0.80m) {
      if (dsMatch == null || kv.Value.InputUsd1M < dsMatch.InputUsd1M) dsMatch = kv.Value;
     }
    }
   }
  }
  if (dsMatch != null) {
   bench.DeepSeekInUsd1M = DpsRoundClean(dsMatch.InputUsd1M, 4);
   bench.DeepSeekOutUsd1M = DpsRoundClean(dsMatch.OutputUsd1M, 4);
   bench.DeepSeekLabel = DpsCleanText(dsMatch.Name, 32) + " (错峰 -50%)";
  }

  // 3. Cheapest Qwen / GPT-4o-mini Batch teacher
  DpsModelRate batchMatch = null;
  decimal bestBatchBlended = decimal.MaxValue;
  foreach (var kv in ratesById) {
   var m = kv.Value;
   string lid = kv.Key.ToLowerInvariant();
   bool isCandidate = lid.IndexOf("gpt-4o-mini", StringComparison.Ordinal) >= 0
    || lid.IndexOf("qwen", StringComparison.Ordinal) >= 0
    || lid.IndexOf("gpt-5.4-nano", StringComparison.Ordinal) >= 0
    || lid.IndexOf("gpt-4.1-mini", StringComparison.Ordinal) >= 0;
   if (!isCandidate) continue;
   if (m.InputUsd1M < 0.05m || m.InputUsd1M > 0.60m) continue;
   if (m.BatchDiscountPct <= 0m && lid.IndexOf("gpt-4o-mini", StringComparison.Ordinal) < 0) continue;

   decimal factor = (m.BatchDiscountPct >= 20m && m.BatchDiscountPct <= 80m)
    ? (1m - m.BatchDiscountPct / 100m)
    : bench.BatchDiscountFactor;
   decimal effIn = m.BatchInputUsd1M > 0m ? m.BatchInputUsd1M : (m.InputUsd1M * factor);
   decimal effOut = m.OutputUsd1M * factor;
   decimal blended = 0.75m * effIn + 0.25m * effOut;
   if (blended > 0.01m && blended < bestBatchBlended) {
    bestBatchBlended = blended;
    batchMatch = m;
   }
  }
  if (batchMatch != null) {
   decimal factor = (batchMatch.BatchDiscountPct >= 20m && batchMatch.BatchDiscountPct <= 80m)
    ? (1m - batchMatch.BatchDiscountPct / 100m)
    : bench.BatchDiscountFactor;
   bench.BatchLowInUsd1M = DpsRoundClean(batchMatch.BatchInputUsd1M > 0m ? batchMatch.BatchInputUsd1M : (batchMatch.InputUsd1M * factor), 4);
   bench.BatchLowOutUsd1M = DpsRoundClean(batchMatch.OutputUsd1M * factor, 4);
   int pct = (int)Math.Round((1m - factor) * 100m, 0, MidpointRounding.AwayFromZero);
   bench.BatchLowLabel = DpsCleanText(batchMatch.Name, 30) + " (Batch -" + pct.ToString(CultureInfo.InvariantCulture) + "%)";
  } else {
   bench.BatchLowInUsd1M = DpsRoundClean(DpsFallbackBatchLowInUsd1M * bench.BatchDiscountFactor, 4);
   bench.BatchLowOutUsd1M = DpsRoundClean(DpsFallbackBatchLowOutUsd1M * bench.BatchDiscountFactor, 4);
  }

  return bench;
 }

 static bool DpsIsRollingTag(string tag) {
  if (string.IsNullOrWhiteSpace(tag)) return true;
  try {
   return dpsRollingTagRegex.IsMatch(tag.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static bool DpsIsPrereleaseTag(string value) {
  if (string.IsNullOrWhiteSpace(value)) return false;
  string cleaned = value.Trim();
  try {
   cleaned = dpsReleasedSuffixRegex.Replace(cleaned, "");
  } catch (RegexMatchTimeoutException) { }
  try {
   return dpsPrereleaseTagRegex.IsMatch(cleaned);
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static string DpsExtractRawTag(string releaseUrl, string entryId) {
  if (!string.IsNullOrEmpty(releaseUrl)) {
   try {
    var m = dpsReleaseTagUrlRegex.Match(releaseUrl);
    if (m.Success) {
     string rawTag = m.Groups[1].Value;
     try { rawTag = Uri.UnescapeDataString(rawTag); } catch (Exception) { }
     return DpsCleanText(rawTag.Trim('/'), 64);
    }
   } catch (RegexMatchTimeoutException) { }
  }
  if (!string.IsNullOrEmpty(entryId)) {
   try {
    var m = dpsAtomIdTagRegex.Match(entryId);
    if (m.Success) {
     return DpsCleanText(m.Groups[1].Value.Trim('/'), 64);
    }
   } catch (RegexMatchTimeoutException) { }
  }
  return "";
 }

 static string DpsNormalizeReleaseTag(string rawTag) {
  string cleaned = DpsCleanText(rawTag, 48);
  if (string.IsNullOrEmpty(cleaned)) return "";
  try {
   cleaned = dpsReleasedSuffixRegex.Replace(cleaned, "");
  } catch (RegexMatchTimeoutException) { }
  try {
   var m = dpsSemverExtractRegex.Match(cleaned);
   if (m.Success) {
    return "v" + m.Groups[1].Value;
   }
  } catch (RegexMatchTimeoutException) { }
  return DpsCleanText(cleaned, 36);
 }

 static string DpsExtractReleaseVersion(string releaseUrl, string entryId, string entryTitle) {
  string rawTag = DpsExtractRawTag(releaseUrl, entryId);
  if (!string.IsNullOrEmpty(rawTag)) {
   string norm = DpsNormalizeReleaseTag(rawTag);
   if (!string.IsNullOrEmpty(norm)) return norm;
  }
  return DpsNormalizeReleaseTag(entryTitle);
 }

 internal static DpsAtomReleaseInfo ParseDocParseReleaseAtom(string xmlRaw, string fallbackRepo) {
  var result = new DpsAtomReleaseInfo { Ok = false, Version = "", ReleasedAt = "", ReleaseUrl = "" };
  if (string.IsNullOrWhiteSpace(xmlRaw)) return result;

  try {
   var settings = new XmlReaderSettings {
    DtdProcessing = DtdProcessing.Prohibit,
    XmlResolver = null,
    MaxCharactersInDocument = 8000000,
    IgnoreComments = true,
    IgnoreWhitespace = true
   };

   DpsAtomReleaseInfo firstCandidate = null;
   DpsAtomReleaseInfo nonRollingCandidate = null;
   DpsAtomReleaseInfo stableCandidate = null;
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

      string safeLink = DpsSanitizeHttpsUrl(linkHref);
      if (string.IsNullOrEmpty(safeLink) && !string.IsNullOrEmpty(fallbackRepo)) {
       safeLink = DpsSanitizeHttpsUrl("https://github.com/" + fallbackRepo + "/releases");
      }
      string rawTag = DpsExtractRawTag(safeLink, entryId);
      string version = DpsExtractReleaseVersion(safeLink, entryId, title);
      string normDate = DpsNormalizeIsoTimestamp(updated);

      if (!string.IsNullOrEmpty(version)) {
       var cand = new DpsAtomReleaseInfo {
        Ok = true,
        Version = version,
        ReleasedAt = normDate,
        ReleaseUrl = safeLink
       };
       if (firstCandidate == null) firstCandidate = cand;

       bool isRolling = DpsIsRollingTag(version) || (!string.IsNullOrEmpty(rawTag) && DpsIsRollingTag(rawTag));
       bool isPrerelease = DpsIsPrereleaseTag(version) || DpsIsPrereleaseTag(rawTag) || DpsIsPrereleaseTag(title);

       if (!isRolling && nonRollingCandidate == null) {
        nonRollingCandidate = cand;
       }
       if (!isRolling && !isPrerelease) {
        stableCandidate = cand;
        break;
       }
      }

      if (entriesSeen >= DpsMaxAtomEntries) break;
     }
    }
   }

   if (stableCandidate != null) return stableCandidate;
   if (nonRollingCandidate != null) return nonRollingCandidate;
   if (firstCandidate != null) return firstCandidate;
  } catch (Exception) { }

  return result;
 }

 static DpsPriorCache ParseExistingDocParseSynthCache(string existingRaw) {
  var prior = new DpsPriorCache {
   Sources = new Dictionary<string, DpsAtomReleaseInfo>(8, StringComparer.OrdinalIgnoreCase),
   Items = new Dictionary<string, DpsPriorItem>(24, StringComparer.OrdinalIgnoreCase)
  };
  if (string.IsNullOrWhiteSpace(existingRaw) || !IsLikelyValidJson(existingRaw)) return prior;

  try {
   var root = Codec().DeserializeObject(existingRaw) as Dictionary<string, object>;
   if (root == null) return prior;

   object srcObj;
   if (root.TryGetValue("sources", out srcObj)) {
    var srcDict = srcObj as Dictionary<string, object>;
    if (srcDict != null) {
     string[] keys = new string[] { "mineru_atom", "docling_atom", "marker_atom", "label_studio_atom" };
     for (int i = 0; i < keys.Length; i++) {
      object sVal;
      if (!srcDict.TryGetValue(keys[i], out sVal)) continue;
      var sd = sVal as Dictionary<string, object>;
      if (sd == null) continue;
      string ver = DpsCleanText(DpsGetDictString(sd, "version"), 36);
      string relAt = DpsNormalizeIsoTimestamp(DpsGetDictString(sd, "released_at"));
      string sUrl = DpsSanitizeHttpsUrl(DpsGetDictString(sd, "url"));
      if (!string.IsNullOrEmpty(ver)) {
       prior.Sources[keys[i]] = new DpsAtomReleaseInfo {
        Ok = false,
        Version = ver,
        ReleasedAt = relAt,
        ReleaseUrl = sUrl
       };
      }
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
      string id = DpsCleanText(DpsGetDictString(row, "id"), 48);
      if (string.IsNullOrEmpty(id)) continue;
      prior.Items[id] = new DpsPriorItem {
       LatestVersion = DpsCleanText(DpsGetDictString(row, "latest_version"), 36),
       ReleasedAt = DpsNormalizeIsoTimestamp(DpsGetDictString(row, "released_at"))
      };
     }
    }
   }
  } catch (Exception) {
   prior.Sources.Clear();
   prior.Items.Clear();
  }

  return prior;
 }

 static DpsSourceStatus BuildDpsSourceStatus(
  string key,
  string labelPrefix,
  string defaultUrl,
  Dictionary<string, DpsAtomReleaseInfo> liveAtoms,
  DpsPriorCache prior) {
  DpsAtomReleaseInfo live = null;
  if (liveAtoms != null) liveAtoms.TryGetValue(key, out live);
  bool ok = live != null && live.Ok && !string.IsNullOrEmpty(live.Version);

  DpsAtomReleaseInfo prev = null;
  if (prior != null && prior.Sources != null) prior.Sources.TryGetValue(key, out prev);

  string ver = ok ? DpsCleanText(live.Version, 36) : (prev != null ? DpsCleanText(prev.Version, 36) : "");
  string relAt = ok ? DpsNormalizeIsoTimestamp(live.ReleasedAt) : (prev != null ? DpsNormalizeIsoTimestamp(prev.ReleasedAt) : "");
  string sUrl = ok ? DpsSanitizeHttpsUrl(live.ReleaseUrl) : (prev != null ? DpsSanitizeHttpsUrl(prev.ReleaseUrl) : "");
  if (string.IsNullOrEmpty(sUrl)) sUrl = defaultUrl;

  string detail = ok
   ? (labelPrefix + " " + ver)
   : (!string.IsNullOrEmpty(ver) ? ("Cached " + ver) : "");

  return new DpsSourceStatus {
   ok = ok,
   detail = DpsCleanText(detail, 48),
   version = ver,
   released_at = relAt,
   count = ok ? 1 : 0,
   url = sUrl
  };
 }

 internal static string BuildDocParseSynthRadarJson(
  Dictionary<string, DpsAtomReleaseInfo> liveAtoms,
  string gpuPricesRaw,
  string searchDocRaw,
  string modelRadarRaw,
  string apiDiscountsRaw,
  string existingCacheRaw,
  decimal usdCny) {
  var prior = ParseExistingDocParseSynthCache(existingCacheRaw);
  decimal safeFx = ClampDocParseSynthUsdCny(usdCny);

  var srcMinerU = BuildDpsSourceStatus("mineru_atom", "MinerU", "https://github.com/opendatalab/MinerU/releases", liveAtoms, prior);
  var srcDocling = BuildDpsSourceStatus("docling_atom", "Docling", "https://github.com/docling-project/docling/releases", liveAtoms, prior);
  var srcMarker = BuildDpsSourceStatus("marker_atom", "Marker", "https://github.com/datalab-to/marker/releases", liveAtoms, prior);
  var srcLabelStudio = BuildDpsSourceStatus("label_studio_atom", "Label Studio", "https://github.com/HumanSignal/label-studio/releases", liveAtoms, prior);

  int liveFeedsOk = (srcMinerU.ok ? 1 : 0) + (srcDocling.ok ? 1 : 0) + (srcMarker.ok ? 1 : 0) + (srcLabelStudio.ok ? 1 : 0);
  // All-source failure guard: return null to preserve existing cache untouched.
  if (liveFeedsOk == 0) {
   return null;
  }

  var gpuBench = ParseDocParseCheapest24GGpu(gpuPricesRaw);
  var ocrBench = ParseDocParseCloudOcrBaseline(searchDocRaw);
  var teacherBench = ParseDocParseTeacherBenchmarks(modelRadarRaw, apiDiscountsRaw);

  decimal gpu24gUsdHr = DpsRoundClean(gpuBench.CnyHr / safeFx, 4);
  decimal commBlendedUsd1M = DpsRoundClean(0.75m * teacherBench.CommercialInUsd1M + 0.25m * teacherBench.CommercialOutUsd1M, 4);
  decimal dsOffpeakInUsd1M = DpsRoundClean(teacherBench.DeepSeekInUsd1M * 0.50m, 4);
  decimal dsOffpeakOutUsd1M = DpsRoundClean(teacherBench.DeepSeekOutUsd1M * 0.50m, 4);
  decimal dsBlendedUsd1M = DpsRoundClean(0.75m * dsOffpeakInUsd1M + 0.25m * dsOffpeakOutUsd1M, 4);
  decimal batchLowBlendedUsd1M = DpsRoundClean(0.75m * teacherBench.BatchLowInUsd1M + 0.25m * teacherBench.BatchLowOutUsd1M, 4);

  // Track commercial baselines (CNY) for 10,000 PDF pages / 25,000 QA pairs
  decimal parseCloudBaseCny = DpsRoundClean((DpsBaselinePages / 1000.0m) * ocrBench.PremiumUsd1K * safeFx, 2);
  decimal synthCloudBaseCny = DpsRoundClean(
   (DpsInputMillionsPer25kQa * teacherBench.CommercialInUsd1M + DpsOutputMillionsPer25kQa * teacherBench.CommercialOutUsd1M) * safeFx, 2);
  decimal labelCloudBaseCny = DpsRoundClean((DpsBaselineQaPairs / 1000.0m) * DpsFallbackCloudLabelUsd1KQa * safeFx, 2);

  decimal ds25kQaCny = DpsRoundClean(
   (DpsInputMillionsPer25kQa * dsOffpeakInUsd1M + DpsOutputMillionsPer25kQa * dsOffpeakOutUsd1M) * safeFx, 2);
  decimal batchLow25kQaCny = DpsRoundClean(
   (DpsInputMillionsPer25kQa * teacherBench.BatchLowInUsd1M + DpsOutputMillionsPer25kQa * teacherBench.BatchLowOutUsd1M) * safeFx, 2);
  decimal selfHostVpsCny = DpsRoundClean(DpsSelfHostVpsMonthUsd * safeFx, 2);

  var items = new List<DpsCatalogItem>(dpsCatalog.Length);
  int parseCnt = 0;
  int synthCnt = 0;
  int labelCnt = 0;
  int selfhostCnt = 0;
  decimal maxSavedCny = 0m;

  for (int i = 0; i < dpsCatalog.Length; i++) {
   var spec = dpsCatalog[i];
   string safeUrl = DpsSanitizeHttpsUrl(spec.Url);
   if (string.IsNullOrEmpty(safeUrl)) continue;

   DpsPriorItem priorItem = null;
   prior.Items.TryGetValue(spec.Id, out priorItem);

   string latestVer = "";
   string releasedAt = "";
   bool sourceMatched = false;

   if (!string.IsNullOrEmpty(spec.AtomKey)) {
    DpsAtomReleaseInfo liveRel = null;
    if (liveAtoms != null) liveAtoms.TryGetValue(spec.AtomKey, out liveRel);
    if (liveRel != null && liveRel.Ok && !string.IsNullOrEmpty(liveRel.Version)) {
     latestVer = DpsCleanText(liveRel.Version, 36);
     releasedAt = DpsNormalizeIsoTimestamp(liveRel.ReleasedAt);
     sourceMatched = true;
    } else if (priorItem != null && !string.IsNullOrEmpty(priorItem.LatestVersion)) {
     latestVer = DpsCleanText(priorItem.LatestVersion, 36);
     releasedAt = DpsNormalizeIsoTimestamp(priorItem.ReleasedAt);
    } else {
     DpsAtomReleaseInfo prevSrc = null;
     if (prior.Sources.TryGetValue(spec.AtomKey, out prevSrc) && !string.IsNullOrEmpty(prevSrc.Version)) {
      latestVer = DpsCleanText(prevSrc.Version, 36);
      releasedAt = DpsNormalizeIsoTimestamp(prevSrc.ReleasedAt);
     }
    }
   }

   decimal unitCostUsd = 0m;
   decimal estCny = 0m;
   bool isBaseline = false;

   if (string.Equals(spec.CostMode, "parse_gpu_hr", StringComparison.Ordinal)) {
    unitCostUsd = gpu24gUsdHr;
    decimal hrs = spec.PagesPerGpuHr > 0 ? ((decimal)DpsBaselinePages / (decimal)spec.PagesPerGpuHr) : 16.0m;
    estCny = DpsRoundClean(hrs * gpuBench.CnyHr, 2);
   } else if (string.Equals(spec.CostMode, "parse_mistral_api", StringComparison.Ordinal)) {
    unitCostUsd = ocrBench.MistralUsd1K;
    estCny = DpsRoundClean((DpsBaselinePages / 1000.0m) * ocrBench.MistralUsd1K * safeFx, 2);
   } else if (string.Equals(spec.CostMode, "parse_cloud_baseline", StringComparison.Ordinal)) {
    unitCostUsd = ocrBench.PremiumUsd1K;
    estCny = parseCloudBaseCny;
    isBaseline = true;
   } else if (string.Equals(spec.CostMode, "synth_batch_low", StringComparison.Ordinal)) {
    unitCostUsd = batchLowBlendedUsd1M;
    estCny = batchLow25kQaCny;
   } else if (string.Equals(spec.CostMode, "synth_deepseek_offpeak", StringComparison.Ordinal)) {
    unitCostUsd = dsBlendedUsd1M;
    estCny = ds25kQaCny;
   } else if (string.Equals(spec.CostMode, "synth_gpu_curator", StringComparison.Ordinal)) {
    unitCostUsd = gpu24gUsdHr;
    // 25k QA dedup + quality scoring + local synth curation (~6 GPU-hrs on 24GB GPU) + light batch teacher share
    estCny = DpsRoundClean((6.0m * gpuBench.CnyHr) + (batchLow25kQaCny * 0.50m), 2);
   } else if (string.Equals(spec.CostMode, "label_selfhost_vps", StringComparison.Ordinal)) {
    unitCostUsd = DpsSelfHostVpsMonthUsd;
    estCny = selfHostVpsCny;
   } else if (string.Equals(spec.CostMode, "label_gpu_curation", StringComparison.Ordinal)) {
    unitCostUsd = gpu24gUsdHr;
    // Embedding extraction + confidence pruning for 25k QA pairs (~2.5 GPU-hrs on 24GB GPU)
    estCny = DpsRoundClean(2.5m * gpuBench.CnyHr, 2);
   } else if (string.Equals(spec.CostMode, "label_cloud_baseline", StringComparison.Ordinal)) {
    unitCostUsd = DpsFallbackCloudLabelUsd1KQa;
    estCny = labelCloudBaseCny;
    isBaseline = true;
   }

   decimal trackBaseCny = string.Equals(spec.Track, DpsTrackParse, StringComparison.Ordinal) ? parseCloudBaseCny
    : (string.Equals(spec.Track, DpsTrackSynth, StringComparison.Ordinal) ? synthCloudBaseCny : labelCloudBaseCny);
   decimal savedCny = isBaseline ? 0m : DpsRoundClean(trackBaseCny - estCny, 2);
   if (savedCny < 0m) savedCny = 0m;

   if (string.Equals(spec.Track, DpsTrackParse, StringComparison.Ordinal)) parseCnt++;
   else if (string.Equals(spec.Track, DpsTrackSynth, StringComparison.Ordinal)) synthCnt++;
   else if (string.Equals(spec.Track, DpsTrackLabel, StringComparison.Ordinal)) labelCnt++;

   if (spec.SelfhostGpuCapable) selfhostCnt++;
   if (savedCny > maxSavedCny) maxSavedCny = savedCny;

   items.Add(new DpsCatalogItem {
    id = spec.Id,
    name = spec.Name,
    track = spec.Track,
    billing_model = DpsCleanText(spec.BillingModel, 64),
    license = DpsCleanText(spec.License, 24),
    free_tier = DpsCleanText(spec.FreeTier, 64),
    selfhost_gpu_capable = spec.SelfhostGpuCapable,
    unit_cost_usd = DpsRoundClean(unitCostUsd, 4),
    unit_cost_label = DpsCleanText(spec.UnitCostLabel, 24),
    pages_per_gpu_hr = spec.PagesPerGpuHr,
    est_cny_10k_pages_25k_qa = estCny,
    vs_cloud_saved_cny = savedCny,
    latest_version = latestVer,
    released_at = releasedAt,
    source_matched = sourceMatched,
    quick_cmd = DpsCleanText(spec.QuickCmd, 148),
    pitfall_note = DpsCleanText(spec.PitfallNote, 76),
    url = safeUrl
   });
  }

  string nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  var payload = new DpsRadarPayload {
   updated_at = nowIso,
   fx_usd_cny = safeFx,
   sources = new DpsSources {
    mineru_atom = srcMinerU,
    docling_atom = srcDocling,
    marker_atom = srcMarker,
    label_studio_atom = srcLabelStudio
   },
   benchmarks = new DpsBenchmarks {
    cheapest_24g_gpu_cny_hr = gpuBench.CnyHr,
    cheapest_24g_gpu_label = gpuBench.Label,
    cloud_ocr_usd_1k_pages = ocrBench.PremiumUsd1K,
    cloud_ocr_std_usd_1k_pages = ocrBench.StdUsd1K,
    mistral_ocr_usd_1k_pages = ocrBench.MistralUsd1K,
    cloud_ocr_cny_1k_pages = DpsRoundClean(ocrBench.PremiumUsd1K * safeFx, 2),
    cloud_ocr_label = DpsCleanText(ocrBench.Label, 54),
    teacher_commercial_usd_1m = commBlendedUsd1M,
    teacher_commercial_in_usd_1m = teacherBench.CommercialInUsd1M,
    teacher_commercial_out_usd_1m = teacherBench.CommercialOutUsd1M,
    teacher_commercial_label = DpsCleanText(teacherBench.CommercialLabel, 44),
    teacher_deepseek_usd_1m = dsBlendedUsd1M,
    teacher_deepseek_in_usd_1m = dsOffpeakInUsd1M,
    teacher_deepseek_out_usd_1m = dsOffpeakOutUsd1M,
    teacher_deepseek_label = DpsCleanText(teacherBench.DeepSeekLabel, 44),
    teacher_batch_low_usd_1m = batchLowBlendedUsd1M,
    teacher_batch_low_in_usd_1m = teacherBench.BatchLowInUsd1M,
    teacher_batch_low_out_usd_1m = teacherBench.BatchLowOutUsd1M,
    teacher_batch_low_label = DpsCleanText(teacherBench.BatchLowLabel, 44),
    batch_discount_factor = teacherBench.BatchDiscountFactor,
    cloud_label_usd_1k_qa = DpsFallbackCloudLabelUsd1KQa,
    baseline_pdf_pages = DpsBaselinePages,
    baseline_qa_pairs = DpsBaselineQaPairs,
    basis_note = "基准口径：10,000 页复杂 PDF 版面解析 + 25,000 条微调 QA (30M 输入 + 10M 输出 Token)，联动实盘 24GB 租卡底价与 Batch/错峰折扣"
   },
   summary = new DpsSummary {
    total = items.Count,
    parse_count = parseCnt,
    synth_count = synthCnt,
    label_count = labelCnt,
    selfhost_count = selfhostCnt,
    live_feeds_ok = liveFeedsOk,
    live_feeds_total = 4,
    max_saved_cny_baseline = DpsRoundClean(maxSavedCny, 2),
    cheapest_24g_gpu_cny_hr = gpuBench.CnyHr
   },
   items = items
  };

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  // Progressive trimmer to hard-cap UTF-8 no BOM output <= 26,624 bytes
  if (utf8NoBom.GetByteCount(serialized) > DpsMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = DpsCleanText(payload.items[i].pitfall_note, 48);
    payload.items[i].billing_model = DpsCleanText(payload.items[i].billing_model, 44);
    payload.items[i].free_tier = DpsCleanText(payload.items[i].free_tier, 44);
    payload.items[i].quick_cmd = DpsCleanText(payload.items[i].quick_cmd, 96);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > DpsMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = DpsCleanText(payload.items[i].pitfall_note, 26);
    payload.items[i].billing_model = DpsCleanText(payload.items[i].billing_model, 32);
    payload.items[i].free_tier = DpsCleanText(payload.items[i].free_tier, 32);
    payload.items[i].quick_cmd = DpsCleanText(payload.items[i].quick_cmd, 64);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > DpsMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = "";
    payload.items[i].free_tier = DpsCleanText(payload.items[i].free_tier, 24);
    payload.items[i].quick_cmd = DpsCleanText(payload.items[i].quick_cmd, 48);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > DpsMaxPayloadBytes) {
   return null;
  }

  return serialized;
 }

 static async Task<string> ReadDocParseBoundedStringAsync(HttpResponseMessage resp, int maxBytes, CancellationToken ct) {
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

 static async Task<string> FetchDocParseAtomAsync(HttpClient primary, HttpClient fallback, string url) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(DpsSourceTimeoutSeconds))) {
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
        attemptCts.CancelAfter(TimeSpan.FromSeconds(DpsPrimaryAttemptSeconds));
       }
       using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, "application/atom+xml,application/xml,text/xml;q=0.9,*/*;q=0.8", attemptCts.Token)) {
        if (!resp.IsSuccessStatusCode) {
         if (hasFallback) continue;
         return null;
        }
        return await ReadDocParseBoundedStringAsync(resp, DpsMaxResponseBytes, attemptCts.Token);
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

 static string ReadDocParseOptionalFile(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   string content = ReadTextReadOnlyShared(path);
   return IsLikelyValidJson(content) ? content : null;
  } catch (Exception) {
   return null;
  }
 }

 internal static async Task<string> BuildDocParseSynthRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  string gpuRaw = null;
  string searchDocRaw = null;
  string modelRadarRaw = null;
  string apiDiscountsRaw = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = ReadDocParseOptionalFile(Path.Combine(cacheDir, "live-docparse-synth.json"));
   gpuRaw = ReadDocParseOptionalFile(Path.Combine(cacheDir, "live-gpu-prices.json"));
   searchDocRaw = ReadDocParseOptionalFile(Path.Combine(cacheDir, "live-search-doc.json"));
   modelRadarRaw = ReadDocParseOptionalFile(Path.Combine(cacheDir, "live-model-radar.json"));
   apiDiscountsRaw = ReadDocParseOptionalFile(Path.Combine(cacheDir, "live-api-discounts.json"));
  }
  decimal usdCny = ReadDocParseSynthUsdCny(cacheDir);

  var liveAtoms = new Dictionary<string, DpsAtomReleaseInfo>(8, StringComparer.OrdinalIgnoreCase);
  var atomSync = new object();

  var endpoints = new Tuple<string, string, string>[] {
   Tuple.Create("mineru_atom", DpsMinerUAtomUrl, "opendatalab/MinerU"),
   Tuple.Create("docling_atom", DpsDoclingAtomUrl, "docling-project/docling"),
   Tuple.Create("marker_atom", DpsMarkerAtomUrl, "datalab-to/marker"),
   Tuple.Create("label_studio_atom", DpsLabelStudioAtomUrl, "HumanSignal/label-studio")
  };

  using (var gate = new SemaphoreSlim(DpsConcurrency, DpsConcurrency)) {
   var tasks = new List<Task>(endpoints.Length);
   for (int i = 0; i < endpoints.Length; i++) {
    var ep = endpoints[i];
    tasks.Add(RunThrottledAsync(gate, async () => {
     string xmlRaw = await FetchDocParseAtomAsync(primary, fallback, ep.Item2);
     if (!string.IsNullOrWhiteSpace(xmlRaw)) {
      var parsed = await Task.Run(() => ParseDocParseReleaseAtom(xmlRaw, ep.Item3));
      lock (atomSync) {
       liveAtoms[ep.Item1] = parsed;
      }
     }
    }));
   }
   await Task.WhenAll(tasks);
  }

  return await Task.Run(() => BuildDocParseSynthRadarJson(liveAtoms, gpuRaw, searchDocRaw, modelRadarRaw, apiDiscountsRaw, existingRaw, usdCny));
 }

 internal static void SaveDocParseSynthCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid docparse-synth radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > DpsMaxPayloadBytes) {
   throw new InvalidDataException("DocParse & Dataset Synth radar cache exceeds 26624 byte limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  Directory.CreateDirectory(cacheDir);
  string livePath = Path.Combine(cacheDir, "live-docparse-synth.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncDocParseSynthRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-docparse-synth.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, DocParseSynthTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["docparse-synth.jsonState"] = "ok";
    data["docparse-synth.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm");
   }
   return;
  }

  try {
   string payload = await BuildDocParseSynthRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > DpsMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["docparse-synth.jsonState"] = "error"; }
    }
    return;
   }
   SaveLiveCache("docparse-synth.json", payload);
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["docparse-synth.jsonState"] = "error"; }
   }
  }
 }
}
