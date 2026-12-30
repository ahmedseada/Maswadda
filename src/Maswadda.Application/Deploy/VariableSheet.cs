namespace Maswadda.Application.Deploy;

/// <summary>What is known about a project's variables.</summary>
/// <param name="InIis">Null when IIS was not asked.</param>
public sealed record SheetProject(VariableProject Project, AppVariables Found, IReadOnlyList<IisVariable>? InIis = null)
{
    public bool IsApp => Project.Kind == DeployKind.AspNetCore;

    public IisVariable? Iis(string name) => InIis?.FirstOrDefault(v => VariableRules.Same(v.Name, name));

    public NeededVariable? Needs(string name) => Found.Needed.FirstOrDefault(n => VariableRules.Same(n.Name, name));
}

/// <summary>One row of the window.</summary>
/// <param name="Project">The project whose own value it is; null for the card's.</param>
/// <param name="Value">What stands in the box; null when there is none, or when it is a secret that is only read after a click.</param>
/// <param name="IsSet">It is set for the apps, by the card or in IIS.</param>
/// <param name="IsUnread">It has a value that is a secret and was not read.</param>
/// <param name="IsMissing">An app reads it and gets nothing.</param>
/// <param name="IsBehind">It is set on the card, and an installed app does not have it yet.</param>
/// <param name="Check">The value is from another computer and hardly right here.</param>
/// <param name="Note">Where the value is from and which apps read it.</param>
/// <param name="Tip">The files that read it, and what else is to know.</param>
/// <param name="From">The project whose installed copy holds the value; null when it is in the card's file.</param>
public sealed record SheetRow(
    string Name, Guid? Project, string? Value, bool IsSecret, VariableOrigin Origin, bool IsSet, bool IsUnread, bool IsMissing, bool IsBehind, bool Check, bool IsLeftOut, string Note, string Tip, Guid? From = null)
{
    /// <summary>A value waits to be set, so Set All takes it.</summary>
    public bool IsOffer => !IsSet && IsMissing && Value is not null;

    public override string ToString() => $"variable {Name}";
}

/// <summary>Puts together what the window shows: names from the apps, values from the card, IIS, this computer or the one that exported the card.</summary>
/// <param name="variables">What the card has.</param>
/// <param name="list">The key of the card's list.</param>
/// <param name="projects">All projects that are shown.</param>
/// <param name="windows">This computer.</param>
public sealed class VariableSheet(DeployVariables variables, string list, IReadOnlyList<SheetProject> projects, IWindowsVariables windows)
{
    /// <param name="project">The window of one project; null for the card.</param>
    /// <param name="added">Names that the user added and that have no value yet.</param>
    public IReadOnlyList<SheetRow> Rows(Guid? project, IEnumerable<string>? added = null)
    {
        SheetProject[] shown = [.. projects.Where(p => project is null || p.Project.Id == project)];
        IEnumerable<string> set = project is { } id
            ? variables.For(id, list).Where(v => v.IsOfProject || v.Variable.State == VariableState.Set).Select(v => v.Variable.Name)
            : (variables.Card.GetValueOrDefault(list) ?? []).Where(v => v.State == VariableState.Set).Select(v => v.Name);
        IEnumerable<string> names = shown.SelectMany(p => p.Found.Needed.Select(n => n.Name)).Concat(shown.SelectMany(p => p.InIis ?? []).Where(v => v.IsSet && (project is not null || !v.IsOfProject)).Select(v => v.Name))
            .Concat(variables.Suggested.Where(s => (project is null ? s.Origin != VariableOrigin.Project : !s.IsSecret || variables.SaysItReads(s.Project, s.Name)) && shown.Any(p => p.Project.Id == s.Project)).Select(s => s.Name)).Concat(set).Concat(added ?? [])
            .Distinct(StringComparer.OrdinalIgnoreCase);
        List<SheetRow> rows = [.. names.Where(n => project is not null || !IsOnlyOfProjects(shown, n) || added?.Contains(n, StringComparer.OrdinalIgnoreCase) == true).Select(n => project is { } one ? OfProject(shown.First(p => p.Project.Id == one), n, isAlone: true) : OfCard(shown, n))];
        if (project is null)
        {
            // A project's own values stand in the card's window, too.
            rows.AddRange(shown.SelectMany(p => OwnNames(p).Select(n => OfProject(p, n, isAlone: false))));
        }

        return
        [
            .. rows.OrderBy(r => r is { IsMissing: true, Value: null, IsUnread: false } ? 0 : r.Check ? 1 : r.IsOffer || r.IsBehind ? 2 : 3)
                .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Project is not null)
        ];
    }

    /// <summary>
    /// The names a deploy has to ask for: an app reads them, nothing gives them a value, and nobody was asked before. The environment
    /// alone is no reason when it would be Production, which it is without a value, too.
    /// </summary>
    public IReadOnlyDictionary<Guid, IReadOnlyList<string>> Asks() => projects.Where(p => p.IsApp)
        .Select(p => (p.Project.Id, Names: (IReadOnlyList<string>)
        [
            .. Rows(p.Project.Id).Where(r => r.IsMissing && !(VariableRules.Same(r.Name, VariableRules.Environment) && r.Value == "Production")).Select(r => r.Name)
                .Except(variables.Asked.GetValueOrDefault(p.Project.Id) ?? [], StringComparer.OrdinalIgnoreCase)
        ])).Where(p => p.Names.Count > 0).ToDictionary(p => p.Id, p => p.Names);

    /// <summary>Every project that has to do with it has its own value, and the card has none: a second row, for all, would only look like something is missing.</summary>
    private bool IsOnlyOfProjects(IReadOnlyList<SheetProject> shown, string name) =>
        variables.OfCard(list, name) is not { State: VariableState.Set } && shown.Any(p => HasOwn(p, name))
        && shown.All(p => HasOwn(p, name) || (p.Needs(name) is null && p.Iis(name) is null && !IsSuggestedFor(p, name)));

    /// <summary>It has a row of its own in the card's window.</summary>
    private bool HasOwn(SheetProject project, string name) => OwnNames(project).Contains(name, StringComparer.OrdinalIgnoreCase);

    /// <summary>The projects whose own value wins over one of the computer or the user.</summary>
    /// <param name="project">Only this one; null for all.</param>
    public IReadOnlyList<string> Winners(string name, Guid? project) =>
    [
        .. projects.Where(p => p.IsApp && (project is null || p.Project.Id == project))
            .Where(p => p.Iis(name) is not null || p.Found.Own.ContainsKey(name) || variables.For(p.Project.Id, list).Any(v => VariableRules.Same(v.Variable.Name, name) && v.Variable.State == VariableState.Set && (v.IsOfProject || Gets(p, v.Variable))))
            .Select(p => p.Project.Name)
    ];

    /// <summary>Whether a secret of the card has anybody to go to.</summary>
    public bool ReachesSomebody(string name) => projects.Any(p => Reads(p, name));

    private IEnumerable<string> OwnNames(SheetProject project) =>
        (variables.Projects.GetValueOrDefault(project.Project.Id) ?? []).Where(v => v.State == VariableState.Set).Select(v => v.Name)
            .Concat((project.InIis ?? []).Where(v => v is { IsSet: true, IsOfProject: true }).Select(v => v.Name))
            .Concat(variables.Suggested.Where(s => s.Project == project.Project.Id && s.Origin == VariableOrigin.Project && !IsDecided(project, s.Name)).Select(s => s.Name))
            .Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>Here somebody said something about it already, so what another computer had is no suggestion any more.</summary>
    private bool IsDecided(SheetProject project, string name) =>
        variables.OfCard(list, name) is { State: VariableState.Set } || variables.OfProject(project.Project.Id, name) is not null || project.Iis(name) is { IsSet: true };

    private bool Reads(SheetProject project, string name) => project.Needs(name) is not null || variables.SaysItReads(project.Project.Id, name);

    /// <summary>What <see cref="VariableSetter"/> gives to a project of the card's value.</summary>
    private bool Gets(SheetProject project, StoredVariable ofCard) => variables.ReachOf(project.Project.Id, ofCard, project.Found) switch
    {
        VariableReach.Given => true,
        VariableReach.WhereItIs => HasOfCard(project, ofCard.Name),
        _ => false
    };

    private static bool HasOfCard(SheetProject project, string name) => project.Iis(name) is { IsSet: true, IsOfProject: false };

    private SheetRow OfCard(IReadOnlyList<SheetProject> shown, string name)
    {
        // A project with a word of its own has a row of its own, or is left out.
        SheetProject[] left = [.. shown.Where(p => variables.OfProject(p.Project.Id, name)?.State == VariableState.LeftOut)];
        SheetProject[] apps = [.. shown.Where(p => variables.OfProject(p.Project.Id, name) is not { State: VariableState.Set or VariableState.LeftOut } && !HasOwn(p, name))];
        StoredVariable? stored = variables.OfCard(list, name) is { State: VariableState.Set } s ? s : null;
        bool isSecret = stored?.IsSecret ?? shown.Select(p => p.Iis(name)).FirstOrDefault(v => v is { IsSet: true, IsOfProject: false })?.IsSecret ?? IsSecret(name);
        SheetProject[] readers = [.. apps.Where(p => stored is { IsSecret: true } ? Gets(p, stored) : isSecret ? Reads(p, name) || HasOfCard(p, name) : p.Needs(name) is not null || IsSuggestedFor(p, name))];
        SheetProject[] unsure = isSecret ? [.. apps.Where(p => p is { IsApp: true, Found.IsUnsure: true } && !readers.Contains(p))] : [];
        List<string> extra = [];
        if (left.Length > 0)
        {
            extra.Add($"not for {Names(left)}");
        }

        if (stored is not null && variables.From is { } pc && shown.Where(p => variables.OfProject(p.Project.Id, name) is null
            && variables.Suggested.Any(s => s.Project == p.Project.Id && s.Origin == VariableOrigin.Project && VariableRules.Same(s.Name, name))).ToArray() is { Length: > 0 } had)
        {
            extra.Add($"{Names(had)} had {(had.Length == 1 ? "its" : "their")} own value on {pc}");
        }

        if (unsure.Length > 0)
        {
            extra.Add($"not given to {Names(unsure)}: {(unsure.Length == 1 ? "its" : "their")} code can't be looked into");
        }

        var row = new Row(name, null, readers, windows)
        {
            Extra = extra.Count > 0 ? string.Join("  ·  ", extra) : null,
            HasReaders = shown.Count > 1
        };
        if (stored is { IsSecret: true })
        {
            return row.Stored(stored, readers.Length > 0 ? "set" : "set, but no app is known to read it, so none gets it", [.. readers.Where(p => IsBehind(p, stored))],
                still: [.. apps.Where(p => HasOfCard(p, name) && !readers.Contains(p))]);
        }

        if (stored is not null)
        {
            return row.Stored(stored, "set for all", [.. apps.Where(p => IsBehind(p, stored))]);
        }

        if (apps.Select(p => (App: p, Iis: p.Iis(name))).FirstOrDefault(p => p.Iis is { IsSet: true, IsOfProject: false }) is { Iis: { } iis } at)
        {
            return row.InIis(iis, at.App, isMissing: readers.Any(p => p.IsApp && IsWithout(p, name)));
        }

        return Unset(row, readers, name);
    }

    private SheetRow OfProject(SheetProject project, string name, bool isAlone)
    {
        StoredVariable? own = variables.OfProject(project.Project.Id, name);
        StoredVariable? card = variables.OfCard(list, name) is { State: VariableState.Set } c ? c : null;
        var row = new Row(name, project.Project.Id, [project], windows) { Extra = isAlone ? null : $"only {project.Project.Name}" };
        if (own?.State == VariableState.LeftOut)
        {
            return row.LeftOut();
        }

        if (own?.State == VariableState.Set)
        {
            return row.Stored(own, isAlone && card is not null ? "its own value" : "set", IsBehind(project, own) ? [project] : []);
        }

        if (isAlone && card is { IsSecret: true } && !Gets(project, card))
        {
            string why = project.Found.IsUnsure ? "its code can't be looked into" : "this app is not known to read it";
            return row.With(null, VariableOrigin.None, $"the card's secret is not given to it: {why}{(HasOfCard(project, name) ? ". It is taken away with the next deploy" : null)}", isMissing: false, isSecret: true);
        }

        if (isAlone && card is not null)
        {
            return row.Stored(card, "set on the card", IsBehind(project, card) ? [project] : [], VariableOrigin.Card);
        }

        return project.Iis(name) is { IsSet: true } iis ? row.InIis(iis, project, isMissing: false) : Unset(row, [project], name);
    }

    /// <summary>Nothing is set: the app's own web.config, the exporting computer, this one, launchSettings.json.</summary>
    private SheetRow Unset(Row row, IReadOnlyList<SheetProject> readers, string name)
    {
        if (readers.FirstOrDefault(p => p.IsApp && OwnOf(p, name) is not null) is { } with && readers.All(p => !p.IsApp || OwnOf(p, name) is not null))
        {
            return row.With(OwnOf(with, name), VariableOrigin.WebConfig, "in its web.config", isMissing: false);
        }

        string? system = windows.Find(name, VariableTarget.Computer);
        bool isMissing = system is null && readers.Any(p => p.IsApp && IsWithout(p, name));
        if (VariableRules.Same(name, VariableRules.Environment) && system is null && readers.FirstOrDefault(p => p.IsApp) is { } app)
        {
            string value = VariableRules.EnvironmentFor(app.Project.Environment, app.Found.Environments);
            return row.With(value, VariableOrigin.Published, value == "Production" ? "Production when it is not set" : "what was published", isMissing);
        }

        SuggestedVariable? carried = variables.Suggested.FirstOrDefault(s => VariableRules.Same(s.Name, name) && s.Value is not null && readers.Any(p => p.Project.Id == s.Project))
            ?? variables.Suggested.FirstOrDefault(s => VariableRules.Same(s.Name, name) && (readers.Count == 0 || readers.Any(p => p.Project.Id == s.Project)));
        if (system is not null && (variables.From is not null || windows.Find(name, VariableTarget.User) is null))
        {
            return row.With(system, VariableOrigin.SystemVariable, $"system variable of {windows.Computer}", isMissing: false, isSecret: carried?.IsSecret);
        }

        if (variables.From is { } pc)
        {
            string from = carried?.Origin switch
            {
                VariableOrigin.UserVariable => $"user variable of {pc}",
                VariableOrigin.SystemVariable => $"system variable of {pc}",
                VariableOrigin.LaunchSettings => $"launchSettings.json of {pc}",
                _ => $"from {pc}"
            };
            return carried is { Value: { } value } ? row.With(value, carried.Origin, from, isMissing, carried.IsSecret, check: isMissing && VariableRules.MeansOtherComputer(value, pc, windows.IsThere))
                : row.With(null, VariableOrigin.None, carried?.HadSecret == true ? "secret, not exported" : "no value yet", isMissing, carried?.IsSecret);
        }

        (string? found, VariableOrigin origin) = ValueHere(name, readers, windows);
        return row.With(found, origin, origin switch
        {
            VariableOrigin.UserVariable => $"user variable of {windows.Computer}",
            VariableOrigin.LaunchSettings => "launchSettings.json",
            VariableOrigin.SystemVariable => $"system variable of {windows.Computer}",
            _ => "no value yet"
        }, isMissing);
    }

    /// <summary>What this computer has for a name: the user's variable, the system's, then launchSettings.json.</summary>
    internal static (string? Value, VariableOrigin Origin) ValueHere(string name, IEnumerable<SheetProject> readers, IWindowsVariables windows) =>
        windows.Find(name, VariableTarget.User) is { } user ? (user, VariableOrigin.UserVariable)
        : windows.Find(name, VariableTarget.Computer) is { } system ? (system, VariableOrigin.SystemVariable)
        : readers.Select(r => r.Found.Launch.GetValueOrDefault(name)).FirstOrDefault(v => v is not null) is { } launch ? (launch, VariableOrigin.LaunchSettings)
        : (null, VariableOrigin.None);

    private bool IsSecret(string name) =>
        variables.Suggested.FirstOrDefault(s => VariableRules.Same(s.Name, name))?.IsSecret ?? VariableRules.LooksSecret(name, null);

    private bool IsSuggestedFor(SheetProject project, string name) => variables.Suggested.Any(s => s.Project == project.Project.Id && VariableRules.Same(s.Name, name));

    private static string? OwnOf(SheetProject project, string name) => project.Iis(name) is { IsSet: false, Value: { } value } ? value : project.Found.Own.GetValueOrDefault(name);

    private static bool IsWithout(SheetProject project, string name) => project.Iis(name) is null && OwnOf(project, name) is null;

    /// <summary>IIS is the truth. A secret is not compared: only when it was set.</summary>
    private static bool IsBehind(SheetProject project, StoredVariable stored) =>
        project is { IsApp: true, InIis: not null, Project.IsDeployed: true }
        && (project.Iis(stored.Name) is not { IsSet: true } there || (there.Value is null || stored.Value is null ? there.SetAt < stored.SetAt : there.Value != stored.Value));

    private static string Names(IEnumerable<SheetProject> projects) => string.Join(", ", projects.Select(p => p.Project.Name));

    /// <summary>The parts that every row has.</summary>
    private sealed class Row(string name, Guid? project, IReadOnlyList<SheetProject> readers, IWindowsVariables windows)
    {
        public string? Extra { get; init; }

        public bool HasReaders { get; init; }

        public SheetRow Stored(StoredVariable stored, string note, IReadOnlyList<SheetProject> behind, VariableOrigin? origin = null, IReadOnlyList<SheetProject>? still = null) =>
            Make(stored.Value, stored.IsSecret, origin ?? (project is null ? VariableOrigin.Card : VariableOrigin.Project), (behind.Count > 0 ? $"{note}, not yet in {Names(behind)}" : note) + (still is { Count: > 0 } ? $"  ·  still in {Names(still)}, which {(still.Count == 1 ? "does" : "do")} not read it: Set takes it away" : null), isSet: true, isUnread: stored is { IsSecret: true, Value: null }, isBehind: behind.Count > 0 || still is { Count: > 0 });

        public SheetRow InIis(IisVariable iis, SheetProject at, bool isMissing) =>
            Make(iis.Value, iis.IsSecret, VariableOrigin.Iis, "set in IIS", isSet: true, isUnread: iis.Value is null, isMissing: isMissing, from: at.Project.Id);

        public SheetRow LeftOut() => Make(null, VariableRules.LooksSecret(name, null), VariableOrigin.Project, "left out here", isLeftOut: true);

        public SheetRow With(string? value, VariableOrigin origin, string note, bool isMissing, bool? isSecret = null, bool check = false) =>
            Make(value, isSecret ?? VariableRules.LooksSecret(name, value), origin, check ? note + ", check it" : note, isMissing: isMissing, check: check);

        private SheetRow Make(string? value, bool isSecret, VariableOrigin origin, string note, bool isSet = false, bool isUnread = false, bool isMissing = false, bool isBehind = false, bool check = false, bool isLeftOut = false, Guid? from = null)
        {
            string text = string.Join("  ·  ", new[] { note, Extra, HasReaders && readers.Count > 0 ? (isSecret ? "goes only to " : "read by ") + Names(readers) : null }.OfType<string>());
            List<string> tip = [.. readers.Select(r => (r.Project.Name, r.Needs(name)?.Where)).Where(r => r.Where is { Count: > 0 }).Select(r => $"{r.Name}: {string.Join(", ", r.Where!)}")];
            if (origin != VariableOrigin.SystemVariable && windows.Find(name, VariableTarget.Computer) is { } system)
            {
                tip.Add($"{windows.Computer} has a system variable of this name: {(isSecret || VariableRules.LooksSecret(name, system) ? "••••••" : system)}");
            }

            if (origin == VariableOrigin.UserVariable)
            {
                tip.Add("An app in IIS does not see a user's variables by itself. Set gives it this value.");
            }

            return new SheetRow(name, project, value, isSecret, origin, isSet, isUnread, isMissing, isBehind, check, isLeftOut, text, string.Join('\n', tip), from);
        }
    }
}
