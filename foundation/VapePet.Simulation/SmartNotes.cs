using VapePet.Core;

namespace VapePet.Simulation;

public sealed class NoteDraft
{
    public string Title { get;set; }=""; public string Text { get;set; }=""; public string Category { get;set; }="general";
    public string WorkspaceId { get;set; }=""; public string ProjectId { get;set; }=""; public List<string> Tags { get;set; }=[];
}

/// <summary>Rich note metadata and versions on the existing CompanionNote records.</summary>
public sealed class SmartNotes
{
    private readonly CompanionEngine companion;
    public SmartNotes(CompanionEngine companion)=>this.companion=companion;
    public IReadOnlyList<CompanionNote> Notes=>companion.State.Notes;
    public CompanionNote Get(string id,bool includeDeleted=false)=>companion.State.Notes.FirstOrDefault(x=>x.Id==id&&(includeDeleted||!x.Deleted))??throw new InvalidDataException("Note not found");
    public static IReadOnlyDictionary<string,string> Templates()=>new Dictionary<string,string>(StringComparer.Ordinal)
    {
        ["meeting"]="# Рабочая встреча\n\nУчастники:\nПовестка:\nРешения:\nДействия:",
        ["shopping"]="# Список покупок\n\n- [ ] ",
        ["idea"]="# Идея\n\nПроблема:\nПредложение:\nСледующий шаг:",
        ["day-plan"]="# План дня\n\nГлавное:\n- [ ] \nПерерывы:",
        ["technical"]="# Техническая задача\n\nКонтекст:\nКритерии:\nПроверка:",
        ["project-diary"]="# Дневник проекта\n\nСделано:\nРешения:\nДальше:"
    };
    public CompanionNote Create(NoteDraft draft,long nowMs)
    {
        if(draft.Title.Length>300||draft.Category.Length>80||draft.WorkspaceId.Length>80||draft.ProjectId.Length>80||draft.Tags.Count>16||
            draft.Tags.Any(x=>string.IsNullOrWhiteSpace(x)||x.Length>40))throw new InvalidDataException("Note metadata invalid");
        var result=companion.AddNote(draft.Text,nowMs);if(!result.Success)throw new InvalidDataException(result.Error);
        var note=companion.State.Notes[^1];note.Title=draft.Title.Trim();note.Category=draft.Category.Trim();note.WorkspaceId=draft.WorkspaceId;
        note.ProjectId=draft.ProjectId;note.Tags=draft.Tags.Distinct(StringComparer.Ordinal).ToList();return note;
    }
    public CompanionNote FromTemplate(string template,string title,long nowMs,string workspaceId="",string projectId="")
    {
        if(!Templates().TryGetValue(template,out string? text))throw new InvalidDataException("Unknown note template");
        return Create(new(){Title=title,Text=text,Category=template,WorkspaceId=workspaceId,ProjectId=projectId},nowMs);
    }
    public OperationResult Update(string id,string text,long nowMs)
    {
        var note=Get(id);if(string.IsNullOrWhiteSpace(text)||text.Length>2000)return OperationResult.Fail("Note text invalid");
        note.Versions.Add(new(){TimeMs=nowMs,Text=note.Text});if(note.Versions.Count>32)note.Versions.RemoveAt(0);note.Text=text.Trim();return OperationResult.Ok();
    }
    public OperationResult RestoreVersion(string id,int versionIndex)
    {
        var note=Get(id);if(versionIndex<0||versionIndex>=note.Versions.Count)return OperationResult.Fail("Note version not found");note.Text=note.Versions[versionIndex].Text;return OperationResult.Ok();
    }
    public OperationResult Delete(string id,long nowMs){var note=Get(id);note.Deleted=true;note.DeletedAtMs=nowMs;return OperationResult.Ok();}
    public OperationResult Restore(string id){var note=Get(id,true);note.Deleted=false;note.DeletedAtMs=null;return OperationResult.Ok();}
    public OperationResult Pin(string id,bool pinned){Get(id).Pinned=pinned;return OperationResult.Ok();}
    public OperationResult LinkTask(string id,string taskId,string projectId="")
    {
        var note=Get(id);if(!companion.State.Tasks.Any(x=>x.Id==taskId))return OperationResult.Fail("Linked task not found");
        if(note.TaskIds.Count>=32)return OperationResult.Fail("Note task link limit");if(!note.TaskIds.Contains(taskId))note.TaskIds.Add(taskId);
        if(projectId.Length>0)note.ProjectId=projectId;return OperationResult.Ok();
    }
    public OperationResult LinkNote(string id,string otherId)
    {
        if(id==otherId)return OperationResult.Fail("Note self link rejected");var note=Get(id);Get(otherId);
        if(note.Links.Count>=32)return OperationResult.Fail("Note link limit");if(!note.Links.Contains(otherId))note.Links.Add(otherId);return OperationResult.Ok();
    }
    public IReadOnlyList<CompanionNote> Search(string query,string category="",string tag="",string workspaceId="",bool includeDeleted=false)
    {
        if(query.Length>300)throw new InvalidDataException("Note query too long");
        return companion.State.Notes.Where(x=>(includeDeleted||!x.Deleted)&&(query.Length==0||x.Title.Contains(query,StringComparison.OrdinalIgnoreCase)||x.Text.Contains(query,StringComparison.OrdinalIgnoreCase))&&
            (category.Length==0||x.Category==category)&&(tag.Length==0||x.Tags.Contains(tag))&&(workspaceId.Length==0||x.WorkspaceId==workspaceId))
            .OrderByDescending(x=>x.Pinned).ThenByDescending(x=>x.CreatedAtMs).ThenBy(x=>x.Id,StringComparer.Ordinal).ToArray();
    }
    public OperationResult PublishToKnowledge(string id,KnowledgeEngine knowledge)
    {
        var note=Get(id);return knowledge.Add(new(){Id="note-"+note.Id,Title=string.IsNullOrWhiteSpace(note.Title)?note.Id:note.Title,
            Source="note://"+note.Id,Text=note.Text,Metadata=new(){["workspace"]=note.WorkspaceId,["project"]=note.ProjectId,["note"]=note.Id}});
    }
}
