using AIEngineConnectivity.Services;
using AIEngineNexus.Extensions;

namespace AIEngineNexus;

public class Program
{
    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        builder.Services.AddNexusServices(builder.Configuration);

        var app = builder.Build();
        app.Services.GetRequiredService<IServiceTokenIssuer>();

        if (!app.Environment.IsDevelopment())
        {
            app.UseHttpsRedirection();
        }
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.RunAsync();
    }
}