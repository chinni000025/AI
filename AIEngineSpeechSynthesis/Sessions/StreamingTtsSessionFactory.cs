using AIEngineConnectivity.Synthesis;
using AIEngineSpeechSynthesis.Configuration;
using AIEngineSpeechSynthesis.Streaming;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AIEngineSpeechSynthesis.Sessions;

public sealed class StreamingTtsSessionFactory : IStreamingTtsSessionFactory, IDisposable
{
    private readonly SpeechSynthesisOptions _options;
    private readonly ITtsEngine _ttsEngine;
    private readonly TtsMarkdownCleaner _markdownCleaner;
    private readonly ILoggerFactory _loggerFactory;
    private readonly SemaphoreSlim _sessionGate;

    public StreamingTtsSessionFactory(
        IOptions<SpeechSynthesisOptions> options,
        ITtsEngine ttsEngine,
        TtsMarkdownCleaner markdownCleaner,
        ILoggerFactory loggerFactory)
    {
        _options = options.Value;
        _ttsEngine = ttsEngine;
        _markdownCleaner = markdownCleaner;
        _loggerFactory = loggerFactory;
        _sessionGate = new SemaphoreSlim(
            Math.Max(1, _options.MaxConcurrentSessions),
            Math.Max(1, _options.MaxConcurrentSessions));
    }

    public async ValueTask<IStreamingTtsSession> CreateAsync(TtsSessionOptions sessionOptions, CancellationToken cancellationToken = default)
    {
        var timeout = TimeSpan.FromMilliseconds(Math.Max(100, _options.SessionAcquireTimeoutMilliseconds));
        if (!await _sessionGate.WaitAsync(timeout, cancellationToken))
        {
            throw new TimeoutException($"TTS capacity limit reached ({_options.MaxConcurrentSessions} active sessions).");
        }

        try
        {
            await _ttsEngine.EnsureInitializedAsync(cancellationToken);
            return new StreamingTtsSession(sessionOptions, _options, _ttsEngine, _markdownCleaner, _sessionGate, _loggerFactory.CreateLogger<StreamingTtsSession>());
        }
        catch
        {
            _sessionGate.Release();
            throw;
        }
    }

    public void Dispose() => _sessionGate.Dispose();
}