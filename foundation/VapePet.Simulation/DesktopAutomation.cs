using VapePet.Core;

namespace VapePet.Simulation;

public sealed record CapabilityGrant(string GrantId,string Operation,long IssuedAtMs,long ExpiresAtMs,int RemainingUses,bool Revoked);
public sealed record CapabilityAudit(long TimeMs,string Operation,string GrantId,bool Allowed,string Reason);
public sealed class CapabilityBroker
{
    public const int GrantCapacity=4096;
    private readonly PriorityQueue<string,long> expirations=new();
    private long expiryWatermark;
    private readonly Func<long>? clock;

    public CapabilityBroker(Func<long>? clock=null)=>this.clock=clock;
    internal long ExpirationTime(long fallbackMs)=>clock?.Invoke()??fallbackMs;
    private readonly Dictionary<string,CapabilityGrant> grants=new(StringComparer.Ordinal);
    private readonly Queue<CapabilityAudit> audit=[];
    private readonly object gate=new();

    public CapabilityGrant Grant(string operation,long nowMs,int ttlSeconds=60,int maxUses=1)
    {
        if(string.IsNullOrWhiteSpace(operation)||operation.Length>120||ttlSeconds<1||ttlSeconds>86400||maxUses<1||maxUses>16)
            throw new ArgumentOutOfRangeException(nameof(operation));
        var grant=new CapabilityGrant($"grant-{Guid.NewGuid():N}",operation,nowMs,checked(nowMs+ttlSeconds*1000L),maxUses,false);
        lock(gate)
        {
            PruneExpiredLocked(ExpirationTime(nowMs));
            if(grant.ExpiresAtMs<=expiryWatermark)throw new ArgumentOutOfRangeException(nameof(nowMs),"Grant already expired on this broker clock");
            if(grants.Count>=GrantCapacity)throw new InvalidOperationException("Capability grant capacity reached");
            grants.Add(grant.GrantId,grant);
            expirations.Enqueue(grant.GrantId,grant.ExpiresAtMs);
            return grant;
        }
    }
    public bool Revoke(string grantId)
    {
        lock(gate)
        {
            if(!grants.TryGetValue(grantId,out var grant))return false;
            grants[grantId]=grant with{Revoked=true};
            return true;
        }
    }
    public bool Authorize(string grantId,string operation,long nowMs) =>
        AuthorizeAll([operation],new Dictionary<string,string>{{operation,grantId}},nowMs);

    internal bool AuthorizeAll(IReadOnlyList<string> operations,IReadOnlyDictionary<string,string>? presented,long nowMs)
    {
        lock(gate)
        {
            PruneExpiredLocked(ExpirationTime(nowMs));
            var approved=new List<CapabilityGrant>(operations.Count);
            foreach(string operation in operations.Distinct(StringComparer.Ordinal))
            {
                string? id=null;
                presented?.TryGetValue(operation,out id);
                if(id is null||!grants.TryGetValue(id,out var grant)||grant.Revoked||grant.RemainingUses<=0||
                    grant.Operation!=operation||nowMs<grant.IssuedAtMs||nowMs>=grant.ExpiresAtMs)
                {
                    Audit(new(nowMs,operation,id??"",false,"Missing or invalid capability"));
                    return false;
                }
                approved.Add(grant);
            }
            foreach(var grant in approved)
            {
                grants[grant.GrantId]=grant with{RemainingUses=grant.RemainingUses-1};
                Audit(new(nowMs,grant.Operation,grant.GrantId,true,"allowed"));
            }
            return true;
        }
    }
    public int RetainedGrantCount { get { lock(gate)return grants.Count; } }

    public void PruneExpired(long nowMs)
    {
        lock(gate)PruneExpiredLocked(ExpirationTime(nowMs));
    }

    private void PruneExpiredLocked(long nowMs)
    {
        expiryWatermark=Math.Max(expiryWatermark,nowMs);
        while(expirations.TryPeek(out string? id,out long expiry)&&expiry<=expiryWatermark)
        {
            expirations.Dequeue();
            grants.Remove(id);
        }
    }

    public IReadOnlyList<CapabilityAudit> AuditLog { get { lock(gate)return audit.ToArray(); } }
    private void Audit(CapabilityAudit item)
    {
        audit.Enqueue(item with{Operation=Clip(item.Operation),GrantId=Clip(item.GrantId)});
        if(audit.Count>128)audit.Dequeue();
    }
    private static string Clip(string value)=>value.Length<=120?value:value[..120];
}

public sealed record AutomationCommand(string Id,string Capability,string Action,Dictionary<string,string> Parameters);
public sealed record AutomationStep(string Id,AutomationCommand Command,string NextSuccess="",string NextFailure="");
public sealed record AutomationChain(string Id,int Version,string TriggerEvent,string ConditionKey,string ConditionValue,List<AutomationStep> Steps,string StartStep);
public sealed record AutomationExecution(long ExecutionId,string StepId,string CommandId,bool Success,string Detail);
public sealed record AutomationResult(bool Success,bool Unauthorized,IReadOnlyList<AutomationExecution> Steps);
public sealed class AutomationExecutionPermit
{
    private AutomationCommand? command;
    internal AutomationExecutionPermit(AutomationCommand command)=>this.command=command;
    public bool Consume(AutomationCommand requested)=>ReferenceEquals(Interlocked.Exchange(ref command,null),requested);
}
public interface IAutomationAdapter
{
    OperationResult Execute(AutomationCommand command,AutomationExecutionPermit permit);
}
public sealed class MockDesktopAdapter : IAutomationAdapter
{
    private readonly Queue<string> executed=[];
    public bool FailNext { get;set; }
    public IReadOnlyList<string> Executed=>executed.ToArray();
    public OperationResult Execute(AutomationCommand command,AutomationExecutionPermit? permit=null)
    {
        if(permit is null||!permit.Consume(command))return OperationResult.Fail("Unauthorized automation command");
        if(command.Action is not("notify" or "pet.react" or "activity.lower" or "quiet.enable" or "rest.start" or "skill.invoke"))return OperationResult.Fail("Unsupported mock action");
        if(FailNext){FailNext=false;return OperationResult.Fail("Injected mock failure");}
        executed.Enqueue(command.Id+":"+command.Action);if(executed.Count>128)executed.Dequeue();return OperationResult.Ok();
    }
}

public sealed class AutomationEngine
{
    private readonly Dictionary<string,AutomationChain> chains=new(StringComparer.Ordinal);
    private readonly CapabilityBroker broker;
    private readonly IAutomationAdapter adapter;
    private long executionIds;
    public AutomationEngine(CapabilityBroker broker,IAutomationAdapter adapter){this.broker=broker;this.adapter=adapter;}
    public OperationResult Register(AutomationChain chain)
    {
        if(chain.Version!=1||string.IsNullOrWhiteSpace(chain.Id)||chains.ContainsKey(chain.Id)||chain.Steps.Count==0||chain.Steps.Count>32||
            chain.Steps.Select(x=>x.Id).Distinct(StringComparer.Ordinal).Count()!=chain.Steps.Count||!chain.Steps.Any(x=>x.Id==chain.StartStep))return OperationResult.Fail("Invalid automation chain");
        var steps=chain.Steps.ToDictionary(x=>x.Id,StringComparer.Ordinal);
        if(chain.Steps.Any(x=>x.NextSuccess.Length>0&&!steps.ContainsKey(x.NextSuccess)||x.NextFailure.Length>0&&!steps.ContainsKey(x.NextFailure)))return OperationResult.Fail("Missing step reference");
        foreach(var start in steps.Keys)if(HasCycle(start,steps,new HashSet<string>(),new HashSet<string>()))return OperationResult.Fail("Automation cycle detected");
        chains.Add(chain.Id,chain with{Steps=chain.Steps.Select(step=>step with
        {Command=step.Command with{Parameters=new(step.Command.Parameters,StringComparer.Ordinal)}}).ToList()});return OperationResult.Ok();
    }
    public AutomationResult Execute(string chainId,string triggerEvent,IReadOnlyDictionary<string,string> context,
        IReadOnlyDictionary<string,string> grants,long nowMs)
    {
        if(!chains.TryGetValue(chainId,out var chain)||chain.TriggerEvent!=triggerEvent||
            !context.TryGetValue(chain.ConditionKey,out var condition)||condition!=chain.ConditionValue)return new(false,false,[]);
        var output=new List<AutomationExecution>();string? current=chain.StartStep;bool unauthorized=false;
        for(int depth=0;current?.Length>0&&depth<16;depth++)
        {
            var step=chain.Steps.Single(x=>x.Id==current);grants.TryGetValue(step.Command.Capability,out string? grant);
            if(step.Command.Capability!="mock."+step.Command.Action||
                grant is null||!broker.Authorize(grant,step.Command.Capability,nowMs))
            {
                output.Add(new(++executionIds,step.Id,step.Command.Id,false,"Unauthorized"));unauthorized=true;current=step.NextFailure;continue;
            }
            var command=step.Command with{Parameters=new(step.Command.Parameters,StringComparer.Ordinal)};
            var result=adapter.Execute(command,new AutomationExecutionPermit(command));output.Add(new(++executionIds,step.Id,step.Command.Id,result.Success,result.Error??"Mock accepted"));
            current=result.Success?step.NextSuccess:step.NextFailure;
        }
        if(current?.Length>0)output.Add(new(++executionIds,current,"",false,"Depth limit"));
        return new(output.Count>0&&output[^1].Success&&!unauthorized,unauthorized,output);
    }
    private static bool HasCycle(string id,Dictionary<string,AutomationStep> steps,HashSet<string> active,HashSet<string> done)
    {
        if(active.Contains(id))return true;if(done.Contains(id)||!steps.TryGetValue(id,out var step))return false;active.Add(id);
        foreach(var next in new[]{step.NextSuccess,step.NextFailure})if(next.Length>0&&HasCycle(next,steps,active,done))return true;
        active.Remove(id);done.Add(id);return false;
    }
}
