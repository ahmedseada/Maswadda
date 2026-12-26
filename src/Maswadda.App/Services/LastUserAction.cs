namespace Maswadda.App.Services;

/// <summary>
/// The last command and the last kind of input, for <see cref="FreezeWatch"/>. Only names from the program itself: never a key,
/// a text, a title, a path or an address.
/// </summary>
internal static class LastUserAction
{
    private static volatile Noted? s_command;
    private static volatile Noted? s_input;

    /// <summary>Called for every command: it keeps the method and looks at it only when there is something to report.</summary>
    public static void NoteCommand(Delegate command) => s_command = new Noted(command, Environment.TickCount64);

    /// <param name="kind">The name of the routed event, such as "PreviewKeyDown".</param>
    public static void NoteInput(string kind) => s_input = new Noted(kind, Environment.TickCount64);

    /// <summary>"last command BoardViewModel.PasteAsync, 0.3 s before; last input PreviewKeyDown, 0.3 s before".</summary>
    /// <param name="at">The tick count when the freeze began.</param>
    public static string Describe(long at) => $"last command {Text(s_command, at)}; last input {Text(s_input, at)}";

    private static string Text(Noted? noted, long at)
    {
        if (noted is null)
        {
            return "none";
        }

        double seconds = (at - noted.At) / 1000.0;
        string name = noted.What is Delegate command ? NameOf(command) : (string)noted.What;
        return $"{name}, {(seconds < 0 ? "during it" : FormattableString.Invariant($"{seconds:0.0} s before"))}";
    }

    // A lambda has a made-up name, "<Method>b__12_0" in the class "<>c": what counts is where it was written.
    private static string NameOf(Delegate command)
    {
        Type? type = command.Method.DeclaringType;
        while (type is { Name: ['<', ..], DeclaringType: { } outer })
        {
            type = outer;
        }

        string method = command.Method.Name;
        if (method.StartsWith('<') && method.IndexOf('>') is > 1 and int end)
        {
            method = method[1..end];
        }

        return method.StartsWith('.') ? $"a command of {type?.Name}" : $"{type?.Name}.{method}";
    }

    private sealed record Noted(object What, long At);
}
