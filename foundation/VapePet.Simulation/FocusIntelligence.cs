using VapePet.Core;

namespace VapePet.Simulation;

public sealed class FocusSession
{
    public string Id { get;set; }=""; public string Kind { get;set; }="pomodoro"; public long StartedAtMs { get;set; }
    public long EndAtMs { get;set; } public int WorkMinutes { get;set; } public int ShortBreakMinutes { get;set; }
    public int LongBreakMinutes { get;set; } public int Cycle { get;set; } public string Phase { get;set; }="work";
    public string WorkspaceId { get;set; }=""; public bool Completed { get;set; } public long? EndedAtMs { get;set; }
}
public sealed class FocusState
{
    public int Version { get;set; }=1; public FocusSession? Active { get;set; } public List<FocusSession> History { get;set; }=[];
    public int DailyGoalMinutes { get;set; }=120; public long CompletedFocusMs { get;set; } public int PreviousActivity { get;set; }=2;
    public bool PreviousQuiet { get;set; }
}
public sealed record FocusTickResult(string SessionId,string Phase,bool Changed,string Reminder);

/// <summary>Explicit virtual-time focus sessions over CompanionEngine and RoutineEngine; no scheduler or activity surveillance.</summary>
public sealed class FocusIntelligence
{
    private readonly CompanionEngine companion;private readonly RoutineEngine? routines;
    public FocusState State { get;private set; }=new();
    public FocusIntelligence(CompanionEngine companion,RoutineEngine? routines=null){this.companion=companion;this.routines=routines;}
    public OperationResult Start(string id,int workMinutes,int shortBreak,int longBreak,long nowMs,string workspaceId="")
    {
        if(State.Active is not null)return OperationResult.Fail("Focus session already active");
        if(string.IsNullOrWhiteSpace(id)||id.Length>80||workMinutes is <1 or >240||shortBreak is <1 or >60||longBreak is <1 or >120||State.DailyGoalMinutes is <1 or >1440)
            return OperationResult.Fail("Focus settings invalid");
        State.PreviousActivity=companion.State.Activity;State.PreviousQuiet=companion.State.QuietMode;
        companion.SetQuiet(true,nowMs);var work=companion.StartWork(nowMs);if(!work.Success){companion.SetQuiet(State.PreviousQuiet,nowMs);return work;}
        companion.State.Activity=0;
        State.Active=new(){Id=id,WorkMinutes=workMinutes,ShortBreakMinutes=shortBreak,LongBreakMinutes=longBreak,StartedAtMs=nowMs,
            EndAtMs=nowMs+workMinutes*60_000L,WorkspaceId=workspaceId};return OperationResult.Ok();
    }
    public FocusTickResult Tick(long nowMs)
    {
        var session=State.Active;if(session is null)return new("","idle",false,"");
        if(nowMs<session.EndAtMs)return new(session.Id,session.Phase,false,"");
        if(session.Phase=="work")
        {
            State.CompletedFocusMs+=session.WorkMinutes*60_000L;session.Phase=session.Cycle>0&&session.Cycle%4==0?"long-break":"short-break";
            session.EndAtMs=nowMs+(session.Phase=="long-break"?session.LongBreakMinutes:session.ShortBreakMinutes)*60_000L;
            companion.StopWork(nowMs);companion.State.Activity=Math.Min(4,State.PreviousActivity+1);
            if(routines is not null&&!routines.Entries.Any(x=>x.Id=="focus-daily-goal"))routines.Add(new(){Id="focus-daily-goal",Kind=RoutineKind.Daily,LocalTimeTicks=TimeSpan.FromHours(18).Ticks,Action="focus.daily-goal"});
            return new(session.Id,session.Phase,true,"Время отдыха");
        }
        session.Phase="work";session.Cycle++;session.StartedAtMs=nowMs;session.EndAtMs=nowMs+session.WorkMinutes*60_000L;
        companion.StartWork(nowMs);companion.State.Activity=0;return new(session.Id,"work",true,"Перерыв завершён");
    }
    public OperationResult Complete(long nowMs)
    {
        var session=State.Active;if(session is null)return OperationResult.Fail("No active focus session");
        if(session.Phase=="work")State.CompletedFocusMs+=Math.Max(0,nowMs-session.StartedAtMs);
        session.Completed=true;session.EndedAtMs=nowMs;State.History.Add(session);if(State.History.Count>256)State.History.RemoveAt(0);State.Active=null;
        if(companion.State.WorkStartedMs.HasValue)companion.StopWork(nowMs);companion.State.Activity=State.PreviousActivity;companion.SetQuiet(State.PreviousQuiet,nowMs);return OperationResult.Ok();
    }
    public FocusState Capture()=>System.Text.Json.JsonSerializer.Deserialize<FocusState>(System.Text.Json.JsonSerializer.Serialize(State))!;
    public OperationResult Restore(FocusState state)
    {
        if(state.Version!=1||state.History.Count>256||state.DailyGoalMinutes is <1 or >1440||state.CompletedFocusMs<0||
            state.Active is not null&&(state.Active.WorkMinutes is <1 or >240||state.Active.EndAtMs<state.Active.StartedAtMs))return OperationResult.Fail("Focus state invalid");
        State=state;companion.State.Activity=State.PreviousActivity;companion.SetQuiet(State.PreviousQuiet,0);
        if(State.Active is not null)
        {
            if(State.Active.Phase=="work"){companion.SetQuiet(true,State.Active.StartedAtMs);companion.State.WorkStartedMs=State.Active.StartedAtMs;companion.State.Activity=0;}
            else companion.State.Activity=Math.Min(4,State.PreviousActivity+1);
        }
        return OperationResult.Ok();
    }
}
