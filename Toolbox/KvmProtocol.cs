namespace OrbitToolbox;

// Stable LAN protocol v1. Shortcut definitions and master switching policy never go on the wire.
// A compatible master may change its shortcut implementation without updating the slave.
internal static class KvmProtocol { public const byte Version = 1; }
internal sealed record KvmInput(int Kind, int Code = 0, int Scan = 0, int Flags = 0, int X = 0, int Y = 0, int Data = 0)
{
    public bool Up => (Flags & 2) != 0;
    public bool Extended => (Flags & 1) != 0;
    public bool Valid => Kind switch
    {
        1 => Code is > 0 and < 256 && Scan is >= 0 and <= 255 && (Flags & ~3) == 0,
        2 => X is >= -32768 and <= 32767 && Y is >= -32768 and <= 32767,
        3 => Code is >= 1 and <= 7 && (Flags & ~2) == 0 && Data is >= -32768 and <= 32767,
        _ => false
    };
}
internal sealed record KvmMessage(string Type, KvmInput? Input = null);
