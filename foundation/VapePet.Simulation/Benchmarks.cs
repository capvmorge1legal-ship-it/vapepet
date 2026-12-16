using System.Diagnostics;
using VapePet.Core;
using VapePet.Intelligence;

namespace VapePet.Simulation;

public sealed record BrainBenchmarkResult(int Decisions,double ElapsedMs,double CpuMs,double AverageMicroseconds,
    long AllocatedBytes,long ManagedBytes,string LastDecisionHash);

public static class SimulationBenchmarks
{
    public static BrainBenchmarkResult BrainDecisions(int count=10_000)
    {
        if(count<1000||count>1_000_000)throw new ArgumentOutOfRangeException(nameof(count));
        var brain=new UtilityBrain(new SeededRandom(9182));var options=UtilityBrain.DefaultOptions();
        var capabilities=options.Select(x=>x.RequiredCapability).ToHashSet();
        var personality=PersonalityVector.For(PersonalityPreset.Balanced);BrainDecision? last=null;
        long allocated=GC.GetAllocatedBytesForCurrentThread();long managed=GC.GetTotalMemory(true);
        var cpu=Process.GetCurrentProcess().TotalProcessorTime;var watch=Stopwatch.StartNew();
        for(int i=0;i<count;i++)
        {
            var context=new DecisionContext(i*500L,8+i%24,EmotionVector.Baseline,personality,i%5==0,i%7==0,
                true,i%3600,i%3!=0,capabilities,new Dictionary<string,float>(),[],0,0);
            last=brain.Decide(context,options,true)??throw new InvalidOperationException("Benchmark decision unavailable");
        }
        watch.Stop();return new(count,watch.Elapsed.TotalMilliseconds,
            (Process.GetCurrentProcess().TotalProcessorTime-cpu).TotalMilliseconds,
            watch.Elapsed.TotalMilliseconds*1000/count,GC.GetAllocatedBytesForCurrentThread()-allocated,
            GC.GetTotalMemory(false),StableHash.OfState(last));
    }
}
