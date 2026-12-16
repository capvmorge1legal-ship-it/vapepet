using System.Runtime.CompilerServices;
using System.Text.Json;
using VapePet.Core;

namespace VapePet.Simulation;

public enum AiProviderKind { OpenAI, Anthropic, GoogleGemini, DeepSeek, Groq, Ollama, LmStudio, OpenAiCompatible, LocalModel }
[Flags] public enum AiModelCapabilities { None=0, Text=1, Streaming=2, Tools=4, Vision=8, Documents=16, Audio=32, StructuredData=64, Embeddings=128 }
public enum AiResponseKind { Text, Json, ToolCall }
public enum AiDataClass { LocalOnly, Shareable, Forbidden }

public sealed record AiProviderDescriptor(string Id,AiProviderKind Kind,string DisplayName,bool IsLocal);
public sealed record AiModelDescriptor(string Id,string ProviderId,AiModelCapabilities Capabilities,int MaxContextTokens,int MaxOutputTokens,
    int QualityRank,decimal InputCostPerMillion,decimal OutputCostPerMillion)
{
    public OperationResult Validate()=>string.IsNullOrWhiteSpace(Id)||string.IsNullOrWhiteSpace(ProviderId)||MaxContextTokens<128||MaxOutputTokens<1||
        QualityRank<0||QualityRank>100||InputCostPerMillion<0||OutputCostPerMillion<0?OperationResult.Fail("Invalid model descriptor"):OperationResult.Ok();
}
public sealed class AiProviderConfiguration
{
    public string ProviderId { get;set; }="";
    public bool Enabled { get;set; }=true;
    public int TimeoutMs { get;set; }=5000;
    public int MaxContextTokens { get;set; }=32768;
    public OperationResult Validate(string expected)=>ProviderId!=expected||TimeoutMs<1||TimeoutMs>120000||MaxContextTokens<128||MaxContextTokens>2_000_000
        ?OperationResult.Fail("Invalid provider configuration"):OperationResult.Ok();
}
public sealed record AiContextItem(string Id,string Text,AiDataClass Classification,string Source)
{
    public OperationResult Validate()=>string.IsNullOrWhiteSpace(Id)||Id.Length>100||Text.Length>65536||string.IsNullOrWhiteSpace(Source)||Source.Length>200
        ?OperationResult.Fail("Invalid AI context item"):OperationResult.Ok();
}
public sealed record AiRequest(string RequestId,string ModelId,string Prompt,IReadOnlyList<AiContextItem> Context,int MaxOutputTokens=512,
    AiResponseKind ResponseKind=AiResponseKind.Text)
{
    public int EstimatedInputTokens=>AiTokenEstimator.Estimate(Prompt)+Context.Sum(x=>AiTokenEstimator.Estimate(x.Text));
    public OperationResult Validate()
    {
        if(string.IsNullOrWhiteSpace(RequestId)||RequestId.Length>100||string.IsNullOrWhiteSpace(ModelId)||ModelId.Length>160||
            Prompt.Length>65536||Context.Count>128||MaxOutputTokens<1||MaxOutputTokens>32768||!Enum.IsDefined(ResponseKind))return OperationResult.Fail("AI request limits invalid");
        return Context.Any(x=>!x.Validate().Success)?OperationResult.Fail("AI context invalid"):OperationResult.Ok();
    }
}
public sealed record AiUsage(int? InputTokens,int? OutputTokens)
{
    public static AiUsage Unknown=>new(null,null);
    public OperationResult Validate()=>InputTokens<0||OutputTokens<0?OperationResult.Fail("Negative AI usage"):OperationResult.Ok();
}
public sealed record AiResponse(string RequestId,string ModelId,string Text,string FinishReason,AiUsage Usage)
{
    public OperationResult Validate(AiRequest request,AiModelDescriptor model)
    {
        if(RequestId!=request.RequestId||ModelId!=request.ModelId||Text.Length>request.MaxOutputTokens*8||FinishReason.Length>40||!Usage.Validate().Success)
            return OperationResult.Fail("Invalid AI response envelope");
        if(ResponseIsStructured(request.ResponseKind))
        {
            try{using var json=JsonDocument.Parse(string.IsNullOrWhiteSpace(Text)?"":Text);if(json.RootElement.ValueKind!=JsonValueKind.Object)return OperationResult.Fail("Structured AI response must be an object");}
            catch(JsonException){return OperationResult.Fail("Malformed structured AI response");}
        }
        return OperationResult.Ok();
    }
    private static bool ResponseIsStructured(AiResponseKind kind)=>kind is AiResponseKind.Json or AiResponseKind.ToolCall;
}
public sealed record AiStreamChunk(string RequestId,int Sequence,string Text,bool Done,AiUsage? Usage=null,string FinishReason="");

public interface IAiProvider
{
    AiProviderDescriptor Descriptor { get; }
    AiProviderConfiguration Configuration { get; }
    IReadOnlyList<AiModelDescriptor> Models { get; }
    bool IsAvailable { get; }
    OperationResult ValidateConfiguration();
    IAsyncEnumerable<AiStreamChunk> StreamAsync(AiRequest request,CancellationToken cancellationToken);
}

public sealed class MockAiProvider : IAiProvider
{
    private readonly Func<TimeSpan,CancellationToken,Task> delay;
    public AiProviderDescriptor Descriptor { get; }
    public AiProviderConfiguration Configuration { get; }
    public IReadOnlyList<AiModelDescriptor> Models { get; }
    public bool IsAvailable { get;set; }=true;
    public string ResponseText { get;set; }="";
    public int DelayMs { get;set; }
    public string FailureMode { get;set; }="";
    public int Calls { get;private set; }
    public MockAiProvider(AiProviderKind kind=AiProviderKind.LocalModel,string? id=null,Func<TimeSpan,CancellationToken,Task>? delay=null)
    {
        this.delay=delay??Task.Delay;
        string providerId=id??kind.ToString().ToLowerInvariant();bool local=kind is AiProviderKind.Ollama or AiProviderKind.LmStudio or AiProviderKind.LocalModel;
        Descriptor=new(providerId,kind,"Mock "+kind,local);Configuration=new(){ProviderId=providerId};
        var capabilities=AiModelCapabilities.Text|AiModelCapabilities.Streaming|AiModelCapabilities.Tools|AiModelCapabilities.Documents|AiModelCapabilities.StructuredData;
        if(kind is AiProviderKind.OpenAI or AiProviderKind.Anthropic or AiProviderKind.GoogleGemini)capabilities|=AiModelCapabilities.Vision|AiModelCapabilities.Audio;
        Models=[new("mock-"+providerId,providerId,capabilities,32768,4096,local?60:80,local?0:1.25m,local?0:5m)];
    }
    public OperationResult ValidateConfiguration()=>Configuration.Validate(Descriptor.Id);
    public async IAsyncEnumerable<AiStreamChunk> StreamAsync(AiRequest request,[EnumeratorCancellation]CancellationToken cancellationToken=default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if(!IsAvailable||!Configuration.Enabled)throw new InvalidDataException("Mock provider unavailable");
        var validation=ValidateConfiguration();if(!validation.Success)throw new InvalidDataException(validation.Error);
        Calls++;if(FailureMode=="before")throw new InvalidDataException("Injected provider failure");
        if(DelayMs>0)await delay(TimeSpan.FromMilliseconds(DelayMs),cancellationToken).ConfigureAwait(false);
        string text=ResponseText.Length>0?ResponseText:"Mock synthetic response: "+request.Prompt;
        if(FailureMode=="invalid")text="not-json";
        int sequence=0;
        for(int offset=0;offset<text.Length;offset+=48)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if(FailureMode=="middle"&&offset>=48)throw new InvalidDataException("Injected streaming failure");
            yield return new(request.RequestId,sequence++,text.Substring(offset,Math.Min(48,text.Length-offset)),false);
            if(DelayMs>0)await delay(TimeSpan.FromMilliseconds(DelayMs),cancellationToken).ConfigureAwait(false);
        }
        AiUsage? usage=FailureMode=="unknown-usage"?AiUsage.Unknown:new(request.EstimatedInputTokens,AiTokenEstimator.Estimate(text));
        yield return new(request.RequestId,sequence,"",true,usage,"completed");
    }
}

public sealed class AiProviderEngine
{
    private readonly Dictionary<string,IAiProvider> providers=new(StringComparer.Ordinal);
    public IReadOnlyCollection<IAiProvider> Providers=>providers.Values.ToArray();
    public IReadOnlyList<AiModelDescriptor> Catalog=>providers.Values.SelectMany(x=>x.Models).OrderBy(x=>x.Id,StringComparer.Ordinal).ToArray();
    public int ActiveStreams { get;private set; }
    public OperationResult Register(IAiProvider provider)
    {
        if(providers.ContainsKey(provider.Descriptor.Id)||provider.Models.Count==0||provider.Models.Count>64||provider.Models.Any(x=>x.ProviderId!=provider.Descriptor.Id||!x.Validate().Success))
            return OperationResult.Fail("Invalid or duplicate AI provider");
        var validation=provider.ValidateConfiguration();if(!validation.Success)return validation;
        providers.Add(provider.Descriptor.Id,provider);return OperationResult.Ok();
    }
    public IAiProvider Provider(string id)=>providers.TryGetValue(id,out var value)?value:throw new InvalidDataException("Unknown AI provider "+id);
    public AiModelDescriptor Model(string id)=>Catalog.FirstOrDefault(x=>x.Id==id)??throw new InvalidDataException("Unknown AI model "+id);
    public OperationResult ValidateConfiguration(string providerId)
    {
        if(!providers.TryGetValue(providerId,out var provider))return OperationResult.Fail("Unknown AI provider");
        var result=provider.ValidateConfiguration();if(!result.Success||provider.Models.Any(x=>x.MaxContextTokens>provider.Configuration.MaxContextTokens&&x.Id.Length==0))
            return OperationResult.Fail("Provider configuration mismatch");return OperationResult.Ok();
    }
    public async IAsyncEnumerable<AiStreamChunk> StreamAsync(AiRequest request,[EnumeratorCancellation]CancellationToken cancellationToken=default)
    {
        var validation=request.Validate();if(!validation.Success)throw new InvalidDataException(validation.Error);
        var model=Model(request.ModelId);var provider=Provider(model.ProviderId);
        if(request.MaxOutputTokens>model.MaxOutputTokens||request.EstimatedInputTokens+request.MaxOutputTokens>Math.Min(model.MaxContextTokens,provider.Configuration.MaxContextTokens))
            throw new InvalidDataException("AI context or output exceeds model limits");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);timeout.CancelAfter(provider.Configuration.TimeoutMs);
        ActiveStreams++;
        await using(var stream=provider.StreamAsync(request,timeout.Token).GetAsyncEnumerator(timeout.Token))
        {
            try
            {
                int expected=0,characters=0;bool done=false;
                while(true)
                {
                    AiStreamChunk chunk;
                    try
                    {
                        if(!await stream.MoveNextAsync().ConfigureAwait(false))break;
                        chunk=stream.Current;
                    }
                    catch(OperationCanceledException)when(!cancellationToken.IsCancellationRequested){throw new TimeoutException("AI provider timeout");}
                    if(done||chunk.RequestId!=request.RequestId||chunk.Sequence!=expected++)throw new InvalidDataException("Invalid AI stream sequence");
                    characters+=chunk.Text.Length;if(characters>request.MaxOutputTokens*8)throw new InvalidDataException("AI stream exceeds output limit");
                    if(chunk.Done)done=true;
                    yield return chunk;
                }
                if(!done)throw new InvalidDataException("AI stream ended without completion");
            }
            finally{ActiveStreams--;}
        }
    }
    public async Task<AiResponse> GenerateAsync(AiRequest request,CancellationToken cancellationToken=default)
    {
        var text=new System.Text.StringBuilder();AiUsage usage=AiUsage.Unknown;string finish="";
        await foreach(var chunk in StreamAsync(request,cancellationToken).ConfigureAwait(false))
        {text.Append(chunk.Text);if(chunk.Done){usage=chunk.Usage??AiUsage.Unknown;finish=chunk.FinishReason;}}
        var response=new AiResponse(request.RequestId,request.ModelId,text.ToString(),finish,usage);var validation=response.Validate(request,Model(request.ModelId));
        if(!validation.Success)throw new InvalidDataException(validation.Error);return response;
    }
    public static AiProviderEngine WithMockCatalog()
    {
        var engine=new AiProviderEngine();foreach(var kind in Enum.GetValues<AiProviderKind>())engine.Register(new MockAiProvider(kind));return engine;
    }
}

public static class AiTokenEstimator
{
    public static int Estimate(string text)=>string.IsNullOrEmpty(text)?0:Math.Max(1,(text.Length+3)/4);
    public static decimal Cost(int input,int output,AiModelDescriptor model)=>input/1_000_000m*model.InputCostPerMillion+output/1_000_000m*model.OutputCostPerMillion;
}
