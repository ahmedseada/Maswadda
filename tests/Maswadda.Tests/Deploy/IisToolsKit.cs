using System.Collections.Concurrent;
using Maswadda.Application.Deploy;
using Maswadda.DeployHost;

namespace Maswadda.Tests.Deploy;

/// <summary>Pool settings and logins for the card: no password is here, and every attempt is counted.</summary>
internal sealed partial class PretendIis : IIisTools
{
    public ConcurrentDictionary<string, IisPoolLook> Looks { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What Windows says of an account; the usual answer is that it works.</summary>
    public ConcurrentDictionary<string, AccountLogin> Logins { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>When set, a login waits for it, as for a domain that does not answer.</summary>
    public TaskCompletionSource? LoginGate { get; set; }

    /// <summary>The names that were tried, in their order.</summary>
    public ConcurrentQueue<string> Tried { get; } = new();

    public DeployException? SettingsFail { get; set; }

    public async Task<IisPoolLook> GetPoolSettingsAsync(string pool, CancellationToken ct = default)
    {
        await Task.Delay(Slow, ct);
        return Looks.GetValueOrDefault(pool) ?? new IisPoolLook(new IisPoolSettings(false, 20, 1740, false), string.Empty);
    }

    public async Task SetPoolSettingsAsync(string pool, IisPoolSettings settings, CancellationToken ct = default)
    {
        await Task.Delay(Slow, ct);
        if (SettingsFail is { } problem)
        {
            throw problem;
        }

        Looks[pool] = new IisPoolLook(settings, string.Empty);
        await Do($"settings {pool} {settings.AlwaysRunning} {settings.IdleMinutes} {settings.RecycleMinutes} {settings.Is32Bit}");
    }

    public Task<AccountLogin> CheckAccountAsync(IisAccount account, CancellationToken ct = default) => TryAsync(account.UserName, ct);

    public Task<AccountLogin> CheckPoolAccountAsync(string pool, CancellationToken ct = default) => TryAsync(Pools.First(p => p.Name == pool).UserName, ct);

    public Task<IReadOnlyList<PoolLogin>> GetPoolLoginsAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<PoolLogin>>([.. Pools.Where(p => p.Identity == IisIdentity.ServiceAccount).GroupBy(p => p.UserName).Select(g => new PoolLogin(g.Key, [.. g.Select(p => p.Name)]))]);

    private async Task<AccountLogin> TryAsync(string userName, CancellationToken ct)
    {
        Tried.Enqueue(userName);
        if (LoginGate is { } gate)
        {
            await gate.Task.WaitAsync(ct);
        }

        return Logins.GetValueOrDefault(userName) ?? new AccountLogin(LoginOutcome.Works, "The login works.");
    }
}

internal sealed partial class FakeIis
{
    public Dictionary<string, IisPoolLook> Looks { get; } = [];

    /// <summary>What IIS holds, encrypted, for each pool.</summary>
    public Dictionary<string, string> Passwords { get; } = [];

    public IisPoolLook SettingsOf(string pool) => Looks.GetValueOrDefault(pool) ?? new IisPoolLook(new IisPoolSettings(false, 20, 1740, false), "v4.0");

    public void SetSettings(string pool, IisPoolSettings settings)
    {
        Do(nameof(SetSettings));
        Looks[pool] = SettingsOf(pool) with { Settings = settings };
    }

    public IReadOnlyList<string> PasswordsOf(IReadOnlyList<string> pools) => [.. pools.Select(p => Passwords.GetValueOrDefault(p, string.Empty))];
}

internal sealed partial class FakeAccounts
{
    /// <summary>What Windows says; null for that it works.</summary>
    public Func<IisAccount, AccountLogin?> Says { get; set; } = _ => null;

    /// <summary>Every attempt. Windows would count the wrong ones.</summary>
    public ConcurrentQueue<IisAccount> Tried { get; } = new();

    public AccountLogin Login(IisAccount account)
    {
        Tried.Enqueue(account);
        return Says(account) ?? new AccountLogin(LoginOutcome.Works, "The login works.");
    }
}
