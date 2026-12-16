using AIEngineConnectivity.Synthesis;
using Concentus.Enums;
using Concentus.Structs;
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
        private readonly OpusEncoder _encoder;
        private readonly SemaphoreSlim _sendLock = new(1, 1);
        private readonly TaskCompletionSource<bool> _connectedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile bool _disposed;
        public WebRtcTtsAudioSender(RTCPeerConnection rTCPeerConnection)
        {
            _peerConnection = rTCPeerConnection;
            _encoder = new OpusEncoder(SampleRate, 1, OpusApplication.OPUS_APPLICATION_VOIP)
            {
                Bitrate = 32_000,
                Complexity = 5,
                UseInbandFEC = true,
                PacketLossPercent = 5,
                UseVBR = true
            };
            _peerConnection.onconnectionstatechange += OnConnectionStateChanged;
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
                bool ready = await _connectedTcs.Task.WaitAsync(handshakeTimeout.Token);
                if (!ready) return;
            }

            await _sendLock.WaitAsync(cancellationToken);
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
                        return;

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
                            await PaceAndSendFrameAsync(
                                frameBuffer, opusScratch, startTimestamp, sentFrames,
                                reanchorIfBehind: ticks => startTimestamp = ticks,
                                resetFrameCounter: () => sentFrames = 0,
                                cancellationToken);

                            sentFrames++;
                            buffered = 0;
                        }
                    }
                }

                // Flush remainder of final clause cleanly
                if (buffered > 0 && !IsTransportClosed())
                {
                    Array.Clear(frameBuffer, buffered, FrameSamples - buffered);
                    await PaceAndSendFrameAsync(
                        frameBuffer, opusScratch, startTimestamp, sentFrames,
                        reanchorIfBehind: ticks => startTimestamp = ticks,
                        resetFrameCounter: () => sentFrames = 0,
                        cancellationToken);
                    sentFrames++;
                }

                // Emit 40ms of silence at end-of-turn so browser PLC/jitter buffer decays cleanly
                if (!IsTransportClosed())
                {
                    Array.Clear(frameBuffer);
                    for (int i = 0; i < 2; i++)
                    {
                        await PaceAndSendFrameAsync(
                            frameBuffer, opusScratch, startTimestamp, sentFrames,
                            reanchorIfBehind: ticks => startTimestamp = ticks,
                            resetFrameCounter: () => sentFrames = 0,
                            cancellationToken);
                        sentFrames++;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                SendSilenceOnInterrupt();
                throw;
            }
            finally
            {
                _encoder.ResetState();
                _sendLock.Release();
            }
        }

        private async Task PaceAndSendFrameAsync(float[] frameBuffer, byte[] opusScratch,
            long startTimestamp, long sentFrames, Action<long> reanchorIfBehind, Action resetFrameCounter,
            CancellationToken cancellationToken)
        {
            double targetElapsedMs = sentFrames * 20.0;
            double actualElapsedMs = Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
            double deltaMs = targetElapsedMs - actualElapsedMs;

            // If Kokoro synthesis paused > 120ms between clauses, re-anchor clock instead of bursting packets
            if (deltaMs < -120.0)
            {
                reanchorIfBehind(Stopwatch.GetTimestamp());
                resetFrameCounter();
                deltaMs = 0;
            }

            if (deltaMs >= 4.0)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(deltaMs), cancellationToken);
            }

            if (IsTransportClosed() || cancellationToken.IsCancellationRequested)
                return;

            int encodedLength = _encoder.Encode(frameBuffer, FrameSamples, opusScratch, opusScratch.Length);
            if (encodedLength > 0)
            {
                var packet = opusScratch.AsSpan(0, encodedLength).ToArray();
                _peerConnection.SendAudio(FrameSamples, packet);
            }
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
                _sendLock.Dispose();
            }
            return ValueTask.CompletedTask;
        }
    }
}
