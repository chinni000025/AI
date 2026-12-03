using AIEngineConnectivity.DTOs;
using System.Runtime.CompilerServices;

namespace AIEngineConnectivity.Services
{
    public interface IAIProvider
    {
        public IAsyncEnumerable<string> GenerateStreamAsync(AIRequest request,
            [EnumeratorCancellation] CancellationToken cancellation);
    }
}