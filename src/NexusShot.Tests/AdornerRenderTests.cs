using NexusShot.Core;
using NexusShot.Render;
using static NexusShot.Tests.Editing;

namespace NexusShot.Tests;

/// <summary>On-screen drawing with one renderer kept across frames: selection frames, handles and the
/// crop frame, which are never exported, and the geometry the renderer caches between frames.</summary>
public sealed class AdornerRenderTests : IDisposable
{
    private static readonly Rgba Green = Palette.Parse("#34C759");
    private readonly Offscreen _screen = new((int)ImageWidth, (int)ImageHeight);
    private readonly AnnotationRenderer _renderer;

    public AdornerRenderTests() => _renderer = new AnnotationRenderer(_screen.Resources);

    public void Dispose()
    {
        _renderer.Dispose();
        _screen.Dispose();
    }

    private int Count(Rgba color) =>
        (int)(ImageWidth * ImageHeight) - _screen.CountOther(new Rect(0, 0, ImageWidth, ImageHeight), color);

    private List<Rgba> Pixels() =>
        [.. from y in Enumerable.Range(150, 350) from x in Enumerable.Range(50, 750) select _screen.Pixel(x, y)];

    private void DrawAdorners(EditorDocument document) =>
        _screen.Draw(Rgba.White, target => _renderer.DrawAdorners(target, document, 1));

    private void DrawAnnotations(EditorDocument document) =>
        _screen.Draw(Rgba.White, target => _renderer.DrawAnnotations(target, document, null));

    [Fact]
    public void ASelectedTextBoxAndLineAreFramedInTheirOwnColour()
    {
        var document = NewDocument();
        document.ColorHex = Green.ToHex();
        var line = Draw(document, EditorTool.Line, new Point(500, 500), new Point(800, 700));
        document.SelectAnnotation(line);
        DrawAdorners(document);
        var ring = Count(Green);

        var text = Draw(document, EditorTool.Text, new Point(100, 100), new Point(400, 200));
        document.SetTextContent(text, "note", text.Bounds);
        document.SelectAnnotation(text);
        DrawAdorners(document);

        Assert.True(ring > 20, "the line's endpoint handles are not in its colour");
        Assert.True(Count(Green) > 200, "the text box frame is not in its colour");
    }

    [Fact]
    public void TheCropFrameIsWhite()
    {
        var document = NewDocument();
        document.BeginCropSession();
        Drag(document, new Point(ImageWidth, ImageHeight), new Point(600, 500));
        _screen.Draw(Rgba.Black, target => _renderer.DrawAdorners(target, document, 1));

        Assert.Equal(Rgba.White, _screen.Pixel(300, 1));   // top edge, away from the grips
    }

    [Fact]
    public void AnEraseAfterUndoRedrawsTheNewHoleNotTheOldOne()
    {
        var document = NewDocument();
        Stroke(document, EditorTool.Pen, [new Point(100, 400), new Point(900, 400)], thickness: 16);
        Stroke(document, EditorTool.Eraser, [new Point(300, 400)], thickness: 40);
        DrawAnnotations(document);

        document.Undo();
        Stroke(document, EditorTool.Eraser, [new Point(700, 400)], thickness: 40);
        DrawAnnotations(document);

        Assert.NotEqual(Rgba.White, _screen.Pixel(300, 400));
        Assert.Equal(Rgba.White, _screen.Pixel(700, 400));
    }

    [Theory]
    [InlineData(EditorTool.Pen)]
    [InlineData(EditorTool.Blur)]
    [InlineData(EditorTool.Eraser)]
    public void ASettledStrokeLooksAsItDidWhileItWasDrawn(EditorTool tool)
    {
        var document = NewDocument();
        document.ColorHex = Green.ToHex();
        Point[] path = [new(100, 400), new(300, 250), new(500, 450), new(900, 400)];
        Stroke(document, tool == EditorTool.Eraser ? EditorTool.Pen : tool, path, thickness: 24);
        if (tool == EditorTool.Eraser) Stroke(document, tool, [new Point(500, 450)], thickness: 40);

        DrawOnBlack(document);
        var drawn = Inside();
        for (var frame = 0; frame < 3; frame++) DrawOnBlack(document);

        Assert.NotEqual(0, drawn);
        Assert.InRange(Inside(), drawn * 0.995, drawn * 1.005);
    }

    /// <summary>Black, because the effect placeholder is white.</summary>
    private void DrawOnBlack(EditorDocument document) =>
        _screen.Draw(Rgba.Black, target => _renderer.DrawAnnotations(target, document, null));

    /// <summary>Pixels painted at all.</summary>
    private int Inside() => _screen.CountOther(new Rect(0, 0, ImageWidth, ImageHeight), Rgba.Black);

    [Fact]
    public void ErasingFrameByFrameLeavesWhatErasingAtOnceDoes()
    {
        var document = NewDocument();
        document.ColorHex = Green.ToHex();
        Stroke(document, EditorTool.Brush, [new Point(100, 300), new Point(400, 340), new Point(700, 300)], thickness: 60);
        document.ActiveTool = EditorTool.Eraser;
        document.SetStrokeThickness(24);

        // Two passes, each drawn at every sample so the cached footprint is cut a segment at a time.
        foreach (var x in new[] { 250, 500 })
        {
            document.BeginGesture(new Point(x, 200));
            for (var y = 210; y <= 420; y += 15)
            {
                document.ContinueGesture(new Point(x + (y % 2) * 12, y));
                DrawAnnotations(document);
            }
            document.EndGesture(new Point(x, 420));
        }
        DrawAnnotations(document);
        var gradual = Pixels();

        using var fresh = new AnnotationRenderer(_screen.Resources);
        _screen.Draw(Rgba.White, target => fresh.DrawAnnotations(target, document, null));
        var atOnce = Pixels();

        // Curves are flattened to a quarter pixel, so an edge may shade differently but never move.
        var worst = gradual.Zip(atOnce, (a, b) => Math.Abs(a.R - b.R)).Max();
        Assert.True(worst < 100, $"a pixel differs by {worst}");
        Assert.Equal(Rgba.White, _screen.Pixel(500, 315));
    }

    [Fact]
    public void UndoingOneOfTwoErasuresAfterAnUndoRestoresItsPixels()
    {
        var document = NewDocument();
        document.ColorHex = Green.ToHex();
        Stroke(document, EditorTool.Brush, [new Point(100, 300), new Point(700, 300)], thickness: 4);
        void Erase(double x) => Stroke(document, EditorTool.Eraser, [new Point(x, 200), new Point(x, 400)], thickness: 24);

        // The undo leaves restored copies in the document, which must not pass for the ones already cached.
        Erase(400);
        document.Undo();
        Erase(250);
        DrawAnnotations(document);
        Erase(500);
        DrawAnnotations(document);
        document.Undo();
        DrawAnnotations(document);

        Assert.Equal(Green, _screen.Pixel(500, 300));
        Assert.Equal(Rgba.White, _screen.Pixel(250, 300));
    }
}
