using AIEngineConnectivity.Constants;
using AIEngineConnectivity.DTOs;
using AIEngineConnectivity.Models;
using Microsoft.Extensions.Options;
using System.Runtime.CompilerServices;

namespace AIEngineCore.Providers
{
    public class HuggingFaceProvider : ProviderBase.ProviderBase
    {
        private readonly HuggingFaceApiKeyConfiguration _huggingFaceApiKeyConfiguration;
        public HuggingFaceProvider(IOptions<HuggingFaceApiKeyConfiguration> options)
        {
            _huggingFaceApiKeyConfiguration = options.Value;
        }

        public async Task<AIResponse?> GenerateAsync(AIRequest request)
        {
            try
            {
                var client = CreateHttpClient(ModelUrl.HfUrl, _huggingFaceApiKeyConfiguration.ApiKey);
                var payload = CreatePayload(request);
                var jsonDocument = await GenerateJsonContent(payload, client);
                var output = GenerateOutput(jsonDocument);
                return CreateResponse(output);
            }
            catch
            {
                throw;
            }
        }
        public override IAsyncEnumerable<string> GenerateStreamAsync(AIRequest request,
             [EnumeratorCancellation] CancellationToken cancellation)
        {
            throw new NotImplementedException();
        }
    }
}
