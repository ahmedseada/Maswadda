using System.IO.Pipes;
using System.Text;

// Maswadda.McpBridge: lets a stdio-only MCP client reach the running Maswadda app. The client starts this program;
// it connects to Maswadda's current-user named pipe, sends the token, then relays standard input and output both ways.
// Settings: MASWADDA_MCP_PIPE and MASWADDA_MCP_TOKEN (or --pipe NAME --token TOKEN). Messages go to standard error only,
// because standard output carries the protocol.

string? pipeName = Argument(args, "--pipe") ?? Environment.GetEnvironmentVariable("MASWADDA_MCP_PIPE");
string? token = Argument(args, "--token") ?? Environment.GetEnvironmentVariable("MASWADDA_MCP_TOKEN");
if (string.IsNullOrWhiteSpace(pipeName) || string.IsNullOrWhiteSpace(token))
{
    Console.Error.WriteLine("Maswadda.McpBridge: set MASWADDA_MCP_PIPE and MASWADDA_MCP_TOKEN (copy the client config from Maswadda's AI workbench).");
    return 64;
}

await using var pipe = new NamedPipeClientStream(".", pipeName.Trim(), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
try
{
    await pipe.ConnectAsync(5000);
}
catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine($"Maswadda.McpBridge: Maswadda is not running, or its MCP server is stopped (pipe '{pipeName}'). Start it in Maswadda's AI workbench. ({ex.Message})");
    return 69;
}

await pipe.WriteAsync(Encoding.UTF8.GetBytes($"MASWADDA-MCP {token.Trim()}\n"));
await pipe.FlushAsync();
string? answer = await ReadLineAsync(pipe);
if (answer != "OK")
{
    Console.Error.WriteLine("Maswadda.McpBridge: Maswadda refused the token. Copy the client config again from the AI workbench.");
    return 77;
}

using var stop = new CancellationTokenSource();
Stream input = Console.OpenStandardInput();
Stream output = Console.OpenStandardOutput();
Task upstream = RelayAsync(input, pipe, stop.Token);
Task downstream = RelayAsync(pipe, output, stop.Token);
await Task.WhenAny(upstream, downstream);
await stop.CancelAsync();
return 0;

static async Task RelayAsync(Stream from, Stream to, CancellationToken ct)
{
    byte[] buffer = new byte[16 * 1024];
    try
    {
        int read;
        while ((read = await from.ReadAsync(buffer, ct)) > 0)
        {
            await to.WriteAsync(buffer.AsMemory(0, read), ct);
            await to.FlushAsync(ct);
        }
    }
    catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
    {
    }
}

static async Task<string?> ReadLineAsync(Stream stream)
{
    var bytes = new List<byte>();
    byte[] one = new byte[1];
    while (bytes.Count < 256 && await stream.ReadAsync(one) == 1)
    {
        if (one[0] == (byte)'\n')
        {
            return Encoding.UTF8.GetString([.. bytes]).TrimEnd('\r');
        }

        bytes.Add(one[0]);
    }

    return null;
}

static string? Argument(string[] args, string name)
{
    int index = Array.IndexOf(args, name);
    return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
}
