using System.Net;
using System.Text;

namespace NetSentinel;

public sealed record FlowUsage(long Generation, int Pid, string Name, string Path, string Protocol,
    string Local, int LocalPort, string Remote, int RemotePort, bool Loopback,
    long Download, long Upload, DateTime FirstSeen, DateTime LastSeen)
{
    public string Key => $"{Generation}|{Protocol}|{Local}|{LocalPort}|{Remote}|{RemotePort}";
    public string LocalEndpoint => $"[{Local}]:{LocalPort}";
    public string RemoteEndpoint => $"[{Remote}]:{RemotePort}";
}

public sealed partial class TrafficCollector
{
    sealed class Flow(Bucket owner, string protocol, string local, int localPort, string remote, int remotePort, bool loopback)
    {
        public Bucket Owner = owner;
        public string Protocol = protocol, Local = local, Remote = remote;
        public int LocalPort = localPort, RemotePort = remotePort;
        public bool Loopback = loopback;
        public long Download, Upload;
        public DateTime First = DateTime.Now, Last = DateTime.Now;
    }
    const int FlowLimit = 20000;
    readonly Dictionary<string, Flow> flows = new();
    public long EvictedFlows { get { lock (gate) return evictedFlows; } }
    long evictedFlows;

    void RecordFlow(Bucket owner, int size, bool upload, IPAddress remote, IPAddress? local, int localPort, int remotePort, string protocol)
    {
        if (local == null) return;
        string key = $"{owner.Generation}|{protocol}|{local}|{localPort}|{remote}|{remotePort}";
        if (!flows.TryGetValue(key, out var flow))
        {
            if (flows.Count >= FlowLimit)
            {
                // Amortize eviction instead of sorting on each packet at capacity.
                foreach (var old in flows.OrderBy(p => p.Value.Last).Take(1000).Select(p => p.Key).ToArray())
                { flows.Remove(old); evictedFlows++; }
            }
            flow = new(owner, protocol, local.ToString(), localPort, remote.ToString(), remotePort, IPAddress.IsLoopback(remote));
            flows.Add(key, flow);
        }
        if (upload) flow.Upload += size; else flow.Download += size;
        flow.Last = DateTime.Now;
    }
    public List<FlowUsage> FlowSnapshot()
    {
        lock (gate)
        {
            return flows.Values.Select(f => new FlowUsage(f.Owner.Generation, f.Owner.Pid,
                f.Owner.Name.Length > 0 ? f.Owner.Name : f.Owner.Hint.Length > 0 ? f.Owner.Hint : "未知进程",
                f.Owner.Path, f.Protocol, f.Local, f.LocalPort, f.Remote, f.RemotePort, f.Loopback,
                f.Download, f.Upload, f.First, f.Last)).ToList();
        }
    }
    internal static IEnumerable<FlowUsage> FindLocalPeers(FlowUsage flow, IEnumerable<FlowUsage> all)
    {
        // UDP has no connection lifetime; don't present tuple coincidence as process attribution.
        if (!flow.Loopback || flow.Protocol != "TCP") return [];
        return all.Where(p => p.Generation != flow.Generation && p.Loopback && p.Protocol == flow.Protocol
            && p.Local == flow.Remote && p.LocalPort == flow.RemotePort && p.Remote == flow.Local && p.RemotePort == flow.LocalPort
            && p.FirstSeen <= flow.LastSeen.AddSeconds(1) && flow.FirstSeen <= p.LastSeen.AddSeconds(1));
    }
}

internal sealed class FlowAnalysis : Form
{
    readonly TrafficCollector collector;
    readonly LiveUsage process;
    readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    readonly DataGridView grid = Theme.Grid();
    readonly Label summary = new(), health = new();
    readonly CheckBox localOnly = new() { Text = "仅看本机回环连接", AutoSize = true, ForeColor = Theme.Text };
    Dictionary<string, FlowUsage> previous = new();
    DateTime previousTime;
    List<FlowUsage> displayed = [];

    public FlowAnalysis(TrafficCollector collector, LiveUsage process)
    {
        this.collector = collector; this.process = process;
        Text = $"流量去向 / 本机来源分析 · {process.Name} [{process.Pid}]";
        BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.Font();
        ClientSize = new(1240, 680); MinimumSize = new(1000, 600); StartPosition = FormStartPosition.CenterParent;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 5, ColumnCount = 1, Padding = new(16) };
        layout.RowStyles.Add(new(SizeType.Absolute, 72)); layout.RowStyles.Add(new(SizeType.Absolute, 65));
        layout.RowStyles.Add(new(SizeType.Absolute, 42)); layout.RowStyles.Add(new(SizeType.Percent, 100)); layout.RowStyles.Add(new(SizeType.Absolute, 60));
        var explanation = new Label { Dock = DockStyle.Fill, ForeColor = Theme.Muted,
            Text = $"路径：{process.Path}\n按进程实例、协议、本地和对端地址端口聚合；↑/↓ 始终以所选进程为视角。回环转发单列，不计入主界面累计。\n外部对端可能是代理节点；加密或 TUN 复用无法仅凭 ETW 还原最终网站或逐应用分摊，均保留未归因。" };
        layout.Controls.Add(explanation, 0, 0);
        summary.Dock = DockStyle.Fill; summary.ForeColor = Theme.Down; layout.Controls.Add(summary, 0, 1);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill };
        actions.Controls.Add(Theme.Button("导出连接 CSV", (_, _) => Export()));
        localOnly.Margin = new(16, 8, 0, 0); actions.Controls.Add(localOnly); localOnly.CheckedChanged += (_, _) => RefreshFlows();
        layout.Controls.Add(actions, 0, 2);
        foreach (var (title, width) in new (string, float)[] { ("类型 / 归因", 125), ("协议", 45), ("本地地址:端口", 135), ("对端地址:端口", 135),
            ("本机对端应用（候选）", 170), ("↑ 速率", 75), ("↓ 速率", 75), ("↑ 保留累计", 85), ("↓ 保留累计", 85), ("最近活动", 75) }) Theme.Column(grid, title, width);
        grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0 && grid.Rows[e.RowIndex].Tag is string info) MessageBox.Show(this, info, "连接证据"); };
        layout.Controls.Add(grid, 0, 3); health.Dock = DockStyle.Fill; health.ForeColor = Theme.Warn; layout.Controls.Add(health, 0, 4); Controls.Add(layout);
        timer.Tick += (_, _) => RefreshFlows(); Load += (_, _) => { RefreshFlows(); timer.Start(); };
    }
    void RefreshFlows()
    {
        var all = collector.FlowSnapshot();
        var own = all.Where(f => f.Generation == process.Generation).ToList();
        var byEndpoint = all.Where(f => f.Loopback).ToLookup(f => (f.Protocol, f.Local, f.LocalPort, f.Remote, f.RemotePort));
        displayed = own.Where(f => !localOnly.Checked || f.Loopback).OrderByDescending(f => f.Upload).ToList();
        var now = DateTime.Now; double seconds = Math.Max(.1, (now - previousTime).TotalSeconds);
        int scroll = grid.FirstDisplayedScrollingRowIndex;
        grid.Rows.Clear();
        foreach (var f in displayed)
        {
            var peers = TrafficCollector.FindLocalPeers(f, byEndpoint[(f.Protocol, f.Remote, f.RemotePort, f.Local, f.LocalPort)]).ToList();
            string peer = peers.Count == 1 ? $"候选 {peers[0].Name} [{peers[0].Pid}]" : peers.Count > 1 ? "多个候选，未确认" : "未匹配 / 未归因";
            previous.TryGetValue(f.Key, out var old);
            string up = old == null ? "等待采样" : Units.Rate(Math.Max(0, f.Upload - old.Upload) / seconds);
            string down = old == null ? "等待采样" : Units.Rate(Math.Max(0, f.Download - old.Download) / seconds);
            int row = grid.Rows.Add(f.Loopback ? "本机回环转发" : "非回环 / 未归因", f.Protocol, f.LocalEndpoint, f.RemoteEndpoint,
                f.Loopback ? peer : "隧道内来源未知", up, down, Units.Bytes(f.Upload), Units.Bytes(f.Download), f.LastSeen.ToString("HH:mm:ss"));
            grid.Rows[row].Tag = $"{process.Name} [{process.Pid}]\n{f.Protocol} {f.LocalEndpoint} ↔ {f.RemoteEndpoint}\n首次记录：{f.FirstSeen:O}\n最近记录：{f.LastSeen:O}\n本机对端：{peer}\n" +
                string.Join("\n", peers.Select(p => $"候选实例 {p.Generation}：{p.Path}")) + "\n端点匹配仅说明本机两端通信，不证明它与某条外部隧道流量一一对应。累计为有界内存中保留的事件，不是连接生命周期或计费流量。";
        }
        if (scroll >= 0 && scroll < grid.Rows.Count) grid.FirstDisplayedScrollingRowIndex = scroll;
        var external = own.Where(f => !f.Loopback).ToList(); var loop = own.Where(f => f.Loopback).ToList();
        summary.Text = $"非回环：↑ {Units.Bytes(external.Sum(f => f.Upload))}    ↓ {Units.Bytes(external.Sum(f => f.Download))}    |    本机回环：↑ {Units.Bytes(loop.Sum(f => f.Upload))}    ↓ {Units.Bytes(loop.Sum(f => f.Download))}\n" +
            $"记录 {own.Count} 组端点；两类流量不可相加当作公网用量。真实网卡总量请看主窗口所选物理网卡。";
        health.Text = $"{collector.Status} · ETW 丢失 {collector.LostEvents} · 容量淘汰 {collector.EvictedFlows} 组\n" +
            "从本次启动采集，旧版历史无法拆解；最多保留 20,000 组端点，容量满后淘汰最早活动记录。双击查看证据。";
        previous = own.ToDictionary(f => f.Key); previousTime = now;
    }
    void Export()
    {
        using var dialog = new SaveFileDialog { Filter = "CSV 表格|*.csv", FileName = $"连接分析-{process.Pid}-{DateTime.Now:yyyyMMdd-HHmmss}.csv" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var lines = new List<string> { "进程,PID,实例,路径,协议,本地IP,本地端口,对端IP,对端端口,回环,上传_Bytes,下载_Bytes,首次记录,最近记录,归因限制" };
            lines.AddRange(displayed.Select(f => string.Join(",", new[] { f.Name, f.Pid.ToString(), f.Generation.ToString(), f.Path, f.Protocol, f.Local, f.LocalPort.ToString(), f.Remote, f.RemotePort.ToString(), f.Loopback.ToString(), f.Upload.ToString(), f.Download.ToString(), f.FirstSeen.ToString("O"), f.LastSeen.ToString("O"), "端点聚合；加密隧道内来源未归因；非网卡计费流量" }.Select(Units.Csv))));
            File.WriteAllLines(dialog.FileName, lines, new UTF8Encoding(true));
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "导出失败"); }
    }
    protected override void Dispose(bool disposing) { if (disposing) timer.Dispose(); base.Dispose(disposing); }
}
