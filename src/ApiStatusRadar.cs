using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

partial class PriceMemoLive {
 internal static readonly TimeSpan ApiStatusRadarTtl = TimeSpan.FromMinutes(15);

 const int ApiStatusMaxConcurrency = 4;
 const int ApiStatusSourceTimeoutSeconds = 8;
 const int ApiStatusPrimaryAttemptTimeoutSeconds = 5;
 const int ApiStatusMaxResponseBytes = 120 * 1024;
 const int ApiStatusMaxPayloadBytes = 24 * 1024;
 const int ApiStatusMaxComponentsPerProvider = 5;
 const int ApiStatusMaxIncidentsPerProvider = 2;
 const int ApiStatusMaxDescriptionLength = 120;
 const int ApiStatusMaxComponentNameLength = 64;
 const int ApiStatusMaxIncidentTitleLength = 140;

 static readonly TimeSpan asrRegexTimeout = TimeSpan.FromMilliseconds(500);
 static readonly Regex asrWhitespaceRegex = new Regex(@"\s+", RegexOptions.Compiled, asrRegexTimeout);
 static readonly Regex asrHtmlPrefixRegex = new Regex(@"\A[\uFEFF\s]*(?:<!DOCTYPE\b|<html\b)", RegexOptions.Compiled | RegexOptions.IgnoreCase, asrRegexTimeout);
 static readonly Regex asrControlCharRegex = new Regex(@"[\x00-\x08\x0B\x0C\x0E-\x1F\x7F]", RegexOptions.Compiled, asrRegexTimeout);
 static readonly Regex asrGithubFillerCompRegex = new Regex(@"\Avisit\s+.*\bfor\s+more\s+information\b", RegexOptions.Compiled | RegexOptions.IgnoreCase, asrRegexTimeout);

 public sealed class ApiStatusOverall {
  public int total { get; set; }
  public int ok_count { get; set; }
  public int degraded_count { get; set; }
  public int incident_count { get; set; }
 }

 public sealed class ApiStatusComponentItem {
  public string name { get; set; }
  public string status { get; set; }
  public bool ok { get; set; }
 }

 public sealed class ApiStatusIncidentItem {
  public string title { get; set; }
  public string impact { get; set; }
  public string status { get; set; }
  public string updated_at { get; set; }
  public string url { get; set; }
 }

 public sealed class ApiStatusProviderItem {
  public string id { get; set; }
  public string name { get; set; }
  public string category { get; set; }
  public string indicator { get; set; }
  public string level { get; set; }
  public string label_cn { get; set; }
  public string description { get; set; }
  public string updated_at { get; set; }
  public string url { get; set; }
  public List<ApiStatusComponentItem> components { get; set; }
  public List<ApiStatusIncidentItem> incidents { get; set; }
 }

 public sealed class ApiStatusRadarPayload {
  public string updated_at { get; set; }
  public ApiStatusOverall overall { get; set; }
  public List<ApiStatusProviderItem> providers { get; set; }
 }

 sealed class ApiStatusProviderSpec {
  public string Id;
  public string Name;
  public string Category;
  public string SummaryUrl;
  public string IncidentsUrl;
  public string PageUrl;
  public string[] PriorityComponents;

  public ApiStatusProviderSpec(
   string id,
   string name,
   string category,
   string summaryUrl,
   string incidentsUrl,
   string pageUrl,
   string[] priorityComponents) {
   Id = id;
   Name = name;
   Category = category;
   SummaryUrl = summaryUrl;
   IncidentsUrl = incidentsUrl;
   PageUrl = pageUrl;
   PriorityComponents = priorityComponents;
  }
 }

 sealed class ApiStatusRawComponent {
  public string Name;
  public string Status;
  public bool Ok;
  public bool IsGroup;
  public int Order;
 }

 static readonly ApiStatusProviderSpec[] asrProviderSpecs = {
  new ApiStatusProviderSpec(
   "openai",
   "OpenAI",
   "LLM / Chat",
   "https://status.openai.com/api/v2/summary.json",
   null,
   "https://status.openai.com/",
   new string[] { "ChatGPT", "API", "Codex", "Responses", "Chat Completions" }),
  new ApiStatusProviderSpec(
   "anthropic",
   "Anthropic (Claude)",
   "LLM / Chat",
   "https://status.anthropic.com/api/v2/summary.json",
   null,
   "https://status.anthropic.com/",
   new string[] { "claude.ai", "api.anthropic.com", "Claude Code", "Claude Console", "Claude Platform" }),
  new ApiStatusProviderSpec(
   "cursor",
   "Cursor",
   "AI IDE / Coding",
   "https://status.cursor.com/api/v2/summary.json",
   null,
   "https://status.cursor.com/",
   new string[] { "IDE", "cursor.com", "Cloud Agents", "Terminal UI", "Third-party Model Providers" }),
  new ApiStatusProviderSpec(
   "github",
   "GitHub & Copilot",
   "Dev / Coding",
   "https://www.githubstatus.com/api/v2/summary.json",
   null,
   "https://www.githubstatus.com/",
   new string[] { "Copilot", "Actions", "API Requests", "Git Operations", "Pull Requests" }),
  new ApiStatusProviderSpec(
   "groq",
   "GroqCloud",
   "AI Inference",
   "https://groqstatus.com/api/v2/summary.json",
   null,
   "https://groqstatus.com/",
   new string[] { "API", "Website", "llama-3.3-70b-versatile", "llama-3.1-8b-instant", "whisper-large-v3" }),
  new ApiStatusProviderSpec(
   "fireworks",
   "Fireworks AI",
   "AI Inference",
   "https://status.fireworks.ai/api/v2/summary.json",
   null,
   "https://status.fireworks.ai/",
   new string[] { "API", "DeepSeek", "Qwen", "Kimi", "GLM" }),
  new ApiStatusProviderSpec(
   "cloudflare",
   "Cloudflare",
   "Edge / Infra",
   "https://www.cloudflarestatus.com/api/v2/status.json",
   "https://www.cloudflarestatus.com/api/v2/incidents/unresolved.json",
   "https://www.cloudflarestatus.com/",
   null),
  new ApiStatusProviderSpec(
   "vercel",
   "Vercel",
   "Cloud / Deploy",
   "https://www.vercel-status.com/api/v2/summary.json",
   null,
   "https://www.vercel-status.com/",
   new string[] { "AI Gateway", "API", "Functions", "Builds", "Dashboard" }),
  new ApiStatusProviderSpec(
   "supabase",
   "Supabase",
   "Backend / DB",
   "https://status.supabase.com/api/v2/summary.json",
   null,
   "https://status.supabase.com/",
   new string[] { "Auth", "Dashboard", "Realtime", "Logging & Observability", "Billing & Payments" })
 };

 static bool AsrRegexIsMatch(Regex regex, string input) {
  if (regex == null || string.IsNullOrEmpty(input)) return false;
  try {
   return regex.IsMatch(input);
  } catch (RegexMatchTimeoutException) {
   return false;
  }
 }

 static string AsrCleanText(string raw, int maxLen) {
  if (string.IsNullOrWhiteSpace(raw)) return "";
  string s = raw;
  try {
   s = asrControlCharRegex.Replace(s, " ");
  } catch (RegexMatchTimeoutException) { }
  try {
   s = asrWhitespaceRegex.Replace(s, " ");
  } catch (RegexMatchTimeoutException) { }
  s = s.Trim();
  if (maxLen > 0 && s.Length > maxLen) {
   int cut = maxLen;
   if (cut > 0 && char.IsHighSurrogate(s[cut - 1])) cut--;
   s = s.Substring(0, cut).TrimEnd();
  }
  return s;
 }

 static string AsrGetString(Dictionary<string, object> dict, string key) {
  object val;
  if (dict == null || !dict.TryGetValue(key, out val) || val == null) return "";
  return Convert.ToString(val, CultureInfo.InvariantCulture) ?? "";
 }

 static bool AsrGetBool(Dictionary<string, object> dict, string key, bool fallback) {
  object val;
  if (dict == null || !dict.TryGetValue(key, out val) || val == null) return fallback;
  if (val is bool) return (bool)val;
  string s = Convert.ToString(val, CultureInfo.InvariantCulture);
  if (string.IsNullOrWhiteSpace(s)) return fallback;
  s = s.Trim();
  if (string.Equals(s, "true", StringComparison.OrdinalIgnoreCase) || s == "1") return true;
  if (string.Equals(s, "false", StringComparison.OrdinalIgnoreCase) || s == "0") return false;
  return fallback;
 }

 static bool AsrTrySanitizeHttpsUrl(string rawUrl, out string safeUrl) {
  safeUrl = "";
  if (string.IsNullOrWhiteSpace(rawUrl)) return false;
  Uri u;
  if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out u)) return false;
  if (!IsSafeHttpsUri(u)) return false;
  safeUrl = u.AbsoluteUri;
  return true;
 }

 static string AsrNormalizeIsoTimestamp(string raw) {
  string cleaned = AsrCleanText(raw, 48);
  if (string.IsNullOrEmpty(cleaned)) return "";
  DateTimeOffset dto;
  if (DateTimeOffset.TryParse(
   cleaned,
   CultureInfo.InvariantCulture,
   DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
   out dto)) {
   return dto.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
  }
  return cleaned;
 }

 static bool AsrIsAcceptableStatusJson(string raw) {
  if (string.IsNullOrWhiteSpace(raw)) return false;
  if (Utf8NoBom.GetByteCount(raw) > ApiStatusMaxResponseBytes) return false;
  if (AsrRegexIsMatch(asrHtmlPrefixRegex, raw)) return false;

  int start = 0;
  int end = raw.Length - 1;
  while (start <= end && (char.IsWhiteSpace(raw[start]) || raw[start] == '\uFEFF')) start++;
  while (end >= start && char.IsWhiteSpace(raw[end])) end--;
  if (end <= start) return false;
  if (raw[start] != '{' || raw[end] != '}') return false;
  return IsLikelyValidJson(raw);
 }

 static bool AsrMapIndicator(string rawIndicator, out string canonicalIndicator, out string level, out string labelCn) {
  canonicalIndicator = "";
  level = "";
  labelCn = "";
  string norm = AsrCleanText(rawIndicator, 32).ToLowerInvariant();
  if (norm == "none" || norm == "operational") {
   canonicalIndicator = "none";
   level = "ok";
   labelCn = "正常在线";
   return true;
  }
  if (norm == "minor" || norm == "degraded_performance" || norm == "partial_outage") {
   canonicalIndicator = "minor";
   level = "warn";
   labelCn = "局部波动";
   return true;
  }
  if (norm == "major" || norm == "major_outage") {
   canonicalIndicator = "major";
   level = "err";
   labelCn = "服务故障";
   return true;
  }
  if (norm == "critical") {
   canonicalIndicator = "critical";
   level = "err";
   labelCn = "服务故障";
   return true;
  }
  if (norm == "maintenance" || norm == "under_maintenance") {
   canonicalIndicator = "maintenance";
   level = "warn";
   labelCn = "维护中";
   return true;
  }
  return false;
 }

 static string AsrDefaultDescriptionForIndicator(string indicator) {
  if (indicator == "none") return "All Systems Operational";
  if (indicator == "minor") return "Minor Service Outage";
  if (indicator == "major") return "Major Service Outage";
  if (indicator == "critical") return "Critical Service Outage";
  if (indicator == "maintenance") return "Service Under Maintenance";
  return "Status Available";
 }

 static int AsrGetComponentSeverityRank(string status) {
  string s = (status ?? "").Trim().ToLowerInvariant();
  if (s == "major_outage") return 4;
  if (s == "partial_outage") return 3;
  if (s == "degraded_performance") return 2;
  if (s == "under_maintenance") return 1;
  return 0;
 }

 static int AsrGetIncidentImpactRank(string impact) {
  string s = (impact ?? "").Trim().ToLowerInvariant();
  if (s == "critical") return 4;
  if (s == "major") return 3;
  if (s == "minor") return 2;
  if (s == "maintenance") return 1;
  return 0;
 }

 static bool AsrIsResolvedIncidentStatus(string status) {
  string s = (status ?? "").Trim().ToLowerInvariant();
  return s == "resolved" || s == "postmortem" || s == "completed";
 }

 static void AsrAddComponentCandidate(
  Dictionary<string, ApiStatusRawComponent> byName,
  List<ApiStatusRawComponent> ordered,
  string rawName,
  string rawStatus,
  bool isGroup,
  bool onlyShowIfDegraded) {
  string name = AsrCleanText(rawName, ApiStatusMaxComponentNameLength);
  if (string.IsNullOrEmpty(name)) return;
  if (AsrRegexIsMatch(asrGithubFillerCompRegex, name)) return;

  string status = AsrCleanText(rawStatus, 32).ToLowerInvariant();
  if (string.IsNullOrEmpty(status)) status = "operational";
  bool ok = string.Equals(status, "operational", StringComparison.OrdinalIgnoreCase);
  if (onlyShowIfDegraded && ok) return;

  ApiStatusRawComponent existing;
  if (byName.TryGetValue(name, out existing)) {
   if (AsrGetComponentSeverityRank(status) > AsrGetComponentSeverityRank(existing.Status)) {
    existing.Status = status;
    existing.Ok = ok;
   }
   if (!isGroup && existing.IsGroup) {
    existing.IsGroup = false;
   }
   return;
  }

  var item = new ApiStatusRawComponent {
   Name = name,
   Status = status,
   Ok = ok,
   IsGroup = isGroup,
   Order = ordered.Count
  };
  byName[name] = item;
  ordered.Add(item);
 }

 static List<ApiStatusComponentItem> AsrSelectComponents(
  List<ApiStatusRawComponent> allCandidates,
  string[] priorityKeywords,
  int maxCount) {
  var result = new List<ApiStatusComponentItem>(maxCount);
  if (allCandidates == null || allCandidates.Count == 0 || maxCount <= 0) return result;

  var pool = new List<ApiStatusRawComponent>(allCandidates.Count);
  for (int i = 0; i < allCandidates.Count; i++) {
   if (!allCandidates[i].IsGroup) pool.Add(allCandidates[i]);
  }
  if (pool.Count == 0) {
   pool.AddRange(allCandidates);
  }

  var picked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

  // 1. Always surface degraded / non-operational components first
  var degraded = new List<ApiStatusRawComponent>();
  for (int i = 0; i < pool.Count; i++) {
   if (!pool[i].Ok) degraded.Add(pool[i]);
  }
  degraded.Sort((a, b) => {
   int sev = AsrGetComponentSeverityRank(b.Status).CompareTo(AsrGetComponentSeverityRank(a.Status));
   if (sev != 0) return sev;
   return a.Order.CompareTo(b.Order);
  });
  for (int i = 0; i < degraded.Count && result.Count < maxCount; i++) {
   var c = degraded[i];
   if (picked.Add(c.Name)) {
    result.Add(new ApiStatusComponentItem { name = c.Name, status = c.Status, ok = c.Ok });
   }
  }

  // 2. Priority keywords (Exact > Prefix > Substring)
  if (priorityKeywords != null && result.Count < maxCount) {
   for (int k = 0; k < priorityKeywords.Length && result.Count < maxCount; k++) {
    string kw = (priorityKeywords[k] ?? "").Trim();
    if (string.IsNullOrEmpty(kw)) continue;

    ApiStatusRawComponent best = null;
    int bestMatchTier = 99;
    for (int i = 0; i < pool.Count; i++) {
     var cand = pool[i];
     if (picked.Contains(cand.Name)) continue;
     int tier = 99;
     if (string.Equals(cand.Name, kw, StringComparison.OrdinalIgnoreCase)) {
      tier = 0;
     } else if (cand.Name.StartsWith(kw, StringComparison.OrdinalIgnoreCase)) {
      tier = 1;
     } else if (cand.Name.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0) {
      tier = 2;
     }
     if (tier < bestMatchTier) {
      bestMatchTier = tier;
      best = cand;
      if (tier == 0) break;
     }
    }
    if (best != null && picked.Add(best.Name)) {
     result.Add(new ApiStatusComponentItem { name = best.Name, status = best.Status, ok = best.Ok });
    }
   }
  }

  // 3. Fill remaining slots in original order
  for (int i = 0; i < pool.Count && result.Count < maxCount; i++) {
   var cand = pool[i];
   if (picked.Add(cand.Name)) {
    result.Add(new ApiStatusComponentItem { name = cand.Name, status = cand.Status, ok = cand.Ok });
   }
  }

  return result;
 }

 static void AsrExtractIncidentsFromDict(
  Dictionary<string, object> root,
  string fallbackPageUrl,
  List<ApiStatusIncidentItem> targetIncidents,
  HashSet<string> seenIncidentKeys,
  Dictionary<string, ApiStatusRawComponent> fallbackCompByName,
  List<ApiStatusRawComponent> fallbackCompOrdered) {
  if (root == null) return;
  object incObj;
  if (!root.TryGetValue("incidents", out incObj)) return;
  var incList = incObj as IList;
  if (incList == null || incList.Count == 0) return;

  for (int i = 0; i < incList.Count; i++) {
   var inc = incList[i] as Dictionary<string, object>;
   if (inc == null) continue;

   string resolvedAt = AsrGetString(inc, "resolved_at").Trim();
   if (!string.IsNullOrEmpty(resolvedAt)) continue;

   string status = AsrCleanText(AsrGetString(inc, "status"), 32).ToLowerInvariant();
   if (AsrIsResolvedIncidentStatus(status)) continue;
   if (string.IsNullOrEmpty(status)) status = "investigating";

   string title = AsrCleanText(AsrGetString(inc, "name"), ApiStatusMaxIncidentTitleLength);
   if (string.IsNullOrEmpty(title)) {
    title = AsrCleanText(AsrGetString(inc, "title"), ApiStatusMaxIncidentTitleLength);
   }
   if (string.IsNullOrEmpty(title)) continue;

   string impact = AsrCleanText(AsrGetString(inc, "impact"), 24).ToLowerInvariant();
   if (string.IsNullOrEmpty(impact)) impact = "minor";

   string updatedRaw = AsrGetString(inc, "updated_at");
   if (string.IsNullOrWhiteSpace(updatedRaw)) updatedRaw = AsrGetString(inc, "started_at");
   if (string.IsNullOrWhiteSpace(updatedRaw)) updatedRaw = AsrGetString(inc, "created_at");
   string updatedAt = AsrNormalizeIsoTimestamp(updatedRaw);

   string safeUrl;
   if (!AsrTrySanitizeHttpsUrl(AsrGetString(inc, "shortlink"), out safeUrl)
    && !AsrTrySanitizeHttpsUrl(AsrGetString(inc, "url"), out safeUrl)) {
    safeUrl = fallbackPageUrl;
   }

   string dedupKey = title + "|" + safeUrl;
   if (seenIncidentKeys.Add(dedupKey)) {
    targetIncidents.Add(new ApiStatusIncidentItem {
     title = title,
     impact = impact,
     status = status,
     updated_at = updatedAt,
     url = safeUrl
    });
   }

   // Optional: capture affected components embedded in unresolved incidents (used by Cloudflare lightweight endpoint)
   if (fallbackCompByName != null && fallbackCompOrdered != null) {
    object incCompsObj;
    if (inc.TryGetValue("components", out incCompsObj)) {
     var incComps = incCompsObj as IList;
     if (incComps != null) {
      for (int j = 0; j < incComps.Count; j++) {
       var comp = incComps[j] as Dictionary<string, object>;
       if (comp == null) continue;
       AsrAddComponentCandidate(
        fallbackCompByName,
        fallbackCompOrdered,
        AsrGetString(comp, "name"),
        AsrGetString(comp, "status"),
        AsrGetBool(comp, "group", false),
        false);
      }
     }
    }
   }
  }
 }

 internal static ApiStatusProviderItem ParseStatuspageSummaryJson(
  string id,
  string name,
  string category,
  string pageUrl,
  string summaryJsonRaw) {
  return ParseStatuspageSummaryJson(id, name, category, pageUrl, summaryJsonRaw, null, null);
 }

 internal static ApiStatusProviderItem ParseStatuspageSummaryJson(
  string id,
  string name,
  string category,
  string pageUrl,
  string summaryJsonRaw,
  string incidentsJsonRaw,
  string[] priorityComponentKeywords) {
  if (!AsrIsAcceptableStatusJson(summaryJsonRaw)) return null;

  Dictionary<string, object> root;
  try {
   root = Codec().DeserializeObject(summaryJsonRaw) as Dictionary<string, object>;
  } catch (Exception) {
   return null;
  }
  if (root == null) return null;

  object statusObj;
  if (!root.TryGetValue("status", out statusObj)) return null;
  var statusDict = statusObj as Dictionary<string, object>;
  if (statusDict == null) return null;

  string indicator;
  string level;
  string labelCn;
  if (!AsrMapIndicator(AsrGetString(statusDict, "indicator"), out indicator, out level, out labelCn)) {
   return null;
  }

  string description = AsrCleanText(AsrGetString(statusDict, "description"), ApiStatusMaxDescriptionLength);
  if (string.IsNullOrEmpty(description)) {
   description = AsrDefaultDescriptionForIndicator(indicator);
  }

  Dictionary<string, object> pageDict = null;
  object pageObj;
  if (root.TryGetValue("page", out pageObj)) {
   pageDict = pageObj as Dictionary<string, object>;
  }

  string safePageUrl;
  if (!AsrTrySanitizeHttpsUrl(pageUrl, out safePageUrl)) {
   if (pageDict == null || !AsrTrySanitizeHttpsUrl(AsrGetString(pageDict, "url"), out safePageUrl)) {
    return null;
   }
  }

  string updatedAt = pageDict != null ? AsrNormalizeIsoTimestamp(AsrGetString(pageDict, "updated_at")) : "";

  var compByName = new Dictionary<string, ApiStatusRawComponent>(StringComparer.OrdinalIgnoreCase);
  var compOrdered = new List<ApiStatusRawComponent>();
  object compsObj;
  if (root.TryGetValue("components", out compsObj)) {
   var compsList = compsObj as IList;
   if (compsList != null) {
    for (int i = 0; i < compsList.Count; i++) {
     var comp = compsList[i] as Dictionary<string, object>;
     if (comp == null) continue;
     AsrAddComponentCandidate(
      compByName,
      compOrdered,
      AsrGetString(comp, "name"),
      AsrGetString(comp, "status"),
      AsrGetBool(comp, "group", false),
      AsrGetBool(comp, "only_show_if_degraded", false));
    }
   }
  }

  var incidents = new List<ApiStatusIncidentItem>();
  var seenIncidents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  var incCompByName = new Dictionary<string, ApiStatusRawComponent>(StringComparer.OrdinalIgnoreCase);
  var incCompOrdered = new List<ApiStatusRawComponent>();

  AsrExtractIncidentsFromDict(
   root,
   safePageUrl,
   incidents,
   seenIncidents,
   compOrdered.Count == 0 ? incCompByName : null,
   compOrdered.Count == 0 ? incCompOrdered : null);

  if (!string.IsNullOrWhiteSpace(incidentsJsonRaw) && AsrIsAcceptableStatusJson(incidentsJsonRaw)) {
   try {
    var incRoot = Codec().DeserializeObject(incidentsJsonRaw) as Dictionary<string, object>;
    if (incRoot != null) {
     AsrExtractIncidentsFromDict(
      incRoot,
      safePageUrl,
      incidents,
      seenIncidents,
      compOrdered.Count == 0 ? incCompByName : null,
      compOrdered.Count == 0 ? incCompOrdered : null);

     if (string.IsNullOrEmpty(updatedAt)) {
      object incPageObj;
      if (incRoot.TryGetValue("page", out incPageObj)) {
       var incPageDict = incPageObj as Dictionary<string, object>;
       if (incPageDict != null) {
        updatedAt = AsrNormalizeIsoTimestamp(AsrGetString(incPageDict, "updated_at"));
       }
      }
     }
    }
   } catch (Exception) { }
  }

  incidents.Sort((a, b) => {
   int sev = AsrGetIncidentImpactRank(b.impact).CompareTo(AsrGetIncidentImpactRank(a.impact));
   if (sev != 0) return sev;
   int dt = StringComparer.Ordinal.Compare(b.updated_at ?? "", a.updated_at ?? "");
   if (dt != 0) return dt;
   return StringComparer.OrdinalIgnoreCase.Compare(a.title ?? "", b.title ?? "");
  });
  if (incidents.Count > ApiStatusMaxIncidentsPerProvider) {
   incidents.RemoveRange(ApiStatusMaxIncidentsPerProvider, incidents.Count - ApiStatusMaxIncidentsPerProvider);
  }

  List<ApiStatusRawComponent> effectiveComps = compOrdered.Count > 0 ? compOrdered : incCompOrdered;
  var selectedComponents = AsrSelectComponents(effectiveComps, priorityComponentKeywords, ApiStatusMaxComponentsPerProvider);

  string cleanId = AsrCleanText(id, 40).ToLowerInvariant();
  if (string.IsNullOrEmpty(cleanId)) cleanId = "unknown";
  string cleanName = AsrCleanText(name, 64);
  if (string.IsNullOrEmpty(cleanName)) cleanName = cleanId;
  string cleanCategory = AsrCleanText(category, 40);
  if (string.IsNullOrEmpty(cleanCategory)) cleanCategory = "AI Service";

  return new ApiStatusProviderItem {
   id = cleanId,
   name = cleanName,
   category = cleanCategory,
   indicator = indicator,
   level = level,
   label_cn = labelCn,
   description = description,
   updated_at = updatedAt,
   url = safePageUrl,
   components = selectedComponents,
   incidents = incidents
  };
 }

 static ApiStatusProviderItem AsrSanitizeCachedProvider(ApiStatusProviderItem cached, ApiStatusProviderSpec spec) {
  if (cached == null || spec == null) return null;
  string indicator;
  string level;
  string labelCn;
  if (!AsrMapIndicator(cached.indicator, out indicator, out level, out labelCn)) {
   return null;
  }

  string safeUrl;
  if (!AsrTrySanitizeHttpsUrl(spec.PageUrl, out safeUrl)) {
   if (!AsrTrySanitizeHttpsUrl(cached.url, out safeUrl)) return null;
  }

  string description = AsrCleanText(cached.description, ApiStatusMaxDescriptionLength);
  if (string.IsNullOrEmpty(description)) description = AsrDefaultDescriptionForIndicator(indicator);

  var comps = new List<ApiStatusComponentItem>(ApiStatusMaxComponentsPerProvider);
  if (cached.components != null) {
   var seenComps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   for (int i = 0; i < cached.components.Count && comps.Count < ApiStatusMaxComponentsPerProvider; i++) {
    var c = cached.components[i];
    if (c == null) continue;
    string cname = AsrCleanText(c.name, ApiStatusMaxComponentNameLength);
    if (string.IsNullOrEmpty(cname) || !seenComps.Add(cname)) continue;
    string cstatus = AsrCleanText(c.status, 32).ToLowerInvariant();
    if (string.IsNullOrEmpty(cstatus)) cstatus = c.ok ? "operational" : "degraded_performance";
    bool cok = string.Equals(cstatus, "operational", StringComparison.OrdinalIgnoreCase);
    comps.Add(new ApiStatusComponentItem { name = cname, status = cstatus, ok = cok });
   }
  }

  var incs = new List<ApiStatusIncidentItem>(ApiStatusMaxIncidentsPerProvider);
  if (cached.incidents != null) {
   var seenIncs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   for (int i = 0; i < cached.incidents.Count && incs.Count < ApiStatusMaxIncidentsPerProvider; i++) {
    var inc = cached.incidents[i];
    if (inc == null) continue;
    string title = AsrCleanText(inc.title, ApiStatusMaxIncidentTitleLength);
    if (string.IsNullOrEmpty(title)) continue;
    string istatus = AsrCleanText(inc.status, 32).ToLowerInvariant();
    if (AsrIsResolvedIncidentStatus(istatus)) continue;
    if (string.IsNullOrEmpty(istatus)) istatus = "investigating";
    string impact = AsrCleanText(inc.impact, 24).ToLowerInvariant();
    if (string.IsNullOrEmpty(impact)) impact = "minor";
    string iurl;
    if (!AsrTrySanitizeHttpsUrl(inc.url, out iurl)) iurl = safeUrl;
    if (!seenIncs.Add(title + "|" + iurl)) continue;
    incs.Add(new ApiStatusIncidentItem {
     title = title,
     impact = impact,
     status = istatus,
     updated_at = AsrNormalizeIsoTimestamp(inc.updated_at),
     url = iurl
    });
   }
  }

  return new ApiStatusProviderItem {
   id = spec.Id,
   name = spec.Name,
   category = spec.Category,
   indicator = indicator,
   level = level,
   label_cn = labelCn,
   description = description,
   updated_at = AsrNormalizeIsoTimestamp(cached.updated_at),
   url = safeUrl,
   components = comps,
   incidents = incs
  };
 }

 static Dictionary<string, ApiStatusProviderItem> AsrParseExistingCacheProviders(string existingCacheRaw) {
  var map = new Dictionary<string, ApiStatusProviderItem>(StringComparer.OrdinalIgnoreCase);
  if (!IsLikelyValidJson(existingCacheRaw)) return map;
  try {
   var payload = Codec().Deserialize<ApiStatusRadarPayload>(existingCacheRaw);
   if (payload == null || payload.providers == null) return map;
   for (int i = 0; i < payload.providers.Count; i++) {
    var p = payload.providers[i];
    if (p == null || string.IsNullOrWhiteSpace(p.id)) continue;
    string key = p.id.Trim();
    if (!map.ContainsKey(key)) map[key] = p;
   }
  } catch (Exception) { }
  return map;
 }

 static ApiStatusOverall AsrComputeOverall(List<ApiStatusProviderItem> providers) {
  int total = providers != null ? providers.Count : 0;
  int okCount = 0;
  int degradedCount = 0;
  int incidentCount = 0;
  if (providers != null) {
   for (int i = 0; i < providers.Count; i++) {
    var p = providers[i];
    if (p == null) continue;
    if (string.Equals(p.level, "ok", StringComparison.OrdinalIgnoreCase)) {
     okCount++;
    } else {
     degradedCount++;
    }
    if (p.incidents != null) {
     incidentCount += p.incidents.Count;
    }
   }
  }
  return new ApiStatusOverall {
   total = total,
   ok_count = okCount,
   degraded_count = degradedCount,
   incident_count = incidentCount
  };
 }

 static string AsrSerializeWithinBudget(ApiStatusRadarPayload payload) {
  var codec = Codec();
  string serialized = codec.Serialize(payload);
  int bytes = Utf8NoBom.GetByteCount(serialized);
  if (bytes <= ApiStatusMaxPayloadBytes) return serialized;

  // Step 1: tighten descriptions & incident titles
  for (int i = 0; i < payload.providers.Count; i++) {
   var p = payload.providers[i];
   p.description = AsrCleanText(p.description, 64);
   if (p.incidents != null) {
    for (int j = 0; j < p.incidents.Count; j++) {
     p.incidents[j].title = AsrCleanText(p.incidents[j].title, 80);
    }
   }
  }
  serialized = codec.Serialize(payload);
  bytes = Utf8NoBom.GetByteCount(serialized);
  if (bytes <= ApiStatusMaxPayloadBytes) return serialized;

  // Step 2: progressively trim components per provider
  int[] compCaps = { 3, 2, 1, 0 };
  for (int c = 0; c < compCaps.Length && bytes > ApiStatusMaxPayloadBytes; c++) {
   int cap = compCaps[c];
   for (int i = 0; i < payload.providers.Count; i++) {
    var comps = payload.providers[i].components;
    if (comps != null && comps.Count > cap) {
     comps.RemoveRange(cap, comps.Count - cap);
    }
   }
   serialized = codec.Serialize(payload);
   bytes = Utf8NoBom.GetByteCount(serialized);
  }
  if (bytes <= ApiStatusMaxPayloadBytes) return serialized;

  // Step 3: trim incident count per provider and descriptions
  int[] incCaps = { 1, 0 };
  for (int c = 0; c < incCaps.Length && bytes > ApiStatusMaxPayloadBytes; c++) {
   int cap = incCaps[c];
   for (int i = 0; i < payload.providers.Count; i++) {
    var incs = payload.providers[i].incidents;
    if (incs != null && incs.Count > cap) {
     incs.RemoveRange(cap, incs.Count - cap);
    }
   }
   payload.overall = AsrComputeOverall(payload.providers);
   serialized = codec.Serialize(payload);
   bytes = Utf8NoBom.GetByteCount(serialized);
  }
  if (bytes <= ApiStatusMaxPayloadBytes) return serialized;

  for (int i = 0; i < payload.providers.Count; i++) {
   payload.providers[i].description = "";
  }
  serialized = codec.Serialize(payload);
  bytes = Utf8NoBom.GetByteCount(serialized);

  // Step 4: drop trailing providers only if still above strict 24 KB limit
  while (bytes > ApiStatusMaxPayloadBytes && payload.providers.Count > 1) {
   payload.providers.RemoveAt(payload.providers.Count - 1);
   payload.overall = AsrComputeOverall(payload.providers);
   serialized = codec.Serialize(payload);
   bytes = Utf8NoBom.GetByteCount(serialized);
  }
  return serialized;
 }

 internal static string BuildApiStatusRadarJson(
  IDictionary<string, string> rawSummaryByProviderId,
  string cloudflareUnresolvedIncidentsRaw,
  string existingCacheRaw) {
  return BuildApiStatusRadarJson(rawSummaryByProviderId, cloudflareUnresolvedIncidentsRaw, existingCacheRaw, DateTime.UtcNow);
 }

 internal static string BuildApiStatusRadarJson(
  IDictionary<string, string> rawSummaryByProviderId,
  string cloudflareUnresolvedIncidentsRaw,
  string existingCacheRaw,
  DateTime utcNow) {
  if (rawSummaryByProviderId == null || rawSummaryByProviderId.Count == 0) {
   return null;
  }

  string cfIncRaw = cloudflareUnresolvedIncidentsRaw;
  if (string.IsNullOrWhiteSpace(cfIncRaw)) {
   string dictCfInc;
   if (rawSummaryByProviderId.TryGetValue("cloudflare_incidents", out dictCfInc)) {
    cfIncRaw = dictCfInc;
   }
  }

  var existingById = AsrParseExistingCacheProviders(existingCacheRaw);
  var providers = new List<ApiStatusProviderItem>(asrProviderSpecs.Length);
  int liveSuccessCount = 0;

  for (int i = 0; i < asrProviderSpecs.Length; i++) {
   var spec = asrProviderSpecs[i];
   string rawSummary = null;
   rawSummaryByProviderId.TryGetValue(spec.Id, out rawSummary);

   string incRawForProvider = string.Equals(spec.Id, "cloudflare", StringComparison.OrdinalIgnoreCase)
    ? cfIncRaw
    : null;

   ApiStatusProviderItem parsed = ParseStatuspageSummaryJson(
    spec.Id,
    spec.Name,
    spec.Category,
    spec.PageUrl,
    rawSummary,
    incRawForProvider,
    spec.PriorityComponents);

   if (parsed != null) {
    providers.Add(parsed);
    liveSuccessCount++;
   } else {
    ApiStatusProviderItem cached;
    if (existingById.TryGetValue(spec.Id, out cached)) {
     var restored = AsrSanitizeCachedProvider(cached, spec);
     if (restored != null) {
      providers.Add(restored);
     }
    }
   }
  }

  // All live sources failed: return null so caller preserves existing valid cache untouched.
  if (liveSuccessCount == 0 || providers.Count == 0) {
   return null;
  }

  DateTime safeUtc = utcNow.Kind == DateTimeKind.Utc ? utcNow : utcNow.ToUniversalTime();
  var payload = new ApiStatusRadarPayload {
   updated_at = safeUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
   overall = AsrComputeOverall(providers),
   providers = providers
  };

  return AsrSerializeWithinBudget(payload);
 }

 static async Task<HttpResponseMessage> SendApiStatusGetWithSafeRedirectsAsync(
  HttpClient client,
  string url,
  CancellationToken cancellationToken) {
  Uri currentUri;
  if (!Uri.TryCreate(url, UriKind.Absolute, out currentUri) || !IsSafeHttpsUri(currentUri)) {
   throw new InvalidOperationException("Blocked unsafe API status request URI");
  }
  for (int hop = 0; hop <= MaxSafeRedirects; hop++) {
   using (var req = new HttpRequestMessage(HttpMethod.Get, currentUri)) {
    req.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);
    req.Headers.TryAddWithoutValidation("Accept", ApiAccept);
    req.Headers.TryAddWithoutValidation("Accept-Language", BrowserAcceptLanguage);
    var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    int code = (int)resp.StatusCode;
    bool isRedirect = code == 301 || code == 302 || code == 303 || code == 307 || code == 308;
    if (!isRedirect || hop == MaxSafeRedirects) {
     return resp;
    }
    Uri location = resp.Headers.Location;
    if (location == null) {
     IEnumerable<string> values;
     if (resp.Headers.TryGetValues("Location", out values)) {
      foreach (string v in values) {
       if (!string.IsNullOrWhiteSpace(v)) {
        Uri.TryCreate(v.Trim(), UriKind.RelativeOrAbsolute, out location);
        break;
       }
      }
     }
    }
    if (location == null) return resp;
    Uri nextUri;
    if (!Uri.TryCreate(currentUri, location, out nextUri)) return resp;
    if (!IsSafeHttpsUri(nextUri)) {
     resp.Dispose();
     throw new InvalidOperationException("Blocked unsafe API status redirect URI");
    }
    resp.Dispose();
    currentUri = nextUri;
   }
  }
  throw new HttpRequestException("Too many redirects");
 }

 static async Task<string> ReadBoundedUtf8BodyAsync(HttpResponseMessage resp, int maxBytes, CancellationToken cancellationToken) {
  if (resp == null || !resp.IsSuccessStatusCode || resp.Content == null) return null;

  var mediaType = resp.Content.Headers.ContentType != null ? resp.Content.Headers.ContentType.MediaType : null;
  if (!string.IsNullOrEmpty(mediaType)
   && mediaType.IndexOf("html", StringComparison.OrdinalIgnoreCase) >= 0) {
   return null;
  }

  long? contentLength = resp.Content.Headers.ContentLength;
  if (contentLength.HasValue && contentLength.Value > maxBytes) {
   return null;
  }

  using (var stream = await resp.Content.ReadAsStreamAsync())
  using (var ms = new MemoryStream()) {
   byte[] buffer = new byte[8192];
   int total = 0;
   while (true) {
    int read = await stream.ReadAsync(buffer, 0, buffer.Length, cancellationToken);
    if (read <= 0) break;
    total += read;
    if (total > maxBytes) {
     return null;
    }
    ms.Write(buffer, 0, read);
   }
   string text = Encoding.UTF8.GetString(ms.ToArray());
   return AsrIsAcceptableStatusJson(text) ? text : null;
  }
 }

 static async Task<string> FetchApiStatusEndpointWithTimeoutAsync(
  HttpClient primary,
  HttpClient fallback,
  string url,
  CancellationToken parentToken) {
  Uri parsedUri;
  if (!Uri.TryCreate(url, UriKind.Absolute, out parsedUri) || !IsSafeHttpsUri(parsedUri)) {
   return null;
  }

  var clients = (fallback != null && !ReferenceEquals(primary, fallback))
   ? new HttpClient[] { primary, fallback }
   : new HttpClient[] { primary };

  for (int i = 0; i < clients.Length; i++) {
   var client = clients[i];
   if (client == null) continue;
   bool hasFallback = (i < clients.Length - 1);
   try {
    using (var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(parentToken)) {
     if (hasFallback) {
      attemptCts.CancelAfter(TimeSpan.FromSeconds(ApiStatusPrimaryAttemptTimeoutSeconds));
     }
     using (var resp = await SendApiStatusGetWithSafeRedirectsAsync(client, parsedUri.AbsoluteUri, attemptCts.Token)) {
      if (!resp.IsSuccessStatusCode) {
       int code = (int)resp.StatusCode;
       if (hasFallback && (code == 408 || code == 429 || code >= 500)) continue;
       return null;
      }
      string body = await ReadBoundedUtf8BodyAsync(resp, ApiStatusMaxResponseBytes, attemptCts.Token);
      if (body != null) return body;
      return null;
     }
    }
   } catch (Exception ex) {
    if (parentToken.IsCancellationRequested || !hasFallback || !IsTransientTransportError(ex)) {
     return null;
    }
   }
  }
  return null;
 }

 static string ReadApiStatusCacheFileSafe(string cacheDir) {
  if (string.IsNullOrEmpty(cacheDir)) return null;
  string fullPath = Path.Combine(cacheDir, "live-api-status.json");
  try {
   if (File.Exists(fullPath)) {
    string content = File.ReadAllText(fullPath, Encoding.UTF8);
    if (IsLikelyValidJson(content)) return content;
   }
  } catch (Exception) { }
  return null;
 }

 internal static async Task<string> BuildApiStatusRadarJsonAsync(
  HttpClient primary,
  HttpClient fallback,
  string cacheDir) {
  string existingRaw = ReadApiStatusCacheFileSafe(cacheDir);
  var rawSummaries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
  string cloudflareIncRaw = null;
  var syncLock = new object();

  using (var gate = new SemaphoreSlim(ApiStatusMaxConcurrency, ApiStatusMaxConcurrency)) {
   var tasks = new List<Task>(asrProviderSpecs.Length);
   for (int i = 0; i < asrProviderSpecs.Length; i++) {
    var spec = asrProviderSpecs[i];
    tasks.Add(RunThrottledAsync(gate, async () => {
     try {
      using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(ApiStatusSourceTimeoutSeconds))) {
       if (!string.IsNullOrEmpty(spec.IncidentsUrl)) {
        var summaryTask = FetchApiStatusEndpointWithTimeoutAsync(primary, fallback, spec.SummaryUrl, cts.Token);
        var incTask = FetchApiStatusEndpointWithTimeoutAsync(primary, fallback, spec.IncidentsUrl, cts.Token);
        await Task.WhenAll(summaryTask, incTask);
        string summaryBody = summaryTask.Result;
        string incBody = incTask.Result;
        lock (syncLock) {
         if (summaryBody != null) rawSummaries[spec.Id] = summaryBody;
         if (incBody != null) cloudflareIncRaw = incBody;
        }
       } else {
        string summaryBody = await FetchApiStatusEndpointWithTimeoutAsync(primary, fallback, spec.SummaryUrl, cts.Token);
        if (summaryBody != null) {
         lock (syncLock) {
          rawSummaries[spec.Id] = summaryBody;
         }
        }
       }
      }
     } catch (Exception) { }
    }));
   }
   await Task.WhenAll(tasks);
  }

  return await Task.Run(() => BuildApiStatusRadarJson(rawSummaries, cloudflareIncRaw, existingRaw, DateTime.UtcNow));
 }

 internal static void SaveApiStatusRadarCacheAtomic(string cacheDir, string payload) {
  if (string.IsNullOrEmpty(cacheDir) || !IsLikelyValidJson(payload)) {
   throw new InvalidDataException("Invalid API status radar cache payload");
  }
  int bytes = Utf8NoBom.GetByteCount(payload);
  if (bytes > ApiStatusMaxPayloadBytes) {
   throw new InvalidDataException("API status radar cache exceeds 24 KB limit: " + bytes.ToString(CultureInfo.InvariantCulture));
  }
  string livePath = Path.Combine(cacheDir, "live-api-status.json");
  SaveAtomicUtf8(livePath, payload);
 }

 internal async Task SyncApiStatusRadarAsync(bool force = false) {
  if (IsDisposed) return;
  string cacheDir = Path.Combine(dir, "cache");
  string livePath = Path.Combine(cacheDir, "live-api-status.json");
  DateTime lastUtc;
  int remMs;
  if (ShouldSkipNetworkFetch(livePath, ApiStatusRadarTtl, force, DateTime.UtcNow, out lastUtc, out remMs)) {
   lock (liveCacheSync) {
    data["api-status.jsonState"] = "ok";
    data["api-status.jsonTime"] = File.GetLastWriteTime(livePath).ToString("MM-dd HH:mm");
   }
   return;
  }

  try {
   string payload = await BuildApiStatusRadarJsonAsync(http, directFeeds, cacheDir);
   if (IsDisposed) return;
   if (!IsLikelyValidJson(payload) || Utf8NoBom.GetByteCount(payload) > ApiStatusMaxPayloadBytes) {
    if (!File.Exists(livePath)) {
     lock (liveCacheSync) { data["api-status.jsonState"] = "error"; }
    }
    return;
   }
   SaveLiveCache("api-status.json", payload);
  } catch (Exception) {
   if (IsDisposed) return;
   if (!File.Exists(livePath)) {
    lock (liveCacheSync) { data["api-status.jsonState"] = "error"; }
   }
  }
 }
}
