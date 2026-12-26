using System.Text;
using Maswadda.App.Terminal;
using Xunit;

namespace Maswadda.Tests.Terminal;

[Trait("Category", "Terminal")]
public sealed class TerminalSessionServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"MaswaddaTerminalSvc_{Guid.NewGuid():N}");
    private readonly FakePtyFactory _factory = new();
    private readonly ShellProfileCatalog _catalog = new(new StaticEnvironment());

    public TerminalSessionServiceTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void TogglePanel_WithNoTabs_OpensDefaultShell()
    {
        using var service = new TerminalSessionService(_catalog, _factory, _ => null);

        service.TogglePanel();

        Assert.True(service.IsPanelOpen);
        TerminalSession session = Assert.Single(service.Sessions);
        Assert.Same(session, service.ActiveSession);
        Assert.Equal(TerminalShellKind.WindowsPowerShell, session.Profile.Kind);
        Assert.True(session.IsRunning);
        Assert.Contains("-EncodedCommand", Assert.Single(_factory.Started).Spec.CommandLine);
    }

    [Fact]
    public void TogglePanel_Twice_HidesWithoutClosingTabs()
    {
        using var service = new TerminalSessionService(_catalog, _factory, _ => null);
        service.TogglePanel();

        service.TogglePanel();

        Assert.False(service.IsPanelOpen);
        Assert.Single(service.Sessions);
        Assert.False(_factory.Started[0].IsDisposed);
    }

    [Fact]
    public void OpenAtFolder_StartsShellInThatFolderWithGridSize()
    {
        using var service = new TerminalSessionService(_catalog, _factory, _ => null) { DefaultGridSize = (90, 20) };
        CmdProfile(service, out ShellProfile cmd);

        TerminalSession? session = service.OpenAtFolder(_root, cmd);

        Assert.NotNull(session);
        FakePty pty = _factory.Started.Single();
        Assert.Equal(Path.GetFullPath(_root), pty.Spec.WorkingDirectory);
        Assert.Equal((90, 20), (pty.Columns, pty.Rows));
        Assert.Equal(TerminalShellKind.Cmd, session!.Profile.Kind);
        Assert.StartsWith("CMD · ", session.Caption);
    }

    [Fact]
    public void Close_DisposesShellAndActivatesNeighbour_LastCloseHidesPanel()
    {
        using var service = new TerminalSessionService(_catalog, _factory, _ => null);
        TerminalSession first = service.CreateSession()!;
        TerminalSession second = service.CreateSession()!;
        Assert.Same(second, service.ActiveSession);

        service.Close(second);

        Assert.True(_factory.Started[1].IsDisposed);
        Assert.Same(first, service.ActiveSession);
        Assert.True(service.IsPanelOpen);

        service.Close(first);

        Assert.True(_factory.Started[0].IsDisposed);
        Assert.Empty(service.Sessions);
        Assert.Null(service.ActiveSession);
        Assert.False(service.IsPanelOpen);
    }

    [Fact]
    public void Dispose_EndsEveryShell()
    {
        var service = new TerminalSessionService(_catalog, _factory, _ => null);
        service.CreateSession();
        service.CreateSession();

        service.Dispose();

        Assert.All(_factory.Started, pty => Assert.True(pty.IsDisposed));
    }

    [Fact]
    public void Output_IsParsedIntoSessionBuffer()
    {
        using var service = new TerminalSessionService(_catalog, _factory, _ => null);
        TerminalSession session = service.CreateSession()!;
        int outputEvents = 0;
        session.OutputReceived += (_, _) => outputEvents++;

        _factory.Started[0].Emit("PS C:\\> \u001b[32mok\u001b[0m");

        Assert.Equal("PS C:\\> ok", session.Buffer.GetScreenText());
        Assert.Equal(1, outputEvents);
    }

    [Fact]
    public void Output_SplitUtf8Sequence_IsDecodedOnce()
    {
        using var service = new TerminalSessionService(_catalog, _factory, _ => null);
        TerminalSession session = service.CreateSession()!;
        byte[] bytes = Encoding.UTF8.GetBytes("مسودة");

        _factory.Started[0].EmitBytes(bytes[..3]);
        _factory.Started[0].EmitBytes(bytes[3..]);

        Assert.Equal("مسودة", session.Buffer.GetScreenText());
    }

    [Fact]
    public void WorkingDirectoryReport_UpdatesFolderAndGitBranch()
    {
        string repo = Directory.CreateDirectory(Path.Combine(_root, "repo")).FullName;
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        File.WriteAllText(Path.Combine(repo, ".git", "HEAD"), "ref: refs/heads/main\n");
        using var service = new TerminalSessionService(_catalog, _factory, _ => null);
        TerminalSession session = service.CreateSession(workingDirectory: _root)!;
        var changed = new List<TerminalSession>();
        service.SessionStateChanged += (_, s) => changed.Add(s);

        _factory.Started[0].Emit($"\u001b]9;9;\"{repo}\"\u001b\\PS {repo}> ");

        Assert.Equal(repo, session.WorkingDirectory);
        Assert.Equal("main", session.GitBranch);
        Assert.Equal("PowerShell · repo", session.Caption);
        Assert.Contains(session, changed);

        // A checkout in the same folder is picked up on the next prompt.
        File.WriteAllText(Path.Combine(repo, ".git", "HEAD"), "ref: refs/heads/feature\n");
        _factory.Started[0].Emit($"\u001b]9;9;\"{repo}\"\u001b\\");
        Assert.Equal("feature", session.GitBranch);
    }

    /// <summary>Any program can print such a report, and only looking at the folder would sign the user in at that computer.</summary>
    [Theory]
    [InlineData(@"\\elsewhere\share")]
    [InlineData("//elsewhere/share")]
    [InlineData(@"\\?\UNC\elsewhere\share")]
    public void WorkingDirectoryReport_OfAnotherComputer_IsNotFollowed(string folder)
    {
        using var service = new TerminalSessionService(_catalog, _factory, _ => null);
        TerminalSession session = service.CreateSession(workingDirectory: _root)!;

        _factory.Started[0].Emit($"\u001b]9;9;\"{folder}\"\u001b\\");

        Assert.Equal(_root, session.WorkingDirectory);
        Assert.True(TerminalPaths.IsOtherComputer(@"\\elsewhere\share", @"\\server\share\folder"));
        Assert.False(TerminalPaths.IsOtherComputer(@"\\server\share\other", @"\\server\share\folder"));
    }

    [Fact]
    public void IsBusy_FromEnterToTheNextPrompt_AndWhileAProgramIsLeft()
    {
        using var service = new TerminalSessionService(_catalog, _factory, _ => null);
        TerminalSession session = service.CreateSession(workingDirectory: _root)!;
        FakePty shell = _factory.Started[0];
        string prompt = $"\u001b]9;9;\"{_root}\"\u001b\\PS> ";
        Assert.False(session.IsBusy);
        shell.ProcessCount = 2; // a helper of the shell's own
        shell.Emit(prompt);
        session.Write("ping");
        Assert.False(session.IsBusy);

        session.Write("\r");
        Assert.True(session.IsBusy);
        shell.Emit("Reply\r\n" + prompt);
        Assert.False(session.IsBusy);

        shell.ProcessCount = 3; // started with "start /b"
        Assert.True(session.IsBusy);
        shell.Emit(prompt);
        Assert.True(session.IsBusy);
        shell.ProcessCount = 2;
        Assert.False(session.IsBusy);

        session.Write("exit\r");
        shell.Exit(0);
        Assert.False(session.IsBusy);
    }

    [Fact]
    public void Write_SendsUtf8ToShell_AndEnterRestartsEndedShell()
    {
        using var service = new TerminalSessionService(_catalog, _factory, _ => null);
        TerminalSession session = service.CreateSession()!;
        FakePty first = _factory.Started[0];

        session.Write("dir\r");
        Assert.Equal("dir\r", first.WrittenText);

        first.Exit(0);
        Assert.False(session.IsRunning);
        Assert.Equal(0, session.ExitCode);
        Assert.Contains("Process exited with code 0", session.Buffer.GetScreenText());

        session.Write("x");
        Assert.Single(_factory.Started);

        session.Write("\r");
        Assert.Equal(2, _factory.Started.Count);
        Assert.True(first.IsDisposed);
        Assert.True(session.IsRunning);
    }

    [Fact]
    public void Paste_UsesBracketedPasteWhenRequested()
    {
        using var service = new TerminalSessionService(_catalog, _factory, _ => null);
        TerminalSession session = service.CreateSession()!;
        FakePty pty = _factory.Started[0];

        session.Paste("a\r\nb");
        Assert.Equal("a\rb", pty.WrittenText);

        pty.Emit("\u001b[?2004h");
        pty.Written.Clear();
        session.Paste("c");
        Assert.Equal("\u001b[200~c\u001b[201~", pty.WrittenText);
    }

    [Fact]
    public void Resize_PropagatesToBufferAndShell()
    {
        using var service = new TerminalSessionService(_catalog, _factory, _ => null);
        TerminalSession session = service.CreateSession()!;

        session.Resize(100, 25);

        Assert.Equal((100, 25), (session.Buffer.Columns, session.Buffer.Rows));
        Assert.Equal((100, 25), (_factory.Started[0].Columns, _factory.Started[0].Rows));
    }

    [Fact]
    public void CursorPositionQuery_IsAnsweredToShell()
    {
        using var service = new TerminalSessionService(_catalog, _factory, _ => null);
        service.CreateSession();
        FakePty pty = _factory.Started[0];

        pty.Emit("abc\u001b[6n");

        Assert.Equal("\u001b[1;4R", pty.WrittenText);
    }

    [Fact]
    public void StartFailure_ShowsErrorInsteadOfThrowing()
    {
        _factory.FailNext = true;
        using var service = new TerminalSessionService(_catalog, _factory, _ => null);

        TerminalSession session = service.CreateSession()!;

        Assert.False(session.IsRunning);
        Assert.Contains("Could not start Windows PowerShell", session.Buffer.GetScreenText());
    }

    private static void CmdProfile(TerminalSessionService service, out ShellProfile cmd) =>
        cmd = service.Profiles.Single(p => p.Kind == TerminalShellKind.Cmd);

    private sealed class StaticEnvironment : IShellEnvironment
    {
        public bool FileExists(string path) =>
            path is @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe" or @"C:\Windows\System32\cmd.exe";

        public string? GetEnvironmentVariable(string name) => null;

        public string GetFolderPath(Environment.SpecialFolder folder) =>
            folder == Environment.SpecialFolder.System ? @"C:\Windows\System32" : string.Empty;

        public string? ReadRegistryString(string keyPath, string valueName) => null;

        public IReadOnlyList<string> GetRegistrySubKeyNames(string keyPath) => [];
    }

    private sealed class FakePtyFactory : IPseudoTerminalFactory
    {
        public List<FakePty> Started { get; } = [];

        public bool FailNext { get; set; }

        public IPseudoTerminal Start(TerminalLaunchSpec spec, short columns, short rows)
        {
            if (FailNext)
            {
                FailNext = false;
                throw new InvalidOperationException("boom");
            }

            var pty = new FakePty(spec, columns, rows);
            Started.Add(pty);
            return pty;
        }
    }

    private sealed class FakePty(TerminalLaunchSpec spec, short columns, short rows) : IPseudoTerminal
    {
        public TerminalLaunchSpec Spec { get; } = spec;

        public int Columns { get; private set; } = columns;

        public int Rows { get; private set; } = rows;

        public bool IsDisposed { get; private set; }

        public List<byte> Written { get; } = [];

        public string WrittenText => Encoding.UTF8.GetString(Written.ToArray());

        public int ProcessId => 4242;

        public int ProcessCount { get; set; } = 1;

        public event Action<byte[], int>? OutputReceived;

        public event Action<int>? Exited;

        public void StartReading()
        {
        }

        public void Write(byte[] data) => Written.AddRange(data);

        public void Resize(short columns, short rows)
        {
            Columns = columns;
            Rows = rows;
        }

        public void Emit(string text) => EmitBytes(Encoding.UTF8.GetBytes(text));

        public void EmitBytes(byte[] bytes) => OutputReceived?.Invoke(bytes, bytes.Length);

        public void Exit(int code) => Exited?.Invoke(code);

        public void Dispose() => IsDisposed = true;
    }
}
