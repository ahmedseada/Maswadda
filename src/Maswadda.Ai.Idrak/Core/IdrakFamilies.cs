using Idrak.Audio.Abstractions;
using Idrak.Audio.Plugins;
using Idrak.Models.Abstractions;
using Idrak.Text.Plugins;
using Idrak.Vision.Abstractions;
using Idrak.Vision.Plugins;
using Idrak.Vision.Plugins.Crnn;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// The model families Maswadda hands to Idrak's loaders: the ones Idrak's plug-in packages bring, all of them. Idrak
/// registers none by itself; it matches a checkpoint's architecture against these.
/// </summary>
public static class IdrakFamilies
{
    /// <summary>The text families (decoders, encoders, GGUF mappings) and the vision-language families built on them.</summary>
    public static IFamilyProvider Text { get; } = BuiltInAudioFamilies.With(BuiltInVisionFamilies.All);

    /// <summary>The speech recognition families.</summary>
    public static IReadOnlyList<ISpeechFamily> Speech => BuiltInAudioFamilies.Speech;

    /// <summary>The text-to-speech families.</summary>
    public static IReadOnlyList<ISpeechSynthesisFamily> Synthesis => BuiltInAudioFamilies.Synthesis;

    /// <summary>The image model families.</summary>
    public static IReadOnlyList<IImageModelFamily> Images { get; } = [new CrnnFamily()];

    /// <summary>The fill-in-the-middle formats of the coder families.</summary>
    public static IReadOnlyList<global::Idrak.Abstraction.Generation.IFillInMiddleFormat> FillInMiddle => BuiltInFamilies.All.FillInMiddleFormats;
}
