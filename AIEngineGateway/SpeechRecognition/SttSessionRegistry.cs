using AIEngineConnectivity.SpeechRecognition;
using AIEngineGateway.WebRtc;
using SIPSorcery.Net;
using System.Collections.Concurrent;
namespace AIEngineGateway.SpeechRecognition;

public sealed class ActiveSttContext : IAsyncDisposable
{
    public Guid SessionId { get; }
    public string ConnectionId { get; }
    public string? UserId { get; }
    public IStreamingSttSession Session { get; }
    public RTCPeerConnection PeerConnection { get; }
    public WebRtcTtsAudioSender TtsSender { get; }
    public CancellationTokenSource Cts { get; }
    private readonly SemaphoreSlim _turnLock = new(1, 1);
    private CancellationTokenSource? _activeTurnCts;
    private readonly object _turnSync = new();

    public ActiveSttContext(Guid sessionId, string connectionId, string? userId,
        IStreamingSttSession session, RTCPeerConnection peerConnection,
        WebRtcTtsAudioSender ttsSender, CancellationTokenSource cts)
    {
        SessionId = sessionId;
        ConnectionId = connectionId;
        UserId = userId;
        Session = session;
        PeerConnection = peerConnection;
        TtsSender = ttsSender;
        Cts = cts;
    }

    public async Task<TurnLease> BeginTurnAsync(CancellationToken httpRequestCt)
    {
        InterruptActiveTurn();

        await _turnLock.WaitAsync(httpRequestCt);
        try
        {
            var linked = CancellationTokenSource.CreateLinkedTokenSource(Cts.Token, httpRequestCt);
            lock (_turnSync)
            {
                _activeTurnCts?.Dispose();
                _activeTurnCts = linked;
            }
            return new TurnLease(this, linked);
        }
        catch
        {
            _turnLock.Release();
            throw;
        }
    }

    public void InterruptActiveTurn()
    {
        lock (_turnSync)
        {
            try { _activeTurnCts?.Cancel(); } catch { }
        }
    }

    private void EndTurn(CancellationTokenSource turnCts)
    {
        lock (_turnSync)
        {
            if (ReferenceEquals(_activeTurnCts, turnCts))
            {
                _activeTurnCts = null;
            }
        }
        turnCts.Dispose();
        _turnLock.Release();
    }

    public sealed class TurnLease : IDisposable
    {
        private readonly ActiveSttContext _owner;
        private readonly CancellationTokenSource _turnCts;
        private int _disposed;

        internal TurnLease(ActiveSttContext owner, CancellationTokenSource turnCts)
        {
            _owner = owner;
            _turnCts = turnCts;
        }

        public CancellationToken Token => _turnCts.Token;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _owner.EndTurn(_turnCts);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        InterruptActiveTurn();
        await TtsSender.DisposeAsync();
    }
}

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
            context.InterruptActiveTurn();
            context.PeerConnection.Close("Session closed by user or timeout");

            try
            {
                await context.Session.CompleteInputAsync();
                await Task.Delay(150);
            }
            catch { }

            context.Cts.Cancel();
            await context.DisposeAsync();
            await context.Session.DisposeAsync();
            context.Cts.Dispose();
            return true;
        }

        return false;
    }
}