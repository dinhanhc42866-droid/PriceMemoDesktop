using System;
using System.Linq;
using System.IO;
using System.Drawing;
using System.Globalization;
using System.Text;
using System.Windows.Forms;
using System.Text.RegularExpressions;
using System.Collections.Generic;
partial class PriceMemoLive {
 static readonly DateTime epoch=new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc);
 static readonly Regex keyStripRegex=new Regex(@"[\s\p{P}\p{So}]+",RegexOptions.Compiled,TimeSpan.FromMilliseconds(500));
 static readonly Regex canonicalStripRegex=new Regex(@"(?i)([?&])(?:utm_\w+|ref|fbclid|gclid)=[^&]*",RegexOptions.Compiled,TimeSpan.FromMilliseconds(500));
 static readonly Regex titleExpiredRegex=new Regex(@"(?i)已过期|已失效|已结束|已下架|已领完|名额已满|已截止|活动取消|\b(expired|sold out|giveaway closed)\b",RegexOptions.Compiled,TimeSpan.FromMilliseconds(500));
 static readonly Regex bodyExpiredRegex=new Regex(@"(?im)^(?:更新[:： ]*)?(?:活动|优惠|链接|福利|名额)(?:已结束|已过期|已失效|已领完|已截止|已满)",RegexOptions.Compiled,TimeSpan.FromMilliseconds(1500));
 static readonly Regex eligibleRejectRegex=new Regex(@"(?i)求助|求推荐|求购|收购|【收】|【出】|抽奖|优惠码|折扣|月付|年付|已抢光|付费|不免费|如何收费|\b(paid|discount|giveaway|free shipping|free setup|free migration)\b|[$€£¥]\s*[1-9]|[1-9]\d*\s*元|\d折",RegexOptions.Compiled,TimeSpan.FromMilliseconds(500));
 static readonly Regex eligibleVpnRegex=new Regex(@"(?i)VPN|机场|翻墙|免费节点|梯子",RegexOptions.Compiled,TimeSpan.FromMilliseconds(500));
 static readonly Regex eligibleServerRegex=new Regex(@"(?i)VPS|服务器|云电脑|云桌面|云主机|免费主机|虚拟机|cloud server|hosting",RegexOptions.Compiled,TimeSpan.FromMilliseconds(500));
 static readonly Regex eligibleFreeRegex=new Regex(@"(?i)免费|限免|白嫖|零元|(?<!\d)0\s*元|\bfree\b|\$0(?:\.00)?(?![\d.])",RegexOptions.Compiled,TimeSpan.FromMilliseconds(500));

 static string Key(Post x){
 string t=keyStripRegex.Replace((x.title??"").Normalize(NormalizationForm.FormKC).ToLowerInvariant(),"");
 return x.time==0||t.Length<7?"url:"+Canonical(x):"title:"+t;
 }
 static string Canonical(Post x){
 string s=(x.url??"").Split('#')[0].TrimEnd('/');
 return canonicalStripRegex.Replace(s,"$1").Replace("?&","?").TrimEnd('?','&');
 }
 static readonly Regex deadline=new Regex(@"(?i)(?:(?<pre>截止(?:时间|日期|到)?|有效期至|结束时间|到期时间|valid until|ends?(?: on)?|expires?(?: on)?|until)\s*[:：]?\s*)?(?<![0-9])(?:(?<y>20\d\d)[年./-])?(?<m>\d{1,2})[月./-](?<d>\d{1,2})日?(?!\d)(?:[ T]+(?<h>\d{1,2}):(?<n>\d\d)(?::\d\d)?)?\s*(?<post>截止|结束|到期|失效)?",RegexOptions.Compiled,TimeSpan.FromMilliseconds(1500));
 internal static bool IsBodyExpiredText(string body){
 return !string.IsNullOrEmpty(body)&&bodyExpiredRegex.IsMatch(body);
 }
 internal static long ComputeDeadlineLocalTicks(long timeMs,string title,string body){
 if(timeMs==0)return 0L;
 var published=epoch.AddMilliseconds(timeMs).AddHours(8);
 DateTime? end=null;
 foreach(Match m in deadline.Matches((title??"")+"\n"+(body??""))){
 if(!m.Groups["pre"].Success&&!m.Groups["post"].Success)continue;
 try{
 int year=m.Groups["y"].Success?int.Parse(m.Groups["y"].Value):published.Year;
 var day=new DateTime(year,int.Parse(m.Groups["m"].Value),int.Parse(m.Groups["d"].Value));
 if(!m.Groups["y"].Success&&published.Month==12&&day.Month==1)day=day.AddYears(1);
 if(m.Groups["h"].Success)day=day.AddHours(int.Parse(m.Groups["h"].Value)).AddMinutes(int.Parse(m.Groups["n"].Value));
 else day=day.AddDays(1);
 if(!end.HasValue||day>end.Value)end=day;
 }catch(ArgumentOutOfRangeException){}
 }
 return end.HasValue?end.Value.Ticks:0L;
 }
 internal static string Hidden(Post x,DateTime now){
 if(x.time==0)return "";
 string title=x.title??"";
 bool bodyExpired=x.metaComputed?x.bodyExpired:IsBodyExpiredText(x.body);
 if(titleExpiredRegex.IsMatch(title)||bodyExpired)return "过期";
 var published=epoch.AddMilliseconds(x.time).AddHours(8);
 var local=now.AddHours(8);
 long endTicks=x.metaComputed?x.deadlineLocalTicks:ComputeDeadlineLocalTicks(x.time,title,x.body);
 if(endTicks>0L)return local>=new DateTime(endTicks)?"过期":"";
 return (local-published).TotalDays>30?"旧帖":"";
 }
 internal static bool Eligible(Post p){
 string t=(p.title??"").Normalize(NormalizationForm.FormKC);
 if(p.time<=0||!(p.kind=="VPN"||p.kind=="服务器"))return false;
 if(eligibleRejectRegex.IsMatch(t))return false;
 bool subject=p.kind=="VPN"?eligibleVpnRegex.IsMatch(t):eligibleServerRegex.IsMatch(t);
 return subject&&eligibleFreeRegex.IsMatch(t);
 }
 public class SeenState{
 public long since;
 public Dictionary<string,long> keys=new Dictionary<string,long>();
 }
 string seenFile{get{return Path.Combine(dir,"cache","benefit-seen.json");}}
 SeenState seen;
 static void Remember(SeenState state,Post p,long time){
 state.keys[Key(p)]=time;state.keys["url:"+Canonical(p)]=time;
 }
 void BeginBaseline(){
 if(seen!=null)return;
 try{if(File.Exists(seenFile))seen=Codec().Deserialize<SeenState>(File.ReadAllText(seenFile));}catch{seen=null;}
 long now=(long)(DateTime.UtcNow-epoch).TotalMilliseconds;
 if(seen==null||seen.keys==null||seen.since==0)seen=new SeenState{since=now};
 foreach(var x in posts)if(x.time>0)Remember(seen,x,now);
 }
 List<Post> filtered=new List<Post>();
 int duplicates,expired,stale;
 internal static List<Post> FilterPosts(IEnumerable<Post> sourcePosts,DateTime now,out int dupCount,out int expCount,out int staleCount){
 var titles=new HashSet<string>();var urls=new HashSet<string>();
 var result=new List<Post>();
 dupCount=expCount=staleCount=0;
 if(sourcePosts==null)return result;
 foreach(var p in sourcePosts.Where(x=>x!=null).OrderByDescending(x=>x.time).ThenByDescending(x=>x.site==names[5]?1:0).ThenByDescending(x=>x.GetBodyLength())){
 string why=Hidden(p,now);
 if(why=="过期"){expCount++;continue;}
 if(why=="旧帖"){staleCount++;continue;}
 string k=Key(p);string u=Canonical(p);
 if(titles.Contains(k)||urls.Contains(u)){dupCount++;continue;}
 titles.Add(k);urls.Add(u);result.Add(p);
 }
 result.TrimExcess();
 return result;
 }
 void Filter(DateTime now){
 filtered=FilterPosts(posts,now,out duplicates,out expired,out stale);
 }
 void CheckAlerts(){
 long now=(long)(DateTime.UtcNow-epoch).TotalMilliseconds;
 var fresh=filtered.Where(x=>x.time>seen.since&&x.time<=now+300000&&Eligible(x)&&!seen.keys.ContainsKey(Key(x))&&!seen.keys.ContainsKey("url:"+Canonical(x))).ToList();
 foreach(var x in posts)if(x.time>0&&x.time<=now+300000)Remember(seen,x,now);
 seen.keys=seen.keys.Where(x=>now-x.Value<90L*86400000).OrderByDescending(x=>x.Value).Take(12000).ToDictionary(x=>x.Key,x=>x.Value);
 SaveAtomicUtf8(seenFile,Codec().Serialize(seen));
 if(fresh.Count>0)Popup(fresh);
 }
 class AlertForm:Form{
 protected override bool ShowWithoutActivation{get{return true;}}
 }
 AlertForm toast;
 void Popup(List<Post> fresh){
 if(IsDisposed||fresh==null||fresh.Count==0)return;
 if(InvokeRequired){
  try{BeginInvoke((Action)(()=>Popup(fresh)));}catch(InvalidOperationException){}
  return;
 }
 if(toast!=null&&!toast.IsDisposed)toast.Close();
 var f=toast=new AlertForm{FormBorderStyle=FormBorderStyle.None,ShowInTaskbar=false,TopMost=true,StartPosition=FormStartPosition.Manual,BackColor=Color.FromArgb(16,29,53)};
 float scale;using(var g=CreateGraphics())scale=g.DpiX/96f;
 Func<int,int> px=v=>(int)(v*scale);
 var area=Screen.FromControl(this).WorkingArea;
 f.ClientSize=new Size(px(360),px(145));f.Location=new Point(area.Right-f.Width-px(15),area.Bottom-f.Height-px(15));
 var headFont=new Font("Microsoft YaHei UI",10,FontStyle.Bold);
 var descFont=new Font("Microsoft YaHei UI",10);
 var head=new Label{Text="实时比价   ·   "+fresh.Count+" 条新免费线索",ForeColor=Color.Aquamarine,Font=headFont,Bounds=new Rectangle(px(16),px(13),px(295),px(27))};
 var desc=new Label{Text=fresh[0].kind+"  ·  "+fresh[0].title,ForeColor=Color.White,AutoEllipsis=true,UseMnemonic=false,Font=descFont,Bounds=new Rectangle(px(16),px(44),px(325),px(49))};
 var open=new Button{Text="查看福利 →",FlatStyle=FlatStyle.Flat,ForeColor=Color.White,Bounds=new Rectangle(px(15),px(104),px(113),px(30))};
 var close=new Button{Text="×",FlatStyle=FlatStyle.Flat,ForeColor=Color.White,Bounds=new Rectangle(px(320),px(8),px(31),px(28))};
 close.FlatAppearance.BorderSize=0;close.Click+=(s,e)=>f.Close();
 open.Click+=(s,e)=>{f.Close();pendingAlerts=fresh.Select(x=>x.url).ToArray();RestoreWindow();SendAlerts();};
 f.Controls.AddRange(new Control[]{head,desc,open,close});
 var timeout=new Timer{Interval=16000};timeout.Tick+=(s,e)=>f.Close();f.FormClosed+=(s,e)=>{timeout.Dispose();headFont.Dispose();descFont.Dispose();};f.Show();timeout.Start();
 }

 static readonly Regex normParenSuffixRegex=new Regex(@" \(.+$",RegexOptions.Compiled,TimeSpan.FromMilliseconds(500));
 static readonly Regex normChatGptPrefixRegex=new Regex(@"^chatgpt ",RegexOptions.IgnoreCase|RegexOptions.Compiled,TimeSpan.FromMilliseconds(500));
 static readonly Regex normGoogleAiPrefixRegex=new Regex(@"^google ai ",RegexOptions.IgnoreCase|RegexOptions.Compiled,TimeSpan.FromMilliseconds(500));
 static readonly Regex marketAlertNoiseRegex=new Regex(@"试用|体验|日卡|天卡|周卡|小时|接码|验证|代注册|资格|共享|合租|车位|不带\s*(?:pro|plus|ultra|会员|订阅)|不含\s*(?:pro|plus|ultra|会员|订阅)|反重力(?:资格)?[白普]号|(?<![a-z])g\s*free(?![a-z])|可升级\s*(?:plus|pro)|半价资格号",RegexOptions.IgnoreCase|RegexOptions.Compiled,TimeSpan.FromMilliseconds(500));
 internal const decimal PriceDropReAlertThreshold=0.50m;
 internal const decimal MarketAlertMinPriceRatio=0.42m;

 internal static string NormalizeProductKey(string name){
  if(string.IsNullOrEmpty(name))return "";
  string s=normParenSuffixRegex.Replace(name,"");
  s=normChatGptPrefixRegex.Replace(s,"GPT ");
  s=normGoogleAiPrefixRegex.Replace(s,"Gemini ");
  return s.ToLowerInvariant().Trim();
 }

 public sealed class PriceTargetEntry {
  public decimal target { get; set; }
  public string name { get; set; }
 }

 public sealed class PriceAlertSeenEntry {
  public decimal lastAlertPrice { get; set; }
  public decimal lastTargetPrice { get; set; }
  public long lastAlertTimeMs { get; set; }
 }

 public sealed class PriceAlertHit {
  public PriceAlertHit() { Channel = "综合比价"; }
  public string Key { get; set; }
  public string DisplayName { get; set; }
  public decimal CurrentPrice { get; set; }
  public decimal TargetPrice { get; set; }
  public int InStockCount { get; set; }
  public string Channel { get; set; }
 }

 sealed class ProductQuoteSnapshot {
  public string DisplayName;
  public decimal LowestPrice;
  public int InStockCount;
  public string Channel;
 }

 string priceTargetsFile{get{return Path.Combine(dir,"cache","price-targets.json");}}
 string priceAlertSeenFile{get{return Path.Combine(dir,"cache","price-alert-seen.json");}}
 readonly object priceAlertSync=new object();
 Dictionary<string,PriceTargetEntry> priceTargets;
 Dictionary<string,PriceAlertSeenEntry> priceAlertSeen;
 AlertForm priceToast;

 static bool TryParsePositiveDecimal(object obj,out decimal value){
  value=0m;
  if(obj==null)return false;
  if(obj is decimal){
   decimal d=(decimal)obj;
   if(d>0m){value=d;return true;}
   return false;
  }
  if(obj is int){
   int n=(int)obj;
   if(n>0){value=n;return true;}
   return false;
  }
  if(obj is long){
   long n=(long)obj;
   if(n>0L){value=n;return true;}
   return false;
  }
  if(obj is double){
   double d=(double)obj;
   if(!double.IsNaN(d)&&!double.IsInfinity(d)&&d>0.0&&d<=(double)decimal.MaxValue){
    value=(decimal)d;
    return value>0m;
   }
   return false;
  }
  if(obj is float){
   float fl=(float)obj;
   if(!float.IsNaN(fl)&&!float.IsInfinity(fl)&&fl>0f){
    value=(decimal)fl;
    return value>0m;
   }
   return false;
  }
  decimal parsed;
  if(decimal.TryParse(Convert.ToString(obj,CultureInfo.InvariantCulture),NumberStyles.Number,CultureInfo.InvariantCulture,out parsed)&&parsed>0m){
   value=parsed;
   return true;
  }
  return false;
 }

 static bool TryParseNonNegInt(object obj,out int value){
  value=0;
  if(obj==null)return false;
  if(obj is int){
   int n=(int)obj;
   if(n>=0){value=n;return true;}
   return false;
  }
  if(obj is long){
   long n=(long)obj;
   if(n>=0L&&n<=int.MaxValue){value=(int)n;return true;}
   return false;
  }
  if(obj is decimal){
   decimal d=(decimal)obj;
   if(d>=0m&&d<=int.MaxValue){value=(int)d;return true;}
   return false;
  }
  if(obj is double){
   double d=(double)obj;
   if(!double.IsNaN(d)&&!double.IsInfinity(d)&&d>=0.0&&d<=int.MaxValue){value=(int)d;return true;}
   return false;
  }
  int parsed;
  if(int.TryParse(Convert.ToString(obj,CultureInfo.InvariantCulture),NumberStyles.Integer,CultureInfo.InvariantCulture,out parsed)&&parsed>=0){
   value=parsed;
   return true;
  }
  return false;
 }

 internal static Dictionary<string,PriceTargetEntry> ParsePriceTargetsJson(string rawJson){
  if(string.IsNullOrWhiteSpace(rawJson)||!IsLikelyValidJson(rawJson))return null;
  try{
   var root=Codec().DeserializeObject(rawJson) as Dictionary<string,object>;
   if(root==null)return null;
   var result=new Dictionary<string,PriceTargetEntry>(StringComparer.Ordinal);
   foreach(var pair in root){
    if(string.IsNullOrWhiteSpace(pair.Key)||pair.Value==null)continue;
    decimal targetPrice;
    string displayName="";
    var entryObj=pair.Value as Dictionary<string,object>;
    if(entryObj!=null){
     object tVal;
     if(!entryObj.TryGetValue("target",out tVal)||!TryParsePositiveDecimal(tVal,out targetPrice)){
      if(!entryObj.TryGetValue("price",out tVal)||!TryParsePositiveDecimal(tVal,out targetPrice))continue;
     }
     object nVal;
     if(entryObj.TryGetValue("name",out nVal)&&nVal!=null){
      displayName=Convert.ToString(nVal,CultureInfo.InvariantCulture).Trim();
     }
    }else if(!TryParsePositiveDecimal(pair.Value,out targetPrice)){
     continue;
    }
    string normKey=NormalizeProductKey(pair.Key);
    if(string.IsNullOrEmpty(normKey)&&!string.IsNullOrEmpty(displayName)){
     normKey=NormalizeProductKey(displayName);
    }
    if(string.IsNullOrEmpty(normKey))continue;
    result[normKey]=new PriceTargetEntry{target=targetPrice,name=displayName};
   }
   return result;
  }catch(Exception){
   return null;
  }
 }

 static void SaveAtomicUtf8(string path,string content){
  string dirPath=Path.GetDirectoryName(path);
  if(!string.IsNullOrEmpty(dirPath))Directory.CreateDirectory(dirPath);
  string tmp=path+".tmp";
  try{
   File.WriteAllText(tmp,content,new UTF8Encoding(false));
   if(File.Exists(path))File.Replace(tmp,path,null);
   else File.Move(tmp,path);
  }finally{
   try{if(File.Exists(tmp))File.Delete(tmp);}catch(Exception){}
  }
 }

 void EnsurePriceAlertStateLoaded(){
  if(priceTargets==null){
   Dictionary<string,PriceTargetEntry> loaded=null;
   try{
    if(File.Exists(priceTargetsFile))loaded=ParsePriceTargetsJson(File.ReadAllText(priceTargetsFile,Encoding.UTF8));
   }catch(Exception){loaded=null;}
   priceTargets=loaded??new Dictionary<string,PriceTargetEntry>(StringComparer.Ordinal);
  }
  if(priceAlertSeen==null){
   Dictionary<string,PriceAlertSeenEntry> loadedSeen=null;
   try{
    if(File.Exists(priceAlertSeenFile)){
     var rawSeen=Codec().Deserialize<Dictionary<string,PriceAlertSeenEntry>>(File.ReadAllText(priceAlertSeenFile,Encoding.UTF8));
     if(rawSeen!=null){
      loadedSeen=new Dictionary<string,PriceAlertSeenEntry>(StringComparer.Ordinal);
      foreach(var kv in rawSeen){
       if(kv.Value==null)continue;
       string nk=NormalizeProductKey(kv.Key);
       if(!string.IsNullOrEmpty(nk))loadedSeen[nk]=kv.Value;
      }
     }
    }
   }catch(Exception){loadedSeen=null;}
   priceAlertSeen=loadedSeen??new Dictionary<string,PriceAlertSeenEntry>(StringComparer.Ordinal);
  }
 }

 internal bool UpdatePriceTargetsFromJson(string rawJson){
  var parsed=ParsePriceTargetsJson(rawJson);
  if(parsed==null)return false;
  lock(priceAlertSync){
   EnsurePriceAlertStateLoaded();
   priceTargets=parsed;
   try{
    SaveAtomicUtf8(priceTargetsFile,Codec().Serialize(priceTargets));
   }catch(Exception){}
   List<string> staleKeys=null;
   foreach(var k in priceAlertSeen.Keys){
    if(!priceTargets.ContainsKey(k)){
     if(staleKeys==null)staleKeys=new List<string>();
     staleKeys.Add(k);
    }
   }
   if(staleKeys!=null){
    for(int i=0;i<staleKeys.Count;i++)priceAlertSeen.Remove(staleKeys[i]);
    try{
     SaveAtomicUtf8(priceAlertSeenFile,Codec().Serialize(priceAlertSeen));
    }catch(Exception){}
   }
  }
  return true;
 }

 static string ResolveMarketTargetKey(string productName,Dictionary<string,PriceTargetEntry> targets){
  if(targets==null||targets.Count==0||string.IsNullOrWhiteSpace(productName))return null;
  string key=NormalizeProductKey(productName);
  if(string.IsNullOrEmpty(key))return null;
  if(targets.ContainsKey(key))return key;

  if(key=="chatgpt pro"||key=="chatgptpro"){
   if(targets.ContainsKey("gpt pro"))return "gpt pro";
  }else if(key=="gpt pro"){
   if(targets.ContainsKey("chatgpt pro"))return "chatgpt pro";
  }

  if(key=="supergrok"||key=="super grok"||key=="grok super"){
   if(targets.ContainsKey("grok super"))return "grok super";
   if(targets.ContainsKey("supergrok"))return "supergrok";
   if(targets.ContainsKey("super grok"))return "super grok";
  }

  if(key=="supergrok heavy"||key=="super grok heavy"||key=="grok super heavy"||key=="grok heavy"){
   if(targets.ContainsKey("supergrok heavy"))return "supergrok heavy";
   if(targets.ContainsKey("grok super heavy"))return "grok super heavy";
   if(targets.ContainsKey("super grok heavy"))return "super grok heavy";
  }

  if(key=="gemini pro"||key=="gemini advanced"){
   if(targets.ContainsKey("gemini pro"))return "gemini pro";
   if(targets.ContainsKey("gemini advanced"))return "gemini advanced";
  }

  return null;
 }

 internal static List<PriceAlertHit> EvaluatePriceTargetHits(
  Dictionary<string,PriceTargetEntry> targets,
  Dictionary<string,PriceAlertSeenEntry> seenMap,
  string productsRawJson,
  long nowMs,
  out bool seenChanged){
  return EvaluateCombinedPriceTargetHits(targets,seenMap,productsRawJson,null,nowMs,out seenChanged);
 }

 internal static List<PriceAlertHit> EvaluateCombinedPriceTargetHits(
  Dictionary<string,PriceTargetEntry> targets,
  Dictionary<string,PriceAlertSeenEntry> seenMap,
  string productsRawJson,
  IList<Board> marketBoards,
  long nowMs,
  out bool seenChanged){
  var hits=new List<PriceAlertHit>();
  seenChanged=false;
  if(seenMap==null)return hits;

  if(targets==null||targets.Count==0){
   if(seenMap.Count>0){
    seenMap.Clear();
    seenChanged=true;
   }
   return hits;
  }

  List<string> removed=null;
  foreach(var k in seenMap.Keys){
   if(!targets.ContainsKey(k)){
    if(removed==null)removed=new List<string>();
    removed.Add(k);
   }
  }
  if(removed!=null){
   for(int i=0;i<removed.Count;i++)seenMap.Remove(removed[i]);
   seenChanged=true;
  }

  var bestByKey=new Dictionary<string,ProductQuoteSnapshot>(StringComparer.Ordinal);

  if(!string.IsNullOrWhiteSpace(productsRawJson)&&IsLikelyValidJson(productsRawJson)){
   Dictionary<string,object> root=null;
   try{
    root=Codec().DeserializeObject(productsRawJson) as Dictionary<string,object>;
   }catch(Exception){
    root=null;
   }
   object itemsObj;
   if(root!=null&&root.TryGetValue("items",out itemsObj)&&itemsObj!=null){
    var items=itemsObj as System.Collections.IEnumerable;
    if(items!=null){
     foreach(object rowObj in items){
      var row=rowObj as Dictionary<string,object>;
      if(row==null)continue;
      object nameObj;
      if(!row.TryGetValue("display_name",out nameObj)||nameObj==null){
       if(!row.TryGetValue("product",out nameObj)||nameObj==null){
        row.TryGetValue("plan",out nameObj);
       }
      }
      string displayName=nameObj==null?"":Convert.ToString(nameObj,CultureInfo.InvariantCulture).Trim();
      string key=NormalizeProductKey(displayName);
      if(string.IsNullOrEmpty(key)||!targets.ContainsKey(key))continue;

      object curObj;
      if(row.TryGetValue("price_currency",out curObj)&&curObj!=null){
       string currency=Convert.ToString(curObj,CultureInfo.InvariantCulture).Trim();
       if(currency.Length>0&&!string.Equals(currency,"CNY",StringComparison.OrdinalIgnoreCase))continue;
      }

      object stockObj;
      int inStockCount;
      if(!row.TryGetValue("in_stock_count",out stockObj)||!TryParseNonNegInt(stockObj,out inStockCount)||inStockCount<=0)continue;

      object priceObj;
      decimal lowestPrice;
      if(!row.TryGetValue("lowest_price",out priceObj)||!TryParsePositiveDecimal(priceObj,out lowestPrice))continue;

      ProductQuoteSnapshot existing;
      if(!bestByKey.TryGetValue(key,out existing)||lowestPrice<existing.LowestPrice){
       bestByKey[key]=new ProductQuoteSnapshot{
        DisplayName=displayName,
        LowestPrice=lowestPrice,
        InStockCount=inStockCount,
        Channel="综合比价"
       };
      }
     }
    }
   }
  }

  if(marketBoards!=null&&marketBoards.Count>0){
   DateTimeOffset nowDto=new DateTimeOffset(epoch.AddMilliseconds(nowMs),TimeSpan.Zero);
   for(int bi=0;bi<marketBoards.Count;bi++){
    var b=marketBoards[bi];
    if(b==null||!string.IsNullOrEmpty(b.error)||b.rows==null||b.rows.Count==0)continue;
    DateTimeOffset boardTs;
    if(string.IsNullOrWhiteSpace(b.stamp)||!DateTimeOffset.TryParse(b.stamp,CultureInfo.InvariantCulture,DateTimeStyles.None,out boardTs))continue;
    TimeSpan boardAge=nowDto-boardTs;
    if(boardAge<TimeSpan.FromMinutes(-10)||boardAge>=TimeSpan.FromHours(24))continue;

    string siteName=(b.site??"").Trim();
    for(int qi=0;qi<b.rows.Count;qi++){
     var q=b.rows[qi];
     if(q==null||q.price<=0m||q.stockNum==0)continue;
     if(string.Equals((q.stock??"").Trim(),"0",StringComparison.Ordinal))continue;
     if(q.ephemeral)continue;
     string w=(q.warranty??"").Trim();
     if(string.Equals(w,"none",StringComparison.OrdinalIgnoreCase)||string.Equals(w,"无质保",StringComparison.Ordinal))continue;
     if(marketAlertNoiseRegex.IsMatch(q.title??""))continue;

     string key=ResolveMarketTargetKey(q.product,targets);
     if(string.IsNullOrEmpty(key))continue;
     PriceTargetEntry targetEntry;
     if(!targets.TryGetValue(key,out targetEntry)||targetEntry==null||targetEntry.target<=0m)continue;
     if(q.price<targetEntry.target*MarketAlertMinPriceRatio)continue;

     ProductQuoteSnapshot existing;
     bool hasExisting=bestByKey.TryGetValue(key,out existing);
     if(!hasExisting||q.price<existing.LowestPrice){
      string displayName;
      if(hasExisting&&!string.IsNullOrEmpty(existing.DisplayName)){
       displayName=existing.DisplayName;
      }else if(!string.IsNullOrEmpty(targetEntry.name)&&!string.Equals(targetEntry.name,key,StringComparison.Ordinal)){
       displayName=targetEntry.name;
      }else if(!string.IsNullOrWhiteSpace(q.product)){
       displayName=q.product.Trim();
      }else{
       displayName=targetEntry.name??key;
      }
      int stockCount=q.stockNum>0?q.stockNum:1;
      if(hasExisting)stockCount=Math.Max(existing.InStockCount,stockCount);
      string shopName=(q.shop??"").Trim();
      string channel=string.IsNullOrEmpty(shopName)
       ?(string.IsNullOrEmpty(siteName)?"多站比价":siteName)
       :(string.IsNullOrEmpty(siteName)?shopName:(siteName+" · "+shopName));
      bestByKey[key]=new ProductQuoteSnapshot{
       DisplayName=displayName,
       LowestPrice=q.price,
       InStockCount=stockCount,
       Channel=channel
      };
     }
    }
   }
  }

  foreach(var pair in bestByKey){
   string key=pair.Key;
   var quote=pair.Value;
   PriceTargetEntry targetEntry;
   if(!targets.TryGetValue(key,out targetEntry)||targetEntry==null||targetEntry.target<=0m)continue;
   decimal targetPrice=targetEntry.target;

   if(quote.LowestPrice>targetPrice){
    if(seenMap.Remove(key))seenChanged=true;
    continue;
   }

   PriceAlertSeenEntry prev;
   bool hasPrev=seenMap.TryGetValue(key,out prev)&&prev!=null;
   bool shouldAlert=false;
   if(!hasPrev){
    shouldAlert=true;
   }else if(prev.lastAlertPrice-quote.LowestPrice>=PriceDropReAlertThreshold){
    shouldAlert=true;
   }else if(prev.lastTargetPrice>0m&&targetPrice>prev.lastTargetPrice){
    shouldAlert=true;
   }else if(prev.lastTargetPrice<=0m||targetPrice<prev.lastTargetPrice){
    prev.lastTargetPrice=targetPrice;
    seenChanged=true;
   }

   if(shouldAlert){
    seenMap[key]=new PriceAlertSeenEntry{
     lastAlertPrice=quote.LowestPrice,
     lastTargetPrice=targetPrice,
     lastAlertTimeMs=nowMs
    };
    seenChanged=true;
    string shownName=!string.IsNullOrEmpty(quote.DisplayName)
     ?quote.DisplayName
     :(!string.IsNullOrEmpty(targetEntry.name)?targetEntry.name:key);
    hits.Add(new PriceAlertHit{
     Key=key,
     DisplayName=shownName,
     CurrentPrice=quote.LowestPrice,
     TargetPrice=targetPrice,
     InStockCount=quote.InStockCount,
     Channel=string.IsNullOrEmpty(quote.Channel)?"综合比价":quote.Channel
    });
   }
  }

  hits.Sort((a,b)=>{
   decimal diffA=a.TargetPrice-a.CurrentPrice;
   decimal diffB=b.TargetPrice-b.CurrentPrice;
   int cmp=diffB.CompareTo(diffA);
   if(cmp!=0)return cmp;
   cmp=a.CurrentPrice.CompareTo(b.CurrentPrice);
   if(cmp!=0)return cmp;
   return string.CompareOrdinal(a.Key,b.Key);
  });
  return hits;
 }

 List<Board> LoadFreshMarketBoardsForAlerts(){
  try{
   if(!File.Exists(marketFile))return null;
   if(DateTime.UtcNow-File.GetLastWriteTimeUtc(marketFile)>=MarketSnapshotTtl)return null;
   var loaded=LoadBoards();
   if(loaded==null||loaded.Count==0)return null;
   var now=DateTimeOffset.UtcNow;
   var fresh=new List<Board>(loaded.Count);
   for(int i=0;i<loaded.Count;i++){
    var b=loaded[i];
    if(b!=null&&string.IsNullOrEmpty(b.error)&&IsFreshSnapshot(b,now))fresh.Add(b);
   }
   return fresh;
  }catch(Exception){
   return null;
  }
 }

 string TryReadLatestProductsRawJson(){
  string cacheDir=Path.Combine(dir,"cache");
  string content,chosen;
  if(TryLoadFirstValidFeed(new[]{
   Path.Combine(cacheDir,"live-products.json"),
   Path.Combine(cacheDir,"live-local.json"),
   Path.Combine(cacheDir,"local.json"),
   Path.Combine(dir,"local.json")
  },true,out content,out chosen)){
   return content;
  }
  return null;
 }

 void CheckPriceTargetAlerts(string productsRawJson,IList<Board> marketBoards=null){
  if(IsDisposed)return;
  if(string.IsNullOrWhiteSpace(productsRawJson)&&(marketBoards==null||marketBoards.Count==0))return;
  bool hasTargets;
  lock(priceAlertSync){
   EnsurePriceAlertStateLoaded();
   hasTargets=priceTargets!=null&&priceTargets.Count>0;
  }
  IList<Board> boardsToCheck=marketBoards;
  if(boardsToCheck==null&&hasTargets){
   boardsToCheck=LoadFreshMarketBoardsForAlerts();
  }
  List<PriceAlertHit> hits;
  long nowMs=(long)(DateTime.UtcNow-epoch).TotalMilliseconds;
  lock(priceAlertSync){
   EnsurePriceAlertStateLoaded();
   bool seenChanged;
   hits=EvaluateCombinedPriceTargetHits(priceTargets,priceAlertSeen,productsRawJson,boardsToCheck,nowMs,out seenChanged);
   if(seenChanged){
    try{
     SaveAtomicUtf8(priceAlertSeenFile,Codec().Serialize(priceAlertSeen));
    }catch(Exception){}
   }
  }
  if(hits!=null&&hits.Count>0){
   PopupPriceHits(hits);
  }
 }

 void CheckMarketPriceTargetAlerts(IList<Board> marketBoards){
  if(IsDisposed||marketBoards==null||marketBoards.Count==0)return;
  bool hasTargets;
  lock(priceAlertSync){
   EnsurePriceAlertStateLoaded();
   hasTargets=priceTargets!=null&&priceTargets.Count>0;
  }
  if(!hasTargets)return;
  string productsRawJson=TryReadLatestProductsRawJson();
  CheckPriceTargetAlerts(productsRawJson,marketBoards);
 }

 void PopupPriceHits(List<PriceAlertHit> hits){
  if(IsDisposed||hits==null||hits.Count==0)return;
  if(InvokeRequired){
   try{BeginInvoke((Action)(()=>PopupPriceHits(hits)));}catch(InvalidOperationException){}
   return;
  }
  if(priceToast!=null&&!priceToast.IsDisposed)priceToast.Close();
  var f=priceToast=new AlertForm{
   FormBorderStyle=FormBorderStyle.None,
   ShowInTaskbar=false,
   TopMost=true,
   StartPosition=FormStartPosition.Manual,
   BackColor=Color.FromArgb(16,29,53)
  };
  float scale;using(var g=CreateGraphics())scale=g.DpiX/96f;
  Func<int,int> px=v=>(int)(v*scale);
  var area=Screen.FromControl(this).WorkingArea;
  f.ClientSize=new Size(px(372),px(152));
  int yOffset=(toast!=null&&!toast.IsDisposed&&toast.Visible)?(toast.Height+px(10)):0;
  f.Location=new Point(area.Right-f.Width-px(15),area.Bottom-f.Height-px(15)-yOffset);
  f.Paint+=(s,e)=>{
   using(var borderPen=new Pen(Color.FromArgb(46,96,122),1)){
    e.Graphics.DrawRectangle(borderPen,0,0,f.ClientSize.Width-1,f.ClientSize.Height-1);
   }
  };
  var accentBar=new Panel{
   BackColor=Color.FromArgb(16,185,129),
   Bounds=new Rectangle(0,0,f.ClientSize.Width,Math.Max(3,px(3)))
  };
  var headFont=new Font("Microsoft YaHei UI",10,FontStyle.Bold);
  var descFont=new Font("Microsoft YaHei UI",9.5f);
  var btnFont=new Font("Microsoft YaHei UI",9,FontStyle.Bold);
  var first=hits[0];
  string firstHitKey=first.Key;
  string headText="实时比价  ·  "+hits.Count+" 款商品已达目标价";
  string priceLine=first.DisplayName+" 现价 ¥"+first.CurrentPrice.ToString("0.00",CultureInfo.InvariantCulture)+(string.IsNullOrEmpty(first.Channel)?"":" ["+first.Channel+"]")+"（目标 ¥"+first.TargetPrice.ToString("0.00",CultureInfo.InvariantCulture)+"）";
  if(hits.Count>1){
   priceLine+="\n另有 "+(hits.Count-1)+" 款商品同时达标";
  }
  var head=new Label{
   Text=headText,
   ForeColor=Color.FromArgb(251,191,36),
   Font=headFont,
   UseMnemonic=false,
   Bounds=new Rectangle(px(16),px(14),px(302),px(26))
  };
  var desc=new Label{
   Text=priceLine,
   ForeColor=Color.FromArgb(236,253,245),
   AutoEllipsis=true,
   UseMnemonic=false,
   Font=descFont,
   Bounds=new Rectangle(px(16),px(45),px(340),px(52))
  };
  var open=new Button{
   Text="查看报价 →",
   FlatStyle=FlatStyle.Flat,
   BackColor=Color.FromArgb(16,185,129),
   ForeColor=Color.FromArgb(10,22,36),
   Font=btnFont,
   Cursor=Cursors.Hand,
   Bounds=new Rectangle(px(16),px(108),px(116),px(31))
  };
  open.FlatAppearance.BorderSize=0;
  var close=new Button{
   Text="×",
   FlatStyle=FlatStyle.Flat,
   ForeColor=Color.FromArgb(186,204,226),
   Bounds=new Rectangle(px(332),px(9),px(31),px(28))
  };
  close.FlatAppearance.BorderSize=0;
  close.Click+=(s,e)=>f.Close();
  open.Click+=(s,e)=>{
   f.Close();
   pendingNavPage=null;
   pendingHostCommand=null;
   pendingPriceAlertKey=firstHitKey;
   RestoreWindow();
   SendAlerts();
  };
  f.Controls.AddRange(new Control[]{accentBar,head,desc,open,close});
  var timeout=new Timer{Interval=18000};
  timeout.Tick+=(s,e)=>f.Close();
  f.FormClosed+=(s,e)=>{timeout.Dispose();headFont.Dispose();descFont.Dispose();btnFont.Dispose();};
  f.Show();
  timeout.Start();
 }
}
