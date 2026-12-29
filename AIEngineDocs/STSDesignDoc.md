# AIEngine Gateway–Nexus Secure Service-to-Service Communication Design Document

> **Document Status:** Deep Architecture & Implementation Baseline  
> **Primary Scope:** Secure Service-to-Service (STS) authentication, network isolation, Prompt Space → `EngineDrive` attachment flow, authenticated Gateway → Nexus dispatch & fast recognition, Nexus → Gateway callbacks, and SignalR client status indication.  
> **Deferred Scope (Separate Task):** Nexus internal RAG processing workers (text extraction, chunking, embedding generation, Qdrant indexing/retrieval, and vector lifecycle). Interfaces and contracts needed so STS supports that future phase cleanly are defined here, while worker internals are explicitly separated.

---

## 1. Executive Summary

This document defines the production architecture for secure, reliable, horizontally scalable communication between two independent ASP.NET Core services in AIEngine:

- **AIEngine Gateway (`AIEngineHost` / `AIEngineGateway`):** The single publicly exposed application API and system of record for end-user authentication, authorization, relational data (SQL Server and PostgreSQL), `EngineDrive` document storage, conversation/message persistence, job ownership, and client-facing SignalR notifications.
- **AIEngine Nexus (`AIEngineNexus`):** A private backend service operating strictly inside isolated internal infrastructure. Only **AIEngine Gateway** may communicate with **AIEngine Nexus**; Nexus exposes zero public endpoints.

### Core Business Flow Covered by This Design

1. **Pre-Upload on Attachment (Prompt Space → `EngineDrive`):** When a user attaches a file in Prompt Space, the client immediately uploads the file chunks through Gateway's existing `EngineDrive` pipeline and stores it as an `EngineFile` (`ItemType = RAGFile`) with `FileAccessors` ownership, before the user even finishes typing or clicks Send.
2. **Message Send & Context Binding (`Message` + `FileContext`):** When the user sends the prompt with attached file IDs, Gateway atomically validates file ownership, persists the `Conversation` / `Message`, links the files via `FileContext`, and records a durable processing job + outbox entry.
3. **Authenticated Dispatch & Fast Recognition (Gateway → Nexus):** Gateway signs a short-lived Gateway RSA JWT and calls Nexus over the private internal network (`POST /internal/nexus/jobs`). Nexus verifies Gateway's identity and authorization scopes, validates/registers the work request, and returns a fast `202 Accepted` recognition response (`jobId`, `status: Accepted`).
4. **Immediate Client Indication (Gateway → SignalR):** Once Nexus recognizes the request (or if Nexus is transiently unavailable and the outbox queues retry), Gateway persists the state transition and pushes a real-time indication to the owning user via SignalR.
5. **Asynchronous RAG Execution (Separate Future Task):** Heavy document download, extraction, chunking, embedding generation, and Qdrant vector writes will run later inside dedicated Nexus background workers, using Nexus's own RSA JWT to stream the authorized file from Gateway and report progress/completion callbacks back to Gateway.

### Key Architectural Invariants

- **Gateway owns all authoritative data:** Relational DB (SQL Server / PostgreSQL), `EngineDrive` files, user identity, job state, and SignalR client targeting.
- **Nexus is strictly private:** Reachable only from Gateway on a private backend network; blocked at the edge proxy and unexposed on host ports.
- **Asymmetric zero-shared-private-key trust:** Gateway and Nexus hold independent RSA-3072 key pairs. Private keys are never shared across service boundaries.
- **No direct DB or physical storage sharing:** Nexus never connects directly to Gateway's database or filesystem.
- **Asynchronous handoff on message send:** Gateway's `Send Message` flow must never block on long-running RAG processing; it requires only fast authenticated acknowledgement (`202 Accepted`) from Nexus.

---

## 2. Architecture Goals and Non-Goals

### 2.1 Primary Goals

1. **Enforce strict service isolation:** Guarantee that only AIEngine Gateway can invoke AIEngine Nexus, and Nexus cannot be accessed from the public internet or unauthorized containers.
2. **Establish independent bidirectional STS auth:** Authenticate Gateway → Nexus and Nexus → Gateway requests using independent RSA key pairs and short-lived, scope-bound JWTs.
3. **Reuse existing `EngineDrive` upload/storage infrastructure:** Leverage existing chunked upload, dual-DB storage (`PostgreSQL` / `SQL Server`), `EngineFile`, `FileAccessors`, and `FileContext` entities for Prompt Space attachments (`ItemType = RAGFile`).
4. **Deliver fast, reliable Nexus recognition & client feedback:** Acknowledge attached-document handoff cleanly on message send and notify the owning client via SignalR without blocking chat latency.
5. **Support horizontal scaling:** Allow multiple Gateway and Nexus replicas without per-replica key management or shared local temporary disks.
6. **Prevent data corruption under retries or crashes:** Provide durable job ownership, transactional outbox recovery, fencing tokens (`AttemptNumber`), idempotent callbacks, and orphan-file cleanup.
7. **Stay future-ready for Nexus RAG workers:** Define the document-streaming, callback, cancellation, and Qdrant idempotency contracts without coupling STS implementation to future chunker/embedder internals.

### 2.2 Non-Goals

- Replacing end-user JWT authentication (`JwtServiceConfiguration` symmetric HMAC user tokens).
- Giving Nexus direct access to Gateway's SQL Server or PostgreSQL databases.
- Using Redis as the authoritative durable job database (Redis is for SignalR backplane, session state, caching, and rate limiting).
- Exposing Nexus or Qdrant to public ingress or end users.
- Implementing the internal Nexus document extraction, chunking, embedding model orchestration, or Qdrant search pipeline in this phase (deferred to the dedicated Nexus RAG Worker task).
- Claiming exactly-once delivery without end-to-end idempotency across DB, dispatch, workers, and Qdrant.

---

## 3. High-Level Architecture & Trust Boundaries

### 3.1 Logical Architecture Diagram

```text
                             PUBLIC INTERNET
                                    |
                          Client Applications
                          (Angular Prompt Space)
                                    |
                               HTTPS / WSS
                                    |
                           NGINX / EDGE PROXY
                     (Blocks ^/+internal(/|$) CI)
                                    |
                         Public Edge Network Only
                                    |
                                    v
                       AIENGINE GATEWAY REPLICAS
                    (Public API + SignalR + Drive)
                      /             |             \
                     /              |              \
     Relational DB            EngineDrive          Redis
  (SQL Server / Postgres)   (FileContents /     (SignalR Backplane,
  - Users, Conversations,    Large Objects)      Sessions, Rate Limit)
    Messages, FileContext,
    FileAccessors, RagJobs,
    Outbox, Quartz
                                    |
                     Private Backend Network Only
                 (Gateway RSA JWT | Internal TLS/mTLS)
                                    |
                                    v
                       AIENGINE NEXUS REPLICAS
                          (Private Service)
                           /              \
              Fast Ack API                 (Future Task)
         POST /internal/nexus/jobs       RAG Workers + Temp
         - Verify Gateway JWT              Per-Job Storage
         - Validate & Enqueue/Ack               |
         - Return 202 Accepted                  v
                                             QDRANT
                                       (Private Vector DB)
```

### 3.2 Network & Edge Boundaries

Only the NGINX edge proxy should expose public ports (`80` / `443`). The following must **never** expose public or host-bound ports in production:

- `AIEngineNexus`
- Relational DB (`SQL Server` / `PostgreSQL`)
- `Redis`
- `Qdrant`

Mandatory edge and network rules:

1. **Case-Insensitive Internal Route Blocking:** ASP.NET Core routing is case-insensitive (`[Route("internal/...")]`), whereas NGINX prefix matching (`location ^~ /internal/`) is case-sensitive. NGINX **must** use a case-insensitive regex block:
   ```nginx
   location ~* ^/+internal(/|$) {
       return 404;
   }
   ```
   **Defense-in-depth alternative (recommended):** Bind internal Gateway endpoints (used by Nexus callbacks and document streaming) onto a dedicated internal Kestrel port (e.g., `8081`) that NGINX never routes to, rather than relying solely on path filtering on the public port (`8080`).
2. **Dual-Network Isolation in Container Orchestration:**
   - `nginx` → `edge` network only.
   - `ai-engine-host` (Gateway) → `edge` and `backend` networks.
   - `ai-engine-nexus`, `qdrant`, `redis`, and DB → `backend` network only (`internal: true`, with zero `ports:` published to the host).
3. **Firewall / Host Rules:** Container `expose` directives are metadata, not a firewall. Host firewall rules and Docker internal networks must prevent direct external access to backend ports.

---

## 4. Service Responsibilities

### 4.1 AIEngine Gateway

Gateway is the central application authority and sole public ingress:

- User authentication, authorization, and session management.
- Relational persistence in **SQL Server or PostgreSQL** (via `SqlServerEngineContext` / `PostgreSqlEngineContext`).
- `EngineDrive` chunked uploads, atomic finalization, storage metering, and recycle-bin lifecycle (`EngineFile`, `FileContent`, `FileAccessors`, `FileContext`).
- Prompt Space conversation and message persistence (`Conversation`, `Message`).
- RAG job ownership, durable state machine, transactional outbox, and lease/attempt tracking.
- Authenticated Gateway → Nexus job dispatch (`POST /internal/nexus/jobs`).
- Authenticated internal endpoints for Nexus (`/internal/nexus/*`): authorized document streaming and job progress/completion callbacks.
- Client-facing SignalR notifications (`NotificationHub`) scaled across replicas via Redis backplane.

### 4.2 AIEngine Nexus

Nexus is a strictly private compute and vector orchestration service:

**In Current STS Baseline Scope:**
- Expose private internal endpoints (`/internal/service-auth/ping`, `POST /internal/nexus/jobs`, and future `/internal/nexus/*` control endpoints).
- Authenticate incoming requests strictly via Gateway's RSA public key (`GatewayServiceJwt`), validating `iss`, `aud`, `exp`, `nbf`, `sub`, `kid`, and required `scope`.
- Validate incoming job dispatch requests, record/enqueue them for processing (or acknowledge receipt cleanly), and return a fast deterministic `202 Accepted` response so Gateway can immediately inform the client.
- Sign outbound requests to Gateway using Nexus's own RSA private key (`NexusServiceJwt`).

**In Deferred RAG Worker Scope (Separate Task):**
- Stream authorized source documents from Gateway via authenticated internal file APIs into an isolated, bounded per-job temporary workspace.
- Extract text, clean/chunk content, generate embeddings, and upsert vectors into Qdrant.
- Send progress/completion/failure callbacks with `AttemptNumber` fencing tokens back to Gateway.
- Delete temporary working files upon safe completion or failure cleanup.

**Nexus Must Never:**
- Connect directly to Gateway's SQL Server or PostgreSQL database.
- Mount or read Gateway's physical host/container storage paths.
- Accept calls directly from browsers, external clients, or NGINX.
- Decide which user owns a job or choose SignalR recipients.
- Depend on another Nexus replica's temporary local filesystem.

---

## 5. Prompt Space → `EngineDrive` → Gateway → Nexus End-to-End Flow

This section captures the exact lifecycle for Prompt Space file attachments and evaluates the design against existing system entities.

### 5.1 Architectural Assessment of This Approach

Using **`EngineDrive` (`EngineFile` with `ItemType = RAGFile`) + `FileAccessors` + `FileContext`** for Prompt Space uploads is **a sound, production-grade pattern**:

- **Non-blocking pre-upload UX:** Uploading chunks as soon as the user attaches a file avoids huge single-request payloads when the user clicks Send and allows chunk retry/resume via `EngineFileUploadingSession`.
- **Single storage authority:** Reusing `EngineDrive` avoids maintaining a parallel file-storage stack (`MessageAttachment.FilePath` on local disk is currently unused and would break multi-replica deployments).
- **Decoupled recognition vs. heavy processing:** Triggering Nexus upon Message Send and getting an immediate `202 Accepted` recognition keeps chat submission fast and resilient, while letting heavy RAG workers execute asynchronously.

To make this flow truly production-grade with your existing schema, the implementation must enforce the boundary rules in Sections 5.3 and 5.4 below.

### 5.2 Sequence Flow

```text
User (Prompt Space)        Gateway (Public + Internal)              Nexus (Private)
       |                              |                                    |
       | 1. Attach file               |                                    |
       |--- POST initiate-upload ---->| (ItemType = RAGFile)               |
       |--- POST uploadChunks ------->| (Store chunks in DB)               |
       |--- POST finalize ----------->| (Create EngineFile + FileAccessors)|
       |<-- 200 OK (fileId) ----------|                                    |
       |                              |                                    |
       | 2. Click Send (prompt + [fileIds])                                |
       |--- POST send message ------->|                                    |
       |                              | TX BEGIN:                          |
       |                              |  - Verify FileAccessors & !Recycled|
       |                              |  - Save Conversation + Message     |
       |                              |  - Insert FileContext links        |
       |                              |  - Insert RagJob (Queued) + Outbox |
       |                              | TX COMMIT                          |
       |                              |                                    |
       |                              | 3. Dispatch (Gateway RSA JWT)      |
       |                              |--- POST /internal/nexus/jobs ----->|
       |                              |                                    | Verify Gateway JWT + scope
       |                              |                                    | Validate job payload
       |                              |                                    | Enqueue / register intent
       |                              |<-- 202 Accepted (jobId, status) ---|
       |                              |                                    |
       |                              | 4. Persist status = AcceptedByNexus|
       | 5. SignalR push              |                                    |
       |<-- NotificationHub event ----| ("File recognized by Nexus")       |
       |                              |                                    |
       |                              | === [Separate Task: RAG Workers] ==|
       |                              |<-- GET /jobs/{id}/document (JWT) --|
       |                              |--- Stream authorized bytes ------->|
       |                              |                                    | Extract -> Chunk -> Embed -> Qdrant
       |                              |<-- PATCH /jobs/{id}/status (JWT) --|
       |<-- SignalR completion push --| (Derived owner from DB)            |
```

### 5.3 Required Alignment with Existing Entities

Inspecting the current schema highlights five necessary rules so existing entities do not conflict:

1. **Drive Upload Initiation (`UploadInitiateRequest` / `EngineFileUploadingSession`):**
   - Today `FinalizeUploadAtomicAsync` hardcodes `ItemType = EngineFileType.File` (`0`).
   - Add `ItemType` (`EngineFileType`, e.g. `RAGFile = 2`) to `UploadInitiateRequest` and `EngineFileUploadingSession` so finalized Prompt Space files persist with `ItemType = RAGFile` instead of appearing in the user's regular Drive folder view.
   - Update `EngineDriveRepository.GetEngineFilesAsync` to filter by `ItemType` (regular Drive queries show `File` and `Folder`; RAG source views query `RAGFile` or linked contexts).

2. **Do Not Mutate Existing Drive File `ItemType`:**
   - If a user later attaches an *existing* Drive document (`ItemType = File`) into a conversation for RAG, **never overwrite `EngineFile.ItemType` to `RAGFile`**, or it will vanish from their Drive folder.
   - `ItemType` represents **storage origin** (`File` / `Folder` / `RAGFile`). Whether a file is linked to a conversation or indexed in Qdrant is represented by `FileContext` + `RagJob`, not `ItemType`.

3. **`FileContext` Extensions & Integrity:**
   - Current [FileContext](file:///e:/Ai-workspace/ai-engine/AIEngineConnectivity/Entities/FileContext.cs) has `Id`, `FileId`, `ConversationId` (`int?`), and `ChatId` (`int?`).
   - **Add `ProjectId` (`Guid?`):** Prompt Space supports project-level sources (`projectSubTab: 'sources'`), which require linking an `EngineFile` to a `Project`.
   - **Message-Level Attachment Link:** Decide cleanly between adding nullable `MessageId` (`long?`) to `FileContext` (to render `"attached to message"` pills directly from `EngineFile`) or pointing `MessageAttachment` to `EngineFileId` rather than `FilePath`. Keeping one unified link via `FileContext` avoids maintaining two parallel attachment tables.
   - **Foreign Keys & Indexes:** Add explicit FKs/indexes on `ConversationId`, `ChatId`, `ProjectId`, and unique constraints (e.g., `(FileId, ConversationId)` / `(FileId, MessageId)`) to prevent duplicate links and orphaned rows on deletion.

4. **`FileAccessors` vs. Shared Context Authorization:**
   - Currently `EngineDriveService` checks `f.CreatedBy == userId` and ignores `FileAccessors`.
   - Update Gateway authorization so a user can access/download/query a file if **either**:
     - They have a `FileAccessors` row for `FileId` (with a unique index on `(FileId, UserId)`), **OR**
     - They are an authorized member of the linked `FileContext` (`Conversation` owner / `ConversationShare`, `ProjectMember`, or `GroupChatMember`),
     - **AND** `EngineFile.IsRecyled == false`.
   - Keep Nexus authorization completely separate: Nexus accesses a file **only** through a job-scoped internal endpoint authorized by a valid `RagJob` record (`JobId` → `FileId`), never as a user.

5. **Orphaned Pre-Upload Cleanup:**
   - Because Prompt Space uploads happen *before* the user clicks Send, users may upload a file and then close the tab or remove the attachment chip without sending.
   - A scheduled cleanup job (`CleanSessionsAndChunks` or a dedicated `OrphanRagFileCleanupJob`) must purge `EngineFile` records where `ItemType = RAGFile`, no `FileContext` / `RagJob` references them, and `CreatedAt` exceeds a grace period (e.g., 24 hours).

### 5.4 Dedicated Job State vs. File State

Do **not** overload `EngineFile` or `UploadStatus` (`Initiated..TimeOut`) with RAG processing states. Use a dedicated `RagProcessingJobs` entity in Gateway's relational DB:

- `Id` (`Guid`, stable `JobId`)
- `EngineFileId` (`Guid`, FK → `EngineFiles`)
- `FileContextId` (`Guid?`, FK → `FileContexts`)
- `CreatedByUserId` (`int`, authoritative SignalR recipient owner)
- `ContentSha256` (`string`, computed at finalize or job creation for download verification & Qdrant version checks)
- `Status` (`Queued`, `Dispatched`, `AcceptedByNexus`, `Processing`, `RetryPending`, `Succeeded`, `Failed`, `Cancelled`, `DeadLettered`)
- `AttemptNumber` (`int`, monotonic fencing token incremented on each dispatch/claim)
- `LeaseExpiresAt` (`DateTime?`)
- `NextRetryAt` (`DateTime?`)
- `LastError` (`string?`)
- `CreatedAt`, `UpdatedAt`, `CompletedAt`

And a `RagProcessingJobEvents` table (keyed by unique `(JobId, EventId)`) for idempotent callback deduplication and audit trail.

---

## 6. Service-to-Service Authentication & Authorization

### 6.1 Asymmetric Key Architecture

Gateway and Nexus authenticate each other using **two independent RSA key pairs**:

| Key | Custody | Purpose |
| :--- | :--- | :--- |
| **Gateway Private Key** | Gateway replicas only | Signs outbound Gateway → Nexus JWTs (`GatewayServiceJwt`) |
| **Gateway Public Key** | Distributed to Nexus replicas | Verifies incoming Gateway → Nexus JWTs |
| **Nexus Private Key** | Nexus replicas only | Signs outbound Nexus → Gateway JWTs (`NexusServiceJwt`) |
| **Nexus Public Key** | Distributed to Gateway replicas | Verifies incoming Nexus → Gateway JWTs |

**Critical Security Rule:** Gateway must **never** mount `nexus-private.pem`, and Nexus must **never** mount `gateway-private.pem`. Do not share a single directory containing both private keys across both containers. Mount separate read-only secret volumes/secrets per service:
- Gateway mounts: `gateway-private.pem`, `nexus-public.pem(s)`
- Nexus mounts: `nexus-private.pem`, `gateway-public.pem(s)`

### 6.2 Shared Replica Keys vs. Trade-Off

All replicas of one logical service share that logical service's RSA key pair (`AIEngine.Gateway` or `AIEngine.Nexus`).
- **Benefit:** Stateless horizontal scaling; any replica can issue/verify tokens without per-pod key distribution.
- **Trade-off:** Compromising one replica compromises the logical service identity until emergency key rotation occurs. Private-key custody and container hardening are therefore mandatory.

### 6.3 Private-Key Protection Rules

1. Never commit private keys to Git (keep `secrets/` and `*.pem` ignored and verify `git ls-files`).
2. Never bake private keys into Docker images or pass them in Docker build args or plain `appsettings.json`.
3. Provision private keys via Docker Secrets, Kubernetes Secrets, or a managed secret vault mounted read-only (`0400` / owned by app UID).
4. Restrict filesystem permissions so only the non-root application user (`USER $APP_UID` in `AIEngineNexus/Dockerfile`) can read the private key.
5. Never log private keys, tokens, or `Authorization` headers.
6. **Fail closed at startup:** Both services must eagerly load and validate **both** their own signing private key (`IServiceTokenIssuer`) and the peer's verification public key(s) during startup, refusing to boot if missing or malformed. (In standalone non-Nexus desktop/installer deployments, only disable STS via explicit configuration profile if Nexus is intentionally absent—never allow silent fallback in production server deployments.)

### 6.4 Cryptographic & JWT Parameters

- **Algorithm:** `RS256` (`SecurityAlgorithms.RsaSha256`), explicitly allow-listed in `TokenValidationParameters.ValidAlgorithms` (reject `none`, `HS256`, etc.).
- **Key Size:** **RSA-3072** (already provisioned in `secrets/`).
- **Token Lifetime:** **30 seconds** (`TokenLifetimeSeconds = 30`) with **10 seconds** clock skew (`ClockSkewSeconds = 10`). Long-running RAG jobs must never depend on the initial HTTP request token remaining valid across execution; Nexus mints a fresh short-lived token per callback/download request.

**Required JWT Header:**
- `alg`: `RS256`
- `kid`: Active key identifier (e.g., `aiengine-gateway-signing-key-01`)

**Required JWT Claims:**

| Claim | Value / Purpose |
| :--- | :--- |
| `iss` | Issuing logical service (`AIEngine.Gateway` or `AIEngine.Nexus`) |
| `aud` | Target receiving service (`AIEngine.Nexus` or `AIEngine.Gateway`) |
| `sub` | Logical service identity |
| `service_name` | Explicit logical service claim validated against expected peer |
| `iat`, `nbf`, `exp` | Issuance, not-before, and short expiration timestamps |
| `jti` | Unique per-token UUID for trace auditing (and optional Redis single-use replay prevention on non-idempotent state transitions) |
| `scope` | Space-delimited explicit operation scopes (RFC 8693 format) |

### 6.5 Strict Scope Enforcement & Multi-Key Rotation Readiness

Current baseline validation checks only `!string.IsNullOrWhiteSpace(scope)` and loads a single `PeerPublicKeyPath`. Before production sign-off, STS validation must support:

1. **Separated Inbound/Outbound Config:** Split `ServiceAuthentication` into `Signing` (this service's `Issuer`, `KeyId`, `PrivateKeyPath`, default scopes) and `TrustedPeers` (accepted callers + their `Audience` and key map) so adding another service later does not break single-pair `Issuer`/`Audience` assumptions.
2. **Explicit Endpoint Scope Policies:** Enforce `[Authorize(AuthenticationSchemes = ..., Policy = ...)]` per route rather than trusting any non-empty `scope` claim:
   - `nexus.jobs.dispatch` → `POST /internal/nexus/jobs`
   - `nexus.jobs.cancel` → `POST /internal/nexus/jobs/{id}/cancel`
   - `nexus.health.read` / `nexus.auth.ping` → internal diagnostics
   - `gateway.jobs.read` → `GET /internal/nexus/jobs/{id}`, `POST /internal/nexus/jobs/claim`
   - `gateway.documents.stream` → `GET /internal/nexus/jobs/{id}/document`
   - `gateway.callbacks.write` → `PATCH /internal/nexus/jobs/{id}/status`, `POST /internal/nexus/jobs/{id}/events`
3. **Multi-Key (`kid`) Verification for Zero-Downtime Rotation:** Configure verification with `PeerPublicKeys` (`Dictionary<string, string>` mapping `kid → PEM path`) resolved via `IssuerSigningKeyResolver` (with file-change reload or grace-period reload).
   - **Planned rotation:** Add new public key under `kid-02` to verifier → wait for rollout → switch signer to `kid-02` private key → wait `> 60s` (`exp + skew`) → remove `kid-01` public key.
   - **Emergency rotation:** Immediately remove compromised `kid` from verifier config across all replicas → deploy replacement key pair → audit `jti` logs and investigate affected hosts.

---

## 7. Separation from User Auth & Gateway Middleware Isolation

Service-to-service auth is **strictly isolated** from end-user authentication (`JwtServiceConfiguration` symmetric key):

| Dimension | End-User Auth | Service-to-Service Auth |
| :--- | :--- | :--- |
| Signing Key | Symmetric (`HMAC-SHA256`, Base64 secret) | Asymmetric (`RSA-3072`, `RS256`) |
| Default Scheme | `JwtBearerDefaults.AuthenticationScheme` | Explicit `[Authorize(AuthenticationSchemes = NexusScheme)]` / `[Authorize(AuthenticationSchemes = GatewayScheme)]` |
| Identity | Human user (`int UserId`, roles) | Logical service (`AIEngine.Gateway` / `AIEngine.Nexus`, scopes) |
| Ingress | Public NGINX → Gateway | Private Backend Network only |

### Mandatory Gateway Middleware Isolation for `/internal/*`

In Gateway's middleware pipeline (`MiddlewareExtensions.cs`), incoming `/internal/*` calls from Nexus **must not** accidentally run user-facing middleware logic:
1. **Never trigger `CurrentUserContextMiddleWare`** for `NexusScheme` requests (setting `CurrentUser.UserId = "AIEngine.Nexus"` breaks services expecting integer user IDs).
2. **Bypass `SpecificUserRateLimitingMiddleware` & public `ServerRateLimitingMiddleware`** for authenticated internal service paths (prevents lumping all Nexus replicas into a single user bucket, returning `400` if `ClaimTypes.NameIdentifier` is absent, or failing when `RemoteIpAddress` is unexpected), replacing them with dedicated internal concurrency/timeout protections.
3. **Bypass client `EncryptionMiddleware`** (`AIEngine-Encryption`) on internal service endpoints.
4. **Fix `OnMessageReceived` query-token extraction** in `JwtServiceConfiguration.cs` so query tokens apply strictly to SignalR/download user routes and never interact with `/internal/*`.

---

## 8. Internal Transport Security (TLS & mTLS)

1. **Resolve HTTP vs. HTTPS Consistency:** All Gateway ↔ Nexus communication should use **Private HTTPS** in production. Do not leave `ASPNETCORE_URLS=http://+:8080` alongside `app.UseHttpsRedirection()` (which causes redirect loops or strips `Authorization: Bearer` headers on redirect).
   - Configure Kestrel internal TLS listeners (e.g., port `8081` for internal HTTPS using an internal private CA / Step-CA cert) and bind internal HTTP clients to `https://ai-engine-nexus:8081` / `https://ai-engine-host:8081`.
   - If plain HTTP is ever used temporarily in local dev inside an isolated Docker bridge, disable `UseHttpsRedirection()` on internal endpoints explicitly in Development only—never silently mix them.
2. **mTLS (Defense in Depth):** Mutual TLS between Gateway and Nexus is strongly recommended so even an unauthorized container reaching the backend network cannot complete a TLS handshake with Nexus. mTLS complements—never replaces—application-level RSA JWT scope checks.
3. **Header Hygiene:** Strip or ignore client-supplied `X-User-Id`, `X-Internal-*`, and correlation/auth headers at NGINX. Gateway must treat `X-Correlation-ID` strictly as observability metadata.

---

## 9. Candidate Internal APIs (STS Contract)

All routes must enforce strict JWT scheme, issuer, audience, scope, and job/fencing validation.

### 9.1 Gateway → Nexus APIs

| Endpoint | Required Scope | Responsibility & Semantics |
| :--- | :--- | :--- |
| `POST /internal/nexus/jobs` | `nexus.jobs.dispatch` | Receives `{ jobId, fileId, attemptNumber, fileName, contentType, fileSize, contentSha256, documentVersion, correlationId }`. Validates JWT and payload, records/enqueues the job, and returns **`202 Accepted`** immediately (`{ jobId, attemptNumber, acceptedAt, status: "Accepted" }`). Idempotent on `(jobId, attemptNumber)`. |
| `POST /internal/nexus/jobs/{id}/cancel` | `nexus.jobs.cancel` | Marks an active/queued job as cancelled when a user deletes/trashes a file or cancels processing. *(Used as workers come online.)* |
| `POST /internal/nexus/vectors/delete` | `nexus.vectors.delete` | Instructs Nexus to purge Qdrant points for a permanently deleted/recycled `EngineFile`. *(Deferred RAG task.)* |
| `POST /internal/nexus/search` | `nexus.rag.search` | Queries Qdrant using Gateway-derived authorized `allowedFileIds` / `ownerUserId` filters. *(Deferred RAG task.)* |
| `GET /internal/service-auth/ping` | `nexus.auth.ping` | Verifies STS connectivity and Gateway token validation. |

### 9.2 Nexus → Gateway APIs

| Endpoint | Required Scope | Responsibility & Semantics |
| :--- | :--- | :--- |
| `GET /internal/nexus/jobs/{id}` | `gateway.jobs.read` | Retrieves authoritative job metadata (`fileId`, `attemptNumber`, `contentSha256`, `status`, `isCancelled`). |
| `GET /internal/nexus/jobs/{id}/document` | `gateway.documents.stream` | Streams authorized `EngineFile` bytes from Gateway Drive. Gateway verifies job exists, is not cancelled/recycled, and matches `attemptNumber` before streaming. Supports HTTP `Range` requests properly in both PostgreSQL and SQL Server. |
| `PATCH /internal/nexus/jobs/{id}/status` | `gateway.callbacks.write` | Reports authoritative status transition (`Processing`, `RetryPending`, `Succeeded`, `Failed`) with `eventId`, `attemptNumber` (fencing token), timestamp, and failure classification. |
| `POST /internal/nexus/jobs/{id}/events` | `gateway.callbacks.write` | Appends idempotent progress/heartbeat events (`eventId`, `attemptNumber`, `stage`, `percent`, `message`) to keep lease alive and emit SignalR progress updates. |
| `POST /internal/nexus/jobs/claim` *(if pull model enabled)* | `gateway.jobs.claim` | Atomically claims an eligible `Queued` / `RetryPending` job from Gateway's DB using provider-safe row locking (`UPDLOCK, READPAST` on SQL Server; `FOR UPDATE SKIP LOCKED` on PostgreSQL) and returns a new `attemptNumber` + `leaseExpiresAt`. |

---

## 10. Dispatch, Reliability, and Outbox Architecture

### 10.1 Reality Check on Existing `EngineQueue<T>`

The existing `EngineEventPublisher` / `EngineNotificationBus` / `EngineQueue<T>` / `EngineDispatcher` infrastructure in `AIEngineCore` is an **in-process `System.Threading.Channels.Channel<T>`** inside Gateway—it is **not** a distributed message broker, and Nexus cannot subscribe to it across containers. Additionally, `RestoreEngineNotifications` currently polls without DB row locks or status filtering across replicas.

Therefore, STS job delivery to Nexus must **not** depend on Nexus consuming `EngineQueue<T>`.

### 10.2 Selected Reliable Delivery Model: SQL Outbox + Fast Push with Lease/Pull Recovery

To keep the infrastructure lean (no new external broker required immediately) while supporting both **immediate recognition** on message send and **crash recovery** across replicas:

1. **Transactional Persistence (Dual-Write Prevention):**
   - When the user sends a message with attachments, Gateway commits `Message` + `FileContext` + `RagProcessingJob (Queued)` + `RagOutboxDispatch` inside **one database transaction**. A job can never exist without its dispatch intent.
2. **Immediate Push Attempt (Fast UX Path):**
   - Right after commit, Gateway calls `POST /internal/nexus/jobs` with a `GatewayServiceJwt`.
   - If Nexus returns `202 Accepted`, Gateway marks the outbox item dispatched, transitions `RagProcessingJob` to `AcceptedByNexus`, and pushes the SignalR indication (`"File recognized by Nexus"`) to the owning user.
3. **Outbox Retry / Recovery Worker (Failure Path):**
   - If Nexus is temporarily unreachable or restarting when the user hits Send, the `Send Message` API **still succeeds** (message is saved; job stays `Queued`).
   - A clustered Gateway background worker (Quartz clustered job across Gateway replicas, using DB row locks compatible with both SQL Server and PostgreSQL) retries pending outbox items with bounded exponential backoff + jitter until Nexus returns `202 Accepted` or max retries exhaust (`Failed` / `DeadLettered` + SignalR failure notice).
4. **Lease & Fencing Tokens (`AttemptNumber`) for Future Workers:**
   - Every dispatch/claim increments `AttemptNumber` and sets `LeaseExpiresAt`.
   - If a Nexus worker crashes or stalls past `LeaseExpiresAt`, Gateway marks the job `RetryPending` and issues `AttemptNumber + 1` to another replica.
   - Any late callback or document request carrying an outdated `AttemptNumber` is rejected (`409 Conflict`), preventing zombie workers from corrupting state.
5. **Redis Caution:** If Redis Streams is ever evaluated later as an external broker, Redis **must not** run with `--maxmemory-policy allkeys-lru` (current `docker-compose.yml` setting), because LRU eviction drops queue/session keys under memory pressure.

---

## 11. Document Storage, Streaming, and Workspace Rules

1. **Current DB Blob Reality:** `EngineDriveRepository` currently stores `FileContents` inside the relational DB (`NpgsqlLargeObjectManager` OIDs in PostgreSQL; `VARBINARY(MAX)` in SQL Server) and keeps a DB connection/transaction open while streaming bytes.
   - Fix `EngineDriveRepository.GetSqlServerStreamAsync` so range downloads actually apply `SUBSTRING(ContentData, @Start, @Length)` instead of ignoring `@Start`/`@Length`.
   - Enforce a configurable **`MaxRagDocumentBytes`** limit at job creation (Gateway) and during streaming download (Nexus) so huge files cannot exhaust DB connections or Nexus temporary disk.
   - Verify downloaded bytes against `ContentSha256` before extraction.
2. **Temporary Workspace Security (When Nexus Downloads Files in RAG Worker Phase):**
   - Unique isolated directory per `(jobId, attemptNumber)`.
   - Safe generated filenames (`{jobId}.bin`), strict path-traversal rejection, `read_only` root filesystem with size-bounded scratch volume/tmpfs.
   - Archive expansion / decompression-bomb limits, content-type + magic-byte validation, and parser hardening (disable XXE/macros/external network fetches in PDF/Office extractors).
   - Delete temporary directory in `finally` blocks after safe completion/failure, plus startup orphan-sweep for directories left by crashed containers.

---

## 12. Deferred Phase Preview: Nexus RAG Workers & Qdrant Idempotency

*(Implemented in the subsequent Nexus RAG Worker task; summarized here so STS contracts remain compatible.)*

1. **Deterministic Point IDs + Orphan-Chunk Cleanup:**
   - Derive deterministic UUIDv5 point IDs from `(engineFileId, documentVersion, chunkIndex)`.
   - **Never rely on Upsert alone across versions/re-chunks:** If v1 produced 100 chunks and v2 produces 80 chunks, upsert leaves chunks `80..99` orphaned. After confirming Qdrant `UpsertAsync(..., wait=true)` for `documentVersion = V`, delete stale points matching filter `engineFileId == F AND documentVersion != V`.
2. **Multi-Tenant ACL Enforcement on Search:**
   - Every Qdrant payload must store `engineFileId`, `ownerUserId`, and `documentVersion`, with payload indexes.
   - Gateway resolves authorized `allowedFileIds` (checking `FileAccessors`, `FileContext`, and `!IsRecyled`) and passes them as mandatory filters to Nexus `SearchAsync` (fix `EngineNexusDAO.SearchAsync` to enforce `VectorSearchRequest.Filters`). Nexus never derives permissions on its own.
3. **Recycle / Delete Sync:**
   - Trashing (`IsRecyled = true`) or permanently deleting an `EngineFile` or `Conversation` immediately excludes those `FileId`s from Gateway search filters, cancels active `RagProcessingJobs`, and triggers Qdrant point deletion.

---

## 13. Progress Reporting, SignalR, and Multi-Replica Consistency

### 13.1 SignalR Ownership & Security Rule

Gateway hosts all client-facing SignalR hubs (`NotificationHub`, `EngineStatusHub`) backed by Redis (`AddStackExchangeRedis` in `EngineBridge.cs`).

**Mandatory Security Rule:** Nexus **never** specifies who receives a SignalR notification. Nexus only sends `{ jobId, eventId, attemptNumber, status, progress, message }`. Gateway:
1. Authenticates `NexusServiceJwt` (`gateway.callbacks.write` scope).
2. Loads `RagProcessingJob` from SQL Server / PostgreSQL.
3. Validates `attemptNumber == job.AttemptNumber` and allowed state transition.
4. Deduplicates `eventId` in `RagProcessingJobEvents`.
5. Derives `CreatedByUserId` (and any authorized active viewers) from Gateway's DB.
6. Emits the SignalR event to the owning user's active connections (`Clients.User(userId)` / `RedisUserSessionManager`).

### 13.2 Multi-Replica Gateway Requirements

1. **SignalR Affinity:** With multiple Gateway replicas and Redis backplane, configure NGINX with sticky sessions (`ip_hash` or affinity cookie) on `/api/notificationHub` and `/api/engineStatusHub` (or enforce WebSockets with `skipNegotiation: true` in the Angular client) so HTTP `/negotiate` and WebSocket upgrade hit the same replica. Also add `[Authorize]` to `EngineStatusHub` if instance status should not be unauthenticated.
2. **ASP.NET Core Data Protection Keys:** Wire real `services.AddDataProtection().PersistKeysToDbContext<...>()` (or Redis) across Gateway replicas so Antiforgery cookies (`AddAntiforgery`) validate across replicas. *(Note: the existing `DataProtectionKeys` DB table stores custom RSA payload encryption keys, not ASP.NET Core Data Protection keys.)*
3. **Shared Configuration:** Multi-replica Gateway containers must either share `/var/lib/AIEngine/AIEngineConfig.json` on shared storage with consistent Data Protection keys or accept DB connection string / provider configuration via protected secret environment variables.

---

## 14. Observability, Monitoring, and Secret Hygiene

1. **End-to-End Correlation:** Propagate `X-Correlation-ID` and W3C `traceparent` from Prompt Space upload/message-send → Gateway outbox → Nexus `/internal/nexus/jobs` → Nexus callbacks → SignalR payload (`jobId`, `attemptNumber`, `eventId`, `fileId`).
2. **Never Log Sensitive Data:** Never log JWT bearer strings, RSA PEMs, DB connection strings, API keys, or extracted document text.
3. **Production Secret Hygiene:** Move plaintext credentials (`Jwt.Key`, `Smtp.Password`, external LLM keys) out of `AIEngineHost/appsettings.json` into secret mounts/vaults before production deployment.
4. **Core STS & Pipeline Metrics:**
   - STS auth failure rate (invalid signature, expired token, wrong `aud`/`iss`, missing scope).
   - Gateway → Nexus dispatch latency (`POST /internal/nexus/jobs` p95/p99) and `5xx`/timeout rate.
   - Pending outbox depth & oldest undispatched job age.
   - Stale `AttemptNumber` rejections (`409` fencing hits) & orphaned `RAGFile` cleanup counts.
   - SignalR callback-to-push latency and Redis backplane health.

---

## 15. Failure Scenarios and Recovery

| Failure Scenario | Expected System Behavior |
| :--- | :--- |
| **User attaches file in Prompt Space, then closes tab without sending** | `EngineFile` (`ItemType = RAGFile`) has no `FileContext` / `RagJob`; orphan cleanup job removes it after TTL and reclaims Drive quota. |
| **Nexus is temporarily down when user sends message** | Gateway commits `Message` + `FileContext` + `RagJob (Queued)` + Outbox row, returns chat send success (`Queued`), and notifies client `"Queued for Nexus"`. Outbox worker retries until Nexus returns `202 Accepted`, then SignalR updates client. |
| **Gateway crashes after saving `Message` before HTTP call to Nexus** | Because `RagOutboxDispatch` committed in the same DB transaction, another Gateway replica's outbox worker picks it up and dispatches to Nexus. |
| **Direct public request to `/Internal/nexus/...` or Nexus host port** | NGINX case-insensitive regex returns `404`; Nexus is only on internal `backend` network with no host ports; even if reached, Nexus rejects requests without valid `GatewayServiceJwt`. |
| **Nexus replica crashes after returning `202 Accepted` (future worker phase)** | Job lease expires (`LeaseExpiresAt`); Gateway transitions job to `RetryPending` with `AttemptNumber + 1`; another Nexus replica downloads original file from Gateway Drive and retries idempotently. |
| **Stalled Nexus replica wakes up late and sends callback** | Gateway rejects stale `AttemptNumber` with `409 Conflict`, protecting authoritative job state. |
| **Duplicate callback or duplicate dispatch delivery** | Gateway deduplicates callbacks via `(JobId, EventId)` and validates state transitions; Nexus deduplicates dispatch on `(JobId, AttemptNumber)`. |
| **Client disconnects from SignalR during handoff** | Client reconnects and fetches authoritative `RagProcessingJob` status via Gateway REST API. |
| **Gateway or Nexus private key compromised** | Remove compromised `kid` from peer verifier, revoke trust, deploy new RSA-3072 key pair, audit `jti` logs, and inspect affected host. |

---

## 16. Confirmed Decisions and Open Items

### 16.1 Confirmed Architectural Decisions

- Gateway is the sole public API; Nexus is strictly private and accessible only by Gateway.
- Prompt Space attachments pre-upload via `EngineDrive` (`EngineFile`, `ItemType = RAGFile`, `FileAccessors`), and bind to `Conversation` / `Message` / `Project` via `FileContext` upon Send.
- Gateway dispatches work to Nexus upon Send and relies on fast `202 Accepted` recognition + SignalR indication, leaving heavy extraction/chunking/embedding workers as a separate asynchronous task.
- Gateway owns relational data (`SQL Server` and `PostgreSQL`), `EngineDrive`, authoritative `RagProcessingJob` state, and SignalR client delivery.
- Two independent RSA-3072 key pairs authenticate Gateway ↔ Nexus; all replicas of one service share that service's key pair, with zero private-key sharing across services.
- Existing in-memory `EngineQueue<T>` is **not** used across service boundaries; Gateway ↔ Nexus uses authenticated internal HTTPS + SQL outbox/job tracking.

### 16.2 Open Decisions Requiring Team Finalization

| Area | Decision Required |
| :--- | :--- |
| **Internal TLS / mTLS** | Choose private CA internal TLS certs (and optional mTLS) on Kestrel port `8081` vs. overlay encryption, and eliminate HTTP/HTTPS redirection mismatch. |
| **`FileContext` Schema** | Finalize adding `ProjectId` (`Guid?`), optional `MessageId` (`long?`), FKs, and indexes (alongside the `ItemType` upload migration). |
| **Key Rotation Config** | Upgrade `ServiceAuthenticationOptions` from single `PeerPublicKeyPath` to `PeerPublicKeys` (`kid → path`) + separated `Signing` / `TrustedPeers`. |
| **`jti` Enforcement** | Decide between audit-only `jti` logging vs. Redis single-use `jti` replay cache on state-changing endpoints. |
| **Dispatch Trigger on Send** | Confirm whether `POST /internal/nexus/jobs` runs inline with short timeout (e.g., `2–3s`) immediately after DB commit with outbox fallback, or strictly async via background outbox worker (`<1s` latency). |
| **Orphan Attachment TTL** | Finalize retention period before unattached `RAGFile` uploads are purged. |
| **Drive Quota Policy** | Confirm whether `RAGFile` attachments count toward `EngineDriveMetering` limits and whether Drive UI shows a separate `"Chat/RAG Sources"` filter. |
| **RAG Worker & Qdrant Phase** | Finalize embedding provider topology, Qdrant collection schema, UUIDv5 + version-purge rules, and parser sandboxing in the dedicated Nexus RAG task. |

---

## 17. Recommended Phased Implementation Sequence

### Phase 1 — STS Identity, Secret Isolation & Middleware Hardening
- Split `./secrets` in `docker-compose.yml` into separate per-service mounts (`secrets/gateway`, `secrets/nexus`); fix Compose YAML structure and remove public Redis `6379` port binding.
- Upgrade `ServiceAuthenticationExtensions` to support `kid`-keyed `PeerPublicKeys`, explicit endpoint scope policies, and register `IServiceTokenIssuer` in `AIEngineNexus`.
- Enforce NGINX case-insensitive `/internal/` block (`~* ^/+internal(/|$)`), fix internal HTTP/HTTPS port alignment, and isolate Gateway `/internal/*` routes from user middlewares (`CurrentUserContextMiddleWare`, `SpecificUserRateLimitingMiddleware`, `EncryptionMiddleware`).
- **Exit Criterion:** Gateway ↔ Nexus `/internal/service-auth/ping` succeeds bidirectionally over private network; public access to Nexus or `/Internal/*` fails; neither container can read the other's private key.

### Phase 2 — Prompt Space → `EngineDrive` & `FileContext` Wiring
- Add `ItemType` (`RAGFile`) support to `UploadInitiateRequest`, `EngineFileUploadingSession`, and `FinalizeUploadAtomicAsync`.
- Update `FileContext` (`ProjectId`, optional `MessageId`, FKs/indexes), update `GetEngineFilesAsync` to filter `ItemType`, enforce `FileAccessors` + `FileContext` + `!IsRecyled` on reads, and add orphaned `RAGFile` TTL cleanup.
- **Exit Criterion:** Attaching a file in Prompt Space uploads cleanly to `EngineDrive` (`RAGFile`) without leaking into regular Drive folders, and sending a message binds `FileContext` atomically.

### Phase 3 — Gateway Job Ownership, Outbox & Nexus Recognition (`202 Accepted`)
- Create `RagProcessingJobs`, `RagProcessingJobEvents`, and `RagOutboxDispatches` tables (supporting both SQL Server and PostgreSQL).
- Implement `POST /internal/nexus/jobs` on Nexus (strict `GatewayServiceJwt` validation + `nexus.jobs.dispatch` scope + fast `202 Accepted` recognition response).
- Wire Gateway outbox + immediate push upon message send, and SignalR indication (`NotificationHub`) to the owning user when Nexus recognizes the attachment.
- **Exit Criterion:** Sending a message with a Prompt Space attachment triggers an authenticated Gateway → Nexus call, receives a verified `202 Accepted` from Nexus, persists state in Gateway DB, and displays the real-time Nexus recognition indicator on the client; Nexus downtime falls back cleanly to outbox retry.

### Phase 4 — Nexus Callback Endpoints & Document Streaming Contract
- Implement Gateway `/internal/nexus/jobs/{id}`, `/document` (fix SQL Server byte-range query), `/status`, and `/events` authenticated via `NexusServiceJwt` with `AttemptNumber` fencing and `EventId` deduplication.
- **Exit Criterion:** Nexus can authenticate back to Gateway, retrieve job metadata/document streams, and push status updates that trigger owner-verified SignalR updates.

### Phase 5 — Separate Task: Nexus RAG Workers & Qdrant Pipeline
- Implement Nexus background workers, sandboxed temporary per-job workspace, extraction/chunking/embedding, deterministic UUIDv5 Qdrant upserts + stale-version deletion, ACL-filtered search (`POST /internal/nexus/search`), and recycle/delete vector purge.
- **Exit Criterion:** End-to-end asynchronous RAG indexing, multi-replica crash recovery, and user-isolated retrieval pass load and failure-injection tests.

---

## 18. Team Demonstration Flow (Current STS Milestone)

1. **Network & Key Isolation:** Show `nginx` blocking `/internal/*` and `/Internal/*`, `ai-engine-nexus` unreachable from host/public ports, and separate private-key mounts per container.
2. **Bidirectional STS Auth:** Demonstrate Gateway → Nexus and Nexus → Gateway `/internal/service-auth/ping` with RSA-3072 JWTs, rejecting expired/wrong-audience/wrong-scope tokens.
3. **Prompt Space Attachment Pre-Upload:** Attach a document in Prompt Space and verify chunks finalize into `EngineFile` (`ItemType = RAGFile`) + `FileAccessors` before clicking Send.
4. **Message Send → Nexus Recognition → Client Indication:** Send the message, show `Message` + `FileContext` + `RagProcessingJob` created atomically, Gateway calling `POST /internal/nexus/jobs` with `GatewayServiceJwt`, Nexus validating and returning `202 Accepted`, and the Angular client receiving the SignalR recognition indicator.
5. **Transient Outbox Recovery:** Stop `ai-engine-nexus`, send a message with attachment, verify `Message` succeeds and job stays `Queued`, start `ai-engine-nexus`, and confirm outbox retry delivers the dispatch and updates the client via SignalR.

---

End of Document
