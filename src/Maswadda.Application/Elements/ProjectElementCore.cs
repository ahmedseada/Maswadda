using Maswadda.Application.Repositories;

namespace Maswadda.Application.Elements;

/// <summary>Stored data of a Project card: which project and filters it shows. No answer of the service, no search and no token.</summary>
public sealed record ProjectElementData
{
    /// <summary>The project's page, without any user name or token; null until one is chosen.</summary>
    public string? Address { get; init; }

    /// <summary>The <see cref="ProjectColumn.Id"/> that is shown; null for all.</summary>
    public string? Column { get; init; }

    public bool Mine { get; init; }
}

/// <summary>Core of the Project card. Its text is only the project's address.</summary>
public sealed class ProjectElementCore : ElementCoreBase<ProjectElementData>
{
    private const int MaxColumn = 300;

    public ProjectElementCore(ProjectElementData? data = null)
        : base(data ?? new ProjectElementData())
    {
        Project = ProjectAddress.ParseStored(Data.Address);
        Data = Data with { Address = Project?.WebAddress, Column = Project is not null && Data.Column is { Length: > 0 and <= MaxColumn } column ? column : null };
    }

    public ProjectAddress? Project { get; private set; }

    public static ProjectElementCore Load(string? stored) => new(LoadData(stored, () => new ProjectElementData()));

    public void SetProject(ProjectAddress? project)
    {
        Project = project;
        Data = Data with { Address = project?.WebAddress, Column = null };
    }

    public void SetColumn(string? column) => Data = Data with { Column = column };

    public void SetMine(bool mine) => Data = Data with { Mine = mine };

    public override string ToPlainText() => Data.Address ?? string.Empty;
}
