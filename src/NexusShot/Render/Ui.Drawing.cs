using NexusShot.Core;

namespace NexusShot.Render;

/// <summary>Shapes, clips, layers, text and icons.</summary>
public sealed partial class Ui
{
    public void FillRect(Rect rect, Rgba color) =>
        _target.FillRectangle(AnnotationRenderer.ToRect(rect), resources.Brush(color));

    /// <summary>A fill for a colour that will not recur: the brush is reused, not cached.</summary>
    public void FillRectScratch(Rect rect, Rgba color) =>
        _target.FillRectangle(AnnotationRenderer.ToRect(rect), resources.ScratchBrush(color));

    /// <summary>Fills a rectangle with a two-stop gradient running between two of its points.</summary>
    public void FillRectGradient(Rect rect, Rgba from, Rgba to, Point start, Point end) =>
        _target.FillRectangle(AnnotationRenderer.ToRect(rect), resources.GradientBrush(from, to, start, end));

    /// <summary>A rounded rectangle filled with a two-stop gradient, for rails that must keep their
    /// round ends.</summary>
    public void FillRoundedGradient(Rect rect, float radius, Rgba from, Rgba to, Point start, Point end) =>
        _target.FillRoundedRectangle(Rounded(rect, radius), resources.GradientBrush(from, to, start, end));

    /// <summary>A checkerboard under a rounded rectangle, for showing a colour's transparency.</summary>
    public void FillChecker(Rect rect, float radius) =>
        _target.FillRoundedRectangle(Rounded(rect, radius), resources.Checker((float)S(4)));

    /// <summary>Fills with the stage's dot grid, printed on <paramref name="pitch"/>-pixel centres.</summary>
    public void FillDots(Rect rect, Rgba dot, float pitch) =>
        _target.FillRectangle(AnnotationRenderer.ToRect(rect), resources.DotGrid(dot, pitch));

    public void FillRounded(Rect rect, float radius, Rgba color) =>
        _target.FillRoundedRectangle(Rounded(rect, radius), resources.Brush(color));

    /// <summary>The stroke sits inside the rectangle - a CSS inset border - so a bordered control is
    /// exactly as big as an unbordered one.</summary>
    public void StrokeRounded(Rect rect, float radius, Rgba color, float thickness = 1) =>
        _target.DrawRoundedRectangle(
            Rounded(rect.Deflate(thickness / 2), Math.Max(0, radius - thickness / 2)), resources.Brush(color), thickness);

    public void FillCircle(Point center, float radius, Rgba color) =>
        _target.FillEllipse(Ellipse(center, radius), resources.Brush(color));

    public void StrokeCircle(Point center, float radius, Rgba color, float thickness = 1) =>
        _target.DrawEllipse(Ellipse(center, radius), resources.Brush(color), thickness);

    public void Line(Point a, Point b, Rgba color, float thickness = 1) =>
        _target.DrawLine(
            AnnotationRenderer.ToPoint(a), AnnotationRenderer.ToPoint(b),
            resources.Brush(color), thickness, resources.RoundStroke);

    /// <summary>
    /// A soft drop shadow: a solid core, gradient edges and radial corners, falling from the colour
    /// half the blur inside the shape to nothing half outside it, as a blur spreads both ways.
    ///
    /// Gradients rather than stacked translucent rings: a ring's share of a faint shadow rounds to
    /// one 8-bit step or none, so rings quantise into visible bands. A gradient is one smooth ramp,
    /// and needs no effect graph or intermediate surface - which a window that resizes every frame
    /// cannot afford to keep reallocating. Edges land on whole pixels, or the pieces seam.
    /// </summary>
    public void Shadow(Rect rect, float radius, double blur, double offsetY, Rgba color)
    {
        var half = Math.Round(blur / 2);
        var shifted = new Rect(rect.X, rect.Y + offsetY, rect.Width, rect.Height);
        var outer = Rect.FromEdges(Math.Round(shifted.X - half), Math.Round(shifted.Y - half),
            Math.Round(shifted.Right + half), Math.Round(shifted.Bottom + half));
        var core = outer.Deflate(half * 2);
        var clear = color.WithAlpha(0);
        var reach = outer.X < core.X ? core.X - outer.X : 1;

        if (!core.IsEmpty) FillRect(core, color);

        FillRectGradient(new Rect(core.X, outer.Y, core.Width, core.Y - outer.Y), color, clear,
            new Point(core.X, core.Y), new Point(core.X, outer.Y));
        FillRectGradient(new Rect(core.X, core.Bottom, core.Width, outer.Bottom - core.Bottom), color, clear,
            new Point(core.X, core.Bottom), new Point(core.X, outer.Bottom));
        FillRectGradient(new Rect(outer.X, core.Y, core.X - outer.X, core.Height), color, clear,
            new Point(core.X, core.Y), new Point(outer.X, core.Y));
        FillRectGradient(new Rect(core.Right, core.Y, outer.Right - core.Right, core.Height), color, clear,
            new Point(core.Right, core.Y), new Point(outer.Right, core.Y));

        Corner(new Rect(outer.X, outer.Y, reach, reach), new Point(core.X, core.Y));
        Corner(new Rect(core.Right, outer.Y, reach, reach), new Point(core.Right, core.Y));
        Corner(new Rect(outer.X, core.Bottom, reach, reach), new Point(core.X, core.Bottom));
        Corner(new Rect(core.Right, core.Bottom, reach, reach), new Point(core.Right, core.Bottom));

        void Corner(Rect square, Point centre) =>
            _target.FillRectangle(AnnotationRenderer.ToRect(square), resources.RadialBrush(color, clear, centre, reach));
    }

    /// <summary>The two-layer float shadow every pill, popover and sheet shares.</summary>
    public void FloatShadow(Rect rect, float radius)
    {
        Shadow(rect, radius, S(22), S(10), Theme.Shadow);
        Shadow(rect, radius, S(5), S(2), Theme.Shadow.WithAlpha((byte)(Theme.Shadow.A / 2)));
    }

    /// <summary>
    /// Confines drawing to a rectangle. The pointer is clipped too: a widget scrolled out of view must
    /// not still be clickable where it used to be.
    /// </summary>
    public void PushClip(Rect bounds)
    {
        _clips.Push(bounds);
        _target.Object.PushAxisAlignedClip(
            AnnotationRenderer.ToRect(bounds), D2D1_ANTIALIAS_MODE.D2D1_ANTIALIAS_MODE_ALIASED);
    }

    public void PopClip()
    {
        if (_clips.Count == 0) return;
        _clips.Pop();
        _target.Object.PopAxisAlignedClip();
    }

    private readonly Stack<Rect> _clips = new();

    /// <summary>True when <paramref name="point"/> is inside every active clip. Walked by hand: this
    /// runs per widget per frame, and the LINQ form allocates.</summary>
    private bool Visible(Point point)
    {
        foreach (var clip in _clips) if (!clip.Contains(point)) return false;
        return true;
    }

    /// <summary>A bitmap drawn into <paramref name="destination"/>, clipped to a rounded
    /// <paramref name="bounds"/>: the rounded rectangle is filled with the bitmap as its brush. A layer
    /// per tile cost the software target an offscreen surface and a mask pass on every frame.</summary>
    public void DrawBitmapRounded(IComObject<ID2D1Bitmap> bitmap, Rect bounds, float radius, Rect destination)
    {
        using var brush = resources.ImageBrush(bitmap);
        var size = bitmap.Object.GetSize();
        brush.Object.SetTransform(
            D2D_MATRIX_3X2_F.Scale((float)(destination.Width / size.width), (float)(destination.Height / size.height))
            * D2D_MATRIX_3X2_F.Translation((float)destination.X, (float)destination.Y));
        _target.Object.FillRoundedRectangle(Rounded(bounds, radius), brush.Object);
    }

    /// <summary>
    /// Clips everything drawn until <see cref="PopLayer"/> to a rounded rectangle, in the
    /// target's current transform - so the editor can round the capture and everything painted on it
    /// in image space. A layer rather than per-draw geometry, because an annotation is many draws.
    /// </summary>
    public void PushRoundedLayer(Rect bounds, float radius)
    {
        using var mask = resources.Factory.CreateRoundedRectangleGeometry(Rounded(bounds, radius));
        PushMaskLayer(mask.Object, bounds);
    }

    /// <summary>Clips to a closed outline until <see cref="PopLayer"/>, as
    /// <see cref="PushRoundedLayer"/> clips to a rounded rectangle.</summary>
    public void PushPathLayer(IReadOnlyList<Point> outline, Rect bounds)
    {
        using var mask = resources.CreatePath(outline, closed: true);
        PushMaskLayer(mask.Object, bounds);
    }

    private void PushMaskLayer(object mask, Rect bounds)
    {
        using var context = _target.AsDeviceContext();
        if (context is null) return;

        // An AddRef'd raw pointer, as the AOT-generated layer struct wants; released after the pop.
        var maskPointer = ComObject.GetOrCreateComInstance(mask);
        context.PushLayer(new D2D1_LAYER_PARAMETERS1
        {
            contentBounds = AnnotationRenderer.ToRect(bounds),
            geometricMask = maskPointer,
            maskAntialiasMode = D2D1_ANTIALIAS_MODE.D2D1_ANTIALIAS_MODE_PER_PRIMITIVE,
            maskTransform = D2D_MATRIX_3X2_F.Identity(),
            opacity = 1,
            layerOptions = D2D1_LAYER_OPTIONS1.D2D1_LAYER_OPTIONS1_NONE,
        });
        _layerMasks.Push(maskPointer);
    }

    public void PopLayer()
    {
        if (_layerMasks.Count == 0) return;
        using var context = _target.AsDeviceContext();
        context?.PopLayer();
        var maskPointer = _layerMasks.Pop();
        if (maskPointer != 0) System.Runtime.InteropServices.Marshal.Release(maskPointer);
    }

    private readonly Stack<nint> _layerMasks = new();

    // ============================  TEXT & ICONS  ============================

    public string Family(Face face) => face switch
    {
        Face.Display => resources.Family(Metrics.DisplayFamily, Metrics.FontFallback),
        Face.Mono => resources.Family(Metrics.MonoFamily, Metrics.MonoFallback),
        _ => resources.Family(Metrics.FontFamily, Metrics.FontFallback),
    };

    /// <summary>Text in a box, with alignment. Returns nothing: chrome text is never hit-tested.</summary>
    public void Text(
        string text, Rect bounds, Rgba color, double size = Metrics.FontMd,
        Weight weight = Weight.Regular, TextAlign align = TextAlign.Left, bool middle = true,
        Face face = Face.Text, bool wrap = false)
    {
        if (string.IsNullOrEmpty(text)) return;

        var format = resources.TextFormat(
            Family(face), (float)size, (DWRITE_FONT_WEIGHT)weight, italic: false,
            alignment: align switch
            {
                TextAlign.Center => DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_CENTER,
                TextAlign.Right => DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_TRAILING,
                _ => DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_LEADING,
            },
            paragraphAlignment: middle
                ? DWRITE_PARAGRAPH_ALIGNMENT.DWRITE_PARAGRAPH_ALIGNMENT_CENTER
                : DWRITE_PARAGRAPH_ALIGNMENT.DWRITE_PARAGRAPH_ALIGNMENT_NEAR,
            wordWrapping: wrap
                ? DWRITE_WORD_WRAPPING.DWRITE_WORD_WRAPPING_WRAP
                : DWRITE_WORD_WRAPPING.DWRITE_WORD_WRAPPING_NO_WRAP);

        ID2D1RenderTargetExtensions.DrawText(
            _target, text, format, AnnotationRenderer.ToRect(bounds), resources.Brush(color),
            D2D1_DRAW_TEXT_OPTIONS.D2D1_DRAW_TEXT_OPTIONS_CLIP);
    }

    /// <summary>Text that is cut to fit with an ellipsis rather than clipped mid-glyph.</summary>
    public void TextFit(
        string text, Rect bounds, Rgba color, double size = Metrics.FontMd,
        Weight weight = Weight.Regular, Face face = Face.Text, TextAlign align = TextAlign.Left) =>
        Text(Ellipsize(text, bounds.Width, size, weight, face), bounds, color, size, weight, align, face: face);

    /// <summary>The longest prefix of <paramref name="text"/> that fits with an ellipsis. Measured,
    /// not estimated from a character count, so the cut lands at the edge.</summary>
    public string Ellipsize(string text, double width, double size, Weight weight = Weight.Regular, Face face = Face.Text)
    {
        if (MeasureText(text, size, weight, face) <= width) return text;

        var low = 0;
        var high = text.Length;
        while (low < high)
        {
            var mid = (low + high + 1) / 2;
            if (MeasureText(text[..mid] + "…", size, weight, face) <= width) low = mid;
            else high = mid - 1;
        }
        return low == 0 ? "…" : text[..low].TrimEnd() + "…";
    }

    public double MeasureText(string text, double size, Weight weight = Weight.Regular, Face face = Face.Text) =>
        resources.MeasureText(text, Family(face), (float)size, (DWRITE_FONT_WEIGHT)weight);

    /// <summary>An icon centred in <paramref name="bounds"/> at <paramref name="size"/> pixels across.
    /// The geometry is built once on the icon's own grid and scaled here by a transform, so a stroke
    /// keeps the grid's proportion at every size, exactly as an SVG does.</summary>
    public void Icon(Icon icon, Rect bounds, Rgba color, double size)
    {
        var (stroke, fill) = resources.IconGeometry(icon);
        var k = (float)(size / icon.Grid);
        var x = (float)(bounds.Center.X - size / 2);
        var y = (float)(bounds.Center.Y - size / 2);

        _target.Object.GetTransform(out var previous);
        _target.Object.SetTransform(
            D2D_MATRIX_3X2_F.Scale(k, k) * D2D_MATRIX_3X2_F.Translation(x, y) * previous);

        if (fill is not null)
            _target.Object.FillGeometry(fill.Object,
                resources.Brush(color.WithAlpha((byte)(color.A * icon.FillOpacity))).Object, null!);
        _target.Object.DrawGeometry(stroke.Object, resources.Brush(color).Object,
            (float)icon.StrokeWidth, resources.RoundStroke.Object);

        _target.Object.SetTransform(previous);
    }

    private static D2D1_ROUNDED_RECT Rounded(Rect rect, float radius) => new()
    {
        rect = AnnotationRenderer.ToRect(rect),
        radiusX = radius,
        radiusY = radius,
    };

    private static D2D1_ELLIPSE Ellipse(Point center, float radius) => new()
    {
        point = AnnotationRenderer.ToPoint(center),
        radiusX = radius,
        radiusY = radius,
    };
}
