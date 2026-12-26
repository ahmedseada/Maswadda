using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Threading;
using Maswadda.App.Actions;
using Maswadda.App.ClaudeCode;
using Maswadda.App.Conversion;
using Maswadda.App.Elements;
using Maswadda.App.Variables;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Mcp;
using Maswadda.Application.Ports;
using Maswadda.Application.Variables;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Tests.TestDoubles;
using Maswadda.Tests.Validation;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Variables;

/// <summary>Variables on a real pad (SQLite in a temp folder): {{name}} is stored, the value is shown, copied and sent.</summary>
[OneAtATime]
public sealed class VariablesTests(ITestOutputHelper output) : IAsyncLifetime
{
    private const string Secret = "s3cr3t-value";
    private PadWorkspaceHarness _h = null!;
    private PadVariables _variables = null!;
    private Board _pad = null!;

    public async Task InitializeAsync()
    {
        _h = await PadWorkspaceHarness.CreateAsync(withAppServices: true);
        _variables = _h.Services.GetRequiredService<PadVariables>();
        _pad = await _h.CreatePadAsync("Pad");
        await _h.Main.InitializeAsync();
        await _h.Main.ShowPadAsync(_pad.Id);
    }

    public async Task DisposeAsync() => await _h.DisposeAsync();

    [Fact]
    public async Task APadsOwnVariable_WinsOverASharedOne_AndOtherPadsGetTheSharedOne()
    {
        Board other = await _h.CreatePadAsync("Other");
        await Add("host", "shared.example", shared: true);
        PadVariable own = await Add("Host", "own.example");
        await Add("only-here", "x");

        Assert.Equal("own.example / x", _variables.Fill("{{host}} / {{only-here}}", _pad.Id));
        Assert.Equal("shared.example / {{only-here}}", _variables.Fill("{{host}} / {{only-here}}", other.Id));
        // One name once in a scope, whatever its case; sharing over an existing one needs a clear yes.
        await Assert.ThrowsAsync<InvalidOperationException>(() => Add("HOST", "again"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _variables.SaveAsync(own with { BoardId = null }, null));
        await _variables.SaveAsync(own with { BoardId = null }, null, replace: true);
        Assert.Equal("own.example", _variables.Fill("{{host}}", other.Id));
        Assert.Equal(2, _variables.For(_pad.Id).Count);
    }

    [Fact]
    public async Task ASecret_IsOnlyInARequestTheUserStarts()
    {
        PadVariable token = await Add("token", Secret, secret: true);
        CanvasItemViewModel note = await Card(CanvasItemType.Text, "Key {{token}}", "Bearer {{token}}");
        CanvasItemViewModel link = await Card(CanvasItemType.Link, "Page", "https://example.com/?k={{token}}");
        string database = _h.Services.GetRequiredService<MaswaddaStorageOptions>().DatabasePath;

        VariableText request = await _variables.ResolveAsync("Bearer {{token}} {{nobody}}", _pad.Id, withSecrets: true);
        Assert.Equal(($"Bearer {Secret} {{{{nobody}}}}", true), (request.Text, request.HasSecret));
        Assert.Equal(["nobody"], request.Missing);
        VariableText shown = await _variables.ResolveAsync("Bearer {{token}}", _pad.Id, withSecrets: false);
        Assert.Equal(("Bearer {{token}}", false, 0), (shown.Text, shown.HasSecret, shown.Missing.Count));

        // On the card, in copies, prompts, AI text, MCP exports and search there is only the name.
        VariablePiece piece = note.PiecesOf(note.TextContent)!.Single(p => p.Name is not null);
        Assert.Equal(("{{token}}", true), (piece.Text, piece.IsSecret));
        _h.Board.SelectByIds([note.Id]);
        Assert.Equal("Bearer {{token}}", _h.Board.BuildCopyText(CardCopyFormat.Plain));
        string everything = string.Join('\n', _h.Board.BuildCopyText(CardCopyFormat.Markdown), CardPrompt.Build([note]).Text, note.AiContextText,
            BoardMarkdownExporter.ToMarkdown((await _h.Workspace.LoadBoardAsync(_pad.Id))!, null), token.ToString(), token.Stored);
        Assert.DoesNotContain(Secret, everything, StringComparison.Ordinal);
        Assert.Null(link.LinkTarget); // an address would show it to the browser's history

        // In the database it is encrypted, and a value that was plain before is protected too.
        PadVariable plain = await Add("later", Secret + "2");
        await _variables.SaveAsync(plain with { IsSecret = true }, null);
        await _variables.SaveAsync(token with { Name = "key" }, null);
        Assert.Equal($"{Secret} {Secret}2", (await _variables.ResolveAsync("{{key}} {{later}}", _pad.Id, withSecrets: true)).Text);
        await using var connection = new SqliteConnection($"Data Source={database};Mode=ReadOnly");
        await connection.OpenAsync();
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT group_concat(value) FROM variables;";
        Assert.DoesNotContain(Secret, (string)(await cmd.ExecuteScalarAsync())!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Storage_AnOldDatabaseOpens_AndDeletingAPadDeletesItsVariables()
    {
        using var root = new TempFolder("MswVariables");
        Board pad = Board.Create("Old pad", null, DateTimeOffset.UtcNow);
        string database;
        await using (ServiceProvider first = Services(root.Path))
        {
            await first.InitializeMaswaddaStorageAsync();
            database = first.GetRequiredService<MaswaddaStorageOptions>().DatabasePath;
            await first.GetRequiredService<IBoardRepository>().SaveAsync(pad);
        }

        await ExecuteAsync(database, "DROP TABLE variables; DELETE FROM schema_migrations WHERE version IN (327, 330);"); // as the version before left it
        await using (ServiceProvider second = Services(root.Path))
        {
            await second.InitializeMaswaddaStorageAsync();
            Assert.NotNull(await second.GetRequiredService<IBoardRepository>().GetByIdAsync(pad.Id));
            PadVariables store = second.GetRequiredService<PadVariables>();
            await store.SaveAsync(new PadVariable { Name = "اسم_العميل", BoardId = pad.Id, Description = " who " }, "شركة النور");
            await store.SaveAsync(new PadVariable { Name = "all" }, "1");
        }

        await using ServiceProvider third = Services(root.Path);
        await third.InitializeMaswaddaStorageAsync();
        PadVariables loaded = third.GetRequiredService<PadVariables>();
        Assert.Equal("مرحبا شركة النور", loaded.Fill("مرحبا {{اسم_العميل}}", pad.Id));
        Assert.Equal("who", loaded.Find("اسم_العميل", pad.Id)!.Description);
        await third.GetRequiredService<IBoardRepository>().DeleteAsync(pad.Id);
        Assert.Equal(1L, await ExecuteAsync(database, "SELECT COUNT(*) FROM variables;"));
    }

    [Fact]
    public async Task UnknownNames_AndTemplateCode_StayAsWritten()
    {
        await Add("name", "Sara");
        const string Vue = "<p>{{ name }}</p> {{ user.name | upper }} {{#if name}} {% if x %}";
        CanvasItemViewModel code = await Card(CanvasItemType.Code, "View", Vue);
        CanvasItemViewModel note = await Card(CanvasItemType.Text, "Note", "x^{{2}} {{ user | upper }} {{unknown}} {{ name }}");

        Assert.Equal("x^{{2}} {{ user | upper }} {{unknown}} Sara", note.ToFilledPlainText());
        Assert.Contains(Vue, code.ToFilledMarkdown(), StringComparison.Ordinal);
        Assert.Contains(Vue, CardPrompt.Build([code]).Text, StringComparison.Ordinal);
        Assert.Equal(Vue, code.TextContent);

        ActionDescriptor copy = code.GetActions(new ElementActionContext(_h.Board, true, true)).Single(a => a.Id == "code.copyFilled");
        copy.Command!.Execute(null);
        Assert.Equal(Vue.Replace("{{ name }}", "Sara", StringComparison.Ordinal), _h.Services.GetRequiredService<IClipboardPort>() is FakeClipboardPort c ? c.LastSetText : null);
    }

    [Fact]
    public async Task CopyAndSend_FillTheValues_AlsoInFramesAndEscapedNames_AndOnlyOnce()
    {
        await Add("api_host", "a|{{port}}");
        await Add("port", "8080");
        CanvasItemViewModel note = await Card(CanvasItemType.Text, "On {{port}}", "{{api_host}}");
        Assert.Equal("a|{{port}}", note.ToFilledPlainText()); // a value never brings in another variable
        Assert.StartsWith("## On 8080", note.ToFilledMarkdown(), StringComparison.Ordinal);
        Assert.Contains("## On 8080\n\na|{{port}}", CardPrompt.Build([note]).Text, StringComparison.Ordinal);
        Assert.Equal("x a|{{port}} {{no\\_one}}", _variables.FillMarkdown("x {{api\\_host}} {{no\\_one}}", _pad.Id));
        Assert.Equal("{{api_host}}", note.Model.TextContent);
    }

    [Fact]
    public async Task ALink_IsFilledInWhenOpened_AndMustStillBeAWebAddress()
    {
        PadVariable host = await Add("host", "docs.example.com");
        var link = (LinkElementViewModel)await Card(CanvasItemType.Link, "Docs", "https://{{host}}/start");
        _h.Board.SelectByIds([link.Id]);
        _h.Board.OpenPrimaryExternalCommand.Execute(null);
        await Eventually.TrueAsync(() => _h.Shell.OpenedPaths.Count > 0);
        Assert.Equal(["https://docs.example.com/start"], _h.Shell.OpenedPaths);

        // A value can't turn the card into a way to start a program or open a file.
        var whole = (LinkElementViewModel)await Card(CanvasItemType.Link, "Any", "{{host}}");
        _h.Board.SelectByIds([whole.Id]);
        foreach (string bad in new[] { @"C:\Windows\System32\calc.exe", "file:///C:/x.exe", "javascript:alert(1)" })
        {
            host = await _variables.SaveAsync(host, bad);
            Assert.Null(whole.LinkTarget);
            _h.Board.OpenPrimaryExternalCommand.Execute(null);
        }

        Assert.Single(_h.Shell.OpenedPaths);
        await _variables.SaveAsync(host, "https://example.org/a");
        Assert.Equal("https://example.org/a", whole.LinkTarget);
    }

    [Fact]
    public async Task Rename_ChangesTheCardsOfThePad_AsOneUndoStep()
    {
        await Add("العميل", "Noor");
        CanvasItemViewModel note = await Card(CanvasItemType.Text, "For {{العميل}}", "{{ العميل }} and {{other}}");
        // A contact is stored as JSON, which writes Arabic letters as \u0627.
        CanvasItemViewModel contact = await Card(CanvasItemType.Contact, "Contact", new ContactElementCore(new ContactElementData { Name = "{{العميل}}", Notes = "é" }).Save());
        CanvasItemViewModel folder = await Card(CanvasItemType.FolderShortcut, "Folder", @"C:\{{العميل}}");
        Assert.Equal([2, 1], _h.Board.UsesOf("العميل").Select(u => u.Count));

        Assert.Equal(2, await _h.Board.RenameVariableInCardsAsync("العميل", "الزبون"));
        Assert.Equal(("For {{الزبون}}", "{{الزبون}} and {{other}}"), (note.Title, note.TextContent));
        Assert.Equal("{{الزبون}}", ContactElementCore.Load(contact.TextContent).Name);
        Assert.Equal(@"C:\{{العميل}}", folder.TextContent);
        Assert.Equal(contact.TextContent, (await _h.Items.GetByIdAsync(contact.Id))!.TextContent);

        await _h.Board.UndoAsync();
        Assert.Equal(("For {{العميل}}", "{{ العميل }} and {{other}}"), (note.Title, note.TextContent));
        Assert.Equal("{{العميل}}", ContactElementCore.Load(contact.TextContent).Name);
    }

    [Fact]
    public async Task AChange_IsToldOnlyToCardsThatMayUseIt()
    {
        CanvasItemViewModel uses = await Card(CanvasItemType.Text, "A", "v{{version}}");
        CanvasItemViewModel plain = await Card(CanvasItemType.Text, "B", "no variables } } { {");
        await Add("version", "1.2");
        Assert.Equal((1, 0), (uses.VariablesVersion, plain.VariablesVersion));
        Assert.Equal("v1.2", uses.Filled(uses.TextContent));
    }

    [Fact]
    public Task TheReadView_ShowsAndUpdatesTheValue_AndATextBoxShowsItWithoutTheKeyboard() => OnUi(async () =>
    {
        PadVariable version = await Add("version", "1.2");
        await Add("key", Secret, secret: true);
        CanvasItemViewModel card = await Card(CanvasItemType.Text, "A", "v{{version}} {{key}}");
        var block = new TextBlock();
        VariableView.SetText(block, card.TextContent); // before the card is known, as in a template
        Assert.Equal("v{{version}} {{key}}", block.Text);
        ElementChrome.SetOwner(block, card);
        Assert.Equal(["v", "1.2", " ", "{{key}}"], block.Inlines.OfType<Run>().Take(4).Select(r => r.Text));
        Assert.Equal("{{version}}", block.Inlines.OfType<Run>().ElementAt(1).ToolTip);
        await _variables.SaveAsync(version, "2.0");
        await Until(() => Shown(block).StartsWith("v2.0 {{key}}", StringComparison.Ordinal));

        var box = new TextBox { Text = "v{{version}}" };
        ElementChrome.SetOwner(box, card);
        VariableView.SetInEditor(box, true);
        Assert.True(VariableView.GetHasValues(box));
        Assert.Equal("v{{version}}", box.Text); // the text itself never changes
        await _variables.DeleteAsync(version.Id);
        await Until(() => !VariableView.GetHasValues(box) && Shown(block).StartsWith("v{{version}} ", StringComparison.Ordinal));

        box.Text = "at {{ke}}";
        box.CaretIndex = 7;
        VariableOffer.Insert(box, "key");
        Assert.Equal(("at {{key}}", 10), (box.Text, box.CaretIndex));
        Assert.Null(VariableOffer.Typed("{{a}} b", 7));
        Assert.Equal(string.Empty, VariableOffer.Typed("a {{", 4));
    });

    [Fact]
    public Task TheWindow_AsksBeforeReplacing_RenamesInCards_AndKeepsASecretHidden() => OnUi(async () =>
    {
        await Add("host", "shared", shared: true);
        await Add("url", "own");
        CanvasItemViewModel card = await Card(CanvasItemType.Text, "A", "{{url}}");
        using var vm = new VariablesViewModel(_variables, _h.Board, ex => throw ex);
        vm.Selected = vm.Rows.Single(r => r.Name == "url");
        Assert.Equal(("1 card", "A"), (vm.Selected.Used, vm.Uses.Single().Title));

        vm.IsShared = true;
        vm.Name = "host";
        Task save = Run(vm.SaveCommand);
        Assert.Contains("Replace it for all pads?", vm.Question, StringComparison.Ordinal);
        vm.NoCommand.Execute(null);
        await save;
        Assert.Equal("shared", _variables.InScope("host", null)!.Stored);

        vm.IsShared = false;
        vm.Name = "address";
        save = Run(vm.SaveCommand);
        await Until(() => vm.Question is not null);
        Assert.StartsWith("1 card on this pad still says {{url}}. Change to {{address}}?", vm.Question, StringComparison.Ordinal);
        vm.YesCommand.Execute(null);
        await save;
        Assert.Equal("{{address}}", card.TextContent);

        vm.IsSecret = true;
        vm.Value = Secret;
        await Run(vm.SaveCommand);
        Assert.True(vm.IsKept);
        Assert.Null(vm.Value);
        Assert.DoesNotContain(Secret, vm.Rows.Single(r => r.Name == "address").Value, StringComparison.Ordinal);
        vm.RevealCommand.Execute(null);
        Assert.Equal(Secret, vm.Value);

        Task<string?> made = vm.NewFromSelectionAsync("from a card");
        vm.Name = "1 bad name";
        await Run(vm.SaveCommand);
        Assert.StartsWith("A name starts with a letter", vm.Message, StringComparison.Ordinal);
        vm.Name = "good";
        await Run(vm.SaveCommand);
        Assert.Equal("good", await made);

        Task delete = Run(vm.DeleteCommand);
        Assert.StartsWith("Delete good? This can't be undone.", vm.Question, StringComparison.Ordinal);
        vm.YesCommand.Execute(null);
        await delete;
        Assert.Null(_variables.Find("good", _pad.Id));
    });

    [Fact]
    public async Task QuickWords_CompleteFirst_ThePadsOwnWins_AndNeverASecret()
    {
        async Task<PadVariable> Quick(string name, string value, bool shared = false, bool secret = false) => await _variables.SaveAsync(
            new PadVariable { Name = name, BoardId = shared ? null : _pad.Id, IsSecret = secret, IsQuickWord = true }, value);
        string[] Found(string typed, Guid? pad = null) => [.. _variables.QuickWords(typed, pad ?? _pad.Id).Select(v => $"{v.Name}={v.Stored}")];

        Board other = await _h.CreatePadAsync("Other");
        await Quick("great", "own");
        await Quick("Greet", "shared", shared: true);
        await Quick("greet-all", "all", shared: true);
        await Quick("ترحيب", "أهلا");
        await Quick("greedy", string.Empty);
        PadVariable secret = await Quick("green", Secret, secret: true);
        Assert.False(secret.IsQuickWord);

        Assert.Equal(["great=own", "Greet=shared", "greet-all=all"], Found("GR"));
        Assert.Equal(["Greet=shared", "greet-all=all"], Found("greet"));
        Assert.Equal(["Greet=shared", "greet-all=all"], Found("gr", other.Id));
        Assert.Equal(["ترحيب=أهلا"], Found("تر"));
        Assert.Empty(Found("g"));
        Assert.Empty(Found("reet"));

        // Turning one into a secret takes it off the list; the pad's own hides the shared one, also when it is no quick word.
        PadVariable own = await Add("greet", "plain");
        Assert.DoesNotContain("Greet=shared", Found("greet"));
        await _variables.SaveAsync(own with { IsQuickWord = true }, null);
        Assert.Equal("greet=plain", Found("greet")[0]);
        await _variables.SaveAsync(own with { IsQuickWord = true, IsSecret = true }, null);
        Assert.Equal(["greet-all=all"], Found("greet"));
        Assert.Equal("Greet=shared", Found("greet", other.Id)[0]);
        Assert.Equal("Dear all", _variables.Fill("Dear {{greet-all}}", other.Id));
    }

    [Fact]
    public async Task Storage_VariablesFromBeforeQuickWords_StayAsTheyAre_WithTheSwitchOff()
    {
        using var root = new TempFolder("MswQuickWords");
        string database;
        await using (ServiceProvider first = Services(root.Path))
        {
            await first.InitializeMaswaddaStorageAsync();
            database = first.GetRequiredService<MaswaddaStorageOptions>().DatabasePath;
            PadVariables store = first.GetRequiredService<PadVariables>();
            await store.SaveAsync(new PadVariable { Name = "host", Description = "who" }, "a\nb");
            await store.SaveAsync(new PadVariable { Name = "key", IsSecret = true }, Secret);
        }

        await ExecuteAsync(database, "ALTER TABLE variables DROP COLUMN is_quick_word; DELETE FROM schema_migrations WHERE version = 330;");
        await using (ServiceProvider second = Services(root.Path))
        {
            await second.InitializeMaswaddaStorageAsync();
            PadVariables store = second.GetRequiredService<PadVariables>();
            PadVariable host = store.InScope("host", null)!;
            Assert.Equal(("a\nb", "who", false), (host.Stored, host.Description, host.IsQuickWord));
            Assert.Equal(Secret, store.Reveal(store.InScope("key", null)!));
            await store.SaveAsync(host with { IsQuickWord = true }, null);
        }

        await using ServiceProvider third = Services(root.Path);
        await third.InitializeMaswaddaStorageAsync();
        Assert.Equal("a\nb", third.GetRequiredService<PadVariables>().QuickWords("host", Guid.NewGuid()).Single().Stored);
    }

    [Fact]
    public Task ASelection_BecomesAQuickWord_AndTheTextStays() => OnUi(async () =>
    {
        CanvasItemViewModel note = await Card(CanvasItemType.Text, "A", "say hello from me now");
        using var vm = new VariablesViewModel(_variables, _h.Board, ex => throw ex);
        _h.Board.NewQuickWord = text => vm.NewFromSelectionAsync(text, isQuickWord: true);
        var box = new TextBox { Text = note.TextContent };
        ActionDescriptor Save() => ConversionActions.ForSelection(_h.Board, note, box).Single(a => a.Id == "variable.quickWord");
        Assert.False(Save().IsEnabled);
        box.Select(4, 13);
        Task made = Run(Save().Command!);
        Assert.Equal(("hello from me", true), (vm.Value, vm.IsQuickWord));
        vm.Name = "g";
        await Run(vm.SaveCommand);
        Assert.Contains("at least 2 letters", vm.Message, StringComparison.Ordinal);
        vm.Name = "greet";
        await Run(vm.SaveCommand);
        await made;
        Assert.Equal("hello from me", _variables.QuickWords("greet", _pad.Id).Single().Stored);
        Assert.Equal("say hello from me now", note.TextContent);
        Assert.Equal("Quick word · This pad", vm.Selected!.Kind);

        // A secret can't be one.
        vm.IsSecret = true;
        Assert.False(vm.IsQuickWord || vm.CanBeQuickWord);
        await Run(vm.SaveCommand);
        Assert.Empty(_variables.QuickWords("greet", _pad.Id));
    });

    [Fact]
    public async Task ASelection_BecomesAVariable()
    {
        CanvasItemViewModel note = await Card(CanvasItemType.Text, "A", "server db-01 is up");
        _h.Board.NewVariable = async (value, _) => (await Add("server", value)).Name;
        await _h.Board.MakeVariableFromSelectionAsync(note, "server db-01 is up", 7, 5);
        Assert.Equal(("server {{server}} is up", "server db-01 is up"), (note.TextContent, note.ToFilledPlainText()));
        await _h.Board.UndoAsync();
        Assert.Equal("server db-01 is up", note.TextContent);
    }

    [Fact]
    public async Task TextsWithoutVariables_CostNothingWorthMeasuring()
    {
        await Add("name", "value");
        string plain = string.Join(' ', Enumerable.Repeat("some words on a card", 50)); // 1,000 characters
        string uses = plain + " {{name}}";
        Assert.Same(plain, _variables.Fill(plain, _pad.Id)); // the same text: nothing is copied
        const int Rounds = 100_000;
        double Time(string text)
        {
            var watch = Stopwatch.StartNew();
            for (int i = 0; i < Rounds; i++)
            {
                _variables.Fill(text, _pad.Id);
            }

            return watch.Elapsed.TotalNanoseconds / Rounds;
        }

        _ = Time(plain) + Time(uses);
        long before = GC.GetAllocatedBytesForCurrentThread();
        double without = Time(plain);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 1_000); // the stopwatch only
        output.WriteLine($"1,000 characters: {without:F0} ns without a variable, {Time(uses):F0} ns with one");
        Assert.True(without < 20_000, $"{without} ns"); // very wide: only a real mistake fails it
    }

    private Task<PadVariable> Add(string name, string value, bool shared = false, bool secret = false) =>
        _variables.SaveAsync(new PadVariable { Name = name, BoardId = shared ? null : _pad.Id, IsSecret = secret }, value);

    private async Task<CanvasItemViewModel> Card(CanvasItemType type, string title, string text)
    {
        CanvasItem item = CanvasItem.Create(_pad.Id, type, title, CanvasRect.Create(0, _h.Board.Items.Count * 200, 200, 100), StorageMode.Inline, _h.Clock.UtcNow, textContent: text);
        await _h.Items.SaveAsync(item);
        _h.Board.ApplyChangeToView(CanvasChangeSet.Between("Add", [], [item], [], []));
        return _h.Board.Items.Single(i => i.Id == item.Id);
    }

    private static string Shown(TextBlock block) => string.Concat(block.Inlines.OfType<Run>().Select(r => r.Text));

    private static Task Run(System.Windows.Input.ICommand command) => ((AsyncRelayCommand)command).ExecuteAsync();

    private static async Task Until(Func<bool> done)
    {
        for (int i = 0; i < 200 && !done(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(done());
    }

    /// <summary>Runs on its own UI thread; nothing is shown.</summary>
    private static Task OnUi(Func<Task> test)
    {
        var done = new TaskCompletionSource();
        var thread = new Thread(() =>
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            _ = RunAsync();
            Dispatcher.Run();

            async Task RunAsync()
            {
                try
                {
                    await test();
                    done.SetResult();
                }
                catch (Exception ex)
                {
                    done.SetException(ex);
                }
                finally
                {
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return done.Task;
    }

    private static ServiceProvider Services(string data)
    {
        ServiceCollection services = new();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = data });
        services.AddSingleton<IClipboardPort, FakeClipboardPort>();
        return services.BuildServiceProvider();
    }

    private static async Task<object?> ExecuteAsync(string database, string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={database};Pooling=False");
        await connection.OpenAsync();
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        return await cmd.ExecuteScalarAsync();
    }
}
