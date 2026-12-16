namespace VapePet.Simulation;

public sealed record BriefingSection(string Title,IReadOnlyList<string> Items,IReadOnlyList<string> SourceIds);
public sealed record DailyBrief(string Mode,long TimeMs,IReadOnlyList<BriefingSection> Sections,int OpenTasks,int CompletedTasks,long FocusMinutes);

/// <summary>Deterministic personal briefing built exclusively from actual runtime records; no LLM required.</summary>
public sealed class DailyBriefing
{
    private readonly TaskIntelligence tasks;private readonly SmartNotes notes;private readonly WorkspaceManager workspaces;private readonly FocusIntelligence focus;private readonly CompanionEngine companion;
    public DailyBriefing(TaskIntelligence tasks,SmartNotes notes,WorkspaceManager workspaces,FocusIntelligence focus,CompanionEngine companion)
    {this.tasks=tasks;this.notes=notes;this.workspaces=workspaces;this.focus=focus;this.companion=companion;}
    public DailyBrief Build(string mode,long nowMs)
    {
        if(mode is not("morning" or"day" or"evening" or"week"))throw new InvalidDataException("Unknown briefing mode");
        long horizon=mode=="week"?nowMs+7*86_400_000L:nowMs-(nowMs%86_400_000L)+86_400_000L;
        var open=tasks.Tasks.Where(x=>!x.Completed).OrderBy(x=>x.DueAtMs??long.MaxValue).ThenByDescending(x=>x.Priority).ToArray();
        var due=open.Where(x=>x.DueAtMs<=horizon).ToArray();var completed=tasks.Tasks.Where(x=>x.Completed).ToArray();
        var pinned=notes.Search("",workspaceId:workspaces.ActiveWorkspaceId).Where(x=>x.Pinned).Take(8).ToArray();
        var sections=new List<BriefingSection>
        {
            new("Ближайшие задачи",due.Select(x=>$"{x.Text} · приоритет {x.Priority} · срок {x.DueAtMs}").ToArray(),due.Select(x=>x.Id).ToArray()),
            new("Незакрытые дела",open.Take(12).Select(x=>x.Text).ToArray(),open.Take(12).Select(x=>x.Id).ToArray()),
            new("Закреплённые заметки",pinned.Select(x=>string.IsNullOrWhiteSpace(x.Title)?x.Id:x.Title).ToArray(),pinned.Select(x=>x.Id).ToArray()),
            new("Рабочее пространство",[$"{workspaces.Active.Name} · {workspaces.Active.ProjectId} · сессий {workspaces.Active.Sessions.Count}"],[workspaces.Active.Id]),
            new("Концентрация",[$"Завершено {focus.State.CompletedFocusMs/60_000} минут из цели {focus.State.DailyGoalMinutes}; история {focus.State.History.Count}"],["focus"])
        };
        var reminders=companion.State.Timers.OrderBy(x=>x.DueAtMs).ThenBy(x=>x.Id,StringComparer.Ordinal).ToArray();
        sections.Add(new("Напоминания",reminders.Select(x=>$"{x.Id} · {x.Kind} · срок {x.DueAtMs} · циклов {x.Cycles}").Concat(companion.State.DeferredReminders.Select((x,index)=>$"Отложено {index+1}: {x}")).ToArray(),
            reminders.Select(x=>x.Id).Concat(companion.State.DeferredReminders.Select((_,index)=>"deferred-"+(index+1))).ToArray()));
        if(mode is"evening" or"week")sections.Add(new("Завершённые действия",completed.TakeLast(12).Select(x=>x.Text).ToArray(),completed.TakeLast(12).Select(x=>x.Id).ToArray()));
        return new(mode,nowMs,sections,open.Length,completed.Length,focus.State.CompletedFocusMs/60_000);
    }
}
