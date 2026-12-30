namespace Maswadda.DeployHost;

/// <summary>What takes back the steps that were done, newest first, when a later step fails.</summary>
internal sealed class Undo
{
    private readonly Stack<Action> _steps = new();

    public void Add(Action step) => _steps.Push(step);

    /// <summary>All is well: nothing is taken back any more.</summary>
    public void Forget() => _steps.Clear();

    /// <summary>Each step is tried, also when another one fails.</summary>
    /// <returns>False when something could not be taken back.</returns>
    public bool Run()
    {
        bool all = true;
        while (_steps.TryPop(out Action? step))
        {
            try
            {
                step();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                all = false;
            }
        }

        return all;
    }
}
