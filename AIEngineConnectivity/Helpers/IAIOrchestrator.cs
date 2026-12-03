using AIEngineConnectivity.DTOs;

namespace AIEngineConnectivity.Helpers
{
    public interface IAIOrchestrator
    {
        public IAsyncEnumerable<string> ChatAsync(AIRequest aiRequest, CancellationToken cancellation);
    }
}