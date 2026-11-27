using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace OrbitToolbox;

internal sealed class KvmConnection : IDisposable
{
    readonly TcpClient client;
    readonly SslStream stream;
    readonly CancellationTokenSource stop = new();
    readonly KvmOutgoingQueue outgoing = new(1024);
    readonly object inputGate = new();
    readonly KvmInputSink? sink;
    readonly KvmTrafficPriority priority;
    bool controlled;
    int disposed;
    public bool IsOpen => Volatile.Read(ref disposed) == 0;
    public bool Controlled { get { lock (inputGate) return controlled; } }
    public string PriorityStatus => priority.Status;
    internal KvmConnection(TcpClient client, SslStream stream, KvmInputSink? sink = null)
    { this.client = client; this.stream = stream; this.sink = sink; priority = new(client.Client.SafeHandle); }
    public static async Task<KvmConnection> ConnectAsync(KvmSettings settings, CancellationToken cancellation)
    {
        settings.Validate();
        var client = new TcpClient { NoDelay = true, SendBufferSize = 16 * 1024 };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation); deadline.CancelAfter(5000);
        try
        {
            await client.ConnectAsync(settings.Host, settings.Port, deadline.Token).ConfigureAwait(false);
            byte[] pin = Convert.FromHexString(settings.PairingCode[..64]);
            var stream = new SslStream(client.GetStream(), false, (_, certificate, _, _) => certificate != null
                && CryptographicOperations.FixedTimeEquals(pin, SHA256.HashData(certificate.GetRawCertData())));
            try
            {
                await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "OrbitToolbox KVM",
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13 }, deadline.Token).ConfigureAwait(false);
                byte[] hello = new byte[33]; hello[0] = KvmProtocol.Version; Convert.FromHexString(settings.PairingCode[65..]).CopyTo(hello, 1);
                await stream.WriteAsync(hello, deadline.Token).ConfigureAwait(false);
                byte[] response = new byte[1]; await stream.ReadExactlyAsync(response, deadline.Token).ConfigureAwait(false);
                if (response[0] != 1) throw new IOException(response[0] == 3 ? "KVM 通信协议版本不兼容。" : "KVM 配对码不匹配。");
                return new(client, stream);
            }
            catch { stream.Dispose(); throw; }
        }
        catch { client.Dispose(); throw; }
    }
    public static async Task<KvmConnection> AcceptAsync(TcpClient client, X509Certificate2 cert, string code,
        CancellationToken cancellation, KvmInputSink? sink = null)
    {
        client.NoDelay = true; client.SendBufferSize = 16 * 1024;
        var stream = new SslStream(client.GetStream(), false);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation); deadline.CancelAfter(5000);
        try
        {
            await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = cert,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13 }, deadline.Token).ConfigureAwait(false);
            byte[] received = new byte[33]; await stream.ReadExactlyAsync(received, deadline.Token).ConfigureAwait(false);
            bool compatible = received[0] == KvmProtocol.Version;
            bool authenticated = compatible && CryptographicOperations.FixedTimeEquals(received.AsSpan(1), Convert.FromHexString(code[65..]));
            CryptographicOperations.ZeroMemory(received);
            await stream.WriteAsync(new byte[] { authenticated ? (byte)1 : compatible ? (byte)0 : (byte)3 }, deadline.Token).ConfigureAwait(false);
            if (!authenticated) throw new AuthenticationException("配对码不匹配。");
            return new(client, stream, sink);
        }
        catch { stream.Dispose(); client.Dispose(); throw; }
    }
    public bool Send(KvmMessage message)
    {
        if (!IsOpen) return false;
        if (outgoing.TryEnqueue(message)) return true;
        Dispose(); return false; // Never block a low-level hook; release on backpressure.
    }
    public bool SetControlled(bool value)
    {
        lock (inputGate)
        {
            sink?.ReleaseAll(); controlled = value && IsOpen; return controlled;
        }
    }
    public void Apply(KvmInput input)
    {
        if (!input.Valid) throw new IOException("无效 KVM 输入数据。");
        lock (inputGate) { if (controlled && IsOpen) sink?.Apply(input); }
    }
    public async Task RunAsync(Func<KvmMessage, Task> receive)
    {
        var writer = WriteLoopAsync(); var pulse = PulseAsync();
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            var reader = new KvmFrameReader();
            while (!stop.IsCancellationRequested)
            {
                deadline.CancelAfter(4000);
                var message = await reader.ReadAsync(stream, deadline.Token).ConfigureAwait(false);
                if (message.Type == "ping") continue;
                await receive(message).WaitAsync(deadline.Token).ConfigureAwait(false);
            }
        }
        finally
        {
            Dispose();
            try { await Task.WhenAll(writer, pulse).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or SocketException) { }
        }
    }
    async Task WriteLoopAsync()
    {
        try
        {
            using var writer = new KvmFrameWriter();
            var batch = new List<KvmMessage>(KvmFrameWriter.MaximumBatch);
            while (await outgoing.ReadAsync(stop.Token).ConfigureAwait(false) is { } message)
            {
                batch.Clear(); batch.Add(message);
                // Drain only what is already available. A key/button never waits for a batch timer.
                while (batch.Count < KvmFrameWriter.MaximumBatch && outgoing.TryRead(out var next)) batch.Add(next!);
                await writer.WriteAsync(stream, batch, stop.Token).ConfigureAwait(false);
            }
        }
        finally { Dispose(); }
    }
    async Task PulseAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stop.Token).ConfigureAwait(false))
            if (!Send(new("ping"))) return;
    }
    internal static async Task WriteAsync(Stream stream, KvmMessage message, CancellationToken cancellation)
    {
        using var writer = new KvmFrameWriter();
        await writer.WriteAsync(stream, message, cancellation).ConfigureAwait(false);
    }
    internal static async Task<KvmMessage> ReadAsync(Stream stream, CancellationToken cancellation)
        => await new KvmFrameReader().ReadAsync(stream, cancellation).ConfigureAwait(false);
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        stop.Cancel(); outgoing.Complete(); priority.Dispose(); client.Dispose(); stream.Dispose();
        lock (inputGate) { controlled = false; sink?.ReleaseAll(); }
    }
}

// Keep every relative movement intact: SendInput pointer acceleration is nonlinear.
// Only combine complete wire frames into writes; never combine their input deltas.
internal sealed class KvmOutgoingQueue(int capacity, int maximumAgeMs = 250)
{
    readonly record struct Pending(KvmMessage Message, long Created);
    readonly object gate = new();
    readonly Queue<Pending> pending = new();
    readonly SemaphoreSlim available = new(0);
    bool completed;
    internal int Count { get { lock (gate) return pending.Count; } }
    bool Stale => pending.Count > 0 && Stopwatch.GetElapsedTime(pending.Peek().Created).TotalMilliseconds > maximumAgeMs;
    public bool TryEnqueue(KvmMessage message)
    {
        lock (gate)
        {
            if (completed || pending.Count >= capacity || Stale) return false;
            pending.Enqueue(new(message, Stopwatch.GetTimestamp())); available.Release(); return true;
        }
    }
    KvmMessage Dequeue()
    {
        if (Stale) throw new IOException("KVM 发送积压，已恢复本机键鼠。");
        return pending.Dequeue().Message;
    }
    public bool TryRead(out KvmMessage? message)
    {
        lock (gate)
        {
            if (pending.Count == 0) { message = null; return false; }
            available.Wait(0); message = Dequeue(); return true;
        }
    }
    public async ValueTask<KvmMessage?> ReadAsync(CancellationToken cancellation)
    {
        while (true)
        {
            await available.WaitAsync(cancellation).ConfigureAwait(false);
            lock (gate)
            {
                if (pending.Count > 0) return Dequeue();
                if (completed) return null;
            }
        }
    }
    public void Complete()
    {
        lock (gate) { if (completed) return; completed = true; pending.Clear(); available.Release(); }
    }
}

internal sealed class KvmFrameWriter : IDisposable
{
    internal const int MaximumBatch = 256;
    readonly ArrayBufferWriter<byte> body = new(2048), batch = new(8192);
    readonly Utf8JsonWriter json;
    public KvmFrameWriter() { json = new(body); }
    void Append(KvmMessage message)
    {
        body.Clear(); json.Reset(body); JsonSerializer.Serialize(json, message, KvmFrameReader.JsonOptions); json.Flush();
        int size = body.WrittenCount;
        if (size is < 1 or > 2048) throw new IOException("KVM 消息长度无效。");
        Span<byte> frame = batch.GetSpan(size + 4);
        BinaryPrimitives.WriteInt32BigEndian(frame, size); body.WrittenSpan.CopyTo(frame[4..]); batch.Advance(size + 4);
    }
    public ValueTask WriteAsync(Stream stream, KvmMessage message, CancellationToken cancellation)
    {
        batch.Clear(); Append(message); return stream.WriteAsync(batch.WrittenMemory, cancellation);
    }
    // A batch is a sequence of unchanged v1 frames, readable by every existing slave.
    public ValueTask WriteAsync(Stream stream, IReadOnlyList<KvmMessage> messages, CancellationToken cancellation)
    {
        batch.Clear(); foreach (var message in messages) Append(message);
        return stream.WriteAsync(batch.WrittenMemory, cancellation);
    }
    public void Dispose() => json.Dispose();
}

internal sealed class KvmFrameReader
{
    internal static readonly JsonSerializerOptions JsonOptions = new() { MaxDepth = 4 };
    readonly byte[] buffer = new byte[2052];
    public async ValueTask<KvmMessage> ReadAsync(Stream stream, CancellationToken cancellation)
    {
        await stream.ReadExactlyAsync(buffer.AsMemory(0, 4), cancellation).ConfigureAwait(false);
        int size = BinaryPrimitives.ReadInt32BigEndian(buffer.AsSpan(0, 4));
        if (size is < 1 or > 2048) throw new IOException("KVM 消息长度无效。");
        await stream.ReadExactlyAsync(buffer.AsMemory(4, size), cancellation).ConfigureAwait(false);
        try { return JsonSerializer.Deserialize<KvmMessage>(buffer.AsSpan(4, size), JsonOptions) ?? throw new IOException("KVM 消息无效。"); }
        catch (JsonException ex) { throw new IOException("KVM 消息无效。", ex); }
    }
}
