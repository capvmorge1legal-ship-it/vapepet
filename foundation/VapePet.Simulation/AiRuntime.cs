using VapePet.Intelligence;

namespace VapePet.Simulation;

public sealed class SyntheticAiClock
{
    public DateTimeOffset Current { get;private set; }=new(2030,1,1,0,0,0,TimeSpan.Zero);
    public void Advance(TimeSpan value)=>Current=Current.Add(value);
}

/// <summary>Composition root: one existing LifeSimulation and existing engines, plus offline DEV5 adapters.</summary>
public sealed class AiRuntime : IDisposable
{
    public SyntheticAiClock Clock { get; }=new();
    public LifeSimulation Simulation { get; }
    public AiProviderEngine Providers { get; }
    public IntelligentRouter Router { get; }
    public AiSecurityGateway Security { get; }=new();
    public AiResourceManager Resources { get; }
    public ContextIntelligence Context { get; }
    public AiToolCallingEngine Tools { get; }
    public AiAnimationProposalAgent AnimationProposals { get; }=new();
    public DialogueEngine Dialogue { get; }
    public KnowledgeEngine Knowledge { get; }=new();
    public VoiceEngine Voice { get; }=new();
    public LipSyncEngine LipSync { get; }=new();
    public MultimodalEngine Multimodal { get; }=new();
    public SyntheticTelemetrySource Telemetry { get; }=new();
    public ResourceGovernor Governor { get; }
    public WidgetEngine Widgets { get; }
    public AiRuntime(int seed=4187,AiProviderEngine? providers=null)
    {
        var agents=Enum.GetValues<AgentKind>().Select(x=>new RuleProposalAgent(x)).Cast<IProposalAgent>().ToList();agents.Add(AnimationProposals);
        Simulation=new(seed,orchestrator:new AgentOrchestrator(agents){ResourceBudget=64});Providers=providers??AiProviderEngine.WithMockCatalog();Router=new(Providers);Resources=new(()=>Clock.Current);
        Context=new(Simulation.Memory,Simulation.Companion);Governor=new(Telemetry);Widgets=new(Simulation);
        Tools=new(Simulation.Skills,Simulation.Companion,Security,action=>AnimationProposals.Set(action),id=>
        {
            if(!Widgets.Instances.Any(x=>x.Descriptor.Id==id))
            {
                try{Widgets.Create(id);}
                catch(InvalidDataException ex){return VapePet.Core.OperationResult.Fail(ex.Message);}
            }
            return Widgets.Show(id);
        });
        Dialogue=new(Simulation,Providers,Router,Context,Security,Resources);Resources.ApplyGovernor(Governor);
    }
    public MockAiProvider Mock(string providerId="localmodel")=>(MockAiProvider)Providers.Provider(providerId);
    public void Dispose(){Dialogue.Dispose();Voice.Dispose();Widgets.Dispose();}
}
