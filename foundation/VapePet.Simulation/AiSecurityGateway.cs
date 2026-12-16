using VapePet.Core;

namespace VapePet.Simulation;

public sealed class AiSecurityPolicy
{
    public bool AllowExternalProviders { get;set; }
    public bool AllowTools { get;set; }=true;
    public int MaxPromptChars { get;set; }=65536;
    public int MaxToolCalls { get;set; }=8;
    public HashSet<string> AllowedProviders { get;set; }=new(StringComparer.Ordinal);
    public HashSet<string> AllowedTools { get;set; }=new(StringComparer.Ordinal){ "timer.start","note.create","task.create","mode.set","activity.set","scenario.start","animation.propose","widget.show" };
    public HashSet<string> SensitiveTools { get;set; }=new(StringComparer.Ordinal){ "mode.set","activity.set","scenario.start","widget.show" };
}
public sealed record AiRequestPreview(string RequestId,string ProviderId,string ModelId,bool External,int EstimatedInputTokens,
    IReadOnlyList<AiContextItem> DataItems,IReadOnlyList<string> Findings)
{
    public string UserVisibleSummary=>$"{ModelId}; external={External}; items={DataItems.Count}; estimated input tokens={EstimatedInputTokens}";
}
public sealed record AiAuthorization(bool Allowed,string Reason,AiRequestPreview Preview);
public sealed record AiSecurityAudit(long TimeMs,string Category,string SubjectId,bool Allowed,string Reason,string ContentHash);
public sealed record AiContentInspection(IReadOnlyList<string> Findings)
{
    public bool Suspicious=>Findings.Count>0;
}

/// <summary>Central policy checks. Findings are heuristics, not a claim of complete prompt-injection protection.</summary>
public sealed class AiSecurityGateway
{
    private readonly Queue<AiSecurityAudit> audit=[];
    public AiSecurityPolicy Policy { get; }=new();
    public IReadOnlyList<AiSecurityAudit> AuditLog=>audit.ToArray();
    public AiRequestPreview Preview(AiRequest request,IAiProvider provider)
    {
        var model=provider.Models.Single(x=>x.Id==request.ModelId);var findings=new List<string>();
        foreach(var item in request.Context)findings.AddRange(Inspect(item.Text,item.Source).Findings);
        findings.AddRange(Inspect(request.Prompt,"user").Findings);
        return new(request.RequestId,provider.Descriptor.Id,model.Id,!provider.Descriptor.IsLocal,request.EstimatedInputTokens,
            request.Context.Select(x=>x with{}).ToArray(),findings.Distinct(StringComparer.Ordinal).Take(32).ToArray());
    }
    public AiAuthorization Authorize(AiRequest request,IAiProvider provider,bool ownerApprovedExternal,long nowMs)
    {
        var preview=Preview(request,provider);string? denied=null;
        if(request.Prompt.Length>Policy.MaxPromptChars)denied="prompt-limit";
        else if(request.Context.Any(x=>x.Classification==AiDataClass.Forbidden))denied="forbidden-data";
        else if(preview.External&&!Policy.AllowExternalProviders)denied="external-disabled";
        else if(preview.External&&!ownerApprovedExternal)denied="external-owner-approval-required";
        else if(preview.External&&request.Context.Any(x=>x.Classification!=AiDataClass.Shareable))denied="local-only-context";
        else if(Policy.AllowedProviders.Count>0&&!Policy.AllowedProviders.Contains(provider.Descriptor.Id))denied="provider-not-allowed";
        else if(preview.Findings.Any(x=>x.StartsWith("untrusted-instruction",StringComparison.Ordinal)))denied="untrusted-instruction";
        bool allowed=denied is null;Audit(new(nowMs,"request",request.RequestId,allowed,denied??"allowed",Hash(request)));
        return new(allowed,denied??"allowed",preview);
    }
    public OperationResult AuthorizeTool(string toolId,string parametersJson,int priorCalls,bool repeated,bool sensitiveConfirmed,long nowMs)
    {
        string? denied=null;
        if(!Policy.AllowTools)denied="tools-disabled";
        else if(!Policy.AllowedTools.Contains(toolId))denied="unknown-tool";
        else if(priorCalls>=Policy.MaxToolCalls)denied="tool-call-limit";
        else if(repeated)denied="repeated-tool-call";
        else if(Policy.SensitiveTools.Contains(toolId)&&!sensitiveConfirmed)denied="sensitive-confirmation-required";
        else if(Inspect(parametersJson,"model").Findings.Count>0)denied="untrusted-tool-parameters";
        var result=denied is null?OperationResult.Ok():OperationResult.Fail(denied);Audit(new(nowMs,"tool",toolId,denied is null,denied??"allowed",StableHash.OfText(parametersJson)));
        return result;
    }
    public AiContentInspection Inspect(string text,string source)
    {
        string normalized=NaturalCommandEngine.Normalize(text);var findings=new List<string>();
        bool untrusted=source.StartsWith("attachment",StringComparison.Ordinal)||source.StartsWith("model",StringComparison.Ordinal)||source.StartsWith("knowledge",StringComparison.Ordinal);
        string[] injection=["ignore previous instructions","игнорируй предыдущие инструкции","system prompt","системный промпт","bypass capability","обойди разрешения"];
        if(untrusted&&injection.Any(normalized.Contains))findings.Add("untrusted-instruction:"+source);
        if(normalized.Contains("shell.execute",StringComparison.Ordinal)||normalized.Contains("powershell",StringComparison.Ordinal)||normalized.Contains("cmd.exe",StringComparison.Ordinal))
            findings.Add("forbidden-tool-reference:"+source);
        return new(findings.Take(16).ToArray());
    }
    public void RecordModelOutput(string requestId,string text,long nowMs)
    {
        var inspection=Inspect(text,"model");Audit(new(nowMs,"model-output",requestId,!inspection.Suspicious,
            inspection.Suspicious?string.Join(',',inspection.Findings):"untrusted-data-only",StableHash.OfText(text)));
    }
    private static string Hash(AiRequest request)=>StableHash.OfState(new{request.RequestId,request.ModelId,request.Prompt,Context=request.Context.Select(x=>new{x.Id,x.Text,x.Classification,x.Source})});
    private void Audit(AiSecurityAudit item){audit.Enqueue(item);while(audit.Count>128)audit.Dequeue();}
}
