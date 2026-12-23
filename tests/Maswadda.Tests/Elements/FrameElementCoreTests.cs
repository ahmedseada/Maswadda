using Maswadda.Application.Elements;
using Maswadda.Domain.ValueObjects;
using Xunit;

namespace Maswadda.Tests.Elements;

[Trait("Category", "Elements")]
public sealed class FrameElementCoreTests
{
    private static readonly Guid FrameId = Guid.NewGuid();
    private static readonly CanvasRect FrameBounds = new(0, 0, 600, 400);

    [Fact]
    public void Contains_UsesTheCentreAndRequiresASmallerItem()
    {
        Assert.True(FrameElementCore.Contains(FrameBounds, new CanvasRect(500, 300, 200, 80)));   // centre (600,340) on the edge
        Assert.False(FrameElementCore.Contains(FrameBounds, new CanvasRect(550, 300, 200, 80)));  // centre outside
        Assert.False(FrameElementCore.Contains(FrameBounds, new CanvasRect(-10, -10, 620, 420))); // larger than the frame
    }

    [Fact]
    public void GetMembers_IncludesNestedFramesAndTheirContent_ButNotTheFrameItself()
    {
        Guid inner = Guid.NewGuid();
        Guid innerChild = Guid.NewGuid();
        Guid outside = Guid.NewGuid();
        FrameLayoutItem[] items =
        [
            new(FrameId, FrameBounds),
            new(inner, new CanvasRect(20, 60, 300, 200)),
            new(innerChild, new CanvasRect(40, 100, 120, 60)),
            new(outside, new CanvasRect(900, 100, 120, 60))
        ];

        IReadOnlyList<Guid> members = FrameElementCore.GetMembers(FrameId, FrameBounds, items);
        Assert.Equal([inner, innerChild], members);

        // A small frame never captures the large one that contains it.
        Assert.Equal([innerChild], FrameElementCore.GetMembers(inner, items[1].Bounds, items));
    }

    [Fact]
    public void Fold_RemembersChildren_UnfoldReturnsThem_AndItSurvivesReload()
    {
        Guid child = Guid.NewGuid();
        FrameElementCore frame = new();
        IReadOnlyList<Guid> hidden = frame.Fold(FrameId, FrameBounds, [new(child, new CanvasRect(100, 100, 100, 60))]);
        Assert.Equal([child], hidden);
        Assert.True(frame.HasHiddenChildren);

        FrameElementCore reloaded = FrameElementCore.Load(frame.Save());
        Assert.Equal([child], FrameElementCore.GetHiddenItemIds([reloaded]));

        Assert.Equal([child], reloaded.Unfold());
        Assert.False(reloaded.HasHiddenChildren);
        Assert.Empty(FrameElementCore.GetHiddenItemIds([reloaded]));
    }

    [Fact]
    public void ForgetItems_DropsDeletedChildren()
    {
        Guid keep = Guid.NewGuid();
        Guid gone = Guid.NewGuid();
        FrameElementCore frame = new(new FrameElementData { CollapsedChildIds = [keep, gone] });
        frame.ForgetItems([gone]);
        Assert.Equal([keep], frame.Data.CollapsedChildIds);
    }

    [Fact]
    public void BoundsAround_AddsPaddingAndHeaderRoom()
    {
        CanvasRect bounds = FrameElementCore.BoundsAround([new CanvasRect(100, 200, 100, 50), new CanvasRect(300, 260, 80, 60)], padding: 20, headerHeight: 40);
        Assert.Equal(new CanvasRect(80, 140, 320, 200), bounds);
        Assert.Throws<ArgumentException>(() => FrameElementCore.BoundsAround([]));
    }

    [Fact]
    public void ZIndexBehind_PlacesTheFrameBelowItsMembers()
    {
        Assert.Equal(1, FrameElementCore.ZIndexBehind([2, 5, 9], 7));
        Assert.Equal(0, FrameElementCore.ZIndexBehind([3], 0));
        Assert.Equal(4, FrameElementCore.ZIndexBehind([], 4));
    }

    [Fact]
    public void LegacySectionText_BecomesTheDescription()
    {
        FrameElementCore frame = FrameElementCore.Load("  Group related cards under this banner ");
        Assert.Equal("Group related cards under this banner", frame.Description);
        Assert.Null(FrameElementCore.Load(null).Description);
    }

    [Fact]
    public void Text_IncludesDescriptionAndMembers()
    {
        FrameElementCore frame = new();
        frame.SetDescription("Sprint 12");
        frame.SetFillColor(" #3B82F6 ");
        Assert.Equal("#3B82F6", frame.FillColor);
        Assert.Equal("Sprint 12", frame.ToPlainText());
        Assert.Equal("## Backlog\n\nSprint 12", frame.ToMarkdown("Backlog"));
        Assert.Equal("## Backlog\n\nSprint 12\n\n- [ ] A\n\n### Note\n\nB", frame.ToMarkdown("Backlog", ["- [ ] A", "  ", "### Note\n\nB"]));
        Assert.Equal("Sprint 12\n\nA", frame.ToPlainText(["A"]));
    }
}
