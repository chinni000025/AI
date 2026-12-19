using AIEngineConnectivity.EngineCore;
using AIEngineConnectivity.Helpers;
using AIEngineConnectivity.Services;
using AIEngineCore.EngineCore;
using AIEngineCore.EngineNotifications.Email;
using AIEngineCore.Providers;
using AIEngineCore.Services;
using Microsoft.Extensions.DependencyInjection;
using System.Reflection;

namespace AIEngineCore.Extensions
{
    public static class InjectingProvidersToGateway
    {
        public static IServiceCollection AddEngineCoreDependencies(this IServiceCollection services)
        {
            InitializeEngineCore(services);
            InitailzeProviders(services);
            AddingHostingServices(services);
            InitializingRouters(services);
            services.AddScoped<IAIOrchestrator, AIOrchestrator>();
            services.AddScoped<IEmailService, EmailService>();
            services.AddSingleton<IEngineLatch, EngineLatch>();
            return services;
        }

        public static void InitializeEngineCore(IServiceCollection services)
        {
            services.AddSingleton<IEngineEventPublisher, EngineEventPublisher>();
            services.AddSingleton<EngineEventPublisher>();
            services.AddSingleton<IEngineBus, EngineNotificationBus>();
            services.AddSingleton<IEmbeddedResourceProvider>(sp =>
              new EmbeddedResourceProvider(Assembly.GetEntryAssembly()
              ?? typeof(InjectingProvidersToGateway).Assembly));
            services.AddSingleton<ITemplateProvider, TemplateProvider>();
            services.AddSingleton<ITemplateRenderer, TemplateRenderer>();
            services.AddSingleton(typeof(IEngineQueue<>), typeof(EngineQueue<>));
        }

        public static void InitailzeProviders(IServiceCollection services)
        {
            services.AddSingleton<GeminiProvider>();
            services.AddSingleton<GroqProvider>();
            services.AddSingleton<HuggingFaceProvider>();
            services.AddSingleton<OllamaProviders>();
            services.AddSingleton<OpenRouterProvider>();
            services.AddSingleton<CohereProvider>();
            services.AddSingleton<NvidiaProvider>();
        }

        public static void AddingHostingServices(IServiceCollection services)
        {
            services.AddHostedService<EngineDispatcher>();
            services.AddHostedService<EngineEmailWorker>();
            services.AddHostedService<EngineEmailRetryWorker>();
        }

        public static void InitializingRouters(IServiceCollection services)
        {
            services.AddSingleton<IAIEngineRouter, CohereRouter>();
            services.AddSingleton<IAIEngineRouter, GeminiRouter>();
            services.AddSingleton<IAIEngineRouter, GroqRouter>();
            services.AddSingleton<IAIEngineRouter, HuggingFaceRouter>();
            services.AddSingleton<IAIEngineRouter, Ollamarouter>();
            services.AddSingleton<IAIEngineRouter, OpenRouter_Router>();
            services.AddSingleton<IAIEngineRouter, NvidiaRouter>();
            services.AddSingleton<IEngineNotificationRouter, EngineEmailRouter>();
        }
    }
}
