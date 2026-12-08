using System.Reflection;
using MemoryIndexer.Configuration;
using MemoryIndexer.Interfaces;
using MemoryIndexer.Models;
using MemoryIndexer.Sdk.Extensions;
using MemoryIndexer.Sdk.Intelligence.Consolidation;
using MemoryIndexer.Sdk.Intelligence.Deduplication;
using MemoryIndexer.Sdk.Intelligence.Profile;
using MemoryIndexer.Sdk.Mcp.Tools;
using MemoryIndexer.Services;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace MemoryIndexer.Sdk.Tests;

/// <summary>
/// <see cref="IMemoryService.ForgetSourceAsync"/>: what one message said is gone from the memories, from everything made out of
/// them and from the profile, and what others said stays. Every path that writes one memory's text into another is here, because
/// a path that does not carry the source leaves the text behind after «forgotten» was answered.
/// </summary>
public sealed class ForgetSourceTests : IDisposable
{
    private const string Secret = "The vault code is 7741 and it is written on the blue card";
    private const string Other = "The meeting moved to Thursday afternoon in the large room";

    private readonly string _database = Path.Combine(Path.GetTempPath(), $"forget-source-{Guid.NewGuid():N}.db");
    private readonly ScriptedExtractor _extractor = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_database);
    }

    private ServiceProvider Build(StorageType storage = StorageType.InMemory, DuplicateAction? onDuplicate = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IFactExtractor>(_extractor);
        if (onDuplicate is { } action)
        {
            services.AddSingleton<IDeduplicationService>(sp => new FixedDuplicate(sp.GetRequiredService<IMemoryStore>(), action));
        }

        services.AddMemoryIndexer(o =>
        {
            o.Embedding.Provider = EmbeddingProvider.Mock;
            o.Embedding.Dimensions = 8;
            o.Storage.Type = storage;
            if (storage == StorageType.SqliteVec)
            {
                o.Storage.ConnectionString = _database;
            }

            // Only the test decides when a session is summarized
            o.WorkingMemory.EnableTopicChangeDetection = false;
        });
        return services.BuildServiceProvider();
    }

    private static Task<MemoryUnit> Turn(ServiceProvider provider, string content, string? source, Action<EncodeRequestParts>? with = null)
    {
        var parts = new EncodeRequestParts();
        with?.Invoke(parts);
        return provider.GetRequiredService<IMemoryPrimitives>().EncodeAsync(
            new EncodeRequest
            {
                UserId = parts.User,
                SessionId = parts.Session,
                Namespace = parts.Namespace,
                Content = content,
                SourceRef = source,
                Tier = parts.Tier,
                Scope = parts.Scope,
                Type = MemoryType.Episodic,
                Topics = ["vault"],
                ImportanceScore = 0.9f,
                IsLocked = parts.Locked
            }, Ct);
    }

    private sealed class EncodeRequestParts
    {
        public string User { get; set; } = "u";
        public string? Session { get; set; } = "s1";
        public string? Namespace { get; set; }
        public Tier Tier { get; set; } = Tier.Long;
        public Scope Scope { get; set; } = Scope.Session;
        public bool Locked { get; set; }
    }

    private static async Task<List<MemoryUnit>> Everything(ServiceProvider provider, string user = "u") =>
        [.. await provider.GetRequiredService<IMemoryStore>().GetAllAsync(user, new MemoryFilterOptions { IncludeDeleted = true }, Ct)];

    private static Task<int> Forget(ServiceProvider provider, string source) =>
        provider.GetRequiredService<IMemoryService>().ForgetSourceAsync("u", source, Ct);

    private static void AssertNoSecret(IEnumerable<MemoryUnit> memories) =>
        Assert.DoesNotContain(memories, m => m.Content.Contains("7741", StringComparison.Ordinal));

    [Theory]
    [InlineData(StorageType.InMemory)]
    [InlineData(StorageType.SqliteVec)]
    public async Task ItsMemoriesGo_WhereverTheyAre_AndNoOthers(StorageType storage)
    {
        using var provider = Build(storage);
        await Turn(provider, Secret, "m1");
        await Turn(provider, Secret + ", locked", "m1", p => { p.Locked = true; p.Session = "s2"; p.Scope = Scope.User; });
        await Turn(provider, Secret + ", in a namespace", "m1", p => p.Namespace = "work");
        var softDeleted = await Turn(provider, Secret + ", deleted", "m1");
        await provider.GetRequiredService<IMemoryStore>().DeleteAsync("u", softDeleted.Id, hardDelete: false, Ct);
        await Turn(provider, Other, "m10");
        await Turn(provider, "No source at all for this sentence about lunch", null);
        await Turn(provider, "Another user said this under the same id", "m1", p => p.User = "other");

        Assert.Equal(4, await Forget(provider, "m1"));

        Assert.Equal(2, (await Everything(provider)).Count);
        AssertNoSecret(await Everything(provider));
        Assert.Single(await Everything(provider, "other"));
        Assert.Equal(0, await Forget(provider, "m1"));
    }

    [Theory]
    [InlineData("merge")]
    [InlineData("summary")]
    [InlineData("split")]
    [InlineData("reflection")]
    [InlineData("session summary")]
    [InlineData("backup")]
    [InlineData("contradiction")]
    [InlineData("combined duplicates")]
    [InlineData("buffer")]
    public async Task WhatWasMadeFromIt_NamesIt_AndGoesWithIt_EvenWhenTheOriginalIsGone(string how)
    {
        using var provider = Build();
        var store = provider.GetRequiredService<IMemoryStore>();
        var primitives = provider.GetRequiredService<IMemoryPrimitives>();
        var corrector = provider.GetRequiredService<IMemorySelfCorrector>();

        MemoryUnit derived;
        string[] expected = ["m1", "m2"];
        if (how == "buffer")
        {
            var buffer = provider.GetRequiredService<IBuffer>();
            await buffer.EnqueueAsync(Secret, "u", "s1", metadata: new() { [MemoryUnit.SourceRefKey] = "m1" }, cancellationToken: Ct);
            var promoted = await provider.GetRequiredService<ISensoryPromoter>().PromoteAsync("u", PromotionTriggerType.Manual, Ct);
            derived = Assert.Single(promoted.CreatedMemories);
            await store.StoreAsync(derived, Ct);
            expected = ["m1"];
        }
        else
        {
            var tier = how == "session summary" ? Tier.Short : Tier.Long;
            var a = await Turn(provider, Secret, "m1", p => p.Tier = tier);
            var b = await Turn(provider, Other, "m2", p => p.Tier = tier);
            var c = await Turn(provider, "Lunch on Friday is at the noodle place near the station", null, p => p.Tier = tier);
            Guid[] known = [a.Id, b.Id, c.Id];
            switch (how)
            {
                case "merge":
                    await primitives.MergeAsync(new MergeRequest { UserId = "u", MemoryIds = [a.Id, b.Id] }, Ct);
                    break;
                case "summary":
                    await primitives.SummarizeAsync(new SummarizeRequest { UserId = "u", MemoryIds = [a.Id, b.Id] }, Ct);
                    break;
                case "split":
                    a.Content = string.Join(" ", Enumerable.Repeat(Secret + ".", 20));
                    await store.UpdateAsync(a, Ct);
                    Assert.True((await primitives.SplitAsync(new SplitRequest { UserId = "u", MemoryId = a.Id, MaxChunkSize = 100 }, Ct)).Count > 1);
                    expected = ["m1"];
                    break;
                case "reflection":
                    var reflections = await provider.GetRequiredService<IMemoryConsolidator>().GenerateReflectionsAsync([a, b, c], Ct);
                    Assert.NotEmpty(reflections);
                    foreach (var reflection in reflections)
                        await store.StoreAsync(reflection, Ct);
                    break;
                case "session summary":
                    await provider.GetRequiredService<IShortTermMemoryOrchestrator>()
                        .ArchiveToSessionAsync("u", WorkingPromotionTrigger.IdleTimeout, cancellationToken: Ct);
                    break;
                case "backup":
                    await corrector.ApplyCorrectionsAsync("u",
                        [new MemoryCorrection { MemoryId = a.Id, Type = CorrectionType.ContentUpdate, CorrectedContent = "The vault has a code" }],
                        new CorrectionOptions { CreateBackup = true, ValidateBeforeApply = false }, Ct);
                    expected = ["m1"];
                    break;
                case "contradiction":
                    await corrector.ResolveContradictionAsync(
                        new MemoryContradiction { Memory1 = a, Memory2 = b }, ResolutionStrategy.Merge, Ct);
                    break;
                default:
                    await provider.GetRequiredService<DuplicateDetector>().MergeDuplicatesAsync(
                        new MemoryIndexer.Sdk.Intelligence.Deduplication.DuplicateGroup { PrimaryMemory = b, Duplicates = [a] }, MergeStrategy.CombineContent, Ct);
                    known = [a.Id, c.Id];
                    break;
            }

            derived = (await Everything(provider)).First(m => !known.Contains(m.Id));

            // The originals are gone for good: only what the derived memory itself says can lead to it now
            foreach (var id in known)
                await store.DeleteAsync("u", id, hardDelete: true, Ct);
        }

        Assert.Equal(expected, derived.SourceRefs.Order(StringComparer.Ordinal));
        Assert.Contains(await Everything(provider), m => m.Content.Contains("7741", StringComparison.Ordinal));

        Assert.True(await Forget(provider, "m1") > 0);

        AssertNoSecret(await Everything(provider));
    }

    [Fact]
    public async Task AMemoryThatOnlyNamesItsOriginalsById_GoesToo_ThroughAnyNumberOfSteps()
    {
        using var provider = Build();
        var store = provider.GetRequiredService<IMemoryStore>();
        var a = await Turn(provider, Secret, "m1");

        // As stored before memories kept the sources of what they were made from
        MemoryUnit Made(string key, params Guid[] from) => new()
        {
            UserId = "u",
            Content = "Summary: code 7741",
            Embedding = new float[8],
            Metadata = new() { ["split_source"] = Guid.NewGuid().ToString(), [key] = string.Join(",", from) }
        };
        var summary = await store.StoreAsync(Made("summary_of", Guid.NewGuid(), a.Id), Ct);
        await store.StoreAsync(Made("merged_from", summary.Id), Ct);
        await store.StoreAsync(new MemoryUnit { UserId = "u", Content = Other, Embedding = new float[8], Metadata = new() { ["summary_of"] = Guid.NewGuid().ToString() } }, Ct);

        Assert.Equal(3, await Forget(provider, "m1"));

        Assert.Equal(Other, Assert.Single(await Everything(provider)).Content);
    }

    [Fact]
    public async Task TurnsNotYetSummarizedOrPromoted_DoNotBringItBack()
    {
        using var provider = Build();
        var buffer = provider.GetRequiredService<IBuffer>();
        await Turn(provider, Secret, "m1", p => p.Tier = Tier.Short);
        await Turn(provider, Other, "m2", p => p.Tier = Tier.Short);
        await Turn(provider, "Lunch on Friday is at the noodle place near the station", "m3", p => p.Tier = Tier.Short);
        await buffer.EnqueueAsync(Secret, "u", "s1", metadata: new() { [MemoryUnit.SourceRefKey] = "m1" }, cancellationToken: Ct);
        await buffer.EnqueueAsync(Other, "u", "s1", metadata: new() { [MemoryUnit.SourceRefKey] = "m2" }, cancellationToken: Ct);

        await Forget(provider, "m1");
        await provider.GetRequiredService<IShortTermMemoryOrchestrator>()
            .ArchiveToSessionAsync("u", WorkingPromotionTrigger.IdleTimeout, cancellationToken: Ct);

        AssertNoSecret(await Everything(provider));
        var summary = Assert.Single(await Everything(provider), m => m.Metadata?.GetValueOrDefault("source") == "working_archival");
        Assert.Equal(["m2", "m3"], summary.SourceRefs);
        Assert.Equal(Other, Assert.Single(await buffer.GetPendingAsync("u", Ct)).Content);
    }

    [Theory]
    [InlineData(DuplicateAction.Update, "m2")]
    [InlineData(DuplicateAction.Merge, "m1")]
    [InlineData(DuplicateAction.Skip, "m1")]
    public async Task ADuplicateTurn_LeavesTheMemoryNamingTheTurnWhoseTextItHolds(DuplicateAction action, string expected)
    {
        using var provider = Build(onDuplicate: action);
        await Turn(provider, Secret, "m1");

        var stored = await Turn(provider, Other, "m2");

        Assert.Equal([expected], stored.SourceRefs);
        Assert.Equal([expected], Assert.Single(await Everything(provider)).SourceRefs);
    }

    [Theory]
    [InlineData(DuplicateAction.Update, "m2")]
    [InlineData(DuplicateAction.Merge, "m1,m2")]
    public async Task MemoryServiceDuplicates_NameTheSourcesOfTheTextTheyHold(DuplicateAction action, string expected)
    {
        using var provider = Build();
        var first = await Turn(provider, Secret, "m1");
        using var duplicates = Build(onDuplicate: action);
        await duplicates.GetRequiredService<IMemoryStore>().StoreAsync(first, Ct);

        var stored = await duplicates.GetRequiredService<MemoryService>().StoreAsync(
            "u", Other, MemoryType.Fact, metadata: new() { [MemoryUnit.SourceRefKey] = "m2" }, cancellationToken: Ct);

        Assert.Equal(expected.Split(','), stored.SourceRefs);
    }

    [Fact]
    public void SourceRefs_KeepIdsWithCommasAndQuotes_AndReadAPlainValueAsOneId()
    {
        var memory = new MemoryUnit { Metadata = new() { [MemoryUnit.SourceRefKey] = "a,b" } };
        memory.AddSourceRefs(["a,b", "c\"d", "", "c\"d"]);
        Assert.Equal(["a,b", "c\"d"], memory.SourceRefs);
        Assert.Equal("a,b", memory.SourceRef);

        memory.AddSourceRefs(["e"]);
        Assert.Equal(["a,b", "c\"d", "e"], memory.SourceRefs);

        Assert.Equal(["plain, text"], new MemoryUnit { Metadata = new() { [MemoryUnit.SourceRefsKey] = "plain, text" } }.SourceRefs);
        Assert.Empty(new MemoryUnit().SourceRefs);
    }

    private static Task<FastTrackResult> State(ServiceProvider provider, string value, string? source) =>
        provider.GetRequiredService<IFastTrackPromoter>().ProcessAsync(
            new FactExtractionContext { Content = value, UserId = "u", SessionId = "s1", SourceRef = source }, Ct);

    private static IArchiveStore Archive(ServiceProvider provider) => provider.GetRequiredService<IArchiveStore>();

    [Theory]
    [InlineData(StorageType.InMemory)]
    [InlineData(StorageType.SqliteVec)]
    public async Task AProfileFact_GoesWithTheOnlySourceThatStatedIt(StorageType storage)
    {
        using var provider = Build(storage);
        await State(provider, "lives in Seoul", "m1");

        Assert.Equal(0, await Forget(provider, "m2"));
        Assert.Equal(["m1"], Assert.Single(await Archive(provider).GetAllAsync("u", Ct)).SourceRefs);
        Assert.Equal(1, await Forget(provider, "m1"));

        Assert.Empty(await Archive(provider).GetAllAsync("u", Ct));
    }

    [Theory]
    [InlineData("m2", 1)]
    [InlineData(null, 0)]
    public async Task AProfileFactSomeoneElseStatedToo_Stays(string? second, int namesLeft)
    {
        foreach (var skipsDuplicates in new[] { true, false })
        {
            _extractor.SkipDuplicates = skipsDuplicates;
            using var provider = Build();
            await State(provider, "lives in Seoul", "m1");
            await State(provider, "lives in Seoul", second);

            Assert.Equal(0, await Forget(provider, "m1"));

            var fact = Assert.Single(await Archive(provider).GetAllAsync("u", Ct));
            Assert.Equal("lives in Seoul", fact.Value);
            Assert.Equal(namesLeft, fact.SourceRefs.Count);
            Assert.DoesNotContain("m1", fact.SourceRefs);
        }
    }

    // Three values in turn, from three sources: what is left is what the profile would hold had the forgotten one never been said
    [Theory]
    [InlineData("m1", "Jeju", "Busan")]
    [InlineData("m2", "Jeju", "Seoul")]
    [InlineData("m3", "Busan", "Seoul")]
    public async Task ForgettingOneValueOfAFact_KeepsTheOthersAndTheirOrder(string forgotten, string current, string history)
    {
        using var provider = Build();
        await State(provider, "Seoul", "m1");
        await State(provider, "Busan", "m2");
        await State(provider, "Jeju", "m3");

        Assert.Equal(1, await Forget(provider, forgotten));

        var now = await Archive(provider).GetAsync("u", ScriptedExtractor.Key, Ct);
        Assert.Equal((current, true, null), (now!.Value, now.IsActive, now.ValidTo));
        Assert.Equal(current, now.Metadata["object"]);
        Assert.Equal([current, history], (await Archive(provider).GetHistoryAsync("u", ScriptedExtractor.Key, Ct)).Select(e => e.Value));
        Assert.Equal(2, (await Archive(provider).GetAllAsync("u", Ct)).Count);

        // The chain still takes a new value
        await State(provider, "Daegu", "m4");
        Assert.Equal(["Daegu", current, history], (await Archive(provider).GetHistoryAsync("u", ScriptedExtractor.Key, Ct)).Select(e => e.Value));
    }

    [Fact]
    public async Task ForgettingTheLastTwoValuesOfAFact_BringsTheFirstBack()
    {
        using var provider = Build();
        await State(provider, "Seoul", "m1");
        await State(provider, "Busan", "m2");
        await State(provider, "Jeju", "m2");

        Assert.Equal(2, await Forget(provider, "m2"));

        var fact = Assert.Single(await Archive(provider).GetAllAsync("u", Ct));
        Assert.Equal((ScriptedExtractor.Key, "Seoul", true), (fact.Key, fact.Value, fact.IsActive));
    }

    [Fact]
    public async Task ANewValue_DoesNotKeepWhatWasRecordedAboutTheOldOne()
    {
        using var provider = Build();
        await State(provider, "Seoul", "m1");
        await Archive(provider).ConfirmAsync("u", ScriptedExtractor.Key, "said so in Seoul", Ct);

        var updated = await Archive(provider).ArchiveAndUpdateAsync("u", ScriptedExtractor.Key, "Busan", Ct);

        Assert.Equal(["predicate", "subject"], updated!.Metadata.Keys.Order(StringComparer.Ordinal));
        Assert.Empty(updated.SourceRefs);
        Assert.Contains("said so in Seoul", (await Archive(provider).GetHistoryAsync("u", ScriptedExtractor.Key, Ct))[1].Metadata.Values);
    }

    [Fact]
    public async Task AnInferredFact_GoesWithAnyOfTheFactsItCameFrom()
    {
        using var provider = Build();
        var archive = Archive(provider);
        await archive.SetAsync("u", new SemanticStoreEntry { Key = "a", Value = "works at the harbor", Confidence = 1, SourceRefs = ["m1"] }, Ct);
        await archive.SetAsync("u", new SemanticStoreEntry { Key = "b", Value = "lives nearby", Confidence = 1, SourceRefs = ["m2"] }, Ct);
        var engine = provider.GetRequiredService<IFactInferenceEngine>();
        engine.RegisterRule(new HarborRule());
        Assert.Equal(1, (await engine.InferForUserAsync("u", new InferenceOptions { EnabledTypes = [InferenceType.Custom], AutoStore = true }, Ct)).StoredCount);
        Assert.Contains(await archive.GetAllAsync("u", Ct), e => e.SourceRefs.Order(StringComparer.Ordinal).SequenceEqual(["m1", "m2"]));

        Assert.Equal(2, await Forget(provider, "m1"));

        Assert.Equal("b", Assert.Single(await archive.GetAllAsync("u", Ct)).Key);
    }

    [Fact]
    public async Task ProfileSnapshotsThatHoldIt_Go_AndTheOthersStay()
    {
        using var provider = Build();
        var snapshots = provider.GetRequiredService<IProfileSnapshotService>();
        await Archive(provider).SetAsync("u", new SemanticStoreEntry { Key = "b", Value = "plays chess", Confidence = 1, SourceRefs = ["m2"] }, Ct);
        var before = await snapshots.CreateSnapshotAsync("u", "before", Ct);
        await State(provider, "lives in Seoul", "m1");
        await snapshots.CreateSnapshotAsync("u", "with", Ct);

        await Forget(provider, "m1");

        Assert.Equal(before.Id, Assert.Single(await snapshots.ListSnapshotsAsync("u", 10, Ct)).Id);
    }

    [Fact]
    public async Task AReadThatNotesItsTime_DoesNotWriteTheForgottenValueBack()
    {
        using var provider = Build();
        await State(provider, "Seoul", "m1");
        await State(provider, "Busan", "m2");
        var archive = Archive(provider);
        var entry = (await archive.GetAsync("u", ScriptedExtractor.Key, Ct))!;
        entry.LastAccessedAt = DateTime.UtcNow.AddDays(-1); // so the next read is written to the store
        await archive.SetAsync("u", entry, Ct);

        // A reader whose first read is overtaken by the forget
        var store = DispatchProxy.Create<IMemoryStore, OvertakenStore>();
        var proxy = (OvertakenStore)(object)store;
        proxy.Inner = provider.GetRequiredService<IMemoryStore>();
        proxy.AfterFirstRead = () => archive.RemoveSourceAsync("u", "m2", Ct);
        var reader = ActivatorUtilities.CreateInstance<ArchiveStoreService>(provider, store);
        await reader.GetAsync("u", ScriptedExtractor.Key, Ct);

        Assert.Null(proxy.AfterFirstRead);
        Assert.Equal("Seoul", (await archive.GetAsync("u", ScriptedExtractor.Key, Ct))!.Value);
        Assert.DoesNotContain(await archive.GetAllAsync("u", Ct), e => e.Value == "Busan");
    }

    [Fact]
    public async Task TheMcpTools_StoreASourceAndForgetIt()
    {
        using var provider = Build();
        var tools = ActivatorUtilities.CreateInstance<MemoryTools>(provider);
        var facts = ActivatorUtilities.CreateInstance<FactExtractionTools>(provider);
        Assert.True((await tools.StoreMemory(Secret, type: "fact", sourceRef: "m1", cancellationToken: Ct)).Success);
        Assert.True((await tools.StoreMemory(Other, type: "fact", sourceRef: "m2", cancellationToken: Ct)).Success);
        Assert.Equal(1, (await facts.ExtractFacts("lives in Seoul", sourceRef: "m1", cancellationToken: Ct)).FastTracked);

        var result = await tools.ForgetSource("m1", Ct);

        Assert.Equal((true, 2), (result.Success, result.Removed));
        Assert.Equal(0, (await tools.ForgetSource("m1", Ct)).Removed);
        Assert.False((await tools.ForgetSource(" ", Ct)).Success);
        var user = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<MemoryIndexerOptions>>().Value.DefaultUserId;
        Assert.Equal(Other, Assert.Single(await Everything(provider, user)).Content);
    }

    /// <summary>One fact per statement, always about the same thing; the statement is its value.</summary>
    private sealed class ScriptedExtractor : IFactExtractor
    {
        public const string Key = "location:user:city";

        public bool SkipDuplicates { get; set; } = true;

        public Task<FactExtractionResult> ExtractAsync(FactExtractionContext context, CancellationToken cancellationToken = default) =>
            Task.FromResult(new FactExtractionResult
            {
                Facts =
                [
                    new UserFact
                    {
                        Content = context.Content,
                        Category = FactCategory.Location,
                        Confidence = 0.95f,
                        PromotionPath = PromotionPath.FastTrack,
                        Subject = "user",
                        Predicate = "city",
                        Object = context.Content
                    }
                ]
            });

        public Task<FactValidationResult> ValidateAsync(
            UserFact fact, IReadOnlyList<MemoryUnit> existingFacts, CancellationToken cancellationToken = default)
        {
            var same = SkipDuplicates ? existingFacts.FirstOrDefault(m => m.Content == fact.Content) : null;
            return Task.FromResult(same is null
                ? new FactValidationResult { IsValid = true }
                : new FactValidationResult
                {
                    ConflictType = FactConflictType.Duplicate,
                    ConflictingMemory = same,
                    RecommendedAction = FactConflictAction.Skip
                });
        }
    }

#pragma warning disable CA1852 // DispatchProxy derives from it at run time
    private class OvertakenStore : DispatchProxy
#pragma warning restore CA1852
    {
        public IMemoryStore Inner { get; set; } = null!;
        public Func<Task>? AfterFirstRead { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var result = targetMethod!.Invoke(Inner, args);
            return targetMethod.Name == nameof(IMemoryStore.GetByIdAsync) && AfterFirstRead is { } then
                ? ReadThenAsync((Task<MemoryUnit?>)result!, then)
                : result;
        }

        private async Task<MemoryUnit?> ReadThenAsync(Task<MemoryUnit?> read, Func<Task> then)
        {
            AfterFirstRead = null;
            var memory = await read;
            var copy = memory is null ? null : new MemoryUnit
            {
                Id = memory.Id,
                UserId = memory.UserId,
                Content = memory.Content,
                Embedding = memory.Embedding,
                Metadata = new Dictionary<string, string>(memory.Metadata ?? [])
            };
            await then();
            return copy;
        }
    }

    private sealed class HarborRule : IInferenceRule
    {
        public string Name => "harbor";
        public string Description => "harbor";
        public InferenceType Type => InferenceType.Custom;

        public Task<IReadOnlyList<InferredFact>> EvaluateAsync(
            IReadOnlyList<SemanticStoreEntry> facts, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<InferredFact>>(
                [new InferredFact { Content = "lives by the harbor", Confidence = 0.95f, Type = Type, ShouldStore = true, SourceFactKeys = ["a", "b"] }]);
    }

    /// <summary>Calls everything after the first memory a duplicate of it.</summary>
    private sealed class FixedDuplicate(IMemoryStore store, DuplicateAction action) : IDeduplicationService
    {
        public async Task<DuplicateCheckResult> CheckForDuplicateAsync(
            string content, string userId, float? similarityThreshold = null, string? contentType = null, int? lookbackWindow = null,
            CancellationToken cancellationToken = default)
        {
            var existing = await store.GetAllAsync(userId, null, cancellationToken) is [var first, ..] ? first : null;
            return new DuplicateCheckResult
            {
                IsDuplicate = existing is not null,
                DuplicateType = existing is null ? DuplicateType.None : DuplicateType.Exact,
                ExistingMemory = existing,
                SimilarityScore = 1,
                RecommendedAction = existing is null ? DuplicateAction.Add : action
            };
        }
    }
}
