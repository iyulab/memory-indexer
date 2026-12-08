using MemoryIndexer.Configuration;
using MemoryIndexer.Interfaces;
using MemoryIndexer.Models;
using MemoryIndexer.Sdk.Extensions;
using MemoryIndexer.Sdk.Intelligence.Caching;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace MemoryIndexer.Sdk.Tests;

/// <summary>
/// A forget that meets a write already under way. Promotions, summaries and merges read the text first, wait for a model, and
/// store afterwards; a forget that ran in between answered «gone» and the text was stored behind it.
/// </summary>
public class ForgetWhileWritingTests
{
    private const string Secret = "The vault code is 7741 and it is written on the blue card";
    private const string Other = "The meeting moved to Thursday afternoon in the large room";

    private readonly string _user = $"u-{Guid.NewGuid():N}";
    private readonly Gate _gate = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ServiceProvider Build(IRetentionPolicy? policy = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IEmbeddingService>(new HeldEmbedding(_gate));
        services.AddSingleton<IFactExtractor>(new HeldExtractor(_gate));
        if (policy is not null)
            services.AddSingleton(policy);
        services.AddMemoryIndexer(o =>
        {
            o.Embedding.Provider = EmbeddingProvider.Custom;
            o.Embedding.Dimensions = 8;
            o.WorkingMemory.EnableTopicChangeDetection = false;
        });
        return services.BuildServiceProvider();
    }

    private Task<MemoryUnit> Turn(ServiceProvider provider, string content, string source, string? @namespace = null,
        Scope scope = Scope.Session, Tier tier = Tier.Short) =>
        provider.GetRequiredService<IMemoryPrimitives>().EncodeAsync(new EncodeRequest
        {
            UserId = _user,
            SessionId = "s1",
            Namespace = @namespace,
            Content = content,
            SourceRef = source,
            Tier = tier,
            Scope = scope,
            Type = MemoryType.Episodic
        }, Ct);

    private Task Forget(ServiceProvider provider, string what)
    {
        var memory = provider.GetRequiredService<IMemoryService>();
        return what switch
        {
            "user" => memory.ForgetUserAsync(_user, Ct),
            "session" => memory.ForgetSessionAsync(_user, "s1", Ct),
            _ => memory.ForgetSourceAsync(_user, "m1", Ct)
        };
    }

    private async Task<IReadOnlyList<MemoryUnit>> Everything(ServiceProvider provider) =>
        await provider.GetRequiredService<IMemoryStore>().GetAllAsync(_user, new MemoryFilterOptions { IncludeDeleted = true }, Ct);

    [Theory]
    [InlineData("buffer", "user")]
    [InlineData("buffer", "session")]
    [InlineData("buffer", "source")]
    [InlineData("failing buffer", "user")]
    [InlineData("failing buffer", "source")]
    [InlineData("session summary", "user")]
    [InlineData("session summary", "source")]
    [InlineData("merge", "user")]
    [InlineData("summary", "source")]
    [InlineData("split", "source")]
    [InlineData("fact", "user")]
    [InlineData("fact", "source")]
    public async Task AWriteUnderWay_DoesNotStoreItAfterTheForget(string writing, string what)
    {
        using var provider = Build();
        var primitives = provider.GetRequiredService<IMemoryPrimitives>();
        var buffer = provider.GetRequiredService<IBuffer>();
        var working = provider.GetRequiredService<IShortTermMemory>();
        var orchestrator = provider.GetRequiredService<IShortTermMemoryOrchestrator>();

        Func<Task> write;
        if (writing.EndsWith("buffer", StringComparison.Ordinal))
        {
            await buffer.EnqueueAsync(Secret, _user, "s1", metadata: new() { [MemoryUnit.SourceRefKey] = "m1" }, cancellationToken: Ct);
            write = () => provider.GetRequiredService<ISensoryPromoter>().PromoteAsync(_user, PromotionTriggerType.IdleTimeout, Ct);
        }
        else if (writing == "fact")
        {
            write = () => provider.GetRequiredService<IFastTrackPromoter>().ProcessAsync(
                new FactExtractionContext { Content = Secret, UserId = _user, SessionId = "s1", SourceRef = "m1" }, Ct);
        }
        else
        {
            var tier = writing == "session summary" ? Tier.Short : Tier.Long;
            var long1 = writing == "split" ? string.Join(" ", Enumerable.Repeat(Secret + ".", 20)) : Secret;
            var a = await Turn(provider, long1, "m1", tier: tier);
            var b = await Turn(provider, Other, "m2", tier: tier);
            write = writing switch
            {
                "session summary" => () => orchestrator.ArchiveToSessionAsync(_user, WorkingPromotionTrigger.IdleTimeout, cancellationToken: Ct),
                "merge" => () => primitives.MergeAsync(new MergeRequest { UserId = _user, MemoryIds = [a.Id, b.Id] }, Ct),
                "split" => () => primitives.SplitAsync(new SplitRequest { UserId = _user, MemoryId = a.Id, MaxChunkSize = 100 }, Ct),
                _ => () => primitives.SummarizeAsync(new SummarizeRequest { UserId = _user, MemoryIds = [a.Id, b.Id] }, Ct)
            };
        }

        _gate.Close();
        var writer = Task.Run(write, Ct);
        await _gate.Reached.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        var forget = Forget(provider, what);
        await Task.WhenAny(forget, Task.Delay(200, Ct));
        _gate.Open(fail: writing == "failing buffer");
        if (writing == "failing buffer")
            await Assert.ThrowsAsync<InvalidOperationException>(() => writer);
        else
            await writer;
        await forget.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.DoesNotContain(await Everything(provider), m => m.Content.Contains("7741", StringComparison.Ordinal));
        Assert.DoesNotContain(await buffer.GetPendingAsync(_user, Ct), m => m.Content.Contains("7741", StringComparison.Ordinal));
        Assert.DoesNotContain(await working.GetAllAsync(Ct), m => m.UserId == _user && m.Content.Contains("7741", StringComparison.Ordinal));
        Assert.Empty(await provider.GetRequiredService<IArchiveStore>().GetAllAsync(_user, Ct));
    }

    [Fact]
    public async Task AWriteOfAnotherUser_DoesNotHoldTheForgetUp()
    {
        using var provider = Build();
        _gate.Close();
        var writer = Task.Run(() => provider.GetRequiredService<IFastTrackPromoter>().ProcessAsync(
            new FactExtractionContext { Content = Secret, UserId = _user + "-other", SessionId = "s1" }, Ct), Ct);
        await _gate.Reached.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        await Forget(provider, "source").WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.False(writer.IsCompleted);
        _gate.Open();
        await writer;
    }

    [Theory]
    [InlineData("merge")]
    [InlineData("summary")]
    [InlineData("split")]
    [InlineData("session summary")]
    [InlineData("contradiction")]
    public async Task WhatWasMadeInANamespace_IsInIt_AndGoesWithIt(string how)
    {
        using var provider = Build();
        var made = await Make(provider, how, "work", "work");

        Assert.All(made, m => Assert.Equal("work", m.Namespace));
        await provider.GetRequiredService<IMemoryService>().ForgetNamespaceAsync(_user, "work", Ct);

        Assert.Empty(await Everything(provider));
    }

    [Theory]
    [InlineData("merge")]
    [InlineData("summary")]
    [InlineData("session summary")]
    public async Task WhatWasMadeAcrossNamespaces_IsInNone_AndGoesWithEither(string how)
    {
        using var provider = Build();
        var made = await Make(provider, how, "work", "home");

        Assert.All(made, m => Assert.Null(m.Namespace));
        await provider.GetRequiredService<IMemoryService>().ForgetNamespaceAsync(_user, "work", Ct);

        Assert.Equal(Other, Assert.Single(await Everything(provider)).Content);
    }

    [Theory]
    [InlineData("merge")]
    [InlineData("summary")]
    [InlineData("split")]
    [InlineData("session summary")]
    public async Task WhatWasMadeFromUserMemories_StaysWhenTheSessionIsForgotten(string how)
    {
        using var provider = Build();
        var made = await Make(provider, how, null, null, Scope.User);

        await provider.GetRequiredService<IMemoryService>().ForgetSessionAsync(_user, "s1", Ct);

        var left = (await Everything(provider)).Select(m => m.Id).ToHashSet();
        Assert.All(made, m => Assert.Contains(m.Id, left));
    }

    [Theory]
    [InlineData("merge")]
    [InlineData("summary")]
    [InlineData("session summary")]
    [InlineData("contradiction")]
    public async Task WhatWasMadeFromTheSessionAndAUserMemory_GoesWithTheSession(string how)
    {
        using var provider = Build();
        await Make(provider, how, null, null, Scope.Session, Scope.User);

        await provider.GetRequiredService<IMemoryService>().ForgetSessionAsync(_user, "s1", Ct);

        Assert.DoesNotContain(await Everything(provider), m => m.Content.Contains("7741", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("user")]
    [InlineData("source")]
    public async Task ARetentionRunUnderWay_DoesNotStoreAFactAfterTheForget(string what)
    {
        using var policy = new HeldPolicy();
        using var provider = Build(policy);
        var archive = provider.GetRequiredService<IArchiveStore>();
        await archive.SetAsync(_user, new SemanticStoreEntry { Key = "vault", Value = Secret, SourceRefs = ["m1"] }, Ct);

        var run = Task.Run(() => provider.GetRequiredService<IRetentionPolicyService>().ApplyAsync(_user, cancellationToken: Ct), Ct);
        await policy.Reached.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        var forget = Forget(provider, what);
        await Task.WhenAny(forget, Task.Delay(200, Ct));
        policy.Open();
        Assert.Equal(1, (await run).ArchivedCount);
        await forget.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Empty(await archive.GetAllAsync(_user, Ct));
    }

    private async Task<List<MemoryUnit>> Make(ServiceProvider provider, string how, string? first, string? second,
        Scope scope = Scope.Session, Scope? secondScope = null)
    {
        var primitives = provider.GetRequiredService<IMemoryPrimitives>();
        var tier = how == "session summary" ? Tier.Short : Tier.Long;
        var a = await Turn(provider, string.Join(" ", Enumerable.Repeat(Secret + ".", how == "split" ? 20 : 1)), "m1", first, scope, tier);
        var b = await Turn(provider, Other, "m2", second, secondScope ?? scope, tier);
        switch (how)
        {
            case "merge":
                await primitives.MergeAsync(new MergeRequest { UserId = _user, MemoryIds = [a.Id, b.Id], DeleteSources = false }, Ct);
                break;
            case "summary":
                await primitives.SummarizeAsync(new SummarizeRequest { UserId = _user, MemoryIds = [a.Id, b.Id] }, Ct);
                break;
            case "split":
                await primitives.SplitAsync(new SplitRequest { UserId = _user, MemoryId = a.Id, MaxChunkSize = 100 }, Ct);
                break;
            case "contradiction":
                await provider.GetRequiredService<IMemorySelfCorrector>().ResolveContradictionAsync(
                    new MemoryContradiction { Memory1 = a, Memory2 = b }, ResolutionStrategy.Merge, Ct);
                break;
            default:
                await provider.GetRequiredService<IShortTermMemoryOrchestrator>()
                    .ArchiveToSessionAsync(_user, WorkingPromotionTrigger.IdleTimeout, cancellationToken: Ct);
                break;
        }

        var made = (await Everything(provider)).Where(m => m.Id != a.Id && m.Id != b.Id).ToList();
        Assert.NotEmpty(made);
        return made;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACachedRecall_DoesNotReturnWhatIsGone(bool forgotten)
    {
        using var provider = Build();
        var recall = provider.GetRequiredService<OptimizedRecallService>();
        var secret = await Turn(provider, Secret, "m1", tier: Tier.Long);
        Assert.Contains(await recall.RecallAsync(_user, "vault code", "long", 5, Ct), m => m.Id == secret.Id);

        if (forgotten)
            await Forget(provider, "source");
        else
            await provider.GetRequiredService<IMemoryStore>().DeleteAsync(_user, secret.Id, hardDelete: false, Ct);

        Assert.Empty(await recall.RecallAsync(_user, "vault code", "long", 5, Ct));
    }

    [Fact]
    public async Task TurnsThatStayBuffered_StillCountTowardTheirPromotion()
    {
        using var provider = Build();
        var buffer = provider.GetRequiredService<IBuffer>();
        await buffer.EnqueueAsync(Secret, _user, "s1", metadata: new() { [MemoryUnit.SourceRefKey] = "m1" }, cancellationToken: Ct);
        await buffer.EnqueueAsync(Other, _user, "s1", metadata: new() { [MemoryUnit.SourceRefKey] = "m2" }, cancellationToken: Ct);
        await buffer.EnqueueAsync(Other + " again", _user, "s1", metadata: new() { [MemoryUnit.SourceRefKey] = "m3" }, cancellationToken: Ct);

        await Forget(provider, "source");

        Assert.Equal((2, 2), (buffer.GetStats(_user).ItemCount, buffer.GetStats(_user).TurnCount));
    }

    /// <summary>Where a model call waits once <see cref="Close"/> was called, until <see cref="Open"/>.</summary>
    private sealed class Gate
    {
        private TaskCompletionSource? _reached;
        private TaskCompletionSource? _opened;

        public Task Reached => _reached!.Task;

        public void Close()
        {
            _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public void Open(bool fail = false)
        {
            if (fail)
                _opened!.SetException(new InvalidOperationException("The model is gone"));
            else
                _opened!.SetResult();
        }

        public Task PassAsync()
        {
            _reached?.TrySetResult();
            return _opened?.Task ?? Task.CompletedTask;
        }
    }

    /// <summary>Archives every entry, and holds the run between reading the entries and writing them.</summary>
    private sealed class HeldPolicy : IRetentionPolicy, IDisposable
    {
        private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim _opened = new();

        public Task Reached => _reached.Task;

        public void Open() => _opened.Set();

        public void Dispose() => _opened.Dispose();

        public RetentionRule GetRule(SemanticStoreCategory category) => new();

        public IReadOnlyDictionary<SemanticStoreCategory, RetentionRule> GetAllRules() =>
            new Dictionary<SemanticStoreCategory, RetentionRule>();

        public RetentionDecision Evaluate(SemanticStoreEntry entry, DateTime? referenceTime = null) =>
            new() { Entry = entry, ShouldRetain = false, Action = RetentionAction.Archive };

        public IReadOnlyList<RetentionDecision> EvaluateAll(IEnumerable<SemanticStoreEntry> entries, DateTime? referenceTime = null)
        {
            var decisions = entries.Select(e => Evaluate(e, referenceTime)).ToList();
            _reached.TrySetResult();
            _opened.Wait(TimeSpan.FromSeconds(10), Ct);
            return decisions;
        }
    }

    private sealed class HeldEmbedding(Gate gate) : IEmbeddingService
    {
        public int Dimensions => 8;

        public async Task<ReadOnlyMemory<float>> GenerateEmbeddingAsync(string text, CancellationToken cancellationToken = default)
        {
            await gate.PassAsync();
            var vector = new float[8];
            for (var i = 0; i < text.Length; i++)
                vector[i % 8] += text[i];
            return vector;
        }

        public async Task<IReadOnlyList<ReadOnlyMemory<float>>> GenerateBatchEmbeddingsAsync(
            IEnumerable<string> texts, CancellationToken cancellationToken = default)
        {
            var vectors = new List<ReadOnlyMemory<float>>();
            foreach (var text in texts)
                vectors.Add(await GenerateEmbeddingAsync(text, cancellationToken));
            return vectors;
        }
    }

    private sealed class HeldExtractor(Gate gate) : IFactExtractor
    {
        public async Task<FactExtractionResult> ExtractAsync(FactExtractionContext context, CancellationToken cancellationToken = default)
        {
            await gate.PassAsync();
            return new FactExtractionResult
            {
                Facts = [new UserFact { Content = context.Content, Confidence = 0.95f, PromotionPath = PromotionPath.FastTrack, Object = context.Content }]
            };
        }

        public Task<FactValidationResult> ValidateAsync(
            UserFact fact, IReadOnlyList<MemoryUnit> existingFacts, CancellationToken cancellationToken = default) =>
            Task.FromResult(new FactValidationResult { IsValid = true });
    }
}
