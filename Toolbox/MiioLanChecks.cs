using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OrbitToolbox;

internal static class MiioLanChecks
{
    const string SyntheticToken = "1234567890abcdef1234567890abcdef";
    const uint DeviceId = 0x11223344;
    sealed class Simulator : IDisposable
    {
        readonly UdpClient udp = new(new IPEndPoint(IPAddress.Loopback, 0));
        readonly CancellationTokenSource stop = new();
        readonly byte[] token = Convert.FromHexString(SyntheticToken);
        readonly byte[] key;
        readonly byte[] iv;
        readonly Task loop;
        public string Fault = "";
        public int Hellos;
        public List<(string Method, string Parameters)> Commands { get; } = [];
        public int Port => ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
        public Simulator()
        {
            key = MD5.HashData(token); iv = MD5.HashData(key.Concat(token).ToArray());
            loop = Task.Run(Serve);
        }
        public MiioLanClient Client(string? suppliedToken = null, int timeout = 700) => new(new("127.0.0.1", "zhimi.airpurifier.m2", suppliedToken ?? SyntheticToken), Port, timeout);
        async Task Serve()
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    var received = await udp.ReceiveAsync(stop.Token);
                    byte[] packet = received.Buffer;
                    if (packet.Length == 32)
                    {
                        Interlocked.Increment(ref Hellos);
                        if (Fault == "silent") continue;
                        byte[] hello = Header(32, DeviceId, 123456); Array.Fill(hello, (byte)255, 16, 16);
                        await udp.SendAsync(hello, received.RemoteEndPoint, stop.Token); continue;
                    }
                    if (packet.Length < 48 || BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(8)) != DeviceId || !CryptographicOperations.FixedTimeEquals(packet.AsSpan(16, 16), Sign(packet))) continue;
                    byte[] clear;
                    using (var aes = Aes.Create()) { aes.Key = key; clear = aes.DecryptCbc(packet.AsSpan(32), iv); }
                    int end = clear.Length; while (end > 0 && clear[end - 1] == 0) end--;
                    using var request = JsonDocument.Parse(clear.AsMemory(0, end));
                    var root = request.RootElement; int id = root.GetProperty("id").GetInt32(); string method = root.GetProperty("method").GetString()!;
                    lock (Commands) Commands.Add((method, root.GetProperty("params").GetRawText()));
                    object result = method switch
                    {
                        "miIO.info" => new { model = Fault == "model" ? "xiaomi.aircondition.mc1" : "zhimi.airpurifier.m2", fw_ver = "synthetic-1.0", hw_ver = "test", mac = "00:00:00:00:00:00" },
                        "get_prop" => Fault == "nulls" ? new object?[] { "off", "auto", null, null, null, null, null } : Fault == "badstate" ? new object?[] { "on", "auto" } : new object?[] { "on", "favorite", 10, 29, 233, 0, 5 },
                        _ => new[] { "ok" }
                    };
                    string json = Fault == "error" ? JsonSerializer.Serialize(new { id, error = new { code = -1, message = SyntheticToken } }) : JsonSerializer.Serialize(new { id = Fault == "id" ? id + 1 : id, result });
                    byte[] bytes = Encoding.UTF8.GetBytes(json + (Fault == "nonull" ? "" : "\0"));
                    byte[] encrypted;
                    using (var aes = Aes.Create())
                    {
                        aes.Key = key;
                        encrypted = Fault == "padding" ? aes.EncryptCbc(new byte[16], iv, PaddingMode.None) : aes.EncryptCbc(bytes, iv);
                    }
                    byte[] response = Header(32 + encrypted.Length, Fault == "did" ? DeviceId + 1 : DeviceId, 123456); encrypted.CopyTo(response, 32); Sign(response).CopyTo(response, 16);
                    if (Fault == "checksum") response[16] ^= 1;
                    if (Fault == "length") response[3] ^= 1;
                    if (Fault == "magic") response[0] = 0;
                    if (Fault == "reserved") response[7] = 1;
                    if (Fault == "source" || Fault == "sourceonly")
                    {
                        using var other = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
                        await other.SendAsync(response, received.RemoteEndPoint, stop.Token);
                        if (Fault == "sourceonly") continue;
                    }
                    await udp.SendAsync(response, received.RemoteEndPoint, stop.Token);
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
        }
        static byte[] Header(int length, uint did, uint stamp)
        {
            byte[] result = new byte[length]; result[0] = 0x21; result[1] = 0x31; BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(2), (ushort)length); BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(8), did); BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(12), stamp); return result;
        }
        byte[] Sign(byte[] packet)
        {
            using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
            md5.AppendData(packet, 0, 16); md5.AppendData(token); md5.AppendData(packet, 32, packet.Length - 32); return md5.GetHashAndReset();
        }
        public void Dispose() { stop.Cancel(); udp.Dispose(); try { loop.GetAwaiter().GetResult(); } catch (SocketException) { } stop.Dispose(); }
    }
    public static int Run()
    {
        var report = new List<string>(); int failed = 0;
        string folder = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "OrbitMiioChecks-" + Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(folder);
        void Check(bool condition, string text) { if (!condition) throw new Exception(text); report.Add("PASS " + text); }
        void Scenario(string name, Action action) { try { action(); } catch (Exception ex) { failed++; report.Add("FAIL " + name + ": " + ex.GetType().Name + " / " + ex.Message); } }
        void Rejected(Action action, string text) { bool rejected = false; try { action(); } catch (MiioLanException ex) { rejected = !ex.ToString().Contains(SyntheticToken, StringComparison.Ordinal); } Check(rejected, text); }
        try
        {
            Scenario("Input and secret validation", () =>
            {
                var device = new MiioLanDevice("192.168.1.28", "zhimi.airpurifier.m2", SyntheticToken);
                Check(!device.ToString().Contains(SyntheticToken, StringComparison.Ordinal), "Device diagnostics hide the token");
                Rejected(() => { using var c = new MiioLanClient(device with { Ip = "8.8.8.8" }); }, "Reject public network destinations");
                Rejected(() => { using var c = new MiioLanClient(device with { Ip = "192.168.1.28:54321" }); }, "Accept a plain IPv4 address only");
                Rejected(() => { using var c = new MiioLanClient(device with { Token = "bad" }); }, "Reject malformed token before opening a socket");
                Rejected(() => { using var c = new MiioLanClient(device with { Model = "xiaomi.aircondition.mc1" }); }, "Unsupported model never opens a control connection");
                Rejected(() => { using var c = new MiioLanClient(device, 12345, 500); }, "Nonstandard simulator ports cannot address another LAN device");
            });
            Scenario("DPAPI persistence", () =>
            {
                var store = new MiioLanStore(folder); Check(store.Load().Count == 0, "Missing device configuration returns an empty list");
                var device = new MiioLanDevice("192.168.1.28", "zhimi.airpurifier.m2", SyntheticToken); store.Save([device]);
                Check(new MiioLanStore(folder).Load().Single() == device, "DPAPI CurrentUser encrypted configuration round trips");
                string file = Path.Combine(folder, "miio-lan", "devices.dpapi"); byte[] encrypted = File.ReadAllBytes(file);
                Check(!Encoding.UTF8.GetString(encrypted).Contains(SyntheticToken, StringComparison.Ordinal) && !Encoding.UTF8.GetString(encrypted).Contains(device.Ip, StringComparison.Ordinal), "Entire device record is encrypted rather than only the token field");
                store.Save([device with { Ip = "192.168.1.29" }]); Check(store.Load().Single().Ip == "192.168.1.29" && Directory.GetFiles(Path.GetDirectoryName(file)!, "*.tmp").Length == 0, "Atomic device replacement leaves a valid file without leftover temporary data");
                Rejected(() => store.Save([device, device]), "Duplicate target addresses are rejected");
                encrypted[encrypted.Length / 2] ^= 1; File.WriteAllBytes(file, encrypted); Rejected(() => store.Load(), "DPAPI rejects corrupted ciphertext without showing credentials");
                File.WriteAllBytes(file, new byte[512 * 1024 + 1]); Rejected(() => store.Load(), "Reject oversized device files before decryption");
                store.Save([]); Check(store.Load().Count == 0, "Removing saved devices is a local encrypted store update");
            });
            Scenario("Atomic device address changes", () =>
            {
                string addressFolder = Path.Combine(folder, "address-update");
                var store = new MiioLanStore(addressFolder);
                var selected = new MiioLanDevice("192.168.1.28", "zhimi.airpurifier.m2", SyntheticToken);
                var other = new MiioLanDevice("192.168.1.29", "xiaomi.aircondition.mc1", "abcdef1234567890abcdef1234567890");
                store.Save([selected, other]);
                var updated = store.UpdateAddress(selected.Ip, "192.168.1.30");
                var persisted = store.Load();
                Check(updated == (selected with { Ip = "192.168.1.30" }) && persisted.SequenceEqual(new[] { updated, other }), "Changing an address replaces only the selected record and retains both devices' model and token");
                Check(!updated.ToString().Contains(SyntheticToken, StringComparison.Ordinal), "Updated-device diagnostics still hide the token");
                string file = Path.Combine(addressFolder, "miio-lan", "devices.dpapi");
                byte[] original = File.ReadAllBytes(file);
                Check(!Encoding.UTF8.GetString(original).Contains(SyntheticToken, StringComparison.Ordinal) && !Encoding.UTF8.GetString(original).Contains(updated.Ip, StringComparison.Ordinal), "Address updates keep the complete record DPAPI encrypted");
                Check(store.UpdateAddress(updated.Ip, updated.Ip) == updated && File.ReadAllBytes(file).SequenceEqual(original), "Saving an unchanged address does not rewrite encrypted data");
                Rejected(() => store.UpdateAddress(updated.Ip, other.Ip), "Reject an address already saved for another device");
                foreach (string invalid in new[] { "8.8.8.8", "192.168.1", "192.168.1.31:54321", "0.0.0.0" })
                    Rejected(() => store.UpdateAddress(updated.Ip, invalid), "Reject an invalid replacement address: " + invalid);
                Rejected(() => store.UpdateAddress("192.168.1.99", "192.168.1.31"), "A stale selection cannot create or overwrite a device record");
                Check(File.ReadAllBytes(file).SequenceEqual(original) && store.Load().SequenceEqual(persisted), "Rejected address changes preserve original ciphertext and all saved records");
                Check(Directory.GetFiles(Path.GetDirectoryName(file)!, "*.tmp").Length == 0, "Address changes leave no temporary configuration files");
                original[original.Length / 2] ^= 1; File.WriteAllBytes(file, original);
                Rejected(() => store.UpdateAddress(updated.Ip, "192.168.1.31"), "Address updates reject corrupted encrypted configuration");
                Check(File.ReadAllBytes(file).SequenceEqual(original), "Corrupted original data is preserved after a rejected address update");
            });
            Scenario("Authenticated reads", () =>
            {
                using var simulator = new Simulator(); using var client = simulator.Client();
                var info = client.InfoAsync().GetAwaiter().GetResult(); Check(info.Model == "zhimi.airpurifier.m2" && info.Firmware == "synthetic-1.0", "Authenticate and decrypt miIO.info from loopback simulator");
                var status = client.ReadPurifierAsync().GetAwaiter().GetResult();
                Check(status.Power && status.Mode == "favorite" && status.Aqi == 10 && status.Humidity == 29 && status.Temperature == 23.3 && status.FilterLife == 0 && status.FavoriteLevel == 5, "Parse seven purifier properties, retain zero filter life, and convert deci-degrees");
                Check(simulator.Commands.All(c => c.Method is "miIO.info" or "get_prop") && simulator.Commands.Single(c => c.Method == "get_prop").Parameters == "[\"power\",\"mode\",\"aqi\",\"humidity\",\"temp_dec\",\"filter1_life\",\"favorite_level\"]", "Status reads request documented properties without sending any setter");
                Check(simulator.Hellos == simulator.Commands.Count, "Each authenticated command starts with a fresh hello timestamp");
                simulator.Fault = "nulls"; status = client.ReadPurifierAsync().GetAwaiter().GetResult();
                Check(!status.Power && status.Aqi is null && status.Humidity is null && status.Temperature is null && status.FilterLife is null && status.FavoriteLevel is null, "Unavailable numeric values stay unknown rather than being fabricated as zero");
            });
            Scenario("Explicit setters and allowlist", () =>
            {
                using var simulator = new Simulator(); using var client = simulator.Client();
                client.SetPowerAsync(false).GetAwaiter().GetResult(); client.SetModeAsync("silent").GetAwaiter().GetResult(); client.SetFavoriteLevelAsync(16).GetAwaiter().GetResult();
                Check(simulator.Commands.Select(c => c.Method).SequenceEqual(new[] { "miIO.info", "set_power", "set_mode", "set_level_favorite" }), "Explicit setter first verifies actual model and calls only three allowed RPC methods");
                Check(simulator.Commands[1].Parameters == "[\"off\"]" && simulator.Commands[2].Parameters == "[\"silent\"]" && simulator.Commands[3].Parameters == "[16]", "Allowed control payloads contain exact power, mode and bounded favorite-level values");
                int count = simulator.Commands.Count;
                Rejected(() => client.SetModeAsync("reset").GetAwaiter().GetResult(), "Reject an unknown mode before network I/O");
                Rejected(() => client.SetFavoriteLevelAsync(-1).GetAwaiter().GetResult(), "Reject favorite level below zero");
                Rejected(() => client.SetFavoriteLevelAsync(17).GetAwaiter().GetResult(), "Enforce this adapter's conservative maximum favorite level of sixteen");
                Check(simulator.Commands.Count == count, "Rejected control values never leave the process");
            });
            Scenario("Response authentication boundaries", () =>
            {
                foreach (string fault in new[] { "checksum", "padding", "did", "id", "length", "magic", "reserved", "error", "model" })
                {
                    using var simulator = new Simulator { Fault = fault }; using var client = simulator.Client();
                    Rejected(() => client.InfoAsync().GetAwaiter().GetResult(), "Reject invalid authenticated response: " + fault);
                }
                using (var simulator = new Simulator { Fault = "source" }) using (var client = simulator.Client())
                    Check(client.InfoAsync().GetAwaiter().GetResult().Model == "zhimi.airpurifier.m2", "Ignore packets from another source port while accepting the expected endpoint");
                using (var simulator = new Simulator { Fault = "sourceonly" }) using (var client = simulator.Client())
                    Rejected(() => client.InfoAsync().GetAwaiter().GetResult(), "A forged-source packet alone cannot complete a request");
                using (var simulator = new Simulator { Fault = "nonull" }) using (var client = simulator.Client())
                    Check(client.InfoAsync().GetAwaiter().GetResult().Model == "zhimi.airpurifier.m2", "Accept JSON responses both with and without an optional trailing null");
                using (var simulator = new Simulator { Fault = "badstate" }) using (var client = simulator.Client())
                    Rejected(() => client.ReadPurifierAsync().GetAwaiter().GetResult(), "Reject incomplete state arrays instead of misaligning properties");
            });
            Scenario("Wrong token and cancellation", () =>
            {
                using (var simulator = new Simulator()) using (var client = simulator.Client("abcdef1234567890abcdef1234567890", 300))
                    Rejected(() => client.InfoAsync().GetAwaiter().GetResult(), "Wrong-token commands cannot authenticate and terminate on the bounded timeout");
                using (var simulator = new Simulator { Fault = "silent" }) using (var client = simulator.Client()) using (var cancel = new CancellationTokenSource(100))
                {
                    bool canceled = false; try { client.InfoAsync(cancel.Token).GetAwaiter().GetResult(); } catch (OperationCanceledException) { canceled = true; }
                    Check(canceled, "Caller cancellation interrupts a pending UDP receive");
                }
                using (var simulator = new Simulator { Fault = "silent" })
                {
                    var client = simulator.Client(); var pending = client.InfoAsync(); client.Dispose(); bool canceled = false;
                    try { pending.GetAwaiter().GetResult(); } catch (OperationCanceledException) { canceled = true; }
                    Check(canceled, "Dispose cancels an in-flight request without waiting for its network timeout");
                }
            });
        }
        finally
        {
            report.Add("RESULT " + (failed == 0 ? "PASS" : "FAIL") + " (" + failed + " failed scenarios; loopback simulators and synthetic credentials only; no real device contacted)");
            File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "miio-lan-checks.txt"), report);
            if (folder.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) && Path.GetFileName(folder).StartsWith("OrbitMiioChecks-", StringComparison.Ordinal)) Directory.Delete(folder, true);
        }
        return failed == 0 ? 0 : 1;
    }
}
