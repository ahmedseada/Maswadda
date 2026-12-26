using Maswadda.App.Elements;

namespace Maswadda.App.ViewModels;

/// <summary>Where the cursor goes on a new card.</summary>
public abstract partial class CanvasItemViewModel : ITypingStart
{
    private bool _typingStart;

    /// <summary>The box of this new card that is marked with <c>ElementBehaviors.TypeHereFirst</c> takes the cursor when it shows.</summary>
    public virtual void StartTyping() => _typingStart = true;

    bool ITypingStart.TakeTypingStart()
    {
        bool start = _typingStart;
        _typingStart = false;
        return start;
    }
}
