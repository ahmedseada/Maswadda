using System.Diagnostics;
using System.Text;
using Maswadda.App.Validation;
using Maswadda.Application.Ports;
using Maswadda.Application.StagedWriting;
using Maswadda.Application.Validation;
using Maswadda.Infrastructure.Workspaces;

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
    public IsolatedWorkspaceFactory CreateWorkspaces() => new(new ProcessSandboxedCommandRunner(CommandAllowlist.Default), StagingRoot);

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

/// <summary>A coder model that returns canned replies and records the prompts it was given.</summary>
internal sealed class FakeStagedCodeModel : IStagedCodeModel
{
    public static readonly CoderModelOption Tiny = new("fake-model", "Fake-Coder-0.5B", CoderModelTier.Tiny, 1_000_000, IsCoder: true, CanRun: true, "Can run here.", "Tiny.", IsDefault: true);

    public Queue<string> Replies { get; } = new();

    public List<(string System, string User)> Prompts { get; } = [];

    public Task<CoderModelCatalog> ListModelsAsync(CancellationToken ct = default) =>
        Task.FromResult(new CoderModelCatalog([Tiny], null));

    public Task<AiResult<string>> GenerateAsync(string modelId, string systemPrompt, string userPrompt, int maxTokens, IProgress<string>? partialReply = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Prompts.Add((systemPrompt, userPrompt));
        string reply = Replies.Count > 0 ? Replies.Dequeue() : string.Empty;
        partialReply?.Report(reply);
        return Task.FromResult(reply.Length == 0 ? AiResult<string>.Fail("empty") : AiResult<string>.Ok(reply));
    }
}
