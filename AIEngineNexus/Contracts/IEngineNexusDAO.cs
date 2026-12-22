using AIEngineNexus.DTOs;
namespace AIEngineNexus.Contracts
{
    public interface IEngineNexusDAO
    {
        Task CreateCollectionAsync(string collectionName, uint vectorSize, CancellationToken cancellationToken = default);
        Task<bool> CollectionExistsAsync(string collectionName, CancellationToken cancellationToken = default);
        Task UpsertAsync(string collectionName, IEnumerable<VectorRecord> records, CancellationToken cancellation = default);
        Task<IReadOnlyList<VectorSearchResult>> SearchAsync(VectorSearchRequest vectorSearchRequest, CancellationToken cancellation = default);
        Task DeleteAsync(string collectionName, IEnumerable<Guid> ids, CancellationToken cancellation = default);
        Task DeleteCollectionAsync(string collectionName, CancellationToken cancellationToken = default);
    }
}