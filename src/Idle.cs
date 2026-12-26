using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.WinForms;
partial class PriceMemoLive {
 [DllImport("psapi.dll",SetLastError=true)]
 static extern bool EmptyWorkingSet(IntPtr hProcess);

 [DllImport("kernel32.dll",SetLastError=true)]
 static extern bool SetProcessWorkingSetSize(IntPtr hProcess,IntPtr dwMinimumWorkingSetSize,IntPtr dwMaximumWorkingSetSize);

 internal static void CompactMemory(bool trimWorkingSet){
  try{
   GCSettings.LargeObjectHeapCompactionMode=GCLargeObjectHeapCompactionMode.CompactOnce;
   GC.Collect(2,GCCollectionMode.Optimized,false);
  }catch(Exception){}
  if(!trimWorkingSet)return;
  try{
   using(var proc=Process.GetCurrentProcess()){
    IntPtr handle=proc.Handle;
    bool trimmed=false;
    try{
     trimmed=EmptyWorkingSet(handle);
    }catch(DllNotFoundException){}catch(EntryPointNotFoundException){}
    if(!trimmed){
     try{
      SetProcessWorkingSetSize(handle,(IntPtr)(-1),(IntPtr)(-1));
     }catch(DllNotFoundException){}catch(EntryPointNotFoundException){}
    }
   }
  }catch(Exception){}
 }

 WebView2 view;
 volatile bool hasActiveView;
 volatile bool uiReady;
 string[] pendingAlerts;
 string pendingPriceAlertKey;
 int? pendingNavPage;
 string pendingHostCommand;
 bool slimCachesStarted;
 string rssStatus="缓存";
 readonly Timer release=new Timer{Interval=18000};
 readonly Timer recover=new Timer{Interval=1500};
 bool CanPost { get{return uiReady&&view!=null&&!view.IsDisposed&&!IsDisposed&&view.CoreWebView2!=null&&view.Source!=null&&view.Source.AbsoluteUri==home;} }
 void QueueRecovery(){
  if(IsDisposed||Visible)return;
  recover.Stop();recover.Start();
 }
 void ReleasePage(){
  release.Stop();
  if(Visible||IsDisposed||view==null)return;
  marketOpen=false;
  var old=view;view=null;hasActiveView=false;uiReady=false;
  previousHashes=null;
  hasFullRawFeeds=false;
  lastSentMarketFileUtc=DateTime.MinValue;
  inFlightMarketFileUtc=DateTime.MinValue;
  inFlightMarketView=null;
  Controls.Remove(old);old.Dispose();
  lock(liveCacheSync){data.Clear();}
  offerCache.Clear();
  System.Threading.Interlocked.Increment(ref originCacheGeneration);
  originBodyCache.Clear();
  CompactPostList(posts);
  posts.TrimExcess();
  filtered.TrimExcess();
  Task.Run(()=>{
   var prevPriority=System.Threading.Thread.CurrentThread.Priority;
   try{
    System.Threading.Thread.CurrentThread.Priority=System.Threading.ThreadPriority.BelowNormal;
    CompactMemory(false);
   }catch(Exception){
   }finally{
    try{System.Threading.Thread.CurrentThread.Priority=prevPriority;}catch(Exception){}
   }
  });
  QueueRecovery();
 }
 void SendAlerts(){
  if(!CanPost)return;
  if(pendingAlerts!=null){
   view.CoreWebView2.PostWebMessageAsJson(Codec().Serialize(new{alertUrls=pendingAlerts}));
   pendingAlerts=null;
  }
  if(!string.IsNullOrEmpty(pendingPriceAlertKey)){
   view.CoreWebView2.PostWebMessageAsJson(Codec().Serialize(new{priceAlertKey=pendingPriceAlertKey}));
   pendingPriceAlertKey=null;
  }
  if(pendingNavPage.HasValue){
   int targetPage=pendingNavPage.Value;
   pendingNavPage=null;
   view.CoreWebView2.PostWebMessageAsJson(Codec().Serialize(new{gotoPage=targetPage}));
  }
  if(!string.IsNullOrEmpty(pendingHostCommand)){
   string cmd=pendingHostCommand;
   pendingHostCommand=null;
   view.CoreWebView2.PostWebMessageAsJson(Codec().Serialize(new{hostCommand=cmd}));
  }
 }
 async void StartSync(){
  try{
   DateTime utcNow=DateTime.UtcNow;
   var tasks=new List<Task>();
   if(!slimCachesStarted){
    slimCachesStarted=true;
    string cacheDir=Path.Combine(dir,"cache");
    tasks.Add(Task.Run(()=>SlimExistingOversizedCachesOnce(cacheDir)));
   }
   tasks.Add(Sync(false));
   tasks.Add(Task.Run(()=>{
    try{
     if(!File.Exists(marketTrendsFile))SyncMarketTrendsFromDisk();
    }catch(Exception){}
    try{
     if(!File.Exists(shopTrustFile))SyncShopTrustFromDisk();
    }catch(Exception){}
    try{
     CheckSubscriptionExpiryAlerts();
    }catch(Exception){}
   }));

   DateTime originUtc;
   int originRemMs;
   if(ShouldSkipNetworkFetch(rssFile,OriginStartupTtl,false,utcNow,out originUtc,out originRemMs)){
    tasks.Add(LoadOriginFromCacheAsync(originUtc,originRemMs));
   }else{
    tasks.Add(UpdateOrigin(false));
   }

   DateTime marketUtc;
   int marketRemMs;
   if(ShouldSkipNetworkFetch(marketFile,MarketsStartupTtl,false,utcNow,out marketUtc,out marketRemMs)&&IsMarketsFileHealthy(marketFile)){
    lastFetch=marketUtc;
    marketClock.Stop();
    marketClock.Interval=marketRemMs;
    marketClock.Start();
    if(marketOpen&&CanPost)SendBoards(false);
   }else{
    tasks.Add(SyncMarkets(false));
   }

   await Task.WhenAll(tasks);
   if(!IsDisposed&&!Visible&&view==null&&!busy&&!updating&&!marketBusy){
    CompactMemory(true);
   }
  }catch(Exception e){
   if(!IsDisposed){
    File.WriteAllText(Path.Combine(dir,"tray-error.txt"),e.Message);
    timer.Start();rssTimer.Start();marketClock.Start();
   }
  }
 }
 void EnsurePage(){
  release.Stop();recover.Stop();
  if(view!=null||IsDisposed)return;
  var page=new WebView2{Dock=DockStyle.Fill};
  view=page;hasActiveView=true;Controls.Add(page);Init(page);
 }
 string Backlog{get{return Path.Combine(dir,"cache","tray-prices");}}
 void RecordPrices(string name,string raw){
  if(InvokeRequired?(uiReady&&hasActiveView):CanPost)return;
  int index=name=="local.json"?0:name=="kawang-lowest.json"?1:name=="official-price.json"?2:-1;
  if(index<0)return;
  try{
   var obj=Codec().Deserialize<Dictionary<string,object>>(raw);
   var prices=new Dictionary<string,string>();
   foreach(Dictionary<string,object> row in (System.Collections.IEnumerable)obj["items"]){
    object key,val;
    if(row.TryGetValue(new[]{"display_name","product","plan"}[index],out key)&&key!=null&&row.TryGetValue(new[]{"lowest_price","lowest_cny","cheapest_cny"}[index],out val)&&val!=null)
     prices[key.ToString()]=Convert.ToString(val,System.Globalization.CultureInfo.InvariantCulture);
   }
   string t=Convert.ToString(obj[index==0?"snapshot_at":"updated_at"]);
   Directory.CreateDirectory(Backlog);
   string file=Path.Combine(Backlog,index+"-"+DateTime.UtcNow.Ticks+".json");
   SaveAtomicUtf8(file,Codec().Serialize(new{index,t,prices}));
   foreach(string f in Directory.GetFiles(Backlog,index+"-*.json").OrderByDescending(x=>x).Skip(index==0?60:180))File.Delete(f);
  }catch(Exception ex){File.WriteAllText(Path.Combine(dir,"cache","price-history-error.txt"),ex.Message);}
 }
 void ReplayHistory(){
  if(!Directory.Exists(Backlog))return;
  var files=Directory.GetFiles(Backlog,"*.json").OrderBy(f=>f).ToArray();
  foreach(var f in files){
   try{
    var batch=Codec().DeserializeObject(File.ReadAllText(f));
    view.CoreWebView2.PostWebMessageAsJson(Codec().Serialize(new{priceBatch=batch,receipt=Path.GetFileName(f)}));
   }catch(ArgumentException){}
  }
 }
}
