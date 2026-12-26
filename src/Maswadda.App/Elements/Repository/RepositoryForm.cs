using Maswadda.App.ViewModels;
using Maswadda.Application.Repositories;

namespace Maswadda.App.Elements;

/// <summary>What the user types for something new, a comment or a comparison. It stays when the service says no.</summary>
/// <param name="kind">Null for a comparison, which only reads.</param>
public sealed class RepositoryForm(RepositoryActionKind? kind, string heading, string submitLabel) : ObservableObject
{
    private string _title = string.Empty;
    private string _text = string.Empty;
    private string _branch = string.Empty;
    private string _target = string.Empty;

    public RepositoryActionKind? Kind { get; } = kind;

    public string Heading { get; } = heading;

    public string SubmitLabel { get; } = submitLabel;

    public bool HasTitle => Kind is RepositoryActionKind.CreateIssue or RepositoryActionKind.CreatePullRequest || IsRelease;

    public string TitleHint => IsRelease ? "Name of the release" : "Title";

    public bool HasText => Kind is not (null or RepositoryActionKind.CreateBranch);

    public string TextHint => Kind switch
    {
        RepositoryActionKind.Comment => "Comment",
        RepositoryActionKind.CreateDraftRelease or RepositoryActionKind.CreateRelease => "What is new",
        _ => "Description"
    };

    public bool HasBranch => Kind is null or RepositoryActionKind.CreateBranch or RepositoryActionKind.CreatePullRequest || IsRelease;

    public string BranchHint => Kind switch
    {
        RepositoryActionKind.CreateBranch => "Name of the new branch",
        RepositoryActionKind.CreateDraftRelease or RepositoryActionKind.CreateRelease => "Tag, for example v1.2.0",
        _ => "Branch with the changes"
    };

    public string TargetHint => Kind switch
    {
        null => "Compare it with",
        RepositoryActionKind.CreatePullRequest => "Into this branch",
        _ => "Starts at this branch"
    };

    public string Title
    {
        get => _title;
        set => SetProperty(ref _title, value ?? string.Empty);
    }

    public string Text
    {
        get => _text;
        set => SetProperty(ref _text, value ?? string.Empty);
    }

    public string Branch
    {
        get => _branch;
        set => SetProperty(ref _branch, value ?? string.Empty);
    }

    public string Target
    {
        get => _target;
        set => SetProperty(ref _target, value ?? string.Empty);
    }

    private bool IsRelease => Kind is RepositoryActionKind.CreateDraftRelease or RepositoryActionKind.CreateRelease;

    public RepositoryAction ToAction(RepositoryActionKind kind, string id, bool onPullRequest) => new(kind)
    {
        Id = id, OnPullRequest = onPullRequest, Title = Title.Trim(), Text = Text.Trim(), Branch = Branch.Trim(), Target = Target.Trim()
    };
}
