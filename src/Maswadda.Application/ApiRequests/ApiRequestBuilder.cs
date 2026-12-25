using System.Text;
using System.Text.RegularExpressions;
using Maswadda.Application.Variables;

namespace Maswadda.Application.ApiRequests;

/// <summary>Turns the form of a card into a request: fills in {{variables}} and secrets, and checks what would break it.</summary>
public static partial class ApiRequestBuilder
{
    private const string FormType = "application/x-www-form-urlencoded";

    /// <param name="data">The stored form.</param>
    /// <param name="secret">Gives the value kept under a key of <see cref="IApiSecretStore"/>, or null.</param>
    /// <param name="fill">Fills in the variables of a text.</param>
    /// <exception cref="ApiRequestException">Something is missing or not valid.</exception>
    public static async Task<ApiCall> BuildAsync(ApiRequestData data, Func<string, string?> secret, Func<string, Task<VariableText>> fill)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(secret);
        ArgumentNullException.ThrowIfNull(fill);
        var filler = new Filler(secret, fill);

        // The address and the body come first, only so that every missing variable is known before anything is checked.
        VariableText address = await filler.TextAsync(data.Address).ConfigureAwait(false);
        string query = await filler.PairsAsync(data.Query, "query value").ConfigureAwait(false);
        (string? body, string? type) = data.BodyKind switch
        {
            ApiBodyKind.Json => ((await filler.TextAsync(data.Body).ConfigureAwait(false)).Text, "application/json"),
            ApiBodyKind.Text => ((await filler.TextAsync(data.Body).ConfigureAwait(false)).Text, "text/plain"),
            ApiBodyKind.Form => (await filler.PairsAsync(data.Form, "field").ConfigureAwait(false), FormType),
            _ => ((string?)null, (string?)null)
        };
        List<(string Name, string Value, bool IsSecret)> rows = [];
        foreach (ApiRow row in data.Headers.Where(r => r.On && !string.IsNullOrWhiteSpace(r.Name)))
        {
            (string value, bool isSecret) = await filler.RowAsync(row, "header").ConfigureAwait(false);
            rows.Add((row.Name.Trim(), value, isSecret));
        }

        ApiHeader? signIn = await SignInAsync(data, filler, secret).ConfigureAwait(false);
        filler.ThrowIfMissing();

        List<ApiHeader> headers = [];
        string? contentType = null;
        foreach ((string name, string value, bool isSecret) in rows)
        {
            CheckHeader(name, value);
            if (name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
            {
                contentType = value;
            }
            else
            {
                headers.Add(new ApiHeader(name, value, isSecret));
            }
        }

        if (signIn is not null)
        {
            CheckHeader(signIn.Name, signIn.Value);
            headers.RemoveAll(h => h.Name.Equals(signIn.Name, StringComparison.OrdinalIgnoreCase));
            headers.Add(signIn);
        }

        return new ApiCall
        {
            Method = data.Method,
            Address = Address(address.Text, query),
            IsAddressSecret = address.HasSecret,
            Headers = headers,
            Body = body,
            ContentType = body is null ? null : contentType ?? type,
            Timeout = TimeSpan.FromSeconds(data.TimeoutSeconds),
            AcceptLocalCertificate = data.AcceptLocalCertificate
        };
    }

    /// <summary>The server of an address as <see cref="ApiSecretGuard.ServerOf"/> writes it; null when it is not known.</summary>
    /// <param name="address">The address as typed.</param>
    /// <param name="fill">Fills in variables, without the secret ones.</param>
    public static async Task<string?> ServerAsync(string address, Func<string, Task<VariableText>> fill)
    {
        ArgumentNullException.ThrowIfNull(fill);
        try
        {
            return ApiSecretGuard.ServerOf(Address((await fill(address).ConfigureAwait(false)).Text, string.Empty));
        }
        catch (ApiRequestException)
        {
            return null;
        }
    }

    private static Uri Address(string text, string addedQuery)
    {
        text = text.Trim();
        if (text.Length == 0)
        {
            throw new ApiRequestException("Enter an address first.");
        }

        if (!text.Contains("://", StringComparison.Ordinal))
        {
            // Local servers rarely have a certificate; everything else should.
            bool local = Uri.TryCreate("http://" + text, UriKind.Absolute, out Uri? guess) && guess.IsLoopback;
            text = (local ? "http://" : "https://") + text;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out Uri? uri) || uri.Host.Length == 0 || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ApiRequestException("This is not an http or https address.");
        }

        if (uri.UserInfo.Length > 0)
        {
            throw new ApiRequestException("Put the user name and password under Sign-in, not in the address.");
        }

        string query = string.Join('&', new[] { uri.Query.TrimStart('?'), addedQuery }.Where(q => q.Length > 0));
        return new Uri(uri.GetLeftPart(UriPartial.Path) + (query.Length > 0 ? "?" + query : string.Empty));
    }

    private static async Task<ApiHeader?> SignInAsync(ApiRequestData data, Filler filler, Func<string, string?> secret)
    {
        switch (data.SignIn)
        {
            case ApiSignIn.Bearer:
                return new ApiHeader("Authorization", "Bearer " + (await FillAsync(secret(ApiRequestRules.TokenKey) ?? throw Missing("token")).ConfigureAwait(false)).Trim(), isSecret: true);
            case ApiSignIn.Basic:
                // An empty password is normal where the user name is the key.
                string pair = $"{await FillAsync(data.User).ConfigureAwait(false)}:{await FillAsync(secret(ApiRequestRules.PasswordKey) ?? string.Empty).ConfigureAwait(false)}";
                return new ApiHeader("Authorization", "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(pair)), isSecret: true);
            case ApiSignIn.ApiKey:
                return new ApiHeader(data.KeyHeader.Trim(), (await FillAsync(secret(ApiRequestRules.ApiKeyKey) ?? throw Missing("API key")).ConfigureAwait(false)).Trim(), isSecret: true);
            default:
                return null;
        }

        async Task<string> FillAsync(string text) => (await filler.TextAsync(text).ConfigureAwait(false)).Text;

        static ApiRequestException Missing(string what) => new($"Enter the {what} under Sign-in first.");
    }

    private static void CheckHeader(string name, string value)
    {
        if (!HeaderName().IsMatch(name))
        {
            throw new ApiRequestException($"\"{name}\" is not a valid header name.");
        }

        if (value.Any(c => char.IsControl(c) && c != '\t'))
        {
            throw new ApiRequestException($"The value of the header \"{name}\" has a line break or another control character.");
        }
    }

    [GeneratedRegex(@"^[A-Za-z0-9!#$%&'*+.^_`|~-]+$")]
    private static partial Regex HeaderName();

    /// <summary>Fills in texts and remembers the variables that are missing, so the user hears about all of them at once.</summary>
    private sealed class Filler(Func<string, string?> secret, Func<string, Task<VariableText>> fill)
    {
        private readonly List<string> _missing = [];

        public async Task<VariableText> TextAsync(string text)
        {
            VariableText filled = await fill(text).ConfigureAwait(false);
            _missing.AddRange(filled.Missing);
            return filled;
        }

        public async Task<(string Text, bool IsSecret)> RowAsync(ApiRow row, string what)
        {
            string value = row.Secret
                ? secret(ApiRequestRules.RowKey(row.Id)) ?? throw new ApiRequestException($"The {what} \"{row.Name}\" has no saved value. Enter it, or turn it off.")
                : row.Value;
            VariableText filled = await TextAsync(value).ConfigureAwait(false);
            return (filled.Text, filled.HasSecret || row.Secret);
        }

        public async Task<string> PairsAsync(IReadOnlyList<ApiRow> rows, string what)
        {
            List<string> pairs = [];
            foreach (ApiRow row in rows.Where(r => r.On && !string.IsNullOrWhiteSpace(r.Name)))
            {
                string value = (await RowAsync(row, what).ConfigureAwait(false)).Text;
                pairs.Add(value.Length == 0 ? Uri.EscapeDataString(row.Name) : $"{Uri.EscapeDataString(row.Name)}={Uri.EscapeDataString(value)}");
            }

            return string.Join('&', pairs);
        }

        public void ThrowIfMissing()
        {
            if (_missing.Count > 0)
            {
                throw new ApiRequestException($"Not sent. No value for: {string.Join(", ", _missing.Distinct(StringComparer.OrdinalIgnoreCase))}.");
            }
        }
    }
}
