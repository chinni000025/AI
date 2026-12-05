import { inject, Injectable, NgZone } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { firstValueFrom, Observable } from 'rxjs';
import { environment } from '../../environments/environment.developement';
import { TokenService } from './token-service';
import { EncryptionService } from './encryption.service';
import { IdentityService } from './identity-service';
import { Router } from '@angular/router';
import { ChatStreamEvent, EngineConstants, ExcludeEncryptionEndPoints } from './engine-route-constants';
@Injectable({
    providedIn: 'root',
})
export class EngineCore {
    private baseUrl = environment.apiUrl;
    private tokenService = inject(TokenService);
    private encryptionService = inject(EncryptionService);
    private identityService = inject(IdentityService);
    private ngZone = inject(NgZone);
    private router = inject(Router);
    constructor(private httpClient: HttpClient) { }

    post<T>(endpoint: any, payload: any): Observable<T> {
        return this.httpClient.post<T>(`${this.baseUrl}/${endpoint}`, payload, { withCredentials: true })
    }

    get<T>(endpoint: any): Observable<T> {
        return this.httpClient.get<T>(`${this.baseUrl}/${endpoint}`, { withCredentials: true });
    }

    delete<T>(endpoint: any, params: any) {
        return this.httpClient.delete<T>(`${this.baseUrl}/${endpoint}`, { params, withCredentials: true });
    }

    patch<T>(endpoint: any, operation: any) {
        return this.httpClient.patch<T>(`${this.baseUrl}/${endpoint}`, operation,
            {
                headers: { 'Content-Type': 'application/json-patch+json' },
                withCredentials: true
            }
        );
    }

    getText(endpoint: string): Observable<string> {
        return this.httpClient.get(`${this.baseUrl}/${endpoint}`,
            {
                responseType: 'text',
            }
        );
    }

    getBlob(endpoint: string): Observable<Blob> {
        return this.httpClient.get(`${this.baseUrl}/${endpoint}`, {
            responseType: 'blob',
            withCredentials: true
        });
    }


    streamSse(endpoint: string, payload: any, externalSignal?: AbortSignal): Observable<ChatStreamEvent> {
        return new Observable<ChatStreamEvent>(observer => {
            const abortController = new AbortController();
            const onExternalAbort = () => abortController.abort();

            if (externalSignal) {
                if (externalSignal.aborted) {
                    abortController.abort();
                } else {
                    externalSignal.addEventListener('abort', onExternalAbort, { once: true });
                }
            }

            const execute = async () => {
                try {
                    const url = `${this.baseUrl}/${endpoint}`;
                    const shouldEncrypt = !ExcludeEncryptionEndPoints.some(e => url.includes(e));

                    let requestBody: any = payload;
                    if (shouldEncrypt && payload !== null && payload !== undefined) {
                        const encrypted = await this.encryptionService.encrypt(payload);
                        requestBody = { payload: encrypted };
                    }

                    const sendFetch = async (overrideBearer?: string): Promise<Response> => {
                        const headers: Record<string, string> = {
                            'Content-Type': 'application/json',
                            'Accept': 'text/event-stream'
                        };

                        const accessToken = overrideBearer ?? this.tokenService.getAccessToken();
                        if (accessToken) {
                            headers['Authorization'] = `Bearer ${accessToken}`;
                        }

                        const validationToken = this.tokenService.getEngineValidationToken();
                        if (validationToken) {
                            headers[EngineConstants.EngineVerification] = validationToken;
                        }

                        if (shouldEncrypt) {
                            headers['AIEngine-Encryption'] = 'true';
                        }

                        return fetch(url, {
                            method: 'POST',
                            headers,
                            body: JSON.stringify(requestBody),
                            credentials: 'include',
                            signal: abortController.signal
                        });
                    };

                    let response = await sendFetch();

                    if (response.status === 401) {
                        try {
                            const refreshed = await firstValueFrom(this.identityService.refreshToken());
                            this.tokenService.setAccessToken(refreshed.response.engineIgnition);
                            this.tokenService.setEngineValidationToken(refreshed.response.engineValidation);
                            response = await sendFetch(refreshed.response.engineIgnition);
                        } catch (refreshErr) {
                            this.tokenService.clear();
                            this.ngZone.run(() => this.router.navigate(['/']));
                            throw refreshErr;
                        }
                    }

                    if (!response.ok) {
                        const errText = await response.text().catch(() => '');
                        let message = `Streaming request failed (${response.status}).`;
                        try {
                            const parsed = JSON.parse(errText);
                            if (parsed?.errorMessage) {
                                message = parsed.errorMessage;
                            }
                        } catch {
                            if (errText) message = errText;
                        }
                        throw new Error(message);
                    }

                    if (!response.body) {
                        throw new Error('ReadableStream is not supported or response body is empty.');
                    }

                    const reader = response.body.getReader();
                    const decoder = new TextDecoder('utf-8');
                    let buffer = '';

                    const processFrame = (rawFrame: string) => {
                        if (!rawFrame.trim()) return;

                        let eventName = 'message';
                        const dataLines: string[] = [];

                        for (const rawLine of rawFrame.split(/\r?\n/)) {
                            if (!rawLine || rawLine.startsWith(':')) continue;
                            if (rawLine.startsWith('event:')) {
                                eventName = rawLine.slice(6).trim();
                            } else if (rawLine.startsWith('data:')) {
                                dataLines.push(rawLine.slice(5).trimStart());
                            }
                        }

                        if (dataLines.length === 0) return;
                        const dataStr = dataLines.join('\n');

                        let parsed: any = {};
                        try {
                            parsed = JSON.parse(dataStr);
                        } catch {
                            parsed = { content: dataStr };
                        }

                        this.ngZone.run(() => {
                            if (eventName === 'metadata') {
                                observer.next({ type: 'metadata', data: parsed });
                            } else if (eventName === 'message') {
                                observer.next({ type: 'message', data: parsed });
                            } else if (eventName === 'complete') {
                                observer.next({ type: 'complete' });
                            } else if (eventName === 'error') {
                                observer.error(new Error(parsed?.message || parsed?.errorMessage || 'Streaming error occurred.'));
                            }
                        });
                    };

                    while (true) {
                        const { value, done } = await reader.read();
                        if (done) break;

                        buffer += decoder.decode(value, { stream: true });
                        const frames = buffer.split(/\r?\n\r?\n/);
                        buffer = frames.pop() ?? '';

                        for (const frame of frames) {
                            processFrame(frame);
                        }
                    }

                    buffer += decoder.decode();
                    if (buffer.trim()) {
                        processFrame(buffer);
                    }

                    this.ngZone.run(() => observer.complete());
                } catch (err: any) {
                    if (err?.name === 'AbortError' || abortController.signal.aborted) {
                        this.ngZone.run(() => observer.complete());
                        return;
                    }
                    this.ngZone.run(() => observer.error(err));
                }
            };

            void execute();

            return () => {
                if (externalSignal) {
                    externalSignal.removeEventListener('abort', onExternalAbort);
                }
                abortController.abort();
            };
        });
    }
}
