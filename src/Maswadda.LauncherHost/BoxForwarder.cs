using System.Buffers.Binary;
using System.Globalization;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;

namespace Maswadda.LauncherHost;

/// <summary>
/// Runs in the closed box of a Test Server card. Windows lets nobody outside reach a port in there, only a named pipe that the box
/// opens. So this joins each pipe with one port of the box, and never with anything else. The other way round, a port of the box leads
/// to a pipe of Maswadda, which joins it with the one port of the PC that the user chose.
/// </summary>
/// <param name="ways">"pipe=port" for each way in, "out=port=pipe" for the way out.</param>
public sealed class BoxForwarder(IReadOnlyList<string> ways)
{
    public const string Word = "forward";

    /// <summary>The pipe that says whether a port of the box answers: a port as 4 bytes in, one byte out.</summary>
    public const string AskPipe = "ask";

    /// <summary>Marks the way out: the port in the box, then the pipe of Maswadda.</summary>
    public const string Out = "out";

    /// <summary>What a pipe is called in the box. Outside, its name has the box's folder of names before it.</summary>
    public const string Local = @"LOCAL\";

    private const int Waiting = 8;
    private const int PipeTimeout = 5_000;

    public int Run()
    {
        var all = new List<Task>();
        foreach (string way in ways)
        {
            string[] parts = way.Split('=');
            if (parts[0] == Out)
            {
                var listener = new TcpListener(IPAddress.Loopback, int.Parse(parts[1], CultureInfo.InvariantCulture)) { ExclusiveAddressUse = true };
                listener.Start(); // before the first pipe, so it is there when the box answers
                all.Add(LeadOutAsync(listener, parts[2]));
                continue;
            }

            int port = int.Parse(parts[1], CultureInfo.InvariantCulture);
            all.AddRange(Enumerable.Range(0, Waiting).Select(_ => ServeAsync(parts[0], pipe => JoinAsync(pipe, port))));
        }

        all.Add(ServeAsync(AskPipe, AnswerAsync));
        Task.WhenAny(all).GetAwaiter().GetResult(); // each goes on until the box ends, so one that ended is a fault
        return 1;
    }

    private static async Task ServeAsync(string name, Func<NamedPipeServerStream, Task> serve)
    {
        while (true)
        {
            var pipe = new NamedPipeServerStream(Local + name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            try
            {
                await pipe.WaitForConnectionAsync().ConfigureAwait(false);
            }
            catch (IOException)
            {
                await pipe.DisposeAsync().ConfigureAwait(false); // it left before it was served
                continue;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await using (pipe.ConfigureAwait(false))
                    {
                        await serve(pipe).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
                {
                    // One of the two went away.
                }
            });
        }
    }

    private static async Task JoinAsync(NamedPipeServerStream pipe, int port)
    {
        using var server = new TcpClient { NoDelay = true };
        await server.ConnectAsync(IPAddress.Loopback, port).ConfigureAwait(false);
        NetworkStream stream = server.GetStream();
        await Task.WhenAny(pipe.CopyToAsync(stream), stream.CopyToAsync(pipe)).ConfigureAwait(false);
    }

    private static async Task LeadOutAsync(TcpListener listener, string name)
    {
        while (true)
        {
            TcpClient client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
            _ = Task.Run(async () =>
            {
                try
                {
                    using (client)
                    {
                        client.NoDelay = true;
                        await using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
                        await pipe.ConnectAsync(PipeTimeout).ConfigureAwait(false);
                        NetworkStream stream = client.GetStream();
                        Task answer = pipe.CopyToAsync(stream);
                        if (await Task.WhenAny(stream.CopyToAsync(pipe), answer).ConfigureAwait(false) == answer)
                        {
                            client.Client.Shutdown(SocketShutdown.Send); // the whole answer arrives before the end
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or TimeoutException or UnauthorizedAccessException)
                {
                    // One of the two went away, or the way out was closed.
                }
            });
        }
    }

    private static async Task AnswerAsync(NamedPipeServerStream pipe)
    {
        byte[] port = new byte[4];
        await pipe.ReadExactlyAsync(port).ConfigureAwait(false);
        using var server = new TcpClient();
        bool answers = true;
        try
        {
            await server.ConnectAsync(IPAddress.Loopback, BinaryPrimitives.ReadInt32LittleEndian(port)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or ArgumentOutOfRangeException)
        {
            answers = false;
        }

        await pipe.WriteAsync(new[] { (byte)(answers ? 1 : 0) }).ConfigureAwait(false);
    }
}
