using AIEngineConnectivity.Synthesis;
using AIEngineSpeechSynthesis.Audio;
using AIEngineSpeechSynthesis.Configuration;
using AIEngineSpeechSynthesis.Core;
using AIEngineSpeechSynthesis.Streaming;
using Microsoft.Extensions.Logging;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
namespace AIEngineSpeechSynthesis.Sessions;

public sealed class StreamingTtsSession : IStreamingTtsSession
{
    public Guid TurnId { get; }
    private readonly TtsSessionOptions _sessionOptions;
    private readonly SpeechSynthesisOptions _speechSynthesisOptions;
    private readonly ITtsEngine _ttsEngine;
    private readonly TtsMarkdownCleaner _ttsMarkdownCleaner;
    private readonly SemaphoreSlim _admissionGate;
    private readonly ILogger _logger;
    private readonly TtsTextChannel _textChannel;
    private readonly TtsAudioChannel _pcm24Channel;
    private readonly Channel<TtsAudioChunk> _pcm48Output;
    private readonly CancellationTokenSource _sessionCts = new();
    private int _started;
    private int _disposed;
    internal StreamingTtsSession(TtsSessionOptions sessionOptions,
        SpeechSynthesisOptions synthesisOptions,
        ITtsEngine ttsEngine,
        TtsMarkdownCleaner markdownCleaner,
        SemaphoreSlim admissionGate,
        ILogger<StreamingTtsSession> logger)
    {
        TurnId = sessionOptions.TurnId;
        _sessionOptions = sessionOptions;
        _speechSynthesisOptions = synthesisOptions;
        _ttsEngine = ttsEngine;
        _ttsMarkdownCleaner = markdownCleaner;
        _admissionGate = admissionGate;
        _logger = logger;
        _textChannel = new TtsTextChannel(synthesisOptions.TextChannelCapacity);
        _pcm24Channel = new TtsAudioChannel(synthesisOptions.AudioChannelCapacity);
        _pcm48Output = Channel.CreateBounded<TtsAudioChunk>(
            new BoundedChannelOptions(synthesisOptions.AudioChannelCapacity)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = true,
                AllowSynchronousContinuations = false
            });
    }
    public async IAsyncEnumerable<TtsAudioChunk> SynthesizeAsync(IAsyncEnumerable<string> llmTextStream,
        [EnumeratorCancellation] CancellationToken cancellation = default)
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
            throw new InvalidOperationException($"TTS session {TurnId} has already been started.");
        using var tokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellation, _sessionCts.Token);
        var ct = tokenSource.Token;
        var producer = new TtsTextStreamProducer(_ttsMarkdownCleaner);
        var textProcessor = new EngineTextStreamProcessor(_ttsEngine);
        var audioProcessor = new TtsAudioStreamProcessor(new KokoroUpsampler24To48());
        bool completedNormally = false;
        Task pipelineTask = RunPipelineAsync(llmTextStream, producer, textProcessor, audioProcessor, ct);
        try
        {
            await foreach (var audioChunk in _pcm48Output.Reader.ReadAllAsync(ct))
            {
                yield return audioChunk;
            }
            completedNormally = true;
        }
        finally
        {
            if (!completedNormally)
            {
                Cancel();
                try { await pipelineTask; } catch (OperationCanceledException) { }
            }
        }
        if (completedNormally)
        {
            await pipelineTask;
        }
    }

    private async Task RunPipelineAsync(IAsyncEnumerable<string> llmTextStream,
       TtsTextStreamProducer producer, EngineTextStreamProcessor textProcessor,
       TtsAudioStreamProcessor audioProcessor, CancellationToken ct)
    {
        using var failureCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var stagect = failureCts.Token;
        async Task RunWithAbort(Func<Task> work)
        {
            try
            {
                await work();
            }
            catch
            {
                await failureCts.CancelAsync();
                throw;
            }
        }
        var producerTask = RunWithAbort(() =>
                producer.ProduceAsync(llmTextStream, TurnId, _textChannel, _speechSynthesisOptions.MaxClauseLength, stagect));
        var synthesisTask = RunWithAbort(() =>
                               textProcessor.ConsumeAsync(_textChannel.Reader, _pcm24Channel, _sessionOptions.VoiceId, stagect));
        var upSamplerTask = RunWithAbort(() =>
                            audioProcessor.ProcessAsync(_pcm24Channel.Reader, _pcm48Output.Writer, _sessionOptions.TargetSampleRate, stagect));
        try
        {
            await Task.WhenAll(producerTask, synthesisTask, upSamplerTask);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _pcm48Output.Writer.TryComplete();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "TTS pipeline failed for turn {TurnId}.", TurnId);
            _pcm48Output.Writer.TryComplete(ex);
            throw;
        }
    }

    public void Cancel()
    {
        if (Volatile.Read(ref _disposed) == 0)
        {
            try { _sessionCts.Cancel(); } catch { }
        }
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            try { _sessionCts.Cancel(); } catch { }
            _textChannel.TryComplete();
            _pcm24Channel.TryComplete();
            _pcm48Output.Writer.TryComplete();
            _sessionCts.Dispose();
            try { _admissionGate.Release(); } catch (ObjectDisposedException) { }
        }
        return ValueTask.CompletedTask;
    }
}