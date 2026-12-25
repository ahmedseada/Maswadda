using Maswadda.LauncherHost;

// The only argument is the folder of the run. What to start comes over a pipe, because other programs can read a command line.
return args is [var folder] && Directory.Exists(folder) ? new AppHost(folder).Run() : 2;
