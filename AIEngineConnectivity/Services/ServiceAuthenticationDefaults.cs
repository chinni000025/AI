using System.Security.Claims;

namespace AIEngineConnectivity.Services
{
    public static class ServiceAuthenticationDefaults
    {
        public const string GatewayScheme = "GatewayServiceJwt";
        public const string NexusScheme = "NexusServiceJwt";
        public const string ScopeClaim = "scope";
        public const string ServiceNameClaim = "service_name";
        public const string GatewayAuthPingScope = "gateway.auth.ping";
        public const string NexusAuthPingScope = "nexus.auth.ping";
        public const string NexusDispatchScope = "nexus.jobs.dispatch";
        public const string GatewayCallbackScope = "gateway.callbacks.write";

        public static bool HasScope(ClaimsPrincipal principal, string requiredScope)
        {
            var scope = principal.FindFirst(ScopeClaim)?.Value;

            if (string.IsNullOrWhiteSpace(scope))
                return false;

            return scope.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Contains(requiredScope, StringComparer.Ordinal);
        }
    }
}