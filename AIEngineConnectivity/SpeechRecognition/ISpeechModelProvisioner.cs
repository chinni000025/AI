namespace AIEngineConnectivity.SpeechRecognition
{
    public sealed record StreamingModelPaths(string EncoderPath, string DecoderPath, string JoinerPath, string TokensPath);

    public interface ISpeechModelProvisioner
    {
        Task<StreamingModelPaths> InitializeAsync(CancellationToken cancellationToken = default);
    }
}
