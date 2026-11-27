using System.Runtime.InteropServices;

namespace OrbitToolbox;
internal static class KvmRawMouseChecks
{
    [DllImport("user32.dll", SetLastError = true)] static extern uint GetRegisteredRawInputDevices([Out] KvmRawMouseWindow.Device[]? devices, ref uint count, uint size);
    static KvmRawMouseWindow.Device[] Registrations()
    {
        uint count = 0, size = (uint)Marshal.SizeOf<KvmRawMouseWindow.Device>();
        GetRegisteredRawInputDevices(null, ref count, size); var devices = new KvmRawMouseWindow.Device[count];
        if (count > 0 && GetRegisteredRawInputDevices(devices, ref count, size) == uint.MaxValue) throw new IOException("Cannot inspect raw registration");
        return devices.Take((int)count).ToArray();
    }
    public static int Run()
    {
        var log = new List<string>();
        void Check(bool valid, string name) { log.Add((valid ? "PASS " : "FAIL ") + name); if (!valid) throw new Exception(name); }
        try
        {
            Check(Marshal.SizeOf<KvmRawMouseWindow.Mouse>() == 24 && Marshal.OffsetOf<KvmRawMouseWindow.Mouse>("Buttons").ToInt32() == 4
                && Marshal.OffsetOf<KvmRawMouseWindow.Mouse>("X").ToInt32() == 12 && Marshal.OffsetOf<KvmRawMouseWindow.Mouse>("Y").ToInt32() == 16, "Raw mouse native union layout matches Win32");
            Check(Marshal.SizeOf<KvmRawMouseWindow.Header>() == (nint.Size == 8 ? 24 : 16), "Raw header follows native pointer width");
            var events = new List<KvmInput>(); var mapper = new KvmMouseMapper(events.Add, virtualDesktop => virtualDesktop ? new(-1920, 0, 3840, 1080) : new(0, 0, 1920, 1080));
            mapper.Process(0, 0, 3, -2, 0, 0);
            Check(events.SequenceEqual(new[] { new KvmInput(2, X: 3, Y: -2) }), "Relative counts are forwarded unchanged, including device zero touchpad reports");
            events.Clear(); mapper.Process(1, 0, 5, 7, 1, 0); mapper.Process(1, 0, -2, 4, 0, 0); mapper.Process(1, 0, 0, 0, 2, 0);
            Check(events.Count == 4 && events[0].Kind == 2 && events[1] == new KvmInput(3, 1) && events[2].Kind == 2 && events[3] == new KvmInput(3, 1, Flags: 2), "Motion, drag down, motion and drag up retain hardware report order");
            events.Clear(); mapper.Process(1, 0, 0, 0, 0x400, -120); mapper.Process(1, 0, 0, 0, 0x800, 120);
            Check(events.SequenceEqual(new[] { new KvmInput(3, 6, Data: -120), new KvmInput(3, 7, Data: 120) }), "Signed vertical and horizontal wheel deltas stay distinct");
            events.Clear(); mapper.Process(1, 0, 0, 0, 0x3ff, 0);
            Check(events.Count == 10 && events.Where((e, i) => e.Code != i / 2 + 1 || e.Up != (i % 2 == 1)).Count() == 0, "All five mouse buttons preserve down/up flags");
            events.Clear(); mapper.Process(1, 0, 100000, -100000, 0, 0);
            Check(events.All(e => e.Valid) && events.Sum(e => e.X) == 100000 && events.Sum(e => e.Y) == -100000, "Oversized raw displacement is split without clipping or changing total travel");
            events.Clear(); mapper.Process(2, 1, 0, 0, 0, 0); mapper.Process(2, 1, 65535, 65535, 0, 0);
            Check(events.Count == 1 && events[0].X == 1919 && events[0].Y == 1079, "Absolute devices establish a baseline before emitting bounded relative travel");
            events.Clear(); mapper.Process(3, 3, 0, 0, 0, 0); mapper.Process(3, 3, 65535, 65535, 0, 0);
            Check(events.Count == 1 && events[0].X == 3839 && events[0].Y == 1079, "Absolute virtual desktop supports negative monitor origins");
            mapper.Reset(); events.Clear(); mapper.Process(3, 3, 32768, 32768, 0, 0);
            Check(events.Count == 0, "Switching destinations resets absolute baselines without a cursor jump");
            events.Clear(); var watch = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 100000; i++) mapper.Process(1, 0, (i % 7) - 3, (i % 5) - 2, 0, 0);
            watch.Stop(); int expected = Enumerable.Range(0, 100000).Count(i => (i % 7) - 3 != 0 || (i % 5) - 2 != 0);
            Check(events.Count == expected && events.All(e => e.Valid), "High-rate raw reports retain individual amplitudes without cursor warping");
            log.Add($"BENCH 100000 raw reports: {watch.Elapsed.TotalMilliseconds:F2} ms (mapper only, not Wi-Fi latency)");
            bool failure = false;
            using (var window = new KvmRawMouseWindow((_, _) => { }, () => failure = true))
            { Application.DoEvents(); Check(window.Handle != 0 && Registrations().Any(d => d.Page == 1 && d.Usage == 2 && d.Target == window.Handle), "Real hidden input window registers background mouse reports"); }
            Check(!failure && !Registrations().Any(d => d.Page == 1 && d.Usage == 2), "Disposal unregisters the raw mouse sink and leaves no capture window");
            return 0;
        }
        catch (Exception ex) { log.Add(ex.ToString()); return 1; }
        finally { File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "kvm-raw-mouse-checks.txt"), log); }
    }
}
