namespace Maswadda.Application.Ports;

/// <summary>Writes to the app's database happen in the background; closing the app waits for them here.</summary>
public interface IPendingWrites
{
    /// <summary>Ends when everything that was asked for until now is written (or failed).</summary>
    Task WhenWrittenAsync();
}
