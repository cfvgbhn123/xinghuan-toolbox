using System.Text.Json;

namespace OrbitToolbox;

/// <summary>Local browsing preferences and ratings. Original picture files are never modified.</summary>
internal sealed class PhotoLibrary
{
    readonly object gate = new();
    readonly string path;
    readonly Dictionary<string, PhotoMark> marks = new(StringComparer.OrdinalIgnoreCase);
    public string LastFolder { get; set; } = "";
    public int ThumbnailSize { get; set; } = 144;
    public int SortIndex { get; set; }
    public bool SortDescending { get; set; }
    public List<string> FavoriteFolders { get; } = [];

    public PhotoLibrary(string dataFolder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataFolder);
        path = Path.Combine(Path.GetFullPath(dataFolder), "photo-library.json");
        var state = Read(path) ?? Read(path + ".bak");
        if (state == null) return;
        LastFolder = Normalize(state.LastFolder);
        ThumbnailSize = Math.Clamp(state.ThumbnailSize, 80, 256);
        SortIndex = Math.Clamp(state.SortIndex, 0, 5);
        SortDescending = state.SortDescending;
        FavoriteFolders.AddRange((state.FavoriteFolders ?? []).Select(Normalize).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase));
        foreach (var pair in state.Marks ?? [])
        {
            string key = Normalize(pair.Key);
            if (key.Length == 0 || pair.Value == null) continue;
            marks[key] = new() { Rating = Math.Clamp(pair.Value.Rating, 0, 5), Tagged = pair.Value.Tagged };
        }
    }

    public int GetRating(string file)
    {
        lock (gate) return marks.TryGetValue(Normalize(file), out var mark) ? mark.Rating : 0;
    }

    public bool IsTagged(string file)
    {
        lock (gate) return marks.TryGetValue(Normalize(file), out var mark) && mark.Tagged;
    }

    public void SetRating(IEnumerable<string> files, int rating)
    {
        UpdateMarks(files, mark => mark.Rating = Math.Clamp(rating, 0, 5));
    }

    public void SetTagged(IEnumerable<string> files, bool tagged)
    {
        UpdateMarks(files, mark => mark.Tagged = tagged);
    }

    void UpdateMarks(IEnumerable<string> files, Action<PhotoMark> update)
    {
        ArgumentNullException.ThrowIfNull(files);
        lock (gate)
        {
            var keys = files.Select(Normalize).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var previous = keys.Select(key => (Key: key, Mark: marks.TryGetValue(key, out var mark)
                ? new PhotoMark { Rating = mark.Rating, Tagged = mark.Tagged } : null)).ToArray();
            try
            {
                foreach (string key in keys)
                {
                    if (!marks.TryGetValue(key, out var mark)) marks[key] = mark = new();
                    update(mark);
                    if (mark.Rating == 0 && !mark.Tagged) marks.Remove(key);
                }
                Save();
            }
            catch
            {
                // A failed save must not change the ratings seen by filters or the next operation.
                foreach (var item in previous)
                    if (item.Mark == null) marks.Remove(item.Key); else marks[item.Key] = item.Mark;
                throw;
            }
        }
    }

    public void RenameMetadata(string oldPath, string newPath) => RenameMetadata([(oldPath, newPath)]);

    public void RenameMetadata(IEnumerable<(string Source, string Destination)> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        lock (gate)
        {
            var plan = changes.Select(change => (Source: Normalize(change.Source), Destination: Normalize(change.Destination)))
                .Where(change => change.Source.Length > 0 && change.Destination.Length > 0).ToArray();
            if (plan.Length == 0) return;
            // Snapshot every source before altering keys: swaps and longer cycles must retain
            // the rating that belonged to each file, including an explicitly unmarked source.
            var snapshot = plan.Select(change => (change.Destination, Mark: marks.TryGetValue(change.Source, out var mark)
                ? new PhotoMark { Rating = mark.Rating, Tagged = mark.Tagged } : null)).ToArray();
            foreach (var change in plan) { marks.Remove(change.Source); marks.Remove(change.Destination); }
            foreach (var change in snapshot) if (change.Mark != null) marks[change.Destination] = change.Mark;
            Save();
        }
    }

    public void Save()
    {
        lock (gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var state = new PhotoLibraryState
            {
                LastFolder = Normalize(LastFolder), ThumbnailSize = Math.Clamp(ThumbnailSize, 80, 256),
                SortIndex = Math.Clamp(SortIndex, 0, 5), SortDescending = SortDescending,
                FavoriteFolders = FavoriteFolders.Select(Normalize).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                Marks = new Dictionary<string, PhotoMark>(marks, StringComparer.OrdinalIgnoreCase)
            };
            // The original remains readable until a complete flushed replacement is ready.
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                {
                    JsonSerializer.Serialize(stream, state, new JsonSerializerOptions { WriteIndented = true });
                    stream.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temporary, path, path + ".bak", true);
                else File.Move(temporary, path);
            }
            finally
            {
                // This path was generated by this save; never remove the library or its backup.
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    static PhotoLibraryState? Read(string file)
    {
        try
        {
            if (!File.Exists(file) || new FileInfo(file).Length > 16 * 1024 * 1024) return null;
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            return JsonSerializer.Deserialize<PhotoLibraryState>(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { return null; }
    }

    static string Normalize(string? file)
    {
        if (string.IsNullOrWhiteSpace(file)) return "";
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(file)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return ""; }
    }

    sealed class PhotoLibraryState
    {
        public PhotoLibraryState() { }
        public string? LastFolder { get; set; }
        public int ThumbnailSize { get; set; } = 144;
        public int SortIndex { get; set; }
        public bool SortDescending { get; set; }
        public List<string>? FavoriteFolders { get; set; }
        public Dictionary<string, PhotoMark>? Marks { get; set; }
    }

    sealed class PhotoMark
    {
        public PhotoMark() { }
        public int Rating { get; set; }
        public bool Tagged { get; set; }
    }
}
