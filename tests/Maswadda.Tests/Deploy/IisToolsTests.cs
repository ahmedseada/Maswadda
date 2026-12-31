using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using Maswadda.Application.Deploy;
using Maswadda.DeployHost;
using Maswadda.Infrastructure.Deploy;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Deploy;

/// <summary>The settings of pools and the check of logins in the helper. Every account is pretended: no login of this computer or its domain is ever tried.</summary>
public sealed class IisToolsTests : IDisposable
{
    private const string Marker = "marker-Pa55-never-seen";
    private const string Service = @"CORP\svc-shop";

    private static readonly AccountLogin Wrong = new(LoginOutcome.Wrong, "The account or its password is wrong.");

    private readonly IisWorkbench _b = new();

    public void Dispose() => _b.Dispose();

    [Fact]
    public async Task Settings_AreRead_Set_AndThePoolStartsAnew()
    {
        _b.Work.CreatePool("p", new IisAccount(IisIdentity.ApplicationPool));
        Assert.Equal(new IisPoolLook(new IisPoolSettings(false, 20, 1740, false), "v4.0"), _b.Work.PoolSettings("P"));
        _b.Iis.Calls.Clear();
        var wanted = new IisPoolSettings(true, 0, 0, true);
        await _b.Work.SetPoolSettingsAsync("p", wanted, default);
        Assert.Equal(wanted, _b.Work.PoolSettings("p").Settings);
        Assert.Equal(["SetSettings", "RecyclePool"], _b.Iis.Calls);

        await _b.Work.SetPoolSettingsAsync("p", wanted, default); // the same again changes nothing
        Assert.Equal(2, _b.Iis.Calls.Count);

        await _b.Work.ChangePoolAsync("p", PoolAction.Stop, default);
        _b.Iis.Calls.Clear();
        await _b.Work.SetPoolSettingsAsync("p", wanted with { IdleMinutes = 5 }, default); // a stopped pool stays stopped
        Assert.Equal(["SetSettings"], _b.Iis.Calls);
    }

    [Fact]
    public async Task Settings_ThatFail_AreTakenBack()
    {
        _b.Work.CreatePool("p", new IisAccount(IisIdentity.ApplicationPool));
        IisPoolSettings before = _b.Work.PoolSettings("p").Settings;
        _b.Iis.FailAt = "RecyclePool";
        await Assert.ThrowsAsync<DeployException>(() => _b.Work.SetPoolSettingsAsync("p", new IisPoolSettings(true, 1, 1, true), default));
        Assert.Equal(before, _b.Work.PoolSettings("p").Settings);
    }

    [Fact]
    public async Task ACancel_EndsOnlyTheWaiting_AndSaysThatItIsNotSure()
    {
        _b.Work.CreatePool("p", new IisAccount(IisIdentity.ApplicationPool));
        _b.Iis.Processes.Add(new FakeWorker("p", new Worker(1, DateTimeOffset.UtcNow, new FakeAccounts().SidOf("p", IisIdentity.ApplicationPool, "")), [.. _b.Iis.Sites]));
        _b.Iis.OldLives = int.MaxValue; // the process from before never ends
        _b.Patience = _b.Patience with { Old = TimeSpan.FromMinutes(5) };
        _b.Restart();
        using var stop = new CancellationTokenSource();
        Task setting = _b.Work.SetPoolSettingsAsync("p", new IisPoolSettings(true, 1, 1, true), stop.Token);
        await Eventually.TrueAsync(() => _b.Iis.Calls.Contains("RecyclePool"));
        await stop.CancelAsync();
        Assert.Contains("IIS has the change", (await Assert.ThrowsAsync<DeployException>(() => setting)).Message, StringComparison.Ordinal);
        Assert.Equal(new IisPoolSettings(true, 1, 1, true), _b.Work.PoolSettings("p").Settings);

        using var before = new CancellationTokenSource();
        await before.CancelAsync(); // nothing was changed yet
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _b.Work.SetPoolSettingsAsync("p", new IisPoolSettings(false, 2, 2, false), before.Token));
        Assert.True(_b.Work.PoolSettings("p").Settings.AlwaysRunning);
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(IisPoolSettings.MostIdleMinutes + 1, 0)]
    [InlineData(0, -1)]
    [InlineData(0, IisPoolSettings.MostRecycleMinutes + 1)]
    public async Task Settings_ThatIisWouldRefuse_AreRefusedByTheHelper(int idle, int recycle)
    {
        await Assert.ThrowsAsync<DeployException>(() => _b.Work.SetPoolSettingsAsync("DefaultAppPool", new IisPoolSettings(false, idle, recycle, false), default));
        Assert.Empty(_b.Iis.Calls);
        await Assert.ThrowsAsync<DeployException>(() => _b.Work.SetPoolSettingsAsync("nobody", new IisPoolSettings(false, 1, 1, false), default));
    }

    [Fact]
    public async Task TheDefaultPool_IsNeverDeleted()
    {
        _b.Iis.Sites.Clear();
        DeployException refused = await Assert.ThrowsAsync<DeployException>(() => _b.Work.ChangePoolAsync("defaultapppool", PoolAction.Delete, default));
        Assert.Contains("stays", refused.Message, StringComparison.Ordinal);
        Assert.Single(_b.Iis.Pools);
    }

    [Fact]
    public async Task ATypedLogin_ThatIsWrong_IsTriedOnce_UntilItChanges()
    {
        _b.Accounts.Says = a => a.Password == Marker ? null : Wrong;
        var typed = new IisAccount(IisIdentity.ServiceAccount, Service, "bad");
        Assert.Equal(LoginOutcome.Wrong, (await _b.Work.CheckAccountAsync(typed, default)).Outcome);
        AccountLogin again = await _b.Work.CheckAccountAsync(typed with { UserName = Service.ToLowerInvariant() }, default);
        Assert.Equal(LoginOutcome.Wrong, again.Outcome);
        Assert.Contains("not tried again", again.Text, StringComparison.Ordinal);
        Assert.Single(_b.Accounts.Tried);
        Assert.Equal(LoginOutcome.Works, (await _b.Work.CheckAccountAsync(typed with { Password = Marker }, default)).Outcome);
        Assert.Equal(2, _b.Accounts.Tried.Count);
        Assert.Empty(_b.Iis.Calls); // nothing was changed

        // Setting the account is a try of its own. When it works, it is not known as wrong any more.
        _b.Work.CreatePool("p", typed);
        Assert.Equal(LoginOutcome.Wrong, (await _b.Work.CheckAccountAsync(typed, default)).Outcome);
        Assert.Equal(3, _b.Accounts.Tried.Count);
    }

    [Fact]
    public async Task WhatWasLocked_CanBeTriedAgain()
    {
        _b.Accounts.Says = _ => new AccountLogin(LoginOutcome.Refused, "This account is locked.");
        var typed = new IisAccount(IisIdentity.ServiceAccount, Service, Marker);
        await _b.Work.CheckAccountAsync(typed, default);
        _b.Accounts.Says = _ => null;
        Assert.Equal(LoginOutcome.Works, (await _b.Work.CheckAccountAsync(typed, default)).Outcome);
    }

    [Fact]
    public async Task WhatIsNoServiceAccount_IsNotTried()
    {
        await Assert.ThrowsAsync<DeployException>(() => _b.Work.CheckAccountAsync(new IisAccount(IisIdentity.NetworkService), default));
        await Assert.ThrowsAsync<DeployException>(() => _b.Work.CheckAccountAsync(new IisAccount(IisIdentity.ServiceAccount, "a/b", Marker), default));
        await Assert.ThrowsAsync<DeployException>(() => _b.Work.CheckAccountAsync(new IisAccount(IisIdentity.ServiceAccount, Service), default));
        await Assert.ThrowsAsync<DeployException>(() => _b.Work.CheckPoolAccountAsync("DefaultAppPool", default));
        Pool("empty", Service, string.Empty);
        Assert.Equal(new AccountLogin(LoginOutcome.Refused, "IIS has no password for this account."), await _b.Work.CheckPoolAccountAsync("empty", default));
        Assert.Empty(_b.Accounts.Tried);
    }

    [Fact]
    public async Task ACancel_DoesNotWaitForTheDomain_AndNoSecondAttemptRunsMeanwhile()
    {
        using var domain = new ManualResetEventSlim();
        _b.Accounts.Says = _ =>
        {
            domain.Wait(TimeSpan.FromSeconds(30));
            return null;
        };
        var typed = new IisAccount(IisIdentity.ServiceAccount, Service, Marker);
        using var stop = new CancellationTokenSource();
        Task<AccountLogin> first = _b.Work.CheckAccountAsync(typed, stop.Token);
        await Eventually.TrueAsync(() => _b.Accounts.Tried.Count == 1);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        await Assert.ThrowsAsync<DeployException>(() => _b.Work.CheckAccountAsync(typed, default));
        Assert.Single(_b.Accounts.Tried);
        domain.Set();
        await Eventually.TrueAsync(() => _b.Work.CheckAccountAsync(typed, default).ContinueWith(t => t.IsCompletedSuccessfully, TaskScheduler.Default).Result);
    }

    [Fact]
    public void TheLogins_AreOnePerAccountAndPassword()
    {
        Pool("a", Service, Marker);
        Pool("b", Service.ToLowerInvariant(), Marker);
        Pool("c", Service, "another");
        Pool("m1", @"CORP\web$", string.Empty);
        Pool("m2", @"CORP\web$", string.Empty);
        IReadOnlyList<PoolLogin> logins = _b.Work.PoolLogins();
        Assert.Equal(["a,b", "c", "m1,m2"], logins.Select(l => string.Join(',', l.Pools)));
        Assert.Empty(_b.Accounts.Tried);
        Assert.DoesNotContain("another", JsonSerializer.Serialize(logins), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, LoginOutcome.Works, "The login works.")]
    [InlineData(1385, LoginOutcome.Works, "The password is right.")]
    [InlineData(1326, LoginOutcome.Wrong, "wrong")]
    [InlineData(1909, LoginOutcome.Refused, "locked")]
    [InlineData(1330, LoginOutcome.Refused, "expired")]
    [InlineData(1331, LoginOutcome.Refused, "disabled")]
    [InlineData(1907, LoginOutcome.Refused, "must be changed")]
    [InlineData(1311, LoginOutcome.Unknown, "domain does not answer")]
    [InlineData(1355, LoginOutcome.Unknown, "domain does not answer")]
    public void WhatWindowsAnswers_IsSaidInWords(int error, LoginOutcome outcome, string text)
    {
        AccountLogin login = WindowsAccounts.LoginOf(error);
        Assert.Equal(outcome, login.Outcome);
        Assert.Contains(text, login.Text, StringComparison.Ordinal);
    }

    /// <summary>What IIS holds is checked in the helper. Every byte that leaves it is looked at.</summary>
    [Fact]
    public async Task TheStoredPassword_NeverLeavesTheHelper()
    {
        Pool("shop", Service, Marker);
        _b.Accounts.Says = _ => throw new InvalidOperationException($"told {Marker}");
        string name = "Maswadda.Tests." + Guid.NewGuid().ToString("N");
        await using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        await using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await Task.WhenAll(server.WaitForConnectionAsync(), client.ConnectAsync());
        var heard = new Listening(client);
        Task session = new Session(server, _b.Work).RunAsync(default);
        using (HelperConnection connection = await HelperConnection.OpenAsync(heard, default))
        {
            DeployException failed = await Assert.ThrowsAsync<DeployException>(() => connection.AskAsync(new DeployCommand.CheckPoolAccount("shop"), null, default));
            Assert.DoesNotContain(Marker, failed.ToString(), StringComparison.Ordinal);
            _b.Accounts.Says = _ => Wrong;
            JsonElement? wrong = await connection.AskAsync(new DeployCommand.CheckPoolAccount("shop"), null, default);
            Assert.Equal(Wrong, wrong!.Value.Deserialize<AccountLogin>(DeployWire.Json));
            await connection.AskAsync(new DeployCommand.PoolLogins(), null, default);
            await connection.AskAsync(new DeployCommand.PoolSettings("shop"), null, default);
            await connection.AskAsync(new DeployCommand.Read(), null, default);
        }

        await session;
        Assert.Equal(Marker, _b.Accounts.Tried.First().Password); // it was the stored one that was tried
        string said = System.Text.Encoding.UTF8.GetString(heard.Heard.ToArray());
        Assert.Contains("shop", said, StringComparison.Ordinal);
        Assert.DoesNotContain(Marker, said, StringComparison.Ordinal);
        Assert.All(Directory.EnumerateFiles(_b.Root, "*", SearchOption.AllDirectories), f => Assert.DoesNotContain(Marker, File.ReadAllText(f), StringComparison.Ordinal));
    }

    [Fact]
    public async Task WithoutAConnection_ItSaysSo()
    {
        using var manager = new HelperIisManager(new HelperFolder(_b.Root, new Dictionary<string, string>()));
        Assert.Equal("Connect to IIS first.", (await Assert.ThrowsAsync<DeployException>(() => manager.GetPoolSettingsAsync("p"))).Message);
        Assert.Equal("Connect to IIS first.", (await Assert.ThrowsAsync<DeployException>(() => manager.CheckAccountAsync(new IisAccount(IisIdentity.ServiceAccount, Service, Marker)))).Message);
    }

    private void Pool(string name, string userName, string password)
    {
        _b.Iis.Pools.Add(new StoredPool(name, IisRunState.Started, IisIdentity.ServiceAccount, userName));
        _b.Iis.Passwords[name] = password;
    }

    /// <summary>Keeps every byte that comes.</summary>
    private sealed class Listening(Stream inner) : Stream
    {
        public MemoryStream Heard { get; } = new();

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int read = await inner.ReadAsync(buffer, cancellationToken);
            Heard.Write(buffer.Span[..read]);
            return read;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => inner.WriteAsync(buffer, cancellationToken);

        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush() => inner.Flush();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
