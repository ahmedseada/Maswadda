using Maswadda.Application.CardGraph;
using Maswadda.Application.Ports;

namespace Maswadda.Infrastructure.Persistence;

/// <summary>Ends after the changes of cards that wait for their turn, and then the writes to the database that they made.</summary>
public sealed class PendingWrites(SqliteConnectionFactory database, ICanvasItemRepository items) : IPendingWrites
{
    public async Task WhenWrittenAsync()
    {
        await CardWrites.OneByOneAsync(items, () => Task.CompletedTask).ConfigureAwait(false);
        await database.WhenWrittenAsync().ConfigureAwait(false);
    }
}
