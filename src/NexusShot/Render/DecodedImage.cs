using System.Runtime.InteropServices;

namespace NexusShot.Render;

/// <summary>
/// Decoded pixels with no device attached: premultiplied BGRA, top-down.
///
/// The buffer is unmanaged and freed on <see cref="Dispose"/>. A full-screen capture is tens of
/// megabytes, which as a <c>byte[]</c> lands on the large object heap: the GC then holds that
/// address space long after the pixels are dead, so a tray app that has taken one screenshot never
/// gives the memory back. Freed native memory returns to the OS.
///
/// Owned by exactly one holder at a time; consumers read through <see cref="Span"/>.
/// </summary>
public sealed class DecodedImage : IDisposable
{
    private IntPtr _buffer;

    /// <summary>Frees an adopted buffer; null for one this class allocated.</summary>
    private readonly Action? _release;

    public int Width { get; }
    public int Height { get; }
    public int Stride => Width * 4;
    public int ByteLength => Stride * Height;

    private DecodedImage(IntPtr buffer, int width, int height, Action? release = null)
    {
        _buffer = buffer;
        _release = release;
        Width = width;
        Height = height;
    }

    /// <summary>Allocates an uninitialised buffer for a decoder to write into.</summary>
    public static DecodedImage Allocate(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);

        var length = (long)width * height * 4;
        if (length > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(width), "The pixel buffer exceeds the supported size.");
        return new DecodedImage(Marshal.AllocHGlobal((nint)length), width, height);
    }

    /// <summary>Takes over a buffer someone else allocated, so a desktop's worth of pixels is not copied
    /// to change owner. <paramref name="release"/> frees it, from any thread.</summary>
    public static DecodedImage Adopt(IntPtr buffer, int width, int height, Action release) =>
        new(buffer, width, height, release);

    /// <summary>Copies existing pixels in. For callers that already hold a buffer they do not own.</summary>
    public static DecodedImage CopyFrom(ReadOnlySpan<byte> pixels, int width, int height)
    {
        var image = Allocate(width, height);
        try
        {
            pixels[..image.ByteLength].CopyTo(image.Span);
            return image;
        }
        catch { image.Dispose(); throw; }
    }

    /// <summary>The pixels. Valid only while this instance is alive.</summary>
    public unsafe Span<byte> Span
    {
        get
        {
            ObjectDisposedException.ThrowIf(_buffer == IntPtr.Zero, this);
            return new Span<byte>((void*)_buffer, ByteLength);
        }
    }

    /// <summary>The raw pointer, for interop that writes or reads directly.</summary>
    public IntPtr Pointer
    {
        get
        {
            ObjectDisposedException.ThrowIf(_buffer == IntPtr.Zero, this);
            return _buffer;
        }
    }

    /// <summary>A crop, as a new independently owned image. The origin is pinned inside the source
    /// before the size is clamped, so a selection rounded a pixel past the edge narrows to the last
    /// row and column rather than inverting.</summary>
    public DecodedImage Crop(int x, int y, int width, int height)
    {
        x = Math.Clamp(x, 0, Math.Max(0, Width - 1));
        y = Math.Clamp(y, 0, Math.Max(0, Height - 1));
        width = Math.Clamp(width, 1, Width - x);
        height = Math.Clamp(height, 1, Height - y);

        var crop = Allocate(width, height);
        var source = Span;
        var destination = crop.Span;
        for (var row = 0; row < height; row++)
        {
            source.Slice((y + row) * Stride + x * 4, width * 4)
                .CopyTo(destination.Slice(row * crop.Stride, width * 4));
        }
        return crop;
    }

    /// <summary>Clears every pixel outside <paramref name="outline"/> to transparent, for a freeform
    /// capture. Premultiplied, so transparent is all zeros.</summary>
    public void KeepInside(IReadOnlyList<Core.Point> outline)
    {
        var pixels = Span;
        var cleared = 0;
        foreach (var (y, start, end) in Core.Polygon.InsideRuns(outline, Width, Height))
        {
            pixels[(cleared * 4)..((y * Width + start) * 4)].Clear();
            cleared = y * Width + end;
        }
        pixels[(cleared * 4)..].Clear();
    }

    /// <summary>The colour of one pixel, or null outside the image. Alpha is dropped: this reads a
    /// desktop snapshot, which is opaque, so the premultiplied bytes are the straight colour.</summary>
    public Core.Rgba? OpaquePixelAt(int x, int y)
    {
        if (x < 0 || y < 0 || x >= Width || y >= Height) return null;
        var pixel = Span.Slice(y * Stride + x * 4, 4);
        return new Core.Rgba(pixel[2], pixel[1], pixel[0]);
    }

    public void Dispose()
    {
        var buffer = Interlocked.Exchange(ref _buffer, IntPtr.Zero);
        if (buffer != IntPtr.Zero)
        {
            if (_release is null) Marshal.FreeHGlobal(buffer);
            else _release();
        }
        GC.SuppressFinalize(this);
    }

    /// <summary>A missed Dispose must not leak the process's largest allocation.</summary>
    ~DecodedImage() => Dispose();
}
