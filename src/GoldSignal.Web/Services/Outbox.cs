namespace GoldSignal.Web.Services;

/// <summary>
/// Phase 154: messages that could not be sent because the internet dropped (TP/SL updates, price alerts).
/// They are tried again on every run of the bot (about every 15 minutes) until they arrive or are too old.
/// Kept in memory only: after a restart the old ones are not worth sending anyway.
/// </summary>
public sealed class Outbox
{
    public sealed record Item(long ChatId, string Text, string? Markup, DateTime UntilUtc);

    private readonly List<Item> _items = [];
    private readonly Lock _lock = new();

    public int Count { get { lock (_lock) return _items.Count; } }

    public void Add(long chatId, string text, string? markup, DateTime untilUtc)
    {
        lock (_lock)
        {
            _items.Add(new Item(chatId, text, markup, untilUtc));
            while (_items.Count > 500) _items.RemoveAt(0); // never grows without end
        }
    }

    /// <summary>Takes out everything still worth sending; the too-old ones are dropped and counted.</summary>
    public (List<Item> Due, int Dropped) Take(DateTime nowUtc)
    {
        lock (_lock)
        {
            var due = _items.Where(i => i.UntilUtc > nowUtc).ToList();
            var dropped = _items.Count - due.Count;
            _items.Clear();
            return (due, dropped);
        }
    }
}
