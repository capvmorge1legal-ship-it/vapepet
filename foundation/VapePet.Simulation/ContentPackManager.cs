using System.Text.Json;
using VapePet.Core;

namespace VapePet.Simulation;

public sealed class SoundMetadata
{
    public int Version { get;set;}=1;public string Id { get;set;}="";public string Title { get;set;}="";public string Category { get;set;}="synthetic";
    public int DurationMs { get;set;}=1000;public string SyntheticSource { get;set;}="none";public bool AudioDataIncluded { get;set; }
}
public sealed class CommandDictionary
{
    public int Version { get;set;}=1;public string Id { get;set;}="";public string Language { get;set;}="ru";public Dictionary<string,string> Commands { get;set;}=new(StringComparer.OrdinalIgnoreCase);
}
public sealed record ContentResource(string ExtensionId,string Kind,string Id);

/// <summary>Declarative content projected into the existing theme, character, animation, widget and scenario engines.</summary>
public sealed class ContentPackManager
{
    private readonly ThemeEngine themes;private readonly CharacterCreator characters;private readonly WidgetEngine widgets;private readonly ExtensionHost host;
    private readonly Dictionary<string,List<ContentResource>> owned=new(StringComparer.Ordinal);
    private readonly Dictionary<string,AppearanceDocument> appearances=new(StringComparer.Ordinal);private readonly Dictionary<string,AnimationClip> clips=new(StringComparer.Ordinal);
    private readonly Dictionary<string,SoundMetadata> sounds=new(StringComparer.Ordinal);private readonly Dictionary<string,CommandDictionary> dictionaries=new(StringComparer.Ordinal);
    public ContentPackManager(ThemeEngine themes,CharacterCreator characters,WidgetEngine widgets,ExtensionHost host){this.themes=themes;this.characters=characters;this.widgets=widgets;this.host=host;}
    public IReadOnlyCollection<AppearanceDocument> Appearances=>appearances.Values;public IReadOnlyCollection<AnimationClip> Clips=>clips.Values;
    public IReadOnlyCollection<SoundMetadata> Sounds=>sounds.Values;public IReadOnlyCollection<CommandDictionary> Dictionaries=>dictionaries.Values;
    public OperationResult Apply(VpetPackage package)
    {
        if(owned.ContainsKey(package.Manifest.Id))return OperationResult.Fail("Content extension already applied");var added=new List<ContentResource>();owned.Add(package.Manifest.Id,added);
        try
        {
            foreach(var descriptor in package.Manifest.Resources)
            {
                if(descriptor.Kind is "skill" or "workflow" or "event-rule")continue;string json=package.Resources[descriptor.Path];OperationResult result;
                switch(descriptor.Kind)
                {
                    case "theme":
                        var theme=JsonSerializer.Deserialize<UiTheme>(json)??throw new InvalidDataException("Empty theme");result=themes.Catalog.Any(x=>x.Id==theme.Id)?OperationResult.Fail("Duplicate theme"):themes.SaveCustom(theme);if(result.Success)added.Add(new(package.Manifest.Id,descriptor.Kind,theme.Id));break;
                    case "appearance":
                        var imported=characters.Import(json);if(imported.Document is null){result=OperationResult.Fail(imported.Error??imported.Status);break;}
                        var appearance=imported.Document;if(appearances.ContainsKey(appearance.Id))result=OperationResult.Fail("Duplicate appearance");else{_ = characters.CreateRig(appearance);result=OperationResult.Ok();}
                        if(result.Success){appearances.Add(appearance.Id,appearance);added.Add(new(package.Manifest.Id,descriptor.Kind,appearance.Id));}break;
                    case "animation":
                        var clip=JsonSerializer.Deserialize<AnimationClip>(json)??throw new InvalidDataException("Empty animation");result=clip.Validate();
                        if(result.Success&&clips.ContainsKey(clip.Id))result=OperationResult.Fail("Duplicate animation");if(result.Success){clips.Add(clip.Id,clip.Clone());added.Add(new(package.Manifest.Id,descriptor.Kind,clip.Id));}break;
                    case "widget":
                        var widget=JsonSerializer.Deserialize<WidgetDescriptor>(json)??throw new InvalidDataException("Empty widget");result=widgets.RegisterCustom(widget);if(result.Success)added.Add(new(package.Manifest.Id,descriptor.Kind,widget.Id));break;
                    case "scenario":
                        var scenario=ScenarioComposer.Import(json);result=host.Load(new DeclarativeScenarioExtension(package.Manifest.Id,scenario));if(result.Success)added.Add(new(package.Manifest.Id,descriptor.Kind,scenario.Id));break;
                    case "sound-metadata":
                        var sound=JsonSerializer.Deserialize<SoundMetadata>(json)??throw new InvalidDataException("Empty sound metadata");result=ValidateSound(sound);
                        if(result.Success&&sounds.ContainsKey(sound.Id))result=OperationResult.Fail("Duplicate sound metadata");if(result.Success){sounds.Add(sound.Id,sound);added.Add(new(package.Manifest.Id,descriptor.Kind,sound.Id));}break;
                    case "commands":
                        var dictionary=JsonSerializer.Deserialize<CommandDictionary>(json)??throw new InvalidDataException("Empty command dictionary");result=ValidateDictionary(dictionary);
                        if(result.Success&&dictionaries.ContainsKey(dictionary.Id))result=OperationResult.Fail("Duplicate command dictionary");if(result.Success){dictionaries.Add(dictionary.Id,dictionary);added.Add(new(package.Manifest.Id,descriptor.Kind,dictionary.Id));}break;
                    default:result=OperationResult.Fail("Unknown content resource kind: "+descriptor.Kind);break;
                }
                if(!result.Success)throw new InvalidDataException(descriptor.Path+": "+result.Error);
            }
            return OperationResult.Ok();
        }
        catch(Exception ex)when(ex is JsonException or InvalidDataException or ArgumentException or NotSupportedException){RemoveExtension(package.Manifest.Id);return OperationResult.Fail("Content registration rolled back: "+ex.Message);}
    }
    public CharacterAnimationFrame PlayCustom(string id,SkeletalAnimationEngine engine,long nowMs)
    {
        if(!clips.TryGetValue(id,out var clip))throw new InvalidDataException("Unknown package animation");engine.Play(clip,nowMs,transitionMs:0);return engine.Sample(nowMs+1);
    }
    public OperationResult RemoveExtension(string extensionId)
    {
        if(!owned.TryGetValue(extensionId,out var resources))return OperationResult.Ok();
        while(resources.Count>0)
        {
            var resource=resources[^1];
            switch(resource.Kind)
            {
                case "theme":themes.ResetCustom(resource.Id);break;case "appearance":appearances.Remove(resource.Id);break;case "animation":clips.Remove(resource.Id);break;
                case "widget":widgets.UnregisterCustom(resource.Id);break;case "scenario":host.Unload(extensionId);break;case "sound-metadata":sounds.Remove(resource.Id);break;case "commands":dictionaries.Remove(resource.Id);break;
            }
            resources.RemoveAt(resources.Count-1);
        }
        owned.Remove(extensionId);
        return OperationResult.Ok();
    }
    private static OperationResult ValidateSound(SoundMetadata sound)=>sound.Version==1&&PackageEngine.ValidId(sound.Id)&&sound.Title.Length is >0 and <=200&&sound.Category.Length<=60&&sound.DurationMs is >=0 and <=600000&&sound.SyntheticSource.Length<=200&&!sound.AudioDataIncluded?OperationResult.Ok():OperationResult.Fail("Sound metadata invalid; executable/audio payload is not accepted");
    private static OperationResult ValidateDictionary(CommandDictionary dictionary)=>dictionary.Version==1&&PackageEngine.ValidId(dictionary.Id)&&dictionary.Language is "ru" or "en"&&dictionary.Commands.Count is >0 and <=128&&dictionary.Commands.All(x=>x.Key.Length is >0 and <=160&&x.Value.Length is >0 and <=2000)?OperationResult.Ok():OperationResult.Fail("Command dictionary invalid");

    private sealed class DeclarativeScenarioExtension : ITrustedExtension
    {
        private readonly ComposerDocument scenario;
        public DeclarativeScenarioExtension(string id,ComposerDocument scenario){this.scenario=scenario;Manifest=new(id,"Declarative scenario",2,"1.0.0",["scenario."+scenario.Id]);}
        public ExtensionManifest Manifest { get; }
        public void Register(ExtensionContext context)=>context.AddScenario(scenario);
    }
}
