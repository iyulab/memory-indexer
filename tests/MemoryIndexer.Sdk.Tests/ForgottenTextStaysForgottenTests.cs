using MemoryIndexer.Configuration;
using MemoryIndexer.Interfaces;
using MemoryIndexer.Models;
using MemoryIndexer.Sdk.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace MemoryIndexer.Sdk.Tests;

/// <summary>
/// What was forgotten does not come back. The working-memory state kept the text of recent turns in the process, so the next
/// session summary wrote a forgotten (or deleted) turn into the store again; profile snapshots kept a forgotten user's facts; and
/// forgetting a namespace deleted the results of a capped search, so locked and soft-deleted memories stayed.
/// </summary>
public class ForgottenTextStaysForgottenTests
{
    private const string Secret = "The vault code is 7741 and it is written on the blue card";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ServiceProvider Build()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMemoryIndexer(o =>
        {
            o.Embedding.Provider = EmbeddingProvider.Mock;
            o.Embedding.Dimensions = 8;
            // Only the test decides when a session is summarized
            o.WorkingMemory.EnableTopicChangeDetection = false;
        });
        return services.BuildServiceProvider();
    }

    private static Task<MemoryUnit> Turn(ServiceProvider provider, string content, string session = "s1") =>
        provider.GetRequiredService<IMemoryPrimitives>().EncodeAsync(
            new EncodeRequest { UserId = "u", SessionId = session, Content = content, Tier = Tier.Short, Scope = Scope.Session, Type = MemoryType.Episodic }, Ct);

    private static async Task SummarizeSession(ServiceProvider provider) =>
        await provider.GetRequiredService<IShortTermMemoryOrchestrator>().ArchiveToSessionAsync("u", WorkingPromotionTrigger.IdleTimeout, cancellationToken: Ct);

    private static async Task<IReadOnlyList<MemoryUnit>> Everything(ServiceProvider provider) =>
        await provider.GetRequiredService<IMemoryStore>().GetAllAsync("u", new MemoryFilterOptions { IncludeDeleted = true }, Ct);

    [Fact]
    public async Task TheSessionSummary_HoldsTheTurns_WhenNothingWasForgotten()
    {
        using var provider = Build();
        await Turn(provider, Secret);
        await Turn(provider, "The meeting moved to Thursday afternoon in the large room");

        await SummarizeSession(provider);

        Assert.Equal(2, (await Everything(provider)).Count(m => m.Content.Contains("7741", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("user")]
    [InlineData("session")]
    [InlineData("delete")]
    public async Task ASessionSummaryWrittenLater_DoesNotBringTheTextBack(string how)
    {
        using var provider = Build();
        var memory = provider.GetRequiredService<IMemoryService>();
        var secret = await Turn(provider, Secret);
        await Turn(provider, "The vault door is painted green and has two hinges");

        switch (how)
        {
            case "user":
                await memory.ForgetUserAsync("u", Ct);
                break;
            case "session":
                await memory.ForgetSessionAsync("u", "s1", Ct);
                break;
            default:
                await provider.GetRequiredService<IMemoryPrimitives>().DeleteAsync(
                    new DeleteRequest { UserId = "u", MemoryId = secret.Id, HardDelete = true }, Ct);
                break;
        }

        await Turn(provider, "The meeting moved to Thursday afternoon in the large room", "s2");
        await Turn(provider, "Lunch on Friday is at the noodle place near the station", "s2");
        await SummarizeSession(provider);

        Assert.DoesNotContain(await Everything(provider), m => m.Content.Contains("7741", StringComparison.Ordinal));
        Assert.Contains(await Everything(provider), m => m.Metadata?.GetValueOrDefault("source") == "working_archival");
    }

    [Fact]
    public async Task ForgetSession_DropsItsBufferedTurns_AndKeepsTheOthersInOrder()
    {
        using var provider = Build();
        var buffer = provider.GetRequiredService<IBuffer>();
        await buffer.EnqueueAsync("first", "u", "s2", cancellationToken: Ct);
        await buffer.EnqueueAsync(Secret, "u", "s1", cancellationToken: Ct);
        await buffer.EnqueueAsync("second", "u", "s2", cancellationToken: Ct);

        await provider.GetRequiredService<IMemoryService>().ForgetSessionAsync("u", "s1", Ct);

        Assert.Equal(["first", "second"], (await buffer.GetPendingAsync("u", Ct)).Select(i => i.Content));

        await provider.GetRequiredService<IMemoryService>().ForgetUserAsync("u", Ct);

        Assert.Empty(await buffer.GetPendingAsync("u", Ct));
    }

    [Fact]
    public async Task ForgetUser_RemovesTheProfileSnapshots()
    {
        using var provider = Build();
        var snapshots = provider.GetRequiredService<IProfileSnapshotService>();
        var archive = provider.GetRequiredService<IArchiveStore>();
        foreach (var user in new[] { "u", "other" })
        {
            await archive.SetAsync(user, new SemanticStoreEntry { Key = "identity:user:name", Value = "User's name is John" }, Ct);
            for (var i = 0; i < 12; i++)
                await snapshots.CreateSnapshotAsync(user, cancellationToken: Ct);
        }

        await provider.GetRequiredService<IMemoryService>().ForgetUserAsync("u", Ct);

        Assert.Empty(await snapshots.ListSnapshotsAsync("u", 100, Ct));
        Assert.Equal(12, (await snapshots.ListSnapshotsAsync("other", 100, Ct)).Count);
    }

    [Fact]
    public async Task ForgetNamespace_RemovesEveryMemoryInIt_LockedAndSoftDeletedIncluded_AndNothingElse()
    {
        using var provider = Build();
        var store = provider.GetRequiredService<IMemoryStore>();
        MemoryUnit In(string? ns, string content) => new() { UserId = "u", Namespace = ns, Content = content, Embedding = new float[8] };

        await store.StoreAsync(In("work", "a note"), Ct);
        var locked = In("work", "a locked note");
        locked.IsLocked = true;
        await store.StoreAsync(locked, Ct);
        var softDeleted = await store.StoreAsync(In("work", "a soft-deleted note"), Ct);
        await store.DeleteAsync("u", softDeleted.Id, hardDelete: false, Ct);
        await store.StoreAsync(In("home", "another namespace"), Ct);
        await store.StoreAsync(In(null, "no namespace"), Ct);

        await provider.GetRequiredService<IMemoryService>().ForgetNamespaceAsync("u", "work", Ct);

        Assert.Equal(["another namespace", "no namespace"], (await Everything(provider)).Select(m => m.Content).Order(StringComparer.Ordinal));
    }
}
