using VapePet.Core;

namespace VapePet.Simulation;

public enum ExecutionHostKind { Fake, Real }
public enum HostMessageKind { Accepted, Rejected, FramePresented, PhaseConfirmed, Completed, Cancelled, TimedOut, Hidden, StateChanged, Disconnected, Recovered }
public sealed record HostSubmission(long OperationId,bool Accepted,string? Error=null);
public sealed record HostMessage(long MessageId,long OperationId,long RunId,long CorrelationId,
    HostMessageKind Kind,string AnimationId,long TimeMs,int Frame=0,ExecutionState Phase=ExecutionState.Idle,
    ExecutionEvidence Evidence=ExecutionEvidence.Simulated,string Detail="");

public interface IExecutionHost
{
    ExecutionHostKind Kind { get; }
    bool Connected { get; }
    int SubmitCount { get; }
    HostSubmission Submit(ExecutionRequest request,long timeMs);
    OperationResult Cancel(long operationId,long runId,long timeMs);
    IReadOnlyList<HostMessage> Tick(long timeMs,bool presentationAvailable);
}

public sealed record BridgeSnapshot(bool ShadowMode,bool HostAvailable,long? OperationId,long RunId,
    int PresentedFrames,int Started,int Completed,int Cancelled,int Rejected,int StaleMessages,int DuplicateMessages,
    int ProtocolErrors,int ShadowProposals,int HostSubmissions,IReadOnlyList<string> Diagnostics);

public sealed class FakeExecutionHost : IExecutionHost
{
    private sealed class Active
    {
        public required long OperationId { get; init; }
        public required ExecutionRequest Request { get; init; }
        public required long StartedMs { get; init; }
        public int FramesSent { get; set; }
    }
    private readonly List<HostMessage> messages=[];
    private Active? active;
    private long operationIds,messageIds;
    public ExecutionHostKind Kind=>ExecutionHostKind.Fake;
    public bool Connected { get; private set; }=true;
    public int SubmitCount { get; private set; }
    public bool AutoConfirm { get; set; }=true;
    public bool DropConfirmations { get; set; }
    public bool RejectStarts { get; set; }
    public bool OutOfOrder { get; set; }
    public int SentMessages=>checked((int)messageIds);
    public HostSubmission Submit(ExecutionRequest request,long timeMs)
    {
        SubmitCount++;long operation=++operationIds;
        if(!Connected||RejectStarts||active is not null)
        {
            string error=!Connected?"Host disconnected":RejectStarts?"Start rejected by fault injection":"Host busy";
            Add(new(NextMessage(),operation,request.RunId,request.CorrelationId,HostMessageKind.Rejected,request.AnimationId,timeMs,Detail:error));
            return new(operation,false,error);
        }
        active=new(){OperationId=operation,Request=request,StartedMs=timeMs};
        Add(new(NextMessage(),operation,request.RunId,request.CorrelationId,HostMessageKind.Accepted,request.AnimationId,timeMs));
        Add(new(NextMessage(),operation,request.RunId,request.CorrelationId,HostMessageKind.PhaseConfirmed,request.AnimationId,timeMs,Phase:ExecutionState.Prepare));
        return new(operation,true);
    }
    public OperationResult Cancel(long operationId,long runId,long timeMs)
    {
        if(active is null||active.OperationId!=operationId||active.Request.RunId!=runId)return OperationResult.Fail("Unknown host operation");
        var request=active.Request;
        active=null;
        if(!DropConfirmations)Add(new(NextMessage(),operationId,runId,request.CorrelationId,
            HostMessageKind.Cancelled,request.AnimationId,timeMs,Phase:ExecutionState.Recovery));
        return OperationResult.Ok();
    }
    public void SetConnected(bool connected,long timeMs)
    {
        if(Connected==connected)return;Connected=connected;
        if(active is not null)Add(new(NextMessage(),active.OperationId,active.Request.RunId,active.Request.CorrelationId,
            connected?HostMessageKind.Recovered:HostMessageKind.Disconnected,active.Request.AnimationId,timeMs));
    }
    public void Inject(HostMessage message)=>messages.Add(message);
    public IReadOnlyList<HostMessage> Tick(long timeMs,bool presentationAvailable)
    {
        if(Connected&&AutoConfirm&&!DropConfirmations&&active is not null)
        {
            long elapsed=timeMs-active.StartedMs;var a=active;var r=a.Request;
            if(elapsed>=Math.Max(50,r.DurationMs/6))Add(new(NextMessage(),a.OperationId,r.RunId,r.CorrelationId,HostMessageKind.PhaseConfirmed,r.AnimationId,timeMs,Phase:ExecutionState.Perform));
            if(presentationAvailable)
            {
                int count=Math.Max(3,r.RequiredFrames);
                while(a.FramesSent<count&&elapsed>=Math.Max(50,r.DurationMs*3L*(a.FramesSent+1)/(5L*count)))
                    Frame(a,++a.FramesSent,timeMs);
            }
            else if(elapsed>=r.DurationMs/5)Add(new(NextMessage(),a.OperationId,r.RunId,r.CorrelationId,HostMessageKind.Hidden,r.AnimationId,timeMs));
            if(elapsed>=r.DurationMs*4/5)Add(new(NextMessage(),a.OperationId,r.RunId,r.CorrelationId,HostMessageKind.PhaseConfirmed,r.AnimationId,timeMs,Phase:ExecutionState.Finish));
            if(elapsed>=r.DurationMs)Add(new(NextMessage(),a.OperationId,r.RunId,r.CorrelationId,HostMessageKind.Completed,r.AnimationId,timeMs,Phase:ExecutionState.Recovery));
            if((!presentationAvailable&&elapsed>=r.DurationMs/5)||elapsed>=r.DurationMs)active=null;
        }
        var output=messages.ToArray();messages.Clear();
        if(OutOfOrder&&output.Length>1)output=output.OrderByDescending(x=>x.Kind==HostMessageKind.Completed).ThenBy(x=>x.MessageId).ToArray();
        return output;
    }
    private void Frame(Active a,int frame,long time)=>Add(new(NextMessage(),a.OperationId,a.Request.RunId,a.Request.CorrelationId,
        HostMessageKind.FramePresented,a.Request.AnimationId,time,frame,ExecutionState.Perform));
    private void Add(HostMessage message)
    {
        if(messages.Any(x=>x.Kind==message.Kind&&x.OperationId==message.OperationId&&x.Frame==message.Frame&&x.Phase==message.Phase))return;
        messages.Add(message);
    }
    private long NextMessage()=>++messageIds;
}

public sealed class LiveExecutionBridge : IExecutionDirector
{
    private sealed class Active(ExecutionRequest request,long operationId,long startedMs)
    {
        public ExecutionRequest Request { get; }=request;
        public long OperationId { get; }=operationId;
        public long StartedMs { get; }=startedMs;
        public ExecutionState State { get; set; }=ExecutionState.Prepare;
        public bool Prepared { get; set; }
        public bool Performed { get; set; }
        public bool Finished { get; set; }
        public long? CompletionTimeMs { get; set; }
        public long PhaseTimeMs { get; set; }=startedMs;
        public HashSet<int> Frames { get; }=[];
        public ExecutionEvidence? Evidence { get; set; }
        public long? CancellingMs { get; set; }
        public bool CancelSent { get; set; }
    }

    private readonly IExecutionHost host;
    private readonly Func<HostMessage,bool>? verifyLiveEvidence;
    private readonly object gate=new();
    private readonly HashSet<long> seen=[];
    private readonly Queue<long> seenOrder=[];
    private readonly Queue<string> diagnostics=[];
    private readonly Queue<ExecutionReceipt> pending=[];
    private Active? active;
    private bool shadowMode;
    private long clockMs,lastRunId;
    private int hostSubmissions;

    public LiveExecutionBridge(IExecutionHost host,Func<HostMessage,bool>? verifyLiveEvidence=null)
    {
        this.host=host;
        this.verifyLiveEvidence=verifyLiveEvidence;
    }
    public ExecutionReceipt? Current { get; private set; }
    public bool ShadowMode
    {
        get { lock(gate)return shadowMode; }
        set
        {
            lock(gate)
            {
                if(value&&!shadowMode&&active is {} operation)
            {
                    // Cancel once before switching. From the moment the flag is set the host is isolated.
                    TryCancel(operation,clockMs);
                    pending.Enqueue(Finish(clockMs,"Cancelled: entering shadow mode",false));
            }
                shadowMode=value;
            }
        }
    }
    public bool HostAvailable { get; private set; }=true;
    public int Started { get; private set; }
    public int Completed { get; private set; }
    public int Cancelled { get; private set; }
    public int Rejected { get; private set; }
    public int StaleMessages { get; private set; }
    public int DuplicateMessages { get; private set; }
    public int ProtocolErrors { get; private set; }
    public int ShadowProposals { get; private set; }

    public OperationResult Start(ExecutionRequest request,long timeMs)
    {
        lock(gate)
        {
            clockMs=Math.Max(clockMs,timeMs);
            if(shadowMode)
            {
                ShadowProposals++;
                Note($"Shadow proposal {request.RunId}/{request.AnimationId}");
                return OperationResult.Fail("Shadow mode: proposal only");
            }
            if(active is not null||pending.Count>=FoundationBudgets.EventQueueCapacity||request.RunId<=lastRunId||request.DurationMs<100||
                request.RequiredFrames is <1 or >1000||string.IsNullOrWhiteSpace(request.AnimationId))
                return Reject("Bridge busy or invalid request");
            try
            {
                HostAvailable=host.Connected;
                if(!HostAvailable)return Reject("Host disconnected");
                lastRunId=request.RunId;
                hostSubmissions++;
                var submission=host.Submit(request,timeMs);
                if(!submission.Accepted)return Reject(submission.Error??"Host rejected start");
                if(submission.OperationId<=0){ProtocolErrors++;return Reject("Invalid host operation ID");}
                active=new(request,submission.OperationId,timeMs);
                Started++;
                Current=Receipt(active,timeMs);
                return OperationResult.Ok();
            }
            catch(Exception ex)
            {
                TransportFault("Submit",ex);
                return Reject("Host submission failed");
            }
        }
    }

    public OperationResult Cancel(long runId,long timeMs,string reason,bool immediate=false)
    {
        lock(gate)
        {
            clockMs=Math.Max(clockMs,timeMs);
            if(shadowMode||active is not {} operation||operation.Request.RunId!=runId)
                return OperationResult.Fail("Run ID is not active");
            operation.CancellingMs??=timeMs;
            operation.State=ExecutionState.Cancelling;
            var result=TryCancel(operation,timeMs);
            if(immediate||!result.Success)
                pending.Enqueue(Finish(timeMs,"Cancelled: "+reason,false));
            else
                Current=Receipt(operation,timeMs,reason);
            return result;
        }
    }

    public IReadOnlyList<ExecutionReceipt> Tick(long timeMs,bool presentationAvailable=true)
    {
        lock(gate)
        {
            clockMs=Math.Max(clockMs,timeMs);
            var output=new List<ExecutionReceipt>();
            while(pending.TryDequeue(out var terminal))output.Add(terminal);
            if(shadowMode)return output;
            IReadOnlyList<HostMessage> messages;
            ExecutionHostKind hostKind;
            try
            {
                HostAvailable=host.Connected;
                if(!HostAvailable)
            {
                    Abort(timeMs,"Cancelled: host disconnected",output);
                    return output;
            }
                if(active is null)return output;
                hostKind=host.Kind;
                messages=host.Tick(timeMs,presentationAvailable);
            }
            catch(Exception ex)
            {
                TransportFault("Poll",ex);
                Abort(timeMs,"Cancelled: host poll failed",output);
                return output;
            }

            foreach(var message in messages)
            {
                if(!Remember(message.MessageId)){DuplicateMessages++;continue;}
                if(message.Kind==HostMessageKind.Recovered)continue;
                if(active is not {} operation||message.OperationId!=operation.OperationId||
                    message.RunId!=operation.Request.RunId||message.CorrelationId!=operation.Request.CorrelationId||
                    message.AnimationId!=operation.Request.AnimationId)
            {
                    StaleMessages++;
                    continue;
            }
                if(message.TimeMs<operation.StartedMs||message.TimeMs>timeMs)
            {
                    StaleMessages++;
                    continue;
            }
                switch(message.Kind)
            {
                    case HostMessageKind.Disconnected:
                        HostAvailable=false;
                        Abort(timeMs,"Cancelled: host disconnected",output);
                        continue;
                    case HostMessageKind.Rejected:
                    case HostMessageKind.TimedOut:
                    case HostMessageKind.Hidden:
                    case HostMessageKind.Cancelled:
                        if(message.Kind==HostMessageKind.Rejected)Rejected++;
                        output.Add(Finish(timeMs,"Cancelled: host "+message.Kind,false));
                        continue;
            }
                if(operation.CancellingMs.HasValue||!presentationAvailable)continue;
                if(message.Kind is not (HostMessageKind.FramePresented or HostMessageKind.PhaseConfirmed or HostMessageKind.Completed))continue;
                if(!HasVerifiedEvidence(hostKind,message)||
                    operation.Evidence is {} evidence&&evidence!=message.Evidence)
            {
                    ProtocolErrors++;
                    Note("Unverified or inconsistent execution evidence");
                    continue;
            }

                switch(message.Kind)
            {
                    case HostMessageKind.FramePresented:
                        if(!operation.Performed||operation.Finished||message.TimeMs<operation.PhaseTimeMs||message.Phase!=ExecutionState.Perform||
                            message.Frame is <1 or >1000)continue;
                        if(!operation.Frames.Add(message.Frame)){DuplicateMessages++;continue;}
                        break;
                    case HostMessageKind.PhaseConfirmed:
                        if(!ConfirmPhase(operation,message.Phase,message.TimeMs))continue;
                        break;
                    case HostMessageKind.Completed:
                        // An early terminal signal cannot be made valid by a later tick.
                        if(message.TimeMs-operation.StartedMs<operation.Request.DurationMs||
                            message.Phase!=ExecutionState.Recovery)continue;
                        operation.CompletionTimeMs=Math.Max(operation.CompletionTimeMs??0,message.TimeMs);
                        break;
            }
                operation.Evidence=message.Evidence;
                if(message.Kind!=HostMessageKind.Completed)
            {
                    Current=Receipt(operation,timeMs);
                    output.Add(Current);
            }
            }

            if(active is {} remaining)
            {
                if(!presentationAvailable)
                    Abort(timeMs,"Cancelled: pet hidden",output);
                else if(remaining.CancellingMs is {} cancelledAt&&timeMs-cancelledAt>=500)
                    output.Add(Finish(timeMs,"Cancelled: safe interruption",false));
                else if(timeMs-remaining.StartedMs>remaining.Request.DurationMs+2000L)
                    Abort(timeMs,"Cancelled: confirmation timeout",output);
                else if(remaining.CancellingMs is null&&remaining.CompletionTimeMs>=remaining.PhaseTimeMs&&remaining.Finished&&
                    remaining.Frames.Count>=remaining.Request.RequiredFrames)
                    output.Add(Finish(timeMs,"Completed",true));
            }
            return output;
        }
    }

    public BridgeSnapshot Snapshot()
    {
        lock(gate)return new(shadowMode,HostAvailable,active?.OperationId,active?.Request.RunId??0,
            active?.Frames.Count??0,Started,Completed,Cancelled,Rejected,StaleMessages,DuplicateMessages,
            ProtocolErrors,ShadowProposals,hostSubmissions,diagnostics.ToArray());
    }

    private bool HasVerifiedEvidence(ExecutionHostKind hostKind,HostMessage message)
    {
        if(message.Evidence==ExecutionEvidence.Simulated)return true;
        if(message.Evidence!=ExecutionEvidence.Live||hostKind!=ExecutionHostKind.Real||verifyLiveEvidence is null)return false;
        try{return verifyLiveEvidence(message);}
        catch(Exception ex){Note("Evidence verifier failed: "+ex.GetType().Name);return false;}
    }

    private static bool ConfirmPhase(Active operation,ExecutionState phase,long timeMs)
    {
        if(timeMs<operation.PhaseTimeMs)return false;
        switch(phase)
        {
            case ExecutionState.Prepare when !operation.Prepared:
                operation.Prepared=true;
                break;
            case ExecutionState.Perform when operation.Prepared&&!operation.Performed:
                operation.Performed=true;
                break;
            case ExecutionState.Finish when operation.Performed&&!operation.Finished:
                operation.Finished=true;
                break;
            default:return false;
        }
        operation.State=phase;
        operation.PhaseTimeMs=timeMs;
        return true;
    }

    private OperationResult TryCancel(Active operation,long timeMs)
    {
        if(operation.CancelSent)return OperationResult.Ok();
        operation.CancelSent=true;
        try
        {
            var result=host.Cancel(operation.OperationId,operation.Request.RunId,timeMs);
            if(!result.Success)Note("Host cancellation refused: "+result.Error);
            return result;
        }
        catch(Exception ex)
        {
            TransportFault("Cancel",ex);
            return OperationResult.Fail("Host cancellation failed");
        }
    }

    private void Abort(long timeMs,string reason,List<ExecutionReceipt> output)
    {
        if(active is not {} operation)return;
        TryCancel(operation,timeMs);
        output.Add(Finish(timeMs,reason,false));
    }
    private OperationResult Reject(string reason){Rejected++;return OperationResult.Fail(reason);}
    private static ExecutionReceipt Receipt(Active operation,long timeMs,string? reason=null)=>
        new(operation.Request.RunId,operation.Request.CorrelationId,operation.Request.AnimationId,
            operation.State,operation.Frames.Count,operation.Evidence??ExecutionEvidence.Simulated,timeMs,reason);
    private ExecutionReceipt Finish(long timeMs,string reason,bool completed)
    {
        var operation=active!;
        var receipt=Receipt(operation,timeMs,reason) with{State=ExecutionState.Recovery};
        if(completed)Completed++;else Cancelled++;
        active=null;
        Current=null;
        return receipt;
    }
    private bool Remember(long id)
    {
        if(id<=0||!seen.Add(id))return false;
        seenOrder.Enqueue(id);
        if(seenOrder.Count>4096)seen.Remove(seenOrder.Dequeue());
        return true;
    }
    private void TransportFault(string action,Exception ex)
    {
        HostAvailable=false;
        Note($"{action} failed: {ex.GetType().Name}");
    }
    private void Note(string text){diagnostics.Enqueue(text);if(diagnostics.Count>64)diagnostics.Dequeue();}
}
