using System.Globalization;
using System.Text;
using System.Text.Json;

namespace NetSentinel;

public sealed class Settings
{
    public double DownloadMiB { get; set; } = 10;
    public double UploadMiB { get; set; } = 2;
    public int SustainSeconds { get; set; } = 3;
    public int CooldownSeconds { get; set; } = 60;
    public int RetentionDays { get; set; } = 30;
    public bool Notifications { get; set; } = true;
    public string AdapterId { get; set; } = "";
}
public sealed class AppUsage
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public long Download { get; set; }
    public long Upload { get; set; }
    public DateTime LastSeen { get; set; }
    public AppUsage Copy() => (AppUsage)MemberwiseClone();
}
public sealed record LiveUsage(int Pid, string Name, string Path, double DownRate, double UpRate, long Down, long Up, string Remote, long Generation = 0);
public sealed record AlertRecord(DateTime Time, string Direction, string State, double Rate, double Threshold, string Culprits);
public sealed class SavedState
{
    public DateTime Since { get; set; } = DateTime.Now;
    public long AdapterDownload { get; set; }
    public long AdapterUpload { get; set; }
    public Dictionary<string, AppUsage> Apps { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}
public static class Units
{
    public static string Bytes(double bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        int i = 0;
        while (bytes >= 1024 && i < units.Length - 1) { bytes /= 1024; i++; }
        return bytes.ToString(i == 0 ? "0" : "0.00", CultureInfo.InvariantCulture) + " " + units[i];
    }
    public static string Rate(double bytes) => Bytes(bytes) + "/s";
    public static string Csv(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
}
public sealed class Storage
{
    public string Root { get; }
    public string? Error { get; private set; }
    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    public Storage(string? root = null)
    {
        Root = root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NetSentinel");
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(Path.Combine(Root, "logs"));
    }
    public T Load<T>(string file) where T : new()
    {
        try { return File.Exists(Path.Combine(Root, file)) ? JsonSerializer.Deserialize<T>(File.ReadAllText(Path.Combine(Root, file))) ?? new() : new(); }
        catch (Exception e) { Error = $"读取 {file} 失败：{e.Message}"; return new(); }
    }
    public bool Save<T>(string file, T value)
    {
        try
        {
            var path = Path.Combine(Root, file);
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(value, JsonOptions), Encoding.UTF8);
            File.Move(path + ".tmp", path, true);
            Error = null; return true;
        }
        catch (Exception e) { Error = "保存失败：" + e.Message; return false; }
    }
    public void Append(string kind, object value)
    {
        try { File.AppendAllText(Path.Combine(Root, "logs", $"{kind}-{DateTime.Now:yyyy-MM-dd}.jsonl"), JsonSerializer.Serialize(value) + Environment.NewLine, Encoding.UTF8); }
        catch (Exception e) { Error = "日志写入失败：" + e.Message; }
    }
    public List<AlertRecord> ReadAlerts()
    {
        var items = new Queue<AlertRecord>();
        foreach (var file in Directory.GetFiles(Path.Combine(Root, "logs"), "alerts-*.jsonl").Order())
        {
            try
            {
                foreach (var line in File.ReadLines(file))
                {
                    try { var alert = JsonSerializer.Deserialize<AlertRecord>(line); if (alert != null) items.Enqueue(alert); }
                    catch (JsonException) { }
                    while (items.Count > 1000) items.Dequeue();
                }
            }
            catch (IOException e) { Error = e.Message; }
        }
        return items.Reverse().ToList();
    }
    public void Prune(int days)
    {
        foreach (var file in Directory.GetFiles(Path.Combine(Root, "logs"), "*.jsonl"))
            try { if (File.GetLastWriteTime(file) < DateTime.Now.AddDays(-days)) File.Delete(file); }
            catch (IOException e) { Error = e.Message; }
    }
}
public sealed class ThresholdTracker
{
    double elapsed;
    bool triggered;
    DateTime lastAlert = DateTime.MinValue;
    public string? Step(double rate, double threshold, double seconds, int sustain, int cooldown, DateTime now)
    {
        if (rate >= threshold)
        {
            elapsed += seconds;
            if (elapsed >= sustain && (!triggered || (now - lastAlert).TotalSeconds >= cooldown))
            { triggered = true; lastAlert = now; return "超限"; }
        }
        else
        {
            elapsed = 0;
            if (triggered) { triggered = false; return "恢复"; }
        }
        return null;
    }
    public void Reset() { elapsed = 0; triggered = false; lastAlert = DateTime.MinValue; }
}
