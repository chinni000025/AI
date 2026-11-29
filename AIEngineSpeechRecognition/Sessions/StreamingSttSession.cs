using AIEngineConnectivity.SpeechRecognition;
using AIEngineSpeechRecognition.Audio;
using AIEngineSpeechRecognition.Configuration;
using AIEngineSpeechRecognition.Transcription;
using SherpaOnnx;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace AIEngineSpeechRecognition.Sessions;

public sealed partial class StreamingSttSession : IStreamingSttSession
{
    public Guid SessionId { get; }

    private readonly SpeechRecognitionOptions _options;
    private readonly OpusAudioDecoder _decoder;
    private readonly StreamingAudioResampler _resampler;
    private readonly SherpaOnnxStreamingRecognizer _recognizer;
    private readonly OnlineStream _stream;

    private readonly Channel<TranscriptEventDto> _channel;
    private readonly float[] _decodeFloatBuffer = new float[48000 * 120 / 1000];   // up to 120ms @ 48kHz
    private readonly float[] _resampleFloatBuffer = new float[16000 * 120 / 1000]; // up to 120ms @ 16kHz
    private readonly float[] _frame320Buffer = new float[320];   // exact 20ms @ 16kHz fast path because webRTC will arrive on 20ms of time.

    private readonly SemaphoreSlim _processingLock = new(1, 1);

    private long _utteranceId = 1;
    private long _revision = 0;
    private string _lastEmittedText = string.Empty;
    private long _lastInterimEmitTicks = 0;
    private bool _inputCompleted = false;
    private bool _disposed = false;

    public StreamingSttSession(Guid sessionId, SpeechRecognitionOptions options, SherpaOnnxStreamingRecognizer recognizer)
    {
        SessionId = sessionId;
        _options = options;
        _recognizer = recognizer;
        _stream = recognizer.CreateStream();
        _decoder = new OpusAudioDecoder(options.InputSampleRate, options.Channels);
        _resampler = new StreamingAudioResampler(options.InputSampleRate, options.TargetSampleRate);

        _channel = Channel.CreateBounded<TranscriptEventDto>(new BoundedChannelOptions(64)
        {
            SingleWriter = true,
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait
        });
    }

    public async ValueTask PushEncodedAudioPacketAsync(ReadOnlyMemory<byte> payload,
        AudioPacketMetadata metadata, CancellationToken cancellationToken = default)
    {
        await _processingLock.WaitAsync(cancellationToken);
        try
        {
            if (_disposed || _inputCompleted)
            {
                return;
            }

            // 1. Decode Opus 48kHz -> mono Float32 because we are getting compressed opus audio data.
            int decodedSamples = _decoder.DecodeToFloat(payload.Span, _decodeFloatBuffer);
            if (decodedSamples <= 0)
            {
                return;
            }

            // 2. Resample 48kHz -> 16kHz  or 3:1 downsampling Ratio
            int resampledSamples = _resampler.Resample3To1(_decodeFloatBuffer.AsSpan(0, decodedSamples), _resampleFloatBuffer);

            if (resampledSamples <= 0)
            {
                return;
            }

            // 3. Pass exact sample slice to sherpa-onnx avoiding trailing zeros from oversized buffer
            float[] samplesToFeed;
            if (resampledSamples == _frame320Buffer.Length)
            {
                _resampleFloatBuffer.AsSpan(0, 320).CopyTo(_frame320Buffer);
                samplesToFeed = _frame320Buffer;
            }
            else
            {
                samplesToFeed = _resampleFloatBuffer.AsSpan(0, resampledSamples).ToArray();
            }

            _stream.AcceptWaveform(_options.TargetSampleRate, samplesToFeed);

            // 4. Incremental frame-by-frame transducer decoding
            while (_recognizer.IsReady(_stream))
            {
                _recognizer.Decode(_stream);
            }

            var text = NormalizeTranscript(_recognizer.GetResultText(_stream));
            var isEndpoint = _recognizer.IsEndpoint(_stream);

            if (isEndpoint) //if the current context is ended has to be reset the revision and other things.
            {
                // Will push to the Queue for the final trascript.
                if (!string.IsNullOrWhiteSpace(text))
                {
                    _revision++;
                    await _channel.Writer.WriteAsync(new TranscriptEventDto(SessionId, _utteranceId,
                                                _revision, text, IsFinal: true, DateTimeOffset.UtcNow, Language: "en"), cancellationToken);
                }

                _recognizer.Reset(_stream);
                _utteranceId++;
                _revision = 0;
                _lastEmittedText = string.Empty;
                _lastInterimEmitTicks = 0;
            }
            else if (!string.IsNullOrWhiteSpace(text) &&
                     !string.Equals(text, _lastEmittedText, StringComparison.Ordinal))
            {
                //Partial Transcript.
                long nowTicks = Environment.TickCount64; // Number of milli seconds are elapsed.
                if (nowTicks - _lastInterimEmitTicks >= _options.Streaming.InterimMinEmitIntervalMilliseconds)
                {
                    _lastEmittedText = text;
                    _lastInterimEmitTicks = nowTicks;
                    _revision++;

                    await _channel.Writer.WriteAsync(new TranscriptEventDto(SessionId, _utteranceId, _revision,
                                                text, IsFinal: false, DateTimeOffset.UtcNow, Language: "en"), cancellationToken);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on session cancellation
        }
        finally
        {
            _processingLock.Release();
        }
    }

    public IAsyncEnumerable<TranscriptEventDto> ReadTranscriptsAsync(CancellationToken cancellationToken = default)
    {
        return _channel.Reader.ReadAllAsync(cancellationToken);
    }

    public async ValueTask CompleteInputAsync(CancellationToken cancellationToken = default)
    {
        await _processingLock.WaitAsync(cancellationToken);
        try
        {
            if (_disposed || _inputCompleted)
            {
                return;
            }

            _inputCompleted = true;

            // Feed 1.5s of tail silence so the transducer flushes the final buffered word
            var tailPadding = new float[(int)(_options.TargetSampleRate * 1.5f)];
            _stream.AcceptWaveform(_options.TargetSampleRate, tailPadding);
            _stream.InputFinished();

            while (_recognizer.IsReady(_stream))
            {
                _recognizer.Decode(_stream);
            }

            var finalText = NormalizeTranscript(_recognizer.GetResultText(_stream));
            if (!string.IsNullOrWhiteSpace(finalText))
            {
                _revision++;
                await _channel.Writer.WriteAsync(new TranscriptEventDto(SessionId, _utteranceId, _revision,
                                        finalText, IsFinal: true, DateTimeOffset.UtcNow, Language: "en"), cancellationToken);
            }

            _channel.Writer.TryComplete();
        }
        catch (OperationCanceledException)
        {
            _channel.Writer.TryComplete();
        }
        finally
        {
            _processingLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _processingLock.WaitAsync();
        try
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _channel.Writer.TryComplete();
            _stream.Dispose();
            _decoder.Dispose();
        }
        finally
        {
            _processingLock.Release();
            _processingLock.Dispose();
        }
    }

    private static string NormalizeTranscript(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        return MultiSpaceRegex().Replace(raw.Trim(), " ");
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiSpaceRegex();
}