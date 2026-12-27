using Maswadda.Application.ApiRequests;
using Maswadda.Application.Elements;
using Maswadda.Application.Variables;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Automation;

/// <summary>
/// Sends the request of an API Request card for a hook, with the same rules as its Send button: a saved secret goes only to a
/// server the user allowed in the card. The event's text is not used: a request is sent as it was allowed. The answer is
/// not kept; the history of the hook gets its status.
/// </summary>
public sealed class ApiRequestRunner(IApiRequestPort http, IApiSecretStore secrets, IVariableResolver? variables = null) : ICardRunner
{
    public CanvasItemType CardType => CanvasItemType.ApiRequest;

    public async Task<string?> DescribeAsync(CanvasItem card, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(card);
        try
        {
            return await CurlCommand.WriteAsync(ApiRequestElementCore.Load(card.TextContent).Data, text => FillAsync(text, card.BoardId, false, ct)).ConfigureAwait(false);
        }
        catch (ApiRequestException)
        {
            return null; // no address yet, or a variable without a value
        }
    }

    public async Task<CardRunResult> RunAsync(CanvasItem card, string? input, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(card);
        try
        {
            ApiCall call = await BuildAsync(card, ct).ConfigureAwait(false);
            ApiAnswer answer = await http.SendAsync(call, ct).ConfigureAwait(false);
            string status = $"{answer.Status} {answer.Reason}".Trim();
            return answer.Status >= 400 ? CardRunResult.Failed(status) : CardRunResult.Ok(status);
        }
        catch (ApiRequestException ex)
        {
            return CardRunResult.Failed(ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return CardRunResult.Failed("The saved values of this card could not be read.");
        }
    }

    /// <summary>The request of the card, ready to send. Its saved values are in it only when the user allowed them for this server in the card.</summary>
    /// <exception cref="ApiRequestException">Something is missing, not valid or not allowed.</exception>
    public async Task<ApiCall> BuildAsync(CanvasItem card, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(card);
        ApiRequestData data = ApiRequestElementCore.Load(card.TextContent).Data;
        HashSet<string> usedKeys = [];
        HashSet<string> usedVariables = [];
        ApiCall call = await ApiRequestBuilder.BuildAsync(data, Saved, FillWithSecretsAsync).ConfigureAwait(false);
        string server = ApiSecretGuard.ServerOf(call.Address);
        bool isServerSecret = call.IsAddressSecret && await ApiRequestBuilder.ServerAsync(data.Address, text => FillAsync(text, card.BoardId, false, ct)).ConfigureAwait(false) != server;
        var guard = new ApiSecretGuard(secrets, card.Id);
        if (guard.Check(server, isServerSecret, usedKeys, usedVariables) is not null)
        {
            throw new ApiRequestException("Its saved values were never sent to this server. Click Send in the card once and answer its question.");
        }

        guard.Claim(server, isServerSecret, usedKeys);
        return call;

        string? Saved(string key)
        {
            string? value = secrets.Get(card.Id, key);
            if (value is not null)
            {
                usedKeys.Add(key);
            }

            return value;
        }

        async Task<VariableText> FillWithSecretsAsync(string text)
        {
            VariableText filled = await FillAsync(text, card.BoardId, true, ct).ConfigureAwait(false);
            if (filled.HasSecret)
            {
                usedVariables.UnionWith(ApiSecretGuard.SecretNames(await FillAsync(text, card.BoardId, false, ct).ConfigureAwait(false)));
            }

            return filled;
        }
    }

    private Task<VariableText> FillAsync(string text, Guid padId, bool withSecrets, CancellationToken ct) =>
        variables?.ResolveAsync(text, padId, withSecrets, ct) ?? Task.FromResult(new VariableText(text, [], false));
}
