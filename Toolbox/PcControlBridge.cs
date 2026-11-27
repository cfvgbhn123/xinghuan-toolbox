using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OrbitToolbox;

// Opt-in LAN endpoint for Home Assistant. This is not a Xiaomi/Mijia device implementation.
internal sealed class PcControlBridge : IDisposable
{
    public const int DefaultPort = 18971;
    internal const int MaxHeaderBytes = 8192;
    internal const int MaxBodyBytes = 2048;
    static readonly HashSet<string> Actions = new(StringComparer.Ordinal)
        { "show_toolbox", "lock", "volume_up", "volume_down", "mute", "play_pause" };
    readonly Action<string> dispatch;
    readonly byte[] tokenHash;
    readonly object gate = new();
    readonly ConcurrentDictionary<TcpClient, byte> clients = new();
    readonly SemaphoreSlim slots = new(8, 8);
    TcpListener? listener;
    CancellationTokenSource? cancellation;
    bool disposed;
    public IPAddress Address { get; }
    public int Port { get; private set; }
    public string Token { get; }
    public bool IsRunning { get { lock (gate) return listener != null; } }

    public PcControlBridge(IPAddress address, int port, Action<string> dispatch, string? token = null)
    {
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(dispatch);
        if (address.AddressFamily != AddressFamily.InterNetwork || address.Equals(IPAddress.Any)
            || address.Equals(IPAddress.Broadcast) || !IsLocalAddress(address))
            throw new ArgumentException("请选择本机的 IPv4 地址。", nameof(address));
        if (port < 0 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        Address = address; Port = port; this.dispatch = dispatch;
        Token = token ?? CreateToken();
        if (!IsValidToken(Token)) throw new ArgumentException("电脑控制密钥必须为 256 位随机十六进制密钥。", nameof(token));
        tokenHash = SHA256.HashData(Encoding.ASCII.GetBytes(Token));
    }
    internal static string CreateToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
    internal static bool IsValidToken(string token) => token.Length == 64 && token.All(c => char.IsAsciiHexDigit(c));
    static bool IsLocalAddress(IPAddress address) => IPAddress.IsLoopback(address)
        || NetworkInterface.GetAllNetworkInterfaces().Any(n => n.GetIPProperties().UnicastAddresses.Any(a => a.Address.Equals(address)));
    public void Start()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (listener != null) return;
            var next = new TcpListener(Address, Port);
            next.Server.ExclusiveAddressUse = true;
            next.Start(8);
            Port = ((IPEndPoint)next.LocalEndpoint).Port;
            cancellation = new CancellationTokenSource(); listener = next;
            _ = AcceptAsync(next, cancellation.Token);
        }
    }
    public void Stop()
    {
        lock (gate)
        {
            cancellation?.Cancel(); cancellation?.Dispose(); cancellation = null;
            listener?.Stop(); listener = null;
            foreach (var client in clients.Keys) client.Dispose();
        }
    }
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            Stop();
        }
        // Active handlers own their slot until their finally block. Do not dispose slots here.
    }
    async Task AcceptAsync(TcpListener server, CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var client = await server.AcceptTcpClientAsync(stop).ConfigureAwait(false);
                if (!slots.Wait(0)) { client.Dispose(); continue; }
                lock (gate)
                {
                    if (stop.IsCancellationRequested) { client.Dispose(); slots.Release(); break; }
                    clients.TryAdd(client, 0);
                }
                _ = HandleAsync(client, stop);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException) { }
    }
    async Task HandleAsync(TcpClient client, CancellationToken stop)
    {
        using (client)
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop))
        {
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                client.NoDelay = true;
                var stream = client.GetStream();
                await ProcessAsync(stream, deadline.Token, stop).ConfigureAwait(false);
            }
            catch (ProtocolError ex)
            {
                try { await RespondAsync(client.GetStream(), ex.Status, new { error = ex.Code }, deadline.Token).ConfigureAwait(false); }
                catch (Exception io) when (io is IOException or SocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException) { }
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException) { }
            finally
            {
                // Half-close the response, then discard only already buffered input. This avoids
                // resetting normal rejected requests that arrived with an unread body.
                try
                {
                    client.Client.Shutdown(SocketShutdown.Send);
                    var stream = client.GetStream(); byte[] pending = new byte[1024]; int remaining = MaxHeaderBytes + MaxBodyBytes;
                    while (remaining > 0 && stream.DataAvailable)
                    { int read = stream.Read(pending, 0, Math.Min(pending.Length, remaining)); if (read == 0) break; remaining -= read; }
                }
                catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or InvalidOperationException) { }
                clients.TryRemove(client, out _); slots.Release();
            }
        }
    }
    async Task ProcessAsync(NetworkStream stream, CancellationToken timeout, CancellationToken stop)
    {
        string header = await ReadHeaderAsync(stream, timeout).ConfigureAwait(false);
        string[] lines = header.Split("\r\n", StringSplitOptions.None);
        string[] request = lines[0].Split(' ');
        if (request.Length != 3 || request[0].Length == 0 || !request[1].StartsWith('/')
            || request[2] is not ("HTTP/1.1" or "HTTP/1.0")) throw new ProtocolError(400, "bad_request");
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in lines.Skip(1))
        {
            if (line.Length == 0) continue;
            int colon = line.IndexOf(':');
            if (colon < 1 || line[0] == ' ' || line[0] == '\t') throw new ProtocolError(400, "bad_header");
            string name = line[..colon];
            if (name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-')) throw new ProtocolError(400, "bad_header");
            if (!headers.TryAdd(name, line[(colon + 1)..].Trim(' ', '\t'))) throw new ProtocolError(400, "duplicate_header");
        }
        // Authentication is checked before route, method, body size/content, or command handling.
        if (!headers.TryGetValue("Authorization", out var authorization) || !Authorized(authorization))
            throw new ProtocolError(401, "unauthorized");
        if (headers.ContainsKey("Transfer-Encoding")) throw new ProtocolError(400, "transfer_encoding_not_supported");
        if (request[0] is not ("GET" or "POST")) throw new ProtocolError(405, "method_not_allowed");
        int length = 0;
        if (headers.TryGetValue("Content-Length", out var lengthValue)
            && (!int.TryParse(lengthValue, NumberStyles.None, CultureInfo.InvariantCulture, out length) || length < 0))
            throw new ProtocolError(400, "invalid_content_length");
        if (length > MaxBodyBytes) throw new ProtocolError(413, "body_too_large");
        if (request[1] == "/api/status")
        {
            if (request[0] != "GET") throw new ProtocolError(405, "method_not_allowed");
            if (length != 0) throw new ProtocolError(400, "unexpected_body");
            await RespondAsync(stream, 200, new { computer_name = Environment.MachineName, utc = DateTimeOffset.UtcNow, bridge = "running" }, timeout).ConfigureAwait(false);
            return;
        }
        if (request[1] != "/api/command") throw new ProtocolError(404, "not_found");
        if (request[0] != "POST") throw new ProtocolError(405, "method_not_allowed");
        if (length == 0) throw new ProtocolError(400, "body_required");
        if (!headers.TryGetValue("Content-Type", out var contentType)
            || !contentType.Split(';')[0].Trim().Equals("application/json", StringComparison.OrdinalIgnoreCase))
            throw new ProtocolError(415, "json_required");
        byte[] body = new byte[length];
        await stream.ReadExactlyAsync(body, timeout).ConfigureAwait(false);
        string action;
        try
        {
            using var json = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 4 });
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 1
                || !root.TryGetProperty("action", out var value) || value.ValueKind != JsonValueKind.String)
                throw new ProtocolError(400, "invalid_command");
            action = value.GetString() ?? "";
        }
        catch (JsonException) { throw new ProtocolError(400, "invalid_json"); }
        if (!Actions.Contains(action)) throw new ProtocolError(400, "unsupported_action");
        lock (gate)
        {
            if (stop.IsCancellationRequested || listener == null) throw new OperationCanceledException(stop);
            try { dispatch(action); }
            catch { throw new ProtocolError(500, "command_failed"); }
        }
        await RespondAsync(stream, 200, new { accepted = true, action }, timeout).ConfigureAwait(false);
    }
    bool Authorized(string value)
    {
        if (!value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return false;
        byte[] supplied = SHA256.HashData(Encoding.ASCII.GetBytes(value[7..]));
        try { return CryptographicOperations.FixedTimeEquals(tokenHash, supplied); }
        finally { CryptographicOperations.ZeroMemory(supplied); }
    }
    static async Task<string> ReadHeaderAsync(NetworkStream stream, CancellationToken cancellation)
    {
        byte[] bytes = new byte[MaxHeaderBytes]; byte[] next = new byte[1]; int count = 0;
        while (count < bytes.Length)
        {
            int read = await stream.ReadAsync(next.AsMemory(), cancellation).ConfigureAwait(false);
            if (read == 0) throw new ProtocolError(400, "incomplete_header");
            byte value = next[0];
            if (value > 126 || (value < 32 && value is not (9 or 10 or 13))) throw new ProtocolError(400, "invalid_header_character");
            bytes[count++] = value;
            if (count >= 4 && bytes[count - 4] == 13 && bytes[count - 3] == 10 && bytes[count - 2] == 13 && bytes[count - 1] == 10)
                return Encoding.ASCII.GetString(bytes, 0, count - 4);
        }
        throw new ProtocolError(431, "header_too_large");
    }
    static async Task RespondAsync(NetworkStream stream, int status, object body, CancellationToken cancellation)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(body);
        string reason = status switch { 200 => "OK", 400 => "Bad Request", 401 => "Unauthorized", 404 => "Not Found", 405 => "Method Not Allowed", 413 => "Payload Too Large", 415 => "Unsupported Media Type", 431 => "Request Header Fields Too Large", _ => "Internal Server Error" };
        string header = $"HTTP/1.1 {status} {reason}\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {json.Length}\r\nCache-Control: no-store\r\nConnection: close\r\nX-Content-Type-Options: nosniff\r\n";
        if (status == 401) header += "WWW-Authenticate: Bearer\r\n";
        if (status == 405) header += "Allow: GET, POST\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(header + "\r\n"), cancellation).ConfigureAwait(false);
        await stream.WriteAsync(json, cancellation).ConfigureAwait(false);
    }
    sealed class ProtocolError(int status, string code) : Exception(code)
    {
        public int Status { get; } = status;
        public string Code { get; } = code;
    }
    public IReadOnlyList<string> ExportHa(string directory)
    {
        if (Port == 0) throw new InvalidOperationException("请先选择固定端口，再导出配置。");
        Directory.CreateDirectory(directory);
        string configPath = Path.Combine(directory, "orbit_pc_home_assistant.yaml");
        string secretPath = Path.Combine(directory, "orbit_pc_secrets.yaml");
        if (File.Exists(configPath) || File.Exists(secretPath)) throw new IOException("导出文件已存在，请选择新文件夹；不会覆盖现有配置。");
        var config = new StringBuilder();
        config.AppendLine("# 星环电脑控制桥：仅接入 Home Assistant，不会让电脑直接显示在米家 App。");
        config.AppendLine("# 将以下顶层配置合并到 configuration.yaml；已有同名顶层键时合并其子项，勿重复键。");
        config.AppendLine("# 将 orbit_pc_secrets.yaml 中的密钥条目合并到 Home Assistant secrets.yaml。");
        config.AppendLine("# 本机 IP 改变后需要重新导出；电脑控制桥需手动启用。本程序不修改防火墙。");
        config.AppendLine("# 这是局域网 HTTP 接口；只在可信网络使用，不要向公网转发端口。");
        config.AppendLine("# 官方配置说明：https://www.home-assistant.io/integrations/rest_command/");
        config.AppendLine("# https://www.home-assistant.io/integrations/template/#button");
        config.AppendLine("rest_command:");
        config.AppendLine("  orbit_pc_command:");
        config.AppendLine($"    url: \"http://{Address}:{Port}/api/command\"");
        config.AppendLine("    method: POST");
        config.AppendLine("    headers:");
        config.AppendLine("      authorization: !secret orbit_pc_authorization");
        config.AppendLine("    content_type: 'application/json; charset=utf-8'");
        config.AppendLine("    timeout: 5");
        config.AppendLine("    payload: '{\"action\": \"{{ action_name }}\"}'");
        config.AppendLine("template:");
        config.AppendLine("  - button:");
        var buttons = new (string Action, string Name, string Icon)[] {
            ("show_toolbox", "电脑打开星环工具箱", "mdi:toolbox"), ("lock", "电脑锁屏", "mdi:lock"),
            ("volume_up", "电脑音量增加", "mdi:volume-plus"), ("volume_down", "电脑音量降低", "mdi:volume-minus"),
            ("mute", "电脑静音切换", "mdi:volume-mute"), ("play_pause", "电脑播放暂停", "mdi:play-pause") };
        foreach (var button in buttons)
        {
            config.AppendLine("      - name: " + JsonSerializer.Serialize(button.Name));
            config.AppendLine("        unique_id: orbit_pc_" + button.Action);
            config.AppendLine("        icon: " + button.Icon);
            config.AppendLine("        press:");
            config.AppendLine("          - action: rest_command.orbit_pc_command");
            config.AppendLine("            data:");
            config.AppendLine("              action_name: " + button.Action);
        }
        string secrets = "# 主动导出的明文密钥：只合并到 Home Assistant secrets.yaml，不要分享或提交到代码仓库。\n"
            + "# 本机原始密钥使用 Windows 当前用户 DPAPI 加密保存；本导出文件不加密。\n"
            + "orbit_pc_authorization: " + JsonSerializer.Serialize("Bearer " + Token) + "\n";
        bool createdConfig = false;
        try
        {
            using (var file = new FileStream(configPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(file, new UTF8Encoding(false))) { createdConfig = true; writer.Write(config); }
            using (var file = new FileStream(secretPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(file, new UTF8Encoding(false))) writer.Write(secrets);
        }
        catch { if (createdConfig) File.Delete(configPath); throw; }
        return new[] { configPath, secretPath };
    }
}

internal sealed class PcBridgeTokenStore(string folder)
{
    static readonly object Gate = new();
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("OrbitToolbox:PcControlBridge:v1");
    readonly string filePath = Path.Combine(folder, "pc-bridge-token.dat");
    public string LoadOrCreate()
    {
        lock (Gate)
        {
            if (File.Exists(filePath)) return Load();
            string token = PcControlBridge.CreateToken();
            Save(token, false); return token;
        }
    }
    public string Regenerate()
    {
        lock (Gate) { string token = PcControlBridge.CreateToken(); Save(token, true); return token; }
    }
    string Load()
    {
        byte[] encrypted = File.ReadAllBytes(filePath);
        if (encrypted.Length is 0 or > 4096) throw new CryptographicException("电脑控制密钥文件无效，请手动重新生成密钥。");
        byte[] plain = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
        try
        {
            string token = Encoding.ASCII.GetString(plain);
            if (!PcControlBridge.IsValidToken(token)) throw new CryptographicException("电脑控制密钥文件无效，请手动重新生成密钥。");
            return token;
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }
    void Save(string token, bool replace)
    {
        byte[] plain = Encoding.ASCII.GetBytes(token);
        byte[] encrypted;
        try { encrypted = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser); }
        finally { CryptographicOperations.ZeroMemory(plain); }
        string directory = Path.GetDirectoryName(Path.GetFullPath(filePath))!;
        Directory.CreateDirectory(directory);
        string temp = Path.Combine(directory, ".pc-bridge-token-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllBytes(temp, encrypted);
            File.Move(temp, filePath, replace);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}

internal static class PcActions
{
    [DllImport("user32.dll", SetLastError = true)] static extern bool LockWorkStation();
    [DllImport("user32.dll")] static extern void keybd_event(byte virtualKey, byte scanCode, uint flags, UIntPtr extraInfo);
    public static void Execute(string action, Action showToolbox)
    {
        if (action == "show_toolbox") { showToolbox(); return; }
        if (action == "lock") { if (!LockWorkStation()) throw new Win32Exception(Marshal.GetLastWin32Error()); return; }
        byte key = action switch { "volume_up" => 0xAF, "volume_down" => 0xAE, "mute" => 0xAD, "play_pause" => 0xB3, _ => throw new ArgumentException("不支持的电脑动作。", nameof(action)) };
        keybd_event(key, 0, 0, UIntPtr.Zero); keybd_event(key, 0, 2, UIntPtr.Zero);
    }
}
