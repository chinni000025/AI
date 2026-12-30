# AIEngine Gateway-Nexus Secure Service-to-Service Communication

## Purpose

This document explains how Gateway and Nexus trust each other, which changes remain for production security, and how to test the complete flow.

The request flow is:

```text
Caller creates a short-lived JWT
  -> signs it with its private RSA key
  -> sends it over HTTPS
  -> receiver verifies it with caller's public RSA key
  -> receiver validates issuer, audience, kid, lifetime, subject, and scope
  -> receiver accepts or rejects the operation
```

## Current Repository Status (checked 2026-12-30)

Implemented:

- Independent Gateway and Nexus RSA key pairs.
- Separate service JWT schemes from user HMAC authentication.
- RS256, issuer, audience, subject, `kid`, expiry, and non-empty scope validation.
- Explicit ping policies for the two ping endpoints.
- Startup RSA key loading.
- Gateway and Nexus ping controllers.
- Local/deployed PEM path handling.
- Gateway and Nexus builds passing.

Not implemented yet in the repository:

1. Attach JWTs to real outgoing HTTP calls.
2. Use internal HTTPS.
3. Add Docker edge/backend network isolation.
4. Add NGINX blocking for `/internal/*`.
5. Split private-key mounts per service.
6. Add endpoint-specific scopes to every internal API.
7. Add multi-key rotation.
8. Run valid and invalid token integration tests.

This distinction matters for a demo: the RSA authentication foundation and protected ping endpoints exist. The complete production network and transport design in this guide is still a plan until the remaining changes are applied and tested. A successful build alone does not prove secure communication end to end.

## 1. Authentication and Authorization

Authentication asks: **which logical service is calling?**

Valid identities are:

```text
AIEngine.Gateway
AIEngine.Nexus
```

Authorization asks: **is this service allowed to perform this operation?**

Authorization comes from `scope`, for example:

```text
nexus.jobs.dispatch
gateway.callbacks.write
gateway.documents.stream
nexus.auth.ping
```

Gateway's private key signs Gateway tokens. Nexus receives only Gateway's public key. Nexus's private key signs Nexus tokens. Gateway receives only Nexus's public key.

Never share private keys and never give Nexus the existing user JWT secret.

## 2. JWT Contract

```json
{
  "iss": "AIEngine.Gateway",
  "aud": "AIEngine.Nexus",
  "sub": "AIEngine.Gateway",
  "service_name": "AIEngine.Gateway",
  "scope": "nexus.jobs.dispatch",
  "jti": "unique-token-id",
  "iat": 1767000000,
  "nbf": 1767000000,
  "exp": 1767000030
}
```

Header:

```json
{
  "alg": "RS256",
  "kid": "aiengine-gateway-signing-key-01"
}
```

The receiver rejects wrong algorithm, unknown `kid`, wrong issuer, wrong audience, wrong subject, expired token, not-yet-valid token, or missing endpoint scope.

## 3. Add Outgoing JWT HTTP Clients

The current controllers validate inbound tokens. Real communication also needs outbound clients that add a fresh token automatically.

Create `AIEngineConnectivity/Services/ServiceTokenDelegatingHandler.cs`:

```csharp
using System.Net.Http.Headers;

namespace AIEngineConnectivity.Services;

public sealed class ServiceTokenDelegatingHandler : DelegatingHandler
{
    private readonly IServiceTokenIssuer _issuer;
    private readonly string _scope;

    public ServiceTokenDelegatingHandler(
        IServiceTokenIssuer issuer,
        string scope)
    {
        _issuer = issuer;
        _scope = scope;
    }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var token = _issuer.CreateToken([_scope]);

        request.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", token);

        return base.SendAsync(request, cancellationToken);
    }
}
```

Use `IHttpClientFactory`, never raw `new HttpClient()` for internal calls.

Gateway-to-Nexus registration:

```csharp
services.AddHttpClient("NexusInternal", client =>
{
    client.BaseAddress = new Uri(
        config["Nexus:InternalBaseUrl"]!);
    client.Timeout = TimeSpan.FromSeconds(5);
})
.AddHttpMessageHandler(sp => new ServiceTokenDelegatingHandler(
    sp.GetRequiredService<IServiceTokenIssuer>(),
    ServiceAuthenticationDefaults.NexusAuthPingScope));
```

Use that client for the Nexus ping endpoint. Register a separate client for dispatch so the token carries only the permission required for that operation:

```csharp
services.AddHttpClient("NexusJobs", client =>
{
    client.BaseAddress = new Uri(config["Nexus:InternalBaseUrl"]!);
    client.Timeout = TimeSpan.FromSeconds(5);
})
.AddHttpMessageHandler(sp => new ServiceTokenDelegatingHandler(
    sp.GetRequiredService<IServiceTokenIssuer>(),
    ServiceAuthenticationDefaults.NexusDispatchScope));
```

Nexus-to-Gateway registration is equivalent:

```csharp
builder.Services.AddHttpClient("GatewayInternal", client =>
{
    client.BaseAddress = new Uri(
        builder.Configuration["Gateway:InternalBaseUrl"]!);
    client.Timeout = TimeSpan.FromSeconds(5);
})
.AddHttpMessageHandler(sp => new ServiceTokenDelegatingHandler(
    sp.GetRequiredService<IServiceTokenIssuer>(),
    ServiceAuthenticationDefaults.GatewayAuthPingScope));
```

Use this client for the Gateway ping endpoint. Register a separate callback client with the callback scope:

```csharp
builder.Services.AddHttpClient("GatewayCallbacks", client =>
{
    client.BaseAddress = new Uri(
        builder.Configuration["Gateway:InternalBaseUrl"]!);
    client.Timeout = TimeSpan.FromSeconds(5);
})
.AddHttpMessageHandler(sp => new ServiceTokenDelegatingHandler(
    sp.GetRequiredService<IServiceTokenIssuer>(),
    ServiceAuthenticationDefaults.GatewayCallbackScope));
```

## 4. Internal URLs

Gateway configuration:

```json
"Nexus": {
  "InternalBaseUrl": "https://ai-engine-nexus:8081"
}
```

Nexus configuration:

```json
"Gateway": {
  "InternalBaseUrl": "https://ai-engine-host:8081"
}
```

Inside Docker, `localhost` means the current container. Use the Docker service name instead.

## 5. Internal HTTPS

JWT proves application identity. HTTPS encrypts the transport. Configure a private Kestrel HTTPS listener on `8081`:

```json
"Kestrel": {
  "Endpoints": {
    "InternalHttps": {
      "Url": "https://+:8081",
      "Certificate": {
        "Path": "/run/secrets/service-server.pfx"
      }
    }
  }
}
```

The `${SERVICE_CERT_PASSWORD}` style interpolation is not automatically expanded inside ordinary .NET JSON configuration. Provide the password with the environment configuration key `Kestrel__Endpoints__InternalHttps__Certificate__Password` or a secret provider. The peer certificate must chain to a CA trusted by the caller, and its SAN must match the DNS name in the URL.

Gateway and Nexus need separate certificates. Use a private CA or internal certificate authority. Never use:

```csharp
handler.ServerCertificateCustomValidationCallback =
    (_, _, _, _) => true;
```

That disables server identity validation. mTLS is recommended later as defense in depth, but it does not replace JWT validation.

## 6. Docker Network Isolation

Target topology:

```text
Internet -> NGINX -> Gateway public listener
                       |
                       +-- private backend network -- Nexus
                                                    Redis
                                                    Qdrant
                                                    Database
```

Compose networks:

```yaml
networks:
  edge:
    driver: bridge

  backend:
    driver: bridge
    internal: true
```

NGINX joins `edge`. Gateway joins `edge` and `backend`. Nexus, Redis, Qdrant, and databases join only `backend`.

Only NGINX publishes host ports:

```yaml
ports:
  - "80:80"
  - "443:443"
```

Do not publish Gateway, Nexus, Redis, Qdrant, or database ports. `expose` is metadata, not a firewall.

## 7. NGINX Public Blocking

Use this case-insensitive rule:

```nginx
location ~* ^/+internal(/|$) {
    return 404;
}
```

It blocks `/internal/...`, `/Internal/...`, and repeated-slash variants. NGINX must never proxy public requests to Nexus.

Normal public forwarding:

```nginx
location / {
    proxy_pass http://ai-engine-host:8080;
    proxy_set_header Host $host;
    proxy_set_header X-Real-IP $remote_addr;
    proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
    proxy_set_header X-Forwarded-Proto $scheme;
}
```

That snippet is an HTTP proxy example only. A production Compose file publishing `443:443` must also configure a TLS server block with `listen 443 ssl`, a certificate, a private key, and the internal-route deny rule before forwarding other paths. Port 80 should redirect to HTTPS. The NGINX public certificate is distinct from Gateway and Nexus internal certificates.

## 8. Secret Isolation

Gateway receives its private key, Nexus public key, and Gateway TLS certificate. Nexus receives its private key, Gateway public key, and Nexus TLS certificate.

Mount each service's secrets read-only:

```yaml
ai-engine-host:
  volumes:
    - ./secrets/gateway:/run/secrets:ro
```

```yaml
ai-engine-nexus:
  volumes:
    - ./secrets/nexus:/run/secrets:ro
```

Gateway must not contain `nexus-private.pem`. Nexus must not contain `gateway-private.pem`. Never commit private keys or bake them into images.

## 9. Endpoint Scopes

| Endpoint | Caller | Required scope |
|---|---|---|
| Nexus ping | Gateway | `nexus.auth.ping` |
| Gateway ping | Nexus | `gateway.auth.ping` |
| `POST /internal/nexus/jobs` | Gateway | `nexus.jobs.dispatch` |
| `POST /internal/nexus/jobs/{id}/cancel` | Gateway | `nexus.jobs.cancel` |
| `GET /internal/nexus/jobs/{id}/document` | Nexus | `gateway.documents.stream` |
| `PATCH /internal/nexus/jobs/{id}/status` | Nexus | `gateway.callbacks.write` |
| `POST /internal/nexus/jobs/{id}/events` | Nexus | `gateway.callbacks.write` |

Every new internal endpoint needs its own explicit policy. Do not rely only on authentication.

## 10. Middleware Isolation

Internal requests must run service authentication and authorization but skip user-only behavior:

- Skip user rate limiting.
- Skip `CurrentUserContextMiddleWare`.
- Skip browser encryption middleware.
- Never trust `X-User-Id` or `X-Internal-*` headers.
- Treat correlation IDs only as tracing metadata.

The current `UseWhen` split implements this boundary. Review every new middleware before applying it globally.

## 11. Key Rotation

The current implementation has one active `kid`. Production should trust old and new public keys during rotation:

```json
"TrustedPeers": {
  "AIEngine.Gateway": {
    "Keys": {
      "gateway-key-01": "/run/secrets/gateway-public-01.pem",
      "gateway-key-02": "/run/secrets/gateway-public-02.pem"
    }
  }
}
```

Rotation sequence:

1. Generate the new key pair.
2. Add the new public key to receivers.
3. Deploy receivers with both keys.
4. Switch the signer to the new private key and `kid`.
5. Wait longer than token lifetime plus clock skew.
6. Remove the old public key.

## 12. Testing

Build both services:

```powershell
dotnet build AIEngineHost/AIEngineHost.csproj
dotnet build AIEngineNexus/AIEngineNexus.csproj
```

No-token request:

```powershell
Invoke-WebRequest http://localhost:5099/internal/service-auth/ping
```

Expected: `401 Unauthorized`.

Negative tests:

| Test | Expected |
|---|---|
| Wrong signature | 401 |
| `HS256` or `none` | 401 |
| Wrong issuer | 401 |
| Wrong audience | 401 |
| Unknown `kid` | 401 |
| Expired token | 401 |
| Wrong scope | 403 |
| Public `/internal/...` through NGINX | 404 |
| Direct Nexus host-port request | Not reachable |

Positive tests:

1. Gateway creates a token with `nexus.auth.ping` and calls Nexus.
2. Nexus returns an authenticated `AIEngine.Gateway` identity.
3. Nexus creates a token with `gateway.auth.ping` and calls Gateway.
4. Gateway returns an authenticated `AIEngine.Nexus` identity.

## 13. Five-Layer Memory Model

```text
1. Network boundary
   Can the caller reach the service?

2. TLS
   Is the transport encrypted and the server verified?

3. Signature
   Did the expected service sign the token?

4. Identity validation
   Are issuer, audience, subject, kid, and lifetime correct?

5. Permission
   Does the token contain the required scope?
```

These controls are separate. A private network does not replace authorization. A valid JWT does not encrypt traffic. HTTPS does not grant permission.

The rule to remember is:

> Reachability, encryption, identity, and permission are separate controls. Secure service-to-service communication requires all of them.

## 14. Production Checklist

- [ ] Outgoing clients attach fresh short-lived service JWTs.
- [ ] Internal calls use HTTPS.
- [ ] Certificate validation is enabled.
- [ ] NGINX blocks `/internal/*` case-insensitively.
- [ ] Only NGINX publishes host ports.
- [ ] Nexus, Redis, Qdrant, and databases are private.
- [ ] Private keys are mounted only in their owning service.
- [ ] Every internal route has an explicit scope policy.
- [ ] Gateway-to-Nexus valid ping succeeds.
- [ ] Nexus-to-Gateway valid ping succeeds.
- [ ] Invalid signature, audience, algorithm, `kid`, expiry, and scope tests fail.
- [ ] Key rotation has been tested.

## 15. Learn the End-to-End Flow

This section is a teaching guide for understanding and presenting the enhancement. Follow one request all the way through the system. The request used below is Gateway asking Nexus to accept a RAG job. The same identity flow is used for the ping endpoint.

### 18.1 The system before the request

Before any HTTP call happens, both applications start and prepare their trust configuration.

```text
AIEngineHost / Gateway                          AIEngineNexus
----------------------                          -------------
Gateway private RSA key                         Nexus private RSA key
Nexus public RSA key                            Gateway public RSA key
GatewayServiceJwt validator                     GatewayServiceJwt validator
NexusServiceJwt validator                       NexusServiceJwt validator
IServiceTokenIssuer                             IServiceTokenIssuer
```

The names above describe key ownership and purpose:

- Gateway signs outgoing Gateway tokens with the Gateway private key.
- Nexus verifies Gateway tokens with the Gateway public key.
- Nexus signs outgoing Nexus tokens with the Nexus private key.
- Gateway verifies Nexus tokens with the Nexus public key.

Each process loads its own private key and the peer's public key during startup. This catches missing or malformed key files before the service begins accepting traffic.

The public keys can be copied to the other service. Private keys cannot. Possession of a private key allows its holder to create tokens that appear to come from that service.

### 18.2 The complete Gateway-to-Nexus request sequence

```mermaid
sequenceDiagram
    participant Caller as Gateway application code
    participant Issuer as Gateway IServiceTokenIssuer
    participant Handler as Gateway HTTP handler
    participant Network as Private network + TLS
    participant Auth as Nexus JWT authentication
    participant Policy as Nexus scope policy
    participant API as Nexus internal endpoint

    Caller->>Issuer: CreateToken(nexus.jobs.dispatch)
    Issuer-->>Caller: Signed short-lived JWT
    Caller->>Handler: Send request to Nexus
    Handler->>Handler: Set Authorization: Bearer token
    Handler->>Network: HTTPS request
    Network->>Auth: Decrypted HTTP request + bearer token
    Auth->>Auth: Check signature, RS256, kid, iss, aud, sub, exp, nbf
    Auth->>Policy: Authenticated Gateway principal
    Policy->>Policy: Check required scope
    Policy->>API: Authorized request
    API-->>Caller: Response over HTTPS
```

The execution details are:

1. Gateway application code asks its registered `IHttpClientFactory` client to send a request to Nexus.
2. The client's `DelegatingHandler` runs before the network request.
3. The handler calls `IServiceTokenIssuer.CreateToken()` with the operation's exact scope, such as `nexus.jobs.dispatch`.
4. The issuer creates claims for Gateway identity, a unique `jti`, the requested scopes, issuer, audience, not-before time, and expiration.
5. The signing credentials use RS256 and Gateway's private RSA key. The JWT header includes the configured `kid`.
6. The handler places the token in `Authorization: Bearer <token>`. It must not put tokens in query strings or logs.
7. The HTTP client sends the request to Nexus using its private service DNS name and HTTPS port.
8. TLS validates the Nexus server certificate and encrypts the HTTP request in transit.
9. Nexus's JWT bearer handler reads the Authorization header and selects the `GatewayServiceJwt` authentication scheme required by the endpoint.
10. Nexus finds the public key corresponding to the token's `kid`. It verifies the RS256 signature with Gateway's public key.
11. Nexus checks the token issuer, audience, expiration, not-before time, and required identity claims.
12. If token authentication succeeds, ASP.NET Core builds a `ClaimsPrincipal` representing Gateway.
13. The endpoint's authorization policy checks that the principal contains the exact required scope.
14. If authorization succeeds, the controller executes. If it fails, the request does not reach business logic.
15. The response returns through the same TLS-protected connection.

### 18.3 What each JWT field protects

| Field | Question answered | Example failure it prevents |
|---|---|---|
| Signature | Was this token made by the holder of the trusted private key? | An attacker inventing a token or changing a claim |
| `alg` | Is the allowed signing algorithm being used? | Algorithm substitution such as `none` or HS256 |
| `kid` | Which trusted key should verify this token? | Accepting an unknown or removed key |
| `iss` | Which service issued the token? | Accepting a token from an unrelated issuer |
| `aud` | Which service may consume the token? | Reusing a Gateway-to-Nexus token at another service |
| `sub` | Which logical service is represented? | Treating a service token as another identity |
| `exp` / `nbf` | Is the token within its permitted time window? | Replaying an old token or using a future token early |
| `scope` | Which operation may the caller perform? | Letting an authenticated service call every endpoint |
| `jti` | Which individual token is this? | Losing the ability to correlate token use in audit records |

The service JWT is signed, not encrypted. Anyone who obtains the token may be able to read its claims. HTTPS protects it while it travels. Keep tokens short-lived and out of logs.

### 18.4 Authentication scheme and policy are different steps

An endpoint such as Nexus's ping action names its authentication scheme and policy:

```csharp
[Authorize(
    AuthenticationSchemes = ServiceAuthenticationDefaults.GatewayScheme,
    Policy = "GatewayAuthPing")]
```

The scheme says which token validator to run. The policy says what an authenticated principal must be allowed to do.

For the job dispatch endpoint, the intended pairing is conceptually:

```text
Scheme: GatewayServiceJwt
Policy: NexusJobsDispatch
Required scope: nexus.jobs.dispatch
```

Using only the authentication scheme would prove the caller is Gateway but would not prove it is allowed to dispatch jobs. Using only a scope check without the correct scheme could allow the wrong token system to establish the principal. Both parts are required.

### 18.5 The reverse Nexus-to-Gateway flow

The reverse flow is the same pattern with the roles and keys exchanged:

```text
Nexus handler
  -> Nexus IServiceTokenIssuer
  -> token signed with Nexus private key
  -> HTTPS request to Gateway private endpoint
  -> Gateway selects NexusServiceJwt
  -> Gateway verifies with Nexus public key
  -> Gateway validates identity and token lifetime
  -> Gateway policy checks gateway.callbacks.write
  -> Gateway endpoint runs
```

For example, when a future Nexus worker reports progress, it should create a token scoped to `gateway.callbacks.write`. Gateway then loads the job from its own database and derives the owning user itself. Nexus must not choose the SignalR recipient.

### 18.6 What the ping endpoint proves, and what it does not

A successful authenticated ping proves that:

- The caller can reach the receiver on the tested route.
- The caller can load its signing key and create a JWT.
- The receiver can load the peer public key and verify the signature.
- Issuer, audience, key ID, lifetime, identity, and ping scope agree.
- The controller can return a response.

A ping does not prove that:

- Docker ports are safely isolated in production.
- NGINX blocks all public paths and case variants.
- Every future endpoint uses a correct scope policy.
- Document authorization or job ownership is correct.
- Job dispatch is durable or recoverable.
- Key rotation works.
- Qdrant or RAG processing works.

Those are separate tests and later implementation work.

## 16. Hands-On Lab

Complete this lab to connect the concepts to observable behavior.

### Lab A: Observe the unauthenticated rejection

Start Nexus and request its protected ping endpoint without a token.

Expected result: `401 Unauthorized`.

Meaning: the request reached the authentication boundary, but no valid service identity was presented. The controller action should not run.

### Lab B: Call Nexus from Gateway with a valid token

Use the registered Gateway-to-Nexus HTTP client. Configure the ping call to request `nexus.auth.ping` scope.

Expected result: `200 OK` and a response identifying `AIEngine.Gateway`.

Inspect logs without printing the token. The useful log fields are service name, endpoint, `kid`, `jti`, result, and correlation ID. Never log the Authorization header or private-key content.

### Lab C: Change one claim at a time

Create controlled negative test tokens in a test-only harness. Change only one field for each test:

1. Wrong signature: expect authentication failure, normally 401.
2. Wrong `kid`: expect authentication failure, normally 401.
3. Wrong issuer: expect authentication failure, normally 401.
4. Wrong audience: expect authentication failure, normally 401.
5. Expired token: expect authentication failure, normally 401.
6. Valid identity with wrong scope: expect authorization failure, normally 403.

Changing one field at a time teaches which validation layer rejected the request. Do not add a production endpoint that accepts arbitrary test claims.

### Lab D: Demonstrate network blocking

After Compose and NGINX are configured:

1. Request Gateway's public health endpoint through NGINX. It should respond.
2. Request `/internal/service-auth/ping` through NGINX. It should return 404.
3. Request `/Internal/service-auth/ping` through NGINX. It should also return 404.
4. From the host, verify Nexus has no published port.
5. From Gateway's backend network, call Nexus by its Docker service name.

This demonstrates that public access and private service access follow different network paths.

## 17. Debugging Guide

| Symptom | Likely layer | First things to inspect |
|---|---|---|
| Service exits during startup | Configuration/key loading | Active environment, key path, mount, PEM label, file permissions |
| DNS name cannot resolve | Network | Compose service name, network membership, container status |
| Connection refused | Listener/port | Kestrel binding, target port, container health |
| TLS certificate name error | TLS identity | Certificate SAN matches service DNS name; correct CA trust |
| 401 with a token | Authentication | Scheme, signature key, `kid`, RS256, issuer, audience, `exp`, `nbf` |
| 403 with a valid identity | Authorization | Required policy and exact space-delimited scope value |
| Public internal route returns application response | Edge configuration | NGINX regex order, case-insensitive `~*`, proxy path |
| Gateway treats service as user | Middleware | Internal `UseWhen` branch, current-user middleware placement |
| Token works in one direction only | Independent trust setup | Issuer/audience pair, peer public key, private key, scheme and policy in the failing direction |

Use this diagnostic order:

```text
1. Is the target process running?
2. Can the caller resolve and connect to the target?
3. Does TLS complete and validate the certificate?
4. Did the caller attach a bearer token?
5. Does the token signature validate with the expected kid/key?
6. Do issuer, audience, subject, and time validate?
7. Does the endpoint policy accept the scope?
8. Does the controller/business operation succeed?
```

This order follows the request from outside toward application code and avoids debugging the controller before transport and identity work.

## 18. Suggested Team Presentation

Use this order for a 10-minute walkthrough:

1. **Problem:** Gateway and Nexus are separate processes. Network location alone does not identify a trusted caller.
2. **Trust model:** Each service has its own RSA pair. Private keys stay local; peer public keys verify signatures.
3. **One request:** Show Gateway's handler minting a short-lived scoped JWT and sending it over HTTPS.
4. **Receiver checks:** Show Nexus validating signature, `kid`, issuer, audience, lifetime, subject, and scope.
5. **Reverse direction:** Explain Nexus signs its own token for Gateway callbacks.
6. **Defense layers:** Explain private network, TLS, JWT identity, and scope authorization as separate controls.
7. **Failure demo:** Show no token returns 401 and wrong scope returns 403.
8. **Operational story:** Explain key mounts, startup failure on missing keys, and planned key rotation.
9. **Limitations:** A ping proves authentication connectivity, not the future job, document, outbox, or RAG workflow.
10. **Completion evidence:** Show the checklist and test results for both directions and the public edge.

## 19. Teach It to Another Fresher

Use this analogy, then connect each part back to the real implementation:

- The private key is the service's unique stamp. Only its owner may stamp a token.
- The public key is the stamp checker. It can recognize the stamp but cannot create it.
- The JWT is a short-lived signed pass that names the caller, destination, and allowed operation.
- TLS is the sealed, identity-checked channel carrying the pass and request.
- The scope is the door permission. A valid pass for one door does not open every door.
- The private Docker network is the building access boundary. Being inside the building still does not grant permission to every room.
- NGINX is the public reception desk. It forwards public requests to Gateway and refuses internal paths.

Then ask the learner to answer these questions for every internal request:

1. Who is the caller?
2. Which private key signs the token?
3. Which public key verifies it?
4. Who is the audience?
5. Which exact scope is needed?
6. Which network path does the request take?
7. How is the server certificate verified?
8. What status should an invalid identity get?
9. What status should an authenticated caller with the wrong scope get?
10. Which service owns the data changed by the operation?

If the learner can answer those questions for both directions, they understand the core STS design rather than only memorizing configuration.

## 20. Complete Implementation Runbook

This section converts the remaining checklist into an implementation sequence. Complete the sections in order. Do not move to the next section while the previous section's verification fails.

### Step 1: Confirm the shared service-authentication registration

Both services must register these dependencies:

```csharp
services.Configure<ServiceAuthenticationOptions>(
    configuration.GetSection(
        ServiceAuthenticationOptions.SectionName));

services.AddSingleton<
    IServiceTokenIssuer,
    RsaServiceTokenIssuer>();
```

After `builder.Build()`, resolve the issuer before starting the server:

```csharp
app.Services.GetRequiredService<IServiceTokenIssuer>();
```

This forces the private-key constructor to run during startup. A missing or invalid private key must stop the process.

### Step 2: Add the production outbound clients

Create a Gateway client service:

```csharp
public sealed class NexusInternalClient
{
    private readonly IHttpClientFactory _factory;

    public NexusInternalClient(IHttpClientFactory factory)
    {
        _factory = factory;
    }

    public async Task<HttpResponseMessage> PingAsync(
        CancellationToken cancellationToken)
    {
        var client = _factory.CreateClient("NexusInternal");

        return await client.GetAsync(
            "/internal/service-auth/ping",
            cancellationToken);
    }
}
```

Register it:

```csharp
services.AddScoped<NexusInternalClient>();
```

The handler used by `NexusInternal` must issue:

```text
issuer: AIEngine.Gateway
audience: AIEngine.Nexus
scope: nexus.auth.ping or nexus.jobs.dispatch
```

Create the matching `GatewayInternalClient` in Nexus. Its handler must issue:

```text
issuer: AIEngine.Nexus
audience: AIEngine.Gateway
scope: gateway.auth.ping or gateway.callbacks.write
```

Never pass user access tokens to these clients. The clients must always use `IServiceTokenIssuer`.

### Step 3: Add the internal URLs

Gateway `appsettings.json`:

```json
"Nexus": {
  "InternalBaseUrl": "https://ai-engine-nexus:8081"
}
```

Nexus `appsettings.json`:

```json
"Gateway": {
  "InternalBaseUrl": "https://ai-engine-host:8081"
}
```

For local development only, use the actual local HTTPS ports from each launch profile. Never use `localhost` in a container-to-container URL.

### Step 4: Create internal TLS certificates

Use a private CA in production. The following is suitable only for a development certificate workflow:

```powershell
New-Item -ItemType Directory -Force secrets\certs
```

Create certificates using your approved internal CA. The required result is:

```text
secrets/certs/gateway-server.pfx
secrets/certs/nexus-server.pfx
```

The certificates must contain names matching the Docker service DNS names:

```text
ai-engine-host
ai-engine-nexus
```

Configure Kestrel with environment variables or configuration:

```json
"Kestrel": {
  "Endpoints": {
    "InternalHttps": {
      "Url": "https://+:8081",
      "Certificate": {
        "Path": "/run/secrets/gateway-server.pfx"
      }
    }
  }
}
```

The JSON above intentionally omits the password. Supply `Kestrel__Endpoints__InternalHttps__Certificate__Password` through deployment secret injection. Do not put a real password in committed JSON. Use the equivalent Nexus certificate path and secret for Nexus.

### Step 5: Keep Development HTTP explicit

Development may use HTTP only when the services run on an isolated local machine. The application must not silently redirect an HTTP development request to an unavailable HTTPS endpoint.

Use this pattern:

```csharp
if (!app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}
```

Production must use HTTPS. Development HTTP is not a production security configuration.

### Step 6: Replace the Docker Compose topology

The production Compose topology must contain NGINX, Gateway, Nexus, Redis, and Qdrant. Only NGINX has host `ports`. This is a topology template, not a drop-in replacement: preserve the repository's database, storage, health-check, certificate, and application configuration when adapting it.

```yaml
services:
  nginx:
    image: nginx:1.27-alpine
    container_name: ai_engine_nginx
    ports:
      - "80:80"
      - "443:443"
    volumes:
      - ./nginx/nginx.conf:/etc/nginx/nginx.conf:ro
      - ./secrets/certs:/etc/nginx/certs:ro
    depends_on:
      - ai-engine-host
    networks:
      - edge

  ai-engine-host:
    image: ai-engine-host:local
    build:
      context: .
      dockerfile: Dockerfile
    container_name: ai_engine_host
    expose:
      - "8080"
      - "8081"
    environment:
      ASPNETCORE_ENVIRONMENT: Production
      Kestrel__Endpoints__PublicHttp__Url: "http://+:8080"
      Kestrel__Endpoints__InternalHttps__Url: "https://+:8081"
      Kestrel__Endpoints__InternalHttps__Certificate__Path: /run/secrets/gateway-server.pfx
      # Inject Kestrel__Endpoints__InternalHttps__Certificate__Password securely at deployment.
      Redis__Enable: "true"
      Redis__ConnectionString: "ai_engine_redis:6379,abortConnect=false"
    volumes:
      - ai_engine_data:/var/lib/AIEngine
      - ai_engine_logs:/usr/share/AIEngine/AIEngineLogs
      - ./secrets/gateway:/run/secrets:ro
    networks:
      - edge
      - backend
    depends_on:
      - redis

  ai-engine-nexus:
    image: ai-engine-nexus:local
    build:
      context: ./AIEngineNexus
      dockerfile: Dockerfile
    container_name: ai_engine_nexus
    expose:
      - "8081"
    environment:
      ASPNETCORE_ENVIRONMENT: Production
      Kestrel__Endpoints__InternalHttps__Url: "https://+:8081"
      Kestrel__Endpoints__InternalHttps__Certificate__Path: /run/secrets/nexus-server.pfx
      # Inject Kestrel__Endpoints__InternalHttps__Certificate__Password securely at deployment.
      Qdrant__Host: qdrant
      Qdrant__GrpcPort: "6334"
    volumes:
      - ./secrets/nexus:/run/secrets:ro
    networks:
      - backend
    depends_on:
      - qdrant

  redis:
    image: redis:7-alpine
    container_name: ai_engine_redis
    command: redis-server --appendonly yes
    expose:
      - "6379"
    volumes:
      - ai_engine_redis_data:/data
    networks:
      - backend

  qdrant:
    image: qdrant/qdrant:latest
    container_name: ai_engine_qdrant
    expose:
      - "6333"
      - "6334"
    volumes:
      - ai_engine_qdrant_data:/qdrant/storage
    networks:
      - backend

volumes:
  ai_engine_data:
  ai_engine_logs:
  ai_engine_redis_data:
  ai_engine_qdrant_data:

networks:
  edge:
    driver: bridge
  backend:
    driver: bridge
    internal: true
```

Do not retain `5000:8080` on Gateway or `6379:6379` on Redis in production.

### Step 7: Add NGINX configuration

Create `nginx/nginx.conf`:

```nginx
events {}

http {
    map $http_upgrade $connection_upgrade {
        default upgrade;
        '' close;
    }

    upstream gateway {
        server ai-engine-host:8080;
    }

    server {
        listen 80;
        server_name _;

        location ~* ^/+internal(/|$) {
            return 404;
        }

        location / {
            return 308 https://$host$request_uri;
        }
    }

    server {
        listen 443 ssl;
        server_name _;

        ssl_certificate /etc/nginx/certs/public-fullchain.pem;
        ssl_certificate_key /etc/nginx/certs/public-private-key.pem;

        client_max_body_size 100m;

        location ~* ^/+internal(/|$) {
            return 404;
        }

        location /api/notificationHub {
            proxy_pass http://gateway;
            proxy_http_version 1.1;
            proxy_set_header Upgrade $http_upgrade;
            proxy_set_header Connection $connection_upgrade;
            proxy_set_header Host $host;
            proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
            proxy_set_header X-Forwarded-Proto $scheme;
        }

        location /api/engineStatusHub {
            proxy_pass http://gateway;
            proxy_http_version 1.1;
            proxy_set_header Upgrade $http_upgrade;
            proxy_set_header Connection $connection_upgrade;
            proxy_set_header Host $host;
            proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
            proxy_set_header X-Forwarded-Proto $scheme;
        }

        location / {
            proxy_pass http://gateway;
            proxy_set_header Host $host;
            proxy_set_header X-Real-IP $remote_addr;
            proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
            proxy_set_header X-Forwarded-Proto $scheme;
            proxy_read_timeout 120s;
        }
    }
}
```

The `~*` deny location must appear in both server blocks so internal routes return 404 over HTTP and HTTPS. The TLS certificate shown here is the public edge certificate. NGINX-to-Gateway public traffic is HTTP on the isolated edge network in this template; Gateway-to-Nexus uses the separate private HTTPS listener. If policy requires TLS on NGINX-to-Gateway too, configure an HTTPS Gateway upstream and have NGINX trust its internal CA.

The `~*` is mandatory. It blocks uppercase variants such as `/Internal/...`.

### Step 8: Isolate Gateway internal middleware

The Gateway pipeline must separate public and internal paths:

```csharp
app.UseRouting();

app.UseWhen(
    context => !context.Request.Path.StartsWithSegments(
        "/internal",
        StringComparison.OrdinalIgnoreCase),
    publicPipeline =>
    {
        publicPipeline.UseCors("AllowAngular");
        publicPipeline.UseMiddleware<ServerRateLimitingMiddleware>();
        publicPipeline.UseAuthentication();
        publicPipeline.UseMiddleware<SpecificUserRateLimitingMiddleware>();
        publicPipeline.UseMiddleware<CurrentUserContextMiddleWare>();
        publicPipeline.UseRateLimiter();
        publicPipeline.UseAuthorization();
        publicPipeline.UseMiddleware<EncryptionMiddleware>();
    });

app.UseWhen(
    context => context.Request.Path.StartsWithSegments(
        "/internal",
        StringComparison.OrdinalIgnoreCase),
    internalPipeline =>
    {
        internalPipeline.UseAuthentication();
        internalPipeline.UseAuthorization();
    });
```

Internal service requests must not receive a fake numeric user context and must not use browser-only encryption or user rate-limit buckets.

### Step 9: Add endpoint-specific policies

Every internal controller action must specify both the service scheme and a policy:

```csharp
[Authorize(
    AuthenticationSchemes = ServiceAuthenticationDefaults.NexusScheme,
    Policy = "NexusJobsDispatch")]
```

The shared authentication extension currently registers the two ping policies only. Register additional operation policies explicitly in Gateway or Nexus service registration. Example:

```csharp
services.AddAuthorization(options =>
{
    options.AddPolicy("NexusJobsDispatch", policy =>
    {
        policy.AddAuthenticationSchemes(
            ServiceAuthenticationDefaults.NexusScheme);
        policy.RequireAuthenticatedUser();
        policy.RequireAssertion(context =>
            ServiceAuthenticationDefaults.HasScope(
                context.User,
                "nexus.jobs.dispatch"));
    });
});
```

Use separate policies for cancellation, document streaming, callbacks, and diagnostics.

### Step 10: Add key rotation

Replace the single `PeerPublicKeyPath` model with a key map:

```json
"PeerPublicKeys": {
  "gateway-key-01": "/run/secrets/gateway-public-01.pem",
  "gateway-key-02": "/run/secrets/gateway-public-02.pem"
}
```

Resolve by `kid`:

```csharp
IssuerSigningKeyResolver = (_, _, kid, _) =>
{
    if (string.IsNullOrWhiteSpace(kid))
        return [];

    return trustedKeys.TryGetValue(kid, out var key)
        ? [key]
        : [];
};
```

Keep the old and new public keys during the overlap period. Remove the old key only after `TokenLifetimeSeconds + ClockSkewSeconds` has elapsed after the signer switch.

## 21. Final Verification Procedure

Run the following in order:

```powershell
docker compose config
docker compose build
docker compose up -d
docker compose ps
```

Verify only NGINX has host ports:

```powershell
docker compose port nginx 80
docker compose port nginx 443
```

These should not return ports:

```powershell
docker compose port ai-engine-nexus 8081
docker compose port redis 6379
docker compose port qdrant 6333
```

Test public health:

```powershell
Invoke-WebRequest http://localhost/health -UseBasicParsing
```

Test public internal blocking:

```powershell
Invoke-WebRequest http://localhost/Internal/service-auth/ping -UseBasicParsing
```

Expected: `404 Not Found`.

Test no-token authentication:

```powershell
Invoke-WebRequest http://localhost:5099/internal/service-auth/ping -UseBasicParsing
```

Expected: `401 Unauthorized` when directly testing the private listener.

Test valid Gateway-to-Nexus and Nexus-to-Gateway calls using the registered `IHttpClientFactory` clients. Both calls must return `200` and the expected logical service name.

## 22. Definition of Complete

This task is complete only when all of these are true:

- Gateway and Nexus create fresh short-lived service JWTs for outbound calls.
- Every internal request uses HTTPS in production.
- Every inbound request validates signature, algorithm, `kid`, issuer, audience, subject, lifetime, and scope.
- NGINX blocks all public `/internal/*` variants.
- Nexus has no public host port.
- Redis, Qdrant, and databases have no public host ports.
- Private keys are mounted only in their owning service.
- User middleware does not process internal service requests.
- Valid Gateway-to-Nexus communication succeeds.
- Valid Nexus-to-Gateway communication succeeds.
- Invalid tokens fail with the expected status.
- Key rotation succeeds without downtime.
