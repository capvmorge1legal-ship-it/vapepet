using VapePet.Core;

namespace VapePet.Simulation;

public static class AnimationCatalog
{
    private static readonly (string Id,string Title,AnimationCategory Category,string? Prop)[] Definitions=
    [
        ("groom_face","Умывание мордочки",AnimationCategory.Daily,null),("ear_scratch","Почёсывание за ухом",AnimationCategory.Daily,null),
        ("paw_lick","Вылизывание лапы",AnimationCategory.Daily,null),("full_stretch","Потягивание",AnimationCategory.Daily,null),
        ("yawn","Зевание",AnimationCategory.Daily,null),("look_around","Осмотр",AnimationCategory.Daily,null),
        ("knead","Перебирание лапами",AnimationCategory.Daily,null),("shake_fur","Встряхивание",AnimationCategory.Daily,null),
        ("tail_play","Игра хвоста",AnimationCategory.Daily,null),("curl_up","Сворачивание клубком",AnimationCategory.Daily,null),
        ("walk","Прогулка",AnimationCategory.Movement,null),("run","Бег",AnimationCategory.Movement,null),
        ("hop","Прыжок",AnimationCategory.Movement,null),("sneak","Крадущаяся походка",AnimationCategory.Movement,null),
        ("roll","Перекатывание",AnimationCategory.Movement,null),("backup","Движение назад",AnimationCategory.Movement,null),
        ("brake","Торможение",AnimationCategory.Movement,null),("turn","Разворот",AnimationCategory.Movement,null),
        ("stalk","Подкрадывание",AnimationCategory.Movement,null),("startle_hop","Прыжок от неожиданности",AnimationCategory.Movement,null),
        ("yarn","Игра с клубком",AnimationCategory.Play,"yarn"),("butterfly","Ловля бабочки",AnimationCategory.Play,"butterfly"),
        ("ball","Погоня за мячом",AnimationCategory.Play,"ball"),("box","Игра с коробкой",AnimationCategory.Play,"box"),
        ("tail_chase","Погоня за хвостом",AnimationCategory.Play,null),("bubbles","Мыльные пузыри",AnimationCategory.Play,"bubbles"),
        ("skateboard","Скейтборд",AnimationCategory.Play,"skateboard"),("snowflakes","Ловля снежинок",AnimationCategory.Play,"snowflakes"),
        ("paper_plane","Бумажный самолётик",AnimationCategory.Play,"paper_plane"),("toy_mouse","Игрушечная мышь",AnimationCategory.Play,"toy_mouse"),
        ("joy","Радость",AnimationCategory.Emotion,null),("surprise","Удивление",AnimationCategory.Emotion,null),
        ("shy","Стеснение",AnimationCategory.Emotion,null),("annoyed","Недовольство",AnimationCategory.Emotion,null),
        ("sleepy","Сонливость",AnimationCategory.Emotion,null),("purr","Мурлыканье",AnimationCategory.Emotion,null),
        ("curious","Любопытство",AnimationCategory.Emotion,null),("thinking","Задумчивость",AnimationCategory.Emotion,null),
        ("fear","Испуг",AnimationCategory.Emotion,null),("delight","Восторг",AnimationCategory.Emotion,null),
        ("coffee","Кофе",AnimationCategory.Special,"coffee"),("book","Чтение",AnimationCategory.Special,"book"),
        ("laptop","Мини-ноутбук",AnimationCategory.Special,"laptop"),("gamepad","Приставка",AnimationCategory.Special,"gamepad"),
        ("meal","Приём пищи",AnimationCategory.Special,"meal"),("drawing","Рисование",AnimationCategory.Special,"drawing"),
        ("fishing","Рыбалка",AnimationCategory.Special,"fishing"),("workout","Тренировка",AnimationCategory.Special,null),
        ("pillow","Отдых на подушке",AnimationCategory.Special,"pillow"),("binoculars","Бинокль",AnimationCategory.Special,"binoculars"),
        ("dance_chill","Lo-fi",AnimationCategory.Music,null),("dance_hiphop","Hip-hop",AnimationCategory.Music,null),
        ("dance_rock","Гитара",AnimationCategory.Music,"guitar"),("dance_techno","Techno",AnimationCategory.Music,null),
        ("dance_disco","Disco",AnimationCategory.Music,null),("dance_jazz","Jazz sway",AnimationCategory.Music,null),
        ("dance_break","Breakdance",AnimationCategory.Music,null),("dance_step","Step dance",AnimationCategory.Music,null),
        ("air_drums","Air Drums",AnimationCategory.Music,null),("air_guitar","Air Guitar",AnimationCategory.Music,null),
        ("dance_ambient","Ambient",AnimationCategory.Music,null),("dance_neutral","Акценты под бас",AnimationCategory.Music,null)
    ];
    public static IReadOnlyDictionary<string,AnimationDescriptor> All { get; }=Build();
    private static IReadOnlyDictionary<string,AnimationDescriptor> Build()
    {
        var result=new Dictionary<string,AnimationDescriptor>(StringComparer.Ordinal);
        foreach(var d in Definitions)
        {
            var descriptor=new AnimationDescriptor(d.Id,d.Title,d.Category,900,["Prepare","Perform","Finish","Recovery"],
                BodyParts.Body|BodyParts.Head|BodyParts.FrontLeft|BodyParts.FrontRight|BodyParts.Tail,
                d.Prop is null?AttachmentPoints.None:AttachmentPoints.Body|AttachmentPoints.FrontRightPaw,
                d.Prop,SupportedViews.All,d.Category==AnimationCategory.Music?60:30,0,1,true,
                "Required presented frames for the same RunId","Finish from last presented pose; clear prop","base");
            var valid=descriptor.Validate();if(!valid.Success||!result.TryAdd(d.Id,descriptor))throw new InvalidOperationException(valid.Error??"duplicate "+d.Id);
        }
        return result;
    }
}

public sealed class AnimationDirector : IExecutionDirector
{
    private ExecutionRequest? request;
    private ExecutionState state;
    private long startedMs,lastTickMs,cancellingMs,lastRunId;
    private int frames;
    private readonly Queue<ExecutionReceipt> pending=new();
    public ExecutionReceipt? Current { get; private set; }
    public int Started { get; private set; }
    public int Completed { get; private set; }
    public int Cancelled { get; private set; }
    public int Rejected { get; private set; }
    public OperationResult Start(ExecutionRequest value,long timeMs)
    {
        if(request is not null||pending.Count>=FoundationBudgets.EventQueueCapacity||!AnimationCatalog.All.ContainsKey(value.AnimationId)||value.RunId<=lastRunId||value.DurationMs<100||value.RequiredFrames is <1 or >1000)
        {Rejected++;return OperationResult.Fail("Executor busy or unknown animation");}
        lastRunId=value.RunId;request=value;startedMs=lastTickMs=timeMs;state=ExecutionState.Prepare;frames=0;Started++;
        Current=new(value.RunId,value.CorrelationId,value.AnimationId,state,0,ExecutionEvidence.Simulated,timeMs);
        return OperationResult.Ok();
    }
    public OperationResult Cancel(long runId,long timeMs,string reason,bool immediate=false)
    {
        if(request is null||runId!=request.RunId)return OperationResult.Fail("Run ID is not active");
        if(immediate){Finish(timeMs,"Cancelled: "+reason,false);return OperationResult.Ok();}
        if(state==ExecutionState.Cancelling)return OperationResult.Ok();
        state=ExecutionState.Cancelling;cancellingMs=timeMs;Current=Current! with{State=state,Reason=reason,TimeMs=timeMs};return OperationResult.Ok();
    }
    public IReadOnlyList<ExecutionReceipt> Tick(long timeMs,bool presentationAvailable=true)
    {
        var output=new List<ExecutionReceipt>();while(pending.Count>0)output.Add(pending.Dequeue());
        if(request is null)return output;
        if(timeMs<lastTickMs)throw new ArgumentOutOfRangeException(nameof(timeMs));
        lastTickMs=timeMs;long elapsed=timeMs-startedMs;
        if(state==ExecutionState.Cancelling)
        {
            if(timeMs-cancellingMs>=120){Finish(timeMs,"Cancelled: safe interruption",false);if(pending.Count>0)output.Add(pending.Dequeue());}
            return output;
        }
        double progress=elapsed/(double)request.DurationMs;
        state=progress<.15?ExecutionState.Prepare:progress<.78?ExecutionState.Perform:progress<.94?ExecutionState.Finish:ExecutionState.Recovery;
        if(state==ExecutionState.Perform&&presentationAvailable)frames++;
        Current=new(request.RunId,request.CorrelationId,request.AnimationId,state,frames,ExecutionEvidence.Simulated,timeMs);
        output.Add(Current);
        if(progress>=1)
        {
            bool completed=frames>=request.RequiredFrames;
            Finish(timeMs,completed?"Completed":"Cancelled: missing presentation",completed);
            output.Add(pending.Dequeue());
        }
        return output;
    }
    private void Finish(long timeMs,string reason,bool completed)
    {
        if(request is null)return;
        pending.Enqueue(new(request.RunId,request.CorrelationId,request.AnimationId,ExecutionState.Recovery,frames,
            ExecutionEvidence.Simulated,timeMs,reason));
        if(completed)Completed++;else Cancelled++;
        request=null;Current=null;state=ExecutionState.Idle;
    }
}
