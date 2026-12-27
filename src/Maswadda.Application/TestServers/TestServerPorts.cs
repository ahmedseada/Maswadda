using System.Text.Json.Serialization;

namespace Maswadda.Application.TestServers;

/// <summary>What the test certificate is like. The wrong ones are there to see how a browser or a program takes them.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TestCertificateKind>))]
public enum TestCertificateKind
{
    Valid,
    Expired,
    WrongName
}

/// <summary>The user's own certificate. A class without a text of its own, so no log or message can print the password by accident.</summary>
public sealed class OwnCertificate(string file, string password)
{
    public string File { get; } = file;

    public string Password { get; } = password;
}

/// <summary>One run: what is copied into the box and how it is reached.</summary>
public sealed record TestServerStart
{
    public required string Folder { get; init; }

    /// <summary>The first part of <c>name.localhost</c>.</summary>
    public required string Name { get; init; }

    /// <summary>The folder with <c>nginx.exe</c>.</summary>
    public required string Nginx { get; init; }

    public bool Https { get; init; }

    public bool RedirectToHttps { get; init; }

    public TestCertificateKind Certificate { get; init; }

    /// <summary>Used instead of a test certificate.</summary>
    public OwnCertificate? Own { get; init; }

    /// <summary>The port to try first, so that an address stays the same from one run to the next.</summary>
    public int FirstPort { get; init; }
}

/// <summary>A server that runs. Disposing it ends every process and removes the box with all that was in it.</summary>
public interface ITestServerRun : IDisposable
{
    Uri Address { get; }

    /// <summary>Null without HTTPS.</summary>
    Uri? SecureAddress { get; }

    /// <summary>Settings that look like passwords or keys: the names only, never a value.</summary>
    IReadOnlyList<string> Secrets { get; }

    /// <summary>Completes when it ended by itself, with the reason. It never fails.</summary>
    Task<string> Ended { get; }
}

/// <summary>Runs published websites with nginx in a closed box of Windows. Without that box it starts nothing.</summary>
public interface ITestServerPort
{
    /// <summary>What is wrong with a folder that should hold nginx; null when it can be used. It asks the disk.</summary>
    string? NginxProblem(string? folder);

    /// <param name="log">Gets what nginx and the app say, also when starting fails.</param>
    /// <param name="progress">What happens now, for the user.</param>
    /// <exception cref="TestServerException">It could not start; nothing is left of it.</exception>
    /// <exception cref="OperationCanceledException">The user stopped it; nothing is left of it.</exception>
    Task<ITestServerRun> StartAsync(TestServerStart start, TestServerLog log, IProgress<string>? progress = null, CancellationToken ct = default);

    /// <summary>Removes what a crash left of this app's own boxes. A box that is in use stays.</summary>
    Task CleanUpAsync();
}

/// <summary>A server that can't start, with a message for the user.</summary>
public sealed class TestServerException(string message, Exception? inner = null) : Exception(message, inner);
