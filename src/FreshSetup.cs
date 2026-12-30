using System;
using System.Linq;
using System.IO;
using System.Text;
using System.Threading;
using System.Diagnostics;
using System.Collections.Generic;
using System.Windows.Forms;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace LapDoctor {
internal static class FreshSetup {
 const string Allowed="chrome firefox unikey winrar zalo vlc foxit libreoffice zoom sumatrapdf notepadpp discord vcredist64 vcredist86 directx dotnet8";
 const string Options="desktop clock awake extensions hibernate classic drivers office preload";
 static string Check(string value,string list){
    if(value=="")return "";
    var values=value.Split(',');
    if(values.Except(list.Split(' ')).Any())throw new Exception("Gói không hợp lệ.");
    return String.Join(",",values.Distinct());
 }
 static string Account(string name){
    if(name!="" && (!Regex.IsMatch(name,@"\A[A-Za-z][a-zA-Z0-9_-]{0,18}\z") || Regex.IsMatch(name,@"^(administrator|guest|defaultaccount|user0|system|default|public|wdagutilityaccount|con|prn|aux|nul|com\d|lpt\d)$",RegexOptions.IgnoreCase)))throw new Exception("Tên tài khoản không hợp lệ.");
    return name;
 }
 static string Answer(string user,string password,string locale,string zone){
    var attr=" processorArchitecture=\"amd64\" publicKeyToken=\"31bf3856ad364e35\" language=\"neutral\" versionScope=\"nonSxS\"";
    var shell="<component name=\"Microsoft-Windows-Shell-Setup\""+attr+">";
    string account="";
    if(Account(user)!=""){
       var encoded=Convert.ToBase64String(Encoding.Unicode.GetBytes(password+"Password"));
       account="<UserAccounts><LocalAccounts><LocalAccount wcm:action=\"add\"><Name>"+user+"</Name><Group>Administrators</Group><Password><Value>"+encoded+"</Value><PlainText>false</PlainText></Password></LocalAccount></LocalAccounts></UserAccounts><OOBE><HideOnlineAccountScreens>true</HideOnlineAccountScreens><HideWirelessSetupInOOBE>true</HideWirelessSetupInOOBE></OOBE>";
    }
    return @"<?xml version=""1.0"" encoding=""utf-8""?><unattend xmlns=""urn:schemas-microsoft-com:unattend"" xmlns:wcm=""http://schemas.microsoft.com/WMIConfig/2002/State"">"+
     "<settings pass=\"specialize\">"+shell+"<TimeZone>"+zone+"</TimeZone></component></settings>"+
     "<settings pass=\"oobeSystem\"><component name=\"Microsoft-Windows-International-Core\""+attr+"><InputLocale>0409:00000409</InputLocale><UserLocale>"+locale+"</UserLocale><SystemLocale>"+locale+"</SystemLocale></component>"+
     shell+account+@"<FirstLogonCommands><SynchronousCommand wcm:action=""add""><Order>1</Order><Description>LapTool</Description><CommandLine>cmd.exe /d /c %SystemDrive%\LapSetup\LapTool.exe --finish-windows</CommandLine></SynchronousCommand></FirstLogonCommands></component></settings></unattend>";
 }
 static string Folder(Form owner,string title){
   using(var dlg=new FolderBrowserDialog{Description=title}){
     if(dlg.ShowDialog(owner)!=DialogResult.OK)throw new Exception("Đã hủy.");
     return dlg.SelectedPath;
   }
 }
 static void CopyTree(string src,string dest){
   if((File.GetAttributes(src)&FileAttributes.ReparsePoint)!=0)throw new Exception("Không hỗ trợ liên kết thư mục.");
   Directory.CreateDirectory(dest);
   foreach(var file in Directory.GetFiles(src))File.Copy(file,Path.Combine(dest,Path.GetFileName(file)));
   foreach(var dir in Directory.GetDirectories(src))CopyTree(dir,Path.Combine(dest,Path.GetFileName(dir)));
 }
 static int Run(string exe,string args,string dir){
    using(var p=Process.Start(new ProcessStartInfo(exe,args){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=dir})){p.WaitForExit();return p.ExitCode;}
 }
 static string SystemExe(string name){return Path.Combine(Environment.SystemDirectory,name);}
 static string Queue(AppInstallerService svc,string ids,bool download,Action<string> report){
    var res=svc.StartQueue(ids,download);
    if(!Convert.ToBoolean(res["ok"]))throw new Exception(Convert.ToString(res["message"]));
    while(true){
       var state=svc.GetProgressSnapshot();
       report(state["phase"]+"   "+state["done"]+"/"+state["total"]);
       if(!(bool)state["running"])return String.Join("\r\n",((Dictionary<string,string>)state["itemStates"]).Select(x=>x.Key+" · "+x.Value));
       Thread.Sleep(500);
    }
 }
 static void CopyIso(string iso,string dest){
   var script="$iso='"+iso.Replace("'","''")+"'\r\n$dest='"+dest.Replace("'","''")+"'\r\n";
   using(var reader=new StreamReader(typeof(FreshSetup).Assembly.GetManifestResourceStream("SetupMedia.ps1")))script+=reader.ReadToEnd();
   var info=new ProcessStartInfo(SystemExe(@"WindowsPowerShell\v1.0\powershell.exe"),"-NoProfile -EncodedCommand "+Convert.ToBase64String(Encoding.Unicode.GetBytes(script))){
     CreateNoWindow=true,UseShellExecute=false,RedirectStandardOutput=true,StandardOutputEncoding=Encoding.UTF8,WorkingDirectory=Environment.SystemDirectory};
   using(var p=Process.Start(info)){
     var reason=p.StandardOutput.ReadToEnd().Trim();p.WaitForExit();
     if(p.ExitCode!=0)throw new Exception("Không thể tạo bộ cài. "+reason);
   }
 }
 static string selectedIso, fingerprint;
 static string Fingerprint(string path){
    var fi=new FileInfo(path);
    using(var sha=System.Security.Cryptography.SHA256.Create())
    using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite,1048576)){
      byte[] meta=Encoding.UTF8.GetBytes(fi.Length+"|"+fi.LastWriteTimeUtc.Ticks);
      sha.TransformBlock(meta,0,meta.Length,null,0);
      long len=stream.Length;
      const int chunk=2*1024*1024;
      byte[] buf=new byte[chunk];
      long[] offsets=len<=chunk*3L?new[]{0L}:new[]{0L,len/2-chunk/2,len-chunk};
      foreach(long off in offsets){
        stream.Seek(off,SeekOrigin.Begin);
        int toRead=len<=chunk*3L?(int)len:chunk;
        while(toRead>0){
          int n=stream.Read(buf,0,Math.Min(buf.Length,toRead));
          if(n<=0)break;
          sha.TransformBlock(buf,0,n,null,0);
          toRead-=n;
        }
      }
      sha.TransformFinalBlock(new byte[0],0,0);
      return Convert.ToBase64String(sha.Hash);
    }
 }
 static string DirectScript(string mode,string dir,Dictionary<string,string> selection=null,string stageHeader=null){
    string header="$mode='"+mode+"'\r\n$dir='"+dir.Replace("'","''")+"'\r\n$letterStage='"+(dir.Length>0?dir.Substring(0,1):"")+"'\r\n$iso='"+(selectedIso??"").Replace("'","''")+"'\r\n";
    if(selection!=null){
      foreach(string field in new[]{"target","targetId","stageId"}){
        string value=selection[field];
        if(String.IsNullOrWhiteSpace(value)||value.Length>512)throw new Exception("Quét lại ổ đĩa.");
        header+="$"+field+"='"+value.Replace("'","''")+"'\r\n";
      }
    }
    if(stageHeader!=null)header=stageHeader;
    using(var r=new StreamReader(typeof(FreshSetup).Assembly.GetManifestResourceStream("VolumeEncryption.ps1")))header+=r.ReadToEnd()+"\r\n";
    using(var r=new StreamReader(typeof(FreshSetup).Assembly.GetManifestResourceStream(stageHeader==null?"Direct.ps1":"StagePartition.ps1")))header+=r.ReadToEnd();
    var start=new ProcessStartInfo(SystemExe(@"WindowsPowerShell\v1.0\powershell.exe"),"-NoProfile -EncodedCommand "+Convert.ToBase64String(Encoding.Unicode.GetBytes(header))){
      CreateNoWindow=true,UseShellExecute=false,RedirectStandardOutput=true,StandardOutputEncoding=Encoding.UTF8,WorkingDirectory=Environment.SystemDirectory};
    using(var p=Process.Start(start)){
      string output=p.StandardOutput.ReadToEnd().Trim();p.WaitForExit();
      if(p.ExitCode!=0)throw new Exception(output==""?"Không chạy được PowerShell.":output);
      return output;
    }
 }
 static string Direct(Dictionary<string,string> a,AppInstallerService apps,Form owner){
    string mode=a["action"];
    if(mode=="inventory")return DirectScript(mode,"");
    if(mode=="inspect"){
      using(var dlg=new OpenFileDialog{Title="Chọn ISO Windows gốc x64",Filter="Windows ISO|*.iso"}){
       if(dlg.ShowDialog(owner)!=DialogResult.OK)throw new Exception("Đã hủy chọn ISO.");
       selectedIso=dlg.FileName;fingerprint=null;
      }
      string info=DirectScript("inspect","");
      fingerprint=Fingerprint(selectedIso);
      return JsonLite.Serialize(new Dictionary<string,object>{{"iso",selectedIso},{"media",info},{"isoGiB",(int)Math.Ceiling(new FileInfo(selectedIso).Length/1073741824d)}});
    }
    if(fingerprint==null||a["iso"]!=selectedIso)throw new Exception("Chọn lại ISO.");
    if(mode=="createStage"){
      int size;
      if(a["target"]!="C"||!Int32.TryParse(a["size"],out size)||size<16||size>64)
        throw new Exception("Chỉ tách từ C, dung lượng từ 16 đến 64 GiB.");
      var id=a["targetId"];
      if(String.IsNullOrWhiteSpace(id)||id.Length>512||Fingerprint(selectedIso)!=fingerprint)
        throw new Exception("Quét lại ổ đĩa và chọn lại ISO.");
      int min=(int)Math.Ceiling(new FileInfo(selectedIso).Length/1073741824d)+7;
      if(size<min)throw new Exception("Bộ cài này cần ít nhất "+min+" GiB.");
      string input="$gb="+size+"\r\n$expected='"+id.Replace("'","''")+"'\r\n";
      var plan=JsonLite.ParseFlatObject(DirectScript(mode,"",null,input+"$apply=$false\r\n"));
      string token=plan["token"];
      if(!Regex.IsMatch(token,@"\A[0-9a-fA-F:-]+\z"))throw new Exception("Không xác minh được phân vùng.");
      string msg=plan["summary"]+"\r\n\r\nTạo và định dạng NTFS phân vùng mới LAPTOOL_SETUP. Không xóa ổ này khi cài Windows.\r\n\r\nThay đổi phân vùng có nguy cơ mất dữ liệu. Chỉ chọn Yes khi đã sao lưu, cắm nguồn và đóng các ứng dụng. Không tắt máy khi đang thực hiện.\r\n\r\nTiếp tục thu nhỏ ổ C?";
      if(MessageBox.Show(owner,msg,"LapTool • Xác nhận thay đổi phân vùng",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)
        throw new Exception("Đã hủy. Chưa thay đổi phân vùng.");
      return DirectScript(mode,"",null,input+"$apply=$true\r\n$approved='"+token+"'\r\n");
    }
    string stage=a["stage"],index=a["index"];
    if(!Regex.IsMatch(stage,"^[A-Z]$")||!Regex.IsMatch(index,@"^[1-9][0-9]{0,2}$"))throw new Exception("Chọn ổ chứa và phiên bản.");
    if(!Regex.IsMatch(a["target"],@"\A[A-Z]\z")||a["target"]==stage)throw new Exception("Chọn hai phân vùng khác nhau.");
    string dest=stage+@":\LapWin-"+Guid.NewGuid().ToString("N").Substring(0,12);
    if(mode=="preflight"){
       Deployment.SetProgress("preflight",0,1,"Kiểm tra điều kiện cài đặt","Đang đối chiếu UEFI/GPT, phân vùng, BitLocker và dung lượng trống…",40);
       string detail=DirectScript("check",dest,a);
       if(Fingerprint(selectedIso)!=fingerprint)throw new Exception("ISO đã thay đổi. Chọn lại ISO.");
       Deployment.FinishProgress(true,detail);
       return detail;
    }
    Deployment.SetProgress("direct",0,6,"Xác nhận & kiểm tra trước","Chờ xác nhận cài đặt trong hộp thoại Windows…",8);
    if(MessageBox.Show(owner,"Chuẩn bị cài mới từ "+selectedIso+" (ảnh số "+index+") tại "+dest+"?\nChỉ tiếp tục với ISO gốc tin cậy. Sao lưu dữ liệu và khóa BitLocker. Bạn sẽ tự chọn phân vùng trong Windows Setup.","LapTool",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)throw new Exception("Đã hủy.");
    Deployment.SetProgress("direct",0,6,"Kiểm tra ổ đĩa & chữ ký ISO","Đang kiểm tra lại phân vùng đích, ổ chứa và mã SHA-256 của ISO…",15);
    string preview=DirectScript("check",dest,a);
    if(Fingerprint(selectedIso)!=fingerprint)throw new Exception("ISO đã thay đổi.");
    if(Directory.Exists(dest))throw new Exception("Thư mục đã tồn tại.");
    Directory.CreateDirectory(dest);
    Deployment.SetProgress("direct",1,6,"Giải nén bộ cài Windows từ ISO","Đang chép tệp cài đặt Windows sang "+dest+" (có thể mất 1–3 phút)…",28);
    CopyIso(selectedIso,dest);
    a["dest"]=dest;
    Deployment.SetProgress("direct",2,6,"Đóng gói cấu hình, Driver & ứng dụng","Đang tạo Autounattend.xml và chuẩn bị gói tự động hoàn thiện…",48);
    string result=Prepare(a,apps,owner);
    string answer=Path.Combine(dest,"Autounattend.xml");
    var doc=new System.Xml.XmlDocument();doc.Load(answer);
    var pe=doc.CreateElement("settings",doc.DocumentElement.NamespaceURI);
    pe.SetAttribute("pass","windowsPE");
    pe.InnerXml="<component xmlns=\"urn:schemas-microsoft-com:unattend\" xmlns:wcm=\"http://schemas.microsoft.com/WMIConfig/2002/State\" name=\"Microsoft-Windows-Setup\" processorArchitecture=\"amd64\" publicKeyToken=\"31bf3856ad364e35\" language=\"neutral\" versionScope=\"nonSxS\"><ImageInstall><OSImage><InstallFrom><MetaData wcm:action=\"add\"><Key>/IMAGE/INDEX</Key><Value>"+index+"</Value></MetaData></InstallFrom><WillShowUI>Always</WillShowUI></OSImage></ImageInstall></component>";
    doc.DocumentElement.PrependChild(pe);doc.Save(answer);
    Deployment.SetProgress("direct",3,6,"Tích hợp WinPE (boot.wim)","Đang gắn boot.wim và nhúng lệnh tự khởi chạy Windows Setup…",74);
    DirectScript("prepare",dest);
    Deployment.SetProgress("direct",4,6,"Cấu hình khởi động WinPE (BCD)","Chờ xác nhận đặt WinPE cho lần khởi động kế tiếp…",88);
    if(MessageBox.Show(owner,preview+"\nĐã chuẩn bị "+dest+". Đặt WinPE cho lần khởi động kế tiếp?\nKhông xóa phân vùng chứa bộ cài. Windows Setup sẽ yêu cầu bạn chọn phân vùng đích. Chỉ đồng ý khi đã sao lưu dữ liệu và khóa BitLocker.","LapTool",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return "Đã chuẩn bị "+dest+". Chưa thay đổi khởi động.";
    Deployment.SetProgress("direct",4,6,"Cấu hình khởi động WinPE (BCD)","Đang ghi mục khởi động WinPE vào BCD…",94);
    DirectScript("boot",dest,a);
    return "Đã đặt WinPE cho lần khởi động kế tiếp. Lưu công việc rồi khởi động lại. Giữ nguyên ổ chứa "+dest;
 }

 static string Prepare(Dictionary<string,string> a,AppInstallerService apps,Form owner){
    bool isDirect=a["action"]=="direct";
    string ids=Check(a["packages"],Allowed),flags=Check(a["flags"],Options),user=Account(a["user"]);
    var opts=flags.Split(',');
    string locale=a["locale"]=="vi-VN"?"vi-VN":"en-US",zone=a["zone"]=="UTC"?"UTC":"SE Asia Standard Time";
    string office=opts.Contains("office")?Deployment.Config(a):"";
    string iso="";
    if(!isDirect)Deployment.SetProgress("fresh",0,5,"Chọn nguồn & đích USB","Chọn tệp ISO / thư mục đích trong hộp thoại Windows…",10);
    if(a["action"]=="fresh"&&a.ContainsKey("source")&&a["source"]=="iso"){
      using(var dlg=new OpenFileDialog{Title="Chọn ISO Windows x64 gốc",Filter="Windows ISO|*.iso"}){
        if(dlg.ShowDialog(owner)!=DialogResult.OK)throw new Exception("Đã hủy.");
        iso=dlg.FileName;
      }
    }
    string target=isDirect?a["dest"]:Folder(owner,iso==""?"Thư mục trống để xuất gói hoặc thư mục gốc USB cài Windows x64 đã tạo":"Chọn gốc USB FAT32 trống để tạo bộ cài UEFI");
    string src=Path.Combine(target,"sources"),oem=Path.Combine(src,"$OEM$"),xml=Path.Combine(target,"Autounattend.xml");
    bool media=File.Exists(Path.Combine(target,"setup.exe")) && Directory.Exists(src) && Directory.GetFiles(src,"install.*").Any(x=>Regex.IsMatch(x,@"\.(wim|esd|swm)$",RegexOptions.IgnoreCase));
    if(iso!=""){
      var drive=new DriveInfo(Path.GetPathRoot(target));
      if(!String.Equals(target,drive.RootDirectory.FullName,StringComparison.OrdinalIgnoreCase)||drive.DriveType!=DriveType.Removable||drive.DriveFormat!="FAT32")throw new Exception("Chọn gốc USB rời FAT32. LapTool không định dạng ổ.");
    }
    if((!media||iso!="") && Directory.GetFileSystemEntries(target).Any(x=>!new[]{"System Volume Information","$RECYCLE.BIN"}.Contains(Path.GetFileName(x),StringComparer.OrdinalIgnoreCase)))throw new Exception("Hãy chọn USB trống hoặc chuyển sang chế độ tích hợp USB đã có.");
    if(Directory.Exists(oem)||File.Exists(xml)|| (Directory.Exists(src)&&(File.GetAttributes(src)&FileAttributes.ReparsePoint)!=0))throw new Exception("Đã có cấu hình OEM hoặc đường dẫn không phù hợp. Không ghi đè.");
    string officeSrc=office==""?"":Folder(owner,"Chọn thư mục ODT đã tải từ tab Microsoft Office có setup.exe và Office\\Data");
    if(office!="" && (!File.Exists(Path.Combine(officeSrc,"setup.exe"))||!Directory.Exists(Path.Combine(officeSrc,@"Office\Data"))))throw new Exception("Thiếu bộ cài Office offline.");
    if(MessageBox.Show(owner,"Tạo gói Windows x64 tại "+target+"?\nỨng dụng: "+ids+"\nTùy chọn: "+flags+"\nTài khoản: "+(user==""?"Tạo lúc cài":user+" (quản trị viên, mật khẩu tạm có thể đọc từ XML, đổi ngay sau khi đăng nhập)")+"\nChỉ dùng bộ cài và USB tin cậy.","LapTool",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)throw new Exception("Đã hủy.");
    string password=user==""?"":"Lt!7"+Guid.NewGuid().ToString("N").Substring(0,12);
    if(iso!=""){
      Deployment.SetProgress("fresh",1,5,"Chép bộ cài ISO vào USB","Đang giải nén ISO và tách install.wim (nếu > 4GB) sang "+target+"…",28);
      CopyIso(iso,target);media=true;
    }else if(!isDirect){
      Deployment.SetProgress("fresh",1,5,"Kiểm tra USB / thư mục đích","Đã xác nhận thư mục đích "+target,28);
    }
    string result=WritePackage(target,apps,ids,flags,office,officeSrc,Answer(user,password,locale,zone),isDirect);
    if(user!="")MessageBox.Show(owner,"Ghi lại mật khẩu tạm của "+user+" để đăng nhập lần đầu, sau đó đổi mật khẩu.\n\n"+password,"LapTool • Mật khẩu tạm");
    return (media?"Đã tích hợp. Khởi động từ USB, chọn phân vùng và đăng nhập.":"Đã xuất gói. Chép Autounattend.xml và thư mục sources vào gốc USB cài Windows x64 nguyên bản, rồi khởi động từ USB.")+" "+target+result;
 }
 static string WritePackage(string target,AppInstallerService apps,string ids,string flags,string office,string officeSrc,string answer,bool isDirect){
    var opts=flags.Split(',');
    string act=isDirect?"direct":"fresh";
    int total=isDirect?6:5;
    string src=Path.Combine(target,"sources"),oem=Path.Combine(src,"$OEM$"),xml=Path.Combine(target,"Autounattend.xml");
    string work=Path.Combine(target,"LapTool-"+Guid.NewGuid().ToString("N"));
    string root=Path.Combine(work,@"$1\LapSetup");
    Directory.CreateDirectory(root);
    try{
      File.Copy(typeof(FreshSetup).Assembly.Location,Path.Combine(root,"LapTool.exe"));
      File.WriteAllLines(Path.Combine(root,"settings.txt"),new[]{ids,flags});
      if(opts.Contains("drivers")){
        Deployment.SetProgress(act,2,total,isDirect?"Đóng gói cấu hình, Driver & ứng dụng":"Xuất Driver & đóng gói Office","Đang xuất driver hiện tại của máy bằng pnputil…",isDirect?52:48);
        var dest=Directory.CreateDirectory(Path.Combine(root,"Drivers")).FullName;
        if(Run(SystemExe("pnputil.exe"),"/export-driver * \""+dest+"\"",root)!=0 || !Directory.EnumerateFiles(dest,"*.inf",SearchOption.AllDirectories).Any())throw new Exception("Xuất driver không thành công.");
      }
      if(office!=""){
        Deployment.SetProgress(act,2,total,isDirect?"Đóng gói cấu hình, Driver & ứng dụng":"Xuất Driver & đóng gói Office","Đang chép bộ cài Microsoft Office offline…",isDirect?56:56);
        string dir=Directory.CreateDirectory(Path.Combine(root,"ODT")).FullName;
        File.Copy(Path.Combine(officeSrc,"setup.exe"),Path.Combine(dir,"setup.exe"));
        CopyTree(Path.Combine(officeSrc,"Office"),Path.Combine(dir,"Office"));
        File.WriteAllText(Path.Combine(dir,"config.xml"),office);
      }
      if(ids!="" && opts.Contains("preload")){
        Deployment.SetProgress(act,isDirect?2:3,total,isDirect?"Đóng gói cấu hình, Driver & ứng dụng":"Tải trước & đóng gói ứng dụng","Đang tải trước bộ cài ứng dụng đã chọn…",isDirect?60:68);
        using(var loader=new AppInstallerService(null)){
          loader.UseSetupCache(apps.SaveDirectory);
          Queue(loader,ids,true,s=>Deployment.SetProgress(act,isDirect?2:3,total,isDirect?"Đóng gói cấu hình, Driver & ứng dụng":"Tải trước & đóng gói ứng dụng","Đang tải ứng dụng: "+s,isDirect?64:76));
        }
      }
      var missing=new List<string>();
      foreach(string id in ids.Split(',').Where(x=>x!="")){
        string file=apps.SetupInstaller(id);
        if(String.IsNullOrEmpty(file)){missing.Add(id);continue;}
        var dest=Directory.CreateDirectory(Path.Combine(root,"apps",id)).FullName;
        File.Copy(file,Path.Combine(dest,Path.GetFileName(file)));
      }
      if(!isDirect)Deployment.SetProgress(act,4,total,"Ghi Autounattend.xml & hoàn tất gói","Đang hoàn thiện thư mục $OEM$ và Autounattend.xml…",92);
      if(File.Exists(xml)||Directory.Exists(oem))throw new Exception("Không ghi đè cấu hình hiện có.");
      string pending=work+".xml";
      File.WriteAllText(pending,answer,new UTF8Encoding(false));
      Directory.CreateDirectory(src);
      Directory.Move(work,oem);
      File.Move(pending,xml);
      return missing.Count==0?"":" • Cần mạng: "+String.Join(", ",missing);
    }catch(Exception e){throw new Exception(e.Message+" Kiểm tra tệp tạo dở tại "+target);}
 }
 internal static object Create(Dictionary<string,string> args,AppInstallerService apps){
    string result="";bool ok=false;
    string action=args.ContainsKey("action")?args["action"]:"";
    bool track=action=="direct"||action=="fresh"||action=="preflight";
    var t=new Thread(()=>{
     try{using(var owner=new Form{TopMost=true,ShowInTaskbar=false,Width=1,Height=1,FormBorderStyle=FormBorderStyle.None}){
        owner.Show();result=action=="fresh"?Prepare(args,apps,owner):Direct(args,apps,owner);ok=true;
     }}catch(Exception e){result=e.Message;}
    });
    t.SetApartmentState(ApartmentState.STA);t.Start();t.Join();
    if(track)Deployment.FinishProgress(ok,result);
    return new {ok=ok,message=result};
 }

 internal static int Finish(){
   var root=AppDomain.CurrentDomain.BaseDirectory;
   using(var window=new Form{Text="LapTool • Hoàn thiện Windows",Width=630,Height=420,StartPosition=FormStartPosition.CenterScreen,ControlBox=false})
   using(var text=new TextBox{Multiline=true,ReadOnly=true,Dock=DockStyle.Fill,ScrollBars=ScrollBars.Vertical,Font=new System.Drawing.Font("Segoe UI",11)})
   using(var status=new Label{Dock=DockStyle.Top,Height=44,Text="  Đang chuẩn bị…",TextAlign=System.Drawing.ContentAlignment.MiddleLeft}){
    window.Controls.Add(text);window.Controls.Add(status);
    Action<string> log=s=>window.Invoke(new Action(()=>text.AppendText(s+"\r\n")));
    Action<string> phase=s=>window.Invoke(new Action(()=>status.Text="  "+s));
    var thread=new Thread(()=>{
      try{
        var lines=File.ReadAllLines(Path.Combine(root,"settings.txt"));
        string ids=Check(lines[0],Allowed);
        var options=Check(lines[1],Options).Split(',');
        foreach(string opt in options){
          try{
            phase(opt);int code=0;
            switch(opt){
             case "desktop":
              using(var reg=Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\NewStartPanel"))
               reg.SetValue("{20D04FE0-3AEA-1069-A2D8-08002B30309D}",0,RegistryValueKind.DWord);break;
             case "extensions":
              using(var reg=Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced"))
               reg.SetValue("HideFileExt",0,RegistryValueKind.DWord);break;
             case "classic":
              using(var reg=Registry.CurrentUser.CreateSubKey(@"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32"))
               reg.SetValue("","");break;
             case "clock":code=Run(SystemExe("w32tm.exe"),"/resync",root);break;
             case "awake":code=Run(SystemExe("powercfg.exe"),"/change standby-timeout-ac 0",root);break;
             case "hibernate":code=Run(SystemExe("powercfg.exe"),"/hibernate on",root);break;
             case "drivers":code=Run(SystemExe("pnputil.exe"),@"/add-driver Drivers\*.inf /subdirs /install",root);break;
             default:continue;
            }
            log(opt+" · "+(code==0?"Đã áp dụng":code==3010?"Cần khởi động lại":"Kiểm tra mã "+code));
          }catch(Exception e){log(opt+" · "+e.Message);}
        }
        if(ids!=""){
          using(var hw=new HardwareService())
          using(var service=new AppInstallerService(hw)){
           service.UseSetupCache(Path.Combine(root,"apps"));
           log(Queue(service,ids,false,phase));
          }
        }
        if(options.Contains("office")){
          phase("Microsoft Office");
          string dir=Path.Combine(root,"ODT");
          int code=Run(Path.Combine(dir,"setup.exe"),"/configure config.xml",dir);
          log("Office · "+(code==0?"ODT đã hoàn tất":"Kiểm tra mã "+code));
        }
      }catch(Exception e){log("Lỗi · "+e.Message);}
      phase("Đã kết thúc tác vụ • Kiểm tra kết quả trước khi bàn giao");
      window.Invoke(new Action(()=>{
        window.ControlBox=true;
        try{File.WriteAllText(Path.Combine(root,"result.txt"),text.Text);}catch{ text.AppendText("Không lưu được nhật ký."); }
      }));
    });
    thread.IsBackground=true;
    window.Shown+=(s,e)=>thread.Start();
    Application.Run(window);
   }
   return 0;
 }
}
}
