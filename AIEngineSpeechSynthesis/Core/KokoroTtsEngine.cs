using AIEngineConnectivity.Synthesis;
using AIEngineSpeechSynthesis.Configuration;
using KokoroSharp;
using KokoroSharp.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Collections.Concurrent;
using System.Threading.Channels;

namespace AIEngineSpeechSynthesis.Core;

/// <summary>
/// Kokoro Engine for TTS.
/// </summary>

public sealed class KokoroTtsEngine : ITtsEngine, IAsyncDisposable, IDisposable
{
    public const int SampleRate = 24_000;

    private sealed class KokoroWorker : IDisposable
    {
        public KokoroWavSynthesizer Synthesizer { get; }
        public KokoroWorker(KokoroWavSynthesizer synthesizer) => Synthesizer = synthesizer;
        public void Dispose() => Synthesizer.Dispose();
    }

    private readonly ITtsModelProvisioner _modelProvisioner;
    private readonly SpeechSynthesisOptions _options;
    private readonly ILogger<KokoroTtsEngine> _logger;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private readonly Channel<KokoroWorker> _TtsEngineWorker;
    private readonly ConcurrentDictionary<string, KokoroVoice> _voiceCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<KokoroWorker> _allWorkers = new();
    private volatile bool _initialized;
    private volatile bool _disposed;

    public KokoroTtsEngine(ITtsModelProvisioner modelProvisioner, IOptions<SpeechSynthesisOptions> options,
        ILogger<KokoroTtsEngine> logger)
    {
        _modelProvisioner = modelProvisioner;
        _options = options.Value;
        _logger = logger;

        int workerCount = Math.Clamp(_options.MaxWorkerInstance, 1, 8);
        _TtsEngineWorker = Channel.CreateBounded<KokoroWorker>(new BoundedChannelOptions(workerCount)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = false,
            SingleWriter = false
        });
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

            var modelPaths = await _modelProvisioner.InitializeAsync(cancellationToken);
            int workerCount = Math.Clamp(_options.MaxWorkerInstance, 1, 8);

            for (int i = 0; i < workerCount; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var synth = KokoroWavSynthesizer.LoadModel(modelPaths.ModelPath);
                var worker = new KokoroWorker(synth);
                _allWorkers.Add(worker);
                await _TtsEngineWorker.Writer.WriteAsync(worker, cancellationToken);
            }

            // Pre-cache default voice
            var defaultVoice = _options.DefaultVoice;
            _voiceCache.TryAdd(defaultVoice, KokoroVoiceManager.GetVoice(defaultVoice));

            _initialized = true;
            _logger.LogInformation("Kokoro TTS engine initialized with {WorkerCount} worker(s) from {ModelPath}.",
                workerCount, modelPaths.ModelPath);
        }
        finally
        {
            _initLock.Release();
        }
    }

    public async Task ProcessTextAsync(string text, Action<ReadOnlyMemory<float>> onAudioProduced,
        string? voiceId = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;

        await EnsureInitializedAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        var resolvedVoiceName = string.IsNullOrWhiteSpace(voiceId) ? _options.DefaultVoice : voiceId;
        var voice = _voiceCache.GetOrAdd(resolvedVoiceName, name => KokoroVoiceManager.GetVoice(name));
        var worker = await _TtsEngineWorker.Reader.ReadAsync(cancellationToken);
        var doneTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var workerReturned = 0;

        void ReleaseWorker()
        {
            if (Interlocked.Exchange(ref workerReturned, 1) == 0 && !_disposed)
            {
                _TtsEngineWorker.Writer.TryWrite(worker);
            }
        }

        try
        {
            worker.Synthesizer.Synthesize(
                text,
                voice,
                samples =>
                {
                    if (!cancellationToken.IsCancellationRequested)
                    {
                        onAudioProduced(samples);
                    }
                },
                () =>
                {
                    doneTcs.TrySetResult();
                    ReleaseWorker();
                });

            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Clamp(_options.ClauseSynthesisTimeoutSeconds, 5, 120)));
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
            await doneTcs.Task.WaitAsync(linkedCts.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("Kokoro clause synthesis timed out after {Timeout}s.", _options.ClauseSynthesisTimeoutSeconds);
            throw new TimeoutException("TTS clause synthesis timed out.");
        }
        catch (Exception ex)
        {
            ReleaseWorker();
            _logger.LogError(ex, "Kokoro TTS synthesis failed.");
            throw;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _TtsEngineWorker.Writer.TryComplete();
        foreach (var worker in _allWorkers)
        {
            worker.Dispose();
        }
        _allWorkers.Clear();
        _initLock.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}