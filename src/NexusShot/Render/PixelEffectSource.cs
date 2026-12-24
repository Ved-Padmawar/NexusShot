using NexusShot.Core;

namespace NexusShot.Render;

/// <summary>
/// Blur and pixelate, as brushes the size of the image, so a stroke costs what a painted one does.
///
/// Blur runs the whole image through the GPU effect once per brush size: running it per stroke re-blurred
/// the image for each, every frame. Pixelate is a <see cref="Mosaic"/>, recoloured when what is hidden changes.
/// </summary>
public sealed class PixelEffectSource(ImageSurface image, D2DResources resources) : IPixelEffectSource, IDisposable
{
    /// <summary>A blur holds a copy of the image in video memory, and dragging the size control asks for a
    /// new one per step.</summary>
    private const int MaxBrushes = 4;

    private readonly LruCache<double, IComObject<ID2D1BitmapBrush>> _blurs = new(MaxBrushes);
    private readonly LruCache<double, MosaicBrush> _mosaics = new(MaxBrushes);

    /// <summary>A mosaic and its bitmap, one pixel per cell.</summary>
    private sealed record MosaicBrush(Mosaic Mosaic, IComObject<ID2D1Bitmap> Bitmap, IComObject<ID2D1BitmapBrush> Brush) : IDisposable
    {
        public void Dispose()
        {
            Brush.Dispose();
            Bitmap.Dispose();
        }
    }

    public IComObject<ID2D1BitmapBrush> Brush(
        IComObject<ID2D1DeviceContext> context, Annotation annotation, IReadOnlyList<Annotation> all) =>
        annotation.Tool == EditorTool.Pixelate
            ? Pixelated(context, Mosaic.CellSize(annotation.BrushRadius), all)
            : Blurred(context, annotation.BrushRadius);

    private IComObject<ID2D1BitmapBrush> Blurred(IComObject<ID2D1DeviceContext> context, double radius)
    {
        if (_blurs.TryGetValue(radius, out var cached)) return cached;

        using var rendered = Render(context, image.Width, image.Height, own => DrawBlurred(own, radius));
        using var bitmap = new ComObject<ID2D1Bitmap>(rendered.Object, releaseOnDispose: false);
        var brush = resources.ImageBrush(bitmap);
        if (_blurs.Add(radius, brush, out var evicted)) evicted.Dispose();
        return brush;
    }

    private unsafe IComObject<ID2D1BitmapBrush> Pixelated(
        IComObject<ID2D1DeviceContext> context, double cell, IReadOnlyList<Annotation> all)
    {
        if (!_mosaics.TryGetValue(cell, out var mosaic))
        {
            mosaic = CreateMosaic(context, cell);
            if (_mosaics.Add(cell, mosaic, out var evicted)) evicted.Dispose();
        }

        if (!mosaic.Mosaic.Update(all)) return mosaic.Brush;
        fixed (uint* colors = mosaic.Mosaic.Colors)
            mosaic.Bitmap.Object.CopyFromMemory(0, (nint)colors, (uint)mosaic.Mosaic.Columns * 4).ThrowOnError();
        return mosaic.Brush;
    }

    /// <summary>Nearest-neighbour reads the one pixel at a cell's centre: a smoother filter would mix in its
    /// neighbours, and so what they hide.</summary>
    private MosaicBrush CreateMosaic(IComObject<ID2D1DeviceContext> context, double cell)
    {
        var (columns, rows) = Mosaic.GridSize(image.Width, image.Height, cell);

        using var rendered = Render(context, columns, rows, own => own.DrawBitmap(image.Bitmap, 1f,
            D2D1_BITMAP_INTERPOLATION_MODE.D2D1_BITMAP_INTERPOLATION_MODE_NEAREST_NEIGHBOR,
            new D2D_RECT_F(0, 0, (float)(image.Width / cell), (float)(image.Height / cell))));
        using var view = new ComObject<ID2D1Bitmap>(rendered.Object, releaseOnDispose: false);
        using var pixels = new ImageSurface { Bitmap = view, Width = columns, Height = rows }.Read(context);

        var bitmap = ImageSurface.Upload(pixels, context).Bitmap;
        var brush = resources.ImageBrush(bitmap);
        brush.Object.SetInterpolationMode(D2D1_BITMAP_INTERPOLATION_MODE.D2D1_BITMAP_INTERPOLATION_MODE_NEAREST_NEIGHBOR);
        brush.Object.SetTransform(D2D_MATRIX_3X2_F.Scale((float)cell, (float)cell));
        var source = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(pixels.Span).ToArray();
        return new MosaicBrush(new Mosaic(source, image.Width, image.Height, cell), bitmap, brush);
    }

    /// <summary>Draws into a new bitmap, on a context of its own: the caller's is mid-frame, with layers
    /// open on its target.</summary>
    private static IComObject<ID2D1Bitmap1> Render(
        IComObject<ID2D1DeviceContext> caller, int width, int height, Action<IComObject<ID2D1DeviceContext>> draw)
    {
        using var device = caller.GetDevice()!;
        using var context = device.CreateDeviceContext();
        var bitmap = context.CreateBitmap<ID2D1Bitmap1>(
            new D2D_SIZE_U { width = (uint)width, height = (uint)height },
            new D2D1_BITMAP_PROPERTIES1
            {
                pixelFormat = new D2D1_PIXEL_FORMAT
                {
                    format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
                    alphaMode = D2D1_ALPHA_MODE.D2D1_ALPHA_MODE_PREMULTIPLIED,
                },
                dpiX = 96,
                dpiY = 96,
                bitmapOptions = D2D1_BITMAP_OPTIONS.D2D1_BITMAP_OPTIONS_TARGET,
            });

        context.Object.SetTarget(bitmap.Object);
        context.BeginDraw();
        context.Clear(new D3DCOLORVALUE(0, 0, 0, 0));
        draw(context);
        context.EndDraw();
        context.Object.SetTarget(null);
        return bitmap;
    }

    /// <summary>Gaussian blur. The radius tracks the brush size, so a bigger brush obscures more
    /// aggressively.</summary>
    private void DrawBlurred(IComObject<ID2D1DeviceContext> context, double radius)
    {
        using var blur = context.CreateEffect(Constants.CLSID_D2D1GaussianBlur)!;
        blur.SetInput(image.Bitmap.AsImage());
        blur.SetValue(
            (uint)D2D1_GAUSSIANBLUR_PROP.D2D1_GAUSSIANBLUR_PROP_STANDARD_DEVIATION,
            (float)Math.Max(2, radius / 2));
        using var output = blur.GetOutput();
        context.DrawImage(output);
    }

    public void Dispose()
    {
        foreach (var brush in _blurs.Values) brush.Dispose();
        foreach (var mosaic in _mosaics.Values) mosaic.Dispose();
        _blurs.Clear();
        _mosaics.Clear();
    }
}
