# KAIROS — .NET port

A .NET 8 (ASP.NET Core minimal API) port of `backend/` (originally FastAPI/Python). Same behavior,
same HTTP contract, same `/health`, `/api/*` routes — so the existing `frontend/` works against
either backend unchanged.

## What changed vs. the Python backend

| Python | .NET |
| --- | --- |
| FastAPI + uvicorn | ASP.NET Core minimal API (Kestrel) |
| LangGraph (`rag/agent.py`) | Hand-rolled state machine (`Rag/InvestigationAgent.cs`) — LangGraph has no .NET equivalent, so the same retrieve → validate → generate steps are plain C# methods instead of a graph framework |
| `qdrant-client` (Python) | `Qdrant.Client` (official gRPC SDK), talks to Qdrant on the gRPC port (6334) rather than the REST port (6333) |
| `fastembed` (ONNX under the hood) | `Microsoft.ML.OnnxRuntime` + a self-contained WordPiece tokenizer (`Services/WordPieceTokenizer.cs`), downloading the same `all-MiniLM-L6-v2` ONNX export fastembed uses, from `huggingface.co/Qdrant/all-MiniLM-L6-v2-onnx`, cached under `data/fastembed_cache/`. No API key required, same as before. |
| `openai` SDK pointed at Groq | Raw `HttpClient` POST to Groq's OpenAI-compatible `/chat/completions` |
| `pypdf` | `UglyToad.PdfPig` |
| `python-dotenv` | `DotNetEnv` (loads `.env` the same way) |
| asyncio background tasks in FastAPI's `lifespan` | `BackgroundService` / `IHostedService` (`Jobs/`) |

Stable point IDs (`uuid.uuid5(NAMESPACE_URL, ...)`) are reproduced exactly (`Services/Uuid5.cs`), so
ingesting the same document from either backend produces the same Qdrant point ID (dedupe-compatible).

## Prerequisites

- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) — **not installed on this machine**;
  this project was hand-written without being compiled here. Run `dotnet build` first thing after
  installing the SDK and fix up any package-version mismatches it reports (NuGet package versions
  pinned in `Kairos.Api.csproj` were chosen from memory and may need a `dotnet add package` bump).
- Docker (recommended) for Qdrant — same `docker-compose.yml` at the repo root, now also exposing
  the gRPC port `6334` that this client uses.
- A Groq API key (OpenAI-compatible) for chat completions.

## Run it

From the repo root:

```powershell
docker compose up -d   # starts Qdrant on :6333 (REST) and :6334 (gRPC)
```

```powershell
cd dotnet/src/Kairos.Api
copy .env.example .env
# Edit .env — set GROQ_API_KEY
dotnet restore
dotnet run
```

Open `http://localhost:8000/docs` for Swagger UI (equivalent to FastAPI's `/docs`).

The frontend (`frontend/`) can point at this backend exactly as it does the Python one — no
frontend changes needed. Run it the same way as before (`npm run dev` from `frontend/`).

### Ingest sample evidence

```powershell
curl -X POST http://localhost:8000/api/ingest -H "Content-Type: application/json" -d "{\"items\":[{\"text\":\"[payments-api] timeout calling auth-service in prod\",\"source\":\"slack\",\"service\":\"payments-api\",\"severity\":\"high\",\"line_start\":1}]}"
```

## Project layout

```
dotnet/
  Kairos.sln
  src/Kairos.Api/
    Program.cs                 # DI wiring + startup, mirrors main.py's lifespan
    Configuration/              # KairosSettings + env-var loader (mirrors config.py)
    Services/                   # Embedding (ONNX), Qdrant, LLM (Groq), Jira, MS Graph, Azure Monitor
    Rag/InvestigationAgent.cs   # retrieve -> validate -> generate flow (rag/agent.py)
    Ingestion/                  # codebase + PDF chunking (ingestion/*.py)
    Jobs/                       # Azure Monitor / Teams Graph pollers + startup backfill (jobs/*.py)
    Endpoints/                  # minimal-API route groups (routes/*.py)
    Models/                     # request/response DTOs
```

