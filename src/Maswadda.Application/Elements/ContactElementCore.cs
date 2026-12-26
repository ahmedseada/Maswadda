using System.Globalization;
using System.Text;

namespace Maswadda.Application.Elements;

/// <summary>Stored data of a Contact card.</summary>
public sealed class ContactElementData
{
    public string Name { get; set; } = string.Empty;

    public string Role { get; set; } = string.Empty;

    public string Company { get; set; } = string.Empty;

    public string Phone { get; set; } = string.Empty;

    public string Email { get; set; } = string.Empty;

    public string Website { get; set; } = string.Empty;

    public string Notes { get; set; } = string.Empty;
}

/// <summary>
/// Contact element core: name, role, company, phone, email, website and notes; initials avatar with a stable colour;
/// mailto:, tel: and http(s) links; vCard 3.0 text and a .vcf file name.
/// </summary>
public sealed partial class ContactElementCore : ElementCoreBase<ContactElementData>
{
    public const string DefaultName = "New Contact";

    private static readonly string[] AvatarPalette =
    [
        "#2563EB", "#7C3AED", "#DB2777", "#DC2626", "#EA580C", "#CA8A04", "#16A34A", "#0D9488", "#0891B2", "#4F46E5"
    ];

    public ContactElementCore(ContactElementData? data = null)
        : base(data ?? CreateDefaultData())
    {
        Data.Name ??= string.Empty;
        Data.Role ??= string.Empty;
        Data.Company ??= string.Empty;
        Data.Phone ??= string.Empty;
        Data.Email ??= string.Empty;
        Data.Website ??= string.Empty;
        Data.Notes ??= string.Empty;
    }

    /// <summary>Loads a card's TextContent; non-JSON text becomes the notes.</summary>
    public static ContactElementCore Load(string? stored) =>
        new(LoadData(stored, CreateDefaultData, legacy => new ContactElementData { Name = DefaultName, Notes = legacy.Trim() }));

    public static ContactElementData CreateDefaultData() => new() { Name = DefaultName };

    public string Name
    {
        get => Data.Name;
        set => Data.Name = ElementText.OneLine(value);
    }

    public string Role
    {
        get => Data.Role;
        set => Data.Role = ElementText.OneLine(value);
    }

    public string Company
    {
        get => Data.Company;
        set => Data.Company = ElementText.OneLine(value);
    }

    public string Phone
    {
        get => Data.Phone;
        set => Data.Phone = ElementText.OneLine(value);
    }

    public string Email
    {
        get => Data.Email;
        set => Data.Email = ElementText.OneLine(value);
    }

    public string Website
    {
        get => Data.Website;
        set => Data.Website = ElementText.OneLine(value);
    }

    public string Notes
    {
        get => Data.Notes;
        set => Data.Notes = (value ?? string.Empty).Trim();
    }

    /// <summary>No spaces around the values; what is in them stays as typed.</summary>
    public void Tidy()
    {
        Name = Name;
        Role = Role;
        Company = Company;
        Phone = Phone;
        Email = Email;
        Website = Website;
        Notes = Notes;
    }

    /// <summary>"Role, Company", "Role" or "Company".</summary>
    public string Subtitle => string.Join(", ", new[] { Data.Role, Data.Company }.Where(s => !string.IsNullOrWhiteSpace(s)));

    /// <summary>Up to two initials from the first and last word of the name (email or "?" when there is no name).</summary>
    public string Initials => GetInitials(Data.Name, Data.Email);

    /// <summary>Avatar background picked from a fixed palette by a stable hash of the name.</summary>
    public string AvatarColor => AvatarPalette[StableHash(string.IsNullOrWhiteSpace(Data.Name) ? Data.Email : Data.Name) % AvatarPalette.Length];

    /// <summary>Black or white, whichever reads better on <see cref="AvatarColor"/>.</summary>
    public string AvatarForeground => ColorValue.Parse(AvatarColor).ReadableForeground().ToHex();

    /// <summary>mailto: link, or null when the email is not a plausible address.</summary>
    public Uri? EmailUri => IsPlausibleEmail(Data.Email) ? new Uri("mailto:" + Data.Email.Trim()) : null;

    /// <summary>tel: link with spaces and punctuation removed (a leading + is kept), or null without digits.</summary>
    public Uri? PhoneUri
    {
        get
        {
            string digits = NormalizePhone(Data.Phone);
            return digits.TrimStart('+').Length == 0 ? null : new Uri("tel:" + digits);
        }
    }

    /// <summary>http(s) link for the website ("https://" is added when no scheme is given); null for other schemes.</summary>
    public Uri? WebsiteUri => NormalizeWebsite(Data.Website);

    public static string GetInitials(string? name, string? fallbackEmail = null)
    {
        string[] words = (name ?? string.Empty)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(FirstLetter)
            .Where(letter => letter.Length > 0)
            .ToArray();
        if (words.Length == 0)
        {
            string fromEmail = FirstLetter(fallbackEmail ?? string.Empty);
            return fromEmail.Length > 0 ? fromEmail.ToUpperInvariant() : "?";
        }

        string initials = words.Length == 1 ? words[0] : words[0] + words[^1];
        return initials.ToUpperInvariant();
    }

    /// <summary>Keeps a leading + and the digits.</summary>
    public static string NormalizePhone(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone))
        {
            return string.Empty;
        }

        string trimmed = phone.Trim();
        var sb = new StringBuilder(trimmed.Length);
        if (trimmed.StartsWith('+'))
        {
            sb.Append('+');
        }

        foreach (char ch in trimmed)
        {
            if (char.IsAsciiDigit(ch))
            {
                sb.Append(ch);
            }
            else if (char.IsDigit(ch))
            {
                sb.Append((char)('0' + (int)char.GetNumericValue(ch)));
            }
        }

        return sb.ToString();
    }

    public static Uri? NormalizeWebsite(string? website) => HttpUrl.TryParse(website, assumeHttps: true, out Uri? uri) ? uri : null;

    public static bool IsPlausibleEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return false;
        }

        string text = email.Trim();
        int at = text.IndexOf('@');
        return at > 0 &&
               at == text.LastIndexOf('@') &&
               at < text.Length - 1 &&
               text.IndexOfAny([' ', '\t', '?', '&', '#', '/', '\\', ',', ';', '<', '>', '"']) < 0 &&
               text[(at + 1)..].Contains('.', StringComparison.Ordinal) &&
               !text.EndsWith('.');
    }

    /// <summary>vCard 3.0 (RFC 2426) text with CRLF line endings, escaped values and lines folded at 75 octets.</summary>
    public string ToVCard()
    {
        string fullName = !string.IsNullOrWhiteSpace(Data.Name) ? Data.Name
            : !string.IsNullOrWhiteSpace(Data.Company) ? Data.Company
            : !string.IsNullOrWhiteSpace(Data.Email) ? Data.Email
            : "Unnamed contact";

        string[] words = Data.Name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        string family = words.Length > 1 ? words[^1] : string.Empty;
        string given = words.Length > 1 ? string.Join(' ', words[..^1]) : words.FirstOrDefault() ?? string.Empty;

        var lines = new List<string>
        {
            "BEGIN:VCARD",
            "VERSION:3.0",
            $"N:{Escape(family)};{Escape(given)};;;",
            $"FN:{Escape(fullName)}"
        };

        AddIfPresent(lines, "ORG", Data.Company);
        AddIfPresent(lines, "TITLE", Data.Role);
        AddIfPresent(lines, "TEL;TYPE=VOICE", Data.Phone);
        AddIfPresent(lines, "EMAIL;TYPE=INTERNET", Data.Email);
        AddIfPresent(lines, "URL", WebsiteUri?.AbsoluteUri ?? Data.Website);
        AddIfPresent(lines, "NOTE", Data.Notes);
        lines.Add("END:VCARD");
        return string.Join("\r\n", lines.Select(Fold)) + "\r\n";
    }

    /// <summary>A safe "Name.vcf" file name for "Export .vcf".</summary>
    public string SuggestedFileName() => SafeFileName.Create(Data.Name, "contact", ".vcf");

    /// <summary>Name, then role and company, phone, email, website and notes on their own lines.</summary>
    public override string ToPlainText()
    {
        var lines = new List<string>();
        AddLine(lines, null, Data.Name);
        AddLine(lines, null, Subtitle);
        AddLine(lines, "Phone", Data.Phone);
        AddLine(lines, "Email", Data.Email);
        AddLine(lines, "Website", Data.Website);
        if (!string.IsNullOrWhiteSpace(Data.Notes))
        {
            lines.Add(string.Empty);
            lines.Add(Data.Notes.Trim());
        }

        return string.Join('\n', lines).Trim('\n');
    }

    /// <summary>The title heading, name and role in bold, linked phone/email/website and notes as a quote.</summary>
    public override string ToMarkdown(string title)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(Data.Name))
        {
            sb.Append("**").Append(MarkdownBlocks.EscapeInline(Data.Name)).Append("**");
            if (Subtitle.Length > 0)
            {
                sb.Append(" — ").Append(MarkdownBlocks.EscapeInline(Subtitle));
            }

            sb.Append("\n\n");
        }
        else if (Subtitle.Length > 0)
        {
            sb.Append(MarkdownExtras.EscapeBlock(Subtitle)).Append("\n\n");
        }

        AppendLinkItem(sb, "Phone", Data.Phone, PhoneUri);
        AppendLinkItem(sb, "Email", Data.Email, EmailUri);
        AppendLinkItem(sb, "Website", Data.Website, WebsiteUri);
        if (!string.IsNullOrWhiteSpace(Data.Notes))
        {
            sb.Append('\n').Append(MarkdownExtras.Blockquote(MarkdownExtras.EscapeBlock(Data.Notes.Trim())));
        }

        return MarkdownBlocks.Heading(title) + sb.ToString().TrimEnd('\n');
    }

    private static void AppendLinkItem(StringBuilder sb, string label, string value, Uri? uri)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        string text = uri is null ? MarkdownBlocks.EscapeInline(value) : MarkdownExtras.Link(value, uri.AbsoluteUri);
        sb.Append("- ").Append(label).Append(": ").Append(text).Append('\n');
    }

    private static void AddLine(List<string> lines, string? label, string value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            lines.Add(label is null ? value.Trim() : $"{label}: {value.Trim()}");
        }
    }

    private static void AddIfPresent(List<string> lines, string property, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            lines.Add($"{property}:{Escape(value.Trim())}");
        }
    }

    /// <summary>RFC 2426 text escaping: backslash, comma, semicolon and line breaks.</summary>
    private static string Escape(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace(",", "\\,", StringComparison.Ordinal)
            .Replace(";", "\\;", StringComparison.Ordinal)
            .Replace("\r\n", "\\n", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal)
            .Replace("\r", "\\n", StringComparison.Ordinal);

    /// <summary>Folds a content line into 75-octet UTF-8 chunks joined by CRLF + space, never splitting a character.</summary>
    private static string Fold(string line)
    {
        const int limit = 75;
        if (Encoding.UTF8.GetByteCount(line) <= limit)
        {
            return line;
        }

        var sb = new StringBuilder();
        int octets = 0;
        int budget = limit;
        TextElementEnumerator elements = StringInfo.GetTextElementEnumerator(line);
        while (elements.MoveNext())
        {
            string element = elements.GetTextElement();
            int size = Encoding.UTF8.GetByteCount(element);
            if (octets + size > budget)
            {
                sb.Append("\r\n ");
                octets = 0;
                budget = limit - 1;
            }

            sb.Append(element);
            octets += size;
        }

        return sb.ToString();
    }

    private static string FirstLetter(string word)
    {
        TextElementEnumerator elements = StringInfo.GetTextElementEnumerator(word);
        while (elements.MoveNext())
        {
            string element = elements.GetTextElement();
            if (char.IsLetterOrDigit(element, 0))
            {
                return element;
            }
        }

        return string.Empty;
    }

    private static int StableHash(string? text)
    {
        unchecked
        {
            uint hash = 2166136261;
            foreach (char ch in (text ?? string.Empty).Trim().ToUpperInvariant())
            {
                hash = (hash ^ ch) * 16777619;
            }

            return (int)(hash & 0x7FFFFFFF);
        }
    }
}
