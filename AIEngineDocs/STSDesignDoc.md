AIEngine Gateway–Nexus Secure Service-to-Service Communication
1. Executive Summary
This document defines the proposed architecture for secure communication between two independent ASP.NET Core services:
AIEngine Gateway – The public-facing application API and central authority for user authentication, authorization, relational data, document storage, job ownership, and client notifications.
AIEngine Nexus – A private RAG processing service responsible for document extraction, chunking, embedding generation, and Qdrant vector database operations.
The primary objective is to establish secure, reliable, and horizontally scalable communication between these services.
AIEngine Gateway will be the only publicly accessible application service. AIEngine Nexus will operate inside private infrastructure and will not expose public endpoints.
The services will authenticate each other using independent RSA key pairs and short-lived service-to-service JWTs.
The architecture also ensures:
Gateway retains ownership of SQL Server and AIEngine Drive.
Nexus does not directly connect to Gateway's SQL Server.
Original documents remain in AIEngine Drive.
Nexus downloads temporary working copies for processing.
Qdrant is managed by Nexus.
Existing AIEngine Pub/Sub infrastructure is reused for retry-related processing.
Gateway remains responsible for job ownership and client-facing SignalR notifications.
Multiple Gateway and Nexus replicas can operate without depending on individual instance identities.
Important: This is an architecture baseline. Decisions that have not yet been finalized are explicitly identified in Section 17.

2. Architecture Goals
2.1 Primary Goals
Establish secure service-to-service authentication.
Support multiple Gateway and Nexus instances.
Prevent public access to Nexus.
Protect RSA private keys.
Maintain a clear ownership boundary between Gateway and Nexus.
Provide secure document access without sharing physical storage paths.
Support retry and recovery when processing fails.
Prevent duplicate processing and duplicate vector records.
Maintain reliable job status and progress reporting.
Support production deployment using Docker-based infrastructure.
2.2 Non-Goals
The following are outside the scope of this architecture:
Replacing existing end-user authentication.
Giving Nexus direct SQL Server access.
Making Redis the authoritative job database.
Exposing Qdrant publicly.
Exposing Nexus directly to end users.
Claiming exactly-once processing without verifying the underlying delivery guarantees.

3. High-Level Architecture
3.1 Logical Architecture Diagram
                         PUBLIC INTERNET
                                |
                                |
                         Client Applications
                                |
                                | HTTPS
                                |
                         NGINX / EDGE PROXY
                                |
                                |
                     AIENGINE GATEWAY API
                         (Public Service)
                                |
                +---------------+---------------+
                |               |               |
                |               |               |
           SQL SERVER      AIENGINE DRIVE      REDIS
                |                               |
                |                               |
          Job Ownership                    SignalR Backplane
          User Records                     Gateway Replicas
          Document Metadata
                |
                |
                | Private HTTPS
                | Gateway RSA JWT
                |
                v
          AIENGINE NEXUS
          (Private Service)
                |
        +-------+--------+
        |                |
        |                |
   RAG Processing     QDRANT
        |
        |
  Temporary Workspace
  Per-Job Local Storage
Nexus communicates with Gateway through authenticated internal APIs.
Gateway communicates with Nexus through the selected internal work-dispatch mechanism.
Nexus does not directly access Gateway's SQL Server or physical Drive storage.
3.2 Network Boundary
Only the intended Gateway public entry point should be exposed through NGINX.
The following services must remain private:
AIEngine Nexus
SQL Server
Redis
Qdrant
NGINX must block public access to internal Gateway endpoints such as /internal/*.
Docker Compose expose alone is not a security boundary. Network segmentation, firewall rules, and ingress restrictions are also required.

4. Service Responsibilities
4.1 AIEngine Gateway
Gateway is the central application authority.
Responsibilities:
Public API endpoints.
User authentication and authorization.
Existing SQL Server database.
AIEngine Drive and original document storage.
Job creation and ownership.
Job status and event persistence.
Internal APIs consumed by Nexus.
Document download authorization.
Client-facing SignalR communication.
Redis SignalR backplane integration.
Gateway remains the authoritative source for user identity and job ownership.
4.2 AIEngine Nexus
Nexus is the private RAG processing service.
Responsibilities:
Receive RAG processing work.
Retrieve authorized documents from Gateway.
Maintain temporary document copies.
Extract document content.
Perform text cleaning and chunking.
Generate embeddings.
Store vectors in Qdrant.
Report processing progress.
Report success or failure.
Participate in retry and recovery workflows.
Nexus must not:
Connect directly to Gateway SQL Server.
Access Gateway's physical Drive paths.
Decide which user owns a job.
Select SignalR recipients using untrusted user identifiers.
Depend on another Nexus replica's temporary filesystem.
4.3 Qdrant
Qdrant is the vector database owned and managed by Nexus.
It stores:
Document embeddings.
Chunk identifiers.
Relevant metadata.
Document references and version information.
Other payload fields required for vector retrieval.
Qdrant must remain private and accessible only to authorized application components.
4.4 Redis
Redis is used for the existing Gateway SignalR scale-out architecture and any explicitly approved transient messaging capabilities.
Redis must not become the only durable storage location for job state.

5. Service-to-Service Authentication
5.1 Authentication Strategy
We will use RSA asymmetric cryptography for service-to-service JWT signing and verification.
There will be two independent RSA key pairs.
Gateway RSA Key Pair

Key
Responsibility
Gateway Private Key
Signs Gateway-to-Nexus service JWTs
Gateway Public Key
Distributed to Nexus for signature verification

Nexus RSA Key Pair

Key
Responsibility
Nexus Private Key
Signs Nexus-to-Gateway service JWTs
Nexus Public Key
Distributed to Gateway for signature verification

Private keys must never be exchanged between services.
Only the corresponding public keys are distributed.
5.2 Authentication Flow: Gateway to Nexus
Gateway
   |
   | 1. Generate service JWT
   | 2. Sign using Gateway Private Key
   |
   v
Gateway Service Token
   |
   | HTTPS Authorization: Bearer <token>
   |
   v
Nexus
   |
   | 3. Verify signature using Gateway Public Key
   | 4. Validate issuer
   | 5. Validate audience
   | 6. Validate expiry
   | 7. Validate required claims and scope
   |
   v
Authorized Internal Request
Nexus accepts the request only if all configured validation requirements pass.
5.3 Authentication Flow: Nexus to Gateway
Nexus
   |
   | 1. Generate service JWT
   | 2. Sign using Nexus Private Key
   |
   v
Nexus Service Token
   |
   | HTTPS Authorization: Bearer <token>
   |
   v
Gateway Internal API
   |
   | 3. Verify signature using Nexus Public Key
   | 4. Validate issuer
   | 5. Validate audience
   | 6. Validate expiry
   | 7. Validate required claims and scope
   |
   v
Authorized Internal Request
Both directions use independent trust relationships.
5.4 Shared Key Pair Across Replicas
The selected replica strategy is to use one RSA key pair per logical service.
For example:
AIEngine Gateway
    |
    +---- Gateway Instance 1
    |
    +---- Gateway Instance 2
    |
    +---- Gateway Instance 3

All Gateway instances use the same Gateway RSA key pair.
Similarly:
AIEngine Nexus
    |
    +---- Nexus Instance 1
    |
    +---- Nexus Instance 2
    |
    +---- Nexus Instance 3

All Nexus instances use the same Nexus RSA key pair.
Why This Approach?
This simplifies horizontal scaling.
Any Gateway instance can generate a token that any Nexus instance can validate.
Likewise, any Nexus instance can generate a token that any Gateway instance can validate.
There is no need to maintain an individual service identity for every replica.
Security Trade-Off
The main disadvantage is the shared private-key exposure risk.
If an attacker compromises one replica and obtains its shared private key, the attacker may be able to impersonate the entire logical service.
Therefore, private-key protection is a critical production requirement.

6. RSA Private-Key Protection
Private-key protection must be implemented carefully.
6.1 Storage Requirements
Recommended options:
Docker Secrets.
Protected, read-only mounted secret files.
A managed secret manager or key vault.
HSM-backed signing where stronger key isolation is required.
For the initial Docker-based deployment, Docker Secrets or protected mounted files are suitable candidates.
6.2 Mandatory Security Rules
Never store private keys in Git.
Never commit private keys to source control.
Never bake private keys into Docker images.
Never place private keys in Docker build arguments.
Avoid ordinary environment variables for private-key material when protected secret mounts are available.
Restrict filesystem access.
Ensure only the required application process can read the private key.
Use read-only secret mounts where supported.
Protect secret backups.
Never log private-key contents.
Fail closed if the required private key is missing or invalid.
Docker Secrets backed by local files do not automatically encrypt those source files at rest on the host. Host-level protection remains necessary.
6.3 RSA Key Size
RSA-3072 is a recommended baseline for this design.
The exact cryptographic parameters must be finalized before implementation.
6.4 JWT Claims
The service JWT should use appropriate claims.

Claim
Purpose
iss
Identifies the issuing service
aud
Identifies the intended receiving service
sub
Identifies the logical service
iat
Token issuance time
nbf
Token validity start time
exp
Token expiration time
jti
Unique token identifier
scope
Authorized operations

The JWT header should contain:
alg – Approved signing algorithm.
kid – Key identifier.
RS256 is a candidate signing algorithm and should be explicitly allow-listed during validation.
6.5 Token Lifetime
Short-lived service JWTs are recommended.
A 30-second lifetime and 10-second clock tolerance were discussed as possible values, but they have not yet been formally finalized.
Long-running processing jobs must not depend on the original request token remaining valid for their entire processing duration.
Once a job is accepted, its durable authorization and ownership must be represented by Gateway-managed job state.
6.6 Key Rotation
Planned key rotation:
Generate a new RSA key pair.
Assign a new kid.
Distribute the new public key to the receiving service.
Configure verification to accept the old and new public keys.
Switch the signing service to the new private key.
Allow old tokens to expire.
Remove the old public key after the overlap period.
Emergency rotation:
Stop signing with the compromised key.
Remove or revoke trust in the compromised key.
Deploy replacement keys.
Investigate the affected host and replicas.
Review audit logs and token usage.
Restore service using the replacement trust configuration.

7. Separation from Existing User Authentication
The existing Gateway user authentication implementation uses SymmetricSecurityKey with a Base64-encoded secret.
That represents symmetric signing.
The new RSA service-to-service authentication must remain separate.

Area
User Authentication
Service Authentication
Purpose
Authenticate application users
Authenticate Gateway and Nexus
Key type
Existing symmetric key
RSA asymmetric key pairs
Token subject
User identity
Logical service identity
Authorization
User roles and permissions
Service scopes and operation permissions
Consumer
Client-facing APIs
Internal APIs

Do not reuse the existing user JWT secret for service-to-service authentication.
Do not grant Nexus the same authorization privileges as an authenticated end user.

8. Document Storage and Retrieval Architecture
8.1 Existing AIEngine Drive
AIEngine already has its own Drive functionality.
The original document uploaded by a user is stored through Gateway in AIEngine Drive.
That original file remains the durable source.
Nexus will not receive direct access to Gateway's physical storage path.
8.2 Document Processing Flow
Client
  |
  | Upload document
  v
AIEngine Gateway
  |
  | Store original document
  v
AIEngine Drive
  |
  | Create processing job
  v
Gateway SQL Server
  |
  | Dispatch job to Nexus
  v
AIEngine Nexus
  |
  | Request authorized document
  v
Gateway Internal File API
  |
  | Validate service identity and job
  | Stream authorized document
  v
Nexus Temporary Workspace
  |
  | Extract
  | Chunk
  | Generate embeddings
  | Store vectors
  v
Qdrant
  |
  | Processing completed
  v
Gateway
  |
  | Persist status
  | Notify user
  v
SignalR
8.3 Detailed Lifecycle
A user uploads a document through Gateway.
Gateway authenticates and authorizes the user.
Gateway stores the original document in AIEngine Drive.
Gateway creates a processing job in SQL Server.
Gateway dispatches the job to Nexus using the selected work-delivery mechanism.
Nexus authenticates with Gateway using its RSA-signed service JWT.
Nexus requests the document using the job reference.
Gateway validates the service identity and document/job relationship.
Gateway streams the document to Nexus.
Nexus saves it in a temporary per-job workspace.
Nexus performs extraction, chunking, and embedding generation.
Nexus writes vectors to Qdrant.
Nexus reports progress and final status to Gateway.
Gateway persists the authoritative status.
Gateway notifies the owning user through SignalR.
Nexus deletes its temporary copy when processing is safely complete.
The original document remains in AIEngine Drive.
8.4 Why Temporary Local Storage?
Temporary local storage avoids unnecessary permanent duplication of original documents.
It also makes retry processing straightforward.
For example:
Nexus Instance 1
    |
    | Download original from Gateway Drive
    |
    | Starts processing
    |
    X Crashes

Retry
    |
    v

Nexus Instance 2
    |
    | Download original again from Gateway Drive
    |
    | Process document
    |
    v

Qdrant
Nexus Instance 2 does not need access to Instance 1's temporary directory.
The original document is always retrieved from Gateway Drive.
8.5 Temporary Storage Security
The implementation must include:
A unique directory per job.
Safe generated filenames.
Path traversal protection.
Maximum file-size limits.
Content-type and file-signature validation.
Archive expansion limits.
Streaming for large files.
Restricted filesystem permissions.
Disk quotas.
Cleanup of completed and abandoned temporary files.
Recovery-aware cleanup so active or retryable jobs are not disrupted.
The temporary copy must never become the only recoverable copy of a document.

9. Database Ownership and Job Management
9.1 Database Ownership
The architecture uses one SQL Server database owned by Gateway.
Gateway owns:
User records.
Document metadata.
Job ownership.
Job status.
Job event records.
Other relational application data.
Nexus does not maintain a separate SQL database for this workflow and does not directly connect to Gateway SQL Server.
Nexus accesses the information it requires through authorized internal APIs.
9.2 Why Gateway Owns Job State
Gateway is responsible for the user-facing application.
Therefore, it must remain the authoritative source for:
Which user created a job.
Which document belongs to the job.
Whether the job is authorized.
The current durable job status.
Which user should receive notifications.
Nexus reports processing results, but Gateway decides whether those results represent valid state transitions.
9.3 Candidate Internal APIs
These are proposed API operations, not finalized route contracts.

Candidate API
Responsibility
POST /internal/nexus/jobs
Register or create a processing job
GET /internal/nexus/jobs/{id}
Retrieve authorized job metadata
GET /internal/nexus/jobs/{id}/document
Stream the authorized source document
PATCH /internal/nexus/jobs/{id}/status
Update job status
POST /internal/nexus/jobs/{id}/events
Append progress or processing events
POST /internal/nexus/jobs/claim
Claim an eligible job if a pull/lease model is selected

Every endpoint must validate:
Service identity.
Token audience.
Required scope.
Job existence.
Job state.
Document/job relationship.
Allowed operation.
These APIs must remain narrow application operations, not a generic SQL proxy.
9.4 Suggested Job State Model
A possible model:
Queued
  |
  v
Processing
  |
  +------------------+
  |                  |
  v                  v
Succeeded        RetryPending
                     |
                     v
                 Processing
                     |
                     v
                  Failed
The final state model must define:
Allowed transitions.
Retry limits.
Lease expiration, if applicable.
Cancellation behavior.
Terminal failure behavior.
Progress event structure.
Event retention.
Recovery from partial indexing.

10. Pub/Sub and Retry Architecture
10.1 Existing Pub/Sub Reuse
The existing AIEngine Pub/Sub implementation is the intended foundation for retry-related processing.
We will avoid introducing an additional broker solely for this workflow unless the existing system cannot meet the required reliability and operational guarantees.
However, the implementation must be inspected before relying on its exact delivery semantics.
10.2 Guarantees to Verify
The team must verify:
Whether messages are persisted.
When a message is acknowledged.
What happens if a consumer crashes.
Whether messages are redelivered.
Whether retries are automatic.
Whether retry delays use backoff.
Whether a maximum retry count exists.
Whether dead-letter handling exists.
Whether message ordering is guaranteed.
Whether multiple consumers can safely process the same job.
Until these guarantees are verified, consumers must be designed to tolerate duplicate delivery.
10.3 Delivery Model – Open Decision
Two possible approaches remain:
Option A: Pub/Sub Push or Consumer Model
Gateway
   |
   | Publish job
   v
Existing Pub/Sub
   |
   | Deliver message
   v
Nexus Worker
   |
   | Process job
   v
Qdrant
Option B: Gateway API Pull/Claim Model
Nexus Worker
   |
   | Request eligible job
   v
Gateway Internal API
   |
   | Atomically claim job
   v
Gateway SQL Server
   |
   | Return job details
   v
Nexus Worker
The team should select one primary work-ownership mechanism.
Avoid introducing multiple competing mechanisms for job claiming and locking without a clear reason.
10.4 Retry Requirements
Use a stable job ID.
Use stable message and event IDs.
Distinguish transient and permanent failures.
Apply bounded exponential backoff with jitter.
Define maximum retry attempts.
Provide visibility into exhausted retries.
Support controlled replay.
Re-download the original document from Gateway Drive on retry.
Ensure repeated processing is safe.
Ensure duplicate events do not cause invalid state transitions.
10.5 Transactional Outbox Consideration
A potential reliability issue exists when Gateway saves a job to SQL Server but fails to publish the corresponding message.
For example:
1. Gateway inserts job into SQL Server.
2. SQL transaction commits.
3. Gateway attempts Pub/Sub publication.
4. Publication fails.
The job exists, but Nexus may never receive it.
A transactional outbox or equivalent recovery mechanism should be evaluated.
The goal is to ensure that a committed job cannot be silently lost between database persistence and message publication.
10.6 Delivery Semantics
The target should be:
At-least-once delivery with idempotent processing.
Do not claim exactly-once processing unless it can be demonstrated across the actual broker, SQL Server, Nexus, and Qdrant behavior.

11. Qdrant Idempotency
Retrying a document-processing job must not create duplicate vector records.
Nexus must define deterministic point identity.
For example, a point identity may be based on:
Document ID.
Document version.
Chunk identity.
A retry should reproduce the same logical point identifiers and use Qdrant upsert behavior where appropriate.
The implementation must define:
Collection naming.
Vector dimensions.
Embedding model/version.
Payload schema.
Point ID generation.
Document versioning.
Re-index behavior.
Partial indexing cleanup.
Old vector deletion or replacement.
Gateway job status and Qdrant state must remain reconcilable.
A successful vector write alone does not prove that the Gateway job has completed successfully.

12. Progress Reporting and SignalR
12.1 Ownership
Gateway hosts client-facing SignalR.
Nexus does not directly notify public clients.
Instead, Nexus reports progress and completion through authenticated Gateway internal APIs or the selected event mechanism.
12.2 Callback Flow
Nexus Worker
    |
    | Nexus service JWT
    | Job ID + Event ID + Progress
    |
    v
Gateway Internal Callback API
    |
    | Validate Nexus identity
    |
    | Load job from SQL Server
    |
    | Derive owner from SQL record
    |
    | Validate state transition
    |
    | Deduplicate event ID
    |
    | Persist event and status
    |
    v
Gateway SignalR
    |
    v
Redis Backplane
    |
    v
Connected Client
12.3 Critical Security Rule
Nexus must not determine the SignalR recipient.
For example, Gateway must not blindly trust:
{
  "jobId": "some-job-id",
  "userId": "some-user-id",
  "status": "Completed"
}
The authoritative user association must be loaded from Gateway SQL Server.
The callback should identify the job and event, not choose the user who receives the notification.
Gateway must:
Authenticate Nexus.
Load the job.
Derive the owner from SQL.
Validate the event.
Persist the state transition.
Notify the correct SignalR group.
12.4 SignalR Reliability
SignalR is a notification mechanism, not the durable source of job state.
If a client disconnects, it should reconnect and retrieve the current job status from Gateway.
Redis provides the Gateway replica backplane.
The team must also verify whether the selected SignalR transport and load-balancer configuration require session affinity.

13. Network and Request Security
The following rules are mandatory architectural requirements:
Expose only intended Gateway public endpoints.
Do not expose Nexus publicly.
Block public access to /internal/*.
Keep SQL Server, Redis, and Qdrant private.
Use HTTPS for service-to-service communication.
Consider mTLS as additional defense in depth.
Validate service JWT scopes for every internal operation.
Strip or overwrite client-supplied internal headers.
Never trust X-User-Id as authenticated identity.
Never trust arbitrary X-Internal-* headers.
Treat correlation IDs and trace context as observability metadata, not authorization.
Apply request size limits and timeouts.
Apply appropriate concurrency and rate limits.
Protect document streaming endpoints against unauthorized access.
mTLS may provide an additional transport-level identity check, but it does not replace application-level JWT authorization.

14. Multi-Replica Deployment Architecture
14.1 Gateway Replicas
Every Gateway replica must:
Use the same logical Gateway RSA private key.
Verify Nexus tokens using the Nexus public key.
Access the authoritative SQL Server database.
Access AIEngine Drive through the approved storage mechanism.
Share ASP.NET Core Data Protection keys where required for cookie/antiforgery features.
Use the Redis SignalR backplane.
Support internal job and callback operations.
14.2 Nexus Replicas
Every Nexus replica must:
Use the same logical Nexus RSA private key.
Verify Gateway tokens using the Gateway public key.
Access Qdrant through private networking.
Retrieve documents from Gateway through authenticated APIs.
Use independent temporary workspaces.
Support safe duplicate delivery and retries.
14.3 Deployment Overview
                  NGINX / EDGE
                       |
             +---------+---------+
             |                   |
          Gateway 1           Gateway 2
             |                   |
             +---------+---------+
                       |
                 SQL Server
                       |
                    Redis
                       |
               Private Networks
                       |
             +---------+---------+
             |                   |
          Nexus 1             Nexus 2
             |                   |
             +---------+---------+
                       |
                    Qdrant
All private services must have controlled network access.
The exact Docker network and container topology will be defined during deployment design.

15. Observability and Monitoring
The architecture should support end-to-end tracing across:
Gateway API requests.
Job creation.
Pub/Sub publication and delivery.
Nexus processing.
Gateway document downloads.
Qdrant operations.
Progress callbacks.
SignalR notifications.
Recommended metadata:
Job ID.
Event ID.
Correlation ID.
Trace ID.
Service identity.
Processing attempt.
State transition.
Processing duration.
Failure classification.
Sensitive information must never be logged:
JWT values.
RSA private keys.
Passwords.
Document contents.
Unnecessary personal information.
Metrics to Monitor

Metric
Purpose
Queue depth
Detect growing backlog
Oldest queued job age
Detect delayed processing
Processing duration
Measure RAG performance
Retry count
Detect instability
Failed job count
Track failures
Qdrant write failures
Monitor vector persistence
Temporary disk usage
Prevent storage exhaustion
Callback failures
Detect communication issues
Expired leases
Detect abandoned work
Orphaned temporary files
Detect cleanup failures

Operational runbooks should cover SQL Server, Redis, Qdrant, Pub/Sub, and RSA key incidents.

16. Failure Scenarios and Recovery

Failure Scenario
Expected Behavior
Nexus instance crashes during document download
Another replica retrieves the original from Gateway Drive.
Nexus crashes during embedding generation
Job is retried according to the delivery policy; processing must be idempotent.
Gateway document API is temporarily unavailable
Nexus reports a transient failure and retries within configured limits.
SQL Server becomes unavailable
Gateway must not claim that unpersisted state changes succeeded.
Qdrant becomes unavailable
Processing remains incomplete until required vector writes are confirmed.
Pub/Sub delivers the same message twice
Duplicate processing is safely handled using stable IDs and idempotent operations.
Nexus sends a callback twice
Gateway deduplicates using event identity and validates state transitions.
Client disconnects from SignalR
Client reconnects and queries the durable job status.
Gateway private key is compromised
Revoke trust, replace the key pair, and investigate all affected replicas.
Nexus private key is compromised
Revoke trust, replace the key pair, and investigate all affected replicas.
Nexus temporary storage is lost
Original documents remain available in Gateway Drive for retry.


17. Confirmed Decisions and Open Items
17.1 Confirmed Architectural Decisions
The following points were agreed during the architecture discussion:
Gateway is the public-facing API.
Nexus is a private RAG processing service.
Gateway owns SQL Server.
Gateway owns AIEngine Drive and original document storage.
Nexus does not directly access Gateway SQL Server.
Nexus owns RAG processing and Qdrant operations.
Two independent RSA key pairs are used for service-to-service authentication.
All replicas of one logical service share that service's RSA key pair.
Private-key protection is a critical security requirement.
Gateway retains the original uploaded document.
Nexus downloads a temporary local working copy.
Nexus removes its temporary copy after safe processing.
Existing AIEngine Pub/Sub is the intended foundation for retry-related processing.
Gateway owns authoritative job state and user ownership.
Gateway derives SignalR recipients from its SQL records.
Nexus reports progress and completion to Gateway rather than directly notifying clients.
17.2 Open Decisions Requiring Team Review

Area
Decision Required
RSA algorithm
Finalize RS256 or another approved RSA signing algorithm.
RSA key size
Finalize RSA-3072 or another approved baseline.
JWT lifetime
Finalize service token expiration and clock tolerance.
JWT claims
Finalize issuer, audience, subject, and scope contracts.
Key storage
Choose Docker Secrets, external secret manager, or HSM-backed signing.
Key rotation
Define ownership, frequency, and emergency revocation process.
Internal TLS
Decide whether mTLS is required.
Dispatch model
Select Pub/Sub push/consumer or Gateway API pull/claim as primary.
Pub/Sub guarantees
Verify persistence, acknowledgement, retries, ordering, and dead-letter behavior.
Transactional outbox
Decide whether an outbox or equivalent mechanism is required.
Job states
Finalize states, transitions, retries, cancellation, and lease behavior.
Internal APIs
Finalize routes, DTOs, scopes, and response contracts.
File policies
Finalize size limits, scanning, TTL, and cleanup behavior.
Qdrant
Finalize collection and deterministic point-ID strategy.
SignalR
Verify Redis backplane and load-balancer affinity requirements.
Operations
Finalize alert thresholds, backup strategy, and recovery runbooks.


18. Recommended Implementation Sequence
Implementation should proceed in controlled phases.
Phase 1 – Service Identity
Generate Gateway and Nexus RSA key pairs.
Securely provision private keys.
Distribute corresponding public keys.
Implement service JWT issuance.
Implement service JWT validation.
Separate service authentication from user authentication.
Test invalid signatures, wrong audience, expired tokens, missing scopes, and key rotation.
Exit criterion: Gateway and Nexus can authenticate each other using the agreed trust model.
Phase 2 – Network Isolation
Configure private Docker networks.
Expose only Gateway through NGINX.
Block public /internal/* access.
Keep Nexus, SQL Server, Redis, and Qdrant private.
Test connectivity from both authorized and unauthorized network locations.
Exit criterion: Nexus cannot be reached through public ingress.
Phase 3 – Gateway Job Ownership
Define job entities and persistence.
Implement job registration.
Implement status transitions.
Implement internal job metadata APIs.
Implement idempotent event persistence.
Exit criterion: Gateway is the authoritative source of job state and ownership.
Phase 4 – Secure Document Retrieval
Implement job-scoped document download.
Authenticate Nexus requests.
Validate document/job association.
Stream files safely.
Implement temporary workspace creation.
Add size limits and cleanup policies.
Exit criterion: Nexus can retrieve only authorized source documents.
Phase 5 – RAG Processing and Qdrant
Implement extraction.
Implement chunking.
Implement embedding generation.
Define collection and payload structure.
Define deterministic point identifiers.
Implement safe upsert and re-index behavior.
Exit criterion: Reprocessing a document does not create inconsistent or duplicate vector records.
Phase 6 – Pub/Sub and Retry
Inspect the existing Pub/Sub implementation.
Verify delivery and retry guarantees.
Integrate Nexus workers.
Add bounded retry policies.
Implement outbox or equivalent if required.
Test worker crashes and duplicate deliveries.
Exit criterion: Jobs remain recoverable across service failures and replica changes.
Phase 7 – Callback and SignalR
Implement authenticated Nexus callbacks.
Validate job ownership through SQL.
Persist progress and completion.
Notify the correct SignalR group.
Test client reconnection and status retrieval.
Exit criterion: Clients receive reliable status updates without Nexus controlling user identity.
Phase 8 – Production Hardening
Implement monitoring and distributed tracing.
Conduct load tests.
Conduct failure-injection tests.
Test key rotation and emergency revocation.
Test Qdrant backup and restore.
Test SQL recovery.
Review network isolation.
Complete security review and operational runbooks.
Exit criterion: The system meets the agreed production security, reliability, and recovery requirements.

19. Team Demonstration Flow
The following sequence can be used during the architecture demonstration.
Demonstration 1 – Network Boundary
Show that:
Gateway is publicly accessible.
Nexus has no public ingress.
Public /internal/* requests are blocked.
Demonstration 2 – RSA Authentication
Explain:
Gateway has its own RSA key pair.
Nexus has its own RSA key pair.
Private keys are never exchanged.
Public keys are distributed to the opposite service.
Replicas share the key pair of their logical service.
Demonstration 3 – Document Upload
Upload a document through Gateway.
Show the original document in AIEngine Drive.
Show the corresponding job record in Gateway SQL Server.
Demonstration 4 – Nexus Processing
Show Nexus receiving the processing job.
Show Nexus authenticating to Gateway.
Show the authorized document download.
Show the temporary workspace.
Show extraction, chunking, and embedding generation.
Show vector insertion/upsert in Qdrant.
Demonstration 5 – Progress Notification
Show Nexus reporting progress.
Show Gateway validating the Nexus identity.
Show Gateway loading job ownership from SQL.
Show Gateway sending the SignalR notification.
Demonstration 6 – Failure Recovery
Start processing on Nexus Instance 1.
Simulate a worker interruption.
Allow the retry mechanism to deliver the job to another worker.
Show the new worker retrieving the original from Gateway Drive.
Show idempotent processing and final job completion.
Demonstration 7 – Client Reconnection
Disconnect the client from SignalR and reconnect.
Show that the client can retrieve the latest durable job status from Gateway.

20. Final Architecture Position
The selected architecture establishes a clear separation of responsibility between AIEngine Gateway and AIEngine Nexus.
Gateway remains the central application authority and owns:
User identity.
Authorization.
SQL Server.
AIEngine Drive.
Job ownership.
Durable job status.
Client-facing SignalR.
Nexus remains a private processing service and owns:
RAG orchestration.
Document extraction.
Chunking.
Embedding generation.
Qdrant vector storage.
Processing progress and completion reporting.
Independent RSA key pairs provide service-to-service authentication, while sharing one key pair per logical service simplifies horizontal scaling.
The security of this approach depends heavily on private-key custody, strict token validation, network isolation, and correct authorization of every internal operation.
The reliability of the processing workflow depends on durable Gateway job state, recoverable original documents, verified Pub/Sub behavior, idempotent processing, and deterministic Qdrant writes.
The central architectural principle is:
Gateway owns the application and its authoritative data. Nexus owns RAG processing and vector storage. Communication between them is authenticated, authorized, private, observable, and recoverable.
Before production approval, the team must close the open decisions in Section 17, especially RSA/JWT parameters, private-key management, dispatch and outbox behavior, and the actual guarantees of the existing Pub/Sub implementation.

End of Document

