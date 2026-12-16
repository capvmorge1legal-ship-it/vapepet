using System.Text.Json;
using VapePet.Core;

namespace VapePet.Memory;

public sealed record MemoryLoadResult(MemoryDocument? Document,string Status,string? Error=null);
public sealed class MemoryStore
{
    private static readonly JsonSerializerOptions Json=new(){WriteIndented=true};
    private readonly string path;
    public MemoryStore(string path)=>this.path=Path.GetFullPath(path??throw new ArgumentNullException(nameof(path)));
    public string Status { get; private set; }="Empty";
    public bool CanSave => Status!="UnsupportedVersion";
    public MemoryLoadResult Load()
    {
        try
        {
            if(!File.Exists(path)){Status="Empty";return new(null,Status);}
            var result=Read(path);
            if(result.Document is not null){Status="Loaded";return result with{Status=Status};}
            if(result.Status=="UnsupportedVersion"){Status=result.Status;return result with{Status=Status};}
            string backup=path+".bak";
            if(File.Exists(backup))
            {
                var recovered=Read(backup);
                if(recovered.Document is not null){Status="Recovered";return recovered with{Status=Status};}
            }
            Status=result.Status;return result with{Status=Status};
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){Status="IOError";return new(null,Status,ex.Message);}
    }
    private static MemoryLoadResult Read(string candidate)
    {
        try
        {
            var info=new FileInfo(candidate);if(info.Length>FoundationBudgets.MemoryFileBytes)return new(null,"Invalid","Memory file too large");
            var document=JsonSerializer.Deserialize<MemoryDocument>(File.ReadAllText(candidate));
            if(document is null)return new(null,"Invalid","Empty JSON");
            if(document.Version>1||document.Schema!="vapepet.memory/1")return new(null,"UnsupportedVersion");
            if(document.Version<1)return new(null,"Invalid","Unsupported old schema");
            return new(document,"Loaded");
        }
        catch(Exception ex)when(ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException){return new(null,"Invalid",ex.Message);}
    }
    public OperationResult Save(MemoryDocument document)
    {
        if(!CanSave)return OperationResult.Fail("Refusing to overwrite a newer memory schema");
        try
        {
            string? directory=Path.GetDirectoryName(path);if(!string.IsNullOrEmpty(directory))Directory.CreateDirectory(directory);
            string json=JsonSerializer.Serialize(document,Json);
            if(System.Text.Encoding.UTF8.GetByteCount(json)>FoundationBudgets.MemoryFileBytes)return OperationResult.Fail("Memory file exceeds budget");
            string temp=path+".tmp",backup=path+".bak";
            if(File.Exists(path))File.Copy(path,backup,true);
            using(var stream=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None))
            {using var writer=new StreamWriter(stream);writer.Write(json);writer.Flush();stream.Flush(true);}
            File.Move(temp,path,true);Status="Saved";return OperationResult.Ok();
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){Status="IOError";return OperationResult.Fail(ex.Message);}
        finally{if(File.Exists(path+".tmp"))try{File.Delete(path+".tmp");}catch(IOException){}}
    }
    public OperationResult Reset()
    {
        try{foreach(string file in new[]{path,path+".bak",path+".tmp"})if(File.Exists(file))File.Delete(file);Status="Empty";return OperationResult.Ok();}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){return OperationResult.Fail(ex.Message);}
    }
}
