using AIEngineConnectivity.Synthesis;
using AIEngineSpeechSynthesis.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace AIEngineSpeechSynthesis.Extensions
{
    public static class SynthesisServiceExtension
    {
        public static IServiceCollection AddEngineSynthesisServiceExtension(this IServiceCollection service)
        {
            service.AddSingleton<ITtsModelProvisioner, KokoroModelProvisioner>();
            return service;
        }
    }
}
