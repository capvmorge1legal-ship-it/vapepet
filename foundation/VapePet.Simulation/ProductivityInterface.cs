using System.Security.Cryptography;
using System.Text.Json;
using VapePet.Core;

namespace VapePet.Simulation;

public static class ProductivityInterfaceSections
{
    public static readonly IReadOnlyList<string> All=["workspaces","tasks","notes","focus","clipboard","text-tools","files","launcher","system","briefing"];
}

/// <summary>Ten live offline UiDocument projections over ProductivityRuntime; no native UI or independent framework.</summary>
public sealed class ProductivityInterface : IDisposable
{
    private readonly ProductivityRuntime runtime;private readonly Dictionary<string,UiDocument> documents=new(StringComparer.Ordinal);
    private TextPreview? textPreview;private string language="ru";
    public UiEngine Ui { get; }=new();public ThemeEngine Themes { get; }=new();public bool IsDisposed { get;private set; }
    public IReadOnlyDictionary<string,UiDocument> Documents=>documents;
    public ProductivityInterface(ProductivityRuntime runtime)
    {this.runtime=runtime;Ui.Register(UiCommandType.QuickAction,Execute);textPreview=runtime.Text.Preview("layout","Ghbdtn");Rebuild();}
    public UiDocument Document(string id)=>!IsDisposed&&documents.TryGetValue(id,out var value)?value:throw new InvalidDataException("Unknown or disposed productivity section "+id);
    public void Rebuild()
    {
        if(IsDisposed)return;documents.Clear();foreach(string id in ProductivityInterfaceSections.All)documents.Add(id,Build(id));
        foreach(var document in documents.Values){var valid=Ui.Validate(document);if(!valid.Success)throw new InvalidDataException(document.Id+": "+string.Join(';',valid.Errors));}
    }
    public OperationResult Execute(UiCommand command)
    {
        if(command.Type!=UiCommandType.QuickAction||!command.Validate()||IsDisposed)return OperationResult.Fail("Invalid productivity UI command");
        try
        {
            OperationResult result=command.Argument switch
            {
                "workspace.switch"=>runtime.Workspaces.Switch(runtime.Workspaces.Workspaces.First().Id,runtime.Simulation.Clock.NowMs),
                "task.complete"=>runtime.Tasks.SetStatus(runtime.Tasks.Tasks.First(x=>!x.Completed).Id,"completed",runtime.Simulation.Clock.NowMs),
                "note.pin"=>runtime.Notes.Pin(runtime.Notes.Notes.First(x=>!x.Deleted).Id,true),
                "focus.start"=>runtime.Focus.Start("ui-focus",25,5,15,runtime.Simulation.Clock.NowMs,runtime.Workspaces.ActiveWorkspaceId),
                "focus.complete"=>runtime.Focus.Complete(runtime.Simulation.Clock.NowMs+25*60_000L),
                "clipboard.toggle"=>ToggleClipboard(),
                "text.preview"=>PreviewText(),
                "files.organize"=>OrganizeFiles(),
                "launcher.execute"=>runtime.Launcher.Execute("ui-"+Guid.NewGuid().ToString("N"),runtime.Launcher.Entries.First(x=>x.Allowed).Id,null,runtime.Simulation.Clock.NowMs).Success?OperationResult.Ok():OperationResult.Fail("Mock action rejected"),
                "system.evaluate"=>EvaluateSystem(),
                "briefing.refresh"=>OperationResult.Ok(),
                "ui.language"=>SwitchLanguage(),
                _=>OperationResult.Fail("Unknown productivity UI action")
            };
            if(result.Success)Rebuild();return result;
        }
        catch(Exception ex)when(ex is InvalidDataException or InvalidOperationException){return OperationResult.Fail(ex.Message);}
    }
    public void Dispose(){IsDisposed=true;documents.Clear();}
    private OperationResult ToggleClipboard(){runtime.Clipboard.HistoryEnabled=!runtime.Clipboard.HistoryEnabled;return OperationResult.Ok();}
    private OperationResult PreviewText(){textPreview=runtime.Text.Preview("trim-spaces","  Synthetic   text  ");runtime.Text.Apply(textPreview.Id);return OperationResult.Ok();}
    private OperationResult OrganizeFiles(){runtime.Files.PreviewOrganization();return OperationResult.Ok();}
    private OperationResult EvaluateSystem(){runtime.System.Evaluate(new(90,1200,70,3,15,"balanced",.9,8),runtime.Simulation.Clock.NowMs);runtime.System.Evaluate(runtime.System.Current,runtime.Simulation.Clock.NowMs);return OperationResult.Ok();}
    private OperationResult SwitchLanguage(){language=language=="ru"?"en":"ru";return OperationResult.Ok();}

    private UiDocument Build(string section)
    {
        var root=new UiComponent{Id="dev6-root-"+section,Kind=UiComponentKind.Card,TextKey=Title(section),SecondaryTextKey="FOUNDATION DEV6 · SYNTHETIC / OFFLINE",X=0,Y=0,Width=960,Height=640,Padding=12};
        var rows=Rows(section);root.Children.Add(Label(section+"-summary",Summary(section),24,58,912));
        root.Children.Add(new UiComponent{Id=section+"-list",Kind=UiComponentKind.List,Items=rows.DefaultIfEmpty(language=="ru"?"Нет synthetic записей":"No synthetic records").ToList(),X=24,Y=112,Width=912,Height=376,Role="scrollable"});
        root.Children.Add(Button(section+"-language",language=="ru"?"EN":"RU",24,530,100,"ui.language"));int index=0;
        foreach(var action in Actions(section))root.Children.Add(Button(section+"-action-"+(index++),action.Text,140+(index-1)*250,530,234,action.Action));
        return new(){Id="dev6-"+section,Width=960,Height=640,ThemeId=Themes.CurrentId,Roots=[root],State=new()};
    }
    private string Title(string section)=>(language,section) switch
    {
        ("ru","workspaces")=>"Рабочие пространства",("ru","tasks")=>"Менеджер задач",("ru","notes")=>"Заметки",("ru","focus")=>"Концентрация",
        ("ru","clipboard")=>"История текста",("ru","text-tools")=>"Текстовые инструменты",("ru","files")=>"Файловый помощник",
        ("ru","launcher")=>"Быстрый запуск",("ru","system")=>"Системная диагностика",("ru","briefing")=>"Сводка дня",
        ("en","workspaces")=>"Workspaces",("en","tasks")=>"Task manager",("en","notes")=>"Smart notes",("en","focus")=>"Focus",
        ("en","clipboard")=>"Text history",("en","text-tools")=>"Text toolkit",("en","files")=>"File assistant",("en","launcher")=>"Quick launcher",
        ("en","system")=>"System diagnostics",_=>"Daily briefing"
    };
    private string Summary(string section)=>section switch
    {
        "workspaces"=>$"Active: {runtime.Workspaces.ActiveWorkspaceId}; total {runtime.Workspaces.Workspaces.Count}",
        "tasks"=>$"Open {runtime.Tasks.Tasks.Count(x=>!x.Completed)}; suggested order: {string.Join(" → ",runtime.Tasks.SuggestOrder().Take(4))}",
        "notes"=>$"Notes {runtime.Notes.Notes.Count(x=>!x.Deleted)}; templates {SmartNotes.Templates().Count}",
        "focus"=>$"State {runtime.Focus.State.Active?.Phase??"idle"}; goal {runtime.Focus.State.DailyGoalMinutes} min",
        "clipboard"=>$"History enabled={runtime.Clipboard.HistoryEnabled}; items {runtime.Clipboard.Entries.Count(x=>!x.Deleted)}; real clipboard NOT USED",
        "text-tools"=>"Explicit text only; preview + apply + bounded undo; no keyboard hooks",
        "files"=>$"Virtual files {runtime.Files.Files.Count}; duplicate groups {runtime.Files.DuplicateCandidates().Count}; dry-run only until grant",
        "launcher"=>$"Allowed actions {runtime.Launcher.Entries.Count(x=>x.Allowed)}; processes NOT STARTED",
        "system"=>$"Governor {runtime.Ai.Governor.Mode}; synthetic CPU {runtime.System.Current.CpuPercent:0.#}% RAM {runtime.System.Current.RamMb:0.#} MB",
        _=>$"Deterministic briefing; {runtime.Tasks.Tasks.Count(x=>!x.Completed)} open tasks; no external model"
    };
    private IReadOnlyList<string> Rows(string section)=>section switch
    {
        "workspaces"=>runtime.Workspaces.Workspaces.Select(x=>$"{x.Id} · {x.Name} · {x.ProjectId} · {x.PersonalizationProfile} · sessions {x.Sessions.Count}").ToArray(),
        "tasks"=>runtime.Tasks.Tasks.Select(x=>$"{x.Id} · {x.Text} · {x.Status} · P{x.Priority} · due {x.DueAtMs} · deps {string.Join(',',x.Dependencies)}").ToArray(),
        "notes"=>runtime.Notes.Search("").Select(x=>$"{x.Id} · {(x.Pinned?"PIN · ":"")}{x.Title} · {x.Category} · versions {x.Versions.Count} · tasks {string.Join(',',x.TaskIds)}").ToArray(),
        "focus"=>runtime.Focus.State.History.Cast<FocusSession>().Append(runtime.Focus.State.Active).Where(x=>x is not null).Select(x=>$"{x!.Id} · {x.Phase} · {x.WorkMinutes} min · cycle {x.Cycle} · completed {x.Completed}").ToArray(),
        "clipboard"=>runtime.Clipboard.Entries.Where(x=>!x.Deleted).Select(x=>$"{x.Id} · {x.Category} · {x.Text} · pinned {x.Pinned}").ToArray(),
        "text-tools"=>[$"Operation: {textPreview?.Operation}",$"Before: {textPreview?.Before}",$"After: {textPreview?.After}",$"Statistics: {textPreview?.Statistics}"],
        "files"=>runtime.Files.Search("").Select(x=>$"{x.Id} · {x.Path} · {x.Size} bytes · {x.Category} · {x.ContentHash[..12]}").ToArray(),
        "launcher"=>runtime.Launcher.Search("").Select(x=>$"{x.Id} · {x.Kind} · {x.Title} · allowed {x.Allowed} · favorite {x.Favorite}").ToArray(),
        "system"=>runtime.System.Alerts.Select(x=>$"{x.Key} · {x.Severity} · {x.Recommendation}").DefaultIfEmpty("Threshold alerts: none").ToArray(),
        _=>runtime.Briefing.Build("day",runtime.Simulation.Clock.NowMs).Sections.SelectMany(x=>x.Items.Prepend("["+x.Title+"]")).ToArray()
    };
    private IReadOnlyList<(string Text,string Action)> Actions(string section)=>section switch
    {
        "workspaces"=>[("Switch first","workspace.switch")],"tasks"=>[("Complete first","task.complete")],"notes"=>[("Pin first","note.pin")],
        "focus"=>[("Start Pomodoro","focus.start"),("Complete","focus.complete")],"clipboard"=>[("Toggle opt-in","clipboard.toggle")],
        "text-tools"=>[("Preview + apply","text.preview")],"files"=>[("Dry-run organize","files.organize")],
        "launcher"=>[("Execute first Mock","launcher.execute")],"system"=>[("Synthetic high load","system.evaluate")],_=>[("Refresh","briefing.refresh")]
    };
    private static UiComponent Label(string id,string text,float x,float y,float width)=>new(){Id=id,Kind=UiComponentKind.Label,TextKey=text,X=x,Y=y,Width=width,Height=30};
    private static UiComponent Button(string id,string text,float x,float y,float width,string action)=>new(){Id=id,Kind=UiComponentKind.Button,TextKey=text,X=x,Y=y,Width=width,Height=38,Interactive=true,Command=new("dev6."+id,UiCommandType.QuickAction,action)};
}

public sealed record ProductivityEvidenceEntry(string Id,string File,int Width,int Height,int Operations,int InteractiveOperations,int NonBackgroundPixels,string ThemeId,string Sha256,bool HitTestPassed,bool DiagnosticsPassed);
public sealed record ProductivityEvidenceManifest(int Version,string Renderer,string Evidence,IReadOnlyList<ProductivityEvidenceEntry> Files);

public static class ProductivityEvidenceGenerator
{
    public static ProductivityEvidenceManifest Generate(string outputDirectory)
    {
        string directory=Path.GetFullPath(outputDirectory);Directory.CreateDirectory(directory);using var runtime=new ProductivityRuntime(8606);
        var work=runtime.Workspaces.Create("Разработка","work","project-dev6","work");
        var task=runtime.Tasks.Add(new(){Text="Проверить DEV6",WorkspaceId=work.Id,ProjectId="project-dev6",Priority=4,DueAtMs=3_600_000,EstimatedMinutes=25},0);
        var note=runtime.Notes.FromTemplate("technical","DEV6 evidence",0,work.Id,"project-dev6");runtime.Notes.LinkTask(note.Id,task.Id,"project-dev6");runtime.Notes.Pin(note.Id,true);
        runtime.Clipboard.HistoryEnabled=true;runtime.Clipboard.AddSynthetic("Synthetic safe clipboard text","evidence",0);
        string hash=StableHash.OfText("same-content");runtime.Files.Add(new(){Id="a",Path="/synthetic/inbox/a.txt",Size=12,ContentHash=hash,Category="documents"});runtime.Files.Add(new(){Id="b",Path="/synthetic/inbox/b.txt",Size=12,ContentHash=hash,Category="documents"});
        runtime.Launcher.AllowApplication("synthetic-editor","Synthetic Editor");runtime.Launcher.RegisterWorkspace(work.Id);
        runtime.System.Evaluate(new(90,1200,60,3,15,"balanced",.8,4),0);runtime.System.Evaluate(runtime.System.Current,0);
        using var view=new ProductivityInterface(runtime);var renderer=new OfflineRenderer();var diagnostics=new UiDiagnostics();var files=new List<ProductivityEvidenceEntry>();
        foreach(string id in ProductivityInterfaceSections.All)
        {
            var document=view.Document(id);var frame=renderer.Render(document,view.Themes.Current,DpiLevel.Dpi100);var report=diagnostics.Analyze(document,frame,commands:view.Ui);
            if(!report.Success)throw new InvalidDataException(id+": "+string.Join(';',report.Issues.Where(x=>x.Severity=="Error").Select(x=>x.Code+":"+x.ComponentId)));
            var target=frame.Operations.LastOrDefault(x=>x.Interactive&&x.Enabled);bool hit=target is null||frame.HitTest(target.HitArea.Center)?.ComponentId==target.ComponentId;if(!hit)throw new InvalidDataException("Productivity UI hit test failed "+id);
            string file=id+".png",path=Path.Combine(directory,file);frame.SavePng(path);int nonBackground=frame.CountNonBackgroundPixels();if(nonBackground<=100)throw new InvalidDataException("Empty productivity preview "+id);
            files.Add(new(id,file,frame.Width,frame.Height,frame.Operations.Count,report.InteractiveOperations,nonBackground,view.Themes.CurrentId,Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant(),hit,true));
        }
        var manifest=new ProductivityEvidenceManifest(1,"Existing OfflineRenderer RGBA + PNG","Actual ProductivityRuntime state and synthetic operations; not interactive screenshots",files);
        File.WriteAllText(Path.Combine(directory,"manifest.json"),JsonSerializer.Serialize(manifest,new JsonSerializerOptions{WriteIndented=true}));return manifest;
    }
}
