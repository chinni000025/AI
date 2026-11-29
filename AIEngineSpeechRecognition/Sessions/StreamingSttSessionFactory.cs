using AIEngineConnectivity.SpeechRecognition;
using AIEngineSpeechRecognition.Configuration;
using AIEngineSpeechRecognition.Transcription;
using Microsoft.Extensions.Options;

namespace AIEngineSpeechRecognition.Sessions;

public sealed class StreamingSttSessionFactory : IStreamingSttSessionFactory
{
    private readonly SpeechRecognitionOptions _options;
    private readonly SherpaOnnxStreamingRecognizer _recognizer;

    public StreamingSttSessionFactory(IOptions<SpeechRecognitionOptions> options,
        SherpaOnnxStreamingRecognizer recognizer)
    {
        _options = options.Value;
        _recognizer = recognizer;
    }

    public async ValueTask<IStreamingSttSession> CreateAsync(SttSessionOptions sessionOptions,
        CancellationToken cancellationToken = default)
    {
        await _recognizer.EnsureInitializedAsync(cancellationToken);
        return new StreamingSttSession(sessionOptions.SessionId, _options, _recognizer);
    }
}