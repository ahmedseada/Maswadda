using Maswadda.App.ScreenTools;
using Maswadda.Application.Elements;
using Xunit;

namespace Maswadda.Tests.ScreenTools;

/// <summary>The sizes of the ruler, without a window or a mouse. The second screen is left of the main one, so it has negative pixels.</summary>
public sealed class PixelTests
{
    private static readonly PixelRect Screens = new(-2560, -300, 2560 + 1920, 1440);

    [Theory]
    [InlineData(0, 0, 1919, 1079, 1920, 1080)] // edge to edge is the size of the screen
    [InlineData(-2560, -300, -1, 1139, 2560, 1440)]
    [InlineData(-10, 5, 9, 5, 20, 1)]
    [InlineData(40, 90, 11, 51, 30, 40)] // up and to the left
    public void ALine_CountsBothEnds_InEveryDirection_AlsoWithNegativePixels(int x1, int y1, int x2, int y2, int width, int height)
    {
        var line = new PixelLine(new(x1, y1), new(x2, y2));
        Assert.Equal((width, height), (line.Width, line.Height));
        Assert.Equal(new PixelRect(Math.Min(x1, x2), Math.Min(y1, y2), width, height), line.Box);
    }

    [Theory]
    [InlineData(300, 400, "Distance 500 px")]
    [InlineData(100, 1, "Distance 100 px")]
    [InlineData(1, 77, "Distance 77 px")]
    [InlineData(10, 10, "Distance 14.1 px")]
    public void TheDistance_IsTheDiagonal_OrTheStraightSide(int width, int height, string said) => Assert.Equal(said, RulerElementCore.DistanceOf(width, height));

    [Fact]
    public void ArrowKeys_MoveTheDraggedEndByOnePixel_WhileTheButtonIsDown_AndAfter()
    {
        var drag = new ScreenDrag(Screens);
        drag.Nudge(1, 0);
        Assert.Null(drag.Line);
        drag.Down(new(-100, 50));
        drag.Move(new(-51, 50));
        Assert.Equal(50, drag.Line!.Value.Width);
        drag.Nudge(1, 0);
        drag.Move(new(-50, 50)); // the pixel of the key is kept
        Assert.Equal(52, drag.Line!.Value.Width);
        drag.Up(new(-50, 50));
        drag.Nudge(0, -1);
        Assert.Equal((52, 2), (drag.Line!.Value.Width, drag.Line.Value.Height));
        drag.Move(new(900, 900)); // the button is up
        Assert.Equal(52, drag.End()!.Value.Width);
    }

    [Fact]
    public void AClickWithoutAWay_AndADragThatWasNotFinished_LeaveTheMeasurementBefore()
    {
        var drag = new ScreenDrag(Screens);
        Assert.Null(drag.End());
        drag.Down(new(0, 0));
        Assert.Null(drag.End());
        drag.Up(new(9, 0));
        drag.Down(new(500, 500));
        drag.Up(new(500, 500));
        Assert.Equal(10, drag.End()!.Value.Width);
        drag.Down(new(500, 500));
        drag.Move(new(800, 500));
        Assert.Equal(10, drag.End()!.Value.Width);
    }

    [Fact]
    public void NothingLeavesTheScreens()
    {
        var drag = new ScreenDrag(Screens);
        drag.Down(new(-9999, -9999));
        drag.Move(new(9999, 9999));
        drag.Nudge(1, 1);
        Assert.Equal(Screens, drag.Line!.Value.Box);
    }

    [Theory]
    [InlineData(100, 100, 118, 118)]
    [InlineData(1900, 1060, 1762, 982)] // at the corner it goes to the other side
    [InlineData(-10, 100, -148, 118)] // stays on the left screen
    public void TheSign_IsBesideThePointer_OnItsScreen(int x, int y, int left, int top)
    {
        PixelRect screen = x < 0 ? new(-2560, -300, 2560, 1440) : new(0, 0, 1920, 1080);
        Assert.Equal(new PixelPoint(left, top), ScreenPlaces.Beside(new(x, y), 120, 60, screen));
    }

    [Theory]
    [InlineData(100, 100, 400, 300, 408)] // below
    [InlineData(100, 700, 400, 380, 652)] // above
    [InlineData(0, 0, 1920, 1080, 1032)] // no room: inside
    public void TheBar_IsOutsideTheArea_WhenThereIsRoom(int left, int top, int width, int height, int y)
    {
        PixelPoint at = ScreenPlaces.Bar(new(left, top, width, height), 200, 40, new(0, 0, 1920, 1080), 3);
        Assert.Equal(y, at.Y);
        Assert.InRange(at.X, 0, 1720);
    }

    [Fact]
    public void TheFrame_LeavesTheWholeAreaFree_AndGoesInsideOnlyAtTheEdgeOfTheScreens()
    {
        var area = new PixelRect(-2560, 100, 500, 300);
        Assert.Equal(new PixelRect(-2557, 100, 497, 300), RecordingSign.FrameHole(area, Screens, isLeftOut: true));
        Assert.Equal(area, RecordingSign.FrameHole(area, Screens, isLeftOut: false));
        Assert.Equal(new PixelRect(5, 5, 50, 50), RecordingSign.FrameHole(new(5, 5, 50, 50), Screens, isLeftOut: true));
    }

    [Theory]
    [InlineData("""{"width":640,"height":480}""", "640 × 480 px, distance 800 px")]
    [InlineData("""{"width":-5,"height":480}""", "")]
    [InlineData("""{"width":2000000000,"height":480}""", "")]
    [InlineData("nonsense", "")]
    [InlineData(null, "")]
    public void TheCard_ReadsOnlySizesThatCanBe(string? stored, string text) => Assert.Equal(text, RulerElementCore.Load(stored).ToPlainText());
}
