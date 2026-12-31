using System.Security.Cryptography;
using System.Text;
using Maswadda.Application.Deploy;

namespace Maswadda.DeployHost;

/// <summary>The settings of a pool, and whether a service account can log on.</summary>
internal sealed partial class IisWork
{
    private readonly SemaphoreSlim _login = new(1, 1);

    /// <summary>Only for as long as this process lives, so what <see cref="MarkOf"/> makes says nothing to anybody else.</summary>
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);

    /// <summary>The logins that were wrong. Another attempt with the same would only bring the account closer to its lockout.</summary>
    private readonly HashSet<string> _wrong = [];

    public IisPoolLook PoolSettings(string name) => iis.SettingsOf(PoolIn(iis.Read(), name).Name);

    public async Task SetPoolSettingsAsync(string name, IisPoolSettings settings, CancellationToken ct)
    {
        if (settings.Problem() is { } problem)
        {
            throw new DeployException(problem);
        }

        StoredPool pool = PoolIn(iis.Read(), name);
        IisPoolSettings before = iis.SettingsOf(pool.Name).Settings;
        if (before == settings)
        {
            return;
        }

        ct.ThrowIfCancellationRequested();
        Handover handover = BeginHandover(pool.Name);
        var undo = new Undo();
        try
        {
            undo.Add(() => iis.SetSettings(pool.Name, before));
            iis.SetSettings(pool.Name, settings);
            Touch(pool.Name);
            if (pool.State == IisRunState.Started)
            {
                iis.RecyclePool(pool.Name);
            }
        }
        catch (Exception ex)
        {
            throw Failed(ex, undo, ct);
        }

        if (pool.State == IisRunState.Started)
        {
            await FinishPoolAsync(handover, ct).ConfigureAwait(false);
        }
    }

    public async Task<AccountLogin> CheckAccountAsync(IisAccount account, CancellationToken ct)
    {
        account = WindowsAccounts.Clean(account);
        return account.Identity == IisIdentity.ServiceAccount ? await LoginAsync(account, ct).ConfigureAwait(false) : throw new DeployException("Only a service account has a login.");
    }

    public async Task<AccountLogin> CheckPoolAccountAsync(string name, CancellationToken ct)
    {
        StoredPool pool = PoolIn(iis.Read(), name);
        if (pool.Identity != IisIdentity.ServiceAccount)
        {
            throw new DeployException($"{pool.Name} does not run as a service account.");
        }

        string password = PasswordsOf([pool])[0];
        return password.Length == 0 && !WindowsAccounts.IsManaged(pool.UserName)
            ? new AccountLogin(LoginOutcome.Refused, "IIS has no password for this account.")
            : await LoginAsync(new IisAccount(IisIdentity.ServiceAccount, pool.UserName, password), ct).ConfigureAwait(false);
    }

    public IReadOnlyList<PoolLogin> PoolLogins()
    {
        StoredPool[] pools = [.. iis.Read().Pools.Where(p => p.Identity == IisIdentity.ServiceAccount)];
        return pools.Length == 0 ? [] :
        [
            .. pools.Zip(PasswordsOf(pools), (pool, password) => (Pool: pool, Mark: MarkOf(pool.UserName, password)))
                .GroupBy(p => p.Mark).Select(g => new PoolLogin(g.First().Pool.UserName, [.. g.Select(p => p.Pool.Name)]))
                .OrderBy(l => l.UserName, StringComparer.OrdinalIgnoreCase)
        ];
    }

    /// <summary>One attempt, and never two at the same time. A cancel does not wait for a domain that does not answer.</summary>
    private async Task<AccountLogin> LoginAsync(IisAccount account, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!await _login.WaitAsync(0, CancellationToken.None).ConfigureAwait(false))
        {
            throw new DeployException("Another login is still being checked. Try again when it is done.");
        }

        return await Task.Run(() =>
        {
            try
            {
                string mark = MarkOf(account.UserName, account.Password);
                if (IsWrong(mark))
                {
                    return new AccountLogin(LoginOutcome.Wrong, "The account or its password is wrong. It was not tried again, because each attempt counts toward the lockout.");
                }

                AccountLogin login = accounts.Login(account);
                Remember(mark, login.Outcome == LoginOutcome.Wrong);
                return login;
            }
            finally
            {
                _login.Release();
            }
        }, CancellationToken.None).WaitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Before IIS gets the account. What works now is not wrong any more.</summary>
    private void CheckAccount(IisAccount account)
    {
        accounts.Check(account);
        Remember(MarkOf(account.UserName, account.Password), isWrong: false);
    }

    private IReadOnlyList<string> PasswordsOf(IReadOnlyList<StoredPool> pools) =>
        [.. iis.PasswordsOf([.. pools.Select(p => p.Name)]).Zip(pools, (password, pool) => WindowsAccounts.IsManaged(pool.UserName) ? string.Empty : password)];

    /// <summary>Tells whether two logins are the same without keeping the password.</summary>
    private string MarkOf(string userName, string password)
    {
        byte[] text = Encoding.Unicode.GetBytes($"{userName.Trim().ToUpperInvariant()}\0{password}");
        try
        {
            return Convert.ToHexString(HMACSHA256.HashData(_key, text));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(text);
        }
    }

    private bool IsWrong(string mark)
    {
        lock (_wrong)
        {
            return _wrong.Contains(mark);
        }
    }

    private void Remember(string mark, bool isWrong)
    {
        lock (_wrong)
        {
            _ = isWrong ? _wrong.Add(mark) : _wrong.Remove(mark);
        }
    }
}
