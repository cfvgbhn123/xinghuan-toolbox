using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace DailyMemo;

public sealed class MemoTask
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "";
    public string Note { get; set; } = "";
    public bool Timed { get; set; }
    public int MinuteOfDay { get; set; } = 570;
    public bool Enabled { get; set; } = true;
    public List<string> CompletedDates { get; set; } = [];
    public DateTime? LastReminder { get; set; }
    public DateTime? SnoozedUntil { get; set; }
    public bool Done(DateTime now) => CompletedDates.Contains(now.ToString("yyyy-MM-dd"));
    public void Complete(DateTime now, bool done)
    {
        string date = now.ToString("yyyy-MM-dd");
        CompletedDates.RemoveAll(s => s == date);
        if (done) CompletedDates.Add(date);
        CompletedDates = CompletedDates.OrderDescending().Take(366).ToList();
        SnoozedUntil = null;
        if (!done) LastReminder = null;
    }
    public bool Due(DateTime now, int repeatMinutes)
    {
        if (!Enabled || !Timed || Done(now) || now.TimeOfDay.TotalMinutes < MinuteOfDay) return false;
        if (SnoozedUntil is { } snooze && snooze.Date == now.Date) return now >= snooze;
        return LastReminder is not { } last || last.Date != now.Date || (now - last).TotalMinutes >= repeatMinutes;
    }
    public string TimeText => $"{MinuteOfDay / 60:00}:{MinuteOfDay % 60:00}";
}
public sealed class MemoData
{
    public bool Initialized { get; set; }
    public int PresetRevision { get; set; }
    public int RepeatMinutes { get; set; } = 15;
    public bool Sound { get; set; } = true;
    public bool Popup { get; set; } = true;
    public List<MemoTask> Tasks { get; set; } = [];
    public static List<MemoTask> Presets() =>
    [
        new() { Title = "整理今日待办", Note = "梳理今天需要处理的事项" },
        new() { Title = "检查日历安排", Note = "确认近期会议、约定和截止日期" },
        new() { Title = "整理工作文件", Note = "按项目整理常用文档和下载目录" },
        new() { Title = "制定上午计划", Note = "09:30 确定上午优先处理的工作", Timed = true, MinuteOfDay = 570 },
        new() { Title = "起身活动", Note = "09:30 起身伸展，放松肩颈", Timed = true, MinuteOfDay = 570 },
        new() { Title = "喝水休息", Note = "10:00 喝水并短暂休息", Timed = true, MinuteOfDay = 600 },
        new() { Title = "检查任务进度", Note = "10:00 回顾当前任务的完成情况", Timed = true, MinuteOfDay = 600 },
        .. ExtraPresets()
    ];
    public static List<MemoTask> ExtraPresets() =>
    [
        new() { Title = "备份重要资料", Note = "将重要文档保存到自己的备份目录" },
        new() { Title = "阅读学习", Note = "安排一段专注学习或阅读的时间" },
        new() { Title = "清理桌面", Note = "整理桌面文件和不用的快捷方式" },
        new() { Title = "复盘当天进展", Note = "记录已完成的工作和需要继续跟进的事项" },
        new() { Title = "准备明日计划", Note = "列出明天优先处理的三件事" },
        new() { Title = "检查家用物品", Note = "查看常用生活用品是否需要补充" }
    ];
    public void UpgradePresets()
    {
        void AddMissing(IEnumerable<MemoTask> items)
        {
            foreach (var item in items)
                if (!Tasks.Any(t => t.Title == item.Title)) Tasks.Add(item);
        }
        if (PresetRevision < 1) AddMissing(ExtraPresets().Take(3));
        if (PresetRevision < 2) AddMissing(ExtraPresets().Skip(3).Take(1));
        if (PresetRevision < 3) AddMissing(ExtraPresets().Skip(4));
        PresetRevision = Math.Max(PresetRevision, 3);
    }
}
public sealed class MemoStore
{
    public string Folder { get; }
    public string? Error { get; private set; }
    public MemoStore(string? folder = null)
    { Folder = folder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DailyMemo"); Directory.CreateDirectory(Folder); }
    public MemoData Load()
    {
        string file = Path.Combine(Folder, "memo.json");
        MemoData? data = null;
        if (File.Exists(file))
        {
            try { data = JsonSerializer.Deserialize<MemoData>(File.ReadAllText(file)); if (data == null || data.Tasks == null) throw new JsonException("数据结构无效"); }
            catch (Exception e)
            {
                Error = "主数据读取失败：" + e.Message;
                try { data = JsonSerializer.Deserialize<MemoData>(File.ReadAllText(file + ".bak")); }
                catch { }
                // Preserve corrupt files before allowing the next atomic save.
                try { File.Copy(file, file + ".corrupt-" + DateTime.Now.ToString("yyyyMMddHHmmss"), true); } catch { }
            }
        }
        data ??= new MemoData();
        if (!data.Initialized) { data.Tasks = MemoData.Presets(); data.Initialized = true; data.PresetRevision = 3; }
        data.UpgradePresets();
        data.RepeatMinutes = Math.Clamp(data.RepeatMinutes, 1, 1440);
        return data;
    }
    public bool Save(MemoData data)
    {
        try
        {
            string file = Path.Combine(Folder, "memo.json"), temp = file + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);
            if (File.Exists(file)) File.Replace(temp, file, file + ".bak"); else File.Move(temp, file);
            Error = null; return true;
        }
        catch (Exception e) { Error = "保存失败：" + e.Message; return false; }
    }
}
internal static class LoginStartup
{
    const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Name = "DailyMemo";
    public static bool Enabled
    {
        get { using var key = Registry.CurrentUser.OpenSubKey(KeyPath); return key?.GetValue(Name) is string s && s.Contains("DailyMemo", StringComparison.OrdinalIgnoreCase); }
    }
    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(KeyPath);
        if (!enabled) { key.DeleteValue(Name, false); return; }
        var exe = Environment.ProcessPath!;
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) throw new IOException("请从正式发布的 DailyMemo.exe 设置开机启动。");
        key.SetValue(Name, "\"" + exe + "\" --background");
    }
}
