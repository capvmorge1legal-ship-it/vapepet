using VapePet.Core;

namespace VapePet.Simulation;

public sealed record ExtensionSandboxBudget(int MaxOperations,int MaxDurationMs,int MaxStateBytes,int MaxCallDepth,int MaxEvents,int MaxQueueDepth,int MaxVirtualObjects)
{
    public static ExtensionSandboxBudget Default=>new(128,60_000,262_144,8,256,256,16);
}
public sealed record SandboxSnapshot(int Operations,int Events,int StateBytes,int CallDepth,int QueueDepth,int VirtualObjects,bool Disposed,int CleanedResources);

/// <summary>Declarative execution budget and owned-resource cleanup; not an OS sandbox for executable code.</summary>
public sealed class ExtensionSandboxSession : IDisposable
{
    private readonly ExtensionSandboxBudget budget;private readonly ResourceGovernor governor;private readonly VirtualWorld? world;private readonly HashSet<string> objects=new(StringComparer.Ordinal);private readonly List<IDisposable> leases=[];
    private int operations,events,stateBytes,callDepth,queueDepth,cleaned;private long startedMs=-1;
    public ExtensionSandboxSession(ExtensionSandboxBudget budget,ResourceGovernor governor,VirtualWorld? world=null){this.budget=budget;this.governor=governor;this.world=world;}
    public bool Disposed { get;private set; }public string Owner { get;set;}="sandbox";
    public bool ChargeOperation(long nowMs)
    {
        if(Disposed)return false;if(startedMs<0)startedMs=nowMs;operations++;return operations<=budget.MaxOperations&&nowMs-startedMs<=budget.MaxDurationMs&&operations<=governor.Policy.TemporaryDataLimit;
    }
    public bool ChargeEvents(int count=1){events+=count;return !Disposed&&events<=budget.MaxEvents;}
    public bool ChargeState(int bytes){stateBytes+=bytes;return !Disposed&&stateBytes<=budget.MaxStateBytes&&stateBytes<=governor.Policy.TemporaryDataLimit*256;}
    public bool Enter(){callDepth++;return !Disposed&&callDepth<=budget.MaxCallDepth;}
    public void Exit()=>callDepth=Math.Max(0,callDepth-1);
    public bool ChargeQueue(int count){queueDepth+=count;return !Disposed&&queueDepth<=Math.Min(budget.MaxQueueDepth,governor.CapQueue(budget.MaxQueueDepth));}
    public OperationResult Spawn(string id,string kind,long nowMs)
    {
        if(Disposed||world is null||objects.Count>=Math.Min(budget.MaxVirtualObjects,governor.Policy.WorldObjectLimit))return OperationResult.Fail("Virtual object budget exceeded");
        var result=world.Spawn(id,kind,new(700,400),new(30,30),["play","rest"],0);if(result.Success)objects.Add(id);return result;
    }
    public void Track(IDisposable lease){if(Disposed)lease.Dispose();else leases.Add(lease);}
    public SandboxSnapshot Snapshot()=>new(operations,events,stateBytes,callDepth,queueDepth,objects.Count,Disposed,cleaned);
    public void Dispose()
    {
        if(Disposed)return;Disposed=true;foreach(var lease in leases.AsEnumerable().Reverse())try{lease.Dispose();cleaned++;}catch{ }
        leases.Clear();if(world is not null)foreach(string id in objects.ToArray())
        {
            var item=world.Objects.FirstOrDefault(x=>x.Id==id);if(item is null)continue;
            if(item.State==WorldObjectState.Available)world.BeginInteraction(id,"play",Owner);if(world.CancelInteraction(id,Owner).Success)cleaned++;
        }
        objects.Clear();callDepth=0;queueDepth=0;
    }
}

public sealed class ExtensionSandbox
{
    private readonly ResourceGovernor governor;
    public ExtensionSandbox(ResourceGovernor governor)=>this.governor=governor;
    public ExtensionSandboxSession Create(ExtensionSandboxBudget? budget=null,VirtualWorld? world=null)=>new(budget??ExtensionSandboxBudget.Default,governor,world);
    public ExtensionSandboxBudget EffectiveBudget(ExtensionSandboxBudget budget)=>budget with{MaxQueueDepth=Math.Min(budget.MaxQueueDepth,governor.CapQueue(budget.MaxQueueDepth)),MaxVirtualObjects=Math.Min(budget.MaxVirtualObjects,governor.Policy.WorldObjectLimit)};
}
