using AIEngineConnectivity.DTOs;

namespace AIEngineConnectivity.EngineCore
{
    public interface IAIEngineRouter
    {
        public string AIProviderType { get; }
        public IAsyncEnumerable<string> GenerateAIResponseStreamAsync(AIRequest aIRequest, CancellationToken cancellation);
    }
}
