using Maswadda.App.Elements;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.ViewModels;

/// <summary>A card that is in a Panel card. The board that shows both joins them.</summary>
public abstract partial class CanvasItemViewModel
{
    private PanelElementViewModel? _panel;
    private Guid? _panelId;

    /// <summary>The panel the card says it is in, whether that is on the pad or not.</summary>
    internal Guid? PanelId => ItemType == CanvasItemType.Panel ? null : PanelRules.PanelOf(Metadata);

    /// <summary>The panel it is in; null for a loose card.</summary>
    public PanelElementViewModel? Panel
    {
        get => _panel;
        internal set
        {
            if (ReferenceEquals(_panel, value))
            {
                return;
            }

            _panel?.Remove(this);
            _panel = value;
            value?.Add(this);
            OnPropertyChanged(nameof(Panel));
            NotifyPanelShown();
        }
    }

    /// <summary>Its panel is folded, so the panel's line stands for it. What runs in the card goes on.</summary>
    public bool IsHiddenInPanel => _panel is { IsCollapsed: true };

    /// <summary>What is on the screen for this card: itself, or the folded panel it is in. Lines end there.</summary>
    internal CanvasItemViewModel DrawnAs => IsHiddenInPanel ? _panel! : this;

    /// <summary>Its panel was folded, unfolded, or moved while folded.</summary>
    internal void NotifyPanelShown()
    {
        if (IsHiddenInPanel)
        {
            IsSelected = false;
        }

        OnPropertyChanged(nameof(IsHiddenInPanel));
    }

    /// <summary>Puts the card in a panel or takes it out. The caller saves it.</summary>
    internal void PutInPanel(Guid? panel, DateTimeOffset now)
    {
        if (PanelId != panel)
        {
            PanelRules.Put(Model, panel, now);
            ApplyMetadata(CardMetadata.Parse(Model.Metadata));
        }
    }

    /// <summary>Shows the place, size and panel that a change of something else gave this card; nothing of its content.</summary>
    internal void ShowPlace(CanvasItem stored, DateTimeOffset now)
    {
        if (stored.Bounds != Model.Bounds)
        {
            UpdateBoundsFromResize(stored.Bounds.X, stored.Bounds.Y, stored.Bounds.Width, stored.Bounds.Height, now);
        }

        PutInPanel(PanelRules.PanelOf(stored), now);
    }

    /// <summary>
    /// <see cref="ShowPlace"/> when nothing else is different; false when more is. Undoing one step of a panel can move dozens of cards,
    /// and reading each of them again would stop the window.
    /// </summary>
    internal bool ShowPlaceOnly(CanvasItem stored, DateTimeOffset now)
    {
        if (IsEditing || TextContent != Model.TextContent || Title != Model.Title)
        {
            return false;
        }

        CanvasItem here = CanvasItemCopy.Clone(stored);
        here.MoveTo(Model.Bounds.X, Model.Bounds.Y, now);
        here.Resize(Model.Bounds.Width, Model.Bounds.Height, now);
        PanelRules.Put(here, PanelId, now);
        if (!CanvasItemCopy.SameState(here, Model))
        {
            return false;
        }

        ShowPlace(stored, now);
        if (Model.Metadata != stored.Metadata)
        {
            Model.SetMetadata(stored.Metadata, now); // to the letter
        }

        return true;
    }

    private void ReadPanel()
    {
        if (_panelId != PanelId)
        {
            _panelId = PanelId;
            Host?.OnPanelChanged(this);
        }
    }
}
