using System.Security.Cryptography;
using System.Text.Json;
using VapePet.Core;

namespace VapePet.Simulation;

public static class ExtensionInterfaceSections
{
    public static readonly IReadOnlyList<string> All=["extensions","catalog","workflows","skills","rules","permissions","dependencies","diagnostics"];
}

/// <summary>Eight offline UiDocument projections over actual extension runtime state.</summary>
public sealed class ExtensionInterface : IDisposable
{
    private readonly ExtensionPlatformRuntime runtime;private readonly Dictionary<string,UiDocument> documents=new(StringComparer.Ordinal);private string language="ru",status="Synthetic / offline";
    public UiEngine Ui { get; }=new();public bool IsDisposed { get;private set; }public IReadOnlyDictionary<string,UiDocument> Documents=>documents;
    public ExtensionInterface(ExtensionPlatformRuntime runtime){this.runtime=runtime;Ui.Register(UiCommandType.QuickAction,Execute);Rebuild();}
    public UiDocument Document(string id)=>!IsDisposed&&documents.TryGetValue(id,out var document)?document:throw new InvalidDataException("Unknown extension UI section");
    public void Rebuild()
    {
        if(IsDisposed)return;documents.Clear();foreach(string id in ExtensionInterfaceSections.All)documents.Add(id,Build(id));
        foreach(var document in documents.Values){var valid=Ui.Validate(document);if(!valid.Success)throw new InvalidDataException(string.Join(';',valid.Errors));}
    }
    public OperationResult Execute(UiCommand command)
    {
        if(IsDisposed||command.Type!=UiCommandType.QuickAction||!command.Validate())return OperationResult.Fail("Invalid extension UI command");
        try
        {
            OperationResult result=command.Argument switch
            {
                "extensions.activate"=>ActivateFirst(),"extensions.deactivate"=>DeactivateFirst(),"catalog.preview"=>PreviewCatalog(),"workflows.preview"=>PreviewWorkflow(),
                "skills.preview"=>PreviewSkill(),"rules.toggle"=>ToggleRule(),"permissions.preview"=>PreviewPermissions(),"dependencies.resolve"=>ResolveDependencies(),
                "diagnostics.refresh"=>RefreshDiagnostics(),"ui.language"=>SwitchLanguage(),_=>OperationResult.Fail("Unknown extension UI action")
            };
            if(result.Success)Rebuild();return result;
        }
        catch(Exception ex)when(ex is InvalidDataException or InvalidOperationException){return OperationResult.Fail(ex.Message);}
    }
    public void Dispose(){IsDisposed=true;documents.Clear();}
    private OperationResult ActivateFirst(){var item=runtime.Extensions.Records.FirstOrDefault(x=>!x.Active);return item is null?OperationResult.Fail("All packages active"):runtime.Activate(item.Current.Manifest.Id,0);}
    private OperationResult DeactivateFirst(){var item=runtime.Extensions.Records.LastOrDefault(x=>x.Active&&x.Current.Manifest.Dependencies.Count==0&&!runtime.Extensions.Records.Any(y=>y.Active&&y.Current.Manifest.Dependencies.Any(d=>d.Id==x.Current.Manifest.Id)));return item is null?OperationResult.Fail("No independently active package"):runtime.Deactivate(item.Current.Manifest.Id,0);}
    private OperationResult PreviewCatalog(){var item=runtime.Catalog.Search().FirstOrDefault()??throw new InvalidDataException("Catalog empty");status=runtime.Catalog.Preview(item.Id).Compatibility;return OperationResult.Ok();}
    private OperationResult PreviewWorkflow(){var item=runtime.Workflows.Workflows.FirstOrDefault()??throw new InvalidDataException("No workflows");status=string.Join(" → ",runtime.Workflows.Preview(item.Id).OrderedSteps);return OperationResult.Ok();}
    private OperationResult PreviewSkill(){var item=runtime.SkillBuilder.Skills.FirstOrDefault()??throw new InvalidDataException("No custom skills");status=item.Name+": "+item.ExpectedResult;return OperationResult.Ok();}
    private OperationResult ToggleRule(){var item=runtime.Rules.Rules.FirstOrDefault()??throw new InvalidDataException("No rules");runtime.Rules.SetEnabled(item.Id,!item.Enabled);return OperationResult.Ok();}
    private OperationResult PreviewPermissions(){var item=runtime.Extensions.Records.FirstOrDefault()??throw new InvalidDataException("No packages");status=string.Join("; ",runtime.Permissions.Preview(item.Current.Manifest.Id,item.Current.Manifest.Permissions).Select(x=>x.Operation));return OperationResult.Ok();}
    private OperationResult ResolveDependencies(){var item=runtime.Extensions.Records.LastOrDefault()??throw new InvalidDataException("No packages");var resolved=runtime.Extensions.Resolve(item.Current.Manifest.Id);status=resolved.Success?string.Join(" → ",resolved.OrderedIds):resolved.Error;return resolved.Success?OperationResult.Ok():OperationResult.Fail(resolved.Error);}
    private OperationResult RefreshDiagnostics(){status=$"Packages {runtime.Extensions.Records.Count}; content {runtime.Content.Clips.Count+runtime.Content.Appearances.Count}; audit {runtime.Permissions.AuditLog.Count}";return OperationResult.Ok();}
    private OperationResult SwitchLanguage(){language=language=="ru"?"en":"ru";return OperationResult.Ok();}
    private UiDocument Build(string section)
    {
        var root=new UiComponent{Id="dev7-root-"+section,Kind=UiComponentKind.Card,TextKey=Title(section),SecondaryTextKey="FOUNDATION DEV7 · DECLARATIVE / OFFLINE",Width=960,Height=640,Padding=12};
        root.Children.Add(Label(section+"-summary",Summary(section),24,58,912));root.Children.Add(new UiComponent{Id=section+"-list",Kind=UiComponentKind.List,Items=Rows(section).DefaultIfEmpty(language=="ru"?"Нет записей":"No records").ToList(),X=24,Y=112,Width=912,Height=352,Role="scrollable"});
        root.Children.Add(Label(section+"-status",status,24,474,912));root.Children.Add(Button(section+"-language",language=="ru"?"EN":"RU",24,530,100,"ui.language"));int index=0;
        foreach(string action in Actions(section))root.Children.Add(Button(section+"-action-"+index,ActionText(action),140+index++*255,530,240,action));
        return new(){Id="dev7-"+section,Width=960,Height=640,ThemeId=runtime.Themes.CurrentId,Language=language,Roots=[root]};
    }
    private string Title(string section)=>(language,section) switch
    {
        ("ru","extensions")=>"Менеджер дополнений",("ru","catalog")=>"Локальный каталог",("ru","workflows")=>"Конструктор автоматизации",("ru","skills")=>"Конструктор навыков",
        ("ru","rules")=>"Редактор правил",("ru","permissions")=>"Разрешения",("ru","dependencies")=>"Зависимости",("ru","diagnostics")=>"Диагностика дополнений",
        ("en","extensions")=>"Extension manager",("en","catalog")=>"Local catalog",("en","workflows")=>"Workflow builder",("en","skills")=>"Skill builder",
        ("en","rules")=>"Event rules",("en","permissions")=>"Permissions",("en","dependencies")=>"Dependencies",_=>"Extension diagnostics"
    };
    private string Summary(string section)=>section switch
    {
        "extensions"=>$"Installed {runtime.Extensions.Records.Count}; active {runtime.Extensions.Records.Count(x=>x.Active)}; no executable code",
        "catalog"=>$"Local packages {runtime.Catalog.Search().Count}; categories {runtime.Catalog.Categories.Count}; network NOT USED",
        "workflows"=>$"Workflows {runtime.Workflows.Workflows.Count}; active runs {runtime.Workflows.ActiveCount}; bounded transitions 512",
        "skills"=>$"Custom skills {runtime.SkillBuilder.Skills.Count}; built-in operations only; total registry {runtime.Simulation.Skills.Catalog.Count}",
        "rules"=>$"Rules {runtime.Rules.Rules.Count}; enabled {runtime.Rules.Rules.Count(x=>x.Enabled)}; journal {runtime.Rules.Journal.Count}",
        "permissions"=>$"Owner-bound audit {runtime.Permissions.AuditLog.Count}; active operations {runtime.Permissions.Active.Count}; activation grants none",
        "dependencies"=>$"Registered dependency edges {runtime.Extensions.Records.Sum(x=>x.Current.Manifest.Dependencies.Count)}; version ranges validated",
        _=>$"Themes {runtime.Themes.Catalog.Count}; custom widgets {runtime.Ai.Widgets.CustomCatalog.Count}; clips {runtime.Content.Clips.Count}; appearances {runtime.Content.Appearances.Count}"
    };
    private IReadOnlyList<string> Rows(string section)=>section switch
    {
        "extensions"=>runtime.Extensions.Records.Select(x=>$"{x.Current.Manifest.Id} · {x.Current.Manifest.Version} · {x.Status} · resources {x.Current.Manifest.Resources.Count}").ToArray(),
        "catalog"=>runtime.Catalog.Search().Select(x=>$"{x.Name} · {x.Category} · {x.Version} · {(x.Active?"ACTIVE":"available")} · {x.Permissions.Count} permissions").ToArray(),
        "workflows"=>runtime.Workflows.Workflows.Select(x=>$"{x.Id} · {x.Title} · steps {x.Steps.Count} · owner {x.ExtensionId}").Concat(runtime.Workflows.Journal.TakeLast(4).Select(x=>$"{x.StepId} · {x.Status} · {x.Detail}")).ToArray(),
        "skills"=>runtime.SkillBuilder.Skills.Select(x=>$"{x.Id} · {x.Name} · actions {x.Actions.Count} · commands {string.Join(", ",x.Commands)}").ToArray(),
        "rules"=>runtime.Rules.Rules.Select(x=>$"{x.Id} · {x.Trigger} → {x.WorkflowId} · P{x.Priority} · enabled {x.Enabled}").Concat(runtime.Rules.Journal.TakeLast(3).Select(x=>$"{x.RuleId} · {x.Status}")).ToArray(),
        "permissions"=>runtime.Extensions.Records.SelectMany(x=>runtime.Permissions.Preview(x.Current.Manifest.Id,x.Current.Manifest.Permissions).Take(3).Select(p=>$"{p.Subject} · {p.Operation} · sensitive {p.Sensitive}")).ToArray(),
        "dependencies"=>runtime.Extensions.Records.Select(x=>{var d=runtime.Extensions.Resolve(x.Current.Manifest.Id);return $"{x.Current.Manifest.Id} · {(d.Success?string.Join(" → ",d.OrderedIds):d.Error)}";}).ToArray(),
        _=>runtime.Extensions.History.TakeLast(12).Reverse().Select(x=>$"{x.Id} · {x.Action} · {(x.Success?"OK":"FAIL")} · {x.Detail}").ToArray()
    };
    private IReadOnlyList<string> Actions(string section)=>section switch{"extensions"=>["extensions.activate","extensions.deactivate"],"catalog"=>["catalog.preview"],"workflows"=>["workflows.preview"],"skills"=>["skills.preview"],"rules"=>["rules.toggle"],"permissions"=>["permissions.preview"],"dependencies"=>["dependencies.resolve"],_=>["diagnostics.refresh"]};
    private string ActionText(string action)=>(language=="ru"?action.Split('.')[1] switch{"activate"=>"Активировать","deactivate"=>"Деактивировать","preview"=>"Просмотр","toggle"=>"Вкл./выкл.","resolve"=>"Разрешить зависимости","refresh"=>"Обновить",_=>action}:action.Split('.')[1]);
    private static UiComponent Label(string id,string text,float x,float y,float width)=>new(){Id=id,Kind=UiComponentKind.Label,TextKey=text,X=x,Y=y,Width=width,Height=30};
    private static UiComponent Button(string id,string text,float x,float y,float width,string action)=>new(){Id=id,Kind=UiComponentKind.Button,TextKey=text,X=x,Y=y,Width=width,Height=38,Interactive=true,Command=new("dev7."+id,UiCommandType.QuickAction,action)};
}

public sealed record ExtensionEvidenceEntry(string Id,string File,int Width,int Height,int Operations,int InteractiveOperations,int NonBackgroundPixels,string ThemeId,string Sha256,bool HitTestPassed,bool DiagnosticsPassed);
public sealed record ExtensionEvidenceManifest(int Version,string Renderer,string Evidence,IReadOnlyList<ExtensionEvidenceEntry> Files);
public static class ExtensionEvidenceGenerator
{
    public static ExtensionEvidenceManifest Generate(string outputDirectory)
    {
        string directory=Path.GetFullPath(outputDirectory);Directory.CreateDirectory(directory);using var runtime=new ExtensionPlatformRuntime(8727);
        foreach(var package in Dev7PackageFactory.All()){var result=runtime.ApplyPackage(package,0);if(!result.Success)throw new InvalidDataException(result.Error);}
        using var view=new ExtensionInterface(runtime);var renderer=new OfflineRenderer();var diagnostics=new UiDiagnostics();var files=new List<ExtensionEvidenceEntry>();
        foreach(string id in ExtensionInterfaceSections.All)
        {
            var document=view.Document(id);var frame=renderer.Render(document,runtime.Themes.Current,DpiLevel.Dpi100);var report=diagnostics.Analyze(document,frame,commands:view.Ui);
            if(!report.Success)throw new InvalidDataException(id+": "+string.Join(';',report.Issues.Where(x=>x.Severity=="Error").Select(x=>x.Code+":"+x.ComponentId)));
            var target=frame.Operations.LastOrDefault(x=>x.Interactive&&x.Enabled);bool hit=target is null||frame.HitTest(target.HitArea.Center)?.ComponentId==target.ComponentId;if(!hit)throw new InvalidDataException("Extension UI hit test failed");
            string file=id+".png",path=Path.Combine(directory,file);frame.SavePng(path);int pixels=frame.CountNonBackgroundPixels();if(pixels<=100)throw new InvalidDataException("Empty extension preview");
            files.Add(new(id,file,frame.Width,frame.Height,frame.Operations.Count,report.InteractiveOperations,pixels,runtime.Themes.CurrentId,Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant(),hit,true));
        }
        var manifest=new ExtensionEvidenceManifest(1,"Existing OfflineRenderer RGBA + PNG","Actual ExtensionPlatformRuntime state; synthetic offline previews, not interactive screenshots",files);
        File.WriteAllText(Path.Combine(directory,"manifest.json"),JsonSerializer.Serialize(manifest,new JsonSerializerOptions{WriteIndented=true}));return manifest;
    }
}
