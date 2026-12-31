using System.ComponentModel;
using System.Text.Json;
using System.Text.RegularExpressions;
using Maswadda.Application.Deploy;
using Maswadda.Application.Launcher;
using Maswadda.Application.TestServers;
using Maswadda.Infrastructure.Launcher;
using Maswadda.LauncherHost;

namespace Maswadda.Infrastructure.Deploy;

/// <summary>
/// Runs the project's own build and takes only its result. It installs nothing. Projects publish at the same time, as many
/// as this PC has room for, unless they work in the same folders; <see cref="PublishLine"/> has the order.
/// </summary>
public sealed partial class DeployPublisher : IDeployPublisher, IDisposable
{
    private const int MaxReason = 300;
    private const long Megabyte = 1L << 20;

    /// <summary>Build servers would go on after the build. The questions of Angular would wait for an answer for ever.</summary>
    private static readonly Dictionary<string, string> Settings = new(StringComparer.OrdinalIgnoreCase)
    {
        ["MSBUILDDISABLENODEREUSE"] = "1", ["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0", ["UseSharedCompilation"] = "false", ["NG_CLI_ANALYTICS"] = "false"
    };

    private static readonly (string Lock, string Manager)[] Locks =
        [("pnpm-lock.yaml", "pnpm"), ("yarn.lock", "yarn"), ("bun.lock", "bun"), ("bun.lockb", "bun"), ("package-lock.json", "npm"), ("npm-shrinkwrap.json", "npm")];

    private readonly string? _searchPath;
    private readonly PublishLine _line;

    /// <param name="searchPath">Where dotnet, node and the package managers are; null for PATH.</param>
    public DeployPublisher(string? searchPath = null) : this(searchPath, PublishRoom.OfThisComputer())
    {
    }

    internal DeployPublisher(string? searchPath, PublishRoom room) => (_searchPath, _line) = (searchPath, new PublishLine(room, BuildSharedAsync));

    public Task<PublishChoices> LookAsync(string source, CancellationToken ct = default) => Task.Run(() =>
    {
        PublishPlan plan = PublishPlan.For(source, ct);
        if (plan.Tool == PublishTool.None)
        {
            PublishedSite site = Read(plan.Folder, ct);
            return new PublishChoices(PublishedSite.NameOf(plan.Folder) ?? plan.Name, site.App is null ? DeployKind.Static : DeployKind.AspNetCore, []);
        }

        return new PublishChoices(plan.Name, plan.Kind, [.. plan.Ways.Select(w => w.Environment).Where(e => e.Length > 0)]);
    }, ct);

    public Task PublishAsync(PublishRequest request, IProgress<string> output, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(output);
        _line.Come();
        return Task.Run(() => PublishInTurnAsync(request, output, ct), CancellationToken.None);
    }

    public void Dispose() => _line.Dispose();

    private async Task PublishInTurnAsync(PublishRequest request, IProgress<string> output, CancellationToken ct)
    {
        PublishPlan plan;
        PublishWay way;
        PublishTouch touch;
        try
        {
            plan = PublishPlan.For(request.Source, ct);
            way = request.Environment.Length == 0 ? plan.Ways[0]
                : plan.Ways.FirstOrDefault(w => w.Environment.Equals(request.Environment, StringComparison.OrdinalIgnoreCase))
                    ?? throw new DeployException($"{plan.Name} has no environment “{request.Environment}” any more. Choose another one.");
            touch = PublishTouch.Of(plan, way, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DeployException($"The project could not be read: {ex.Message}", ex);
        }
        finally
        {
            _line.Came();
        }

        using PublishPlace place = await _line.EnterAsync(touch, NeedOf(plan.Tool), output, why =>
        {
            request.Waits?.Report(why);
            if (why is not null)
            {
                output.Report(why + "…");
            }
        }, ct).ConfigureAwait(false);
        try
        {
            await PublishAsync(plan, way, Path.TrimEndingDirectorySeparator(Path.GetFullPath(request.Destination)), request.Variables ?? [], place, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DeployException($"The published files could not be copied: {ex.Message}", ex);
        }
    }

    private static PublishNeed NeedOf(PublishTool tool) => tool switch
    {
        PublishTool.DotNet => new PublishNeed(2, 600 * Megabyte),
        PublishTool.Angular => new PublishNeed(2, 1500 * Megabyte),
        PublishTool.Script => new PublishNeed(2, 800 * Megabyte),
        _ => new PublishNeed(1, 50 * Megabyte)
    };

    private async Task PublishAsync(PublishPlan plan, PublishWay way, string destination, IReadOnlyList<VariableChange> variables, PublishPlace place, CancellationToken ct)
    {
        Directory.CreateDirectory(destination);
        if (Directory.EnumerateFileSystemEntries(destination).Any())
        {
            throw new DeployException("The folder for the published files is not empty.");
        }

        switch (plan.Tool)
        {
            case PublishTool.DotNet:
                await PublishDotNetAsync(plan, way, destination, place, ct).ConfigureAwait(false);
                break;
            case PublishTool.None:
                Copy(Read(plan.Folder, ct), destination, ct);
                break;
            default:
                await PublishNodeAsync(plan, way, destination, variables, place.Output, ct).ConfigureAwait(false);
                break;
        }
    }

    private async Task PublishDotNetAsync(PublishPlan plan, PublishWay way, string destination, PublishPlace place, CancellationToken ct)
    {
        // It is the whole publish of the app in both ways. After a shared build it only takes the libraries as they are.
        string how = place.IsPrepared ? "--no-restore -p:BuildProjectReferences=false -m:1" : $"-m:{place.Cores}";
        await RunAsync(plan.Folder, new LauncherCommand($"\"{DotNet()}\" publish \"{plan.Project}\" -c {way.Environment} -o \"{destination}\" --nologo {how}", plan.Folder),
            $"dotnet publish {Path.GetFileName(plan.Project)} -c {way.Environment}", place.Output, ct).ConfigureAwait(false);
        if (plan.Kind == DeployKind.AspNetCore)
        {
            // Not PublishedSite: an app in one file, or one with a second program, is fine here.
            if (!File.Exists(Path.Combine(destination, "web.config")) && !Directory.EnumerateFiles(destination, "*.runtimeconfig.json").Any())
            {
                throw new DeployException("dotnet publish ended without an error, but no app is in the published folder.");
            }

            return;
        }

        // Blazor WebAssembly puts the website into wwwroot. Only that is given out.
        PublishedSite site = Read(destination, ct);
        if (site.Root.Length > 0)
        {
            string whole = destination + "-whole";
            Directory.Move(destination, whole);
            Directory.Move(Path.Combine(whole, site.Root), destination);
            Directory.Delete(whole, recursive: true);
        }
    }

    private async Task PublishNodeAsync(PublishPlan plan, PublishWay way, string destination, IReadOnlyList<VariableChange> variables, IProgress<string> output, CancellationToken ct)
    {
        string manager = ManagerOf(plan.Folder);
        string? modules = Up(plan.Folder).Select(f => Path.Combine(f, "node_modules")).FirstOrDefault(Directory.Exists);
        if (modules is null && (plan.Tool == PublishTool.Angular || NeedsPackages(plan.Folder)) && !Up(plan.Folder).Any(f => File.Exists(Path.Combine(f, ".pnp.cjs"))))
        {
            throw new DeployException($"Its packages are not installed: there is no node_modules folder. Run “{manager} install” in {plan.Folder}, then publish again.");
        }

        string command;
        string shown;
        if (plan.Tool == PublishTool.Angular)
        {
            string ng = Up(plan.Folder).Select(f => Path.Combine(f, "node_modules", ".bin", "ng.cmd")).FirstOrDefault(File.Exists)
                ?? throw new DeployException($"Angular's ng is not in node_modules. Run “{manager} install” in {plan.Folder}, then publish again.");
            _ = Tool("node", "Install Node.js, then publish again.");
            string arguments = $"build {plan.Project}{(way.Environment.Length > 0 ? $" --configuration {way.Environment}" : string.Empty)}";

            // Relative, so that nothing of the folder's name reaches the shell.
            command = $"\"{Path.GetRelativePath(plan.Folder, ng)}\" {arguments}";
            shown = $"ng {arguments}";
        }
        else
        {
            // Only npm keeps what comes after the script's name for itself without "--"; pnpm would hand the "--" on.
            string arguments = $"run {way.Script}{(way.Mode.Length == 0 ? string.Empty : $"{(manager == "npm" ? " --" : string.Empty)} --mode {way.Mode}")}";
            command = $"\"{Tool(manager, manager == "npm" ? "Install Node.js, then publish again." : $"The project uses {manager}: install it, then publish again.")}\" {arguments}";
            shown = $"{manager} {arguments}";
        }

        DateTime started = DateTime.UtcNow.AddSeconds(-2); // some disks keep times only so exactly
        await RunAsync(plan.Folder, LauncherCommand.Create(new LauncherApp { Path = plan.Folder, StartCommand = command }, type: null), shown, output, ct, variables).ConfigureAwait(false);
        string result = FindResult(plan.Folder, way.Outputs ?? [], started);
        output.Report($"Copying {Path.GetRelativePath(plan.Folder, result)}");
        Copy(Read(result, ct), destination, ct);
    }

    /// <summary>The folder with an index.html that this build wrote. An older one is another build, perhaps for another environment.</summary>
    private static string FindResult(string folder, IReadOnlyList<string> likely, DateTime started)
    {
        if (likely.FirstOrDefault(IsNew) is { } found)
        {
            return found;
        }

        // As deep as dist/staging/browser. A page inside a website that was found is a part of it.
        List<string> others = [];
        Look(folder, 3);
        return others.Count == 1 ? others[0]
            : others.Count > 1 ? throw new DeployException($"The build made several websites: {string.Join(", ", others.Take(5).Select(o => Path.GetRelativePath(folder, o)))}. Set the output folder of the build, then publish again.")
            : likely.Any(l => File.Exists(Path.Combine(l, "index.csr.html")) || Directory.Exists(Path.Combine(Path.GetDirectoryName(l)!, "server")))
                ? throw new DeployException("This build needs a Node.js server for its pages. Only a website of plain files can be published: turn off server rendering, or prerender the pages.")
            : throw new DeployException("The build ended without an error, but it wrote no website: no new index.html was found, for example in dist, build or out.");

        void Look(string at, int levels)
        {
            foreach (string below in Directory.EnumerateDirectories(at).Where(d => Path.GetFileName(d) != "node_modules" && !Path.GetFileName(d).StartsWith('.') && (at != folder || Path.GetFileName(d) is not ("src" or "public"))))
            {
                if (IsNew(below))
                {
                    others.Add(below);
                }
                else if (levels > 1)
                {
                    Look(below, levels - 1);
                }
            }
        }

        // A folder with a package.json is a source, not a result.
        bool IsNew(string at) => File.Exists(Path.Combine(at, "index.html")) && File.GetLastWriteTimeUtc(Path.Combine(at, "index.html")) >= started && !File.Exists(Path.Combine(at, "package.json"));
    }

    private static PublishedSite Read(string folder, CancellationToken ct)
    {
        try
        {
            return PublishedSite.Read(folder, ct);
        }
        catch (TestServerException ex)
        {
            throw new DeployException(ex.Message, ex);
        }
    }

    private static void Copy(PublishedSite site, string destination, CancellationToken ct)
    {
        string from = Path.Combine(site.Folder, site.Root);
        string below = site.Root.Length == 0 ? string.Empty : site.Root + Path.DirectorySeparatorChar;
        foreach (string file in site.Files.Select(f => f.Path).Where(p => p.StartsWith(below, StringComparison.OrdinalIgnoreCase)))
        {
            ct.ThrowIfCancellationRequested();
            string to = Path.Combine(destination, file[below.Length..]);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(Path.Combine(from, file[below.Length..]), to);
        }
    }

    /// <summary>Runs a build of this folder. When it fails, the first error that it named is the reason.</summary>
    private async Task RunAsync(string folder, LauncherCommand command, string shown, IProgress<string> output, CancellationToken ct, IReadOnlyList<VariableChange>? variables = null)
    {
        ct.ThrowIfCancellationRequested();
        output.Report($"> {shown}");
        string? reason = null;
        int code = await RunAsync(command, variables ?? [], line =>
        {
            reason ??= ReasonIn(line, folder);
            output.Report(line);
        }, ct).ConfigureAwait(false);
        if (code != 0)
        {
            throw new DeployException(reason is null ? $"{shown} failed with exit code {code}. Its output says more." : $"The build failed: {reason}");
        }
    }

    /// <summary>
    /// Runs the command with everything it starts in one job, which ends with it or with a cancel. The job is below the usual
    /// priority: however many build, the PC stays usable.
    /// </summary>
    private async Task<int> RunAsync(LauncherCommand command, IReadOnlyList<VariableChange> variables, Action<string> onLine, CancellationToken ct)
    {
        var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (VariableChange variable in variables.Where(v => v.Value is not null && VariableRules.ProblemOfNameInWindows(v.Name) is null))
        {
            environment[variable.Name] = variable.Value!;
        }

        foreach ((string name, string value) in Settings)
        {
            environment[name] = value;
        }

        if (_searchPath is not null)
        {
            environment["PATH"] = _searchPath;
        }

        CommandRun run;
        try
        {
            run = new CommandRun(command, ProcessJob.TryCreate(new ProcessJobOptions { AllowBreakaway = false, BelowNormalPriority = true }), [.. variables.Where(v => v.IsSecret).Select(v => v.Value).OfType<string>()], environment, onLine);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException)
        {
            throw new DeployException($"Windows could not start the build: {ex.Message}", ex);
        }

        using (run)
        {
            using (ct.UnsafeRegister(_ => run.Stop(), null))
            {
                await run.Ended.ConfigureAwait(false);
            }

            ct.ThrowIfCancellationRequested();
            return run.Look().ExitCode ?? -1;
        }
    }

    /// <summary>The first line that names an error, without the folder and without the project that MSBuild adds.</summary>
    internal static string? ReasonIn(string line, string folder)
    {
        if (!ErrorLine().IsMatch(line) || ManagerNoise().IsMatch(line))
        {
            return null;
        }

        string text = ProjectAtEnd().Replace(line, string.Empty).Replace(folder + Path.DirectorySeparatorChar, string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
        return text.Length > MaxReason ? text[..MaxReason] + "…" : text;
    }

    private static string ManagerOf(string folder)
    {
        foreach (string at in Up(folder))
        {
            string[] managers = [.. Locks.Where(l => File.Exists(Path.Combine(at, l.Lock))).Select(l => l.Manager).Distinct()];
            if (managers.Length > 0)
            {
                string named = InPackage(at, root => root.TryGetProperty("packageManager", out JsonElement value) ? value.GetString() : null)?.Split('@')[0] ?? string.Empty;
                return managers.Contains(named) ? named : managers[0];
            }
        }

        return "npm";
    }

    private static bool NeedsPackages(string folder) => InPackage(folder, root =>
        new[] { "dependencies", "devDependencies" }.Any(n => root.TryGetProperty(n, out JsonElement all) && all.ValueKind == JsonValueKind.Object && all.EnumerateObject().Any()) ? "yes" : null) is not null;

    private static string? InPackage(string folder, Func<JsonElement, string?> read)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "package.json")));
            return read(document.RootElement);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static IEnumerable<string> Up(string folder) => PublishTouch.Up(folder);

    private string DotNet() => Tool("dotnet", "Install the .NET SDK, then publish again.");

    /// <summary>The full path: a file with that name in the project folder must never run instead.</summary>
    private string Tool(string name, string advice)
    {
        string[] endings = [".exe", ".cmd", ".bat"];
        return (_searchPath ?? Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(f => f.Trim('"')).Where(Path.IsPathFullyQualified).SelectMany(f => endings.Select(e => Path.Combine(f, name + e))).FirstOrDefault(File.Exists)
            ?? throw new DeployException($"{name} was not found on this PC. {advice}");
    }

    [GeneratedRegex(@"(?:^|[\s:\]\[])(?:fatal )?error\b(?:\s+[A-Z]{1,8}\d+)?\s*[:\]]|^\s*(?:✘|×|error\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ErrorLine();

    [GeneratedRegex(@"^\s*npm (?:ERR!|error)|ELIFECYCLE", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ManagerNoise();

    [GeneratedRegex(@"\s*\[[^\[\]]+proj(?:::[^\]]*)?\]\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProjectAtEnd();
}
