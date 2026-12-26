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
 internal static readonly TimeSpan CodingCliRadarTtl = TimeSpan.FromMinutes(180);

 const int CodingCliMaxPayloadBytes = 24576;
 const int CodingCliConcurrency = 4;
 const int CodingCliSourceTimeoutSeconds = 10;
 const int CodingCliPrimaryAttemptSeconds = 6;
 const int CodingCliMaxResponseBytes = 4 * 1024 * 1024;

 const decimal CodingCliFallbackUsdCny = 7.25m;
 const decimal CodingCliMinUsdCny = 6.0m;
 const decimal CodingCliMaxUsdCny = 8.5m;

 const string CliCatTerminal = "terminal_cli";
 const string CliCatIdeExt = "ide_extension";
 const string CliCatAutoSwe = "autonomous_swe";

 const string CliSourceNpm = "npm";
 const string CliSourceGitHubAtom = "github_atom";

 static readonly TimeSpan cliRegexTimeout = TimeSpan.FromMilliseconds(500);

 static readonly Regex cliUsdCnyHeadRegex = new Regex(
  @"""usd_cny""\s*:\s*([0-9]+(?:\.[0-9]+)?)",
  RegexOptions.Compiled,
  cliRegexTimeout);

 static readonly Regex cliReleaseTagUrlRegex = new Regex(
  @"/releases/tag/([^/?#]+)",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  cliRegexTimeout);

 static readonly Regex cliAtomIdTagRegex = new Regex(
  @"Repository/\d+/(.+)$",
  RegexOptions.Compiled,
  cliRegexTimeout);

 static readonly Regex cliRollingTagRegex = new Regex(
  @"^(?:nightly|latest|edge|dev|main|master|continuous|canary|snapshot)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  cliRegexTimeout);

 static readonly Regex cliPreReleaseTagRegex = new Regex(
  @"(?:^|[-._])(?:pre|preview|alpha|beta|rc|nightly|canary|dev)(?:[-._0-9]*)$",
  RegexOptions.Compiled | RegexOptions.IgnoreCase,
  cliRegexTimeout);

 static readonly Regex cliControlCharRegex = new Regex(
  @"[\r\n\t\x00-\x1F\x7F]+",
  RegexOptions.Compiled,
  cliRegexTimeout);

 public sealed class CodingCliRadarSummary {
  public int total { get; set; }
  public int ok_count { get; set; }
  public int terminal_cli_count { get; set; }
  public int ide_extension_count { get; set; }
  public int autonomous_swe_count { get; set; }
  public int byok_count { get; set; }
  public int mcp_count { get; set; }
  public int open_source_count { get; set; }
  public int free_usable_count { get; set; }
 }

 public sealed class CodingCliItem {
  public string id { get; set; }
  public string name { get; set; }
  public string vendor { get; set; }
  public string category { get; set; }
  public string source_type { get; set; }
  public string latest_version { get; set; }
  public string released_at { get; set; }
  public string install_cmd { get; set; }
  public bool supports_byok { get; set; }
  public bool supports_mcp { get; set; }
  public bool open_source { get; set; }
  public string free_tier_note { get; set; }
  public decimal lowest_monthly_cny { get; set; }
  public decimal? matched_plan_cny { get; set; }
  public string matched_plan_label { get; set; }
  public string url { get; set; }
  public bool live_ok { get; set; }
 }

 public sealed class CodingCliRadarPayload {
  public string updated_at { get; set; }
  public decimal usd_cny { get; set; }
  public CodingCliRadarSummary summary { get; set; }
  public List<CodingCliItem> items { get; set; }
 }

 internal sealed class CodingCliReleaseInfo {
  public bool Ok;
  public string Version;
  public string ReleasedAt;
  public string ReleaseUrl;
 }

 sealed class CodingCliPlanFloor {
  public string Id;
  public string Tool;
  public string Tier;
  public decimal FloorCny;
  public string Label;
 }

 sealed class CodingCliSpec {
  public string Id;
  public string Name;
  public string Vendor;
  public string Category;
  public string SourceType;
  public string EndpointUrl;
  public string InstallCmd;
  public bool SupportsByok;
  public bool SupportsMcp;
  public bool OpenSource;
  public string FreeTierNote;
  public decimal LowestMonthlyCny;
  public string OfficialUrl;
  public string[] MatchedPlanIds;

  public CodingCliSpec(
   string id,
   string name,
   string vendor,
   string category,
   string sourceType,
   string endpointUrl,
   string installCmd,
   bool supportsByok,
   bool supportsMcp,
   bool openSource,
   string freeTierNote,
   decimal lowestMonthlyCny,
   string officialUrl,
   string[] matchedPlanIds) {
   Id = id;
   Name = name;
   Vendor = vendor;
   Category = category;
   SourceType = sourceType;
   EndpointUrl = endpointUrl;
   InstallCmd = installCmd;
   SupportsByok = supportsByok;
   SupportsMcp = supportsMcp;
   OpenSource = openSource;
   FreeTierNote = freeTierNote;
   LowestMonthlyCny = lowestMonthlyCny;
   OfficialUrl = officialUrl;
   MatchedPlanIds = matchedPlanIds;
  }
 }

 static readonly CodingCliSpec[] codingCliSpecs = {
  new CodingCliSpec(
   "claude-code",
   "Claude Code CLI",
   "Anthropic",
   CliCatTerminal,
   CliSourceNpm,
   "https://registry.npmjs.org/@anthropic-ai/claude-code/latest",
   "npm install -g @anthropic-ai/claude-code",
   true, true, false,
   "支持自定义 ANTHROPIC_BASE_URL 接中转 / 智谱 GLM / Ollama，亦支持官方 Pro/Max 登录",
   0m,
   "https://github.com/anthropics/claude-code",
   new string[] { "claude-pro", "claude-max-5x" }),
  new CodingCliSpec(
   "openai-codex",
   "OpenAI Codex CLI",
   "OpenAI",
   CliCatTerminal,
   CliSourceNpm,
   "https://registry.npmjs.org/@openai/codex/latest",
   "npm install -g @openai/codex",
   true, true, true,
   "Apache-2.0 开源免订阅，支持自配 OpenAI 兼容中转与本地 Ollama，或复用 ChatGPT Plus 额度",
   0m,
   "https://github.com/openai/codex",
   new string[] { "chatgpt-plus-codex", "chatgpt-pro-codex" }),
  new CodingCliSpec(
   "gemini-cli",
   "Google Gemini CLI",
   "Google",
   CliCatTerminal,
   CliSourceNpm,
   "https://registry.npmjs.org/@google/gemini-cli/latest",
   "npm install -g @google/gemini-cli",
   true, true, true,
   "Google 账号免费直登（最高 60 次/分、1000 次/日），亦支持 Gemini API Key 与自定义 BaseURL",
   0m,
   "https://github.com/google-gemini/gemini-cli",
   new string[0]),
  new CodingCliSpec(
   "opencode-cli",
   "OpenCode CLI",
   "SST / Anomaly",
   CliCatTerminal,
   CliSourceNpm,
   "https://registry.npmjs.org/opencode-ai/latest",
   "npm install -g opencode-ai",
   true, true, true,
   "MIT 开源终端 Agent，内置免费体验模型并原生兼容 75+ 模型商、中转站与 Ollama",
   0m,
   "https://github.com/anomalyco/opencode",
   new string[] { "zhipu-glm-coding" }),
  new CodingCliSpec(
   "cline",
   "Cline",
   "Cline Bot",
   CliCatIdeExt,
   CliSourceGitHubAtom,
   "https://github.com/cline/cline/releases.atom",
   "code --install-extension saoudrizwan.claude-dev",
   true, true, true,
   "开源 VS Code 插件本体免费，支持任意 OpenAI/Anthropic 中转、OpenRouter 免费模型与 Ollama",
   0m,
   "https://github.com/cline/cline",
   new string[] { "zhipu-glm-coding" }),
  new CodingCliSpec(
   "roo-code",
   "Roo Code",
   "Roo Veterinary",
   CliCatIdeExt,
   CliSourceGitHubAtom,
   "https://github.com/RooVetGit/Roo-Code/releases.atom",
   "code --install-extension RooVeterinaryInc.roo-cline",
   true, true, true,
   "多角色开源 Agent 插件（Architect/Code/Debug），零订阅费自由接入全平台中转与本地模型",
   0m,
   "https://github.com/RooVetGit/Roo-Code",
   new string[] { "zhipu-glm-coding" }),
  new CodingCliSpec(
   "kilo-code",
   "Kilo Code",
   "Kilo Org",
   CliCatIdeExt,
   CliSourceGitHubAtom,
   "https://github.com/Kilo-Org/kilocode/releases.atom",
   "code --install-extension kilocode.kilo-code",
   true, true, true,
   "开源融合 Cline 与 Roo 特性，支持免费新手体验金与 100% 自定义中转 BYOK / 本地推理",
   0m,
   "https://github.com/Kilo-Org/kilocode",
   new string[] { "zhipu-glm-coding" }),
  new CodingCliSpec(
   "continue-dev",
   "Continue.dev",
   "Continue",
   CliCatIdeExt,
   CliSourceGitHubAtom,
   "https://github.com/continuedev/continue/releases.atom",
   "code --install-extension Continue.continue",
   true, true, true,
   "开源补全 + Chat + Agent 扩展，支持 VS Code / JetBrains，无缝接 Ollama 与任意中转 API",
   0m,
   "https://github.com/continuedev/continue",
   new string[0]),
  new CodingCliSpec(
   "aider",
   "Aider",
   "Aider AI",
   CliCatTerminal,
   CliSourceGitHubAtom,
   "https://github.com/Aider-AI/aider/releases.atom",
   "uv tool install aider-chat",
   true, false, true,
   "经典 Git 感知终端结对编程 CLI，本体完全免费，兼容 DeepSeek/OpenRouter 免费模型与 Ollama",
   0m,
   "https://github.com/Aider-AI/aider",
   new string[0]),
  new CodingCliSpec(
   "block-goose",
   "Block Goose",
   "Block",
   CliCatAutoSwe,
   CliSourceGitHubAtom,
   "https://github.com/block/goose/releases.atom",
   "pipx install goose-ai",
   true, true, true,
   "MCP 原生自主工程 Agent，桌面端与 CLI 全开源免订阅，可直连任意兼容中转或本地模型",
   0m,
   "https://github.com/block/goose",
   new string[0]),
  new CodingCliSpec(
   "openhands",
   "OpenHands",
   "All Hands AI",
   CliCatAutoSwe,
   CliSourceGitHubAtom,
   "https://github.com/All-Hands-AI/OpenHands/releases.atom",
   "docker pull docker.all-hands.dev/all-hands-ai/openhands:latest",
   true, true, true,
   "开源 Docker 沙盒自主 SWE Agent，本地自托管零平台费，按需接入中转站或本地算力接口",
   0m,
   "https://github.com/All-Hands-AI/OpenHands",
   new string[0]),
  new CodingCliSpec(
   "zed-ai",
   "Zed AI Editor",
   "Zed Industries",
   CliCatIdeExt,
   CliSourceGitHubAtom,
   "https://github.com/zed-industries/zed/releases.atom",
   "winget install ZedIndustries.Zed",
   true, true, true,
   "Rust 极速开源编辑器本体免费，内置 Agent 面板与免费基础额度，支持全量 BYOK 中转与 Ollama",
   0m,
   "https://github.com/zed-industries/zed",
   new string[] { "github-copilot-pro" })
 };

 static string CliCleanText(string value, int maxLen) {
  if (string.IsNullOrWhiteSpace(value)) return "";
  string cleaned;
  try {
   cleaned = cliControlCharRegex.Replace(value, " ").Trim();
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

 static decimal CliRoundClean(decimal value, int decimals) {
  decimal rounded = Math.Round(value, decimals, MidpointRounding.AwayFromZero);
  if (rounded == 0m) return 0m;
  string fmt = decimals <= 2 ? "0.##" : "0.####";
  decimal clean;
  if (decimal.TryParse(rounded.ToString(fmt, CultureInfo.InvariantCulture), NumberStyles.Number, CultureInfo.InvariantCulture, out clean)) {
   return clean;
  }
  return rounded;
 }

 static bool CliTryParseDecimal(object raw, out decimal value) {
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

 static string CliGetDictString(Dictionary<string, object> dict, string key) {
  object obj;
  if (dict == null || !dict.TryGetValue(key, out obj) || obj == null) return "";
  return Convert.ToString(obj, CultureInfo.InvariantCulture) ?? "";
 }

 static string CliSanitizeHttpsUrl(string rawUrl) {
  if (string.IsNullOrWhiteSpace(rawUrl)) return "";
  Uri parsed;
  if (Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out parsed) && IsSafeHttpsUri(parsed)) {
   return parsed.AbsoluteUri;
  }
  return "";
 }

 static string CliNormalizeIsoTimestamp(string raw) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  DateTimeOffset dt;
  if (DateTimeOffset.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt)) {
   return dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  }
  return "";
 }

 static bool CliTryReadUsdCnyFromFxFile(string path, out decimal rate) {
  rate = 0m;
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
  try {
   string raw = ReadTextReadOnlyShared(path);
   if (!IsLikelyValidJson(raw)) return false;
   var root = Codec().DeserializeObject(raw) as Dictionary<string, object>;
   if (root == null) return false;

   object topObj;
   decimal parsed;
   if (root.TryGetValue("usd_cny", out topObj) && CliTryParseDecimal(topObj, out parsed)) {
    if (parsed >= CodingCliMinUsdCny && parsed <= CodingCliMaxUsdCny) {
     rate = CliRoundClean(parsed, 4);
     return true;
    }
   }

   object currenciesObj;
   if (root.TryGetValue("currencies", out currenciesObj)) {
    var list = currenciesObj as IList;
    if (list != null) {
     for (int i = 0; i < list.Count; i++) {
      var cur = list[i] as Dictionary<string, object>;
      if (cur == null) continue;
      if (!string.Equals(CliGetDictString(cur, "code").Trim(), "USD", StringComparison.OrdinalIgnoreCase)) continue;
      object cnyObj;
      if (cur.TryGetValue("cny_per_unit", out cnyObj) && CliTryParseDecimal(cnyObj, out parsed)) {
       if (parsed >= CodingCliMinUsdCny && parsed <= CodingCliMaxUsdCny) {
        rate = CliRoundClean(parsed, 4);
        return true;
       }
      }
      object upcObj;
      decimal upc;
      if (cur.TryGetValue("units_per_cny", out upcObj) && CliTryParseDecimal(upcObj, out upc) && upc > 0.05m) {
       decimal inv = 1m / upc;
       if (inv >= CodingCliMinUsdCny && inv <= CodingCliMaxUsdCny) {
        rate = CliRoundClean(inv, 4);
        return true;
       }
      }
     }
    }
   }
  } catch (Exception) { }
  return false;
 }

 static bool CliTryReadUsdCnyFromHead(string path, out decimal rate) {
  rate = 0m;
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
  try {
   string head;
   using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
   using (var sr = new StreamReader(fs, Encoding.UTF8)) {
    char[] buf = new char[1024];
    int n = sr.Read(buf, 0, buf.Length);
    head = new string(buf, 0, n);
   }
   try {
    var m = cliUsdCnyHeadRegex.Match(head);
    decimal parsed;
    if (m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)) {
     if (parsed >= CodingCliMinUsdCny && parsed <= CodingCliMaxUsdCny) {
      rate = CliRoundClean(parsed, 4);
      return true;
     }
    }
   } catch (RegexMatchTimeoutException) { }
  } catch (Exception) { }
  return false;
 }

 internal static decimal ReadCodingCliUsdCny(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return CodingCliFallbackUsdCny;
  decimal rate;
  if (CliTryReadUsdCnyFromFxFile(Path.Combine(cacheDir, "live-fx-payment.json"), out rate)) {
   return rate;
  }
  if (CliTryReadUsdCnyFromHead(Path.Combine(cacheDir, "live-sms-prices.json"), out rate)) {
   return rate;
  }
  return CodingCliFallbackUsdCny;
 }

 internal static string ParseNpmLatestVersion(string jsonRaw) {
  if (string.IsNullOrWhiteSpace(jsonRaw) || !IsLikelyValidJson(jsonRaw)) return "";
  try {
   var root = Codec().DeserializeObject(jsonRaw) as Dictionary<string, object>;
   if (root == null) return "";
   string ver = CliCleanText(CliGetDictString(root, "version"), 36);
   return ver;
  } catch (Exception) {
   return "";
  }
 }

 static CodingCliReleaseInfo ParseNpmLatestRelease(string jsonRaw, string fallbackUrl) {
  var result = new CodingCliReleaseInfo { Ok = false, Version = "", ReleasedAt = "", ReleaseUrl = fallbackUrl ?? "" };
  string version = ParseNpmLatestVersion(jsonRaw);
  if (string.IsNullOrEmpty(version)) return result;

  string releasedAt = "";
  try {
   var root = Codec().DeserializeObject(jsonRaw) as Dictionary<string, object>;
   if (root != null) {
    string rawTime = CliGetDictString(root, "time");
    if (string.IsNullOrEmpty(rawTime)) rawTime = CliGetDictString(root, "published_at");
    if (!string.IsNullOrEmpty(rawTime)) {
     releasedAt = CliNormalizeIsoTimestamp(rawTime);
    }
   }
  } catch (Exception) { }

  result.Ok = true;
  result.Version = version;
  result.ReleasedAt = releasedAt;
  result.ReleaseUrl = CliSanitizeHttpsUrl(fallbackUrl);
  return result;
 }

 static bool IsCliRollingTag(string tag) {
  if (string.IsNullOrWhiteSpace(tag)) return true;
  try {
   return cliRollingTagRegex.IsMatch(tag.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static bool IsCliPreReleaseTag(string tag) {
  if (string.IsNullOrWhiteSpace(tag)) return false;
  try {
   return cliPreReleaseTagRegex.IsMatch(tag.Trim());
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static bool HasCliVersionDigit(string tag) {
  if (string.IsNullOrEmpty(tag)) return false;
  for (int i = 0; i < tag.Length; i++) {
   if (char.IsDigit(tag[i])) return true;
  }
  return false;
 }

 static string ExtractCliAtomVersion(string releaseUrl, string entryId, string entryTitle) {
  if (!string.IsNullOrEmpty(releaseUrl)) {
   try {
    var m = cliReleaseTagUrlRegex.Match(releaseUrl);
    if (m.Success) {
     string rawTag = m.Groups[1].Value;
     try { rawTag = Uri.UnescapeDataString(rawTag); } catch (Exception) { }
     string cleaned = CliCleanText(rawTag, 36);
     if (!string.IsNullOrEmpty(cleaned)) return cleaned;
    }
   } catch (RegexMatchTimeoutException) { }
  }
  if (!string.IsNullOrEmpty(entryId)) {
   try {
    var m = cliAtomIdTagRegex.Match(entryId);
    if (m.Success) {
     string cleaned = CliCleanText(m.Groups[1].Value, 36);
     if (!string.IsNullOrEmpty(cleaned)) return cleaned;
    }
   } catch (RegexMatchTimeoutException) { }
  }
  return CliCleanText(entryTitle, 36);
 }

 internal static CodingCliReleaseInfo ParseGitHubAtomLatestRelease(string xmlRaw, string fallbackUrl) {
  var result = new CodingCliReleaseInfo { Ok = false, Version = "", ReleasedAt = "", ReleaseUrl = "" };
  if (string.IsNullOrWhiteSpace(xmlRaw)) return result;

  try {
   var settings = new XmlReaderSettings {
    DtdProcessing = DtdProcessing.Prohibit,
    XmlResolver = null,
    MaxCharactersInDocument = 8000000,
    IgnoreComments = true,
    IgnoreWhitespace = true
   };

   CodingCliReleaseInfo firstCandidate = null;
   CodingCliReleaseInfo versionedCandidate = null;
   CodingCliReleaseInfo stableCandidate = null;
   int entriesSeen = 0;

   using (var sr = new StringReader(xmlRaw))
   using (var reader = XmlReader.Create(sr, settings)) {
    while (reader.Read()) {
     if (reader.NodeType == XmlNodeType.Element && string.Equals(reader.LocalName, "entry", StringComparison.Ordinal)) {
      entriesSeen++;
      string title = "";
      string updated = "";
      string published = "";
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
         if (string.Equals(local, "published", StringComparison.Ordinal)) {
          published = reader.ReadElementContentAsString();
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

      string safeLink = CliSanitizeHttpsUrl(linkHref);
      if (string.IsNullOrEmpty(safeLink)) {
       safeLink = CliSanitizeHttpsUrl(fallbackUrl);
      }
      string version = ExtractCliAtomVersion(safeLink, entryId, title);
      string normDate = CliNormalizeIsoTimestamp(!string.IsNullOrEmpty(updated) ? updated : published);

      if (!string.IsNullOrEmpty(version)) {
       var cand = new CodingCliReleaseInfo {
        Ok = true,
        Version = version,
        ReleasedAt = normDate,
        ReleaseUrl = safeLink
       };
       if (firstCandidate == null) firstCandidate = cand;
       if (!IsCliRollingTag(version) && HasCliVersionDigit(version)) {
        if (versionedCandidate == null) versionedCandidate = cand;
        if (stableCandidate == null && !IsCliPreReleaseTag(version)) {
         stableCandidate = cand;
         break;
        }
       }
      }
      if (entriesSeen >= 20) break;
     }
    }
   }

   if (stableCandidate != null) return stableCandidate;
   if (versionedCandidate != null) return versionedCandidate;
   if (firstCandidate != null) return firstCandidate;
  } catch (Exception) { }

  return result;
 }

 static Dictionary<string, CodingCliPlanFloor> ParseCodingPlanFloors(string codingPlansRaw, decimal usdCny) {
  var map = new Dictionary<string, CodingCliPlanFloor>(24, StringComparer.OrdinalIgnoreCase);
  if (string.IsNullOrWhiteSpace(codingPlansRaw) || !IsLikelyValidJson(codingPlansRaw)) return map;
  try {
   var root = Codec().DeserializeObject(codingPlansRaw) as Dictionary<string, object>;
   if (root == null) return map;
   object plansObj;
   if (!root.TryGetValue("plans", out plansObj)) return map;
   var list = plansObj as IList;
   if (list == null) return map;

   for (int i = 0; i < list.Count; i++) {
    var row = list[i] as Dictionary<string, object>;
    if (row == null) continue;
    string id = CliCleanText(CliGetDictString(row, "id"), 48);
    if (string.IsNullOrEmpty(id)) continue;

    string tool = CliCleanText(CliGetDictString(row, "tool"), 32);
    string tier = CliCleanText(CliGetDictString(row, "tier"), 24);
    string mktSource = CliCleanText(CliGetDictString(row, "market_best_source"), 36);

    decimal officialCny = 0m;
    object ocObj;
    if (row.TryGetValue("official_cny_mo", out ocObj)) CliTryParseDecimal(ocObj, out officialCny);
    if (officialCny <= 0m) {
     decimal officialUsd = 0m;
     object ouObj;
     if (row.TryGetValue("official_usd_mo", out ouObj) && CliTryParseDecimal(ouObj, out officialUsd) && officialUsd > 0m) {
      officialCny = CliRoundClean(officialUsd * usdCny, 2);
     }
    }

    decimal marketCny = 0m;
    object mcObj;
    if (row.TryGetValue("market_best_cny", out mcObj)) CliTryParseDecimal(mcObj, out marketCny);

    decimal floorCny = 0m;
    bool useMarket = false;
    if (marketCny > 0m && officialCny > 0m) {
     if (marketCny < officialCny) {
      floorCny = CliRoundClean(marketCny, 2);
      useMarket = true;
     } else {
      floorCny = CliRoundClean(officialCny, 2);
     }
    } else if (marketCny > 0m) {
     floorCny = CliRoundClean(marketCny, 2);
     useMarket = true;
    } else if (officialCny > 0m) {
     floorCny = CliRoundClean(officialCny, 2);
    }

    if (floorCny <= 0m) continue;

    string baseTitle = string.IsNullOrEmpty(tier) ? tool : (tool + " " + tier);
    string label = useMarket
     ? (baseTitle + (string.IsNullOrEmpty(mktSource) ? " · 11站底价" : (" · " + mktSource)))
     : (baseTitle + " · 官订月付");

    map[id] = new CodingCliPlanFloor {
     Id = id,
     Tool = tool,
     Tier = tier,
     FloorCny = floorCny,
     Label = CliCleanText(label, 52)
    };
   }
  } catch (Exception) {
   map.Clear();
  }
  return map;
 }

 static CodingCliPlanFloor MatchBestPlanFloor(CodingCliSpec spec, Dictionary<string, CodingCliPlanFloor> planMap) {
  if (spec == null || spec.MatchedPlanIds == null || spec.MatchedPlanIds.Length == 0 || planMap == null || planMap.Count == 0) {
   return null;
  }
  CodingCliPlanFloor best = null;
  for (int i = 0; i < spec.MatchedPlanIds.Length; i++) {
   CodingCliPlanFloor cand;
   if (!planMap.TryGetValue(spec.MatchedPlanIds[i], out cand) || cand == null || cand.FloorCny <= 0m) continue;
   if (best == null || cand.FloorCny < best.FloorCny) {
    best = cand;
   }
  }
  return best;
 }

 static Dictionary<string, CodingCliReleaseInfo> ParseExistingCodingCliCache(string existingRaw) {
  var map = new Dictionary<string, CodingCliReleaseInfo>(24, StringComparer.OrdinalIgnoreCase);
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
    string id = CliCleanText(CliGetDictString(row, "id"), 40);
    if (string.IsNullOrEmpty(id)) continue;
    string ver = CliCleanText(CliGetDictString(row, "latest_version"), 36);
    string relAt = CliNormalizeIsoTimestamp(CliGetDictString(row, "released_at"));
    string url = CliSanitizeHttpsUrl(CliGetDictString(row, "url"));
    if (!string.IsNullOrEmpty(ver) || !string.IsNullOrEmpty(relAt)) {
     map[id] = new CodingCliReleaseInfo {
      Ok = false,
      Version = ver,
      ReleasedAt = relAt,
      ReleaseUrl = url
     };
    }
   }
  } catch (Exception) {
   map.Clear();
  }
  return map;
 }

 internal static string BuildCodingCliRadarJson(
  Dictionary<string, CodingCliReleaseInfo> liveReleases,
  string codingPlansRaw,
  string existingCacheRaw,
  decimal usdCny) {
  decimal safeFx = (usdCny >= CodingCliMinUsdCny && usdCny <= CodingCliMaxUsdCny)
   ? CliRoundClean(usdCny, 4)
   : CodingCliFallbackUsdCny;

  int okCount = 0;
  if (liveReleases != null) {
   for (int i = 0; i < codingCliSpecs.Length; i++) {
    CodingCliReleaseInfo info;
    if (liveReleases.TryGetValue(codingCliSpecs[i].Id, out info) && info != null && info.Ok && !string.IsNullOrEmpty(info.Version)) {
     okCount++;
    }
   }
  }

  // All-12 failure returns null without overwriting any valid cache.
  if (okCount == 0) {
   return null;
  }

  var priorMap = ParseExistingCodingCliCache(existingCacheRaw);
  var planMap = ParseCodingPlanFloors(codingPlansRaw, safeFx);

  var items = new List<CodingCliItem>(codingCliSpecs.Length);
  int terminalCount = 0;
  int ideCount = 0;
  int autoSweCount = 0;
  int byokCount = 0;
  int mcpCount = 0;
  int osCount = 0;
  int freeCount = 0;

  for (int i = 0; i < codingCliSpecs.Length; i++) {
   var spec = codingCliSpecs[i];
   CodingCliReleaseInfo live = null;
   if (liveReleases != null) liveReleases.TryGetValue(spec.Id, out live);
   CodingCliReleaseInfo prior = null;
   priorMap.TryGetValue(spec.Id, out prior);

   bool liveOk = live != null && live.Ok && !string.IsNullOrEmpty(live.Version);
   string latestVer = "";
   string releasedAt = "";
   string safeUrl = CliSanitizeHttpsUrl(spec.OfficialUrl);

   if (liveOk) {
    latestVer = CliCleanText(live.Version, 36);
    releasedAt = CliNormalizeIsoTimestamp(live.ReleasedAt);
    string candUrl = CliSanitizeHttpsUrl(live.ReleaseUrl);
    if (!string.IsNullOrEmpty(candUrl)) safeUrl = candUrl;
   } else if (prior != null) {
    latestVer = CliCleanText(prior.Version, 36);
    releasedAt = CliNormalizeIsoTimestamp(prior.ReleasedAt);
    string candUrl = CliSanitizeHttpsUrl(prior.ReleaseUrl);
    if (!string.IsNullOrEmpty(candUrl)) safeUrl = candUrl;
   }

   var matchedPlan = MatchBestPlanFloor(spec, planMap);
   decimal? matchedPlanCny = matchedPlan != null ? (decimal?)matchedPlan.FloorCny : null;
   string matchedPlanLabel = matchedPlan != null ? matchedPlan.Label : "";

   if (string.Equals(spec.Category, CliCatTerminal, StringComparison.Ordinal)) terminalCount++;
   else if (string.Equals(spec.Category, CliCatIdeExt, StringComparison.Ordinal)) ideCount++;
   else if (string.Equals(spec.Category, CliCatAutoSwe, StringComparison.Ordinal)) autoSweCount++;

   if (spec.SupportsByok) byokCount++;
   if (spec.SupportsMcp) mcpCount++;
   if (spec.OpenSource) osCount++;
   if (spec.LowestMonthlyCny <= 0m) freeCount++;

   items.Add(new CodingCliItem {
    id = spec.Id,
    name = spec.Name,
    vendor = spec.Vendor,
    category = spec.Category,
    source_type = spec.SourceType,
    latest_version = latestVer,
    released_at = releasedAt,
    install_cmd = spec.InstallCmd,
    supports_byok = spec.SupportsByok,
    supports_mcp = spec.SupportsMcp,
    open_source = spec.OpenSource,
    free_tier_note = spec.FreeTierNote,
    lowest_monthly_cny = CliRoundClean(spec.LowestMonthlyCny, 2),
    matched_plan_cny = matchedPlanCny,
    matched_plan_label = matchedPlanLabel,
    url = safeUrl,
    live_ok = liveOk
   });
  }

  var payload = new CodingCliRadarPayload {
   updated_at = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
   usd_cny = safeFx,
   summary = new CodingCliRadarSummary {
    total = items.Count,
    ok_count = okCount,
    terminal_cli_count = terminalCount,
    ide_extension_count = ideCount,
    autonomous_swe_count = autoSweCount,
    byok_count = byokCount,
    mcp_count = mcpCount,
    open_source_count = osCount,
    free_usable_count = freeCount
   },
   items = items
  };

  var utf8NoBom = new UTF8Encoding(false);
  string serialized = Codec().Serialize(payload);

  if (utf8NoBom.GetByteCount(serialized) > CodingCliMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].free_tier_note = CliCleanText(payload.items[i].free_tier_note, 42);
    payload.items[i].matched_plan_label = CliCleanText(payload.items[i].matched_plan_label, 28);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > CodingCliMaxPayloadBytes) {
   for (int i = 0; i < payload.items.Count; i++) {
    payload.items[i].free_tier_note = CliCleanText(payload.items[i].free_tier_note, 24);
    payload.items[i].matched_plan_label = CliCleanText(payload.items[i].matched_plan_label, 18);
   }
   serialized = Codec().Serialize(payload);
  }

  if (utf8NoBom.GetByteCount(serialized) > CodingCliMaxPayloadBytes) {
   return null;
  }

  return serialized;
 }

 static async Task<string> ReadCodingCliBoundedStringAsync(HttpResponseMessage resp, int maxBytes, CancellationToken ct) {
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

 static async Task<string> FetchCodingCliEndpointAsync(HttpClient primary, HttpClient fallback, string url, string accept) {
  try {
   Uri parsedUri;
   if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
    return null;
   }
   using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(CodingCliSourceTimeoutSeconds))) {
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
        attemptCts.CancelAfter(TimeSpan.FromSeconds(CodingCliPrimaryAttemptSeconds));
       }
       using (var resp = await SendWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, null, accept, attemptCts.Token)) {
        if (!resp.IsSuccessStatusCode) {
         if (hasFallback) continue;
         return null;
        }
        return await ReadCodingCliBoundedStringAsync(resp, CodingCliMaxResponseBytes, attemptCts.Token);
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

 static string ReadCodingCliOptionalFile(string path) {
  if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
  try {
   string content = ReadTextReadOnlyShared(path);
   return IsLikelyValidJson(content) ? content : null;
  } catch (Exception) {
   return null;
  }
 }

 internal static async Task<string> BuildCodingCliRadarJsonAsync(HttpClient primary, HttpClient fallback, string cacheDir) {
  string existingRaw = null;
  string codingPlansRaw = null;
  if (!string.IsNullOrEmpty(cacheDir)) {
   existingRaw = ReadCodingCliOptionalFile(Path.Combine(cacheDir, "live-coding-clis.json"));
   codingPlansRaw = ReadCodingCliOptionalFile(Path.Combine(cacheDir, "live-coding-plans.json"));
  }
  decimal usdCny = ReadCodingCliUsdCny(cacheDir);

  var liveReleases = new Dictionary<string, CodingCliReleaseInfo>(codingCliSpecs.Length, StringComparer.OrdinalIgnoreCase);
  var relLock = new object();

  using (var gate = new SemaphoreSlim(CodingCliConcurrency, CodingCliConcurrency)) {
   var tasks = new List<Task>(codingCliSpecs.Length);
   for (int i = 0; i < codingCliSpecs.Length; i++) {
    var spec = codingCliSpecs[i];
    tasks.Add(RunThrottledAsync(gate, async () => {
     string accept = string.Equals(spec.SourceType, CliSourceNpm, StringComparison.Ordinal)
      ? "application/json,text/plain;q=0.8,*/*;q=0.5"
      : "application/atom+xml,application/xml,text/xml;q=0.9,*/*;q=0.8";
     string body = await FetchCodingCliEndpointAsync(primary, fallback, spec.EndpointUrl, accept);
     if (string.IsNullOrWhiteSpace(body)) return;
     CodingCliReleaseInfo parsed;
     if (string.Equals(spec.SourceType, CliSourceNpm, StringComparison.Ordinal)) {
      parsed = await Task.Run(() => ParseNpmLatestRelease(body, spec.OfficialUrl));
     } else {
      parsed = await Task.Run(() => ParseGitHubAtomLatestRelease(body, spec.OfficialUrl));
     }
     if (parsed != null && parsed.Ok && !string.IsNullOrEmpty(parsed.Version)) {
      lock (relLock) {
       liveReleases[spec.Id] = parsed;
      }
     }
    }));
   }
   await Task.WhenAll(tasks);
  }

  return await Task.Run(() => BuildCodingCliRadarJson(liveReleases, codingPlansRaw, existingRaw, usdCny));
 }

 internal static void SaveCodingCliRadarCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid coding CLI radar cache payload");
  }
  var utf8NoBom = new UTF8Encoding(false);
  int byteCount = utf8NoBom.GetByteCount(payload);
  if (byteCount > CodingCliMaxPayloadBytes) {
   throw new InvalidDataException("Coding CLI radar cache exceeds 24 KB limit: " + byteCount.ToString(CultureInfo.InvariantCulture));
  }
  Directory.CreateDirectory(cacheDir);
  string livePath = Path.Combine(cacheDir, "live-coding-clis.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncCodingCliRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-coding-clis.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, CodingCliRadarTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["coding-clis.jsonState"] = "ok";
    data["coding-clis.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm");
   }
   return;
  }

  try {
   string payload = await BuildCodingCliRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   var utf8NoBom = new UTF8Encoding(false);
   if (!IsLikelyValidJson(payload) || utf8NoBom.GetByteCount(payload) > CodingCliMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["coding-clis.jsonState"] = "error"; }
    }
    return;
   }
   SaveLiveCache("coding-clis.json", payload);
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["coding-clis.jsonState"] = "error"; }
   }
  }
 }
}
