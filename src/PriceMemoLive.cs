using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Diagnostics;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Web.Script.Serialization;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Web.WebView2.Core;
partial class PriceMemoLive:Form {
 readonly string dir=AppDomain.CurrentDomain.BaseDirectory;
 const string home="https://radar.localhost/live-rss.html",api="https://ai.pricememo.cn/api/v1/";
 const string WebViewBrowserArgs="--disable-features=msSmartScreenProtection,Translate,MediaRouter,OptimizationHints,BackForwardCache,CalculateNativeWinOcclusion --disable-background-networking --disable-component-update --disable-sync --renderer-process-limit=1";
 const int MaxConcurrentFeedFetches=4;

 internal static readonly TimeSpan MarketsStartupTtl=TimeSpan.FromMinutes(45);
 internal static readonly TimeSpan OriginStartupTtl=TimeSpan.FromMinutes(30);
 internal static readonly TimeSpan ProductsFeedTtl=TimeSpan.FromMinutes(3);
 internal static readonly TimeSpan StaticFeedTtl=TimeSpan.FromMinutes(25);
 internal static readonly TimeSpan SmsCnAiFeedTtl=TimeSpan.FromMinutes(30);
 internal static readonly TimeSpan JournalDiscoveryFeedTtl=TimeSpan.FromMinutes(60);
 internal static readonly TimeSpan DiscoveryCatalogTtl=TimeSpan.FromMinutes(180);
 const int MaxBackupFileBytes=8*1024*1024;

 static readonly Regex offerPathRegex=new Regex(@"\A(catalog/groups|products/[a-zA-Z0-9_-]+(?:/groups(?:/[a-f0-9]{64})?|/offers)?|offers/[0-9]+|shops(?:/[a-zA-Z0-9_%.-]+)?)\z",RegexOptions.Compiled,TimeSpan.FromMilliseconds(500));
 static readonly Regex hnAiTitleGuard=new Regex(@"(?i)\b(claude|gemini|gpt|gpt-?[3456o]|openai|anthropic|llm|llms|mcp|model context protocol|codex|cursor|deepseek|qwen|kimi|glm|grok|copilot|agent|agents|transformer)\b",RegexOptions.Compiled,TimeSpan.FromMilliseconds(500));
 static readonly Regex ackFileRegex=new Regex(@"\A[012]-[0-9]+\.json\z",RegexOptions.Compiled,TimeSpan.FromMilliseconds(500));
 static readonly Regex offerCountRegex=new Regex(@"""offer_count""\s*:\s*(\d+)",RegexOptions.Compiled,TimeSpan.FromMilliseconds(500));

 static CoreWebView2Environment sharedWebViewEnv;
 static Task<CoreWebView2Environment> sharedWebViewEnvTask;

 static readonly string[] relayFiles={
  "gpt.md","claude.md","gemini.md",
  "claude-code.md","codex.md","deepseek.md",
  "glm.md","grok.md","kimi.md","qwen.md"
 };

 static readonly string[] techNewsFiles={
  "oschina.json","simon.json","hnai.json"
 };

 static readonly string[] smsCnAiFiles={
  "sms-prices.json","cn-ai.json"
 };

 sealed class JournalDiscoveryFeedSpec {
  public string Name;
  public string Url;
  public string JsonField;
  public bool IsJsonArrayWithPaper;
  public bool IsRss;
  public bool ProxyFirst;
  public int RssLimit;
 }

 static readonly JournalDiscoveryFeedSpec[] journalDiscoverySpecs={
  new JournalDiscoveryFeedSpec{Name="pmnews.json",Url="https://ai.pricememo.cn/api/v1/skills?page=1&limit=50",JsonField="items",ProxyFirst=true},
  new JournalDiscoveryFeedSpec{Name="pmback.json",Url="https://ai.pricememo.cn/api/v1/skills?page=2&limit=50",JsonField="items",ProxyFirst=true},
  new JournalDiscoveryFeedSpec{Name="papers.json",Url="https://huggingface.co/api/daily_papers?limit=40",IsJsonArrayWithPaper=true,ProxyFirst=true},
  new JournalDiscoveryFeedSpec{Name="recentmcp.json",Url="https://registry.modelcontextprotocol.io/v0.1/servers?limit=40",JsonField="servers",ProxyFirst=true},
  new JournalDiscoveryFeedSpec{Name="vsnew.json",Url="https://open-vsx.org/api/-/search?size=40&sortBy=timestamp&sortOrder=desc",JsonField="extensions",ProxyFirst=true},
  new JournalDiscoveryFeedSpec{Name="qbit.json",Url="https://www.qbitai.com/feed",IsRss=true,ProxyFirst=false,RssLimit=30},
  new JournalDiscoveryFeedSpec{Name="openai.json",Url="https://openai.com/news/rss.xml",IsRss=true,ProxyFirst=true,RssLimit=40},
  new JournalDiscoveryFeedSpec{Name="google.json",Url="https://blog.google/technology/ai/rss/",IsRss=true,ProxyFirst=true,RssLimit=35},
  new JournalDiscoveryFeedSpec{Name="devnews.json",Url="https://github.blog/ai-and-ml/feed/",IsRss=true,ProxyFirst=true,RssLimit=30},
  new JournalDiscoveryFeedSpec{Name="hf.json",Url="https://huggingface.co/blog/feed.xml",IsRss=true,ProxyFirst=true,RssLimit=40}
 };

 internal sealed class DiscoveryCatalogFeedSpec {
  public string Name;
  public string Url;
  public string FallbackUrl;
  public int DynamicCreatedDays;
  public int DynamicPushedDays;
  public string JsonField;
  public bool IsGitHubDirArray;
  public bool IsGitHubSearch;
  public bool ProxyFirst;
 }

 internal static readonly DiscoveryCatalogFeedSpec[] discoveryCatalogSpecs={
  new DiscoveryCatalogFeedSpec{Name="vs.json",Url="https://open-vsx.org/api/-/search?query=ai&sortBy=downloadCount&sortOrder=desc&size=50",JsonField="extensions",ProxyFirst=true},
  new DiscoveryCatalogFeedSpec{Name="skills.json",Url="https://api.github.com/repos/anthropics/skills/contents/skills?ref=main",IsGitHubDirArray=true,ProxyFirst=true},
  new DiscoveryCatalogFeedSpec{Name="codex.json",Url="https://api.github.com/repos/openai/skills/contents/skills/.curated?ref=main",FallbackUrl="https://api.github.com/repos/openai/skills/contents/skills?ref=main",IsGitHubDirArray=true,ProxyFirst=true},
  new DiscoveryCatalogFeedSpec{Name="aiapps.json",Url="https://api.github.com/search/repositories?q=topic:ai-tools+stars:%3E500+pushed:%3E{PUSHED_DATE}+archived:false&sort=stars&order=desc&per_page=35",DynamicPushedDays=180,JsonField="items",IsGitHubSearch=true,ProxyFirst=true},
  new DiscoveryCatalogFeedSpec{Name="newai.json",Url="https://api.github.com/search/repositories?q=topic:ai-tools+created:%3E{DATE}+stars:%3E%3D10+archived:false&sort=stars&order=desc&per_page=40",DynamicCreatedDays=45,JsonField="items",IsGitHubSearch=true,ProxyFirst=true},
  new DiscoveryCatalogFeedSpec{Name="browser.json",Url="https://api.github.com/search/repositories?q=topic:chrome-extension+ai+stars:%3E100+pushed:%3E{PUSHED_DATE}+archived:false&sort=stars&order=desc&per_page=25",DynamicPushedDays=180,JsonField="items",IsGitHubSearch=true,ProxyFirst=true},
  new DiscoveryCatalogFeedSpec{Name="office.json",Url="https://api.github.com/search/repositories?q=%22add-in%22+office+ai+stars:%3E5+archived:false&sort=stars&order=desc&per_page=15",JsonField="items",IsGitHubSearch=true,ProxyFirst=true}
 };

 static readonly string[] hnAiEndpoints={
  "https://hn.algolia.com/api/v1/search_by_date?tags=story&query=Claude&restrictSearchableAttributes=title&numericFilters=points%3E30&hitsPerPage=15",
  "https://hn.algolia.com/api/v1/search_by_date?tags=story&query=Gemini&restrictSearchableAttributes=title&numericFilters=points%3E30&hitsPerPage=15",
  "https://hn.algolia.com/api/v1/search_by_date?tags=story&query=GPT&restrictSearchableAttributes=title&numericFilters=points%3E30&hitsPerPage=15",
  "https://hn.algolia.com/api/v1/search_by_date?tags=story&query=LLM&restrictSearchableAttributes=title&numericFilters=points%3E30&hitsPerPage=15",
  "https://hn.algolia.com/api/v1/search_by_date?tags=story&query=MCP&restrictSearchableAttributes=title&numericFilters=points%3E30&hitsPerPage=15"
 };

 public class TechNewsItem {
  public string title { get; set; }
  public string summary { get; set; }
  public string url { get; set; }
  public string date { get; set; }
 }

 internal sealed class OfferCache {
  sealed class Entry {
   public string Key;
   public string Value;
   public DateTime ExpiresAtUtc;
  }
  readonly object sync=new object();
  readonly int capacity;
  readonly TimeSpan ttl;
  readonly Dictionary<string,LinkedListNode<Entry>> map=new Dictionary<string,LinkedListNode<Entry>>(StringComparer.Ordinal);
  readonly LinkedList<Entry> lru=new LinkedList<Entry>();
  public OfferCache(int maxEntries,TimeSpan entryTtl){
   capacity=Math.Max(1,maxEntries);
   ttl=entryTtl;
  }
  public int Count{get{lock(sync){return map.Count;}}}
  public bool TryGet(string key,out string value){
   lock(sync){
    LinkedListNode<Entry> node;
    if(!map.TryGetValue(key,out node)){value=null;return false;}
    if(DateTime.UtcNow>=node.Value.ExpiresAtUtc){
     lru.Remove(node);map.Remove(key);value=null;return false;
    }
    if(node!=lru.First){lru.Remove(node);lru.AddFirst(node);}
    value=node.Value.Value;
    return true;
   }
  }
  public void Set(string key,string value){
   lock(sync){
    DateTime now=DateTime.UtcNow;
    DateTime exp=now.Add(ttl);
    LinkedListNode<Entry> node;
    if(map.TryGetValue(key,out node)){
     node.Value.Value=value;
     node.Value.ExpiresAtUtc=exp;
     if(node!=lru.First){lru.Remove(node);lru.AddFirst(node);}
     return;
    }
    while(lru.Last!=null&&now>=lru.Last.Value.ExpiresAtUtc){
     var dead=lru.Last;lru.RemoveLast();map.Remove(dead.Value.Key);
    }
    var added=new LinkedListNode<Entry>(new Entry{Key=key,Value=value,ExpiresAtUtc=exp});
    lru.AddFirst(added);
    map[key]=added;
    while(map.Count>capacity&&lru.Last!=null){
     var evicted=lru.Last;lru.RemoveLast();map.Remove(evicted.Value.Key);
    }
   }
  }
  public void Clear(){
   lock(sync){map.Clear();lru.Clear();}
  }
 }

 internal static ulong ComputeContentFingerprint(string value){
  if(value==null)return 0UL;
  const ulong offsetBasis=14695981039346656037UL;
  const ulong prime=1099511628211UL;
  ulong h=offsetBasis^(ulong)(uint)value.Length;
  h*=prime;
  for(int i=0;i<value.Length;i++){
   char c=value[i];
   h^=(byte)(c&0xFF);
   h*=prime;
   h^=(byte)(c>>8);
   h*=prime;
  }
  h^=((ulong)(uint)value.Length<<32)|(uint)value.Length;
  h*=prime;
  return h==0UL?1UL:h;
 }

 internal static bool IsLikelyValidJson(string s){
  if(string.IsNullOrWhiteSpace(s))return false;
  int start=0;
  int end=s.Length-1;
  while(start<=end&&char.IsWhiteSpace(s[start]))start++;
  if(start<=end&&s[start]=='\uFEFF'){
   start++;
   while(start<=end&&char.IsWhiteSpace(s[start]))start++;
  }
  while(end>=start&&char.IsWhiteSpace(s[end]))end--;
  if(end<=start)return false;
  char first=s[start];
  char last=s[end];
  return (first=='{'&&last=='}')||(first=='['&&last==']');
 }

 internal static bool TryLoadFirstValidFeed(string[] candidates,bool isJson,out string content,out string chosenPath){
  content=null;
  chosenPath=null;
  if(candidates==null)return false;
  for(int i=0;i<candidates.Length;i++){
   string p=candidates[i];
   if(string.IsNullOrEmpty(p)||!File.Exists(p))continue;
   try{
    string s=File.ReadAllText(p);
    if(isJson){
     if(!IsLikelyValidJson(s))continue;
    }else if(string.IsNullOrEmpty(s)){
     continue;
    }
    content=s;
    chosenPath=p;
    return true;
   }catch(Exception){}
  }
  return false;
 }

 internal static bool IsFileFresh(string path,TimeSpan ttl,DateTime utcNow,out DateTime lastWriteUtc,out int remainingMs){
  lastWriteUtc=DateTime.MinValue;
  remainingMs=0;
  try{
   var info=new FileInfo(path);
   if(!info.Exists||info.Length<=2)return false;
   lastWriteUtc=info.LastWriteTimeUtc;
   TimeSpan age=utcNow-lastWriteUtc;
   if(age<TimeSpan.FromMinutes(-5))return false;
   if(age>=ttl)return false;
   TimeSpan rem=ttl-(age<TimeSpan.Zero?TimeSpan.Zero:age);
   remainingMs=Math.Max(15000,Math.Min(3600000,(int)rem.TotalMilliseconds));
   return true;
  }catch(Exception){
   return false;
  }
 }

 internal static bool ShouldSkipNetworkFetch(string path,TimeSpan ttl,bool force,DateTime utcNow,out DateTime lastWriteUtc,out int remainingMs){
  lastWriteUtc=DateTime.MinValue;
  remainingMs=0;
  if(force)return false;
  return IsFileFresh(path,ttl,utcNow,out lastWriteUtc,out remainingMs);
 }

 internal const int MinSyncTimerIntervalMs=60000;
 internal const int MaxSyncTimerIntervalMs=900000;

 internal static int ComputeNextSyncIntervalMs(int shortestActiveRemainingMs){
  int maxIntervalMs=MaxSyncTimerIntervalMs;
  int apiStatusTtlMs=(int)ApiStatusRadarTtl.TotalMilliseconds;
  if(apiStatusTtlMs>=MinSyncTimerIntervalMs&&apiStatusTtlMs<maxIntervalMs){
   maxIntervalMs=apiStatusTtlMs;
  }
  if(shortestActiveRemainingMs<=0)return maxIntervalMs;
  if(shortestActiveRemainingMs<MinSyncTimerIntervalMs)return MinSyncTimerIntervalMs;
  if(shortestActiveRemainingMs>maxIntervalMs)return maxIntervalMs;
  return shortestActiveRemainingMs;
 }

 internal static bool TrySetLowMemoryUsageTarget(object coreWebView2){
  if(coreWebView2==null)return false;
  try{
   var prop=coreWebView2.GetType().GetProperty("MemoryUsageTargetLevel");
   if(prop!=null&&prop.CanWrite){
    object lowVal=prop.PropertyType.IsEnum?Enum.ToObject(prop.PropertyType,1):(object)1;
    prop.SetValue(coreWebView2,lowVal,null);
    return true;
   }
  }catch(Exception){}
  return false;
 }

 readonly Timer timer=new Timer{Interval=180000};
 readonly NotifyIcon tray=new NotifyIcon();
 readonly HttpClient http=CreateHttpClient(true,12);
 readonly HttpClient rssHttp=CreateHttpClient(true,14);
 readonly Dictionary<string,string> data=new Dictionary<string,string>();
 readonly Dictionary<string,ulong> fileContentHashes=new Dictionary<string,ulong>(StringComparer.Ordinal);
 readonly object liveCacheSync=new object();
 readonly OfferCache offerCache=new OfferCache(64,TimeSpan.FromSeconds(45));
 System.Drawing.Icon customIcon;
 System.Drawing.Font trayBoldFont;
 bool backupDialogOpen;
 string lastStatus="已加载缓存";
 bool busy;
 static void ConfigureTls(){
  System.Net.ServicePointManager.DefaultConnectionLimit=12;
  try{
   System.Net.ServicePointManager.SecurityProtocol=System.Net.SecurityProtocolType.Tls12|(System.Net.SecurityProtocolType)12288;
  }catch(NotSupportedException){
   System.Net.ServicePointManager.SecurityProtocol=System.Net.SecurityProtocolType.Tls12;
  }
 }
 [STAThread] static void Main(string[] args){bool silent=Array.IndexOf(args,"--tray")>=0;ConfigureTls();Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);bool created;using(var wake=new System.Threading.EventWaitHandle(false,System.Threading.EventResetMode.AutoReset,@"Local\PriceMemoRssShow",out created)){
 if(!created){if(!silent)wake.Set();return;}
 var app=new PriceMemoLive();
 app.startInTray=silent;
 var handle=app.Handle;
 {
 var registration=System.Threading.ThreadPool.RegisterWaitForSingleObject(wake,(o,timeout)=>{
 try{app.BeginInvoke((Action)app.RestoreWindow);}catch(InvalidOperationException){}
 },null,-1,false);
 app.FormClosed+=(x,y)=>registration.Unregister(null);
 };
 Application.Run(app);
}}
 bool startInTray,started;
 void StartOnce(object sender,EventArgs e){
 if(!started){started=true;StartSync();}if(Visible){ApplyPendingWindowState();EnsurePage();}
 }
 protected override void SetVisibleCore(bool value){
 if(value&&startInTray){
 startInTray=false;
 tray.Visible=true;
 base.SetVisibleCore(false);
 BeginInvoke((Action)(()=>StartOnce(this,EventArgs.Empty)));
 return;
 }
 base.SetVisibleCore(value);
 }
 PriceMemoLive(){
 Text="实时比价";FitWindow();
 string iconPath=Path.Combine(dir,"Eclipse.ico");
 try{
  if(File.Exists(iconPath))customIcon=new System.Drawing.Icon(iconPath);
 }catch(Exception){
  customIcon=null;
 }
 Icon=customIcon??System.Drawing.SystemIcons.Application;
 tray.Icon=Icon;SetTrayTooltipSafe("实时比价 · "+brands.Length+"站在线 · 单击打开");
 tray.MouseClick+=(s,e)=>{if(e.Button==MouseButtons.Left)RestoreWindow();};
 tray.DoubleClick+=(s,e)=>RestoreWindow();
 var trayMenu=new ContextMenuStrip();
 var showItem=new ToolStripMenuItem("显示主界面",null,(s,e)=>RestoreWindow());
 trayBoldFont=new System.Drawing.Font(trayMenu.Font,System.Drawing.FontStyle.Bold);
 showItem.Font=trayBoldFont;
 trayMenu.Items.Add(showItem);
 trayMenu.Items.Add(new ToolStripSeparator());
 trayMenu.Items.Add("多站比价",null,(s,e)=>NavigateToPageFromTray(12));
 trayMenu.Items.Add("商家报价目录",null,(s,e)=>NavigateToPageFromTray(10));
 trayMenu.Items.Add("国内 AI · 号池",null,(s,e)=>NavigateToPageFromTray(14));
 trayMenu.Items.Add("接码平台",null,(s,e)=>NavigateToPageFromTray(13));
 trayMenu.Items.Add("降价提醒",null,(s,e)=>NavigateToPageFromTray(4));
 trayMenu.Items.Add("薅羊毛 · 免费API",null,(s,e)=>NavigateToPageFromTray(11));
 trayMenu.Items.Add(new ToolStripSeparator());
 trayMenu.Items.Add("导出配置备份...",null,(s,e)=>TriggerHostCommandFromTray("backup-export"));
 trayMenu.Items.Add("导入恢复备份...",null,(s,e)=>TriggerHostCommandFromTray("backup-import"));
 trayMenu.Items.Add(new ToolStripSeparator());
 trayMenu.Items.Add("立即全量同步",null,async(s,e)=>{
  try{
   offerCache.Clear();
   await Task.WhenAll(Sync(true),UpdateOrigin(true),SyncMarkets(true));
  }catch(Exception ex){
   try{File.WriteAllText(Path.Combine(dir,"tray-error.txt"),ex.ToString());}catch(Exception){}
  }
 });
 trayMenu.Items.Add("退出",null,(s,e)=>Close());
 tray.ContextMenuStrip=trayMenu;
 Move+=(s,e)=>TrackNormalBounds();
 ResizeEnd+=(s,e)=>{TrackNormalBounds();SaveWindowBounds();};
 Resize+=(s,e)=>{if(WindowState==FormWindowState.Minimized){SaveWindowBounds();tray.Visible=true;Hide();release.Stop();release.Start();}else{TrackNormalBounds();UpdateFrame();}};
 FormClosing+=(s,e)=>SaveWindowBounds();
 FormClosed+=(s,e)=>{hasActiveView=false;if(toast!=null&&!toast.IsDisposed)toast.Close();if(priceToast!=null&&!priceToast.IsDisposed)priceToast.Close();CloseLedgerToastSafe();marketClock.Dispose();release.Dispose();recover.Dispose();timer.Stop();timer.Dispose();rssTimer.Dispose();if(tray.ContextMenuStrip!=null)tray.ContextMenuStrip.Dispose();if(trayBoldFont!=null)trayBoldFont.Dispose();tray.Visible=false;tray.Icon=null;if(customIcon!=null){if(ReferenceEquals(Icon,customIcon))Icon=null;customIcon.Dispose();customIcon=null;}tray.Dispose();rssHttp.Dispose();directFeeds.Dispose();http.Dispose();};
 Shown+=StartOnce;release.Tick+=(s,e)=>ReleasePage();
 recover.Tick+=(s,e)=>{recover.Stop();if(!Visible&&view==null&&!busy&&!updating&&!marketBusy)CompactMemory(true);};
 marketClock.Tick+=async(s,e)=>await SyncMarkets(false);rssTimer.Tick+=async(s,e)=>await UpdateOrigin(false); timer.Tick+=async(s,e)=>await Sync(false);
 }
 void CloseLedgerToastSafe(){
  if(ledgerToast!=null){
   try{
    if(!ledgerToast.IsDisposed){
     ledgerToast.Close();
     if(!ledgerToast.IsDisposed)ledgerToast.Dispose();
    }
   }catch(Exception){}
   ledgerToast=null;
  }
 }
 protected override void Dispose(bool disposing){
  if(disposing)CloseLedgerToastSafe();
  base.Dispose(disposing);
 }
 void SetTrayTooltipSafe(string text){
  if(IsDisposed||Disposing)return;
  if(InvokeRequired){
   try{BeginInvoke((Action)(()=>SetTrayTooltipSafe(text)));}catch(InvalidOperationException){}
   return;
  }
  string safe=string.IsNullOrWhiteSpace(text)?"实时比价 · 单击打开":text.Trim();
  if(safe.Length>60){
   int cut=59;
   if(char.IsHighSurrogate(safe[cut-1]))cut--;
   safe=safe.Substring(0,cut)+"…";
  }
  try{
   if(tray.Text!=safe)tray.Text=safe;
  }catch(Exception){}
 }
 void RestoreWindow(){Show();RestoreWindowBoundsOnShow();StartOnce(this,EventArgs.Empty);EnsurePage();Activate();tray.Visible=false;}
 void NavigateToPageFromTray(int targetPage){
  pendingPriceAlertKey=null;
  pendingHostCommand=null;
  pendingNavPage=targetPage;
  RestoreWindow();
  SendAlerts();
 }
 void TriggerHostCommandFromTray(string cmd){
  pendingPriceAlertKey=null;
  pendingNavPage=null;
  pendingHostCommand=cmd;
  RestoreWindow();
  SendAlerts();
 }
 void External(string url){
 Uri u;if(Uri.TryCreate(url,UriKind.Absolute,out u)&&u.Scheme=="https"&&!u.IsLoopback&&!u.Host.EndsWith(".localhost"))
 Process.Start(new ProcessStartInfo(u.AbsoluteUri){UseShellExecute=true});
 }
 Dictionary<string,ulong> previousHashes;
 bool hasFullRawFeeds;
 static bool IsRawFeedKey(string k){
  return k.EndsWith(".json",StringComparison.Ordinal)||k.EndsWith(".md",StringComparison.Ordinal);
 }
 void ReleasePushedRawData(Dictionary<string,string> pushedSnapshot=null){
  lock(liveCacheSync){
   List<string> rawKeys=null;
   foreach(var pair in data){
    if(!IsRawFeedKey(pair.Key))continue;
    if(pushedSnapshot!=null){
     string sentVal;
     if(!pushedSnapshot.TryGetValue(pair.Key,out sentVal)||!ReferenceEquals(sentVal,pair.Value))continue;
    }
    if(rawKeys==null)rawKeys=new List<string>();
    rawKeys.Add(pair.Key);
   }
   if(rawKeys!=null){
    for(int i=0;i<rawKeys.Count;i++)data.Remove(rawKeys[i]);
   }
  }
  hasFullRawFeeds=false;
 }
 void Push(string status){
  lastStatus=status;
  lock(liveCacheSync){
   data["status"]=status;
   data["busy"]=busy?"1":"0";
  }
  Text="实时比价";
  if(busy){
   SetTrayTooltipSafe("实时比价 · 同步中 · 单击打开");
  }else if(status!=null&&status.IndexOf("失败",StringComparison.Ordinal)>=0){
   SetTrayTooltipSafe("实时比价 · 缓存待重试 · 单击打开");
  }else{
   SetTrayTooltipSafe("实时比价 · "+brands.Length+"站在线 · "+DateTime.Now.ToString("HH:mm")+" · 单击打开");
  }
  if(!CanPost){QueueRecovery();return;}
  Dictionary<string,string> snapshot;
  lock(liveCacheSync){
   snapshot=new Dictionary<string,string>(data,StringComparer.Ordinal);
  }
  if(previousHashes==null){
   view.CoreWebView2.PostWebMessageAsJson(Codec().Serialize(snapshot));
   previousHashes=new Dictionary<string,ulong>(snapshot.Count,StringComparer.Ordinal);
   foreach(var pair in snapshot)previousHashes[pair.Key]=ComputeContentFingerprint(pair.Value);
  }else{
   var delta=new Dictionary<string,string>();
   foreach(var pair in snapshot){
    ulong fp=ComputeContentFingerprint(pair.Value);
    ulong prevFp;
    if(!previousHashes.TryGetValue(pair.Key,out prevFp)||prevFp!=fp){
     delta[pair.Key]=pair.Value;
     previousHashes[pair.Key]=fp;
    }
   }
   if(delta.Count>0){
    view.CoreWebView2.PostWebMessageAsJson(Codec().Serialize(new{feedDelta=delta}));
   }
  }
  ReleasePushedRawData(snapshot);
 }
 void SaveLiveCache(string name,string raw){
  Directory.CreateDirectory(Path.Combine(dir,"cache"));
  string path=Path.Combine(dir,"cache","live-"+name);
  ulong newHash=ComputeContentFingerprint(raw);
  ulong oldHash;
  bool changed=!File.Exists(path);
  if(!changed){
   bool hasHash;
   lock(liveCacheSync){hasHash=fileContentHashes.TryGetValue(name,out oldHash);}
   if(hasHash){
    changed=oldHash!=newHash;
   }else{
    oldHash=ComputeContentFingerprint(File.ReadAllText(path));
    lock(liveCacheSync){fileContentHashes[name]=oldHash;}
    changed=oldHash!=newHash;
   }
  }
  if(changed){
   RecordPrices(name,raw);
   SaveAtomicUtf8(path,raw);
   lock(liveCacheSync){fileContentHashes[name]=newHash;}
  }else{
   try{File.SetLastWriteTimeUtc(path,DateTime.UtcNow);}catch(Exception){}
  }
  lock(liveCacheSync){
   if(hasActiveView)data[name]=raw;
   data[name+"State"]="ok";
   data[name+"Time"]=DateTime.Now.ToString("MM-dd HH:mm");
  }
 }
 async Task Feed(string name,string url,string field){
  try{
   string raw=await FetchHttpStringAsync(url);
   if(field!=null){
    var a=Codec().Deserialize<Dictionary<string,object>>(raw);
    if(((System.Collections.ICollection)a[field]).Count<1)throw new InvalidDataException();
   }else if(!raw.Contains("https://tokenprice.cc/llm-gateway/"))throw new InvalidDataException();
   if(string.Equals(name,"vps-prices.json",StringComparison.OrdinalIgnoreCase)){
    raw=await Task.Run(()=>ProjectVpsPricesJson(raw));
   }
   SaveLiveCache(name,raw);
  }catch(Exception){lock(liveCacheSync){data[name+"State"]="error";}}
 }

 internal static List<TechNewsItem> ParseTechFeedXml(string xml,int limit){
  XDocument doc;
  using(var sr=new StringReader(xml))
  using(var r=XmlReader.Create(sr,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=6000000}))doc=XDocument.Load(r);
  var entries=doc.Descendants().Where(v=>v.Name.LocalName=="item"||v.Name.LocalName=="entry").Take(Math.Max(1,limit)).ToList();
  if(entries.Count==0)throw new InvalidDataException();
  var list=new List<TechNewsItem>();
  var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  foreach(var item in entries){
   Func<string,string> field=k=>item.Elements().Where(x=>x.Name.LocalName==k).Select(x=>x.Value).FirstOrDefault()??"";
   string link=field("link").Trim();
   if(link==""){
    var linkEl=item.Elements().FirstOrDefault(x=>x.Name.LocalName=="link"&&((string)x.Attribute("rel")==null||(string)x.Attribute("rel")=="alternate"));
    if(linkEl==null)linkEl=item.Elements().FirstOrDefault(x=>x.Name.LocalName=="link");
    if(linkEl!=null)link=((string)linkEl.Attribute("href")??"").Trim();
   }
   Uri u;
   if(!Uri.TryCreate(link,UriKind.Absolute,out u)||u.Scheme!="https"||u.IsLoopback||!string.IsNullOrEmpty(u.UserInfo))continue;
   if(!seen.Add(u.AbsoluteUri))continue;
   string title=Clean(field("title"),180);
   if(title=="")continue;
   string rawSummary=field("summary");
   if(rawSummary=="")rawSummary=field("description");
   if(rawSummary=="")rawSummary=field("content");
   string summary=Clean(rawSummary,240);
   string dateText=field("pubDate");
   if(dateText=="")dateText=field("published");
   if(dateText=="")dateText=field("updated");
   DateTimeOffset dt;
   string iso=TryParseRssDate(dateText,out dt)
    ?dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ",CultureInfo.InvariantCulture)
    :DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ",CultureInfo.InvariantCulture);
   list.Add(new TechNewsItem{title=title,summary=summary,url=u.AbsoluteUri,date=iso});
  }
  if(list.Count==0)throw new InvalidDataException();
  return list;
 }

 internal async Task<List<TechNewsItem>> FetchTechFeedItemsAsync(string url,int limit){
  using(var resp=await FetchPublic(url,null)){
   resp.EnsureSuccessStatusCode();
   string xml=await resp.Content.ReadAsStringAsync();
   return await Task.Run(()=>ParseTechFeedXml(xml,limit));
  }
 }

 internal async Task<List<TechNewsItem>> FetchHnAiItemsAsync(){
  var codec=Codec();
  var hits=new List<HnHit>();
  int okQueries=0;
  foreach(string ep in hnAiEndpoints){
   try{
    using(var resp=await FetchPublic(ep,null)){
     if(!resp.IsSuccessStatusCode)continue;
     string raw=await resp.Content.ReadAsStringAsync();
     var parsed=codec.Deserialize<HnResponse>(raw);
     if(parsed!=null&&parsed.hits!=null){
      hits.AddRange(parsed.hits);
      okQueries++;
     }
    }
   }catch(Exception){}
  }
  if(okQueries==0)throw new InvalidDataException();
  var list=new List<TechNewsItem>();
  var seen=new HashSet<string>(StringComparer.Ordinal);
  foreach(var h in hits.Where(x=>x!=null&&!string.IsNullOrWhiteSpace(x.title)).OrderByDescending(x=>x.created_at_i)){
   if(string.IsNullOrEmpty(h.objectID)||!seen.Add(h.objectID))continue;
   string title=Clean(h.title,180);
   if(title==""||!hnAiTitleGuard.IsMatch(title))continue;
   string url=(h.url??"").Trim();
   Uri u;
   if(!Uri.TryCreate(url,UriKind.Absolute,out u)||u.Scheme!="https"||u.IsLoopback){
    url="https://news.ycombinator.com/item?id="+h.objectID;
    u=new Uri(url);
   }
   DateTimeOffset dt;
   string iso;
   if(h.created_at_i>0)iso=new DateTimeOffset(1970,1,1,0,0,0,TimeSpan.Zero).AddSeconds(h.created_at_i).ToString("yyyy-MM-ddTHH:mm:ssZ",CultureInfo.InvariantCulture);
   else if(DateTimeOffset.TryParse(h.created_at,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out dt))iso=dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ",CultureInfo.InvariantCulture);
   else iso=DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ",CultureInfo.InvariantCulture);
   string hostHint=u.Host=="news.ycombinator.com"?"HN Discussion":u.Host;
   string summary=(h.points??0)+" points · "+(h.num_comments??0)+" comments · by "+(h.author??"anonymous")+" · "+hostHint;
   list.Add(new TechNewsItem{title=title,summary=summary,url=u.AbsoluteUri,date=iso});
   if(list.Count>=35)break;
  }
  if(list.Count==0)throw new InvalidDataException();
  return list;
 }

 async Task SyncTechNews(string name,Func<Task<List<TechNewsItem>>> loader){
  try{
   var items=await loader();
   string raw=Codec().Serialize(items);
   SaveLiveCache(name,raw);
  }catch(Exception){
   lock(liveCacheSync){data[name+"State"]="error";}
  }
 }

 static async Task<string> FetchStringOrderedAsync(HttpClient first,HttpClient second,string url,string accept){
  var clients=(second!=null&&!ReferenceEquals(first,second))
   ?new[]{first,second}
   :new[]{first};
  Exception lastError=null;
  for(int i=0;i<clients.Length;i++){
   var client=clients[i];
   if(client==null)continue;
   bool isLast=(i==clients.Length-1);
   try{
    using(var resp=await SendWithSafeRedirectsAsync(client,url,null,accept)){
     resp.EnsureSuccessStatusCode();
     return await resp.Content.ReadAsStringAsync();
    }
   }catch(Exception ex){
    lastError=ex;
    if(isLast)throw;
   }
  }
  throw lastError??new HttpRequestException("FetchStringOrderedAsync failed");
 }

 static bool ValidateJournalDiscoveryJson(JournalDiscoveryFeedSpec spec,string raw){
  if(!IsLikelyValidJson(raw))return false;
  string trimmed=raw.Trim();
  var codec=Codec();
  if(spec.IsJsonArrayWithPaper){
   if(trimmed[0]!='[')return false;
   var arr=codec.Deserialize<object[]>(trimmed);
   if(arr==null||arr.Length==0)return false;
   for(int i=0;i<arr.Length;i++){
    var item=arr[i] as Dictionary<string,object>;
    object paperObj;
    if(item!=null&&item.TryGetValue("paper",out paperObj)&&paperObj!=null)return true;
   }
   return false;
  }
  if(string.IsNullOrEmpty(spec.JsonField)||trimmed[0]!='{')return false;
  var obj=codec.Deserialize<Dictionary<string,object>>(trimmed);
  object fieldVal;
  if(obj==null||!obj.TryGetValue(spec.JsonField,out fieldVal)||fieldVal==null)return false;
  var col=fieldVal as System.Collections.ICollection;
  return col!=null&&col.Count>0;
 }

 internal static async Task<Dictionary<string,string>> SyncJournalAndDiscoveryFeedsCoreAsync(
  HttpClient proxyClient,
  HttpClient directClient,
  string cacheDir,
  bool force,
  Action<string,string> onSaved,
  Action<string> onFailed){
  var results=new Dictionary<string,string>(StringComparer.Ordinal);
  var resLock=new object();
  DateTime utcNow=DateTime.UtcNow;
  using(var gate=new System.Threading.SemaphoreSlim(3,3)){
   var tasks=new List<Task>(journalDiscoverySpecs.Length);
   for(int i=0;i<journalDiscoverySpecs.Length;i++){
    var spec=journalDiscoverySpecs[i];
    string livePath=Path.Combine(cacheDir,"live-"+spec.Name);
    DateTime lastUtc;
    int remMs;
    if(ShouldSkipNetworkFetch(livePath,JournalDiscoveryFeedTtl,force,utcNow,out lastUtc,out remMs)){
     lock(resLock){results[spec.Name]="skipped_fresh";}
     continue;
    }
    tasks.Add(RunThrottledAsync(gate,async()=>{
     try{
      HttpClient first=spec.ProxyFirst?proxyClient:directClient;
      HttpClient second=spec.ProxyFirst?directClient:proxyClient;
      string accept=spec.IsRss?BrowserAccept:ApiAccept;
      string raw=await FetchStringOrderedAsync(first,second,spec.Url,accept);
      string payload;
      if(spec.IsRss){
       var items=await Task.Run(()=>ParseTechFeedXml(raw,spec.RssLimit));
       payload=await Task.Run(()=>Codec().Serialize(items));
      }else{
       bool valid=await Task.Run(()=>ValidateJournalDiscoveryJson(spec,raw));
       if(!valid)throw new InvalidDataException("Invalid JSON payload for "+spec.Name);
       string slim=null;
       if(string.Equals(spec.Name,"papers.json",StringComparison.OrdinalIgnoreCase)){
        slim=await Task.Run(()=>ProjectDailyPapersJson(raw));
       }else if(string.Equals(spec.Name,"vsnew.json",StringComparison.OrdinalIgnoreCase)){
        slim=await Task.Run(()=>ProjectOpenVsxJson(raw));
       }else if(string.Equals(spec.Name,"recentmcp.json",StringComparison.OrdinalIgnoreCase)){
        slim=await Task.Run(()=>ProjectMcpRegistryJson(raw));
       }else if(string.Equals(spec.Name,"pmnews.json",StringComparison.OrdinalIgnoreCase)||string.Equals(spec.Name,"pmback.json",StringComparison.OrdinalIgnoreCase)){
        slim=await Task.Run(()=>NormalizePriceMemoSkillsJson(raw));
       }
       payload=!string.IsNullOrEmpty(slim)?slim:raw;
      }
      if(onSaved!=null)onSaved(spec.Name,payload);
      lock(resLock){results[spec.Name]="ok";}
     }catch(Exception ex){
      if(onFailed!=null)onFailed(spec.Name);
      lock(resLock){results[spec.Name]="error:"+ex.GetType().Name;}
     }
    }));
   }
   if(tasks.Count>0)await Task.WhenAll(tasks);
  }
  return results;
 }

 internal async Task SyncJournalAndDiscoveryFeedsAsync(bool force=false){
  if(IsDisposed)return;
  string cacheDir=Path.Combine(dir,"cache");
  await SyncJournalAndDiscoveryFeedsCoreAsync(
   http,
   directFeeds,
   cacheDir,
   force,
   (name,raw)=>{if(!IsDisposed)SaveLiveCache(name,raw);},
   name=>{
    if(IsDisposed)return;
    string livePath=Path.Combine(cacheDir,"live-"+name);
    if(!File.Exists(livePath)){
     lock(liveCacheSync){data[name+"State"]="error";}
    }
   });
 }

 internal static string BuildDiscoveryCatalogUrl(DiscoveryCatalogFeedSpec spec,DateTime utcNow){
  if(spec==null||string.IsNullOrEmpty(spec.Url))return "";
  string url=spec.Url;
  if(spec.DynamicCreatedDays>0){
   string since=utcNow.AddDays(-spec.DynamicCreatedDays).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
   url=url.Replace("{DATE}",since);
  }
  if(spec.DynamicPushedDays>0){
   string pushedSince=utcNow.AddDays(-spec.DynamicPushedDays).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
   url=url.Replace("{PUSHED_DATE}",pushedSince);
  }
  return url;
 }

 static void CopyDictField(Dictionary<string,object> src,Dictionary<string,object> dst,string key){
  object val;
  if(src!=null&&src.TryGetValue(key,out val))dst[key]=val;
 }

 static void CopyTruncatedStringField(Dictionary<string,object> src,Dictionary<string,object> dst,string key,int maxLen){
  object val;
  if(src==null||!src.TryGetValue(key,out val)||val==null)return;
  string s=Convert.ToString(val,CultureInfo.InvariantCulture);
  if(maxLen>0&&s.Length>maxLen){
   int cut=maxLen;
   if(cut>0&&char.IsHighSurrogate(s[cut-1]))cut--;
   s=s.Substring(0,cut);
  }
  dst[key]=s;
 }

 internal static string ProjectDailyPapersJson(string raw){
  if(!IsLikelyValidJson(raw))return null;
  try{
   var codec=Codec();
   var arr=codec.Deserialize<object[]>(raw);
   if(arr==null||arr.Length==0)return null;

   var projected=new List<Dictionary<string,object>>(arr.Length);
   for(int i=0;i<arr.Length;i++){
    var item=arr[i] as Dictionary<string,object>;
    if(item==null)continue;
    object paperObj;
    if(!item.TryGetValue("paper",out paperObj))continue;
    var paperDict=paperObj as Dictionary<string,object>;
    if(paperDict==null)continue;
    object idObj;
    if(!paperDict.TryGetValue("id",out idObj)||string.IsNullOrWhiteSpace(Convert.ToString(idObj,CultureInfo.InvariantCulture)))continue;

    var slimPaper=new Dictionary<string,object>(6,StringComparer.Ordinal);
    CopyDictField(paperDict,slimPaper,"id");
    CopyDictField(paperDict,slimPaper,"title");
    CopyDictField(paperDict,slimPaper,"publishedAt");
    CopyTruncatedStringField(paperDict,slimPaper,"ai_summary",600);
    CopyDictField(paperDict,slimPaper,"ai_keywords");

    object authorsObj;
    if(paperDict.TryGetValue("authors",out authorsObj)){
     var authorsList=authorsObj as System.Collections.IList;
     if(authorsList!=null&&authorsList.Count>0){
      var firstAuthor=authorsList[0] as Dictionary<string,object>;
      object authorNameObj;
      if(firstAuthor!=null&&firstAuthor.TryGetValue("name",out authorNameObj)&&authorNameObj!=null){
       string authorName=Convert.ToString(authorNameObj,CultureInfo.InvariantCulture);
       if(!string.IsNullOrWhiteSpace(authorName)){
        var slimAuthor=new Dictionary<string,object>(1,StringComparer.Ordinal);
        slimAuthor["name"]=authorName.Trim();
        slimPaper["authors"]=new object[]{slimAuthor};
       }
      }
     }
    }

    var dst=new Dictionary<string,object>(4,StringComparer.Ordinal);
    CopyDictField(item,dst,"title");
    CopyDictField(item,dst,"publishedAt");
    CopyTruncatedStringField(item,dst,"summary",600);
    dst["paper"]=slimPaper;
    projected.Add(dst);
   }
   if(projected.Count==0)return null;
   return codec.Serialize(projected);
  }catch(Exception){
   return null;
  }
 }

 internal static string ProjectOpenVsxJson(string raw){
  if(!IsLikelyValidJson(raw))return null;
  try{
   var codec=Codec();
   var root=codec.Deserialize<Dictionary<string,object>>(raw);
   if(root==null)return null;
   object extObj;
   if(!root.TryGetValue("extensions",out extObj))return null;
   var extList=extObj as System.Collections.IList;
   if(extList==null||extList.Count==0)return null;

   var projected=new List<Dictionary<string,object>>(extList.Count);
   for(int i=0;i<extList.Count;i++){
    var ext=extList[i] as Dictionary<string,object>;
    if(ext==null)continue;
    var dst=new Dictionary<string,object>(8,StringComparer.Ordinal);
    CopyDictField(ext,dst,"name");
    CopyDictField(ext,dst,"namespace");
    CopyDictField(ext,dst,"displayName");
    CopyTruncatedStringField(ext,dst,"description",500);
    CopyDictField(ext,dst,"version");
    CopyDictField(ext,dst,"timestamp");
    CopyDictField(ext,dst,"downloadCount");
    CopyDictField(ext,dst,"deprecated");
    projected.Add(dst);
   }
   if(projected.Count==0)return null;
   var result=new Dictionary<string,object>(1,StringComparer.Ordinal);
   result["extensions"]=projected;
   return codec.Serialize(result);
  }catch(Exception){
   return null;
  }
 }

 internal static string ProjectMcpRegistryJson(string raw){
  if(!IsLikelyValidJson(raw))return null;
  try{
   const string OfficialMetaKey="io.modelcontextprotocol.registry/official";
   var codec=Codec();
   var root=codec.Deserialize<Dictionary<string,object>>(raw);
   if(root==null)return null;
   object srvObj;
   if(!root.TryGetValue("servers",out srvObj))return null;
   var srvList=srvObj as System.Collections.IList;
   if(srvList==null||srvList.Count==0)return null;

   var projected=new List<Dictionary<string,object>>(srvList.Count);
   for(int i=0;i<srvList.Count;i++){
    var entry=srvList[i] as Dictionary<string,object>;
    if(entry==null)continue;
    var dst=new Dictionary<string,object>(2,StringComparer.Ordinal);

    object serverObj;
    if(entry.TryGetValue("server",out serverObj)){
     var serverDict=serverObj as Dictionary<string,object>;
     if(serverDict!=null){
      var slimServer=new Dictionary<string,object>(5,StringComparer.Ordinal);
      CopyDictField(serverDict,slimServer,"name");
      CopyDictField(serverDict,slimServer,"title");
      CopyTruncatedStringField(serverDict,slimServer,"description",500);
      CopyDictField(serverDict,slimServer,"version");

      object repoObj;
      if(serverDict.TryGetValue("repository",out repoObj)){
       var repoDict=repoObj as Dictionary<string,object>;
       object urlObj;
       if(repoDict!=null&&repoDict.TryGetValue("url",out urlObj)&&urlObj!=null){
        string repoUrl=Convert.ToString(urlObj,CultureInfo.InvariantCulture);
        if(!string.IsNullOrWhiteSpace(repoUrl)){
         var slimRepo=new Dictionary<string,object>(1,StringComparer.Ordinal);
         slimRepo["url"]=repoUrl;
         slimServer["repository"]=slimRepo;
        }
       }
      }
      dst["server"]=slimServer;
     }
    }

    object metaObj;
    if(entry.TryGetValue("_meta",out metaObj)){
     var metaDict=metaObj as Dictionary<string,object>;
     object officialObj;
     if(metaDict!=null&&metaDict.TryGetValue(OfficialMetaKey,out officialObj)){
      var officialDict=officialObj as Dictionary<string,object>;
      if(officialDict!=null){
       var slimOfficial=new Dictionary<string,object>(4,StringComparer.Ordinal);
       CopyDictField(officialDict,slimOfficial,"status");
       CopyDictField(officialDict,slimOfficial,"isLatest");
       CopyDictField(officialDict,slimOfficial,"updatedAt");
       CopyDictField(officialDict,slimOfficial,"publishedAt");
       var slimMeta=new Dictionary<string,object>(1,StringComparer.Ordinal);
       slimMeta[OfficialMetaKey]=slimOfficial;
       dst["_meta"]=slimMeta;
      }
     }
    }

    if(dst.Count>0)projected.Add(dst);
   }
   if(projected.Count==0)return null;
   var result=new Dictionary<string,object>(1,StringComparer.Ordinal);
   result["servers"]=projected;
   return codec.Serialize(result);
  }catch(Exception){
   return null;
  }
 }

 static void CopyNonEmptyDictField(Dictionary<string,object> src,Dictionary<string,object> dst,string key){
  object val;
  if(src==null||!src.TryGetValue(key,out val)||val==null)return;
  string strVal=val as string;
  if(strVal!=null&&strVal.Length==0)return;
  dst[key]=val;
 }

 internal static string ProjectVpsPricesJson(string raw){
  if(string.IsNullOrWhiteSpace(raw)||!IsLikelyValidJson(raw))return raw;
  try{
   var codec=Codec();
   var root=codec.Deserialize<Dictionary<string,object>>(raw);
   if(root==null)return raw;
   object rowsObj;
   if(!root.TryGetValue("rows",out rowsObj))return raw;
   var rowsList=rowsObj as System.Collections.IList;
   if(rowsList==null||rowsList.Count==0)return raw;

   var projected=new List<Dictionary<string,object>>(rowsList.Count);
   for(int i=0;i<rowsList.Count;i++){
    var row=rowsList[i] as Dictionary<string,object>;
    if(row==null)return raw;
    var dst=new Dictionary<string,object>(16,StringComparer.Ordinal);
    CopyNonEmptyDictField(row,dst,"plan_id");
    CopyNonEmptyDictField(row,dst,"provider");
    CopyNonEmptyDictField(row,dst,"plan");
    CopyNonEmptyDictField(row,dst,"price_usd_month");
    CopyNonEmptyDictField(row,dst,"term_months");
    CopyNonEmptyDictField(row,dst,"first_term_usd");
    CopyNonEmptyDictField(row,dst,"renewal_usd_month");
    CopyNonEmptyDictField(row,dst,"vcpu");
    CopyNonEmptyDictField(row,dst,"ram_gb");
    CopyNonEmptyDictField(row,dst,"storage_gb");
    CopyNonEmptyDictField(row,dst,"storage_type");
    CopyNonEmptyDictField(row,dst,"bandwidth_tb");
    CopyNonEmptyDictField(row,dst,"plan_locations");
    CopyNonEmptyDictField(row,dst,"source_url");
    CopyNonEmptyDictField(row,dst,"checked_at");
    object statusObj;
    if(row.TryGetValue("price_status",out statusObj)&&statusObj!=null){
     string statusStr=Convert.ToString(statusObj,CultureInfo.InvariantCulture);
     if(!string.IsNullOrEmpty(statusStr)&&!string.Equals(statusStr,"scraped",StringComparison.OrdinalIgnoreCase)){
      dst["price_status"]=statusStr;
     }
    }
    projected.Add(dst);
   }
   if(projected.Count!=rowsList.Count)return raw;

   var result=new Dictionary<string,object>(5,StringComparer.Ordinal);
   CopyNonEmptyDictField(root,result,"updated_at");
   CopyNonEmptyDictField(root,result,"url");
   CopyNonEmptyDictField(root,result,"providers");
   CopyNonEmptyDictField(root,result,"plans");
   result["rows"]=projected;
   return codec.Serialize(result);
  }catch(Exception){
   return raw;
  }
 }

 internal static void SlimExistingOversizedCachesOnce(string cacheDir){
  if(string.IsNullOrEmpty(cacheDir)||!Directory.Exists(cacheDir))return;
  var targets=new Tuple<string,long,Func<string,string>>[]{
   Tuple.Create<string,long,Func<string,string>>("live-papers.json",80L*1024L,ProjectDailyPapersJson),
   Tuple.Create<string,long,Func<string,string>>("live-vs.json",25L*1024L,ProjectOpenVsxJson),
   Tuple.Create<string,long,Func<string,string>>("live-vsnew.json",22L*1024L,ProjectOpenVsxJson),
   Tuple.Create<string,long,Func<string,string>>("live-recentmcp.json",18L*1024L,ProjectMcpRegistryJson),
   Tuple.Create<string,long,Func<string,string>>("live-vps-prices.json",190L*1024L,ProjectVpsPricesJson)
  };
  var utf8NoBom=new UTF8Encoding(false);
  for(int i=0;i<targets.Length;i++){
   string path=Path.Combine(cacheDir,targets[i].Item1);
   string tmp=path+".slim.tmp";
   try{
    var info=new FileInfo(path);
    if(!info.Exists||info.Length<=targets[i].Item2)continue;
    DateTime origWriteUtc=info.LastWriteTimeUtc;
    string raw=File.ReadAllText(path,Encoding.UTF8);
    string slim=targets[i].Item3(raw);
    if(string.IsNullOrEmpty(slim)||string.Equals(slim,raw,StringComparison.Ordinal))continue;
    if(utf8NoBom.GetByteCount(slim)>=info.Length)continue;
    File.WriteAllText(tmp,slim,utf8NoBom);
    if(File.Exists(path)&&File.GetLastWriteTimeUtc(path)==origWriteUtc){
     File.Replace(tmp,path,null);
     File.SetLastWriteTimeUtc(path,origWriteUtc);
    }else if(File.Exists(tmp)){
     File.Delete(tmp);
    }
   }catch(Exception){
    try{if(File.Exists(tmp))File.Delete(tmp);}catch(Exception){}
   }
  }
 }

 internal static string SanitizeSafeHttpsUrl(object rawValue){
  if(rawValue==null)return "";
  string candidate=Convert.ToString(rawValue,CultureInfo.InvariantCulture);
  if(string.IsNullOrWhiteSpace(candidate))return "";
  string trimmed=candidate.Trim();
  Uri u;
  if(Uri.TryCreate(trimmed,UriKind.Absolute,out u)&&IsSafeHttpsUri(u)){
   return u.AbsoluteUri;
  }
  return "";
 }

 internal static string NormalizePriceMemoRelativeUrl(object rawValue){
  if(rawValue==null)return "";
  string candidate=Convert.ToString(rawValue,CultureInfo.InvariantCulture);
  if(string.IsNullOrWhiteSpace(candidate))return "";
  string trimmed=candidate.Trim();
  if(trimmed.StartsWith("/",StringComparison.Ordinal)&&!trimmed.StartsWith("//",StringComparison.Ordinal)){
   trimmed="https://ai.pricememo.cn"+trimmed;
  }
  return SanitizeSafeHttpsUrl(trimmed);
 }

 internal static string NormalizePriceMemoSkillsJson(string raw){
  if(!IsLikelyValidJson(raw))return raw;
  try{
   var codec=Codec();
   var root=codec.Deserialize<Dictionary<string,object>>(raw);
   if(root==null)return raw;
   object itemsObj;
   if(!root.TryGetValue("items",out itemsObj))return raw;
   var itemsList=itemsObj as System.Collections.IList;
   if(itemsList==null||itemsList.Count==0)return raw;
   string[] urlFields={"cover_url","demo_url","author_url","repo_url"};
   bool changed=false;
   for(int i=0;i<itemsList.Count;i++){
    var item=itemsList[i] as Dictionary<string,object>;
    if(item==null)continue;
    for(int f=0;f<urlFields.Length;f++){
     string key=urlFields[f];
     object val;
     if(!item.TryGetValue(key,out val)||val==null)continue;
     string orig=Convert.ToString(val,CultureInfo.InvariantCulture);
     if(string.IsNullOrEmpty(orig))continue;
     string normalized=NormalizePriceMemoRelativeUrl(orig);
     if(!string.Equals(orig,normalized,StringComparison.Ordinal)){
      item[key]=normalized;
      changed=true;
     }
    }
   }
   return changed?codec.Serialize(root):raw;
  }catch(Exception){
   return raw;
  }
 }

 internal static string ProjectGitHubSearchJson(string raw){
  if(!IsLikelyValidJson(raw))return null;
  var codec=Codec();
  var root=codec.Deserialize<Dictionary<string,object>>(raw);
  if(root==null)return null;
  object itemsObj;
  if(!root.TryGetValue("items",out itemsObj))return null;
  var itemsList=itemsObj as System.Collections.IList;
  if(itemsList==null||itemsList.Count==0)return null;

  var projectedItems=new List<Dictionary<string,object>>(itemsList.Count);
  for(int i=0;i<itemsList.Count;i++){
   var repo=itemsList[i] as Dictionary<string,object>;
   if(repo==null)continue;
   object fnObj;
   if(!repo.TryGetValue("full_name",out fnObj)||string.IsNullOrWhiteSpace(Convert.ToString(fnObj,CultureInfo.InvariantCulture)))continue;

   var dst=new Dictionary<string,object>(20,StringComparer.Ordinal);
   CopyDictField(repo,dst,"id");
   CopyDictField(repo,dst,"name");
   CopyDictField(repo,dst,"full_name");
   object htmlUrlObj;
   if(repo.TryGetValue("html_url",out htmlUrlObj)){
    dst["html_url"]=SanitizeSafeHttpsUrl(htmlUrlObj);
   }
   CopyDictField(repo,dst,"description");
   CopyDictField(repo,dst,"archived");
   CopyDictField(repo,dst,"fork");
   CopyDictField(repo,dst,"stargazers_count");
   CopyDictField(repo,dst,"watchers_count");
   CopyDictField(repo,dst,"forks_count");
   CopyDictField(repo,dst,"open_issues_count");
   CopyDictField(repo,dst,"language");
   CopyDictField(repo,dst,"topics");
   CopyDictField(repo,dst,"created_at");
   CopyDictField(repo,dst,"updated_at");
   CopyDictField(repo,dst,"pushed_at");
   object homepageObj;
   if(repo.TryGetValue("homepage",out homepageObj)){
    dst["homepage"]=SanitizeSafeHttpsUrl(homepageObj);
   }

   object licObj;
   if(repo.TryGetValue("license",out licObj)){
    var licDict=licObj as Dictionary<string,object>;
    if(licDict!=null){
     var slimLic=new Dictionary<string,object>(3,StringComparer.Ordinal);
     CopyDictField(licDict,slimLic,"key");
     CopyDictField(licDict,slimLic,"name");
     CopyDictField(licDict,slimLic,"spdx_id");
     dst["license"]=slimLic;
    }else{
     dst["license"]=null;
    }
   }

   object ownerObj;
   if(repo.TryGetValue("owner",out ownerObj)){
    var ownerDict=ownerObj as Dictionary<string,object>;
    if(ownerDict!=null){
     var slimOwner=new Dictionary<string,object>(3,StringComparer.Ordinal);
     CopyDictField(ownerDict,slimOwner,"login");
     object ownerAvatarObj;
     if(ownerDict.TryGetValue("avatar_url",out ownerAvatarObj)){
      slimOwner["avatar_url"]=SanitizeSafeHttpsUrl(ownerAvatarObj);
     }
     object ownerHtmlObj;
     if(ownerDict.TryGetValue("html_url",out ownerHtmlObj)){
      slimOwner["html_url"]=SanitizeSafeHttpsUrl(ownerHtmlObj);
     }
     dst["owner"]=slimOwner;
    }
   }

   projectedItems.Add(dst);
  }
  if(projectedItems.Count==0)return null;

  var result=new Dictionary<string,object>(3,StringComparer.Ordinal);
  object tcObj,irObj;
  result["total_count"]=root.TryGetValue("total_count",out tcObj)?tcObj:projectedItems.Count;
  result["incomplete_results"]=root.TryGetValue("incomplete_results",out irObj)?irObj:false;
  result["items"]=projectedItems;
  return codec.Serialize(result);
 }

 static async Task<Tuple<string,int>> FetchDiscoveryPayloadWithStatusAsync(HttpClient first,HttpClient second,string url,string accept){
  var clients=(second!=null&&!ReferenceEquals(first,second))
   ?new[]{first,second}
   :new[]{first};
  int lastStatus=0;
  Exception lastError=null;
  for(int i=0;i<clients.Length;i++){
   var client=clients[i];
   if(client==null)continue;
   bool isLast=(i==clients.Length-1);
   try{
    using(var resp=await SendWithSafeRedirectsAsync(client,url,null,accept)){
     int code=(int)resp.StatusCode;
     lastStatus=code;
     if(code==403||code==429){
      return Tuple.Create<string,int>(null,code);
     }
     resp.EnsureSuccessStatusCode();
     string body=await resp.Content.ReadAsStringAsync();
     return Tuple.Create(body,code);
    }
   }catch(Exception ex){
    lastError=ex;
    if(isLast)throw;
   }
  }
  if(lastError!=null)throw lastError;
  return Tuple.Create<string,int>(null,lastStatus);
 }

 internal static bool ValidateDiscoveryCatalogJson(DiscoveryCatalogFeedSpec spec,string raw){
  if(spec==null||!IsLikelyValidJson(raw))return false;
  string trimmed=raw.Trim();
  var codec=Codec();
  if(spec.IsGitHubDirArray){
   if(trimmed[0]!='[')return false;
   var arr=codec.Deserialize<object[]>(trimmed);
   if(arr==null||arr.Length==0)return false;
   int validDirs=0;
   for(int i=0;i<arr.Length;i++){
    var item=arr[i] as Dictionary<string,object>;
    if(item==null)continue;
    object nObj,pObj,tObj;
    if(!item.TryGetValue("name",out nObj)||!item.TryGetValue("path",out pObj)||!item.TryGetValue("type",out tObj))continue;
    string name=Convert.ToString(nObj,CultureInfo.InvariantCulture);
    string path=Convert.ToString(pObj,CultureInfo.InvariantCulture);
    string type=Convert.ToString(tObj,CultureInfo.InvariantCulture);
    if(string.IsNullOrWhiteSpace(name)||string.IsNullOrWhiteSpace(path)||string.IsNullOrWhiteSpace(type))continue;
    if(string.Equals(type,"dir",StringComparison.OrdinalIgnoreCase)&&!name.StartsWith(".",StringComparison.Ordinal)){
     validDirs++;
    }
   }
   return validDirs>0;
  }
  if(string.IsNullOrEmpty(spec.JsonField)||trimmed[0]!='{')return false;
  var obj=codec.Deserialize<Dictionary<string,object>>(trimmed);
  object fieldVal;
  if(obj==null||!obj.TryGetValue(spec.JsonField,out fieldVal)||fieldVal==null)return false;
  var col=fieldVal as System.Collections.ICollection;
  return col!=null&&col.Count>0;
 }

 internal static async Task<Dictionary<string,string>> SyncDiscoveryCatalogFeedsCoreAsync(
  HttpClient proxyClient,
  HttpClient directClient,
  string cacheDir,
  bool force,
  Action<string,string> onSaved){
  var results=new Dictionary<string,string>(StringComparer.Ordinal);
  var resLock=new object();
  DateTime utcNow=DateTime.UtcNow;
  bool gitHubRateLimited=false;
  using(var ghGate=new System.Threading.SemaphoreSlim(1,1))
  using(var otherGate=new System.Threading.SemaphoreSlim(2,2)){
   var tasks=new List<Task>(discoveryCatalogSpecs.Length);
   for(int i=0;i<discoveryCatalogSpecs.Length;i++){
    var spec=discoveryCatalogSpecs[i];
    string livePath=Path.Combine(cacheDir,"live-"+spec.Name);
    DateTime lastUtc;
    int remMs;
    if(ShouldSkipNetworkFetch(livePath,DiscoveryCatalogTtl,force,utcNow,out lastUtc,out remMs)){
     lock(resLock){results[spec.Name]="skipped_fresh";}
     continue;
    }
    bool isGitHub=spec.Url!=null&&spec.Url.IndexOf("api.github.com",StringComparison.OrdinalIgnoreCase)>=0;
    var gate=isGitHub?ghGate:otherGate;
    tasks.Add(RunThrottledAsync(gate,async()=>{
     if(isGitHub&&gitHubRateLimited){
      lock(resLock){results[spec.Name]="rate_limited_kept_cache";}
      return;
     }
     try{
      if(isGitHub)await Task.Delay(300);
      HttpClient first=spec.ProxyFirst?proxyClient:directClient;
      HttpClient second=spec.ProxyFirst?directClient:proxyClient;
      string targetUrl=BuildDiscoveryCatalogUrl(spec,utcNow);
      string accept=isGitHub?"application/vnd.github+json":ApiAccept;
      string raw=null;
      int statusCode=0;
      try{
       var fetched=await FetchDiscoveryPayloadWithStatusAsync(first,second,targetUrl,accept);
       statusCode=fetched.Item2;
       if(statusCode==403||statusCode==429){
        if(isGitHub)gitHubRateLimited=true;
        lock(resLock){results[spec.Name]="http_"+statusCode+"_kept_cache";}
        return;
       }
       raw=fetched.Item1;
       bool okPrimary=raw!=null&&await Task.Run(()=>ValidateDiscoveryCatalogJson(spec,raw));
       if(!okPrimary)raw=null;
      }catch(Exception){
       raw=null;
      }
      if(raw==null&&!string.IsNullOrEmpty(spec.FallbackUrl)){
       var fbFetched=await FetchDiscoveryPayloadWithStatusAsync(first,second,spec.FallbackUrl,accept);
       if(fbFetched.Item2==403||fbFetched.Item2==429){
        if(isGitHub)gitHubRateLimited=true;
        lock(resLock){results[spec.Name]="http_"+fbFetched.Item2+"_kept_cache";}
        return;
       }
       raw=fbFetched.Item1;
       bool okFallback=raw!=null&&await Task.Run(()=>ValidateDiscoveryCatalogJson(spec,raw));
       if(!okFallback)throw new InvalidDataException("Invalid fallback JSON for "+spec.Name);
      }
      if(raw==null)throw new InvalidDataException("Invalid JSON payload for "+spec.Name);
      string payload=raw;
      if(spec.IsGitHubSearch){
       string slim=await Task.Run(()=>ProjectGitHubSearchJson(raw));
       if(string.IsNullOrEmpty(slim))throw new InvalidDataException("Failed to project GitHub JSON for "+spec.Name);
       payload=slim;
      }else if(string.Equals(spec.Name,"vs.json",StringComparison.OrdinalIgnoreCase)){
       string slim=await Task.Run(()=>ProjectOpenVsxJson(raw));
       if(!string.IsNullOrEmpty(slim))payload=slim;
      }
      if(onSaved!=null)onSaved(spec.Name,payload);
      lock(resLock){results[spec.Name]="ok";}
     }catch(Exception ex){
      lock(resLock){results[spec.Name]="kept_seed:"+ex.GetType().Name;}
     }
    }));
   }
   if(tasks.Count>0)await Task.WhenAll(tasks);
  }
  return results;
 }

 internal async Task SyncDiscoveryCatalogFeedsAsync(bool force=false){
  if(IsDisposed)return;
  string cacheDir=Path.Combine(dir,"cache");
  await SyncDiscoveryCatalogFeedsCoreAsync(
   http,
   directFeeds,
   cacheDir,
   force,
   (name,raw)=>{if(!IsDisposed)SaveLiveCache(name,raw);});
 }

 static async Task RunThrottledAsync(System.Threading.SemaphoreSlim gate,Func<Task> work){
  await gate.WaitAsync();
  try{
   await work();
  }finally{
   gate.Release();
  }
 }

 string FormatCachedProductsStatus(string prodFile){
  string hhmm=File.GetLastWriteTime(prodFile).ToString("HH:mm");
  try{
   string head;
   using(var sr=new StreamReader(prodFile)){
    char[] buf=new char[512];
    int n=sr.Read(buf,0,buf.Length);
    head=new string(buf,0,n);
   }
   var m=offerCountRegex.Match(head);
   if(m.Success)return "在线 · "+m.Groups[1].Value+" 条报价 · "+hhmm+" 缓存";
  }catch(Exception){}
  return "在线 · "+hhmm+" 缓存";
 }

 async Task Sync(bool force=false){
  if(busy||IsDisposed)return;
  DateTime utcNow=DateTime.UtcNow;
  string cacheDir=Path.Combine(dir,"cache");
  string prodFile=Path.Combine(cacheDir,"live-products.json");
  DateTime prodWriteUtc;
  int prodRemMs;
  bool skipProducts=ShouldSkipNetworkFetch(prodFile,ProductsFeedTtl,force,utcNow,out prodWriteUtc,out prodRemMs);

  const string club="https://raw.githubusercontent.com/AIprice-club/aiprice/main/data/";
  const string token="https://raw.githubusercontent.com/tokenprice-cc/ai-coding-prices/main/docs/relay/";
  var secondarySpecs=new List<Tuple<string,TimeSpan,Func<Task>>>{
   Tuple.Create<string,TimeSpan,Func<Task>>("official-price.json",StaticFeedTtl,()=>Feed("official-price.json",club+"official-price.json","items")),
   Tuple.Create<string,TimeSpan,Func<Task>>("kawang-lowest.json",StaticFeedTtl,()=>Feed("kawang-lowest.json",club+"kawang-lowest.json","items")),
   Tuple.Create<string,TimeSpan,Func<Task>>("vps-prices.json",StaticFeedTtl,()=>Feed("vps-prices.json","https://vpsscouter.com/data/vps-prices.json","rows")),
   Tuple.Create<string,TimeSpan,Func<Task>>("regional-vps.json",StaticFeedTtl,()=>Feed("regional-vps.json","https://vpsscouter.com/data/regional-vps.json","regions")),
   Tuple.Create<string,TimeSpan,Func<Task>>("vpn-prices.json",StaticFeedTtl,()=>Feed("vpn-prices.json","https://vpnscouting.com/data/vpn-prices.json","rows")),
   Tuple.Create<string,TimeSpan,Func<Task>>("providers.json",StaticFeedTtl,()=>Feed("providers.json","https://vpnscouting.com/api/v1/providers","providers")),
   Tuple.Create<string,TimeSpan,Func<Task>>("oschina.json",StaticFeedTtl,()=>SyncTechNews("oschina.json",()=>FetchTechFeedItemsAsync("https://www.oschina.net/news/rss",35))),
   Tuple.Create<string,TimeSpan,Func<Task>>("simon.json",StaticFeedTtl,()=>SyncTechNews("simon.json",()=>FetchTechFeedItemsAsync("https://simonwillison.net/atom/everything/",30))),
   Tuple.Create<string,TimeSpan,Func<Task>>("hnai.json",StaticFeedTtl,()=>SyncTechNews("hnai.json",()=>FetchHnAiItemsAsync())),
   Tuple.Create<string,TimeSpan,Func<Task>>("sms-prices.json",SmsCnAiFeedTtl,()=>SyncSmsPricesAsync()),
   Tuple.Create<string,TimeSpan,Func<Task>>("cn-ai.json",SmsCnAiFeedTtl,()=>SyncCnAiAsync())
  };
  foreach(string rf in relayFiles){
   string relayName=rf;
   secondarySpecs.Add(Tuple.Create<string,TimeSpan,Func<Task>>(relayName,StaticFeedTtl,()=>Feed(relayName,token+relayName,null)));
  }

  var dueSecondary=new List<Func<Task>>();
  int minSecondaryRemMs=int.MaxValue;
  for(int i=0;i<secondarySpecs.Count;i++){
   string secName=secondarySpecs[i].Item1;
   string secPath=Path.Combine(cacheDir,"live-"+secName);
   DateTime secUtc;
   int secRemMs;
   if(ShouldSkipNetworkFetch(secPath,secondarySpecs[i].Item2,force,utcNow,out secUtc,out secRemMs)){
    string secTime=File.GetLastWriteTime(secPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data[secName+"State"]="ok";
     data[secName+"Time"]=secTime;
    }
    if(secRemMs<minSecondaryRemMs)minSecondaryRemMs=secRemMs;
   }else{
    dueSecondary.Add(secondarySpecs[i].Item3);
   }
  }

  bool hasDueJournalDiscovery=false;
  for(int i=0;i<journalDiscoverySpecs.Length;i++){
   string jdName=journalDiscoverySpecs[i].Name;
   string jdPath=Path.Combine(cacheDir,"live-"+jdName);
   DateTime jdUtc;
   int jdRemMs;
   if(ShouldSkipNetworkFetch(jdPath,JournalDiscoveryFeedTtl,force,utcNow,out jdUtc,out jdRemMs)){
    string jdTime=File.GetLastWriteTime(jdPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data[jdName+"State"]="ok";
     data[jdName+"Time"]=jdTime;
    }
    if(jdRemMs<minSecondaryRemMs)minSecondaryRemMs=jdRemMs;
   }else{
    hasDueJournalDiscovery=true;
   }
  }

  bool hasDueDiscoveryCatalog=false;
  for(int i=0;i<discoveryCatalogSpecs.Length;i++){
   string dcName=discoveryCatalogSpecs[i].Name;
   string dcPath=Path.Combine(cacheDir,"live-"+dcName);
   DateTime dcUtc;
   int dcRemMs;
   if(ShouldSkipNetworkFetch(dcPath,DiscoveryCatalogTtl,force,utcNow,out dcUtc,out dcRemMs)){
    string dcTime=File.GetLastWriteTime(dcPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data[dcName+"State"]="ok";
     data[dcName+"Time"]=dcTime;
    }
    if(dcRemMs<minSecondaryRemMs)minSecondaryRemMs=dcRemMs;
   }else{
    hasDueDiscoveryCatalog=true;
   }
  }

  bool hasDueModelRadar=false;
  {
   string mrPath=Path.Combine(cacheDir,"live-model-radar.json");
   DateTime mrUtc;
   int mrRemMs;
   if(ShouldSkipNetworkFetch(mrPath,ModelRadarTtl,force,utcNow,out mrUtc,out mrRemMs)){
    string mrTime=File.GetLastWriteTime(mrPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["model-radar.jsonState"]="ok";
     data["model-radar.jsonTime"]=mrTime;
    }
    if(mrRemMs<minSecondaryRemMs)minSecondaryRemMs=mrRemMs;
   }else{
    hasDueModelRadar=true;
   }
  }

  bool hasDueExpandedTech=false;
  for(int i=0;i<ExpandedTechSpecNames.Length;i++){
   string etName=ExpandedTechSpecNames[i];
   string etPath=Path.Combine(cacheDir,"live-"+etName);
   DateTime etUtc;
   int etRemMs;
   if(ShouldSkipNetworkFetch(etPath,GetExpandedTechSpecTtl(etName),force,utcNow,out etUtc,out etRemMs)){
    string etTime=File.GetLastWriteTime(etPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data[etName+"State"]="ok";
     data[etName+"Time"]=etTime;
    }
    if(etRemMs<minSecondaryRemMs)minSecondaryRemMs=etRemMs;
   }else{
    hasDueExpandedTech=true;
   }
  }

  bool hasDueGpuRadar=false;
  {
   string grPath=Path.Combine(cacheDir,"live-gpu-prices.json");
   DateTime grUtc;
   int grRemMs;
   if(ShouldSkipNetworkFetch(grPath,GpuRadarTtl,force,utcNow,out grUtc,out grRemMs)){
    string grTime=File.GetLastWriteTime(grPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["gpu-prices.jsonState"]="ok";
     data["gpu-prices.jsonTime"]=grTime;
    }
    if(grRemMs<minSecondaryRemMs)minSecondaryRemMs=grRemMs;
   }else{
    hasDueGpuRadar=true;
   }
  }

  bool hasDueLocalGguf=false;
  {
   string lgPath=Path.Combine(cacheDir,"live-local-gguf.json");
   DateTime lgUtc;
   int lgRemMs;
   if(ShouldSkipNetworkFetch(lgPath,LocalGgufRadarTtl,force,utcNow,out lgUtc,out lgRemMs)){
    string lgTime=File.GetLastWriteTime(lgPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["local-gguf.jsonState"]="ok";
     data["local-gguf.jsonTime"]=lgTime;
    }
    if(lgRemMs<minSecondaryRemMs)minSecondaryRemMs=lgRemMs;
   }else{
    hasDueLocalGguf=true;
   }
  }

  bool hasDueLlmBench=false;
  {
   string lbPath=Path.Combine(cacheDir,"live-llm-benchmarks.json");
   DateTime lbUtc;
   int lbRemMs;
   if(ShouldSkipNetworkFetch(lbPath,LlmBenchRadarTtl,force,utcNow,out lbUtc,out lbRemMs)){
    string lbTime=File.GetLastWriteTime(lbPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["llm-benchmarks.jsonState"]="ok";
     data["llm-benchmarks.jsonTime"]=lbTime;
    }
    if(lbRemMs<minSecondaryRemMs)minSecondaryRemMs=lbRemMs;
   }else{
    hasDueLlmBench=true;
   }
  }

  bool hasDueCodingPlans=false;
  {
   string cpPath=Path.Combine(cacheDir,"live-coding-plans.json");
   DateTime cpUtc;
   int cpRemMs;
   if(ShouldSkipNetworkFetch(cpPath,CodingPlansTtl,force,utcNow,out cpUtc,out cpRemMs)){
    string cpTime=File.GetLastWriteTime(cpPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["coding-plans.jsonState"]="ok";
     data["coding-plans.jsonTime"]=cpTime;
    }
    if(cpRemMs<minSecondaryRemMs)minSecondaryRemMs=cpRemMs;
   }else{
    hasDueCodingPlans=true;
   }
  }

  bool hasDueApiStatus=false;
  {
   string asPath=Path.Combine(cacheDir,"live-api-status.json");
   DateTime asUtc;
   int asRemMs;
   if(ShouldSkipNetworkFetch(asPath,ApiStatusRadarTtl,force,utcNow,out asUtc,out asRemMs)){
    string asTime=File.GetLastWriteTime(asPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["api-status.jsonState"]="ok";
     data["api-status.jsonTime"]=asTime;
    }
    if(asRemMs<minSecondaryRemMs)minSecondaryRemMs=asRemMs;
   }else{
    hasDueApiStatus=true;
   }
  }

  bool hasDueApiDiscounts=false;
  {
   string adPath=Path.Combine(cacheDir,"live-api-discounts.json");
   DateTime adUtc;
   int adRemMs;
   if(ShouldSkipNetworkFetch(adPath,ApiDiscountsRadarTtl,force,utcNow,out adUtc,out adRemMs)){
    string adTime=File.GetLastWriteTime(adPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["api-discounts.jsonState"]="ok";
     data["api-discounts.jsonTime"]=adTime;
    }
    if(adRemMs<minSecondaryRemMs)minSecondaryRemMs=adRemMs;
   }else{
    hasDueApiDiscounts=true;
   }
  }

  bool hasDueMultimodalMedia=false;
  {
   string mmPath=Path.Combine(cacheDir,"live-media-prices.json");
   DateTime mmUtc;
   int mmRemMs;
   if(ShouldSkipNetworkFetch(mmPath,MultimodalMediaTtl,force,utcNow,out mmUtc,out mmRemMs)){
    string mmTime=File.GetLastWriteTime(mmPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["media-prices.jsonState"]="ok";
     data["media-prices.jsonTime"]=mmTime;
    }
    if(mmRemMs<minSecondaryRemMs)minSecondaryRemMs=mmRemMs;
   }else{
    hasDueMultimodalMedia=true;
   }
  }

  bool hasDueCloudInfra=false;
  {
   string ciPath=Path.Combine(cacheDir,"live-cloud-infra.json");
   DateTime ciUtc;
   int ciRemMs;
   if(ShouldSkipNetworkFetch(ciPath,CloudInfraRadarTtl,force,utcNow,out ciUtc,out ciRemMs)){
    string ciTime=File.GetLastWriteTime(ciPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["cloud-infra.jsonState"]="ok";
     data["cloud-infra.jsonTime"]=ciTime;
    }
    if(ciRemMs<minSecondaryRemMs)minSecondaryRemMs=ciRemMs;
   }else{
    hasDueCloudInfra=true;
   }
  }

  bool hasDueFxPayment=false;
  {
   string fpPath=Path.Combine(cacheDir,"live-fx-payment.json");
   DateTime fpUtc;
   int fpRemMs;
   if(ShouldSkipNetworkFetch(fpPath,FxPaymentRadarTtl,force,utcNow,out fpUtc,out fpRemMs)){
    string fpTime=File.GetLastWriteTime(fpPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["fx-payment.jsonState"]="ok";
     data["fx-payment.jsonTime"]=fpTime;
    }
    if(fpRemMs<minSecondaryRemMs)minSecondaryRemMs=fpRemMs;
   }else{
    hasDueFxPayment=true;
   }
  }

  bool hasDueDomainRadar=false;
  {
   string drPath=Path.Combine(cacheDir,"live-domain-prices.json");
   DateTime drUtc;
   int drRemMs;
   if(ShouldSkipNetworkFetch(drPath,DomainRadarTtl,force,utcNow,out drUtc,out drRemMs)){
    string drTime=File.GetLastWriteTime(drPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["domain-prices.jsonState"]="ok";
     data["domain-prices.jsonTime"]=drTime;
    }
    if(drRemMs<minSecondaryRemMs)minSecondaryRemMs=drRemMs;
   }else{
    hasDueDomainRadar=true;
   }
  }

  bool hasDueSelfHostStacks=false;
  {
   string shPath=Path.Combine(cacheDir,"live-selfhost-stacks.json");
   DateTime shUtc;
   int shRemMs;
   if(ShouldSkipNetworkFetch(shPath,SelfHostStackRadarTtl,force,utcNow,out shUtc,out shRemMs)){
    string shTime=File.GetLastWriteTime(shPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["selfhost-stacks.jsonState"]="ok";
     data["selfhost-stacks.jsonTime"]=shTime;
    }
    if(shRemMs<minSecondaryRemMs)minSecondaryRemMs=shRemMs;
   }else{
    hasDueSelfHostStacks=true;
   }
  }

  bool hasDueSweAgents=false;
  {
   string saPath=Path.Combine(cacheDir,"live-swe-agents.json");
   DateTime saUtc;
   int saRemMs;
   if(ShouldSkipNetworkFetch(saPath,SweAgentRadarTtl,force,utcNow,out saUtc,out saRemMs)){
    string saTime=File.GetLastWriteTime(saPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["swe-agents.jsonState"]="ok";
     data["swe-agents.jsonTime"]=saTime;
    }
    if(saRemMs<minSecondaryRemMs)minSecondaryRemMs=saRemMs;
   }else{
    hasDueSweAgents=true;
   }
  }

  bool hasDueCodingClis=false;
  {
   string ccPath=Path.Combine(cacheDir,"live-coding-clis.json");
   DateTime ccUtc;
   int ccRemMs;
   if(ShouldSkipNetworkFetch(ccPath,CodingCliRadarTtl,force,utcNow,out ccUtc,out ccRemMs)){
    string ccTime=File.GetLastWriteTime(ccPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["coding-clis.jsonState"]="ok";
     data["coding-clis.jsonTime"]=ccTime;
    }
    if(ccRemMs<minSecondaryRemMs)minSecondaryRemMs=ccRemMs;
   }else{
    hasDueCodingClis=true;
   }
  }

  bool hasDueSearchDoc=false;
  {
   string sdPath=Path.Combine(cacheDir,"live-search-doc.json");
   DateTime sdUtc;
   int sdRemMs;
   if(ShouldSkipNetworkFetch(sdPath,SearchDocRadarTtl,force,utcNow,out sdUtc,out sdRemMs)){
    string sdTime=File.GetLastWriteTime(sdPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["search-doc.jsonState"]="ok";
     data["search-doc.jsonTime"]=sdTime;
    }
    if(sdRemMs<minSecondaryRemMs)minSecondaryRemMs=sdRemMs;
   }else{
    hasDueSearchDoc=true;
   }
  }

  bool hasDueIndieSaas=false;
  {
   string isPath=Path.Combine(cacheDir,"live-indie-saas.json");
   DateTime isUtc;
   int isRemMs;
   if(ShouldSkipNetworkFetch(isPath,IndieSaasRadarTtl,force,utcNow,out isUtc,out isRemMs)){
    string isTime=File.GetLastWriteTime(isPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["indie-saas.jsonState"]="ok";
     data["indie-saas.jsonTime"]=isTime;
    }
    if(isRemMs<minSecondaryRemMs)minSecondaryRemMs=isRemMs;
   }else{
    hasDueIndieSaas=true;
   }
  }

  bool hasDueHfEcosystem=false;
  {
   string hePath=Path.Combine(cacheDir,"live-hf-ecosystem.json");
   DateTime heUtc;
   int heRemMs;
   if(ShouldSkipNetworkFetch(hePath,HfEcosystemRadarTtl,force,utcNow,out heUtc,out heRemMs)){
    string heTime=File.GetLastWriteTime(hePath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["hf-ecosystem.jsonState"]="ok";
     data["hf-ecosystem.jsonTime"]=heTime;
    }
    if(heRemMs<minSecondaryRemMs)minSecondaryRemMs=heRemMs;
   }else{
    hasDueHfEcosystem=true;
   }
  }

  bool hasDueFineTuneServerless=false;
  {
   string ftPath=Path.Combine(cacheDir,"live-finetune-serverless.json");
   DateTime ftUtc;
   int ftRemMs;
   if(ShouldSkipNetworkFetch(ftPath,FineTuneServerlessTtl,force,utcNow,out ftUtc,out ftRemMs)){
    string ftTime=File.GetLastWriteTime(ftPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["finetune-serverless.jsonState"]="ok";
     data["finetune-serverless.jsonTime"]=ftTime;
    }
    if(ftRemMs<minSecondaryRemMs)minSecondaryRemMs=ftRemMs;
   }else{
    hasDueFineTuneServerless=true;
   }
  }

  bool hasDueAgentSandboxes=false;
  {
   string asbPath=Path.Combine(cacheDir,"live-agent-sandboxes.json");
   DateTime asbUtc;
   int asbRemMs;
   if(ShouldSkipNetworkFetch(asbPath,AgentSandboxRadarTtl,force,utcNow,out asbUtc,out asbRemMs)){
    string asbTime=File.GetLastWriteTime(asbPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["agent-sandboxes.jsonState"]="ok";
     data["agent-sandboxes.jsonTime"]=asbTime;
    }
    if(asbRemMs<minSecondaryRemMs)minSecondaryRemMs=asbRemMs;
   }else{
    hasDueAgentSandboxes=true;
   }
  }

  bool hasDueLocalHardware=false;
  {
   string hwPath=Path.Combine(cacheDir,"live-local-hardware.json");
   DateTime hwUtc;
   int hwRemMs;
   if(ShouldSkipNetworkFetch(hwPath,LocalHardwareRoiTtl,force,utcNow,out hwUtc,out hwRemMs)){
    string hwTime=File.GetLastWriteTime(hwPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["local-hardware.jsonState"]="ok";
     data["local-hardware.jsonTime"]=hwTime;
    }
    if(hwRemMs<minSecondaryRemMs)minSecondaryRemMs=hwRemMs;
   }else{
    hasDueLocalHardware=true;
   }
  }

  bool hasDueProxyRoutes=false;
  {
   string prPath=Path.Combine(cacheDir,"live-proxy-routes.json");
   DateTime prUtc;
   int prRemMs;
   if(ShouldSkipNetworkFetch(prPath,ProxyRouteRadarTtl,force,utcNow,out prUtc,out prRemMs)){
    string prTime=File.GetLastWriteTime(prPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["proxy-routes.jsonState"]="ok";
     data["proxy-routes.jsonTime"]=prTime;
    }
    if(prRemMs<minSecondaryRemMs)minSecondaryRemMs=prRemMs;
   }else{
    hasDueProxyRoutes=true;
   }
  }

  bool hasDueCnBigTech=false;
  {
   string btPath=Path.Combine(cacheDir,"live-cn-bigtech.json");
   DateTime btUtc;
   int btRemMs;
   if(ShouldSkipNetworkFetch(btPath,CnBigTechPromoTtl,force,utcNow,out btUtc,out btRemMs)){
    string btTime=File.GetLastWriteTime(btPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["cn-bigtech.jsonState"]="ok";
     data["cn-bigtech.jsonTime"]=btTime;
    }
    if(btRemMs<minSecondaryRemMs)minSecondaryRemMs=btRemMs;
   }else{
    hasDueCnBigTech=true;
   }
  }

  bool hasDueCreditsPerks=false;
  {
   string cpPath=Path.Combine(cacheDir,"live-credits-perks.json");
   DateTime cpUtc;
   int cpRemMs;
   if(ShouldSkipNetworkFetch(cpPath,CreditsPerksRadarTtl,force,utcNow,out cpUtc,out cpRemMs)){
    string cpTime=File.GetLastWriteTime(cpPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["credits-perks.jsonState"]="ok";
     data["credits-perks.jsonTime"]=cpTime;
    }
    if(cpRemMs<minSecondaryRemMs)minSecondaryRemMs=cpRemMs;
   }else{
    hasDueCreditsPerks=true;
   }
  }

  bool hasDueRealtimeVoice=false;
  {
   string rvPath=Path.Combine(cacheDir,"live-realtime-voice.json");
   DateTime rvUtc;
   int rvRemMs;
   if(ShouldSkipNetworkFetch(rvPath,RealtimeVoiceTtl,force,utcNow,out rvUtc,out rvRemMs)){
    string rvTime=File.GetLastWriteTime(rvPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["realtime-voice.jsonState"]="ok";
     data["realtime-voice.jsonTime"]=rvTime;
    }
    if(rvRemMs<minSecondaryRemMs)minSecondaryRemMs=rvRemMs;
   }else{
    hasDueRealtimeVoice=true;
   }
  }

  bool hasDueCdnStorage=false;
  {
   string csPath=Path.Combine(cacheDir,"live-cdn-storage.json");
   DateTime csUtc;
   int csRemMs;
   if(ShouldSkipNetworkFetch(csPath,CdnStorageRadarTtl,force,utcNow,out csUtc,out csRemMs)){
    string csTime=File.GetLastWriteTime(csPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["cdn-storage.jsonState"]="ok";
     data["cdn-storage.jsonTime"]=csTime;
    }
    if(csRemMs<minSecondaryRemMs)minSecondaryRemMs=csRemMs;
   }else{
    hasDueCdnStorage=true;
   }
  }

  bool hasDueCreativeWorkflows=false;
  {
   string cwfPath=Path.Combine(cacheDir,"live-creative-workflows.json");
   DateTime cwfUtc;
   int cwfRemMs;
   if(ShouldSkipNetworkFetch(cwfPath,ComfyCreativeTtl,force,utcNow,out cwfUtc,out cwfRemMs)){
    string cwfTime=File.GetLastWriteTime(cwfPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["creative-workflows.jsonState"]="ok";
     data["creative-workflows.jsonTime"]=cwfTime;
    }
    if(cwfRemMs<minSecondaryRemMs)minSecondaryRemMs=cwfRemMs;
   }else{
    hasDueCreativeWorkflows=true;
   }
  }

  bool hasDueOverseasESim=false;
  {
   string esimPath=Path.Combine(cacheDir,"live-esim-roaming.json");
   DateTime esimUtc;
   int esimRemMs;
   if(ShouldSkipNetworkFetch(esimPath,OverseasESimTtl,force,utcNow,out esimUtc,out esimRemMs)){
    string esimTime=File.GetLastWriteTime(esimPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["esim-roaming.jsonState"]="ok";
     data["esim-roaming.jsonTime"]=esimTime;
    }
    if(esimRemMs<minSecondaryRemMs)minSecondaryRemMs=esimRemMs;
   }else{
    hasDueOverseasESim=true;
   }
  }

  bool hasDueEvalSecurity=false;
  {
   string evsPath=Path.Combine(cacheDir,"live-eval-security.json");
   DateTime evsUtc;
   int evsRemMs;
   if(ShouldSkipNetworkFetch(evsPath,AiEvalGuardrailTtl,force,utcNow,out evsUtc,out evsRemMs)){
    string evsTime=File.GetLastWriteTime(evsPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["eval-security.jsonState"]="ok";
     data["eval-security.jsonTime"]=evsTime;
    }
    if(evsRemMs<minSecondaryRemMs)minSecondaryRemMs=evsRemMs;
   }else{
    hasDueEvalSecurity=true;
   }
  }

  bool hasDueEdgeOnDevice=false;
  {
   string eaiPath=Path.Combine(cacheDir,"live-edge-ondevice.json");
   DateTime eaiUtc;
   int eaiRemMs;
   if(ShouldSkipNetworkFetch(eaiPath,EdgeOnDeviceAiTtl,force,utcNow,out eaiUtc,out eaiRemMs)){
    string eaiTime=File.GetLastWriteTime(eaiPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["edge-ondevice.jsonState"]="ok";
     data["edge-ondevice.jsonTime"]=eaiTime;
    }
    if(eaiRemMs<minSecondaryRemMs)minSecondaryRemMs=eaiRemMs;
   }else{
    hasDueEdgeOnDevice=true;
   }
  }

  bool hasDueCicdPaas=false;
  {
   string ccpPath=Path.Combine(cacheDir,"live-cicd-paas.json");
   DateTime ccpUtc;
   int ccpRemMs;
   if(ShouldSkipNetworkFetch(ccpPath,CicdPaasRadarTtl,force,utcNow,out ccpUtc,out ccpRemMs)){
    string ccpTime=File.GetLastWriteTime(ccpPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["cicd-paas.jsonState"]="ok";
     data["cicd-paas.jsonTime"]=ccpTime;
    }
    if(ccpRemMs<minSecondaryRemMs)minSecondaryRemMs=ccpRemMs;
   }else{
    hasDueCicdPaas=true;
   }
  }

  bool hasDueRagTco=false;
  {
   string rgtPath=Path.Combine(cacheDir,"live-rag-tco.json");
   DateTime rgtUtc;
   int rgtRemMs;
   if(ShouldSkipNetworkFetch(rgtPath,VectorRagTcoTtl,force,utcNow,out rgtUtc,out rgtRemMs)){
    string rgtTime=File.GetLastWriteTime(rgtPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["rag-tco.jsonState"]="ok";
     data["rag-tco.jsonTime"]=rgtTime;
    }
    if(rgtRemMs<minSecondaryRemMs)minSecondaryRemMs=rgtRemMs;
   }else{
    hasDueRagTco=true;
   }
  }

  bool hasDueDocParseSynth=false;
  {
   string dpsPath=Path.Combine(cacheDir,"live-docparse-synth.json");
   DateTime dpsUtc;
   int dpsRemMs;
   if(ShouldSkipNetworkFetch(dpsPath,DocParseSynthTtl,force,utcNow,out dpsUtc,out dpsRemMs)){
    string dpsTime=File.GetLastWriteTime(dpsPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["docparse-synth.jsonState"]="ok";
     data["docparse-synth.jsonTime"]=dpsTime;
    }
    if(dpsRemMs<minSecondaryRemMs)minSecondaryRemMs=dpsRemMs;
   }else{
    hasDueDocParseSynth=true;
   }
  }

  bool hasDueLlmObservability=false;
  {
   string loPath=Path.Combine(cacheDir,"live-llm-observability.json");
   DateTime loUtc;
   int loRemMs;
   if(ShouldSkipNetworkFetch(loPath,LlmObservabilityTtl,force,utcNow,out loUtc,out loRemMs)){
    string loTime=File.GetLastWriteTime(loPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["llm-observability.jsonState"]="ok";
     data["llm-observability.jsonTime"]=loTime;
    }
    if(loRemMs<minSecondaryRemMs)minSecondaryRemMs=loRemMs;
   }else{
    hasDueLlmObservability=true;
   }
  }

  bool hasDueServerlessDb=false;
  {
   string sdbPath=Path.Combine(cacheDir,"live-serverless-db.json");
   DateTime sdbUtc;
   int sdbRemMs;
   if(ShouldSkipNetworkFetch(sdbPath,ServerlessDbTtl,force,utcNow,out sdbUtc,out sdbRemMs)){
    string sdbTime=File.GetLastWriteTime(sdbPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["serverless-db.jsonState"]="ok";
     data["serverless-db.jsonTime"]=sdbTime;
    }
    if(sdbRemMs<minSecondaryRemMs)minSecondaryRemMs=sdbRemMs;
   }else{
    hasDueServerlessDb=true;
   }
  }

  bool hasDueAgentWorkflows=false;
  {
   string awPath=Path.Combine(cacheDir,"live-agent-workflows.json");
   DateTime awUtc;
   int awRemMs;
   if(ShouldSkipNetworkFetch(awPath,AgentWorkflowsTtl,force,utcNow,out awUtc,out awRemMs)){
    string awTime=File.GetLastWriteTime(awPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["agent-workflows.jsonState"]="ok";
     data["agent-workflows.jsonTime"]=awTime;
    }
    if(awRemMs<minSecondaryRemMs)minSecondaryRemMs=awRemMs;
   }else{
    hasDueAgentWorkflows=true;
   }
  }

  bool hasDueQueueCacheAlt=false;
  {
   string qcaPath=Path.Combine(cacheDir,"live-queue-cache-alt.json");
   DateTime qcaUtc;
   int qcaRemMs;
   if(ShouldSkipNetworkFetch(qcaPath,QueueCacheAltTtl,force,utcNow,out qcaUtc,out qcaRemMs)){
    string qcaTime=File.GetLastWriteTime(qcaPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["queue-cache-alt.jsonState"]="ok";
     data["queue-cache-alt.jsonTime"]=qcaTime;
    }
    if(qcaRemMs<minSecondaryRemMs)minSecondaryRemMs=qcaRemMs;
   }else{
    hasDueQueueCacheAlt=true;
   }
  }

  bool hasDueAiGatewayHub=false;
  {
   string aigwPath=Path.Combine(cacheDir,"live-ai-gateway-hub.json");
   DateTime aigwUtc;
   int aigwRemMs;
   if(ShouldSkipNetworkFetch(aigwPath,AiGatewayHubTtl,force,utcNow,out aigwUtc,out aigwRemMs)){
    string aigwTime=File.GetLastWriteTime(aigwPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["ai-gateway-hub.jsonState"]="ok";
     data["ai-gateway-hub.jsonTime"]=aigwTime;
    }
    if(aigwRemMs<minSecondaryRemMs)minSecondaryRemMs=aigwRemMs;
   }else{
    hasDueAiGatewayHub=true;
   }
  }

  bool hasDueSearchLogAlt=false;
  {
   string slaPath=Path.Combine(cacheDir,"live-search-log-alt.json");
   DateTime slaUtc;
   int slaRemMs;
   if(ShouldSkipNetworkFetch(slaPath,SearchLogAltTtl,force,utcNow,out slaUtc,out slaRemMs)){
    string slaTime=File.GetLastWriteTime(slaPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["search-log-alt.jsonState"]="ok";
     data["search-log-alt.jsonTime"]=slaTime;
    }
    if(slaRemMs<minSecondaryRemMs)minSecondaryRemMs=slaRemMs;
   }else{
    hasDueSearchLogAlt=true;
   }
  }

  bool hasDueZeroTrustAuthAlt=false;
  {
   string ztPath=Path.Combine(cacheDir,"live-zerotrust-auth-alt.json");
   DateTime ztUtc;
   int ztRemMs;
   if(ShouldSkipNetworkFetch(ztPath,ZeroTrustAuthAltTtl,force,utcNow,out ztUtc,out ztRemMs)){
    string ztTime=File.GetLastWriteTime(ztPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["zerotrust-auth-alt.jsonState"]="ok";
     data["zerotrust-auth-alt.jsonTime"]=ztTime;
    }
    if(ztRemMs<minSecondaryRemMs)minSecondaryRemMs=ztRemMs;
   }else{
    hasDueZeroTrustAuthAlt=true;
   }
  }

  bool hasDueWafEdgeAlt=false;
  {
   string wafPath=Path.Combine(cacheDir,"live-waf-edge-alt.json");
   DateTime wafUtc;
   int wafRemMs;
   if(ShouldSkipNetworkFetch(wafPath,WafEdgeAltTtl,force,utcNow,out wafUtc,out wafRemMs)){
    string wafTime=File.GetLastWriteTime(wafPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["waf-edge-alt.jsonState"]="ok";
     data["waf-edge-alt.jsonTime"]=wafTime;
    }
    if(wafRemMs<minSecondaryRemMs)minSecondaryRemMs=wafRemMs;
   }else{
    hasDueWafEdgeAlt=true;
   }
  }

  bool hasDueBackupDrAlt=false;
  {
   string bdrPath=Path.Combine(cacheDir,"live-backup-dr-alt.json");
   DateTime bdrUtc;
   int bdrRemMs;
   if(ShouldSkipNetworkFetch(bdrPath,BackupDrAltTtl,force,utcNow,out bdrUtc,out bdrRemMs)){
    string bdrTime=File.GetLastWriteTime(bdrPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["backup-dr-alt.jsonState"]="ok";
     data["backup-dr-alt.jsonTime"]=bdrTime;
    }
    if(bdrRemMs<minSecondaryRemMs)minSecondaryRemMs=bdrRemMs;
   }else{
    hasDueBackupDrAlt=true;
   }
  }

  bool hasDueLlmServingEngines=false;
  {
   string lsePath=Path.Combine(cacheDir,"live-llm-serving-engines.json");
   DateTime lseUtc;
   int lseRemMs;
   if(ShouldSkipNetworkFetch(lsePath,LlmServingEngineTtl,force,utcNow,out lseUtc,out lseRemMs)){
    string lseTime=File.GetLastWriteTime(lsePath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["llm-serving-engines.jsonState"]="ok";
     data["llm-serving-engines.jsonTime"]=lseTime;
    }
    if(lseRemMs<minSecondaryRemMs)minSecondaryRemMs=lseRemMs;
   }else{
    hasDueLlmServingEngines=true;
   }
  }

  bool hasDueProductAnalyticsAlt=false;
  {
   string pafPath=Path.Combine(cacheDir,"live-product-analytics-alt.json");
   DateTime pafUtc;
   int pafRemMs;
   if(ShouldSkipNetworkFetch(pafPath,ProductAnalyticsAltTtl,force,utcNow,out pafUtc,out pafRemMs)){
    string pafTime=File.GetLastWriteTime(pafPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["product-analytics-alt.jsonState"]="ok";
     data["product-analytics-alt.jsonTime"]=pafTime;
    }
    if(pafRemMs<minSecondaryRemMs)minSecondaryRemMs=pafRemMs;
   }else{
    hasDueProductAnalyticsAlt=true;
   }
  }

  bool hasDueHelpdeskCrmAlt=false;
  {
   string hcrPath=Path.Combine(cacheDir,"live-helpdesk-crm-alt.json");
   DateTime hcrUtc;
   int hcrRemMs;
   if(ShouldSkipNetworkFetch(hcrPath,AiHelpdeskCrmTtl,force,utcNow,out hcrUtc,out hcrRemMs)){
    string hcrTime=File.GetLastWriteTime(hcrPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["helpdesk-crm-alt.jsonState"]="ok";
     data["helpdesk-crm-alt.jsonTime"]=hcrTime;
    }
    if(hcrRemMs<minSecondaryRemMs)minSecondaryRemMs=hcrRemMs;
   }else{
    hasDueHelpdeskCrmAlt=true;
   }
  }

  bool hasDueDailyDigest=false;
  {
   string ddPath=Path.Combine(cacheDir,"live-daily-digest.json");
   DateTime ddUtc;
   int ddRemMs;
   bool ddFresh=ShouldSkipNetworkFetch(ddPath,DailyDigestRadarTtl,force,utcNow,out ddUtc,out ddRemMs);
   if(ddFresh){
    bool marketUpdatedAfterDigest=false;
    try{
     string mktPath=Path.Combine(cacheDir,"markets-v1.json");
     if(File.Exists(mktPath)&&File.GetLastWriteTimeUtc(mktPath)>ddUtc)marketUpdatedAfterDigest=true;
    }catch(Exception){}
    if(marketUpdatedAfterDigest){
     hasDueDailyDigest=true;
    }else{
     string ddTime=File.GetLastWriteTime(ddPath).ToString("MM-dd HH:mm");
     lock(liveCacheSync){
      data["daily-digest.jsonState"]="ok";
      data["daily-digest.jsonTime"]=ddTime;
     }
     if(ddRemMs<minSecondaryRemMs)minSecondaryRemMs=ddRemMs;
    }
   }else{
    hasDueDailyDigest=true;
   }
  }

  bool hasDueSystemTelemetry=false;
  {
   string stPath=Path.Combine(cacheDir,"live-system-telemetry.json");
   DateTime stUtc;
   int stRemMs;
   if(ShouldSkipNetworkFetch(stPath,SystemTelemetryTtl,force,utcNow,out stUtc,out stRemMs)){
    string stTime=File.GetLastWriteTime(stPath).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["system-telemetry.jsonState"]="ok";
     data["system-telemetry.jsonTime"]=stTime;
    }
    if(stRemMs<minSecondaryRemMs)minSecondaryRemMs=stRemMs;
   }else{
    hasDueSystemTelemetry=true;
   }
  }

  if(skipProducts&&dueSecondary.Count==0&&!hasDueJournalDiscovery&&!hasDueDiscoveryCatalog&&!hasDueModelRadar&&!hasDueExpandedTech&&!hasDueGpuRadar&&!hasDueLocalGguf&&!hasDueLlmBench&&!hasDueCodingPlans&&!hasDueApiStatus&&!hasDueApiDiscounts&&!hasDueMultimodalMedia&&!hasDueCloudInfra&&!hasDueFxPayment&&!hasDueDomainRadar&&!hasDueSelfHostStacks&&!hasDueSweAgents&&!hasDueCodingClis&&!hasDueSearchDoc&&!hasDueIndieSaas&&!hasDueHfEcosystem&&!hasDueFineTuneServerless&&!hasDueAgentSandboxes&&!hasDueLocalHardware&&!hasDueProxyRoutes&&!hasDueCnBigTech&&!hasDueCreditsPerks&&!hasDueRealtimeVoice&&!hasDueCdnStorage&&!hasDueCreativeWorkflows&&!hasDueOverseasESim&&!hasDueEvalSecurity&&!hasDueEdgeOnDevice&&!hasDueCicdPaas&&!hasDueRagTco&&!hasDueDocParseSynth&&!hasDueLlmObservability&&!hasDueServerlessDb&&!hasDueAgentWorkflows&&!hasDueQueueCacheAlt&&!hasDueAiGatewayHub&&!hasDueSearchLogAlt&&!hasDueZeroTrustAuthAlt&&!hasDueWafEdgeAlt&&!hasDueBackupDrAlt&&!hasDueLlmServingEngines&&!hasDueProductAnalyticsAlt&&!hasDueHelpdeskCrmAlt&&!hasDueDailyDigest&&!hasDueSystemTelemetry){
   string prodTime=File.GetLastWriteTime(prodFile).ToString("MM-dd HH:mm");
   lock(liveCacheSync){
    data["local.jsonState"]="ok";
    data["local.jsonTime"]=prodTime;
   }
   string cachedState=FormatCachedProductsStatus(prodFile);
   int cycleRemMs=3600000-(int)(utcNow-prodWriteUtc).TotalMilliseconds;
   int shortestActiveRemMs=minSecondaryRemMs<int.MaxValue?Math.Min(cycleRemMs,minSecondaryRemMs):cycleRemMs;
   int nextInterval=ComputeNextSyncIntervalMs(shortestActiveRemMs);
   timer.Stop();
   timer.Interval=nextInterval;
   timer.Start();
   Push(cachedState);
   if(!IsDisposed)await Task.Run(()=>CheckSubscriptionExpiryAlerts());
   return;
  }

  busy=true;timer.Stop();
  if(force||!skipProducts)offerCache.Clear();
  Push("正在同步报价");
  string state=lastStatus;
  bool performedNetworkSync=false;
  bool productsFailed=false;
  try{
   if(skipProducts){
    string prodTime=File.GetLastWriteTime(prodFile).ToString("MM-dd HH:mm");
    lock(liveCacheSync){
     data["local.jsonState"]="ok";
     data["local.jsonTime"]=prodTime;
    }
    state=FormatCachedProductsStatus(prodFile);
   }else{
    performedNetworkSync=true;
    try{
     string raw=await FetchHttpStringAsync(api+"products?limit=100");
     if(IsDisposed)return;
     var obj=Codec().Deserialize<Dictionary<string,object>>(raw);
     if(!obj.ContainsKey("snapshot_at")||Convert.ToInt32(obj["offer_count"])<=0||((System.Collections.ICollection)obj["items"]).Count==0)throw new InvalidDataException();
     Directory.CreateDirectory(cacheDir);
     ulong newHash=ComputeContentFingerprint(raw);
     ulong oldHash;
     bool changed=!File.Exists(prodFile);
     if(!changed){
      bool hasHash;
      lock(liveCacheSync){hasHash=fileContentHashes.TryGetValue("local.json",out oldHash);}
      if(hasHash){
       changed=oldHash!=newHash;
      }else{
       oldHash=ComputeContentFingerprint(File.ReadAllText(prodFile));
       lock(liveCacheSync){fileContentHashes["local.json"]=oldHash;}
       changed=oldHash!=newHash;
      }
     }
     if(changed){
      RecordPrices("local.json",raw);
      SaveAtomicUtf8(prodFile,raw);
      lock(liveCacheSync){fileContentHashes["local.json"]=newHash;}
     }else{
      try{File.SetLastWriteTimeUtc(prodFile,DateTime.UtcNow);}catch(Exception){}
     }
     await Task.Run(()=>CheckPriceTargetAlerts(raw));
     if(IsDisposed)return;
     string nowStamp=DateTime.Now.ToString("MM-dd HH:mm");
     lock(liveCacheSync){
      if(hasActiveView)data["local.json"]=raw;
      data["local.jsonState"]="ok";
      data["local.jsonTime"]=nowStamp;
     }
     state="在线 · "+obj["offer_count"]+" 条报价 · "+DateTime.Now.ToString("HH:mm")+" 同步";
    }catch(Exception ex){
     if(IsDisposed)return;
     productsFailed=true;
     lock(liveCacheSync){data["local.jsonState"]="error";}
     state="报价同步失败，显示缓存 · 3 分钟后重试";
     File.WriteAllText(Path.Combine(dir,"live-error.txt"),ex.ToString());
     timer.Interval=180000;
    }
   }
   if(dueSecondary.Count>0){
    performedNetworkSync=true;
    using(var syncGate=new System.Threading.SemaphoreSlim(MaxConcurrentFeedFetches,MaxConcurrentFeedFetches)){
     var tasks=new List<Task>(dueSecondary.Count);
     for(int i=0;i<dueSecondary.Count;i++){
      var work=dueSecondary[i];
      tasks.Add(RunThrottledAsync(syncGate,work));
     }
     await Task.WhenAll(tasks);
    }
   }
   if(hasDueJournalDiscovery||force){
    performedNetworkSync=true;
    await SyncJournalAndDiscoveryFeedsAsync(force);
   }
   if(hasDueDiscoveryCatalog||force){
    performedNetworkSync=true;
    await SyncDiscoveryCatalogFeedsAsync(force);
   }
   if(hasDueModelRadar||force){
    performedNetworkSync=true;
    await SyncModelRadarAsync(force);
   }
   if(hasDueExpandedTech||force){
    performedNetworkSync=true;
    await SyncExpandedTechAndSkillsAsync(force);
   }
   if(hasDueGpuRadar||force){
    performedNetworkSync=true;
    await SyncGpuRadarAsync(force);
   }
   if(hasDueLocalGguf||force){
    performedNetworkSync=true;
    try{
     await SyncLocalGgufRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueLlmBench||force){
    performedNetworkSync=true;
    try{
     await SyncLlmBenchRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueCodingPlans||force){
    performedNetworkSync=true;
    await SyncCodingPlansRadarAsync(force);
   }
   if(hasDueApiStatus||force){
    performedNetworkSync=true;
    try{
     await SyncApiStatusRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueCloudInfra||force){
    performedNetworkSync=true;
    try{
     await SyncCloudInfraRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueApiDiscounts||force){
    performedNetworkSync=true;
    try{
     await SyncApiDiscountsRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueMultimodalMedia||force){
    performedNetworkSync=true;
    try{
     await SyncMultimodalMediaRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueFxPayment||force){
    performedNetworkSync=true;
    try{
     await SyncFxPaymentRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueDomainRadar||force){
    performedNetworkSync=true;
    try{
     await SyncDomainRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueSelfHostStacks||force){
    performedNetworkSync=true;
    try{
     await SyncSelfHostStackRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueSweAgents||force){
    performedNetworkSync=true;
    try{
     await SyncSweAgentRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueCodingClis||force){
    performedNetworkSync=true;
    try{
     await SyncCodingCliRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueSearchDoc||force){
    performedNetworkSync=true;
    try{
     await SyncSearchDocRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueIndieSaas||force){
    performedNetworkSync=true;
    try{
     await SyncIndieSaasRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueHfEcosystem||force){
    performedNetworkSync=true;
    try{
     await SyncHfEcosystemRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueFineTuneServerless||force){
    performedNetworkSync=true;
    try{
     await SyncFineTuneServerlessRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueAgentSandboxes||force){
    performedNetworkSync=true;
    try{
     await SyncAgentSandboxRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueLocalHardware||force){
    performedNetworkSync=true;
    try{
     await SyncLocalHardwareRoiRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueProxyRoutes||force){
    performedNetworkSync=true;
    try{
     await SyncProxyRouteRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueCnBigTech||force){
    performedNetworkSync=true;
    try{
     await SyncCnBigTechPromoRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueCreditsPerks||force){
    performedNetworkSync=true;
    try{
     await SyncCreditsPerksRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueRealtimeVoice||force){
    performedNetworkSync=true;
    try{
     await SyncRealtimeVoiceRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueCdnStorage||force){
    performedNetworkSync=true;
    try{
     await SyncCdnStorageRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueCreativeWorkflows||force){
    performedNetworkSync=true;
    try{
     await SyncComfyCreativeRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueOverseasESim||force){
    performedNetworkSync=true;
    try{
     await SyncOverseasESimRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueEvalSecurity||force){
    performedNetworkSync=true;
    try{
     await SyncAiEvalGuardrailRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueEdgeOnDevice||force){
    performedNetworkSync=true;
    try{
     await SyncEdgeOnDeviceAiRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueCicdPaas||force){
    performedNetworkSync=true;
    try{
     await SyncCicdPaasRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueRagTco||force){
    performedNetworkSync=true;
    try{
     await SyncVectorRagTcoRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueDocParseSynth||force){
    performedNetworkSync=true;
    try{
     await SyncDocParseSynthRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueLlmObservability||force){
    performedNetworkSync=true;
    try{
     await SyncLlmObservabilityRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueServerlessDb||force){
    performedNetworkSync=true;
    try{
     await SyncServerlessDbRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueAgentWorkflows||force){
    performedNetworkSync=true;
    try{
     await SyncAgentWorkflowsRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueQueueCacheAlt||force){
    performedNetworkSync=true;
    try{
     await SyncQueueCacheAltRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueAiGatewayHub||force){
    performedNetworkSync=true;
    try{
     await SyncAiGatewayHubRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueSearchLogAlt||force){
    performedNetworkSync=true;
    try{
     await SyncSearchLogAltRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueZeroTrustAuthAlt||force){
    performedNetworkSync=true;
    try{
     await SyncZeroTrustAuthAltRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueWafEdgeAlt||force){
    performedNetworkSync=true;
    try{
     await SyncWafEdgeAltRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueBackupDrAlt||force){
    performedNetworkSync=true;
    try{
     await SyncBackupDrAltRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueLlmServingEngines||force){
    performedNetworkSync=true;
    try{
     await SyncLlmServingEnginesRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueProductAnalyticsAlt||force){
    performedNetworkSync=true;
    try{
     await SyncProductAnalyticsAltRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueHelpdeskCrmAlt||force){
    performedNetworkSync=true;
    try{
     await SyncAiHelpdeskCrmRadarAsync(force);
    }catch(Exception){}
   }
   if(hasDueDailyDigest||force||performedNetworkSync){
    try{
     await Task.Run(()=>SyncDailyDigestFromDisk(force||performedNetworkSync));
    }catch(Exception){}
   }
   if(hasDueSystemTelemetry||force||performedNetworkSync){
    try{
     await Task.Run(()=>SyncSystemTelemetryFromDisk(force||performedNetworkSync));
    }catch(Exception){}
   }
   if(!IsDisposed){
    await Task.Run(()=>CheckSubscriptionExpiryAlerts());
   }
  }finally{
   busy=false;
  }
  if(!IsDisposed){
   if(!productsFailed){
    int elapsedMs=Math.Max(0,(int)(DateTime.UtcNow-utcNow).TotalMilliseconds);
    int shortestActiveRemMs=minSecondaryRemMs<int.MaxValue?Math.Max(1,minSecondaryRemMs-elapsedMs):0;
    timer.Interval=ComputeNextSyncIntervalMs(shortestActiveRemMs);
   }
   Push(state);
   timer.Start();
   if(performedNetworkSync&&!Visible)CompactMemory(true);
  }
 }
 internal static bool IsAllowedOfferPath(string path){
  if(string.IsNullOrEmpty(path)||!offerPathRegex.IsMatch(path))return false;
  if(path.Contains(".."))return false;
  if(path.IndexOf("%2e",StringComparison.OrdinalIgnoreCase)>=0
   ||path.IndexOf("%2f",StringComparison.OrdinalIgnoreCase)>=0
   ||path.IndexOf("%5c",StringComparison.OrdinalIgnoreCase)>=0)return false;
  return true;
 }
 internal static bool IsValidOfferPayload(object parsed){
  var dict=parsed as Dictionary<string,object>;
  if(dict!=null)return dict.ContainsKey("items")||dict.ContainsKey("id")||dict.ContainsKey("shop_token")||dict.ContainsKey("slug")||dict.ContainsKey("token")||dict.ContainsKey("offers");
  return parsed is object[];
 }
 async void Message(object sender,CoreWebView2WebMessageReceivedEventArgs args){
  try{
   var source=view;if(source==null||sender!=source.CoreWebView2||args.Source!=home)return;
   string msg=args.TryGetWebMessageAsString();if(string.IsNullOrEmpty(msg))return;
   if(msg.StartsWith("frame:")){FrameAction(msg.Substring(6));return;}
   if(msg=="theme:dark"||msg=="theme:light"){
    isDarkTheme=msg=="theme:dark";
    if(IsHandleCreated&&!IsDisposed)ApplyWindowThemeTint(isDarkTheme);
    return;
   }
   if(msg=="markets"){marketOpen=true;SendBoards(false);return;}
   if(msg=="markets-close"){marketOpen=false;return;}
   if(msg=="markets-refresh"){marketOpen=true;if(marketBusy){SendBoards(false);return;}await SyncMarkets(true);return;}
   if(msg=="load"){
    uiReady=true;previousHashes=null;marketOpen=false;lastSentMarketFileUtc=DateTime.MinValue;inFlightMarketFileUtc=DateTime.MinValue;inFlightMarketView=null;
    if(!hasFullRawFeeds)LoadInitialFeedsIntoData();
    ReplayHistory();Push(lastStatus);RssPush(rssStatus);SendAlerts();return;
   }
   if(msg.StartsWith("ack:")){string n=msg.Substring(4);if(ackFileRegex.IsMatch(n)){try{File.Delete(Path.Combine(Backlog,n));}catch(IOException){}}return;}
   if(msg.StartsWith("origin-read:")){
    string target=msg.Substring(12);
    var post=filtered.Find(x=>x.url==target)??posts.Find(x=>x.url==target)??filtered.Find(x=>string.Equals(x.url,target,StringComparison.OrdinalIgnoreCase))??posts.Find(x=>string.Equals(x.url,target,StringComparison.OrdinalIgnoreCase));
    string text=post!=null&&post.body!=null?post.body:await ReadOriginBodyAsync(target);
    if(text==null)text=post!=null&&!string.IsNullOrEmpty(post.summary)?post.summary:"本地记录已更新，请重新打开。";
    if(source==view&&CanPost)view.CoreWebView2.PostWebMessageAsJson(Codec().Serialize(new{originText=text,url=target}));
    return;
   }
   if(msg=="origin-refresh"){await UpdateOrigin(true);return;}
   if(msg=="refresh"){offerCache.Clear();await Task.WhenAll(Sync(true),UpdateOrigin(true),SyncMarkets(true));return;}
   if(msg.StartsWith("targets|")){UpdatePriceTargetsFromJson(msg.Substring(8));return;}
   if(msg.StartsWith("ledger|")){string ledgerPayload=msg.Substring(7);await Task.Run(()=>UpdateSubscriptionLedgerFromJson(ledgerPayload));return;}
   if(msg.StartsWith("backup-save|")){
    string backupPayload=msg.Substring(12);
    BeginInvoke((Action)(()=>HandleBackupSave(source,backupPayload)));
    return;
   }
   if(msg=="backup-load"){
    BeginInvoke((Action)(()=>HandleBackupLoad(source)));
    return;
   }
   if(msg.StartsWith("read:")){External(msg.Substring(5));return;}
   var p=msg.Split(new[]{'|'},4);
   int id;
   if(p.Length!=4||p[0]!="offer"||!int.TryParse(p[1],out id)||id<1||p[3].Length>4096
    ||p[3].IndexOf('\r')>=0||p[3].IndexOf('\n')>=0||p[3].IndexOf('#')>=0
    ||!IsAllowedOfferPath(p[2]))return;
   string cacheKey=string.IsNullOrEmpty(p[3])?p[2]:p[2]+"?"+p[3];
   string result;
   if(!offerCache.TryGet(cacheKey,out result)){
    result="null";
    try{
     var raw=await FetchHttpStringAsync(api+cacheKey);
     if(IsValidOfferPayload(Codec().DeserializeObject(raw))){
      result=raw.Trim();
      offerCache.Set(cacheKey,result);
     }
    }catch(Exception){ }
   }
   if(source==view&&CanPost)view.CoreWebView2.PostWebMessageAsJson("{\"offerReply\":"+id+",\"result\":"+result+"}");
  }catch(Exception ex){
   Debug.WriteLine(ex.Message);
  }
 }

 void PostBackupReply(WebView2 source,object replyObj){
  if(!IsDisposed&&source==view&&CanPost){
   try{
    view.CoreWebView2.PostWebMessageAsJson(Codec().Serialize(replyObj));
   }catch(Exception){}
  }
 }

 void HandleBackupSave(WebView2 source,string payload){
  if(IsDisposed||source!=view||backupDialogOpen)return;
  if(string.IsNullOrWhiteSpace(payload)||Encoding.UTF8.GetByteCount(payload)>MaxBackupFileBytes||!IsLikelyValidJson(payload)){
   PostBackupReply(source,new{backupReply="error",message="备份数据无效或超出 8MB 限制"});
   return;
  }
  try{
   if(Codec().DeserializeObject(payload)==null){
    PostBackupReply(source,new{backupReply="error",message="备份 JSON 解析失败"});
    return;
   }
  }catch(Exception){
   PostBackupReply(source,new{backupReply="error",message="备份 JSON 格式错误"});
   return;
  }
  backupDialogOpen=true;
  try{
   using(var dlg=new SaveFileDialog{
    Title="导出实时比价配置备份",
    Filter="JSON 备份文件 (*.json)|*.json",
    DefaultExt="json",
    AddExtension=true,
    OverwritePrompt=true,
    FileName="实时比价备份_"+DateTime.Now.ToString("yyyyMMdd",CultureInfo.InvariantCulture)+".json"
   }){
    if(dlg.ShowDialog(this)!=DialogResult.OK||string.IsNullOrWhiteSpace(dlg.FileName)){
     PostBackupReply(source,new{backupReply="cancelled"});
     return;
    }
    var utf8NoBom=new UTF8Encoding(false);
    string targetPath=dlg.FileName;
    try{
     SaveAtomicUtf8(targetPath,payload);
    }catch(Exception){
     File.WriteAllText(targetPath,payload,utf8NoBom);
    }
    string fileName=Path.GetFileName(targetPath);
    PostBackupReply(source,new{backupReply="saved",name=fileName,path=fileName});
   }
  }catch(Exception ex){
   PostBackupReply(source,new{backupReply="error",message=ex.Message});
  }finally{
   backupDialogOpen=false;
  }
 }

 void HandleBackupLoad(WebView2 source){
  if(IsDisposed||source!=view||backupDialogOpen)return;
  backupDialogOpen=true;
  try{
   using(var dlg=new OpenFileDialog{
    Title="导入实时比价配置备份",
    Filter="JSON 备份文件 (*.json)|*.json|所有文件 (*.*)|*.*",
    CheckFileExists=true,
    Multiselect=false
   }){
    if(dlg.ShowDialog(this)!=DialogResult.OK||string.IsNullOrWhiteSpace(dlg.FileName)){
     PostBackupReply(source,new{backupReply="cancelled"});
     return;
    }
    var info=new FileInfo(dlg.FileName);
    if(!info.Exists){
     PostBackupReply(source,new{backupReply="error",message="备份文件不存在"});
     return;
    }
    if(info.Length<=0||info.Length>MaxBackupFileBytes){
     PostBackupReply(source,new{backupReply="error",message="备份文件大小超出 8MB 限制"});
     return;
    }
    string raw=File.ReadAllText(dlg.FileName,Encoding.UTF8);
    if(!IsLikelyValidJson(raw)){
     PostBackupReply(source,new{backupReply="error",message="所选文件不是有效的 JSON 备份"});
     return;
    }
    var parsedObj=Codec().DeserializeObject(raw) as Dictionary<string,object>;
    if(parsedObj==null){
     PostBackupReply(source,new{backupReply="error",message="备份文件根节点必须为 JSON 对象"});
     return;
    }
    PostBackupReply(source,new{backupReply="loaded",name=Path.GetFileName(dlg.FileName),data=parsedObj});
   }
  }catch(Exception ex){
   PostBackupReply(source,new{backupReply="error",message=ex.Message});
  }finally{
   backupDialogOpen=false;
  }
 }

 void BuildInitialFeedsSnapshot(out Dictionary<string,string> snapData,out Dictionary<string,ulong> snapHashes){
  var localData=new Dictionary<string,string>(StringComparer.Ordinal);
  var localHashes=new Dictionary<string,ulong>(StringComparer.Ordinal);
  string cacheDir=Path.Combine(dir,"cache");
  string livePrefix=Path.Combine(cacheDir,"live-");
  try{
   if(Directory.Exists(dir)){
    foreach(string path in Directory.GetFiles(dir)){
     var n=Path.GetFileName(path);
     bool isJson=n.EndsWith(".json",StringComparison.OrdinalIgnoreCase);
     bool isMd=n.EndsWith(".md",StringComparison.OrdinalIgnoreCase);
     if(!isJson&&!isMd)continue;
     string[] candidates=n=="local.json"
      ?new[]{Path.Combine(cacheDir,"live-products.json"),Path.Combine(cacheDir,"live-"+n),Path.Combine(cacheDir,n),path}
      :new[]{Path.Combine(cacheDir,"live-"+n),Path.Combine(cacheDir,n),path};
     string content,chosen;
     if(TryLoadFirstValidFeed(candidates,isJson,out content,out chosen)){
      localData[n]=content;
      bool fromLive=chosen.StartsWith(livePrefix,StringComparison.OrdinalIgnoreCase);
      if(fromLive)localHashes[n]=ComputeContentFingerprint(content);
      if(!localData.ContainsKey(n+"Time"))localData[n+"Time"]=File.GetLastWriteTime(chosen).ToString("MM-dd HH:mm");
      if(fromLive&&!localData.ContainsKey(n+"State"))localData[n+"State"]="ok";
     }
    }
   }
  }catch(Exception){}
  foreach(string n in techNewsFiles){
   if(!localData.ContainsKey(n)){
    string online=Path.Combine(cacheDir,"live-"+n);
    string content,chosen;
    if(TryLoadFirstValidFeed(new[]{online},true,out content,out chosen)){
     localData[n]=content;
     localHashes[n]=ComputeContentFingerprint(content);
     if(!localData.ContainsKey(n+"Time"))localData[n+"Time"]=File.GetLastWriteTime(chosen).ToString("MM-dd HH:mm");
     if(!localData.ContainsKey(n+"State"))localData[n+"State"]="ok";
    }else{
     localData[n]="[]";
    }
   }
  }
  foreach(string n in smsCnAiFiles){
   if(!localData.ContainsKey(n)){
    string online=Path.Combine(cacheDir,"live-"+n);
    string content,chosen;
    if(TryLoadFirstValidFeed(new[]{online},true,out content,out chosen)){
     localData[n]=content;
     localHashes[n]=ComputeContentFingerprint(content);
     if(!localData.ContainsKey(n+"Time"))localData[n+"Time"]=File.GetLastWriteTime(chosen).ToString("MM-dd HH:mm");
     if(!localData.ContainsKey(n+"State"))localData[n+"State"]="ok";
    }
   }
  }
  foreach(string n in relayFiles){
   if(!localData.ContainsKey(n)){
    string online=Path.Combine(cacheDir,"live-"+n);
    string content,chosen;
    if(TryLoadFirstValidFeed(new[]{online},false,out content,out chosen)){
     localData[n]=content;
     localHashes[n]=ComputeContentFingerprint(content);
     if(!localData.ContainsKey(n+"Time"))localData[n+"Time"]=File.GetLastWriteTime(chosen).ToString("MM-dd HH:mm");
     if(!localData.ContainsKey(n+"State"))localData[n+"State"]="ok";
    }else{
     localData[n]="";
    }
   }
  }
  if(!localData.ContainsKey("local.json")){
   string last=Path.Combine(cacheDir,"live-products.json");
   string content,chosen;
   if(TryLoadFirstValidFeed(new[]{last},true,out content,out chosen)){
    localData["local.json"]=content;
    localHashes["local.json"]=ComputeContentFingerprint(content);
    if(!localData.ContainsKey("local.jsonTime"))localData["local.jsonTime"]=File.GetLastWriteTime(chosen).ToString("MM-dd HH:mm");
    if(!localData.ContainsKey("local.jsonState"))localData["local.jsonState"]="ok";
   }
  }
  try{
   if(Directory.Exists(cacheDir)){
    foreach(string path in Directory.GetFiles(cacheDir,"live-*")){
     string fn=Path.GetFileName(path);
     if(string.Equals(fn,"live-products.json",StringComparison.OrdinalIgnoreCase)||fn.EndsWith(".tmp",StringComparison.OrdinalIgnoreCase))continue;
     string n=fn.Substring(5);
     bool isJson=n.EndsWith(".json",StringComparison.OrdinalIgnoreCase);
     bool isMd=n.EndsWith(".md",StringComparison.OrdinalIgnoreCase);
     if((!isJson&&!isMd)||localData.ContainsKey(n))continue;
     string content,chosen;
     if(TryLoadFirstValidFeed(new[]{path},isJson,out content,out chosen)){
      localData[n]=content;
      localHashes[n]=ComputeContentFingerprint(content);
      if(!localData.ContainsKey(n+"Time"))localData[n+"Time"]=File.GetLastWriteTime(chosen).ToString("MM-dd HH:mm");
      if(!localData.ContainsKey(n+"State"))localData[n+"State"]="ok";
     }
    }
   }
  }catch(Exception){}
  snapData=localData;
  snapHashes=localHashes;
 }

 void MergeInitialFeedsSnapshot(Dictionary<string,string> snapData,Dictionary<string,ulong> snapHashes){
  lock(liveCacheSync){
   if(snapData!=null){
    foreach(var kv in snapData){
     if(!data.ContainsKey(kv.Key))data[kv.Key]=kv.Value;
    }
   }
   if(snapHashes!=null){
    foreach(var kv in snapHashes){
     if(!fileContentHashes.ContainsKey(kv.Key))fileContentHashes[kv.Key]=kv.Value;
    }
   }
  }
  hasFullRawFeeds=true;
 }

 void LoadInitialFeedsIntoData(){
  Dictionary<string,string> snapData;
  Dictionary<string,ulong> snapHashes;
  BuildInitialFeedsSnapshot(out snapData,out snapHashes);
  MergeInitialFeedsSnapshot(snapData,snapHashes);
 }

 async Task<CoreWebView2Environment> GetSharedWebViewEnvironmentAsync(){
  if(sharedWebViewEnv!=null)return sharedWebViewEnv;
  if(sharedWebViewEnvTask==null){
   var options=new CoreWebView2EnvironmentOptions(WebViewBrowserArgs);
   sharedWebViewEnvTask=CoreWebView2Environment.CreateAsync(null,Path.Combine(dir,"PriceMemo.exe.WebView2"),options);
  }
  try{
   sharedWebViewEnv=await sharedWebViewEnvTask;
   return sharedWebViewEnv;
  }catch(Exception){
   sharedWebViewEnvTask=null;
   throw;
  }
 }

 async void Init(WebView2 page){
  try{
   var preloadTask=Task.Run(()=>{
    Dictionary<string,string> snapData;
    Dictionary<string,ulong> snapHashes;
    BuildInitialFeedsSnapshot(out snapData,out snapHashes);
    return Tuple.Create(snapData,snapHashes);
   });
   var env=await GetSharedWebViewEnvironmentAsync();
   if(view!=page)return;
   await page.EnsureCoreWebView2Async(env);
   if(view!=page)return;
   var snapshot=await preloadTask;
   if(view!=page||IsDisposed||Disposing)return;
   MergeInitialFeedsSnapshot(snapshot.Item1,snapshot.Item2);
   var c=view.CoreWebView2;
   c.Settings.AreDevToolsEnabled=false;
   c.Settings.IsStatusBarEnabled=false;
   c.Settings.AreDefaultContextMenusEnabled=true;
   c.Settings.AreBrowserAcceleratorKeysEnabled=false;
   TrySetLowMemoryUsageTarget(c);
   c.SetVirtualHostNameToFolderMapping("radar.localhost",Path.Combine(dir,"ui"),CoreWebView2HostResourceAccessKind.Deny);
   c.NavigationStarting+=(s,a)=>{if(a.Uri!=home){a.Cancel=true;if(a.IsUserInitiated)External(a.Uri);}};
   c.NewWindowRequested+=(s,a)=>{a.Handled=true;if(a.IsUserInitiated)External(a.Uri);};
   c.WebMessageReceived+=Message;
   c.Navigate(home);
  }catch(Exception ex){
   sharedWebViewEnv=null;
   sharedWebViewEnvTask=null;
   if(view!=page||IsDisposed||Disposing)return;
   view=null;hasActiveView=false;page.Dispose();
   if(Visible){MessageBox.Show(ex.Message);WindowState=FormWindowState.Minimized;}
   else{File.WriteAllText(Path.Combine(dir,"tray-error.txt"),ex.Message);}
  }
 }
}
