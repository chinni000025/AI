using AIEngineConnectivity.Constants;
using AIEngineConnectivity.DTOs;
using AIEngineConnectivity.EngineCore;
using AIEngineConnectivity.Services;
using AIEngineCore.Providers;

namespace AIEngineCore.Services
{
#nullable disable
    public class OpenRouter_Router : IAIEngineRouter
    {
        private IAIProvider _AIProvider;

        public OpenRouter_Router(OpenRouterProvider openRouterProvider)
        {
            _AIProvider = openRouterProvider;
        }

        public string AIProviderType => EngineModelProviders.OpenRouter;

        public IAsyncEnumerable<string> GenerateAIResponseStreamAsync(AIRequest aIRequest, CancellationToken cancellation)
        {
            return _AIProvider.GenerateStreamAsync(aIRequest, cancellation);
        }
    }
}
