using AIEngineNexus.Contracts;
using AIEngineNexus.DTOs;
using Qdrant.Client;
using Qdrant.Client.Grpc;
namespace AIEngineNexus.Repositories
{
    public class EngineNexusDAO(QdrantClient client) : IEngineNexusDAO
    {
        public async Task<bool> CollectionExistsAsync(string collectionName, CancellationToken cancellationToken = default)
        {
            var collection = await client.ListCollectionsAsync(cancellationToken);
            return collection.Any(c => c == collectionName);
        }

        public async Task CreateCollectionAsync(string collectionName, uint vectorSize, CancellationToken cancellationToken = default)
        {
            await client.CreateCollectionAsync(collectionName, new Qdrant.Client.Grpc.VectorParams
            {
                Size = vectorSize,
                Distance = Qdrant.Client.Grpc.Distance.Cosine
            }, cancellationToken: cancellationToken);
        }

        public async Task DeleteAsync(string collectionName, IEnumerable<Guid> ids, CancellationToken cancellation = default)
        {
            var pointIds = ids.Select(id => (PointId)id)
            .ToList();

            if (pointIds.Any())
            {
                await client.DeleteAsync(collectionName, pointIds, cancellationToken: cancellation);
            }
        }

        public async Task DeleteCollectionAsync(string collectionName, CancellationToken cancellationToken = default)
        {
            await client.DeleteCollectionAsync(collectionName, cancellationToken: cancellationToken);
        }

        public async Task<IReadOnlyList<VectorSearchResult>> SearchAsync(VectorSearchRequest vectorSearchRequest, CancellationToken cancellation = default)
        {
            var results = await client.SearchAsync(vectorSearchRequest.CollectionName, vectorSearchRequest.Vector,
                limit: (uint)vectorSearchRequest.Limit, scoreThreshold: vectorSearchRequest.ScoreThreshold, cancellationToken: cancellation);

            return results.Select(result => new VectorSearchResult
            {
                Id = Guid.Parse(result.Id.Uuid),
                Score = result.Score,
                Payload = result.Payload.ToDictionary(k => k.Key, v => (object)v.Value)

            }).ToList();
        }

        public async Task UpsertAsync(string collectionName, IEnumerable<VectorRecord> records, CancellationToken cancellation = default)
        {
            var points = records.Select(record =>
            {
                return new PointStruct
                {
                    Id = record.Id,
                    Vectors = record.Vector,
                    Payload = { record.Payload }
                };
            }).ToList();
            if (points.Any())
            {
                await client.UpsertAsync(collectionName, points, cancellationToken: cancellation);
            }
        }
    }
}
