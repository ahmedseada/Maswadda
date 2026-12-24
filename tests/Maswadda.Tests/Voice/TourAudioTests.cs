using Maswadda.Ai.Idrak;
using Maswadda.Ai.Idrak.Extras;
using Maswadda.Ai.Idrak.Voice;
using Maswadda.App.Voice;
using Maswadda.Application.Voice;
using Xunit;

namespace Maswadda.Tests.Voice;

[Trait("Category", "Voice")]
public sealed class TourAudioTests
{
    // Idrak's codecs (AudioCodecs, the wav encoder, Resampler) behind the port the tour export uses.
    private static readonly IdrakPcmAudioCodec Codec = new();

    private static byte[] Tone(double seconds, int rate, short amplitude = 8000, int channels = 1, int bits = 16)
    {
        int frames = (int)(seconds * rate);
        var samples = new short[frames];
        for (int i = 0; i < frames; i++)
        {
            samples[i] = (short)(amplitude * Math.Sin(2 * Math.PI * 440 * i / rate));
        }

        if (channels == 1 && bits == 16)
        {
            return Codec.EncodeWav(new PcmAudio(samples, rate));
        }

        // Stereo float WAV (what some encoders write) to exercise the reader.
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        int dataBytes = frames * channels * 4;
        w.Write("RIFF"u8);
        w.Write(36 + dataBytes);
        w.Write("WAVE"u8);
        w.Write("fmt "u8);
        w.Write(16);
        w.Write((ushort)3);
        w.Write((ushort)channels);
        w.Write(rate);
        w.Write(rate * channels * 4);
        w.Write((ushort)(channels * 4));
        w.Write((ushort)32);
        w.Write("data"u8);
        w.Write(dataBytes);
        foreach (short s in samples)
        {
            for (int c = 0; c < channels; c++)
            {
                w.Write(s / 32767f);
            }
        }

        return ms.ToArray();
    }

    [Fact]
    public void IdrakCodec_RoundTripsWav_AndReadsStereoFloatAsMono()
    {
        PcmAudio mono = Codec.Decode(Tone(0.5, 16_000));
        Assert.Equal(16_000, mono.SampleRate);
        Assert.Equal(8_000, mono.Samples.Length);

        PcmAudio fromFloat = Codec.Decode(Tone(0.25, 22_050, channels: 2, bits: 32));
        Assert.Equal(22_050, fromFloat.SampleRate);
        Assert.Equal((int)(0.25 * 22_050), fromFloat.Samples.Length);
        Assert.InRange(fromFloat.Samples.Max(), 7_900, 8_100);

        Assert.Throws<InvalidDataException>(() => Codec.Decode([1, 2, 3, 4]));
    }

    [Fact]
    public void Stitch_JoinsClipsWithGaps_AndRecordsChapterTimes()
    {
        var clips = new[]
        {
            new TourAudioClip("Intro", Tone(1.0, 16_000), "Welcome. This is the intro."),
            new TourAudioClip("مقدمة", Tone(0.5, 16_000), "مرحبا بكم."),
            new TourAudioClip("Broken", [0, 1, 2], "never heard"),
            new TourAudioClip("Wrap-up", Tone(2.0, 8_000), "Thanks for listening.")
        };

        StitchedTourAudio stitched = TourAudioStitcher.Stitch(clips, Codec, TimeSpan.FromMilliseconds(500));

        Assert.Equal(16_000, stitched.Audio.SampleRate);
        Assert.Equal(3, stitched.Chapters.Count); // the unreadable clip is left out
        Assert.Equal(["Intro", "مقدمة", "Wrap-up"], stitched.Chapters.Select(c => c.Title));
        Assert.Equal(TimeSpan.Zero, stitched.Chapters[0].Start);
        Assert.Equal(1.0, stitched.Chapters[0].End.TotalSeconds, 3);
        Assert.Equal(1.5, stitched.Chapters[1].Start.TotalSeconds, 3); // 1 s clip + 0.5 s gap
        Assert.Equal(2.5, stitched.Chapters[2].Start.TotalSeconds, 3);
        Assert.Equal(4.5, stitched.Duration.TotalSeconds, 2);         // 8 kHz clip resampled to 16 kHz keeps its 2 s
        Assert.All(stitched.Audio.Samples.Skip(16_000).Take(8_000), s => Assert.Equal(0, s)); // the gap is silence
    }

    [Fact]
    public void ExportedWav_CarriesChapterCuePoints()
    {
        StitchedTourAudio stitched = TourAudioStitcher.Stitch(
        [
            new TourAudioClip("One", Tone(0.5, 16_000), "First."),
            new TourAudioClip("Two", Tone(0.5, 16_000), "Second.")
        ], Codec, TimeSpan.FromMilliseconds(250));

        byte[] wav = stitched.ToWavWithChapters(Codec);
        IReadOnlyList<WavCuePoint> cues = WavCues.Read(wav);

        Assert.Equal(2, cues.Count);
        Assert.Equal("One", cues[0].Label);
        Assert.Equal(0, cues[0].SampleOffset);
        Assert.Equal("Two", cues[1].Label);
        Assert.Equal(12_000, cues[1].SampleOffset); // 0.75 s × 16 kHz
        Assert.Equal(stitched.Audio.Samples.Length, Codec.Decode(wav).Samples.Length);   // Idrak reads past the cue chunks
    }

    [Fact]
    public void Id3ChapterTag_AndWebVttTracks()
    {
        StitchedTourAudio stitched = TourAudioStitcher.Stitch(
        [
            new TourAudioClip("Intro", Tone(1.0, 16_000), "Hello there. Second sentence here."),
            new TourAudioClip("الخاتمة", Tone(1.0, 16_000), "شكرا لكم.")
        ], Codec, TimeSpan.FromMilliseconds(500));

        byte[] tag = TourAudioStitcher.BuildId3ChapterTag("Pad tour", stitched.Chapters, TimeSpan.FromMilliseconds(66));
        Assert.Equal("ID3"u8.ToArray(), tag[..3]);
        Assert.Equal(4, tag[3]);
        IReadOnlyList<(string Title, TimeSpan Start, TimeSpan End)> chapters = TourAudioStitcher.ReadId3Chapters(tag);
        Assert.Equal(["Intro", "الخاتمة"], chapters.Select(c => c.Title));
        Assert.Equal(66, chapters[0].Start.TotalMilliseconds);
        Assert.Equal(1566, chapters[1].Start.TotalMilliseconds);

        string chaptersVtt = stitched.ToChaptersVtt(new IdrakSubtitleWriter());
        Assert.StartsWith("WEBVTT", chaptersVtt, StringComparison.Ordinal);
        Assert.Contains("00:00:01.500 --> 00:00:02.500\nالخاتمة", chaptersVtt, StringComparison.Ordinal);

        string subtitles = stitched.ToSubtitlesVtt(new IdrakSubtitleWriter());
        Assert.Contains("Hello there.", subtitles, StringComparison.Ordinal);
        Assert.Contains("Second sentence here.", subtitles, StringComparison.Ordinal);
        Assert.Contains("00:00:00.000 --> ", subtitles, StringComparison.Ordinal);
        Assert.Equal(3, subtitles.Split(" --> ").Length - 1);
        Assert.Contains("00:00:01.500 --> 00:00:02.500\nشكرا لكم.", subtitles, StringComparison.Ordinal);
    }

    [Fact]
    public void VitsVoice_IsPickedByLanguage_FromTheModelName()
    {
        var models = new[]
        {
            new DiscoveredIdrakModel("facebook/mms-tts-eng", "C:/m/eng", IdrakModelRole.SpeechVits, "VitsModel", false),
            new DiscoveredIdrakModel("facebook/mms-tts-ara", "C:/m/ara", IdrakModelRole.SpeechVits, "VitsModel", false),
            new DiscoveredIdrakModel("bakrianoo/arabic-legal-documents-ocr-1.0", "C:/m/ocr", IdrakModelRole.VisionLanguage, null, false)
        };

        Assert.Equal("C:/m/ara", IdrakVoiceModels.FindVitsModelFor(models, "ar")!.Path);
        Assert.Equal("C:/m/eng", IdrakVoiceModels.FindVitsModelFor(models, "en-US")!.Path);
        Assert.Null(IdrakVoiceModels.FindVitsModelFor(models, "fr"));
        Assert.Null(IdrakVoiceModels.FindVitsModelFor(models, null));
    }

    [Fact]
    public void CameraFraming_CentresTheCard_AndInterpolatesSmoothly()
    {
        var viewport = new System.Windows.Size(1200, 800);
        CameraView view = CameraAnimator.Frame(new System.Windows.Rect(1000, 500, 300, 200), viewport);
        Assert.InRange(view.Zoom, 0.45, 1.35);
        double centreX = (600 - view.PanX) / view.Zoom;
        Assert.Equal(1150, centreX, 3);

        var from = new CameraView(0, 0, 1.0);
        CameraView mid = CameraAnimator.Interpolate(from, view, viewport, 0.5);
        CameraView end = CameraAnimator.Interpolate(from, view, viewport, 1.0);
        Assert.Equal(view.PanX, end.PanX, 6);
        Assert.Equal(view.PanY, end.PanY, 6);
        Assert.InRange(mid.Zoom, Math.Min(1.0, view.Zoom), Math.Max(1.0, view.Zoom));
        Assert.Equal(0, CameraAnimator.EaseInOut(0));
        Assert.Equal(1, CameraAnimator.EaseInOut(1));
        Assert.Equal(0.5, CameraAnimator.EaseInOut(0.5), 6);
    }

    [Fact]
    public void VoicePhrases_MatchCaseAndArabicFormsInsensitively_PreferringTheLongestPhrase()
    {
        int started = 0, quizzed = 0, next = 0;
        var actions = new[]
        {
            new VoiceActionDescriptor("tour", "Play tour", "", "Tour", VoiceActionPlacement.VoiceCommand, ["start tour", "ابدأ الجولة"], null, () => started++, () => true),
            new VoiceActionDescriptor("quiz", "Quiz", "", "Study", VoiceActionPlacement.VoiceCommand, ["quiz me", "اختبرني"], null, () => quizzed++, () => true),
            new VoiceActionDescriptor("next", "Next", "", "Tour", VoiceActionPlacement.VoiceCommand, ["next"], null, () => next++, () => true),
            new VoiceActionDescriptor("menu", "Menu only", "", "Tour", VoiceActionPlacement.CardMenu, ["hidden phrase"], null, () => { }, () => true)
        };

        Assert.Equal("tour", VoiceExperienceActions.MatchPhrase(actions, "Start tour!")?.Id);
        Assert.Equal("tour", VoiceExperienceActions.MatchPhrase(actions, "ابدا الجوله")?.Id);
        Assert.Equal("quiz", VoiceExperienceActions.MatchPhrase(actions, "please quiz me")?.Id);
        Assert.Equal("next", VoiceExperienceActions.MatchPhrase(actions, "Next.")?.Id);
        Assert.Null(VoiceExperienceActions.MatchPhrase(actions, "hidden phrase"));
        Assert.Null(VoiceExperienceActions.MatchPhrase(actions, "what's next week"));
        Assert.Null(VoiceExperienceActions.MatchPhrase(actions, ""));
    }
}
