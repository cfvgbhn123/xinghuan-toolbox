using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace OrbitToolbox;

internal static class KvmSecureNative
{
    internal const string ServiceName = "OrbitToolboxKvmInput";
    internal const string RegistryPath = @"SOFTWARE\OrbitToolbox\KvmSecureInput";
    internal const string OwnerSidValue = "OwnerSid";
    internal static string ProtectedExecutablePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "OrbitToolbox", "KvmInput", "OrbitToolbox.exe");
    internal static string ProtectedBundlePath => Path.Combine(Path.GetDirectoryName(ProtectedExecutablePath)!, ".bundle");
    internal static string PipeName(int sessionId) => "OrbitToolbox.KvmSecureInput." + sessionId;
    internal static string StopEventName(int parentPid, int sessionId) => @"Global\OrbitToolbox.KvmSecureInput.Stop." + parentPid + "." + sessionId;
    internal const uint QueryProcess = 0x1000, Synchronize = 0x100000, TokenQuery = 8;
    static readonly SecurityIdentifier SystemSid = new(WellKnownSidType.LocalSystemSid, null);
    static readonly SecurityIdentifier AdminSid = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    static readonly SecurityIdentifier InstallerSid = new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");
    internal static Win32Exception Error() => new(Marshal.GetLastWin32Error());
    internal static string ReadOwnerSid()
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = machine.OpenSubKey(RegistryPath, false);
        if (key?.GetValue(OwnerSidValue, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string value)
            throw new IOException("Secure input owner is not configured.");
        var sid = new SecurityIdentifier(value);
        if (sid.Equals(SystemSid) || sid.IsWellKnown(WellKnownSidType.AnonymousSid) || sid.IsWellKnown(WellKnownSidType.WorldSid))
            throw new IOException("Invalid secure input owner.");
        return sid.Value;
    }
    internal static bool TrustedImage(string image)
    {
        try
        {
            string expected = Path.GetFullPath(ProtectedExecutablePath), actual = Path.GetFullPath(image);
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase) || actual.StartsWith(@"\")) return false;
            string root = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)).TrimEnd(Path.DirectorySeparatorChar);
            FileSystemInfo item = new FileInfo(actual);
            while (true)
            {
                if (!item.Exists || (item.Attributes & FileAttributes.ReparsePoint) != 0) return false;
                FileSystemSecurity security = item is DirectoryInfo directory ? directory.GetAccessControl() : ((FileInfo)item).GetAccessControl();
                if (security.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner || !Trusted(owner)) return false;
                foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
                {
                    if (rule.AccessControlType != AccessControlType.Allow || (rule.PropagationFlags & PropagationFlags.InheritOnly) != 0) continue;
                    const FileSystemRights writes = FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.WriteExtendedAttributes |
                        FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.WriteAttributes | FileSystemRights.Delete | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
                    if ((rule.FileSystemRights & writes) != 0 && !Trusted((SecurityIdentifier)rule.IdentityReference)) return false;
                }
                if (string.Equals(item.FullName.TrimEnd(Path.DirectorySeparatorChar), root, StringComparison.OrdinalIgnoreCase)) return true;
                item = new DirectoryInfo(Path.GetDirectoryName(item.FullName) ?? throw new IOException("Invalid secure image path."));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException) { return false; }
    }
    static bool Trusted(SecurityIdentifier sid) => sid.Equals(SystemSid) || sid.Equals(AdminSid) || sid.Equals(InstallerSid);
    internal static string ProcessImage(nint process)
    {
        var text = new StringBuilder(32768); uint length = (uint)text.Capacity;
        if (!QueryFullProcessImageNameW(process, 0, text, ref length)) throw Error();
        return text.ToString();
    }
    internal static bool ProcessIdentity(nint process, string sid, int session)
    {
        if (!OpenProcessToken(process, TokenQuery, out nint token)) return false;
        try
        {
            using var identity = new WindowsIdentity(token);
            return identity.User?.Value == sid && TokenSession(token) == session;
        }
        finally { CloseHandle(token); }
    }
    internal static int TokenSession(nint token)
    {
        if (!GetTokenInformation(token, 12, out int session, 4, out _)) throw Error();
        return session;
    }
    internal static void EnableTcbPrivilege()
    {
        if (!OpenProcessToken(GetCurrentProcess(), TokenQuery | 0x20, out nint token)) throw Error();
        try
        {
            if (!LookupPrivilegeValueW(null, "SeTcbPrivilege", out Luid luid)) throw Error();
            var privileges = new TokenPrivileges { Count = 1, Luid = luid, Attributes = 2 };
            if (!AdjustTokenPrivileges(token, false, ref privileges, 0, 0, 0)) throw Error();
            int error = Marshal.GetLastWin32Error(); if (error != 0) throw new Win32Exception(error);
        }
        finally { CloseHandle(token); }
    }
    internal static bool ActiveOwner(int session, string owner)
    {
        if (session < 0 || WTSGetActiveConsoleSessionId() != (uint)session || !WTSQueryUserToken((uint)session, out nint token)) return false;
        try { using var identity = new WindowsIdentity(token); return identity.User?.Value == owner && TokenSession(token) == session; }
        finally { CloseHandle(token); }
    }
    internal static bool AuthenticateClient(NamedPipeServerStream pipe, int session, string owner)
    {
        if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint pid) || !ProcessIdToSessionId(pid, out uint actualSession) || actualSession != session) return false;
        nint process = OpenProcess(QueryProcess, false, pid);
        if (process == 0) return false;
        try { return ActiveOwner(session, owner) && ProcessIdentity(process, owner, session); }
        finally { CloseHandle(process); }
    }
    internal static NamedPipeServerStream CreatePipe(int session, string owner)
    {
        nint descriptor = SecurityDescriptor(PipeSecuritySddl(owner));
        try
        {
            var attributes = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), Descriptor = descriptor };
            nint pipe = CreateNamedPipeW(@"\\.\pipe\" + PipeName(session), 0x3 | 0x40000000 | 0x80000, 0x8, 1, 16384, 16384, 1000, ref attributes);
            if (pipe == -1) throw Error();
            var handle = new SafePipeHandle(pipe, true);
            try { return new NamedPipeServerStream(PipeDirection.InOut, true, false, handle); }
            catch { handle.Dispose(); throw; }
        }
        finally { LocalFree(descriptor); }
    }
    internal static string PipeSecuritySddl(string owner) => "O:SYG:SYD:P(A;;GA;;;SY)(A;;GRGW;;;" + new SecurityIdentifier(owner).Value + ")";
    internal static nint SecurityDescriptor(string sddl)
    {
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1, out nint descriptor, out _)) throw Error();
        return descriptor;
    }
    internal static void GrantIdentityRead(string owner)
    {
        SetReadDacl(GetCurrentProcess(), "0x1000", owner);
        if (!OpenProcessToken(GetCurrentProcess(), TokenQuery | 0x40000, out nint token)) throw Error();
        try { SetReadDacl(token, "0x0008", owner); }
        finally { CloseHandle(token); }
    }
    static void SetReadDacl(nint handle, string rights, string owner)
    {
        nint descriptor = SecurityDescriptor("D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;" + rights + ";;;" + owner + ")");
        try { if (!SetKernelObjectSecurity(handle, 4, descriptor)) throw Error(); }
        finally { LocalFree(descriptor); }
    }
    internal static nint CreateStopEvent(int parent, int session)
    {
        nint descriptor = SecurityDescriptor("D:P(A;;GA;;;SY)(A;;GA;;;BA)");
        try
        {
            var attributes = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), Descriptor = descriptor };
            nint result = CreateEventW(ref attributes, true, false, StopEventName(parent, session)); int error = Marshal.GetLastWin32Error();
            if (result == 0) throw new Win32Exception(error);
            if (error == 183) { CloseHandle(result); throw new IOException("Secure worker stop event already exists."); }
            return result;
        }
        finally { LocalFree(descriptor); }
    }
    internal static nint CreateWorker(int session, string owner, nint job)
    {
        if (!TrustedImage(Environment.ProcessPath ?? "")) throw new IOException("Secure helper must run from its protected installation.");
        if (!OpenProcessToken(GetCurrentProcess(), 0x000F01FF, out nint original)) throw Error();
        nint token = 0, environment = 0, protectedEnvironment = 0;
        try
        {
            if (!DuplicateTokenEx(original, 0x000F01FF, 0, 2, 1, out token)) throw Error();
            if (!SetTokenInformation(token, 12, ref session, 4)) throw Error();
            if (!CreateEnvironmentBlock(out environment, token, false)) throw Error();
            protectedEnvironment = WorkerEnvironment(environment);
            var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Desktop = @"winsta0\default" };
            string command = "\"" + ProtectedExecutablePath + "\" --kvm-secure-worker " + session + " " + owner + " " + Environment.ProcessId;
            if (!CreateProcessAsUserW(token, ProtectedExecutablePath, new StringBuilder(command), 0, 0, false, 0x4 | 0x400, protectedEnvironment,
                Path.GetDirectoryName(ProtectedExecutablePath), ref startup, out ProcessInformation process)) throw Error();
            try
            {
                if (!AssignProcessToJobObject(job, process.Process)) throw Error();
                if (ResumeThread(process.Thread) == uint.MaxValue) throw Error();
                return process.Process;
            }
            catch { TerminateProcess(process.Process, 1); CloseHandle(process.Process); throw; }
            finally { CloseHandle(process.Thread); }
        }
        finally { if (protectedEnvironment != 0) Marshal.FreeHGlobal(protectedEnvironment); if (environment != 0) DestroyEnvironmentBlock(environment); if (token != 0) CloseHandle(token); CloseHandle(original); }
    }
    static nint WorkerEnvironment(nint original)
    {
        var entries = new List<string>(); int offset = 0;
        while (true)
        {
            string entry = Marshal.PtrToStringUni(original + offset * 2) ?? "";
            if (entry.Length == 0) break;
            offset += entry.Length + 1; if (offset > 65536) throw new IOException("Invalid worker environment.");
            entries.Add(entry);
        }
        return Marshal.StringToHGlobalUni(BuildWorkerEnvironment(entries));
    }
    internal static string BuildWorkerEnvironment(IEnumerable<string> original)
    {
        var entries = original.Where(entry => !entry.StartsWith("DOTNET_BUNDLE_EXTRACT_BASE_DIR=", StringComparison.OrdinalIgnoreCase)).ToList();
        if (entries.Any(entry => entry.Length == 0 || entry.Contains('\0'))) throw new IOException("Invalid worker environment entry.");
        entries.Add("DOTNET_BUNDLE_EXTRACT_BASE_DIR=" + ProtectedBundlePath);
        return string.Join('\0', entries.Order(StringComparer.OrdinalIgnoreCase)) + "\0\0";
    }
    internal static nint CreateWorkerJob()
    {
        nint job = CreateJobObjectW(0, null); if (job == 0) throw Error();
        var limit = new JobExtendedLimit { Basic = new() { LimitFlags = 0x2000 } };
        if (!SetInformationJobObject(job, 9, ref limit, (uint)Marshal.SizeOf<JobExtendedLimit>())) { var error = Error(); CloseHandle(job); throw error; }
        return job;
    }
    internal sealed record DesktopApi(Func<nint> Open, Func<nint, string> Name, Func<nint, bool> Attach, Action<nint> Close, Func<nint> Original, Func<string> Station);
    static readonly DesktopApi NativeDesktop = new(() => OpenInputDesktop(0, false, 0x181), ObjectName, SetThreadDesktop, handle => { CloseDesktop(handle); },
        () => GetThreadDesktop(GetCurrentThreadId()), () => ObjectName(GetProcessWindowStation()));
    internal sealed class Desktop : IDisposable
    {
        readonly Action release;
        readonly DesktopApi api;
        readonly int thread = Environment.CurrentManagedThreadId;
        readonly nint original;
        nint current;
        string name = "";
        bool disposed;
        internal Desktop(KvmInputSink sink) : this(sink.ReleaseAll, NativeDesktop) { }
        internal Desktop(Action release, DesktopApi api) { this.release = release; this.api = api; original = api.Original(); }
        void CheckThread()
        {
            if (thread != Environment.CurrentManagedThreadId) throw new InvalidOperationException("Desktop input must stay on its owning thread.");
        }
        public void Probe()
        {
            CheckThread(); if (disposed) throw new ObjectDisposedException(nameof(Desktop));
            if (!string.Equals(api.Station(), "WinSta0", StringComparison.OrdinalIgnoreCase)) throw new IOException("Worker is not on the interactive window station.");
            nint next = api.Open(); if (next == 0) throw Error();
            try
            {
                string nextName = api.Name(next);
                if (current != 0 && nextName == name) return;
                if (!api.Attach(next)) throw Error();
                nint old = current; current = next; next = 0; name = nextName;
                // Release on the newly active desktop; the previous desktop may reject SendInput.
                try { release(); } finally { if (old != 0) api.Close(old); }
            }
            finally { if (next != 0) api.Close(next); }
        }
        internal void ReleaseOnInputDesktop()
        {
            CheckThread(); if (disposed) return;
            // A lock/unlock can occur while the pipe read is blocked. Attach to the current
            // input desktop before releasing; SendInput can reject a now-inactive desktop.
            try { Probe(); }
            catch (Exception ex) when (ex is IOException or Win32Exception or UnauthorizedAccessException) { }
            release(); // A failed probe still gets the best-effort release on the last desktop.
        }
        public void Dispose()
        {
            CheckThread(); if (disposed) return;
            try { ReleaseOnInputDesktop(); }
            finally
            {
                disposed = true;
                if (current != 0)
                    try { api.Attach(original); }
                    finally { api.Close(current); current = 0; }
            }
        }
    }
    static string ObjectName(nint handle)
    {
        GetUserObjectInformationW(handle, 2, null, 0, out uint length);
        if (length is < 2 or > 65536) throw Error();
        var text = new StringBuilder((int)length / 2);
        if (!GetUserObjectInformationW(handle, 2, text, length, out _)) throw Error();
        return text.ToString();
    }
    [StructLayout(LayoutKind.Sequential)] struct Luid { public uint Low; public int High; }
    [StructLayout(LayoutKind.Sequential)] struct TokenPrivileges { public uint Count; public Luid Luid; public uint Attributes; }
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool LookupPrivilegeValueW(string? system, string name, out Luid luid);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool AdjustTokenPrivileges(nint token, bool disableAll, ref TokenPrivileges privileges, uint length, nint previous, nint required);
    [StructLayout(LayoutKind.Sequential)] internal struct SecurityAttributes { public int Length; public nint Descriptor; public bool Inherit; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct StartupInfo { public int Size; public string? Reserved, Desktop, Title; public uint X, Y, XSize, YSize, XCount, YCount, Fill, Flags; public ushort Show, ReservedSize; public nint ReservedData, Input, Output, Error; }
    [StructLayout(LayoutKind.Sequential)] struct ProcessInformation { public nint Process, Thread; public uint ProcessId, ThreadId; }
    [StructLayout(LayoutKind.Sequential)] struct JobBasicLimit { public long ProcessTime, JobTime; public uint LimitFlags; public nuint Minimum, Maximum; public uint ActiveProcesses; public nuint Affinity; public uint Priority, Scheduling; }
    [StructLayout(LayoutKind.Sequential)] struct IoCounters { public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes; }
    [StructLayout(LayoutKind.Sequential)] struct JobExtendedLimit { public JobBasicLimit Basic; public IoCounters Io; public nuint ProcessMemory, JobMemory, PeakProcess, PeakJob; }
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool CloseHandle(nint handle);
    [DllImport("kernel32.dll")] internal static extern nint GetCurrentProcess();
    [DllImport("kernel32.dll")] internal static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern nint OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool ProcessIdToSessionId(uint pid, out uint session);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern uint WaitForSingleObject(nint handle, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool QueryFullProcessImageNameW(nint process, uint flags, StringBuilder text, ref uint size);
    [DllImport("advapi32.dll", SetLastError = true)] internal static extern bool OpenProcessToken(nint process, uint access, out nint token);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool GetTokenInformation(nint token, int kind, out int information, uint size, out uint required);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool DuplicateTokenEx(nint token, uint access, nint attributes, int impersonation, int type, out nint duplicate);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool SetTokenInformation(nint token, int kind, ref int information, uint size);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CreateProcessAsUserW(nint token, string application, StringBuilder command, nint processAttributes, nint threadAttributes, bool inherit, uint flags, nint environment, string? directory, ref StartupInfo startup, out ProcessInformation information);
    [DllImport("userenv.dll", SetLastError = true)] static extern bool CreateEnvironmentBlock(out nint environment, nint token, bool inherit);
    [DllImport("userenv.dll")] static extern bool DestroyEnvironmentBlock(nint environment);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern nint CreateJobObjectW(nint attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetInformationJobObject(nint job, int kind, ref JobExtendedLimit information, uint size);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool AssignProcessToJobObject(nint job, nint process);
    [DllImport("kernel32.dll", SetLastError = true)] static extern uint ResumeThread(nint thread);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool TerminateProcess(nint process, uint code);
    [DllImport("wtsapi32.dll", SetLastError = true)] static extern bool WTSQueryUserToken(uint session, out nint token);
    [DllImport("kernel32.dll")] internal static extern uint WTSGetActiveConsoleSessionId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern nint CreateNamedPipeW(string name, uint access, uint mode, uint instances, uint output, uint input, uint timeout, ref SecurityAttributes attributes);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint pid);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string sddl, uint version, out nint descriptor, out uint size);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool SetKernelObjectSecurity(nint handle, uint information, nint descriptor);
    [DllImport("kernel32.dll")] static extern nint LocalFree(nint memory);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern nint CreateEventW(ref SecurityAttributes attributes, bool manual, bool initial, string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern nint OpenEventW(uint access, bool inherit, string name);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool SetEvent(nint handle);
    [DllImport("user32.dll", SetLastError = true)] static extern nint OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll", SetLastError = true)] static extern bool SetThreadDesktop(nint desktop);
    [DllImport("user32.dll", SetLastError = true)] static extern bool CloseDesktop(nint desktop);
    [DllImport("user32.dll")] static extern nint GetThreadDesktop(uint thread);
    [DllImport("user32.dll")] static extern nint GetProcessWindowStation();
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool GetUserObjectInformationW(nint handle, int kind, StringBuilder? information, uint size, out uint required);
}
