using System.ComponentModel;
using System.Text.Json;
using MemoryIndexer.Interfaces;
using MemoryIndexer.Models;
using MemoryIndexer.Services;
using ModelContextProtocol.Server;
using Microsoft.Extensions.Options;
using MemoryIndexer.Configuration;

namespace MemoryIndexer.Sdk.Mcp.Tools;

/// <summary>
/// MCP tools for memory operations.
/// </summary>
/// <remarks>
/// <c>store_memory</c> and <c>recall_memory</c> are the SDK's own remember and recall (<see cref="IMemoryService.RememberAsync"/>,
/// <see cref="IMemoryPrimitives.RetrieveAsync"/>): the same classification and small-talk drop, and the same ranking — whose
/// recency reads <c>occurredAt</c> — as an application calling the SDK. The other tools work on stored memories by id.
/// </remarks>
[McpServerToolType]
public sealed class MemoryTools(
    IMemoryService sdkMemory,
    MemoryService memoryService,
    IMemoryStore memoryStore,
    IMemoryPrimitives memoryPrimitives,
    IResourceLimitEnforcer? resourceEnforcer = null,
    IUsageTracker? usageTracker = null,
    IOptions<MemoryIndexerOptions> indexerOptions = null!)
{

    /// <summary>
    /// Stores new content in long-term memory with semantic indexing.
    /// </summary>
    /// <param name="content">The content to memorize.</param>
    /// <param name="type">Memory type: episodic (events), semantic (facts), procedural (how-to), fact (specific facts). Omitted:
    /// the classifier decides, and small talk ("thanks!") is not stored. Given: kept as that type.</param>
    /// <param name="importance">Importance score from 0.0 (trivial) to 1.0 (critical). Omitted: the classifier's score.</param>
    /// <param name="tags">Optional comma-separated tags for categorization.</param>
    /// <param name="sessionId">Optional session ID to group related memories.</param>
    /// <param name="namespace">Optional namespace for memory isolation (e.g. a workspace or project id).</param>
    /// <param name="occurredAt">Optional ISO 8601 time the content was said or happened, when that is not now.</param>
    /// <param name="sourceRef">Optional id of the message or turn the content comes from; <c>forget_source</c> takes it.</param>
    /// <param name="inReplyTo">Optional question the content answers; kept with it, so "No." is stored and found.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Result with the stored memory ID.</returns>
    [McpServerTool(ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Store content in long-term memory with semantic indexing. Use this to remember important information, facts, preferences, or events from conversations. Without a type, the content is classified and small talk is not stored.")]
    public async Task<StoreMemoryResult> StoreMemory(
        [Description("The content to memorize")] string content,
        [Description("Memory type: episodic, semantic, procedural, or fact. Omit to let the classifier decide")] string? type = null,
        [Description("Importance score (0.0 to 1.0). Omit to let the classifier decide")] float? importance = null,
        [Description("Comma-separated tags for categorization")] string? tags = null,
        [Description("Session ID to group related memories")] string? sessionId = null,
        [Description("Namespace for memory isolation (e.g., workspace or project ID)")] string? @namespace = null,
        [Description("When the content was said or happened, as an ISO 8601 time (e.g. 2026-05-02T09:30:00Z), if not now - for a conversation imported from a log")] string? occurredAt = null,
        [Description("Id of the message or turn the content comes from, so it can be forgotten by that id later (forget_source)")] string? sourceRef = null,
        [Description("The question the content answers, when it means little without it (e.g. \"No.\"). It is kept with the content")] string? inReplyTo = null,
        CancellationToken cancellationToken = default)
    {
        DateTimeOffset? occurred = null;
        if (!string.IsNullOrWhiteSpace(occurredAt))
        {
            if (!DateTimeOffset.TryParse(occurredAt, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed))
            {
                return new StoreMemoryResult
                {
                    Success = false,
                    Message = $"occurredAt is not an ISO 8601 time: '{occurredAt}'"
                };
            }

            occurred = parsed;
        }

        // Check resource limits before storing (Phase v0.6.0-γ)
        if (resourceEnforcer != null)
        {
            var estimatedSize = content.Length * 2; // UTF-16 estimate
            var enforcementResult = await resourceEnforcer.CanStoreAsync(indexerOptions.Value.DefaultUserId, estimatedSize, cancellationToken);
            if (!enforcementResult.IsAllowed)
            {
                return new StoreMemoryResult
                {
                    Success = false,
                    Message = $"Resource limit exceeded: {enforcementResult.DenialReason}"
                };
            }
        }

        MemoryType? memoryType = string.IsNullOrWhiteSpace(type) ? null : ParseMemoryType(type);
        Dictionary<string, string>? metadata = string.IsNullOrWhiteSpace(tags) ? null : new() { ["tags"] = tags };

        var memory = await sdkMemory.RememberAsync(
            indexerOptions.Value.DefaultUserId,
            sessionId,
            content,
            @namespace: @namespace,
            type: memoryType,
            occurredAt: occurred,
            importance: importance,
            metadata: metadata,
            sourceRef: sourceRef,
            inReplyTo: inReplyTo,
            cancellationToken: cancellationToken);

        if (memory is null)
        {
            return new StoreMemoryResult
            {
                Success = true,
                Message = "Not stored: classified as small talk. Pass a type to keep it, or inReplyTo when it answers a question."
            };
        }

        // Record usage after successful store (Phase v0.6.0-γ)
        if (usageTracker != null)
        {
            var storedSize = (content.Length * 2) + (memory.Embedding?.Length * 4 ?? 0) + 200;
            usageTracker.RecordStore(indexerOptions.Value.DefaultUserId, storedSize, memory.Tier, memory.Type);
        }

        return new StoreMemoryResult
        {
            Success = true,
            MemoryId = memory.Id.ToString(),
            Message = $"Memory stored successfully with ID {memory.Id}"
        };
    }

    /// <summary>
    /// Searches memories using semantic similarity to find relevant past information.
    /// </summary>
    /// <param name="query">The search query to find relevant memories.</param>
    /// <param name="limit">Maximum number of results to return (1-20).</param>
    /// <param name="type">Optional filter by memory type.</param>
    /// <param name="sessionId">Optional filter by session ID.</param>
    /// <param name="namespace">Optional filter by namespace.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>List of relevant memories with similarity scores.</returns>
    [McpServerTool(ReadOnly = true, OpenWorld = false)]
    [Description("Search memories using semantic similarity. Use this to recall relevant past information, facts, or events based on a query.")]
    public async Task<RecallMemoryResult> RecallMemory(
        [Description("Search query to find relevant memories")] string query,
        [Description("Maximum results (1-20)")] int limit = 5,
        [Description("Filter by memory type: episodic, semantic, procedural, or fact")] string? type = null,
        [Description("Filter by session ID")] string? sessionId = null,
        [Description("Filter by namespace")] string? @namespace = null,
        CancellationToken cancellationToken = default)
    {
        limit = Math.Clamp(limit, 1, 20);
        MemoryType[]? types = null;

        if (!string.IsNullOrWhiteSpace(type))
        {
            types = [ParseMemoryType(type)];
        }

        var results = await memoryPrimitives.RetrieveAsync(new RetrieveRequest
        {
            UserId = indexerOptions.Value.DefaultUserId,
            Query = query,
            Limit = limit,
            SessionId = sessionId,
            Namespace = @namespace,
            Types = types,
        }, cancellationToken);

        return new RecallMemoryResult
        {
            Success = true,
            Count = results.Count,
            Memories = results.Select(r => new MemoryItem
            {
                Id = r.Memory.Id.ToString(),
                Content = r.Memory.Content,
                Type = r.Memory.Type.ToString().ToLowerInvariant(),
                Score = r.Score,
                Importance = r.Memory.ImportanceScore,
                CreatedAt = r.Memory.CreatedAt,
                AccessCount = r.Memory.AccessCount,
                Namespace = r.Memory.Namespace
            }).ToList()
        };
    }

    /// <summary>
    /// Retrieves all stored memories with optional filtering.
    /// </summary>
    /// <param name="limit">Maximum number of memories to return.</param>
    /// <param name="type">Optional filter by memory type.</param>
    /// <param name="sessionId">Optional filter by session ID.</param>
    /// <param name="namespace">Optional filter by namespace.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>List of all matching memories.</returns>
    [McpServerTool(ReadOnly = true, OpenWorld = false)]
    [Description("Get all stored memories with optional filtering. Use this to review what has been memorized.")]
    public async Task<GetAllMemoriesResult> GetAllMemories(
        [Description("Maximum memories to return")] int limit = 50,
        [Description("Filter by memory type")] string? type = null,
        [Description("Filter by session ID")] string? sessionId = null,
        [Description("Filter by namespace")] string? @namespace = null,
        CancellationToken cancellationToken = default)
    {
        var options = new MemoryFilterOptions
        {
            Limit = Math.Clamp(limit, 1, 100),
            SessionId = sessionId,
            Namespace = @namespace,
            OrderBy = MemoryOrderBy.CreatedAtDesc
        };

        if (!string.IsNullOrWhiteSpace(type))
        {
            options.Types = [ParseMemoryType(type)];
        }

        var memories = await memoryService.GetAllAsync(indexerOptions.Value.DefaultUserId, options, cancellationToken);
        var count = await memoryStore.GetCountAsync(indexerOptions.Value.DefaultUserId, cancellationToken);

        return new GetAllMemoriesResult
        {
            Success = true,
            TotalCount = count,
            ReturnedCount = memories.Count,
            Memories = memories.Select(m => new MemoryItem
            {
                Id = m.Id.ToString(),
                Content = m.Content,
                Type = m.Type.ToString().ToLowerInvariant(),
                Score = m.ImportanceScore,
                Importance = m.ImportanceScore,
                CreatedAt = m.CreatedAt,
                AccessCount = m.AccessCount,
                Namespace = m.Namespace
            }).ToList()
        };
    }

    /// <summary>
    /// Updates an existing memory's content or metadata.
    /// </summary>
    /// <param name="memoryId">The ID of the memory to update.</param>
    /// <param name="content">New content (leave empty to keep existing).</param>
    /// <param name="importance">New importance score (leave null to keep existing).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Update result.</returns>
    [McpServerTool(ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Update an existing memory's content or importance. Use this to correct or enhance stored information.")]
    public async Task<UpdateMemoryResult> UpdateMemory(
        [Description("Memory ID to update")] string memoryId,
        [Description("New content (empty to keep existing)")] string? content = null,
        [Description("New importance score (null to keep existing)")] float? importance = null,
        CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParse(memoryId, out var id))
        {
            return new UpdateMemoryResult
            {
                Success = false,
                Message = "Invalid memory ID format"
            };
        }

        var updated = false;

        if (!string.IsNullOrWhiteSpace(content))
        {
            updated = await memoryService.UpdateContentAsync(indexerOptions.Value.DefaultUserId, id, content, cancellationToken);
        }

        if (importance.HasValue)
        {
            updated = await memoryService.UpdateImportanceAsync(indexerOptions.Value.DefaultUserId, id, importance.Value, cancellationToken) || updated;
        }

        return new UpdateMemoryResult
        {
            Success = updated,
            Message = updated ? "Memory updated successfully" : "Memory not found or no changes made"
        };
    }

    /// <summary>
    /// Deletes a memory by its ID.
    /// </summary>
    /// <param name="memoryId">The ID of the memory to delete.</param>
    /// <param name="permanent">If true (default), the memory and its text are removed. If false, it is only hidden (soft delete).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Delete result.</returns>
    [McpServerTool(ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Delete a memory by its ID. Use this to remove outdated or incorrect information.")]
    public async Task<DeleteMemoryResult> DeleteMemory(
        [Description("Memory ID to delete")] string memoryId,
        [Description("Remove the memory and its text (true, default) or only hide it (false)")] bool permanent = true,
        CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParse(memoryId, out var id))
        {
            return new DeleteMemoryResult
            {
                Success = false,
                Message = "Invalid memory ID format"
            };
        }

        // Get memory details for usage tracking before deletion (Phase v0.6.0-γ)
        MemoryUnit? memoryForTracking = null;
        if (usageTracker != null)
        {
            memoryForTracking = await memoryStore.GetByIdAsync(indexerOptions.Value.DefaultUserId, id, cancellationToken);
        }

        // The primitives take it out of working memory too; a memory already soft-deleted is visible only to the store
        var deleted = await memoryPrimitives.DeleteAsync(
                new DeleteRequest { UserId = indexerOptions.Value.DefaultUserId, MemoryId = id, HardDelete = permanent, ForceLocked = true },
                cancellationToken)
            || await memoryService.DeleteAsync(indexerOptions.Value.DefaultUserId, id, permanent, cancellationToken);

        // Record deletion in usage tracker (Phase v0.6.0-γ)
        if (deleted && usageTracker != null && memoryForTracking != null)
        {
            var size = (memoryForTracking.Content?.Length * 2 ?? 0) +
                       (memoryForTracking.Embedding?.Length * 4 ?? 0) + 200;
            usageTracker.RecordDelete(indexerOptions.Value.DefaultUserId, size, memoryForTracking.Tier, memoryForTracking.Type);
        }

        return new DeleteMemoryResult
        {
            Success = deleted,
            Message = deleted
                ? (permanent ? "Memory permanently deleted" : "Memory marked as deleted")
                : "Memory not found"
        };
    }

    /// <summary>
    /// Forgets everything one message or turn said.
    /// </summary>
    /// <param name="sourceRef">The id the content was stored with (<c>sourceRef</c>).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>How many memories and profile facts were removed.</returns>
    [McpServerTool(ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Permanently forget what one message or turn said: the memories stored with that sourceRef, the summaries and merges made from them (whole, even when other messages are in them), and the profile facts only it stated. Cannot be undone.")]
    public async Task<ForgetSourceResult> ForgetSource(
        [Description("The sourceRef the content was stored with, exactly")] string sourceRef,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourceRef))
        {
            return new ForgetSourceResult { Success = false, Message = "sourceRef is empty" };
        }

        var userId = indexerOptions.Value.DefaultUserId;
        var removed = await sdkMemory.ForgetSourceAsync(userId, sourceRef, cancellationToken);

        // Built from the memories, and kept until it is rebuilt
        KnowledgeGraphTools.DropCachedGraph(userId);

        return new ForgetSourceResult
        {
            Success = true,
            Removed = removed,
            Message = removed == 0 ? "No stored memory or profile fact names that sourceRef" : $"Removed {removed} memories and profile facts"
        };
    }

    /// <summary>
    /// Gets detailed information about a specific memory.
    /// </summary>
    /// <param name="memoryId">The ID of the memory to retrieve.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Memory details.</returns>
    [McpServerTool(ReadOnly = true, OpenWorld = false)]
    [Description("Get detailed information about a specific memory by its ID.")]
    public async Task<GetMemoryResult> GetMemory(
        [Description("Memory ID to retrieve")] string memoryId,
        CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParse(memoryId, out var id))
        {
            return new GetMemoryResult
            {
                Success = false,
                Message = "Invalid memory ID format"
            };
        }

        var memory = await memoryService.GetByIdAsync(indexerOptions.Value.DefaultUserId, id, cancellationToken);

        if (memory is null)
        {
            return new GetMemoryResult
            {
                Success = false,
                Message = "Memory not found"
            };
        }

        return new GetMemoryResult
        {
            Success = true,
            Memory = new MemoryDetail
            {
                Id = memory.Id.ToString(),
                Content = memory.Content,
                Type = memory.Type.ToString().ToLowerInvariant(),
                Importance = memory.ImportanceScore,
                CreatedAt = memory.CreatedAt,
                UpdatedAt = memory.UpdatedAt,
                LastAccessedAt = memory.LastAccessedAt,
                AccessCount = memory.AccessCount,
                SessionId = memory.SessionId,
                Namespace = memory.Namespace,
                Topics = memory.Topics ?? [],
                Entities = memory.Entities ?? [],
                Metadata = memory.Metadata ?? []
            }
        };
    }

    /// <summary>
    /// Confirms a memory, incrementing its confirmation count.
    /// Used for Archive tier promotion eligibility (AND logic: ConfirmCount >= 3).
    /// </summary>
    /// <param name="memoryId">The ID of the memory to confirm.</param>
    /// <param name="confidenceBoost">Optional confidence boost (0-0.2).</param>
    /// <param name="source">Source of confirmation.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Confirmation result.</returns>
    [McpServerTool(ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Confirm a memory to increase its confirmation count. Memories with 3+ confirmations and high confidence become eligible for Archive tier promotion.")]
    public async Task<ConfirmMemoryResult> ConfirmMemory(
        [Description("Memory ID to confirm")] string memoryId,
        [Description("Optional confidence boost (0-0.2)")] float? confidenceBoost = null,
        [Description("Source of confirmation (e.g., 'user', 'deduplication')")] string? source = null,
        CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParse(memoryId, out var id))
        {
            return new ConfirmMemoryResult
            {
                Success = false,
                Message = "Invalid memory ID format"
            };
        }

        var result = await memoryPrimitives.ConfirmAsync(new ConfirmRequest
        {
            UserId = indexerOptions.Value.DefaultUserId,
            MemoryId = id,
            ConfidenceBoost = confidenceBoost,
            Source = source ?? "mcp_tool"
        }, cancellationToken);

        if (result is null)
        {
            return new ConfirmMemoryResult
            {
                Success = false,
                Message = $"Memory {id} not found"
            };
        }

        return new ConfirmMemoryResult
        {
            Success = true,
            Message = result.IsArchiveEligible
                ? $"Memory confirmed ({result.NewConfirmCount} confirmations). Now eligible for Archive promotion!"
                : $"Memory confirmed ({result.NewConfirmCount}/3 confirmations, {result.NewConfidence:F2}/0.80 confidence)",
            PreviousConfirmCount = result.PreviousConfirmCount,
            NewConfirmCount = result.NewConfirmCount,
            PreviousConfidence = result.PreviousConfidence,
            NewConfidence = result.NewConfidence,
            IsArchiveEligible = result.IsArchiveEligible
        };
    }

    private static MemoryType ParseMemoryType(string type) => type.ToLowerInvariant() switch
    {
        "episodic" => MemoryType.Episodic,
        "semantic" => MemoryType.Semantic,
        "procedural" => MemoryType.Procedural,
        "fact" => MemoryType.Fact,
        _ => MemoryType.Episodic
    };
}

#region Result DTOs

public sealed class StoreMemoryResult
{
    public bool Success { get; set; }
    public string? MemoryId { get; set; }
    public string? Message { get; set; }
}

public sealed class RecallMemoryResult
{
    public bool Success { get; set; }
    public int Count { get; set; }
    public List<MemoryItem> Memories { get; set; } = [];
}

public sealed class GetAllMemoriesResult
{
    public bool Success { get; set; }
    public long TotalCount { get; set; }
    public int ReturnedCount { get; set; }
    public List<MemoryItem> Memories { get; set; } = [];
}

public sealed class UpdateMemoryResult
{
    public bool Success { get; set; }
    public string? Message { get; set; }
}

public sealed class ForgetSourceResult
{
    public bool Success { get; set; }
    public int Removed { get; set; }
    public string? Message { get; set; }
}

public sealed class DeleteMemoryResult
{
    public bool Success { get; set; }
    public string? Message { get; set; }
}

public sealed class GetMemoryResult
{
    public bool Success { get; set; }
    public string? Message { get; set; }
    public MemoryDetail? Memory { get; set; }
}

public sealed class MemoryItem
{
    public string Id { get; set; } = default!;
    public string Content { get; set; } = default!;
    public string Type { get; set; } = default!;
    public float Score { get; set; }
    public float Importance { get; set; }
    public DateTime CreatedAt { get; set; }
    public int AccessCount { get; set; }
    public string? Namespace { get; set; }
}

public sealed class MemoryDetail
{
    public string Id { get; set; } = default!;
    public string Content { get; set; } = default!;
    public string Type { get; set; } = default!;
    public float Importance { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? LastAccessedAt { get; set; }
    public int AccessCount { get; set; }
    public string? SessionId { get; set; }
    public string? Namespace { get; set; }
    public List<string> Topics { get; set; } = [];
    public List<string> Entities { get; set; } = [];
    public Dictionary<string, string> Metadata { get; set; } = [];
}

/// <summary>
/// Result of confirming a memory (Phase 53).
/// </summary>
public sealed class ConfirmMemoryResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = default!;
    public int PreviousConfirmCount { get; set; }
    public int NewConfirmCount { get; set; }
    public float PreviousConfidence { get; set; }
    public float NewConfidence { get; set; }
    public bool IsArchiveEligible { get; set; }
}

#endregion
