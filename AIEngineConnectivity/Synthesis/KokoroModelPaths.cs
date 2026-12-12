namespace AIEngineConnectivity.Synthesis
{
    public sealed record KokoroModelPaths(string ModelPath, string VoicePath);
    public sealed record TtsTextChunk(Guid TurnId, string Text);
    public sealed record TtsAudioChunk(Guid TurnId, ReadOnlyMemory<float> Samples, int SampleRate);
}
