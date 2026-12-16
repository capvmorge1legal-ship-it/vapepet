using System.Text.Json;
using VapePet.Core;

namespace VapePet.Simulation;

public sealed class CompanionTimer { public string Id { get;set;}=""; public string Kind { get;set;}=""; public long DueAtMs { get;set;} public int Cycles { get;set;} }
public sealed class CompanionTaskHistory { public long TimeMs { get;set;} public string Field { get;set;}=""; public string Before { get;set;}=""; public string After { get;set;}=""; }
public sealed class CompanionTask
{
    public string Id { get;set;}=""; public string Text { get;set;}=""; public bool Completed { get;set;}
    public string WorkspaceId { get;set;}=""; public string ProjectId { get;set;}=""; public string ParentId { get;set;}="";
    public string Status { get;set;}="todo"; public int Priority { get;set;}=2; public long? DueAtMs { get;set;}
    public int RepeatDays { get;set;} public int EstimatedMinutes { get;set;} public List<string> Dependencies { get;set;}=[];
    public List<string> Tags { get;set;}=[]; public List<CompanionTaskHistory> History { get;set;}=[];
}
public sealed class CompanionNoteVersion { public long TimeMs { get;set;} public string Text { get;set;}=""; }
public sealed class CompanionNote
{
    public string Id { get;set;}=""; public string Text { get;set;}=""; public long CreatedAtMs { get;set;}
    public string Title { get;set;}=""; public string Category { get;set;}="general"; public string WorkspaceId { get;set;}="";
    public string ProjectId { get;set;}=""; public bool Pinned { get;set;} public bool Deleted { get;set;} public long? DeletedAtMs { get;set;}
    public List<string> Tags { get;set;}=[]; public List<string> TaskIds { get;set;}=[]; public List<string> Links { get;set;}=[];
    public List<CompanionNoteVersion> Versions { get;set;}=[];
}
public sealed class CompanionState
{
    public int Version { get;set;}=1; public bool QuietMode { get;set;} public int Activity { get;set;}=2;
    public List<CompanionTimer> Timers { get;set;}=[]; public List<CompanionTask> Tasks { get;set;}=[];
    public List<CompanionNote> Notes { get;set;}=[]; public List<string> DeferredReminders { get;set;}=[];
    public long? WorkStartedMs { get;set;} public long TotalWorkMs { get;set;}
}
public sealed record CompanionEvent(EventKind Kind,string Payload,int Priority=70);

public sealed class CompanionEngine
{
    private long nextId;
    public CompanionState State { get;private set; }=new();
    public OperationResult StartTimer(string kind,int minutes,long nowMs,int cycles=1)
    {
        if(minutes<1||minutes>240||cycles<1||cycles>16||State.Timers.Count>=16)return OperationResult.Fail("Timer limits exceeded");
        string id=$"timer-{++nextId}";State.Timers.Add(new(){Id=id,Kind=kind,DueAtMs=nowMs+minutes*60_000L,Cycles=cycles});return OperationResult.Ok();
    }
    public OperationResult CancelTimer(string id)
    {
        int removed=State.Timers.RemoveAll(x=>x.Id==id);return removed==1?OperationResult.Ok():OperationResult.Fail("Timer not found");
    }
    public IReadOnlyList<CompanionEvent> Tick(long nowMs)
    {
        var output=new List<CompanionEvent>();
        foreach(var timer in State.Timers.Where(x=>x.DueAtMs<=nowMs).ToArray())
        {State.Timers.Remove(timer);output.Add(new(EventKind.TimerCompleted,$"{timer.Kind}:{timer.Id}"));if(timer.Cycles>1&&State.Timers.Count<16)
            State.Timers.Add(new(){Id=timer.Id+"-next",Kind=timer.Kind,DueAtMs=nowMs+60_000,Cycles=timer.Cycles-1});}
        return output;
    }
    public void SetQuiet(bool quiet,long nowMs)
    {
        if(State.WorkStartedMs.HasValue&&quiet)StopWork(nowMs);State.QuietMode=quiet;
    }
    public OperationResult AddTask(string text)
    {
        if(string.IsNullOrWhiteSpace(text)||text.Length>500||State.Tasks.Count>=64)return OperationResult.Fail("Invalid task or capacity reached");
        State.Tasks.Add(new(){Id=$"task-{++nextId}",Text=text.Trim()});return OperationResult.Ok();
    }
    public OperationResult CompleteTask(string id){var item=State.Tasks.FirstOrDefault(x=>x.Id==id);if(item is null)return OperationResult.Fail("Task not found");item.Completed=true;return OperationResult.Ok();}
    public OperationResult AddNote(string text,long nowMs)
    {
        if(string.IsNullOrWhiteSpace(text)||text.Length>2000||State.Notes.Count>=128)return OperationResult.Fail("Invalid note or capacity reached");
        State.Notes.Add(new(){Id=$"note-{++nextId}",Text=text.Trim(),CreatedAtMs=nowMs});return OperationResult.Ok();
    }
    public OperationResult StartWork(long nowMs){if(State.WorkStartedMs.HasValue)return OperationResult.Fail("Work already started");State.WorkStartedMs=nowMs;return OperationResult.Ok();}
    public OperationResult StopWork(long nowMs){if(!State.WorkStartedMs.HasValue)return OperationResult.Fail("Work is not active");State.TotalWorkMs+=Math.Max(0,nowMs-State.WorkStartedMs.Value);State.WorkStartedMs=null;return OperationResult.Ok();}
    public OperationResult Restore(CompanionState state)
    {
        if(state.Version!=1||state.Timers.Count>16||state.Tasks.Count>64||state.Notes.Count>128||state.Activity<0||state.Activity>4||
            state.Notes.Any(x=>x.Text.Length>2000)||state.Tasks.Any(x=>x.Text.Length>500))return OperationResult.Fail("Invalid companion state");
        State=state;nextId=state.Timers.Count+state.Tasks.Count+state.Notes.Count;return OperationResult.Ok();
    }
}
public sealed class CompanionStore
{
    private readonly string path;public CompanionStore(string path)=>this.path=Path.GetFullPath(path);
    public OperationResult Save(CompanionState state)
    {
        try{string? dir=Path.GetDirectoryName(path);if(!string.IsNullOrEmpty(dir))Directory.CreateDirectory(dir);
            string temp=path+".tmp";File.WriteAllText(temp,JsonSerializer.Serialize(state));if(File.Exists(path))File.Copy(path,path+".bak",true);
            File.Move(temp,path,true);return OperationResult.Ok();}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){return OperationResult.Fail(ex.Message);}
    }
    public CompanionState? Load()
    {
        try{if(!File.Exists(path))return null;var state=JsonSerializer.Deserialize<CompanionState>(File.ReadAllText(path));return state?.Version==1?state:null;}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or JsonException)
        {try{return File.Exists(path+".bak")?JsonSerializer.Deserialize<CompanionState>(File.ReadAllText(path+".bak")):null;}catch{return null;}}
    }
}
