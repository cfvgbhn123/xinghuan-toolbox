using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Net.Sockets;

namespace OrbitToolbox;

// This requests socket-scoped qWAVE treatment. Network equipment may ignore QoS markings.
// No system policy, service configuration or firewall exception is modified here.
internal sealed class KvmTrafficPriority : IDisposable
{
    internal readonly record struct CreateResult(nint Handle, int Error = 0);
    internal readonly record struct AddResult(bool Success, int Error = 0);
    internal sealed record Api(Func<CreateResult> Create, Func<nint, nint, AddResult> Add, Action<nint> Close);
    static readonly Api NativeApi = new(CreateNative, AddNative, handle => { QOSCloseHandle(handle); });
    readonly object gate = new();
    readonly Api api;
    nint qosHandle;
    bool disposed;
    string status = "请求中";
    Task cleanup = Task.CompletedTask;
    internal Task Initialization { get; }
    public string Status { get { lock (gate) return status; } }
    public KvmTrafficPriority(SafeSocketHandle socket) : this(socket, NativeApi) { }
    internal KvmTrafficPriority(SafeSocketHandle socket, Api api)
    {
        this.api = api;
        bool held = false;
        try
        {
            // Pin before scheduling so immediate connection disposal cannot recycle the SOCKET.
            socket.DangerousAddRef(ref held);
            if (!held) throw new ObjectDisposedException(nameof(socket));
            Initialization = Task.Run(() => Initialize(socket));
        }
        catch (Exception ex)
        {
            if (held) socket.DangerousRelease();
            status = Unavailable(Error(ex)); Initialization = Task.CompletedTask;
        }
    }
    void Initialize(SafeSocketHandle socket)
    {
        nint local = 0;
        try
        {
            lock (gate) { if (disposed) return; }
            CreateResult created = api.Create(); local = created.Handle;
            if (local == 0 || local == -1) { local = 0; SetFailure(created.Error); return; }
            lock (gate) { if (disposed) return; }
            AddResult added = api.Add(local, socket.DangerousGetHandle());
            if (!added.Success) { SetFailure(added.Error); return; }
            lock (gate)
            {
                if (disposed) return;
                qosHandle = local; local = 0; status = "已请求控制优先级";
            }
        }
        catch (Exception ex) { SetFailure(Error(ex)); }
        finally
        {
            if (local != 0) Close(local);
            socket.DangerousRelease();
        }
    }
    void SetFailure(int error) { lock (gate) { if (!disposed) status = Unavailable(error); } }
    static string Unavailable(int error) => "不可用（错误码 " + (error == 0 ? 31 : error) + "）";
    static int Error(Exception error) => error switch
    {
        Win32Exception win32 => win32.NativeErrorCode,
        DllNotFoundException => 126,
        EntryPointNotFoundException => 127,
        PlatformNotSupportedException => 50,
        ObjectDisposedException => 995,
        _ => error.HResult
    };
    void Close(nint handle)
    {
        try { api.Close(handle); }
        catch (Exception) { /* Priority cleanup must not interrupt input release or reconnect. */ }
    }
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true; status = "不可用（连接已关闭，错误码 995）";
            nint handle = qosHandle; qosHandle = 0;
            // qWAVE may use service RPC. Keep both setup and cleanup off the UI/hook thread.
            if (handle != 0) cleanup = Task.Run(() => Close(handle));
        }
    }
    internal async Task WaitForCleanupAsync()
    {
        await Initialization.ConfigureAwait(false);
        Task closing; lock (gate) closing = cleanup;
        await closing.ConfigureAwait(false);
    }
    [StructLayout(LayoutKind.Sequential)]
    struct QosVersion { public ushort Major, Minor; }
    static CreateResult CreateNative()
    {
        var version = new QosVersion { Major = 1, Minor = 0 };
        return QOSCreateHandle(ref version, out nint handle) ? new(handle) : new(0, Marshal.GetLastPInvokeError());
    }
    static AddResult AddNative(nint qos, nint socket)
    {
        uint flow = 0;
        // Connected socket: no destination sockaddr; Control=5, NON_ADAPTIVE_FLOW=0x2.
        return QOSAddSocketToFlow(qos, socket, 0, 5, 0x2, ref flow)
            ? new(true) : new(false, Marshal.GetLastPInvokeError());
    }
    [DllImport("qwave.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool QOSCreateHandle(ref QosVersion version, out nint handle);
    [DllImport("qwave.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool QOSAddSocketToFlow(nint qos, nint socket, nint destination, int trafficType, uint flags, ref uint flow);
    [DllImport("qwave.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool QOSCloseHandle(nint handle);
}
