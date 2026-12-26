using System.Text.Json.Nodes;
using Maswadda.App.Elements;
using Maswadda.Application.Elements;
using Maswadda.Application.Sharing;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.Elements;
using Xunit;

namespace Maswadda.Tests.Sharing;

/// <summary>What leaves the owner's computer, searched in the messages themselves, and what a guest takes in.</summary>
public sealed class SharedCardsTests
{
    private const string Planted = "PLANTED";

    /// <summary>
    /// Every type of the registry, so a new element is covered on the day it is added: its content is planted with values
    /// under names nobody has allowed, and an unlisted type may show nothing at all.
    /// </summary>
    [Fact]
    public async Task NoSecret_Path_OtherPad_OrUserName_LeavesTheComputer_FromAnyCardType()
    {
        Guid otherPad = Guid.NewGuid(), otherCard = Guid.NewGuid();
        var types = new List<CanvasItemType>();
        await using ShareFixture owner = await ShareFixture.CreateAsync(before: async f =>
        {
            Board other = Board.Create("Salaries of everyone", null, f.Clock.UtcNow);
            await f.Boards.SaveAsync(other);
            f.Pad.UpdateDescription("private description", f.Clock.UtcNow);
            f.Pad.SetProjectFolder(@"C:\Users\private.user\project", f.Clock.UtcNow);
            f.Pad.SetAgentCommand("private-agent", f.Clock.UtcNow);
            await f.Boards.SaveAsync(f.Pad);
            string folder = Directory.CreateDirectory(Path.Combine(f.Root, "private.user")).FullName;
            foreach (ElementDefinition definition in ElementRegistry.Default.All)
            {
                CanvasItemType type = definition.Type;
                types.Add(type);
                string? text = ElementSamples.TextFor(type) ?? definition.LoadCore(null)?.Save();
                text = text?.TrimStart().StartsWith('{') == true ? Plant(JsonNode.Parse(text)!.AsObject()) : text;
                text = type switch
                {
                    CanvasItemType.Text => $"See {CardLink.To(otherPad, otherCard)} and https://bob:{Planted}@example.com/x with {{{{token}}}}",
                    CanvasItemType.Secret or CanvasItemType.BoardPortal => Planted,
                    CanvasItemType.Environment => $$"""{"environmentId":"{{otherCard}}","services":[{"command":"{{Planted}}"}]}""",
                    _ => text
                };
                string file = Path.Combine(folder, $"{type}.bin");
                await File.WriteAllTextAsync(file, "x");
                string title = type is CanvasItemType.Secret or CanvasItemType.BoardPortal ? Planted : type == CanvasItemType.FolderShortcut ? folder + @"\Sources" : type.ToString();
                await f.Items.SaveAsync(CanvasItem.Create(
                    f.Pad.Id, type, title, CanvasRect.Create(0, 0, 200, 200), StorageMode.ExternalLinked, f.Clock.UtcNow, text, filePath: file, originalFileName: file,
                    metadata: $$"""{"linkLivePage":true,"templateOutput":"{{otherCard}}","note":"{{Planted}}","direction":"rtl"}"""));
            }

            await f.Items.SaveAsync(f.NewCard("From a later version", (CanvasItemType)99, Planted));
        });
        Visitor sara = await owner.EnterAsync();
        await ShareFixture.Until(() => sara.Cards.Count == types.Count + 1, "cards are missing");

        string sent = owner.Transport.AllText;
        string[] secrets =
        [
            Planted, "private", "Salaries", otherPad.ToString(), otherCard.ToString(), owner.Pad.Id.ToString(), Path.GetFileName(owner.Root), Environment.UserName + "\\", "SELECT", "localhost",
            "octo/tools", "linkLivePage", "templateOutput"
        ];
        foreach (string secret in secrets)
        {
            int at = sent.IndexOf(secret, StringComparison.OrdinalIgnoreCase);
            Assert.True(at < 0, at < 0 ? string.Empty : $"“{secret}” was sent: {sent[Math.Max(0, at - 200)..Math.Min(sent.Length, at + 60)]}");
        }

        Assert.Contains("{{token}}", sent, StringComparison.Ordinal);
        Assert.Equal("Sources", sara.Cards.Values.Single(c => c.Of == "Folder").Title);
        SharedCard environment = sara.Cards.Values.Single(c => c.Of == "Environment");
        Assert.Equal((SharedCard.Hidden, "Environment", null), (environment.Kind, environment.Title, environment.Text));
        SharedCard secretCard = sara.Cards.Values.Single(c => c.Of == "Secret");
        Assert.Equal((SharedCard.Hidden, null, null), (secretCard.Kind, secretCard.Title, secretCard.Text));

        // An allow list: this many types show their content, and everything else, so also type 99, is a placeholder.
        Assert.Equal(26, sara.Cards.Values.Count(c => c.Kind != SharedCard.Hidden));
        Assert.Null(sara.Cards.Values.Single(c => c.Of == "Card").Title);

        static string Plant(JsonObject data)
        {
            data["password"] = Planted;
            data["sourceItemId"] = Planted;
            data["newField"] = new JsonObject { ["text"] = Planted };
            foreach (JsonObject inner in data.Select(p => p.Value).OfType<JsonArray>().SelectMany(a => a).OfType<JsonObject>().ToList())
            {
                inner["hidden"] = Planted;
            }

            return data.ToJsonString();
        }
    }

    [Fact]
    public void AGuest_TakesOnlyHarmlessCards_FromAnOwnerItDoesNotTrust()
    {
        var bad = new SharedCard
        {
            Id = Guid.NewGuid(), Kind = "Text", Title = "a\u202Eb\0c", Text = "ok", X = 1, Y = 1, W = 1e6, H = -5, Font = @"\\server\share\#Evil", Color = "url(x)", Back = "#FFAA00", Language = "../../x",
            Align = 77, Frame = "none", Direction = "up", FontSize = 1e6, File = new SharedFile("../x")
        };
        SharedCard clean = SharedCards.Clean(bad)!;
        Assert.Equal("abc", clean.Title);
        Assert.Equal((50_000d, CanvasRect.MinHeight), (clean.W, clean.H));
        Assert.Equal((null, null, "#FFAA00", null, 0, null, null, null, null), (clean.Font, clean.Color, clean.Back, clean.Language, clean.Align, clean.Frame, clean.Direction, clean.FontSize, clean.File));

        Assert.Null(SharedCards.Clean(bad with { X = double.NaN }));
        Assert.Null(SharedCards.Clean(bad with { Id = Guid.Empty }));
        foreach (string kind in new[] { "Secret", "AppShortcut", "Database", "ApiRequest", "McpTool", "11", "text", "Nothing" })
        {
            CanvasItem item = SharedCards.ToItem(SharedCards.Clean(bad with { Kind = kind })!, Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UnixEpoch, null);
            Assert.Equal((CanvasItemType.Text, SharedCards.HiddenText, null), (item.ItemType, item.TextContent, item.FilePath));
        }

        Assert.Equal(SharedCard.Hidden, SharedCards.Clean(bad with { Kind = "Link", Text = "file:///C:/Windows/notepad.exe" })!.Kind);
        Assert.Contains("\"viewMode\":\"Source\"", SharedCards.Clean(bad with { Kind = "Mermaid", Text = """{"source":"graph TD","viewMode":"Preview"}""" })!.Text);
        Assert.Contains("\"playSound\":false", SharedCards.Clean(bad with { Kind = "Timer", Text = """{"playSound":true}""" })!.Text);
        Assert.Equal(SharedCard.Hidden, SharedCards.Clean(bad with { Kind = "Table", Text = "{\"cells\":" + new string('[', 5000) })!.Kind);
        Assert.Null(SharedCards.PictureExtension("<svg onload=x>"u8));

        // Cleaning again changes nothing, so owner and guest agree.
        SharedCard code = SharedCards.Clean(bad with { Kind = "Code", Text = "    if (a)\r\n\tb();\n" })!;
        Assert.Equal("    if (a)\n\tb();", code.Text);
        Assert.Equal(code, SharedCards.Clean(code));
    }

    [Fact]
    public void ABackground_KeepsItsLook_AndLosesItsPicturesKey()
    {
        string? own = SharedBackground.Clean("""spec:{"patternId":"Grid","imageKey":"bg:0a1b.png","fit":"Tile","dim":0.4,"path":"C:\\x"}""", out string? key);
        Assert.Equal(("""spec:{"patternId":"Grid","fit":"Tile","dim":0.4}""", "bg:0a1b.png"), (own, key));
        Assert.Contains("builtin:Dawn", SharedBackground.Clean("""spec:{"imageKey":"builtin:Dawn"}""", out key));
        Assert.Null(key);
        Assert.Null(SharedBackground.Clean("spec:{", out _));
        Assert.Null(SharedBackground.Clean(@"C:\x.png", out _));
    }
}
