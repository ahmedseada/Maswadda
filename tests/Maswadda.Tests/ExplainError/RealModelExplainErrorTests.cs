using System.Diagnostics;
using System.Text;
using Maswadda.Ai.Idrak;
using Maswadda.Application.Ai;
using Maswadda.Application.CodeCheck;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.ExplainError;

/// <summary>
/// Opt-in (MASWADDA_REAL_MODELS_DIR): 12 made-up errors whose true causes were written down before the first run. A person
/// compares the answers with them; the test only checks that there is one, in the right language. MASWADDA_REAL_RESULTS names a folder for them.
/// </summary>
[Trait("Category", "RealModels")]
public sealed class RealModelExplainErrorTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"MaswaddaRealError_{Guid.NewGuid():N}");

    private static readonly (string Name, bool InArabic, string Text, string TrueCause)[] Cases =
    [
        ("C# null", false, """
            Unhandled exception. System.NullReferenceException: Object reference not set to an instance of an object.
               at Shop.Orders.OrderMapper.ToDto(Order order) in D:\work\Shop\Orders\OrderMapper.cs:line 18
               at System.Linq.Enumerable.SelectListIterator`2.ToList()
               at Shop.Orders.OrderService.GetAll() in D:\work\Shop\Orders\OrderService.cs:line 33
            """, "Something used in OrderMapper.ToDto (the order itself or a property of it) is null; look at line 18 of OrderMapper.cs."),
        ("C# service", false, """
            System.InvalidOperationException: Unable to resolve service for type 'Shop.IMailSender' while attempting to activate 'Shop.Controllers.OrdersController'.
               at Microsoft.Extensions.DependencyInjection.ActivatorUtilities.GetService(IServiceProvider sp, Type type, Type requiredBy, Boolean isDefaultParameterRequired)
               at lambda_method8(Closure, IServiceProvider, Object[])
            """, "IMailSender is not registered in the service container (dependency injection); add it in Program.cs."),
        ("C# changed list", true, """
            System.InvalidOperationException: Collection was modified; enumeration operation may not execute.
               at System.Collections.Generic.List`1.Enumerator.MoveNext()
               at Shop.Cart.RemoveEmpty() in D:\work\Shop\Cart.cs:line 57
            """, "The list is changed (an item removed) inside the foreach that goes over it; use RemoveAll or a copy."),
        ("Python key", false, """
            Traceback (most recent call last):
              File "/home/dev/report.py", line 41, in <module>
                main()
              File "/home/dev/report.py", line 29, in main
                print(row["total"])
            KeyError: 'total'
            """, "The dictionary row has no key 'total' (another name, or it is missing in the data); use row.get or look at the keys."),
        ("Python None", false, """
            Traceback (most recent call last):
              File "/home/dev/users.py", line 14, in greet
                return "Hello " + user.name.upper()
            AttributeError: 'NoneType' object has no attribute 'upper'
            """, "user.name is None (not user), so upper() can't be called; check for None or give a default."),
        ("Python module", true, """
            Traceback (most recent call last):
              File "app.py", line 3, in <module>
                import requests
            ModuleNotFoundError: No module named 'requests'
            """, "The package requests is not installed in the Python that runs (or in this virtual environment); pip install requests."),
        ("JavaScript undefined", false, """
            Uncaught TypeError: Cannot read properties of undefined (reading 'map')
                at ProductList (ProductList.jsx:12:22)
                at renderWithHooks (react-dom.development.js:16305:18)
                at mountIndeterminateComponent (react-dom.development.js:20074:13)
            """, "The list whose .map is called in ProductList is undefined at the first render, as the data is not loaded or not passed; start with [] or check first."),
        ("JavaScript port", false, """
            node:events:491
                  throw er; // Unhandled 'error' event
                  ^
            Error: listen EADDRINUSE: address already in use :::3000
                at Server.setupListenHandle [as _listen2] (node:net:1463:16)
                at listenInCluster (node:net:1511:12)
            Emitted 'error' event on Server instance at:
              code: 'EADDRINUSE', errno: -98, syscall: 'listen', address: '::', port: 3000
            """, "Another process already uses port 3000; stop it or use another port."),
        ("SQL foreign key", false, """
            Msg 547, Level 16, State 0, Line 1
            The DELETE statement conflicted with the REFERENCE constraint "FK_Orders_Customers". The conflict occurred in database "Shop", table "dbo.Orders", column 'CustomerId'.
            The statement has been terminated.
            """, "The customer still has rows in Orders that point at it; delete or move those orders first, or use cascade."),
        ("SQL group by", true, """
            Msg 8120, Level 16, State 1, Line 1
            Column 'Orders.CustomerId' is invalid in the select list because it is not contained in either an aggregate function or the GROUP BY clause.
            """, "CustomerId is selected beside an aggregate but is not in GROUP BY; add it there or aggregate it."),
        ("git push", false, """
            To https://example.com/team/shop.git
             ! [rejected]        main -> main (non-fast-forward)
            error: failed to push some refs to 'https://example.com/team/shop.git'
            hint: Updates were rejected because the tip of your current branch is behind
            hint: its remote counterpart. If you want to integrate the remote changes,
            hint: use 'git pull' before pushing again.
            """, "The remote branch has commits that the local one lacks; pull (merge or rebase) and push again, not force."),
        ("git conflict", true, """
            Auto-merging src/Cart.cs
            CONFLICT (content): Merge conflict in src/Cart.cs
            Automatic merge failed; fix conflicts and then commit the result.
            """, "Both branches changed the same lines of src/Cart.cs; choose between them in the file (the <<<<<<< marks), then git add and commit.")
    ];

    [Theory]
    [InlineData("Qwen3-1.7B")]
    [InlineData("Qwen3-8B")]
    public async Task TwelveErrors(string modelName)
    {
        if (Environment.GetEnvironmentVariable("MASWADDA_REAL_MODELS_DIR") is not { Length: > 0 } models)
        {
            return;
        }

        var services = new ServiceCollection();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = Path.Combine(_root, "Data") });
        services.AddMaswaddaIdrakAi();
        await using ServiceProvider sp = services.BuildServiceProvider();
        await sp.InitializeMaswaddaStorageAsync();
        ISettingsService settings = sp.GetRequiredService<ISettingsService>();
        await settings.SaveAsync(AppSettings.Default with { EnableAiFeatures = true, IdrakModelsDirectory = models });
        DiscoveredIdrakModel? model = sp.GetRequiredService<IdrakModelLocator>().Resolve(AiModelSlot.Chat).Candidates
            .FirstOrDefault(m => m.Path.Contains(modelName, StringComparison.OrdinalIgnoreCase));
        if (model is null)
        {
            output.WriteLine($"{modelName} is not installed.");
            return;
        }

        // As the card does it: the model is the one chosen on the card.
        var checker = new CodeTaskChecker(sp.GetRequiredService<ICodeCheckModelPort>());
        var report = new StringBuilder();
        var whole = Stopwatch.StartNew();
        await checker.ExplainErrorAsync("Error: warm up", false, model.Path);
        report.AppendLine($"{model.Path}\nloading and a first answer: {whole.Elapsed.TotalSeconds:0.0} s");
        double seconds = 0;
        int rightLanguage = 0;
        foreach ((string name, bool inArabic, string text, string cause) in Cases)
        {
            var watch = Stopwatch.StartNew();
            AiResult<CodeModelReply> reply = await checker.ExplainErrorAsync(text, inArabic, model.Path);
            seconds += watch.Elapsed.TotalSeconds;
            Assert.True(reply.IsSuccess, reply.Message);
            rightLanguage += ScriptDriftGuard.IsPrimarilyArabic(reply.Value!.Text) == inArabic ? 1 : 0;
            report.AppendLine($"\n=== {name}, {watch.Elapsed.TotalSeconds:0.0} s\nTRUE: {cause}\n{reply.Value.Text}");
        }

        report.AppendLine($"\n{modelName}: {Cases.Length} answers, {rightLanguage} in the right language, {seconds / Cases.Length:0.0} s each");
        output.WriteLine(report.ToString());
        if (Environment.GetEnvironmentVariable("MASWADDA_REAL_RESULTS") is { Length: > 0 } folder)
        {
            await File.WriteAllTextAsync(Path.Combine(folder, $"errors-{modelName}.txt"), report.ToString());
        }
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
