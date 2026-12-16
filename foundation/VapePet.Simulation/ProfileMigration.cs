using System.Text.Json;
using System.Text.Json.Nodes;
using VapePet.Core;

namespace VapePet.Simulation;

public sealed record MigrationReport(bool Success,string Status,int SourceVersion,int TargetVersion,string BackupPath,
    IReadOnlyList<string> Changes,IReadOnlyList<string> PreservedUnknownFields,string? Error=null);
public sealed record MigrationMap(string Source,string Target,string Rule,bool RequiresIntegrationVerification);

public sealed class SyntheticProfileMigrator
{
    private static readonly JsonSerializerOptions Json=new(){WriteIndented=true};
    private readonly string path;
    public SyntheticProfileMigrator(string path)=>this.path=Path.GetFullPath(path);
    public bool CanSave { get;private set; }=true;
    public bool InjectFailureBeforeCommit { get;set; }
    public MigrationReport Inspect(string json)
    {
        try
        {
            if(JsonNode.Parse(json) is not JsonObject root)throw new InvalidDataException("Profile must be a JSON object");
            int version=Version(root);
            if(version>2){CanSave=false;return new(false,"UnsupportedVersion",version,2,path+".bak",[],[],"Refusing to overwrite newer unknown schema");}
            if(version<1){return new(false,"Invalid",version,2,path+".bak",[],[],"Missing or unsupported source version");}
            var validation=Validate(root);if(validation is not null)return new(false,"Invalid",version,2,path+".bak",[],[],validation);
            var migrated=Migrate(root,out var changes,out var unknown);return new(true,"DryRun",version,2,path+".bak",changes,unknown);
        }
        catch(Exception ex)when(ex is JsonException or InvalidDataException or FormatException){return new(false,"Invalid",0,2,path+".bak",[],[],ex.Message);}
    }
    public MigrationReport MigrateFile()
    {
        byte[]? original=null;
        try
        {
            if(!File.Exists(path))return new(false,"Missing",0,2,path+".bak",[],[],"Synthetic profile does not exist");
            original=File.ReadAllBytes(path);if(original.Length>2_097_152)return new(false,"TooLarge",0,2,path+".bak",[],[],"Profile exceeds 2 MiB");
            var report=Inspect(System.Text.Encoding.UTF8.GetString(original));if(!report.Success)return report;
            var root=JsonNode.Parse(original)?.AsObject()!;var migrated=Migrate(root,out var changes,out var unknown);
            WriteAtomic(path+".bak",original);if(InjectFailureBeforeCommit){InjectFailureBeforeCommit=false;throw new IOException("Injected migration failure before commit");}
            WriteAtomic(path,JsonSerializer.SerializeToUtf8Bytes(migrated,Json));return new(true,"Migrated",report.SourceVersion,2,path+".bak",changes,unknown);
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            if(original is not null&&File.Exists(path+".bak"))try{WriteAtomic(path,original);}catch(IOException){return new(false,"RollbackFailed",0,2,path+".bak",[],[],ex.Message);}
            return new(false,"RolledBack",0,2,path+".bak",[],[],ex.Message);
        }
    }
    public MigrationReport Rollback()
    {
        try
        {
            if(!File.Exists(path+".bak"))return new(false,"BackupMissing",0,1,path+".bak",[],[],"No backup available");
            var backup=File.ReadAllBytes(path+".bak");var report=Inspect(System.Text.Encoding.UTF8.GetString(backup));
            if(report.SourceVersion>2||report.Status=="Invalid")return new(false,"InvalidBackup",0,1,path+".bak",[],[],report.Error);
            WriteAtomic(path,backup);CanSave=true;return new(true,"RolledBack",report.SourceVersion,report.SourceVersion,path+".bak",["Restored exact pre-migration bytes"],[]);
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or JsonException){return new(false,"RollbackFailed",0,1,path+".bak",[],[],ex.Message);}
    }
    private static JsonObject Migrate(JsonObject source,out IReadOnlyList<string> changes,out IReadOnlyList<string> unknown)
    {
        var copy=JsonNode.Parse(source.ToJsonString())!.AsObject();var changeList=new List<string>();
        if(Version(copy)==1)
        {
            copy["Version"]=2;changeList.Add("Version 1 -> 2");
            if(copy["Pet"] is JsonObject pet)
            {
                if(pet["Name"] is not null&&pet["DisplayName"] is null){pet["DisplayName"]=pet["Name"]!.GetValue<string>();changeList.Add("Pet.Name -> Pet.DisplayName");}
                pet.Remove("Name");
            }
            if(copy["Preferences"] is null){copy["Preferences"]=new JsonObject();changeList.Add("Added empty Preferences object");}
        }
        string[] known=["Version","Pet","Emotions","Personality","Memory","Preferences","Extensions"];
        unknown=copy.Select(x=>x.Key).Where(x=>!known.Contains(x,StringComparer.Ordinal)).Order(StringComparer.Ordinal).ToArray();
        changes=changeList;return copy;
    }
    private static string? Validate(JsonObject root)
    {
        if(root["Pet"] is not null&&root["Pet"] is not JsonObject)return "Pet must be an object";
        if(root["Pet"] is JsonObject pet&&pet["Name"] is {} name&&
            (name is not JsonValue nameValue||!nameValue.TryGetValue<string>(out _)))return "Pet.Name must be a string";
        if(root["Emotions"] is JsonObject emotions)foreach(var pair in emotions)
        {
            if(pair.Value is not JsonValue value||!value.TryGetValue<double>(out double number)||!double.IsFinite(number)||number<0||number>1)return "Emotion values must be finite numbers in 0..1";
        }
        return null;
    }
    private static int Version(JsonObject root) =>
        root["Version"] is JsonValue value&&value.TryGetValue<int>(out int version) ? version : 0;
    private static void WriteAtomic(string target,byte[] bytes)
    {
        string? directory=Path.GetDirectoryName(target);if(!string.IsNullOrEmpty(directory))Directory.CreateDirectory(directory);string temp=target+".tmp";
        using(var stream=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None)){stream.Write(bytes);stream.Flush(true);}File.Move(temp,target,true);
    }
    public static IReadOnlyList<MigrationMap> IntegrationMap()=>
    [
        new("RC2 pet identity (unverified)","Foundation Personality.Preset","Explicit mapping only after reading documented real schema",true),
        new("RC2 emotion values (unverified)","TwinStateData.Emotions","Validate finite normalized values; retain unknown source fields",true),
        new("RC2 saved preferences (unverified)","MemoryDocument + LearningDocument","Do not infer learned preference from one observation",true),
        new("Foundation synthetic v1 Pet.Name","Foundation synthetic v2 Pet.DisplayName","Verified only for synthetic schema",false),
        new("Foundation synthetic unknown fields","Same JSON path","Preserve JSON node verbatim where schema remains valid",false)
    ];
}
