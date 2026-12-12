using AIEngineConnectivity.Synthesis;
using AIEngineSpeechSynthesis.Core;
using System.Buffers;
using System.Threading.Channels;

namespace AIEngineSpeechSynthesis.Audio;

public sealed class TtsAudioStreamProcessor
{
    private readonly KokoroUpsampler24To48 _upsampler;

    public TtsAudioStreamProcessor(KokoroUpsampler24To48 upsampler)
    {
        _upsampler = upsampler;
    }

    public async Task ProcessAsync(ChannelReader<TtsAudioChunk> reader, ChannelWriter<TtsAudioChunk> output,
        int targetSampleRate = 48_000, CancellationToken cancellationToken = default)
    {
        try
        {
            Guid? lastTurnId = null;

            await foreach (var chunk in reader.ReadAllAsync(cancellationToken))
            {
                if (chunk.SampleRate != KokoroTtsEngine.SampleRate)
                {
                    throw new InvalidOperationException(
                        $"Expected {KokoroTtsEngine.SampleRate} Hz, received {chunk.SampleRate} Hz.");
                }

                // Flush and reset upsampler cleanly if turn changes
                if (lastTurnId.HasValue && lastTurnId.Value != chunk.TurnId)
                {
                    await FlushTailAsync(lastTurnId.Value, output, targetSampleRate, cancellationToken);
                }

                var input = chunk.Samples.Span;
                int requiredLength = input.Length * 2;
                float[] rented = ArrayPool<float>.Shared.Rent(requiredLength);
                try
                {
                    int written = _upsampler.Process(input, rented.AsSpan(0, requiredLength));
                    if (written > 0)
                    {
                        var outputSamples = new float[written];
                        rented.AsSpan(0, written).CopyTo(outputSamples);

                        await output.WriteAsync(
                            new TtsAudioChunk(chunk.TurnId, outputSamples, targetSampleRate),
                            cancellationToken);
                    }
                }
                finally
                {
                    ArrayPool<float>.Shared.Return(rented);
                }

                lastTurnId = chunk.TurnId;
            }

            if (lastTurnId.HasValue)
            {
                await FlushTailAsync(lastTurnId.Value, output, targetSampleRate, cancellationToken);
            }

            output.TryComplete();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _upsampler.Reset();
            output.TryComplete();
            throw;
        }
        catch (Exception ex)
        {
            _upsampler.Reset();
            output.TryComplete(ex);
            throw;
        }
    }

    private async Task FlushTailAsync(Guid turnId, ChannelWriter<TtsAudioChunk> output,
        int targetSampleRate, CancellationToken cancellationToken)
    {
        Span<float> finalBuf = stackalloc float[1];
        int finalWritten = _upsampler.Complete(finalBuf);
        if (finalWritten > 0)
        {
            await output.WriteAsync(
                new TtsAudioChunk(turnId, finalBuf[..finalWritten].ToArray(), targetSampleRate),
                cancellationToken);
        }
    }
}