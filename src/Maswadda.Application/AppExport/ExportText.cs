using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Maswadda.Application.ApiRequests;
using Maswadda.Application.Elements;
using Maswadda.Application.StagedWriting;

namespace Maswadda.Application.AppExport;

/// <summary>
/// Takes out of the texts of exported cards what tells about this PC and its user: keys and passwords, folders, and the
/// names given to it. Each leaves <see cref="Gap"/>, so that the user sees that something is missing. It hides too much rather
/// than too little.
/// </summary>
public sealed partial class ExportText
{
    public const string Gap = "[left out]";

    /// <summary>Account names that are ordinary words: hiding them would tear holes into texts and protect nobody.</summary>
    private static readonly HashSet<string> OrdinaryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "user", "users", "admin", "administrator", "owner", "guest", "home", "test", "public", "default", "work", "office", "desktop", "laptop", "windows", "computer"
    };

    // A folder can be written with \, \\ (in code) or /. Its last part ends at a space, the others may have some.
    private const string Separator = @"[\\/]{1,4}";
    private const string Part = @"[^\\/:*?""<>|\r\n\t]";
    private const string PartEnd = @"[^\s\\/:*?""<>|',;)\]}]";

    private readonly Regex? _names;
    private readonly Regex? _folders;
    private readonly string[] _known;

    /// <param name="names">Of the user and the PC.</param>
    /// <param name="folders">Folders of this PC, which can have spaces in their names.</param>
    /// <param name="secrets">Values that are secret by themselves, such as those of secret variables.</param>
    public ExportText(IEnumerable<string?> names, IEnumerable<string?> folders, IEnumerable<string?> secrets)
    {
        string[] wanted = [.. names.OfType<string>().Select(n => n.Trim()).Where(n => n.Length >= 3 && !OrdinaryNames.Contains(n)).Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(n => n.Length)];
        _names = wanted.Length == 0 ? null
            : new Regex($@"(?<![\p{{L}}\p{{N}}])(?:{string.Join('|', wanted.Select(Regex.Escape))})(?![\p{{L}}\p{{N}}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        _known = [.. secrets.OfType<string>().Where(s => s.Trim().Length >= 4).Distinct(StringComparer.Ordinal).OrderByDescending(s => s.Length)];
        string[] places = [.. folders.OfType<string>().Select(f => f.TrimEnd('\\', '/')).Where(f => f.Length > 3).Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(f => f.Length)];
        _folders = places.Length == 0 ? null
            : new Regex($@"(?:{string.Join('|', places.Select(f => string.Join(Separator, f.Split('\\', '/').Select(Regex.Escape))))})(?:{Separator}(?:{Part}+{Separator})*{PartEnd}*)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    /// <summary>How often something was taken out so far.</summary>
    public int Gaps { get; private set; }

    public string Clean(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        foreach (string known in _known)
        {
            for (int at = text.IndexOf(known, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(known, at + Gap.Length, StringComparison.OrdinalIgnoreCase))
            {
                text = text[..at] + Hide() + text[(at + known.Length)..];
            }
        }

        text = _folders?.Replace(text, _ => Hide()) ?? text;
        text = AddressValue().Replace(text, m => ApiRequestRules.IsSecretName(m.Groups["name"].Value) ? m.Groups["name"].Value + "=" + Hide() : m.Value);
        text = CredentialFileDetector.Replace(text, Hide);
        text = DriveFolder().Replace(text, _ => Hide());
        text = NetworkFolder().Replace(text, _ => Hide());
        return _names?.Replace(text, _ => Hide()) ?? text;
    }

    /// <summary>
    /// A folder that the user chose for the other computer too, as the one of an app in IIS. Null when it tells about this PC or its user:
    /// it holds a name, a secret, or is in a folder of this PC.
    /// </summary>
    public string? FolderForOthers(string? folder) =>
        folder is { Length: > 0 } && (_known.Any(k => folder.Contains(k, StringComparison.OrdinalIgnoreCase)) || _folders?.IsMatch(folder) == true || _names?.IsMatch(folder) == true || folder.Contains(@"\Users\", StringComparison.OrdinalIgnoreCase))
            ? null : folder;

    /// <summary>The same for a card that keeps JSON: its texts are cleaned one by one, so it stays readable.</summary>
    public string CleanJson(string json)
    {
        JsonNode? root = JsonNode.Parse(json);
        return (Walk(root)?.ToJsonString(ElementJson.Options)) ?? json;
    }

    private JsonNode? Walk(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject data:
                foreach (string name in data.Select(p => p.Key).ToList())
                {
                    Put(data[name], clean => data[name] = clean);
                }

                break;
            case JsonArray list:
                for (int i = 0; i < list.Count; i++)
                {
                    int at = i;
                    Put(list[at], clean => list[at] = clean);
                }

                break;
        }

        return node;
    }

    private void Put(JsonNode? value, Action<string> set)
    {
        if (value is JsonValue text && text.GetValueKind() == JsonValueKind.String)
        {
            string before = text.GetValue<string>();
            string after = Clean(before);
            if (after != before)
            {
                set(after);
            }
        }
        else
        {
            _ = Walk(value);
        }
    }

    private string Hide()
    {
        Gaps++;
        return Gap;
    }

    [GeneratedRegex(@"(?<=[?&;])(?<name>[A-Za-z0-9_.\-]{1,60})=(?!\[left out\])[^&#\s""'<>]+")]
    private static partial Regex AddressValue();

    /// <summary>C:\a b\c.txt, C:/a/c.txt, and the same written in code with two backslashes. The last part ends at a space.</summary>
    [GeneratedRegex(@"(?<![\p{L}\p{N}])[A-Za-z]:(?:\\{1,4}(?:[^\\/:*?""<>|\r\n\t]+\\{1,4})*[^\s\\/:*?""<>|',;)\]}]*|/{1,2}(?:[^\\/:*?""<>|\s]+/)*[^\s\\/:*?""<>|',;)\]}]*)")]
    private static partial Regex DriveFolder();

    /// <summary>\\server\share\…</summary>
    [GeneratedRegex(@"(?<![\\\p{L}\p{N}])(?:\\\\|\\\\\\\\)[A-Za-z0-9][A-Za-z0-9.\-]+\\{1,2}[\p{L}\p{N}_$][^\s""<>|*?]*")]
    private static partial Regex NetworkFolder();
}
