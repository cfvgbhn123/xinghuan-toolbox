using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace OrbitToolbox;

internal static class MiTvLanChecks
{
    const string GoodInfo = "{\"status\":0,\"msg\":\"success\",\"data\":{\"devicename\":\"客厅的小米电视\",\"feature\":[\"power\"],\"version\":16777510}}";
    public static int Run()
    {
        var report = new List<string>(); string folder = Path.Combine(Path.GetTempPath(), "OrbitTvChecks-" + Guid.NewGuid().ToString("N"));
        void Check(bool success, string name) { report.Add((success ? "PASS " : "FAIL ") + name); if (!success) throw new InvalidOperationException(name); }
        try { RunAsync(folder, Check).GetAwaiter().GetResult(); report.Add("PASS fake HTTP only; no real TV requests, key events, or ADB."); return 0; }
        catch (Exception ex) { report.Add("FAIL " + ex.GetType().Name + ": " + ex.Message); return 1; }
        finally { File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "mi-tv-lan-checks.txt"), report); if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }
    static async Task RunAsync(string folder, Action<bool,string> check)
    {
        foreach (string bad in new[] { "http://192.168.1.12", "192.168.1.12:6095", "example.com", "8.8.8.8", "0.0.0.0", "::1", "192.168.1", "127.1", "192.168.1.12/anything" })
        {
            bool rejected = false; try { using var client = new MiTvLanClient(bad, new FakeHandler((_,_) => Task.FromResult(Json(GoodInfo)))); } catch (MiTvLanException) { rejected = true; }
            check(rejected, "reject non-canonical/non-LAN endpoint " + bad);
        }
        var requested = new List<string>();
        using (var fake = new FakeHandler((request, _) =>
        {
            requested.Add(request.Method + " " + request.RequestUri!.AbsoluteUri);
            return Task.FromResult(Json(request.RequestUri.AbsolutePath == "/request" ? GoodInfo : "{\"status\":0,\"msg\":\"success\"}"));
        }))
        using (var client = new MiTvLanClient("192.168.1.12", fake))
        {
            var info = await client.GetInfoAsync();
            check(info.Name == "客厅的小米电视" && info.Feature.SequenceEqual(new[] { "power" }), "parse actual name and feature without inventing power state");
            check(requested.Count == 1 && requested[0] == "GET http://192.168.1.12:6095/request?action=isalive", "fixed private-IP port and read-only information path");
            foreach (string key in new[] { "up", "down", "left", "right", "enter", "back", "home", "menu", "volumeup", "volumedown", "power" })
            {
                await client.PressKeyAsync(key);
                check(requested[^1] == "GET http://192.168.1.12:6095/controller?action=keyevent&keycode=" + key, "allow explicit simulated key " + key);
            }
            int count = requested.Count;
            foreach (string bad in new[] { "shutdown", "power&action=play", "POWER", "", "/general?action=setVolum" })
            {
                bool rejected = false; try { await client.PressKeyAsync(bad); } catch (MiTvLanException) { rejected = true; }
                check(rejected && requested.Count == count, "reject non-whitelist key before HTTP");
            }
            check(!requested.Any(p => p.Contains("getVolum")), "no unsupported volume read or polling request");
        }
        string nested = JsonSerializer.Serialize(new { status = 0, data = "{\"devicename\":\"客厅的小米电视\",\"feature\":[\"power\"]}" });
        using (var client = new MiTvLanClient("127.0.0.1", new FakeHandler((_,_)=>Task.FromResult(Json(nested)))))
            check((await client.GetInfoAsync()).Name == "客厅的小米电视", "accept bounded embedded JSON data");
        foreach (HttpStatusCode code in new[] { HttpStatusCode.NotFound, HttpStatusCode.InternalServerError, HttpStatusCode.Redirect })
        {
            int calls = 0; using var client = new MiTvLanClient("127.0.0.1", new FakeHandler((_,_) => { calls++; var response = Json("{\"status\":0}"); response.StatusCode = code; response.Headers.Location = new Uri("http://8.8.8.8/"); return Task.FromResult(response); }));
            bool rejected = false; try { await client.PressKeyAsync("home"); } catch (MiTvLanException) { rejected = true; }
            check(rejected && calls == 1, "HTTP failure/redirect never counts as command acceptance");
        }
        foreach (string invalid in new[] { "{\"status\":1,\"msg\":\"secret-marker\"}", "{\"msg\":\"success\"}", "{\"status\":\"0\"}", "{\"status\":1,\"status\":0}", "[0]", "not-json" })
        {
            using var client = new MiTvLanClient("127.0.0.1", new FakeHandler((_,_)=>Task.FromResult(Json(invalid))));
            bool rejected = false; try { await client.PressKeyAsync("home"); } catch (MiTvLanException ex) { rejected = !ex.Message.Contains("secret-marker"); }
            check(rejected, "invalid/nonzero/ambiguous status rejected with generic error");
        }
        foreach (bool knownLength in new[] { true, false })
        {
            string oversized = "{\"status\":0,\"padding\":\"" + new string('a',65536) + "\"}";
            using var client = new MiTvLanClient("127.0.0.1", new FakeHandler((_,_) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = knownLength ? new StringContent(oversized) : new UnknownLengthContent(Encoding.UTF8.GetBytes(oversized)) })));
            bool rejected = false; try { await client.PressKeyAsync("home"); } catch (MiTvLanException) { rejected = true; }
            check(rejected, "response byte cap for " + (knownLength ? "declared" : "streamed") + " body");
        }
        using (var client = new MiTvLanClient("127.0.0.1", new FakeHandler(async (_,ct) => { await Task.Delay(Timeout.Infinite,ct); return Json(GoodInfo); })))
        {
            bool timeout = false; try { await client.GetInfoAsync(); } catch (MiTvLanException) { timeout = true; }
            check(timeout, "three-second internal timeout yields bounded safe error");
        }
        using (var client = new MiTvLanClient("127.0.0.1", new FakeHandler(async (_,ct) => { await Task.Delay(Timeout.Infinite,ct); return Json(GoodInfo); })))
        {
            using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            bool cancelled = false; try { await client.GetInfoAsync(cancellation.Token); } catch (OperationCanceledException) { cancelled = true; }
            check(cancelled, "caller cancellation preserved"); client.Dispose(); client.Dispose();
            bool disposed = false; try { await client.GetInfoAsync(); } catch (ObjectDisposedException) { disposed = true; }
            check(disposed, "repeated disposal safe and subsequent requests rejected");
        }
        Directory.CreateDirectory(folder); var store = new MiTvLanStore(folder);
        check(store.Load() == null, "empty local configuration does not imply a connection");
        store.Save(new MiTvLanSettings("192.168.1.12", "客厅的小米电视"));
        check(store.Load() == new MiTvLanSettings("192.168.1.12", "客厅的小米电视"), "local non-secret IP/name configuration round-trip");
        string file = Path.Combine(folder,"home","tv-lan","settings.json"); File.WriteAllText(file,"broken{");
        bool corrupt = false; try { store.Load(); } catch (MiTvLanException) { corrupt = true; }
        bool overwrite = false; try { store.Save(new MiTvLanSettings("192.168.1.13","new")); } catch (MiTvLanException) { overwrite = true; }
        check(corrupt && overwrite && File.ReadAllText(file)=="broken{", "corrupt configuration is preserved and overwrite refused");
    }
    static HttpResponseMessage Json(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text,Encoding.UTF8,"application/json") };
    sealed class FakeHandler(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> handle) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)=>handle(request,cancellationToken); }
    sealed class UnknownLengthContent(byte[] bytes) : HttpContent
    {
        protected override bool TryComputeLength(out long length) { length=0; return false; }
        protected override Task SerializeToStreamAsync(Stream stream,TransportContext? context)=>stream.WriteAsync(bytes).AsTask();
    }
}
