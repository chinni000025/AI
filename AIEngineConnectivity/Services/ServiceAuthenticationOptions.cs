namespace AIEngineConnectivity.Services
{
    public class ServiceAuthenticationOptions
    {
        public const string SectionName = "ServiceAuthentication";

        public bool Enabled { get; set; }
        public string ServiceName { get; set; } = string.Empty;
        public string Issuer { get; set; } = string.Empty;
        public string Audience { get; set; } = string.Empty;
        public string KeyId { get; set; } = string.Empty;
        public string PrivateKeyPath { get; set; } = string.Empty;
        public string PeerPublicKeyPath { get; set; } = string.Empty;
        public string Scope { get; set; } = string.Empty;
        public int TokenLifetimeSeconds { get; set; } = 30;
        public int ClockSkewSeconds { get; set; } = 10;
    }
}
