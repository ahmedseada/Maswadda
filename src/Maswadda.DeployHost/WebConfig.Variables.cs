using System.Text.Json;
using System.Xml.Linq;
using Maswadda.Application.Deploy;

namespace Maswadda.DeployHost;

/// <summary>A variable that a card set in an installed copy.</summary>
/// <param name="Value">Null when the card said that it is not to be set.</param>
internal sealed record CardVariable(string Name, string? Value, bool IsSecret, DateTimeOffset SetAt, bool IsOfProject)
{
    public override string ToString() => $"variable {Name}";
}

/// <summary>
/// The environment variables of an installed copy. Everything about them is in its web.config, which only administrators and the
/// app's own account can read: the values where the ASP.NET Core module reads them, and in a comment which ones a card set and what the
/// project's own web.config had there before.
/// </summary>
internal static partial class WebConfig
{
    private const string VariablesMark = " Variables set by Maswadda ";

    /// <param name="Own">What the project's own web.config had; null when it had none.</param>
    private sealed record Note(string Name, bool IsSet, bool IsSecret, DateTimeOffset SetAt, bool IsOfProject, string? Own);

    /// <summary>Everything the module gives to the app from this file, the card's and the project's own.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> VariablesOf(string folder) =>
        [.. Entries(Module(Load(Path.Combine(folder, FileName)))).Select(e => KeyValuePair.Create(NameOf(e), e.Attribute("value")?.Value ?? string.Empty))];

    public static IReadOnlyList<CardVariable> SetVariablesOf(string folder)
    {
        XDocument document = Load(Path.Combine(folder, FileName));
        XElement[] entries = [.. Entries(Module(document))];
        return [.. NotesOf(document).Select(n => new CardVariable(n.Name, n.IsSet ? entries.FirstOrDefault(e => Names.Same(NameOf(e), n.Name))?.Attribute("value")?.Value : null, n.IsSecret, n.SetAt, n.IsOfProject))];
    }

    /// <summary>Makes exactly these the card's. What the project's own web.config had comes back where the card has nothing any more.</summary>
    /// <param name="isNew">The files are just copied: a note in them is of another installation and means nothing here.</param>
    public static void SetVariables(string folder, IReadOnlyList<CardVariable> wanted, bool isNew = false)
    {
        string path = Path.Combine(folder, FileName);
        XDocument document = Load(path);
        XElement module = Module(document) ?? throw new DeployException("Its web.config starts no ASP.NET Core app, so it gets no variables.");
        IReadOnlyList<Note> notes = NotesOf(document);
        if (wanted.Count == 0 && notes.Count == 0)
        {
            return;
        }

        document.Nodes().OfType<XComment>().Where(IsNote).Remove();
        foreach (Note note in notes.Where(n => n.IsSet && !isNew))
        {
            Put(module, note.Name, note.Own);
        }

        List<Note> now = [];
        foreach (CardVariable variable in wanted)
        {
            string? own = Entries(module).FirstOrDefault(e => Names.Same(NameOf(e), variable.Name))?.Attribute("value")?.Value;
            now.Add(new Note(variable.Name, variable.Value is not null, variable.IsSecret, variable.SetAt, variable.IsOfProject, own));
            if (variable.Value is not null)
            {
                Put(module, variable.Name, variable.Value);
            }
        }

        if (now.Count > 0)
        {
            // As base64 nothing in it can end the comment.
            document.Root!.AddBeforeSelf(new XComment(VariablesMark + Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(now)) + " "));
        }

        // A new file gets the rights of its folder, and IIS never sees half of one.
        string next = Path.Combine(folder, FileName + ".new");
        try
        {
            Save(document, next);
            File.Move(next, path, overwrite: true);
        }
        finally
        {
            File.Delete(next);
        }
    }

    private static void Put(XElement module, string name, string? value)
    {
        XElement? there = Entries(module).FirstOrDefault(e => Names.Same(NameOf(e), name));
        if (value is null)
        {
            there?.Remove();
            if (module.Element("environmentVariables") is { HasElements: false } empty)
            {
                empty.Remove();
            }
        }
        else if (there is not null)
        {
            there.SetAttributeValue("value", value);
        }
        else
        {
            ChildOf(module, "environmentVariables").Add(new XElement("environmentVariable", new XAttribute("name", name), new XAttribute("value", value)));
        }
    }

    private static IEnumerable<XElement> Entries(XElement? module) => module?.Elements("environmentVariables").Elements("environmentVariable").Where(e => NameOf(e).Length > 0) ?? [];

    private static string NameOf(XElement entry) => entry.Attribute("name")?.Value ?? string.Empty;

    private static bool IsNote(XComment comment) => comment.Value.StartsWith(VariablesMark, StringComparison.Ordinal);

    private static IReadOnlyList<Note> NotesOf(XDocument document)
    {
        try
        {
            return document.Nodes().OfType<XComment>().FirstOrDefault(IsNote) is { } comment
                ? [.. (JsonSerializer.Deserialize<Note[]>(Convert.FromBase64String(comment.Value[VariablesMark.Length..].Trim())) ?? []).Where(n => n is { Name.Length: > 0 })] : [];
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            return []; // somebody changed it by hand; what is set counts as the project's own then
        }
    }
}
