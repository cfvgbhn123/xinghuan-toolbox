using System.Net;
using System.Text;
using System.Text.Json;

namespace OrbitToolbox;

internal static class HomeClientChecks
{
    sealed record CapturedRequest(string Method, string Url, string? Authorization, string? Body);
    sealed class FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public List<CapturedRequest> Requests { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(new(request.Method.Method, request.RequestUri!.AbsoluteUri, request.Headers.Authorization?.ToString(), request.Content is null ? null : await request.Content.ReadAsStringAsync(ct)));
            return await respond(request, ct);
        }
    }
    sealed class UnknownLengthContent : HttpContent
    {
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
        protected override async Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context)
        {
            byte[] bytes = new byte[1024 * 1024];
            for (int i = 0; i < 9; i++) await stream.WriteAsync(bytes);
        }
        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(new MemoryStream(new byte[9 * 1024 * 1024], false));
    }
    static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    public static int Run()
    {
        var report = new List<string>();
        string folder = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "OrbitHomeClient-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(folder);
        int failures = 0;
        void Check(bool condition, string description)
        {
            if (!condition) throw new Exception(description);
            report.Add("PASS " + description);
        }
        void Scenario(string description, Action work)
        {
            try { work(); }
            catch (Exception ex) { failures++; report.Add("FAIL " + description + ": " + ex.GetType().Name + " / " + ex.Message); }
        }
        void Rejected(Action work, string description)
        {
            bool rejected = false;
            try { work(); } catch (HomeClientException) { rejected = true; }
            Check(rejected, description);
        }
        const string token = "synthetic-token-only-never-real";
        var connection = new HomeConnection("http://homeassistant.local:8123/ha", token);
        try
        {
            Scenario("Connection validation", () =>
            {
                Check(connection.NormalizedBaseUri().AbsoluteUri == "http://homeassistant.local:8123/ha/", "Normalize an HA reverse-proxy subpath without removing it");
                foreach (var address in new[] { "ftp://homeassistant.local/", "http://u:p@homeassistant.local/", "https://homeassistant.local/?token=secret", "https://homeassistant.local/#secret", "not a url", "http://homeassistant.local/\\escape" })
                    Rejected(() => new HomeConnection(address, token).NormalizedBaseUri(), "Reject noncanonical endpoint " + Array.IndexOf(new[] { "ftp://homeassistant.local/", "http://u:p@homeassistant.local/", "https://homeassistant.local/?token=secret", "https://homeassistant.local/#secret", "not a url", "http://homeassistant.local/\\escape" }, address));
                Rejected(() => { using var client = new HomeAssistantClient(connection with { Token = "bad\r\nheader" }); }, "Reject newline-bearing bearer credentials before constructing transport");
                Check(!connection.ToString().Contains(token, StringComparison.Ordinal), "Record diagnostics never print the bearer token");
            });

            Scenario("DPAPI storage", () =>
            {
                var store = new HomeConnectionStore(folder);
                Check(store.Load() is null, "Missing encrypted configuration returns no connection");
                store.Save(connection);
                var restored = new HomeConnectionStore(folder).Load();
                Check(restored?.Token == token && restored.BaseUrl == connection.NormalizedBaseUri().AbsoluteUri, "DPAPI CurrentUser round trip survives store recreation");
                string encryptedPath = Path.Combine(folder, "home-assistant", "connection.dpapi");
                byte[] encrypted = File.ReadAllBytes(encryptedPath);
                Check(!Encoding.UTF8.GetString(encrypted).Contains(token, StringComparison.Ordinal) && !Encoding.UTF8.GetString(encrypted).Contains("homeassistant.local", StringComparison.Ordinal), "Entire connection JSON is encrypted on disk");
                store.Save(connection with { Token = token + "-replacement" });
                Check(store.Load()?.Token == token + "-replacement" && Directory.GetFiles(Path.GetDirectoryName(encryptedPath)!, "*.tmp").Length == 0, "Atomic replacement leaves a readable connection and no plaintext temporary file");
                encrypted = File.ReadAllBytes(encryptedPath); encrypted[encrypted.Length / 2] ^= 0x40; File.WriteAllBytes(encryptedPath, encrypted);
                Rejected(() => store.Load(), "DPAPI rejects tampered ciphertext");
                File.WriteAllBytes(encryptedPath, new byte[64 * 1024 + 1]);
                Rejected(() => store.Load(), "Reject oversized credential files before decryption");
                store.Clear(); store.Clear();
                Check(store.Load() is null, "Clear removes saved authorization and is idempotent");
            });

            Scenario("Entity parsing", () =>
            {
                const string body = """[{"entity_id":"climate.bedroom","state":"cool","attributes":{"friendly_name":"卧室空调","supported_features":257,"temperature":25.5,"hvac_modes":["off","cool",null,2],"is_volume_muted":false}}, {"entity_id":"fan.purifier","state":"on","attributes":{"supported_features":41,"percentage":45}}, {"entity_id":"media_player.living_room","state":"unavailable","attributes":{"source_list":["TV","HDMI"]}}, {"entity_id":"switch.desk","state":"off","attributes":{}}, {"entity_id":"light.desk","state":"on","attributes":{}}, {"entity_id":"sensor.secret","state":"42","attributes":{}}, {"entity_id":"climate.bedroom","state":"heat","attributes":{}}, {"entity_id":"fan.bad/path","state":"on","attributes":{}}]""";
                using var handler = new FakeHandler((_, _) => Task.FromResult(Json(body)));
                using var client = new HomeAssistantClient(connection, handler);
                var entities = client.GetEntitiesAsync().GetAwaiter().GetResult();
                Check(entities.Count == 5 && entities.Select(e => e.Domain).ToHashSet().SetEquals(new[] { "climate", "fan", "media_player", "switch", "light" }), "Keep supported domains and reject duplicates and malformed entity identifiers");
                var climate = entities.Single(e => e.Domain == "climate");
                Check(climate.Name == "卧室空调" && climate.State == "cool" && climate.Number("temperature") == 25.5 && climate.HasFeature(256) && !climate.HasFeature(8), "Preserve actual name, state, numeric attributes and supported feature flags");
                Check(climate.Strings("hvac_modes").SequenceEqual(new[] { "off", "cool" }) && climate.Number("missing", 7) == 7 && !climate.Bool("is_volume_muted", true) && climate.String("missing", "fallback") == "fallback", "Attribute helpers tolerate missing and mixed JSON values after document disposal");
                Check(!entities.Single(e => e.Domain == "media_player").IsAvailable && climate.IsAvailable, "Offline entities retain status without claiming availability");
                Check(handler.Requests.Single() == new CapturedRequest("GET", "http://homeassistant.local:8123/ha/api/states", "Bearer " + token, null), "Read states from configured origin and subpath with per-request Bearer authentication");
            });

            Scenario("Service discovery and control request", () =>
            {
                using var handler = new FakeHandler((request, _) => Task.FromResult(request.Method == HttpMethod.Get
                    ? Json("""[{"domain":"fan","services":{"turn_on":{},"set_percentage":{},"../evil":{}}},{"domain":"climate","services":{"set_temperature":{}}},{"domain":"shell_command","services":{"anything":{}}}]""")
                    : Json("[]")));
                using var client = new HomeAssistantClient(connection, handler);
                var services = client.GetServicesAsync().GetAwaiter().GetResult();
                Check(services.SetEquals(new[] { "fan.turn_on", "fan.set_percentage", "climate.set_temperature" }), "Discover only registered, supported and well-formed domain.service names");
                client.CallAsync("climate", "set_temperature", "climate.bedroom", new() { ["temperature"] = 24.5 }).GetAwaiter().GetResult();
                var captured = handler.Requests.Last();
                using var document = JsonDocument.Parse(captured.Body!);
                Check(captured.Method == "POST" && captured.Url == "http://homeassistant.local:8123/ha/api/services/climate/set_temperature" && captured.Authorization == "Bearer " + token && document.RootElement.GetProperty("entity_id").GetString() == "climate.bedroom" && document.RootElement.GetProperty("temperature").GetDouble() == 24.5, "Send real service payload to selected entity without changing entity state directly");
                int before = handler.Requests.Count;
                Rejected(() => client.CallAsync("climate", "turn_on", "fan.purifier").GetAwaiter().GetResult(), "Reject cross-domain entity control");
                Rejected(() => client.CallAsync("fan", "../turn_on", "fan.purifier").GetAwaiter().GetResult(), "Reject service path injection");
                Rejected(() => client.CallAsync("fan", "turn_on", "fan.purifier,fan.other").GetAwaiter().GetResult(), "Reject multi-target entity injection");
                Rejected(() => client.CallAsync("fan", "turn_on\n", "fan.purifier").GetAwaiter().GetResult(), "Reject a trailing newline in service identifiers");
                Rejected(() => client.CallAsync("fan", "turn_on", "fan.purifier\n").GetAwaiter().GetResult(), "Reject a trailing newline in entity identifiers");
                foreach (string key in new[] { "entity_id", "target", "device_id", "area_id", "floor_id", "label_id" })
                    Rejected(() => client.CallAsync("fan", "turn_on", "fan.purifier", new() { [key] = "other" }).GetAwaiter().GetResult(), "Reject target override field " + key);
                Check(handler.Requests.Count == before, "Invalid or redirected-target operations never reach the transport");
            });

            Scenario("Redirect isolation", () =>
            {
                using var handler = new FakeHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("https://untrusted.example/steal") } }));
                using var client = new HomeAssistantClient(connection, handler);
                Rejected(() => client.GetEntitiesAsync().GetAwaiter().GetResult(), "Reject HTTP redirects instead of forwarding authorization");
                Check(handler.Requests.Count == 1 && handler.Requests[0].Url.StartsWith("http://homeassistant.local:8123/ha/", StringComparison.Ordinal), "No bearer request is sent to the redirect destination");
                using var native = new HttpClientHandler { AllowAutoRedirect = true, UseCookies = true };
                using var nativeClient = new HomeAssistantClient(connection, native);
                Check(!native.AllowAutoRedirect && !native.UseCookies && !native.UseProxy, "Production HTTP transport disables automatic redirects, ambient cookies and proxies");
            });

            Scenario("Safe failures", () =>
            {
                foreach (var status in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.NotFound, HttpStatusCode.BadRequest, HttpStatusCode.InternalServerError })
                {
                    using var handler = new FakeHandler((_, _) => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(token) }));
                    using var client = new HomeAssistantClient(connection, handler);
                    string error = "";
                    try { client.GetEntitiesAsync().GetAwaiter().GetResult(); } catch (HomeClientException ex) { error = ex.ToString(); }
                    Check(error.Length > 0 && !error.Contains(token, StringComparison.Ordinal) && !error.Contains("homeassistant.local", StringComparison.Ordinal), "HTTP " + (int)status + " has a fixed safe error without server body, token or URL");
                }
                using (var handler = new FakeHandler((_, _) => throw new HttpRequestException(token)))
                using (var client = new HomeAssistantClient(connection, handler))
                {
                    string error = ""; try { client.GetServicesAsync().GetAwaiter().GetResult(); } catch (HomeClientException ex) { error = ex.ToString(); }
                    Check(error.Length > 0 && !error.Contains(token, StringComparison.Ordinal), "Transport exception detail does not expose authorization");
                }
                using (var handler = new FakeHandler((_, _) => throw new TaskCanceledException(token)))
                using (var client = new HomeAssistantClient(connection, handler))
                {
                    string error = ""; try { client.GetServicesAsync().GetAwaiter().GetResult(); } catch (HomeClientException ex) { error = ex.ToString(); }
                    Check(error.Contains("超时", StringComparison.Ordinal) && !error.Contains(token, StringComparison.Ordinal), "Transport timeout reports a safe actionable message");
                }
                using (var handler = new FakeHandler((_, ct) => Task.FromCanceled<HttpResponseMessage>(ct)))
                using (var client = new HomeAssistantClient(connection, handler))
                using (var cancellation = new CancellationTokenSource())
                {
                    cancellation.Cancel(); bool canceled = false;
                    try { client.GetEntitiesAsync(cancellation.Token).GetAwaiter().GetResult(); } catch (OperationCanceledException) { canceled = true; }
                    Check(canceled, "Caller cancellation remains cancellation rather than an authentication or timeout error");
                }
            });

            Scenario("Response limits", () =>
            {
                using (var handler = new FakeHandler((_, _) => Task.FromResult(Json("this is not JSON " + token))))
                using (var client = new HomeAssistantClient(connection, handler))
                    Rejected(() => client.GetEntitiesAsync().GetAwaiter().GetResult(), "Reject malformed state responses without displaying server text");
                using (var handler = new FakeHandler((_, _) => Task.FromResult(Json("{}"))))
                using (var client = new HomeAssistantClient(connection, handler))
                    Rejected(() => client.GetServicesAsync().GetAwaiter().GetResult(), "Reject unexpected service response schema");
                using (var handler = new FakeHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[8 * 1024 * 1024 + 1]) })))
                using (var client = new HomeAssistantClient(connection, handler))
                    Rejected(() => client.GetEntitiesAsync().GetAwaiter().GetResult(), "Bound response size using Content-Length when available");
                using (var handler = new FakeHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new UnknownLengthContent() })))
                using (var client = new HomeAssistantClient(connection, handler))
                    Rejected(() => client.GetEntitiesAsync().GetAwaiter().GetResult(), "Bound streamed response size even without Content-Length");
            });
        }
        finally
        {
            report.Add("RESULT " + (failures == 0 ? "PASS" : "FAIL") + " (" + failures + " failed scenarios; fake HTTP transports only, no appliance or account was contacted)");
            File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "HomeClient-checks.txt"), report);
            if (folder.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) && Path.GetFileName(folder).StartsWith("OrbitHomeClient-", StringComparison.Ordinal)) Directory.Delete(folder, true);
        }
        return failures == 0 ? 0 : 1;
    }
}
