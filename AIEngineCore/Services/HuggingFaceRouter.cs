using AIEngineConnectivity.Constants;
using AIEngineConnectivity.DTOs;
using AIEngineConnectivity.EngineCore;
using AIEngineConnectivity.Services;
using AIEngineCore.Providers;

namespace AIEngineCore.Services
{
#nullable disable
    public class HuggingFaceRouter : IAIEngineRouter
    {
        private IAIProvider _AIProvider;

        public HuggingFaceRouter(HuggingFaceProvider huggingFaceProvider)
        {
            _AIProvider = huggingFaceProvider;
        }
        public string AIProviderType => EngineModelProviders.HuggingFace;

        public IAsyncEnumerable<string> GenerateAIResponseStreamAsync(AIRequest aIRequest, CancellationToken cancellation)
        {
            return _AIProvider.GenerateStreamAsync(aIRequest, cancellation);
        }
    }
}
