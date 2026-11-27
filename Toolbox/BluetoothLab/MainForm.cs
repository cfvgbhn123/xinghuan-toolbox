using System.Text;
namespace OrbitBleLab;
internal sealed class MainForm : Form
{
    readonly BleServer server;
    readonly Label state = new() { AutoSize = false, Height = 56, Dock = DockStyle.Fill };
    readonly TextBox logs = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = new Font("Microsoft YaHei UI", 9), BackColor = Color.FromArgb(17, 24, 35), ForeColor = Color.Gainsboro };
    readonly Button start = new() { Text = "开始 GATT 广播", AutoSize = true };
    readonly Button stop = new() { Text = "停止广播", AutoSize = true };
    readonly Button pair = new() { Text = "开放 60 秒配对窗口", AutoSize = true };
    readonly System.Windows.Forms.Timer timer = new() { Interval = 500 };
    bool busy, closing;
    int previousSeconds;
    readonly string logfile = Path.Combine(Program.DataFolder, "ble-lab.log");
    public MainForm(bool autoStart, bool pairAfterStart = false)
    {
        Text = "星环 BLE 协议实验 · 未证实米家绑定"; ClientSize = new(1000, 760); MinimumSize = new(760, 600); StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(12, 18, 28); ForeColor = Color.Gainsboro; Font = new Font("Microsoft YaHei UI", 10); Padding = new(20);
        server = new(new PairStore(Program.DataFolder)); server.Log += AddLog; server.SafeAction += SafeAction;
        bool oneWindowArmed = autoStart && pairAfterStart;
        server.AdvertisingStarted += () =>
        {
            if (!oneWindowArmed || closing || IsDisposed) return;
            try { BeginInvoke(() => { if (!oneWindowArmed || closing) return; oneWindowArmed = false; server.OpenWindow(); UpdateState(); }); } catch (InvalidOperationException) { }
        };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7 };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        foreach (int height in new[] { 45, 92, 68, 48, 56, 35 }) layout.RowStyles.Add(new(SizeType.Absolute, height)); layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.Controls.Add(new Label { Text = "BLE 协议实验，未证实米家绑定", Font = new Font(Font.FontFamily, 19, FontStyle.Bold), ForeColor = Color.FromArgb(241, 191, 110), Dock = DockStyle.Fill }, 0, 0);
        layout.Controls.Add(new Label { Text = "此程序只发布旧床头灯格式的实验 GATT 服务。名称由 Windows 管理，不能通过该 API 设置成 XMCTD_PC；当前 iOS 米家是否接受，需要在手机上实际扫描验证。不会借用已有家电的密钥、设备号或原厂序列。", Dock = DockStyle.Fill }, 0, 1);
        layout.Controls.Add(new Label { Text = "本地测试序列：ORBIT-LAB-01。实验“开灯”只显示星环工具箱；“关灯”只显示本窗口。程序不锁屏、不关机、不操作空调、净化器或电视。", ForeColor = Color.FromArgb(139, 155, 178), Dock = DockStyle.Fill }, 0, 2);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = true }; buttons.Controls.AddRange([start, stop, pair]);
        var forget = new Button { Text = "清除本机实验配对", AutoSize = true }; buttons.Controls.Add(forget); layout.Controls.Add(buttons, 0, 3);
        layout.Controls.Add(state, 0, 4); layout.Controls.Add(new Label { Text = "广播、连接、配对和命令记录（不记录客户端 UUID、原始载荷或密钥）", Dock = DockStyle.Fill }, 0, 5); layout.Controls.Add(logs, 0, 6); Controls.Add(layout);
        start.Click += async (_, _) => await Start(); stop.Click += (_, _) => { server.Stop(); UpdateState(); }; pair.Click += (_, _) => { server.OpenWindow(); UpdateState(); };
        forget.Click += (_, _) => { if (MessageBox.Show(this, "只清除这台电脑保存的一个实验客户端登记？", "清除实验配对", MessageBoxButtons.YesNo) != DialogResult.Yes) return; try { server.Forget(); } catch { AddLog("清除本机配对失败，请检查文件权限。"); } UpdateState(); };
        timer.Tick += (_, _) => { int current = server.WindowSeconds; if (previousSeconds > 0 && current == 0) AddLog("60 秒配对窗口已关闭；未登记客户端不再接受。"); previousSeconds = current; UpdateState(); }; timer.Start();
        Shown += async (_, _) => { AddLog("实验窗口已打开；默认不广播、不开放新配对。测试序列 ORBIT-LAB-01。"); UpdateState(); if (autoStart) await Start(); };
        FormClosing += (_, _) => { closing = true; timer.Stop(); server.Dispose(); timer.Dispose(); };
    }
    async Task Start()
    {
        if (busy) return; busy = true; UpdateState();
        try { await server.StartAsync(); }
        catch (Exception ex) { AddLog($"广播启动失败（0x{ex.HResult:X8}）；请核对蓝牙状态、peripheral 支持与 Windows 权限。"); }
        finally { busy = false; UpdateState(); }
    }
    void UpdateState()
    {
        if (closing) return;
        int seconds = server.WindowSeconds;
        state.Text = (server.Requested ? "系统已报告广播 Started" : server.DesiredAdvertising ? "已请求广播，等待系统 Started（见日志）" : "广播关闭") + " · " + (server.HasPairedClient ? "已加密登记一个实验客户端" : "尚无登记客户端") + "\r\n" + (seconds > 0 ? $"新配对窗口：剩余 {seconds} 秒" : "新配对窗口关闭") + " · 米家绑定状态：未证实";
        start.Enabled = !busy && !server.Requested; stop.Enabled = server.DesiredAdvertising; pair.Enabled = server.Requested && !server.HasPairedClient;
    }
    void AddLog(string text)
    {
        if (closing || IsDisposed) return;
        if (InvokeRequired) { try { BeginInvoke(() => AddLog(text)); } catch (InvalidOperationException) { } return; }
        string line = DateTime.Now.ToString("HH:mm:ss") + "  " + text;
        if (logs.TextLength > 140000) logs.Clear(); logs.AppendText(line + Environment.NewLine);
        try
        {
            if (File.Exists(logfile) && new FileInfo(logfile).Length > 2 * 1024 * 1024) File.Move(logfile, logfile + ".previous", true);
            File.AppendAllText(logfile, line + Environment.NewLine, Encoding.UTF8);
        }
        catch (IOException) { } catch (UnauthorizedAccessException) { }
        UpdateState();
    }
    void SafeAction(string action)
    {
        if (closing || IsDisposed) return;
        if (InvokeRequired) { try { BeginInvoke(() => SafeAction(action)); } catch (InvalidOperationException) { } return; }
        if (action == "show_toolbox")
        {
            try
            {
                string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OrbitToolbox"); Directory.CreateDirectory(folder);
                string destination = Path.Combine(folder, "command-" + Guid.NewGuid().ToString("N") + ".txt"); string temporary = destination + ".tmp";
                File.WriteAllText(temporary, "home"); File.Move(temporary, destination); AddLog("已向主工具箱写入安全的 home 显示请求；主程序未运行时不会自动启动它。");
            }
            catch { AddLog("未能提交工具箱显示请求；没有执行其它电脑操作。"); }
        }
        else if (action == "show_lab") { Show(); WindowState = FormWindowState.Normal; Activate(); AddLog("已显示 BLE 实验窗口。"); }
    }
}
