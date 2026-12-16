namespace VapePet.Simulation;

public enum AiRoutingMode { OfflineOnly, Economy, Balanced, Quality, Manual }
public enum AiTaskKind { Dialogue, Question, Command, ToolCall, Knowledge, Vision, Document, StructuredData, Audio }
public sealed class AiRoutingRequest
{
    public AiTaskKind Task { get;set; }=AiTaskKind.Dialogue;
    public AiRoutingMode Mode { get;set; }=AiRoutingMode.OfflineOnly;
    public int EstimatedInputTokens { get;set; }
    public int MaxOutputTokens { get;set; }=512;
    public string PreferredModelId { get;set; }="";
    public bool AllowExternal { get;set; }
    public decimal? MaxEstimatedCost { get;set; }
    public bool OwnerAllowsRetry { get;set; }
}
public sealed record AiRejectedModel(string ModelId,string Reason);
public sealed record AiRouteDecision(bool Success,string ProviderId,string ModelId,string Explanation,
    IReadOnlyList<string> Reasons,IReadOnlyList<AiRejectedModel> Rejected,string FallbackModelId="")
{
    public static AiRouteDecision Fail(string reason,IReadOnlyList<AiRejectedModel> rejected)=>new(false,"","",reason,[reason],rejected);
}

public sealed class IntelligentRouter
{
    private readonly AiProviderEngine providers;
    public IntelligentRouter(AiProviderEngine providers)=>this.providers=providers;
    public AiRouteDecision Route(AiRoutingRequest request)
    {
        if(request.EstimatedInputTokens<0||request.MaxOutputTokens<1)return AiRouteDecision.Fail("invalid-routing-budget",[]);
        var rejected=new List<AiRejectedModel>();var candidates=new List<(AiModelDescriptor Model,IAiProvider Provider,decimal Cost,double Score)>();
        var required=Required(request.Task);
        foreach(var provider in providers.Providers)
        {
            if(!provider.IsAvailable||!provider.Configuration.Enabled){foreach(var model in provider.Models)rejected.Add(new(model.Id,"provider-unavailable"));continue;}
            if(!provider.Descriptor.IsLocal&&(request.Mode==AiRoutingMode.OfflineOnly||!request.AllowExternal))
            {foreach(var model in provider.Models)rejected.Add(new(model.Id,"privacy-or-offline-mode"));continue;}
            foreach(var model in provider.Models)
            {
                if(request.Mode==AiRoutingMode.Manual&&model.Id!=request.PreferredModelId){rejected.Add(new(model.Id,"not-manual-selection"));continue;}
                if(request.Mode!=AiRoutingMode.Manual&&request.PreferredModelId.Length>0&&model.Id!=request.PreferredModelId){rejected.Add(new(model.Id,"manual-preference-respected"));continue;}
                if((model.Capabilities&required)!=required){rejected.Add(new(model.Id,"missing-capabilities"));continue;}
                if(request.EstimatedInputTokens+request.MaxOutputTokens>Math.Min(model.MaxContextTokens,provider.Configuration.MaxContextTokens))
                {rejected.Add(new(model.Id,"context-limit"));continue;}
                if(request.MaxOutputTokens>model.MaxOutputTokens){rejected.Add(new(model.Id,"output-limit"));continue;}
                decimal cost=AiTokenEstimator.Cost(request.EstimatedInputTokens,request.MaxOutputTokens,model);
                if(request.MaxEstimatedCost.HasValue&&cost>request.MaxEstimatedCost.Value){rejected.Add(new(model.Id,"estimated-cost-limit"));continue;}
                double score=request.Mode switch
                {
                    AiRoutingMode.Economy=>(double)(100000m-cost*1000m)+model.QualityRank,
                    AiRoutingMode.Quality=>model.QualityRank*1000-(double)cost,
                    AiRoutingMode.Manual=>model.QualityRank,
                    _=>model.QualityRank*10-(double)cost*100
                };
                candidates.Add(new(model,provider,cost,score));
            }
        }
        if(request.Mode==AiRoutingMode.Manual&&request.PreferredModelId.Length==0)return AiRouteDecision.Fail("manual-model-required",rejected.Take(32).ToArray());
        var ordered=candidates.OrderByDescending(x=>x.Score).ThenBy(x=>x.Cost).ThenBy(x=>x.Model.Id,StringComparer.Ordinal).ToArray();
        if(ordered.Length==0)return AiRouteDecision.Fail("no-suitable-model",rejected.Take(32).ToArray());
        var selected=ordered[0];string fallback=request.OwnerAllowsRetry&&ordered.Length>1?ordered[1].Model.Id:"";
        var reasons=new List<string>{$"task={request.Task}",$"mode={request.Mode}",$"quality={selected.Model.QualityRank}",$"estimated cost={selected.Cost:0.########}",
            selected.Provider.Descriptor.IsLocal?"local processing":"external processing requires separate Owner approval","one model selected"};
        return new(true,selected.Provider.Descriptor.Id,selected.Model.Id,$"Selected {selected.Model.Id}: {request.Mode}, score {selected.Score:0.###}",reasons,rejected.Take(32).ToArray(),fallback);
    }
    private static AiModelCapabilities Required(AiTaskKind task)=>task switch
    {
        AiTaskKind.ToolCall=>AiModelCapabilities.Text|AiModelCapabilities.Tools,
        AiTaskKind.Knowledge or AiTaskKind.Document=>AiModelCapabilities.Text|AiModelCapabilities.Documents,
        AiTaskKind.Vision=>AiModelCapabilities.Text|AiModelCapabilities.Vision,
        AiTaskKind.StructuredData=>AiModelCapabilities.Text|AiModelCapabilities.StructuredData,
        AiTaskKind.Audio=>AiModelCapabilities.Text|AiModelCapabilities.Audio,
        _=>AiModelCapabilities.Text
    };
}
