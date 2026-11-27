using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace NetSentinel;

public sealed record UploadPolicy(string Name, string Path, ulong BitsPerSecond, bool Active)
{
    public ulong KilobytesPerSecond => BitsPerSecond / 8192;
}
internal sealed class UploadLimiter
{
    public static string Prefix => "NetSentinel-Upload-" + Hash(WindowsIdentity.GetCurrent().User!.Value)[..8] + "-";
    static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    public static string Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || path.IndexOfAny(['*', '?']) >= 0 || !Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请选择完整路径的 EXE 文件；无法读取路径的进程不能直接设限速。");
        return System.IO.Path.GetFullPath(path);
    }
    public static string PolicyName(string path) => Prefix + Hash(Normalize(path).ToUpperInvariant())[..20];
    public static ulong ToBits(int kb)
    {
        if (kb <= 0) throw new ArgumentOutOfRangeException(nameof(kb), "上传上限必须是大于 0 的整数 KB/s。");
        return checked((ulong)kb * 1024 * 8);
    }
    public Task<List<UploadPolicy>> Read() => Execute("list", "", 0);
    public Task<List<UploadPolicy>> Apply(string path, int kb)
    {
        path = Normalize(path);
        if (!File.Exists(path)) throw new FileNotFoundException("目标程序已移动或不存在，请重新选择 EXE。", path);
        return Execute("apply", path, ToBits(kb));
    }
    public Task<List<UploadPolicy>> Remove(string path) => Execute("remove", Normalize(path), 0);
    async Task<List<UploadPolicy>> Execute(string operation, string path, ulong bits)
    {
        if (!Program.IsAdmin) throw new UnauthorizedAccessException("读取、修改或取消上传限速需要以管理员身份运行流量哨兵。");
        var request = new { Operation = operation, Path = path, Bits = bits, Prefix, Name = path.Length > 0 ? PolicyName(path) : "" };
        var info = new ProcessStartInfo(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe"))
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        info.ArgumentList.Add("-NoProfile"); info.ArgumentList.Add("-NonInteractive"); info.ArgumentList.Add("-EncodedCommand"); info.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(Script)));
        info.Environment["NETSENTINEL_QOS_REQUEST"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request)));
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        info.Environment["SystemRoot"] = windows;
        info.Environment["WINDIR"] = windows;
        info.Environment["SystemDrive"] = System.IO.Path.GetPathRoot(windows)!.TrimEnd('\\');
        using var process = Process.Start(info) ?? throw new IOException("无法启动 Windows QoS 管理接口。");
        var outputTask = process.StandardOutput.ReadToEndAsync(); var errorTask = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { try { process.Kill(true); } catch { } throw new IOException("Windows QoS 响应超时，操作可能已部分完成；请刷新规则核对。"); }
        string output = await outputTask, error = await errorTask;
        const string marker = "NETSENTINEL_JSON:";
        var line = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault(s => s.StartsWith(marker));
        if (line == null) throw new IOException("QoS 接口未返回有效结果：" + (error.Length > 0 ? error : output).Trim());
        using var json = JsonDocument.Parse(line[marker.Length..]); var root = json.RootElement;
        if (!root.GetProperty("Success").GetBoolean()) throw new IOException(root.GetProperty("Error").GetString());
        var rules = new List<UploadPolicy>();
        foreach (var item in root.GetProperty("Policies").EnumerateArray())
            rules.Add(new(item.GetProperty("Name").GetString()!, item.GetProperty("Path").GetString()!, item.GetProperty("BitsPerSecond").GetUInt64(), item.GetProperty("Active").GetBoolean()));
        if (operation == "apply" && !rules.Any(r => r.Name == request.Name && r.Path.Equals(path, StringComparison.OrdinalIgnoreCase) && r.BitsPerSecond == bits))
            throw new IOException("Windows 返回的规则与请求不一致，请刷新核对，暂不能确认限速已配置。");
        if (operation == "remove" && rules.Any(r => r.Name == request.Name)) throw new IOException("规则仍然存在，取消限速未成功。");
        return rules;
    }
    // Request values are parsed as JSON data; executable paths never become PowerShell code.
    const string Script = """
        [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
        $ErrorActionPreference = 'Stop'
        $ProgressPreference = 'SilentlyContinue'
        try {
          $r = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($env:NETSENTINEL_QOS_REQUEST)) | ConvertFrom-Json
          Get-Command New-NetQosPolicy,Set-NetQosPolicy,Remove-NetQosPolicy -ErrorAction Stop | Out-Null
          if ($r.Operation -ne 'list') {
            if (-not $r.Name.StartsWith($r.Prefix,[StringComparison]::Ordinal)) { throw 'Invalid policy namespace' }
            $existing = @(Get-NetQosPolicy -PolicyStore localhost | Where-Object { $_.Name -eq $r.Name })
            if ($r.Operation -eq 'apply') {
              if ($existing.Count -gt 0) {
                Set-NetQosPolicy -Name $r.Name -PolicyStore localhost -AppPathNameMatchCondition $r.Path -IPProtocolMatchCondition Both -NetworkProfile All -ThrottleRateActionBitsPerSecond ([UInt64]$r.Bits) -Confirm:$false | Out-Null
              } else {
                New-NetQosPolicy -Name $r.Name -PolicyStore localhost -AppPathNameMatchCondition $r.Path -IPProtocolMatchCondition Both -NetworkProfile All -ThrottleRateActionBitsPerSecond ([UInt64]$r.Bits) | Out-Null
              }
            } elseif ($r.Operation -eq 'remove') {
              if ($existing.Count -gt 0) { Remove-NetQosPolicy -Name $r.Name -PolicyStore localhost -Confirm:$false }
            } else { throw 'Invalid operation' }
          }
          $active = @(Get-NetQosPolicy -PolicyStore ActiveStore)
          $policies = @(Get-NetQosPolicy -PolicyStore localhost | Where-Object { $_.Name.StartsWith($r.Prefix,[StringComparison]::Ordinal) } | ForEach-Object {
            $p = $_
            $effective = @($active | Where-Object { $_.Name -eq $p.Name -and $_.ThrottleRateAction -eq $p.ThrottleRateAction }).Count -gt 0
            @{ Name=$p.Name; Path=$p.AppPathNameMatchCondition; BitsPerSecond=[UInt64]$p.ThrottleRateAction; Active=$effective }
          })
          $result = @{ Success=$true; Policies=$policies }
        } catch { $result = @{ Success=$false; Error=$_.Exception.Message; Policies=@() } }
        'NETSENTINEL_JSON:' + ($result | ConvertTo-Json -Depth 6 -Compress)
        """;
}

internal sealed class UploadLimitWindow : Form
{
    readonly UploadLimiter limiter = new();
    readonly TextBox target = new() { Dock = DockStyle.Fill, BackColor = Theme.Panel, ForeColor = Theme.Text };
    readonly NumericUpDown rate = new() { Minimum = 1, Maximum = int.MaxValue, Value = 128, DecimalPlaces = 0, Width = 155, BackColor = Theme.Panel, ForeColor = Theme.Text, ThousandsSeparator = true };
    readonly Label result = new() { Dock = DockStyle.Fill, ForeColor = Theme.Muted, AutoEllipsis = true };
    readonly DataGridView rules = Theme.Grid();
    readonly FlowLayoutPanel actions = new() { Dock = DockStyle.Fill, WrapContents = false };
    readonly bool smoke;
    public UploadLimitWindow(string? path, bool test = false)
    {
        smoke = test; Text = "上传限速 · 整数 KB/s · Windows QoS"; ClientSize = new(920, 570); MinimumSize = new(800, 520); StartPosition = FormStartPosition.CenterParent;
        BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.Font();
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(22), ColumnCount = 1, RowCount = 7 };
        foreach (int h in new[] { 72, 38, 47, 52 }) layout.RowStyles.Add(new(SizeType.Absolute, h));
        layout.RowStyles.Add(new(SizeType.Percent, 100)); layout.RowStyles.Add(new(SizeType.Absolute, 44)); layout.RowStyles.Add(new(SizeType.Absolute, 44));
        layout.Controls.Add(new Label { Text = "为所选程序设置最大上传速率", Font = Theme.Font(16, FontStyle.Bold), Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, 0);
        var selection = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 }; selection.ColumnStyles.Add(new(SizeType.Percent, 100)); selection.ColumnStyles.Add(new(SizeType.Absolute, 120)); selection.RowStyles.Add(new(SizeType.Percent, 100));
        target.Text = path ?? ""; selection.Controls.Add(target, 0, 0); selection.Controls.Add(Theme.Button("选择 EXE", (_, _) => Browse()), 1, 0); layout.Controls.Add(selection, 0, 1);
        var input = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Padding = new(0, 8, 0, 0) };
        input.Controls.Add(new Label { Text = "最大上传速度", AutoSize = true, Padding = new(0, 4, 12, 0) }); input.Controls.Add(rate); input.Controls.Add(new Label { Text = "KB/s（1 KB = 1024 字节）", AutoSize = true, Padding = new(10, 4, 0, 0) }); layout.Controls.Add(input, 0, 2);
        actions.Controls.Add(Theme.Button("应用 / 修改限速", async (_, _) => await Perform("apply"), true)); actions.Controls.Add(Theme.Button("取消此程序限速", async (_, _) => await Perform("remove")));
        actions.Controls.Add(Theme.Button("刷新规则", async (_, _) => await Perform("list"))); layout.Controls.Add(actions, 0, 3);
        Theme.Column(rules, "程序路径", 270); Theme.Column(rules, "上传上限 KB/s", 100); Theme.Column(rules, "系统规则状态", 150); layout.Controls.Add(rules, 0, 4);
        rules.SelectionChanged += (_, _) => { if (rules.CurrentRow?.Tag is UploadPolicy p) { target.Text = p.Path; rate.Value = Math.Clamp((decimal)p.KilobytesPerSecond, rate.Minimum, rate.Maximum); } };
        layout.Controls.Add(result, 0, 5);
        layout.Controls.Add(new Label { Text = "同一路径的所有程序实例都会受影响。规则在退出 / 重启后保留，取消后解除。修改后可能需重连目标程序；VPN / 代理出口请限制实际发送程序。", Dock = DockStyle.Fill, Font = Theme.Font(9), ForeColor = Theme.Warn }, 0, 6);
        Controls.Add(layout);
        result.Text = smoke ? "界面验证 · 未设置任何系统规则" : "请选择目标程序，并填写整数上传上限。";
        if (!Program.IsAdmin && !smoke) actions.Controls.Add(Theme.Button("以管理员重启", (_, _) => Program.Elevate()));
        Shown += async (_, _) => { if (!smoke && Program.IsAdmin) await Perform("list"); else if (!smoke) result.Text = "需要管理员权限才能读取和管理规则，请点击“以管理员重启”。"; };
    }
    void Browse()
    { using var file = new OpenFileDialog { Filter = "Windows 程序|*.exe", CheckFileExists = true }; if (file.ShowDialog(this) == DialogResult.OK) target.Text = file.FileName; }
    async Task Perform(string operation)
    {
        if (smoke) return;
        // Capture the target once: a live process table can reorder while the dialog is open.
        string path = target.Text.Trim(); int kb = (int)rate.Value;
        actions.Enabled = false; target.Enabled = false; rate.Enabled = false; rules.Enabled = false; result.Text = "正在读取 Windows QoS…";
        try
        {
            var policies = operation switch { "apply" => await limiter.Apply(path, kb), "remove" => await limiter.Remove(path), _ => await limiter.Read() };
            if (IsDisposed) return;
            rules.Rows.Clear(); foreach (var p in policies) { int i = rules.Rows.Add(p.Path, p.KilobytesPerSecond, p.Active ? "活动规则 · 待实际测速" : "已保存 · 未在活动存储发现"); rules.Rows[i].Tag = p; }
            target.Text = path;
            if (operation == "list" && policies.FirstOrDefault(p => p.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) is { } selected)
                rate.Value = Math.Clamp((decimal)selected.KilobytesPerSecond, rate.Minimum, rate.Maximum);
            string text = operation == "apply" ? $"已配置：{kb} KB/s。请观察实际上传速率；旧连接可能需重新建立。" : operation == "remove" ? "已取消此程序的上传限速。" : $"共 {policies.Count} 条本软件配置的上传规则。修改规则需要管理员权限。";
            result.Text = text;
            if (operation != "list") new Storage().Append("events", new { Time = DateTime.Now, Event = "上传限速 " + operation, Path = path, KBps = kb });
        }
        catch (Exception e) { if (!IsDisposed) { result.Text = "操作失败：" + e.Message; MessageBox.Show(this, e.Message, "上传限速"); } }
        finally { if (!IsDisposed) { actions.Enabled = true; target.Enabled = true; rate.Enabled = true; rules.Enabled = true; } }
    }
}
