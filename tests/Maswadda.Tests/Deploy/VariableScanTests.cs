using System.Diagnostics;
using Maswadda.Application.Deploy;
using Xunit;

namespace Maswadda.Tests.Deploy;

/// <summary>Which environment variables an app reads, from its files alone.</summary>
public sealed class VariableScanTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("MaswaddaScan_").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Write(string name, string text)
    {
        string path = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>A real program with a library of its own, built here and only read.</summary>
    [Fact]
    [Trait("Category", "Integration")]
    public async Task APublishedApp_IsReadFromItsPrograms()
    {
        Write("Lib/Lib.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
        Write("Lib/Lib.cs", "namespace Lib; public static class Reads { public static string? It() => System.Environment.GetEnvironmentVariable(\"SCAN_LIBRARY\", System.EnvironmentVariableTarget.Machine); }");
        Write("App/App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><ProjectReference Include=\"../Lib/Lib.csproj\" /></ItemGroup></Project>");
        Write("App/Program.cs", """
            using System;
            Console.WriteLine(Environment.GetEnvironmentVariable("SCAN_PLAIN"));
            Console.WriteLine(Environment.ExpandEnvironmentVariables(@"%SCAN_EXPANDED%\logs and %PATH%"));
            string part = args.Length > 0 ? args[0] : "X";
            Console.WriteLine(Environment.GetEnvironmentVariable("SCAN_" + part));
            Console.WriteLine("SCAN_ONLY_TEXT");
            Func<string?> late = () => Environment.GetEnvironmentVariable("SCAN_LAMBDA") ?? Lib.Reads.It();
            Console.WriteLine(late());
            """);
        string output = Path.Combine(_root, "out");
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true, WorkingDirectory = Path.Combine(_root, "App") };
        foreach (string argument in new[] { "publish", "-c", "Release", "-o", output, "--nologo", "-nodeReuse:false" })
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start)!;
        Task<string> errors = process.StandardError.ReadToEndAsync();
        string said = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, said + await errors);

        AppVariables found = AppVariableScan.Read(DeployKind.AspNetCore, string.Empty, output);
        Assert.Equal(["ASPNETCORE_ENVIRONMENT", "SCAN_EXPANDED", "SCAN_LAMBDA", "SCAN_LIBRARY", "SCAN_PLAIN"], found.Needed.Select(n => n.Name));
        Assert.Equal(["Lib.dll"], found.Needed.Single(n => n.Name == "SCAN_LIBRARY").Where);
    }

    [Fact]
    public void TheSource_AndSettingsFiles_GiveNames_ButNoSettingKeys()
    {
        Write("App/App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />");
        Write("App/Data/Store.cs", "var x = Environment.GetEnvironmentVariable(\"FROM_CODE\"); Environment.ExpandEnvironmentVariables(\"%IN_TEXT%/%TEMP%\");");
        Write("App/obj/Other.cs", "Environment.GetEnvironmentVariable(\"FROM_OBJ\")");
        Write("App/appsettings.json", """{"ConnectionStrings":{"Shop":"Server=%DB_SERVER%;Password=${DB_PASSWORD}"},"Address":"http://x/%C3%A9/a%20b","Log":"${date} ${message}"}""");
        Write("App/appsettings.Staging.json", "{}");
        Write("App/nlog.config", "<nlog dir=\"${environment:LOG_FOLDER}\" />");
        Write("App/web.config", "<configuration><system.webServer><aspNetCore><environmentVariables><environmentVariable name=\"OWN\" value=\"1\" /><environmentVariable name=\"ASPNETCORE_PORT\" value=\"1\" /></environmentVariables></aspNetCore></system.webServer></configuration>");
        Write("App/Properties/launchSettings.json", """{"profiles":{"IIS Express":{"commandName":"IISExpress","environmentVariables":{"ASPNETCORE_ENVIRONMENT":"Other"}},"App":{"commandName":"Project","environmentVariables":{"ASPNETCORE_ENVIRONMENT":"Development","LAUNCH":"here"}}}}""");

        AppVariables found = AppVariableScan.Read(DeployKind.AspNetCore, Path.Combine(_root, "App"), null);
        Assert.Equal(["ASPNETCORE_ENVIRONMENT", "DB_PASSWORD", "DB_SERVER", "FROM_CODE", "IN_TEXT", "LAUNCH", "LOG_FOLDER", "OWN"], found.Needed.Select(n => n.Name));
        Assert.Equal(("Development", "here", "1"), (found.Launch["ASPNETCORE_ENVIRONMENT"], found.Launch["LAUNCH"], found.Own["OWN"]));
        Assert.Equal(["Production", "Staging"], found.Environments);
    }

    [Fact]
    public void AnNpmProject_GivesWhatItsBuildReads()
    {
        Write("Web/package.json", """{"name":"web","scripts":{"build":"vite build"}}""");
        Write("Web/.env.example", "# comment\nVITE_API=\nexport VITE_TITLE='x'\n");
        Write("Web/src/main.ts", "const a = import.meta.env.VITE_API, b = process.env.SITE_NAME, c = import.meta.env.MODE, d = process.env['QUOTED'];");
        Write("Web/node_modules/x/index.js", "process.env.FROM_PACKAGE");
        AppVariables found = AppVariableScan.Read(DeployKind.Static, Path.Combine(_root, "Web"), null);
        Assert.True(found.AtBuild);
        Assert.Equal(["QUOTED", "SITE_NAME", "VITE_API", "VITE_TITLE"], found.Needed.Select(n => n.Name));
        Assert.Contains("when it is built", found.Note, StringComparison.Ordinal);
    }

    [Fact]
    public void ABrokenProgram_IsNoError()
    {
        string broken = Write("a.dll", "MZ no program");
        Assert.Empty(AppVariableScan.InProgram(broken));
        Assert.Empty(AppVariableScan.InProgram(Write("b.dll", string.Empty)));
    }

    /// <summary>Real ones of every kind: most programs ask for no variable at all, some are not of .NET.</summary>
    [Fact]
    public void NoRealProgram_BreaksTheLook()
    {
        string[] programs = [.. new[] { AppContext.BaseDirectory, Path.GetDirectoryName(typeof(object).Assembly.Location)! }.SelectMany(f => Directory.EnumerateFiles(f, "*.dll"))];
        Assert.True(programs.Length > 100);
        Assert.Contains(programs.Select(p => AppVariableScan.InProgram(p)), n => n.Count > 0);
        Assert.Empty(AppVariableScan.InProgram(typeof(Xunit.Abstractions.ITestOutputHelper).Assembly.Location));
    }

    [Fact]
    public void PastedLines_AreRead()
    {
        Assert.Equal([("A", "1 2"), ("B", "x=y"), ("C", ""), ("D", "it's"), ("E", "v")], VariableRules.Parse("# c\r\nA=\"1 2\" # note\r\nexport B=x=y\nC=\nnot one\nD=\"it's\"\nE = v # note\n1X=2").Select(v => (v.Key, v.Value)));
    }

    [Theory]
    [InlineData("DB_PASSWORD", "x", true)]
    [InlineData("CONNECTION_STRING", "x", true)]
    [InlineData("SHOP_KEY", "x", true)]
    [InlineData("QUEUE", "amqp://user:pw@host/", true)]
    [InlineData("ConnectionStrings__Shop", "Server=.;User Id=a;Password=b", true)]
    [InlineData("SMTP_HOST", "mail.example.com", false)]
    [InlineData("KEYBOARD", "de", false)]
    public void Secrets_AreMarkedByThemselves(string name, string value, bool isSecret) => Assert.Equal(isSecret, VariableRules.LooksSecret(name, value));

    [Theory]
    [InlineData("Server=localhost;Database=x", true)]
    [InlineData("Server=.;Database=x", true)]
    [InlineData("http://DEV-PC:5000", true)]
    [InlineData(@"D:\Not here", true)]
    [InlineData(@"D:\There", false)]
    [InlineData("https://api.example.com/x", false)]
    [InlineData("http://DEV-PC2", false)]
    public void WhatOnlyFitsTheOtherPc_IsKnown(string value, bool isOther) => Assert.Equal(isOther, VariableRules.MeansOtherComputer(value, "DEV-PC", p => p == @"D:\There"));
}
