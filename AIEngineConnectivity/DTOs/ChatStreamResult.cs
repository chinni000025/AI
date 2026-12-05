namespace AIEngineConnectivity.DTOs
{
    public class ChatStreamResult
    {
        public Guid ConversationId { get; set; }
        public string Title { get; set; }
        public bool IsNewConversation { get; set; }
        public IAsyncEnumerable<string> Stream { get; set; }
    }
}
