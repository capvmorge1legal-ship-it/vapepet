using System.Text.Json;
using VapePet.Core;

namespace VapePet.Simulation;

public sealed class ExtensionRecord
{
    public VpetPackage Current { get;set;}=new();public List<VpetPackage> Previous { get;set;}=[];public string Status { get;set;}="Registered";
    public bool Active { get;set;}public long UpdatedAtMs { get;set;}
}
public sealed class ExtensionStateDocument
{
    public int Version { get;set;}=1;public List<ExtensionRecord> Extensions { get;set;}=[];
}
public sealed record DependencyResolution(bool Success,IReadOnlyList<string> OrderedIds,string Error);
public sealed record ExtensionHistory(long TimeMs,string Id,string Action,bool Success,string Detail);

public enum ExtensionCleanupState { Unchanged, Partial, Removed, Unknown }

public sealed record ExtensionCleanupResult(ExtensionCleanupState State, OperationResult Result,
    Func<OperationResult>? RestoreChanged = null)
{
    // Simple callbacks are atomic: a returned failure is a refusal before mutation.
    public static ExtensionCleanupResult Atomic(OperationResult result) =>
        new(result.Success ? ExtensionCleanupState.Removed : ExtensionCleanupState.Unchanged, result);
}

/// <summary>Reports the cleanup outcome when a callback has to propagate an exception.</summary>
public sealed class ExtensionCleanupException(ExtensionCleanupResult cleanup, Exception cause)
    : InvalidOperationException(cause.Message,cause)
{
    public ExtensionCleanupResult Cleanup { get; }=cleanup;
}

/// <summary>Declarative extension lifecycle with dependency checks and rollback. No DLL or executable loading.</summary>
public sealed class ExtensionManager
{
    private readonly Dictionary<string,ExtensionRecord> records=new(StringComparer.Ordinal);private readonly Func<VpetPackage,OperationResult> apply;private readonly Func<string,ExtensionCleanupResult> remove;
    private readonly Queue<ExtensionHistory> history=[];private readonly PackageEngine packages;
    private readonly bool useLegacyCompensation;

    // Legacy callers supply an idempotent apply operation to reconcile partial cleanup.
    public ExtensionManager(PackageEngine packages,Func<VpetPackage,OperationResult> apply,Func<string,OperationResult> remove)
        : this(packages,apply,id=>ExtensionCleanupResult.Atomic(remove(id))) {useLegacyCompensation=true;}
    public ExtensionManager(PackageEngine packages,Func<VpetPackage,OperationResult> apply,Func<string,ExtensionCleanupResult> remove)
    {this.packages=packages;this.apply=apply;this.remove=remove;}
    public IReadOnlyCollection<ExtensionRecord> Records=>records.Values;
    public IReadOnlyList<ExtensionHistory> History=>history.ToArray();
    public ExtensionRecord? Get(string id)=>records.GetValueOrDefault(id);
    public OperationResult Register(VpetPackage package,long nowMs)
    {
        var valid=packages.Validate(package);if(!valid.Success)return valid;if(records.ContainsKey(package.Manifest.Id))return OperationResult.Fail("Duplicate extension ID");
        records.Add(package.Manifest.Id,new(){Current=package.Clone(),Status="Registered",UpdatedAtMs=nowMs});Log(nowMs,package.Manifest.Id,"Register",true,"Declarative package registered");return OperationResult.Ok();
    }
    public DependencyResolution Resolve(string id)
    {
        var ordered=new List<string>();var colors=new Dictionary<string,int>(StringComparer.Ordinal);
        bool Visit(string current)
        {
            if(colors.GetValueOrDefault(current)==2)return true;if(colors.GetValueOrDefault(current)==1)return false;if(!records.TryGetValue(current,out var record))return false;colors[current]=1;
            foreach(var dependency in record.Current.Manifest.Dependencies)
            {
                if(!records.TryGetValue(dependency.Id,out var target)||!VpetVersion.InRange(target.Current.Manifest.Version,dependency.MinVersion,dependency.MaxVersion))return false;
                if(!Visit(dependency.Id))return false;
            }
            colors[current]=2;ordered.Add(current);return true;
        }
        if(!records.ContainsKey(id))return new(false,[],"Extension not registered");if(!Visit(id))return new(false,[],"Missing, incompatible or cyclic dependency");return new(true,ordered.Distinct(StringComparer.Ordinal).ToArray(),"");
    }
    public OperationResult Activate(string id,long nowMs)
    {
        var resolution=Resolve(id);if(!resolution.Success)return Fail(nowMs,id,"Activate",resolution.Error);var activated=new List<string>();
        if(resolution.OrderedIds.Any(current=>records[current].Status=="RecoveryFailed"))
            return Fail(nowMs,id,"Activate","Resource recovery is required");
        foreach(string current in resolution.OrderedIds)
        {
            var record=records[current];if(record.Active)continue;var result=apply(record.Current);
            if(!result.Success)
            {
                Cleanup(current,record);
                for(int i=activated.Count-1;i>=0;i--)Deactivate(activated[i],nowMs,true);
                return Fail(nowMs,id,"Activate","Activation rolled back: "+result.Error);
            }
            record.Active=true;record.Status="Activated";record.UpdatedAtMs=nowMs;activated.Add(current);
        }
        Log(nowMs,id,"Activate",true,"Dependency order: "+string.Join(" → ",resolution.OrderedIds));return OperationResult.Ok();
    }
    public OperationResult Deactivate(string id,long nowMs)=>Deactivate(id,nowMs,false);
    private OperationResult Deactivate(string id,long nowMs,bool replacement)
    {
        if(!records.TryGetValue(id,out var record))return OperationResult.Fail("Extension not registered");
        if(!replacement&&records.Values.Any(x=>x.Active&&x.Current.Manifest.Dependencies.Any(d=>d.Id==id)))return OperationResult.Fail("Active dependent extension requires this package");
        if(!record.Active&&record.Status!="RecoveryFailed"){record.Status="Deactivated";return OperationResult.Ok();}var result=Cleanup(id,record);if(!result.Success)return Fail(nowMs,id,"Deactivate",result.Error??"Cleanup failed");
        record.Active=false;record.Status="Deactivated";record.UpdatedAtMs=nowMs;Log(nowMs,id,"Deactivate",true,"Resources released");return OperationResult.Ok();
    }
    public OperationResult Update(VpetPackage package,long nowMs)
    {
        if(!records.TryGetValue(package.Manifest.Id,out var record))return OperationResult.Fail("Extension not registered");var valid=packages.Validate(package);if(!valid.Success)return valid;
        if(VpetVersion.Compare(package.Manifest.Version,record.Current.Manifest.Version)<=0)return OperationResult.Fail("Update must increase package version");
        if(!DependentsAllow(package.Manifest.Id,package.Manifest.Version))return OperationResult.Fail("Active dependents reject requested dependency version");
        bool wasActive=record.Active;var old=record.Current;if(wasActive){var stopped=Deactivate(package.Manifest.Id,nowMs,true);if(!stopped.Success)return stopped;}
        record.Previous.Insert(0,old);record.Current=package.Clone();record.Status="Registered";
        if(!wasActive){TrimHistory(record);Log(nowMs,package.Manifest.Id,"Update",true,"Package updated while inactive");return OperationResult.Ok();}
        var activated=Activate(package.Manifest.Id,nowMs);if(activated.Success){TrimHistory(record);return activated;}
        if(record.Status=="RecoveryFailed")return activated;
        record.Current=old;record.Previous.RemoveAt(0);var restored=apply(old);record.Active=restored.Success;record.Status=restored.Success?"Activated":"RecoveryFailed";
        return Fail(nowMs,package.Manifest.Id,"Update","New version rolled back; previous activation "+(restored.Success?"restored":"failed"));
    }
    public OperationResult RestorePrevious(string id,long nowMs)
    {
        if(!records.TryGetValue(id,out var record)||record.Previous.Count==0)return OperationResult.Fail("Previous version unavailable");var target=record.Previous[0];
        if(!DependentsAllow(id,target.Manifest.Version))return OperationResult.Fail("Active dependents reject previous version");bool wasActive=record.Active;var current=record.Current;
        if(wasActive){var stopped=Deactivate(id,nowMs,true);if(!stopped.Success)return stopped;}
        record.Previous.RemoveAt(0);record.Previous.Insert(0,current);record.Current=target;record.Status="Registered";
        if(!wasActive)return OperationResult.Ok();var activated=Activate(id,nowMs);if(activated.Success)return activated;
        if(record.Status=="RecoveryFailed")return activated;
        record.Current=current;record.Previous.RemoveAt(0);record.Previous.Insert(0,target);var restored=apply(current);record.Active=restored.Success;record.Status=restored.Success?"Activated":"RecoveryFailed";
        return Fail(nowMs,id,"RestorePrevious","Previous version failed; current version "+(restored.Success?"restored":"requires recovery"));
    }
    public OperationResult Remove(string id,long nowMs)
    {
        if(!records.TryGetValue(id,out var record))return OperationResult.Fail("Extension not registered");
        if(records.Values.Any(x=>x.Current.Manifest.Dependencies.Any(d=>d.Id==id)))
            return OperationResult.Fail("Dependent extension still registered");

        var result=Cleanup(id,record);
        if(!result.Success)return Fail(nowMs,id,"Remove",result.Error??"Cleanup failed");

        records.Remove(id);
        Log(nowMs,id,"Remove",true,"Package and owned resources removed");
        return OperationResult.Ok();
    }

    private OperationResult Cleanup(string id,ExtensionRecord record)
    {
        ExtensionCleanupResult cleanup;
        try { cleanup=remove(id); }
        catch(ExtensionCleanupException ex) { cleanup=ex.Cleanup; }
        catch(Exception ex) when(ex is IOException or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
        {
            cleanup=useLegacyCompensation&&record.Active
                ? new(ExtensionCleanupState.Partial,OperationResult.Fail(ex.Message),()=>apply(record.Current))
                : new(ExtensionCleanupState.Unknown,OperationResult.Fail(ex.Message));
        }

        if(cleanup.State==ExtensionCleanupState.Removed&&cleanup.Result.Success)return cleanup.Result;
        var error=OperationResult.Fail(cleanup.Result.Error??"Cleanup did not confirm removal");
        if(cleanup.State==ExtensionCleanupState.Unchanged)return error;

        var restored=cleanup.State is ExtensionCleanupState.Partial or ExtensionCleanupState.Removed
            && cleanup.RestoreChanged is {} undo
            ? TryLifecycle(undo)
            : OperationResult.Fail("Cleanup outcome could not be restored");
        if(restored.Success)return error;
        record.Active=false;
        record.Status="RecoveryFailed";
        return OperationResult.Fail($"Cleanup failed: {error.Error}. Recovery failed: {restored.Error}");
    }

    private static OperationResult TryLifecycle(Func<OperationResult> action)
    {
        try{return action();}
        catch(Exception ex) when(ex is IOException or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
        {return OperationResult.Fail(ex.Message);}
    }
    public ExtensionStateDocument Capture()=>new(){Extensions=records.Values.Select(x=>JsonSerializer.Deserialize<ExtensionRecord>(JsonSerializer.Serialize(x))!).ToList()};
    public OperationResult Restore(ExtensionStateDocument? document,long nowMs)
    {
        if(document?.Version!=1||document.Extensions.Count>256||document.Extensions.Select(x=>x.Current.Manifest.Id).Distinct(StringComparer.Ordinal).Count()!=document.Extensions.Count)
            return OperationResult.Fail("Extension state version, capacity or IDs invalid");if(document.Extensions.Any(x=>packages.Validate(x.Current).Success==false))return OperationResult.Fail("Stored package invalid");
        if(records.Count!=0)return OperationResult.Fail("Restore requires a fresh extension manager");
        foreach(var record in document.Extensions)
            records.Add(record.Current.Manifest.Id,new(){Current=record.Current.Clone(),Previous=record.Previous.Select(x=>x.Clone()).ToList(),
                Active=false,Status="RestoredInactive",UpdatedAtMs=nowMs});
        return OperationResult.Ok();
    }
    private static void TrimHistory(ExtensionRecord record){if(record.Previous.Count>4)record.Previous.RemoveRange(4,record.Previous.Count-4);}
    private bool DependentsAllow(string id,string version)=>records.Values.Where(x=>x.Active).SelectMany(x=>x.Current.Manifest.Dependencies).Where(x=>x.Id==id).All(x=>VpetVersion.InRange(version,x.MinVersion,x.MaxVersion));
    private OperationResult Fail(long now,string id,string action,string error){Log(now,id,action,false,error);return OperationResult.Fail(error);}
    private void Log(long now,string id,string action,bool success,string detail){history.Enqueue(new(now,id,action,success,detail));if(history.Count>256)history.Dequeue();}
}
