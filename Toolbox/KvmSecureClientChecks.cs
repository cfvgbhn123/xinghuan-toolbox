using System.Diagnostics;
using System.IO.Pipes;

namespace OrbitToolbox;

internal static class KvmSecureClientChecks
{
    public static int Run()
    {
        var log = new List<string>();
        void Check(bool passed, string name) { log.Add((passed ? "PASS " : "FAIL ") + name); if (!passed) throw new Exception(name); }
        try { RunAsync(Check).GetAwaiter().GetResult(); return 0; }
        catch (Exception ex) { log.Add(ex.ToString()); return 1; }
        finally { File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "kvm-secure-client-checks.txt"), log); }
    }
    public static async Task RunAsync(Action<bool, string> check)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = deadline.Token;
        static bool Rejects(Action action) { try { action(); return false; } catch (IOException) { return true; } }
        var key = new KvmInput(1, (int)Keys.A, 0x1e);
        using (var unavailable = new KvmSecureClient(_ => Task.FromException<KvmSecureClient.Endpoint>(new IOException("not installed")), TimeSpan.FromMilliseconds(20)))
        {
            unavailable.ReleaseAll(); unavailable.ReleaseAll();
            check(!unavailable.Ready && Rejects(() => unavailable.Apply(key)), "Unavailable secure service never accepts or buffers a password key");
        }

        string name = "OrbitKvmClientCheck-" + Guid.NewGuid().ToString("N");
        using (var server = NewServer(name))
        using (var client = new KvmSecureClient(ct => Connect(name, ct), TimeSpan.FromMilliseconds(20)))
        {
            await server.WaitForConnectionAsync(token).ConfigureAwait(false);
            check(!client.Ready && Rejects(() => client.Apply(key)), "Connected pipe is not trusted ready before the server's desktop probe response");
            await KvmConnection.WriteAsync(server, new("ready"), token).ConfigureAwait(false);
            await Until(() => client.Ready, token).ConfigureAwait(false);
            var received = new List<KvmInput>(); var reader = new KvmFrameReader();
            var inputs = new[] { new KvmInput(2, X: 1, Y: 2), new KvmInput(2, X: 2, Y: 3), key, key with { Flags = 2 } };
            foreach (var input in inputs) client.Apply(input);
            client.ReleaseAll(); client.ReleaseAll();
            int releases = 0, pings = 0;
            while (received.Count < inputs.Length || releases < 2 || pings == 0)
            {
                var message = await reader.ReadAsync(server, token).ConfigureAwait(false);
                if (message.Type == "input") received.Add(message.Input!);
                else if (message.Type == "release") releases++;
                else if (message.Type == "ping") { pings++; await KvmConnection.WriteAsync(server, new("pong"), token).ConfigureAwait(false); }
                else throw new IOException("Unexpected client frame.");
            }
            check(received.SequenceEqual(inputs) && releases == 2 && client.Ready,
                "Secure client preserves every input delta, key order, idempotent release, and ping/pong frames");
            await KvmConnection.WriteAsync(server, new("error"), token).ConfigureAwait(false);
            await Until(() => !client.Ready, token).ConfigureAwait(false);
            check(Rejects(() => client.Apply(key)), "Worker error immediately revokes readiness and rejects further password input");
        }

        await CheckReconnection(key, check, token).ConfigureAwait(false);
        await CheckBackpressure(key, check, token).ConfigureAwait(false);

        name = "OrbitKvmClientCheck-" + Guid.NewGuid().ToString("N");
        int attempts = 0;
        using (var server = NewServer(name))
        using (var client = new KvmSecureClient(ct => Interlocked.Increment(ref attempts) == 1 ? Connect(name, ct)
            : Task.FromException<KvmSecureClient.Endpoint>(new IOException("offline")), TimeSpan.FromMilliseconds(20)))
        {
            await server.WaitForConnectionAsync(token).ConfigureAwait(false);
            await KvmConnection.WriteAsync(server, new("ready"), token).ConfigureAwait(false);
            await Until(() => client.Ready, token).ConfigureAwait(false);
            var elapsed = Stopwatch.StartNew();
            // Keep the pipe open without replying to pings: OS connectivity alone is insufficient.
            await Until(() => !client.Ready, token).ConfigureAwait(false);
            check(elapsed.ElapsedMilliseconds is >= 3500 and < 7000 && Rejects(() => client.Apply(key)),
                "A connected worker that stops sending pong is rejected after the four-second deadline");
        }

        name = "OrbitKvmClientCheck-" + Guid.NewGuid().ToString("N");
        using (var server = NewServer(name))
        using (var untrusted = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            var accept = server.WaitForConnectionAsync(token);
            await untrusted.ConnectAsync(token).ConfigureAwait(false); await accept.ConfigureAwait(false);
            bool rejected = false;
            try { using var identity = KvmSecureClient.VerifyServer(untrusted, Process.GetCurrentProcess().SessionId); }
            catch (UnauthorizedAccessException) { rejected = true; }
            check(rejected, "An ordinary same-session pipe server cannot impersonate the protected LocalSystem worker");
        }
    }
    static NamedPipeServerStream NewServer(string name) => new(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous, 4096, 4096);
    static async Task<KvmSecureClient.Endpoint> Connect(string name, CancellationToken token)
    {
        var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        try { await pipe.ConnectAsync(token).ConfigureAwait(false); return new(pipe); }
        catch { pipe.Dispose(); throw; }
    }
    static async Task Until(Func<bool> condition, CancellationToken token)
    { while (!condition()) await Task.Delay(10, token).ConfigureAwait(false); }
    static async Task CheckReconnection(KvmInput key, Action<bool, string> check, CancellationToken token)
    {
        string name = "OrbitKvmClientCheck-" + Guid.NewGuid().ToString("N");
        using var first = NewServer(name);
        using var client = new KvmSecureClient(ct => Connect(name, ct), TimeSpan.FromMilliseconds(20));
        await first.WaitForConnectionAsync(token).ConfigureAwait(false);
        await KvmConnection.WriteAsync(first, new("ready"), token).ConfigureAwait(false);
        await Until(() => client.Ready, token).ConfigureAwait(false);
        client.Apply(key);
        var message = await new KvmFrameReader().ReadAsync(first, token).ConfigureAwait(false);
        check(message.Type == "input" && message.Input == key, "First worker receives a held key before disconnection");
        first.Dispose();
        await Until(() => !client.Ready, token).ConfigureAwait(false);
        using var second = NewServer(name);
        await second.WaitForConnectionAsync(token).ConfigureAwait(false);
        await KvmConnection.WriteAsync(second, new("ready"), token).ConfigureAwait(false);
        await Until(() => client.Ready, token).ConfigureAwait(false);
        var next = key with { Code = (int)Keys.B, Scan = 0x30 };
        client.Apply(next);
        message = await new KvmFrameReader().ReadAsync(second, token).ConfigureAwait(false);
        check(message.Type == "input" && message.Input == next,
            "Reconnected worker receives only newly submitted input and never replays the prior password key");
        client.Dispose();
        bool rejected = false; try { client.Apply(key); } catch (IOException) { rejected = true; }
        client.ReleaseAll(); client.Dispose();
        check(!client.Ready && rejected, "Dispose rejects input immediately and repeated cleanup remains safe");
    }
    static async Task CheckBackpressure(KvmInput key, Action<bool, string> check, CancellationToken token)
    {
        using var blocked = new BlockedWorker(); int attempts = 0;
        using var client = new KvmSecureClient(_ => Interlocked.Increment(ref attempts) == 1
            ? Task.FromResult(new KvmSecureClient.Endpoint(blocked))
            : Task.FromException<KvmSecureClient.Endpoint>(new IOException("offline")), TimeSpan.FromMilliseconds(20));
        await Until(() => client.Ready, token).ConfigureAwait(false);
        var elapsed = Stopwatch.StartNew(); bool rejected = false;
        for (int i = 0; i < 20000 && !rejected; i++)
            try { client.Apply(key); } catch (IOException) { rejected = true; }
        check(rejected && !client.Ready && elapsed.ElapsedMilliseconds < 1000 && blocked.Disposed,
            "Full fixed queue closes a stalled worker and rejects input without blocking the caller");

        using var timeoutWorker = new BlockedWorker(); attempts = 0;
        using var timeoutClient = new KvmSecureClient(_ => Interlocked.Increment(ref attempts) == 1
            ? Task.FromResult(new KvmSecureClient.Endpoint(timeoutWorker))
            : Task.FromException<KvmSecureClient.Endpoint>(new IOException("offline")), TimeSpan.FromMilliseconds(20));
        await Until(() => timeoutClient.Ready, token).ConfigureAwait(false);
        timeoutClient.Apply(key);
        elapsed.Restart();
        await Until(() => !timeoutClient.Ready, token).ConfigureAwait(false);
        check(timeoutWorker.Disposed && elapsed.ElapsedMilliseconds < 1200,
            "A stalled pipe write is cancelled promptly rather than retaining old password input");
    }
    sealed class BlockedWorker : Stream
    {
        readonly MemoryStream hello = new();
        readonly CancellationTokenSource closed = new();
        public bool Disposed { get; private set; }
        public BlockedWorker()
        { KvmConnection.WriteAsync(hello, new("ready"), CancellationToken.None).GetAwaiter().GetResult(); hello.Position = 0; }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (hello.Position < hello.Length) return await hello.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, closed.Token);
            await Task.Delay(Timeout.Infinite, linked.Token).ConfigureAwait(false); return 0;
        }
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, closed.Token);
            await Task.Delay(Timeout.Infinite, linked.Token).ConfigureAwait(false);
        }
        protected override void Dispose(bool disposing) { if (!Disposed) { Disposed = true; closed.Cancel(); } base.Dispose(disposing); }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
