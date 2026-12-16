using VapePet.Core;

namespace VapePet.Simulation;

public sealed class TaskDraft
{
    public string Text { get;set; }=""; public string WorkspaceId { get;set; }=""; public string ProjectId { get;set; }="";
    public string ParentId { get;set; }=""; public int Priority { get;set; }=2; public long? DueAtMs { get;set; }
    public int RepeatDays { get;set; } public int EstimatedMinutes { get;set; } public List<string> Tags { get;set; }=[];
    public List<string> Dependencies { get;set; }=[];
}

/// <summary>Extends CompanionTask in place; no second task store or priority-changing autonomous actor.</summary>
public sealed class TaskIntelligence
{
    private static readonly HashSet<string> Statuses=new(StringComparer.Ordinal){"todo","in-progress","completed"};
    private readonly CompanionEngine companion;private readonly RoutineEngine? routines;
    public TaskIntelligence(CompanionEngine companion,RoutineEngine? routines=null){this.companion=companion;this.routines=routines;}
    public IReadOnlyList<CompanionTask> Tasks=>companion.State.Tasks;
    public CompanionTask Get(string id)=>companion.State.Tasks.FirstOrDefault(x=>x.Id==id)??throw new InvalidDataException("Task not found");
    public CompanionTask Add(TaskDraft draft,long nowMs)
    {
        ValidateDraft(draft);var result=companion.AddTask(draft.Text);if(!result.Success)throw new InvalidDataException(result.Error);
        if(draft.ParentId.Length>0&&!companion.State.Tasks.Any(x=>x.Id==draft.ParentId))throw new InvalidDataException("Parent task not found");
        var task=companion.State.Tasks[^1];task.WorkspaceId=draft.WorkspaceId;task.ProjectId=draft.ProjectId;task.ParentId=draft.ParentId;
        task.Priority=draft.Priority;task.DueAtMs=draft.DueAtMs;task.RepeatDays=draft.RepeatDays;task.EstimatedMinutes=draft.EstimatedMinutes;
        task.Tags=draft.Tags.Distinct(StringComparer.Ordinal).Take(16).ToList();Change(task,"created","","created",nowMs);
        var dependencies=SetDependencies(task.Id,draft.Dependencies,nowMs);if(!dependencies.Success){companion.State.Tasks.Remove(task);throw new InvalidDataException(dependencies.Error);}return task;
    }
    public OperationResult SetDependencies(string id,IEnumerable<string> dependencies,long nowMs)
    {
        var task=Get(id);var values=dependencies.Distinct(StringComparer.Ordinal).Take(17).ToList();
        if(values.Count>16||values.Any(x=>!companion.State.Tasks.Any(t=>t.Id==x)))return OperationResult.Fail("Unknown or excessive task dependency");
        var before=task.Dependencies;task.Dependencies=values;
        if(HasCycle(id)) {task.Dependencies=before;return OperationResult.Fail("Cyclic task dependency rejected");}
        Change(task,"dependencies",string.Join(',',before),string.Join(',',values),nowMs);return OperationResult.Ok();
    }
    public OperationResult ChangePriority(string id,int priority,bool ownerApproved,long nowMs)
    {
        if(!ownerApproved)return OperationResult.Fail("Owner approval required to change task priority");if(priority is <0 or >4)return OperationResult.Fail("Task priority invalid");
        var task=Get(id);int before=task.Priority;task.Priority=priority;Change(task,"priority",before.ToString(),priority.ToString(),nowMs);return OperationResult.Ok();
    }
    public OperationResult SetStatus(string id,string status,long nowMs)
    {
        if(!Statuses.Contains(status))return OperationResult.Fail("Task status invalid");var task=Get(id);
        if(status=="completed"&&task.Dependencies.Any(x=>companion.State.Tasks.FirstOrDefault(t=>t.Id==x)?.Completed==false))return OperationResult.Fail("Incomplete task dependency");
        string before=task.Status;
        if(status=="completed"&&task.RepeatDays>0){task.Status="todo";task.Completed=false;task.DueAtMs=(task.DueAtMs??nowMs)+task.RepeatDays*86_400_000L;}
        else{task.Status=status;task.Completed=status=="completed";}
        Change(task,"status",before,task.Status,nowMs);return OperationResult.Ok();
    }
    public OperationResult AddReminder(string id,int minutes,long nowMs)
    {
        var task=Get(id);if(minutes<1||minutes>240)return OperationResult.Fail("Reminder interval invalid");var result=companion.StartTimer("task:"+id,minutes,nowMs);
        if(!result.Success)return result;
        if(routines is not null)
        {
            string routineId="task-reminder-"+id;if(routines.Entries.Any(x=>x.Id==routineId))routines.Remove(routineId);
            var at=DateTimeOffset.FromUnixTimeMilliseconds(nowMs).AddMinutes(minutes);var local=TimeZoneInfo.ConvertTime(at,routines.TimeZone);
            routines.Add(new(){Id=routineId,Kind=RoutineKind.Once,OnceDate=local.Date,LocalTimeTicks=local.TimeOfDay.Ticks,Action="task.reminder:"+id});
        }
        Change(task,"reminder","",minutes.ToString(),nowMs);return OperationResult.Ok();
    }
    public IReadOnlyList<CompanionTask> View(string view,long nowMs)
    {
        long end=nowMs-(nowMs%86_400_000L)+86_400_000L;
        return companion.State.Tasks.Where(x=>view switch
        {
            "today"=>!x.Completed&&x.DueAtMs.HasValue&&x.DueAtMs<=end,
            "upcoming"=>!x.Completed&&x.DueAtMs>nowMs,
            "overdue"=>!x.Completed&&x.DueAtMs<nowMs,
            "in-progress"=>x.Status=="in-progress",
            "completed"=>x.Completed,
            _=>false
        }).OrderBy(x=>x.DueAtMs??long.MaxValue).ThenByDescending(x=>x.Priority).ThenBy(x=>x.Id,StringComparer.Ordinal).ToArray();
    }
    public IReadOnlyList<CompanionTask> Search(string query,string status="",string projectId="",string tag="")
    {
        if(query.Length>300||status.Length>0&&!Statuses.Contains(status))throw new InvalidDataException("Task search invalid");
        return companion.State.Tasks.Where(x=>(query.Length==0||x.Text.Contains(query,StringComparison.OrdinalIgnoreCase))&&
            (status.Length==0||x.Status==status)&&(projectId.Length==0||x.ProjectId==projectId)&&(tag.Length==0||x.Tags.Contains(tag)))
            .OrderBy(x=>x.Id,StringComparer.Ordinal).ToArray();
    }
    public IReadOnlyList<string> SuggestOrder()=>companion.State.Tasks.Where(x=>!x.Completed)
        .OrderBy(x=>x.DueAtMs??long.MaxValue).ThenByDescending(x=>x.Priority).ThenBy(x=>x.EstimatedMinutes).ThenBy(x=>x.Id,StringComparer.Ordinal).Select(x=>x.Id).ToArray();
    private bool HasCycle(string start)
    {
        var visiting=new HashSet<string>(StringComparer.Ordinal);var visited=new HashSet<string>(StringComparer.Ordinal);
        bool Visit(string id)
        {
            if(visiting.Contains(id))return true;if(!visited.Add(id))return false;visiting.Add(id);
            var task=companion.State.Tasks.FirstOrDefault(x=>x.Id==id);if(task is not null&&task.Dependencies.Any(Visit))return true;
            visiting.Remove(id);return false;
        }
        return Visit(start)||companion.State.Tasks.Any(x=>Visit(x.Id));
    }
    private static void ValidateDraft(TaskDraft draft)
    {
        if(draft.Priority is <0 or >4||draft.RepeatDays is <0 or >365||draft.EstimatedMinutes is <0 or >100000||draft.DueAtMs<0||
            draft.WorkspaceId.Length>80||draft.ProjectId.Length>80||draft.ParentId.Length>80||draft.Tags.Count>16||draft.Tags.Any(x=>string.IsNullOrWhiteSpace(x)||x.Length>40)||
            draft.Dependencies.Count>16)throw new InvalidDataException("Task draft limits invalid");
    }
    private static void Change(CompanionTask task,string field,string before,string after,long nowMs=0)
    {task.History.Add(new(){TimeMs=nowMs,Field=field,Before=before,After=after});if(task.History.Count>64)task.History.RemoveAt(0);}
}
