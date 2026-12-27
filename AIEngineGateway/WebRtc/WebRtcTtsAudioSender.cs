using AIEngineConnectivity.Synthesis;
using Concentus;
using Concentus.Enums;
using SIPSorcery.Net;
using System.Diagnostics;
#nullable disable
namespace AIEngineGateway.WebRtc
{
    public class WebRtcTtsAudioSender
    {
        private const int SampleRate = 48_000;
        private const int FrameSamples = 960;
        private const int MaxOpusPacketBytes = 1276;
        private readonly RTCPeerConnection _peerConnection;
        private readonly IOpusEncoder _encoder;
        private readonly ILogger _logger;
        private readonly SemaphoreSlim _sendLock = new(1, 1);
        private readonly TaskCompletionSource<bool> _connectedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile bool _disposed;
        public WebRtcTtsAudioSender(RTCPeerConnection rTCPeerConnection, ILogger logger = null)
        {
            _peerConnection = rTCPeerConnection;
            _logger = logger;
            _encoder = OpusCodecFactory.CreateEncoder(SampleRate, 1, OpusApplication.OPUS_APPLICATION_VOIP);
            _encoder.Bitrate = 32_000;
            _encoder.Complexity = 5;
            _encoder.UseInbandFEC = true;
            _encoder.PacketLossPercent = 5;
            _encoder.UseVBR = true;
            _peerConnection.onconnectionstatechange += OnConnectionStateChanged;
            if (_peerConnection.connectionState == RTCPeerConnectionState.connected)
            {
                _connectedTcs.TrySetResult(true);
            }
            else if (_peerConnection.connectionState is RTCPeerConnectionState.closed or RTCPeerConnectionState.failed)
            {
                _connectedTcs.TrySetResult(false);
            }
        }

        private void OnConnectionStateChanged(RTCPeerConnectionState state)
        {
            if (state == RTCPeerConnectionState.connected)
            {
                _connectedTcs.TrySetResult(true);
            }
            else if (state is RTCPeerConnectionState.closed or RTCPeerConnectionState.failed)
            {
                _connectedTcs.TrySetResult(false);
            }
        }

        public async Task SendStreamAsync(IAsyncEnumerable<TtsAudioChunk> audioChunks, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            // Wait briefly if DTLS handshake is still finishing right after /offer
            if (!_connectedTcs.Task.IsCompleted)
            {
                using var handshakeTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                handshakeTimeout.CancelAfter(TimeSpan.FromSeconds(5));
                try
                {
                    bool ready = await _connectedTcs.Task.WaitAsync(handshakeTimeout.Token);
                    if (!ready)
                    {
                        _logger?.LogWarning("WebRTC TTS send skipped: peer connection closed or failed before connecting (state={State}).",
                            _peerConnection.connectionState);
                        return;
                    }
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    _logger?.LogWarning("WebRTC TTS send skipped: timed out waiting for peer connection to connect (state={State}).",
                        _peerConnection.connectionState);
                    return;
                }
            }

            if (IsTransportClosed())
            {
                _logger?.LogWarning("WebRTC TTS send skipped: audio transport is closed (peerClosed={PeerClosed}, hasAudioStream={HasStream}, streamClosed={StreamClosed}).",
                    _peerConnection.IsClosed, _peerConnection.AudioStream is not null, _peerConnection.AudioStream?.IsClosed);
                return;
            }

            var formatLabel = _peerConnection.AudioStream?.NegotiatedFormat.ToString() ?? "none";
            _logger?.LogInformation("WebRTC TTS send started (state={State}, format={Format}).",
                _peerConnection.connectionState, formatLabel);

            await _sendLock.WaitAsync(cancellationToken);
            long totalFramesSent = 0;
            long totalBytesSent = 0;
            try
            {
                _encoder.ResetState();

                var frameBuffer = new float[FrameSamples];
                int buffered = 0;
                var opusScratch = new byte[MaxOpusPacketBytes];

                long startTimestamp = Stopwatch.GetTimestamp();
                long sentFrames = 0;

                await foreach (var chunk in audioChunks.WithCancellation(cancellationToken))
                {
                    if (IsTransportClosed())
                    {
                        _logger?.LogWarning("WebRTC TTS send aborted mid-stream: transport closed after {Frames} frames.", totalFramesSent);
                        return;
                    }

                    if (chunk.Samples.IsEmpty)
                        continue;

                    int offset = 0;
                    int total = chunk.Samples.Length;

                    while (offset < total)
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        int copyCount = Math.Min(FrameSamples - buffered, total - offset);
                        chunk.Samples.Span.Slice(offset, copyCount).CopyTo(frameBuffer.AsSpan(buffered));
                        buffered += copyCount;
                        offset += copyCount;

                        if (buffered == FrameSamples)
                        {
                            int sentBytes = await PaceAndSendFrameAsync(
                                frameBuffer, opusScratch, startTimestamp, sentFrames,
                                reanchorIfBehind: ticks => startTimestamp = ticks,
                                resetFrameCounter: () => sentFrames = 0,
                                cancellationToken);
                            if (sentBytes > 0)
                            {
                                totalFramesSent++;
                                totalBytesSent += sentBytes;
                            }

                            sentFrames++;
                            buffered = 0;
                        }
                    }
                }

                // Flush remainder of final clause cleanly
                if (buffered > 0 && !IsTransportClosed())
                {
                    Array.Clear(frameBuffer, buffered, FrameSamples - buffered);
                    int sentBytes = await PaceAndSendFrameAsync(
                        frameBuffer, opusScratch, startTimestamp, sentFrames,
                        reanchorIfBehind: ticks => startTimestamp = ticks,
                        resetFrameCounter: () => sentFrames = 0,
                        cancellationToken);
                    if (sentBytes > 0)
                    {
                        totalFramesSent++;
                        totalBytesSent += sentBytes;
                    }
                    sentFrames++;
                }

                // Emit 40ms of silence at end-of-turn so browser PLC/jitter buffer decays cleanly
                if (!IsTransportClosed())
                {
                    Array.Clear(frameBuffer);
                    for (int i = 0; i < 2; i++)
                    {
                        int sentBytes = await PaceAndSendFrameAsync(
                            frameBuffer, opusScratch, startTimestamp, sentFrames,
                            reanchorIfBehind: ticks => startTimestamp = ticks,
                            resetFrameCounter: () => sentFrames = 0,
                            cancellationToken);
                        if (sentBytes > 0)
                        {
                            totalFramesSent++;
                            totalBytesSent += sentBytes;
                        }
                        sentFrames++;
                    }
                }
                _logger?.LogInformation("WebRTC TTS send completed: {Frames} Opus frames ({Bytes} bytes).", totalFramesSent, totalBytesSent);
            }
            catch (OperationCanceledException)
            {
                _logger?.LogInformation("WebRTC TTS send canceled after {Frames} Opus frames ({Bytes} bytes).", totalFramesSent, totalBytesSent);
                SendSilenceOnInterrupt();
                throw;
            }
            finally
            {
                _encoder.ResetState();
                _sendLock.Release();
            }
        }

        private async Task<int> PaceAndSendFrameAsync(float[] frameBuffer, byte[] opusScratch,
            long startTimestamp, long sentFrames, Action<long> reanchorIfBehind, Action resetFrameCounter,
            CancellationToken cancellationToken)
        {
            // Send first 2 frames (40ms) immediately as a small NetEQ jitter-buffer prefill
            double targetElapsedMs = sentFrames < 2 ? 0 : (sentFrames - 1) * 20.0;
            double actualElapsedMs = Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
            double deltaMs = targetElapsedMs - actualElapsedMs;

            // If Kokoro synthesis paused > 120ms between clauses, re-anchor clock instead of bursting packets
            if (deltaMs < -120.0)
            {
                reanchorIfBehind(Stopwatch.GetTimestamp());
                resetFrameCounter();
                deltaMs = 0;
            }

            if (deltaMs >= 14.0)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(1.0, deltaMs - 2.0)), cancellationToken);
            }

            if (IsTransportClosed() || cancellationToken.IsCancellationRequested)
                return 0;

            int encodedLength = _encoder.Encode(frameBuffer, FrameSamples, opusScratch, opusScratch.Length);
            if (encodedLength > 0)
            {
                var packet = opusScratch.AsSpan(0, encodedLength).ToArray();
                _peerConnection.SendAudio(FrameSamples, packet);
                return encodedLength;
            }
            return 0;
        }

        private void SendSilenceOnInterrupt()
        {
            try
            {
                if (IsTransportClosed()) return;
                _encoder.ResetState();
                Span<float> silence = stackalloc float[FrameSamples];
                silence.Clear();
                Span<byte> opusScratch = stackalloc byte[MaxOpusPacketBytes];
                int len = _encoder.Encode(silence, FrameSamples, opusScratch, opusScratch.Length);
                if (len > 0)
                {
                    _peerConnection.SendAudio(FrameSamples, opusScratch[..len].ToArray());
                }
            }
            catch
            {
            }
        }

        private bool IsTransportClosed() =>
            _disposed || _peerConnection.IsClosed || _peerConnection.AudioStream is null || _peerConnection.AudioStream.IsClosed;

        public ValueTask DisposeAsync()
        {
            if (!_disposed)
            {
                _disposed = true;
                _peerConnection.onconnectionstatechange -= OnConnectionStateChanged;
                _connectedTcs.TrySetResult(false);
            }
            return ValueTask.CompletedTask;
        }
    }
}
