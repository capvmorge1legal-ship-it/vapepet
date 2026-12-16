using System.Text.Json;
using VapePet.Core;

namespace VapePet.Simulation;

public sealed record AiToolProposal(string CallId,string RequestId,string ToolId,string ParametersJson);
public sealed record AiToolResult(string CallId,string ToolId,string Status,bool Success,string Message,Dictionary<string,string> Output)
{
    public static AiToolResult From(AiToolResult result,string status)=>new(result.CallId,result.ToolId,status,result.Success,result.Message,result.Output);
}

/// <summary>AI proposals are executed only through the existing SkillEngine and its CapabilityBroker.</summary>
public sealed class AiToolCallingEngine
{
    private readonly SkillEngine skills;
    private readonly AiSecurityGateway security;
    private readonly Dictionary<string,AiToolProposal> proposals=new(StringComparer.Ordinal);
    private readonly Dictionary<string,AiToolResult> completed=new(StringComparer.Ordinal);
    private readonly Dictionary<string,string> fingerprints=new(StringComparer.Ordinal);
    private readonly HashSet<string> cancelled=new(StringComparer.Ordinal);
    public int ExecutedCount { get;private set; }
    public int ActiveCalls { get;private set; }
    public AiToolCallingEngine(SkillEngine skills,CompanionEngine companion,AiSecurityGateway security,
        Func<string,OperationResult>? animationProposal=null,Func<string,OperationResult>? widgetShow=null)
    {
        this.skills=skills;this.security=security;
        skills.Register(new("task.create",1,"Создать задачу через существующий Companion",["companion.task"],new(){["text"]=new("string",true)},false,[]),
            call=>{var result=companion.AddTask(call.Parameters["text"].GetString()??"");return new(result.Success,result.Error,new());});
        if(animationProposal is not null)skills.Register(new("animation.propose",1,"Передать предложение анимации в Brain adapter",["animation.propose"],
            new(){["action"]=new("string",true)},true,[]),call=>{var result=animationProposal(call.Parameters["action"].GetString()??"");return new(result.Success,result.Error,new());});
        if(widgetShow is not null)skills.Register(new("widget.show",1,"Показать существующий виджет",["widget.show"],new(){["id"]=new("string",true)},true,[]),
            call=>{var result=widgetShow(call.Parameters["id"].GetString()??"");return new(result.Success,result.Error,new());});
    }
    public OperationResult Propose(AiToolProposal proposal)
    {
        if(string.IsNullOrWhiteSpace(proposal.CallId)||proposal.CallId.Length>100||string.IsNullOrWhiteSpace(proposal.RequestId)||proposal.RequestId.Length>100||
            proposal.ParametersJson.Length>8192||proposals.ContainsKey(proposal.CallId))return OperationResult.Fail("Invalid or duplicate tool proposal");
        if(security.Policy.AllowedTools.Contains(proposal.ToolId)==false)return OperationResult.Fail("unknown-tool");
        try
        {
            using var json=JsonDocument.Parse(proposal.ParametersJson);if(json.RootElement.ValueKind!=JsonValueKind.Object)return OperationResult.Fail("Tool parameters must be an object");
            if(json.RootElement.EnumerateObject().Count()>16)return OperationResult.Fail("Too many tool parameters");
        }
        catch(JsonException){return OperationResult.Fail("Malformed tool parameters");}
        proposals.Add(proposal.CallId,proposal with{});return OperationResult.Ok();
    }
    public AiToolResult Execute(string callId,IReadOnlyDictionary<string,string>? grants,long nowMs,bool ownerConfirmedSensitive=false,bool shadowMode=false,
        CancellationToken cancellationToken=default)
    {
        if(!proposals.TryGetValue(callId,out var proposal))return new(callId,"","Rejected",false,"Unknown tool proposal",new());
        string fingerprint=StableHash.OfText(proposal.RequestId+"|"+proposal.ToolId+"|"+proposal.ParametersJson);
        if(completed.TryGetValue(callId,out var same))return AiToolResult.From(same,"Duplicate");
        if(fingerprints.TryGetValue(fingerprint,out var previousId)&&completed.TryGetValue(previousId,out var repeated))return AiToolResult.From(repeated,"Duplicate");
        if(cancelled.Contains(callId)||cancellationToken.IsCancellationRequested)return new(callId,proposal.ToolId,"Cancelled",false,"Tool call cancelled",new());
        if(shadowMode)
        {
            var shadow=new AiToolResult(callId,proposal.ToolId,"Shadow",true,"Shadow preview; SkillEngine not invoked",new());completed.Add(callId,shadow);fingerprints.Add(fingerprint,callId);return shadow;
        }
        var parameters=ParseParameters(proposal.ParametersJson);
        var authorization=security.AuthorizeTool(proposal.ToolId,proposal.ParametersJson,ExecutedCount,false,ownerConfirmedSensitive,nowMs);
        if(!authorization.Success)return new(callId,proposal.ToolId,"Rejected",false,authorization.Error??"Rejected",new());
        ActiveCalls++;
        try
        {
            var result=skills.Invoke(proposal.ToolId,parameters,cancellationToken,grants);ExecutedCount++;
            var output=new AiToolResult(callId,proposal.ToolId,result.Success?"Executed":"Rejected",result.Success,result.Error??"Skill result accepted",result.Output);
            completed.Add(callId,output);fingerprints.Add(fingerprint,callId);return output;
        }
        finally{ActiveCalls--;}
    }
    public OperationResult ProposeAnimation(string callId,string requestId,string action)=>Propose(new(callId,requestId,"animation.propose",JsonSerializer.Serialize(new{action})));
    public bool Cancel(string callId)=>proposals.ContainsKey(callId)&&!completed.ContainsKey(callId)&&cancelled.Add(callId);
    private static Dictionary<string,JsonElement> ParseParameters(string json)=>JsonSerializer.Deserialize<Dictionary<string,JsonElement>>(json)??new(StringComparer.Ordinal);
}

/// <summary>Proposal-only bridge to the existing AgentOrchestrator. It never starts a plan.</summary>
public sealed class AiAnimationProposalAgent : VapePet.Intelligence.IProposalAgent
{
    private string? action;
    private float adjustment;
    private string reason="AI proposal awaiting Brain arbitration";
    public VapePet.Intelligence.AgentKind Kind=>VapePet.Intelligence.AgentKind.Interaction;
    public int Updates { get;private set; }
    public OperationResult Set(string actionId,float weight=.12f)
    {
        if(VapePet.Intelligence.UtilityBrain.DefaultOptions().All(x=>x.ActionId!=actionId)||!float.IsFinite(weight)||weight<0||weight>.35f)
            return OperationResult.Fail("Unknown animation action or invalid proposal weight");
        action=actionId;adjustment=weight;Updates++;return OperationResult.Ok();
    }
    public void Clear()=>action=null;
    public VapePet.Intelligence.AgentProposal? Propose(long proposalId,VapePet.Intelligence.DecisionContext context)=>action is null?null:
        new(proposalId,Kind,action,adjustment,30,1,reason);
}
