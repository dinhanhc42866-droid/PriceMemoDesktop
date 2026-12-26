using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

partial class PriceMemoLive {
 internal static readonly TimeSpan ExpandedTechNewsTtl = TimeSpan.FromMinutes(60);
 internal static readonly TimeSpan ExpandedAiReleasesTtl = TimeSpan.FromMinutes(90);
 internal static readonly TimeSpan ExpandedEcoCatalogTtl = TimeSpan.FromMinutes(180);
 const int ExpandedNewsConcurrency = 3;
 const int ExpandedReleasesConcurrency = 2;
 const int ExpandedReleasesDelayMs = 120;
 const int ExpandedGitHubDelayMs = 300;
 const int MaxAwesomeCcBytes = 35 * 1024;
 const int MaxExpandedNewsJsonBytes = 20 * 1024;
 const int MaxAiReleaseItems = 24;
 const int MaxAiReleaseSummaryChars = 260;
 const string AiReleasesSpecName = "aireleases.json";
 const string AiReleasesSourceLabel = "AI 工具链发布";

 internal static readonly string[] ExpandedTechSpecNames = {
  "infoq.json",
  "ruanyifeng.json",
  "techcrunch.json",
  "arstechnica.json",
  "arxivcl.json",
  "mitai.json",
  "hfblog.json",
  "aireleases.json",
  "mcpref.json",
  "awesomecc.json"
 };

 internal static readonly string[] expandedTechAndSkillsFiles = ExpandedTechSpecNames;

 internal static TimeSpan GetExpandedTechSpecTtl(string name) {
  if (string.Equals(name, "mcpref.json", StringComparison.OrdinalIgnoreCase)
   || string.Equals(name, "awesomecc.json", StringComparison.OrdinalIgnoreCase)) {
   return ExpandedEcoCatalogTtl;
  }
  if (string.Equals(name, AiReleasesSpecName, StringComparison.OrdinalIgnoreCase)) {
   return ExpandedAiReleasesTtl;
  }
  return ExpandedTechNewsTtl;
 }

 public class McpRefServerItem {
  public string name { get; set; }
  public string path { get; set; }
  public string type { get; set; }
  public string html_url { get; set; }
 }

 public class AwesomeClaudeCodeItem {
  public string name { get; set; }
  public string url { get; set; }
  public string desc { get; set; }
  public string category { get; set; }
 }

 public class ExpandedSourcedNewsItem {
  public string title { get; set; }
  public string summary { get; set; }
  public string url { get; set; }
  public string date { get; set; }
  public string source { get; set; }
 }

 internal sealed class ExpandedTechNewsSpec {
  public string Name;
  public string Url;
  public bool ProxyFirst;
  public int MaxItems;
  public int RawParseLimit;
  public Regex AiKeywordFilter;
  public bool MatchSummary;
  public string AllowedHttpUpgradeHost;
  public string SourceLabel;
  public int MaxBytes;
 }

 internal sealed class AiReleaseFeedSpec {
  public string ToolName;
  public string Url;
  public bool ProxyFirst;
  public int MaxPerFeed;
 }

 sealed class AiReleaseSortEntry {
  public ExpandedSourcedNewsItem Item;
  public string UrlKey;
  public DateTimeOffset DateUtc;
  public bool HasValidDate;
  public int Order;
 }

 internal sealed class ExpandedEcoCatalogSpec {
  public string Name;
  public string Url;
  public string Accept;
  public bool ProxyFirst;
  public bool IsMcpRefDir;
  public bool IsAwesomeClaudeCode;
 }

 static readonly TimeSpan TechRegexTimeout = TimeSpan.FromMilliseconds(500);

 static readonly Regex infoqAiKeywordRegex = new Regex(
  @"(?i)(大模型|人工智能|生成式\s*AI|智能体|智能组织|具身智能|人形机器人|机器人|算力|智算|超算|两万卡|十万卡|AI\s*芯片|算力芯片|芯片|GPU|NPU|TPU|多模态|推理模型|深度学习|机器学习|神经网络|开源模型|基础模型|基座模型|世界模型|微调|量化推理|强化学习|计算机视觉|自然语言处理|语音模型|文生图|文生视频|视频\s*AI|AI\s*编程|AI\s*搜索|AI\s*应用|AI\s*开发|AI\s*落地|AI\s*眼镜|企业\s*AI|提示词|自动驾驶|英伟达|寒武纪|昇腾|摩尔线程|壁仞|沐曦|宇树|智元|千问|通义|文心一言|混元|豆包|智谱|月之暗面|阶跃星辰|百川智能|零一万物|面壁智能|深度求索|火山引擎|可灵|即梦|海螺\s*AI|(?<![A-Za-z0-9])(AI|AIGC|AGI|LLM|LLMs|GPT|GPT-?[3456o]|ChatGPT|OpenAI|Anthropic|Claude|Gemini|Gemma|DeepSeek|Qwen|Kimi|GLM|Grok|Llama|Mistral|Sora|Copilot|Codex|Cursor|MCP|Agent|Agents|Agentic|Skill|Skills|RAG|LoRA|RSI|Transformer|Diffusion|NVIDIA|CUDA|vLLM|Ollama|Hugging\s*Face)(?![A-Za-z0-9]))",
  RegexOptions.Compiled, TechRegexTimeout);

 static readonly Regex ruanyifengDevAiKeywordRegex = new Regex(
  @"(?i)(科技爱好者周刊|周刊|人工智能|大模型|智能体|机器人|算力|开发|工具|编程|代码|开源|软件|仓库|架构|算法|前端|后端|全栈|数据库|浏览器|操作系统|运维|安全|密码学|网络|芯片|硬件|效率|指南|教程|(?<![A-Za-z0-9])(AI|AIGC|AGI|LLM|LLMs|GPT|ChatGPT|OpenAI|Anthropic|Claude|Gemini|DeepSeek|Qwen|Kimi|GLM|Grok|Llama|MCP|Agent|GitHub|Awesome|Linux|Docker|Rust|Go|Python|TypeScript|JavaScript|Web|API|CLI|SDK|IDE|VS\s*Code|Cursor|Codex|Cloud|DevOps|HTTP|CSS|HTML|SQL|Git)(?![A-Za-z0-9]))",
  RegexOptions.Compiled, TechRegexTimeout);

 static readonly Regex arsAiKeywordRegex = new Regex(
  @"(?i)(?<![A-Za-z0-9])(AI|AIGC|AGI|LLM|LLMs|GPT|GPT-?[3456o]|ChatGPT|OpenAI|Anthropic|Claude|Gemini|Gemma|Grok|DeepSeek|Qwen|Llama|Mistral|Perplexity|Midjourney|Sora|Copilot|Codex|Cursor|MCP|Model\s+Context\s+Protocol|AI\s+agent|AI\s+agents|agentic|artificial\s+intelligence|machine\s+learning|deep\s+learning|neural\s+network|neural\s+networks|transformer|diffusion\s+model|multimodal|foundation\s+model|frontier\s+model|reasoning\s+model|generative\s+AI|chatbot|chatbots|robotics|humanoid|NVIDIA|CUDA|GPU\s+cluster|AI\s+chip|AI\s+chips|AI\s+model|AI\s+models|AI\s+safety|AI\s+supply\s+chain|prompt\s+injection|vibe\s+coding)(?![A-Za-z0-9])",
  RegexOptions.Compiled, TechRegexTimeout);

 static readonly Regex awesomeHeadingRegex = new Regex(@"^(#{2,4})\s+(.+?)\s*#*$", RegexOptions.Compiled, TechRegexTimeout);
 static readonly Regex awesomeBulletRegex = new Regex(@"^\s*[-*+]\s+(?:\*\*|__)?\[([^\]]+)\]\((https://[^\s)]+)\)(?:\*\*|__)?(.*)$", RegexOptions.Compiled, TechRegexTimeout);
 static readonly Regex awesomeTableSepRegex = new Regex(@"^\s*\|[\s:\-|]+\|\s*$", RegexOptions.Compiled, TechRegexTimeout);
 static readonly Regex awesomeMdLinkCellRegex = new Regex(@"(?<!!)\[([^\]]+)\]\((https://[^\s)]+)\)", RegexOptions.Compiled, TechRegexTimeout);
 static readonly Regex awesomeMdLinkInlineRegex = new Regex(@"\[([^\]]+)\]\((?:https?://[^)\s]+|#[^)\s]*)\)", RegexOptions.Compiled, TechRegexTimeout);
 static readonly Regex awesomeMdImgInlineRegex = new Regex(@"!\[[^\]]*\]\([^)]+\)", RegexOptions.Compiled, TechRegexTimeout);
 static readonly Regex awesomeMdEmphasisRegex = new Regex(@"(?:\*\*|__)([^*_]+)(?:\*\*|__)|`([^`]+)`", RegexOptions.Compiled, TechRegexTimeout);
 static readonly Regex awesomeLeadingSepRegex = new Regex(@"^[\s\-–—:：|]+", RegexOptions.Compiled, TechRegexTimeout);
 static readonly Regex awesomeWsRegex = new Regex(@"\s+", RegexOptions.Compiled, TechRegexTimeout);
 static readonly Regex awesomeSkipSectionRegex = new Regex(@"(?i)^(table\s+of\s+contents|the\s+claude\s+code\s+ticker|recently\s+added|contributing|license|acknowledgments?|star\s+history|disclaimer|sponsors?)\b", RegexOptions.Compiled, TechRegexTimeout);
 static readonly Regex awesomePriorityCatRegex = new Regex(@"(?i)\b(skills?|from\s+anthropic|start\s+here|hooks?|commands?|slash|configuration|agent\s+orchestration|memory|security|testing|linting|multi-purpose|status\s+lines?)\b", RegexOptions.Compiled, TechRegexTimeout);
 static readonly Regex awesomeSecondaryCatRegex = new Regex(@"(?i)\b(providers?|runtime|integration|observability|monitoring|infrastructure|devops|open\s+source|documentation|knowledge)\b", RegexOptions.Compiled, TechRegexTimeout);
 static readonly Regex awesomePriorityTextRegex = new Regex(@"(?i)\b(skill|skills|hook|hooks|slash\s+command|commands?|mcp|subagent|claude\.md|agents\.md)\b", RegexOptions.Compiled, TechRegexTimeout);

 static readonly Regex releaseHtmlCommentRegex = new Regex(@"<!--[\s\S]*?-->", RegexOptions.Compiled, TechRegexTimeout);
 static readonly Regex releaseScriptStyleRegex = new Regex(@"(?is)<(?:script|style)\b[^>]*>[\s\S]*?</(?:script|style)>", RegexOptions.Compiled, TechRegexTimeout);
 static readonly Regex releaseBlockBreakRegex = new Regex(@"(?i)<(?:br\s*/?|/(?:p|li|div|tr|h[1-6]|pre|blockquote|summary|details))>", RegexOptions.Compiled, TechRegexTimeout);
 static readonly Regex releaseTableCellBreakRegex = new Regex(@"(?i)</(?:td|th)>", RegexOptions.Compiled, TechRegexTimeout);
 static readonly Regex releaseHtmlTagRegex = new Regex(@"<[^>]{1,3000}>", RegexOptions.Compiled, TechRegexTimeout);
 static readonly Regex releaseFenceRegex = new Regex(@"```[A-Za-z0-9_+-]*", RegexOptions.Compiled, TechRegexTimeout);
 static readonly Regex releaseMdHeadingRegex = new Regex(@"(?m)^#{1,6}\s+", RegexOptions.Compiled, TechRegexTimeout);
 static readonly Regex releaseMdBulletRegex = new Regex(@"(?m)^\s*(?:[-*+]|>)\s+", RegexOptions.Compiled, TechRegexTimeout);
 static readonly Regex releaseMdRuleRegex = new Regex(@"(?m)^(?:---+|===+|\*\*\*+)\s*$", RegexOptions.Compiled, TechRegexTimeout);
 static readonly Regex releaseMdItalicRegex = new Regex(@"(?<![A-Za-z0-9_])(?:\*([^*\r\n]+)\*|_([^_\r\n]+)_)(?![A-Za-z0-9_])", RegexOptions.Compiled, TechRegexTimeout);
 static readonly Regex releaseBoilerplateLeadRegex = new Regex(@"(?i)^(?:what'?s\s+changed|changelog|release\s+notes|changes)\s*[:：\-·|]*\s*", RegexOptions.Compiled, TechRegexTimeout);
 static readonly Regex releaseFullChangelogRegex = new Regex(@"(?i)\bFull\s+Changelog\s*:\s*https?://\S+", RegexOptions.Compiled, TechRegexTimeout);

 static readonly string[] blockedImageExtensions = {
  ".png", ".jpg", ".jpeg", ".gif", ".svg", ".webp", ".ico", ".bmp", ".avif", ".tif", ".tiff", ".mp4", ".mov", ".webm"
 };

 static readonly string[] blockedBadgeImageHosts = {
  "img.shields.io",
  "shields.io",
  "badgen.net",
  "badge.fury.io",
  "camo.githubusercontent.com",
  "user-images.githubusercontent.com",
  "private-user-images.githubusercontent.com",
  "api.star-history.com",
  "star-history.com",
  "awesome.re",
  "codecov.io",
  "coveralls.io",
  "github-readme-stats.vercel.app",
  "komarev.com",
  "visitor-badge.laobi.icu"
 };

 internal static readonly ExpandedTechNewsSpec[] expandedTechNewsSpecs = {
  new ExpandedTechNewsSpec {
   Name = "infoq.json",
   Url = "https://www.infoq.cn/feed",
   ProxyFirst = false,
   MaxItems = 25,
   RawParseLimit = 60,
   AiKeywordFilter = infoqAiKeywordRegex,
   AllowedHttpUpgradeHost = "www.infoq.cn"
  },
  new ExpandedTechNewsSpec {
   Name = "ruanyifeng.json",
   Url = "https://www.ruanyifeng.com/blog/atom.xml",
   ProxyFirst = false,
   MaxItems = 20,
   RawParseLimit = 40,
   AiKeywordFilter = ruanyifengDevAiKeywordRegex,
   MatchSummary = true,
   AllowedHttpUpgradeHost = "www.ruanyifeng.com"
  },
  new ExpandedTechNewsSpec {
   Name = "techcrunch.json",
   Url = "https://techcrunch.com/category/artificial-intelligence/feed/",
   ProxyFirst = true,
   MaxItems = 30,
   RawParseLimit = 30,
   AiKeywordFilter = null
  },
  new ExpandedTechNewsSpec {
   Name = "arstechnica.json",
   Url = "https://feeds.arstechnica.com/arstechnica/technology-lab",
   ProxyFirst = true,
   MaxItems = 25,
   RawParseLimit = 80,
   AiKeywordFilter = arsAiKeywordRegex
  },
  new ExpandedTechNewsSpec {
   Name = "arxivcl.json",
   Url = "https://rss.arxiv.org/rss/cs.CL",
   ProxyFirst = true,
   MaxItems = 25,
   RawParseLimit = 30,
   AiKeywordFilter = null
  },
  new ExpandedTechNewsSpec {
   Name = "mitai.json",
   Url = "https://www.technologyreview.com/topic/artificial-intelligence/feed",
   ProxyFirst = true,
   MaxItems = 20,
   RawParseLimit = 30,
   AiKeywordFilter = null,
   SourceLabel = "MIT Tech Review",
   MaxBytes = MaxExpandedNewsJsonBytes
  },
  new ExpandedTechNewsSpec {
   Name = "hfblog.json",
   Url = "https://huggingface.co/blog/feed.xml",
   ProxyFirst = true,
   MaxItems = 20,
   RawParseLimit = 30,
   AiKeywordFilter = null,
   SourceLabel = "Hugging Face 博客",
   MaxBytes = MaxExpandedNewsJsonBytes
  }
 };

 internal static readonly AiReleaseFeedSpec[] expandedAiReleaseFeedSpecs = {
  new AiReleaseFeedSpec {
   ToolName = "Claude Code",
   Url = "https://github.com/anthropics/claude-code/releases.atom",
   ProxyFirst = true,
   MaxPerFeed = 12
  },
  new AiReleaseFeedSpec {
   ToolName = "OpenAI Codex",
   Url = "https://github.com/openai/codex/releases.atom",
   ProxyFirst = true,
   MaxPerFeed = 12
  },
  new AiReleaseFeedSpec {
   ToolName = "Ollama",
   Url = "https://github.com/ollama/ollama/releases.atom",
   ProxyFirst = true,
   MaxPerFeed = 12
  },
  new AiReleaseFeedSpec {
   ToolName = "llama.cpp",
   Url = "https://github.com/ggml-org/llama.cpp/releases.atom",
   ProxyFirst = true,
   MaxPerFeed = 12
  }
 };

 internal static readonly ExpandedEcoCatalogSpec[] expandedEcoCatalogSpecs = {
  new ExpandedEcoCatalogSpec {
   Name = "mcpref.json",
   Url = "https://api.github.com/repos/modelcontextprotocol/servers/contents/src",
   Accept = "application/vnd.github+json",
   ProxyFirst = true,
   IsMcpRefDir = true
  },
  new ExpandedEcoCatalogSpec {
   Name = "awesomecc.json",
   Url = "https://api.github.com/repos/hesreallyhim/awesome-claude-code/readme",
   Accept = "application/vnd.github.raw",
   ProxyFirst = true,
   IsAwesomeClaudeCode = true
  }
 };

 internal static bool LooksLikeFeedXml(string raw) {
  if (string.IsNullOrWhiteSpace(raw)) return false;
  int start = 0;
  while (start < raw.Length && (char.IsWhiteSpace(raw[start]) || raw[start] == '\uFEFF')) start++;
  if (start >= raw.Length) return false;
  int sampleLen = Math.Min(1024, raw.Length - start);
  string head = raw.Substring(start, sampleLen);
  if (head.StartsWith("<!DOCTYPE html", StringComparison.OrdinalIgnoreCase)
   || head.StartsWith("<html", StringComparison.OrdinalIgnoreCase)
   || head.StartsWith("<head", StringComparison.OrdinalIgnoreCase)
   || head.StartsWith("<body", StringComparison.OrdinalIgnoreCase)) {
   return false;
  }
  if (head.IndexOf("<html", StringComparison.OrdinalIgnoreCase) >= 0
   && head.IndexOf("<rss", StringComparison.OrdinalIgnoreCase) < 0
   && head.IndexOf("<feed", StringComparison.OrdinalIgnoreCase) < 0) {
   return false;
  }
  if (head.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase)
   || head.StartsWith("<rss", StringComparison.OrdinalIgnoreCase)
   || head.StartsWith("<feed", StringComparison.OrdinalIgnoreCase)
   || head.StartsWith("<rdf:RDF", StringComparison.OrdinalIgnoreCase)) {
   return true;
  }
  return head.IndexOf("<rss", StringComparison.OrdinalIgnoreCase) >= 0
   || head.IndexOf("<feed", StringComparison.OrdinalIgnoreCase) >= 0
   || head.IndexOf("<channel", StringComparison.OrdinalIgnoreCase) >= 0;
 }

 internal static string SafeTruncateText(string text, int maxLen) {
  if (string.IsNullOrEmpty(text) || maxLen <= 0) return "";
  if (text.Length <= maxLen) return text;
  if (maxLen == 1) {
   return char.IsHighSurrogate(text[0]) ? "" : text.Substring(0, 1);
  }
  int cut = maxLen - 1;
  if (cut > 0 && char.IsHighSurrogate(text[cut - 1])) cut--;
  string head = text.Substring(0, cut).TrimEnd();
  if (head.Length == 0) return "";
  if (head[head.Length - 1] == '\u2026') return head;
  return head + "\u2026";
 }

 static bool TryParseExpandedDate(string dateText, out DateTimeOffset dt) {
  dt = default(DateTimeOffset);
  if (string.IsNullOrWhiteSpace(dateText)) return false;
  string s = dateText.Trim();
  if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal, out dt)) {
   return true;
  }
  return TryParseRssDate(s, out dt);
 }

 static string NormalizeReleaseUrlKey(Uri u) {
  if (u == null) return "";
  return (u.Host ?? "").ToLowerInvariant()
   + (u.AbsolutePath ?? "").TrimEnd('/').ToLowerInvariant()
   + (u.Query ?? "").ToLowerInvariant();
 }

 static bool TryNormalizeExpandedItemUri(string link, string allowedHttpUpgradeHost, out Uri normalized) {
  normalized = null;
  if (string.IsNullOrWhiteSpace(link)) return false;
  Uri u;
  if (!Uri.TryCreate(link.Trim(), UriKind.Absolute, out u)) return false;
  if (string.Equals(u.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
   && !string.IsNullOrEmpty(allowedHttpUpgradeHost)
   && string.Equals(u.Host, allowedHttpUpgradeHost, StringComparison.OrdinalIgnoreCase)
   && !u.IsLoopback
   && string.IsNullOrEmpty(u.UserInfo)) {
   var ub = new UriBuilder(u) { Scheme = Uri.UriSchemeHttps, Port = -1 };
   u = ub.Uri;
  }
  if (!IsSafeHttpsUri(u)) return false;
  normalized = u;
  return true;
 }

 static List<TechNewsItem> ParseExpandedTechFeedXml(string xml, int limit, string allowedHttpUpgradeHost) {
  XDocument doc;
  try {
   using (var sr = new StringReader(xml))
   using (var r = XmlReader.Create(sr, new XmlReaderSettings {
    DtdProcessing = DtdProcessing.Prohibit,
    XmlResolver = null,
    MaxCharactersInDocument = 6000000
   })) {
    doc = XDocument.Load(r);
   }
  } catch (XmlException) {
   return null;
  }
  var entries = doc.Descendants().Where(v => v.Name.LocalName == "item" || v.Name.LocalName == "entry").Take(Math.Max(1, limit)).ToList();
  if (entries.Count == 0) return null;
  var list = new List<TechNewsItem>(entries.Count);
  var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  foreach (var item in entries) {
   Func<string, string> field = k => item.Elements().Where(x => x.Name.LocalName == k).Select(x => x.Value).FirstOrDefault() ?? "";
   string link = field("link").Trim();
   if (link == "") {
    var linkEl = item.Elements().FirstOrDefault(x => x.Name.LocalName == "link" && ((string)x.Attribute("rel") == null || (string)x.Attribute("rel") == "alternate"));
    if (linkEl == null) linkEl = item.Elements().FirstOrDefault(x => x.Name.LocalName == "link");
    if (linkEl != null) link = ((string)linkEl.Attribute("href") ?? "").Trim();
   }
   Uri u;
   if (!TryNormalizeExpandedItemUri(link, allowedHttpUpgradeHost, out u)) continue;
   if (!seen.Add(u.AbsoluteUri)) continue;
   string title = Clean(field("title"), 180);
   if (title == "") continue;
   string rawSummary = field("summary");
   if (rawSummary == "") rawSummary = field("description");
   if (rawSummary == "") rawSummary = field("content");
   string summary = Clean(rawSummary, 240);
   if (summary == "点击查看原文>" || summary == "点击查看原文") {
    string author = Clean(field("author"), 60);
    summary = author != "" ? ("作者：" + author + " · InfoQ AI 前沿") : "InfoQ AI 前沿资讯";
   }
   string dateText = field("pubDate");
   if (dateText == "") dateText = field("published");
   if (dateText == "") dateText = field("updated");
   list.Add(new TechNewsItem {
    title = title,
    summary = summary,
    url = u.AbsoluteUri,
    date = NormalizeIsoUtcDate(dateText)
   });
  }
  return list.Count > 0 ? list : null;
 }

 internal static List<TechNewsItem> ParseExpandedTechFeed(string xml, ExpandedTechNewsSpec spec) {
  if (spec == null || !LooksLikeFeedXml(xml)) return null;
  int rawLimit = spec.RawParseLimit > 0 ? spec.RawParseLimit : Math.Max(30, spec.MaxItems);
  List<TechNewsItem> parsed = (!string.IsNullOrEmpty(spec.AllowedHttpUpgradeHost) || !string.IsNullOrEmpty(spec.SourceLabel))
   ? ParseExpandedTechFeedXml(xml, rawLimit, spec.AllowedHttpUpgradeHost)
   : ParseTechFeedXml(xml, rawLimit);
  if (parsed == null || parsed.Count == 0) return null;

  var filtered = new List<TechNewsItem>(Math.Min(parsed.Count, spec.MaxItems));
  var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  for (int i = 0; i < parsed.Count; i++) {
   var item = parsed[i];
   if (item == null || string.IsNullOrWhiteSpace(item.title) || string.IsNullOrWhiteSpace(item.url)) continue;
   Uri u;
   if (!Uri.TryCreate(item.url, UriKind.Absolute, out u) || !IsSafeHttpsUri(u)) continue;
   if (!seen.Add(u.AbsoluteUri)) continue;
   if (spec.AiKeywordFilter != null) {
    string matchTarget = spec.MatchSummary ? (item.title + " " + (item.summary ?? "")) : item.title;
    if (!spec.AiKeywordFilter.IsMatch(matchTarget)) continue;
   }
   filtered.Add(new TechNewsItem {
    title = Clean(item.title, 180),
    summary = Clean(item.summary ?? "", 240),
    url = u.AbsoluteUri,
    date = NormalizeIsoUtcDate(item.date)
   });
   if (filtered.Count >= spec.MaxItems) break;
  }
  return filtered.Count > 0 ? filtered : null;
 }

 internal static string SerializeSourcedNewsItems(IList<ExpandedSourcedNewsItem> items, int maxBytes) {
  if (items == null || items.Count == 0 || maxBytes < 2) return null;
  var codec = Codec();
  var utf8NoBom = new UTF8Encoding(false);
  var selected = new List<ExpandedSourcedNewsItem>(items.Count);
  int runningBytes = 2;

  for (int i = 0; i < items.Count; i++) {
   var item = items[i];
   if (item == null) continue;
   string itemJson = codec.Serialize(item);
   int itemBytes = utf8NoBom.GetByteCount(itemJson);
   int nextBytes = runningBytes + (selected.Count > 0 ? 1 : 0) + itemBytes;
   if (nextBytes > maxBytes) break;
   selected.Add(item);
   runningBytes = nextBytes;
  }

  if (selected.Count == 0) return null;
  string finalJson = codec.Serialize(selected);
  while (selected.Count > 1 && utf8NoBom.GetByteCount(finalJson) > maxBytes) {
   selected.RemoveAt(selected.Count - 1);
   finalJson = codec.Serialize(selected);
  }
  return utf8NoBom.GetByteCount(finalJson) <= maxBytes ? finalJson : null;
 }

 internal static string SerializeExpandedTechNewsPayload(List<TechNewsItem> items, ExpandedTechNewsSpec spec) {
  if (items == null || items.Count == 0) return null;
  if (spec != null && !string.IsNullOrEmpty(spec.SourceLabel)) {
   var sourced = new List<ExpandedSourcedNewsItem>(items.Count);
   for (int i = 0; i < items.Count; i++) {
    var item = items[i];
    if (item == null || string.IsNullOrWhiteSpace(item.title) || string.IsNullOrWhiteSpace(item.url)) continue;
    Uri u;
    if (!Uri.TryCreate(item.url, UriKind.Absolute, out u) || !IsSafeHttpsUri(u)) continue;
    string cleanTitle = SafeTruncateText(awesomeWsRegex.Replace(Clean(item.title, 220).Replace('\u00A0', ' '), " ").Trim(), 180);
    if (string.IsNullOrEmpty(cleanTitle)) continue;
    string cleanSummary = SafeTruncateText(awesomeWsRegex.Replace(Clean(item.summary ?? "", 280).Replace('\u00A0', ' '), " ").Trim(), 240);
    sourced.Add(new ExpandedSourcedNewsItem {
     title = cleanTitle,
     summary = cleanSummary,
     url = u.AbsoluteUri,
     date = NormalizeIsoUtcDate(item.date),
     source = spec.SourceLabel
    });
   }
   int maxBytes = spec.MaxBytes > 0 ? spec.MaxBytes : MaxExpandedNewsJsonBytes;
   return SerializeSourcedNewsItems(sourced, maxBytes);
  }
  return Codec().Serialize(items);
 }

 internal static string FormatAiReleaseTitle(string rawTitle, string toolName) {
  string cleanTitle = Clean(rawTitle ?? "", 220);
  cleanTitle = awesomeWsRegex.Replace(cleanTitle.Replace('\u00A0', ' '), " ").Trim();
  if (string.IsNullOrEmpty(cleanTitle)) return "";
  string cleanTool = string.IsNullOrWhiteSpace(toolName) ? "" : toolName.Trim();
  if (cleanTool.Length == 0) return SafeTruncateText(cleanTitle, 180);
  if (cleanTitle.IndexOf(cleanTool, StringComparison.OrdinalIgnoreCase) >= 0) {
   return SafeTruncateText(cleanTitle, 180);
  }
  return SafeTruncateText("[" + cleanTool + "] " + cleanTitle, 180);
 }

 internal static string CleanReleaseSummary(string raw, int maxLen) {
  if (string.IsNullOrWhiteSpace(raw) || maxLen <= 0) return "";
  string s = raw;
  if (s.Length > 32768) {
   int cap = 32768;
   if (char.IsHighSurrogate(s[cap - 1])) cap--;
   s = s.Substring(0, cap);
  }
  s = releaseHtmlCommentRegex.Replace(s, " ");
  s = releaseScriptStyleRegex.Replace(s, " ");
  s = releaseBlockBreakRegex.Replace(s, "\n");
  s = releaseTableCellBreakRegex.Replace(s, " ");
  s = releaseHtmlTagRegex.Replace(s, "");
  s = System.Net.WebUtility.HtmlDecode(s);
  s = s.Replace('\u00A0', ' ').Replace("\r\n", "\n").Replace("\r", "\n");
  s = releaseFenceRegex.Replace(s, " ");
  s = awesomeMdImgInlineRegex.Replace(s, " ");
  s = awesomeMdLinkInlineRegex.Replace(s, "$1");
  s = releaseMdRuleRegex.Replace(s, "\n");
  s = releaseMdHeadingRegex.Replace(s, "");
  s = releaseMdBulletRegex.Replace(s, "");
  s = awesomeMdEmphasisRegex.Replace(s, "$1$2");
  s = releaseMdItalicRegex.Replace(s, "$1$2");
  s = releaseFullChangelogRegex.Replace(s, " ");

  string[] rawLines = s.Split('\n');
  var parts = new List<string>(rawLines.Length);
  for (int i = 0; i < rawLines.Length; i++) {
   string line = awesomeWsRegex.Replace(rawLines[i], " ").Trim();
   if (line.Length == 0) continue;
   parts.Add(line);
   if (parts.Count >= 16) break;
  }
  if (parts.Count == 0) return "";

  if (parts.Count > 1) {
   string firstClean = releaseBoilerplateLeadRegex.Replace(parts[0], "").Trim();
   if (firstClean.Length == 0) {
    parts.RemoveAt(0);
   }
  }

  string joined = string.Join(" · ", parts.ToArray());
  string strippedLead = releaseBoilerplateLeadRegex.Replace(joined, "").Trim();
  if (strippedLead.Length > 0) {
   joined = strippedLead;
  }
  joined = awesomeWsRegex.Replace(joined, " ").Trim();
  return SafeTruncateText(joined, maxLen);
 }

 internal static List<ExpandedSourcedNewsItem> ParseAiReleaseAtomFeed(string xml, string toolName, int limit) {
  if (!LooksLikeFeedXml(xml)) return null;
  XDocument doc;
  try {
   using (var sr = new StringReader(xml))
   using (var r = XmlReader.Create(sr, new XmlReaderSettings {
    DtdProcessing = DtdProcessing.Prohibit,
    XmlResolver = null,
    MaxCharactersInDocument = 6000000
   })) {
    doc = XDocument.Load(r);
   }
  } catch (XmlException) {
   return null;
  }
  if (doc == null || doc.Root == null) return null;
  string rootName = doc.Root.Name.LocalName;
  if (!string.Equals(rootName, "feed", StringComparison.OrdinalIgnoreCase)
   && !string.Equals(rootName, "rss", StringComparison.OrdinalIgnoreCase)
   && !string.Equals(rootName, "RDF", StringComparison.OrdinalIgnoreCase)) {
   return null;
  }

  var entries = doc.Descendants().Where(v => v.Name.LocalName == "entry" || v.Name.LocalName == "item").Take(Math.Max(1, limit)).ToList();
  if (entries.Count == 0) return null;

  var list = new List<ExpandedSourcedNewsItem>(entries.Count);
  var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

  for (int i = 0; i < entries.Count; i++) {
   var item = entries[i];
   Func<string, string> field = k => item.Elements().Where(x => x.Name.LocalName == k).Select(x => x.Value).FirstOrDefault() ?? "";

   string link = "";
   var linkEl = item.Elements().FirstOrDefault(x =>
    x.Name.LocalName == "link"
    && ((string)x.Attribute("rel") == null || string.Equals((string)x.Attribute("rel"), "alternate", StringComparison.OrdinalIgnoreCase))
    && !string.IsNullOrWhiteSpace((string)x.Attribute("href")));
   if (linkEl == null) {
    linkEl = item.Elements().FirstOrDefault(x => x.Name.LocalName == "link" && !string.IsNullOrWhiteSpace((string)x.Attribute("href")));
   }
   if (linkEl != null) {
    link = ((string)linkEl.Attribute("href") ?? "").Trim();
   }
   if (link.Length == 0) {
    link = field("link").Trim();
   }

   Uri u;
   if (!Uri.TryCreate(link, UriKind.Absolute, out u) || !IsSafeHttpsUri(u)) continue;
   string urlKey = NormalizeReleaseUrlKey(u);
   if (!seen.Add(urlKey)) continue;

   string title = FormatAiReleaseTitle(field("title"), toolName);
   if (string.IsNullOrEmpty(title)) continue;

   string dateText = field("updated");
   if (string.IsNullOrWhiteSpace(dateText)) dateText = field("published");
   if (string.IsNullOrWhiteSpace(dateText)) dateText = field("pubDate");

   string rawSummary = field("summary");
   if (string.IsNullOrWhiteSpace(rawSummary)) rawSummary = field("content");
   if (string.IsNullOrWhiteSpace(rawSummary)) rawSummary = field("description");
   string summary = CleanReleaseSummary(rawSummary, MaxAiReleaseSummaryChars);

   list.Add(new ExpandedSourcedNewsItem {
    title = title,
    summary = summary,
    url = u.AbsoluteUri,
    date = NormalizeIsoUtcDate(dateText),
    source = AiReleasesSourceLabel
   });
  }

  return list.Count > 0 ? list : null;
 }

 internal static List<ExpandedSourcedNewsItem> MergeAiReleaseItems(IEnumerable<ExpandedSourcedNewsItem> allItems, int maxItems) {
  if (allItems == null || maxItems <= 0) return null;
  var staged = new List<AiReleaseSortEntry>();
  int seq = 0;

  foreach (var item in allItems) {
   seq++;
   if (item == null || string.IsNullOrWhiteSpace(item.title) || string.IsNullOrWhiteSpace(item.url)) continue;
   Uri u;
   if (!Uri.TryCreate(item.url.Trim(), UriKind.Absolute, out u) || !IsSafeHttpsUri(u)) continue;
   string cleanTitle = SafeTruncateText(awesomeWsRegex.Replace(item.title.Replace('\u00A0', ' '), " ").Trim(), 180);
   if (string.IsNullOrEmpty(cleanTitle)) continue;

   DateTimeOffset dt;
   bool hasDate = TryParseExpandedDate(item.date, out dt);
   DateTimeOffset utcDt = hasDate ? dt.ToUniversalTime() : DateTimeOffset.MinValue;
   string isoDate = hasDate
    ? utcDt.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)
    : DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

   staged.Add(new AiReleaseSortEntry {
    Item = new ExpandedSourcedNewsItem {
     title = cleanTitle,
     summary = SafeTruncateText(awesomeWsRegex.Replace((item.summary ?? "").Replace('\u00A0', ' '), " ").Trim(), MaxAiReleaseSummaryChars),
     url = u.AbsoluteUri,
     date = isoDate,
     source = AiReleasesSourceLabel
    },
    UrlKey = NormalizeReleaseUrlKey(u),
    DateUtc = utcDt,
    HasValidDate = hasDate,
    Order = seq
   });
  }

  if (staged.Count == 0) return null;

  staged.Sort((a, b) => {
   int validCmp = b.HasValidDate.CompareTo(a.HasValidDate);
   if (validCmp != 0) return validCmp;
   int dateCmp = b.DateUtc.CompareTo(a.DateUtc);
   if (dateCmp != 0) return dateCmp;
   int urlCmp = string.Compare(a.UrlKey, b.UrlKey, StringComparison.OrdinalIgnoreCase);
   if (urlCmp != 0) return urlCmp;
   return a.Order.CompareTo(b.Order);
  });

  var merged = new List<ExpandedSourcedNewsItem>(Math.Min(staged.Count, maxItems));
  var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  for (int i = 0; i < staged.Count; i++) {
   if (!seen.Add(staged[i].UrlKey)) continue;
   merged.Add(staged[i].Item);
   if (merged.Count >= maxItems) break;
  }

  return merged.Count > 0 ? merged : null;
 }

 static string NormalizeIsoUtcDate(string dateText) {
  DateTimeOffset dt;
  if (TryParseExpandedDate(dateText, out dt)) {
   return dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  }
  return DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
 }

 internal static bool IsSafeNonImageHttpsUrl(string rawUrl, out Uri normalizedUri) {
  normalizedUri = null;
  if (string.IsNullOrWhiteSpace(rawUrl)) return false;
  string candidate = rawUrl.Trim().TrimEnd('.', ',', ';', ')', ']');
  Uri u;
  if (!Uri.TryCreate(candidate, UriKind.Absolute, out u) || !IsSafeHttpsUri(u)) return false;
  string host = (u.Host ?? "").ToLowerInvariant();
  for (int i = 0; i < blockedBadgeImageHosts.Length; i++) {
   string blocked = blockedBadgeImageHosts[i];
   if (host == blocked || host.EndsWith("." + blocked, StringComparison.Ordinal)) return false;
  }
  string pathLower = (u.AbsolutePath ?? "").ToLowerInvariant();
  for (int i = 0; i < blockedImageExtensions.Length; i++) {
   if (pathLower.EndsWith(blockedImageExtensions[i], StringComparison.Ordinal)) return false;
  }
  normalizedUri = u;
  return true;
 }

 internal static string ParseAndProjectMcpRefJson(string raw) {
  if (!IsLikelyValidJson(raw)) return null;
  string trimmed = raw.Trim();
  if (trimmed.Length < 2 || trimmed[0] != '[') return null;

  var codec = Codec();
  object[] arr = codec.Deserialize<object[]>(trimmed);
  if (arr == null || arr.Length == 0) return null;

  var projected = new List<McpRefServerItem>(arr.Length);
  var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  for (int i = 0; i < arr.Length; i++) {
   var dict = arr[i] as Dictionary<string, object>;
   if (dict == null) continue;
   object nObj, pObj, tObj, hObj;
   if (!dict.TryGetValue("name", out nObj)
    || !dict.TryGetValue("path", out pObj)
    || !dict.TryGetValue("type", out tObj)
    || !dict.TryGetValue("html_url", out hObj)) {
    continue;
   }
   string name = Clean(Convert.ToString(nObj, CultureInfo.InvariantCulture), 80);
   string path = Clean(Convert.ToString(pObj, CultureInfo.InvariantCulture), 160);
   string type = Clean(Convert.ToString(tObj, CultureInfo.InvariantCulture), 32).ToLowerInvariant();
   string htmlUrl = (Convert.ToString(hObj, CultureInfo.InvariantCulture) ?? "").Trim();
   if (string.IsNullOrWhiteSpace(name) || name.StartsWith(".", StringComparison.Ordinal)) continue;
   if (string.IsNullOrWhiteSpace(path) || !string.Equals(type, "dir", StringComparison.OrdinalIgnoreCase)) continue;
   Uri u;
   if (!Uri.TryCreate(htmlUrl, UriKind.Absolute, out u) || !IsSafeHttpsUri(u)) continue;
   if (!seen.Add(name)) continue;

   projected.Add(new McpRefServerItem {
    name = name,
    path = path,
    type = "dir",
    html_url = u.AbsoluteUri
   });
  }
  if (projected.Count == 0) return null;
  return codec.Serialize(projected);
 }

 internal static string ExtractMarkdownFromGitHubReadme(string raw) {
  if (string.IsNullOrWhiteSpace(raw)) return null;
  if (IsLikelyValidJson(raw)) {
   string trimmed = raw.Trim();
   if (trimmed[0] == '{') {
    try {
     var root = Codec().Deserialize<Dictionary<string, object>>(trimmed);
     object contentObj;
     if (root != null && root.TryGetValue("content", out contentObj) && contentObj != null) {
      string contentStr = Convert.ToString(contentObj, CultureInfo.InvariantCulture);
      object encObj;
      string encoding = root.TryGetValue("encoding", out encObj) && encObj != null
       ? Convert.ToString(encObj, CultureInfo.InvariantCulture)
       : "";
      if (string.IsNullOrEmpty(encoding) || string.Equals(encoding, "base64", StringComparison.OrdinalIgnoreCase)) {
       string compact = awesomeWsRegex.Replace(contentStr, "");
       byte[] bytes = Convert.FromBase64String(compact);
       return Encoding.UTF8.GetString(bytes);
      }
      return contentStr;
     }
    } catch (Exception) {
     return null;
    }
   }
  }
  return raw;
 }

 static string CleanInlineMarkdown(string text, int maxLen) {
  if (string.IsNullOrWhiteSpace(text)) return "";
  string s = awesomeMdImgInlineRegex.Replace(text, " ");
  s = awesomeMdLinkInlineRegex.Replace(s, "$1");
  s = awesomeMdEmphasisRegex.Replace(s, "$1$2");
  s = s.Replace("&nbsp;", " ");
  s = Clean(s, maxLen * 2);
  s = awesomeWsRegex.Replace(s, " ").Trim();
  if (s.Length <= maxLen) return s;
  int cut = maxLen;
  if (cut > 0 && char.IsHighSurrogate(s[cut - 1])) cut--;
  return s.Substring(0, cut).TrimEnd();
 }

 static string ExtractBulletDescription(string tail) {
  if (string.IsNullOrWhiteSpace(tail)) return "";
  string s = tail.Trim();
  if (s.StartsWith("by ", StringComparison.OrdinalIgnoreCase)) {
   int bracketDepth = 0;
   int parenDepth = 0;
   for (int i = 3; i < s.Length; i++) {
    char c = s[i];
    if (c == '[') { bracketDepth++; continue; }
    if (c == ']' && bracketDepth > 0) { bracketDepth--; continue; }
    if (c == '(') { parenDepth++; continue; }
    if (c == ')' && parenDepth > 0) { parenDepth--; continue; }
    if (bracketDepth == 0 && parenDepth == 0) {
     if ((c == '-' || c == '\u2013' || c == '\u2014')
      && i > 0 && char.IsWhiteSpace(s[i - 1])
      && i + 1 < s.Length && char.IsWhiteSpace(s[i + 1])) {
      return s.Substring(i + 1).Trim();
     }
     if (c == ':' && i + 1 < s.Length && char.IsWhiteSpace(s[i + 1])) {
      return s.Substring(i + 1).Trim();
     }
    }
   }
   return "";
  }
  return awesomeLeadingSepRegex.Replace(s, "").Trim();
 }

 static bool TryParseAwesomeTableRow(string line, string currentCategory, out string name, out Uri uri, out string desc, out string category) {
  name = null;
  uri = null;
  desc = null;
  category = currentCategory;
  string trimmed = line.Trim();
  if (!trimmed.StartsWith("|", StringComparison.Ordinal) || awesomeTableSepRegex.IsMatch(trimmed)) return false;

  string[] rawCells = trimmed.Trim('|').Split('|');
  if (rawCells.Length < 2) return false;

  int linkCol = -1;
  for (int i = 0; i < rawCells.Length; i++) {
   var m = awesomeMdLinkCellRegex.Match(rawCells[i]);
   if (!m.Success) continue;
   Uri candidateUri;
   if (!IsSafeNonImageHttpsUrl(m.Groups[2].Value, out candidateUri)) continue;
   string candidateName = CleanInlineMarkdown(m.Groups[1].Value, 80);
   if (string.IsNullOrWhiteSpace(candidateName)) continue;
   linkCol = i;
   name = candidateName;
   uri = candidateUri;
   break;
  }
  if (linkCol < 0) return false;

  string bestDesc = "";
  for (int i = 0; i < rawCells.Length; i++) {
   if (i == linkCol) continue;
   string cellText = CleanInlineMarkdown(rawCells[i], 140);
   if (string.IsNullOrWhiteSpace(cellText)) continue;
   if (i < linkCol && cellText.Length <= 36 && string.IsNullOrEmpty(category)) {
    category = cellText;
   } else if (cellText.Length > bestDesc.Length) {
    bestDesc = cellText;
   }
  }
  desc = bestDesc;
  return true;
 }

 static int ComputeAwesomePriority(AwesomeClaudeCodeItem item) {
  if (item == null) return 4;
  string cat = item.category ?? "";
  if (awesomePriorityCatRegex.IsMatch(cat)) return 0;
  string text = (item.name ?? "") + " " + (item.desc ?? "");
  if (awesomePriorityTextRegex.IsMatch(text)) return 1;
  if (awesomeSecondaryCatRegex.IsMatch(cat)) return 2;
  return 3;
 }

 internal static string ParseAndProjectAwesomeClaudeCode(string raw) {
  string md = ExtractMarkdownFromGitHubReadme(raw);
  if (string.IsNullOrWhiteSpace(md)) return null;

  string[] lines = md.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
  bool inCodeBlock = false;
  string currentH2 = "";
  string currentCategory = "";
  bool skipSection = false;

  var candidates = new List<Tuple<int, int, AwesomeClaudeCodeItem>>();
  var seenUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

  for (int i = 0; i < lines.Length; i++) {
   string line = lines[i];
   string trimmed = line.Trim();
   if (trimmed.StartsWith("```", StringComparison.Ordinal)) {
    inCodeBlock = !inCodeBlock;
    continue;
   }
   if (inCodeBlock || trimmed.Length == 0) continue;

   var hm = awesomeHeadingRegex.Match(trimmed);
   if (hm.Success) {
    int level = hm.Groups[1].Value.Length;
    string heading = CleanInlineMarkdown(hm.Groups[2].Value, 52);
    if (level == 2) {
     currentH2 = heading;
     currentCategory = heading;
     skipSection = awesomeSkipSectionRegex.IsMatch(heading);
    } else if (level == 3) {
     if (!skipSection) {
      currentCategory = string.IsNullOrEmpty(currentH2) ? heading : (currentH2 + " / " + heading);
      if (currentCategory.Length > 56) currentCategory = heading;
     }
    } else if (level == 4 && !skipSection && string.IsNullOrEmpty(currentCategory)) {
     currentCategory = heading;
    }
    continue;
   }
   if (skipSection) continue;

   string itemName = null;
   Uri itemUri = null;
   string itemDesc = null;
   string itemCategory = currentCategory;

   var bm = awesomeBulletRegex.Match(line);
   if (bm.Success) {
    string rawName = bm.Groups[1].Value;
    string rawUrl = bm.Groups[2].Value;
    string rawTail = bm.Groups[3].Value;
    if (rawName.TrimStart().StartsWith("!", StringComparison.Ordinal)) continue;
    if (!IsSafeNonImageHttpsUrl(rawUrl, out itemUri)) continue;
    itemName = CleanInlineMarkdown(rawName, 80);
    itemDesc = CleanInlineMarkdown(ExtractBulletDescription(rawTail), 140);
   } else if (trimmed.StartsWith("|", StringComparison.Ordinal)) {
    if (!TryParseAwesomeTableRow(trimmed, currentCategory, out itemName, out itemUri, out itemDesc, out itemCategory)) {
     continue;
    }
   } else {
    continue;
   }

   if (string.IsNullOrWhiteSpace(itemName) || itemUri == null) continue;
   string urlKey = itemUri.Host.ToLowerInvariant()
    + itemUri.AbsolutePath.TrimEnd('/').ToLowerInvariant()
    + itemUri.Query.ToLowerInvariant();
   if (!seenUrls.Add(urlKey)) continue;

   string cleanCat = CleanInlineMarkdown(string.IsNullOrWhiteSpace(itemCategory) ? "Claude Code" : itemCategory, 56);
   string cleanDesc = string.IsNullOrWhiteSpace(itemDesc) ? cleanCat : itemDesc;
   var item = new AwesomeClaudeCodeItem {
    name = itemName,
    url = itemUri.AbsoluteUri,
    desc = cleanDesc,
    category = cleanCat
   };
   candidates.Add(Tuple.Create(ComputeAwesomePriority(item), candidates.Count, item));
  }

  if (candidates.Count == 0) return null;

  candidates.Sort((a, b) => {
   int cmp = a.Item1.CompareTo(b.Item1);
   return cmp != 0 ? cmp : a.Item2.CompareTo(b.Item2);
  });

  var codec = Codec();
  var utf8NoBom = new UTF8Encoding(false);
  var selected = new List<AwesomeClaudeCodeItem>(candidates.Count);
  int runningBytes = 2;

  for (int i = 0; i < candidates.Count; i++) {
   var item = candidates[i].Item3;
   string itemJson = codec.Serialize(item);
   int itemBytes = utf8NoBom.GetByteCount(itemJson);
   int nextBytes = runningBytes + (selected.Count > 0 ? 1 : 0) + itemBytes;
   if (nextBytes > MaxAwesomeCcBytes) break;
   selected.Add(item);
   runningBytes = nextBytes;
  }

  if (selected.Count == 0) return null;
  string finalJson = codec.Serialize(selected);
  while (selected.Count > 1 && utf8NoBom.GetByteCount(finalJson) > MaxAwesomeCcBytes) {
   selected.RemoveAt(selected.Count - 1);
   finalJson = codec.Serialize(selected);
  }
  return utf8NoBom.GetByteCount(finalJson) <= MaxAwesomeCcBytes ? finalJson : null;
 }

 static async Task SyncAiReleasesIntoResultsAsync(
  HttpClient proxyClient,
  HttpClient directClient,
  SemaphoreSlim releasesGate,
  Action<string, string> onSaved,
  Action<string> onFailed,
  Dictionary<string, string> results,
  object resLock) {
  try {
   var collected = new List<ExpandedSourcedNewsItem>();
   var collectLock = new object();
   int failedFeeds = 0;
   var feedTasks = new List<Task>(expandedAiReleaseFeedSpecs.Length);

   for (int i = 0; i < expandedAiReleaseFeedSpecs.Length; i++) {
    var feedSpec = expandedAiReleaseFeedSpecs[i];
    int staggerIndex = i;
    feedTasks.Add(RunThrottledAsync(releasesGate, async () => {
     try {
      if (staggerIndex > 0) {
       await Task.Delay(ExpandedReleasesDelayMs);
      }
      HttpClient first = feedSpec.ProxyFirst ? proxyClient : directClient;
      HttpClient second = feedSpec.ProxyFirst ? directClient : proxyClient;
      string raw = await FetchStringOrderedAsync(first, second, feedSpec.Url, BrowserAccept);
      if (!LooksLikeFeedXml(raw)) {
       Interlocked.Increment(ref failedFeeds);
       return;
      }
      var parsed = await Task.Run(() => ParseAiReleaseAtomFeed(raw, feedSpec.ToolName, feedSpec.MaxPerFeed));
      if (parsed == null || parsed.Count == 0) {
       Interlocked.Increment(ref failedFeeds);
       return;
      }
      lock (collectLock) {
       collected.AddRange(parsed);
      }
     } catch (Exception) {
      Interlocked.Increment(ref failedFeeds);
     }
    }));
   }

   if (feedTasks.Count > 0) await Task.WhenAll(feedTasks);

   var merged = await Task.Run(() => MergeAiReleaseItems(collected, MaxAiReleaseItems));
   if (merged == null || merged.Count == 0) {
    if (onFailed != null) onFailed(AiReleasesSpecName);
    lock (resLock) { results[AiReleasesSpecName] = "degraded:kept_cache"; }
    return;
   }

   string payload = await Task.Run(() => SerializeSourcedNewsItems(merged, MaxExpandedNewsJsonBytes));
   if (string.IsNullOrEmpty(payload)) {
    if (onFailed != null) onFailed(AiReleasesSpecName);
    lock (resLock) { results[AiReleasesSpecName] = "degraded:oversized"; }
    return;
   }

   if (onSaved != null) onSaved(AiReleasesSpecName, payload);
   lock (resLock) {
    results[AiReleasesSpecName] = failedFeeds > 0
     ? ("ok_partial:" + merged.Count + ":failed=" + failedFeeds)
     : ("ok:" + merged.Count);
   }
  } catch (Exception ex) {
   if (onFailed != null) onFailed(AiReleasesSpecName);
   lock (resLock) { results[AiReleasesSpecName] = "kept_cache:" + ex.GetType().Name; }
  }
 }

 internal static async Task<Dictionary<string, string>> SyncExpandedTechAndSkillsCoreAsync(
  HttpClient proxyClient,
  HttpClient directClient,
  string cacheDir,
  bool force,
  Action<string, string> onSaved,
  Action<string> onFailed) {
  var results = new Dictionary<string, string>(StringComparer.Ordinal);
  var resLock = new object();
  DateTime utcNow = DateTime.UtcNow;
  int gitHubRateLimited = 0;

  using (var newsGate = new SemaphoreSlim(ExpandedNewsConcurrency, ExpandedNewsConcurrency))
  using (var releasesGate = new SemaphoreSlim(ExpandedReleasesConcurrency, ExpandedReleasesConcurrency))
  using (var ghGate = new SemaphoreSlim(1, 1)) {
   var tasks = new List<Task>(expandedTechNewsSpecs.Length + expandedEcoCatalogSpecs.Length + 1);

   for (int i = 0; i < expandedTechNewsSpecs.Length; i++) {
    var spec = expandedTechNewsSpecs[i];
    string livePath = Path.Combine(cacheDir, "live-" + spec.Name);
    DateTime lastUtc;
    int remMs;
    if (ShouldSkipNetworkFetch(livePath, GetExpandedTechSpecTtl(spec.Name), force, utcNow, out lastUtc, out remMs)) {
     lock (resLock) { results[spec.Name] = "skipped_fresh"; }
     continue;
    }
    tasks.Add(RunThrottledAsync(newsGate, async () => {
     try {
      HttpClient first = spec.ProxyFirst ? proxyClient : directClient;
      HttpClient second = spec.ProxyFirst ? directClient : proxyClient;
      string raw = await FetchStringOrderedAsync(first, second, spec.Url, BrowserAccept);
      if (!LooksLikeFeedXml(raw)) {
       if (onFailed != null) onFailed(spec.Name);
       lock (resLock) { results[spec.Name] = "degraded:non_rss"; }
       return;
      }
      var items = await Task.Run(() => ParseExpandedTechFeed(raw, spec));
      if (items == null || items.Count == 0) {
       if (onFailed != null) onFailed(spec.Name);
       lock (resLock) { results[spec.Name] = "degraded:empty"; }
       return;
      }
      string payload = await Task.Run(() => SerializeExpandedTechNewsPayload(items, spec));
      if (string.IsNullOrEmpty(payload)) {
       if (onFailed != null) onFailed(spec.Name);
       lock (resLock) { results[spec.Name] = "degraded:oversized"; }
       return;
      }
      if (onSaved != null) onSaved(spec.Name, payload);
      lock (resLock) { results[spec.Name] = "ok:" + items.Count; }
     } catch (Exception ex) {
      if (onFailed != null) onFailed(spec.Name);
      lock (resLock) { results[spec.Name] = "error:" + ex.GetType().Name; }
     }
    }));
   }

   string releasesPath = Path.Combine(cacheDir, "live-" + AiReleasesSpecName);
   DateTime relLastUtc;
   int relRemMs;
   if (ShouldSkipNetworkFetch(releasesPath, GetExpandedTechSpecTtl(AiReleasesSpecName), force, utcNow, out relLastUtc, out relRemMs)) {
    lock (resLock) { results[AiReleasesSpecName] = "skipped_fresh"; }
   } else {
    tasks.Add(SyncAiReleasesIntoResultsAsync(proxyClient, directClient, releasesGate, onSaved, onFailed, results, resLock));
   }

   for (int i = 0; i < expandedEcoCatalogSpecs.Length; i++) {
    var spec = expandedEcoCatalogSpecs[i];
    string livePath = Path.Combine(cacheDir, "live-" + spec.Name);
    DateTime lastUtc;
    int remMs;
    if (ShouldSkipNetworkFetch(livePath, GetExpandedTechSpecTtl(spec.Name), force, utcNow, out lastUtc, out remMs)) {
     lock (resLock) { results[spec.Name] = "skipped_fresh"; }
     continue;
    }
    tasks.Add(RunThrottledAsync(ghGate, async () => {
     if (Interlocked.CompareExchange(ref gitHubRateLimited, 0, 0) != 0) {
      lock (resLock) { results[spec.Name] = "rate_limited_kept_cache"; }
      return;
     }
     try {
      await Task.Delay(ExpandedGitHubDelayMs);
      HttpClient first = spec.ProxyFirst ? proxyClient : directClient;
      HttpClient second = spec.ProxyFirst ? directClient : proxyClient;
      var fetched = await FetchDiscoveryPayloadWithStatusAsync(first, second, spec.Url, spec.Accept);
      int statusCode = fetched.Item2;
      if (statusCode == 403 || statusCode == 429) {
       Interlocked.Exchange(ref gitHubRateLimited, 1);
       lock (resLock) { results[spec.Name] = "http_" + statusCode + "_kept_cache"; }
       return;
      }
      string raw = fetched.Item1;
      if (string.IsNullOrEmpty(raw)) {
       lock (resLock) { results[spec.Name] = "degraded:empty"; }
       return;
      }
      string payload = null;
      if (spec.IsMcpRefDir) {
       payload = await Task.Run(() => ParseAndProjectMcpRefJson(raw));
      } else if (spec.IsAwesomeClaudeCode) {
       payload = await Task.Run(() => ParseAndProjectAwesomeClaudeCode(raw));
      }
      if (string.IsNullOrEmpty(payload)) {
       lock (resLock) { results[spec.Name] = "degraded:invalid_payload"; }
       return;
      }
      if (onSaved != null) onSaved(spec.Name, payload);
      lock (resLock) { results[spec.Name] = "ok"; }
     } catch (Exception ex) {
      lock (resLock) { results[spec.Name] = "kept_cache:" + ex.GetType().Name; }
     }
    }));
   }

   if (tasks.Count > 0) await Task.WhenAll(tasks);
  }
  return results;
 }

 internal async Task SyncExpandedTechAndSkillsAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  await SyncExpandedTechAndSkillsCoreAsync(
   http,
   directFeeds,
   cacheDir,
   force,
   (name, raw) => { if (!IsDisposed) SaveLiveCache(name, raw); },
   name => {
    if (IsDisposed) return;
    string livePath = Path.Combine(cacheDir, "live-" + name);
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data[name + "State"] = "error"; }
    }
   });
 }
}