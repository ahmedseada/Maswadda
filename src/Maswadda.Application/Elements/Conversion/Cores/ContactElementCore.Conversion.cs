using System.Text.RegularExpressions;
using Maswadda.Application.Elements.Conversion;

namespace Maswadda.Application.Elements;

/// <summary>
/// Conversion of Contact: one "Field: value" row per filled field. From text: "Email: …", "Phone: …" and similar rows,
/// bare e-mail addresses, phone numbers and web addresses are recognised; the first other short line is the name and
/// the rest goes into the notes.
/// </summary>
public sealed partial class ContactElementCore : IConvertibleElementCore<ContactElementCore>
{
    private static readonly Dictionary<string, string> FieldAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["name"] = nameof(ContactElementData.Name), ["full name"] = nameof(ContactElementData.Name), ["contact"] = nameof(ContactElementData.Name),
        ["role"] = nameof(ContactElementData.Role), ["title"] = nameof(ContactElementData.Role), ["job"] = nameof(ContactElementData.Role), ["position"] = nameof(ContactElementData.Role),
        ["company"] = nameof(ContactElementData.Company), ["organization"] = nameof(ContactElementData.Company), ["organisation"] = nameof(ContactElementData.Company), ["org"] = nameof(ContactElementData.Company),
        ["phone"] = nameof(ContactElementData.Phone), ["tel"] = nameof(ContactElementData.Phone), ["telephone"] = nameof(ContactElementData.Phone), ["mobile"] = nameof(ContactElementData.Phone), ["cell"] = nameof(ContactElementData.Phone),
        ["email"] = nameof(ContactElementData.Email), ["e-mail"] = nameof(ContactElementData.Email), ["mail"] = nameof(ContactElementData.Email),
        ["website"] = nameof(ContactElementData.Website), ["web"] = nameof(ContactElementData.Website), ["url"] = nameof(ContactElementData.Website), ["site"] = nameof(ContactElementData.Website),
        ["notes"] = nameof(ContactElementData.Notes), ["note"] = nameof(ContactElementData.Notes)
    };

    public static ContactElementCore LoadForConversion(string? stored, ElementConversionContext context) => Load(stored);

    public ElementContent ToContent()
    {
        var blocks = new List<ContentBlock>();
        void Add(string key, string value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                blocks.Add(new KeyValueBlock(key, value.Trim()));
            }
        }

        Add("Name", Data.Name);
        Add("Role", Data.Role);
        Add("Company", Data.Company);
        Add("Phone", Data.Phone);
        Add("Email", Data.Email);
        Add("Website", Data.Website);
        Add("Notes", Data.Notes);
        return new ElementContent(blocks);
    }

    public static ContentImport<ContactElementCore> FromContent(ElementContent content, ElementConversionContext context)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.IsSensitive)
        {
            return ContentImport<ContactElementCore>.Reject(ConversionMessages.SecretRefused);
        }

        var data = new ContactElementData();
        var notes = new List<string>();
        int recognised = 0;
        foreach (string line in content.PlainLines().Select(l => l.Trim()))
        {
            if (ContentShaping.TrySplitKeyValue(line, out string key, out string value) && FieldAliases.TryGetValue(key, out string? field))
            {
                Set(data, field, value, notes);
                recognised++;
            }
            else if (data.Email.Length == 0 && EmailPattern().IsMatch(line))
            {
                data.Email = line;
                recognised++;
            }
            else if (data.Phone.Length == 0 && PhonePattern().IsMatch(line))
            {
                data.Phone = line;
                recognised++;
            }
            else if (data.Website.Length == 0 && HttpUrl.TryParse(line, assumeHttps: false, out _))
            {
                data.Website = line;
                recognised++;
            }
            else if (data.Name.Length == 0 && line.Length <= 60 && !line.Contains(':'))
            {
                data.Name = line;
            }
            else
            {
                notes.Add(line);
            }
        }

        if (recognised == 0)
        {
            return ContentImport<ContactElementCore>.Reject("No contact details found (a phone, e-mail, website or \"Name: …\" row).");
        }

        var losses = new ConversionLosses();

        if (data.Name.Length == 0)
        {
            data.Name = string.IsNullOrWhiteSpace(content.Title) ? DefaultName : content.Title!;
        }

        data.Notes = string.Join('\n', notes.Prepend(data.Notes).Where(n => !string.IsNullOrWhiteSpace(n)));
        return ContentImport<ContactElementCore>.Accept(new ContactElementCore(data), losses, data.Name);
    }

    private static void Set(ContactElementData data, string field, string value, List<string> notes)
    {
        string clean = ElementText.OneLine(value);
        switch (field)
        {
            case nameof(ContactElementData.Name): data.Name = clean; break;
            case nameof(ContactElementData.Role): data.Role = clean; break;
            case nameof(ContactElementData.Company): data.Company = clean; break;
            case nameof(ContactElementData.Phone): data.Phone = clean; break;
            case nameof(ContactElementData.Email): data.Email = clean; break;
            case nameof(ContactElementData.Website): data.Website = clean; break;
            default: notes.Add(value.Trim()); break;
        }
    }

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex EmailPattern();

    [GeneratedRegex(@"^\+?[\d\s().-]{7,20}$")]
    private static partial Regex PhonePattern();
}
