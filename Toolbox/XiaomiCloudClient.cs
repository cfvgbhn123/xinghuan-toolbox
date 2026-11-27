using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OrbitToolbox;

internal enum XiaomiCloudError { Other, Timeout, Authentication }
internal sealed class XiaomiCloudException : Exception
{
    internal XiaomiCloudError Kind { get; }
    public XiaomiCloudException(string message) : base(message) { }
    internal XiaomiCloudException(string message, XiaomiCloudError kind) : base(message) { Kind = kind; }
}
internal sealed record XiaomiCloudSession(string UserId, string CUserId, string ServiceToken, string SSecurity, string PassToken, string DeviceId, string UserAgent, string PassO)
{
    public override string ToString() => "XiaomiCloudSession（账号会话已隐藏）";
    internal void Validate()
    {
        static bool Safe(string? value, int max) => !string.IsNullOrEmpty(value) && value.Length <= max && value.All(c => c > 32 && c < 127 && c is not (';' or ','));
        if (!Safe(UserId, 32) || !UserId.All(char.IsAsciiDigit) || !Safe(CUserId, 512) || !Safe(ServiceToken, 8192) || !Safe(PassToken, 8192) || !Safe(DeviceId, 128) || !Safe(PassO, 128) || string.IsNullOrEmpty(UserAgent) || UserAgent.Length > 2048 || UserAgent.Any(c => c < 32 || c >= 127)) throw new XiaomiCloudException("保存的小米账号会话无效，请重新扫码。");
        try { int n = Convert.FromBase64String(SSecurity).Length; if (n is < 16 or > 64) throw new FormatException(); }
        catch (Exception ex) when (ex is FormatException or ArgumentNullException) { throw new XiaomiCloudException("保存的小米账号会话无效，请重新扫码。"); }
    }
}
internal sealed class XiaomiQrCode
{
    public byte[] PngBytes { get; }
    public DateTimeOffset ExpiresAt { get; }
    internal Guid Owner { get; }
    internal Uri Poll { get; }
    internal string Agent { get; }
    internal string DeviceId { get; }
    internal string PassO { get; }
    internal CookieContainer Cookies { get; }
    internal bool Completed;
    internal XiaomiQrCode(byte[] png, DateTimeOffset expires, Guid owner, Uri poll, string agent, string deviceId, string passO, CookieContainer cookies) { PngBytes = png; ExpiresAt = expires; Owner = owner; Poll = poll; Agent = agent; DeviceId = deviceId; PassO = passO; Cookies = cookies; }
    public override string ToString() => "XiaomiQrCode（二维码登录状态已隐藏）";
}
internal sealed record XiaomiCloudDevice(string Did, string Name, string Model, string SpecType, string Ip, string HomeName, bool Online, string LanToken, string Room = "")
{
    public string Home => HomeName;
    public override string ToString() => Name + " · " + Model;
}
internal sealed record XiaomiEnumValue(JsonElement Value, string Description);
internal sealed record XiaomiCloudProperty(string Key, int Siid, int Piid, string Name, string Description, string Format, string Unit, bool Readable, bool Writable, double? Min, double? Max, double? Step, List<XiaomiEnumValue> Values);
internal sealed record XiaomiDeviceSpec(string SpecType, List<XiaomiCloudProperty> Properties)
{
    internal string DeviceId { get; init; } = "";
}
internal sealed class XiaomiCloudStore
{
    static readonly object Gate = new();
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("OrbitToolbox:XiaomiCloud:v1");
    readonly string directory, file;
    public XiaomiCloudStore(string folder) { directory = Path.Combine(Path.GetFullPath(folder), "xiaomi-cloud"); file = Path.Combine(directory, "session.dpapi"); }
    public XiaomiCloudSession? Load()
    {
        lock (Gate)
        {
            byte[]? clear = null;
            try
            {
                if (!File.Exists(file)) return null;
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (stream.Length is <= 0 or > 128 * 1024) throw new InvalidDataException();
                byte[] encrypted = new byte[(int)stream.Length]; stream.ReadExactly(encrypted);
                clear = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
                if (clear.Length > 64 * 1024) throw new InvalidDataException();
                var result = JsonSerializer.Deserialize<XiaomiCloudSession>(clear) ?? throw new JsonException(); result.Validate(); return result;
            }
            catch (XiaomiCloudException) { throw; }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or CryptographicException or JsonException or NotSupportedException) { throw new XiaomiCloudException("无法解密小米账号会话，请在原 Windows 账号下使用，或清除后重新扫码。"); }
            finally { if (clear is not null) CryptographicOperations.ZeroMemory(clear); }
        }
    }
    public void Save(XiaomiCloudSession session)
    {
        session.Validate(); byte[] clear = JsonSerializer.SerializeToUtf8Bytes(session); string? temporary = null;
        try
        {
            if (clear.Length > 64 * 1024) throw new XiaomiCloudException("小米账号会话数据过大。");
            byte[] encrypted = ProtectedData.Protect(clear, Entropy, DataProtectionScope.CurrentUser);
            lock (Gate)
            {
                Directory.CreateDirectory(directory); temporary = Path.Combine(directory, ".session-" + Guid.NewGuid().ToString("N") + ".tmp");
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { stream.Write(encrypted); stream.Flush(true); }
                File.Move(temporary, file, true); temporary = null;
            }
        }
        catch (XiaomiCloudException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException) { throw new XiaomiCloudException("无法加密保存小米账号会话，请检查本机文件权限。"); }
        finally { CryptographicOperations.ZeroMemory(clear); if (temporary is not null) try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
    public void Clear() { lock (Gate) { try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new XiaomiCloudException("无法清除本机小米账号会话，请检查文件权限。"); } } }
}

// Independent .NET implementation of public protocol observations, not copied library code.
// Sources: Do1e/mijia-api (apis.py, miutils.py), Squachen/micloud protocol documentation,
// and Xiaomi's public miot-spec.org specification endpoint. No Python runtime or HA is needed.
internal sealed class XiaomiCloudClient : IDisposable
{
    const int MaxResponse = 8 * 1024 * 1024;
    static readonly Uri LoginEndpoint = new("https://account.xiaomi.com/pass/serviceLogin?_json=true&sid=mijia&_locale=zh_CN");
    static readonly HashSet<string> AuthenticationHosts = new(["account.xiaomi.com", "sts.api.io.mi.com", "sts.api.mijia.tech", "sts.mijia.tech", "api.mijia.tech"], StringComparer.OrdinalIgnoreCase);
    static readonly Regex Urn = new(@"\Aurn:miot-spec-v2:device:[a-z0-9-]+:[A-Za-z0-9]+:[a-z0-9_-]+:[0-9]+(?::[A-Za-z0-9_-]+)*\z", RegexOptions.CultureInvariant);
    static readonly UTF8Encoding StrictUtf8 = new(false, true);
    readonly HttpClient http;
    readonly Guid owner = Guid.NewGuid();
    readonly SemaphoreSlim gate = new(1, 1);
    readonly CancellationTokenSource lifetime = new();
    readonly CancellationToken stopped;
    readonly Dictionary<string, XiaomiCloudDevice> catalogue = new(StringComparer.Ordinal);
    readonly Dictionary<string, XiaomiDeviceSpec> profiles = new(StringComparer.Ordinal);
    XiaomiCloudSession? session;
    int disposed;
    public XiaomiCloudSession? Session { get => session; set { value?.Validate(); session = value; catalogue.Clear(); profiles.Clear(); } }
    public bool HasSession => session is not null;
    public XiaomiCloudClient(XiaomiCloudSession? session = null, HttpMessageHandler? handler = null)
    {
        Session = session; stopped = lifetime.Token; handler ??= new HttpClientHandler();
        if (handler is HttpClientHandler h) { h.AllowAutoRedirect = false; h.UseCookies = false; h.UseProxy = false; h.AutomaticDecompression = DecompressionMethods.None; }
        if (handler is SocketsHttpHandler s) { s.AllowAutoRedirect = false; s.UseCookies = false; s.UseProxy = false; s.AutomaticDecompression = DecompressionMethods.None; }
        http = new(handler, true) { Timeout = Timeout.InfiniteTimeSpan };
    }
    static XiaomiCloudException Bad() => new("小米服务返回的数据格式不受支持，请重试或重新扫码。");
    static XiaomiCloudException Auth() => new("小米账号授权已失效或未完成，请重新扫码。", XiaomiCloudError.Authentication);
    static string Field(JsonElement value, string name, string fallback = "") => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var item) ? item.ValueKind == JsonValueKind.String ? item.GetString() ?? fallback : item.ValueKind == JsonValueKind.Number ? item.GetRawText() : fallback : fallback;
    static bool Flag(JsonElement value, string name) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var item) && (item.ValueKind == JsonValueKind.True || item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out int n) && n == 1);
    static int Code(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) throw Bad();
        var codes = value.EnumerateObject().Where(p => p.NameEquals("code")).ToArray();
        if (codes.Length != 1 || codes[0].Value.ValueKind != JsonValueKind.Number || !codes[0].Value.TryGetInt32(out int code)) throw Bad();
        return code;
    }

    static JsonElement Parse(byte[] body)
    {
        try
        {
            string text = StrictUtf8.GetString(body); if (text.StartsWith("&&&START&&&", StringComparison.Ordinal)) text = text[11..];
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 64 }); return document.RootElement.Clone();
        }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException) { throw Bad(); }
    }
    async Task<T> Locked<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct)
    {
        if (Volatile.Read(ref disposed) != 0) throw new ObjectDisposedException(nameof(XiaomiCloudClient));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, stopped); await gate.WaitAsync(linked.Token).ConfigureAwait(false);
        try { return await work(linked.Token).ConfigureAwait(false); }
        finally { gate.Release(); }
    }
    static string RandomHex(int bytes) => Convert.ToHexString(RandomNumberGenerator.GetBytes(bytes));
    static string NewAgent(string passO)
    {
        string id = RandomHex(20);
        return "Android-15-11.0.701-Xiaomi-23046RP50C-OS2.0.212.0.VMYCNXM-" + id + "-CN-" + RandomHex(16) + "-" + RandomHex(16) + "-SmartHome-MI_APP_STORE-" + id + "|" + RandomHex(20) + "|" + passO + "-64";
    }
    static void AccountCookie(CookieContainer cookies, string name, string value) => cookies.Add(new Uri("https://account.xiaomi.com/"), new Cookie(name, value, "/") { Secure = true, HttpOnly = true });
    static Dictionary<string, string> Query(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int i = pair.IndexOf('='); string key = Uri.UnescapeDataString((i < 0 ? pair : pair[..i]).Replace('+', ' '));
            string value = i < 0 ? "" : Uri.UnescapeDataString(pair[(i + 1)..].Replace('+', ' ')); if (key.Length > 128 || value.Length > 16384 || !result.TryAdd(key, value)) throw Bad();
        }
        return result;
    }
    static string Encode(IEnumerable<KeyValuePair<string, string>> values) => string.Join("&", values.Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value)));
    // Xiaomi assigns the long-poll challenge to an official account cluster.
    // c3 and ak were observed in real unauthenticated loginUrl responses.
    static bool IsPollingUri(Uri uri) => uri.IdnHost == "account.xiaomi.com" || ((uri.IdnHost == "ak.lp.account.xiaomi.com" || Regex.IsMatch(uri.IdnHost, @"^c[0-9]{1,2}\.lp\.account\.xiaomi\.com$", RegexOptions.CultureInvariant)) && uri.AbsolutePath.StartsWith("/lp/", StringComparison.Ordinal));
    static Uri AuthUri(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || !(AuthenticationHosts.Contains(uri.IdnHost) || IsPollingUri(uri)) || address.Length > 32768) throw new XiaomiCloudException("小米登录返回了未允许的跳转地址，已停止以保护账号。");
        return uri;
    }
    public Task<XiaomiQrCode> BeginQrLoginAsync(CancellationToken ct = default) => Locked(async token =>
    {
        string passO = RandomHex(8).ToLowerInvariant(), deviceId = RandomHex(8).ToLowerInvariant(), agent = NewAgent(passO);
        var cookies = new CookieContainer(); AccountCookie(cookies, "deviceId", deviceId); AccountCookie(cookies, "pass_o", passO); AccountCookie(cookies, "uLocale", "zh_CN");
        JsonElement start = Parse(await GetAuth(LoginEndpoint, agent, cookies, token).ConfigureAwait(false));
        _ = Code(start);
        var location = AuthUri(Field(start, "location"));
        var parameters = Query(location.Query); parameters["theme"] = ""; parameters["bizDeviceType"] = ""; parameters["_hasLogo"] = "false"; parameters["_qrsize"] = "320"; parameters["_dc"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        var qrEndpoint = new Uri("https://account.xiaomi.com/longPolling/loginUrl?" + Encode(parameters));
        JsonElement qr = Parse(await GetAuth(qrEndpoint, agent, cookies, token).ConfigureAwait(false));
        if (Code(qr) != 0) throw Auth();
        Uri poll = AuthUri(Field(qr, "lp")), image = AuthUri(Field(qr, "qr"));
        if (!IsPollingUri(poll) || image.IdnHost != "account.xiaomi.com") throw Bad();
        byte[] png = await GetAuth(image, agent, cookies, token, 1024 * 1024).ConfigureAwait(false);
        byte[] signature = [137, 80, 78, 71, 13, 10, 26, 10]; if (png.Length < 24 || !png.AsSpan(0, 8).SequenceEqual(signature)) throw new XiaomiCloudException("未能取得有效的登录二维码，请重新获取。");
        int seconds = qr.TryGetProperty("timeout", out var timeout) && timeout.TryGetInt32(out int time) ? Math.Clamp(time, 30, 300) : 180;
        return new XiaomiQrCode(png, DateTimeOffset.UtcNow.AddSeconds(seconds), owner, poll, agent, deviceId, passO, cookies);
    }, ct);
    public Task<XiaomiCloudSession> WaitForLoginAsync(XiaomiQrCode qr, CancellationToken ct = default) => Locked(async token =>
    {
        if (qr.Owner != owner || qr.Completed || qr.ExpiresAt <= DateTimeOffset.UtcNow) throw new XiaomiCloudException("二维码已失效，请重新获取。");
        while (DateTimeOffset.UtcNow < qr.ExpiresAt)
        {
            JsonElement result;
            try { result = Parse(await GetAuth(qr.Poll, qr.Agent, qr.Cookies, token, MaxResponse, Math.Max(1, Math.Min(25, (int)(qr.ExpiresAt - DateTimeOffset.UtcNow).TotalSeconds))).ConfigureAwait(false)); }
            catch (XiaomiCloudException ex) when (ex.Kind == XiaomiCloudError.Timeout && !token.IsCancellationRequested) { continue; }
            if (Code(result) != 0) throw new XiaomiCloudException("小米扫码未完成或要求额外验证，请在米家确认后重新获取二维码。");
            if (Field(result, "passToken").Length == 0) { await Task.Delay(500, token).ConfigureAwait(false); continue; }
            Uri callback = AuthUri(Field(result, "location"));
            _ = await GetAuth(callback, qr.Agent, qr.Cookies, token).ConfigureAwait(false);
            string serviceToken = FindCookie(qr.Cookies, "serviceToken");
            if (serviceToken.Length == 0) throw Auth();
            var authenticated = new XiaomiCloudSession(Field(result, "userId"), Field(result, "cUserId"), serviceToken, Field(result, "ssecurity"), Field(result, "passToken"), qr.DeviceId, qr.Agent, qr.PassO);
            authenticated.Validate(); Session = authenticated; qr.Completed = true; return authenticated;
        }
        throw new XiaomiCloudException("等待扫码超时，请重新获取二维码。");
    }, ct);
    static string FindCookie(CookieContainer cookies, string name)
    {
        foreach (Cookie cookie in cookies.GetAllCookies()) if (cookie.Name.Equals(name, StringComparison.Ordinal) && !cookie.Expired) return cookie.Value;
        return "";
    }
    async Task RefreshSession(CancellationToken ct)
    {
        var old = session ?? throw Auth(); var cookies = new CookieContainer();
        foreach (var pair in new[] { ("deviceId", old.DeviceId), ("pass_o", old.PassO), ("passToken", old.PassToken), ("userId", old.UserId), ("cUserId", old.CUserId), ("uLocale", "zh_CN") }) AccountCookie(cookies, pair.Item1, pair.Item2);
        var response = Parse(await GetAuth(LoginEndpoint, old.UserAgent, cookies, ct).ConfigureAwait(false));
        if (Code(response) != 0 || Field(response, "ssecurity").Length == 0) throw Auth();
        _ = await GetAuth(AuthUri(Field(response, "location")), old.UserAgent, cookies, ct).ConfigureAwait(false);
        string credential = FindCookie(cookies, "serviceToken"); if (credential.Length == 0) throw Auth();
        var refreshed = old with { ServiceToken = credential, SSecurity = Field(response, "ssecurity") }; refreshed.Validate(); session = refreshed;
    }
    public Task<IReadOnlyList<XiaomiCloudDevice>> GetDevicesAsync(CancellationToken ct = default) => Locked<IReadOnlyList<XiaomiCloudDevice>>(async token =>
    {
        var homesResult = await Api("/v2/homeroom/gethome_merged", new { fg = true, fetch_share = true, fetch_share_dev = true, fetch_cariot = true, limit = 300, app_ver = 7, plat_form = 0 }, token).ConfigureAwait(false);
        if (homesResult.ValueKind != JsonValueKind.Object || !homesResult.TryGetProperty("homelist", out var homes) || homes.ValueKind != JsonValueKind.Array || homes.GetArrayLength() > 300) throw Bad();
        var devices = new List<XiaomiCloudDevice>(); var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var home in homes.EnumerateArray())
        {
            if (home.ValueKind != JsonValueKind.Object) continue;
            if (!long.TryParse(Field(home, "id"), out long homeId) || !long.TryParse(Field(home, "uid"), out long homeOwner)) continue;
            string homeName = Field(home, "name"); var roomNames = new Dictionary<string, string>(StringComparer.Ordinal);
            if (home.TryGetProperty("roomlist", out var rooms) && rooms.ValueKind == JsonValueKind.Array)
                foreach (var room in rooms.EnumerateArray()) if (room.TryGetProperty("dids", out var ids) && ids.ValueKind == JsonValueKind.Array) foreach (var did in ids.EnumerateArray()) { string text = did.ValueKind == JsonValueKind.String ? did.GetString() ?? "" : did.GetRawText(); roomNames[text] = Field(room, "name"); }
            string cursor = ""; var cursors = new HashSet<string>(StringComparer.Ordinal);
            for (int page = 0; page < 100; page++)
            {
                var result = await Api("/home/home_device_list", new { home_owner = homeOwner, home_id = homeId, limit = 200, start_did = cursor, get_split_device = true, support_smart_home = true, get_cariot_device = true, get_third_device = true }, token).ConfigureAwait(false);
                if (result.ValueKind != JsonValueKind.Object) throw Bad();
                if (!result.TryGetProperty("device_info", out var entries) || entries.ValueKind != JsonValueKind.Array) break;
                foreach (var entry in entries.EnumerateArray())
                {
                    if (entry.ValueKind != JsonValueKind.Object) continue;
                    string did = Field(entry, "did"); if (did.Length is 0 or > 128 || !found.Add(did)) continue;
                    string lanToken = Field(entry, "token"); if (lanToken.Length != 32 || !lanToken.All(Uri.IsHexDigit) || lanToken.All(c => c == '0') || lanToken.All(c => c is 'f' or 'F')) lanToken = "";
                    devices.Add(new(did, Field(entry, "name", did), Field(entry, "model"), Field(entry, "spec_type"), Field(entry, "localip", Field(entry, "ip")), homeName, Flag(entry, "isOnline") || Flag(entry, "is_online"), lanToken, roomNames.GetValueOrDefault(did, "")));
                    if (devices.Count > 20000) throw new XiaomiCloudException("小米账号返回的设备过多，请缩小家庭范围。");
                }
                if (!Flag(result, "has_more")) break;
                cursor = Field(result, "max_did"); if (cursor.Length == 0 || !cursors.Add(cursor) || page == 99) throw new XiaomiCloudException("设备分页没有正常结束，请稍后重试。");
            }
        }
        catalogue.Clear(); profiles.Clear(); foreach (var device in devices) catalogue[device.Did] = device; return devices;
    }, ct);
    public Task<XiaomiDeviceSpec> GetAirConditionerSpecAsync(XiaomiCloudDevice device, CancellationToken ct = default) => Locked(async token =>
    {
        CheckDevice(device);
        if (profiles.TryGetValue(device.Did, out var cached)) return cached;
        if (device.SpecType.Length > 512 || !Urn.IsMatch(device.SpecType) || device.SpecType.Split(':')[3] is not ("air-conditioner" or "air-condition-outlet")) throw new XiaomiCloudException("此设备没有可用的空调 MIoT 规格，暂不能显示控制。");
        Uri uri = new("https://miot-spec.org/miot-spec-v2/instance?type=" + Uri.EscapeDataString(device.SpecType));
        var spec = Parse(await Send(HttpMethod.Get, uri, null, "OrbitToolbox/1.4 XiaomiCloud", null, null, false, MaxResponse, 20, token).ConfigureAwait(false));
        if (spec.ValueKind != JsonValueKind.Object || !spec.TryGetProperty("services", out var services) || services.ValueKind != JsonValueKind.Array || (Field(spec, "type").Length > 0 && Field(spec, "type") != device.SpecType)) throw Bad();
        var properties = new List<XiaomiCloudProperty>(); var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var service in services.EnumerateArray())
        {
            if (service.ValueKind != JsonValueKind.Object) continue;
            string kind = Field(service, "type").Split(':').ElementAtOrDefault(3) ?? "";
            if (kind is not ("air-conditioner" or "fan-control" or "environment") || !service.TryGetProperty("iid", out var sid) || !sid.TryGetInt32(out int siid) || siid <= 0 || !service.TryGetProperty("properties", out var props) || props.ValueKind != JsonValueKind.Array) continue;
            foreach (var prop in props.EnumerateArray())
            {
                if (prop.ValueKind != JsonValueKind.Object) continue;
                string name = Field(prop, "type").Split(':').ElementAtOrDefault(3) ?? "";
                bool allowed = kind == "air-conditioner" && name is "on" or "mode" or "target-temperature" or "heater" || kind == "fan-control" && name is "fan-level" or "fan-speed" or "speed-level";
                bool readable = prop.TryGetProperty("access", out var access) && access.ValueKind == JsonValueKind.Array && access.EnumerateArray().Any(v => v.ValueKind == JsonValueKind.String && v.GetString() == "read");
                bool writable = allowed && access.ValueKind == JsonValueKind.Array && access.EnumerateArray().Any(v => v.ValueKind == JsonValueKind.String && v.GetString() == "write");
                if (!allowed && !(kind == "environment" && name is "temperature" or "relative-humidity")) continue;
                if (!prop.TryGetProperty("iid", out var pid) || !pid.TryGetInt32(out int piid) || piid <= 0) continue;
                string key = siid + "." + piid; if (!keys.Add(key)) throw Bad();
                var values = new List<XiaomiEnumValue>();
                if (prop.TryGetProperty("value-list", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() <= 256)
                    foreach (var choice in choices.EnumerateArray()) if (choice.TryGetProperty("value", out var value) && value.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False) values.Add(new(value.Clone(), Field(choice, "description", value.ToString())));
                double? min = null, max = null, step = null;
                if (prop.TryGetProperty("value-range", out var range) && range.ValueKind == JsonValueKind.Array && range.GetArrayLength() == 3 && range.EnumerateArray().All(v => v.ValueKind == JsonValueKind.Number) && range[0].TryGetDouble(out double a) && range[1].TryGetDouble(out double b) && range[2].TryGetDouble(out double c) && double.IsFinite(a) && double.IsFinite(b) && double.IsFinite(c) && a <= b && c > 0) { min = a; max = b; step = c; }
                string format = Field(prop, "format");
                if (name is "on" or "heater") writable &= format == "bool";
                else if (name == "mode") writable &= values.Count > 0;
                else writable &= values.Count > 0 || (min is not null && max is not null && step is not null);
                properties.Add(new(key, siid, piid, name, Field(prop, "description", name), format, Field(prop, "unit"), readable, writable, min, max, step, values));
            }
        }
        if (properties.Count > 128 || properties.All(p => p.Name is not ("on" or "mode" or "target-temperature"))) throw new XiaomiCloudException("空调没有提供已适配的属性，暂不能显示控制。");
        var result = new XiaomiDeviceSpec(device.SpecType, properties) { DeviceId = device.Did }; profiles[device.Did] = result; return result;
    }, ct);
    void CheckDevice(XiaomiCloudDevice device) { if (session is null || !catalogue.TryGetValue(device.Did, out var known) || known.Model != device.Model || known.SpecType != device.SpecType) throw new XiaomiCloudException("请先从当前小米账号刷新并选择设备。"); }
    void CheckSpec(XiaomiCloudDevice device, XiaomiDeviceSpec spec) { CheckDevice(device); if (!profiles.TryGetValue(device.Did, out var known) || !ReferenceEquals(known, spec) || spec.DeviceId != device.Did || spec.SpecType != device.SpecType) throw new XiaomiCloudException("空调规格已失效，请重新选择设备。"); }
    public Task<Dictionary<string, JsonElement>> ReadAirConditionerAsync(XiaomiCloudDevice device, XiaomiDeviceSpec spec, CancellationToken ct = default) => Locked(async token =>
    {
        CheckSpec(device, spec); var props = spec.Properties.Where(p => p.Readable).ToArray(); var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var batch in props.Chunk(20))
        {
            var response = await Api("/miotspec/prop/get", new { @params = batch.Select(p => new { did = device.Did, siid = p.Siid, piid = p.Piid }), datasource = 1 }, token).ConfigureAwait(false);
            if (response.ValueKind != JsonValueKind.Array) throw Bad();
            foreach (var value in response.EnumerateArray())
            {
                if (Field(value, "did") != device.Did || Code(value) != 0 || !value.TryGetProperty("value", out var item)) continue;
                string key = Field(value, "siid") + "." + Field(value, "piid"); var property = batch.FirstOrDefault(p => p.Key == key); if (property is not null && ReadValueMatches(property, item)) result[key] = item.Clone();
            }
        }
        return result;
    }, ct);
    public async Task SetAirConditionerPropertyAsync(XiaomiCloudDevice device, XiaomiDeviceSpec spec, string propertyKey, object value, CancellationToken ct = default)
    {
        await Locked(async token =>
        {
            CheckSpec(device, spec); var prop = spec.Properties.SingleOrDefault(p => p.Key == propertyKey);
            if (prop is null || !prop.Writable) throw new XiaomiCloudException("此空调属性没有开放写入权限。");
            JsonElement selected;
            try { selected = JsonSerializer.SerializeToElement(value); } catch { throw new XiaomiCloudException("空调设置值无效。"); }
            ValidateValue(prop, selected);
            var response = await Api("/miotspec/prop/set", new { @params = new[] { new { did = device.Did, siid = prop.Siid, piid = prop.Piid, value = selected } } }, token).ConfigureAwait(false);
            if (response.ValueKind != JsonValueKind.Array || response.GetArrayLength() != 1 || response[0].ValueKind != JsonValueKind.Object || !response[0].TryGetProperty("code", out var confirmedCode) || confirmedCode.ValueKind != JsonValueKind.Number || Field(response[0], "did") != device.Did || Field(response[0], "siid") != prop.Siid.ToString() || Field(response[0], "piid") != prop.Piid.ToString()) throw Bad();
            int code = Code(response[0]); if (code == 1) throw new XiaomiCloudException("网关已接收设置，但尚未确认执行；请刷新空调状态。");
            if (code != 0) throw new XiaomiCloudException("空调未接受此设置，请刷新状态并检查实际支持的功能。");
            return true;
        }, ct).ConfigureAwait(false);
    }
    static bool ReadValueMatches(XiaomiCloudProperty property, JsonElement value)
    {
        if (property.Format == "bool") return value.ValueKind is JsonValueKind.True or JsonValueKind.False;
        if (property.Format == "string") return value.ValueKind == JsonValueKind.String && (value.GetString()?.Length ?? 0) <= 1024;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out double number) || !double.IsFinite(number)) return false;
        if (property.Format.StartsWith("uint", StringComparison.Ordinal)) return number >= 0 && number == Math.Truncate(number);
        if (property.Format.StartsWith("int", StringComparison.Ordinal)) return number == Math.Truncate(number);
        return property.Format is "float" or "double";
    }
    static void ValidateValue(XiaomiCloudProperty property, JsonElement value)
    {
        bool valid = property.Format == "bool" ? value.ValueKind is JsonValueKind.True or JsonValueKind.False : property.Format == "string" ? value.ValueKind == JsonValueKind.String : value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double numericValue) && double.IsFinite(numericValue) && ((!property.Format.StartsWith("int", StringComparison.Ordinal) && !property.Format.StartsWith("uint", StringComparison.Ordinal)) || numericValue == Math.Truncate(numericValue));
        if (valid && property.Values.Count > 0) valid = property.Values.Any(c => Equal(c.Value, value));
        if (valid && value.ValueKind == JsonValueKind.Number)
        {
            double n = value.GetDouble(); if (property.Min is {} min && n < min || property.Max is {} max && n > max) valid = false;
            if (valid && property.Min is {} start && property.Step is {} step) { double ticks = (n - start) / step; if (Math.Abs(ticks - Math.Round(ticks)) > 1e-6) valid = false; }
        }
        if (!valid) throw new XiaomiCloudException("设置值不符合该空调规格的类型、范围、步长或选项。");
    }
    static bool Equal(JsonElement a, JsonElement b) => a.ValueKind == JsonValueKind.Number && b.ValueKind == JsonValueKind.Number ? a.TryGetDecimal(out decimal x) && b.TryGetDecimal(out decimal y) && x == y : a.ValueKind == b.ValueKind && a.GetRawText() == b.GetRawText();
    async Task<JsonElement> Api(string path, object data, CancellationToken ct)
    {
        try { return await ApiOnce(path, data, ct).ConfigureAwait(false); }
        catch (XiaomiCloudException ex) when (ex.Kind == XiaomiCloudError.Authentication && session is not null)
        {
            await RefreshSession(ct).ConfigureAwait(false); return await ApiOnce(path, data, ct).ConfigureAwait(false);
        }
    }
    async Task<JsonElement> ApiOnce(string path, object data, CancellationToken ct)
    {
        var active = session ?? throw Auth(); active.Validate(); byte[] nonce = RandomNumberGenerator.GetBytes(12); BinaryPrimitives.WriteUInt32BigEndian(nonce.AsSpan(8), (uint)(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 60000));
        byte[] secret = Convert.FromBase64String(active.SSecurity), signed = SHA256.HashData(secret.Concat(nonce).ToArray()); CryptographicOperations.ZeroMemory(secret);
        try
        {
            string signedText = Convert.ToBase64String(signed); var parameters = new List<KeyValuePair<string, string>> { new("data", JsonSerializer.Serialize(data)) };
            parameters.Add(new("rc4_hash__", Signature(path, signedText, parameters)));
            for (int i = 0; i < parameters.Count; i++) parameters[i] = new(parameters[i].Key, Convert.ToBase64String(Rc4(signed, Encoding.UTF8.GetBytes(parameters[i].Value))));
            parameters.Add(new("signature", Signature(path, signedText, parameters))); parameters.Add(new("ssecurity", active.SSecurity)); parameters.Add(new("_nonce", Convert.ToBase64String(nonce)));
            using var content = new FormUrlEncodedContent(parameters); byte[] form = await content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            byte[] response = await Send(HttpMethod.Post, new Uri("https://api.mijia.tech/app" + path), form, active.UserAgent, null, active, false, MaxResponse, 20, ct).ConfigureAwait(false);
            JsonElement root;
            try { root = Parse(response); }
            catch (XiaomiCloudException)
            {
                byte[] cipher; try { cipher = Convert.FromBase64String(StrictUtf8.GetString(response)); } catch { throw Bad(); }
                byte[] decrypted = Rc4(signed, cipher);
                try { root = Parse(Inflate(decrypted)); } finally { CryptographicOperations.ZeroMemory(decrypted); }
            }
            if (root.ValueKind != JsonValueKind.Object) throw Bad();
            int code = Code(root); if (code is 3 or 401) throw Auth(); if (code != 0) throw new XiaomiCloudException("小米服务未接受此请求，请检查账号权限、设备在线状态和地区。");
            if (!root.TryGetProperty("result", out var result)) throw Bad(); return result.Clone();
        }
        finally { CryptographicOperations.ZeroMemory(signed); }
    }
    static string Signature(string path, string signed, IEnumerable<KeyValuePair<string, string>> parameters) => Convert.ToBase64String(SHA1.HashData(Encoding.UTF8.GetBytes("POST&" + path + "&" + string.Join("&", parameters.Select(p => p.Key + "=" + p.Value)) + "&" + signed)));
    internal static byte[] Rc4(byte[] key, byte[] input)
    {
        byte[] state = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray(); int j = 0;
        for (int i = 0; i < 256; i++) { j = (j + state[i] + key[i % key.Length]) & 255; (state[i], state[j]) = (state[j], state[i]); }
        byte[] output = new byte[input.Length]; int a = 0; j = 0;
        for (int position = -1024; position < input.Length; position++) { a = (a + 1) & 255; j = (j + state[a]) & 255; (state[a], state[j]) = (state[j], state[a]); byte stream = state[(state[a] + state[j]) & 255]; if (position >= 0) output[position] = (byte)(input[position] ^ stream); }
        CryptographicOperations.ZeroMemory(state); return output;
    }
    static byte[] Inflate(byte[] data)
    {
        if (data.Length < 2 || data[0] != 0x1f || data[1] != 0x8b) return data;
        try { using var input = new MemoryStream(data); using var zip = new GZipStream(input, CompressionMode.Decompress); using var output = new MemoryStream(); byte[] block = new byte[8192]; int n; while ((n = zip.Read(block)) > 0) { if (output.Length + n > MaxResponse) throw Bad(); output.Write(block, 0, n); } return output.ToArray(); }
        catch (InvalidDataException) { throw Bad(); }
    }
    Task<byte[]> GetAuth(Uri uri, string agent, CookieContainer cookies, CancellationToken ct, int limit = MaxResponse, int timeout = 20) => Send(HttpMethod.Get, AuthUri(uri.AbsoluteUri), null, agent, cookies, null, true, limit, timeout, ct);
    static void CheckDestination(Uri uri, bool auth, XiaomiCloudSession? api)
    {
        if (uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo.Length > 0 || uri.Fragment.Length > 0) throw new XiaomiCloudException("已阻止不安全的小米服务地址。");
        if (api is not null) { if (uri.IdnHost != "api.mijia.tech" || !uri.AbsolutePath.StartsWith("/app/", StringComparison.Ordinal)) throw new XiaomiCloudException("已阻止向其它站点发送小米会话。"); }
        else if (auth) { _ = AuthUri(uri.AbsoluteUri); }
        else if (uri.IdnHost != "miot-spec.org" || uri.AbsolutePath != "/miot-spec-v2/instance") throw new XiaomiCloudException("已阻止未知的设备规格来源。");
    }
    async Task<byte[]> Send(HttpMethod method, Uri uri, byte[]? data, string agent, CookieContainer? cookies, XiaomiCloudSession? api, bool followAuthRedirects, int limit, int seconds, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct, stopped); timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
        try
        {
            for (int redirects = 0; redirects < 5; redirects++)
            {
                CheckDestination(uri, cookies is not null, api);
                using var request = new HttpRequestMessage(method, uri); request.Headers.TryAddWithoutValidation("User-Agent", agent); request.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
                if (cookies is not null) { string header = cookies.GetCookieHeader(uri); if (header.Length > 0) request.Headers.TryAddWithoutValidation("Cookie", header); }
                if (api is not null)
                {
                    request.Headers.TryAddWithoutValidation("Cookie", "cUserId=" + api.CUserId + ";yetAnotherServiceToken=" + api.ServiceToken + ";serviceToken=" + api.ServiceToken + ";timezone_id=Asia/Shanghai;timezone=GMT+08:00;is_daylight=0;dst_offset=0;channel=MI_APP_STORE;countryCode=CN;PassportDeviceId=" + api.DeviceId + ";locale=zh_CN");
                    request.Headers.TryAddWithoutValidation("miot-accept-encoding", "GZIP"); request.Headers.TryAddWithoutValidation("miot-encrypt-algorithm", "ENCRYPT-RC4"); request.Headers.TryAddWithoutValidation("x-xiaomi-protocal-flag-cli", "PROTOCAL-HTTP2");
                }
                if (data is not null) { request.Content = new ByteArrayContent(data); request.Content.Headers.ContentType = new("application/x-www-form-urlencoded"); }
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                if (cookies is not null && response.Headers.TryGetValues("Set-Cookie", out var set))
                    foreach (string header in set) { if (header.Length > 16384) throw Bad(); try { cookies.SetCookies(uri, header); } catch (CookieException) { throw new XiaomiCloudException("小米登录返回了不匹配的 Cookie 域，已停止。"); } }
                if ((int)response.StatusCode is >= 300 and < 400)
                {
                    if (!followAuthRedirects || method != HttpMethod.Get || response.Headers.Location is null) throw new XiaomiCloudException("小米接口发生未允许的跳转，已停止以保护账号。");
                    uri = AuthUri(new Uri(uri, response.Headers.Location).AbsoluteUri); continue;
                }
                if (response.StatusCode == HttpStatusCode.Unauthorized) throw Auth();
                if (response.StatusCode == HttpStatusCode.Forbidden) throw new XiaomiCloudException("小米账号没有访问此资源的权限，请检查家庭和地区。");
                if (!response.IsSuccessStatusCode) throw new XiaomiCloudException("小米服务暂时不可用，请稍后重试。");
                if (response.Content.Headers.ContentLength is {} length && length > limit) throw new XiaomiCloudException("小米服务返回的数据超过限制。");
                using var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false); using var output = new MemoryStream(); byte[] buffer = new byte[8192]; int read;
                while ((read = await input.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) > 0) { if (output.Length + read > limit) throw new XiaomiCloudException("小米服务返回的数据超过限制。"); output.Write(buffer, 0, read); }
                byte[] bytes = output.ToArray();
                if (response.Content.Headers.ContentEncoding.Any(e => e.Equals("gzip", StringComparison.OrdinalIgnoreCase))) { bytes = Inflate(bytes); if (bytes.Length > limit) throw new XiaomiCloudException("小米服务返回的数据超过限制。"); }
                return bytes;
            }
            throw new XiaomiCloudException("小米登录跳转过多，请重新扫码。");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && !stopped.IsCancellationRequested) { throw new XiaomiCloudException("连接小米服务超时，请检查网络后重试。", XiaomiCloudError.Timeout); }
        catch (HttpRequestException) { throw new XiaomiCloudException("无法连接小米服务，请检查网络、代理设置和服务器证书。"); }
        catch (IOException) { throw new XiaomiCloudException("读取小米服务数据失败，请稍后重试。"); }
    }
    public void Dispose() { if (Interlocked.Exchange(ref disposed, 1) != 0) return; lifetime.Cancel(); lifetime.Dispose(); http.Dispose(); session = null; catalogue.Clear(); profiles.Clear(); }
}
