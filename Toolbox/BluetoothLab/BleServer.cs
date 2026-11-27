using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Storage.Streams;

namespace OrbitBleLab;

internal sealed class BleServer : IDisposable
{
    internal static readonly Guid ServiceId = Guid.Parse("8e2f0cbd-1a66-4b53-ace6-b494e25f87bd");
    static readonly Guid WriteId = Guid.Parse("aa7d3f34-2d4f-41e0-807f-52fbf8cf7443");
    static readonly Guid NotifyId = Guid.Parse("8f65073d-9f57-4aaa-afea-397d19d5bbeb");
    readonly object gate = new();
    readonly LabProtocol protocol;
    readonly Dictionary<string, GattSession> sessions = [];
    GattServiceProvider? provider;
    GattLocalCharacteristic? write;
    GattLocalCharacteristic? notify;
    readonly AdvertisingIntent advertising = new();
    bool disposed;
    public event Action<string>? Log;
    public event Action<string>? SafeAction;
    public event Action? AdvertisingStarted;
    public bool Requested { get { lock (gate) return advertising.Running; } }
    public bool DesiredAdvertising { get { lock (gate) return advertising.Desired; } }
    public int WindowSeconds { get { lock (gate) return protocol.WindowSeconds; } }
    public bool HasPairedClient { get { lock (gate) return protocol.HasPairedClient; } }
    public BleServer(PairStore store) { protocol = new(store); }
    void Message(string text) => Log?.Invoke(text);
    static string SafeError(Exception ex) => $"Windows BLE 操作失败（0x{ex.HResult:X8}）；未记录连接标识或完整异常。";

    public static async Task<List<string>> ProbeAsync()
    {
        var result = new List<string> { "Probe only: no StartAdvertising or publisher Start is called.", "ComputerName=" + Environment.MachineName, "CustomLocalNameViaGattApi=False", "AdvertisingName=Windows-managed friendly name; actual over-air name requires a phone scan." };
        try
        {
            var adapter = await BluetoothAdapter.GetDefaultAsync();
            if (adapter is null) { result.Add("BluetoothAdapter=None"); return result; }
            result.Add("BluetoothAdapter=Present"); result.Add("CentralSupported=" + adapter.IsCentralRoleSupported); result.Add("PeripheralSupported=" + adapter.IsPeripheralRoleSupported);
            var info = await DeviceInformation.CreateFromIdAsync(adapter.DeviceId); result.Add("AdapterDisplayName=" + info.Name);
            var radio = await adapter.GetRadioAsync(); result.Add("RadioDisplayName=" + radio.Name); result.Add("RadioState=" + radio.State);
            var service = await GattServiceProvider.CreateAsync(ServiceId); result.Add("GattServiceProviderCreate=" + service.Error); result.Add("GattServerAvailable=" + (service.Error == BluetoothError.Success && service.ServiceProvider is not null));
            result.Add("AdvertisementStarted=False");
        }
        catch (Exception ex) { result.Add("ProbeError=0x" + ex.HResult.ToString("X8")); }
        return result;
    }
    public async Task StartAsync()
    {
        lock (gate) { ObjectDisposedException.ThrowIf(disposed, this); if (advertising.Desired && advertising.Running) return; }
        if (provider is null)
        {
            var adapter = await BluetoothAdapter.GetDefaultAsync();
            if (adapter is null || !adapter.IsPeripheralRoleSupported) throw new InvalidOperationException("当前蓝牙适配器未提供 BLE peripheral 能力。");
            var creation = await GattServiceProvider.CreateAsync(ServiceId);
            if (creation.Error != BluetoothError.Success || creation.ServiceProvider is null) throw new InvalidOperationException("Windows 未允许创建 GATT 服务：" + creation.Error);
            var created = creation.ServiceProvider;
            var writable = await created.Service.CreateCharacteristicAsync(WriteId, new GattLocalCharacteristicParameters { CharacteristicProperties = GattCharacteristicProperties.Write, WriteProtectionLevel = GattProtectionLevel.Plain });
            if (writable.Error != BluetoothError.Success || writable.Characteristic is null) throw new InvalidOperationException("Windows 未允许创建控制特征：" + writable.Error);
            var notifiable = await created.Service.CreateCharacteristicAsync(NotifyId, new GattLocalCharacteristicParameters { CharacteristicProperties = GattCharacteristicProperties.Notify, ReadProtectionLevel = GattProtectionLevel.Plain });
            if (notifiable.Error != BluetoothError.Success || notifiable.Characteristic is null) throw new InvalidOperationException("Windows 未允许创建通知特征：" + notifiable.Error);
            provider = created; write = writable.Characteristic; notify = notifiable.Characteristic;
            write.WriteRequested += WriteRequested; notify.SubscribedClientsChanged += SubscriptionsChanged; provider.AdvertisementStatusChanged += AdvertisingChanged;
        }
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this); protocol.Stop(); advertising.Start();
            try { provider.StartAdvertising(new GattServiceProviderAdvertisingParameters { IsConnectable = true, IsDiscoverable = true }); }
            catch { advertising.Stop(); throw; }
        }
        Message("已请求发布可连接 GATT 服务；广播名称由 Windows 管理，不是已确认的 XMCTD_PC。新配对窗口保持关闭。");
    }
    void AdvertisingChanged(GattServiceProvider sender, GattServiceProviderAdvertisementStatusChangedEventArgs args)
    {
        bool started = false, stopLateAdvertisement = false;
        lock (gate)
        {
            if (args.Status == GattServiceProviderAdvertisementStatus.Started)
            {
                // A transient Aborted can precede Started on this adapter. It must not erase Start intent.
                if (!disposed && advertising.Desired) started = advertising.Started();
                else { advertising.Stop(); protocol.Stop(); stopLateAdvertisement = true; }
            }
            else if (args.Status is GattServiceProviderAdvertisementStatus.Aborted or GattServiceProviderAdvertisementStatus.Stopped)
            {
                advertising.Unavailable(); protocol.Stop();
            }
        }
        Message("Windows 广播状态：" + args.Status + "；系统结果：" + args.Error + "。这不等于米家已发现或绑定。");
        if (stopLateAdvertisement)
        {
            // A late OS callback after the user's Stop cannot restore running state or pairing authorization.
            Message("收到停止后的迟到 Started，已再次请求停止；未恢复配对窗口。");
            try { sender.StopAdvertising(); } catch (Exception ex) { Message(SafeError(ex)); }
            return;
        }
        if (started) AdvertisingStarted?.Invoke();
    }
    public void Stop()
    {
        lock (gate)
        {
            advertising.Stop(); protocol.Stop();
            try { provider?.StopAdvertising(); } catch (Exception ex) { Message(SafeError(ex)); }
        }
        Message("已停止广播并撤销当前连接的实验控制授权；没有更改任何家电。");
    }
    public void OpenWindow()
    {
        lock (gate) { if (!advertising.Running) { Message("请先开始 GATT 广播，再开放配对窗口。"); return; } protocol.OpenWindow(); }
        Message("本机已开放并确认 60 秒配对窗口；只接纳首个新客户端，最多登记一个。");
    }
    public void Forget()
    {
        lock (gate) protocol.Forget(); Message("已从本机清除登记客户端；新配对窗口已关闭。");
    }
    void Track(GattSession session)
    {
        string id = session.DeviceId.Id;
        lock (gate)
        {
            if (sessions.ContainsKey(id)) return;
            sessions.Add(id, session); session.SessionStatusChanged += SessionChanged;
        }
        Message("观察到一个 BLE 连接（连接标识隐藏）。");
    }
    void SessionChanged(GattSession sender, GattSessionStatusChangedEventArgs args)
    {
        Message("BLE 连接状态：" + args.Status + "。");
        if (args.Status == GattSessionStatus.Closed)
        {
            lock (gate) { protocol.Disconnect(sender.DeviceId.Id); sessions.Remove(sender.DeviceId.Id); sender.SessionStatusChanged -= SessionChanged; }
        }
    }
    void SubscriptionsChanged(GattLocalCharacteristic sender, object args)
    {
        foreach (var client in sender.SubscribedClients) Track(client.Session);
        Message("通知订阅数量：" + sender.SubscribedClients.Count + "（标识隐藏）。");
    }
    async void WriteRequested(GattLocalCharacteristic sender, GattWriteRequestedEventArgs args)
    {
        var deferral = args.GetDeferral();
        try
        {
            var request = await args.GetRequestAsync(); if (request is null) { Message("写入请求在读取前已失效。"); return; }
            Track(args.Session);
            if (request.Value.Length != 18)
            {
                if (request.Option == GattWriteOption.WriteWithResponse) request.RespondWithProtocolError(0x0d);
                Message("unsupported：写入长度不是 18 字节，未记录其内容。"); return;
            }
            byte[] bytes = new byte[18]; using (var reader = DataReader.FromBuffer(request.Value)) reader.ReadBytes(bytes);
            LabReply result;
            lock (gate) result = !advertising.Running || disposed ? new("服务已停止，拒绝写入。") : protocol.Process(args.Session.DeviceId.Id, bytes);
            if (request.Option == GattWriteOption.WriteWithResponse) request.Respond();
            Message($"收到命令 0x{bytes[1]:X2}（内容与客户端标识隐藏）。" + result.Message);
            if (result.Notification is not null) await NotifyAsync(args.Session.DeviceId.Id, result.Notification);
            if (result.FollowupNotification is not null) await NotifyAsync(args.Session.DeviceId.Id, result.FollowupNotification);
            if (result.SafeAction is not null) { lock (gate) { if (advertising.Running && !disposed) SafeAction?.Invoke(result.SafeAction); } }
        }
        catch (Exception ex) { Message(SafeError(ex)); }
        finally { deferral.Complete(); }
    }
    async Task NotifyAsync(string sessionId, byte[] data)
    {
        var characteristic = notify; if (characteristic is null) return;
        var target = characteristic.SubscribedClients.FirstOrDefault(c => c.Session.DeviceId.Id == sessionId);
        if (target is null) { Message("客户端尚未订阅通知；实验响应无法送达，不能据此认定配对成功。"); return; }
        using var writer = new DataWriter(); writer.WriteBytes(data);
        var result = await characteristic.NotifyValueAsync(writer.DetachBuffer(), target);
        Message("实验通知发送结果：" + result.Status + "（仅针对请求连接）。");
    }
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return; Stop(); disposed = true;
            if (write is not null) write.WriteRequested -= WriteRequested;
            if (notify is not null) notify.SubscribedClientsChanged -= SubscriptionsChanged;
            if (provider is not null) provider.AdvertisementStatusChanged -= AdvertisingChanged;
            foreach (var session in sessions.Values) session.SessionStatusChanged -= SessionChanged;
            sessions.Clear();
        }
    }
}
