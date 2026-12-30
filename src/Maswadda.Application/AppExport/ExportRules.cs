using System.Collections.Frozen;
using Maswadda.Application.CardGraph;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.AppExport;

/// <summary>
/// Which cards go into an exported app. An allow list: a type that is not named here, so also every new one, stays.
/// </summary>
public static class ExportRules
{
    private static readonly FrozenSet<CanvasItemType> Whole = new[]
    {
        CanvasItemType.Text, CanvasItemType.Image, CanvasItemType.Audio, CanvasItemType.Video, CanvasItemType.Pdf, CanvasItemType.File, CanvasItemType.Link, CanvasItemType.Code,
        CanvasItemType.BulletList, CanvasItemType.TreeView, CanvasItemType.TaskList, CanvasItemType.Table, CanvasItemType.Ink, CanvasItemType.Mermaid, CanvasItemType.Latex,
        CanvasItemType.Timer, CanvasItemType.Reminder, CanvasItemType.DataViewer, CanvasItemType.TextDiff, CanvasItemType.ColorPalette, CanvasItemType.Counter, CanvasItemType.QrCode,
        CanvasItemType.Contact, CanvasItemType.Gif, CanvasItemType.Sticker, CanvasItemType.VideoSticker, CanvasItemType.Calendar, CanvasItemType.Agenda, CanvasItemType.Calc,
        CanvasItemType.ExplainError, CanvasItemType.Frame, CanvasItemType.FlowShape, CanvasItemType.DecisionMatrix, CanvasItemType.Assumptions, CanvasItemType.Steps,
        CanvasItemType.Phases, CanvasItemType.Panel
    }.ToFrozenSet();

    /// <summary>What an exported card of the type keeps.</summary>
    private static readonly FrozenDictionary<CanvasItemType, string> Less = new Dictionary<CanvasItemType, string>
    {
        [CanvasItemType.ApiRequest] = "without its secrets and answers",
        [CanvasItemType.Repository] = "only its address",
        [CanvasItemType.Project] = "only its address",
        [CanvasItemType.BoardPortal] = "without the pad it opens",
        [CanvasItemType.Chat] = "only its text, as a note",
        [CanvasItemType.Deploy] = "with its published files, without your source folders"
    }.ToFrozenDictionary();

    private static readonly FrozenDictionary<CanvasItemType, string> Reasons = new Dictionary<CanvasItemType, string>
    {
        [CanvasItemType.Secret] = "it holds a secret",
        [CanvasItemType.Account] = "it is about your sign-ins",
        [CanvasItemType.Mail] = "it shows your mail",
        [CanvasItemType.Database] = "it needs your database",
        [CanvasItemType.TestServer] = "it runs a folder of this PC",
        [CanvasItemType.Ssh] = "it is the way to your server",
        [CanvasItemType.TeamsChat] = "it is a private conversation",
        [CanvasItemType.RequestChain] = "it signs in to your servers",
        [CanvasItemType.ClipboardShelf] = "it holds what you copied",
        [CanvasItemType.FolderShortcut] = "it opens a folder of this PC",
        [CanvasItemType.AppShortcut] = "it opens an app of this PC",
        [CanvasItemType.Ruler] = "it measures the screen of this PC",
        [CanvasItemType.ScreenGif] = "it records the screen of this PC"
    }.ToFrozenDictionary();

    public static bool Goes(CanvasItemType type) =>
        (Whole.Contains(type) && !PrivateCards.Has(type)) || Less.ContainsKey(type);

    /// <summary>Null for a card that goes whole or not at all.</summary>
    public static string? WhatGoes(CanvasItemType type) => Less.GetValueOrDefault(type);

    /// <summary>Why a card of the type stays; null when it goes.</summary>
    public static string? WhyNot(CanvasItemType type) =>
        Goes(type) ? null : Reasons.GetValueOrDefault(type) ?? "it works only with this PC and its programs";
}
