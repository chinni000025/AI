import { Component, ElementRef, HostListener, ViewChild, AfterViewChecked, ChangeDetectorRef, ChangeDetectionStrategy } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ConfirmationDialog } from '../dialogs/confirmation-dialog/confirmation-dialog';
import { Buttons, CatalogModel, CatalogProvider, ChatStreamEvent, EngineConstants, EngineRoutes, HubConfiguration, HubEndpoints } from '../../services/engine-route-constants';
import { DialogService } from '../../services/dialog.service';
import { ActivatedRoute, Router } from '@angular/router';
import { SignalRService } from '../../services/signalr-service';
import { ChatMessage, Conversation } from '../../models/snackbar-config';
import { ThemeService } from '../../services/theme.service';
import { LoaderService } from '../../services/loader-service';
import { SnackbarService } from '../../services/snackbar-service';
import { IdentityService } from '../../services/identity-service';
import { finalize, Subject, takeUntil, timestamp } from 'rxjs';
import { RenameSvg } from "../svgs/rename-svg/rename-svg";
import { ArchiveSvg } from "../svgs/archive-svg/archive-svg";
import { TrashSvg } from "../svgs/trash-svg/trash-svg";
import { FavoriteSvg } from "../svgs/favorite-svg/favorite-svg";
import { ChatsSvg } from "../svgs/chats-svg/chats-svg";
import { BrandLogoSvg } from "../svgs/brand-logo-svg/brand-logo-svg";
import { UserSvg } from "../svgs/user-svg/user-svg";
import { MicSvg } from "../svgs/mic-svg/mic-svg";
import { SpeakerSvg } from "../svgs/speaker-svg/speaker-svg";
import { AttachmentSvg } from "../svgs/attachment-svg/attachment-svg";
import { SendSvg } from "../svgs/send-svg/send-svg";
import { ExpandCollapseSvg } from "../svgs/expand-collapse-svg/expand-collapse-svg";
import { SecureConfigSvg } from "../svgs/secure-config-svg/secure-config-svg";
import { PlusSvg } from "../svgs/plus-svg/plus-svg";
import { SettingsSvg } from "../svgs/settings-svg/settings-svg";
import { LogoutSvg } from "../svgs/logout-svg/logout-svg";
import { ThunderSvg } from "../svgs/thunder-svg/thunder-svg";
import { SunSvg } from "../svgs/sun-svg/sun-svg";
import { MoonSvg } from "../svgs/moon-svg/moon-svg";
import { KebabMenuSvg } from "../svgs/kebab-menu-svg/kebab-menu-svg";
import { DropdownSvg } from "../svgs/dropdown-svg/dropdown-svg";
import { EngineDriveSvg } from "../svgs/engine-drive-svg/engine-drive-svg";
import { ChatService } from '../../services/chat-service';
import { ArchiveDialog } from '../dialogs/archive-dialog/archive-dialog';
import { SettingsDialog } from '../dialogs/settings-dialog/settings-dialog';
import { MarkdownModule } from 'ngx-markdown';
import { PromptSpaceService } from '../../services/prompt-space.service';
import { EngineDrive } from '../engine-drive/engine-drive';
import { CreateProjectDialog } from '../dialogs/create-project-dialog/create-project-dialog';
import { AIProject, AIProjectInfo, ProjectConversationInfo } from '../../models/project';
import { TokenService } from '../../services/token-service';
import { ProjectService } from '../../services/project-service';
import { ProjectSvg } from '../svgs/project-svg/project-svg';
import { SttMicrophoneService } from '../../services/STT/stt-microphone.service';

@Component({
    selector: 'app-prompt-space',
    imports: [FormsModule, RenameSvg,
        ArchiveSvg, TrashSvg, FavoriteSvg, ThunderSvg,
        ChatsSvg, BrandLogoSvg, UserSvg,
        MicSvg, AttachmentSvg, SendSvg, ExpandCollapseSvg,
        PlusSvg, SettingsSvg, LogoutSvg, SunSvg, MoonSvg, KebabMenuSvg, DropdownSvg, EngineDriveSvg, ArchiveDialog, SettingsDialog, MarkdownModule, EngineDrive, CreateProjectDialog, ProjectSvg],
    templateUrl: './prompt-space.html',
    styleUrl: './prompt-space.css',
    changeDetection: ChangeDetectionStrategy.OnPush
})
export class PromptSpace implements AfterViewChecked {
    sidebarCollapsed = false;

    /** Active tab in the sidebar: 'chats' | 'saved' | 'projects' */
    activeTab: 'chats' | 'saved' = 'chats';
    /** Active sub-tab inside Project Workspace: 'chats' | 'sources' */
    projectSubTab: 'chats' | 'sources' = 'chats';
    projectPromptText = '';
    isProjectsExpanded = false;
    isRecentsExpanded = false;
    activeConversationId: string | null = null;
    editingConversationId: string | null = null;
    openMenuId: string | null = null;
    menuOpensUp = false;
    favourites = new Set<string>();
    isTyping = false;
    isStreaming = false;
    private streamAbortController: AbortController | null = null;
    private streamingMsgId: string | null = null;
    promptText = '';

    private pendingAutoSendVoicePrompt = false;
    speakingMsgId: string | null = null;
    private speakStopTimeout?: any;
    private shouldScrollToBottom = false;
    showScrollToBottom = false;
    copiedMessageId: string | null = null;
    private copiedMessageResetTimeout?: any;
    @ViewChild('messageContainer') private messageContainer!: ElementRef<HTMLDivElement>;
    @ViewChild('promptInput') private promptInput!: ElementRef<HTMLTextAreaElement>;
    showProfileMenu = false;
    showModelMenu = false;
    showPlusMenu = false;
    isArchiveDialogOpen = false;
    isSettingsDialogOpen = false;
    conversations: Conversation[] = [];
    messages: ChatMessage[] = [];
    tempConversationTitle: string = '';
    selectedProvider = '';
    selectedModel = '';
    activeProviderTab = '';
    isProviderView = true;
    private enableTitleEditTimeout?: any;
    private IsEnteredTriggerd = false;
    modelCatalog: CatalogProvider[] = [];
    userName: string | null = null;
    private scrollTimeout?: any;
    isEngineDriveDialogOpen = false;
    isCreateProjectDialogOpen = false;
    projects: AIProject[] = [];
    activeProject: AIProjectInfo | null = null;
    projectInfo: AIProjectInfo[] = [];
    projectConversation: ProjectConversationInfo[] = [];
    projectConversationMap: Record<string, ProjectConversationInfo[] | undefined> = {};
    expandedSidebarProjectId: string | null = null;
    manuallyCollapsedProjectIds = new Set<string>();
    isThinkMode = false;
    isProjectExiting = false;
    private readonly destroy$ = new Subject<void>();

    constructor(private dialogService: DialogService,
        public themeService: ThemeService,
        private router: Router,
        private signalr: SignalRService,
        private loader: LoaderService,
        private snack: SnackbarService,
        private ids: IdentityService,
        private chatService: ChatService,
        private cdr: ChangeDetectorRef,
        private route: ActivatedRoute,
        private promptSpaceService: PromptSpaceService,
        private tokenService: TokenService,
        private projectService: ProjectService,
        private sttMicrophoneService: SttMicrophoneService,
    ) { }

    ngOnInit() {
        this.sidebarCollapsed = window.innerWidth < 768;
        this.getModels();
        this.userName = this.getUserName();
        const hugConfiguration: HubConfiguration = {
            hubName: HubEndpoints.NotificationHub,
            requireAuthentication: true,
            queryParams: {
                sessionId: this.tokenService.ensureSessionId(),
                EngineIgnition: this.tokenService.getAccessToken()
            }
        };
        this.signalr.startConnection(hugConfiguration);

        this.signalr.subscribeHub(HubEndpoints.NotificationHub, EngineConstants.ForceLogout).subscribe(() => {
            this.dialogService.open(ConfirmationDialog, {
                message: "Session Terminated",
                subMessage: "Another active session has been detected for your account in AI Engine.\nThis session has been closed to ensure account security.",
                buttons: [Buttons.Ok]
            }).afterClosed().subscribe(
                {
                    next: () => {
                        this.logout();
                    }
                }
            );
        });

        this.consumeVoiceReturnState();

        this.route.paramMap.subscribe(params => {
            const conversationId = params.get(EngineConstants.ConversationId);
            if (conversationId && conversationId !== this.activeConversationId) {
                this.loadConversation(conversationId);
            } else if (!conversationId && this.pendingAutoSendVoicePrompt) {
                this.pendingAutoSendVoicePrompt = false;
                setTimeout(() => {
                    this.sendMessage();
                    this.cdr.markForCheck();
                }, 50);
            }
        });
    }

    getUserName(): string | null {
        const token = this.tokenService.getAccessToken();

        if (!token) {
            return null;
        }
        const payload = JSON.parse(atob(token.split('.')[1]));
        const userName = payload['http://schemas.xmlsoap.org/ws/2005/05/identity/claims/name'];
        return userName || null;
    }

    ngOnDestroy() {
        clearTimeout(this.enableTitleEditTimeout);
        clearTimeout(this.speakStopTimeout);
        clearTimeout(this.copiedMessageResetTimeout);

        if (this.scrollTimeout) {
            clearTimeout(this.scrollTimeout);
            this.scrollTimeout = null;
        }
        this.isEngineDriveDialogOpen = false;
        this.stopStreaming();
        this.signalr.unsubscribeHub(HubEndpoints.NotificationHub, EngineConstants.ForceLogout);
        this.destroy$.next();
        this.destroy$.complete();
    }

    stopStreaming(): void {
        if (this.streamAbortController) {
            this.streamAbortController.abort();
            this.streamAbortController = null;
        }
        this.finalizeStreamingMessage();
    }

    private finalizeStreamingMessage(): void {
        if (this.streamingMsgId) {
            this.messages = this.messages.map(m =>
                m.id === this.streamingMsgId ? { ...m, isStreaming: false } : m
            );
            this.streamingMsgId = null;
        }
        this.isStreaming = false;
        this.isTyping = false;
        this.cdr.markForCheck();
    }

    private scrollToBottomDuringStream(): void {
        if (this.showScrollToBottom) return;
        const el = this.messageContainer?.nativeElement;
        if (el) {
            requestAnimationFrame(() => {
                el.scrollTop = el.scrollHeight;
            });
        }
    }

    ngAfterViewChecked(): void {
        if (this.shouldScrollToBottom) {
            this.scrollTimeout = setTimeout(() => {
                this.scrollToBottom();
            }, 300);
            this.shouldScrollToBottom = false;
        }
    }

    onMessageListScroll(): void {
        this.updateScrollToBottomVisibility();
    }

    toggleSidebar(): void {
        this.sidebarCollapsed = !this.sidebarCollapsed;
    }

    setTab(tab: 'chats' | 'saved'): void {
        this.activeTab = tab;
        if (this.isRecentsExpanded) {
            this.loadConversations();
        }
    }

    toggleMenu(event: MouseEvent, conv: Conversation): void {
        event.stopPropagation();
        if (this.openMenuId === conv.conversationId) {
            this.openMenuId = null;
        } else {
            this.openMenuId = conv.conversationId;
            const yPos = event.clientY;
            const windowHeight = window.innerHeight;
            this.menuOpensUp = windowHeight - yPos < 250;
        }
    }

    @HostListener('document:click')
    closeMenu(): void {
        this.openMenuId = null;
        this.showProfileMenu = false;
        this.showModelMenu = false;
        this.showPlusMenu = false;
    }

    toggleModelMenu(event: MouseEvent): void {
        event.stopPropagation();
        this.showPlusMenu = false;
        this.showModelMenu = !this.showModelMenu;
        if (this.showModelMenu) {
            this.isProviderView = true; // Reset to provider view when opening
        }
    }

    selectModel(provider: string, modelId: string): void {
        this.showModelMenu = false;
        if (this.selectedProvider === provider && this.selectedModel === modelId) {
            return;
        }

        if (!this.activeConversationId) {
            this.applySelectedModel(provider, modelId);
            return;
        }

        this.dialogService.open(ConfirmationDialog, {
            message: 'Switch Model',
            subMessage: 'Switching the model in this conversation may result in a context change.',
            iconType: 'warning-svg',
            variant: 'warning',
            buttons: [
                Buttons.Cancel,
                Buttons.Confirm
            ]
        }).afterClosed().subscribe((result: any) => {
            if (result) {
                this.updateConversationModel(provider, modelId);
            }
        });
    }

    setActiveProvider(providerName: string, event: MouseEvent): void {
        event.stopPropagation();
        this.activeProviderTab = providerName;
        this.isProviderView = false; // Move to models view
    }

    goBackToProviders(event: MouseEvent): void {
        event.stopPropagation();
        this.isProviderView = true;
    }

    getModelsForProvider(providerName: string): CatalogModel[] {
        return this.modelCatalog.find(
            (provider) => provider.name.toLowerCase() === providerName.toLowerCase())?.models || [];
    }

    get selectedModelDisplayName(): string {
        return this.getModelsForProvider(this.selectedProvider).find(
            (model) => model.value === this.selectedModel)?.displayName || this.selectedModel;
    }

    togglePlusMenu(event: MouseEvent): void {
        event.stopPropagation();
        this.showModelMenu = false;
        this.showPlusMenu = !this.showPlusMenu;
    }

    handlePlusAction(action: any): void {
        this.showPlusMenu = false;
    }

    shareConversation(event: MouseEvent, conv: Conversation): void {
        event.stopPropagation();
        this.openMenuId = null;
    }

    openArchiveDialog(event?: MouseEvent): void {
        event?.stopPropagation();
        this.openMenuId = null;
        this.showProfileMenu = false;
        this.isArchiveDialogOpen = true;
        this.cdr.markForCheck();
    }

    closeArchiveDialog(): void {
        this.isArchiveDialogOpen = false;
        this.loadConversations();
        this.cdr.markForCheck();
    }

    openSettingsDialog(event?: MouseEvent): void {
        event?.stopPropagation();
        this.showProfileMenu = false;
        this.isSettingsDialogOpen = true;
        this.cdr.markForCheck();
    }

    closeSettingsDialog(): void {
        this.isSettingsDialogOpen = false;
        this.cdr.markForCheck();
    }

    toggleFavourite(event: MouseEvent, conv: Conversation): void {
        event.stopPropagation();
        this.openMenuId = null;
        this.toggleFavouriteConversation(conv);
    }

    deleteConversation(event: MouseEvent, conv: Conversation): void {
        event.stopPropagation();
        this.openMenuId = null;

        this.dialogService.open(ConfirmationDialog, {
            message: 'Delete Conversation',
            subMessage: `"${conv.conversationTitle}" will be moved to the Engine Recycle Bin.`,
            iconType: 'trash-svg',
            variant: 'danger',
            buttons: [Buttons.Cancel, Buttons.Delete]
        }).afterClosed().subscribe((result: any) => {
            if (result) {
                this.chatService.deleteConversation(conv.conversationId).subscribe({
                    next: (res) => {
                        this.conversations = this.conversations.filter(c => c.conversationId !== conv.conversationId);
                        this.projects.forEach(p => {
                        });
                        this.cdr.detectChanges();
                        this.snack.showInfoMessage("Conversation Is Moved To Recylce Bin");
                        if (this.activeConversationId === conv.conversationId) {
                            this.activeConversationId = null;
                            this.router.navigate([EngineRoutes.PromptSpace]);
                        }
                    }, error: (err) => {
                        this.snack.showErrorMessage(err.error);
                    }
                });
            }
        });
    }

    startNewChat(): void {
        this.stopStreaming();
        this.router.navigate([EngineRoutes.PromptSpace]);
        this.activeConversationId = null;
        this.activeProject = null;
        this.messages = [];
        this.promptText = '';
        this.projectPromptText = '';
        this.shouldScrollToBottom = true;
        this.cdr.markForCheck();
    }

    loadConversation(conversationId: string, projectContext?: AIProjectInfo | null): void {
        this.stopStreaming();
        this.activeConversationId = conversationId;
        if (projectContext !== undefined) {
            this.activeProject = projectContext;
        }
        // Keep the sidebar project expanded and highlighted when opening a project conversation
        if (projectContext) {
            this.expandedSidebarProjectId = projectContext.id;
            this.isProjectsExpanded = true;
            // Load conversations for this project into map if not already loaded
            if (!this.projectConversationMap[projectContext.id]) {
                this.getProjectConversation(projectContext.id);
            }
        }
        this.router.navigate([EngineRoutes.PromptSpace, this.activeConversationId]);
        this.chatService.getConversationsById(conversationId).subscribe({
            next: (data: any) => {
                this.messages = data.messages.map((m: any) => ({
                    id: m.messageId?.toString(),
                    role: m.roleId == 1 ? EngineConstants.User : EngineConstants.Assistant,
                    content: m.content,
                    timestamp: m.messagSentAt
                }));
                this.applyConversationModel(data.modelUsed);
                this.cdr.markForCheck();
                this.shouldScrollToBottom = true;

                if (this.pendingAutoSendVoicePrompt) {
                    this.pendingAutoSendVoicePrompt = false;
                    this.sendMessage();
                    this.cdr.markForCheck();
                }
            }
        });
    }

    onEnterKey(event: Event): void {
        const ke = event as KeyboardEvent;
        if (!ke.shiftKey) {
            ke.preventDefault();
            this.sendMessage();
        }
    }

    onInputChange(): void {
        const el = this.promptInput?.nativeElement;
        if (el) {
            el.style.height = 'auto';
            el.style.height = Math.min(el.scrollHeight, 160) + 'px';
        }
    }

    private consumeVoiceReturnState(): void {
        const navState = history.state as {
            voiceTranscript?: string;
            autoSendVoiceTranscript?: boolean;
        } | null;

        if (navState?.voiceTranscript === undefined || navState?.voiceTranscript === null) {
            return;
        }

        const returnedText = navState.voiceTranscript.trim();
        this.promptText = returnedText;
        this.pendingAutoSendVoicePrompt = !!(navState.autoSendVoiceTranscript && returnedText);
        history.replaceState({}, '');
        this.cdr.markForCheck();
    }

    openVoiceMode(): void {
        // Prefetch microphone access immediately inside click gesture while navigating
        void this.sttMicrophoneService.acquire().catch(() => null);

        const existingPrompt = this.activeProject
            ? (this.projectPromptText || this.promptText)
            : this.promptText;

        this.router.navigate([`/${EngineRoutes.VoiceInteraction}`], {
            state: {
                conversationId: this.activeConversationId,
                existingPromptText: existingPrompt,
                model: this.selectedModel,
                provider: this.selectedProvider,
                projectId: this.activeProject?.id ?? null
            }
        });
    }

    onVoiceInput(): void {
        this.openVoiceMode();
    }

    async copyMessage(msg: ChatMessage, event: MouseEvent): Promise<void> {
        event.stopPropagation();

        const text = (msg.content ?? '').toString();
        if (!text.trim()) {
            return;
        }

        clearTimeout(this.copiedMessageResetTimeout);
        this.copiedMessageId = msg.id;
        this.cdr.detectChanges();

        try {
            await this.writeToClipboard(text);
            this.snack.showSuccessMessage('Copied to clipboard');
            this.copiedMessageResetTimeout = setTimeout(() => {
                if (this.copiedMessageId === msg.id) {
                    this.copiedMessageId = null;
                    this.cdr.detectChanges();
                }
            }, 1800);
        } catch (err) {
            console.error('Unable to copy message:', err);
            if (this.copiedMessageId === msg.id) {
                this.copiedMessageId = null;
                this.cdr.detectChanges();
            }
            this.snack.showErrorMessage('Unable to copy message');
        }
    }

    private async writeToClipboard(text: string): Promise<void> {
        if (navigator.clipboard?.writeText) {
            await navigator.clipboard.writeText(text);
            return;
        }

        const textarea = document.createElement('textarea');
        textarea.value = text;
        textarea.setAttribute('readonly', '');
        textarea.style.position = 'fixed';
        textarea.style.left = '-9999px';
        document.body.appendChild(textarea);
        textarea.focus();
        textarea.select();
        textarea.setSelectionRange(0, textarea.value.length);

        try {
            const copied = document.execCommand('copy');
            if (!copied) {
                throw new Error('Copy command was rejected.');
            }
        } finally {
            document.body.removeChild(textarea);
        }
    }

    loadConversations() {
        if (this.activeTab === 'chats') {
            this.chatService.getAllConversations().subscribe(
                {
                    next: (res: any) => {
                        this.conversations = res;
                        this.cdr.markForCheck();
                    },
                    error: (err) => {
                        console.log(err);
                    }
                }
            );
        } else {
            this.chatService.getFavouriteConversations().subscribe(
                {
                    next: (res: any) => {
                        this.conversations = res;
                        this.cdr.markForCheck();
                    },
                    error: (err) => {
                        console.log(err);
                    }
                }
            )
        }
    }

    sendMessage(projectId?: string): void {
        if (this.isStreaming) {
            return;
        }

        const text = this.promptText.trim();
        if (!text) {
            return;
        }

        const userMsg: ChatMessage = {
            id: this.generateId(),
            role: EngineConstants.User,
            content: text,
            timestamp: this.getCurrentTime(),
        };
        this.messages = [...this.messages, userMsg];
        this.promptText = '';

        if (this.promptInput?.nativeElement) {
            this.promptInput.nativeElement.style.height = 'auto';
        }

        this.shouldScrollToBottom = true;
        this.isTyping = true;
        this.isStreaming = true;
        this.streamingMsgId = null;
        this.cdr.markForCheck();

        const resolvedProjectId = projectId || this.activeProject?.id;
        const payload = {
            Prompt: text,
            Model: this.selectedModel,
            Provider: this.selectedProvider,
            ProjectId: resolvedProjectId
        };

        this.streamAbortController = new AbortController();
        const request$ = this.activeConversationId
            ? this.chatService.sendMessage(this.activeConversationId, payload, this.streamAbortController.signal)
            : this.chatService.sendNewMessage(payload, this.streamAbortController.signal);

        request$.pipe(
            takeUntil(this.destroy$),
            finalize(() => {
                this.streamAbortController = null;
                this.finalizeStreamingMessage();
            })).subscribe({
                next: (event: ChatStreamEvent) => {
                    if (event.type === 'metadata') {
                        const meta = event.data;
                        if (meta?.conversationId && meta.isNewConversation) {
                            // Set activeConversationId BEFORE navigate so route.paramMap does not reload & wipe streaming messages
                            this.activeConversationId = meta.conversationId;
                            this.loadConversations();
                            if (resolvedProjectId) {
                                this.getProjectConversation(resolvedProjectId);
                            }
                            this.router.navigate([EngineRoutes.PromptSpace, this.activeConversationId]);
                        }
                        return;
                    }

                    if (event.type === 'message') {
                        const chunk = event.data?.content ?? '';
                        if (!chunk) return;

                        if (!this.streamingMsgId) {
                            this.isTyping = false;
                            const newId = this.generateId();
                            this.streamingMsgId = newId;
                            const aiMsg: ChatMessage = {
                                id: newId,
                                role: EngineConstants.Assistant,
                                content: chunk,
                                timestamp: this.getCurrentTime(),
                                isStreaming: true
                            };
                            this.messages = [...this.messages, aiMsg];
                        } else {
                            this.messages = this.messages.map(m =>
                                m.id === this.streamingMsgId
                                    ? { ...m, content: `${m.content ?? ''}${chunk}` }
                                    : m
                            );
                        }

                        this.cdr.markForCheck();
                        this.scrollToBottomDuringStream();
                        return;
                    }

                    if (event.type === 'complete') {
                        this.finalizeStreamingMessage();
                    }
                },
                error: (err) => {
                    this.isTyping = false;
                    this.isStreaming = false;
                    const errText = err?.message || 'Sorry, I encountered an error. Please try again.';

                    if (this.streamingMsgId) {
                        this.messages = this.messages.map(m =>
                            m.id === this.streamingMsgId
                                ? { ...m, content: `${m.content}\n\n_${errText}_`, isStreaming: false, isError: true }
                                : m
                        );
                        this.streamingMsgId = null;
                    } else {
                        this.messages = [
                            ...this.messages,
                            {
                                id: this.generateId(),
                                role: EngineConstants.Assistant,
                                content: errText,
                                timestamp: this.getCurrentTime(),
                                isError: true
                            }
                        ];
                    }

                    this.cdr.markForCheck();
                    this.scrollToBottomDuringStream();
                }
            });
    }

    scrollToBottom(): void {
        try {
            const el = this.messageContainer?.nativeElement;
            if (el) {
                el.scrollTo({ top: el.scrollHeight, behavior: 'smooth' });
                this.showScrollToBottom = false;
                this.cdr.markForCheck();
            }
        } catch { }
    }

    private updateScrollToBottomVisibility(): void {
        const el = this.messageContainer?.nativeElement;
        if (!el) {
            return;
        }

        const distanceFromBottom = el.scrollHeight - el.scrollTop - el.clientHeight;
        const shouldShow = distanceFromBottom > 140;

        if (this.showScrollToBottom !== shouldShow) {
            this.showScrollToBottom = shouldShow;
            this.cdr.markForCheck();
        }
    }

    private generateId(): string {
        return `msg-${Date.now()}-${Math.floor(Math.random() * 9999)}`;
    }

    private getCurrentTime(): string {
        return new Date().toLocaleTimeString('en-US', {
            hour: '2-digit',
            minute: '2-digit',
        });
    }

    toggleProfileMenu(event: MouseEvent): void {
        event.stopPropagation();
        this.showProfileMenu = !this.showProfileMenu;
    }

    logout() {
        this.loader.show("Logout from the Engine");
        this.ids.logout().pipe(finalize(() => { this.loader.hide() })).subscribe({
            next: () => {
                this.snack.showSuccessMessage("Log out From the AI Engine");
                this.router.navigate(['']);
            },
            error: (err) => {
                this.snack.showErrorMessage(err.error);
            }
        });
    }

    enableTitleEdit(conv: Conversation): void {
        this.editingConversationId = conv.conversationId;
        this.tempConversationTitle = conv.conversationTitle;
        this.cdr.markForCheck();

        clearTimeout(this.enableTitleEditTimeout);
        this.enableTitleEditTimeout = setTimeout(() => {
            const editInput = document.querySelector<HTMLInputElement>(
                `input[data-conversation-id="${conv.conversationId}"]`
            );
            editInput?.focus();
        });
    }

    renameConversation(event: MouseEvent, conv: Conversation): void {
        event.stopPropagation();
        this.openMenuId = null;
        this.enableTitleEdit(conv);
    }

    onEnter(event: any, conv: Conversation) {
        event.preventDefault();
        this.IsEnteredTriggerd = true;
        this.saveTitle(conv);
        (event.target as HTMLInputElement).blur();
    }

    onBlur(conv: Conversation) {
        if (this.IsEnteredTriggerd) {
            this.IsEnteredTriggerd = false;
            return;
        }
        this.saveTitle(conv);
    }

    saveTitle(conv: Conversation): void {
        const trimmedTitle = this.tempConversationTitle.trim();

        if (trimmedTitle) {
            conv.conversationTitle = trimmedTitle;
            this.chatService.updateConversation(conv.conversationId,
                [{ op: 'replace', path: '/Title', value: conv.conversationTitle }]).subscribe({
                    next: (res) => {
                        this.snack.showSuccessMessage("Title Updated Successfully");
                    },
                    error: (err) => {
                        console.log(err);
                        this.snack.showErrorMessage(err.error);
                    }
                });
        }

        this.editingConversationId = null;
    }

    toggleFavouriteConversation(conv: Conversation): void {
        this.chatService.updateConversation(conv.conversationId,
            [{ op: 'replace', path: '/IsFavorite', value: !conv.isFavorite }]).pipe(
                finalize(() => this.loadConversations())
            ).subscribe({
                next: (res) => {
                    if (conv.isFavorite) {
                        this.snack.showSuccessMessage("Conversation Removed from Favourites");
                    } else {
                        this.snack.showSuccessMessage("Conversation Moved to Favourites");
                    }
                },
                error: (err) => {
                    console.log(err);
                    this.snack.showErrorMessage(err.error);
                }
            });
    }

    archiveConversation(event: any, conversation: Conversation) {
        event.stopPropagation();
        this.chatService.updateConversation(conversation.conversationId, [{ op: 'replace', path: '/IsArchived', value: true }]).subscribe({
            next: () => {
                this.conversations = this.conversations.filter(c => c.conversationId != conversation.conversationId);
                if (this.activeConversationId === conversation.conversationId) {
                    this.startNewChat();
                }
                this.snack.showInfoMessage("Conversation Archive Successfully");
                this.cdr.markForCheck();
            }, error: (err) => {
                this.snack.showErrorMessage(err.error);
            }
        })
    }

    cancelEdit(): void {
        this.editingConversationId = null;
        this.cdr.markForCheck();
    }

    getModels() {
        this.promptSpaceService.getModels().subscribe((models: CatalogProvider[]) => {
            this.modelCatalog = models ?? [];
            this.selectedProvider = this.modelCatalog[0]?.name ?? '';
            this.selectedModel = this.modelCatalog[0]?.models[0]?.value ?? '';
            this.activeProviderTab = this.selectedProvider;

            this.cdr.markForCheck();
        });
    }

    private updateConversationModel(provider: string, modelId: string): void {
        if (!this.activeConversationId) {
            this.applySelectedModel(provider, modelId);
            return;
        }

        this.chatService.updateConversation(this.activeConversationId,
            [{ op: 'replace', path: '/ModelUsed', value: modelId }]).subscribe({
                next: () => {
                    this.applySelectedModel(provider, modelId);
                },
                error: (err) => {
                    console.log(err);
                    this.snack.showErrorMessage(err.error);
                }
            });
    }

    private applySelectedModel(provider: string, modelId: string): void {
        this.selectedProvider = provider;
        this.selectedModel = modelId;
        this.activeProviderTab = provider;
        this.cdr.markForCheck();
    }

    private applyConversationModel(modelId?: string | null, providerName?: string | null): void {
        if (!modelId) {
            return;
        }

        const provider = providerName
            || this.findProviderByModel(modelId)?.name
            || this.selectedProvider

        this.applySelectedModel(provider, modelId);
    }

    private findProviderByModel(modelId: string): CatalogProvider | undefined {
        return this.modelCatalog.find((provider) =>
            provider.models.some((model) => model.value.toLowerCase() === modelId.toLowerCase())
        );
    }

    formatTimestamp(timestamp: string): string {
        const date = new Date(timestamp);

        if (isNaN(date.getTime())) {
            return timestamp;
        }

        const now = new Date();

        const isToday =
            date.getDate() === now.getDate() &&
            date.getMonth() === now.getMonth() &&
            date.getFullYear() === now.getFullYear();

        if (isToday) {
            return date.toLocaleTimeString([], {
                hour: 'numeric',
                minute: '2-digit'
            });
        }

        return date.toLocaleDateString([], {
            month: 'short',
            day: 'numeric'
        }) +
            ' ' +
            date.toLocaleTimeString([], {
                hour: 'numeric',
                minute: '2-digit'
            });
    }

    openEngineDrive(event?: MouseEvent): void {
        event?.stopPropagation();
        this.showProfileMenu = false;
        this.isEngineDriveDialogOpen = true;
        this.cdr.markForCheck();
    }

    closeEngineDriveDialog(): void {
        this.isEngineDriveDialogOpen = false;
        this.cdr.markForCheck();
    }

    toggleProjectsSection(): void {
        this.isProjectsExpanded = !this.isProjectsExpanded;
        if (this.isProjectsExpanded) {
            this.getProjects();
        }
        this.cdr.markForCheck();
    }

    toggleRecentsSection(): void {
        this.isRecentsExpanded = !this.isRecentsExpanded;
        if (this.isRecentsExpanded) {
            this.loadConversations();
        }
        this.cdr.markForCheck();
    }

    openCreateProjectDialog(event?: MouseEvent): void {
        event?.stopPropagation();
        this.isCreateProjectDialogOpen = true;
        this.cdr.markForCheck();
    }

    closeCreateProjectDialog(): void {
        this.isCreateProjectDialogOpen = false;
        this.cdr.markForCheck();
    }

    onProjectCreated(project: AIProject): void {
        this.projectService.createProject(project).subscribe({
            next: (res) => {
                this.snack.showSuccessMessage("Project Created Successfully");
                this.getProjects();
            }, error: (err) => {
                this.snack.showErrorMessage(err);
            }
        });
    }

    getProjects(): void {
        this.projectService.getProjects().subscribe({
            next: (res: any) => {
                this.projectInfo = res as AIProjectInfo[];
                this.cdr.markForCheck();
            }, error: (err) => {
                this.snack.showErrorMessage(err);
            }
        });
    }

    isProjectExpanded(proj: AIProjectInfo): boolean {
        if (!proj) return false;
        if (this.manuallyCollapsedProjectIds.has(proj.id)) {
            return false;
        }
        return this.expandedSidebarProjectId === proj.id || this.activeProject?.id === proj.id;
    }

    toggleProjectChevron(proj: AIProjectInfo, event: Event): void {
        event.stopPropagation();
        if (this.isProjectExpanded(proj)) {
            this.manuallyCollapsedProjectIds.add(proj.id);
            if (this.expandedSidebarProjectId === proj.id) {
                this.expandedSidebarProjectId = null;
            }
        } else {
            this.manuallyCollapsedProjectIds.delete(proj.id);
            this.expandedSidebarProjectId = proj.id;
            if (!this.projectConversationMap[proj.id]) {
                this.getProjectConversation(proj.id);
            }
        }
        this.cdr.markForCheck();
    }

    openProjectWorkspace(project: AIProjectInfo, event?: Event): void {
        event?.stopPropagation();
        this.expandedSidebarProjectId = this.expandedSidebarProjectId === project.id ? null : project.id;
        this.isProjectExiting = false;
        this.activeProject = project;
        this.activeConversationId = null;
        this.messages = [];
        this.projectSubTab = 'chats';
        this.projectPromptText = '';
        this.getProjectConversation(project.id);
        this.router.navigate([EngineRoutes.PromptSpace]);
        this.cdr.markForCheck();
    }

    sendProjectMessage(): void {
        const text = this.projectPromptText.trim();
        if (!text) return;
        this.isProjectExiting = true;
        this.cdr.markForCheck();

        setTimeout(() => {
            this.promptText = text;
            this.projectPromptText = '';
            this.isProjectExiting = false;
            this.sendMessage();
            this.cdr.markForCheck();
        }, 160);
    }


    getProjectConversation(projectId?: string) {
        if (!projectId) {
            return;
        }
        this.projectService.getProjectConversation(projectId).subscribe({
            next: (res) => {
                const convs = res as ProjectConversationInfo[];
                this.projectConversation = convs;
                this.projectConversationMap = { ...this.projectConversationMap, [projectId]: convs };
                this.cdr.markForCheck();
            }, error: (err) => {
                console.log(err);
                this.snack.showErrorMessage(err.error);
            }
        });
    }

    get pinnedConversations(): Conversation[] {
        return this.conversations.filter(c => c.isPinned);
    }
}