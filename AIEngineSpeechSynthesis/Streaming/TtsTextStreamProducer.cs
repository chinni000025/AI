namespace AIEngineSpeechSynthesis.Streaming;
#nullable disable
public sealed class TtsTextStreamProducer(TtsMarkdownCleaner markDownCleaner)
{
    public async Task ProduceAsync(IAsyncEnumerable<string> stream, Guid turnId, TtsTextChannel ttsTextChannel,
        int maxLength = 240, CancellationToken cancellation = default)
    {
        var segmenter = new TtsClauseSegmenter(turnId, markDownCleaner, maxLength);
        try
        {
            await foreach (var token in stream.WithCancellation(cancellation))
            {
                var chunks = segmenter.Append(token);
                foreach (var chunk in chunks)
                {
                    await ttsTextChannel.Writer.WriteAsync(chunk, cancellation);
                }
            }

            foreach (var chunk in segmenter.Complete())
            {
                await ttsTextChannel.Writer.WriteAsync(chunk, cancellation);
            }
            ttsTextChannel.TryComplete();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            ttsTextChannel.TryComplete();
            throw;
        }
        catch (Exception ex)
        {
            ttsTextChannel.TryComplete(ex);
            throw;
        }
    }
}