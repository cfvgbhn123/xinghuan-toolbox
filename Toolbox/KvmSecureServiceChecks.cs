using System.Security.AccessControl;
using System.Security.Principal;

namespace OrbitToolbox;

internal static class KvmSecureServiceChecks
{
    internal static void Run(Action<bool, string> check)
    {
        const string owner = "S-1-5-21-100-200-300-1001";
        check(KvmSecureWorker.ParseArguments(["--kvm-secure-worker", "1", owner, "2147483646"], out int session, out string sid, out int parent)
            && session == 1 && sid == owner && parent == 2147483646, "Secure worker accepts only the fixed session/SID/parent command shape");
        check(!KvmSecureWorker.ParseArguments(["--kvm-secure-worker", "1", owner + ";cmd", "4"], out _, out _, out _)
            && !KvmSecureWorker.ParseArguments(["--kvm-secure-worker", "0", owner, "4"], out _, out _, out _)
            && !KvmSecureWorker.ParseArguments(["--kvm-secure-worker", "1", "S-1-5-18", "4"], out _, out _, out _)
            && !KvmSecureWorker.ParseArguments(["--kvm-secure-worker", "1", owner, "4", "other.exe"], out _, out _, out _),
            "Secure worker rejects SYSTEM owners, session zero, SID injection and extra executable arguments");
        check(!KvmSecureNative.TrustedImage(Path.Combine(Path.GetTempPath(), "OrbitToolbox.exe")), "Service and worker reject helpers outside the exact protected installation");
        var descriptor = new RawSecurityDescriptor(KvmSecureNative.PipeSecuritySddl(owner));
        var entries = descriptor.DiscretionaryAcl!.Cast<CommonAce>().ToArray();
        check(entries.Length == 2 && entries.All(a => a.AceQualifier == AceQualifier.AccessAllowed)
            && entries.Select(a => a.SecurityIdentifier.Value).Order().SequenceEqual(new[] { "S-1-5-18", owner }.Order())
            && (descriptor.ControlFlags & ControlFlags.DiscretionaryAclProtected) != 0,
            "Secure pipe DACL grants only SYSTEM and the configured owner with inheritance disabled");
        using (var identity = WindowsIdentity.GetCurrent())
            if (!identity.IsSystem) check(KvmSecureService.Run() == 5 && KvmSecureWorker.Run(["--kvm-secure-worker", "1", owner, "4"]) == 5,
                "Ordinary app processes cannot enter the SYSTEM service or desktop worker roles");
        var events = new List<string>(); var injected = new List<KvmInput>();
        Action<KvmInput> apply = input => { events.Add("input"); injected.Add(input); };
        Action release = () => events.Add("release"), probe = () => events.Add("probe");
        var inputFrame = new KvmMessage("input", new(1, 0x41, 0x1e));
        check(KvmSecureWorker.Dispatch(inputFrame, apply, release, probe) == null && injected.Single() == inputFrame.Input && events.SequenceEqual(new[] { "probe", "input" }),
            "Secure input is probed and injected intact without recording credentials");
        events.Clear(); check(KvmSecureWorker.Dispatch(new("ping"), apply, release, probe)?.Type == "pong" && events.SequenceEqual(new[] { "probe" }),
            "Heartbeat probes the current desktop and returns pong without injecting input");
        events.Clear(); KvmSecureWorker.Dispatch(new("release"), apply, release, probe);
        check(events.SequenceEqual(new[] { "probe", "release" }), "Explicit release follows the same desktop ownership check");
        bool invalid = false; try { KvmSecureWorker.Dispatch(new("input", new(1, 999)), apply, release, probe); } catch (IOException) { invalid = true; }
        bool command = false; try { KvmSecureWorker.Dispatch(new("launch"), apply, release, probe); } catch (IOException) { command = true; }
        check(invalid && command && injected.Count == 1, "Malformed input and arbitrary commands never reach secure injection");
        events.Clear(); bool failedProbe = false;
        try { KvmSecureWorker.Dispatch(inputFrame, apply, release, () => throw new IOException("Probe failed")); } catch (IOException) { failedProbe = true; }
        check(failedProbe && events.Count == 0, "A failed desktop probe prevents all input dispatch");

        int opened = 0; string desktopName = "Default"; var names = new Dictionary<nint, string>();
        var closed = new List<nint>(); var attached = new List<nint>(); int releases = 0;
        var api = new KvmSecureNative.DesktopApi(
            () => { nint handle = ++opened; names[handle] = desktopName; return handle; },
            handle => names[handle], handle => { attached.Add(handle); return true; }, handle => closed.Add(handle), () => 99, () => "WinSta0");
        using (var desktop = new KvmSecureNative.Desktop(() => releases++, api))
        {
            desktop.Probe(); desktop.Probe(); desktopName = "Winlogon"; desktop.Probe();
            check(attached.SequenceEqual(new nint[] { 1, 3 }) && closed.SequenceEqual(new nint[] { 2, 1 }) && releases == 2,
                "Desktop transition releases held input, closes replaced/duplicate handles and stays on the input desktop");
            bool otherThread = Task.Run(() => { try { desktop.Probe(); return false; } catch (InvalidOperationException) { return true; } }).GetAwaiter().GetResult();
            check(otherThread && opened == 3, "Cross-thread desktop access is rejected before any native desktop call");
        }
        check(closed.SequenceEqual(new nint[] { 2, 1, 4, 3 }) && attached.Last() == 99 && releases == 3,
            "Desktop disposal releases held input, detaches and closes its final owned handle exactly once");
        closed.Clear(); bool attachFailed = false;
        using (var desktop = new KvmSecureNative.Desktop(() => { }, api with { Attach = _ => false }))
            try { desktop.Probe(); } catch (System.ComponentModel.Win32Exception) { attachFailed = true; }
        check(attachFailed && closed.Count == 2 && closed.Distinct().Count() == 2, "Failed desktop attachment and cleanup retry close every unadopted handle");
        CleanupDesktopChecks(check);
        string block = KvmSecureNative.BuildWorkerEnvironment(["SystemRoot=C:\\Windows", "DOTNET_BUNDLE_EXTRACT_BASE_DIR=C:\\Users\\Public\\untrusted",
            "dotnet_bundle_extract_base_dir=Z:\\other", "=C:=C:\\Windows", "PATH=C:\\Windows\\System32"]);
        string[] environment = block.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        string[] extraction = environment.Where(entry => entry.StartsWith("DOTNET_BUNDLE_EXTRACT_BASE_DIR=", StringComparison.OrdinalIgnoreCase)).ToArray();
        check(extraction.SequenceEqual(new[] { "DOTNET_BUNDLE_EXTRACT_BASE_DIR=" + KvmSecureNative.ProtectedBundlePath })
            && KvmSecureNative.ProtectedBundlePath == Path.Combine(Path.GetDirectoryName(KvmSecureNative.ProtectedExecutablePath)!, ".bundle"),
            "Worker environment replaces all supplied bundle extraction paths with the fixed protected installation directory before process creation");
        check(block.EndsWith("\0\0", StringComparison.Ordinal) && environment.SequenceEqual(environment.Order(StringComparer.OrdinalIgnoreCase))
            && environment.Contains("=C:=C:\\Windows") && environment.Contains("SystemRoot=C:\\Windows") && environment.Contains("PATH=C:\\Windows\\System32"),
            "Worker environment retains system variables and drive state with sorted double-NUL-terminated Unicode entries");
        bool embeddedNull = false;
        try { KvmSecureNative.BuildWorkerEnvironment(["PATH=safe\0DOTNET_BUNDLE_EXTRACT_BASE_DIR=unsafe"]); } catch (IOException) { embeddedNull = true; }
        check(embeddedNull, "Worker environment refuses embedded-NUL entries instead of accepting injected variables");

    }
    static void CleanupDesktopChecks(Action<bool, string> check)
    {
        string active = "Default", bound = "Default"; int opened = 0;
        var names = new Dictionary<nint, string>(); var closed = new List<nint>();
        var successfulUps = new List<(KvmInput Input, string Desktop)>(); int attemptedUps = 0;
        var sink = new KvmInputSink(input =>
        {
            if (!input.Up) return;
            attemptedUps++;
            if (bound != active) throw new System.ComponentModel.Win32Exception(5, "Inactive simulated desktop");
            successfulUps.Add((input, bound));
        });
        var api = new KvmSecureNative.DesktopApi(
            () => { nint handle = ++opened; names[handle] = active; return handle; },
            handle => names[handle], handle => { bound = handle == 99 ? "Default" : names[handle]; return true; },
            handle => closed.Add(handle), () => 99, () => "WinSta0");
        using (var desktop = new KvmSecureNative.Desktop(sink.ReleaseAll, api))
        {
            desktop.Probe();
            sink.Apply(new(1, 0xa2, 0x1d)); sink.Apply(new(3, 1));
            active = "Winlogon"; // Input read is cancelled/disconnected before the next frame or ping.
            desktop.ReleaseOnInputDesktop();
            check(sink.HeldCount == 0 && successfulUps.Count == 2 && successfulUps.All(e => e.Desktop == "Winlogon")
                && successfulUps.Any(e => e.Input.Kind == 1) && successfulUps.Any(e => e.Input.Kind == 3),
                "Disconnect after an idle lock transition attaches Winlogon before releasing held Ctrl and mouse button");
            sink.Apply(new(1, 0xa2, 0x1d)); sink.Apply(new(3, 1));
            active = "Default"; // Service shutdown can also precede the next desktop probe.
        }
        check(sink.HeldCount == 0 && successfulUps.Count == 4 && successfulUps.Skip(2).All(e => e.Desktop == "Default")
            && attemptedUps == 4 && closed.Count == opened && closed.Distinct().Count() == closed.Count,
            "Worker disposal after unlock releases held input on Default and closes every desktop handle once");

        int fallbackReleases = 0; bool unavailable = false;
        var fallbackApi = api with { Open = () => unavailable ? 0 : api.Open() };
        using (var desktop = new KvmSecureNative.Desktop(() => fallbackReleases++, fallbackApi))
        {
            desktop.Probe(); unavailable = true;
            int before = fallbackReleases; desktop.ReleaseOnInputDesktop();
            check(fallbackReleases == before + 1, "Cleanup still attempts the last-desktop release when the new input desktop cannot be opened");
        }
        bool otherThreadRejected = false;
        using (var desktop = new KvmSecureNative.Desktop(() => { }, api))
        {
            otherThreadRejected = Task.Run(() =>
            {
                try { desktop.ReleaseOnInputDesktop(); return false; }
                catch (InvalidOperationException) { return true; }
            }).GetAwaiter().GetResult();
        }
        check(otherThreadRejected, "Disconnect cleanup rejects a different thread before probing or releasing input");
    }

}
