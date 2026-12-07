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

    bool AliveEnabled => petOptions.AliveEnabled && !aliveFault;
    AliveVisual AliveOverlay => AliveEnabled && petOptions.AliveEmotions && aliveBrain != null
        ? new(aliveMoodBlend, aliveExpression, aliveBrain.Emotion) : default;
    AnimationPose AnimationRenderPose => animationScheduler.Render(motionAlpha);

    readonly record struct AliveVisual(float Blend, float Smile, AliveEmotion Emotion);

    internal sealed record AliveMonitorSnapshot(bool Enabled, bool RuntimeError,
        float Energy, float Joy, float Curiosity, float Calm,
        string Personality, string Mode, string Action, string Reason, string Memory,
        long Completed, long Feedback, long RssBytes, float CpuPercent, float Bpm, float TempoConfidence, int CaptureErrors,
        string Animation, string Phase, int RemainingTicks, long AnimationStarted, long AnimationCompleted,
        long AnimationCancelled, long AnimationSkipped, string LastCancelReason, long ManualCompleted,
        long MusicCycles, string MusicProfile, string[] AnimationHistory, string Habits);

    AliveMonitorSnapshot CaptureAliveMonitor()
    {
        using Process process = Process.GetCurrentProcess();
        long now = Environment.TickCount64;
        TimeSpan cpu = process.TotalProcessorTime;
        if (aliveCpuSampleAt > 0 && now > aliveCpuSampleAt)
            aliveCpuPercent = (float)((cpu - aliveCpuSample).TotalMilliseconds * 100 /
                ((now - aliveCpuSampleAt) * (double)Environment.ProcessorCount));
        aliveCpuSampleAt = now; aliveCpuSample = cpu;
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

    static string MusicStyleName(int style) => style switch
    {
        1 => "Chill / Lo-fi", 2 => "Hip-hop / Rap", 3 => "Rock / Metal", 4 => "Electronic / Phonk",
        5 => "Pop / Dance", 6 => "Jazz / Soul", 7 => "Ambient", _ => "Neutral"
    };

    void RateAlive(AliveSignal signal)
    {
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
        aliveBrain?.Emotion ?? new AliveEmotion(.8f, .52f, .54f, .65f), petOptions.AnimationActivity,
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

    void StopAliveAnimation() => animationScheduler.StopManual();

    void SaveAlive()
    {
        if (AliveEnabled && petOptions.AlivePersistence && aliveMemory != null && aliveBrain != null)
            aliveMemory.Save(aliveBrain.CaptureMemory());
    }

    void ApplyAliveSettings()
    {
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

    string AliveReport()
    {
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
