using Maswadda.LauncherHost;

return args switch
{
    // In the closed box of a Test Server card: the way from the PC to the server in there.
    [BoxForwarder.Word, .. var ways] => new BoxForwarder(ways).Run(),

    // The only argument is the folder of the run. What to start comes over a pipe, because other programs can read a command line.
    [var folder] when Directory.Exists(folder) => new AppHost(folder).Run(),
    _ => 2
};
