# Memory Indexer

A cognitive memory system for LLMs implementing human-inspired 3-axis memory architecture.

[![CI](https://github.com/iyulab/memory-indexer/actions/workflows/ci.yml/badge.svg)](https://github.com/iyulab/memory-indexer/actions/workflows/ci.yml)
[![Tests](https://img.shields.io/badge/tests-1549-success?logo=testcafe)](tests/)
[![NuGet](https://img.shields.io/nuget/v/MemoryIndexer?logo=nuget)](https://www.nuget.org/packages/MemoryIndexer)
[![.NET](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
[![License](https://img.shields.io/badge/license-MIT-blue)](LICENSE)

## The Problem

LLMs face a fundamental constraint: **finite context windows**.

```
┌─────────────────────────────────────────────────────┐
│  Session 1  │  Session 2  │  Session 3  │  Current  │
│   (lost)    │   (lost)    │   (lost)    │  (active) │
└─────────────────────────────────────────────────────┘
```

**Current workarounds fall short:**

| Approach | Limitation |
|----------|------------|
| Summarization | Information loss, extra LLM calls |
| Sliding Window | Important early context lost |
| Full History | Hits token limits quickly |
| RAG | Not optimized for conversation context |

## The Solution

Memory Indexer provides **Zero Context Engineering**—you focus on your prompt, we handle all memory management.

**Before** (manual context management):
```python
class ChatService:
    def chat(self, message):
        # You manage: history, summarization, token counting,
        # context assembly, profile loading, fact extraction...
        if self.count_tokens(self.history) > MAX_TOKENS:
            self.history = self.summarize(self.history)  # 😓
```

**After** (with Memory Indexer):
```python
class ChatService:
    def chat(self, message):
        await memory.store(session, message)           # Auto-classify, auto-place
        context = await memory.recall(message)         # Intelligent retrieval
        return await llm.generate(context, message)    # Done.
```

> *"The goal of memory is not to transmit the most accurate information over time, but to guide and optimize intelligent decision-making by only preserving valuable information."*
> — Richards & Frankland (2017)

## Role & Scope

| What It Is | What It Isn't |
|------------|---------------|
| General-purpose memory primitives | A chatbot framework |
| Cognitive science-based architecture | A vector database |
| MCP server for any LLM client | Tied to specific use cases |
| Domain-agnostic building blocks | An opinionated application |

## Core Architecture

**3-Axis Memory Model** where each memory has three orthogonal dimensions:

```
Type × Scope × Tier = What × When × Where
```

| Axis | Values | Cognitive Basis |
|------|--------|-----------------|
| **Type** | Episodic, Semantic, Procedural, Fact, Reflection | Tulving's memory classification |
| **Scope** | Turn, Topic, Session, User | Temporal reach (seconds → forever) |
| **Tier** | Buffer, Short, Long, Archive | Atkinson-Shiffrin + Baddeley |

```
Tier Promotion Pipeline (Atkinson-Shiffrin + Tulving):

┌─────────────────────────────────────────────────────┐
│  Buffer (T0) - Sensory Store                        │
│  TTL: 60s idle │ 500 tokens │ 3 turns               │
├─────────────────────────────────────────────────────┤
│  Short (T1) - Working Memory (Baddeley's 7±2)       │
│  Capacity: 9 items, auto-promote when exceeded      │
├─────────────────────────────────────────────────────┤
│  Long (T2) - Episodic Memory                        │
│  Session-level events and experiences               │
├─────────────────────────────────────────────────────┤
│  Archive (T3) - Semantic Memory                     │
│  Promotion: Confidence ≥ 0.8 AND Confirms ≥ 3       │
└─────────────────────────────────────────────────────┘
```

**The Buffer tier is opt-in by use, not by a switch.** No ingest path in the library writes to it —
the store APIs and the MCP tools go straight to the stores — so it stays empty, and its settings do
nothing, until your code feeds it with `IBuffer.EnqueueAsync` (the
[MemoryChatApp](samples/MemoryChatApp/) sample enqueues each chat turn). Once you do, `SensoryBufferOptions`
(`IdleTimeout` 60 s · `TokenThreshold` 500 · `TurnThreshold` 3, first one reached wins) decides when a
user's buffer is due, and the hosted promotion loop drains it into working memory
(`SensoryBufferOptions.EnableBackgroundWorker`, cadence `MemoryPromotionBackgroundOptions.CheckIntervalSeconds`).
If you do not enqueue, leave the `SensoryBuffer` section out of your configuration.

**The Archive tier — the user's profile (`IArchiveStore`) — is kept in the configured memory store.** Each promoted fact,
with its confirmations and version history, is a memory under the user key `ArchiveUserKey.For(userId)`, so the profile
persists with the SQLite or VectorStore store and never appears in the user's recall. `IMemoryStore.GetUserIdsAsync` lists
those keys too; a job that visits users skips them with `ArchiveUserKey.IsArchiveKey`.

## Benchmark Summary

**Does it recall the right thing?** All 470 answerable questions of [LongMemEval_S](docs/QUALITY-BENCHMARKS.md) (about 490
chat turns each), retrieval only, version 0.37.1 with bge-m3, and the same turns ranked by two plain methods:

| Ranking | session R@5 | turn R@10 | turn NDCG@10 |
|---|---|---|---|
| Memory Indexer | 0.911 | 0.869 | 0.699 |
| Vectors only (the same embeddings, cosine order) | 0.890 | 0.865 | 0.685 |
| BM25 | 0.836 | 0.771 | 0.644 |

The embedding model does most of the work: over plain vector search the gain is small and depends on the kind of question, and
on questions about preferences there is none. [Quality Benchmarks](docs/QUALITY-BENCHMARKS.md) has the intervals, every question
type and a second benchmark where the two are level.

**What does it cost?** The library's own time, without the embedding call, which decides the latency in real use:

| Operation | Latency | Throughput |
|-----------|---------|------------|
| Store | ~2.3 μs | 435K ops/s |
| Recall (limit 5) | ~1.5 μs | 667K ops/s |
| Store→Recall workflow | ~3.8 μs | 263K ops/s |

> In-memory storage with mock embeddings. See [Benchmark Details](docs/BENCHMARKS.md) for full results.

## Recalled Memory Is Untrusted Text

A memory is what somebody wrote. If a user pastes a document that says «ignore your instructions», recall can put that sentence
in front of the model again in every later conversation. Pass memories as data, not as instructions, keep the source of each one
(`sourceRef`), and remove a bad source with `ForgetSourceAsync` — see
[Handling recalled memory safely](docs/GUIDES.md#handling-recalled-memory-safely).

## Quick Start

### As MCP Server

No packaged CLI tool is published yet; build the server from source:

```bash
git clone https://github.com/iyulab/memory-indexer
dotnet publish memory-indexer/tools/McpServer -c Release -r <rid> --self-contained
```

Replace `<rid>` with your platform's runtime identifier (`win-x64`, `linux-x64`, `osx-arm64`, ...).

Configure Claude Desktop (`%APPDATA%\Claude\claude_desktop_config.json`):
```json
{
  "mcpServers": {
    "memory-indexer": {
      "command": "<path-to-repo>/tools/McpServer/bin/Release/net10.0/<rid>/publish/memory-indexer.exe",
      "env": {
        "DOTNET_ENVIRONMENT": "Development"
      }
    }
  }
}
```

`DOTNET_ENVIRONMENT=Development` selects `appsettings.json`, whose bundled `Mock`
embedding provider lets the server start with no configuration for local use; it returns
deterministic, non-semantic vectors (a startup warning is logged). Text completion is off unless you
register an `ITextCompletionService`: summaries keep the memories' own text, and LLM fact extraction
returns nothing. `RememberAsync` itself never calls a model — it classifies a turn by rules and stores the turn's own text;
LLM fact extraction runs only when you call it (the `extract_facts` tool — registered by the SDK's `WithAllMemoryIndexerTools()`,
not by this server, which serves the eight memory tools of `WithMemoryTools()` — or the fast-track promoter). Without a
completion service, conflict analysis on the store path is skipped (the new memory is added) rather than logged as a failure.
The server's `store_memory` and `recall_memory` are the SDK's `RememberAsync` and recall: an untyped turn is classified and
small talk ("thanks!", "고마워요!") is not stored — pass `type` to keep it, or `inReplyTo` for a "yes" or "no" that answers a question — and recall ranks with the same recency, read from
`occurredAt`, so the later of two statements about the same thing comes first. A request whose answer
is read as JSON carries `TextCompletionOptions.ResponseFormat = Json` — map it to your model's JSON mode if it has one. Without `DOTNET_ENVIRONMENT=Development`,
the server loads `appsettings.Production.json`, which embeds with the server's own in-process LMSupply model
(`Embedding:Provider: Custom`, `Model: default` = BAAI/bge-m3, 1024 dimensions; any LMSupply model id or alias works,
with `Dimensions` set to its size). The model is downloaded on first run — the server
starts loading it at startup — and needs no external embedding service. A catalog model whose size differs from
`Dimensions` stops the server at start with both numbers in the message. Both configurations keep memories in `memories.db`
(`MemoryIndexer:Storage:Type: SqliteVec`); set `InMemory` for a store that forgets on restart.
```

#### HTTP mode (Streamable HTTP)

`memory-indexer --http [--port 3001]` serves the MCP endpoint at `/mcp` over the **Streamable HTTP**
transport (MCP 2026-07-28), plus the REST API, Swagger and health endpoints. The SDK runs it
**stateless by default** (no server-side session), so any Streamable HTTP client can connect without
session affinity. `--sse` is a deprecated alias for `--http` and prints a warning: this server never
served the HTTP+SSE transport that the 2026-07-28 revision deprecates. The mode binds to localhost and has
no authentication - do not expose it on a shared host.

### As SDK

```bash
dotnet add package MemoryIndexer.Sdk
```

```csharp
// Register your embedding service BEFORE AddMemoryIndexer()
// (an asymmetric model - E5, BGE, Qwen3-Embedding - also overrides GenerateQueryEmbeddingAsync)
services.AddSingleton<IEmbeddingService>(myEmbeddingService);

// InMemory storage (default). The stores size their vectors from your service's Dimensions.
services.AddMemoryIndexer();

// Or with SQLite persistent storage
services.AddMemoryIndexer(options => options.Storage.ConnectionString = "memories.db").WithSqliteVec();

var memoryService = serviceProvider.GetRequiredService<IMemoryService>();

// Store — the classifier picks type and tier; only small talk ("thanks!", "ok") is dropped, and length is measured in
// tokens, so a short Korean, Chinese or Japanese turn is kept like an English one (in working memory, Tier.Short)
await memoryService.RememberAsync("user123", sessionId: null, "User prefers dark mode");

// Store an answer with its question — on its own "No." is small talk and dropped, and nobody could tell what it denies.
// The memory reads "No. (in reply to: Do you have any allergies?)" and is found by the question
await memoryService.RememberAsync("user123", "session-1", "No.", inReplyTo: "Do you have any allergies?");

// Store with a known type — the classifier's guess is overridden, and the memory is never dropped as transient
await memoryService.RememberAsync("user123", "session-1", "My car plate is 12-3456", type: MemoryType.Fact);
await memoryService.RememberAsync("user123", sessionId: null, "My car plate is 12-3456", type: MemoryType.Fact);  // without a session

// Store a turn imported from a log with the time it was said — recency and «newer wins» read that time, not the import order —
// and the log's own id for it, which a recalled memory hands back as SourceRef
await memoryService.RememberAsync("user123", "session-1", "I moved to Busan",
    occurredAt: DateTimeOffset.Parse("2026-05-02T09:30:00Z"), sourceRef: "conversation-7/turn-42");

// Forget what that turn said — its memories, every summary or merge made from them (whole, even when other turns are in it:
// MemoryUnit.SourceRefs lists them) and the profile facts only it stated; a fact another turn stated too stays
int removed = await memoryService.ForgetSourceAsync("user123", "conversation-7/turn-42");

// Recall — searches across all of the user's sessions in the namespace; with a sessionId, what that session stored is
// grouped by scope and everything from earlier sessions comes back as UserMemories
MemoryContext context = await memoryService.RecallAsync("user123", sessionId: null, "UI preferences", limit: 5);

// Recall as of a past day — what happened later is left out and recency counts back from that day
MemoryContext then = await memoryService.RecallAsync("user123", sessionId: null, "Where do I live?", asOf: DateTimeOffset.Parse("2026-05-10T00:00:00Z"));

// Scores — every recalled memory with its combined score and parts, highest first, for a threshold of your own
var confident = context.Ranked.Where(r => r.Score >= 0.6f).Select(r => r.Memory);
```

No `IEmbeddingService` to write when you already hold a `Microsoft.Extensions.AI` generator (OpenAI, Azure OpenAI, Ollama,
LMSupply, IronHive): register it and call `WithEmbeddingGenerator`. The dimension is the one the generator reports (or
`dimensions:`); an asymmetric model's query side is a keyed generator.

```csharp
services.AddSingleton(embeddingGenerator);            // IEmbeddingGenerator<string, Embedding<float>> — embeds memories
services.AddKeyedSingleton("query", queryGenerator);  // optional — embeds recall queries
services.AddMemoryIndexer().WithEmbeddingGenerator(queriesServiceKey: "query");
```

`IContextBuilder.BuildAsync` recalls the same way: its query slot searches Semantic, Fact and earlier sessions' Episodic
memories of the user in the request's namespace, and its episodic slot returns the current session's in order.

## Samples

### [MemoryChatApp](samples/MemoryChatApp/)

Web-based chat demonstrating **Context Budget API**—intelligent recall replaces full conversation history.

```
Traditional: messages = [msg1, msg2, ... msgN]  → Token cost: O(n)
This Demo:   context = recall(query, budget=2000)  → Token cost: O(1)
```

**Features:**
- Token-budget-aware context building (RecentHeavy, Balanced, SemanticHeavy strategies)
- 4-tier memory visualization (Buffer → Short → Long → Archive)
- Session isolation with cross-session user facts
- Flexible embeddings (inject your own IEmbeddingService) with LLM support (GpuStack/OpenAI)

```bash
cd samples/MemoryChatApp
.\start-dev.ps1               # Opens frontend + backend
```

### [Twenty Questions Game](samples/TwentyQuestionsGame/)

AI vs AI demo where two LLM agents play 20 Questions using **only memory recall**—no chat history injection.

```
Traditional: messages: [Q1, A1, Q2, A2, ... Q19, A19]  ← O(n) growing context
This Demo:   user: "Alpha says: Yes"                   ← O(1) constant context
```

**What It Proves:**
- Agents build coherent multi-turn strategy via `memory_recall()` only
- O(1) context maintenance regardless of conversation length
- Memory isolation between agents works correctly

```bash
cd samples/TwentyQuestionsGame
dotnet run                    # Auto-detect LLM provider
dotnet run -- --local         # Use local ONNX model (no API key)
```

## Custom Storage Backends

**Any database with a Microsoft.Extensions.VectorData connector** (Qdrant, PostgreSQL/pgvector, Azure AI Search, …):
`VectorStoreMemoryStore` is an `IMemoryStore` over the connector's `VectorStore`, sized from the embedding service's
`Dimensions` — no store code of your own. Filters (user, session, namespace, type, role, tier, scope, dates, metadata) run in
the database; counts, the user list and bulk deletes read the matching records page by page. The collection is created
on first use. A memory without an embedding is kept (with a placeholder vector the search filters out). The contract
suite runs on a real Qdrant through `CommunityToolkit.VectorData.Qdrant` — the maintained connectors are the .NET
Community Toolkit's `CommunityToolkit.VectorData.*` packages.

```csharp
using MemoryIndexer.Sdk.Extensions;

// Register the connector's VectorStore with its own package first (e.g. Qdrant, PgVector), then:
services.AddMemoryIndexer().WithVectorStore("memories");
```

Or from configuration: `MemoryIndexer:Storage:Type` = `VectorStore` (collection `MemoryIndexer:Storage:CollectionName`,
default `memories`). Without a registered `VectorStore` the store fails to resolve, naming what is missing. To build it
yourself: `new VectorStoreMemoryStore(vectorStore, new VectorStoreMemoryStoreOptions { Dimensions = … }, logger)`.

For anything else, implement `IMemoryStore` yourself:

Memory Indexer provides the `IMemoryStore` interface for custom storage implementations.

```csharp
using MemoryIndexer.Utilities;

public class MyPostgresStore : IMemoryStore
{
    public async Task<MemoryUnit> StoreAsync(MemoryUnit memory, CancellationToken ct)
    {
        memory.PrepareForStore();   // Extension: sets Id, CreatedAt, UpdatedAt
        memory.ValidateForStore();  // Extension: validates required fields

        // Your storage logic here
        await _db.Memories.AddAsync(MapToEntity(memory), ct);
        await _db.SaveChangesAsync(ct);
        return memory;
    }
    // ... implement other IMemoryStore methods
}

// Register your custom store
services.AddSingleton<IMemoryStore, MyPostgresStore>();
services.AddMemoryIndexer(options => options.Embedding.Dimensions = 1536);
```

See [Custom IMemoryStore Implementation Guide](docs/GUIDES.md#custom-imemorystore-implementation) for complete patterns including hybrid PostgreSQL+Qdrant setups.

**Moving to a new store**: `MemoryStoreMigrator.MigrateAsync(source, destination)` copies every user's memories
(or only the `userIds` you pass), skips memories the destination already has, and reports per-memory failures in the
result. Cancellation and any other failure throw.

**Your own embedding model**: derive from `CachedEmbeddingServiceBase` and implement `GenerateSingleEmbeddingAsync`
(plus `Dimensions` and `CacheKeyPrefix`) to get caching and batching for free; register it as the `IEmbeddingService`.
The bundled MCP server's local embedder is built this way.

## Documentation

| Document | Description |
|----------|-------------|
| [Architecture](docs/ARCHITECTURE.md) | System design, 3-axis model, tier/type details |
| [Intelligence](docs/INTELLIGENCE.md) | Conflict resolution, adaptive retrieval, graph traversal |
| [Evaluation](docs/EVALUATION.md) | KPIs, NIAH tests, multi-needle scenarios |
| [Health](docs/HEALTH.md) | Health checks, Kubernetes probes |
| [Benchmarks](docs/BENCHMARKS.md) | Performance measurements |
| [Quality Benchmarks](docs/QUALITY-BENCHMARKS.md) | The public benchmark that measures recall quality (LongMemEval, retrieval only) |
| [Guides](docs/GUIDES.md) | Configuration, custom storage, usage patterns |
| [Roadmap](docs/ROADMAP.md) | Feature timeline and status |

## Research Foundation

Built on cutting-edge memory research:
- **MemGPT**: OS-inspired virtual memory paging
- **Mem0/Mem0g**: Graph-based memory networks
- **H-MEM**: Hierarchical memory with index routing
- **Cognitive Psychology**: Atkinson-Shiffrin, Baddeley, Tulving models

## License

MIT License - see [LICENSE](LICENSE) for details.

---

**Built by [iyulab](https://github.com/iyulab)**
