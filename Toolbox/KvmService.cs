using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace OrbitToolbox;

internal sealed class KvmService : IDisposable
{
    sealed class MasterPeer(int index, KvmTarget target)
    { public int Index => index; public KvmTarget Target => target; public KvmConnection? Connection; public bool Connecting; }
    readonly KvmStore store;
    readonly Control dispatcher = new();
    readonly bool allowCapture;
    readonly KvmSlaveInputAccess? inputAccess;
    KvmSecureClient? secureInput;
    volatile bool sessionLocked;
    readonly System.Windows.Forms.Timer reconnect = new() { Interval = 2500 };
    readonly List<MasterPeer> masterPeers = [];
    readonly KvmMasterControl masterControl;
    KvmCapture? capture;
    TcpListener? listener;
    X509Certificate2? certificate;
    CancellationTokenSource? lifetime;
    KvmConnection? connection; // slave's authenticated master
    bool slaveControlled, slaveUsesSecure, disposed;
    int generation, handshakes;
    public KvmSettings Settings { get; private set; } = new();
    public string Status { get; private set; } = "已关闭";
    public bool RemoteActive => Settings.Role == KvmRole.Master ? masterControl.Active : slaveControlled;
    public int CurrentDeviceIndex => Settings.Role == KvmRole.Master ? masterControl.ActiveIndex : 0;
    public int ConnectedCount => Settings.Role == KvmRole.Master ? masterPeers.Count(p => p.Connection?.IsOpen == true) : connection?.IsOpen == true ? 1 : 0;
    public bool Connected => ConnectedCount > 0;
    public KvmMouseStatistics? MouseStatistics => capture?.Statistics;
    public string SecureInputStatus => secureInput?.Status ?? KvmSecureInstall.Status;
    public string NetworkPriorityStatus => Settings.Role == KvmRole.Master
        ? (Peer(CurrentDeviceIndex)?.Connection ?? masterPeers.Select(p => p.Connection).FirstOrDefault(p => p != null))?.PriorityStatus ?? "未连接"
        : connection?.PriorityStatus ?? "未连接";
    public event Action? Changed;
    public event Action<string, string, bool>? Notice;
    public KvmService(string folder, bool allowCapture = true, KvmSlaveInputAccess? inputAccess = null)
    {
        store = new(folder); this.allowCapture = allowCapture; this.inputAccess = inputAccess; _ = dispatcher.Handle;
        masterControl = new((index, message) => Peer(index)?.Connection?.Send(message) == true,
            index => Peer(index)?.Connection?.IsOpen == true, () => masterPeers.Count,
            index =>
            {
                var destination = index > 0 ? Peer(index)?.Connection : null;
                capture?.SetRemote(index > 0, destination == null ? null : input => destination.Send(new("input", input)));
            },
            text => { Status = text; Changed?.Invoke(); }, (title, detail, remote) => Notice?.Invoke(title, detail, remote),
            DropMaster, () => Settings.Shortcut.Hint);
        Microsoft.Win32.SystemEvents.SessionSwitch += SessionSwitch;
        Microsoft.Win32.SystemEvents.PowerModeChanged += PowerChanged;
        reconnect.Tick += (_, _) => RecoverConnections();
        try { Settings = store.Load(); if (Settings.Enabled) Start(); }
        catch (Exception ex) { Stop(); Status = "KVM 未启动：" + ex.Message; if (Settings.Enabled) reconnect.Start(); }
    }
    MasterPeer? Peer(int index) => masterPeers.FirstOrDefault(p => p.Index == index);
    void SessionSwitch(object sender, Microsoft.Win32.SessionSwitchEventArgs e) => Post(() => SessionChanged(e.Reason));
    internal void SessionChanged(Microsoft.Win32.SessionSwitchReason reason)
    {
        if (reason is Microsoft.Win32.SessionSwitchReason.SessionLock or Microsoft.Win32.SessionSwitchReason.SessionLogoff)
        {
            sessionLocked = true;
            if (!Settings.Enabled) return;
            if (Settings.Role == KvmRole.Master)
            {
                Stop(); Status = "主端已锁屏 · 解锁后自动恢复连接"; Changed?.Invoke();
            }
            else if (reason == Microsoft.Win32.SessionSwitchReason.SessionLogoff || !CanInjectSlave())
                SuspendSlave(connection, "子端已锁屏 · 请安装或等待锁屏输入服务");
            else { Status = slaveControlled ? "子端锁屏受控中 · 可从主端输入解锁密码" : "子端已锁屏 · 后台服务等待主端控制"; Changed?.Invoke(); }
        }
        else if (reason is Microsoft.Win32.SessionSwitchReason.SessionUnlock or Microsoft.Win32.SessionSwitchReason.SessionLogon)
        {
            sessionLocked = false;
            if (!Settings.Enabled) return;
            RecoverConnections();
            if (Settings.Role == KvmRole.Slave)
                Status = slaveControlled ? "子端受控中 · 键鼠来自主端" : Connected ? "子端已连接主端 · 等待控制" : "子端等待主端连接";
            Changed?.Invoke();
        }
    }
    void PowerChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs e) => Post(() =>
    {
        if (!Settings.Enabled) return;
        if (e.Mode == Microsoft.Win32.PowerModes.Suspend) DropConnection("KVM 已释放键鼠", "电脑即将进入睡眠。");
        else if (e.Mode == Microsoft.Win32.PowerModes.Resume) RecoverConnections();
    });
    void RecoverConnections()
    {
        if (disposed || !Settings.Enabled || (sessionLocked && Settings.Role == KvmRole.Master)) return;
        try
        {
            if (lifetime == null) { try { Start(); } catch { Stop(); throw; } }
            else if (Settings.Role == KvmRole.Master)
            { foreach (var peer in masterPeers.ToArray()) if (peer.Connection == null && !peer.Connecting) Connect(peer); }
            else
            {
                if (listener == null) StartSlaveListener();
                if (slaveControlled && !CanInjectSlave()) SuspendSlave(connection, "子端输入服务暂不可用 · 连接保留");
            }
        }
        catch (Exception ex) when (NetworkError(ex))
        { Status = "KVM 等待恢复连接：" + Friendly(ex); Changed?.Invoke(); }
        finally { if (!disposed && Settings.Enabled) reconnect.Start(); }
    }
    bool CanInjectSlave(bool acquiring = false)
    {
        if (inputAccess != null) return inputAccess.Available();
        if (!acquiring && slaveControlled)
            return slaveUsesSecure ? secureInput?.Ready == true : !sessionLocked && KvmDesktopState.IsInputDesktop();
        return secureInput?.Ready == true || (!sessionLocked && KvmDesktopState.IsInputDesktop());
    }
    void InjectSlave(KvmInput input)
    {
        if (inputAccess != null) { inputAccess.Inject(input); return; }
        // Keep the backend fixed for an acquire/release cycle so held downs and ups share ownership.
        if (slaveUsesSecure)
        {
            if (secureInput?.Ready != true) throw new IOException("锁屏输入服务尚未就绪。");
            secureInput.Apply(input); return;
        }
        if (!sessionLocked && KvmDesktopState.IsInputDesktop()) { KvmNative.Send(input); return; }
        // Cleanup may cross the lock boundary. Forward only releases to the newly active desktop.
        if (input.Up && secureInput?.Ready == true) { secureInput.Apply(input); return; }
        throw new IOException("锁屏输入服务尚未就绪。");
    }
    void SuspendSlave(KvmConnection? peer, string reason)
    {
        if (peer != null && peer.IsOpen) { peer.SetControlled(false); peer.Send(new("released")); }
        secureInput?.ReleaseAll(); slaveControlled = false; Status = reason;
        Changed?.Invoke();
    }
    public string SlaveCode(bool regenerate = false)
    {
        if (regenerate && Settings.Enabled) throw new IOException("请先停止 KVM，再重新生成子端配对码。");
        return store.EnsureSlaveCode(Settings, regenerate);
    }
    public void Apply(KvmSettings next)
    {
        next = next.Copy(); next.Host = next.Host.Trim(); next.PairingCode = next.PairingCode.Trim().ToLowerInvariant();
        foreach (var target in next.Devices) { target.Host = target.Host.Trim(); target.PairingCode = target.PairingCode.Trim().ToLowerInvariant(); }
        next.SlavePairingCode = Settings.SlavePairingCode; next.Validate();
        if (next.Role == KvmRole.Slave && next.Enabled) store.EnsureSlaveCode(next, persist: false);
        var previous = Settings.Copy(); Stop(); Settings = next;
        try { if (next.Enabled) Start(); store.Save(next); Changed?.Invoke(); }
        catch
        {
            Stop(); Settings = previous;
            try { if (previous.Enabled) Start(); } catch (Exception ex) { Status = "恢复 KVM 失败：" + ex.Message; }
            Changed?.Invoke(); throw;
        }
    }
    void Start()
    {
        Settings.Validate(); lifetime = new();
        if (Settings.Role == KvmRole.Master)
        {
            int version = generation;
            var targets = Settings.Targets(); for (int i = 0; i < targets.Count; i++) masterPeers.Add(new(i + 1, targets[i]));
            if (allowCapture) capture = new(_ => false,
                () => Post(() => { if (version == generation) Toggle(); }),
                () => Post(() => { if (version == generation) DropConnection("键鼠已恢复本机", "已紧急断开或连接 / 输入异常，正在重新连接。"); }),
                Settings.Shortcut, () => Post(() => { if (version == generation) Cycle(); }));
            Status = "主端启动中 · 正在连接子端"; reconnect.Start(); foreach (var peer in masterPeers.ToArray()) Connect(peer);
        }
        else
        {
            certificate = store.Certificate();
            if (!Settings.SlavePairingCode.StartsWith(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(certificate.RawData)), StringComparison.OrdinalIgnoreCase))
                throw new IOException("子端配对码与本机证书不匹配，请重新生成配对码。");
            if (inputAccess == null) secureInput = new();
            StartSlaveListener(); reconnect.Start();
        }
    }
    void StartSlaveListener()
    {
        if (listener != null || lifetime == null || certificate == null) return;
        var server = new TcpListener(IPAddress.Parse(Settings.BindAddress), Settings.Port);
        try { server.Server.ExclusiveAddressUse = true; server.Start(4); }
        catch { server.Stop(); throw; }
        listener = server; Status = "子端等待主端连接 · " + Settings.BindAddress + ":" + Settings.Port;
        _ = AcceptLoopAsync(server, certificate, Settings.SlavePairingCode, generation, lifetime.Token);
        Changed?.Invoke();
    }
    internal void RestartSlaveListenerForChecks()
    {
        if (Settings.Role != KvmRole.Slave || lifetime == null) throw new InvalidOperationException();
        var server = listener; listener = null; server?.Stop(); RecoverConnections();
    }
    async void Connect(MasterPeer target)
    {
        if (disposed || lifetime == null || target.Connecting || target.Connection != null) return;
        int version = generation; target.Connecting = true; var token = lifetime.Token;
        var settings = Settings.Copy(); settings.Devices = []; settings.Host = target.Target.Host;
        settings.Port = target.Target.Port; settings.PairingCode = target.Target.PairingCode;
        try
        {
            var peer = await KvmConnection.ConnectAsync(settings, token);
            if (disposed || version != generation || token.IsCancellationRequested) { peer.Dispose(); return; }
            target.Connection = peer;
            if (!RemoteActive && !masterControl.HasPending) Status = $"主端已连接 {ConnectedCount}/{masterPeers.Count} 台子端 · 当前操作本机 · Ctrl+Tab 顺序切换";
            Changed?.Invoke(); _ = ObserveAsync(peer, target.Index, version);
        }
        catch (Exception ex) when (NetworkError(ex))
        {
            if (version == generation && !disposed)
            { if (!RemoteActive && !masterControl.HasPending) Status = $"第 {target.Index} 台子端等待连接 · " + Friendly(ex); Changed?.Invoke(); }
        }
        finally { if (version == generation) target.Connecting = false; }
    }
    static bool NetworkError(Exception ex) => ex is IOException or SocketException or AuthenticationException
        or OperationCanceledException or ObjectDisposedException or InvalidOperationException or System.ComponentModel.Win32Exception or System.Security.Cryptography.CryptographicException;
    static string Friendly(Exception ex) => ex is AuthenticationException ? "配对码或证书不匹配" : ex is OperationCanceledException ? "连接超时" : ex.Message;
    async Task AcceptLoopAsync(TcpListener server, X509Certificate2 cert, string code, int version, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var client = await server.AcceptTcpClientAsync(token).ConfigureAwait(false);
                if (Interlocked.Increment(ref handshakes) > 4) { Interlocked.Decrement(ref handshakes); client.Dispose(); continue; }
                _ = AuthenticateAsync(client, cert, code, version, token);
            }
        }
        catch (Exception ex) when (NetworkError(ex))
        { if (!token.IsCancellationRequested) Post(() =>
            {
                if (version != generation || listener != server) return;
                server.Stop(); listener = null;
                Status = "子端监听暂时异常，正在重试：" + Friendly(ex); reconnect.Start(); Changed?.Invoke();
            }); }
    }
    async Task AuthenticateAsync(TcpClient client, X509Certificate2 cert, string code, int version, CancellationToken token)
    {
        KvmConnection? peer = null;
        try
        {
            peer = await KvmConnection.AcceptAsync(client, cert, code, token, new KvmInputSink(InjectSlave)).ConfigureAwait(false); var accepted = peer;
            await OnUi(() =>
            {
                if (disposed || token.IsCancellationRequested || version != generation || connection != null) { accepted.Dispose(); return; }
                connection = accepted; Status = "子端已连接主端 · 等待控制"; Changed?.Invoke(); _ = ObserveAsync(accepted, 0, version);
            }).ConfigureAwait(false);
        }
        catch (Exception ex) when (NetworkError(ex)) { peer?.Dispose(); client.Dispose(); }
        finally { Interlocked.Decrement(ref handshakes); }
    }
    async Task ObserveAsync(KvmConnection peer, int targetIndex, int version)
    {
        bool master = targetIndex > 0; string reason = "连接已断开";
        try
        {
            await peer.RunAsync(message =>
            {
                if (!master && message.Type == "input")
                {
                    if (message.Input == null || !message.Input.Valid) throw new IOException("KVM 输入消息无效。");
                    try { peer.Apply(message.Input); return Task.CompletedTask; }
                    catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception)
                    {
                        return OnUi(() => { if (version == generation && connection == peer) SuspendSlave(peer, "子端暂不可控制 · " + ex.Message); });
                    }
                }
                return OnUi(() =>
                {
                    if (disposed || version != generation || !peer.IsOpen || (master ? Peer(targetIndex)?.Connection != peer : connection != peer)) return;
                    if (!master && message.Type == "acquire")
                    {
                        if (!CanInjectSlave(true)) { SuspendSlave(peer, "子端暂不可控制 · 锁屏输入服务尚未就绪"); return; }
                        bool alreadyControlled = slaveControlled;
                        if (!alreadyControlled)
                        {
                            if (!peer.SetControlled(true)) return;
                            slaveUsesSecure = secureInput?.Ready == true;
                        }
                        slaveControlled = true; Status = "子端受控中 · 键鼠来自主端";
                        if (!peer.Send(new("acquired"))) { DropConnection("主端连接中断", "子端已释放全部键鼠。"); return; }
                        if (!alreadyControlled) Notice?.Invoke("已接入主端键鼠", "本机正在接受主端操作", true); Changed?.Invoke();
                    }
                    else if (!master && message.Type == "release")
                    {
                        bool wasControlled = slaveControlled; peer.SetControlled(false); secureInput?.ReleaseAll(); slaveControlled = false; Status = "子端等待控制 · 主端已结束本机控制";
                        peer.Send(new("released")); if (wasControlled) Notice?.Invoke("主端已结束本机控制", "本机已释放控制 · 继续等待主端", false); Changed?.Invoke();
                    }
                    else if (master) masterControl.Reply(targetIndex, message);
                    else throw new IOException("KVM 控制消息无效。");
                });
            }).ConfigureAwait(false);
        }
        catch (Exception ex) when (NetworkError(ex)) { reason = Friendly(ex); }
        finally
        {
            peer.Dispose(); // Releases native held input even while the main UI is unresponsive.
            await OnUi(() =>
            {
                if (disposed || version != generation) return;
                if (master)
                {
                    var target = Peer(targetIndex); if (target?.Connection != peer) return;
                    target.Connection = null; masterControl.Disconnected(targetIndex, reason);
                    if (!RemoteActive && !masterControl.HasPending) Status = $"第 {targetIndex} 台子端已断开 · 当前操作主端 · 等待重连";
                }
                else
                {
                    if (connection != peer) return;
                    bool wasActive = slaveControlled; connection = null; slaveControlled = false; Status = "子端等待主端重新连接";
                    if (wasActive) Notice?.Invoke("主端连接已断开", reason + " · 已释放全部按键", false);
                }
                Changed?.Invoke();
            }).ConfigureAwait(false);
        }
    }
    public void Toggle() { if (Settings.Enabled && Settings.Role == KvmRole.Master) masterControl.Toggle(); }
    public void Cycle() { if (Settings.Enabled && Settings.Role == KvmRole.Master) masterControl.Cycle(); }
    public void ReturnLocal()
    {
        if (Settings.Role == KvmRole.Master) masterControl.ReturnLocal();
        else if (RemoteActive) DropConnection("已结束主端控制", "本机已释放全部键鼠，继续等待主端。");
    }
    void DropMaster(int index, string detail)
    {
        var target = Peer(index); var peer = target?.Connection; if (target != null) target.Connection = null; peer?.Dispose();
        masterControl.Disconnected(index, detail); if (!RemoteActive) Status = "主端操作本机 · 等待重新连接"; Changed?.Invoke();
    }
    void DropConnection(string title, string detail)
    {
        masterControl.Reset();
        foreach (var target in masterPeers) { var peer = target.Connection; target.Connection = null; peer?.Dispose(); }
        connection?.Dispose(); connection = null; slaveControlled = false;
        Status = Settings.Role == KvmRole.Master ? "主端操作本机 · 等待重新连接" : "子端等待主端连接";
        Notice?.Invoke(title, detail, false); Changed?.Invoke();
    }
    void Post(Action action) { if (!disposed) _ = OnUi(action); }
    Task OnUi(Action action)
    {
        if (disposed || dispatcher.IsDisposed) return Task.CompletedTask;
        if (!dispatcher.InvokeRequired) { action(); return Task.CompletedTask; }
        return dispatcher.InvokeAsync(() => { if (!disposed) action(); });
    }
    void Stop()
    {
        generation++; reconnect.Stop(); lifetime?.Cancel(); lifetime?.Dispose(); lifetime = null;
        masterControl.Reset();
        foreach (var target in masterPeers) target.Connection?.Dispose(); masterPeers.Clear();
        var previous = connection; connection = null; previous?.Dispose();
        capture?.Dispose(); capture = null; listener?.Stop(); listener = null; certificate?.Dispose(); certificate = null;
        secureInput?.Dispose(); secureInput = null;
        slaveControlled = slaveUsesSecure = false; Status = "已关闭";
    }
    public void Dispose()
    {
        if (disposed) return; Stop(); disposed = true;
        Microsoft.Win32.SystemEvents.SessionSwitch -= SessionSwitch; Microsoft.Win32.SystemEvents.PowerModeChanged -= PowerChanged;
        masterControl.Dispose(); reconnect.Dispose(); dispatcher.Dispose();
    }
}
