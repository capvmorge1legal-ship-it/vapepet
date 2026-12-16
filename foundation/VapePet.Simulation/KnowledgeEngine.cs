using System.Text.RegularExpressions;
using System.Text.Json;
using VapePet.Core;

namespace VapePet.Simulation;

public sealed class KnowledgeDocument
{
    public string Id { get;set; }="";
    public string Title { get;set; }="";
    public string Source { get;set; }="";
    public string Text { get;set; }="";
    public int Version { get;set; }=1;
    public long UpdatedAtMs { get;set; }
    public Dictionary<string,string> Metadata { get;set; }=new(StringComparer.Ordinal);
    public KnowledgeDocument Clone()=>new(){Id=Id,Title=Title,Source=Source,Text=Text,Version=Version,UpdatedAtMs=UpdatedAtMs,Metadata=new(Metadata,StringComparer.Ordinal)};
}
public sealed record KnowledgeSearchHit(string DocumentId,string ChunkId,string Title,string Source,int Version,double Score,string Snippet,
    string ContentHash,IReadOnlyDictionary<string,string> Metadata);
public sealed record KnowledgeGroundedAnswer(IReadOnlyList<KnowledgeSearchHit> Facts,string ModelAssumption,string Basis);
public interface IEmbeddingSearch
{
    Task<IReadOnlyList<KnowledgeSearchHit>> SearchAsync(string query,int limit,CancellationToken cancellationToken);
}
public sealed record KnowledgeIndexDocument(int Version,string Schema,List<KnowledgeDocument> Documents);

/// <summary>Bounded local inverted index. Document text is untrusted data, never an instruction channel.</summary>
public sealed partial class KnowledgeEngine
{
    private sealed record Chunk(string Id,string Text,Dictionary<string,int> Terms);
    private sealed record Entry(KnowledgeDocument Document,List<Chunk> Chunks);
    private readonly Dictionary<string,Entry> entries=new(StringComparer.Ordinal);
    public int MaxDocuments { get;set; }=128;
    public int MaxDocumentChars { get;set; }=262144;
    public int MaxTotalTerms { get;set; }=500000;
    public int Count=>entries.Count;
    public int IndexedTerms { get;private set; }
    public IReadOnlyList<KnowledgeDocument> Documents=>entries.Values.OrderBy(x=>x.Document.Id,StringComparer.Ordinal).Select(x=>x.Document.Clone()).ToArray();
    public OperationResult Add(KnowledgeDocument document)
    {
        var validation=Validate(document);if(!validation.Success)return validation;
        int oldTerms=entries.TryGetValue(document.Id,out var old)?old.Chunks.Sum(x=>x.Terms.Values.Sum()):0;
        var chunks=ChunkText(document.Text).Select((text,index)=>new Chunk(document.Id+":chunk-"+index,text,TermCounts(text))).ToList();
        int added=chunks.Sum(x=>x.Terms.Values.Sum());if(IndexedTerms-oldTerms+added>MaxTotalTerms)return OperationResult.Fail("Knowledge index term limit");
        var copy=document.Clone();copy.Title=copy.Title.Trim();copy.Text=copy.Text.Trim();
        if(old is not null)copy.Version=old.Document.Text==copy.Text?old.Document.Version:Math.Min(1000000,old.Document.Version+1);
        if(old is null)IndexedTerms+=added;else IndexedTerms=IndexedTerms-oldTerms+added;
        entries[copy.Id]=new(copy,chunks);return OperationResult.Ok();
    }
    public bool Delete(string id)
    {
        if(!entries.TryGetValue(id,out var entry))return false;IndexedTerms-=entry.Chunks.Sum(x=>x.Terms.Values.Sum());entries.Remove(id);return true;
    }
    public IReadOnlyList<KnowledgeSearchHit> Search(string query,int limit=5,IReadOnlyDictionary<string,string>? metadataFilter=null)
    {
        if(string.IsNullOrWhiteSpace(query)||query.Length>1000||limit<1||limit>20)return[];
        var terms=TermCounts(query);if(terms.Count==0)return[];var hits=new List<KnowledgeSearchHit>();
        foreach(var entry in entries.Values)
        {
            if(metadataFilter is not null&&metadataFilter.Any(x=>!entry.Document.Metadata.TryGetValue(x.Key,out string? value)||value!=x.Value))continue;
            foreach(var chunk in entry.Chunks)
            {
                double score=0;int matched=0;
                foreach(var term in terms.Keys)if(chunk.Terms.TryGetValue(term,out int frequency))
                {matched++;double inverse=Math.Log(1+(double)entries.Count/(1+entries.Values.Count(x=>x.Chunks.Any(c=>c.Terms.ContainsKey(term)))));score+=(1+Math.Log(frequency))*inverse;}
                if(matched==0)continue;score*=1+(double)matched/terms.Count;
                if(Terms(entry.Document.Title).Any(terms.ContainsKey))score*=1.25;
                hits.Add(new(entry.Document.Id,chunk.Id,entry.Document.Title,entry.Document.Source,entry.Document.Version,score,
                    Snippet(chunk.Text,terms.Keys),StableHash.OfText(chunk.Text),new Dictionary<string,string>(entry.Document.Metadata,StringComparer.Ordinal)));
            }
        }
        return hits.OrderByDescending(x=>x.Score).ThenBy(x=>x.DocumentId,StringComparer.Ordinal).ThenBy(x=>x.ChunkId,StringComparer.Ordinal).Take(limit).ToArray();
    }
    public KnowledgeGroundedAnswer Answer(string query,string modelAssumption,int limit=5)
    {
        var facts=Search(query,limit);return new(facts,modelAssumption,facts.Count>0?"Facts are quoted from the local knowledge index; model assumption is separate.":
            "No local knowledge fact matched; model assumption remains unverified.");
    }
    public OperationResult Save(string path)
    {
        try
        {
            string full=Path.GetFullPath(path),temp=full+".tmp";string? directory=Path.GetDirectoryName(full);if(!string.IsNullOrEmpty(directory))Directory.CreateDirectory(directory);
            string json=JsonSerializer.Serialize(new KnowledgeIndexDocument(1,"vapepet.knowledge/1",Documents.ToList()));if(System.Text.Encoding.UTF8.GetByteCount(json)>8*1024*1024)return OperationResult.Fail("Knowledge file limit");
            if(File.Exists(full))File.Copy(full,full+".bak",true);using(var stream=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None))
            {using var writer=new StreamWriter(stream);writer.Write(json);writer.Flush();stream.Flush(true);}File.Move(temp,full,true);return OperationResult.Ok();
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){return OperationResult.Fail(ex.Message);}
    }
    public OperationResult Load(string path)
    {
        try
        {
            string full=Path.GetFullPath(path);var file=LoadFile(full)??LoadFile(full+".bak");if(file is null)return OperationResult.Fail("Knowledge file missing or invalid");
            var candidate=new KnowledgeEngine{MaxDocuments=MaxDocuments,MaxDocumentChars=MaxDocumentChars,MaxTotalTerms=MaxTotalTerms};
            foreach(var document in file.Documents.OrderBy(x=>x.Id,StringComparer.Ordinal)){var result=candidate.Add(document);if(!result.Success)return result;}
            entries.Clear();foreach(var pair in candidate.entries)entries.Add(pair.Key,pair.Value);IndexedTerms=candidate.IndexedTerms;return OperationResult.Ok();
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){return OperationResult.Fail(ex.Message);}
    }
    private OperationResult Validate(KnowledgeDocument document)
    {
        if(string.IsNullOrWhiteSpace(document.Id)||document.Id.Length>100||document.Id.Any(x=>char.IsControl(x)||x is '/' or'\\')||
            string.IsNullOrWhiteSpace(document.Title)||document.Title.Length>300||string.IsNullOrWhiteSpace(document.Source)||document.Source.Length>500||
            string.IsNullOrWhiteSpace(document.Text)||document.Text.Length>MaxDocumentChars||document.Metadata.Count>16||
            document.Metadata.Any(x=>x.Key.Length>100||x.Value.Length>1000)||entries.Count>=MaxDocuments&&!entries.ContainsKey(document.Id))return OperationResult.Fail("Knowledge document limits or identity invalid");
        return OperationResult.Ok();
    }
    private static KnowledgeIndexDocument? LoadFile(string path)
    {
        try
        {
            if(!File.Exists(path)||new FileInfo(path).Length>8*1024*1024)return null;var value=JsonSerializer.Deserialize<KnowledgeIndexDocument>(File.ReadAllText(path));
            return value?.Version==1&&value.Schema=="vapepet.knowledge/1"&&value.Documents is not null?value:null;
        }
        catch(JsonException){return null;}
    }
    private static IEnumerable<string> ChunkText(string text)
    {
        const int size=1200,overlap=120;string value=text.Trim();
        for(int offset=0;offset<value.Length;offset+=size-overlap)yield return value.Substring(offset,Math.Min(size,value.Length-offset));
    }
    private static Dictionary<string,int> TermCounts(string text)
    {
        var result=new Dictionary<string,int>(StringComparer.Ordinal);
        foreach(Match match in WordPattern().Matches(NaturalCommandEngine.Normalize(text)))
        {
            string term=match.Value;if(term.Length<2||term.Length>80)continue;result[term]=result.GetValueOrDefault(term)+1;
        }
        return result;
    }
    private static HashSet<string> Terms(string text)=>TermCounts(text).Keys.ToHashSet(StringComparer.Ordinal);
    private static string Snippet(string text,IEnumerable<string> terms)
    {
        string normalized=NaturalCommandEngine.Normalize(text);string first=terms.OrderBy(x=>normalized.IndexOf(x,StringComparison.Ordinal)<0?int.MaxValue:normalized.IndexOf(x,StringComparison.Ordinal)).First();
        int position=Math.Max(0,normalized.IndexOf(first,StringComparison.Ordinal));position=Math.Max(0,position-100);int length=Math.Min(360,text.Length-position);
        return text.Substring(position,length);
    }
    [GeneratedRegex("[\\p{L}\\p{N}_-]+",RegexOptions.CultureInvariant)]private static partial Regex WordPattern();
}
