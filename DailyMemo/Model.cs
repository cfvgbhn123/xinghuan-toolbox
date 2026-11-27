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
        new() { Title = "手机 ADB 任务半自动", Note = "每日处理手机 ADB 半自动任务" },
        new() { Title = "乌托邦机器人 · 京东豆状态", Note = "查看乌托邦机器人的京东豆状态" },
        new() { Title = "苹果备用手机签到", Note = "完成备用 iPhone 的每日签到" },
        new() { Title = "查看同花顺", Note = "每日 09:30 查看同花顺", Timed = true, MinuteOfDay = 570 },
        new() { Title = "工商银行 App 签到", Note = "每日 09:30 完成工行签到", Timed = true, MinuteOfDay = 570 },
        new() { Title = "大众点评 · 霸王餐刷新", Note = "每日 10:00 查看霸王餐刷新", Timed = true, MinuteOfDay = 600 },
        new() { Title = "抖音 · 道具卡刷新兑换", Note = "每日 10:00 查看道具卡刷新并兑换", Timed = true, MinuteOfDay = 600 },
        .. ExtraPresets()
    ];
    public static List<MemoTask> ExtraPresets() =>
    [
        new() { Title = "双机抖音金豆", Note = "每日完成两台手机的抖音金豆任务，双机完成后批阅" },
        new() { Title = "双机拼多多签到", Note = "每日完成两台手机的拼多多签到，双机完成后批阅" },
        new() { Title = "双机快手极速版", Note = "每日完成两台手机的快手极速版任务，双机完成后批阅" },
        new() { Title = "检查 Codex 刷新和 Token 余量", Note = "每日检查 Codex 刷新情况和 Token 剩余额度" },
        new() { Title = "大众点评 · 一篇 100 字评论", Note = "每日完成一篇 100 字的大众点评评论" },
        new() { Title = "抖音 · 一篇 45 字 3 图评论", Note = "每日完成一篇 45 字、配 3 张图片的抖音评论" }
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
