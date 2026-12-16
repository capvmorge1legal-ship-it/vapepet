using System.Text.Json;
using System.Text.Json.Nodes;
using VapePet.Core;

namespace VapePet.Simulation;

public sealed record CompatibilityPreview(bool Success,string Status,IReadOnlyList<string> DependencyOrder,IReadOnlyList<string> Changes,string Error);
public sealed record CompatibilityLoad(ExtensionStateDocument? Document,string Status,string? Error=null);

/// <summary>Extension-specific schema compatibility and safe synthetic persistence; Owner profile is never touched.</summary>
public sealed class CompatibilityEngine
{
    private readonly PackageEngine packages;
    public CompatibilityEngine(PackageEngine packages)=>this.packages=packages;
    public OperationResult Validate(VpetManifest manifest,int foundationVersion=PackageEngine.CurrentFoundationVersion)
        =>manifest.FormatVersion==1&&manifest.ContractVersion==1&&foundationVersion>=manifest.MinFoundationVersion&&foundationVersion<=manifest.MaxFoundationVersion?OperationResult.Ok():OperationResult.Fail("Foundation or contract version incompatible");
    public CompatibilityPreview PreviewUpdate(ExtensionManager manager,VpetPackage package)
    {
        var valid=packages.Validate(package);if(!valid.Success)return new(false,"Invalid",[],[],valid.Error??"Invalid");var existing=manager.Get(package.Manifest.Id);
        var changes=new List<string>();if(existing is not null)changes.Add($"{existing.Current.Manifest.Version} → {package.Manifest.Version}");else changes.Add("New extension");
        if(existing is not null&&VpetVersion.Compare(package.Manifest.Version,existing.Current.Manifest.Version)<=0)
            return new(false,"Incompatible",[],changes,"Update must increase package version");
        var preview=new ExtensionManager(packages,_=>OperationResult.Ok(),_=>OperationResult.Ok());
        foreach(var item in manager.Records.Where(x=>x.Current.Manifest.Id!=package.Manifest.Id))
            preview.Register(item.Current,0);
        preview.Register(package,0);
        var resolution=preview.Resolve(package.Manifest.Id);
        if(!resolution.Success)return new(false,"Incompatible",[],changes,resolution.Error);
        foreach(var dependent in manager.Records.Where(x=>x.Active&&x.Current.Manifest.Dependencies.Any(d=>d.Id==package.Manifest.Id)))
        {
            var graph=preview.Resolve(dependent.Current.Manifest.Id);
            if(!graph.Success)return new(false,"Incompatible",[],changes,graph.Error);
        }
        return new(true,"Preview",resolution.OrderedIds,changes,"");
    }
    public OperationResult MigrateManifest(JsonObject source,out VpetManifest? manifest)
    {
        manifest=null;try
        {
            int version=source["FormatVersion"]?.GetValue<int>()??0;if(version>1)return OperationResult.Fail("Newer extension schema is read-only");
            var json=JsonNode.Parse(source.ToJsonString())!.AsObject();json["FormatVersion"]=1;json["ContractVersion"]??=1;json["MinFoundationVersion"]??=5;json["MaxFoundationVersion"]??=5;
            json["Dependencies"]??=new JsonArray();json["Permissions"]??=new JsonArray();json["Resources"]??=new JsonArray();json["ContentSha256"]??="";
            manifest=JsonSerializer.Deserialize<VpetManifest>(json.ToJsonString());return manifest is null?OperationResult.Fail("Migration result empty"):OperationResult.Ok();
        }
        catch(Exception ex)when(ex is JsonException or InvalidOperationException or FormatException){return OperationResult.Fail("Manifest migration invalid: "+ex.Message);}
    }
}

public sealed class ExtensionCompatibilityStore
{
    private readonly string path;
    public ExtensionCompatibilityStore(string path)=>this.path=Path.GetFullPath(path);
    public bool CanSave { get;private set; }=true;
    public OperationResult Save(ExtensionStateDocument document)
    {
        if(!CanSave)return OperationResult.Fail("Refusing to overwrite newer extension state");
        try
        {
            string? directory=Path.GetDirectoryName(path);if(!string.IsNullOrEmpty(directory))Directory.CreateDirectory(directory);string json=JsonSerializer.Serialize(document),temp=path+".tmp";
            if(File.Exists(path))File.Copy(path,path+".bak",true);using(var stream=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None))
            {using var writer=new StreamWriter(stream);writer.Write(json);writer.Flush();stream.Flush(true);}File.Move(temp,path,true);return OperationResult.Ok();
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){return OperationResult.Fail(ex.Message);}
    }
    public CompatibilityLoad Load()
    {
        try
        {
            if(!File.Exists(path))return new(null,"Empty");try{return Read(path);}catch(JsonException)when(File.Exists(path+".bak")){return Read(path+".bak") with{Status="Recovered"};}
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException){return new(null,"Invalid",ex.Message);}
    }
    private CompatibilityLoad Read(string candidate)
    {
        if(new FileInfo(candidate).Length>8_388_608)throw new InvalidDataException("Extension state too large");var document=JsonSerializer.Deserialize<ExtensionStateDocument>(File.ReadAllText(candidate))??throw new JsonException("Empty state");
        if(document.Version>1){CanSave=false;return new(null,"UnsupportedVersion");}if(document.Version!=1)throw new InvalidDataException("State version invalid");return new(document,"Loaded");
    }
}
