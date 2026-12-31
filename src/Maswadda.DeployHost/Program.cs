using System.Globalization;
using System.IO.Pipes;
using Maswadda.Application.Deploy;
using Maswadda.DeployHost;

// Started only by Maswadda: the name of the pipe to make, and the process that may use it.
if (args is not [var name, var idText, var startedText] || name.Length is < 20 or > 100 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c == '.')
    || !int.TryParse(idText, NumberStyles.None, CultureInfo.InvariantCulture, out int id) || !long.TryParse(startedText, NumberStyles.None, CultureInfo.InvariantCulture, out long started))
{
    return 2;
}

using Caller? caller = Caller.Find(id, started);
if (caller is null)
{
    return 3;
}

using var ended = new CancellationTokenSource();
Task watching = caller.EndedAsync(ended.Token).ContinueWith(_ => ended.Cancel(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
try
{
    await using NamedPipeServerStream pipe = caller.Listen(name);
    using (var patience = CancellationTokenSource.CreateLinkedTokenSource(ended.Token))
    {
        patience.CancelAfter(TimeSpan.FromSeconds(60));
        await pipe.WaitForConnectionAsync(patience.Token);
        while (!caller.IsOn(pipe))
        {
            // Another program found the pipe first. It gets nothing, and the right one can still come.
            pipe.Disconnect();
            await pipe.WaitForConnectionAsync(patience.Token);
        }
    }

    var work = new IisWork(new IisStore(), DeployPlaces.OfThisComputer(), new WindowsRights(), new WindowsAccounts(), caller, new LoopbackProbe(), new WindowsEvents(), TimeProvider.System, computer: new ThisComputer());
    string? problem = null;
    try
    {
        if (Environment.IsPrivilegedProcess)
        {
            WorkerProcesses.Prepare();
            work.Open();
            await work.ResumeAsync(ended.Token);
        }
        else
        {
            problem = "The helper program did not get administrator rights.";
        }
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DeployException)
    {
        problem = $"The list of what is installed cannot be opened: {ex.Message}";
    }

    await new Session(pipe, work, problem).RunAsync(ended.Token);
    return 0;
}
catch (Exception ex) when (ex is OperationCanceledException or IOException or UnauthorizedAccessException)
{
    return 4;
}
finally
{
    await ended.CancelAsync();
    await watching;
}
