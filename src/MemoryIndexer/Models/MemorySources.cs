using System.Text.Json;
using System.Text.Json.Serialization;

namespace MemoryIndexer.Models;

/// <summary>
/// Reads and writes the metadata that says where a memory's text came from. The rule every writer keeps: a memory names each
/// source whose text went into its own, so forgetting a source finds it even after the memories it was made from are gone.
/// </summary>
internal static class MemorySources
{
    /// <summary>The metadata that names the memories a memory was made from, as comma-separated ids.</summary>
    private static readonly string[] LineageKeys = ["summary_of", "merged_from", "source_ids", "split_source"];

    /// <summary>The sources metadata names: <see cref="MemoryUnit.SourceRefKey"/>, then <see cref="MemoryUnit.SourceRefsKey"/>.</summary>
    public static IReadOnlyList<string> Read(IReadOnlyDictionary<string, string>? metadata)
    {
        if (metadata is null)
        {
            return [];
        }

        var refs = new List<string>();
        if (metadata.TryGetValue(MemoryUnit.SourceRefKey, out var own) && !string.IsNullOrEmpty(own))
        {
            refs.Add(own);
        }

        if (metadata.TryGetValue(MemoryUnit.SourceRefsKey, out var json) && !string.IsNullOrEmpty(json))
        {
            foreach (var source in Parse(json))
            {
                if (!string.IsNullOrEmpty(source) && !refs.Contains(source, StringComparer.Ordinal))
                {
                    refs.Add(source);
                }
            }
        }

        return refs;
    }

    /// <summary>The distinct sources of several memories, in order.</summary>
    public static IReadOnlyList<string> Of(IEnumerable<MemoryUnit> memories) =>
        [.. memories.SelectMany(m => m.SourceRefs).Distinct(StringComparer.Ordinal)];

    /// <summary>Makes metadata name these sources too.</summary>
    public static void Add(Dictionary<string, string> metadata, IEnumerable<string> refs)
    {
        var known = Read(metadata);
        var union = known.Concat(refs.Where(r => !string.IsNullOrEmpty(r))).Distinct(StringComparer.Ordinal).ToList();
        if (union.Count == known.Count)
        {
            return;
        }

        // The caller's own id stays where it is
        if (metadata.TryGetValue(MemoryUnit.SourceRefKey, out var own))
        {
            union.Remove(own);
        }

        metadata[MemoryUnit.SourceRefsKey] = JsonSerializer.Serialize(union, SourceRefsJsonContext.Default.ListString);
    }

    /// <summary>
    /// For a memory whose text was replaced: it names the sources of the new text and no longer those, or the memories, the
    /// old text came from.
    /// </summary>
    public static void Replace(MemoryUnit memory, IReadOnlyDictionary<string, string>? newMetadata)
    {
        var metadata = memory.Metadata ??= [];
        foreach (var key in LineageKeys.Append(MemoryUnit.SourceRefKey).Append(MemoryUnit.SourceRefsKey))
        {
            if (newMetadata?.TryGetValue(key, out var value) == true)
            {
                metadata[key] = value;
            }
            else
            {
                metadata.Remove(key);
            }
        }
    }

    /// <summary>The ids of every memory this one was made from, whichever operation made it.</summary>
    public static IEnumerable<Guid> Lineage(MemoryUnit memory)
    {
        foreach (var key in LineageKeys)
        {
            if (memory.Metadata?.TryGetValue(key, out var ids) != true || string.IsNullOrWhiteSpace(ids))
            {
                continue;
            }

            foreach (var id in ids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (Guid.TryParse(id, out var guid))
                {
                    yield return guid;
                }
            }
        }
    }

    /// <summary>The memories <paramref name="match"/> picks and, through any number of steps, those made from them.</summary>
    public static IReadOnlyList<MemoryUnit> WithDerived(IReadOnlyList<MemoryUnit> all, Func<MemoryUnit, bool> match)
    {
        var found = all.Where(match).ToList();
        var ids = found.Select(m => m.Id).ToHashSet();
        bool grew;
        do
        {
            grew = false;
            foreach (var memory in all)
            {
                if (!ids.Contains(memory.Id) && Lineage(memory).Any(ids.Contains))
                {
                    ids.Add(memory.Id);
                    found.Add(memory);
                    grew = true;
                }
            }
        }
        while (grew);

        return found;
    }

    /// <summary>The namespace all of these memories are in, or none when they differ.</summary>
    public static string? SharedNamespace(IReadOnlyList<MemoryUnit> memories) =>
        memories.All(m => m.Namespace == memories[0].Namespace) ? memories[0].Namespace : null;

    private static List<string> Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize(json, SourceRefsJsonContext.Default.ListString) ?? [];
        }
        catch (JsonException)
        {
            // Not a list: written by the application itself, as one id
            return [json];
        }
    }
}

/// <summary>Source-generated JSON for <see cref="MemoryUnit.SourceRefsKey"/>.</summary>
[JsonSerializable(typeof(List<string>))]
internal sealed partial class SourceRefsJsonContext : JsonSerializerContext;
