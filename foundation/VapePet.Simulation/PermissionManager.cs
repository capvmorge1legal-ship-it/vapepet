using VapePet.Core;

namespace VapePet.Simulation;

public sealed record PermissionPreview(string Subject,string Operation,string Description,bool Sensitive);
public sealed record PermissionAudit(long TimeMs,string Subject,string Operation,string GrantId,bool Allowed,string Reason);
public sealed record ActivePermissionOperation(string OperationId,string Subject,long StartedMs,bool CancelRequested);

/// <summary>Owner-issued, subject-bound grants over the existing CapabilityBroker. Packages cannot grant themselves permissions.</summary>
public sealed class PermissionManager
{
    private readonly CapabilityBroker broker;private readonly Dictionary<string,string> owners=new(StringComparer.Ordinal);private readonly Dictionary<string,HashSet<string>> subjects=new(StringComparer.Ordinal);
    private readonly PriorityQueue<string,long> expirations=new();
    private readonly Dictionary<string,ActivePermissionOperation> active=new(StringComparer.Ordinal);private readonly Queue<PermissionAudit> audit=[];
    public PermissionManager(CapabilityBroker broker)=>this.broker=broker;
    public IReadOnlyList<PermissionPreview> Preview(string subject,IEnumerable<string> operations)=>operations.Distinct(StringComparer.Ordinal).OrderBy(x=>x,StringComparer.Ordinal)
        .Select(x=>new PermissionPreview(subject,x,Description(x),x.StartsWith("settings.",StringComparison.Ordinal)||x.StartsWith("filesystem.",StringComparison.Ordinal))).ToArray();
    public CapabilityGrant Grant(string subject,string operation,long nowMs,int ttlSeconds=60,int maxUses=1)
    {
        if(string.IsNullOrWhiteSpace(subject)||subject.Length>100)throw new ArgumentOutOfRangeException(nameof(subject));
        ForgetExpired(broker.ExpirationTime(nowMs));
        var grant=broker.Grant(operation,nowMs,ttlSeconds,maxUses);
        owners.Add(grant.GrantId,subject);if(!subjects.TryGetValue(subject,out var ids))subjects[subject]=ids=new(StringComparer.Ordinal);ids.Add(grant.GrantId);expirations.Enqueue(grant.GrantId,grant.ExpiresAtMs);
        Audit(new(nowMs,subject,operation,grant.GrantId,true,"Owner grant issued"));return grant;
    }
    public Dictionary<string,string> Grants(string subject,IEnumerable<string> operations,long nowMs,int ttlSeconds=60,int maxUses=1)
    {
        var issued=new Dictionary<string,string>(StringComparer.Ordinal);
        try
        {
            foreach(string operation in operations.Distinct(StringComparer.Ordinal))
                issued.Add(operation,Grant(subject,operation,nowMs,ttlSeconds,maxUses).GrantId);
            return issued;
        }
        catch
        {
            foreach(string id in issued.Values)
            {
                broker.Revoke(id);
                Forget(id);
            }
            throw;
        }
    }

    private void ForgetExpired(long nowMs)
    {
        while(expirations.TryPeek(out string? id,out long expiry)&&expiry<=nowMs)
        {
            expirations.Dequeue();
            Forget(id);
        }
    }

    private void Forget(string id)
    {
        if(!owners.Remove(id,out var subject))return;
        if(subjects[subject].Remove(id)&&subjects[subject].Count==0)subjects.Remove(subject);
    }
    public bool Authorize(string subject,string grantId,string operation,long nowMs)
    {
        ForgetExpired(broker.ExpirationTime(nowMs));
        bool owner=owners.TryGetValue(grantId,out string? actual)&&actual==subject;if(!owner){Audit(new(nowMs,subject,operation,grantId,false,"Grant subject mismatch"));return false;}
        bool allowed=broker.Authorize(grantId,operation,nowMs);Audit(new(nowMs,subject,operation,grantId,allowed,allowed?"allowed":"CapabilityBroker denied"));return allowed;
    }
    public bool Owns(string subject,IEnumerable<string> operations,IReadOnlyDictionary<string,string> presented)
        =>operations.All(x=>presented.TryGetValue(x,out string? id)&&owners.TryGetValue(id,out string? owner)&&owner==subject);
    public int RevokeSubject(string subject,long nowMs)
    {
        int count=0;
        if(subjects.Remove(subject,out var ids))
            foreach(string id in ids){owners.Remove(id);if(broker.Revoke(id))count++;}
        foreach(var operation in active.Values.Where(x=>x.Subject==subject).ToArray())active[operation.OperationId]=operation with{CancelRequested=true};
        Audit(new(nowMs,subject,"*","",true,"Subject grants revoked; active operations marked for safe cancellation"));return count;
    }
    public bool Revoke(string subject,string grantId,long nowMs)
    {
        if(!owners.TryGetValue(grantId,out string? owner)||owner!=subject)return false;bool revoked=broker.Revoke(grantId);
        if(revoked)
        {
            Forget(grantId);
            foreach(var operation in active.Values.Where(x=>x.Subject==subject).ToArray())
                active[operation.OperationId]=operation with{CancelRequested=true};
        }
        Audit(new(nowMs,subject,"*",grantId,revoked,revoked?"Grant revoked":"Grant missing"));return revoked;
    }
    public bool Begin(string operationId,string subject,long nowMs)
    {if(string.IsNullOrWhiteSpace(operationId)||active.ContainsKey(operationId))return false;active.Add(operationId,new(operationId,subject,nowMs,false));return true;}
    public bool CancellationRequested(string operationId)=>active.TryGetValue(operationId,out var operation)&&operation.CancelRequested;
    public void End(string operationId)=>active.Remove(operationId);
    public IReadOnlyList<ActivePermissionOperation> Active=>active.Values.OrderBy(x=>x.OperationId,StringComparer.Ordinal).ToArray();
    public IReadOnlyList<PermissionAudit> AuditLog=>audit.ToArray();
    public IReadOnlyList<CapabilityAudit> BrokerAudit=>broker.AuditLog;
    private void Audit(PermissionAudit item){audit.Enqueue(item);if(audit.Count>256)audit.Dequeue();}
    private static string Description(string operation)=>operation switch
    {
        "companion.timer"=>"Создание и отмена локальных напоминаний","companion.note"=>"Создание локальных заметок","companion.task"=>"Изменение задач Companion",
        "settings.mode"=>"Изменение режима питомца","settings.activity"=>"Изменение активности питомца","scenario.builtin"=>"Запуск разрешённого встроенного сценария",
        "workspace.manage"=>"Переключение synthetic рабочего пространства","filesystem.virtual"=>"Изменение только виртуального каталога",_=>operation
    };
}
