using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
partial class PriceMemoLive {
 public class Post {
  public string site="O 站"; public string title,url,author,body,kind,tag;
  public long time;
  public bool brief;
  [ScriptIgnore] public string summary;
  [ScriptIgnore] internal int bodyLen;
  [ScriptIgnore] internal bool bodyExpired;
  [ScriptIgnore] internal long deadlineLocalTicks;
  [ScriptIgnore] internal bool metaComputed;

  internal int GetBodyLength(){
   return metaComputed?bodyLen:(body==null?0:body.Length);
  }
  internal string GetSummary(){
   if(metaComputed)return summary??"";
   string b=body??"";
   return b.Length<=110?b:b.Substring(0,110);
  }
 }

 internal sealed class OriginBodyCache {
  sealed class Entry {
   public string Key;
   public string Value;
  }
  readonly object sync=new object();
  readonly int capacity;
  readonly Dictionary<string,LinkedListNode<Entry>> map=new Dictionary<string,LinkedListNode<Entry>>(StringComparer.OrdinalIgnoreCase);
  readonly LinkedList<Entry> lru=new LinkedList<Entry>();
  public OriginBodyCache(int maxEntries){
   capacity=Math.Max(1,maxEntries);
  }
  public int Count{get{lock(sync){return map.Count;}}}
  public bool TryGet(string key,out string value){
   if(string.IsNullOrEmpty(key)){value=null;return false;}
   lock(sync){
    LinkedListNode<Entry> node;
    if(!map.TryGetValue(key,out node)){value=null;return false;}
    if(node!=lru.First){lru.Remove(node);lru.AddFirst(node);}
    value=node.Value.Value;
    return true;
   }
  }
  public void Set(string key,string value){
   if(string.IsNullOrEmpty(key)||value==null)return;
   lock(sync){
    LinkedListNode<Entry> node;
    if(map.TryGetValue(key,out node)){
     node.Value.Value=value;
     if(node!=lru.First){lru.Remove(node);lru.AddFirst(node);}
     return;
    }
    var added=new LinkedListNode<Entry>(new Entry{Key=key,Value=value});
    lru.AddFirst(added);
    map[key]=added;
    while(map.Count>capacity&&lru.Last!=null){
     var dead=lru.Last;
     lru.RemoveLast();
     map.Remove(dead.Value.Key);
    }
   }
  }
  public void Clear(){
   lock(sync){map.Clear();lru.Clear();}
  }
 }

 static readonly Regex plainBreakRegex=new Regex(@"(?i)<(br\b[^>]*|/p|/li|/div|/pre|/h[1-6])>",RegexOptions.Compiled,TimeSpan.FromMilliseconds(1500));
 static readonly Regex plainTagRegex=new Regex(@"<[^>]{1,3000}>",RegexOptions.Compiled,TimeSpan.FromMilliseconds(1500));
 static readonly Regex plainOoImageRegex=new Regex(@"!\[[^\]]*\]\(oo-image:[^)]+\)(\{[^}]*\})?",RegexOptions.Compiled,TimeSpan.FromMilliseconds(1500));
 static readonly Regex plainNewlineRegex=new Regex(@"\n{3,}",RegexOptions.Compiled,TimeSpan.FromMilliseconds(1500));

 static readonly Regex originUrlRegex=new Regex(@"\Ahttps://openorigin\.link/msg\?id=[0-9]+\z",RegexOptions.Compiled,TimeSpan.FromMilliseconds(500));
 static readonly Regex originTitleSkip1Regex=new Regex("求推荐|求助|求解|是不是|骗一批|免手机号|批量开|换区|IP查询|网络检测|斗争了一下午|撬开",RegexOptions.Compiled,TimeSpan.FromMilliseconds(500));
 static readonly Regex originTitleSkip2Regex=new Regex("破甲|绕过|注册机|撞库|盗号|黑卡|接码|免杀|批量注册|逆向|越狱",RegexOptions.Compiled,TimeSpan.FromMilliseconds(500));
 static readonly Regex originVpnRegex=new Regex("(?i)VPN|机场|节点福利|翻墙|科学上网|代理节点|梯子|免费节点",RegexOptions.Compiled,TimeSpan.FromMilliseconds(500));
 static readonly Regex originServerRegex=new Regex("(?i)VPS|云服|服务器|云主机|云电脑|云桌面|免费主机|云计算|云端主机|Oracle Cloud|Google Cloud",RegexOptions.Compiled,TimeSpan.FromMilliseconds(500));
 static readonly Regex originOfferRegex=new Regex("免费|试用|白嫖|羊毛|赠送|优惠|福利|额度|限免|零元|0元|折扣|注册送|兑换码",RegexOptions.Compiled,TimeSpan.FromMilliseconds(500));
 static readonly Regex originSoftOfferRegex=new Regex("推荐|分享|便宜|折|送|低价",RegexOptions.Compiled,TimeSpan.FromMilliseconds(500));
 static readonly Regex originPaidTagRegex=new Regex("折|月付|年付|优惠码|付费|[1-9][0-9]*元/月",RegexOptions.Compiled,TimeSpan.FromMilliseconds(500));
 static readonly Regex originFreeTagRegex=new Regex("免费|白嫖|限免|零元|(?<![0-9])0 *元",RegexOptions.Compiled,TimeSpan.FromMilliseconds(500));
 static readonly Regex originFinalRejectRegex=new Regex("还有救吗|无法享受此优惠|求推荐|如何解决|求助",RegexOptions.Compiled,TimeSpan.FromMilliseconds(500));

 readonly Timer rssTimer=new Timer{Interval=3600000};
 readonly OriginBodyCache originBodyCache=new OriginBodyCache(8);
 int originCacheGeneration;
 bool updating; DateTime checkedAt=DateTime.MinValue;
 List<Post> posts=new List<Post>();
 string lastCheck="";
 string rssFile {get{return Path.Combine(dir,"cache","benefits-v3.json");}}
 string legacyRssFile {get{return Path.Combine(dir,"cache","origin-v2.json");}}

 internal static void PreparePostMetadataAndStripBody(Post x){
  if(x==null)return;
  if(x.metaComputed&&x.body==null)return;
  string b=x.body??"";
  x.bodyLen=b.Length;
  x.summary=b.Length<=110?b:b.Substring(0,110);
  x.bodyExpired=IsBodyExpiredText(b);
  x.deadlineLocalTicks=ComputeDeadlineLocalTicks(x.time,x.title,b);
  x.metaComputed=true;
  x.body=null;
 }

 internal static void CompactPostList(List<Post> list){
  if(list==null)return;
  for(int i=0;i<list.Count;i++)PreparePostMetadataAndStripBody(list[i]);
 }

 static string ReadFileTextShared(string filePath){
  for(int attempt=0;attempt<3;attempt++){
   try{
    using(var fs=new FileStream(filePath,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
    using(var sr=new StreamReader(fs,System.Text.Encoding.UTF8,true)){
     return sr.ReadToEnd();
    }
   }catch(IOException){
    if(attempt==2)throw;
    System.Threading.Thread.Sleep(35);
   }
  }
  return null;
 }

 internal static string ExtractPostBodyFromFile(string filePath,string targetUrl){
  if(string.IsNullOrEmpty(filePath)||string.IsNullOrEmpty(targetUrl)||!File.Exists(filePath))return null;
  try{
   string raw=ReadFileTextShared(filePath);
   if(string.IsNullOrEmpty(raw))return null;
   var codec=Codec();
   string serializedTarget=codec.Serialize(targetUrl);
   string encodedInner=serializedTarget.Length>=2?serializedTarget.Substring(1,serializedTarget.Length-2):targetUrl;
   string fallbackBody=null;
   bool inString=false,escaped=false;
   int depth=0,objStart=-1;
   for(int i=0;i<raw.Length;i++){
    char c=raw[i];
    if(inString){
     if(escaped){escaped=false;continue;}
     if(c=='\\'){escaped=true;continue;}
     if(c=='"')inString=false;
     continue;
    }
    if(c=='"'){inString=true;continue;}
    if(c=='{'){
     if(depth==0)objStart=i;
     depth++;
    }else if(c=='}'){
     depth--;
     if(depth==0&&objStart>=0){
      int objLen=i-objStart+1;
      bool candidate=raw.IndexOf(encodedInner,objStart,objLen,StringComparison.OrdinalIgnoreCase)>=0
       ||(encodedInner!=targetUrl&&raw.IndexOf(targetUrl,objStart,objLen,StringComparison.OrdinalIgnoreCase)>=0);
      if(candidate){
       try{
        var p=codec.Deserialize<Post>(raw.Substring(objStart,objLen));
        if(p!=null&&!string.IsNullOrEmpty(p.url)){
         if(string.Equals(p.url,targetUrl,StringComparison.Ordinal))return p.body??"";
         if(fallbackBody==null&&string.Equals(p.url,targetUrl,StringComparison.OrdinalIgnoreCase))fallbackBody=p.body??"";
        }
       }catch(Exception){}
      }
      objStart=-1;
     }
    }
   }
   return fallbackBody;
  }catch(Exception){
   return null;
  }
 }

 internal static string ReadPostBodyWithCache(OriginBodyCache cache,string primaryFile,string fallbackFile,string targetUrl){
  if(string.IsNullOrEmpty(targetUrl))return null;
  string cached;
  if(cache!=null&&cache.TryGet(targetUrl,out cached))return cached;
  string body=ExtractPostBodyFromFile(primaryFile,targetUrl);
  if(body==null&&!string.IsNullOrEmpty(fallbackFile)&&!string.Equals(fallbackFile,primaryFile,StringComparison.OrdinalIgnoreCase)){
   body=ExtractPostBodyFromFile(fallbackFile,targetUrl);
  }
  if(body!=null&&cache!=null)cache.Set(targetUrl,body);
  return body;
 }

 Task<string> ReadOriginBodyAsync(string targetUrl){
  string cached;
  if(originBodyCache.TryGet(targetUrl,out cached))return Task.FromResult(cached);
  int startGen=System.Threading.Interlocked.CompareExchange(ref originCacheGeneration,0,0);
  string primary=rssFile;
  string fallback=legacyRssFile;
  return Task.Run(()=>{
   string body=ExtractPostBodyFromFile(primary,targetUrl);
   if(body==null&&!string.IsNullOrEmpty(fallback)&&!string.Equals(fallback,primary,StringComparison.OrdinalIgnoreCase)){
    body=ExtractPostBodyFromFile(fallback,targetUrl);
   }
   if(body!=null&&System.Threading.Interlocked.CompareExchange(ref originCacheGeneration,0,0)==startGen){
    originBodyCache.Set(targetUrl,body);
   }
   return body;
  });
 }

 static string Plain(string html){
  string t=plainBreakRegex.Replace(html??"","\n");
  t=System.Net.WebUtility.HtmlDecode(plainTagRegex.Replace(t,""));
  t=plainOoImageRegex.Replace(t,"[图片见原帖]");
  return plainNewlineRegex.Replace(t.Replace("\r",""),"\n\n").Trim();
 }
 static List<Post> ParseFeed(string xml){
  XDocument doc;
  using(var sr=new StringReader(xml))
  using(var r=XmlReader.Create(sr,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=6000000}))doc=XDocument.Load(r);
  var items=doc.Descendants("item").ToList();
  if(items.Count==0)throw new InvalidDataException();
  var result=new List<Post>();
  foreach(var item in items){
   string url=(string)item.Element("link")??"";
   if(!originUrlRegex.IsMatch(url))continue;
   string title=Plain((string)item.Element("title")),summary=Plain((string)item.Element("description"));
   string text=Plain((string)item.Element(XName.Get("encoded","http://purl.org/rss/1.0/modules/content/")));
   if(originTitleSkip1Regex.IsMatch(title))continue;
   string hint=title+" "+summary+" "+string.Join(" ",item.Elements("category").Skip(1).Select(v=>v.Value));
   if(originTitleSkip2Regex.IsMatch(title))continue;
   bool vpn=originVpnRegex.IsMatch(hint);
   bool server=originServerRegex.IsMatch(hint);
   bool offer=originOfferRegex.IsMatch(title+" "+summary);
   if(!offer&&!(server||vpn))continue;
   if(!offer&&!originSoftOfferRegex.IsMatch(title))continue;
   DateTimeOffset dt;
   if(!TryParseRssDate((string)item.Element("pubDate"),out dt))continue;
   string tag=originPaidTagRegex.IsMatch(title)?"优惠 / 付费":originFreeTagRegex.IsMatch(title)?"原帖称免费":"福利线索";
   bool brief=text.Length==0||text.Contains("登录后查看")||text.Contains("回复后可见");
   if(text.Length==0)text=summary;
   text=text.Replace("在 O站（OpenOrigin）阅读原文与讨论 →","").Trim();if(text.Length<25||text.Contains("正文需"))brief=true;
   if(text.Length>9000){text=text.Substring(0,9000)+"\n[余下内容见原帖]";brief=true;}
   result.Add(new Post{title=title,url=url,author=(string)item.Element(XName.Get("creator","http://purl.org/dc/elements/1.1/"))??"",time=(long)(dt.UtcDateTime-new DateTime(1970,1,1)).TotalMilliseconds,body=text,brief=brief,tag=tag,kind=vpn?"VPN":server?"服务器":"其他福利"});
  }
  return result;
 }
 void RssPush(string status){
  rssStatus=status;if(!CanPost){QueueRecovery();return;}
  view.CoreWebView2.PostWebMessageAsJson(Codec().Serialize(new{originFeed=new{sources=sources,duplicates,expired,stale,items=filtered.Select(x=>new{eligible=Eligible(x),x.site,x.url,x.title,x.time,x.kind,x.tag,x.author,x.brief,summary=x.GetSummary()}).ToArray(),stamp=lastCheck,status=status,busy=updating}}));
 }

 static List<Post> LoadCompactPostsFromDisk(string path){
  if(string.IsNullOrEmpty(path)||!File.Exists(path))return new List<Post>();
  try{
   var loaded=Codec().Deserialize<List<Post>>(File.ReadAllText(path))??new List<Post>();
   CompactPostList(loaded);
   loaded.TrimExcess();
   return loaded;
  }catch(Exception){
   return new List<Post>();
  }
 }

 void RestoreCachedSourceStatuses(List<Post> loadedPosts){
  string statusPath=Path.Combine(dir,"cache","alerts-status.txt");
  if(File.Exists(statusPath)){
   try{
    string line=File.ReadAllText(statusPath);
    int start=line.IndexOf('{');
    int end=line.LastIndexOf('}');
    if(start>=0&&end>start){
     var saved=Codec().Deserialize<Dictionary<string,string>>(line.Substring(start,end-start+1));
     if(saved!=null){
      foreach(var kv in saved)sources[kv.Key]=kv.Value;
     }
    }
   }catch(Exception){}
  }
  if(loadedPosts!=null&&loadedPosts.Count>0){
   var counts=new Dictionary<string,int>(StringComparer.Ordinal);
   for(int i=0;i<loadedPosts.Count;i++){
    var p=loadedPosts[i];
    if(p==null||string.IsNullOrEmpty(p.site))continue;
    int c;
    counts.TryGetValue(p.site,out c);
    counts[p.site]=c+1;
   }
   foreach(var kv in counts){
    if(!sources.ContainsKey(kv.Key)){
     sources[kv.Key]=IsDirectorySite(kv.Key)?("缓存目录 "+kv.Value+" 条"):("缓存 "+kv.Value+" 条");
    }
   }
  }
 }

 async Task LoadOriginFromCacheAsync(DateTime fileUtc,int remainingMs){
  if(IsDisposed)return;
  string file=rssFile;
  var loaded=await Task.Run(()=>LoadCompactPostsFromDisk(file));
  if(IsDisposed)return;
  if(loaded.Count==0){
   await UpdateOrigin(false);
   return;
  }
  posts=loaded;
  checkedAt=fileUtc;
  lastCheck=File.GetLastWriteTime(file).ToString("MM-dd HH:mm");
  RestoreCachedSourceStatuses(posts);
  BeginBaseline();
  Filter(DateTime.UtcNow);
  if(!File.Exists(seenFile))CheckAlerts();
  rssTimer.Stop();
  rssTimer.Interval=remainingMs;
  rssTimer.Start();
  RssPush("已加载本地缓存");
 }

 async Task UpdateOrigin(bool force=false){
  if(updating||IsDisposed)return;
  if(!force&&(DateTime.UtcNow-checkedAt).TotalSeconds<45){RssPush("刚刚检查过");return;}
  updating=true;rssTimer.Stop();int ok=0;bool completeOrigin=false;bool performedNetworkSync=false;int totalSources=names.Length+1;
  try{
   string existing=File.Exists(rssFile)?rssFile:legacyRssFile;
   if(posts.Count==0&&File.Exists(existing)){
    var initial=await Task.Run(()=>LoadCompactPostsFromDisk(existing));
    if(IsDisposed)return;
    posts=initial;
    if(posts.Count>0)lastCheck=File.GetLastWriteTime(existing).ToString("MM-dd HH:mm");
   }
   BeginBaseline();Filter(DateTime.UtcNow);if(!File.Exists(seenFile))CheckAlerts();RssPush("更新中");
   performedNetworkSync=true;
   var originFound=new List<Post>();
   List<Post>[] extra;
   using(var feedGate=new System.Threading.SemaphoreSlim(4,4)){
    var pending=Enumerable.Range(0,names.Length).Select(i=>FetchExtraThrottledAsync(feedGate,i)).ToArray();
    foreach(string suffix in new[]{"?section=4","?section=5",""}){
     try{
      string xml=await FetchOrigin(suffix);
      var found=await Task.Run(()=>ParseFeed(xml));
      if(IsDisposed)return;
      originFound.AddRange(found);
      ok++;
     }catch(Exception){if(IsDisposed)return;}
    }
    sources["O 站"]=ok+"/3 订阅源";
    completeOrigin=ok==3;
    extra=await Task.WhenAll(pending);
   }
   if(IsDisposed)return;
   int unchangedCount=0;
   for(int i=0;i<names.Length;i++){
    string st;
    if(extra[i]==null&&sources.TryGetValue(names[i],out st)&&st=="无变化")unchangedCount++;
   }
   ok=(ok>0?1:0)+extra.Count(x=>x!=null)+unchangedCount;
   if(ok>0){
    string targetFile=rssFile;
    string baseFile=File.Exists(targetFile)?targetFile:legacyRssFile;
    var merged=await Task.Run(()=>{
     var codec=Codec();
     var all=new Dictionary<string,Post>(StringComparer.Ordinal);
     if(File.Exists(baseFile)){
      try{
       var prev=codec.Deserialize<List<Post>>(File.ReadAllText(baseFile));
       if(prev!=null){
        foreach(var x in prev)if(x!=null&&!string.IsNullOrEmpty(x.url))all[(x.site??"")+"|"+x.url]=x;
       }
      }catch(Exception){}
     }
     foreach(var x in originFound)if(x!=null&&!string.IsNullOrEmpty(x.url))all[(x.site??"")+"|"+x.url]=x;
     foreach(var batch in extra){
      if(batch==null)continue;
      if(batch.Count>0&&IsDirectorySite(batch[0].site)){
       string dirSite=batch[0].site;
       foreach(var key in all.Where(x=>x.Value.site==dirSite).Select(x=>x.Key).ToList())all.Remove(key);
      }
      foreach(var x in batch)if(x!=null&&!string.IsNullOrEmpty(x.url))all[(x.site??"")+"|"+x.url]=x;
     }
     var nextPosts=all.Values.Where(x=>!originFinalRejectRegex.IsMatch(x.title??""))
      .OrderByDescending(x=>x.time)
      .GroupBy(x=>IsDirectorySite(x.site)?x.site:x.site+x.kind)
      .SelectMany(x=>IsDirectorySite(x.Key)?x.Take(200):x.Take(100))
      .Take(1600)
      .OrderByDescending(x=>x.time)
      .ToList();
     Directory.CreateDirectory(Path.GetDirectoryName(targetFile));
     string content=codec.Serialize(nextPosts);
     bool sameAsDisk=File.Exists(targetFile)&&ComputeContentFingerprint(File.ReadAllText(targetFile))==ComputeContentFingerprint(content);
     if(!sameAsDisk){
      string temp=targetFile+Guid.NewGuid().ToString("N")+".tmp";
      try{
       File.WriteAllText(temp,content,new System.Text.UTF8Encoding(false));
       if(File.Exists(targetFile))File.Replace(temp,targetFile,null);else File.Move(temp,targetFile);
      }finally{
       try{if(File.Exists(temp))File.Delete(temp);}catch(Exception){}
      }
     }else{
      try{File.SetLastWriteTimeUtc(targetFile,DateTime.UtcNow);}catch(Exception){}
     }
     CompactPostList(nextPosts);
     nextPosts.TrimExcess();
     return nextPosts;
    });
    if(IsDisposed)return;
    posts=merged;
    System.Threading.Interlocked.Increment(ref originCacheGeneration);
    originBodyCache.Clear();
    checkedAt=DateTime.UtcNow;
    lastCheck=DateTime.Now.ToString("MM-dd HH:mm");
    Filter(DateTime.UtcNow);
    CheckAlerts();
   }
  }catch(Exception ex){ok=0;File.WriteAllText(Path.Combine(dir,"rss-sync-error.txt"),ex.ToString());}
  finally{
   updating=false;
   if(!IsDisposed){
    try{SaveAtomicUtf8(Path.Combine(dir,"cache","alerts-status.txt"),DateTime.Now.ToString()+" "+Codec().Serialize(sources)+" visible="+filtered.Count);}catch(Exception){}
    rssTimer.Interval=ok==0?300000:ok<totalSources||!completeOrigin?900000:3600000;
    rssTimer.Start();
    RssPush(ok==totalSources&&completeOrigin?"已更新":ok==totalSources?"部分订阅失败":ok>0?"已连接 "+ok+"/"+totalSources:"失败 · 5 分钟后重试");
    if(performedNetworkSync&&!Visible)CompactMemory(true);
   }
  }
 }
}
