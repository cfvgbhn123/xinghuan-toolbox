using System.ComponentModel;
using System.Runtime.InteropServices;

namespace OrbitToolbox;

internal static class KvmNative
{
    [StructLayout(LayoutKind.Sequential)] internal struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] internal struct KeyboardHook { public uint Vk, Scan, Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)] internal struct MouseHook { public Point Position; public uint Data, Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)] struct MouseInput { public int X, Y; public uint Data, Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)] struct KeyboardInput { public ushort Vk, Scan; public uint Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Explicit)] struct InputUnion { [FieldOffset(0)] public MouseInput Mouse; [FieldOffset(0)] public KeyboardInput Keyboard; }
    [StructLayout(LayoutKind.Sequential)] struct Input { public uint Type; public InputUnion Value; }
    internal delegate nint HookProc(int code, nint message, nint data);
    [DllImport("user32.dll", SetLastError = true)] internal static extern nint SetWindowsHookExW(int type, HookProc callback, nint module, uint thread);
    [DllImport("user32.dll")] internal static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] internal static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] internal static extern nint GetModuleHandleW(string? name);
    [DllImport("user32.dll")] internal static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] internal static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] internal static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint count, Input[] inputs, int size);
    internal static void Send(KvmInput e)
    {
        if (!e.Valid) throw new IOException("无效 KVM 输入数据。");
        Input input;
        if (e.Kind == 1)
        {
            bool scan = e.Scan != 0 && e.Code != (int)Keys.Pause;
            input = new() { Type = 1, Value = new() { Keyboard = new() { Vk = scan ? (ushort)0 : (ushort)e.Code,
                Scan = (ushort)e.Scan, Flags = (uint)e.Flags | (scan ? 8u : 0u) } } };
        }
        else if (e.Kind == 2)
            input = new() { Type = 0, Value = new() { Mouse = new() { X = e.X, Y = e.Y, Flags = 1 } } };
        else
        {
            uint flags = e.Code switch { 1 => e.Up ? 4u : 2u, 2 => e.Up ? 16u : 8u,
                3 => e.Up ? 64u : 32u, 4 or 5 => e.Up ? 256u : 128u, 6 => 0x800u, 7 => 0x1000u, _ => 0 };
            uint data = e.Code switch { 4 => 1, 5 => 2, _ => unchecked((uint)e.Data) };
            input = new() { Value = new() { Mouse = new() { Flags = flags, Data = data } } };
        }
        if (SendInput(1, [input], Marshal.SizeOf<Input>()) != 1)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "键鼠注入失败；控制管理员窗口时，请以管理员身份运行子端。");
    }
}

internal sealed class KvmInputSink(Action<KvmInput>? inject = null)
{
    readonly Action<KvmInput> inject = inject ?? KvmNative.Send;
    readonly Dictionary<(int, int, bool), KvmInput> keys = [];
    readonly Dictionary<int, KvmInput> buttons = [];
    internal int HeldCount => keys.Count + buttons.Count;
    static (int, int, bool) Identity(KvmInput input) => input.Scan != 0 && input.Code != (int)Keys.Pause
        ? (0, input.Scan, input.Extended) : (input.Code, 0, input.Extended);
    public void Apply(KvmInput input)
    {
        if (!input.Valid) throw new IOException("无效 KVM 输入数据。");
        // Track before injection, including partial failures, so cleanup always attempts a key-up.
        if (input.Kind == 1)
        {
            var id = Identity(input);
            if (!input.Up) keys[id] = input;
        }
        if (input.Kind == 3 && input.Code <= 5)
        { if (!input.Up) buttons[input.Code] = input; }
        inject(input);
        if (input.Up && input.Kind == 1) keys.Remove(Identity(input));
        if (input.Up && input.Kind == 3) buttons.Remove(input.Code);
    }
    public void ReleaseAll()
    {
        foreach (var input in keys.Values.Concat(buttons.Values).ToArray())
            try { inject(input with { Flags = input.Flags | 2 }); } catch (Exception ex) when (ex is Win32Exception or IOException) { }
        keys.Clear(); buttons.Clear();
    }
}

// A dedicated message pump keeps Windows hooks responsive while the tool's UI is busy.
internal sealed class KvmCapture : IDisposable
{
    Func<KvmInput, bool> send;
    readonly Action toggle, failed, cycle;
    readonly Action<KvmInput> injectLocal;
    readonly bool listenToNativeInput;
    readonly KvmShortcutRecognizer shortcut;
    readonly KvmMouseMapper rawMouse;
    readonly HashSet<int> physical = [], suppressKeys = [], mouseButtons = [], suppressButtons = [];
    readonly Dictionary<int, KvmInput> physicalKeys = [];
    readonly KvmNative.HookProc keyProc, mouseProc;
    readonly ManualResetEventSlim ready = new();
    readonly Thread thread;
    Control? dispatcher;
    ApplicationContext? context;
    Exception? startupError;
    nint keyboard, mouse;
    bool remote, disposed, stopping;
    KvmNative.Point restore;
    long rawReports, remoteRawReports, suppressedMoves, sentMoves, inputFailures;
    public KvmMouseStatistics Statistics => new(Volatile.Read(ref rawReports), Volatile.Read(ref remoteRawReports), Volatile.Read(ref suppressedMoves), Volatile.Read(ref sentMoves), Volatile.Read(ref inputFailures));
    public KvmCapture(Func<KvmInput, bool> send, Action toggle, Action failed, KvmShortcutOptions? options = null, Action? cycle = null,
        Action<KvmInput>? injectLocal = null, bool listenToNativeInput = true)
    {
        this.send = send; this.toggle = toggle; this.failed = failed; this.cycle = cycle ?? toggle; shortcut = new(options ?? new());
        this.injectLocal = injectLocal ?? KvmNative.Send; this.listenToNativeInput = listenToNativeInput;
        rawMouse = new(input => { if (remote && !stopping) { if (input.Kind == 2) Interlocked.Increment(ref sentMoves); Deliver(input); } });
        keyProc = SafeKeyboard; mouseProc = SafeMouse;
        thread = new Thread(Run) { IsBackground = true, Name = "Orbit KVM input" }; thread.SetApartmentState(ApartmentState.STA);
        thread.Start(); ready.Wait();
        if (startupError != null) { ready.Dispose(); throw new IOException("无法安装 KVM 键鼠监听。", startupError); }
    }
    void Run()
    {
        try
        {
            using var control = new Control(); dispatcher = control; _ = control.Handle;
            using var app = new ApplicationContext(); context = app;
            using var raw = listenToNativeInput ? new KvmRawMouseWindow((device, packet) =>
            {
                Interlocked.Increment(ref rawReports);
                if (!remote || stopping) return;
                Interlocked.Increment(ref remoteRawReports);
                if (packet.Buttons != 0) { var pending = new List<KvmInput>(); shortcut.Flush(pending); if (!DeliverAll(pending)) return; }
                rawMouse.Process(device, packet.Flags, packet.X, packet.Y, packet.Buttons, packet.Wheel);
            }, Recover) : null;
            if (listenToNativeInput)
            {
                keyboard = KvmNative.SetWindowsHookExW(13, keyProc, KvmNative.GetModuleHandleW(null), 0);
                mouse = KvmNative.SetWindowsHookExW(14, mouseProc, KvmNative.GetModuleHandleW(null), 0);
                if (keyboard == 0 || mouse == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            using var timer = new System.Windows.Forms.Timer { Interval = 40 };
            timer.Tick += (_, _) => { var deliver = new List<KvmInput>(); shortcut.Expire(Environment.TickCount64, deliver); DeliverAll(deliver); };
            timer.Start(); ready.Set(); Application.Run(app);
        }
        catch (Exception ex) { startupError = ex; ready.Set(); if (keyboard != 0) failed(); }
        finally
        {
            if (keyboard != 0) KvmNative.UnhookWindowsHookEx(keyboard);
            if (mouse != 0) KvmNative.UnhookWindowsHookEx(mouse);
            if (remote) KvmNative.SetCursorPos(restore.X, restore.Y);
        }
    }
    void Post(Action action)
    { try { if (!disposed && dispatcher?.IsHandleCreated == true) dispatcher.BeginInvoke(action); } catch (InvalidOperationException) { } }
    public void SetRemote(bool value, Func<KvmInput, bool>? destination = null) => Post(() =>
    {
        try { if (value && destination != null) send = destination; ChangeRemote(value); }
        catch (Exception ex) when (ex is Win32Exception or IOException) { Recover(); }
    });
    void ChangeRemote(bool value)
    {
        if (remote == value) return;
        if (value)
        {
            var buffered = new List<KvmInput>(); shortcut.Flush(buffered); if (!DeliverAll(buffered)) return;
            KvmNative.GetCursorPos(out restore);
            rawMouse.Reset();
            // A key may have gone down locally while waiting for the slave acknowledgement.
            foreach (var input in physicalKeys.Values) injectLocal(input with { Flags = input.Flags | 2 });
            foreach (int button in mouseButtons) injectLocal(new(3, button, Flags: 2));
            // Returning from another slave suppresses physical releases locally. These keys/buttons
            // are now transferred to the new slave, so their real releases must be forwarded there.
            suppressKeys.Clear(); suppressButtons.Clear();
            remote = true;
            foreach (var input in physicalKeys.Values) if (!Deliver(input)) return;
            foreach (int button in mouseButtons) if (!Deliver(new(3, button))) return;
        }
        else
        {
            shortcut.Reset(); rawMouse.Reset(); remote = false; suppressKeys.UnionWith(physical); suppressButtons.UnionWith(mouseButtons);
            KvmNative.SetCursorPos(restore.X, restore.Y);
        }
    }
    bool Deliver(KvmInput input)
    {
        try
        {
            if (remote)
            {
                if (send(input)) return true;
                ChangeRemote(false); failed(); return false;
            }
            injectLocal(input); return true;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException)
        { if (remote) ChangeRemote(false); failed(); return false; }
    }
    bool DeliverAll(IEnumerable<KvmInput> inputs)
    {
        // A failed remote send restores local capture. Never replay the rest of its batch locally.
        foreach (var input in inputs) if (!Deliver(input)) return false;
        return true;
    }
    nint NextHook(int code, nint message, nint data) => listenToNativeInput ? KvmNative.CallNextHookEx(0, code, message, data) : 0;
    nint SafeKeyboard(int code, nint message, nint data)
    { try { return Keyboard(code, message, data); } catch { Recover(); return NextHook(code, message, data); } }
    nint SafeMouse(int code, nint message, nint data)
    { try { return Mouse(code, message, data); } catch { Recover(); return NextHook(code, message, data); } }
    void Recover() { Interlocked.Increment(ref inputFailures); try { ChangeRemote(false); } catch { remote = false; } failed(); }
    nint Keyboard(int code, nint message, nint data)
    {
        if (code < 0 || stopping) return NextHook(code, message, data);
        var k = Marshal.PtrToStructure<KvmNative.KeyboardHook>(data);
        if ((k.Flags & 0x10) != 0) return NextHook(code, message, data);
        bool up = (k.Flags & 0x80) != 0;
        int vk = (int)k.Vk;
        var input = new KvmInput(1, vk, (int)k.Scan, (int)(k.Flags & 1) | (up ? 2 : 0));
        int originalVk = vk;
        if (input.Scan != 0)
        {
            var held = physicalKeys.Values.FirstOrDefault(p => p.Scan == input.Scan && p.Extended == input.Extended);
            if (held != null) originalVk = held.Code;
        }
        if (up) { physical.Remove(vk); physical.Remove(originalVk); physicalKeys.Remove(vk); physicalKeys.Remove(originalVk); }
        else { if (originalVk != vk) { physical.Remove(originalVk); physicalKeys.Remove(originalVk); } physical.Add(vk); physicalKeys[vk] = input; }
        if (suppressKeys.Contains(vk) || suppressKeys.Contains(originalVk)) { if (up) { suppressKeys.Remove(vk); suppressKeys.Remove(originalVk); } return 1; }
        if (!up && vk == (int)Keys.Pause && physical.Any(v => v is 0xa2 or 0xa3 or 0x11) && physical.Any(v => v is 0xa4 or 0xa5 or 0x12))
        { shortcut.Reset(); ChangeRemote(false); failed(); return 1; }
        var deliver = new List<KvmInput>();
        bool canStart = physical.Count <= 1 && !physical.Any(v => v is 0xa0 or 0xa1 or 0x10 or 0xa2 or 0xa3 or 0x11 or 0xa4 or 0xa5 or 0x12 or 0x5b or 0x5c) && mouseButtons.Count == 0;
        bool activate = shortcut.Push(input, Environment.TickCount64, deliver, canStart, physical);
        // Unbuffered local input stays native. Replayed prefix taps are explicitly injected.
        if (!remote && !activate && deliver.Count == 1 && ReferenceEquals(deliver[0], input))
            return NextHook(code, message, data);
        if (deliver.Count > 0 && ReferenceEquals(deliver[^1], input) && !remote)
        {
            DeliverAll(deliver.Take(deliver.Count - 1));
            return NextHook(code, message, data);
        }
        if (!DeliverAll(deliver)) return 1;
        if (activate) { if (shortcut.LastWasCycle) cycle(); else toggle(); }
        return 1;
    }
    nint Mouse(int code, nint message, nint data)
    {
        if (code < 0 || stopping) return NextHook(code, message, data);
        var m = Marshal.PtrToStructure<KvmNative.MouseHook>(data);
        if ((m.Flags & 1) != 0) return NextHook(code, message, data);
        int msg = (int)message;
        // Physical movement and buttons are forwarded from WM_INPUT, without cursor warping.
        if (msg == 0x200) { if (remote) Interlocked.Increment(ref suppressedMoves); return remote ? 1 : NextHook(code, message, data); }
        int button = msg switch { 0x201 or 0x202 => 1, 0x204 or 0x205 => 2, 0x207 or 0x208 => 3,
            0x20b or 0x20c => (m.Data >> 16) == 1 ? 4 : 5, 0x20a => 6, 0x20e => 7, _ => 0 };
        if (button == 0) return NextHook(code, message, data);
        bool up = msg is 0x202 or 0x205 or 0x208 or 0x20c;
        if (button <= 5) { if (up) mouseButtons.Remove(button); else mouseButtons.Add(button); }
        if (suppressButtons.Contains(button)) { if (up) suppressButtons.Remove(button); return 1; }
        var pending = new List<KvmInput>(); shortcut.Flush(pending); if (!DeliverAll(pending)) return 1;
        if (!remote) return NextHook(code, message, data);
        return 1; // Raw report carries the movement + button/wheel in hardware order.
    }
    // Exercise the real capture decisions on their owning dispatcher without touching global input.
    // Only checks that explicitly disable native capture can submit simulated hardware reports.
    internal Task SimulateInputForChecksAsync(params KvmInput[] inputs)
    {
        if (listenToNativeInput) throw new InvalidOperationException("Native capture must be disabled for simulated input.");
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (disposed) return Task.FromException(new ObjectDisposedException(nameof(KvmCapture)));
        try
        {
            dispatcher!.BeginInvoke(() =>
            {
                nint data = Marshal.AllocHGlobal(Math.Max(Marshal.SizeOf<KvmNative.KeyboardHook>(), Marshal.SizeOf<KvmNative.MouseHook>()));
                try
                {
                    foreach (var input in inputs)
                    {
                        if (!input.Valid) throw new ArgumentException("Invalid simulated input.", nameof(inputs));
                        if (input.Kind == 1)
                        {
                            Marshal.StructureToPtr(new KvmNative.KeyboardHook { Vk = (uint)input.Code, Scan = (uint)input.Scan,
                                Flags = (uint)(input.Flags & 1) | (input.Up ? 0x80u : 0) }, data, false);
                            Keyboard(0, input.Up ? 0x101 : 0x100, data);
                        }
                        else if (input.Kind == 3 && input.Code <= 5)
                        {
                            Marshal.StructureToPtr(new KvmNative.MouseHook { Data = input.Code >= 4 ? (uint)(input.Code - 3) << 16 : 0 }, data, false);
                            int message = input.Code switch { 1 => input.Up ? 0x202 : 0x201, 2 => input.Up ? 0x205 : 0x204,
                                3 => input.Up ? 0x208 : 0x207, _ => input.Up ? 0x20c : 0x20b };
                            Mouse(0, message, data);
                        }
                        else throw new ArgumentException("Simulation supports physical keys and mouse buttons.", nameof(inputs));
                    }
                    completion.SetResult();
                }
                catch (Exception ex) { completion.SetException(ex); }
                finally { Marshal.FreeHGlobal(data); }
            });
        }
        catch (InvalidOperationException ex) { completion.SetException(ex); }
        return completion.Task;
    }
    public void Dispose()
    {
        if (disposed) return;
        try { dispatcher?.BeginInvoke(() =>
        {
            stopping = true;
            if (!remote) { var pending = new List<KvmInput>(); shortcut.Flush(pending); DeliverAll(pending); }
            ChangeRemote(false); context?.ExitThread();
        }); }
        catch (InvalidOperationException) { }
        disposed = true;
        thread.Join(2000); ready.Dispose();
    }
}
