using System.Text.Json;
using VapePet.Core;

namespace VapePet.Simulation;

public sealed class DeclarativeSkillAction
{
    public string SkillId { get;set;}="";public Dictionary<string,string> Parameters { get;set;}=new(StringComparer.Ordinal);
}
public sealed class DeclarativeSkill
{
    public int Version { get;set;}=1;public string Id { get;set;}="";public string ExtensionId { get;set;}="";public string Name { get;set;}="";public string Description { get;set;}="";
    public List<string> Commands { get;set;}=[];public Dictionary<string,SkillParameter> InputSchema { get;set;}=new(StringComparer.Ordinal);
    public List<DeclarativeSkillAction> Actions { get;set;}=[];public string ExpectedResult { get;set;}="";public List<string> RequiredPermissions { get;set;}=[];
    public string InvocationCapability=>"skill.custom."+Id;
}
public sealed record DeclarativeSkillRun(string SkillId,bool Success,int CompletedActions,string Error,IReadOnlyList<string> History);

/// <summary>Composable declarative skills made exclusively from already registered built-in operations.</summary>
public sealed class SkillBuilder
{
    private readonly SkillEngine skills;private readonly NaturalCommandEngine natural;private readonly AiSecurityPolicy security;private readonly Dictionary<string,DeclarativeSkill> custom=new(StringComparer.Ordinal);
    public SkillBuilder(SkillEngine skills,NaturalCommandEngine natural,AiSecurityPolicy security){this.skills=skills;this.natural=natural;this.security=security;}
    public IReadOnlyCollection<DeclarativeSkill> Skills=>custom.Values;
    public OperationResult Register(DeclarativeSkill definition)
    {
        var valid=Validate(definition);if(!valid.Success)return valid;string capability=definition.InvocationCapability;
        var descriptor=new SkillDescriptor(definition.Id,1,definition.Description,[capability],new(definition.InputSchema,StringComparer.Ordinal),true,[]);
        try
        {
            skills.Register(descriptor,call=>InvokeActions(definition,call));security.AllowedTools.Add(definition.Id);
            foreach(string command in definition.Commands)
            {
                var result=natural.RegisterCommand(command,definition.Id);if(!result.Success)throw new InvalidDataException(result.Error);
            }
            custom.Add(definition.Id,definition);return OperationResult.Ok();
        }
        catch(Exception ex)when(ex is ArgumentException or InvalidDataException)
        {
            skills.Unregister(definition.Id);security.AllowedTools.Remove(definition.Id);natural.RemoveSkillCommands(definition.Id);return OperationResult.Fail("Skill registration rolled back: "+ex.Message);
        }
    }
    public OperationResult RemoveExtension(string extensionId)
    {
        foreach(var skill in custom.Values.Where(x=>x.ExtensionId==extensionId).ToArray())
        {natural.RemoveSkillCommands(skill.Id);security.AllowedTools.Remove(skill.Id);skills.Unregister(skill.Id);custom.Remove(skill.Id);}return OperationResult.Ok();
    }
    public DeclarativeSkill? Get(string id)=>custom.GetValueOrDefault(id);
    private OperationResult Validate(DeclarativeSkill definition)
    {
        if(definition.Version!=1||!PackageEngine.ValidId(definition.Id)||!PackageEngine.ValidId(definition.ExtensionId)||custom.ContainsKey(definition.Id)||skills.Contains(definition.Id)||
            string.IsNullOrWhiteSpace(definition.Name)||definition.Name.Length>120||definition.Description.Length>1000||definition.ExpectedResult.Length>500)return OperationResult.Fail("Custom skill identity invalid or duplicate");
        if(definition.Actions.Count==0||definition.Actions.Count>16||definition.Commands.Count>16||definition.Commands.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=definition.Commands.Count||
            definition.InputSchema.Count>16||definition.RequiredPermissions.Count>32)return OperationResult.Fail("Custom skill limits invalid");
        var required=new HashSet<string>(definition.RequiredPermissions,StringComparer.Ordinal);
        foreach(var action in definition.Actions)
        {
            if(!skills.Contains(action.SkillId)||custom.ContainsKey(action.SkillId)||action.SkillId==definition.Id)return OperationResult.Fail("Action must reference an existing built-in, non-composite skill: "+action.SkillId);
            var descriptor=skills.Catalog.First(x=>x.Id==action.SkillId);if(descriptor.Capabilities.Any(x=>!required.Contains(x))||action.Parameters.Count>16)return OperationResult.Fail("Action permissions or parameters invalid");
            foreach(string key in action.Parameters.Keys)if(!descriptor.InputSchema.ContainsKey(key)&&!key.StartsWith('$'))return OperationResult.Fail("Unknown action parameter "+key);
        }
        return OperationResult.Ok();
    }
    private SkillResult InvokeActions(DeclarativeSkill definition,SkillInvocation call)
    {
        var output=new Dictionary<string,string>(StringComparer.Ordinal);int completed=0;
        foreach(var action in definition.Actions)
        {
            if(call.CancellationToken.IsCancellationRequested)return new(false,"Cancelled after "+completed+" actions",output);
            var parameters=new Dictionary<string,JsonElement>(StringComparer.Ordinal);foreach(var pair in action.Parameters)
            {
                if(pair.Value.StartsWith('$'))
                {
                    string name=pair.Value[1..];if(!call.Parameters.TryGetValue(name,out var input))return new(false,"Missing mapped input "+name,output);parameters[pair.Key]=input;
                }
                else parameters[pair.Key]=ParseLiteral(pair.Value);
            }
            var result=skills.Invoke(action.SkillId,parameters,call.CancellationToken,call.Grants);
            if(!result.Success)return new(false,"Action "+action.SkillId+" failed after "+completed+" actions: "+result.Error,output){Unauthorized=result.Unauthorized};
            foreach(var pair in result.Output)output[action.SkillId+"."+pair.Key]=pair.Value;completed++;
        }
        output["expected"]=definition.ExpectedResult;output["completedActions"]=completed.ToString();return new(true,null,output);
    }
    private static JsonElement ParseLiteral(string value)
    {try{return JsonSerializer.Deserialize<JsonElement>(value);}catch(JsonException){return JsonSerializer.SerializeToElement(value);}}
}
