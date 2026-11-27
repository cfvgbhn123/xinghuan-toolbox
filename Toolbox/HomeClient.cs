using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OrbitToolbox;

internal sealed class HomeClientException : Exception
{
    public HomeClientException(string message) : base(message) { }
}

internal sealed record HomeConnection(string BaseUrl, string Token)
{
    public Uri NormalizedBaseUri()
    {
        string address = BaseUrl?.Trim() ?? "";
        if (address.Length is 0 or > 2048 || address.Contains('\\') ||
            !Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || uri.Host.Length == 0 ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            !uri.IsWellFormedOriginalString())
            throw new HomeClientException("请输入 Home Assistant 的完整 http 或 https 地址；地址不能包含账号、查询参数或片段。");
        return new Uri(uri.AbsoluteUri.TrimEnd('/') + "/", UriKind.Absolute);
    }

    internal void Validate()
    {
        _ = NormalizedBaseUri();
        if (string.IsNullOrWhiteSpace(Token) || Token.Length > 8192 || Token.Any(c => c <= 32 || c >= 127))
            throw new HomeClientException("请填写有效的 Home Assistant 长期访问令牌。");
    }

    // Records otherwise print every positional field, including the bearer credential.
    public override string ToString() => "HomeConnection（访问令牌已隐藏）";
}

internal sealed class HomeConnectionStore
{
    const int MaxFileBytes = 64 * 1024;
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("OrbitToolbox:HomeAssistant:v1");
    static readonly object Gate = new();
    readonly string folder;
    readonly string file;

    public HomeConnectionStore(string folder)
    {
        this.folder = Path.Combine(Path.GetFullPath(folder), "home-assistant");
        file = Path.Combine(this.folder, "connection.dpapi");
    }

    public HomeConnection? Load()
    {
        lock (Gate)
        {
            byte[]? plain = null;
            try
            {
                if (!File.Exists(file)) return null;
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (stream.Length is <= 0 or > MaxFileBytes) throw new HomeClientException("保存的家电连接配置已损坏，请清除后重新连接。");
                byte[] encrypted = new byte[(int)stream.Length];
                stream.ReadExactly(encrypted);
                plain = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
                if (plain.Length > 16 * 1024) throw new HomeClientException("保存的家电连接配置已损坏，请清除后重新连接。");
                var connection = JsonSerializer.Deserialize<HomeConnection>(plain);
                if (connection is null) throw new HomeClientException("保存的家电连接配置已损坏，请清除后重新连接。");
                connection.Validate();
                return connection;
            }
            catch (HomeClientException) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException or NotSupportedException)
            {
                throw new HomeClientException("无法读取家电连接配置，请清除后重新连接；配置只能由保存它的 Windows 账号解密。");
            }
            finally { if (plain is not null) CryptographicOperations.ZeroMemory(plain); }
        }
    }

    public void Save(HomeConnection connection)
    {
        connection.Validate();
        var normalized = connection with { BaseUrl = connection.NormalizedBaseUri().AbsoluteUri };
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(normalized);
        string? temporary = null;
        try
        {
            if (plain.Length > 16 * 1024) throw new HomeClientException("家电连接配置过大。");
            byte[] encrypted = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
            lock (Gate)
            {
                Directory.CreateDirectory(folder);
                temporary = Path.Combine(folder, ".connection-" + Guid.NewGuid().ToString("N") + ".tmp");
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(encrypted);
                    stream.Flush(true);
                }
                File.Move(temporary, file, true);
                temporary = null;
            }
        }
        catch (HomeClientException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or NotSupportedException)
        {
            throw new HomeClientException("无法保存家电连接配置，请检查本机存储权限。");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
            if (temporary is not null) try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    public void Clear()
    {
        lock (Gate)
        {
            try { File.Delete(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { throw new HomeClientException("无法清除家电连接配置，请检查本机存储权限。"); }
        }
    }
}

internal sealed record HomeEntity(string EntityId, string Name, string State, string Domain, long SupportedFeatures, JsonElement Attributes)
{
    public bool IsAvailable => State is not ("unavailable" or "unknown");
    public bool HasFeature(long feature) => feature > 0 && (SupportedFeatures & feature) == feature;
    public string String(string key, string fallback = "") =>
        Attributes.ValueKind == JsonValueKind.Object && Attributes.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? fallback : fallback;
    public double Number(string key, double fallback = 0) =>
        Attributes.ValueKind == JsonValueKind.Object && Attributes.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number) && double.IsFinite(number) ? number : fallback;
    public bool Bool(string key, bool fallback = false) =>
        Attributes.ValueKind == JsonValueKind.Object && Attributes.TryGetProperty(key, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : fallback;
    public string[] Strings(string key)
    {
        if (Attributes.ValueKind != JsonValueKind.Object || !Attributes.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.Array) return [];
        return value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Take(256).Select(v => v.GetString() ?? "").Where(v => v.Length <= 256).ToArray();
    }
}

// The HTTP token is attached per request only after its destination has been checked.
internal sealed class HomeAssistantClient : IDisposable
{
    const int MaxResponseBytes = 8 * 1024 * 1024;
    static readonly Regex Identifier = new("^[a-z][a-z0-9_]*\\z", RegexOptions.CultureInvariant);
    static readonly Regex EntityIdentifier = new("^[a-z][a-z0-9_]*\\.[a-z0-9_]+\\z", RegexOptions.CultureInvariant);
    static readonly HashSet<string> SupportedDomains = new(["climate", "fan", "media_player", "switch", "light"], StringComparer.Ordinal);
    readonly HttpClient client;
    readonly Uri baseUri;
    readonly string token;

    public HomeAssistantClient(HomeConnection connection, HttpMessageHandler? handler = null)
    {
        connection.Validate();
        baseUri = connection.NormalizedBaseUri();
        token = connection.Token;
        handler ??= new HttpClientHandler();
        // Optional injected handlers are trusted test transports. Built-in transports must never follow redirects.
        if (handler is HttpClientHandler http) { http.AllowAutoRedirect = false; http.UseCookies = false; http.UseProxy = false; }
        if (handler is SocketsHttpHandler sockets) { sockets.AllowAutoRedirect = false; sockets.UseCookies = false; sockets.UseProxy = false; }
        client = new HttpClient(handler, true) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public async Task<List<HomeEntity>> GetEntitiesAsync(CancellationToken ct = default)
    {
        byte[] body = await SendAsync(HttpMethod.Get, "api/states", null, ct).ConfigureAwait(false);
        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 64 });
            if (document.RootElement.ValueKind != JsonValueKind.Array) throw BadResponse();
            var result = new List<HomeEntity>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("entity_id", out var idValue) || idValue.ValueKind != JsonValueKind.String) continue;
                string id = idValue.GetString() ?? "";
                if (id.Length > 256 || !EntityIdentifier.IsMatch(id) || !seen.Add(id)) continue;
                string domain = id[..id.IndexOf('.')];
                if (!SupportedDomains.Contains(domain)) continue;
                if (!item.TryGetProperty("state", out var stateValue) || stateValue.ValueKind != JsonValueKind.String) continue;
                string state = stateValue.GetString() ?? "unknown";
                JsonElement attributes = item.TryGetProperty("attributes", out var attr) && attr.ValueKind == JsonValueKind.Object ? attr.Clone() : JsonSerializer.SerializeToElement(new { });
                string name = attributes.TryGetProperty("friendly_name", out var friendly) && friendly.ValueKind == JsonValueKind.String ? friendly.GetString() ?? id : id;
                long features = attributes.TryGetProperty("supported_features", out var feature) && feature.ValueKind == JsonValueKind.Number && feature.TryGetInt64(out long flag) && flag >= 0 ? flag : 0;
                result.Add(new HomeEntity(id, name, state, domain, features, attributes));
                if (result.Count > 20000) throw BadResponse();
            }
            return result.OrderBy(e => e.Domain, StringComparer.Ordinal).ThenBy(e => e.Name, StringComparer.CurrentCulture).ToList();
        }
        catch (JsonException) { throw BadResponse(); }
    }

    public async Task<HashSet<string>> GetServicesAsync(CancellationToken ct = default)
    {
        byte[] body = await SendAsync(HttpMethod.Get, "api/services", null, ct).ConfigureAwait(false);
        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 64 });
            if (document.RootElement.ValueKind != JsonValueKind.Array) throw BadResponse();
            var result = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("domain", out var domainValue) || domainValue.ValueKind != JsonValueKind.String) continue;
                string domain = domainValue.GetString() ?? "";
                if (!SupportedDomains.Contains(domain) || !item.TryGetProperty("services", out var services) || services.ValueKind != JsonValueKind.Object) continue;
                foreach (var service in services.EnumerateObject())
                    if (service.Name.Length <= 128 && Identifier.IsMatch(service.Name)) result.Add(domain + "." + service.Name);
            }
            return result;
        }
        catch (JsonException) { throw BadResponse(); }
    }

    public async Task CallAsync(string domain, string service, string entityId, Dictionary<string, object?>? extra = null, CancellationToken ct = default)
    {
        if (domain is null || !SupportedDomains.Contains(domain) || service is null || service.Length > 128 || !Identifier.IsMatch(service) ||
            entityId is null || entityId.Length > 256 || !EntityIdentifier.IsMatch(entityId) || !entityId.StartsWith(domain + ".", StringComparison.Ordinal))
            throw new HomeClientException("家电控制目标或操作无效。");
        var data = new Dictionary<string, object?>(StringComparer.Ordinal) { ["entity_id"] = entityId };
        if (extra is not null)
        {
            if (extra.Count > 32) throw new HomeClientException("家电控制参数过多。");
            foreach (var pair in extra)
            {
                if (pair.Key is "entity_id" or "target" or "device_id" or "area_id" or "floor_id" or "label_id" || pair.Key.Length > 128 || !Identifier.IsMatch(pair.Key))
                    throw new HomeClientException("家电控制参数不能更改已选择的目标。");
                data.Add(pair.Key, pair.Value);
            }
        }
        byte[] body;
        try { body = JsonSerializer.SerializeToUtf8Bytes(data, new JsonSerializerOptions { MaxDepth = 16 }); }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException) { throw new HomeClientException("家电控制参数无效。"); }
        if (body.Length > 64 * 1024) throw new HomeClientException("家电控制参数过大。");
        _ = await SendAsync(HttpMethod.Post, "api/services/" + domain + "/" + service, body, ct).ConfigureAwait(false);
    }

    async Task<byte[]> SendAsync(HttpMethod method, string relative, byte[]? body, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var uri = new Uri(baseUri, relative);
        if (uri.Scheme != baseUri.Scheme || uri.IdnHost != baseUri.IdnHost || uri.Port != baseUri.Port || !uri.AbsolutePath.StartsWith(baseUri.AbsolutePath, StringComparison.Ordinal))
            throw new HomeClientException("家电连接目标无效。");
        using var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (body is not null) { request.Content = new ByteArrayContent(body); request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json"); }
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            int status = (int)response.StatusCode;
            if (status is >= 300 and < 400) throw new HomeClientException("Home Assistant 地址发生重定向；为保护令牌，请填写最终访问地址后重试。");
            if (response.StatusCode == HttpStatusCode.Unauthorized) throw new HomeClientException("Home Assistant 令牌无效或已过期，请重新生成并填写。");
            if (response.StatusCode == HttpStatusCode.Forbidden) throw new HomeClientException("当前 Home Assistant 账号没有执行此操作的权限。");
            if (response.StatusCode == HttpStatusCode.NotFound) throw new HomeClientException("未找到 Home Assistant 接口或操作，请检查服务器地址与设备集成。");
            if (response.StatusCode == HttpStatusCode.BadRequest) throw new HomeClientException("Home Assistant 未接受此操作，请刷新设备并检查支持的功能。");
            if (!response.IsSuccessStatusCode) throw new HomeClientException("Home Assistant 暂时无法完成请求，请稍后重试。");
            if (response.Content.Headers.ContentLength is > MaxResponseBytes) throw new HomeClientException("Home Assistant 返回的数据过大，请减少可见设备数量。");
            using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            byte[] chunk = new byte[8192];
            int read;
            while ((read = await stream.ReadAsync(chunk.AsMemory(), timeout.Token).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > MaxResponseBytes) throw new HomeClientException("Home Assistant 返回的数据过大，请减少可见设备数量。");
                buffer.Write(chunk, 0, read);
            }
            return buffer.ToArray();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new HomeClientException("连接 Home Assistant 超时，请检查服务器是否已启动。"); }
        catch (HttpRequestException) { throw new HomeClientException("无法连接 Home Assistant，请检查地址、网络和服务器证书。"); }
        catch (IOException) { throw new HomeClientException("读取 Home Assistant 数据失败，请检查网络后重试。"); }
    }

    static HomeClientException BadResponse() => new("Home Assistant 返回的数据格式不正确，请检查服务器地址。");
    public void Dispose() => client.Dispose();
}
