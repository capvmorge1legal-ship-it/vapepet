using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Forms;
using VapePetApp.Alive;

partial class VapePet
{
    AliveBrain aliveBrain;
    AliveMemory aliveMemory;
    AliveAction? aliveVisualAction;
    int aliveRevision = -1, aliveNextDecisionTick, aliveNextSaveTick;
    AliveSignal aliveFeedback;
    bool aliveFault;
    float aliveExpression;
    float aliveMoodBlend;

    bool AliveEnabled => petOptions.AliveEnabled && !aliveFault;
    AliveVisual AliveOverlay => AliveEnabled && petOptions.AliveEmotions && aliveBrain != null
        ? new(aliveMoodBlend, aliveExpression, aliveBrain.Emotion) : default;

    readonly record struct AliveVisual(float Blend, float Smile, AliveEmotion Emotion);

    internal sealed record AliveMonitorSnapshot(bool Enabled, bool RuntimeError,
        float Energy, float Joy, float Curiosity, float Calm,
        string Personality, string Mode, string Action, string Reason, string Memory,
        long Completed, long Feedback, long RssBytes, float Bpm, float TempoConfidence, int CaptureErrors);

    AliveMonitorSnapshot CaptureAliveMonitor()
    {
        using Process process = Process.GetCurrentProcess();
        AliveBrain brain = aliveBrain;
        return new AliveMonitorSnapshot(AliveEnabled, aliveFault,
            brain?.Emotion.Energy ?? 0, brain?.Emotion.Joy ?? 0,
            brain?.Emotion.Curiosity ?? 0, brain?.Emotion.Calm ?? 0,
            ValidAlivePersonality().ToString(), ValidAliveMode().ToString(),
            brain?.State.Action.ToString() ?? "Не инициализировано",
            brain?.State.Reason ?? (AliveEnabled ? "Ожидание первого решения" : "Движок ALIVE отключён"),
            !petOptions.AlivePersistence ? "Off" : aliveMemory?.Status ?? "Inactive",
            brain?.Completed ?? 0, brain?.Feedback ?? 0, process.WorkingSet64,
            musicAnalysis.Bpm, musicAnalysis.TempoConfidence, musicAudio.CaptureErrors);
    }

    void RateAlive(AliveSignal signal)
    {
        if (AliveEnabled) aliveFeedback = signal;
    }

    AliveWorld AliveSituation(bool sampleIdle)
    {
        return new(Now.Hour, sampleIdle ? Math.Max(0, IdleMs() / 1000) : 0, typingT > 0 && typingLong > 20,
            MusicPlaying || MusicVisible, fsHidden, dragging, MenuOpen || settingsWin?.Visible == true || !Enabled,
            !LifeFree || me.Hidden || me.Sitting || me.Lying && aliveVisualAction != AliveAction.Sleep ||
            activePetEvent != null || petPoseTime > 0 || coffeeT > 0 || yawnT > 0);
    }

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

    // Called before the original mode switch so ALIVE yields immediately to direct controls.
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
            if (priority != AlivePriority.Autonomous || quiet) ClearAliveMotion();
            if (due)
            {
                world = AliveSituation(true);
                AliveAction? observedEnd = aliveVisualAction is AliveAction.Walk or AliveAction.Explore && !me.Walking
                    ? aliveVisualAction : null;
                aliveBrain.Advance(world, selectedMode, ValidAlivePersonality(), petOptions.AliveLearning, aliveFeedback, observedEnd);
                aliveFeedback = AliveSignal.None;
                aliveNextDecisionTick = tick + 30;
            }
            else if (priority != AlivePriority.Autonomous)
                aliveBrain.Interrupt(priority, world.Context);

            if (priority == AlivePriority.Autonomous && !quiet && aliveBrain.State.Remaining > 0 &&
                aliveBrain.Revision != aliveRevision)
            {
                ApplyAliveAction(aliveBrain.State.Action);
                aliveRevision = aliveBrain.Revision;
            }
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
            ClearAliveMotion();
            GuardLog("ALIVE Engine", ex);
        }
    }

    AliveMode ValidAliveMode() => Enum.IsDefined(petOptions.AliveMode) ? petOptions.AliveMode : AliveMode.Autonomous;
    AlivePersonality ValidAlivePersonality() => Enum.IsDefined(petOptions.AlivePersonality) ? petOptions.AlivePersonality : AlivePersonality.Balanced;

    bool AliveControlsWalk => AliveEnabled && AliveSituation(false).Priority == AlivePriority.Autonomous;

    void ApplyAliveAction(AliveAction action)
    {
        ClearAliveMotion();
        aliveVisualAction = action;
        me.Phase = 1;
        me.T = 30;
        if (action is AliveAction.Walk or AliveAction.Explore)
        {
            me.Phase = 0;
            float distance = U(action == AliveAction.Walk ? 48 : 85);
            float lower = U(15), upper = Math.Max(lower, Width - lower);
            float destination = Math.Clamp(me.X + (me.X < (lower + upper) * .5f ? distance : -distance), lower, upper);
            me.Speed = .95f + aliveBrain.Emotion.Energy * .7f;
            Go(me, destination);
        }
        else if (action == AliveAction.Sleep)
        {
            sleeping = true;
            me.Lying = true;
            me.BlinkT = 5;
        }
        else
        {
            me.Walking = false;
        }
    }

    void ClearAliveMotion()
    {
        if (aliveVisualAction == AliveAction.Sleep)
        {
            sleeping = false;
            me.Lying = false;
            me.BlinkT = 0;
        }
        if (aliveVisualAction is AliveAction.Walk or AliveAction.Explore) me.Walking = false;
        aliveVisualAction = null;
    }

    void SaveAlive()
    {
        if (AliveEnabled && petOptions.AlivePersistence && aliveMemory != null && aliveBrain != null)
            aliveMemory.Save(aliveBrain.CaptureMemory());
    }

    void ApplyAliveSettings()
    {
        ClearAliveMotion();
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
                alivePose = aliveVisualAction?.ToString() },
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
