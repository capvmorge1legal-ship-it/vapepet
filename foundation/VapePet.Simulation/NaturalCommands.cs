using System.Text.Json;
using System.Text.RegularExpressions;
using VapePet.Core;

namespace VapePet.Simulation;

public enum CommandIntent { None,TimerStart,Reminder,QuietOn,PlayYarn,Dance,Rest,ShowTask,NoteCreate,TaskCreate,WorkStart,TimerCancel,Custom,Unsafe }
public sealed record ParsedCommand(CommandIntent Intent,string SkillId,Dictionary<string,string> Parameters,
    bool RequiresClarification,string Message);
public sealed record NaturalCommandResult(CommandIntent Intent,string SkillId,bool Success,bool RequiresClarification,
    string Message,Dictionary<string,string> Output);
public sealed record CustomNaturalCommand(string SkillId,Dictionary<string,string> Parameters);

public sealed partial class NaturalCommandEngine
{
    private readonly SkillEngine skills;
    private readonly CompanionEngine companion;
    private readonly Dictionary<string,CustomNaturalCommand> custom=new(StringComparer.Ordinal);
    public NaturalCommandEngine(SkillEngine skills,CompanionEngine companion){this.skills=skills;this.companion=companion;}
    public IReadOnlyDictionary<string,CustomNaturalCommand> CustomCommands=>custom;
    public OperationResult RegisterCommand(string command,string skillId,IReadOnlyDictionary<string,string>? parameters=null)
    {
        string normalized=Normalize(command);if(normalized.Length==0||normalized.Length>200||!skills.Contains(skillId))return OperationResult.Fail("Custom command or target skill invalid");
        if(custom.ContainsKey(normalized)||Parse(normalized).Intent!=CommandIntent.None)return OperationResult.Fail("Natural command conflicts with an existing command");
        custom.Add(normalized,new(skillId,parameters is null?new(StringComparer.Ordinal):new(parameters,StringComparer.Ordinal)));return OperationResult.Ok();
    }
    public bool UnregisterCommand(string command)=>custom.Remove(Normalize(command));
    public int RemoveSkillCommands(string skillId){int removed=custom.Where(x=>x.Value.SkillId==skillId).Select(x=>x.Key).ToArray().Count(x=>custom.Remove(x));return removed;}
    public ParsedCommand Parse(string text)
    {
        if(string.IsNullOrWhiteSpace(text)||text.Length>300)return None("Команда пуста или длиннее 300 символов");
        string normalized=Normalize(text);
        if(Regex.IsMatch(normalized,"удали|удалить|файл|пароль|браузер|буфер|powershell|cmd|выключи компьютер"))
            return new(CommandIntent.Unsafe,"",[],false,"Потенциально опасное действие не распознаётся и не выполняется");
        if(custom.TryGetValue(normalized,out var customCommand))return new(CommandIntent.Custom,customCommand.SkillId,new(customCommand.Parameters,StringComparer.Ordinal),false,"");
        if(Regex.IsMatch(normalized,"покажи.*(текущую|текущий).*задач|что.*задач"))return new(CommandIntent.ShowTask,"task.current",[],false,"");
        if(Regex.IsMatch(normalized,"включи.*(тихий|тишин)|не беспоко"))return new(CommandIntent.QuietOn,"mode.set",new(){["mode"]="quiet"},false,"");
        if(Regex.IsMatch(normalized,"начни.*(рабоч|работ)|рабочий режим"))return new(CommandIntent.WorkStart,"work.start",[],false,"");
        if(Regex.IsMatch(normalized,"отмени.*таймер|останови.*таймер"))
        {
            string id=Regex.Match(normalized,"timer-[0-9]+").Value;
            if(id.Length==0){var active=companion.State.Timers;if(active.Count!=1)return None("Уточните, какой таймер отменить");id=active[0].Id;}
            return new(CommandIntent.TimerCancel,"timer.cancel",new(){["id"]=id},false,"");
        }
        if(Regex.IsMatch(normalized,"создай задачу|добавь задачу|новая задача"))
        {
            string task=Regex.Replace(text,"(?i)^.*?(?:создай|добавь)\\s+задачу\\s*:?\\s*","").Trim();
            if(task.Length<1)return new(CommandIntent.TaskCreate,"task.create",[],true,"Что нужно сделать?");
            return new(CommandIntent.TaskCreate,"task.create",new(){["text"]=task},false,"");
        }
        if(Regex.IsMatch(normalized,"создай заметку|запиши заметку"))
        {
            string note=Regex.Replace(text,"(?i)^.*?(?:создай|запиши)\\s+заметку\\s*:?\\s*","").Trim();
            if(note.Length<1)return new(CommandIntent.NoteCreate,"note.create",[],true,"Что записать в заметку?");
            return new(CommandIntent.NoteCreate,"note.create",new(){["text"]=note},false,"");
        }
        if(Regex.IsMatch(normalized,"напомни|напоминание"))
        {
            if(!TryMinutes(normalized,out int minutes))return None("Уточните, через сколько напомнить");
            return new(CommandIntent.Reminder,"timer.start",new(){["kind"]="rest_reminder",["minutes"]=minutes.ToString()},false,"");
        }
        if(Regex.IsMatch(normalized,"таймер|помодоро"))
        {
            if(!TryMinutes(normalized,out int minutes))return None("Уточните длительность таймера");
            return new(CommandIntent.TimerStart,"timer.start",new(){["kind"]="focus",["minutes"]=minutes.ToString()},false,"");
        }
        if(Regex.IsMatch(normalized,"поиграй.*(клуб|клубок)|игра с клубком"))return new(CommandIntent.PlayYarn,"scenario.start",new(){["id"]="play"},false,"");
        if(Regex.IsMatch(normalized,"потанцуй|танцуй|станцуй"))return new(CommandIntent.Dance,"scenario.start",new(){["id"]="music"},false,"");
        if(Regex.IsMatch(normalized,"отдохни|поспи|перерыв"))return new(CommandIntent.Rest,"scenario.start",new(){["id"]="rest"},false,"");
        return None("Не удалось однозначно распознать команду; уточните действие");
    }
    public NaturalCommandResult Execute(string text,IReadOnlyDictionary<string,string>? grants=null)
    {
        var parsed=Parse(text);if(parsed.RequiresClarification||parsed.Intent is CommandIntent.None or CommandIntent.Unsafe)
            return new(parsed.Intent,"",false,parsed.RequiresClarification,parsed.Message,new());
        var parameters=parsed.Parameters.ToDictionary(x=>x.Key,x=>ToJson(x.Key,x.Value));
        var result=skills.Invoke(parsed.SkillId,parameters,grants:grants);
        return new(parsed.Intent,parsed.SkillId,result.Success,false,result.Error??"Команда выполнена через Skill Engine",result.Output);
    }
    public static string Normalize(string text)=>Regex.Replace(text.ToLowerInvariant().Replace('ё','е'),"\\s+"," ").Trim();
    private static bool TryMinutes(string text,out int minutes)
    {
        var match=Regex.Match(text,"(?<unit>минут(?:ы|у)?|час(?:а|ов)?|секунд(?:ы|у)?)");
        if(!match.Success){minutes=0;return false;}string prefix=text[..match.Index];var numberMatch=Regex.Match(prefix,"(?<word>[а-я0-9]+)\\s*$");
        string number=numberMatch.Success?numberMatch.Groups["word"].Value:"";int value;
        if(number.Length==0||number is "на" or "через" or "за")value=1;else if(!int.TryParse(number,out value)&&!Words.TryGetValue(number,out value)){minutes=0;return false;}
        string unit=match.Groups["unit"].Value;
        if(unit.StartsWith("час"))value=checked(value*60);else if(unit.StartsWith("секунд"))value=Math.Max(1,(value+59)/60);
        if(value<1||value>240){minutes=0;return false;}minutes=value;return true;
    }
    private static JsonElement ToJson(string key,string value)=>key is "minutes" or "level"?JsonSerializer.SerializeToElement(int.Parse(value)):JsonSerializer.SerializeToElement(value);
    private static ParsedCommand None(string message)=>new(CommandIntent.None,"",[],true,message);
    private static readonly Dictionary<string,int> Words=new(StringComparer.Ordinal)
    {["одну"]=1,["один"]=1,["одна"]=1,["две"]=2,["два"]=2,["три"]=3,["четыре"]=4,["пять"]=5,["шесть"]=6,
        ["семь"]=7,["восемь"]=8,["девять"]=9,["десять"]=10,["пятнадцать"]=15,["двадцать"]=20,["тридцать"]=30,
        ["сорок"]=40,["пятьдесят"]=50,["шестьдесят"]=60};
}
