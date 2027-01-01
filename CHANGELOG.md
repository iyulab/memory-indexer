# Changelog

All notable changes to Memory Indexer are documented here.

## [v0.43.0] - 2027-01-01

### Added
- **An answer is remembered with its question: `RememberAsync(…, inReplyTo:)`.** "No." to "Do you have any allergies?" was dropped as small talk, and
  kept with a `type` it could not be found or understood. The memory now reads `No. (in reply to: Do you have any allergies?)`, so the question finds it; of a
  long message only the last question is kept. MCP: `inReplyTo` on `store_memory`. A custom `IMemoryClassifier` sees it as `ClassificationContext.InReplyTo`
  and `AnswersQuestion`. **Breaking** for implementers and mocks of `IMemoryService`, and for callers that pass `cancellationToken` by position: the
  parameter comes before it.

### Changed
- A turn that is only «아니요», «아니», «아니오» or «아뇨» and answers nothing is small talk, as "no" and «네» already were.

### Documentation
- **The README shows how well recall finds the right memory, next to plain vector search and BM25**, before the library's own speed: all 470 answerable LongMemEval_S questions instead of 30, with intervals and the question types where the ranking adds nothing. `docs/QUALITY-BENCHMARKS.md` adds BEAM.
- **A section on treating recalled memory as untrusted text**, in the README and `docs/GUIDES.md`: pass it as data, keep its source, remove a bad source with `ForgetSourceAsync`. The injection detector runs only where you call it.

### Dependencies
- Re-pinned third-party packages: `Microsoft.Data.Sqlite` 11.0.0 -> 11.0.1, `Microsoft.Extensions.AI.Abstractions` 11.0.0 -> 11.1.0, `Microsoft.Extensions.Caching.Memory` 11.0.0 -> 11.0.1, `Microsoft.Extensions.DependencyInjection.Abstractions` 11.0.0 -> 11.0.1, `Microsoft.Extensions.Logging.Abstractions` 11.0.0 -> 11.0.1, `Microsoft.Extensions.Options` 11.0.0 -> 11.0.1, `Microsoft.Extensions.VectorData.Abstractions` 11.0.0 -> 11.1.0, `ModelContextProtocol` 2.4.0 -> 2.5.0, `OpenTelemetry` and its hosting, HTTP, console and OTLP packages 1.21.0 -> 1.22.0, `System.Numerics.Tensors` 11.0.0 -> 11.0.1.

## [v0.42.0] - 2026-12-08

### Added
- **What one message said can be forgotten: `IMemoryService.ForgetSourceAsync(userId, sourceRef)`.** It permanently deletes the memories
  stored with that `sourceRef` in every session and namespace, what was made from them, and the profile facts only that message stated,
  and returns how many went. A summary or merge of several messages goes whole; a fact another message stated too stays; when the
  current value of a fact goes, the value before it is current again. MCP: the tool `forget_source`, and `sourceRef` on `store_memory` and
  `extract_facts`. Not found by source: a turn that repeated a stored one word for word, and summaries, backups and profile facts stored
  by earlier versions. Profile snapshots that hold a fact the message stated are deleted whole.
  **Breaking** for implementers: `IMemoryService` gains this member and `IArchiveStore` gains `RemoveSourceAsync`.
- **A memory made from others names their sources: `MemoryUnit.SourceRefs`.** Merges, summaries, session summaries, reflections, backups,
  combined duplicates and promoted buffer turns lost the `sourceRef` of what they were made from. `AddSourceRefs` does it for a memory an
  application makes itself. Profile facts have `SemanticStoreEntry.SourceRefs` (from `FactExtractionContext.SourceRef`), exported too.

### Changed
- **Breaking by observation**: **a new value of a profile fact no longer carries the old value's metadata.** `ArchiveAndUpdateAsync` and
  `CreateSupersedingVersion` copied all of it, so the new value kept the old one's `object`, entities and evidence. Only `subject` and
  `predicate` stay; the rest is on the old version. Migration: set other metadata on the new entry again.
- **Breaking by observation**: **a merge, summary, split or reflection stays in the namespace and scope of the memories it is made from.** It was
  stored in no namespace and in session scope, so a namespace recall missed it, and `ForgetSessionAsync` deleted one made from
  user-scoped memories. Memories of different namespaces give one in none; of different scopes, the widest.
- **Breaking by observation**: **`ForgetSessionAsync` also removes every memory made from one of the session's**, so a merge, summary or
  reflection that mixes them with user-scoped or other sessions' memories goes whole. One in user scope
  would have kept the session's text. Nothing to migrate.
- **Breaking** for code compiled against `SimpleMemoryService` or `ConflictResolutionTools`: their constructors take more services. Migration:
  recompile; code that creates `ConflictResolutionTools` itself passes an `IMemoryPrimitives`.

### Fixed
- **A profile fact archived by a retention policy keeps its metadata, sessions, version and embedding**; they were dropped.
- **The backup a correction makes stays in the memory's namespace and scope**, so forgetting the namespace removes it.
- **Forgotten and deleted text does not come back.** The turns waiting for the next session summary were kept in the process, so after
  `ForgetUserAsync`, `ForgetSessionAsync` or a delete the summary wrote their text into the store again. Forgetting and deleting now
  take them out of working memory and that state, and the two forget calls drop buffered turns. `ForgetUserAsync` also deletes the
  user's profile snapshots. A promotion, summary, merge, fact extraction or retention run already under way is waited for: it stored the text after the
  forget had returned. `OptimizedRecallService` no longer answers from its cache with a memory that is gone. **Breaking** for implementers of `IShortTermMemoryOrchestrator`: add `RemoveMemories(userId, match)`.
- **`ForgetNamespaceAsync` removes the whole namespace.** It deleted the results of a search (at most 10,000), and left locked and
  soft-deleted memories. It now lists the store and removes them too, as `ForgetSessionAsync` does, with every memory made from one.
- **Buffered turns put back after a failed promotion count toward the turn threshold again**; the count had been reset.
- **The MCP tool `extract_facts` says that it writes.** It declared `ReadOnly` while it stores the certain facts in the user's profile,
  so a client that never asks before a read let it write. **Breaking by observation**: such a client now asks.

## [v0.41.0] - 2026-12-01

### Added
- **Every MCP tool declares its safety hints.** All 94 tools now carry `ReadOnly`, `OpenWorld` and, for the 24 that write, `Destructive`
  and `Idempotent` in `tools/list`, so a client's approval policy reads the server instead of guessing from a tool's name. 70 tools
  only read; 24 change state, of which 13 overwrite, merge or remove what was there (`delete_memory`, `update_memory`,
  `apply_retention_policy`, `import_memories`, `clear_knowledge_graph`, ...). None is open-world: the tools work on the server's own
  store and process state. Recall's access-count bookkeeping is not counted as a modification. A fact pins the writers and the
  destructive ones by name, so a new tool has to be classified on purpose.

### Changed
- **Token estimates count Korean, code and JSON at their real weight.** `ApproximateTokenCounter` and the SDK's budget
  monitor, compressor, summarizers and promotion service now charge each kind of character at its own ratio fitted to
  o200k_base (Hangul 1.35 characters per token, Latin letters 7, punctuation 1.25 …). The SDK services counted four characters
  per token for everything — Korean at about 0.4 of the real count, so budgets and the rolling and session summary thresholds
  were reached at about 2.5 times the intended tokens — and the counter charged one token per Hangul character (1.17 of the
  real count) and four characters per token elsewhere. **Breaking** (observable counts): budgets fill, summaries trigger and
  `Truncate` cuts at different points.

- **The MCP server's `store_memory` and `recall_memory` are the SDK's remember and recall.** `store_memory` went to a
  separate store path that never classified: every turn was stored as `episodic` at importance 0.5, small talk included.
  It now goes through `IMemoryService.RememberAsync` — classified, small talk dropped (the result says so, with no id).
  `type` and `importance` are optional and, when given, override the classifier as in the SDK. `recall_memory` ranks with
  `IMemoryPrimitives.RetrieveAsync`, the SDK's ranking, instead of a scorer that recorded every candidate's access before
  scoring it (so recency was "just now" for all of them and `occurredAt` had no effect). **Breaking** for MCP clients:
  an untyped turn's stored type and importance, and scores (now 0–1).
- **Recency reads when a memory happened, not when it was last recalled.** It took the last access when there was one,
  so a recall reordered the next: the first recall ranked the later of two statements first, recorded access to both,
  and the same recall then ranked the earlier one first. `occurredAt` (or the store time) is now the only input.
  **Breaking** (ranking). Measured with bge-m3 against 0.40.0: LongMemEval_S knowledge-update and temporal-reasoning
  (`occurredAt` + `asOf`) and BEAM 100K give identical top-10 lists (40/40 and 355/355) — both recall once per question, so
  only a repeated recall sees the difference.
- **`IMemoryService.RememberAsync` returns the stored memory** (`null` when it was dropped as small talk) and takes the
  caller's `importance` and `metadata`. **Breaking** for implementers of `IMemoryService`; a caller that awaited the
  `Task` compiles unchanged (recompile — the return type changed).
- **Korean small talk is dropped like English** («고마워요!», «네, 알겠습니다») — whole-word forms only, so a turn that also
  carries information is kept. Small talk is bounded by words instead of an English-calibrated token count, which
  rejected a two-word Korean acknowledgement before the word rule ran.

### Removed
- **Breaking: `ApproximateTokenCounter(double charsPerToken)`** — the per-kind ratios replace the single Latin ratio.
  Migration: `new ApproximateTokenCounter()`.
- **Services `AddMemoryIndexer()` registered that nothing used, and the README claims they backed.** **Breaking** (public
  types): `IAuthorizationService` / `DefaultAuthorizationService` (with `Permission`, `AuthorizationResult`, `BuiltInRoles`)
  and `IAuditLogger` / `InMemoryAuditLogger` (with `AuditEvent`, `AuditAction`, `AuditOutcome`, `AuditSeverity`,
  `AuditLogQuery`, `AuditStatistics`) — no store or recall path asked them, so the SDK README's «complete tenant isolation»
  was not true; `TenantInfo.Roles` / `Permissions`, which only the authorization service read; `IContextOptimizer` /
  `ContextWindowOptimizer` (with `ContextOptimizationOptions`, `HyDEResult`, `ExpandedChunkResult`,
  `ContextOptimizationResult`) — no caller, and the `memory_context_optimize` tool the README listed never existed;
  `InstrumentedMemoryService` — a decorator nothing resolved. Migration: none of these did anything on their own; code
  that resolved one keeps its own implementation. The SDK README now says what is opt-in (security tools,
  evaluators) and lists the MCP tools by registration call.

### Fixed
- **No `fail` log on a store without a completion service.** The conflict detector asked the unconfigured completion
  service, logged the refusal as an error with a stack trace, and added the memory anyway; without a completion service
  it now adds without asking (`LlmConflictDetector` accepts a null service).

### Dependencies
- .NET runtime packages 10.0.12 -> 10.0.13 (`Microsoft.Extensions.*`, `Microsoft.Data.Sqlite`, `System.Numerics.Tensors`, `Microsoft.AspNetCore.SpaProxy`) — the servicing band LMSupply's next release requires.
- `ModelContextProtocol` / `.AspNetCore` 2.2.0 -> 2.3.0, OpenTelemetry 1.15.x -> 1.20.1 (SDK, exporters, hosting, HTTP instrumentation).
- Re-pinned third-party packages: 7 .NET servicing pins (Microsoft.AspNetCore, Microsoft.Data, Microsoft.Extensions, System.Numerics) 10.0.13 -> 10.0.14 (the 10.0.14 security servicing release); `Microsoft.SourceLink.GitHub` 10.0.402 -> 10.0.403.
- Re-pinned third-party packages: `ModelContextProtocol` 2.3.0 -> 2.3.1.
- Re-pinned third-party packages: `ModelContextProtocol` 2.3.1 -> 2.4.0, `OpenTelemetry.Instrumentation.Http` 1.20.1 -> 1.20.2.
- Re-pinned third-party packages: `System.Numerics.Tensors` 10.0.14 -> 11.0.0 (the floor the next `LMSupply.Embedder` / `LMSupply.Generator` declare).
- Re-pinned third-party packages: `OpenTelemetry` 1.20.1 -> 1.21.0, `OpenTelemetry.Exporter.Console` 1.20.1 -> 1.21.0, `OpenTelemetry.Exporter.OpenTelemetryProtocol` 1.20.1 -> 1.21.0, `OpenTelemetry.Extensions.Hosting` 1.20.1 -> 1.21.0, `OpenTelemetry.Instrumentation.Http` 1.20.2 -> 1.21.0.
- **Breaking: the `Microsoft.Extensions.*` 11 line.** Re-pinned `Microsoft.Extensions.DependencyInjection.Abstractions` 10.0.14 -> 11.0.0, `Microsoft.Extensions.Logging.Abstractions` 10.0.14 -> 11.0.0, `Microsoft.Extensions.Options` 10.0.14 -> 11.0.0, `Microsoft.Extensions.Caching.Memory` 10.0.14 -> 11.0.0, `Microsoft.Extensions.AI.Abstractions` 10.11.0 -> 11.0.0, `Microsoft.Extensions.VectorData.Abstractions` 10.11.0 -> 11.0.0, `Microsoft.Data.Sqlite` 10.0.14 -> 11.0.0. The packages keep their `net10.0` target; on a .NET 10 runtime an app now loads the 11.0 builds of `System.Text.Json`, `System.Diagnostics.DiagnosticSource` and the other packages these depend on, app-local over the runtime's own. Migration: a consumer that pins any of these at 10.x directly gets NU1605 on restore - move those pins to 11.0.0 in the same change.

## [v0.40.0] - 2026-10-18

### Added
- **A recalled memory says where it came from: `MemoryUnit.SourceRef` and `MemoryUnit.DerivedFrom`.** `RememberAsync(…,
  sourceRef)` / `EncodeRequest.SourceRef` take the caller's message or turn id and a recalled memory hands it back; a summary,
  a merge or a reflection lists the memories it was made from (`DerivedFrom`, read from the `summary_of` / `merged_from` /
  `source_ids` metadata those already wrote). Both live in `Metadata`, so every store keeps them with no schema change.
  **Breaking** for implementers of `IMemoryService` (one more optional parameter before `cancellationToken`).

### Changed
- **Recall no longer favours a long memory for containing the query's words because it is long.** The keyword part of the
  combined score counted each query word a memory contains, whatever its length, so a long answer that mentions most
  words outranked a short statement that is the answer. A contained word now counts by BM25's term-frequency and length
  factor (`k1` 1.2, `b` 0.75, relative to the candidates' average length), capped at its old value — an average-length
  memory scores as before. Measured with bge-m3: BEAM 100K NDCG@10 +0.013 [+0.007, +0.019]; LongMemEval_S (120 questions)
  NDCG@10 +0.007 [−0.005, +0.020], no type significantly lower.

### Fixed
- **A promoted fact no longer erases what the profile already held under its key.** Fast-track promotion wrote every fact with
  `IArchiveStore.SetAsync`, so a fact that replaced an earlier one left no history (`GetHistoryAsync` returned only the new
  value) and the same fact promoted again reset its confirmation count to 1. A different value now supersedes the current one
  through `ArchiveAndUpdateAsync` (the earlier value stays, inactive, with its `ValidTo`), and the same value is a confirmation
  (`ConfirmAsync`).
- **Forgetting a user (`ForgetUserAsync`) removes the user's profile too.** The facts promoted into `IArchiveStore` survived
  the GDPR deletion and stayed readable through the profile and conflict APIs. **Breaking** for implementers of
  `IArchiveStore`: `RemoveAllAsync(userId)` is new.
- **The profile (`IArchiveStore`) is kept in the configured memory store, so it survives a restart.** It lived in a
  process-local dictionary, so with the SQLite or VectorStore store every promoted fact, confirmation and version history
  was lost when the process stopped. Each entry is now a memory under the user key `ArchiveUserKey.For(userId)` — every store
  partitions by user, so profile entries never appear in the user's recall — and fact validation during promotion sees the
  profile's active entries, so a fact that contradicts the profile is detected. A read's time is kept (at most one write per
  entry per hour), as retention and decay read it. **Breaking**: `ArchiveStoreService`'s constructor takes the `IMemoryStore`
  first; for implementers of `IArchiveStore`, `GetStatsAsync` and `HasProfileAsync` replace the
  synchronous `GetStats` and `HasProfile`. **Breaking** for code that enumerates `IMemoryStore.GetUserIdsAsync`: profile keys
  are listed there — skip them with `ArchiveUserKey.IsArchiveKey` (a store migration keeps copying them, which carries the
  profiles).

### Removed
- **Breaking: the memory lineage tracker (`IMemoryLineageTracker`, `InMemoryLineageTracker` and their event, option and
  enum types).** It was registered by `AddMemoryIndexer()` but nothing recorded into it, so every lineage query answered
  empty. Where a memory came from is now on the memory itself — `MemoryUnit.SourceRef` and `MemoryUnit.DerivedFrom` above.
- **Breaking: the virtual context manager (`IVirtualContextManager`, `VirtualContextManager`, `VCMOptions` and their
  result, state and enum types — `VirtualContextState`, `EvictionResult`, `ConsolidationResult` in `MemoryIndexer.Interfaces`,
  `TierMigrationResult`, `SessionEndResult`, `ContextUsageStatistics`, `ContextActionRecommendation`, `ContextSaturationLevel`).**
  It was registered by `AddMemoryIndexer()` but used by nothing in the library, and it held one conversation's paging state in
  a singleton, so a process could page for only one conversation. The `MemoryIndexer:VCM:WorkingMemory` and
  `MemoryIndexer:VCM:SemanticStore` sections keep working; the other `MemoryIndexer:VCM` settings are no longer read.
- **Breaking: `IScopeManager` keeps only `ResolveScopeAsync`.** The topic-tracking members (`CurrentState`, `InitializeAsync`,
  `RecordTurnAsync`, `DetectTopicChangeAsync`, `GetCurrentTopicId`, `FilterByScope`, `EndSessionAsync`, `GetStatistics`),
  `ScopeState`, `ScopeResolution`, `ScopeBoundaryType`, `ScopeStatistics` and `ScopeManagerOptions` (`MemoryIndexer:ScopeManager`)
  are gone — nothing in the remember/recall path read them since topic tracking stopped running there in 0.38.0. `ScopeManager`
  is stateless and its constructor takes only the logger. Migration: an implementer of `IScopeManager` keeps only
  `ResolveScopeAsync`.

## [v0.39.0] - 2026-10-17

### Added
- **A recall hands back its scores: `MemoryContext.Ranked`.** Every recalled memory with its retrieval score, highest first —
  the combined score (the weighted average of the parts) and the parts themselves (`RetrieveResult.Breakdown`: semantic,
  keyword, recency, importance) — so a consumer can apply its own threshold or ordering. The scope groups are unchanged.
- **An imported turn keeps the time it was said: `RememberAsync(…, occurredAt)` and `EncodeRequest.OccurredAt`.** A
  conversation brought in from a log, or a batch indexed after the fact, used to become «now» — recency, «newer wins»
  conflict resolution and date ordering then read the import order instead of when things were said. The given time becomes
  the memory's `CreatedAt`; `UpdatedAt` records when it was stored. **Breaking** for implementers of `IMemoryService`: the
  method has a new optional parameter before `cancellationToken` (callers that name their arguments are unaffected in
  source, but a package compiled against 0.38.0 needs a rebuild — IronHive.Agent.Memory 0.65.0 does; take IronHive.Agent 0.66.0
  with this release).
- **A recall can be asked as of a past day: `RecallAsync(…, asOf)` and `RetrieveRequest.AsOf`.** Memories that happened
  after it are left out and recency is measured back from it (an access recorded later does not count) — a question with its
  own date, such as a benchmark's `question_date` or a replayed conversation, sees what was known then. **Breaking** for
  implementers of `IMemoryService`, as above.
- **The MCP `store_memory` tool takes the time the content was said: `occurredAt` (ISO 8601).** A time it cannot read is
  refused with a message rather than stored as now. `MemoryService.StoreAsync` has the same `occurredAt` parameter, before
  `cancellationToken` (**Breaking** for positional callers).

## [v0.38.0] - 2026-10-17

### Fixed
- **`RememberAsync` embeds a turn once.** 0.37.0 said so, but that fix covered only the duplicate check and the store: the
  scope manager embedded every remembered turn a second time to track topics, and its result (a topic id) was neither
  stored nor read on this path. `RememberAsync` and `EndSessionAsync` no longer drive the scope manager, so ingesting a
  conversation costs half the embedding calls it did in 0.37.x — and one user's session no longer resets the topic state
  another user's turns were recorded in (the manager is one singleton). `IScopeManager.ResolveScopeAsync` no longer requires
  `InitializeAsync` (it reads only the type and importance it is given).
- **A memory similar to an earlier one is stored linked to it on the `EncodeAsync` path too.** The duplicate check's
  `AddWithRelation` (the default action for a similar, not identical, memory since 0.36.0) stored the memory without the
  link; it now carries `RelatedMemoryId`, `RelationshipType: similar` and `SimilarityScore` in its metadata, as the
  `IMemoryService.StoreAsync` path already did.
- **Two MCP tools were both named `should_reflect`.** `WithAllMemoryIndexerTools()` registered the user-insight check
  (`MemoryReflectionTools`) and the session check (`SelfEditingMemoryTools`) under one name, so a client could reach only
  one. **Breaking:** the session check is now `should_reflect_on_session`.
- **A model's JSON that does not read is asked for once more, and a failure says so.** Fact extraction, fact validation,
  knowledge extraction and conflict analysis cut the reply from its first `{` to its last `}`: a reply with a trailing comma,
  a quoted number, two objects, or one cut off before it closed read as «no facts» / «new memory» with nothing to tell it
  apart from a real empty answer — and the prompts' own format examples were not valid JSON (`"confidence": 0.0-1.0`), so a
  small model that copied them failed every time. The reply's first complete object is read (fences and surrounding text
  ignored, trailing commas and quoted numbers accepted); one that still does not read is requested again with the reason,
  then logged as a warning, and the result's `Reasoning` carries the parse error. The examples are valid JSON.
- **`docs/EVALUATION.md` describes the NIAH haystack the runner builds** (ten fixed filler sentences unless you pass
  `HaystackContent`), not «~100K tokens from Project Gutenberg». **Breaking:** `FalseMemoryOutcome.ContradictionDetected`
  is `BothRecalled` — both facts came back, and nothing had detected a contradiction.

### Added
- **`TextCompletionOptions.ResponseFormat` (`CompletionResponseFormat.Text` / `Json`).** The library sets `Json` on every
  request it reads as JSON; an `ITextCompletionService` that can constrain its output (a JSON response format) should honour
  it, and one that cannot may ignore it. The bundled OpenAI and Ollama services send `response_format: json_object` and
  `format: "json"`.

### Changed
- **Breaking: an old memory that matches is no longer ranked out by recency.** `RetrieveAsync` weighs recency at 0.2, and
  it decayed over a day (`exp(−hours/24)`: a week-old memory scored ≈0), so a fresh memory that barely matched ranked level
  with a much closer one from last month. Recency now halves every `Search.RecencyHalfLifeDays` (default 30).
- **Breaking: a candidate is no longer cut by vector rank before it is scored.** The reranking stage kept twice the limit
  (with the default pass-through reranker: the vector order), so a memory the vector ranked third for a limit of one never
  had its keyword and importance scores counted. Every searched candidate is now scored; the combined score takes the limit.
- **Breaking: a query's common words no longer decide the keyword part of the score.** It was the share of the query's words a
  memory contains, so words most memories share («my», «you», «lately») counted as much as the one word that identified the
  answer, and long memories won by containing more of them. Each query word is now weighted by how few of the searched
  candidates contain it (the BM25 inverse document frequency over the candidates — no stopword list, any language).
- **Breaking: the default weights are semantic 0.6, keyword 0.2, recency 0.1, importance 0.1** (were 0.4 / 0.2 / 0.2 / 0.2).
  With the stored importance (type, length, pronouns) at 0.2 a long, generic turn outranked the short one that answered; on
  LongMemEval with a real embedder the old defaults ranked single-session preference questions below plain cosine order. The
  defaults now live only on `RetrievalWeights` — a request that sets some weights gets these for the rest (it got
  0.4 / 0.2 / 0.2 / 0.2 before).
- **Breaking: `RetrieveRequest.MinScore` filters the vector similarity once.** It also filtered the combined score, which
  dropped close matches whose recency or keyword part was low (semantic 0.5, keyword 0, an old memory: 0.28 < 0.3).

### Removed
- **Breaking: `RetrieveRequest.EnableDAT`.** Nothing read it; weights come from `Weights` or the configured defaults.

## [v0.37.1] - 2026-10-16

### Fixed
- **`ForgetSessionAsync` removes every Session- and Topic-scoped memory of the session.** It collected them with a search
  (wildcard query, at most 10,000 results), so a larger session, or a memory the search did not return, survived «forget».
  The memories are now listed from the store — locked and soft-deleted ones included — and permanently deleted, as
  `ForgetUserAsync` already does. User-scoped memories and other sessions are kept, as before.

## [v0.37.0] - 2026-10-16

### Fixed
- **Remembering a new memory embeds its content once, not twice.** With deduplication on (the default), the duplicate check
  embedded the content to compare it with recent memories and `EncodeAsync` then embedded the same text again to store
  it. The check's embedding is now reused, which halves the embedding calls of ingesting a conversation.

### Added
- **`DuplicateCheckResult.ContentEmbedding`** — the embedding the check computed for the content (null when it decided
  without one), for a caller of `IDeduplicationService` that stores the content next.

## [v0.36.0] - 2026-10-16

### Fixed
- **Breaking: `RememberAsync` keeps every memory that is not identical to a recent one.** The default deduplication compared
  each new memory with the user's 20 newest (all sessions) and, by similarity alone, skipped it, merged it into the older
  one, or **replaced the older memory's content with it**. The thresholds are on a `(cos + 1) / 2` scale, so «Update» fired
  at a raw cosine of 0.5 — two turns of one conversation clear that routinely. Measured on LongMemEval_S (30 questions,
  14,990 chat turns, bge-m3): the default kept 12.6 % of the turns and recall fell to session R@5 0.556 (0.931 with
  deduplication off). Now only content identical to a recent memory (ignoring case and whitespace) is skipped; similar
  content is stored with a relation to the memory it resembles. Migration: to keep merging and updating by similarity,
  set `DeduplicationOptions.ActOnSimilarity = true` — and calibrate the thresholds for your embedder.

### Changed
- **`EmbeddingGeneratorEmbeddingService` says why the dimension is needed up front.** Its XML doc and the error for an
  unknown dimension now state that the dimension sizes the memory stores' vector schema, so it is fixed when the service
  is created (a host that picks its model at run time passes the dimension its stores are built with); the model itself
  may change as long as its vectors keep that size.

## [v0.35.0] - 2026-10-15

### Added
- **Memory Indexer takes a `Microsoft.Extensions.AI` embedding generator directly.** `AddMemoryIndexer(...)
  .WithEmbeddingGenerator(queriesServiceKey)` embeds with the container's `IEmbeddingGenerator<string, Embedding<float>>`
  (OpenAI, Azure OpenAI, Ollama, LMSupply, IronHive) — no `IEmbeddingService` to write; it replaces any embedding service
  registered before it. A keyed generator embeds recall queries (an asymmetric model's query side); without one the
  documents generator does. `EmbeddingGeneratorEmbeddingService` is the same thing without DI. The dimension is the
  generator's (`EmbeddingGeneratorMetadata.DefaultModelDimensions`) or the one passed; neither known, or the two
  disagreeing, throws; batches are one generator call and a short result or a vector of another size throws.
  `MemoryIndexer` now references `Microsoft.Extensions.AI.Abstractions` (it was already in the dependency closure).
- **`VectorStoreMemoryStore` stores memories in any Microsoft.Extensions.VectorData database** — Qdrant, PostgreSQL
  (pgvector), Azure AI Search and the other connectors — through the connector's `VectorStore`, with the embedding
  dimension set in `VectorStoreMemoryStoreOptions.Dimensions` (also `CollectionName`, `DistanceFunction`, `PageSize`).
  Rows are `MemoryRecord`s (enums by name, times as UTC ticks, metadata as JSON plus `key=value` entries); every filter runs
  in the database; search scores are the cosine similarity of the stored vectors, as in the other stores. Counts, the user
  list and bulk deletes walk the matching records page by page. The collection is created on first use (a read before
  any write used to fail on Qdrant with «collection not found»). A memory without an embedding is stored with a
  placeholder vector and `MemoryRecord.HasEmbedding = false`, which every search filters out — Qdrant refuses a point
  without a vector, and the library stores some memories (imports, summaries, backups) before or without embedding them.
  The store contract runs on a real Qdrant (`CommunityToolkit.VectorData.Qdrant` 1.0.1, Testcontainers).
- **`MemoryIndexer:Storage:Type` = `VectorStore` and `WithVectorStore(collectionName)`** register that store on the
  `VectorStore` the application registered (collection `MemoryIndexer:Storage:CollectionName`, default `memories`;
  dimension as for SQLite). Without one, resolving the store fails with a message that names it.

### Dependencies
- `Microsoft.Extensions.VectorData.Abstractions` 10.6.0 → 10.11.0 (the maintained connectors require 10.8.2 or later).

### Documentation
- **`docs/QUALITY-BENCHMARKS.md` names the public benchmark for recall quality**: LongMemEval, retrieval only
  (session- and turn-level Recall@k / NDCG@10, by question type), and what no public benchmark isolates.

### Changed
- **Breaking** — **one vector size: the built-in stores take it from the embedding service.** The SQLite and
  VectorData stores used `MemoryIndexer:Storage:VectorDimensions` (default 768, or `Embedding:Dimensions` when 0) while the
  embedder reported its own `IEmbeddingService.Dimensions` — two settings for one number, and a third with a
  `Microsoft.Extensions.AI` generator; a mismatch failed at the first write. The stores now read
  `IEmbeddingService.Dimensions`, so a store cannot be resolved without an embedding service. `StorageOptions.VectorDimensions`
  is removed, and a configuration that still sets `MemoryIndexer:Storage:VectorDimensions` stops the host at startup
  naming where the size comes from. `Embedding:Dimensions` stays the size of the built-in embedders (Mock, the MCP
  server's local model). Migration: delete `Storage:VectorDimensions`; with your own embedding service, its `Dimensions`
  is the size.
- **`MemoryUnit` no longer carries Microsoft.Extensions.VectorData attributes** (`[VectorStoreKey]`, `[VectorStoreData]`,
  `[VectorStoreVector(1024)]`). Nothing read them, and the vector attribute fixed a 1024 dimension in code; the schema is now
  `MemoryRecord.CreateDefinition(dimensions, …)`. Code that used `MemoryUnit` as a VectorData record type maps through
  `MemoryRecord.From` / `ToMemory` instead.
- **Breaking** — **one setting per concept for the Short tier capacity and the Long → Archive gate.** The Short tier's
  session cache (`IShortTermMemory`) had its own capacity (`MemoryIndexer:VCM:WorkingMemory:Capacity`, default 7) next to the
  tier limit the store enforces (`MemoryIndexer:WorkingMemory:Capacity`, default 9), and the Long → Archive promoter read
  its confidence/confirmation gate from `MemoryIndexer:VCM:SemanticStore` while the tier manager read
  `MemoryIndexer:ArchivePromotion` — setting one left the other path on its default. Now `WorkingMemory:Capacity` sizes
  both (the cache follows the tier: 9 by default, was 7) and `ArchivePromotion` is the only gate. A configuration that
  still sets one of the three old keys stops the host at startup naming the new key. Migration: move those keys;
  `MemoryIndexer.Services.WorkingMemoryOptions` is now `WorkingMemoryCacheOptions` (no `Capacity`);
  `SemanticStoreOptions` loses `MinConfirmationCount`/`MinConfidenceThreshold`; `ShortTermMemoryService` and
  `LongTermPromoterService` take `IOptions<MemoryIndexerOptions>` for the values that moved.

## [v0.34.0] - 2026-10-14

### Changed
- **Breaking** — **`AddMemoryIndexer()` runs the configuration rules at startup.** The registered `IConfigurationValidator`
  (ranges, consistency between settings) was registered but never called, so a value out of range surfaced later, if at
  all. Now an error stops the host with an `OptionsValidationException` naming each setting
  (`MemoryIndexer:Storage:VectorDimensions: Vector dimensions must be positive (current: 0, expected: > 0)`), and a
  warning is logged. The defaults pass. Migration: a host that started with an out-of-range value now fails at start —
  fix the value the message names, or register your own `IConfigurationValidator` before `AddMemoryIndexer()`.

### Added
- **`AddMemoryIndexerObservability()` exports the evaluation metrics.** They were recorded on the `MemoryIndexer.Evaluation`
  meter, which it did not subscribe. `MemoryIndexerTelemetry.MeterNames` lists every meter the packages record on (for a
  host that wires OpenTelemetry itself), `MemoryIndexerTelemetry.EvaluationMeterName` the evaluation one.

### Documentation
- **The guides under `docs/` now compile against the current API, and are checked on every build.** They showed
  `.ValidateOnStart()` on `AddMemoryIndexer()` (the rules now run at startup — above), `Embedding.ApiKey` (the key belongs to your `IEmbeddingService`), `AddHealthCheckPublisher()` (health results are
  not metrics), graph and store calls without the user id, `ArchiveStoreOptions` (`SemanticStoreOptions`) and
  configuration sections that do not bind.

## [v0.33.0] - 2026-10-12

### Changed
- **Breaking** — **`SearchOptions.MaxLimit` caps a hybrid search.** A request whose `Limit` is larger than `MaxLimit`
  (default 100) now returns at most `MaxLimit` results. Before, the option was range-checked and then used by nothing.
  Migration: a caller that needs more results than 100 raises `MaxLimit`.

### Removed
- **Breaking** — **`StorageOptions.CollectionName`.** Nothing read it: the SQLite store uses fixed table names and the
  in-memory store has none. Migration: delete the property from configuration; a `MemoryIndexer:Storage:CollectionName`
  key is now ignored by the binder, as it was in effect before.
- **The `deploy/` directory** (Dockerfile, docker-compose, Kubernetes manifests, production checklist) and
  `samples/appsettings.qdrant-production.json`. They configured a Qdrant storage type and an Ollama embedding provider
  that the library does not have: neither `Storage:Type = Qdrant` nor `Embedding:Provider = Ollama` binds (the Ollama value
  was removed in 0.30.0), so a host configured from them failed at startup. Storage is `InMemory` or `SqliteVec`, or
  your own `IMemoryStore`; the docs no longer list Qdrant as built in.

### Dependencies
- Test-only: `Iyu.Conventions.Testing` 0.7.0. The options roster names `ConfigurationValidator` as a validator, so an option
  only it reads is reported unread, and the completion request (`TextCompletionOptions`) is checked the other way round:
  every field is filled by the library.

## [v0.32.0] - 2026-10-11

### Fixed
- **Every MCP tool class `WithAllMemoryIndexerTools()` registers can now be built from `AddMemoryIndexer()`.**
  `AdvancedMemoryTools`, `AdaptiveRetrievalTools` and the reflection and self-correction tools were listed, but their tool class
  could not be built, because `AddMemoryIndexer()` did not register what they need. It now registers `IReflectionEngine`, `IMemorySelfCorrector`, `ITieredRetrievalStrategy`
  (`TieredMemoryRetriever`) and `DuplicateDetector`. `ProfileEvolutionTools` now carries `[McpServerToolType]`, so
  `WithToolsFromAssembly` finds it.
- **The default in-memory store applies every `MemoryFilterOptions` filter.** `InMemoryMemoryStore.GetAllAsync` ignored
  `Tiers`, `Scopes` and `MetadataFilter`. It now uses the shared `MemoryStoreExtensions.ApplyFilter`, which also gained the
  `Namespace` filter.
- **Tiered recall returns only the requesting user's working memories.** Before, the Short tier returned every working
  memory held in the process.
- **The `check_duplicate` tool gives the same verdict as storing a memory.** It now uses the registered
  `IDeduplicationService` and its `Deduplication` options. With `Deduplication.Enabled = false`, it reports «not a duplicate»,
  as the write path does.

### Changed
- **Breaking** — **`MemoryStoreMigrator.MigrateAsync` with no `userIds` migrates every user the source store holds.** Before,
  it returned `Skipped`, although its documentation said it discovered users.
- **Breaking** — **a cancelled or failed migration throws.** It no longer returns a result with `Status` `Cancelled` or
  `Failed`, and those two `MigrationStatus` values are removed; the remaining values keep their numbers. A memory that fails
  to copy is still counted in `TotalFailed`, and the run continues.
  Migration: catch `OperationCanceledException` and other exceptions where you checked `Status`.
- **The packages from this repository depend on each other at exactly the same version** (`[x.y.z]`), not a floor.
  A consumer that moves one of them while a family member it depends on resolves at an older version now gets restore warning NU1608 naming
  the pair (an error where warnings are errors) — before, the mixed versions restored silently and could fail at run time.
  A member that reaches you only through another package's floor is not covered: pin every member you load and move them together.
- **The nuget.org «Release Notes» of every package link to the GitHub release of its version**, whose notes are this CHANGELOG's section for that version.

### Removed
- **Breaking** — **the autonomous memory manager and its six MCP tools** are gone: `IAutonomousMemoryManager`,
  `AutonomousMemoryManager` and their request/response types, and the `memory_heartbeat`, `memory_page_in`, `memory_page_out`,
  `memory_optimize`, `memory_activity_summary` and `memory_suggestions` tools. None of them could work as shipped.
  Heartbeat and page-out needed a per-session virtual context manager that nothing in the package initializes, page-in searched with an empty query
  vector (so it returned memories unrelated to the query), and optimize always read user `"default"`.
  `IVirtualContextManager` is unchanged.
- **Breaking** — **`AutonomousMemoryTools` is now `MemoryReflectionTools`.** It keeps the analyze, correct, update-confidence,
  reflect and should-reflect tools, and their MCP tool names are unchanged.
- **Breaking** — **`ITieredMemoryStore`** (with `TierStorageStatistics` and `TierStatistics`) is gone. No store implemented it.
  Tier reads use `IMemoryStore.GetAllAsync` with `MemoryFilterOptions.Tiers`, and demotion uses `IMemoryPrimitives.DemoteAsync`.
  `TierMigrationResult` moved next to `IVirtualContextManager`, in the same namespace.
- **Breaking** — **the in-memory metrics dashboard** is gone: `IMetricsDashboard`, `InMemoryMetricsDashboard` and
  `MetricsTools`. Nothing recorded into it, so it always reported zero. Metrics come from OpenTelemetry instead
  (`MemoryIndexerTelemetry`, `AddMemoryIndexerObservability()`).
- **Breaking** — **`DuplicateDetector` no longer implements `IDeduplicationService`.** Its `CheckForDuplicateAsync` and
  `ComputeContentHash` are removed, and so is `SearchOptions.DuplicateLookbackWindow`, which only they read. The check is
  `IDeduplicationService` (configured under `Deduplication`); `DuplicateDetector` keeps finding and merging duplicate groups.
- **Breaking: components nothing registered or called are gone** — `IAdaptiveContextAssembler`/`AdaptiveContextAssembler`
  (with `AssembledContext`, `ContextAssemblyOptions`, `ContextAssemblyStatistics`, `ContextFormat`; context building is the
  registered `IContextBuilder`), `IGraphQueryExpander`/`GraphQueryExpander` (with `QueryExpansionOptions`, `SubQueryOptions`,
  `ExpandedQuery`, `QueryEntity`, `GraphSubQuery`, `SubQueryType`, `ExpansionStatistics`; graph context comes from
  `IGraphRetriever`), and `IMemoryTypeBalancer`/`MemoryTypeBalancer` with the `MemoryIndexerOptions.TypeBalancing` option
  (`TypeBalancerOptions`): the option was validated and documented as a retrieval boost, but no recall path applied it.
  Migration: delete the use; remove a `TypeBalancing` configuration section (it never changed ranking).
- **Breaking** — `MemoryIndexer.Models.MemoryRelation` and its `MemoryRelationType`: nothing used them. The relation type the lineage tracker records is
  `MemoryIndexer.Sdk.Intelligence.Security.MemoryRelation`. Migration: a `using MemoryIndexer.Models;` that named
  `MemoryRelation` imports `MemoryIndexer.Sdk.Intelligence.Security` instead.
- **Breaking** — `MemoryIndexer.Models.PromotionResult`: nothing used it; no tier-promotion API returned it. Migration: delete
  the reference; `PromotionTriggerType` is unchanged.

## [v0.31.0] - 2026-10-08

### Added
- **`IEmbeddingService.GenerateQueryEmbeddingAsync` — the query side of an asymmetric embedding model.** Recall,
  context building, hybrid and tiered retrieval, graph and archive search, evaluators and the other places that embed a
  query to compare it with stored memories now call it. It defaults to `GenerateEmbeddingAsync`, so a symmetric model
  needs no change; a service for an E5, BGE or Qwen3-Embedding style model overrides it to apply its query convention
  (and applies its document convention in `GenerateEmbeddingAsync`). `CachedEmbeddingServiceBase` has the matching
  `GenerateSingleQueryEmbeddingAsync`; the caching services forward the role and cache queries apart from documents.

### Changed
- **Breaking** (test doubles) — **a mocking-library substitute of `IEmbeddingService` returns an empty vector for
  queries** until it is told what to return: NSubstitute/Moq intercept the new interface method instead of running its
  default. Migration: configure `GenerateQueryEmbeddingAsync` alongside `GenerateEmbeddingAsync` (or assert on it where a
  test checked that the query was embedded). Hand-written implementations are unaffected.
- **The bundled MCP server embeds memories with the model's passage convention and queries with its query convention**
  (LMSupply `EmbedPassageAsync` / `EmbedQueryAsync`). The default model, `bge-m3`, has neither and is unaffected. A store
  embedded with an E5-family model by an earlier server version mixes conventions after the upgrade — re-embed it.

## [v0.30.0] - 2026-10-08

### Changed
- **Breaking** — **`EmbeddingProvider` and `CompletionProvider` name only what exists: `Ollama` is removed from both.**
  The library has built no Ollama (or OpenAI) client since the built-in providers were removed, so `Ollama` meant the
  same as `Custom` — and `EmbeddingProvider.Ollama` was the default. The default is now `Custom` (the application's own
  `IEmbeddingService`); numbers are kept (`Mock` 0, `Custom` 2) and 1 is not reused. Migration: `"Provider": "Ollama"`
  → `"Custom"` with your `IEmbeddingService` / `ITextCompletionService` registered.
- **Breaking** — **`EmbeddingOptions.Endpoint` and `ApiKey` are removed.** Nothing used them (the configuration validator
  required an endpoint for every non-Mock provider and warned about a missing key, so a correct `Custom` setup was
  reported as invalid). Migration: your `IEmbeddingService` holds its own endpoint and key.

### Added
- **The bundled MCP server embeds with a real model by default.** `appsettings.Production.json` uses
  `Embedding:Provider: Custom` and the server answers it with an in-process LMSupply model (`Model: default` =
  BAAI/bge-m3, 1024 dimensions; any LMSupply id or alias), loaded at startup in the background and downloaded on first
  run — no external embedding service. A catalog model whose size differs from `Embedding:Dimensions` stops the server
  at start with both numbers.

## [v0.29.0] - 2026-10-07

### Changed
- **Breaking** — **hybrid search keeps its sparse (BM25) half per user.** One shared index held every user's documents, so
  another user's text set the term statistics and could fill the sparse top-k, pushing the caller's own matches out;
  now each user has an index, built from the store the first time that user searches (and replaced by
  `RebuildIndexAsync`). `IHybridSearchService.IndexDocument`/`RemoveDocument` take the user first.
  Migration: pass the memory's `UserId`.

### Fixed
- **Hybrid search no longer returns a soft-deleted memory, or one outside the requested session, type or date range,
  through its sparse half.** Sparse-only hits were fetched by ID without the filters the dense search applied.
- **The sparse half finds memories without a manual rebuild.** It was empty until `RebuildIndexAsync` was called, so
  hybrid search was dense-only in practice.

## [v0.28.0] - 2026-10-07

### Changed
- **Breaking** — **one user cannot read, change or delete another user's memory through any path.** Every operation
  that addresses a memory by ID now takes the user it must belong to: `IMemoryStore.GetByIdAsync(userId, id)`,
  `GetByIdsAsync(userId, ids)`, `DeleteAsync(userId, id, hardDelete)`; `UpdateAsync` only updates a memory stored under
  its `UserId` and can no longer move it to another user. Another user's ID is "not found". `MemorySearchOptions.UserId`
  is `required` and a search without a user throws (it used to search every user); `GetAllAsync` requires a user. The
  memory graph (`FindRelatedMemoriesAsync`, `ExtractSubgraphAsync`, `GetMemoryNodeAsync`, `UnlinkMemoryFromGraphAsync`)
  takes the user and never follows a shared entity into another user's memories. The id-addressed requests of
  `IMemoryPrimitives` (`UpdateRequest`, `DeleteRequest`, `MergeRequest`, ...) carry a required `UserId`; service methods
  that took only an ID take the user first.
  Migration: pass the user you already have (the memory's `UserId`, the request's user, the server's configured user).
- **Breaking** — **automatic cleanup is off by default.** `AutoCleanupOldMemoriesDays` (was 90) and
  `MaxDatabaseSizeMb` (was 500) default to 0: a memory store no longer deletes memories on its own unless the
  application sets a retention policy. When set, they apply to the whole store — use them in single-user stores.
  Migration: set them explicitly to keep the old retention.
- **Breaking** — **forgetting removes the text.** `ForgetUserAsync` deletes every memory of the user through the
  store (it searched and deleted at most 10,000 ranked results and skipped locked memories); `ForgetSessionAsync`
  hard-deletes (it soft-deleted, which only hid the text) and includes locked memories; the MCP `delete_memory` tool
  removes the memory by default (`permanent: false` keeps the old soft delete). With SQLite, `SqliteOptions.SecureDelete`
  (default on) overwrites deleted content (`PRAGMA secure_delete`, the full-text index's secure-delete mode) and a user's
  hard delete truncates the write-ahead log, so the text is not left in free pages or the log.
  Migration: code that relied on a forgotten session staying in the database as soft-deleted rows reads nothing now.
- **Memory content no longer reaches logs.** Log lines carry IDs, counts, lengths and types; queries, memory text,
  model responses, extracted facts and fact keys are not written at any level (fact keys appear as a 12-digit
  fingerprint, `LogRedaction.Fingerprint`). A convention test fails any log template that names content.

### Added
- **A seam for an encrypted SQLite store**: `SqliteVecMemoryStore(..., connectionOpened:)` and
  `WithSqliteVec(path, connectionOpened:)` run your code on the connection right after it opens, before the store issues
  any statement — the place for `PRAGMA key` when the application ships an encrypting SQLite build such as SQLCipher.
- `IMemoryStore.GetUserIdsAsync()` — the users that have memories, so store-wide jobs (promotion, cleanup) visit users
  one at a time instead of reading across them.
- **`MemoryIndexer:Storage:Type`** (`InMemory` default, `SqliteVec`) chooses the built-in store `AddMemoryIndexer`
  registers; an unknown value stops the host at startup. The MCP server honours it — its bundled configuration keeps
  memories in `memories.db` across restarts (it ran on the in-memory store whatever the configuration said) — and
  checks the store and the embedding service when it starts, so an embedding provider without an implementation stops
  it with that message instead of failing the first tool call. The production example configuration no longer names a
  Qdrant store or an Ollama embedder that do not exist here.

## [v0.27.0] - 2026-10-06

### Removed
- **Breaking: public types that nothing used are removed.** No code path in this library constructed, returned or accepted them, and no implementation existed where they were interfaces. Code that never named them is unaffected; code that did can delete the reference - there was no behaviour behind it.
  Removed: the alerting surface (`IAlertingService`, `AlertRule`, `ComparisonOperator`, `AlertHistoryEntry`, `NotificationRecord`, `AlertHistoryQuery`, `INotificationChannel`, `ConsoleNotificationChannel`, `LogNotificationChannel`, `DefaultAlertRules`), `MemoryRecallExplanation` and `RecallScoreBreakdown`, `ITenantResolver` and `TenantInfo`, `WorkingMemoryContext`, `FactSensitivity` and `FactSensitivityMapping`.

## [v0.26.1] - 2026-10-06

### Fixed
- **Breaking** (released as a patch) — **cancelling a call now cancels it.** 45 method(s) that take a `CancellationToken` caught every exception to
  return a fallback (`null`, an empty result, a failure value) or to log and continue, and treated the caller's own
  cancellation the same way. They now let the caller's `OperationCanceledException` through; other failures behave
  as before. For example, `ContextBuilder` logged a cancelled tier read as a store failure and returned a context with nothing in it; health checks, extraction, promotion, reflection, summarization and the MCP tools did the same.
  Migration: code that relied on a cancelled call returning `null`, an empty result or a failure value now
  receives `OperationCanceledException` — catch it where a cancellation is expected.

## [v0.26.0] - 2026-10-06

### Fixed
- **A buffer promotion that fails no longer loses the buffered conversation.** `ISensoryPromoter.PromoteAsync` drained
  the user's buffer and then failed (an embedding error, for example) with the items gone. The items now go back to the
  front of the buffer in their original order and the next cycle retries them; a topic group written before the failure
  may be written again. New `IBuffer.RestoreAsync` does the put-back.
- **The background promotion worker keeps going when one user fails.** A failure for one user stopped that phase for
  every user after it in the cycle; each user is now handled on its own and the failure is logged with the user id.
  Stopping the host no longer reports the cancellation as a promotion error.
- **Archiving working memory to the session tier now stores the session summary.** `ArchiveToSessionAsync` built the
  summary memory and returned its `SummaryId`, but never wrote it, so the id pointed at nothing. It also cleared the
  user's working state before demoting the memories, so a failed demotion lost track of them; the state is now cleared
  after. `MemoriesArchived` counts the memories actually demoted. The orchestrator takes `IMemoryStore` (registered by
  `AddMemoryIndexer`).
- **The `ImportMemories` MCP tool no longer reports a partial import as complete.** With a conflict mode other than `Fail`,
  memories that failed left the result successful and the message said "Import completed".
- Exporting a profile to a stream no longer turns every failure (cancellation included) into an `InvalidOperationException`.

### Changed
- **Promotion and retention services report a failure by throwing instead of returning a result that says it failed.**
  `IFastTrackPromoter.ProcessAsync`/`ProcessBatchAsync`, `ISensoryPromoter.PromoteAsync`/`PromoteItemsAsync`,
  `ILongTermPromoter.PromoteToArchiveAsync` and `IRetentionPolicyService.ApplyAsync` caught every exception (and for most,
  the caller's cancellation too) and returned `Success = false` with an error string. `ILongTermPromoter.PromoteMemoryAsync`
  reports a memory that does not meet the Archive requirements as `MemoriesSkipped = 1` (it was a failure) and throws when
  the tier change itself fails. The MCP tools that wrap these services still answer the model with an error result.
  **Breaking**: `Success`/`Error` are removed from `FastTrackResult`, `FastTrackBatchResult`, `BufferPromotionResult` and
  `ArchivePromotionResult` (with their `Failure(...)` factories); `Success`, `ErrorMessage`, `Errors` and
  `UsersProcessed` from `RetentionResult`. Replace the flag checks with a `try`/`catch`.
- **The tier, archival, export/import and consolidation services follow the same rule.**
  - `ITierManager.PromoteAsync`/`DemoteAsync` throw `ArgumentOutOfRangeException` for a move that does not go up
    (promote) or down (demote); `VirtualContextManager` skips such moves itself, as before.
  - `IShortTermMemoryOrchestrator.ArchiveToSessionAsync`, `IProfileExporter.ExportAsync` and
    `IMemoryConsolidator.ConsolidateAsync` throw.
  - `IMemoryExporter.ImportAsync`/`ImportFromStreamAsync` throw when the package cannot be imported (validation failure
    in `Fail` mode: `InvalidDataException`; a stream without a package: `InvalidDataException`). Per-memory failures are
    still reported in `FailedCount` and `Errors`.
  - `IMemoryPrimitives.ConfirmAsync` returns `null` for a memory that does not exist, like the other primitives.
  - The NIAH and cognitive evaluation runners let an error propagate instead of recording it as a failed test; `Success`
    is the pass/fail verdict only.
  **Breaking**: `Success`/`Error` removed from `TierPromotionResult` and `WorkingArchivalResult` (with
  `WorkingArchivalResult.Failure`), `Success`/`ErrorMessage` from `ProfileExportResult` and `ConsolidationResult`,
  `ImportResult.Success`, `ConfirmResult.Success`/`Error`/`Failure`/`NotFound` (`ConfirmAsync` now returns
  `Task<ConfirmResult?>`), and `Error` from the NIAH and cognitive test results. The `ShortTermMemoryOrchestratorService`
  constructor takes an `IMemoryStore`.

### Removed
- **Breaking:** `IRetentionPolicyService.ApplyToAllAsync`. It did nothing and reported success: the archive store cannot
  list its users, so no user was ever processed. Call `ApplyAsync` per user.

## [v0.25.0] - 2026-10-05

### Changed
- **Cancelling an MCP request stops the work behind it.** 29 asynchronous MCP tools (security, knowledge graph,
  self-editing memory, fact conflict/extraction, retention, profile evolution, conflict resolution, adaptive
  retrieval, context) and the six `MemoryController` actions of the MCP server took no `CancellationToken`, so a
  cancelled tool call or a dropped HTTP request ran to the end. Each now takes one (the MCP SDK binds it to the
  request's token, ASP.NET Core to `RequestAborted`) and passes it on. The token never appears in a tool's input
  schema — a test checks all 99 tools. The token is an optional last parameter, so source that calls these methods
  directly still compiles; a binary compiled against 0.24.0 must be rebuilt.

## [v0.24.0] - 2026-10-05

### Fixed
- **A short chat turn that carries information is stored, in any language.** An untyped `RememberAsync` turn under
  20 space-separated words was dropped as transient unless it hit an English fact phrase — so most Korean turns,
  nearly every Chinese and Japanese one (no spaces at all), and short English facts such as "my project codename is
  Teal Whale" were never stored and could not be recalled from a later session. Now only small talk is dropped
  (content made entirely of greetings, acknowledgements and fillers such as "thanks!", "ok, got it"); a short turn is
  kept as working memory (`Tier.Short`), which recall reaches across sessions. The small-talk lexicon is English: a
  greeting in another language is kept rather than risk dropping a turn that carries information.
- **An acknowledgement no longer swallows what follows it.** Small talk was matched as a prefix or suffix, so
  "ok, my plate is 12-3456" was dropped with its "ok", and "his name is Kim" as "hi".
- **`RememberAsync(userId, sessionId, content, cancellationToken: ct)` stores `content`.** With two overloads sharing
  `(string, string, string?)`, that call bound to the session-less one: it stored the session id as the memory and
  the text as its role. `MemoryIndexer.Sdk`'s `CognitiveScenarioTests` and `NiahTestRunner` called it that way.
- **Concurrent session-less calls share the implicit-session map safely** (it was a plain `Dictionary` on a singleton).

### Changed
- **Length is measured with the registered `ITokenCounter`, not by splitting on spaces**, for the small-talk check,
  the tier (short episodic → `Tier.Short`, long semantic or procedural → `Tier.Archive`) and the length part of
  importance. The thresholds are the former word thresholds at about 0.75 English words per token, so English content
  lands where it did.
- **Breaking:** `LocalMemoryClassifier` takes an `ITokenCounter` (`AddMemoryIndexer` registers one). Constructing it
  yourself: `new LocalMemoryClassifier(logger, new ApproximateTokenCounter())`.

- **Breaking:** `IMemoryService.RememberAsync` is one method,
  `RememberAsync(userId, string? sessionId, content, role, namespace, type, cancellationToken)` — the session is a
  nullable second argument, as in `RecallAsync`. `null` uses the user's implicit session (what the removed
  `RememberAsync(userId, content, role)` did), and a caller without a session can now pass `type`. Migration:
  `RememberAsync(userId, content)` → `RememberAsync(userId, null, content)`; calls that already pass a session are
  unchanged.

## [v0.23.2] - 2026-10-05

### Changed
- **Log templates and exception messages are plain ASCII.** Thirteen log templates (score normalisers, promotion,
  context optimiser, summariser, self-corrector, topic transitions) used arrows, `≥`, `λ` or an emoji, and the
  «no text completion service» exception an em dash; they now use `->`, `>=`, `lambda`, `-`, so they grep and
  tokenize like the rest. A convention test covering all three assemblies — log templates and exception messages —
  keeps it that way.

## [v0.23.1] - 2026-10-05

### Dependencies
- OpenAI 2.14.0; Microsoft.Extensions.*, Microsoft.Data.Sqlite, System.Numerics.Tensors and ASP.NET Core 10.0.12 servicing.

## [v0.23.0] - 2026-10-04

### Changed
- **Without a configured text completion service, nothing writes placeholder text into memory.** `Completion.Provider`
  now defaults to `None` (was `Mock`). Merge/summarize and virtual-context consolidation get no completion service and
  run their fallbacks (a summary keeps the memories' own text). Fact and knowledge extraction and conflict detection
  return empty or default results and log that no completion service is configured. Before, the `Mock` default fed
  them "[Mock completion for prompt: …]", which a merge stored as the merged memory's content.
- **Breaking** only if you relied on the default being `Mock`: set `MemoryIndexer:Completion:Provider` to `Mock`
  explicitly (tests). `CompletionProvider` members keep their numbers; `None` is `3`.
- An `ITextCompletionService` you register wins whether it is registered before or after `AddMemoryIndexer()`.

## [v0.22.0] - 2026-10-04

### Fixed
- **Something said in one conversation is recalled in the next.** `ContextBuilder` searched only Semantic and Fact
  memories by relevance and returned Episodic ones only for the current session, so a user utterance stored in one
  session (Episodic) never reached a context built for another — `BuildAsync` returned 0 items. The query slot now
  also searches the user's Episodic memories from earlier sessions, within the request's namespace; the current
  session's stay in the episodic slot, returned once.
- **`RecallAsync` with a session id searched only that session.** Its `UserMemories` group is documented as
  cross-session context but could only hold memories the same session had stored. It now searches all of the user's
  sessions (within the namespace) and groups anything an earlier session stored under `UserMemories`. Without a
  session id every result is in `UserMemories`, as documented — `SessionMemories` used to receive session-scoped hits.

### Added
- **`IMemoryService.RememberAsync(..., MemoryType? type)`** — a caller that knows what it stores says so: the type
  replaces the classifier's, and the memory is kept even when the classifier would drop it as transient.
  **Breaking** for an implementation of `IMemoryService` (add the parameter) and for a caller that passes the
  cancellation token positionally after `namespace` (name it).

## [v0.21.0] - 2026-10-02

### Fixed
- **`ContextRequest.Namespace` now isolates context.** `ContextBuilder` ignored it: semantic, episodic and fact recall
  ran across every namespace of the user, so a memory stored under one namespace reached a context built for another.
  `BuildAsync` now passes the namespace to all three queries; recent turns stay scoped by session.
  **Breaking:** `IContextBuilder.GetSemanticContextAsync`, `GetSessionContextAsync` and `GetUserFactsAsync` take an
  optional `namespaceName` before the cancellation token — a caller that passes the token positionally names it
  (`ct: token`), and an implementation adds the parameter.
- **The local classifier matches its indicators as whole words.** It matched substrings, so `use` inside a stored
  `User:` prefix filed every such utterance as Procedural (which no recall path reads), and `effect` inside `effective`
  scored Semantic. Text without English indicators — Korean, for example — now classifies the same with or without a
  role prefix.
- **`ApproximateTokenCounter` counts Hangul, Han and Kana as one token per character.** It assumed four characters per
  token for all text, so a token budget held about four times as much Korean, Chinese or Japanese as it said.
  `Truncate` cuts at the same budget.
- The `IMemoryService` documentation pointed type-aware callers at an `IMemoryServiceAdvanced` interface that does not
  exist; it now names `IMemoryPrimitives.EncodeAsync`, which keeps the `Type` and `ImportanceScore` a caller sets.

## [v0.20.3] - 2026-10-02

### Fixed
- **Packages now carry the license text.** Each `.nupkg` includes `LICENSE` next to the `MIT` expression, so an
  application that ships third-party notices can copy the copyright line from the package.

### Dependencies
- `LMSupply.*` 0.98.1 -> 0.98.2.

## [v0.20.2] - 2026-09-30

### Changed
- **Documentation comments describe behaviour only.** Comments no longer refer to internal tracking or planning records.

## [v0.20.1] - 2026-09-29

### Documentation
- **The `MemoryIndexer` package README no longer shows an API that does not exist.** Its Quick Start called
  `AddMemoryIndexerCore` and set `options.VCM.WorkingMemoryCapacity`; neither exists. It now says the core package has no
  registration of its own and shows `MemoryIndexer.Sdk`'s `AddMemoryIndexer` with `options.WorkingMemory.Capacity`. The
  interface list no longer names `ISessionStore`, which does not exist. The `MemoryIndexer.Sdk` README names the
  namespaces its example needs. Every C# block in the READMEs is now compiled against the current API by a test.

## [v0.20.0] - 2026-09-28

### Removed
- **Breaking: `CompressionOptions.MinTokenImportance`.** No compression step read it; token and sentence selection keep
  what the target ratio allows, ranked by importance. Delete the assignment.

## [v0.19.17] - 2026-09-28

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.87.0 -> 0.88.0, `LMSupply.Generator` 0.87.0 -> 0.88.0 — re-consumption of already-consumed iyulab packages. No source changes. LMSupply 0.137.0 changes the token estimate it falls back to when a local server reports no usage: Korean text now counts about 2.5x more tokens than before, English slightly fewer, digits more.

## [v0.19.16] - 2026-09-28

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.86.0 -> 0.87.0, `LMSupply.Generator` 0.86.0 -> 0.87.0 — re-consumption of already-consumed iyulab packages. No source changes.

## [v0.19.15] - 2026-09-27

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.85.0 -> 0.86.0, `LMSupply.Generator` 0.85.0 -> 0.86.0 — re-consumption of already-consumed iyulab packages. No source changes.

## [v0.19.14] - 2026-09-27

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.84.0 -> 0.85.0, `LMSupply.Generator` 0.84.0 -> 0.85.0 — re-consumption of already-consumed iyulab packages. No source changes.

## [v0.19.13] - 2026-09-27

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.83.0 -> 0.84.0, `LMSupply.Generator` 0.83.0 -> 0.84.0 — re-consumption of already-consumed iyulab packages. No source changes.

## [v0.19.12] - 2026-09-27

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.81.1 -> 0.83.0, `LMSupply.Generator` 0.81.1 -> 0.83.0 — re-consumption of already-consumed iyulab packages. No source changes.

## [v0.19.11] - 2026-09-27

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.80.0 -> 0.81.1, `LMSupply.Generator` 0.80.0 -> 0.81.1 — re-consumption of already-consumed iyulab packages. No source changes.

## [v0.19.10] - 2026-09-26

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.79.1 -> 0.80.0, `LMSupply.Generator` 0.79.1 -> 0.80.0 — re-consumption of already-consumed iyulab packages. No source changes.

## [v0.19.9] - 2026-09-26

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.79.0 -> 0.79.1, `LMSupply.Generator` 0.79.0 -> 0.79.1 — re-consumption of already-consumed iyulab packages.

### Fixed
- **`AddMemoryIndexer(o => …)` works without a registered `IConfiguration`.** Options were bound with `BindConfiguration`, which throws "No service for type IConfiguration" on the first resolve in a console app, tool or test that configures Memory Indexer in code. The `MemoryIndexer` sections now bind when an `IConfiguration` is registered (same binding and reload as before) and are skipped when none is.
- **A service provider disposed with `Dispose()` no longer throws with `WithSqliteVec()`.** `SqliteVecMemoryStore` implemented only `IAsyncDisposable`, and a container or scope disposed with `Dispose()` throws on such a service ("type only implements IAsyncDisposable"); it now implements `IDisposable` too.

## [v0.19.8] - 2026-09-26

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.78.0 -> 0.79.0, `LMSupply.Generator` 0.78.0 -> 0.79.0 — re-consumption of already-consumed iyulab packages. No source changes.

## [v0.19.7] - 2026-09-26

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.77.0 -> 0.78.0, `LMSupply.Generator` 0.77.0 -> 0.78.0 — re-consumption of already-consumed iyulab packages. No source changes.

## [v0.19.6] - 2026-09-26

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.76.0 -> 0.77.0, `LMSupply.Generator` 0.76.0 -> 0.77.0 — re-consumption of already-consumed iyulab packages. No source changes.

## [v0.19.5] - 2026-09-25

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.75.0 -> 0.76.0, `LMSupply.Generator` 0.75.0 -> 0.76.0 — re-consumption of already-consumed iyulab packages. No source changes.

## [v0.19.4] - 2026-09-24

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.74.0 -> 0.75.0, `LMSupply.Generator` 0.74.0 -> 0.75.0 — re-consumption of already-consumed iyulab packages. No source changes.

## [v0.19.3] - 2026-09-24

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.73.0 -> 0.74.0, `LMSupply.Generator` 0.73.0 -> 0.74.0 — re-consumption of already-consumed iyulab packages. No source changes.

## [v0.19.2] - 2026-09-24

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.72.1 -> 0.73.0, `LMSupply.Generator` 0.72.1 -> 0.73.0 — re-consumption of already-consumed iyulab packages. No source changes.

## [v0.19.1] - 2026-09-23

### Fixed
- **The integration guides call the API that exists.** `docs/INTEGRATIONS.md` and `docs/GUIDES.md` were written against
  a tier API the library does not have (`IVirtualContextManager.AddToRecentlyAsync` / `RetrieveHybridAsync`, graph
  `AddRelationshipAsync` / `GetRelatedEntitiesAsync`, a profile `RecallFactsAsync`) and against `StoreAsync` / `RecallAsync`
  signatures `IMemoryService` never had. The samples now use `IMemoryService.RememberAsync` / `RecallAsync`,
  `IMemoryPrimitives.EncodeAsync` / `RetrieveAsync` (type, importance and metadata live on `EncodeRequest`),
  `IMemoryGraphService.LinkMemoryToGraphAsync` / `FindRelatedMemoriesAsync` and `IMemoryStore.StoreBatchAsync` (which
  exists — the guide called batching "not yet supported"). `docs/INTELLIGENCE.md` shows the real OpenTelemetry meter
  name (`AddMeter("MemoryIndexer")`) and metric name (`memory_indexer.intelligence.graph_queries`).
- **The README quick start calls the API that exists.** It stored with `memoryService.StoreAsync(userId, text,
  importance:)` and recalled with `RecallAsync(userId, query, limit:)` — neither signature is on `IMemoryService`.
  It now shows `RememberAsync(userId, content)` and `RecallAsync(userId, sessionId: null, query, limit:)`.
- A docs snippet roster test checks that the names the README and `docs/*.md` call exist; the guides' remaining
  phantoms (a tier API `AddToRecentlyAsync` / `RetrieveHybridAsync` the library does not have) are pinned in it.

## [v0.19.0] - 2026-09-23

### Removed
- **Breaking: seven `TenantConfiguration` switches nothing read.** `RequirePiiDetection` and `EnableAuditLogging`
  (both defaulting to `true`), `EncryptionKeyId`, `DataRetentionDays`, `AllowedMemoryTypes`, `AllowedMetadataFields` and
  `RateLimitOverrides` were declared per tenant and applied by no code path — a tenant configured with them was not
  protected, restricted or retained by them. The same switches at the global level were removed in 0.18.0; these were
  their per-tenant copies. `MaxMemories` and `MaxStorageBytes` stay: `ResourceLimitEnforcer` applies them. Migration:
  delete the assignments; compose `IPiiDetector`, `IAuditLogger` and `IRateLimiter` explicitly for those behaviours.

## [v0.18.5] - 2026-09-23

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.72.0 -> 0.72.1, `LMSupply.Generator` 0.72.0 -> 0.72.1 — re-consumption of already-consumed iyulab packages. No source changes.

## [v0.18.4] - 2026-09-23

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.71.0 -> 0.72.0, `LMSupply.Generator` 0.71.0 -> 0.72.0 — re-consumption of already-consumed iyulab packages. No source changes.

## [v0.18.3] - 2026-09-22

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.70.0 -> 0.71.0, `LMSupply.Generator` 0.70.0 -> 0.71.0 — re-consumption of already-consumed iyulab packages. No source changes.

## [v0.18.2] - 2026-09-21

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.69.0 -> 0.70.0, `LMSupply.Generator` 0.69.0 -> 0.70.0 — re-consumption of already-consumed iyulab packages. No source changes.

## [v0.18.1] - 2026-09-21

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.68.3 -> 0.69.0, `LMSupply.Generator` 0.68.3 -> 0.69.0 — re-consumption of already-consumed iyulab packages. No source changes.

## [v0.18.0] - 2026-09-20

### Changed
- **Seven options that were declared and never read now take effect — and their defaults were moved
  to what the code actually did**, so nobody's behaviour changes on the upgrade. The declarations
  carried numbers that had never applied; adopting them as-is would have silently narrowed what
  existing consumers get. Setting any of these now does what it always said it would:
  - `ReflectionOptions.MinImportance` filters the memories a reflection covers. **Default 0.3 → 0**
    (no filter).
  - `ReflectionOptions.MaxInsights` caps the insights returned. **Type `int` → `int?`, default 10 →
    `null`** (no cap).
  - `FactValidationOptions.MaxComparisonFacts` caps how many active facts a new one is compared
    against. **Type `int` → `int?`, default 50 → `null`** (no cap).
  - `MemoryAnalysisOptions.MinConfidenceThreshold` drops contradictions and outdated-memory findings
    below it, before the health score and suggested corrections are derived from them.
    **Default 0.5 → 0** (no filter).
  - `VCMOptions.EnableAutoEviction` / `AutoEvictionTrigger` now evict after a page-in that pushes
    saturation to the trigger level. `DefensiveEvictAsync` existed and nothing called it.
    **`EnableAutoEviction` default `true` → `false`**: no page-in has ever evicted, so leaving the
    declared default would make every existing consumer start losing paged-in memories.
  - `ProfileExportOptions.IncludeInferred` excludes inferred facts when set to `false`.
    **Default `false` → `true`** — this is the one default that moved *away* from the declaration on
    purpose: an export of what the system holds about a person should carry what was inferred about
    them, and it is also what the exporter did before.

### Added
- **Three declared options now have the small implementation they described.**
  - `SubgraphOptions.IncludeTemporalInfo` appends a triple's validity window to the formatted
    subgraph context (`(valid 2026-01-01–2026-06-30)`, or `from`/`until` when it is open-ended).
  - `SummarizationOptions.FocusTopics` gives a sentence naming one of the requested topics the same
    scoring bonus the extractive summarizer already gave entities and timestamps.
  - `OptimizationOptions.MaxWorkingMemoryAgeHours` demotes working memory that has sat past the
    limit, as a second and independent reason alongside the importance score. **Type `int` → `int?`,
    default 24 → `null`** (disabled) — applying an age rule by default would start demoting
    memories today's consumers keep. Note it applies to the same set the importance rule does
    (stability at or below `Stabilizing`), not to a tier.

### Removed
- **Breaking: `TextCompletionOptions.TopP`, `.FrequencyPenalty` and `.PresencePenalty`.** Nothing in
  this library ever populated them, so every `ITextCompletionService` implementation received them
  as `null` — a completion service that dutifully mapped all three (as the `IronHive.Agent` adapter
  and the sample services here did) was mapping values that could not arrive. `Temperature`,
  `MaxTokens` and `StopSequences` are populated and stay. If you need sampling knobs on this port,
  say so and they come back as fields the library actually sets.
- **Breaking: `SecurityOptions` and `MultiTenantOptions`** (and `MemoryIndexerOptions.Security` /
  `.MultiTenant`). **None of their switches did anything.** `EnablePiiDetection`,
  `EnableInjectionDetection`, `EnableRateLimiting`, `EnableAuditLogging`, `MaxAllowedRiskLevel`,
  `EnforceIsolation`, `EnablePerTenantEncryption` and the rest were read by nothing, so a
  configuration that set a security posture or tenant isolation through them was not protected by
  it. Three numeric fields were range-checked by the configuration validator and then used by
  nothing either; those checks are removed with them.
  Migration: delete the `Security` and `MultiTenant` sections from your configuration. The
  components themselves are unchanged and remain available to compose explicitly: `IPiiDetector`
  and `IPromptInjectionDetector` (also exposed as MCP security tools), `IRateLimiter` with its own
  `RateLimitOptions`, `IAuditLogger`, and `ITenantContext`.
- **Breaking: options that promised a feature this library does not have are removed.** Each was
  declared and documented, several defaulted to `true`, and nothing read any of them: setting one
  changed nothing and reported nothing. Migration for every item below unless it says otherwise:
  delete the assignment or the configuration key; it never had an effect.
  - **`CompletionOptions` keeps only `Provider`.** `ApiKey`, `Endpoint`, `Model`, `TimeoutSeconds`,
    `DefaultTemperature` and `DefaultMaxTokens` configured an LLM client the library never builds
    (the last four were range-checked by the configuration validator and then used by nothing;
    those checks are removed too). For a real model, register your own `ITextCompletionService`
    before `AddMemoryIndexer()` and configure it there; the only built-in provider is `Mock`.
  - **`IntelligenceOptions` keeps only `ClassificationEnabled`.** `Enabled` switched nothing off,
    `ClassifierModel` named a model that is never loaded (the classifier is rule-based), and
    `FactExtractionEnabled` / `SummarizationEnabled` described automatic extraction and
    summarization that do not run. `MaxGeneratorTokens` and `GeneratorTemperature` were validated
    and then used by nothing. `LocalMemoryClassifier`'s constructor no longer takes
    `IOptions<MemoryIndexerOptions>`; it only stored the value.
  - **`SearchOptions.RerankerModel`.** No reranker model is loaded; the registered
    `IRerankerService` (`MockRerankerService`) keeps the original scores. Register your own
    `IRerankerService` to rerank.
  - **`SensoryBufferOptions.Enabled` and `TriggerCheckInterval`.** The library has no ingest path
    that chooses between the buffer and working memory, so `Enabled = false` bypassed nothing; the
    buffer is used only by code that enqueues into `IBuffer` itself. The promotion loop runs on
    `MemoryPromotionBackgroundOptions.CheckIntervalSeconds`; use that instead of
    `TriggerCheckInterval`.
  - **`SqliteOptions.HnswM`, `HnswEfConstruction` and `HnswEfSearch`.** The SQLite store has no
    HNSW index to tune (`HnswM` was validated and then used by nothing). The keys are also gone
    from the MCP server's `appsettings.json` and the Qdrant sample configuration.
  - **Per-call options:** `ConfidenceDecayOptions.DefaultStrategy` (only the time-based strategy
    exists), `InferenceOptions.MaxDepth` (inference is single-pass, nothing is chained),
    `LinkDiscoveryOptions.FindCausalLinks` (no causal link discovery),
    `OptimizationOptions.EnableCompression` and `EnableConsolidation` (optimization always reported
    0 compressed and 0 consolidated), `OutdatedDetectionOptions.FocusEntityTypes` (memories carry
    no typed entities), `ProfileExportOptions.IncludeAuditTrail` (no access history is stored),
    `ContextOptimizationOptions.MaxTokens` (`TargetTokens` is the enforced ceiling; use it),
    `ExpansionOptions.OnlyAmbiguous` (coreferences carry no ambiguity information),
    `HybridGraphOptions.SemanticWeight` (semantic and graph results are returned side by side and
    never fused into one score) and `VCMOptions.ConsolidationInterval` (nothing schedules
    consolidation; call `ConsolidateAsync` yourself).
  - **`SubQueryOptions.IncludeCommunityQueries`, with `SubQueryType.PatternMatch` and
    `SubQueryType.CommunitySearch`.** Sub-query generation only ever produced `EntityFacts` and
    `EntityRelationship`; those two keep their numeric values (0 and 1).
- **Breaking: three more options that were declared and read by nothing** —
  `ConfidenceUpdateOptions.BoostFrequentlyAccessed` and `.ReduceForContradictions` (both defaulted
  to `true`, so a caller had every reason to believe a frequently-read memory gained confidence and
  a contradicted one lost it; the sibling `ApplyTimeDecay`, `DecayHalfLifeDays` and
  `MinConfidenceAfterDecay` are read, which is what made these two credible) and
  `ContextOptimizationOptions.EnableChunkExpansion` (its siblings `EnableMMR` and `EnableHyDE` are
  read by the optimizer; nothing expands chunk context). Implementing the first two needs a boost
  factor and a contradiction penalty that nobody has chosen, and there is no chunk context to
  expand, so they go rather than ship as promises. Migration: delete the assignment; it never had
  an effect. Ask and they come back as fields with a stated magnitude.
- **Breaking: `SummarizationOptions.Style`, the `SummaryStyle` enum and the `style` parameter of the
  `SummarizeMemories` MCP tool are removed.** Every summary is extractive: `Abstractive` and the
  default `Hybrid` produced exactly the same text as `Extractive`. Migration: delete the
  assignment; MCP clients stop sending `style`.
- **Breaking: `WorkingMemoryOrchestratorOptions` and its `MemoryIndexer:VCM:WorkingOrchestrator`
  configuration section are removed; `MemoryIndexer:WorkingMemory` is the one section that
  works.** The type duplicated `WorkingMemoryOptions` field for field with identical defaults, and
  it was the one the working memory orchestrator read - so the documented
  `MemoryIndexerOptions.WorkingMemory` reached the tier manager and capacity enforcement but never
  the orchestrator that archives working memory. `ShortTermMemoryOrchestratorService` now takes
  `IOptions<MemoryIndexerOptions>` and reads `.WorkingMemory`. Migration: move any
  `MemoryIndexer:VCM:WorkingOrchestrator` keys to `MemoryIndexer:WorkingMemory` (same names).
  Defaults are unchanged. If you already set `IdleTimeout`, `TokenThreshold`, `TurnThreshold`,
  `TopicChangeSimilarityThreshold` or `SummarizeBeforeArchival` under `WorkingMemory`, the
  orchestrator now honours those values where it used its own defaults before.

### Fixed
Options that were declared and documented but read by nothing now do what they say. Every default
keeps the previous behaviour; only a caller who sets a non-default value sees a change.

- **`LatencyOptions.ProfilingEnabled = false` now turns profiling off.** Nothing read it:
  `InMemoryLatencyProfiler` recorded every latency and cache access regardless. With `false` it
  records nothing and its metrics stay empty.
- **`MemoryPromotionBackgroundOptions.Enabled = false` now stops the background promoter, and
  `SensoryBufferOptions.EnableBackgroundWorker = false` now skips its buffer promotion phase.**
  The hosted service checked neither switch and always ran all three phases.
  **Breaking:** its constructor now also takes `IOptions<MemoryIndexerOptions>`. The container
  supplies it; only code that constructs the service by hand has to pass it.
- **`IntelligenceOptions.ClassificationEnabled = false` now stops `MemoryPrimitivesService.EncodeAsync`
  from calling the classifier.** A memory stored without a type or importance then gets the
  episodic type and an importance of 0.5. `SimpleMemoryService` still classifies: it needs the
  result to decide whether and where to store.
- **`FactValidationOptions.SimilarityThreshold` and `UseSpoMatching` now reach `ValidateAsync`.**
  The contradiction band started at a hard-coded 0.8 and subject-predicate matching always ran.
  `DetectConflictsAsync` takes no options and keeps the defaults.
- **`OptimizationOptions.EnableArchival = false` now makes `OptimizeMemoryAsync` demote nothing.**
  The demotion loop ran unconditionally.
- **`ProfileExportOptions.IncludeHistory = false` now exports current facts only.** Superseded
  versions are left out and `supersedesKey` is omitted; before, the export was identical either
  way. This also makes the `includeHistory` parameter of the `export_profile` MCP tool effective.
- **`ContradictionDetectionOptions.AsOfDate` now restricts triple contradiction detection to
  triples valid at that date.** It was ignored. Unset (the default) still compares every triple;
  memory contradiction detection has no validity period and does not use it.
- **`ConsolidationOptions.ForgettingDecayRate` and `ArchiveThreshold` now shape a consolidation
  cycle.** The curve used a fixed time constant and a fixed 0.2 archive cut-off; the defaults
  (0.1 and 0.2) reproduce them exactly. `ApplyForgettingCurveAsync` takes no options and keeps
  the defaults.
- **`LineageQueryOptions.IncludeRelated = true` now returns the events of related memories**
  (for example the sources of a merge) together with the memory's own, under the same filters
  and limit. It returned the memory's own events only.
- **`WorkingMemoryOptions.SummarizeBeforeArchival = false` now stops the session summary on
  archival, and `EnableTopicChangeDetection = false` now suppresses the topic change trigger.**
  The orchestrator read a duplicate options type (see Removed), and the tier manager raised the
  topic change trigger regardless of the switch. With detection off the trigger is still listed in
  `TierTriggerStatus.AllTriggers`, never satisfied.
- **`LatencyOptions.QueryCacheSize` now bounds the recall query cache, which ran with no bound at
  all.** The option documents "maximum number of cached query results (LRU eviction)" and its
  siblings `QueryCacheEnabled` and `QueryCacheTtlMinutes` were both honoured, so the cache was
  live - it just grew until entries expired. `OptimizedRecallService` now trims to the configured
  size on write, evicting least-recently-used first, the same way the embedding cache next to it
  already did.
- **`OptimizedRecallService` no longer writes into the container's shared `IMemoryCache`.**
  Breaking: its constructor no longer takes one, and the type is now `IDisposable`. It owns a cache
  instead, because a size bound belongs to a cache instance and cannot be expressed per entry on a
  shared one. This also removes a failure mode that has bitten this ecosystem before: on a shared
  cache that any library has given a `SizeLimit`, every `Set` without an entry size throws, and
  this service was one of those callers. Migration: resolve it from DI as before; if you construct
  it by hand, drop the cache argument and dispose the service.

## [v0.17.16] - 2026-09-19

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.68.2 -> 0.68.3, `LMSupply.Generator` 0.68.2 -> 0.68.3 — re-consumption of already-consumed iyulab packages. No source changes.

## [v0.17.15] - 2026-09-18

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.68.0 -> 0.68.2, `LMSupply.Generator` 0.68.0 -> 0.68.2 — re-consumption of already-consumed iyulab packages. No source changes.

## [v0.17.14] - 2026-09-17

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.67.0 -> 0.68.0, `LMSupply.Generator` 0.67.0 -> 0.68.0 — re-consumption of already-consumed iyulab packages. No source changes.

## [v0.17.13] - 2026-09-17

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.66.1 -> 0.67.0, `LMSupply.Generator` 0.66.1 -> 0.67.0 — re-consumption of already-consumed iyulab packages. No source changes.

## [v0.17.12] - 2026-09-17

### Fixed
- The packages now ship their XML documentation file (`MemoryIndexer`, `MemoryIndexer.Sdk`). `GenerateDocumentationFile` was never set, so every `///` doc was written but never delivered to a consumer. Generating it surfaced twelve doc comments with a raw `&` (`Q&A`, `Brin & Page`, `Deduplication & Quality`) that made the XML malformed, and five members whose `namespace` parameter had no `<param>` tag; all fixed. No code changes.

## [v0.17.11] - 2026-09-16

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.66.0 -> 0.66.1, `LMSupply.Generator` 0.66.0 -> 0.66.1 — re-consumption of already-consumed iyulab packages. No source changes.

## [v0.17.10] - 2026-09-16

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.65.1 -> 0.66.0, `LMSupply.Generator` 0.65.1 -> 0.66.0 — re-consumption of already-consumed iyulab packages. No source changes.

## [v0.17.9] - 2026-09-13

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.65.0 -> 0.65.1, `LMSupply.Generator` 0.65.0 -> 0.65.1 — re-consumption of already-consumed iyulab packages. No source changes.

## [v0.17.8] - 2026-09-12

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.64.0 -> 0.65.0, `LMSupply.Generator` 0.64.0 -> 0.65.0 — re-consumption of already-consumed iyulab packages. No source changes.

## [v0.17.7] - 2026-09-12

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.63.0 -> 0.64.0, `LMSupply.Generator` 0.63.0 -> 0.64.0 — re-consumption of already-consumed iyulab packages. No source changes.

## [v0.17.6] - 2026-09-11

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.62.0 -> 0.63.0, `LMSupply.Generator` 0.62.0 -> 0.63.0 — re-consumption of already-consumed iyulab packages. No source changes.

## [v0.17.5] - 2026-09-10

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.61.0 -> 0.62.0, `LMSupply.Generator` 0.61.0 -> 0.62.0 — re-consumption of already-consumed iyulab packages. No source changes.

## [v0.17.4] - 2026-09-10

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.60.0 -> 0.61.0, `LMSupply.Generator` 0.60.0 -> 0.61.0 — re-consumption of already-consumed iyulab packages. No source changes.

## [v0.17.3] - 2026-09-09

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.59.1 -> 0.60.0, `LMSupply.Generator` 0.59.1 -> 0.60.0 — re-consumption of already-consumed iyulab packages. No source changes.
- Bumped `Microsoft.SourceLink.GitHub` 10.0.103 -> 10.0.112: its `Microsoft.Build.Tasks.Git` dependency 10.0.102..10.0.110 is flagged by CVE-2026-62900 (GHSA-23fw-v26w-5fgq, moderate; NuGet audit NU1902 fails the build under `TreatWarningsAsErrors`). Build-time only (`PrivateAssets=All`); no runtime surface change.

## [v0.17.2] - 2026-09-09

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.59.0 -> 0.59.1, `LMSupply.Generator` 0.59.0 -> 0.59.1 — re-consumption of already-consumed iyulab packages. No source changes.

## [v0.17.1] - 2026-09-08

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.58.0 -> 0.59.0, `LMSupply.Generator` 0.58.0 -> 0.59.0 — re-consumption of already-consumed iyulab packages. No source changes.

## [v0.17.0] - 2026-09-08

### Changed
- MCP server (`tools/McpServer`): the HTTP mode is named for what it serves. It has run the
  Streamable HTTP transport since the ModelContextProtocol SDK 2.0 line, while the `--sse` flag,
  the `HTTP/SSE` labels in the startup banner and comments, and the info endpoint's
  `transport: "HTTP/SSE"` all named the HTTP+SSE transport that the MCP 2026-07-28 revision
  deprecates — and that this server never spoke. `--http` is the flag; `--sse` remains a
  deprecated alias that prints a warning naming the replacement and will be removed in a future
  release; the info endpoint now reports `transport: "streamable-http"`. README states the transport
  and the SDK's stateless default.

## [v0.16.14] - 2026-09-08

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.57.0 -> 0.58.0, `LMSupply.Generator` 0.57.0 -> 0.58.0 — re-consumption of already-consumed iyulab packages. No source changes.

## [v0.16.13] - 2026-09-07

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.55.4 -> 0.57.0, `LMSupply.Generator` 0.55.4 -> 0.57.0 — re-consumption of already-consumed iyulab packages. No source changes.
- Aligned third-party pins with the rest of the ecosystem: `OpenAI` 2.10.0 -> 2.12.0 (the ecosystem floor: Microsoft.Extensions.AI.OpenAI 10.9.0 caps OpenAI below 2.13.0), `BenchmarkDotNet` 0.14.0 -> 0.15.8 (cross-submodule floor consistency). No source changes.

## [v0.16.12] - 2026-09-07

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.55.0 -> 0.55.4, `LMSupply.Generator` 0.55.0 -> 0.55.4 — re-consumption of already-consumed iyulab packages. No source changes.

## [v0.16.11] - 2026-09-05

### Fixed
- Re-pinned `LMSupply.Embedder`/`.Generator` from `0.54.0` to `0.55.0` — `0.54.0` was never actually
  published to nuget.org for these packages (their published history jumps `0.45.0` -> `0.55.0`),
  so `0.16.10`'s restore failed with NU1603 escalated to error and no nupkg for `0.16.10` was ever
  produced.

## [v0.16.10] - 2026-09-04

### Changed
- Re-pinned `LMSupply.Embedder`/`.Generator` from `0.42.10` to `0.54.0` — patch re-consumption of
  already-consumed sibling packages (a minor gap of 12; cold-GPU-kernel-hang protection
  propagated to all ONNX-backed lm-supply modules). No source changes.

## [v0.16.9] - 2026-09-04

### Changed
- `McpServer`'s `--http`/`--sse` mode now prints an explicit startup warning: this mode has no
  authentication anywhere in its request path and binds to localhost only, so any other local
  process or user account can call its tools unauthenticated. Not a behavior change - the gap
  itself remains as long-term debt.

## [v0.16.8] - 2026-09-01

### Changed
- Re-pinned `LMSupply.Embedder`/`.Generator` (`0.42.2`→`0.42.10`) to their latest patch/minor.
  Already-consumed sibling, not a new dependency surface. No source changes.

## [v0.16.7] - 2026-08-29

### Fixed
- Removed `QueryExpander`'s internal `ContextExpansionMap` — a phrase-to-associated-terms table
  (`"team members"` -> `Mike, Sarah`, `"tech stack"` -> `React, Node, MongoDB, GraphQL`, etc.)
  whose entries turned out to be a test fixture's demo vocabulary, hardcoded into the shipped SDK.
  This kind of phrase-level context association is inherently user-specific (a consumer's actual
  team members, tech stack, or pets) and cannot be generalized into a static table the way
  `SynonymMap`'s general-English word synonyms can — no replacement mapping is added. Not a
  public API change (the field was private); `ExpandQuery`/`GenerateQueryVariants` keep their
  existing signatures and word-level synonym behavior unchanged. Verified no regression against
  `QueryExpanderTests` and the integration quality-comparison benchmark.

## [v0.16.6] - 2026-08-28

### Changed
- Updated `ModelContextProtocol`/`ModelContextProtocol.AspNetCore` to 2.2.0 (previously 1.3.0).
  No public API changes — verified no usage of the capabilities the 2.0 protocol revision
  deprecated (roots, sampling, logging) or `DiscoverResult.ServerInfo`. This is the only package
  in the ecosystem running the MCP HTTP server transport, whose `Stateless` default flips to
  `true` in 2.0; live-tested the HTTP endpoint post-update (initialize/tools-list/tools-call
  round-trip) with no regression — the transport carries no session-affine state here.
- Removed the `NU5104` suppression — it existed because `ModelContextProtocol` had no stable
  release; 2.2.0 is stable, so the suppression no longer applies to anything.

## [v0.16.5] - 2026-08-24

### Changed
- Bumped `LMSupply.Embedder`/`LMSupply.Generator` 0.42.1 → 0.42.2 (dependency freshness, no known
  breaking changes consumed).

## [v0.16.4] - 2026-08-24

### Fixed
- `QueryExpander.GenerateQueryVariants` no longer expands `"code"` via `SynonymMap`. Every
  configured synonym (`program`/`script`/`implementation`/`software`) corrupted the compound noun
  "code review(s)" when substituted in — e.g. `"When are code reviews?"` became `"When are program
  reviews?"`, which no longer semantically matches stored memories about code reviews. Confirmed
  deterministic (5/5 identical repeat runs) and isolated to this single mapping — no other query in
  this package's own test corpus references "code", so removing it carries no observed recall
  cost elsewhere. `ExpandQuery` (additive term expansion, not destructive substitution) is
  similarly unaffected by other entries and needed no change.

## [v0.16.3] - 2026-08-23

### Changed
- `LMSupply.Embedder`/`.Generator` dependencies raised `0.34.17` → `0.42.1` (dependency-freshness
  gate, no MemoryIndexer API surface change).

## [v0.16.2] - 2026-08-07

### Fixed
- `RunStdioServer`/`RunHttpServer` (`tools/McpServer`) now anchor the Generic Host content root to
  `AppContext.BaseDirectory` instead of the process's ambient working directory. MCP clients launch
  this executable with an arbitrary cwd (not necessarily its own directory), which previously made
  `appsettings.json`/`appsettings.Production.json` silently go unfound and fall back to the
  hardcoded `EmbeddingProvider.Ollama`/`CompletionProvider.Mock` class defaults regardless of what
  the bundled config declared.
- `tools/McpServer/appsettings.json`'s `Embedding.Provider` was `"Local"`, a value the
  `EmbeddingProvider` enum has not had since the 0.16.0 provider-architecture change — the server
  crashed with `FormatException` on every `Development`-environment start. Corrected to `"Mock"`.
  Fixed the same stale value in `samples/appsettings.mcp-server.json`,
  `samples/appsettings.sdk-embedded.json`.
- `claude_desktop_config.example.json` and the README's "As MCP Server" section pointed to a
  nonexistent project path / an unpublished `MemoryIndexer.Mcp` dotnet-tool package. Replaced with
  the build-from-source steps that actually work today.
- `serverInfo.Version` (stdio + HTTP transports) and the HTTP `/` info endpoint's `version` field
  were hardcoded literals (`"0.1.0"`/`"0.3.0"`) that had drifted from the package version since
  introduction. Now read from assembly metadata.

### Added
- `MockEmbeddingService` and `MockTextCompletionService` log an explicit `Warning` on construction
  noting that their output is non-semantic/placeholder and unsuitable for production, so a Mock
  provider silently active in a real deployment is now observable instead of a surprise.
- The `NotSupportedException` thrown for an unimplemented `Embedding`/`Completion` provider now
  names the fix (register a real service, or set the provider to `Mock` for local development)
  instead of only stating the requirement.

### Removed
- `samples/WebApiClient` — not wired into `MemoryIndexer.slnx`, referenced from nowhere else in the
  repo, failed to restore (`NU1903` on a vulnerable transitive `Microsoft.OpenApi`), and its
  `Program.cs` referenced `EmbeddingProvider.Local`, which does not compile against the current
  enum. Dead since the 0.16.0 provider-architecture change.

## [v0.16.1]

**Gap notice — not a release entry.** Releases from v0.7.0 through v0.16.1 were published without
being recorded here. Reconstructing them now would mean describing changes from memory rather than
from a record, so the gap is marked instead of filled: for anything in that range, read the commit
history. Entries resume from the next release.

## [v0.6.0] - 2026-01-09

### Production Readiness Release

This release focuses on production-ready infrastructure: comprehensive observability, backup/restore capabilities, resource management, and a simplified provider architecture.

#### Highlights
- **Observability**: Full OpenTelemetry integration with distributed tracing and semantic conventions
- **Backup/Restore**: Export/import memories with checksum verification and conflict resolution
- **Resource Management**: Per-user/tenant limits with enforcement and usage tracking
- **Provider Architecture**: Simplified to Local (LMSupply) and Mock providers; interface-based design for external implementations

#### Provider Architecture Changes (Breaking)
- **Removed**: Built-in Ollama/OpenAI implementations
- **Added**: `LocalEmbeddingService` (LMSupply.Embedder), `LocalTextCompletionService` (LMSupply.Generator)
- **Interface-based design**: Register your own `IEmbeddingService`/`ITextCompletionService` for external LLMs

#### New MCP Tools
- `ExportMemories`, `ImportMemories`, `GetBackupStats` - Backup/restore operations
- `GetUsage`, `GetLimits`, `CanStore`, `CanStoreBatch`, `GetTenantUsage`, `GetGlobalSummary`, `RefreshUsage` - Resource management

See preview releases below for detailed changes.

**Tests**: 1148 passing (237 core + 911 SDK)

---

## [v0.6.0-preview.5] - 2026-01-09

### LocalTextCompletionService

Adds local text generation support using LMSupply.Generator, enabling fully offline LLM inference without external API dependencies.

#### New Features
- **LocalTextCompletionService**: ONNX-based text generation using LMSupply.Generator
  - Supports Phi-4, Phi-3.5, Llama 3.2, Qwen 2.5, Gemma 2 models
  - Automatic model download and caching from HuggingFace
  - GPU acceleration support (CUDA, DirectML, CoreML)
  - Lazy model loading with thread-safe initialization
- **CompletionProvider.Local**: New enum value for local completion
- **Completion Telemetry**: `CompletionOperations` counter, `CompletionLatency` histogram

#### Configuration
```json
{
  "MemoryIndexer": {
    "Completion": {
      "Provider": "Local",
      "Model": "microsoft/Phi-4-mini-instruct-onnx"
    }
  }
}
```

#### Supported Models
| Model | Parameters | Context | License |
|-------|------------|---------|---------|
| Phi-4-mini | 3.8B | 16K | MIT |
| Phi-4 | 14B | 16K | MIT |
| Phi-3.5-mini | 3.8B | 128K | MIT |
| Llama-3.2-1B | 1B | 128K | Llama |
| Llama-3.2-3B | 3B | 128K | Llama |
| Qwen2.5-3B | 3B | 128K | Apache 2.0 |

**Tests**: All 1148 tests passing (237 core + 911 SDK)

---

## [v0.6.0-preview.4] - 2026-01-09

### Provider Architecture Simplification

This preview removes built-in Ollama/OpenAI implementations in favor of interface-based design. Memory Indexer now focuses on memory management while delegating LLM/embedding concerns to external implementations.

#### Breaking Changes
- **Removed**: `OllamaEmbeddingService`, `OpenAIEmbeddingService` - Use external implementations or `LocalEmbeddingService` (LMSupply)
- **Removed**: `OllamaCompletionService`, `OpenAICompletionService` - Register your own `ITextCompletionService`
- **Removed**: `GpuStackEmbeddingTests` - Integration tests for removed services
- **Default Changed**: `CompletionOptions.Provider` now defaults to `Mock` instead of `Ollama`

#### Built-in Providers
- **Embedding**: `LocalEmbeddingService` (LMSupply), `MockEmbeddingService`
- **Completion**: `MockTextCompletionService` (new)

#### Interface-Based Design
For production use with external LLMs, register your own implementation before calling `AddMemoryIndexer()`:
```csharp
services.AddSingleton<IEmbeddingService, YourEmbeddingService>();
services.AddSingleton<ITextCompletionService, YourCompletionService>();
services.AddMemoryIndexer();
```

#### Future Package Structure (v0.7.0)
- `MemoryIndexer` - Core interfaces
- `MemoryIndexer.Sdk` - InMemory, SQLite, LMSupply
- `MemoryIndexer.Redis/PostgreSQL/Qdrant` - Storage backends
- `MemoryIndexer.Stack` - Full bundle

**Tests**: All 1150 tests passing (237 core + 913 SDK, -4 removed integration tests)

---

## [v0.6.0-preview.3] - 2026-01-09

### Resource Management

This preview adds comprehensive resource limit enforcement and usage tracking for multi-tenant deployments.

#### IResourceLimitEnforcer Interface (`IResourceLimitEnforcer.cs`)
- **Enforcement Methods**: `CanStoreAsync`, `CanStoreBatchAsync`
- **Query Methods**: `GetLimits`, `GetUsageAsync`
- **EnforcementResult**: IsAllowed, DenialReason, ExceededLimit, CurrentUsage, Limits
- **ResourceLimits**: MaxMemories, MaxStorageBytes, EnforcementEnabled, WarningThresholdPercent, Source
- **LimitType**: MemoryCount, StorageSize enum for exceeded limit identification

#### IUsageTracker Interface (`IUsageTracker.cs`)
- **Recording**: `RecordStore`, `RecordDelete`, `RecordTierPromotion`
- **Queries**: `GetUsage`, `GetTenantUsage`, `GetGlobalSummary`, `GetTrackedUsers`
- **Maintenance**: `RefreshFromStoreAsync`, `ClearUser`
- **ResourceUsage**: UserId, TenantId, MemoryCount, StorageSizeBytes, ByTier, ByType, CalculatedAt

#### InMemoryUsageTracker Implementation (`InMemoryUsageTracker.cs`)
- Thread-safe tracking with `ConcurrentDictionary` and `Interlocked` operations
- Per-user breakdown by Tier and MemoryType
- Tenant-level aggregation with user breakdown
- Global summary with top users by count and storage
- Automatic refresh from memory store

#### ResourceLimitEnforcer Implementation (`ResourceLimitEnforcer.cs`)
- Configuration-based limits via `ResourceLimitOptions`
- Tenant-specific limit overrides via `ITenantContext`
- OpenTelemetry telemetry for enforcement events and warnings
- Warning threshold detection (default 80%)

#### Configuration Options (`ResourceLimitOptions`)
- `MaxMemoriesPerUser`: Default 100,000
- `MaxStorageBytesPerUser`: Default 1GB
- `EnforcementEnabled`: Toggle for enforcement
- `WarningThresholdPercent`: Alert threshold (80%)

#### ResourceManagementTools MCP (`ResourceManagementTools.cs`)
- `GetUsage`: Get current resource usage statistics
- `GetLimits`: Get applicable resource limits
- `CanStore`: Check if store operation allowed
- `CanStoreBatch`: Check if batch operation allowed
- `GetTenantUsage`: Get tenant-level aggregation
- `GetGlobalSummary`: Get global usage statistics
- `RefreshUsage`: Force refresh from store

#### MCP MemoryTools Integration
- Pre-store enforcement check in `StoreMemory`
- Usage recording on successful store/delete
- Denial response with clear reason messaging

**Tests**: 43 new tests (ResourceLimitEnforcerTests: 19, InMemoryUsageTrackerTests: 24)
**Total Tests**: All 1154 tests passing (237 core + 917 SDK)

---

## [v0.6.0-preview.2] - 2026-01-09

### Memory Export/Import (Backup/Restore)

This preview adds complete backup and restore capabilities via JSON export/import.

#### IMemoryExporter Interface (`IMemoryExporter.cs`)
- **Export Operations**: `ExportAsync`, `ExportToStreamAsync`
- **Import Operations**: `ImportAsync`, `ImportFromStreamAsync`
- **ExportOptions**: UserId, SessionId, Since/Until filters, Tiers, Types, IncludeEmbeddings, IncludeMetadata
- **ImportOptions**: ConflictResolution, PreserveIds, ValidateChecksum, DryRun
- **ImportConflictResolution**: Skip, Replace, KeepNewer, KeepHigherConfidence, Fail

#### JsonMemoryExporter Implementation (`JsonMemoryExporter.cs`)
- JSON-based serialization with camelCase naming
- SHA256 checksum for data integrity verification
- Comprehensive conflict resolution strategies
- Activity tracing integration via `MemoryIndexerTelemetry`
- Statistics tracking: ByTier, ByType, UniqueUsers, EmbeddingsIncluded

#### BackupRestoreTools MCP (`BackupRestoreTools.cs`)
- `ExportMemories`: Export memories to JSON with filtering options
- `ImportMemories`: Import memories from JSON with conflict resolution
- `GetBackupStats`: Get export statistics without performing full export

#### InMemoryMemoryStore Enhancement
- Preserves explicitly set `CreatedAt`/`UpdatedAt` timestamps (only sets defaults when values are `default`)
- Enables accurate timestamp-based filtering for incremental backups

**Tests**: 11 new tests covering export, import, filtering, conflict resolution, streaming

---

## [v0.6.0-preview.1] - 2026-01-09

### OpenTelemetry Distributed Tracing

This preview adds comprehensive distributed tracing across all memory operations.

#### Activity Source Integration (`MemoryIndexerTelemetry`)
- **Source Name**: `MemoryIndexer` with version tracking
- **Store Operations**: `memory_indexer.store`, `memory_indexer.store_batch`
- **Recall Operations**: `memory_indexer.recall`, `memory_indexer.recall_advanced`
- **Update Operations**: `memory_indexer.update`, `memory_indexer.delete`
- **VCM Operations**: `memory_indexer.vcm_store`, `memory_indexer.vcm_recall`, `memory_indexer.vcm_sync`
- **Intelligence Operations**: `memory_indexer.classify`, `memory_indexer.summarize`, `memory_indexer.rerank`

#### Activity Tags (OpenTelemetry Semantic Conventions)
- `user.id`, `session.id`: User and session context
- `memory.type`, `memory.tier`, `memory.scope`: 3-axis model dimensions
- `memory.count`, `result.count`: Operation metrics
- `db.operation`, `db.system`: Database conventions
- Error tracking: `otel.status_code`, `exception.type`, `exception.message`

#### Instrumented Services
- `InstrumentedMemoryPrimitives`: Wraps IMemoryPrimitives with Activity spans
- `InstrumentedVCM`: Wraps IVirtualContextManager with Activity spans
- All intelligence services emit Activities for tracing

**Tests**: All 1111 tests passing (237 core + 874 SDK)

---

## [v0.5.0] - 2026-01-09

### Intelligence Integration Release

This release completes the v0.5.0 Intelligence Integration phase, exposing existing SDK intelligence features via MCP tools for LLM consumption with comprehensive documentation and testing.

#### Documentation: Advanced Intelligence Features (`docs/INTELLIGENCE.md`)
- **Conflict Resolution**: Contradiction detection and resolution strategies
  - `DetectContradiction`, `ResolveContradiction`, `AutoResolveContradiction`, `GetResolutionStrategy`
  - Configurable thresholds and semantic/rule-based hybrid detection
- **Adaptive Retrieval**: Intent-based query routing and tiered memory access
  - `ClassifyQueryIntent`, `AdaptiveRecall`, `TieredRecall`, `GetRetrievalRecommendation`
  - Query intent types: Factual, Contextual, Temporal, Relational, General
- **Graph Traversal**: Entity-based memory navigation and community detection
  - `DetectCommunities`, `ComputeImportance`, `GetTopEntities`, `FindRelatedMemories`, `ExtractSubgraph`
  - PageRank importance propagation, Label propagation community detection
- **Efficiency Features**: Token budget monitoring, recall pattern analysis, configuration validation
- **OpenTelemetry Metrics**: Complete observability integration

#### Integration Tests (`IntelligenceIntegrationTests.cs`)
- 17 tests covering complete intelligence pipeline
- Configuration validation (valid, invalid, Baddeley warnings)
- Token budget monitoring (sessions, thresholds, recommendations)
- Recall pattern analysis (duplicates, recommendations)
- Query intent classification (Factual, Contextual, Temporal)
- Conflict resolution workflow (detection, strategy, resolution)
- Full pipeline integration test

#### DI Registration Fix
- Registered `IQueryIntentClassifier` → `LocalQueryIntentClassifier` in `ServiceCollectionExtensions`
- Enables query intent classification via dependency injection

**Tests**: All 1100 tests passing (237 core + 863 SDK)

---

## [v0.5.0-preview.2] - 2026-01-09

### Production Polish Phase

This preview adds configuration validation, token budget awareness, and complete OTel intelligence metrics.

#### Token Budget Awareness Hooks (`ITokenBudgetMonitor`)
- Session-level token tracking with configurable warning thresholds
- Events: `OnBudgetWarning`, `OnBudgetExceeded`, `OnSessionEnded`
- Token estimation (~4 chars/token approximation)
- Recommendation system: Continue → ReduceScope → Compress → Conserve → Stop
- Operation breakdown tracking for analysis
- Global stats aggregation across sessions
- 16 tests covering all functionality

#### Configuration Validation (`IConfigurationValidator`)
- Validates all `MemoryIndexerOptions` sections at startup
- Returns structured errors and warnings
- Validates thresholds (0-1 ranges), positive values, required fields
- Cross-field constraints (MaxLimit >= DefaultLimit)
- Cognitive model warnings (Baddeley's 7±2 capacity)
- Type distribution sum validation
- API key warnings for cloud providers
- 21 tests covering comprehensive validation scenarios

#### Complete OpenTelemetry Intelligence Metrics
- **Counters**: Classifications, Summarizations, Deduplications, Conflict detections, Entity extractions, Rerankings, Tier promotions, Token budget warnings/exceeded, Graph queries
- **Histograms**: Classification, Summarization, Deduplication, Reranking, Graph query latency, Token budget usage ratio
- Helper methods for all intelligence operations with appropriate tags

**Tests**: All 1085 tests passing (237 core + 848 SDK)

---

## [v0.5.0-preview.1] - 2026-01-09

### Intelligence Integration Preview

This preview release exposes existing SDK intelligence features via MCP tools for LLM consumption.

#### New MCP Tools

**Graph Traversal Tools** (`GraphTraversalTools.cs`):
- `DetectCommunities` - Detect memory clusters using label propagation algorithm
- `GetCommunityMemories` - Get all memories in a specific community
- `GetCommunitySummary` - Get topic labels and key entities for a community
- `ComputeImportance` - Run PageRank to compute entity importance scores
- `GetEntityImportance` - Get importance score for a specific entity
- `GetTopEntities` - Get ranked list of most important entities
- `FindRelatedMemories` - Find memories related through shared entities
- `ExtractSubgraph` - Extract focused subgraph around specific memories

**Conflict Resolution Tools** (`ConflictResolutionTools.cs`):
- `DetectContradiction` - Detect if new content contradicts existing memories
- `ResolveContradiction` - Resolve contradiction between new content and existing memory
- `AutoResolveContradiction` - Automatically detect and resolve contradictions
- `GetResolutionStrategy` - Get recommendation for handling contradiction types

**Adaptive Retrieval Tools** (`AdaptiveRetrievalTools.cs`):
- `ClassifyQueryIntent` - Classify query intent for optimal retrieval strategy
- `AdaptiveRecall` - Smart retrieval with auto-selected strategy based on intent
- `TieredRecall` - Retrieve from specific tiers with custom priority order
- `GetRetrievalRecommendation` - Get recommendations for information type retrieval

#### Efficiency Improvements

**Session-level Recall Caching** (`OptimizedRecallService`):
- Query result caching with SHA256 cache keys for collision resistance
- TTL controlled via `LatencyOptions.QueryCacheTtlMinutes` (default: 10 min)
- `RecallCacheStatistics` for monitoring: hits, misses, duplicates, hit ratio
- Eliminates redundant embedding generation and vector search operations

**Recall Pattern Telemetry** (`RecallPatternAnalyzer`):
- Duplicate query detection with per-user tracking
- Rapid-fire recall pattern detection (configurable threshold)
- Per-user and global statistics (`RecallPatternStatistics`)
- Alert generation for problematic patterns (`RecallPatternAlert`)
- Optimization recommendations: caching, batching, query consolidation

**OpenTelemetry Metrics** (`MemoryIndexerTelemetry`):
- `memory_indexer.query_cache_hits` - Query result cache hits
- `memory_indexer.duplicate_recalls` - Duplicate recall queries detected
- `memory_indexer.rapid_fire_recalls` - Rapid-fire patterns detected
- Helper methods: `RecordQueryCacheHit`, `RecordDuplicateRecall`, `RecordRapidFireRecall`

#### Technical Details
- All tools use existing SDK intelligence services (no new implementations)
- GraphTraversalTools uses `IMemoryGraphService`, `IImportancePropagator`, and `ICommunityDetector`
- ConflictResolutionTools uses `IContradictionDetector` and `IContradictionResolver`
- AdaptiveRetrievalTools uses `IQueryIntentClassifier` and `TieredMemoryRetriever`
- Tests: All 1048 tests passing (216 core + 832 SDK)

#### Lessons Learned (TwentyQuestionsGame Evaluation)

**Validated Strengths:**
- Recall latency ~5ms (sufficient for real-time conversation)
- Core memory similarity 0.95 (critical information preserved)
- Cognitive compliance (7±2 rule) working correctly
- 21-minute session with zero errors

**Identified Improvements (added to v0.5.0 roadmap):**
- Session-level recall caching needed (LLM made 3x identical queries per turn)
- Recall pattern telemetry for detecting inefficient usage
- Token budget awareness hooks for resource monitoring

---

## [v0.4.0] - 2026-01-09

### Cognitive Architecture Completion

This release completes the 3-Axis Cognitive Memory Architecture (Type × Scope × Tier) with full tier promotion pipeline and cognitive compliance validation.

#### Phase 60: Test Code Warning Fixes
- **Fixed**: CS0219, CS8602, CS8625, xUnit2002, xUnit1026, xUnit2013 warnings in tests
- **Scope**: 5 test files across MemoryIndexer.Tests and MemoryIndexer.Sdk.Tests
- **Pattern**: Null checks for Metadata, proper xUnit assertion usage
- **Tests**: All 1015 tests passing (216 core + 799 SDK)

#### Phase 59: Benchmarks and Documentation
- **Added**: `benchmarks/run_bench.ps1` PowerShell script for automated benchmarks
- **Added**: `docs/BENCHMARKS.md` with detailed performance measurements
- **Updated**: README.md simplified with core architecture and quick start
- **Performance**: Store ~2.2μs, Recall ~1.5μs, Vector search ~812ns

#### Phase 58: Null Reference Warning Fixes
- **Fixed**: 19 CS8602/CS8603/CS8604 nullable warnings in source code
- **Scope**: MemoryPrimitivesService, MemoryService, AdvancedMemoryTools, MemoryTools
- **Pattern**: `??=` initialization for Metadata, `?? []` coalescing for collections
- **Files**: Core services and MCP tools

#### Phase 56: Per-User Cognitive Compliance Fix
- **Fixed**: Cognitive compliance check now evaluates per-user instead of globally
- **Root Cause**: Compliance summed Short tier across all users; enforcement was per-user
- **Impact**: Baddeley's 7±2 model correctly applies to each user (mind) independently
- **Files**: `samples/TwentyQuestionsGame/Benchmark/BenchmarkResult.cs`, `GameRunner.cs`

#### Phase 55: Deduplication→Confirmation Integration
- **Feature**: Duplicate detection now auto-confirms memories
- **Mechanism**: Repeated mention of facts triggers implicit confirmation
- **Files**: `MemoryPrimitivesService.cs`, `IDeduplicationService.cs`

#### Phase 53: Memory Confirmation Primitive
- **Feature**: New `memory_confirm` MCP tool for explicit confirmation
- **Purpose**: Enables Archive tier promotion eligibility (AND logic)
- **API**: `ConfirmAsync(ConfirmRequest request)`
- **Files**: `IMemoryPrimitives.cs`, `MemoryPrimitivesService.cs`, `MemoryTools.cs`

#### Phase 52: Long→Archive Promotion Pipeline
- **Feature**: Complete tier promotion from Long (T2) to Archive (T3)
- **Logic**: AND requirements - Confidence ≥ 0.8 AND ConfirmCount ≥ 3
- **Service**: `ILongTermPromoter` / `LongTermPromoterService`
- **Files**: `MemoryPromotionBackgroundService.cs`

#### Phase 51: Working Memory Capacity Enforcement
- **Feature**: Baddeley's 7±2 capacity limit for Short tier
- **Behavior**: Auto-promotes oldest items when capacity exceeded
- **Config**: `WorkingMemoryOptions.Capacity` (default: 9)
- **Files**: `MemoryPrimitivesService.cs`, `MemoryIndexerOptions.cs`

#### Phase 50: Cognitive Compliance Metrics Revision
- **Change**: Revised compliance checks aligned with cognitive science
- **Metrics**: WorkingMemory(7±2), HealthyTierFlow
- **Files**: `samples/TwentyQuestionsGame/Game/GameRunner.cs`

#### Phase 49: Cognitive-Aware Tier Selection
- **Feature**: Content-based tier assignment in game sample
- **Logic**: Game rules → Short, Q&A history → Long
- **Files**: `samples/TwentyQuestionsGame/ToolCall/ToolCallExecutor.cs`

#### Phase 48: Duplicate Question Bug Fix
- **Fixed**: Beta agent asking semantically duplicate questions
- **Solution**: Enhanced reasoning chain in BetaSystemPrompt
- **Files**: `samples/TwentyQuestionsGame/Prompts/BetaSystemPrompt.md`

### Architecture Highlights

**3-Axis Memory Model** (Type × Scope × Tier):
- **Type**: Episodic, Semantic, Procedural, Fact, Reflection (Tulving)
- **Scope**: Turn, Topic, Session, User (temporal reach)
- **Tier**: Buffer, Short, Long, Archive (Atkinson-Shiffrin + Baddeley)

```
Tier Promotion Pipeline:
┌─────────────────────────────────────────────────────────┐
│  Buffer (T0) - Sensory Store (Atkinson-Shiffrin)        │
│  TTL: 60s idle OR 500 tokens OR 3 turns                 │
├─────────────────────────────────────────────────────────┤
│  Short (T1) - Working Memory (Baddeley's 7±2)           │
│  Capacity: 9 items, auto-promote to Long when exceeded  │
├─────────────────────────────────────────────────────────┤
│  Long (T2) - Episodic Memory (Tulving)                  │
│  Session-level events and experiences                   │
├─────────────────────────────────────────────────────────┤
│  Archive (T3) - Semantic Memory (Tulving)               │
│  Promotion: Confidence ≥ 0.8 AND Confirms ≥ 3           │
└─────────────────────────────────────────────────────────┘
```

### Breaking Changes

None in this release.

### Dependencies

- .NET 10.0
- ModelContextProtocol 0.5.0-preview.1
- Microsoft.Extensions.VectorData.Abstractions 9.7.0
- LMSupply 0.8.10
- OpenAI 2.8.0
- Swashbuckle.AspNetCore 10.1.0

---

## [v0.3.0] - Previous Release

See git history for earlier changes.
