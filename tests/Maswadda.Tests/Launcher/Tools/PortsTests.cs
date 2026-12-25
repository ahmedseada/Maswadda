using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Maswadda.App.Launcher.Tools;
using Maswadda.Application.Launcher.Tools;
using Maswadda.Infrastructure.Launcher.Tools;
using Maswadda.Tests.TestDoubles;
using Maswadda.Tests.Validation;
using Xunit;

namespace Maswadda.Tests.Launcher.Tools;

public sealed class PortsTests
{
    [Fact]
    public void ATableOfWindows_IsReadRowByRow_AndACutOneDoesNotReadPastItsEnd()
    {
        byte[] tcp4 = [1, 0, 0, 0, .. new byte[4], 127, 0, 0, 1, 0x13, 0x88, 0xAB, 0xCD, .. new byte[8], 0x39, 0x30, 0, 0];
        Assert.Equal(new ListeningPort(PortProtocol.Tcp, 5000, "127.0.0.1", 12345), Assert.Single(WindowsListeningPorts.Parse(tcp4, PortProtocol.Tcp, isV6: false)));

        byte[] udp6 = [1, 0, 0, 0, .. new byte[15], 1, .. new byte[4], 0xFF, 0xFF, 0, 0, 7, 0, 0, 0];
        Assert.Equal(new ListeningPort(PortProtocol.Udp, 65535, "::1", 7), Assert.Single(WindowsListeningPorts.Parse(udp6, PortProtocol.Udp, isV6: true)));

        tcp4[0] = 200;
        Assert.Single(WindowsListeningPorts.Parse(tcp4, PortProtocol.Tcp, isV6: false));
        Assert.Empty(WindowsListeningPorts.Parse([], PortProtocol.Tcp, isV6: true));
    }

    [Theory]
    [InlineData(4, "System", true)]
    [InlineData(900, "svchost", true)]
    [InlineData(901, "LSASS", true)]
    [InlineData(902, "csrss", true)]
    [InlineData(903, "explorer", true)]
    [InlineData(904, "Maswadda.App", true)]
    [InlineData(77, "anything", true)] // the own process id
    [InlineData(905, "node", false)]
    [InlineData(906, "dotnet", false)]
    public void WindowsAndMaswadda_AreKept(int id, string name, bool isKept) =>
        Assert.Equal(isKept, PortRules.WhyKept(new PortProgram(id, name, DateTime.UtcNow), ownProcessId: 77) is not null);

    [Fact]
    public void TheFilter_TakesWholePorts_AndPartsOfWords()
    {
        Assert.True(PortRules.Matches("80, 5000", 5000, "TCP node"));
        Assert.False(PortRules.Matches("80", 8080, "TCP node"));
        Assert.True(PortRules.Matches("nod tcp", 8080, "TCP node"));
        Assert.False(PortRules.Matches("8080 dotnet", 8080, "TCP node"));
        Assert.Equal([5000, 5173], PortRules.PortsIn("5000;5173 node 70000 5000"));
    }

    [Fact]
    public async Task AnOwnListener_IsFoundWithItsApp_ButNotOffered()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var window = new PortsViewModel(new WindowsListeningPorts(), id => id == Environment.ProcessId ? "Tests" : null);
        await window.OpenAsync([port]);

        PortRow row = Assert.Single(window.Rows, r => r.Use.Protocol == PortProtocol.Tcp);
        Assert.Equal((port, "Tests", Environment.ProcessId), (row.Use.Port, row.App, row.Use.Program.Id));
        Assert.Contains("127.0.0.1", row.Use.Addresses);
        window.Selected = row;
        Assert.False(window.FreeCommand.CanExecute(null));
        Assert.NotNull(new WindowsListeningPorts().End(row.Use.Program));
    }

    [Fact]
    public async Task AProgram_IsEndedWithItsChildren_OnlyAfterYes()
    {
        using var folder = new TempFolder("MswPorts");
        using Process server = StartServer(folder.Path);
        int childId = 0;
        try
        {
            int port = await NumberIn(folder.Path, "port.txt");
            childId = await NumberIn(folder.Path, "child.txt");
            var window = new PortsViewModel(new WindowsListeningPorts(), _ => null);
            await window.OpenAsync([port]);
            PortRow row = Assert.Single(window.Rows, r => r.Use.Program.Id == server.Id);
            window.Selected = row;

            Task free = Start(window);
            await Until(() => window.Question is not null);
            Assert.Contains($"process {server.Id}", window.Question!.Text, StringComparison.Ordinal);
            Assert.Contains($"port {port}", window.Question.Text, StringComparison.Ordinal);
            Assert.Contains($"({childId})", window.Question.Text, StringComparison.Ordinal);
            window.Question.Cancel.Execute(null);
            await free;
            Assert.False(server.HasExited);

            // The same number at another start time is another program.
            PortProgram other = row.Use.Program with { Started = row.Use.Program.Started!.Value.AddSeconds(-1) };
            Assert.Contains("Nothing was ended", new WindowsListeningPorts().End(other), StringComparison.Ordinal);
            Assert.False(server.HasExited);

            free = Start(window);
            await Until(() => window.Question is not null);
            window.Question!.Yes.Execute(null);
            await free;
            Assert.True(server.WaitForExit(5000));
            Assert.Equal((false, $"Port {port} is free."), (window.StatusIsBad, window.StatusText));
            await Until(() => !IsRunning(childId));
        }
        finally
        {
            if (!server.HasExited)
            {
                server.Kill(entireProcessTree: true);
            }

            server.WaitForExit(5000);
        }
    }

    [Fact]
    public async Task ThePalette_OffersTheWindow()
    {
        await using PadWorkspaceHarness harness = await PadWorkspaceHarness.CreateAsync();
        Assert.Equal("Ports", Assert.Single(new LauncherToolsHost(harness.Main, new WindowsListeningPorts()).CommandEntries()).Title);
    }

    private static Task Start(PortsViewModel window)
    {
        window.FreeCommand.Execute(null);
        return Until(() => !window.IsBusy);
    }

    /// <summary>Listens on a loopback port that Windows picks, and has a child that only waits.</summary>
    private static Process StartServer(string folder)
    {
        const string script = "$l=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0); $l.Start(); "
            + "$c=Start-Process powershell -ArgumentList '-NoProfile','-Command','Start-Sleep 60' -WindowStyle Hidden -PassThru; "
            + "Set-Content child.txt $c.Id; Set-Content port.txt $l.LocalEndpoint.Port; Start-Sleep 60";
        var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = folder };
        foreach (string argument in (string[])["-NoProfile", "-Command", script])
        {
            start.ArgumentList.Add(argument);
        }

        return Process.Start(start)!;
    }

    private static async Task<int> NumberIn(string folder, string file)
    {
        int number = 0;
        await Until(() =>
        {
            try
            {
                return int.TryParse(File.ReadAllText(Path.Combine(folder, file)).Trim(), out number);
            }
            catch (IOException)
            {
                return false;
            }
        });
        return number;
    }

    private static bool IsRunning(int id)
    {
        try
        {
            using Process process = Process.GetProcessById(id);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static async Task Until(Func<bool> condition)
    {
        for (int i = 0; i < 1200 && !condition(); i++)
        {
            await Task.Delay(25);
        }

        Assert.True(condition());
    }
}
