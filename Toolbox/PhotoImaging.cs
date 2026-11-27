using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Text;

namespace OrbitToolbox;

internal sealed class PhotoMetadata
{
    public string Name { get; init; } = "";
    public int Width { get; init; }
    public int Height { get; init; }
    public long Length { get; init; }
    public DateTime LastWriteTime { get; init; }
    public string Format { get; init; } = "";
    public int FrameCount { get; init; } = 1;
    public string Details { get; init; } = "";
}

internal static class PhotoImaging
{
    public static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff", ".ico", ".webp", ".heic", ".heif", ".avif" };
    const long MaximumPixels = 64_000_000;
    const long MaximumFileBytes = 256L * 1024 * 1024;

    public static Bitmap Load(string path, int frame = 0)
    {
        if (PhotoWindowsCodec.Handles(path)) return PhotoWindowsCodec.Load(path, frame);
        using var stream = Open(path);
        using var source = Image.FromStream(stream, true, false);
        var dimension = FrameDimensionFor(source);
        int count = source.GetFrameCount(dimension);
        if (frame < 0 || frame >= count) throw new ArgumentOutOfRangeException(nameof(frame), "图片页码超出范围。");
        if (count > 1) source.SelectActiveFrame(dimension, frame);
        ValidateDimensions(source);
        int orientation = Orientation(source);
        var result = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppPArgb);
        try
        {
            if (source.HorizontalResolution is > 0 and < 65536 && source.VerticalResolution is > 0 and < 65536)
                result.SetResolution(source.HorizontalResolution, source.VerticalResolution);
            using (var graphics = Graphics.FromImage(result))
            {
                graphics.CompositingMode = CompositingMode.SourceCopy;
                graphics.DrawImage(source, new Rectangle(0, 0, result.Width, result.Height), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel);
            }
            ApplyOrientation(result, orientation);
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    public static Bitmap Thumbnail(string path, Size size)
    {
        if (PhotoWindowsCodec.Handles(path)) return PhotoWindowsCodec.Load(path, 0, size);
        if (size.Width < 1 || size.Height < 1 || size.Width > 2048 || size.Height > 2048)
            throw new ArgumentOutOfRangeException(nameof(size), "缩略图尺寸须在 1–2048 像素之间。");
        using var stream = Open(path);
        using var source = Image.FromStream(stream, true, false);
        ValidateDimensions(source);
        int orientation = Orientation(source);
        bool swap = orientation is >= 5 and <= 8;
        int orientedWidth = swap ? source.Height : source.Width, orientedHeight = swap ? source.Width : source.Height;
        double scale = Math.Min(1d, Math.Min((double)size.Width / orientedWidth, (double)size.Height / orientedHeight));
        int width = Math.Max(1, (int)Math.Round(source.Width * scale)), height = Math.Max(1, (int)Math.Round(source.Height * scale));
        // Rotate the small rendered bitmap, avoiding another full-size copy of a camera image.
        using var reduced = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        using (var graphics = Graphics.FromImage(reduced))
        {
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using var attributes = new ImageAttributes();
            attributes.SetWrapMode(WrapMode.TileFlipXY);
            graphics.DrawImage(source, new Rectangle(0, 0, width, height), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attributes);
        }
        ApplyOrientation(reduced, orientation);
        var result = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
        try
        {
            using var graphics = Graphics.FromImage(result);
            graphics.Clear(Ui.Card);
            graphics.DrawImageUnscaled(reduced, (size.Width - reduced.Width) / 2, (size.Height - reduced.Height) / 2);
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    public static PhotoMetadata ReadMetadata(string path, int frame = 0)
    {
        if (PhotoWindowsCodec.Handles(path)) return PhotoWindowsCodec.ReadMetadata(path, frame);
        using var stream = Open(path);
        using var source = Image.FromStream(stream, true, false);
        var dimension = FrameDimensionFor(source);
        int frameCount = source.GetFrameCount(dimension);
        if (frame < 0 || frame >= frameCount) throw new ArgumentOutOfRangeException(nameof(frame), "图片页码超出范围。");
        if (frameCount > 1) source.SelectActiveFrame(dimension, frame);
        var info = new FileInfo(path);
        int orientation = Orientation(source);
        bool swap = orientation is >= 5 and <= 8;
        int width = swap ? source.Height : source.Width, height = swap ? source.Width : source.Height;
        string format = FormatName(source.RawFormat, path);
        var lines = new List<string>
        {
            info.Name, $"{width:N0} × {height:N0} 像素 · {format} · {FormatBytes(info.Length)}",
            $"修改：{info.LastWriteTime:yyyy-MM-dd HH:mm:ss}"
        };
        if (frameCount > 1) lines.Add($"{(source.RawFormat.Guid == ImageFormat.Gif.Guid ? "动画帧数" : "图片页数")}：{frameCount}");
        string make = TextProperty(source, 0x010F), model = TextProperty(source, 0x0110);
        string camera = model.StartsWith(make, StringComparison.OrdinalIgnoreCase) ? model : (make + " " + model).Trim();
        Add(lines, "相机", camera);
        Add(lines, "镜头", TextProperty(source, 0xA434));
        string taken = TextProperty(source, 0x9003);
        if (taken.Length == 0) taken = TextProperty(source, 0x0132);
        if (DateTime.TryParseExact(taken, "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) taken = date.ToString("yyyy-MM-dd HH:mm:ss");
        Add(lines, "拍摄", taken);
        var exposure = new List<string>();
        double? seconds = NumberProperty(source, 0x829A);
        if (seconds is > 0) exposure.Add(seconds < 1 ? $"1/{Math.Round(1d / seconds.Value):0} 秒" : $"{seconds:0.###} 秒");
        double? aperture = NumberProperty(source, 0x829D);
        if (aperture is > 0) exposure.Add($"f/{aperture:0.#}");
        double? iso = NumberProperty(source, 0x8827);
        if (iso is > 0) exposure.Add($"ISO {iso:0}");
        double? focal = NumberProperty(source, 0x920A);
        if (focal is > 0) exposure.Add($"{focal:0.#} mm");
        if (exposure.Count > 0) lines.Add(string.Join(" · ", exposure));
        if (orientation is >= 2 and <= 8) lines.Add("方向：已按 EXIF 自动校正");
        return new PhotoMetadata { Name = info.Name, Width = width, Height = height, Length = info.Length,
            LastWriteTime = info.LastWriteTime, Format = format, FrameCount = frameCount, Details = string.Join(Environment.NewLine, lines) };
    }

    static FileStream Open(string path)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length <= MaximumFileBytes) return stream;
        stream.Dispose();
        throw new InvalidDataException("图片文件超过 256 MB，无法在当前查看器中安全解码。");
    }

    static void ValidateDimensions(Image image)
    {
        if (image.Width < 1 || image.Height < 1 || image.Width > 32768 || image.Height > 32768 || (long)image.Width * image.Height > MaximumPixels)
            throw new InvalidDataException("图片超过 6400 万像素或单边超过 32768 像素，无法在当前查看器中安全解码。");
    }

    static FrameDimension FrameDimensionFor(Image image)
    {
        var dimensions = image.FrameDimensionsList;
        if (dimensions.Contains(FrameDimension.Time.Guid)) return FrameDimension.Time;
        if (dimensions.Contains(FrameDimension.Page.Guid)) return FrameDimension.Page;
        return dimensions.Length > 0 ? new FrameDimension(dimensions[0]) : FrameDimension.Page;
    }

    static int Orientation(Image image) => (int)(NumberProperty(image, 0x0112) ?? 1);
    internal static void ApplyOrientation(Bitmap image, int orientation)
    {
        var transform = orientation switch
        {
            2 => RotateFlipType.RotateNoneFlipX, 3 => RotateFlipType.Rotate180FlipNone,
            4 => RotateFlipType.Rotate180FlipX, 5 => RotateFlipType.Rotate90FlipX,
            6 => RotateFlipType.Rotate90FlipNone, 7 => RotateFlipType.Rotate270FlipX,
            8 => RotateFlipType.Rotate270FlipNone, _ => RotateFlipType.RotateNoneFlipNone
        };
        if (transform != RotateFlipType.RotateNoneFlipNone) image.RotateFlip(transform);
    }

    static PropertyItem? Property(Image image, int id)
    {
        try { return image.GetPropertyItem(id); }
        catch (ArgumentException) { return null; }
        catch (System.Runtime.InteropServices.ExternalException) { return null; }
    }

    static string TextProperty(Image image, int id)
    {
        var property = Property(image, id);
        if (property?.Value is not { Length: > 0 } value) return "";
        return Encoding.UTF8.GetString(value, 0, Math.Min(value.Length, 2048)).Trim('\0', ' ', '\r', '\n');
    }

    static double? NumberProperty(Image image, int id)
    {
        var property = Property(image, id);
        if (property?.Value is not { Length: > 0 } value) return null;
        return property.Type switch
        {
            1 => value[0],
            3 when value.Length >= 2 => BitConverter.ToUInt16(value),
            4 when value.Length >= 4 => BitConverter.ToUInt32(value),
            5 when value.Length >= 8 && BitConverter.ToUInt32(value, 4) != 0 => (double)BitConverter.ToUInt32(value, 0) / BitConverter.ToUInt32(value, 4),
            9 when value.Length >= 4 => BitConverter.ToInt32(value),
            10 when value.Length >= 8 && BitConverter.ToInt32(value, 4) != 0 => (double)BitConverter.ToInt32(value, 0) / BitConverter.ToInt32(value, 4),
            _ => null
        };
    }

    static string FormatName(ImageFormat format, string path)
    {
        if (format.Guid == ImageFormat.Jpeg.Guid) return "JPEG";
        if (format.Guid == ImageFormat.Png.Guid) return "PNG";
        if (format.Guid == ImageFormat.Gif.Guid) return "GIF";
        if (format.Guid == ImageFormat.Tiff.Guid) return "TIFF";
        if (format.Guid == ImageFormat.Bmp.Guid) return "BMP";
        if (format.Guid == ImageFormat.Icon.Guid) return "ICO";
        return Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
    }

    static string FormatBytes(long bytes) => bytes >= 1024 * 1024 ? $"{bytes / 1024d / 1024d:0.##} MB" : $"{bytes / 1024d:0.#} KB";
    static void Add(List<string> lines, string title, string value) { if (value.Length > 0) lines.Add(title + "：" + value); }
}
