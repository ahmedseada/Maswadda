using System.Diagnostics;
using System.Text;
using Maswadda.App.Validation;
using Maswadda.Application.CodeCheck;
using Maswadda.Application.Ports;
using Maswadda.Application.StagedWriting;
using Maswadda.Application.Validation;
using Maswadda.Infrastructure.Workspaces;
using Maswadda.Application.Models;

namespace Maswadda.Tests.StagedWriting;

/// <summary>A throwaway git repository plus a staging root, both deleted on dispose.</summary>
internal sealed class TempRepo : IDisposable
{
    public TempRepo(bool initGit = true)
    {
        Root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "MaswaddaStaged_" + Guid.NewGuid().ToString("N")[..8])).FullName;
        RepoFolder = Directory.CreateDirectory(Path.Combine(Root, "repo")).FullName;
        StagingRoot = Path.Combine(Root, "staging");
        if (initGit)
        {
            Git("init", "-q", "-b", "main");
            Git("config", "user.email", "test@example.invalid");
            Git("config", "user.name", "Maswadda Test");
            Git("config", "core.autocrlf", "false");
        }
    }

    public string Root { get; }

    public string RepoFolder { get; }

    public string StagingRoot { get; }

    /// <summary>The shared isolated-workspace factory (agent L) rooted in this temp folder.</summary>
    public IsolatedWorkspaceFactory CreateWorkspaces() => new(new ProcessSandboxedCommandRunner(CommandAllowlist.Default) { RunsAtLowPriority = false }, StagingRoot);

    public string PathOf(string relative) => Path.Combine(RepoFolder, relative.Replace('/', Path.DirectorySeparatorChar));

    public void Write(string relative, string content)
    {
        string path = PathOf(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, new UTF8Encoding(false));
    }

    public string Read(string relative) => File.ReadAllText(PathOf(relative));

    public void Commit(string message = "commit")
    {
        Git("add", "-A");
        Git("commit", "-q", "-m", message);
    }

    public string Git(params string[] args) => RunGit(RepoFolder, args);

    public static string RunGit(string folder, params string[] args)
    {
        var info = new ProcessStartInfo("git")
        {
            WorkingDirectory = folder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (string arg in args)
        {
            info.ArgumentList.Add(arg);
        }

        using Process process = Process.Start(info)!;
        string output = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"git {string.Join(' ', args)} failed: {error}");
        }

        return output;
    }

    public void Dispose()
    {
        try
        {
            // Remove any worktrees the test left so git does not keep stale records, then the files.
            if (Directory.Exists(Path.Combine(RepoFolder, ".git")))
            {
                try
                {
                    RunGit(RepoFolder, "worktree", "prune");
                }
                catch (InvalidOperationException)
                {
                }
            }

            foreach (string file in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>Agent J's model port with queued replies (records the requests it was given).</summary>
internal sealed class QueuedCodeModel : ICodeCheckModelPort
{
    public const string ModelName = "Fake-Coder-0.5B-Instruct";

    public Queue<string> Replies { get; } = new();

    public List<CodeModelRequest> Requests { get; } = [];

    public bool CanRun { get; set; } = true;

    public AiModelReadiness CheckReadiness(AiModelTier tier, CodeModelPurpose purpose = CodeModelPurpose.Analyze) =>
        CanRun
            ? new AiModelReadiness(tier, true, ModelName, 1_000_000, 2_000_000, 8_000_000_000, 4096, "CPU", "ready", null)
            : AiModelReadiness.Unavailable(tier, "no model", "install one");

    public Task<AiResult<CodeModelReply>> GenerateAsync(CodeModelRequest request, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Requests.Add(request);
        string reply = Replies.Count > 0 ? Replies.Dequeue() : string.Empty;
        (request.Preview as IAnswerPreview)?.ReportReasoning("Let me see.");
        request.Preview?.Report(reply);
        return Task.FromResult(reply.Length == 0
            ? AiResult<CodeModelReply>.Fail("empty")
            : AiResult<CodeModelReply>.Ok(new CodeModelReply(reply, ModelName, request.Tier, 10)));
    }
}
