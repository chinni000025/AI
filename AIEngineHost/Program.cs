using AIEngineBridge;
using AIEngineConnectivity.Services;
using Serilog;

class program
{
    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Host.UseSerilog();
        builder.Services.InitializeEngineService(builder.Configuration);
        var app = builder.Build();
        app.Services.GetRequiredService<IServiceTokenIssuer>();
        app.InitializeEnginePipeline();
        await app.RunAsync();
    }
}
