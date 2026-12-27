using AIEngineConnectivity.Services;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;

namespace AIEngineGatewayCore.Services
{
    public sealed class RsaServiceTokenIssuer : IServiceTokenIssuer, IDisposable
    {
        private readonly ServiceAuthenticationOptions _options;
        private readonly RSA _privateKey;
        private readonly SigningCredentials _credentials;
        public RsaServiceTokenIssuer(IOptions<ServiceAuthenticationOptions> options)
        {
            _options = options.Value;
            _privateKey = RsaPemKeyLoader.LoadPrivateKey(_options.PrivateKeyPath);

            _credentials = new SigningCredentials(new RsaSecurityKey(_privateKey)
            {
                KeyId = _options.KeyId
            }, SecurityAlgorithms.RsaSha256);
        }
        public string CreateToken(IEnumerable<string>? scopes = null)
        {
            var now = DateTime.UtcNow;

            var scopeValues = scopes?.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal)
                    .ToArray() ?? (string.IsNullOrWhiteSpace(_options.Scope) ? [] : [_options.Scope]);

            var claims = new List<Claim>
            {
                new(JwtRegisteredClaimNames.Sub, _options.ServiceName),
                new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
                new(ServiceAuthenticationDefaults.ServiceNameClaim,_options.ServiceName),
                new(ServiceAuthenticationDefaults.ScopeClaim,string.Join(' ', scopeValues))
            };

            var token = new JwtSecurityToken(
                issuer: _options.Issuer,
                audience: _options.Audience,
                claims: claims,
                notBefore: now,
                expires: now.AddSeconds(_options.TokenLifetimeSeconds),
                signingCredentials: _credentials);

            return new JwtSecurityTokenHandler().WriteToken(token);
        }

        public void Dispose()
        {
            _privateKey.Dispose();
        }
    }
}
