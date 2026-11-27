using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace OrbitToolbox;

// WIC discovers the codecs already registered in Windows. No codec is downloaded or installed.
internal static class PhotoWindowsCodec
{
    static readonly Guid FactoryClass = new("cacaf262-9370-4615-a13b-9f5539da4c0a");
    static readonly Guid PremultipliedBgra = new("6fddc324-4e03-4bfe-b185-3d77768dc910");
    public static bool Handles(string path) => Path.GetExtension(path).ToLowerInvariant() is ".webp" or ".heic" or ".heif" or ".avif";

    public static Bitmap Load(string path, int frameIndex = 0, Size? thumbnail = null)
    {
        using var image = new Decoder(path, frameIndex);
        ValidateSize(image.Width, image.Height);
        IWICFormatConverter? converter = null;
        IWICBitmapScaler? scaler = null;
        Bitmap? bitmap = null;
        try
        {
            uint width = image.Width, height = image.Height;
            IWICBitmapSource source = (IWICBitmapSource)image.Frame;
            int orientation = image.Orientation;
            if (thumbnail is { } bounds)
            {
                if (bounds.Width is < 1 or > 2048 || bounds.Height is < 1 or > 2048) throw new ArgumentOutOfRangeException(nameof(thumbnail));
                bool swap = orientation is >= 5 and <= 8;
                double scale = Math.Min(1d, Math.Min(bounds.Width / (double)(swap ? height : width), bounds.Height / (double)(swap ? width : height)));
                width = Math.Max(1, (uint)Math.Round(width * scale)); height = Math.Max(1, (uint)Math.Round(height * scale));
                Check(image.Factory.CreateBitmapScaler(out scaler), path);
                Check(scaler.Initialize(source, width, height, 2), path);
                source = (IWICBitmapSource)scaler;
            }
            Check(image.Factory.CreateFormatConverter(out converter), path);
            var pixelFormat = PremultipliedBgra;
            Check(converter.Initialize(source, ref pixelFormat, 0, IntPtr.Zero, 0, 0), path);
            bitmap = new Bitmap(checked((int)width), checked((int)height), PixelFormat.Format32bppPArgb);
            var bits = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            try
            {
                Check(converter.CopyPixels(IntPtr.Zero, checked((uint)bits.Stride), checked((uint)(bits.Stride * bitmap.Height)), bits.Scan0), path);
            }
            finally { bitmap.UnlockBits(bits); }
            PhotoImaging.ApplyOrientation(bitmap, orientation);
            if (thumbnail is { } size)
            {
                var result = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
                try
                {
                    using var graphics = Graphics.FromImage(result); graphics.Clear(Ui.Card);
                    graphics.DrawImageUnscaled(bitmap, (size.Width - bitmap.Width) / 2, (size.Height - bitmap.Height) / 2);
                    return result;
                }
                catch { result.Dispose(); throw; }
            }
            var detached = bitmap; bitmap = null; return detached;
        }
        catch (COMException ex) { throw DecodeError(path, ex.HResult, ex); }
        finally { bitmap?.Dispose(); Release(converter); Release(scaler); }
    }

    public static PhotoMetadata ReadMetadata(string path, int frameIndex = 0)
    {
        using var image = new Decoder(path, frameIndex);
        var info = new FileInfo(path);
        bool swap = image.Orientation is >= 5 and <= 8;
        int width = checked((int)(swap ? image.Height : image.Width)), height = checked((int)(swap ? image.Width : image.Height));
        string format = ContainerName(image.ContainerFormat, path);
        string details = $"{info.Name}\n{width:N0} × {height:N0} 像素 · {format} · {info.Length / 1024d / 1024d:0.##} MB\n修改：{info.LastWriteTime:yyyy-MM-dd HH:mm:ss}\nWindows 图片解码器";
        if (image.FrameCount > 1) details += $"\n图片帧数：{image.FrameCount}";
        if (swap || image.Orientation is >= 2 and <= 4) details += "\n方向：已按 EXIF 自动校正";
        return new() { Name = info.Name, Width = width, Height = height, Length = info.Length, LastWriteTime = info.LastWriteTime,
            Format = format, FrameCount = checked((int)image.FrameCount), Details = details };
    }

    static void ValidateSize(uint width, uint height)
    {
        if (width == 0 || height == 0 || width > 32768 || height > 32768 || (long)width * height > 64_000_000)
            throw new InvalidDataException("图片超过 6400 万像素或单边超过 32768 像素，无法在当前查看器中安全解码。");
    }

    static void Check(int result, string path)
    {
        if (result < 0) throw DecodeError(path, result);
    }

    static IOException DecodeError(string path, int result, Exception? inner = null)
    {
        string format = Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
        bool missing = result is unchecked((int)0x88982F50) or unchecked((int)0x80040154);
        if (result is unchecked((int)0x88982F8B) or unchecked((int)0x88982F8A))
            return new IOException($"Windows 的 {format} 解码组件未能正常初始化（0x{result:X8}）。当前图片未能解码，请确认系统的对应图片扩展可用。", inner);
        return new IOException(missing
            ? $"Windows 未提供可用的 {format} 解码器。此格式需系统安装对应的图片扩展后才能查看。"
            : $"Windows 无法解码这张 {format} 图片，文件可能损坏或当前解码器不支持此编码（0x{result:X8}）。", inner);
    }

    static void Release(object? item) { if (item != null && Marshal.IsComObject(item)) Marshal.FinalReleaseComObject(item); }

    static string ContainerName(Guid format, string path) => format.ToString() switch
    {
        "1b7cfaf4-713f-473c-bbcd-6137425faeaf" => "PNG",
        "19e4a5aa-5662-4fc5-a0c0-1758028e1057" => "JPEG",
        "0af1d87e-fcfe-4188-bdeb-a7906471cbe3" => "BMP",
        "1f8a5601-7d4d-4cbd-9c82-1bc8d4eeb9a5" => "GIF",
        "163bcc30-e2e9-4f0b-961d-a3e9fdb788a3" => "TIFF",
        "a3a860c4-338f-4c17-919a-fba4b5628f21" => "ICO",
        "e094b0e2-67f2-45b3-b0ea-115337ca7cf3" => "WebP",
        "e1e62521-6787-405b-a339-500715b5763f" => Path.GetExtension(path).Equals(".avif", StringComparison.OrdinalIgnoreCase) ? "AVIF" : "HEIF",
        _ => Path.GetExtension(path).TrimStart('.').ToUpperInvariant()
    };

    sealed class Decoder : IDisposable
    {
        public IWICImagingFactory Factory { get; private set; } = null!;
        public IWICBitmapFrameDecode Frame { get; private set; } = null!;
        IWICBitmapDecoder? decoder;
        public uint Width { get; }
        public uint Height { get; }
        public uint FrameCount { get; }
        public Guid ContainerFormat { get; }
        public int Orientation { get; }
        public Decoder(string path, int frameIndex)
        {
            var info = new FileInfo(path);
            if (!info.Exists) throw new FileNotFoundException("图片文件不存在。", path);
            if (info.Length > 256L * 1024 * 1024) throw new InvalidDataException("图片文件超过 256 MB，无法在当前查看器中安全解码。");
            try
            {
                Factory = (IWICImagingFactory)Activator.CreateInstance(Type.GetTypeFromCLSID(FactoryClass, true)!)!;
                Check(Factory.CreateDecoderFromFilename(Path.GetFullPath(path), IntPtr.Zero, 0x80000000, 0, out decoder), path);
                Check(decoder.GetContainerFormat(out Guid format), path); ContainerFormat = format;
                Check(decoder.GetFrameCount(out uint count), path);
                if (count == 0 || count > int.MaxValue) throw new InvalidDataException("图片包含无效的帧数。");
                FrameCount = count;
                if (frameIndex < 0 || frameIndex >= count) throw new ArgumentOutOfRangeException(nameof(frameIndex), "图片页码超出范围。");
                Check(decoder.GetFrame((uint)frameIndex, out var frame), path); Frame = frame;
                Check(Frame.GetSize(out uint width, out uint height), path); Width = width; Height = height;
                ValidateSize(width, height); Orientation = ReadOrientation(Frame);
            }
            catch (COMException ex) { Dispose(); throw DecodeError(path, ex.HResult, ex); }
            catch { Dispose(); throw; }
        }
        public void Dispose() { Release(Frame); Release(decoder); Release(Factory); Frame = null!; decoder = null; Factory = null!; }
    }

    static int ReadOrientation(IWICBitmapFrameDecode frame)
    {
        IWICMetadataQueryReader? reader = null;
        try
        {
            if (frame.GetMetadataQueryReader(out reader) < 0 || reader == null) return 1;
            foreach (string query in new[] { "/app1/ifd/{ushort=274}", "/ifd/{ushort=274}" })
            {
                var value = new PropVariant();
                try
                {
                    if (reader.GetMetadataByName(query, out value) < 0) continue;
                    uint orientation = value.Type == 18 ? value.UShort : value.Type == 19 ? value.UInt : 0;
                    if (orientation is >= 1 and <= 8) return (int)orientation;
                }
                finally { PropVariantClear(ref value); }
            }
        }
        catch (COMException) { }
        finally { Release(reader); }
        return 1;
    }

    [DllImport("ole32.dll")] static extern int PropVariantClear(ref PropVariant value);
    [StructLayout(LayoutKind.Explicit, Size = 24)] struct PropVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public ushort UShort;
        [FieldOffset(8)] public uint UInt;
    }

    // The declarations preserve native vtable order, including the unused intervening slots.
    [ComImport, Guid("ec5ec8a9-c395-4314-9c77-54d7a935ff70"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWICImagingFactory
    {
        [PreserveSig] int CreateDecoderFromFilename([MarshalAs(UnmanagedType.LPWStr)] string file, IntPtr vendor, uint access, uint cache, out IWICBitmapDecoder decoder);
        void CreateDecoderFromStream(); void CreateDecoderFromFileHandle(); void CreateComponentInfo(); void CreateDecoder(); void CreateEncoder(); void CreatePalette();
        [PreserveSig] int CreateFormatConverter(out IWICFormatConverter converter);
        [PreserveSig] int CreateBitmapScaler(out IWICBitmapScaler scaler);
    }
    [ComImport, Guid("9edde9e7-8dee-47ea-99df-e6faf2ed44bf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWICBitmapDecoder
    {
        void QueryCapability(); void Initialize();
        [PreserveSig] int GetContainerFormat(out Guid format);
        void GetDecoderInfo(); void CopyPalette(); void GetMetadataQueryReader(); void GetPreview(); void GetColorContexts(); void GetThumbnail();
        [PreserveSig] int GetFrameCount(out uint count);
        [PreserveSig] int GetFrame(uint index, out IWICBitmapFrameDecode frame);
    }
    [ComImport, Guid("00000120-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWICBitmapSource
    {
        [PreserveSig] int GetSize(out uint width, out uint height);
        [PreserveSig] int GetPixelFormat(out Guid format);
        [PreserveSig] int GetResolution(out double x, out double y);
        [PreserveSig] int CopyPalette(IntPtr palette);
        [PreserveSig] int CopyPixels(IntPtr rectangle, uint stride, uint bufferSize, IntPtr buffer);
    }
    [ComImport, Guid("3b16811b-6a43-4ec9-a813-3d930c13b940"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWICBitmapFrameDecode
    {
        [PreserveSig] int GetSize(out uint width, out uint height);
        void GetPixelFormat(); void GetResolution(); void CopyPalette(); void CopyPixels();
        [PreserveSig] int GetMetadataQueryReader(out IWICMetadataQueryReader reader);
    }
    [ComImport, Guid("00000301-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWICFormatConverter
    {
        void GetSize(); void GetPixelFormat(); void GetResolution(); void CopyPalette();
        [PreserveSig] int CopyPixels(IntPtr rectangle, uint stride, uint bufferSize, IntPtr buffer);
        [PreserveSig] int Initialize(IWICBitmapSource source, ref Guid format, uint dither, IntPtr palette, double alphaThreshold, uint paletteType);
    }
    [ComImport, Guid("00000302-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWICBitmapScaler
    {
        void GetSize(); void GetPixelFormat(); void GetResolution(); void CopyPalette(); void CopyPixels();
        [PreserveSig] int Initialize(IWICBitmapSource source, uint width, uint height, uint interpolation);
    }
    [ComImport, Guid("30989668-e1c9-4597-b395-458eedb808df"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWICMetadataQueryReader
    {
        void GetContainerFormat(); void GetLocation();
        [PreserveSig] int GetMetadataByName([MarshalAs(UnmanagedType.LPWStr)] string query, out PropVariant value);
    }
}
