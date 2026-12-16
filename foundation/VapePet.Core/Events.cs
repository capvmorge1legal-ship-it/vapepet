using System.Runtime.CompilerServices;

namespace VapePet.Core;

public sealed record EventEnvelope(long EventId, long TimeMs, EventKind Kind, int Priority,
    long CorrelationId, long? CausationId, EventSource Source, string Payload = "", int ChainDepth = 0);

public sealed record EventQueueSnapshot(int Count, long Accepted, long Rejected, long Duplicates, long Processed,
    int JournalCount, int MaxObservedDepth, IReadOnlyList<EventEnvelope> Journal, IReadOnlyList<string> Errors);

public sealed class EventBus
{
    private readonly PriorityQueue<EventEnvelope, (int Priority, long EventId)> queue = new();
    private readonly Dictionary<EventKind, List<Func<EventEnvelope, CancellationToken, bool>>> handlers = new();
    private readonly HashSet<long> seen = new();
    private readonly Queue<long> seenOrder = new();
    private readonly Queue<EventEnvelope> journal = new();
    private readonly Queue<string> errors = new();
    private long accepted, rejected, duplicates, processed;
    private int maxDepth, deferredCount;

    private readonly Predicate<EventEnvelope>? canPublish;
    public EventBus(Predicate<EventEnvelope>? canPublish=null)=>this.canPublish=canPublish;

    public int Count => queue.Count + deferredCount;
    public bool HasSeen(long eventId) => seen.Contains(eventId);
    public void Subscribe(EventKind kind, Func<EventEnvelope, CancellationToken, bool> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        if (!handlers.TryGetValue(kind, out var list)) handlers[kind] = list = [];
        list.Add(handler);
    }

    public EventEnvelope Create(long id, long time, EventKind kind, int priority, long correlation,
        EventSource source, string payload = "", EventEnvelope? parent = null) =>
        new(id, time, kind, Math.Clamp(priority, 0, 100), correlation, parent?.EventId, source, payload,
            parent is null ? 0 : parent.ChainDepth + 1);

    public bool Publish(EventEnvelope item)
    {
        if (canPublish?.Invoke(item) == false || item.EventId <= 0 || item.TimeMs < 0 || item.CorrelationId < 0 || item.ChainDepth > FoundationBudgets.EventChainDepth)
        {
            rejected++; return false;
        }
        if (seen.Contains(item.EventId)) { duplicates++; return false; }
        if (Count >= FoundationBudgets.EventQueueCapacity)
        {
            rejected++; return false;
        }
        seen.Add(item.EventId);
        seenOrder.Enqueue(item.EventId);
        if (seenOrder.Count > FoundationBudgets.EventDedupCapacity)
            seen.Remove(seenOrder.Dequeue());
        queue.Enqueue(item, (-item.Priority, item.EventId)); accepted++;
        maxDepth = Math.Max(maxDepth, item.ChainDepth);
        return true;
    }

    public int Dispatch(int maximum, CancellationToken cancellationToken = default) =>
        Dispatch(maximum, cancellationToken, null);

    // Events committed by the simulation must run before it exposes a checkpoint.
    // Preserve normal priority until the remaining dispatch slots are all reserved.
    public int Dispatch(int maximum, CancellationToken cancellationToken, HashSet<long>? committed)
    {
        int handled = 0;
        int budget = Math.Min(maximum, FoundationBudgets.EventsPerTick);
        List<EventEnvelope>? deferred = null;
        while (handled < budget && queue.Count > 0 && !cancellationToken.IsCancellationRequested)
        {
            EventEnvelope item = queue.Dequeue();
            bool required = committed?.Remove(item.EventId) == true;
            if (!required && committed?.Count == budget - handled)
            {
                (deferred ??= []).Add(item);
                deferredCount++;
                continue;
            }
            journal.Enqueue(item);
            if (journal.Count > FoundationBudgets.EventJournalCapacity) journal.Dequeue();
            processed++; handled++;
            if (!handlers.TryGetValue(item.Kind, out var list)) continue;
            foreach (var handler in list.ToArray())
            {
                try
                {
                    if (!handler(item, cancellationToken)) AddError($"{item.Kind}:{item.EventId}: handler rejected event");
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
                catch (Exception ex) { AddError($"{item.Kind}:{item.EventId}: {ex.GetType().Name}: {ex.Message}"); }
            }
        }
        if (deferred is not null)
            foreach (var item in deferred)
            {
                queue.Enqueue(item, (-item.Priority, item.EventId));
                deferredCount--;
            }
        return handled;
    }

    private void AddError(string error)
    {
        errors.Enqueue(error);
        if (errors.Count > 64) errors.Dequeue();
    }

    public EventQueueSnapshot Snapshot() => new(Count, accepted, rejected, duplicates, processed,
        journal.Count, maxDepth, journal.ToArray(), errors.ToArray());
}

public static class StableHash
{
    public static string OfState<T>(T value) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(value))).ToLowerInvariant();
    public static string OfText(string value) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
}
