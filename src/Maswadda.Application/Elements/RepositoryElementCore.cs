using Maswadda.Application.Repositories;

namespace Maswadda.Application.Elements;

/// <summary>Stored data of a Repository card: which repository, tab and filters it shows. No answer of the service and no token.</summary>
public sealed record RepositoryElementData
{
    /// <summary>The repository's page, without any user name or token; null until one is chosen.</summary>
    public string? Address { get; init; }

    public RepositoryTab Tab { get; init; }

    /// <summary>For issues and pull requests.</summary>
    public RepositoryFilter Filter { get; init; }

    /// <summary>For builds, where most rows are finished.</summary>
    public RepositoryFilter BuildFilter { get; init; } = RepositoryFilter.All;

    public bool Mine { get; init; }
}

/// <summary>Core of the Repository card. Its text is only the repository's address.</summary>
public sealed class RepositoryElementCore : ElementCoreBase<RepositoryElementData>
{
    public RepositoryElementCore(RepositoryElementData? data = null)
        : base(data ?? new RepositoryElementData())
    {
        Repository = RepositoryAddress.ParseStored(Data.Address);
        Data = Data with
        {
            Address = Repository?.WebAddress,
            Tab = TabOf(Repository, Enum.IsDefined(Data.Tab) ? Data.Tab : default),
            Filter = Enum.IsDefined(Data.Filter) ? Data.Filter : default,
            BuildFilter = Enum.IsDefined(Data.BuildFilter) ? Data.BuildFilter : RepositoryFilter.All
        };
    }

    public RepositoryAddress? Repository { get; private set; }

    public RepositoryFilter Filter => Data.Tab == RepositoryTab.Builds ? Data.BuildFilter : Data.Filter;

    public static RepositoryElementCore Load(string? stored) => new(LoadData(stored, () => new RepositoryElementData()));

    public void SetRepository(RepositoryAddress? repository)
    {
        Repository = repository;
        Data = Data with { Address = repository?.WebAddress, Tab = TabOf(repository, Data.Tab) };
    }

    public void SetTab(RepositoryTab tab) => Data = Data with { Tab = tab };

    /// <summary>Changes the filter of the tab that is shown.</summary>
    public void SetFilter(RepositoryFilter filter) =>
        Data = Data.Tab == RepositoryTab.Builds ? Data with { BuildFilter = filter } : Data with { Filter = filter };

    public void SetMine(bool mine) => Data = Data with { Mine = mine };

    /// <summary>Azure DevOps has no releases of a repository.</summary>
    private static RepositoryTab TabOf(RepositoryAddress? repository, RepositoryTab tab) =>
        tab == RepositoryTab.Releases && repository?.Service == RepositoryService.AzureDevOps ? RepositoryTab.Issues : tab;

    public override string ToPlainText() => Data.Address ?? string.Empty;
}
