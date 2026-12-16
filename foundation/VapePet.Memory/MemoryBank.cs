using VapePet.Core;

namespace VapePet.Memory;

public sealed class WorkingMemory
{
    public string CurrentGoal { get; set; } = "none";
    public string ActivePlan { get; set; } = "none";
    public string Mood { get; set; } = "neutral";
    public string Context { get; set; } = "quiet";
    public List<long> RecentEventIds { get; set; } = [];
    public void RememberEvent(long id){RecentEventIds.Add(id);if(RecentEventIds.Count>32)RecentEventIds.RemoveAt(0);}
}
public sealed class EpisodicEntry
{
    public long EventId { get; set; } public long TimeMs { get; set; } public string Kind { get; set; }="";
    public string Subject { get; set; }=""; public string Outcome { get; set; }="";
    public float Significance { get; set; } public int Repetitions { get; set; }=1;
}
public sealed class HabitEntry
{
    public string Situation { get; set; }=""; public int Count { get; set; }
    public float Weight { get; set; } public long LastTimeMs { get; set; }
}
public sealed class RelationshipMemory
{
    public long Interactions { get; set; } public long Positive { get; set; } public long Negative { get; set; }
    public void Observe(bool? positive){Interactions++;if(positive==true)Positive++;if(positive==false)Negative++;}
}
public sealed class MemoryDocument
{
    public int Version { get; set; }=1; public string Schema { get; set; }="vapepet.memory/1";
    public WorkingMemory Working { get; set; }=new(); public List<EpisodicEntry> Episodes { get; set; }=[];
    public Dictionary<string,float> Preferences { get; set; }=[]; public List<HabitEntry> Habits { get; set; }=[];
    public RelationshipMemory Relationship { get; set; }=new(); public long SavedAtMs { get; set; }
}

public sealed class MemoryBank
{
    public WorkingMemory Working { get; private set; }=new();
    public List<EpisodicEntry> Episodes { get; private set; }=[];
    public Dictionary<string,float> Preferences { get; private set; }=new(StringComparer.Ordinal);
    public List<HabitEntry> Habits { get; private set; }=[];
    public RelationshipMemory Relationship { get; private set; }=new();
    public int MergeCount { get; private set; }

    public void Remember(string kind,string subject,string outcome,long timeMs,float significance=.4f,long eventId=0)
    {
        var existing=Episodes.LastOrDefault(x=>x.Kind==kind&&x.Subject==subject&&x.Outcome==outcome&&timeMs-x.TimeMs<86_400_000);
        if(existing is not null){existing.TimeMs=timeMs;existing.EventId=eventId;existing.Repetitions=Math.Min(1000,existing.Repetitions+1);
            existing.Significance=Math.Clamp(existing.Significance+significance*.15f,0,1);MergeCount++;}
        else Episodes.Add(new(){EventId=eventId,TimeMs=timeMs,Kind=kind,Subject=subject,Outcome=outcome,Significance=Math.Clamp(significance,0,1)});
        if(Episodes.Count>FoundationBudgets.EpisodicCapacity)
            Episodes.Remove(Episodes.OrderBy(x=>x.Significance*2+x.Repetitions*.1f-x.TimeMs/1e12f).First());
    }
    public void Feedback(string action,bool positive)
    {
        Preferences[action]=Math.Clamp(Preferences.GetValueOrDefault(action)*.94f+(positive?.08f:-.08f),-.5f,.5f);
        if(Preferences.Count>FoundationBudgets.SemanticCapacity)Preferences.Remove(Preferences.OrderBy(x=>Math.Abs(x.Value)).First().Key);
    }
    public HabitEntry ObserveHabit(string situation,long timeMs)
    {
        var habit=Habits.FirstOrDefault(x=>x.Situation==situation);
        if(habit is null){habit=new(){Situation=situation};Habits.Add(habit);}
        habit.Count=Math.Min(10000,habit.Count+1);habit.Weight=Math.Clamp(habit.Weight+.12f,0,1);habit.LastTimeMs=timeMs;
        if(Habits.Count>FoundationBudgets.HabitCapacity)Habits.Remove(Habits.OrderBy(x=>x.Weight).First());
        return habit;
    }
    public void Decay(long nowMs)
    {
        foreach(var habit in Habits)habit.Weight*=Math.Max(.85f,1-(nowMs-habit.LastTimeMs)/604_800_000f*.15f);
        Habits.RemoveAll(x=>x.Weight<.02f&&x.Count<3);
        foreach(var key in Preferences.Keys.ToArray())Preferences[key]*=.985f;
        Preferences.Where(x=>Math.Abs(x.Value)<.005f).Select(x=>x.Key).ToList().ForEach(x=>Preferences.Remove(x));
    }
    public MemoryDocument Capture(long now)=>new(){Working=Working,Episodes=Episodes.ToList(),Preferences=new(Preferences,StringComparer.Ordinal),
        Habits=Habits.ToList(),Relationship=Relationship,SavedAtMs=now};
    public OperationResult Restore(MemoryDocument document)
    {
        if(document.Version!=1||document.Schema!="vapepet.memory/1"||document.Episodes.Count>FoundationBudgets.EpisodicCapacity||
            document.Habits.Count>FoundationBudgets.HabitCapacity||document.Preferences.Count>FoundationBudgets.SemanticCapacity||
            document.Working is null||document.Working.RecentEventIds is null||document.Working.RecentEventIds.Count>32||
            document.Preferences.Values.Any(x=>x<-.5f||x>.5f||float.IsNaN(x)))return OperationResult.Fail("Invalid or unsupported memory document");
        Working=document.Working;Episodes=document.Episodes.ToList();Preferences=new(document.Preferences,StringComparer.Ordinal);
        Habits=document.Habits.ToList();Relationship=document.Relationship;return OperationResult.Ok();
    }
    public void Reset(){Working=new();Episodes=[];Preferences=new(StringComparer.Ordinal);Habits=[];Relationship=new();MergeCount=0;}
}
