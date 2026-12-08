using MemoryIndexer.Utilities;
using System.Collections.Concurrent;
using System.Text;
using MemoryIndexer.Configuration;
using MemoryIndexer.Interfaces;
using MemoryIndexer.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Globalization;
using MemoryIndexer.Services.TokenCounting;
using MemoryIndexer.Services;

namespace MemoryIndexer.Sdk.Intelligence.Promotion;

/// <summary>
/// Implementation of working memory orchestration with session archival triggers.
/// Tracks per-user state and evaluates multi-signal promotion triggers.
/// </summary>
/// <remarks>
/// Multi-signal promotion triggers (OR logic):
/// - IdleTimeout: 10 minutes of inactivity
/// - TokenThreshold: 2K tokens accumulated
/// - TurnThreshold: 10 conversation turns
/// - TopicChange: Significant topic shift detected
/// </remarks>
public sealed partial class ShortTermMemoryOrchestratorService : IShortTermMemoryOrchestrator
{
    private readonly IShortTermMemory _workingMemory;
    private readonly IMemoryStore _memoryStore;
    private readonly IEmbeddingService _embeddingService;
    private readonly WorkingMemoryOptions _options;
    private readonly ILogger<ShortTermMemoryOrchestratorService> _logger;

    // Per-user state tracking
    private readonly ConcurrentDictionary<string, UserWorkingState> _userStates = new();

    public ShortTermMemoryOrchestratorService(
        IShortTermMemory workingMemory,
        IMemoryStore memoryStore,
        IEmbeddingService embeddingService,
        IOptions<MemoryIndexerOptions> options,
        ILogger<ShortTermMemoryOrchestratorService> logger)
    {
        _workingMemory = workingMemory;
        _memoryStore = memoryStore;
        _embeddingService = embeddingService;
        _options = options.Value.WorkingMemory;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task RecordActivityAsync(
        string userId,
        string sessionId,
        MemoryUnit memory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentNullException.ThrowIfNull(memory);

        var state = _userStates.GetOrAdd(userId, _ => new UserWorkingState(userId));

        lock (state.Lock)
        {
            state.SessionId = sessionId;
            state.TurnCount++;
            state.TotalTokens += EstimateTokens(memory.Content);
            state.LastActivityTime = DateTime.UtcNow;
            state.Memories.Add(memory);

            // Update topic embedding for topic change detection
            if (_options.EnableTopicChangeDetection &&
                memory.Embedding.HasValue && memory.Embedding.Value.Length > 0)
            {
                state.LastTopicEmbedding = state.CurrentTopicEmbedding;
                state.CurrentTopicEmbedding = memory.Embedding.Value;
            }
        }

        LogRecordedActivity(_logger, userId, state.TurnCount, state.TotalTokens);

        await Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task<WorkingPromotionTrigger?> CheckArchivalTriggerAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        if (!_userStates.TryGetValue(userId, out var state))
        {
            return null;
        }

        lock (state.Lock)
        {
            LogCheckingTriggers(_logger, userId, state.Memories.Count, state.TotalTokens, state.TurnCount);

            // Check idle timeout
            if (state.LastActivityTime.HasValue)
            {
                var idleDuration = DateTime.UtcNow - state.LastActivityTime.Value;
                if (idleDuration >= _options.IdleTimeout)
                {
                    LogIdleTimeoutTrigger(_logger, userId, idleDuration, _options.IdleTimeout);
                    return WorkingPromotionTrigger.IdleTimeout;
                }
            }

            // Check token threshold
            if (state.TotalTokens >= _options.TokenThreshold)
            {
                LogTokenThresholdTrigger(_logger, userId, state.TotalTokens, _options.TokenThreshold);
                return WorkingPromotionTrigger.TokenThreshold;
            }

            // Check turn threshold
            if (state.TurnCount >= _options.TurnThreshold)
            {
                LogTurnThresholdTrigger(_logger, userId, state.TurnCount, _options.TurnThreshold);
                return WorkingPromotionTrigger.TurnThreshold;
            }

            // Check topic change
            if (_options.EnableTopicChangeDetection &&
                state.CurrentTopicEmbedding.Length > 0 &&
                state.LastTopicEmbedding.Length > 0)
            {
                var similarity = VectorMath.CosineSimilarity(
                    state.CurrentTopicEmbedding.Span,
                    state.LastTopicEmbedding.Span);

                if (similarity < _options.TopicChangeSimilarityThreshold)
                {
                    LogTopicChangeTrigger(_logger, userId, similarity, _options.TopicChangeSimilarityThreshold);
                    return WorkingPromotionTrigger.TopicChange;
                }
            }

            LogNoTriggerSatisfied(_logger, userId);
        }

        return null;
    }

    /// <inheritdoc />
    public async Task<WorkingArchivalResult> ArchiveToSessionAsync(
        string userId,
        WorkingPromotionTrigger trigger,
        bool summarize = true,
        CancellationToken cancellationToken = default)
    {
        using var gate = await UserGate.Memories.EnterAsync(userId, cancellationToken);
        LogStartingArchival(_logger, userId);

        if (!_userStates.TryGetValue(userId, out var state))
        {
            LogNoStateFoundForUser(_logger, userId);
            return WorkingArchivalResult.Empty;
        }

        List<MemoryUnit> memoriesToArchive;
        lock (state.Lock)
        {
            if (state.Memories.Count == 0)
            {
                LogNoMemoriesToArchive(_logger, userId);
                return WorkingArchivalResult.Empty;
            }

            memoriesToArchive = [.. state.Memories];
        }

        LogTriggerArchiving(_logger, trigger, memoriesToArchive.Count, userId);

        Guid? summaryId = null;

        if (summarize && _options.SummarizeBeforeArchival && memoriesToArchive.Count > 1)
        {
            // Create extractive summary of all memories
            var summaryContent = CreateExtractiveSummary(memoriesToArchive);

            // Generate embedding for summary
            var summaryEmbedding = await _embeddingService.GenerateEmbeddingAsync(
                summaryContent, cancellationToken);

            // Create session summary memory
            var sessionSummary = new MemoryUnit
            {
                Content = summaryContent,
                UserId = userId,
                SessionId = state.SessionId,
                Namespace = MemorySources.SharedNamespace(memoriesToArchive),
                Scope = memoriesToArchive.Max(m => m.Scope),
                Embedding = summaryEmbedding,
                Type = MemoryType.Semantic, // Summarized content becomes semantic
                Tier = Tier.Long,
                Stability = MemoryStability.Stable,
                ImportanceScore = CalculateSessionImportance(memoriesToArchive),
                Topics = ExtractTopicsFromMemories(memoriesToArchive),
                Metadata = new Dictionary<string, string>
                {
                    ["source"] = "working_archival",
                    ["archival_trigger"] = trigger.ToString(),
                    ["memory_count"] = memoriesToArchive.Count.ToString(CultureInfo.InvariantCulture),
                    ["original_tokens"] = state.TotalTokens.ToString(CultureInfo.InvariantCulture),
                    ["summary_tokens"] = EstimateTokens(summaryContent).ToString(CultureInfo.InvariantCulture),
                    ["source_ids"] = string.Join(",", memoriesToArchive.Select(m => m.Id))
                }
            };
            sessionSummary.AddSourceRefs(MemorySources.Of(memoriesToArchive));

            // Deleted while the summary was embedded: it holds their text, so the next cycle makes another one
            lock (state.Lock)
            {
                if (!memoriesToArchive.TrueForAll(state.Memories.Contains))
                {
                    return WorkingArchivalResult.Empty;
                }
            }

            // Store it: before, the summary was built and its id returned, but it was never written anywhere.
            await _memoryStore.StoreAsync(sessionSummary, cancellationToken);
            summaryId = sessionSummary.Id;

            LogCreatedSessionSummary(_logger, summaryId, userId);
        }

        // Demote memories from working memory to session tier
        var demotedCount = 0;
        foreach (var memory in memoriesToArchive)
        {
            var demoted = await _workingMemory.DemoteAsync(memory.Id, cancellationToken);
            if (demoted != null)
            {
                demotedCount++;
                LogArchived(_logger, memory.Id, memory.Content.Length);
            }
        }

        // Clear the working state only once the memories have left it, so a failed demotion is retried next cycle.
        lock (state.Lock)
        {
            state.Reset();
        }

        var summaryCreated = summaryId.HasValue ? "Created" : "Skipped";
        LogSuccessfullyArchived(_logger, demotedCount, userId, summaryCreated);

        return new WorkingArchivalResult
        {
            Trigger = trigger,
            MemoriesArchived = demotedCount,
            SummaryId = summaryId
        };
    }

    /// <inheritdoc />
    public WorkingMemoryState GetState(string userId)
    {
        if (!_userStates.TryGetValue(userId, out var state))
        {
            return WorkingMemoryState.Empty(userId);
        }

        lock (state.Lock)
        {
            var idleDuration = state.LastActivityTime.HasValue
                ? DateTime.UtcNow - state.LastActivityTime.Value
                : (TimeSpan?)null;

            var trigger = CheckTriggerSync(state);

            return new WorkingMemoryState
            {
                UserId = userId,
                SessionId = state.SessionId,
                MemoryCount = state.Memories.Count,
                TotalTokens = state.TotalTokens,
                TurnCount = state.TurnCount,
                IdleDuration = idleDuration,
                LastActivityTime = state.LastActivityTime,
                TriggerSatisfied = trigger.HasValue,
                SatisfiedTrigger = trigger,
                CurrentTopic = state.CurrentTopic
            };
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<string> GetActiveUserIds()
    {
        return _userStates.Keys.ToList();
    }

    /// <inheritdoc />
    public void ClearState(string userId)
    {
        if (_userStates.TryRemove(userId, out var state))
        {
            lock (state.Lock)
            {
                state.Reset();
            }

            LogClearedState(_logger, userId);
        }
    }

    /// <inheritdoc />
    public int RemoveMemories(string userId, Func<MemoryUnit, bool> match)
    {
        ArgumentNullException.ThrowIfNull(match);

        if (!_userStates.TryGetValue(userId, out var state))
        {
            return 0;
        }

        lock (state.Lock)
        {
            var removed = state.Memories.Where(match).ToList();
            foreach (var memory in removed)
            {
                state.Memories.Remove(memory);
                state.TurnCount--;
                state.TotalTokens = Math.Max(0, state.TotalTokens - EstimateTokens(memory.Content));
            }

            return removed.Count;
        }
    }

    /// <summary>
    /// Synchronous trigger check (called within lock).
    /// </summary>
    private WorkingPromotionTrigger? CheckTriggerSync(UserWorkingState state)
    {
        if (state.LastActivityTime.HasValue)
        {
            var idleDuration = DateTime.UtcNow - state.LastActivityTime.Value;
            if (idleDuration >= _options.IdleTimeout)
            {
                return WorkingPromotionTrigger.IdleTimeout;
            }
        }

        if (state.TotalTokens >= _options.TokenThreshold)
        {
            return WorkingPromotionTrigger.TokenThreshold;
        }

        if (state.TurnCount >= _options.TurnThreshold)
        {
            return WorkingPromotionTrigger.TurnThreshold;
        }

        if (_options.EnableTopicChangeDetection &&
            state.CurrentTopicEmbedding.Length > 0 &&
            state.LastTopicEmbedding.Length > 0)
        {
            var similarity = VectorMath.CosineSimilarity(
                state.CurrentTopicEmbedding.Span,
                state.LastTopicEmbedding.Span);

            if (similarity < _options.TopicChangeSimilarityThreshold)
            {
                return WorkingPromotionTrigger.TopicChange;
            }
        }

        return null;
    }

    private static readonly ApproximateTokenCounter TokenCounter = new();

    private static int EstimateTokens(string text) => TokenCounter.Count(text);

    /// <summary>
    /// Creates an extractive summary from memories.
    /// Selects most important sentences based on position and content length.
    /// </summary>
    private static string CreateExtractiveSummary(List<MemoryUnit> memories)
    {
        if (memories.Count == 0) return string.Empty;
        if (memories.Count == 1) return memories[0].Content;

        var sb = new StringBuilder();
        sb.AppendLine("Session Summary:");
        sb.AppendLine();

        // Sort by importance and take top N
        var topMemories = memories
            .OrderByDescending(m => m.ImportanceScore)
            .Take(Math.Min(5, memories.Count))
            .ToList();

        foreach (var memory in topMemories)
        {
            // Take first 200 characters of each memory as a key point
            var excerpt = memory.Content.Length > 200
                ? memory.Content[..200] + "..."
                : memory.Content;

            sb.AppendLine(CultureInfo.InvariantCulture, $"• {excerpt}");
        }

        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"[{memories.Count} memories archived]");

        return sb.ToString();
    }

    /// <summary>
    /// Calculates session importance from archived memories.
    /// </summary>
    private static float CalculateSessionImportance(List<MemoryUnit> memories)
    {
        if (memories.Count == 0) return 0.5f;

        // Average importance weighted by recency
        var weightedSum = 0f;
        var weightSum = 0f;
        for (int i = 0; i < memories.Count; i++)
        {
            var weight = (i + 1f) / memories.Count; // More recent = higher weight
            weightedSum += memories[i].ImportanceScore * weight;
            weightSum += weight;
        }

        return Math.Clamp(weightedSum / weightSum, 0.1f, 1.0f);
    }

    /// <summary>
    /// Extracts unique topics from a collection of memories.
    /// </summary>
    private static List<string> ExtractTopicsFromMemories(List<MemoryUnit> memories)
    {
        var topics = new HashSet<string> { "session_summary" };
        foreach (var memory in memories)
        {
            if (memory.Topics != null)
            {
                foreach (var topic in memory.Topics)
                {
                    topics.Add(topic);
                }
            }
        }
        return [.. topics];
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Recorded activity for user {UserId}: Turn {Turn}, Tokens {Tokens}")]
    private static partial void LogRecordedActivity(ILogger logger, string userId, int turn, int tokens);

    [LoggerMessage(Level = LogLevel.Information, Message = "[CONSOLIDATION] Checking triggers for user {UserId}: Memories={MemoryCount}, Tokens={TotalTokens}, Turns={TurnCount}")]
    private static partial void LogCheckingTriggers(ILogger logger, string userId, int memoryCount, int totalTokens, int turnCount);

    [LoggerMessage(Level = LogLevel.Information, Message = "[CONSOLIDATION] Idle timeout trigger for user {UserId}: {Duration} >= {Threshold}")]
    private static partial void LogIdleTimeoutTrigger(ILogger logger, string userId, TimeSpan duration, TimeSpan threshold);

    [LoggerMessage(Level = LogLevel.Information, Message = "[CONSOLIDATION] Token threshold trigger for user {UserId}: {Tokens} >= {Threshold}")]
    private static partial void LogTokenThresholdTrigger(ILogger logger, string userId, int tokens, int threshold);

    [LoggerMessage(Level = LogLevel.Information, Message = "[CONSOLIDATION] Turn threshold trigger for user {UserId}: {Turns} >= {Threshold}")]
    private static partial void LogTurnThresholdTrigger(ILogger logger, string userId, int turns, int threshold);

    [LoggerMessage(Level = LogLevel.Information, Message = "[CONSOLIDATION] Topic change trigger for user {UserId}: Similarity {Sim:F3} < {Threshold}")]
    private static partial void LogTopicChangeTrigger(ILogger logger, string userId, float sim, float threshold);

    [LoggerMessage(Level = LogLevel.Information, Message = "[CONSOLIDATION] No trigger satisfied for user {UserId}")]
    private static partial void LogNoTriggerSatisfied(ILogger logger, string userId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[CONSOLIDATION] Starting archival for user {UserId}")]
    private static partial void LogStartingArchival(ILogger logger, string userId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "[CONSOLIDATION] No state found for user {UserId}")]
    private static partial void LogNoStateFoundForUser(ILogger logger, string userId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[CONSOLIDATION] No memories to archive for user {UserId}")]
    private static partial void LogNoMemoriesToArchive(ILogger logger, string userId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[CONSOLIDATION] Trigger: {Trigger}. Archiving {Count} memories for user {UserId}")]
    private static partial void LogTriggerArchiving(ILogger logger, WorkingPromotionTrigger trigger, int count, string userId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Created session summary {SummaryId} for user {UserId}")]
    private static partial void LogCreatedSessionSummary(ILogger logger, Guid? summaryId, string userId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[CONSOLIDATION] Archived memory {MemoryId} (content length {ContentLength})")]
    private static partial void LogArchived(ILogger logger, Guid memoryId, int contentLength);

    [LoggerMessage(Level = LogLevel.Information, Message = "[CONSOLIDATION] Successfully archived {Count} memories for user {UserId}. Summary: {SummaryCreated}")]
    private static partial void LogSuccessfullyArchived(ILogger logger, int count, string userId, string summaryCreated);


    [LoggerMessage(Level = LogLevel.Debug, Message = "Cleared state for user {UserId}")]
    private static partial void LogClearedState(ILogger logger, string userId);

    /// <summary>
    /// Internal state tracking for a user.
    /// </summary>
    private sealed class UserWorkingState
    {
        public string UserId { get; }
        public string? SessionId { get; set; }
        public int TurnCount { get; set; }
        public int TotalTokens { get; set; }
        public DateTime? LastActivityTime { get; set; }
        public string? CurrentTopic { get; set; }
        public ReadOnlyMemory<float> CurrentTopicEmbedding { get; set; }
        public ReadOnlyMemory<float> LastTopicEmbedding { get; set; }
        public List<MemoryUnit> Memories { get; } = [];
        public object Lock { get; } = new();

        public UserWorkingState(string userId)
        {
            UserId = userId;
        }

        public void Reset()
        {
            SessionId = null;
            TurnCount = 0;
            TotalTokens = 0;
            LastActivityTime = null;
            CurrentTopic = null;
            CurrentTopicEmbedding = ReadOnlyMemory<float>.Empty;
            LastTopicEmbedding = ReadOnlyMemory<float>.Empty;
            Memories.Clear();
        }
    }
}
