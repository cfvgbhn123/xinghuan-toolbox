using Microsoft.Win32;
using System.Runtime.InteropServices;

namespace OrbitToolbox;

internal static class PhotoIntegration
{
    internal static readonly string[] Extensions = [".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff"];
    const string ProgId = "OrbitToolbox.Photo";
    const string Classes = @"Software\Classes\";
    internal static void Register()
    {
        string exe = Environment.ProcessPath!;
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            throw new IOException("请从正式发布版 OrbitToolbox.exe 设置默认看图工具。");
        void Value(string path, string name, string value)
        {
            using var key = Registry.CurrentUser.CreateSubKey(Classes + path);
            key.SetValue(name, value);
        }
        Value(ProgId, "", "星环看图");
        Value(ProgId + @"\DefaultIcon", "", $"\"{exe}\",0");
        Value(ProgId + @"\shell\open\command", "", $"\"{exe}\" --photo-open \"%1\"");
        foreach (string ext in Extensions)
        {
            Value(ext + @"\OpenWithProgids", ProgId, "");
            Value("SystemFileAssociations\\" + ext + @"\shell\OrbitPhoto", "", "使用星环看图打开");
            Value("SystemFileAssociations\\" + ext + @"\shell\OrbitPhoto\command", "", $"\"{exe}\" --photo-open \"%1\"");
        }
        using var capabilities = Registry.CurrentUser.CreateSubKey(@"Software\OrbitToolbox\PhotoCapabilities");
        capabilities.SetValue("ApplicationName", "星环看图");
        capabilities.SetValue("ApplicationDescription", "星环工具箱内置图片浏览器");
        using var associations = capabilities.CreateSubKey("FileAssociations");
        foreach (string ext in Extensions) associations.SetValue(ext, ProgId);
        using var registered = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications");
        registered.SetValue("OrbitToolbox.Photos", @"Software\OrbitToolbox\PhotoCapabilities");
        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
    }
    [DllImport("shell32.dll")] static extern void SHChangeNotify(uint eventId, uint flags, IntPtr item1, IntPtr item2);
}
