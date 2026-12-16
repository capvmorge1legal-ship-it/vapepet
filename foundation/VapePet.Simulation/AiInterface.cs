using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using VapePet.Core;

namespace VapePet.Simulation;

public static class AiInterfaceSections
{
    public static readonly IReadOnlyList<string> All=["chat","models","providers","voice","knowledge","usage","limits","tool-permissions","context-inspector"];
}

/// <summary>Nine offline UiDocument views over the actual AiRuntime. No new UI framework or background timer.</summary>
public sealed class AiInterface
{
    private readonly AiRuntime runtime;
    private readonly Dictionary<string,UiDocument> documents=new(StringComparer.Ordinal);
    public UiEngine Ui { get; }=new();
    public ThemeEngine Themes { get; }=new();
    public IReadOnlyDictionary<string,UiDocument> Documents=>documents;
    public AiInterface(AiRuntime runtime)
    {
        this.runtime=runtime;Ui.Register(UiCommandType.QuickAction,Execute);Rebuild();
    }
    public UiDocument Document(string id)=>documents.TryGetValue(id,out var value)?value:throw new InvalidDataException("Unknown AI section "+id);
    public void Rebuild()
    {
        documents.Clear();foreach(string id in AiInterfaceSections.All)documents.Add(id,Build(id));
        foreach(var document in documents.Values)
        {
            var validation=Ui.Validate(document);if(!validation.Success)throw new InvalidDataException(document.Id+": "+string.Join(';',validation.Errors));
        }
    }
    public OperationResult Execute(UiCommand command)
    {
        if(command.Type!=UiCommandType.QuickAction||!command.Validate())return OperationResult.Fail("Invalid AI UI command");
        string Value(string key)=>command.Parameters?.GetValueOrDefault(key)??"";
        try
        {
            switch(command.Argument)
            {
                case "chat.send":
                {
                    string text=Value("text");if(string.IsNullOrWhiteSpace(text))return OperationResult.Fail("Chat text is required");
                    var response=runtime.Dialogue.SendAsync(new("ui-chat",text,ShadowMode:Value("shadow")=="true"){Grants=null}).GetAwaiter().GetResult();
                    return response.Status is "Completed" or "Fallback" or "RouteUnavailable" or "ProvidersDisabled" or "Shadow" or "Clarification"?OperationResult.Ok():OperationResult.Fail(response.Text);
                }
                case "chat.interrupt":return runtime.Dialogue.Interrupt("ui-chat")?OperationResult.Ok():OperationResult.Fail("No active UI chat generation");
                case "model.select":
                {
                    string id=Value("model");runtime.Providers.Model(id);var settings=runtime.Dialogue.Settings;
                    runtime.Dialogue.ApplySettings(new(){Version=settings.Version,Schema=settings.Schema,AiEnabled=settings.AiEnabled,LocalCommandsEnabled=settings.LocalCommandsEnabled,
                        LocalFallbackEnabled=settings.LocalFallbackEnabled,Style=settings.Style,MaxResponseChars=settings.MaxResponseChars,HistoryLimit=settings.HistoryLimit,
                        MaxContextTokens=settings.MaxContextTokens,RoutingMode=AiRoutingMode.Manual,PreferredModelId=id,AllowExternalProviders=settings.AllowExternalProviders});return OperationResult.Ok();
                }
                case "provider.toggle":
                {
                    var provider=runtime.Providers.Provider(Value("provider"));provider.Configuration.Enabled=!provider.Configuration.Enabled;return OperationResult.Ok();
                }
                case "voice.push":return runtime.Voice.BeginPushToTalk();
                case "voice.interrupt":return runtime.Voice.InterruptPlayback();
                case "voice.configure":
                {
                    if(!float.TryParse(Value("rate"),NumberStyles.Float,CultureInfo.InvariantCulture,out float rate)||!float.TryParse(Value("volume"),NumberStyles.Float,CultureInfo.InvariantCulture,out float volume))
                        return OperationResult.Fail("Invalid synthetic voice values");
                    return runtime.Voice.Configure(new(Value("voice").Length>0?Value("voice"):"synthetic-cat",rate,volume));
                }
                case "knowledge.delete":return runtime.Knowledge.Delete(Value("id"))?OperationResult.Ok():OperationResult.Fail("Knowledge document not found");
                case "limits.apply":
                {
                    if(!long.TryParse(Value("daily"),out long daily)||!long.TryParse(Value("monthly"),out long monthly)||daily<100||monthly<daily||monthly>100_000_000)
                        return OperationResult.Fail("Invalid token limits");runtime.Resources.Limits.DailyTokenLimit=daily;runtime.Resources.Limits.MonthlyTokenLimit=monthly;return OperationResult.Ok();
                }
                case "tools.toggle":runtime.Security.Policy.AllowTools=!runtime.Security.Policy.AllowTools;return OperationResult.Ok();
                case "context.delete-episode":
                {
                    if(!long.TryParse(Value("event"),out long eventId))return OperationResult.Fail("Invalid episode ID");return runtime.Context.DeleteEpisode(eventId);
                }
                case "context.refresh":return OperationResult.Ok();
                default:return OperationResult.Fail("Unknown AI UI action");
            }
        }
        catch(Exception ex)when(ex is InvalidDataException or InvalidOperationException or TimeoutException){return OperationResult.Fail(ex.Message);}
    }

    private UiDocument Build(string section)
    {
        string title=section switch{"chat"=>"AI — чат с питомцем","models"=>"AI — выбор модели","providers"=>"AI — провайдеры",
            "voice"=>"AI — голосовые настройки","knowledge"=>"AI — база знаний","usage"=>"AI — история использования",
            "limits"=>"AI — лимиты","tool-permissions"=>"AI — разрешения инструментов",_=>"AI — Context Inspector"};
        var root=Root(section,title);var state=new UiStateStore();
        switch(section)
        {
            case "chat":BuildChat(root,state);break;case "models":BuildModels(root);break;case "providers":BuildProviders(root);break;
            case "voice":BuildVoice(root);break;case "knowledge":BuildKnowledge(root);break;case "usage":BuildUsage(root);break;
            case "limits":BuildLimits(root);break;case "tool-permissions":BuildTools(root);break;default:BuildContext(root);break;
        }
        return new(){Id="ai-"+section,Width=960,Height=640,ThemeId=Themes.CurrentId,Roots=[root],State=state};
    }
    private void BuildChat(UiComponent root,UiStateStore state)
    {
        state.Set("chat.input","Synthetic message");root.Children.Add(Input("chat-input","chat.input",24,58,660,42,state));
        root.Children.Add(Button("chat-send","Отправить",24,112,210,"chat.send",new(){["text"]="Расскажи коротко о синтетическом мире"}));
        root.Children.Add(Button("chat-stop","Прервать",246,112,210,"chat.interrupt"));
        var history=runtime.Dialogue.History.TakeLast(12).Reverse().Select(x=>$"{x.Role}: {x.Text}").ToArray();
        root.Children.Add(List("chat-history",history.Length>0?history:["История пуста — сообщения появятся после отправки"],24,174,912,390));
        root.Children.Add(Label("chat-source","Локальные команды и шаблоны явно отделены от MockModel",24,578,912));
    }
    private void BuildModels(UiComponent root)
    {
        var settings=runtime.Dialogue.Settings;root.Children.Add(Label("models-current",$"Текущая: {settings.PreferredModelId}; режим: {settings.RoutingMode}",24,58,912));
        root.Children.Add(List("models-catalog",runtime.Providers.Catalog.Select(x=>$"{x.Id} · {x.Capabilities} · context {x.MaxContextTokens} · quality {x.QualityRank}").ToArray(),24,104,912,370));
        int row=0;foreach(var model in runtime.Providers.Catalog.Take(9)){root.Children.Add(Button("model-select-"+row,model.Id,24+(row%3)*308,492+(row/3)*42,296,"model.select",new(){["model"]=model.Id}));row++;}
    }
    private void BuildProviders(UiComponent root)
    {
        var providers=runtime.Providers.Providers.OrderBy(x=>x.Descriptor.Id,StringComparer.Ordinal).ToArray();int row=0;
        foreach(var provider in providers)
        {
            int y=58+row*54;root.Children.Add(Label("provider-"+row,$"{provider.Descriptor.DisplayName} · {(provider.Descriptor.IsLocal?"local":"external")} · enabled={provider.Configuration.Enabled} · available={provider.IsAvailable}",24,y,690,30));
            root.Children.Add(Button("provider-toggle-"+row,provider.Configuration.Enabled?"Выключить":"Включить",730,y,206,"provider.toggle",new(){["provider"]=provider.Descriptor.Id}));row++;
        }
        root.Children.Add(Label("providers-note","Все девять адаптеров — Mock; сетевые endpoints отсутствуют",24,564,912));
    }
    private void BuildVoice(UiComponent root)
    {
        var voice=runtime.Voice;root.Children.Add(Label("voice-state",$"Состояние: {voice.State}; операции: {voice.ActiveOperations}; микрофон и playback не используются",24,58,912));
        root.Children.Add(new UiComponent{Id="voice-rate",Kind=UiComponentKind.Slider,TextKey="Скорость",X=24,Y=112,Width=440,Height=42,Number=voice.Settings.Rate,Minimum=.5,Maximum=2});
        root.Children.Add(new UiComponent{Id="voice-volume",Kind=UiComponentKind.Slider,TextKey="Громкость",X=496,Y=112,Width=440,Height=42,Number=voice.Settings.Volume,Minimum=0,Maximum=1});
        root.Children.Add(Button("voice-configure","Применить synthetic-cat",24,174,290,"voice.configure",new(){["voice"]="synthetic-cat",["rate"]="1",["volume"]="0.8"}));
        root.Children.Add(Button("voice-push","Push-to-talk: synthetic WAV",334,174,290,"voice.push"));
        root.Children.Add(Button("voice-interrupt","Прервать",644,174,292,"voice.interrupt"));
        var words=voice.LastSpeech?.Words.Select(x=>$"{x.Word}: {x.StartMs}–{x.EndMs} ms").ToArray()??["Синтетическая речь ещё не подготовлена"];
        root.Children.Add(List("voice-timings",words,24,238,912,280));root.Children.Add(Label("voice-note","Lip Sync изменяет существующий RigBones.Mouth по временным меткам",24,548,912));
    }
    private void BuildKnowledge(UiComponent root)
    {
        root.Children.Add(Label("knowledge-count",$"Документов: {runtime.Knowledge.Count}; терминов: {runtime.Knowledge.IndexedTerms}; локальный полнотекстовый индекс",24,58,912));
        root.Children.Add(List("knowledge-documents",runtime.Knowledge.Documents.Count>0?runtime.Knowledge.Documents.Select(x=>$"{x.Id} · v{x.Version} · {x.Title} · {x.Source}").ToArray():["База знаний пуста"],24,104,912,386));
        int row=0;foreach(var document in runtime.Knowledge.Documents.Take(5))root.Children.Add(Button("knowledge-delete-"+row,"Удалить "+document.Id,24+row++*184,510,176,"knowledge.delete",new(){["id"]=document.Id}));
        root.Children.Add(Label("knowledge-note","Факты и предположения модели возвращаются раздельно; embeddings — только будущий интерфейс",24,570,912));
    }
    private void BuildUsage(UiComponent root)
    {
        var snapshot=runtime.Resources.Snapshot();root.Children.Add(Label("usage-summary",$"Записей: {snapshot.HistoryCount}; UNKNOWN: {snapshot.UnknownTelemetryCount}; cache: {snapshot.CachedResponses}; active: {snapshot.ActiveReservations}",24,58,912));
        root.Children.Add(List("usage-history",runtime.Resources.History.TakeLast(16).Reverse().Select(x=>$"{x.ModelId} · {x.Status} · est {x.EstimatedInputTokens+x.EstimatedOutputTokens} · actual {(x.ActualTelemetryKnown?(x.ActualInputTokens+x.ActualOutputTokens).ToString():"UNKNOWN")}").ToArray().DefaultIfEmpty("История использования пуста").ToArray(),24,104,912,450));
    }
    private void BuildLimits(UiComponent root)
    {
        var limits=runtime.Resources.Limits;var snapshot=runtime.Resources.Snapshot();
        string[] rows=[$"Per request: input {limits.PerRequestInputTokens}, output {limits.PerRequestOutputTokens}",$"Daily: {snapshot.DailyEstimatedOrActualTokens} / {limits.DailyTokenLimit} tokens; {snapshot.DailyEstimatedOrActualCost:0.#####} / {limits.DailyCostLimit:0.##} synthetic cost",
            $"Monthly: {snapshot.MonthlyEstimatedOrActualTokens} / {limits.MonthlyTokenLimit} tokens; {snapshot.MonthlyEstimatedOrActualCost:0.#####} / {limits.MonthlyCostLimit:0.##}",$"Retries: {limits.MaxRetries}; history: {limits.HistoryLimit}; cache: {limits.CacheLimit}",$"Resource Governor: {snapshot.GovernorMode}; effective output: {runtime.Resources.EffectiveOutputLimit}"];
        root.Children.Add(List("limits-current",rows,24,58,912,250));
        root.Children.Add(Button("limits-apply","Применить безопасный synthetic preset",24,338,440,"limits.apply",new(){["daily"]="100000",["monthly"]="1000000"}));
        root.Children.Add(Label("limits-note","UNKNOWN телеметрия не заменяется нулём; стоимость рассчитана по Mock-тарифам",24,414,912));
    }
    private void BuildTools(UiComponent root)
    {
        var policy=runtime.Security.Policy;root.Children.Add(Label("tools-state",$"Tools enabled: {policy.AllowTools}; max calls: {policy.MaxToolCalls}; executed: {runtime.Tools.ExecutedCount}",24,58,912));
        root.Children.Add(Button("tools-toggle",policy.AllowTools?"Запретить все инструменты":"Разрешить инструменты",24,104,440,"tools.toggle"));
        root.Children.Add(List("tools-allowed",policy.AllowedTools.Order().Select(x=>$"{x} · sensitive={policy.SensitiveTools.Contains(x)} · SkillEngine + CapabilityBroker").ToArray(),24,166,912,340));
        root.Children.Add(Label("tools-note","Неизвестные tool calls отклоняются; Shadow Mode не вызывает SkillEngine",24,540,912));
    }
    private void BuildContext(UiComponent root)
    {
        var bundle=runtime.Context.Build("текущая ситуация",runtime.Dialogue.History,runtime.Simulation.Clock.NowMs);
        root.Children.Add(Label("context-summary",$"Включено: {bundle.Items.Count}; tokens {bundle.EstimatedTokens}/{bundle.MaxTokens}; truncated={bundle.Truncated}",24,58,912));
        root.Children.Add(List("context-items",bundle.Inspector.Select(x=>$"{x.Id} · {x.Classification} · {x.Reason} · {x.EstimatedTokens} tokens · {x.ContentHash[..12]}").ToArray().DefaultIfEmpty("Нет записей контекста").ToArray(),24,104,912,420));
        root.Children.Add(Button("context-refresh","Обновить проекцию существующей памяти",24,548,440,"context.refresh"));
    }
    private static UiComponent Root(string id,string title)=>new(){Id="ai-root-"+id,Kind=UiComponentKind.Card,TextKey=title,SecondaryTextKey="FOUNDATION DEV5 · SYNTHETIC / OFFLINE",X=0,Y=0,Width=960,Height=640,Padding=12};
    private static UiComponent Label(string id,string text,float x,float y,float width,float height=28)=>new(){Id=id,Kind=UiComponentKind.Label,TextKey=text,X=x,Y=y,Width=width,Height=height};
    private static UiComponent List(string id,IReadOnlyList<string> items,float x,float y,float width,float height)=>new(){Id=id,Kind=UiComponentKind.List,Items=items.ToList(),X=x,Y=y,Width=width,Height=height,Role="scrollable"};
    private static UiComponent Input(string id,string binding,float x,float y,float width,float height,UiStateStore state)=>new(){Id=id,Kind=UiComponentKind.Input,Binding=binding,Value=state.Get(binding),X=x,Y=y,Width=width,Height=height,Interactive=true};
    private static UiComponent Button(string id,string text,float x,float y,float width,string action,Dictionary<string,string>? parameters=null)=>new(){Id=id,Kind=UiComponentKind.Button,TextKey=text,X=x,Y=y,Width=width,Height=34,Interactive=true,Command=new("ai."+id,UiCommandType.QuickAction,action,parameters)};
}

public sealed record AiEvidenceEntry(string Id,string File,int Width,int Height,int Operations,int InteractiveOperations,int NonBackgroundPixels,string ThemeId,string Sha256,bool HitTestPassed,bool DiagnosticsPassed);
public sealed record AiEvidenceManifest(int Version,string Renderer,string Evidence,IReadOnlyList<AiEvidenceEntry> Files);

public static class AiEvidenceGenerator
{
    public static AiEvidenceManifest Generate(string outputDirectory)
    {
        string directory=Path.GetFullPath(outputDirectory);Directory.CreateDirectory(directory);using var runtime=new AiRuntime(8505);
        runtime.Knowledge.Add(new(){Id="pet-world",Title="Синтетический мир",Source="synthetic://dev5/pet-world",Text="Синтетический мир содержит безопасную пряжу для игры питомца.",Metadata=new(){["topic"]="world"}});
        runtime.Dialogue.SendAsync(new("evidence","Расскажи коротко о синтетическом мире",ForceModel:true,Cacheable:true)).GetAwaiter().GetResult();
        runtime.Voice.PrepareSpeech("Синтетический голос питомца").GetAwaiter().GetResult();
        var view=new AiInterface(runtime);var renderer=new OfflineRenderer();var diagnostics=new UiDiagnostics();var files=new List<AiEvidenceEntry>();
        foreach(string id in AiInterfaceSections.All)
        {
            var document=view.Document(id);var frame=renderer.Render(document,view.Themes.Current,DpiLevel.Dpi100);var report=diagnostics.Analyze(document,frame,commands:view.Ui);
            if(!report.Success)throw new InvalidDataException(id+": "+string.Join(';',report.Issues.Where(x=>x.Severity=="Error").Select(x=>x.Code+":"+x.ComponentId)));
            var target=frame.Operations.LastOrDefault(x=>x.Interactive&&x.Enabled);bool hit=target is null||frame.HitTest(target.HitArea.Center)?.ComponentId==target.ComponentId;if(!hit)throw new InvalidDataException("AI UI hit test failed "+id);
            string file=id+".png",path=Path.Combine(directory,file);frame.SavePng(path);int nonBackground=frame.CountNonBackgroundPixels();if(nonBackground<=100)throw new InvalidDataException("Empty AI preview "+id);
            files.Add(new(id,file,frame.Width,frame.Height,frame.Operations.Count,report.InteractiveOperations,nonBackground,view.Themes.CurrentId,
                Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant(),hit,true));
        }
        var manifest=new AiEvidenceManifest(1,"Existing OfflineRenderer RGBA + PNG","Actual AiRuntime state and synthetic operations; not interactive screenshots",files);
        File.WriteAllText(Path.Combine(directory,"manifest.json"),JsonSerializer.Serialize(manifest,new JsonSerializerOptions{WriteIndented=true}));return manifest;
    }
}
