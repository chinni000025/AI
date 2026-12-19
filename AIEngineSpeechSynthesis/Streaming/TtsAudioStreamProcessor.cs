using AIEngineConnectivity.Synthesis;
using System.Buffers;
using System.Threading.Channels;

namespace AIEngineSpeechSynthesis.Audio;

public sealed class TtsAudioStreamProcessor
{
    private readonly AudioUpsampler24To48 _upsampler24To48;
    private float _prevSample16;
    private bool _hasPrevSample16;

    public TtsAudioStreamProcessor(AudioUpsampler24To48 upsampler)
    {
        _upsampler24To48 = upsampler;
    }

    public async Task ProcessAsync(ChannelReader<TtsAudioChunk> reader, ChannelWriter<TtsAudioChunk> output,
        int targetSampleRate = 48_000, CancellationToken cancellationToken = default)
    {
        try
        {
            Guid? lastTurnId = null;
            int lastInputRate = 0;

            await foreach (var chunk in reader.ReadAllAsync(cancellationToken))
            {
                if (lastTurnId.HasValue && (lastTurnId.Value != chunk.TurnId || lastInputRate != chunk.SampleRate))
                {
                    await FlushTailAsync(lastTurnId.Value, lastInputRate, output, targetSampleRate, cancellationToken);
                }

                var input = chunk.Samples.Span;
                if (input.IsEmpty)
                    continue;

                if (chunk.SampleRate == targetSampleRate)
                {
                    await output.WriteAsync(new TtsAudioChunk(chunk.TurnId, input.ToArray(), targetSampleRate), cancellationToken);
                }
                else if (chunk.SampleRate == 16_000 && targetSampleRate == 48_000)
                {
                    // Exact 3x linear upsample for 16kHz Piper -> 48kHz WebRTC Opus
                    int requiredLength = input.Length * 3;
                    float[] rented = ArrayPool<float>.Shared.Rent(requiredLength);
                    try
                    {
                        int written = Upsample16To48(input, rented.AsSpan(0, requiredLength));
                        if (written > 0)
                        {
                            var outputSamples = new float[written];
                            rented.AsSpan(0, written).CopyTo(outputSamples);
                            await output.WriteAsync(new TtsAudioChunk(chunk.TurnId, outputSamples, targetSampleRate), cancellationToken);
                        }
                    }
                    finally
                    {
                        ArrayPool<float>.Shared.Return(rented);
                    }
                }
                else if (chunk.SampleRate == 24_000 && targetSampleRate == 48_000)
                {
                    int requiredLength = input.Length * 2;
                    float[] rented = ArrayPool<float>.Shared.Rent(requiredLength);
                    try
                    {
                        int written = _upsampler24To48.Process(input, rented.AsSpan(0, requiredLength));
                        if (written > 0)
                        {
                            var outputSamples = new float[written];
                            rented.AsSpan(0, written).CopyTo(outputSamples);
                            await output.WriteAsync(new TtsAudioChunk(chunk.TurnId, outputSamples, targetSampleRate), cancellationToken);
                        }
                    }
                    finally
                    {
                        ArrayPool<float>.Shared.Return(rented);
                    }
                }
                else
                {
                    var resampled = ResampleLinear(input, chunk.SampleRate, targetSampleRate);
                    if (resampled.Length > 0)
                    {
                        await output.WriteAsync(new TtsAudioChunk(chunk.TurnId, resampled, targetSampleRate), cancellationToken);
                    }
                }

                lastTurnId = chunk.TurnId;
                lastInputRate = chunk.SampleRate;
            }

            if (lastTurnId.HasValue)
            {
                await FlushTailAsync(lastTurnId.Value, lastInputRate, output, targetSampleRate, cancellationToken);
            }

            output.TryComplete();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            ResetState();
            output.TryComplete();
            throw;
        }
        catch (Exception ex)
        {
            ResetState();
            output.TryComplete(ex);
            throw;
        }
    }

    private int Upsample16To48(ReadOnlySpan<float> input, Span<float> output)
    {
        int outIdx = 0;
        if (_hasPrevSample16)
        {
            float p = _prevSample16;
            float c = input[0];
            output[outIdx++] = (2f * p + c) / 3f;
            output[outIdx++] = (p + 2f * c) / 3f;
        }

        output[outIdx++] = input[0];

        for (int i = 1; i < input.Length; i++)
        {
            float p = input[i - 1];
            float c = input[i];
            output[outIdx++] = (2f * p + c) / 3f;
            output[outIdx++] = (p + 2f * c) / 3f;
            output[outIdx++] = c;
        }

        _prevSample16 = input[^1];
        _hasPrevSample16 = true;
        return outIdx;
    }

    private static float[] ResampleLinear(ReadOnlySpan<float> input, int inputRate, int outputRate)
    {
        double ratio = (double)outputRate / inputRate;
        int outLength = (int)Math.Floor(input.Length * ratio);
        if (outLength <= 0)
            return [];

        var output = new float[outLength];
        for (int i = 0; i < outLength; i++)
        {
            double srcPos = i / ratio;
            int idx0 = (int)srcPos;
            int idx1 = Math.Min(idx0 + 1, input.Length - 1);
            float frac = (float)(srcPos - idx0);
            output[i] = input[idx0] + (input[idx1] - input[idx0]) * frac;
        }
        return output;
    }

    private async Task FlushTailAsync(Guid turnId, int inputRate, ChannelWriter<TtsAudioChunk> output,
        int targetSampleRate, CancellationToken cancellationToken)
    {
        if (inputRate == 16_000 && targetSampleRate == 48_000 && _hasPrevSample16)
        {
            var tail = new[] { _prevSample16, _prevSample16 };
            _prevSample16 = 0;
            _hasPrevSample16 = false;
            await output.WriteAsync(new TtsAudioChunk(turnId, tail, targetSampleRate), cancellationToken);
        }
        else if (inputRate == 24_000 && targetSampleRate == 48_000)
        {
            Span<float> finalBuf = stackalloc float[1];
            int finalWritten = _upsampler24To48.Complete(finalBuf);
            if (finalWritten > 0)
            {
                await output.WriteAsync(new TtsAudioChunk(turnId, finalBuf[..finalWritten].ToArray(), targetSampleRate), cancellationToken);
            }
        }
        else
        {
            ResetState();
        }
    }

    private void ResetState()
    {
        _upsampler24To48.Reset();
        _prevSample16 = 0;
        _hasPrevSample16 = false;
    }
}
