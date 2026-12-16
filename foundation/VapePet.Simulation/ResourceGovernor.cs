using VapePet.Core;

namespace VapePet.Simulation;

public enum ResourceMode { Normal,Economy,Performance,Quiet,Idle }
public readonly record struct ResourceTelemetry(double CpuPercent,double MemoryMb,int QueueDepth,bool UserIdle,bool QuietRequested);
public interface IResourceTelemetrySource { ResourceTelemetry Sample(long nowMs); }
public sealed class SyntheticTelemetrySource : IResourceTelemetrySource
{
    public ResourceTelemetry Value { get;set; }=new(20,120,0,false,false);
    public ResourceTelemetry Sample(long nowMs)=>Value;
}
public sealed record ResourcePolicy(ResourceMode Mode,int DecisionIntervalMs,int SimulationStride,int DiagnosticIntervalMs,
    int QueueLimit,int WorldObjectLimit,int PlanningOptionLimit,int TemporaryDataLimit,double CpuBudget,double MemoryBudgetMb);
public sealed record ResourceTransition(long TimeMs,ResourceMode Previous,ResourceMode Current,string Reason);
public sealed record ResourceGovernorSnapshot(ResourceMode Mode,ResourcePolicy Policy,int Evaluations,int Transitions,
    long LastEvaluationMs,IReadOnlyList<ResourceTransition> History);

public sealed class ResourceGovernor
{
    private readonly IResourceTelemetrySource telemetry;
    private readonly Queue<ResourceTransition> history=[];
    private ResourceMode candidate;private long candidateSince,lastEvaluation=-1000;
    public ResourceGovernor(IResourceTelemetrySource source){telemetry=source;Mode=ResourceMode.Normal;candidate=Mode;Policy=For(Mode);}
    public ResourceMode Mode { get;private set; }
    public ResourcePolicy Policy { get;private set; }
    public int EvaluationIntervalMs { get;set; }=1000;
    public int DwellMs { get;set; }=5000;
    public int Evaluations { get;private set; }
    public int TransitionCount { get;private set; }
    public ResourceMode Evaluate(long nowMs,bool force=false)
    {
        if(nowMs<0)throw new ArgumentOutOfRangeException(nameof(nowMs));
        if(!force&&nowMs-lastEvaluation<EvaluationIntervalMs)return Mode;lastEvaluation=nowMs;Evaluations++;
        var sample=telemetry.Sample(nowMs);var desired=Select(sample);
        if(desired!=candidate){candidate=desired;candidateSince=nowMs;return Mode;}
        if(desired!=Mode&&(force||nowMs-candidateSince>=DwellMs))
        {var previous=Mode;Mode=desired;Policy=For(desired);TransitionCount++;history.Enqueue(new(nowMs,previous,Mode,$"CPU={sample.CpuPercent:0.0}; RAM={sample.MemoryMb:0.0}; queue={sample.QueueDepth}"));if(history.Count>32)history.Dequeue();}
        return Mode;
    }
    public bool ShouldDecide(long nowMs,long lastDecisionMs)=>nowMs-lastDecisionMs>=Policy.DecisionIntervalMs;
    public bool ShouldSimulate(long tickIndex)=>tickIndex%Policy.SimulationStride==0;
    public bool ShouldDiagnose(long nowMs,long lastDiagnosticMs)=>nowMs-lastDiagnosticMs>=Policy.DiagnosticIntervalMs;
    public int CapQueue(int requested)=>Math.Min(requested,Policy.QueueLimit);
    public int CapTemporaryData(int requested)=>Math.Min(requested,Policy.TemporaryDataLimit);
    public ResourceGovernorSnapshot Snapshot()=>new(Mode,Policy,Evaluations,TransitionCount,lastEvaluation,history.ToArray());
    public static ResourcePolicy For(ResourceMode mode)=>mode switch
    {
        ResourceMode.Performance=>new(mode,100,1,500,4096,64,8,2048,85,1024),
        ResourceMode.Economy=>new(mode,500,2,5000,1024,24,4,512,55,384),
        ResourceMode.Quiet=>new(mode,1000,2,10000,512,16,3,256,40,384),
        ResourceMode.Idle=>new(mode,5000,4,30000,256,12,2,128,25,256),
        _=>new(ResourceMode.Normal,250,1,2000,2048,48,8,1024,70,768)
    };
    private static ResourceMode Select(ResourceTelemetry value)
    {
        if(value.QuietRequested)return ResourceMode.Quiet;if(value.UserIdle&&value.QueueDepth==0)return ResourceMode.Idle;
        if(value.CpuPercent>=80||value.MemoryMb>=768||value.QueueDepth>=2048)return ResourceMode.Economy;
        if(value.CpuPercent<25&&value.MemoryMb<384&&value.QueueDepth<128)return ResourceMode.Performance;return ResourceMode.Normal;
    }
}

public sealed record AllocationMeasurement(string Name,int Steps,long VirtualTimeMs,double ElapsedMs,long AllocatedBytes,
    double BytesPerStep,int Decisions,int CompletedPlans,int ConfirmedSteps);
public static class FoundationProfiler
{
    public static AllocationMeasurement MeasureLife(string name,int steps,long deltaMs=150)
    {
        var simulation=new LifeSimulation(9182);simulation.Run(100,deltaMs);GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
        long startTime=simulation.Clock.NowMs;long before=GC.GetAllocatedBytesForCurrentThread();var watch=System.Diagnostics.Stopwatch.StartNew();var report=simulation.Run(steps,deltaMs);watch.Stop();
        long allocated=GC.GetAllocatedBytesForCurrentThread()-before;
        return new(name,steps,report.VirtualTimeMs-startTime,watch.Elapsed.TotalMilliseconds,allocated,allocated/(double)Math.Max(1,steps),report.Decisions,report.CompletedPlans,report.ConfirmedSteps);
    }
    public static IReadOnlyList<ResourcePolicy> RealisticPolicies()=>Enum.GetValues<ResourceMode>().Select(ResourceGovernor.For).ToArray();
}
