using System.Windows;
using System.Windows.Controls;

namespace Maswadda.App.Controls;

/// <summary>Takes all the height it may have (its <c>MaxHeight</c>, or less in a small window), however little its child needs.</summary>
public sealed class SteadyHeight : Decorator
{
    protected override Size MeasureOverride(Size constraint)
    {
        Size child = base.MeasureOverride(constraint);
        return double.IsInfinity(constraint.Height) ? child : new Size(child.Width, constraint.Height);
    }
}
