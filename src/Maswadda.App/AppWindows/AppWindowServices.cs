using Maswadda.App.AskText;
using Maswadda.App.Elements;
using Maswadda.App.Giphy;
using Maswadda.App.RelatedCards;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements.Conversion;
using Maswadda.Application.Giphy;
using Maswadda.Application.Ports;
using Microsoft.Extensions.DependencyInjection;

namespace Maswadda.App.AppWindows;

/// <summary>
/// The app's services as one app window sees them. What belongs to a window (its view of the pad, its questions, its preview and
/// which pad Undo acts on) is its own; everything else, and with it every card's data and everything that runs, is the app's.
/// </summary>
public sealed class AppWindowServices : IServiceProvider, IDisposable
{
    private readonly IServiceProvider _app;
    private readonly Dictionary<Type, Func<object?>> _own;
    private readonly Dictionary<Type, object?> _made = [];

    public AppWindowServices(IServiceProvider app)
    {
        _app = app ?? throw new ArgumentNullException(nameof(app));
        _own = new()
        {
            [typeof(IServiceProvider)] = () => this,
            [typeof(DialogViewModel)] = Make<DialogViewModel>,
            [typeof(IDialogService)] = () => GetService(typeof(DialogViewModel)),
            [typeof(ICanvasChangeHistory)] = () => _app.GetService<ICanvasChangeHistory>()?.ForWindow(),
            [typeof(ICardGraphRewriter)] = () => GetService(typeof(ICanvasChangeHistory)) is null ? null : Make<CardGraphRewriter>(),
            [typeof(ElementTools)] = Make<ElementTools>,
            [typeof(QuickPreviewViewModel)] = Make<QuickPreviewViewModel>,
            [typeof(BoardViewModel)] = MakeBoard,
            [typeof(GiphyPickerLauncher)] = () => _app.GetService<GiphyInsertService>() is null ? null : Make<GiphyPickerLauncher>(),
            [typeof(GiphyPickerViewModel)] = Make<GiphyPickerViewModel>,

            // The parts of the full window beside its pad: they know one board and one preview.
            [typeof(RelatedCardsViewModel)] = () => null,
            [typeof(AskTextViewModel)] = () => null
        };
    }

    public BoardViewModel Board => (BoardViewModel)GetService(typeof(BoardViewModel))!;

    public DialogViewModel Dialog => (DialogViewModel)GetService(typeof(DialogViewModel))!;

    public QuickPreviewViewModel Preview => (QuickPreviewViewModel)GetService(typeof(QuickPreviewViewModel))!;

    public object? GetService(Type serviceType)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        if (_made.TryGetValue(serviceType, out object? made))
        {
            return made;
        }

        if (!_own.TryGetValue(serviceType, out Func<object?>? make))
        {
            return _app.GetService(serviceType);
        }

        object? service = make();
        _made[serviceType] = service;
        return service;
    }

    public void Dispose()
    {
        foreach (IDisposable own in _made.Values.Where(m => m is not null && m != this).Distinct().OfType<IDisposable>().ToList())
        {
            own.Dispose();
        }
    }

    private T Make<T>()
        where T : class => ActivatorUtilities.CreateInstance<T>(this);

    private BoardViewModel MakeBoard()
    {
        BoardViewModel board = Make<BoardViewModel>();
        board.IsAppWindow = true;
        if (_app.GetService<ElementConversionService>() is { } conversion)
        {
            board.AttachConversion(conversion);
        }

        return board;
    }
}
