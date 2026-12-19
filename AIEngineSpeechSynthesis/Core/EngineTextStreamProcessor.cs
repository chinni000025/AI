using AIEngineConnectivity.Synthesis;
using AIEngineSpeechSynthesis.Streaming;
using System.Threading.Channels;

namespace AIEngineSpeechSynthesis.Core;

public sealed class EngineTextStreamProcessor(ITtsEngine ttsEngine)
{
    public async Task ConsumeAsync(ChannelReader<TtsTextChunk> reader, TtsAudioChannel ttsAudioChannel,
        string? VoiceId = null, CancellationToken cancellationToken = default)
    {
        try
        {
            await foreach (var chunk in reader.ReadAllAsync(cancellationToken))
            {
                if (string.IsNullOrWhiteSpace(chunk.Text))
                    continue;
                if (!await ttsAudioChannel.WaitToWriteAsync(cancellationToken))
                    break;

                var sampleRate = ttsEngine is PiperTtsEngine piper ? piper.OutputSampleRate : PiperTtsEngine.SampleRate;
                await ttsEngine.ProcessTextAsync(chunk.Text,
                    samples => ttsAudioChannel.
                    TryWriteFromSynthesisCallback(chunk.TurnId, samples, sampleRate),
                    VoiceId, cancellationToken);
            }
            ttsAudioChannel.TryComplete();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            ttsAudioChannel.TryComplete();
            throw;
        }
        catch (Exception ex)
        {
            ttsAudioChannel.TryComplete(ex);
            throw;
        }
    }
}