using AIEngineConnectivity.SpeechRecognition;
using SIPSorcery.Net;
using System.Collections.Concurrent;

namespace AIEngineGateway.SpeechRecognition;

public record ActiveSttContext(
    Guid SessionId,
    string ConnectionId,
    IStreamingSttSession Session,
    RTCPeerConnection PeerConnection,
    CancellationTokenSource Cts);

public sealed class SttSessionRegistry
{
    private readonly ConcurrentDictionary<Guid, ActiveSttContext> _activeSessions = new();

    public void Register(ActiveSttContext context)
    {
        _activeSessions[context.SessionId] = context;
    }

    public bool TryGet(Guid sessionId, out ActiveSttContext? context)
    {
        return _activeSessions.TryGetValue(sessionId, out context);
    }

    public async Task<bool> CloseAndRemoveAsync(Guid sessionId)
    {
        if (_activeSessions.TryRemove(sessionId, out var context))
        {
            // 1. Stop new incoming RTP audio (Real Time Transport Protocol).
            context.PeerConnection.Close("Session closed by user or timeout");

            // 2. Flush tail audio and emit any remaining final transcript before stopping the pump
            try
            {
                await context.Session.CompleteInputAsync();
                await Task.Delay(150);
            }
            catch
            {
                // Ensure cleanup still proceeds even if client already disconnected
            }

            // 3. Cancel background tasks and release native resources
            context.Cts.Cancel();
            await context.Session.DisposeAsync();
            context.Cts.Dispose();
            return true;
        }

        return false;
    }
}