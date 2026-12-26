using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Elements;
using Maswadda.App.Emoji;
using Maswadda.App.ViewModels;
using Maswadda.Application.Variables;

namespace Maswadda.App.Variables;

/// <summary>
/// The one place that shows the values of variables on cards. A read view sets <c>VariableView.Text</c> in place of
/// <c>TextBlock.Text</c>; the shared editor style covers the text boxes that also serve as the read view (rows, cells,
/// shapes): without the keyboard they show the values, with it the {{names}}. The card is found through
/// <see cref="ElementChrome.OwnerProperty"/>. A text without "{{" costs one search in it and nothing else.
/// Emoji are shown in colour in the same places (<see cref="EmojiText"/>).
/// </summary>
public static class VariableView
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(VariableView), new PropertyMetadata(null, OnTextChanged));

    /// <summary>A text box of a card where {{names}} are used: its values are shown, and typing "{{" offers the names, or a quick word its text.</summary>
    public static readonly DependencyProperty InEditorProperty = DependencyProperty.RegisterAttached(
        "InEditor", typeof(bool), typeof(VariableView), new PropertyMetadata(false, OnInEditorChanged));

    /// <summary>
    /// Only the names: for boxes whose text is used with its values but always shown as written (source code, requests,
    /// connections, titles). <see cref="InEditorProperty"/> offers them too.
    /// </summary>
    public static readonly DependencyProperty OffersProperty = DependencyProperty.RegisterAttached(
        "Offers", typeof(bool), typeof(VariableView), new PropertyMetadata(false, OnOffersChanged));

    /// <summary>True while a known variable or an emoji is used; the editor style then lays the values over a text box.</summary>
    public static readonly DependencyProperty HasValuesProperty = DependencyProperty.RegisterAttached(
        "HasValues", typeof(bool), typeof(VariableView), new PropertyMetadata(false));

    // Bound to the card's version only while the text has "{{", so other texts hear nothing of a change. -1: not bound.
    private static readonly DependencyProperty VersionProperty = DependencyProperty.RegisterAttached(
        "Version", typeof(int), typeof(VariableView), new PropertyMetadata(-1, (d, _) => Update(d)));

    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    public static string? GetText(DependencyObject element) => (string?)element.GetValue(TextProperty);

    public static void SetText(DependencyObject element, string? value) => element.SetValue(TextProperty, value);

    public static bool GetInEditor(DependencyObject element) => (bool)element.GetValue(InEditorProperty);

    public static void SetInEditor(DependencyObject element, bool value) => element.SetValue(InEditorProperty, value);

    public static bool GetOffers(DependencyObject element) => (bool)element.GetValue(OffersProperty);

    public static void SetOffers(DependencyObject element, bool value) => element.SetValue(OffersProperty, value);

    public static bool GetHasValues(DependencyObject element) => (bool)element.GetValue(HasValuesProperty);

    public static void SetHasValues(DependencyObject element, bool value) => element.SetValue(HasValuesProperty, value);

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        Listen(d, (string?)e.NewValue);
        Update(d);
    }

    private static void OnInEditorChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox box)
        {
            return;
        }

        if ((bool)e.NewValue)
        {
            box.TextChanged += OnEditorTextChanged;
            box.LostKeyboardFocus += OnEditorLostFocus;
            Listen(box, box.Text);
            Update(box);
        }
        else
        {
            box.TextChanged -= OnEditorTextChanged;
            box.LostKeyboardFocus -= OnEditorLostFocus;
            Listen(box, null);
            box.ClearValue(HasValuesProperty);
        }
    }

    private static void OnOffersChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox box)
        {
            return;
        }

        box.TextChanged -= OnOfferTextChanged;
        if ((bool)e.NewValue)
        {
            box.TextChanged += OnOfferTextChanged;
        }
    }

    private static void OnOfferTextChanged(object sender, TextChangedEventArgs e) => VariableOffer.OnTextChanged((TextBox)sender, e.UndoAction);

    private static void OnEditorTextChanged(object sender, TextChangedEventArgs e)
    {
        var box = (TextBox)sender;
        Listen(box, box.Text);
        Update(box);
        VariableOffer.OnTextChanged(box, e.UndoAction);
    }

    private static void OnEditorLostFocus(object sender, KeyboardFocusChangedEventArgs e) => Update((TextBox)sender);

    private static void Listen(DependencyObject element, string? text)
    {
        bool bound = BindingOperations.IsDataBound(element, VersionProperty);
        if (PadVariables.MayUse(text) == bound)
        {
            return;
        }

        if (bound)
        {
            BindingOperations.ClearBinding(element, VersionProperty);
        }
        else
        {
            BindingOperations.SetBinding(element, VersionProperty, new Binding
            {
                Path = new PropertyPath("(0).VariablesVersion", ElementChrome.OwnerProperty),
                RelativeSource = RelativeSource.Self,
                Mode = BindingMode.OneWay,
                FallbackValue = -1
            });
        }
    }

    private static void Update(DependencyObject element)
    {
        switch (element)
        {
            case TextBlock block:
                Show(block);
                break;
            case TextBox box when !box.IsKeyboardFocused:
                // While someone types, the template must not change under the caret; losing the focus comes back here.
                box.SetValue(HasValuesProperty, EmojiText.IsInColour(box.Text) || ElementChrome.GetOwner(box)?.PiecesOf(box.Text) is not null);
                break;
        }
    }

    private static void Show(TextBlock block)
    {
        string? text = GetText(block);
        if (EmojiText.IsLater(block, text, () => Show(block)))
        {
            return;
        }

        if (!PadVariables.MayUse(text) || ElementChrome.GetOwner(block)?.PiecesOf(text) is not { } pieces)
        {
            if (GetHasValues(block))
            {
                block.Inlines.Clear();
                SetHasValues(block, false);
            }

            EmojiText.Show(block, text);
            return;
        }

        // Text does not follow the runs, so it is emptied first; a later plain text is then always a change.
        block.Text = string.Empty;
        block.Inlines.Clear();
        SetHasValues(block, true);
        foreach (VariablePiece piece in pieces)
        {
            Inline run = EmojiText.ToInline(piece.Text);
            block.Inlines.Add(run);
            if (piece.Name is null)
            {
                continue;
            }

            run.SetResourceReference(Inline.TextDecorationsProperty, "VariableMark");
            run.ToolTip = piece.IsSecret ? $"Secret variable {piece.Name}: its value is never shown on a card" : "{{" + piece.Name + "}}";
            if (piece.IsSecret)
            {
                block.Inlines.Add(new Run("\u2009\uE72E") { FontFamily = IconFont, FontSize = Math.Max(8, block.FontSize * 0.75), ToolTip = run.ToolTip });
            }
        }
    }
}
