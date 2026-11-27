using System.Buffers;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace OrbitToolbox;

internal enum ArchiveFormat { Zip, SevenZip, Tar, Brotli, TarBrotli }
internal enum ArchiveCollision { Rename, Skip, Overwrite }
internal sealed record ArchiveItem(string Name, long Size, long PackedSize, bool IsDirectory, bool Encrypted);
internal sealed record ArchiveProgress(string Message, int? Percent = null);
internal sealed record ArchiveResult(string Output, int Files, int Skipped = 0);

/// <summary>All work happens off the UI thread. 7-Zip is a bundled, isolated process.</summary>
internal sealed class ArchiveService
{
    internal static string EnginePath => Path.Combine(AppContext.BaseDirectory, "tools", "7zip", "7z.exe");
    internal static string EngineVersion => "7-Zip 26.06";
    internal static string Extension(ArchiveFormat format) => format switch
    {
        ArchiveFormat.Zip => ".zip", ArchiveFormat.SevenZip => ".7z", ArchiveFormat.Tar => ".tar",
        ArchiveFormat.Brotli => ".br", _ => ".tar.br"
    };
    internal static string Stem(string file)
    {
        string name = Path.GetFileName(file);
        foreach (string ext in new[] { ".tar.br", ".tar.gz", ".tar.bz2", ".tar.xz", ".tar.zst", ".7z.001", ".zip.001" })
            if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) return name[..^ext.Length];
        return Path.GetFileNameWithoutExtension(name);
    }
    static bool IsBr(string path) => path.EndsWith(".br", StringComparison.OrdinalIgnoreCase);
    static bool IsTarWrapper(string path) => new[] { ".tar.gz", ".tgz", ".tar.bz2", ".tbz2", ".tar.xz", ".txz", ".tar.zst" }.Any(e => path.EndsWith(e, StringComparison.OrdinalIgnoreCase));
    static string Scratch()
    {
        string dir = Path.Combine(Path.GetTempPath(), "OrbitArchive-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir); return dir;
    }
    static void Clean(string dir) { try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    static void RequireEngine()
    {
        if (!File.Exists(EnginePath) || !File.Exists(Path.Combine(Path.GetDirectoryName(EnginePath)!, "7z.dll")))
            throw new IOException("缺少内置 7-Zip 引擎，请保留程序旁的 tools/7zip 文件夹，或重新运行 build.cmd。");
    }
    static void RequireFile(string file)
    {
        if (!File.Exists(file)) throw new IOException("文件不存在：" + file);
    }
    static async Task<string> Run7z(IEnumerable<string> arguments, string working, string? password, CancellationToken token, IProgress<ArchiveProgress>? progress = null, Stream? binaryOutput = null)
    {
        RequireEngine(); token.ThrowIfCancellationRequested();
        var info = new ProcessStartInfo(EnginePath)
        {
            WorkingDirectory = working, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        info.ArgumentList.Add("-sccUTF-8");
        // Closed stdin prevents a hidden interactive password prompt.
        if (!string.IsNullOrEmpty(password)) info.ArgumentList.Add("-p" + password);
        foreach (string arg in arguments) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new IOException("无法启动内置 7-Zip。");
        process.StandardInput.Close();
        using var registration = token.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { } });
        var output = new StringBuilder();
        async Task ReadText(StreamReader reader, bool isError)
        {
            char[] buffer = new char[2048]; var line = new StringBuilder();
            int count;
            while ((count = await reader.ReadAsync(buffer)) > 0)
            {
                if (output.Length < 32 * 1024 * 1024) output.Append(buffer, 0, count);
                else { try { process.Kill(true); } catch (InvalidOperationException) { } throw new IOException("压缩包文件列表过大，超过当前查看上限。"); }
                if (progress == null || isError) continue;
                foreach (char c in buffer.AsSpan(0, count))
                {
                    if (c is '\r' or '\n' or '\b')
                    {
                        var match = Regex.Match(line.ToString(), @"(\d{1,3})%");
                        if (match.Success) progress.Report(new("7-Zip 正在处理…", Math.Clamp(int.Parse(match.Groups[1].Value), 0, 100)));
                        line.Clear();
                    }
                    else if (line.Length < 512) line.Append(c);
                }
            }
        }
        // stdout and stderr have separate buffers: avoid concurrent StringBuilder writes.
        var errorTask = process.StandardError.ReadToEndAsync(token);
        Task outputTask = binaryOutput != null ? process.StandardOutput.BaseStream.CopyToAsync(binaryOutput, token) : ReadText(process.StandardOutput, false);
        try
        {
            await Task.WhenAll(outputTask, process.WaitForExitAsync(token));
            string error = await errorTask;
            token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0)
            {
                string detail = (error + "\n" + (binaryOutput == null ? output.ToString() : "")).Trim();
                if (!string.IsNullOrEmpty(password)) detail = detail.Replace(password, "***", StringComparison.Ordinal);
                if (detail.Length > 1800) detail = detail[^1800..];
                throw new IOException($"7-Zip 未完成（退出码 {process.ExitCode}）。请检查密码、文件完整性、磁盘空间及格式。\n{detail}");
            }
            return output.ToString();
        }
        finally { try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { } }
    }

    static async Task<string> Prepare(string file, string temp, string? password, CancellationToken token, IProgress<ArchiveProgress>? progress)
    {
        RequireFile(file);
        if (IsBr(file))
        {
            string name = Path.GetFileName(file)[..^3]; ValidateName(name);
            string decodedFolder = Path.Combine(temp, "decoded"); Directory.CreateDirectory(decodedFolder);
            string decoded = Path.Combine(decodedFolder, name);
            await DecodeBr(file, decoded, token, progress); return decoded;
        }
        if (IsTarWrapper(file))
        {
            progress?.Report(new("正在展开外层压缩…"));
            string tar = Path.Combine(temp, "content.tar");
            await using var output = new FileStream(tar, FileMode.CreateNew, FileAccess.Write);
            await Run7z(["x", "-so", "-y", "-bd", "--", file], temp, password, token, null, output); return tar;
        }
        return file;
    }
    internal async Task<IReadOnlyList<ArchiveItem>> ListAsync(string file, string? password, CancellationToken token, IProgress<ArchiveProgress>? progress = null)
    {
        string temp = Scratch();
        try
        {
            string archive = await Prepare(Path.GetFullPath(file), temp, password, token, progress);
            if (IsBr(file) && !file.EndsWith(".tar.br", StringComparison.OrdinalIgnoreCase))
                return [new(Path.GetFileName(archive), new FileInfo(archive).Length, new FileInfo(file).Length, false, false)];
            return await List7z(archive, password, token, progress);
        }
        finally { Clean(temp); }
    }
    static async Task<IReadOnlyList<ArchiveItem>> List7z(string archive, string? password, CancellationToken token, IProgress<ArchiveProgress>? progress)
    {
        progress?.Report(new("正在读取压缩包目录…"));
        string text = await Run7z(["l", "-slt", "-ba", "--", archive], Path.GetDirectoryName(archive)!, password, token);
        var items = new List<ArchiveItem>(); var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        void Add()
        {
            if (!fields.TryGetValue("Path", out string? name)) { fields.Clear(); return; }
            if (fields.Any(f => (f.Key.Contains("Symbolic Link", StringComparison.Ordinal) || f.Key.Contains("Hard Link", StringComparison.Ordinal)) && f.Value.Length > 0) ||
                (fields.GetValueOrDefault("Attributes", "").Split(' ').Any(a => a.StartsWith('l'))))
                throw new IOException("此压缩包包含链接条目，当前版本不解压链接：" + name);
            bool directory = fields.GetValueOrDefault("Folder") == "+" || fields.GetValueOrDefault("Attributes", "").StartsWith('D');
            long.TryParse(fields.GetValueOrDefault("Size"), out long size); long.TryParse(fields.GetValueOrDefault("Packed Size"), out long packed);
            ValidateName(name);
            items.Add(new(name, size, packed, directory, fields.GetValueOrDefault("Encrypted") == "+")); fields.Clear();
        }
        foreach (string line in text.Replace("\r", "").Split('\n'))
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(line)) { Add(); continue; }
            int sep = line.IndexOf(" = ", StringComparison.Ordinal); if (sep > 0) fields[line[..sep]] = line[(sep + 3)..];
        }
        Add(); return items;
    }
    internal static void ValidateName(string name)
    {
        string normalized = name.Replace('\\', '/').TrimEnd('/');
        if (string.IsNullOrWhiteSpace(normalized) || Path.IsPathRooted(normalized) || normalized.StartsWith('/')) throw new IOException("压缩包路径无效：" + name);
        foreach (string part in normalized.Split('/'))
        {
            if (part.Length == 0 || part is "." or ".." || part.EndsWith('.') || part.EndsWith(' ') || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                Regex.IsMatch(part, @"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])(?:\.|$)", RegexOptions.IgnoreCase))
                throw new IOException("压缩包含不安全或 Windows 不支持的路径：" + name);
        }
    }
    internal async Task TestAsync(string file, string? password, CancellationToken token, IProgress<ArchiveProgress>? progress = null)
    {
        string temp = Scratch();
        try
        {
            string prepared = await Prepare(Path.GetFullPath(file), temp, password, token, progress);
            if (IsBr(file) && !file.EndsWith(".tar.br", StringComparison.OrdinalIgnoreCase)) return;
            await Run7z(["t", "-bsp1", "--", prepared], temp, password, token, progress);
        }
        finally { Clean(temp); }
    }
    internal async Task<ArchiveResult> ExtractAsync(string file, string destination, string? password, ArchiveCollision collision, bool ownFolder, CancellationToken token, IProgress<ArchiveProgress>? progress = null)
    {
        file = Path.GetFullPath(file); destination = Path.GetFullPath(destination);
        if (ownFolder) destination = Path.Combine(destination, Stem(file));
        string temp = Scratch();
        try
        {
            string prepared = await Prepare(file, temp, password, token, progress);
            string stage = Path.Combine(temp, "extracted"); Directory.CreateDirectory(stage);
            if (IsBr(file) && !file.EndsWith(".tar.br", StringComparison.OrdinalIgnoreCase))
            {
                ValidateName(Path.GetFileName(prepared)); File.Move(prepared, Path.Combine(stage, Path.GetFileName(prepared)));
            }
            else
            {
                await List7z(prepared, password, token, progress);
                progress?.Report(new("正在解压到临时目录…"));
                await Run7z(["x", "-y", "-bsp1", "-o" + stage, "--", prepared], temp, password, token, progress);
            }
            token.ThrowIfCancellationRequested();
            return await Merge(stage, destination, collision, token, progress);
        }
        finally { Clean(temp); }
    }
    static void RejectLinks(string target)
    {
        for (string? p = Path.GetFullPath(target); p != null; p = Path.GetDirectoryName(p))
            if ((File.Exists(p) || Directory.Exists(p)) && (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("为避免写入到链接目标，请选择普通文件夹：" + p);
    }
    static async Task<ArchiveResult> Merge(string stage, string destination, ArchiveCollision collision, CancellationToken token, IProgress<ArchiveProgress>? progress)
    {
        RejectLinks(destination); Directory.CreateDirectory(destination);
        var entries = Directory.GetFileSystemEntries(stage, "*", SearchOption.AllDirectories);
        foreach (string source in entries)
        {
            if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0) throw new IOException("解压结果含链接，已停止写入。");
            ValidateName(Path.GetRelativePath(stage, source));
        }
        // Resolve folder/file conflicts once so every child follows the same renamed folder.
        var folders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [stage] = destination };
        int files = 0, skipped = 0, fileCount = entries.Count(File.Exists);
        foreach (string source in entries.OrderBy(p => p.Count(c => c == Path.DirectorySeparatorChar)))
        {
            token.ThrowIfCancellationRequested();
            string parent = folders[Path.GetDirectoryName(source)!];
            bool dir = Directory.Exists(source);
            if (parent.Length == 0) { if (dir) folders[source] = ""; else skipped++; continue; }
            string target = Path.Combine(parent, Path.GetFileName(source)); RejectLinks(target);
            if (dir)
            {
                if (File.Exists(target))
                {
                    if (collision == ArchiveCollision.Skip) { folders[source] = ""; continue; }
                    target = Available(target);
                }
                Directory.CreateDirectory(target); folders[source] = target; continue;
            }
            if (File.Exists(target) || Directory.Exists(target))
            {
                if (collision == ArchiveCollision.Skip) { skipped++; continue; }
                if (collision == ArchiveCollision.Rename || Directory.Exists(target)) target = Available(target);
            }
            // Copy to the destination volume before atomically replacing one file. Cancellation
            // never leaves a truncated existing file; previously completed files are retained.
            string pending = Path.Combine(parent, ".orbit-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                await using (var input = File.OpenRead(source))
                await using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write))
                    await input.CopyToAsync(output, token);
                token.ThrowIfCancellationRequested(); RejectLinks(target);
                File.SetLastWriteTimeUtc(pending, File.GetLastWriteTimeUtc(source));
                File.Move(pending, target, collision == ArchiveCollision.Overwrite); files++;
            }
            finally { File.Delete(pending); }
            progress?.Report(new($"正在保存：{Path.GetFileName(target)}", (files + skipped) * 100 / Math.Max(1, fileCount)));
        }
        return new(destination, files, skipped);
    }
    static string Available(string target)
    {
        string dir = Path.GetDirectoryName(target)!, ext = Path.GetExtension(target), name = Path.GetFileNameWithoutExtension(target);
        for (int i = 1; ; i++) { string p = Path.Combine(dir, $"{name} ({i}){ext}"); if (!File.Exists(p) && !Directory.Exists(p)) return p; }
    }
    internal async Task<ArchiveResult> CompressAsync(IReadOnlyList<string> sources, string output, ArchiveFormat format, string? password, int level, CancellationToken token, IProgress<ArchiveProgress>? progress = null)
    {
        if (sources.Count == 0) throw new IOException("请先添加要压缩的文件或文件夹。");
        output = Path.GetFullPath(output);
        if (File.Exists(output) || Directory.Exists(output)) throw new IOException("目标已经存在，请换一个文件名，避免覆盖原压缩包。");
        var paths = sources.Select(p => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p))).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (string source in paths)
        {
            if (Path.GetFileName(source).Length == 0) throw new IOException("请选择具体文件或文件夹，不支持直接打包整个磁盘根目录。");
            if (!File.Exists(source) && !Directory.Exists(source)) throw new IOException("来源不存在：" + source);
            RejectLinks(source);
            if (output.Equals(source, StringComparison.OrdinalIgnoreCase) || output.StartsWith(Path.TrimEndingDirectorySeparator(source) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new IOException("请把压缩包保存在所选来源文件夹之外，避免把压缩包自身打包进去。");
        }
        if (paths.Select(Path.GetFileName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != paths.Length)
            throw new IOException("来源中有同名文件或文件夹，请分别压缩或先放入不同名称的文件夹。");
        if (format == ArchiveFormat.Brotli && (paths.Length != 1 || !File.Exists(paths[0]))) throw new IOException(".br 只能压缩一个文件；多个文件或文件夹请选择 TAR.BR。");
        if (!string.IsNullOrEmpty(password) && format is not (ArchiveFormat.Zip or ArchiveFormat.SevenZip)) throw new IOException("此格式不支持密码，请选择 ZIP 或 7Z。");
        if (format == ArchiveFormat.Zip && password?.Any(c => c > 127) == true) throw new IOException("7-Zip 的 ZIP 加密密码需使用英文字母、数字或 ASCII 符号；中文密码请选择 7Z。");
        string temp = Scratch(); string? pending = null;
        try
        {
            string raw = Path.Combine(temp, "archive" + Extension(format));
            if (format == ArchiveFormat.Brotli) await EncodeBr(paths[0], raw, level, token, progress);
            else
            {
                // Stage names so disparate source folders never leak absolute paths into archives.
                string input = Path.Combine(temp, "input"); Directory.CreateDirectory(input);
                foreach (string source in paths) await CopySource(source, Path.Combine(input, Path.GetFileName(Path.TrimEndingDirectorySeparator(source))), token, progress);
                string list = Path.Combine(temp, "sources.txt");
                await File.WriteAllLinesAsync(list, paths.Select(p => Path.GetFileName(Path.TrimEndingDirectorySeparator(p))), new UTF8Encoding(false), token);
                bool tar = format is ArchiveFormat.Tar or ArchiveFormat.TarBrotli;
                string intermediate = format == ArchiveFormat.TarBrotli ? Path.Combine(temp, "archive.tar") : raw;
                var args = new List<string> { "a", "-t" + (tar ? "tar" : format == ArchiveFormat.Zip ? "zip" : "7z"), "-bsp1", "-scsUTF-8", "-spd" };
                if (!tar) args.Add("-mx=" + Math.Clamp(level, 0, 9));
                if (format == ArchiveFormat.Zip) args.Add("-mcu=on");
                if (!string.IsNullOrEmpty(password)) { args.Add(format == ArchiveFormat.SevenZip ? "-mhe=on" : "-mem=AES256"); }
                // Both command arguments are generated paths. -- would disable @list parsing.
                args.Add(intermediate); args.Add("@" + list);
                await Run7z(args, input, password, token, progress);
                if (format == ArchiveFormat.TarBrotli) await EncodeBr(intermediate, raw, level, token, progress);
            }
            token.ThrowIfCancellationRequested();
            string parent = Path.GetDirectoryName(output)!; RejectLinks(parent); Directory.CreateDirectory(parent);
            pending = Path.Combine(parent, ".orbit-" + Guid.NewGuid().ToString("N") + ".tmp");
            await using (var input = File.OpenRead(raw))
            await using (var target = new FileStream(pending, FileMode.CreateNew, FileAccess.Write)) await input.CopyToAsync(target, token);
            token.ThrowIfCancellationRequested(); File.Move(pending, output); return new(output, paths.Length);
        }
        finally { if (pending != null) File.Delete(pending); Clean(temp); }
    }
    static async Task CopySource(string source, string target, CancellationToken token, IProgress<ArchiveProgress>? progress)
    {
        token.ThrowIfCancellationRequested(); RejectLinks(source);
        if (Directory.Exists(source))
        {
            Directory.CreateDirectory(target);
            foreach (string child in Directory.EnumerateFileSystemEntries(source)) await CopySource(child, Path.Combine(target, Path.GetFileName(child)), token, progress);
        }
        else
        {
            progress?.Report(new("准备文件：" + Path.GetFileName(source)));
            await using var input = File.OpenRead(source); await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write);
            await input.CopyToAsync(output, token); File.SetLastWriteTimeUtc(target, File.GetLastWriteTimeUtc(source));
        }
    }
    static async Task EncodeBr(string source, string target, int level, CancellationToken token, IProgress<ArchiveProgress>? progress)
    {
        await using var input = File.OpenRead(source); await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write);
        await using var encoder = new BrotliStream(output, new BrotliCompressionOptions { Quality = level <= 1 ? 1 : level >= 9 ? 11 : 6 }, true);
        byte[] buffer = new byte[128 * 1024]; int count; long done = 0;
        while ((count = await input.ReadAsync(buffer, token)) > 0)
        {
            await encoder.WriteAsync(buffer.AsMemory(0, count), token); done += count;
            progress?.Report(new("Brotli 正在压缩…", (int)(done * 100 / Math.Max(1, input.Length))));
        }
    }
    static async Task DecodeBr(string source, string target, CancellationToken token, IProgress<ArchiveProgress>? progress)
    {
        await using var input = File.OpenRead(source); await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write);
        // BrotliStream may return EOF for a truncated stream. Use the decoder status to
        // require an actual end marker and reject trailing bytes, with bounded memory.
        using var decoder = new BrotliDecoder(); byte[] compressed = new byte[128 * 1024], decoded = new byte[128 * 1024];
        int remaining = 0, offset = 0; bool eof = false;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (remaining == 0 && !eof)
            {
                remaining = await input.ReadAsync(compressed, token); offset = 0; eof = remaining == 0;
            }
            var status = decoder.Decompress(compressed.AsSpan(offset, remaining), decoded, out int used, out int written);
            offset += used; remaining -= used;
            if (written > 0) await output.WriteAsync(decoded.AsMemory(0, written), token);
            progress?.Report(new("Brotli 正在解压…", (int)(input.Position * 100 / Math.Max(1, input.Length))));
            if (status == OperationStatus.Done)
            {
                if (remaining != 0 || input.Position != input.Length) throw new InvalidDataException(".br 文件末尾有多余数据，无法确认文件完整性。");
                return;
            }
            if (status == OperationStatus.InvalidData || (status == OperationStatus.NeedMoreData && eof)) throw new InvalidDataException(".br 文件损坏或不完整，不能解压。");
            if (status == OperationStatus.NeedMoreData)
            {
                if (remaining > 0) Buffer.BlockCopy(compressed, offset, compressed, 0, remaining);
                int read = await input.ReadAsync(compressed.AsMemory(remaining), token); eof = read == 0; offset = 0; remaining += read;
                if (remaining == compressed.Length && used == 0) throw new InvalidDataException("无法解析此 Brotli 数据。");
            }
        }
    }
}
