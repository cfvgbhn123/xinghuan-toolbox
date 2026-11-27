using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OrbitToolbox;

internal sealed class MiioLanException(string message) : Exception(message);
internal sealed record MiioLanDevice(string Ip, string Model, string Token)
{
    internal IPAddress Validate(bool requireSupported = false)
    {
        if (!IPAddress.TryParse(Ip, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork || Ip != ip.ToString())
            throw new MiioLanException("请填写设备的完整局域网 IPv4 地址。");
        byte[] b = ip.GetAddressBytes();
        bool local = b[0] is 10 or 127 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
        if (!local) throw new MiioLanException("此入口只支持家庭局域网或本机测试地址。");
        if (string.IsNullOrEmpty(Model) || Model.Length > 128 || !Regex.IsMatch(Model, @"\A[a-z0-9_]+(?:\.[a-z0-9_]+)+\z", RegexOptions.CultureInvariant))
            throw new MiioLanException("设备型号格式不正确。");
        if (requireSupported && Model != "zhimi.airpurifier.m2") throw new MiioLanException("此直连接口目前只支持已适配的 zhimi.airpurifier.m2 净化器。");
        if (Token is null || Token.Length != 32 || !Token.All(Uri.IsHexDigit) || Token.All(c => c == '0') || Token.All(c => c is 'f' or 'F'))
            throw new MiioLanException("设备 Token 必须是有效的 32 位十六进制密钥。");
        return ip;
    }
    public override string ToString() => Ip + " · " + Model + "（Token 已隐藏）";
}
internal sealed record MiioLanInfo(string Model, string Firmware, string Hardware, string Mac);
internal sealed record PurifierStatus(bool Power, string Mode, int? Aqi, int? Humidity, double? Temperature, int? FilterLife, int? FavoriteLevel);

internal sealed class MiioLanStore
{
    const int MaxBytes = 512 * 1024;
    static readonly object Gate = new();
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("OrbitToolbox:MiioLan:v1");
    readonly string directory;
    readonly string file;
    public MiioLanStore(string folder) { directory = Path.Combine(Path.GetFullPath(folder), "miio-lan"); file = Path.Combine(directory, "devices.dpapi"); }
    public List<MiioLanDevice> Load()
    {
        lock (Gate)
        {
            byte[]? plain = null;
            try
            {
                if (!File.Exists(file)) return [];
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (stream.Length is <= 0 or > MaxBytes) throw new MiioLanException("局域网设备配置已损坏，请重新添加设备。");
                byte[] encrypted = new byte[(int)stream.Length]; stream.ReadExactly(encrypted);
                plain = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
                if (plain.Length > MaxBytes / 2) throw new MiioLanException("局域网设备配置过大。");
                var devices = JsonSerializer.Deserialize<List<MiioLanDevice>>(plain) ?? throw new JsonException();
                ValidateList(devices); return devices;
            }
            catch (MiioLanException) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException or NotSupportedException)
            { throw new MiioLanException("无法解密局域网设备配置；请使用保存配置的 Windows 账号，或重新添加设备。"); }
            finally { if (plain is not null) CryptographicOperations.ZeroMemory(plain); }
        }
    }
    static void ValidateList(List<MiioLanDevice> devices)
    {
        if (devices.Count > 128) throw new MiioLanException("保存的局域网设备数量超过限制。");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var device in devices)
        {
            if (device is null) throw new MiioLanException("局域网设备配置已损坏。");
            device.Validate(); if (!seen.Add(device.Ip)) throw new MiioLanException("同一设备地址不能重复保存。");
        }
    }
    // Changing a router-assigned address is a local atomic edit; retain the selected device's secret.
    public MiioLanDevice UpdateAddress(string oldIp, string newIp)
    {
        lock (Gate)
        {
            var devices = Load();
            var original = devices.SingleOrDefault(device => device.Ip == oldIp)
                ?? throw new MiioLanException("所选设备已不在本机配置中，请重新选择。");
            var updated = original with { Ip = newIp };
            updated.Validate();
            if (devices.Any(device => device.Ip == newIp && device.Ip != oldIp))
                throw new MiioLanException("新 IP 已用于另一条本机设备配置，请先核对设备地址。");
            if (newIp == oldIp) return original;
            var next = devices.Select(device => device.Ip == oldIp ? updated : device).ToList();
            Save(next);
            return updated;
        }
    }
    public void Save(List<MiioLanDevice> devices)
    {
        ValidateList(devices); byte[] plain = JsonSerializer.SerializeToUtf8Bytes(devices); string? temporary = null;
        try
        {
            if (plain.Length > MaxBytes / 2) throw new MiioLanException("局域网设备配置过大。");
            byte[] encrypted = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
            lock (Gate)
            {
                Directory.CreateDirectory(directory); temporary = Path.Combine(directory, ".devices-" + Guid.NewGuid().ToString("N") + ".tmp");
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { stream.Write(encrypted); stream.Flush(true); }
                File.Move(temporary, file, true); temporary = null;
            }
        }
        catch (MiioLanException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or NotSupportedException)
        { throw new MiioLanException("无法保存局域网设备配置，请检查本机文件权限。"); }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
            if (temporary is not null) try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}

// Independently implemented from the published miIO packet layout and device property names.
// No discovery broadcast, token extraction, arbitrary RPC, reset, Wi-Fi configuration or firmware API is exposed.
internal sealed class MiioLanClient : IDisposable
{
    readonly IPEndPoint endpoint;
    readonly byte[] token;
    readonly byte[] key;
    readonly byte[] iv;
    readonly SemaphoreSlim gate = new(1, 1);
    readonly CancellationTokenSource lifetime = new();
    readonly CancellationToken stopped;
    readonly int timeoutMilliseconds;
    uint? authenticatedDid;
    int nextId = RandomNumberGenerator.GetInt32(1, int.MaxValue / 2);
    int disposed;
    bool verified;
    public MiioLanClient(MiioLanDevice device) : this(device, 54321, 3000) { }
    // A nonstandard port is available only for an in-process loopback simulator.
    internal MiioLanClient(MiioLanDevice device, int simulatorPort, int timeoutMilliseconds)
    {
        var ip = device.Validate(true);
        if (simulatorPort != 54321 && !IPAddress.IsLoopback(ip)) throw new MiioLanException("测试端口只能用于本机回环地址。");
        if (simulatorPort is <= 0 or > 65535 || timeoutMilliseconds is < 100 or > 3000) throw new MiioLanException("局域网连接参数无效。");
        endpoint = new(ip, simulatorPort); this.timeoutMilliseconds = timeoutMilliseconds;
        token = Convert.FromHexString(device.Token); key = MD5.HashData(token); iv = MD5.HashData(key.Concat(token).ToArray()); stopped = lifetime.Token;
    }
    public async Task<MiioLanInfo> InfoAsync(CancellationToken ct = default)
    {
        var result = await SendAsync("miIO.info", [], ct).ConfigureAwait(false);
        if (result.ValueKind != JsonValueKind.Object) throw BadResponse();
        string Field(string name) => result.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        var info = new MiioLanInfo(Field("model"), Field("fw_ver"), Field("hw_ver"), Field("mac"));
        if (info.Model != "zhimi.airpurifier.m2") { verified = false; throw new MiioLanException("实际设备型号与已适配净化器不符，已停止控制。"); }
        verified = true; return info;
    }
    async Task EnsureVerified(CancellationToken ct) { if (!verified) _ = await InfoAsync(ct).ConfigureAwait(false); }
    public async Task<PurifierStatus> ReadPurifierAsync(CancellationToken ct = default)
    {
        await EnsureVerified(ct).ConfigureAwait(false);
        var result = await SendAsync("get_prop", ["power", "mode", "aqi", "humidity", "temp_dec", "filter1_life", "favorite_level"], ct).ConfigureAwait(false);
        if (result.ValueKind != JsonValueKind.Array || result.GetArrayLength() != 7) throw BadResponse();
        var items = result.EnumerateArray().ToArray();
        if (items[0].ValueKind != JsonValueKind.String || items[0].GetString() is not ("on" or "off") || items[1].ValueKind != JsonValueKind.String) throw BadResponse();
        int? Integer(int i, int min, int max) => items[i].ValueKind == JsonValueKind.Number && items[i].TryGetInt32(out int n) && n >= min && n <= max ? n : null;
        int? temp = Integer(4, -500, 1000);
        return new(items[0].GetString() == "on", items[1].GetString() ?? "", Integer(2, 0, 100000), Integer(3, 0, 100), temp is null ? null : temp / 10.0, Integer(5, 0, 100), Integer(6, 0, 17));
    }
    public async Task SetPowerAsync(bool power, CancellationToken ct = default) { await EnsureVerified(ct).ConfigureAwait(false); await SetAsync("set_power", [power ? "on" : "off"], ct).ConfigureAwait(false); }
    public async Task SetModeAsync(string mode, CancellationToken ct = default)
    {
        if (mode is not ("auto" or "silent" or "favorite")) throw new MiioLanException("仅支持自动、睡眠和自定义模式。");
        await EnsureVerified(ct).ConfigureAwait(false); await SetAsync("set_mode", [mode], ct).ConfigureAwait(false);
    }
    public async Task SetFavoriteLevelAsync(int level, CancellationToken ct = default)
    {
        // This first adapter deliberately exposes the requested conservative 0..16 range.
        if (level is < 0 or > 16) throw new MiioLanException("自定义风量必须在 0 到 16 之间。");
        await EnsureVerified(ct).ConfigureAwait(false); await SetAsync("set_level_favorite", [level], ct).ConfigureAwait(false);
    }
    async Task SetAsync(string method, object?[] parameters, CancellationToken ct)
    {
        var result = await SendAsync(method, parameters, ct).ConfigureAwait(false);
        if (result.ValueKind != JsonValueKind.Array || result.GetArrayLength() != 1 || result[0].ValueKind != JsonValueKind.String || result[0].GetString() != "ok")
            throw new MiioLanException("净化器未确认操作成功，请刷新状态后检查。");
    }
    async Task<JsonElement> SendAsync(string method, object?[] parameters, CancellationToken ct)
    {
        if (Volatile.Read(ref disposed) != 0) throw new ObjectDisposedException(nameof(MiioLanClient));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct, stopped); timeout.CancelAfter(timeoutMilliseconds);
        bool entered = false;
        try
        {
            await gate.WaitAsync(timeout.Token).ConfigureAwait(false); entered = true;
            using var udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
            udp.EnableBroadcast = false;
            byte[] hello = Enumerable.Repeat((byte)255, 32).ToArray(); hello[0] = 0x21; hello[1] = 0x31; hello[2] = 0; hello[3] = 32;
            await udp.SendAsync(hello, endpoint, timeout.Token).ConfigureAwait(false);
            byte[] handshake = await ReceiveAsync(udp, timeout.Token).ConfigureAwait(false);
            ValidateHeader(handshake, true);
            uint did = BinaryPrimitives.ReadUInt32BigEndian(handshake.AsSpan(8));
            uint stamp = BinaryPrimitives.ReadUInt32BigEndian(handshake.AsSpan(12));
            if (did is 0 or uint.MaxValue || stamp is 0 or uint.MaxValue || authenticatedDid is {} known && did != known) throw BadResponse();
            int id = Interlocked.Increment(ref nextId);
            byte[] json = JsonSerializer.SerializeToUtf8Bytes(new { id, method, @params = parameters });
            byte[] clear = new byte[json.Length + 1]; json.CopyTo(clear, 0);
            byte[] encrypted;
            using (var aes = Aes.Create()) { aes.Key = key; aes.IV = iv; aes.Mode = CipherMode.CBC; aes.Padding = PaddingMode.PKCS7; encrypted = aes.EncryptCbc(clear, iv, PaddingMode.PKCS7); }
            CryptographicOperations.ZeroMemory(clear);
            byte[] packet = new byte[32 + encrypted.Length]; packet[0] = 0x21; packet[1] = 0x31;
            BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2), (ushort)packet.Length); BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(8), did); BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(12), stamp);
            encrypted.CopyTo(packet, 32); Checksum(packet).CopyTo(packet, 16);
            await udp.SendAsync(packet, endpoint, timeout.Token).ConfigureAwait(false);
            byte[] response = await ReceiveAsync(udp, timeout.Token).ConfigureAwait(false);
            ValidateHeader(response, false);
            if (BinaryPrimitives.ReadUInt32BigEndian(response.AsSpan(8)) != did) throw BadResponse();
            uint responseStamp = BinaryPrimitives.ReadUInt32BigEndian(response.AsSpan(12));
            if (Math.Abs((long)responseStamp - stamp) > 120) throw BadResponse();
            if (!CryptographicOperations.FixedTimeEquals(response.AsSpan(16, 16), Checksum(response))) throw new MiioLanException("设备响应认证失败，请检查 Token 或重新添加设备。");
            byte[] plain;
            using (var aes = Aes.Create()) { aes.Key = key; plain = aes.DecryptCbc(response.AsSpan(32), iv, PaddingMode.PKCS7); }
            try
            {
                int end = plain.Length; while (end > 0 && plain[end - 1] == 0) end--;
                using var document = JsonDocument.Parse(plain.AsMemory(0, end), new JsonDocumentOptions { MaxDepth = 16 });
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("id", out var rid) || rid.ValueKind != JsonValueKind.Number || !rid.TryGetInt32(out int responseId) || responseId != id) throw BadResponse();
                if (root.TryGetProperty("error", out _)) throw new MiioLanException("设备拒绝了此操作，请检查设备状态及支持的功能。");
                if (!root.TryGetProperty("result", out var result)) throw BadResponse();
                authenticatedDid = did; return result.Clone();
            }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && !stopped.IsCancellationRequested) { throw new MiioLanException("净化器连接超时。设备可能已更换 IP，请先在路由器核对地址，再检查 Token 和家庭 Wi-Fi。"); }
        catch (SocketException) { throw new MiioLanException("无法连接局域网净化器，请检查网络和设备地址。"); }
        catch (CryptographicException) { throw new MiioLanException("设备响应解密失败，请检查 Token 或重新添加设备。"); }
        catch (JsonException) { throw BadResponse(); }
        finally { if (entered) gate.Release(); }
    }
    async Task<byte[]> ReceiveAsync(UdpClient udp, CancellationToken ct)
    {
        while (true)
        {
            var response = await udp.ReceiveAsync(ct).ConfigureAwait(false);
            if (response.RemoteEndPoint.Address.Equals(endpoint.Address) && response.RemoteEndPoint.Port == endpoint.Port) return response.Buffer;
        }
    }
    static void ValidateHeader(byte[] packet, bool hello)
    {
        if (packet.Length < 32 || packet.Length > 32768 || packet[0] != 0x21 || packet[1] != 0x31 || BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(2)) != packet.Length || BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(4)) != 0 || (hello ? packet.Length != 32 : packet.Length == 32 || (packet.Length - 32) % 16 != 0)) throw BadResponse();
    }
    byte[] Checksum(byte[] packet)
    {
        byte[] copy = (byte[])packet.Clone(); token.CopyTo(copy, 16); byte[] result = MD5.HashData(copy); CryptographicOperations.ZeroMemory(copy); return result;
    }
    static MiioLanException BadResponse() => new("收到无效的净化器响应，已停止此次请求。");
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        lifetime.Cancel(); lifetime.Dispose();
        // In-flight sends are canceled before secret buffers are wiped.
        CryptographicOperations.ZeroMemory(token); CryptographicOperations.ZeroMemory(key); CryptographicOperations.ZeroMemory(iv);
    }
}
