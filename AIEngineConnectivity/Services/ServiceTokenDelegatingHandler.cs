using System.Net.Http.Headers;

namespace AIEngineConnectivity.Services
{
    public sealed class ServiceTokenDelegatingHandler : DelegatingHandler
    {
        private readonly IServiceTokenIssuer _issuer;
        private readonly string _scope;
        public ServiceTokenDelegatingHandler(IServiceTokenIssuer issuer, string scope)
        {
            _issuer = issuer;
            _scope = scope;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
                    CancellationToken cancellationToken)
        {
            var token = _issuer.CreateToken([_scope]);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return base.SendAsync(request, cancellationToken);
        }
    }
}
