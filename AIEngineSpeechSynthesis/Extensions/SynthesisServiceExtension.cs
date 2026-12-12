using AIEngineConnectivity.Synthesis;
using AIEngineSpeechSynthesis.Configuration;
using AIEngineSpeechSynthesis.Core;
using AIEngineSpeechSynthesis.Hosting;
using AIEngineSpeechSynthesis.Sessions;
using AIEngineSpeechSynthesis.Streaming;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace AIEngineSpeechSynthesis.Extensions;

public static class SynthesisServiceExtension
{
    public static IServiceCollection AddEngineSynthesisServiceExtension(this IServiceCollection services,
        IConfiguration? configuration = null)
    {
        if (configuration is not null)
        {
            services.Configure<SpeechSynthesisOptions>(configuration.GetSection(SpeechSynthesisOptions.SectionName));
        }
        else
        {
            services.AddOptions<SpeechSynthesisOptions>();
        }

        services.AddHttpClient();
        services.AddSingleton<ITtsModelProvisioner, KokoroModelProvisioner>();
        services.AddSingleton<TtsMarkdownCleaner>();
        services.AddSingleton<KokoroTtsEngine>();
        services.AddSingleton<ITtsEngine>(sp => sp.GetRequiredService<KokoroTtsEngine>());
        services.AddSingleton<IStreamingTtsSessionFactory, StreamingTtsSessionFactory>();
        return services;
    }
}