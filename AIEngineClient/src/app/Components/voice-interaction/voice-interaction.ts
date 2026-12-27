import { ChangeDetectionStrategy, ChangeDetectorRef, Component, ElementRef, NgZone, OnDestroy, OnInit, ViewChild } from '@angular/core';
import { Router } from '@angular/router';
import { MarkdownModule } from 'ngx-markdown';
import { Subject, takeUntil } from 'rxjs';
import { ThemeService } from '../../services/theme.service';
import { SignalRService } from '../../services/signalr-service';
import { ChatService } from '../../services/chat-service';
import { TokenService } from '../../services/token-service';
import { CatalogProvider, EngineConstants, EngineRoutes, HubConfiguration, HubEndpoints, WebRTC } from '../../services/engine-route-constants';
import { SttSessionService } from '../../services/STT/stt-session.service';
import { SttMicrophoneService } from '../../services/STT/stt-microphone.service';
import { SttWebRtcService } from '../../services/STT/stt-webrtc.service';
import { SttTranscriptStore } from '../../services/STT/stt-transcript-store';
import { SttError, SttSessionState, SttTranscriptEvent } from '../../models/stt.models';

export type VoiceInteractionPhase =
    | 'initializing'
    | 'listening'
    | 'processing'
    | 'speaking'
    | 'idle'
    | 'error';

@Component({
    selector: 'app-voice-interaction',
    imports: [MarkdownModule],
    templateUrl: './voice-interaction.html',
    styleUrl: './voice-interaction.css',
    changeDetection: ChangeDetectionStrategy.OnPush
})
export class VoiceInteraction implements OnInit, OnDestroy {

    @ViewChild('remoteTtsAudio') private remoteTtsAudioRef?: ElementRef<HTMLAudioElement>;
    @ViewChild('blueprintScroll') private blueprintScrollRef?: ElementRef<HTMLDivElement>;
    private selectedModel = '';
    private selectedProvider = '';
    private projectId: string | null = null;
    private turnAbortController: AbortController | null = null;
    private autoTurnTimerId: any = null;
    private finishTailTimerId: any = null;
    private lastSubmittedUtteranceCount = 0;
    private latestFinalizedUtterances: string[] = [];
    private remoteAudioStream: MediaStream | null = null;
    private remoteAudioSource: MediaStreamAudioSourceNode | null = null;
    private remoteAnalyserNode: AnalyserNode | null = null;
    private remoteTimeDataBuffer: Uint8Array<ArrayBuffer> | null = null;
    readonly rulerTicks: readonly number[] = Array.from({ length: 30 }, (_, i) => i + 1);
    waveformBars: number[] = Array.from({ length: 28 }, () => 18);
    coreVoiceBars: number[] = [28, 45, 70, 92, 70, 45, 28];

    sttState: SttSessionState = 'idle';
    sttError: SttError | null = null;
    sttConnectionState: RTCPeerConnectionState = 'new';
    micPermissionStatus: 'checking' | 'granted' | 'denied' = 'checking';
    signalRConnected = false;

    activeSttSessionId: string | null = null;
    sttFinalText = '';
    sttInterimText = '';
    utteranceCount = 0;

    // Future TTS / Conversational Voice state hooks
    isTtsEnabled = true;
    isAutoContinue = true;
    isAiSpeaking = false;
    isProcessingResponse = false;
    aiResponseText = '';
    typedPrompt = '';

    // Live HUD Audio & Telemetry state
    isMuted = false;
    isUserSpeaking = false;
    voiceEnergy = 0;
    audioLevelPercent = 0;
    elapsedSeconds = 0;
    activeTickNumber = 1;
    currentTimeFormatted = '';
    currentMonthLabel = '';
    currentDateDay = '';
    oscilloscopePath = 'M 0 32 L 280 32';
    ttsWavePath = 'M 0 32 L 280 32';
    voiceRibbonPrimary = 'M 0 22 L 560 22';
    voiceRibbonSecondary = 'M 0 22 L 560 22';

    private readonly destroy$ = new Subject<void>();
    private returnConversationId: string | null = null;
    private existingPromptText = '';
    private sttOperationId = 0;
    private isSttStarting = false;
    private accumulatedFinalPrefix = '';

    private interimStreamTimer: any = null;
    private targetInterimWords: string[] = [];
    private displayedInterimWords: string[] = [];

    private clockTimerId: any = null;
    private animationFrameId: number | null = null;
    private audioContext: AudioContext | null = null;
    private analyserNode: AnalyserNode | null = null;
    private freqDataBuffer: Uint8Array<ArrayBuffer> | null = null;
    private timeDataBuffer: Uint8Array<ArrayBuffer> | null = null;
    private smoothedBars: number[] = Array.from({ length: 28 }, () => 12);
    private smoothedEnergy = 0;
    private speakingHangoverUntilMs = 0;
    private lastHudFrameMs = 0;
    private ttsWavePhase = 0;

    constructor(
        public themeService: ThemeService,
        private router: Router,
        private cdr: ChangeDetectorRef,
        private ngZone: NgZone,
        private signalr: SignalRService,
        private chatService: ChatService,
        private tokenService: TokenService,
        private sttSessionService: SttSessionService,
        private sttMicrophoneService: SttMicrophoneService,
        private sttWebRtcService: SttWebRtcService,
        private sttTranscriptStore: SttTranscriptStore
    ) {
        const navState = history.state as {
            conversationId?: string | null;
            existingPromptText?: string | null;
            model?: string | null;
            provider?: string | null;
            projectId?: string | null;
        } | null;
        this.returnConversationId = navState?.conversationId ?? null;
        this.existingPromptText = (navState?.existingPromptText ?? '').toString();
        this.selectedModel = (navState?.model ?? '').toString();
        this.selectedProvider = (navState?.provider ?? '').toString();
        this.projectId = navState?.projectId ?? null;
    }

    ngOnInit(): void {
        this.updateClockReadout();
        this.startTimers();
        this.ensureSignalRConnection();
        this.subscribeToSttStreams();

        this.sttTranscriptStore.reset();
        this.sttSessionService.reset();

        // Automatically prefetch mic + WebRTC peer connection on entry
        void this.startVoiceSession();
        if (!this.selectedModel || !this.selectedProvider) {
            this.chatService.getModels()
                .pipe(takeUntil(this.destroy$))
                .subscribe({
                    next: (catalog: CatalogProvider[]) => {
                        this.selectedProvider = this.selectedProvider || catalog?.[0]?.name || '';
                        this.selectedModel = this.selectedModel || catalog?.[0]?.models?.[0]?.value || '';
                    }
                });
        }
    }

    ngOnDestroy(): void {
        this.clearAutoTurnTimer();
        this.clearFinishTailTimer();
        this.turnAbortController?.abort();
        this.turnAbortController = null;
        this.stopVoiceListening();
        this.sttTranscriptStore.reset();
        this.sttSessionService.reset();
        this.teardownAudioAnalyser();
        this.clearInterimStream();
        if (this.clockTimerId) {
            clearInterval(this.clockTimerId);
            this.clockTimerId = null;
        }
        this.signalr.unsubscribeHub(HubEndpoints.NotificationHub, EngineConstants.TranscriptReceived);
        this.destroy$.next();
        this.destroy$.complete();
    }

    get interactionPhase(): VoiceInteractionPhase {
        if (this.isAiSpeaking) {
            return 'speaking';
        }
        if (this.isProcessingResponse) {
            return 'processing';
        }
        switch (this.sttState) {
            case 'requesting-permission':
            case 'connecting':
            case 'reconnecting':
            case 'stopping':
                return 'initializing';
            case 'listening':
                return 'listening';
            case 'error':
                return 'error';
            case 'idle':
            default:
                return 'idle';
        }
    }

    get isBusyInitializing(): boolean {
        return (
            this.sttState === 'requesting-permission' ||
            this.sttState === 'connecting' ||
            this.sttState === 'reconnecting' ||
            this.sttState === 'stopping'
        );
    }

    get hasTranscript(): boolean {
        return !!(this.sttFinalText.trim() || this.sttInterimText.trim());
    }

    get hasUnsentSpeech(): boolean {
        const unsentFinals = this.latestFinalizedUtterances
            .slice(this.lastSubmittedUtteranceCount)
            .join(' ')
            .trim();
        return Boolean(unsentFinals || this.sttInterimText.trim());
    }

    get wordCount(): number {
        const combined = `${this.sttFinalText} ${this.sttInterimText}`.trim();
        return combined ? combined.split(/\s+/).length : 0;
    }

    get shortSessionCode(): string {
        return this.activeSttSessionId ? this.activeSttSessionId.slice(0, 8).toUpperCase() : 'STANDBY';
    }

    get formattedDuration(): string {
        const mins = Math.floor(this.elapsedSeconds / 60);
        const secs = this.elapsedSeconds % 60;
        return `${mins < 10 ? '0' + mins : mins}:${secs < 10 ? '0' + secs : secs}`;
    }

    get audioGaugeOffset(): number {
        const circumference = 264;
        const clamped = this.isMuted ? 0 : Math.max(0, Math.min(100, this.audioLevelPercent));
        return circumference - (circumference * clamped) / 100;
    }

    get durationArcOffset(): number {
        const circumference = 327;
        const fraction = (this.elapsedSeconds % 60) / 60;
        return circumference - circumference * fraction;
    }

    get signalStrengthPercent(): number {
        if (this.sttConnectionState === 'connected' && this.signalRConnected) return 99;
        if (this.sttConnectionState === 'connected') return 88;
        if (this.sttConnectionState === 'connecting') return 64;
        if (this.micPermissionStatus === 'granted') return 42;
        return 15;
    }

    get activeModeShort(): string {
        switch (this.interactionPhase) {
            case 'initializing': return 'INIT';
            case 'listening': return this.isMuted ? 'MUTE' : 'LIVE';
            case 'processing': return 'THINK';
            case 'speaking': return 'TTS';
            case 'error': return 'FAULT';
            case 'idle':
            default: return 'ARMED';
        }
    }

    get statusHeadline(): string {
        if (this.isAiSpeaking) return 'AI VOICE SYNTHESIS ACTIVE';
        if (this.isProcessingResponse) return 'COGNITIVE CORE PROCESSING';
        switch (this.sttState) {
            case 'requesting-permission': return 'PREFETCHING MICROPHONE ARRAY';
            case 'connecting': return 'NEGOTIATING WEBRTC AUDIO LINK';
            case 'reconnecting': return 'RE-SYNCHRONIZING AUDIO STREAM';
            case 'stopping': return 'FINALIZING NEURAL TRANSCRIPT';
            case 'listening':
                return this.isMuted ? 'AUDIO INPUT MUTED // STANDBY' : 'VOICE LINK ACTIVE // LISTENING';
            case 'error': return 'AUDIO LINK FAULT DETECTED';
            case 'idle':
            default: return this.hasTranscript ? 'TRANSCRIPTION CAPTURED' : 'VOICE CORE ARMED';
        }
    }

    get statusSubline(): string {
        if (this.sttState === 'error') {
            return this.sttError?.message || 'Microphone or WebRTC connection failed.';
        }
        if (this.isAiSpeaking) {
            return 'Streaming neural TTS audio output — click Interrupt AI to speak.';
        }
        if (this.sttState === 'listening') {
            return this.isMuted
                ? 'Microphone hardware track paused. Unmute to continue speaking.'
                : 'Streaming PCM via WebRTC into Sherpa-ONNX real-time recognition.';
        }
        if (this.isBusyInitializing) {
            return 'Warming microphone hardware tracks and SignalR transcript telemetry…';
        }
        return 'Tap the central arc reactor to engage full-duplex voice interaction.';
    }

    async startVoiceSession(): Promise<void> {
        if (this.isSttStarting) {
            return;
        }
        if (!this.sttSessionService.begin()) {
            return;
        }

        const operationId = ++this.sttOperationId;
        this.isSttStarting = true;
        this.micPermissionStatus = this.sttMicrophoneService.isActive ? 'granted' : 'checking';
        this.cdr.markForCheck();

        try {
            const stream = await this.sttMicrophoneService.acquire();
            if (operationId !== this.sttOperationId) {
                this.sttMicrophoneService.release();
                return;
            }

            this.micPermissionStatus = 'granted';
            this.applyMuteToStream(stream);
            this.setupAudioAnalyser(stream);

            this.sttSessionService.markConnecting();
            this.cdr.markForCheck();

            if (this.sttWebRtcService.isInitialized) {
                this.sttWebRtcService.close();
            }

            const rtcConfig: RTCConfiguration = {
                iceServers: [{ urls: WebRTC.STUNServer }]
            };
            this.sttWebRtcService.initialize(stream, rtcConfig);

            // Preserve prior turns if the user pauses and clicks "SPEAK MORE"
            if (this.sttFinalText.trim()) {
                this.accumulatedFinalPrefix = this.sttFinalText.trim();
            }

            const activeSessionId = this.generateGuid();
            this.activeSttSessionId = activeSessionId;
            this.sttTranscriptStore.startSession(activeSessionId);

            const offer = await this.sttWebRtcService.createOffer();
            const connectionId =
                this.signalr.getConnectionId(HubEndpoints.NotificationHub) ?? this.tokenService.ensureSessionId();

            this.chatService.sendSttOffer(activeSessionId, offer.sdp ?? '', connectionId)
                .pipe(takeUntil(this.destroy$))
                .subscribe({
                    next: async (res: any) => {
                        if (operationId !== this.sttOperationId) return;
                        if (res?.sdpAnswer) {
                            await this.sttWebRtcService.setRemoteDescription({
                                type: 'answer',
                                sdp: res.sdpAnswer
                            });
                            this.sttSessionService.markListening();
                            this.cdr.markForCheck();
                        }
                    },
                    error: (err: any) => {
                        if (operationId !== this.sttOperationId) return;
                        this.cleanupSttAudio();
                        this.sttSessionService.fail({
                            code: 'WEBRTC_SIGNALING_FAILED',
                            message: err?.error?.error || err?.message || 'Failed to negotiate audio connection with server.',
                            recoverable: true
                        });
                        this.cdr.markForCheck();
                    }
                });
        } catch (error) {
            if (operationId !== this.sttOperationId) return;
            this.micPermissionStatus = 'denied';
            this.cleanupSttAudio();
            this.sttSessionService.fail({
                code: 'MICROPHONE_ACCESS_FAILED',
                message: error instanceof Error ? error.message : 'Unable to access the microphone.',
                recoverable: true
            });
        } finally {
            this.isSttStarting = false;
            this.cdr.markForCheck();
        }
    }

    stopVoiceListening(): void {
        this.sttOperationId++;
        this.clearAutoTurnTimer();
        this.clearFinishTailTimer();
        this.turnAbortController?.abort();
        this.turnAbortController = null;
        this.isAiSpeaking = false;
        this.isProcessingResponse = false;
        this.lastSubmittedUtteranceCount = 0;
        this.latestFinalizedUtterances = [];
        const currentState = this.sttSessionService.snapshot.state;

        if (this.activeSttSessionId) {
            const closingSessionId = this.activeSttSessionId;
            this.activeSttSessionId = null;
            this.chatService.stopSttBackendSession(closingSessionId).subscribe({ error: () => { } });
        }

        if (currentState === 'idle') {
            return;
        }

        if (currentState !== 'error') {
            this.sttSessionService.markStopping();
        }

        this.cleanupSttAudio();

        if (currentState !== 'error') {
            this.sttSessionService.reset();
        }

        this.cdr.markForCheck();
    }

    async restartVoiceSession(): Promise<void> {
        this.stopVoiceListening();
        this.clearTranscript();
        this.elapsedSeconds = 0;
        await this.startVoiceSession();
    }

    toggleCoreInteraction(): void {
        if (this.isAiSpeaking) {
            this.interruptTtsSpeech();
            return;
        }
        if (this.sttState === 'listening') {
            this.stopVoiceListening();
        } else if (this.sttState === 'idle' || this.sttState === 'error') {
            void this.startVoiceSession();
        }
    }

    toggleMute(): void {
        this.isMuted = !this.isMuted;
        const stream = this.sttMicrophoneService.stream;
        if (stream) {
            this.applyMuteToStream(stream);
        }
        if (this.isMuted) {
            this.isUserSpeaking = false;
            this.audioLevelPercent = 0;
        }
        this.cdr.markForCheck();
    }

    toggleTtsOutput(): void {
        this.isTtsEnabled = !this.isTtsEnabled;
        const audioEl = this.remoteTtsAudioRef?.nativeElement;
        if (audioEl) {
            audioEl.muted = !this.isTtsEnabled;
        }
        if (!this.isTtsEnabled && this.isAiSpeaking) {
            this.interruptTtsSpeech();
        }
        this.cdr.markForCheck();
    }

    toggleAutoContinue(): void {
        this.isAutoContinue = !this.isAutoContinue;
        if (!this.isAutoContinue) {
            this.clearAutoTurnTimer();
        }
        this.cdr.markForCheck();
    }

    interruptTtsSpeech(): void {
        this.clearAutoTurnTimer();
        this.clearFinishTailTimer();
        this.turnAbortController?.abort();
        this.turnAbortController = null;

        if (this.activeSttSessionId) {
            this.chatService.interruptVoiceTurn(this.activeSttSessionId).subscribe({ error: () => { } });
        }

        this.isAiSpeaking = false;
        this.isProcessingResponse = false;
        this.lastSubmittedUtteranceCount = this.latestFinalizedUtterances.length;
        this.cdr.markForCheck();
    }

    clearTranscript(): void {
        this.clearAutoTurnTimer();
        this.clearInterimStream();
        this.targetInterimWords = [];
        this.displayedInterimWords = [];
        this.accumulatedFinalPrefix = '';
        this.lastSubmittedUtteranceCount = 0;
        this.latestFinalizedUtterances = [];
        this.sttFinalText = '';
        this.sttInterimText = '';
        this.aiResponseText = '';
        this.typedPrompt = '';
        this.utteranceCount = 0;
        if (this.activeSttSessionId) {
            this.sttTranscriptStore.startSession(this.activeSttSessionId);
        } else {
            this.sttTranscriptStore.reset();
        }
        this.cdr.markForCheck();
    }

    sendTranscriptToPrompt(autoSend: boolean): void {
        const transcript = [this.sttFinalText.trim(), this.sttInterimText.trim()]
            .filter(Boolean)
            .join(' ');
        const combinedPrompt = [this.existingPromptText.trim(), transcript]
            .filter(Boolean)
            .join(' ');

        this.stopVoiceListening();
        this.sttTranscriptStore.reset();

        const targetRoute = this.returnConversationId
            ? [`/${EngineRoutes.PromptSpace}`, this.returnConversationId]
            : [`/${EngineRoutes.PromptSpace}`];

        this.router.navigate(targetRoute, {
            state: {
                voiceTranscript: combinedPrompt,
                autoSendVoiceTranscript: autoSend
            }
        });
    }

    exitVoiceMode(): void {
        this.stopVoiceListening();
        this.sttTranscriptStore.reset();

        const targetRoute = this.returnConversationId
            ? [`/${EngineRoutes.PromptSpace}`, this.returnConversationId]
            : [`/${EngineRoutes.PromptSpace}`];

        this.router.navigate(targetRoute, {
            state: this.existingPromptText.trim()
                ? { voiceTranscript: this.existingPromptText }
                : undefined
        });
    }

    private ensureSignalRConnection(): void {
        const hubConfiguration: HubConfiguration = {
            hubName: HubEndpoints.NotificationHub,
            requireAuthentication: true,
            queryParams: {
                sessionId: this.tokenService.ensureSessionId(),
                EngineIgnition: this.tokenService.getAccessToken()
            }
        };
        this.signalr.startConnection(hubConfiguration);
        this.signalRConnected = !!this.signalr.getConnectionId(HubEndpoints.NotificationHub);
    }

    private subscribeToSttStreams(): void {
        this.sttSessionService.state$
            .pipe(takeUntil(this.destroy$))
            .subscribe(uiState => {
                this.sttState = uiState.state;
                this.sttError = uiState.error;
                this.cdr.markForCheck();
            });

        this.sttWebRtcService.connectionState$
            .pipe(takeUntil(this.destroy$))
            .subscribe(connState => {
                this.sttConnectionState = connState;
                this.handleWebRtcState(connState);
                this.cdr.markForCheck();
            });

        this.sttWebRtcService.remoteStream$
            .pipe(takeUntil(this.destroy$))
            .subscribe(remoteStream => {
                this.attachRemoteTtsStream(remoteStream);
                this.cdr.markForCheck();
            });

        this.sttWebRtcService.iceCandidate$
            .pipe(takeUntil(this.destroy$))
            .subscribe(candidate => {
                if (candidate && candidate.candidate && this.activeSttSessionId) {
                    this.chatService.sendSttIceCandidate(
                        this.activeSttSessionId,
                        candidate.candidate,
                        candidate.sdpMid,
                        candidate.sdpMLineIndex
                    ).subscribe({ error: () => { } });
                }
            });

        this.signalr.subscribeHub<SttTranscriptEvent>(HubEndpoints.NotificationHub, EngineConstants.TranscriptReceived)
            .pipe(takeUntil(this.destroy$))
            .subscribe(event => {
                this.signalRConnected = true;
                if (event) {
                    this.sttTranscriptStore.applyTranscript(event);
                    this.cdr.markForCheck();
                }
            });

        this.sttTranscriptStore.state$
            .pipe(takeUntil(this.destroy$))
            .subscribe(state => {
                const prevCount = this.latestFinalizedUtterances.length;
                this.latestFinalizedUtterances = state.finalizedUtterances;
                this.utteranceCount = state.finalizedUtterances.length;
                const combinedFinal = [this.accumulatedFinalPrefix, ...state.finalizedUtterances]
                    .filter(Boolean)
                    .join(' ')
                    .trim();
                if (combinedFinal !== this.sttFinalText) {
                    this.sttFinalText = combinedFinal;
                }
                this.streamInterimLively(state.interimText);

                if (state.interimText.trim()) {
                    this.clearAutoTurnTimer();
                } else if (
                    this.isAutoContinue &&
                    this.isTtsEnabled &&
                    !this.isMuted &&
                    !this.isProcessingResponse &&
                    !this.isAiSpeaking &&
                    state.finalizedUtterances.length > Math.max(prevCount, this.lastSubmittedUtteranceCount)
                ) {
                    this.scheduleAutoVoiceTurn();
                }

                this.cdr.markForCheck();
            });
    }

    private handleWebRtcState(connectionState: RTCPeerConnectionState): void {
        const current = this.sttSessionService.snapshot.state;
        switch (connectionState) {
            case 'connected':
                this.signalRConnected = !!this.signalr.getConnectionId(HubEndpoints.NotificationHub);
                if (current === 'connecting' || current === 'reconnecting') {
                    this.sttSessionService.markListening();
                }
                break;

            case 'disconnected':
                if (current === 'connecting' || current === 'listening') {
                    this.sttSessionService.markReconnecting();
                }
                break;

            case 'failed':
                if (current !== 'idle' && current !== 'stopping' && current !== 'error') {
                    this.sttSessionService.fail({
                        code: 'WEBRTC_CONNECTION_FAILED',
                        message: 'The audio connection could not be established. Please try again.',
                        recoverable: true
                    });
                    this.cleanupSttAudio();
                }
                break;

            case 'new':
            case 'connecting':
            case 'closed':
                break;
        }
    }

    private streamInterimLively(targetText: string): void {
        const clean = (targetText || '').trim();
        if (!clean) {
            this.clearInterimStream();
            this.sttInterimText = '';
            this.displayedInterimWords = [];
            this.targetInterimWords = [];
            this.cdr.markForCheck();
            return;
        }

        const words = clean.split(/\s+/).filter(Boolean);
        this.targetInterimWords = words;

        if (
            this.displayedInterimWords.length > words.length ||
            (this.displayedInterimWords.length > 0 && this.displayedInterimWords[0].toLowerCase() !== words[0].toLowerCase())
        ) {
            this.displayedInterimWords = words.slice(0, Math.max(0, words.length - 2));
            this.sttInterimText = this.displayedInterimWords.join(' ');
        }

        if (!this.interimStreamTimer) {
            this.tickStreamWord();
        }
    }

    private tickStreamWord(): void {
        this.clearInterimStream();

        const step = () => {
            if (this.displayedInterimWords.length < this.targetInterimWords.length) {
                const nextIdx = this.displayedInterimWords.length;
                this.displayedInterimWords.push(this.targetInterimWords[nextIdx]);
                this.sttInterimText = this.displayedInterimWords.join(' ');
                this.cdr.markForCheck();

                if (this.displayedInterimWords.length < this.targetInterimWords.length) {
                    const lag = this.targetInterimWords.length - this.displayedInterimWords.length;
                    const delay = lag > 4 ? 25 : 55;
                    this.interimStreamTimer = setTimeout(step, delay);
                } else {
                    this.interimStreamTimer = null;
                }
            } else {
                this.interimStreamTimer = null;
            }
        };

        step();
    }

    private clearInterimStream(): void {
        if (this.interimStreamTimer) {
            clearTimeout(this.interimStreamTimer);
            this.interimStreamTimer = null;
        }
    }

    private startTimers(): void {
        this.clockTimerId = setInterval(() => {
            this.updateClockReadout();
            if (
                this.sttState === 'listening' ||
                this.sttState === 'connecting' ||
                this.isAiSpeaking ||
                this.isProcessingResponse
            ) {
                this.elapsedSeconds++;
                this.activeTickNumber = (this.elapsedSeconds % 30) + 1;
            }
            this.signalRConnected = !!this.signalr.getConnectionId(HubEndpoints.NotificationHub);
            this.cdr.markForCheck();
        }, 1000);
    }

    private updateClockReadout(): void {
        const now = new Date();
        const hh = now.getHours().toString().padStart(2, '0');
        const mm = now.getMinutes().toString().padStart(2, '0');
        const ss = now.getSeconds().toString().padStart(2, '0');
        this.currentTimeFormatted = `${hh}:${mm}:${ss}`;
        this.currentMonthLabel = now.toLocaleString('en-US', { month: 'short' }).toUpperCase();
        this.currentDateDay = now.getDate().toString().padStart(2, '0');
    }

    private setupAudioAnalyser(stream: MediaStream): void {
        this.teardownAudioAnalyser();
        const AudioCtx = window.AudioContext || (window as any).webkitAudioContext;
        if (!AudioCtx) return;

        const ctx = new AudioCtx();
        const source = ctx.createMediaStreamSource(stream);
        const analyser = ctx.createAnalyser();
        analyser.fftSize = 256;
        analyser.smoothingTimeConstant = 0.82;
        source.connect(analyser);

        this.audioContext = ctx;
        this.analyserNode = analyser;
        this.freqDataBuffer = new Uint8Array(analyser.frequencyBinCount);
        this.timeDataBuffer = new Uint8Array(analyser.fftSize);
        this.bindRemoteAudioAnalyser();
        this.smoothedBars = Array.from({ length: 28 }, () => 12);
        this.smoothedEnergy = 0;
        this.speakingHangoverUntilMs = 0;

        this.ngZone.runOutsideAngular(() => {
            const renderLoop = (ts: number) => {
                this.animationFrameId = requestAnimationFrame(renderLoop);
                if (ts - this.lastHudFrameMs < 35) return; // Smooth ~28fps GPU-composited audio animation
                this.lastHudFrameMs = ts;

                if (!this.analyserNode || !this.freqDataBuffer || !this.timeDataBuffer) return;

                this.analyserNode.getByteFrequencyData(this.freqDataBuffer);
                this.analyserNode.getByteTimeDomainData(this.timeDataBuffer);

                let sumSquares = 0;
                for (let i = 0; i < this.timeDataBuffer.length; i++) {
                    const normalized = (this.timeDataBuffer[i] - 128) / 128;
                    sumSquares += normalized * normalized;
                }
                const rms = Math.sqrt(sumSquares / this.timeDataBuffer.length);
                const rawEnergy = this.isMuted ? 0 : Math.min(1, rms * 3.8);

                // Smooth exponential envelope: responsive attack, silky release
                const alpha = rawEnergy > this.smoothedEnergy ? 0.36 : 0.14;
                this.smoothedEnergy = this.smoothedEnergy + (rawEnergy - this.smoothedEnergy) * alpha;
                const level = Math.round(this.smoothedEnergy * 100);

                // Hysteresis + 700ms hangover so VAD does not flicker between words
                const nowMs = performance.now();
                let speakingNow = false;
                if (!this.isMuted && this.sttState === 'listening') {
                    if (level >= 10) {
                        this.speakingHangoverUntilMs = nowMs + 700;
                        speakingNow = true;
                    } else if (nowMs < this.speakingHangoverUntilMs) {
                        speakingNow = true;
                    }
                }

                // Map speech-band FFT bins cleanly with flowing radial symmetry + ambient scan wave
                const rawBars: number[] = [];
                this.ttsWavePhase += 0.16;
                for (let b = 0; b < 28; b++) {
                    if (this.isMuted) {
                        rawBars.push(8);
                        continue;
                    }
                    const halfIdx = b < 14 ? b : 27 - b;
                    const binIdx = Math.min(this.freqDataBuffer.length - 1, 1 + Math.floor((halfIdx * 28) / 14));
                    const fftBoost = Math.min(100, (this.freqDataBuffer[binIdx] / 255) * 145);
                    const ambient = 18 + Math.sin(this.ttsWavePhase + b * 0.45) * 9;
                    rawBars.push(Math.max(ambient, fftBoost));
                }

                const bars: number[] = [];
                for (let b = 0; b < 28; b++) {
                    const prev = rawBars[(b + 27) % 28];
                    const next = rawBars[(b + 1) % 28];
                    const spatialTarget = prev * 0.22 + rawBars[b] * 0.56 + next * 0.22;
                    const barAlpha = spatialTarget > this.smoothedBars[b] ? 0.4 : 0.18;
                    const smoothed = this.smoothedBars[b] + (spatialTarget - this.smoothedBars[b]) * barAlpha;
                    this.smoothedBars[b] = smoothed;
                    bars.push(Math.round(smoothed));
                }

                // 7 symmetric inner core equalizer bars for clear user-friendly feedback
                const coreIndices = [1, 3, 5, 7, 5, 3, 1];
                const nextCoreBars = coreIndices.map((idx, pos) => {
                    if (this.isMuted) return 15;
                    const idleBreath = 24 + Math.sin(this.ttsWavePhase * 1.1 + pos * 0.7) * 14;
                    const speechHeight = Math.min(100, (bars[idx] ?? 20) * 0.85 + this.smoothedEnergy * 45);
                    return Math.round(Math.max(idleBreath, speechHeight));
                });

                // Build smooth RX & TX SVG oscilloscope wave paths (width 280, center y=32)
                const hasRemoteAnalyser = !!(this.isAiSpeaking && this.remoteAnalyserNode && this.remoteTimeDataBuffer);
                if (hasRemoteAnalyser) {
                    this.remoteAnalyserNode!.getByteTimeDomainData(this.remoteTimeDataBuffer!);
                }

                const rxPoints: string[] = [];
                const txPoints: string[] = [];
                const sampleStep = Math.max(1, Math.floor(this.timeDataBuffer.length / 28));
                const remoteStep = hasRemoteAnalyser
                    ? Math.max(1, Math.floor(this.remoteTimeDataBuffer!.length / 28))
                    : 1;
                for (let p = 0; p <= 28; p++) {
                    const x = p * 10;
                    const idx = Math.min(this.timeDataBuffer.length - 1, p * sampleStep);
                    const rawAmp = this.isMuted ? 0 : ((this.timeDataBuffer[idx] - 128) / 128) * 26;
                    const gatedAmp = rawAmp * Math.max(0.18, Math.min(1, this.smoothedEnergy * 2.6));
                    const rxY = (32 + gatedAmp).toFixed(1);
                    rxPoints.push(`${p === 0 ? 'M' : 'L'} ${x} ${rxY}`);

                    let ttsAmp: number;
                    if (hasRemoteAnalyser) {
                        const rIdx = Math.min(this.remoteTimeDataBuffer!.length - 1, p * remoteStep);
                        ttsAmp = ((this.remoteTimeDataBuffer![rIdx] - 128) / 128) * 26;
                    } else {
                        ttsAmp = this.isAiSpeaking
                            ? Math.sin(this.ttsWavePhase + p * 0.55) * 14
                            : Math.sin(this.ttsWavePhase * 0.5 + p * 0.35) * 3.5;
                    }
                    const txY = (32 + ttsAmp).toFixed(1);
                    txPoints.push(`${p === 0 ? 'M' : 'L'} ${x} ${txY}`);
                }

                // Build flowing dual-sine Vocal Ribbon wave (560x44, zero flicker feathered ends)
                const r1: string[] = [];
                const r2: string[] = [];
                const baseAmp1 = this.isMuted ? 1.5 : 3.5 + this.smoothedEnergy * 15;
                const baseAmp2 = this.isMuted ? 1.0 : 2.5 + this.smoothedEnergy * 11;
                for (let s = 0; s <= 40; s++) {
                    const t = s / 40;
                    const x = (t * 560).toFixed(0);
                    const envelope = Math.sin(Math.PI * t);
                    const y1 = 22 + Math.sin(t * 14 - this.ttsWavePhase * 1.3) * Math.cos(t * 5 + this.ttsWavePhase * 0.4) * baseAmp1 * envelope;
                    const y2 = 22 + Math.sin(t * 10 + this.ttsWavePhase * 1.1) * baseAmp2 * envelope;
                    r1.push(`${s === 0 ? 'M' : 'L'} ${x} ${y1.toFixed(1)}`);
                    r2.push(`${s === 0 ? 'M' : 'L'} ${x} ${y2.toFixed(1)}`);
                }

                this.ngZone.run(() => {
                    this.voiceEnergy = Number(this.smoothedEnergy.toFixed(3));
                    this.audioLevelPercent = level;
                    this.isUserSpeaking = speakingNow;
                    this.waveformBars = bars;
                    this.coreVoiceBars = nextCoreBars;
                    this.oscilloscopePath = rxPoints.join(' ');
                    this.ttsWavePath = txPoints.join(' ');
                    this.voiceRibbonPrimary = r1.join(' ');
                    this.voiceRibbonSecondary = r2.join(' ');
                    this.cdr.markForCheck();
                });
            };
            this.animationFrameId = requestAnimationFrame(renderLoop);
        });
    }

    private attachRemoteTtsStream(stream: MediaStream | null): void {
        this.remoteAudioStream = stream;
        const audioEl = this.remoteTtsAudioRef?.nativeElement;
        if (audioEl) {
            audioEl.srcObject = stream;
            audioEl.muted = !this.isTtsEnabled;
            if (stream) {
                void audioEl.play().catch(() => { });
            }
        }
        this.bindRemoteAudioAnalyser();
    }

    private bindRemoteAudioAnalyser(): void {
        if (this.remoteAudioSource) {
            try { this.remoteAudioSource.disconnect(); } catch { }
            this.remoteAudioSource = null;
        }
        this.remoteAnalyserNode = null;
        this.remoteTimeDataBuffer = null;

        if (!this.audioContext || !this.remoteAudioStream || this.remoteAudioStream.getAudioTracks().length === 0) {
            return;
        }

        const remoteSrc = this.audioContext.createMediaStreamSource(this.remoteAudioStream);
        const remoteAnalyser = this.audioContext.createAnalyser();
        remoteAnalyser.fftSize = 256;
        remoteAnalyser.smoothingTimeConstant = 0.78;
        // Do NOT connect remoteSrc to destination; <audio #remoteTtsAudio> handles speaker output.
        remoteSrc.connect(remoteAnalyser);

        this.remoteAudioSource = remoteSrc;
        this.remoteAnalyserNode = remoteAnalyser;
        this.remoteTimeDataBuffer = new Uint8Array(remoteAnalyser.fftSize);
    }

    private scheduleAutoVoiceTurn(): void {
        this.clearAutoTurnTimer();
        this.autoTurnTimerId = setTimeout(() => {
            this.autoTurnTimerId = null;
            if (!this.isAutoContinue || this.isMuted || this.isProcessingResponse || this.isAiSpeaking) {
                return;
            }
            const prompt = this.consumeUnsentTurnText();
            if (prompt) {
                void this.executeVoiceTurn(prompt);
            }
        }, 1100);
    }

    get canSendTypedPrompt(): boolean {
        return Boolean(this.typedPrompt.trim()) && !this.isBusyInitializing;
    }

    onTypedPromptInput(event: Event): void {
        const input = event.target as HTMLInputElement | null;
        this.typedPrompt = input?.value ?? '';
        this.cdr.markForCheck();
    }

    onTypedPromptKeydown(event: KeyboardEvent): void {
        if (event.key === 'Enter' && !event.shiftKey) {
            event.preventDefault();
            this.sendTypedPrompt();
        }
    }

    sendTypedPrompt(): void {
        const prompt = this.typedPrompt.trim();
        if (!prompt) {
            return;
        }
        if (!this.activeSttSessionId) {
            this.sttError = {
                code: 'WEBRTC_NOT_READY',
                message: 'Audio link is still connecting — wait a moment and try again.',
                recoverable: true
            };
            this.cdr.markForCheck();
            return;
        }

        this.clearAutoTurnTimer();
        this.clearInterimStream();
        this.typedPrompt = '';
        this.sttInterimText = '';
        this.accumulatedFinalPrefix = prompt;
        this.sttFinalText = prompt;
        this.lastSubmittedUtteranceCount = this.latestFinalizedUtterances.length;
        this.sttError = null;
        this.cdr.markForCheck();
        void this.executeVoiceTurn(prompt);
    }

    sendManualVoiceTurn(): void {
        this.clearAutoTurnTimer();
        if (this.isProcessingResponse || this.isAiSpeaking) {
            return;
        }
        const prompt = this.consumeUnsentTurnText();
        if (prompt) {
            void this.executeVoiceTurn(prompt);
        }
    }

    private consumeUnsentTurnText(): string {
        const unsentFinals = this.latestFinalizedUtterances
            .slice(this.lastSubmittedUtteranceCount)
            .join(' ')
            .trim();
        const text = [unsentFinals, this.sttInterimText.trim()].filter(Boolean).join(' ').trim();
        if (!text) return '';

        this.lastSubmittedUtteranceCount = this.latestFinalizedUtterances.length;
        this.sttInterimText = '';
        this.clearInterimStream();
        return text;
    }

    private async executeVoiceTurn(promptText: string): Promise<void> {
        if (!this.activeSttSessionId || !this.selectedModel || !this.selectedProvider) {
            return;
        }

        this.clearFinishTailTimer();
        this.turnAbortController?.abort();
        this.turnAbortController = new AbortController();

        this.isProcessingResponse = true;
        this.isAiSpeaking = false;
        this.aiResponseText = '';
        this.cdr.markForCheck();

        const audioEl = this.remoteTtsAudioRef?.nativeElement;
        if (audioEl) {
            audioEl.muted = !this.isTtsEnabled;
            void audioEl.play().catch(() => { });
        }

        this.chatService.sendVoiceTurn({
            sessionId: this.activeSttSessionId,
            conversationId: this.returnConversationId,
            projectId: this.projectId,
            prompt: promptText,
            model: this.selectedModel,
            provider: this.selectedProvider,
            voiceId: 'af_heart'
        }, this.turnAbortController.signal)
            .pipe(takeUntil(this.destroy$))
            .subscribe({
                next: event => {
                    if (event.type === 'metadata' && event.data?.conversationId) {
                        this.returnConversationId = event.data.conversationId;
                    } else if (event.type === 'tts') {
                        if (event.data.status === 'speaking') {
                            this.isProcessingResponse = false;
                            this.isAiSpeaking = true;
                        } else if (event.data.status === 'completed' || event.data.status === 'interrupted') {
                            this.finishAiSpeakingAfterTailBuffer();
                        }
                    } else if (event.type === 'message') {
                        const chunk = event.data?.content ?? '';
                        if (chunk) {
                            this.aiResponseText += chunk;
                            this.scrollBlueprintToBottom();
                        }
                    } else if (event.type === 'complete') {
                        this.finishAiSpeakingAfterTailBuffer();
                    }
                    this.cdr.markForCheck();
                },
                error: err => {
                    this.isProcessingResponse = false;
                    this.isAiSpeaking = false;
                    this.turnAbortController = null;
                    this.sttError = {
                        code: 'VOICE_TURN_FAILED',
                        message: err?.message || 'AI voice turn failed.',
                        recoverable: true
                    };
                    this.cdr.markForCheck();
                }
            });
    }

    private scrollBlueprintToBottom(): void {
        queueMicrotask(() => {
            const el = this.blueprintScrollRef?.nativeElement;
            if (!el) return;
            const distanceFromBottom = el.scrollHeight - el.scrollTop - el.clientHeight;
            if (distanceFromBottom < 120) {
                el.scrollTop = el.scrollHeight;
            }
        });
    }

    private finishAiSpeakingAfterTailBuffer(): void {
        this.isProcessingResponse = false;
        this.clearFinishTailTimer();
        this.finishTailTimerId = setTimeout(() => {
            this.finishTailTimerId = null;
            this.isAiSpeaking = false;
            this.turnAbortController = null;
            this.lastSubmittedUtteranceCount = this.latestFinalizedUtterances.length;
            this.cdr.markForCheck();
        }, 250);
    }

    private clearAutoTurnTimer(): void {
        if (this.autoTurnTimerId) {
            clearTimeout(this.autoTurnTimerId);
            this.autoTurnTimerId = null;
        }
    }

    private clearFinishTailTimer(): void {
        if (this.finishTailTimerId) {
            clearTimeout(this.finishTailTimerId);
            this.finishTailTimerId = null;
        }
    }

    private teardownAudioAnalyser(): void {
        if (this.animationFrameId !== null) {
            cancelAnimationFrame(this.animationFrameId);
            this.animationFrameId = null;
        }
        if (this.remoteAudioSource) {
            try { this.remoteAudioSource.disconnect(); } catch { }
            this.remoteAudioSource = null;
        }
        this.remoteAnalyserNode = null;
        this.remoteTimeDataBuffer = null;
        if (this.audioContext) {
            void this.audioContext.close().catch(() => { });
            this.audioContext = null;
        }
        this.analyserNode = null;
        this.voiceEnergy = 0;
        this.smoothedEnergy = 0;
        this.speakingHangoverUntilMs = 0;
        this.audioLevelPercent = 0;
        this.isUserSpeaking = false;
    }

    private applyMuteToStream(stream: MediaStream): void {
        stream.getAudioTracks().forEach(track => {
            track.enabled = !this.isMuted;
        });
    }

    private cleanupSttAudio(): void {
        this.teardownAudioAnalyser();
        this.sttWebRtcService.close();
        this.sttMicrophoneService.release();
        this.micPermissionStatus = 'checking';
    }

    private generateGuid(): string {
        if (typeof crypto !== 'undefined' && crypto.randomUUID) {
            return crypto.randomUUID();
        }
        return 'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g, c => {
            const r = (Math.random() * 16) | 0;
            const v = c === 'x' ? r : (r & 0x3) | 0x8;
            return v.toString(16);
        });
    }
}
