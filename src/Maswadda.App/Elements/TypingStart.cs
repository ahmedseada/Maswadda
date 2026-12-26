using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Maswadda.App.Elements;

/// <summary>
/// Something new whose box should have the cursor once it shows: a new card, or a row that was just added. It is asked once,
/// so a second view of the same card (a preview) does not take the focus.
/// </summary>
public interface ITypingStart
{
    /// <summary>True the first time after it was asked for.</summary>
    bool TakeTypingStart();
}

public static partial class ElementBehaviors
{
    /// <summary>Marks the box to type in first: it gets the cursor when its new card or row (<see cref="ITypingStart"/>) shows.</summary>
    public static readonly DependencyProperty TypeHereFirstProperty = DependencyProperty.RegisterAttached(
        "TypeHereFirst", typeof(bool), typeof(ElementBehaviors), new PropertyMetadata(false, OnTypeHereFirstChanged));

    public static bool GetTypeHereFirst(DependencyObject d) => (bool)d.GetValue(TypeHereFirstProperty);

    public static void SetTypeHereFirst(DependencyObject d, bool value) => d.SetValue(TypeHereFirstProperty, value);

    private static void OnTypeHereFirstChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox box)
        {
            return;
        }

        box.Loaded -= OnFirstBoxLoaded;
        if (e.NewValue is true)
        {
            box.Loaded += OnFirstBoxLoaded;
        }
    }

    private static void OnFirstBoxLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox { IsVisible: true, DataContext: ITypingStart start } box && start.TakeTypingStart())
        {
            box.Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                box.Focus();
                box.CaretIndex = box.Text?.Length ?? 0;
            });
        }
    }
}
