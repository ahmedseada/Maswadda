using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Maswadda.Application.Deploy;

/// <summary>Everything that the administrator helper (<c>Maswadda.DeployHost</c>) can be asked. There is no command for a program, a script or a file.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "do")]
[JsonDerivedType(typeof(Read), "read")]
[JsonDerivedType(typeof(Installed), "installed")]
[JsonDerivedType(typeof(Deploy), "deploy")]
[JsonDerivedType(typeof(FindFolder), "find-folder")]
[JsonDerivedType(typeof(Switch), "switch")]
[JsonDerivedType(typeof(DeleteVersion), "delete-version")]
[JsonDerivedType(typeof(Remove), "remove")]
[JsonDerivedType(typeof(Status), "status")]
[JsonDerivedType(typeof(Log), "log")]
[JsonDerivedType(typeof(Changed), "changed")]
[JsonDerivedType(typeof(LetSee), "let-see")]
[JsonDerivedType(typeof(CreatePool), "create-pool")]
[JsonDerivedType(typeof(SetPoolAccount), "set-pool-account")]
[JsonDerivedType(typeof(ChangePool), "pool")]
[JsonDerivedType(typeof(CreateSite), "create-site")]
[JsonDerivedType(typeof(SetSiteBindings), "set-site-bindings")]
[JsonDerivedType(typeof(SetFolder), "set-folder")]
[JsonDerivedType(typeof(SetPoolOf), "set-pool-of")]
[JsonDerivedType(typeof(ChangeSite), "site")]
[JsonDerivedType(typeof(Variables), "variables")]
[JsonDerivedType(typeof(RevealVariable), "reveal-variable")]
[JsonDerivedType(typeof(SetVariables), "set-variables")]
[JsonDerivedType(typeof(ComputerVariables), "computer-variables")]
[JsonDerivedType(typeof(SetComputerVariables), "set-computer-variables")]
[JsonDerivedType(typeof(PutComputerVariableBack), "put-computer-variable-back")]
[JsonDerivedType(typeof(RestartIis), "restart-iis")]
[JsonDerivedType(typeof(IisStart), "iis-start")]
public abstract partial record DeployCommand
{
    /// <summary>Changes wait for each other; reading does not wait.</summary>
    [JsonIgnore]
    public bool OnlyReads => this is Read or Installed or Status or Log or Changed or Variables or RevealVariable or ComputerVariables or IisStart
        or PoolSettings or CheckAccount or CheckPoolAccount or PoolLogins or FindFolder;

    public sealed record Read : DeployCommand;

    public sealed record Installed : DeployCommand;

    public sealed record Status(IReadOnlyList<Guid> Projects) : DeployCommand;

    public sealed record Log(Guid Project, int Limit) : DeployCommand;

    public sealed record Changed(Guid Project) : DeployCommand;

    public sealed record LetSee(string Site, string Path) : DeployCommand;

    public sealed record Deploy(DeployRequest Request) : DeployCommand;

    public sealed record FindFolder(Guid Project, string Name, DeployTarget Target, string? Folder) : DeployCommand;

    public sealed record Switch(Guid Project, string Version) : DeployCommand;

    public sealed record DeleteVersion(Guid Project, string Version) : DeployCommand;

    public sealed record Remove(Guid Project) : DeployCommand;

    public sealed record CreatePool(string Name, IisAccount Account) : DeployCommand;

    public sealed record SetPoolAccount(string Name, IisAccount Account) : DeployCommand;

    public sealed record ChangePool(string Name, PoolAction Action) : DeployCommand;

    public sealed record CreateSite(string Name, IisBinding Binding, string Pool) : DeployCommand;

    public sealed record SetSiteBindings(string Name, IReadOnlyList<IisBinding> Bindings) : DeployCommand;

    public sealed record SetFolder(string Site, string Path, string Folder) : DeployCommand;

    public sealed record SetPoolOf(string Site, string Path, string Pool) : DeployCommand;

    public sealed record ChangeSite(string Name, SiteAction Action) : DeployCommand;

    public sealed record Variables(Guid Project) : DeployCommand;

    public sealed record RevealVariable(Guid Project, string Name) : DeployCommand;

    public sealed record SetVariables(Guid Project, IReadOnlyList<VariableChange> Changes) : DeployCommand;

    public sealed record ComputerVariables : DeployCommand;

    public sealed record SetComputerVariables(IReadOnlyList<VariableChange> Changes) : DeployCommand;

    public sealed record PutComputerVariableBack(string Name) : DeployCommand;

    public sealed record RestartIis : DeployCommand;

    public sealed record IisStart : DeployCommand;
}

public enum PoolAction
{
    Start,
    Stop,
    Recycle,
    Delete
}

public enum SiteAction
{
    Start,
    Stop,
    Delete
}

/// <summary>To the helper.</summary>
/// <param name="Command">Null cancels the command that has this id.</param>
public sealed record DeployCall(int Id, DeployCommand? Command);

/// <summary>From the helper. The first one, with the id 0, says that it is ready; its <see cref="Problem"/> says why it is not.</summary>
/// <param name="Step">What it does right now; more follows.</param>
public sealed record DeployAnswer(int Id, string? Step = null, string? Problem = null, JsonElement? Result = null, bool Cancelled = false);

/// <summary>The messages between Maswadda and its helper: four bytes with the length, then JSON.</summary>
public static class DeployWire
{
    public const int MaxCall = 256 * 1024;
    public const int MaxAnswer = 16 * 1024 * 1024;

    /// <summary>Strict: anything that is not exactly one of the messages is refused.</summary>
    public static JsonSerializerOptions Json { get; } = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        MaxDepth = 24
    };

    public static async Task WriteAsync<T>(Stream pipe, T message, int limit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(pipe);
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(message, Json);
        byte[] whole = new byte[json.Length + 4];
        try
        {
            if (json.Length > limit)
            {
                throw new DeployException("This is too much for one step.");
            }

            BinaryPrimitives.WriteInt32LittleEndian(whole, json.Length);
            json.CopyTo(whole, 4);
            await pipe.WriteAsync(whole, ct).ConfigureAwait(false);
            await pipe.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            // A password may have been in it.
            CryptographicOperations.ZeroMemory(json);
            CryptographicOperations.ZeroMemory(whole);
        }
    }

    /// <returns>Null when the other side has gone.</returns>
    /// <exception cref="InvalidDataException">It is not a message; nothing after it can be trusted. The text says nothing of what came.</exception>
    public static async Task<T?> ReadAsync<T>(Stream pipe, int limit, CancellationToken ct)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(pipe);
        byte[] head = new byte[4];
        int read = await pipe.ReadAtLeastAsync(head, 4, throwOnEndOfStream: false, ct).ConfigureAwait(false);
        if (read < 4)
        {
            return read == 0 ? null : throw new InvalidDataException("Half a message.");
        }

        int length = BinaryPrimitives.ReadInt32LittleEndian(head);
        if (length <= 0 || length > limit)
        {
            throw new InvalidDataException("A message of a wrong size.");
        }

        byte[] json = new byte[length];
        try
        {
            await pipe.ReadExactlyAsync(json, ct).ConfigureAwait(false);
            return JsonSerializer.Deserialize<T>(json, Json) ?? throw new InvalidDataException("An empty message.");
        }
        catch (EndOfStreamException)
        {
            throw new InvalidDataException("Half a message.");
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            // Without the cause: its text can hold a part of the message.
            throw new InvalidDataException("Not a message.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(json);
        }
    }
}
