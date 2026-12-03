using AIEngineConnectivity.Constants;
using AIEngineConnectivity.DTOs;
using AIEngineConnectivity.EngineCore;
using AIEngineConnectivity.Services;
using AIEngineCore.Providers;

namespace AIEngineCore.Services
{
#nullable disable
    public class CohereRouter : IAIEngineRouter
    {
        private IAIProvider _AIProvider;

        public CohereRouter(CohereProvider cohereProvider)
        {
            _AIProvider = cohereProvider;
        }
        public string AIProviderType => EngineModelProviders.Cohere;

        public IAsyncEnumerable<string> GenerateAIResponseStreamAsync(AIRequest aIRequest, CancellationToken cancellation)
        {
            return _AIProvider.GenerateStreamAsync(aIRequest, cancellation);
        }
    }
}
