# Qdrant Vector DB Docker Setup on Windows 11 (RAG)

This guide sets up **Qdrant** inside Docker Desktop on Windows 11 to store and search vector embeddings for AIEngine's **RAG (Retrieval-Augmented Generation)** feature.

## Prerequisites

Before starting, ensure:

- Windows 11 is installed
- Docker Desktop is installed and running (`Docker Engine running`)
- Internet connection is available

---

# Step 1: Verify Docker Is Running

Open **PowerShell** or **Windows Terminal** and run:

```powershell
docker --version
```

Expected output:

```text
Docker version 28.x.x
```

---

# Step 2: Download Qdrant Docker Image

Run the following command:

```powershell
docker pull qdrant/qdrant:latest
```

This downloads the official Qdrant vector database image from Docker Hub.

---

# Step 3: Create Qdrant Container

Run the following command in **PowerShell** (uses backtick `` ` `` for line continuation):

```powershell
docker run -d `
  --name qdrant `
  -p 6333:6333 `
  -p 6334:6334 `
  -v qdrantvolume:/qdrant/storage `
  --restart unless-stopped `
  qdrant/qdrant:latest
```

### Optional: Enable API Key Authentication (Recommended Beyond Local Dev)

```powershell
docker run -d `
  --name qdrant `
  -p 6333:6333 `
  -p 6334:6334 `
  -v qdrantvolume:/qdrant/storage `
  -e "QDRANT__SERVICE__API_KEY=ChangeMeToAStrongSecretKey!" `
  --restart unless-stopped `
  qdrant/qdrant:latest
```

> If you enable `QDRANT__SERVICE__API_KEY`, pass it in the `api-key` HTTP header (or gRPC client configuration) and enter it when prompted in the Web UI dashboard.

---

# Step 4: Understand the Docker Command

| Command Part | Description |
|---|---|
| `-d` | Runs the container in the background |
| `--name qdrant` | Container name |
| `-p 6333:6333` | REST API & Web UI Dashboard |
| `-p 6334:6334` | gRPC API (recommended for high-throughput .NET `Qdrant.Client`) |
| `-v qdrantvolume:/qdrant/storage` | Persists collections, vectors, and payloads across restarts |
| `--restart unless-stopped` | Automatically restarts Qdrant with Docker Desktop |
| `QDRANT__SERVICE__API_KEY` | Optional API key protecting REST and gRPC endpoints |

---

# Step 5: Verify Qdrant Container & Health

Check container status:

```powershell
docker ps
```

Expected container name: `qdrant` with status `Up xx seconds`.

Check logs:

```powershell
docker logs qdrant
```

Check REST health endpoint:

```powershell
Invoke-RestMethod http://localhost:6333/readyz
```

Expected output:

```text
all shards are ready
```

---

# Step 6: Open the Qdrant Web Dashboard

Open in your browser:

```text
http://localhost:6333/dashboard
```

From the dashboard you can inspect collections, browse vector points/payloads, run test similarity searches, and monitor storage usage.

---

# Step 7: Create Your First RAG Collection

Replace `<EMBEDDING_DIM>` with the exact output dimension of your chosen embedding model (for example, check your embedding model's documentation or first returned embedding array's `.Length`).

```powershell
$body = @{
  vectors = @{
    size = 1024 # Replace with your embedding model's exact dimension
    distance = "Cosine"
  }
} | ConvertTo-Json -Depth 3

Invoke-RestMethod `
  -Method Put `
  -Uri "http://localhost:6333/collections/aiengine_rag_chunks" `
  -ContentType "application/json" `
  -Body $body
```

> If you configured `QDRANT__SERVICE__API_KEY`, add `-Headers @{ "api-key" = "ChangeMeToAStrongSecretKey!" }`.

Verify the collection exists:

```powershell
Invoke-RestMethod http://localhost:6333/collections
```

---

# Step 8: Typical AIEngine RAG Flow & Payload Design

Recommended payload fields to store with each embedded chunk in `aiengine_rag_chunks`:

| Field | Example | Purpose |
|---|---|---|
| `documentId` | `"guid"` | Tie chunks back to the uploaded file in SQL Server / EngineDrive |
| `userId` | `"guid"` | Enforce per-user tenant isolation during search |
| `projectId` | `"guid"` (optional) | Scope RAG retrieval to a specific project |
| `fileName` | `"architecture.pdf"` | Source citation in answers |
| `chunkIndex` | `0, 1, 2...` | Ordering and surrounding-context expansion |
| `text` | `"chunk content..."` | Context injected into the LLM prompt |

### Retrieval Checklist

1. **Ingest:** Extract text → split into overlapping chunks → generate embeddings → upsert points (with payload) into Qdrant.
2. **Filter:** Always filter searches by `userId` (and `projectId` when applicable) using payload indexes so users never retrieve another user's data.
3. **Search:** Embed the user query with the **exact same embedding model** → query top-K nearest chunks from Qdrant.
4. **Prompt:** Inject retrieved chunk text (and `fileName` citations) into the system/user prompt before streaming the LLM response.

---

# Step 9: Suggested AIEngine Configuration (`appsettings.json`)

```json
"Qdrant": {
  "Host": "localhost",
  "HttpPort": 6333,
  "GrpcPort": 6334,
  "UseHttps": false,
  "ApiKey": "",
  "CollectionName": "aiengine_rag_chunks"
}
```

> Keep real API keys in `dotnet user-secrets` or environment variables rather than committing them to git.

For .NET integration, you can install the official client package in your RAG module:

```powershell
dotnet add package Qdrant.Client
```

---

# Useful Docker Commands

## Start Qdrant

```powershell
docker start qdrant
```

## Stop Qdrant

```powershell
docker stop qdrant
```

## Restart Qdrant

```powershell
docker restart qdrant
```

## Remove Qdrant Container (Keeps Data Volume)

```powershell
docker rm -f qdrant
```

## Remove Data Volume (Deletes All Stored Vectors)

```powershell
docker volume rm qdrantvolume
```

---

# Optional: Docker Compose Snippet

```yaml
services:
  qdrant:
    image: qdrant/qdrant:latest
    container_name: qdrant
    ports:
      - "6333:6333"
      - "6334:6334"
    volumes:
      - qdrantvolume:/qdrant/storage
    environment:
      QDRANT__SERVICE__API_KEY: "${QDRANT_API_KEY:-}"
    restart: unless-stopped

volumes:
  qdrantvolume:
```

Run with:

```powershell
docker compose up -d
```

---

# Final Result

You now have:

- Qdrant running locally in Docker on ports `6333` (REST/UI) and `6334` (gRPC)
- Persistent vector storage via `qdrantvolume`
- Web Dashboard accessible at `http://localhost:6333/dashboard`
- A ready-to-use collection schema, payload design, and config template for AIEngine's RAG feature
