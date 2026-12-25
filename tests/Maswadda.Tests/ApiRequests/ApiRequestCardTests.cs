using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.ApiRequests;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Mcp.Tools;
using Maswadda.Application.Ports;
using Maswadda.Application.Variables;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.Security;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.ApiRequests;

/// <summary>The card on a real board (SQLite and secret files in a temp folder), against a loopback server.</summary>
public sealed class ApiRequestCardTests : IAsyncLifetime
{
    private const string Private = "pr1vate";
    private readonly FakeClipboardPort _clipboard = new();
    private readonly FakeVariables _variables = new();
    private readonly ApiRequestTestServer _server = new((_, response) => ApiRequestTestServer.WriteAsync(response, $$"""{"echo":"{{Private}}-answer"}"""));
    private ElementBoardHarness _harness = null!;
    private ApiRequestElementViewModel _card = null!;

    public async Task InitializeAsync()
    {
        _harness = await ElementBoardHarness.CreateAsync((_, provider) => new DictionaryServiceProvider(provider).Add<IClipboardPort>(_clipboard).Add<IVariableResolver>(_variables));
        await _harness.OpenPadAsync(id => CanvasItem.Create(id, CanvasItemType.ApiRequest, "Request", CanvasRect.Create(0, 0, 480, 540), StorageMode.Inline, DateTimeOffset.UtcNow, textContent: new ApiRequestElementCore().Save()));
        _card = Assert.IsType<ApiRequestElementViewModel>(_harness.Board.Items.Single());
    }

    public async Task DisposeAsync()
    {
        _server.Dispose();
        await _harness.DisposeAsync();
    }

    [Fact]
    public async Task Secrets_AreSent_ButAreNowhereInTheCard()
    {
        Assert.Empty(_server.Seen);
        _variables.Values["path"] = "items";
        _variables.Secrets["key"] = Private + "-variable";
        _card.Method = "POST";
        _card.Address = _server.Url + $"/{{{{path}}}}?api_key={Private}-query&page=1";
        AddRow(_card.HeaderList, "Cookie", Private + "-cookie");
        AddRow(_card.HeaderList, "X-Trace", "{{key}}");
        _card.SignIn = ApiSignIn.Bearer;
        _card.SignInSecret!.Input = Private + "-token";
        _card.BodyKind = ApiBodyKind.Json;
        _card.Body = """{"a":"{{key}}"}""";
        await Run(_card.SendCommand);
        Assert.Empty(_server.Seen);
        Assert.Equal(["key"], _card.Question!.Variables);
        await Run(_card.AllowServerCommand);

        Assert.Equal(string.Empty, _card.Notice);
        SeenRequest seen = Assert.Single(_server.Seen);
        Assert.Equal(("POST", $"/items?api_key={Private}-query&page=1", $$"""{"a":"{{Private}}-variable"}"""), (seen.Method, seen.Url, seen.Body));
        Assert.Equal((Private + "-cookie", Private + "-variable", $"Bearer {Private}-token"), (seen.Headers["Cookie"], seen.Headers["X-Trace"], seen.Headers["Authorization"]));
        Assert.Contains(Private, _card.Answer!.Body, StringComparison.Ordinal);
        Assert.All(_card.HeaderList.Rows, r => Assert.Equal(string.Empty, r.Secret.Input));

        await Run(_card.CopyCurlCommand);
        CanvasItem stored = (await _harness.Items.GetByIdAsync(_card.Id))!;
        string everything = string.Join('\n', stored.TextContent, stored.Title, _card.ToPlainText(), _card.ToMarkdown(), _card.SearchText, _card.AiContextText, _clipboard.LastSetText,
            CardView.From(stored).Text, DefaultCardPlainTextProvider.Instance.GetPlainText(stored), new ElementPlainTextPort(ElementRegistry.Default).PlainTextOf(stored));
        Assert.Contains("/items?api_key=YOUR_API_KEY", _clipboard.LastSetText, StringComparison.Ordinal);
        Assert.DoesNotContain(Private, everything, StringComparison.Ordinal);
        Assert.Empty(await _harness.Items.SearchAsync(Private));
        string data = _harness.Provider.GetRequiredService<MaswaddaStorageOptions>().DataDirectory;
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                await AssertNoFileHasAsync(data, Private);
                return;
            }
            catch (FileNotFoundException) when (attempt < 10)
            {
                // SQLite moved its -wal file into the database meanwhile: read all of them again.
            }
        }
    }

    private static async Task AssertNoFileHasAsync(string folder, string text)
    {
        string[] files = Directory.GetFiles(folder, "*", SearchOption.AllDirectories);
        Assert.NotEmpty(files);
        foreach (string file in files)
        {
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, System.Text.Encoding.Latin1);
            Assert.False((await reader.ReadToEndAsync()).Contains(text, StringComparison.Ordinal), Path.GetFileName(file));
        }
    }

    [Fact]
    public async Task MissingVariables_AreNamed_AndNothingIsSent()
    {
        _card.Address = _server.Url + "/{{one}}";
        AddRow(_card.HeaderList, "X-Two", "{{two}}");
        await Run(_card.SendCommand);
        Assert.Equal("Not sent. No value for: one, two.", _card.Notice);
        Assert.Empty(_server.Seen);
    }

    [Fact]
    public async Task Delete_AsksInTheCard_AndAChangeAsksAgain()
    {
        _card.Method = "DELETE";
        _card.Address = _server.Url + "/1";
        await Run(_card.SendCommand);
        Assert.True(_card.IsConfirming);
        _card.Address = _server.Url + "/2";
        await Run(_card.ConfirmSendCommand);
        Assert.True(_card.IsConfirming);
        Assert.Empty(_server.Seen);
        await Run(_card.ConfirmSendCommand);
        Assert.Equal("/2", Assert.Single(_server.Seen).Url);
        Assert.False(_card.IsConfirming);
    }

    [Fact]
    public async Task SavedSecrets_StayWithTheirServer_WhenTheStoredAddressChanges()
    {
        using var other = new ApiRequestTestServer((_, _) => Task.CompletedTask);
        _card.Address = _server.Url;
        _card.SignIn = ApiSignIn.Bearer;
        _card.SignInSecret!.Input = Private;
        await Run(_card.SendCommand);

        // Only the port is another one, and it comes from outside, as with MCP or undo.
        await ChangeStoredAsync(data => data with { Address = other.Url + "/x" });
        await Run(_card.SendCommand);
        Assert.Empty(other.Seen);
        Assert.Contains($"belong to {_server.Url}.", _card.QuestionText, StringComparison.Ordinal);
        Assert.Equal($"Use them for {other.Url}", _card.AllowLabel);

        await Run(_card.AllowServerCommand);
        Assert.Equal("Bearer " + Private, Assert.Single(other.Seen).Headers["Authorization"]);
        await Run(_card.SendCommand);
        Assert.Equal(2, other.Seen.Count);

        // They belong to the new server now, so the old one asks again; this time the user lets them go.
        await ChangeStoredAsync(data => data with { Address = _server.Url });
        await Run(_card.SendCommand);
        Assert.True(_card.HasQuestion);
        _card.ForgetForServerCommand.Execute(null);
        await Run(_card.SendCommand);
        Assert.Single(_server.Seen);
        Assert.Equal("Enter the token under Sign-in first.", _card.Notice);
        Assert.Empty(_harness.Provider.GetRequiredService<IApiSecretStore>().Keys(_card.Id));
    }

    [Fact]
    public async Task AQuestion_AllowsOnlyTheServerItShowed()
    {
        using var second = new ApiRequestTestServer((_, _) => Task.CompletedTask);
        using var third = new ApiRequestTestServer((_, _) => Task.CompletedTask);
        _variables.Values["base"] = _server.Url;
        _card.Address = "{{base}}/a";
        AddRow(_card.HeaderList, "X-Api-Key", Private);
        await Run(_card.SendCommand);
        Assert.Single(_server.Seen);

        _variables.Values["base"] = second.Url;
        await Run(_card.SendCommand);
        Assert.Equal(second.Url, _card.Question!.Server);
        _variables.Values["base"] = third.Url;
        await Run(_card.AllowServerCommand);
        Assert.Equal(third.Url, _card.Question!.Server);
        Assert.Empty(second.Seen);
        Assert.Empty(third.Seen);
    }

    [Fact]
    public async Task ASecretVariable_AsksOnceForEachServerAndEachVariable()
    {
        using var other = new ApiRequestTestServer((_, _) => Task.CompletedTask);
        _variables.Secrets["one"] = Private;
        _variables.Secrets["two"] = Private;
        _card.Address = _server.Url;
        AddRow(_card.HeaderList, "X-Trace", "{{one}}");
        await Run(_card.SendCommand);
        Assert.False(_card.CanForgetForServer);
        await Run(_card.AllowServerCommand);
        await Run(_card.SendCommand);
        Assert.Equal(2, _server.Seen.Count);

        _card.HeaderList.Rows[0].Value = "{{two}}";
        await Run(_card.SendCommand);
        Assert.Equal(["two"], _card.Question!.Variables);
        _card.HeaderList.Rows[0].Value = "{{one}}";
        _card.Address = other.Url;
        await Run(_card.SendCommand);
        Assert.Equal(["one"], _card.Question!.Variables);
        Assert.Equal(2, _server.Seen.Count);
        Assert.Empty(other.Seen);
    }

    [Fact]
    public async Task SecretsSavedBeforeAnAddress_BelongToTheFirstServer()
    {
        _card.SignIn = ApiSignIn.ApiKey;
        _card.SignInSecret!.Input = Private;
        await Run(_card.SaveCommand);
        _card.Address = _server.Url;
        await Run(_card.SendCommand);
        Assert.Single(_server.Seen);
        _card.Address = "https://localhost:" + _server.Port;
        await Run(_card.SendCommand);
        Assert.Equal([_server.Url], _card.Question!.Owners);
    }

    [Fact]
    public async Task AnAnswer_IsKeptOnlyWhenAsked_AndEncrypted()
    {
        IApiSecretStore store = _harness.Provider.GetRequiredService<IApiSecretStore>();
        _card.Address = _server.Url;
        await Run(_card.SendCommand);
        Assert.Empty(store.Keys(_card.Id));
        _card.KeepAnswer = true;
        await Run(_card.SendCommand);
        CanvasItem stored = (await _harness.Items.GetByIdAsync(_card.Id))!;
        Assert.DoesNotContain(Private, stored.TextContent, StringComparison.Ordinal);
        _harness.Board.LoadSnapshot((await _harness.Workspace.LoadBoardAsync(_card.BoardId))!);
        var opened = Assert.IsType<ApiRequestElementViewModel>(_harness.Board.Items.Single());
        Assert.Contains(Private, opened.Answer!.Body, StringComparison.Ordinal);
        Assert.Equal(2, _server.Seen.Count);
        opened.KeepAnswer = false;
        await Run(opened.SaveCommand);
        Assert.Empty(store.Keys(opened.Id));
    }

    [Fact]
    public async Task PastedCurl_FillsTheCard_WithoutSending_AndTheAnswerMakesACard()
    {
        _clipboard.SetText($"curl {_server.Url}/x -H 'X-Api-Key: {Private}-key' -H 'Accept: */*'");
        await Run(_card.PasteCurlCommand);
        Assert.Empty(_server.Seen);
        Assert.Equal(_server.Url + "/x", _card.Address);
        Assert.True(_card.HeaderList.Rows[0].Secret.IsSaved);
        await Run(_card.SendCommand);
        Assert.Equal(Private + "-key", Assert.Single(_server.Seen).Headers["X-Api-Key"]);
        await Run(_card.MakeCardCommand);
        CanvasItem made = Assert.Single(await _harness.Items.GetByBoardIdAsync(_card.BoardId), i => i.ItemType == CanvasItemType.Code);
        Assert.Equal(("json", _card.Answer!.Body), (made.CodeLanguage, made.TextContent));

        await Run(_card.RemoveRowCommand, _card.HeaderList.Rows[0]);
        Assert.Empty(_harness.Provider.GetRequiredService<IApiSecretStore>().Keys(_card.Id));
    }

    [Fact]
    public async Task SecretsOfDeletedCards_GoAwayAtTheNextStart()
    {
        IApiSecretStore store = _harness.Provider.GetRequiredService<IApiSecretStore>();
        Guid deleted = Guid.NewGuid();
        store.Set(deleted, "token", "a");
        store.Set(_card.Id, "token", "b");
        var next = new ApiSecretFileStore(_harness.Provider.GetRequiredService<MaswaddaStorageOptions>(), new DpapiSecretProtector(), _harness.Items, NullLogger<ApiSecretFileStore>.Instance);
        await next.Cleanup;
        Assert.Empty(next.Keys(deleted));
        Assert.Equal("b", next.Get(_card.Id, "token"));
    }

    [Fact]
    public void StoredText_FromElsewhere_LosesItsSecrets()
    {
        ApiRequestData data = ApiRequestElementCore.Load("""{"method":"TRACE","address":"https://u:p@h/x?token=t&a=1","headers":[{"name":"Authorization","value":"t"},null],"timeoutSeconds":-5,"query":null}""").Data;
        Assert.Equal(("GET", "https://h/x", 1), (data.Method, data.Address, data.TimeoutSeconds));
        Assert.Equal(string.Empty, Assert.Single(data.Headers).Value);
        Assert.Equal([string.Empty, "1"], data.Query.Select(q => q.Value));
        Assert.Equal(string.Empty, ApiRequestElementCore.Load("{broken").Data.Address);
    }

    /// <summary>Changes the card in the database and opens the pad again.</summary>
    private async Task ChangeStoredAsync(Func<ApiRequestData, ApiRequestData> change)
    {
        CanvasItem stored = (await _harness.Items.GetByIdAsync(_card.Id))!;
        stored.UpdateText(new ApiRequestElementCore(change(ApiRequestElementCore.Load(stored.TextContent).Data)).Save(), DateTimeOffset.UtcNow);
        await _harness.Items.SaveAsync(stored);
        _harness.Board.LoadSnapshot((await _harness.Workspace.LoadBoardAsync(_card.BoardId))!);
        _card = Assert.IsType<ApiRequestElementViewModel>(_harness.Board.Items.Single());
    }

    private static void AddRow(ApiRowList list, string name, string value)
    {
        // As typed: the value first is the harder order.
        var row = new ApiRowViewModel(new ApiRow(), isSaved: false) { Value = value };
        row.Name = name;
        list.Rows.Add(row);
    }

    private static Task Run(System.Windows.Input.ICommand command, object? parameter = null) => ((AsyncRelayCommand)command).ExecuteAsync(parameter);

    private sealed class FakeVariables : IVariableResolver
    {
        public event Action? Changed
        {
            add { }
            remove { }
        }

        public Dictionary<string, string> Values { get; } = [];

        public Dictionary<string, string> Secrets { get; } = [];

        public Task<VariableText> ResolveAsync(string? text, Guid boardId, bool withSecrets, CancellationToken ct = default)
        {
            bool hasSecret = false;
            List<string> missing = [];
            string filled = VariableSyntax.Replace(text, name =>
            {
                if (Secrets.TryGetValue(name, out string? secret))
                {
                    hasSecret |= withSecrets;
                    return withSecrets ? secret : null;
                }

                if (!Values.TryGetValue(name, out string? value))
                {
                    missing.Add(name);
                }

                return value;
            });
            return Task.FromResult(new VariableText(filled, missing, hasSecret));
        }
    }
}
