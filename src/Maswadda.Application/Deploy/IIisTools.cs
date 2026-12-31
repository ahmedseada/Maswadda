namespace Maswadda.Application.Deploy;

/// <summary>What people change of a pool beside its account.</summary>
/// <param name="AlwaysRunning">It starts with IIS; otherwise with the first request.</param>
/// <param name="IdleMinutes">Without a request for so long it ends its process; 0 for never.</param>
/// <param name="RecycleMinutes">So often it gets a new process; 0 for never.</param>
public sealed record IisPoolSettings(bool AlwaysRunning, int IdleMinutes, int RecycleMinutes, bool Is32Bit)
{
    /// <summary>30 days, the most that IIS takes.</summary>
    public const int MostIdleMinutes = 43_200;

    /// <summary>300 days, the most that IIS takes.</summary>
    public const int MostRecycleMinutes = 432_000;

    /// <summary>Why IIS would refuse them; null when it takes them.</summary>
    public string? Problem() =>
        IdleMinutes is < 0 or > MostIdleMinutes ? $"The idle time is 0 to {MostIdleMinutes} minutes."
        : RecycleMinutes is < 0 or > MostRecycleMinutes ? $"The time between recycles is 0 to {MostRecycleMinutes} minutes."
        : null;
}

/// <param name="Runtime">The version of the .NET Framework CLR that the pool loads, for example "v4.0"; empty for none, as ASP.NET Core wants it.</param>
public sealed record IisPoolLook(IisPoolSettings Settings, string Runtime);

public enum LoginOutcome
{
    /// <summary>Windows takes the account and its password.</summary>
    Works,

    /// <summary>The name or the password is wrong. This counts toward the lockout of the account.</summary>
    Wrong,

    /// <summary>Windows does not let this account log on, for example because it is locked.</summary>
    Refused,

    /// <summary>It could not be asked, for example because the domain does not answer.</summary>
    Unknown
}

/// <param name="Text">For the user. It never holds a password.</param>
public sealed record AccountLogin(LoginOutcome Outcome, string Text);

/// <summary>One login of a service account, and the pools that use it. The same account with another password is another login.</summary>
public sealed record PoolLogin(string UserName, IReadOnlyList<string> Pools);

/// <summary>
/// The settings of pools, and whether service accounts can log on. A check of a login changes nothing. A wrong password counts toward the
/// lockout of the account, so every check is one attempt, and it is made only when the user clicks.
/// </summary>
public interface IIisTools
{
    Task<IisPoolLook> GetPoolSettingsAsync(string pool, CancellationToken ct = default);

    /// <summary>A pool that runs gets a new process with them. What fails is taken back.</summary>
    Task SetPoolSettingsAsync(string pool, IisPoolSettings settings, CancellationToken ct = default);

    /// <summary>Tries the login of a typed service account.</summary>
    Task<AccountLogin> CheckAccountAsync(IisAccount account, CancellationToken ct = default);

    /// <summary>Tries the login that IIS holds for a pool. The password stays in the helper.</summary>
    Task<AccountLogin> CheckPoolAccountAsync(string pool, CancellationToken ct = default);

    /// <summary>Every login of a service account that pools use. It tries none.</summary>
    Task<IReadOnlyList<PoolLogin>> GetPoolLoginsAsync(CancellationToken ct = default);
}
