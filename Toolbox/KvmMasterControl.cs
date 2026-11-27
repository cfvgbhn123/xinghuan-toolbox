namespace OrbitToolbox;

// Master-only policy: ordered targets are 0 (local), 1..N (slaves). The v1 slave protocol is unchanged.
internal sealed class KvmMasterControl : IDisposable
{
    enum Pending { None, Acquire, Release }
    readonly Func<int, KvmMessage, bool> send;
    readonly Func<int, bool> connected;
    readonly Func<int> count;
    readonly Action<int> route;
    readonly Action<string> status;
    readonly Action<string, string, bool> notice;
    readonly Action<int, string> disconnect;
    readonly Func<string> shortcutHint;
    readonly System.Windows.Forms.Timer deadline = new() { Interval = 3000 };
    Pending pending;
    int pendingPeer, nextTarget;
    public int ActiveIndex { get; private set; }
    public bool Active => ActiveIndex > 0;
    public bool HasPending => pending != Pending.None;
    public KvmMasterControl(Func<int, KvmMessage, bool> send, Func<int, bool> connected, Func<int> count,
        Action<int> route, Action<string> status, Action<string, string, bool> notice,
        Action<int, string> disconnect, Func<string> shortcutHint)
    {
        this.send = send; this.connected = connected; this.count = count; this.route = route;
        this.status = status; this.notice = notice; this.disconnect = disconnect; this.shortcutHint = shortcutHint;
        deadline.Tick += (_, _) => { deadline.Stop(); disconnect(pendingPeer, "子端没有确认控制请求，请检查连接。"); };
    }
    public void Toggle() => Request(Active || HasPending ? 0 : 1);
    public void Cycle()
    {
        if (HasPending) return;
        int total = count();
        for (int step = 1; step <= total + 1; step++)
        {
            int next = (ActiveIndex + step) % (total + 1);
            if (next == 0 || connected(next)) { Request(next); return; }
        }
    }
    public void ReturnLocal() { if (Active || HasPending) Request(0); }
    void Request(int target)
    {
        if (pending == Pending.Release) { if (target == 0) nextTarget = 0; return; }
        if (target > 0 && !connected(target))
        { notice($"第 {target} 台子端尚未连接", "键鼠保持当前设备 · 请检查地址与配对码", false); return; }
        if (target == ActiveIndex && !HasPending)
        {
            if (target == 0) notice("当前操作主端", "暂无已连接子端 · Ctrl+Tab 按设备顺序切换", false);
            return;
        }
        if (Active || pending == Pending.Acquire)
        {
            int previous = Active ? ActiveIndex : pendingPeer;
            ActiveIndex = 0; route(0); pending = Pending.Release; pendingPeer = previous; nextTarget = target;
            status("主端已恢复本机 · 等待上一台子端释放确认");
            if (!send(previous, new("release"))) { disconnect(previous, "子端连接已断开。"); return; }
            ArmDeadline(); return;
        }
        if (target > 0) Acquire(target);
    }
    void Acquire(int target)
    {
        if (!connected(target)) { Reset(); notice($"第 {target} 台子端尚未连接", "键鼠已恢复主端", false); return; }
        pending = Pending.Acquire; pendingPeer = target;
        status($"正在请求第 {target} 台子端控制权");
        if (!send(target, new("acquire"))) { disconnect(target, "子端连接已断开。"); return; }
        ArmDeadline();
    }
    void ArmDeadline() { deadline.Stop(); deadline.Start(); }
    public void Reply(int source, KvmMessage message)
    {
        if (message.Type == "acquired")
        {
            if (ActiveIndex == source && pending == Pending.None) return;
            if (pending != Pending.Acquire || pendingPeer != source) { send(source, new("release")); return; }
            deadline.Stop(); pending = Pending.None; ActiveIndex = source; route(source);
            status($"正在控制第 {source} 台子端 · Ctrl+Tab 下一台 · " + shortcutHint() + " 回主端");
            notice($"正在控制第 {source} 台子端", "Ctrl+Tab 切换下一台 · " + shortcutHint() + " 切回主端", true);
        }
        else if (message.Type == "released")
        {
            if ((pending == Pending.Acquire && pendingPeer == source) || (ActiveIndex == source && pending == Pending.None))
            {
                Reset(); status($"第 {source} 台子端暂不可控制 · 键鼠已恢复主端 · 连接保留");
                notice("子端暂不可控制", "请检查子端锁屏输入服务，准备好后重新切换", false); return;
            }
            if (pending != Pending.Release || pendingPeer != source) return;
            deadline.Stop(); pending = Pending.None;
            if (nextTarget > 0) { int target = nextTarget; nextTarget = 0; Acquire(target); return; }
            status("主端操作本机 · Ctrl+Tab 按设备顺序切换 · " + shortcutHint() + " 切到子端 1");
            notice("已切回主端", "键盘与鼠标已恢复本机操作", false);
        }
        else throw new IOException("KVM 控制消息无效。");
    }
    public void Disconnected(int source, string reason)
    {
        if (ActiveIndex != source && (!HasPending || pendingPeer != source)) return;
        Reset(); notice("已自动恢复本机键鼠", reason + " · 已释放全部按键", false);
    }
    public void Reset() { deadline.Stop(); pending = Pending.None; pendingPeer = nextTarget = ActiveIndex = 0; route(0); }
    public void Dispose() { Reset(); deadline.Dispose(); }
}
