using Microsoft.Win32;
using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using System.Text;
using System.Runtime.InteropServices;

namespace OrbitToolbox;
internal static class HubStartup
{
    internal const string KeyPath=@"Software\Microsoft\Windows\CurrentVersion\Run";
    internal static string TaskName=>"OrbitToolbox-"+WindowsIdentity.GetCurrent().User!.Value;
    internal static (int Code,string Text) Run(params string[] args)
    {
        var info=new ProcessStartInfo("schtasks.exe"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};foreach(var a in args)info.ArgumentList.Add(a);
        using var p=Process.Start(info)!;var output=p.StandardOutput.ReadToEndAsync();var error=p.StandardError.ReadToEndAsync();if(!p.WaitForExit(15000)){p.Kill();throw new IOException("任务计划程序响应超时。");}return(p.ExitCode,output.Result+error.Result);
    }
    public static bool Enabled
    {
        get { using var key=Registry.CurrentUser.OpenSubKey(KeyPath);return key?.GetValue("OrbitToolbox") is string || Run("/Query","/TN",TaskName).Code==0; }
    }
    public static void Set(bool enabled)
    {
        using var key=Registry.CurrentUser.CreateSubKey(KeyPath);
        if(!enabled)
        {
            if(Run("/Query","/TN",TaskName).Code==0){var r=Run("/Delete","/TN",TaskName,"/F");if(r.Code!=0)throw new IOException("关闭管理员登录启动需要管理员权限。请点“管理员模式”后重试。\n"+r.Text);}
            key.DeleteValue("OrbitToolbox",false);return;
        }
        if(Run("/Query","/TN",TaskName).Code==0)return;
        var exe=Environment.ProcessPath!;if(Path.GetFileNameWithoutExtension(exe).Equals("dotnet",StringComparison.OrdinalIgnoreCase))throw new IOException("请在发布版 OrbitToolbox.exe 中设置登录启动。");
        key.SetValue("OrbitToolbox","\""+exe+"\" --background");
    }
    public static void SetElevated()
    {
        if(!NetSentinel.Program.IsAdmin)throw new UnauthorizedAccessException("设置管理员登录启动需要管理员权限。");
        string sid=WindowsIdentity.GetCurrent().User!.Value;string E(string s)=>SecurityElement.Escape(s)!;
        var xml=$"""
        <?xml version="1.0" encoding="utf-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo><Description>星环工具箱：流量哨兵与事项提醒统一后台常驻</Description></RegistrationInfo>
          <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{sid}</UserId><Delay>PT15S</Delay></LogonTrigger></Triggers>
          <Principals><Principal id="Author"><UserId>{sid}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
          <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><ExecutionTimeLimit>PT0S</ExecutionTimeLimit><StartWhenAvailable>true</StartWhenAvailable></Settings>
          <Actions Context="Author"><Exec><Command>{E(Environment.ProcessPath!)}</Command><Arguments>--background</Arguments><WorkingDirectory>{E(AppContext.BaseDirectory)}</WorkingDirectory></Exec></Actions>
        </Task>
        """;
        var f=Path.Combine(Path.GetTempPath(),"OrbitStartup-"+Guid.NewGuid().ToString("N")+".xml");
        try{File.WriteAllText(f,xml,Encoding.Unicode);var r=Run("/Create","/TN",TaskName,"/XML",f,"/F");if(r.Code!=0)throw new IOException(r.Text);using var key=Registry.CurrentUser.CreateSubKey(KeyPath);key.DeleteValue("OrbitToolbox",false);}finally{File.Delete(f);}
    }
}
internal static class Migration
{
    public static void Install(bool admin=false)
    {
        string backup=Path.Combine(Entry.Folder,"migration-"+DateTime.Now.ToString("yyyyMMdd-HHmmss"));Directory.CreateDirectory(backup);
        foreach(var dir in new[]{"DailyMemo","NetSentinel"})
        {
            string source=Path.Combine(Entry.Local,dir);if(!Directory.Exists(source))continue;
            string target=Path.Combine(backup,dir);Directory.CreateDirectory(target);
            foreach(var file in Directory.GetFiles(source,"*.json*"))File.Copy(file,Path.Combine(target,Path.GetFileName(file)),true);
        }
        string oldTask="NetSentinel-"+WindowsIdentity.GetCurrent().User!.Value;
        var query=HubStartup.Run("/Query","/TN",oldTask,"/XML");if(query.Code==0)File.WriteAllText(Path.Combine(backup,"old-startup-task.xml"),query.Text);
        using var key=Registry.CurrentUser.CreateSubKey(HubStartup.KeyPath);
        File.WriteAllText(Path.Combine(backup,"old-startup-values.txt"),"DailyMemo="+key.GetValue("DailyMemo")+"\nNetSentinel="+key.GetValue("NetSentinel"));
        StopLegacy();
        if(admin)HubStartup.SetElevated();else HubStartup.Set(true);
        if(query.Code==0)
        {
            var removed=HubStartup.Run("/Delete","/TN",oldTask,"/F");
            if(removed.Code!=0)throw new IOException("已设置工具箱登录启动；旧哨兵的管理员计划任务需要管理员权限才能移除。请运行 --install-admin。"+removed.Text);
        }
        key.DeleteValue("DailyMemo",false);key.DeleteValue("NetSentinel",false);
        string desktop=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        foreach(var name in new[]{"流量哨兵.lnk","每日备忘.lnk"}){string old=Path.Combine(desktop,name);if(File.Exists(old)){File.Copy(old,Path.Combine(backup,name),true);File.Delete(old);}}
        dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        dynamic link=shell.CreateShortcut(Path.Combine(desktop,"星环工具箱.lnk"));
        link.TargetPath=Environment.ProcessPath!;link.WorkingDirectory=AppContext.BaseDirectory;link.Description="流量哨兵、事项提醒与按需工具的统一控制台";link.IconLocation=Environment.ProcessPath!+",0";link.Save();Marshal.FinalReleaseComObject(link);Marshal.FinalReleaseComObject(shell);
        File.WriteAllText(Path.Combine(Entry.Folder,"installation.txt"),"Completed "+DateTime.Now+"\nBackup: "+backup+"\nAdministrator startup: "+admin);
    }
    public static void StopLegacy()
    {
        var targets=Process.GetProcessesByName("NetSentinel").Concat(Process.GetProcessesByName("DailyMemo")).ToArray();
        if(targets.Length==0)return;
        uint session;var key=new StringBuilder(33);int result=RmStartSession(out session,0,key);if(result!=0)throw new IOException("无法创建旧版迁移会话："+result);
        try
        {
            var items=targets.Select(p=>{long t=p.StartTime.ToFileTime();return new UniqueProcess{Pid=p.Id,Start=new(){dwLowDateTime=(int)t,dwHighDateTime=(int)(t>>32)}};}).ToArray();
            result=RmRegisterResources(session,0,null,(uint)items.Length,items,0,null);if(result!=0)throw new IOException("无法登记旧版程序："+result);
            result=RmShutdown(session,0,IntPtr.Zero);if(result!=0)throw new IOException("旧版尚未退出，请从旧版托盘菜单退出后再重试。错误码："+result);
            foreach(var p in targets)if(!p.WaitForExit(8000))throw new IOException(p.ProcessName+" 尚未退出。");
        }
        finally{RmEndSession(session);foreach(var p in targets)p.Dispose();}
    }
    [StructLayout(LayoutKind.Sequential)] struct UniqueProcess{public int Pid;public System.Runtime.InteropServices.ComTypes.FILETIME Start;}
    [DllImport("rstrtmgr.dll",CharSet=CharSet.Unicode)]static extern int RmStartSession(out uint handle,int flags,StringBuilder key);
    [DllImport("rstrtmgr.dll",CharSet=CharSet.Unicode)]static extern int RmRegisterResources(uint handle,uint files,string[]? names,uint count,UniqueProcess[] apps,uint services,string[]? serviceNames);
    [DllImport("rstrtmgr.dll")]static extern int RmShutdown(uint handle,uint flags,IntPtr callback);
    [DllImport("rstrtmgr.dll")]static extern int RmEndSession(uint handle);
}
