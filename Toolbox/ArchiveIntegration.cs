using Microsoft.Win32;
using System.Runtime.InteropServices;

namespace OrbitToolbox;

internal sealed record ArchiveRequest(string File, bool Create);
internal static class ArchiveIntegration
{
    const string Classes = @"Software\Classes\";
    const string ProgId = "OrbitToolbox.Archive";
    static readonly string[] Extensions = [".zip", ".7z", ".rar", ".br", ".tar", ".gz", ".bz2", ".xz", ".zst", ".tgz", ".tbz2", ".txz", ".001"];
    internal static void SetEnabled(bool enabled)
    {
        string exe = Environment.ProcessPath!;
        if (enabled && Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) throw new IOException("请从正式发布版 OrbitToolbox.exe 启用入口。");
        if (enabled)
        {
            void Value(string path, string name, string value) { using var key = Registry.CurrentUser.CreateSubKey(Classes + path); key.SetValue(name, value); }
            Value(ProgId, "", "星环压缩文件"); Value(ProgId + @"\DefaultIcon", "", "\"" + exe + "\",0");
            Value(ProgId + @"\shell\open\command", "", $"\"{exe}\" --archive-open \"%1\"");
            foreach (string ext in Extensions) Value(ext + @"\OpenWithProgids", ProgId, "");
            foreach (string type in new[] { "*", "Directory" })
            {
                Value(type + @"\shell\OrbitCompress", "", "使用星环工具箱压缩…"); Value(type + @"\shell\OrbitCompress", "Icon", exe);
                Value(type + @"\shell\OrbitCompress\command", "", $"\"{exe}\" --archive-add \"%1\"");
            }
            // SystemFileAssociations exposes a verb without changing protected UserChoice.
            foreach (string ext in Extensions)
            {
                Value("SystemFileAssociations\\" + ext + @"\shell\OrbitExtract", "", "使用星环工具箱打开 / 解压…");
                Value("SystemFileAssociations\\" + ext + @"\shell\OrbitExtract\command", "", $"\"{exe}\" --archive-open \"%1\"");
            }
            using var capabilities = Registry.CurrentUser.CreateSubKey(@"Software\OrbitToolbox\Capabilities");
            capabilities.SetValue("ApplicationName", "星环工具箱 · 压缩与解压"); capabilities.SetValue("ApplicationDescription", "7-Zip 与 Brotli 文件压缩工具");
            using var associations = capabilities.CreateSubKey("FileAssociations"); foreach (string ext in Extensions) associations.SetValue(ext, ProgId);
            using var registered = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications"); registered.SetValue("OrbitToolbox.Archive", @"Software\OrbitToolbox\Capabilities");
        }
        else
        {
            Registry.CurrentUser.DeleteSubKeyTree(Classes + ProgId, false);
            foreach (string ext in Extensions)
            {
                using var key = Registry.CurrentUser.OpenSubKey(Classes + ext + @"\OpenWithProgids", true); key?.DeleteValue(ProgId, false);
                Registry.CurrentUser.DeleteSubKeyTree(Classes + "SystemFileAssociations\\" + ext + @"\shell\OrbitExtract", false);
            }
            foreach (string type in new[] { "*", "Directory" }) Registry.CurrentUser.DeleteSubKeyTree(Classes + type + @"\shell\OrbitCompress", false);
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\OrbitToolbox\Capabilities", false);
            using var registered = Registry.CurrentUser.OpenSubKey(@"Software\RegisteredApplications", true); registered?.DeleteValue("OrbitToolbox.Archive", false);
        }
        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
    }
    [DllImport("shell32.dll")] static extern void SHChangeNotify(uint eventId, uint flags, IntPtr item1, IntPtr item2);
}
