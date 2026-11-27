using System.Runtime.InteropServices;

namespace OrbitToolbox;

internal static class KvmDesktopState
{
    [DllImport("user32.dll")] static extern nint GetThreadDesktop(uint threadId);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetUserObjectInformationW(nint handle, int index, out int value, uint bytes, out uint needed);
    public static bool IsInputDesktop()
    {
        // UOI_IO asks whether this process thread's desktop currently receives input.
        // It neither opens Winlogon nor attempts to change its security descriptor.
        nint desktop = GetThreadDesktop(GetCurrentThreadId());
        return desktop != 0 && GetUserObjectInformationW(desktop, 6, out int active, 4, out _) && active != 0;
    }
}

internal sealed record KvmSlaveInputAccess(Action<KvmInput> Inject, Func<bool> Available);
