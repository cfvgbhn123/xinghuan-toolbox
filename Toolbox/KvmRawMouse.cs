using System.ComponentModel;
using System.Runtime.InteropServices;

namespace OrbitToolbox;

// Raw device counts are independent of the visible desktop cursor and its acceleration.
// Nothing here changes the v1 slave input contract.
internal sealed class KvmMouseMapper(Action<KvmInput> deliver, Func<bool, Rectangle>? desktop = null)
{
    readonly Dictionary<nint, (int X, int Y, bool Virtual)> absolute = [];
    readonly Func<bool, Rectangle> desktop = desktop ?? (virtualDesktop => virtualDesktop ? SystemInformation.VirtualScreen : Screen.PrimaryScreen!.Bounds);
    public void Reset() => absolute.Clear();
    public void Process(nint device, ushort flags, int x, int y, ushort buttons, short wheel)
    {
        if ((flags & 4) != 0) absolute.Remove(device);
        if ((flags & 1) == 0)
        { absolute.Remove(device); Move(x, y); }
        else
        {
            bool virtualDesktop = (flags & 2) != 0; var bounds = desktop(virtualDesktop);
            int px = bounds.Left + (int)((long)Math.Clamp(x, 0, 65535) * Math.Max(0, bounds.Width - 1) / 65535);
            int py = bounds.Top + (int)((long)Math.Clamp(y, 0, 65535) * Math.Max(0, bounds.Height - 1) / 65535);
            if (absolute.TryGetValue(device, out var previous) && previous.Virtual == virtualDesktop) Move(px - previous.X, py - previous.Y);
            absolute[device] = (px, py, virtualDesktop);
        }
        // Deliver movement before a button in the same raw report, preserving its click location.
        for (int button = 1; button <= 5; button++)
        {
            int bit = 1 << ((button - 1) * 2);
            if ((buttons & bit) != 0) deliver(new(3, button));
            if ((buttons & (bit << 1)) != 0) deliver(new(3, button, Flags: 2));
        }
        if ((buttons & 0x400) != 0) deliver(new(3, 6, Data: wheel));
        if ((buttons & 0x800) != 0) deliver(new(3, 7, Data: wheel));
    }
    void Move(int x, int y)
    {
        // Retain complete displacement if an absolute device or accumulated report exceeds v1 bounds.
        while (x != 0 || y != 0)
        {
            int dx = Math.Clamp(x, -32768, 32767), dy = Math.Clamp(y, -32768, 32767);
            deliver(new(2, X: dx, Y: dy)); x -= dx; y -= dy;
        }
    }
}

internal sealed class KvmRawMouseWindow : NativeWindow, IDisposable
{
    [StructLayout(LayoutKind.Sequential)] internal struct Device { public ushort Page, Usage; public uint Flags; public nint Target; }
    [StructLayout(LayoutKind.Sequential)] internal struct Header { public uint Type, Size; public nint Device; public nuint WParam; }
    [StructLayout(LayoutKind.Explicit, Size = 24)] internal struct Mouse
    {
        [FieldOffset(0)] public ushort Flags;
        [FieldOffset(4)] public ushort Buttons;
        [FieldOffset(6)] public short Wheel;
        [FieldOffset(12)] public int X;
        [FieldOffset(16)] public int Y;
    }
    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterRawInputDevices(Device[] devices, uint count, uint size);
    [DllImport("user32.dll", SetLastError = true)] static extern uint GetRawInputData(nint input, uint command, nint data, ref uint size, uint headerSize);
    [DllImport("user32.dll", SetLastError = true)] static extern uint GetRawInputBuffer(nint data, ref uint size, uint headerSize);
    readonly Action<nint, Mouse> receive;
    readonly Action failed;
    readonly uint headerSize = (uint)Marshal.SizeOf<Header>();
    const int Capacity = 64 * 1024;
    nint buffer;
    bool registered, disposed;
    public KvmRawMouseWindow(Action<nint, Mouse> receive, Action failed)
    {
        this.receive = receive; this.failed = failed; buffer = Marshal.AllocHGlobal(Capacity);
        try
        {
            CreateHandle(new CreateParams { Caption = "Orbit KVM raw mouse", Parent = new nint(-3) });
            if (!RegisterRawInputDevices([new() { Page = 1, Usage = 2, Flags = 0x100, Target = Handle }], 1, (uint)Marshal.SizeOf<Device>()))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "无法注册 KVM 原始鼠标输入。");
            registered = true;
        }
        catch { Dispose(); throw; }
    }
    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0xff && !disposed)
        {
            try
            {
                uint bytes = Capacity;
                uint read = GetRawInputData(message.LParam, 0x10000003, buffer, ref bytes, headerSize);
                if (read == uint.MaxValue) throw new Win32Exception(Marshal.GetLastWin32Error());
                Process(buffer, read);
                // Drain bursts from 1000/8000 Hz devices rather than leaving old motion in the pump.
                for (int batch = 0; batch < 4 && !disposed; batch++)
                {
                    bytes = Capacity; uint count = GetRawInputBuffer(buffer, ref bytes, headerSize);
                    if (count == uint.MaxValue) throw new Win32Exception(Marshal.GetLastWin32Error());
                    if (count == 0) break;
                    int offset = 0;
                    for (uint i = 0; i < count; i++)
                    {
                        if (offset > Capacity - headerSize) throw new IOException("原始鼠标缓冲区无效。");
                        uint size = unchecked((uint)Marshal.ReadInt32(buffer + offset, 4));
                        if (size < headerSize || size > Capacity - offset) throw new IOException("原始鼠标报告长度无效。");
                        Process(buffer + offset, size);
                        offset = checked(offset + (int)((size + (uint)nint.Size - 1) & ~((uint)nint.Size - 1)));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or Win32Exception or OverflowException) { failed(); }
        }
        // DefWindowProc performs the required cleanup for foreground WM_INPUT records.
        base.WndProc(ref message);
    }
    void Process(nint data, uint size)
    {
        if (size < headerSize) return;
        var header = Marshal.PtrToStructure<Header>(data);
        if (header.Type != 0 || size < headerSize + 24) return;
        receive(header.Device, Marshal.PtrToStructure<Mouse>(data + (int)headerSize));
    }
    public void Dispose()
    {
        if (disposed) return; disposed = true;
        if (registered) RegisterRawInputDevices([new() { Page = 1, Usage = 2, Flags = 1, Target = 0 }], 1, (uint)Marshal.SizeOf<Device>());
        if (Handle != 0) DestroyHandle();
        if (buffer != 0) { Marshal.FreeHGlobal(buffer); buffer = 0; }
    }
}

internal sealed record KvmMouseStatistics(long RawReports, long RemoteRawReports, long SuppressedLegacyMoves, long SentMoves, long InputFailures);
