using System.Diagnostics;
using System.Reflection;
using System.Text;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.TestDoubles;

/// <summary>
/// Runs a test in a new process, on a desktop that nobody sees. For tests that need the one <see cref="System.Windows.Application"/>
/// of a process: in the process of all tests it would change what the others find.
/// </summary>
internal static class OwnProcess
{
    private const string Word = "own-process";
    private static bool s_isOne;

    /// <summary>Call from the test <paramref name="name"/> of <paramref name="tests"/>, whose only constructor argument is the output.</summary>
    public static void Run(Type tests, string name, ITestOutputHelper output, Func<Task> work)
    {
        if (s_isOne)
        {
            HiddenDesktop.Run(work);
            return;
        }

        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet", ["exec", tests.Assembly.Location, Word, tests.FullName!, name])
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8
        };
        using Process process = Process.Start(start)!;
        Task<string> said = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(TimeSpan.FromMinutes(5)))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail($"{name} did not end in 5 minutes. {said.GetAwaiter().GetResult()}");
        }

        output.WriteLine(said.GetAwaiter().GetResult());
        Assert.True(process.ExitCode == 0, said.GetAwaiter().GetResult());
    }

    [STAThread]
    private static int Main(string[] arguments)
    {
        if (arguments is not [Word, string type, string name])
        {
            return 0; // the test runner loads this assembly and does not come here
        }

        s_isOne = true;
        Console.OutputEncoding = Encoding.UTF8;
        try
        {
            Type tests = typeof(OwnProcess).Assembly.GetType(type, throwOnError: true)!;
            tests.GetMethod(name)!.Invoke(Activator.CreateInstance(tests, new ToConsole()), null);
            return 0;
        }
        catch (TargetInvocationException ex)
        {
            Console.WriteLine(ex.InnerException);
            return 1;
        }
    }

    private sealed class ToConsole : ITestOutputHelper
    {
        public void WriteLine(string message) => Console.WriteLine(message);

        public void WriteLine(string format, params object[] args) => Console.WriteLine(format, args);
    }
}
