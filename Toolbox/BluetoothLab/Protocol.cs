using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace OrbitBleLab;

internal sealed record LabReply(string Message, byte[]? Notification = null, string? SafeAction = null, byte[]? FollowupNotification = null);
internal sealed class PairStore(string folder)
{
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("OrbitBleLab:one-client:v1");
    readonly string file = Path.Combine(folder, "paired-client.dpapi");
    public byte[]? Load()
    {
        if (!File.Exists(file)) return null;
        byte[]? clear = null;
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length is < 1 or > 4096) throw new InvalidDataException();
            byte[] ciphertext = new byte[(int)stream.Length]; stream.ReadExactly(ciphertext);
            clear = ProtectedData.Unprotect(ciphertext, Entropy, DataProtectionScope.CurrentUser);
            if (clear.Length != 16) throw new InvalidDataException();
            return clear.ToArray();
        }
        finally { if (clear is not null) CryptographicOperations.ZeroMemory(clear); }
    }
    public void Save(byte[] value)
    {
        if (value.Length != 16) throw new InvalidDataException();
        byte[] ciphertext = ProtectedData.Protect(value, Entropy, DataProtectionScope.CurrentUser);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { stream.Write(ciphertext); stream.Flush(true); }
            File.Move(temporary, file, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    public void Clear() => File.Delete(file);
}

// A small independent state machine implementing only publicly observed packet fields.
// It contains no radio API, physical lighting, power-management, shell or appliance code.
internal sealed class LabProtocol
{
    public const string TestSerial = "ORBIT-LAB-01";
    readonly PairStore store;
    readonly Func<DateTimeOffset> now;
    byte[]? paired;
    string? authorizedSession;
    DateTimeOffset windowEnds;
    public bool Power { get; private set; }
    public bool HasPairedClient => paired is not null;
    public int WindowSeconds => Math.Max(0, (int)Math.Ceiling((windowEnds - now()).TotalSeconds));
    public LabProtocol(PairStore store, Func<DateTimeOffset>? clock = null) { this.store = store; now = clock ?? (() => DateTimeOffset.UtcNow); paired = store.Load(); }
    public void OpenWindow() { if (paired is null) windowEnds = now().AddSeconds(60); }
    public void CloseWindow() { windowEnds = DateTimeOffset.MinValue; }
    public void Disconnect(string session) { if (authorizedSession == session) authorizedSession = null; }
    public void Stop() { CloseWindow(); authorizedSession = null; }
    public void Forget()
    {
        store.Clear(); if (paired is not null) CryptographicOperations.ZeroMemory(paired); paired = null; Stop();
    }
    public LabReply Process(string session, byte[] request)
    {
        if (request.Length != 18 || request[0] != 0x43) return new("unsupported：仅接受已查证的 18 字节实验帧。");
        byte opcode = request[1];
        if (opcode == 0x67)
        {
            byte[] candidate = request.AsSpan(2, 16).ToArray();
            if (candidate.All(v => v == 0) || candidate.All(v => v == 255)) return new("配对请求包含空标识，未接受。", Packet(0x63, 0x03));
            if (paired is not null)
            {
                if (!CryptographicOperations.FixedTimeEquals(paired, candidate)) return new("已有一个登记客户端，拒绝替换。", Packet(0x63, 0x03));
                authorizedSession = session; return new("登记客户端已恢复实验会话。", Packet(0x63, 0x04));
            }
            if (WindowSeconds == 0) return new("新配对已拒绝：请在本机手动开放 60 秒窗口。", Packet(0x63, 0x03));
            // The user's 60-second window button is the physical/local confirmation.
            // First client wins; an additional confirmation prompt is intentionally absent.
            store.Save(candidate); paired = candidate.ToArray(); authorizedSession = session; CloseWindow();
            return new("窗口内首个客户端已本地批准并加密登记；米家绑定仍待手机验证。", Packet(0x63, 0x01), null, Packet(0x63, 0x02));
        }
        if (authorizedSession != session) return new("控制请求已拒绝：本连接尚未完成实验配对。");
        if (opcode == 0x40)
        {
            if (request[2] is not (1 or 2) || request.AsSpan(3).ContainsAnyExcept((byte)0)) return new("unsupported：开关帧参数不在已查证范围内。");
            Power = request[2] == 1;
            return new(Power ? "实验逻辑开关=开；只请求显示星环工具箱。" : "实验逻辑开关=关；只显示本实验窗口。", null, Power ? "show_toolbox" : "show_lab");
        }
        if (opcode == 0x44)
        {
            if (request.AsSpan(2).ContainsAnyExcept((byte)0)) return new("unsupported：查询状态帧含未查证参数。");
            byte[] state = Packet(0x45, Power ? (byte)1 : (byte)2);
            state[3] = 2; state[7] = 255; state[8] = 50; BinaryPrimitives.WriteUInt16BigEndian(state.AsSpan(9), 4000);
            return new("返回实验内部状态（无物理灯，白光/亮度/色温为固定测试值）。", state);
        }
        if (opcode == 0x5e)
        {
            byte[] serial = Packet(0x5f); Encoding.ASCII.GetBytes(TestSerial).CopyTo(serial, 2);
            return new("返回醒目的 ORBIT 本地测试序列标识；非任何原厂设备身份。", serial);
        }
        return new($"unsupported：命令 0x{opcode:X2} 未实现；名称/版本及其它原厂字段未伪造。");
    }
    static byte[] Packet(byte opcode, byte value = 0) { byte[] result = new byte[18]; result[0] = 0x43; result[1] = opcode; result[2] = value; return result; }
}

// Pure user-intent versus Windows-status model; no WinRT types or radio effects.
internal sealed class AdvertisingIntent
{
    public bool Desired { get; private set; }
    public bool Running { get; private set; }
    public void Start() { Desired = true; Running = false; }
    public void Stop() { Desired = false; Running = false; }
    public bool Started()
    {
        if (!Desired) { Running = false; return false; }
        bool transition = !Running; Running = true; return transition;
    }
    public void Unavailable() { Running = false; }
}
