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
    using(var sha=System.Security.Cryptography.SHA256.Create())
    using(var stream=File.OpenRead(path))return Convert.ToBase64String(sha.ComputeHash(stream));
 }
 static string DirectScript(string mode,string dir,Dictionary<string,string> selection=null){
    string header="$mode='"+mode+"'\r\n$dir='"+dir.Replace("'","''")+"'\r\n$letterStage='"+(dir.Length>0?dir.Substring(0,1):"")+"'\r\n$iso='"+(selectedIso??"").Replace("'","''")+"'\r\n";
    if(selection!=null){
      foreach(string field in new[]{"target","targetId","stageId"}){
        string value=selection[field];
        if(String.IsNullOrWhiteSpace(value)||value.Length>512)throw new Exception("Quét lại ổ đĩa.");
        header+="$"+field+"='"+value.Replace("'","''")+"'\r\n";
      }
    }
    using(var r=new StreamReader(typeof(FreshSetup).Assembly.GetManifestResourceStream("Direct.ps1")))header+=r.ReadToEnd();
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
      return JsonLite.Serialize(new Dictionary<string,object>{{"iso",selectedIso},{"media",info}});
    }
    if(fingerprint==null||a["iso"]!=selectedIso)throw new Exception("Chọn lại ISO.");
    string stage=a["stage"],index=a["index"];
    if(!Regex.IsMatch(stage,"^[A-Z]$")||!Regex.IsMatch(index,@"^[1-9][0-9]{0,2}$"))throw new Exception("Chọn ổ chứa và phiên bản.");
    if(!Regex.IsMatch(a["target"],@"\A[A-Z]\z")||a["target"]==stage)throw new Exception("Chọn hai phân vùng khác nhau.");
    string dest=stage+@":\LapWin-"+Guid.NewGuid().ToString("N").Substring(0,12);
    if(mode=="preflight"){
       string detail=DirectScript("check",dest,a);
       if(Fingerprint(selectedIso)!=fingerprint)throw new Exception("ISO đã thay đổi. Chọn lại ISO.");
       return detail;
    }
    if(MessageBox.Show(owner,"Chuẩn bị cài mới từ "+selectedIso+" (ảnh số "+index+") tại "+dest+"?\nChỉ tiếp tục với ISO gốc tin cậy. Sao lưu dữ liệu và khóa BitLocker. Bạn sẽ tự chọn phân vùng trong Windows Setup.","LapTool",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)throw new Exception("Đã hủy.");
    string preview=DirectScript("check",dest,a);
    if(Fingerprint(selectedIso)!=fingerprint)throw new Exception("ISO đã thay đổi.");
    if(Directory.Exists(dest))throw new Exception("Thư mục đã tồn tại.");
    Directory.CreateDirectory(dest);
    CopyIso(selectedIso,dest);
    a["dest"]=dest;
    string result=Prepare(a,apps,owner);
    string answer=Path.Combine(dest,"Autounattend.xml");
    var doc=new System.Xml.XmlDocument();doc.Load(answer);
    var pe=doc.CreateElement("settings",doc.DocumentElement.NamespaceURI);
    pe.SetAttribute("pass","windowsPE");
    pe.InnerXml="<component xmlns=\"urn:schemas-microsoft-com:unattend\" xmlns:wcm=\"http://schemas.microsoft.com/WMIConfig/2002/State\" name=\"Microsoft-Windows-Setup\" processorArchitecture=\"amd64\" publicKeyToken=\"31bf3856ad364e35\" language=\"neutral\" versionScope=\"nonSxS\"><ImageInstall><OSImage><InstallFrom><MetaData wcm:action=\"add\"><Key>/IMAGE/INDEX</Key><Value>"+index+"</Value></MetaData></InstallFrom><WillShowUI>Always</WillShowUI></OSImage></ImageInstall></component>";
    doc.DocumentElement.PrependChild(pe);doc.Save(answer);
    DirectScript("prepare",dest);
    if(MessageBox.Show(owner,preview+"\nĐã chuẩn bị "+dest+". Đặt WinPE cho lần khởi động kế tiếp?\nKhông xóa phân vùng chứa bộ cài. Windows Setup sẽ yêu cầu bạn chọn phân vùng đích. Chỉ đồng ý khi đã sao lưu dữ liệu và khóa BitLocker.","LapTool",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return "Đã chuẩn bị "+dest+". Chưa thay đổi khởi động.";
    DirectScript("boot",dest,a);
    return "Đã đặt WinPE cho lần khởi động kế tiếp. Lưu công việc rồi khởi động lại. Giữ nguyên ổ chứa "+dest;
 }

 static string Prepare(Dictionary<string,string> a,AppInstallerService apps,Form owner){
    string ids=Check(a["packages"],Allowed),flags=Check(a["flags"],Options),user=Account(a["user"]);
    var opts=flags.Split(',');
    string locale=a["locale"]=="vi-VN"?"vi-VN":"en-US",zone=a["zone"]=="UTC"?"UTC":"SE Asia Standard Time";
    string office=opts.Contains("office")?Deployment.Config(a):"";
    string iso="";
    if(a["action"]=="fresh"&&a.ContainsKey("source")&&a["source"]=="iso"){
      using(var dlg=new OpenFileDialog{Title="Chọn ISO Windows x64 gốc",Filter="Windows ISO|*.iso"}){
        if(dlg.ShowDialog(owner)!=DialogResult.OK)throw new Exception("Đã hủy.");
        iso=dlg.FileName;
      }
    }
    string target=a["action"]=="direct"?a["dest"]:Folder(owner,iso==""?"Thư mục trống để xuất gói hoặc thư mục gốc USB cài Windows x64 đã tạo":"Chọn gốc USB FAT32 trống để tạo bộ cài UEFI");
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
    if(iso!=""){CopyIso(iso,target);media=true;}
    string result=WritePackage(target,apps,ids,flags,office,officeSrc,Answer(user,password,locale,zone));
    if(user!="")MessageBox.Show(owner,"Ghi lại mật khẩu tạm của "+user+" để đăng nhập lần đầu, sau đó đổi mật khẩu.\n\n"+password,"LapTool • Mật khẩu tạm");
    return (media?"Đã tích hợp. Khởi động từ USB, chọn phân vùng và đăng nhập.":"Đã xuất gói. Chép Autounattend.xml và thư mục sources vào gốc USB cài Windows x64 nguyên bản, rồi khởi động từ USB.")+" "+target+result;
 }
 static string WritePackage(string target,AppInstallerService apps,string ids,string flags,string office,string officeSrc,string answer){
    var opts=flags.Split(',');
    string src=Path.Combine(target,"sources"),oem=Path.Combine(src,"$OEM$"),xml=Path.Combine(target,"Autounattend.xml");
    string work=Path.Combine(target,"LapTool-"+Guid.NewGuid().ToString("N"));
    string root=Path.Combine(work,@"$1\LapSetup");
    Directory.CreateDirectory(root);
    try{
      File.Copy(typeof(FreshSetup).Assembly.Location,Path.Combine(root,"LapTool.exe"));
      File.WriteAllLines(Path.Combine(root,"settings.txt"),new[]{ids,flags});
      if(opts.Contains("drivers")){
        var dest=Directory.CreateDirectory(Path.Combine(root,"Drivers")).FullName;
        if(Run(SystemExe("pnputil.exe"),"/export-driver * \""+dest+"\"",root)!=0 || !Directory.EnumerateFiles(dest,"*.inf",SearchOption.AllDirectories).Any())throw new Exception("Xuất driver không thành công.");
      }
      if(office!=""){
        string dir=Directory.CreateDirectory(Path.Combine(root,"ODT")).FullName;
        File.Copy(Path.Combine(officeSrc,"setup.exe"),Path.Combine(dir,"setup.exe"));
        CopyTree(Path.Combine(officeSrc,"Office"),Path.Combine(dir,"Office"));
        File.WriteAllText(Path.Combine(dir,"config.xml"),office);
      }
      if(ids!="" && opts.Contains("preload")){
        using(var loader=new AppInstallerService(null)){
          loader.UseSetupCache(apps.SaveDirectory);
          Queue(loader,ids,true,s=>{});
        }
      }
      var missing=new List<string>();
      foreach(string id in ids.Split(',').Where(x=>x!="")){
        string file=apps.SetupInstaller(id);
        if(String.IsNullOrEmpty(file)){missing.Add(id);continue;}
        var dest=Directory.CreateDirectory(Path.Combine(root,"apps",id)).FullName;
        File.Copy(file,Path.Combine(dest,Path.GetFileName(file)));
      }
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
    var t=new Thread(()=>{
     try{using(var owner=new Form{TopMost=true,ShowInTaskbar=false,Width=1,Height=1,FormBorderStyle=FormBorderStyle.None}){
        owner.Show();result=args["action"]=="fresh"?Prepare(args,apps,owner):Direct(args,apps,owner);ok=true;
     }}catch(Exception e){result=e.Message;}
    });
    t.SetApartmentState(ApartmentState.STA);t.Start();t.Join();return new {ok=ok,message=result};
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
