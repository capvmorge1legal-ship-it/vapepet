using System.Globalization;
using VapePet.Core;

namespace VapePet.Simulation;

public sealed record LocalizationReport(IReadOnlyList<string> MissingRussian, IReadOnlyList<string> MissingEnglish, IReadOnlyList<string> DuplicateKeys)
{ public bool Success => MissingRussian.Count == 0 && MissingEnglish.Count == 0 && DuplicateKeys.Count == 0; }

public sealed class LocalizationEngine
{
    private readonly Dictionary<string, Dictionary<string, string>> dictionaries = new(StringComparer.Ordinal) { ["ru"] = new(StringComparer.Ordinal), ["en"] = new(StringComparer.Ordinal) };
    private readonly HashSet<string> missing = new(StringComparer.Ordinal);
    public string CurrentLanguage { get; private set; } = "ru";
    public string FallbackLanguage { get; set; } = "en";
    public IReadOnlyList<string> MissingKeys => missing.Order(StringComparer.Ordinal).ToArray();
    public LocalizationEngine() => RegisterDefaults();
    public OperationResult SetLanguage(string language)
    { if (!dictionaries.ContainsKey(language)) return OperationResult.Fail("Unsupported language " + language); CurrentLanguage = language; return OperationResult.Ok(); }
    public OperationResult Register(string language, string key, string value, bool replace = false)
    {
        if (!dictionaries.TryGetValue(language, out var dictionary)) return OperationResult.Fail("Unsupported language");
        if (key.Length is 0 or > 200 || value.Length > 4000 || dictionary.ContainsKey(key) && !replace) return OperationResult.Fail("Invalid or duplicate localization entry");
        dictionary[key] = value; return OperationResult.Ok();
    }
    public string Text(string key, IReadOnlyDictionary<string, object?>? parameters = null)
    {
        string value = Resolve(key, CurrentLanguage, out bool found);
        if (!found) missing.Add(CurrentLanguage + ":" + key);
        if (parameters is not null) foreach (var pair in parameters) value = value.Replace("{" + pair.Key + "}", Convert.ToString(pair.Value, CultureInfo.InvariantCulture), StringComparison.Ordinal);
        return value;
    }
    public string Plural(string key, long count, IReadOnlyDictionary<string, object?>? parameters = null)
    {
        string form = CurrentLanguage == "ru" ? RussianForm(count) : count == 1 ? "one" : "other";
        var values = parameters is null ? new Dictionary<string, object?>() : new Dictionary<string, object?>(parameters, StringComparer.Ordinal); values["count"] = count;
        string specific = key + "." + form;
        if (Has(specific, CurrentLanguage) || Has(specific, FallbackLanguage)) return Text(specific, values);
        return Text(key, values);
    }
    public string FormatTime(DateTimeOffset value) => value.ToString("t", Culture());
    public string FormatDate(DateTimeOffset value) => value.ToString("d", Culture());
    public Func<string, string> Translator() => key => Text(key);
    public LocalizationReport ValidateDefaults()
    {
        var ru = dictionaries["ru"].Keys.ToHashSet(StringComparer.Ordinal); var en = dictionaries["en"].Keys.ToHashSet(StringComparer.Ordinal);
        return new(en.Where(x => !ru.Contains(x)).Order(StringComparer.Ordinal).ToArray(), ru.Where(x => !en.Contains(x)).Order(StringComparer.Ordinal).ToArray(), []);
    }
    private string Resolve(string key, string language, out bool found)
    {
        if (dictionaries.TryGetValue(language, out var dictionary) && dictionary.TryGetValue(key, out var value)) { found = true; return value; }
        if (language != FallbackLanguage && dictionaries[FallbackLanguage].TryGetValue(key, out value)) { found = false; return value; }
        found = false; return WidgetOrDashboard(key, language);
    }
    private bool Has(string key, string language) => dictionaries.TryGetValue(language, out var dictionary) && dictionary.ContainsKey(key);
    private CultureInfo Culture() => CurrentLanguage == "ru" ? CultureInfo.GetCultureInfo("ru-RU") : CultureInfo.GetCultureInfo("en-US");
    private static string RussianForm(long count)
    {
        long number = Math.Abs(count) % 100, last = number % 10; if (number is > 10 and < 20) return "many";
        return last == 1 ? "one" : last is >= 2 and <= 4 ? "few" : "many";
    }
    private static string WidgetOrDashboard(string key, string language)
    {
        string dashboard = DashboardLocalization.Translate(key, language); return dashboard;
    }
    private void RegisterDefaults()
    {
        string[] keys =
        [
            "dashboard.title", "dashboard.subtitle", "dashboard.home", "dashboard.pet", "dashboard.personality", "dashboard.emotions", "dashboard.memory", "dashboard.habits", "dashboard.animations", "dashboard.music", "dashboard.widgets", "dashboard.skills", "dashboard.scenarios", "dashboard.automation", "dashboard.reminders", "dashboard.personalization", "dashboard.performance", "dashboard.diagnostics", "dashboard.security", "dashboard.settings", "dashboard.current_goal", "dashboard.current_plan", "dashboard.visible_widgets", "dashboard.notifications", "dashboard.language", "dashboard.mode", "dashboard.animation_catalog", "dashboard.current_animation", "dashboard.evidence", "dashboard.animation_studio", "dashboard.source", "dashboard.widget_catalog", "dashboard.adapter", "dashboard.capabilities", "dashboard.widget_updates", "dashboard.offline_renders", "dashboard.subscriptions", "dashboard.network", "dashboard.desktop", "dashboard.extensions", "dashboard.owner_profile", "dashboard.decision", "dashboard.reasons",
            "personalization.profile", "personalization.pet_name", "personalization.theme", "personalization.language", "personalization.activity", "personalization.favorites", "personalization.notifications", "personalization.quick_commands", "personalization.mode",
            "emotion.energy", "emotion.joy", "emotion.curiosity", "emotion.calm", "scenario.wake", "scenario.rest", "scenario.work", "scenario.groom", "scenario.play", "scenario.explore", "music.playing", "music.stopped", "music.synthetic_adapter", "pomodoro.focus", "pomodoro.idle", "mode.quiet", "mode.work", "mode.normal", "user.present", "user.away", "brain.no_decision",
            "value.episodes", "value.preferences", "value.managed_mb", "value.errors", "value.queue"
        ];
        foreach (string language in new[] { "ru", "en" }) foreach (string key in keys) dictionaries[language][key] = WidgetOrDashboard(key, language);
        foreach (var widget in WidgetEngine.Catalog()) foreach (string language in new[] { "ru", "en" }) dictionaries[language]["widget." + widget.Id] = WidgetUiLocalization.Translate("widget." + widget.Id, language);
        Add("ru", "notification.routine", "Распорядок", "notification.reminder", "Напоминание", "notification.diagnostic", "Диагностика",
            "notification.items.one", "{count} уведомление", "notification.items.few", "{count} уведомления", "notification.items.many", "{count} уведомлений", "notification.items.other", "{count} уведомления");
        Add("en", "notification.routine", "Routine", "notification.reminder", "Reminder", "notification.diagnostic", "Diagnostics",
            "notification.items.one", "{count} notification", "notification.items.few", "{count} notifications", "notification.items.many", "{count} notifications", "notification.items.other", "{count} notifications");
    }
    private void Add(string language, params string[] pairs) { for (int i = 0; i < pairs.Length; i += 2) dictionaries[language][pairs[i]] = pairs[i + 1]; }
}
