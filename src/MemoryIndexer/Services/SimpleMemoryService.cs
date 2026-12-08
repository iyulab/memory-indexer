using System.Collections.Concurrent;
using MemoryIndexer.Interfaces;
using MemoryIndexer.Models;
using Microsoft.Extensions.Logging;

namespace MemoryIndexer.Services;

/// <summary>
/// Implementation of Simple API (Level 0-1) for memory operations.
/// Delegates to IMemoryPrimitives and uses IMemoryClassifier for auto-classification.
/// </summary>
/// <remarks>
/// This is a facade over IMemoryPrimitives, providing:
/// - **Level 0 (Zero-Config)**: RememberAsync(userId, sessionId: null, content)
/// - **Level 1 (Session-Aware)**: RememberAsync(userId, sessionId, content)
///
/// For advanced use cases, use:
/// - Level 2: IMemoryPrimitives directly
/// </remarks>
public sealed partial class SimpleMemoryService : IMemoryService
{
    private readonly IMemoryPrimitives _primitives;
    private readonly IMemoryStore _store;
    private readonly IMemoryClassifier _classifier;
    private readonly IScopeManager _scopeManager;
    private readonly IArchiveStore? _archive;
    private readonly IProfileSnapshotService? _snapshots;
    private readonly IBuffer? _buffer;
    private readonly IShortTermMemory? _workingMemory;
    private readonly IShortTermMemoryOrchestrator? _workingState;
    private readonly ILogger<SimpleMemoryService> _logger;

    // Implicit session tracking for zero-config (Level 0) calls. The service is a singleton, so concurrent callers share it.
    private readonly ConcurrentDictionary<string, string> _implicitSessions = new(StringComparer.Ordinal);

    public SimpleMemoryService(
        IMemoryPrimitives primitives,
        IMemoryClassifier classifier,
        IScopeManager scopeManager,
        IMemoryStore store,
        ILogger<SimpleMemoryService> logger,
        IArchiveStore? archive = null,
        IProfileSnapshotService? snapshots = null,
        IBuffer? buffer = null,
        IShortTermMemory? workingMemory = null,
        IShortTermMemoryOrchestrator? workingState = null)
    {
        _primitives = primitives;
        _store = store;
        _classifier = classifier;
        _scopeManager = scopeManager;
        _archive = archive;
        _snapshots = snapshots;
        _buffer = buffer;
        _workingMemory = workingMemory;
        _workingState = workingState;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<MemoryUnit?> RememberAsync(
        string userId,
        string? sessionId,
        string content,
        string? role = null,
        string? @namespace = null,
        MemoryType? type = null,
        DateTimeOffset? occurredAt = null,
        string? sourceRef = null,
        float? importance = null,
        IReadOnlyDictionary<string, string>? metadata = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(content);
        if (sessionId is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        }

        // Level 0: Zero-Config - an implicit session of the user
        sessionId ??= GetOrCreateImplicitSession(userId);

        var effectiveRole = role ?? "user";

        LogRememberAsync(_logger, userId, sessionId, effectiveRole, content.Length);

        // Auto-classify using IMemoryClassifier
        var classification = await _classifier.ClassifyAsync(
            content,
            new ClassificationContext
            {
                UserId = userId,
                SessionId = sessionId,
                MessageRole = effectiveRole
            },
            cancellationToken);

        // The caller's type wins: it knows what it is storing, the classifier only guesses. A typed memory is never
        // dropped as transient — the caller asked for it to be kept.
        var effectiveType = type ?? classification.Type;
        var shouldPersist = type is not null || classification.ShouldPersist;
        var effectiveImportance = importance is { } given ? Math.Clamp(given, 0f, 1f) : classification.Importance;

        LogClassified(_logger, effectiveType, classification.Tier, classification.Importance, shouldPersist);

        // Skip transient content (greetings, acknowledgments)
        if (!shouldPersist)
        {
            LogSkippingTransient(_logger);
            return null;
        }

        // Resolve scope using importance and type. The scope manager's topic tracking is not run here: its result was
        // never stored or read on this path, and it cost a second embedding per memory (and kept one conversation's
        // state for every user of the singleton).
        var scope = await _scopeManager.ResolveScopeAsync(
            content,
            effectiveType,
            effectiveImportance,
            cancellationToken);

        LogResolvedScope(_logger, scope);

        // Encode memory using MemoryPrimitives
        var encodeRequest = new EncodeRequest
        {
            UserId = userId,
            SessionId = sessionId,
            Namespace = @namespace,
            Role = effectiveRole,  // Preserve role for episodic memories
            Content = content,
            Type = effectiveType,
            Scope = scope,
            Tier = classification.Tier,
            ImportanceScore = effectiveImportance,
            Topics = classification.Topics.ToList(),
            OccurredAt = occurredAt,
            SourceRef = sourceRef,
            Metadata = metadata is null ? null : new Dictionary<string, string>(metadata, StringComparer.Ordinal),
        };

        var memory = await _primitives.EncodeAsync(encodeRequest, cancellationToken);

        LogRemembered(_logger, memory.Id, memory.Type, memory.Scope, memory.Tier);
        return memory;
    }

    /// <inheritdoc />
    public async Task<MemoryContext> RecallAsync(
        string userId,
        string? sessionId,
        string query,
        int limit = 10,
        string? @namespace = null,
        DateTimeOffset? asOf = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(query);

        if (limit <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "Limit must be greater than 0");
        }

        LogRecallAsync(_logger, userId, sessionId, query.Length, limit);

        // Retrieve across all of the user's sessions (within the namespace): a session filter here would hide everything
        // an earlier conversation stored, which is what the cross-session group exists to return.
        var retrieveRequest = new RetrieveRequest
        {
            UserId = userId,
            SessionId = null,
            Namespace = @namespace,
            Query = query,
            Limit = limit,
            MinScore = 0.3f,
            AsOf = asOf,
        };

        var results = await _primitives.RetrieveAsync(retrieveRequest, cancellationToken);

        LogRetrievedMemories(_logger, results.Count);

        // Group memories by scope
        var memories = results.Select(r => r.Memory).ToList();

        // What this session stored is grouped by its scope; anything from another session is cross-session context,
        // whatever scope it was stored with. Without a session there is no "this session": everything is cross-session,
        // as IMemoryService.RecallAsync documents.
        bool FromOtherSession(MemoryUnit m) =>
            sessionId is null || !string.Equals(m.SessionId, sessionId, StringComparison.Ordinal);

        var userMemories = memories.Where(m => m.Scope == Scope.User || FromOtherSession(m)).ToList();
        var sessionMemories = memories.Where(m => m.Scope == Scope.Session && !FromOtherSession(m)).ToList();
        var topicMemories = memories.Where(m => m.Scope == Scope.Topic && !FromOtherSession(m)).ToList();

        var context = new MemoryContext
        {
            UserMemories = userMemories,
            SessionMemories = sessionMemories,
            TopicMemories = topicMemories,
            Ranked = results.OrderByDescending(r => r.Score).ToList()
        };

        LogRecalled(_logger, userMemories.Count, sessionMemories.Count, topicMemories.Count, context.TotalCount);

        return context;
    }

    /// <inheritdoc />
    public async Task EndSessionAsync(
        string userId,
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);

        LogEndSessionAsync(_logger, userId, sessionId);

        // Remove implicit session if exists
        _implicitSessions.TryRemove(userId, out _);

        LogSessionEndedSuccessfully(_logger);
    }

    /// <inheritdoc />
    public async Task ForgetUserAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        LogForgetUserAsync(_logger, userId);
        using var gate = await UserGate.Memories.EnterAsync(userId, cancellationToken);

        // What the process still holds goes first: a promotion running later would write it to the store again
        if (_buffer is not null)
        {
            await _buffer.ClearAsync(userId, cancellationToken);
        }

        _workingState?.ClearState(userId);
        await DropFromWorkingMemoryAsync(userId, static _ => true, cancellationToken);

        // Every memory of the user, locked ones included, removed from the store itself — not the results of a search,
        // which is capped and ranked and skips what it does not match
        var deleted = await _store.DeleteByUserAsync(userId, hardDelete: true, cancellationToken);

        // The user's profile (facts promoted out of the memories) goes with them
        if (_archive is not null)
        {
            await _archive.RemoveAllAsync(userId, cancellationToken);
        }

        if (_snapshots is not null)
        {
            foreach (var snapshot in await _snapshots.ListSnapshotsAsync(userId, int.MaxValue, cancellationToken))
            {
                await _snapshots.DeleteSnapshotAsync(userId, snapshot.Id, cancellationToken);
            }
        }

        // Remove implicit session
        _implicitSessions.TryRemove(userId, out _);

        LogDeletedMemoriesForUser(_logger, deleted, userId);
    }

    /// <inheritdoc />
    public async Task ForgetSessionAsync(
        string userId,
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);

        LogForgetSessionAsync(_logger, userId, sessionId);
        using var gate = await UserGate.Memories.EnterAsync(userId, cancellationToken);

        bool InSession(MemoryUnit m) => m.SessionId == sessionId && m.Scope is Scope.Session or Scope.Topic;
        await DropPendingAsync(userId, item => item.SessionId == sessionId, InSession, cancellationToken);

        // The session's Session- and Topic-scoped memories, listed by the store itself — every one, soft-deleted ones included.
        // A search was used before: it is capped, ranked and skips what does not score, so «forget» left memories behind.
        // Checked again here: a store of the application's own that ignored a filter must not make forgetting a session
        // delete the user's User-scoped memories or another session's.
        var sessionMemories = (await _store.GetAllAsync(userId, new MemoryFilterOptions
        {
            SessionId = sessionId,
            Scopes = [Scope.Session, Scope.Topic],
            IncludeDeleted = true
        }, cancellationToken))
            .Where(InSession)
            .ToList();

        LogFoundSessionMemories(_logger, sessionMemories.Count);

        var deleted = await RemoveForGoodAsync(userId, sessionMemories, cancellationToken);

        LogDeletedSessionMemories(_logger, deleted);
    }

    /// <inheritdoc />
    public async Task ForgetNamespaceAsync(
        string userId,
        string @namespace,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(@namespace);

        LogForgetNamespaceAsync(_logger, userId, @namespace);
        using var gate = await UserGate.Memories.EnterAsync(userId, cancellationToken);

        bool InNamespace(MemoryUnit m) => m.Namespace == @namespace;
        await DropPendingAsync(userId, static _ => false, InNamespace, cancellationToken);

        // With what was made from them: a summary across namespaces is in none, and earlier versions put every one in none
        var all = await _store.GetAllAsync(userId, new MemoryFilterOptions { IncludeDeleted = true }, cancellationToken);
        var memories = MemorySources.WithDerived(all, InNamespace);

        var deleted = await RemoveForGoodAsync(userId, [.. memories.Reverse()], cancellationToken);

        LogDeletedNamespaceMemories(_logger, deleted, @namespace);
    }

    /// <inheritdoc />
    public async Task<int> ForgetSourceAsync(
        string userId,
        string sourceRef,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceRef);

        LogForgetSourceAsync(_logger, userId);
        using var gate = await UserGate.Memories.EnterAsync(userId, cancellationToken);

        bool Names(IReadOnlyDictionary<string, string>? metadata) =>
            MemorySources.Read(metadata).Contains(sourceRef, StringComparer.Ordinal);
        await DropPendingAsync(userId, item => Names(item.Metadata), m => Names(m.Metadata), cancellationToken);

        var all = await _store.GetAllAsync(userId, new MemoryFilterOptions { IncludeDeleted = true }, cancellationToken);

        // Memories made from them that do not name the source themselves (stored before memories did) are followed by id
        var forgotten = MemorySources.WithDerived(all, m => Names(m.Metadata));

        // Those first that only an id leads to: if this stops halfway, what leads to the rest is still there for the next call
        var removed = await RemoveForGoodAsync(
            userId, [.. forgotten.Reverse().OrderBy(m => Names(m.Metadata))], cancellationToken);

        // Before the snapshots: one taken in between would hold the facts again
        if (_archive is not null)
        {
            removed += await _archive.RemoveSourceAsync(userId, sourceRef, cancellationToken);
        }

        if (_snapshots is not null)
        {
            foreach (var summary in await _snapshots.ListSnapshotsAsync(userId, int.MaxValue, cancellationToken))
            {
                var snapshot = await _snapshots.GetSnapshotAsync(userId, summary.Id, cancellationToken);
                if (snapshot?.Facts.Any(f => f.SourceRefs.Contains(sourceRef)) == true)
                {
                    await _snapshots.DeleteSnapshotAsync(userId, summary.Id, cancellationToken);
                }
            }
        }

        LogForgotSource(_logger, removed, userId);
        return removed;
    }

    #region Helper Methods

    /// <summary>
    /// Removes memories with their text (a soft delete only hides it), locked ones included, and returns how many went.
    /// </summary>
    private async Task<int> RemoveForGoodAsync(
        string userId, IReadOnlyCollection<MemoryUnit> memories, CancellationToken cancellationToken)
    {
        // A memory soft-deleted as a merge's or summary's source can still be in the working state
        var ids = memories.Select(m => m.Id).ToHashSet();
        _workingState?.RemoveMemories(userId, m => ids.Contains(m.Id));

        var removed = 0;
        foreach (var memory in memories)
        {
            // One already soft-deleted is invisible to the primitives, so the store removes it directly
            var gone = memory.IsDeleted
                ? await _store.DeleteAsync(userId, memory.Id, hardDelete: true, cancellationToken)
                : await _primitives.DeleteAsync(new DeleteRequest
                {
                    UserId = userId,
                    MemoryId = memory.Id,
                    HardDelete = true,
                    ForceLocked = true
                }, cancellationToken);
            if (gone)
                removed++;
        }

        return removed;
    }

    /// <summary>
    /// Drops what the process holds and has not written to the store yet - buffered turns, working memory, the turns the next
    /// session summary is made from - so a promotion running later does not bring forgotten text back.
    /// </summary>
    private async Task DropPendingAsync(
        string userId, Func<SensoryMemory, bool> turn, Func<MemoryUnit, bool> memory, CancellationToken cancellationToken)
    {
        if (_buffer is not null && (await _buffer.GetPendingAsync(userId, cancellationToken)).Any(turn))
        {
            var pending = await _buffer.DrainAsync(userId, cancellationToken);
            var kept = pending.Where(item => !turn(item)).ToList();
            if (kept.Count > 0)
            {
                // Not cancellable: the turns that stay are out of the buffer until this returns
                await _buffer.RestoreAsync(kept, CancellationToken.None);
            }
        }

        _workingState?.RemoveMemories(userId, memory);
        await DropFromWorkingMemoryAsync(userId, memory, cancellationToken);
    }

    private async Task DropFromWorkingMemoryAsync(string userId, Func<MemoryUnit, bool> match, CancellationToken cancellationToken)
    {
        if (_workingMemory is null)
        {
            return;
        }

        foreach (var memory in (await _workingMemory.GetAllAsync(cancellationToken)).Where(m => m.UserId == userId && match(m)))
        {
            await _workingMemory.DemoteAsync(memory.Id, cancellationToken);
        }
    }

    /// <summary>
    /// Gets or creates an implicit session ID for zero-config (Level 0) calls.
    /// Uses userId as key to maintain session continuity within the service lifetime.
    /// </summary>
    private string GetOrCreateImplicitSession(string userId)
    {
        if (_implicitSessions.TryGetValue(userId, out var existing))
        {
            return existing;
        }

        var created = $"implicit-{userId}-{Guid.NewGuid():N}";
        var sessionId = _implicitSessions.GetOrAdd(userId, created);
        if (ReferenceEquals(sessionId, created))
        {
            LogCreatedImplicitSession(_logger, sessionId, userId);
        }

        return sessionId;
    }

    #endregion

    [LoggerMessage(Level = LogLevel.Debug, Message = "RememberAsync: UserId={UserId}, SessionId={SessionId}, Role={Role}, ContentLength={ContentLength}")]
    private static partial void LogRememberAsync(ILogger logger, string userId, string sessionId, string role, int contentLength);

    [LoggerMessage(Level = LogLevel.Trace, Message = "Classified: Type={Type}, Tier={Tier}, Importance={Importance}, ShouldPersist={ShouldPersist}")]
    private static partial void LogClassified(ILogger logger, MemoryType type, Tier tier, float importance, bool shouldPersist);

    [LoggerMessage(Level = LogLevel.Trace, Message = "Skipping transient content")]
    private static partial void LogSkippingTransient(ILogger logger);

    [LoggerMessage(Level = LogLevel.Trace, Message = "Resolved Scope={Scope}")]
    private static partial void LogResolvedScope(ILogger logger, Scope scope);

    [LoggerMessage(Level = LogLevel.Information, Message = "Remembered: MemoryId={MemoryId}, Type={Type}, Scope={Scope}, Tier={Tier}")]
    private static partial void LogRemembered(ILogger logger, Guid memoryId, MemoryType type, Scope scope, Tier tier);

    [LoggerMessage(Level = LogLevel.Debug, Message = "RecallAsync: UserId={UserId}, SessionId={SessionId}, QueryLength={QueryLength}, Limit={Limit}")]
    private static partial void LogRecallAsync(ILogger logger, string userId, string? sessionId, int queryLength, int limit);

    [LoggerMessage(Level = LogLevel.Trace, Message = "Retrieved {Count} memories")]
    private static partial void LogRetrievedMemories(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Recalled: User={User}, Session={Session}, Topic={Topic}, Total={Total}")]
    private static partial void LogRecalled(ILogger logger, int user, int session, int topic, int total);

    [LoggerMessage(Level = LogLevel.Information, Message = "EndSessionAsync: UserId={UserId}, SessionId={SessionId}")]
    private static partial void LogEndSessionAsync(ILogger logger, string userId, string sessionId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Session ended successfully")]
    private static partial void LogSessionEndedSuccessfully(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "ForgetUserAsync: UserId={UserId} (GDPR deletion)")]
    private static partial void LogForgetUserAsync(ILogger logger, string userId);


    [LoggerMessage(Level = LogLevel.Warning, Message = "Deleted {Count} memories for user {UserId}")]
    private static partial void LogDeletedMemoriesForUser(ILogger logger, int count, string userId);

    [LoggerMessage(Level = LogLevel.Information, Message = "ForgetSessionAsync: UserId={UserId}, SessionId={SessionId}")]
    private static partial void LogForgetSessionAsync(ILogger logger, string userId, string sessionId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Found {Count} session memories")]
    private static partial void LogFoundSessionMemories(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted {Count} session memories")]
    private static partial void LogDeletedSessionMemories(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Created implicit session: {SessionId} for user {UserId}")]
    private static partial void LogCreatedImplicitSession(ILogger logger, string sessionId, string userId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "ForgetNamespaceAsync: UserId={UserId}, Namespace={Namespace}")]
    private static partial void LogForgetNamespaceAsync(ILogger logger, string userId, string @namespace);

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted {Count} memories for namespace {Namespace}")]
    private static partial void LogDeletedNamespaceMemories(ILogger logger, int count, string @namespace);

    [LoggerMessage(Level = LogLevel.Information, Message = "ForgetSourceAsync: UserId={UserId}")]
    private static partial void LogForgetSourceAsync(ILogger logger, string userId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Forgot a source: {Count} memories and profile facts of user {UserId} removed")]
    private static partial void LogForgotSource(ILogger logger, int count, string userId);
}
