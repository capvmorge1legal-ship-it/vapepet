using System.Diagnostics;
using System.Text;

namespace VapePet.Simulation;

public sealed record Dev5Timing(string Operation,int Iterations,double ElapsedMs,double MicrosecondsPerOperation,long AllocatedBytes,double BytesPerOperation);
public sealed record Dev5PerformanceReport(string MeasurementKind,IReadOnlyList<Dev5Timing> Operations,int DialogueTurns,int DialogueHistoryCount,
    int DialogueHistoryBound,int KnowledgeDocuments,int ContextItems,int ContextTokens,int ContextTokenBudget,int ActiveStreams,int ActiveReservations,
    long RetainedManagedBytes,bool RealInteractiveFpsMeasured,bool LiveApplicationCpuRamMeasured,string Disclaimer);

public static class Dev5Performance
{
    public static Dev5PerformanceReport Measure()
    {
        using var runtime=new AiRuntime(9512);var settings=runtime.Dialogue.Settings;
        runtime.Dialogue.ApplySettings(new(){AiEnabled=settings.AiEnabled,LocalCommandsEnabled=true,LocalFallbackEnabled=true,Style="brief",HistoryLimit=16,
            MaxContextTokens=2048,RoutingMode=AiRoutingMode.OfflineOnly,PreferredModelId="mock-localmodel"});
        for(int i=0;i<180;i++)runtime.Simulation.Memory.Remember("play","synthetic yarn "+i%12,"completed",i,.4f,i+1);
        runtime.Simulation.Companion.AddTask("Synthetic performance task");runtime.Simulation.Companion.StartTimer("focus",25,0);
        for(int i=0;i<48;i++)runtime.Knowledge.Add(new(){Id="knowledge-"+i,Title="Synthetic topic "+i%8,Source="synthetic://dev5/knowledge/"+i,
            Text=$"Synthetic document {i}. Safe yarn play and calm rest are local knowledge facts. Unique token token{i}.",Metadata=new(){["group"]="group-"+i%4}});
        var bundle=runtime.Context.Build("synthetic yarn",[],180,512);var operations=new List<Dev5Timing>();
        operations.Add(Measure("context.build",1000,i=>runtime.Context.Build("synthetic yarn "+i%12,runtime.Dialogue.History,180,512)));
        operations.Add(Measure("knowledge.search",2000,i=>runtime.Knowledge.Search("safe yarn "+i%8,5,new Dictionary<string,string>{["group"]="group-"+i%4})));
        operations.Add(Measure("dialogue.shadow_local_command",250,i=>runtime.Dialogue.SendAsync(new("load-"+i,"поставь таймер на 1 минуту",ShadowMode:true)).GetAwaiter().GetResult()));
        operations.Add(Measure("voice.synthetic_tts",100,i=>runtime.Voice.PrepareSpeech("Synthetic voice sample "+i).GetAwaiter().GetResult()));
        var attachment=new AiAttachment("load-text",AiAttachmentKind.Text,"text/plain",Encoding.UTF8.GetBytes("Synthetic untrusted attachment"));
        operations.Add(Measure("multimodal.text_ingest",500,i=>runtime.Multimodal.Ingest([attachment])));
        long retained=GC.GetTotalMemory(true);int history=runtime.Dialogue.History.Count;
        return new("Offline synthetic workloads; wall-clock timings are not interactive FPS",operations,250,history,32,runtime.Knowledge.Count,
            bundle.Items.Count,bundle.EstimatedTokens,bundle.MaxTokens,runtime.Providers.ActiveStreams,runtime.Resources.ActiveReservations,retained,false,false,
            "No real provider, microphone, sound device, interactive window or live VapePet process was measured. Allocations and retained managed bytes describe this offline benchmark only.");
    }
    private static Dev5Timing Measure(string name,int iterations,Action<int> action)
    {
        action(0);long allocated=GC.GetAllocatedBytesForCurrentThread();var watch=Stopwatch.StartNew();for(int i=0;i<iterations;i++)action(i);watch.Stop();
        allocated=GC.GetAllocatedBytesForCurrentThread()-allocated;return new(name,iterations,watch.Elapsed.TotalMilliseconds,watch.Elapsed.TotalMilliseconds*1000/iterations,allocated,allocated/(double)iterations);
    }
}
