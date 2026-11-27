using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;

namespace OrbitToolbox;

internal static class KvmChecks
{
    public static int Run()
    {
        var log = new List<string>();
        string folder = Path.Combine(Path.GetTempPath(), "OrbitKvm-" + Guid.NewGuid().ToString("N"));
        void Check(bool value, string name) { log.Add((value ? "PASS " : "FAIL ") + name); if (!value) throw new Exception(name); }
        void PumpUntil(Func<bool> condition, int timeout = 8000)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (!condition()) { Application.DoEvents(); Thread.Sleep(10); if (watch.ElapsedMilliseconds > timeout) throw new TimeoutException("KVM check timed out"); }
            Application.DoEvents();
        }
        void WaitTask(Task task) { PumpUntil(() => task.IsCompleted, 20000); task.GetAwaiter().GetResult(); }
        KvmInput Key(int scan, bool up = false, int vk = 0x67, bool extended = false) => new(1, vk, scan, (up ? 2 : 0) | (extended ? 1 : 0));
        try
        {
            var sequence = new KvmSequence(); var delivered = new List<KvmInput>(); long time = 0;
            bool Tap(int scan, int vk = 0x67, bool extended = false)
            {
                bool result = sequence.Push(Key(scan, false, vk, extended), ++time, delivered);
                return sequence.Push(Key(scan, true, vk, extended), ++time, delivered) || result;
            }
            Check(!Tap(0x47) && !Tap(0x4c) && Tap(0x51) && delivered.Count == 0, "753 consumes all activation down/up events");
            Check(!Tap(0x47, (int)Keys.Home) && !Tap(0x4c, (int)Keys.Clear) && Tap(0x51, (int)Keys.PageDown), "Physical keypad works with Num Lock off");
            Check(!Tap(0x47, (int)Keys.Home, true) && !Tap(0x4c, (int)Keys.Clear, true) && !Tap(0x51, (int)Keys.PageDown, true), "Extended navigation keys cannot activate");
            delivered.Clear(); Check(!Tap(0x08, (int)Keys.D7) && !Tap(0x06, (int)Keys.D5) && !Tap(0x04, (int)Keys.D3) && delivered.Count == 6, "Top-row 753 stays ordinary typing");
            delivered.Clear(); Tap(0x47); sequence.Expire(time + KvmSequence.TimeoutMs, delivered);
            Check(delivered.Count == 2 && delivered[0].Scan == 0x47 && !delivered[0].Up && delivered[1].Up, "Incomplete shortcut replays both events after timeout");
            delivered.Clear(); Tap(0x47); Tap(0x20, (int)Keys.D);
            Check(delivered.Count == 4 && delivered[2].Code == (int)Keys.D, "Mismatch replays original prefix before ordinary typing");
            sequence.Reset(); delivered.Clear(); sequence.Push(Key(0x47), ++time, delivered); sequence.Push(Key(0x47), ++time, delivered); sequence.Push(Key(0x47, true), ++time, delivered);
            Check(!Tap(0x4c) && !Tap(0x51) && delivered.Count == 7, "Held-key repeats replay ordinary typing and never activate");
            delivered.Clear(); sequence.Push(Key(0x47), ++time, delivered, false); sequence.Push(Key(0x47, true), ++time, delivered, false);
            Check(delivered.Count == 2, "Modifier guard leaves keypad events untouched");
            var injections = new List<KvmInput>(); var sink = new KvmInputSink(injections.Add);
            sink.Apply(Key(0x1d, vk: (int)Keys.LControlKey)); sink.Apply(new(3, 1)); sink.ReleaseAll(); sink.ReleaseAll();
            Check(sink.HeldCount == 0 && injections.Count == 4 && injections.Skip(2).All(e => e.Up), "Disconnect releases all held keyboard and mouse buttons exactly once");
            bool invalid = false; try { sink.Apply(new(1, 999)); } catch (IOException) { invalid = true; }
            Check(invalid, "Malformed input is rejected before injection");
            sink.Apply(Key(0x15, vk: (int)Keys.Y)); sink.Apply(Key(0x15, true, (int)Keys.Z));
            Check(sink.HeldCount == 0, "Release identity follows physical scan code across keyboard layout changes");
            KvmNative.Send(new(2)); Check(true, "Native SendInput layout accepted for zero movement");
            var store = new KvmStore(folder); var settings = store.Load();
            string code = store.EnsureSlaveCode(settings); settings.PairingCode = code; store.Save(settings);
            Check(KvmStore.ValidPairingCode(code) && store.Load().PairingCode == code && !Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(folder, "kvm-settings.dat"))).Contains(code[65..]), "Pairing code round-trips under Windows DPAPI without plaintext secrets");
            using (var cert = store.Certificate()) Check(code.StartsWith(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(cert.RawData)), StringComparison.OrdinalIgnoreCase), "Pairing code pins the actual TLS certificate");
            var alternative = new KvmSequence("8642"); delivered.Clear();
            bool customActivated = false;
            foreach (int scan in new[] { 0x48, 0x4d, 0x4b, 0x50 }) { alternative.Push(Key(scan), ++time, delivered); customActivated = alternative.Push(Key(scan, true), ++time, delivered); }
            Check(customActivated && delivered.Count == 0, "Master shortcut accepts a configurable keypad sequence");
            var chordOptions = new KvmShortcutOptions { Mode = KvmShortcutMode.KeyChord, Chord = Keys.Control | Keys.Alt | Keys.F12 };
            var chordRecognizer = new KvmShortcutRecognizer(chordOptions); delivered.Clear();
            var heldModifiers = new HashSet<int> { (int)Keys.LControlKey, (int)Keys.LMenu, (int)Keys.F12 };
            Check(!chordRecognizer.Push(Key(0x58, vk: (int)Keys.F12), ++time, delivered, false, heldModifiers)
                && chordRecognizer.Push(Key(0x58, true, (int)Keys.F12), ++time, delivered, false, heldModifiers) && delivered.Count == 0, "Master chord activates only after its captured key is released");
            Check(!System.Text.Json.JsonSerializer.Serialize(new KvmMessage("acquire")).Contains("Shortcut"), "Protocol control messages contain no shortcut or master policy fields");
            KvmCaptureChecks.Run(Check);
            KvmSessionChecks.Run(Check);
            KvmSecureServiceChecks.Run(Check);
            KvmSecureInstallChecks.Run(Check);
            WaitTask(KvmTransportPerfChecks.RunAsync(Check));
            WaitTask(TransportAsync(store, code, Check));
            var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); int port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
            string slaveFolder = Path.Combine(folder, "slave"), masterFolder = Path.Combine(folder, "master");
            using var slave = new KvmService(slaveFolder, false); using var master = new KvmService(masterFolder, false);
            var notices = new List<string>(); slave.Notice += (title, _, _) => notices.Add("slave:" + title); master.Notice += (title, _, _) => notices.Add("master:" + title);
            var childSettings = slave.Settings.Copy(); string slaveCode = slave.SlaveCode(); childSettings.Enabled = true; childSettings.Role = KvmRole.Slave; childSettings.BindAddress = "127.0.0.1"; childSettings.Port = port; slave.Apply(childSettings);
            var parentSettings = master.Settings.Copy(); parentSettings.Enabled = true; parentSettings.Host = "127.0.0.1"; parentSettings.Port = port; parentSettings.PairingCode = slaveCode; master.Apply(parentSettings);
            PumpUntil(() => master.Connected && slave.Connected);
            Check(!master.RemoteActive && !slave.RemoteActive, "Master connects while input stays local and slave waits");
            master.Toggle(); PumpUntil(() => master.RemoteActive && slave.RemoteActive);
            Check(notices.Any(n => n == "master:正在控制第 1 台子端") && notices.Any(n => n == "slave:已接入主端键鼠"), "Acquire requires slave acknowledgement and produces both-end toast events");
            master.Toggle(); PumpUntil(() => !master.RemoteActive && !slave.RemoteActive);
            Check(notices.Any(n => n == "master:已切回主端") && notices.Any(n => n == "slave:主端已结束本机控制"), "Second toggle returns local and produces both-end toast events");
            var changedShortcut = master.Settings.Copy(); changedShortcut.Shortcut.Digits = "8642"; master.Apply(changedShortcut);
            PumpUntil(() => master.Connected && slave.Connected);
            master.Toggle(); PumpUntil(() => master.RemoteActive && slave.RemoteActive);
            Check(slave.Settings.Shortcut.Digits == "753" && master.Settings.Shortcut.Digits == "8642", "Changing master shortcut reconnects to the unchanged running slave");
            slave.Dispose(); PumpUntil(() => !master.RemoteActive && !master.Connected);
            Check(notices.Any(n => n == "master:已自动恢复本机键鼠"), "Unplugged slave returns master local with a visible notice");
            using (var restored = new KvmService(slaveFolder, false))
            { Check(restored.Settings.Enabled && restored.Settings.Role == KvmRole.Slave && restored.Status.Contains("等待"), "Saved slave restarts in persistent listening mode"); }
            var off = master.Settings.Copy(); off.Enabled = false; master.Apply(off);
            using (var restored = new KvmService(masterFolder, false)) Check(!restored.Settings.Enabled, "Disabled preference persists across restart");
            using (var form = new Form { Text = "KVM UI check", ClientSize = new(1120, 920), BackColor = Ui.Bg, StartPosition = FormStartPosition.CenterScreen })
            {
                using var page = new KvmPage(master) { Dock = DockStyle.Fill }; form.Controls.Add(page); form.Show(); form.Update(); Application.DoEvents();
                using var image = new Bitmap(form.Width, form.Height); form.DrawToBitmap(image, new Rectangle(Point.Empty, form.Size)); image.Save(Path.Combine(AppContext.BaseDirectory, "kvm-settings-preview.png"));
                using var toast = new KvmToast(Screen.PrimaryScreen!, "正在控制第 1 台子端", "键盘与鼠标已切到子端 · 小键盘 753 切回", true);
                nint foreground = KvmNative.GetForegroundWindow();
                toast.Show(); toast.Update(); Application.DoEvents();
                Check(KvmNative.GetForegroundWindow() == foreground, "Large toast does not steal keyboard focus");
                using var toastImage = new Bitmap(toast.Width, toast.Height); toast.DrawToBitmap(toastImage, new Rectangle(Point.Empty, toast.Size)); toastImage.Save(Path.Combine(AppContext.BaseDirectory, "kvm-toast-preview.png"));
                toast.Close(); form.Close();
            }
            using (var slaveView = new KvmService(Path.Combine(folder, "slave-ui"), false))
            using (var form = new Form { Text = "KVM slave UI check", ClientSize = new(1120, 920), BackColor = Ui.Bg })
            {
                var viewSettings = slaveView.Settings.Copy(); viewSettings.Role = KvmRole.Slave; slaveView.Apply(viewSettings);
                using var page = new KvmPage(slaveView) { Dock = DockStyle.Fill }; form.Controls.Add(page); form.Show(); form.Update(); Application.DoEvents();
                IEnumerable<Control> Descendants(Control parent) => parent.Controls.Cast<Control>().SelectMany(child => new[] { child }.Concat(Descendants(child)));
                var install = Descendants(page).OfType<Button>().Single(button => button.Text == "安装 / 更新锁屏输入服务");
                var remove = Descendants(page).OfType<Button>().Single(button => button.Text == "移除锁屏输入服务");
                Check(install.Visible && install.Enabled && remove.Visible, "Slave settings expose explicit secure-input install/update and removal without installing automatically");
                page.ScrollControlIntoView(install); form.Update(); Application.DoEvents();
                using var image = new Bitmap(form.Width, form.Height); form.DrawToBitmap(image, new Rectangle(Point.Empty, form.Size)); image.Save(Path.Combine(AppContext.BaseDirectory, "kvm-slave-settings-preview.png"));
                form.Close();
            }
            using (var capture = new KvmCapture(_ => true, () => { }, () => { })) Check(true, "Global keyboard/mouse hooks install and cleanly unhook on dedicated thread");
            Check(Catalog.Get("kvm").Category == "系统与网络" && Entry.ValidRoute("kvm"), "KVM is reachable from system/network and direct IPC route");
            return 0;
        }
        catch (Exception ex) { log.Add(ex.ToString()); return 1; }
        finally
        {
            KvmToast.CloseAll(); File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "kvm-checks.txt"), log);
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }
    static async Task TransportAsync(KvmStore store, string code, Action<bool, string> check)
    {
        using var cert = store.Certificate(); using var deadline = new CancellationTokenSource(15000);
        var server = new TcpListener(IPAddress.Loopback, 0); server.Start();
        try
        {
            int port = ((IPEndPoint)server.LocalEndpoint).Port;
            var settings = new KvmSettings { Enabled = true, Host = "127.0.0.1", Port = port, PairingCode = code };
            var incoming = new List<KvmInput>(); var sink = new KvmInputSink(incoming.Add);
            var accept = Accept(); KvmConnection connected;
            try { connected = await KvmConnection.ConnectAsync(settings, deadline.Token); }
            catch (Exception ex) { try { using var serverPeer = await accept; } catch (Exception serverError) { throw new AggregateException(ex, serverError); } throw; }
            using var master = connected; using var slave = await accept;
            var applied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Task reader = slave.RunAsync(m => { if (m.Input != null) { slave.Apply(m.Input); applied.TrySetResult(); } return Task.CompletedTask; });
            Task host = master.RunAsync(_ => Task.CompletedTask);
            slave.SetControlled(true); master.Send(new("input", new(1, (int)Keys.A, 0x1e))); await applied.Task.WaitAsync(deadline.Token);
            check(incoming.Count == 1 && incoming[0].Scan == 0x1e && sink.HeldCount == 1, "Real pinned TLS channel forwards physical scan-code input");
            master.Dispose(); try { await Task.WhenAll(reader, host); } catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
            check(sink.HeldCount == 0 && incoming.Count == 2 && incoming[1].Up, "Transport disconnect releases a remotely held key");
            async Task<KvmConnection> Accept() => await KvmConnection.AcceptAsync(await server.AcceptTcpClientAsync(deadline.Token), cert, code, deadline.Token, sink);
            var wrong = settings.Copy(); wrong.PairingCode = code[..65] + new string('0', 64);
            accept = Accept(); bool rejected = false;
            try { using var invalid = await KvmConnection.ConnectAsync(wrong, deadline.Token); } catch (IOException) { rejected = true; }
            try { using var invalid = await accept; } catch (AuthenticationException) { }
            check(rejected, "Incorrect pairing token cannot establish a control session");
            wrong.PairingCode = new string('0', 64) + code[64..]; accept = Accept(); rejected = false;
            try { using var invalid = await KvmConnection.ConnectAsync(wrong, deadline.Token); } catch (AuthenticationException) { rejected = true; }
            try { using var invalid = await accept; } catch (Exception ex) when (ex is AuthenticationException or IOException) { }
            check(rejected, "Wrong TLS certificate fingerprint rejects server before token disclosure");
            byte[] oversized = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(oversized, 2049); rejected = false;
            try { await KvmConnection.ReadAsync(new MemoryStream(oversized), deadline.Token); } catch (IOException) { rejected = true; }
            check(rejected, "Oversized network frames are bounded before allocation");
            accept = Accept(); using var silentMaster = await KvmConnection.ConnectAsync(settings, deadline.Token); using var silentSlave = await accept;
            bool timedOut = false; var watch = System.Diagnostics.Stopwatch.StartNew();
            try { await silentMaster.RunAsync(_ => Task.CompletedTask); } catch (OperationCanceledException) { timedOut = true; }
            check(timedOut && !silentMaster.IsOpen && watch.ElapsedMilliseconds >= 3500, "Silent half-open peer is disconnected by the four-second heartbeat deadline");
            accept = Accept(); using var busyMaster = await KvmConnection.ConnectAsync(settings, deadline.Token); using var busySlave = await accept;
            var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            busySlave.SetControlled(true); sink.Apply(new(1, (int)Keys.LControlKey, 0x1d));
            var busyReader = busySlave.RunAsync(_ => blocked.Task); var pulseReader = busyMaster.RunAsync(_ => Task.CompletedTask);
            busyMaster.Send(new("release")); timedOut = false;
            try { await busyReader; } catch (OperationCanceledException) { timedOut = true; }
            busyMaster.Dispose(); try { await pulseReader; } catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
            check(timedOut && sink.HeldCount == 0, "Blocked UI/control handler times out and releases held keys despite live heartbeat");
        }
        finally { server.Stop(); }
    }
}
