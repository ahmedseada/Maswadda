using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.TestDoubles;

/// <summary>Builds element view models the way the board does: through the element registry.</summary>
public static class TestElements
{
    public static CanvasItemViewModel Create(CanvasItem model, IVaultStorageService vault, IUiDeliveryBus bus, INotificationCenter notifications) =>
        ElementRegistry.Default.CreateViewModel(model, new ElementServices(vault, bus, notifications, NullLogger.Instance));

    public static T Create<T>(CanvasItem model, IVaultStorageService vault, IUiDeliveryBus bus, INotificationCenter notifications)
        where T : CanvasItemViewModel =>
        Assert.IsType<T>(Create(model, vault, bus, notifications));
}
