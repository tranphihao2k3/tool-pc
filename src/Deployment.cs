using System;
using System.IO;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Linq;
using System.Threading;

namespace LapDoctor {
internal static class Deployment {
 static int busy;
 static readonly object progressLock=new object();
 static string pAction="",pPhase="",pDetail="";
 static int pStep,pTotal,pPct;
 static bool pRunning,pDone,pError;
 internal static void SetProgress(string action,int step,int total,string phase,string detail,int pct){
    lock(progressLock){pAction=action??"";pStep=step;pTotal=total;pPhase=phase??"";pDetail=detail??"";pPct=Math.Max(0,Math.Min(100,pct));pRunning=true;pDone=false;pError=false;}
 }
 internal static void FinishProgress(bool ok,string detail){
    lock(progressLock){pRunning=false;pDone=ok;pError=!ok;if(ok){pPct=100;if(pTotal>0)pStep=pTotal;}if(!String.IsNullOrEmpty(detail))pDetail=detail;}
 }
 internal static Dictionary<string,object> GetProgress(){
    lock(progressLock){
      return new Dictionary<string,object>{
        {"action",pAction},{"running",pRunning},{"done",pDone},{"error",pError},
        {"step",pStep},{"total",pTotal},{"pct",pPct},{"phase",pPhase},{"detail",pDetail}
      };
    }
 }
 internal static volatile string OfficePhase="";
 static string Pick(Dictionary<string,string> a,string key,string options){
    string v;
    if(!a.TryGetValue(key,out v)||!options.Split(' ').Contains(v))throw new Exception("Lựa chọn không hợp lệ: "+key);
    return v;
 }
 internal static string Config(Dictionary<string,string> a){
    var product=Pick(a,"product","O365ProPlusRetail O365BusinessRetail O365HomePremRetail ProPlus2024Volume Standard2024Volume ProPlus2024Retail Professional2024Retail HomeBusiness2024Retail Home2024Retail ProPlus2021Volume Standard2021Volume ProPlus2021Retail Professional2021Retail HomeBusiness2021Retail HomeStudent2021Retail ProPlus2019Volume Standard2019Volume");
    string channel=product.EndsWith("Volume")?"PerpetualVL"+product.Substring(product.Length-10,4):"Current";
    var apps=a["apps"].Split(',');
    var available="Word Excel PowerPoint Outlook OneNote Access".Split(' ');
    if(!apps.Any()||apps.Except(available).Any())throw new Exception("Chọn ứng dụng Office.");
    if((product.StartsWith("Standard")||product.StartsWith("Home"))&&apps.Contains("Access"))throw new Exception("Phiên bản này không gồm Access.");
    if((product.StartsWith("HomeStudent")||product.StartsWith("Home2024"))&&apps.Contains("Outlook"))throw new Exception("Phiên bản này không gồm Outlook.");
    var excluded=available.Except(apps).Concat(new[]{"Lync","OneDrive","Groove","Teams"});
    if(channel!="PerpetualVL2024")excluded=excluded.Concat(new[]{"Publisher"});
    return "<Configuration><Add OfficeClientEdition=\""+Pick(a,"bits","32 64")+"\" Channel=\""+channel+"\"><Product ID=\""+product+"\"><Language ID=\""+Pick(a,"lang","vi-vn en-us")+"\"/>"+
     String.Concat(excluded.Select(x=>"<ExcludeApp ID=\""+x+"\"/>"))+"</Product></Add><Display Level=\"Full\" AcceptEULA=\"FALSE\"/></Configuration>";
 }
 internal static object Run(Dictionary<string,string> a,AppInstallerService apps){
    if(Interlocked.Exchange(ref busy,1)!=0)return new {ok=false,message="Đang chạy tác vụ cài đặt."};
    bool trackWindows=false;
    try{
      trackWindows=a.ContainsKey("action")&&new[]{"scan","upgrade","direct","fresh","preflight"}.Contains(a["action"]);
      if(a.ContainsKey("action")&&new[]{"fresh","direct","inventory","inspect","preflight","createStage"}.Contains(a["action"]))return FreshSetup.Create(a,apps);
      var action=Pick(a,"action","scan upgrade xml download install offline officeScan");
      var header="$action='"+action+"'\r\n";
      if(action=="scan"||action=="upgrade"){
        header+="$updates='"+Pick(a,"updates","Enable Disable")+"'\r\n";
        SetProgress(action,0,action=="upgrade"?3:2,"Chọn ISO & kiểm tra tương thích","Chọn ISO Windows gốc và xác nhận trên hộp thoại Windows…",20);
      }else{
        if(action!="officeScan")header+="$xml='"+Config(a)+"'\r\n";
        bool clean=a.ContainsKey("clean")&&a["clean"]=="true"&&(action=="install"||action=="offline");
        header+="$clean=$"+(clean?"true":"false")+"\r\n";
        if(action=="install"||action=="offline")header+="$selectedApps='"+a["apps"]+"'\r\n";
        if(action=="install"||action=="offline"||action=="officeScan")
          using(var scan=new StreamReader(typeof(Deployment).Assembly.GetManifestResourceStream("OfficeScan.ps1")))header+=scan.ReadToEnd()+"\r\n";
      }
      string script;
      using(var r=new StreamReader(typeof(Deployment).Assembly.GetManifestResourceStream("Deployment.ps1")))script=header+r.ReadToEnd();
      if(action=="scan"||action=="upgrade")
        using(var win=new StreamReader(typeof(Deployment).Assembly.GetManifestResourceStream("UpgradeTask.ps1")))script=script.Replace("# WINDOWS_TASK",win.ReadToEnd());
      var info=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe"),"-NoProfile -STA -EncodedCommand "+Convert.ToBase64String(Encoding.Unicode.GetBytes(script))){
         CreateNoWindow=true,UseShellExecute=false,RedirectStandardOutput=true,StandardOutputEncoding=Encoding.UTF8,WorkingDirectory=Environment.SystemDirectory};
      using(var p=Process.Start(info)){
        var output=new StringBuilder();
        string line;
        while((line=p.StandardOutput.ReadLine())!=null){
          if(line.StartsWith("LAP_PHASE:"))OfficePhase=line.Substring(10);
          else output.AppendLine(line);
        }
        var message=output.ToString().Trim();p.WaitForExit();
        bool ok=p.ExitCode==0;
        var text=message.Length==0?"Không nhận được kết quả từ PowerShell.":message;
        if(trackWindows)FinishProgress(ok,text);
        return new {ok=ok,message=text};
      }
    }catch(Exception e){if(trackWindows)FinishProgress(false,e.Message);return new {ok=false,message=e.Message};}
    finally{OfficePhase="";Interlocked.Exchange(ref busy,0);}
 }
}
}
