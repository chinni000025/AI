using AIEngineConnectivity.Constants;
using AIEngineConnectivity.DTOs;
using AIEngineConnectivity.EngineCore;
using AIEngineConnectivity.Services;
using AIEngineCore.Providers;

namespace AIEngineCore.Services
{
#nullable disable

    public class GroqRouter : IAIEngineRouter
    {
        private IAIProvider _AIProvider;

        public GroqRouter(GroqProvider groqProvider)
        {
            _AIProvider = groqProvider;
        }

        public string AIProviderType => EngineModelProviders.Groq;

        public IAsyncEnumerable<string> GenerateAIResponseStreamAsync(AIRequest aIRequest, CancellationToken cancellation)
        {
            return _AIProvider.GenerateStreamAsync(aIRequest, cancellation);
        }
    }
}
