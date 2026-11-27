namespace OrbitToolbox;

// Pure shortcut checks: no hooks, windows, network, or native key injection.
internal static class KvmShortcutChecks
{
    sealed class Harness(KvmShortcutOptions? options = null)
    {
        public readonly KvmShortcutRecognizer Recognizer = new(options ?? new());
        public readonly List<KvmInput> Delivered = [];
        public readonly HashSet<int> Physical = [];
        public int Cycles, Toggles;
        long time;
        public bool Key(int code, int scan, bool up = false, bool extended = false)
        {
            if (up) Physical.Remove(code); else Physical.Add(code);
            bool allowStart = Physical.Count <= 1 && !Physical.Any(v => v is 0x10 or 0xa0 or 0xa1 or 0x11 or 0xa2 or 0xa3 or 0x12 or 0xa4 or 0xa5 or 0x5b or 0x5c);
            bool activated = Recognizer.Push(new(1, code, scan, (up ? 2 : 0) | (extended ? 1 : 0)), ++time, Delivered, allowStart, Physical);
            if (activated) { if (Recognizer.LastWasCycle) Cycles++; else Toggles++; }
            return activated;
        }
        public bool Tap(int code, int scan, bool extended = false)
        { bool first = Key(code, scan, extended: extended); return Key(code, scan, true, extended) || first; }
        public void Ctrl(bool up = false, int code = 0xa2) => Key(code, 0x1d, up, code == 0xa3);
        public bool Tab(bool up = false) => Key((int)Keys.Tab, 0x0f, up);
    }
    public static int Run()
    {
        var log = new List<string>();
        void Check(bool condition, string name)
        { log.Add((condition ? "PASS " : "FAIL ") + name); if (!condition) throw new Exception(name); }
        try
        {
            var h = new Harness(); h.Ctrl();
            Check(!h.Tab() && !h.Tab() && !h.Tab() && h.Cycles == 0 && h.Delivered.Count == 1, "Ctrl+Tab down and auto-repeat are swallowed without switching early");
            Check(h.Tab(true) && h.Recognizer.LastWasCycle && h.Cycles == 1 && h.Toggles == 0 && h.Delivered.Count == 1, "Ctrl+Tab release activates the independent cycle result exactly once");
            h.Tab(); h.Tab(); h.Tab(true); h.Tab(); h.Tab(true); h.Ctrl(true);
            Check(h.Cycles == 3 && h.Toggles == 0 && h.Delivered.Count == 2 && h.Delivered[0].Code == 0xa2 && !h.Delivered[0].Up && h.Delivered[1].Up,
                "Holding Ctrl permits one cycle per Tab tap while Ctrl down/up remain deliverable");
            Check(!h.Recognizer.LastWasCycle, "Cycle result marker resets on the next ordinary input");
            foreach (int ctrl in new[] { 0x11, 0xa2, 0xa3 })
            {
                h = new(); h.Ctrl(code: ctrl); h.Tab(); h.Tab(true); h.Ctrl(true, ctrl);
                Check(h.Cycles == 1 && h.Delivered.Count == 2 && h.Delivered.All(e => e.Code == ctrl), "Generic/left/right Ctrl works and is forwarded: " + ctrl);
            }
            h = new(); h.Ctrl(); h.Ctrl(code: 0xa3); h.Tab(); h.Ctrl(true); h.Tab(true); h.Ctrl(true, 0xa3);
            Check(h.Cycles == 1 && h.Delivered.Count == 4, "Releasing one of two held Ctrl keys keeps the other Ctrl eligible");
            h = new(); h.Tap((int)Keys.Tab, 0x0f);
            Check(h.Cycles == 0 && h.Toggles == 0 && h.Delivered.Count == 2 && h.Delivered.All(e => e.Code == (int)Keys.Tab), "Ordinary Tab remains ordinary input");
            foreach (int modifier in new[] { 0xa0, 0xa1, 0x10, 0xa4, 0xa5, 0x12, 0x5b, 0x5c })
            {
                h = new(); h.Ctrl(); h.Key(modifier, 0x38); h.Tab(); h.Tab(true);
                Check(h.Cycles == 0 && h.Delivered.Count(e => e.Code == (int)Keys.Tab) == 2, "Shift/Alt/Windows with Ctrl+Tab does not cycle: " + modifier);
            }
            h = new(); h.Key(0xa4, 0x38); h.Tab(); h.Tab(true);
            Check(h.Cycles == 0 && h.Toggles == 0 && h.Delivered.Count == 3, "Alt+Tab is never intercepted as a cycle");
            h = new(); h.Tab(); h.Ctrl(); h.Tab(); h.Tab(true); h.Ctrl(true);
            Check(h.Cycles == 0 && h.Delivered.Count(e => e.Code == (int)Keys.Tab) == 3, "Pressing Ctrl during an existing ordinary Tab hold cannot start a cycle from auto-repeat");
            h = new(); h.Ctrl(); h.Tab(); h.Ctrl(true); h.Tab(true);
            Check(h.Cycles == 0 && h.Delivered.Count == 2 && h.Delivered.All(e => e.Code == 0xa2), "Releasing Ctrl first cancels the cycle but still consumes the captured Tab up");
            h = new(); h.Ctrl(); h.Tab(); h.Key(0xa4, 0x38); h.Key(0xa4, 0x38, true); h.Tab(true);
            Check(h.Cycles == 0 && h.Delivered.All(e => e.Code != (int)Keys.Tab), "Introducing Alt during a captured Tab cancels it even if Alt is released before Tab");
            h = new(); h.Tap(0x67, 0x47); h.Tap(0x65, 0x4c); h.Tap(0x63, 0x51);
            Check(h.Toggles == 1 && h.Cycles == 0 && !h.Recognizer.LastWasCycle && h.Delivered.Count == 0, "Default keypad 753 remains a separate toggle shortcut");
            h = new(); h.Tap(0x67, 0x47); h.Ctrl();
            Check(h.Delivered.Count == 3 && h.Delivered[0].Scan == 0x47 && !h.Delivered[0].Up && h.Delivered[1].Up && h.Delivered[2].Code == 0xa2,
                "Ctrl down flushes buffered keypad prefix taps before the modifier is delivered");
            h.Tab(); h.Tab(true); h.Ctrl(true);
            Check(h.Cycles == 1 && h.Toggles == 0 && h.Delivered.Count == 4, "Cycle after a keypad prefix swallows only Tab and preserves Ctrl release");
            h = new(new() { Digits = "8642" });
            h.Tap(0x68, 0x48); h.Tap(0x66, 0x4d); h.Tap(0x64, 0x4b); h.Tap(0x62, 0x50);
            h.Ctrl(); h.Tab(); h.Tab(true); h.Ctrl(true);
            Check(h.Toggles == 1 && h.Cycles == 1 && h.Delivered.Count == 2, "Custom keypad sequence and fixed cycling work independently");
            h = new(new() { Mode = KvmShortcutMode.KeyChord, Chord = Keys.Control | Keys.Alt | Keys.F12 });
            h.Ctrl(); h.Key(0xa4, 0x38); h.Key((int)Keys.F12, 0x58); h.Key((int)Keys.F12, 0x58); h.Key((int)Keys.F12, 0x58, true);
            h.Key(0xa4, 0x38, true); h.Tab(); h.Tab(); h.Tab(true); h.Ctrl(true);
            Check(h.Toggles == 1 && h.Cycles == 1 && h.Delivered.Count == 4 && h.Delivered.All(e => e.Code != (int)Keys.Tab && e.Code != (int)Keys.F12),
                "Configured Ctrl+Alt+F12 and fixed Ctrl+Tab retain separate results and consume all trigger repeats");
            h = new(); h.Ctrl(); h.Tab(); h.Recognizer.Reset(); h.Ctrl(true); h.Tab(true);
            Check(h.Cycles == 0 && !h.Recognizer.LastWasCycle, "Reset cancels an in-progress fixed cycle");
            return 0;
        }
        catch (Exception ex) { log.Add(ex.ToString()); return 1; }
        finally { File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "kvm-shortcut-checks.txt"), log); }
    }
}
