using System.Diagnostics;
using MemoryIndexer.Configuration;
using MemoryIndexer.Interfaces;
using MemoryIndexer.Models;
using MemoryIndexer.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MemoryIndexer.Sdk.Intelligence.Promotion;

/// <summary>
/// Service for promoting Long tier (episodic) memories to Archive tier (semantic).
/// Implements Tulving's Episodic→Semantic memory transition with AND logic.
/// </summary>
/// <remarks>
/// Phase 52: Long → Archive Promotion Pipeline
///
/// AND logic requirements (both must be satisfied):
/// - Confidence >= 0.8
/// - ConfirmCount >= 3
///
/// This represents the cognitive process where repeated, consistent
/// episodic experiences become abstracted into semantic knowledge.
/// </remarks>
public sealed partial class LongTermPromoterService : ILongTermPromoter
{
    private readonly IMemoryStore _memoryStore;
    private readonly ITierManager _tierManager;
    private readonly ArchivePromotionOptions _archiveOptions;
    private readonly ILogger<LongTermPromoterService> _logger;

    public LongTermPromoterService(
        IMemoryStore memoryStore,
        ITierManager tierManager,
        IOptions<MemoryIndexerOptions> options,
        ILogger<LongTermPromoterService> logger)
    {
        _memoryStore = memoryStore;
        _tierManager = tierManager;
        // The same Long -> Archive gate TierManager applies (MemoryIndexer:ArchivePromotion).
        _archiveOptions = options.Value.ArchivePromotion;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ArchivePromotionCandidate>> CheckPromotionCandidatesAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        var longTierMemories = await _memoryStore.GetAllAsync(
            userId,
            new MemoryFilterOptions
            {
                Tiers = [Tier.Long],
                OrderBy = MemoryOrderBy.CreatedAtAsc
            },
            cancellationToken);

        if (longTierMemories.Count == 0)
        {
            return [];
        }

        var candidates = new List<ArchivePromotionCandidate>();
        var minConfidence = _archiveOptions.MinConfidenceThreshold;
        var minConfirmCount = _archiveOptions.MinConfirmationCount;

        foreach (var memory in longTierMemories)
        {
            var meetsConfidence = memory.Confidence >= minConfidence;
            var meetsConfirmCount = memory.ConfirmCount >= minConfirmCount;
            var isEligible = meetsConfidence && meetsConfirmCount;

            var explanation = (meetsConfidence, meetsConfirmCount) switch
            {
                (true, true) => "Meets AND logic: confidence AND confirmations satisfied",
                (true, false) => $"Needs {minConfirmCount - memory.ConfirmCount} more confirmations",
                (false, true) => $"Needs {minConfidence - memory.Confidence:F2} more confidence",
                (false, false) => $"Needs both: confidence {memory.Confidence:F2}/{minConfidence:F2}, confirms {memory.ConfirmCount}/{minConfirmCount}"
            };

            candidates.Add(new ArchivePromotionCandidate
            {
                Memory = memory,
                IsEligible = isEligible,
                Confidence = memory.Confidence,
                ConfirmCount = memory.ConfirmCount,
                RequiredConfidence = minConfidence,
                RequiredConfirmCount = minConfirmCount,
                Explanation = explanation
            });
        }

        var eligibleValue = candidates.Count(c => c.IsEligible);
        LogARCHIVEPROMOTIONUserUserIdTotal(_logger, userId, candidates.Count, eligibleValue);

        return candidates;
    }

    /// <inheritdoc />
    public async Task<ArchivePromotionResult> PromoteToArchiveAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        using var gate = await UserGate.Memories.EnterAsync(userId, cancellationToken);

        var sw = Stopwatch.StartNew();

        var candidates = await CheckPromotionCandidatesAsync(userId, cancellationToken);

        if (candidates.Count == 0)
        {
            return ArchivePromotionResult.Empty with { Duration = sw.Elapsed };
        }

        var eligibleCandidates = candidates.Where(c => c.IsEligible).ToList();

        if (eligibleCandidates.Count == 0)
        {
            LogARCHIVEPROMOTIONUserUserIdMemories(_logger, userId);

            return new ArchivePromotionResult
            {
                MemoriesPromoted = 0,
                MemoriesSkipped = candidates.Count,
                Duration = sw.Elapsed
            };
        }

        var promotedMemories = new List<PromotedMemoryInfo>();
        var promotedCount = 0;

        foreach (var candidate in eligibleCandidates)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var result = await PromoteMemoryAsync(candidate.Memory, cancellationToken);

            if (result.MemoriesPromoted > 0)
            {
                promotedCount++;
                promotedMemories.AddRange(result.PromotedMemories);
            }
        }

        LogARCHIVEPROMOTIONUserUserIdPromoted(_logger, userId, promotedCount, _archiveOptions.MinConfidenceThreshold, _archiveOptions.MinConfirmationCount);

        return new ArchivePromotionResult
        {
            MemoriesPromoted = promotedCount,
            MemoriesSkipped = candidates.Count - eligibleCandidates.Count,
            PromotedMemories = promotedMemories,
            Duration = sw.Elapsed
        };
    }

    /// <inheritdoc />
    public async Task<ArchivePromotionResult> PromoteMemoryAsync(
        MemoryUnit memory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(memory);

        var sw = Stopwatch.StartNew();

        // Verify AND logic requirements
        var minConfidence = _archiveOptions.MinConfidenceThreshold;
        var minConfirmCount = _archiveOptions.MinConfirmationCount;

        if (memory.Confidence < minConfidence || memory.ConfirmCount < minConfirmCount)
        {
            // Not eligible is an answer, not a failure: the memory is skipped.
            return new ArchivePromotionResult
            {
                MemoriesSkipped = 1,
                Duration = sw.Elapsed
            };
        }

        // Perform tier promotion via TierManager (throws when the memory is already at Archive)
        await _tierManager.PromoteAsync(
            memory,
            Tier.Archive,
            PromotionReason.ThresholdMet,
            cancellationToken);

        // Update in store
        await _memoryStore.UpdateAsync(memory, cancellationToken);

        var promotedInfo = new PromotedMemoryInfo
        {
            MemoryId = memory.Id,
            ContentSummary = memory.Content.Length > 100
                ? memory.Content[..100] + "..."
                : memory.Content,
            Confidence = memory.Confidence,
            ConfirmCount = memory.ConfirmCount,
            FinalType = memory.Type
        };

        LogARCHIVEPROMOTIONMemoryMemoryIdPromoted(_logger, memory.Id, memory.Confidence, memory.ConfirmCount);

        return new ArchivePromotionResult
        {
            MemoriesPromoted = 1,
            PromotedMemories = [promotedInfo],
            Duration = sw.Elapsed
        };
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> GetUsersWithCandidatesAsync(
        CancellationToken cancellationToken = default)
    {
        // One user at a time: a store-wide job never reads across users
        var users = new List<string>();
        foreach (var userId in await _memoryStore.GetUserIdsAsync(cancellationToken))
        {
            // A profile key holds the user's profile, not a user's memories
            if (ArchiveUserKey.IsArchiveKey(userId))
            {
                continue;
            }

            var longTier = await _memoryStore.GetAllAsync(
                userId, new MemoryFilterOptions { Tiers = [Tier.Long], Limit = 1 }, cancellationToken);
            if (longTier.Count > 0)
            {
                users.Add(userId);
            }
        }

        return users;
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ARCHIVE_PROMOTION] User {UserId}: {Total} Long tier memories, {Eligible} eligible for Archive")]
    private static partial void LogARCHIVEPROMOTIONUserUserIdTotal(ILogger logger, string userId, int total, int eligible);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ARCHIVE_PROMOTION] User {UserId}: No memories meet AND logic requirements")]
    private static partial void LogARCHIVEPROMOTIONUserUserIdMemories(ILogger logger, string userId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[ARCHIVE_PROMOTION] User {UserId}: Promoted {Count} memories to Archive tier (AND logic: confidence>={Confidence}, confirms>={Confirms})")]
    private static partial void LogARCHIVEPROMOTIONUserUserIdPromoted(ILogger logger, string userId, int count, float confidence, double confirms);


    [LoggerMessage(Level = LogLevel.Debug, Message = "[ARCHIVE_PROMOTION] Memory {MemoryId} promoted: Long->Archive (confidence={Confidence:F2}, confirms={Confirms})")]
    private static partial void LogARCHIVEPROMOTIONMemoryMemoryIdPromoted(ILogger logger, Guid memoryId, float confidence, double confirms);
}
