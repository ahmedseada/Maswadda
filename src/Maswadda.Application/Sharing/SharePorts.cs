using System.Net;

namespace Maswadda.Application.Sharing;

/// <summary>One open, encrypted connection that carries whole messages. One reader and one writer at a time.</summary>
public interface IShareChannel : IAsyncDisposable
{
    /// <summary>The other side's address, without its port.</summary>
    string Remote { get; }

    Task SendAsync(ReadOnlyMemory<byte> message, CancellationToken ct);

    /// <summary>The next message, or null when the other side closed. A longer one than <paramref name="maxLength"/>, asked when it arrives, throws <see cref="ShareProtocolException"/>.</summary>
    Task<byte[]?> ReceiveAsync(Func<int> maxLength, CancellationToken ct);
}

/// <summary>Listens for guests until it is disposed.</summary>
public interface IShareListener : IAsyncDisposable
{
    IPEndPoint Address { get; }

    /// <summary>What <see cref="ShareLink.Fingerprint"/> must say.</summary>
    string Fingerprint { get; }
}

/// <summary>How the two sides reach each other. Today a direct connection; a relay server can be another one.</summary>
public interface IShareTransport
{
    /// <summary>Listens on <paramref name="address"/> only, on a port the system picks, with a certificate made for this share.</summary>
    IShareListener Listen(IPAddress address, Func<IShareChannel, CancellationToken, Task> serve);

    /// <summary>Connects and checks the certificate before anything is sent.</summary>
    /// <exception cref="ShareConnectException">Nobody answered, or somebody else did.</exception>
    Task<IShareChannel> ConnectAsync(ShareLink link, CancellationToken ct);
}

public enum ShareConnectProblem
{
    NoAnswer,

    /// <summary>No network of this computer leads there.</summary>
    NoRoute,
    Refused,
    OtherComputer
}

public sealed class ShareConnectException(ShareConnectProblem problem, Exception? inner = null) : Exception(problem.ToString(), inner)
{
    public ShareConnectProblem Problem { get; } = problem;
}

/// <summary>The other side sent something that is not a message of a shared pad.</summary>
public sealed class ShareProtocolException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>An address of this computer that teammates may reach.</summary>
public sealed record ShareAddress(IPAddress Address, string Network)
{
    public override string ToString() => $"{Address}  ({Network})";
}

public interface IShareAddresses
{
    /// <summary>The likeliest first. Adapters that only this computer can use are left out.</summary>
    IReadOnlyList<ShareAddress> All();
}

/// <summary>Tells that something in the app's database changed, whoever wrote it.</summary>
public interface IStoreChangeWatch
{
    Task<IStoreChangeReader> OpenAsync(CancellationToken ct);
}

public interface IStoreChangeReader : IAsyncDisposable
{
    /// <summary>A number that is another one after every write to the database.</summary>
    Task<long> ReadAsync(CancellationToken ct);
}

/// <summary>Makes Windows open <c>maswadda://</c> links with this program, for the current user. Only ever after a click.</summary>
public interface IJoinLinkRegistration
{
    bool IsRegistered { get; }

    void Register();
}

/// <summary>Reads the files of the owner's cards. Paths stay behind it.</summary>
public interface ISharedFiles
{
    /// <summary>What a guest may know of the file: a tag that is another one after every change, made with <paramref name="salt"/>. Null when there is none.</summary>
    SharedFile? Describe(string storedPath, string? name, string salt);

    /// <summary>The bytes, or null when the file is gone or larger than <paramref name="maxBytes"/>.</summary>
    Task<byte[]?> ReadAsync(string storedPath, int maxBytes, CancellationToken ct);

    /// <summary>Where the picture of a pad's background is, from the key the pad stores.</summary>
    string? BackgroundPath(string pictureKey);
}
