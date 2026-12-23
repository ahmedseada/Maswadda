using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Maswadda.Application.Ports;

namespace Maswadda.Application.Services.Voice;

/// <summary>Adapters from a voice session to the streams older features consume.</summary>
public static class VoiceSessionStreams
{
    /// <summary>
    /// L2.14 live dictation → cards on the shared pipeline: the live preview as tentative text, and one ended segment per
    /// transcribed phrase. Completes when the session ends.
    /// </summary>
    public static async IAsyncEnumerable<LiveDictationUpdate> ToLiveDictationUpdates(
        IVoiceSession session,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var channel = Channel.CreateUnbounded<LiveDictationUpdate>(new UnboundedChannelOptions { SingleReader = true });
        var gate = new Lock();
        int lastPhrase = 0;

        void Write(VoicePhrase phrase)
        {
            lock (gate)
            {
                if (phrase.Index <= lastPhrase)
                {
                    return;
                }

                lastPhrase = phrase.Index;
                channel.Writer.TryWrite(new LiveDictationUpdate(phrase.Text, string.Empty, true, phrase.Text, phrase.StartSeconds, phrase.EndSeconds));
            }
        }

        void OnUpdated(VoiceSessionUpdate update)
        {
            if (update.Kind == VoiceUpdateKind.Phrase && update.Phrase is { } phrase)
            {
                Write(phrase);
            }
            else if (update.Kind == VoiceUpdateKind.Partial && !string.IsNullOrWhiteSpace(update.Text))
            {
                channel.Writer.TryWrite(new LiveDictationUpdate(string.Empty, update.Text, false, null, 0, 0));
            }
        }

        session.Updated += OnUpdated;
        try
        {
            foreach (VoicePhrase earlier in session.Phrases)
            {
                Write(earlier); // phrases transcribed before this reader subscribed
            }

            _ = session.Completion.ContinueWith(_ => channel.Writer.TryComplete(), TaskScheduler.Default);
            await foreach (LiveDictationUpdate update in channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                yield return update;
            }
        }
        finally
        {
            session.Updated -= OnUpdated;
        }
    }
}
