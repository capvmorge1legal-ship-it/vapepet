using System.Security.Cryptography;

namespace VapePet.Simulation;

public sealed record UiEvidenceEntry(string Id, string File, int Width, int Height, int Operations, int NonBackgroundPixels,
    string ThemeId, int Dpi, string Sha256);
public sealed record UiEvidenceManifest(int Version, string Renderer, string Evidence, IReadOnlyList<UiEvidenceEntry> Files);

public static class UiEvidenceGenerator
{
    public static UiEvidenceManifest Generate(string outputDirectory)
    {
        string directory = Path.GetFullPath(outputDirectory); Directory.CreateDirectory(directory);
        var simulation = new LifeSimulation(7319); simulation.Run(300);
        simulation.Companion.AddTask("Synthetic UI task"); simulation.Companion.AddNote("Synthetic UI note", simulation.Clock.NowMs); simulation.Companion.StartTimer("focus", 25, simulation.Clock.NowMs);
        for (int i = 1; i <= 3; i++) simulation.Enqueue(new(simulation.Clock.NowMs + i * 100, "feedback_positive")); simulation.Run(4);
        var notices = new NotificationCenter { MinimumIntervalMs = 0 }; long noon = DateTimeOffset.Parse("2026-01-01T12:00:00Z").ToUnixTimeMilliseconds();
        notices.Publish("routine", "notification.routine", "rest", NotificationPriority.Normal, noon);
        notices.Publish("companion", "notification.reminder", "synthetic focus", NotificationPriority.High, noon + 1);
        notices.Publish("diagnostics", "notification.diagnostic", "0 errors", NotificationPriority.Low, noon + 2);
        var personalization = new PersonalizationEngine(); var localization = new LocalizationEngine(); var themes = new ThemeEngine();
        using var widgets = new WidgetEngine(simulation, notificationProvider: notices.DisplayLines);
        foreach (string id in new[] { "clock", "alive-monitor", "emotions", "learning-inspector", "notifications" }) { widgets.Create(id); widgets.Show(id); }
        widgets.Tick(0); var dashboard = new DashboardEngine(simulation, widgets, themes, personalization, notices.DisplayLines); var renderer = new OfflineRenderer(); var files = new List<UiEvidenceEntry>();
        void Save(string id, UiDocument document, UiTheme theme, DpiLevel dpi = DpiLevel.Dpi100)
        {
            var frame = renderer.Render(document, theme, dpi, localization.Translator()); string file = id + ".png"; string path = Path.Combine(directory, file); frame.SavePng(path);
            files.Add(new(id, "previews/" + file, frame.Width, frame.Height, frame.Operations.Count, frame.CountNonBackgroundPixels(), theme.Id, (int)dpi,
                Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant()));
        }
        Save("dashboard-main", dashboard.Build("home"), themes.Current);
        Save("widget-catalog", dashboard.Build("widgets"), themes.Current);
        Save("animation-studio", dashboard.Build("animation-studio"), themes.Current);
        Save("brain-inspector", dashboard.Build("brain-inspector"), themes.Current);
        Save("learning-inspector", dashboard.Build("learning-inspector"), themes.Current);
        Save("notification-center", dashboard.Build("notification-center"), themes.Current);
        Save("personalization", dashboard.Build("personalization"), themes.Current);
        foreach (var theme in themes.Catalog.ToArray()) Save("theme-" + theme.Id, dashboard.Build("home"), theme);
        foreach (var dpi in DpiScale.All) Save("dpi-" + (int)dpi, dashboard.Build("home"), themes.Resolve("minimal-dark"), dpi);
        if (files.Count != 20 || files.Any(x => x.NonBackgroundPixels <= 100)) throw new InvalidDataException("UI evidence generation incomplete");
        return new(1, "OfflineRenderer RGBA + PNG", "Real RenderFrame output; synthetic data; not interactive screenshots", files);
    }
}

public static class Dev3Cli
{
    public static bool Handles(string command) => command is "ui-preview" or "ui-benchmark" or "ui-diagnostics" or "ui-catalog";
    public static object Execute(string[] args)
    {
        switch (args[0])
        {
            case "ui-preview":
                if (args.Length < 2) throw new InvalidDataException("ui-preview requires an output directory"); return UiEvidenceGenerator.Generate(args[1]);
            case "ui-benchmark": return new { Command = "ui-benchmark", Report = UiPerformance.Measure() };
            case "ui-diagnostics":
            {
                var simulation = new LifeSimulation(7319); simulation.Run(300); using var widgets = new WidgetEngine(simulation); widgets.Create("alive-monitor"); widgets.Show("alive-monitor"); widgets.Tick(0);
                var dashboard = new DashboardEngine(simulation, widgets, new ThemeEngine(), new PersonalizationEngine()); var document = dashboard.Build("home");
                return new { Command = "ui-diagnostics", Report = new UiDiagnostics().Exercise(document, new ThemeEngine().Current, DpiLevel.Dpi100, widgets) };
            }
            case "ui-catalog": return new { Command = "ui-catalog", Widgets = WidgetEngine.Catalog(), Sections = DashboardEngine.Sections, Themes = ThemeEngine.BuiltIn().Select(x => new { x.Id, x.Name }), Dpi = DpiScale.All };
            default: throw new InvalidDataException("Unknown DEV3 command");
        }
    }
    public static string Usage() => "ui-preview DIR | ui-benchmark | ui-diagnostics | ui-catalog";
}
