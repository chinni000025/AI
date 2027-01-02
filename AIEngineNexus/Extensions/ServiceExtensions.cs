using AIEngineConnectivity.ServiceAuthentication;
using AIEngineConnectivity.Services;
using AIEngineNexus.Contracts;
using AIEngineNexus.Repositories;
using Qdrant.Client;

namespace AIEngineNexus.Extensions;

public static class ServiceExtensions
{
    public static IServiceCollection AddNexusServices(this IServiceCollection services, IConfiguration configuration)
    {
        AddNexusControllers(services);
        AddNexusServiceAuthentication(services, configuration);
        AddNexusTokenIssuer(services);
        AddNexusToGatewayHttpClients(services, configuration);
        AddNexusQdrant(services, configuration);
        AddNexusRepositories(services);
        return services;
    }

    private static void AddNexusControllers(IServiceCollection services)
    {
        services.AddControllers();
    }

    private static void AddNexusServiceAuthentication(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<ServiceAuthenticationOptions>(configuration.GetSection(ServiceAuthenticationOptions.SectionName));
        services.AddServiceAuthentication(configuration, ServiceAuthenticationDefaults.GatewayScheme);
    }

    private static void AddNexusTokenIssuer(IServiceCollection services)
    {
        services.AddSingleton<IServiceTokenIssuer, RsaServiceTokenIssuer>();
    }

    private static void AddNexusToGatewayHttpClients(IServiceCollection services, IConfiguration configuration)
    {
        var gatewayBaseUrl = configuration["Gateway:InternalBaseUrl"];

        if (!Uri.TryCreate(gatewayBaseUrl, UriKind.Absolute, out var gatewayBaseAddress))
            throw new InvalidOperationException("Configuration 'Gateway:InternalBaseUrl' must be an absolute URL.");

        services.AddHttpClient("GatewayInternal", client =>
        {
            client.BaseAddress = gatewayBaseAddress;
            client.Timeout = TimeSpan.FromSeconds(5);
        })
        .AddHttpMessageHandler(serviceProvider => new ServiceTokenDelegatingHandler(
                serviceProvider.GetRequiredService<IServiceTokenIssuer>(),
                ServiceAuthenticationDefaults.GatewayAuthPingScope));

        services.AddHttpClient("GatewayCallbacks", client =>
        {
            client.BaseAddress = gatewayBaseAddress;
            client.Timeout = TimeSpan.FromSeconds(5);
        })
        .AddHttpMessageHandler(serviceProvider => new ServiceTokenDelegatingHandler(
                serviceProvider.GetRequiredService<IServiceTokenIssuer>(),
                ServiceAuthenticationDefaults.GatewayCallbackScope));
    }

    private static void AddNexusQdrant(IServiceCollection services, IConfiguration configuration)
    {
        var qdrantConfiguration = configuration.GetSection("Qdrant");

        var host = qdrantConfiguration["Host"];
        if (string.IsNullOrWhiteSpace(host))
            throw new InvalidOperationException("Configuration 'Qdrant:Host' is required.");


        var grpcPort = qdrantConfiguration.GetValue<ushort>("GrpcPort");
        if (grpcPort == 0)
            throw new InvalidOperationException("Configuration 'Qdrant:GrpcPort' must be configured.");


        var apiKey = qdrantConfiguration["ApiKey"];

        services.AddSingleton<QdrantClient>(_ => new QdrantClient(host, grpcPort,
                apiKey: string.IsNullOrWhiteSpace(apiKey) ? null : apiKey));
    }

    private static void AddNexusRepositories(IServiceCollection services)
    {
        services.AddScoped<IEngineNexusDAO, EngineNexusDAO>();
    }
}