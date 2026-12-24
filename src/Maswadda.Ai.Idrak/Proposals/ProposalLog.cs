using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak.Proposals;

internal static partial class ProposalLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "{Count} usable entries in the model's answer: {Raw}")]
    public static partial void LogAnswer(this ILogger logger, string raw, int count);
}
