using Maswadda.Application.Deploy;
using Microsoft.Web.Administration;

namespace Maswadda.DeployHost;

internal sealed partial class IisStore
{
    public IisPoolLook SettingsOf(string pool) => With(server => LookOf(PoolOf(server, pool)));

    public void SetSettings(string pool, IisPoolSettings settings) => With(server =>
    {
        ApplicationPool changed = PoolOf(server, pool);
        IisPoolSettings now = LookOf(changed).Settings;

        // Only what differs is written: the rest can come from the defaults of IIS, and stays so.
        if (now.AlwaysRunning != settings.AlwaysRunning)
        {
            changed.StartMode = settings.AlwaysRunning ? StartMode.AlwaysRunning : StartMode.OnDemand;
        }

        if (now.IdleMinutes != settings.IdleMinutes)
        {
            changed.ProcessModel.IdleTimeout = TimeSpan.FromMinutes(settings.IdleMinutes);
        }

        if (now.RecycleMinutes != settings.RecycleMinutes)
        {
            changed.Recycling.PeriodicRestart.Time = TimeSpan.FromMinutes(settings.RecycleMinutes);
        }

        if (now.Is32Bit != settings.Is32Bit)
        {
            changed.Enable32BitAppOnWin64 = settings.Is32Bit;
        }

        server.CommitChanges();
    });

    public IReadOnlyList<string> PasswordsOf(IReadOnlyList<string> pools) => With(server => pools.Select(p => PoolOf(server, p).ProcessModel.Password ?? string.Empty).ToArray());

    private static IisPoolLook LookOf(ApplicationPool pool) => new(
        new IisPoolSettings(pool.StartMode == StartMode.AlwaysRunning, (int)pool.ProcessModel.IdleTimeout.TotalMinutes, (int)pool.Recycling.PeriodicRestart.Time.TotalMinutes, pool.Enable32BitAppOnWin64),
        pool.ManagedRuntimeVersion ?? string.Empty);
}
