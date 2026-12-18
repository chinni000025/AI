namespace AIEngineConnectivity.Synthesis
{
    public sealed record VoiceInputRequest(Guid SessionId, Guid? ConversationId, Guid? ProjectId, string Prompt,
        string Model, string Provider, string? VoiceId = null);
    public sealed record VoiceInterruptRequest(Guid SessionId);
}