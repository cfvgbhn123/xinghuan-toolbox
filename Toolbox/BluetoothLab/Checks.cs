using System.Buffers.Binary;
using System.Text;
namespace OrbitBleLab;
internal static class Checks
{
    static byte[] Frame(byte opcode, byte value = 0) { byte[] frame = new byte[18]; frame[0] = 0x43; frame[1] = opcode; frame[2] = value; return frame; }
    static byte[] Pair(byte seed) { byte[] frame = Frame(0x67); for (int i = 2; i < 18; i++) frame[i] = (byte)(seed + i); return frame; }
    public static int Run()
    {
        var lines = new List<string>(); int failed = 0;
        string folder = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "OrbitBleChecks-" + Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(folder);
        void Check(bool condition, string name) { if (!condition) throw new Exception(name); lines.Add("PASS " + name); }
        try
        {
            var ad = new AdvertisingIntent();
            Check(!ad.Desired && !ad.Running, "Advertising starts with neither user intent nor an active OS state");
            ad.Start(); Check(ad.Desired && !ad.Running, "Start records user intent while awaiting the OS Started event");
            ad.Unavailable(); Check(ad.Desired && !ad.Running, "Transient Aborted preserves the user's Start intent");
            Check(ad.Started() && ad.Desired && ad.Running, "Started after Aborted restores active state before signaling the one-time pairing callback");
            Check(!ad.Started() && ad.Running, "Duplicate Started does not retrigger a one-time pairing callback");
            ad.Stop(); Check(!ad.Desired && !ad.Running, "User Stop clears intent and active state together");
            Check(!ad.Started() && !ad.Running && !ad.Desired, "A late Started after Stop cannot restore advertising or trigger pairing");
            ad.Unavailable(); Check(!ad.Started() && !ad.Running, "Aborted and late Started remain stopped after an explicit Stop");
            ad.Start(); Check(ad.Started(), "A later explicit Start can establish a fresh active state");
            ad.Unavailable(); Check(ad.Desired && !ad.Running && ad.Started(), "A later transient failure can recover without losing user intent");
            var store = new PairStore(folder); DateTimeOffset time = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero); var protocol = new LabProtocol(store, () => time);
            var first = Pair(20); var other = Pair(80);
            Check(protocol.Process("a", first).Notification?[2] == 3 && !protocol.HasPairedClient, "Default rejects new pairing and persists no client");
            Check(protocol.Process("a", Frame(0x40, 1)).SafeAction is null && !protocol.Power, "An unauthenticated session cannot trigger even a safe display action");
            protocol.OpenWindow(); Check(protocol.WindowSeconds == 60, "Local window opens for sixty seconds");
            time = time.AddSeconds(61); Check(protocol.Process("a", first).Notification?[2] == 3 && !protocol.HasPairedClient, "An expired pairing window is not automatically renewed");
            protocol.OpenWindow(); var accepted = protocol.Process("a", first);
            Check(accepted.Notification is { Length: 18 } && accepted.Notification[0] == 0x43 && accepted.Notification[1] == 0x63 && accepted.Notification[2] == 1 && accepted.FollowupNotification?[2] == 2, "The first window client receives the observed request then success notifications");
            Check(protocol.HasPairedClient && protocol.WindowSeconds == 0, "First-client registration atomically closes the local window");
            Check(protocol.Process("b", other).Notification?[2] == 3, "A second client cannot replace the one stored registration");
            string file = Path.Combine(folder, "paired-client.dpapi"); byte[] ciphertext = File.ReadAllBytes(file);
            Check(ciphertext.AsSpan().IndexOf(first.AsSpan(2)) < 0 && !Encoding.UTF8.GetString(ciphertext).Contains(Convert.ToHexString(first.AsSpan(2)), StringComparison.Ordinal), "Client registration is DPAPI ciphertext rather than a printable identifier");
            var recreated = new LabProtocol(new PairStore(folder), () => time);
            Check(recreated.HasPairedClient && recreated.Process("new-session", first).Notification?[2] == 4, "Saved client resumes with paired status after protocol recreation");
            Check(recreated.Process("old-session", Frame(0x40, 1)).SafeAction is null, "Authorization belongs to the restored session, not every connection");
            Check(recreated.Process("new-session", Frame(0x40, 1)).SafeAction == "show_toolbox" && recreated.Power, "On maps only to show_toolbox and changes internal test state");
            var state = recreated.Process("new-session", Frame(0x44)).Notification!;
            Check(state.Length == 18 && state[1] == 0x45 && state[2] == 1 && state[3] == 2 && state[7] == 255 && state[8] == 50 && BinaryPrimitives.ReadUInt16BigEndian(state.AsSpan(9)) == 4000 && state.AsSpan(11).ContainsAnyExcept((byte)0) == false, "State reply follows documented field offsets with declared test-only values");
            Check(recreated.Process("new-session", Frame(0x40, 2)).SafeAction == "show_lab" && !recreated.Power, "Off maps only to show_lab rather than shutdown, lock or device control");
            byte[] serial = recreated.Process("new-session", Frame(0x5e)).Notification!;
            Check(serial[1] == 0x5f && Encoding.ASCII.GetString(serial, 2, 12) == "ORBIT-LAB-01", "Serial response carries a distinct local ORBIT test identity");
            foreach (byte opcode in new byte[] { 0x52, 0x5c, 0x41, 0xff }) Check(recreated.Process("new-session", Frame(opcode)).Message.StartsWith("unsupported", StringComparison.Ordinal), "Unverified field or command is explicitly unsupported: " + opcode.ToString("X2"));
            Check(recreated.Process("new-session", new byte[] { 0x43, 0x44 }).Notification is null, "Malformed lengths are rejected");
            var invalid = Frame(0x40, 1); invalid[17] = 7; Check(recreated.Process("new-session", invalid).SafeAction is null, "Unobserved control parameters are rejected");
            recreated.Disconnect("new-session"); Check(recreated.Process("new-session", Frame(0x40, 1)).SafeAction is null, "Disconnect revokes session authorization");
            recreated.Process("second-session", first); recreated.Stop(); Check(recreated.Process("second-session", Frame(0x40, 1)).SafeAction is null && recreated.WindowSeconds == 0, "Stopping revokes authorization and closes the pairing window");
            recreated.Forget(); Check(!recreated.HasPairedClient && !File.Exists(file), "Forget removes local registration and leaves the window closed");
            store.Save(first.AsSpan(2).ToArray()); ciphertext = File.ReadAllBytes(file); ciphertext[ciphertext.Length / 2] ^= 1; File.WriteAllBytes(file, ciphertext);
            bool corrupted = false; try { store.Load(); } catch { corrupted = true; } Check(corrupted, "DPAPI rejects a tampered registration file");
            File.WriteAllBytes(file, new byte[4097]); bool oversized = false; try { store.Load(); } catch { oversized = true; } Check(oversized, "Oversized registration files are rejected before decryption");
            Check(!accepted.Message.Contains(Convert.ToHexString(first.AsSpan(2)), StringComparison.Ordinal), "Protocol messages do not contain the client identifier");
        }
        catch (Exception ex) { failed++; lines.Add("FAIL " + ex.GetType().Name + " / " + ex.Message); }
        finally
        {
            lines.Add("RESULT " + (failed == 0 ? "PASS" : "FAIL") + "; pure simulated protocol and DPAPI checks only; no radio APIs, advertisements, connections or real device actions.");
            File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "ble-lab-self-test.txt"), lines);
            if (folder.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) && Path.GetFileName(folder).StartsWith("OrbitBleChecks-", StringComparison.Ordinal)) Directory.Delete(folder, true);
        }
        return failed == 0 ? 0 : 1;
    }
}
