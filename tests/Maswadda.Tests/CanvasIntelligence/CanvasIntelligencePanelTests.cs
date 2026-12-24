using Maswadda.Ai.Idrak.Search;
using Maswadda.App.CanvasIntelligence;
using Maswadda.Application.CanvasIntelligence;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.CanvasIntelligence;

public sealed class CanvasIntelligencePanelTests
{
    [Fact]
    public async Task Panel_OffersDuplicatesAndAutoFile_AndNothingElse()
    {
        await using PadWorkspaceHarness pad = await PadWorkspaceHarness.CreateAsync();
        using var f = new CardGraphFixture();
        CardEmbeddingIndex index = f.Index(new FakeEmbeddingPort(TopicVectors.Embed));
        using var vm = new CanvasIntelligenceViewModel(
            pad.Board,
            pad.Workspace,
            new DuplicateFinderService(f.Boards, f.Items, index, f.Rewriter, new IdrakVectorSearch()),
            new AutoFileService(f.Boards, f.Items, index, f.Rewriter, new IdrakVectorSearch()),
            f.History,
            pad.Main.Notifications,
            pad.Bus,
            pad.Settings,
            NullLogger<CanvasIntelligenceViewModel>.Instance);

        Assert.Equal(["ai.duplicates", "ai.autofile"], CanvasIntelligenceActions.ToDescriptors(vm.Actions).Select(a => a.Id));
        Assert.True(vm.IsDuplicatesTab);
        vm.OpenTab(CanvasIntelligenceViewModel.AutoFileTab);
        Assert.True(vm.IsAutoFileTab);
        Assert.False(vm.IsDuplicatesTab);
    }
}
