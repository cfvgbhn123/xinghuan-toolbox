using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace OrbitToolbox;
internal static class HomeUiChecks
{
    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    public static int Run()
    {
        string folder = Path.Combine(Path.GetTempPath(), "OrbitHomeUi-" + Guid.NewGuid().ToString("N"));
        var report = new List<string>();
        void Check(bool success, string description) { if (!success) throw new Exception(description); report.Add("PASS " + description); }
        try
        {
            Directory.CreateDirectory(folder);
            new HomeConnectionStore(Path.Combine(folder, "home")).Save(new HomeConnection("http://127.0.0.1:8123", "synthetic-ui-token"));
            const string fakeToken = "0123456789abcdef0123456789abcdef";
            new MiioLanStore(Path.Combine(folder, "home", "miio")).Save([new MiioLanDevice("192.168.1.250", "zhimi.airpurifier.m2", fakeToken)]);
            new MiTvLanStore(folder).Save(new MiTvLanSettings("192.168.1.249", "客厅电视（界面检查）"));
            using var form = NewForm(new(1920, 1000));
            using var page = new HomeControlPage(folder, () => { }) { Dock = DockStyle.Fill };
            StopPolling(page); form.Controls.Add(page); form.Show(); Application.DoEvents();
            Check(Catalog.Get("home-control").Name == "家电控制台" && Catalog.Get("home-control").Category == "家居与设备", "category and module name identify the appliance console");
            Check(page.PrimaryTabs.SequenceEqual(new[] { "净化器", "空调", "客厅电视", "HA 辅助控制", "高级设置" })
                && page.SelectedPrimaryTab == "净化器", "daily tabs focus on appliances with experiments under advanced settings");
            Check(!page.BridgeRunning && page.HasSavedHaConnection, "opening console restores local HA credentials and leaves the bridge disabled");
            var purifier = Descendants(page).OfType<MiioLanPage>().Single();
            Check(purifier.SavedDeviceCount == 1 && !purifier.EditorExpanded, "saved purifier opens with device settings collapsed");
            // Inject a failed read operation without calling the LAN client; stale values must disappear.
            var metrics = (Dictionary<string, Label>)Field(purifier, "metrics")!;
            typeof(MiioLanPage).GetMethod("ShowSnapshot", Private)!.Invoke(purifier, [new PurifierStatus(true, "favorite", 12, 35, 23.5, 80, 5), "192.168.1.250"]);
            Check(metrics["空气质量（AQI）"].Text.EndsWith("\n12") && metrics["温度"].Text.EndsWith("\n23.5 °C") && !metrics["最近成功读取"].Text.EndsWith("\n—"), "successful purifier snapshot binds every metric and the renamed last-read field without an exception");
            foreach (var metric in metrics) metric.Value.Text = metric.Key + "\n99";
            var lastRead = DateTime.Now.AddMinutes(-3); SetField(purifier, "lastSuccessfulRead", lastRead);
            Pump((Task)typeof(MiioLanPage).GetMethod("Run", Private)!.Invoke(purifier, [new Func<Task>(() => Task.FromException(new MiioLanException("模拟读取失败")))])!);
            Check(metrics.Where(m => m.Key != "最近成功读取").All(m => m.Value.Text.EndsWith("\n—"))
                && metrics["最近成功读取"].Text.Contains(lastRead.ToString("HH:mm:ss")) && purifier.ConnectionText.Contains("失败"), "failed purifier read clears live metrics and keeps only the last successful read time");
            Capture(form, "home-console-wide-preview.png");
            page.SelectPreviewTab("客厅电视"); Capture(form, "home-television-preview.png");
            static HomeEntity Entity(string id, string name, string state, long features, string attrs)
            { using var json = JsonDocument.Parse(attrs); return new(id, name, state, id.Split('.')[0], features, json.RootElement.Clone()); }
            page.LoadPreview([
                Entity("climate.preview_ac", "空调（界面检查）", "cool", 393, "{\"hvac_modes\":[\"off\",\"cool\",\"heat\",\"auto\"],\"temperature\":26,\"current_temperature\":27,\"min_temp\":16,\"max_temp\":30,\"fan_modes\":[\"auto\",\"low\",\"high\"]}"),
                Entity("fan.preview_air", "净化器（界面检查）", "on", 57, "{\"percentage\":30,\"preset_modes\":[\"Auto\",\"Silent\",\"Favorite\"]}"),
                Entity("media_player.preview_tv", "客厅电视（界面检查）", "unavailable", 396, "{\"volume_level\":0.3}")
            ], new(["climate.turn_on", "climate.turn_off", "climate.set_hvac_mode", "climate.set_temperature", "climate.set_fan_mode", "fan.turn_on", "fan.turn_off", "fan.set_percentage", "fan.set_preset_mode", "media_player.turn_on", "media_player.turn_off", "media_player.volume_set", "media_player.volume_mute"]));
            page.SelectPreviewTab("HA 辅助控制"); Application.DoEvents();
            Check(page.EntityCount == 3 && Descendants(page).OfType<Button>().Any(b => b.Visible && b.Text == "重新连接"), "HA auxiliary view restores a one-click reconnect without entering the token again");
            Capture(form, "home-appliances-preview.png");
            page.SelectPreviewTab("电脑控制桥"); Check(page.SelectedPrimaryTab == "高级设置" && !page.BridgeRunning, "computer bridge is nested under advanced settings and stays off"); Capture(form, "home-pc-bridge-preview.png");
            page.SelectPreviewTab("手机接入研究"); Check(page.SelectedPrimaryTab == "高级设置", "phone experiments are outside daily device tabs"); Capture(form, "home-mijia-conditions-preview.png");
            form.ClientSize = new(850, 620); page.SelectPreviewTab("净化器"); Application.DoEvents();
            Check(Descendants(purifier).OfType<DataGridView>().Single().Height >= 65, "compact purifier view preserves device rows in a small window");
            var actionPanel = (FlowLayoutPanel)Field(purifier, "controls")!;
            Check(actionPanel.Controls.Cast<Control>().All(c => c.Right <= actionPanel.ClientSize.Width && c.Bottom <= actionPanel.ClientSize.Height), "small purifier viewport wraps every action and hint without horizontal scrolling"); Capture(form, "home-console-narrow-preview.png");
            var editorToggle = Descendants(purifier).OfType<Button>().Single(b => b.Text == "设备设置"); editorToggle.PerformClick();
            Check(purifier.EditorExpanded && purifier.AutoScroll, "device settings expand with scroll access in a small window");
            var address = (TextBox)Field(purifier, "ip")!; address.Text = "192.168.1.251";
            typeof(MiioLanPage).GetMethod("UpdateSelectedAddress", Private)!.Invoke(purifier, null);
            var changed = new MiioLanStore(Path.Combine(folder, "home", "miio")).Load();
            Check(changed.Count == 1 && changed[0].Ip == "192.168.1.251" && changed[0].Token == fakeToken, "updating the selected purifier IP preserves its key and replaces the old record");
            Capture(form, "home-device-settings-narrow-preview.png");
            page.SelectPreviewTab("HA 辅助控制"); Application.DoEvents();
            Check(Descendants(page).OfType<DataGridView>().Where(g => g.Visible).Single().Height >= 120, "small HA viewport keeps device rows and scrollable controls readable"); Capture(form, "home-appliances-narrow-preview.png");
            Check(Descendants(page).OfType<ComboBox>().Where(c => c.Visible && c.Items.Count > 0).All(c => c.SelectedIndex >= 0 && !string.IsNullOrWhiteSpace(c.Text)), "visible selectors retain populated labels and values");
            form.Hide();
            TvTargetRegression(Path.Combine(folder, "tv-regression"), Check);
            Check(!page.BridgeRunning, "layout and reconnect checks never enable the computer bridge");
            report.Add("PASS synthetic UI and fake HTTP only; no real appliance commands or real device requests.");
            form.Close(); return 0;
        }
        catch (Exception ex) { report.Add("FAIL " + ex.GetType().Name + ": " + ex.Message); return 1; }
        finally { File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "home-ui-checks.txt"), report); try { if (Directory.Exists(folder)) Directory.Delete(folder, true); } catch { } }
    }
    static void TvTargetRegression(string folder, Action<bool, string> check)
    {
        new MiTvLanStore(folder).Save(new MiTvLanSettings("192.168.1.250", "测试电视"));
        var requests = new List<Uri>(); bool failOld = false;
        using var form = NewForm(new(850, 620));
        using var page = new MiTvLanPage(folder, host => new MiTvLanClient(host, new FakeTvHandler(request =>
        {
            requests.Add(request.RequestUri!);
            if (request.RequestUri!.AbsolutePath != "/request" || request.RequestUri.Query != "?action=isalive") throw new Exception("UI checks must never send a TV key");
            return host == "192.168.1.251" || failOld ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : Info();
        }))) { Dock = DockStyle.Fill };
        StopPolling(page); form.Controls.Add(page); form.Show(); Application.DoEvents();
        ClickConnect(page); check(page.Connected && page.ActiveIp == "192.168.1.250" && page.InformationText.Contains("192.168.1.250"), "TV connection displays the verified active target IP");
        failOld = true; Descendants(page).OfType<Button>().Single(b => b.Text == "读取信息").PerformClick(); WaitIdle(page);
        check(!page.Connected && page.InformationText.Contains("上次设备信息") && page.InformationText.Contains("当前连接失败"), "failed TV read marks previous information stale and disables remote buttons");
        failOld = false; ClickConnect(page); check(page.Connected, "saved TV reconnects after a transient read failure");
        ((TextBox)Field(page, "ip")!).Text = "192.168.1.251";
        check(!page.Connected && page.ActiveIp == "" && Field(page, "client") == null && !(bool)Field(page, "pollingAuthorized")!, "editing TV IP stops the previous session immediately");
        int before = requests.Count; Pump((Task)typeof(MiTvLanPage).GetMethod("ReadAsync", Private)!.Invoke(page, null)!);
        check(requests.Count == before, "old TV is not polled after editing its address");
        ClickConnect(page);
        check(!page.Connected && page.ActiveIp == "" && Field(page, "client") == null && !(bool)Field(page, "pollingAuthorized")!, "failed new-IP reconnect cannot reactivate the old television");
        before = requests.Count; Pump((Task)typeof(MiTvLanPage).GetMethod("ReadAsync", Private)!.Invoke(page, null)!);
        var remote = (TableLayoutPanel)Field(page, "remote")!;
        check(requests.Count == before && Descendants(remote).OfType<Button>().All(b => !b.Enabled), "failed reconnect leaves all remote buttons disabled and sends no stale-target reads");
        check(requests.All(r => r.AbsolutePath == "/request"), "TV UI state regression uses only fake read requests and never sends keys");
        Capture(form, "home-tv-target-failure-preview.png"); form.Close();
        // A delayed old response must not bind a page after its address has changed.
        using var delayedForm = NewForm(new(850, 620));
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var delayed = new MiTvLanPage(Path.Combine(folder, "delayed"), host => new MiTvLanClient(host, new DelayedTvHandler(response.Task))) { Dock = DockStyle.Fill };
        StopPolling(delayed); delayedForm.Controls.Add(delayed); delayedForm.Show(); Application.DoEvents();
        ((TextBox)Field(delayed, "ip")!).Text = "192.168.1.250";
        Descendants(delayed).OfType<Button>().Single(b => b.Text == "连接并保存").PerformClick();
        ((TextBox)Field(delayed, "ip")!).Text = "192.168.1.251"; response.SetResult(Info()); WaitIdle(delayed);
        check(!delayed.Connected && delayed.ActiveIp == "" && delayed.SavedDeviceCount == 0, "late response from an old address cannot replace a newer address edit");
        delayedForm.Close();
    }
    static void ClickConnect(MiTvLanPage page) { Descendants(page).OfType<Button>().Single(b => b.Text is "重新连接" or "连接并保存").PerformClick(); WaitIdle(page); }
    static void WaitIdle(object page) { var end = DateTime.UtcNow.AddSeconds(4); while ((bool)Field(page, "busy")!) { if (DateTime.UtcNow > end) throw new Exception("UI operation timed out"); Application.DoEvents(); Thread.Sleep(5); } Application.DoEvents(); }
    static void Pump(Task task) { var end = DateTime.UtcNow.AddSeconds(4); while (!task.IsCompleted) { if (DateTime.UtcNow > end) throw new Exception("UI operation timed out"); Application.DoEvents(); Thread.Sleep(5); } task.GetAwaiter().GetResult(); Application.DoEvents(); }
    static Form NewForm(Size size) => new() { Text = "家电控制台 · 合成界面检查", ClientSize = size, StartPosition = FormStartPosition.Manual, Location = Point.Empty, MaximumSize = new(2400, 1600), BackColor = Ui.Bg, Font = Ui.Font(), Opacity = 0, ShowInTaskbar = false };
    static object? Field(object item, string name) => item.GetType().GetField(name, Private)!.GetValue(item);
    static void SetField(object item, string name, object? value) => item.GetType().GetField(name, Private)!.SetValue(item, value);
    static IEnumerable<Control> Descendants(Control root) { foreach (Control c in root.Controls) { yield return c; foreach (var child in Descendants(c)) yield return child; } }
    static void StopPolling(Control root)
    {
        foreach (var field in root.GetType().GetFields(Private)) if (field.FieldType == typeof(System.Windows.Forms.Timer) && field.GetValue(root) is System.Windows.Forms.Timer timer) timer.Stop();
        foreach (Control child in root.Controls) StopPolling(child);
    }
    static void Capture(Form form, string filename) { Application.DoEvents(); using var image = new Bitmap(form.Width, form.Height); form.DrawToBitmap(image, new(0, 0, form.Width, form.Height)); image.Save(Path.Combine(AppContext.BaseDirectory, filename)); }
    static HttpResponseMessage Info() => new(HttpStatusCode.OK) { Content = new StringContent("{\"status\":0,\"data\":{\"devicename\":\"测试电视\",\"feature\":[\"power\"]}}", Encoding.UTF8, "application/json") };
    sealed class FakeTvHandler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(reply(request)); }
    sealed class DelayedTvHandler(Task<HttpResponseMessage> response) : HttpMessageHandler { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => response.WaitAsync(ct); }
}
