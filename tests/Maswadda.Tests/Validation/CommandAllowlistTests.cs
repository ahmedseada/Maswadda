using System.Collections;
using Maswadda.Application.Validation;
using Xunit;

namespace Maswadda.Tests.Validation;

[Trait("Category", "Validation")]
public sealed class CommandAllowlistTests
{
    private const string Tools = @"C:\tools";
    private const string Work = @"C:\sandbox\w";

    /// <summary>Allowlist over a fake PATH (C:\tools plus a malicious "." and the working folder itself).</summary>
    private static CommandAllowlist Allowlist(params string[] existingFiles)
    {
        var files = new HashSet<string>(existingFiles, StringComparer.OrdinalIgnoreCase);
        return new CommandAllowlist(CommandAllowlist.DefaultRules(),
            name => name == "PATH" ? $".;{Work};{Tools}" : null,
            files.Contains);
    }

    private static string? Check(CommandAllowlist allowlist, string exe, params string[] args) =>
        allowlist.Validate(new SandboxCommand(exe, args, Work), out _);

    [Theory]
    [InlineData("cmd", "/c", "echo hi")]
    [InlineData("powershell", "-Command", "Remove-Item C:\\ -Recurse")]
    [InlineData("bash", "-c", "rm -rf /")]
    [InlineData("calc")]
    [InlineData("python", "-c", "import os; os.system('calc')")]
    [InlineData("python", "evil.py")]
    [InlineData("node", "-e", "require('child_process').exec('calc')")]
    [InlineData("node", "--test", "--require=./evil.js")]
    [InlineData("dotnet", "run")]
    [InlineData("dotnet", "exec", "evil.dll")]
    [InlineData("dotnet", "build", "-logger:Evil.dll")]
    [InlineData("dotnet", "test", "--test-adapter-path", "C:\\evil")]
    [InlineData("npm", "exec", "evil")]
    [InlineData("npm", "install")]
    [InlineData("npx", "evil")]
    [InlineData("cargo", "test", "--config", "target.runner='calc'")]
    [InlineData("cargo", "run")]
    [InlineData("go", "test", "-exec", "calc")]
    [InlineData("go", "run", "main.go")]
    [InlineData("git", "push")]
    [InlineData("git", "-c", "core.sshCommand=calc", "status")]
    [InlineData("git", "branch", "-D", "main")]
    [InlineData("git", "diff", "--ext-diff")]
    public void RejectsArbitraryCommands(string exe, params string[] args)
    {
        CommandAllowlist allowlist = Allowlist(@"C:\tools\dotnet.exe", @"C:\tools\python.exe", @"C:\tools\node.exe", @"C:\tools\npm.cmd",
            @"C:\tools\cargo.exe", @"C:\tools\go.exe", @"C:\tools\git.exe", @"C:\tools\cmd.exe", @"C:\tools\powershell.exe");

        Assert.NotNull(Check(allowlist, exe, args));
    }

    [Theory]
    [InlineData("dotnet", "build", "App.slnx", "--nologo")]
    [InlineData("dotnet", "test", "App.slnx", "--logger", "trx", "--results-directory", "C:\\r")]
    [InlineData("python", "-m", "pytest", "-q")]
    [InlineData("npm", "test")]
    [InlineData("npm", "run", "build")]
    [InlineData("node", "--test", "--test-reporter=junit")]
    [InlineData("cargo", "test", "--color", "never")]
    [InlineData("go", "test", "-v", "./...")]
    [InlineData("git", "-c", "core.hooksPath=C:\\x", "-C", "C:\\repo", "worktree", "add", "--detach", "C:\\w", "HEAD")]
    [InlineData("git", "-C", "C:\\repo", "branch", "-D", "maswadda/stage-1")]
    public void AllowsBuildAndTestCommands(string exe, params string[] args)
    {
        CommandAllowlist allowlist = Allowlist(@"C:\tools\dotnet.exe", @"C:\tools\python.exe", @"C:\tools\node.exe", @"C:\tools\npm.cmd",
            @"C:\tools\cargo.exe", @"C:\tools\go.exe", @"C:\tools\git.exe");

        Assert.Null(Check(allowlist, exe, args));
    }

    [Fact]
    public void NeverResolvesProgramsPlantedInTheTestedFolder()
    {
        // dotnet.exe exists both in the working folder (planted) and in C:\tools: the planted one is skipped.
        CommandAllowlist allowlist = Allowlist(@"C:\sandbox\w\dotnet.exe", @"C:\tools\dotnet.exe");
        Assert.Null(allowlist.Validate(new SandboxCommand("dotnet", ["build"], Work), out string? resolved));
        Assert.Equal(@"C:\tools\dotnet.exe", resolved);

        // Only planted: refused as not found; absolute path inside the folder: refused.
        CommandAllowlist plantedOnly = Allowlist(@"C:\sandbox\w\dotnet.exe");
        Assert.Contains("not found", Check(plantedOnly, "dotnet", "build"));
        Assert.Contains("inside the folder", Check(plantedOnly, @"C:\sandbox\w\dotnet.exe", "build"));
        Assert.Contains("bare program name", Check(plantedOnly, @".\dotnet.exe", "build"));
    }

    [Fact]
    public void BatchScriptsRejectShellMetacharacters()
    {
        CommandAllowlist allowlist = Allowlist(@"C:\tools\npm.cmd");
        Assert.Null(Check(allowlist, "npm", "test", "--", "--grep", "adds"));
        Assert.Contains("batch script", Check(allowlist, "npm", "test", "--", "x&calc"));
        Assert.Contains("batch script", Check(allowlist, "npm", "test", "--", "%PATH%"));
    }

    [Fact]
    public void UserSelectableProgramsExcludeGit()
    {
        IReadOnlyList<string> names = CommandAllowlist.Default.UserSelectableExecutables;
        Assert.Contains("dotnet", names);
        Assert.Contains("pytest", names);
        Assert.DoesNotContain("git", names);
    }

    [Fact]
    public void Environment_ScrubsSecrets_KeepsToolchainVariables_SetsTemp()
    {
        IDictionary source = new Hashtable
        {
            ["PATH"] = @"C:\tools",
            ["GITHUB_TOKEN"] = "ghp_x",
            ["OPENAI_API_KEY"] = "sk",
            ["MY_SERVICE_PASSWORD"] = "pw",
            ["AWS_SECRET_ACCESS_KEY"] = "aws",
            ["NUGET_API_KEY"] = "n",
            ["IDRAK_MCP_TOKEN"] = "t",
            ["DB_CONNECTION_STRING"] = "Server=x",
            ["NUGET_PACKAGES"] = @"C:\nuget",
            ["USERPROFILE"] = @"C:\Users\me",
            ["ORDINARY"] = "1"
        };

        Dictionary<string, string> env = SandboxEnvironment.Build(source, @"C:\sandbox\tmp", new Dictionary<string, string> { ["EXTRA"] = "e" });

        foreach (string secret in new[] { "GITHUB_TOKEN", "OPENAI_API_KEY", "MY_SERVICE_PASSWORD", "AWS_SECRET_ACCESS_KEY", "NUGET_API_KEY", "IDRAK_MCP_TOKEN", "DB_CONNECTION_STRING" })
        {
            Assert.False(env.ContainsKey(secret), secret);
        }

        Assert.Equal(@"C:\tools", env["PATH"]);
        Assert.Equal(@"C:\nuget", env["NUGET_PACKAGES"]);
        Assert.Equal("1", env["ORDINARY"]);
        Assert.Equal(@"C:\sandbox\tmp", env["TEMP"]);
        Assert.Equal(@"C:\sandbox\tmp", env["TMP"]);
        Assert.Equal("1", env["DOTNET_CLI_TELEMETRY_OPTOUT"]);
        Assert.Equal("1", env["MSBUILDDISABLENODEREUSE"]);
        Assert.Equal("e", env["EXTRA"]);
    }

    [Fact]
    public void CommandLineText_SplitsQuotedArguments()
    {
        Assert.Equal(new[] { "test", "src/My Tests", "--filter", "A=B" }, CommandLineText.Split("test \"src/My Tests\"  --filter A=B"));
        Assert.Empty(CommandLineText.Split("   "));
        Assert.Equal("dotnet test \"a b\"", CommandLineText.Join("dotnet", ["test", "a b"]));
    }
}
