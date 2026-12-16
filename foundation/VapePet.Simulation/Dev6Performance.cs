using System.Diagnostics;
using VapePet.Core;

namespace VapePet.Simulation;

public sealed record Dev6OperationMeasurement(string Operation,int Iterations,double ElapsedMs,double MicrosecondsPerOperation,long AllocatedBytes,double BytesPerOperation);
public sealed record Dev6PerformanceReport(string MeasurementKind,IReadOnlyList<Dev6OperationMeasurement> Operations,int Tasks,int Notes,int VirtualFiles,int Workspaces,int MaximumWorkspaceHistory,int ClipboardItems,int ActiveSubscriptions,long RetainedManagedBytes,bool RealInteractiveFpsMeasured,bool LiveApplicationCpuRamMeasured,string Disclaimer);

public static class Dev6Performance
{
    public static Dev6PerformanceReport Measure()
    {
        using var runtime=new ProductivityRuntime(8607);for(int i=0;i<5;i++)runtime.Workspaces.Create("Workspace "+i,"synthetic","project-"+(i%2),i%2==0?"work":"custom");
        for(int i=0;i<64;i++)runtime.Tasks.Add(new(){Text="Synthetic task "+(i%16)+" "+i,WorkspaceId=runtime.Workspaces.Workspaces[i%5].Id,ProjectId="project-"+(i%2),Priority=i%5,DueAtMs=i*60_000,Tags=["tag"+(i%4)]},0);
        for(int i=0;i<128;i++)runtime.Notes.Create(new(){Title="Note "+i,Text="Synthetic note content "+(i%17),Category="cat"+(i%4),WorkspaceId=runtime.Workspaces.Workspaces[i%5].Id,Tags=["tag"+(i%3)]},i);
        string hash=StableHash.OfText("same");for(int i=0;i<512;i++)runtime.Files.Add(new(){Id="file-"+i,Path="/synthetic/inbox/"+(i%32)+"/file-"+i+".txt",Size=i%2==0?12:i,ContentHash=i%2==0?hash:StableHash.OfText(i.ToString()),Category="documents",ModifiedAtMs=i});
        runtime.Clipboard.HistoryEnabled=true;for(int i=0;i<128;i++)runtime.Clipboard.AddSynthetic("Safe synthetic clipboard item "+i,"load",i);
        var operations=new List<Dev6OperationMeasurement>();operations.Add(Measure("tasks.search",2000,()=>runtime.Tasks.Search("Synthetic task 1")));int switchIndex=0;
        operations.Add(Measure("notes.search",2000,()=>runtime.Notes.Search("Synthetic note")));operations.Add(Measure("workspace.switch",500,()=>runtime.Workspaces.Switch(runtime.Workspaces.Workspaces[switchIndex++%5].Id,runtime.Simulation.Clock.NowMs)));
        operations.Add(Measure("text.preview_apply",2000,()=>{var preview=runtime.Text.Preview("layout","Ghbdtn");runtime.Text.Apply(preview.Id);}));
        operations.Add(Measure("files.search",2000,()=>runtime.Files.Search("file-",".txt")));operations.Add(Measure("briefing.build",500,()=>runtime.Briefing.Build("day",1000)));
        GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();long retained=GC.GetTotalMemory(false);
        return new("Offline bounded synthetic workloads; timings are not interactive FPS",operations,runtime.Tasks.Tasks.Count,runtime.Notes.Notes.Count,runtime.Files.Files.Count,
            runtime.Workspaces.Workspaces.Count,runtime.Workspaces.Workspaces.Max(x=>x.History.Count),runtime.Clipboard.Entries.Count(x=>!x.Deleted),0,retained,false,false,
            "No real clipboard, files, applications, desktop, microphone, provider or live VapePet process was used. Allocations and retained bytes describe this offline workload only.");
    }
    private static Dev6OperationMeasurement Measure(string operation,int iterations,Action action)
    {
        action();long before=GC.GetAllocatedBytesForCurrentThread();var watch=Stopwatch.StartNew();for(int i=0;i<iterations;i++)action();watch.Stop();long allocated=GC.GetAllocatedBytesForCurrentThread()-before;
        return new(operation,iterations,watch.Elapsed.TotalMilliseconds,watch.Elapsed.TotalMilliseconds*1000/iterations,allocated,allocated/(double)iterations);
    }
}
