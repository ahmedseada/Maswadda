using System.Globalization;
using System.Text;
using Maswadda.Application.Ports;

namespace Maswadda.Application.Voice;

/// <summary>One narrated card's audio for the exported tour.</summary>
/// <param name="Title">The chapter name (the card title).</param>
/// <param name="Wav">The synthesized WAV bytes.</param>
/// <param name="SpokenText">What was said, for the subtitles.</param>
public sealed record TourAudioClip(string Title, byte[] Wav, string SpokenText);

/// <summary>A chapter of the exported tour: one card.</summary>
public sealed record TourChapter(int Index, string Title, TimeSpan Start, TimeSpan End, string SpokenText);

/// <summary>The whole tour as one audio track with its chapters.</summary>
public sealed record StitchedTourAudio(PcmAudio Audio, IReadOnlyList<TourChapter> Chapters)
{
    public TimeSpan Duration => Audio.Duration;

    /// <summary>A WAV file (written by Idrak's encoder through <paramref name="codec"/>) whose cue points mark the chapters.</summary>
    public byte[] ToWavWithChapters(IPcmAudioCodecPort codec)
    {
        ArgumentNullException.ThrowIfNull(codec);
        return WavCues.Append(codec.EncodeWav(Audio),
            Chapters.Select(c => new WavCuePoint((int)Math.Round(c.Start.TotalSeconds * Audio.SampleRate), c.Title)).ToList());
    }

    /// <summary>WebVTT chapter track (one cue per card title).</summary>
    public string ToChaptersVtt() => TourAudioStitcher.BuildChaptersVtt(Chapters);

    /// <summary>WebVTT subtitles: each chapter's sentences spread over its duration.</summary>
    public string ToSubtitlesVtt() => TourAudioStitcher.BuildSubtitlesVtt(Chapters);
}

/// <summary>
/// Stitches the narrated tour's per-card clips into one track with a short pause between cards and records where each
/// card starts (S-B7 export): WAV with cue-point chapters, MP3 with ID3v2 CHAP/CTOC chapters, WebVTT chapters and
/// subtitles.
/// </summary>
public static class TourAudioStitcher
{
    /// <summary>The pause between two cards.</summary>
    public static readonly TimeSpan DefaultGap = TimeSpan.FromMilliseconds(600);

    /// <summary>
    /// Joins <paramref name="clips"/> in order, decoded and resampled by Idrak's codecs (<paramref name="codec"/>). Clips at
    /// another sample rate are resampled to the first clip's rate (or <paramref name="sampleRate"/>); unreadable clips are
    /// skipped.
    /// </summary>
    public static StitchedTourAudio Stitch(IReadOnlyList<TourAudioClip> clips, IPcmAudioCodecPort codec, TimeSpan? gap = null, int? sampleRate = null)
    {
        ArgumentNullException.ThrowIfNull(clips);
        ArgumentNullException.ThrowIfNull(codec);
        TimeSpan pause = gap ?? DefaultGap;

        var decoded = new List<(TourAudioClip Clip, PcmAudio Audio)>(clips.Count);
        foreach (TourAudioClip clip in clips)
        {
            try
            {
                decoded.Add((clip, codec.Decode(clip.Wav)));
            }
            catch (InvalidDataException)
            {
                // A clip that failed to synthesize correctly is left out; the chapters stay consistent with the audio.
            }
        }

        int rate = sampleRate ?? (decoded.Count > 0 ? decoded[0].Audio.SampleRate : 16_000);
        int gapSamples = (int)Math.Round(pause.TotalSeconds * rate);
        var samples = new List<short>();
        var chapters = new List<TourChapter>(decoded.Count);
        for (int i = 0; i < decoded.Count; i++)
        {
            PcmAudio audio = codec.Resample(decoded[i].Audio, rate);
            if (i > 0 && gapSamples > 0)
            {
                samples.AddRange(new short[gapSamples]);
            }

            TimeSpan start = TimeSpan.FromSeconds(samples.Count / (double)rate);
            samples.AddRange(audio.Samples);
            TimeSpan end = TimeSpan.FromSeconds(samples.Count / (double)rate);
            chapters.Add(new TourChapter(chapters.Count, decoded[i].Clip.Title, start, end, decoded[i].Clip.SpokenText));
        }

        return new StitchedTourAudio(new PcmAudio([.. samples], rate), chapters);
    }

    /// <summary>WebVTT chapter cues: "Chapter n: title" from each start to its end.</summary>
    public static string BuildChaptersVtt(IReadOnlyList<TourChapter> chapters)
    {
        ArgumentNullException.ThrowIfNull(chapters);
        var sb = new StringBuilder("WEBVTT\n\n");
        foreach (TourChapter chapter in chapters)
        {
            sb.Append(chapter.Index + 1).Append('\n')
                .Append(Timestamp(chapter.Start)).Append(" --> ").Append(Timestamp(chapter.End)).Append('\n')
                .Append(OneLine(chapter.Title)).Append("\n\n");
        }

        return sb.ToString();
    }

    /// <summary>WebVTT subtitles: each chapter's sentences, timed in proportion to their length within the chapter.</summary>
    public static string BuildSubtitlesVtt(IReadOnlyList<TourChapter> chapters)
    {
        ArgumentNullException.ThrowIfNull(chapters);
        var sb = new StringBuilder("WEBVTT\n\n");
        foreach (TourChapter chapter in chapters)
        {
            List<string> sentences = SplitSentences(chapter.SpokenText);
            if (sentences.Count == 0)
            {
                continue;
            }

            double total = sentences.Sum(s => (double)s.Length);
            double cursor = chapter.Start.TotalSeconds;
            double span = Math.Max(0, (chapter.End - chapter.Start).TotalSeconds);
            foreach (string sentence in sentences)
            {
                double length = total <= 0 ? span / sentences.Count : span * sentence.Length / total;
                sb.Append(Timestamp(TimeSpan.FromSeconds(cursor))).Append(" --> ")
                    .Append(Timestamp(TimeSpan.FromSeconds(cursor + length))).Append('\n')
                    .Append(sentence).Append("\n\n");
                cursor += length;
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// An ID3v2.4 tag (TIT2 title, CTOC table of contents, one CHAP frame with a TIT2 per chapter) to put in front of an MP3
    /// stream so players show the tour's chapters. <paramref name="offset"/> shifts every chapter (the MP3 encoder's delay).
    /// </summary>
    public static byte[] BuildId3ChapterTag(string title, IReadOnlyList<TourChapter> chapters, TimeSpan? offset = null)
    {
        ArgumentNullException.ThrowIfNull(chapters);
        double shift = (offset ?? TimeSpan.Zero).TotalMilliseconds;
        using var frames = new MemoryStream();

        WriteFrame(frames, "TIT2", TextFrameBody(title));

        // CTOC: element id, flags (top-level | ordered), entry count, child ids.
        using (var toc = new MemoryStream())
        {
            WriteNullTerminated(toc, "toc");
            toc.WriteByte(0x03);
            toc.WriteByte((byte)Math.Min(255, chapters.Count));
            foreach (TourChapter chapter in chapters.Take(255))
            {
                WriteNullTerminated(toc, ChapterId(chapter));
            }

            WriteFrame(frames, "CTOC", toc.ToArray());
        }

        foreach (TourChapter chapter in chapters.Take(255))
        {
            using var chap = new MemoryStream();
            WriteNullTerminated(chap, ChapterId(chapter));
            WriteUInt32BigEndian(chap, (uint)Math.Max(0, Math.Round(chapter.Start.TotalMilliseconds + shift)));
            WriteUInt32BigEndian(chap, (uint)Math.Max(0, Math.Round(chapter.End.TotalMilliseconds + shift)));
            WriteUInt32BigEndian(chap, uint.MaxValue); // start byte offset: unused
            WriteUInt32BigEndian(chap, uint.MaxValue); // end byte offset: unused
            WriteFrame(chap, "TIT2", TextFrameBody(chapter.Title));
            WriteFrame(frames, "CHAP", chap.ToArray());
        }

        byte[] body = frames.ToArray();
        var tag = new byte[10 + body.Length];
        "ID3"u8.CopyTo(tag);
        tag[3] = 4; // v2.4
        tag[4] = 0;
        tag[5] = 0; // flags
        WriteSyncSafe(tag.AsSpan(6, 4), body.Length);
        body.CopyTo(tag, 10);
        return tag;
    }

    /// <summary>Reads back the chapter titles and start times of a tag written by <see cref="BuildId3ChapterTag"/> (for tests and diagnostics).</summary>
    public static IReadOnlyList<(string Title, TimeSpan Start, TimeSpan End)> ReadId3Chapters(byte[] tag)
    {
        ArgumentNullException.ThrowIfNull(tag);
        var result = new List<(string, TimeSpan, TimeSpan)>();
        if (tag.Length < 10 || !tag.AsSpan(0, 3).SequenceEqual("ID3"u8))
        {
            return result;
        }

        int size = ReadSyncSafe(tag.AsSpan(6, 4));
        int pos = 10;
        int end = Math.Min(tag.Length, 10 + size);
        while (pos + 10 <= end)
        {
            string id = Encoding.ASCII.GetString(tag, pos, 4);
            int frameSize = ReadSyncSafe(tag.AsSpan(pos + 4, 4));
            int bodyStart = pos + 10;
            if (id == "CHAP")
            {
                int p = Array.IndexOf(tag, (byte)0, bodyStart) + 1;
                uint startMs = ReadUInt32BigEndian(tag, p);
                uint endMs = ReadUInt32BigEndian(tag, p + 4);
                int sub = p + 16;
                string chapterTitle = string.Empty;
                if (sub + 10 <= bodyStart + frameSize && Encoding.ASCII.GetString(tag, sub, 4) == "TIT2")
                {
                    int subSize = ReadSyncSafe(tag.AsSpan(sub + 4, 4));
                    chapterTitle = Encoding.UTF8.GetString(tag, sub + 11, subSize - 1).TrimEnd('\0');
                }

                result.Add((chapterTitle, TimeSpan.FromMilliseconds(startMs), TimeSpan.FromMilliseconds(endMs)));
            }

            pos = bodyStart + frameSize;
        }

        return result;
    }

    /// <summary>Splits text into sentences on . ! ? ؟ and line breaks.</summary>
    public static List<string> SplitSentences(string? text)
    {
        var sentences = new List<string>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return sentences;
        }

        var current = new StringBuilder();
        foreach (char ch in text)
        {
            current.Append(ch);
            if (ch is '.' or '!' or '?' or '؟' or '\n')
            {
                AddSentence(sentences, current);
            }
        }

        AddSentence(sentences, current);
        return sentences;
    }

    public static string Timestamp(TimeSpan time)
    {
        long ms = (long)Math.Round(Math.Max(0, time.TotalMilliseconds));
        return string.Create(CultureInfo.InvariantCulture, $"{ms / 3_600_000:00}:{ms / 60_000 % 60:00}:{ms / 1000 % 60:00}.{ms % 1000:000}");
    }

    private static void AddSentence(List<string> sentences, StringBuilder current)
    {
        string s = OneLine(current.ToString());
        if (s.Length > 0 && s.Any(char.IsLetterOrDigit))
        {
            sentences.Add(s);
        }

        current.Clear();
    }

    private static string OneLine(string text) => string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim();

    private static string ChapterId(TourChapter chapter) => $"ch{chapter.Index + 1}";

    private static byte[] TextFrameBody(string text)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(text ?? string.Empty);
        var body = new byte[utf8.Length + 1];
        body[0] = 3; // UTF-8
        utf8.CopyTo(body, 1);
        return body;
    }

    private static void WriteFrame(Stream stream, string id, byte[] body)
    {
        stream.Write(Encoding.ASCII.GetBytes(id));
        Span<byte> size = stackalloc byte[4];
        WriteSyncSafe(size, body.Length);
        stream.Write(size);
        stream.WriteByte(0);
        stream.WriteByte(0);
        stream.Write(body);
    }

    private static void WriteNullTerminated(Stream stream, string text)
    {
        stream.Write(Encoding.ASCII.GetBytes(text));
        stream.WriteByte(0);
    }

    private static void WriteUInt32BigEndian(Stream stream, uint value)
    {
        stream.WriteByte((byte)(value >> 24));
        stream.WriteByte((byte)(value >> 16));
        stream.WriteByte((byte)(value >> 8));
        stream.WriteByte((byte)value);
    }

    private static uint ReadUInt32BigEndian(byte[] data, int offset) =>
        (uint)((data[offset] << 24) | (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3]);

    private static void WriteSyncSafe(Span<byte> target, int value)
    {
        target[0] = (byte)((value >> 21) & 0x7F);
        target[1] = (byte)((value >> 14) & 0x7F);
        target[2] = (byte)((value >> 7) & 0x7F);
        target[3] = (byte)(value & 0x7F);
    }

    private static int ReadSyncSafe(ReadOnlySpan<byte> source) =>
        (source[0] << 21) | (source[1] << 14) | (source[2] << 7) | source[3];
}
