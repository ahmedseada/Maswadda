namespace Maswadda.Application.Elements;

public enum DeployIisGrouping
{
    Website = 0,

    /// <summary>Each pool with the applications that run in it.</summary>
    Pool = 1,
    State = 2
}

public enum DeployIisShow
{
    All = 0,
    Websites = 1,
    Pools = 2
}

public enum DeployIisHow
{
    Any = 0,
    Running = 1,
    Stopped = 2,
    Problems = 3
}

public enum DeployIisFrom
{
    Any = 0,

    /// <summary>What Deploy cards made.</summary>
    Cards = 1,
    Others = 2
}

/// <summary>How a Deploy card shows the websites and pools of IIS.</summary>
public sealed record DeployIisLook(DeployIisGrouping By = DeployIisGrouping.Website, DeployIisShow Show = DeployIisShow.All, DeployIisHow How = DeployIisHow.Any, DeployIisFrom From = DeployIisFrom.Any)
{
    public bool IsFiltered => this != new DeployIisLook(By);
}
