using System.Windows;

namespace Maswadda.App.Slides;

/// <summary>Makes and changes a slide show. Closing it stops the model; the slides stay in the pad's card.</summary>
public partial class SlidesWindow : Window
{
    private readonly SlidesViewModel _viewModel;
    private SlideShowWindow? _show;

    /// <param name="onError">Gets why the slides could not be kept when the window closed.</param>
    public SlidesWindow(SlidesViewModel viewModel, Action<Exception> onError)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        ArgumentNullException.ThrowIfNull(onError);
        InitializeComponent();
        DataContext = viewModel;
        viewModel.ShowRequested += (_, from) => Open(from);
        Closed += async (_, _) =>
        {
            try
            {
                await viewModel.CloseAsync();
            }
            catch (Exception ex)
            {
                onError(ex);
            }
        };
    }

    /// <summary>The full screen show that is open, or null.</summary>
    public SlideShowWindow? OpenShow => _show;

    public void ShowSlides() => _viewModel.ShowCommand.Execute(null);

    private void Open(int from)
    {
        if (_show is not null)
        {
            _show.Activate();
            return;
        }

        _show = new SlideShowWindow([.. _viewModel.Slides], from) { Owner = this };
        _show.Closed += (_, _) =>
        {
            _viewModel.Selected = _show?.Current ?? _viewModel.Selected;
            _show = null;
            Activate();
        };
        _show.ShowOnScreenOf(this);
    }
}
