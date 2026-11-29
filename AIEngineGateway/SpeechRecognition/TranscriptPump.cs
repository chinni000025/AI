using AIEngineConnectivity.Constants;
using AIEngineConnectivity.Services;
using AIEngineConnectivity.SpeechRecognition;
using AIEngineGateway.Hub;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;

namespace AIEngineGateway.SpeechRecognition;

public sealed class TranscriptPump
{
    private readonly IHubContext<NotificationHub> _hubContext;
    private readonly IUserSessionManager? _userSessionManager;
    private readonly ILogger<TranscriptPump> _logger;

    public TranscriptPump(IHubContext<NotificationHub> hubContext, IServiceProvider serviceProvider, ILogger<TranscriptPump> logger)
    {
        _hubContext = hubContext;
        _logger = logger;
        _userSessionManager = serviceProvider.GetService<IUserSessionManager>();
    }

    public async Task StartAsync(IStreamingSttSession session, string connectionId, string? userId, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var transcriptEvent in session.ReadTranscriptsAsync(cancellationToken))
            {
                if (!string.IsNullOrWhiteSpace(connectionId))
                {
                    await _hubContext.Clients
                        .Client(connectionId)
                        .SendAsync(EngineConstants.TranscriptReceived, transcriptEvent, cancellationToken);
                }
                else if (!string.IsNullOrWhiteSpace(userId))
                {
                    await _hubContext.Clients
                        .User(userId)
                        .SendAsync(EngineConstants.TranscriptReceived, transcriptEvent, cancellationToken);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Expected when the STT session closes
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "TranscriptPump failed for session {SessionId}", session.SessionId);
        }
    }
}
