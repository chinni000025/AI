using AIEngineConnectivity.SpeechRecognition;
using AIEngineSpeechRecognition.Configuration;
using Microsoft.Extensions.Options;
using SherpaOnnx;

namespace AIEngineSpeechRecognition.Transcription;

public sealed class SherpaOnnxStreamingRecognizer : IDisposable // it was holds the system resource.
{
    private readonly ISpeechModelProvisioner _provisioner;
    private readonly SpeechRecognitionOptions _options;
    private readonly SemaphoreSlim _intializationLock = new(1, 1);
    private OnlineRecognizer? _recognizer;

    public SherpaOnnxStreamingRecognizer(ISpeechModelProvisioner provisioner,
        IOptions<SpeechRecognitionOptions> options)
    {
        _provisioner = provisioner;
        _options = options.Value;
    }

    public async Task EnsureInitializedAsync(CancellationToken cancellationToken = default)
    {
        if (_recognizer is not null)
        {
            return;
        }

        await _intializationLock.WaitAsync(cancellationToken);
        try
        {
            if (_recognizer is not null)
            {
                return;
            }

            //If the Sherpa model is not ready during allocation of resource.
            var modelPaths = await _provisioner.InitializeAsync(cancellationToken);
            var streaming = _options.Streaming;

            var config = new OnlineRecognizerConfig();
            config.FeatConfig.SampleRate = _options.TargetSampleRate; // 16Khz sampling freq.
            config.FeatConfig.FeatureDim = 80; //80 dimensional Audio features.

            config.ModelConfig.Transducer.Encoder = modelPaths.EncoderPath;
            config.ModelConfig.Transducer.Decoder = modelPaths.DecoderPath;
            config.ModelConfig.Transducer.Joiner = modelPaths.JoinerPath;
            config.ModelConfig.Tokens = modelPaths.TokensPath;
            config.ModelConfig.NumThreads = streaming.NumThreads;
            config.ModelConfig.Provider = streaming.Provider;
            config.ModelConfig.Debug = 0;

            config.DecodingMethod = streaming.DecodingMethod;
            config.EnableEndpoint = 1;
            config.Rule1MinTrailingSilence = streaming.Rule1MinTrailingSilence;
            config.Rule2MinTrailingSilence = streaming.Rule2MinTrailingSilence;
            config.Rule3MinUtteranceLength = streaming.Rule3MinUtteranceLength;

            _recognizer = new OnlineRecognizer(config);
        }
        finally
        {
            _intializationLock.Release();
        }
    }

    public OnlineStream CreateStream() => GetRecognizer().CreateStream(); //For each session.

    public bool IsReady(OnlineStream stream) => GetRecognizer().IsReady(stream);

    public void Decode(OnlineStream stream) => GetRecognizer().Decode(stream);

    public string GetResultText(OnlineStream stream) => GetRecognizer().GetResult(stream).Text ?? string.Empty;

    public bool IsEndpoint(OnlineStream stream) => GetRecognizer().IsEndpoint(stream);

    public void Reset(OnlineStream stream) => GetRecognizer().Reset(stream);

    private OnlineRecognizer GetRecognizer() =>
        _recognizer ?? throw new InvalidOperationException("SherpaOnnxStreamingRecognizer has not been initialized.");

    public void Dispose()
    {
        _recognizer?.Dispose();
        _intializationLock.Dispose();
    }
}