namespace NexusShot.Core;

/// <summary>
/// The single size contract shared by paint strokes, eraser masks and their cursor preview.
/// Thickness is a diameter in image pixels; the affected footprint extends half of it from the
/// sampled centreline in every direction.
/// </summary>
public static class PaintStrokeGeometry
{
    public static double Diameter(double thickness) => Math.Max(1, thickness);
    public static double Radius(double thickness) => Diameter(thickness) / 2;

    /// <summary>Half a blur or pixelate stroke's width. Wider than a paint stroke at the same setting:
    /// an effect narrower than the text it hides leaves the text readable.</summary>
    public static double EffectRadius(double thickness) => Math.Max(8, thickness * 3);
}

/// <summary>How a rectangle or ellipse is painted inside its outline. Tinted is the outline's colour
/// at a quarter strength, so the capture beneath stays readable.</summary>
public enum ShapeFill { Outline, Tinted, Solid }

public sealed class EraserMask
{
    public double Radius { get; init; }
    public List<Point> Points { get; init; } = [];
}

/// <summary>
/// A single annotation in image-pixel coordinates. Annotations are never baked into the
/// bitmap until export; the editor renders the base image plus this list on top.
/// </summary>
public sealed class Annotation
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required EditorTool Tool { get; init; }

    /// <summary>Drag origin, in image pixels.</summary>
    public Point Start { get; set; }

    /// <summary>Current drag endpoint, in image pixels.</summary>
    public Point End { get; set; }

    /// <summary>Freehand path points, in image pixels.</summary>
    public List<Point> Points { get; init; } = [];
    public List<EraserMask> Erasures { get; init; } = [];

    /// <summary>
    /// Changes whenever the geometry does, so a cached mask keyed on it is invalidated without
    /// re-hashing every point per frame. Process-wide rather than per annotation: undo restores
    /// clones under the original id, so a per-annotation count could collide.
    /// </summary>
    public long GeometryVersion { get; private set; }

    /// <summary>The <see cref="GeometryVersion"/> of the last change that was not an erasure. While it
    /// holds, <see cref="Erasures"/> has only grown at its end.</summary>
    public long OutlineVersion { get; private set; }

    /// <summary>A copy starts its own versions, so undo's never passes for the annotation it replaces.</summary>
    public Annotation() => InvalidateGeometry();

    public void InvalidateGeometry() => OutlineVersion = GeometryVersion = NextGeometryVersion();

    /// <summary>Cuts an eraser segment out of the stroke, extending its last mask when
    /// <paramref name="continues"/>, else starting a new one.</summary>
    public void Erase(Point from, Point to, double radius, bool continues)
    {
        if (continues)
        {
            var points = Erasures[^1].Points;
            if (points[^1] == to) return;
            points.Add(to);
        }
        else Erasures.Add(new EraserMask { Radius = radius, Points = [from, to] });
        GeometryVersion = NextGeometryVersion();
    }

    private static long _geometryVersions;

    /// <summary>Counts from 1, so a zero cache stamp can never match a real version.</summary>
    private static long NextGeometryVersion() => Interlocked.Increment(ref _geometryVersions);

    /// <summary>Memoised freehand <see cref="Bounds"/>, valid while the stamp matches.</summary>
    private Rect _bounds;
    private long _boundsStamp;

    /// <summary>True for tools painted as a stroke whose pixels get an effect, not a shape.</summary>
    public bool IsBrushEffect => Tool is EditorTool.Blur or EditorTool.Pixelate;

    /// <summary>Redaction is black and opaque whatever colour is chosen for the other tools: a tint
    /// someone could lift, or a colour that blends into the page, defeats it.</summary>
    public const string RedactColor = "#000000";

    /// <summary>Half the painted stroke's width, in image pixels. Scales with the thickness slider.</summary>
    public double BrushRadius => PaintStrokeGeometry.EffectRadius(StrokeThickness);

    public string Text { get; set; } = string.Empty;

    /// <summary>The box's base format, and the runs where parts of the text differ from it. See
    /// <see cref="TextRuns"/>; the runs are replaced whole, never edited in place.</summary>
    public TextFormat Format { get; set; } = new(TextStyle.None, 20);
    public TextRun[] Runs { get; set; } = [];

    /// <summary>Step number rendered by <see cref="EditorTool.Counter"/>.</summary>
    public int CounterValue { get; set; }

    /// <summary>Which numbering run a counter belongs to. Resetting the counter starts a new run, and
    /// the next number is counted only within it - so undoing past a reset still numbers correctly.</summary>
    public int CounterRun { get; set; }

    /// <summary>The interior of a rectangle or ellipse. Ignored by every other tool.</summary>
    public ShapeFill Fill { get; set; }

    /// <summary>True for the tools that have an interior to fill.</summary>
    public bool IsFillable => Tool is EditorTool.Rectangle or EditorTool.Ellipse;

    /// <summary>A dashed outline or line. Ignored by tools that are not <see cref="IsDashable"/>.</summary>
    public bool Dashed { get; set; }

    public bool IsDashable => Tool is EditorTool.Rectangle or EditorTool.Ellipse or EditorTool.Line or EditorTool.Arrow;

    /// <summary>The annotation's colour. Parsed here rather than at paint time: the renderer draws
    /// every frame, and the string only changes when the user picks a colour.</summary>
    public string ColorHex
    {
        get;
        set
        {
            field = value;
            Color = Palette.Parse(value);
        }
    } = "#FF3B30";

    /// <summary>Set only by <see cref="ColorHex"/>, so the two cannot drift apart.</summary>
    public Rgba Color { get; private set; } = Palette.Parse("#FF3B30");

    /// <summary>Stroke width in image pixels. Also drives <see cref="BrushRadius"/>, so a change
    /// invalidates any geometry cached from it.</summary>
    public double StrokeThickness
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            InvalidateGeometry();
        }
    } = 4;

    /// <summary>True when the tool is drawn as a freehand path rather than a two-point shape.</summary>
    public bool IsStrokeTool => Tool is EditorTool.Pen or EditorTool.Brush or EditorTool.Eraser
        or EditorTool.Blur or EditorTool.Pixelate;

    /// <summary>The diameter of a counter badge, shared by hit testing and rendering. The width
    /// slider scales it, but gently: at x8 a mid-range width produced a badge that swamped the
    /// screenshot it was meant to annotate.</summary>
    public double CounterDiameter => Math.Max(20, 14 + StrokeThickness * 2.5);

    /// <summary>Bounding box in image pixels, normalised so width and height are non-negative.</summary>
    public Rect Bounds
    {
        get
        {
            if ((Tool is EditorTool.Pen or EditorTool.Brush or EditorTool.Eraser || IsBrushEffect) && Points.Count > 0)
            {
                // Cached per GeometryVersion: the eraser asks for freehand bounds on every sample.
                if (_boundsStamp == GeometryVersion) return _bounds;

                double minX = Points[0].X, maxX = minX, minY = Points[0].Y, maxY = minY;
                foreach (var p in Points)
                {
                    if (p.X < minX) minX = p.X;
                    if (p.X > maxX) maxX = p.X;
                    if (p.Y < minY) minY = p.Y;
                    if (p.Y > maxY) maxY = p.Y;
                }

                var box = new Rect(minX, minY, maxX - minX, maxY - minY);
                if (IsBrushEffect)
                {
                    // A brush stroke's footprint extends half a brush beyond its centreline.
                    var radius = BrushRadius;
                    box = new Rect(box.X - radius, box.Y - radius, box.Width + radius * 2, box.Height + radius * 2);
                }

                _bounds = box;
                _boundsStamp = GeometryVersion;
                return box;
            }

            if (Tool == EditorTool.Counter)
            {
                // Start == End for a counter, so the two-point box would be empty.
                var diameter = CounterDiameter;
                return new Rect(Start.X - diameter / 2, Start.Y - diameter / 2, diameter, diameter);
            }

            var x = Math.Min(Start.X, End.X);
            var y = Math.Min(Start.Y, End.Y);
            return new Rect(x, y, Math.Abs(End.X - Start.X), Math.Abs(End.Y - Start.Y));
        }
    }

    /// <summary>True when the tool is defined by two free endpoints rather than a box.</summary>
    public bool IsLinear => Tool is EditorTool.Line or EditorTool.Arrow;

    /// <summary>The box handle whose cursor fits <paramref name="handle"/>: a line end takes the axis
    /// nearest the line's angle.</summary>
    public ResizeHandle ResizeAxis(ResizeHandle handle)
    {
        if (handle is not (ResizeHandle.LineStart or ResizeHandle.LineEnd)) return handle;

        var degrees = (Math.Atan2(End.Y - Start.Y, End.X - Start.X) * 180 / Math.PI + 180) % 180;
        return degrees switch
        {
            < 22.5 or >= 157.5 => ResizeHandle.Right,
            < 67.5 => ResizeHandle.BottomRight,
            < 112.5 => ResizeHandle.Bottom,
            _ => ResizeHandle.BottomLeft,
        };
    }

    /// <summary>Shifts the annotation by a delta in image pixels.</summary>
    public void Translate(double dx, double dy)
    {
        InvalidateGeometry();
        Start = new Point(Start.X + dx, Start.Y + dy);
        End = new Point(End.X + dx, End.Y + dy);
        for (var i = 0; i < Points.Count; i++) Points[i] = new Point(Points[i].X + dx, Points[i].Y + dy);
        foreach (var mask in Erasures)
        {
            for (var i = 0; i < mask.Points.Count; i++)
                mask.Points[i] = new Point(mask.Points[i].X + dx, mask.Points[i].Y + dy);
        }
    }

    /// <summary>Whether a press picks this annotation up, in image pixels, with a slack radius so thin
    /// strokes stay grabbable. An outline rectangle or ellipse is picked by its outline: by its box, one
    /// drawn around other annotations would hide them from the pointer.</summary>
    public bool HitTest(Point point, double slack = 6)
    {
        if (Tool is EditorTool.Pen or EditorTool.Brush or EditorTool.Eraser || IsBrushEffect)
        {
            if (Points.Count == 0) return false;

            // Distance to the painted path, not to its samples: sparse samples leave gaps.
            var reach = slack + (IsBrushEffect ? BrushRadius : StrokeThickness / 2);
            if (Points.Count == 1) return point.DistanceTo(Points[0]) <= reach;

            for (var i = 1; i < Points.Count; i++)
            {
                if (DistanceToSegment(point, Points[i - 1], Points[i]) <= reach) return true;
            }
            return false;
        }

        if (IsLinear)
            return DistanceToSegment(point, Start, End) <= slack + StrokeThickness / 2;

        if (IsFillable)
        {
            var reach = slack + StrokeThickness / 2;
            var outer = new Rect(Bounds.X - reach, Bounds.Y - reach, Bounds.Width + reach * 2, Bounds.Height + reach * 2);
            if (!InShape(outer, point)) return false;
            if (Fill != ShapeFill.Outline) return true;
            var inner = Bounds.Deflate(reach);
            return inner.Width <= 0 || inner.Height <= 0 || !InShape(inner, point);
        }

        return InFrame(point, slack);
    }

    /// <summary>Whether a press lands inside the selection frame - where a selected annotation is
    /// dragged from, whatever its shape, since that frame is what the user sees around it.</summary>
    public bool InFrame(Point point, double slack = 6)
    {
        if (IsLinear || IsStrokeTool || IsBrushEffect) return HitTest(point, slack);
        var bounds = Bounds;
        return point.X >= bounds.Left - slack && point.X <= bounds.Right + slack
            && point.Y >= bounds.Top - slack && point.Y <= bounds.Bottom + slack;
    }

    /// <summary>Whether a round brush of <paramref name="radius"/> swept from <paramref name="from"/> to
    /// <paramref name="to"/> reaches the painted stroke, rather than only its bounding box.</summary>
    public bool TouchesStroke(Point from, Point to, double radius)
    {
        if (Points.Count == 0) return false;
        var reach = radius + PaintStrokeGeometry.Radius(StrokeThickness);
        var bounds = Bounds;
        if (Math.Max(from.X, to.X) + reach < bounds.Left || Math.Min(from.X, to.X) - reach > bounds.Right
            || Math.Max(from.Y, to.Y) + reach < bounds.Top || Math.Min(from.Y, to.Y) - reach > bounds.Bottom) return false;

        if (Points.Count == 1) return DistanceToSegment(Points[0], from, to) <= reach;
        for (var i = 1; i < Points.Count; i++)
            if (SegmentsWithin(from, to, Points[i - 1], Points[i], reach)) return true;
        return false;
    }

    /// <summary>Segments that do not cross are nearest at one of their four ends.</summary>
    private static bool SegmentsWithin(Point a, Point b, Point c, Point d, double reach)
    {
        static double Side(Point p, Point q, Point r) => (q.X - p.X) * (r.Y - p.Y) - (q.Y - p.Y) * (r.X - p.X);

        return DistanceToSegment(a, c, d) <= reach || DistanceToSegment(b, c, d) <= reach
            || DistanceToSegment(c, a, b) <= reach || DistanceToSegment(d, a, b) <= reach
            || (Side(a, b, c) * Side(a, b, d) < 0 && Side(c, d, a) * Side(c, d, b) < 0);
    }

    private bool InShape(Rect box, Point point)
    {
        if (Tool != EditorTool.Ellipse) return box.Contains(point);
        var (rx, ry) = (box.Width / 2, box.Height / 2);
        if (rx <= 0 || ry <= 0) return false;
        var (dx, dy) = ((point.X - box.Center.X) / rx, (point.Y - box.Center.Y) / ry);
        return dx * dx + dy * dy <= 1;
    }

    /// <summary>Deep copy, for undo snapshots: undo must restore values, not shared references.</summary>
    public Annotation Clone() => CloneAs(Id);

    /// <summary>Whether <paramref name="other"/> holds every value <see cref="CloneAs"/> copies, so undo
    /// can share one stored copy. A field copied but not compared would let undo restore a stale value.</summary>
    public bool SameContent(Annotation other) =>
        Id == other.Id && Tool == other.Tool && Start == other.Start && End == other.End
        && Points.SequenceEqual(other.Points)
        && Erasures.Count == other.Erasures.Count
        && Erasures.Zip(other.Erasures).All(pair =>
            pair.First.Radius == pair.Second.Radius && pair.First.Points.SequenceEqual(pair.Second.Points))
        && Text == other.Text && CounterValue == other.CounterValue && CounterRun == other.CounterRun
        && Fill == other.Fill && Dashed == other.Dashed && ColorHex == other.ColorHex
        && StrokeThickness == other.StrokeThickness && Format == other.Format && Runs.SequenceEqual(other.Runs);

    /// <summary>A copy that is a new annotation in its own right, with its own identity.</summary>
    public Annotation Duplicate() => CloneAs(Guid.NewGuid());

    private Annotation CloneAs(Guid id) => new()
    {
        Id = id,
        Tool = Tool,
        Start = Start,
        End = End,
        Points = [.. Points],
        Erasures = Erasures.Select(mask => new EraserMask
        {
            Radius = mask.Radius,
            Points = [.. mask.Points],
        }).ToList(),
        Text = Text,
        CounterValue = CounterValue,
        CounterRun = CounterRun,
        Fill = Fill,
        Dashed = Dashed,
        ColorHex = ColorHex,
        StrokeThickness = StrokeThickness,
        Format = Format,
        Runs = Runs,
    };

    public static double DistanceToSegment(Point point, Point a, Point b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var lengthSquared = dx * dx + dy * dy;
        if (lengthSquared == 0) return Math.Sqrt(Square(point.X - a.X) + Square(point.Y - a.Y));
        var t = Math.Clamp(((point.X - a.X) * dx + (point.Y - a.Y) * dy) / lengthSquared, 0, 1);
        return Math.Sqrt(Square(point.X - (a.X + t * dx)) + Square(point.Y - (a.Y + t * dy)));
    }

    private static double Square(double value) => value * value;
}
