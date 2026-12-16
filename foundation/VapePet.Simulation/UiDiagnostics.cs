using VapePet.Core;

namespace VapePet.Simulation;

public sealed record UiIssue(string Code, string ComponentId, string Detail, string Severity = "Error");
public sealed record UiDiagnosticReport(IReadOnlyList<UiIssue> Issues, int RenderOperations, int InteractiveOperations,
    int ActiveSubscriptions, int VisibleWidgets, string FrameHash)
{ public bool Success => Issues.All(x => x.Severity != "Error"); }
public sealed record UiHarnessReport(UiDiagnosticReport Diagnostics, int NonBackgroundPixels, InteractionResult? Interaction, bool ResourcesReleased);

public sealed class UiDiagnostics
{
    public UiDiagnosticReport Analyze(UiDocument document, RenderFrame frame, DpiLevel dpi = DpiLevel.Dpi100,
        IReadOnlyList<WidgetSnapshot>? widgets = null, UiEngine? commands = null)
    {
        var issues = new List<UiIssue>(); var operations = frame.Operations.GroupBy(x => x.ComponentId, StringComparer.Ordinal).ToDictionary(x => x.Key, x => x.First(), StringComparer.Ordinal);
        var effectiveVisibility = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var root in document.Roots) Visibility(root, true, effectiveVisibility);
        foreach (var group in document.Flatten().GroupBy(x => x.Id, StringComparer.Ordinal).Where(x => x.Count() > 1)) issues.Add(new("duplicate_id", group.Key, "Component ID occurs " + group.Count() + " times"));
        foreach (var component in document.Flatten())
        {
            bool visible = effectiveVisibility.GetValueOrDefault(component.Id);
            if (component.Binding.Length > 0 && !document.State.Contains(component.Binding)) issues.Add(new("binding_error", component.Id, "Missing state key " + component.Binding));
            if (component.Interactive && visible && !operations.ContainsKey(component.Id)) issues.Add(new("invisible_active", component.Id, "Active component has no rendered hit area"));
            if (component.Command is not null && commands is not null && !commands.CanExecute(component.Command)) issues.Add(new("unavailable_command", component.Id, component.Command.Type.ToString()));
            if (!operations.TryGetValue(component.Id, out var operation)) continue;
            if (operation.Bounds.X < -.01 || operation.Bounds.Y < -.01 || operation.Bounds.Right > frame.Width + .01 || operation.Bounds.Bottom > frame.Height + .01) issues.Add(new("out_of_bounds", component.Id, operation.Bounds.ToString()));
            if (operation.TextClipped) issues.Add(new("clipped_text", component.Id, "Rendered text exceeds component bounds", "Warning"));
            if (component.Interactive && visible && (operation.HitArea.Width <= 0 || operation.HitArea.Height <= 0)) issues.Add(new("missing_hit_area", component.Id, "Empty hit area"));
            if (component.Interactive && visible && operation.HitArea != operation.Bounds) issues.Add(new("hit_render_mismatch", component.Id, "Hit area differs from render bounds"));
        }
        var interactive = frame.Operations.Where(x => x.Interactive && x.Enabled).ToArray();
        for (int i = 0; i < interactive.Length; i++) for (int j = i + 1; j < interactive.Length; j++)
        {
            var intersection = interactive[i].HitArea.Intersect(interactive[j].HitArea);
            if (intersection.Width * intersection.Height > 4) issues.Add(new("interactive_overlap", interactive[i].ComponentId + "/" + interactive[j].ComponentId, intersection.ToString()));
        }
        float scale = DpiScale.Of(dpi); int expectedWidth = (int)Math.Round(document.Width * scale), expectedHeight = (int)Math.Round(document.Height * scale);
        if (frame.Width != expectedWidth || frame.Height != expectedHeight) issues.Add(new("scaling_error", document.Id, $"Expected {expectedWidth}x{expectedHeight}, actual {frame.Width}x{frame.Height}"));
        if (widgets is not null)
        {
            foreach (var widget in widgets)
            {
                if (widget.State == WidgetLifecycle.Visible && !widget.SubscriptionActive) issues.Add(new("subscription_missing", widget.Id, "Visible widget has no data lease"));
                if (widget.State is WidgetLifecycle.Hidden or WidgetLifecycle.Disposed && widget.SubscriptionActive) issues.Add(new("subscription_leak", widget.Id, "Hidden/disposed widget retains data lease"));
                if (widget.State == WidgetLifecycle.Visible && widget.ViewRevision == 0) issues.Add(new("model_not_updated", widget.Id, "Visible widget has no rendered model"));
            }
            int visible = widgets.Count(x => x.State == WidgetLifecycle.Visible), subscriptions = widgets.Count(x => x.SubscriptionActive);
            if (visible != subscriptions) issues.Add(new("subscription_count", "widgets", $"Visible {visible}, subscriptions {subscriptions}"));
            return new(issues, frame.Operations.Count, interactive.Length, subscriptions, visible, StableHash.OfText(frame.Operations.Select(x => x.ComponentId + x.Bounds).Aggregate("", (a, b) => a + b)));
        }
        return new(issues, frame.Operations.Count, interactive.Length, 0, 0, StableHash.OfText(string.Join('|', frame.Operations.Select(x => x.ComponentId + x.Bounds))));
    }
    public UiHarnessReport Exercise(UiDocument document, UiTheme theme, DpiLevel dpi, WidgetEngine? widgets = null)
    {
        var frame = new OfflineRenderer().Render(document, theme, dpi); var diagnostics = Analyze(document, frame, dpi, widgets?.Snapshot());
        var target = frame.Operations.LastOrDefault(x => x.Interactive && x.Enabled); InteractionResult? interaction = null;
        if (target is not null)
        {
            var engine = new InteractionEngine(document); var point = target.HitArea.Center;
            engine.Process(frame, new(SyntheticPointerKind.Down, point, 0)); interaction = engine.Process(frame, new(SyntheticPointerKind.Up, point, 100));
            if (!interaction.Handled || interaction.ComponentId != target.ComponentId) diagnostics = diagnostics with { Issues = diagnostics.Issues.Concat([new UiIssue("interaction_mismatch", target.ComponentId, "Synthetic click did not hit rendered component")]).ToArray() };
        }
        bool released = true;
        if (widgets is not null)
        {
            foreach (var widget in widgets.Snapshot().Where(x => x.State == WidgetLifecycle.Visible)) widgets.Hide(widget.Id);
            released = widgets.ActiveSubscriptions == 0 && widgets.RenderVisible(theme).Count == 0;
        }
        return new(diagnostics, frame.CountNonBackgroundPixels(), interaction, released);
    }
    public static bool VerifyRestore<T>(T before, T restored) => StableHash.OfState(before) == StableHash.OfState(restored);
    private static void Visibility(UiComponent component, bool parent, Dictionary<string, bool> output)
    {
        bool visible = parent && component.Visible; output[component.Id] = visible;
        foreach (var child in component.Children) Visibility(child, visible, output);
    }
}
