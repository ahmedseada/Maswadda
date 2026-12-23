namespace Maswadda.App.Giphy;

// WAVE2-MERGE (agent H → agent F's element registry): register the three GIPHY elements in their own file
// (e.g. Elements/Giphy/GiphyElements.cs) once ElementDefinition / CanvasItemViewModel-as-base are on main, then delete
// the bridge in SpatialCanvasControl.xaml (GiphyCardBodyHostStyle host + Sticker triggers) and in App.xaml.
//
//   public abstract class GiphyElementDefinitionBase : ElementDefinition
//   {
//       public override ElementCategory Category => ElementCategory.Media;
//       public override string IconKey => "IconSparkle";
//       public override ElementCapabilities Capabilities => ElementCapabilities.FileBacked;   // no text formatting
//       public override string? ResourceDictionaryPath => "Giphy/GiphyElementResources.xaml";
//       // Slider: one entry only ("GIF / Sticker", Gif definition); Sticker and VideoSticker set ShowInSlider => false.
//       public override Task<CanvasItemViewModel?> CreateNewAsync(ElementCreationContext c)
//       {   // the picker creates the card after a pick; nothing is created when the user closes it
//           launcher.Open(preferredKind);   // GiphyPickerLauncher from DI
//           return Task.FromResult<CanvasItemViewModel?>(null);
//       }
//       protected override CanvasItemViewModel Create(CanvasItem m, ElementServices s) => new GiphyMediaElementViewModel(this, m, s);
//   }
//   Gif          : Type = CanvasItemType.Gif (46),          DisplayName "GIF / Sticker", BadgeText "GIF",     ShowInSlider true
//   Sticker      : Type = CanvasItemType.Sticker (47),      DisplayName "Sticker",       ChromeMode => ElementChromeMode.Frameless
//   VideoSticker : Type = CanvasItemType.VideoSticker (48), DisplayName "Video sticker", BadgeText "VIDEO"
//
//   GiphyMediaElementViewModel : FileElementViewModel
//     - Core => GiphyElementCore.Load(TextContent, kind); ToPlainText()/ToMarkdown(title) delegate to the core
//       (B's "Copy with format" formatter gets the same output), AI context text = core.ToPlainText().
//     - HasSound / Attribution properties from the core; UsesSpecializedPreview => false so the popup shows the same
//       body (AnimatedMediaView) via the shared body template.
//     - Body DataTemplate keyed by GiphyMediaElementViewModel = the content of "GiphyMediaBodyTemplate".
//     - Popover/context actions: "React with a GIF" (every element, from GiphyPickerLauncher.ReactWithGifCommand) and
//       "Make a Sticker from This Image" on ImageElementViewModel (GiphyPickerLauncher.MakeStickerFromImageCommand).
