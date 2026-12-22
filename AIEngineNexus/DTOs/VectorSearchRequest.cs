namespace AIEngineNexus.DTOs
{
    public class VectorSearchRequest
    {
        public string CollectionName { get; set; } = string.Empty;
        public float[] Vector { get; set; } = [];
        public int Limit { get; set; } = 5; //Default Value.
        public Dictionary<string, object> Filters = [];
        public float? ScoreThreshold { get; set; }
    }
}