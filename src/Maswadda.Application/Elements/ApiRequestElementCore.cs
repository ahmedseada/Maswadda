using System.Text;
using Maswadda.Application.ApiRequests;

namespace Maswadda.Application.Elements;

/// <summary>Core of the API Request card. Secrets and answers are not part of it, so its text can be copied and exported.</summary>
public sealed class ApiRequestElementCore : ElementCoreBase<ApiRequestData>
{
    private const string Hidden = "••••••";

    public ApiRequestElementCore(ApiRequestData? data = null)
        : base(ApiRequestRules.Normalize(data ?? new ApiRequestData()))
    {
    }

    public static ApiRequestElementCore Load(string? stored) => new(LoadData(stored, () => new ApiRequestData()));

    public void Set(ApiRequestData data) => Data = ApiRequestRules.Normalize(data);

    public override string ToPlainText()
    {
        if (Data.Address.Length == 0)
        {
            return string.Empty;
        }

        var text = new StringBuilder($"{Data.Method} {Data.Address}");
        string query = string.Join('&', Data.Query.Where(IsUsed).Select(r => $"{r.Name}={Shown(r)}"));
        text.Append(query.Length == 0 ? string.Empty : "?" + query);
        foreach (ApiRow header in Data.Headers.Where(IsUsed))
        {
            text.Append('\n').Append(header.Name).Append(": ").Append(Shown(header));
        }

        string body = Data.BodyKind switch
        {
            ApiBodyKind.None => string.Empty,
            ApiBodyKind.Form => string.Join('\n', Data.Form.Where(IsUsed).Select(r => $"{r.Name}={Shown(r)}")),
            _ => Data.Body
        };
        return body.Length == 0 ? text.ToString() : text.Append("\n\n").Append(body).ToString();
    }

    public override string ToMarkdown(string title)
    {
        string text = ToPlainText();
        return MarkdownBlocks.Heading(title) + (text.Length == 0 ? string.Empty : $"```http\n{text}\n```");
    }

    private static bool IsUsed(ApiRow row) => row.On && !string.IsNullOrWhiteSpace(row.Name);

    private static string Shown(ApiRow row) => row.Secret ? Hidden : row.Value;
}
