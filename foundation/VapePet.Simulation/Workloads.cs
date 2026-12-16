using System.Diagnostics;
using VapePet.Core;

namespace VapePet.Simulation;

public sealed record RuntimeMetrics(double ElapsedMs,double CpuMs,long AllocatedBytes,long ManagedBytes,
    int Gen0,int Gen1,int Gen2);
public sealed record StressVerification(int RequestedEvents,int ProcessedDiagnosticEvents,long AcceptedEvents,
    long RejectedEvents,long DuplicateEvents,int QueueRemaining,int ErrorCount,int Decisions,int CompletedPlans,
    int WorldObjects,string FinalStateHash,RuntimeMetrics Metrics);
public sealed record DaysVerification(int Days,int Steps,long VirtualTimeMs,int Decisions,int CompletedPlans,
    int CancelledPlans,int ConfirmedSteps,int Episodes,int Habits,int WorldObjects,int QueueRemaining,
    int ErrorCount,string FinalStateHash,RuntimeMetrics Metrics);

public static class SimulationWorkloads
{
    public static StressVerification RunStress(int events=100_000)
    {
        if(events<1||events>1_000_000)throw new ArgumentOutOfRangeException(nameof(events));
        var simulation=new LifeSimulation(9182);int diagnostics=0;
        simulation.Bus.Subscribe(EventKind.Diagnostic,(_,_)=>{diagnostics++;return true;});
        simulation.Enqueue(new(100,"quiet","true"));
        var before=Measurement.Start();
        for(int i=1;i<=events;i++)
        {
            simulation.Enqueue(new(i*100L,"diagnostic",$"synthetic-{i}"),record:false);
            simulation.Step(100);
        }
        var metrics=Measurement.Stop(before);var eventsState=simulation.Bus.Snapshot();
        return new(events,diagnostics,eventsState.Accepted,eventsState.Rejected,eventsState.Duplicates,
            eventsState.Count,eventsState.Errors.Count,simulation.Decisions,simulation.Scheduler.CompletedPlans,
            simulation.World.Objects.Count,simulation.StateHash(),metrics);
    }

    public static DaysVerification RunDays(int days=3,long deltaMs=150)
    {
        if(days<1||days>30||deltaMs is <100 or >250)throw new ArgumentOutOfRangeException(nameof(days));
        var simulation=new LifeSimulation(7319);int steps=checked((int)(days*86_400_000L/deltaMs));
        var before=Measurement.Start();
        for(int i=0;i<steps;i++)simulation.Step(deltaMs);
        var metrics=Measurement.Stop(before);var report=simulation.Report(steps);
        return new(days,steps,simulation.Clock.NowMs,report.Decisions,report.CompletedPlans,report.CancelledPlans,
            report.ConfirmedSteps,report.MemoryEpisodes,report.Habits,report.WorldObjects,report.Events.Count,
            report.Events.Errors.Count,report.FinalStateHash,metrics);
    }

    private sealed record Measurement(long Allocated,long Managed,int Gen0,int Gen1,int Gen2,
        TimeSpan Cpu,Stopwatch Watch)
    {
        public static Measurement Start()=>new(GC.GetAllocatedBytesForCurrentThread(),GC.GetTotalMemory(true),
            GC.CollectionCount(0),GC.CollectionCount(1),GC.CollectionCount(2),
            Process.GetCurrentProcess().TotalProcessorTime,Stopwatch.StartNew());
        public static RuntimeMetrics Stop(Measurement value)
        {
            value.Watch.Stop();
            return new(value.Watch.Elapsed.TotalMilliseconds,
                (Process.GetCurrentProcess().TotalProcessorTime-value.Cpu).TotalMilliseconds,
                GC.GetAllocatedBytesForCurrentThread()-value.Allocated,GC.GetTotalMemory(false),
                GC.CollectionCount(0)-value.Gen0,GC.CollectionCount(1)-value.Gen1,GC.CollectionCount(2)-value.Gen2);
        }
    }
}
