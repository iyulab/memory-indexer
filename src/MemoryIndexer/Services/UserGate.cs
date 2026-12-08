namespace MemoryIndexer.Services;

/// <summary>
/// Lets one operation at a time work on a user's memories. An operation that reads text, waits for a model and stores afterwards
/// would otherwise store it behind a forget that ran in between. Not reentrant: an operation that holds a gate calls nothing that
/// enters the same one. One process only.
/// </summary>
internal sealed class UserGate
{
    /// <summary>Held while text already remembered is written somewhere else - a promotion, summary, merge, extracted fact - and by every forget.</summary>
    public static UserGate Memories { get; } = new();

    /// <summary>Held while a profile entry is read, changed and written back. Short, and entered inside <see cref="Memories"/>, never around it.</summary>
    public static UserGate Profile { get; } = new();

    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    public async Task<IDisposable> EnterAsync(string userId, CancellationToken cancellationToken)
    {
        Entry? entry;
        lock (_entries)
        {
            if (!_entries.TryGetValue(userId, out entry))
            {
                _entries[userId] = entry = new Entry(this, userId);
            }

            entry.Users++;
        }

        try
        {
            await entry.Semaphore.WaitAsync(cancellationToken);
        }
        catch
        {
            Leave(entry);
            throw;
        }

        return new Pass(entry);
    }

    private void Leave(Entry entry)
    {
        lock (_entries)
        {
            if (--entry.Users == 0)
            {
                _entries.Remove(entry.UserId);
                entry.Semaphore.Dispose();
            }
        }
    }

    private sealed class Entry(UserGate gate, string userId)
    {
        public UserGate Gate { get; } = gate;
        public string UserId { get; } = userId;
        public SemaphoreSlim Semaphore { get; } = new(1, 1);
        public int Users { get; set; }
    }

    private sealed class Pass(Entry entry) : IDisposable
    {
        private int _left;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _left, 1) == 0)
            {
                entry.Semaphore.Release();
                entry.Gate.Leave(entry);
            }
        }
    }
}
