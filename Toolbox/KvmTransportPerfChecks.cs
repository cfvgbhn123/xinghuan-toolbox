using System.Buffers.Binary;
using System.Diagnostics;
using System.Text.Json;

namespace OrbitToolbox;

internal static class KvmTransportPerfChecks
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        using var deadline = new CancellationTokenSource(15000);
        CancellationToken cancellation = deadline.Token;
        await KvmTrafficPriorityChecks.RunAsync(check, cancellation);
        var sample = new KvmMessage("input", new(2, X: 13, Y: -8));
        using (var stream = new SlowWriteStream())
        {
            await KvmConnection.WriteAsync(stream, sample, cancellation);
            check(stream.Writes == 1 && LegacyRead(stream.ToArray()).SequenceEqual(new[] { sample }),
                "Each complete v1 frame uses one stream write and remains readable by the original protocol");
        }
        var codecSamples = new[] { sample, new KvmMessage(new string('x', 1500)), new KvmMessage("release"), sample };
        using (var stream = new SlowWriteStream())
        using (var writer = new KvmFrameWriter())
        {
            await writer.WriteAsync(stream, codecSamples, cancellation);
            check(stream.Writes == 1 && LegacyRead(stream.ToArray()).SequenceEqual(codecSamples),
                "A single batch keeps separate v1 frames intact across large and small JSON bodies");
            using var fragmented = new FragmentedStream(stream.ToArray()); var reader = new KvmFrameReader();
            var actual = new List<KvmMessage>();
            while (fragmented.Position < fragmented.Length) actual.Add(await reader.ReadAsync(fragmented, cancellation));
            check(actual.SequenceEqual(codecSamples), "Reusable receiver reads every frame through fragmented network reads");
        }
        using (var legacy = new MemoryStream())
        {
            foreach (var message in codecSamples)
            {
                byte[] body = JsonSerializer.SerializeToUtf8Bytes(message), header = new byte[4];
                BinaryPrimitives.WriteInt32BigEndian(header, body.Length);
                await legacy.WriteAsync(header, cancellation); await legacy.WriteAsync(body, cancellation);
            }
            legacy.Position = 0; var reader = new KvmFrameReader(); var actual = new List<KvmMessage>();
            while (legacy.Position < legacy.Length) actual.Add(await reader.ReadAsync(legacy, cancellation));
            check(actual.SequenceEqual(codecSamples), "Optimized receiver remains compatible with legacy two-write senders");
        }
        var expected = new List<KvmMessage>(); var burstQueue = new KvmOutgoingQueue(1024);
        using (var stream = new SlowWriteStream(3, true))
        {
            Add(new("input", new(2, X: 1, Y: -1))); Task drain = DrainAsync(burstQueue, stream, cancellation);
            await stream.FirstStarted.Task.WaitAsync(cancellation);
            for (int i = 0; i < 1000; i++)
            {
                Add(new("input", new(2, X: i % 7 - 3, Y: i % 5 - 2)));
                if (i == 200) Add(new("input", new(1, 0x41, 0x1e)));
                if (i == 350) Add(new("input", new(3, 1)));
                if (i == 500) Add(new("input", new(3, 6, Data: 120)));
                if (i == 650) Add(new("input", new(3, 1, Flags: 2)));
                if (i == 800) Add(new("input", new(1, 0x41, 0x1e, 2)));
                if (i == 900) { Add(new("release")); Add(new("acquire")); }
            }
            Add(new("perf-end")); int queued = burstQueue.Count; stream.ReleaseFirst.TrySetResult(); await drain;
            var actual = LegacyRead(stream.ToArray());
            check(queued == expected.Count - 1 && actual.SequenceEqual(expected),
                "Slow writer preserves every mouse amplitude, zero/reverse movement, click, wheel, key and control frame in exact order");
            check(stream.Writes <= 5 && actual.Count > 1000,
                "Queued input burst batches over 1000 complete frames into at most five writes without dropping input");
        }
        await RateAsync(1000, 12, "1000 Hz");
        await RateAsync(8000, 4, "8000 Hz");
        var bounded = new KvmOutgoingQueue(2);
        check(bounded.TryEnqueue(new("acquire")) && bounded.TryEnqueue(new("release")) && !bounded.TryEnqueue(sample),
            "Reliable input queue has a fixed capacity and reports backpressure instead of blocking input capture");
        bounded.Complete(); check(await bounded.ReadAsync(cancellation) == null && !bounded.TryEnqueue(sample),
            "Disconnect clears pending input and wakes the waiting writer");
        var stale = new KvmOutgoingQueue(4, 10); stale.TryEnqueue(sample); await Task.Delay(30, cancellation);
        bool rejected = !stale.TryEnqueue(new("release")), staleRead = false;
        try { await stale.ReadAsync(cancellation); } catch (IOException) { staleRead = true; }
        check(rejected && staleRead, "Stale queue rejects new input and stops old cursor replay so the connection restores local control");
        var empty = new KvmOutgoingQueue(4); using var cancelled = new CancellationTokenSource();
        ValueTask<KvmMessage?> waiting = empty.ReadAsync(cancelled.Token); cancelled.Cancel(); bool woke = false;
        try { await waiting; } catch (OperationCanceledException) { woke = true; }
        check(woke, "Cancellation immediately wakes an idle input writer");

        void Add(KvmMessage message)
        {
            if (!burstQueue.TryEnqueue(message)) throw new IOException("Unexpected burst backpressure");
            expected.Add(message);
        }
        async Task RateAsync(int rate, int writeDelay, string name)
        {
            var queue = new KvmOutgoingQueue(1024); var sent = new List<KvmMessage>();
            using var stream = new SlowWriteStream(writeDelay);
            Task drain = DrainAsync(queue, stream, cancellation); var watch = Stopwatch.StartNew(); int generated = 0, peak = 0;
            while (generated < rate)
            {
                // Model scheduled arrivals at the requested device polling rate, catching up
                // if Windows wakes the producer after more than one polling interval.
                int due = Math.Min(rate, (int)(watch.Elapsed.TotalSeconds * rate) + 1);
                while (generated < due)
                {
                    var input = new KvmMessage("input", new(2, X: generated % 9 - 4, Y: generated % 7 - 3));
                    if (!queue.TryEnqueue(input)) throw new IOException(name + " unexpectedly hit backpressure");
                    sent.Add(input); generated++; peak = Math.Max(peak, queue.Count);
                }
                if (generated < rate) await Task.Delay(1, cancellation);
            }
            var end = new KvmMessage("perf-end"); sent.Add(end);
            if (!queue.TryEnqueue(end)) throw new IOException("End marker hit backpressure");
            await drain; var actual = LegacyRead(stream.ToArray());
            check(actual.SequenceEqual(sent) && stream.Writes < rate / 2 && peak < 1024,
                name + " simulated arrivals with " + writeDelay + " ms writes preserve all frames without overflow (" + stream.Writes + " writes, peak " + peak + " queued)");
        }
    }
    static async Task DrainAsync(KvmOutgoingQueue queue, Stream stream, CancellationToken cancellation)
    {
        using var writer = new KvmFrameWriter(); var batch = new List<KvmMessage>(KvmFrameWriter.MaximumBatch);
        while (await queue.ReadAsync(cancellation) is { } first)
        {
            batch.Clear(); batch.Add(first);
            while (batch.Count < KvmFrameWriter.MaximumBatch && queue.TryRead(out var next)) batch.Add(next!);
            await writer.WriteAsync(stream, batch, cancellation);
            if (batch.Any(m => m.Type == "perf-end")) { queue.Complete(); return; }
        }
    }
    // Deliberately implement the original reader independently of the optimized codec.
    static List<KvmMessage> LegacyRead(byte[] bytes)
    {
        var messages = new List<KvmMessage>(); int offset = 0;
        while (offset < bytes.Length)
        {
            if (bytes.Length - offset < 4) throw new IOException("Truncated legacy header");
            int size = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(offset, 4)); offset += 4;
            if (size is < 1 or > 2048 || bytes.Length - offset < size) throw new IOException("Invalid legacy body");
            messages.Add(JsonSerializer.Deserialize<KvmMessage>(bytes.AsSpan(offset, size), new JsonSerializerOptions { MaxDepth = 4 })!); offset += size;
        }
        return messages;
    }
    sealed class SlowWriteStream(int delayMs = 0, bool gateFirst = false) : MemoryStream
    {
        public int Writes;
        public readonly TaskCompletionSource FirstStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource ReleaseFirst = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Writes++;
            if (Writes == 1) { FirstStarted.TrySetResult(); if (gateFirst) await ReleaseFirst.Task.WaitAsync(cancellationToken); }
            if (delayMs > 0) await Task.Delay(delayMs, cancellationToken);
            await base.WriteAsync(buffer, cancellationToken);
        }
    }
    sealed class FragmentedStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => base.ReadAsync(buffer[..Math.Min(3, buffer.Length)], cancellationToken);
    }
}

internal static class KvmTrafficPriorityChecks
{
    public static async Task RunAsync(Action<bool, string> check, CancellationToken cancellation)
    {
        int closed = 0, added = 0;
        using (var socket = Handle())
        using (var failed = new KvmTrafficPriority(socket, new(() => new(0, 1068), (_, _) => { added++; return new(true); }, _ => closed++)))
        {
            await failed.Initialization.WaitAsync(cancellation);
            check(failed.Status.Contains("1068") && added == 0 && closed == 0,
                "Unavailable qWAVE returns an explicit error status without attempting flow setup or closing invalid handles");
        }
        using (var socket = Handle())
        using (var failed = new KvmTrafficPriority(socket, new(() => new(21), (_, actual) => { added++; return new(false, actual == 0x7001 ? 5 : 6); }, _ => Interlocked.Increment(ref closed))))
        {
            await failed.Initialization.WaitAsync(cancellation);
            check(failed.Status.Contains("错误码 5") && added == 1 && closed == 1,
                "Failed flow admission releases its qWAVE handle once and falls back with the native error code");
        }
        using (var socket = Handle())
        using (var missing = new KvmTrafficPriority(socket, new(() => throw new DllNotFoundException(), (_, _) => new(true), _ => { })))
        {
            await missing.Initialization.WaitAsync(cancellation);
            check(missing.Status.Contains("126"), "Missing qWAVE DLL is a nonfatal, visible fallback");
        }
        closed = 0; added = 0;
        using (var socket = Handle())
        using (var success = new KvmTrafficPriority(socket, new(() => new(22), (_, _) => { added++; return new(true); }, _ => Interlocked.Increment(ref closed))))
        {
            await success.Initialization.WaitAsync(cancellation);
            check(success.Status == "已请求控制优先级" && added == 1, "Successful qWAVE admission reports a request without promising network enforcement");
            Parallel.For(0, 64, _ => success.Dispose()); await success.WaitForCleanupAsync().WaitAsync(cancellation);
            check(closed == 1, "Concurrent connection disposal closes an admitted priority handle exactly once");
        }
        await RaceAsync(false); await RaceAsync(true);

        async Task RaceAsync(bool blockAdd)
        {
            int closes = 0, adds = 0;
            using var socket = Handle(); using var release = new ManualResetEventSlim();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var api = new KvmTrafficPriority.Api(
                () => { if (!blockAdd) { entered.TrySetResult(); release.Wait(cancellation); } return new(23); },
                (_, actual) => { Interlocked.Increment(ref adds); if (blockAdd) { entered.TrySetResult(); release.Wait(cancellation); } return new(actual == 0x7001); },
                _ => Interlocked.Increment(ref closes));
            using var priority = new KvmTrafficPriority(socket, api);
            try
            {
                await entered.Task.WaitAsync(cancellation);
                check(priority.Status == "请求中", "Priority setup runs in the background while native " + (blockAdd ? "flow admission" : "initialization") + " is blocked");
                var watch = Stopwatch.StartNew(); priority.Dispose(); socket.Dispose();
                check(watch.ElapsedMilliseconds < 100 && !socket.IsClosed,
                    "Disposal returns promptly and pins the socket throughout in-flight native priority setup");
            }
            finally { release.Set(); }
            await priority.WaitForCleanupAsync().WaitAsync(cancellation);
            check(closes == 1 && adds == (blockAdd ? 1 : 0) && socket.IsClosed && priority.Status.Contains("连接已关闭"),
                "Disposal during " + (blockAdd ? "flow admission" : "handle creation") + " releases both handles once without publishing stale success");
        }
        static System.Net.Sockets.SafeSocketHandle Handle() => new((nint)0x7001, false);
    }
}
