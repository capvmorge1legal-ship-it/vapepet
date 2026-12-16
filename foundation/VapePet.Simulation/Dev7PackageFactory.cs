using System.Text.Json;
using VapePet.Core;

namespace VapePet.Simulation;

/// <summary>Deterministic synthetic package corpus for DEV7; no executable resources.</summary>
public static class Dev7PackageFactory
{
    private static readonly JsonSerializerOptions Json=new(){WriteIndented=true};
    public static IReadOnlyList<VpetPackage> All()=>[Productivity(),Music(),Cozy(),Character(),TextToolkit(),SmartRoutine()];
    public static VpetPackage Productivity(string version="1.0.0")
    {
        var package=Base("productivity.pack","Productivity Pack","Фокус, тихий режим и локальный Pomodoro из встроенных операций.","productivity",version,
            ["skill.custom.focus.prepare","settings.mode","companion.timer"]);
        var skill=new DeclarativeSkill{Id="focus.prepare",ExtensionId=package.Manifest.Id,Name="Подготовить фокус",Description="Тихий режим и таймер 25 минут",Commands=["сфокусируйся"],ExpectedResult="quiet mode and 25 minute timer",RequiredPermissions=["settings.mode","companion.timer"],
            Actions=[new(){SkillId="mode.set",Parameters=new(){["mode"]="quiet"}},new(){SkillId="timer.start",Parameters=new(){["kind"]="focus",["minutes"]="25"}}]};
        Add(package,"skills/focus.prepare.json","skill",skill);return package;
    }
    public static VpetPackage Music()
    {
        var package=Base("music.dance.pack","Music & Dance Pack","Синтетическая танцевальная анимация и метаданные звука без аудиофайла.","music","1.0.0",[]);
        var clip=Dev4AnimationCatalog.All["dance"].Clone();clip.Id="music.dance.loop";Add(package,"animations/dance.json","animation",clip);
        Add(package,"sounds/rhythm.json","sound-metadata",new SoundMetadata{Id="music.rhythm",Title="Synthetic rhythm",Category="dance",DurationMs=4000,SyntheticSource="metadata-only"});return package;
    }
    public static VpetPackage Cozy()
    {
        var package=Base("cozy.pack","Cozy Pack","Тёплая тема и компактный виджет эмоций.","appearance","1.0.0",[]);
        var theme=ThemeEngine.BuiltIn().First(x=>x.Id=="cozy").Clone();theme.Id="cozy.pack";theme.Name="Cozy Package";Add(package,"themes/cozy.json","theme",theme);
        Add(package,"widgets/cozy.json","widget",new WidgetDescriptor("cozy.status",1,new(300,220),new(200,140),new(500,400),["visible","pinned","bounds","theme","language"],["simulation.emotions"],["ui.read"],1000,128));return package;
    }
    public static VpetPackage Character()
    {
        var package=Base("character.customization.pack","Character Customization Pack","Декларативный персонаж, одежда, аксессуар и приветственный клип.","characters","1.0.0",[]);
        Add(package,"characters/fox.json","appearance",new AppearanceDocument{Id="package-fox",Name="Package Fox",Species=CharacterSpecies.Fox,FurColor="#D97941",FurDarkColor="#763E35",EyeColor="#91C788",TailShape="bushy",Outfits=["hoodie"],Accessories=["glasses"]});
        var clip=Dev4AnimationCatalog.All["stretch"].Clone();clip.Id="fox.greeting";Add(package,"animations/greeting.json","animation",clip);return package;
    }
    public static VpetPackage TextToolkit()
    {
        var package=Base("text.toolkit.pack","Text Toolkit Pack","Пользовательская команда и AI-навык для локальной заметки.","text","1.0.0",["skill.custom.text.quicknote","companion.note"]);
        Add(package,"skills/quicknote.json","skill",new DeclarativeSkill{Id="text.quicknote",ExtensionId=package.Manifest.Id,Name="Быстрая заметка",Description="Создать заранее определённую локальную заметку",Commands=["быстрая заметка"],ExpectedResult="local synthetic note",RequiredPermissions=["companion.note"],Actions=[new(){SkillId="note.create",Parameters=new(){["text"]="Synthetic package note"}}]});
        Add(package,"commands/ru.json","commands",new CommandDictionary{Id="text.commands.ru",Language="ru",Commands=new(StringComparer.OrdinalIgnoreCase){["быстрая заметка"]="text.quicknote"}});return package;
    }
    public static VpetPackage SmartRoutine()
    {
        var package=Base("smart.routine.pack","Smart Routine Pack","Событие запускает разрешённый фокус-навык Productivity Pack и ожидает завершение.","automation","1.0.0",["skill.custom.focus.prepare","settings.mode","companion.timer","mock.notify"]);
        package.Manifest.Dependencies.Add(new(){Id="productivity.pack",MinVersion="1.0.0",MaxVersion="2.0.0"});
        Add(package,"workflows/focus.json","workflow",new WorkflowDocument{Id="smart.focus.workflow",ExtensionId=package.Manifest.Id,Title="Рабочее событие → фокус → завершение",StartStep="prepare",Steps=
        [new(){Id="prepare",Type="action",Action="skill.invoke",SkillId="focus.prepare",Next="wait"},new(){Id="wait",Type="wait_event",WaitEvent="work.finished",Next="notify",OnFalse="",TimeoutMs=5000},new(){Id="notify",Type="action",Action="notify",Capability="mock.notify"}]});
        Add(package,"rules/focus.json","event-rule",new EventRule{Id="smart.focus.rule",ExtensionId=package.Manifest.Id,Trigger="work.started",WorkflowId="smart.focus.workflow",Priority=80,CooldownMs=1000,MaxPerWindow=4});return package;
    }
    public static IReadOnlyList<string> WriteAll(string directory)
    {
        string root=Path.GetFullPath(directory);Directory.CreateDirectory(root);var engine=new PackageEngine();var output=new List<string>();
        foreach(var package in All()){string path=Path.Combine(root,package.Manifest.Id+".vpetpack");var result=engine.Export(package,path);if(!result.Success)throw new InvalidDataException(result.Error);output.Add(path);}return output;
    }
    private static VpetPackage Base(string id,string name,string description,string category,string version,IEnumerable<string> permissions)=>new(){Manifest=new(){Id=id,Name=name,Description=description,Category=category,Version=version,Permissions=permissions.ToList()}};
    private static void Add<T>(VpetPackage package,string path,string kind,T value){var result=package.AddResource(path,kind,JsonSerializer.Serialize(value,Json));if(!result.Success)throw new InvalidDataException(result.Error);}
}
