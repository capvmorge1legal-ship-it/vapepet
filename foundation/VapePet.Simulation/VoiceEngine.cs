using System.Text;
using VapePet.Core;

namespace VapePet.Simulation;

public sealed record SyntheticAudioClip(string Id,byte[] WavData,int SampleRate=8000,int Channels=1);
public sealed record SpeechWordTiming(string Word,int StartMs,int EndMs);
public sealed record VisemeTiming(string Viseme,int StartMs,int EndMs,float Openness);
public sealed record SpeechTranscript(string ClipId,string Text,string Language,float Confidence,IReadOnlyList<SpeechWordTiming> Words,bool Synthetic=true);
public sealed record VoiceSettings(string VoiceId="synthetic-cat",float Rate=1,float Volume=.8f)
{
    public OperationResult Validate()=>string.IsNullOrWhiteSpace(VoiceId)||VoiceId.Length>80||!float.IsFinite(Rate)||Rate is<.5f or>2f||
        !float.IsFinite(Volume)||Volume<0||Volume>1?OperationResult.Fail("Invalid voice settings"):OperationResult.Ok();
}
public sealed record SyntheticSpeech(string Id,string Text,byte[] WavData,IReadOnlyList<SpeechWordTiming> Words,IReadOnlyList<VisemeTiming> Visemes,VoiceSettings Settings);
public sealed record LipSyncFrame(int TimeMs,string Viseme,float Openness,float MouthAngle,bool Synthetic=true);
public interface ISpeechToText { Task<SpeechTranscript> TranscribeAsync(SyntheticAudioClip clip,CancellationToken cancellationToken); }
public interface ITextToSpeech { Task<SyntheticSpeech> SynthesizeAsync(string text,VoiceSettings settings,CancellationToken cancellationToken); }

public sealed class FakeSpeechToText : ISpeechToText
{
    private readonly Dictionary<string,string> transcripts=new(StringComparer.Ordinal);
    public int Calls { get;private set; }
    public OperationResult Register(string clipId,string transcript)
    {
        if(string.IsNullOrWhiteSpace(clipId)||clipId.Length>100||string.IsNullOrWhiteSpace(transcript)||transcript.Length>6000)return OperationResult.Fail("Invalid synthetic transcript");
        transcripts[clipId]=transcript;return OperationResult.Ok();
    }
    public Task<SpeechTranscript> TranscribeAsync(SyntheticAudioClip clip,CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();Calls++;
        if(!transcripts.TryGetValue(clip.Id,out string? text))throw new InvalidDataException("No synthetic transcript registered");
        return Task.FromResult(new SpeechTranscript(clip.Id,text,"ru",1,VoiceTiming.Words(text)));
    }
}
public sealed class FakeTextToSpeech : ITextToSpeech
{
    public int Calls { get;private set; }
    public Task<SyntheticSpeech> SynthesizeAsync(string text,VoiceSettings settings,CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();var validation=settings.Validate();if(!validation.Success)throw new InvalidDataException(validation.Error);
        if(string.IsNullOrWhiteSpace(text)||text.Length>16000)throw new InvalidDataException("Synthetic speech text invalid");Calls++;
        var words=VoiceTiming.Words(text,settings.Rate);var visemes=VoiceTiming.Visemes(words);
        return Task.FromResult(new SyntheticSpeech("speech-"+StableHash.OfText(text)[..16],text,WavSynth.Create(text,settings.Rate),words,visemes,settings));
    }
}
public sealed class VoiceEngine : IDisposable
{
    private readonly ISpeechToText stt;
    private readonly ITextToSpeech tts;
    private readonly CancellationTokenSource lifetime=new();
    public VoiceSettings Settings { get;private set; }=new();
    public string State { get;private set; }="Idle";
    public int ActiveOperations { get;private set; }
    public SyntheticSpeech? LastSpeech { get;private set; }
    public VoiceEngine(ISpeechToText? stt=null,ITextToSpeech? tts=null){this.stt=stt??new FakeSpeechToText();this.tts=tts??new FakeTextToSpeech();}
    public OperationResult Configure(VoiceSettings settings){var result=settings.Validate();if(result.Success)Settings=settings;return result;}
    public OperationResult BeginPushToTalk()
    {
        if(State!="Idle")return OperationResult.Fail("Synthetic push-to-talk is busy");State="AwaitingSyntheticAudio";return OperationResult.Ok();
    }
    public async Task<SpeechTranscript> SubmitSyntheticAudio(SyntheticAudioClip clip,CancellationToken cancellationToken=default)
    {
        if(State!="AwaitingSyntheticAudio")throw new InvalidDataException("Push-to-talk was not started");ValidateClip(clip);ActiveOperations++;
        try{State="SyntheticTranscribing";var result=await stt.TranscribeAsync(clip,cancellationToken).ConfigureAwait(false);State="Idle";return result;}
        finally{ActiveOperations--;if(State!="Idle")State="Idle";}
    }
    public async Task<SyntheticSpeech> PrepareSpeech(string text,CancellationToken cancellationToken=default)
    {
        if(State is not("Idle" or"SyntheticAudioReady"))throw new InvalidDataException("Voice engine is busy");ActiveOperations++;
        try{State="PreparingSyntheticSpeech";LastSpeech=await tts.SynthesizeAsync(text,Settings,cancellationToken).ConfigureAwait(false);State="SyntheticAudioReady";return LastSpeech;}
        finally{ActiveOperations--;}
    }
    public OperationResult InterruptPlayback(){LastSpeech=null;State="Idle";return OperationResult.Ok();}
    public void Dispose(){lifetime.Cancel();InterruptPlayback();}
    private static void ValidateClip(SyntheticAudioClip clip)
    {
        if(string.IsNullOrWhiteSpace(clip.Id)||clip.WavData.Length<44||clip.WavData.Length>1_048_576||clip.SampleRate<8000||clip.SampleRate>48000||clip.Channels<1||clip.Channels>2)
            throw new InvalidDataException("Synthetic audio limits invalid");
        if(Encoding.ASCII.GetString(clip.WavData,0,4)!="RIFF"||Encoding.ASCII.GetString(clip.WavData,8,4)!="WAVE")throw new InvalidDataException("Synthetic WAV signature required");
    }
}
public sealed class LipSyncEngine
{
    public LipSyncFrame Apply(CharacterRig rig,SyntheticSpeech speech,int timeMs)
    {
        if(timeMs<0)throw new ArgumentOutOfRangeException(nameof(timeMs));
        var item=speech.Visemes.LastOrDefault(x=>timeMs>=x.StartMs&&timeMs<x.EndMs);
        float openness=item is null?0:Math.Clamp(item.Openness,0,1);float angle=openness*20;rig.SetLocalAngle(RigBones.Mouth,angle);
        return new(timeMs,item?.Viseme??"closed",openness,angle);
    }
    public IReadOnlyList<LipSyncFrame> Sequence(CharacterRig rig,SyntheticSpeech speech,int intervalMs=40)
    {
        if(intervalMs<10||intervalMs>1000)throw new ArgumentOutOfRangeException(nameof(intervalMs));int duration=speech.Words.Count==0?0:speech.Words[^1].EndMs;
        var frames=new List<LipSyncFrame>();for(int time=0;time<=duration+intervalMs;time+=intervalMs)frames.Add(Apply(rig,speech,time));return frames;
    }
}
public static class VoiceTiming
{
    public static IReadOnlyList<SpeechWordTiming> Words(string text,float rate=1)
    {
        var output=new List<SpeechWordTiming>();int start=0;
        foreach(string word in text.Split(' ',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Take(256))
        {int duration=Math.Clamp((int)((180+word.Length*35)/rate),120,2000);output.Add(new(word,start,start+duration));start+=duration+Math.Clamp((int)(60/rate),30,200);}
        return output;
    }
    public static IReadOnlyList<VisemeTiming> Visemes(IReadOnlyList<SpeechWordTiming> words)
    {
        string[] names=["a","e","i","o","u","m"];var result=new List<VisemeTiming>();
        for(int i=0;i<words.Count;i++)result.Add(new(names[i%names.Length],words[i].StartMs,words[i].EndMs,.35f+(i%4)*.15f));return result;
    }
}
public static class WavSynth
{
    public static byte[] Create(string text,float rate=1)
    {
        const int sampleRate=8000;int samples=Math.Clamp((int)(text.Length*45*sampleRate/1000/rate),800,32000);var data=new byte[44+samples*2];
        void Ascii(int offset,string value)=>Encoding.ASCII.GetBytes(value).CopyTo(data,offset);void Int(int offset,int value)=>BitConverter.GetBytes(value).CopyTo(data,offset);
        Ascii(0,"RIFF");Int(4,data.Length-8);Ascii(8,"WAVE");Ascii(12,"fmt ");Int(16,16);BitConverter.GetBytes((short)1).CopyTo(data,20);BitConverter.GetBytes((short)1).CopyTo(data,22);
        Int(24,sampleRate);Int(28,sampleRate*2);BitConverter.GetBytes((short)2).CopyTo(data,32);BitConverter.GetBytes((short)16).CopyTo(data,34);Ascii(36,"data");Int(40,samples*2);
        for(int i=0;i<samples;i++)
        {double envelope=Math.Sin(Math.PI*i/samples);short sample=(short)(Math.Sin(2*Math.PI*(180+text.Length%120)*i/sampleRate)*envelope*5000);BitConverter.GetBytes(sample).CopyTo(data,44+i*2);}
        return data;
    }
}
