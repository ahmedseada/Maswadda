using System.Windows;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;

namespace Maswadda.App.CodeHelp;

/// <summary>Puts the code helpers in the cards' menus and opens their window.</summary>
public sealed class CodeHelpHost(BoardViewModel board, IUiDeliveryBus bus, TranslateCode translate, DiagramFromCode diagram, ImproveCode improve, WhatChanged changes, WriteDocs docs)
{
    public void Attach(Window mainWindow)
    {
        ArgumentNullException.ThrowIfNull(mainWindow);
        void Open(CodeHelpRequest request) => new CodeHelpWindow(new CodeHelpViewModel(request, bus)) { Owner = mainWindow }.Show();

        board.CardActionProviders.Add(new CodeHelpActions(board, Open, translate, diagram, improve, docs));
        board.CardActionProviders.Add(new WhatChangedActions(folder => Open(changes.For(folder)), changes.CopyMessageOf, folder => Open(docs.For(folder))));
    }
}

/// <summary>The code helpers of a Code card, under Code Tools.</summary>
public sealed class CodeHelpActions(BoardViewModel board, Action<CodeHelpRequest> open, TranslateCode translate, DiagramFromCode diagram, ImproveCode improve, WriteDocs docs) : ICardActionProvider
{
    public void ContributeCardActions(CanvasItemViewModel element, ActionList actions, ElementActionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(actions);
        ArgumentNullException.ThrowIfNull(context);
        if (!context.IsAiEnabled || CodeCard.Of(element) is not { } code)
        {
            return;
        }

        Add(TranslateCode.ActionId, "Translate Code…", 60, "Write this code again in another language, as a linked card (Idrak)", translate.For);
        Add(DiagramFromCode.ActionId, "Diagram from Code…", 62, "Draw the classes or the steps of this code as a Mermaid diagram, shown before it becomes a linked card (Idrak)", diagram.For);
        Add(WriteDocs.ActionId, "Write Docs…", 64, "A README, or a page about the classes and methods of this code, as a linked Markdown card (Idrak)", docs.For);
        Add(ImproveCode.ActionId, "Improve This Code…", 58, "A cleaner version of this code. You see every change before you take it (Idrak)", improve.For);

        void Add(string id, string label, int order, string toolTip, Func<CodeElementViewModel, CodeHelpRequest> request) =>
            actions.Add(
                id,
                label,
                new AsyncRelayCommand(async () =>
                {
                    await board.CommitAllEditsAsync(); // the text being typed now is part of the code
                    open(request(code));
                }),
                ActionGroups.Code,
                order,
                ActionPlacement.ContextMenu | ActionPlacement.CommandPalette,
                toolTip: toolTip); // not RequiresAi: that moves an action out of Code Tools
    }
}
