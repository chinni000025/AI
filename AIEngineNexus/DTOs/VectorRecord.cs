namespace AIEngineNexus.DTOs
{
    public class VectorRecord
    {
        public Guid Id { get; set; }
        public float[] Vector { get; set; } = [];
        public Dictionary<string, object> Payload { set; get; } = [];
    }
}