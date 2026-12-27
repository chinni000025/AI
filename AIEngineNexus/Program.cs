using AIEngineConnectivity.ServiceAuthentication;
using AIEngineConnectivity.Services;
using AIEngineNexus.Contracts;
using AIEngineNexus.Repositories;
using Qdrant.Client;

namespace AIEngineNexus;

public class Program
{
    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        builder.Services.AddControllers();

        builder.Services.AddServiceAuthentication(builder.Configuration, ServiceAuthenticationDefaults.GatewayScheme);
        var qdrantConfig = builder.Configuration.GetSection("Qdrant");
        var host = qdrantConfig["Host"]!;
        var grpcPort = qdrantConfig.GetValue<ushort>("GrpcPort");
        var apiKey = qdrantConfig["ApiKey"];

        builder.Services.AddSingleton(_ =>
            new QdrantClient(host, grpcPort,
                apiKey: string.IsNullOrWhiteSpace(apiKey) ? null : apiKey));

        builder.Services.AddScoped<IEngineNexusDAO, EngineNexusDAO>();
        var app = builder.Build();
        app.UseHttpsRedirection();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();

        await app.RunAsync();
    }
}