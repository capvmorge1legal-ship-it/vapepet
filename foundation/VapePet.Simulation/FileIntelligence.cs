using VapePet.Core;

namespace VapePet.Simulation;

public sealed class VirtualFileEntry
{
    public string Id { get;set; }=""; public string Path { get;set; }=""; public string Extension { get;set; }="";
    public long Size { get;set; } public string ContentHash { get;set; }=""; public string Category { get;set; }="other"; public long ModifiedAtMs { get;set; }
}
public sealed record VirtualFileMove(string FileId,string From,string To,string Status);
public sealed class VirtualFilePlan
{
    public string Id { get;set; }=""; public string Kind { get;set; }=""; public List<VirtualFileMove> Moves { get;set; }=[];
    public List<string> Conflicts { get;set; }=[]; public bool Applied { get;set; } public bool Undone { get;set; }
}

/// <summary>Dry-run organization of an in-memory catalog. No physical filesystem APIs; virtual mutations require CapabilityBroker.</summary>
public sealed class FileIntelligence
{
    private readonly CapabilityBroker broker;private readonly Dictionary<string,VirtualFilePlan> plans=new(StringComparer.Ordinal);private long nextId;
    public FileIntelligence(CapabilityBroker broker)=>this.broker=broker;
    public List<VirtualFileEntry> Files { get; }=[];
    public OperationResult Add(VirtualFileEntry file)
    {
        if(string.IsNullOrWhiteSpace(file.Id)||file.Id.Length>80||string.IsNullOrWhiteSpace(file.Path)||file.Path.Length>500||file.Size<0||file.ContentHash.Length!=64||
            Files.Count>=2048||Files.Any(x=>x.Id==file.Id||x.Path.Equals(file.Path,StringComparison.OrdinalIgnoreCase)))return OperationResult.Fail("Virtual file invalid or duplicate path");
        file.Extension=System.IO.Path.GetExtension(file.Path).ToLowerInvariant();Files.Add(file);return OperationResult.Ok();
    }
    public IReadOnlyList<VirtualFileEntry> Search(string name,string extension="",string sort="name")=>Files
        .Where(x=>(name.Length==0||System.IO.Path.GetFileName(x.Path).Contains(name,StringComparison.OrdinalIgnoreCase))&&(extension.Length==0||x.Extension==extension))
        .OrderBy(x=>sort=="size"?x.Size:sort=="modified"?x.ModifiedAtMs:0).ThenBy(x=>x.Path,StringComparer.OrdinalIgnoreCase).ToArray();
    public IReadOnlyList<IReadOnlyList<VirtualFileEntry>> DuplicateCandidates()=>Files.Where(x=>x.Size>0).GroupBy(x=>x.Size+"|"+x.ContentHash,StringComparer.Ordinal)
        .Where(x=>x.Count()>1).Select(x=>(IReadOnlyList<VirtualFileEntry>)x.OrderBy(y=>y.Path,StringComparer.OrdinalIgnoreCase).ToArray()).ToArray();
    public VirtualFilePlan PreviewRename(string id,string newName)
    {
        var file=Files.FirstOrDefault(x=>x.Id==id)??throw new InvalidDataException("Virtual file not found");ValidateName(newName);
        string target=System.IO.Path.Combine(System.IO.Path.GetDirectoryName(file.Path)??"",newName);var plan=Plan("rename",new(file.Id,file.Path,target,"DryRun"));
        CheckConflict(plan,target,file.Id);return plan;
    }
    public VirtualFilePlan PreviewOrganization()
    {
        var plan=new VirtualFilePlan{Id="file-plan-"+(++nextId),Kind="organize"};
        foreach(var file in Files){string target="/synthetic/"+file.Category+"/"+System.IO.Path.GetFileName(file.Path);if(target!=file.Path)plan.Moves.Add(new(file.Id,file.Path,target,"DryRun"));}
        foreach(var move in plan.Moves)CheckConflict(plan,move.To,move.FileId);plans[plan.Id]=plan;return plan;
    }
    public OperationResult ApplyVirtual(string planId,IReadOnlyDictionary<string,string>? grants,long nowMs)
    {
        if(!plans.TryGetValue(planId,out var plan))return OperationResult.Fail("Virtual file plan not found");
        if(plan.Applied)return OperationResult.Fail("Virtual file plan already applied");if(plan.Conflicts.Count>0)return OperationResult.Fail("Virtual file plan has conflicts");
        if(!broker.AuthorizeAll(["filesystem.virtual"],grants,nowMs))return OperationResult.Fail("Unauthorized capability");
        for(int i=0;i<plan.Moves.Count;i++){var move=plan.Moves[i];var file=Files.First(x=>x.Id==move.FileId);plan.Moves[i]=move with{From=file.Path,Status="Applied"};file.Path=move.To;}
        plan.Applied=true;return OperationResult.Ok();
    }
    public OperationResult UndoVirtual(string planId,IReadOnlyDictionary<string,string>? grants,long nowMs)
    {
        if(!plans.TryGetValue(planId,out var plan)||!plan.Applied||plan.Undone)return OperationResult.Fail("No reversible virtual plan");
        if(!broker.AuthorizeAll(["filesystem.virtual"],grants,nowMs))return OperationResult.Fail("Unauthorized capability");
        if(plan.Moves.Any(x=>Files.Any(f=>f.Path.Equals(x.From,StringComparison.OrdinalIgnoreCase)&&f.Id!=x.FileId)))return OperationResult.Fail("Undo conflict");
        for(int i=plan.Moves.Count-1;i>=0;i--){var move=plan.Moves[i];Files.First(x=>x.Id==move.FileId).Path=move.From;}
        plan.Undone=true;return OperationResult.Ok();
    }
    private VirtualFilePlan Plan(string kind,VirtualFileMove move){var plan=new VirtualFilePlan{Id="file-plan-"+(++nextId),Kind=kind,Moves=[move]};plans[plan.Id]=plan;return plan;}
    private void CheckConflict(VirtualFilePlan plan,string target,string fileId)
    {if(Files.Any(x=>x.Id!=fileId&&x.Path.Equals(target,StringComparison.OrdinalIgnoreCase))||plan.Moves.Count(x=>x.To.Equals(target,StringComparison.OrdinalIgnoreCase))>1)plan.Conflicts.Add(target);}
    private static void ValidateName(string name){if(string.IsNullOrWhiteSpace(name)||name.Length>200||name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars())>=0||name is"."or"..")throw new InvalidDataException("Virtual filename invalid");}
}
