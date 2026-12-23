using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Xunit;

namespace Maswadda.Tests.Domain;

[Trait("Category", "Domain")]
public sealed class DomainModelTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 6, 15, 10, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(double.NaN, 0.0)]
    [InlineData(0.0, double.NaN)]
    [InlineData(double.PositiveInfinity, 10.0)]
    [InlineData(10.0, double.NegativeInfinity)]
    public void CanvasRect_Create_RejectsNonFiniteCoordinates(double x, double y)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => CanvasRect.Create(x, y, 100, 100));
    }

    [Fact]
    public void CanvasRect_Create_ClampsMinimumDimensionsAndNonFiniteSizes()
    {
        CanvasRect clampedSmall = CanvasRect.Create(15, 25, 12, 8);
        Assert.Equal(15, clampedSmall.X);
        Assert.Equal(25, clampedSmall.Y);
        Assert.Equal(CanvasRect.MinWidth, clampedSmall.Width);
        Assert.Equal(CanvasRect.MinHeight, clampedSmall.Height);

        CanvasRect clampedInf = CanvasRect.Create(0, 0, double.NaN, double.PositiveInfinity);
        Assert.Equal(CanvasRect.MinWidth, clampedInf.Width);
        Assert.Equal(CanvasRect.MinHeight, clampedInf.Height);
    }

    [Fact]
    public void CanvasRect_TranslateAndResize_PreserveExpectedGeometry()
    {
        CanvasRect rect = CanvasRect.Create(100, 200, 300, 150);

        CanvasRect moved = rect.Translate(-25, 50);
        Assert.Equal(75, moved.X);
        Assert.Equal(250, moved.Y);
        Assert.Equal(300, moved.Width);
        Assert.Equal(150, moved.Height);

        CanvasRect resized = moved.Resize(40, 20);
        Assert.Equal(75, resized.X);
        Assert.Equal(250, resized.Y);
        Assert.Equal(CanvasRect.MinWidth, resized.Width);
        Assert.Equal(CanvasRect.MinHeight, resized.Height);
        Assert.Equal(75 + CanvasRect.MinWidth, resized.Right);
        Assert.Equal(250 + CanvasRect.MinHeight, resized.Bottom);
        Assert.Equal(75 + (CanvasRect.MinWidth / 2.0), resized.CenterX);
        Assert.Equal(250 + (CanvasRect.MinHeight / 2.0), resized.CenterY);
    }

    [Fact]
    public void CanvasRect_FromPoints_NormalizesReversedCorners()
    {
        CanvasRect rect = CanvasRect.FromPoints(250, 300, 50, 120);

        Assert.Equal(50, rect.X);
        Assert.Equal(120, rect.Y);
        Assert.Equal(200, rect.Width);
        Assert.Equal(180, rect.Height);
    }

    [Fact]
    public void CanvasRect_Intersects_DetectsOverlapAndDisjointRectangles()
    {
        CanvasRect a = CanvasRect.Create(0, 0, 100, 100);
        CanvasRect overlapping = CanvasRect.Create(50, 50, 100, 100);
        CanvasRect touchingEdge = CanvasRect.Create(100, 0, 100, 100);
        CanvasRect disjointRight = CanvasRect.Create(101, 0, 100, 100);
        CanvasRect disjointBelow = CanvasRect.Create(0, 101, 100, 100);

        Assert.True(a.Intersects(overlapping));
        Assert.True(overlapping.Intersects(a));
        Assert.True(a.Intersects(touchingEdge));
        Assert.False(a.Intersects(disjointRight));
        Assert.False(a.Intersects(disjointBelow));
    }

    [Fact]
    public void ViewportState_DefaultAndClamping_BehaveAsExpected()
    {
        ViewportState defaults = ViewportState.Default;
        Assert.Equal(0.0, defaults.PanX);
        Assert.Equal(0.0, defaults.PanY);
        Assert.Equal(1.0, defaults.Zoom);

        ViewportState tooSmall = ViewportState.Create(10, -20, 0.01);
        Assert.Equal(10, tooSmall.PanX);
        Assert.Equal(-20, tooSmall.PanY);
        Assert.Equal(ViewportState.MinZoom, tooSmall.Zoom);

        ViewportState tooLarge = ViewportState.Create(10, -20, 25.0);
        Assert.Equal(ViewportState.MaxZoom, tooLarge.Zoom);

        ViewportState nonFinite = ViewportState.Create(double.NaN, double.PositiveInfinity, double.NaN);
        Assert.Equal(0.0, nonFinite.PanX);
        Assert.Equal(0.0, nonFinite.PanY);
        Assert.Equal(1.0, nonFinite.Zoom);
    }

    [Fact]
    public void Board_CreateRenameViewportAndGridSnap_ValidateAndUpdateState()
    {
        Board board = Board.Create("  Research Notes  ", "  Initial scratchpad  ", BaseTime);

        Assert.NotEqual(Guid.Empty, board.Id);
        Assert.Equal("Research Notes", board.Title);
        Assert.Equal("Initial scratchpad", board.Description);
        Assert.Equal(ViewportState.Default, board.Viewport);
        Assert.False(board.IsGridSnapEnabled);
        Assert.Equal(BaseTime, board.CreatedAt);
        Assert.Equal(BaseTime, board.UpdatedAt);

        Assert.Throws<ArgumentException>(() => Board.Create("   ", null, BaseTime));
        Assert.Throws<ArgumentException>(() => board.Rename("  ", BaseTime.AddMinutes(1)));

        DateTimeOffset t1 = BaseTime.AddMinutes(2);
        board.Rename("  Renamed Board  ", t1);
        Assert.Equal("Renamed Board", board.Title);
        Assert.Equal(t1, board.UpdatedAt);

        DateTimeOffset t2 = BaseTime.AddMinutes(3);
        board.UpdateViewport(new ViewportState(320.5, -140.25, 10.0), t2);
        Assert.Equal(320.5, board.Viewport.PanX);
        Assert.Equal(-140.25, board.Viewport.PanY);
        Assert.Equal(ViewportState.MaxZoom, board.Viewport.Zoom);
        Assert.Equal(t2, board.UpdatedAt);

        DateTimeOffset t3 = BaseTime.AddMinutes(4);
        board.SetGridSnap(true, t3);
        Assert.True(board.IsGridSnapEnabled);
        Assert.Equal(t3, board.UpdatedAt);
    }

    [Fact]
    public void CanvasItem_LifecycleAndVaultConversion_UpdatePropertiesProperly()
    {
        Assert.Throws<ArgumentException>(() =>
            CanvasItem.Create(Guid.Empty, CanvasItemType.Text, "Bad", CanvasRect.Create(0, 0, 100, 100), StorageMode.Inline, BaseTime));

        Guid boardId = Guid.NewGuid();
        CanvasItem item = CanvasItem.Create(
            boardId,
            CanvasItemType.Image,
            "   ",
            CanvasRect.Create(10, 20, 300, 200),
            StorageMode.ExternalLinked,
            BaseTime,
            textContent: null,
            filePath: @"C:\temp\photo.png",
            originalFileName: "photo.png",
            mimeType: "image/png",
            fileSizeBytes: 1024);

        Assert.NotEqual(Guid.Empty, item.Id);
        Assert.Equal("Untitled", item.Title);
        Assert.Equal(StorageMode.ExternalLinked, item.StorageMode);

        DateTimeOffset t1 = BaseTime.AddSeconds(10);
        item.MoveTo(45, 90, t1);
        Assert.Equal(45, item.Bounds.X);
        Assert.Equal(90, item.Bounds.Y);
        Assert.Equal(t1, item.UpdatedAt);

        DateTimeOffset t2 = BaseTime.AddSeconds(20);
        item.MoveBy(15, -10, t2);
        Assert.Equal(60, item.Bounds.X);
        Assert.Equal(80, item.Bounds.Y);
        Assert.Equal(t2, item.UpdatedAt);

        DateTimeOffset t3 = BaseTime.AddSeconds(30);
        item.Resize(20, 10, t3);
        Assert.Equal(CanvasRect.MinWidth, item.Bounds.Width);
        Assert.Equal(CanvasRect.MinHeight, item.Bounds.Height);
        Assert.Equal(t3, item.UpdatedAt);

        DateTimeOffset t4 = BaseTime.AddSeconds(40);
        item.UpdateText("Image caption underneath", t4);
        Assert.Equal("Image caption underneath", item.TextContent);
        Assert.Equal(t4, item.UpdatedAt);

        Assert.Throws<ArgumentException>(() => item.Rename(" ", BaseTime.AddSeconds(45)));
        item.Rename("  Architecture Diagram  ", BaseTime.AddSeconds(46));
        Assert.Equal("Architecture Diagram", item.Title);

        Assert.Throws<ArgumentException>(() => item.ConvertToVaultManaged("   ", 500, BaseTime.AddSeconds(50)));

        DateTimeOffset t5 = BaseTime.AddSeconds(55);
        string vaultRelPath = Path.Combine(boardId.ToString("D"), "stored.png");
        item.ConvertToVaultManaged(vaultRelPath, 4096, t5);
        Assert.Equal(StorageMode.VaultManaged, item.StorageMode);
        Assert.Equal(vaultRelPath, item.FilePath);
        Assert.Equal(4096, item.FileSizeBytes);
        Assert.Equal(t5, item.UpdatedAt);
    }

    [Fact]
    public void CanvasConnection_EnforcesSelfLinkGuardAndNormalizesLabel()
    {
        Guid boardId = Guid.NewGuid();
        Guid itemA = Guid.NewGuid();
        Guid itemB = Guid.NewGuid();

        Assert.Throws<ArgumentException>(() => CanvasConnection.Create(Guid.Empty, itemA, itemB, BaseTime));
        Assert.Throws<ArgumentException>(() => CanvasConnection.Create(boardId, Guid.Empty, itemB, BaseTime));
        Assert.Throws<ArgumentException>(() => CanvasConnection.Create(boardId, itemA, Guid.Empty, BaseTime));
        Assert.Throws<InvalidOperationException>(() => CanvasConnection.Create(boardId, itemA, itemA, BaseTime));

        CanvasConnection blankLabel = CanvasConnection.Create(boardId, itemA, itemB, BaseTime, "   ");
        Assert.Null(blankLabel.Label);

        CanvasConnection trimmedLabel = CanvasConnection.Create(boardId, itemA, itemB, BaseTime, "  depends on  ", ConnectionStyle.Dashed);
        Assert.Equal("depends on", trimmedLabel.Label);
        Assert.Equal(ConnectionStyle.Dashed, trimmedLabel.Style);

        trimmedLabel.UpdateLabel("   ");
        Assert.Null(trimmedLabel.Label);

        trimmedLabel.UpdateLabel("  supports  ");
        Assert.Equal("supports", trimmedLabel.Label);
    }

    [Fact]
    public void CanvasItem_TypographyAndColorNormalization_EnforcesBounds()
    {
        Guid boardId = Guid.NewGuid();
        CanvasItem item = CanvasItem.Create(
            boardId,
            CanvasItemType.Text,
            "Styled Note",
            CanvasRect.Create(0, 0, 260, 140),
            StorageMode.Inline,
            BaseTime,
            fontFamily: "Default",
            fontSize: 120.0,
            isBold: true,
            isItalic: true,
            textColor: " #F8FAFC ",
            backgroundColor: "  ");

        Assert.Null(item.FontFamily);
        Assert.Equal(72.0, item.FontSize);
        Assert.True(item.IsBold);
        Assert.True(item.IsItalic);
        Assert.Equal("#F8FAFC", item.TextColor);
        Assert.Null(item.BackgroundColor);

        DateTimeOffset later = BaseTime.AddMinutes(5);
        item.SetFontFamily(" Consolas ", later);
        item.SetFontSize(4.0, later);
        item.SetTextAlignment(ItemTextAlignment.Right, later);
        item.SetBackgroundColor("#1E293B", later);

        Assert.Equal("Consolas", item.FontFamily);
        Assert.Equal(8.0, item.FontSize);
        Assert.Equal(ItemTextAlignment.Right, item.TextAlignment);
        Assert.Equal("#1E293B", item.BackgroundColor);
        Assert.Equal(later, item.UpdatedAt);
    }

    [Fact]
    public void BoardFolderAndTaskFoldBorderCodeFields_BehaveCleanly()
    {
        BoardFolder folder = BoardFolder.Create("Workspaces", 1, BaseTime);
        folder.SetCollapsed(true, BaseTime.AddMinutes(1));
        Assert.True(folder.IsCollapsed);

        Board board = Board.Create("Dev Pad", null, BaseTime);
        board.MoveToFolder(folder.Id, BaseTime.AddMinutes(1));
        board.SetPinned(true, BaseTime.AddMinutes(2));
        board.SetShowCodeLineNumbers(false, BaseTime.AddMinutes(3));
        board.SetCanvasBackgroundStyle("Grid", BaseTime.AddMinutes(4));

        Assert.Equal(folder.Id, board.FolderId);
        Assert.True(board.IsPinned);
        Assert.False(board.ShowCodeLineNumbers);
        Assert.Equal("Grid", board.CanvasBackgroundStyle);

        CanvasItem codeItem = CanvasItem.Create(
            board.Id,
            CanvasItemType.Code,
            "Helper",
            CanvasRect.Create(0, 0, 320, 200),
            StorageMode.Inline,
            BaseTime,
            borderColor: " #3B82F6 ",
            codeLanguage: "csharp");

        codeItem.SetCollapsed(true, BaseTime.AddMinutes(1));
        codeItem.SetTaskDone(true, BaseTime.AddMinutes(2));
        Assert.True(codeItem.IsCollapsed);
        Assert.True(codeItem.IsTask);
        Assert.True(codeItem.IsTaskDone);

        codeItem.SetTask(false, BaseTime.AddMinutes(3));
        Assert.False(codeItem.IsTask);
        Assert.False(codeItem.IsTaskDone);
        Assert.Equal("#3B82F6", codeItem.BorderColor);
        Assert.Equal("csharp", codeItem.CodeLanguage);
    }
}
