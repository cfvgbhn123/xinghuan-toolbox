namespace DailyMemo;

internal static class Checks
{
    public static int Run()
    {
        var report = new List<string>(); string folder = Path.Combine(Path.GetTempPath(), "DailyMemo-Test-" + Guid.NewGuid().ToString("N"));
        void Check(bool valid, string title) { if (!valid) throw new Exception("FAIL " + title); report.Add("PASS " + title); }
        try
        {
            var now = new DateTime(2026, 11, 9, 9, 30, 0);
            var presets = MemoData.Presets(); Check(presets.Count == 13, "thirteen general example presets"); Check(presets.Count(t => !t.Timed) == 9, "nine standing tasks");
            Check(presets.Count(t => t.Timed && t.MinuteOfDay == 570) == 2 && presets.Count(t => t.Timed && t.MinuteOfDay == 600) == 2, "correct scheduled times");
            var task = presets[3]; Check(!task.Due(now.AddMinutes(-1), 15), "no early reminder"); Check(task.Due(now, 15), "remind at exact time");
            task.LastReminder = now; Check(!task.Due(now.AddMinutes(14), 15), "cooldown prevents repeat"); Check(task.Due(now.AddMinutes(15), 15), "repeat when incomplete");
            task.Complete(now, true); Check(task.Done(now) && !task.Due(now.AddHours(8), 15), "completed task never reminds again today");
            task.Complete(now, true); Check(task.CompletedDates.Count == 1, "completion idempotent");
            Check(!task.Done(now.AddDays(1)) && task.Due(now.AddDays(1), 15), "next day automatically resets and reminds");
            task.Complete(now, false); Check(!task.Done(now) && task.Due(now, 15), "undo completion restores reminder");
            task.LastReminder = now; task.SnoozedUntil = now.AddMinutes(10); Check(!task.Due(now.AddMinutes(9), 15) && task.Due(now.AddMinutes(10), 15), "ten-minute snooze overrides longer repeat interval");
            task.Enabled = false; Check(!task.Due(now.AddHours(3), 15), "paused task never reminds");
            Check(!presets[0].Due(now.AddHours(3), 15), "standing tasks have no timed popup");
            task.Enabled = true; task.Complete(now, true); var store = new MemoStore(folder); var data = store.Load(); data.Tasks = presets;
            Check(store.Save(data), "atomic save succeeds"); var restored = new MemoStore(folder).Load(); Check(restored.Tasks[3].Done(now), "completion survives restart");
            restored.Tasks.Clear(); store.Save(restored); Check(new MemoStore(folder).Load().Tasks.Count == 0, "deleting all tasks does not restore presets");
            var f = Path.Combine(folder, "memo.json"); File.WriteAllText(f, "broken{"); var recovered = new MemoStore(folder).Load(); Check(recovered.Tasks.Count == 13, "backup recovers from corrupt JSON");
            Check(Directory.GetFiles(folder, "*.corrupt-*").Length == 1, "corrupt data preserved for recovery");
            task.SnoozedUntil = now.AddHours(15); task.LastReminder = now; Check(task.Due(now.AddDays(1), 15), "yesterday snooze cannot block next day");
            var legacy = new MemoData { Initialized = true, Tasks = MemoData.Presets().Take(7).ToList() };
            legacy.Tasks[0].Complete(now, true); legacy.Tasks[0].Title = "用户自定义名称";
            legacy.UpgradePresets();
            Check(legacy.Tasks.Count == 13 && legacy.Tasks[0].Done(now) && legacy.Tasks[0].Title == "用户自定义名称", "upgrade adds tasks without losing edits or completion");
            legacy.UpgradePresets(); Check(legacy.Tasks.Count == 13, "repeat upgrade never duplicates tasks");
            legacy.Tasks.RemoveAt(12); legacy.UpgradePresets(); Check(legacy.Tasks.Count == 12, "deleted new preset stays deleted");
            var alreadyAdded = new MemoData { Initialized = true, Tasks = MemoData.ExtraPresets() }; alreadyAdded.UpgradePresets();
            Check(alreadyAdded.Tasks.Count == 6, "manual matching tasks do not duplicate");
            var revisionOne = new MemoData { Initialized = true, PresetRevision = 1, Tasks = [] }; revisionOne.UpgradePresets();
            Check(revisionOne.Tasks.Count == 3 && revisionOne.Tasks[0].Title == MemoData.ExtraPresets()[3].Title, "revision-one upgrade adds new tasks without restoring deleted older presets");
            var revisionTwo = new MemoData { Initialized = true, PresetRevision = 2, Tasks = [] }; revisionTwo.UpgradePresets();
            Check(revisionTwo.Tasks.Count == 2 && revisionTwo.Tasks.Select(t => t.Title).SequenceEqual(MemoData.ExtraPresets().Skip(4).Select(t => t.Title)), "revision-two upgrade adds only the latest general examples");
            File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "checks.txt"), report); return 0;
        }
        catch (Exception e) { report.Add(e.ToString()); File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "checks.txt"), report); return 1; }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }
}
