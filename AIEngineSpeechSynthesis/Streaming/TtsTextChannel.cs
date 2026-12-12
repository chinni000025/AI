using AIEngineConnectivity.Synthesis;
using System.Threading.Channels;

namespace AIEngineSpeechSynthesis.Streaming
{
    public class TtsTextChannel
    {
        private readonly Channel<TtsTextChunk> _channel;
        public TtsTextChannel(int capacity)
        {
            _channel = Channel.CreateBounded<TtsTextChunk>(new BoundedChannelOptions(capacity)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = true,
                AllowSynchronousContinuations = false
            });
        }

        public ChannelReader<TtsTextChunk> Reader => _channel.Reader;
        public ChannelWriter<TtsTextChunk> Writer => _channel.Writer;

        public async Task<bool> TryComplete(Exception? exception = null) => _channel.Writer.TryComplete(exception);
    }
}
