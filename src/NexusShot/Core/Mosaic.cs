namespace NexusShot.Core;

/// <summary>
/// The pixelate effect's colours: one per cell of a grid over the image.
///
/// A mosaic of the hidden pixels can be reversed by comparing candidate text through the same grid. So a
/// covered cell is never read: it borrows from an uncovered one, picked and shaded by position alone.
/// </summary>
public sealed class Mosaic
{
    private readonly double _cell;
    private readonly double _imageWidth;
    private readonly double _imageHeight;
    private readonly uint[] _source;
    private readonly bool[] _hidden;
    private readonly int[] _above;
    private readonly int[] _below;
    private List<(Guid Id, long Version, Rect Bounds)>? _hiders;

    public int Columns { get; }
    public int Rows { get; }

    /// <summary>Premultiplied BGRA, row by row: what each cell is painted.</summary>
    public uint[] Colors { get; }

    /// <summary>A cell's side for a brush of <paramref name="radius"/>, in image pixels.</summary>
    public static double CellSize(double radius) => Math.Max(4, radius / 2);

    public static (int Columns, int Rows) GridSize(double width, double height, double cell) =>
        (Math.Max(1, (int)Math.Ceiling(width / cell)), Math.Max(1, (int)Math.Ceiling(height / cell)));

    /// <param name="source">The image pixel at each cell's centre.</param>
    public Mosaic(uint[] source, double imageWidth, double imageHeight, double cell)
    {
        (_source, _imageWidth, _imageHeight, _cell) = (source, imageWidth, imageHeight, cell);
        (Columns, Rows) = GridSize(imageWidth, imageHeight, cell);
        ArgumentOutOfRangeException.ThrowIfNotEqual(source.Length, Columns * Rows);
        _hidden = new bool[source.Length];
        _above = new int[source.Length];
        _below = new int[source.Length];
        Colors = new uint[source.Length];
    }

    /// <summary>Recolours the grid for what <paramref name="annotations"/> hide. Every effect counts, not
    /// only pixelate: a stroke beside a blur or a redaction must not show what that one covers. False when
    /// they hide what they did last time.</summary>
    public bool Update(IReadOnlyList<Annotation> annotations)
    {
        var hiders = new List<(Guid, long, Rect)>();
        foreach (var annotation in annotations)
            if (annotation.IsBrushEffect || annotation.Tool == EditorTool.Redact)
                hiders.Add((annotation.Id, annotation.GeometryVersion, annotation.Bounds));
        if (_hiders is not null && _hiders.SequenceEqual(hiders)) return false;
        _hiders = hiders;

        Array.Clear(_hidden);

        // A partial cell at the far edge can have its centre outside the image: it has no colour to lend.
        if ((Columns - 0.5) * _cell >= _imageWidth)
            for (var row = 0; row < Rows; row++) _hidden[row * Columns + Columns - 1] = true;
        if ((Rows - 0.5) * _cell >= _imageHeight)
            Array.Fill(_hidden, true, (Rows - 1) * Columns, Columns);

        foreach (var annotation in annotations)
            if (annotation.IsBrushEffect) HideStroke(annotation.Points, annotation.BrushRadius);
            else if (annotation.Tool == EditorTool.Redact) HideBox(annotation.Bounds);
        Fill();
        return true;
    }

    private void HideBox(Rect box)
    {
        var (left, top, right, bottom) = CellsAround(box);
        for (var row = top; row <= bottom; row++)
            for (var column = left; column <= right; column++) _hidden[row * Columns + column] = true;
    }

    /// <summary>Every cell the stroke could touch, its antialiased edge included. Erring wide costs a cell of
    /// colour; erring narrow would read a hidden pixel.</summary>
    private void HideStroke(List<Point> points, double radius)
    {
        var reach = radius + 1 + _cell * Math.Sqrt(0.5);
        for (var i = 0; i < points.Count; i++)
        {
            var from = points[Math.Max(0, i - 1)];
            var to = points[i];
            var swept = Rect.FromEdges(from.X, from.Y, to.X, to.Y).Deflate(-reach);
            var (left, top, right, bottom) = CellsAround(swept);
            for (var row = top; row <= bottom; row++)
                for (var column = left; column <= right; column++)
                {
                    ref var hidden = ref _hidden[row * Columns + column];
                    if (!hidden) hidden = Annotation.DistanceToSegment(
                        new Point((column + 0.5) * _cell, (row + 0.5) * _cell), from, to) <= reach;
                }
        }
    }

    private (int Left, int Top, int Right, int Bottom) CellsAround(Rect box) => (
        Math.Max(0, (int)Math.Floor((box.Left - 1) / _cell)), Math.Max(0, (int)Math.Floor((box.Top - 1) / _cell)),
        Math.Min(Columns - 1, (int)Math.Floor((box.Right + 1) / _cell)),
        Math.Min(Rows - 1, (int)Math.Floor((box.Bottom + 1) / _cell)));

    /// <summary>How far along the edge a cell may look for its colour, so the fill does not streak.</summary>
    private const int Scatter = 3;

    /// <summary>Shading either way, out of 255, so a flat surrounding still reads as a mosaic.</summary>
    private const int Shade = 12;

    private void Fill()
    {
        for (var i = 0; i < _hidden.Length; i++)
            _above[i] = !_hidden[i] ? i : i >= Columns ? _above[i - Columns] : -1;
        for (var i = _hidden.Length - 1; i >= 0; i--)
            _below[i] = !_hidden[i] ? i : i + Columns < _hidden.Length ? _below[i + Columns] : -1;

        for (var row = 0; row < Rows; row++)
        {
            var start = row * Columns;
            var before = -1;
            for (var column = 0; column < Columns;)
            {
                if (!_hidden[start + column])
                {
                    before = column;
                    Colors[start + column] = _source[start + column];
                    column++;
                    continue;
                }

                var after = column;
                while (after < Columns && _hidden[start + after]) after++;
                for (; column < after; column++)
                    Colors[start + column] = Borrow(row, column, before, after < Columns ? after : -1);
            }
        }
    }

    /// <summary>One of the uncovered cells left, right, above and below, the nearer the likelier.</summary>
    private uint Borrow(int row, int column, int before, int after)
    {
        var noise = Noise(row, column);
        var shifted = Math.Clamp(column + (int)(noise % (2 * Scatter + 1)) - Scatter, 0, Columns - 1);
        var above = _above[row * Columns + shifted];
        var below = _below[row * Columns + shifted];

        static double Weight(bool exists, int distance) => exists ? 1.0 / ((distance + 1) * (distance + 1)) : 0;
        var up = Weight(above >= 0, row - above / Columns);
        var down = Weight(below >= 0, below / Columns - row);
        var left = Weight(before >= 0, column - before);
        var right = Weight(after >= 0, after - column);

        var total = up + down + left + right;
        if (total == 0) return Shaded(0xFF808080, noise);

        var pick = (noise >> 8 & 0xFFFF) / 65536.0 * total;
        var from = pick < up ? above
            : pick < up + down ? below
            : pick < up + down + left ? row * Columns + before
            : row * Columns + after;
        return Shaded(_source[from], noise);
    }

    private static uint Shaded(uint color, uint noise)
    {
        var shade = (int)(noise >> 24) * (2 * Shade + 1) / 256 - Shade;
        var alpha = (int)(color >> 24);
        uint Channel(int shift) => (uint)Math.Clamp((int)(color >> shift & 0xFF) + shade, 0, alpha) << shift;
        return color & 0xFF000000 | Channel(16) | Channel(8) | Channel(0);
    }

    /// <summary>The same for a cell every time, so the preview and the export match and a drag does not
    /// shimmer.</summary>
    private static uint Noise(int row, int column)
    {
        unchecked
        {
            var hash = (uint)row * 0x9E3779B1u ^ (uint)column * 0x85EBCA77u;
            hash = (hash ^ hash >> 15) * 0x2C1B3C6Du;
            hash = (hash ^ hash >> 12) * 0x297A2D39u;
            return hash ^ hash >> 15;
        }
    }
}
