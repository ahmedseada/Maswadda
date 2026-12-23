using System.Collections;

namespace Maswadda.Application.Validation;

/// <summary>
/// Builds the environment block for sandboxed programs: the inherited variables minus anything that looks like a
/// secret (tokens, passwords, API keys, cloud credentials, Maswadda/Idrak keys), plus quiet, non-interactive,
/// telemetry-free defaults and a private TEMP folder.
/// </summary>
public static class SandboxEnvironment
{
    private static readonly string[] SecretFragments =
    [
        "TOKEN", "SECRET", "PASSWORD", "PASSWD", "PASSPHRASE", "CREDENTIAL", "API_KEY", "APIKEY", "ACCESS_KEY",
        "PRIVATE_KEY", "CLIENT_KEY", "CONNECTION_STRING", "CONNECTIONSTRING", "COOKIE", "SESSION_KEY", "SAS_KEY"
    ];

    private static readonly string[] SecretPrefixes =
    [
        "AWS_", "AZURE_", "ARM_CLIENT", "GOOGLE_", "GCP_", "GCLOUD_", "OPENAI", "ANTHROPIC", "HF_", "HUGGING", "GITHUB_",
        "GH_", "GITLAB_", "NPM_", "YARN_NPM", "TWINE_", "PYPI_", "CARGO_REGISTRY", "DOCKER_", "KUBECONFIG", "MASWADDA_",
        "IDRAK_", "SSH_AUTH", "VAULT_", "OP_", "SLACK_", "STRIPE_", "SENTRY_", "DATABASE_URL"
    ];

    private static readonly string[] SecretSuffixes = ["_KEY", "_PAT", "_PWD", "_AUTH"];

    /// <summary>Kept even when a pattern above matches (needed by the toolchains, carry no secret).</summary>
    private static readonly HashSet<string> AlwaysKeep = new(StringComparer.OrdinalIgnoreCase)
    {
        "PATH", "PATHEXT", "SystemRoot", "SystemDrive", "windir", "ComSpec", "USERPROFILE", "HOMEDRIVE", "HOMEPATH",
        "APPDATA", "LOCALAPPDATA", "ProgramData", "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432", "NUGET_PACKAGES",
        "DOTNET_ROOT", "GOPATH", "GOROOT", "CARGO_HOME", "RUSTUP_HOME", "PSModulePath"
    };

    /// <summary>Quiet, non-interactive and reproducible defaults for every ecosystem.</summary>
    public static IReadOnlyDictionary<string, string> Defaults { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["CI"] = "true",
        ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",
        ["DOTNET_NOLOGO"] = "1",
        ["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"] = "1",
        ["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0",
        ["MSBUILDDISABLENODEREUSE"] = "1",
        ["UseSharedCompilation"] = "false",
        ["NO_COLOR"] = "1",
        ["FORCE_COLOR"] = "0",
        ["CARGO_TERM_COLOR"] = "never",
        ["PYTHONDONTWRITEBYTECODE"] = "1",
        ["PYTHONUNBUFFERED"] = "1",
        ["PYTHONIOENCODING"] = "utf-8",
        ["PIP_NO_INPUT"] = "1",
        ["GIT_TERMINAL_PROMPT"] = "0",
        ["GCM_INTERACTIVE"] = "never",
        ["npm_config_update_notifier"] = "false",
        ["npm_config_fund"] = "false",
        ["npm_config_audit"] = "false",
        ["npm_config_yes"] = "false"
    };

    public static bool IsSecretName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || AlwaysKeep.Contains(name))
        {
            return false;
        }

        string upper = name.ToUpperInvariant();
        return SecretFragments.Any(upper.Contains) ||
               SecretPrefixes.Any(p => upper.StartsWith(p, StringComparison.Ordinal)) ||
               SecretSuffixes.Any(s => upper.EndsWith(s, StringComparison.Ordinal));
    }

    /// <summary>The scrubbed variables of <paramref name="source"/> (the current process when null) plus the defaults.</summary>
    public static Dictionary<string, string> Build(IDictionary? source, string? tempDirectory, IReadOnlyDictionary<string, string>? extra = null)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in source ?? Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string key && key.Length > 0 && !key.StartsWith('=') && !IsSecretName(key))
            {
                result[key] = entry.Value as string ?? string.Empty;
            }
        }

        foreach (KeyValuePair<string, string> pair in Defaults)
        {
            result[pair.Key] = pair.Value;
        }

        if (!string.IsNullOrWhiteSpace(tempDirectory))
        {
            result["TEMP"] = tempDirectory;
            result["TMP"] = tempDirectory;
        }

        if (extra is not null)
        {
            foreach (KeyValuePair<string, string> pair in extra)
            {
                result[pair.Key] = pair.Value;
            }
        }

        return result;
    }
}
