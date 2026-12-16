using System.Text.Json.Serialization;
using VapePet.Core;

namespace VapePet.Simulation;

public readonly record struct WorldPoint(float X,float Y){public bool Finite=>float.IsFinite(X)&&float.IsFinite(Y);}
public readonly record struct WorldSize(float Width,float Height);
public readonly record struct WorldRectangle(float X,float Y,float Width,float Height)
{
    public bool Contains(WorldPoint p)=>p.X>=X&&p.X<=X+Width&&p.Y>=Y&&p.Y<=Y+Height;
}
public enum WorldObjectState { Created,Available,InUse,Completed,Removed }
public sealed class WorldObject
{
    public required string Id { get; init; } public required string Kind { get; init; }
    public required WorldPoint Position { get; init; } public required WorldSize Size { get; init; }
    [JsonInclude] public WorldObjectState State { get; internal set; }=WorldObjectState.Created;
    public required IReadOnlyList<string> Interactions { get; init; }
    public long ExpiresAtMs { get; init; } [JsonInclude] public string? ScenarioOwner { get; internal set; }
    [JsonInclude] public string? ActiveInteraction { get; internal set; }
}
public sealed record WorldSnapshot(WorldPoint PetPosition,IReadOnlyList<WorldObject> Objects,IReadOnlyList<WorldRectangle> Obstacles);

public sealed class VirtualWorld
{
    private readonly Dictionary<string,WorldObject> objects=new(StringComparer.Ordinal);
    private readonly List<WorldRectangle> obstacles=[];
    private readonly Queue<WorldPoint> route=new();
    public WorldPoint PetPosition { get; private set; }=new(100,300);
    public int Width { get; }=1000; public int Height { get; }=600;
    public IReadOnlyCollection<WorldObject> Objects=>objects.Values;
    public int Removed { get; private set; }
    public VirtualWorld()
    {
        obstacles.Add(new(440,180,100,180));
        string[] kinds=["yarn","ball","box","pillow","butterfly","skateboard"];
        for(int i=0;i<kinds.Length;i++)Spawn(kinds[i]+"-1",kinds[i],new(220+i*85,120+(i%2)*300),new(40,40),
            ["investigate","play","rest"],0,false);
        foreach(var item in objects.Values)item.State=WorldObjectState.Available;
    }
    public OperationResult Spawn(string id,string kind,WorldPoint position,WorldSize size,IReadOnlyList<string> interactions,
        long expiresAtMs,bool available=true)
    {
        if(string.IsNullOrWhiteSpace(id)||objects.ContainsKey(id)||objects.Count>=FoundationBudgets.WorldObjectCapacity||
            !position.Finite||position.X<0||position.Y<0||position.X>Width||position.Y>Height||size.Width<=0||size.Height<=0||
            interactions.Count==0)return OperationResult.Fail("Invalid object or world capacity reached");
        objects.Add(id,new(){Id=id,Kind=kind,Position=position,Size=size,Interactions=interactions,ExpiresAtMs=expiresAtMs,
            State=available?WorldObjectState.Available:WorldObjectState.Created});return OperationResult.Ok();
    }
    public OperationResult BeginInteraction(string id,string interaction,string scenarioOwner)
    {
        if(!objects.TryGetValue(id,out var item)||item.State!=WorldObjectState.Available||!item.Interactions.Contains(interaction))
            return OperationResult.Fail("Object or interaction unavailable");
        item.State=WorldObjectState.InUse;item.ActiveInteraction=interaction;item.ScenarioOwner=scenarioOwner;return OperationResult.Ok();
    }
    public OperationResult CompleteInteraction(string id,string scenarioOwner,bool remove=false)=>End(id,scenarioOwner,remove,true);
    public OperationResult CancelInteraction(string id,string scenarioOwner,bool remove=true)=>End(id,scenarioOwner,remove,false);
    private OperationResult End(string id,string owner,bool remove,bool completed)
    {
        if(!objects.TryGetValue(id,out var item)||item.State!=WorldObjectState.InUse||item.ScenarioOwner!=owner)
            return OperationResult.Fail("Interaction owner mismatch");
        item.State=completed?WorldObjectState.Completed:WorldObjectState.Available;item.ActiveInteraction=null;item.ScenarioOwner=null;
        if(remove){item.State=WorldObjectState.Removed;objects.Remove(id);Removed++;}
        else if(completed)item.State=WorldObjectState.Available;
        return OperationResult.Ok();
    }
    public int Tick(long nowMs)
    {
        bool hasExpired=false;foreach(var item in objects.Values)if(item.ExpiresAtMs>0&&item.ExpiresAtMs<=nowMs){hasExpired=true;break;}
        if(hasExpired)foreach(var item in objects.Values.Where(x=>x.ExpiresAtMs>0&&x.ExpiresAtMs<=nowMs).ToArray())
        {item.State=WorldObjectState.Removed;objects.Remove(item.Id);Removed++;}
        if(route.Count>0)PetPosition=route.Dequeue();return objects.Count;
    }
    public IReadOnlyList<WorldPoint> PlanRoute(WorldPoint destination)
    {
        const int cell=50,cols=20,rows=12;
        (int X,int Y) start=((int)(PetPosition.X/cell),(int)(PetPosition.Y/cell));
        (int X,int Y) goal=((int)(Math.Clamp(destination.X,0,Width-1)/cell),(int)(Math.Clamp(destination.Y,0,Height-1)/cell));
        bool Blocked((int X,int Y) p)=>p.X<0||p.Y<0||p.X>=cols||p.Y>=rows||obstacles.Any(o=>o.Contains(new(p.X*cell+25,p.Y*cell+25)));
        if(Blocked(goal))return [];
        var frontier=new PriorityQueue<(int X,int Y),int>();var came=new Dictionary<(int,int),(int,int)>();var cost=new Dictionary<(int,int),int>();
        frontier.Enqueue(start,0);cost[start]=0;(int,int) s=start,g=goal;
        while(frontier.Count>0)
        {
            var current=frontier.Dequeue();if(current==goal)break;
            foreach(var next in new[]{(current.X+1,current.Y),(current.X-1,current.Y),(current.X,current.Y+1),(current.X,current.Y-1)})
            {
                if(Blocked(next))continue;int nextCost=cost[current]+1;
                if(!cost.ContainsKey(next)||nextCost<cost[next]){cost[next]=nextCost;came[next]=current;
                    frontier.Enqueue(next,nextCost+Math.Abs(next.Item1-goal.X)+Math.Abs(next.Item2-goal.Y));}
            }
        }
        if(!cost.ContainsKey(g))return [];
        var path=new List<WorldPoint>();var cursor=g;
        while(cursor!=s){path.Add(new(cursor.Item1*cell+25,cursor.Item2*cell+25));cursor=came[cursor];}
        path.Reverse();route.Clear();foreach(var point in path)route.Enqueue(point);return path;
    }
    public OperationResult Restore(IEnumerable<WorldObject> saved,WorldPoint petPosition)
    {
        var items=saved.ToArray();if(items.Length>FoundationBudgets.WorldObjectCapacity||items.Select(x=>x.Id).Distinct(StringComparer.Ordinal).Count()!=items.Length)
            return OperationResult.Fail("Invalid world snapshot");
        var replacement=new Dictionary<string,WorldObject>(StringComparer.Ordinal);
        foreach(var item in items)
        {
            if(string.IsNullOrWhiteSpace(item.Id)||!item.Position.Finite||item.Interactions.Count==0)return OperationResult.Fail("Invalid world object");
            replacement.Add(item.Id,new(){Id=item.Id,Kind=item.Kind,Position=item.Position,Size=item.Size,Interactions=item.Interactions.ToArray(),
                ExpiresAtMs=item.ExpiresAtMs,State=item.State,ScenarioOwner=item.ScenarioOwner,ActiveInteraction=item.ActiveInteraction});
        }
        objects.Clear();foreach(var pair in replacement)objects.Add(pair.Key,pair.Value);route.Clear();PetPosition=petPosition;return OperationResult.Ok();
    }
    public WorldSnapshot Snapshot()=>new(PetPosition,objects.Values.OrderBy(x=>x.Id,StringComparer.Ordinal).ToArray(),obstacles.ToArray());
}
