using MemoryIndexer.Configuration;
using MemoryIndexer.Interfaces;
using MemoryIndexer.Models;
using MemoryIndexer.Sdk.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace MemoryIndexer.Sdk.Tests;

/// <summary>
/// A short answer is kept with the question it answers, through the registered classifier, primitives and store.
/// </summary>
public class InReplyToTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ServiceProvider Build()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMemoryIndexer(o =>
        {
            o.Embedding.Provider = EmbeddingProvider.Mock;
            o.Embedding.Dimensions = 64;
        });
        return services.BuildServiceProvider();
    }

    private static async Task<MemoryUnit?> RememberAsync(string content, string? inReplyTo)
    {
        using var provider = Build();
        return await provider.GetRequiredService<IMemoryService>()
            .RememberAsync("u", "s", content, inReplyTo: inReplyTo, cancellationToken: Ct);
    }

    [Theory]
    [InlineData("No.", "Do you have any allergies to any medication?")]
    [InlineData("yeah", "And you smoke? (At all?)")]
    [InlineData("네", "약 알레르기가 있으신가요")]
    [InlineData("아니요.", "지금 드시는 약이 있습니까.")]
    [InlineData("はい", "薬を飲んでいますか。")]
    public async Task AnAnswerToAQuestion_IsKeptWithTheQuestion(string answer, string question)
    {
        var memory = await RememberAsync(answer, question);

        Assert.Equal($"{answer} (in reply to: {question})", memory?.Content);
    }

    [Theory]
    [InlineData("No.", null)]
    [InlineData("No.", "  ")]
    [InlineData("아니요", null)]
    [InlineData("ok, thanks", "Take one tablet a day.")]
    public async Task SmallTalkThatAnswersNothing_IsStillDropped(string content, string? inReplyTo)
    {
        Assert.Null(await RememberAsync(content, inReplyTo));
    }

    [Fact]
    public async Task OfALongMessage_OnlyTheLastQuestionIsKept()
    {
        var message = string.Concat(Enumerable.Repeat("Here is some advice. Is it clear? ", 20)) + "Do you smoke? Tell me any time.";

        var memory = await RememberAsync("No.", message);

        Assert.Equal("No. (in reply to: Do you smoke?)", memory?.Content);
    }

    [Theory]
    [InlineData("word ")]
    [InlineData("단어")]
    [InlineData("\U0001F600")]
    [InlineData("One sentence. ")]
    public async Task ALongMessageWithoutAQuestion_IsCutToItsEnd(string unit)
    {
        var memory = await RememberAsync("My plate is 12-3456.", string.Concat(Enumerable.Repeat(unit, 400)));

        const string start = "My plate is 12-3456. (in reply to: ";
        Assert.StartsWith(start, memory!.Content, StringComparison.Ordinal);
        var kept = memory.Content[start.Length..^1];
        Assert.InRange(kept.Length, 200, 300);
        Assert.StartsWith(unit.Trim(), kept, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheSameAnswerToTwoQuestions_IsTwoMemories()
    {
        using var provider = Build();
        var memory = provider.GetRequiredService<IMemoryService>();

        var first = await memory.RememberAsync("u", "s", "No.", inReplyTo: "Do you have any allergies?", cancellationToken: Ct);
        var second = await memory.RememberAsync("u", "s", "No.", inReplyTo: "Any chest pain when you climb stairs?", cancellationToken: Ct);

        Assert.NotEqual(first!.Id, second!.Id);
    }
}
