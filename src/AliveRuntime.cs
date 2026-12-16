extern alias Foundation;
using FCore = Foundation::VapePet.Core;
using FSim = Foundation::VapePet.Simulation;
using FIntel = Foundation::VapePet.Intelligence;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Forms;
using VapePetApp.Alive;

partial class VapePet
{
    AliveBrain aliveBrain;
    AliveMemory aliveMemory;
    readonly AnimationScheduler animationScheduler = new(4187);
    AliveAction? aliveVisualAction;
    long aliveVisualRunId;
    int aliveRevision = -1, aliveNextDecisionTick, aliveNextSaveTick;
    AliveSignal aliveFeedback;
    bool aliveFault;
    float aliveExpression;
    float aliveMoodBlend;
    long aliveCpuSampleAt;
    TimeSpan aliveCpuSample;
    float aliveCpuPercent = -1;

    bool AliveEnabled => (alphaSession != null || petOptions.AliveEnabled) && !aliveFault;
    AliveVisual AliveOverlay => alphaSession != null && petOptions.AliveEmotions
        ? new(aliveMoodBlend,aliveExpression,AlphaEmotion(alphaSession.Life.Emotions)) : AliveEnabled && petOptions.AliveEmotions && aliveBrain != null
        ? new(aliveMoodBlend, aliveExpression, aliveBrain.Emotion) : default;
    AnimationPose AnimationRenderPose => animationScheduler.Render(motionAlpha);

    readonly record struct AliveVisual(float Blend, float Smile, AliveEmotion Emotion);

    internal sealed record AliveMonitorSnapshot(bool Enabled, bool RuntimeError,
        float Energy, float Joy, float Curiosity, float Calm,
        string Personality, string Mode, string Action, string Reason, string Memory,
        long Completed, long Feedback, long RssBytes, float CpuPercent, float Bpm, float TempoConfidence, int CaptureErrors,
        string Animation, string Phase, int RemainingTicks, long AnimationStarted, long AnimationCompleted,
        long AnimationCancelled, long AnimationSkipped, string LastCancelReason, long ManualCompleted,
        long MusicCycles, string MusicProfile, string[] AnimationHistory, string Habits)
    {
        public string Plan { get; init; }
        public string SchedulerState { get; init; }
        public string DirectorState { get; init; }
        public string[] Errors { get; init; }
        public string[] AnimationEvidence { get; init; }
        public string[] InteractionHistory { get; init; }
        public string LastDecision { get; init; }
    }

    internal static float CpuPercent(long elapsedMs,TimeSpan cpu,int processors) => elapsedMs>0 && processors>0
        ? (float)Math.Clamp(cpu.TotalMilliseconds*100/(elapsedMs*(double)processors),0,100) : -1;

    AliveMonitorSnapshot CaptureAliveMonitor()
    {
        using Process process = Process.GetCurrentProcess();
        long now = Environment.TickCount64;
        TimeSpan cpu = process.TotalProcessorTime;
        if (aliveCpuSampleAt > 0 && now > aliveCpuSampleAt)
            aliveCpuPercent = CpuPercent(now-aliveCpuSampleAt,cpu-aliveCpuSample,Environment.ProcessorCount);
        aliveCpuSampleAt = now; aliveCpuSample = cpu;
        if (alphaSession != null)
            return AlphaMonitor(alphaSession,process.WorkingSet64,aliveCpuPercent,aliveFault);
        AliveBrain brain = aliveBrain;
        float[] preferences = brain?.CaptureMemory().Preferences ?? Array.Empty<float>();
        string Habit(bool maximum)
        {
            if (preferences.Length < 6) return "недоступно";
            int index = 0;
            for (int i = 1; i < preferences.Length; i++)
                if (maximum ? preferences[i] > preferences[index] : preferences[i] < preferences[index]) index = i;
            float value = preferences[index];
            return AliveActionText(((AliveAction)index).ToString()) + " " + value.ToString("+0.000;-0.000;0") +
                (petOptions.AliveLearning ? " · память" : " · обучение выключено");
        }
        AnimationScheduler.OriginStatistics autonomous = animationScheduler.Stats(AnimationOrigin.Autonomous);
        string[] recent = animationScheduler.History(AnimationOrigin.Autonomous).Reverse().Take(8)
            .Select(item => item.Kind + " · " + (AnimationCatalog.Find(item.Id)?.Title ?? item.Id) +
                (item.Kind == "Cancelled" ? " · " + item.Reason : "")).ToArray();
        return new AliveMonitorSnapshot(AliveEnabled, aliveFault,
            brain?.Emotion.Energy ?? 0, brain?.Emotion.Joy ?? 0,
            brain?.Emotion.Curiosity ?? 0, brain?.Emotion.Calm ?? 0,
            ValidAlivePersonality().ToString(), ValidAliveMode().ToString(),
            brain?.State.Action.ToString() ?? "Не инициализировано",
            brain?.State.Reason ?? (AliveEnabled ? "Ожидание первого решения" : "Движок ALIVE отключён"),
            !petOptions.AlivePersistence ? "Off" : aliveMemory?.Status ?? "Inactive",
            brain?.Completed ?? 0, brain?.Feedback ?? 0, process.WorkingSet64, aliveCpuPercent,
            musicAnalysis.Bpm, musicAnalysis.TempoConfidence, musicAudio.CaptureErrors,
            animationScheduler.CurrentTitle, animationScheduler.Phase.ToString(), animationScheduler.RemainingTicks,
            autonomous.Started, autonomous.Completed, autonomous.Cancelled,
            autonomous.Skipped, autonomous.LastCancelReason, animationScheduler.ManualCompleted,
            animationScheduler.MusicCycles, MusicStyleName(MusicStyle), recent,
            "Больше: " + Habit(true) + " · меньше: " + Habit(false));
    }

    AlphaSession alphaSession;
    long alphaMotionRun;

    static AliveEmotion AlphaEmotion(FIntel.EmotionVector value) =>
        new(value.Energy,value.Joy,value.Curiosity,value.Calm);

    internal static AliveMonitorSnapshot AlphaMonitor(AlphaSession session,long ram,float cpu,bool fault=false)
    {
        var life=session.Life;
        var brain=life.Brain.LastDecision;
        var scheduler=life.Scheduler;
        var director=session.Director.Snapshot();
        var renderer=session.Renderer;
        var emotion=life.Emotions;
        string[] errors=life.Bus.Snapshot().Errors.Concat(director.Diagnostics)
            .Append(session.StorageError).Where(message=>!string.IsNullOrEmpty(message)).TakeLast(7).ToArray();
        return new AliveMonitorSnapshot(!fault,fault||errors.Length>0,emotion.Energy,emotion.Joy,emotion.Curiosity,emotion.Calm,
            life.Personality.Preset.ToString(),session.Director.ShadowMode ? "Shadow" : life.Companion.State.QuietMode ? "DoNotDisturb" :
                session.Autonomy ? "Autonomous" : "Manual",
            scheduler.CurrentStep?.AnimationId??"Ожидание",
            scheduler.Current != null && scheduler.Source != FCore.EventSource.Autonomous
                ? scheduler.Source.ToString() : brain==null ? "Waiting for decision" : string.Join(", ",brain.Reasons),
            session.CheckpointStatus,scheduler.CompletedPlans,life.Memory.Relationship.Positive+life.Memory.Relationship.Negative,
            ram,cpu,0,0,errors.Length,session.Director.Current?.AnimationId??"Idle",
            session.Director.Current?.State.ToString()??"Idle",renderer.RemainingTicks,
            director.Started,director.Completed,director.Cancelled,director.Rejected,
            scheduler.LastReason??"",renderer.ManualCompleted,0,"Off",
            renderer.History().Reverse().Take(8).Select(e => $"{e.Kind} · {e.Id} · {e.Origin}").ToArray(),
            string.Join(", ",life.Memory.Habits.OrderByDescending(h=>h.Count).Take(4).Select(h=>$"{h.Situation}: {h.Count}")))
        {
            Plan=scheduler.Current?.Id,
            SchedulerState=scheduler.Current==null ? "Idle" : scheduler.ActiveRunId==0 ? "Awaiting execution" : "In progress / "+scheduler.ActiveRunId,
            DirectorState=session.Director.Current?.State.ToString()??"Idle",
            Errors=errors,
            LastDecision=brain?.ActionId,
            AnimationEvidence=life.Bus.Snapshot().Journal.Where(e=>e.Kind==FCore.EventKind.AnimationCompleted)
                .TakeLast(8).Select(e=>e.Payload).ToArray(),
            InteractionHistory=life.Memory.Episodes.TakeLast(12).Reverse()
                .Select(e=>$"{e.Kind} · {e.Subject} · {e.Outcome}").ToArray()
        };
    }

    internal sealed class AlphaSession : IDisposable
    {
        readonly FSim.TwinStore store;
        readonly FSim.SafeCommandRouter router;
        readonly FSim.NaturalCommandEngine commands;
        bool disposed;
        public FSim.DigitalTwin Twin { get; }
        public FSim.LifeSimulation Life => Twin.Life;
        public FSim.LiveExecutionBridge Director { get; }
        public Rc1ExecutionHost Host { get; }
        public AnimationScheduler Renderer { get; }
        public string CheckpointStatus => store.Status;
        public string StorageError { get; private set; }

        public AlphaSession(FSim.TwinStore store,AnimationScheduler renderer,Func<AnimationContext> context,
            FIntel.PersonalityPreset preset,bool shadow=false)
        {
            this.store=store;
            Renderer=renderer;
            Host=new(renderer,context);
            Director=new(Host,Host.Verify){ShadowMode=shadow};
            var document=store.Load();
            if (document==null && store.Status!="Empty")
                throw new InvalidDataException("Alpha checkpoint: "+store.Status);
            Twin=document==null ? new FSim.DigitalTwin(7319,preset,director:Director) : FSim.DigitalTwin.Restore(document,Director);
            router=new(Life);
            commands=new(Life.Skills,Life.Companion);
        }
        public bool Autonomy { get; private set; }=true;

        public void ConfigureAutonomy(bool enabled,int frequency,int independence)
        {
            Autonomy=enabled;
            Life.ConfigureAutonomy(enabled,frequency switch {0=>200,2=>50,_=>100},
                independence switch {0=>30_000,1=>10_000,_=>0});
        }

        public FCore.OperationResult Local(string action,string value = "")
        {
            try
            {
                return action switch
                {
                    "note"=>Invoke("note.create","text",value),
                    "task"=>AddTask(value),
                    "complete"=>new FSim.TaskIntelligence(Life.Companion).SetStatus(value,"completed",Life.Clock.NowMs),
                    "timer"=>int.TryParse(value,out int minutes) && minutes is >=1 and <=240
                        ? Invoke("timer.start","minutes",minutes,"kind","personal")
                        : FCore.OperationResult.Fail("Введите от 1 до 240 минут"),
                    "cancel-timer"=>Life.Companion.CancelTimer(value),
                    "focus"=>SetQuiet(value=="on"),
                    "activity"=>int.TryParse(value,out int activity) && activity is >=0 and <=4
                        ? Invoke("activity.set","level",activity) : FCore.OperationResult.Fail("Недопустимый уровень"),
                    "personality"=>SetPersonality(value),
                    "scenario"=>Invoke("scenario.start","id",value),
                    _=>FCore.OperationResult.Fail("Неизвестная локальная команда")
                };
            }
            catch(InvalidDataException ex){return FCore.OperationResult.Fail(ex.Message);}
        }

        FCore.OperationResult Invoke(string id,string name,object value,string extra=null,object extraValue=null)
        {
            var skill=Life.Skills.Catalog.First(item=>item.Id==id);
            var args=new Dictionary<string,JsonElement>{{name,JsonSerializer.SerializeToElement(value)}};
            if(extra!=null)args[extra]=JsonSerializer.SerializeToElement(extraValue);
            var grants=skill.Capabilities.ToDictionary(item=>item,
                item=>Life.Capabilities.Grant(item,Life.Clock.NowMs).GrantId,StringComparer.Ordinal);
            var result=router.ExecuteSkill(id,args,grants,Life.Clock.NowMs);
            return result.Success ? FCore.OperationResult.Ok() : FCore.OperationResult.Fail(result.Message);
        }

        FCore.OperationResult SetPersonality(string value)
        {
            if(!Enum.TryParse<FIntel.PersonalityPreset>(value,out var preset)||!Enum.IsDefined(preset))
                return FCore.OperationResult.Fail("Неизвестный характер");
            Life.Personality.Set(preset);
            return FCore.OperationResult.Ok();
        }

        FCore.OperationResult AddTask(string text)
        {
            new FSim.TaskIntelligence(Life.Companion).Add(new(){Text=text},Life.Clock.NowMs);
            return FCore.OperationResult.Ok();
        }

        FCore.OperationResult SetQuiet(bool value)
        {
            Life.Companion.SetQuiet(value,Life.Clock.NowMs);
            if(value)Stop("Focus mode");
            return FCore.OperationResult.Ok();
        }

        public static string Transform(string operation,string input)
        {
            var toolkit=new FSim.TextToolkit();
            return toolkit.Apply(toolkit.Preview(operation,input).Id).After;
        }

        public string CompanionOverview()
        {
            var state=Life.Companion.State;
            int completed=state.Tasks.Count(task=>task.Completed);
            return $"Задачи открыты: {state.Tasks.Count-completed} · завершены: {completed}\r\n" +
                $"Заметки: {state.Notes.Count(note=>!note.Deleted)} · активные таймеры: {state.Timers.Count}";
        }

        public void Step() => Life.Step(Rc1ExecutionHost.TickMs);
        public void Input(string name,string payload="") => Life.Enqueue(new(Life.Clock.NowMs,name,payload));
        public FSim.InteractionCommandResult Command(string text)
        {
            var parsed=commands.Parse(text);
            var skill=Life.Skills.Catalog.FirstOrDefault(skill=>skill.Id==parsed.SkillId);
            var grants=skill?.Capabilities.ToDictionary(capability=>capability,
                capability=>Life.Capabilities.Grant(capability,Life.Clock.NowMs).GrantId,StringComparer.Ordinal);
            return router.ExecuteNatural(text,grants,Life.Clock.NowMs);
        }
        public bool Preview(string id)
        {
            if (AnimationCatalog.Find(id)==null || Director.ShadowMode) return false;
            var step=new FIntel.PlanStep("present",id,1500,80,true,0,[],
                FIntel.CompletionCriteria.PresentedFrames,[],new Dictionary<string,string>());
            return Life.Scheduler.Start(new("manual_preview",FIntel.GoalKind.Groom,[step]),
                FCore.EventSource.Manual,Life.Clock.NowMs).Success;
        }
        public void Stop(string reason) => Life.RecoverToIdle(reason);
        public void Save()
        {
            var result=store.Save(Twin.CreateDocument());
            StorageError=result.Success ? null : result.Error;
        }
        public void Dispose()
        {
            if (disposed) return;
            disposed=true;
            Stop("Alpha shutdown");
            Host.Disconnect();
            Save();
        }
    }

    // RC1 owns presentation only. The Foundation bridge owns execution and accepts
    // phase evidence exclusively from frames acknowledged by this adapter.
    internal sealed class Rc1ExecutionHost(AnimationScheduler renderer,Func<AnimationContext> context) : FSim.IExecutionHost
    {
        internal const int TickMs=33;
        readonly List<FSim.HostMessage> messages=[];
        FSim.HostMessage[] lastPoll=[];
        FCore.ExecutionRequest request;
        long operation, nextMessage, rendererRun, sampleTime;
        int lastAge=-1, frames;
        FCore.ExecutionState phase=FCore.ExecutionState.Idle;
        public bool Connected { get; private set; }=true;
        public FSim.ExecutionHostKind Kind => FSim.ExecutionHostKind.Real;
        public int SubmitCount { get; private set; }
        public int CancelCount { get; private set; }
        public int PollCount { get; private set; }
        FCore.ExecutionEvidence evidence;

        public FSim.HostSubmission Submit(FCore.ExecutionRequest value,long time)
        {
            SubmitCount++;
            string id=value.AnimationId switch { "stalk"=>"curious", "binoculars"=>"look_around", _=>value.AnimationId };
            var definition=AnimationCatalog.Find(id);
            if (!Connected || request!=null || definition==null) return new(0,false,"RC1 clip unavailable or busy");
            var origin=value.Source==FCore.EventSource.Autonomous && definition.Category!=AnimationCategory.Music
                ? AnimationOrigin.Autonomous : AnimationOrigin.Manual;
            if (!renderer.StartAlpha(id,context(),origin,(value.DurationMs+TickMs-1)/TickMs))
                return new(0,false,"RC1 rejected clip");
            request=value;
            messages.Clear();
            rendererRun=renderer.RunId;
            sampleTime=time;
            lastAge=-1;
            frames=0;
            phase=FCore.ExecutionState.Idle;
            return new(++operation,true);
        }

        public FCore.OperationResult Cancel(long op,long run,long time)
        {
            CancelCount++;
            if (op!=operation || request?.RunId!=run) return FCore.OperationResult.Fail("Stale RC1 cancellation");
            renderer.Cancel("Director cancelled run",countImmediately:true);
            request=null;
            messages.Clear();
            return FCore.OperationResult.Ok();
        }

        public void Presented(AnimationRenderSample sample,FCore.ExecutionEvidence provenance)
        {
            if (request==null || sample.RunId!=rendererRun || sample.Age<=lastAge ||
                sample.Phase!=renderer.Phase || sample.Age!=renderer.Sample(1).Age || sample.Age==0) return;
            var state=sample.Phase switch
            {
                AnimationPhase.Prepare=>FCore.ExecutionState.Prepare,
                AnimationPhase.Perform=>FCore.ExecutionState.Perform,
                AnimationPhase.Finish=>FCore.ExecutionState.Finish,
                _=>FCore.ExecutionState.Recovery
            };
            if (lastAge>=0 && evidence!=provenance) return;
            evidence=provenance;
            lastAge=sample.Age;
            renderer.AcknowledgePresented(sample);
            if (state!=phase && state!=FCore.ExecutionState.Recovery)
            {
                phase=state;
                Add(FSim.HostMessageKind.PhaseConfirmed,state);
            }
            if (state==FCore.ExecutionState.Perform) Add(FSim.HostMessageKind.FramePresented,state,++frames);
        }

        public System.Collections.Generic.IReadOnlyList<FSim.HostMessage> Tick(long time,bool visible)
        {
            PollCount++;
            sampleTime=time;
            if (request!=null)
            {
                if (!visible) renderer.Cancel("Presentation unavailable",countImmediately:true);
                else renderer.Tick(context());
                if (!renderer.Active)
                {
                    bool completed=renderer.LastOutcome==AnimationOutcome.Completed;
                    Add(completed ? FSim.HostMessageKind.Completed : FSim.HostMessageKind.Cancelled,FCore.ExecutionState.Recovery);
                    request=null;
                }
            }
            lastPoll=messages.ToArray();
            messages.Clear();
            return lastPoll;
        }

        void Add(FSim.HostMessageKind kind,FCore.ExecutionState state,int frame=0) =>
            messages.Add(new(++nextMessage,operation,request.RunId,request.CorrelationId,kind,request.AnimationId,
                sampleTime,frame,state,evidence));

        public bool Verify(FSim.HostMessage message) =>
            message.Evidence==FCore.ExecutionEvidence.Live && lastPoll.Any(item=>ReferenceEquals(item,message));

        public void Disconnect()
        {
            Connected=false;
            if (request!=null) Cancel(operation,request.RunId,sampleTime);
            lastPoll=[];
        }
    }

    static string MusicStyleName(int style) => style switch
    {
        1 => "Chill / Lo-fi", 2 => "Hip-hop / Rap", 3 => "Rock / Metal", 4 => "Electronic / Phonk",
        5 => "Pop / Dance", 6 => "Jazz / Soul", 7 => "Ambient", _ => "Neutral"
    };

    void RateAlive(AliveSignal signal)
    {
        if (alphaSession != null)
        {
            if (signal is AliveSignal.Positive or AliveSignal.Negative)
                alphaSession.Input(signal == AliveSignal.Positive ? "feedback_positive" : "feedback_negative");
            return;
        }
        if (AliveEnabled) aliveFeedback = signal;
    }

    AliveWorld AliveSituation(bool sampleIdle)
    {
        return new(Now.Hour, sampleIdle ? Math.Max(0, IdleMs() / 1000) : 0, typingT > 0 && typingLong > 20,
            MusicPlaying || MusicVisible, fsHidden, dragging, MenuOpen || settingsWin?.Visible == true || !Enabled,
            !LifeFree || me.Hidden || me.Sitting || me.Lying ||
            activePetEvent != null || petPoseTime > 0 || coffeeT > 0 || yawnT > 0);
    }

    AnimationContext AliveAnimationContext() => new(ValidAlivePersonality(), ValidAliveMode(),
        alphaSession != null ? AlphaEmotion(alphaSession.Life.Emotions) : aliveBrain?.Emotion ?? new AliveEmotion(.8f, .52f, .54f, .65f),
        alphaSession?.Life.Companion.State.Activity ?? petOptions.AnimationActivity,
        typingT > 0 && typingLong > 20, Now.Hour >= 23 || Now.Hour < 6, musicPhase, musicAccent,
        Walking: me.Walking && !me.Jumping && !me.Stiff && !me.Sitting && !me.Swimming, GaitTick: tick);

    void EnsureAliveBrain()
    {
        if (aliveBrain != null) return;
        var brain = new AliveBrain(Environment.TickCount);
        if (petOptions.AlivePersistence)
        {
            aliveMemory = new AliveMemory(Rc2Profile.DataPath("VapePet_alive_memory.json"));
            if (aliveMemory.Load() is AliveMemoryData data) brain.Restore(data);
        }
        aliveNextDecisionTick = tick;
        aliveNextSaveTick = tick + 30 * 120;
        aliveBrain = brain;
    }

    // One existing logic tick drives autonomous, manual, interaction and music animation.
    void TickAlive()
    {
        if (alphaSession != null)
        {
            if (aliveFault) return;
            try
            {
                bool hidden = fsHidden || me.Hidden || !Visible;
                if (hidden != alphaSession.Life.Hidden) alphaSession.Input(hidden ? "hide" : "show");
                alphaSession.Step();
                aliveMoodBlend = .9f;
                aliveExpression = alphaSession.Life.Emotions.Joy;
                long run = animationScheduler.RunId;
                if (run != alphaMotionRun)
                {
                    alphaMotionRun = run;
                    me.Walking = false;
                    if (animationScheduler.CurrentId == "walk")
                    {
                        me.Speed = .95f + alphaSession.Life.Emotions.Energy * .7f;
                        float lower = U(15), upper = Math.Max(lower,Width-lower);
                        Go(me,Math.Clamp(me.X+(me.X < (lower+upper)*.5f ? U(48) : -U(48)),lower,upper));
                    }
                }
                if (tick % 900 == 0 && alphaSession.Life.Scheduler.Current == null) SaveAlive();
            }
            catch (Exception ex)
            {
                aliveFault = true;
                alphaSession.Stop("Runtime fault");
                GuardLog("Alpha runtime",ex);
            }
            return;
        }
        if (!AliveEnabled) return;
        try
        {
            EnsureAliveBrain();
            AliveWorld world = AliveSituation(false);
            AlivePriority priority = world.Priority;
            bool due = tick >= aliveNextDecisionTick;
            AliveMode selectedMode = ValidAliveMode();
            bool quiet = selectedMode is AliveMode.Manual or AliveMode.DoNotDisturb;
            if (fsHidden || me.Hidden || !Visible)
            {
                animationScheduler.Cancel("Кот скрыт", countImmediately: true);
                ClearAlivePhysical();
                aliveBrain.Interrupt(fsHidden || !Visible ? AlivePriority.System : AlivePriority.Scene, world.Context, "Кот скрыт");
                animationScheduler.Tick(AliveAnimationContext());
                return;
            }

            if (priority != AlivePriority.Autonomous || quiet)
                ClearAliveMotion(includeMusic: priority != AlivePriority.Music || quiet);
            if ((MusicPlaying || MusicVisible) && animationScheduler.UserOwned)
                animationScheduler.Cancel("Запущена музыка");
            if (priority == AlivePriority.Music && !quiet && MusicPlaying && MusicSceneClear)
            {
                string dance = AnimationCatalog.MusicId(MusicStyle);
                if (!animationScheduler.Active || animationScheduler.Origin != AnimationOrigin.Music ||
                    animationScheduler.CurrentId != dance)
                    animationScheduler.Start(dance, AliveAnimationContext(), AnimationOrigin.Music);
            }
            else if (animationScheduler.Active && animationScheduler.Origin == AnimationOrigin.Music)
                animationScheduler.Cancel("Музыка остановлена или сцена занята");
            animationScheduler.Tick(AliveAnimationContext());

            AnimationCompletion? completion = animationScheduler.PendingCompletion;
            AliveAction? observedEnd = completion is AnimationCompletion shown && shown.RunId == aliveVisualRunId &&
                shown.Action == aliveBrain.State.Action ? shown.Action : null;
            if (aliveVisualRunId != 0 && animationScheduler.RunId != aliveVisualRunId && observedEnd == null)
            {
                aliveBrain.Interrupt(priority, world.Context, animationScheduler.Stats(AnimationOrigin.Autonomous).LastCancelReason);
                ClearAlivePhysical();
            }
            if (due || observedEnd.HasValue)
                AdvanceAliveDecision(animationScheduler.UserOwned ? world : AliveSituation(true), selectedMode, observedEnd);
            else if (priority != AlivePriority.Autonomous && !animationScheduler.UserOwned)
                aliveBrain.Interrupt(priority, world.Context);

            if (priority == AlivePriority.Autonomous && !quiet && !animationScheduler.UserOwned &&
                aliveBrain.State.Remaining > 0 && aliveBrain.Revision != aliveRevision)
            {
                ApplyAliveAction(aliveBrain.State.Action);
                aliveRevision = aliveBrain.Revision;
            }
            if (aliveVisualAction == AliveAction.Sleep && animationScheduler.AutonomousActive)
                sleeping = true;
            float blend = priority == AlivePriority.Autonomous && !quiet ? 1f : 0f;
            aliveMoodBlend += (blend - aliveMoodBlend) * .075f;
            float smile = aliveBrain.Emotion.Joy > .64f ? 1 : aliveBrain.Emotion.Joy < .58f ? 0 : aliveExpression;
            aliveExpression += (smile - aliveExpression) * .08f;
            if (tick >= aliveNextSaveTick)
            {
                SaveAlive();
                aliveNextSaveTick = tick + 30 * 120;
            }
        }
        catch (Exception ex)
        {
            aliveFault = true;
            animationScheduler.Cancel("Сбой ALIVE", countImmediately: true);
            ClearAlivePhysical();
            GuardLog("ALIVE Engine", ex);
        }
    }

    void AdvanceAliveDecision(AliveWorld world, AliveMode mode, AliveAction? observedEnd)
    {
        aliveNextDecisionTick = tick + 30;
        if (animationScheduler.UserOwned) return;

        bool visualHold = aliveVisualRunId != 0 && aliveVisualAction == aliveBrain.State.Action;
        aliveBrain.Advance(world, mode, ValidAlivePersonality(), petOptions.AliveLearning,
            aliveFeedback, observedEnd, visualHold);
        if (observedEnd.HasValue)
            ClearAlivePhysical();
        aliveFeedback = AliveSignal.None;
    }

    AliveMode ValidAliveMode() => Enum.IsDefined(petOptions.AliveMode) ? petOptions.AliveMode : AliveMode.Autonomous;
    AlivePersonality ValidAlivePersonality() => Enum.IsDefined(petOptions.AlivePersonality) ? petOptions.AlivePersonality : AlivePersonality.Balanced;

    bool AliveControlsWalk => AliveEnabled && AliveSituation(false).Priority == AlivePriority.Autonomous && !animationScheduler.UserOwned;

    void ApplyAliveAction(AliveAction action)
    {
        ClearAliveMotion();
        HashSet<string> disabled = new(petOptions.DisabledAnimations ?? Array.Empty<string>(), StringComparer.Ordinal);
        if (!animationScheduler.StartAction(action, AliveAnimationContext(), disabled))
        {
            aliveBrain.Interrupt(AlivePriority.Autonomous, AliveSituation(false).Context,
                "Анимация пропущена: нет доступного варианта");
            ClearAlivePhysical();
            return;
        }
        aliveVisualAction = action;
        aliveVisualRunId = animationScheduler.RunId;
        me.Phase = 1;
        me.T = 30;
        if (action is AliveAction.Walk or AliveAction.Explore && animationScheduler.CurrentId is "walk" or "hop")
        {
            me.Phase = 0;
            float distance = U(action == AliveAction.Walk ? 48 : 85);
            float lower = U(15), upper = Math.Max(lower, Width - lower);
            float destination = Math.Clamp(me.X + (me.X < (lower + upper) * .5f ? distance : -distance), lower, upper);
            me.Speed = .95f + aliveBrain.Emotion.Energy * .7f;
            Go(me, destination);
        }
        else me.Walking = false;
        if (action == AliveAction.Sleep) sleeping = true;
    }

    void ClearAlivePhysical()
    {
        animationScheduler.ConsumeCompletion(aliveVisualRunId);
        if (aliveVisualAction == null) return;
        sleeping = false;
        me.Walking = false;
        aliveVisualAction = null;
        aliveVisualRunId = 0;
    }

    void ClearAliveMotion(bool includeMusic = true)
    {
        if (animationScheduler.Active && (animationScheduler.Origin == AnimationOrigin.Autonomous ||
            includeMusic && animationScheduler.Origin == AnimationOrigin.Music))
            animationScheduler.Cancel("Приоритет: сцена, режим или действие владельца");
        ClearAlivePhysical();
    }

    bool PreviewAliveAnimation(string id, out string reason)
    {
        if (alphaSession != null)
        {
            reason = "Animation unavailable";
            if (!AliveEnabled || fsHidden || me.Hidden || !Visible || !alphaSession.Preview(id)) return false;
            reason = null;
            return true;
        }
        reason = !AliveEnabled ? "Движок ALIVE выключен." :
            fsHidden || me.Hidden || !Visible ? "Кот скрыт. Предпросмотр недоступен." :
            MusicPlaying || MusicVisible ? "Идёт воспроизведение музыки. Предпросмотр недоступен." :
            AnimationCatalog.Find(id) == null ? "Анимация недоступна." : null;
        if (reason != null)
            return animationScheduler.Reject(id, AnimationOrigin.Manual, reason);

        bool interruptedAutonomous = aliveVisualRunId != 0;
        if (!animationScheduler.Start(id, AliveAnimationContext(), AnimationOrigin.Manual))
        {
            reason = animationScheduler.History(AnimationOrigin.Manual).Last().Reason;
            return false;
        }
        ClearAlivePhysical();
        if (interruptedAutonomous)
            aliveBrain?.Interrupt(AlivePriority.Menu, AliveSituation(false).Context, "Ручной предпросмотр");
        me.Sitting = false;
        me.Lying = false;
        me.Walking = false;
        return true;
    }

    bool InteractAlive(string id)
    {
        if (alphaSession != null)
        {
            if (!AliveEnabled || fsHidden || me.Hidden || !Visible) return false;
            alphaSession.Input("interact",id);
            return true;
        }
        if (!AliveEnabled || fsHidden || me.Hidden || !Visible || MusicPlaying || MusicVisible)
            return animationScheduler.Reject(id, AnimationOrigin.Interaction, "Кот или сцена недоступны");
        bool interruptedAutonomous = aliveVisualRunId != 0;
        if (!animationScheduler.Start(id, AliveAnimationContext(), AnimationOrigin.Interaction))
            return false;
        ClearAlivePhysical();
        if (interruptedAutonomous)
            aliveBrain?.Interrupt(AlivePriority.Menu, AliveSituation(false).Context, "Взаимодействие владельца");
        me.HappyT = Math.Max(me.HappyT, 24);
        return true;
    }

    void StopAliveAnimation()
    {
        if (alphaSession != null) alphaSession.Stop("Stopped by owner");
        else animationScheduler.StopManual();
    }

    void SaveAlive()
    {
        if (alphaSession != null) { alphaSession.Save(); return; }
        if (AliveEnabled && petOptions.AlivePersistence && aliveMemory != null && aliveBrain != null)
            aliveMemory.Save(aliveBrain.CaptureMemory());
    }

    void ApplyAliveSettings()
    {
        if (alphaSession != null) return;
        animationScheduler.Cancel("Настройки ALIVE изменены", countImmediately: true);
        ClearAlivePhysical();
        aliveBrain = null;
        aliveMemory = null;
        aliveFault = false;
        aliveRevision = -1;
        aliveMoodBlend = aliveExpression = 0;
        aliveFeedback = AliveSignal.None;
    }

    void ResetAliveMemory()
    {
        var store = new AliveMemory(Rc2Profile.DataPath("VapePet_alive_memory.json"));
        if (store.Reset()) ApplyAliveSettings();
        else MessageBox.Show(this, "Не удалось очистить файлы памяти.", "ALIVE Engine", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    void AddAliveOptions(ToolStripMenuItem settings)
    {
        if (alphaSession != null)
        {
            AddAlphaMenus(settings);
            return;
        }
        void Toggle(string name, bool enabled, Action<bool> update)
        {
            var item = new ToolStripMenuItem(name) { Checked = enabled, CheckOnClick = true };
            MakeToggle(item);
            item.Click += delegate { update(item.Checked); SavePetOptions(); };
            settings.DropDownItems.Add(item);
        }

        void Choice(string name, string[] labels, int selected, Action<int> set)
        {
            var group = new ToolStripMenuItem(name);
            for (int i = 0; i < labels.Length; i++)
            {
                int index = i;
                var choice = new ToolStripMenuItem(labels[i]) { Checked = i == selected };
                choice.Click += delegate
                {
                    foreach (ToolStripMenuItem sibling in group.DropDownItems) sibling.Checked = ReferenceEquals(sibling, choice);
                    set(index);
                    SavePetOptions();
                };
                group.DropDownItems.Add(choice);
            }
            settings.DropDownItems.Add(group);
        }

        settings.DropDownItems.Add(MenuHeader("ALIVE Engine"));
        Toggle("Движок ALIVE", petOptions.AliveEnabled, enabled =>
        {
            if (!enabled) SaveAlive();
            petOptions.AliveEnabled = enabled;
            ApplyAliveSettings();
        });
        Choice("Режим ALIVE", new[] { "Автономный", "Спокойный", "Рабочий", "Музыкальный", "Активный", "Не беспокоить", "Ручной" },
            (int)ValidAliveMode(), value => petOptions.AliveMode = (AliveMode)value);
        Choice("Характер ALIVE", new[] { "Уравновешенный", "Любопытный", "Спокойный" },
            (int)ValidAlivePersonality(), value => petOptions.AlivePersonality = (AlivePersonality)value);
        Toggle("Эмоциональная анимация", petOptions.AliveEmotions, enabled => petOptions.AliveEmotions = enabled);
        Toggle("Сохранять память ALIVE", petOptions.AlivePersistence, enabled =>
        {
            petOptions.AlivePersistence = enabled;
            if (enabled)
            {
                aliveMemory = new AliveMemory(Rc2Profile.DataPath("VapePet_alive_memory.json"));
                if (aliveBrain == null) ApplyAliveSettings();
                else aliveMemory.Load();
            }
            else aliveMemory = null;
        });
        Toggle("Учитывать оценку занятий", petOptions.AliveLearning, enabled => petOptions.AliveLearning = enabled);
        settings.DropDownItems.Add("Нравится последнее занятие", null, delegate { RateAlive(AliveSignal.Positive); });
        settings.DropDownItems.Add("Не нравится последнее занятие", null, delegate { RateAlive(AliveSignal.Negative); });
        settings.DropDownItems.Add("Очистить память ALIVE…", null, delegate
        {
            if (MessageBox.Show(this, "Удалить сохранённую память ALIVE и резервную копию?", "ALIVE Engine",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) ResetAliveMemory();
        });
        settings.DropDownItems.Add("Pet Brain Inspector…", null, delegate { BeginInvoke((Action)ShowAliveInspector); });
    }

    internal static readonly string[] EngineLabels =
        ["Автономная жизнь","Характер","Самостоятельность","Частота занятий","Интенсивность активности","Показывать эмоции","Pet Brain Inspector"];
    internal static readonly string[] LocalLabels =
        ["Заметки","Задачи","Таймеры","Режим концентрации","Текстовые инструменты","Состояние и история","Занятия питомца"];

    void AddAlphaMenus(ToolStripMenuItem settings)
    {
        var engine=new ToolStripMenuItem("ALIVE ENGINE");
        settings.DropDownItems.Insert(0,engine);
        var tools=new ToolStripMenuItem("Локальные инструменты");
        settings.DropDownItems.Insert(1,tools);
        void ApplyPolicy()
        {
            alphaSession.ConfigureAutonomy(petOptions.AlphaAutonomy,petOptions.AlphaFrequency,petOptions.AlphaIndependence);
            SavePetOptions();
        }
        void Toggle(ToolStripMenuItem group,string label,Func<bool> get,Action<bool> apply)
        {
            var item=new ToolStripMenuItem(label){Checked=get()};
            MakeToggle(item);
            item.Click+=(_,_)=>{apply(!get());item.Checked=get();};
            group.DropDownOpening+=(_,_)=>item.Checked=get();
            group.DropDownItems.Add(item);
        }
        void Choices(string label,string[] labels,Func<int> get,Action<int> set)
        {
            var group=new ToolStripMenuItem(label);
            engine.DropDownItems.Add(group);
            for(int i=0;i<labels.Length;i++)
            {
                int selected=i;
                var item=new ToolStripMenuItem(labels[i]){Checked=get()==selected};
                item.Click+=(_,_)=>set(selected);
                group.DropDownOpening+=(_,_)=>item.Checked=get()==selected;
                group.DropDownItems.Add(item);
            }
        }
        Toggle(engine,EngineLabels[0],()=>petOptions.AlphaAutonomy,value=>{petOptions.AlphaAutonomy=value;ApplyPolicy();});
        string[] names=["Уравновешенный","Любопытный","Спокойный","Игривый","Сонный","Приключенческий"];
        Choices(EngineLabels[1],names,()=>(int)alphaSession.Life.Personality.Preset,
            value=>ApplyLocal("personality",((FIntel.PersonalityPreset)value).ToString()));
        Choices(EngineLabels[2],["Низкая · пауза 30 с","Средняя · пауза 10 с","Высокая · без паузы"],
            ()=>petOptions.AlphaIndependence,value=>{petOptions.AlphaIndependence=value;ApplyPolicy();});
        Choices(EngineLabels[3],["Реже","Обычная","Чаще"],()=>petOptions.AlphaFrequency,
            value=>{petOptions.AlphaFrequency=value;ApplyPolicy();});
        Choices(EngineLabels[4],["Очень низкая","Низкая","Обычная","Высокая","Очень высокая"],
            ()=>alphaSession.Life.Companion.State.Activity,value=>ApplyLocal("activity",value.ToString()));
        Toggle(engine,EngineLabels[5],()=>petOptions.AliveEmotions,value=>{petOptions.AliveEmotions=value;SavePetOptions();});
        engine.DropDownItems.Add(EngineLabels[6],null,(_,_)=>BeginInvoke((Action)ShowAliveInspector));

        var notes=new ToolStripMenuItem(LocalLabels[0]);
        tools.DropDownItems.Add(notes);
        notes.DropDownItems.Add("Новая заметка…",null,(_,_)=>EditAlphaText("Новая заметка",2000,value=>ApplyLocal("note",value)));
        notes.DropDownItems.Add("Читать заметки…",null,(_,_)=>ShowAlphaText(LocalLabels[0],
            string.Join("\r\n\r\n",alphaSession.Life.Companion.State.Notes.Where(n=>!n.Deleted).Select(n=>n.Text))));
        var tasks=new ToolStripMenuItem(LocalLabels[1]);
        tools.DropDownItems.Add(tasks);
        tasks.DropDownItems.Add("Новая задача…",null,(_,_)=>EditAlphaText("Новая задача",500,value=>ApplyLocal("task",value)));
        var complete=new ToolStripMenuItem("Отметить выполненной");
        complete.DropDownOpening+=(_,_)=>PopulateLocalItems(complete,alphaSession.Life.Companion.State.Tasks
            .Where(task=>!task.Completed).Select(task=>(task.Id,task.Text)),id=>ApplyLocal("complete",id));
        tasks.DropDownItems.Add(complete);
        complete.DropDownItems.Add("Список обновится при открытии");
        tasks.DropDownItems.Add("Посмотреть задачи…",null,(_,_)=>ShowAlphaText(LocalLabels[1],
            string.Join("\r\n",alphaSession.Life.Companion.State.Tasks.Select(t=>(t.Completed?"✓ ":"○ ")+t.Text))));
        var timers=new ToolStripMenuItem(LocalLabels[2]);
        tools.DropDownItems.Add(timers);
        foreach(int minutes in new[]{5,15,25})
            timers.DropDownItems.Add($"Запустить на {minutes} мин",null,(_,_)=>ApplyLocal("timer",minutes.ToString()));
        var cancel=new ToolStripMenuItem("Остановить таймер");
        cancel.DropDownItems.Add("Список обновится при открытии");
        cancel.DropDownOpening+=(_,_)=>PopulateLocalItems(cancel,alphaSession.Life.Companion.State.Timers
            .Select(t=>(t.Id,$"{t.Id} · {Math.Max(0,(t.DueAtMs-alphaSession.Life.Clock.NowMs+59999)/60000)} мин")),id=>ApplyLocal("cancel-timer",id));
        timers.DropDownItems.Add(cancel);
        timers.DropDownItems.Add("Недавние срабатывания…",null,(_,_)=>ShowAlphaText(LocalLabels[2],string.Join("\r\n",
            alphaSession.Life.Bus.Snapshot().Journal.Where(e=>e.Kind==FCore.EventKind.TimerCompleted).TakeLast(12).Select(e=>e.Payload))));
        Toggle(tools,LocalLabels[3],()=>alphaSession.Life.Companion.State.QuietMode,value=>ApplyLocal("focus",value?"on":"off"));
        var text=new ToolStripMenuItem(LocalLabels[4]);
        tools.DropDownItems.Add(text);
        foreach(var choice in new[]{("Убрать лишние пробелы","trim-spaces"),("Исправить раскладку","layout"),("Форматировать JSON","format-json")})
            text.DropDownItems.Add(choice.Item1+"…",null,(_,_)=>EditAlphaText(choice.Item1,4096,input=>
            {
                try { ShowAlphaText(choice.Item1,AlphaSession.Transform(choice.Item2,input)); }
                catch(InvalidDataException ex){ShowAlphaText(choice.Item1,ex.Message);}
            }));
        tools.DropDownItems.Add(LocalLabels[5],null,(_,_)=>ShowAlphaText(LocalLabels[5],
            alphaSession.CompanionOverview()+"\r\n\r\n"+string.Join("\r\n",CaptureAliveMonitor().InteractionHistory)));
        var actions=new ToolStripMenuItem(LocalLabels[6]);
        tools.DropDownItems.Add(actions);
        foreach(var choice in new[]{("Отдохнуть","rest"),("Поиграть с клубком","play"),("Осмотреться","explore"),("Умыться","groom"),("Потанцевать","music")})
            actions.DropDownItems.Add(choice.Item1,null,(_,_)=>ApplyLocal("scenario",choice.Item2));
        actions.DropDownItems.Add("Остановить занятие",null,(_,_)=>alphaSession.Stop("Owner stopped"));
    }

    void PopulateLocalItems(ToolStripMenuItem group,IEnumerable<(string Id,string Text)> rows,Action<string> apply)
    {
        var oldItems=group.DropDownItems.Cast<ToolStripItem>().ToArray();
        group.DropDownItems.Clear();
        foreach(var old in oldItems)old.Dispose();
        foreach(var row in rows)
            group.DropDownItems.Add(row.Text.Length>65 ? row.Text[..65]+"…" : row.Text,null,(_,_)=>apply(row.Id));
        if(group.DropDownItems.Count==0)group.DropDownItems.Add(new ToolStripMenuItem("Список пуст"){Enabled=false});
        StyleMenu(group.DropDownItems);
    }

    void ApplyLocal(string action,string value)
    {
        var result=alphaSession.Local(action,value);
        if(!result.Success){ShowAlphaText("Локальные инструменты",result.Error);return;}
        if(alphaSession.Life.Scheduler.Current==null)alphaSession.Save();
        RefreshAliveMonitor();
        if(alphaSession.StorageError!=null)ShowAlphaText("Сохранение",alphaSession.StorageError);
    }

    void EditAlphaText(string title,int limit,Action<string> submit) => AlphaTextDialog(title,"",limit,submit);
    void ShowAlphaText(string title,string text) => AlphaTextDialog(title,string.IsNullOrEmpty(text)?"Записей пока нет":text,0,null);

    void AlphaTextDialog(string title,string text,int limit,Action<string> submit)
    {
        using var dialog=new Form{Text=title,StartPosition=FormStartPosition.CenterParent,
            ClientSize=new System.Drawing.Size(560,320),AutoScaleMode=AutoScaleMode.Dpi,
            BackColor=System.Drawing.Color.FromArgb(22,27,39),MinimizeBox=false};
        using var field=new TextBox{Dock=DockStyle.Fill,Multiline=true,ReadOnly=submit==null,
            ScrollBars=ScrollBars.Vertical,MaxLength=limit,Text=text,AcceptsReturn=true,
            BackColor=System.Drawing.Color.FromArgb(33,42,59),ForeColor=System.Drawing.Color.White};
        using var buttons=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=42,Padding=new Padding(8,3,8,3)};
        using var ok=new Button{Text=submit==null?"Закрыть":"Подтвердить",AutoSize=true,DialogResult=DialogResult.OK};
        buttons.Controls.Add(ok);dialog.Controls.Add(field);dialog.Controls.Add(buttons);
        if(dialog.ShowDialog(this)==DialogResult.OK)submit?.Invoke(field.Text);
    }

    internal static void RenderAlphaPreview(AlphaSession session,int dpi,string path)
    {
        const int width=880,height=580;
        float scale=dpi/100f;
        using var bitmap=new System.Drawing.Bitmap((int)(width*scale),(int)(height*scale));
        bitmap.SetResolution(96*scale,96*scale);
        using var g=System.Drawing.Graphics.FromImage(bitmap);
        g.Clear(System.Drawing.Color.FromArgb(22,27,39));
        g.ScaleTransform(scale,scale);
        g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using var text=new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(238,243,249));
        using var muted=new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(166,181,201));
        using var amber=new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255,157,52));
        using var cyan=new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(76,205,218));
        using var panel=new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(33,42,59));
        using var rule=new System.Drawing.Pen(System.Drawing.Color.FromArgb(55,68,88));
        using var headline=new System.Drawing.Font("Segoe UI Semibold",25,System.Drawing.GraphicsUnit.Pixel);
        using var heading=new System.Drawing.Font("Segoe UI Semibold",16,System.Drawing.GraphicsUnit.Pixel);
        using var normal=new System.Drawing.Font("Segoe UI",14,System.Drawing.GraphicsUnit.Pixel);
        using var fit=new System.Drawing.StringFormat{Trimming=System.Drawing.StringTrimming.EllipsisCharacter,
            FormatFlags=System.Drawing.StringFormatFlags.NoWrap};

        g.DrawString("VapePet",headline,text,30,22);
        g.DrawString("Alpha 2",heading,amber,151,31);
        g.DrawLine(rule,30,68,850,68);
        var life=session.Life;
        string[] values=["Включена",life.Personality.Preset switch
            { FIntel.PersonalityPreset.Curious=>"Любопытный",FIntel.PersonalityPreset.Calm=>"Спокойный",_=>"Уравновешенный" },
            "Высокая","Обычная",life.Companion.State.Activity.ToString(),"Включены","Открыть"];
        var monitor=AlphaMonitor(session,0,-1);
        string[] toolValues=[life.Companion.State.Notes.Count.ToString(),
            $"{life.Companion.State.Tasks.Count(t=>!t.Completed)} открыто",life.Companion.State.Timers.Count.ToString(),
            life.Companion.State.QuietMode?"Включён":"Выключен","Преобразовать","Открыть","Выбрать"];
        DrawSection(30,"ALIVE ENGINE",EngineLabels,values,amber);
        DrawSection(452,"Локальные инструменты",LocalLabels,toolValues,cyan);
        var card=new System.Drawing.Rectangle(30,416,820,122);
        g.FillRectangle(panel,card);
        g.DrawString("ALIVE Monitor",heading,cyan,46,428);
        g.DrawString($"Энергия {monitor.Energy:P0}    Радость {monitor.Joy:P0}    Любопытство {monitor.Curiosity:P0}    Спокойствие {monitor.Calm:P0}",normal,text,46,463);
        g.DrawString($"Действие · {monitor.Action}     План · {monitor.Plan??"Ожидание"}     Завершено · {monitor.AnimationCompleted}",
            normal,muted,new System.Drawing.RectangleF(46,497,780,20),fit);
        bitmap.Save(path,System.Drawing.Imaging.ImageFormat.Png);

        void DrawSection(int x,string title,string[] labels,string[] detail,System.Drawing.Brush accent)
        {
            g.FillRectangle(panel,x,88,398,304);
            g.DrawString(title,heading,accent,x+14,99);
            for(int i=0;i<labels.Length;i++)
            {
                int y=134+i*35;
                g.DrawLine(rule,x+13,y,x+384,y);
                g.DrawString(labels[i],normal,text,new System.Drawing.RectangleF(x+14,y+7,215,22),fit);
                g.DrawString(detail[i],normal,muted,new System.Drawing.RectangleF(x+232,y+7,150,22),fit);
            }
        }
    }

    string AliveReport()
    {
        if (alphaSession != null) return JsonSerializer.Serialize(CaptureAliveMonitor(),new JsonSerializerOptions{WriteIndented=true});
        using Process process = Process.GetCurrentProcess();
        return JsonSerializer.Serialize(new
        {
            enabled = AliveEnabled,
            runtimeError = aliveFault,
            mode = ValidAliveMode().ToString(),
            personality = ValidAlivePersonality().ToString(),
            learning = petOptions.AliveLearning,
            persistence = petOptions.AlivePersistence,
            memory = !petOptions.AlivePersistence ? "Off" : aliveMemory?.Status ?? "Inactive",
            engine = aliveBrain?.State,
            emotions = aliveBrain?.Emotion,
            render = new { walking = me.Walking, sleeping, dragging, menu = MenuOpen, scene = mode, music = MusicVisible,
                alivePose = aliveVisualAction?.ToString(), animation = animationScheduler.CurrentId,
                phase = animationScheduler.Phase, origin = animationScheduler.Origin,
                remainingTicks = animationScheduler.RemainingTicks, pose = animationScheduler.Frame },
            animation = new { started = animationScheduler.Started, completed = animationScheduler.Completed,
                autonomousCompleted = animationScheduler.AutonomousCompleted, manualCompleted = animationScheduler.ManualCompleted,
                interactionCompleted = animationScheduler.InteractionCompleted, musicCycles = animationScheduler.MusicCycles,
                cancelled = animationScheduler.Cancelled, skipped = animationScheduler.Skipped,
                lastCancelReason = animationScheduler.LastCancelReason, recent = animationScheduler.History(),
                byOrigin = Enum.GetValues<AnimationOrigin>().ToDictionary(origin => origin.ToString(), origin =>
                {
                    AnimationScheduler.OriginStatistics stats = animationScheduler.Stats(origin);
                    return new { started = stats.Started, completed = stats.Completed,
                        cancelled = stats.Cancelled, skipped = stats.Skipped,
                        lastCancelReason = stats.LastCancelReason, recent = animationScheduler.History(origin) };
                }) },
            audio = new { profile = MusicStyle, playing = MusicPlaying, captureRequested = MusicPlaying && petOptions.MusicAudio,
                captureErrors = musicAudio.CaptureErrors, bpm = musicAnalysis.Bpm, confidence = musicAnalysis.TempoConfidence,
                energy = musicAnalysis.Energy, bass = musicAnalysis.Bass, mid = musicAnalysis.Mid, treble = musicAnalysis.Treble },
            activity = new { steps = aliveBrain?.Steps, complete = aliveBrain?.Completed, cancelled = aliveBrain?.Cancelled,
                feedback = aliveBrain?.Feedback },
            rssBytes = process.WorkingSet64,
            externalModules = "Провайдеры, голос и инструменты Windows в ALIVE не подключены",
            recent = aliveBrain?.History()
        }, new JsonSerializerOptions
        {
            WriteIndented = true,
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
        });
    }

    void ShowAliveInspector()
    {
        using var dialog = new Form { Text = "Pet Brain Inspector", StartPosition = FormStartPosition.CenterParent,
            Width = 680, Height = 575, MinimizeBox = false, MaximizeBox = false };
        using var report = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
            WordWrap = false, ScrollBars = ScrollBars.Both, Text = AliveReport() };
        using var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40 };
        using var refresh = new Button { Text = "Обновить", AutoSize = true };
        using var export = new Button { Text = "Сохранить JSON…", AutoSize = true };
        refresh.Click += delegate { report.Text = AliveReport(); };
        export.Click += delegate
        {
            using var picker = new SaveFileDialog { Filter = "JSON (*.json)|*.json", FileName = "vapepet-alive-diagnostics.json" };
            if (picker.ShowDialog(dialog) != DialogResult.OK) return;
            try { File.WriteAllText(picker.FileName, AliveReport()); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(dialog, "Не удалось сохранить диагностику.", "ALIVE Engine");
            }
        };
        actions.Controls.AddRange(new Control[] { refresh, export });
        dialog.Controls.Add(report);
        dialog.Controls.Add(actions);
        dialog.ShowDialog(this);
    }
}
