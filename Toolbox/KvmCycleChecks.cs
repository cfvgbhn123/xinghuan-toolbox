using System.Net;
using System.Net.Sockets;

namespace OrbitToolbox;
internal static class KvmCycleChecks
{
    public static int Run()
    {
        string folder = Path.Combine(Path.GetTempPath(), "OrbitKvmCycle-" + Guid.NewGuid().ToString("N")); var log = new List<string>();
        void Check(bool valid, string name) { log.Add((valid ? "PASS " : "FAIL ") + name); if (!valid) throw new Exception(name); }
        void Until(Func<bool> condition)
        {
            var time = System.Diagnostics.Stopwatch.StartNew();
            while (!condition()) { Application.DoEvents(); Thread.Sleep(10); if (time.ElapsedMilliseconds > 8000) throw new TimeoutException("Cycle check timed out"); }
            Application.DoEvents();
        }
        static int Port() { var server = new TcpListener(IPAddress.Loopback, 0); server.Start(); int port = ((IPEndPoint)server.LocalEndpoint).Port; server.Stop(); return port; }
        try
        {
            var sent = new List<(int Target, string Type)>();
            using (var policy = new KvmMasterControl((index, message) => { sent.Add((index, message.Type)); return true; }, _ => true, () => 2, _ => { }, _ => { }, (_, _, _) => { }, (_, _) => { }, () => "753"))
            {
                policy.Cycle(); policy.Reply(1, new("acquired")); policy.Cycle(); policy.ReturnLocal(); policy.Reply(1, new("released"));
                Check(policy.ActiveIndex == 0 && !policy.HasPending && !sent.Any(e => e.Target == 2), "Return-local cancels queued next target while previous release is pending");
            }
            using var slave1 = new KvmService(Path.Combine(folder, "slave1"), false);
            using var slave2 = new KvmService(Path.Combine(folder, "slave2"), false);
            using var master = new KvmService(Path.Combine(folder, "master"), false);
            KvmTarget Configure(KvmService slave)
            {
                string code = slave.SlaveCode(); var settings = slave.Settings.Copy(); settings.Role = KvmRole.Slave; settings.Enabled = true;
                settings.Port = Port(); settings.BindAddress = "127.0.0.1"; slave.Apply(settings);
                return new() { Host = "127.0.0.1", Port = settings.Port, PairingCode = code };
            }
            var target1 = Configure(slave1); var target2 = Configure(slave2);
            var settings = master.Settings.Copy(); settings.Enabled = true; settings.Devices = [target1, target2]; master.Apply(settings);
            Until(() => master.ConnectedCount == 2 && slave1.Connected && slave2.Connected);
            Check(master.CurrentDeviceIndex == 0 && !slave1.RemoteActive && !slave2.RemoteActive, "Multiple paired slaves stay waiting until selected by master");
            master.Cycle(); Until(() => master.CurrentDeviceIndex == 1 && slave1.RemoteActive);
            Check(!slave2.RemoteActive, "Ctrl+Tab order enters slave 1 from local");
            master.Cycle(); Until(() => master.CurrentDeviceIndex == 2 && !slave1.RemoteActive && slave2.RemoteActive);
            Check(true, "Ctrl+Tab releases slave 1 before acquiring slave 2");
            master.Cycle(); Until(() => master.CurrentDeviceIndex == 0 && !slave1.RemoteActive && !slave2.RemoteActive);
            Check(true, "Ctrl+Tab wraps after final slave to master");
            master.Cycle(); Until(() => master.CurrentDeviceIndex == 1); master.Cycle(); Until(() => master.CurrentDeviceIndex == 2);
            master.Toggle(); Until(() => master.CurrentDeviceIndex == 0 && !slave2.RemoteActive);
            master.Toggle(); Until(() => master.CurrentDeviceIndex == 1 && slave1.RemoteActive);
            Check(true, "753 returns from any slave to local and defaults to first slave when local");
            slave2.Dispose(); Until(() => master.ConnectedCount == 1);
            Check(master.CurrentDeviceIndex == 1 && slave1.RemoteActive, "Unrelated slave disconnect does not interrupt selected slave");
            master.Cycle(); Until(() => master.CurrentDeviceIndex == 0 && !slave1.RemoteActive);
            master.Cycle(); Until(() => master.CurrentDeviceIndex == 1 && slave1.RemoteActive);
            Check(true, "Cycling skips offline target while always including master");
            master.ReturnLocal(); Until(() => !master.RemoteActive && !slave1.RemoteActive);
            Check(new KvmStore(Path.Combine(folder, "master")).Load().Devices.Count == 2, "Ordered target list persists on master only");
            var off = master.Settings.Copy(); off.Enabled = false; master.Apply(off);
            using var single = new KvmService(Path.Combine(folder, "single"), false);
            settings = single.Settings.Copy(); settings.Enabled = true; settings.Devices = [target1]; single.Apply(settings);
            Until(() => single.Connected && slave1.Connected); single.Cycle(); Until(() => single.CurrentDeviceIndex == 1 && slave1.RemoteActive);
            single.Cycle(); Until(() => single.CurrentDeviceIndex == 0 && !slave1.RemoteActive);
            Check(true, "One-slave configuration cycles exactly master-slave1-master");
            return 0;
        }
        catch (Exception ex) { log.Add(ex.ToString()); return 1; }
        finally { File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "kvm-cycle-checks.txt"), log); if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }
}
