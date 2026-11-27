using System.Diagnostics;
using System.Security.Principal;
using System.Runtime.InteropServices;
namespace OrbitBleLab;
internal static class Program
{
    internal static readonly string DataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OrbitToolbox", "BluetoothLab");
    [STAThread]
    static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (args.Contains("--self-test")) return Checks.Run();
        if (args.Contains("--probe"))
        {
            var lines = BleServer.ProbeAsync().GetAwaiter().GetResult();
            string report = Path.Combine(AppContext.BaseDirectory, "ble-lab-probe.txt"); File.WriteAllLines(report, lines); return lines.Contains("GattServerAvailable=True") ? 0 : 1;
        }
        using var instance = new Mutex(true, @"Local\OrbitBleLab-" + WindowsIdentity.GetCurrent().User!.Value, out bool first);
        if (!first)
        {
            nint handle = FindWindow(null, "星环 BLE 协议实验 · 未证实米家绑定");
            if (handle != 0) { ShowWindow(handle, 9); SetForegroundWindow(handle); }
            else MessageBox.Show("BLE 实验程序已在当前 Windows 账号中运行。", "星环 BLE 协议实验");
            return 0;
        }
        try { Directory.CreateDirectory(DataFolder); Application.Run(new MainForm(args.Contains("--start"), args.Contains("--pair-window"))); return 0; }
        catch (Exception ex) { MessageBox.Show($"BLE 实验未启动（错误码 0x{ex.HResult:X8}）。没有广播或执行电脑控制。", "星环 BLE 协议实验"); return 1; }
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint FindWindow(string? className, string? windowName);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint window);
}
