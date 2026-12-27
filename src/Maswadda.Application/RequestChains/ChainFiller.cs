using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Maswadda.Application.ApiRequests;
using Maswadda.Application.Elements;
using Maswadda.Application.Variables;

namespace Maswadda.Application.RequestChains;

/// <summary>
/// Puts values into the texts of one step: what an earlier step kept, then the row of the table, then the variables as they were
/// when the run was planned. Each {{name}} is replaced once, so a server's answer can't bring in a variable of the user.
/// </summary>
internal sealed class ChainFiller(PlannedStep step, IReadOnlyDictionary<string, ChainValue> row, IReadOnlyDictionary<string, ChainValue> pad, ChainMemory? memory)
{
    private static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The saved secrets of the step that were read, by their keys.</summary>
    public HashSet<string> UsedKeys { get; } = [];

    /// <summary>The secret variables that were filled in.</summary>
    public HashSet<string> UsedVariables { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>For the request itself. Without a memory, to check a request before the run, a kept value is a harmless "0".</summary>
    public Task<ApiCall> BuildAsync(ApiRequestData data) => ApiRequestBuilder.BuildAsync(data, Saved, text => Task.FromResult(ForSending(text, data.BodyKind == ApiBodyKind.Json && ReferenceEquals(text, data.Body))));

    public VariableText ForSending(string text, bool isJson = false)
    {
        List<string> missing = [];
        bool hasSecret = false;
        string filled = Replace(text, isJson, name =>
        {
            ChainValue? value = Find(name);
            if (value is null && IsKept(name) && memory is null)
            {
                return new ChainValue("0", isSecret: false, isText: false);
            }

            if (value is null)
            {
                missing.Add(name);
                return null;
            }

            hasSecret |= value.IsSecret;
            UsedVariables.UnionWith(value.Variables);
            if (value.IsSecret)
            {
                memory?.Hide(value.Text);
            }

            return value;
        });
        return new VariableText(filled, missing, hasSecret);
    }

    /// <summary>For showing: secrets and kept values stay as {{names}}.</summary>
    public string ForShowing(string text) => VariableSyntax.Replace(text, name => Find(name) is { IsSecret: false } value ? value.Text : null);

    /// <summary>The whole request as it goes out, with {{names}} and dots in place of everything that is secret.</summary>
    public string Show(ApiRequestData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        string address = ForShowing(data.Address);
        string query = Pairs(data.Query, "&");
        var text = new StringBuilder($"{data.Method} {address}{(query.Length == 0 ? string.Empty : "?" + query)}");
        foreach (ApiRow header in data.Headers.Where(IsUsed))
        {
            text.Append('\n').Append(header.Name).Append(": ").Append(ValueOf(header));
        }

        _ = data.SignIn switch
        {
            ApiSignIn.Bearer => text.Append("\nAuthorization: Bearer ").Append(SavedText(ApiRequestRules.TokenKey)),
            ApiSignIn.Basic => text.Append("\nAuthorization: Basic, as ").Append(ForShowing(data.User)).Append(" with ").Append(SavedText(ApiRequestRules.PasswordKey)),
            ApiSignIn.ApiKey => text.Append('\n').Append(data.KeyHeader).Append(": ").Append(SavedText(ApiRequestRules.ApiKeyKey)),
            _ => text
        };
        string body = data.BodyKind switch
        {
            ApiBodyKind.None => string.Empty,
            ApiBodyKind.Form => Pairs(data.Form, "\n"),
            _ => ForShowing(data.Body)
        };
        return body.Length == 0 ? text.ToString() : text.Append("\n\n").Append(body).ToString();

        string Pairs(IReadOnlyList<ApiRow> rows, string between) => string.Join(between, rows.Where(IsUsed).Select(r => $"{r.Name}={ValueOf(r)}"));
        string ValueOf(ApiRow r) => r.Secret ? SavedText(ApiRequestRules.RowKey(r.Id)) : ForShowing(r.Value);
        static bool IsUsed(ApiRow r) => r.On && !string.IsNullOrWhiteSpace(r.Name);
    }

    private string? Saved(string key)
    {
        string? value = step.Secrets.Get(step.SecretsOf, key);
        if (value is not null)
        {
            UsedKeys.Add(key);
            if (!IsOnlyNames(value))
            {
                memory?.Hide(value);
            }
        }

        return value;
    }

    /// <summary>A saved "{{token}}" is no secret itself, and it tells which value goes there.</summary>
    private string SavedText(string key) => step.Secrets.Get(step.SecretsOf, key) is { } value && IsOnlyNames(value) ? value.Trim() : ChainMemory.Hidden;

    private static bool IsOnlyNames(string value) => VariableSyntax.Replace(value, _ => string.Empty).Trim().Length == 0;

    private bool IsKept(string name) => step.KeptBefore.ContainsKey(name);

    // A name that an earlier step keeps never falls back to a variable: the user would not see that another value was sent.
    private ChainValue? Find(string name) =>
        IsKept(name) ? memory is not null && memory.TryGet(name, out ChainValue? kept) ? kept : null : row.GetValueOrDefault(name) ?? pad.GetValueOrDefault(name);

    /// <summary>
    /// In a JSON body a value from an answer or a table stays one value: inside quotes its own quotes are escaped, outside a text gets
    /// quotes. A variable of the pad goes in as it is, like in an API Request card.
    /// </summary>
    private string Replace(string text, bool isJson, Func<string, ChainValue?> valueOf)
    {
        if (!isJson)
        {
            return VariableSyntax.Replace(text, name => valueOf(name)?.Text);
        }

        bool inQuotes = false;
        int read = 0;
        return VariableSyntax.Replace(text, (name, at) =>
        {
            for (; read < at; read++)
            {
                if (text[read] == '\\' && inQuotes)
                {
                    read++;
                }
                else if (text[read] == '"')
                {
                    inQuotes = !inQuotes;
                }
            }

            ChainValue? value = valueOf(name);
            if (value is null || (!IsKept(name) && !row.ContainsKey(name)))
            {
                return value?.Text;
            }

            string quoted = JsonSerializer.Serialize(value.Text, Readable);
            return inQuotes ? quoted[1..^1] : value.IsText && IsKept(name) ? quoted : value.Text;
        });
    }
}
