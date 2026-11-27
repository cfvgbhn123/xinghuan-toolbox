namespace OrbitToolbox;

internal sealed class PhotoFileResult
{
    public List<(string Source, string Destination)> Completed { get; } = [];
    public List<string> Errors { get; } = [];
    public bool Success => Errors.Count == 0;
}

internal static class PhotoFileActions
{
    static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    static readonly HashSet<string> DeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        "COM¹", "COM²", "COM³", "LPT¹", "LPT²", "LPT³"
    };

    public static void ValidateFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.Length > 255 ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith(' ') || name.EndsWith('.') ||
            DeviceNames.Contains(name.Split('.')[0]))
            throw new ArgumentException("文件名无效：不能包含特殊字符、保留名称，或以空格、句点结尾。", nameof(name));
    }

    public static List<(string Source, string Destination)> BuildRenamePlan(IReadOnlyList<string> paths, string prefix, int start = 1, int digits = 3)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (start < 0 || digits is < 1 or > 9) throw new ArgumentOutOfRangeException(nameof(start), "编号必须大于等于 0，位数必须在 1–9 之间。");
        if (string.IsNullOrWhiteSpace(prefix)) throw new ArgumentException("请输入文件名前缀。", nameof(prefix));
        var plan = new List<(string Source, string Destination)>();
        for (int i = 0; i < paths.Count; i++)
        {
            string source = Path.GetFullPath(paths[i]);
            string name = prefix + checked(start + i).ToString("D" + digits) + Path.GetExtension(source);
            ValidateFileName(name);
            plan.Add((source, Path.Combine(Path.GetDirectoryName(source)!, name)));
        }
        return plan;
    }

    // All conflicts are checked before the first move. Temporary names permit cycles and case-only renames.
    public static PhotoFileResult Rename(IReadOnlyList<(string Source, string Destination)> plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var result = new PhotoFileResult();
        var entries = new List<RenameEntry>();
        var sources = new HashSet<string>(Paths);
        var destinations = new HashSet<string>(Paths);
        foreach (var pair in plan)
        {
            try
            {
                string source = Path.GetFullPath(pair.Source), destination = Path.GetFullPath(pair.Destination);
                ValidateFileName(Path.GetFileName(destination));
                if (!Paths.Equals(Path.GetDirectoryName(source), Path.GetDirectoryName(destination)))
                    throw new ArgumentException("重命名必须保留原文件夹；移动文件请使用“移动到”。");
                if (!sources.Add(source)) throw new ArgumentException("同一文件不能在重命名计划中出现多次。");
                if (!destinations.Add(destination)) throw new ArgumentException("多个文件不能使用相同的新名称。");
                if (!File.Exists(source)) throw new FileNotFoundException("原文件不存在。", source);
                if (Directory.Exists(destination)) throw new IOException("目标名称已经被文件夹占用。");
                entries.Add(new(source, destination));
            }
            catch (Exception ex) when (IsFileError(ex)) { result.Errors.Add($"{PathLabel(pair.Source)}：{ex.Message}"); }
        }
        foreach (var item in entries)
            if (File.Exists(item.Destination) && !sources.Contains(item.Destination))
                result.Errors.Add($"{Path.GetFileName(item.Destination)}：已有同名文件，未覆盖。");
        if (!result.Success) return result;

        var changed = entries.Where(e => !string.Equals(e.Source, e.Destination, StringComparison.Ordinal)).ToArray();
        try
        {
            foreach (var item in changed)
            {
                item.Temporary = Path.Combine(Path.GetDirectoryName(item.Source)!, ".orbit-rename-" + Guid.NewGuid().ToString("N") + ".tmp");
                File.Move(item.Source, item.Temporary, false);
                item.Current = item.Temporary;
            }
            foreach (var item in changed)
            {
                File.Move(item.Current, item.Destination, false);
                item.Current = item.Destination;
                item.Finalized = true;
            }
            result.Completed.AddRange(entries.Select(e => (e.Source, e.Destination)));
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            result.Errors.Add("重命名失败，正在恢复原名称：" + ex.Message);
            // First vacate final destinations, since another original name may depend on them.
            foreach (var item in changed.Where(e => e.Finalized).Reverse())
            {
                try { File.Move(item.Current, item.Temporary!, false); item.Current = item.Temporary!; item.Finalized = false; }
                catch (Exception rollback) when (IsFileError(rollback))
                { result.Errors.Add($"无法回退 {item.Current}：{rollback.Message}"); }
            }
            foreach (var item in changed.Where(e => !string.Equals(e.Current, e.Source, StringComparison.Ordinal)).Reverse())
            {
                try { File.Move(item.Current, item.Source, false); item.Current = item.Source; }
                catch (Exception rollback) when (IsFileError(rollback))
                {
                    result.Errors.Add($"未能恢复原名称。文件保留在 {item.Current}；原名称为 {item.Source}。{rollback.Message}");
                    result.Completed.Add((item.Source, item.Current));
                }
            }
        }
        return result;
    }

    public static PhotoFileResult Transfer(string[] paths, string destination, bool move)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var result = new PhotoFileResult();
        string targetFolder;
        try
        {
            targetFolder = Path.GetFullPath(destination);
            if (!Directory.Exists(targetFolder)) throw new DirectoryNotFoundException("目标文件夹不存在。");
        }
        catch (Exception ex) when (IsFileError(ex)) { result.Errors.Add(ex.Message); return result; }

        var seen = new HashSet<string>(Paths);
        foreach (string path in paths)
        {
            try
            {
                string source = Path.GetFullPath(path);
                if (!seen.Add(source)) continue;
                if (!File.Exists(source)) throw new FileNotFoundException("原文件不存在。", source);
                string target = Path.Combine(targetFolder, Path.GetFileName(source));
                if (Paths.Equals(source, target)) throw new IOException("原文件与目标位置相同。");
                if (File.Exists(target) || Directory.Exists(target)) throw new IOException("目标已有同名文件或文件夹，未覆盖。");
                if (move) File.Move(source, target, false);
                else
                {
                    string temporary = Path.Combine(targetFolder, ".orbit-copy-" + Guid.NewGuid().ToString("N") + ".tmp");
                    try
                    {
                        File.Copy(source, temporary, false);
                        File.Move(temporary, target, false);
                    }
                    finally
                    {
                        // This unique path belongs only to this copy operation; never remove a user's destination.
                        try { if (File.Exists(temporary)) File.Delete(temporary); }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                }
                result.Completed.Add((source, target));
            }
            catch (Exception ex) when (IsFileError(ex)) { result.Errors.Add($"{PathLabel(path)}：{ex.Message}"); }
        }
        return result;
    }

    static bool IsFileError(Exception ex) => ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException;
    static string PathLabel(string? path) { try { return Path.GetFileName(path) ?? "文件"; } catch (ArgumentException) { return "文件"; } }
    sealed class RenameEntry(string source, string destination)
    {
        public string Source { get; } = source;
        public string Destination { get; } = destination;
        public string Current { get; set; } = source;
        public string? Temporary { get; set; }
        public bool Finalized { get; set; }
    }
}
