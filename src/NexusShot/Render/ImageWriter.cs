using System.Numerics;
using NexusShot.Core;

namespace NexusShot.Render;

/// <summary>
/// Image encoding, via WIC. Shared by the exporter and the capture path so there is exactly one
/// place that knows how a NexusShot file is written.
/// </summary>
public static class ImageWriter
{
    private const float JpegQuality = 0.95f;

    /// <summary>Writes premultiplied BGRA pixels, top-down.</summary>
    public static void Write(string path, DecodedImage image, ImageFormat format = ImageFormat.Png) =>
        Write(path, image.Pointer, image.Width, image.Height, image.Stride, format);

    /// <summary>Writes from a raw buffer, for a caller that already holds one - the exporter reads
    /// back from a mapped GPU bitmap, whose rows the driver may pad beyond width * 4. JPEG and BMP
    /// carry no alpha, so they are written as 24-bit; the images they open from are opaque.</summary>
    public static void Write(string path, IntPtr premultipliedBgra, int width, int height, int stride, ImageFormat format)
    {
        using var bitmap = WicImagingFactory.CreateBitmapFromMemory(
            (uint)width,
            (uint)height,
            Constants.GUID_WICPixelFormat32bppPBGRA,
            (uint)stride,
            (uint)(stride * height),
            premultipliedBgra);

        var (container, pixelFormat) = format switch
        {
            ImageFormat.Jpeg => (Constants.GUID_ContainerFormatJpeg, Constants.GUID_WICPixelFormat24bppBGR),
            ImageFormat.Bmp => (Constants.GUID_ContainerFormatBmp, Constants.GUID_WICPixelFormat24bppBGR),
            // Smaller and faster to encode; only a freeform capture has alpha to keep.
            _ when IsOpaque(premultipliedBgra, width, height, stride) =>
                (Constants.GUID_ContainerFormatPng, Constants.GUID_WICPixelFormat24bppBGR),
            _ => (Constants.GUID_ContainerFormatPng, Constants.GUID_WICPixelFormat32bppPBGRA),
        };

        using var converter = WicImagingFactory.CreateFormatConverter();
        converter.Object.Initialize(
            bitmap.Object,
            pixelFormat,
            WICBitmapDitherType.WICBitmapDitherTypeNone,
            null!,
            0,
            WICBitmapPaletteType.WICBitmapPaletteTypeCustom).ThrowOnError();

        using var file = File.Create(path);
        using var stream = new ManagedIStream(file);
        using var encoder = WicImagingFactory.CreateEncoder(container);
        encoder.Initialize(stream, WICBitmapEncoderCacheOption.WICBitmapEncoderNoCache);

        using var frame = encoder.CreateNewFrame();
        // WIC's default JPEG quality rings visibly around text, and every re-save compounds it.
        if (format == ImageFormat.Jpeg) frame.Bag.Write([new("ImageQuality", (object)JpegQuality)]);
        frame.Initialize();
        frame.SetSize((uint)width, (uint)height);
        frame.SetPixelFormat(pixelFormat);
        frame.WriteSource(converter);
        frame.Commit();
        encoder.Commit();
    }

    /// <summary>Whether every pixel's alpha is 255.</summary>
    internal static unsafe bool IsOpaque(IntPtr bgra, int width, int height, int stride)
    {
        const uint alpha = 0xFF000000;
        var mask = new Vector<uint>(alpha);
        for (var y = 0; y < height; y++)
        {
            var row = new ReadOnlySpan<uint>((byte*)bgra + (long)y * stride, width);
            var x = 0;
            for (; x <= row.Length - Vector<uint>.Count; x += Vector<uint>.Count)
                if (!Vector.EqualsAll(new Vector<uint>(row[x..]) & mask, mask)) return false;
            for (; x < row.Length; x++)
                if ((row[x] & alpha) != alpha) return false;
        }
        return true;
    }
}
