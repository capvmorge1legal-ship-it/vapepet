using System.Globalization;
using VapePet.Core;

namespace VapePet.Simulation;

public enum WidgetLifecycle { Created, Visible, Hidden, Disposed }
public sealed record WidgetDescriptor(string Id, int Version, UiSize DefaultSize, UiSize MinSize, UiSize MaxSize,
    IReadOnlyList<string> Settings, IReadOnlyList<string> DataSources, IReadOnlyList<string> Permissions, int RefreshMs, int ResourceBudget);
public sealed record WidgetSnapshot(string Id, WidgetLifecycle State, UiRect Bounds, bool Pinned, int Updates, int Renders,
    bool SubscriptionActive, long NextUpdateMs, long ViewRevision);

public sealed class WidgetInstance
{
    internal WidgetInstance(WidgetDescriptor descriptor) => Descriptor = descriptor;
    public WidgetDescriptor Descriptor { get; }
    public WidgetLifecycle State { get; internal set; } = WidgetLifecycle.Created;
    public UiRect Bounds { get; internal set; }
    public bool Pinned { get; internal set; }
    public int Updates { get; internal set; }
    public int Renders { get; internal set; }
    public long NextUpdateMs { get; internal set; }
    public long ViewRevision { get; internal set; }
    internal UiDocument? View { get; set; }
    internal IDisposable? Subscription { get; set; }
    public WidgetSnapshot Snapshot() => new(Descriptor.Id, State, Bounds, Pinned, Updates, Renders, Subscription is not null, NextUpdateMs, ViewRevision);
}

internal sealed class WidgetLease : IDisposable
{
    private bool disposed;
    public bool Disposed => disposed;
    public void Dispose() => disposed = true;
}

public sealed class WidgetEngine : IDisposable
{
    private readonly Dictionary<string, WidgetInstance> widgets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, WidgetDescriptor> custom = new(StringComparer.Ordinal);
    private readonly OfflineRenderer renderer = new();
    private readonly Func<IReadOnlyList<string>>? notificationProvider;
    private bool disposed;
    public LifeSimulation Simulation { get; }
    public LayoutManager Layout { get; }
    public IReadOnlyCollection<WidgetInstance> Instances => widgets.Values;
    public IReadOnlyCollection<WidgetDescriptor> CustomCatalog => custom.Values;
    public int ActiveSubscriptions => widgets.Values.Count(x => x.Subscription is not null);
    public int VisibleCount => widgets.Values.Count(x => x.State == WidgetLifecycle.Visible);
    public int TotalUpdates => widgets.Values.Sum(x => x.Updates);
    public int TotalRenders => widgets.Values.Sum(x => x.Renders);
    public WidgetEngine(LifeSimulation simulation, LayoutManager? layout = null, Func<IReadOnlyList<string>>? notificationProvider = null)
    { Simulation = simulation; Layout = layout ?? new LayoutManager(); this.notificationProvider = notificationProvider; }

    public static IReadOnlyList<WidgetDescriptor> Catalog() =>
    [
        D("clock", 240, 150, "simulation.clock", 1000), D("calendar", 240, 170, "simulation.clock", 60000),
        D("timer", 260, 190, "companion.timers", 1000, "companion.timer"), D("pomodoro", 260, 210, "companion.timers", 1000, "companion.timer"),
        D("tasks", 300, 240, "companion.tasks", 5000, "companion.task"), D("notes", 300, 240, "companion.notes", 5000, "companion.note"),
        D("music-player", 320, 200, "simulation.music", 1000, "music.synthetic"), D("alive-monitor", 340, 320, "simulation.snapshot", 1000),
        D("emotions", 300, 240, "simulation.emotions", 1000), D("current-animation", 280, 180, "simulation.execution", 250),
        D("activity-history", 320, 260, "memory.episodes", 5000), D("memory-state", 300, 230, "memory.snapshot", 5000),
        D("user-activity", 280, 200, "simulation.explicit_inputs", 1000), D("quick-actions", 340, 220, "skills.registry", 60000, "skills.invoke"),
        D("notifications", 340, 300, "notification.center", 1000, "notifications.read"), D("resources", 280, 210, "simulation.runtime", 5000),
        D("current-plan", 300, 210, "simulation.plan", 500), D("learning-inspector", 340, 300, "learning.snapshot", 5000),
        D("scenario-control", 320, 250, "skills.scenarios", 5000, "scenario.builtin"), D("diagnostics", 340, 270, "simulation.diagnostics", 5000)
    ];

    public OperationResult RegisterCustom(WidgetDescriptor descriptor)
    {
        if(disposed||!PackageEngine.ValidId(descriptor.Id)||descriptor.Version!=1||custom.ContainsKey(descriptor.Id)||Catalog().Any(x=>x.Id==descriptor.Id)||
            descriptor.RefreshMs is <250 or >60000||descriptor.ResourceBudget is <1 or >4096)return OperationResult.Fail("Custom widget descriptor invalid or duplicate");
        custom.Add(descriptor.Id,descriptor);return OperationResult.Ok();
    }
    public OperationResult UnregisterCustom(string id)
    {
        if(widgets.ContainsKey(id))Close(id);return custom.Remove(id)?OperationResult.Ok():OperationResult.Fail("Unknown custom widget");
    }

    public WidgetInstance Create(string id, long nowMs = 0, UiRect? bounds = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (widgets.ContainsKey(id)) throw new InvalidDataException("Widget already exists " + id);
        var descriptor = custom.GetValueOrDefault(id) ?? Catalog().FirstOrDefault(x => x.Id == id) ?? throw new InvalidDataException("Unknown widget " + id);
        var rect = Layout.Desktop.Constrain(bounds ?? new(24, 24, descriptor.DefaultSize.Width, descriptor.DefaultSize.Height));
        var instance = new WidgetInstance(descriptor) { Bounds = rect, NextUpdateMs = nowMs }; widgets.Add(id, instance); Layout.Register(id, rect, false, false); return instance;
    }
    public OperationResult Show(string id, long nowMs = 0)
    {
        var widget = Get(id); if (widget.State == WidgetLifecycle.Disposed) return OperationResult.Fail("Widget disposed");
        if (widget.State != WidgetLifecycle.Visible) { widget.State = WidgetLifecycle.Visible; widget.Subscription = new WidgetLease(); Layout.SetVisible(id, true); }
        widget.NextUpdateMs = nowMs; return OperationResult.Ok();
    }
    public OperationResult Hide(string id)
    {
        var widget = Get(id); if (widget.State == WidgetLifecycle.Disposed) return OperationResult.Fail("Widget disposed");
        Release(widget); widget.State = WidgetLifecycle.Hidden; Layout.SetVisible(id, false); return OperationResult.Ok();
    }
    public OperationResult Close(string id)
    {
        if (!widgets.TryGetValue(id, out var widget)) return OperationResult.Fail("Unknown widget " + id);
        Release(widget); widget.State = WidgetLifecycle.Disposed; Layout.Unregister(id); widgets.Remove(id); return OperationResult.Ok();
    }
    public OperationResult SetPinned(string id, bool pinned) { var widget = Get(id); widget.Pinned = pinned; Layout.SetPinned(id, pinned); return OperationResult.Ok(); }
    public OperationResult Move(string id, UiPoint origin)
    { var widget = Get(id); widget.Bounds = Layout.Move(id, origin); widget.View = null; return OperationResult.Ok(); }
    public OperationResult Resize(string id, UiSize size)
    { var widget = Get(id); widget.Bounds = Layout.Resize(id, size); widget.View = null; return OperationResult.Ok(); }
    public int Tick(long nowMs)
    {
        int updated = 0;
        foreach (var widget in widgets.Values)
        {
            if (widget.State != WidgetLifecycle.Visible || nowMs < widget.NextUpdateMs) continue;
            UpdateModel(widget); widget.NextUpdateMs = nowMs + widget.Descriptor.RefreshMs; updated++;
        }
        return updated;
    }
    public RenderFrame? Render(string id, UiTheme theme, DpiLevel dpi = DpiLevel.Dpi100, Func<string, string>? translate = null)
    {
        var widget = Get(id); if (widget.State != WidgetLifecycle.Visible || widget.View is null) return null;
        widget.Renders++; return renderer.Render(widget.View, theme, dpi, translate);
    }
    public IReadOnlyDictionary<string, RenderFrame> RenderVisible(UiTheme theme, DpiLevel dpi = DpiLevel.Dpi100, Func<string, string>? translate = null)
    {
        var frames = new Dictionary<string, RenderFrame>(StringComparer.Ordinal);
        foreach (var widget in widgets.Values.Where(x => x.State == WidgetLifecycle.Visible)) { var frame = Render(widget.Descriptor.Id, theme, dpi, translate); if (frame is not null) frames.Add(widget.Descriptor.Id, frame); }
        return frames;
    }
    public IReadOnlyList<WidgetSnapshot> Snapshot() => widgets.Values.Select(x => x.Snapshot()).OrderBy(x => x.Id, StringComparer.Ordinal).ToArray();
    public void Dispose()
    {
        foreach (var id in widgets.Keys.ToArray()) Close(id);
        disposed = true;
    }

    private void UpdateModel(WidgetInstance widget)
    {
        var document = Build(widget); widget.ViewRevision++; widget.View = document; widget.Updates++;
        var validation = new UiEngine().Validate(document); if (!validation.Success) throw new InvalidDataException(string.Join("; ", validation.Errors));
    }
    private UiDocument Build(WidgetInstance widget)
    {
        string id = widget.Descriptor.Id; var snapshot = Simulation.Snapshot(); var companion = Simulation.Companion.State;
        var root = Card(id, "widget." + id, widget.Bounds.Width, widget.Bounds.Height);
        void Label(string key, string text, int row = 0, bool secondary = false) => root.Children.Add(new UiComponent
        { Id = id + "-" + key, Kind = UiComponentKind.Label, TextKey = text, X = 12, Y = 42 + row * 25, Width = widget.Bounds.Width - 24, Height = 22, Role = secondary ? "secondary" : "value" });
        void Indicator(string key, string text, double value, int row) => root.Children.Add(new UiComponent
        { Id = id + "-" + key, Kind = UiComponentKind.Indicator, TextKey = text, X = 12, Y = 44 + row * 42, Width = widget.Bounds.Width - 24, Height = 34, Number = value, Maximum = 1, Selected = true, Role = "emotion" });
        void Button(string key, string text, string skill, string argument, int column, int row = 0) => root.Children.Add(new UiComponent
        { Id = id + "-" + key, Kind = UiComponentKind.Button, TextKey = text, X = 12 + column * 150, Y = 46 + row * 48, Width = 140, Height = 38, Interactive = true,
            Command = new(id + "." + key, UiCommandType.SkillInvoke, skill, new() { ["id"] = argument }) });
        var time = DateTimeOffset.FromUnixTimeMilliseconds(snapshot.TimeMs);
        switch (id)
        {
            case "clock": Label("time", time.ToString("HH:mm:ss", CultureInfo.InvariantCulture)); Label("zone", "UTC", 1, true); break;
            case "calendar": Label("date", time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)); Label("day", time.ToString("dddd", CultureInfo.InvariantCulture), 1); break;
            case "timer": Label("count", "value.active_timers:" + companion.Timers.Count); foreach (var timer in companion.Timers.Take(3)) Label(timer.Id, timer.Kind + " · " + timer.DueAtMs, companion.Timers.IndexOf(timer) + 1); break;
            case "pomodoro": Label("state", companion.Timers.Any(x => x.Kind == "focus") ? "pomodoro.focus" : "pomodoro.idle"); Label("work", "value.work_ms:" + companion.TotalWorkMs, 1); break;
            case "tasks": Label("count", "value.tasks:" + companion.Tasks.Count(x => !x.Completed)); int taskRow = 1; foreach (var task in companion.Tasks.Take(4)) Label(task.Id, task.Text, taskRow++); break;
            case "notes": Label("count", "value.notes:" + companion.Notes.Count); int noteRow = 1; foreach (var note in companion.Notes.Take(4)) Label(note.Id, note.Text, noteRow++); break;
            case "music-player": Label("state", Simulation.MusicPlaying ? "music.playing" : "music.stopped"); Label("adapter", "music.synthetic_adapter", 1, true); break;
            case "alive-monitor":
                Label("mode", (companion.QuietMode ? "mode.quiet" : Simulation.Working ? "mode.work" : "mode.normal") + " · " + snapshot.Goal); Indicator("energy", "emotion.energy", snapshot.Emotions.Energy, 1);
                Indicator("joy", "emotion.joy", snapshot.Emotions.Joy, 2); Indicator("curiosity", "emotion.curiosity", snapshot.Emotions.Curiosity, 3); Indicator("calm", "emotion.calm", snapshot.Emotions.Calm, 4); break;
            case "emotions":
                root.Children.Add(new UiComponent { Id = id + "-chart", Kind = UiComponentKind.Chart, X = 12, Y = 48, Width = widget.Bounds.Width - 24, Height = widget.Bounds.Height - 64,
                    Items = [F(snapshot.Emotions.Energy), F(snapshot.Emotions.Joy), F(snapshot.Emotions.Curiosity), F(snapshot.Emotions.Calm)], Maximum = 1 }); break;
            case "current-animation": Label("step", snapshot.Step); Label("run", "RunId: " + snapshot.RunId, 1); Label("evidence", "Simulated", 2, true); break;
            case "activity-history": Label("count", "value.episodes:" + snapshot.Episodes); int historyRow = 1; foreach (var episode in Simulation.Memory.Episodes.TakeLast(4).Reverse()) Label("episode-" + historyRow, episode.Subject + " · " + episode.Outcome, historyRow++); break;
            case "memory-state": Label("episodes", "value.episodes:" + snapshot.Episodes); Label("habits", "value.habits:" + snapshot.Habits.Count, 1); Label("preferences", "value.preferences:" + Simulation.Memory.Preferences.Count, 2); Label("events", "value.event_window:" + Simulation.Memory.Working.RecentEventIds.Count, 3); break;
            case "user-activity": Label("presence", Simulation.UserPresent ? "user.present" : "user.away"); Label("working", Simulation.Working ? "mode.work" : "mode.normal", 1); Label("activity", "value.activity:" + companion.Activity, 2); break;
            case "quick-actions": Button("wake", "scenario.wake", "scenario.start", "wake", 0); Button("rest", "scenario.rest", "scenario.start", "rest", 1); Button("work", "scenario.work", "scenario.start", "work", 0, 1); Button("groom", "scenario.groom", "scenario.start", "groom", 1, 1); break;
            case "notifications":
                var notices = notificationProvider?.Invoke() ?? []; Label("count", "value.notifications:" + notices.Count); for (int i = 0; i < Math.Min(5, notices.Count); i++) Label("notice-" + i, notices[i], i + 1); break;
            case "resources": Label("memory", "value.managed_mb:" + F(GC.GetTotalMemory(false) / 1048576.0)); Label("queue", "value.queue:" + snapshot.Events.Count, 1); Label("objects", "value.objects:" + snapshot.World.Objects.Count, 2); break;
            case "current-plan": Label("goal", snapshot.Goal); Label("plan", snapshot.Plan, 1); Label("reason", snapshot.Decision?.Reasons.FirstOrDefault() ?? "brain.no_decision", 2); break;
            case "learning-inspector":
                var learning = Simulation.Learning.Snapshot().Entries; Label("count", "value.learning_entries:" + learning.Count); int learningRow = 1;
                foreach (var entry in learning.Take(4)) { Label("learning-" + learningRow, entry.ActionId + " · " + entry.Classification, learningRow); Label("weight-" + learningRow, "W " + F(entry.Weight) + " · C " + F(entry.Confidence), learningRow + 1, true); learningRow += 2; } break;
            case "scenario-control": Button("wake", "scenario.wake", "scenario.start", "wake", 0); Button("play", "scenario.play", "scenario.start", "play", 1); Button("explore", "scenario.explore", "scenario.start", "explore", 0, 1); Button("rest", "scenario.rest", "scenario.start", "rest", 1, 1); break;
            case "diagnostics": Label("errors", "value.errors:" + snapshot.Events.Errors.Count); Label("processed", "value.processed:" + snapshot.Events.Processed, 1); Label("queue", "value.queue:" + snapshot.Events.Count, 2); Label("plans", "value.completed_plans:" + Simulation.Scheduler.CompletedPlans, 3); break;
            default:
                Label("version", "value.extension_version:" + widget.Descriptor.Version);
                Label("sources", "value.data_sources:" + widget.Descriptor.DataSources.Count, 1);
                foreach(var source in widget.Descriptor.DataSources.Take(5)) Label("source-" + source, source, 2 + widget.Descriptor.DataSources.TakeWhile(x => x != source).Count(), true);
                break;
        }
        return new UiDocument { Id = "widget-" + id, Width = widget.Bounds.Width, Height = widget.Bounds.Height, Roots = [root] };
    }

    private static WidgetDescriptor D(string id, float width, float height, string source, int refresh, string permission = "ui.read") => new(id, 1, new(width, height), new(200, 140), new(720, 640),
        ["visible", "pinned", "bounds", "theme", "language"], [source], [permission], refresh, 128);
    private static UiComponent Card(string id, string title, float width, float height) => new()
    { Id = id, Kind = UiComponentKind.Card, TextKey = title, Width = width, Height = height, MinWidth = 200, MinHeight = 140, Padding = 12, Role = "widget" };
    private static string F(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
    private static string F(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);
    private WidgetInstance Get(string id) => widgets.TryGetValue(id, out var widget) ? widget : throw new InvalidDataException("Unknown widget " + id);
    private static void Release(WidgetInstance widget) { widget.Subscription?.Dispose(); widget.Subscription = null; widget.View = null; widget.NextUpdateMs = 0; }
}

public static class WidgetUiLocalization
{
    public static string Translate(string key, string language = "ru")
    {
        bool english = language == "en";
        return key switch
        {
            "widget.clock" => english ? "Clock" : "Часы", "widget.calendar" => english ? "Calendar" : "Календарь",
            "widget.timer" => english ? "Timer" : "Таймер", "widget.pomodoro" => "Pomodoro", "widget.tasks" => english ? "Tasks" : "Задачи",
            "widget.notes" => english ? "Notes" : "Заметки", "widget.music-player" => english ? "Music player" : "Музыкальный плеер",
            "widget.alive-monitor" => "ALIVE Monitor", "widget.emotions" => english ? "Pet emotions" : "Эмоции питомца",
            "widget.current-animation" => english ? "Current animation" : "Текущая анимация", "widget.activity-history" => english ? "Activity history" : "История занятий",
            "widget.memory-state" => english ? "Memory state" : "Состояние памяти", "widget.user-activity" => english ? "User activity" : "Активность пользователя",
            "widget.quick-actions" => english ? "Quick actions" : "Быстрые действия", "widget.notifications" => english ? "Notifications" : "Уведомления",
            "widget.resources" => english ? "Application resources" : "Ресурсы приложения", "widget.current-plan" => english ? "Current pet plan" : "Текущий план питомца",
            "widget.learning-inspector" => "Learning Inspector", "widget.scenario-control" => english ? "Scenario control" : "Управление сценариями",
            "widget.diagnostics" => english ? "System diagnostics" : "Диагностика системы", "emotion.energy" => english ? "Energy" : "Энергия",
            "emotion.joy" => english ? "Joy" : "Радость", "emotion.curiosity" => english ? "Curiosity" : "Любопытство", "emotion.calm" => english ? "Calm" : "Спокойствие",
            "scenario.wake" => english ? "Wake" : "Пробуждение", "scenario.rest" => english ? "Rest" : "Отдых", "scenario.work" => english ? "Work" : "Работа",
            "scenario.groom" => english ? "Groom" : "Уход", "scenario.play" => english ? "Play" : "Игра", "scenario.explore" => english ? "Explore" : "Исследование",
            "music.playing" => english ? "Playing" : "Воспроизведение", "music.stopped" => english ? "Stopped" : "Остановлено", "music.synthetic_adapter" => english ? "Synthetic adapter" : "Синтетический адаптер",
            "pomodoro.focus" => english ? "Focus session" : "Фокус-сессия", "pomodoro.idle" => english ? "Idle" : "Ожидание", "mode.quiet" => english ? "Quiet" : "Тихий режим",
            "mode.work" => english ? "Work" : "Работа", "mode.normal" => english ? "Normal" : "Обычный режим", "user.present" => english ? "Present" : "На месте",
            "user.away" => english ? "Away" : "Отошёл", "brain.no_decision" => english ? "No decision yet" : "Решения ещё нет",
            _ => key.Contains(':', StringComparison.Ordinal) ? key[(key.IndexOf(':') + 1)..] : key
        };
    }
}
