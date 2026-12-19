using AIEngineConnectivity.Constants;
using AIEngineConnectivity.DTOs;
using AIEngineConnectivity.Models;
using AIEngineConnectivity.Services;
using Microsoft.Extensions.Options;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace AIEngineCore.Providers
{
    public class NvidiaProvider : ProviderBase.ProviderBase
    {
        private readonly NvidiaApiKeyConfiguration _nvidiaApiKeyConfiguration;
        private readonly IEngineLatch _engineLatch;

        public NvidiaProvider(IOptions<NvidiaApiKeyConfiguration> options, IEngineLatch engineLatch)
        {
            _nvidiaApiKeyConfiguration = options.Value;
            _engineLatch = engineLatch;
        }

        public async Task<AIResponse?> GenerateAsync(AIRequest request)
        {
            if (string.IsNullOrWhiteSpace(_nvidiaApiKeyConfiguration.ApiKey))
                throw new InvalidOperationException("NVIDIA API key is not configured.");

            using var client = CreateHttpClient(ModelUrl.NvidiaUrl, _nvidiaApiKeyConfiguration.ApiKey);
            var payload = CreatePayload(request);
            using var jsonDocument = await GenerateJsonContent(payload, client);
            var output = jsonDocument is null ? null : GenerateOutput(jsonDocument);
            return CreateResponse(output);
        }

        public override async IAsyncEnumerable<string> GenerateStreamAsync(AIRequest request,
            [EnumeratorCancellation] CancellationToken cancellation)
        {
            if (string.IsNullOrWhiteSpace(_nvidiaApiKeyConfiguration.ApiKey))
                throw new InvalidOperationException("NVIDIA API key is not configured.");

            using var client = CreateHttpClient(ModelUrl.NvidiaUrl, _nvidiaApiKeyConfiguration.ApiKey);
            var payload = CreatePayload(request, isStreaming: true);
            var jsonPayload = _engineLatch.Serialize(payload);
            using var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, "chat/completions") { Content = content };
            using var response = await client.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellation);

            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(cancellation);
                throw new InvalidOperationException($"NVIDIA API error ({(int)response.StatusCode}): {errorBody}");
            }

            await using var responseStream = await response.Content.ReadAsStreamAsync(cancellation);
            using var reader = new StreamReader(responseStream);

            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                var line = await reader.ReadLineAsync(cancellation);
                if (line is null)
                    break;

                if (string.IsNullOrWhiteSpace(line) || !line.StartsWith("data:", StringComparison.Ordinal))
                    continue;

                var data = line.AsSpan(5).Trim();
                if (data.SequenceEqual("[DONE]"))
                    break;

                using var document = JsonDocument.Parse(data.ToString());
                var root = document.RootElement;

                if (root.TryGetProperty("error", out var error))
                {
                    var message = error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out var msg)
                        ? msg.GetString()
                        : error.ToString();
                    throw new InvalidOperationException($"NVIDIA API error: {message}");
                }

                if (!root.TryGetProperty("choices", out var choices) ||
                    choices.ValueKind != JsonValueKind.Array ||
                    choices.GetArrayLength() == 0)
                {
                    continue;
                }

                var firstChoice = choices[0];
                // Read only delta.content so reasoning_content traces are not emitted to chat or TTS.
                if (firstChoice.TryGetProperty("delta", out var delta) &&
                    delta.TryGetProperty("content", out var generatedContent) &&
                    generatedContent.ValueKind == JsonValueKind.String)
                {
                    var text = generatedContent.GetString();
                    if (!string.IsNullOrEmpty(text))
                    {
                        yield return text;
                    }
                }
            }
        }
    }
}
