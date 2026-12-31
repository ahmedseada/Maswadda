using Maswadda.App.ViewModels;
using Maswadda.Application.Deploy;

namespace Maswadda.App.Elements;

/// <summary>
/// "Check login" beside the boxes of an account. One click is one attempt, and what was refused is asked again only after something was
/// typed, because a wrong password counts toward the lockout of the account. The password is only passed through.
/// </summary>
public sealed partial class DeployAccountViewModel
{
    public const string CheckTip = "Tries the login once and changes nothing. A wrong password counts toward the account's lockout.";

    private CancellationTokenSource? _checking;
    private AccountLogin? _login;
    private string _loginText = string.Empty;

    /// <summary>Asks Windows on this computer; null when there is no part for it.</summary>
    public Func<IisAccount, CancellationToken, Task<AccountLogin>>? Checks { get; set; }

    public bool CanCheck => NeedsName && AsksPassword && Checks is not null;

    public bool IsChecking => _checking is not null;

    public string CheckText => IsChecking ? "Cancel" : "Check login";

    /// <summary>False after a refusal, until something is typed.</summary>
    public bool IsCheckEnabled => _login is not { Outcome: LoginOutcome.Wrong or LoginOutcome.Refused };

    public string LoginText
    {
        get => _loginText;
        private set => SetProperty(ref _loginText, value);
    }

    public DeployTone LoginTone => ToneOf(_login);

    internal static DeployTone ToneOf(AccountLogin? login) => login?.Outcome switch
    {
        LoginOutcome.Works => DeployTone.Good,
        LoginOutcome.Wrong or LoginOutcome.Refused => DeployTone.Bad,
        _ => DeployTone.None
    };

    /// <summary>The name or the password is another one, so what was said is about the old one.</summary>
    public void InputChanged()
    {
        _checking?.Cancel();
        Say(null, string.Empty);
    }

    /// <summary>Tries what is typed, or stops the attempt that runs.</summary>
    public async Task CheckAsync(string password)
    {
        if (_checking is { } running)
        {
            await running.CancelAsync();
            return;
        }

        if (Checks is not { } checks || !IsCheckEnabled)
        {
            return;
        }

        if (Problem(password.Length > 0) is { } problem)
        {
            Say(null, problem);
            return;
        }

        using var stop = new CancellationTokenSource();
        _checking = stop;
        Say(null, "Checking…");
        try
        {
            AccountLogin login = await checks(With(password), stop.Token);
            if (!stop.IsCancellationRequested)
            {
                Say(login, login.Text);
            }
        }
        catch (OperationCanceledException)
        {
            if (LoginText == "Checking…")
            {
                Say(null, string.Empty);
            }
        }
        catch (DeployException ex)
        {
            Say(null, stop.IsCancellationRequested ? string.Empty : ex.Message);
        }
        finally
        {
            _checking = null;
            Say(_login, LoginText);
        }
    }

    private void Say(AccountLogin? login, string text)
    {
        (_login, LoginText) = (login, text);
        OnPropertyChanged(nameof(LoginTone));
        OnPropertyChanged(nameof(IsChecking));
        OnPropertyChanged(nameof(CheckText));
        OnPropertyChanged(nameof(IsCheckEnabled));
    }
}

public sealed partial class DeployElementViewModel
{
    /// <summary>The login of a typed account is tried in the helper.</summary>
    private Func<IisAccount, CancellationToken, Task<AccountLogin>>? LoginCheck =>
        Runs?.Iis is IIisTools tools ? (account, ct) => Task.Run(() => tools.CheckAccountAsync(account, ct), ct) : null;

    internal DeployFormViewModel WithLoginCheck(DeployFormViewModel form)
    {
        form.Account.Checks = LoginCheck;
        return form;
    }
}
