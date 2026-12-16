using VapePet.Core;

namespace VapePet.Simulation;

public sealed class AiResourceLimits
{
    public int PerRequestInputTokens { get;set; }=16384;
    public int PerRequestOutputTokens { get;set; }=4096;
    public long DailyTokenLimit { get;set; }=100000;
    public long MonthlyTokenLimit { get;set; }=1000000;
    public decimal DailyCostLimit { get;set; }=5m;
    public decimal MonthlyCostLimit { get;set; }=50m;
    public int MaxRetries { get;set; }=2;
    public int HistoryLimit { get;set; }=512;
    public int CacheLimit { get;set; }=64;
}
public sealed record AiBudgetReservation(string ReservationId,string RequestId,string ModelId,DateTimeOffset CreatedAt,
    int EstimatedInputTokens,int EstimatedOutputTokens,decimal EstimatedCost);
public sealed record AiBudgetDecision(bool Allowed,string Reason,AiBudgetReservation? Reservation);
public sealed record AiUsageRecord(string ReservationId,string RequestId,string ModelId,DateTimeOffset Time,string Status,
    int EstimatedInputTokens,int EstimatedOutputTokens,decimal EstimatedCost,int? ActualInputTokens,int? ActualOutputTokens,decimal? ActualCost)
{
    public bool ActualTelemetryKnown=>ActualInputTokens.HasValue&&ActualOutputTokens.HasValue&&ActualCost.HasValue;
    public long BudgetInputTokens=>ActualInputTokens??EstimatedInputTokens;
    public long BudgetOutputTokens=>ActualOutputTokens??EstimatedOutputTokens;
    public decimal BudgetCost=>ActualCost??EstimatedCost;
}
public sealed record AiResourceSnapshot(ResourceMode GovernorMode,int ActiveReservations,int CachedResponses,int HistoryCount,
    long DailyEstimatedOrActualTokens,long MonthlyEstimatedOrActualTokens,decimal DailyEstimatedOrActualCost,decimal MonthlyEstimatedOrActualCost,int UnknownTelemetryCount);

/// <summary>Virtual-time budgets and bounded cache. No timers or background work.</summary>
public sealed class AiResourceManager
{
    private sealed class Pending(AiBudgetReservation reservation){public AiBudgetReservation Reservation { get; }=reservation;}
    private readonly Func<DateTimeOffset> clock;
    private readonly Dictionary<string,Pending> pending=new(StringComparer.Ordinal);
    private readonly Queue<AiUsageRecord> history=[];
    private readonly Dictionary<string,AiResponse> cache=new(StringComparer.Ordinal);
    private readonly Queue<string> cacheOrder=[];
    public AiResourceLimits Limits { get; }=new();
    public ResourceMode GovernorMode { get;private set; }=ResourceMode.Normal;
    public IReadOnlyList<AiUsageRecord> History=>history.ToArray();
    public int ActiveReservations=>pending.Count;
    public int CachedResponses=>cache.Count;
    public int EffectiveOutputLimit=>GovernorMode switch{ResourceMode.Economy=>512,ResourceMode.Quiet=>256,ResourceMode.Idle=>128,_=>Limits.PerRequestOutputTokens};
    public AiResourceManager(Func<DateTimeOffset>? clock=null)=>this.clock=clock??(()=>new DateTimeOffset(2030,1,1,0,0,0,TimeSpan.Zero));
    public void ApplyGovernor(ResourceGovernor governor)=>GovernorMode=governor.Mode;
    public AiBudgetDecision Begin(AiRequest request,AiModelDescriptor model,int retryIndex=0)
    {
        int maxRetries=GovernorMode is ResourceMode.Economy or ResourceMode.Quiet or ResourceMode.Idle?0:Limits.MaxRetries;
        if(retryIndex<0||retryIndex>maxRetries)return new(false,"retry-limit",null);
        int input=request.EstimatedInputTokens,output=Math.Min(request.MaxOutputTokens,EffectiveOutputLimit);
        if(input>Limits.PerRequestInputTokens||request.MaxOutputTokens>Limits.PerRequestOutputTokens)return new(false,"per-request-token-limit",null);
        if(output<1)return new(false,"governor-output-limit",null);
        decimal estimated=AiTokenEstimator.Cost(input,output,model);var now=clock();var existing=history.Where(x=>x.Status!="Cancelled").ToArray();
        long reservedInput=pending.Values.Sum(x=>(long)x.Reservation.EstimatedInputTokens),reservedOutput=pending.Values.Sum(x=>(long)x.Reservation.EstimatedOutputTokens);
        decimal reservedCost=pending.Values.Sum(x=>x.Reservation.EstimatedCost);
        long daily=existing.Where(x=>SameDay(x.Time,now)).Sum(x=>x.BudgetInputTokens+x.BudgetOutputTokens)+reservedInput+reservedOutput;
        long monthly=existing.Where(x=>x.Time.Year==now.Year&&x.Time.Month==now.Month).Sum(x=>x.BudgetInputTokens+x.BudgetOutputTokens)+reservedInput+reservedOutput;
        decimal dailyCost=existing.Where(x=>SameDay(x.Time,now)).Sum(x=>x.BudgetCost)+reservedCost;
        decimal monthlyCost=existing.Where(x=>x.Time.Year==now.Year&&x.Time.Month==now.Month).Sum(x=>x.BudgetCost)+reservedCost;
        if(daily+input+output>Limits.DailyTokenLimit)return new(false,"daily-token-limit",null);
        if(monthly+input+output>Limits.MonthlyTokenLimit)return new(false,"monthly-token-limit",null);
        if(dailyCost+estimated>Limits.DailyCostLimit)return new(false,"daily-cost-limit",null);
        if(monthlyCost+estimated>Limits.MonthlyCostLimit)return new(false,"monthly-cost-limit",null);
        string id="ai-budget-"+StableHash.OfText(request.RequestId+"|"+now.Ticks)[..24];
        if(pending.ContainsKey(id))return new(false,"duplicate-reservation",null);
        var reservation=new AiBudgetReservation(id,request.RequestId,model.Id,now,input,output,estimated);pending.Add(id,new(reservation));
        return new(true,"allowed",reservation);
    }
    public AiUsageRecord Complete(string reservationId,AiResponse response,AiModelDescriptor model)
    {
        var pendingItem=Take(reservationId);var usage=response.Usage;bool known=usage.InputTokens.HasValue&&usage.OutputTokens.HasValue;
        decimal? actualCost=known?AiTokenEstimator.Cost(usage.InputTokens!.Value,usage.OutputTokens!.Value,model):null;
        return Record(new(reservationId,response.RequestId,response.ModelId,clock(),"Completed",pendingItem.EstimatedInputTokens,pendingItem.EstimatedOutputTokens,
            pendingItem.EstimatedCost,usage.InputTokens,usage.OutputTokens,actualCost));
    }
    public AiUsageRecord Fail(string reservationId,string status="Failed")
    {
        var item=Take(reservationId);return Record(new(reservationId,item.RequestId,item.ModelId,clock(),status,item.EstimatedInputTokens,item.EstimatedOutputTokens,
            item.EstimatedCost,null,null,null));
    }
    public AiUsageRecord Cancel(string reservationId)=>Fail(reservationId,"Cancelled");
    public bool TryGetCached(AiRequest request,bool cacheable,out AiResponse? response)
    {
        response=null;if(!cacheable)return false;string key=CacheKey(request);
        if(!cache.TryGetValue(key,out response))return false;
        cacheOrder.Enqueue(key);while(cacheOrder.Count>Limits.CacheLimit*2)cacheOrder.Dequeue();return true;
    }
    public void StoreCached(AiRequest request,AiResponse response,bool cacheable)
    {
        if(!cacheable||response.RequestId!=request.RequestId)return;string key=CacheKey(request);
        if(!cache.TryAdd(key,response))return;cache[key]=response;cacheOrder.Enqueue(key);
        while(cache.Count>Math.Max(1,Limits.CacheLimit))
        {if(!cacheOrder.TryDequeue(out string? oldest))break;if(cache.Remove(oldest))break;}
    }
    public AiResourceSnapshot Snapshot()
    {
        var now=clock();var items=history.Where(x=>x.Status!="Cancelled").ToArray();
        return new(GovernorMode,pending.Count,cache.Count,history.Count,
            items.Where(x=>SameDay(x.Time,now)).Sum(x=>x.BudgetInputTokens+x.BudgetOutputTokens)+pending.Values.Sum(x=>(long)x.Reservation.EstimatedInputTokens+x.Reservation.EstimatedOutputTokens),
            items.Where(x=>x.Time.Year==now.Year&&x.Time.Month==now.Month).Sum(x=>x.BudgetInputTokens+x.BudgetOutputTokens)+pending.Values.Sum(x=>(long)x.Reservation.EstimatedInputTokens+x.Reservation.EstimatedOutputTokens),
            items.Where(x=>SameDay(x.Time,now)).Sum(x=>x.BudgetCost)+pending.Values.Sum(x=>x.Reservation.EstimatedCost),
            items.Where(x=>x.Time.Year==now.Year&&x.Time.Month==now.Month).Sum(x=>x.BudgetCost)+pending.Values.Sum(x=>x.Reservation.EstimatedCost),items.Count(x=>!x.ActualTelemetryKnown));
    }
    private AiBudgetReservation Take(string id){if(!pending.TryGetValue(id,out var item))throw new InvalidDataException("Unknown AI reservation");pending.Remove(id);return item.Reservation;}
    private AiUsageRecord Record(AiUsageRecord item){history.Enqueue(item);while(history.Count>Math.Clamp(Limits.HistoryLimit,16,10000))history.Dequeue();return item;}
    private static bool SameDay(DateTimeOffset left,DateTimeOffset right)=>left.Year==right.Year&&left.DayOfYear==right.DayOfYear;
    private static string CacheKey(AiRequest request)=>StableHash.OfState(new{request.ModelId,request.Prompt,request.ResponseKind,request.MaxOutputTokens,
        Context=request.Context.Select(x=>new{x.Text,x.Classification,x.Source})});
}
