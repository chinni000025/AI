namespace AIEngineConnectivity.Synthesis
{
    public sealed record TtsSessionOptions(Guid TurnId, string? VoiceId = null, int TargetSampleRate = 48_000);

    public interface IStreamingTtsSession : IAsyncDisposable
    {
        Guid TurnId { get; }
        IAsyncEnumerable<TtsAudioChunk> SynthesizeAsync(IAsyncEnumerable<string> llmTextStream, CancellationToken cancellation = default);
        void Cancel();
    }

    public interface IStreamingTtsSessionFactory
    {
        ValueTask<IStreamingTtsSession> CreateAsync(TtsSessionOptions options, CancellationToken cancellation = default);
    }
}