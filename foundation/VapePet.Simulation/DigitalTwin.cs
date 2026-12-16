using System.IO.Compression;
using System.Text.Json;
using VapePet.Core;
using VapePet.Intelligence;
using VapePet.Memory;

namespace VapePet.Simulation;

public sealed record TwinStateData(long TimeMs,int Seed,PersonalityPreset Preset,EmotionVector Emotions,
    PersonalityVector Personality,PersonalityVector PersonalityOrigin,bool PersonalityLocked,MemoryDocument Memory,
    LearningDocument Learning,CompanionState Companion,bool MusicPlaying,bool Hidden,bool UserPresent,bool Working,int IdleSeconds,
    long NextAutonomousMs,WorldPoint PetPosition,WorldObject[] Objects);
public sealed record TwinDocument(int Version,TwinStateData State,SimulationInput[] Inputs,SimulationInput[]? PendingInputs=null,bool ReplayComplete=true,
    long EventId=0,long Correlation=1_000_000);
public sealed record TwinScenario(string Id,long StartMs,long DurationMs,SimulationInput[] Inputs);
public sealed record TwinProfileComparison(PersonalityPreset Preset,int Decisions,int CompletedPlans,int CancelledPlans,
    string[] CompletedScenarioIds,EmotionVector Emotions,string StateHash);

public sealed class DigitalTwin
{
    public DigitalTwin(int seed=4187,PersonalityPreset preset=PersonalityPreset.Balanced,long startMs=0,bool useOrchestrator=true,IExecutionDirector? director=null)
    {
        Life=new LifeSimulation(seed,preset,director,useOrchestrator?new AgentOrchestrator():null,startMs);
    }
    public LifeSimulation Life { get; }
    public SimulationReport Run(long durationMs,long deltaMs=150)
    {
        if(durationMs<0||deltaMs is <1 or >1000)throw new ArgumentOutOfRangeException(nameof(durationMs));
        long internalDelta=Math.Min(deltaMs,100);if(durationMs/internalDelta>10_000_000)throw new ArgumentOutOfRangeException(nameof(durationMs));
        int steps=checked((int)(durationMs/internalDelta));return Life.Run(steps,internalDelta);
    }
    public SimulationReport RunScaled(int realSteps,double timeScale)
    {
        if(realSteps<0||realSteps>2_000_000||!double.IsFinite(timeScale)||timeScale<=0||timeScale>100)throw new ArgumentOutOfRangeException(nameof(timeScale));
        if(timeScale<1)return Life.Run(realSteps,Math.Max(1,(long)Math.Round(100*timeScale)));
        int accelerated=checked((int)Math.Min(10_000_000,realSteps*Math.Ceiling(timeScale)));return Life.Run(accelerated,100);
    }
    public TwinDocument CreateDocument()
    {
        var (eventId,correlation)=Life.EventSequence;
        return new(3,Life.CaptureTwinState(),Life.InputLog.ToArray(),Life.CapturePendingInputs(),Life.ReplayComplete,eventId,correlation);
    }
    public string StateHash()=>StableHash.OfState(CreateDocument());
    public static DigitalTwin Restore(TwinDocument document) => Restore(document,out _);
    public static DigitalTwin Restore(TwinDocument document,IExecutionDirector director) => Restore(document,out _,director);

    internal static DigitalTwin Restore(TwinDocument document,out byte[] stateBytes,IExecutionDirector? director=null)
    {
        if(document.Version is not (2 or 3)||document.State is null||document.State.TimeMs<0||document.Inputs is null||
            document.Inputs.Length>1_000_000||document.EventId<0||document.Correlation<0||
            document.Version==3&&document.PendingInputs is null||
            document.Version==2&&!document.ReplayComplete&&document.PendingInputs is null)
            throw new InvalidDataException("Unsupported twin document");
        stateBytes=TwinStore.EncodeState(document.State);
        var twin=new DigitalTwin(document.State.Seed,document.State.Preset,document.State.TimeMs,director:director);
        var restored=twin.Life.RestoreTwinState(document.State);if(!restored.Success)throw new InvalidDataException(restored.Error);
        twin.Life.RestoreInputLog(document.Inputs,document.PendingInputs,document.ReplayComplete,document.Version==3);
        if(document.Version==3) twin.Life.RestoreEventSequence(document.EventId,document.Correlation);
        return twin;
    }
    public static IReadOnlyList<TwinProfileComparison> ComparePersonalities(TwinScenario scenario,long deltaMs=150)
    {
        var output=new List<TwinProfileComparison>();
        foreach(PersonalityPreset preset in Enum.GetValues<PersonalityPreset>())
        {
            var twin=new DigitalTwin(9182,preset,scenario.StartMs);foreach(var input in scenario.Inputs)twin.Life.Enqueue(input);
            twin.Run(scenario.DurationMs,deltaMs);
            output.Add(new(preset,twin.Life.Decisions,twin.Life.Scheduler.CompletedPlans,twin.Life.Scheduler.CancelledPlans,
                twin.Life.Memory.Episodes.Where(x=>x.Kind=="scenario"&&x.Outcome=="completed").Select(x=>x.Subject).Distinct().Order().ToArray(),
                twin.Life.Emotions,twin.StateHash()));
        }
        return output;
    }
}

public static class TwinScenarioLibrary
{
    public static IReadOnlyList<TwinScenario> All()=>
    [
        Scenario("workday",0,12*3_600_000L,[At(100,"work_start"),At(1800,"focus","1"),At(4*3_600_000,"work_stop"),At(4*3_600_100,"interact","lunch"),At(8*3_600_000,"return")]),
        Scenario("weekend",0,12*3_600_000L,[At(100,"interact","weekend"),At(900_000,"music_start","synthetic"),At(7_200_000,"music_stop"),At(10_800_000,"interact","play")]),
        Scenario("long_absence",0,48*3_600_000L,[At(100,"hide"),At(47*3_600_000,"show"),At(47*3_600_100,"return")]),
        Scenario("night",14*3_600_000L,10*3_600_000L,[At(15*3_600_000,"quiet","true"),At(23*3_600_000,"quiet","false")]),
        Scenario("music_intensive",0,2*3_600_000L,[At(100,"music_start","synthetic"),At(3_600_000,"music_stop"),At(3_600_100,"music_start","second"),At(7_200_000,"music_stop")]),
        Scenario("frequent_interaction",0,2*3_600_000L,Enumerable.Range(0,12).Select(x=>At(x*600_000+100,"interact","synthetic-"+x)).ToArray()),
        Scenario("user_busy",0,4*3_600_000L,[At(100,"work_start"),At(1000,"quiet","true"),At(3_600_000,"focus","1"),At(4*3_600_000-1000,"quiet","false"),At(4*3_600_000-100,"work_stop")]),
        Scenario("user_resting",0,4*3_600_000L,[At(100,"quiet","true"),At(7_200_000,"quiet","false"),At(7_200_100,"interact","rested")])
    ];
    public static TwinScenario Get(string id)=>All().FirstOrDefault(x=>x.Id==id)??throw new InvalidDataException("Unknown twin scenario "+id);
    private static SimulationInput At(long milliseconds,string type,string payload="")=>new(milliseconds,type,payload);
    private static TwinScenario Scenario(string id,long start,long duration,SimulationInput[] inputs)=>new(id,start,duration,inputs);
}

public sealed class TwinStore
{
    // The existing v3 disk envelope remains below the original DEV7 reader's length cap.
    private const int LegacyFileLimit = 2_097_152;
    private const int StateLimit = 2_097_152;
    private const int PackedLimit = 2 * LifeSimulation.InputStorageBytes;
    private const int LegacyWireVersion = 3, ExtendedWireVersion = 4;
    // Compress never returns more than the original segment. JSON contains two Base64
    // values plus a fixed schema (two long values and hex digest); envelope overhead <512.
    private const int ExtendedFileLimit = 4 * ((StateLimit + 2) / 3)
        + 4 * ((PackedLimit + 2) / 3) + 512;
    private static readonly object WriteGate = new();
    private static readonly JsonSerializerOptions StateJson=new()
    {Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping};
    private sealed record Checkpoint(int Version, byte[] StateData, bool StateCompressed,
        byte[] InputData, bool InputsCompressed, bool ReplayComplete, long EventId, long Correlation, string Digest="");
    private readonly string path;
    private readonly string backupPath;
    private readonly string temporaryDirectory;
    public TwinStore(string path,string? backupPath=null,string? temporaryDirectory=null)
    {
        this.path=Path.GetFullPath(path);
        this.backupPath=Path.GetFullPath(backupPath??this.path+".bak");
        this.temporaryDirectory=Path.GetFullPath(temporaryDirectory??Path.GetDirectoryName(this.path)!);
    }
    public string Status { get; private set; }="Empty";

    public OperationResult Save(TwinDocument document)
    {
        lock(WriteGate)
        {
            string? temp=null;
            try
            {
                if(Status=="UnsupportedVersion"||IsFuture(path)||IsFuture(backupPath))
                {
                    Status="UnsupportedVersion";
                    return OperationResult.Fail("Refusing to overwrite a newer twin schema");
                }
                var validated=DigitalTwin.Restore(document,out var stateBytes);
                var pending=validated.Life.CapturePendingInputs();
                var replay=validated.Life.InputLog.ToArray();
                var (stateData,stateCompressed)=Compress(stateBytes);

                byte[] Encode(int version,int replayCount)
                {
                    var (inputData,inputsCompressed)=Compress(Pack(replay.AsSpan(0,replayCount),pending));
                    var checkpoint=new Checkpoint(version,stateData,stateCompressed,inputData,inputsCompressed,
                        validated.Life.ReplayComplete&&replayCount==replay.Length,document.EventId,document.Correlation);
                    return JsonSerializer.SerializeToUtf8Bytes(checkpoint with { Digest=StableHash.OfState(checkpoint) });
                }

                int replayCount=replay.Length;
                byte[] json=Encode(LegacyWireVersion,replayCount);
                // Keep the original v3 policy for an already-incomplete replay prefix.
                // If even its mandatory data does not fit, use the extended envelope.
                while(json.Length>LegacyFileLimit&&!validated.Life.ReplayComplete&&replayCount>0)
                {
                    replayCount/=2;
                    json=Encode(LegacyWireVersion,replayCount);
                }
                if(json.Length>LegacyFileLimit)json=Encode(ExtendedWireVersion,replay.Length);
                if(json.Length>ExtendedFileLimit)return OperationResult.Fail("Twin file exceeds checkpoint budget");

                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                Directory.CreateDirectory(Path.GetDirectoryName(backupPath)!);
                Directory.CreateDirectory(temporaryDirectory);
                temp=Path.Combine(temporaryDirectory,Path.GetFileName(path)+"."+Guid.NewGuid().ToString("N")+".tmp");
                using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    stream.Write(json);
                    stream.Flush(true);
                }
                if(File.Exists(path)&&Read(path,out _) is not null)
                    File.Replace(temp,path,backupPath);
                else
                    File.Move(temp,path,true); // Keep the last good backup after recovery.
                Status="Saved";
                return OperationResult.Ok();
            }
            catch(Exception ex) when(IsReadFailure(ex)||ex is UnauthorizedAccessException)
            { return OperationResult.Fail(ex.Message); }
            finally
            {
                if(temp is not null)
                    try { File.Delete(temp); } catch(IOException) {} catch(UnauthorizedAccessException) {}
            }
        }
    }

    public TwinDocument? Load()
    {
        if(!File.Exists(path)&&!File.Exists(backupPath)) { Status="Empty";return null; }
        var document=Read(path,out bool future);
        if(document is not null) { Status="Loaded";return document; }
        if(!future)document=Read(backupPath,out future);
        Status=future?"UnsupportedVersion":document is null?"Invalid":"Recovered";
        return document;
    }

    private static TwinDocument? Read(string candidate,out bool future)
    {
        future=false;
        try
        {
            if(!File.Exists(candidate))return null;
            using var stream=File.OpenRead(candidate);
            future=HasFutureHeader(stream);
            if(future||stream.Length>ExtendedFileLimit)return null;
            stream.Position=0;
            using var reader=new StreamReader(stream);
            using var json=JsonDocument.Parse(reader.ReadToEnd());
            int version=json.RootElement.GetProperty("Version").GetInt32();
            if(version>ExtendedWireVersion) { future=true;return null; }
            if(version<ExtendedWireVersion&&stream.Length>LegacyFileLimit)return null;
            TwinDocument? document=version switch
            {
                2=>json.RootElement.Deserialize<TwinDocument>(),
                LegacyWireVersion or ExtendedWireVersion=>Unpack(json.RootElement.Deserialize<Checkpoint>()!),
                _=>null
            };
            if(document is not null)DigitalTwin.Restore(document);
            return document;
        }
        catch(Exception ex) when(IsReadFailure(ex)||ex is UnauthorizedAccessException) { return null; }
    }

    private static bool IsFuture(string candidate)
    {
        if(!File.Exists(candidate))return false;
        using var stream=File.OpenRead(candidate);
        if(HasFutureHeader(stream))return true;
        Read(candidate,out bool future);
        return future;
    }

    private static bool HasFutureHeader(Stream stream)
    {
        Span<byte> header=stackalloc byte[128];
        int length=stream.ReadAtLeast(header,header.Length,false);
        var data=header[..length];
        if(data.StartsWith(new byte[]{0xEF,0xBB,0xBF}))data=data[3..];
        try
        {
            var reader=new Utf8JsonReader(data,isFinalBlock:false,state:default);
            return reader.Read()&&reader.TokenType==JsonTokenType.StartObject&&reader.Read()&&
                reader.TokenType==JsonTokenType.PropertyName&&reader.ValueTextEquals("Version")&&reader.Read()&&
                reader.TokenType==JsonTokenType.Number&&reader.TryGetInt32(out int version)&&version>ExtendedWireVersion;
        }
        catch(JsonException) { return false; }
    }

    private static bool IsReadFailure(Exception ex) =>
        ex is IOException or InvalidDataException or JsonException or NotSupportedException or
        ArgumentException or InvalidOperationException or KeyNotFoundException or NullReferenceException or OverflowException or FormatException;

    // Replay entries are stored once. The pending list uses references into that prefix,
    // plus inline entries for inputs absent from the log. Positions preserve multiplicity.
    private static byte[] Pack(ReadOnlySpan<SimulationInput> replay,SimulationInput[] pending)
    {
        using var buffer=new MemoryStream();
        using var writer=new BinaryWriter(buffer);
        var indices=new Dictionary<SimulationInput,int>();
        writer.Write(replay.Length);
        for(int i=0;i<replay.Length;i++)
        {
            indices.TryAdd(replay[i],i);
            WriteInput(writer,replay[i]);
        }
        writer.Write(pending.Length);
        foreach(var input in pending)
        {
            int index=indices.GetValueOrDefault(input,-1);
            writer.Write(index);
            if(index<0)WriteInput(writer,input);
        }
        return buffer.ToArray();
    }

    private static void WriteInput(BinaryWriter writer,SimulationInput input)
    {
        writer.Write(input.AtMs);
        WriteString(writer,input.Type);
        WriteString(writer,input.Payload);
    }

    private static void WriteString(BinaryWriter writer,string value)
    {
        writer.Write(value.Length);
        foreach(char character in value)writer.Write((ushort)character);
    }

    private static (byte[] Data,bool Compressed) Compress(byte[] raw)
    {
        var compressed=new byte[BrotliEncoder.GetMaxCompressedLength(raw.Length)];
        return BrotliEncoder.TryCompress(raw,compressed,out int written,quality:4,window:22)&&written<raw.Length
            ? (compressed[..written],true) : (raw,false);
    }

    internal static byte[] EncodeState(TwinStateData state)
    {
        byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(state,StateJson);
        if(bytes.Length>StateLimit)throw new InvalidDataException("Twin state exceeds checkpoint budget");
        return bytes;
    }

    private static ArraySegment<byte> Expand(byte[] data,bool compressed,int limit)
    {
        if(data is null||data.Length>limit)throw new InvalidDataException("Invalid checkpoint data size");
        if(!compressed)return new(data);
        var raw=new byte[limit];
        using var decoder=new BrotliDecoder();
        if(decoder.Decompress(data,raw,out int consumed,out int written)!=System.Buffers.OperationStatus.Done||
            consumed!=data.Length)
            throw new InvalidDataException("Invalid compressed checkpoint data");
        return new(raw,0,written);
    }

    private static TwinDocument Unpack(Checkpoint checkpoint)
    {
        if(checkpoint.Digest!=StableHash.OfState(checkpoint with { Digest="" }))
            throw new InvalidDataException("Checkpoint integrity check failed");
        var packed=Expand(checkpoint.InputData,checkpoint.InputsCompressed,PackedLimit);
        using var reader=new BinaryReader(new MemoryStream(packed.Array!,0,packed.Count,writable:false));
        var replay=new SimulationInput[ReadCount(reader,LifeSimulation.InputStorageCapacity)];
        for(int i=0;i<replay.Length;i++)replay[i]=ReadInput(reader);
        var pending=new SimulationInput[ReadCount(reader,LifeSimulation.InputStorageCapacity)];
        for(int i=0;i<pending.Length;i++)
        {
            int index=reader.ReadInt32();
            pending[i]=index==-1?ReadInput(reader):
                index>=0&&index<replay.Length?replay[index]:throw new InvalidDataException("Invalid pending input reference");
        }
        if(reader.BaseStream.Position!=packed.Count)throw new InvalidDataException("Trailing checkpoint input data");
        var state=JsonSerializer.Deserialize<TwinStateData>(Expand(checkpoint.StateData,checkpoint.StateCompressed,StateLimit).AsSpan())
            ??throw new InvalidDataException("Missing checkpoint state");
        return new(3,state,replay,pending,checkpoint.ReplayComplete,checkpoint.EventId,checkpoint.Correlation);
    }

    private static SimulationInput ReadInput(BinaryReader reader) =>
        new(reader.ReadInt64(),ReadString(reader),ReadString(reader));

    private static string ReadString(BinaryReader reader)
    {
        int length=ReadCount(reader,LifeSimulation.MaximumInputBytes/2);
        return string.Create(length,reader,static (characters,source) =>
        {
            for(int i=0;i<characters.Length;i++)characters[i]=(char)source.ReadUInt16();
        });
    }

    private static int ReadCount(BinaryReader reader,int maximum)
    {
        int count=reader.ReadInt32();
        return count>=0&&count<=maximum?count:throw new InvalidDataException("Invalid checkpoint count");
    }
}
