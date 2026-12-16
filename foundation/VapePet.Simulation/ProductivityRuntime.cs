using System.Text.Json;
using VapePet.Core;

namespace VapePet.Simulation;

public sealed class ProductivityStateDocument
{
    public int Version { get;set; }=1; public string WorkspaceJson { get;set; }=""; public FocusState Focus { get;set; }=new();
}

/// <summary>DEV6 composition over one existing AiRuntime/LifeSimulation and its engines. No background workers.</summary>
public sealed class ProductivityRuntime : IDisposable
{
    public AiRuntime Ai { get; }
    public LifeSimulation Simulation=>Ai.Simulation;public CompanionEngine Companion=>Simulation.Companion;
    public RoutineEngine Routines { get; }
    public WorkspaceManager Workspaces { get; }
    public TaskIntelligence Tasks { get; }
    public SmartNotes Notes { get; }
    public FocusIntelligence Focus { get; }
    public TextToolkit Text { get; }=new();
    public MockClipboardAdapter ClipboardAdapter { get; }=new();
    public ClipboardIntelligence Clipboard { get; }
    public FileIntelligence Files { get; }
    public MockApplicationLauncher ApplicationLauncher { get; }=new();
    public QuickLauncher Launcher { get; }
    public SystemIntelligence System { get; }
    public DailyBriefing Briefing { get; }
    public NaturalCommandEngine Natural { get; }
    public ProductivityRuntime(int seed=6206)
    {
        Ai=new AiRuntime(seed);Routines=new(Simulation.Clock,TimeZoneInfo.Utc);Workspaces=new(Companion,Simulation.Memory);
        Tasks=new(Companion,Routines);Notes=new(Companion);Focus=new(Companion,Routines);Clipboard=new(ClipboardAdapter);Files=new(Simulation.Capabilities);
        Simulation.Skills.Register(new("workspace.switch",1,"Переключить существующее synthetic рабочее пространство",["workspace.manage"],
            new(){["id"]=new("string",true)},false,[]),call=>
            {var result=Workspaces.Switch(call.Parameters["id"].GetString()??"",Simulation.Clock.NowMs);return new(result.Success,result.Error,new());});
        Launcher=new(Simulation.Skills,Workspaces.Personalization,Workspaces,ApplicationLauncher);System=new(Ai.Telemetry,Ai.Governor,Companion);
        Briefing=new(Tasks,Notes,Workspaces,Focus,Companion);Natural=new(Simulation.Skills,Companion);
    }
    public OperationResult Save(string syntheticDirectory)
    {
        try
        {
            string directory=Path.GetFullPath(syntheticDirectory);Directory.CreateDirectory(directory);
            var companionStore=new CompanionStore(Path.Combine(directory,"companion.json"));var saved=companionStore.Save(Companion.State);if(!saved.Success)return saved;
            string path=Path.Combine(directory,"productivity.json"),temp=path+".tmp";
            string json=JsonSerializer.Serialize(new ProductivityStateDocument{WorkspaceJson=Workspaces.Export(),Focus=Focus.Capture()});
            if(global::System.Text.Encoding.UTF8.GetByteCount(json)>4_194_304)return OperationResult.Fail("Productivity state too large");
            if(File.Exists(path))File.Copy(path,path+".bak",true);using(var stream=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None))
            {using var writer=new StreamWriter(stream);writer.Write(json);writer.Flush();stream.Flush(true);}File.Move(temp,path,true);return OperationResult.Ok();
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or InvalidDataException){return OperationResult.Fail(ex.Message);}
    }
    public OperationResult Restore(string syntheticDirectory)
    {
        try
        {
            string directory=Path.GetFullPath(syntheticDirectory);var state=new CompanionStore(Path.Combine(directory,"companion.json")).Load();
            if(state is null)return OperationResult.Fail("Companion state missing or invalid");var restored=Companion.Restore(state);if(!restored.Success)return restored;
            string path=Path.Combine(directory,"productivity.json");if(!File.Exists(path))return OperationResult.Fail("Productivity state missing");
            var document=JsonSerializer.Deserialize<ProductivityStateDocument>(File.ReadAllText(path));if(document?.Version!=1)return OperationResult.Fail("Productivity state version invalid");
            restored=Workspaces.Restore(document.WorkspaceJson);if(!restored.Success)return restored;return Focus.Restore(document.Focus);
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException){return OperationResult.Fail(ex.Message);}
    }
    public void Dispose()=>Ai.Dispose();
}
