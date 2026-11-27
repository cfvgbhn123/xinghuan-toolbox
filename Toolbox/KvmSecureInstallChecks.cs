using System.Security.AccessControl;
using System.Security.Principal;

namespace OrbitToolbox;

internal static class KvmSecureInstallChecks
{
    internal static void Run(Action<bool, string> check)
    {
        static bool Accept(string sddl, int writes, bool installer = false)
        {
            try { KvmSecureInstall.VerifyAclSecurity(new RawSecurityDescriptor(sddl), writes, installer, "check"); return true; }
            catch (UnauthorizedAccessException) { return false; }
        }
        check(Accept("O:BAG:BAD:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;GR;;;BU)", 0x2), "Helper permission gate accepts SYSTEM/admin writes and user read access");
        check(!Accept("O:BUG:BAD:P(A;;GA;;;SY)(A;;GA;;;BA)", 0x2), "Helper permission gate rejects an untrusted object owner even with a restricted DACL");
        var nullDacl = new RawSecurityDescriptor(ControlFlags.DiscretionaryAclPresent, new SecurityIdentifier("S-1-5-32-544"), null, null, null);
        bool rejectedNull = false;
        try { KvmSecureInstall.VerifyAclSecurity(nullDacl, 2, false, "check"); } catch (UnauthorizedAccessException) { rejectedNull = true; }
        check(rejectedNull, "Helper permission gate rejects a null DACL instead of treating unrestricted access as safe");
        check(!Accept("O:BAG:BAD:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;GA;;;BU)", 0x2), "Generic all access from ordinary users cannot bypass helper permission checks");
        check(!Accept("O:BAG:BAD:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;GW;;;BU)", 0x2), "Generic write access from ordinary users cannot bypass helper permission checks");
        check(!Accept("O:BAG:BAD:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;0x2;;;BU)", 0x2), "User-writable machine configuration is rejected before service installation");
        check(!Accept("O:BAG:BAD:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;0x20;;;BU)", 0x20), "Service control rights held by ordinary users are rejected before updating an existing service");
        const string trustedInstaller = "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";
        string root = "O:" + trustedInstaller + "G:BAD:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;GA;;;" + trustedInstaller + ")";
        check(Accept(root, 2, true) && !Accept(root, 2), "TrustedInstaller is permitted only for the OS-owned parent directory, not arbitrary helper objects");
        string expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "OrbitToolbox", "KvmInput");
        check(KvmSecureInstall.HelperDirectory == expected && KvmSecureInstall.ServiceName == KvmSecureNative.ServiceName,
            "Installer and worker share the fixed protected helper location and service identity");
    }
}
