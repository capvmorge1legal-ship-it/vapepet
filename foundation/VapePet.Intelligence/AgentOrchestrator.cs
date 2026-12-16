using VapePet.Core;

namespace VapePet.Intelligence;

public enum AgentKind { Life, Music, Productivity, Entertainment, Rest, Interaction, Routine, Recovery }
public sealed record AgentProposal(long ProposalId,AgentKind Agent,string ActionId,float Adjustment,
    int Priority,int ResourceCost,string Reason);
public sealed record OrchestrationResult(BrainDecision Decision,IReadOnlyList<AgentProposal> Proposals,
    long? SelectedProposalId,string SelectionExplanation);
public interface IProposalAgent
{
    AgentKind Kind { get; }
    AgentProposal? Propose(long proposalId,DecisionContext context);
}

public sealed class RuleProposalAgent(AgentKind kind) : IProposalAgent
{
    public AgentKind Kind { get; }=kind;
    public AgentProposal? Propose(long id,DecisionContext c)
    {
        if(c.TimeMs<0||c.RecentErrors<0)return null;
        return Kind switch
        {
            AgentKind.Music when c.MusicAvailable=>new(id,Kind,"music_dance",1.10f,80,2,"Музыка доступна: музыкальная реакция имеет контекстный приоритет"),
            AgentKind.Productivity when c.Working=>new(id,Kind,"work_companion",.85f,65,2,"Явный рабочий режим: спокойное сопровождение"),
            AgentKind.Entertainment when c.HasToy=>new(id,Kind,"toy_play",.30f,35,2,"Доступен игровой предмет"),
            AgentKind.Rest when c.Hour>=23||c.Hour<6||c.Emotions.Energy<.30f=>new(id,Kind,"sleep",.72f,55,1,"Ночь или низкая энергия: требуется восстановление"),
            AgentKind.Rest=>new(id,Kind,"quiet_rest",.08f,20,1,"Поддержание спокойного периода"),
            AgentKind.Interaction when c.IdleSeconds<5=>new(id,Kind,"groom",.16f,40,1,"Недавнее присутствие пользователя: мягкая реакция"),
            AgentKind.Routine when c.Hour is >=6 and <=10=>new(id,Kind,"wake",.34f,45,1,"Утренний контекст распорядка"),
            AgentKind.Routine when c.Hour>=21=>new(id,Kind,"quiet_rest",.28f,45,1,"Вечерний переход к спокойному режиму"),
            AgentKind.Recovery when c.RecentErrors>0||c.RecentCancellations>3=>new(id,Kind,"quiet_rest",.78f,75,1,"После ошибок выбирается безопасное восстановление"),
            AgentKind.Life when c.Emotions.Curiosity>.65f=>new(id,Kind,"explore",.12f,25,2,"Любопытство поддерживает исследование"),
            AgentKind.Life=>new(id,Kind,"groom",.04f,20,1,"Нейтральное самостоятельное занятие"),
            _=>null
        };
    }
}

public sealed class AgentOrchestrator
{
    private readonly IReadOnlyList<IProposalAgent> agents;
    private readonly Dictionary<AgentKind,long> lastSelected=[];
    private long proposalIds;
    public AgentOrchestrator(IEnumerable<IProposalAgent>? agents=null)=>this.agents=(agents??Enum.GetValues<AgentKind>().Select(x=>new RuleProposalAgent(x))).ToArray();
    public int ResourceBudget { get; set; }=8;
    public int MaxProposals =>agents.Count;
    public OrchestrationResult? Decide(UtilityBrain brain,DecisionContext context,bool force=false)
    {
        var proposals=new List<AgentProposal>();int cost=0;
        foreach(var agent in agents)
        {
            if(proposals.Count>=8)break;var proposal=agent.Propose(++proposalIds,context);
            if(proposal is null)continue;
            if(proposal.ResourceCost<0||cost+proposal.ResourceCost>ResourceBudget)continue;
            if(lastSelected.TryGetValue(agent.Kind,out long last)&&context.TimeMs-last<1000&&!force)continue;
            proposals.Add(proposal);cost+=proposal.ResourceCost;
        }
        var adjustments=new Dictionary<string,float>(StringComparer.Ordinal);
        foreach(var group in proposals.GroupBy(x=>x.ActionId))
            adjustments[group.Key]=group.Max(x=>x.Adjustment);
        var decision=brain.Decide(context,UtilityBrain.DefaultOptions(),force,adjustments);
        if(decision is null)return null;
        var selected=proposals.Where(x=>x.ActionId==decision.ActionId).OrderByDescending(x=>x.Adjustment).ThenByDescending(x=>x.Priority).FirstOrDefault();
        if(selected is not null)lastSelected[selected.Agent]=context.TimeMs;
        string explanation=selected is null?"Выбран базовый Utility score без агентского предложения":
            $"{selected.Agent}: {selected.Reason}; корректировка {selected.Adjustment:+0.00;-0.00}; остальные предложения остаются только альтернативами";
        return new(decision,proposals,selected?.ProposalId,explanation);
    }
}
