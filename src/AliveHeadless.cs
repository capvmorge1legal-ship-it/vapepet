extern alias Foundation;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using VapePetApp.Alive;

internal static class AliveHeadless
{
    const string TestSwitch = "--alive-test";
    const string SimulateSwitch = "--alive-simulate";
    static readonly JsonSerializerOptions ReportFormat = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    record Check(string Name, string Status, string Detail);
    record Simulation(int Seed, int Events, long Processed, int Started, long Completed, long Cancelled,
        long Feedback, int Records, long VirtualSeconds, Dictionary<AliveAction, int> Activities, string Failure, string[] Trace);

    public static bool TryRun(string[] args, out int exitCode)
    {
        exitCode = 0;
        if (args.Length == 0) return false;
        bool rc22 = args[0].Equals("--rc22-tests", StringComparison.OrdinalIgnoreCase);
        bool test = rc22 || args[0].Equals(TestSwitch, StringComparison.OrdinalIgnoreCase);
        bool simulate = args[0].Equals(SimulateSwitch, StringComparison.OrdinalIgnoreCase);
        if (!test && !simulate) return false;
        exitCode = 2;
        if (!TryReportPath(args, out string output)) return true;

        try
        {
            string executable = Environment.ProcessPath;
            string sha;
            using (var binary = File.OpenRead(executable)) sha = Convert.ToHexString(SHA256.HashData(binary)).ToLowerInvariant();
            Assembly assembly = typeof(AliveHeadless).Assembly;
            var stopwatch = Stopwatch.StartNew();
            using Process process = Process.GetCurrentProcess();
            TimeSpan cpu = process.TotalProcessorTime;
            long managedHeapStart = GC.GetTotalMemory(forceFullCollection: false);
            int handlesStart = process.HandleCount;
            int threadsStart = process.Threads.Count;
            using var report = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            List<Check> checks = rc22 ? Rc22Tests(Path.GetDirectoryName(output)) :
                test ? Tests(Path.GetDirectoryName(output)) : null;
            Simulation[] simulations = simulate ? new[] { Simulate(4187), Simulate(72081), Simulate(125901) } : null;
            int pass = test ? checks.Count(check => check.Status == "PASS") : simulations.Count(run => run.Failure == null);
            int fail = test ? checks.Count - pass : simulations.Length - pass;
            process.Refresh();
            stopwatch.Stop();
            double elapsed = stopwatch.Elapsed.TotalMilliseconds;
            double cpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds;
            JsonSerializer.Serialize(report, new
            {
                schema = 1,
                command = Environment.GetCommandLineArgs(),
                executable,
                sha256 = sha,
                version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
                moduleVersionId = assembly.ManifestModule.ModuleVersionId,
                startedUtc = DateTime.UtcNow - stopwatch.Elapsed,
                suite = rc22 ? "RC2.2 command queue and updater" : test ? "ALIVE Evolution + RC2 regression headless tests" : "ALIVE RC2 deterministic life simulation",
                sandbox = "Dedicated temporary data beside the supplied report, no app startup",
                pass,
                fail,
                notTested = new[] { "Live WinForms interaction and desktop presentation", "WASAPI endpoints and actual music", "Hotkeys and clipboard",
                    "Browser bridge", "Microphone and voice", "External providers and Windows actions", "Interactive performance" },
                metrics = new { elapsedMs = elapsed, cpuMs, logicalProcessors = Environment.ProcessorCount,
                    cpuPercentOfMachineCapacity = elapsed > 0 ? 100 * cpuMs / elapsed / Environment.ProcessorCount : 0,
                    workingSetBytes = process.WorkingSet64, peakWorkingSetBytes = process.PeakWorkingSet64,
                    managedHeapStart, managedHeapEnd = GC.GetTotalMemory(forceFullCollection: false),
                    handlesStart, handlesEnd = process.HandleCount, threadsStart, threadsEnd = process.Threads.Count },
                checks,
                simulations
            }, ReportFormat);
            exitCode = fail == 0 ? 0 : 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Console.Error.WriteLine(ex.Message);
        }
        return true;
    }

    internal static int AlphaSafety()
    {
        const string name = "twin.json";
        var primary = Rc2Profile.PathIn("checkpoint",name);
        var backup = Rc2Profile.PathIn("backup",name+".bak");
        var report = Rc2Profile.PathIn("logs","safety.json");
        if (File.Exists(primary) || File.Exists(backup) || File.Exists(report)) return 4;
        var store = Rc2Profile.Checkpoints();
        var twin = new Foundation::VapePet.Simulation.DigitalTwin();
        string[] paths = [primary,backup,Rc2Profile.PathIn("temporary","checkpoint"),
            Rc2Profile.DataPath("VapePet.txt"),Rc2Profile.DataPath("VapePet_alive_memory.json"),
            report,Rc2Profile.PathIn("locks","writer.lock")];
        if (paths.Select(Path.GetDirectoryName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != 7) return 5;
        int Wire() => JsonDocument.Parse(File.ReadAllBytes(primary)).RootElement.GetProperty("Version").GetInt32();
        if (!store.Save(twin.CreateDocument()).Success || Wire()!=3 || store.Load()?.PendingInputs?.Length!=0) return 6;

        var rng = new Random(19872);
        string Payload(int length) => string.Create(length,rng,static (span,r) =>
        {
            for (int i=0;i<span.Length;i++)
            {
                int value=r.Next(0x0800,0xF800);
                span[i]=(char)(value>=0xD800 ? value+0x800 : value);
            }
        });
        for (int i=0;i<128;i++) if (!twin.Life.Companion.AddNote(Payload(2000),0).Success) return 7;
        for (int i=0;i<64;i++) if (!twin.Life.Companion.AddTask(Payload(500)).Success) return 7;
        for (int i=0;i<16;i++) twin.Life.Enqueue(new(1000+i,"diagnostic",Payload(32660)),false);
        twin.Life.Enqueue(new(1020,"diagnostic",Payload(470)),false);
        var expected=twin.CreateDocument();
        if (!store.Save(expected).Success || Wire()!=4 || !File.Exists(backup) ||
            !expected.PendingInputs.SequenceEqual(store.Load()?.PendingInputs ?? [])) return 8;
        var bytes=File.ReadAllBytes(primary);
        using (File.Open(backup,FileMode.Open,FileAccess.Read,FileShare.None))
            if (store.Save(expected).Success) return 9;
        if (!bytes.AsSpan().SequenceEqual(File.ReadAllBytes(primary))) return 10;
        File.WriteAllText(primary,"{broken");
        if (store.Load()?.PendingInputs?.Length!=0 || store.Status!="Recovered") return 11;
        if (!store.Save(expected).Success || Wire()!=4) return 12;

        var childStart = new ProcessStartInfo(Environment.ProcessPath){UseShellExecute=false,CreateNoWindow=true};
        childStart.ArgumentList.Add("--alpha-safety");
        childStart.ArgumentList.Add(Rc2Profile.DirectoryPath);
        using var child=Process.Start(childStart);
        if (!child.WaitForExit(10000) || child.ExitCode!=3) return 13;
        File.WriteAllText(report,JsonSerializer.Serialize(new
        {
            Passed=true,Paths=paths,Formats=new[]{3,4},Pending=17,Recovered=true,
            WriteFailurePreserved=true,SecondWriterExit=child.ExitCode
        },ReportFormat));
        return 0;
    }

    internal static int AlphaIntegration()
    {
        const string output = "integration.json";
        var report=Rc2Profile.PathIn("logs",output);
        if (File.Exists(report) || File.Exists(Rc2Profile.PathIn("checkpoint","twin.json"))) return 4;
        var checks=new List<Check>();
        using Process process=Process.GetCurrentProcess();
        var stopwatch=Stopwatch.StartNew();
        var startCpu=process.TotalProcessorTime;
        var metrics=new Dictionary<string,object>();
        void Run(string name,Action check)
        {
            try { check(); checks.Add(new(name,"PASS",null)); }
            catch(Exception ex){ checks.Add(new(name,"FAIL",ex.ToString())); }
        }

        AnimationContext Context()=>new(AlivePersonality.Curious,AliveMode.Autonomous,new(.7f,.6f,.6f,.6f),
            2,false,false,0,0,Walking:false,GaitTick:0);
        var renderer=new AnimationScheduler(4187);
        using var frame=new System.Drawing.Bitmap(64,64,System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using var raster=System.Drawing.Graphics.FromImage(frame);
        using var glyph=new System.Drawing.SolidBrush(System.Drawing.Color.Orange);
        var presentedRuns=new HashSet<long>();
        void Draw(VapePet.AlphaSession session)
        {
            var sample=session.Renderer.Sample(1);
            if (sample.RunId==0) return;
            // Exercise the actual RC1 pose and receipt adapter using an offscreen GDI surface.
            raster.Clear(System.Drawing.Color.Transparent);
            var position=new System.Drawing.PointF(32+sample.Pose.BodyX,32+sample.Pose.BodyY);
            raster.FillEllipse(glyph,position.X-7,position.Y-7,14,14);
            raster.Flush();
            if (frame.GetPixel(Math.Clamp((int)position.X,0,63),Math.Clamp((int)position.Y,0,63)).A==0) return;
            presentedRuns.Add(sample.RunId);
            session.Host.Presented(sample,Foundation::VapePet.Core.ExecutionEvidence.Simulated);
        }

        var store=Rc2Profile.Checkpoints();
        using (var session=new VapePet.AlphaSession(store,renderer,Context,Foundation::VapePet.Intelligence.PersonalityPreset.Curious))
        {
            var life=session.Life;
            Run("Minimal composition and extension isolation",()=>
            {
                Require(life.Skills.Catalog.Count==8 && !life.Skills.Contains("focus.prepare"),"Package skill activated");
                Require(!session.Command("extension.activate productivity.pack").Success,"Extension command succeeded");
                life.Enqueue(new(life.Clock.NowMs,"extension.activate","productivity.pack"));
                Require(!life.Bus.Publish(life.Bus.Create(700000,life.Clock.NowMs,Foundation::VapePet.Core.EventKind.ScenarioRequested,
                    60,1,Foundation::VapePet.Core.EventSource.Manual,"productivity.pack")),"Extension event accepted");
            });
            Run("Autonomous decision through RC1 renderer and receipts",()=>
            {
                for (int i=0;i<800 && life.Scheduler.CompletedPlans==0;i++) { session.Step(); Draw(session); }
                Require(life.Decisions>0 && life.Scheduler.CompletedPlans>0 && session.Director.Completed>0 &&
                    session.Director.Completed==renderer.Completed && presentedRuns.Count>=session.Director.Completed &&
                    life.Bus.Snapshot().Journal.Any(item=>item.Kind==Foundation::VapePet.Core.EventKind.AnimationCompleted &&
                        item.Payload.EndsWith("|Simulated",StringComparison.Ordinal)), "No complete offscreen animation chain");
                metrics["Autonomous"]=new { life.Decisions,life.Scheduler.CompletedPlans,session.Director.Completed,
                    DistinctRenderedRuns=presentedRuns.Count };
            });
            Run("Owner command and manual run",()=>
            {
                Require(session.Command("Кот, включи тихий режим").Success,"Quiet command failed");
                session.Step();
                Require(life.Companion.State.QuietMode,"Quiet command never applied");
                int done=life.Scheduler.CompletedPlans;
                session.Input("interact","synthetic click");
                for (int i=0;i<160&&life.Scheduler.CompletedPlans==done;i++) { session.Step(); Draw(session); }
                Require(life.ManualStarts>0 && life.Scheduler.CompletedPlans>done && renderer.ManualCompleted>0,"Manual run missing");
            });
            Run("Missing and stale frames cannot complete a run",()=>
            {
                int completed=session.Director.Completed;
                int cancelled=session.Director.Cancelled;
                Require(session.Preview("curious"),"Preview proposal refused");
                session.Step();
                var stale=renderer.Sample(1);
                for (int i=0;i<70;i++) session.Step();
                Require(session.Director.Completed==completed && session.Director.Cancelled>cancelled,"Missing frames reported completion");
                Require(session.Preview("purr"),"Second preview refused");
                session.Step();
                session.Host.Presented(stale,Foundation::VapePet.Core.ExecutionEvidence.Simulated);
                Require(session.Director.Snapshot().PresentedFrames==0,"Stale frame accepted");
                session.Stop("synthetic stop");
                Require(!renderer.Active,"Renderer remained active");
            });
            Run("Monitor reads the active Brain and scheduler",()=>
            {
                Require(session.Preview("look_around"),"Monitor fixture refused");
                session.Step();
                var snapshot=VapePet.AlphaMonitor(session,process.WorkingSet64,-1);
                Require(snapshot.Plan==life.Scheduler.Current?.Id && snapshot.DirectorState==session.Director.Current?.State.ToString() &&
                    snapshot.Energy==life.Emotions.Energy && snapshot.Joy==life.Emotions.Joy &&
                    snapshot.Personality=="Curious" && snapshot.RssBytes>0,"Monitor projection diverges");
                metrics["Monitor"]=snapshot;
                session.Stop("monitor fixture");
            });
            Run("UI commands reach Companion, Router, tasks and text toolkit",()=>
            {
                Require(session.Local("note","заметка Alpha 2").Success &&
                    life.Companion.State.Notes.Any(n=>n.Text=="заметка Alpha 2"),"Note binding");
                Require(session.Local("task","проверить панель").Success,"Task create");
                var task=life.Companion.State.Tasks.Single(t=>t.Text=="проверить панель");
                Require(session.Local("complete",task.Id).Success && task.Completed,"Task completion");
                Require(session.Local("timer","5").Success && life.Companion.State.Timers.Any(t=>t.DueAtMs-life.Clock.NowMs==300000),
                    "Timer did not use skill");
                string id=life.Companion.State.Timers.Last().Id;
                Require(session.Local("cancel-timer",id).Success && !life.Companion.State.Timers.Any(t=>t.Id==id),"Timer cancel");
                Require(session.Local("focus","on").Success && life.Companion.State.QuietMode,"Focus on");
                Require(session.Local("focus","off").Success && !life.Companion.State.QuietMode,"Focus off");
                Require(session.Local("activity","4").Success && life.Companion.State.Activity==4,"Activity binding");
                Require(session.Local("personality","Calm").Success && life.Personality.Preset==
                    Foundation::VapePet.Intelligence.PersonalityPreset.Calm,"Personality binding");
                Require(VapePet.AlphaSession.Transform("trim-spaces","  один   два  ")=="один два","Text result");
                Require(session.Local("scenario","groom").Success && life.Scheduler.Current?.Id=="groom_sequence","Manual scenario binding");
                session.Stop("Alpha 2 UI probe");
                session.Local("personality","Curious");
            });
            Run("Autonomy settings govern the existing scheduler",()=>
            {
                session.ConfigureAutonomy(false,2,2);
                int before=life.Decisions;
                for(int i=0;i<200;i++)session.Step();
                Require(life.Decisions==before,"Brain started independently with autonomy disabled");
                session.Input("interact","autonomy probe");
                session.Step();
                Require(life.Scheduler.Current?.Id=="manual_interaction","Manual input suppressed");
                session.Stop("policy probe");
                session.ConfigureAutonomy(true,1,0);
                long remaining=life.CaptureTwinState().NextAutonomousMs-life.Clock.NowMs;
                session.ConfigureAutonomy(true,0,0);
                Require(remaining>0 && life.CaptureTwinState().NextAutonomousMs-life.Clock.NowMs==remaining*2,
                    "Frequency did not change the existing decision deadline");
                session.ConfigureAutonomy(true,1,0);
                for(int i=0;i<500;i++)session.Step();
                Require(life.Decisions==before,"Independence ignored time since manual contact");
                session.ConfigureAutonomy(true,2,2);
                for(int i=0;i<400 && life.Decisions==before;i++) { session.Step(); Draw(session); }
                Require(life.Decisions>before,"Autonomy did not resume");
                session.Stop("policy probe end");
            });
            Run("Intensity changes the RC1 pose and CPU uses a sampled interval",()=>
            {
                var low=new AnimationScheduler(93);
                var high=new AnimationScheduler(93);
                var context=Context();
                Require(low.StartAlpha("full_stretch",context with {Activity=0},AnimationOrigin.Manual,40) &&
                    high.StartAlpha("full_stretch",context with {Activity=4},AnimationOrigin.Manual,40),"Intensity fixture");
                for(int i=0;i<18;i++)
                {
                    low.Tick(context with {Activity=0});
                    high.Tick(context with {Activity=4});
                }
                Require(low.Frame!=high.Frame && VapePet.CpuPercent(1000,TimeSpan.FromMilliseconds(200),4)==5 &&
                    VapePet.CpuPercent(0,TimeSpan.Zero,4)==-1,"Pose or CPU sample did not differ");
            });
            Run("Renderer history and evidence remain distinct from errors",()=>
            {
                var snapshot=VapePet.AlphaMonitor(session,process.WorkingSet64,-1);
                Require(snapshot.AnimationCompleted>0 && snapshot.AnimationHistory.Length>0 &&
                    snapshot.AnimationEvidence.Any(e=>e.EndsWith("|Simulated",StringComparison.Ordinal)) &&
                    !snapshot.AnimationEvidence.Any(e=>e.EndsWith("|Live",StringComparison.Ordinal)),
                    "Completed receipts missing or incorrectly labelled");
            });
            Run("Dock bounds, saved positions and offline previews at 100/125/150 percent",()=>
            {
                foreach(int dpi in new[]{100,125,150})
                {
                    var area=new System.Drawing.Rectangle(-1600,0,1600,900);
                    var sizes=new[]{112,98,120,268}.Select(height=>new System.Drawing.Size(248*dpi/100,height*dpi/100)).ToArray();
                    var positions=VapePet.DockWidgets(area,sizes,12*dpi/100);
                    var boxes=positions.Select((position,index)=>new System.Drawing.Rectangle(position,sizes[index])).ToArray();
                    for(int i=0;i<boxes.Length;i++)
                        Require(area.Contains(boxes[i]) && !boxes.Take(i).Any(box=>box.IntersectsWith(boxes[i])),"Dock bounds overlap");
                    var old=new System.Drawing.Point(2000,-500);
                    string temporarySettings=Rc2Profile.PathIn("settings","layout-test.txt");
                    Rc2Profile.SaveSettingsText("layout-test.txt",VapePet.WidgetPoint(old));
                    Require(VapePet.ParseWidgetPoint(File.ReadAllText(temporarySettings))==old,"Persisted placement changed");
                    Require(VapePet.ParseWidgetPoint(VapePet.WidgetPoint(old))==old &&
                        area.Contains(new System.Drawing.Rectangle(VapePet.FitWidget(area,old,sizes[0]),sizes[0])),
                        "Relayout or coordinate persistence failed");
                    VapePet.RenderAlphaPreview(session,dpi,Rc2Profile.PathIn("logs",$"alpha2-{dpi}.png"));
                }
            });
            session.Input("note","restored Alpha note");
        }

        Run("Disposal saves pending work and releases renderer",()=>
        {
            Require(!renderer.Active,"Renderer not released");
            var document=store.Load();
            Require(document!=null && document.PendingInputs.Any(x=>x.Payload=="restored Alpha note"),"Pending input not saved");
        });
        Run("Restore and Shadow isolate the real adapter",()=>
        {
            using var shadow=new VapePet.AlphaSession(store,new AnimationScheduler(4187),Context,
                Foundation::VapePet.Intelligence.PersonalityPreset.Balanced,shadow:true);
            shadow.Step();
            Require(shadow.Life.Companion.State.Notes.Any(n=>n.Text=="restored Alpha note") &&
                shadow.Life.Personality.Preset==Foundation::VapePet.Intelligence.PersonalityPreset.Curious &&
                shadow.Life.Skills.Catalog.Count==8 && shadow.Life.Companion.State.Activity==4 &&
                shadow.Life.Companion.State.Tasks.Any(t=>t.Completed && t.Text=="проверить панель"),"Restore diverged");
            shadow.Input("interact");
            shadow.Step();
            Require(shadow.Director.ShadowProposals>0 && shadow.Host.SubmitCount==0 && shadow.Host.CancelCount==0 &&
                shadow.Host.PollCount==0,"Shadow controlled the host");
        });

        stopwatch.Stop();
        process.Refresh();
        var cpu=(process.TotalProcessorTime-startCpu).TotalMilliseconds;
        using var executable=File.OpenRead(Environment.ProcessPath);
        int failed=checks.Count(c=>c.Status=="FAIL");
        File.WriteAllText(report,JsonSerializer.Serialize(new
        {
            pass=checks.Count-failed,fail=failed,checks,metrics,sha256=Convert.ToHexString(SHA256.HashData(executable)).ToLowerInvariant(),
            elapsedMs=stopwatch.Elapsed.TotalMilliseconds,cpuMs=cpu,workingSetBytes=process.WorkingSet64,
            peakWorkingSetBytes=process.PeakWorkingSet64,evidence="Simulated / offscreen GDI"
        },ReportFormat));
        return failed==0 ? 0 : 1;
    }

    static bool TryReportPath(string[] args, out string path)
    {
        path = null;
        return args.Length == 2 && Rc2Profile.TryAbsolutePath(args[1], out path) &&
            string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase);
    }

    static List<Check> Tests(string parent)
    {
        var checks = new List<Check>();
        string directory = Path.Combine(parent, ".alive-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            void Run(string name, Action test)
            {
                try { test(); checks.Add(new(name, "PASS", null)); }
                catch (Exception ex) { checks.Add(new(name, "FAIL", $"{ex.GetType().Name}: {ex.Message}")); }
            }

            Run("Context and priority of simultaneous signals", () =>
            {
                var world = new AliveWorld(0, 900, true, true, true, true, true, true);
                Require(world.Priority == AlivePriority.System, "system must win");
                world = world with { SystemHold = false };
                Require(world.Priority == AlivePriority.Drag, "drag must win against menu, scene and music");
                world = world with { Drag = false };
                Require(world.Priority == AlivePriority.Menu, "menu must win against scene and music");
                world = world with { Menu = false };
                Require(world.Priority == AlivePriority.Scene, "scene must win against music");
                world = world with { Scene = false };
                Require(world.Context == AliveContext.Music && world.Priority == AlivePriority.Music, "music missing");
                Require((world with { Music = false }).Context == AliveContext.Working, "working missing");
                Require((world with { Music = false, Working = false }).Context == AliveContext.Away, "away missing");
                Require((world with { Music = false, Working = false, IdleSeconds = 0 }).Context == AliveContext.Night, "night missing");
            });
            Run("Cancel once, clear pending steps and resume", () =>
            {
                var brain = new AliveBrain(4187);
                var world = new AliveWorld(12, 0, false, false, false, false, false, false);
                brain.Advance(world, AliveMode.Autonomous, AlivePersonality.Balanced, false);
                Require(brain.State.Remaining > 0, "missing initial decision");
                brain.Interrupt(AlivePriority.Drag, AliveContext.Interrupted);
                brain.Interrupt(AlivePriority.Drag, AliveContext.Interrupted);
                Require(brain.Cancelled == 1 && brain.State.Next == null && brain.State.Remaining == 0, "cancel did not clear plan");
                brain.Advance(world, AliveMode.Autonomous, AlivePersonality.Balanced, false);
                Require(brain.State.Remaining > 0, "did not resume");
            });
            Run("Manual and quiet modes suppress autonomous actions", () =>
            {
                var brain = new AliveBrain(4187);
                brain.Advance(default, AliveMode.Manual, AlivePersonality.Balanced, false);
                Require(brain.State.Remaining == 0, "manual scheduled an action");
                brain.Advance(default, AliveMode.DoNotDisturb, AlivePersonality.Curious, false);
                Require(brain.State.Remaining == 0, "quiet scheduled an action");
            });
            Run("Personality changes action choices", () =>
            {
                int Count(AlivePersonality personality)
                {
                    var brain = new AliveBrain(4187);
                    var world = new AliveWorld(12, 15, false, false, false, false, false, false);
                    int moving = 0;
                    for (int tick = 0; tick < 2400; tick++)
                    {
                        brain.Advance(world, AliveMode.Autonomous, personality, false);
                        if (brain.State.Action is AliveAction.Walk or AliveAction.Explore) moving++;
                    }
                    return moving;
                }
                Require(Count(AlivePersonality.Curious) > Count(AlivePersonality.Calm) + 60, "personality difference was too small");
            });
            Run("Same seed replays decisions, feedback and completion exactly", () =>
            {
                (AliveBrain Brain, AliveDecision[] Decisions) Replay(int seed)
                {
                    var brain = new AliveBrain(seed);
                    var decisions = new AliveDecision[360];
                    for (int step = 0; step < decisions.Length; step++)
                    {
                        var world = new AliveWorld(13 + step / 200, step % 90, false, step % 60 is >= 51 and <= 56,
                            false, step % 60 == 33, false, false);
                        var signal = step % 9 == 0 ? AliveSignal.Positive : AliveSignal.None;
                        brain.Advance(world, AliveMode.Autonomous, AlivePersonality.Curious, true, signal);
                        decisions[step] = brain.State;
                    }
                    return (brain, decisions);
                }
                var first = Replay(4187);
                var same = Replay(4187);
                var different = Replay(4188);
                Require(first.Decisions.SequenceEqual(same.Decisions) &&
                    first.Brain.History().SequenceEqual(same.Brain.History()) &&
                    first.Brain.Feedback == 40 && same.Brain.Feedback == 40 &&
                    first.Brain.Completed > 0 && first.Brain.Completed == same.Brain.Completed &&
                    first.Brain.Cancelled == same.Brain.Cancelled &&
                    first.Brain.CaptureMemory().Preferences.SequenceEqual(same.Brain.CaptureMemory().Preferences),
                    "same-seed replay diverged");
                Require(!first.Decisions.SequenceEqual(different.Decisions), "control seed did not exercise variable decisions");
            });
            Run("Observed movement completion issues one response", () =>
            {
                var brain = new AliveBrain(4187);
                var world = new AliveWorld(12, 0, false, false, false, false, false, false);
                for (int n = 0; n < 100 && brain.State.Action is not (AliveAction.Walk or AliveAction.Explore); n++)
                    brain.Advance(world, AliveMode.Active, AlivePersonality.Curious, false);
                var action = brain.State.Action;
                Require(action is AliveAction.Walk or AliveAction.Explore, "seed did not reach movement");
                long completed = brain.Completed;
                brain.Advance(world, AliveMode.Active, AlivePersonality.Curious, false, observedEnd: action);
                Require(brain.Completed == completed + 1, "arrival did not complete just once");
            });
            Run("Bounded emotion response and recovery", () =>
            {
                var brain = new AliveBrain(4187);
                float initial = brain.Emotion.Joy;
                brain.Advance(default, AliveMode.Manual, AlivePersonality.Balanced, false, AliveSignal.Positive);
                Require(brain.Emotion.Joy > initial && brain.Emotion.Joy < initial + .06f, "response is missing or abrupt");
                for (int i = 0; i < 300; i++) brain.Advance(default, AliveMode.Manual, AlivePersonality.Balanced, false);
                Require(Math.Abs(brain.Emotion.Joy - initial) < .001f, "joy did not recover");
            });
            Run("Feedback learning is opt-in and bounded", () =>
            {
                var brain = new AliveBrain(4187);
                for (int i = 0; i < 25; i++) brain.Advance(default, AliveMode.Active, AlivePersonality.Curious, false);
                for (int i = 0; i < 30; i++) brain.Advance(default, AliveMode.Active, AlivePersonality.Curious, false, AliveSignal.Positive);
                Require(brain.CaptureMemory().Preferences.All(x => x == 0), "opt-out stored a preference");
                for (int i = 0; i < 50; i++) brain.Advance(default, AliveMode.Active, AlivePersonality.Curious, true, AliveSignal.Positive);
                var memory = brain.CaptureMemory();
                Require(brain.Feedback == 80 && memory.Preferences.Any(x => x > 0) &&
                    memory.Preferences.All(x => x is >= -.25f and <= .25f), "feedback was dropped or unbounded");
            });
            Run("Memory round trip, backup recovery and reset", () =>
            {
                string path = Path.Combine(directory, "memory.json");
                var memory = new AliveMemory(path);
                Require(memory.Load() == null && memory.Status == "Empty", "fresh memory must be empty");
                Require(memory.Save(new() { Completed = 17, Joy = .73f }) && memory.Save(new() { Completed = 34 }), "save failed");
                Require(new AliveMemory(path).Load()?.Completed == 34, "latest state did not survive reload");
                File.WriteAllText(path, "{broken");
                Require(memory.Load()?.Completed == 17 && memory.Status == "Recovered", "backup recovery failed");
                Require(memory.Save(new() { Completed = 53 }), "resave after recovery failed");
                Require(new AliveMemory(path).Load()?.Completed == 53, "resaved memory did not reload");
                Require(memory.Reset() && !File.Exists(path) && !File.Exists(path + ".bak"), "reset was incomplete");
            });
            Run("Memory refuses to overwrite a newer schema", () =>
            {
                string path = Path.Combine(directory, "newer.json");
                const string future = "{\"Version\":999,\"Completed\":{\"session\":42},\"Preferences\":{\"walk\":1}}";
                File.WriteAllText(path, future);
                var memory = new AliveMemory(path);
                Require(memory.Load() == null && memory.Status == "UnsupportedVersion", "newer schema read was not flagged");
                Require(!memory.Save(new()) && File.ReadAllText(path) == future, "newer schema was overwritten");
            });
            Run("Oversized corrupt memory is bounded", () =>
            {
                string path = Path.Combine(directory, "oversize.json");
                File.WriteAllText(path, new string('x', 90_000));
                var memory = new AliveMemory(path);
                Require(memory.Load() == null && memory.Status == "Invalid", "oversized memory was accepted");
            });
            Run("VP-012 English to Russian and reverse", () =>
            {
                Require(KeyboardLayout.ConvertSelection("ghbdtn") == "привет", "EN to RU conversion");
                Require(KeyboardLayout.ConvertSelection("руддщ") == "hello", "RU to EN conversion");
            });
            Run("VP-012 preserves mixed and non-letter text", () =>
            {
                foreach (string input in new[] { null, "", "hello привет", "123 !?", "hello café" })
                    Require(KeyboardLayout.ConvertSelection(input) == input, "no-op input was changed");
            });
            Run("VP-012 exact selection replacement and stale text rejection", () =>
            {
                Require(KeyboardLayout.TryReplaceExactSelection("x ghbdtn y", "x ghbdtn y", "x ", "ghbdtn", " y", "привет",
                    out string corrected) && corrected == "x привет y", "exact change failed");
                Require(!KeyboardLayout.TryReplaceExactSelection("changed", "x ghbdtn y", "x ", "ghbdtn", " y", "привет",
                    out _), "stale document accepted");
            });
            Run("BPM confidence, silence expiry and reset", () =>
            {
                var tempo = new MusicTempo();
                for (int i = 0; i < 10; i++) tempo.Observe(1000 + i * 500 + i % 2 * 15);
                MusicTempoFrame estimate = tempo.Read(5600);
                Require(Math.Abs(estimate.Bpm - 120) < 3 && estimate.Confidence > .8f, "steady onsets did not converge");
                Require(tempo.Read(9000).Bpm == 0, "stale rhythm was accepted");
                tempo.Reset();
                Require(tempo.Read(5600).Bpm == 0, "reset retained history");
            });
            Run("BPM known 60 BPM input does not double", () =>
            {
                var tempo = new MusicTempo();
                for (int i = 0; i < 12; i++) tempo.Observe(1000 + i * 1000);
                MusicTempoFrame estimate = tempo.Read(12500);
                Require(Math.Abs(estimate.Bpm - 60) < 2 && estimate.Confidence > .8f,
                    $"60 BPM input produced {estimate.Bpm:0.0} BPM, confidence {estimate.Confidence:0.00}");
            });
            Run("BPM rejects inconsistent onsets", () =>
            {
                var tempo = new MusicTempo();
                long time = 1000;
                foreach (int gap in new[] { 0, 280, 390, 520, 670, 790, 890, 1030, 1160 }) tempo.Observe(time += gap);
                Require(tempo.Read(time).Bpm == 0, "inconsistent onsets yielded a confident tempo");
            });
            Run("VP-011 PCM frequency bands and silence", TestPcm);
            Run("VP-011 PCM beat detection and tempo", TestPcmBeat);
            Run("VP-011 batched PCM uses one stable timestamp per onset", TestBatchedOnset);
            Run("EVO catalog has unique, scheduled and visibly parameterized animations", () =>
            {
                Require(AnimationCatalog.Items.Length >= 15, "insufficient base animation catalog");
                Require(AnimationCatalog.Items.Select(item => item.Id).Distinct().Count() == AnimationCatalog.Items.Length,
                    "duplicate animation ID");
                foreach (AnimationDefinition item in AnimationCatalog.Items)
                {
                    Require(item.Duration >= 20 && item.Cooldown >= 0 && !string.IsNullOrWhiteSpace(item.Title),
                        "invalid definition " + item.Id);
                    AnimationPose pose = AnimationCatalog.Evaluate(item.Id, .37f, .9f, .4f, 100);
                    Require(pose != default && !pose.ToString().Contains("NaN", StringComparison.Ordinal),
                        "empty or invalid visual pose " + item.Id);
                }
                foreach (AliveAction action in Enum.GetValues<AliveAction>())
                    Require(AnimationCatalog.Items.Any(item => item.Action == action && item.Category != AnimationCategory.Music),
                        "ALIVE action has no visual mapping: " + action);
            });
            Run("EVO every animation traverses its full lifecycle exactly once", () =>
            {
                foreach (AnimationDefinition item in AnimationCatalog.Items)
                {
                    var scheduler = new AnimationScheduler(1000 + item.Id.Length);
                    AnimationOrigin source = item.Category == AnimationCategory.Music ? AnimationOrigin.Music : AnimationOrigin.Autonomous;
                    Require(scheduler.Start(item.Id, new AnimationContext(AlivePersonality.Balanced, AliveMode.Autonomous,
                        new AliveEmotion(.8f, .6f, .6f, .6f), 2, false, false), source), "start rejected " + item.Id);
                    var phases = new HashSet<AnimationPhase>();
                    for (int i = 0; i < 1000 && scheduler.Active; i++)
                    {
                        scheduler.Tick(new AnimationContext(AlivePersonality.Balanced, AliveMode.Autonomous,
                            new AliveEmotion(.8f, .6f, .6f, .6f), 2, false, false, i * .1f));
                        scheduler.AcknowledgePresented(scheduler.Sample(1));
                        phases.Add(scheduler.Phase);
                    }
                    Require(!scheduler.Active && scheduler.Completed == 1 && scheduler.Started == 1,
                        "animation did not complete exactly once " + item.Id);
                    Require(phases.Contains(AnimationPhase.Prepare) && phases.Contains(AnimationPhase.Perform) &&
                        phases.Contains(AnimationPhase.Finish), "missing visible phase " + item.Id);
                    if (source == AnimationOrigin.Autonomous)
                        Require(scheduler.AutonomousCompleted == 1 && scheduler.PendingCompletion?.Action == item.Action &&
                            phases.Contains(AnimationPhase.Recovery), "completion or recovery mismatch " + item.Id);
                    else Require(scheduler.MusicCycles == 1 && scheduler.PendingCompletion == null,
                        "music cycle leaked into autonomous completion " + item.Id);
                }
            });
            Run("EVO completion waits for visual end and ALIVE acknowledges it once", () =>
            {
                var brain = new AliveBrain(4187);
                var world = new AliveWorld(12, 0, false, false, false, false, false, false);
                brain.Advance(world, AliveMode.Autonomous, AlivePersonality.Balanced, false);
                var scheduler = new AnimationScheduler(9182);
                Require(scheduler.StartAction(brain.State.Action, new AnimationContext(AlivePersonality.Balanced,
                    AliveMode.Autonomous, brain.Emotion, 2, false, false), null), "no visual for brain decision");
                long runId = scheduler.RunId;
                bool completedBeforeVisual = false;
                for (int step = 1; step < 1000 && brain.Completed == 0; step++)
                {
                    scheduler.Tick(new AnimationContext(AlivePersonality.Balanced, AliveMode.Autonomous,
                        brain.Emotion, 2, false, false));
                    scheduler.AcknowledgePresented(scheduler.Sample(1));
                    if (step % 30 == 0)
                    {
                        AnimationCompletion? receipt = scheduler.PendingCompletion;
                        AliveAction? end = receipt?.RunId == runId && receipt?.Action == brain.State.Action ? receipt?.Action : null;
                        brain.Advance(world, AliveMode.Autonomous, AlivePersonality.Balanced, false,
                            observedEnd: end, visualHold: scheduler.Active);
                        if (end != null) scheduler.ConsumeCompletion(runId);
                    }
                    if (!scheduler.Active && scheduler.Completed == 0) completedBeforeVisual = brain.Completed > 0;
                }
                Require(!completedBeforeVisual && brain.Completed == 1 && scheduler.AutonomousCompleted == 1,
                    "brain completed before the visual cycle or acknowledged it more than once");
                long completed = brain.Completed;
                brain.Advance(world, AliveMode.Autonomous, AlivePersonality.Balanced, false, visualHold: false);
                Require(brain.Completed == completed, "visual completion was consumed twice");
            });
            Run("EVO cancel, skip and manual preview keep separate outcomes", () =>
            {
                var scheduler = new AnimationScheduler(42);
                var context = new AnimationContext(AlivePersonality.Balanced, AliveMode.Autonomous,
                    new AliveEmotion(.8f, .6f, .6f, .6f), 2, false, false);
                scheduler.Start("groom_face", context, AnimationOrigin.Autonomous);
                for (int i = 0; i < 20; i++) scheduler.Tick(context);
                scheduler.Cancel("test interruption");
                for (int i = 0; i < 1000 && scheduler.Active; i++) scheduler.Tick(context);
                Require(scheduler.Cancelled == 1 && scheduler.Completed == 0 && scheduler.PendingCompletion == null &&
                    scheduler.LastCancelReason == "test interruption", "cancel was counted as completion");
                var disabled = new HashSet<string>(AnimationCatalog.Items.Select(item => item.Id));
                Require(!scheduler.StartAction(AliveAction.Rest, context, disabled) && scheduler.Skipped == 1,
                    "disabled animation was not skipped");
                Require(scheduler.Start("joy", context, AnimationOrigin.Manual), "manual preview rejected");
                DrivePresentation(scheduler, context);
                Require(scheduler.ManualCompleted == 1 && scheduler.AutonomousCompleted == 0 &&
                    scheduler.PendingCompletion == null, "manual preview contaminated autonomous statistics");
            });
            Run("EVO priority, recency and bounded diagnostics", () =>
            {
                var scheduler = new AnimationScheduler(77);
                var context = new AnimationContext(AlivePersonality.Balanced, AliveMode.Autonomous,
                    new AliveEmotion(.8f, .6f, .6f, .6f), 2, false, false);
                scheduler.Start("joy", context, AnimationOrigin.Manual);
                Require(!scheduler.Start("groom_face", context, AnimationOrigin.Manual) && scheduler.CurrentId == "joy" &&
                    scheduler.Skipped == 1, "lower priority replaced the active animation");
                scheduler.StopManual();
                for (int i = 0; i < 1000 && scheduler.Active; i++) scheduler.Tick(context);
                for (int i = 0; i < 70; i++)
                {
                    scheduler.Start("surprise", context, AnimationOrigin.Manual);
                    DrivePresentation(scheduler, context);
                }
                Require(scheduler.History().Length <= 64 && scheduler.ManualCompleted == 70,
                    "unbounded animation diagnostics or missing completions");
            });
            Run("EVO idle micro-motion and smooth finite transitions", () =>
            {
                var scheduler = new AnimationScheduler(11);
                var context = new AnimationContext(AlivePersonality.Calm, AliveMode.Autonomous,
                    new AliveEmotion(.5f, .5f, .5f, .8f), 2, false, false);
                scheduler.Tick(context);
                AnimationPose first = scheduler.Frame;
                scheduler.Tick(context);
                Require(first != scheduler.Frame, "idle cat is completely frozen");
                scheduler.Start("shake_fur", context, AnimationOrigin.Manual);
                for (int i = 0; i < 400; i++)
                {
                    scheduler.Tick(context);
                    string pose = scheduler.Render(.5f).ToString();
                    Require(!pose.Contains("NaN", StringComparison.Ordinal) && !pose.Contains("Infinity", StringComparison.Ordinal),
                        "non-finite transition");
                }
            });
            Run("EVO music profiles have distinct full movement cycles", () =>
            {
                var dances = AnimationCatalog.Items.Where(item => item.Category == AnimationCategory.Music).ToArray();
                Require(dances.Length == 8, "not all music profiles have choreography");
                var signatures = new HashSet<string>(StringComparer.Ordinal);
                foreach (var dance in dances)
                {
                    var samples = new List<string>();
                    for (int i = 0; i < 32; i++)
                        samples.Add(AnimationCatalog.Evaluate(dance.Id, i / 31f, i / 31f * MathF.Tau * 2,
                            i % 4 == 0 ? .7f : 0, i).ToString());
                    Require(signatures.Add(string.Join("|", samples)), "duplicate full music cycle " + dance.Id);
                }
            });
            Run("EVO brain visualHold preserves legacy behavior by default", () =>
            {
                var held = new AliveBrain(4187);
                var control = new AliveBrain(4187);
                var world = new AliveWorld(12, 0, false, false, false, false, false, false);
                held.Advance(world, AliveMode.Autonomous, AlivePersonality.Balanced, false);
                control.Advance(world, AliveMode.Autonomous, AlivePersonality.Balanced, false);
                for (int i = 0; i < 50; i++)
                {
                    held.Advance(world, AliveMode.Autonomous, AlivePersonality.Balanced, false, visualHold: true);
                    control.Advance(world, AliveMode.Autonomous, AlivePersonality.Balanced, false);
                }
                Require(held.Completed == 0 && held.State.Remaining == 1 && control.Completed > 0,
                    "visual hold did not defer internal completion");
                held.Advance(world, AliveMode.Autonomous, AlivePersonality.Balanced, false,
                    observedEnd: held.State.Action, visualHold: true);
                Require(held.Completed == 1, "observed visual end was not acknowledged");
            });
            Run("EVO low-energy walk starts and skipped decisions never complete", () =>
            {
                var lowEnergy = new AnimationContext(AlivePersonality.Balanced, AliveMode.Autonomous,
                    new AliveEmotion(.05f, .5f, .5f, .5f), 2, false, false);
                var walking = new AnimationScheduler(512);
                Require(walking.StartAction(AliveAction.Walk, lowEnergy, null) && walking.CurrentId == "walk",
                    "walk was rejected at low energy");
                var brain = new AliveBrain(4187);
                var world = new AliveWorld(12, 0, false, false, false, false, false, false);
                brain.Advance(world, AliveMode.Autonomous, AlivePersonality.Balanced, false);
                var scheduler = new AnimationScheduler(513);
                var disabled = new HashSet<string>(AnimationCatalog.Items.Select(item => item.Id));
                Require(!scheduler.StartAction(brain.State.Action, lowEnergy, disabled) && scheduler.PendingCompletion == null,
                    "disabled decision unexpectedly acquired a visual completion");
                long completed = brain.Completed, cancelled = brain.Cancelled;
                brain.Interrupt(AlivePriority.Autonomous, world.Context, "Анимация пропущена: нет доступного варианта");
                brain.Advance(world, AliveMode.Autonomous, AlivePersonality.Balanced, false,
                    visualHold: scheduler.AutonomousActive);
                Require(brain.Completed == completed && brain.Cancelled == cancelled + 1,
                    "skipped visual was counted as a completed brain activity");
            });
            Run("EVO requires continuous frame receipts for the same run", TestAnimationReceiptCoverage);
            Run("EVO Studio phase and origin statistics are isolated", TestAnimationOriginIsolation);

            Run("Browser commands preserve FIFO, IDs and acknowledgements", () =>
            {
                var queue = new BrowserCommandQueue();
                var next1 = queue.Enqueue("tab-a", "next", 0, 1000);
                var next2 = queue.Enqueue("tab-a", "next", 0, 1001);
                var previous = queue.Enqueue("tab-a", "previous", 0, 1002);
                Require(next1.Id != next2.Id && next2.Id != previous.Id, "command IDs are not unique");
                Require(queue.Next("tab-a", true, 1003) == next1 && queue.Next("tab-a", true, 1004) == next1,
                    "repeat delivery did not retain the first ID");
                Require(queue.Acknowledge(next1.Id, "tab-a", "clicked", true) && queue.Next("tab-a", true, 1005) == next2,
                    "FIFO did not advance after acknowledgement");
                Require(queue.Acknowledge(next2.Id, "tab-a", "clicked", true) && queue.Next("tab-a", true, 1006) == previous,
                    "Next, Next, Previous order was not preserved");
            });
            Run("Browser commands survive lost response and isolate tabs", () =>
            {
                var queue = new BrowserCommandQueue();
                var first = queue.Enqueue("tab-a", "next", 0, 1000);
                var other = queue.Enqueue("tab-b", "previous", 0, 1001);
                Require(queue.Next("tab-a", true, 1002) == first, "first delivery missing");
                queue.ResponseFinished(first.Id, true);
                Require(queue.Next("tab-a", true, 1003) == first && queue.Next("tab-b", true, 1003) == other,
                    "lost response or tab switch misrouted a command");
                Require(queue.Next("tab-a", true, 1004) == first, "other tab consumed the active command");
            });
            Run("Browser commands expire and legacy results are never retried", () =>
            {
                var queue = new BrowserCommandQueue();
                var legacy = queue.Enqueue("tab-a", "next", 0, 1000);
                Require(queue.Next("tab-a", false, 1001) == legacy && queue.Next("tab-a", false, 1002) == null,
                    "legacy command was automatically repeated");
                queue.ResponseFinished(legacy.Id, false);
                Require(queue.Count == 0 && queue.UnconfirmedLegacy == 1, "legacy outcome was not recorded");
                queue.Enqueue("tab-a", "previous", 0, 2000);
                Require(queue.Next("tab-a", true, 2000 + BrowserCommandQueue.LifetimeMs) == null && queue.Expired == 1,
                    "expired command was delivered");
                for (int i = 0; i < BrowserCommandQueue.Capacity + 1; i++) queue.Enqueue("tab-a", "toggle", 0, 3000);
                Require(queue.Count == BrowserCommandQueue.Capacity && queue.Rejected == 1, "queue is not bounded");
            });
            Run("Headless validation rejects relative, non-report and extra arguments", () =>
            {
                Require(!TryReportPath(new[] { TestSwitch, "relative.json" }, out _) &&
                    !TryReportPath(new[] { TestSwitch, Path.Combine(directory, "wrong.exe") }, out _) &&
                    !TryReportPath(new[] { TestSwitch, Path.Combine(directory, "extra.json"), "unexpected" }, out _),
                    "unsafe process argument was accepted");
                Require(TryReportPath(new[] { TestSwitch, Path.Combine(directory, "valid.json") }, out _), "valid report path rejected");
            });
            Run("Pilot profile rejects occupied folders and uses a separate mutex", () =>
            {
                Require(!Rc2Profile.Active, "headless startup unexpectedly created a runtime profile");
                string occupied = Path.Combine(directory, "occupied");
                Directory.CreateDirectory(occupied);
                File.WriteAllText(Path.Combine(occupied, "legacy.txt"), "placeholder");
                Require(!Rc2Profile.SetUp(occupied), "existing data directory was accepted");
                string pilot = Path.Combine(directory, "pilot");
                Require(Rc2Profile.SetUp(pilot) && Rc2Profile.Active && Rc2Profile.DataPath("VapePet.txt") == Path.Combine(pilot, "VapePet.txt"),
                    "new isolated profile was not mapped");
                Require(Rc2Profile.MutexName.StartsWith(@"Local\VapePet_ALIVE_RC2_", StringComparison.Ordinal),
                    "profile would claim the installed mutex");
                Require(Rc2Profile.SetUp(pilot), "dedicated profile cannot reopen");
                string legacy = Path.Combine(directory, "legacy-profile");
                Directory.CreateDirectory(legacy);
                string legacyKey = Path.Combine(legacy, "VapePet_music_bridge.key");
                File.WriteAllText(legacyKey, new string('A', 64));
                Require(VapePet.BrowserMusicKeyPath(legacy) == legacyKey, "existing extension key was not reused");
                string dedicatedKey = Rc2Profile.DataPath("VapePet_music_bridge.key");
                File.WriteAllText(dedicatedKey, new string('B', 64));
                Require(VapePet.BrowserMusicKeyPath(legacy) == dedicatedKey, "dedicated extension key lost priority");
            });
            // Install the bitmap test's disposable application profile only after checking headless startup isolation.
            Run("EVO offscreen drawing: presentation gate, curl and gait cancel, decision pause", () => VapePet.CheckAnimationRendering(parent));
            return checks;
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }


    static List<Check> Rc22Tests(string directory)
    {
        var checks = new List<Check>();
        void Run(string name, Action test)
        {
            try { test(); checks.Add(new Check(name, "PASS", null)); }
            catch (Exception ex) { checks.Add(new Check(name, "FAIL", ex.Message)); }
        }
        ReleaseVersion Version(string tag)
        {
            Require(ReleaseVersion.TryParse(tag, out var version), "invalid version " + tag);
            return version;
        }

        Run("durable queue ACK outcomes, TTL and protocol downgrade", () =>
        {
            var queue = new BrowserCommandQueue();
            var first = queue.Enqueue("a", "next", 0, 1000);
            var unobserved = queue.Enqueue("a", "previous", 0, 1001);
            var rejected = queue.Enqueue("a", "toggle", 0, 1002);
            var expired = queue.Enqueue("a", "next", 0, 1003);
            var unknown = queue.Enqueue("a", "previous", 0, 1004);
            var waiting = queue.Enqueue("b", "toggle", 0, 1005);
            Require(first.Id != new BrowserCommandQueue().Enqueue("a", "next", 0, 1000).Id, "server session IDs collided");
            Require(queue.Next("a", true, 1100) == first && queue.Next("a", false, 1101) == null, "unsafe protocol downgrade");
            queue.ResponseFinished(first.Id, true);
            Require(queue.Next("a", true, 1102) == first && queue.Next("b", true, 1102) == waiting, "retry or tab lost queue position");
            Require(!queue.Acknowledge(first.Id, "b", "clicked", true) &&
                !queue.Acknowledge(first.Id, "a", "invalid", true), "invalid ACK released head");
            Require(queue.Acknowledge(first.Id, "a", "clicked", true) && queue.Next("a", true, 1103) == unobserved,
                "observed ACK failed to advance FIFO");
            Require(queue.Acknowledge(unobserved.Id, "a", "clicked", false) && queue.Next("a", true, 1104) == rejected,
                "unobserved click did not advance");
            Require(queue.Acknowledge(rejected.Id, "a", "rejected", true) && queue.Next("a", true, 1104) == expired,
                "rejected ACK did not advance");
            Require(queue.Acknowledge(expired.Id, "a", "expired", false) && queue.Next("a", true, 1105) == unknown,
                "expired ACK did not advance");
            Require(queue.Acknowledge(unknown.Id, "a", "unknown", true), "unknown ACK did not advance");
            queue.Enqueue("b", "next", 0, 1100);
            queue.Expire(11100);
            Require(queue.Observed == 1 && queue.Unobserved == 1 && queue.Rejected == 1 &&
                queue.Expired == 2 && queue.Unknown == 2 && queue.Count == 0,
                "status and observation semantics diverged");
            var legacy = queue.Enqueue("a", "toggle", 0, 12000);
            Require(queue.Next("a", false, 12001) == legacy, "legacy first delivery missing");
            queue.ResponseFinished(legacy.Id, false);
            Require(queue.Next("a", false, 12002) == null && queue.UnconfirmedLegacy == 1, "legacy repeated an uncertain action");
            for (int i = 0; i < BrowserCommandQueue.Capacity + 1; i++) queue.Enqueue("a", "next", 0, 13000);
            Require(queue.Count == BrowserCommandQueue.Capacity && queue.Rejected == 2, "queue overflow displaced a command");
        });

        Run("numeric RC and stable versions with segregated GitHub channels", () =>
        {
            var rc2 = Version("v4.0-alive-rc2");
            var rc21 = Version("4.0.0-ALIVE-RC2.1");
            var rc22 = Version("v4.0-alive-rc2.2");
            Require(rc2.CompareTo(rc21) < 0 && rc21.CompareTo(rc22) < 0 &&
                rc22.CompareTo(Version("v4.0-alive-rc2.10")) < 0 &&
                Version("v4.0-alive-rc9").CompareTo(Version("v4.0-alive-rc10")) < 0, "RC order is lexical");
            object Release(string tag, bool prerelease, bool draft, params string[] assets) => new
            {
                tag_name = tag, prerelease, draft,
                assets = assets.Select(name => new { name, browser_download_url = "https://github.com/" +
                    ReleaseUpdate.Repository + "/releases/download/" + tag + "/" + name })
            };
            var list = JsonSerializer.SerializeToElement(new[] {
                Release("v4.0-alive-rc2.2", true, false, "VapePet-4.0-ALIVE-RC2.2.zip", "SHA256SUMS.txt"),
                Release("v4.0-alive-rc3", false, false, "VapePet.exe"),
                Release("v5.0-alive-rc7", true, true, "VapePet.exe"),
                Release("v4.1.0", false, false, "VapePet.exe", "SHA256SUMS.txt") });
            var candidate = ReleaseUpdate.SelectRelease(list, rc21);
            var stable = ReleaseUpdate.SelectRelease(list, Version("v4.0.0"));
            Require(candidate?.Version == rc22 && candidate.Archive != null && candidate.Manifest != null &&
                candidate.Executable == null, "RC ZIP or channel selection failed");
            Require(stable?.Version == Version("v4.1.0") && stable.Executable != null &&
                ReleaseUpdate.SelectRelease(list, Version("v4.1.0")) == null, "stable selected a pre-release");
            Require(ReleaseUpdate.SelectRelease(list, rc22) == null, "RC selected a stable or mistagged release");
        });

        Run("incorrect hash leaves original and skips restart", () =>
        {
            string target = Path.Combine(directory, "bad-hash-target.bin");
            string candidate = Path.Combine(directory, "bad-hash-candidate.bin");
            string backup = Path.Combine(directory, "bad-hash-backup.bin");
            File.WriteAllText(target, "original");
            File.WriteAllText(candidate, "candidate");
            string badHash = new string('0', 64);
            Require(ReleaseUpdate.ManifestHash(badHash + "  VapePet.exe\n", "VapePet.exe") == badHash, "SHA manifest not parsed");
            try
            {
                ReleaseUpdate.Replace(target, candidate, backup, badHash, (_, _) =>
                    throw new Exception("replacement reached"), () => throw new Exception("launch reached"));
                throw new Exception("incorrect hash accepted");
            }
            catch (InvalidDataException) { }
            Require(File.ReadAllText(target) == "original" && !File.Exists(backup), "bad hash changed current file");
        });

        Run("failed replacement and failed readiness both restore original", () =>
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                string target = Path.Combine(directory, "replace-target-" + attempt + ".bin");
                string candidate = Path.Combine(directory, "replace-candidate-" + attempt + ".bin");
                string backup = Path.Combine(directory, "replace-backup-" + attempt + ".bin");
                File.WriteAllText(target, "original");
                File.WriteAllText(candidate, "candidate");
                bool confirmed = ReleaseUpdate.Replace(target, candidate, backup, ReleaseUpdate.Hash(candidate), (source, dest) =>
                {
                    File.Move(source, dest, true);
                    if (attempt == 0) throw new IOException("injected partial replacement failure");
                }, () => attempt == 2);
                Require(confirmed == (attempt == 2) && File.ReadAllText(backup) == "original" &&
                    File.ReadAllText(target) == (confirmed ? "candidate" : "original"), "wrong binary after replacement");
            }
        });

        Run("ZIP copies only one root EXE and leaves traversal entries inert", () =>
        {
            string archive = Path.Combine(directory, "update-test.zip");
            string output = Path.Combine(directory, "from-archive.bin");
            using (var zip = System.IO.Compression.ZipFile.Open(archive, System.IO.Compression.ZipArchiveMode.Create))
            {
                using (var stream = new StreamWriter(zip.CreateEntry("VapePet.exe").Open())) stream.Write("candidate");
                using (var stream = new StreamWriter(zip.CreateEntry("../not-written.bin").Open())) stream.Write("ignored");
            }
            ReleaseUpdate.ExtractExecutable(archive, output);
            Require(File.ReadAllText(output) == "candidate" && !File.Exists(Path.Combine(directory, "..", "not-written.bin")),
                "ZIP wrote data outside selected EXE");
        });
        return checks;
    }

    static void DrivePresentation(AnimationScheduler scheduler, AnimationContext context)
    {
        for (int tick = 0; scheduler.Active && tick < 1000; tick++)
        {
            scheduler.Tick(context);
            scheduler.AcknowledgePresented(scheduler.Sample(1));
        }
    }

    static void TestAnimationReceiptCoverage()
    {
        var context = new AnimationContext(AlivePersonality.Balanced, AliveMode.Autonomous,
            new AliveEmotion(.8f, .6f, .6f, .6f), 2, false, false);
        var scheduler = new AnimationScheduler(765);
        Require(scheduler.Start("groom_face", context, AnimationOrigin.Autonomous), "start failed");
        for (int tick = 0; scheduler.Active && tick < 1000; tick++) scheduler.Tick(context);
        Require(!scheduler.Active && scheduler.Completed == 0 && scheduler.Cancelled == 1 &&
            scheduler.PendingCompletion == null, "zero rendered frames completed or never expired");

        Require(scheduler.Start("groom_face", context, AnimationOrigin.Autonomous), "sparse run failed to start");
        for (int tick = 0; scheduler.Active && tick < 1000; tick++)
        {
            scheduler.Tick(context);
            if (tick < 30 || tick > 45) scheduler.AcknowledgePresented(scheduler.Sample(1));
        }
        Require(scheduler.Completed == 0 && scheduler.Cancelled == 2, "large gap in Perform still completed");

        Require(scheduler.Start("groom_face", context, AnimationOrigin.Autonomous), "replacement setup failed");
        for (int tick = 0; tick < 20; tick++) scheduler.Tick(context);
        AnimationRenderSample old = scheduler.Sample(.73f);
        scheduler.AcknowledgePresented(old);
        scheduler.Tick(context);
        scheduler.Cancel("передача управления");
        Require(scheduler.Sample(0).Pose == old.Pose, "cancel jumps from the last presented pose");
        Require(scheduler.Start("groom_face", context, AnimationOrigin.Manual), "replacement failed");
        Require(old.RunId != scheduler.RunId, "replacement reused the previous run ID");
        for (int tick = 0; scheduler.Active && tick < 1000; tick++)
        {
            scheduler.Tick(context);
            AnimationRenderSample next = scheduler.Sample(1);
            scheduler.AcknowledgePresented(next with { RunId = old.RunId });
        }
        Require(scheduler.ManualCompleted == 0 && scheduler.AutonomousCompleted == 0 &&
            scheduler.Cancelled == 4 && scheduler.PendingCompletion == null,
            "stale receipts crossed animation ownership");
    }

    static void TestAnimationOriginIsolation()
    {
        var context = new AnimationContext(AlivePersonality.Balanced, AliveMode.Autonomous,
            new AliveEmotion(.85f, .6f, .6f, .6f), 2, false, false);
        var scheduler = new AnimationScheduler(765);
        var control = new AnimationScheduler(765);
        Require(scheduler.Start("walk", context, AnimationOrigin.Manual), "manual walk failed");
        DrivePresentation(scheduler, context);
        Require(!scheduler.Start("missing", context, AnimationOrigin.Manual), "unknown manual id accepted");
        Require(scheduler.Start("joy", context, AnimationOrigin.Interaction), "interaction failed to start");
        scheduler.Cancel("тест", countImmediately: true);

        AnimationScheduler.OriginStatistics auto = scheduler.Stats(AnimationOrigin.Autonomous);
        Require(auto.Started == 0 && auto.Completed == 0 && auto.Skipped == 0 && auto.Cancelled == 0 &&
            scheduler.History(AnimationOrigin.Autonomous).Length == 0 && scheduler.PendingCompletion == null,
            "user activity leaked into autonomous counters or history");
        Require(scheduler.StartAction(AliveAction.Walk, context, null) &&
            control.StartAction(AliveAction.Walk, context, null), "manual use set an autonomous cooldown");
        scheduler.Cancel("тест", countImmediately: true);
        control.Cancel("тест", countImmediately: true);
        Require(scheduler.StartAction(AliveAction.Explore, context, null) &&
            control.StartAction(AliveAction.Explore, context, null) &&
            scheduler.CurrentId == control.CurrentId, "manual use altered autonomous selection");

        var first = new AnimationScheduler(1);
        var second = new AnimationScheduler(1);
        foreach (AnimationDefinition dance in AnimationCatalog.Items.Where(item => item.Category == AnimationCategory.Music))
        {
            Require(first.Start(dance.Id, context, AnimationOrigin.Manual) &&
                second.Start(dance.Id, context with { ExternalPhase = 6f, Accent = .8f }, AnimationOrigin.Manual),
                "Studio rejected " + dance.Id);
            var positions = new HashSet<AnimationPose>();
            for (int tick = 0; first.Active && tick < 1000; tick++)
            {
                first.Tick(context);
                second.Tick(context with { ExternalPhase = 6f, Accent = .8f });
                Require(first.Frame == second.Frame, "Studio phase reads the real music context");
                if (first.Phase == AnimationPhase.Perform) positions.Add(first.Frame);
                first.AcknowledgePresented(first.Sample(1));
                second.AcknowledgePresented(second.Sample(1));
            }
            Require(positions.Count > 10, "synthetic phase is static for " + dance.Id);
        }
        Require(first.ManualCompleted == 8 && first.MusicCycles == 0 && first.AutonomousCompleted == 0,
            "musical Studio previews leaked into other completion counters");

        Require(first.Start("dance_rock", context, AnimationOrigin.Manual) &&
            first.Start("dance_techno", context, AnimationOrigin.Music) &&
            !first.Start("dance_rock", context, AnimationOrigin.Manual) &&
            first.Origin == AnimationOrigin.Music &&
            first.Stats(AnimationOrigin.Manual).Cancelled == 1 && first.Stats(AnimationOrigin.Manual).Skipped == 1,
            "real music did not preempt or reject Studio previews");
    }

    static void Require(bool expected, string message)
    {
        if (!expected) throw new InvalidOperationException(message);
    }

    const int PcmRate = 16000, Samples = PcmRate / 40;
    static unsafe MusicAudioCapture.Analyzer PcmAnalyzer(Func<long> clock)
    {
        Span<byte> format = stackalloc byte[18];
        format.Clear();
        fixed (byte* pointer = format)
        {
            IntPtr address = (IntPtr)pointer;
            Marshal.WriteInt16(address, 0, 1);
            Marshal.WriteInt16(address, 2, 1);
            Marshal.WriteInt32(address, 4, PcmRate);
            Marshal.WriteInt16(address, 12, 2);
            Marshal.WriteInt16(address, 14, 16);
            return new MusicAudioCapture.Analyzer(address, clock);
        }
    }

    static unsafe MusicAudioFrame PcmWindow(MusicAudioCapture.Analyzer analyzer, float frequency, int offset)
    {
        Span<short> pcm = stackalloc short[Samples];
        for (int i = 0; i < pcm.Length; i++)
            pcm[i] = (short)(16000 * Math.Sin(Math.Tau * frequency * (offset + i) / PcmRate));
        fixed (short* pointer = pcm) analyzer.Add((IntPtr)pointer, pcm.Length);
        Require(analyzer.TryRead(out MusicAudioFrame frame), "missing analysis frame");
        return frame;
    }

    static void TestPcm()
    {
        long time = 1000;
        var analyzer = PcmAnalyzer(() => time += 25);
        MusicAudioFrame low = PcmWindow(analyzer, 75, 0);
        analyzer.ResetWindow();
        MusicAudioFrame mid = PcmWindow(analyzer, 850, 0);
        analyzer.ResetWindow();
        MusicAudioFrame high = PcmWindow(analyzer, 5500, 0);
        analyzer.ResetWindow();
        MusicAudioFrame silent = PcmWindow(analyzer, 0, 0);
        Require(low.Bass > low.Mid && mid.Mid > mid.Bass && mid.Mid > mid.Treble && high.Treble > high.Mid,
            "frequency bands did not separate");
        Require(low.Energy > .25f && silent.Energy == 0 && silent.Bpm == 0, "energy or silence estimate invalid");
    }

    static void TestPcmBeat()
    {
        long time = 1000;
        var analyzer = PcmAnalyzer(() => time += 25);
        int beats = 0;
        long previous = 0;
        MusicAudioFrame frame = default;
        for (int window = 0; window < 202; window++)
        {
            frame = PcmWindow(analyzer, window % 20 < 2 ? 80 : 0, window * Samples);
            if (frame.BeatTime > previous) { beats++; previous = frame.BeatTime; }
        }
        Require(beats is >= 9 and <= 12, $"unexpected detected beat count {beats}");
        Require(Math.Abs(frame.Bpm - 120) < 5 && frame.TempoConfidence > .7f,
            $"PCM tempo {frame.Bpm:0.0}, confidence {frame.TempoConfidence:0.00}");
    }

    static unsafe void TestBatchedOnset()
    {
        long now = 1000;
        var analyzer = PcmAnalyzer(() => now);
        Span<short> pcm = stackalloc short[Samples * 8];
        pcm.Clear();
        for (int i = Samples * 5; i < Samples * 7; i++)
            pcm[i] = (short)(16000 * Math.Sin(Math.Tau * 80 * i / PcmRate));
        fixed (short* pointer = pcm) analyzer.Add((IntPtr)pointer, pcm.Length);
        Require(analyzer.TryRead(out MusicAudioFrame first) && first.BeatTime == now, "batched onset did not report current capture time");
        for (int i = 0; i < 10; i++)
        {
            now += 10;
            MusicAudioFrame silent = PcmWindow(analyzer, 0, 0);
            Require(silent.BeatTime == first.BeatTime, $"silence manufactured a new onset at {silent.BeatTime}");
        }
    }

    static Simulation Simulate(int seed)
    {
        const int events = 40_000;
        var random = new Random(seed ^ 91821);
        var brain = new AliveBrain(seed);
        var activities = new Dictionary<AliveAction, int>();
        var trace = new Queue<string>(32);
        long expectedFeedback = 0, virtualSeconds = 0;
        int revision = 0, starts = 0;
        string failure = null;
        for (int i = 0; i < events; i++)
        {
            int phase = i % 600;
            virtualSeconds += 5 + random.Next(8);
            var world = new AliveWorld((int)(virtualSeconds / 3600 % 24), phase >= 400 ? (phase - 400) * 5 : random.Next(80),
                phase is >= 55 and < 130, phase is >= 130 and < 160, phase is >= 575 and < 582,
                phase is >= 265 and < 273, phase is >= 270 and < 285, phase is >= 288 and < 335);
            AliveMode mode = phase is >= 545 and < 565 ? AliveMode.Manual : phase >= 565 ? AliveMode.DoNotDisturb : AliveMode.Autonomous;
            int response = random.Next(100);
            AliveSignal signal = response == 0 ? AliveSignal.Positive : response == 1 ? AliveSignal.Negative : AliveSignal.None;
            if (signal != AliveSignal.None) expectedFeedback++;
            if (trace.Count == 32) trace.Dequeue();
            trace.Enqueue($"{i} {virtualSeconds} {world.Priority} {mode} {signal}");
            brain.Advance(world, mode, (AlivePersonality)(seed % 3), true, signal);
            AliveDecision state = brain.State;
            if (brain.Revision != revision && state.Remaining > 0)
            {
                starts++;
                activities[state.Action] = activities.GetValueOrDefault(state.Action) + 1;
            }
            revision = brain.Revision;
            if (brain.Steps != i + 1 || brain.Feedback != expectedFeedback || state.Priority != world.Priority ||
                state.Remaining is < 0 or > 25 ||
                (world.Priority != AlivePriority.Autonomous || mode is AliveMode.Manual or AliveMode.DoNotDisturb) &&
                (state.Remaining != 0 || state.Next != null) ||
                starts != brain.Completed + brain.Cancelled + (state.Remaining > 0 ? 1 : 0))
            {
                failure = $"State, signal count or priority violated at event {i}";
                break;
            }
        }
        int records = brain.History().Length;
        if (failure == null && (activities.Count < 4 || brain.Completed < 100 || brain.Cancelled == 0 ||
            records > 64 || brain.CaptureMemory().Preferences.All(weight => weight == 0)))
            failure = "Coverage invariant failed: expected diverse completed actions, cancellations and learning";
        return new(seed, events, brain.Steps, starts, brain.Completed, brain.Cancelled, brain.Feedback, records, virtualSeconds,
            activities, failure, failure == null ? Array.Empty<string>() : trace.ToArray());
    }
}
