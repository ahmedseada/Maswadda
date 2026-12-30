using System.Text.Json.Serialization;

namespace Maswadda.Application.Deploy;

/// <summary>Where Set writes. Values are stored: never renumber.</summary>
public enum VariableTarget
{
    /// <summary>The web.config of the installed copy of each app.</summary>
    Apps = 0,

    /// <summary>Windows' system variables, which every program of the computer sees.</summary>
    Computer = 1,

    /// <summary>The variables of the Windows user who uses the card.</summary>
    User = 2
}

/// <summary>Where a shown value is from. Values are stored: never renumber.</summary>
public enum VariableOrigin
{
    None = 0,
    Card = 1,
    Project = 2,
    UserVariable = 3,
    SystemVariable = 4,
    LaunchSettings = 5,

    /// <summary>The web.config that the project brings.</summary>
    WebConfig = 6,

    /// <summary>The environment that was published, or Production.</summary>
    Published = 7,

    /// <summary>It is set in IIS, and the card does not know by whom.</summary>
    Iis = 8
}

/// <summary>What a level says about a variable. Values are stored: never renumber.</summary>
public enum VariableState
{
    Set = 0,

    /// <summary>For a project: not the card's value either. For the card: taken away.</summary>
    LeftOut = 1,

    /// <summary>Only for a project: it had a value of its own and went back to the card's.</summary>
    FromCard = 2
}

/// <summary>A variable that was set on the card or on a project.</summary>
/// <param name="Value">Null for a secret.</param>
/// <param name="Protected">A secret, encrypted for this Windows user; null when this computer does not have it.</param>
public sealed record StoredVariable(string Name, VariableState State, string? Value, string? Protected, bool IsSecret, DateTimeOffset SetAt)
{
    public override string ToString() => $"variable {Name}";
}

/// <summary>What the computer that exported the card had. It is only shown until somebody sets it.</summary>
/// <param name="Where">Where the app reads it.</param>
/// <param name="Value">Null when there was none, or when it looks like a secret and did not go along.</param>
/// <param name="HadSecret">There was a value that did not go along.</param>
public sealed record SuggestedVariable(Guid Project, string Name, string Where, string? Value, VariableOrigin Origin, bool IsSecret, bool HadSecret = false)
{
    public override string ToString() => $"variable {Name}";
}

/// <summary>
/// The environment variables of a Deploy card. They are kept in a file beside its published files and not in the card's text, so that
/// no search, undo, share, copy or agent ever sees them.
/// </summary>
public sealed record DeployVariables
{
    public static DeployVariables Nothing { get; } = new();

    /// <summary>The card's values by the key of its list; a card with one list has the key "".</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<StoredVariable>> Card { get; init; } = new Dictionary<string, IReadOnlyList<StoredVariable>>();

    public IReadOnlyDictionary<Guid, IReadOnlyList<StoredVariable>> Projects { get; init; } = new Dictionary<Guid, IReadOnlyList<StoredVariable>>();

    /// <summary>What was asked before a deploy, also when the user deployed without it: it is not asked again.</summary>
    public IReadOnlyDictionary<Guid, IReadOnlyList<string>> Asked { get; init; } = new Dictionary<Guid, IReadOnlyList<string>>();

    /// <summary>Only in a card that came with an export.</summary>
    public IReadOnlyList<SuggestedVariable> Suggested { get; init; } = [];

    /// <summary>The computer that <see cref="Suggested"/> is from.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? From { get; init; }

    public VariableTarget SetFor { get; init; }

    /// <summary>
    /// A row that became another project: its new id, and the one its values are under. Both ids then have the same values, so it does not
    /// matter which one an undo leaves on the card.
    /// </summary>
    public IReadOnlyDictionary<Guid, Guid> SameAs { get; init; } = new Dictionary<Guid, Guid>();

    /// <summary>The key of a list's values. The first list of a card, and the only one of an old card, has "".</summary>
    public static string KeyOf(Guid list) => list == Guid.Empty ? string.Empty : list.ToString("N");

    public StoredVariable? OfCard(string list, string name) => Card.GetValueOrDefault(list)?.FirstOrDefault(v => VariableRules.Same(v.Name, name));

    public StoredVariable? OfProject(Guid project, string name) => Projects.GetValueOrDefault(IdOf(project))?.FirstOrDefault(v => VariableRules.Same(v.Name, name));

    /// <summary>Sets one on the card, or with a project on that one.</summary>
    public DeployVariables With(string list, Guid? project, StoredVariable variable)
    {
        ArgumentNullException.ThrowIfNull(variable);
        return project is { } now && IdOf(now) is var id
            ? this with { Projects = new Dictionary<Guid, IReadOnlyList<StoredVariable>>(Projects) { [id] = Put(Projects.GetValueOrDefault(id)) } }
            : this with { Card = new Dictionary<string, IReadOnlyList<StoredVariable>>(Card) { [list] = Put(Card.GetValueOrDefault(list)) } };

        IReadOnlyList<StoredVariable> Put(IReadOnlyList<StoredVariable>? all) => [.. (all ?? []).Where(v => !VariableRules.Same(v.Name, variable.Name)), variable];
    }

    /// <summary>As if it had never been set there.</summary>
    public DeployVariables Without(string list, Guid? project, string name)
    {
        return project is { } now && IdOf(now) is var id
            ? this with { Projects = new Dictionary<Guid, IReadOnlyList<StoredVariable>>(Projects) { [id] = Rest(Projects.GetValueOrDefault(id)) } }
            : this with { Card = new Dictionary<string, IReadOnlyList<StoredVariable>>(Card) { [list] = Rest(Card.GetValueOrDefault(list)) } };

        IReadOnlyList<StoredVariable> Rest(IReadOnlyList<StoredVariable>? all) => [.. (all ?? []).Where(v => !VariableRules.Same(v.Name, name))];
    }

    /// <summary>A secret that came with an export in clear is not kept so once it is set here.</summary>
    public DeployVariables WithoutCarriedSecret(string name) => this with
    {
        Suggested = [.. Suggested.Select(s => VariableRules.Same(s.Name, name) && s is { IsSecret: true, Value: not null } ? s with { Value = null, HadSecret = true } : s)]
    };

    public DeployVariables WithAsked(Guid project, IEnumerable<string> names) => this with
    {
        Asked = new Dictionary<Guid, IReadOnlyList<string>>(Asked) { [IdOf(project)] = [.. (Asked.GetValueOrDefault(IdOf(project)) ?? []).Concat(names).Distinct(StringComparer.OrdinalIgnoreCase)] }
    };

    /// <summary>What counts for a project: its own word first, then the card's.</summary>
    public IReadOnlyList<ProjectVariable> For(Guid project, string list)
    {
        IReadOnlyList<StoredVariable> own = Projects.GetValueOrDefault(IdOf(project)) ?? [], card = Card.GetValueOrDefault(list) ?? [];
        List<ProjectVariable> all = [];
        foreach (StoredVariable variable in own)
        {
            StoredVariable? shared = card.FirstOrDefault(v => VariableRules.Same(v.Name, variable.Name));
            all.Add(variable.State != VariableState.FromCard ? new ProjectVariable(variable, IsOfProject: true, Decides: true)
                : new ProjectVariable((shared ?? variable with { State = VariableState.LeftOut }) with { SetAt = shared?.SetAt > variable.SetAt ? shared.SetAt : variable.SetAt }, IsOfProject: false, Decides: true));
        }

        all.AddRange(card.Where(c => !own.Any(o => VariableRules.Same(o.Name, c.Name))).Select(c => new ProjectVariable(c, IsOfProject: false, Decides: false)));
        return all;
    }

    /// <summary>
    /// Whether the card's value goes to a project. A secret goes only to those that read it, here or on the computer that exported the card.
    /// </summary>
    public VariableReach ReachOf(Guid project, StoredVariable ofCard, AppVariables found)
    {
        ArgumentNullException.ThrowIfNull(ofCard);
        ArgumentNullException.ThrowIfNull(found);
        return ofCard is not { IsSecret: true, State: VariableState.Set } || found.Needed.Any(n => VariableRules.Same(n.Name, ofCard.Name)) || SaysItReads(project, ofCard.Name) ? VariableReach.Given
            : found.IsUnsure ? VariableReach.WhereItIs : VariableReach.Nowhere;
    }

    /// <summary>The computer that exported the card found the name in the project, or had a value only for it.</summary>
    public bool SaysItReads(Guid project, string name) =>
        Suggested.Any(s => s.Project == IdOf(project) && VariableRules.Same(s.Name, name) && (s.Where.Length > 0 || s.Origin == VariableOrigin.Project));

    /// <summary>What these projects have, each under its own id.</summary>
    public DeployVariables OnlyFor(IReadOnlyCollection<Guid> projects) => For(projects.Distinct().ToDictionary(p => p));

    /// <summary>Without the values of lists that are gone.</summary>
    public DeployVariables OnlyLists(IReadOnlySet<string> lists) => this with { Card = Card.Where(c => lists.Contains(c.Key)).ToDictionary() };

    /// <summary>For a copied card, whose projects are new ones.</summary>
    public DeployVariables ForCopy(IReadOnlyDictionary<Guid, Guid> oldProjectOf) => For(oldProjectOf) with { Asked = new Dictionary<Guid, IReadOnlyList<string>>() };

    /// <summary>New projects of this card get the values of those they were made from. A copy was never deployed, so it is asked for its own.</summary>
    public DeployVariables WithCopies(IReadOnlyDictionary<Guid, Guid> oldProjectOf)
    {
        DeployVariables copies = ForCopy(oldProjectOf);
        return this with { Projects = Projects.Concat(copies.Projects).ToDictionary(), Suggested = [.. Suggested, .. copies.Suggested] };
    }

    /// <summary>A new list gets the values that the other one has now.</summary>
    public DeployVariables WithList(string from, string to) =>
        Card.GetValueOrDefault(from) is { } values ? this with { Card = new Dictionary<string, IReadOnlyList<StoredVariable>>(Card) { [to] = values } } : this;

    /// <summary>See <see cref="SameAs"/>. A project without values here takes none along.</summary>
    public DeployVariables WithSame(Guid project, Guid now) =>
        IdOf(project) is var id && id != now && (Projects.ContainsKey(id) || Asked.ContainsKey(id) || Suggested.Any(s => s.Project == id))
            ? this with { SameAs = new Dictionary<Guid, Guid>(SameAs) { [now] = id } } : this;

    private Guid IdOf(Guid project) => SameAs.GetValueOrDefault(project, project);

    private DeployVariables For(IReadOnlyDictionary<Guid, Guid> oldProjectOf)
    {
        ArgumentNullException.ThrowIfNull(oldProjectOf);
        (Guid New, Guid Old)[] all = [.. oldProjectOf.Select(p => (p.Key, IdOf(p.Value)))];
        return this with
        {
            Projects = all.Where(p => Projects.ContainsKey(p.Old)).ToDictionary(p => p.New, p => Projects[p.Old]),
            Asked = all.Where(p => Asked.ContainsKey(p.Old)).ToDictionary(p => p.New, p => Asked[p.Old]),
            Suggested = [.. all.SelectMany(p => Suggested.Where(s => s.Project == p.Old).Select(s => s with { Project = p.New }))],
            SameAs = new Dictionary<Guid, Guid>()
        };
    }
}

/// <param name="IsOfProject">The project has a word of its own about it.</param>
/// <param name="Decides">It may replace a value that is the project's own in IIS.</param>
public sealed record ProjectVariable(StoredVariable Variable, bool IsOfProject, bool Decides);

/// <summary>The variables of Deploy cards on this computer.</summary>
public interface IVariableStore
{
    Task<DeployVariables> ReadAsync(Guid card, CancellationToken ct = default);

    /// <summary>One change at a time. It returns what is stored then.</summary>
    Task<DeployVariables> ChangeAsync(Guid card, Func<DeployVariables, DeployVariables> change, CancellationToken ct = default);

    /// <summary>The cards that have some, also empty ones, and were not changed since then.</summary>
    Task<IReadOnlyList<Guid>> CardsAsync(DateTime before, CancellationToken ct = default);

    /// <summary>Whether a card has any, also empty ones.</summary>
    bool Has(Guid card);

    Task DeleteAsync(Guid card, CancellationToken ct = default);
}

/// <summary>Windows' own variables of this computer and of the user. Reading needs no administrator; the system's are changed by the helper.</summary>
public interface IWindowsVariables
{
    string Computer { get; }

    /// <summary>The user as DOMAIN\name: whom this program runs as.</summary>
    string User { get; }

    /// <param name="where"><see cref="VariableTarget.Computer"/> or <see cref="VariableTarget.User"/>.</param>
    string? Find(string name, VariableTarget where);

    /// <summary>Only this user's. It can take some seconds: Windows tells every window.</summary>
    void SetOfUser(string name, string value);

    /// <summary>A file or folder is on this computer.</summary>
    bool IsThere(string path);
}
