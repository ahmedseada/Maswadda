namespace Maswadda.Application.Elements;

/// <summary>UI-free core of an element: owns its data, its persistence format and its text renderings.</summary>
public interface IElementCore
{
    /// <summary>Plain text used by "Copy plain", search and AI context.</summary>
    string ToPlainText();

    /// <summary>Markdown used by "Copy with format".</summary>
    string ToMarkdown(string title);
}
