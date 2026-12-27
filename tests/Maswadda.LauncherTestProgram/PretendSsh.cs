using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

/// <summary>
/// Stands for ssh.exe in the tests of the SSH card. It takes ssh's arguments and plays what the server's name says, in the words
/// of OpenSSH. It connects to nothing; a port forward is a listener on loopback that answers by itself.
/// </summary>
internal static class PretendSsh
{
    public const string Ending = ".pretend";

    public static int Run(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        int at = Array.FindIndex(args, a => a.EndsWith(Ending, StringComparison.Ordinal));
        string host = args[at];
        string user = After(args, "-l") ?? "me";
        string port = After(args, "-p") ?? "22";
        if (After(args, "-i") is { } key)
        {
            File.WriteAllText(key + ".args", JsonSerializer.Serialize(args)); // for the test that compares them
        }

        switch (host[..^Ending.Length])
        {
            case "refused":
                return Fail($"ssh: connect to host {host} port {port}: Connection refused");
            case "unknown":
                return Fail($"ssh: Could not resolve hostname {host}: No such host is known. ");
            case "silent":
                Thread.Sleep(TimeSpan.FromMinutes(5));
                return Fail($"ssh: connect to host {host} port {port}: Connection timed out");
            case "changed":
                Console.WriteLine("@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@");
                Console.WriteLine("@    WARNING: REMOTE HOST IDENTIFICATION HAS CHANGED!     @");
                Console.WriteLine("@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@");
                Console.WriteLine("IT IS POSSIBLE THAT SOMEONE IS DOING SOMETHING NASTY!");
                Console.WriteLine($"Host key for {host} has changed and you have requested strict checking.");
                return Fail("Host key verification failed.");
            case "new":
                Console.WriteLine($"The authenticity of host '{host} (127.0.0.1)' can't be established.");
                Console.WriteLine("ED25519 key fingerprint is SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA.");
                Console.WriteLine("This key is not known by any other names.");
                Console.Write("Are you sure you want to continue connecting (yes/no/[fingerprint])? ");
                if (Console.ReadLine() != "yes")
                {
                    return Fail("Host key verification failed.");
                }

                Console.WriteLine($"Warning: Permanently added '{host}' (ED25519) to the list of known hosts.");
                break;
            case "password":
                Console.WriteLine("Authorized use only."); // a greeting before the sign-in
                for (int i = 0; ; i++)
                {
                    Console.Write($"{user}@{host}'s password: ");
                    if (ReadHidden() == "open sesame")
                    {
                        break;
                    }

                    if (i == 2)
                    {
                        return Fail($"{user}@{host}: Permission denied (publickey,password).");
                    }

                    Console.WriteLine("Permission denied, please try again.");
                }

                break;
            case "helper":
                using (Process helper = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "silent" + Ending) { UseShellExecute = false })!)
                {
                    Console.WriteLine($"helper {helper.Id}");
                }

                break;
        }

        using TcpListener? forward = Listen(After(args, "-L"));
        Console.WriteLine($"Welcome to {host}");
        if (Array.IndexOf(args, "--") is > 0 and var end)
        {
            Console.WriteLine($"ran [{args[end + 1].Split('\n')[0]}]");
        }

        if (host == "drop" + Ending)
        {
            Thread.Sleep(1200);
            return Fail("client_loop: send disconnect: Connection reset");
        }

        while (true)
        {
            Console.Write($"{user}@{host[..^Ending.Length]}:~$ ");
            string? line = Console.ReadLine();
            switch (line?.Split(' '))
            {
                case null or ["exit"]:
                    Console.WriteLine($"Connection to {host} closed.");
                    return 0;
                case ["exit", var code]:
                    Console.WriteLine($"Connection to {host} closed.");
                    return int.Parse(code, CultureInfo.InvariantCulture);
                case ["lines", var count]:
                    int lines = int.Parse(count, CultureInfo.InvariantCulture);
                    using (var fast = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false), 64 * 1024))
                    {
                        for (int i = 1; i <= lines; i++)
                        {
                            fast.WriteLine($"line {i} {new string('x', 60)} سلام");
                        }

                        fast.WriteLine($"end-{lines}");
                    }

                    break;
                case ["folder"]:
                    Console.Write("\x1b]9;9;\"C:\\Windows\"\x1b\\");
                    break;
                case ["say", .. var words]:
                    Console.WriteLine(string.Join(' ', words));
                    break;
            }
        }
    }

    private static int Fail(string words)
    {
        Console.WriteLine(words);
        return 255;
    }

    private static string? After(string[] args, string option) => Array.IndexOf(args, option) is >= 0 and var at ? args[at + 1] : null;

    private static string ReadHidden()
    {
        var typed = new StringBuilder();
        while (Console.ReadKey(intercept: true) is { Key: not ConsoleKey.Enter } key)
        {
            typed.Append(key.KeyChar);
        }

        Console.WriteLine();
        return typed.ToString();
    }

    private static TcpListener? Listen(string? forward)
    {
        if (forward?.Split(':') is not [var address, var port, ..])
        {
            return null;
        }

        var listener = new TcpListener(IPAddress.Parse(address), int.Parse(port, CultureInfo.InvariantCulture));
        listener.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                using TcpClient client = await listener.AcceptTcpClientAsync();
                await client.GetStream().WriteAsync("from the server"u8.ToArray());
            }
        });
        return listener;
    }
}
