using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Security.Cryptography;
using System.Reflection;
using System.Runtime.InteropServices;

namespace OrbitToolbox;

internal static class PhotoChecks
{
    static readonly List<string> report = [];
    static int assertions, failures;
    public static int Run()
    {
        report.Clear(); assertions = failures = 0;
        string root = Path.Combine(Path.GetTempPath(), "OrbitPhotoCheck-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        Form? activeForm = null; PhotoPage? activePage = null;
        ThreadExceptionEventHandler threadError = (_, e) =>
        {
            failures++; report.Add("FAIL UI thread exception: " + e.Exception);
            if (activePage != null) report.Add("FAIL UI state: " + UiState(activePage));
            if (activeForm != null && !activeForm.IsDisposed) { try { Capture(activeForm, "photo-failed.png"); } catch (Exception ex) { report.Add("Failed screenshot: " + ex.Message); } activeForm.Close(); }
        };
        Application.ThreadException += threadError;
        try
        {
            string gallery = Path.Combine(root, "gallery"), bulk = Path.Combine(root, "bulk"); Directory.CreateDirectory(gallery); Directory.CreateDirectory(bulk);
            string sample = Path.Combine(gallery, "01-landscape.png"), portrait = Path.Combine(gallery, "02-portrait.png"), corrupt = Path.Combine(gallery, "broken.png");
            MakePicture(sample, 960, 640, 0); MakePicture(portrait, 420, 700, 1);
            for (int i = 3; i <= 14; i++) MakePicture(Path.Combine(gallery, $"{i:00}-sample.png"), 320 + i * 5, 220 + i * 4, i);
            File.WriteAllText(corrupt, "This fixture is intentionally not an image.");
            string tiny = Path.Combine(root, "tiny.png"); MakePicture(tiny, 16, 12, 2);
            for (int i = 0; i < 2001; i++) File.Copy(tiny, Path.Combine(bulk, $"image-{i:0000}.png"));
            Case("Image decoding, EXIF and file handles", () => Imaging(root, sample));
            Case("Native Windows codec and optional WebP", () => WindowsCodec(root, sample));
            Case("GIF frames, delays and loop handling", () => Animation(root));
            Case("Safe copy, move, rename and rollback", () => FileOperations(root));
            Case("Persistent ratings and preferences", () => Library(root, sample, portrait));
            Case("Canvas and image edits", () => CanvasAndEditor(sample));
            Case("Batch export format, sizing and source safety", () => BatchExport(root, sample));
            Case("Natural file order", () => Assert(PhotoNaturalComparer.Instance.Compare("image2.png", "image10.png") < 0, "Natural name order"));
            using var form = new Form { Text = "星环看图 · 合成图片验证", ClientSize = new(1220, 760), StartPosition = FormStartPosition.CenterScreen, AutoScaleMode = AutoScaleMode.None };
            using var page = new PhotoPage(Path.Combine(root, "ui-state")); page.OpenImage(sample); form.Controls.Add(page);
            activeForm = form; activePage = page;
            using var watchdog = new System.Windows.Forms.Timer { Interval = 90000 };
            watchdog.Tick += (_, _) => { watchdog.Stop(); failures++; report.Add("FAIL UI watchdog: exceeded 90 seconds. " + UiState(page)); form.Close(); };
            form.Shown += async (_, _) =>
            {
                watchdog.Start();
                try
                {
                    await WaitUntil(() => Same(page.CurrentPath, sample) && !page.IsImageLoading && page.PreviewCanvas.CurrentImage != null, "initial preview");
                    Assert(page.VisibleImageCount == 15, "All supported files listed"); Assert(page.PreviewCanvas.ImageSize == new Size(960, 640), "Preview dimensions");
                    Assert(page.SelectedPaths().Length == 1 && Same(page.SelectedPaths()[0], sample), "External open selects requested file");
                    using (var unlocked = new FileStream(sample, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) Assert(unlocked.Length > 0, "Preview releases file");
                    page.OpenImage(corrupt); await WaitUntil(() => Same(page.CurrentPath, corrupt) && !page.IsImageLoading, "corrupt preview");
                    Assert(page.PreviewCanvas.CurrentImage == null, "Corrupt image clears stale preview");
                    page.OpenImage(portrait); page.OpenImage(sample); page.OpenImage(portrait);
                    await WaitUntil(() => Same(page.CurrentPath, portrait) && !page.IsImageLoading && page.PreviewCanvas.CurrentImage != null, "rapid selection");
                    Assert(page.PreviewCanvas.ImageSize == new Size(420, 700), "Last selection wins asynchronous race");
                    await page.OpenFolderAsync(bulk, true, Path.Combine(bulk, "image-2000.png"));
                    await WaitUntil(() => page.VisibleImageCount == 2001 && Same(page.CurrentPath, Path.Combine(bulk, "image-2000.png")) && !page.IsImageLoading, "large folder");
                    Assert(page.VisibleImageCount == 2001 && page.PreviewCanvas.ImageSize == new Size(16, 12), "Image beyond former 2000 limit is viewable");
                    page.OpenImage(sample); await WaitUntil(() => Same(page.CurrentPath, sample) && !page.IsImageLoading && page.PreviewCanvas.CurrentImage != null, "return to gallery");
                    await SelectionAndEditProtection(form, page, sample, portrait);
                    await WaitUntil(() => Descendants(page).OfType<ListView>().Any(v => v.Visible && v.Items.Cast<ListViewItem>().Any(i => i.ImageIndex > 0)), "visible thumbnails");
                    Capture(form, "photo-preview.png"); form.ClientSize = new(900, 640); form.PerformLayout(); page.PerformLayout(); await NextUiTick();
                    Assert(page.PreviewCanvas.Width > 150 && page.PreviewCanvas.Height > 100, "900px layout preserves usable preview"); Capture(form, "photo-preview-900.png");
                    form.ClientSize = new(1220, 760);
                    CaptureEditor(form, page.PreviewCanvas.CurrentImage!, "photo-edit-resize.png", PhotoEditor.Resize);
                    CaptureEditor(form, page.PreviewCanvas.CurrentImage!, "photo-edit-adjust.png", PhotoEditor.Adjust);
                    CaptureEditor(form, page.PreviewCanvas.CurrentImage!, "photo-edit-crop.png", PhotoEditor.Crop);
                    CaptureCompare(form, [sample, portrait]);
                    CaptureBatchExport(form, [sample, portrait]);
                    CaptureFullScreen(form, page);
                    await AnimationUi(root, page);
                    report.Add("PASS UI: selection/filter/edit protection, corrupt recovery, 2001 images, unlocked files, two layouts, three editors, full-screen slideshow and GIF playback.");
                }
                catch (Exception ex) { failures++; report.Add("FAIL UI state: " + UiState(page)); report.Add("FAIL UI: " + ex); Capture(form, "photo-failed.png"); }
                finally { watchdog.Stop(); form.Close(); }
            };
            Application.Run(form);
        }
        catch (Exception ex) { failures++; report.Add("FAIL fixture/setup: " + ex); }
        finally
        {
            Application.ThreadException -= threadError;
            // This unique folder contains only the current invocation's generated fixtures.
            try { Directory.Delete(root, true); } catch (IOException ex) { report.Add("Fixture cleanup: " + ex.Message); } catch (UnauthorizedAccessException ex) { report.Add("Fixture cleanup: " + ex.Message); }
            report.Add($"Assertions: {assertions}; failed groups: {failures}"); File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "photo-checks.txt"), report);
        }
        return failures == 0 ? 0 : 1;
    }
    static void Imaging(string root, string sample)
    {
        byte[] original = SHA256.HashData(File.ReadAllBytes(sample));
        using (var decoded = PhotoImaging.Load(sample)) { Assert(decoded.Size == new Size(960, 640), "PNG dimensions"); using var unlocked = new FileStream(sample, FileMode.Open, FileAccess.ReadWrite, FileShare.None); Assert(unlocked.Length > 0, "Decode releases file"); }
        using (var thumb = PhotoImaging.Thumbnail(sample, new Size(144, 108))) Assert(thumb.Size == new Size(144, 108), "Thumbnail dimensions");
        Assert(PhotoImaging.ReadMetadata(sample).Format == "PNG", "PNG metadata");
        string rotated = Path.Combine(root, "orientation-6.jpg");
        using (var bitmap = new Bitmap(40, 20)) using (var g = Graphics.FromImage(bitmap)) using (var stream = new MemoryStream())
        {
            g.Clear(Color.Red); g.FillRectangle(Brushes.Blue, 20, 0, 20, 20); bitmap.Save(stream, ImageFormat.Jpeg); byte[] jpeg = stream.ToArray();
            byte[] app1 = [255, 225, 0, 34, 69, 120, 105, 102, 0, 0, 73, 73, 42, 0, 8, 0, 0, 0, 1, 0, 18, 1, 3, 0, 1, 0, 0, 0, 6, 0, 0, 0, 0, 0, 0, 0];
            using var output = File.Create(rotated); output.Write(jpeg, 0, 2); output.Write(app1); output.Write(jpeg, 2, jpeg.Length - 2);
        }
        using (var image = PhotoImaging.Load(rotated)) { Assert(image.Size == new Size(20, 40), "EXIF orientation dimensions"); Assert(image.GetPixel(10, 5).R > 200 && image.GetPixel(10, 35).B > 200, "EXIF orientation pixels"); }
        var metadata = PhotoImaging.ReadMetadata(rotated); Assert(metadata.Width == 20 && metadata.Height == 40, "Oriented metadata dimensions");
        Assert(SHA256.HashData(File.ReadAllBytes(sample)).SequenceEqual(original), "Original bytes preserved");
        Throws<ArgumentOutOfRangeException>(() => PhotoImaging.Load(sample, 5).Dispose(), "Invalid frame rejected");
        Throws<ArgumentOutOfRangeException>(() => PhotoImaging.Thumbnail(sample, Size.Empty).Dispose(), "Invalid thumbnail size rejected");
    }
    static void WindowsCodec(string root, string sample)
    {
        using (var native = PhotoWindowsCodec.Load(sample)) using (var regular = PhotoImaging.Load(sample))
        {
            Assert(native.Size == regular.Size, "WIC PNG dimensions"); Assert(ColorDistance(native.GetPixel(100, 100), regular.GetPixel(100, 100)) < 4, "WIC PNG colors");
            using var unlocked = new FileStream(sample, FileMode.Open, FileAccess.ReadWrite, FileShare.None); Assert(unlocked.Length > 0, "WIC releases original file");
        }
        using (var thumb = PhotoWindowsCodec.Load(sample, 0, new Size(80, 60))) Assert(thumb.Size == new Size(80, 60), "WIC thumbnail dimensions");
        Assert(PhotoWindowsCodec.ReadMetadata(sample).Width == 960, "WIC PNG metadata");
        string webp = Path.Combine(root, "optional-codec.webp"); File.WriteAllBytes(webp, Convert.FromBase64String("UklGRh4AAABXRUJQVlA4TBEAAAAvCcABEAdQ0PKUu4CBiOh/AAA="));
        try { using var image = PhotoImaging.Load(webp); Assert(image.Size == new Size(10, 8), "Real lossless WebP decoded"); Assert(Math.Abs(image.GetPixel(2, 2).A - 128) <= 1, "WebP alpha preserved"); report.Add("WebP: Windows codec available."); }
        catch (IOException ex)
        {
            Assert(ex.Message.Contains("WebP", StringComparison.OrdinalIgnoreCase) && (ex.Message.Contains("解码器") || ex.Message.Contains("无法解码") || ex.Message.Contains("解码组件")), "Optional codec identifies image format and decode failure");
            Assert(ex.Message.Contains("扩展") || ex.Message.Contains("编码") || ex.Message.Contains("损坏") || ex.Message.Contains("初始化"), "Optional codec explains cause or recovery"); report.Add("WebP: " + ex.Message);
        }
    }
    static void FileOperations(string root)
    {
        string folder = Path.Combine(root, "file-actions"), output = Path.Combine(folder, "output"); Directory.CreateDirectory(output);
        string a = Path.Combine(folder, "a.png"), b = Path.Combine(folder, "b.png"), occupied = Path.Combine(folder, "occupied.png"); File.WriteAllText(a, "A"); File.WriteAllText(b, "B"); File.WriteAllText(occupied, "O");
        var collision = PhotoFileActions.Rename([(a, occupied), (b, Path.Combine(folder, "next.png"))]);
        Assert(!collision.Success && collision.Completed.Count == 0 && File.ReadAllText(a) == "A" && File.ReadAllText(occupied) == "O" && File.Exists(b), "Rename conflict leaves plan untouched");
        var swap = PhotoFileActions.Rename([(a, b), (b, a)]); Assert(swap.Success && swap.Completed.Count == 2 && File.ReadAllText(a) == "B" && File.ReadAllText(b) == "A", "Cyclic rename preserves files");
        string renamed = Path.Combine(folder, "a-new.png");
        using (var locked = new FileStream(b, FileMode.Open, FileAccess.Read, FileShare.None)) { var rollback = PhotoFileActions.Rename([(a, renamed), (b, Path.Combine(folder, "b-new.png"))]); Assert(!rollback.Success && rollback.Completed.Count == 0 && File.Exists(a) && !File.Exists(renamed), "Mid-plan failure rolls back staged file"); }
        Assert(!Directory.EnumerateFiles(folder, ".orbit-rename-*.tmp").Any(), "Rollback leaves no staged files");
        string target = Path.Combine(output, "a.png"); File.WriteAllText(target, "KEEP"); var conflict = PhotoFileActions.Transfer([a], output, false);
        Assert(!conflict.Success && File.ReadAllText(target) == "KEEP" && File.ReadAllText(a) == "B", "Copy never overwrites");
        var copy = PhotoFileActions.Transfer([b], output, false); Assert(copy.Success && File.Exists(b) && File.ReadAllText(Path.Combine(output, "b.png")) == "A", "Copy preserves source");
        var move = PhotoFileActions.Transfer([occupied], output, true); Assert(move.Success && !File.Exists(occupied) && File.ReadAllText(Path.Combine(output, "occupied.png")) == "O", "Move destination reported");
        Throws<ArgumentException>(() => PhotoFileActions.ValidateFileName("CON.png"), "Reserved filename rejected"); Throws<ArgumentException>(() => PhotoFileActions.ValidateFileName("bad."), "Trailing period rejected");
        Assert(PhotoFileActions.BuildRenamePlan([a, b], "photo-", 9)[1].Destination.EndsWith("photo-010.png"), "Batch numbering retains extension");
    }
    static void Animation(string root)
    {
        string path = Path.Combine(root, "animation.gif"); MakeAnimation(path, 3);
        var animation = new PhotoAnimation(path);
        Assert(animation.FrameCount == 2 && animation.Width == 2 && animation.Height == 1, "Animated GIF dimensions and frame count");
        Assert(animation.DelayMs(0) == 100 && animation.DelayMs(1) == 250, "GIF frame-specific timing");
        Assert(animation.HasLoopExtension && animation.LoopCount == 3 && animation.TotalLoops == 4, "GIF finite repeat count");
        using var red = animation.ReadFrame(0); using var blue = animation.ReadFrame(1); using var redAgain = animation.ReadFrame(0);
        Assert(red.GetPixel(0, 0).R > 240 && blue.GetPixel(0, 0).B > 240 && redAgain.GetPixel(0, 0).R > 240, "GIF forward/backward frame pixels");
        Throws<ArgumentOutOfRangeException>(() => animation.ReadFrame(2).Dispose(), "GIF invalid frame rejected"); animation.Dispose();
        Assert(blue.GetPixel(0, 0).B > 240, "GIF frame survives decoder disposal");
        Throws<ObjectDisposedException>(() => animation.ReadFrame(0).Dispose(), "Disposed GIF decoder rejected");
        MakeAnimation(path, null); using var once = new PhotoAnimation(path); Assert(!once.HasLoopExtension && once.TotalLoops == 1, "GIF without loop extension plays once");
    }
    static void MakeAnimation(string path, ushort? repeats)
    {
        byte[] header = [71, 73, 70, 56, 57, 97, 2, 0, 1, 0, 128, 0, 0, 255, 0, 0, 0, 0, 255];
        byte[] loop = repeats.HasValue ? [33, 255, 11, 78, 69, 84, 83, 67, 65, 80, 69, 50, 46, 48, 3, 1, (byte)(repeats.Value & 255), (byte)(repeats.Value >> 8), 0] : [];
        byte[] frames = [33, 249, 4, 0, 10, 0, 0, 0, 44, 0, 0, 0, 0, 2, 0, 1, 0, 0, 2, 2, 4, 10, 0, 33, 249, 4, 0, 25, 0, 0, 0, 44, 0, 0, 0, 0, 2, 0, 1, 0, 0, 2, 2, 76, 10, 0, 59];
        File.WriteAllBytes(path, [.. header, .. loop, .. frames]);
    }
    static async Task SelectionAndEditProtection(Form form, PhotoPage page, string sample, string portrait)
    {
        Command(page, "评分 / 标记", "★★★★").PerformClick(); Command(page, "评分 / 标记", "标记 / 取消标记").PerformClick();
        var rating = Field<ToolStripComboBox>(page, "ratingFilter"); rating.SelectedIndex = 4;
        await NextUiTick(); Assert(page.VisibleImageCount == 1 && Same(page.CurrentPath, sample), "Rating filter retains selected preview");
        Field<ToolStripButton>(page, "tagFilterButton").PerformClick(); Assert(page.VisibleImageCount == 1, "Tag filter includes marked image");
        Command(page, "清除筛选").PerformClick(); await NextUiTick(); Assert(page.VisibleImageCount == 15 && Same(page.CurrentPath, sample), "Clear filters restores gallery and selection");
        var gallery = Field<ListView>(page, "gallery"); gallery.Items.Cast<ListViewItem>().Single(i => Same((string)i.Tag!, portrait)).Selected = true;
        Field<ToolStripComboBox>(page, "sort").SelectedIndex = 3;
        Assert(page.SelectedPaths().Length == 2 && page.SelectedPaths().Contains(sample, StringComparer.OrdinalIgnoreCase) && page.SelectedPaths().Contains(portrait, StringComparer.OrdinalIgnoreCase), "Sort preserves multiple selected files");
        page.OpenImage(sample); await WaitUntil(() => Same(page.CurrentPath, sample) && !page.IsImageLoading && page.PreviewCanvas.CurrentImage != null, "selection reset after sort");
        page.PreviewCanvas.Rotate(90); Size edited = page.PreviewCanvas.ImageSize;
        CancelDiscardDialog(form, () => rating.SelectedIndex = 5);
        Assert(Same(page.CurrentPath, sample) && page.SelectedPaths().Length == 1 && Same(page.SelectedPaths()[0], sample) && page.PreviewCanvas.IsModified && page.PreviewCanvas.ImageSize == edited, "Cancel filter change preserves selected file and unsaved edit");
        Assert(rating.SelectedIndex == 0 && page.VisibleImageCount == 15, "Cancel filter change restores filter selector and gallery");
        page.PreviewCanvas.Undo(); Command(page, "清除筛选").PerformClick(); Field<ToolStripComboBox>(page, "sort").SelectedIndex = 0;
        await NextUiTick(); Assert(page.VisibleImageCount == 15 && !page.PreviewCanvas.IsModified, "Undo and filter reset restore gallery");
    }
    static async Task AnimationUi(string root, PhotoPage page)
    {
        string folder = Path.Combine(root, "gif-ui"); Directory.CreateDirectory(folder); string path = Path.Combine(folder, "motion.gif"); MakeAnimation(path, 0);
        page.OpenImage(path); await WaitUntil(() => Same(page.CurrentPath, path) && !page.IsImageLoading && page.PreviewCanvas.CurrentImage != null, "GIF UI load");
        var playback = Field<ToolStripButton>(page, "animationButton"); Assert(playback.Visible && playback.Text == "GIF 暂停", "GIF opens playing with pause control");
        page.PreviewCanvas.Actual(); page.PreviewCanvas.ZoomIn(); float zoom = page.PreviewCanvas.ZoomPercent; int color = ((Bitmap)page.PreviewCanvas.CurrentImage!).GetPixel(0, 0).ToArgb();
        await WaitUntil(() => page.PreviewCanvas.CurrentImage is Bitmap image && image.GetPixel(0, 0).ToArgb() != color, "GIF UI advances", 4000);
        Assert(Math.Abs(page.PreviewCanvas.ZoomPercent - zoom) < .01f && !page.PreviewCanvas.CanUndo && !page.PreviewCanvas.IsModified, "GIF playback retains zoom and creates no edits");
        playback.PerformClick(); int pausedColor = ((Bitmap)page.PreviewCanvas.CurrentImage!).GetPixel(0, 0).ToArgb(); await Task.Delay(500);
        Assert(playback.Text == "GIF 播放" && ((Bitmap)page.PreviewCanvas.CurrentImage!).GetPixel(0, 0).ToArgb() == pausedColor, "GIF pause holds current frame");
        playback.PerformClick(); await WaitUntil(() => page.PreviewCanvas.CurrentImage is Bitmap image && image.GetPixel(0, 0).ToArgb() != pausedColor, "GIF UI resumes", 4000);
        Assert(Math.Abs(page.PreviewCanvas.ZoomPercent - zoom) < .01f, "GIF resume retains zoom"); playback.PerformClick();
    }
    static void CaptureFullScreen(Form owner, PhotoPage page)
    {
        using var timer = new System.Windows.Forms.Timer { Interval = 60 }; Exception? error = null; long started = Environment.TickCount64; bool playing = false, captured = false; string? initial = page.CurrentPath;
        timer.Tick += (_, _) =>
        {
            var dialog = Application.OpenForms.Cast<Form>().LastOrDefault(f => f != owner); if (dialog == null) return;
            try
            {
                var full = Descendants(dialog).OfType<PhotoCanvas>().Single();
                if (!playing) { Assert(full.CurrentImage != null && full.ImageSize == page.PreviewCanvas.ImageSize, "Full-screen opens current image"); Field<System.Windows.Forms.Timer>(page, "slide").Interval = 180; Command(dialog, "播放 / 暂停").PerformClick(); playing = true; return; }
                if (Same(initial, page.CurrentPath) || page.IsImageLoading || full.CurrentImage == null || full.ImageSize != page.PreviewCanvas.ImageSize) { if (Environment.TickCount64 - started > 12000) throw new TimeoutException("Full-screen slideshow did not change and synchronize image."); return; }
                Assert(Descendants(dialog).OfType<Label>().Any(l => l.Text.Contains(Path.GetFileName(page.CurrentPath)!)), "Full-screen caption follows slideshow selection");
                Command(dialog, "播放 / 暂停").PerformClick(); Capture(dialog, "photo-fullscreen.png"); captured = true; timer.Stop(); dialog.Close();
            }
            catch (Exception ex) { error = ex; timer.Stop(); dialog.Close(); }
        };
        timer.Start(); Command(page, "全屏").PerformClick(); timer.Stop(); if (error != null) throw error; Assert(captured, "Full-screen slideshow screenshot saved");
    }
    static ToolStripItem Command(Control root, params string[] path)
    {
        IEnumerable<ToolStripItem> items = Descendants(root).OfType<ToolStrip>().SelectMany(s => s.Items.Cast<ToolStripItem>()); ToolStripItem? item = null;
        foreach (string name in path) { item = items.Single(i => i.Text == name); items = item is ToolStripDropDownItem dropdown ? dropdown.DropDownItems.Cast<ToolStripItem>() : []; }
        return item ?? throw new InvalidOperationException("Empty command path.");
    }
    static void CancelDiscardDialog(Form owner, Action trigger)
    {
        bool cancelled = false; using var timer = new System.Windows.Forms.Timer { Interval = 60 };
        timer.Tick += (_, _) => { IntPtr dialog = FindWindow("#32770", "保留图片编辑"); if (dialog == IntPtr.Zero || GetWindow(dialog, 4) != owner.Handle) return; IntPtr cancel = GetDlgItem(dialog, 2); if (cancel == IntPtr.Zero) return; cancelled = true; timer.Stop(); SendMessage(cancel, 0x00F5, IntPtr.Zero, IntPtr.Zero); };
        timer.Start(); trigger(); timer.Stop(); Assert(cancelled, "Filter excluding edited image asks before discarding");
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string className, string windowName);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] static extern IntPtr GetDlgItem(IntPtr dialog, int id);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    static void Library(string root, string sample, string portrait)
    {
        string data = Path.Combine(root, "library-state"); var library = new PhotoLibrary(data) { LastFolder = Path.GetDirectoryName(sample)!, ThumbnailSize = 192, SortIndex = 2, SortDescending = true };
        library.FavoriteFolders.Add(Path.GetDirectoryName(sample)!); library.SetRating([sample], 4); library.SetTagged([sample], true); library.Save();
        var reload = new PhotoLibrary(data); Assert(reload.GetRating(sample) == 4 && reload.IsTagged(sample), "Rating and tag persist"); Assert(reload.ThumbnailSize == 192 && reload.SortIndex == 2 && reload.SortDescending && reload.FavoriteFolders.Count == 1, "Preferences persist");
        reload.RenameMetadata(sample, portrait); Assert(reload.GetRating(sample) == 0 && reload.GetRating(portrait) == 4 && reload.IsTagged(portrait), "Rename preserves rating");
        reload.Save(); File.WriteAllText(Path.Combine(data, "photo-library.json"), "broken json"); Assert(new PhotoLibrary(data).GetRating(portrait) == 4, "Backup recovers corrupt configuration");
        reload.SetRating([sample], 2); reload.RenameMetadata([(sample, portrait), (portrait, sample)]);
        Assert(reload.GetRating(sample) == 4 && reload.IsTagged(sample) && reload.GetRating(portrait) == 2 && !reload.IsTagged(portrait), "Cyclic metadata rename preserves each photo's marks");
        Assert(new PhotoLibrary(data).GetRating(sample) == 4, "Cyclic metadata rename persists");
        string failingData = Path.Combine(root, "failed-save-state"), savedData = failingData + "-saved";
        var failing = new PhotoLibrary(failingData); failing.SetRating([sample], 4); failing.SetTagged([sample], true); failing.SetRating([portrait], 2);
        Directory.Move(failingData, savedData); File.WriteAllText(failingData, "Generated fixture blocks the save directory.");
        try
        {
            Throws<IOException>(() => failing.SetRating([sample, portrait], 0), "Unwritable rating save reports failure");
            Assert(failing.GetRating(sample) == 4 && failing.IsTagged(sample) && failing.GetRating(portrait) == 2, "Failed rating save restores every in-memory mark");
            Throws<IOException>(() => failing.SetTagged([sample, portrait], false), "Unwritable tag save reports failure");
            Assert(failing.IsTagged(sample) && !failing.IsTagged(portrait), "Failed tag save restores in-memory marks");
            Throws<IOException>(() => failing.RenameMetadata(sample, portrait), "Metadata move reports persistence failure");
            Assert(failing.GetRating(sample) == 0 && failing.GetRating(portrait) == 4 && failing.IsTagged(portrait), "Completed file move retains destination metadata in memory after save failure");
        }
        finally { File.Delete(failingData); Directory.Move(savedData, failingData); }
    }
    static void CanvasAndEditor(string sample)
    {
        byte[] original = SHA256.HashData(File.ReadAllBytes(sample)); using var canvas = new PhotoCanvas { Size = new(400, 300) }; canvas.SetImage(PhotoImaging.Load(sample));
        Assert(!canvas.IsModified && !canvas.CanUndo, "Loaded image clean"); canvas.Rotate(90); Assert(canvas.ImageSize == new Size(640, 960) && canvas.CanUndo && canvas.IsModified, "Rotation undoable");
        canvas.Undo(); Assert(canvas.ImageSize == new Size(960, 640) && !canvas.IsModified, "Undo restores original"); canvas.Flip(true); canvas.Reset(); Assert(!canvas.IsModified && !canvas.CanUndo, "Reset original");
        canvas.Actual(); Assert(Math.Abs(canvas.ZoomPercent - 100) < .01f, "Actual zoom"); canvas.ZoomIn(); Assert(canvas.ZoomPercent > 100, "Zoom in"); canvas.Fit(); Assert(canvas.ImageBounds.Width <= canvas.Width && canvas.ImageBounds.Height <= canvas.Height, "Fit within bounds");
        canvas.Actual(); canvas.ZoomIn(); float zoom = canvas.ZoomPercent; var bounds = canvas.ImageBounds; canvas.SetFrame(PhotoImaging.Load(sample)); Assert(Math.Abs(canvas.ZoomPercent - zoom) < .01 && canvas.ImageBounds == bounds && !canvas.CanUndo && !canvas.IsModified, "Animation frame preserves zoom and viewport without edits");
        using (var resized = PhotoEditor.ResizeBitmap(canvas.CurrentImage!, 120, 80)) Assert(resized.Size == new Size(120, 80), "Resize dimensions");
        using var colors = new Bitmap(8, 8, PixelFormat.Format32bppArgb); using (var g = Graphics.FromImage(colors)) { g.CompositingMode = CompositingMode.SourceCopy; g.Clear(Color.FromArgb(128, 70, 160, 230)); }
        using (var identity = PhotoEditor.AdjustBitmap(colors, 0, 0, 0)) Assert(ColorDistance(identity.GetPixel(4, 4), colors.GetPixel(4, 4)) <= 3, "Identity color and alpha");
        using (var gray = PhotoEditor.AdjustBitmap(colors, 0, 0, -100)) { var c = gray.GetPixel(4, 4); Assert(Math.Abs(c.R - c.G) <= 1 && Math.Abs(c.G - c.B) <= 1 && Math.Abs(c.A - 128) <= 1, "Grayscale keeps alpha"); }
        Assert(SHA256.HashData(File.ReadAllBytes(sample)).SequenceEqual(original), "Edits preserve source bytes");
    }
    static void BatchExport(string root, string sample)
    {
        byte[] original = SHA256.HashData(File.ReadAllBytes(sample)); string output = Path.Combine(root, "batch-export");
        string target = Path.Combine(output, "photo.png"); Directory.CreateDirectory(output); File.WriteAllText(target, "Existing output must survive.");
        string resized = PhotoBatchExport.ExportOne(sample, target, 200, 100);
        Assert(File.ReadAllText(target) == "Existing output must survive." && !Same(resized, target) && File.Exists(resized), "Batch export preserves occupied target and reports unique output");
        Assert(File.ReadAllBytes(resized).Take(8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }), "Batch PNG output has actual PNG signature");
        using (var image = PhotoImaging.Load(resized)) Assert(image.Size == new Size(150, 100), "Batch maximum bounds preserve aspect ratio");
        string retained = PhotoBatchExport.ExportOne(sample, Path.Combine(output, "retained.png"), 2000, 2000);
        using (var image = PhotoImaging.Load(retained)) Assert(image.Size == new Size(960, 640), "Batch export does not upscale small image");
        string transparent = Path.Combine(root, "transparent.png");
        using (var bitmap = new Bitmap(8, 8, PixelFormat.Format32bppArgb)) { using var graphics = Graphics.FromImage(bitmap); graphics.CompositingMode = CompositingMode.SourceCopy; graphics.Clear(Color.Transparent); bitmap.Save(transparent, ImageFormat.Png); }
        byte[] transparentOriginal = SHA256.HashData(File.ReadAllBytes(transparent)); string jpeg = PhotoBatchExport.ExportOne(transparent, Path.Combine(output, "white.jpg"));
        Assert(File.ReadAllBytes(jpeg).Take(3).SequenceEqual(new byte[] { 255, 216, 255 }), "Batch JPEG output has actual JPEG signature");
        using (var image = PhotoImaging.Load(jpeg)) { Color pixel = image.GetPixel(4, 4); Assert(image.Size == new Size(8, 8) && pixel.R > 250 && pixel.G > 250 && pixel.B > 250, "Batch JPEG composites transparent pixels onto white"); }
        Assert(SHA256.HashData(File.ReadAllBytes(sample)).SequenceEqual(original) && SHA256.HashData(File.ReadAllBytes(transparent)).SequenceEqual(transparentOriginal), "Batch export preserves every source byte");
        Assert(!Directory.EnumerateFiles(output, ".orbit-export-*.tmp").Any(), "Batch export leaves no temporary output");
    }
    static void CaptureBatchExport(Form owner, string[] paths)
    {
        using var timer = new System.Windows.Forms.Timer { Interval = 120 }; Exception? error = null; bool captured = false;
        timer.Tick += (_, _) =>
        {
            var dialog = Application.OpenForms.Cast<Form>().LastOrDefault(f => f != owner); if (dialog == null) return; timer.Stop();
            try { Assert(Descendants(dialog).OfType<Label>().Any(l => l.Text.Contains("2 张图片")), "Batch dialog identifies selected image count"); Capture(dialog, "photo-batch-export.png"); captured = true; Descendants(dialog).OfType<Button>().Single(b => b.Text == "关闭").PerformClick(); }
            catch (Exception ex) { error = ex; dialog.Close(); }
        };
        timer.Start(); PhotoBatchExport.Show(owner, paths); timer.Stop(); if (error != null) throw error; Assert(captured, "Batch dialog renders and closes before export");
    }
    static void CaptureEditor(Form owner, Image source, string file, Func<IWin32Window, Image, Bitmap?> show)
    {
        using var timer = new System.Windows.Forms.Timer { Interval = 150 }; Exception? error = null;
        timer.Tick += (_, _) => { var dialog = Application.OpenForms.Cast<Form>().LastOrDefault(f => f != owner); if (dialog == null) return; timer.Stop(); try { Capture(dialog, file); } catch (Exception ex) { error = ex; } finally { dialog.DialogResult = DialogResult.Cancel; dialog.Close(); } };
        timer.Start(); using var result = show(owner, source); timer.Stop(); if (error != null) throw error;
        Assert(result == null && File.Exists(Path.Combine(AppContext.BaseDirectory, file)), "Editor renders and cancel preserves source: " + file);
    }
    static void CaptureCompare(Form owner, string[] paths)
    {
        using var timer = new System.Windows.Forms.Timer { Interval = 80 }; Exception? error = null; long started = Environment.TickCount64; bool captured = false;
        timer.Tick += (_, _) =>
        {
            var dialog = Application.OpenForms.Cast<Form>().LastOrDefault(f => f != owner); if (dialog == null) return;
            bool loaded = Descendants(dialog).OfType<PhotoCanvas>().Count(c => c.CurrentImage != null) == 2;
            if (!loaded && Environment.TickCount64 - started < 12000) return;
            timer.Stop();
            try { Assert(loaded, "Comparison loads both images"); Capture(dialog, "photo-compare.png"); captured = true; }
            catch (Exception ex) { error = ex; }
            finally { dialog.Close(); }
        };
        timer.Start(); PhotoCompare.Show(owner, paths); timer.Stop(); if (error != null) throw error; Assert(captured, "Comparison screenshot saved");
    }
    static Task WaitUntil(Func<bool> predicate, string context, int timeout = 20000)
    {
        var completion = new TaskCompletionSource(); long started = Environment.TickCount64; var timer = new System.Windows.Forms.Timer { Interval = 40 };
        timer.Tick += (_, _) => { try { if (predicate()) { timer.Stop(); timer.Dispose(); completion.SetResult(); } else if (Environment.TickCount64 - started > timeout) throw new TimeoutException(context); } catch (Exception ex) { timer.Stop(); timer.Dispose(); completion.TrySetException(ex); } }; timer.Start(); return completion.Task;
    }
    static Task NextUiTick() { bool done = false; var timer = new System.Windows.Forms.Timer { Interval = 100 }; timer.Tick += (_, _) => { done = true; timer.Stop(); timer.Dispose(); }; timer.Start(); return WaitUntil(() => done, "layout tick"); }
    static T Field<T>(object target, string name) => (T)(target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(target) ?? throw new MissingFieldException(target.GetType().Name, name));
    static string UiState(PhotoPage page) => $"path={page.CurrentPath}; loading={page.IsImageLoading}; count={page.VisibleImageCount}; size={page.PreviewCanvas.ImageSize}; ready={Field<bool>(page, "ready")}; folderVersion={Field<int>(page, "folderVersion")}; folderLoading={Field<bool>(page, "folderLoading")}; status={Field<Label>(page, "status").Text}; address={Field<TextBox>(page, "address").Text}";
    static IEnumerable<Control> Descendants(Control parent) { foreach (Control child in parent.Controls) { yield return child; foreach (var nested in Descendants(child)) yield return nested; } }
    static void Capture(Form form, string name) { using var image = new Bitmap(form.Width, form.Height); form.DrawToBitmap(image, new Rectangle(Point.Empty, form.Size)); image.Save(Path.Combine(AppContext.BaseDirectory, name), ImageFormat.Png); }
    static void MakePicture(string path, int width, int height, int seed)
    {
        using var bitmap = new Bitmap(width, height); using var g = Graphics.FromImage(bitmap); g.Clear(Color.FromArgb(24 + seed * 7 % 80, 37 + seed * 11 % 80, 58 + seed * 13 % 100));
        using var brush = new LinearGradientBrush(new Rectangle(0, 0, width, height), Ui.Cyan, Ui.Purple, 22f + seed); g.FillEllipse(brush, width / 7, height / 8, width * 5 / 7, height * 3 / 4);
        using var pen = new Pen(Color.FromArgb(170, Color.White), Math.Max(1, width / 100f)); g.DrawLine(pen, width / 8, height * 4 / 5, width * 7 / 8, height / 4); bitmap.Save(path, ImageFormat.Png);
    }
    static int ColorDistance(Color a, Color b) => Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B) + Math.Abs(a.A - b.A);
    static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    static void Assert(bool condition, string message) { assertions++; if (!condition) throw new InvalidOperationException(message); }
    static void Throws<T>(Action action, string message) where T : Exception { bool thrown = false; try { action(); } catch (T) { thrown = true; } Assert(thrown, message); }
    static void Case(string name, Action action) { try { action(); report.Add("PASS " + name); } catch (Exception ex) { failures++; report.Add("FAIL " + name + ": " + ex); } }
}
