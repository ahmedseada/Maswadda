namespace Maswadda.Application.Elements;

/// <summary>Severity of an <see cref="ElementDiagnostic"/>.</summary>
public enum ElementDiagnosticSeverity
{
    Error = 0,
    Warning = 1
}

/// <summary>A problem found in an element's source text, located by 1-based line and column.</summary>
public sealed record ElementDiagnostic(
    int Line,
    int Column,
    string Message,
    ElementDiagnosticSeverity Severity = ElementDiagnosticSeverity.Error)
{
    public bool IsError => Severity == ElementDiagnosticSeverity.Error;

    /// <summary>Creates a diagnostic at a 0-based character offset of <paramref name="source"/> (CRLF counts as one line break).</summary>
    public static ElementDiagnostic AtOffset(
        string source,
        int offset,
        string message,
        ElementDiagnosticSeverity severity = ElementDiagnosticSeverity.Error)
    {
        ArgumentNullException.ThrowIfNull(source);
        int end = Math.Clamp(offset, 0, source.Length);
        int line = 1;
        int column = 1;
        for (int i = 0; i < end; i++)
        {
            char ch = source[i];
            if (ch == '\n' || (ch == '\r' && (i + 1 >= source.Length || source[i + 1] != '\n')))
            {
                line++;
                column = 1;
            }
            else if (ch != '\r')
            {
                column++;
            }
        }

        return new ElementDiagnostic(line, column, message, severity);
    }

    public override string ToString() => $"Line {Line}, column {Column}: {Message}";
}
