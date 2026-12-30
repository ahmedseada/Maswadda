namespace Maswadda.Application.Deploy;

/// <summary>What of a card's variables goes into an export: its values and this computer's as suggestions, and only for names that its projects read.</summary>
public static class VariableExport
{
    /// <param name="listOf">The key of the list that a project is in.</param>
    /// <param name="reveal">Opens a stored secret.</param>
    /// <param name="withSecrets">The user ticked that secret values go along in clear.</param>
    public static DeployVariables Of(DeployVariables variables, Func<Guid, string> listOf, IReadOnlyList<SheetProject> projects, IWindowsVariables windows, Func<StoredVariable, string?> reveal, bool withSecrets)
    {
        ArgumentNullException.ThrowIfNull(variables);
        ArgumentNullException.ThrowIfNull(listOf);
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(windows);
        ArgumentNullException.ThrowIfNull(reveal);
        List<SuggestedVariable> all = [];
        foreach (SheetProject project in projects)
        {
            IReadOnlyList<ProjectVariable> set = [.. variables.For(project.Project.Id, listOf(project.Project.Id)).Where(v => v.Variable.State == VariableState.Set)];
            SuggestedVariable[] carried = [.. variables.Suggested.Where(s => s.Project == project.Project.Id)];
            foreach (string name in project.Found.Needed.Select(n => n.Name).Concat(set.Select(s => s.Variable.Name)).Concat(carried.Select(s => s.Name)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                ProjectVariable? own = set.FirstOrDefault(s => VariableRules.Same(s.Variable.Name, name));
                SuggestedVariable? before = carried.FirstOrDefault(s => VariableRules.Same(s.Name, name));
                (string? value, VariableOrigin origin) = own is not null ? (own.Variable.IsSecret ? reveal(own.Variable) : own.Variable.Value, own.IsOfProject ? VariableOrigin.Project : VariableOrigin.Card)
                    : before is not null ? (before.Value, before.Origin)
                    : VariableRules.Same(name, VariableRules.Environment) ? (null, VariableOrigin.None) // a developer's Development is nothing for a server
                    : VariableSheet.ValueHere(name, [project], windows);
                bool isSecret = own?.Variable.IsSecret ?? before?.IsSecret ?? VariableRules.LooksSecret(name, value);
                bool stays = isSecret && !withSecrets;
                all.Add(new SuggestedVariable(project.Project.Id, name, before?.Where ?? string.Join(", ", project.Needs(name)?.Where ?? []), stays ? null : value, origin, isSecret, stays && (value is not null || before?.HadSecret == true)));
            }
        }

        return new DeployVariables
        {
            Projects = variables.Projects.ToDictionary(p => p.Key, p => (IReadOnlyList<StoredVariable>)[.. p.Value.Where(v => v.State == VariableState.LeftOut)]),
            Suggested = all,
            From = windows.Computer
        };
    }
}
