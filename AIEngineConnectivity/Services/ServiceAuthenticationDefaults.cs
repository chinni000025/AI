namespace AIEngineConnectivity.Services
{
    public static class ServiceAuthenticationDefaults
    {
        public const string GatewayScheme = "GatewayServiceJwt";
        public const string NexusScheme = "NexusServiceJwt";

        public const string ScopeClaim = "scope";
        public const string ServiceNameClaim = "service_name";
    }
}