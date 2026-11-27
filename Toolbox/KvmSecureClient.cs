using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace OrbitToolbox;

// The desktop app never sends input until both the pipe server's OS identity and ready probe pass.
internal sealed class KvmSecureClient : IDisposable
{
    internal sealed class Endpoint(Stream stream, IDisposable? serverIdentity = null) : IDisposable
    {
        int disposed;
        public Stream Stream { get; } = stream;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            try { Stream.Dispose(); } finally { serverIdentity?.Dispose(); }
        }
    }
    sealed class Session(Endpoint endpoint, CancellationToken lifetime) : IDisposable
    {
        readonly CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        int closed;
        public Endpoint Endpoint { get; } = endpoint;
        public KvmOutgoingQueue Outgoing { get; } = new(1024, 250);
        public CancellationToken Token => stop.Token;
        public bool Open => Volatile.Read(ref closed) == 0;
        public void Abort()
        {
            if (Interlocked.Exchange(ref closed, 1) != 0) return;
            stop.Cancel(); Outgoing.Complete(); Endpoint.Dispose();
        }
        public void Dispose() { Abort(); stop.Dispose(); }
    }
    readonly object gate = new();
    readonly CancellationTokenSource stop = new();
    readonly Func<CancellationToken, Task<Endpoint>> connect;
    readonly TimeSpan retryDelay;
    readonly Task background;
    Session? active;
    string status = "正在连接锁屏输入服务";
    bool disposed;
    public bool Ready { get { lock (gate) return !disposed && active?.Open == true; } }
    public string Status { get { lock (gate) return status; } }

    public KvmSecureClient() : this(OpenVerifiedPipeAsync, TimeSpan.FromSeconds(1)) { }
    // Explicit transport injection is internal and used only by checks. The normal constructor
    // always opens the fixed local pipe and performs VerifyServer before receiving any ready frame.
    internal KvmSecureClient(Func<CancellationToken, Task<Endpoint>> connect, TimeSpan? retryDelay = null)
    {
        this.connect = connect; this.retryDelay = retryDelay ?? TimeSpan.FromSeconds(1);
        background = Task.Run(RunAsync);
    }
    public void Apply(KvmInput input)
    {
        if (!input.Valid) throw new IOException("无效 KVM 输入数据。");
        Session? failed;
        lock (gate)
        {
            if (disposed || active?.Open != true) throw new IOException("锁屏输入服务尚未就绪，请等待服务重新连接。");
            if (active.Outgoing.TryEnqueue(new("input", input))) return;
            failed = active; active = null; status = "输入发送超时或积压，正在重新连接锁屏输入服务";
        }
        failed.Abort();
        throw new IOException("锁屏输入发送积压，已释放控制并丢弃未发送输入。");
    }
    public void ReleaseAll()
    {
        Session? failed = null;
        lock (gate)
        {
            if (disposed || active?.Open != true) return;
            if (!active.Outgoing.TryEnqueue(new("release")))
            { failed = active; active = null; status = "锁屏输入服务正在重新连接"; }
        }
        failed?.Abort();
    }
    async Task RunAsync()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                    deadline.CancelAfter(4000);
                    using var endpoint = await connect(deadline.Token).ConfigureAwait(false);
                    using var session = new Session(endpoint, stop.Token);
                    var reader = new KvmFrameReader();
                    var hello = await reader.ReadAsync(endpoint.Stream, deadline.Token).ConfigureAwait(false);
                    if (hello.Type != "ready" || hello.Input != null) throw new IOException("锁屏输入服务尚未准备好。");
                    deadline.CancelAfter(Timeout.InfiniteTimeSpan);
                    lock (gate)
                    {
                        if (disposed) return;
                        active = session; status = "锁屏输入服务已就绪";
                    }
                    var writer = WriteLoopAsync(session); var pulse = PulseAsync(session);
                    try
                    {
                        while (!session.Token.IsCancellationRequested)
                        {
                            using var readDeadline = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
                            readDeadline.CancelAfter(4000);
                            var message = await reader.ReadAsync(endpoint.Stream, readDeadline.Token).ConfigureAwait(false);
                            if (message.Type != "pong" || message.Input != null)
                                throw new IOException(message.Type == "error" ? "锁屏输入服务报告输入失败。" : "锁屏输入服务响应无效。");
                        }
                    }
                    finally
                    {
                        lock (gate) if (ReferenceEquals(active, session)) { active = null; if (!disposed) status = "锁屏输入服务中断，正在重新连接"; }
                        session.Abort();
                        try { await Task.WhenAll(writer, pulse).ConfigureAwait(false); }
                        catch (Exception ex) when (Expected(ex)) { }
                    }
                }
                catch (Exception ex) when (Expected(ex))
                { lock (gate) if (!disposed) status = ex is UnauthorizedAccessException ? "锁屏输入服务身份验证失败，正在重试" : "锁屏输入服务暂不可用，正在重新连接"; }
                if (!stop.IsCancellationRequested) await Task.Delay(retryDelay, stop.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { lock (gate) { active = null; if (disposed) status = "锁屏输入服务已停止"; } }
    }
    static bool Expected(Exception ex) => ex is IOException or UnauthorizedAccessException or OperationCanceledException
        or ObjectDisposedException or Win32Exception or InvalidOperationException or System.Security.SecurityException;
    static async Task WriteLoopAsync(Session session)
    {
        try
        {
            using var writer = new KvmFrameWriter(); var batch = new List<KvmMessage>(KvmFrameWriter.MaximumBatch);
            while (await session.Outgoing.ReadAsync(session.Token).ConfigureAwait(false) is { } first)
            {
                batch.Clear(); batch.Add(first);
                while (batch.Count < KvmFrameWriter.MaximumBatch && session.Outgoing.TryRead(out var next)) batch.Add(next!);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
                deadline.CancelAfter(250);
                await writer.WriteAsync(session.Endpoint.Stream, batch, deadline.Token).ConfigureAwait(false);
            }
        }
        finally { session.Abort(); }
    }
    static async Task PulseAsync(Session session)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            while (await timer.WaitForNextTickAsync(session.Token).ConfigureAwait(false))
                if (!session.Outgoing.TryEnqueue(new("ping"))) throw new IOException("锁屏输入服务发送积压。");
        }
        finally { session.Abort(); }
    }
    static async Task<Endpoint> OpenVerifiedPipeAsync(CancellationToken cancellation)
    {
        using var current = Process.GetCurrentProcess();
        int sessionId = current.SessionId;
        var pipe = new NamedPipeClientStream(".", "OrbitToolbox.KvmSecureInput." + sessionId, PipeDirection.InOut,
            PipeOptions.Asynchronous, TokenImpersonationLevel.Identification, HandleInheritability.None);
        try
        {
            await pipe.ConnectAsync(cancellation).ConfigureAwait(false);
            var identity = VerifyServer(pipe, sessionId);
            return new(pipe, identity);
        }
        catch { pipe.Dispose(); throw; }
    }
    sealed class ServerIdentity(SafeProcessHandle process, SafeAccessTokenHandle token) : IDisposable
    { public void Dispose() { token.Dispose(); process.Dispose(); } }
    internal static IDisposable VerifyServer(NamedPipeClientStream pipe, int sessionId)
    {
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint pid) || pid == 0)
            throw new UnauthorizedAccessException("无法验证锁屏输入服务进程。", new Win32Exception(Marshal.GetLastWin32Error()));
        var process = OpenProcess(0x1000, false, pid);
        SafeAccessTokenHandle? token = null;
        try
        {
            if (process.IsInvalid || GetProcessId(process) != pid || !OpenProcessToken(process, 8, out token))
                throw new UnauthorizedAccessException("无法读取锁屏输入服务身份。", new Win32Exception(Marshal.GetLastWin32Error()));
            GetTokenInformation(token, 1, 0, 0, out uint needed);
            if (needed < nint.Size || needed > 65536) throw new UnauthorizedAccessException("锁屏输入服务身份数据无效。");
            nint data = Marshal.AllocHGlobal((int)needed);
            try
            {
                if (!GetTokenInformation(token, 1, data, needed, out _)
                    || !new SecurityIdentifier(Marshal.ReadIntPtr(data)).IsWellKnown(WellKnownSidType.LocalSystemSid))
                    throw new UnauthorizedAccessException("锁屏输入服务不是 LocalSystem 进程。");
            }
            finally { Marshal.FreeHGlobal(data); }
            data = Marshal.AllocHGlobal(sizeof(uint));
            try
            {
                if (!GetTokenInformation(token, 12, data, sizeof(uint), out _) || Marshal.ReadInt32(data) != sessionId)
                    throw new UnauthorizedAccessException("锁屏输入服务不属于当前会话。");
            }
            finally { Marshal.FreeHGlobal(data); }
            var image = new StringBuilder(32768); uint length = (uint)image.Capacity;
            string expected = Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "OrbitToolbox", "KvmInput", "OrbitToolbox.exe"));
            if (!QueryFullProcessImageNameW(process, 0, image, ref length)
                || !StringComparer.OrdinalIgnoreCase.Equals(Path.GetFullPath(image.ToString()), expected)
                || !GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint stillPid) || stillPid != pid
                || !GetExitCodeProcess(process, out uint exitCode) || exitCode != 259)
                throw new UnauthorizedAccessException("锁屏输入服务映像或进程已变更。");
            // Keep both kernel handles for this connection, so a recycled PID cannot replace its identity.
            return new ServerIdentity(process, token);
        }
        catch { token?.Dispose(); process.Dispose(); throw; }
    }
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);
    [DllImport("kernel32.dll", SetLastError = true)] static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", SetLastError = true)] static extern uint GetProcessId(SafeProcessHandle process);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetExitCodeProcess(SafeProcessHandle process, out uint code);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool GetTokenInformation(SafeAccessTokenHandle token, int kind, nint data, uint size, out uint needed);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, StringBuilder path, ref uint size);
    public void Dispose()
    {
        Session? previous;
        lock (gate) { if (disposed) return; disposed = true; previous = active; active = null; status = "锁屏输入服务已停止"; }
        stop.Cancel(); previous?.Abort();
        // Cancellation and pipe disposal wake the background task; no UI or hook waits on it.
        _ = background.ContinueWith(_ => stop.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}
