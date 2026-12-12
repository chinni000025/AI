namespace AIEngineConnectivity.Synthesis
{
    public interface ITtsEngine
    {
        Task EnsureInitializedAsync(CancellationToken cancellationToken = default);
        Task ProcessTextAsync(string text, Action<ReadOnlyMemory<float>> onAudioProduced,
            string? voiceId = null, CancellationToken cancellationToken = default);
    }
}