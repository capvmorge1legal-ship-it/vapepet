using VapePet.Core;

namespace VapePet.Simulation;

public enum NotificationPriority { Low, Normal, High, Critical }
public enum NotificationStatus { Delivered, Deferred, SuppressedDuplicate, RateLimited, Read, Deleted, Rejected }
public sealed class NotificationEntry
{
    public string Id { get; set; } = "";
    public string Category { get; set; } = "system";
    public string TitleKey { get; set; } = "";
    public string BodyKey { get; set; } = "";
    public NotificationPriority Priority { get; set; } = NotificationPriority.Normal;
    public long CreatedAtMs { get; set; }
    public long UpdatedAtMs { get; set; }
    public int Count { get; set; } = 1;
    public bool Read { get; set; }
    public string DedupKey => Category + "|" + TitleKey + "|" + BodyKey;
}
public sealed record NotificationRecord(long TimeMs, string NotificationId, NotificationStatus Status, string Reason);
public sealed record NotificationDecision(bool Accepted, NotificationStatus Status, string NotificationId, string Reason);

public sealed class NotificationCenter
{
    private readonly List<NotificationEntry> active = [];
    private readonly List<NotificationEntry> deferred = [];
    private readonly Queue<NotificationRecord> history = [];
    private readonly Dictionary<string, long> categoryDelivery = new(StringComparer.Ordinal);
    private long ids;
    public int Capacity { get; set; } = 256;
    public int DeferredCapacity { get; set; } = 128;
    public int HistoryCapacity { get; set; } = 1024;
    public int MinimumIntervalMs { get; set; } = 1000;
    public int DuplicateWindowMs { get; set; } = 30000;
    public bool DoNotDisturb { get; set; }
    public int QuietStartHour { get; set; } = 23;
    public int QuietEndHour { get; set; } = 7;
    public IReadOnlyList<NotificationEntry> Active => active;
    public IReadOnlyList<NotificationEntry> Deferred => deferred;
    public IReadOnlyList<NotificationRecord> History => history.ToArray();
    public IReadOnlyList<string> DisplayLines() => active.OrderByDescending(x => x.Priority).ThenBy(x => x.CreatedAtMs)
        .Select(x => x.Category + " · " + x.TitleKey + (x.Count > 1 ? " ×" + x.Count : "")).ToArray();
    public IReadOnlyDictionary<string, IReadOnlyList<NotificationEntry>> Groups() => active.GroupBy(x => x.Category, StringComparer.Ordinal)
        .OrderBy(x => x.Key, StringComparer.Ordinal).ToDictionary(x => x.Key, x => (IReadOnlyList<NotificationEntry>)x.ToArray(), StringComparer.Ordinal);

    public NotificationDecision Publish(string category, string titleKey, string bodyKey, NotificationPriority priority, long nowMs)
    {
        if (category.Length is 0 or > 60 || titleKey.Length is 0 or > 200 || bodyKey.Length > 2000 || nowMs < 0) return new(false, NotificationStatus.Rejected, "", "Invalid notification");
        string dedup = category + "|" + titleKey + "|" + bodyKey;
        var duplicate = active.FirstOrDefault(x => x.DedupKey == dedup && nowMs - x.UpdatedAtMs <= DuplicateWindowMs);
        if (duplicate is not null)
        {
            duplicate.Count = Math.Min(999, duplicate.Count + 1); duplicate.UpdatedAtMs = nowMs; Record(nowMs, duplicate.Id, NotificationStatus.SuppressedDuplicate, "Merged into active notification");
            return new(true, NotificationStatus.SuppressedDuplicate, duplicate.Id, "Duplicate merged");
        }
        if (IsQuiet(nowMs) || DoNotDisturb)
        {
            var existing = deferred.FirstOrDefault(x => x.DedupKey == dedup);
            if (existing is not null) { existing.Count = Math.Min(999, existing.Count + 1); existing.UpdatedAtMs = nowMs; return new(true, NotificationStatus.Deferred, existing.Id, "Deferred duplicate"); }
            var item = Create(category, titleKey, bodyKey, priority, nowMs); deferred.Add(item); Trim(deferred, DeferredCapacity);
            Record(nowMs, item.Id, NotificationStatus.Deferred, DoNotDisturb ? "DND" : "Quiet hours"); return new(true, NotificationStatus.Deferred, item.Id, "Deferred");
        }
        if (categoryDelivery.TryGetValue(category, out long last) && nowMs - last < MinimumIntervalMs && priority != NotificationPriority.Critical)
        {
            var item = Create(category, titleKey, bodyKey, priority, nowMs); deferred.Add(item); Trim(deferred, DeferredCapacity);
            Record(nowMs, item.Id, NotificationStatus.RateLimited, "Category rate limit"); return new(true, NotificationStatus.RateLimited, item.Id, "Deferred by rate limit");
        }
        return Deliver(Create(category, titleKey, bodyKey, priority, nowMs), nowMs);
    }
    public int Tick(long nowMs)
    {
        int delivered = 0; if (DoNotDisturb || IsQuiet(nowMs)) return delivered;
        foreach (var item in deferred.OrderByDescending(x => x.Priority).ThenBy(x => x.CreatedAtMs).ToArray())
        {
            if (categoryDelivery.TryGetValue(item.Category, out long last) && nowMs - last < MinimumIntervalMs && item.Priority != NotificationPriority.Critical) continue;
            deferred.Remove(item); Deliver(item, nowMs); delivered++; if (delivered >= 16) break;
        }
        return delivered;
    }
    public OperationResult MarkRead(string id)
    { var item = active.FirstOrDefault(x => x.Id == id); if (item is null) return OperationResult.Fail("Notification not found"); item.Read = true; Record(item.UpdatedAtMs, id, NotificationStatus.Read, "Explicit read"); return OperationResult.Ok(); }
    public OperationResult Delete(string id)
    { var item = active.FirstOrDefault(x => x.Id == id); if (item is null) return OperationResult.Fail("Notification not found"); active.Remove(item); Record(item.UpdatedAtMs, id, NotificationStatus.Deleted, "Explicit delete"); return OperationResult.Ok(); }
    public NotificationDecision PublishRoutine(RoutineEvent routine, long nowMs) => routine.Status is "Fired" or "Postponed"
        ? Publish("routine", "notification.routine", routine.Action, NotificationPriority.Normal, nowMs)
        : new(false, NotificationStatus.Rejected, routine.EntryId, "Routine did not fire");
    public NotificationDecision PublishReminder(CompanionEvent reminder, long nowMs) => reminder.Kind is EventKind.ReminderRequested or EventKind.TimerCompleted
        ? Publish("companion", "notification.reminder", reminder.Payload, NotificationPriority.High, nowMs)
        : new(false, NotificationStatus.Rejected, "", "Not a reminder");
    public NotificationDecision Observe(EventEnvelope envelope)
    {
        if (envelope.Kind == EventKind.ReminderRequested) return Publish("companion", "notification.reminder", envelope.Payload, NotificationPriority.High, envelope.TimeMs);
        if (envelope.Kind == EventKind.Diagnostic) return Publish("diagnostics", "notification.diagnostic", envelope.Payload, NotificationPriority.Low, envelope.TimeMs);
        return new(false, NotificationStatus.Rejected, envelope.EventId.ToString(), "Event is not user notification");
    }
    private NotificationDecision Deliver(NotificationEntry item, long nowMs)
    {
        var duplicate = active.FirstOrDefault(x => x.DedupKey == item.DedupKey);
        if (duplicate is not null) { duplicate.Count += item.Count; duplicate.UpdatedAtMs = nowMs; return new(true, NotificationStatus.SuppressedDuplicate, duplicate.Id, "Merged before delivery"); }
        active.Add(item); Trim(active, Math.Clamp(Capacity, 16, 1024)); categoryDelivery[item.Category] = nowMs; Record(nowMs, item.Id, NotificationStatus.Delivered, "Delivered offline"); return new(true, NotificationStatus.Delivered, item.Id, "Delivered offline");
    }
    private NotificationEntry Create(string category, string title, string body, NotificationPriority priority, long now) => new()
    { Id = "notification-" + ++ids, Category = category, TitleKey = title, BodyKey = body, Priority = priority, CreatedAtMs = now, UpdatedAtMs = now };
    private bool IsQuiet(long nowMs)
    {
        int hour = (int)(DateTimeOffset.FromUnixTimeMilliseconds(nowMs).Hour); if (QuietStartHour == QuietEndHour) return false;
        return QuietStartHour < QuietEndHour ? hour >= QuietStartHour && hour < QuietEndHour : hour >= QuietStartHour || hour < QuietEndHour;
    }
    private void Record(long time, string id, NotificationStatus status, string reason)
    { history.Enqueue(new(time, id, status, reason)); while (history.Count > Math.Clamp(HistoryCapacity, 32, 4096)) history.Dequeue(); }
    private static void Trim(List<NotificationEntry> items, int capacity) { while (items.Count > capacity) items.RemoveAt(0); }
}
