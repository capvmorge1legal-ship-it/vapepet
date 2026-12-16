using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using VapePet.Core;

namespace VapePet.Simulation;

public enum DialogueSource { LocalCommand, LocalTemplate, MockModel, CachedMockModel, KnowledgeBase }
public sealed class DialogueSettings
{
    public int Version { get;set; }=1;
    public string Schema { get;set; }="vapepet.dialogue/1";
    public bool AiEnabled { get;set; }=true;
    public bool LocalCommandsEnabled { get;set; }=true;
    public bool LocalFallbackEnabled { get;set; }=true;
    public string Style { get;set; }="warm";
    public int MaxResponseChars { get;set; }=2000;
    public int HistoryLimit { get;set; }=128;
    public int MaxContextTokens { get;set; }=2048;
    public AiRoutingMode RoutingMode { get;set; }=AiRoutingMode.OfflineOnly;
    public string PreferredModelId { get;set; }="mock-localmodel";
    public bool AllowExternalProviders { get;set; }
    public OperationResult Validate()=>Version!=1||Schema!="vapepet.dialogue/1"||Style is not("warm" or"brief" or"playful")||
        MaxResponseChars<80||MaxResponseChars>16000||HistoryLimit<8||HistoryLimit>512||MaxContextTokens<128||MaxContextTokens>32768||
        PreferredModelId.Length>160?OperationResult.Fail("Invalid dialogue settings"):OperationResult.Ok();
}
public sealed record DialogueRequest(string ConversationId,string Text,bool OwnerApprovedExternal=false,bool ShadowMode=false,
    bool ForceModel=false,bool Cacheable=false)
{
    [System.Text.Json.Serialization.JsonIgnore]public IReadOnlyDictionary<string,string>? Grants { get;init; }
}
public sealed record DialogueResponse(string TurnId,string ConversationId,string Text,DialogueSource Source,string Status,
    string ModelId,string Explanation,AiRequestPreview? RequestPreview,AiContextBundle? Context,AiUsageRecord? Usage);
public sealed record DialogueStreamChunk(string ConversationId,int Sequence,string Text,bool Done,DialogueSource Source);

public sealed class DialogueSettingsStore
{
    private readonly string path;
    public bool CanSave { get;private set; }=true;
    public string Status { get;private set; }="Empty";
    public DialogueSettingsStore(string path)=>this.path=Path.GetFullPath(path);
    public DialogueSettings Load()
    {
        try
        {
            if(!File.Exists(path)){Status="Empty";return new();}
            var result=Parse(File.ReadAllText(path));if(result.Settings is not null){Status="Loaded";return result.Settings;}
            if(result.Status=="UnsupportedVersion"){CanSave=false;Status=result.Status;return new();}
            if(File.Exists(path+".bak")){var backup=Parse(File.ReadAllText(path+".bak"));if(backup.Settings is not null){Status="Recovered";return backup.Settings;}}
            Status="Invalid";return new();
        }
        catch(IOException){Status="IOError";return new();}
        catch(UnauthorizedAccessException){Status="IOError";return new();}
    }
    public OperationResult Save(DialogueSettings settings)
    {
        if(!CanSave)return OperationResult.Fail("Refusing to overwrite newer dialogue settings");var validation=settings.Validate();if(!validation.Success)return validation;
        try
        {
            string? directory=Path.GetDirectoryName(path);if(!string.IsNullOrEmpty(directory))Directory.CreateDirectory(directory);
            string json=JsonSerializer.Serialize(settings),temp=path+".tmp";if(File.Exists(path))File.Copy(path,path+".bak",true);
            using(var stream=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None)){using var writer=new StreamWriter(stream);writer.Write(json);writer.Flush();stream.Flush(true);}
            File.Move(temp,path,true);Status="Saved";return OperationResult.Ok();
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){Status="IOError";return OperationResult.Fail(ex.Message);}
        finally{if(File.Exists(path+".tmp"))try{File.Delete(path+".tmp");}catch(IOException){}}
    }
    private static (DialogueSettings? Settings,string Status) Parse(string json)
    {
        try
        {
            using var document=JsonDocument.Parse(json);var root=document.RootElement;
            if(root.ValueKind!=JsonValueKind.Object)return(null,"Invalid");
            var allowed=new HashSet<string>(["Version","Schema","AiEnabled","LocalCommandsEnabled","LocalFallbackEnabled","Style","MaxResponseChars","HistoryLimit",
                "MaxContextTokens","RoutingMode","PreferredModelId","AllowExternalProviders"],StringComparer.Ordinal);
            if(root.EnumerateObject().Any(x=>!allowed.Contains(x.Name)))return(null,"Invalid");
            if(root.TryGetProperty("Version",out var version)&&version.GetInt32()>1)return(null,"UnsupportedVersion");
            var settings=JsonSerializer.Deserialize<DialogueSettings>(json);return settings?.Validate().Success==true?(settings,"Loaded"):(null,"Invalid");
        }
        catch(JsonException){return(null,"Invalid");}
    }
}

/// <summary>Dialogue orchestration over existing LifeSimulation services. No background workers and no real AI endpoints.</summary>
public sealed class DialogueEngine : IDisposable
{
    private readonly LifeSimulation simulation;
    private readonly AiProviderEngine providers;
    private readonly IntelligentRouter router;
    private readonly ContextIntelligence context;
    private readonly AiSecurityGateway security;
    private readonly AiResourceManager resources;
    private readonly NaturalCommandEngine commands;
    private readonly Queue<AiConversationEntry> history=[];
    private readonly Dictionary<string,CancellationTokenSource> active=new(StringComparer.Ordinal);
    private readonly Dictionary<string,DialogueResponse> last=new(StringComparer.Ordinal);
    private long ids;
    public DialogueSettings Settings { get;private set; }=new();
    public IReadOnlyList<AiConversationEntry> History=>history.ToArray();
    public int ActiveGenerations=>active.Count;
    public DialogueEngine(LifeSimulation simulation,AiProviderEngine providers,IntelligentRouter router,ContextIntelligence context,
        AiSecurityGateway security,AiResourceManager resources)
    {this.simulation=simulation;this.providers=providers;this.router=router;this.context=context;this.security=security;this.resources=resources;commands=new(simulation.Skills,simulation.Companion);}
    public void ApplySettings(DialogueSettings settings){var validation=settings.Validate();if(!validation.Success)throw new InvalidDataException(validation.Error);Settings=settings;TrimHistory();}
    public async Task<DialogueResponse> SendAsync(DialogueRequest request,CancellationToken cancellationToken=default)
    {
        try
        {
            await foreach(var _ in StreamAsync(request,cancellationToken).ConfigureAwait(false)){}
            return last[request.ConversationId];
        }
        catch(OperationCanceledException){throw;}
        catch(Exception ex)when(ex is InvalidDataException or TimeoutException)
        {
            if(!Settings.LocalFallbackEnabled)throw;
            string reason=ex is TimeoutException?"timeout":"provider-unavailable";
            var response=Local(request,"Локальный режим: Mock Provider недоступен ("+reason+"). Автономная жизнь и команды продолжают работать.","Fallback");
            last[request.ConversationId]=response;return response;
        }
    }
    public async IAsyncEnumerable<DialogueStreamChunk> StreamAsync(DialogueRequest request,[EnumeratorCancellation]CancellationToken cancellationToken=default)
    {
        Validate(request);using var linked=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lock(active){if(active.TryGetValue(request.ConversationId,out var previous))previous.Cancel();active[request.ConversationId]=linked;}
        string? pending=null;
        try
        {
            long userId=++ids;AddHistory(new(userId,simulation.Clock.NowMs,"user",request.Text,"user"));
            if(Settings.LocalCommandsEnabled&&!request.ForceModel)
            {
                var parsed=commands.Parse(request.Text);
                if(parsed.Intent!=CommandIntent.None)
                {
                    DialogueResponse local;
                    if(request.ShadowMode)local=Local(request,"Shadow: команда разобрана локально, Skill Engine не вызван.","Shadow");
                    else if(parsed.RequiresClarification||parsed.Intent==CommandIntent.Unsafe)local=Local(request,parsed.Message,"Clarification");
                    else
                    {
                        var result=commands.Execute(request.Text,request.Grants);local=new("turn-"+(++ids),request.ConversationId,result.Message,DialogueSource.LocalCommand,
                            result.Success?"Completed":"Rejected",parsed.SkillId,"Существующий Natural Command Engine → Skill Engine",null,null,null);
                        AddAssistant(local);
                    }
                    last[request.ConversationId]=local;
                    yield return new(request.ConversationId,0,local.Text,false,local.Source);yield return new(request.ConversationId,1,"",true,local.Source);yield break;
                }
            }
            if(!Settings.AiEnabled)
            {
                var disabled=Local(request,"Локальный режим: AI Providers выключены. Внешняя генерация не выполнялась.","ProvidersDisabled");last[request.ConversationId]=disabled;
                yield return new(request.ConversationId,0,disabled.Text,false,disabled.Source);yield return new(request.ConversationId,1,"",true,disabled.Source);yield break;
            }
            var bundle=context.Build(request.Text,history.ToArray(),simulation.Clock.NowMs,Settings.MaxContextTokens);
            string style=$"Synthetic pet style={Settings.Style}; personality curiosity={simulation.Personality.Value.Curiosity:0.###}; emotion joy={simulation.Emotions.Joy:0.###}. Respond briefly.";
            var route=router.Route(new(){Task=AiTaskKind.Question,Mode=Settings.RoutingMode,PreferredModelId=Settings.PreferredModelId,
                EstimatedInputTokens=bundle.EstimatedTokens+AiTokenEstimator.Estimate(style+request.Text),MaxOutputTokens=Math.Min(Settings.MaxResponseChars/2,resources.EffectiveOutputLimit),
                AllowExternal=Settings.AllowExternalProviders&&Settings.RoutingMode!=AiRoutingMode.OfflineOnly});
            if(!route.Success)
            {
                var fallback=Local(request,"Локальный режим: подходящая модель не выбрана ("+route.Explanation+").","RouteUnavailable");last[request.ConversationId]=fallback;
                yield return new(request.ConversationId,0,fallback.Text,false,fallback.Source);yield return new(request.ConversationId,1,"",true,fallback.Source);yield break;
            }
            string requestId="dialogue-"+(++ids);var aiRequest=new AiRequest(requestId,route.ModelId,style+"\nUser: "+request.Text,bundle.Items,
                Math.Min(Settings.MaxResponseChars/2,resources.EffectiveOutputTokensSafe()),AiResponseKind.Text);
            var provider=providers.Provider(route.ProviderId);var authorization=security.Authorize(aiRequest,provider,request.OwnerApprovedExternal,simulation.Clock.NowMs);
            if(!authorization.Allowed)
            {
                var denied=Local(request,"Запрос не отправлен: "+authorization.Reason+". Локальный Brain продолжает работать.","SecurityDenied");
                last[request.ConversationId]=denied;yield return new(request.ConversationId,0,denied.Text,false,denied.Source);yield return new(request.ConversationId,1,"",true,denied.Source);yield break;
            }
            bool cacheable=request.Cacheable&&bundle.Items.All(x=>x.Classification!=AiDataClass.Forbidden);
            if(resources.TryGetCached(aiRequest,cacheable,out var cached)&&cached is not null)
            {
                var response=ModelResponse(request,cached.Text,DialogueSource.CachedMockModel,"Cached",cached.ModelId,"Exact synthetic cache hit; provider not called",authorization.Preview,bundle,null);
                last[request.ConversationId]=response;yield return new(request.ConversationId,0,response.Text,false,response.Source);yield return new(request.ConversationId,1,"",true,response.Source);yield break;
            }
            var budget=resources.Begin(aiRequest,providers.Model(route.ModelId));
            if(!budget.Allowed)
            {
                var denied=Local(request,"Запрос не отправлен: "+budget.Reason+". Использован локальный fallback.","BudgetDenied");last[request.ConversationId]=denied;
                yield return new(request.ConversationId,0,denied.Text,false,denied.Source);yield return new(request.ConversationId,1,"",true,denied.Source);yield break;
            }
            pending=budget.Reservation!.ReservationId;
            var text=new StringBuilder();AiUsage usage=AiUsage.Unknown;string finish="";int sequence=0;
            await foreach(var chunk in providers.StreamAsync(aiRequest,linked.Token).WithCancellation(linked.Token).ConfigureAwait(false))
            {
                if(chunk.Done){usage=chunk.Usage??AiUsage.Unknown;finish=chunk.FinishReason;continue;}
                text.Append(chunk.Text);yield return new(request.ConversationId,sequence++,chunk.Text,false,DialogueSource.MockModel);
            }
            var aiResponse=new AiResponse(requestId,route.ModelId,text.ToString(),finish,usage);var validation=aiResponse.Validate(aiRequest,providers.Model(route.ModelId));
            if(!validation.Success)throw new InvalidDataException(validation.Error);
            var usageRecord=resources.Complete(pending,aiResponse,providers.Model(route.ModelId));pending=null;resources.StoreCached(aiRequest,aiResponse,cacheable);
            security.RecordModelOutput(requestId,aiResponse.Text,simulation.Clock.NowMs);
            var modelResponse=ModelResponse(request,aiResponse.Text,DialogueSource.MockModel,"Completed",route.ModelId,route.Explanation,authorization.Preview,bundle,usageRecord);
            last[request.ConversationId]=modelResponse;yield return new(request.ConversationId,sequence,"",true,DialogueSource.MockModel);
        }
        finally
        {
            if(pending is not null)resources.Cancel(pending);
            lock(active){if(active.TryGetValue(request.ConversationId,out var current)&&ReferenceEquals(current,linked))active.Remove(request.ConversationId);}
        }
    }
    public bool Interrupt(string conversationId){lock(active){if(!active.TryGetValue(conversationId,out var value))return false;value.Cancel();return true;}}
    public void ClearHistory(){history.Clear();last.Clear();}
    public void Dispose(){lock(active){foreach(var item in active.Values)item.Cancel();active.Clear();}}
    private DialogueResponse ModelResponse(DialogueRequest request,string text,DialogueSource source,string status,string model,string explanation,
        AiRequestPreview preview,AiContextBundle bundle,AiUsageRecord? usage)
    {
        if(text.Length>Settings.MaxResponseChars){text=text[..Settings.MaxResponseChars];status="Truncated";}
        var response=new DialogueResponse("turn-"+(++ids),request.ConversationId,text,source,status,model,explanation,preview,bundle,usage);AddAssistant(response);return response;
    }
    private DialogueResponse Local(DialogueRequest request,string text,string status)
    {
        var response=new DialogueResponse("turn-"+(++ids),request.ConversationId,text,DialogueSource.LocalTemplate,status,"","Ограниченный локальный шаблон, не результат языковой модели",null,null,null);
        AddAssistant(response);return response;
    }
    private void AddAssistant(DialogueResponse response)=>AddHistory(new(++ids,simulation.Clock.NowMs,"assistant",response.Text,response.Source.ToString()));
    private void AddHistory(AiConversationEntry item){history.Enqueue(item);TrimHistory();}
    private void TrimHistory(){while(history.Count>Settings.HistoryLimit*2)history.Dequeue();}
    private static void Validate(DialogueRequest request)
    {
        if(string.IsNullOrWhiteSpace(request.ConversationId)||request.ConversationId.Length>100||string.IsNullOrWhiteSpace(request.Text)||request.Text.Length>6000)
            throw new InvalidDataException("Invalid dialogue request");
    }
}

internal static class DialogueResourceExtensions
{
    public static int EffectiveOutputTokensSafe(this AiResourceManager resources)=>Math.Max(1,resources.EffectiveOutputLimit);
}
