using Qdrant.Client.Grpc;

namespace AIEngineNexus.DTOs
{
    public class VectorRecord
    {
        public Guid Id { get; set; }
        public float[] Vector { get; set; } = [];
        public Dictionary<string, Value> Payload { set; get; } = [];
    }
}