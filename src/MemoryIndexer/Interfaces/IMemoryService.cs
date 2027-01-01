using MemoryIndexer.Models;

#pragma warning disable CA1716 // Identifiers should not match keywords - 'namespace' parameter is intentional for memory namespace scoping

namespace MemoryIndexer.Interfaces;

/// <summary>
/// Simple API (Level 0-1) for memory operations.
/// Progressive API design: zero-config → session-aware.
/// </summary>
/// <remarks>
/// This interface provides a simplified API for 99% of use cases:
/// - **Level 0 (Zero-Config)**: RememberAsync(userId, sessionId: null, content)
///   - Auto-detects memory type with the registered IMemoryClassifier
///   - Stores in an implicit session of the user
///   - Suitable for: chat apps, personal assistants, simple games
///
/// - **Level 1 (Session-Aware)**: RememberAsync(userId, sessionId, content)
///   - Explicit session management
///   - Enables session-scoped recall
///   - Suitable for: multi-session apps, conversation history
///
/// Remember and recall take the session the same way: a nullable second argument.
///
/// For advanced use cases (Type-Aware, Full Control), use:
/// - Level 2: IMemoryPrimitives.EncodeAsync (EncodeRequest.Type and ImportanceScore are kept as given; only what is left null is classified)
/// </remarks>
public interface IMemoryService
{
    /// <summary>
    /// Stores content for a user, in a session or (with a <see langword="null"/> session) in an implicit session of the
    /// user.
    /// </summary>
    /// <param name="userId">User identifier</param>
    /// <param name="sessionId">Session identifier, or <see langword="null"/> for the user's implicit session (Level 0)</param>
    /// <param name="content">Content to remember</param>
    /// <param name="role">Role of the message sender (user, assistant, system). Preserved for episodic memories.</param>
    /// <param name="namespace">Optional namespace for memory isolation (e.g., "game:chess", "project:alpha")</param>
    /// <param name="type">The memory's type when the caller knows it (e.g. <see cref="MemoryType.Fact"/> for "remember that
    /// ..."). Overrides the classifier's type, and the content is kept even if the classifier would drop it as
    /// transient. <see langword="null"/> (default) lets the classifier decide.</param>
    /// <param name="occurredAt">When the content was said or happened, when that is not now — a conversation imported from
    /// a log. Recency and «newer wins» read it (<see cref="EncodeRequest.OccurredAt"/>). <see langword="null"/> (default): now.</param>
    /// <param name="sourceRef">The caller's id for the message or turn — read back from a recalled memory as
    /// <see cref="MemoryUnit.SourceRef"/>. <see langword="null"/> (default): none.</param>
    /// <param name="importance">The memory's importance (0–1) when the caller knows it; clamped. Overrides the classifier's
    /// score but not its small-talk drop (only <paramref name="type"/> keeps transient content). <see langword="null"/>
    /// (default): the classifier's score.</param>
    /// <param name="metadata">Caller metadata kept on the memory (e.g. tags). <see langword="null"/> (default): none.</param>
    /// <param name="inReplyTo">What the content answers, such as the question before it. It is kept in the memory's text
    /// (<c>No. (in reply to: Do you have any allergies?)</c>), so the answer is found by the question and read with it; of a text
    /// longer than 300 characters only the last question is kept. When it is a question, an answer such as "No." is not
    /// dropped as small talk. <see langword="null"/> (default): the content stands alone.</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>The stored memory, or <see langword="null"/> when the content was dropped as small talk.</returns>
    /// <remarks>
    /// Behavior:
    /// - Auto-detects Type with the registered <see cref="IMemoryClassifier"/>, unless <paramref name="type"/> is given
    /// - Tier: chosen by the classifier from type and length (a short turn is working memory, <see cref="Tier.Short"/>)
    /// - Only small talk (greetings, acknowledgements) is dropped, also a "yes" or "no" without <paramref name="inReplyTo"/>; length is measured in tokens, whatever the language
    /// - Enables session-scoped recall
    /// - Role preserved in T0-T2 tiers, abstracted in T3 (semantic)
    /// </remarks>
    Task<MemoryUnit?> RememberAsync(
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
        string? inReplyTo = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Recalls relevant memories for a user query.
    /// Returns memories grouped by scope (User/Session/Topic).
    /// </summary>
    /// <param name="userId">User identifier</param>
    /// <param name="sessionId">Optional session identifier (null for user-wide recall)</param>
    /// <param name="query">Query text for semantic search</param>
    /// <param name="limit">Maximum number of memories to return (default: 10)</param>
    /// <param name="namespace">Optional namespace filter for memory isolation (e.g., "game:chess", "project:alpha")</param>
    /// <param name="asOf">Recall as of this time when it is not now — a question asked on a past day: what happened after
    /// it is left out and recency is measured from it (<see cref="RetrieveRequest.AsOf"/>). <see langword="null"/> (default): now.</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>MemoryContext with scope-grouped memories</returns>
    /// <remarks>
    /// Scope grouping:
    /// - UserMemories: Cross-session context — Scope=User memories, and, when sessionId is given, anything an earlier session stored
    /// - SessionMemories: Current session context (Scope=Session)
    /// - TopicMemories: Current topic (Scope=Topic, internal use)
    ///
    /// If sessionId is null:
    /// - Returns only UserMemories (cross-session)
    /// - SessionMemories and TopicMemories will be empty
    ///
    /// If sessionId is provided:
    /// - Returns UserMemories + SessionMemories + TopicMemories
    /// - Filtered by relevance to query
    /// </remarks>
    Task<MemoryContext> RecallAsync(
        string userId,
        string? sessionId,
        string query,
        int limit = 10,
        string? @namespace = null,
        DateTimeOffset? asOf = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Ends a session and triggers session-level memory consolidation.
    /// </summary>
    /// <param name="userId">User identifier</param>
    /// <param name="sessionId">Session identifier</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>Task representing the async operation</returns>
    /// <remarks>
    /// Behavior:
    /// - Promotes worthy session memories to User scope
    /// - Archives session context for future reference
    /// - Cleans up short-term session data
    /// - Should be called when user conversation ends
    /// </remarks>
    Task EndSessionAsync(
        string userId,
        string sessionId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Forgets all memories for a user (GDPR compliance).
    /// </summary>
    /// <param name="userId">User identifier</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>Task representing the async operation</returns>
    /// <remarks>
    /// Behavior:
    /// - Deletes all memories for the user across all sessions
    /// - Deletes the user's profile (the facts promoted into <see cref="IArchiveStore"/>), when one is registered
    /// - Irreversible operation
    /// - Use for GDPR "right to be forgotten" compliance
    /// </remarks>
    Task ForgetUserAsync(
        string userId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Forgets all memories for a specific session.
    /// </summary>
    /// <param name="userId">User identifier</param>
    /// <param name="sessionId">Session identifier</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>Task representing the async operation</returns>
    /// <remarks>
    /// Behavior:
    /// - Permanently deletes every Session- and Topic-scoped memory of the session, locked and soft-deleted ones included,
    ///   listed from the store (not by a search, which is capped and skips what does not score)
    /// - Deletes every memory made from one of them too: a merge, summary or reflection that mixes them with others goes whole
    /// - Preserves other User-scoped memories and other sessions' memories
    /// - Useful for session reset or testing
    /// </remarks>
    Task ForgetSessionAsync(
        string userId,
        string sessionId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Forgets all memories for a specific namespace within a user.
    /// </summary>
    /// <param name="userId">User identifier</param>
    /// <param name="namespace">Namespace to forget</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <remarks>
    /// Permanently deletes every memory in the namespace, locked and soft-deleted ones included, listed from the store (not by
    /// a search, which is capped and skips what does not score), and every memory made from one of them, whole.
    /// </remarks>
    Task ForgetNamespaceAsync(
        string userId,
        string @namespace,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Forgets what one source said: a message or turn the caller named with <c>sourceRef</c> when it was remembered.
    /// </summary>
    /// <param name="userId">User identifier</param>
    /// <param name="sourceRef">The source, as given to <see cref="RememberAsync"/>; compared exactly</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>The number of memories and profile facts removed</returns>
    /// <remarks>
    /// Permanently deletes, in every session and namespace of the user, locked and soft-deleted ones included:
    /// - the memories that name the source (<see cref="MemoryUnit.SourceRefs"/>), and the memories made from them. A summary,
    ///   merge or reflection made from several sources goes whole: one source's words cannot be taken out of it
    /// - the profile facts only that source stated (<see cref="IArchiveStore.RemoveSourceAsync"/>), and the profile snapshots
    ///   that hold a fact it stated
    ///
    /// Not found by source: a turn that repeated a stored one word for word (the first turn's memory was kept, under the first
    /// turn's source), and summaries, backups and profile facts stored before memories kept their sources. What the application
    /// keeps in the process through other services - rolling summaries, correction history, a self-edited working memory, a built
    /// knowledge graph, an entity store - is its own to clear.
    ///
    /// Waits for a promotion, summary, merge, fact extraction or retention run of the user that is under way in this process, so none of them
    /// stores the text afterwards. A correction, deduplication, reflection or inference run at the same time, and another process on
    /// the same store, are not waited for: call this again after them. A call that failed or was cancelled can be repeated.
    /// </remarks>
    Task<int> ForgetSourceAsync(
        string userId,
        string sourceRef,
        CancellationToken cancellationToken = default);
}
