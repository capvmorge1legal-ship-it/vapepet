using VapePet.Core;

namespace VapePet.Simulation;

public enum RoutineKind { Daily,Weekly,Once }
public sealed class RoutineEntry
{
    public string Id { get;set;}="";public RoutineKind Kind { get;set;}public long LocalTimeTicks { get;set;}
    public DayOfWeek Weekday { get;set;}public DateTime OnceDate { get;set;}public string Action { get;set;}="";
    public bool Enabled { get;set;}=true;public long LastScheduledUtcTicks { get;set;}public long PostponedUntilUtcTicks { get;set;}
}
public sealed record RoutineDocument(int Version,string TimeZoneId,List<RoutineEntry> Entries);
public sealed record RoutineEvent(string EntryId,string Action,DateTimeOffset ScheduledUtc,DateTimeOffset ActualUtc,string Status);
public sealed class RoutineEngine
{
    private readonly IClock clock;
    private readonly List<RoutineEntry> entries=[];
    private long lastNotificationTicks;
    public RoutineEngine(IClock clock,TimeZoneInfo timeZone){this.clock=clock;TimeZone=timeZone;}
    public TimeZoneInfo TimeZone { get; private set; }
    public int QuietStartHour { get;set;}=23;public int QuietEndHour { get;set;}=7;
    public int CatchupMinutes { get;set;}=15;public int MinimumReminderIntervalSeconds { get;set;}=60;
    public IReadOnlyList<RoutineEntry> Entries=>entries;
    public OperationResult Add(RoutineEntry entry)
    {
        if(string.IsNullOrWhiteSpace(entry.Id)||entry.Id.Length>80||entries.Count>=64||entries.Any(x=>x.Id==entry.Id)||
            entry.LocalTimeTicks<0||entry.LocalTimeTicks>=TimeSpan.TicksPerDay||string.IsNullOrWhiteSpace(entry.Action))return OperationResult.Fail("Invalid routine or duplicate ID");
        entries.Add(entry);return OperationResult.Ok();
    }
    public OperationResult Remove(string id)=>entries.RemoveAll(x=>x.Id==id)==1?OperationResult.Ok():OperationResult.Fail("Routine not found");
    public void ChangeTimeZone(TimeZoneInfo value)=>TimeZone=value??throw new ArgumentNullException(nameof(value));
    public IReadOnlyList<RoutineEvent> Tick()
    {
        var now=DateTimeOffset.FromUnixTimeMilliseconds(clock.NowMs);var output=new List<RoutineEvent>();
        foreach(var entry in entries.Where(x=>x.Enabled).OrderBy(x=>x.Id,StringComparer.Ordinal))
        {
            if(output.Count>=8)break;
            if(entry.PostponedUntilUtcTicks>0)
            {
                var postponed=new DateTimeOffset(entry.PostponedUntilUtcTicks,TimeSpan.Zero);
                if(postponed<=now&&CanNotify(now))
                {entry.PostponedUntilUtcTicks=0;Fire(entry,entry.Action,postponed,now,"Postponed",output);}continue;
            }
            var occurrence=LatestOccurrence(entry,now);if(occurrence is null)continue;var scheduled=occurrence.Value;
            if(scheduled.Ticks<=entry.LastScheduledUtcTicks)continue;
            if((now-scheduled).TotalMinutes>CatchupMinutes){entry.LastScheduledUtcTicks=scheduled.Ticks;continue;}
            if(!CanNotify(now))continue;
            if(IsQuiet(TimeZoneInfo.ConvertTime(now,TimeZone)))
            {entry.LastScheduledUtcTicks=scheduled.Ticks;output.Add(new(entry.Id,entry.Action,scheduled,now,"SkippedQuiet"));continue;}
            entry.LastScheduledUtcTicks=scheduled.Ticks;Fire(entry,entry.Action,scheduled,now,"Fired",output);
        }
        return output;
    }
    public OperationResult Skip(string id,DateTimeOffset scheduledUtc)
    {
        var entry=entries.FirstOrDefault(x=>x.Id==id);if(entry is null)return OperationResult.Fail("Routine not found");
        entry.LastScheduledUtcTicks=Math.Max(entry.LastScheduledUtcTicks,scheduledUtc.UtcTicks);entry.PostponedUntilUtcTicks=0;return OperationResult.Ok();
    }
    public OperationResult Postpone(string id,DateTimeOffset scheduledUtc,int minutes)
    {
        if(minutes<1||minutes>1440)return OperationResult.Fail("Postpone interval invalid");var entry=entries.FirstOrDefault(x=>x.Id==id);if(entry is null)return OperationResult.Fail("Routine not found");
        entry.LastScheduledUtcTicks=Math.Max(entry.LastScheduledUtcTicks,scheduledUtc.UtcTicks);
        entry.PostponedUntilUtcTicks=scheduledUtc.AddMinutes(minutes).UtcTicks;return OperationResult.Ok();
    }
    public RoutineDocument Capture()=>new(1,TimeZone.Id,entries.Select(Clone).ToList());
    public OperationResult Restore(RoutineDocument document)
    {
        if(document.Version!=1||document.Entries.Count>64||document.Entries.Any(x=>string.IsNullOrWhiteSpace(x.Id)||x.LocalTimeTicks<0||x.LocalTimeTicks>=TimeSpan.TicksPerDay))return OperationResult.Fail("Invalid routine document");
        try{TimeZone=TimeZoneInfo.FindSystemTimeZoneById(document.TimeZoneId);}catch(Exception ex)when(ex is TimeZoneNotFoundException or InvalidTimeZoneException){return OperationResult.Fail("Unknown routine time zone");}
        entries.Clear();foreach(var entry in document.Entries)entries.Add(Clone(entry));lastNotificationTicks=0;return OperationResult.Ok();
    }
    private DateTimeOffset? LatestOccurrence(RoutineEntry entry,DateTimeOffset nowUtc)
    {
        var local=TimeZoneInfo.ConvertTime(nowUtc,TimeZone);DateTime localDate=local.Date;
        DateTimeOffset? best=null;
        for(int days=-7;days<=0;days++)
        {
            var date=localDate.AddDays(days);if(entry.Kind==RoutineKind.Weekly&&date.DayOfWeek!=entry.Weekday)continue;
            if(entry.Kind==RoutineKind.Once&&date!=entry.OnceDate.Date)continue;
            var candidate=ToUtc(date.AddTicks(entry.LocalTimeTicks));if(candidate<=nowUtc&&(best is null||candidate>best))best=candidate;
        }
        return best;
    }
    private DateTimeOffset ToUtc(DateTime local)
    {
        local=DateTime.SpecifyKind(local,DateTimeKind.Unspecified);
        if(TimeZone.IsInvalidTime(local))local=local.AddHours(1);
        TimeSpan offset=TimeZone.IsAmbiguousTime(local)?TimeZone.GetAmbiguousTimeOffsets(local).Max():TimeZone.GetUtcOffset(local);
        return new DateTimeOffset(local,offset).ToUniversalTime();
    }
    private bool IsQuiet(DateTimeOffset local)
    {
        if(QuietStartHour==QuietEndHour)return false;int hour=local.Hour;
        return QuietStartHour>QuietEndHour?hour>=QuietStartHour||hour<QuietEndHour:hour>=QuietStartHour&&hour<QuietEndHour;
    }
    private bool CanNotify(DateTimeOffset now)=>lastNotificationTicks==0||now.Ticks-lastNotificationTicks>=MinimumReminderIntervalSeconds*TimeSpan.TicksPerSecond;
    private void Fire(RoutineEntry entry,string action,DateTimeOffset scheduled,DateTimeOffset now,string status,List<RoutineEvent> output)
    {lastNotificationTicks=now.Ticks;output.Add(new(entry.Id,action,scheduled,now,status));}
    private static RoutineEntry Clone(RoutineEntry x)=>new(){Id=x.Id,Kind=x.Kind,LocalTimeTicks=x.LocalTimeTicks,Weekday=x.Weekday,
        OnceDate=x.OnceDate,Action=x.Action,Enabled=x.Enabled,LastScheduledUtcTicks=x.LastScheduledUtcTicks,PostponedUntilUtcTicks=x.PostponedUntilUtcTicks};
}
