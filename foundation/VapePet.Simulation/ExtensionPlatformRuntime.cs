using System.Text.Json;
using VapePet.Core;

namespace VapePet.Simulation;

/// <summary>Single DEV7 composition root over ProductivityRuntime and existing Foundation engines.</summary>
public sealed class ExtensionPlatformRuntime : IDisposable
{
    private readonly HashSet<string> locallyOwned=new(StringComparer.Ordinal);
    public ProductivityRuntime Productivity { get; }
    public LifeSimulation Simulation=>Productivity.Simulation;public AiRuntime Ai=>Productivity.Ai;
    public PackageEngine Packages { get; }=new();public PermissionManager Permissions { get; }
    public ExtensionHost Host { get; }public ThemeEngine Themes { get; }=new();public CharacterCreator Characters { get; }=new();
    public ContentPackManager Content { get; }public SkillBuilder SkillBuilder { get; }
    public MockDesktopAdapter DesktopAdapter { get; }=new();public WorkflowBuilder Workflows { get; }
    public EventRuleEngine Rules { get; }public ExtensionSandbox Sandbox { get; }
    public ExtensionManager Extensions { get; }public CompatibilityEngine Compatibility { get; }public LocalCatalog Catalog { get; }
    public ExtensionPlatformRuntime(int seed=7207,bool loadBuiltIns=true)
    {
        Productivity=new ProductivityRuntime(seed);Permissions=new PermissionManager(Simulation.Capabilities);Host=new ExtensionHost(Simulation);
        Content=new ContentPackManager(Themes,Characters,Ai.Widgets,Host);SkillBuilder=new SkillBuilder(Simulation.Skills,Productivity.Natural,Ai.Security.Policy);
        Sandbox=new ExtensionSandbox(Ai.Governor);Workflows=new WorkflowBuilder(Simulation.Skills,DesktopAdapter,Permissions,()=>Sandbox.Create(world:Simulation.World));Rules=new EventRuleEngine(Workflows,Simulation.Skills);
        Extensions=new ExtensionManager(Packages,ApplyOwned,id=>ExtensionCleanupResult.Atomic(RemoveOwnedResources(id)));Compatibility=new CompatibilityEngine(Packages);Catalog=new LocalCatalog(Packages,Extensions,Permissions);
        if(loadBuiltIns)foreach(var extension in BuiltInExtensions.Create()){var result=Host.Load(extension);if(!result.Success)throw new InvalidDataException(result.Error);}
    }
    public PackageResult Import(string path){var result=Packages.Import(path);if(result.Success)Catalog.Add(result.Package!);return result;}
    public OperationResult Register(VpetPackage package,long nowMs){var result=Extensions.Register(package,nowMs);if(result.Success)Catalog.Add(package);return result;}
    public OperationResult Activate(string id,long nowMs)=>Extensions.Activate(id,nowMs);
    public OperationResult Update(VpetPackage package,long nowMs)
    {
        var result=Extensions.Update(package,nowMs);
        if(result.Success)Catalog.Add(package);
        return result;
    }
    public OperationResult ApplyPackage(VpetPackage package,long nowMs)
    {
        var registered=Extensions.Register(package,nowMs);if(!registered.Success)return registered;
        var activated=Extensions.Activate(package.Manifest.Id,nowMs);
        if(activated.Success)Catalog.Add(package);
        else Extensions.Remove(package.Manifest.Id,nowMs);
        return activated;
    }
    public OperationResult Deactivate(string id,long nowMs){var result=Extensions.Deactivate(id,nowMs);if(result.Success)Permissions.RevokeSubject(id,nowMs);return result;}
    public Dictionary<string,string> OwnerGrants(string id,long nowMs,int ttlSeconds=60,int maxUses=1)
    {
        var record=Extensions.Get(id)??throw new InvalidDataException("Unknown extension");return Permissions.Grants(id,record.Current.Manifest.Permissions,nowMs,ttlSeconds,maxUses);
    }
    public ExtensionStateDocument Capture()=>Extensions.Capture();
    public OperationResult Restore(ExtensionStateDocument state,IEnumerable<string> activeIds,long nowMs)
    {
        var restored=Extensions.Restore(state,nowMs);if(!restored.Success)return restored;
        foreach(var record in Extensions.Records)Catalog.Add(record.Current);foreach(string id in activeIds.Distinct(StringComparer.Ordinal)){var result=Extensions.Activate(id,nowMs);if(!result.Success)return result;}return OperationResult.Ok();
    }
    public OperationResult Save(string syntheticDirectory)=>new ExtensionCompatibilityStore(Path.Combine(syntheticDirectory,"extensions.json")).Save(Capture());
    public void Dispose()
    {
        foreach(string id in locallyOwned.ToArray())RemoveOwnedResources(id);
        foreach(var record in Extensions.Records)Permissions.RevokeSubject(record.Current.Manifest.Id,Simulation.Clock.NowMs);
        Productivity.Dispose();
    }
    private OperationResult ApplyOwned(VpetPackage package)
    {
        locallyOwned.Add(package.Manifest.Id);var content=Content.Apply(package);if(!content.Success){RemoveOwnedResources(package.Manifest.Id);return content;}
        try
        {
            foreach(var descriptor in package.Manifest.Resources.OrderBy(item=>item.Kind=="skill"?0:item.Kind=="workflow"?1:2))
            {
                string json=package.Resources[descriptor.Path];
                if(descriptor.Kind is "skill" or "workflow" or "event-rule")
                {
                    using var document=JsonDocument.Parse(json);
                    if(!document.RootElement.TryGetProperty("ExtensionId",out var owner)||owner.GetString()!=package.Manifest.Id)
                        throw new InvalidDataException("Resource owner must match the package ID");
                }
                OperationResult result=descriptor.Kind switch
                {
                    "skill"=>SkillBuilder.Register(JsonSerializer.Deserialize<DeclarativeSkill>(json)??throw new InvalidDataException("Empty skill")),
                    "workflow"=>Workflows.Register(JsonSerializer.Deserialize<WorkflowDocument>(json)??throw new InvalidDataException("Empty workflow")),
                    "event-rule"=>Rules.Register(JsonSerializer.Deserialize<EventRule>(json)??throw new InvalidDataException("Empty event rule")),
                    _=>OperationResult.Ok()
                };
                if(!result.Success)throw new InvalidDataException(descriptor.Path+": "+result.Error);
            }
            return OperationResult.Ok();
        }
        catch(Exception ex)when(ex is JsonException or InvalidDataException or ArgumentException or NotSupportedException or InvalidOperationException){RemoveOwnedResources(package.Manifest.Id);return OperationResult.Fail("Transactional registration rolled back: "+ex.Message);}
    }
    private OperationResult RemoveOwnedResources(string id)
    {
        Rules.RemoveExtension(id);Workflows.RemoveExtension(id);SkillBuilder.RemoveExtension(id);Content.RemoveExtension(id);Permissions.RevokeSubject(id,0);locallyOwned.Remove(id);return OperationResult.Ok();
    }
}

public sealed record LocalCatalogItem(string Id,string Name,string Description,string Category,string Version,string Author,bool Installed,bool Active,
    IReadOnlyList<string> Permissions,IReadOnlyList<PackageDependency> Dependencies,int ResourceCount);
public sealed record LocalCatalogPreview(LocalCatalogItem Item,IReadOnlyList<PackageResourceDescriptor> Resources,IReadOnlyList<PermissionPreview> PermissionPreview,string Compatibility);

/// <summary>Offline-only package catalogue; it contains no marketplace, network or payment integration.</summary>
public sealed class LocalCatalog
{
    private readonly PackageEngine packages;private readonly ExtensionManager extensions;private readonly PermissionManager permissions;private readonly Dictionary<string,List<VpetPackage>> entries=new(StringComparer.Ordinal);
    public LocalCatalog(PackageEngine packages,ExtensionManager extensions,PermissionManager permissions){this.packages=packages;this.extensions=extensions;this.permissions=permissions;}
    public IReadOnlyCollection<string> Categories=>entries.Values.Select(x=>x[^1].Manifest.Category).Distinct(StringComparer.Ordinal).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
    public OperationResult Add(VpetPackage package)
    {
        var valid=packages.Validate(package);if(!valid.Success)return valid;if(!entries.TryGetValue(package.Manifest.Id,out var versions))entries[package.Manifest.Id]=versions=[];
        versions.RemoveAll(x=>x.Manifest.Version==package.Manifest.Version);versions.Add(package.Clone());versions.Sort((a,b)=>VpetVersion.Compare(a.Manifest.Version,b.Manifest.Version));return OperationResult.Ok();
    }
    public IReadOnlyList<LocalCatalogItem> Search(string query="",string category="",bool? active=null)
    {
        string normalized=query.Trim();return entries.Values.Select(x=>x[^1]).Where(x=>(category.Length==0||x.Manifest.Category==category)&&
            (normalized.Length==0||x.Manifest.Name.Contains(normalized,StringComparison.OrdinalIgnoreCase)||x.Manifest.Description.Contains(normalized,StringComparison.OrdinalIgnoreCase)||x.Manifest.Id.Contains(normalized,StringComparison.OrdinalIgnoreCase)))
            .Select(Item).Where(x=>active is null||x.Active==active).OrderBy(x=>x.Category,StringComparer.Ordinal).ThenBy(x=>x.Name,StringComparer.Ordinal).ToArray();
    }
    public IReadOnlyList<string> Versions(string id)=>entries.TryGetValue(id,out var versions)?versions.Select(x=>x.Manifest.Version).ToArray():[];
    public LocalCatalogPreview Preview(string id,string? version=null)
    {
        var package=entries.GetValueOrDefault(id)?.LastOrDefault(x=>version is null||x.Manifest.Version==version)??throw new InvalidDataException("Unknown catalog package/version");
        var item=Item(package);return new(item,package.Manifest.Resources.ToArray(),permissions.Preview(id,package.Manifest.Permissions),"Foundation "+package.Manifest.MinFoundationVersion+"–"+package.Manifest.MaxFoundationVersion+"; contract "+package.Manifest.ContractVersion);
    }
    private LocalCatalogItem Item(VpetPackage package){var installed=extensions.Get(package.Manifest.Id);return new(package.Manifest.Id,package.Manifest.Name,package.Manifest.Description,package.Manifest.Category,package.Manifest.Version,package.Manifest.Author,
        installed is not null,installed?.Active==true,package.Manifest.Permissions.ToArray(),package.Manifest.Dependencies.ToArray(),package.Manifest.Resources.Count);}
}
