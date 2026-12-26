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
 internal static readonly TimeSpan RealtimeVoiceTtl = TimeSpan.FromMinutes(240);

 const int RealtimeVoiceMaxPayloadBytes = 26624;
 const int RealtimeVoiceConcurrency = 4;
 const int RealtimeVoiceSourceTimeoutSeconds = 12;
 const int RealtimeVoicePrimaryAttemptSeconds = 7;
 const int RealtimeVoiceMaxResponseBytes = 6 * 1024 * 1024;

 const decimal RealtimeVoiceFallbackUsdCny = 7.25m;
 const decimal RealtimeVoiceMinUsdCny = 6.0m;
 const decimal RealtimeVoiceMaxUsdCny = 8.5m;
 const decimal RealtimeVoiceFallbackGpu24gCnyHr = 0.90m;

 const string RtvCatS2s = "s2s_realtime";
 const string RtvCatAgentStack = "voice_agent_stack";
 const string RtvCatVoiceClone = "voice_clone_tts";
 const string RtvCatTalkingAvatar = "talking_avatar";

 const string RtvLiveKitAtomUrl = "https://github.com/livekit/agents/releases.atom";
 const string RtvPipecatAtomUrl = "https://github.com/pipecat-ai/pipecat/releases.atom";
 const string RtvFishSpeechAtomUrl = "https://github.com/fishaudio/fish-speech/releases.atom";
 const string RtvF5TtsAtomUrl = "https://github.com/SWivid/F5-TTS/releases.atom";
 const string RtvFasterWhisperAtomUrl = "https://github.com/SYSTRAN/faster-whisper/releases.atom";

 static readonly Regex rtvUsdCnyHeadRegex = new Regex(
  @"""usd_cny""\s*:\s*([0-9]+(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex rtvReleaseTagUrlRegex = new Regex(
  @"/releases/tag/([^?#]+)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex rtvAtomIdTagRegex = new Regex(
  @"Repository/\d+/(.+)$",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex rtvRollingTagRegex = new Regex(
  @"^(?:nightly|latest|edge|dev|main|master|continuous|canary|snapshot)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex rtvMonorepoTagRegex = new Regex(
  @"^([A-Za-z0-9._-]+)(?:@|/)v?(\d+\.\d+(?:\.\d+)?(?:[-+][0-9A-Za-z.-]+)?)$",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex rtvSemverExtractRegex = new Regex(
  @"v?(\d+\.\d+(?:\.\d+)?(?:[-+][0-9A-Za-z.-]+)?)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  TimeSpan.FromMilliseconds(500));

 static readonly Regex rtvControlCharRegex = new Regex(
  @"[\r\n\t\x00-\x1F\x7F]+",
  RegexOptions.Compiled,
  TimeSpan.FromMilliseconds(500));

 public sealed class RealtimeVoiceSourceStatus {
  public bool ok { get; set; }
  public string detail { get; set; }
 }

 public sealed class RealtimeVoiceSources {
  public RealtimeVoiceSourceStatus livekit_agents_atom { get; set; }
  public RealtimeVoiceSourceStatus pipecat_atom { get; set; }
  public RealtimeVoiceSourceStatus fish_speech_atom { get; set; }
  public RealtimeVoiceSourceStatus f5_tts_atom { get; set; }
  public RealtimeVoiceSourceStatus faster_whisper_atom { get; set; }
 }

 public sealed class RealtimeVoiceSelfHostRefs {
  public decimal gpu_24g_cny_hr { get; set; }
  public string gpu_24g_label { get; set; }
  public string media_audio_note { get; set; }
 }

 public sealed class RealtimeVoiceCategoriesSummary {
  public int s2s_realtime { get; set; }
  public int voice_agent_stack { get; set; }
  public int voice_clone_tts { get; set; }
  public int talking_avatar { get; set; }
 }

 public sealed class RealtimeVoiceRadarSummary {
  public int total { get; set; }
  public int live_sources_ok { get; set; }
  public int live_sources_total { get; set; }
  public int live_verified_items { get; set; }
  public int free_tier_count { get; set; }
  public int selfhost_count { get; set; }
  public int cn_friendly_count { get; set; }
  public RealtimeVoiceCategoriesSummary categories { get; set; }
 }

 public sealed class RealtimeVoiceRadarItem {
  public string id { get; set; }
  public string name { get; set; }
  public string vendor { get; set; }
  public string category { get; set; }
  public bool is_selfhost { get; set; }
  public bool cn_friendly { get; set; }
  public int latency_ms { get; set; }
  public bool has_free_tier { get; set; }
  public int free_mins_monthly { get; set; }
  public string free_note { get; set; }
  public decimal usd_per_min { get; set; }
  public decimal cny_per_min { get; set; }
  public decimal selfhost_gpu_cny_hr { get; set; }
  public string latest_version { get; set; }
  public string released_at { get; set; }
  public bool live_verified { get; set; }
  public string quick_cmd { get; set; }
  public string pitfall_note { get; set; }
  public string url { get; set; }
 }

 public sealed class RealtimeVoiceRadarPayload {
  public string updated_at { get; set; }
  public decimal usd_cny { get; set; }
  public RealtimeVoiceSources sources { get; set; }
  public RealtimeVoiceSelfHostRefs selfhost_refs { get; set; }
  public RealtimeVoiceRadarSummary summary { get; set; }
  public List<RealtimeVoiceRadarItem> items { get; set; }
 }

 internal sealed class RtvReleaseInfo {
  public bool Ok;
  public string Version;
  public string ReleasedAt;
  public string ReleaseUrl;
 }

 sealed class RtvPriorItem {
  public string LatestVersion;
  public string ReleasedAt;
 }

 sealed class RtvGpuMatch {
  public string Gpu;
  public int VramGb;
  public decimal CnyHr;
  public string Provider;
 }

 sealed class RtvMediaAudioRefs {
  public decimal DeepgramNova3UsdHr;
  public decimal FishAudioS1UsdMChar;
  public string SummaryNote;
 }

 sealed class RtvServiceSpec {
  public string Id;
  public string Name;
  public string Vendor;
  public string Category;
  public bool IsSelfHost;
  public bool NeedsGpuSelfHost;
  public bool CnFriendly;
  public int LatencyMs;
  public bool HasFreeTier;
  public int FreeMinsMonthly;
  public string FreeNote;
  public decimal BasePricePerMin;
  public bool IsCnyBase;
  public string AtomKey;
  public string QuickCmd;
  public string PitfallNote;
  public string Url;

  public RtvServiceSpec(
   string id,
   string name,
   string vendor,
   string category,
   bool isSelfHost,
   bool needsGpuSelfHost,
   bool cnFriendly,
   int latencyMs,
   bool hasFreeTier,
   int freeMinsMonthly,
   string freeNote,
   decimal basePricePerMin,
   bool isCnyBase,
   string atomKey,
   string quickCmd,
   string pitfallNote,
   string url) {
   Id = id;
   Name = name;
   Vendor = vendor;
   Category = category;
   IsSelfHost = isSelfHost;
   NeedsGpuSelfHost = needsGpuSelfHost;
   CnFriendly = cnFriendly;
   LatencyMs = latencyMs;
   HasFreeTier = hasFreeTier;
   FreeMinsMonthly = freeMinsMonthly;
   FreeNote = freeNote;
   BasePricePerMin = basePricePerMin;
   IsCnyBase = isCnyBase;
   AtomKey = atomKey;
   QuickCmd = quickCmd;
   PitfallNote = pitfallNote;
   Url = url;
  }
 }

 static readonly RtvServiceSpec[] rtvServiceCatalog = {
  // 1. s2s_realtime (6)
  new RtvServiceSpec(
   "openai-gpt-realtime",
   "OpenAI gpt-realtime",
   "OpenAI",
   RtvCatS2s,
   false, false, false, 320, false, 0,
   "无常驻免费额，按 WebRTC/WS 音频 Token 双向计费",
   0.15m, false, "",
   "curl -s https://api.openai.com/v1/realtime/sessions -H \"Authorization: Bearer <YOUR_API_KEY>\" -H \"Content-Type: application/json\" -d '{\"model\":\"gpt-realtime\",\"voice\":\"alloy\"}'",
   "长对话历史音频会持续滚雪球计输入 Token，需开启 context 截断与 VAD 静音检测",
   "https://openai.com/api/pricing/"),
  new RtvServiceSpec(
   "openai-gpt-4o-mini-realtime",
   "OpenAI gpt-4o-mini-realtime",
   "OpenAI",
   RtvCatS2s,
   false, false, false, 280, false, 0,
   "无免费额，价格约旗舰 gpt-realtime 的 30%",
   0.045m, false, "",
   "curl -s https://api.openai.com/v1/realtime/sessions -H \"Authorization: Bearer <YOUR_API_KEY>\" -H \"Content-Type: application/json\" -d '{\"model\":\"gpt-4o-mini-realtime-preview\",\"voice\":\"verse\"}'",
   "复杂工具调用与口音识别略逊于旗舰版；长会话同样需要定期压缩音频上下文",
   "https://openai.com/api/pricing/"),
  new RtvServiceSpec(
   "google-gemini-live",
   "Google Gemini Multimodal Live API",
   "Google",
   RtvCatS2s,
   false, false, false, 350, true, 150,
   "AI Studio 免费层含每日限频音频/视频实时体验（约 150 分钟/月）",
   0.032m, false, "",
   "pip install -U google-genai && python -c \"from google import genai; print(genai.Client().aio.live)\"",
   "单次 WebSocket 会话有 15 分钟时长上限，需客户端实现无缝 session resumption",
   "https://ai.google.dev/gemini-api/docs/live"),
  new RtvServiceSpec(
   "volc-doubao-realtime",
   "火山引擎豆包实时语音大模型",
   "火山引擎",
   RtvCatS2s,
   false, false, true, 300, true, 60,
   "实名开发者赠体验包（约 60 分钟全双工中文对话）",
   0.28m, true, "",
   "pip install websockets && python -c \"print('wss://openspeech.bytedance.com/api/v3/realtime/dialogue')\"",
   "中文语气自然与打断响应极快；高并发需单独申请 QPS 扩容并关注资源包有效期",
   "https://www.volcengine.com/docs/6561/1594356"),
  new RtvServiceSpec(
   "qwen-omni-turbo-realtime",
   "通义千问 Qwen-Omni-Turbo Realtime",
   "阿里云百炼",
   RtvCatS2s,
   false, false, true, 340, true, 100,
   "阿里云百炼新客赠免费 Token 包（折合实时语音约 100 分钟）",
   0.18m, true, "",
   "pip install dashscope && python -c \"import dashscope; print('wss://dashscope.aliyuncs.com/api-ws/v1/realtime')\"",
   "国内免梯直连且支持音视频多模态同传；同时开启视频帧流会显著拉高分钟消耗",
   "https://help.aliyun.com/zh/model-studio/realtime"),
  new RtvServiceSpec(
   "zhipu-glm4-voice-step",
   "智谱 GLM-4-Voice / Step-Audio 实时语音",
   "智谱 / 阶跃星辰",
   RtvCatS2s,
   false, false, true, 360, true, 60,
   "开放平台注册赠免费体验额度（折合实时语音约 60 分钟）",
   0.24m, true, "",
   "pip install zhipuai && python -c \"print('wss://open.bigmodel.cn/api/paas/v4/realtime')\"",
   "GLM-4-Voice 与 Step-Audio 均提供开源权重与国内 API；商业并发需购专属资源包",
   "https://open.bigmodel.cn/pricing"),

  // 2. voice_agent_stack (6)
  new RtvServiceSpec(
   "livekit-agents-stack",
   "LiveKit Agents + Deepgram + Cartesia",
   "LiveKit",
   RtvCatAgentStack,
   true, false, true, 420, true, 1000,
   "LiveKit Cloud 免费档含 1,000 Agent 分钟/月；框架开源可自建 $0",
   0.035m, false, "livekit",
   "pip install \"livekit-agents[deepgram,cartesia,openai,silero]~=1.0\" && python agent.py dev",
   "编排框架开源免平台抽成，主要开销为 STT+TTS+LLM 组合计费；WebRTC 穿透极稳",
   "https://github.com/livekit/agents"),
  new RtvServiceSpec(
   "pipecat-oss-stack",
   "Pipecat OSS + Faster-Whisper + Mini LLM",
   "Pipecat (Daily)",
   RtvCatAgentStack,
   true, true, true, 480, true, 0,
   "BSD-2 开源编排管道 $0，搭配本地 GPU 推理免上游分钟抽成",
   0m, false, "pipecat",
   "pip install \"pipecat-ai[silero,webrtc]\" && python bot.py",
   "纯自建全栈需 24GB GPU 承载 Whisper+TTS+轻量模型；可按需混接云端 LLM 控延迟",
   "https://github.com/pipecat-ai/pipecat"),
  new RtvServiceSpec(
   "vapi-voice-agent",
   "Vapi.ai Voice Agent",
   "Vapi",
   RtvCatAgentStack,
   false, false, false, 500, true, 100,
   "注册赠 $10 体验金（折合标准语音客服约 80–100 分钟）",
   0.12m, false, "",
   "npm install @vapi-ai/web && curl -s https://api.vapi.ai/call -H \"Authorization: Bearer <YOUR_API_KEY>\"",
   "平台费 $0.05/分起，另叠加 STT/LLM/TTS/SIP 线路费，实际账单常达 $0.11–$0.18/分",
   "https://vapi.ai/pricing"),
  new RtvServiceSpec(
   "retell-ai-voice-agent",
   "Retell AI Voice Agent",
   "Retell AI",
   RtvCatAgentStack,
   false, false, false, 480, true, 100,
   "注册赠 $10 免费额度（约 100 分钟 AI 电话测试）",
   0.10m, false, "",
   "npm install retell-sdk && curl -s https://api.retellai.com/v2/create-web-call -H \"Authorization: Bearer <YOUR_API_KEY>\"",
   "基础引擎 $0.07/分 + 选配 LLM 费；默认并发限 20 路，高并发需按路购买槽位",
   "https://www.retellai.com/pricing"),
  new RtvServiceSpec(
   "elevenlabs-conv-ai",
   "ElevenLabs Conversational AI",
   "ElevenLabs",
   RtvCatAgentStack,
   false, false, false, 450, true, 15,
   "Free 档每月约 15 分钟体验；Starter $5/月含约 50 分钟",
   0.09m, false, "",
   "npm install @elevenlabs/client && curl -s https://api.elevenlabs.io/v1/convai/agents -H \"xi-api-key: <YOUR_API_KEY>\"",
   "英文及多语种拟真度顶尖，超额约 $0.08–$0.10/分；自带 LLM 需另计或透传自定义端",
   "https://elevenlabs.io/pricing"),
  new RtvServiceSpec(
   "bland-ai-phone-agent",
   "Bland AI Enterprise Phone Agent",
   "Bland AI",
   RtvCatAgentStack,
   false, false, false, 520, false, 0,
   "无常驻免费月额，按外呼/接通通话分钟 $0.09/分直算",
   0.09m, false, "",
   "curl -s https://api.bland.ai/v1/calls -H \"Authorization: <YOUR_API_KEY>\" -H \"Content-Type: application/json\" -d '{\"phone_number\":\"+15550001111\",\"task\":\"demo\"}'",
   "主打大规模外呼电话并发；未接通短呼与自定义声音克隆、专属号码会额外计月租",
   "https://www.bland.ai/"),

  // 3. voice_clone_tts (5)
  new RtvServiceSpec(
   "fish-audio-openaudio-s1",
   "Fish Audio / OpenAudio S1",
   "Fish Audio",
   RtvCatVoiceClone,
   true, true, true, 150, true, 200,
   "云端赠免费体验字数（约 200 分钟）且开源权重支持本地 GPU 自建",
   0.015m, false, "fish_speech",
   "pip install fish-audio-sdk && docker run -d --gpus all -p 8080:8080 fishaudio/fish-speech:latest",
   "云 API 约 $15/百万字（折合 ~$0.015/分）中英克隆极强；商用自建需核对权重许可",
   "https://github.com/fishaudio/fish-speech"),
  new RtvServiceSpec(
   "cartesia-sonic-2",
   "Cartesia Sonic-2",
   "Cartesia",
   RtvCatVoiceClone,
   false, false, false, 90, true, 20,
   "Free 档每月 20,000 字符（约 20 分钟超低延迟 TTS 合成）",
   0.038m, false, "",
   "pip install cartesia && curl -s https://api.cartesia.ai/tts/bytes -H \"X-API-Key: <YOUR_API_KEY>\" -H \"Cartesia-Version: 2024-06-10\"",
   "首包延迟可压至 90ms 级，实时 Agent 首选；多语种精细停顿需用 SSML/语速参数微调",
   "https://cartesia.ai/pricing"),
  new RtvServiceSpec(
   "deepgram-aura2-nova3",
   "Deepgram Aura-2 + Nova-3",
   "Deepgram",
   RtvCatVoiceClone,
   false, false, false, 180, true, 5000,
   "新账号赠 $200 免费额度（折合 Nova-3+Aura-2 组合超 5,000 分钟）",
   0.025m, false, "",
   "pip install deepgram-sdk && curl -s \"https://api.deepgram.com/v1/listen?model=nova-3\" -H \"Authorization: Token <YOUR_API_KEY>\"",
   "Nova-3 流式转写约 $0.0043/分、Aura-2 合成约 $0.021/分；中文方言识别弱于国产引擎",
   "https://deepgram.com/pricing"),
  new RtvServiceSpec(
   "f5-tts-oss",
   "F5-TTS (零样本开源声音克隆 $0)",
   "SWivid (开源)",
   RtvCatVoiceClone,
   true, true, true, 220, true, 0,
   "MIT 协议开源零样本中英声音克隆 $0，24GB GPU 可并发推理",
   0m, false, "f5_tts",
   "pip install f5-tts && f5-tts_infer-cli --model F5TTS_v1_Base --ref_audio ref.wav --gen_text \"Hello\"",
   "仅需 5–10 秒参考干声即可克隆中英音色；高并发流式场景需配 TensorRT-LLM/vLLM 加速",
   "https://github.com/SWivid/F5-TTS"),
  new RtvServiceSpec(
   "faster-whisper-oss",
   "Faster-Whisper Large-v3-Turbo (开源极速转写 $0)",
   "SYSTRAN (开源)",
   RtvCatVoiceClone,
   true, true, true, 120, true, 0,
   "MIT 开源 CTranslate2 引擎 $0，较原版 Whisper 提速 4 倍省显存",
   0m, false, "faster_whisper",
   "pip install faster-whisper && python -c \"from faster_whisper import WhisperModel; m=WhisperModel('large-v3-turbo',compute_type='float16')\"",
   "INT8/FP16 显存仅需 3–6GB，单张 24GB 卡可稳跑多路并发；配 Silero VAD 防静音幻觉",
   "https://github.com/SYSTRAN/faster-whisper"),

  // 4. talking_avatar (5)
  new RtvServiceSpec(
   "heygen-streaming-avatar",
   "HeyGen Interactive Streaming Avatar",
   "HeyGen",
   RtvCatTalkingAvatar,
   false, false, false, 650, true, 10,
   "Free API 含约 10 分钟实时流式数字人测试额度（带水印）",
   0.50m, false, "",
   "npm install @heygen/streaming-avatar && curl -s https://api.heygen.com/v1/streaming.new -H \"X-Api-Key: <YOUR_API_KEY>\"",
   "按实时流式 Credit 计费约 $0.40–$0.50/分；默认 3 路并发，高并发须升级企业席位",
   "https://www.heygen.com/api-pricing"),
  new RtvServiceSpec(
   "tavus-cvi",
   "Tavus CVI (Conversational Video Interface)",
   "Tavus",
   RtvCatTalkingAvatar,
   false, false, false, 580, true, 25,
   "开发者注册赠 25 分钟实时视频对话体验（内置 WebRTC 房间）",
   0.37m, false, "",
   "curl -s https://tavusapi.com/v2/conversations -H \"x-api-key: <YOUR_API_KEY>\" -H \"Content-Type: application/json\" -d '{\"replica_id\":\"<ID>\"}'",
   "端到端视频口型同步与微表情自然度领先；自定义真身复刻（Replica）需高阶套餐",
   "https://www.tavus.io/pricing"),
  new RtvServiceSpec(
   "did-agents-streaming",
   "D-ID Agents & Streaming",
   "D-ID",
   RtvCatTalkingAvatar,
   false, false, false, 700, true, 5,
   "Trial 免费试用约 5 分钟实时交互数字人流（带水印）",
   0.45m, false, "",
   "npm install @d-id/client-sdk && curl -s https://api.d-id.com/talks/streams -H \"Authorization: Basic <YOUR_API_KEY>\"",
   "按 15 秒 Credit 向上取整计费，短对话损耗偏高；适合客服悬浮窗与单图驱动场景",
   "https://www.d-id.com/pricing/api/"),
  new RtvServiceSpec(
   "liveportrait-musetalk-oss",
   "LivePortrait + MuseTalk (开源实时数字人 $0)",
   "Kling / TMElyralab",
   RtvCatTalkingAvatar,
   true, true, true, 380, true, 0,
   "开源实时口型/表情驱动 $0，单张 24GB GPU 可跑 25–30fps 实时流",
   0m, false, "",
   "git clone https://github.com/TMElyralab/MuseTalk.git && pip install -r requirements.txt",
   "需自建 WebRTC 推流与音画同步队列；单张 24GB 卡约支撑 1–2 路实时并发渲染",
   "https://github.com/TMElyralab/MuseTalk"),
  new RtvServiceSpec(
   "tencent-silicon-avatar",
   "腾讯云/硅基智能数智人实时交互",
   "腾讯云 / 硅基智能",
   RtvCatTalkingAvatar,
   false, false, true, 600, true, 30,
   "新客含约 30 分钟实时数智人交互试用（国内直连合规备案）",
   2.80m, true, "",
   "pip install tencentcloud-sdk-python-ivh && python -c \"print('Tencent Cloud IVH / Silicon Digital Human RTC')\"",
   "国内免梯直连且中文口型贴合度高；商业路数常按并发路数包月或大额时长包采购",
   "https://cloud.tencent.com/product/ivh")
 };

 static string RtvCleanText(string value, int maxLen) {
  if (string.IsNullOrWhiteSpace(value)) return "";
  string cleaned;
  try {
   cleaned = rtvControlCharRegex.Replace(value, " ").Trim();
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

 static decimal RtvRoundClean(decimal value, int decimals) {
  decimal rounded = Math.Round(value, decimals, MidpointRounding.AwayFromZero);
  if (rounded == 0m) return 0m;
  string fmt = decimals <= 2 ? "0.##" : (decimals == 3 ? "0.###" : "0.####");
  decimal clean;
  if (decimal.TryParse(rounded.ToString(fmt, CultureInfo.InvariantCulture), NumberStyles.Number, CultureInfo.InvariantCulture, out clean)) {
   return clean;
  }
  return rounded;
 }

 static bool RtvTryParseDecimal(object raw, out decimal value) {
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

 static int RtvParseInt(object raw, int fallback) {
  if (raw == null) return fallback;
  if (raw is int) return (int)raw;
  if (raw is long) {
   long lv = (long)raw;
   if (lv >= int.MinValue && lv <= int.MaxValue) return (int)lv;
   return fallback;
  }
  decimal dv;
  if (RtvTryParseDecimal(raw, out dv)) {
   decimal r = Math.Round(dv, 0, MidpointRounding.AwayFromZero);
   if (r >= int.MinValue && r <= int.MaxValue) return (int)r;
  }
  return fallback;
 }

 static string RtvGetDictString(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return "";
  return Convert.ToString(obj, CultureInfo.InvariantCulture) ?? "";
 }

 static string RtvSanitizeHttpsUrl(string rawUrl) {
  if (string.IsNullOrWhiteSpace(rawUrl)) return "";
  Uri parsed;
  if (Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out parsed) && IsSafeHttpsUri(parsed)) {
   return parsed.AbsoluteUri;
  }
  return "";
 }

 static string RtvNormalizeIsoTimestamp(string raw) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  DateTimeOffset dt;
  if (DateTimeOffset.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt)) {
   return dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  }
  return RtvCleanText(raw, 24);
 }

 static bool RtvTryReadUsdCnyFromFxFile(string path, out decimal rate) {
  rate = 0m;
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
  try {
   string raw = ReadTextReadOnlyShared(path);
   if (!IsLikelyValidJson(raw)) return false;
   var root = Codec().DeserializeObject(raw) as Dictionary<string, object>;
   if (root == null) return false;

   object topObj;
   decimal parsed;
   if (root.TryGetValue("usd_cny", out topObj) && RtvTryParseDecimal(topObj, out parsed)) {
    if (parsed >= RealtimeVoiceMinUsdCny && parsed <= RealtimeVoiceMaxUsdCny) {
     rate = RtvRoundClean(parsed, 4);
     return true;
    }
   }

   object curObj;
   if (root.TryGetValue("currencies", out curObj)) {
    var list = curObj as IList;
    if (list != null) {
     for (int i = 0; i < list.Count; i++) {
      var row = list[i] as Dictionary<string, object>;
      if (row == null) continue;
      if (!string.Equals(RtvGetDictString(row, "code").Trim(), "USD", StringComparison.OrdinalIgnoreCase)) continue;
      object cnyObj;
      if (row.TryGetValue("cny_per_unit", out cnyObj) && RtvTryParseDecimal(cnyObj, out parsed)) {
       if (parsed >= RealtimeVoiceMinUsdCny && parsed <= RealtimeVoiceMaxUsdCny) {
        rate = RtvRoundClean(parsed, 4);
        return true;
       }
      }
      object upcObj;
      decimal upc;
      if (row.TryGetValue("units_per_cny", out upcObj) && RtvTryParseDecimal(upcObj, out upc) && upc > 0.05m) {
       decimal inv = 1m / upc;
       if (inv >= RealtimeVoiceMinUsdCny && inv <= RealtimeVoiceMaxUsdCny) {
        rate = RtvRoundClean(inv, 4);
        return true;
       }
      }
     }
    }
   }
  } catch (Exception) { }
  return false;
 }

 static bool RtvTryReadUsdCnyFromHead(string path, out decimal rate) {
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
    var m = rtvUsdCnyHeadRegex.Match(head);
    decimal parsed;
    if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)) {
     if (parsed >= RealtimeVoiceMinUsdCny && parsed <= RealtimeVoiceMaxUsdCny) {
      rate = RtvRoundClean(parsed, 4);
      return true;
     }
    }
   } catch (RegexMatchTimeoutException) { }
  } catch (Exception) { }
  return false;
 }

 internal static decimal ReadRealtimeVoiceUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return RealtimeVoiceFallbackUsdCny;
  decimal rate;
  if (RtvTryReadUsdCnyFromFxFile(Path.Combine(cacheDir, "live-fx-payment.json"), out rate)) {
   return rate;
  }
  if (RtvTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-sms-prices.json"), out rate)) {
   return rate;
  }
  if (RtvTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-model-radar.json"), out rate)) {
   return rate;
  }
  return RealtimeVoiceFallbackUsdCny;
 }

 static RtvGpuMatch RtvParseCheapest24gGpu(string gpuRaw) {
  RtvGpuMatch best24 = null;
  RtvGpuMatch bestMid = null;
  if (string.IsNullOrWhiteSpace(gpuRaw) || !IsLikelyValidJson(gpuRaw)) return null;
  try {
   var root = Codec().DeserializeObject(gpuRaw) as Dictionary<string, object>;
   if (root == null) return null;

   object sumObj;
   if (root.TryGetValue("summary_by_gpu", out sumObj)) {
    var list = sumObj as IList;
    if (list != null) {
     for (int i = 0; i < list.Count; i++) {
      var row = list[i] as Dictionary<string, object>;
      if (row == null) continue;
      int vram = row.ContainsKey("vram_gb") ? RtvParseInt(row["vram_gb"], 0) : 0;
      if (vram < 16 || vram > 24) continue;
      decimal spot = 0m, od = 0m;
      object sObj, oObj;
      if (row.TryGetValue("best_spot_cny_hr", out sObj)) RtvTryParseDecimal(sObj, out spot);
      if (row.TryGetValue("best_ondemand_cny_hr", out oObj)) RtvTryParseDecimal(oObj, out od);
      decimal price = 0m;
      if (spot > 0m && od > 0m) price = spot < od ? spot : od;
      else if (spot > 0m) price = spot;
      else if (od > 0m) price = od;
      if (price <= 0m) continue;
      string gpu = RtvCleanText(RtvGetDictString(row, "gpu"), 32);
      string prov = RtvCleanText(RtvGetDictString(row, "best_provider"), 28);
      if (string.IsNullOrEmpty(gpu)) continue;
      var cand = new RtvGpuMatch { Gpu = gpu, VramGb = vram, CnyHr = RtvRoundClean(price, 2), Provider = prov };
      if (vram == 24) {
       if (best24 == null || cand.CnyHr < best24.CnyHr) best24 = cand;
      }
      if (bestMid == null || cand.CnyHr < bestMid.CnyHr || (cand.CnyHr == bestMid.CnyHr && cand.VramGb > bestMid.VramGb)) {
       bestMid = cand;
      }
     }
    }
   }

   object offersObj;
   if (root.TryGetValue("offers", out offersObj)) {
    var list = offersObj as IList;
    if (list != null) {
     for (int i = 0; i < list.Count; i++) {
      var row = list[i] as Dictionary<string, object>;
      if (row == null) continue;
      int vram = row.ContainsKey("vram_gb") ? RtvParseInt(row["vram_gb"], 0) : 0;
      if (vram < 16 || vram > 24) continue;
      object pObj;
      decimal price = 0m;
      if (!row.TryGetValue("cny_hr", out pObj) || !RtvTryParseDecimal(pObj, out price) || price <= 0m) continue;
      string gpu = RtvCleanText(RtvGetDictString(row, "gpu"), 32);
      string prov = RtvCleanText(RtvGetDictString(row, "provider"), 28);
      if (string.IsNullOrEmpty(gpu)) continue;
      var cand = new RtvGpuMatch { Gpu = gpu, VramGb = vram, CnyHr = RtvRoundClean(price, 2), Provider = prov };
      if (vram == 24) {
       if (best24 == null || cand.CnyHr < best24.CnyHr) best24 = cand;
      }
      if (bestMid == null || cand.CnyHr < bestMid.CnyHr || (cand.CnyHr == bestMid.CnyHr && cand.VramGb > bestMid.VramGb)) {
       bestMid = cand;
      }
     }
    }
   }
  } catch (Exception) { }
  return best24 ?? bestMid;
 }

 static RtvMediaAudioRefs RtvParseMediaAudioRefs(string mediaRaw) {
  var refs = new RtvMediaAudioRefs { SummaryNote = "" };
  if (string.IsNullOrWhiteSpace(mediaRaw) || !IsLikelyValidJson(mediaRaw)) return refs;
  try {
   var root = Codec().DeserializeObject(mediaRaw) as Dictionary<string, object>;
   if (root == null) return refs;
   object itemsObj;
   if (!root.TryGetValue("items", out itemsObj)) return refs;
   var list = itemsObj as IList;
   if (list == null) return refs;

   for (int i = 0; i < list.Count; i++) {
    var row = list[i] as Dictionary<string, object>;
    if (row == null) continue;
    string id = RtvGetDictString(row, "id");
    object uObj;
    decimal uVal = 0m;
    if (row.TryGetValue("unit_usd", out uObj)) RtvTryParseDecimal(uObj, out uVal);
    if (string.Equals(id, "aud-deepgram-nova-3", StringComparison.OrdinalIgnoreCase) && uVal > 0m && uVal < 10m) {
     refs.DeepgramNova3UsdHr = RtvRoundClean(uVal, 4);
    } else if (string.Equals(id, "aud-fish-audio-s1", StringComparison.OrdinalIgnoreCase) && uVal > 0m && uVal < 500m) {
     refs.FishAudioS1UsdMChar = RtvRoundClean(uVal, 2);
    }
   }

   var parts = new List<string>(2);
   if (refs.DeepgramNova3UsdHr > 0m) {
    parts.Add("Deepgram Nova-3 $" + refs.DeepgramNova3UsdHr.ToString("0.####", CultureInfo.InvariantCulture) + "/h");
   }
   if (refs.FishAudioS1UsdMChar > 0m) {
    parts.Add("Fish S1 $" + refs.FishAudioS1UsdMChar.ToString("0.##", CultureInfo.InvariantCulture) + "/1M字");
   }
   refs.SummaryNote = string.Join(" · ", parts.ToArray());
  } catch (Exception) { }
  return refs;
 }

 static bool RtvIsRollingTag(string tag) {
  if (string.IsNullOrWhiteSpace(tag)) return true;
  try {
   return rtvRollingTagRegex.IsMatch(tag.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static string RtvNormalizeReleaseTag(string rawTag) {
  string cleaned = RtvCleanText(rawTag, 48);
  if (string.IsNullOrEmpty(cleaned)) return "";

  try {
   var mm = rtvMonorepoTagRegex.Match(cleaned);
   if (mm.Success) {
    string pkg = mm.Groups[1].Value;
    string ver = mm.Groups[2].Value;
    int relIdx = ver.IndexOf("-released", StringComparison.OrdinalIgnoreCase);
    if (relIdx > 0) ver = ver.Substring(0, relIdx);
    string combined = pkg + "@" + ver;
    return RtvCleanText(combined, 36);
   }
  } catch (RegexMatchTimeoutException) { }

  try {
   var m = rtvSemverExtractRegex.Match(cleaned);
   if (m.Success) {
    string ver = m.Groups[1].Value;
    int relIdx = ver.IndexOf("-released", StringComparison.OrdinalIgnoreCase);
    if (relIdx > 0) ver = ver.Substring(0, relIdx);
    return "v" + ver;
   }
  } catch (RegexMatchTimeoutException) { }

  return RtvCleanText(cleaned, 36);
 }

 static string RtvExtractRawTag(string releaseUrl, string entryId, string entryTitle) {
  if (!string.IsNullOrEmpty(releaseUrl)) {
   try {
    var m = rtvReleaseTagUrlRegex.Match(releaseUrl);
    if (m.Success) {
     string rawTag = m.Groups[1].Value;
     try { rawTag = Uri.UnescapeDataString(rawTag); } catch (Exception) { }
     rawTag = RtvCleanText(rawTag.Trim('/'), 48);
     if (!string.IsNullOrEmpty(rawTag)) return rawTag;
    }
   } catch (RegexMatchTimeoutException) { }
  }
  if (!string.IsNullOrEmpty(entryId)) {
   try {
    var m = rtvAtomIdTagRegex.Match(entryId);
    if (m.Success) {
     string rawTag = RtvCleanText(m.Groups[1].Value, 48);
     if (!string.IsNullOrEmpty(rawTag)) return rawTag;
    }
   } catch (RegexMatchTimeoutException) { }
  }
  return RtvCleanText(entryTitle, 48);
 }

 internal static RtvReleaseInfo ParseRealtimeVoiceReleaseAtom(string xmlRaw, string fallbackRepo) {
  return ParseRealtimeVoiceReleaseAtom(xmlRaw, fallbackRepo, null);
 }

 internal static RtvReleaseInfo ParseRealtimeVoiceReleaseAtom(string xmlRaw, string fallbackRepo, string preferredTagPrefix) {
  var result = new RtvReleaseInfo { Ok = false, Version = "", ReleasedAt = "", ReleaseUrl = "" };
  if (string.IsNullOrWhiteSpace(xmlRaw)) return result;

  try {
   var settings = new XmlReaderSettings {
    DtdProcessing = DtdProcessing.Prohibit,
    XmlResolver = null,
    MaxCharactersInDocument = 8000000,
    IgnoreComments = true,
    IgnoreWhitespace = true
   };

   RtvReleaseInfo firstCandidate = null;
   RtvReleaseInfo firstNonRolling = null;
   RtvReleaseInfo preferredMatch = null;
   bool hasPrefix = !string.IsNullOrWhiteSpace(preferredTagPrefix);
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

      string safeLink = RtvSanitizeHttpsUrl(linkHref);
      if (string.IsNullOrEmpty(safeLink) && !string.IsNullOrEmpty(fallbackRepo)) {
       safeLink = RtvSanitizeHttpsUrl("https://github.com/" + fallbackRepo + "/releases");
      }
      string rawTag = RtvExtractRawTag(safeLink, entryId, title);
      string version = RtvNormalizeReleaseTag(rawTag);
      string normDate = RtvNormalizeIsoTimestamp(updated);

      if (!string.IsNullOrEmpty(version)) {
       var cand = new RtvReleaseInfo {
        Ok = true,
        Version = version,
        ReleasedAt = normDate,
        ReleaseUrl = safeLink
       };
       if (firstCandidate == null) firstCandidate = cand;
       bool isRolling = RtvIsRollingTag(rawTag) || RtvIsRollingTag(version);
       if (!isRolling) {
        if (firstNonRolling == null) firstNonRolling = cand;
        if (hasPrefix) {
         if (rawTag.StartsWith(preferredTagPrefix, StringComparison.OrdinalIgnoreCase)
          || version.StartsWith(preferredTagPrefix, StringComparison.OrdinalIgnoreCase)
          || (!string.IsNullOrEmpty(title) && title.IndexOf(preferredTagPrefix, StringComparison.OrdinalIgnoreCase) >= 0)) {
          preferredMatch = cand;
          break;
         }
        } else {
         preferredMatch = cand;
         break;
        }
       }
      }
      if (entriesSeen >= 18) break;
     }
    }
   }

   if (preferredMatch != null) return preferredMatch;
   if (firstNonRolling != null) return firstNonRolling;
   if (firstCandidate != null) return firstCandidate;
  } catch (Exception) { }

  return result;
 }

 static Dictionary<string, RtvPriorItem> ParseExistingRealtimeVoiceCache(string existingRaw) {
  var map = new Dictionary<string, RtvPriorItem>(32, StringComparer.OrdinalIgnoreCase);
  if (string.IsNullOrWhiteSpace(existingRaw) || !IsLikelyValidJson(existingRaw)) return map;
  try {
   var root = Codec().DeserializeObject(existingRaw) as Dictionary<string, object>;
   if (root == null) return map;
   object itemsObj;
   if (!root.TryGetValue("items", out itemsObj)) return map;
   var list = itemsObj as IList;
   if (list == null) return map;

   for (int i = 0; i < list.Count; i++) {
    var row = list[i] as Dictionary<string, object>;
    if (row == null) continue;
    string id = RtvCleanText(RtvGetDictString(row, "id"), 48);
    if (string.IsNullOrEmpty(id)) continue;
    map[id] = new RtvPriorItem {
     LatestVersion = RtvCleanText(RtvGetDictString(row, "latest_version"), 40),
     ReleasedAt = RtvNormalizeIsoTimestamp(RtvGetDictString(row, "released_at"))
    };
   }
  } catch (Exception) {
   map.Clear();
  }
  return map;
 }

 internal static string BuildRealtimeVoiceRadarJson(
  Dictionary<string, RtvReleaseInfo> liveAtoms,
  string gpuPricesRaw,
  string mediaPricesRaw,
  string existingCacheRaw,
  decimal usdCny) {
  var priorMap = ParseExistingRealtimeVoiceCache(existingCacheRaw);
  decimal safeFx = (usdCny >= RealtimeVoiceMinUsdCny && usdCny <= RealtimeVoiceMaxUsdCny)
   ? RtvRoundClean(usdCny, 4)
   : RealtimeVoiceFallbackUsdCny;

  RtvReleaseInfo livekitRel = null;
  RtvReleaseInfo pipecatRel = null;
  RtvReleaseInfo fishSpeechRel = null;
  RtvReleaseInfo f5TtsRel = null;
  RtvReleaseInfo fasterWhisperRel = null;
  if (liveAtoms != null) {
   liveAtoms.TryGetValue("livekit", out livekitRel);
   liveAtoms.TryGetValue("pipecat", out pipecatRel);
   liveAtoms.TryGetValue("fish_speech", out fishSpeechRel);
   liveAtoms.TryGetValue("f5_tts", out f5TtsRel);
   liveAtoms.TryGetValue("faster_whisper", out fasterWhisperRel);
  }

  bool okLiveKit = livekitRel != null && livekitRel.Ok;
  bool okPipecat = pipecatRel != null && pipecatRel.Ok;
  bool okFish = fishSpeechRel != null && fishSpeechRel.Ok;
  bool okF5 = f5TtsRel != null && f5TtsRel.Ok;
  bool okWhisper = fasterWhisperRel != null && fasterWhisperRel.Ok;

  int liveSourcesOk = (okLiveKit ? 1 : 0) + (okPipecat ? 1 : 0) + (okFish ? 1 : 0) + (okF5 ? 1 : 0) + (okWhisper ? 1 : 0);

  // All 5 Atom feeds failed while a valid prior cache exists: return null so caller preserves prior cache untouched.
  if (liveSourcesOk == 0 && priorMap.Count > 0) {
   return null;
  }

  RtvGpuMatch gpu24g = RtvParseCheapest24gGpu(gpuPricesRaw);
  decimal gpu24gHr = gpu24g != null ? gpu24g.CnyHr : RealtimeVoiceFallbackGpu24gCnyHr;
  string gpu24gLabel = gpu24g != null
   ? (gpu24g.Gpu + (string.IsNullOrEmpty(gpu24g.Provider) ? "" : (" · " + gpu24g.Provider)))
   : "24GB GPU 按需基准";

  RtvMediaAudioRefs mediaRefs = RtvParseMediaAudioRefs(mediaPricesRaw);

  string nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  var items = new List<RealtimeVoiceRadarItem>(rtvServiceCatalog.Length);

  int catS2s = 0, catStack = 0, catClone = 0, catAvatar = 0;
  int liveVerifiedItems = 0, freeTierCount = 0, selfHostCount = 0, cnFriendlyCount = 0;

  for (int i = 0; i < rtvServiceCatalog.Length; i++) {
   var spec = rtvServiceCatalog[i];
   string safeUrl = RtvSanitizeHttpsUrl(spec.Url);
   if (string.IsNullOrEmpty(safeUrl)) continue;

   RtvPriorItem prior = null;
   priorMap.TryGetValue(spec.Id, out prior);

   decimal usdPerMin = 0m;
   decimal cnyPerMin = 0m;
   if (spec.BasePricePerMin > 0m) {
    if (spec.IsCnyBase) {
     cnyPerMin = RtvRoundClean(spec.BasePricePerMin, 4);
     usdPerMin = RtvRoundClean(spec.BasePricePerMin / safeFx, 4);
    } else {
     usdPerMin = RtvRoundClean(spec.BasePricePerMin, 4);
     cnyPerMin = RtvRoundClean(spec.BasePricePerMin * safeFx, 4);
    }
   }

   // Cross-check live-media-prices.json audio context for Deepgram Nova-3 + Aura-2 and Fish Audio S1
   if (string.Equals(spec.Id, "deepgram-aura2-nova3", StringComparison.Ordinal) && mediaRefs.DeepgramNova3UsdHr > 0m) {
    decimal novaPerMin = mediaRefs.DeepgramNova3UsdHr / 60m;
    usdPerMin = RtvRoundClean(novaPerMin + 0.021m, 4);
    cnyPerMin = RtvRoundClean(usdPerMin * safeFx, 4);
   } else if (string.Equals(spec.Id, "fish-audio-openaudio-s1", StringComparison.Ordinal) && mediaRefs.FishAudioS1UsdMChar > 0m) {
    // Approx. 1,000 spoken characters/min => $15/1M chars ~= $0.015/min
    usdPerMin = RtvRoundClean(mediaRefs.FishAudioS1UsdMChar / 1000m, 4);
    cnyPerMin = RtvRoundClean(usdPerMin * safeFx, 4);
   }

   string latestVersion = "";
   string releasedAt = "";
   bool liveVerified = false;
   if (!string.IsNullOrEmpty(spec.AtomKey)) {
    RtvReleaseInfo rel = null;
    if (liveAtoms != null) liveAtoms.TryGetValue(spec.AtomKey, out rel);
    if (rel != null && rel.Ok) {
     latestVersion = RtvCleanText(rel.Version, 36);
     releasedAt = RtvNormalizeIsoTimestamp(rel.ReleasedAt);
     liveVerified = true;
    } else if (prior != null) {
     latestVersion = RtvCleanText(prior.LatestVersion, 36);
     releasedAt = RtvNormalizeIsoTimestamp(prior.ReleasedAt);
    }
   }

   decimal selfHostGpuCnyHr = spec.NeedsGpuSelfHost ? gpu24gHr : 0m;

   if (string.Equals(spec.Category, RtvCatS2s, StringComparison.Ordinal)) catS2s++;
   else if (string.Equals(spec.Category, RtvCatAgentStack, StringComparison.Ordinal)) catStack++;
   else if (string.Equals(spec.Category, RtvCatVoiceClone, StringComparison.Ordinal)) catClone++;
   else if (string.Equals(spec.Category, RtvCatTalkingAvatar, StringComparison.Ordinal)) catAvatar++;

   if (liveVerified) liveVerifiedItems++;
   if (spec.HasFreeTier) freeTierCount++;
   if (spec.IsSelfHost) selfHostCount++;
   if (spec.CnFriendly) cnFriendlyCount++;

   items.Add(new RealtimeVoiceRadarItem {
    id = spec.Id,
    name = spec.Name,
    vendor = spec.Vendor,
    category = spec.Category,
    is_selfhost = spec.IsSelfHost,
    cn_friendly = spec.CnFriendly,
    latency_ms = spec.LatencyMs,
    has_free_tier = spec.HasFreeTier,
    free_mins_monthly = spec.FreeMinsMonthly,
    free_note = RtvCleanText(spec.FreeNote, 64),
    usd_per_min = usdPerMin,
    cny_per_min = cnyPerMin,
    selfhost_gpu_cny_hr = selfHostGpuCnyHr,
    latest_version = latestVersion,
    released_at = releasedAt,
    live_verified = liveVerified,
    quick_cmd = RtvCleanText(spec.QuickCmd, 180),
    pitfall_note = RtvCleanText(spec.PitfallNote, 84),
    url = safeUrl
   });
  }

  var payload = new RealtimeVoiceRadarPayload {
   updated_at = nowIso,
   usd_cny = safeFx,
   sources = new RealtimeVoiceSources {
    livekit_agents_atom = new RealtimeVoiceSourceStatus { ok = okLiveKit, detail = okLiveKit ? livekitRel.Version : "" },
    pipecat_atom = new RealtimeVoiceSourceStatus { ok = okPipecat, detail = okPipecat ? pipecatRel.Version : "" },
    fish_speech_atom = new RealtimeVoiceSourceStatus { ok = okFish, detail = okFish ? fishSpeechRel.Version : "" },
    f5_tts_atom = new RealtimeVoiceSourceStatus { ok = okF5, detail = okF5 ? f5TtsRel.Version : "" },
    faster_whisper_atom = new RealtimeVoiceSourceStatus { ok = okWhisper, detail = okWhisper ? fasterWhisperRel.Version : "" }
   },
   selfhost_refs = new RealtimeVoiceSelfHostRefs {
    gpu_24g_cny_hr = gpu24gHr,
    gpu_24g_label = RtvCleanText(gpu24gLabel, 48),
    media_audio_note = RtvCleanText(mediaRefs.SummaryNote, 64)
   },
   summary = new RealtimeVoiceRadarSummary {
    total = items.Count,
    live_sources_ok = liveSourcesOk,
    live_sources_total = 5,
    live_verified_items = liveVerifiedItems,
    free_tier_count = freeTierCount,
    selfhost_count = selfHostCount,
    cn_friendly_count = cnFriendlyCount,
    categories = new RealtimeVoiceCategoriesSummary {
     s2s_realtime = catS2s,
     voice_agent_stack = catStack,
     voice_clone_tts = catClone,
     talking_avatar = catAvatar
    }
   },
   items = items
  };

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  // Progressive trimmer to guarantee UTF-8 payload <= 26,624 bytes
  if (utf8NoBom.GetByteCount(serialized) > RealtimeVoiceMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = RtvCleanText(payload.items[i].pitfall_note, 48);
    payload.items[i].free_note = RtvCleanText(payload.items[i].free_note, 36);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > RealtimeVoiceMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = RtvCleanText(payload.items[i].pitfall_note, 28);
    payload.items[i].free_note = RtvCleanText(payload.items[i].free_note, 24);
    payload.items[i].quick_cmd = RtvCleanText(payload.items[i].quick_cmd, 96);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > RealtimeVoiceMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].pitfall_note = "";
    payload.items[i].free_note = RtvCleanText(payload.items[i].free_note, 18);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > RealtimeVoiceMaxPayloadBytes) {
   return null;
  }

  return serialized;
 }

 static async Task<string> ReadRealtimeVoiceBoundedStringAsync(HttpResponseMessage resp, int maxBytes, CancellationToken ct) {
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

 static async Task<string> FetchRealtimeVoiceEndpointAsync(HttpClient primary, HttpClient fallback, string url, string accept) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(RealtimeVoiceSourceTimeoutSeconds))) {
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
        attemptCts.CancelAfter(TimeSpan.FromSeconds(RealtimeVoicePrimaryAttemptSeconds));
       }
       using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, accept, attemptCts.Token)) {
        if (!resp.IsSuccessStatusCode) {
         if (hasFallback) continue;
         return null;
        }
        return await ReadRealtimeVoiceBoundedStringAsync(resp, RealtimeVoiceMaxResponseBytes, attemptCts.Token);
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

 static string ReadRealtimeVoiceOptionalFile(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   string content = ReadTextReadOnlyShared(path);
   return IsLikelyValidJson(content) ? content : null;
  } catch (Exception) {
   return null;
  }
 }

 internal static async Task<string> BuildRealtimeVoiceRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  string gpuRaw = null;
  string mediaRaw = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = ReadRealtimeVoiceOptionalFile(Path.Combine(cacheDir, "live-realtime-voice.json"));
   gpuRaw = ReadRealtimeVoiceOptionalFile(Path.Combine(cacheDir, "live-gpu-prices.json"));
   mediaRaw = ReadRealtimeVoiceOptionalFile(Path.Combine(cacheDir, "live-media-prices.json"));
  }
  decimal usdCny = ReadRealtimeVoiceUsdCny(cacheDir);

  var liveAtoms = new Dictionary<string, RtvReleaseInfo>(5, StringComparer.OrdinalIgnoreCase);
  var atomLock = new object();

  var atomEndpoints = new Tuple<string, string, string, string>[] {
   Tuple.Create("livekit", RtvLiveKitAtomUrl, "livekit/agents", "livekit-agents@"),
   Tuple.Create("pipecat", RtvPipecatAtomUrl, "pipecat-ai/pipecat", ""),
   Tuple.Create("fish_speech", RtvFishSpeechAtomUrl, "fishaudio/fish-speech", ""),
   Tuple.Create("f5_tts", RtvF5TtsAtomUrl, "SWivid/F5-TTS", ""),
   Tuple.Create("faster_whisper", RtvFasterWhisperAtomUrl, "SYSTRAN/faster-whisper", "")
  };

  using (var gate = new SemaphoreSlim(RealtimeVoiceConcurrency, RealtimeVoiceConcurrency)) {
   var tasks = new List<Task>(atomEndpoints.Length);
   for (int i = 0; i < atomEndpoints.Length; i++) {
    var ep = atomEndpoints[i];
    tasks.Add(RunThrottledAsync(gate, async () => {
     string xmlRaw = await FetchRealtimeVoiceEndpointAsync(primary, fallback, ep.Item2, "application/atom+xml,application/xml,text/xml;q=0.9,*/*;q=0.8");
     if (string.IsNullOrWhiteSpace(xmlRaw)) return;
     var parsed = await Task.Run(() => ParseRealtimeVoiceReleaseAtom(xmlRaw, ep.Item3, ep.Item4));
     if (parsed != null && parsed.Ok) {
      lock (atomLock) {
       liveAtoms[ep.Item1] = parsed;
      }
     }
    }));
   }

   await Task.WhenAll(tasks);
  }

  return await Task.Run(() => BuildRealtimeVoiceRadarJson(liveAtoms, gpuRaw, mediaRaw, existingRaw, usdCny));
 }

 internal static void SaveRealtimeVoiceCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid realtime-voice radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > RealtimeVoiceMaxPayloadBytes) {
   throw new InvalidDataException("Realtime-voice radar cache exceeds 26624 byte limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  Directory.CreateDirectory(cacheDir);
  string livePath = Path.Combine(cacheDir, "live-realtime-voice.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncRealtimeVoiceRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-realtime-voice.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, RealtimeVoiceTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["realtime-voice.jsonState"] = "ok";
    data["realtime-voice.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm");
   }
   return;
  }

  try {
   string payload = await BuildRealtimeVoiceRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > RealtimeVoiceMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["realtime-voice.jsonState"] = "error"; }
    }
    return;
   }
   SaveLiveCache("realtime-voice.json", payload);
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["realtime-voice.jsonState"] = "error"; }
   }
  }
 }
}
