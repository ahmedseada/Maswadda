using Maswadda.Application.Deploy;

namespace Maswadda.Infrastructure.Deploy;

/// <summary>Windows' own variables, as Windows keeps them and not as this program got them when it started.</summary>
public sealed class WindowsVariables : IWindowsVariables
{
    public string Computer => Environment.MachineName;

    public string User => $@"{Environment.UserDomainName}\{Environment.UserName}";

    public string? Find(string name, VariableTarget where) =>
        Environment.GetEnvironmentVariable(name, where == VariableTarget.Computer ? EnvironmentVariableTarget.Machine : EnvironmentVariableTarget.User);

    public void SetOfUser(string name, string value)
    {
        if (VariableRules.ProblemOfNameInWindows(name) is { } problem)
        {
            throw new DeployException(problem);
        }

        try
        {
            Environment.SetEnvironmentVariable(name, value, EnvironmentVariableTarget.User);
        }
        catch (Exception ex) when (ex is ArgumentException or System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            throw new DeployException($"Windows did not take {name}.");
        }
    }

    public bool IsThere(string path)
    {
        try
        {
            return Path.Exists(path);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
