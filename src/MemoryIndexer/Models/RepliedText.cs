namespace MemoryIndexer.Models;

/// <summary>
/// What a remembered turn answers, and how the two are kept as one text.
/// </summary>
internal static class RepliedText
{
    // A question is a sentence or two. An assistant's whole answer kept with every reply would outweigh the reply when
    // the memory is searched.
    private const int MaxLength = 300;

    private static readonly char[] QuestionMarks = ['?', '\uFF1F', '\u061F'];
    private static readonly char[] SentenceEnds = ['.', '!', '?', '\n', '\u3002', '\uFF01', '\uFF1F', '\u061F'];

    /// <summary>
    /// The part of <paramref name="inReplyTo"/> that is kept: all of it when it is short, otherwise its last question, or its
    /// last sentences when it asks nothing. <see langword="null"/> when there is nothing to keep.
    /// </summary>
    public static string? Shorten(string? inReplyTo)
    {
        var text = inReplyTo?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (text.Length <= MaxLength)
        {
            return text;
        }

        var end = text.LastIndexOfAny(QuestionMarks);
        if (end < 0)
        {
            end = text.Length - 1;
        }

        // Back to the sentence start that still fits, one sentence at a time.
        var floor = Math.Max(0, end + 1 - MaxLength);
        var start = -1;
        for (var i = end; i > 0;)
        {
            i = text.LastIndexOfAny(SentenceEnds, i - 1);
            if (i + 1 < floor)
            {
                break;
            }

            start = i + 1;
            if (i < 0 || QuestionMarks.Contains(text[end]))
            {
                break;
            }
        }

        if (start < 0)
        {
            // One sentence longer than the limit: from a word, or from anywhere in a script without spaces.
            var space = text.IndexOf(' ', floor, end - floor);
            start = space >= 0 ? space + 1 : floor;
            if (char.IsLowSurrogate(text[start]))
            {
                start++;
            }
        }

        return text[start..(end + 1)].Trim();
    }

    /// <summary>Whether the text asks something: it ends with a question mark or with a Korean, Japanese or Chinese question ending.</summary>
    public static bool IsQuestion(string? text)
    {
        var end = text?.TrimEnd(' ', '\n', '\r', '\t', '"', '\'', ')', '.', '\u201D', '\u2019', '\u3002', '\u300D');
        return !string.IsNullOrEmpty(end)
            && (QuestionMarks.Contains(end[^1])
                || end[^1] is '\uAE4C'  // ~까
                || end.EndsWith("\uB098\uC694", StringComparison.Ordinal)  // ~나요
                || end.EndsWith("\uAC00\uC694", StringComparison.Ordinal)  // ~가요
                || end.EndsWith("\u3067\u3059\u304B", StringComparison.Ordinal)  // ~ですか
                || end.EndsWith("\u307E\u3059\u304B", StringComparison.Ordinal)  // ~ますか
                || end[^1] is '\u5417');  // ~吗
    }

    /// <summary>The reply and what it answers as one text.</summary>
    public static string Join(string reply, string? inReplyTo) =>
        inReplyTo is null ? reply : $"{reply.TrimEnd()} (in reply to: {inReplyTo})";
}
