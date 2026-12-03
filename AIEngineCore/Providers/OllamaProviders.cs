using AIEngineConnectivity.Constants;
using AIEngineConnectivity.DTOs;
using AIEngineConnectivity.Services;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace AIEngineCore.Providers
{
    public class OllamaProviders(IEngineLatch engineLatch) : ProviderBase.ProviderBase
    {
        public override async IAsyncEnumerable<string> GenerateStreamAsync(AIRequest request, [EnumeratorCancellation] CancellationToken cancellation)
        {
            var client = CreateHttpClient(ModelUrl.OllamaUrl);
            var payload = CreatePayload(request, true);
            var jsonPayload = engineLatch.Serialize(payload);
            using var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, "api/chat") { Content = content };
            using var response = await client.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellation);
            response.EnsureSuccessStatusCode();

            await using var responseStream = await response.Content.ReadAsStreamAsync(cancellation);
            using var reader = new StreamReader(responseStream);
            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                var line = await reader.ReadLineAsync(cancellation);
                if (line is null)
                    break;

                if (string.IsNullOrWhiteSpace(line))
                    continue;

                using var document = JsonDocument.Parse(line);
                var root = document.RootElement;
                if (root.TryGetProperty("error", out var error))
                {
                    throw new InvalidOperationException($"Ollama error:{error.GetString()}");
                }

                if (root.TryGetProperty("message", out var message) && message.TryGetProperty("content", out var generatedContent))
                {
                    var text = generatedContent.GetString();
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        yield return text;
                    }
                }
                if (root.TryGetProperty("done", out var done) && done.ValueKind == JsonValueKind.True)
                {
                    break;
                }
            }
        }
    }
}