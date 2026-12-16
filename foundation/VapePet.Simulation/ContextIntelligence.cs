using VapePet.Core;
using VapePet.Memory;

namespace VapePet.Simulation;

public sealed record AiConversationEntry(long Id,long TimeMs,string Role,string Text,string Source);
public sealed record ContextInspectionEntry(string Id,string Source,AiDataClass Classification,int EstimatedTokens,bool Included,string Reason,string ContentHash);
public sealed record AiContextBundle(IReadOnlyList<AiContextItem> Items,IReadOnlyList<ContextInspectionEntry> Inspector,int EstimatedTokens,int MaxTokens)
{
    public bool Truncated=>Inspector.Any(x=>!x.Included&&x.Reason=="token-budget");
}
public sealed class AiContextPolicy
{
    public int MaxTokens { get;set; }=2048;
    public int MaxItems { get;set; }=24;
    public int MaxItemChars { get;set; }=4096;
    public HashSet<long> ShareableEventIds { get; }=new();
    public HashSet<string> ShareablePreferenceKeys { get; }=new(StringComparer.Ordinal);
    public bool AllowWorkingMemoryExternal { get;set; }
}

/// <summary>Projection of the existing MemoryBank and Companion state; no second memory store.</summary>
public sealed class ContextIntelligence
{
    private readonly MemoryBank memory;
    private readonly CompanionEngine companion;
    public AiContextPolicy Policy { get; }=new();
    public ContextIntelligence(MemoryBank memory,CompanionEngine companion){this.memory=memory;this.companion=companion;}
    public AiContextBundle Build(string query,IReadOnlyList<AiConversationEntry> history,long nowMs,int? maxTokens=null)
    {
        int budget=Math.Clamp(maxTokens??Policy.MaxTokens,128,32768);var candidates=new List<AiContextItem>();var queryTerms=Terms(query);
        string working=$"Goal: {memory.Working.CurrentGoal}; plan: {memory.Working.ActivePlan}; context: {memory.Working.Context}; mood: {memory.Working.Mood}";
        candidates.Add(new("working.current",working,Policy.AllowWorkingMemoryExternal?AiDataClass.Shareable:AiDataClass.LocalOnly,"memory.working"));
        foreach(var episode in memory.Episodes.OrderByDescending(x=>Relevance(x,queryTerms)).ThenByDescending(x=>x.TimeMs).Take(32))
            candidates.Add(new("episode."+episode.EventId,$"{episode.Kind}: {episode.Subject}; outcome: {episode.Outcome}; repetitions: {episode.Repetitions}",
                Policy.ShareableEventIds.Contains(episode.EventId)?AiDataClass.Shareable:AiDataClass.LocalOnly,"memory.episode"));
        foreach(var preference in memory.Preferences.OrderByDescending(x=>Math.Abs(x.Value)).ThenBy(x=>x.Key,StringComparer.Ordinal).Take(32))
            candidates.Add(new("preference."+preference.Key,$"Preference {preference.Key}: {preference.Value:0.###}",
                Policy.ShareablePreferenceKeys.Contains(preference.Key)?AiDataClass.Shareable:AiDataClass.LocalOnly,"memory.preference"));
        foreach(var timer in companion.State.Timers.Where(x=>x.DueAtMs>=nowMs).OrderBy(x=>x.DueAtMs).Take(16))
            candidates.Add(new("timer."+timer.Id,$"Active reminder {timer.Id}: {timer.Kind}; due in {Math.Max(0,timer.DueAtMs-nowMs)/60000} minutes",AiDataClass.LocalOnly,"companion.timer"));
        foreach(var task in companion.State.Tasks.Where(x=>!x.Completed).OrderBy(x=>x.Id,StringComparer.Ordinal).Take(16))
            candidates.Add(new("task."+task.Id,"Current task: "+task.Text,AiDataClass.LocalOnly,"companion.task"));
        foreach(var item in history.TakeLast(12).Reverse())candidates.Add(new("dialogue."+item.Id,item.Role+": "+item.Text,AiDataClass.LocalOnly,"dialogue.history"));
        var selected=new List<AiContextItem>();var inspector=new List<ContextInspectionEntry>();int used=0;
        foreach(var item in candidates.GroupBy(x=>x.Id,StringComparer.Ordinal).Select(x=>x.First()))
        {
            string text=item.Text.Length>Policy.MaxItemChars?item.Text[..Policy.MaxItemChars]:item.Text;int tokens=AiTokenEstimator.Estimate(text);string reason;
            if(selected.Count>=Policy.MaxItems)reason="item-budget";else if(used+tokens>budget)reason="token-budget";else reason="included";
            bool include=reason=="included";
            if(include){selected.Add(item with{Text=text});used+=tokens;}
            inspector.Add(new(item.Id,item.Source,item.Classification,tokens,include,reason,StableHash.OfText(text)));
        }
        return new(selected,inspector,used,budget);
    }
    public OperationResult EditEpisode(long eventId,string subject,string outcome)
    {
        if(string.IsNullOrWhiteSpace(subject)||subject.Length>500||string.IsNullOrWhiteSpace(outcome)||outcome.Length>500)return OperationResult.Fail("Invalid memory edit");
        var item=memory.Episodes.FirstOrDefault(x=>x.EventId==eventId);if(item is null)return OperationResult.Fail("Memory item not found");
        item.Subject=subject.Trim();item.Outcome=outcome.Trim();return OperationResult.Ok();
    }
    public OperationResult DeleteEpisode(long eventId)=>memory.Episodes.RemoveAll(x=>x.EventId==eventId)==1?OperationResult.Ok():OperationResult.Fail("Memory item not found");
    public OperationResult DeletePreference(string key)=>memory.Preferences.Remove(key)?OperationResult.Ok():OperationResult.Fail("Preference not found");
    private static double Relevance(EpisodicEntry entry,IReadOnlySet<string> query)
    {
        var terms=Terms(entry.Kind+" "+entry.Subject+" "+entry.Outcome);double overlap=query.Count==0?0:(double)terms.Count(query.Contains)/query.Count;
        return overlap*10+entry.Significance+Math.Min(1,entry.Repetitions*.05);
    }
    private static HashSet<string> Terms(string text)=>NaturalCommandEngine.Normalize(text).Split(' ',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)
        .Where(x=>x.Length>=3).Take(128).ToHashSet(StringComparer.Ordinal);
}
