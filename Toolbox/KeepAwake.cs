using System.Runtime.InteropServices;

namespace OrbitToolbox;

// Execution requirements belong to the calling thread. Shell owns this service
// and calls it only from the WinForms UI thread, including during shutdown.
internal sealed class KeepAwake : IDisposable
{
    internal const uint Continuous = 0x80000000;
    internal const uint Required = Continuous | 0x00000001 | 0x00000002;
    readonly Func<uint, uint> apply;
    public bool Enabled { get; private set; }
    public KeepAwake() : this(SetThreadExecutionState) { }
    internal KeepAwake(Func<uint, uint> apply) => this.apply = apply;
    public void SetEnabled(bool enabled)
    {
        if (Enabled == enabled) return;
        if (apply(enabled ? Required : Continuous) == 0)
            throw new IOException("无法更改防休眠状态，请重试。");
        Enabled = enabled;
    }
    public void Dispose() => SetEnabled(false);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    internal static extern uint SetThreadExecutionState(uint flags);
}

internal sealed class KeepAwakePage : Panel
{
    readonly CheckBox toggle;
    readonly Label status;
    public KeepAwakePage(KeepAwake service, Action<bool> setEnabled)
    {
        BackColor = Ui.Bg; AutoScroll = true; Padding = new(26,22,26,22);
        var content = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        var title = Ui.Label("防电脑休眠", 20, Ui.Text, true); title.Size = new(600,60);
        var description = Ui.Label("开启后，保持屏幕常亮，并阻止系统因空闲自动进入待机。", 11, Ui.Muted); description.Size = new(600,55);
        toggle = new CheckBox { Appearance = Appearance.Button, TextAlign = ContentAlignment.MiddleCenter, Size = new(220,48), FlatStyle = FlatStyle.Flat, Font = Ui.Font(12,FontStyle.Bold), Cursor = Cursors.Hand, AccessibleName = "防电脑休眠开关", Checked = service.Enabled, Margin = new(0,12,0,16) };
        toggle.FlatAppearance.BorderColor = Ui.Border;
        status = Ui.Label("", 11); status.Size = new(600,50);
        var help = Ui.Label("隐藏到托盘或切换栏目后仍然生效。\n关闭开关或退出工具箱后，恢复 Windows 原有电源设置。\n手动睡眠、合盖操作和屏幕保护程序仍按系统设置执行。", 10, Ui.Muted); help.Size = new(650,110);
        void RefreshState()
        {
            toggle.Text = service.Enabled ? "已开启 · 点击关闭" : "已关闭 · 点击开启";
            toggle.BackColor = service.Enabled ? Ui.Green : Ui.Card;
            toggle.ForeColor = service.Enabled ? Ui.Bg : Ui.Text;
            status.Text = service.Enabled ? "● 正在防止自动熄屏与系统待机" : "○ 当前遵循 Windows 电源设置";
            status.ForeColor = service.Enabled ? Ui.Green : Ui.Muted;
        }
        toggle.Click += (_,_) => { setEnabled(toggle.Checked); toggle.Checked = service.Enabled; RefreshState(); };
        RefreshState();
        content.Controls.AddRange([title, description, toggle, status, help]); Controls.Add(content);
    }
}
