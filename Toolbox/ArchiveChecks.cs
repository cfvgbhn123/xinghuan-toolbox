using System.IO.Compression;
using System.Formats.Tar;
using System.Reflection;
using System.Text;

namespace OrbitToolbox;

internal static class ArchiveChecks
{
    sealed class CallbackProgress(Action<ArchiveProgress> action) : IProgress<ArchiveProgress> { public void Report(ArchiveProgress value) => action(value); }
    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    static T Field<T>(ArchivePage page, string name) => (T)typeof(ArchivePage).GetField(name, Private)!.GetValue(page)!;
    internal static int Run()
    {
        string folder = Path.Combine(Path.GetTempPath(), "OrbitArchiveChecks-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        var report = new List<string>(); int exit = 0;
        void Check(bool ok, string label) { report.Add((ok ? "PASS " : "FAIL ") + label); if (!ok) throw new Exception(label); }
        using var form = new Form { Text = "星环压缩 · 功能验证", ClientSize = new(1220, 850), ShowInTaskbar = false, StartPosition = FormStartPosition.CenterScreen };
        using var page = new ArchivePage(); form.Controls.Add(page);
        form.Shown += async (_, _) =>
        {
            try
            {
                var service = new ArchiveService(); var token = CancellationToken.None;
                string input = Path.Combine(folder, "中文来源 [测试]"); Directory.CreateDirectory(Path.Combine(input, "子目录")); Directory.CreateDirectory(Path.Combine(input, "空目录"));
                string sample = Path.Combine(input, "子目录", "中文 文件.txt");
                byte[] content = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("星环工具箱 · Brotli / 7-Zip 测试\r\n", 1000))); await File.WriteAllBytesAsync(sample, content);
                await File.WriteAllBytesAsync(Path.Combine(input, "empty.bin"), []);
                await File.WriteAllTextAsync(Path.Combine(input, "-option.txt"), "literal switch-like name");
                Check(File.Exists(ArchiveService.EnginePath), "Official full 7-Zip engine is bundled");
                Check(!page.Busy && !page.Creating && page.SourceCount == 0, "Archive page opens idle without creating an engine process");
                foreach (var format in new[] { ArchiveFormat.Zip, ArchiveFormat.SevenZip, ArchiveFormat.Tar, ArchiveFormat.TarBrotli })
                {
                    string output = Path.Combine(folder, "pack" + ArchiveService.Extension(format));
                    await service.CompressAsync([input], output, format, null, 5, token);
                    var list = await service.ListAsync(output, null, token);
                    Check(list.Any(e => e.Name.Replace('\\', '/').EndsWith("子目录/中文 文件.txt")) && list.Any(e => e.IsDirectory && e.Name.EndsWith("空目录")), format + " lists Unicode filenames and empty folders");
                    await service.TestAsync(output, null, token);
                    string dest = Path.Combine(folder, "extract-" + format);
                    var result = await service.ExtractAsync(output, dest, null, ArchiveCollision.Rename, true, token);
                    Check(File.ReadAllBytes(Path.Combine(result.Output, Path.GetFileName(input), "子目录", "中文 文件.txt")).SequenceEqual(content) && File.Exists(Path.Combine(result.Output, Path.GetFileName(input), "empty.bin")), format + " round-trip preserves exact bytes and empty files");
                }
                string zip = Path.Combine(folder, "pack.zip");
                using (var independentlyRead = ZipFile.OpenRead(zip)) Check(independentlyRead.Entries.Any(e => e.FullName.Replace('\\', '/').EndsWith("子目录/中文 文件.txt")), "Created ZIP is readable by the independent .NET ZIP reader");
                string tar = Path.Combine(folder, "pack.tar");
                using (var tarStream = File.OpenRead(tar)) using (var reader = new TarReader(tarStream)) Check(reader.GetNextEntry() != null, "Created TAR is readable by the independent .NET TAR reader");
                string gzip = Path.Combine(folder, "pack.tar.gz");
                await using (var compressed = File.Create(gzip)) await using (var encoder = new GZipStream(compressed, CompressionLevel.Optimal)) await using (var source = File.OpenRead(tar)) await source.CopyToAsync(encoder);
                var gzipResult = await service.ExtractAsync(gzip, Path.Combine(folder, "gzip-result"), null, ArchiveCollision.Rename, false, token);
                Check(File.Exists(Path.Combine(gzipResult.Output, Path.GetFileName(input), "子目录", "中文 文件.txt")), "TAR.GZ extraction automatically unwraps both layers");
                string fixtures = Path.Combine(folder, "rar-fixtures"); Directory.CreateDirectory(fixtures);
                const string fixturePrefix = "OrbitToolbox.ArchiveFixtures.";
                foreach (string resource in typeof(ArchiveChecks).Assembly.GetManifestResourceNames().Where(n => n.StartsWith(fixturePrefix, StringComparison.Ordinal) && n.EndsWith(".rar")))
                {
                    using var data = typeof(ArchiveChecks).Assembly.GetManifestResourceStream(resource)!;
                    using var target = File.Create(Path.Combine(fixtures, resource[fixturePrefix.Length..])); data.CopyTo(target);
                }
                foreach (string name in new[] { "rar3-subdirs.rar", "rar5-subdirs.rar", "rar3-vols.part1.rar" })
                {
                    string file = Path.Combine(fixtures, name); var list = await service.ListAsync(file, null, token);
                    var result = await service.ExtractAsync(file, Path.Combine(folder, name + "-out"), null, ArchiveCollision.Rename, false, token);
                    Check(list.Count > 0 && result.Files > 0, "Real upstream fixture lists and extracts: " + name);
                    await service.TestAsync(file, null, token);
                }
                foreach (string name in new[] { "rar5-evil-symlink-traversal.rar", "rar5-hlink.rar" })
                {
                    bool rejected = false; try { await service.ExtractAsync(Path.Combine(fixtures, name), Path.Combine(folder, "link-out"), null, ArchiveCollision.Rename, false, token); } catch (IOException) { rejected = true; }
                    Check(rejected && !Directory.Exists(Path.Combine(folder, "link-out")), "Reject archive link entries before extraction: " + name);
                }
                foreach (var type in new[] { ArchiveFormat.Zip, ArchiveFormat.SevenZip })
                {
                    string encrypted = Path.Combine(folder, "encrypted" + ArchiveService.Extension(type));
                    string pass = type == ArchiveFormat.Zip ? "secret & ASCII 123" : "验证 secret & 中文";
                    await service.CompressAsync([input], encrypted, type, pass, 5, token);
                    bool failed = false; using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    try { await service.TestAsync(encrypted, "wrong-secret", timeout.Token); } catch (IOException ex) { failed = !ex.Message.Contains("wrong-secret"); }
                    Check(failed, type + " rejects wrong passwords without disclosing them");
                    await service.TestAsync(encrypted, pass, token);
                    var decrypted = await service.ExtractAsync(encrypted, Path.Combine(folder, "decrypted-" + type), pass, ArchiveCollision.Rename, false, token);
                    Check(File.ReadAllBytes(Path.Combine(decrypted.Output, Path.GetFileName(input), "子目录", "中文 文件.txt")).SequenceEqual(content), type + " encrypted archive extracts with the correct password");
                }
                using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
                {
                    bool failed = false; try { await service.ListAsync(Path.Combine(folder, "encrypted.7z"), null, timeout.Token); } catch (IOException) { failed = true; }
                    Check(failed, "Encrypted headers without a password fail promptly instead of hanging");
                }
                string br = Path.Combine(folder, "plain.txt.br");
                await service.CompressAsync([sample], br, ArchiveFormat.Brotli, null, 5, token);
                await using (var raw = File.OpenRead(br)) await using (var decoder = new BrotliStream(raw, CompressionMode.Decompress))
                {
                    using var memory = new MemoryStream(); await decoder.CopyToAsync(memory); Check(memory.ToArray().SequenceEqual(content), "BR encoder interoperates with the independent BrotliStream decoder");
                }
                var brList = await service.ListAsync(br, null, token); Check(brList.Single().Name == "plain.txt" && brList.Single().Size == content.Length, "BR listing restores filename without .br");
                var brResult = await service.ExtractAsync(br, Path.Combine(folder, "br-result"), null, ArchiveCollision.Rename, false, token);
                Check(File.ReadAllBytes(Path.Combine(brResult.Output, "plain.txt")).SequenceEqual(content), "BR extraction preserves raw bytes");
                string collidingNameBr = Path.Combine(folder, "extracted.br"); File.Copy(br, collidingNameBr);
                var namedResult = await service.ExtractAsync(collidingNameBr, Path.Combine(folder, "br-named-result"), null, ArchiveCollision.Rename, false, token);
                Check(File.ReadAllBytes(Path.Combine(namedResult.Output, "extracted")).SequenceEqual(content), "BR filename cannot collide with internal staging directories");
                string emptyBr = Path.Combine(folder, "empty.br"); await service.CompressAsync([Path.Combine(input, "empty.bin")], emptyBr, ArchiveFormat.Brotli, null, 1, token); await service.TestAsync(emptyBr, null, token);
                Check((await service.ListAsync(emptyBr, null, token)).Single().Size == 0, "Empty Brotli stream is valid");
                byte[] brBytes = await File.ReadAllBytesAsync(br);
                foreach (var (name, bytes) in new[] { ("truncated.br", brBytes[..^2]), ("trailing.br", brBytes.Concat(new byte[] { 1, 2, 3 }).ToArray()), ("invalid.br", new byte[] { 255, 255, 255 }) })
                {
                    string invalid = Path.Combine(folder, name); await File.WriteAllBytesAsync(invalid, bytes); bool failed = false;
                    try { await service.ExtractAsync(invalid, Path.Combine(folder, "invalid-result"), null, ArchiveCollision.Rename, false, token); } catch (InvalidDataException) { failed = true; }
                    Check(failed && !Directory.Exists(Path.Combine(folder, "invalid-result")), name + " rejected without publishing partial output");
                }
                string collision = Path.Combine(folder, "collisions"); Directory.CreateDirectory(collision); await File.WriteAllTextAsync(Path.Combine(collision, "plain.txt"), "existing");
                await service.ExtractAsync(br, collision, null, ArchiveCollision.Rename, false, token);
                Check(File.ReadAllText(Path.Combine(collision, "plain.txt")) == "existing" && File.ReadAllBytes(Path.Combine(collision, "plain (1).txt")).SequenceEqual(content), "Default collision policy preserves existing files and renames new files");
                var skipped = await service.ExtractAsync(br, collision, null, ArchiveCollision.Skip, false, token);
                Check(skipped.Skipped == 1 && skipped.Files == 0, "Skip policy counts collisions correctly");
                await service.ExtractAsync(br, collision, null, ArchiveCollision.Overwrite, false, token);
                Check(File.ReadAllBytes(Path.Combine(collision, "plain.txt")).SequenceEqual(content), "Explicit overwrite replaces the complete file");
                foreach (string name in new[] { "../escape", "/absolute", "C:\\escape", "safe/../../escape", "file.txt:stream", "NUL.txt", "folder/COM1", "name. ", "\\\\server\\share" })
                {
                    bool rejected = false; try { ArchiveService.ValidateName(name); } catch (IOException) { rejected = true; } Check(rejected, "Reject unsafe archive path: " + name);
                }
                string hostile = Path.Combine(folder, "traversal.zip");
                using (var zipFile = ZipFile.Open(hostile, ZipArchiveMode.Create)) { var entry = zipFile.CreateEntry("../escape.txt"); using var writer = new StreamWriter(entry.Open()); writer.Write("escape"); }
                bool hostileRejected = false; try { await service.ExtractAsync(hostile, Path.Combine(folder, "hostile-out"), null, ArchiveCollision.Rename, false, token); } catch (IOException) { hostileRejected = true; }
                Check(hostileRejected && !File.Exists(Path.Combine(folder, "escape.txt")), "Traversal archive is blocked before extraction");
                bool insideRejected = false; try { await service.CompressAsync([input], Path.Combine(input, "recursive.zip"), ArchiveFormat.Zip, null, 5, token); } catch (IOException) { insideRejected = true; }
                Check(insideRejected, "Reject output archive inside its own source folder");
                bool brFolderRejected = false; try { await service.CompressAsync([input], Path.Combine(folder, "folder.br"), ArchiveFormat.Brotli, null, 5, token); } catch (IOException) { brFolderRejected = true; }
                Check(brFolderRejected, "BR rejects folders and directs users to TAR.BR");
                bool unicodeZipRejected = false; try { await service.CompressAsync([sample], Path.Combine(folder, "unicode-password.zip"), ArchiveFormat.Zip, "中文密码", 5, token); } catch (IOException ex) { unicodeZipRejected = ex.Message.Contains("7Z"); }
                Check(unicodeZipRejected, "ZIP Unicode-password limitation has a clear 7Z alternative");
                bool overwritten = false; try { await service.CompressAsync([sample], zip, ArchiveFormat.Zip, null, 5, token); } catch (IOException) { overwritten = true; }
                Check(overwritten, "New compression never silently overwrites an existing archive");
                using (var cancelled = new CancellationTokenSource())
                {
                    cancelled.Cancel(); string output = Path.Combine(folder, "cancelled.zip"); bool cancelledOk = false;
                    try { await service.CompressAsync([input], output, ArchiveFormat.Zip, null, 5, cancelled.Token); } catch (OperationCanceledException) { cancelledOk = true; }
                    Check(cancelledOk && !File.Exists(output), "Cancellation never publishes an incomplete archive");
                }
                string large = Path.Combine(folder, "cancel-source.bin"); byte[] random = new byte[8 * 1024 * 1024]; Random.Shared.NextBytes(random); await File.WriteAllBytesAsync(large, random);
                using (var cancelled = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
                {
                    bool began = false, cancelledOk = false; string output = Path.Combine(folder, "cancel-active.7z");
                    try { await service.CompressAsync([large], output, ArchiveFormat.SevenZip, null, 9, cancelled.Token, new CallbackProgress(p => { if (p.Message.StartsWith("7-Zip")) { began = true; cancelled.Cancel(); } })); } catch (OperationCanceledException) { cancelledOk = true; }
                    Check(began && cancelledOk && !File.Exists(output), "Cancelling an active 7-Zip process stops it without publishing partial output");
                }
                // Exercise the same page commands that the visible buttons and OS entry points use.
                await page.OpenAsync(zip); Check(!page.Busy && page.DisplayedItems > 0, "UI opens ZIP and shows real archive contents");
                Capture(form, "archive-browse-preview.png");
                await page.OpenAsync(br); Check(page.DisplayedItems == 1 && page.StatusText.Contains("已读取"), "UI opens BR through the same picker workflow");
                Field<TextBox>(page, "destination").Text = Path.Combine(folder, "ui-extracted"); await page.ExtractAsync();
                Check(page.StatusText.Contains("解压完成") && Directory.Exists(Path.Combine(folder, "ui-extracted", ArchiveService.Stem(br))), "UI extracts BR and reports a real completed result");
                page.AddSources([input]); Field<ComboBox>(page, "format").SelectedIndex = (int)ArchiveFormat.TarBrotli; Field<TextBox>(page, "outputPath").Text = Path.Combine(folder, "ui.tar.br");
                await page.CreateAsync(); Check(page.StatusText.Contains("压缩完成") && File.Exists(Path.Combine(folder, "ui.tar.br")), "UI compresses folders into TAR.BR");
                form.ClientSize = new(1120, 720); form.PerformLayout(); await Task.Delay(150); Capture(form, "archive-create-preview.png");
                Check(!Field<TextBox>(page, "password").Enabled, "TAR.BR disables unsupported encryption");
                await page.OpenAsync(zip); Check(Field<TextBox>(page, "password").Enabled && Field<TextBox>(page, "password").UseSystemPasswordChar, "Returning from TAR.BR to extraction re-enables and masks password input");
                Check(Entry.ValidRoute("archive"), "Archive subpage is accepted by single-instance routing");
                Check(!Directory.EnumerateFiles(folder, ".orbit-*.tmp", SearchOption.AllDirectories).Any(), "No incomplete destination files remain after operations");
            }
            catch (Exception ex) { exit = 1; report.Add(ex.ToString()); }
            finally { form.Close(); }
        };
        try { Application.Run(form); return exit; }
        finally
        {
            File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "archive-checks.txt"), report);
            // This directory was created above with a unique test-only name.
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }
    static void Capture(Form form, string name)
    {
        using var bitmap = new Bitmap(form.Width, form.Height); form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size)); bitmap.Save(Path.Combine(AppContext.BaseDirectory, name));
    }
}
