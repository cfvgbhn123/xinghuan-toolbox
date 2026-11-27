namespace NetSentinel;

internal static class SelfTests
{
    public static int Run()
    {
        var checks = new List<string>();
        void Check(bool condition, string name) { if (!condition) throw new Exception("FAIL: " + name); checks.Add("PASS: " + name); }
        string path = Path.Combine(Path.GetTempPath(), "NetSentinel-Test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var t = new ThresholdTracker(); var now = DateTime.Now;
            Check(t.Step(200, 100, 1, 3, 60, now) == null, "one spike does not alert");
            Check(t.Step(0, 100, 1, 3, 60, now.AddSeconds(1)) == null, "spike resets on recovery");
            Check(t.Step(200, 100, 2, 3, 60, now.AddSeconds(2)) == null, "sustained duration required");
            Check(t.Step(200, 100, 1, 3, 60, now.AddSeconds(3)) == "超限", "sustained threshold emits alert");
            Check(t.Step(200, 100, 1, 3, 60, now.AddSeconds(4)) == null, "cooldown suppresses repeated alert");
            Check(t.Step(200, 100, 60, 3, 60, now.AddSeconds(63)) == "超限", "ongoing overload repeats after cooldown");
            Check(t.Step(1, 100, 1, 3, 60, now.AddSeconds(64)) == "恢复", "recovery emits one record");
            Check(t.Step(1, 100, 1, 3, 60, now.AddSeconds(65)) == null, "no duplicate recovery");
            Check(t.Step(100, 100, 3, 3, 60, now.AddSeconds(68)) == "超限", "new overload alerts after recovery");
            t.Reset(); Check(t.Step(200, 100, 1, 3, 60, now) == null, "reset clears pending overload");
            var other = new ThresholdTracker(); Check(other.Step(200, 100, 3, 3, 60, now) == "超限", "directions keep independent state");
            var store = new Storage(path); var state = new SavedState { AdapterDownload = 123, AdapterUpload = 456 };
            state.Apps["browser"] = new() { Name = "browser", Download = 999, Upload = 55 };
            Check(store.Save("totals.json", state), "atomic totals save");
            var loaded = store.Load<SavedState>("totals.json");
            Check(loaded.AdapterDownload == 123 && loaded.Apps["browser"].Download == 999, "totals and rankings survive restart");
            store.Append("alerts", new AlertRecord(now, "上传", "超限", 200, 100, "browser"));
            Check(store.ReadAlerts().Single().Culprits == "browser", "alerts survive restart");
            File.AppendAllText(Path.Combine(path, "logs", $"alerts-{now:yyyy-MM-dd}.jsonl"), "truncated{");
            Check(store.ReadAlerts().Count == 1, "partial trailing record does not lose history");
            var old = Path.Combine(path, "logs", "traffic-2000-01-01.jsonl"); File.WriteAllText(old, "{}"); File.SetLastWriteTime(old, DateTime.Now.AddDays(-40)); store.Prune(30);
            Check(!File.Exists(old) && store.ReadAlerts().Count == 1, "retention removes old logs only");
            File.WriteAllText(Path.Combine(path, "settings.json"), "broken");
            Check(store.Load<Settings>("settings.json").DownloadMiB == 10 && store.Error != null, "corrupt settings safely fall back with visible error");
            Check(Units.Bytes(1048576) == "1.00 MiB", "binary units explicit");
            Check(Units.Csv("a,\"b") == "\"a,\"\"b\"", "CSV escapes commas and quotes");
            using var collector = new TrafficCollector();
            var accounting = new SavedState();
            collector.NewProcess(int.MaxValue, "uploader.exe");
            collector.Record(int.MaxValue, 4096, true, System.Net.IPAddress.Parse("1.1.1.1"));
            collector.Record(int.MaxValue, 2048, false, System.Net.IPAddress.Parse("2001:4860:4860::8888"));
            collector.Record(int.MaxValue, 999, false, System.Net.IPAddress.Loopback);
            var sample = collector.Sample(2, accounting).Single();
            Check(sample.UpRate == 2048 && sample.DownRate == 1024, "ETW aggregation computes per-process rates for IPv4 and IPv6");
            Check(accounting.Apps["uploader.exe"].Download == 2048, "loopback traffic is excluded");
            collector.Sample(1, accounting);
            Check(accounting.Apps["uploader.exe"].Upload == 4096, "sampling does not double-count cumulative usage");
            collector.NewProcess(int.MaxValue, "new-owner.exe");
            collector.Record(int.MaxValue, 300, true, System.Net.IPAddress.Parse("1.1.1.1"));
            var reused = collector.Sample(1, accounting).Single(p => p.Name == "new-owner.exe");
            Check(reused.Up == 300 && accounting.Apps["new-owner.exe"].Upload == 300, "PID reuse does not inherit previous owner's traffic");
            Check(accounting.Apps["uploader.exe"].Upload == 4096, "previous process remains in cumulative ranking");
            using var detail = new TrafficCollector();
            var loopback = System.Net.IPAddress.Loopback;
            var internet = System.Net.IPAddress.Parse("1.1.1.1");
            detail.NewProcess(2147483646, "browser.exe");
            detail.Record(2147483646, 1000, true, loopback, loopback, 50000, 1080, "TCP");
            detail.NewProcess(2147483645, "proxy.exe");
            detail.Record(2147483645, 1000, false, loopback, loopback, 1080, 50000, "TCP");
            detail.Record(2147483645, 1200, true, internet, loopback, 51000, 443, "TCP");
            var detailState = new SavedState(); detail.Sample(1, detailState);
            var flows = detail.FlowSnapshot();
            var proxyLoop = flows.Single(f => f.Name == "proxy.exe" && f.Loopback);
            Check(TrafficCollector.FindLocalPeers(proxyLoop, flows).Single().Name == "browser.exe", "reversed TCP endpoints correlate local proxy peer");
            Check(detailState.Apps["proxy.exe"].Upload == 1200 && detailState.Apps["proxy.exe"].Download == 0 && !detailState.Apps.ContainsKey("browser.exe"), "loopback details never inflate main totals");
            Check(flows.Single(f => !f.Loopback).RemotePort == 443 && proxyLoop.Download == 1000, "flow direction and remote ports are retained separately");
            Check(!TrafficCollector.FindLocalPeers(proxyLoop with { Protocol = "UDP" }, flows).Any(), "UDP tuple reuse is not presented as process attribution");
            Check(!TrafficCollector.FindLocalPeers(proxyLoop with { LocalPort = 1081 }, flows).Any(), "different local ports do not correlate");
            Check(!TrafficCollector.FindLocalPeers(proxyLoop with { FirstSeen = DateTime.Now.AddMinutes(1), LastSeen = DateTime.Now.AddMinutes(2) }, flows).Any(), "non-overlapping tuple reuse does not correlate");
            detail.NewProcess(2147483645, "replacement.exe");
            detail.Record(2147483645, 10, true, internet, loopback, 51000, 443, "TCP");
            detail.Sample(1, detailState);
            Check(detail.FlowSnapshot().Where(f => f.Pid == 2147483645).Select(f => f.Generation).Distinct().Count() == 2, "flow details isolate reused process IDs");
            for (int port = 1; port <= 21000; port++) detail.Record(2147483645, 1, true, internet, loopback, port, 443, "TCP");
            Check(detail.FlowSnapshot().Count <= 20000 && detail.EvictedFlows > 0, "flow memory is bounded and eviction reported");
            Check(new AdapterSampler().Sample("").down == 0, "first adapter sample establishes baseline");
            if (!Program.IsAdmin) { collector.Start(); Check(!collector.Running && collector.Status.Contains("管理员"), "permission failure is explicit"); }
            Check(UploadLimiter.ToBits(128) == 1048576, "128 KB/s converts to 1048576 bits/s, not 128 kbps");
            Check(UploadLimiter.ToBits(int.MaxValue) == (ulong)int.MaxValue * 8192, "integer upload maximum does not overflow");
            bool badRate = false; try { UploadLimiter.ToBits(0); } catch (ArgumentOutOfRangeException) { badRate = true; } Check(badRate, "zero is rejected; cancel is an explicit action");
            Check(UploadLimiter.PolicyName(@"C:\Apps\Upload.exe") == UploadLimiter.PolicyName(@"c:\apps\upload.EXE"), "same executable path uses the same rule for all instances");
            Check(UploadLimiter.PolicyName(@"C:\Apps\Upload.exe") != UploadLimiter.PolicyName(@"D:\Apps\Upload.exe"), "different executable locations get separate upload rules");
            bool badPath = false; try { UploadLimiter.Normalize("*.exe"); } catch (ArgumentException) { badPath = true; } Check(badPath, "wildcards and relative paths cannot create broad policies");
            Check(UploadLimiter.PolicyName(@"C:\Apps\a'$(whoami).exe").All(c => char.IsAsciiLetterOrDigit(c) || c == '-'), "policy identifiers contain no executable command characters");
            if (Program.IsAdmin)
            {
                var qos = new UploadLimiter().Read().GetAwaiter().GetResult();
                Check(qos.All(p => p.Name.StartsWith(UploadLimiter.Prefix)), "real Windows QoS read returns only this user's owned rules; no policies changed");
            }
            else
            {
                bool denied = false; try { new UploadLimiter().Read().GetAwaiter().GetResult(); } catch (UnauthorizedAccessException e) { denied = e.Message.Contains("管理员"); }
                Check(denied, "QoS access without administrator is explicitly rejected before changing system rules");
            }
            File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "self-test-results.txt"), checks);
            return 0;
        }
        catch (Exception e) { checks.Add(e.ToString()); File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "self-test-results.txt"), checks); return 1; }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }
}
