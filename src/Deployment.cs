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
 static string Pick(Dictionary<string,string> a,string key,string options){
    string v;
    if(!a.TryGetValue(key,out v)||!options.Split(' ').Contains(v))throw new Exception("Lựa chọn không hợp lệ: "+key);
    return v;
 }
 internal static string Config(Dictionary<string,string> a){
    var product=Pick(a,"product","O365ProPlusRetail O365BusinessRetail ProPlus2024Volume ProPlus2021Volume");
    string channel=product.Contains("2024")?"PerpetualVL2024":product.Contains("2021")?"PerpetualVL2021":"Current";
    var apps=a["apps"].Split(',');
    var available="Word Excel PowerPoint Outlook OneNote Access".Split(' ');
    if(!apps.Any()||apps.Except(available).Any())throw new Exception("Chọn ứng dụng Office.");
    var excluded=available.Except(apps).Concat(new[]{"Lync","OneDrive","Groove","Teams"});
    if(channel!="PerpetualVL2024")excluded=excluded.Concat(new[]{"Publisher"});
    return "<Configuration><Add OfficeClientEdition=\""+Pick(a,"bits","32 64")+"\" Channel=\""+channel+"\"><Product ID=\""+product+"\"><Language ID=\""+Pick(a,"lang","vi-vn en-us")+"\"/>"+
     String.Concat(excluded.Select(x=>"<ExcludeApp ID=\""+x+"\"/>"))+"</Product></Add><Display Level=\"Full\" AcceptEULA=\"FALSE\"/></Configuration>";
 }
 internal static object Run(Dictionary<string,string> a,AppInstallerService apps){
    if(Interlocked.Exchange(ref busy,1)!=0)return new {ok=false,message="Đang chạy tác vụ cài đặt."};
    try{
      if(a.ContainsKey("action")&&new[]{"fresh","direct","inventory","inspect","preflight"}.Contains(a["action"]))return FreshSetup.Create(a,apps);
      var action=Pick(a,"action","scan upgrade xml download install offline");
      var header="$action='"+action+"'\r\n";
      if(action=="scan"||action=="upgrade"){
        header+="$updates='"+Pick(a,"updates","Enable Disable")+"'\r\n";
        SetProgress(action,0,action=="upgrade"?3:2,"Chọn ISO & kiểm tra tương thích","Chọn ISO Windows gốc và xác nhận trên hộp thoại Windows…",20);
      }else{
        header+="$xml='"+Config(a)+"'\r\n";
        SetProgress(action,0,2,"Đang xử lý Office","Chọn thư mục và theo dõi tiến trình Office Deployment Tool…",30);
      }
      string script;
      using(var r=new StreamReader(typeof(Deployment).Assembly.GetManifestResourceStream("Deployment.ps1")))script=header+r.ReadToEnd();
      var info=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe"),"-NoProfile -STA -EncodedCommand "+Convert.ToBase64String(Encoding.Unicode.GetBytes(script))){
         CreateNoWindow=true,UseShellExecute=false,RedirectStandardOutput=true,StandardOutputEncoding=Encoding.UTF8,WorkingDirectory=Environment.SystemDirectory};
      using(var p=Process.Start(info)){
        var message=p.StandardOutput.ReadToEnd().Trim();p.WaitForExit();
        bool ok=p.ExitCode==0;
        var text=message.Length==0?"Không nhận được kết quả từ PowerShell.":message;
        FinishProgress(ok,text);
        return new {ok=ok,message=text};
      }
    }catch(Exception e){FinishProgress(false,e.Message);return new {ok=false,message=e.Message};}
    finally{Interlocked.Exchange(ref busy,0);}
 }
}
}
