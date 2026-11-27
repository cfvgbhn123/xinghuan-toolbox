using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Microsoft.Win32;

namespace OrbitToolbox;

internal static class KvmSessionChecks
{
    public static void Run(Action<bool, string> check)
    {
        string folder = Path.Combine(Path.GetTempPath(), "OrbitKvmSession-" + Guid.NewGuid().ToString("N"));
        bool available = true, failInjection = false;
        var injected = new ConcurrentQueue<KvmInput>(); var replies = new ConcurrentQueue<string>();
        void Until(Func<bool> condition)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (!condition()) { Application.DoEvents(); Thread.Sleep(5); if (watch.ElapsedMilliseconds > 9000) throw new TimeoutException("Session recovery check timed out"); }
            Application.DoEvents();
        }
        void Wait(Task task) { Until(() => task.IsCompleted); task.GetAwaiter().GetResult(); }
        static int Port() { var server = new TcpListener(IPAddress.Loopback, 0); server.Start(); int port = ((IPEndPoint)server.LocalEndpoint).Port; server.Stop(); return port; }
        using var slave = new KvmService(folder, false, new(input =>
        {
            if (Volatile.Read(ref failInjection)) throw new IOException("Simulated unavailable desktop");
            injected.Enqueue(input);
        }, () => Volatile.Read(ref available)));
        KvmConnection? peer = null; Task? running = null;
        try
        {
            string code = slave.SlaveCode(); var settings = slave.Settings.Copy(); settings.Enabled = true; settings.Role = KvmRole.Slave;
            settings.BindAddress = "127.0.0.1"; settings.Port = Port(); slave.Apply(settings);
            var target = new KvmSettings { Enabled = true, Host = "127.0.0.1", Port = settings.Port, PairingCode = code };
            void Connect()
            {
                var connecting = KvmConnection.ConnectAsync(target, CancellationToken.None); Wait(connecting); peer = connecting.Result;
                running = peer.RunAsync(message => { replies.Enqueue(message.Type); return Task.CompletedTask; }); Until(() => slave.Connected);
            }
            void Acquire() { replies.Clear(); peer!.Send(new("acquire")); Until(() => replies.Contains("acquired") && slave.RemoteActive); }
            Connect(); Acquire();
            Volatile.Write(ref available, false); slave.SessionChanged(SessionSwitchReason.SessionLock);
            Until(() => replies.Contains("released") && !slave.RemoteActive);
            check(slave.Connected && peer!.IsOpen, "Locking without an input service releases control while preserving the authenticated connection");
            replies.Clear(); peer!.Send(new("acquire")); Until(() => replies.Contains("released"));
            check(!slave.RemoteActive && peer.IsOpen, "Unavailable lock desktop refuses acquire without falsely acknowledging control or dropping TLS");
            Volatile.Write(ref available, true); slave.SessionChanged(SessionSwitchReason.SessionUnlock); Acquire();
            check(slave.Connected && slave.RemoteActive, "Unlock restores control availability on the original connection");
            Volatile.Write(ref failInjection, true); replies.Clear(); peer.Send(new("input", new(1, (int)Keys.A, 0x1e)));
            Until(() => replies.Contains("released") && !slave.RemoteActive);
            check(peer.IsOpen && slave.Connected, "Input rejection is separated from network failure and returns control without destroying TLS");
            Volatile.Write(ref failInjection, false); Acquire();
            slave.SessionChanged(SessionSwitchReason.SessionLock); replies.Clear();
            peer.Send(new("input", new(1, (int)Keys.B, 0x30))); peer.Send(new("input", new(1, (int)Keys.B, 0x30, 2)));
            Until(() => injected.Any(input => input.Code == (int)Keys.B && input.Up));
            check(slave.RemoteActive && peer.IsOpen && !replies.Contains("released"), "Ready secure input keeps the same control session through lock and accepts ordered input through the injected sink");
            slave.SessionChanged(SessionSwitchReason.SessionUnlock);
            peer.Dispose(); Until(() => !slave.Connected); try { Wait(running!); } catch (Exception) { }
            slave.RestartSlaveListenerForChecks(); Connect(); Acquire();
            check(slave.Connected && slave.RemoteActive && slave.Settings.Enabled, "A restarted slave listener accepts a fresh authenticated session without toggling saved KVM settings");
            using var master = new KvmService(Path.Combine(folder, "master"), false);
            peer.Dispose(); Until(() => !slave.Connected); try { Wait(running!); } catch (Exception) { }
            var masterSettings = target.Copy(); master.Apply(masterSettings); Until(() => master.Connected && slave.Connected);
            master.SessionChanged(SessionSwitchReason.SessionLock); Until(() => !slave.Connected);
            master.SessionChanged(SessionSwitchReason.SessionUnlock); Until(() => master.Connected && slave.Connected);
            check(!master.RemoteActive && master.CurrentDeviceIndex == 0, "Master unlock rebuilds its connection and returns local without retaining stale physical modifier state");
        }
        finally
        {
            peer?.Dispose(); slave.Dispose();
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
        using var control = new KvmMasterControl((_, _) => true, _ => true, () => 1, _ => { }, _ => { }, (_, _, _) => { }, (_, _) => { }, () => "753");
        control.Toggle(); control.Reply(1, new("released"));
        check(!control.Active && !control.HasPending, "A slave release while acquire is pending cancels the request without disconnecting");
        control.Toggle(); control.Reply(1, new("acquired")); control.Reply(1, new("released"));
        check(!control.Active && !control.HasPending, "A voluntary slave release restores master routing without waiting for a network timeout");
    }
}
