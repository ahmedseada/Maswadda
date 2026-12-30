using Maswadda.Application.Deploy;
using Xunit;

namespace Maswadda.Tests.Deploy;

/// <summary>What can be published, and with which environments.</summary>
public sealed class PublishPlanTests : IDisposable
{
    private readonly PublishTestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void Angular_ListsTheConfigurationsOfItsBuild_ProductionFirst()
    {
        PublishPlan plan = PublishPlan.For(_folder.AddAngular("web"));
        Assert.Equal((PublishTool.Angular, "shop", DeployKind.Static), (plan.Tool, plan.Name, plan.Kind));
        Assert.Equal(["production", "development", "staging"], Names(plan));
        Assert.EndsWith(@"web\dist\shop\browser", plan.Ways[0].Outputs![0], StringComparison.Ordinal);

        // A name that a shell would read as a command is not offered.
        Assert.Equal(["production"], Names(PublishPlan.For(_folder.AddAngular("bad", "\"a & del\": {}, \"production\": {}"))));
        Assert.Equal([string.Empty], Names(PublishPlan.For(_folder.AddAngular("none", string.Empty))));
    }

    [Fact]
    public void AnAngularWorkspace_WithSeveralApps_TakesTheOneOfTheFolder()
    {
        string App(string name) => $$"""{{name}}": { "projectType": "application", "root": "projects/{{name}}", "architect": { "build": { "options": { "outputPath": { "base": "out/{{name}}", "browser": "" } }, "configurations": { "production": {} } } } }""";
        string folder = Path.GetDirectoryName(_folder.Add("work/angular.json", $$"""{ "projects": { "{{App("admin")}}, "{{App("shop")}} } }"""))!;
        _folder.Add("work/projects/admin/src/main.ts");
        Assert.Contains("several apps: admin", Assert.Throws<DeployException>(() => PublishPlan.For(folder)).Message, StringComparison.Ordinal);
        PublishPlan admin = PublishPlan.For(Path.Combine(folder, "projects", "admin"));
        Assert.Equal(("admin", folder, Path.Combine(folder, "out", "admin")), (admin.Name, admin.Folder, admin.Ways[0].Outputs![0]));
    }

    [Fact]
    public void Vite_ListsTheNamesOfItsEnvFilesAndItsScripts_AndReadsNoValue()
    {
        string folder = _folder.AddNode("vite", """ "build": "vue-tsc && vite build", "build:uat": "vite build --mode uat", "build:watch": "x", "builder": "x" """);
        foreach (string name in new[] { "", ".local", ".staging", ".staging.local", ".production", ".example", ".uat" })
        {
            _folder.Add($"vite/.env{name}", "KEY=secret");
        }

        _folder.Add("vite/vite.config.ts", "export default { build: { outDir: '../api/wwwroot' } }");
        using (File.Open(Path.Combine(folder, ".env.staging"), FileMode.Open, FileAccess.Read, FileShare.None)) // reading it would fail
        {
            PublishPlan plan = PublishPlan.For(folder);
            Assert.Equal(["production", "staging", "uat"], Names(plan));
            Assert.Equal([("build", ""), ("build", "staging"), ("build:uat", "")], plan.Ways.Select(w => (w.Script, w.Mode)));
            Assert.Equal(Path.Combine(_folder.Root, "api", "wwwroot"), plan.Ways[0].Outputs![0]);
        }
    }

    [Theory]
    [InlineData("vite build && node after.js")] // the mode would reach only the last command
    [InlineData("vite build --mode live")]
    [InlineData("webpack")]
    public void AScript_ThatCantTakeAMode_OffersNone(string build)
    {
        string folder = _folder.AddNode("app", $"\"build\": \"{build}\"");
        _folder.Add("app/.env.staging");
        Assert.Equal(["production"], Names(PublishPlan.For(folder)));
    }

    [Fact]
    public void DotNet_TakesTheOneWebProject_OrNamesTheSeveral()
    {
        string api = _folder.AddWeb("one/src/Api");
        _folder.Add("one/src/Lib/Lib.csproj", """<Project Sdk="Microsoft.NET.Sdk" />""");
        _folder.Add("one/tests/T/T.csproj", """<Project Sdk="Microsoft.NET.Sdk.Web"><ItemGroup><PackageReference Include="Microsoft.NET.Test.Sdk" /></ItemGroup></Project>""");
        string folder = Path.Combine(_folder.Root, "one");
        PublishPlan plan = PublishPlan.For(folder);
        Assert.Equal((api, "Api", DeployKind.AspNetCore), (plan.Project, plan.Name, plan.Kind));
        Assert.Equal(["Release", "Debug"], Names(plan));
        Assert.Equal(plan.Key, PublishPlan.For(api).Key);

        string admin = _folder.AddWeb("one/src/Admin");
        Assert.True(PublishPlan.CanPublish(folder)); // so that the button can say this
        Assert.Contains(@"src\Admin\Admin.csproj, src\Api\Api.csproj", Assert.Throws<DeployException>(() => PublishPlan.For(folder)).Message, StringComparison.Ordinal);
        Assert.Equal("Admin", PublishPlan.For(admin).Name);
    }

    [Fact]
    public void WhatIsNoWebProject_CantBePublished()
    {
        string tool = Path.GetDirectoryName(_folder.Add("tool/Tool.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType></PropertyGroup></Project>"""))!;
        string server = _folder.AddNode("server", "\"start\": \"node server.js\"");
        string program = _folder.Add("a.exe");
        foreach (string source in new[] { tool, server, program, Path.Combine(_folder.Root, "gone"), "https://example.com", "a\0b" })
        {
            Assert.False(PublishPlan.CanPublish(source));
            Assert.Throws<DeployException>(() => PublishPlan.For(source));
        }
    }

    private static IEnumerable<string> Names(PublishPlan plan) => plan.Ways.Select(w => w.Environment);
}
