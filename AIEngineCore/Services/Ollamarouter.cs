using AIEngineConnectivity.Constants;
using AIEngineConnectivity.DTOs;
using AIEngineConnectivity.EngineCore;
using AIEngineConnectivity.Services;
using AIEngineCore.Providers;

namespace AIEngineCore.Services
{
#nullable disable
    public class Ollamarouter : IAIEngineRouter
    {
        private IAIProvider _AIProvider;
        public Ollamarouter(OllamaProviders OllamaProvider)
        {
            _AIProvider = OllamaProvider;
        }
        public string AIProviderType => EngineModelProviders.Ollama;

        public IAsyncEnumerable<string> GenerateAIResponseStreamAsync(AIRequest aIRequest, CancellationToken cancellation)
        {
            return _AIProvider.GenerateStreamAsync(aIRequest, cancellation);
        }
    }
}
