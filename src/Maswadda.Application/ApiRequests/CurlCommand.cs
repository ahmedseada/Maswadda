using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Maswadda.Application.Variables;

namespace Maswadda.Application.ApiRequests;

/// <summary>A cURL command as a form. <see cref="Secrets"/> holds what must go to <see cref="IApiSecretStore"/>, by its key.</summary>
public sealed class CurlImport(ApiRequestData data, IReadOnlyDictionary<string, string> secrets, IReadOnlyList<string> notes)
{
    public ApiRequestData Data { get; } = data;

    public IReadOnlyDictionary<string, string> Secrets { get; } = secrets;

    /// <summary>Parts of the command that this card does not use.</summary>
    public IReadOnlyList<string> Notes { get; } = notes;
}

/// <summary>Reads and writes cURL commands as text. Nothing is ever run, and no file the command names is opened.</summary>
public static partial class CurlCommand
{
    private const int MaxLength = 1_000_000;
    private const string Json = "application/json";
    private const string FormType = "application/x-www-form-urlencoded";

    private static readonly Dictionary<string, string> LongNames = new(StringComparer.Ordinal)
    {
        ["-X"] = "--request", ["-H"] = "--header", ["-d"] = "--data", ["-u"] = "--user", ["-A"] = "--user-agent", ["-b"] = "--cookie", ["-e"] = "--referer",
        ["-m"] = "--max-time", ["-G"] = "--get", ["-I"] = "--head", ["-k"] = "--insecure", ["-F"] = "--form", ["-o"] = "--output", ["-x"] = "--proxy", ["-T"] = "--upload-file",
        ["-c"] = "--cookie-jar", ["-E"] = "--cert", ["-w"] = "--write-out", ["-K"] = "--config", ["-r"] = "--range", ["-D"] = "--dump-header", ["-U"] = "--proxy-user",
        ["-L"] = "--location", ["-s"] = "--silent", ["-S"] = "--show-error", ["-v"] = "--verbose", ["-i"] = "--include", ["-f"] = "--fail", ["-g"] = "--globoff"
    };

    /// <summary>They change only what cURL prints, or this card does them anyway.</summary>
    private static readonly HashSet<string> Silent =
        ["--location", "--silent", "--show-error", "--verbose", "--include", "--fail", "--globoff", "--compressed", "--http1.1", "--http2", "--no-progress-meter"];

    private static readonly HashSet<string> WithValue =
        ["--form", "--form-string", "--output", "--proxy", "--upload-file", "--cookie-jar", "--cert", "--key", "--cacert", "--write-out", "--config", "--range", "--dump-header", "--proxy-user",
            "--connect-timeout", "--retry", "--retry-delay", "--retry-max-time", "--max-redirs", "--resolve", "--connect-to", "--interface", "--oauth2-bearer", "--ciphers", "--limit-rate", "--unix-socket"];

    /// <summary>Writes the request with bash quoting. Its secrets, and variables without a value to show, become words like YOUR_TOKEN.</summary>
    /// <param name="data">The stored form.</param>
    /// <param name="fill">Fills in variables, but never the secret ones.</param>
    /// <exception cref="ApiRequestException">The request is not complete.</exception>
    public static async Task<string> WriteAsync(ApiRequestData data, Func<string, Task<VariableText>> fill)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(fill);
        Dictionary<string, string> names = new(StringComparer.Ordinal)
        {
            [ApiRequestRules.TokenKey] = "YOUR_TOKEN", [ApiRequestRules.PasswordKey] = "YOUR_PASSWORD", [ApiRequestRules.ApiKeyKey] = "YOUR_API_KEY"
        };
        foreach (ApiRow row in data.Query.Concat(data.Headers).Concat(data.Form).Where(r => r.Secret))
        {
            names[ApiRequestRules.RowKey(row.Id)] = Placeholder(row.Name);
        }

        // cURL gives braces in an address a meaning of its own, so no {{name}} may stay.
        async Task<VariableText> Fill(string text) =>
            await fill(text).ConfigureAwait(false) is { HasSecret: false } filled ? new VariableText(VariableSyntax.Replace(filled.Text, Placeholder), [], false)
                : throw new InvalidOperationException("A cURL text must not get secret variables.");

        ApiCall call = await ApiRequestBuilder.BuildAsync(data, names.GetValueOrDefault, Fill).ConfigureAwait(false);
        List<string> parts = ["curl"];
        if (call.Method == "HEAD")
        {
            parts.Add("--head");
        }
        else if (call.Method != (call.Body is null ? "GET" : "POST"))
        {
            parts.Add("-X " + call.Method);
        }

        parts.Add(Quote(call.Address.AbsoluteUri));
        foreach (ApiHeader header in call.Headers)
        {
            bool isBasic = data.SignIn == ApiSignIn.Basic && header.Name == "Authorization";
            parts.Add(isBasic ? "-u " + Quote($"{(await Fill(data.User).ConfigureAwait(false)).Text}:YOUR_PASSWORD") : "-H " + Quote($"{header.Name}: {header.Value}"));
        }

        if (call.Body is not null)
        {
            parts.Add("-H " + Quote("Content-Type: " + call.ContentType));
            parts.Add("--data-raw " + Quote(call.Body));
        }

        if (call.AcceptLocalCertificate && call.Address.IsLoopback)
        {
            parts.Add("-k");
        }

        return string.Join(" \\\n  ", parts);
    }

    /// <exception cref="ApiRequestException">The text is not a cURL command that can be read.</exception>
    public static CurlImport Parse(string? text)
    {
        if (text is null || !Start().IsMatch(text))
        {
            throw new ApiRequestException("This is not a cURL command. Copy one that starts with \"curl\" first.");
        }

        if (text.Length > MaxLength)
        {
            throw new ApiRequestException("This cURL command is too long.");
        }

        var reader = new Reader();
        reader.Read(Split(text.Trim()));
        return reader.Finish();
    }

    private static string Placeholder(string name) => "YOUR_" + NotWord().Replace(name.Trim(), "_").ToUpperInvariant();

    private static string Quote(string text) => $"'{text.Replace("'", @"'\''", StringComparison.Ordinal)}'";

    /// <summary>Splits the command into words, with the quoting of bash or, when it uses ^, of the Windows command prompt.</summary>
    private static List<string> Split(string text) => CmdMarks().IsMatch(text) ? SplitWindows(WithoutCarets(text)) : SplitBash(text);

    /// <summary>What cmd does before a program gets its arguments: ^ makes the next character ordinary, except inside plain quotes.</summary>
    private static string WithoutCarets(string text)
    {
        var result = new StringBuilder(text.Length);
        bool quoted = false;
        text = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '^' || quoted)
            {
                quoted ^= text[i] == '"';
                result.Append(text[i]);
            }
            else if (++i < text.Length)
            {
                // At the end of a line it joins the next one, whose first character is then ordinary.
                i += text[i] == '\n' ? 1 : 0;
                result.Append(i < text.Length ? text[i] : ' ');
            }
        }

        return result.ToString();
    }

    private static List<string> SplitWindows(string text)
    {
        List<string> words = [];
        StringBuilder? word = null;
        bool quoted = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\\')
            {
                int count = 1;
                while (i + 1 < text.Length && text[i + 1] == '\\')
                {
                    count++;
                    i++;
                }

                // Backslashes are special only in front of a quote.
                bool beforeQuote = i + 1 < text.Length && text[i + 1] == '"';
                (word ??= new StringBuilder()).Append('\\', beforeQuote ? count / 2 : count);
                if (beforeQuote && count % 2 == 1)
                {
                    word.Append('"');
                    i++;
                }
            }
            else if (c == '"')
            {
                quoted = !quoted;
                word ??= new StringBuilder();
            }
            else if (!quoted && char.IsWhiteSpace(c))
            {
                End(words, ref word);
            }
            else
            {
                (word ??= new StringBuilder()).Append(c);
            }
        }

        return Finish(words, word, quoted);
    }

    private static List<string> SplitBash(string text)
    {
        List<string> words = [];
        StringBuilder? word = null;
        char quote = '\0';
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            char next = i + 1 < text.Length ? text[i + 1] : '\0';
            if (quote == '\'')
            {
                quote = c == '\'' ? '\0' : quote;
                word!.Append(c == '\'' ? string.Empty : c.ToString());
            }
            else if (quote == '$')
            {
                if (c == '\\')
                {
                    word!.Append(Escape(text, ref i));
                }
                else if (c == '\'')
                {
                    quote = '\0';
                }
                else
                {
                    word!.Append(c);
                }
            }
            else if (quote == '"')
            {
                if (c == '"')
                {
                    quote = '\0';
                }
                else if (c == '\\' && next is '"' or '\\' or '$' or '`' or '\n')
                {
                    word!.Append(next == '\n' ? string.Empty : next.ToString());
                    i++;
                }
                else
                {
                    word!.Append(c);
                }
            }
            else if (c is '\\' or '`' && next is '\n' or '\r')
            {
                // A line that goes on; the backtick is PowerShell's sign for it.
                i += next == '\r' && i + 2 < text.Length && text[i + 2] == '\n' ? 2 : 1;
            }
            else if (c == '\\' && next != '\0')
            {
                (word ??= new StringBuilder()).Append(next);
                i++;
            }
            else if (c is '\'' or '"' || (c == '$' && next == '\''))
            {
                quote = c;
                word ??= new StringBuilder();
                i += c == '$' ? 1 : 0;
            }
            else if (char.IsWhiteSpace(c))
            {
                End(words, ref word);
            }
            else if (c is ';' or '|' or '>' or '<' || (c == '&' && (word is null || next is '&' or '\0' || char.IsWhiteSpace(next))))
            {
                // The command ends here; what follows is another one or a file. A & inside an unquoted address stays.
                break;
            }
            else
            {
                (word ??= new StringBuilder()).Append(c);
            }
        }

        return Finish(words, word, quote != '\0');
    }

    /// <summary>One escape inside $'…'. <paramref name="i"/> is on the backslash and ends on the last character it used.</summary>
    private static string Escape(string text, ref int i)
    {
        char c = ++i < text.Length ? text[i] : '\\';
        if (c is 'x' or 'u')
        {
            int length = 0;
            while (length < (c == 'x' ? 2 : 4) && i + length + 1 < text.Length && char.IsAsciiHexDigit(text[i + length + 1]))
            {
                length++;
            }

            if (length > 0)
            {
                string value = ((char)int.Parse(text.AsSpan(i + 1, length), NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString();
                i += length;
                return value;
            }
        }

        return c switch { 'n' => "\n", 'r' => "\r", 't' => "\t", '\\' or '\'' or '"' or '?' => c.ToString(), _ => "\\" + c };
    }

    private static void End(List<string> words, ref StringBuilder? word)
    {
        if (word is not null)
        {
            words.Add(word.ToString());
            word = null;
        }
    }

    private static List<string> Finish(List<string> words, StringBuilder? word, bool isOpen)
    {
        if (isOpen)
        {
            throw new ApiRequestException("A quote in this cURL command is not closed.");
        }

        End(words, ref word);
        return words;
    }

    [GeneratedRegex(@"^\s*curl(\.exe)?\s", RegexOptions.IgnoreCase)]
    private static partial Regex Start();

    [GeneratedRegex(@"\^""|\^\r?\n")]
    private static partial Regex CmdMarks();

    [GeneratedRegex(@"[^\p{L}\p{Nd}]+")]
    private static partial Regex NotWord();

    private sealed class Reader
    {
        private readonly List<ApiRow> _headers = [];
        private readonly List<string> _data = [];
        private readonly List<string> _notes = [];
        private readonly Dictionary<string, string> _secrets = new(StringComparer.Ordinal);
        private string? _method;
        private string? _address;
        private string? _user;
        private string? _password;
        private string? _token;
        private int _timeout = ApiRequestData.DefaultTimeout;
        private bool _dataInQuery;
        private bool _isHead;
        private bool _acceptCertificate;

        public void Read(List<string> words)
        {
            bool onlyAddresses = false;
            for (int i = 1; i < words.Count; i++)
            {
                string word = words[i];
                if (onlyAddresses || word.Length < 2 || word[0] != '-')
                {
                    TakeAddress(word);
                    continue;
                }

                if (word == "--")
                {
                    onlyAddresses = true;
                    continue;
                }

                string name = word;
                string? attached = null;
                if (word[1] != '-')
                {
                    // -sSL is three flags in one word, and -XPOST is a flag with its value.
                    string first = word[..2];
                    name = LongNames.GetValueOrDefault(first, first);
                    if (word.Length > 2 && TakesValue(name))
                    {
                        attached = word[2..];
                    }
                    else if (word.Length > 2)
                    {
                        words.Insert(i + 1, "-" + word[2..]);
                    }
                }

                if (!TakesValue(name))
                {
                    Flag(name);
                }
                else if (attached is not null || i + 1 < words.Count)
                {
                    Value(name, attached ?? words[++i]);
                }
                else
                {
                    throw new ApiRequestException($"The cURL command ends after {name}, which needs a value.");
                }
            }
        }

        public CurlImport Finish()
        {
            if (_address is null)
            {
                throw new ApiRequestException("This cURL command has no address.");
            }

            (string address, IReadOnlyList<ApiRow> query, string? user, string? password) = ApiRequestRules.SplitAddress(_address);
            _user ??= user;
            _password ??= password;
            string body = string.Join('&', _data);
            bool hasBody = _data.Count > 0 && !_dataInQuery;
            string method = (_method ?? (_isHead ? "HEAD" : hasBody ? "POST" : "GET")).ToUpperInvariant();
            if (!ApiRequestRules.Methods.Contains(method))
            {
                throw new ApiRequestException($"This card can't send the method {method}.");
            }

            (ApiBodyKind kind, string text, IReadOnlyList<ApiRow> form) = hasBody ? Body(body) : (ApiBodyKind.None, string.Empty, []);
            query = Keep(_dataInQuery ? [.. query, .. ApiRequestRules.SplitPairs(body)] : query);
            form = Keep(form);
            IReadOnlyList<ApiRow> headers = Keep(_headers);
            ApiSignIn signIn = _user is not null ? ApiSignIn.Basic : _token is not null ? ApiSignIn.Bearer : ApiSignIn.None;
            Add(ApiRequestRules.PasswordKey, _user is null ? null : _password);
            Add(ApiRequestRules.TokenKey, signIn == ApiSignIn.Bearer ? _token : null);
            var data = new ApiRequestData
            {
                Method = method,
                // cURL's own default when the scheme is missing.
                Address = address.Contains("://", StringComparison.Ordinal) || address.StartsWith("{{", StringComparison.Ordinal) ? address : "http://" + address,
                Query = query,
                Headers = headers,
                BodyKind = kind,
                Body = text,
                Form = form,
                SignIn = signIn,
                User = _user ?? string.Empty,
                TimeoutSeconds = _timeout,
                AcceptLocalCertificate = _acceptCertificate
            };
            return new CurlImport(ApiRequestRules.Normalize(data), _secrets, _notes);
        }

        private static bool TakesValue(string name) => WithValue.Contains(name) || name is
            "--request" or "--header" or "--data" or "--data-raw" or "--data-ascii" or "--data-binary" or "--data-urlencode" or "--json" or "--user" or "--url"
            or "--user-agent" or "--cookie" or "--referer" or "--max-time";

        private void TakeAddress(string address)
        {
            if (_address is null)
            {
                _address = address;
            }
            else
            {
                _notes.Add("a second address");
            }
        }

        private void Flag(string name)
        {
            switch (name)
            {
                case "--get":
                    _dataInQuery = true;
                    break;
                case "--head":
                    _isHead = true;
                    break;
                case "--insecure":
                    _acceptCertificate = true;
                    break;
                default:
                    if (!Silent.Contains(name))
                    {
                        _notes.Add(name.Split('=')[0]);
                    }

                    break;
            }
        }

        private void Value(string name, string value)
        {
            switch (name)
            {
                case "--request":
                    _method = value;
                    break;
                case "--url":
                    TakeAddress(value);
                    break;
                case "--header":
                    Header(value);
                    break;
                case "--user-agent":
                    _headers.Add(new ApiRow { Name = "User-Agent", Value = value });
                    break;
                case "--referer":
                    _headers.Add(new ApiRow { Name = "Referer", Value = value });
                    break;
                case "--cookie" when value.Contains('=', StringComparison.Ordinal):
                    _headers.Add(new ApiRow { Name = "Cookie", Value = value });
                    break;
                case "--user":
                    string[] signIn = value.Split(':', 2);
                    (_user, _password) = (signIn[0], signIn.Length == 2 ? signIn[1] : null);
                    break;
                case "--data-raw":
                    _data.Add(value);
                    break;
                case "--data" or "--data-ascii" or "--data-binary" or "--json" when !value.StartsWith('@'):
                    // Only --data-binary and --json keep line breaks; a quoted one in --data is part of the text as well.
                    _data.Add(value);
                    if (name == "--json" && !HasHeader("Content-Type"))
                    {
                        _headers.Add(new ApiRow { Name = "Content-Type", Value = Json });
                        _headers.Add(new ApiRow { Name = "Accept", Value = Json });
                    }

                    break;
                case "--data-urlencode" when value.IndexOfAny(['=', '@']) is var at && (at < 0 || value[at] == '='):
                    _data.Add(at < 0 ? Uri.EscapeDataString(value) : (at == 0 ? string.Empty : value[..(at + 1)]) + Uri.EscapeDataString(value[(at + 1)..]));
                    break;
                case "--max-time" when double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) && seconds > 0:
                    _timeout = (int)Math.Clamp(Math.Ceiling(seconds), 1, ApiRequestRules.MaxTimeout);
                    break;
                default:
                    // Never the value: it can be a password or a path.
                    _notes.Add(name.StartsWith("--data", StringComparison.Ordinal) || name is "--json" or "--cookie" ? $"the file that {name} names" : name);
                    break;
            }
        }

        private void Header(string text)
        {
            int colon = text.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
            {
                // "Name;" is an empty header, and anything else is not one.
                _headers.AddRange(text.EndsWith(';') ? [new ApiRow { Name = text[..^1].Trim() }] : []);
                return;
            }

            (string name, string value) = (text[..colon].Trim(), text[(colon + 1)..].Trim());
            if (name.Equals("Authorization", StringComparison.OrdinalIgnoreCase))
            {
                if (value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                {
                    _token = value[7..].Trim();
                    return;
                }

                if (value.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase) && FromBase64(value[6..].Trim()) is [var user, var password])
                {
                    (_user, _password) = (user, password);
                    return;
                }
            }

            if (value.Length > 0)
            {
                _headers.Add(new ApiRow { Name = name, Value = value });
            }
        }

        private static string[]? FromBase64(string text)
        {
            byte[] bytes = new byte[text.Length];
            return Convert.TryFromBase64String(text, bytes, out int count) ? Encoding.UTF8.GetString(bytes, 0, count).Split(':', 2) : null;
        }

        private bool HasHeader(string name) => _headers.Exists(h => h.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

        private (ApiBodyKind Kind, string Text, IReadOnlyList<ApiRow> Form) Body(string body)
        {
            string? type = _headers.Find(h => h.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))?.Value;
            if (type is not null && type.Split(';')[0].Trim().Equals(Json, StringComparison.OrdinalIgnoreCase))
            {
                RemoveType();
                return (ApiBodyKind.Json, body, []);
            }

            bool isForm = type is null || type.Split(';')[0].Trim().Equals(FormType, StringComparison.OrdinalIgnoreCase);
            if (isForm && FormText().IsMatch(body))
            {
                RemoveType();
                return (ApiBodyKind.Form, string.Empty, ApiRequestRules.SplitPairs(body));
            }

            if (type is null)
            {
                // What cURL sends when the command names no type.
                _headers.Add(new ApiRow { Name = "Content-Type", Value = FormType });
            }

            return (ApiBodyKind.Text, body, []);
        }

        private void RemoveType() => _headers.RemoveAll(h => h.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase));

        /// <summary>Takes the secret values out of the rows, to be kept elsewhere.</summary>
        private List<ApiRow> Keep(IReadOnlyList<ApiRow> rows) => [.. rows.Select(row =>
        {
            if (!ApiRequestRules.IsSecretName(row.Name))
            {
                return row;
            }

            Add(ApiRequestRules.RowKey(row.Id), row.Value);
            return row with { Value = string.Empty, Secret = true };
        })];

        private void Add(string key, string? value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                _secrets[key] = value;
            }
        }
    }

    /// <summary>"a=1&amp;b=2". Names have no spaces or signs of JSON or XML; values have no line breaks.</summary>
    [GeneratedRegex(@"^[^\s={}\[\]""<&]+=[^\r\n&]*(&[^\s={}\[\]""<&]+=[^\r\n&]*)*$")]
    private static partial Regex FormText();
}
