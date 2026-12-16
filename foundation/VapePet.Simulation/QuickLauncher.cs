using System.Text.Json;
using VapePet.Core;

namespace VapePet.Simulation;

public enum QuickActionKind { Application,Shortcut,Skill,Workspace,Setting }
public sealed class QuickLaunchEntry
{
    public string Id { get;set; }=""; public string Title { get;set; }=""; public QuickActionKind Kind { get;set; }
    public string Target { get;set; }=""; public bool Allowed { get;set; } public bool Favorite { get;set; }
}
public sealed record QuickLaunchResult(string ExecutionId,string ActionId,string Status,bool Success,string Message);
public interface IMockApplicationLauncher { OperationResult Launch(string applicationId); }

/// <summary>Explicit allowlist only; records synthetic launches and never starts a process or shell.</summary>
public sealed class MockApplicationLauncher : IMockApplicationLauncher
{
    private readonly HashSet<string> allowed=new(StringComparer.Ordinal);
    public bool FailNext { get;set; } public int Calls { get;private set; } public List<string> Launches { get; }=[];
    public void Allow(string id)=>allowed.Add(id);
    public OperationResult Launch(string applicationId)
    {
        if(!allowed.Contains(applicationId))return OperationResult.Fail("Mock application is not allowed");
        if(FailNext){FailNext=false;return OperationResult.Fail("Synthetic adapter failure");}
        Calls++;if(Launches.Count<128)Launches.Add(applicationId);return OperationResult.Ok();
    }
}

/// <summary>Searches the existing CommandPalette plus typed quick actions with bounded dedup history.</summary>
public sealed class QuickLauncher
{
    private readonly Dictionary<string,QuickLaunchEntry> entries=new(StringComparer.Ordinal);private readonly Dictionary<string,QuickLaunchResult> completed=new(StringComparer.Ordinal);
    private readonly HashSet<string> cancelled=new(StringComparer.Ordinal);private readonly Queue<string> order=new();
    private readonly SkillEngine skills;private readonly WorkspaceManager workspaces;private readonly IMockApplicationLauncher launcher;
    public CommandPalette Palette { get; }
    public QuickLauncher(SkillEngine skills,PersonalizationEngine personalization,WorkspaceManager workspaces,IMockApplicationLauncher launcher)
    {this.skills=skills;this.workspaces=workspaces;this.launcher=launcher;Palette=new(skills,personalization);}
    public IReadOnlyCollection<QuickLaunchEntry> Entries=>entries.Values;
    public IReadOnlyCollection<QuickLaunchResult> History=>completed.Values;
    public OperationResult Register(QuickLaunchEntry entry)
    {
        if(string.IsNullOrWhiteSpace(entry.Id)||entry.Id.Length>100||string.IsNullOrWhiteSpace(entry.Title)||entry.Title.Length>200||entry.Target.Length>300||entries.Count>=256)return OperationResult.Fail("Quick action limits invalid");
        entries[entry.Id]=entry;return OperationResult.Ok();
    }
    public OperationResult AllowApplication(string id,string title)
    {
        if(launcher is not MockApplicationLauncher mock)return OperationResult.Fail("Unknown application adapter");mock.Allow(id);
        return Register(new(){Id="app."+id,Title=title,Kind=QuickActionKind.Application,Target=id,Allowed=true});
    }
    public OperationResult RegisterSkill(string skillId,string title)
    {
        if(skills.Catalog.All(x=>x.Id!=skillId))return OperationResult.Fail("Unknown skill");
        return Register(new(){Id="skill."+skillId,Title=title,Kind=QuickActionKind.Skill,Target=skillId,Allowed=true});
    }
    public OperationResult RegisterWorkspace(string workspaceId)
    {
        if(workspaces.Workspaces.All(x=>x.Id!=workspaceId))return OperationResult.Fail("Unknown workspace");
        return Register(new(){Id="workspace."+workspaceId,Title="Переключить рабочее пространство",Kind=QuickActionKind.Workspace,Target=workspaceId,Allowed=true});
    }
    public OperationResult RegisterShortcut(string id,string title,string targetActionId)
        =>Register(new(){Id=id,Title=title,Kind=QuickActionKind.Shortcut,Target=targetActionId,Allowed=true});
    public IReadOnlyList<QuickLaunchEntry> Search(string query)
    {
        if(query.Length>300)throw new InvalidDataException("Quick search query too long");
        var palette=Palette.Search(query,50).Select(x=>x.Id).ToHashSet(StringComparer.Ordinal);
        return entries.Values.Where(x=>query.Length==0||x.Id.Contains(query,StringComparison.OrdinalIgnoreCase)||x.Title.Contains(query,StringComparison.OrdinalIgnoreCase)||palette.Contains(x.Target))
            .OrderByDescending(x=>x.Favorite).ThenByDescending(x=>x.Id.StartsWith(query,StringComparison.OrdinalIgnoreCase)).ThenBy(x=>x.Id,StringComparer.Ordinal).Take(50).ToArray();
    }
    public QuickLaunchResult Execute(string executionId,string actionId,IReadOnlyDictionary<string,string>? grants,long nowMs)
    {
        if(completed.TryGetValue(executionId,out var previous))return previous with{Status="Duplicate",Message="Duplicate execution suppressed"};
        if(cancelled.Remove(executionId))return Remember(new(executionId,actionId,"Cancelled",false,"Execution cancelled"));
        if(!entries.TryGetValue(actionId,out var entry)||!entry.Allowed)return Remember(new(executionId,actionId,"Rejected",false,"Unknown or denied quick action"));
        var visited=new HashSet<string>(StringComparer.Ordinal){actionId};
        for(int depth=0;entry.Kind==QuickActionKind.Shortcut;depth++)
        {
            if(depth>=8||!visited.Add(entry.Target)||!entries.TryGetValue(entry.Target,out entry)||!entry.Allowed)
                return Remember(new(executionId,actionId,"Rejected",false,"Shortcut target missing, denied, cyclic or too deep"));
        }
        OperationResult result;
        switch(entry.Kind)
        {
            case QuickActionKind.Application:result=launcher.Launch(entry.Target);break;
            case QuickActionKind.Workspace:result=workspaces.Switch(entry.Target,nowMs);break;
            case QuickActionKind.Setting:result=workspaces.Personalization.Switch(entry.Target);break;
            case QuickActionKind.Skill:
                var parameters=new Dictionary<string,JsonElement>();var skill=skills.Invoke(entry.Target,parameters,grants:grants);result=skill.Success?OperationResult.Ok():OperationResult.Fail(skill.Error??"Skill rejected");break;
            default:result=OperationResult.Fail("Unsupported quick action");break;
        }
        return Remember(new(executionId,actionId,result.Success?"Executed":"Rejected",result.Success,result.Error??"Mock action completed"));
    }
    public bool Cancel(string executionId)=>!completed.ContainsKey(executionId)&&cancelled.Add(executionId);
    public bool Favorite(string id,bool value){if(!entries.TryGetValue(id,out var entry))return false;entry.Favorite=value;return true;}
    private QuickLaunchResult Remember(QuickLaunchResult result)
    {completed[result.ExecutionId]=result;order.Enqueue(result.ExecutionId);while(completed.Count>128&&order.TryDequeue(out string? id))completed.Remove(id);return result;}
}
