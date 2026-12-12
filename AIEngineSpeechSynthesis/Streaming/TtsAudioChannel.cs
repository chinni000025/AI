using AIEngineConnectivity.Synthesis;
using System.Threading.Channels;

namespace AIEngineSpeechSynthesis.Streaming;

public sealed class TtsAudioChannel
{
    private readonly Channel<TtsAudioChunk> _channel;

    public TtsAudioChannel(int capacity)
    {
        _channel = Channel.CreateBounded<TtsAudioChunk>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = true,
            AllowSynchronousContinuations = false
        });
    }

    public ChannelReader<TtsAudioChunk> Reader => _channel.Reader;
    public ChannelWriter<TtsAudioChunk> Writer => _channel.Writer;

    public bool TryComplete(Exception? exception = null) => _channel.Writer.TryComplete(exception);

    public ValueTask<bool> WaitToWriteAsync(CancellationToken cancellationToken) =>
        _channel.Writer.WaitToWriteAsync(cancellationToken);

    public bool TryWriteFromSynthesisCallback(Guid turnId, ReadOnlyMemory<float> samples, int sampleRate)
    {
        if (samples.IsEmpty)
            return true;

        var ownedSamples = samples.ToArray();
        var chunk = new TtsAudioChunk(turnId, ownedSamples, sampleRate);
        return _channel.Writer.TryWrite(chunk);
    }
}