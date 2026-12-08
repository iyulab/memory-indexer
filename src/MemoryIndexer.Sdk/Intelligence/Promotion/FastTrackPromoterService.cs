using System.Diagnostics;
using MemoryIndexer.Interfaces;
using MemoryIndexer.Models;
using MemoryIndexer.Sdk.Intelligence.Profile;
using MemoryIndexer.Services;
using Microsoft.Extensions.Logging;
using MemoryIndexer.Utilities;

namespace MemoryIndexer.Sdk.Intelligence.Promotion;

/// <summary>
/// Service for fast-track promotion of high-confidence facts directly to Archive (T3).
/// Bypasses the standard tier promotion pipeline for verified user facts.
/// </summary>
/// <remarks>
/// Fast-Track Pipeline:
/// 1. Extract facts from conversation content using IFactExtractor
/// 2. Validate against existing facts for conflicts/duplicates
/// 3. Promote high-confidence facts (≥0.9) directly to IArchiveStore
/// 4. Queue lower-confidence facts for standard promotion path
///
/// Integration:
/// - Called during buffer drain in SensoryPromoterService
/// - Can also be invoked directly via MCP tools
/// </remarks>
public sealed partial class FastTrackPromoterService : IFastTrackPromoter
{
    private readonly IFactExtractor _factExtractor;
    private readonly IArchiveStore _archiveStore;
    private readonly IMemoryStore? _memoryStore;
    private readonly ILogger<FastTrackPromoterService> _logger;

    /// <summary>
    /// Confidence threshold for fast-track promotion.
    /// </summary>
    public const float FastTrackThreshold = 0.9f;

    /// <summary>
    /// Minimum confidence for standard promotion path.
    /// </summary>
    public const float StandardThreshold = 0.5f;

    public FastTrackPromoterService(
        IFactExtractor factExtractor,
        IArchiveStore archiveStore,
        ILogger<FastTrackPromoterService> logger,
        IMemoryStore? memoryStore = null)
    {
        _factExtractor = factExtractor;
        _archiveStore = archiveStore;
        _memoryStore = memoryStore;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<FastTrackResult> ProcessAsync(
        FactExtractionContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(context.UserId);

        LogProcessingFastTrack(_logger, context.UserId);
        using var gate = await UserGate.Memories.EnterAsync(context.UserId, cancellationToken);

        // Extract facts from content
        var extractionResult = await _factExtractor.ExtractAsync(context, cancellationToken);

        if (!extractionResult.HasFacts)
        {
            LogNoFactsExtracted(_logger);
            return new FastTrackResult
            {
                ExtractedFacts = [],
                ContextType = extractionResult.ContextType
            };
        }

        // Get existing facts for validation
        var existingFacts = await GetExistingFactsAsync(context.UserId, cancellationToken);

        var sources = MemorySources.Read(context.Metadata).ToList();
        if (!string.IsNullOrEmpty(context.SourceRef) && !sources.Contains(context.SourceRef, StringComparer.Ordinal))
        {
            sources.Add(context.SourceRef);
        }

        var fastTracked = new List<UserFact>();
        var standardPath = new List<UserFact>();
        var skipped = new List<FactSkipReason>();

        foreach (var fact in extractionResult.Facts)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Validate against existing facts
            var validation = await _factExtractor.ValidateAsync(fact, existingFacts, cancellationToken);

            // Determine promotion path
            var decision = DeterminePromotionDecision(fact, validation, extractionResult.ContextType);

            switch (decision)
            {
                case PromotionDecision.FastTrack:
                    await PromoteToArchiveAsync(context.UserId, fact, context.SessionId, sources, cancellationToken);
                    fastTracked.Add(fact);
                    break;

                case PromotionDecision.Standard:
                    standardPath.Add(fact);
                    break;

                case PromotionDecision.Skip:
                    if (validation.ConflictType == FactConflictType.Duplicate && IsStatement(extractionResult.ContextType))
                    {
                        await NoteRepeatedStatementAsync(context.UserId, fact, validation.ConflictingMemory, sources, cancellationToken);
                    }

                    skipped.Add(new FactSkipReason
                    {
                        Fact = fact,
                        Reason = MapConflictToSkipReason(validation),
                        Details = validation.Reasoning
                    });
                    break;

                case PromotionDecision.Replace:
                    await ReplaceInArchiveAsync(context.UserId, fact, validation.ConflictingMemory, sources, cancellationToken);
                    fastTracked.Add(fact);
                    break;
            }
        }

        LogFastTrackProcessingComplete(_logger, extractionResult.Facts.Count, fastTracked.Count, standardPath.Count, skipped.Count);

        return new FastTrackResult
        {
            ExtractedFacts = extractionResult.Facts,
            FastTrackedFacts = fastTracked,
            StandardPathFacts = standardPath,
            SkippedFacts = skipped,
            ContextType = extractionResult.ContextType
        };
    }

    /// <inheritdoc />
    public async Task<FastTrackBatchResult> ProcessBatchAsync(
        IReadOnlyList<SensoryMemory> items,
        CancellationToken cancellationToken = default)
    {
        if (items.Count == 0)
        {
            return FastTrackBatchResult.Empty;
        }

        var stopwatch = Stopwatch.StartNew();
        var results = new List<FastTrackResult>();
        var totalFastTracked = 0;
        var totalStandardPath = 0;
        var totalSkipped = 0;

        // Group by user for efficiency
        var byUser = items.GroupBy(i => i.UserId);

        foreach (var userGroup in byUser)
        {
            var userId = userGroup.Key;

            // Process each item for the user
            foreach (var item in userGroup)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Only process user messages (not assistant responses)
                if (item.Role?.Equals("assistant", StringComparison.OrdinalIgnoreCase) == true)
                {
                    continue;
                }

                var context = new FactExtractionContext
                {
                    Content = item.Content,
                    UserId = userId,
                    SessionId = item.SessionId,
                    Role = item.Role,
                    Metadata = item.Metadata
                };

                var result = await ProcessAsync(context, cancellationToken);
                results.Add(result);

                totalFastTracked += result.FastTrackedFacts.Count;
                totalStandardPath += result.StandardPathFacts.Count;
                totalSkipped += result.SkippedFacts.Count;
            }
        }

        stopwatch.Stop();

        LogBatchFastTrackComplete(_logger, items.Count, totalFastTracked, totalStandardPath, totalSkipped, stopwatch.Elapsed.TotalSeconds);

        return new FastTrackBatchResult
        {
            ItemsProcessed = items.Count,
            TotalFactsExtracted = results.Sum(r => r.ExtractedFacts.Count),
            TotalFastTracked = totalFastTracked,
            TotalStandardPath = totalStandardPath,
            TotalSkipped = totalSkipped,
            Results = results,
            Duration = stopwatch.Elapsed
        };
    }

    /// <inheritdoc />
    public async Task<UserProfile> GetUserProfileAsync(
        string userId,
        FactCategory? category = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        try
        {
            IReadOnlyList<SemanticStoreEntry> entries;

            if (category.HasValue)
            {
                var semanticCategory = MapFactCategoryToSemanticCategory(category.Value);
                entries = await _archiveStore.GetByCategoryAsync(userId, semanticCategory, cancellationToken);
            }
            else
            {
                entries = await _archiveStore.GetAllAsync(userId, cancellationToken);
            }

            var facts = entries.Select(e => new UserProfileFact
            {
                Key = e.Key,
                Content = e.Value,
                Category = MapSemanticCategoryToFactCategory(e.Category),
                Confidence = e.Confidence,
                ConfirmationCount = e.ConfirmationCount,
                IsConfirmed = e.IsConfirmed,
                CreatedAt = e.CreatedAt,
                UpdatedAt = e.UpdatedAt,
                Subject = e.Metadata.GetValueOrDefault("subject"),
                Predicate = e.Metadata.GetValueOrDefault("predicate"),
                Object = e.Metadata.GetValueOrDefault("object")
            }).ToList();

            var byCategory = facts
                .GroupBy(f => f.Category)
                .ToDictionary(
                    g => g.Key,
                    g => (IReadOnlyList<UserProfileFact>)g.ToList());

            return new UserProfile
            {
                UserId = userId,
                Facts = facts,
                FactsByCategory = byCategory,
                LastUpdatedAt = facts.Count > 0 ? facts.Max(f => f.UpdatedAt) : null
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogFailedGetUserProfile(_logger, ex, userId);
            return UserProfile.Empty(userId);
        }
    }

    /// <summary>
    /// The facts a new fact is validated against: the user's fact memories and the active entries of the user's profile,
    /// so a fact that contradicts what the profile already holds is seen as a conflict.
    /// </summary>
    private async Task<IReadOnlyList<MemoryUnit>> GetExistingFactsAsync(
        string userId,
        CancellationToken cancellationToken)
    {
        var facts = new List<MemoryUnit>();

        if (_memoryStore != null)
        {
            try
            {
                var options = new MemoryFilterOptions
                {
                    Types = [MemoryType.Fact, MemoryType.Semantic]
                };

                facts.AddRange(await _memoryStore.GetAllAsync(userId, options, cancellationToken));
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                LogFailedGetExistingFacts(_logger, ex);
            }
        }

        try
        {
            var profile = await _archiveStore.GetAllAsync(userId, cancellationToken);
            foreach (var entry in profile ?? [])
            {
                if (entry.IsActive)
                {
                    // Carries semantic_key, which a replacement reads to supersede this entry
                    facts.Add(ArchiveStoreService.ToUnit(userId, entry));
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogFailedGetProfileFacts(_logger, ex);
        }

        return facts;
    }

    private enum PromotionDecision
    {
        FastTrack,
        Standard,
        Skip,
        Replace
    }

    private static bool IsStatement(StatementContextType contextType) =>
        contextType is not (StatementContextType.Quoted or
            StatementContextType.Narrative or
            StatementContextType.RolePlay or
            StatementContextType.Question);

    private static PromotionDecision DeterminePromotionDecision(
        UserFact fact,
        FactValidationResult validation,
        StatementContextType contextType)
    {
        // Context-based filtering
        if (!IsStatement(contextType))
        {
            return PromotionDecision.Skip;
        }

        // Handle conflicts
        if (validation.ConflictType != FactConflictType.None)
        {
            return validation.RecommendedAction switch
            {
                FactConflictAction.Skip => PromotionDecision.Skip,
                FactConflictAction.Replace => fact.Confidence >= FastTrackThreshold
                    ? PromotionDecision.Replace
                    : PromotionDecision.Standard,
                FactConflictAction.RequireReview => PromotionDecision.Skip,
                _ => PromotionDecision.Skip
            };
        }

        // Confidence-based promotion path
        return fact.PromotionPath switch
        {
            PromotionPath.FastTrack when fact.Confidence >= FastTrackThreshold => PromotionDecision.FastTrack,
            PromotionPath.Standard when fact.Confidence >= StandardThreshold => PromotionDecision.Standard,
            PromotionPath.SessionOnly => PromotionDecision.Skip,
            PromotionPath.Discard => PromotionDecision.Skip,
            _ => fact.Confidence >= FastTrackThreshold ? PromotionDecision.FastTrack
                : fact.Confidence >= StandardThreshold ? PromotionDecision.Standard
                : PromotionDecision.Skip
        };
    }

    private static SkipReasonType MapConflictToSkipReason(FactValidationResult validation)
    {
        return validation.ConflictType switch
        {
            FactConflictType.Duplicate => SkipReasonType.Duplicate,
            FactConflictType.SemanticDuplicate => SkipReasonType.SemanticDuplicate,
            FactConflictType.Contradiction => SkipReasonType.Conflict,
            _ when validation.RecommendedAction == FactConflictAction.RequireReview => SkipReasonType.RequiresReview,
            _ => SkipReasonType.Other
        };
    }

    private async Task PromoteToArchiveAsync(
        string userId,
        UserFact fact,
        string? sessionId,
        List<string> sources,
        CancellationToken cancellationToken)
    {
        var key = GenerateFactKey(fact);
        var entry = CreateSemanticEntry(key, fact, sessionId, sources);

        await WriteVersionedAsync(userId, entry, sessionId, cancellationToken);

        LogFastTrackedToArchive(_logger, new FingerprintedValue(key), fact.Category, fact.Confidence);
    }

    private async Task ReplaceInArchiveAsync(
        string userId,
        UserFact fact,
        MemoryUnit? conflictingMemory,
        List<string> sources,
        CancellationToken cancellationToken)
    {
        var key = ExistingKey(fact, conflictingMemory);
        var entry = CreateSemanticEntry(key, fact, null, sources);

        await WriteVersionedAsync(userId, entry, sessionId: null, cancellationToken);

        LogReplacedInArchive(_logger, new FingerprintedValue(key), fact.Category, fact.Confidence);
    }

    // If we know the existing key, use it; otherwise generate new
    private static string ExistingKey(UserFact fact, MemoryUnit? conflictingMemory) =>
        conflictingMemory?.Metadata?.GetValueOrDefault(ArchiveStoreService.SemanticKeyMetadata) ?? GenerateFactKey(fact);

    /// <summary>
    /// A fact the profile already holds is not written again, but who stated it is kept: forgetting the first source must not
    /// take away what a second one said too.
    /// </summary>
    private async Task NoteRepeatedStatementAsync(
        string userId,
        UserFact fact,
        MemoryUnit? duplicateOf,
        List<string> sources,
        CancellationToken cancellationToken)
    {
        var entry = await _archiveStore.GetAsync(userId, ExistingKey(fact, duplicateOf), cancellationToken);
        if (entry is not null &&
            string.Equals(entry.Value, fact.Content, StringComparison.OrdinalIgnoreCase) &&
            entry.NoteStatement(sources))
        {
            await _archiveStore.SetAsync(userId, entry, cancellationToken);
        }
    }

    /// <summary>
    /// Writes a promoted fact without losing what the archive already knows under its key: the same value again is a
    /// confirmation, a different value supersedes the current one and keeps it as history (<see cref="IArchiveStore.ArchiveAndUpdateAsync"/>).
    /// </summary>
    private async Task WriteVersionedAsync(
        string userId,
        SemanticStoreEntry entry,
        string? sessionId,
        CancellationToken cancellationToken)
    {
        var existing = await _archiveStore.GetAsync(userId, entry.Key, cancellationToken);
        if (existing is null)
        {
            await _archiveStore.SetAsync(userId, entry, cancellationToken);
            return;
        }

        if (string.Equals(existing.Value, entry.Value, StringComparison.Ordinal))
        {
            var confirmed = await _archiveStore.ConfirmAsync(userId, entry.Key, sessionId, cancellationToken);
            if (confirmed?.NoteStatement(entry.SourceRefs) == true)
            {
                await _archiveStore.SetAsync(userId, confirmed, CancellationToken.None);
            }

            return;
        }

        var superseding = await _archiveStore.ArchiveAndUpdateAsync(userId, entry.Key, entry.Value, cancellationToken);
        if (superseding is null)
        {
            await _archiveStore.SetAsync(userId, entry, cancellationToken);
            return;
        }

        // The new version starts from the promoted fact's own assessment, not the value it replaced.
        superseding.Category = entry.Category;
        superseding.Confidence = entry.Confidence;
        if (sessionId is not null)
        {
            superseding.SourceSessions.Add(sessionId);
        }

        superseding.SourceRefs.AddRange(entry.SourceRefs);
        foreach (var (name, value) in entry.Metadata)
        {
            superseding.Metadata[name] = value;
        }

        // Not cancellable: the new value is stored already, and without its source it could not be forgotten by it
        await _archiveStore.SetAsync(userId, superseding, CancellationToken.None);
    }

    private static string GenerateFactKey(UserFact fact)
    {
        // Generate a stable key from fact components
        var subject = fact.Subject?.ToLowerInvariant() ?? "user";
        var predicate = fact.Predicate?.ToLowerInvariant() ?? "fact";
        var category = fact.Category.ToString().ToLowerInvariant();

        return $"{category}:{subject}:{predicate}";
    }

    private static SemanticStoreEntry CreateSemanticEntry(string key, UserFact fact, string? sessionId, List<string> sources)
    {
        var entry = new SemanticStoreEntry
        {
            Key = key,
            Value = fact.Content,
            Category = MapFactCategoryToSemanticCategory(fact.Category),
            Confidence = fact.Confidence,
            ConfirmationCount = 1,
            SourceRefs = [.. sources],
            Metadata = new Dictionary<string, string>
            {
                ["source"] = "fast_track_promotion",
                ["original_source"] = fact.Source ?? "extraction"
            }
        };

        // Add SPO triple to metadata for future reference
        if (!string.IsNullOrEmpty(fact.Subject))
            entry.Metadata["subject"] = fact.Subject;
        if (!string.IsNullOrEmpty(fact.Predicate))
            entry.Metadata["predicate"] = fact.Predicate;
        if (!string.IsNullOrEmpty(fact.Object))
            entry.Metadata["object"] = fact.Object;

        if (!string.IsNullOrEmpty(sessionId))
        {
            entry.SourceSessions.Add(sessionId);
        }

        if (fact.Entities?.Count > 0)
        {
            entry.Metadata["entities"] = string.Join(",", fact.Entities);
        }

        return entry;
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Processing content for fast-track promotion: {UserId}")]
    private static partial void LogProcessingFastTrack(ILogger logger, string userId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "No facts extracted from content")]
    private static partial void LogNoFactsExtracted(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Fast-track processing complete: Extracted={Extracted}, FastTracked={FastTracked}, StandardPath={Standard}, Skipped={Skipped}")]
    private static partial void LogFastTrackProcessingComplete(ILogger logger, int extracted, int fastTracked, int standard, int skipped);


    [LoggerMessage(Level = LogLevel.Information, Message = "Batch fast-track complete: Items={Items}, FastTracked={FastTracked}, StandardPath={Standard}, Skipped={Skipped}, Duration={Duration:F2}s")]
    private static partial void LogBatchFastTrackComplete(ILogger logger, int items, int fastTracked, int standard, int skipped, double duration);


    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to get user profile for {UserId}")]
    private static partial void LogFailedGetUserProfile(ILogger logger, Exception ex, string userId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to get existing facts for validation")]
    private static partial void LogFailedGetExistingFacts(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to get the profile facts for validation")]
    private static partial void LogFailedGetProfileFacts(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "Fast-tracked fact to Archive: Key={KeyHash}, Category={Category}, Confidence={Confidence}")]
    private static partial void LogFastTrackedToArchive(ILogger logger, FingerprintedValue keyHash, FactCategory category, float confidence);

    [LoggerMessage(Level = LogLevel.Information, Message = "Replaced fact in Archive: Key={KeyHash}, Category={Category}, Confidence={Confidence}")]
    private static partial void LogReplacedInArchive(ILogger logger, FingerprintedValue keyHash, FactCategory category, float confidence);

    /// <summary>
    /// Maps FactCategory to SemanticStoreCategory.
    /// </summary>
    public static SemanticStoreCategory MapFactCategoryToSemanticCategory(FactCategory category)
    {
        return category switch
        {
            FactCategory.Identity => SemanticStoreCategory.Fact,
            FactCategory.Preference => SemanticStoreCategory.Preference,
            FactCategory.Relationship => SemanticStoreCategory.Relationship,
            FactCategory.Location => SemanticStoreCategory.Fact,
            FactCategory.Temporal => SemanticStoreCategory.Fact,
            FactCategory.Skill => SemanticStoreCategory.Skill,
            FactCategory.Goal => SemanticStoreCategory.Goal,
            FactCategory.Health => SemanticStoreCategory.Fact,
            FactCategory.Professional => SemanticStoreCategory.Work,
            FactCategory.General => SemanticStoreCategory.Fact,
            _ => SemanticStoreCategory.Other
        };
    }

    /// <summary>
    /// Maps SemanticStoreCategory to FactCategory.
    /// </summary>
    public static FactCategory MapSemanticCategoryToFactCategory(SemanticStoreCategory category)
    {
        return category switch
        {
            SemanticStoreCategory.Fact => FactCategory.General,
            SemanticStoreCategory.Preference => FactCategory.Preference,
            SemanticStoreCategory.Skill => FactCategory.Skill,
            SemanticStoreCategory.Interest => FactCategory.Preference,
            SemanticStoreCategory.Relationship => FactCategory.Relationship,
            SemanticStoreCategory.Work => FactCategory.Professional,
            SemanticStoreCategory.Goal => FactCategory.Goal,
            SemanticStoreCategory.Behavior => FactCategory.General,
            SemanticStoreCategory.Communication => FactCategory.Preference,
            SemanticStoreCategory.Other => FactCategory.General,
            _ => FactCategory.General
        };
    }
}
