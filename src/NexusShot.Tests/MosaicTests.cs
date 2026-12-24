using NexusShot.Core;
using static NexusShot.Tests.Editing;

namespace NexusShot.Tests;

public sealed class MosaicTests
{
    [Fact]
    public void ItIsRecolouredOnlyWhenWhatIsHiddenChanges()
    {
        const double cell = 10;
        var (columns, rows) = Mosaic.GridSize(ImageWidth, ImageHeight, cell);
        var source = Enumerable.Range(0, columns * rows).Select(i => 0xFF000000 | (uint)i).ToArray();
        var mosaic = new Mosaic(source, ImageWidth, ImageHeight, cell);
        var document = NewDocument();
        var covered = 30 * columns + 30;

        Assert.True(mosaic.Update(document.Annotations));
        Assert.Equal(source[covered], mosaic.Colors[covered]);

        Draw(document, EditorTool.Rectangle, new Point(500, 500), new Point(600, 600));
        Assert.False(mosaic.Update(document.Annotations));

        Draw(document, EditorTool.Redact, new Point(250, 250), new Point(350, 350));
        Assert.True(mosaic.Update(document.Annotations));
        Assert.NotEqual(source[covered], mosaic.Colors[covered]);
    }
}
