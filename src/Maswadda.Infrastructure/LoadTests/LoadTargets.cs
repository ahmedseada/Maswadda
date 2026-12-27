using System.Net;
using System.Security.Cryptography;
using System.Text;
using Maswadda.Application.ApiRequests;
using Maswadda.Application.Automation;
using Maswadda.Application.Elements;
using Maswadda.Application.Launcher;
using Maswadda.Application.LoadTests;
using Maswadda.Application.Ports;
using Maswadda.Application.RequestChains;
using Maswadda.Application.Variables;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Infrastructure.Launcher;

namespace Maswadda.Infrastructure.LoadTests;

/// <summary>What a load test sends, ready to start. It holds values of variables, so it lives only while the test runs.</summary>
/// <param name="Mark">Names what is measured by its stored text, without any value of a variable.</param>
/// <param name="Host">The server for a question, without secrets; those of a chain with commas; null for a command.</param>
/// <param name="IsLocal">A command, or an address that can only be this computer.</param>
/// <param name="Method">The HTTP method; null for a command, and for a chain unless it has a DELETE.</param>
/// <param name="SecretNames">Secret variables that go along with a typed address.</param>
public sealed record LoadTarget(string Mark, string? Host, bool IsLocal, string? Method, IReadOnlyList<string> SecretNames, Func<ILoadSender> CreateSender)
{
    public bool IsCommand => Host is null;

    /// <summary>What to say about a chain; null for everything else.</summary>
    public LoadChain? Chain { get; init; }
}

/// <summary>A chain as a target: one measured answer is one whole run of it.</summary>
/// <param name="MostRequests">Of one run.</param>
/// <param name="Servers">All of them, without secrets.</param>
/// <param name="HasServerFromAnswer">A step goes where an earlier answer says. In a test it goes to no server that is not among these.</param>
public sealed record LoadChain(int MostRequests, IReadOnlyList<string> Servers, IReadOnlyList<string> Sends, bool HasServerFromAnswer);

/// <summary>A target that can't be measured, with a message for the user.</summary>
public sealed class LoadTargetException(string message) : Exception(message);

/// <summary>
/// Turns what a Load Test card names into something to send. The request of an API Request card, the chain of a Request Chain card and the
/// command of a Command card are built by the same code, with the same permissions, as when a hook runs those cards.
/// </summary>
public sealed class LoadTargets(IApiRequestPort http, IApiSecretStore secrets, IVariableResolver variables, CommandRuns runs, CommandApprovals approvals, PadVariables padVariables, IBoardRepository pads, ICanvasItemRepository cards)
{
    private readonly ApiRequestRunner _requests = new(http, secrets, variables);
    private readonly CommandRunner _commands = new(runs, approvals, padVariables, pads);

    /// <summary>The cards that can be measured.</summary>
    public static bool CanMeasure(CanvasItemType type) => type is CanvasItemType.ApiRequest or CanvasItemType.RequestChain or CanvasItemType.Command;

    /// <summary>True for localhost, names that end in .localhost, 127.0.0.0/8 and ::1. Every other name can lead to another computer.</summary>
    public static bool IsThisComputer(Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);
        string host = address.IdnHost;
        return address.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6
            ? IPAddress.TryParse(host, out IPAddress? ip) && IPAddress.IsLoopback(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip)
            : host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
    }

    /// <param name="address">As typed; not used with a card.</param>
    /// <param name="card">An API Request, Request Chain or Command card, or null.</param>
    /// <exception cref="LoadTargetException">It can't be measured; the message says why.</exception>
    public async Task<LoadTarget> PrepareAsync(string address, CanvasItem? card, Guid padId, CancellationToken ct = default)
    {
        try
        {
            if (card?.ItemType == CanvasItemType.Command)
            {
                (string command, string folder, IReadOnlyList<string> hidden) = await _commands.PrepareAsync(card, ct).ConfigureAwait(false);
                return Directory.Exists(folder)
                    ? new LoadTarget(MarkOf("command", card.TextContent), null, true, null, [], () => new CommandLoadSender(command, folder, hidden))
                    : throw new LoadTargetException($"The folder is not there: {folder}");
            }

            if (card?.ItemType == CanvasItemType.RequestChain)
            {
                return await OfChainAsync(card, ct).ConfigureAwait(false);
            }

            if (card is not null)
            {
                return CanMeasure(card.ItemType)
                    ? await OfAsync(await _requests.BuildAsync(card, ct).ConfigureAwait(false), MarkOf("request", card.TextContent), ApiRequestElementCore.Load(card.TextContent).Data.Address, padId, [], ct).ConfigureAwait(false)
                    : throw new LoadTargetException("Only an API Request, a Request Chain or a Command card can be measured.");
            }

            ApiCall call = await ApiRequestBuilder.BuildAsync(new ApiRequestData { Address = address }, _ => null, text => variables.ResolveAsync(text, padId, withSecrets: true, ct)).ConfigureAwait(false);
            IReadOnlyList<string> names = call.IsAddressSecret ? ApiSecretGuard.SecretNames(await variables.ResolveAsync(address, padId, withSecrets: false, ct).ConfigureAwait(false)) : [];
            return await OfAsync(call, MarkOf("address", address.Trim()), address, padId, names, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ApiRequestException or LauncherException)
        {
            throw new LoadTargetException(ex.Message);
        }
        catch (Exception ex) when (card is not null && ex is IOException or UnauthorizedAccessException)
        {
            throw new LoadTargetException("The saved values of this card could not be read.");
        }
    }

    /// <summary>The user allows a chain on its own card; here nothing is allowed.</summary>
    private async Task<LoadTarget> OfChainAsync(CanvasItem card, CancellationToken ct)
    {
        var once = new SecretsReadOnce(secrets);
        ChainPlan plan = await Runner(http).PlanAsync(card, ct).ConfigureAwait(false);
        if (plan.Problem is { } problem)
        {
            throw new LoadTargetException(problem);
        }

        if (!await Runner(http).IsAllowedAsync(plan, ct).ConfigureAwait(false))
        {
            throw new LoadTargetException("This chain was changed or never allowed. Click Run on its card once and answer its question.");
        }

        return new LoadTarget(MarkOf("chain", plan.Content), string.Join(", ", plan.ShownServers), plan.IsLocal, plan.Deletes ? "DELETE" : null, [], () => new ChainLoadSender(plan, (port, options) => Runner(port).NewRun(plan, options)))
        {
            Chain = new LoadChain(plan.MostRequests, plan.ShownServers, plan.Sends, plan.HasServerFromAnswer)
        };

        RequestChainRunner Runner(IApiRequestPort port) => new(port, once, cards, approvals, variables);
    }

    private async Task<LoadTarget> OfAsync(ApiCall call, string mark, string written, Guid padId, IReadOnlyList<string> secretNames, CancellationToken ct)
    {
        bool isLocal = IsThisComputer(call.Address);
        string host = ApiSecretGuard.ServerOf(call.Address);
        if (call.IsAddressSecret && await ApiRequestBuilder.ServerAsync(written, text => variables.ResolveAsync(text, padId, withSecrets: false, ct)).ConfigureAwait(false) != host)
        {
            host = "a server whose name is in a secret variable";
        }

        // The same words can lead to another server when a variable got another value; those times must not be compared.
        return new LoadTarget(MarkOf(mark, host), host, isLocal, call.Method, secretNames, () => new HttpLoadSender(call, isLocal));
    }

    private static string MarkOf(string kind, string? stored) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{kind}\n{stored}")).AsSpan(0, 16));
}
