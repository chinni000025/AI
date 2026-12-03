using AIEngineConnectivity.DTOs;
using AIEngineConnectivity.EngineCore;
using AIEngineConnectivity.Helpers;
using AIEngineConnectivity.Models;
using Microsoft.Extensions.Logging;

namespace AIEngineCore.Services
{
#nullable disable

    public class AIOrchestrator : IAIOrchestrator
    {
        private ILogger<AIOrchestrator> _logger;
        private readonly IReadOnlyDictionary<string, IAIEngineRouter> _Router;
        public AIOrchestrator(ILogger<AIOrchestrator> logger, IEnumerable<IAIEngineRouter> routers)
        {
            _logger = logger;
            _Router = routers.ToDictionary(r => r.AIProviderType, StringComparer.OrdinalIgnoreCase);
        }

        public IAsyncEnumerable<string> ChatAsync(AIRequest aiRequest, CancellationToken cancellation)
        {
            try
            {
                AIResponse response = null;
                if (_Router.TryGetValue(aiRequest.Provider, out var provider))
                {
                    return provider.GenerateAIResponseStreamAsync(aiRequest, cancellation);
                }
                throw new NotSupportedException($"Provider '{aiRequest.Provider}' is not supported.");

            }
            catch (Exception ex)
            {
                _logger.LogError(ex.Message);
                throw new Exception(ex.Message);
            }
        }
    }
}