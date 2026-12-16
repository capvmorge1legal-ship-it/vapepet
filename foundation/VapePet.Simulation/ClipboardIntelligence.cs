using System.Text.RegularExpressions;
using VapePet.Core;

namespace VapePet.Simulation;

public sealed record MockClipboardItem(string Text,long TimeMs);
public sealed class MockClipboardAdapter
{
    public int Reads { get;private set; }
    public MockClipboardItem Submit(string text,long nowMs){Reads++;return new(text,nowMs);}
}
public sealed class ClipboardEntry
{
    public string Id { get;set; }=""; public string Text { get;set; }=""; public string Category { get;set; }="general";
    public long CreatedAtMs { get;set; } public bool Pinned { get;set; } public bool Deleted { get;set; }
}

/// <summary>Opt-in bounded text history fed only by MockClipboardAdapter; sensitive-looking content is rejected without logging it.</summary>
public sealed class ClipboardIntelligence
{
    private readonly MockClipboardAdapter adapter;
    public ClipboardIntelligence(MockClipboardAdapter adapter)=>this.adapter=adapter;
    public bool HistoryEnabled { get;set; } public int RetentionDays { get;set; }=7; public int MaxItems { get;set; }=128;
    public List<ClipboardEntry> Entries { get; }=[];
    public OperationResult AddSynthetic(string text,string category,long nowMs)
    {
        if(!HistoryEnabled)return OperationResult.Fail("Clipboard history is disabled");
        if(string.IsNullOrWhiteSpace(text)||text.Length>65536||category.Length>60||RetentionDays is <1 or >365)return OperationResult.Fail("Clipboard text limits invalid");
        if(IsSensitive(text))return OperationResult.Fail("Potentially sensitive text rejected");
        Prune(nowMs);string hash=StableHash.OfText(text);var duplicate=Entries.FirstOrDefault(x=>!x.Deleted&&StableHash.OfText(x.Text)==hash);
        if(duplicate is not null){duplicate.CreatedAtMs=nowMs;return OperationResult.Ok();}
        if(Entries.Count>=Math.Clamp(MaxItems,1,256))return OperationResult.Fail("Clipboard history capacity reached");
        Entries.Add(new(){Id="clip-"+hash[..16],Text=text,Category=category,CreatedAtMs=nowMs});return OperationResult.Ok();
    }
    public OperationResult Submit(string text,string category="general")
    {var item=adapter.Submit(text,itemTime);return AddSynthetic(item.Text,category,item.TimeMs);}
    private long itemTime;
    public OperationResult SubmitAt(string text,long nowMs,string category="general"){itemTime=nowMs;return Submit(text,category);}
    public IReadOnlyList<ClipboardEntry> Search(string query,long nowMs)
    {Prune(nowMs);return Entries.Where(x=>!x.Deleted&&(query.Length==0||x.Text.Contains(query,StringComparison.OrdinalIgnoreCase))).OrderByDescending(x=>x.Pinned).ThenByDescending(x=>x.CreatedAtMs).ToArray();}
    public OperationResult Delete(string id){var item=Entries.FirstOrDefault(x=>x.Id==id);if(item is null)return OperationResult.Fail("Clipboard item not found");item.Deleted=true;item.Text="";return OperationResult.Ok();}
    public bool Pin(string id,bool value){var item=Entries.FirstOrDefault(x=>x.Id==id&&!x.Deleted);if(item is null)return false;item.Pinned=value;return true;}
    public void Prune(long nowMs){foreach(var item in Entries.Where(x=>!x.Pinned&&nowMs-x.CreatedAtMs>RetentionDays*86_400_000L)){item.Deleted=true;item.Text="";}}
    private static bool IsSensitive(string text)=>Regex.IsMatch(text,"(?i)(password|пароль|secret|секрет|api[_ -]?key|access[_ -]?token|private key|банковск|card number)|\\b(?:\\d[ -]*?){13,19}\\b");
}
