using AIEngineConnectivity.Constants;
using AIEngineConnectivity.SpeechRecognition;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;
using System.Threading.Channels;
namespace AIEngineGateway.WebRtc;

public sealed class WebRtcAudioIngress
{
    private readonly record struct QueuedRtpAudio(byte[] Payload, AudioPacketMetadata Metadata);
    public static async Task<(RTCPeerConnection peerConnection, WebRtcTtsAudioSender ttsSender, string sdpAnswer)>
        CreateReceiverPeerAsync(string sdpOffer, IStreamingSttSession session,
                                ILogger<WebRtcAudioIngress> logger, CancellationToken cancellationToken = default)
    {
        var config = new RTCConfiguration
        {
            iceServers = new List<RTCIceServer>
            {
                new RTCIceServer { urls = WebRTC.STUNServer }
            }
        };

        var peerConnection = new RTCPeerConnection(config);

        // Add audio track for Opus 48kHz RecvOnly
        var audioFormat = new AudioFormat(111, "opus", 48000, 2, "minptime=10;useinbandfec=1");
        var audioTrack = new MediaStreamTrack(audioFormat, MediaStreamStatusEnum.SendRecv);
        peerConnection.addTrack(audioTrack);
        var ttsSender = new WebRtcTtsAudioSender(peerConnection, logger);

        // Single-reader FIFO channel preserves strict RTP packet order for stateful Opus decoding
        var ingressChannel = Channel.CreateBounded<QueuedRtpAudio>(new BoundedChannelOptions(256)
        {
            SingleWriter = false,
            SingleReader = true,
            FullMode = BoundedChannelFullMode.DropOldest
        });

        using var reg = cancellationToken.Register(() => ingressChannel.Writer.TryComplete());

        peerConnection.onconnectionstatechange += state =>
        {
            if (state is RTCPeerConnectionState.closed or RTCPeerConnectionState.failed)
            {
                ingressChannel.Writer.TryComplete();
            }
        };

        peerConnection.OnRtpPacketReceived += (_, mediaType, rtpPacket) =>
        {
            if (mediaType != SDPMediaTypesEnum.audio || rtpPacket.Payload is not { Length: > 0 })
            {
                return;
            }

            // Copy payload synchronously before SIPSorcery reuses its receive buffer
            var payloadCopy = new byte[rtpPacket.Payload.Length];
            Buffer.BlockCopy(rtpPacket.Payload, 0, payloadCopy, 0, payloadCopy.Length);

            var metadata = new AudioPacketMetadata(rtpPacket.Header.PayloadType, rtpPacket.Header.Timestamp,
                rtpPacket.Header.MarkerBit == 1, DateTimeOffset.UtcNow);

            ingressChannel.Writer.TryWrite(new QueuedRtpAudio(payloadCopy, metadata));
        };

        // Dedicated ordered consumer loop for this WebRTC p2p.
        _ = Task.Run(async () =>
        {
            try
            {
                await foreach (var packet in ingressChannel.Reader.ReadAllAsync(cancellationToken))
                {
                    await session.PushEncodedAudioPacketAsync(packet.Payload, packet.Metadata, cancellationToken);
                }
            }
            catch (OperationCanceledException)
            {
                // Expected on session close
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "WebRTC audio ingress loop failed for session {SessionId}", session.SessionId);
            }
        }, CancellationToken.None);

        var offerInit = new RTCSessionDescriptionInit
        {
            type = RTCSdpType.offer,
            sdp = sdpOffer
        };

        var result = peerConnection.setRemoteDescription(offerInit);
        if (result != SetDescriptionResultEnum.OK)
        {
            await ttsSender.DisposeAsync();
            ingressChannel.Writer.TryComplete();
            peerConnection.Close("Invalid SDP offer");
            logger.LogError("Failed to set remote WebRTC description: {Result}", result);
            throw new InvalidOperationException($"Failed to set remote WebRTC description: {result}");
        }

        var answer = peerConnection.createAnswer();
        await peerConnection.setLocalDescription(answer);

        // Wait briefly for local ICE candidates so the SDP answer includes host/srflx candidates ( Server Reflexive Candidates).   
        if (peerConnection.iceGatheringState != RTCIceGatheringState.complete)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnGatheringChange(RTCIceGatheringState state)
            {
                if (state == RTCIceGatheringState.complete)
                {
                    tcs.TrySetResult(true);
                }
            }

            peerConnection.onicegatheringstatechange += OnGatheringChange;
            try
            {
                await Task.WhenAny(tcs.Task, Task.Delay(800, cancellationToken));
            }
            finally
            {
                peerConnection.onicegatheringstatechange -= OnGatheringChange;
            }
        }

        var finalSdp = peerConnection.localDescription?.sdp?.ToString() ?? answer.sdp;
        return (peerConnection, ttsSender, finalSdp);
    }
}