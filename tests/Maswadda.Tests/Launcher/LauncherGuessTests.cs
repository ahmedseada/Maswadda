using Maswadda.Application.Launcher;
using Maswadda.Infrastructure.Launcher;
using Xunit;

namespace Maswadda.Tests.Launcher;

/// <summary>What a folder, a file, a shortcut or an address becomes. Nothing is run to find out.</summary>
public sealed class LauncherGuessTests : IAsyncLifetime
{
    private readonly LauncherTestFolder _folder = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _folder.DisposeAsync();

    [Fact]
    public void Projects_AreRecognised_WithTheirCommandAndPort()
    {
        _folder.AddFile("shop/api/Api.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\"/>");
        _folder.AddFile("shop/api/Properties/launchSettings.json", """{ "profiles": { "IIS": { "commandName": "IISExpress" }, "Api": { "commandName": "Project", "applicationUrl": "https://localhost:7001;http://localhost:5231" } } }""");
        _folder.AddFile("shop/api.tests/Api.Tests.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType></PropertyGroup><ItemGroup><PackageReference Include=\"Microsoft.NET.Test.Sdk\"/></ItemGroup></Project>");
        _folder.AddFile("shop/lib/Lib.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"/>");
        _folder.AddFile("shop/web/package.json", """{ "scripts": { "start": "ng serve" } }""");
        _folder.AddFile("shop/web/angular.json", """{ "projects": { "web": { "architect": { "serve": { "options": { "port": 4300 } } } } } }""");
        _folder.AddFile("shop/web/node_modules/other/package.json", """{ "scripts": { "start": "x" } }""");
        _folder.AddFile("vite/package.json", """{ "scripts": { "dev": "vite --port 5199" } }""");

        LauncherFind shop = Look("shop");
        Assert.Null(shop.File);
        Assert.Equal([("Api", "", "5231", (Guid?)LauncherGuess.DotNet), ("web", "", "4300", LauncherGuess.Node)], shop.Apps.Select(a => (a.Name, a.StartCommand, a.Port, a.TypeId)));
        LauncherApp vite = Assert.Single(Look("vite").Apps);
        Assert.Equal(("npm run dev", "5199", false), (vite.StartCommand, vite.Port, vite.IsUnsure));
    }

    [Fact]
    public void WhatIsNotCertain_IsMarked_AndTheRestHasNoCommand()
    {
        _folder.AddFile("guess/start.cmd", "echo hi");
        LauncherApp guess = Assert.Single(Look("guess").Apps);
        Assert.Equal(("start.cmd", true), (guess.StartCommand, guess.IsUnsure));
        _folder.AddFile("plain/readme.txt", "x");
        LauncherApp plain = Assert.Single(Look("plain").Apps);
        Assert.Equal((string.Empty, false), (plain.StartCommand, plain.IsUnsure));

        LauncherApp web = Assert.Single(LauncherGuess.For("https://example.com/admin", LauncherGuess.DefaultTypes).Apps);
        Assert.Equal(("example.com", (Guid?)LauncherGuess.WebAddress), (web.Name, web.TypeId));
        Assert.NotNull(Look("missing").Problem);
        Assert.NotNull(LauncherGuess.For("a\0b", LauncherGuess.DefaultTypes).Problem);
    }

    [Fact]
    public void AScriptThatStartsServices_OffersThem_OrItself()
    {
        string file = _folder.AddFile("start_env.cmd", """
            @echo off
            rem start "Old" cmd /k "old.cmd"
            start "Vault" cmd /k "D: && cd D:\Tools\Vault && start.cmd"
            start "Keycloak" cmd /k "cd /d "D:\Tools\Key cloak\bin" && kc.bat start-dev --http-port 8443"
            start "" notepad.exe
            timeout /t 5
            start "Here" /min cmd.exe /c run.bat
            start "Unknown" cmd /k "cd %HOME% && x.cmd"
            """);
        LauncherFind find = LauncherGuess.For(file, LauncherGuess.DefaultTypes);
        Assert.Equal(
            [("Vault", @"D:\Tools\Vault", "start.cmd"), ("Keycloak", @"D:\Tools\Key cloak\bin", "kc.bat start-dev --http-port 8443"), ("Here", _folder.Work, "run.bat")],
            find.Apps.Select(a => (a.Name, a.Path, a.StartCommand)));
        Assert.Equal((file, "start_env"), (find.File!.Path, find.File.Name));

        LauncherFind simple = LauncherGuess.For(_folder.AddFile("one.bat", "echo hi"), LauncherGuess.DefaultTypes);
        Assert.Equal((1, null), (simple.Apps.Count, simple.File));
    }

    [Fact]
    public void AShortcut_IsItsTarget_UnlessItAddsArguments()
    {
        string program = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var reader = new WindowsShortcutReader();
        LauncherApp plain = Assert.Single(LauncherGuess.For(Shortcut("Plain", program, ""), LauncherGuess.DefaultTypes, reader).Apps);
        Assert.Equal(("Plain", program), (plain.Name, plain.Path), StringTupleComparer);

        string file = Shortcut("Special", program, "/d /c echo hi");
        Assert.Equal((file, "/d /c echo hi"), (Assert.Single(LauncherGuess.For(file, LauncherGuess.DefaultTypes, reader).Apps).Path, reader.Read(file)!.Arguments));
    }

    private static IEqualityComparer<(string, string)> StringTupleComparer { get; } =
        EqualityComparer<(string, string)>.Create((a, b) => string.Equals(a.Item1, b.Item1, StringComparison.Ordinal) && string.Equals(a.Item2, b.Item2, StringComparison.OrdinalIgnoreCase));

    private LauncherFind Look(string folder) => LauncherGuess.For(Path.Combine(_folder.Work, folder), LauncherGuess.DefaultTypes);

    private string Shortcut(string name, string target, string arguments)
    {
        // This way of writing one does not know Arabic letters, so it gets its real folder afterwards.
        Directory.CreateDirectory(_folder.Options.DataDirectory);
        string file = Path.Combine(_folder.Options.DataDirectory, name + ".lnk");
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        dynamic link = shell.CreateShortcut(file);
        link.TargetPath = target;
        link.Arguments = arguments;
        link.WorkingDirectory = Path.GetDirectoryName(target);
        link.Save();
        string place = Path.Combine(_folder.Work, name + ".lnk");
        File.Move(file, place);
        return place;
    }
}
