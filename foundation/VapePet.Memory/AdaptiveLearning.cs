using VapePet.Core;

namespace VapePet.Memory;

public sealed class LearningEntry
{
    public string ActionId { get;set;}="";public int Positive { get;set;}public int Negative { get;set;}
    public float Weight { get;set;}public float Confidence { get;set;}public long LastFeedbackMs { get;set;}
    public List<long> EvidenceEventIds { get;set;}=[];
    public Dictionary<int,int> PreferredHours { get;set;}=[];
    public Dictionary<string,int> MusicReactions { get;set;}=[];
    public int Observations=>Positive+Negative;
    public string Classification=>Observations<3?"insufficient_evidence":Weight>.08f?"preferred":Weight<-.08f?"undesired":"neutral";
}
public sealed record LearningDocument(int Version,List<LearningEntry> Entries);
public sealed record LearningExplanation(string ActionId,string Classification,int Observations,float Weight,
    float Confidence,float DecisionInfluence,IReadOnlyList<long> EvidenceEventIds,int[] PreferredHours,
    string Explanation);
public sealed record LearningSnapshot(IReadOnlyList<LearningExplanation> Entries,int MinimumObservations,float MaximumWeight);

public sealed class AdaptiveLearning
{
    private readonly Dictionary<string,LearningEntry> entries=new(StringComparer.Ordinal);
    public const int MinimumObservations=3;
    public int EvidenceLimit { get;set;}=32;
    public IReadOnlyDictionary<string,float> Preferences=>entries.ToDictionary(x=>x.Key,x=>x.Value.Weight,StringComparer.Ordinal);
    public LearningEntry Observe(string actionId,bool positive,long eventId,long timeMs,int hour,string? musicReaction=null)
    {
        if(string.IsNullOrWhiteSpace(actionId)||actionId.Length>100||eventId<=0||timeMs<0||hour<0||hour>23)throw new ArgumentOutOfRangeException(nameof(actionId));
        if(!entries.TryGetValue(actionId,out var entry)){entry=new(){ActionId=actionId};entries.Add(actionId,entry);}
        if(entry.EvidenceEventIds.Contains(eventId))return entry;
        entry.EvidenceEventIds.Add(eventId);if(entry.EvidenceEventIds.Count>Math.Clamp(EvidenceLimit,4,64))entry.EvidenceEventIds.RemoveAt(0);
        if(positive)entry.Positive=Math.Min(10_000,entry.Positive+1);else entry.Negative=Math.Min(10_000,entry.Negative+1);
        entry.LastFeedbackMs=timeMs;entry.PreferredHours[hour]=entry.PreferredHours.GetValueOrDefault(hour)+1;
        if(entry.PreferredHours.Count>24)entry.PreferredHours.Remove(entry.PreferredHours.OrderBy(x=>x.Value).First().Key);
        if(!string.IsNullOrWhiteSpace(musicReaction)&&musicReaction.Length<=100)
        {entry.MusicReactions[musicReaction]=entry.MusicReactions.GetValueOrDefault(musicReaction)+1;if(entry.MusicReactions.Count>16)
            entry.MusicReactions.Remove(entry.MusicReactions.OrderBy(x=>x.Value).First().Key);}
        Recalculate(entry);return entry;
    }
    public void Decay(long nowMs)
    {
        foreach(var entry in entries.Values)
        {
            float ageDays=Math.Max(0,nowMs-entry.LastFeedbackMs)/86_400_000f;
            float retention=Math.Max(.5f,1-ageDays*.005f);Recalculate(entry,retention);
        }
        foreach(var key in entries.Where(x=>Math.Abs(x.Value.Weight)<.005f&&x.Value.Observations>=3).Select(x=>x.Key).ToArray())entries.Remove(key);
    }
    public LearningExplanation Explain(string actionId)
    {
        if(!entries.TryGetValue(actionId,out var e))return new(actionId,"not_learned",0,0,0,0,[],[],"Явных оценок ещё нет");
        int[] hours=e.PreferredHours.Where(x=>x.Value>=MinimumObservations).OrderByDescending(x=>x.Value).ThenBy(x=>x.Key).Take(2).Select(x=>x.Key).ToArray();
        return new(actionId,e.Classification,e.Observations,e.Weight,e.Confidence,e.Weight*.35f,e.EvidenceEventIds.ToArray(),hours,
            $"Оценки +{e.Positive}/-{e.Negative}; вес ограничен ±0,5; вклад в Utility score = вес × 0,35; минимум {MinimumObservations} разных событий");
    }
    public LearningSnapshot Snapshot()=>new(entries.Keys.Order(StringComparer.Ordinal).Select(Explain).ToArray(),MinimumObservations,.5f);
    public LearningDocument Capture()=>new(1,entries.Values.Select(Clone).ToList());
    public OperationResult Restore(LearningDocument document)
    {
        if(document.Version!=1||document.Entries.Count>128||document.Entries.Any(x=>string.IsNullOrWhiteSpace(x.ActionId)||
            x.Positive<0||x.Negative<0||x.Weight is <(-.5f) or >.5f||x.Confidence<0||x.Confidence>1||x.EvidenceEventIds.Count>64))
            return OperationResult.Fail("Invalid learning document");
        entries.Clear();foreach(var item in document.Entries)entries.Add(item.ActionId,Clone(item));return OperationResult.Ok();
    }
    public void Reset()=>entries.Clear();
    private static void Recalculate(LearningEntry entry,float retention=1)
    {
        int count=entry.Observations;float confidence=Math.Min(1,count/12f)*Math.Min(1,entry.EvidenceEventIds.Count/(float)Math.Max(1,count));
        entry.Confidence=Math.Clamp(confidence*retention,0,1);
        entry.Weight=count<MinimumObservations?0:Math.Clamp((entry.Positive-entry.Negative)/(float)count*.5f*entry.Confidence,-.5f,.5f);
    }
    private static LearningEntry Clone(LearningEntry x)=>new(){ActionId=x.ActionId,Positive=x.Positive,Negative=x.Negative,
        Weight=x.Weight,Confidence=x.Confidence,LastFeedbackMs=x.LastFeedbackMs,EvidenceEventIds=x.EvidenceEventIds.ToList(),
        PreferredHours=new(x.PreferredHours),MusicReactions=new(x.MusicReactions)};
}
