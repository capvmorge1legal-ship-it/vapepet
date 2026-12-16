using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using VapePet.Core;

namespace VapePet.Simulation;

public sealed class PackageDependency
{
    public string Id { get;set;}="";public string MinVersion { get;set;}="1.0.0";public string MaxVersion { get;set;}="1.0.0";
}
public sealed class PackageResourceDescriptor
{
    public string Path { get;set;}="";public string Kind { get;set;}="";public string Sha256 { get;set;}="";public int ContractVersion { get;set;}=1;
}
public sealed class VpetManifest
{
    public int FormatVersion { get;set;}=1;public string Id { get;set;}="";public string Name { get;set;}="";public string Description { get;set;}="";
    public string Version { get;set;}="1.0.0";public string Author { get;set;}="Synthetic";public string Category { get;set;}="productivity";
    public int MinFoundationVersion { get;set;}=5;public int MaxFoundationVersion { get;set;}=5;public int ContractVersion { get;set;}=1;
    public List<PackageDependency> Dependencies { get;set;}=[];public List<string> Permissions { get;set;}=[];
    public List<PackageResourceDescriptor> Resources { get;set;}=[];public string ContentSha256 { get;set;}="";
}
public sealed class VpetPackage
{
    public VpetManifest Manifest { get;set;}=new();public Dictionary<string,string> Resources { get;set;}=new(StringComparer.Ordinal);
    public OperationResult AddResource(string path,string kind,string json,int contractVersion=1)
    {
        if(!PackageEngine.ValidResourcePath(path)||string.IsNullOrWhiteSpace(kind)||kind.Length>40||Encoding.UTF8.GetByteCount(json)>1_048_576)return OperationResult.Fail("Invalid package resource");
        try{using var document=JsonDocument.Parse(json);if(document.RootElement.ValueKind is not(JsonValueKind.Object or JsonValueKind.Array))return OperationResult.Fail("Resource JSON must be object or array");}
        catch(JsonException){return OperationResult.Fail("Resource JSON invalid");}
        Resources[path]=json;Manifest.Resources.RemoveAll(x=>string.Equals(x.Path,path,StringComparison.Ordinal));
        Manifest.Resources.Add(new(){Path=path,Kind=kind,Sha256=PackageEngine.Hash(Encoding.UTF8.GetBytes(json)),ContractVersion=contractVersion});PackageEngine.RefreshChecksum(this);return OperationResult.Ok();
    }
    public VpetPackage Clone()=>JsonSerializer.Deserialize<VpetPackage>(JsonSerializer.Serialize(this))??throw new InvalidDataException("Package clone failed");
}
public sealed record PackageResult(bool Success,string Status,VpetPackage? Package,string Error);
public sealed record PackageExtraction(string PackageId,string Directory,int Files,long Bytes);

/// <summary>Versioned declarative .vpetpack reader/writer. Checksums prove integrity, never publisher trust.</summary>
public sealed class PackageEngine
{
    public const int CurrentFoundationVersion=5;private const int MaxEntries=64,MaxCompressed=2_097_152,MaxUncompressed=8_388_608,MaxManifest=262_144;
    private static readonly JsonSerializerOptions Json=new(){WriteIndented=true,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow};
    public OperationResult Export(VpetPackage package,string path)
    {
        var valid=Validate(package);if(!valid.Success)return valid;
        try
        {
            string target=Path.GetFullPath(path);string? directory=Path.GetDirectoryName(target);if(!string.IsNullOrEmpty(directory))Directory.CreateDirectory(directory);
            string temp=target+".tmp";using(var stream=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None))using(var zip=new ZipArchive(stream,ZipArchiveMode.Create))
            {
                WriteEntry(zip,"manifest.json",JsonSerializer.SerializeToUtf8Bytes(package.Manifest,Json));
                foreach(var resource in package.Resources.OrderBy(x=>x.Key,StringComparer.Ordinal))WriteEntry(zip,resource.Key,Encoding.UTF8.GetBytes(resource.Value));
                stream.Flush(true);
            }
            File.Move(temp,target,true);return OperationResult.Ok();
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){return OperationResult.Fail(ex.Message);}
    }
    public PackageResult Import(string path)
    {
        try
        {
            var info=new FileInfo(Path.GetFullPath(path));if(!info.Exists||info.Length<=0||info.Length>MaxCompressed)return new(false,"Invalid",null,"Package missing or compressed size invalid");
            return Read(()=>new FileStream(info.FullName,FileMode.Open,FileAccess.Read,FileShare.Read));
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){return new(false,"Invalid",null,ex.Message);}
    }
    public PackageResult ImportBytes(byte[] bytes)
    {
        if(bytes.Length==0||bytes.Length>MaxCompressed)return new(false,"Invalid",null,"Compressed package size invalid");
        return Read(()=>new MemoryStream(bytes,false));
    }
    public OperationResult ExtractTo(VpetPackage package,string directory,out PackageExtraction? extraction)
    {
        extraction=null;var valid=Validate(package);if(!valid.Success)return valid;
        try
        {
            string root=Path.GetFullPath(directory);
            if(Directory.Exists(root)||File.Exists(root))return OperationResult.Fail("Extraction requires a fresh directory");
            var parentDirectory=Directory.GetParent(root);
            if(parentDirectory is not { Exists: true }||(parentDirectory.Attributes&FileAttributes.ReparsePoint)!=0)
                return OperationResult.Fail("Extraction requires an existing ordinary parent directory");
            Directory.CreateDirectory(root);string prefix=root.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;long bytes=0;
            foreach(var resource in package.Resources)
            {
                string target=Path.GetFullPath(Path.Combine(root,resource.Key));if(!target.StartsWith(prefix,StringComparison.Ordinal))return OperationResult.Fail("Package path escapes extraction root");
                string? parent=Path.GetDirectoryName(target);if(!string.IsNullOrEmpty(parent))Directory.CreateDirectory(parent);
                string temp=target+".tmp";File.WriteAllText(temp,resource.Value,new UTF8Encoding(false));File.Move(temp,target,true);bytes+=Encoding.UTF8.GetByteCount(resource.Value);
            }
            extraction=new(package.Manifest.Id,root,package.Resources.Count,bytes);return OperationResult.Ok();
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){return OperationResult.Fail(ex.Message);}
    }
    public OperationResult Validate(VpetPackage? package)
    {
        if(package?.Manifest is null)return OperationResult.Fail("Empty package");var m=package.Manifest;
        if(m.FormatVersion!=1||m.ContractVersion!=1||m.MinFoundationVersion<1||m.MaxFoundationVersion<m.MinFoundationVersion||CurrentFoundationVersion<m.MinFoundationVersion||CurrentFoundationVersion>m.MaxFoundationVersion)
            return OperationResult.Fail("Unsupported package or Foundation version");
        if(m.Description is null||m.Author is null||m.Category is null||m.Dependencies is null||m.Permissions is null||
            m.Resources is null||package.Resources is null||m.Dependencies.Any(x=>x is null)||m.Resources.Any(x=>x is null))
            return OperationResult.Fail("Manifest fields cannot be null");
        if(!ValidId(m.Id)||string.IsNullOrWhiteSpace(m.Name)||m.Name.Length>120||m.Description.Length>2000||m.Author.Length>120||m.Category.Length>60||!ValidVersion(m.Version))return OperationResult.Fail("Manifest identity invalid");
        if(m.Dependencies.Count>32||m.Permissions.Count>64||m.Permissions.Any(x=>string.IsNullOrWhiteSpace(x)||x.Length>120)||m.Permissions.Distinct(StringComparer.Ordinal).Count()!=m.Permissions.Count)
            return OperationResult.Fail("Dependencies or permissions invalid");
        if(m.Dependencies.Select(x=>x.Id).Distinct(StringComparer.Ordinal).Count()!=m.Dependencies.Count||m.Dependencies.Any(x=>!ValidId(x.Id)||!ValidVersion(x.MinVersion)||!ValidVersion(x.MaxVersion)||VpetVersion.Compare(x.MinVersion,x.MaxVersion)>0))
            return OperationResult.Fail("Dependency identity/version invalid");
        if(m.Resources.Count==0||m.Resources.Count>MaxEntries-1||m.Resources.Select(x=>x.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=m.Resources.Count)return OperationResult.Fail("Resource list invalid");
        long total=0;foreach(var descriptor in m.Resources)
        {
            if(!ValidResourcePath(descriptor.Path)||string.IsNullOrWhiteSpace(descriptor.Kind)||descriptor.ContractVersion!=1||!package.Resources.TryGetValue(descriptor.Path,out string? content)||content is null)
                return OperationResult.Fail("Resource descriptor invalid");
            byte[] data=Encoding.UTF8.GetBytes(content);total+=data.Length;if(total>MaxUncompressed||Hash(data)!=descriptor.Sha256)return OperationResult.Fail("Resource size or checksum mismatch");
        }
        if(package.Resources.Count!=m.Resources.Count||package.Resources.Keys.Any(x=>m.Resources.All(d=>d.Path!=x)))return OperationResult.Fail("Undeclared resource");
        if(!string.Equals(ComputeChecksum(package),m.ContentSha256,StringComparison.Ordinal))return OperationResult.Fail("Manifest checksum invalid");return OperationResult.Ok();
    }
    public static bool ValidResourcePath(string path)=>!string.IsNullOrWhiteSpace(path)&&path.Length<=240&&!path.StartsWith('/')&&!path.StartsWith('\\')&&!path.Contains('\\')&&
        !Path.IsPathRooted(path)&&!path.Contains(':')&&path.Split('/').All(ValidSegment)&&!path.EndsWith('/')&&!path.Equals("manifest.json",StringComparison.OrdinalIgnoreCase);
    private static bool ValidSegment(string segment)
    {
        if(segment.Length==0||segment.EndsWith('.')||segment.EndsWith(' ')||
            segment.Any(c=>char.IsControl(c)||c is '<' or '>' or '"' or '|' or '?' or '*'))return false;
        string stem=segment.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is not ("CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$")&&
            !(stem.Length==4&&(stem.StartsWith("COM",StringComparison.Ordinal)||stem.StartsWith("LPT",StringComparison.Ordinal))&&
              (char.IsAsciiDigit(stem[3])||stem[3] is '¹' or '²' or '³'));
    }
    public static string Hash(byte[] data)=>Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
    public static bool ValidId(string id)=>!string.IsNullOrWhiteSpace(id)&&id.Length<=100&&id.All(x=>char.IsAsciiLetterOrDigit(x)||x is '.' or '_' or '-')&&char.IsAsciiLetter(id[0]);
    public static bool ValidVersion(string version)=>VpetVersion.TryParse(version,out _);
    public static void RefreshChecksum(VpetPackage package)=>package.Manifest.ContentSha256=ComputeChecksum(package);
    private static string ComputeChecksum(VpetPackage package)
    {
        string canonical=package.Manifest.Id+"|"+package.Manifest.Version+"|"+string.Join('|',package.Manifest.Resources.OrderBy(x=>x.Path,StringComparer.Ordinal).Select(x=>$"{x.Path}|{x.Kind}|{x.ContractVersion}|{x.Sha256}"));
        return Hash(Encoding.UTF8.GetBytes(canonical));
    }
    private PackageResult Read(Func<Stream> open)
    {
        try
        {
            using var stream=open();using var zip=new ZipArchive(stream,ZipArchiveMode.Read);if(zip.Entries.Count<2||zip.Entries.Count>MaxEntries)return new(false,"Invalid",null,"Package entry count invalid");
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);long total=0;foreach(var entry in zip.Entries)
            {
                if(!names.Add(entry.FullName)||entry.FullName=="manifest.json"&&!ValidManifestEntry(entry)||entry.FullName!="manifest.json"&&!ValidResourcePath(entry.FullName))return new(false,"UnsafePath",null,"Duplicate or unsafe archive path");
                if(entry.Length<0||entry.Length>1_048_576||entry.CompressedLength<0||total+entry.Length>MaxUncompressed||entry.Length>0&&entry.CompressedLength==0||entry.CompressedLength>0&&entry.Length/entry.CompressedLength>200)
                    return new(false,"LimitExceeded",null,"Archive size or compression ratio exceeded");total+=entry.Length;
            }
            var manifestEntry=zip.Entries.FirstOrDefault(x=>x.FullName=="manifest.json")??throw new InvalidDataException("Manifest missing");if(manifestEntry.Length>MaxManifest)throw new InvalidDataException("Manifest too large");
            var manifest=JsonSerializer.Deserialize<VpetManifest>(ReadEntry(manifestEntry),Json)??throw new InvalidDataException("Empty manifest");var package=new VpetPackage{Manifest=manifest};
            foreach(var entry in zip.Entries.Where(x=>x.FullName!="manifest.json"))package.Resources.Add(entry.FullName,Encoding.UTF8.GetString(ReadEntry(entry)));
            var valid=Validate(package);return valid.Success?new(true,"Imported",package,""):new(false,"Invalid",null,valid.Error??"Package invalid");
        }
        catch(Exception ex)when(ex is InvalidDataException or JsonException or IOException or UnauthorizedAccessException or DecoderFallbackException){return new(false,"Invalid",null,ex.Message);}
    }
    private static bool ValidManifestEntry(ZipArchiveEntry entry)=>entry.FullName=="manifest.json"&&!entry.FullName.Contains('/');
    private static byte[] ReadEntry(ZipArchiveEntry entry)
    {
        using var stream=entry.Open();
        var data=new byte[checked((int)entry.Length)];
        stream.ReadExactly(data);
        if(stream.ReadByte()!=-1)throw new InvalidDataException("Archive entry exceeds declared size");
        return data;
    }
    private static void WriteEntry(ZipArchive zip,string path,byte[] data){var entry=zip.CreateEntry(path,CompressionLevel.Optimal);using var stream=entry.Open();stream.Write(data);}
}

public static class VpetVersion
{
    public static bool TryParse(string text,out Version version)
    {
        version=new Version(0,0,0);if(string.IsNullOrWhiteSpace(text))return false;var parts=text.Split('.');if(parts.Length!=3||parts.Any(x=>x.Length==0||x.Length>5||!x.All(char.IsAsciiDigit)))return false;
        if(!int.TryParse(parts[0],out int major)||!int.TryParse(parts[1],out int minor)||!int.TryParse(parts[2],out int patch))return false;
        version=new Version(major,minor,patch);return true;
    }
    public static int Compare(string a,string b)
    {if(!TryParse(a,out var left)||!TryParse(b,out var right))throw new InvalidDataException("Semantic version invalid");return left.CompareTo(right);}
    public static bool InRange(string version,string min,string max)=>Compare(version,min)>=0&&Compare(version,max)<=0;
}
