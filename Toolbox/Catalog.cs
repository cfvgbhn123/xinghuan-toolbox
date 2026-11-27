using System.Diagnostics;
using System.Text.Json;

namespace OrbitToolbox;

internal enum ActivationMode { Resident, OnDemand }
internal sealed record ModuleInfo(string Id, string Name, string Category, string Subtitle, string Glyph, Color Accent, ActivationMode Mode);
internal sealed class HubConfig
{
    public bool SpeedBallEnabled { get; set; } = true;
    public bool KeepAwakeEnabled { get; set; }
    public int? SpeedBallX { get; set; }
    public int? SpeedBallY { get; set; }
    public Dictionary<string, string> Executables { get; set; } = [];
    public List<string?> Favorites { get; set; } = ["network", "memo", null, null, null, null];
}
internal sealed class Catalog
{
    public static readonly ModuleInfo[] Modules = [
        new("network", "流量哨兵", "系统与网络", "实时流量 · 进程归因 · 超限预警", "◈", Ui.Cyan, ActivationMode.Resident),
        new("kvm", "KVM 群控设置", "系统与网络", "主端 / 子端 · 小键盘 753 切换键鼠", "⌨", Ui.Blue, ActivationMode.Resident),
        new("keep-awake", "防电脑休眠", "系统与网络", "一键开关 · 屏幕常亮 · 阻止自动待机", "☀", Ui.Amber, ActivationMode.Resident),
        new("memo", "事项提醒", "效率与提醒", "每日事项 · 到点提醒 · 完成即停", "✓", Ui.Green, ActivationMode.Resident),
        new("music", "星环音乐", "音乐与音频", "多源搜索 · 歌单收藏 · 按需播放", "♫", Ui.Purple, ActivationMode.OnDemand),
        new("chat", "聊天通讯", "聊天通讯", "为你的自编码 QQ / 聊天工具预留", "◎", Ui.Blue, ActivationMode.OnDemand),
        new("player", "影音播放器", "影音播放", "为你的播放器预留", "▷", Ui.Pink, ActivationMode.OnDemand),
        new("archive", "压缩与解压", "文件工具", "7-Zip 压缩解压 · BR / TAR.BR", "▤", Ui.Amber, ActivationMode.OnDemand),
        new("home-control", "家电控制台", "家居与设备", "净化器 · 空调 · 客厅电视", "⌂", Ui.Green, ActivationMode.OnDemand),
        new("photos", "星环看图", "图片与设计", "图片管理 · 评分比较 · 轻量编辑", "▧", Ui.Blue, ActivationMode.OnDemand)
    ];
    readonly string file;
    public HubConfig Config { get; private set; } = new();
    readonly Dictionary<string, Process> running = [];
    public int LaunchCount { get; private set; }
    public string? Error { get; private set; }
    public Catalog(string folder)
    {
        Directory.CreateDirectory(folder); file = Path.Combine(folder, "tools.json");
        if (File.Exists(file)) try { Config = JsonSerializer.Deserialize<HubConfig>(File.ReadAllText(file)) ?? new(); }
        catch (Exception ex) { Error = "工具配置读取失败：" + ex.Message; File.Copy(file, file + ".corrupt-" + DateTime.Now.ToString("yyyyMMddHHmmss"), true); }
        Config.Executables ??= []; Config.Favorites ??= [];
        Config.Favorites = Config.Favorites.Take(6).Select(id => Modules.Any(m => m.Id == id) ? id : null).ToList();
        while (Config.Favorites.Count < 6) Config.Favorites.Add(null);
    }
    public static ModuleInfo Get(string id) => Modules.First(m => m.Id == id);
    public bool Connected(string id) => Config.Executables.TryGetValue(id, out var p) && File.Exists(p);
    public bool IsRunning(string id)
    {
        if (!running.TryGetValue(id, out var p)) return false;
        try { if (!p.HasExited) return true; } catch { }
        p.Dispose(); running.Remove(id); return false;
    }
    public void Connect(string id, string exe)
    {
        if (Get(id).Mode != ActivationMode.OnDemand || !Path.IsPathFullyQualified(exe) || !File.Exists(exe) || !Path.GetExtension(exe).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            throw new IOException("请选择此工具的本机 EXE 程序。");
        Config.Executables[id] = Path.GetFullPath(exe); Save();
    }
    public void Launch(string id)
    {
        if (Get(id).Mode != ActivationMode.OnDemand) throw new InvalidOperationException("后台模块由助手管理。");
        if (!Connected(id)) throw new IOException("还没有接入此工具，请先选择程序。");
        if (IsRunning(id)) { var p = running[id]; if (p.MainWindowHandle != IntPtr.Zero) { Native.ShowWindow(p.MainWindowHandle, 9); Native.SetForegroundWindow(p.MainWindowHandle); } return; }
        string exe = Config.Executables[id];
        var process = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe)! });
        LaunchCount++; if (process != null) running[id] = process;
    }
    public void Save()
    {
        var temp = file + ".tmp"; File.WriteAllText(temp, JsonSerializer.Serialize(Config, new JsonSerializerOptions { WriteIndented = true }));
        if (File.Exists(file)) File.Replace(temp, file, file + ".bak"); else File.Move(temp, file);
        Error = null;
    }
}
