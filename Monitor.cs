using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

namespace NetSentinel;

public sealed partial class TrafficCollector : IDisposable
{
    sealed class Bucket(int pid, long generation, string hint)
    {
        public int Pid = pid;
        public long Generation = generation;
        public string Hint = hint;
        public string Name = "";
        public string Path = "";
        public long Down, Up, TickDown, TickUp;
        public DateTime Seen = DateTime.Now;
        public string Remote = "";
        public DateTime Created = DateTime.Now;
    }
    readonly object gate = new();
    readonly Dictionary<int, Bucket> current = new();
    readonly List<Bucket> buckets = [];
    TraceEventSession? session;
    Task? worker;
    volatile bool disposed;
    long generation;
    int started;
    public string Status { get; private set; } = "进程归因尚未启动";
    public bool Running { get; private set; }
    public int LostEvents => session?.EventsLost ?? 0;
    public string SessionName { get; } = "NetSentinel-" + System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;

    public void Start()
    {
        if (Interlocked.Exchange(ref started, 1) != 0) return;
        if (!Program.IsAdmin) { Status = "未获得管理员权限 · 仅监测网卡总量"; return; }
        Status = "ETW 初始化中…";
        worker = Task.Run(() =>
        {
            string stage = "创建会话";
            void Diagnostic(string outcome, Exception? error = null)
            {
                try { new Storage().Append("diagnostics", new { Time = DateTime.Now, Version = Program.AppVersion, Executable = Environment.ProcessPath, Admin = Program.IsAdmin, Stage = stage, Outcome = outcome, Error = error?.ToString() }); }
                catch { /* Diagnostics must never replace the original capture error. */ }
            }
            try
            {
                Diagnostic("开始初始化");
                // A stable per-user session name lets TraceEvent reclaim its own orphan after a crash.
                using var local = new TraceEventSession(SessionName) { StopOnDispose = true, BufferSizeMB = 16 };
                lock (gate)
                {
                    if (disposed) return;
                    // Source implicitly starts a generic session. The kernel provider MUST
                    // be enabled before the first Source access (TraceEvent 3.2.8).
                    stage = "启用内核提供程序";
                    local.EnableKernelProvider(KernelTraceEventParser.Keywords.NetworkTCPIP | KernelTraceEventParser.Keywords.Process);
                    session = local;
                }
                stage = "订阅网络事件";
                var kernel = local.Source.Kernel;
                kernel.ProcessStart += e => NewProcess(e.ProcessID, e.ImageFileName);
                kernel.TcpIpSend += e => Record(e.ProcessID, e.size, true, e.daddr, e.saddr, e.sport, e.dport, "TCP");
                kernel.TcpIpRecv += e => Record(e.ProcessID, e.size, false, e.saddr, e.daddr, e.dport, e.sport, "TCP");
                kernel.TcpIpSendIPV6 += e => Record(e.ProcessID, e.size, true, e.daddr, e.saddr, e.sport, e.dport, "TCP");
                kernel.TcpIpRecvIPV6 += e => Record(e.ProcessID, e.size, false, e.saddr, e.daddr, e.dport, e.sport, "TCP");
                kernel.UdpIpSend += e => Record(e.ProcessID, e.size, true, e.daddr, e.saddr, e.sport, e.dport, "UDP");
                kernel.UdpIpRecv += e => Record(e.ProcessID, e.size, false, e.saddr, e.daddr, e.dport, e.sport, "UDP");
                kernel.UdpIpSendIPV6 += e => Record(e.ProcessID, e.size, true, e.daddr, e.saddr, e.sport, e.dport, "UDP");
                kernel.UdpIpRecvIPV6 += e => Record(e.ProcessID, e.size, false, e.saddr, e.daddr, e.dport, e.sport, "UDP");
                Running = true;
                stage = "读取网络事件";
                Status = "ETW 实时采集中 · TCP / UDP · IPv4 / IPv6";
                Diagnostic("采集已启动");
                local.Source.Process();
                if (!disposed) Status = "ETW 采集已停止，请重启软件恢复归因";
            }
            catch (Exception ex) { Status = $"进程采集失败（{stage}）：" + ex.Message; Diagnostic("采集失败", ex); }
            finally { Running = false; lock (gate) session = null; }
        });
    }
    internal void NewProcess(int pid, string hint)
    {
        lock (gate)
        {
            // Each process start gets a new bucket: a reused PID never inherits old totals.
            var b = new Bucket(pid, ++generation, hint);
            current[pid] = b; buckets.Add(b);
        }
    }
    internal void Record(int pid, int size, bool upload, IPAddress remote, IPAddress? local = null, int localPort = 0, int remotePort = 0, string protocol = "TCP")
    {
        if (size <= 0) return;
        lock (gate)
        {
            if (!current.TryGetValue(pid, out var b))
            { b = new Bucket(pid, ++generation, ""); current[pid] = b; buckets.Add(b); }
            b.Seen = DateTime.Now;
            RecordFlow(b, size, upload, remote, local, localPort, remotePort, protocol);
            if (IPAddress.IsLoopback(remote)) return;
            if (upload) { b.Up += size; b.TickUp += size; } else { b.Down += size; b.TickDown += size; }
            b.Seen = DateTime.Now;
            b.Remote = remote.ToString();
        }
    }
    public List<LiveUsage> Sample(double seconds, SavedState saved)
    {
        var result = new List<LiveUsage>();
        List<Bucket> unresolved;
        lock (gate) unresolved = buckets.Where(b => b.Name.Length == 0).ToList();
        foreach (var b in unresolved)
        {
            string name = b.Hint.Length > 0 ? b.Hint : "未知进程";
            string path = "";
            try
            {
                bool stillCurrent;
                lock (gate) stillCurrent = current.TryGetValue(b.Pid, out var latest) && ReferenceEquals(latest, b);
                if (stillCurrent)
                {
                    using var p = Process.GetProcessById(b.Pid);
                    if (p.StartTime <= b.Created)
                    { if (b.Hint.Length == 0) name = p.ProcessName + ".exe"; path = p.MainModule?.FileName ?? ""; }
                }
            }
            catch { }
            lock (gate) { b.Name = name; b.Path = path; }
        }
        lock (gate)
        {
            foreach (var b in buckets)
            {
                if (b.Down + b.Up == 0) continue;
                var name = b.Name.Length == 0 ? "未知进程" : b.Name;
                if (b.TickDown + b.TickUp > 0)
                {
                    string key = b.Path.Length > 0 ? b.Path : name == "未知进程" ? $"unknown:{b.Pid}:{b.Generation}" : name;
                    if (!saved.Apps.TryGetValue(key, out var app)) saved.Apps[key] = app = new AppUsage { Name = name, Path = b.Path };
                    app.Download += b.TickDown; app.Upload += b.TickUp; app.LastSeen = b.Seen;
                }
                result.Add(new(b.Pid, name, b.Path, b.TickDown / seconds, b.TickUp / seconds, b.Down, b.Up, b.Remote, b.Generation));
                b.TickDown = b.TickUp = 0;
            }
            foreach (var b in buckets.Where(b => (DateTime.Now - b.Seen).TotalMinutes > 5).ToList())
            {
                buckets.Remove(b);
                if (current.TryGetValue(b.Pid, out var latest) && ReferenceEquals(latest, b)) current.Remove(b.Pid);
            }
        }
        return result;
    }
    public void Dispose()
    {
        TraceEventSession? active;
        lock (gate) { disposed = true; active = session; }
        // Never hold the event callback lock while asking ETW to drain/stop.
        active?.Stop(true);
        worker?.Wait(TimeSpan.FromSeconds(3));
    }
}

public sealed class AdapterSampler
{
    readonly Dictionary<string, (long down, long up)> previous = new();
    public string Status { get; private set; } = "等待采样";
    public static List<NetworkInterface> Interfaces() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)).ToList();
    public (long down, long up, bool valid) Sample(string adapter)
    {
        long down = 0, up = 0;
        int connected = 0;
        var seen = new HashSet<string>();
        var interfaces = Interfaces();
        var selected = adapter.Length > 0 ? adapter : DefaultInterface(interfaces)?.Id;
        string label = "";
        foreach (var nic in interfaces)
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.Id != selected) continue;
            try
            {
                var s = nic.GetIPStatistics();
                seen.Add(nic.Id); connected++;
                label = nic.Name;
                if (previous.TryGetValue(nic.Id, out var old))
                { down += Math.Max(0, s.BytesReceived - old.down); up += Math.Max(0, s.BytesSent - old.up); }
                previous[nic.Id] = (s.BytesReceived, s.BytesSent);
            }
            catch (NetworkInformationException) { }
        }
        foreach (var id in previous.Keys.Where(id => !seen.Contains(id)).ToList()) previous.Remove(id);
        Status = connected == 0 ? "未找到已连接的网卡" : $"{label} · 每秒采样";
        return (down, up, connected > 0);
    }
    static NetworkInterface? DefaultInterface(List<NetworkInterface> interfaces)
    {
        // This is a local routing-table lookup; it sends no network request.
        if (GetBestInterface(BitConverter.ToUInt32(new byte[] { 8, 8, 8, 8 }), out var index) == 0)
        {
            foreach (var nic in interfaces)
                try { if (nic.OperationalStatus == OperationalStatus.Up && nic.GetIPProperties().GetIPv4Properties()?.Index == index) return nic; }
                catch (NetworkInformationException) { }
        }
        return interfaces.FirstOrDefault(n => n.OperationalStatus == OperationalStatus.Up && n.GetIPProperties().GatewayAddresses.Any());
    }
    [System.Runtime.InteropServices.DllImport("iphlpapi.dll")] static extern uint GetBestInterface(uint address, out uint index);
    public void Reset() => previous.Clear();
}
