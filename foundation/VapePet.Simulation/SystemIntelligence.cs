namespace VapePet.Simulation;

public sealed record SyntheticSystemTelemetry(double CpuPercent,double RamMb,double GpuPercent,double FreeDiskGb,double BatteryPercent,string PowerMode,double ApplicationLoad,int BackgroundTasks);
public sealed record SystemAlert(string Key,long TimeMs,string Severity,string Recommendation);

/// <summary>Synthetic-only computer diagnostics projected into the existing ResourceGovernor and Companion activity.</summary>
public sealed class SystemIntelligence
{
    private readonly SyntheticTelemetrySource source;private readonly ResourceGovernor governor;private readonly CompanionEngine companion;
    private readonly Dictionary<string,long> lastAlert=new(StringComparer.Ordinal);private readonly Queue<SystemAlert> alerts=new();
    public SystemIntelligence(SyntheticTelemetrySource source,ResourceGovernor governor,CompanionEngine companion)
    {this.source=source;this.governor=governor;this.companion=companion;}
    public SyntheticSystemTelemetry Current { get;private set; }=new(20,256,10,100,100,"balanced",.2,0);
    public IReadOnlyList<SystemAlert> Alerts=>alerts.ToArray();
    public ResourceMode Evaluate(SyntheticSystemTelemetry value,long nowMs)
    {
        if(value.CpuPercent is<0 or>100||value.RamMb<0||value.GpuPercent is<0 or>100||value.FreeDiskGb<0||value.BatteryPercent is<0 or>100||value.BackgroundTasks<0)
            throw new InvalidDataException("Synthetic system telemetry invalid");
        Current=value;source.Value=new(value.CpuPercent,value.RamMb,value.BackgroundTasks,false,value.PowerMode=="quiet");var mode=governor.Evaluate(nowMs,true);
        companion.State.Activity=mode switch{ResourceMode.Idle=>0,ResourceMode.Economy or ResourceMode.Quiet=>1,ResourceMode.Performance=>4,_=>2};
        Alert("cpu",value.CpuPercent>=85,nowMs,"warning","Снизить интенсивность питомца и проверить synthetic CPU workload");
        Alert("ram",value.RamMb>=1024,nowMs,"warning","Использовать Economy режим существующего Resource Governor");
        Alert("disk",value.FreeDiskGb<5,nowMs,"warning","Показать рекомендацию; очистка диска запрещена");
        Alert("battery",value.BatteryPercent<20,nowMs,"warning","Рекомендовать экономный режим без изменения системных настроек");
        return mode;
    }
    private void Alert(string key,bool active,long nowMs,string severity,string recommendation)
    {
        if(!active||lastAlert.TryGetValue(key,out long previous)&&nowMs-previous<60_000)return;lastAlert[key]=nowMs;
        alerts.Enqueue(new(key,nowMs,severity,recommendation));while(alerts.Count>128)alerts.Dequeue();
    }
}
