using System.Text.RegularExpressions;

namespace Maswadda.Application.StagedWriting;

/// <summary>
/// Spots files that look like credentials (by name or by content) so their content is never written into a review
/// bundle or a prompt, and the user is warned before such a file is applied.
/// </summary>
public static partial class CredentialFileDetector
{
    private static readonly string[] SecretExtensions =
    [
        ".pfx", ".p12", ".pem", ".key", ".jks", ".keystore", ".kdbx", ".ppk", ".asc", ".gpg", ".snk", ".publishsettings"
    ];

    private static readonly string[] SecretFileNames =
    [
        ".env", "id_rsa", "id_dsa", "id_ecdsa", "id_ed25519", ".npmrc", ".pypirc", ".netrc", "_netrc", ".git-credentials",
        "credentials", "credentials.json", "secrets.json", "client_secret.json", "service-account.json", ".htpasswd"
    ];

    /// <summary>A short reason when the file looks like it holds credentials; null otherwise.</summary>
    /// <param name="relativePath">The file's path.</param>
    /// <param name="content">Its text, when known (only the first 64 KB is scanned).</param>
    public static string? Detect(string relativePath, string? content = null)
    {
        string name = Path.GetFileName(relativePath.Replace('\\', '/').TrimEnd('/'));
        string lower = name.ToLowerInvariant();

        bool isEnvTemplate = lower.EndsWith(".example", StringComparison.Ordinal)
            || lower.EndsWith(".sample", StringComparison.Ordinal)
            || lower.EndsWith(".template", StringComparison.Ordinal);
        if (lower == ".env" || (lower.StartsWith(".env.", StringComparison.Ordinal) && !isEnvTemplate))
        {
            return "environment file (.env) usually holds secrets";
        }

        if (SecretFileNames.Contains(lower, StringComparer.Ordinal))
        {
            return $"\"{name}\" usually holds credentials";
        }

        string extension = Path.GetExtension(lower);
        if (SecretExtensions.Contains(extension, StringComparer.Ordinal))
        {
            return $"{extension} files hold keys or certificates";
        }

        if (string.IsNullOrEmpty(content))
        {
            return null;
        }

        string sample = content.Length > 65536 ? content[..65536] : content;
        if (PrivateKeyBlock().IsMatch(sample))
        {
            return "contains a private key block";
        }

        if (AwsAccessKey().IsMatch(sample))
        {
            return "contains what looks like an AWS access key";
        }

        if (GitHubToken().IsMatch(sample) || SlackToken().IsMatch(sample) || OpenAiStyleKey().IsMatch(sample))
        {
            return "contains what looks like an access token";
        }

        if (ConnectionStringPassword().IsMatch(sample))
        {
            return "contains a password in a connection string or setting";
        }

        return null;
    }

    [GeneratedRegex(@"-----BEGIN (?:RSA |EC |DSA |OPENSSH |ENCRYPTED |PGP )?PRIVATE KEY(?: BLOCK)?-----")]
    private static partial Regex PrivateKeyBlock();

    [GeneratedRegex(@"\b(?:AKIA|ASIA)[0-9A-Z]{16}\b")]
    private static partial Regex AwsAccessKey();

    [GeneratedRegex(@"\b(?:ghp|gho|ghu|ghs|ghr)_[A-Za-z0-9]{30,}\b|\bgithub_pat_[A-Za-z0-9_]{40,}\b")]
    private static partial Regex GitHubToken();

    [GeneratedRegex(@"\bxox[abprs]-[A-Za-z0-9-]{10,}\b")]
    private static partial Regex SlackToken();

    [GeneratedRegex(@"\bsk-(?:ant-|proj-)?[A-Za-z0-9_-]{32,}\b")]
    private static partial Regex OpenAiStyleKey();

    // "Password=hunter2;" or "password": "hunter2" with a literal value (placeholders such as ${X}, <x>, ***, empty are ignored).
    [GeneratedRegex(@"(?i)\b(?:password|pwd|passwd|secret|api[_-]?key|client[_-]?secret)\b\s*[""']?\s*[:=]\s*[""']?(?![\s""';,]|\$\{|<|\*{3}|%\w+%|\{\{)[^\s""';,]{6,}")]
    private static partial Regex ConnectionStringPassword();
}
