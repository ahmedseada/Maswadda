using Maswadda.Application.Deploy;
using Maswadda.Infrastructure.Deploy;

namespace Maswadda.Tests.Deploy;

/// <summary>Tiny projects and pretended package managers in a temporary folder. Nothing here uses the network.</summary>
public sealed class PublishTestFolder : IDisposable
{
    /// <summary>Writes what it was called with, then a website, unless a file in the project says otherwise.</summary>
    private const string Manager = """
        @echo off
        echo NAME %*>called.txt
        if exist fail.txt (
          echo npm error a line of npm
          echo %CD%\src\main.ts:3:1 - error TS2304: Cannot find name 'x'.
          exit /b 2
        )
        if exist hang.txt (
          echo hanging
          ping -n 60 127.0.0.1 >nul
        )
        if exist nothing.txt exit /b 0
        set /p out=<out.txt
        mkdir "%out%" 2>nul
        echo NAME %*>"%out%\index.html"
        """;

    public PublishTestFolder()
    {
        Root = Directory.CreateTempSubdirectory("Maswadda Publish مشروع_").FullName;
        Directory.CreateDirectory(Path.Combine(Root, ".git")); // nothing above it is looked at
        foreach (string name in new[] { "npm", "pnpm", "yarn" })
        {
            Add($"tools/{name}.cmd", Manager.Replace("NAME", name, StringComparison.Ordinal));
        }

        Add("tools/node.cmd", "@exit /b 0");
        Publisher = new DeployPublisher($"{Path.Combine(Root, "tools")};{Environment.SystemDirectory}");
    }

    public string Root { get; }

    /// <summary>Finds only the pretended package managers.</summary>
    public DeployPublisher Publisher { get; }

    public string Add(string name, string content = "")
    {
        string path = Path.GetFullPath(Path.Combine(Root, name));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    /// <summary>A project with these scripts; <paramref name="output"/> is where the pretended manager writes the website.</summary>
    public string AddNode(string name, string scripts, string output = "dist")
    {
        Add($"{name}/out.txt", output + "\r\n");
        return Path.GetDirectoryName(Add($"{name}/package.json", $$"""{ "scripts": { {{scripts}} } }"""))!;
    }

    public string AddAngular(string name, string configurations = "\"development\": {}, \"staging\": {}, \"production\": {}", string output = "dist/shop/browser")
    {
        Add($"{name}/package.json", """{ "scripts": { "start": "ng serve", "build": "ng build" }, "dependencies": { "@angular/core": "22" } }""");
        Add($"{name}/angular.json", $$"""{ "projects": { "shop": { "projectType": "application", "root": "", "architect": { "build": { "options": { "outputPath": "dist/shop" }, "configurations": { {{configurations}} } } } }, "ui": { "projectType": "library", "root": "projects/ui" } } }""");
        Add($"{name}/out.txt", output + "\r\n");
        return Path.GetDirectoryName(Add($"{name}/node_modules/.bin/ng.cmd", Manager.Replace("NAME", "ng", StringComparison.Ordinal)))!.Replace(@"\node_modules\.bin", string.Empty, StringComparison.Ordinal);
    }

    public string AddWeb(string name, string code = "WebApplication.CreateBuilder(args).Build().Run();")
    {
        Add($"{name}/Program.cs", code);
        return Add($"{name}/{Path.GetFileName(name)}.csproj", """<Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><UseAppHost>false</UseAppHost></PropertyGroup></Project>""");
    }

    public string New(string name) => Path.Combine(Root, "published", name);

    public async Task<List<string>> PublishAsync(string source, string environment, string to, CancellationToken ct = default, DeployPublisher? with = null)
    {
        var lines = new Lines();
        await (with ?? Publisher).PublishAsync(new PublishRequest(source, environment, New(to)), lines, ct);
        return lines.All;
    }

    public void Dispose()
    {
        Publisher.Dispose();
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }

    public sealed class Lines : IProgress<string>
    {
        private readonly List<string> _all = [];

        public List<string> All
        {
            get
            {
                lock (_all)
                {
                    return [.. _all];
                }
            }
        }

        public void Report(string value)
        {
            lock (_all)
            {
                _all.Add(value);
            }
        }
    }
}
