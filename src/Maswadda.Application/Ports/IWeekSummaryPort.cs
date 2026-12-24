namespace Maswadda.Application.Ports;

/// <summary>The short text above the lists of "My week" (O10), on the user's chat model.</summary>
public interface IWeekSummaryPort
{
    /// <summary>Three or four sentences about <paramref name="facts"/> (the week's lists as plain text), in Arabic or English.</summary>
    Task<AiResult<string>> SummarizeAsync(string facts, bool arabic, IProgress<string>? preview = null, CancellationToken ct = default);
}
