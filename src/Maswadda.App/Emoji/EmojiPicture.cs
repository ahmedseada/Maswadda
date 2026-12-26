using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Maswadda.App.Emoji;

/// <summary>One emoji in a line of text, at the size and on the baseline of that text.</summary>
public sealed class EmojiPicture : FrameworkElement
{
    private static readonly DependencyProperty FontFamilyProperty = TextElement.FontFamilyProperty.AddOwner(typeof(EmojiPicture),
        new FrameworkPropertyMetadata(SystemFonts.MessageFontFamily, FrameworkPropertyMetadataOptions.Inherits, OnFontChanged));

    private static readonly DependencyProperty FontSizeProperty = TextElement.FontSizeProperty.AddOwner(typeof(EmojiPicture),
        new FrameworkPropertyMetadata(SystemFonts.MessageFontSize, FrameworkPropertyMetadataOptions.Inherits, OnFontChanged));

    // Only the one-colour drawing uses it.
    private static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(EmojiPicture),
        new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    private Size _size;

    public EmojiPicture(string emoji)
    {
        Emoji = emoji;
        FlowDirection = FlowDirection.LeftToRight; // right-to-left text would mirror it
        IsHitTestVisible = false;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        SetSize();
    }

    public string Emoji { get; }

    /// <summary>True when the last drawing was in colour.</summary>
    public bool IsInColour { get; private set; }

    private double FontSize => (double)GetValue(FontSizeProperty);

    private FontFamily FontFamily => (FontFamily)GetValue(FontFamilyProperty);

    // A picture that was taken out of a text gets the default font. That must not reach the text: it would be laid out again
    // for every picture it lost, which took seconds for a long one.
    private static void OnFontChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var picture = (EmojiPicture)d;
        if (picture.IsInText)
        {
            picture.SetSize();
            picture.InvalidateMeasure();
            picture.InvalidateVisual();
        }
    }

    private bool IsInText
    {
        get
        {
            DependencyObject? above = Parent;
            while (above is Inline inline)
            {
                above = inline.Parent;
            }

            return above is not null;
        }
    }

    /// <summary>As high as a line of its text, so the line keeps its height and an emoji alone stands where a letter would.</summary>
    private void SetSize()
    {
        _size = new Size(FontSize * ColourFont.Width, FontSize * FontFamily.LineSpacing);
        TextBlock.SetBaselineOffset(this, FontSize * FontFamily.Baseline);
    }

    protected override Size MeasureOverride(Size availableSize) => _size;

    protected override void OnRender(DrawingContext drawingContext)
    {
        double baseline = FontSize * FontFamily.Baseline;
        double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        BitmapSource? picture = EmojiPictures.Get(Emoji, EmojiPictures.SizeFor(FontSize, pixelsPerDip), this);
        IsInColour = picture is not null;
        if (picture is not null)
        {
            drawingContext.DrawImage(picture, new Rect(0, baseline - (FontSize * ColourFont.Baseline), FontSize * ColourFont.Width, FontSize * ColourFont.Height));
            return;
        }

        var text = new FormattedText(Emoji, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), FontSize, (Brush)GetValue(ForegroundProperty), pixelsPerDip);
        drawingContext.DrawText(text, new Point((ActualWidth - text.Width) / 2, baseline - text.Baseline));
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        InvalidateVisual();
    }
}
