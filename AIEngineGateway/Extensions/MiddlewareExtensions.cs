using AIEngineGateway.Middlewares;

namespace AIEngineGateway.Extensions
{
    public static class MiddlewareExtensions
    {
        public static void AddEngineMiddleware(this IApplicationBuilder app)
        {
            app.UseMiddleware<GlobalExceptionMiddleware>();
            app.UseMiddleware<SecurityHeadersMiddleware>();

            app.UseHttpsRedirection();
            app.UseRouting();

            app.UseWhen(context => !context.Request.Path.StartsWithSegments("/internal",
                StringComparison.OrdinalIgnoreCase),
                publicPipeline =>
                {
                    publicPipeline.UseCors("AllowAngular");
                    publicPipeline.UseMiddleware<ServerRateLimitingMiddleware>();
                    publicPipeline.UseAuthentication();
                    publicPipeline.UseMiddleware<SpecificUserRateLimitingMiddleware>();
                    publicPipeline.UseMiddleware<CurrentUserContextMiddleWare>();
                    publicPipeline.UseRateLimiter();
                    publicPipeline.UseAuthorization();
                    publicPipeline.UseMiddleware<EncryptionMiddleware>();
                });

            app.UseWhen(context =>
                    context.Request.Path.StartsWithSegments("/internal",
                    StringComparison.OrdinalIgnoreCase),
                internalPipeline =>
                {
                    internalPipeline.UseAuthentication();
                    internalPipeline.UseAuthorization();
                });
        }
    }
}
