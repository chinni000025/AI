using AIEngineConnectivity.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;

namespace AIEngineConnectivity.ServiceAuthentication;

//Service Authentication Configuration (JWT Authenctication configuration for the both the services).

public static class ServiceAuthenticationExtensions
{
    public static IServiceCollection AddServiceAuthentication(this IServiceCollection services,
        IConfiguration configuration, string authenticationScheme)
    {
        var options = configuration.GetSection(ServiceAuthenticationOptions.SectionName)
                                   .Get<ServiceAuthenticationOptions>()
                                ?? throw new InvalidOperationException("ServiceAuthenticationOptions configuration is missing.");

        Validate(options);
        var peerKey = RsaPemKeyLoader.LoadPublicKey(options.PeerPublicKeyPath);

        services.AddAuthentication().AddJwtBearer(authenticationScheme, jwt =>
        {
            jwt.RequireHttpsMetadata = true;
            jwt.SaveToken = false;
            var trustedKey = new RsaSecurityKey(peerKey)
            {
                KeyId = options.KeyId
            };

            //Conditions.
            jwt.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuerSigningKey = true,

                IssuerSigningKeyResolver = (_, _, kid, _) =>
                {
                    if (!string.Equals(kid, options.KeyId, StringComparison.Ordinal))
                    {
                        return [];
                    }

                    return [trustedKey];
                },

                ValidateIssuer = true,
                ValidIssuer = options.Audience,
                ValidateAudience = true,
                ValidAudience = options.Issuer,
                ValidateLifetime = true,
                RequireExpirationTime = true,
                RequireSignedTokens = true,
                ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
                ClockSkew = TimeSpan.FromSeconds(options.ClockSkewSeconds),
                NameClaimType = ServiceAuthenticationDefaults.ServiceNameClaim
            };

            jwt.Events = new JwtBearerEvents
            {
                OnTokenValidated = context =>
                {
                    var principal = context.Principal;
                    var serviceName = principal?.FindFirst(ServiceAuthenticationDefaults.ServiceNameClaim)?.Value;
                    var subject = principal?.FindFirst(JwtRegisteredClaimNames.Sub)?.Value;
                    var scope = principal?.FindFirst(ServiceAuthenticationDefaults.ScopeClaim)?.Value;

                    if (!string.Equals(serviceName, options.Audience, StringComparison.Ordinal) ||
                        !string.Equals(subject, options.Audience, StringComparison.Ordinal) || string.IsNullOrWhiteSpace(scope))
                    {
                        context.Fail("Invalid service identity or scope.");
                    }

                    return Task.CompletedTask;
                }
            };
        });

        var policyName = authenticationScheme == ServiceAuthenticationDefaults.NexusScheme ? "NexusAuthPing" : "GatewayAuthPing";

        var requiredScope = authenticationScheme == ServiceAuthenticationDefaults.NexusScheme
                            ? ServiceAuthenticationDefaults.NexusAuthPingScope : ServiceAuthenticationDefaults.GatewayAuthPingScope;
        //Authorization.
        services.AddAuthorization(options =>
        {
            options.AddPolicy(policyName, policy =>
            {
                policy.AddAuthenticationSchemes(authenticationScheme);
                policy.RequireAuthenticatedUser();
                policy.RequireAssertion(context => ServiceAuthenticationDefaults.HasScope(context.User, requiredScope));
            });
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
