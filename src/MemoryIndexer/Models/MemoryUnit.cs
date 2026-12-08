using System.Text.Json;

namespace MemoryIndexer.Models;

/// <summary>
/// Represents a single unit of memory stored in the system.
/// Core entity of the tiered memory architecture.
/// </summary>
/// <remarks>
/// Research reference: research-03.md, research-04.md
/// - Supports Working/Session/User tier placement
/// - Implements Ebbinghaus stability model for forgetting curve
/// - Tracks promotion/demotion history between tiers
/// </remarks>
public sealed class MemoryUnit
{
    /// <summary>
    /// Unique identifier for this memory unit.
    /// </summary>
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>
    /// The user or tenant this memory belongs to.
    /// Used for multi-tenant isolation.
    /// </summary>
    public string UserId { get; set; } = default!;

    /// <summary>
    /// Optional session identifier for grouping related memories.
    /// </summary>
    public string? SessionId { get; set; }

    /// <summary>
    /// Optional namespace for sub-user memory isolation.
    /// Used in multi-workspace/multi-tenant scenarios to partition
    /// memories within the same user (e.g., different desks, projects).
    /// Null means no namespace partitioning (default behavior).
    /// </summary>
    public string? Namespace { get; set; }

    /// <summary>
    /// Role of the original message sender (user, assistant, system).
    /// Preserved in T0/T1/T2 tiers, typically null for T3 (semantic).
    /// </summary>
    /// <remarks>
    /// Design: Hybrid role handling per cognitive science model.
    /// - Episodic memory (T0-T2): Role preserved for source attribution
    /// - Semantic memory (T3): Role abstracted away (facts only)
    /// </remarks>
    public string? Role { get; set; }

    /// <summary>
    /// The actual content of the memory.
    /// </summary>
    public string Content { get; set; } = default!;

    /// <summary>
    /// Vector embedding of the content for semantic search.
    /// Dimensions based on BGE-M3 (1024) or configurable.
    /// </summary>
    public ReadOnlyMemory<float>? Embedding { get; set; }

    /// <summary>
    /// When the content happened: the time the caller gave (<see cref="Interfaces.EncodeRequest.OccurredAt"/> — a message
    /// imported from a log keeps its own time), otherwise when the memory was created. Recency, «newer wins» conflict
    /// resolution and date ordering read it; <see cref="UpdatedAt"/> records when it was last written.
    /// </summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// When this memory was last updated.
    /// </summary>
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// When this memory was last accessed (retrieved).
    /// Used for recency scoring and Ebbinghaus forgetting curve.
    /// </summary>
    public DateTime? LastAccessedAt { get; set; }

    /// <summary>
    /// LLM-assigned importance score (0.0 to 1.0).
    /// Based on Generative Agents poignancy rating.
    /// </summary>
    public float ImportanceScore { get; set; } = 0.5f;

    /// <summary>
    /// Number of times this memory has been retrieved.
    /// Used for access frequency scoring: log(1 + access_count).
    /// Contributes to Stability calculation via Spacing Effect.
    /// </summary>
    public int AccessCount { get; set; }

    /// <summary>
    /// The type of memory (episodic, semantic, procedural, fact).
    /// Based on Tulving's memory classification.
    /// </summary>
    public MemoryType Type { get; set; } = MemoryType.Episodic;

    /// <summary>
    /// Current storage tier (Buffer, Short, Long, Archive).
    /// Determines access latency and persistence behavior.
    /// </summary>
    /// <remarks>
    /// BREAKING CHANGE (v0.4.x): Tier enum renamed to Tier.
    /// Values renamed: Sensory→Buffer, Working→Short, Episodic→Long, Semantic→Archive.
    /// Design reference: docs/DESIGN_V0.4.md Section 4 "Tier Axis"
    /// </remarks>
    public Tier Tier { get; set; } = Tier.Short;

    /// <summary>
    /// NEW (Phase 32): Memory scope dimension (Turn, Topic, Session, User).
    /// Orthogonal to Type and Tier - defines the "reach" of a memory.
    /// </summary>
    /// <remarks>
    /// Design reference: docs/DESIGN_V0.4.md Section 2.1 "Scope Dimension"
    /// - Turn: Single turn buffer (internal only)
    /// - Topic: Current topic context (internal only)
    /// - Session: Current conversation session (API exposed)
    /// - User: Cross-session persistent (API exposed)
    /// </remarks>
    public Scope Scope { get; set; } = Scope.Session;

    /// <summary>
    /// NEW (Phase 32): Optional topic identifier for topic-scoped memories.
    /// The library does not assign it; it is stored and returned as given.
    /// </summary>
    public string? TopicId { get; set; }

    /// <summary>
    /// NEW (Phase 32): Confidence level for this memory (0.0 to 1.0).
    /// Used for User-scope promotion threshold (confidence >= 0.8).
    /// Different from ConfidenceScore which is for extracted facts.
    /// </summary>
    /// <remarks>
    /// Confidence represents how certain we are this memory is accurate and valuable.
    /// Increases via: explicit user confirmation, repeated activation, cross-validation.
    /// Promotion to User scope requires: Confidence >= 0.8 AND ConfirmCount >= 3.
    /// </remarks>
    public float Confidence { get; set; } = 0.5f;

    /// <summary>
    /// NEW (Phase 32): Number of times this memory has been explicitly confirmed by user.
    /// Used for User-scope promotion threshold (confirmCount >= 3).
    /// </summary>
    /// <remarks>
    /// ConfirmCount tracks explicit user validations (e.g., "yes, that's correct").
    /// Different from AccessCount which tracks retrieval frequency.
    /// Promotion to User scope requires: Confidence >= 0.8 AND ConfirmCount >= 3.
    /// </remarks>
    public int ConfirmCount { get; set; }

    /// <summary>
    /// NEW (Phase 32): Number of times this memory has been activated in context.
    /// Used for importance scoring and Tier promotion decisions.
    /// </summary>
    /// <remarks>
    /// ActivationCount tracks usage in active context (not just retrieval).
    /// Different from AccessCount which tracks all retrievals.
    /// ActivationCount is a subset of AccessCount (activation implies access).
    /// Used by DomainProfile.ShouldPromote() for tier promotion logic.
    /// </remarks>
    public int ActivationCount { get; set; }

    /// <summary>
    /// Memory stability level for forgetting curve calculation.
    /// Higher stability = longer retention without reinforcement.
    /// </summary>
    /// <remarks>
    /// Research reference: intentional-forgetting-mechanisms.md
    /// Formula: R = e^(-t/S), where S is derived from this value.
    /// </remarks>
    public MemoryStability Stability { get; set; } = MemoryStability.Volatile;

    /// <summary>
    /// Calculated retention score based on Ebbinghaus curve (0.0 to 1.0).
    /// Updated during access and periodic consolidation.
    /// </summary>
    public float RetentionScore { get; set; } = 1.0f;

    /// <summary>
    /// SHA256 hash of the content for duplicate detection.
    /// </summary>
    public string? ContentHash { get; set; }

    /// <summary>
    /// Topic labels extracted from the content.
    /// Null when no topics have been extracted (saves memory allocation).
    /// </summary>
    public List<string>? Topics { get; set; }

    /// <summary>
    /// Named entities extracted from the content.
    /// Null when no entities have been extracted (saves memory allocation).
    /// </summary>
    public List<string>? Entities { get; set; }

    /// <summary>
    /// Additional metadata stored as key-value pairs.
    /// Null when no metadata is present (saves memory allocation).
    /// </summary>
    public Dictionary<string, string>? Metadata { get; set; }

    /// <summary>The <see cref="Metadata"/> key that holds <see cref="SourceRef"/>.</summary>
    public const string SourceRefKey = "source_ref";

    /// <summary>
    /// The caller's id for what this memory records — a message or turn id given to <c>RememberAsync(…, sourceRef)</c> or
    /// <see cref="Interfaces.EncodeRequest.SourceRef"/>; <see langword="null"/> when none was given. Kept in
    /// <see cref="Metadata"/> under <see cref="SourceRefKey"/>, so every store keeps it.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? SourceRef => Metadata?.GetValueOrDefault(SourceRefKey);

    /// <summary>
    /// The <see cref="Metadata"/> key that holds the sources a memory took over from others: a JSON array of strings.
    /// </summary>
    public const string SourceRefsKey = "source_refs";

    /// <summary>
    /// Every source whose text went into this memory: its own <see cref="SourceRef"/> and, for a summary, merge, reflection or
    /// other memory made from memories, theirs. <see cref="Interfaces.IMemoryService.ForgetSourceAsync"/> finds memories by it.
    /// Empty when none was given.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<string> SourceRefs => MemorySources.Read(Metadata);

    /// <summary>
    /// Adds sources to <see cref="SourceRefs"/> - for an application that makes a memory of its own out of others.
    /// </summary>
    /// <param name="sourceRefs">The sources whose text this memory holds, such as the <see cref="SourceRefs"/> of the memories
    /// it was made from.</param>
    public void AddSourceRefs(IEnumerable<string> sourceRefs)
    {
        ArgumentNullException.ThrowIfNull(sourceRefs);
        MemorySources.Add(Metadata ??= [], sourceRefs);
    }

    /// <summary>
    /// The memories this one was made from: a summary's (<c>summary_of</c>), a merge's (<c>merged_from</c>) or a reflection's
    /// (<c>source_ids</c>) sources, as recorded in <see cref="Metadata"/>. Empty for a memory stored as given.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<Guid> DerivedFrom
    {
        get
        {
            if (Metadata is null)
            {
                return [];
            }

            foreach (var key in DerivationKeys)
            {
                if (Metadata.TryGetValue(key, out var ids) && !string.IsNullOrWhiteSpace(ids))
                {
                    return [.. ids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(id => Guid.TryParse(id, out var guid) ? guid : Guid.Empty)
                        .Where(guid => guid != Guid.Empty)];
                }
            }

            return [];
        }
    }

    private static readonly string[] DerivationKeys = ["summary_of", "merged_from", "source_ids"];

    /// <summary>
    /// Soft delete flag.
    /// </summary>
    public bool IsDeleted { get; set; }

    /// <summary>
    /// Lock flag to prevent automatic modification/deletion.
    /// Used for system prompts and core facts.
    /// </summary>
    /// <remarks>
    /// Research reference: research-04.md "Lock primitive"
    /// </remarks>
    public bool IsLocked { get; set; }

    /// <summary>
    /// Expiration timestamp for TTL-based cleanup.
    /// Null means no expiration.
    /// </summary>
    public DateTime? ExpiresAt { get; set; }

    /// <summary>
    /// ID of the memory this one supersedes (for fact updates).
    /// Creates a chain for temporal knowledge tracking.
    /// </summary>
    public Guid? SupersedesId { get; set; }

    /// <summary>
    /// LLM-assigned confidence score for extracted facts (0.0 to 1.0).
    /// </summary>
    /// <remarks>
    /// Research reference: FACT_EXTRACTION_KNOWLEDGE_GRAPH_RESEARCH.md
    /// </remarks>
    public float? ConfidenceScore { get; set; }

    /// <summary>
    /// Records an access to this memory, updating LastAccessedAt, AccessCount, and Stability.
    /// Implements Spacing Effect: repeated access increases stability.
    /// </summary>
    public void RecordAccess()
    {
        LastAccessedAt = DateTime.UtcNow;
        AccessCount++;

        // Spacing Effect: access count thresholds for stability upgrade
        // Research reference: research-03.md "Spacing Effect"
        Stability = AccessCount switch
        {
            >= 10 when Stability < MemoryStability.Consolidated => MemoryStability.Consolidated,
            >= 5 when Stability < MemoryStability.Stable => MemoryStability.Stable,
            >= 2 when Stability < MemoryStability.Stabilizing => MemoryStability.Stabilizing,
            _ => Stability
        };

        // Reset retention score on access (memory reinforcement)
        RetentionScore = 1.0f;
    }

    /// <summary>
    /// Marks this memory as updated.
    /// </summary>
    public void MarkUpdated()
    {
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Calculates current retention using Ebbinghaus forgetting curve.
    /// R = e^(-t/S), where t = time since last access, S = stability factor.
    /// </summary>
    /// <param name="referenceTime">Time to calculate retention for (defaults to now).</param>
    /// <returns>Retention score between 0.0 and 1.0.</returns>
    public float CalculateRetention(DateTime? referenceTime = null)
    {
        var now = referenceTime ?? DateTime.UtcNow;
        var lastAccess = LastAccessedAt ?? CreatedAt;
        var daysSinceAccess = (now - lastAccess).TotalDays;

        // Stability factor based on stability level
        // Research reference: intentional-forgetting-mechanisms.md
        var stabilityFactor = Stability switch
        {
            MemoryStability.Volatile => 1.0,      // ~1 day half-life
            MemoryStability.Stabilizing => 7.0,   // ~7 days half-life
            MemoryStability.Stable => 30.0,       // ~30 days half-life
            MemoryStability.Consolidated => 365.0, // ~1 year half-life
            MemoryStability.Permanent => double.MaxValue, // No decay
            _ => 1.0
        };

        // Ebbinghaus formula: R = e^(-t/S)
        var retention = (float)Math.Exp(-daysSinceAccess / stabilityFactor);
        return Math.Clamp(retention, 0f, 1f);
    }

    /// <summary>
    /// Checks if this memory should be considered for eviction.
    /// </summary>
    /// <param name="retentionThreshold">Minimum retention to avoid eviction.</param>
    /// <returns>True if memory is a candidate for eviction.</returns>
    public bool ShouldEvict(float retentionThreshold = 0.1f)
    {
        if (IsLocked) return false;
        if (Stability == MemoryStability.Permanent) return false;
        return CalculateRetention() < retentionThreshold;
    }

    /// <summary>
    /// Sets a typed metadata value with JSON serialization.
    /// Phase 28: Structured metadata API for type-safe storage.
    /// </summary>
    /// <typeparam name="T">Type of the metadata value.</typeparam>
    /// <param name="key">Metadata key.</param>
    /// <param name="value">Metadata value to serialize.</param>
    public void SetMetadata<T>(string key, T value)
    {
        Metadata ??= new Dictionary<string, string>();
        Metadata[key] = JsonSerializer.Serialize(value);
    }

    /// <summary>
    /// Gets a typed metadata value with JSON deserialization.
    /// Phase 28: Structured metadata API for type-safe retrieval.
    /// </summary>
    /// <typeparam name="T">Type of the metadata value.</typeparam>
    /// <param name="key">Metadata key.</param>
    /// <returns>Deserialized metadata value, or default(T) if not found.</returns>
    public T? GetMetadata<T>(string key)
    {
        if (Metadata is null || !Metadata.TryGetValue(key, out var json))
            return default;
        return JsonSerializer.Deserialize<T>(json);
    }

    /// <summary>
    /// Tries to get a typed metadata value with JSON deserialization.
    /// Phase 28: Structured metadata API for safe type-safe retrieval.
    /// </summary>
    /// <typeparam name="T">Type of the metadata value.</typeparam>
    /// <param name="key">Metadata key.</param>
    /// <param name="value">Deserialized metadata value if found.</param>
    /// <returns>True if metadata exists and was deserialized successfully.</returns>
    public bool TryGetMetadata<T>(string key, out T? value)
    {
        if (Metadata is null || !Metadata.TryGetValue(key, out var json))
        {
            value = default;
            return false;
        }
        try
        {
            value = JsonSerializer.Deserialize<T>(json);
            return true;
        }
        catch
        {
            value = default;
            return false;
        }
    }
}
