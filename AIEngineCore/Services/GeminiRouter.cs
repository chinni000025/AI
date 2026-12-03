using AIEngineConnectivity.Constants;
using AIEngineConnectivity.DTOs;
using AIEngineConnectivity.EngineCore;
using AIEngineConnectivity.Services;
using AIEngineCore.Providers;

namespace AIEngineCore.Services
{
#nullable disable
    public class GeminiRouter : IAIEngineRouter
    {
        private IAIProvider _AIProvider;

        public GeminiRouter(GeminiProvider geminiProvider)
        {
            _AIProvider = geminiProvider;
        }
        public string AIProviderType => EngineModelProviders.Gemini;

        public IAsyncEnumerable<string> GenerateAIResponseStreamAsync(AIRequest aIRequest, CancellationToken cancellation)
        {
            return _AIProvider.GenerateStreamAsync(aIRequest, cancellation);
        }
    }
}
