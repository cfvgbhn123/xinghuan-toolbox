using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OrbitToolbox;
internal static class XiaomiCloudChecks
{
    const string Secret = "synthetic-service-session-only";
    const string Pass = "synthetic-pass-session-only";
    const string Lan = "1234567890abcdef1234567890abcdef";
    const string Spec = "urn:miot-spec-v2:device:air-conditioner:0000A004:orbit-test:1";
    static readonly string Security = Convert.ToBase64String(Enumerable.Range(0, 16).Select(i => (byte)i).ToArray());
    static XiaomiCloudSession Session() => new("12345678", "synthetic-user", Secret, Security, Pass, "synthetic-device", "Orbit synthetic test agent", "synthetic-passo");
    static byte[] StreamCipher(byte[] input, byte[] key)
    {
        int[] permutation = Enumerable.Range(0, 256).ToArray(); int accumulator = 0;
        for (int index = 0; index < permutation.Length; index++) { accumulator = (accumulator + permutation[index] + key[index % key.Length]) % 256; int swap = permutation[index]; permutation[index] = permutation[accumulator]; permutation[accumulator] = swap; }
        var stream = new byte[input.Length + 1024]; int left = 0, right = 0;
        for (int n = 0; n < stream.Length; n++) { left = (left + 1) % 256; right = (right + permutation[left]) % 256; int swap = permutation[left]; permutation[left] = permutation[right]; permutation[right] = swap; stream[n] = (byte)permutation[(permutation[left] + permutation[right]) % 256]; }
        return input.Select((value, offset) => (byte)(value ^ stream[offset + 1024])).ToArray();
    }
    static Dictionary<string, string> Form(string data) => data.Split('&', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=', 2)).ToDictionary(p => Uri.UnescapeDataString(p[0].Replace('+', ' ')), p => p.Length == 2 ? Uri.UnescapeDataString(p[1].Replace('+', ' ')) : "");
    static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
    sealed class FakeCloud : HttpMessageHandler
    {
        public List<(string Host, string Path, string? Cookie)> Requests { get; } = [];
        public List<JsonElement> Writes { get; } = [];
        public string Fault = "", PollCluster = "ak";
        public bool Encrypted = true, Gzip = true, RefreshOnce;
        public int ApiRequests;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested(); var uri = request.RequestUri!;
            string? cookie = request.Headers.TryGetValues("Cookie", out var cookieValues) ? string.Join(";", cookieValues) : null;
            Requests.Add((uri.IdnHost, uri.AbsolutePath, cookie));
            if (Fault == "network") throw new HttpRequestException(Secret);
            if (Fault == "redirect") return new(HttpStatusCode.Found) { Headers = { Location = new Uri("https://outside.example/steal?secret=" + Secret) } };
            if (Fault == "oversize") return new(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[8 * 1024 * 1024 + 1]) };
            if (uri.IdnHost == "account.xiaomi.com")
            {
                if (uri.AbsolutePath == "/pass/serviceLogin")
                {
                    if (RefreshOnce && cookie?.Contains(Pass, StringComparison.Ordinal) == true) return Json(new { code = 0, ssecurity = Security, location = "https://sts.api.mijia.tech/sts?test=refresh" });
                    return Json(new { code = 70016, location = "https://account.xiaomi.com/pass/serviceLogin?sid=mijia&callback=https%3A%2F%2Fsts.api.mijia.tech%2Fsts&qs=%253Fsid%253Dmijia" });
                }
                if (uri.AbsolutePath == "/longPolling/loginUrl") return Json(new { code = 0, lp = Fault == "poll-domain" ? "https://c3.lp.account.xiaomi.com.outside.example/lp/s?session=synthetic-secret" : Fault == "poll-path" ? "https://c3.lp.account.xiaomi.com/steal?session=synthetic-secret" : "https://" + PollCluster + ".lp.account.xiaomi.com/lp/s?session=synthetic-secret", qr = "https://account.xiaomi.com/qr?session=synthetic-secret", timeout = 180 });
                if (uri.AbsolutePath == "/qr") return new(HttpStatusCode.OK) { Content = new ByteArrayContent(Fault == "image" ? [1, 2, 3] : Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAusB9Y9ZQmcAAAAASUVORK5CYII=")) };
            }
            if (uri.IdnHost == PollCluster + ".lp.account.xiaomi.com" && uri.AbsolutePath == "/lp/s") return Json(new { code = 0, userId = 12345678, cUserId = "synthetic-user", passToken = Pass, ssecurity = Security, location = "https://sts.api.mijia.tech/sts?test=finish" });
            if (uri.IdnHost == "sts.api.mijia.tech")
            {
                var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok") };
                response.Headers.Add("Set-Cookie", Fault == "cookie" ? "serviceToken=" + Secret + "; Domain=outside.example; Secure; Path=/" : "serviceToken=" + (RefreshOnce ? Secret + "-refreshed" : Secret) + "; Domain=.api.mijia.tech; Secure; HttpOnly; Path=/"); return response;
            }
            if (uri.IdnHost == "miot-spec.org")
            {
                if (Fault == "schema") return Json(new { wrong = true });
                return new(HttpStatusCode.OK) { Content = new StringContent("""
                {"type":"urn:miot-spec-v2:device:air-conditioner:0000A004:orbit-test:1","services":[
                  {"iid":2,"type":"urn:miot-spec-v2:service:air-conditioner:00007802:orbit:1","properties":[
                    {"iid":1,"type":"urn:miot-spec-v2:property:on:00000006:orbit:1","description":"Power","format":"bool","access":["read","write"]},
                    {"iid":2,"type":"urn:miot-spec-v2:property:mode:00000008:orbit:1","description":"Mode","format":"uint8","access":["read","write"],"value-list":[{"value":1,"description":"Cool"},{"value":2,"description":"Heat"}]},
                    {"iid":3,"type":"urn:miot-spec-v2:property:target-temperature:00000021:orbit:1","description":"Target temperature","format":"float","unit":"celsius","access":["read","write"],"value-range":[16,30,0.5]},
                    {"iid":99,"type":"urn:miot-spec-v2:property:factory-reset:000000ff:orbit:1","description":"Reset","format":"bool","access":["read","write"]}]},
                  {"iid":3,"type":"urn:miot-spec-v2:service:fan-control:00007809:orbit:1","properties":[{"iid":1,"type":"urn:miot-spec-v2:property:fan-level:00000016:orbit:1","description":"Fan","format":"uint8","access":["read"],"value-range":[1,4,1]}]},
                  {"iid":4,"type":"urn:miot-spec-v2:service:environment:0000780a:orbit:1","properties":[{"iid":1,"type":"urn:miot-spec-v2:property:temperature:00000020:orbit:1","description":"Current temperature","format":"float","unit":"celsius","access":["read"]}]},
                  {"iid":9,"type":"urn:miot-spec-v2:service:custom-service:000078ff:orbit:1","properties":[{"iid":1,"type":"urn:miot-spec-v2:property:on:00000006:orbit:1","description":"Unrelated switch","format":"bool","access":["read","write"]}]}]}
                """, Encoding.UTF8, "application/json") };
            }
            if (uri.IdnHost != "api.mijia.tech" || request.Method != HttpMethod.Post) throw new Exception("Unexpected fake transport destination");
            ApiRequests++;
            if (RefreshOnce && ApiRequests == 1) return new(HttpStatusCode.Unauthorized) { Content = new StringContent(Secret) };
            string body = await request.Content!.ReadAsStringAsync(ct); var form = Form(body);
            byte[] signed = SHA256.HashData(Convert.FromBase64String(Security).Concat(Convert.FromBase64String(form["_nonce"])).ToArray()); string nonce = Convert.ToBase64String(signed);
            string path = uri.AbsolutePath[4..];
            string signature = Convert.ToBase64String(SHA1.HashData(Encoding.UTF8.GetBytes("POST&" + path + "&data=" + form["data"] + "&rc4_hash__=" + form["rc4_hash__"] + "&" + nonce)));
            if (signature != form["signature"]) throw new Exception("Encrypted request signature differs from protocol formula");
            byte[] clear = StreamCipher(Convert.FromBase64String(form["data"]), signed);
            using var document = JsonDocument.Parse(clear); var data = document.RootElement;
            string hash = Encoding.UTF8.GetString(StreamCipher(Convert.FromBase64String(form["rc4_hash__"]), signed));
            string plainSignature = Convert.ToBase64String(SHA1.HashData(Encoding.UTF8.GetBytes("POST&" + path + "&data=" + Encoding.UTF8.GetString(clear) + "&" + nonce)));
            if (hash != plainSignature) throw new Exception("Plain request hash differs from protocol formula");
            object result;
            if (path == "/v2/homeroom/gethome_merged") result = new { homelist = new object[] { new { id = 1, uid = 99, name = "合成家庭一", roomlist = new[] { new { name = "卧室", dids = new[] { "ac-1" } } } }, new { id = 2, uid = 99, name = "合成家庭二", roomlist = Array.Empty<object>() } } };
            else if (path == "/home/home_device_list")
            {
                int home = data.GetProperty("home_id").GetInt32(); string cursor = data.GetProperty("start_did").GetString()!;
                if (home == 1 && cursor.Length == 0) result = new { device_info = new[] { new { did = "ac-1", name = "合成空调一", model = "xiaomi.aircondition.synthetic", spec_type = Spec, localip = "192.168.1.35", token = Lan, isOnline = true } }, has_more = true, max_did = "ac-1" };
                else if (home == 1) result = new { device_info = new[] { new { did = "ac-1", name = "重复空调", model = "xiaomi.aircondition.synthetic", spec_type = Spec, isOnline = true } }, has_more = Fault == "pagination", max_did = "ac-1" };
                else result = new { device_info = new[] { new { did = "ac-2", name = "合成空调二", model = "xiaomi.aircondition.synthetic", spec_type = Spec, localip = "192.168.1.219", isOnline = false } }, has_more = false, max_did = "" };
            }
            else if (path == "/miotspec/prop/get")
            {
                var values = data.GetProperty("params").EnumerateArray().Select(p => new { did = p.GetProperty("did").GetString(), siid = p.GetProperty("siid").GetInt32(), piid = p.GetProperty("piid").GetInt32(), code = 0, value = p.GetProperty("siid").GetInt32() == 2 && p.GetProperty("piid").GetInt32() == 1 ? (object)(Fault == "read-type" ? "true" : true) : p.GetProperty("piid").GetInt32() == 3 ? 24.5 : 1 }).ToArray(); result = values;
            }
            else if (path == "/miotspec/prop/set")
            {
                JsonElement item = data.GetProperty("params")[0].Clone(); Writes.Add(item);
                result = new[] { new { did = item.GetProperty("did").GetString(), siid = item.GetProperty("siid").GetInt32(), piid = item.GetProperty("piid").GetInt32(), code = Fault == "ack" ? 1 : 0 } };
            }
            else throw new Exception("Unexpected fake API path");
            byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new { code = 0, result });
            string payloadText = Encoding.UTF8.GetString(payload);
            if (Fault == "root-code-missing") payloadText = payloadText.Replace("{\"code\":0,", "{");
            if (Fault == "root-code-duplicate") payloadText = payloadText.Replace("{\"code\":0,", "{\"code\":0,\"code\":0,");
            if (Fault == "root-code-string") payloadText = payloadText.Replace("{\"code\":0,", "{\"code\":\"0\",");
            if (path == "/miotspec/prop/set")
            {
                if (Fault == "set-code-missing") payloadText = payloadText.Replace(",\"code\":0}", "}");
                if (Fault == "set-code-duplicate") payloadText = payloadText.Replace(",\"code\":0}", ",\"code\":0,\"code\":0}");
                if (Fault == "set-code-string") payloadText = payloadText.Replace(",\"code\":0}", ",\"code\":\"0\"}");
            }
            payload = Encoding.UTF8.GetBytes(payloadText);
            if (!Encrypted) return new(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
            if (Gzip) { using var output = new MemoryStream(); using (var zip = new GZipStream(output, CompressionMode.Compress, true)) zip.Write(payload); payload = output.ToArray(); }
            return new(HttpStatusCode.OK) { Content = new StringContent(Convert.ToBase64String(StreamCipher(payload, signed))) };
        }
    }
    public static int Run()
    {
        var report = new List<string>(); int failed = 0;
        string folder = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "OrbitCloudChecks-" + Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(folder);
        void Check(bool condition, string name) { if (!condition) throw new Exception(name); report.Add("PASS " + name); }
        void Scenario(string name, Action work) { try { work(); } catch (Exception ex) { failed++; report.Add("FAIL " + name + ": " + ex.GetType().Name + " / " + (ex is XiaomiCloudException ? ex.Message : "local check failed")); } }
        void Reject(Action work, string name) { bool rejected = false; try { work(); } catch (XiaomiCloudException ex) { rejected = !ex.ToString().Contains(Secret, StringComparison.Ordinal) && !ex.ToString().Contains(Pass, StringComparison.Ordinal); } Check(rejected, name); }
        try
        {
            Scenario("Protocol cryptography", () => Check(Convert.ToHexString(XiaomiCloudClient.Rc4([1, 2, 3, 4, 5], new byte[16])).Equals("30ABBCC7C20B01609F23EE2D5F6BB7DF", StringComparison.Ordinal), "RC4 drop-1024 matches RFC 6229 external test vector"));
            Scenario("DPAPI", () =>
            {
                var store = new XiaomiCloudStore(folder); Check(store.Load() is null, "A missing cloud session is not treated as a logged-in account"); store.Save(Session());
                Check(new XiaomiCloudStore(folder).Load() == Session(), "Entire cloud session survives a DPAPI CurrentUser round trip");
                string file = Path.Combine(folder, "xiaomi-cloud", "session.dpapi"); byte[] bytes = File.ReadAllBytes(file);
                Check(!Encoding.UTF8.GetString(bytes).Contains(Secret, StringComparison.Ordinal) && !Encoding.UTF8.GetString(bytes).Contains(Pass, StringComparison.Ordinal), "Service and refresh credentials are encrypted on disk");
                Check(!Session().ToString().Contains(Secret, StringComparison.Ordinal), "Session diagnostics cannot print authentication fields");
                bytes[bytes.Length / 2] ^= 1; File.WriteAllBytes(file, bytes); Reject(() => store.Load(), "Corrupted DPAPI sessions fail without exposing secrets");
                File.WriteAllBytes(file, new byte[128 * 1024 + 1]); Reject(() => store.Load(), "Oversized session files fail before decryption"); store.Clear(); Check(store.Load() is null, "Clear only removes local cloud authorization");
            });
            Scenario("QR login", () =>
            {
                using var fake = new FakeCloud(); using var client = new XiaomiCloudClient(handler: fake);
                var qr = client.BeginQrLoginAsync().GetAwaiter().GetResult(); Check(qr.PngBytes.Length > 24 && qr.ExpiresAt > DateTimeOffset.UtcNow && !qr.ToString().Contains("session=", StringComparison.Ordinal), "QR challenge carries image bytes while hiding login and polling URLs");
                var authenticated = client.WaitForLoginAsync(qr).GetAwaiter().GetResult(); Check(client.HasSession && authenticated.ServiceToken == Secret && authenticated.PassToken == Pass, "QR completion exchanges callback cookies and installs the authenticated session");
                Check(fake.Requests.Where(r => r.Host == "account.xiaomi.com").All(r => r.Cookie is null || !r.Cookie.Contains(Secret, StringComparison.Ordinal)), "Cloud service credentials are not forwarded to account or QR endpoints");
                Reject(() => client.WaitForLoginAsync(qr).GetAwaiter().GetResult(), "A completed QR challenge cannot be reused");
                using var other = new XiaomiCloudClient(handler: new FakeCloud()); Reject(() => other.WaitForLoginAsync(qr).GetAwaiter().GetResult(), "A QR challenge cannot be completed by another client instance");
            });
            Scenario("Numbered account polling cluster", () =>
            {
                using var fake = new FakeCloud { PollCluster = "c3" }; using var client = new XiaomiCloudClient(handler: fake);
                var qr = client.BeginQrLoginAsync().GetAwaiter().GetResult();
                Check(client.WaitForLoginAsync(qr).GetAwaiter().GetResult().ServiceToken == Secret, "Accept only the known official account polling path for both ak and numbered clusters");
            });
            Scenario("Catalogue, specification and read-only status", () =>
            {
                using var fake = new FakeCloud(); using var client = new XiaomiCloudClient(Session(), fake);
                var devices = client.GetDevicesAsync().GetAwaiter().GetResult(); Check(devices.Count == 2 && fake.Requests.Count(r => r.Path == "/app/home/home_device_list") == 3, "Enumerate every family and every page while deduplicating devices");
                var device = devices.Single(d => d.Did == "ac-1"); Check(device.HomeName == "合成家庭一" && device.Room == "卧室" && device.Online && device.Ip == "192.168.1.35", "Retain device identity, model, room, address and actual online flag");
                Check(device.LanToken == Lan && devices.Single(d => d.Did == "ac-2").LanToken == "" && device.LanToken != Secret, "LAN token remains distinct from serviceToken and can legitimately be absent");
                var spec = client.GetAirConditionerSpecAsync(device).GetAwaiter().GetResult(); Check(spec.Properties.Count == 5 && spec.Properties.Where(p => p.Writable).Select(p => p.Name).ToHashSet().SetEquals(new[] { "on", "mode", "target-temperature" }), "Expose only AC/fan/environment properties and preserve actual write permissions");
                Check(spec.Properties.Single(p => p.Name == "target-temperature").Step == 0.5 && spec.Properties.Single(p => p.Name == "mode").Values.Count == 2, "Preserve the model's exact numeric step and enumerated mode values");
                var values = client.ReadAirConditionerAsync(device, spec).GetAwaiter().GetResult(); Check(values["2.1"].GetBoolean() && values["2.3"].GetDouble() == 24.5 && fake.Writes.Count == 0, "Read actual per-property results without issuing any write or action");
                Check(fake.Requests.Single(r => r.Host == "miot-spec.org").Cookie is null, "No account cookies are sent to the public MIoT specification server");
                Check(fake.Requests.Where(r => r.Host == "api.mijia.tech").All(r => r.Cookie?.Contains(Secret, StringComparison.Ordinal) == true), "Authenticated API requests attach only the chosen session cookie scope");
            });
            Scenario("Restricted simulated writes", () =>
            {
                using var fake = new FakeCloud(); using var client = new XiaomiCloudClient(Session(), fake); var device = client.GetDevicesAsync().GetAwaiter().GetResult()[0]; var spec = client.GetAirConditionerSpecAsync(device).GetAwaiter().GetResult();
                client.SetAirConditionerPropertyAsync(device, spec, "2.1", false).GetAwaiter().GetResult(); client.SetAirConditionerPropertyAsync(device, spec, "2.2", 1).GetAwaiter().GetResult(); client.SetAirConditionerPropertyAsync(device, spec, "2.3", 24.5).GetAwaiter().GetResult();
                Check(fake.Writes.Count == 3 && fake.Writes.All(p => p.GetProperty("did").GetString() == device.Did), "Explicit controls target one selected property on one selected catalogue device");
                int before = fake.Requests.Count;
                Reject(() => client.SetAirConditionerPropertyAsync(device, spec, "3.1", 2).GetAwaiter().GetResult(), "Reject a fan property without write permission");
                Reject(() => client.SetAirConditionerPropertyAsync(device, spec, "2.99", true).GetAwaiter().GetResult(), "Reject an unexposed reset or arbitrary property");
                Reject(() => client.SetAirConditionerPropertyAsync(device, spec, "2.2", 99).GetAwaiter().GetResult(), "Reject modes missing from the device specification");
                Reject(() => client.SetAirConditionerPropertyAsync(device, spec, "2.3", 31).GetAwaiter().GetResult(), "Reject temperatures outside the model range");
                Reject(() => client.SetAirConditionerPropertyAsync(device, spec, "2.3", 24.25).GetAwaiter().GetResult(), "Reject values that do not match the model step");
                Reject(() => client.SetAirConditionerPropertyAsync(device, spec, "2.1", "false").GetAwaiter().GetResult(), "Reject a string impersonating a boolean power value");
                Reject(() => client.SetAirConditionerPropertyAsync(device with { Did = "foreign" }, spec, "2.1", true).GetAwaiter().GetResult(), "Reject a target outside the authenticated catalogue");
                Check(fake.Requests.Count == before, "All invalid controls fail before reaching the transport");
                fake.Fault = "ack"; Reject(() => client.SetAirConditionerPropertyAsync(device, spec, "2.1", true).GetAwaiter().GetResult(), "A gateway acknowledgement is not reported as confirmed device execution");
            });
            Scenario("Strict result codes and read value types", () =>
            {
                foreach (string fault in new[] { "root-code-missing", "root-code-duplicate", "root-code-string" })
                {
                    using var fake = new FakeCloud { Fault = fault }; using var client = new XiaomiCloudClient(Session(), fake);
                    Reject(() => client.GetDevicesAsync().GetAwaiter().GetResult(), "Reject invalid root API result code: " + fault);
                }
                foreach (string fault in new[] { "set-code-missing", "set-code-duplicate", "set-code-string" })
                {
                    using var fake = new FakeCloud(); using var client = new XiaomiCloudClient(Session(), fake);
                    var device = client.GetDevicesAsync().GetAwaiter().GetResult()[0]; var spec = client.GetAirConditionerSpecAsync(device).GetAwaiter().GetResult(); fake.Fault = fault;
                    Reject(() => client.SetAirConditionerPropertyAsync(device, spec, "2.1", true).GetAwaiter().GetResult(), "Reject invalid per-property setter result code: " + fault);
                }
                using (var fake = new FakeCloud { Fault = "read-type" }) using (var client = new XiaomiCloudClient(Session(), fake))
                {
                    var device = client.GetDevicesAsync().GetAwaiter().GetResult()[0]; var spec = client.GetAirConditionerSpecAsync(device).GetAwaiter().GetResult();
                    var values = client.ReadAirConditionerAsync(device, spec).GetAwaiter().GetResult();
                    Check(!values.ContainsKey("2.1") && values.ContainsKey("2.3"), "Read results omit power values whose type disagrees with the MIoT specification");
                }
            });
            Scenario("Refresh and errors", () =>
            {
                using (var fake = new FakeCloud { RefreshOnce = true }) using (var client = new XiaomiCloudClient(Session(), fake))
                { Check(client.GetDevicesAsync().GetAwaiter().GetResult().Count == 2 && client.Session!.ServiceToken.EndsWith("-refreshed", StringComparison.Ordinal), "An expired service credential refreshes with its scoped account cookie before one retry"); }
                foreach (string fault in new[] { "redirect", "network", "oversize", "image", "cookie", "poll-domain", "poll-path" })
                {
                    using var fake = new FakeCloud { Fault = fault }; using var client = new XiaomiCloudClient(handler: fake);
                    Reject(() => { var qr = client.BeginQrLoginAsync().GetAwaiter().GetResult(); client.WaitForLoginAsync(qr).GetAwaiter().GetResult(); }, "Reject unsafe or malformed login transport: " + fault);
                    Check(fake.Requests.All(r => r.Host != "outside.example"), "No request follows an external credential redirect: " + fault);
                }
                using (var fake = new FakeCloud { Fault = "pagination" }) using (var client = new XiaomiCloudClient(Session(), fake)) Reject(() => client.GetDevicesAsync().GetAwaiter().GetResult(), "Repeated pagination cursors cannot create an endless catalogue request loop");
                using (var fake = new FakeCloud { Encrypted = false }) using (var client = new XiaomiCloudClient(Session(), fake)) Check(client.GetDevicesAsync().GetAwaiter().GetResult().Count == 2, "Support a valid plaintext JSON API response in addition to encrypted gzip");
                using (var fake = new FakeCloud()) using (var client = new XiaomiCloudClient(Session(), fake)) using (var cancel = new CancellationTokenSource())
                { cancel.Cancel(); bool canceled = false; try { client.GetDevicesAsync(cancel.Token).GetAwaiter().GetResult(); } catch (OperationCanceledException) { canceled = true; } Check(canceled && fake.Requests.Count == 0, "Caller cancellation prevents any request and remains cancellation"); }
            });
        }
        finally
        {
            report.Add("RESULT " + (failed == 0 ? "PASS" : "FAIL") + "; " + failed + " failed scenarios; synthetic fake HTTPS handlers only; no real account, device, cloud login or appliance write was contacted.");
            File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "xiaomi-cloud-checks.txt"), report);
            if (folder.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) && Path.GetFileName(folder).StartsWith("OrbitCloudChecks-", StringComparison.Ordinal)) Directory.Delete(folder, true);
        }
        return failed == 0 ? 0 : 1;
    }
}
