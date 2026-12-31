using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Maswadda.Application.Deploy;
using Microsoft.Win32.SafeHandles;

namespace Maswadda.DeployHost;

internal interface IAccounts
{
    /// <summary>Checks the account before IIS gets it: does it exist, and is the password right.</summary>
    void Check(IisAccount account);

    /// <summary>One attempt to log on, which starts nothing, and what Windows said.</summary>
    AccountLogin Login(IisAccount account);

    /// <summary>Who the pool is for Windows; null for LocalSystem, which may do everything already.</summary>
    SecurityIdentifier? SidOf(string pool, IisIdentity identity, string userName);
}

internal sealed class WindowsAccounts : IAccounts
{
    private const int LogonNetwork = 3;
    private const int ProviderDefault = 0;
    private const int LogonTypeNotGranted = 1385;

    /// <summary>Trims the account and refuses what cannot be one. Says nothing of the password.</summary>
    public static IisAccount Clean(IisAccount account)
    {
        if (!Enum.IsDefined(account.Identity))
        {
            throw new DeployException("Choose an account.");
        }

        if (account.Identity != IisIdentity.ServiceAccount)
        {
            return new IisAccount(account.Identity);
        }

        string name = account.UserName.Trim();
        if (name.Length is 0 or > 256 || name.Any(char.IsControl) || name.IndexOfAny(['"', '/', '[', ']', ':', ';', '|', '=', ',', '+', '*', '?', '<', '>']) >= 0 || name.Count(c => c == '\\') > 1
            || name.StartsWith('\\') || name.EndsWith('\\') || (name.Contains('\\', StringComparison.Ordinal) && name.Contains('@', StringComparison.Ordinal)))
        {
            throw new DeployException(@"Write the account as DOMAIN\name, name@domain, or .\name for an account of this computer.");
        }

        if (account.Password.Contains('\0', StringComparison.Ordinal) || account.Password.Length > 256)
        {
            throw new DeployException("Windows takes no such password.");
        }

        if (IsManaged(name))
        {
            return new IisAccount(IisIdentity.ServiceAccount, name);
        }

        return account.Password.Length == 0
            ? throw new DeployException("Give the password of this account. Only a group managed service account, whose name ends with $, has none.")
            : account with { UserName = name };
    }

    public static bool IsManaged(string userName) => userName.Split('@')[0].EndsWith('$');

    public void Check(IisAccount account)
    {
        if (Login(account) is { Outcome: not LoginOutcome.Works } login)
        {
            throw new DeployException(login.Text);
        }
    }

    public AccountLogin Login(IisAccount account)
    {
        if (account.Identity != IisIdentity.ServiceAccount)
        {
            return LoginOf(0);
        }

        try
        {
            _ = Translate(account.UserName);
        }
        catch (DeployException ex)
        {
            return new AccountLogin(LoginOutcome.Refused, ex.Message);
        }

        if (IsManaged(account.UserName))
        {
            return new AccountLogin(LoginOutcome.Works, "This managed account exists. It has no password, so there is no more to check.");
        }

        (string user, string? domain) = Parts(account.UserName);

        // A network logon: Windows checks the password and starts nothing. An account that may not log on this way has the right
        // password all the same.
        bool ok = LogonUser(user, domain, account.Password, LogonNetwork, ProviderDefault, out SafeAccessTokenHandle token);
        int error = Marshal.GetLastPInvokeError();
        token.Dispose();
        return LoginOf(ok ? 0 : error);
    }

    /// <summary>What an error of the logon says about the account.</summary>
    internal static AccountLogin LoginOf(int error) => error switch
    {
        0 => new AccountLogin(LoginOutcome.Works, "The login works."),
        LogonTypeNotGranted => new AccountLogin(LoginOutcome.Works, "The password is right. Windows does not let this account log on over the network, so there is no more to check."),
        1326 => new AccountLogin(LoginOutcome.Wrong, Say(error)),
        1311 or 1355 => new AccountLogin(LoginOutcome.Unknown, Say(error)),
        _ => new AccountLogin(LoginOutcome.Refused, Say(error))
    };

    public SecurityIdentifier? SidOf(string pool, IisIdentity identity, string userName) => identity switch
    {
        IisIdentity.ApplicationPool => PoolSid(pool),
        IisIdentity.NetworkService => new SecurityIdentifier(WellKnownSidType.NetworkServiceSid, null),
        IisIdentity.LocalService => new SecurityIdentifier(WellKnownSidType.LocalServiceSid, null),
        IisIdentity.LocalSystem => null,
        _ => Translate(userName)
    };

    /// <summary>The account "IIS AppPool\name". Windows makes it from the name, so it is known before IIS uses the pool.</summary>
    public static SecurityIdentifier PoolSid(string pool)
    {
#pragma warning disable CA5350 // This is how Windows names these accounts; it protects nothing.
        byte[] hash = SHA1.HashData(Encoding.Unicode.GetBytes(pool.ToLowerInvariant()));
#pragma warning restore CA5350
        return new SecurityIdentifier("S-1-5-82-" + string.Join('-', Enumerable.Range(0, 5).Select(i => BitConverter.ToUInt32(hash, i * 4))));
    }

    private static (string User, string? Domain) Parts(string name) =>
        name.Split('\\') is [var domain, var user] ? (user, domain) : name.Contains('@', StringComparison.Ordinal) ? (name, null) : (name, ".");

    private static SecurityIdentifier Translate(string userName)
    {
        try
        {
            string name = userName.StartsWith(@".\", StringComparison.Ordinal) ? $@"{Environment.MachineName}\{userName[2..]}" : userName;
            return (SecurityIdentifier)new NTAccount(name).Translate(typeof(SecurityIdentifier));
        }
        catch (Exception ex) when (ex is IdentityNotMappedException or SystemException)
        {
            throw new DeployException("Windows does not know this account.");
        }
    }

    private static string Say(int error) => error switch
    {
        1326 => "The account or its password is wrong.",
        1327 => "Windows does not let this account log on: a rule for it, such as its hours or an empty password, forbids it.",
        1328 or 1329 => "This account may not log on now or on this computer.",
        1330 => "The password of this account has expired.",
        1331 => "This account is disabled.",
        1793 => "This account has expired.",
        1907 => "The password of this account must be changed first.",
        1909 => "This account is locked.",
        1311 or 1355 => "The domain does not answer, so the account cannot be checked.",
        _ => $"Windows did not accept this account: {new Win32Exception(error).Message}"
    };

    [DllImport("advapi32.dll", EntryPoint = "LogonUserW", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LogonUser(string user, string? domain, string password, int type, int provider, out SafeAccessTokenHandle token);
}
