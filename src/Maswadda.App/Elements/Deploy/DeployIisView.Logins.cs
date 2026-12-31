using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Application.Deploy;

namespace Maswadda.App.Elements;

/// <summary>What the logins of pools said when they were last checked, for as long as Maswadda runs. Only the window's thread uses it.</summary>
public sealed class DeployIisLogins
{
    private readonly Dictionary<string, (string UserName, AccountLogin Login)> _known = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Null when it was not checked, or has another account now.</summary>
    internal AccountLogin? Find(IisPool pool) =>
        pool.Identity == IisIdentity.ServiceAccount && _known.TryGetValue(pool.Name, out (string UserName, AccountLogin Login) known) && IisPlaces.Same(known.UserName, pool.UserName) ? known.Login : null;

    /// <summary>Why it can't log on; null when it can, or when that is not known.</summary>
    internal string? ProblemOf(IisPool pool) => Find(pool) is { Outcome: LoginOutcome.Wrong or LoginOutcome.Refused } login ? login.Text : null;

    internal void Set(string pool, string userName, AccountLogin login) => _known[pool] = (userName, login);

    internal void Forget(string pool) => _known.Remove(pool);
}

/// <summary>
/// Whether the service accounts of pools can log on. Only a click asks, one attempt at a time: a wrong password counts toward the lockout
/// of the account. The password that IIS holds stays in the helper.
/// </summary>
public sealed partial class DeployIisView
{
    private CancellationTokenSource? _checking;

    /// <summary>Tries every service account that a pool uses, once.</summary>
    public ICommand CheckAllCommand { get; private set; } = null!;

    internal bool IsChecking => _checking is not null;

    internal ICommand CheckCommandOf(DeployIisRow row) => new AsyncRelayCommand(() => CheckAsync(row), () => _card.CanUse && !IsChecking, ex => _card.Report("Check Login", ex));

    internal void StopChecking() => _checking?.Cancel();

    /// <summary>Tries the login that IIS holds for the pool. The answer stands in its details.</summary>
    internal async Task CheckAsync(DeployIisRow row)
    {
        if (PoolOf(row) is not { } pool || ToolsOrSay() is not { } tools || IsChecking)
        {
            return;
        }

        ShowDetails(row);
        await CheckingAsync(async ct =>
        {
            AccountLogin login = await Task.Run(() => tools.CheckPoolAccountAsync(pool.Name, ct), ct);
            Keep([pool.Name], pool.UserName, login);
        });
    }

    private void MakeLoginCommands() => CheckAllCommand = new AsyncRelayCommand(CheckAllAsync, () => IsReady && !IsChecking, ex => _card.Report("Check All Accounts", ex));

    private async Task CheckAllAsync()
    {
        if (ToolsOrSay() is not { } tools)
        {
            return;
        }

        await CheckingAsync(async ct =>
        {
            IReadOnlyList<PoolLogin> logins = await Task.Run(() => tools.GetPoolLoginsAsync(ct), ct);
            if (logins.Count == 0)
            {
                _card.Say("No application pool runs as a service account.");
                return;
            }

            if (!await _card.ConfirmAsync($"Check {(logins.Count == 1 ? "1 service account" : $"{logins.Count} service accounts")}?",
                $"{Names([.. logins.Select(l => l.UserName)])}\n\nEach is tried once, and nothing is changed. A wrong password counts toward the lockout of its account.", "Check", DialogTone.Info))
            {
                return;
            }

            var panel = new DeployAccountChecks(this, logins);
            Panel = panel;
            try
            {
                foreach (DeployAccountCheck item in panel.Items)
                {
                    item.Text = "Checking…";
                    try
                    {
                        AccountLogin login = await Task.Run(() => tools.CheckPoolAccountAsync(item.Login.Pools[0], ct), ct);
                        item.Take(login);
                        Keep(item.Login.Pools, item.UserName, login);
                    }
                    catch (DeployException ex)
                    {
                        item.Take(new AccountLogin(LoginOutcome.Unknown, ex.Message));
                    }
                }
            }
            finally
            {
                panel.IsOver = true;
            }
        });
    }

    private void Keep(IReadOnlyList<string> pools, string userName, AccountLogin login)
    {
        foreach (string pool in pools)
        {
            _card.Runs?.Logins.Set(pool, userName, login);
        }

        Build(); // the mark of a pool whose login fails
    }

    private async Task CheckingAsync(Func<CancellationToken, Task> work)
    {
        using var stop = new CancellationTokenSource();
        _checking = stop;
        Update();
        try
        {
            await work(stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // The user stopped it.
        }
        finally
        {
            _checking = null;
            Update();
        }
    }

    internal IIisTools? ToolsOrSay()
    {
        if (_card.Runs?.Iis is IIisTools tools)
        {
            return tools;
        }

        _card.Say("This needs a newer Maswadda.");
        return null;
    }
}
