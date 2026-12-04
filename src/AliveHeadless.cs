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
        bool test = args[0].Equals(TestSwitch, StringComparison.OrdinalIgnoreCase);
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
            List<Check> checks = test ? Tests(Path.GetDirectoryName(output)) : null;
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
                suite = test ? "ALIVE RC2 headless tests" : "ALIVE RC2 deterministic life simulation",
                sandbox = "Dedicated temporary data beside the supplied report, no app startup",
                pass,
                fail,
                notTested = new[] { "WinForms and visual behavior", "WASAPI endpoints and actual music", "Hotkeys and clipboard",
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
            });
            return checks;
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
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
