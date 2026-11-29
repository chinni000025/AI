using AIEngineConnectivity.SpeechRecognition;
using AIEngineSpeechRecognition.Configuration;
using AIEngineSpeechRecognition.Hosting;
using AIEngineSpeechRecognition.Sessions;
using AIEngineSpeechRecognition.Transcription;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace AIEngineSpeechRecognition.Extensions
{
    public static class SpeechServiceExtensions
    {
        public static IServiceCollection AddEngineSpeechRecognition(this IServiceCollection services, IConfiguration? configuration = null)
        {
            if (configuration is not null)
            {
                services.Configure<SpeechRecognitionOptions>(configuration.GetSection(SpeechRecognitionOptions.SectionName));
            }
            else
            {
                services.AddOptions<SpeechRecognitionOptions>();
            }

            services.AddSingleton<ISpeechModelProvisioner, SpeechModelProvisioner>();
            services.AddSingleton<SherpaOnnxStreamingRecognizer>();
            services.AddSingleton<IStreamingSttSessionFactory, StreamingSttSessionFactory>();

            return services;
        }
    }
}