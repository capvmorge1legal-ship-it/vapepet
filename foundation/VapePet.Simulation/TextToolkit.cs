using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using VapePet.Core;

namespace VapePet.Simulation;

public sealed record TextStatistics(int Characters,int Words,int Lines);
public sealed record TextPreview(string Id,string Operation,string Before,string After,TextStatistics Statistics);

/// <summary>Explicit-text local transforms with preview and bounded undo. No keyboard hooks or clipboard access.</summary>
public sealed class TextToolkit
{
    private readonly Dictionary<string,TextPreview> pending=new(StringComparer.Ordinal);private readonly Dictionary<string,TextPreview> undo=new(StringComparer.Ordinal);
    private readonly Queue<string> order=new();private long nextId;
    public TextPreview Preview(string operation,string text)
    {
        if(string.IsNullOrWhiteSpace(operation)||operation.Length>40||Encoding.UTF8.GetByteCount(text)>1_048_576)throw new InvalidDataException("Text operation limits invalid");
        string after=operation switch
        {
            "layout"=>FixLayout(text),"upper"=>text.ToUpperInvariant(),"lower"=>text.ToLowerInvariant(),
            "trim-spaces"=>Regex.Replace(text,"[ \\t]+"," ").Trim(),"normalize-lines"=>Regex.Replace(text,"\\r\\n?|\\n","\\n").Replace("\n",Environment.NewLine),
            "deduplicate-lines"=>string.Join(Environment.NewLine,Lines(text).Distinct(StringComparer.Ordinal)),
            "sort-lines"=>string.Join(Environment.NewLine,Lines(text).OrderBy(x=>x,StringComparer.CurrentCulture)),
            "format-json"=>FormatJson(text),_=>throw new InvalidDataException("Unknown text operation")
        };
        var preview=new TextPreview("text-"+(++nextId),operation,text,after,Stats(after));pending[preview.Id]=preview;return preview;
    }
    public TextPreview Apply(string id)
    {
        if(!pending.Remove(id,out var preview))throw new InvalidDataException("Text preview not found");undo[id]=preview;order.Enqueue(id);
        while(undo.Count>32&&order.TryDequeue(out string? oldest))undo.Remove(oldest);return preview;
    }
    public string Undo(string id)
    {
        if(!undo.Remove(id,out var preview))throw new InvalidDataException("Undo entry not found");return preview.Before;
    }
    public static string FixLayout(string text)
    {
        int cyrillic=text.Count(x=>x is >= 'А' and <= 'я' or 'Ё' or 'ё');int latin=text.Count(x=>x is >= 'A' and <= 'Z' or >= 'a' and <= 'z');
        return Convert(text,cyrillic>latin);
    }
    public static IReadOnlyList<string> ExtractLinks(string text)=>Regex.Matches(text,"https?://[^\\s<>\\\"]+",RegexOptions.IgnoreCase)
        .Select(x=>x.Value.TrimEnd('.',',',';',')',']')).Distinct(StringComparer.Ordinal).Take(256).ToArray();
    public static TextStatistics Stats(string text)=>new(text.Length,Regex.Matches(text,"[\\p{L}\\p{N}]+").Count,Lines(text).Length);
    private static string FormatJson(string text)
    {try{return JsonSerializer.Serialize(JsonSerializer.Deserialize<JsonElement>(text),new JsonSerializerOptions{WriteIndented=true});}catch(JsonException ex){throw new InvalidDataException("Malformed JSON",ex);}}
    private static string[] Lines(string text)=>Regex.Replace(text,"\\r\\n?|\\n","\\n").Split('\n');
    private static string Convert(string text,bool russianToEnglish)
    {
        var output=new StringBuilder(text.Length);foreach(char value in text)output.Append(russianToEnglish?(RuToEn.TryGetValue(value,out char en)?en:value):(EnToRu.TryGetValue(value,out char ru)?ru:value));return output.ToString();
    }
    private static readonly Dictionary<char,char> EnToRu=new();private static readonly Dictionary<char,char> RuToEn=new();
    static TextToolkit()
    {
        const string en="`qwertyuiop[]asdfghjkl;'zxcvbnm,./";const string ru="ёйцукенгшщзхъфывапролджэячсмитьбю.";
        for(int i=0;i<en.Length;i++)Add(en[i],ru[i]);
        void Add(char english,char russian)
        {
            EnToRu[english]=russian;RuToEn[russian]=english;
            EnToRu[char.ToUpperInvariant(english)]=char.ToUpperInvariant(russian);RuToEn[char.ToUpperInvariant(russian)]=char.ToUpperInvariant(english);
        }
    }
}
