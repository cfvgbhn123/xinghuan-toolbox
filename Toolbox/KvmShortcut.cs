namespace OrbitToolbox;

internal enum KvmShortcutMode { NumpadSequence, KeyChord }
// Master-only preference. Never serialized into a network message or interpreted on the slave.
internal sealed class KvmShortcutOptions
{
    public KvmShortcutMode Mode { get; set; }
    public string Digits { get; set; } = "753";
    public Keys Chord { get; set; } = Keys.Control | Keys.Alt | Keys.F12;
    public KvmShortcutOptions Copy() => (KvmShortcutOptions)MemberwiseClone();
    public string Hint => Mode == KvmShortcutMode.NumpadSequence ? "小键盘 " + Digits :
        ((Chord & Keys.Control) != 0 ? "Ctrl+" : "") + ((Chord & Keys.Alt) != 0 ? "Alt+" : "")
        + ((Chord & Keys.Shift) != 0 ? "Shift+" : "") + (Chord & Keys.KeyCode);
    public void Validate()
    {
        if (!Enum.IsDefined(Mode)) throw new IOException("快捷键类型无效。");
        if (Mode == KvmShortcutMode.NumpadSequence)
        {
            if (Digits == null || Digits.Length is < 2 or > 8 || !Digits.All(char.IsAsciiDigit))
                throw new IOException("小键盘序列请输入 2～8 位数字，例如 753。");
        }
        else if ((Chord & (Keys.Control | Keys.Alt)) == 0 || (Chord & Keys.KeyCode) is < Keys.Back or > Keys.OemClear
            || (Chord & Keys.KeyCode) is Keys.ControlKey or Keys.LControlKey or Keys.RControlKey or Keys.Menu or Keys.LMenu or Keys.RMenu
                or Keys.ShiftKey or Keys.LShiftKey or Keys.RShiftKey or Keys.LWin or Keys.RWin or Keys.Pause)
            throw new IOException("组合键需包含 Ctrl 或 Alt，再加一个普通按键；Ctrl+Alt+Pause 保留用于紧急恢复。");
    }
}
internal sealed class KvmShortcutRecognizer
{
    readonly KvmShortcutOptions options;
    readonly KvmSequence sequence;
    bool chordHeld, tabDown, cycleHeld, cycleCanceled;
    // Push retains its bool API; this marker distinguishes fixed cycling from the configurable toggle.
    public bool LastWasCycle { get; private set; }
    public KvmShortcutRecognizer(KvmShortcutOptions options)
    { options.Validate(); this.options = options.Copy(); sequence = new(options.Mode == KvmShortcutMode.NumpadSequence ? options.Digits : "753"); }
    static bool CycleModifiers(IReadOnlySet<int> physical) => physical.Any(v => v is 0x11 or 0xa2 or 0xa3)
        && !physical.Any(v => v is 0x10 or 0xa0 or 0xa1 or 0x12 or 0xa4 or 0xa5 or 0x5b or 0x5c);
    public bool Push(KvmInput input, long now, List<KvmInput> deliver, bool allowStart, IReadOnlySet<int> physical)
    {
        LastWasCycle = false;
        if (cycleHeld && !CycleModifiers(physical)) cycleCanceled = true;
        if (input.Kind == 1 && input.Code == (int)Keys.Tab)
        {
            if (input.Up)
            {
                tabDown = false;
                if (cycleHeld)
                {
                    cycleHeld = false;
                    bool activate = !cycleCanceled && CycleModifiers(physical);
                    cycleCanceled = false; LastWasCycle = activate;
                    return activate;
                }
            }
            else if (cycleHeld) return false; // Swallow Tab auto-repeat without additional switches.
            else if (!tabDown)
            {
                tabDown = true;
                if (CycleModifiers(physical) && !chordHeld)
                {
                    // A keypad prefix is replayed before Ctrl/Tab can change the target.
                    sequence.Flush(deliver); cycleHeld = true; cycleCanceled = false; return false;
                }
            }
        }
        if (options.Mode == KvmShortcutMode.NumpadSequence) return sequence.Push(input, now, deliver, allowStart);
        if (input.Kind != 1 || input.Code != (int)(options.Chord & Keys.KeyCode)) { deliver.Add(input); return false; }
        if (chordHeld) { if (input.Up) { chordHeld = false; return true; } return false; }
        bool ctrl = physical.Any(v => v is 0x11 or 0xa2 or 0xa3), alt = physical.Any(v => v is 0x12 or 0xa4 or 0xa5), shift = physical.Any(v => v is 0x10 or 0xa0 or 0xa1);
        if (!input.Up && ctrl == ((options.Chord & Keys.Control) != 0) && alt == ((options.Chord & Keys.Alt) != 0)
            && shift == ((options.Chord & Keys.Shift) != 0) && !physical.Any(v => v is 0x5b or 0x5c))
        { chordHeld = true; return false; }
        deliver.Add(input); return false;
    }
    public void Expire(long now, List<KvmInput> deliver) => sequence.Expire(now, deliver);
    public void Flush(List<KvmInput> deliver) => sequence.Flush(deliver);
    public void Reset() { sequence.Reset(); chordHeld = tabDown = cycleHeld = cycleCanceled = LastWasCycle = false; }
}

// Buffer complete taps so that the activation digits never reach either application.
// Scan codes distinguish the numeric keypad even with Num Lock off.
internal sealed class KvmSequence
{
    readonly int[] scans;
    public KvmSequence(string digits = "753")
    { int[] codes = [0x52, 0x4f, 0x50, 0x51, 0x4b, 0x4c, 0x4d, 0x47, 0x48, 0x49]; scans = digits.Select(d => codes[d - '0']).ToArray(); }
    readonly List<KvmInput> pending = [];
    KvmInput? held;
    int index, bypassScan;
    long last;
    internal const int TimeoutMs = 1200;
    public bool Push(KvmInput input, long now, List<KvmInput> deliver, bool allowStart = true)
    {
        Expire(now, deliver);
        if (bypassScan != 0 && input.Kind == 1 && input.Scan == bypassScan && !input.Extended)
        { deliver.Add(input); if (input.Up) bypassScan = 0; return false; }
        if (held != null && input.Kind == 1 && input.Scan == held.Scan && input.Extended == held.Extended)
        {
            if (!input.Up) { Flush(deliver); bypassScan = input.Scan; deliver.Add(input); return false; } // Preserve ordinary held-key repeats.
            pending.Add(input); held = null; last = now;
            if (index == scans.Length) { Reset(); return true; }
            return false;
        }
        if (input.Kind == 1 && !input.Up && !input.Extended && held == null && input.Scan == scans[index]
            && (index > 0 || allowStart))
        {
            pending.Add(input); held = input; index++; last = now; return false;
        }
        Flush(deliver);
        if (allowStart && input.Kind == 1 && !input.Up && !input.Extended && input.Scan == scans[0])
        { pending.Add(input); held = input; index = 1; last = now; }
        else deliver.Add(input);
        return false;
    }
    public void Expire(long now, List<KvmInput> deliver) { if (pending.Count > 0 && now - last >= TimeoutMs) Flush(deliver); }
    public void Flush(List<KvmInput> deliver) { deliver.AddRange(pending); Reset(); }
    public void Reset() { pending.Clear(); held = null; index = 0; last = 0; }
}
