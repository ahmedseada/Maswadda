using System.Net;
using System.Net.Sockets;
using Maswadda.Application.Launcher;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.Launcher;

// A harmless program for the Launcher's and the terminal's tests: it stands for the apps that are started, and for a Maswadda that ends.
switch (args)
{
    case ["start", var data, var run, var app, var command, var folder]:
        var processes = new LauncherHostProcesses(new MaswaddaStorageOptions { DataDirectory = data });
        LauncherStartResult result = await processes.StartAsync(new LauncherStart(Guid.Parse(run), Guid.Parse(app), command, folder, new Dictionary<string, string>(), null, TimeSpan.FromSeconds(20)));
        if (result.Ok)
        {
            // Ends at once, as after a crash: nothing is cleaned up.
            System.Diagnostics.Process.GetCurrentProcess().Kill();
        }

        Console.WriteLine(result.Problem);
        return 1;

    case ["port", var file]:
        // Windows picks the port: a test that asked for a fixed one could meet another program.
        using (var listener = new TcpListener(IPAddress.Loopback, 0))
        {
            listener.Start();
            await File.WriteAllTextAsync(file, ((IPEndPoint)listener.LocalEndpoint).Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
            await Task.Delay(TimeSpan.FromSeconds(60));
        }

        return 0;

    case ["variable", var name]:
        Console.WriteLine($"{name} has {Environment.GetEnvironmentVariable(name)?.Length ?? 0} characters");
        return 0;

    case ["lines", var count]:
        for (int i = 1; i <= int.Parse(count, System.Globalization.CultureInfo.InvariantCulture); i++)
        {
            Console.WriteLine($"line {i} {new string('x', 80)}");
        }

        return 0;

    case ["terminal", var kind, var log, var modes]:
        return TerminalProgram.Run(kind, log, modes);

    case ["box", var own, var outside, var port]:
        return PretendSite.Try(own, outside, int.Parse(port, System.Globalization.CultureInfo.InvariantCulture));

    case ["way-out", var way, var target, var pipe]:
        return PretendSite.TryWayOut(int.Parse(way, System.Globalization.CultureInfo.InvariantCulture), int.Parse(target, System.Globalization.CultureInfo.InvariantCulture), pipe);

    case ["test-server", var data, var nginx, var site] when OperatingSystem.IsWindows():
        return await PretendSite.RunServerAsync(data, nginx, site);

    case [] when Environment.GetEnvironmentVariable("ASPNETCORE_URLS") is { } address:
        return await PretendSite.ServeAsync(new Uri(address));

    case var ssh when ssh.Any(a => a.EndsWith(PretendSsh.Ending, StringComparison.Ordinal)):
        return PretendSsh.Run(ssh);

    default:
        return 2;
}
