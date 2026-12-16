using System.Text;
using System.Text.Json;
using VapePet.Core;

namespace VapePet.Simulation;

public sealed record AnimationSceneEntry(string ClipId, int StartMs);
public sealed record StudioPreviewFrame(CharacterAnimationFrame Animation, IReadOnlyList<AttachmentFrame> Attachments, int TimeMs, float Speed, bool Loop);

public sealed class AnimationStudio2 : IDisposable
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly CharacterRig rig;
    private readonly SkeletalAnimationEngine engine;
    private readonly Dictionary<string, AnimationClip> clips = new(StringComparer.Ordinal);
    private readonly List<AnimationSceneEntry> scene = [];
    private string? sceneClip;
    public UiEngine Ui { get; }
    public UiDocument Document { get; private set; }
    public AttachmentEngine Attachments { get; } = new();
    public AnimationClip CurrentClip { get; private set; }
    public float Speed { get; private set; } = 1;
    public int TransitionMs { get; private set; } = 180;
    public int PreviewTimeMs { get; private set; }
    public string SelectedJoint { get; private set; } = RigBones.Head;
    public IReadOnlyDictionary<string, AnimationClip> Clips => clips;
    public IReadOnlyList<AnimationSceneEntry> Scene => scene;
    public int SavedClips { get; private set; }

    public AnimationStudio2(CharacterRig? character = null, UiEngine? ui = null)
    {
        rig = character ?? CharacterRigFactory.Create(); engine = new(rig); Ui = ui ?? new UiEngine();
        CurrentClip = EmptyClip("studio-clip", 1200); clips.Add(CurrentClip.Id, CurrentClip);
        engine.Play(CurrentClip, 0, transitionMs: 0); Ui.Register(UiCommandType.QuickAction, ExecuteInteraction); Document = BuildDocument();
    }

    public AnimationClip SelectClip(string id)
    {
        if (!clips.TryGetValue(id, out var clip)) throw new InvalidDataException("Unknown studio clip " + id);
        CurrentClip = clip; engine.Play(clip, PreviewTimeMs, speed: Speed, transitionMs: TransitionMs); Refresh(); return clip;
    }

    public AnimationClip NewClip(string id, int durationMs)
    {
        if (clips.Count >= 128 || clips.ContainsKey(id)) throw new InvalidDataException("Clip ID duplicate or capacity reached");
        var clip = EmptyClip(id, durationMs); clips.Add(id, clip); return SelectClip(id);
    }

    public OperationResult ImportClip(AnimationClip clip)
    {
        var validation = clip.Validate(); if (!validation.Success || clips.Count >= 128 || clips.ContainsKey(clip.Id)) return OperationResult.Fail("Clip invalid, duplicate or capacity reached");
        clips.Add(clip.Id, clip.Clone()); return OperationResult.Ok();
    }

    public OperationResult UpsertKey(int timeMs, IReadOnlyDictionary<string, float> angles, RigPoint rootOffset, AnimationCurve curve = AnimationCurve.SmoothStep)
    {
        if (timeMs < 0 || timeMs > CurrentClip.DurationMs || angles.Count > 64 || !rootOffset.Finite || !Enum.IsDefined(curve) ||
            angles.Any(x => !rig.Definitions.Any(b => b.Id == x.Key) || !float.IsFinite(x.Value) || Math.Abs(x.Value) > 720)) return OperationResult.Fail("Studio key invalid");
        var key = new AnimationKey(timeMs, new(angles, StringComparer.Ordinal), rootOffset, curve);
        int index = CurrentClip.Keys.FindIndex(x => x.TimeMs == timeMs); if (index >= 0) CurrentClip.Keys[index] = key; else CurrentClip.Keys.Add(key);
        CurrentClip.Keys.Sort((a, b) => a.TimeMs.CompareTo(b.TimeMs)); return OperationResult.Ok();
    }

    public OperationResult DeleteKey(int timeMs)
    {
        if (CurrentClip.Keys.Count <= 2 || timeMs == 0 || timeMs == CurrentClip.DurationMs) return OperationResult.Fail("Clip endpoints and two keys are required");
        int removed = CurrentClip.Keys.RemoveAll(x => x.TimeMs == timeMs); return removed == 1 ? OperationResult.Ok() : OperationResult.Fail("Keyframe missing");
    }

    public OperationResult EditJoint(int timeMs, string boneId, float angle)
    {
        if (!rig.Definitions.Any(x => x.Id == boneId)) return OperationResult.Fail("Unknown joint");
        var key = CurrentClip.Keys.OrderBy(x => Math.Abs(x.TimeMs - timeMs)).First();
        var angles = new Dictionary<string, float>(key.Angles, StringComparer.Ordinal) { [boneId] = angle };
        var result = UpsertKey(key.TimeMs, angles, key.RootOffset, key.Curve); if (result.Success) { SelectedJoint = boneId; Refresh(); } return result;
    }

    public StudioPreviewFrame Preview(int timeMs)
    {
        PreviewTimeMs = Math.Clamp(timeMs, 0, CurrentClip.DurationMs); var animation = engine.Sample(PreviewTimeMs);
        var attachments = Attachments.Evaluate(animation.Pose); Refresh(); return new(animation, attachments, PreviewTimeMs, Speed, CurrentClip.Loop);
    }

    public StudioPreviewFrame PreviewScene(int timeMs)
    {
        if (scene.Count == 0) return Preview(timeMs);
        var entry = scene.Where(x => x.StartMs <= timeMs).OrderByDescending(x => x.StartMs).FirstOrDefault() ?? scene[0];
        if (sceneClip != entry.ClipId) { SelectClip(entry.ClipId); sceneClip = entry.ClipId; }
        int local = Math.Clamp(timeMs - entry.StartMs, 0, CurrentClip.DurationMs); return Preview(local);
    }

    public OperationResult SetSpeed(float speed)
    {
        if (!float.IsFinite(speed) || speed is < .1f or > 4) return OperationResult.Fail("Studio speed invalid"); Speed = speed;
        engine.Play(CurrentClip, PreviewTimeMs, speed: speed, transitionMs: TransitionMs); Refresh(); return OperationResult.Ok();
    }

    public OperationResult SetLoop(bool loop) { CurrentClip.Loop = loop; Refresh(); return OperationResult.Ok(); }
    public OperationResult SetTransition(int milliseconds)
    {
        if (milliseconds is < 0 or > 5000) return OperationResult.Fail("Transition duration invalid"); TransitionMs = milliseconds; Refresh(); return OperationResult.Ok();
    }
    public OperationResult AddToScene(string clipId, int startMs)
    {
        if (!clips.ContainsKey(clipId) || startMs < 0 || scene.Count >= 64 || scene.Any(x => x.ClipId == clipId && x.StartMs == startMs)) return OperationResult.Fail("Scene entry invalid");
        if (startMs + clips[clipId].DurationMs > 600000) return OperationResult.Fail("Scene duration limit"); scene.Add(new(clipId, startMs));
        scene.Sort((a, b) => a.StartMs.CompareTo(b.StartMs)); return OperationResult.Ok();
    }
    public void ClearScene() { scene.Clear(); sceneClip = null; }

    public OperationResult PlaceAttachment(string attachmentId, string boneId, RigPoint offset, float rotation, int depth)
    {
        if (!rig.Definitions.Any(x => x.Id == boneId)) return OperationResult.Fail("Attachment joint missing");
        var attached = Attachments.Active.ContainsKey(attachmentId) ? OperationResult.Ok() : Attachments.Attach(attachmentId);
        return attached.Success ? Attachments.SetPlacement(attachmentId, boneId, offset, rotation, depth) : attached;
    }

    public OperationResult SaveClip(string path) => SaveClip(path, CurrentClip);
    public OperationResult SaveClip(string path, AnimationClip clip)
    {
        var validation = clip.Validate(); if (!validation.Success) return validation;
        try
        {
            string full = Path.GetFullPath(path); string? directory = Path.GetDirectoryName(full); if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            string json = JsonSerializer.Serialize(clip, Json), temp = full + ".tmp";
            if (Encoding.UTF8.GetByteCount(json) > 1048576) return OperationResult.Fail("Clip file too large");
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None)) { using var writer = new StreamWriter(stream); writer.Write(json); writer.Flush(); stream.Flush(true); }
            File.Move(temp, full, true); SavedClips++; return OperationResult.Ok();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return OperationResult.Fail(ex.Message); }
        finally { string temp = Path.GetFullPath(path) + ".tmp"; if (File.Exists(temp)) try { File.Delete(temp); } catch (IOException) { } }
    }

    public UiDocument BuildDocument()
    {
        var document = new UiDocument { Id = "animation-studio-2", Width = 1100, Height = 720, ThemeId = "minimal-dark" };
        document.State.Set("studio.time", PreviewTimeMs); document.State.Set("studio.speed", Speed); document.State.Set("studio.loop", CurrentClip.Loop);
        document.State.Set("studio.transition", TransitionMs); document.State.Set("studio.joint", SelectedJoint); document.State.Set("studio.clips", clips.Keys.Order());
        var root = new UiComponent { Id = "studio2-root", Kind = UiComponentKind.Card, TextKey = "Animation Studio 2.0", Width = 1100, Height = 720, Padding = 16 };
        root.Children.Add(new UiComponent { Id = "studio2-clips", Kind = UiComponentKind.List, Binding = "studio.clips", ValueKind = UiValueKind.Strings, X = 18, Y = 60, Width = 250, Height = 430, Interactive = true });
        root.Children.Add(new UiComponent { Id = "studio2-preview", Kind = UiComponentKind.Image, TextKey = "Synthetic rig preview", X = 286, Y = 60, Width = 500, Height = 390 });
        root.Children.Add(new UiComponent { Id = "studio2-timeline", Kind = UiComponentKind.Slider, Binding = "studio.time", ValueKind = UiValueKind.Number, Minimum = 0, Maximum = CurrentClip.DurationMs, X = 286, Y = 474, Width = 500, Height = 36, Interactive = true,
            Command = new("studio.seek", UiCommandType.QuickAction, "studio.seek") });
        root.Children.Add(new UiComponent { Id = "studio2-speed", Kind = UiComponentKind.Slider, Binding = "studio.speed", ValueKind = UiValueKind.Number, Minimum = .1, Maximum = 4, X = 810, Y = 70, Width = 250, Height = 36, Interactive = true,
            Command = new("studio.speed", UiCommandType.QuickAction, "studio.speed") });
        root.Children.Add(new UiComponent { Id = "studio2-loop", Kind = UiComponentKind.Toggle, Binding = "studio.loop", ValueKind = UiValueKind.Boolean, TextKey = "Loop", X = 810, Y = 130, Width = 250, Height = 36, Interactive = true,
            Command = new("studio.loop", UiCommandType.QuickAction, "studio.loop") });
        root.Children.Add(new UiComponent { Id = "studio2-joint", Kind = UiComponentKind.Dropdown, Binding = "studio.joint", Items = rig.Definitions.Select(x => x.Id).ToList(), X = 810, Y = 190, Width = 250, Height = 36, Interactive = true });
        root.Children.Add(new UiComponent { Id = "studio2-transition", Kind = UiComponentKind.Slider, Binding = "studio.transition", ValueKind = UiValueKind.Number, Minimum = 0, Maximum = 5000, X = 810, Y = 250, Width = 250, Height = 36, Interactive = true,
            Command = new("studio.transition", UiCommandType.QuickAction, "studio.transition") });
        root.Children.Add(new UiComponent { Id = "studio2-scene", Kind = UiComponentKind.Table, TextKey = "Scene", Items = scene.Select(x => x.ClipId + " @ " + x.StartMs).ToList(), X = 18, Y = 540, Width = 1040, Height = 140 });
        document.Roots.Add(root); foreach (var component in document.Flatten()) if (component.Binding.Length > 0) Ui.Bind(document, component);
        var validation = Ui.Validate(document); if (!validation.Success) throw new InvalidDataException(string.Join("; ", validation.Errors)); return document;
    }

    public OperationResult Interact(UiCommand command) => Ui.Execute(command);
    private OperationResult ExecuteInteraction(UiCommand command)
    {
        try
        {
            switch (command.Argument)
            {
                case "studio.seek":
                    if (!Number(command, "time", out double time)) return OperationResult.Fail("Time missing"); Preview((int)time); return OperationResult.Ok();
                case "studio.speed": return Number(command, "value", out double speed) ? SetSpeed((float)speed) : OperationResult.Fail("Speed missing");
                case "studio.loop": return command.Parameters?.TryGetValue("value", out string? loop) == true && bool.TryParse(loop, out bool enabled) ? SetLoop(enabled) : OperationResult.Fail("Loop missing");
                case "studio.transition": return Number(command, "value", out double duration) ? SetTransition((int)duration) : OperationResult.Fail("Transition missing");
                default: return OperationResult.Fail("Unknown Studio 2.0 interaction");
            }
        }
        catch (InvalidDataException ex) { return OperationResult.Fail(ex.Message); }
    }
    private static bool Number(UiCommand command, string key, out double value)
    {
        value = 0;
        return command.Parameters?.TryGetValue(key, out string? text) == true && double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
    }
    private void Refresh() { if (Document is not null) Document = BuildDocument(); }
    private static AnimationClip EmptyClip(string id, int duration)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 80 || duration is < 100 or > 60000) throw new InvalidDataException("Studio clip identity invalid");
        return new() { Id = id, DurationMs = duration, Keys = [new(0, [], RigPoint.Zero), new(duration, [], RigPoint.Zero)], Markers = [new("Prepare", 0), new("Perform", duration / 2), new("Finish", duration)] };
    }
    public void Dispose() { engine.Cancel(PreviewTimeMs, Dev4AnimationCatalog.All["idle"], 0); clips.Clear(); scene.Clear(); Attachments.Clear(); }
}
