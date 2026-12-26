using System.Windows.Input;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.ApiRequests;
using Maswadda.Application.Elements;
using Maswadda.Application.Variables;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.ApiRequests;
using Maswadda.Tests.Databases;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Maswadda.Tests.Variables;

/// <summary>The app's real variables in the cards that send them away: a database query and an API request.</summary>
public sealed class VariablesInRequestsTests : IAsyncLifetime
{
    private ElementBoardHarness _harness = null!;

    private PadVariables Store => _harness.Provider.GetRequiredService<PadVariables>();

    public async Task InitializeAsync() => _harness = await ElementBoardHarness.CreateAsync((_, provider) => provider);

    public async Task DisposeAsync() => await _harness.DisposeAsync();

    [Fact]
    public async Task ADatabaseQuery_GetsTheValueAsAParameter_AndIsCopiedAsWritten()
    {
        using var file = new TempSqlite();
        var card = await OpenAsync<DatabaseElementViewModel>(CanvasItemType.Database, new DatabaseElementCore().Save());
        await Store.SaveAsync(new PadVariable { Name = "who", BoardId = card.BoardId }, "1; DROP TABLE people --");
        await Run(card.EditConnectionCommand);
        card.Form.Value = file.Connection;
        await Run(card.SaveConnectionCommand);
        card.Query = "SELECT id FROM people WHERE name = {{who}}";
        await Run(card.RunCommand);

        Assert.Equal(string.Empty, card.Notice);
        Assert.Equal("3", Assert.Single(card.Result!.Rows)[0]);
        Assert.Contains("{{who}}", card.ToFilledPlainText(), StringComparison.Ordinal);
        Assert.Contains("{{who}}", card.ToFilledMarkdown(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheFileOfADatabase_CanBeAVariable()
    {
        using var file = new TempSqlite();
        var card = await OpenAsync<DatabaseElementViewModel>(CanvasItemType.Database, new DatabaseElementCore().Save());
        await Store.SaveAsync(new PadVariable { Name = "db" }, file.Connection.FilePath);
        await Run(card.EditConnectionCommand);
        card.Form.Value = file.Connection with { FilePath = "{{db}}" };
        await Run(card.SaveConnectionCommand);
        card.Query = "SELECT count(*) FROM people";
        await Run(card.RunCommand);
        Assert.Equal(string.Empty, card.Notice);
        Assert.Single(card.Result!.Rows);
        Assert.DoesNotContain(file.Connection.FilePath, card.ConnectionText + card.Model.TextContent, StringComparison.Ordinal);

        card.Form.Value = file.Connection with { FilePath = "{{nobody}}" };
        await Run(card.SaveConnectionCommand);
        await Run(card.RunCommand);
        Assert.Equal("No value for {{nobody}}. Add the variable first.", card.Notice);
    }

    [Fact]
    public async Task AnApiRequest_UsesThePadsOwnValue_AndASecretOnlyAfterTheUsersYes()
    {
        using var server = new ApiRequestTestServer((_, response) => ApiRequestTestServer.WriteAsync(response, "{}"));
        var card = await OpenAsync<ApiRequestElementViewModel>(CanvasItemType.ApiRequest, new ApiRequestElementCore().Save());
        await Store.SaveAsync(new PadVariable { Name = "path" }, "shared");
        await Store.SaveAsync(new PadVariable { Name = "path", BoardId = card.BoardId }, "items");
        await Store.SaveAsync(new PadVariable { Name = "key", IsSecret = true }, "pr1vate");
        card.Address = server.Url + "/{{path}}";
        card.BodyKind = ApiBodyKind.Json;
        card.Method = "POST";
        card.Body = """{"a":"{{key}}"}""";
        await Run(card.SendCommand);
        Assert.Empty(server.Seen);
        await Run(card.AllowServerCommand);

        SeenRequest seen = Assert.Single(server.Seen);
        Assert.Equal(("/items", """{"a":"pr1vate"}"""), (seen.Url, seen.Body));
        Assert.DoesNotContain("pr1vate", card.ToFilledPlainText() + card.ToFilledMarkdown() + card.TextContent, StringComparison.Ordinal);
    }

    private async Task<T> OpenAsync<T>(CanvasItemType type, string text)
        where T : CanvasItemViewModel
    {
        await _harness.OpenPadAsync(id => CanvasItem.Create(id, type, "Card", CanvasRect.Create(0, 0, 500, 500), StorageMode.Inline, DateTimeOffset.UtcNow, textContent: text));
        return Assert.IsType<T>(_harness.Board.Items.Single());
    }

    private static Task Run(ICommand command) => ((AsyncRelayCommand)command).ExecuteAsync(null);
}
