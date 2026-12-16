using System.Globalization;
using VapePet.Core;

namespace VapePet.Simulation;

public sealed record DashboardSection(string Id, string TitleKey);

public sealed class DashboardEngine
{
    public static readonly IReadOnlyList<DashboardSection> Sections =
    [
        S("home", "dashboard.home"), S("pet", "dashboard.pet"), S("personality", "dashboard.personality"),
        S("emotions", "dashboard.emotions"), S("memory", "dashboard.memory"), S("habits", "dashboard.habits"),
        S("animations", "dashboard.animations"), S("music", "dashboard.music"), S("widgets", "dashboard.widgets"),
        S("skills", "dashboard.skills"), S("scenarios", "dashboard.scenarios"), S("automation", "dashboard.automation"),
        S("reminders", "dashboard.reminders"), S("personalization", "dashboard.personalization"), S("performance", "dashboard.performance"),
        S("diagnostics", "dashboard.diagnostics"), S("security", "dashboard.security"), S("settings", "dashboard.settings")
    ];
    private readonly Func<IReadOnlyList<string>>? notifications;
    public LifeSimulation Simulation { get; }
    public WidgetEngine Widgets { get; }
    public ThemeEngine Themes { get; }
    public PersonalizationEngine Personalization { get; }
    public string CurrentSection { get; private set; } = "home";
    public DashboardEngine(LifeSimulation simulation, WidgetEngine widgets, ThemeEngine themes, PersonalizationEngine personalization, Func<IReadOnlyList<string>>? notifications = null)
    { Simulation = simulation; Widgets = widgets; Themes = themes; Personalization = personalization; this.notifications = notifications; }
    public OperationResult Select(string id)
    { if (!Sections.Any(x => x.Id == id)) return VapePet.Core.OperationResult.Fail("Unknown dashboard section"); CurrentSection = id; return VapePet.Core.OperationResult.Ok(); }

    public UiDocument Build(string? section = null, float width = 1100, float height = 720)
    {
        string id = section ?? CurrentSection; if (!Sections.Any(x => x.Id == id) && id is not ("animation-studio" or "brain-inspector" or "learning-inspector" or "notification-center")) throw new InvalidDataException("Unknown dashboard section " + id);
        var snapshot = Simulation.Snapshot(); var root = new UiComponent { Id = "dashboard", Kind = UiComponentKind.Card, TextKey = "dashboard.title", SecondaryTextKey = "dashboard.subtitle", Width = width, Height = height, Padding = 16 };
        root.Children.Add(new UiComponent { Id = "dashboard-sections", Kind = UiComponentKind.List, X = 18, Y = 78, Width = 190, Height = height - 100,
            Items = Sections.Select(x => x.TitleKey).ToList(), Number = Math.Max(0, Sections.ToList().FindIndex(x => x.Id == id)), Interactive = true, Role = "navigation" });
        root.Children.Add(new UiComponent { Id = "dashboard-language", Kind = UiComponentKind.Toggle, TextKey = "dashboard.language", X = width - 190, Y = 22, Width = 160, Height = 34, Selected = Personalization.Current.Language == "en", Interactive = true,
            Command = new("dashboard.language", UiCommandType.SetLanguage, Personalization.Current.Language) });
        var content = new UiComponent { Id = "dashboard-content", Kind = UiComponentKind.Card, TextKey = SectionTitle(id), X = 226, Y = 76, Width = width - 246, Height = height - 98, Padding = 14, Role = "content" };
        BuildContent(content, id, snapshot);
        root.Children.Add(content);
        var document = new UiDocument { Id = "dashboard-" + id, Width = width, Height = height, ThemeId = Themes.CurrentId, Language = Personalization.Current.Language, Roots = [root] };
        document.State.Set("brain.goal", snapshot.Goal); document.State.Set("brain.plan", snapshot.Plan); document.State.Set("brain.step", snapshot.Step);
        var brainBinding = content.FindBinding("dashboard-bound-goal");
        if (brainBinding is not null) new UiEngine().Bind(document, brainBinding);
        var validation = new UiEngine().Validate(document); if (!validation.Success) throw new InvalidDataException(string.Join("; ", validation.Errors));
        return document;
    }

    private void BuildContent(UiComponent content, string id, DeveloperSnapshot snapshot)
    {
        float width = content.Width, height = content.Height;
        void Card(string key, string title, string value, int column, int row, float w = 250, float h = 112) => content.Children.Add(new UiComponent
        { Id = key, Kind = UiComponentKind.Card, TextKey = title, SecondaryTextKey = value, X = 18 + column * (w + 14), Y = 52 + row * (h + 14), Width = w, Height = h, Role = "data-card" });
        void List(string key, string title, IEnumerable<string> items, float x = 18, float y = 52, float w = 390, float h = 350) => content.Children.Add(new UiComponent
        { Id = key, Kind = UiComponentKind.List, TextKey = title, Items = items.ToList(), X = x, Y = y, Width = w, Height = h, Role = "data-list" });
        void Chart(string key, IEnumerable<double> values, float x, float y, float w, float h, double maximum = 1) => content.Children.Add(new UiComponent
        { Id = key, Kind = UiComponentKind.Chart, X = x, Y = y, Width = w, Height = h, Items = values.Select(F).ToList(), Maximum = maximum, Role = "chart" });
        switch (id)
        {
            case "home":
                Card("home-goal", "dashboard.current_goal", snapshot.Goal, 0, 0); Card("home-plan", "dashboard.current_plan", snapshot.Plan, 1, 0);
                Card("home-widgets", "dashboard.visible_widgets", Widgets.VisibleCount + " / " + Widgets.Instances.Count, 2, 0);
                Card("home-notices", "dashboard.notifications", (notifications?.Invoke().Count ?? 0).ToString(), 0, 1);
                Chart("home-emotions", [snapshot.Emotions.Energy, snapshot.Emotions.Joy, snapshot.Emotions.Curiosity, snapshot.Emotions.Calm], 292, 190, 510, 250);
                content.Children.Add(new UiComponent { Id = "dashboard-bound-goal", Kind = UiComponentKind.Label, Binding = "brain.goal", X = 20, Y = height - 60, Width = 500, Height = 30, Role = "bound-value" }); break;
            case "pet": Card("pet-name", "personalization.pet_name", Personalization.Current.PetName, 0, 0); Card("pet-state", "dashboard.current_goal", snapshot.Goal, 1, 0); Card("pet-mode", "dashboard.mode", snapshot.QuietMode ? "mode.quiet" : Simulation.Working ? "mode.work" : "mode.normal", 2, 0); break;
            case "personality":
                var p = snapshot.Personality; Chart("personality-chart", [p.Curiosity, p.Activity, p.Sociability, p.Calm, p.Playfulness, p.Caution, p.Persistence, p.Independence, p.Exploration, p.Musicality], 20, 70, width - 60, 360);
                Card("personality-preset", "dashboard.personality", Simulation.Personality.Preset.ToString(), 0, 3); break;
            case "emotions": Chart("emotions-chart", [snapshot.Emotions.Energy, snapshot.Emotions.Joy, snapshot.Emotions.Curiosity, snapshot.Emotions.Calm, snapshot.Emotions.Excitement, snapshot.Emotions.Boredom, snapshot.Emotions.Confidence, snapshot.Emotions.Sleepiness], 20, 60, width - 60, 400); break;
            case "memory": Card("memory-episodes", "value.episodes", snapshot.Episodes.ToString(), 0, 0); Card("memory-preferences", "value.preferences", Simulation.Memory.Preferences.Count.ToString(), 1, 0); List("memory-list", "dashboard.memory", Simulation.Memory.Episodes.TakeLast(12).Reverse().Select(x => x.Subject + " · " + x.Outcome), 18, 190, width - 50, 300); break;
            case "habits": List("habits-list", "dashboard.habits", snapshot.Habits.Select(x => x.Situation + " · " + x.Count), 18, 52, width - 50, 420); break;
            case "animations":
            case "animation-studio":
                float listWidth = Math.Min(400, (width - 54) * .53f);
                float cardX = 36 + listWidth, cardWidth = width - cardX - 18;
                List("animation-catalog", "dashboard.animation_catalog", AnimationCatalog.All.Values.Select(x => x.Id + " · " + x.DurationMs + " ms"),
                    18, 52, listWidth, Math.Min(470, height - 70));
                content.Children.Add(new UiComponent { Id = "animation-current", Kind = UiComponentKind.Card,
                    TextKey = "dashboard.current_animation", SecondaryTextKey = snapshot.Step + " · Run " + snapshot.RunId,
                    X = cardX, Y = 52, Width = cardWidth, Height = 130, Role = "data-card" });
                content.Children.Add(new UiComponent { Id = "animation-evidence", Kind = UiComponentKind.Card,
                    TextKey = "dashboard.evidence", SecondaryTextKey = Simulation.Director.Current?.Evidence.ToString() ?? "No active execution",
                    X = cardX, Y = 196, Width = cardWidth, Height = 130, Role = "data-card" });
                break;
            case "music": Card("music-state", "dashboard.music", Simulation.MusicPlaying ? "music.playing" : "music.stopped", 0, 0); Card("music-source", "dashboard.source", "music.synthetic_adapter", 1, 0); break;
            case "widgets": List("widget-catalog", "dashboard.widget_catalog", WidgetEngine.Catalog().Select(x => x.Id + " · " + x.RefreshMs + " ms"), 18, 52, 400, 470); List("widget-active", "dashboard.visible_widgets", Widgets.Snapshot().Select(x => x.Id + " · " + x.State + " · " + x.SubscriptionActive), 440, 52, width - 475, 470); break;
            case "skills": List("skills-list", "dashboard.skills", Simulation.Skills.Catalog.Select(x => x.Id + " · " + string.Join(',', x.Capabilities)), 18, 52, width - 50, 470); break;
            case "scenarios": List("scenario-list", "dashboard.scenarios", new[] { "wake", "play", "music", "work", "explore", "rest", "groom" }, 18, 52, 360, 350); Card("scenario-current", "dashboard.current_plan", snapshot.Plan, 2, 0); break;
            case "automation": Card("automation-adapter", "dashboard.adapter", "MockDesktopAdapter", 0, 0); Card("automation-policy", "dashboard.capabilities", "Explicit · expiring · revocable", 1, 0, 360); break;
            case "reminders": List("reminder-list", "dashboard.reminders", Simulation.Companion.State.Timers.Select(x => x.Kind + " · " + x.DueAtMs).Concat(Simulation.Companion.State.DeferredReminders), 18, 52, width - 50, 420); break;
            case "personalization":
                Card("personalization-profile", "personalization.profile", Personalization.ActiveProfile, 0, 0); Card("personalization-name", "personalization.pet_name", Personalization.Current.PetName, 1, 0);
                Card("personalization-theme", "personalization.theme", Themes.Current.Name, 2, 0); Card("personalization-language", "personalization.language", Personalization.Current.Language, 0, 1);
                Card("personalization-activity", "personalization.activity", F(Personalization.Current.ActivityIntensity), 1, 1); List("personalization-favorites", "personalization.favorites", Personalization.Current.FavoriteActivities, 18, 320, width - 50, 180); break;
            case "performance": Card("performance-managed", "value.managed_mb", F(GC.GetTotalMemory(false) / 1048576.0), 0, 0); Card("performance-updates", "dashboard.widget_updates", Widgets.TotalUpdates.ToString(), 1, 0); Card("performance-renders", "dashboard.offline_renders", Widgets.TotalRenders.ToString(), 2, 0); Card("performance-subscriptions", "dashboard.subscriptions", Widgets.ActiveSubscriptions.ToString(), 0, 1); break;
            case "diagnostics": Card("diagnostic-errors", "value.errors", snapshot.Events.Errors.Count.ToString(), 0, 0); Card("diagnostic-queue", "value.queue", snapshot.Events.Count.ToString(), 1, 0); List("diagnostic-list", "dashboard.diagnostics", snapshot.Events.Errors, 18, 190, width - 50, 300); break;
            case "security": Card("security-network", "dashboard.network", "OFF", 0, 0); Card("security-desktop", "dashboard.desktop", "Mock only", 1, 0); Card("security-extensions", "dashboard.extensions", "Trusted built-in · capabilities", 2, 0, 300); Card("security-profile", "dashboard.owner_profile", "NOT READ", 0, 1); break;
            case "settings": List("settings-list", "dashboard.settings", ["personalization.theme", "personalization.language", "personalization.notifications", "personalization.quick_commands", "personalization.mode"], 18, 52, width - 50, 350); break;
            case "brain-inspector":
                var decision = snapshot.Decision; Card("brain-action", "dashboard.decision", decision?.ActionId ?? "brain.no_decision", 0, 0); Card("brain-goal", "dashboard.current_goal", decision?.Goal.ToString() ?? snapshot.Goal, 1, 0);
                List("brain-reasons", "dashboard.reasons", decision?.Reasons ?? ["brain.no_decision"], 18, 190, width - 50, 180);
                Chart("brain-components", decision?.Components.Values.Select(x => (double)x) ?? [0, 0, 0], 20, 390, width - 60, 150, 2); break;
            case "learning-inspector":
                var entries = Simulation.Learning.Snapshot().Entries; Card("learning-count", "value.learning_entries", entries.Count.ToString(), 0, 0);
                List("learning-list", "Learning Inspector", entries.Select(x => x.ActionId + " · " + x.Classification + " · W " + F(x.Weight) + " · C " + F(x.Confidence)), 18, 190, width - 50, 340); break;
            case "notification-center": List("notification-list", "dashboard.notifications", notifications?.Invoke() ?? [], 18, 52, width - 50, 470); break;
        }
    }

    private static string SectionTitle(string id) => id switch { "animation-studio" => "dashboard.animation_studio", "brain-inspector" => "Brain Inspector", "learning-inspector" => "Learning Inspector", "notification-center" => "dashboard.notifications", _ => Sections.First(x => x.Id == id).TitleKey };
    private static DashboardSection S(string id, string title) => new(id, title);
    private static string F(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
    private static string F(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}

internal static class UiComponentExtensions
{
    public static UiComponent? FindBinding(this UiComponent root, string id) => UiDocument.Flatten(root).FirstOrDefault(x => x.Id == id);
}

public static class DashboardLocalization
{
    public static string Translate(string key, string language)
    {
        string widget = WidgetUiLocalization.Translate(key, language); if (widget != key) return widget; bool en = language == "en";
        return key switch
        {
            "dashboard.title" => "VapePet 5.0", "dashboard.subtitle" => en ? "FOUNDATION DEV3 · OFFLINE PREVIEW" : "FOUNDATION DEV3 · ОФЛАЙН-ПРЕВЬЮ",
            "dashboard.home" => en ? "Home" : "Главная", "dashboard.pet" => en ? "Pet" : "Питомец", "dashboard.personality" => en ? "Personality" : "Характер",
            "dashboard.emotions" => en ? "Emotions" : "Эмоции", "dashboard.memory" => en ? "Memory" : "Память", "dashboard.habits" => en ? "Habits" : "Привычки",
            "dashboard.animations" => en ? "Animations" : "Анимации", "dashboard.music" => en ? "Music" : "Музыка", "dashboard.widgets" => en ? "Widgets" : "Виджеты",
            "dashboard.skills" => en ? "Skills" : "Навыки", "dashboard.scenarios" => en ? "Scenarios" : "Сценарии", "dashboard.automation" => en ? "Automation" : "Автоматизация",
            "dashboard.reminders" => en ? "Reminders" : "Напоминания", "dashboard.personalization" => en ? "Personalization" : "Персонализация", "dashboard.performance" => en ? "Performance" : "Производительность",
            "dashboard.diagnostics" => en ? "Diagnostics" : "Диагностика", "dashboard.security" => en ? "Security" : "Безопасность", "dashboard.settings" => en ? "Settings" : "Настройки",
            "dashboard.current_goal" => en ? "Current goal" : "Текущая цель", "dashboard.current_plan" => en ? "Current plan" : "Текущий план", "dashboard.visible_widgets" => en ? "Visible widgets" : "Видимые виджеты",
            "dashboard.notifications" => en ? "Notification center" : "Центр уведомлений", "dashboard.language" => en ? "Language EN" : "Язык RU", "dashboard.mode" => en ? "Mode" : "Режим",
            "dashboard.animation_catalog" => en ? "62 animation descriptors" : "62 дескриптора анимаций", "dashboard.current_animation" => en ? "Current animation" : "Текущая анимация",
            "dashboard.evidence" => en ? "Execution evidence" : "Подтверждение исполнения", "dashboard.animation_studio" => "Animation Studio", "dashboard.source" => en ? "Source" : "Источник",
            "dashboard.widget_catalog" => en ? "20 widget models" : "20 моделей виджетов", "dashboard.adapter" => en ? "Adapter" : "Адаптер", "dashboard.capabilities" => "Capabilities",
            "personalization.profile" => en ? "Profile" : "Профиль", "personalization.pet_name" => en ? "Pet name" : "Имя питомца", "personalization.theme" => en ? "Theme" : "Тема",
            "personalization.language" => en ? "Language" : "Язык", "personalization.activity" => en ? "Activity intensity" : "Интенсивность активности", "personalization.favorites" => en ? "Favorite activities" : "Любимые занятия",
            "personalization.notifications" => en ? "Notifications" : "Уведомления", "personalization.quick_commands" => en ? "Quick commands" : "Быстрые команды", "personalization.mode" => en ? "Work mode" : "Режим работы",
            "value.episodes" => en ? "Episodes" : "Эпизоды", "value.preferences" => en ? "Preferences" : "Предпочтения", "value.managed_mb" => en ? "Managed MB" : "Управляемая память, МБ",
            "dashboard.widget_updates" => en ? "Model updates" : "Обновления модели", "dashboard.offline_renders" => en ? "Offline renders" : "Офлайн-рендеры", "dashboard.subscriptions" => en ? "Active subscriptions" : "Активные подписки",
            "value.errors" => en ? "Errors" : "Ошибки", "value.queue" => en ? "Queue" : "Очередь", "dashboard.network" => en ? "Network" : "Сеть", "dashboard.desktop" => "Desktop",
            "dashboard.extensions" => en ? "Extensions" : "Расширения", "dashboard.owner_profile" => en ? "Owner profile" : "Профиль Owner", "dashboard.decision" => en ? "Brain decision" : "Решение Brain",
            "dashboard.reasons" => en ? "Selection reasons" : "Причины выбора", _ => key.Contains(':', StringComparison.Ordinal) ? key[(key.IndexOf(':') + 1)..] : key
        };
    }
}
