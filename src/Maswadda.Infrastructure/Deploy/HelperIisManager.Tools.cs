using Maswadda.Application.Deploy;

namespace Maswadda.Infrastructure.Deploy;

public sealed partial class HelperIisManager : IIisTools
{
    public Task<IisPoolLook> GetPoolSettingsAsync(string pool, CancellationToken ct = default) => NewerAsync(() => AskAsync<IisPoolLook>(new DeployCommand.PoolSettings(pool), null, ct));

    public Task SetPoolSettingsAsync(string pool, IisPoolSettings settings, CancellationToken ct = default) => NewerAsync(async () =>
    {
        await DoAsync(new DeployCommand.SetPoolSettings(pool, settings), ct).ConfigureAwait(false);
        return true;
    });

    public Task<AccountLogin> CheckAccountAsync(IisAccount account, CancellationToken ct = default) => NewerAsync(() => AskAsync<AccountLogin>(new DeployCommand.CheckAccount(account), null, ct));

    public Task<AccountLogin> CheckPoolAccountAsync(string pool, CancellationToken ct = default) => NewerAsync(() => AskAsync<AccountLogin>(new DeployCommand.CheckPoolAccount(pool), null, ct));

    public async Task<IReadOnlyList<PoolLogin>> GetPoolLoginsAsync(CancellationToken ct = default) =>
        await NewerAsync(() => AskAsync<PoolLogin[]>(new DeployCommand.PoolLogins(), null, ct)).ConfigureAwait(false);

    /// <summary>A helper from before these commands ends when it gets one.</summary>
    private async Task<T> NewerAsync<T>(Func<Task<T>> ask)
    {
        HelperConnection connection = _connection ?? throw NotConnected();
        try
        {
            return await ask().ConfigureAwait(false);
        }
        catch (DeployException ex) when (!connection.IsOpen)
        {
            throw new DeployException("The helper program for IIS has ended. An older one ends at this, because it needs the newer helper. Connect again.", ex);
        }
    }
}
