using VapePet.Core;
using VapePet.Memory;

namespace VapePet.Simulation;

public enum DiagnosticCode { StuckPlan,StuckAction,QueueOverflow,StaleConfirmation,StateConflict,CorruptMemory,LostObject,SkillError,RepeatedAction,HostUnavailable }
public sealed record DiagnosticIncident(long IncidentId,long TimeMs,DiagnosticCode Code,string Detail,string? PlanId,long RunId);
public sealed record DiagnosticReport(IReadOnlyList<DiagnosticIncident> Incidents,int RecoveryAttempts,int SuccessfulRecoveries,bool SafeIdle);

public sealed class SelfDiagnostics
{
    private readonly Queue<DiagnosticIncident> incidents=[];
    private readonly Dictionary<DiagnosticCode,(int Count,long LastMs)> attempts=[];
    private long ids;
    public int SuccessfulRecoveries { get; private set; }
    public int RecoveryAttempts { get; private set; }
    public int MaxAttemptsPerCode { get; set; }=3;
    public DiagnosticReport InspectAndRecover(LifeSimulation simulation)
    {
        long now=simulation.Clock.NowMs;var found=new List<DiagnosticIncident>();
        if(simulation.Scheduler.Current is not null&&simulation.Scheduler.ActiveRunId!=0&&simulation.Director.Current is null)
            Add(found,now,DiagnosticCode.StaleConfirmation,"Active plan has no executor state",simulation);
        if(simulation.Director.Current is not null&&simulation.Scheduler.CurrentStep is not null&&
            now-simulation.Director.Current.TimeMs>simulation.Scheduler.CurrentStep.DurationMs+2000)
            Add(found,now,DiagnosticCode.StuckAction,"Execution receipt age exceeded",simulation);
        if(simulation.Bus.Count>=FoundationBudgets.EventQueueCapacity)Add(found,now,DiagnosticCode.QueueOverflow,"Event queue reached capacity",simulation);
        if(simulation.Bus.Snapshot().Errors.Count>0)Add(found,now,DiagnosticCode.SkillError,"Event handler errors are present",simulation);
        if(IsBridge(simulation,out var bridge)&&!bridge.HostAvailable)Add(found,now,DiagnosticCode.HostUnavailable,"Execution host disconnected",simulation);
        foreach(var item in simulation.World.Objects.Where(x=>x.State==WorldObjectState.InUse))
            if(item.ScenarioOwner!=simulation.Scheduler.Current?.Id)Add(found,now,DiagnosticCode.LostObject,"Object owner has no matching plan: "+item.Id,simulation);
        foreach(var incident in found)
        {
            incidents.Enqueue(incident);if(incidents.Count>128)incidents.Dequeue();
            if(attempts.TryGetValue(incident.Code,out var attempt)&&attempt.Count>=MaxAttemptsPerCode&&now-attempt.LastMs<3_600_000)continue;
            RecoveryAttempts++;var recovery=simulation.RecoverToIdle(incident.Code.ToString());
            attempts[incident.Code]=(attempt.Count+1,now);if(recovery.Success)SuccessfulRecoveries++;
        }
        return new(found,RecoveryAttempts,SuccessfulRecoveries,simulation.Scheduler.Current is null&&simulation.Director.Current is null&&
            simulation.World.Objects.All(x=>x.State!=WorldObjectState.InUse));
    }
    public IReadOnlyList<DiagnosticIncident> Snapshot()=>incidents.ToArray();
    private void Add(List<DiagnosticIncident> list,long now,DiagnosticCode code,string detail,LifeSimulation simulation)=>
        list.Add(new(++ids,now,code,detail,simulation.Scheduler.Current?.Id,simulation.Scheduler.ActiveRunId));
    private static bool IsBridge(LifeSimulation simulation,out LiveExecutionBridge bridge)
    {bridge=(simulation.Director as LiveExecutionBridge)!;return bridge is not null;}
}

public enum FaultKind { LostConfirmation,StaleConfirmation,HostRejection,HostDisconnect,CorruptMemory,WrongObjectOwner,InvalidSkill }
public sealed record FaultExperimentResult(FaultKind Fault,bool Detected,bool Recovered,string Details);

public sealed class FaultInjectionHarness
{
    public FaultExperimentResult Execution(FaultKind fault)
    {
        var host=new FakeExecutionHost();var bridge=new LiveExecutionBridge(host);
        switch(fault)
        {
            case FaultKind.LostConfirmation:host.DropConfirmations=true;break;
            case FaultKind.HostRejection:host.RejectStarts=true;break;
            case FaultKind.HostDisconnect:host.SetConnected(false,0);break;
            case FaultKind.StaleConfirmation:host.OutOfOrder=true;break;
            default:return new(fault,false,false,"Fault is not an execution fault");
        }
        var started=bridge.Start(new(41,7,"walk","fault-plan",0,900,30,true,EventSource.System),0);
        string? terminal=null;
        for(long time=100;time<=4000;time+=100)
        {
            if(fault==FaultKind.HostDisconnect&&time==1000)host.SetConnected(true,time);
            if(fault==FaultKind.StaleConfirmation&&time==1200)
                bridge.Start(new(42,8,"walk","fault-plan-2",0,900,30,true,EventSource.System),time);
            foreach(var receipt in bridge.Tick(time))if(receipt.Reason is not null)terminal=receipt.Reason;
        }
        bool detected=terminal is not null||!started.Success;
        bool recovered=bridge.Current is null&&(fault!=FaultKind.LostConfirmation||bridge.Completed==0)&&
            (fault!=FaultKind.HostDisconnect||bridge.HostAvailable);
        return new(fault,detected,recovered,$"Started={started.Success}; Terminal={terminal??"none"}; Completed={bridge.Completed}; Cancelled={bridge.Cancelled}");
    }
    public FaultExperimentResult Memory(string syntheticPath)
    {
        foreach(string file in new[]{syntheticPath,syntheticPath+".bak",syntheticPath+".tmp"})if(File.Exists(file))File.Delete(file);
        var store=new MemoryStore(syntheticPath);var bank=new MemoryBank();bank.Remember("synthetic","fault","checkpoint",1);
        var saved=store.Save(bank.Capture(1));if(!saved.Success)return new(FaultKind.CorruptMemory,false,false,saved.Error??"Save failed");
        bank.Remember("synthetic","fault","newer",2);saved=store.Save(bank.Capture(2));if(!saved.Success)return new(FaultKind.CorruptMemory,false,false,saved.Error??"Second save failed");
        File.WriteAllText(syntheticPath,"{broken");var loaded=store.Load();
        return new(FaultKind.CorruptMemory,loaded.Status=="Recovered",loaded.Document is not null,loaded.Status);
    }
    public FaultExperimentResult WrongObjectOwner()
    {
        var world=new VirtualWorld();world.Spawn("fault-toy","yarn",new(700,400),new(20,20),["play"],0);
        world.BeginInteraction("fault-toy","play","owner-a");var wrong=world.CancelInteraction("fault-toy","owner-b");
        var recovered=world.CancelInteraction("fault-toy","owner-a");
        return new(FaultKind.WrongObjectOwner,!wrong.Success,recovered.Success,"Wrong owner rejected; actual owner released object");
    }
    public FaultExperimentResult InvalidSkill(LifeSimulation simulation)
    {
        var result=simulation.Skills.Invoke("desktop.delete",new());
        return new(FaultKind.InvalidSkill,!result.Success,!result.Success,result.Error??"Unknown error");
    }
}
