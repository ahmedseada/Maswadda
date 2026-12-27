using System.Diagnostics;
using System.Runtime.InteropServices;
using Maswadda.App.Terminal;
using Maswadda.Application.Elements;
using Xunit;

namespace Maswadda.Tests.Terminal;

/// <summary>What the SSH card takes from a typed, pasted or stored text, and what ssh gets of it.</summary>
[Trait("Category", "Terminal")]
public sealed class SshCoreTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("MaswaddaSshCore_").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData("web1", "web1", "web1")]
    [InlineData("  deploy@web.example.com  ", "-l deploy web.example.com", "deploy@web.example.com")]
    [InlineData("deploy@web.example.com:2222", "-p 2222 -l deploy web.example.com", "deploy@web.example.com:2222")]
    [InlineData("deploy@corp.example@web1", "-l deploy@corp.example web1", "deploy@corp.example@web1")]
    [InlineData("root@::1", "-l root ::1", "root@::1")]
    [InlineData("root@[::1]:22", "-p 22 -l root ::1", "root@[::1]:22")]
    [InlineData("ssh -p2222 -lroot web1", "-p 2222 -l root web1", "root@web1:2222")]
    [InlineData("SSH.exe web1 -p 2222", "-p 2222 web1", "web1:2222")]
    [InlineData("ssh -L 8080:localhost:80 -J jump@gate:2200,second web1", "-J jump@gate:2200,second -L 127.0.0.1:8080:localhost:80 web1", "ssh -J jump@gate:2200,second -L 127.0.0.1:8080:localhost:80 web1")]
    [InlineData("ssh -L 127.0.0.1:8080:[::1]:80 web1", "-L 127.0.0.1:8080:[::1]:80 web1", "ssh -L 127.0.0.1:8080:[::1]:80 web1")]
    [InlineData("ssh -i '~/.ssh/id_work' web1", "-i ~/.ssh/id_work web1", "ssh -i ~/.ssh/id_work web1")]
    public void ALineOfTheUser_BecomesArguments_AndReadsBackTheSame(string line, string arguments, string shown)
    {
        SshElementData data = Parse(line);
        Assert.Equal(arguments, string.Join(' ', SshElementCore.Arguments(data with { KeepAlive = false })));
        Assert.Equal(shown, SshElementCore.Line(data));
        Assert.Equal(data, Parse(SshElementCore.Line(data)));
        Assert.Equal(data, SshElementCore.Load(Stored(data)).Data);
    }

    [Fact]
    public void AKeyPathWithSpaces_StaysOneArgument()
    {
        SshElementData data = Parse("""ssh -i "C:\My Keys\id one" bob@web1""");
        Assert.Equal(["-l", "bob", "-i", @"C:\My Keys\id one", "web1"], SshElementCore.Arguments(data with { KeepAlive = false }));
        Assert.Equal("""ssh -i "C:\My Keys\id one" bob@web1""", SshElementCore.Line(data));
    }

    [Theory]
    [InlineData("-oProxyCommand=calc")]
    [InlineData("ssh -oProxyCommand=calc web1")]
    [InlineData("ssh -o ProxyCommand=calc web1")]
    [InlineData("ssh -o StrictHostKeyChecking=no web1")]
    [InlineData("ssh -o LocalCommand=calc -o PermitLocalCommand=yes web1")]
    [InlineData("ssh -F evil.conf web1")]
    [InlineData("ssh -A web1")]
    [InlineData("ssh -D 1080 web1")]
    [InlineData("ssh -R 80:localhost:80 web1")]
    [InlineData("ssh -vvv web1")]
    [InlineData("ssh -E C:/x web1")]
    [InlineData("ssh web1 rm -rf /")]
    [InlineData("ssh web1 -oProxyCommand=calc")]
    [InlineData("ssh -- -oProxyCommand=calc")]
    [InlineData("ssh -l -oProxyCommand=calc web1")]
    [InlineData("-x@web1")]
    [InlineData("bob@-oProxyCommand=calc")]
    [InlineData("\"bob@-oProxyCommand=calc\"")]
    [InlineData("bob@web1;calc")]
    [InlineData("bob@web1&calc")]
    [InlineData("bob@web1|calc")]
    [InlineData("bob@$(calc)")]
    [InlineData("bob@`calc`")]
    [InlineData("b%ob@web1")]
    [InlineData("bob@web1%h")]
    [InlineData("\"bob smith@web1\"")]
    [InlineData("\"bob@web 1\"")]
    [InlineData("bob@web1\ncalc")]
    [InlineData("bob@web1\r\n")]
    [InlineData("bob@web\u202E1")]
    [InlineData("bob@web\01")]
    [InlineData("bob@web1:0")]
    [InlineData("bob@web1:65536")]
    [InlineData("bob@web1:22a")]
    [InlineData("bob@web1:")]
    [InlineData("bob@")]
    [InlineData("")]
    [InlineData("ssh")]
    [InlineData("ssh -p 22")]
    [InlineData("ssh web1 -p")]
    [InlineData("ssh -p 22 -p 23 web1")]
    [InlineData("ssh -l bob eve@web1")]
    [InlineData("ssh -i \\\\elsewhere\\share\\key web1")]
    [InlineData("ssh -i //elsewhere/share/key web1")]
    [InlineData("ssh -i key web1")]
    [InlineData("ssh -i C:/keys/%h web1")]
    [InlineData("ssh -i \"C:/keys/a web1")]
    [InlineData("ssh -J gate,-oProxyCommand=calc web1")]
    [InlineData("ssh -J \"gate calc\" web1")]
    [InlineData("ssh -J gate;calc web1")]
    [InlineData("ssh -L 0.0.0.0:8080:localhost:80 web1")]
    [InlineData("ssh -L *:8080:localhost:80 web1")]
    [InlineData("ssh -L 8080:local;host:80 web1")]
    [InlineData("ssh -L 8080:/run/docker.sock web1")]
    [InlineData("ssh -L 8080:localhost:80 -L 81:localhost:81 web1")]
    [InlineData("https://web1")]
    [InlineData("scp bob@web1 x")]
    public void EverythingElse_IsRefusedInPlainWords(string line)
    {
        bool isRead = SshElementCore.TryParse(line, new SshElementData(), out SshElementData? data, out string? problem);
        if (line == "bob@web1\r\n" || line == "ssh")
        {
            Assert.True(isRead); // the end of a copied line, and a server that is called ssh
            return;
        }

        Assert.False(isRead, data?.ToString());
        Assert.True(problem!.Length > 10);
    }

    [Theory]
    [InlineData("""{"host":"-oProxyCommand=calc"}""")]
    [InlineData("""{"host":"web1","user":"-oProxyCommand=calc"}""")]
    [InlineData("""{"host":"web1","port":"22 -oProxyCommand=calc"}""")]
    [InlineData("""{"host":"web1","keyFile":"\\\\elsewhere\\share\\key"}""")]
    [InlineData("""{"host":"web1","jump":"-oProxyCommand=calc"}""")]
    [InlineData("""{"host":"web1","forward":"0.0.0.0:80:localhost:80"}""")]
    [InlineData("""{"host":"web1","forward":"127.0.0.1:80:localhost:80 -oProxyCommand=calc"}""")]
    [InlineData("""{"host":"web1","afterConnect":"-oProxyCommand=calc"}""")]
    [InlineData("""{"host":"web1","afterConnect":"ls\ncalc"}""")]
    [InlineData("""{"host":"{{a}};calc"}""")]
    [InlineData("""{"user":"bob"}""")]
    [InlineData("""{"host":["web1"]}""")]
    [InlineData("web1")]
    public void AStoredTextFromOutside_WithOneBadPart_IsNoServer(string stored)
    {
        SshElementCore core = SshElementCore.Load(stored);
        Assert.True(core.IsEmpty);
        Assert.Equal(new SshElementData(), core.Data);
    }

    [Fact]
    public void AfterConnecting_TheServerGetsTheCommand_AndSshNoOption()
    {
        SshElementData data = Parse("bob@web1") with { AfterConnect = "cd /srv; echo \"a b\" \\ # note", KeepAlive = true };
        IReadOnlyList<string> arguments = SshElementCore.Arguments(data);
        Assert.Equal(["-l", "bob", "-o", "ServerAliveInterval=30", "-o", "ServerAliveCountMax=3", "-t", "web1", "--", "cd /srv; echo \"a b\" \\ # note\nexec $SHELL -l"], arguments);
        Assert.DoesNotContain(arguments, a => a.Contains("StrictHostKey", StringComparison.OrdinalIgnoreCase) || a.Contains("KnownHosts", StringComparison.OrdinalIgnoreCase));
        Assert.Throws<ArgumentException>(() => SshElementCore.Arguments(data with { Host = "{{a}}" }));
        Assert.Throws<ArgumentException>(() => SshElementCore.Arguments(data with { AfterConnect = "-oProxyCommand=calc" }));
    }

    [Theory]
    [InlineData("plain", "")]
    [InlineData("two words", "a\"b", "back\\slash", "end\\", "end with space\\", "\\\"", "a\\\\\"b c", "new\nline", "سلام")]
    public void TheLineForWindows_IsReadBackAsTheSameArguments(params string[] arguments)
    {
        string line = SshClient.CommandLine(@"C:\Program Files\x\ssh.exe", arguments);
        nint read = CommandLineToArgvW(line, out int count);
        try
        {
            string[] got = [.. Enumerable.Range(0, count).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(read, i * nint.Size))!)];
            Assert.Equal([@"C:\Program Files\x\ssh.exe", .. arguments], got);
        }
        finally
        {
            _ = LocalFree(read);
        }
    }

    /// <summary>Windows' real ssh reads the arguments with -G: it prints what it would do and connects to nothing. "-F none" keeps it from the user's settings.</summary>
    [Fact]
    public async Task TheRealSsh_UnderstandsTheArguments_AndTakesNoOptionFromTheCommand()
    {
        if (new SshClient(new SystemShellEnvironment()).Find() is not { } program)
        {
            return;
        }

        SshElementData data = Parse("ssh -p 2222 -J a@gate:22 -L 8080:db.example.com:5432 bob@web.example.com") with { AfterConnect = "x -oProxyCommand=calc" };
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string argument in (string[])["-F", "none", "-G", .. SshElementCore.Arguments(data)])
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start)!;
        string[] said = (await process.StandardOutput.ReadToEndAsync()).Split('\n', StringSplitOptions.TrimEntries);
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
        Assert.All(["user bob", "hostname web.example.com", "port 2222", "proxyjump a@gate:22", "serveraliveinterval 30", "localforward [127.0.0.1]:8080 [db.example.com]:5432", "requesttty true"], line => Assert.Contains(line, said));
        Assert.DoesNotContain(said, l => l.StartsWith("proxycommand", StringComparison.Ordinal));
        Assert.Contains(said, l => l.StartsWith("stricthostkeychecking", StringComparison.Ordinal) && l is not ("stricthostkeychecking no" or "stricthostkeychecking false" or "stricthostkeychecking off"));
    }

    [Fact]
    public async Task SavedServers_AreTheirPlainNames_AndNothingElseIsRead()
    {
        string settings = Path.Combine(_folder, "config");
        await File.WriteAllTextAsync(settings, """
            # Host commented
            Include other
            Host web1 web2 *.example.com !bad
              HostName 10.0.0.1
              User bob
              IdentityFile ~/.ssh/id_secret
            host=db
            HOST "gate" # Host after
            Host *
            Host -oProxyCommand=calc a;b
            HostKeyAlias nothing
            Match host match1
            Host web1
            """);
        await File.WriteAllTextAsync(Path.Combine(_folder, "other"), "Host included");
        var client = new SshClient(new SystemShellEnvironment(), null, settings);
        Assert.Equal(["web1", "web2", "db", "gate"], await client.SavedServersAsync());
        Assert.Empty(await new SshClient(new SystemShellEnvironment(), null, Path.Combine(_folder, "none")).SavedServersAsync());
    }

    [Fact]
    public void TheProgram_IsWindowsOwn_ThenOneOnThePath_NeverOfTheCurrentFolderOrAnotherComputer()
    {
        var pc = new Pc { Path = @".;tools;\\elsewhere\share;C:\bin;""D:\My Tools""" };
        var client = new SshClient(pc);
        Assert.Null(client.Find());
        Assert.DoesNotContain(pc.Asked, a => a.StartsWith('.') || a.StartsWith("tools", StringComparison.Ordinal) || a.StartsWith(@"\\", StringComparison.Ordinal));
        pc.Files.Add(@"D:\My Tools\ssh.exe");
        Assert.Equal(@"D:\My Tools\ssh.exe", client.Find());
        pc.Files.Add(@"C:\Windows\System32\OpenSSH\ssh.exe");
        Assert.Equal(@"C:\Windows\System32\OpenSSH\ssh.exe", client.Find());
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("bob@web1's password:", false)]
    [InlineData("Hello, only for staff\nbob@web1's password:", false)]
    [InlineData("(bob@web1) Password:", false)]
    [InlineData("Enter passphrase for key 'C:\\x':", false)]
    [InlineData("The authenticity of host 'web1' can't be established.\nED25519 key fingerprint is SHA256:x.\nThis key is not known by any other names.\nAre you sure you want to continue connecting (yes/no/[fingerprint])?", false)]
    [InlineData("Are you sure you want to continue connecting (yes/no/[fingerprint])? yes\nWarning: Permanently added 'web1' (ED25519) to the list of known hosts.", false)]
    [InlineData("bob@web1's password:\nPermission denied, please try again.", false)]
    [InlineData("bob@web1's password:\nbob@web1:~$", true)]
    [InlineData("Welcome\n$", true)]
    public void WhatSshSays_TellsWhetherItIsConnected(string screen, bool isConnected) => Assert.Equal(isConnected, SshTalk.IsConnected(screen));

    private static SshElementData Parse(string line)
    {
        Assert.True(SshElementCore.TryParse(line, new SshElementData(), out SshElementData? data, out string? problem), problem);
        return data;
    }

    private static string Stored(SshElementData data)
    {
        var core = new SshElementCore();
        core.Set(data);
        return core.Save();
    }

    private sealed class Pc : IShellEnvironment
    {
        public required string Path { get; init; }

        public HashSet<string> Files { get; } = [];

        public List<string> Asked { get; } = [];

        public bool FileExists(string path)
        {
            Asked.Add(path);
            return Files.Contains(path);
        }

        public string? GetEnvironmentVariable(string name) => name == "PATH" ? Path : null;

        public string GetFolderPath(Environment.SpecialFolder folder) => folder == Environment.SpecialFolder.Windows ? @"C:\Windows" : @"C:\Users\someone";

        public string? ReadRegistryString(string keyPath, string valueName) => null;

        public IReadOnlyList<string> GetRegistrySubKeyNames(string keyPath) => [];
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint CommandLineToArgvW(string line, out int count);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint LocalFree(nint memory);
}
