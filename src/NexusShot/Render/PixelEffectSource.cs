using NexusShot.Core;

namespace NexusShot.Render;

/// <summary>
/// Blur and pixelate, rendered on the GPU.
///
/// The whole image is run through the effect once per brush size and kept as a brush, so a stroke costs
/// what a painted one does. Running the effect per stroke re-blurred the image for each, every frame.
/// </summary>
public sealed class PixelEffectSource(ImageSurface image, D2DResources resources) : IPixelEffectSource, IDisposable
{
    /// <summary>Each holds a copy of the image in video memory, and dragging the size control asks for a
    /// new one per step.</summary>
    private const int MaxBrushes = 4;

    private readonly LruCache<(EditorTool Tool, double Radius), IComObject<ID2D1BitmapBrush>> _brushes = new(MaxBrushes);

    public IComObject<ID2D1BitmapBrush> Brush(IComObject<ID2D1DeviceContext> context, Annotation annotation)
    {
        var key = (annotation.Tool, annotation.BrushRadius);
        if (_brushes.TryGetValue(key, out var cached)) return cached;

        // A context of its own: the caller's is mid-frame, with layers open on its target.
        using var device = context.GetDevice()!;
        using var own = device.CreateDeviceContext();
        using var rendered = Render(own, annotation);
        using var bitmap = new ComObject<ID2D1Bitmap>(rendered.Object, releaseOnDispose: false);
        var brush = resources.ImageBrush(bitmap);
        if (_brushes.Add(key, brush, out var evicted)) evicted.Dispose();
        return brush;
    }

    private IComObject<ID2D1Bitmap1> Render(IComObject<ID2D1DeviceContext> context, Annotation annotation)
    {
        var bitmap = context.CreateBitmap<ID2D1Bitmap1>(
            new D2D_SIZE_U { width = (uint)image.Width, height = (uint)image.Height },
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
        if (annotation.Tool == EditorTool.Pixelate) DrawPixelated(context, annotation.BrushRadius);
        else DrawBlurred(context, annotation.BrushRadius);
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

    /// <summary>Pixelate: shrink with nearest-neighbour, then blow it back up the same way.</summary>
    private void DrawPixelated(IComObject<ID2D1DeviceContext> context, double radius)
    {
        using var downscale = context.CreateEffect(Constants.CLSID_D2D1Scale)!;
        using var upscale = context.CreateEffect(Constants.CLSID_D2D1Scale)!;
        var cell = (float)Math.Max(4, radius / 2);

        downscale.SetInput(image.Bitmap.AsImage());
        SetScale(downscale, 1f / cell);
        upscale.SetInput(downscale);
        SetScale(upscale, cell);
        using var output = upscale.GetOutput();
        context.DrawImage(output);

        static void SetScale(IComObject<ID2D1Effect> effect, float factor)
        {
            effect.SetValue((uint)D2D1_SCALE_PROP.D2D1_SCALE_PROP_SCALE, new D2D_VECTOR_2F(factor, factor));

            // The property is typed as its enum, not a raw uint: D2D validates the variant type and
            // rejects a plain integer with E_INVALIDARG.
            effect.SetValue(
                (uint)D2D1_SCALE_PROP.D2D1_SCALE_PROP_INTERPOLATION_MODE,
                D2D1_SCALE_INTERPOLATION_MODE.D2D1_SCALE_INTERPOLATION_MODE_NEAREST_NEIGHBOR);
        }
    }

    public void Dispose()
    {
        foreach (var brush in _brushes.Values) brush.Dispose();
        _brushes.Clear();
    }
}
