using System.Xml.Linq;
using Maswadda.App.Validation;
using Maswadda.Application.Validation;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Validation;

/// <summary>
/// Agent L's validation feature on the element framework: the badge lives once in ElementChrome's header and the
/// "Test results" view once in the chrome's body host, so every element gets them and no element template or the
/// canvas draws its own.
/// </summary>
public sealed class ValidationChromeTests
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace ValidationNs = "clr-namespace:Maswadda.App.Validation";

    [Fact]
    public void Badge_IsInTheChromeHeader_OnceForEveryElement_BoundToTheCardId()
    {
        XDocument chrome = XDocument.Load(RepoPaths.File("src/Maswadda.App/Elements/ElementChrome.xaml"));
        XElement header = chrome.Descendants(Presentation + "Border").Single(e => (string?)e.Attribute(Xaml + "Name") == "PART_HeaderHost");

        XElement badge = Assert.Single(header.Descendants(ValidationNs + "ValidationBadgeView"));
        Assert.Equal("{Binding Id}", (string?)badge.Attribute("ItemId"));
        Assert.Single(chrome.Descendants(ValidationNs + "ValidationBadgeView"));
        AssertNowhereElse("ValidationBadgeView");
    }

    [Fact]
    public void ResultView_IsInTheChromeBodyHost_Once_AndSuppressedWhileEditing()
    {
        XDocument chrome = XDocument.Load(RepoPaths.File("src/Maswadda.App/Elements/ElementChrome.xaml"));
        XElement bodyHost = chrome.Descendants(Presentation + "Grid").Single(e => (string?)e.Attribute(Xaml + "Name") == "PART_BodyHost");

        XElement view = Assert.Single(bodyHost.Descendants(ValidationNs + "ValidationResultCardView"));
        Assert.Equal("{Binding IsEditing}", (string?)view.Attribute("IsSuppressed"));
        Assert.Single(chrome.Descendants(ValidationNs + "ValidationResultCardView"));
        AssertNowhereElse("ValidationResultCardView");
    }

    [Fact]
    public void BadgeStore_ShowsRunning_ThenTheResult_AndMapsTheResultCard()
    {
        var store = new ValidationBadgeStore();
        Guid card = Guid.NewGuid();
        Guid resultCard = Guid.NewGuid();
        var changed = new List<Guid>();
        store.Changed += changed.Add;

        Assert.Null(store.BadgeFor(card));
        store.SetRunning(card, "dotnet test");
        Assert.Equal(ValidationBadgeTone.Running, store.BadgeFor(card)!.Tone);

        store.ClearRunning(card);
        store.Set(new StoredValidationResult(card, Guid.NewGuid(), new ValidationResult
        {
            Status = ValidationStatus.Failed,
            Target = @"C:\repo",
            Command = "dotnet test",
            Totals = new TestTotals(2, 1, 1, 0),
            Failures = [new TestFailure("T.Fails", "Expected 1", @"C:\repo\T.cs", 9)],
            StartedAt = DateTimeOffset.UtcNow
        }, resultCard));
        Assert.Equal("✖", store.BadgeFor(card)!.Glyph);
        Assert.Same(store.Get(card), store.GetByResultCard(resultCard));
        Assert.Contains(resultCard, changed);
    }

    private static void AssertNowhereElse(string control)
    {
        foreach (string xaml in Directory.EnumerateFiles(RepoPaths.File("src/Maswadda.App/Elements"), "*.xaml", SearchOption.AllDirectories)
            .Append(RepoPaths.File("src/Maswadda.App/Controls/SpatialCanvasControl.xaml")))
        {
            if (!xaml.EndsWith("ElementChrome.xaml", StringComparison.Ordinal))
            {
                Assert.DoesNotContain(control, File.ReadAllText(xaml));
            }
        }
    }
}
