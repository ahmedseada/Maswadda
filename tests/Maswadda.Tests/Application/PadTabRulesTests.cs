using Maswadda.Application.Models;
using Xunit;

namespace Maswadda.Tests.Application;

[Trait("Category", "Application")]
public sealed class PadTabRulesTests
{
    // Strip: P0 P1 | U2 U3 U4 U5 (two pinned tabs, four unpinned).
    private static readonly bool[] Strip = [true, true, false, false, false, false];

    [Theory]
    [InlineData(PadTabCloseKind.Close, 3, 5, false, new[] { 3 })]
    [InlineData(PadTabCloseKind.Close, 0, 5, false, new int[0])]
    [InlineData(PadTabCloseKind.Close, 5, 5, true, new[] { 5 })]
    [InlineData(PadTabCloseKind.Others, 3, 5, false, new[] { 2, 4, 5 })]
    [InlineData(PadTabCloseKind.Others, 3, 5, true, new[] { 2, 4 })]
    [InlineData(PadTabCloseKind.Others, 0, 5, false, new[] { 2, 3, 4, 5 })]
    [InlineData(PadTabCloseKind.ToTheRight, 3, 5, false, new[] { 4, 5 })]
    [InlineData(PadTabCloseKind.ToTheRight, 3, 5, true, new[] { 4 })]
    [InlineData(PadTabCloseKind.ToTheRight, 3, 2, true, new[] { 4, 5 })]
    [InlineData(PadTabCloseKind.ToTheLeft, 4, 5, false, new[] { 2, 3 })]
    [InlineData(PadTabCloseKind.ToTheLeft, 4, 2, true, new[] { 3 })]
    [InlineData(PadTabCloseKind.ToTheLeft, 2, 2, false, new int[0])]
    [InlineData(PadTabCloseKind.All, 3, 5, false, new[] { 2, 3, 4, 5 })]
    [InlineData(PadTabCloseKind.All, 3, 5, true, new[] { 2, 3, 4 })]
    [InlineData(PadTabCloseKind.All, 0, 0, true, new[] { 2, 3, 4, 5 })]
    [InlineData(PadTabCloseKind.ForceAll, 3, 5, false, new[] { 0, 1, 2, 3, 4, 5 })]
    [InlineData(PadTabCloseKind.ForceAll, 3, 5, true, new[] { 0, 1, 2, 3, 4, 5 })]
    public void PlanClose_NeverClosesPinnedTabs_ExceptForceCloseAll_AndHonoursKeepCurrent(
        PadTabCloseKind kind, int anchor, int active, bool keepCurrent, int[] expected)
    {
        IReadOnlyList<int> closed = PadTabRules.PlanClose(Strip, anchor, active, kind, keepCurrent);

        Assert.Equal(expected, closed);
        if (kind != PadTabCloseKind.ForceAll)
        {
            Assert.DoesNotContain(closed, i => Strip[i]);
        }
    }

    [Fact]
    public void PlanClose_WithoutAValidAnchor_OnlyAllAndForceAllDoAnything()
    {
        Assert.Empty(PadTabRules.PlanClose(Strip, -1, 5, PadTabCloseKind.Others, false));
        Assert.Empty(PadTabRules.PlanClose(Strip, 9, 5, PadTabCloseKind.Close, false));
        Assert.Equal([2, 3, 4, 5], PadTabRules.PlanClose(Strip, -1, 5, PadTabCloseKind.All, false));
        Assert.Equal(6, PadTabRules.PlanClose(Strip, -1, -1, PadTabCloseKind.ForceAll, false).Count);
        Assert.Empty(PadTabRules.PlanClose([], -1, -1, PadTabCloseKind.ForceAll, false));
    }

    [Fact]
    public void ChooseActiveAfterClose_KeepsActive_ElseAnchor_ElseNearestRight_ElseLeft_ElseNone()
    {
        Assert.Equal(5, PadTabRules.ChooseActiveAfterClose(6, [2, 3], active: 5, anchor: 4));
        Assert.Equal(3, PadTabRules.ChooseActiveAfterClose(6, [4, 5], active: 5, anchor: 3));
        Assert.Equal(4, PadTabRules.ChooseActiveAfterClose(6, [3], active: 3, anchor: 3));
        Assert.Equal(4, PadTabRules.ChooseActiveAfterClose(6, [5], active: 5, anchor: 5));
        Assert.Equal(1, PadTabRules.ChooseActiveAfterClose(6, [2, 3, 4, 5], active: 4, anchor: 3));
        Assert.Equal(-1, PadTabRules.ChooseActiveAfterClose(3, [0, 1, 2], active: 1, anchor: 1));
        Assert.Equal(0, PadTabRules.ChooseActiveAfterClose(3, [1, 2], active: -1, anchor: -1));
    }

    [Fact]
    public void PlanMove_StaysInsideEachZone()
    {
        Assert.Equal(4, PadTabRules.PlanMove(Strip, from: 2, target: 4, after: true));
        Assert.Equal(3, PadTabRules.PlanMove(Strip, from: 2, target: 4, after: false));
        Assert.Equal(2, PadTabRules.PlanMove(Strip, from: 5, target: 2, after: false));
        Assert.Equal(0, PadTabRules.PlanMove(Strip, from: 1, target: 0, after: false));
        Assert.Null(PadTabRules.PlanMove(Strip, from: 2, target: 1, after: false));   // unpinned before a pinned tab
        Assert.Null(PadTabRules.PlanMove(Strip, from: 0, target: 3, after: true));    // pinned into the unpinned zone
        Assert.Null(PadTabRules.PlanMove(Strip, from: 3, target: 2, after: true));    // already right after it
        Assert.Null(PadTabRules.PlanMove(Strip, from: 3, target: 3, after: false));
    }

    [Fact]
    public void PlanMoveToZoneEnd_AndClampToZone_RespectThePinnedZone()
    {
        Assert.Equal(5, PadTabRules.PlanMoveToZoneEnd(Strip, 2));
        Assert.Null(PadTabRules.PlanMoveToZoneEnd(Strip, 5));
        Assert.Equal(1, PadTabRules.PlanMoveToZoneEnd(Strip, 0));
        Assert.Null(PadTabRules.PlanMoveToZoneEnd(Strip, 1));

        Assert.Equal(2, PadTabRules.ClampToZone(Strip, 0, isPinned: false));
        Assert.Equal(6, PadTabRules.ClampToZone(Strip, 40, isPinned: false));
        Assert.Equal(2, PadTabRules.ClampToZone(Strip, 5, isPinned: true));
        Assert.Equal(1, PadTabRules.ClampToZone(Strip, 1, isPinned: true));
        Assert.Equal(2, PadTabRules.PinnedCount(Strip));
    }

    [Fact]
    public void KeyboardSwitching_IsPositional_AndWraps()
    {
        Assert.Equal(1, PadTabRules.Cycle(3, 0, 1));
        Assert.Equal(0, PadTabRules.Cycle(3, 2, 1));
        Assert.Equal(2, PadTabRules.Cycle(3, 0, -1));
        Assert.Equal(0, PadTabRules.Cycle(3, -1, 1));
        Assert.Equal(-1, PadTabRules.Cycle(0, 0, 1));

        Assert.Equal(0, PadTabRules.IndexForNumber(5, 1));
        Assert.Equal(4, PadTabRules.IndexForNumber(5, 5));
        Assert.Equal(-1, PadTabRules.IndexForNumber(5, 6));
        Assert.Equal(4, PadTabRules.IndexForNumber(5, 9));
        Assert.Equal(11, PadTabRules.IndexForNumber(12, 9));
        Assert.Equal(7, PadTabRules.IndexForNumber(12, 8));
        Assert.Equal(-1, PadTabRules.IndexForNumber(0, 9));
    }

    [Fact]
    public void ClosedTabStack_PopsNewestFirst_SkipsDeletedPads_IsCapped_AndForgetsDeletedPads()
    {
        var stack = new ClosedPadTabStack();
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid();
        stack.Push(new ClosedPadTab { PadId = a, Index = 0, Back = [c] });
        stack.Push(new ClosedPadTab { PadId = b, Index = 1 });
        stack.Push(new ClosedPadTab { PadId = c, Index = 2 });

        Assert.Equal(b, stack.Pop(id => id != c)!.PadId);   // c was deleted: skipped and dropped
        Assert.Equal(1, stack.Count);

        stack.ForgetPad(c);
        Assert.Empty(stack.MostRecentFirst[0].Back);
        stack.ForgetPad(a);
        Assert.Null(stack.Pop(_ => true));

        for (int i = 0; i < ClosedPadTabStack.Capacity + 5; i++)
        {
            stack.Push(new ClosedPadTab { PadId = Guid.NewGuid(), Index = i });
        }

        Assert.Equal(ClosedPadTabStack.Capacity, stack.Count);
        Assert.Equal(ClosedPadTabStack.Capacity + 4, stack.MostRecentFirst[0].Index);
        Assert.Equal(5, stack.OldestFirst[0].Index);
    }
}
