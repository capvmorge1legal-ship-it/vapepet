using System.Text.Json;
using VapePet.Core;
using VapePet.Memory;

namespace VapePet.Simulation;

public sealed class WorkSessionRecord { public long StartedAtMs { get;set; } public long? EndedAtMs { get;set; } public string Goal { get;set; }=""; }
public sealed class WorkspaceRecord
{
    public string Id { get;set; }=""; public string Name { get;set; }=""; public string Category { get;set; }="";
    public string ProjectId { get;set; }=""; public string PersonalizationProfile { get;set; }="custom";
    public List<string> TaskIds { get;set; }=[]; public List<string> NoteIds { get;set; }=[]; public List<string> Links { get;set; }=[];
    public List<string> Reminders { get;set; }=[]; public List<string> WidgetSet { get;set; }=[];
    public List<WorkSessionRecord> Sessions { get;set; }=[]; public List<string> History { get;set; }=[];
}
public sealed class WorkspaceDocument
{
    public int Version { get;set; }=1; public string ActiveWorkspaceId { get;set; }="";
    public List<WorkspaceRecord> Workspaces { get;set; }=[]; public PersonalizationDocument Personalization { get;set; }=new();
}

/// <summary>Workspace metadata bound to the existing PersonalizationEngine, Companion IDs and MemoryBank.</summary>
public sealed class WorkspaceManager
{
    private readonly CompanionEngine companion;private readonly MemoryBank memory;private long memoryEvent;
    public PersonalizationEngine Personalization { get;private set; }
    public List<WorkspaceRecord> Workspaces { get; }=[]; public string ActiveWorkspaceId { get;private set; }="";
    public WorkspaceManager(CompanionEngine companion,MemoryBank memory,PersonalizationEngine? personalization=null)
    {this.companion=companion;this.memory=memory;Personalization=personalization??new PersonalizationEngine();}
    public WorkspaceRecord Active=>Workspaces.FirstOrDefault(x=>x.Id==ActiveWorkspaceId)??throw new InvalidDataException("No active workspace");
    public WorkspaceRecord Create(string name,string category,string projectId,string profile="custom")
    {
        if(string.IsNullOrWhiteSpace(name)||name.Length>100||string.IsNullOrWhiteSpace(category)||category.Length>60||projectId.Length>80||Workspaces.Count>=32)
            throw new InvalidDataException("Workspace limits invalid");
        if(!Personalization.Profiles.ContainsKey(profile))throw new InvalidDataException("Unknown personalization profile");
        string id="workspace-"+StableHash.OfText(name+"|"+category+"|"+projectId+"|"+Workspaces.Count)[..16];
        if(Workspaces.Any(x=>x.Id==id))throw new InvalidDataException("Duplicate workspace");
        var workspace=new WorkspaceRecord{Id=id,Name=name.Trim(),Category=category.Trim(),ProjectId=projectId,PersonalizationProfile=profile,WidgetSet=Personalization.Profiles[profile].Widgets.ToList()};
        Workspaces.Add(workspace);if(ActiveWorkspaceId.Length==0)Switch(id,0);return workspace;
    }
    public OperationResult Switch(string id,long nowMs)
    {
        var next=Workspaces.FirstOrDefault(x=>x.Id==id);if(next is null)return OperationResult.Fail("Workspace not found");
        if(ActiveWorkspaceId.Length>0){var current=Active;var session=current.Sessions.LastOrDefault(x=>x.EndedAtMs is null);if(session is not null)session.EndedAtMs=nowMs;}
        var result=Personalization.Switch(next.PersonalizationProfile);if(!result.Success)return result;
        ActiveWorkspaceId=id;next.Sessions.Add(new(){StartedAtMs=nowMs,Goal=next.ProjectId});if(next.Sessions.Count>256)next.Sessions.RemoveAt(0);
        companion.State.Activity=(int)Math.Round(Personalization.Current.ActivityIntensity*4);companion.SetQuiet(Personalization.Current.WorkMode=="quiet"||Personalization.Current.Notifications.DoNotDisturb,nowMs);
        next.WidgetSet=Personalization.Current.Widgets.ToList();AddHistory(next,$"switched:{nowMs}");memory.Remember("workspace",id,"switched",nowMs,.2f,++memoryEvent);return OperationResult.Ok();
    }
    public OperationResult AttachTask(string workspaceId,string taskId)
    {
        var workspace=Workspaces.FirstOrDefault(x=>x.Id==workspaceId);if(workspace is null)return OperationResult.Fail("Workspace not found");
        if(!companion.State.Tasks.Any(x=>x.Id==taskId))return OperationResult.Fail("Task not found");
        if(workspace.TaskIds.Count>=64)return OperationResult.Fail("Workspace task limit");if(!workspace.TaskIds.Contains(taskId))workspace.TaskIds.Add(taskId);
        companion.State.Tasks.First(x=>x.Id==taskId).WorkspaceId=workspaceId;AddHistory(workspace,"task:"+taskId);return OperationResult.Ok();
    }
    public OperationResult AttachNote(string workspaceId,string noteId)
    {
        var workspace=Workspaces.FirstOrDefault(x=>x.Id==workspaceId);if(workspace is null)return OperationResult.Fail("Workspace not found");
        if(!companion.State.Notes.Any(x=>x.Id==noteId))return OperationResult.Fail("Note not found");
        if(workspace.NoteIds.Count>=128)return OperationResult.Fail("Workspace note limit");if(!workspace.NoteIds.Contains(noteId))workspace.NoteIds.Add(noteId);
        companion.State.Notes.First(x=>x.Id==noteId).WorkspaceId=workspaceId;AddHistory(workspace,"note:"+noteId);return OperationResult.Ok();
    }
    public string Export()
    {
        string json=JsonSerializer.Serialize(new WorkspaceDocument{ActiveWorkspaceId=ActiveWorkspaceId,Workspaces=Workspaces,Personalization=Personalization.Capture()},new JsonSerializerOptions{WriteIndented=true});
        if(System.Text.Encoding.UTF8.GetByteCount(json)>2_097_152)throw new InvalidDataException("Workspace export too large");return json;
    }
    public static WorkspaceManager Import(string json,CompanionEngine companion,MemoryBank memory)
    {
        if(json.Length>2_097_152)throw new InvalidDataException("Workspace import too large");
        WorkspaceDocument document;try{document=JsonSerializer.Deserialize<WorkspaceDocument>(json)??throw new InvalidDataException("Empty workspace document");}
        catch(JsonException ex){throw new InvalidDataException("Malformed workspace document",ex);}
        if(document.Version!=1||document.Workspaces.Count>32||document.Workspaces.Any(x=>string.IsNullOrWhiteSpace(x.Id)||x.History.Count>256||x.Sessions.Count>256)||
            document.Workspaces.Select(x=>x.Id).Distinct(StringComparer.Ordinal).Count()!=document.Workspaces.Count||!document.Workspaces.Any(x=>x.Id==document.ActiveWorkspaceId))
            throw new InvalidDataException("Workspace version or content invalid");
        var personalization=PersonalizationEngine.Import(JsonSerializer.Serialize(document.Personalization));var manager=new WorkspaceManager(companion,memory,personalization);
        manager.Workspaces.AddRange(document.Workspaces);manager.ActiveWorkspaceId=document.ActiveWorkspaceId;
        var switched=manager.Personalization.Switch(manager.Workspaces.First(x=>x.Id==manager.ActiveWorkspaceId).PersonalizationProfile);
        if(!switched.Success)throw new InvalidDataException(switched.Error);return manager;
    }
    public OperationResult Restore(string json)
    {
        try
        {
            var restored=Import(json,companion,memory);Personalization=restored.Personalization;Workspaces.Clear();Workspaces.AddRange(restored.Workspaces);
            ActiveWorkspaceId=restored.ActiveWorkspaceId;return OperationResult.Ok();
        }
        catch(InvalidDataException ex){return OperationResult.Fail(ex.Message);}
    }
    private static void AddHistory(WorkspaceRecord workspace,string entry){workspace.History.Add(entry);if(workspace.History.Count>256)workspace.History.RemoveAt(0);}
}
