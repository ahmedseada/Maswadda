using System.Text.Json.Serialization;

namespace Maswadda.Application.Deploy;

/// <summary>The commands of <see cref="IIisTools"/>. A helper from before them ends when it gets one.</summary>
[JsonDerivedType(typeof(PoolSettings), "pool-settings")]
[JsonDerivedType(typeof(SetPoolSettings), "set-pool-settings")]
[JsonDerivedType(typeof(CheckAccount), "check-account")]
[JsonDerivedType(typeof(CheckPoolAccount), "check-pool-account")]
[JsonDerivedType(typeof(PoolLogins), "pool-logins")]
public abstract partial record DeployCommand
{
    public sealed record PoolSettings(string Pool) : DeployCommand;

    public sealed record SetPoolSettings(string Pool, IisPoolSettings Settings) : DeployCommand;

    public sealed record CheckAccount(IisAccount Account) : DeployCommand;

    public sealed record CheckPoolAccount(string Pool) : DeployCommand;

    public sealed record PoolLogins : DeployCommand;
}
