using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OrbitToolbox;

internal static class PcControlChecks
{
    public static int Run()
    {
        var report = new List<string>();
        string folder = Path.Combine(Path.GetTempPath(), "OrbitPcChecks-" + Guid.NewGuid().ToString("N"));
        void Check(bool success, string name)
        {
            report.Add((success ? "PASS " : "FAIL ") + name);
            if (!success) throw new InvalidOperationException(name);
        }
        try
        {
            RunAsync(folder, Check).GetAwaiter().GetResult();
            report.Add("PASS All commands used an injected recording callback; no real computer action was executed.");
            return 0;
        }
        catch (Exception ex) { report.Add("FAIL " + ex.GetType().Name + ": " + ex.Message); return 1; }
        finally
        {
            File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "pc-control-checks.txt"), report);
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }
    static async Task RunAsync(string folder, Action<bool, string> check)
    {
        Directory.CreateDirectory(folder);
        var tokenStore = new PcBridgeTokenStore(folder);
        string token = tokenStore.LoadOrCreate();
        check(token.Length == 64 && token.All(char.IsAsciiHexDigit), "generate 256-bit token");
        check(new PcBridgeTokenStore(folder).LoadOrCreate() == token, "DPAPI token persists between instances");
        check(!Encoding.ASCII.GetString(File.ReadAllBytes(Path.Combine(folder, "pc-bridge-token.dat"))).Contains(token), "local token file is encrypted");
        string renewed = tokenStore.Regenerate();
        check(renewed != token && tokenStore.LoadOrCreate() == renewed, "explicit token rotation persists");
        token = renewed;
        bool rejectedAny = false;
        try { using var invalid = new PcControlBridge(IPAddress.Any, 0, _ => { }); }
        catch (ArgumentException) { rejectedAny = true; }
        check(rejectedAny, "refuse all-interface binding");
        bool rejectedWeak = false;
        try { using var invalid = new PcControlBridge(IPAddress.Loopback, 0, _ => { }, "weak"); }
        catch (ArgumentException) { rejectedWeak = true; }
        check(rejectedWeak, "refuse weak supplied token");
        var commands = new ConcurrentQueue<string>();
        using var bridge = new PcControlBridge(IPAddress.Loopback, 0, commands.Enqueue, token);
        check(!bridge.IsRunning && bridge.Port == 0, "construction never starts a listener");
        bridge.Start();
        check(bridge.IsRunning && bridge.Port > 0, "explicit start binds selected loopback address");
        string auth = "Authorization: Bearer " + token + "\r\n";
        check((await Request(bridge.Port, "GET /api/status HTTP/1.1\r\nHost: localhost\r\n\r\n")).Status == 401, "status requires token");
        check((await Request(bridge.Port, "GET /missing HTTP/1.1\r\nHost: localhost\r\n\r\n")).Status == 401, "authorization precedes route lookup");
        check((await Request(bridge.Port, "GET /api/status HTTP/1.1\r\nAuthorization: Bearer " + new string('0', 64) + "\r\n\r\n")).Status == 401, "wrong token denied");
        check((await Request(bridge.Port, "GET /api/status?token=" + token + " HTTP/1.1\r\n\r\n")).Status == 401, "URL token is never accepted");
        var status = await Request(bridge.Port, "GET /api/status HTTP/1.1\r\n" + auth + "\r\n");
        using (var json = JsonDocument.Parse(status.Body))
            check(status.Status == 200 && json.RootElement.GetProperty("computer_name").GetString() == Environment.MachineName
                && json.RootElement.GetProperty("bridge").GetString() == "running"
                && json.RootElement.TryGetProperty("utc", out _) && !status.Body.Contains(token), "authenticated status returns bounded non-secret state");
        check((await Command(bridge.Port, auth, "{\"action\":\"show_toolbox\"}")).Status == 200
            && commands.TryDequeue(out var action) && action == "show_toolbox", "authenticated command invokes only injected callback");
        foreach (string allowed in new[] { "lock", "volume_up", "volume_down", "mute", "play_pause" })
            check((await Command(bridge.Port, auth, "{\"action\":\"" + allowed + "\"}")).Status == 200
                && commands.TryDequeue(out var observed) && observed == allowed, "allow listed simulated action " + allowed);
        check((await Command(bridge.Port, "", "{\"action\":\"lock\"}")).Status == 401 && commands.IsEmpty, "unauthorized command has no side effect");
        check((await Command(bridge.Port, auth, "{\"action\":\"shutdown\"}")).Status == 400 && commands.IsEmpty, "shutdown not supported");
        check((await Command(bridge.Port, auth, "{\"action\":\"cmd.exe /c echo test\"}")).Status == 400 && commands.IsEmpty, "arbitrary shell not supported");
        check((await Command(bridge.Port, auth, "{\"action\":\"lock\",\"extra\":1}")).Status == 400 && commands.IsEmpty, "reject extra command properties");
        check((await Command(bridge.Port, auth, "{\"action\":\"lock\",\"action\":\"mute\"}")).Status == 400 && commands.IsEmpty, "reject duplicate JSON action properties");
        check((await Command(bridge.Port, auth, "{broken")).Status == 400 && commands.IsEmpty, "reject malformed JSON");
        check((await Request(bridge.Port, "PUT /api/command HTTP/1.1\r\n" + auth + "\r\n")).Status == 405, "unsupported HTTP method denied");
        check((await Request(bridge.Port, "GET /api/command HTTP/1.1\r\n" + auth + "\r\n")).Status == 405, "GET cannot invoke commands");
        check((await Request(bridge.Port, "POST /api/status HTTP/1.1\r\n" + auth + "\r\n")).Status == 405, "POST cannot invoke status");
        check((await Request(bridge.Port, "GET /missing HTTP/1.1\r\n" + auth + "\r\n")).Status == 404, "unknown authenticated route denied");
        check((await Request(bridge.Port, "POST /api/command HTTP/1.1\r\n" + auth + "Content-Length: 2049\r\n\r\n")).Status == 413, "body length limit enforced before allocation/read");
        check((await Request(bridge.Port, "POST /api/command HTTP/1.1\r\nContent-Length: 2049\r\n\r\n")).Status == 401, "authorization precedes body size handling");
        check((await Request(bridge.Port, "POST /api/command HTTP/1.1\r\n" + auth + "Content-Length: -1\r\n\r\n")).Status == 400, "negative content length denied");
        check((await Request(bridge.Port, "POST /api/command HTTP/1.1\r\n" + auth + "Transfer-Encoding: chunked\r\n\r\n")).Status == 400, "chunked requests denied");
        check((await Request(bridge.Port, "GET /api/status HTTP/1.1\r\n" + auth + auth + "\r\n")).Status == 400, "duplicate authorization headers denied");
        check((await Request(bridge.Port, "GET /api/status HTTP/1.1\r\nX-Padding: " + new string('a', PcControlBridge.MaxHeaderBytes) + "\r\n\r\n")).Status == 431, "header byte limit enforced");
        check((await Request(bridge.Port, "POST /api/command HTTP/1.1\r\n" + auth + "Content-Type: text/plain\r\nContent-Length: 2\r\n\r\n{}")).Status == 415, "non-JSON content type denied");
        string exportFolder = Path.Combine(folder, "export");
        var exported = bridge.ExportHa(exportFolder);
        string yaml = File.ReadAllText(exported[0]); string secrets = File.ReadAllText(exported[1]);
        check(exported.Count == 2 && !yaml.Contains(token) && yaml.Contains("authorization: !secret orbit_pc_authorization")
            && yaml.Contains("template:\n".Replace("\n", Environment.NewLine)) && yaml.Contains("- button:") && yaml.Contains("action: rest_command.orbit_pc_command")
            && secrets.Contains("Bearer " + token), "export uses template buttons and separate explicit secret fragment");
        bool refusedOverwrite = false;
        try { bridge.ExportHa(exportFolder); } catch (IOException) { refusedOverwrite = true; }
        check(refusedOverwrite && File.ReadAllText(exported[0]) == yaml && File.ReadAllText(exported[1]) == secrets, "export never overwrites existing configuration");
        using (var failingBridge = new PcControlBridge(IPAddress.Loopback, 0, _ => throw new InvalidOperationException("internal-detail"), token))
        {
            failingBridge.Start();
            var response = await Command(failingBridge.Port, auth, "{\"action\":\"mute\"}");
            check(response.Status == 500 && !response.Body.Contains("internal-detail"), "dispatch failure produces generic error");
        }
        // Hold eight incomplete requests open; a ninth accepted socket is immediately closed.
        var held = new List<TcpClient>();
        try
        {
            for (int i = 0; i < 8; i++)
            {
                var client = new TcpClient(); await client.ConnectAsync(IPAddress.Loopback, bridge.Port);
                await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes("GET /api/status HTTP/1.1\r\n"));
                held.Add(client);
            }
            await Task.Delay(200);
            using var ninth = new TcpClient(); await ninth.ConnectAsync(IPAddress.Loopback, bridge.Port);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            bool closed;
            try { closed = await ninth.GetStream().ReadAsync(new byte[1], timeout.Token) == 0; }
            catch (IOException) { closed = true; }
            check(closed, "maximum eight concurrent request handlers");
            int port = bridge.Port;
            bridge.Dispose();
            check(!bridge.IsRunning, "dispose stops listener");
            foreach (var client in held)
            {
                using var closeTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                bool released;
                try { released = await client.GetStream().ReadAsync(new byte[1], closeTimeout.Token) == 0; }
                catch (IOException) { released = true; }
                check(released, "dispose cancels active connection");
            }
            using var after = new TcpClient();
            bool refused = false;
            try { using var connectTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2)); await after.ConnectAsync(IPAddress.Loopback, port, connectTimeout.Token); }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException) { refused = true; }
            check(refused, "connections refused after dispose");
            bool restartDenied = false;
            try { bridge.Start(); } catch (ObjectDisposedException) { restartDenied = true; }
            check(restartDenied, "disposed bridge cannot restart");
        }
        finally { foreach (var client in held) client.Dispose(); }
        // Only this generated temporary file is corrupted; tests never change a real user token.
        string savedTokenPath = Path.Combine(folder, "pc-bridge-token.dat");
        File.WriteAllBytes(savedTokenPath, new byte[] { 1, 2, 3 });
        bool corruptDenied = false;
        try { tokenStore.LoadOrCreate(); } catch (CryptographicException) { corruptDenied = true; }
        check(corruptDenied && File.ReadAllBytes(savedTokenPath).SequenceEqual(new byte[] { 1, 2, 3 }), "corrupt encrypted token requires explicit regeneration");
    }
    static Task<Response> Command(int port, string auth, string body) => Request(port,
        "POST /api/command HTTP/1.1\r\nHost: localhost\r\n" + auth + "Content-Type: application/json\r\nContent-Length: "
        + Encoding.UTF8.GetByteCount(body) + "\r\n\r\n" + body);
    static async Task<Response> Request(int port, string request)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.UTF8.GetBytes(request), timeout.Token);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        string response = await reader.ReadToEndAsync(timeout.Token);
        int divider = response.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        string[] status = response.Split("\r\n", 2)[0].Split(' ');
        return new Response(status.Length > 1 && int.TryParse(status[1], out int code) ? code : 0, divider < 0 ? "" : response[(divider + 4)..]);
    }
    sealed record Response(int Status, string Body);
}
