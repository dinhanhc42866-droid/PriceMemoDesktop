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
 internal static readonly TimeSpan MultimodalMediaTtl = TimeSpan.FromMinutes(240);

 const string MultimodalGenAiPricesUrl = "https://raw.githubusercontent.com/pydantic/genai-prices/main/prices/data.json";
 const string MultimodalOpenRouterModelsUrl = "https://openrouter.ai/api/v1/models";
 const decimal MultimodalMediaFallbackUsdCny = 7.25m;
 const decimal MultimodalMediaMinUsdCny = 6.0m;
 const decimal MultimodalMediaMaxUsdCny = 8.5m;
 const int MultimodalMediaSourceTimeoutSeconds = 12;
 const int MultimodalMediaMaxPayloadBytes = 30 * 1024;

 const string MmModalityImage = "image";
 const string MmModalityVideo = "video";
 const string MmModalityAudio = "audio";
 const string MmModalityEmbedding = "embedding";

 const string MmNormLabelImage = "¥/100张";
 const string MmNormLabelVideo = "¥/5秒";
 const string MmNormLabelAudioHour = "¥/小时";
 const string MmNormLabelAudioChars = "¥/百万字";
 const string MmNormLabelEmbedding = "¥/1M";

 const string MmUnitLabelAudioHour = "每小时音频";
 const string MmUnitLabelAudioChars = "每百万字符";

 static readonly TimeSpan MmRegexTimeout = TimeSpan.FromMilliseconds(500);
 static readonly Regex mmUsdCnyHeadRegex = new Regex(
  @"""usd_cny""\s*:\s*([0-9]+(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  MmRegexTimeout);
 static readonly Regex mmGenAiMediaModelRegex = new Regex(
  @"(?i)(embed|embedding|rerank|whisper|transcribe|tts|audio|speech|image|imagen|dall-e|flux|veo|sora|video|lyria|voyage-|bge-)",
  RegexOptions.Compiled,
  MmRegexTimeout);
 static readonly Regex mmOpenRouterMediaIdRegex = new Regex(
  @"(?i)(embed|rerank|whisper|transcribe|tts|audio|image|imagen|flux|veo|sora|lyria|seedream|recraft|ideogram|nano-banana)",
  RegexOptions.Compiled,
  MmRegexTimeout);

 public sealed class MultimodalMediaSourceStatus {
  public bool ok { get; set; }
  public int count { get; set; }
 }

 public sealed class MultimodalMediaSummary {
  public int total { get; set; }
  public int image_count { get; set; }
  public int video_count { get; set; }
  public int audio_count { get; set; }
  public int embedding_count { get; set; }
  public int free_count { get; set; }
 }

 public sealed class MultimodalMediaItem {
  public string id { get; set; }
  public string modality { get; set; }
  public string name { get; set; }
  public string vendor { get; set; }
  public string region { get; set; }
  public string spec { get; set; }
  public string unit_label { get; set; }
  public decimal unit_usd { get; set; }
  public decimal unit_cny { get; set; }
  public string norm_metric_label { get; set; }
  public decimal norm_cny { get; set; }
  public bool is_free { get; set; }
  public bool live_verified { get; set; }
  public string url { get; set; }
  public string note { get; set; }
 }

 public sealed class MultimodalMediaPayload {
  public string updated_at { get; set; }
  public decimal usd_cny { get; set; }
  public Dictionary<string, MultimodalMediaSourceStatus> sources { get; set; }
  public MultimodalMediaSummary summary { get; set; }
  public List<MultimodalMediaItem> items { get; set; }
 }

 enum MmCalibrationKind {
  None = 0,
  EmbeddingInputMtok = 1,
  AudioInputMtokToHour = 2,
  AudioOutputMtokTo1MChars = 3,
  ImageOutputTokens = 4
 }

 sealed class MmCuratedSpec {
  public string Id;
  public string Modality;
  public string Name;
  public string Vendor;
  public string Region;
  public string Spec;
  public string UnitLabel;
  public bool IsCnyBase;
  public decimal BasePrice;
  public string NormMetricLabel;
  public decimal NormMultiplier;
  public bool IsFree;
  public string Url;
  public string Note;
  public string GenAiProvider;
  public string[] GenAiModelIds;
  public string[] OpenRouterIds;
  public MmCalibrationKind Calibration;
  public decimal CalibrationFactor;
  public bool CoreRequired;

  public MmCuratedSpec(
   string id,
   string modality,
   string name,
   string vendor,
   string region,
   string spec,
   string unitLabel,
   bool isCnyBase,
   decimal basePrice,
   string normMetricLabel,
   decimal normMultiplier,
   bool isFree,
   string url,
   string note,
   string genAiProvider,
   string[] genAiModelIds,
   string[] openRouterIds,
   MmCalibrationKind calibration,
   decimal calibrationFactor,
   bool coreRequired) {
   Id = id;
   Modality = modality;
   Name = name;
   Vendor = vendor;
   Region = region;
   Spec = spec;
   UnitLabel = unitLabel;
   IsCnyBase = isCnyBase;
   BasePrice = basePrice;
   NormMetricLabel = normMetricLabel;
   NormMultiplier = normMultiplier;
   IsFree = isFree;
   Url = url;
   Note = note;
   GenAiProvider = genAiProvider;
   GenAiModelIds = genAiModelIds;
   OpenRouterIds = openRouterIds;
   Calibration = calibration;
   CalibrationFactor = calibrationFactor;
   CoreRequired = coreRequired;
  }
 }

 sealed class MmGenAiPriceRecord {
  public string ProviderId;
  public string ModelId;
  public decimal? InputMtok;
  public decimal? OutputMtok;
  public decimal? InputAudioMtok;
  public decimal? OutputAudioMtok;
 }

 sealed class MmOpenRouterRecord {
  public string Id;
  public decimal? PromptPerToken;
  public decimal? CompletionPerToken;
  public decimal? ImageOutputPerToken;
  public decimal? AudioInputPerToken;
  public decimal? AudioOutputPerToken;
  public decimal? RequestUsd;
 }

 static readonly MmCuratedSpec[] mmCuratedCatalog = {
  // ===== 1. Image Generation / Editing (15 models, norm: ¥/100张) =====
  new MmCuratedSpec(
   "img-siliconflow-kolors", MmModalityImage, "Kolors 可图", "硅基流动", "cn",
   "1024x1024 开源文生图", "每张", true, 0m, MmNormLabelImage, 100m, true,
   "https://cloud.siliconflow.cn/models", "免费调用额度 · 中文提示词友好",
   null, null, null, MmCalibrationKind.None, 0m, true),
  new MmCuratedSpec(
   "img-siliconflow-flux-schnell", MmModalityImage, "FLUX.1-schnell", "硅基流动", "cn",
   "1024x1024 4步极速生图", "每张", true, 0m, MmNormLabelImage, 100m, true,
   "https://cloud.siliconflow.cn/models", "免费开源模型 · 极速出图",
   null, null, null, MmCalibrationKind.None, 0m, true),
  new MmCuratedSpec(
   "img-aliyun-wanx-2.1", MmModalityImage, "通义万相 Wanx 2.1 Turbo", "阿里云百炼", "cn",
   "1024x1024 中文文生图", "每张", true, 0.14m, MmNormLabelImage, 100m, false,
   "https://help.aliyun.com/zh/model-studio/getting-started/models", "百炼官价 ¥0.14/张",
   null, null, null, MmCalibrationKind.None, 0m, true),
  new MmCuratedSpec(
   "img-volc-seedream-3.0", MmModalityImage, "即梦 Seedream 3.0", "火山引擎", "cn",
   "1024x1024 中文海报/写真", "每张", true, 0.259m, MmNormLabelImage, 100m, false,
   "https://www.volcengine.com/docs/82379/1544106", "方舟官价 ¥0.259/张 · 中文文字强",
   null, null, null, MmCalibrationKind.None, 0m, true),
  new MmCuratedSpec(
   "img-google-imagen-3", MmModalityImage, "Imagen 3", "Google", "global",
   "1024x1024 写实均衡", "每张", false, 0.03m, MmNormLabelImage, 100m, false,
   "https://ai.google.dev/gemini-api/docs/pricing", "官方定价 $0.03/张",
   null, null, null, MmCalibrationKind.None, 0m, true),
  new MmCuratedSpec(
   "img-openai-gpt-5.4-image-2", MmModalityImage, "GPT-5.4 Image 2", "OpenAI", "global",
   "1024x1024 旗舰原生生图", "每张", false, 0.0317m, MmNormLabelImage, 100m, false,
   "https://openai.com/api/pricing/", "按1056输出图Token折算",
   null, null, new string[] { "openai/gpt-5.4-image-2" },
   MmCalibrationKind.ImageOutputTokens, 1056m, false),
  new MmCuratedSpec(
   "img-google-gemini-2.5-flash-image", MmModalityImage, "Gemini 2.5 Flash Image", "Google", "global",
   "1024x1024 原生生图/改图", "每张", false, 0.0387m, MmNormLabelImage, 100m, false,
   "https://ai.google.dev/gemini-api/docs/pricing", "按1290输出图Token折算",
   "google", new string[] { "gemini-2.5-flash-image" }, new string[] { "google/gemini-2.5-flash-image" },
   MmCalibrationKind.ImageOutputTokens, 1290m, true),
  new MmCuratedSpec(
   "img-google-imagen-4", MmModalityImage, "Imagen 4", "Google", "global",
   "1024x1024 写实细节升级", "每张", false, 0.04m, MmNormLabelImage, 100m, false,
   "https://ai.google.dev/gemini-api/docs/pricing", "官方标准版 $0.04/张",
   null, null, null, MmCalibrationKind.None, 0m, true),
  new MmCuratedSpec(
   "img-bfl-flux-1.1-pro", MmModalityImage, "FLUX 1.1 Pro", "Black Forest Labs", "global",
   "1MP 商业级文生图", "每张", false, 0.04m, MmNormLabelImage, 100m, false,
   "https://docs.bfl.ml/", "BFL官方API $0.04/张",
   null, null, null, MmCalibrationKind.None, 0m, true),
  new MmCuratedSpec(
   "img-recraft-v3", MmModalityImage, "Recraft V3", "Recraft", "global",
   "1024x1024 平面/品牌设计", "每张", false, 0.04m, MmNormLabelImage, 100m, false,
   "https://www.recraft.ai/docs/api-reference/pricing", "位图官价 $0.04/张 · 支持SVG",
   null, null, null, MmCalibrationKind.None, 0m, true),
  new MmCuratedSpec(
   "img-openai-gpt-image-1-medium", MmModalityImage, "GPT Image 1 Medium", "OpenAI", "global",
   "1024x1024 中等画质/改图", "每张", false, 0.042m, MmNormLabelImage, 100m, false,
   "https://openai.com/api/pricing/", "官方Medium档 $0.042/张",
   null, null, null, MmCalibrationKind.None, 0m, true),
  new MmCuratedSpec(
   "img-bfl-flux-1.1-pro-ultra", MmModalityImage, "FLUX 1.1 Pro Ultra", "Black Forest Labs", "global",
   "4MP 超清/Raw质感", "每张", false, 0.06m, MmNormLabelImage, 100m, false,
   "https://docs.bfl.ml/", "4MP高分辨率 $0.06/张",
   null, null, null, MmCalibrationKind.None, 0m, true),
  new MmCuratedSpec(
   "img-ideogram-v3", MmModalityImage, "Ideogram V3", "Ideogram", "global",
   "1024x1024 英文海报排版", "每张", false, 0.06m, MmNormLabelImage, 100m, false,
   "https://docs.ideogram.ai/api-reference/api-reference", "Default档 $0.06/张 · 字母准确",
   null, null, null, MmCalibrationKind.None, 0m, true),
  new MmCuratedSpec(
   "img-google-gemini-3-pro-image", MmModalityImage, "Gemini 3 Pro Image", "Google", "global",
   "1K/2K 专业排版生图", "每张", false, 0.1344m, MmNormLabelImage, 100m, false,
   "https://ai.google.dev/gemini-api/docs/pricing", "按1120输出图Token折算",
   "google", new string[] { "gemini-3-pro-image-preview", "gemini-3-pro-image" },
   new string[] { "google/gemini-3-pro-image", "google/gemini-3-pro-image-preview" },
   MmCalibrationKind.ImageOutputTokens, 1120m, false),
  new MmCuratedSpec(
   "img-openai-gpt-image-1-high", MmModalityImage, "GPT Image 1 High", "OpenAI", "global",
   "1024x1024 高画质精修", "每张", false, 0.167m, MmNormLabelImage, 100m, false,
   "https://openai.com/api/pricing/", "官方High档 $0.167/张",
   null, null, null, MmCalibrationKind.None, 0m, true),

  // ===== 2. Video Generation (11 models, norm: ¥/5秒) =====
  new MmCuratedSpec(
   "vid-volc-seedance-1.0", MmModalityVideo, "即梦视频 Seedance 1.0", "火山引擎", "cn",
   "720p 5秒 多镜头叙事", "每条5秒", true, 1.00m, MmNormLabelVideo, 1m, false,
   "https://www.volcengine.com/docs/82379/1544106", "方舟720p 5秒折算约¥1.00",
   null, null, null, MmCalibrationKind.None, 0m, true),
  new MmCuratedSpec(
   "vid-aliyun-wan-2.1", MmModalityVideo, "通义万相 Wan 2.1", "阿里云百炼", "cn",
   "720p Turbo 文生/图生视频", "每秒视频", true, 0.24m, MmNormLabelVideo, 5m, false,
   "https://help.aliyun.com/zh/model-studio/getting-started/models", "百炼官价 ¥0.24/秒",
   null, null, null, MmCalibrationKind.None, 0m, true),
  new MmCuratedSpec(
   "vid-kuaishou-kling-1.6", MmModalityVideo, "可灵 Kling 1.6", "快手可灵", "cn",
   "720p 5秒 标准模式", "每条5秒", true, 1.40m, MmNormLabelVideo, 1m, false,
   "https://klingai.kuaishou.com/dev", "标准模式5秒约¥1.40",
   null, null, null, MmCalibrationKind.None, 0m, true),
  new MmCuratedSpec(
   "vid-minimax-hailuo-02", MmModalityVideo, "海螺 MiniMax Hailuo 02", "MiniMax", "cn",
   "768p 6秒 物理运动写实", "每条6秒", true, 2.00m, MmNormLabelVideo, 5m / 6m, false,
   "https://platform.minimaxi.com/document/Price", "6秒¥2.00按5秒等比折算",
   null, null, null, MmCalibrationKind.None, 0m, true),
  new MmCuratedSpec(
   "vid-runway-gen4-turbo", MmModalityVideo, "Runway Gen-4 Turbo", "Runway", "global",
   "720p 图生视频 5cr/s", "每秒视频", false, 0.05m, MmNormLabelVideo, 5m, false,
   "https://docs.dev.runwayml.com/guides/pricing/", "官方API $0.05/秒",
   null, null, null, MmCalibrationKind.None, 0m, true),
  new MmCuratedSpec(
   "vid-luma-ray-2", MmModalityVideo, "Luma Ray 2", "Luma AI", "global",
   "720p 5秒 流畅运镜", "每条5秒", false, 0.40m, MmNormLabelVideo, 1m, false,
   "https://lumalabs.ai/api/pricing", "Dream Machine 5秒$0.40",
   null, null, null, MmCalibrationKind.None, 0m, true),
  new MmCuratedSpec(
   "vid-openai-sora", MmModalityVideo, "OpenAI Sora 2", "OpenAI", "global",
   "720p 电影质感文生视频", "每秒视频", false, 0.10m, MmNormLabelVideo, 5m, false,
   "https://openai.com/api/pricing/", "官方API 720p $0.10/秒",
   null, null, null, MmCalibrationKind.None, 0m, true),
  new MmCuratedSpec(
   "vid-google-veo-3-fast", MmModalityVideo, "Google Veo 3 Fast", "Google", "global",
   "720p/1080p 高速带音轨", "每秒视频", false, 0.15m, MmNormLabelVideo, 5m, false,
   "https://ai.google.dev/gemini-api/docs/pricing", "Gemini API Fast档 $0.15/秒",
   null, null, null, MmCalibrationKind.None, 0m, false),
  new MmCuratedSpec(
   "vid-kuaishou-kling-2.0", MmModalityVideo, "可灵 Kling 2.0 Master", "快手可灵", "cn",
   "1080p 5秒 大师版", "每条5秒", true, 7.00m, MmNormLabelVideo, 1m, false,
   "https://klingai.kuaishou.com/dev", "大师版5秒高一致性¥7.00",
   null, null, null, MmCalibrationKind.None, 0m, true),
  new MmCuratedSpec(
   "vid-google-veo-2", MmModalityVideo, "Google Veo 2", "Google", "global",
   "720p 24fps 高写实", "每秒视频", false, 0.35m, MmNormLabelVideo, 5m, false,
   "https://ai.google.dev/gemini-api/docs/pricing", "Gemini API $0.35/秒",
   null, null, null, MmCalibrationKind.None, 0m, true),
  new MmCuratedSpec(
   "vid-google-veo-3", MmModalityVideo, "Google Veo 3", "Google", "global",
   "1080p 音画同步旗舰", "每秒视频", false, 0.40m, MmNormLabelVideo, 5m, false,
   "https://ai.google.dev/gemini-api/docs/pricing", "原生音画同步 $0.40/秒",
   null, null, null, MmCalibrationKind.None, 0m, true),

  // ===== 3. Audio ASR / TTS (12 models, distinct unit_label: 每小时音频 / 每百万字符) =====
  new MmCuratedSpec(
   "aud-siliconflow-sensevoice", MmModalityAudio, "SenseVoiceSmall", "硅基流动", "cn",
   "ASR 中英日韩低延迟", MmUnitLabelAudioHour, true, 0m, MmNormLabelAudioHour, 1m, true,
   "https://cloud.siliconflow.cn/models", "免费ASR开源模型",
   null, null, null, MmCalibrationKind.None, 0m, true),
  new MmCuratedSpec(
   "aud-groq-whisper-v3-turbo", MmModalityAudio, "Groq Whisper Large v3 Turbo", "Groq", "global",
   "ASR 216x极速转录", MmUnitLabelAudioHour, false, 0.04m, MmNormLabelAudioHour, 1m, false,
   "https://groq.com/pricing/", "Groq官价 $0.04/小时",
   null, null, null, MmCalibrationKind.None, 0m, true),
  new MmCuratedSpec(
   "aud-openai-gpt4o-mini-transcribe", MmModalityAudio, "GPT-4o-Mini-Transcribe", "OpenAI", "global",
   "ASR 低价高精度识别", MmUnitLabelAudioHour, false, 0.18m, MmNormLabelAudioHour, 1m, false,
   "https://openai.com/api/pricing/", "按60K音频Token/小时折算",
   "openai", new string[] { "gpt-4o-mini-transcribe" }, null,
   MmCalibrationKind.AudioInputMtokToHour, 0.06m, true),
  new MmCuratedSpec(
   "aud-deepgram-nova-3", MmModalityAudio, "Deepgram Nova-3", "Deepgram", "global",
   "ASR 流式低延迟/说话人分离", MmUnitLabelAudioHour, false, 0.258m, MmNormLabelAudioHour, 1m, false,
   "https://deepgram.com/pricing", "按量 $0.0043/分钟",
   null, null, null, MmCalibrationKind.None, 0m, true),
  new MmCuratedSpec(
   "aud-openai-whisper-1", MmModalityAudio, "OpenAI Whisper-1", "OpenAI", "global",
   "ASR 经典多语种转录", MmUnitLabelAudioHour, false, 0.36m, MmNormLabelAudioHour, 1m, false,
   "https://openai.com/api/pricing/", "官方 $0.006/分钟",
   null, null, null, MmCalibrationKind.None, 0m, true),
  new MmCuratedSpec(
   "aud-openai-gpt4o-transcribe", MmModalityAudio, "GPT-4o-Transcribe", "OpenAI", "global",
   "ASR 旗舰降噪与专词识别", MmUnitLabelAudioHour, false, 0.36m, MmNormLabelAudioHour, 1m, false,
   "https://openai.com/api/pricing/", "按60K音频Token/小时折算",
   "openai", new string[] { "gpt-4o-transcribe" }, null,
   MmCalibrationKind.AudioInputMtokToHour, 0.06m, false),
  new MmCuratedSpec(
   "aud-openai-gpt-audio", MmModalityAudio, "OpenAI GPT-Audio", "OpenAI", "global",
   "端到端多模态语音输入", MmUnitLabelAudioHour, false, 1.92m, MmNormLabelAudioHour, 1m, false,
   "https://openai.com/api/pricing/", "音频Token实时标定 · 60K/小时",
   "openai", new string[] { "gpt-audio" }, new string[] { "openai/gpt-audio" },
   MmCalibrationKind.AudioInputMtokToHour, 0.06m, false),
  new MmCuratedSpec(
   "aud-openai-gpt4o-mini-tts", MmModalityAudio, "GPT-4o-Mini-TTS", "OpenAI", "global",
   "TTS 可控情感/播报风格", MmUnitLabelAudioChars, false, 15.00m, MmNormLabelAudioChars, 1m, false,
   "https://openai.com/api/pricing/", "按1.25M音频输出Token/百万字",
   "openai", new string[] { "gpt-4o-mini-tts" }, null,
   MmCalibrationKind.AudioOutputMtokTo1MChars, 1.25m, true),
  new MmCuratedSpec(
   "aud-fish-audio-s1", MmModalityAudio, "Fish Audio S1", "Fish Audio", "global",
   "TTS 开源高拟真声线克隆", MmUnitLabelAudioChars, false, 15.00m, MmNormLabelAudioChars, 1m, false,
   "https://fish.audio/pricing/", "官方API $15/百万UTF-8字节",
   null, null, null, MmCalibrationKind.None, 0m, true),
  new MmCuratedSpec(
   "aud-aliyun-cosyvoice-v2", MmModalityAudio, "阿里百炼 CosyVoice v2", "阿里云百炼", "cn",
   "TTS 声音复刻/流式低延迟", MmUnitLabelAudioChars, true, 200.00m, MmNormLabelAudioChars, 1m, false,
   "https://help.aliyun.com/zh/model-studio/getting-started/models", "百炼官价 ¥2/万字符",
   null, null, null, MmCalibrationKind.None, 0m, true),
  new MmCuratedSpec(
   "aud-volc-doubao-tts", MmModalityAudio, "豆包语音合成", "火山引擎", "cn",
   "TTS 多情感中文播客/有声书", MmUnitLabelAudioChars, true, 450.00m, MmNormLabelAudioChars, 1m, false,
   "https://www.volcengine.com/docs/6561/1257584", "火山语音约 ¥4.5/万字符",
   null, null, null, MmCalibrationKind.None, 0m, true),
  new MmCuratedSpec(
   "aud-elevenlabs-flash-v2.5", MmModalityAudio, "ElevenLabs Flash v2.5", "ElevenLabs", "global",
   "TTS 75ms低延迟高拟人", MmUnitLabelAudioChars, false, 110.00m, MmNormLabelAudioChars, 1m, false,
   "https://elevenlabs.io/pricing/api", "Scale档0.5cr/字约$110/百万字",
   null, null, null, MmCalibrationKind.None, 0m, true),

  // ===== 4. Embedding & Rerank (13 models, norm: ¥/1M) =====
  new MmCuratedSpec(
   "emb-siliconflow-bge-m3", MmModalityEmbedding, "BAAI/bge-m3", "硅基流动", "cn",
   "1024维 8K多语种免费", "每百万Token", true, 0m, MmNormLabelEmbedding, 1m, true,
   "https://cloud.siliconflow.cn/models", "开源RAG免费向量API",
   null, null, null, MmCalibrationKind.None, 0m, true),
  new MmCuratedSpec(
   "emb-openai-3-small", MmModalityEmbedding, "OpenAI text-embedding-3-small", "OpenAI", "global",
   "1536维 通用高性价比", "每百万Token", false, 0.02m, MmNormLabelEmbedding, 1m, false,
   "https://openai.com/api/pricing/", "轻量检索首选",
   "openai", new string[] { "text-embedding-3-small" }, null,
   MmCalibrationKind.EmbeddingInputMtok, 1m, true),
  new MmCuratedSpec(
   "emb-voyage-3.5-lite", MmModalityEmbedding, "Voyage-3.5-lite", "Voyage AI", "global",
   "1024维 32K低价高速", "每百万Token", false, 0.02m, MmNormLabelEmbedding, 1m, false,
   "https://docs.voyageai.com/docs/pricing", "官方低延迟检索档",
   "voyageai", new string[] { "voyage-3.5-lite", "voyage-3-lite" }, null,
   MmCalibrationKind.EmbeddingInputMtok, 1m, false),
  new MmCuratedSpec(
   "emb-jina-v3", MmModalityEmbedding, "Jina Embeddings v3", "Jina AI", "global",
   "1024维 8K长文本LoRA", "每百万Token", false, 0.02m, MmNormLabelEmbedding, 1m, false,
   "https://jina.ai/embeddings/", "多任务LoRA适配器",
   null, null, null, MmCalibrationKind.None, 0m, true),
  new MmCuratedSpec(
   "emb-zhipu-embedding-3", MmModalityEmbedding, "智谱 Embedding-3", "智谱开放平台", "cn",
   "2048维 中文RAG主力", "每百万Token", true, 0.50m, MmNormLabelEmbedding, 1m, false,
   "https://bigmodel.cn/pricing", "官价 ¥0.50/百万Token",
   null, null, null, MmCalibrationKind.None, 0m, true),
  new MmCuratedSpec(
   "emb-aliyun-text-v3", MmModalityEmbedding, "阿里百炼 text-embedding-v3", "阿里云百炼", "cn",
   "1024维 50+语种/中文强", "每百万Token", true, 0.50m, MmNormLabelEmbedding, 1m, false,
   "https://help.aliyun.com/zh/model-studio/getting-started/models", "官价 ¥0.50/百万Token",
   null, null, null, MmCalibrationKind.None, 0m, true),
  new MmCuratedSpec(
   "emb-mistral-embed", MmModalityEmbedding, "Mistral Embed", "Mistral", "global",
   "1024维 欧陆合规向量", "每百万Token", false, 0.10m, MmNormLabelEmbedding, 1m, false,
   "https://mistral.ai/pricing", "官方定价 $0.10/1M",
   "mistral", new string[] { "mistral-embed" }, null,
   MmCalibrationKind.EmbeddingInputMtok, 1m, false),
  new MmCuratedSpec(
   "emb-cohere-embed-v4", MmModalityEmbedding, "Cohere Embed v4.0", "Cohere", "global",
   "1536维 128K多模态检索", "每百万Token", false, 0.12m, MmNormLabelEmbedding, 1m, false,
   "https://cohere.com/pricing", "支持图文混合向量",
   "cohere", new string[] { "embed-v4.0" }, null,
   MmCalibrationKind.EmbeddingInputMtok, 1m, false),
  new MmCuratedSpec(
   "emb-openai-3-large", MmModalityEmbedding, "OpenAI text-embedding-3-large", "OpenAI", "global",
   "3072维 高精度语义检索", "每百万Token", false, 0.13m, MmNormLabelEmbedding, 1m, false,
   "https://openai.com/api/pricing/", "支持Matryoshka降维",
   "openai", new string[] { "text-embedding-3-large" }, null,
   MmCalibrationKind.EmbeddingInputMtok, 1m, true),
  new MmCuratedSpec(
   "emb-google-gemini-001", MmModalityEmbedding, "Google gemini-embedding-001", "Google", "global",
   "3072维 多语种MRL", "每百万Token", false, 0.15m, MmNormLabelEmbedding, 1m, false,
   "https://ai.google.dev/gemini-api/docs/pricing", "Gemini官方向量模型",
   "google", new string[] { "gemini-embedding-001" }, null,
   MmCalibrationKind.EmbeddingInputMtok, 1m, true),
  new MmCuratedSpec(
   "emb-voyage-3-large", MmModalityEmbedding, "Voyage-3-large", "Voyage AI", "global",
   "1024/2048维 32K旗舰RAG", "每百万Token", false, 0.18m, MmNormLabelEmbedding, 1m, false,
   "https://docs.voyageai.com/docs/pricing", "法律/金融/通用检索SOTA",
   "voyageai", new string[] { "voyage-3-large" }, null,
   MmCalibrationKind.EmbeddingInputMtok, 1m, true),
  new MmCuratedSpec(
   "emb-voyage-code-3", MmModalityEmbedding, "Voyage-code-3", "Voyage AI", "global",
   "1024维 32K代码检索专精", "每百万Token", false, 0.18m, MmNormLabelEmbedding, 1m, false,
   "https://docs.voyageai.com/docs/pricing", "代码库语义搜索专精",
   "voyageai", new string[] { "voyage-code-3" }, null,
   MmCalibrationKind.EmbeddingInputMtok, 1m, true),
  new MmCuratedSpec(
   "emb-cohere-rerank-3.5", MmModalityEmbedding, "Cohere Rerank v3.5", "Cohere", "global",
   "Rerank 跨语种RAG精排", "每千次搜索", false, 2.00m, MmNormLabelEmbedding, 0.2m, false,
   "https://cohere.com/pricing", "$2/千次搜索(按5K tok/次折算)",
   null, null, null, MmCalibrationKind.None, 0m, true)
 };

 static bool MmSafeRegexIsMatch(Regex regex, string input) {
  if (regex == null || string.IsNullOrEmpty(input)) return false;
  try {
   return regex.IsMatch(input);
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static decimal MmNormalizeDecimal(decimal value, int maxDecimals) {
  decimal rounded = Math.Round(value, maxDecimals, MidpointRounding.AwayFromZero);
  if (rounded == 0m) return 0m;
  string fmt = maxDecimals <= 2 ? "0.##" : "0.####";
  decimal clean;
  if (decimal.TryParse(rounded.ToString(fmt, CultureInfo.InvariantCulture), NumberStyles.Number, CultureInfo.InvariantCulture, out clean)) {
   return clean;
  }
  return rounded;
 }

 static decimal MmNormalizeNormCny(decimal value) {
  if (value <= 0m) return 0m;
  return MmNormalizeDecimal(value, value < 1m ? 4 : 2);
 }

 static bool MmTryParseDecimal(object raw, out decimal value) {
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

 static string MmGetDictString(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return "";
  return Convert.ToString(obj, CultureInfo.InvariantCulture) ?? "";
 }

 static string MmTruncateText(string value, int maxLen) {
  if (string.IsNullOrWhiteSpace(value)) return "";
  string s = value.Trim();
  if (maxLen > 0 && s.Length > maxLen) {
   int cut = maxLen;
   if (cut > 0 && char.IsHighSurrogate(s[cut - 1])) cut--;
   return s.Substring(0, cut);
  }
  return s;
 }

 static bool MmTrySanitizeHttpsUrl(string rawUrl, out string safeUrl) {
  safeUrl = null;
  if (string.IsNullOrWhiteSpace(rawUrl)) return false;
  Uri parsed;
  if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out parsed)) return false;
  if (!IsSafeHttpsUri(parsed)) return false;
  safeUrl = parsed.AbsoluteUri;
  return true;
 }

 static bool MmTryReadUsdCnyFromFile(string path, out decimal rate) {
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
    var m = mmUsdCnyHeadRegex.Match(head);
    decimal parsed;
    if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)) {
     if (parsed >= MultimodalMediaMinUsdCny && parsed <= MultimodalMediaMaxUsdCny) {
      rate = MmNormalizeDecimal(parsed, 4);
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
    if (root != null && root.TryGetValue("usd_cny", out rateObj) && MmTryParseDecimal(rateObj, out parsedFull)) {
     if (parsedFull >= MultimodalMediaMinUsdCny && parsedFull <= MultimodalMediaMaxUsdCny) {
      rate = MmNormalizeDecimal(parsedFull, 4);
      return true;
     }
    }
   }
  } catch (Exception) { }
  return false;
 }

 internal static decimal ReadMultimodalMediaUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return MultimodalMediaFallbackUsdCny;
  string[] candidates = {
   Path.Combine(cacheDir, "live-sms-prices.json"),
   Path.Combine(cacheDir, "live-model-radar.json")
  };
  for (int i = 0; i < candidates.Length; i++) {
   decimal rate;
   if (MmTryReadUsdCnyFromFile(candidates[i], out rate)) {
    return rate;
   }
  }
  return MultimodalMediaFallbackUsdCny;
 }

 static bool MmExtractGenAiPriceNumber(object obj, out decimal value) {
  if (MmTryParseDecimal(obj, out value)) {
   return value >= 0m;
  }
  var dict = obj as Dictionary<string, object>;
  if (dict != null) {
   object baseObj;
   if (dict.TryGetValue("base", out baseObj) && MmTryParseDecimal(baseObj, out value)) {
    return value >= 0m;
   }
  }
  value = 0m;
  return false;
 }

 static Dictionary<string, object> MmSelectGenAiPriceDict(object pricesObj, DateTime utcNow) {
  if (pricesObj == null) return null;
  var direct = pricesObj as Dictionary<string, object>;
  if (direct != null) return direct;

  var list = pricesObj as IList;
  if (list == null || list.Count == 0) return null;

  Dictionary<string, object> defaultPrices = null;
  Dictionary<string, object> bestDatePrices = null;
  DateTime bestStartDate = DateTime.MinValue;
  Dictionary<string, object> activeTimePrices = null;

  for (int i = 0; i < list.Count; i++) {
   var entry = list[i] as Dictionary<string, object>;
   if (entry == null) continue;
   object pObj;
   if (!entry.TryGetValue("prices", out pObj)) continue;
   var pDict = pObj as Dictionary<string, object>;
   if (pDict == null) continue;

   object cObj;
   var constraint = entry.TryGetValue("constraint", out cObj) ? (cObj as Dictionary<string, object>) : null;
   if (constraint == null || constraint.Count == 0) {
    defaultPrices = pDict;
    continue;
   }

   string startDateStr = MmGetDictString(constraint, "start_date");
   if (!string.IsNullOrEmpty(startDateStr)) {
    DateTime sd;
    if (DateTime.TryParseExact(startDateStr, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out sd)) {
     if (utcNow.Date >= sd.Date && sd >= bestStartDate) {
      bestStartDate = sd;
      bestDatePrices = pDict;
     }
    }
    continue;
   }

   string startTimeStr = MmGetDictString(constraint, "start_time");
   string endTimeStr = MmGetDictString(constraint, "end_time");
   if (!string.IsNullOrEmpty(startTimeStr) && !string.IsNullOrEmpty(endTimeStr)) {
    TimeSpan st, et;
    if (TimeSpan.TryParse(startTimeStr.TrimEnd('Z', 'z'), CultureInfo.InvariantCulture, out st)
     && TimeSpan.TryParse(endTimeStr.TrimEnd('Z', 'z'), CultureInfo.InvariantCulture, out et)) {
     TimeSpan nowTod = utcNow.TimeOfDay;
     bool inWindow = st <= et ? (nowTod >= st && nowTod <= et) : (nowTod >= st || nowTod <= et);
     if (inWindow) {
      activeTimePrices = pDict;
     }
    }
   }
  }

  Dictionary<string, object> chosen = bestDatePrices ?? activeTimePrices ?? defaultPrices;
  if (chosen == null) {
   var lastEntry = list[list.Count - 1] as Dictionary<string, object>;
   object pObj;
   if (lastEntry != null && lastEntry.TryGetValue("prices", out pObj)) {
    chosen = pObj as Dictionary<string, object>;
   }
  }
  return chosen;
 }

 static Dictionary<string, MmGenAiPriceRecord> ParseGenAiMultimodalPrices(string raw, DateTime utcNow, out int mediaCount, out bool ok) {
  var index = new Dictionary<string, MmGenAiPriceRecord>(StringComparer.OrdinalIgnoreCase);
  mediaCount = 0;
  ok = false;
  if (!IsLikelyValidJson(raw)) return index;

  try {
   var arr = Codec().DeserializeObject(raw) as object[];
   if (arr == null || arr.Length == 0) return index;

   int validProviders = 0;
   for (int i = 0; i < arr.Length; i++) {
    var provDict = arr[i] as Dictionary<string, object>;
    if (provDict == null) continue;
    string provId = MmGetDictString(provDict, "id").Trim();
    if (string.IsNullOrEmpty(provId)) continue;

    object modelsObj;
    if (!provDict.TryGetValue("models", out modelsObj)) continue;
    var modelsList = modelsObj as IList;
    if (modelsList == null || modelsList.Count == 0) continue;
    validProviders++;

    for (int j = 0; j < modelsList.Count; j++) {
     var mDict = modelsList[j] as Dictionary<string, object>;
     if (mDict == null) continue;
     string modelId = MmGetDictString(mDict, "id").Trim();
     if (string.IsNullOrEmpty(modelId)) continue;

     object pricesObj;
     if (!mDict.TryGetValue("prices", out pricesObj)) continue;
     var pDict = MmSelectGenAiPriceDict(pricesObj, utcNow);
     if (pDict == null || pDict.Count == 0) continue;

     decimal? inMtok = null;
     decimal? outMtok = null;
     decimal? inAudioMtok = null;
     decimal? outAudioMtok = null;

     object tmpObj;
     decimal tmpVal;
     if (pDict.TryGetValue("input_mtok", out tmpObj) && MmExtractGenAiPriceNumber(tmpObj, out tmpVal)) {
      inMtok = tmpVal;
     }
     if (pDict.TryGetValue("output_mtok", out tmpObj) && MmExtractGenAiPriceNumber(tmpObj, out tmpVal)) {
      outMtok = tmpVal;
     }
     if (pDict.TryGetValue("input_audio_mtok", out tmpObj) && MmExtractGenAiPriceNumber(tmpObj, out tmpVal)) {
      inAudioMtok = tmpVal;
     }
     if (pDict.TryGetValue("output_audio_mtok", out tmpObj) && MmExtractGenAiPriceNumber(tmpObj, out tmpVal)) {
      outAudioMtok = tmpVal;
     }

     if (!inMtok.HasValue && !outMtok.HasValue && !inAudioMtok.HasValue && !outAudioMtok.HasValue) continue;

     bool isMediaModel = inAudioMtok.HasValue
      || outAudioMtok.HasValue
      || (inMtok.HasValue && !outMtok.HasValue)
      || MmSafeRegexIsMatch(mmGenAiMediaModelRegex, modelId);
     if (!isMediaModel) continue;

     string key = provId + "/" + modelId;
     if (!index.ContainsKey(key)) {
      index[key] = new MmGenAiPriceRecord {
       ProviderId = provId,
       ModelId = modelId,
       InputMtok = inMtok,
       OutputMtok = outMtok,
       InputAudioMtok = inAudioMtok,
       OutputAudioMtok = outAudioMtok
      };
      mediaCount++;
     }
    }
   }

   ok = validProviders > 0 && mediaCount > 0;
  } catch (Exception) {
   index.Clear();
   mediaCount = 0;
   ok = false;
  }
  return index;
 }

 static bool MmHasOutputMediaModality(Dictionary<string, object> archDict) {
  if (archDict == null) return false;
  object outModObj;
  var outList = archDict.TryGetValue("output_modalities", out outModObj) ? (outModObj as IList) : null;
  if (outList != null) {
   for (int i = 0; i < outList.Count; i++) {
    if (outList[i] == null) continue;
    string tok = Convert.ToString(outList[i], CultureInfo.InvariantCulture);
    if (string.Equals(tok, "image", StringComparison.OrdinalIgnoreCase)
     || string.Equals(tok, "audio", StringComparison.OrdinalIgnoreCase)
     || string.Equals(tok, "video", StringComparison.OrdinalIgnoreCase)
     || string.Equals(tok, "embeddings", StringComparison.OrdinalIgnoreCase)) {
     return true;
    }
   }
  }
  string modality = MmGetDictString(archDict, "modality");
  int arrow = modality.IndexOf("->", StringComparison.Ordinal);
  if (arrow >= 0 && arrow + 2 < modality.Length) {
   string outputSide = modality.Substring(arrow + 2);
   if (outputSide.IndexOf("image", StringComparison.OrdinalIgnoreCase) >= 0
    || outputSide.IndexOf("audio", StringComparison.OrdinalIgnoreCase) >= 0
    || outputSide.IndexOf("video", StringComparison.OrdinalIgnoreCase) >= 0) {
    return true;
   }
  }
  return false;
 }

 static bool MmIsExcludedOpenRouterMediaVariant(string id) {
  if (string.IsNullOrWhiteSpace(id)) return true;
  if (id.StartsWith("~", StringComparison.Ordinal)) return true;
  if (id.StartsWith("openrouter/auto", StringComparison.OrdinalIgnoreCase)) return true;
  if (id.EndsWith(":batch", StringComparison.OrdinalIgnoreCase)) return true;
  if (id.EndsWith(":tee", StringComparison.OrdinalIgnoreCase)) return true;
  if (id.EndsWith(":nitro", StringComparison.OrdinalIgnoreCase)) return true;
  if (id.EndsWith(":floor", StringComparison.OrdinalIgnoreCase)) return true;
  return false;
 }

 static Dictionary<string, MmOpenRouterRecord> ParseOpenRouterMultimodalPrices(string raw, out int mediaCount, out bool ok) {
  var index = new Dictionary<string, MmOpenRouterRecord>(StringComparer.OrdinalIgnoreCase);
  mediaCount = 0;
  ok = false;
  if (!IsLikelyValidJson(raw)) return index;

  try {
   var root = Codec().DeserializeObject(raw) as Dictionary<string, object>;
   if (root == null) return index;
   object dataObj;
   if (!root.TryGetValue("data", out dataObj)) return index;
   var dataList = dataObj as IList;
   if (dataList == null || dataList.Count == 0) return index;

   int validRows = 0;
   for (int i = 0; i < dataList.Count; i++) {
    var mDict = dataList[i] as Dictionary<string, object>;
    if (mDict == null) continue;
    string id = MmGetDictString(mDict, "id").Trim();
    if (MmIsExcludedOpenRouterMediaVariant(id)) continue;

    object pricingObj;
    var pricing = mDict.TryGetValue("pricing", out pricingObj) ? (pricingObj as Dictionary<string, object>) : null;
    if (pricing == null) continue;
    validRows++;

    decimal? promptTok = null;
    decimal? compTok = null;
    decimal? imgOutTok = null;
    decimal? audInTok = null;
    decimal? audOutTok = null;
    decimal? reqUsd = null;

    object tmpObj;
    decimal tmpVal;
    if (pricing.TryGetValue("prompt", out tmpObj) && MmTryParseDecimal(tmpObj, out tmpVal) && tmpVal >= 0m) {
     promptTok = tmpVal;
    }
    if (pricing.TryGetValue("completion", out tmpObj) && MmTryParseDecimal(tmpObj, out tmpVal) && tmpVal >= 0m) {
     compTok = tmpVal;
    }
    if (pricing.TryGetValue("image_output", out tmpObj) && MmTryParseDecimal(tmpObj, out tmpVal) && tmpVal > 0m) {
     imgOutTok = tmpVal;
    }
    if (pricing.TryGetValue("audio", out tmpObj) && MmTryParseDecimal(tmpObj, out tmpVal) && tmpVal > 0m) {
     audInTok = tmpVal;
    }
    if (pricing.TryGetValue("audio_output", out tmpObj) && MmTryParseDecimal(tmpObj, out tmpVal) && tmpVal > 0m) {
     audOutTok = tmpVal;
    }
    if (pricing.TryGetValue("request", out tmpObj) && MmTryParseDecimal(tmpObj, out tmpVal) && tmpVal > 0m) {
     reqUsd = tmpVal;
    }

    object archObj;
    var arch = mDict.TryGetValue("architecture", out archObj) ? (archObj as Dictionary<string, object>) : null;
    bool hasMediaOut = MmHasOutputMediaModality(arch);
    bool hasMediaPricing = imgOutTok.HasValue || audOutTok.HasValue || reqUsd.HasValue;
    bool matchesMediaId = MmSafeRegexIsMatch(mmOpenRouterMediaIdRegex, id);

    if (!hasMediaOut && !hasMediaPricing && !matchesMediaId) continue;
    if (!promptTok.HasValue && !imgOutTok.HasValue && !audInTok.HasValue && !audOutTok.HasValue && !reqUsd.HasValue) continue;

    if (!index.ContainsKey(id)) {
     index[id] = new MmOpenRouterRecord {
      Id = id,
      PromptPerToken = promptTok,
      CompletionPerToken = compTok,
      ImageOutputPerToken = imgOutTok,
      AudioInputPerToken = audInTok,
      AudioOutputPerToken = audOutTok,
      RequestUsd = reqUsd
     };
     mediaCount++;
    }
   }

   ok = validRows > 0 && mediaCount > 0;
  } catch (Exception) {
   index.Clear();
   mediaCount = 0;
   ok = false;
  }
  return index;
 }

 static bool TryCalibrateFromGenAi(
  MmCuratedSpec spec,
  Dictionary<string, MmGenAiPriceRecord> gpIndex,
  out decimal calibratedUsd) {
  calibratedUsd = 0m;
  if (spec == null || gpIndex == null || gpIndex.Count == 0) return false;
  if (string.IsNullOrEmpty(spec.GenAiProvider) || spec.GenAiModelIds == null || spec.GenAiModelIds.Length == 0) return false;
  if (spec.Calibration == MmCalibrationKind.None) return false;

  for (int i = 0; i < spec.GenAiModelIds.Length; i++) {
   string key = spec.GenAiProvider + "/" + spec.GenAiModelIds[i];
   MmGenAiPriceRecord rec;
   if (!gpIndex.TryGetValue(key, out rec) || rec == null) continue;

   decimal computed = 0m;
   bool matched = false;
   if (spec.Calibration == MmCalibrationKind.EmbeddingInputMtok && rec.InputMtok.HasValue && rec.InputMtok.Value > 0m) {
    computed = rec.InputMtok.Value * spec.CalibrationFactor;
    matched = true;
   } else if (spec.Calibration == MmCalibrationKind.AudioInputMtokToHour && rec.InputAudioMtok.HasValue && rec.InputAudioMtok.Value > 0m) {
    computed = rec.InputAudioMtok.Value * spec.CalibrationFactor;
    matched = true;
   } else if (spec.Calibration == MmCalibrationKind.AudioOutputMtokTo1MChars && rec.OutputAudioMtok.HasValue && rec.OutputAudioMtok.Value > 0m) {
    computed = rec.OutputAudioMtok.Value * spec.CalibrationFactor;
    matched = true;
   } else if (spec.Calibration == MmCalibrationKind.ImageOutputTokens && rec.OutputMtok.HasValue && rec.OutputMtok.Value > 0m) {
    // Only apply genai-prices output_mtok for image models whose output_mtok represents image output token pricing (>= 25 USD/Mtok).
    if (rec.OutputMtok.Value >= 25m) {
     computed = (rec.OutputMtok.Value / 1000000m) * spec.CalibrationFactor;
     matched = true;
    }
   }

   if (matched && computed > 0m && computed < 10000m) {
    calibratedUsd = MmNormalizeDecimal(computed, 4);
    return true;
   }
  }
  return false;
 }

 static bool TryCalibrateFromOpenRouter(
  MmCuratedSpec spec,
  Dictionary<string, MmOpenRouterRecord> orIndex,
  out decimal calibratedUsd) {
  calibratedUsd = 0m;
  if (spec == null || orIndex == null || orIndex.Count == 0) return false;
  if (spec.OpenRouterIds == null || spec.OpenRouterIds.Length == 0) return false;
  if (spec.Calibration == MmCalibrationKind.None) return false;

  for (int i = 0; i < spec.OpenRouterIds.Length; i++) {
   MmOpenRouterRecord rec;
   if (!orIndex.TryGetValue(spec.OpenRouterIds[i], out rec) || rec == null) continue;

   decimal computed = 0m;
   bool matched = false;
   if (spec.Calibration == MmCalibrationKind.ImageOutputTokens && rec.ImageOutputPerToken.HasValue && rec.ImageOutputPerToken.Value > 0m) {
    computed = rec.ImageOutputPerToken.Value * spec.CalibrationFactor;
    matched = true;
   } else if (spec.Calibration == MmCalibrationKind.AudioInputMtokToHour && rec.AudioInputPerToken.HasValue && rec.AudioInputPerToken.Value > 0m) {
    computed = rec.AudioInputPerToken.Value * 1000000m * spec.CalibrationFactor;
    matched = true;
   } else if (spec.Calibration == MmCalibrationKind.EmbeddingInputMtok && rec.PromptPerToken.HasValue && rec.PromptPerToken.Value > 0m) {
    computed = rec.PromptPerToken.Value * 1000000m * spec.CalibrationFactor;
    matched = true;
   }

   if (matched && computed > 0m && computed < 10000m) {
    calibratedUsd = MmNormalizeDecimal(computed, 4);
    return true;
   }
  }
  return false;
 }

 static Dictionary<string, MultimodalMediaItem> ParseExistingMultimodalMediaCache(string raw) {
  var map = new Dictionary<string, MultimodalMediaItem>(StringComparer.OrdinalIgnoreCase);
  if (!IsLikelyValidJson(raw)) return map;
  try {
   var parsed = Codec().Deserialize<MultimodalMediaPayload>(raw);
   if (parsed == null || parsed.items == null) return map;
   for (int i = 0; i < parsed.items.Count; i++) {
    var item = parsed.items[i];
    if (item == null || string.IsNullOrWhiteSpace(item.id)) continue;
    if (!map.ContainsKey(item.id)) {
     map[item.id] = item;
    }
   }
  } catch (Exception) {
   map.Clear();
  }
  return map;
 }

 static int GetModalitySortOrder(string modality) {
  if (string.Equals(modality, MmModalityImage, StringComparison.Ordinal)) return 1;
  if (string.Equals(modality, MmModalityVideo, StringComparison.Ordinal)) return 2;
  if (string.Equals(modality, MmModalityAudio, StringComparison.Ordinal)) return 3;
  if (string.Equals(modality, MmModalityEmbedding, StringComparison.Ordinal)) return 4;
  return 99;
 }

 static int GetAudioSubSortOrder(string unitLabel) {
  if (string.Equals(unitLabel, MmUnitLabelAudioHour, StringComparison.Ordinal)) return 1;
  if (string.Equals(unitLabel, MmUnitLabelAudioChars, StringComparison.Ordinal)) return 2;
  return 3;
 }

 static int CompareMultimodalMediaItems(MultimodalMediaItem a, MultimodalMediaItem b) {
  int c = GetModalitySortOrder(a.modality).CompareTo(GetModalitySortOrder(b.modality));
  if (c != 0) return c;
  if (string.Equals(a.modality, MmModalityAudio, StringComparison.Ordinal)) {
   c = GetAudioSubSortOrder(a.unit_label).CompareTo(GetAudioSubSortOrder(b.unit_label));
   if (c != 0) return c;
  }
  c = b.is_free.CompareTo(a.is_free);
  if (c != 0) return c;
  c = a.norm_cny.CompareTo(b.norm_cny);
  if (c != 0) return c;
  c = b.live_verified.CompareTo(a.live_verified);
  if (c != 0) return c;
  return StringComparer.OrdinalIgnoreCase.Compare(a.id ?? "", b.id ?? "");
 }

 static MultimodalMediaSummary BuildMultimodalMediaSummary(List<MultimodalMediaItem> items) {
  var summary = new MultimodalMediaSummary();
  if (items == null) return summary;
  summary.total = items.Count;
  for (int i = 0; i < items.Count; i++) {
   var it = items[i];
   if (it == null) continue;
   if (string.Equals(it.modality, MmModalityImage, StringComparison.Ordinal)) summary.image_count++;
   else if (string.Equals(it.modality, MmModalityVideo, StringComparison.Ordinal)) summary.video_count++;
   else if (string.Equals(it.modality, MmModalityAudio, StringComparison.Ordinal)) summary.audio_count++;
   else if (string.Equals(it.modality, MmModalityEmbedding, StringComparison.Ordinal)) summary.embedding_count++;
   if (it.is_free) summary.free_count++;
  }
  return summary;
 }

 static bool TrimOneOptionalMultimodalItem(List<MultimodalMediaItem> items, HashSet<string> coreIds) {
  int img = 0, vid = 0, aud = 0, emb = 0;
  for (int i = 0; i < items.Count; i++) {
   string m = items[i].modality;
   if (m == MmModalityImage) img++;
   else if (m == MmModalityVideo) vid++;
   else if (m == MmModalityAudio) aud++;
   else if (m == MmModalityEmbedding) emb++;
  }

  for (int i = items.Count - 1; i >= 0; i--) {
   var it = items[i];
   if (coreIds.Contains(it.id)) continue;
   if (it.modality == MmModalityImage && img <= 12) continue;
   if (it.modality == MmModalityVideo && vid <= 10) continue;
   if (it.modality == MmModalityAudio && aud <= 10) continue;
   if (it.modality == MmModalityEmbedding && emb <= 10) continue;
   items.RemoveAt(i);
   return true;
  }
  return false;
 }

 internal static string BuildMultimodalMediaRadarJson(
  string genaiPricesRaw,
  string openRouterRaw,
  string existingCacheRaw,
  decimal usdCny) {
  DateTime utcNow = DateTime.UtcNow;
  decimal safeUsdCny = (usdCny >= MultimodalMediaMinUsdCny && usdCny <= MultimodalMediaMaxUsdCny)
   ? MmNormalizeDecimal(usdCny, 4)
   : MultimodalMediaFallbackUsdCny;

  int gpCount;
  bool gpOk;
  var gpIndex = ParseGenAiMultimodalPrices(genaiPricesRaw, utcNow, out gpCount, out gpOk);

  int orCount;
  bool orOk;
  var orIndex = ParseOpenRouterMultimodalPrices(openRouterRaw, out orCount, out orOk);

  var existingById = ParseExistingMultimodalMediaCache(existingCacheRaw);
  var coreIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  var items = new List<MultimodalMediaItem>(mmCuratedCatalog.Length);

  for (int i = 0; i < mmCuratedCatalog.Length; i++) {
   var spec = mmCuratedCatalog[i];
   string safeUrl;
   if (!MmTrySanitizeHttpsUrl(spec.Url, out safeUrl)) continue;
   if (spec.CoreRequired) coreIds.Add(spec.Id);

   bool isFree = spec.IsFree;
   bool liveVerified = false;
   decimal rawUnitUsd;
   decimal rawUnitCny;

   if (isFree) {
    rawUnitUsd = 0m;
    rawUnitCny = 0m;
   } else if (spec.IsCnyBase) {
    rawUnitCny = spec.BasePrice;
    rawUnitUsd = spec.BasePrice / safeUsdCny;
   } else {
    rawUnitUsd = spec.BasePrice;
    decimal liveUsd;
    bool calibratedNow = false;

    bool hasGenAiMap = !string.IsNullOrEmpty(spec.GenAiProvider) && spec.GenAiModelIds != null && spec.GenAiModelIds.Length > 0;
    bool hasOpenRouterMap = spec.OpenRouterIds != null && spec.OpenRouterIds.Length > 0;

    // Prefer OpenRouter direct image_output token pricing when available; otherwise use official genai-prices first.
    if (spec.Calibration == MmCalibrationKind.ImageOutputTokens && orOk && TryCalibrateFromOpenRouter(spec, orIndex, out liveUsd)) {
     rawUnitUsd = liveUsd;
     liveVerified = true;
     calibratedNow = true;
    } else if (gpOk && TryCalibrateFromGenAi(spec, gpIndex, out liveUsd)) {
     rawUnitUsd = liveUsd;
     liveVerified = true;
     calibratedNow = true;
    } else if (orOk && TryCalibrateFromOpenRouter(spec, orIndex, out liveUsd)) {
     rawUnitUsd = liveUsd;
     liveVerified = true;
     calibratedNow = true;
    }

    // Preserve previous live calibration when the backing remote source failed on this run.
    if (!calibratedNow && existingById.Count > 0) {
     bool backingSourceFailed = (hasGenAiMap && !gpOk) || (hasOpenRouterMap && !orOk);
     MultimodalMediaItem prevItem;
     if (backingSourceFailed
      && existingById.TryGetValue(spec.Id, out prevItem)
      && prevItem != null
      && prevItem.live_verified
      && prevItem.unit_usd > 0m
      && prevItem.unit_usd < 10000m) {
      rawUnitUsd = prevItem.unit_usd;
      liveVerified = true;
     }
    }

    rawUnitCny = rawUnitUsd * safeUsdCny;
   }

   decimal normCny = isFree ? 0m : MmNormalizeNormCny(rawUnitCny * spec.NormMultiplier);

   items.Add(new MultimodalMediaItem {
    id = spec.Id,
    modality = spec.Modality,
    name = spec.Name,
    vendor = spec.Vendor,
    region = spec.Region,
    spec = spec.Spec,
    unit_label = spec.UnitLabel,
    unit_usd = isFree ? 0m : MmNormalizeDecimal(rawUnitUsd, 4),
    unit_cny = isFree ? 0m : MmNormalizeDecimal(rawUnitCny, 4),
    norm_metric_label = spec.NormMetricLabel,
    norm_cny = normCny,
    is_free = isFree,
    live_verified = liveVerified,
    url = safeUrl,
    note = spec.Note
   });
  }

  items.Sort(CompareMultimodalMediaItems);

  var sources = new Dictionary<string, MultimodalMediaSourceStatus>(3, StringComparer.Ordinal);
  sources["genai_prices"] = new MultimodalMediaSourceStatus {
   ok = gpOk,
   count = gpOk ? gpCount : 0
  };
  sources["openrouter"] = new MultimodalMediaSourceStatus {
   ok = orOk,
   count = orOk ? orCount : 0
  };
  sources["curated_official"] = new MultimodalMediaSourceStatus {
   ok = true,
   count = items.Count
  };

  var payload = new MultimodalMediaPayload {
   updated_at = utcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
   usd_cny = safeUsdCny,
   sources = sources,
   summary = BuildMultimodalMediaSummary(items),
   items = items
  };

  var codec = Codec();
  var utf8NoBom = new UTF8Encoding(false);
  string serialized = codec.Serialize(payload);

  if (utf8NoBom.GetByteCount(serialized) > MultimodalMediaMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].note = MmTruncateText(payload.items[i].note, 16);
   }
   serialized = codec.Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > MultimodalMediaMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].note = "";
   }
   serialized = codec.Serialize(payload);
  }

  while (utf8NoBom.GetByteCount(serialized) > MultimodalMediaMaxPayloadBytes) {
   if (!TrimOneOptionalMultimodalItem(payload.items, coreIds)) break;
   payload.sources["curated_official"].count = payload.items.Count;
   payload.summary = BuildMultimodalMediaSummary(payload.items);
   serialized = codec.Serialize(payload);
  }

  return serialized;
 }

 static async Task<string> FetchMultimodalSourceSafeAsync(HttpClient primary, HttpClient fallback, string url) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(MultimodalMediaSourceTimeoutSeconds))) {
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
        attemptCts.CancelAfter(TimeSpan.FromSeconds(7));
       }
       using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, ApiAccept, attemptCts.Token)) {
        resp.EnsureSuccessStatusCode();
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

 internal static async Task<string> BuildMultimodalMediaRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   string livePath = Path.Combine(cacheDir, "live-media-prices.json");
   try {
    if (File.Exists(livePath)) {
     string content = File.ReadAllText(livePath, Encoding.UTF8);
     if (IsLikelyValidJson(content)) existingRaw = content;
    }
   } catch (Exception) { }
  }

  decimal usdCny = ReadMultimodalMediaUsdCny(cacheDir);

  var gpTask = FetchMultimodalSourceSafeAsync(primary, fallback, MultimodalGenAiPricesUrl);
  var orTask = FetchMultimodalSourceSafeAsync(primary, fallback, MultimodalOpenRouterModelsUrl);

  await Task.WhenAll(gpTask, orTask);

  string gpRaw = gpTask.Result;
  string orRaw = orTask.Result;

  return await Task.Run(() => BuildMultimodalMediaRadarJson(gpRaw, orRaw, existingRaw, usdCny));
 }

 internal static void SaveMultimodalMediaCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid multimodal media radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > MultimodalMediaMaxPayloadBytes) {
   throw new InvalidDataException("Multimodal media radar cache exceeds 30 KB limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  string livePath = Path.Combine(cacheDir, "live-media-prices.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncMultimodalMediaRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-media-prices.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, MultimodalMediaTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["media-prices.jsonState"] = "ok";
    data["media-prices.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm");
   }
   return;
  }

  try {
   string payload = await BuildMultimodalMediaRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   if (!IsLikelyValidJson(payload)) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["media-prices.jsonState"] = "error"; }
    }
    return;
   }
   SaveLiveCache("media-prices.json", payload);
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["media-prices.jsonState"] = "error"; }
   }
  }
 }
}
