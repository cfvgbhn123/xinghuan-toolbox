using System.Reflection;

namespace OrbitToolbox;
internal static class KeepAwakeChecks
{
    public static int Run()
    {
        var log = new List<string>();
        string folder = Path.Combine(Path.GetTempPath(), "OrbitKeepAwake-" + Guid.NewGuid().ToString("N"));
        void Check(bool valid, string message) { log.Add((valid ? "PASS " : "FAIL ") + message); if (!valid) throw new Exception(message); }
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        T Field<T>(object target, string name) => (T)target.GetType().GetField(name, flags)!.GetValue(target)!;
        try
        {
            using (var failed = new KeepAwake(_ => 0))
            {
                bool rejected = false; try { failed.SetEnabled(true); } catch (IOException) { rejected = true; }
                Check(rejected && !failed.Enabled, "Native failure leaves switch disabled");
            }
            using (var service = new KeepAwake())
            {
                service.SetEnabled(true);
                uint previous = KeepAwake.SetThreadExecutionState(KeepAwake.Required);
                Check((previous & 3) == 3, "Windows confirms display and system idle sleep requirements");
                service.SetEnabled(false);
                previous = KeepAwake.SetThreadExecutionState(KeepAwake.Continuous);
                Check(previous != 0 && (previous & 3) == 0, "Disabling clears both Windows requirements");
            }
            using (var shell = new Shell(false, true, folder))
            {
                shell.Show(); shell.Navigate("系统与网络");
                static IEnumerable<Control> All(Control root) => root.Controls.Cast<Control>().SelectMany(c => new[] { c }.Concat(All(c)));
                var tile = All(shell).OfType<ModuleTile>().First(c => c.AccessibleName == "防电脑休眠"); tile.PerformClick();
                Check(Field<string>(shell, "current") == "keep-awake" && Entry.ValidRoute("keep-awake"), "Category tile and direct route open built-in tool");
                var toggle = All(shell).OfType<CheckBox>().Single(c => c.AccessibleName == "防电脑休眠开关");
                void Click() => typeof(CheckBox).GetMethod("OnClick", flags)!.Invoke(toggle, [EventArgs.Empty]);
                Check(!toggle.Checked && !Field<KeepAwake>(shell, "keepAwake").Enabled, "New install defaults off");
                Click();
                Check(toggle.Checked && new Catalog(folder).Config.KeepAwakeEnabled, "UI enable applies and persists");
                shell.Navigate("home"); shell.Close(); Application.DoEvents();
                Check(!shell.Visible && Field<KeepAwake>(shell, "keepAwake").Enabled, "Navigating and closing to tray keep request active");
                shell.Navigate("keep-awake");
                toggle = All(shell).OfType<CheckBox>().Single();
                Check(toggle.Checked, "Returning to tool reflects active state");
                Click();
                Check(!toggle.Checked && !new Catalog(folder).Config.KeepAwakeEnabled, "UI disable releases and persists");
                Click(); shell.Exit();
                Check(!Field<KeepAwake>(shell, "keepAwake").Enabled && new Catalog(folder).Config.KeepAwakeEnabled, "Exit releases request while remembering preference");
            }
            using (var restored = new Shell(false, true, folder))
            {
                Check(Field<KeepAwake>(restored, "keepAwake").Enabled, "Saved enabled preference restores on next launch");
                restored.Navigate("keep-awake"); restored.Show(); restored.Update();
                using var image = new Bitmap(restored.Width, restored.Height);
                restored.DrawToBitmap(image, new Rectangle(Point.Empty, restored.Size));
                image.Save(Path.Combine(AppContext.BaseDirectory, "keep-awake-preview.png"));
                restored.Exit();
            }
            Check((KeepAwake.SetThreadExecutionState(KeepAwake.Continuous) & 3) == 0, "Final shutdown leaves no idle prevention request");
            return 0;
        }
        catch (Exception ex) { log.Add(ex.ToString()); return 1; }
        finally
        {
            KeepAwake.SetThreadExecutionState(KeepAwake.Continuous);
            File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "keep-awake-checks.txt"), log);
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }
}
