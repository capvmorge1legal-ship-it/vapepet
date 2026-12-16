using VapePet.Core;

namespace VapePet.Intelligence;

public enum GoalKind { Wake, Rest, Play, Explore, Music, Work, Groom }
public sealed record DecisionContext(long TimeMs, int Hour, EmotionVector Emotions, PersonalityVector Personality,
    bool Working, bool MusicAvailable, bool UserPresent, int IdleSeconds, bool HasToy,
    IReadOnlySet<string> Capabilities, IReadOnlyDictionary<string,float> Preferences,
    IReadOnlyList<string> RecentActions, int RecentCancellations, int RecentErrors);
public sealed record ActionOption(string ActionId, GoalKind Goal, string RequiredCapability, string ExpectedResult);
public sealed record DecisionAlternative(string ActionId, GoalKind Goal, float Score, string RejectionReason,
    IReadOnlyDictionary<string,float> Components);
public sealed record BrainDecision(GoalKind Goal, string ActionId, IReadOnlyList<DecisionAlternative> Alternatives,
    IReadOnlyDictionary<string,float> Components, IReadOnlyList<string> Reasons, int Priority, string ExpectedResult,
    long TimeMs);

public sealed class UtilityBrain
{
    private readonly IRandomSource random;
    private long lastDecisionMs = long.MinValue;
    public UtilityBrain(IRandomSource random) => this.random = random;
    public BrainDecision? LastDecision { get; private set; }

    public BrainDecision? Decide(DecisionContext context, IEnumerable<ActionOption> options, bool force = false,
        IReadOnlyDictionary<string,float>? proposalAdjustments = null)
    {
        if (!force && lastDecisionMs != long.MinValue && context.TimeMs-lastDecisionMs < 1000/FoundationBudgets.MaxBrainDecisionsPerSecond)
            return null;
        var candidates = new List<(ActionOption Option, Dictionary<string,float> Components, float Score)>();
        foreach (var option in options)
        {
            if (!context.Capabilities.Contains(option.RequiredCapability)) continue;
            if (option.Goal == GoalKind.Play && !context.HasToy || option.Goal == GoalKind.Music && !context.MusicAvailable) continue;
            var c = Score(option, context);
            float adjustment=proposalAdjustments?.GetValueOrDefault(option.ActionId)??0;
            if(adjustment!=0)c["agent_proposal"]=Math.Clamp(adjustment,-1,1);
            float total = c.Values.Sum();
            candidates.Add((option,c,total));
        }
        if (candidates.Count == 0) return null;
        var ordered = candidates.OrderByDescending(x=>x.Score).ThenBy(x=>x.Option.ActionId,StringComparer.Ordinal).ToArray();
        var selected = ordered[0];
        var alternatives = ordered.Skip(1).Take(5).Select(x => new DecisionAlternative(x.Option.ActionId,x.Option.Goal,
            x.Score,$"Ниже выбранного на {selected.Score-x.Score:0.000}; учтены доступность, контекст и недавние занятия",x.Components)).ToArray();
        string[] reasons = selected.Components.OrderByDescending(x=>Math.Abs(x.Value)).Take(4)
            .Select(x=>$"{x.Key}: {x.Value:+0.000;-0.000}").ToArray();
        LastDecision = new(selected.Option.Goal,selected.Option.ActionId,alternatives,selected.Components,reasons,
            selected.Option.Goal is GoalKind.Music ? 60 : 30,selected.Option.ExpectedResult,context.TimeMs);
        lastDecisionMs = context.TimeMs;
        return LastDecision;
    }

    private Dictionary<string,float> Score(ActionOption option, DecisionContext ctx)
    {
        var p=ctx.Personality; var e=ctx.Emotions;
        float baseScore = option.Goal switch { GoalKind.Rest=>.36f,GoalKind.Play=>.33f,GoalKind.Explore=>.32f,
            GoalKind.Work=>.28f,GoalKind.Wake=>.27f,GoalKind.Music=>.24f,GoalKind.Groom=>.31f,_=>0 };
        float personality = option.Goal switch
        {
            GoalKind.Play=>(p.Playfulness-.5f)*.36f+(p.Activity-.5f)*.14f,
            GoalKind.Explore=>(p.Exploration-.5f)*.34f+(p.Curiosity-.5f)*.19f,
            GoalKind.Music=>(p.Musicality-.5f)*.46f,
            GoalKind.Rest=>(p.Calm-.5f)*.24f-(p.Activity-.5f)*.14f,
            GoalKind.Work=>(p.Calm-.5f)*.17f+(p.Persistence-.5f)*.10f,
            GoalKind.Groom=>(p.Calm-.5f)*.12f,
            GoalKind.Wake=>(p.Activity-.5f)*.15f,_=>0
        };
        float emotion = option.Goal switch
        {
            GoalKind.Rest=>(1-e.Energy)*.33f+e.Sleepiness*.34f+e.Boredom*.06f,
            GoalKind.Play=>e.Energy*.17f+e.Joy*.08f-e.Sleepiness*.24f,
            GoalKind.Explore=>e.Curiosity*.23f+e.Energy*.09f-e.Sleepiness*.18f,
            GoalKind.Music=>e.Excitement*.19f+e.Energy*.08f-e.Sleepiness*.22f,
            GoalKind.Work=>e.Calm*.10f-e.Excitement*.09f,
            GoalKind.Wake=>e.Sleepiness*.37f+(1-e.Energy)*.06f,
            GoalKind.Groom=>e.Calm*.11f,_=>0
        };
        float context = option.Goal switch
        {
            GoalKind.Music=>ctx.MusicAvailable?.72f:-.8f,
            GoalKind.Work=>ctx.Working?.30f:-.12f,
            GoalKind.Play=>ctx.HasToy?.15f:-.30f,
            GoalKind.Wake=>ctx.Hour is >=6 and <=10?.20f:ctx.Hour>=23||ctx.Hour<6?-.16f:0,
            GoalKind.Rest=>ctx.Hour>=23||ctx.Hour<6?.22f:Math.Min(.15f,ctx.IdleSeconds/3600f),
            GoalKind.Explore=>ctx.UserPresent?0:.05f,
            _=>0
        };
        float recent = ctx.RecentActions.Count(x=>x==option.ActionId)*-.12f;
        float preference = ctx.Preferences.GetValueOrDefault(option.ActionId)*.35f;
        float reliability = -Math.Min(.18f,ctx.RecentErrors*.025f+ctx.RecentCancellations*.012f);
        float noise = (float)random.NextDouble()*.035f;
        return new(){["base"]=baseScore,["personality"]=personality,["emotion"]=emotion,["context"]=context,
            ["recency"]=recent,["preference"]=preference,["reliability"]=reliability,["bounded_noise"]=noise};
    }

    public static IReadOnlyList<ActionOption> DefaultOptions() =>
    [
        new("wake",GoalKind.Wake,"animation.wake","Плавное пробуждение и восстановление энергии"),
        new("sleep",GoalKind.Rest,"animation.sleep","Сон и снижение сонливости"),
        new("quiet_rest",GoalKind.Rest,"animation.rest","Спокойный отдых без привлечения внимания"),
        new("toy_play",GoalKind.Play,"world.toy","Игра с доступным предметом"),
        new("explore",GoalKind.Explore,"world.navigate","Исследование безопасной зоны"),
        new("music_dance",GoalKind.Music,"music.dance","Танец под доступную музыку"),
        new("work_companion",GoalKind.Work,"companion.timer","Ненавязчивое сопровождение работы"),
        new("groom",GoalKind.Groom,"animation.groom","Уход и спокойствие")
    ];
}
