namespace OrbitToolbox;

internal static class KvmCaptureChecks
{
    public static void Run(Action<bool, string> check)
    {
        static void Wait(Task task) => task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        var local = new List<KvmInput>(); var outgoing = new List<KvmInput>(); int failures = 0;
        var ctrl = new KvmInput(1, (int)Keys.LControlKey, 0x1d);
        var left = new KvmInput(3, 1);
        using (var capture = new KvmCapture(input => { outgoing.Add(input); return false; }, () => { }, () => failures++,
            injectLocal: local.Add, listenToNativeInput: false))
        {
            Wait(capture.SimulateInputForChecksAsync(ctrl, left));
            capture.SetRemote(true);
            Wait(capture.SimulateInputForChecksAsync()); // Same-dispatcher barrier after activation.
            check(outgoing.Count == 1 && outgoing[0] == ctrl && failures == 1,
                "Failed acquire stops transferring held Ctrl before the held mouse button");
            check(local.Count == 2 && local.All(input => input.Up) && local.Any(input => input.Kind == 1) && local.Any(input => input.Kind == 3),
                "Failed held-input transfer injects only the original local releases and cannot stick a local button down");
            Wait(capture.SimulateInputForChecksAsync(ctrl with { Flags = 2 }, left with { Flags = 2 },
                new(1, (int)Keys.A, 0x1e), new(1, (int)Keys.A, 0x1e, 2)));
            check(outgoing.Count == 1 && local.Count == 2,
                "After transfer failure, physical releases are suppressed and new typing stays local");
        }

        foreach (bool flushWithMouse in new[] { false, true })
        {
            local.Clear(); outgoing.Clear(); failures = 0;
            using var capture = new KvmCapture(input => { outgoing.Add(input); return false; }, () => { }, () => failures++,
                injectLocal: local.Add, listenToNativeInput: false);
            capture.SetRemote(true);
            var prefix = new KvmInput(1, (int)Keys.NumPad7, 0x47);
            Wait(capture.SimulateInputForChecksAsync(prefix, prefix with { Flags = 2 }));
            Wait(capture.SimulateInputForChecksAsync(flushWithMouse ? left : new(1, (int)Keys.A, 0x1e)));
            check(outgoing.Count == 1 && outgoing[0] == prefix && local.Count == 0 && failures == 1,
                flushWithMouse ? "Mouse-triggered prefix flush stops at disconnect without replaying its remaining key-up locally"
                    : "Keyboard prefix flush stops at disconnect without replaying its remaining key-up or ordinary key locally");
        }
    }
}
