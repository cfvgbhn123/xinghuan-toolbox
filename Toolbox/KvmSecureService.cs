using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace OrbitToolbox;

internal static class KvmSecureService
{
    static readonly ManualResetEventSlim stop = new();
    static readonly object statusGate = new();
    static readonly ServiceMainCallback main = ServiceMain;
    static readonly ServiceHandler handler = Control;
    static nint statusHandle;
    static uint currentState = 2, checkpoint;
    internal static int Run()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!identity.IsSystem || Process.GetCurrentProcess().SessionId != 0 || !KvmSecureNative.TrustedImage(Environment.ProcessPath ?? "")) return 5;
        var table = new[] { new ServiceEntry { Name = KvmSecureNative.ServiceName, Main = main }, new ServiceEntry() };
        return StartServiceCtrlDispatcherW(table) ? 0 : Marshal.GetLastWin32Error();
    }
    static void ServiceMain(uint count, nint arguments)
    {
        statusHandle = RegisterServiceCtrlHandlerExW(KvmSecureNative.ServiceName, handler, 0);
        if (statusHandle == 0) return;
        Report(2); uint failure = 0;
        try
        {
            KvmSecureNative.EnableTcbPrivilege();
            string owner = KvmSecureNative.ReadOwnerSid();
            using var worker = new WorkerLifetime();
            Report(4);
            while (!stop.IsSet)
            {
                int session = unchecked((int)KvmSecureNative.WTSGetActiveConsoleSessionId());
                string configured = KvmSecureNative.ReadOwnerSid();
                bool allowed = configured == owner && KvmSecureNative.ActiveOwner(session, owner);
                if (!allowed || (worker.Session >= 0 && worker.Session != session)) worker.Stop();
                if (allowed && !worker.Running)
                {
                    worker.Stop();
                    try { worker.Start(session, owner); }
                    catch (Exception ex) when (ex is IOException or Win32Exception or UnauthorizedAccessException) { worker.Stop(); }
                }
                stop.Wait(1000);
            }
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException) { failure = 5; }
        finally { Report(1, failure); }
    }
    static uint Control(uint control, uint kind, nint data, nint context)
    {
        if (control is 1 or 5) { Report(3); stop.Set(); }
        else if (control == 4) Report(currentState);
        return 0;
    }
    static void Report(uint state, uint error = 0)
    {
        lock (statusGate)
        {
            currentState = state;
            var status = new ServiceStatus { Type = 0x10, State = state, Accepted = state == 4 ? 1u | 4u | 0x80u : 0,
                Error = error, Checkpoint = state is 2 or 3 ? ++checkpoint : 0, WaitHint = state is 2 or 3 ? 5000u : 0 };
            if (statusHandle != 0) SetServiceStatus(statusHandle, ref status);
        }
    }
    sealed class WorkerLifetime : IDisposable
    {
        nint job, process, stopping;
        public int Session { get; private set; } = -1;
        public bool Running => process != 0 && KvmSecureNative.WaitForSingleObject(process, 0) == 258;
        public void Start(int session, string owner)
        {
            Session = session;
            try
            {
                stopping = KvmSecureNative.CreateStopEvent(Environment.ProcessId, session);
                job = KvmSecureNative.CreateWorkerJob();
                process = KvmSecureNative.CreateWorker(session, owner, job);
            }
            catch { Stop(); throw; }
        }
        public void Stop()
        {
            if (stopping != 0) KvmSecureNative.SetEvent(stopping);
            // Give the synchronous input loop time to release held input, then enforce job ownership.
            if (process != 0) KvmSecureNative.WaitForSingleObject(process, 2000);
            if (job != 0) { KvmSecureNative.CloseHandle(job); job = 0; }
            if (process != 0) { KvmSecureNative.CloseHandle(process); process = 0; }
            if (stopping != 0) { KvmSecureNative.CloseHandle(stopping); stopping = 0; }
            Session = -1;
        }
        public void Dispose() => Stop();
    }
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate void ServiceMainCallback(uint count, nint arguments);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate uint ServiceHandler(uint control, uint kind, nint data, nint context);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct ServiceEntry { [MarshalAs(UnmanagedType.LPWStr)] public string? Name; public ServiceMainCallback? Main; }
    [StructLayout(LayoutKind.Sequential)] struct ServiceStatus { public uint Type, State, Accepted, Error, Specific, Checkpoint, WaitHint; }
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool StartServiceCtrlDispatcherW([In] ServiceEntry[] table);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern nint RegisterServiceCtrlHandlerExW(string name, ServiceHandler handler, nint context);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool SetServiceStatus(nint handle, ref ServiceStatus status);
}

internal static class KvmSecureWorker
{
    internal static int Run(string[] args)
    {
        if (!ParseArguments(args, out int session, out string owner, out int parent)) return 87;
        using var identity = WindowsIdentity.GetCurrent();
        if (!identity.IsSystem || Process.GetCurrentProcess().SessionId != session || !KvmSecureNative.TrustedImage(Environment.ProcessPath ?? "")) return 5;
        nint parentHandle = 0, stopEvent = 0;
        try
        {
            KvmSecureNative.EnableTcbPrivilege();
            if (KvmSecureNative.ReadOwnerSid() != owner || !KvmSecureNative.ActiveOwner(session, owner)) return 5;
            parentHandle = KvmSecureNative.OpenProcess(KvmSecureNative.QueryProcess | KvmSecureNative.Synchronize, false, (uint)parent);
            if (parentHandle == 0 || !KvmSecureNative.ProcessIdentity(parentHandle, "S-1-5-18", 0)
                || !string.Equals(KvmSecureNative.ProcessImage(parentHandle), KvmSecureNative.ProtectedExecutablePath, StringComparison.OrdinalIgnoreCase)) return 5;
            stopEvent = KvmSecureNative.OpenEventW(KvmSecureNative.Synchronize, false, KvmSecureNative.StopEventName(parent, session));
            if (stopEvent == 0) return 5;
            KvmSecureNative.GrantIdentityRead(owner);
            using var lifetime = new CancellationTokenSource(); using var finished = new ManualResetEventSlim();
            int result = 0;
            var input = new Thread(() =>
            {
                try { InputLoop(session, owner, lifetime.Token); }
                catch (Exception ex) when (Expected(ex)) { result = 1; }
                finally { finished.Set(); }
            }) { Name = "Orbit KVM secure desktop input", IsBackground = false };
            input.Start();
            try
            {
                while (!finished.Wait(250))
                    if (KvmSecureNative.WaitForSingleObject(parentHandle, 0) != 258 || KvmSecureNative.WaitForSingleObject(stopEvent, 0) == 0
                        || !KvmSecureNative.ActiveOwner(session, owner) || KvmSecureNative.ReadOwnerSid() != owner) break;
            }
            finally
            {
                lifetime.Cancel();
                if (!finished.Wait(2000)) Environment.Exit(0);
                input.Join();
            }
            return result;
        }
        catch (Exception ex) when (Expected(ex)) { return 5; }
        finally { if (parentHandle != 0) KvmSecureNative.CloseHandle(parentHandle); if (stopEvent != 0) KvmSecureNative.CloseHandle(stopEvent); }
    }
    internal static bool ParseArguments(string[] args, out int session, out string owner, out int parent)
    {
        session = -1; owner = ""; parent = 0;
        if (args.Length != 4 || args[0] != "--kvm-secure-worker" || !int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out session)
            || !int.TryParse(args[3], NumberStyles.None, CultureInfo.InvariantCulture, out parent) || session < 1 || parent <= 0 || parent == Environment.ProcessId) return false;
        try { owner = new SecurityIdentifier(args[2]).Value; return owner == args[2] && owner != "S-1-5-18"; }
        catch (ArgumentException) { return false; }
    }
    static void InputLoop(int session, string owner, CancellationToken cancellation)
    {
        // This thread creates no windows, hooks or Forms controls. Every SetThreadDesktop and
        // SendInput call stays on this same OS thread, including cleanup and desktop transitions.
        var sink = new KvmInputSink(); using var desktop = new KvmSecureNative.Desktop(sink);
        var reader = new KvmFrameReader(); using var writer = new KvmFrameWriter();
        Action<KvmInput> apply = sink.Apply; Action release = sink.ReleaseAll, probe = desktop.Probe;
        while (!cancellation.IsCancellationRequested)
        {
            using var pipe = KvmSecureNative.CreatePipe(session, owner);
            try
            {
                pipe.WaitForConnectionAsync(cancellation).GetAwaiter().GetResult();
                if (!KvmSecureNative.AuthenticateClient(pipe, session, owner)) throw new IOException("Unauthorized input client.");
                desktop.Probe(); Write(pipe, writer, new("ready"), cancellation);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                while (!cancellation.IsCancellationRequested)
                {
                    deadline.CancelAfter(4000);
                    KvmMessage message = reader.ReadAsync(pipe, deadline.Token).AsTask().GetAwaiter().GetResult();
                    if (KvmSecureNative.WTSGetActiveConsoleSessionId() != (uint)session) throw new IOException("Input session changed.");
                    if (Dispatch(message, apply, release, probe) is { } reply) Write(pipe, writer, reply, deadline.Token);
                }
            }
            catch (Exception ex) when (Expected(ex))
            {
                if (!cancellation.IsCancellationRequested && pipe.IsConnected)
                    try { using var errorDeadline = new CancellationTokenSource(250); Write(pipe, writer, new("error"), errorDeadline.Token); } catch (Exception error) when (Expected(error)) { }
            }
            finally { desktop.ReleaseOnInputDesktop(); }
        }
    }
    internal static KvmMessage? Dispatch(KvmMessage message, Action<KvmInput> apply, Action release, Action probe)
    {
        probe();
        if (message.Type == "input" && message.Input is { Valid: true } input) { apply(input); return null; }
        if (message.Type == "release" && message.Input == null) { release(); return null; }
        if (message.Type == "ping" && message.Input == null) return new("pong");
        throw new IOException("Invalid secure input frame.");
    }
    static void Write(Stream stream, KvmFrameWriter writer, KvmMessage message, CancellationToken cancellation)
        => writer.WriteAsync(stream, message, cancellation).AsTask().GetAwaiter().GetResult();
    static bool Expected(Exception ex) => ex is IOException or Win32Exception or UnauthorizedAccessException or ArgumentException
        or OperationCanceledException or ObjectDisposedException or InvalidOperationException or System.Security.SecurityException;
}
