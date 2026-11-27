namespace OrbitToolbox;
internal static class MiioLanUiChecks
{
    public static int Run()
    {
        string folder = Path.Combine(Path.GetTempPath(), "OrbitMiioUi-" + Guid.NewGuid().ToString("N"));
        var report = new List<string>();
        try
        {
            var store = new MiioLanStore(Path.Combine(folder, "home", "miio"));
            const string fakeToken = "112233445566778899aabbccddeeff00";
            store.Save([new("127.0.0.1", "zhimi.airpurifier.m2", fakeToken)]);
            using var form = new Form { Text = "局域网接入界面检查（合成配置）", ClientSize = new(1040, 760), StartPosition = FormStartPosition.CenterScreen, Font = Ui.Font() };
            using var page = new MiioLanPage(folder) { Dock = DockStyle.Fill };
            form.Controls.Add(page); form.Show(); Application.DoEvents();
            if (page.SavedDeviceCount != 1) throw new Exception("Saved device not loaded.");
            IEnumerable<Control> All(Control parent) { foreach (Control c in parent.Controls) { yield return c; foreach (var child in All(c)) yield return child; } }
            if (All(page).Any(c => c.Text.Contains(fakeToken, StringComparison.Ordinal))) throw new Exception("Credential appeared in visible UI.");
            report.Add("PASS saved DPAPI device loads without exposing the token in UI text");
            using (var image = new Bitmap(form.Width, form.Height)) { form.DrawToBitmap(image, new(0, 0, form.Width, form.Height)); image.Save(Path.Combine(AppContext.BaseDirectory, "miio-lan-page-preview.png")); }
            form.ClientSize = new(850, 620); Application.DoEvents();
            using (var image = new Bitmap(form.Width, form.Height)) { form.DrawToBitmap(image, new(0, 0, form.Width, form.Height)); image.Save(Path.Combine(AppContext.BaseDirectory, "miio-lan-page-narrow-preview.png")); }
            report.Add("PASS captured wide and narrow configuration views using only loopback synthetic configuration");
            form.Close(); return 0;
        }
        catch (Exception ex) { report.Add("FAIL " + ex.Message); return 1; }
        finally { File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "miio-lan-ui-checks.txt"), report); try { if (Directory.Exists(folder)) Directory.Delete(folder, true); } catch { } }
    }
}
