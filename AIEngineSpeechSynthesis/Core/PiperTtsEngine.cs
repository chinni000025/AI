using AIEngineConnectivity.Constants;
using AIEngineConnectivity.Synthesis;
using AIEngineSpeechSynthesis.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PiperPhonemize;
using SherpaOnnx;
using System.Diagnostics;

namespace AIEngineSpeechSynthesis.Core;

/// <summary>
/// Low-latency CPU Piper VITS TTS engine powered by Sherpa-ONNX and piper-phonemize.
/// </summary>
public sealed class PiperTtsEngine : ITtsEngine, IAsyncDisposable, IDisposable
{
    public const int SampleRate = 16_000;

    private static readonly object PhonemizerInitLock = new();
    private static bool _phonemizerInitialized;

    private readonly ITtsModelProvisioner _modelProvisioner;
    private readonly SpeechSynthesisOptions _options;
    private readonly ILogger<PiperTtsEngine> _logger;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private readonly SemaphoreSlim _synthLock = new(1, 1);
    private OfflineTts? _tts;
    private int _sampleRate = SampleRate;
    private volatile bool _initialized;
    private volatile bool _disposed;

    public int OutputSampleRate => _sampleRate;

    public PiperTtsEngine(
        ITtsModelProvisioner modelProvisioner,
        IOptions<SpeechSynthesisOptions> options,
        ILogger<PiperTtsEngine> logger)
    {
        _modelProvisioner = modelProvisioner;
        _options = options.Value;
        _logger = logger;
    }

    public async Task EnsureInitializedAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_initialized)
            return;

        await _initLock.WaitAsync(cancellationToken);
        try
        {
            if (_initialized)
                return; 

            var sw = Stopwatch.StartNew();
            var modelPaths = await _modelProvisioner.InitializeAsync(cancellationToken);
            var modelDir = Path.GetDirectoryName(modelPaths.ModelPath)
                ?? throw new InvalidOperationException($"Invalid Piper model path: {modelPaths.ModelPath}");
            var tokensPath = Path.Combine(modelDir, TTSConstants.TokensFileName);

            EnsurePhonemizerInitialized(modelPaths.VoicePath);

            var cfg = new OfflineTtsConfig();
            cfg.Model.Vits.Model = modelPaths.ModelPath;
            cfg.Model.Vits.Tokens = tokensPath;
            cfg.Model.Vits.NoiseScale = 0.667f;
            cfg.Model.Vits.NoiseScaleW = 0.8f;
            cfg.Model.Vits.LengthScale = 1.0f;
            cfg.Model.NumThreads = Math.Clamp(_options.NumThreads, 1, 4);
            cfg.Model.Provider = "cpu";
            cfg.Model.Debug = 0;

            _tts = new OfflineTts(cfg);
            _sampleRate = _tts.SampleRate > 0 ? _tts.SampleRate : SampleRate;
            _initialized = true;

            _logger.LogInformation(
                "Piper TTS engine initialized in {ElapsedMs:F0}ms (sr={SampleRate}Hz, threads={Threads}, model={ModelPath}).",
                sw.Elapsed.TotalMilliseconds, _sampleRate, cfg.Model.NumThreads, modelPaths.ModelPath);
        }
        finally
        {
            _initLock.Release();
        }
    }

    public async Task ProcessTextAsync(string text, Action<ReadOnlyMemory<float>> onAudioProduced,
        string? voiceId = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(text) || !ContainsSpeakableText(text))
            return;

        await EnsureInitializedAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        var timeoutSeconds = Math.Clamp(_options.ClauseSynthesisTimeoutSeconds, 5, 120);
        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        await _synthLock.WaitAsync(linkedCts.Token);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var tts = _tts ?? throw new InvalidOperationException("Piper TTS engine is not initialized.");
            var sw = Stopwatch.StartNew();

            var speed = Math.Clamp(_options.SpeechSpeed, 0.5f, 1.5f);
            var silenceScale = Math.Clamp(_options.SilenceScale, 0.0f, 2.0f);
            var samples = await Task.Run(() => SynthesizeBlocking(tts, text, speed, silenceScale), linkedCts.Token);
            if (samples is { Length: > 0 } && !cancellationToken.IsCancellationRequested)
            {
                onAudioProduced(samples);
                var audioMs = samples.Length * 1000.0 / _sampleRate;
                _logger.LogInformation(
                    "Piper synthesized {Chars} chars -> {AudioMs:F0}ms audio in {ElapsedMs:F0}ms (RTF {Rtf:F3}).",
                    text.Length, audioMs, sw.Elapsed.TotalMilliseconds,
                    audioMs > 0 ? sw.Elapsed.TotalMilliseconds / audioMs : 0);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            var preview = text.Length > 80 ? text[..80] : text;
            _logger.LogWarning("Piper clause synthesis timed out after {Timeout}s (chars={Chars}, text=\"{Preview}\").",
                timeoutSeconds, text.Length, preview);
            throw new TimeoutException("TTS clause synthesis timed out.");
        }
        finally
        {
            _synthLock.Release();
        }
    }

    private static float[] SynthesizeBlocking(OfflineTts tts, string text, float speed, float silenceScale)
    {
        using var phonemized = PiperPhonemizeApi.Text(text, "en-us");
        int sentenceCount = phonemized.NumSentences;
        if (sentenceCount <= 0)
            return [];

        var codepoints = new int[sentenceCount][];
        for (int i = 0; i < sentenceCount; i++)
        {
            var phonemes = phonemized.GetPhonemesAsString(i);
            var runeValues = new List<int>(phonemes.Length);
            foreach (var rune in phonemes.EnumerateRunes())
            {
                runeValues.Add(rune.Value);
            }
            codepoints[i] = runeValues.ToArray();
        }

        var genConfig = new OfflineTtsGenerationConfig
        {
            Speed = speed,
            SilenceScale = silenceScale,
            Sid = 0,
            PhonemeCodepoints = codepoints
        };

        var audio = tts.GenerateWithConfig(string.Empty, genConfig, null);
        return audio?.Samples ?? [];
    }

    private static void EnsurePhonemizerInitialized(string espeakDataDir)
    {
        if (_phonemizerInitialized)
            return;

        lock (PhonemizerInitLock)
        {
            if (_phonemizerInitialized)
                return;

            int rc = PiperPhonemizeApi.Initialize(espeakDataDir);
            if (rc <= 0)
            {
                throw new InvalidOperationException($"Failed to initialize piper-phonemize from {espeakDataDir} (rc={rc}).");
            }
            _phonemizerInitialized = true;
        }
    }

    private static bool ContainsSpeakableText(string text)
    {
        foreach (var ch in text)
        {
            if (char.IsLetterOrDigit(ch))
                return true;
        }
        return false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _synthLock.Wait();
        try
        {
            _tts?.Dispose();
            _tts = null;
        }
        finally
        {
            _synthLock.Release();
        }
        _initLock.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
