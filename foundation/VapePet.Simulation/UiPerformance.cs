using System.Diagnostics;

namespace VapePet.Simulation;

public sealed record UiPerformanceReport(int WidgetModels, int ModelUpdates, int RenderedFrames, double ModelUpdateMs,
    double RenderMs, double ModelMicrosecondsPerUpdate, double RenderMillisecondsPerFrame, long AllocatedBytes,
    long RetainedManagedBytes, int SubscriptionsVisible, int HiddenUpdates, int HiddenFrames,
    int SubscriptionsAfterHide, int SubscriptionsAfterDelete, long ManagedBytesAfterDelete);

public static class UiPerformance
{
    public static UiPerformanceReport Measure(int updateRounds = 100, int renderRounds = 2)
    {
        updateRounds = Math.Clamp(updateRounds, 1, 1000); renderRounds = Math.Clamp(renderRounds, 1, 20);
        var simulation = new LifeSimulation(7319); simulation.Run(300);
        using var widgets = new WidgetEngine(simulation); var themes = new ThemeEngine();
        int column = 0; foreach (var descriptor in WidgetEngine.Catalog())
        { widgets.Create(descriptor.Id, 0, new(20 + column++ % 4 * 360, 20 + column / 4 * 330, descriptor.DefaultSize.Width, descriptor.DefaultSize.Height)); widgets.Show(descriptor.Id); }
        widgets.Tick(0); foreach (var descriptor in WidgetEngine.Catalog()) widgets.Render(descriptor.Id, themes.Current);
        int visibleSubscriptions = widgets.ActiveSubscriptions;
        long allocated = GC.GetAllocatedBytesForCurrentThread(); var updateWatch = Stopwatch.StartNew();
        for (int round = 0; round < updateRounds; round++) widgets.Tick((round + 1L) * 60_000);
        updateWatch.Stop(); var renderWatch = Stopwatch.StartNew(); int frames = 0;
        for (int round = 0; round < renderRounds; round++) foreach (var descriptor in WidgetEngine.Catalog()) { using var frame = new RenderFrameScope(widgets.Render(descriptor.Id, themes.Current)); frames++; }
        renderWatch.Stop(); allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        int updatesBeforeHide = widgets.TotalUpdates;
        foreach (var item in widgets.Snapshot()) widgets.Hide(item.Id);
        int hiddenUpdates = widgets.Tick(long.MaxValue / 2), hiddenFrames = widgets.RenderVisible(themes.Current).Count, subscriptionsAfterHide = widgets.ActiveSubscriptions;
        foreach (var item in widgets.Snapshot()) widgets.Close(item.Id);
        long retained = GC.GetTotalMemory(true);
        int modelUpdates = updateRounds * WidgetEngine.Catalog().Count;
        return new(WidgetEngine.Catalog().Count, modelUpdates, frames, updateWatch.Elapsed.TotalMilliseconds, renderWatch.Elapsed.TotalMilliseconds,
            updateWatch.Elapsed.TotalMilliseconds * 1000 / modelUpdates, renderWatch.Elapsed.TotalMilliseconds / frames, allocated, retained,
            visibleSubscriptions, hiddenUpdates, hiddenFrames, subscriptionsAfterHide, widgets.ActiveSubscriptions, GC.GetTotalMemory(false));
    }
    private sealed class RenderFrameScope : IDisposable
    { public RenderFrameScope(RenderFrame? frame) { } public void Dispose() { } }
}
