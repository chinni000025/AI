using AIEngineConnectivity.Constants;
using AIEngineConnectivity.DTOs;
using AIEngineConnectivity.EngineCore;
using AIEngineConnectivity.Services;
using AIEngineCore.Providers;

namespace AIEngineCore.Services
{
#nullable disable

    public class NvidiaRouter : IAIEngineRouter
    {
        private readonly IAIProvider _AIProvider;

        public NvidiaRouter(NvidiaProvider nvidiaProvider)
        {
            _AIProvider = nvidiaProvider;
        }

        public string AIProviderType => EngineModelProviders.Nvidia;

        public IAsyncEnumerable<string> GenerateAIResponseStreamAsync(AIRequest aIRequest, CancellationToken cancellation)
        {
            return _AIProvider.GenerateStreamAsync(aIRequest, cancellation);
        }
    }
}
