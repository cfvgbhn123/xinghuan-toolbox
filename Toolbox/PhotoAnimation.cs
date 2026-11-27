using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace OrbitToolbox;

/// <summary>Keeps one GIF decoder open and returns detached frames on demand.</summary>
internal sealed class PhotoAnimation : IDisposable
{
    const long MaximumFileBytes = 256L * 1024 * 1024;
    const long MaximumPixels = 64_000_000;
    const int MaximumDataBlocks = 2_000_000;
    readonly object gate = new();
    FileStream? stream;
    Image? image;
    readonly int[] delays;
    readonly bool timeDimension;

    public int FrameCount { get; }
    public int Width { get; }
    public int Height { get; }
    /// <summary>Repeat count from the GIF loop extension; zero means repeat indefinitely when the extension exists.</summary>
    public int LoopCount { get; }
    public bool HasLoopExtension { get; }
    /// <summary>Total playback passes: zero is infinite; a GIF with no loop extension plays once.</summary>
    public int TotalLoops => !HasLoopExtension ? 1 : LoopCount == 0 ? 0 : LoopCount + 1;

    public PhotoAnimation(string path)
    {
        try
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > MaximumFileBytes) throw new InvalidDataException("GIF 文件超过 256 MB，无法播放。");
            (HasLoopExtension, LoopCount) = ReadLoopExtension(stream);
            stream.Position = 0;
            image = Image.FromStream(stream, true, false);
            if (image.RawFormat.Guid != ImageFormat.Gif.Guid) throw new InvalidDataException("该文件不是 GIF 图片。");
            Width = image.Width; Height = image.Height;
            if (Width < 1 || Height < 1 || Width > 32768 || Height > 32768 || (long)Width * Height > MaximumPixels)
                throw new InvalidDataException("GIF 超过 6400 万像素或单边超过 32768 像素，无法播放。");
            timeDimension = image.FrameDimensionsList.Contains(FrameDimension.Time.Guid);
            FrameCount = timeDimension ? image.GetFrameCount(FrameDimension.Time) : 1;
            if (FrameCount < 1 || FrameCount > 100_000) throw new InvalidDataException("GIF 帧数无效或超过 10 万帧。");
            delays = new int[FrameCount];
            var delayData = PropertyBytes(image, 0x5100);
            for (int i = 0; i < delays.Length; i++)
            {
                uint ticks = delayData != null && delayData.Length / 4 > i ? BitConverter.ToUInt32(delayData, i * 4) : 10;
                // Zero-duration frames need a useful display time. Other delays use GIF hundredths of a second.
                delays[i] = ticks == 0 ? 100 : (int)Math.Clamp((long)ticks * 10, 20, int.MaxValue);
            }
        }
        catch
        {
            image?.Dispose(); image = null; stream?.Dispose(); stream = null;
            throw;
        }
    }

    // GDI+ can synthesize PropertyTagLoopCount even when the file has no loop extension.
    // Walk the GIF structure so a signature inside a palette, comment or compressed pixels
    // cannot turn a single-play GIF into an indefinitely repeating one.
    static (bool HasExtension, int Count) ReadLoopExtension(Stream source)
    {
        try
        {
            Span<byte> header = stackalloc byte[13];
            source.ReadExactly(header);
            if (!header[..6].SequenceEqual("GIF87a"u8) && !header[..6].SequenceEqual("GIF89a"u8))
                throw new InvalidDataException("该文件不是 GIF 图片。");
            SkipColorTable(source, header[10]);
            Span<byte> scratch = stackalloc byte[255];
            bool hasExtension = false;
            int count = 0, budget = MaximumDataBlocks;
            while (true)
            {
                ConsumeBlock(ref budget);
                switch (ReadByte(source))
                {
                    case 0x3B: return (hasExtension, count); // Trailer.
                    case 0x2C: // Image descriptor, optional local palette, LZW code size and data.
                        source.ReadExactly(scratch[..9]);
                        SkipColorTable(source, scratch[8]);
                        ReadByte(source);
                        ReadSubBlocks(source, scratch, false, ref budget, ref hasExtension, ref count);
                        break;
                    case 0x21:
                        int label = ReadByte(source);
                        bool isLoopApplication = false;
                        if (label == 0xFF)
                        {
                            int size = ReadByte(source);
                            if (size == 0) throw new InvalidDataException("GIF 应用扩展无效。");
                            source.ReadExactly(scratch[..size]);
                            isLoopApplication = size == 11 &&
                                (scratch[..size].SequenceEqual("NETSCAPE2.0"u8) || scratch[..size].SequenceEqual("ANIMEXTS1.0"u8));
                        }
                        ReadSubBlocks(source, scratch, isLoopApplication, ref budget, ref hasExtension, ref count);
                        break;
                    default: throw new InvalidDataException("GIF 数据块无效，无法播放。");
                }
            }
        }
        catch (EndOfStreamException ex)
        {
            throw new InvalidDataException("GIF 文件不完整，无法播放。", ex);
        }
    }

    static void ReadSubBlocks(Stream source, Span<byte> scratch, bool inspectLoop, ref int budget, ref bool hasExtension, ref int count)
    {
        while (true)
        {
            ConsumeBlock(ref budget);
            int size = ReadByte(source);
            if (size == 0) return;
            if (!inspectLoop) { SkipBytes(source, size); continue; }
            source.ReadExactly(scratch[..size]);
            if (!hasExtension && size == 3 && scratch[0] == 1)
            {
                hasExtension = true;
                count = scratch[1] | scratch[2] << 8;
            }
        }
    }

    static void SkipColorTable(Stream source, byte flags)
    {
        if ((flags & 0x80) != 0) SkipBytes(source, 3 * (2 << (flags & 7)));
    }

    static void SkipBytes(Stream source, int count)
    {
        if (count > source.Length - source.Position) throw new EndOfStreamException();
        source.Position += count;
    }

    static int ReadByte(Stream source)
    {
        int value = source.ReadByte();
        if (value < 0) throw new EndOfStreamException();
        return value;
    }

    static void ConsumeBlock(ref int budget)
    {
        if (--budget < 0) throw new InvalidDataException("GIF 数据块过多，无法播放。");
    }

    public int DelayMs(int frame)
    {
        if (frame < 0 || frame >= FrameCount) throw new ArgumentOutOfRangeException(nameof(frame), "动画帧编号超出范围。");
        return delays[frame];
    }

    public Bitmap ReadFrame(int frame)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(image == null, this);
            if (frame < 0 || frame >= FrameCount) throw new ArgumentOutOfRangeException(nameof(frame), "动画帧编号超出范围。");
            if (timeDimension) image.SelectActiveFrame(FrameDimension.Time, frame);
            var bitmap = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
            try
            {
                if (image.HorizontalResolution is > 0 and < 65536 && image.VerticalResolution is > 0 and < 65536)
                    bitmap.SetResolution(image.HorizontalResolution, image.VerticalResolution);
                using var graphics = Graphics.FromImage(bitmap);
                graphics.CompositingMode = CompositingMode.SourceCopy;
                graphics.DrawImage(image, new Rectangle(0, 0, Width, Height), 0, 0, Width, Height, GraphicsUnit.Pixel);
                return bitmap;
            }
            catch { bitmap.Dispose(); throw; }
        }
    }

    static byte[]? PropertyBytes(Image source, int property)
    {
        try { return source.GetPropertyItem(property)?.Value; }
        catch (ArgumentException) { return null; }
        catch (System.Runtime.InteropServices.ExternalException) { return null; }
    }

    public void Dispose()
    {
        lock (gate)
        {
            image?.Dispose(); image = null;
            stream?.Dispose(); stream = null;
        }
    }
}
