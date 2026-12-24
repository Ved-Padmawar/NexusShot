using NexusShot.Core;

namespace NexusShot.Render;

/// <summary>
/// Draws a document's annotations, in image-pixel space, onto any Direct2D target. Every frame draws
/// current state and nothing else, so a drag costs the same whether the pointer is still or fast.
///
/// The caller sets the world transform, so the exporter draws with the identity transform and
/// produces exactly what the screen shows.
/// </summary>
public sealed class AnnotationRenderer(D2DResources resources) : IDisposable
{
    /// <summary>
    /// A freehand stroke's geometry: its centreline, or its footprint once the eraser has been at it.
    /// <see cref="Realized"/> is that geometry already tessellated for <see cref="Scale"/>, which is
    /// most of what drawing one costs.
    /// </summary>
    private sealed class CachedStroke(Annotation source, IComObject<ID2D1PathGeometry> geometry) : IDisposable
    {
        public long Version { get; } = source.GeometryVersion;
        public long OutlineVersion { get; } = source.OutlineVersion;

        /// <summary>How much of <see cref="Annotation.Erasures"/> is already cut out.</summary>
        public int Masks { get; } = source.Erasures.Count;
        public int LastMaskPoints { get; } = source.Erasures.Count > 0 ? source.Erasures[^1].Points.Count : 0;

        public bool Erased => Masks > 0;
        public IComObject<ID2D1PathGeometry> Geometry { get; } = geometry;
        public float Scale { get; set; }
        public IComObject<ID2D1GeometryRealization>? Realized { get; set; }

        public void Dispose()
        {
            Realized?.Dispose();
            Geometry.Dispose();
        }
    }

    private readonly Dictionary<Guid, CachedStroke> _strokes = [];

    /// <summary>Draws every annotation in paint order. Adorners are the caller's business, so the
    /// exporter can reuse this without drawing selection handles into the file.</summary>
    /// <param name="skip">Omits one annotation, for when a live editor stands in for it on screen.</param>
    public void DrawAnnotations(
        IComObject<ID2D1RenderTarget> target,
        EditorDocument document,
        IPixelEffectSource? effects,
        Annotation? skip = null)
    {
        _realizationsLeft = RealizationsPerFrame;
        foreach (var annotation in document.Annotations)
        {
            if (ReferenceEquals(annotation, skip)) continue;
            DrawAnnotation(target, annotation, document, effects);
        }

        PruneStrokes(document);
    }

    /// <summary>The generation the cache was last pruned against; nothing can have been removed
    /// while it is unchanged, so the usual frame skips the scan entirely.</summary>
    private long _prunedGeneration = -1;

    /// <summary>Drops cached geometry for strokes no longer in the document.</summary>
    private void PruneStrokes(EditorDocument document)
    {
        if (_prunedGeneration == document.AnnotationGeneration) return;
        _prunedGeneration = document.AnnotationGeneration;

        if (_strokes.Count == 0) return;

        var live = new HashSet<Guid>(document.Annotations.Count);
        foreach (var annotation in document.Annotations) live.Add(annotation.Id);

        List<Guid>? dead = null;
        foreach (var id in _strokes.Keys) if (!live.Contains(id)) (dead ??= []).Add(id);
        if (dead is null) return;

        foreach (var id in dead)
            if (_strokes.Remove(id, out var cached)) cached.Dispose();
    }

    /// <summary>A line's stroke: round-capped, dashed when asked.</summary>
    private IComObject<ID2D1StrokeStyle> Stroke(Annotation annotation) =>
        annotation.Dashed ? resources.DashedStroke : resources.RoundStroke;

    /// <summary>An outline's stroke: D2D's default square corners unless dashed.</summary>
    private IComObject<ID2D1StrokeStyle>? Outline(Annotation annotation) =>
        annotation.Dashed ? resources.DashedStroke : null;

    public void DrawAnnotation(
        IComObject<ID2D1RenderTarget> target,
        Annotation annotation,
        EditorDocument document,
        IPixelEffectSource? effects)
    {
        var color = annotation.Color;

        switch (annotation.Tool)
        {
            case EditorTool.Rectangle:
                {
                    var bounds = AdornerGeometry.InsetForStroke(annotation.Bounds, annotation.StrokeThickness);
                    if (bounds.IsEmpty) break;
                    if (FillColor(annotation) is { } fill) target.FillRectangle(ToRect(bounds), resources.Brush(fill));
                    target.DrawRectangle(ToRect(bounds), resources.Brush(color), (float)annotation.StrokeThickness, Outline(annotation));
                    break;
                }

            case EditorTool.Ellipse:
                {
                    var bounds = AdornerGeometry.InsetForStroke(annotation.Bounds, annotation.StrokeThickness);
                    if (bounds.IsEmpty) break;
                    if (FillColor(annotation) is { } fill) target.FillEllipse(ToEllipse(bounds), resources.Brush(fill));
                    target.DrawEllipse(ToEllipse(bounds), resources.Brush(color), (float)annotation.StrokeThickness, Outline(annotation));
                    break;
                }

            case EditorTool.Line:
                target.DrawLine(
                    ToPoint(annotation.Start), ToPoint(annotation.End),
                    resources.Brush(color), (float)annotation.StrokeThickness, Stroke(annotation));
                break;

            case EditorTool.Arrow:
                target.DrawLine(
                    ToPoint(annotation.Start), ToPoint(ArrowGeometry.ShaftEnd(annotation)),
                    resources.Brush(color), (float)annotation.StrokeThickness, Stroke(annotation));
                FillPolygon(target, ArrowGeometry.Head(annotation), color);
                break;

            case EditorTool.Highlight:
                if (annotation.Bounds.IsEmpty) break;
                // A colour's own alpha lightens the highlighter further rather than being overridden.
                target.FillRectangle(ToRect(annotation.Bounds), resources.Brush(color.WithAlpha((byte)(color.A * 90 / 255))));
                break;

            case EditorTool.Redact:
                if (annotation.Bounds.IsEmpty) break;
                target.FillRectangle(ToRect(annotation.Bounds), resources.Brush(color.WithAlpha(255)));
                break;

            case EditorTool.Spotlight:
                // Matches the export: everything outside the region is dimmed.
                foreach (var band in AdornerGeometry.DimAround(
                    annotation.Bounds, document.ImageWidth, document.ImageHeight))
                    target.FillRectangle(ToRect(band), resources.Brush(Rgba.Black.WithAlpha(140)));
                break;

            case EditorTool.Pen:
            case EditorTool.Brush:
                DrawStroke(target, annotation, resources.Brush(color), PaintStrokeGeometry.Diameter(annotation.StrokeThickness));
                break;

            case EditorTool.Eraser:
                // The eraser lives in the strokes it masked; a live eraser drag is drawn as its cursor.
                break;

            case EditorTool.Blur:
            case EditorTool.Pixelate:
                DrawBrushEffect(target, annotation, document, effects);
                break;

            case EditorTool.Counter:
                DrawCounter(target, annotation, color);
                break;

            case EditorTool.Text:
                DrawText(target, annotation, color);
                break;

            case EditorTool.Select:
            case EditorTool.Crop:
                break;
        }
    }

    /// <summary>The interior colour of a filled shape, or null for an outline. Tinted is the outline's
    /// colour at a quarter strength, so the capture beneath stays readable.</summary>
    private static Rgba? FillColor(Annotation annotation) => annotation.Fill switch
    {
        ShapeFill.Tinted => annotation.Color.WithAlpha((byte)(annotation.Color.A / 4)),
        ShapeFill.Solid => annotation.Color,
        _ => null,
    };

    /// <summary>Strokes a freehand path with round caps and joins. A single sample is a round dab whose
    /// diameter is the thickness, matching <see cref="PaintStrokeGeometry"/>.</summary>
    private void DrawStroke(
        IComObject<ID2D1RenderTarget> target, Annotation annotation, IComObject<ID2D1Brush> brush, double diameter)
    {
        if (annotation.Points.Count == 0) return;
        if (annotation.Erasures.Count == 0 && IsDab(annotation.Points))
        {
            var radius = (float)(diameter / 2);
            target.FillEllipse(new D2D1_ELLIPSE { point = ToPoint(annotation.Points[0]), radiusX = radius, radiusY = radius }, brush);
            return;
        }

        if (StrokeOf(annotation) is not { } stroke) return;
        if (Realize(target, stroke, (float)diameter) is { } context) context.DrawGeometryRealization(stroke.Realized!.Object, brush.Object);
        else if (stroke.Erased) target.FillGeometry(stroke.Geometry, brush);
        else target.DrawGeometry(stroke.Geometry, brush, (float)diameter, resources.RoundStroke);
    }

    /// <summary>The stroke's geometry, rebuilt only when its shape changes. Widen and Combine are CPU
    /// work: rebuilding per frame made every hover pay for every erasure.</summary>
    private CachedStroke? StrokeOf(Annotation annotation)
    {
        _strokes.TryGetValue(annotation.Id, out var cached);
        if (cached?.Version == annotation.GeometryVersion) return cached;

        var geometry = annotation.Erasures.Count > 0
            ? ErasedStrokeGeometry(annotation, cached)
            : resources.CreatePath(annotation.Points, closed: false);
        cached?.Dispose();
        _strokes.Remove(annotation.Id);
        return geometry is null ? null : _strokes[annotation.Id] = new CachedStroke(annotation, geometry);
    }

    /// <summary>
    /// The context to draw the stroke's realization with, or null to draw its geometry directly. A stroke
    /// is realized on its second frame unchanged at one zoom: one still growing or moving, and an export's
    /// only frame, would pay for a tessellation nothing reuses.
    /// </summary>
    private ID2D1DeviceContext1? Realize(IComObject<ID2D1RenderTarget> target, CachedStroke stroke, float diameter)
    {
        target.Object.GetTransform(out var transform);
        var scale = transform._11;
        if (stroke.Scale != scale)
        {
            stroke.Scale = scale;
            stroke.Realized?.Dispose();
            stroke.Realized = null;
            return null;
        }

        if (target.Object is not ID2D1DeviceContext1 context) return null;
        if (stroke.Realized is null)
        {
            if (_realizationsLeft == 0) return null;
            _realizationsLeft--;
            var tolerance = FlatteningTolerance / scale;
            ID2D1GeometryRealization realized;
            if (stroke.Erased) context.CreateFilledGeometryRealization(stroke.Geometry.Object, tolerance, out realized).ThrowOnError();
            else context.CreateStrokedGeometryRealization(stroke.Geometry.Object, tolerance, diameter,
                resources.RoundStroke.Object, out realized).ThrowOnError();
            stroke.Realized = new ComObject<ID2D1GeometryRealization>(realized);
        }
        return context;
    }

    /// <summary>A zoom or undo leaves every stroke to realize at once, which held one frame for 100 ms
    /// with forty of them. The rest draw their geometry until their turn.</summary>
    private const int RealizationsPerFrame = 2;
    private int _realizationsLeft;

    /// <summary>Direct2D's own default, in device pixels.</summary>
    private const float FlatteningTolerance = 0.25f;

    /// <summary>
    /// The stroke's footprint with its erasures subtracted, as one geometry: Widen turns each centreline
    /// into its real round-capped region, and EXCLUDE punches the eraser out. The hole is part of the
    /// shape, so the GPU fills it in one pass.
    ///
    /// While the eraser drags, only what it added since <paramref name="previous"/> is cut.
    /// </summary>
    private IComObject<ID2D1PathGeometry>? ErasedStrokeGeometry(Annotation annotation, CachedStroke? previous)
    {
        var grown = previous is { Erased: true } && previous.OutlineVersion == annotation.OutlineVersion ? previous : null;
        var stroke = grown?.Geometry
            ?? FootprintGeometry(annotation.Points, PaintStrokeGeometry.Diameter(annotation.StrokeThickness));
        if (stroke is null) return null;

        var first = grown is null ? 0 : grown.Masks - 1;
        for (var i = first; i < annotation.Erasures.Count; i++)
        {
            var mask = annotation.Erasures[i];
            var done = grown is not null && i == first ? grown.LastMaskPoints : 0;
            if (done == mask.Points.Count) continue;

            // From the last point already cut, so the new segment joins the old ones.
            using var eraser = FootprintGeometry(mask.Points[Math.Max(0, done - 1)..], mask.Radius * 2);
            if (eraser is null) continue;

            var combined = resources.CreatePathGeometry();
            using (var sink = combined.Open())
            {
                stroke.AsGeometry().CombineWithGeometry(
                    eraser.AsGeometry(),
                    sink,
                    D2D1_COMBINE_MODE.D2D1_COMBINE_MODE_EXCLUDE);
                sink.Object.Close();
            }
            // The cached one is still the caller's to release.
            if (stroke != grown?.Geometry) stroke.Dispose();
            stroke = combined;
        }
        return stroke;
    }

    /// <summary>The round footprint a stroke or eraser pass actually painted. A dab must be a plain
    /// circle: Widen turns its zero-length centreline into *empty* geometry, which would make a
    /// tapped circle vanish under the smallest eraser touch.</summary>
    private IComObject<ID2D1PathGeometry>? FootprintGeometry(IReadOnlyList<Point> points, double thickness)
    {
        if (points.Count == 0) return null;
        if (points.Count == 1 || IsDab(points))
            return CirclePath(resources, points[0], PaintStrokeGeometry.Radius(thickness));
        return WidenedPath(points, thickness);
    }

    /// <summary>A circle as a path geometry, so it can join the Combine chain like a widened
    /// stroke.</summary>
    private static IComObject<ID2D1PathGeometry> CirclePath(D2DResources resources, Point center, double radius)
    {
        var geometry = resources.CreatePathGeometry();
        using (var sink = geometry.Open())
        {
            // Arcs need the full sink, which this already is - Open just types it as the simplified one.
            var full = (ID2D1GeometrySink)sink.Object;
            var left = new D2D_POINT_2F((float)(center.X - radius), (float)center.Y);
            var right = new D2D_POINT_2F((float)(center.X + radius), (float)center.Y);
            var size = new D2D_SIZE_F((float)radius, (float)radius);

            var toRight = new D2D1_ARC_SEGMENT
            {
                point = right,
                size = size,
                sweepDirection = D2D1_SWEEP_DIRECTION.D2D1_SWEEP_DIRECTION_CLOCKWISE,
                arcSize = D2D1_ARC_SIZE.D2D1_ARC_SIZE_SMALL,
            };
            var toLeft = toRight with { point = left };

            full.BeginFigure(left, D2D1_FIGURE_BEGIN.D2D1_FIGURE_BEGIN_FILLED);
            full.AddArc(in toRight);
            full.AddArc(in toLeft);
            full.EndFigure(D2D1_FIGURE_END.D2D1_FIGURE_END_CLOSED);
            full.Close();
        }
        return geometry;
    }

    /// <summary>A polyline centreline widened into the closed region a round-capped stroke of
    /// <paramref name="thickness"/> would actually paint.</summary>
    private IComObject<ID2D1PathGeometry>? WidenedPath(IReadOnlyList<Point> points, double thickness)
    {
        if (points.Count == 0) return null;

        using var line = resources.CreatePath(points, closed: false);
        var widened = resources.CreatePathGeometry();
        using (var sink = widened.Open())
        {
            line.AsGeometry().Widen(
                sink,
                (float)Math.Max(1, thickness),
                resources.RoundStroke);
            sink.Object.Close();
        }
        return widened;
    }

    private void DrawBrushEffect(
        IComObject<ID2D1RenderTarget> target, Annotation annotation, EditorDocument document, IPixelEffectSource? effects)
    {
        // No effect source yet: a frosted placeholder until the pixels arrive.
        using var context = target.AsDeviceContext();
        IComObject<ID2D1Brush> brush = effects is null || context is null
            ? resources.Brush(Rgba.White.WithAlpha(70))
            : effects.Brush(context, annotation, document.Annotations);
        DrawStroke(target, annotation, brush, annotation.BrushRadius * 2);
    }

    private void DrawCounter(IComObject<ID2D1RenderTarget> target, Annotation annotation, Rgba color)
    {
        var diameter = annotation.CounterDiameter;
        var radius = (float)(diameter / 2);
        var center = ToPoint(annotation.Start);

        target.FillEllipse(new D2D1_ELLIPSE { point = center, radiusX = radius, radiusY = radius },
            resources.Brush(color));

        var label = annotation.CounterValue.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var format = resources.TextFormat(
            resources.Family(Metrics.FontFamily, Metrics.FontFallback), (float)(diameter * 0.45),
            DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_BOLD, italic: false,
            alignment: DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_CENTER,
            paragraphAlignment: DWRITE_PARAGRAPH_ALIGNMENT.DWRITE_PARAGRAPH_ALIGNMENT_CENTER);

        var box = new Rect(annotation.Start.X - diameter / 2, annotation.Start.Y - diameter / 2, diameter, diameter);
        ID2D1RenderTargetExtensions.DrawText(
            target, label, format, ToRect(box),
            resources.Brush(Palette.IsLight(color) ? Rgba.Black : Rgba.White));
    }

    /// <summary>Padding between the box's border and its text, so neither the glyphs nor the caret
    /// sit flush against the frame. Shared by drawing, editing and hit-testing, which must agree on
    /// the origin.</summary>
    private const double TextInset = 4;
    private const double TextInsetY = 3;

    private static Point TextOrigin(Rect bounds) => new(bounds.X + TextInset, bounds.Y + TextInsetY);

    /// <summary>Text wraps to the annotation's box, so the preview matches the editing box and
    /// the export.</summary>
    private void DrawText(IComObject<ID2D1RenderTarget> target, Annotation annotation, Rgba color)
    {
        if (string.IsNullOrEmpty(annotation.Text)) return;
        var bounds = annotation.Bounds;

        using var layout = TextLayout(annotation.Text, annotation.Format, annotation.Runs, bounds);
        target.DrawTextLayout(ToPoint(TextOrigin(bounds)), layout, resources.Brush(color));
    }

    /// <summary>The laid-out text for a box, formatted run by run. Takes the text and runs apart from
    /// the annotation so the inline editor lays out what has been typed rather than what was last
    /// committed - and so wraps exactly as the drawn and exported text does.</summary>
    private IComObject<IDWriteTextLayout> TextLayout(
        string text, TextFormat baseFormat, TextRun[] runs, Rect bounds)
    {
        var format = resources.TextFormat(
            resources.Family(Metrics.FontFamily, Metrics.FontFallback), FontSize(baseFormat.Size),
            DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_NORMAL,
            italic: false,
            alignment: DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_LEADING,
            paragraphAlignment: DWRITE_PARAGRAPH_ALIGNMENT.DWRITE_PARAGRAPH_ALIGNMENT_NEAR,
            wordWrapping: DWRITE_WORD_WRAPPING.DWRITE_WORD_WRAPPING_WRAP);

        var layout = resources.DWrite.CreateTextLayout(
            format,
            text,
            maxWidth: (float)Math.Max(10, bounds.Width - TextInset * 2),
            maxHeight: (float)Math.Max(10, bounds.Height - TextInsetY * 2));

        foreach (var (start, length, (spanStyle, spanSize)) in TextRuns.Spans(baseFormat, runs, text.Length))
        {
            var range = new DWRITE_TEXT_RANGE { startPosition = (uint)start, length = (uint)length };
            if (spanSize != baseFormat.Size) layout.Object.SetFontSize(FontSize(spanSize), range);
            if (spanStyle.HasFlag(TextStyle.Bold)) layout.Object.SetFontWeight(DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_BOLD, range);
            if (spanStyle.HasFlag(TextStyle.Italic)) layout.Object.SetFontStyle(DWRITE_FONT_STYLE.DWRITE_FONT_STYLE_ITALIC, range);
            if (spanStyle.HasFlag(TextStyle.Underline)) layout.Object.SetUnderline(true, range);
        }
        return layout;
    }

    private static float FontSize(double size) => (float)Math.Max(8, size);

    /// <summary>
    /// The box being typed into: the selection behind, the text, and the caret. Drawn in the same
    /// pass as the canvas, so there is no second painter to race.
    /// </summary>
    public void DrawTextEditor(
        IComObject<ID2D1RenderTarget> target, Annotation annotation, string text, TextFormat format, TextRun[] runs,
        int caret, int selectionStart, int selectionEnd, bool caretVisible,
        double adornerScale)
    {
        var bounds = annotation.Bounds;
        var color = annotation.Color;

        using var layout = TextLayout(text, format, runs, bounds);
        var origin = TextOrigin(bounds);

        if (selectionEnd > selectionStart)
            DrawSelection(target, layout, selectionStart, selectionEnd, origin, color.WithAlpha(90));

        if (text.Length > 0)
            target.DrawTextLayout(ToPoint(origin), layout, resources.Brush(color));

        if (!caretVisible) return;
        target.FillRectangle(
            ToRect(CaretRect(layout, caret, origin, adornerScale)), resources.Brush(color));
    }

    private unsafe void DrawSelection(
        IComObject<ID2D1RenderTarget> target, IComObject<IDWriteTextLayout> layout,
        int selectionStart, int selectionEnd, Point origin, Rgba selection)
    {
        var start = (uint)selectionStart;
        var length = (uint)(selectionEnd - selectionStart);

        // Asked for the count first: DirectWrite fills nothing and reports how many it needs.
        layout.Object.HitTestTextRange(
            start, length, (float)origin.X, (float)origin.Y, 0, 0, out var count);
        if (count == 0) return;

        var metrics = new DWRITE_HIT_TEST_METRICS[count];
        fixed (DWRITE_HIT_TEST_METRICS* buffer = metrics)
        {
            layout.Object.HitTestTextRange(
                start, length, (float)origin.X, (float)origin.Y,
                (nint)buffer, count, out count);
        }

        var brush = resources.Brush(selection);
        for (var i = 0; i < count; i++)
        {
            var m = metrics[i];
            target.FillRectangle(
                new D2D_RECT_F(m.left, m.top, m.left + m.width, m.top + m.height), brush);
        }
    }

    private static Rect CaretRect(
        IComObject<IDWriteTextLayout> layout, int position, Point origin, double adornerScale)
    {
        layout.Object.HitTestTextPosition(
            (uint)position, false, out var x, out var y, out var metrics);

        // Two device pixels: a hairline caret is easy to lose against a screenshot.
        var width = Math.Max(1, 2 * adornerScale);
        return new Rect(origin.X + x, origin.Y + y, width, Math.Max(1, metrics.height));
    }

    /// <summary>Where the caret at <paramref name="index"/> is drawn, in image pixels: Up and Down
    /// aim from it.</summary>
    public Rect CaretBounds(Annotation annotation, string text, TextFormat format, TextRun[] runs, int index)
    {
        using var layout = TextLayout(text, format, runs, annotation.Bounds);
        return CaretRect(layout, index, TextOrigin(annotation.Bounds), 1);
    }

    /// <summary>The caret index nearest a point, so a click lands the caret where it looks like it
    /// should.</summary>
    public int HitTestCaret(Annotation annotation, string text, TextFormat format, TextRun[] runs, Point point)
    {
        var bounds = annotation.Bounds;
        using var layout = TextLayout(text, format, runs, bounds);

        var origin = TextOrigin(bounds);
        layout.Object.HitTestPoint(
            (float)(point.X - origin.X), (float)(point.Y - origin.Y),
            out var trailing, out _, out var metrics);

        var index = (int)metrics.textPosition;
        if (trailing != 0) index += (int)metrics.length;
        return Math.Clamp(index, 0, text.Length);
    }

    // ============================  ADORNERS  ============================

    /// <summary>Selection grips and the crop frame. Never drawn by the exporter.</summary>
    public void DrawAdorners(
        IComObject<ID2D1RenderTarget> target, EditorDocument document, double adornerScale)
    {
        DrawEmptyTextFrames(target, document, adornerScale);
        if (document.Selected is { } selected) DrawSelectionAdorner(target, selected, adornerScale);
        DrawCropAdorner(target, document, adornerScale);
    }

    /// <summary>
    /// The outline of a text box that has no text yet.
    ///
    /// Text draws nothing until it has content, so dragging one out showed no feedback at all until
    /// the pointer came up. This is an adorner rather than part of the annotation so it stays out of
    /// the exported file, where an empty box would be a visible artefact.
    /// </summary>
    private void DrawEmptyTextFrames(
        IComObject<ID2D1RenderTarget> target, EditorDocument document, double adornerScale)
    {
        foreach (var annotation in document.Annotations)
        {
            if (annotation.Tool != EditorTool.Text || annotation.Text.Length > 0) continue;

            // The selection adorner already frames the selected box.
            if (ReferenceEquals(annotation, document.Selected)) continue;

            var thickness = 1.5 * adornerScale;
            var bounds = AdornerGeometry.InsetForStroke(annotation.Bounds, thickness);
            if (bounds.IsEmpty) continue;

            target.DrawRectangle(
                ToRect(bounds), resources.Brush(annotation.Color.WithAlpha(180)),
                (float)thickness);
        }
    }

    private void DrawSelectionAdorner(
        IComObject<ID2D1RenderTarget> target, Annotation annotation, double adornerScale)
    {
        // Lines and arrows have no box to hang grips on: they get endpoint handles.
        if (annotation.IsLinear)
        {
            DrawEndpointHandle(target, annotation.Start, annotation.Color, adornerScale);
            DrawEndpointHandle(target, annotation.End, annotation.Color, adornerScale);
            return;
        }

        var adorner = AdornerGeometry.Selection(annotation, adornerScale);
        if (adorner.Frame is { } frame) DrawFrame(target, frame, annotation.Color, adorner.FrameThickness, adornerScale);

        if (EditorDocument.IsBoxResizable(annotation))
            DrawBoxGrips(target, adorner.GripBounds, adornerScale);
    }

    /// <summary>The live crop session's frame, grips and dimmed surround. A committed crop needs no
    /// adorner: the editor shows only the cropped area, as the export will.</summary>
    private void DrawCropAdorner(
        IComObject<ID2D1RenderTarget> target, EditorDocument document, double adornerScale)
    {
        if (document.PendingCrop is not { } pending) return;

        foreach (var band in AdornerGeometry.DimAround(pending, document.ImageWidth, document.ImageHeight))
            target.FillRectangle(ToRect(band), resources.Brush(Rgba.Black.WithAlpha(150)));

        var adorner = AdornerGeometry.Crop(pending, adornerScale);
        DrawFrame(target, adorner.Frame, Rgba.White, adorner.FrameThickness, adornerScale);
        DrawBoxGrips(target, adorner.GripBounds, adornerScale);
    }

    /// <summary>Over a dark underlay, like the grips, so it reads on any capture.</summary>
    private void DrawFrame(IComObject<ID2D1RenderTarget> target, Rect frame, Rgba color, double thickness, double adornerScale)
    {
        if (frame.IsEmpty) return;
        target.DrawRectangle(ToRect(frame), resources.Brush(Rgba.Black.WithAlpha(120)), (float)(thickness + 2 * adornerScale));
        target.DrawRectangle(ToRect(frame), resources.Brush(color), (float)thickness);
    }

    /// <summary>L-shaped corner grips and short edge bars, drawn inside the bounds: a white stroke
    /// over a dark underlay, so they read on light and dark content alike.</summary>
    private void DrawBoxGrips(IComObject<ID2D1RenderTarget> target, Rect bounds, double adornerScale)
    {
        if (bounds.IsEmpty) return;
        var metrics = AdornerGeometry.Grips(bounds, adornerScale);

        foreach (var handle in BoxGeometry.Handles)
        {
            var path = AdornerGeometry.GripPath(handle, bounds, metrics.Arm, metrics.Bar, inset: 0);
            if (path is null) continue;

            using var geometry = resources.CreatePath(path, closed: false);
            target.DrawGeometry(geometry, resources.Brush(Rgba.Black.WithAlpha(170)),
                (float)(metrics.Thickness + metrics.UnderlayPad * 2), resources.RoundStroke);
            target.DrawGeometry(geometry, resources.Brush(Rgba.White),
                (float)metrics.Thickness, resources.RoundStroke);
        }
    }

    /// <summary>Endpoint grip for lines and arrows, scaled against the display zoom.</summary>
    private void DrawEndpointHandle(IComObject<ID2D1RenderTarget> target, Point center, Rgba color, double adornerScale)
    {
        var radius = (float)(7 * adornerScale);
        var ellipse = new D2D1_ELLIPSE { point = ToPoint(center), radiusX = radius, radiusY = radius };
        target.FillEllipse(ellipse, resources.Brush(Rgba.White));
        target.DrawEllipse(ellipse, resources.Brush(color), (float)(2 * adornerScale));
    }

    // ============================  PRIMITIVES  ============================

    private void FillPolygon(IComObject<ID2D1RenderTarget> target, IReadOnlyList<Point> points, Rgba color)
    {
        using var geometry = resources.CreatePath(points, closed: true);
        target.FillGeometry(geometry, resources.Brush(color));
    }

    private static bool IsDab(IReadOnlyList<Point> points)
    {
        for (var i = 1; i < points.Count; i++) if (points[i] != points[0]) return false;
        return true;
    }

    public static D2D_POINT_2F ToPoint(Point point) => new((float)point.X, (float)point.Y);

    public static D2D_RECT_F ToRect(Rect rect) =>
        new((float)rect.Left, (float)rect.Top, (float)rect.Right, (float)rect.Bottom);

    public static D2D1_ELLIPSE ToEllipse(Rect bounds) => new()
    {
        point = new D2D_POINT_2F((float)(bounds.X + bounds.Width / 2), (float)(bounds.Y + bounds.Height / 2)),
        radiusX = (float)(bounds.Width / 2),
        radiusY = (float)(bounds.Height / 2),
    };

    /// <summary>Releases the cached geometries. They are factory resources, so this must run
    /// before the D2DResources that made them is disposed.</summary>
    public void Dispose()
    {
        foreach (var cached in _strokes.Values) cached.Dispose();
        _strokes.Clear();
    }
}

/// <summary>
/// Supplies GPU-rendered blur/pixelate for a brush-effect stroke. Requires a device context:
/// ID2D1Effect is a device-context feature, not a plain render-target one. Kept as an interface so
/// the renderer degrades to a frosted placeholder before pixels have loaded, and so the exporter
/// can substitute a full-resolution source.
/// </summary>
public interface IPixelEffectSource
{
    /// <summary>The image with the annotation's effect applied, as a brush to paint its stroke with.
    /// Owned by the source. <paramref name="all"/> is everything drawn: pixelate must not take its colours
    /// from under another effect.</summary>
    IComObject<ID2D1BitmapBrush> Brush(
        IComObject<ID2D1DeviceContext> context, Annotation annotation, IReadOnlyList<Annotation> all);
}
