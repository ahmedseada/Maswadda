using System.Security;
using System.Text.RegularExpressions;
using Maswadda.Application.Deploy;
using Maswadda.Application.Launcher;

namespace Maswadda.Infrastructure.Deploy;

/// <summary>
/// The restore and the shared libraries of .NET projects that are published together, in one run of MSBuild. The projects themselves
/// are not built here: each has a whole <c>dotnet publish</c> of its own after it, so its own settings and targets work as always.
/// </summary>
public sealed partial class DeployPublisher
{
    private const string SharedProject = "Shared.proj";

    private async Task BuildSharedAsync(PublishGroup group, int cores, CancellationToken ct)
    {
        List<PublishPlace> left = [.. group.All];
        string folder = Path.Combine(Path.GetTempPath(), "Maswadda.Publish." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            while (left.Count > 1)
            {
                string project = Path.Combine(folder, SharedProject);
                await File.WriteAllTextAsync(project, TextOfShared(left.Select(m => m.Touch.Project)), ct).ConfigureAwait(false);
                string libraries = string.Join(", ", left.SelectMany(m => m.Touch.Libraries).Where(l => left.Count(m => m.Touch.Uses(l.File)) > 1).Select(l => l.Name).Distinct().Order());
                left.ForEach(m => m.Output.Report($"> Building once for {left.Count} projects: {libraries}"));

                List<string> errors = [];
                List<PublishPlace> now = left;
                int code = await RunAsync(new LauncherCommand(
                    $"\"{DotNet()}\" msbuild \"{project}\" -restore -t:Build -m:{cores} -nologo -v:m \"-p:Configuration={left[0].Touch.Configuration};_IsPublishing=true;NuGetInteractive=false;DOTNET_CLI_DISABLE_PUBLISH_AND_PACK_RELEASE=true\"",
                    Path.GetDirectoryName(left[0].Touch.Project)!), [], line =>
                    {
                        line = OurProject().Replace(line, string.Empty);
                        if (ReasonIn(line, string.Empty) is not null)
                        {
                            lock (errors)
                            {
                                errors.Add(line);
                            }
                        }

                        foreach (PublishPlace member in now.Where(m => !m.IsGone && Concerns(line, m.Touch)))
                        {
                            member.Output.Report(line);
                        }
                    }, ct).ConfigureAwait(false);
                if (code == 0)
                {
                    left.ForEach(m => m.IsPrepared = true);
                    return;
                }

                // Only those that need the broken project fail. When nobody can be blamed, each builds everything itself.
                string[] named;
                lock (errors)
                {
                    named = [.. errors];
                }

                foreach (PublishPlace member in left)
                {
                    if (named.FirstOrDefault(e => ProjectIn(e) is { } broken && member.Touch.Uses(broken)) is { } error)
                    {
                        member.Failure = new DeployException($"The build failed: {ReasonIn(error, Path.GetDirectoryName(member.Touch.Project)!)}");
                    }
                }

                if (left.RemoveAll(m => m.Failure is not null || m.IsGone) == 0)
                {
                    return;
                }
            }
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // One small file stays in the temporary folder.
            }
        }
    }

    private static string TextOfShared(IEnumerable<string> projects) =>
        $"""
        <Project>
          <ItemGroup>
            <App Include="{string.Join(';', projects.Select(Escape))}" />
            <RestoreGraphProjectInputItems Include="@(App)" />
          </ItemGroup>
          <Target Name="Build">
            <MSBuild Projects="@(App)" Targets="ResolveProjectReferences" BuildInParallel="true" />
          </Target>
          <Import Project="$(MSBuildToolsPath)\NuGet.targets" />
        </Project>
        """;

    /// <summary>A path as MSBuild and XML take it literally.</summary>
    private static string Escape(string path) => SecurityElement.Escape(string.Concat(path.Select(c => c is '%' or ';' or '$' or '@' or '(' or ')' or '\'' ? $"%{(int)c:X2}" : c.ToString())));

    /// <summary>The project of an error: MSBuild has it at the end, a restore at the start.</summary>
    private static string? ProjectIn(string line) => AnyProject().Matches(line).Select(m => m.Value).LastOrDefault();

    /// <summary>The output of a project that this one does not use is not shown for it.</summary>
    private static bool Concerns(string line, PublishTouch touch) =>
        ProjectIn(line) is { } project ? touch.Uses(project)
        : !Built().Match(line).Groups["name"].Success || touch.Libraries.Any(l => PublishTouch.IsSame(l.Name, Built().Match(line).Groups["name"].Value));

    [GeneratedRegex(@"[A-Z]:\\[^\[\]""*?<>|:]+?\.(?:cs|fs|vb)proj\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AnyProject();

    [GeneratedRegex(@"^\s*(?<name>\S.*?) -> ")]
    private static partial Regex Built();

    [GeneratedRegex(@"\s*\[[^\[\]]+\\Shared\.proj\]\s*$")]
    private static partial Regex OurProject();
}
