using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace OrbitToolbox;

/// <summary>Installs only the fixed, protected KVM input helper. Never run automatically during per-user setup.</summary>
public static class KvmSecureInstall
{
    public const string ServiceName = "OrbitToolboxKvmInput";
    public const string InstallArgument = "--kvm-install-secure-input";
    public const string RemoveArgument = "--kvm-remove-secure-input";
    const string RegistryParent = @"SOFTWARE\OrbitToolbox";
    const string RegistryPath = RegistryParent + @"\KvmSecureInput";
    static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    static readonly SecurityIdentifier SystemAccount = new(WellKnownSidType.LocalSystemSid, null);
    static readonly SecurityIdentifier Users = new(WellKnownSidType.BuiltinUsersSid, null);
    static readonly SecurityIdentifier TrustedInstaller = new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");
    static string? lastStatus;
    static string ProgramFilesRoot => Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
    public static string HelperDirectory => Path.Combine(ProgramFilesRoot, "OrbitToolbox", "KvmInput");
    static string BundleDirectory => Path.Combine(HelperDirectory, ".bundle");
    static string HelperExecutable => Path.Combine(HelperDirectory, "OrbitToolbox.exe");
    static string ServiceCommand => "\"" + HelperExecutable + "\" --kvm-secure-service";

    public static bool Installed
    {
        get
        {
            try
            {
                using var manager = OpenManager(ScManagerConnect);
                using var service = NativeOpenService(manager, ServiceName, ServiceQueryStatus);
                return !service.IsInvalid;
            }
            catch { return false; }
        }
    }

    public static string Status
    {
        get
        {
            if (lastStatus is { } message) return message;
            try
            {
                using var manager = OpenManager(ScManagerConnect);
                using var service = NativeOpenService(manager, ServiceName, ServiceQueryStatus);
                if (service.IsInvalid)
                    return Marshal.GetLastWin32Error() == ErrorServiceDoesNotExist ? "尚未安装锁屏输入后台服务" : "无法读取后台服务状态";
                var state = QueryState(service).CurrentState;
                return state == ServiceRunning ? "锁屏输入后台服务已安装，正在运行" : "锁屏输入后台服务已安装，当前未运行";
            }
            catch (Exception exception) { return "无法读取后台服务状态：" + exception.Message; }
        }
    }

    public static Task<bool> RequestInstallAsync(IWin32Window? owner = null)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User?.Value ?? throw new InvalidOperationException("无法确定当前用户 SID。");
        return RequestElevationAsync(InstallArgument + " " + sid, true, owner);
    }

    public static Task<bool> RequestRemoveAsync(IWin32Window? owner = null) => RequestElevationAsync(RemoveArgument, false, owner);

    static async Task<bool> RequestElevationAsync(string arguments, bool installing, IWin32Window? owner)
    {
        try
        {
            var executable = CurrentAppExecutable();
            var start = new ProcessStartInfo(executable, arguments)
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = Path.GetDirectoryName(executable)!,
                ErrorDialog = true,
                ErrorDialogParentHandle = owner?.Handle ?? IntPtr.Zero
            };
            using var process = Process.Start(start) ?? throw new IOException("未能启动管理员安装进程。");
            await process.WaitForExitAsync();
            var success = process.ExitCode == 0;
            lastStatus = success ? installing ? "后台服务安装或更新成功" : "后台服务已移除" : "后台服务操作失败，请查看管理员窗口中的错误提示";
            return success;
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 1223)
        {
            lastStatus = "已取消管理员授权";
            return false;
        }
        catch (Exception exception)
        {
            lastStatus = "后台服务操作失败：" + exception.Message;
            return false;
        }
    }

    /// <summary>Called only by the explicit administrator CLI. ownerSid is captured before UAC.</summary>
    public static int Install(string ownerSid)
    {
        try
        {
            RequireAdministrator();
            var verifiedOwner = VerifyInteractiveOwner(ownerSid);
            var sourceExecutable = CurrentAppExecutable();
            if (Path.GetDirectoryName(sourceExecutable)!.Equals(HelperDirectory, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("请从当前用户安装的星环工具箱执行后台服务更新。");
            if (File.Exists(Path.ChangeExtension(sourceExecutable, ".runtimeconfig.json")))
                throw new IOException("请从自包含的正式安装版安装后台服务，不支持开发目录中的框架依赖程序。");
            EnsureNoReparsePoints(sourceExecutable);
            VerifySingleLink(sourceExecutable);
            VerifyProgramFilesRoot();
            var parentDirectory = Path.GetDirectoryName(HelperDirectory)!;
            EnsureProtectedDirectory(parentDirectory);
            if (Directory.Exists(HelperDirectory)) VerifyProtectedTree(HelperDirectory);
            EnsureProtectedDirectory(HelperDirectory);
            EnsureProtectedDirectory(BundleDirectory);
            using var registry = OpenProtectedRegistry(verifiedOwner, create: true);
            using var manager = OpenManager(ScManagerConnect | ScManagerCreateService);
            using (var existing = OpenExistingService(manager))
            {
                if (existing != null)
                {
                    VerifyServiceConfiguration(existing);
                    VerifyServiceSecurity(existing);
                    StopService(existing);
                }
            }
            CopyHelperBinaries(sourceExecutable);
            registry!.SetValue("OwnerSid", verifiedOwner, RegistryValueKind.String);
            registry.Flush();
            using var service = OpenExistingService(manager) ?? CreateFixedService(manager);
            VerifyServiceConfiguration(service);
            if (!NativeChangeServiceConfig(service, ServiceWin32OwnProcess, ServiceAutoStart, ServiceErrorNormal, ServiceCommand,
                    null, IntPtr.Zero, null, "LocalSystem", null, "星环工具箱 KVM 锁屏输入"))
                ThrowLastError("设置 KVM 后台服务");
            ProtectServiceSecurity(service);
            SetServiceEnvironment();
            if (!NativeStartService(service, 0, IntPtr.Zero) && Marshal.GetLastWin32Error() != ErrorServiceAlreadyRunning)
                ThrowLastError("启动 KVM 后台服务");
            WaitForState(service, ServiceRunning, TimeSpan.FromSeconds(30));
            lastStatus = "后台服务已安装并启动；绑定用户为 " + verifiedOwner;
            return 0;
        }
        catch (Exception exception)
        {
            lastStatus = "后台服务安装或更新失败：" + exception.Message;
            return 1;
        }
    }

    /// <summary>Removes only the named helper service, protected helper directory and its machine configuration.</summary>
    public static int Remove()
    {
        try
        {
            RequireAdministrator();
            VerifyProgramFilesRoot();
            var helperDirectory = Path.GetFullPath(HelperDirectory);
            var expectedDirectory = Path.Combine(ProgramFilesRoot, "OrbitToolbox", "KvmInput");
            if (!helperDirectory.Equals(expectedDirectory, StringComparison.OrdinalIgnoreCase))
                throw new IOException("后台服务目录不符合固定安装路径。");
            EnsureNoReparsePoints(helperDirectory);
            if (Directory.Exists(Path.GetDirectoryName(helperDirectory)!)) VerifySafeDirectory(Path.GetDirectoryName(helperDirectory)!);
            if (Directory.Exists(helperDirectory)) VerifyProtectedTree(helperDirectory);
            using (var registry = OpenProtectedRegistry(null, create: false)) { }
            using (var manager = OpenManager(ScManagerConnect))
            using (var service = OpenExistingService(manager))
            {
                if (service != null)
                {
                    VerifyServiceConfiguration(service);
                    VerifyServiceSecurity(service);
                    StopService(service);
                    if (!NativeDeleteService(service) && Marshal.GetLastWin32Error() != ErrorServiceMarkedForDelete)
                        ThrowLastError("移除 KVM 后台服务");
                }
            }
            // The only recursive deletion target is the validated, fixed Program Files helper directory.
            if (Directory.Exists(helperDirectory)) Directory.Delete(helperDirectory, recursive: true);
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            machine.DeleteSubKeyTree(RegistryPath, throwOnMissingSubKey: false);
            lastStatus = "后台服务已移除；当前用户的 KVM 配对设置已保留";
            return 0;
        }
        catch (Exception exception)
        {
            lastStatus = "后台服务移除失败：" + exception.Message;
            return 1;
        }
    }

    static void RequireAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            throw new UnauthorizedAccessException("安装或移除后台服务需要管理员 UAC 授权。");
    }

    static string VerifyInteractiveOwner(string ownerSid)
    {
        SecurityIdentifier requested;
        try { requested = new SecurityIdentifier(ownerSid); }
        catch (ArgumentException) { throw new ArgumentException("当前用户 SID 无效。", nameof(ownerSid)); }
        using var current = Process.GetCurrentProcess();
        var username = QuerySessionString(current.SessionId, WtsUserName);
        var domain = QuerySessionString(current.SessionId, WtsDomainName);
        if (string.IsNullOrWhiteSpace(username)) throw new UnauthorizedAccessException("无法核对当前交互会话的登录用户。");
        var account = new NTAccount(string.IsNullOrWhiteSpace(domain) ? username : domain + "\\" + username);
        var interactiveSid = (SecurityIdentifier)account.Translate(typeof(SecurityIdentifier));
        if (!interactiveSid.Equals(requested))
            throw new UnauthorizedAccessException("传入的 SID 不属于当前交互登录用户，拒绝为其他账户安装服务。");
        return requested.Value;
    }

    static string QuerySessionString(int sessionId, int informationClass)
    {
        if (!NativeWtsQuerySessionInformation(IntPtr.Zero, sessionId, informationClass, out var value, out _))
            ThrowLastError("核对当前登录会话");
        try { return Marshal.PtrToStringUni(value) ?? ""; }
        finally { NativeWtsFreeMemory(value); }
    }

    static string CurrentAppExecutable()
    {
        var executable = Path.GetFullPath(Environment.ProcessPath ?? throw new IOException("无法定位当前应用。"));
        if (!Path.GetFileName(executable).Equals("OrbitToolbox.exe", StringComparison.OrdinalIgnoreCase))
            throw new IOException("后台服务只能从已发布的 OrbitToolbox.exe 安装。");
        return executable;
    }

    static void VerifyProgramFilesRoot()
    {
        if (string.IsNullOrWhiteSpace(ProgramFilesRoot) || !Path.IsPathFullyQualified(ProgramFilesRoot) || ProgramFilesRoot.StartsWith(@"\\", StringComparison.Ordinal))
            throw new IOException("无法确定本机 Program Files 目录。");
        EnsureNoReparsePoints(ProgramFilesRoot);
        VerifySafeDirectory(ProgramFilesRoot, allowTrustedInstaller: true);
    }

    static void EnsureNoReparsePoints(string path)
    {
        var fullPath = Path.GetFullPath(path);
        if (fullPath.StartsWith(@"\\", StringComparison.Ordinal)) throw new IOException("后台服务不支持网络路径。");
        var root = Path.GetPathRoot(fullPath)!;
        var current = root;
        foreach (var component in fullPath[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, component);
            if (!File.Exists(current) && !Directory.Exists(current))
            {
                try { _ = File.GetAttributes(current); }
                catch (FileNotFoundException) { continue; }
                catch (DirectoryNotFoundException) { continue; }
            }
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("后台服务路径不允许符号链接、联接或重解析点：" + current);
        }
    }

    static bool TrustedWriter(IdentityReference identity, bool allowTrustedInstaller = false) =>
        identity.Equals(SystemAccount) || identity.Equals(Administrators) || allowTrustedInstaller && identity.Equals(TrustedInstaller);

    internal static void VerifyAclSecurity(RawSecurityDescriptor security, int writeMask, bool allowTrustedInstaller, string context)
    {
        if (security.Owner == null || !TrustedWriter(security.Owner, allowTrustedInstaller) || security.DiscretionaryAcl == null)
            throw new UnauthorizedAccessException(context + "的所有者或权限不安全，拒绝使用。");
        writeMask |= 0x10000000 | 0x40000000; // GENERIC_ALL / GENERIC_WRITE must also fail closed.
        foreach (GenericAce ace in security.DiscretionaryAcl)
        {
            if ((ace.AceFlags & AceFlags.InheritOnly) != 0) continue;
            if (ace is not QualifiedAce qualified) throw new UnauthorizedAccessException(context + "包含无法确认的权限规则。");
            if (qualified.AceQualifier == AceQualifier.AccessAllowed && (qualified.AccessMask & writeMask) != 0 &&
                !TrustedWriter(qualified.SecurityIdentifier, allowTrustedInstaller))
                throw new UnauthorizedAccessException(context + "允许非管理员写入或控制，拒绝使用。");
        }
    }

    static void VerifySafeDirectory(string directory, bool allowTrustedInstaller = false)
    {
        EnsureNoReparsePoints(directory);
        if (!Directory.Exists(directory)) throw new IOException("后台服务路径不是目录：" + directory);
        var security = new DirectoryInfo(directory).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
        const FileSystemRights writeMask = FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.WriteAttributes |
            FileSystemRights.WriteExtendedAttributes | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles |
            FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
        VerifyAclSecurity(new RawSecurityDescriptor(security.GetSecurityDescriptorBinaryForm(), 0), (int)writeMask, allowTrustedInstaller, "目录 " + directory);
    }

    static void VerifySafeFile(string path)
    {
        EnsureNoReparsePoints(path);
        VerifySingleLink(path);
        var security = new FileInfo(path).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
        const FileSystemRights writeMask = FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.WriteAttributes |
            FileSystemRights.WriteExtendedAttributes | FileSystemRights.Delete | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
        VerifyAclSecurity(new RawSecurityDescriptor(security.GetSecurityDescriptorBinaryForm(), 0), (int)writeMask, false, "文件 " + path);
    }

    static void VerifySingleLink(string path)
    {
        using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!NativeGetFileInformationByHandle(file, out var information)) ThrowLastError("检查后台服务文件");
        if (information.NumberOfLinks != 1) throw new IOException("后台服务文件不允许硬链接：" + path);
    }

    static void VerifyProtectedTree(string directory)
    {
        VerifySafeDirectory(directory);
        foreach (var child in Directory.EnumerateFileSystemEntries(directory))
        {
            var attributes = File.GetAttributes(child);
            if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("后台服务目录中存在重解析点：" + child);
            if ((attributes & FileAttributes.Directory) != 0) VerifyProtectedTree(child);
            else VerifySafeFile(child);
        }
    }

    static DirectorySecurity DirectoryAcl()
    {
        var security = new DirectorySecurity();
        security.SetOwner(Administrators);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        var inheritance = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        security.AddAccessRule(new FileSystemAccessRule(SystemAccount, FileSystemRights.FullControl, inheritance, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(Administrators, FileSystemRights.FullControl, inheritance, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.ReadAndExecute, inheritance, PropagationFlags.None, AccessControlType.Allow));
        return security;
    }

    static void EnsureProtectedDirectory(string directory)
    {
        EnsureNoReparsePoints(directory);
        if (Directory.Exists(directory)) VerifySafeDirectory(directory);
        else DirectoryAcl().CreateDirectory(directory);
        new DirectoryInfo(directory).SetAccessControl(DirectoryAcl());
        VerifySafeDirectory(directory);
    }

    static void ProtectFile(string path)
    {
        var security = new FileSecurity();
        security.SetOwner(Administrators);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(SystemAccount, FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(Administrators, FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.ReadAndExecute, AccessControlType.Allow));
        new FileInfo(path).SetAccessControl(security);
    }

    static void CopyHelperBinaries(string sourceExecutable)
    {
        var sourceDirectory = Path.GetDirectoryName(sourceExecutable)!;
        var sourceFiles = new[] { sourceExecutable }.Concat(Directory.EnumerateFiles(sourceDirectory, "*.dll", SearchOption.TopDirectoryOnly)).ToArray();
        foreach (var source in sourceFiles)
        {
            EnsureNoReparsePoints(source);
            VerifySingleLink(source);
            var destination = Path.Combine(HelperDirectory, Path.GetFileName(source));
            var temporary = Path.Combine(HelperDirectory, ".update-" + Guid.NewGuid().ToString("N"));
            try
            {
                using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    input.CopyTo(output);
                    output.Flush(flushToDisk: true);
                }
                ProtectFile(temporary);
                File.Move(temporary, destination, overwrite: true);
                ProtectFile(destination);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        // Normalize every pre-existing child as well; user-writable or linked entries were rejected before stopping the service.
        ProtectTree(HelperDirectory);
        VerifyProtectedTree(HelperDirectory);
    }

    static void ProtectTree(string directory)
    {
        new DirectoryInfo(directory).SetAccessControl(DirectoryAcl());
        foreach (var child in Directory.EnumerateFileSystemEntries(directory))
        {
            if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0) throw new IOException("后台服务目录中存在重解析点。");
            if (Directory.Exists(child)) ProtectTree(child);
            else ProtectFile(child);
        }
    }

    static RegistrySecurity RegistryAcl()
    {
        var security = new RegistrySecurity();
        security.SetOwner(Administrators);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new RegistryAccessRule(SystemAccount, RegistryRights.FullControl, InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new RegistryAccessRule(Administrators, RegistryRights.FullControl, InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new RegistryAccessRule(Users, RegistryRights.ReadKey, InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));
        return security;
    }

    static void VerifyRegistrySecurity(RegistryKey key)
    {
        var security = key.GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
        const RegistryRights writeMask = RegistryRights.SetValue | RegistryRights.CreateSubKey | RegistryRights.Delete | RegistryRights.ChangePermissions | RegistryRights.TakeOwnership;
        VerifyAclSecurity(new RawSecurityDescriptor(security.GetSecurityDescriptorBinaryForm(), 0), (int)writeMask, false, "后台服务注册表项");
    }

    static RegistryKey? OpenProtectedRegistry(string? ownerSid, bool create)
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var parent = machine.OpenSubKey(RegistryParent, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.FullControl)
            ?? (create ? machine.CreateSubKey(RegistryParent, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryAcl()) : null);
        if (parent == null) return null;
        VerifyRegistrySecurity(parent);
        if (create) parent.SetAccessControl(RegistryAcl());
        var key = parent.OpenSubKey("KvmSecureInput", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.FullControl)
            ?? (create ? parent.CreateSubKey("KvmSecureInput", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryAcl()) : null);
        if (key == null) return null;
        try
        {
            VerifyRegistrySecurity(key);
            var existingOwner = key.GetValue("OwnerSid", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            if (create && !string.IsNullOrEmpty(existingOwner) && !string.Equals(existingOwner, ownerSid, StringComparison.Ordinal))
                throw new UnauthorizedAccessException("后台服务已绑定另一名 Windows 用户，请先由管理员明确移除旧服务。");
            if (create) key.SetAccessControl(RegistryAcl());
            return key;
        }
        catch { key.Dispose(); throw; }
    }

    static void SetServiceEnvironment()
    {
        // The .NET host extracts bundled native libraries before Main; SYSTEM must never load them from a user-writable temp directory.
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var serviceKey = machine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + ServiceName,
            RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.FullControl)
            ?? throw new IOException("无法打开固定 KVM 后台服务的注册表配置。");
        VerifyRegistrySecurity(serviceKey);
        serviceKey.SetAccessControl(RegistryAcl());
        serviceKey.SetValue("Environment", new[] { "DOTNET_BUNDLE_EXTRACT_BASE_DIR=" + BundleDirectory }, RegistryValueKind.MultiString);
        serviceKey.Flush();
    }

    static ServiceHandle OpenManager(uint access)
    {
        var manager = NativeOpenScManager(null, null, access);
        if (manager.IsInvalid) { manager.Dispose(); ThrowLastError("打开 Windows 服务管理器"); }
        return manager;
    }

    static ServiceHandle? OpenExistingService(ServiceHandle manager)
    {
        var service = NativeOpenService(manager, ServiceName, ServiceAllAccess);
        if (!service.IsInvalid) return service;
        var error = Marshal.GetLastWin32Error();
        service.Dispose();
        if (error == ErrorServiceDoesNotExist) return null;
        throw new Win32Exception(error, "打开 KVM 后台服务失败");
    }

    static ServiceHandle CreateFixedService(ServiceHandle manager)
    {
        var service = NativeCreateService(manager, ServiceName, "星环工具箱 KVM 锁屏输入", ServiceAllAccess,
            ServiceWin32OwnProcess, ServiceAutoStart, ServiceErrorNormal, ServiceCommand, null, IntPtr.Zero, null, "LocalSystem", null);
        if (service.IsInvalid) { service.Dispose(); ThrowLastError("创建 KVM 后台服务"); }
        return service;
    }

    static void VerifyServiceConfiguration(ServiceHandle service)
    {
        _ = NativeQueryServiceConfig(service, IntPtr.Zero, 0, out var length);
        if (length <= 0) ThrowLastError("读取 KVM 后台服务配置");
        var memory = Marshal.AllocHGlobal(checked((int)length));
        try
        {
            if (!NativeQueryServiceConfig(service, memory, length, out _)) ThrowLastError("读取 KVM 后台服务配置");
            var config = Marshal.PtrToStructure<ServiceConfiguration>(memory);
            var command = Marshal.PtrToStringUni(config.BinaryPathName) ?? "";
            var account = Marshal.PtrToStringUni(config.ServiceStartName) ?? "";
            if (!command.Equals(ServiceCommand, StringComparison.OrdinalIgnoreCase) || config.ServiceType != ServiceWin32OwnProcess ||
                !(account.Equals("LocalSystem", StringComparison.OrdinalIgnoreCase) || account.Equals(@"NT AUTHORITY\SYSTEM", StringComparison.OrdinalIgnoreCase)))
                throw new UnauthorizedAccessException("同名服务的程序路径、账户或类型不符合固定 KVM 服务配置，拒绝修改。");
        }
        finally { Marshal.FreeHGlobal(memory); }
    }

    static void VerifyServiceSecurity(ServiceHandle service)
    {
        _ = NativeQueryServiceObjectSecurity(service, OwnerSecurityInformation | DaclSecurityInformation, null, 0, out var needed);
        if (needed == 0) ThrowLastError("读取 KVM 后台服务权限");
        var descriptor = new byte[checked((int)needed)];
        if (!NativeQueryServiceObjectSecurity(service, OwnerSecurityInformation | DaclSecurityInformation, descriptor, needed, out _))
            ThrowLastError("读取 KVM 后台服务权限");
        var security = new RawSecurityDescriptor(descriptor, 0);
        const int writeMask = 0x0002 | 0x0010 | 0x0020 | 0x0100 | 0x10000 | 0x40000 | 0x80000 | 0x20000000;
        VerifyAclSecurity(security, writeMask, false, "同名 KVM 服务");
    }

    static void ProtectServiceSecurity(ServiceHandle service)
    {
        const string sddl = "O:BAG:BAD:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;CCLCRC;;;BU)";
        if (!NativeConvertStringSecurityDescriptor(sddl, 1, out var descriptor, out _)) ThrowLastError("创建后台服务权限");
        try
        {
            if (!NativeSetServiceObjectSecurity(service, OwnerSecurityInformation | DaclSecurityInformation, descriptor))
                ThrowLastError("保护 KVM 后台服务权限");
        }
        finally { _ = NativeLocalFree(descriptor); }
        VerifyServiceSecurity(service);
    }

    static ServiceState QueryState(ServiceHandle service)
    {
        if (!NativeQueryServiceStatusEx(service, 0, out var state, (uint)Marshal.SizeOf<ServiceState>(), out _))
            ThrowLastError("读取 KVM 后台服务运行状态");
        return state;
    }

    static void StopService(ServiceHandle service)
    {
        var state = QueryState(service);
        if (state.CurrentState == ServiceStopped) return;
        if (state.CurrentState != ServiceStopPending && !NativeControlService(service, ServiceControlStop, out _) &&
            Marshal.GetLastWin32Error() != ErrorServiceNotActive) ThrowLastError("停止 KVM 后台服务");
        WaitForState(service, ServiceStopped, TimeSpan.FromSeconds(30));
    }

    static void WaitForState(ServiceHandle service, uint expected, TimeSpan timeout)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < timeout)
        {
            var state = QueryState(service);
            if (state.CurrentState == expected) return;
            if (expected == ServiceRunning && state.CurrentState == ServiceStopped)
                throw new Win32Exception((int)state.Win32ExitCode, "KVM 后台服务启动后停止，请检查服务运行条件");
            Thread.Sleep(100);
        }
        throw new TimeoutException(expected == ServiceStopped ? "等待 KVM 后台服务停止超时；未继续修改文件。" : "等待 KVM 后台服务启动超时。");
    }

    static void ThrowLastError(string action) => throw new Win32Exception(Marshal.GetLastWin32Error(), action + "失败");

    const uint ScManagerConnect = 0x0001, ScManagerCreateService = 0x0002;
    const uint ServiceAllAccess = 0xF01FF, ServiceQueryStatus = 0x0004, ServiceWin32OwnProcess = 0x0010;
    const uint ServiceAutoStart = 2, ServiceErrorNormal = 1, ServiceControlStop = 1;
    const uint ServiceStopped = 1, ServiceStopPending = 3, ServiceRunning = 4;
    const uint OwnerSecurityInformation = 1, DaclSecurityInformation = 4;
    const int ErrorServiceDoesNotExist = 1060, ErrorServiceNotActive = 1062, ErrorServiceAlreadyRunning = 1056, ErrorServiceMarkedForDelete = 1072;
    const int WtsUserName = 5, WtsDomainName = 7;

    sealed class ServiceHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public ServiceHandle() : base(ownsHandle: true) { }
        protected override bool ReleaseHandle() => NativeCloseServiceHandle(handle);
    }

    [StructLayout(LayoutKind.Sequential)] struct ServiceState
    {
        public uint ServiceType, CurrentState, ControlsAccepted, Win32ExitCode, ServiceSpecificExitCode, CheckPoint, WaitHint, ProcessId, ServiceFlags;
    }
    [StructLayout(LayoutKind.Sequential)] struct ServiceStatus
    {
        public uint ServiceType, CurrentState, ControlsAccepted, Win32ExitCode, ServiceSpecificExitCode, CheckPoint, WaitHint;
    }
    [StructLayout(LayoutKind.Sequential)] struct ServiceConfiguration
    {
        public uint ServiceType, StartType, ErrorControl;
        public IntPtr BinaryPathName, LoadOrderGroup;
        public uint TagId;
        public IntPtr Dependencies, ServiceStartName, DisplayName;
    }
    [StructLayout(LayoutKind.Sequential)] struct FileInformation
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime, LastAccessTime, LastWriteTime;
        public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }

    [DllImport("advapi32.dll", EntryPoint = "OpenSCManagerW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern ServiceHandle NativeOpenScManager(string? machine, string? database, uint access);
    [DllImport("advapi32.dll", EntryPoint = "OpenServiceW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern ServiceHandle NativeOpenService(ServiceHandle manager, string name, uint access);
    [DllImport("advapi32.dll", EntryPoint = "CreateServiceW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern ServiceHandle NativeCreateService(ServiceHandle manager, string name, string displayName, uint access, uint type, uint start, uint error,
        string binaryPath, string? loadOrder, IntPtr tag, string? dependencies, string? account, string? password);
    [DllImport("advapi32.dll", EntryPoint = "ChangeServiceConfigW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] static extern bool NativeChangeServiceConfig(ServiceHandle service, uint type, uint start, uint error,
        string binaryPath, string? loadOrder, IntPtr tag, string? dependencies, string? account, string? password, string displayName);
    [DllImport("advapi32.dll", EntryPoint = "QueryServiceConfigW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] static extern bool NativeQueryServiceConfig(ServiceHandle service, IntPtr config, uint size, out uint needed);
    [DllImport("advapi32.dll", EntryPoint = "QueryServiceStatusEx", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] static extern bool NativeQueryServiceStatusEx(ServiceHandle service, int level, out ServiceState state, uint size, out uint needed);
    [DllImport("advapi32.dll", EntryPoint = "ControlService", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] static extern bool NativeControlService(ServiceHandle service, uint control, out ServiceStatus status);
    [DllImport("advapi32.dll", EntryPoint = "StartServiceW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] static extern bool NativeStartService(ServiceHandle service, uint count, IntPtr arguments);
    [DllImport("advapi32.dll", EntryPoint = "DeleteService", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] static extern bool NativeDeleteService(ServiceHandle service);
    [DllImport("advapi32.dll", EntryPoint = "CloseServiceHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] static extern bool NativeCloseServiceHandle(IntPtr service);
    [DllImport("advapi32.dll", EntryPoint = "QueryServiceObjectSecurity", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] static extern bool NativeQueryServiceObjectSecurity(ServiceHandle service, uint information,
        [Out] byte[]? descriptor, uint size, out uint needed);
    [DllImport("advapi32.dll", EntryPoint = "SetServiceObjectSecurity", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] static extern bool NativeSetServiceObjectSecurity(ServiceHandle service, uint information, IntPtr descriptor);
    [DllImport("advapi32.dll", EntryPoint = "ConvertStringSecurityDescriptorToSecurityDescriptorW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] static extern bool NativeConvertStringSecurityDescriptor(string text, uint revision, out IntPtr descriptor, out uint size);
    [DllImport("kernel32.dll", EntryPoint = "LocalFree")] static extern IntPtr NativeLocalFree(IntPtr memory);
    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] static extern bool NativeGetFileInformationByHandle(SafeFileHandle file, out FileInformation information);
    [DllImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] static extern bool NativeWtsQuerySessionInformation(IntPtr server, int session, int informationClass, out IntPtr buffer, out uint bytes);
    [DllImport("wtsapi32.dll", EntryPoint = "WTSFreeMemory")] static extern void NativeWtsFreeMemory(IntPtr memory);
}
