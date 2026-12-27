using AIEngineConnectivity.Services;
using AIEngineGatewayCore.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

namespace AIEngineConnectivity.ServiceAuthentication;

public static class ServiceAuthenticationExtensions
{
    public static IServiceCollection AddServiceAuthentication(this IServiceCollection services,
        IConfiguration configuration, string authenticationScheme)
    {
        var options = configuration.GetSection(ServiceAuthenticationOptions.SectionName)
          .Get<ServiceAuthenticationOptions>() ?? throw new InvalidOperationException("ServiceAuthenticationOptions configuration is missing.");

        Validate(options);
        var peerKey = RsaPemKeyLoader.LoadPublicKey(options.PeerPublicKeyPath);

        services.AddAuthentication().AddJwtBearer(authenticationScheme, jwt =>
        {
            jwt.RequireHttpsMetadata = true;
            jwt.SaveToken = false;
            jwt.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuerSigningKey = true,

                IssuerSigningKey = new RsaSecurityKey(peerKey)
                {
                    KeyId = options.KeyId
                },

                ValidateIssuer = true,
                ValidIssuer = options.Audience,

                ValidateAudience = true,
                ValidAudience = options.Issuer,

                ValidateLifetime = true,
                RequireExpirationTime = true,
                RequireSignedTokens = true,

                ValidAlgorithms =
                [
                    SecurityAlgorithms.RsaSha256
                ],

                ClockSkew = TimeSpan.FromSeconds(options.ClockSkewSeconds),
                NameClaimType = ServiceAuthenticationDefaults.ServiceNameClaim
            };

            jwt.Events = new JwtBearerEvents
            {
                OnTokenValidated = context =>
                {
                    var principal = context.Principal;
                    var serviceName = principal?.FindFirst(ServiceAuthenticationDefaults.ServiceNameClaim)?.Value;
                    var scope = principal?.FindFirst(ServiceAuthenticationDefaults.ScopeClaim)?.Value;

                    if (serviceName != options.Audience || string.IsNullOrWhiteSpace(scope))
                    {
                        context.Fail("Invalid service identity or scope.");
                    }

                    return Task.CompletedTask;
                }
            };
        });

        return services;
    }

    private static void Validate(ServiceAuthenticationOptions options)
    {
        if (!options.Enabled)
            throw new InvalidOperationException("ServiceAuthentication:Enabled must be true.");

        if (string.IsNullOrWhiteSpace(options.ServiceName) || string.IsNullOrWhiteSpace(options.Issuer) ||
            string.IsNullOrWhiteSpace(options.Audience) || string.IsNullOrWhiteSpace(options.KeyId) ||
            string.IsNullOrWhiteSpace(options.PrivateKeyPath) || string.IsNullOrWhiteSpace(options.PeerPublicKeyPath))
            throw new InvalidOperationException("Service authentication configuration is incomplete.");

        if (options.TokenLifetimeSeconds is <= 0 or > 300)
            throw new InvalidOperationException("TokenLifetimeSeconds must be between 1 and 300.");

        if (options.ClockSkewSeconds is < 0 or > 60)
            throw new InvalidOperationException("ClockSkewSeconds must be between 0 and 60.");
    }
}