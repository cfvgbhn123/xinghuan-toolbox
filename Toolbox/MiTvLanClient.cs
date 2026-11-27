using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace OrbitToolbox;

internal sealed class MiTvLanException(string message) : Exception(message);
internal sealed record MiTvLanInfo(string Name, string[] Feature);
internal sealed record MiTvLanSettings(string Ip, string Name);

internal sealed class MiTvLanClient : IDisposable
{
    const int MaxResponseBytes = 65536;
    static readonly HashSet<string> Keys = new(StringComparer.Ordinal)
        { "up", "down", "left", "right", "enter", "back", "home", "menu", "volumeup", "volumedown", "power" };
    readonly HttpClient http;
    readonly CancellationTokenSource lifetime = new();
    int disposed;
    public MiTvLanClient(string ip, HttpMessageHandler? handler = null)
    {
        ValidateIp(ip);
        handler ??= new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, MaxResponseHeadersLength = 16 };
        http = new HttpClient(handler, true) { BaseAddress = new Uri("http://" + ip + ":6095/"), Timeout = Timeout.InfiniteTimeSpan };
    }
    internal static void ValidateIp(string ip)
    {
        if (!IPAddress.TryParse(ip, out var address) || address.AddressFamily != AddressFamily.InterNetwork || ip != address.ToString())
            throw new MiTvLanException("请填写电视完整的局域网 IPv4 地址。");
        byte[] bytes = address.GetAddressBytes();
        bool local = bytes[0] is 10 or 127 || bytes[0] == 172 && bytes[1] is >= 16 and <= 31
            || bytes[0] == 192 && bytes[1] == 168 || bytes[0] == 169 && bytes[1] == 254;
        if (!local) throw new MiTvLanException("此入口只连接家庭局域网或本机测试地址。");
    }
    public async Task<MiTvLanInfo> GetInfoAsync(CancellationToken ct = default)
    {
        using var json = await RequestAsync("request?action=isalive", ct).ConfigureAwait(false);
        if (!json.RootElement.TryGetProperty("data", out var data)) throw BadResponse();
        using var embedded = data.ValueKind == JsonValueKind.String ? ParseEmbedded(data.GetString()) : null;
        if (embedded != null) data = embedded.RootElement;
        if (data.ValueKind != JsonValueKind.Object) throw BadResponse();
        string name = "";
        if (data.TryGetProperty("devicename", out var nameValue))
        {
            if (nameValue.ValueKind != JsonValueKind.String) throw BadResponse();
            name = nameValue.GetString() ?? "";
            if (name.Length > 128 || name.Any(char.IsControl)) throw BadResponse();
        }
        var feature = new List<string>();
        if (data.TryGetProperty("feature", out var values))
        {
            if (values.ValueKind != JsonValueKind.Array || values.GetArrayLength() > 64) throw BadResponse();
            foreach (var value in values.EnumerateArray())
            {
                if (value.ValueKind != JsonValueKind.String) throw BadResponse();
                string text = value.GetString() ?? "";
                if (text.Length > 64 || text.Any(char.IsControl)) throw BadResponse(); feature.Add(text);
            }
        }
        return new MiTvLanInfo(name, feature.ToArray());
    }
    public async Task PressKeyAsync(string key, CancellationToken ct = default)
    {
        if (key == null || !Keys.Contains(key)) throw new MiTvLanException("不支持此电视按键。");
        using var response = await RequestAsync("controller?action=keyevent&keycode=" + Uri.EscapeDataString(key), ct).ConfigureAwait(false);
        // status:0 confirms API acceptance only; it does not confirm power, playback, or volume state.
    }
    async Task<JsonDocument> RequestAsync(string relativePath, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, relativePath);
            request.Headers.Accept.ParseAdd("application/json");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw new MiTvLanException("电视接口未成功响应；此固件可能不支持该局域网接口。");
            if (response.Content.Headers.ContentLength > MaxResponseBytes) throw BadResponse();
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var memory = new MemoryStream(); byte[] buffer = new byte[4096];
            while (true)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, MaxResponseBytes + 1 - memory.Length)), timeout.Token).ConfigureAwait(false);
                if (read == 0) break;
                memory.Write(buffer, 0, read); if (memory.Length > MaxResponseBytes) throw BadResponse();
            }
            var json = JsonDocument.Parse(memory.ToArray(), new JsonDocumentOptions { MaxDepth = 12 });
            if (json.RootElement.ValueKind != JsonValueKind.Object || json.RootElement.EnumerateObject().Count(p => p.Name == "status") != 1 || !json.RootElement.TryGetProperty("status", out var status)
                || status.ValueKind != JsonValueKind.Number || !status.TryGetInt32(out int code)) { json.Dispose(); throw BadResponse(); }
            if (code != 0) { json.Dispose(); throw new MiTvLanException("电视接口拒绝了此次请求，未确认操作成功。"); }
            return json;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && !lifetime.IsCancellationRequested)
        { throw new MiTvLanException("电视连接超时，请检查电视和电脑是否在同一局域网。"); }
        catch (HttpRequestException) { throw new MiTvLanException("无法连接电视局域网接口，请检查 IP、网络及电视服务。"); }
        catch (JsonException) { throw BadResponse(); }
        catch (IOException) { throw new MiTvLanException("读取电视响应失败，请刷新后重试。"); }
    }
    static JsonDocument ParseEmbedded(string? text)
    {
        try { return JsonDocument.Parse(text ?? "", new JsonDocumentOptions { MaxDepth = 12 }); }
        catch (JsonException) { throw BadResponse(); }
    }
    static MiTvLanException BadResponse() => new("电视返回了无效或过大的响应，未确认操作成功。");
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        lifetime.Cancel(); http.Dispose(); lifetime.Dispose();
    }
}

internal sealed class MiTvLanStore
{
    readonly string file;
    static readonly object Gate = new();
    public MiTvLanStore(string folder) => file = Path.Combine(folder, "home", "tv-lan", "settings.json");
    public MiTvLanSettings? Load()
    {
        lock (Gate)
        {
            if (!File.Exists(file)) return null;
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (stream.Length is 0 or > 16384) throw new MiTvLanException("电视本机配置已损坏，请先备份并移走原配置文件。");
                using var json = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 4 });
                if (json.RootElement.ValueKind != JsonValueKind.Object || json.RootElement.EnumerateObject().Count() != 2
                    || !json.RootElement.TryGetProperty("Ip", out var ip) || ip.ValueKind != JsonValueKind.String
                    || !json.RootElement.TryGetProperty("Name", out var name) || name.ValueKind != JsonValueKind.String) throw new JsonException();
                var result = new MiTvLanSettings(ip.GetString() ?? "", name.GetString() ?? ""); Validate(result); return result;
            }
            catch (MiTvLanException) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
            { throw new MiTvLanException("电视本机配置无法读取；原文件不会被自动覆盖，请先备份并移走原配置文件。"); }
        }
    }
    static void Validate(MiTvLanSettings settings)
    {
        MiTvLanClient.ValidateIp(settings.Ip);
        if (settings.Name is null || settings.Name.Length > 128 || settings.Name.Any(char.IsControl)) throw new MiTvLanException("电视名称格式不正确。");
    }
    public void Save(MiTvLanSettings settings)
    {
        Validate(settings);
        lock (Gate)
        {
            // Existing corrupt files are preserved instead of silently replacing them.
            _ = Load();
            string folder = Path.GetDirectoryName(Path.GetFullPath(file))!; Directory.CreateDirectory(folder);
            string temp = Path.Combine(folder, ".settings-" + Guid.NewGuid().ToString("N") + ".tmp");
            try { File.WriteAllText(temp, JsonSerializer.Serialize(settings), new UTF8Encoding(false)); File.Move(temp, file, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new MiTvLanException("电视本机配置保存失败，请检查文件权限。"); }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
    public void Clear() { lock (Gate) { _ = Load(); if (File.Exists(file)) File.Delete(file); } }
}
